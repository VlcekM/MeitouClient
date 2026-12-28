using System.Numerics;
using Meitou.Data.Ogre;
using Meitou.Data.World;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Overlays;
using Meitou.Game.Rendering.Terrain;

namespace Meitou.Game.Rendering.Objects;

/// <summary>
/// The outlined buildings (the selected and the hovered one; Meitou only, docs/game/ui-input.md "Hover outline"): the main view's colour pass keeps
/// its draws of each building's parts and of the layout objects that go with it (<see cref="Selected"/>), with the levels and fades it drew them at
/// (a construction site whole, <see cref="WholeSite"/>); after the post chain each building's are drawn alone into a mask (<see cref="DrawSelectionMasks"/>) that
/// <see cref="HoverOutlineRenderer"/> outlines and tints as it does a hovered character. Nothing for a building the interior view shows.
/// </summary>
public sealed partial class WorldObjectRenderer
{
    /// <summary>
    /// One draw <see cref="Emit"/> added for an outlined building (its key, <see cref="AddLevels"/>'s arguments) and the instance's bounding sphere.
    /// </summary>
    readonly record struct SelectionDraw(string Key, GpuObjectMesh Gpu, ObjectMaterialSet Materials, LodBlend Blend, Matrix4x4 M, float Weight,
        float Near, bool BackCull,
        bool Site, Vector3 Centre, float Radius);

    /// <summary>
    /// The draws the last colour pass kept for the outlined buildings (cleared at the next update: the meshes they name may go).
    /// </summary>
    readonly List<SelectionDraw> _selectionDraws = [];

    /// <summary>
    /// The ghost draws kept during the main colour pass for Meitou silhouette outlines (green placing, red blocked, brass queued).
    /// </summary>
    readonly List<(GhostState State, SelectionDraw Draw)> _ghostOutlineDraws = [];

    /// <summary>
    /// The scratch list of one building's draws for its mask.
    /// </summary>
    readonly List<SelectionDraw> _maskDraws = [];

    /// <summary>
    /// The masks drawn this frame, one per outlined building (<see cref="SelectionMasks"/>).
    /// </summary>
    readonly List<HoverMask> _selectionMasks = [];

    /// <summary>
    /// The mask targets (colour, depth), one per outlined building, kept and remade when the size changes.
    /// </summary>
    readonly List<(GpuTexture Colour, GpuTexture Depth)> _selectionTargets = [];

    /// <summary>
    /// The buildings the running colour pass keeps draws of (<c>Selected</c>, less those the interior view shows); empty outside one.
    /// </summary>
    readonly HashSet<string> _selecting = [];

    /// <summary>
    /// The buildings whose draws the next colour pass keeps for <see cref="DrawSelectionMasks"/> (their keys: their parts and their layout objects);
    /// the main view sets it round its <see cref="Draw"/>, as it does <see cref="FogCull"/>. Empty: none.
    /// </summary>
    public IReadOnlyList<(string Key, float Floor, Vector4 Colour)> Selected { get; set; } = [];

    /// <summary>
    /// This frame's masks of the outlined buildings (empty: none).
    /// </summary>
    public IReadOnlyList<HoverMask> SelectionMasks => _selectionMasks;

    /// <summary>
    /// The look's f a site's mask draws with: its clip at 1.2 f of the mesh top lies above every vertex (mesh y over the packed top, at least 0.1
    /// and at most 409.5, stays far below 120), so an unbuilt building is outlined whole, not round the few scaffold texels its colour pass kept.
    /// </summary>
    const float WholeSiteLook = 100;

    /// <summary>
    /// The instance matrix a draw of <see cref="_selecting"/> keeps for its mask: a site's (<paramref name="site"/>) with its look at
    /// <see cref="WholeSiteLook"/>, any other unchanged.
    /// </summary>
    static Matrix4x4 WholeSite(Matrix4x4 m, bool site)
    {
        if (site) m.M44 = BuildingLodShaders.ScaffoldBase + WholeSiteLook;
        return m;
    }

    /// <summary>
    /// The outlined building <paramref name="p"/> belongs to (<see cref="_selecting"/>), null: none. Its own placement id or a town layout
    /// object's piece id first, so a piece of furniture outlined on its own keeps its outline when its house is outlined too.
    /// </summary>
    string? SelectingKey(PlacedMesh p) => SelectingKey(p, _selecting);

    /// <summary>
    /// The key of <paramref name="selecting"/> that outlines <paramref name="p"/>: its placement id, its piece id, then its building's; null:
    /// none.
    /// </summary>
    internal static string? SelectingKey(PlacedMesh p, IReadOnlySet<string> selecting)
    {
        if (selecting.Contains(p.PlacementId)) return p.PlacementId;
        if (p.PieceId is { } piece && selecting.Contains(piece)) return piece;

        return p.ParentPlacementId is { } parent && selecting.Contains(parent) ? parent : null;
    }

    /// <summary>
    /// A colour pass with <see cref="Selected"/> set keeps its draws of those buildings afresh, less the ones the interior view shows
    /// (<see cref="Update"/> drops what is left).
    /// </summary>
    void BeginSelection()
    {
        _selecting.Clear();
        if (!_depthPass && !InReflection) _ghostOutlineDraws.Clear();
        if (_depthPass || Selected.Count == 0) return;
        _selectionDraws.Clear();
        foreach (var (key, _, _) in Selected)
            if (!InteriorView.ContainsKey(key)) _selecting.Add(key);
    }

    /// <summary>
    /// Records one Meitou placement ghost instance so <see cref="DrawSelectionMasks"/> renders it into a dedicated post-process mask (smooth true
    /// alpha blending + silhouette outline, bypassing scene depth, Bayer dithering and GI/AO).
    /// </summary>
    void RecordGhostOutline(GhostState state, GpuObjectMesh gpu, ObjectMaterialSet materials, int level, Matrix4x4 transform, float near,
        bool backCull, Vector3 centre, float radius)
    {
        if (_depthPass || InReflection) return;
        _ghostOutlineDraws.Add((state, new("", gpu, materials, new LodBlend(level, level, 1f), transform, 1f, near, BackCull: backCull,
            Site: false, centre, radius)));
    }

    /// <summary>
    /// Draws what the main view drew of the buildings of <paramref name="outlines"/> above their floor alone, through the colour pass (it writes
    /// alpha 1), into one <paramref name="width"/> × <paramref name="height"/> mask for each floor and colour (<see cref="OutlineGroups"/>),
    /// outlined in that colour, seen from <paramref name="eye"/> along <paramref name="view"/> (unjittered), its planes hugging its buildings. Called after the frame's colour pass, outside any pass; the draw
    /// counters stay as that pass left them.
    /// </summary>
    public void DrawSelectionMasks(IReadOnlyList<(string Key, float Floor, Vector4 Colour)> outlines, int width, int height, Matrix4x4 view,
        float fieldOfView, Vector3 eye,
        WorldRenderOptions options)
    {
        _selectionMasks.Clear();
        if (width > 0 && height > 0)
        {
            if (_selectionDraws.Count > 0)
            {
                foreach (var group in OutlineGroups(outlines))
                {
                    _maskDraws.Clear();
                    foreach (var d in _selectionDraws)
                        if (group.Keys.Contains(d.Key)) _maskDraws.Add(d);
                    if (_maskDraws.Count > 0) DrawSelectionMask((group.Floor, group.Colour), width, height, view, fieldOfView, eye, options);
                }
            }

            if (_ghostOutlineDraws.Count > 0) DrawGhostOutlineMasks(width, height, view, fieldOfView, eye, options);
        }

        _selectionDraws.Clear();
        _ghostOutlineDraws.Clear();
        _maskDraws.Clear();
    }

    /// <summary>
    /// Emits post-process masks for Meitou build mode ghosts and usage-node markers, grouped by state (queued brass, selected brass-light, blocked red,
    /// valid green, usage-node marker green).
    /// </summary>
    void DrawGhostOutlineMasks(int width, int height, Matrix4x4 view, float fieldOfView, Vector3 eye, WorldRenderOptions options)
    {
        ReadOnlySpan<(GhostState State, Vector4 Colour, int Ghost)> states =
        [
            (GhostState.Queued, new Vector4(0.76f, 0.62f, 0.36f, 0.92f), 0),
            (GhostState.QueuedSelected, new Vector4(0.96f, 0.84f, 0.52f, 1.0f), 0),
            (GhostState.Invalid, new Vector4(0.95f, 0.30f, 0.24f, 1.0f), 0),
            (GhostState.Valid, new Vector4(0.36f, 0.98f, 0.50f, 1.0f), 0),
            (GhostState.UseNode, new Vector4(0.30f, 0.96f, 0.44f, 0.92f), BatchKind.GhostMarker),
        ];
        foreach (var (state, colour, ghost) in states)
        {
            _maskDraws.Clear();
            foreach (var (s, draw) in _ghostOutlineDraws)
                if (s == state) _maskDraws.Add(draw);
            if (_maskDraws.Count > 0)
                DrawSelectionMask((float.MinValue, colour), width, height, view, fieldOfView, eye, options, outlineOnly: true, ghost: ghost);
        }
    }

    /// <summary>
    /// The masks <paramref name="outlines"/> make: one for each floor and colour, holding every outlined building with both, in the order each pair
    /// first comes (the selected and hovered buildings, each at its own floor, keep a mask apiece; the mods' objects, all uncut, one a colour).
    /// </summary>
    internal static List<(float Floor, Vector4 Colour, HashSet<string> Keys)> OutlineGroups(
        IReadOnlyList<(string Key, float Floor, Vector4 Colour)> outlines)
    {
        var groups = new List<(float Floor, Vector4 Colour, HashSet<string> Keys)>();
        foreach (var (key, floor, colour) in outlines)
        {
            int at = groups.FindIndex(g => g.Floor == floor && g.Colour == colour);
            if (at < 0) groups.Add((floor, colour, [key]));
            else groups[at].Keys.Add(key);
        }

        return groups;
    }

    /// <summary>
    /// One mask from its buildings' draws (<see cref="_maskDraws"/>), into the next free target.
    /// </summary>
    void DrawSelectionMask((float Floor, Vector4 Colour) outline, int width, int height, Matrix4x4 view, float fieldOfView, Vector3 eye,
        WorldRenderOptions options, bool outlineOnly = false, int ghost = 0)
    {
        var (near, far, spheres) = SelectionPlanes(eye);
        var projection = DepthConvention.Perspective(fieldOfView, width / (float)height, near, far);
        var (colourTarget, depthTarget) = SelectionTarget(_selectionMasks.Count, width, height);
        var counters = (DrawCalls, DrawnTriangles, untexturedDraws: _untexturedDraws);
        BatchSelection(ghost);
        RecordSelection(PassTargets.Of(colourTarget, depthTarget), SelectionView(view * projection, eye, outline.Floor), options);
        (DrawCalls, DrawnTriangles, _untexturedDraws) = counters;
        _selectionMasks.Add(new HoverMask(colourTarget, depthTarget, near, far, outline.Colour, spheres) { OutlineOnly = outlineOnly });
    }

    /// <summary>
    /// How far above its floor the outline starts: the floor's own top (the slab's, at the building's height) is left out with what is below it.
    /// </summary>
    const float FloorClearance = 1;

    /// <summary>
    /// The mask's view: one cut volume with no footprint edges, everything at or below <paramref name="floor"/> + <see cref="FloorClearance"/>, which
    /// the draws (all cut, <see cref="BatchSelection"/>) leave out: the foundations, piers and the base slab the building stands on, hidden or not,
    /// get no outline.
    /// </summary>
    ViewConstants SelectionView(Matrix4x4 viewProjection, Vector3 eye, float floor)
    {
        bool cut = float.IsFinite(floor) && floor > -1e20f;
        var view = new ViewConstants
        {
            ViewProjection = EyeRelative(viewProjection, eye),
            Eye = eye,
            LightDir = _lastLightDir,
            CutVolumes = cut ? 1u : 0u,
        };
        if (cut) view.CutRanges[0] = new Vector4(0, 0, float.MinValue, floor + FloorClearance);
        return view;
    }

    /// <summary>
    /// <paramref name="viewProjection"/> (a world view's, with its translation) for the object programs, which project a vertex less the eye
    /// (BuildingLodShaders, docs/render-objects.md "Precision"), as <see cref="Draw"/> gives them: without this the mask drew every object
    /// displaced by the eye's position, off the picture, so no building or object outline ever showed.
    /// </summary>
    internal static Matrix4x4 EyeRelative(Matrix4x4 viewProjection, Vector3 eye) => Matrix4x4.CreateTranslation(eye) * viewProjection;

    /// <summary>
    /// The mask's instances' bounding spheres and the planes round them, as the characters' masks have theirs.
    /// </summary>
    (float Near, float Far, List<(Vector3 Centre, float Radius)> Spheres) SelectionPlanes(Vector3 eye)
    {
        var spheres = new List<(Vector3 Centre, float Radius)>(_maskDraws.Count);
        float near = float.MaxValue, far = 0;
        foreach (var d in _maskDraws)
        {
            spheres.Add((d.Centre, d.Radius));
            float distance = Vector3.Distance(eye, d.Centre);
            (near, far) = (Math.Min(near, distance - d.Radius * 2), Math.Max(far, distance + d.Radius * 2));
        }
        return (Math.Max(0.25f, near), far, spheres);
    }

    /// <summary>
    /// The mask's draws as the only batches, all cut (<see cref="SelectionView"/>), their matrices in this frame's constants (the frame's next
    /// <see cref="Draw"/> starts its own from nothing).
    /// </summary>
    void BatchSelection(int ghost = 0)
    {
        foreach (var b in _batchMap.Values) b.Count = 0;
        _active.Clear();
        foreach (var d in _maskDraws) AddLevels(d.Gpu, d.Materials, d.Blend, d.M, d.Weight, d.Near, d.BackCull, d.Site, cut: true, ghost: ghost);
        UploadInstances();
    }

    /// <summary>
    /// The batches into the mask, cleared to nothing in the scene's depth convention (the outline reads its depth as the scene's).
    /// </summary>
    void RecordSelection(PassTargets target, in ViewConstants view, WorldRenderOptions options)
    {
        var cmd = Gpu.BeginNative("selection mask");
        cmd.BeginRendering(new RenderingDesc(
            target.Colour with { Load = LoadOp.Clear, Clear = new ClearColour(0f, 0f, 0f, 0f) },
            target.Depth with { Load = LoadOp.Clear, DepthClear = DepthConvention.Clear }, target.Width, target.Height));
        Gpu.BeginHostPass(cmd, target, DrawState.SceneDepth(target.Formats));
        PrepareDraws(options, wire: false);
        RecordDraws(ColourProg(), wire: false, in view, default);
        Gpu.EndHostPass(cmd);
        cmd.EndRendering();
        Gpu.EndNative(cmd);
        foreach (var b in _active) b.Count = 0;
        _active.Clear();
    }

    /// <summary>
    /// Mask <paramref name="index"/>'s targets, made again at a new size (the characters' masks' formats).
    /// </summary>
    (GpuTexture Colour, GpuTexture Depth) SelectionTarget(int index, int width, int height)
    {
        if (index < _selectionTargets.Count)
        {
            var made = _selectionTargets[index];
            if (made.Colour.Desc.Width == width && made.Colour.Desc.Height == height) return made;
            made.Colour.Dispose();
            made.Depth.Dispose();
        }
        var colour = Gpu.CreateTexture(new TextureDesc(InternalFormat.Srgb8Alpha8, width, height, Use: TextureUse.Sampled | TextureUse.ColourTarget,
            Name: "selection mask"));
        var depth = Gpu.CreateTexture(new TextureDesc(InternalFormat.DepthComponent24, width, height,
            Use: TextureUse.Sampled | TextureUse.DepthTarget,
            Name: "selection mask depth"));
        if (index < _selectionTargets.Count) _selectionTargets[index] = (colour, depth);
        else _selectionTargets.Add((colour, depth));
        return (colour, depth);
    }

    /// <summary>
    /// Frees the mask targets and forgets the masks.
    /// </summary>
    void DisposeSelection()
    {
        foreach (var (colour, depth) in _selectionTargets)
        {
            colour.Dispose();
            depth.Dispose();
        }
        _selectionTargets.Clear();
        _selectionMasks.Clear();
    }
}