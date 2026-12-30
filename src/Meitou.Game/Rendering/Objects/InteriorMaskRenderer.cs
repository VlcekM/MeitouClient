using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Data.Ogre;
using Meitou.Data.World;
using Meitou.Game.Host.WorldSync;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Sky;

namespace Meitou.Game.Rendering.Objects;

/// <summary>
/// A drawn interior mask as a box: <see cref="ToBox"/> takes a world point to the mesh's own space, where its bounds are <see cref="Min"/>,
/// <see cref="Max"/>; <see cref="Centre"/> and <see cref="Radius"/> are its sphere in the world.
/// </summary>
public readonly record struct InteriorMaskCut(Matrix4x4 ToBox, Vector3 Min, Vector3 Max, Vector3 Centre, float Radius)
{
    /// <summary>
    /// The cut of a mask placed by <paramref name="node"/> (<paramref name="toBox"/> its inverse) with mesh bounds <paramref name="min"/>,
    /// <paramref name="max"/>: the sphere's radius scaled by the node's largest axis.
    /// </summary>
    internal static InteriorMaskCut Of(in Matrix4x4 node, in Matrix4x4 toBox, Vector3 min, Vector3 max)
    {
        float xScale = new Vector3(node.M11, node.M12, node.M13).Length();
        float yScale = new Vector3(node.M21, node.M22, node.M23).Length();
        float zScale = new Vector3(node.M31, node.M32, node.M33).Length();
        float scale = MathF.Max(xScale, MathF.Max(yScale, zScale));

        return new InteriorMaskCut(toBox, min, max, Vector3.Transform((min + max) * 0.5f, node), (max - min).Length() * 0.5f * scale);
    }
}

/// <summary>
/// The interior cut (docs/render-interior-cut.md): the <c>interior mask</c> meshes of the buildings near the eye drawn into a depth range of the main
/// view, nearest front face (R) and farthest back face (A) as view depth + 1, which the terrain, the foliage and the map features read to leave out
/// their fragments inside a building (the game's <c>InteriorMask</c> compositor node and <c>rt_interiormask</c>). Drawn before the scene, at the
/// scene's size, with its camera.
/// </summary>
public sealed unsafe class InteriorMaskRenderer : IDisposable
{
    #region Setup

    /// <summary>
    /// The clear of the front channel: no front face here (half float's largest is 65504).
    /// </summary>
    public const float NoFront = 65000;

    /// <summary>
    /// The GLSL that reads the mask. <c>interiorFromEye(range, depth)</c>: the stretch before the ray's first exit, while the eye is in a mask
    /// (<see cref="Record"/>). <c>interiorFront(range)</c>: the mask's R as the game's (0 where no face of its R pass is: the half float keeps
    /// <see cref="NoFront"/> as 64992 or 65024, so anything above 64500 is it). R at <see cref="ShutFront"/> is a far face of a mask that may not
    /// cut from the eye and no near face: nothing is cut there. With no face at all A is 0 and nothing is cut either way.
    /// </summary>
    internal const string FrontGlsl = """
        float interiorFront(vec4 range) { return range.r > 64500.0 ? 0.0 : range.r > 60000.0 ? 1.0e9 : range.r; }
        // Whether depth lies in the mask before the ray leaves it for the first time. b holds that depth, positive, while the eye is in a mask. Where a
        // near face comes before it, the ray starts outside the mask.
        bool interiorFromEye(vec4 range, float depth) { return range.b > 0.0 && range.b < range.r && depth < range.b; }

        """;

    /// <summary>
    /// What the A pass writes to R for a mask that may not cut from the eye (<see cref="Fragment"/>): exact in a half float, above any view depth
    /// and under <see cref="NoFront"/>, so a near face's depth (min blend) still wins.
    /// </summary>
    const float ShutFront = 64000;

    /// <summary>
    /// How far behind a mask's floor the cut reaches, along the view (<see cref="CutUnderFloor"/>).
    /// </summary>
    const string UnderFloor = "24.0";

    /// <summary>
    /// Meitou: the cut also takes what lies just under a mask's floor (docs/render-interior-cut.md); off, the game's rule alone.
    /// </summary>
    public static bool CutUnderFloor { get; set; } = true;

    /// <summary>
    /// How far from the eye (X/Z, to the building's footprint) masks are drawn.
    /// </summary>
    const float Range = 3000;

    /// <summary>
    /// The vertex stage: a mask mesh's position through <c>uMvp</c>.
    /// </summary>
    const string Vertex = """
        #version 330 core
        layout(location = 0) in vec3 aPos;
        uniform mat4 uMvp;
        uniform mat4 uNode;   // the mask's place relative to the eye
        out vec3 vRel;
        void main() { vRel = (uNode * vec4(aPos, 1.0)).xyz; gl_Position = uMvp * vec4(aPos, 1.0); }
        """;

    /// <summary>
    /// A face writes its view depth + 1 (the game's value, interiormask.hlsl) to r and a; which of the two is kept is its pass's culling and
    /// colour mask (<see cref="Record"/>), as the game's two passes do: the faces its R pass draws (culling anticlockwise: the mesh's back side)
    /// to R (min blend: the nearest), the others to A (max blend: the farthest). Where only A's faces are seen (the eye inside the mask, or
    /// looking in through an open side) R keeps <see cref="NoFront"/>, which the readers take as the game's 0 there (<see cref="FrontGlsl"/>):
    /// cut from the eye. That holds only for a mask the game would have or the eye is in: the game makes a mask only while its building is open,
    /// and Meitou draws every loaded one, so a closed building's mask seen through an open side (the Hive Commune Hut's doorway) cut its doorway's
    /// shape out of the leaves and rain in front (#2114). The A pass of such a mask writes <see cref="ShutFront"/> to R (<c>uFarFront</c>; 0 in
    /// the R pass, which writes the depth), which the readers take as no cut where no near face is.
    /// </summary>
    const string Fragment = """
        #version 330 core
        out vec4 fragColour;
        in vec3 vRel;
        uniform float uFloor;
        uniform int uOpen;    // what b keeps. 1: the farthest face of a building in the interior view (its roof hidden), negative, for the particles.
                              // 2: the nearest face of the A pass, for an eye in the mask (the R pass writes above it). 0: nothing.
        uniform float uFarFront; // the A pass's r (NoFront: none, ShutFront: no cut from the eye); 0: the R pass, r is the depth
        void main()
        {
            float w = 1.0 / gl_FragCoord.w + 1.0;
            // g: the farthest face that lies flat below the eye, negative (the min blend keeps the farthest): the mask's floor, which the cut
            // reaches under (Cut).
            vec3 n = cross(dFdx(vRel), dFdy(vRel));
            bool flat_ = uFloor > 1.5 ? true : uFloor > 0.5 && abs(n.y) > 0.7 * length(n) && vRel.y < 0.0;
            float b = uOpen == 2 ? (uFarFront > 0.0 ? w : 65000.0) : uOpen == 1 ? -w : 0.0;
            fragColour = vec4(uFarFront > 0.0 ? uFarFront : w, flat_ ? -w : 0.0, b, w);
        }
        """;

    /// <summary>
    /// The context the target, meshes and draws go through.
    /// </summary>
    readonly IGpuContext _gpu;

    /// <summary>
    /// The objects renderer, which lists the loaded buildings' masks near the eye and finds the mask mesh files.
    /// </summary>
    readonly WorldObjectRenderer _objects;

    /// <summary>
    /// The mask program (GL source, recorded natively through <see cref="_segment"/>).
    /// </summary>
    readonly LegacyProgram _program;

    /// <summary>
    /// The native segment the mask draws are recorded in.
    /// </summary>
    readonly NativeSegment _segment;

    /// <summary>
    /// The program's <c>uMvp</c>, <c>uNode</c>, <c>uFloor</c>, <c>uOpen</c> and <c>uFarFront</c> uniforms.
    /// </summary>
    readonly UniformHandle _mvp, _node, _floor, _open, _farFront;

    /// <summary>
    /// The mask meshes' vertex input: one position stream, 12 bytes a vertex.
    /// </summary>
    readonly VertexArrayBindings _vertexSource;

    /// <summary>
    /// One mask mesh's draw: its vertices and their count, its matrices, what B keeps of it (<c>uOpen</c>) and whether an open side of it cuts from
    /// the eye (its building is in the interior view or the mask holds the eye).
    /// </summary>
    readonly record struct MaskDraw(GpuBuffer Vertices, int Count, Matrix4x4 Mvp, Matrix4x4 Node, int Open, bool FromEye);

    /// <summary>
    /// The mask meshes the R pass drew this frame, for the A pass to draw again.
    /// </summary>
    readonly List<MaskDraw> _draws = [];

    /// <summary>
    /// This frame's buildings with masks near the eye.
    /// </summary>
    readonly List<InteriorVolume> _near = [];

    /// <summary>
    /// This frame's drawn masks' X/Z boxes (<see cref="Boxes"/>).
    /// </summary>
    readonly List<(Vector2 Min, Vector2 Max)> _boxes = [];

    /// <summary>
    /// The building of each box in <see cref="_boxes"/> (its placement id).
    /// </summary>
    readonly List<string> _boxOwners = [];

    /// <summary>
    /// The cut-out volumes of the masks this frame drew, as the traced scenes take them.
    /// </summary>
    readonly List<InteriorMaskCut> _cuts = [];

    /// <summary>
    /// The buildings whose masks this frame drew (<see cref="Drew"/>).
    /// </summary>
    readonly HashSet<string> _drawnOwners = new(StringComparer.Ordinal);

    /// <summary>
    /// This frame's buildings near the eye whose ground is kept inside (<see cref="ApplyHeldGround"/>).
    /// </summary>
    readonly List<InteriorVolume> _heldGround = [];

    /// <summary>
    /// Packed held-ground volumes (<see cref="ViewConstants.CutVolumes"/>) for the terrain colour shaders.
    /// </summary>
    uint _heldVolumes;

    /// <summary>
    /// Packed held-ground height ranges (<see cref="ViewConstants.CutRanges"/>).
    /// </summary>
    CutVolumeArray _heldRanges;

    /// <summary>
    /// Packed held-ground footprint planes (<see cref="ViewConstants.CutPlanes"/>).
    /// </summary>
    CutPlaneArray _heldPlanes;

    /// <summary>
    /// The target (RGBA16F, the scene's size), kept while the size holds.
    /// </summary>
    GpuTexture? _target;

    /// <summary>
    /// The target's bindless entry, made when first read and freed when the target is remade.
    /// </summary>
    (GpuTexture Texture, uint Index)? _bindless;

    /// <summary>
    /// Makes the mask program, its segment and its vertex input.
    /// </summary>
    internal InteriorMaskRenderer(IGpuContext gpu, WorldObjectRenderer objects)
    {
        this._gpu = gpu;
        this._objects = objects;
        _program = LegacyProgram.Create(gpu, Vertex, Fragment, "interior mask");
        _segment = new NativeSegment(gpu, _program, PrimitiveType.Triangles, "interior mask");
        _mvp = _program.Uniform("uMvp");
        _node = _program.Uniform("uNode");
        _floor = _program.Uniform("uFloor");
        _open = _program.Uniform("uOpen");
        _farFront = _program.Uniform("uFarFront");
        _vertexSource = new VertexArrayBindings([new LegacyProgram.Attribute(default, InternalFormat.Rgb32F, 12, false)], default);
    }

    #endregion

    #region Public state

    /// <summary>
    /// Whether the last <see cref="Record"/> drew a mask: only then do <see cref="Index"/> and <see cref="Boxes"/> apply.
    /// </summary>
    public bool Active { get; private set; }

    /// <summary>
    /// Whether the eye was in a mask at the last <see cref="Record"/>: B then keeps the nearest face of the A pass (<c>interiorFromEye</c>).
    /// </summary>
    bool _holdsEye;

    /// <summary>
    /// Whether the eye was in the mask of a building in the interior view (<see cref="WorldObjectRenderer.CutRainOverViewed"/> on) at the last
    /// <see cref="Record"/>: B does not hold that building's farthest face then, and the rain over it is cut up to A.
    /// </summary>
    internal bool EyeInOpen { get; private set; }

    /// <summary>
    /// The depth range's bindless 2D index (valid while <see cref="Active"/>).
    /// </summary>
    public uint Index => _bindless?.Index ?? 0;

    /// <summary>
    /// The depth range to bind as a plain sampler, with its size (valid while <see cref="Active"/>; the particles read it so).
    /// </summary>
    internal (SampledTexture Texture, int Width, int Height)? DepthRange =>
        Active && _target is { } target ? (new SampledTexture(Nearest(), target.View()), target.Desc.Width, target.Desc.Height) : null;

    /// <summary>
    /// The drawn buildings' mask meshes' X/Z bounds: terrain patches outside all of them need no cut.
    /// </summary>
    public IReadOnlyList<(Vector2 Min, Vector2 Max)> Boxes => _boxes;

    /// <summary>
    /// The drawn masks as boxes in their building's space (the last <see cref="Record"/>'s): what the traced sun's grass leaves out
    /// (<see cref="Gi.TracedGrass"/>).
    /// </summary>
    public IReadOnlyList<InteriorMaskCut> Cuts => _cuts;

    /// <summary>
    /// The meshes drawn by the last <see cref="Record"/>.
    /// </summary>
    public int Drawn { get; private set; }

    /// <summary>
    /// Whether the X/Z rectangle [<paramref name="min"/>, <paramref name="max"/>] overlaps a drawn mask's box (false while not <see cref="Active"/>).
    /// </summary>
    public bool Overlaps(Vector2 min, Vector2 max)
    {
        if (!Active) return false;
        foreach (var (lo, hi) in _boxes)
            if (min.X <= hi.X && max.X >= lo.X && min.Y <= hi.Y && max.Y >= lo.Y) return true;
        return false;
    }

    /// <summary>
    /// Whether a sphere's X/Z square overlaps a drawn mask's box.
    /// </summary>
    public bool Overlaps(Vector3 centre, float radius) =>
        Overlaps(new Vector2(centre.X - radius, centre.Z - radius), new Vector2(centre.X + radius, centre.Z + radius));

    /// <summary>
    /// Whether a sphere's X/Z square overlaps the drawn mask box of a building in <paramref name="buildings"/> (by placement id).
    /// </summary>
    public bool Overlaps(Vector3 centre, float radius, IReadOnlyDictionary<string, int> buildings)
    {
        if (!Active) return false;
        for (int i = 0; i < _boxes.Count; i++)
        {
            var (lo, hi) = _boxes[i];
            if (centre.X - radius <= hi.X && centre.X + radius >= lo.X
                && centre.Z - radius <= hi.Y && centre.Z + radius >= lo.Y && buildings.ContainsKey(_boxOwners[i])) return true;
        }
        return false;
    }

    /// <summary>
    /// Whether the last <see cref="Record"/> drew a mask of the building <paramref name="placementId"/>.
    /// </summary>
    public bool Drew(string placementId) => _drawnOwners.Contains(placementId);

    #endregion

    #region Cut

    /// <summary>
    /// Turns the cut on in <paramref name="view"/> (programs made with <see cref="WithCut"/> on <see cref="ViewConstants"/>) when
    /// <paramref name="cut"/> drew a mask.
    /// </summary>
    internal static void Apply(ref ViewConstants view, InteriorMaskRenderer? cut)
    {
        if (cut is not { Active: true }) return;
        view.InteriorMask = cut.Index;
        view.InteriorCut = 1;
    }

    /// <summary>
    /// Writes the held-ground interior hulls into <paramref name="view"/>'s cut-volume fields so terrain inside them is shaded as an interior.
    /// </summary>
    internal void ApplyHeldGround(ref ViewConstants view)
    {
        if (_heldVolumes == 0) return;
        view.CutVolumes = _heldVolumes;
        view.CutRanges = _heldRanges;
        view.CutPlanes = _heldPlanes;
    }

    /// <summary>
    /// The cut a fragment program runs first (docs/render-interior-cut.md): while <c>uInteriorCut</c>, a fragment whose view depth lies between the
    /// nearest and the farthest interior-mask face at its pixel (depth + 1) is left out, as the game's shaders <c>clip</c> against
    /// <c>rt_interiormask</c>.
    /// </summary>
    static readonly string Cut = $$"""
            if (uInteriorCut)
            {
                vec4 interiorRange = texelFetch(uInteriorMask, ivec2(gl_FragCoord.xy), 0);
                float interiorDepth = 1.0 / gl_FragCoord.w;
                // Under the mask's floor too (its farthest face here is one, kept in g by the mask's pass): the ground between the floor's boards and
                // the mask's bottom, a hump of terrain with its grass coming through a floor (Meitou; the game's rule ends 1 unit behind the face).
                // Only where a floor face is (g < 0): a pixel no mask face covers (g = a = 0) would otherwise cut everything nearer than the
                // reach (#1411).
                bool interiorFloor = interiorRange.g < 0.0 && -interiorRange.g >= interiorRange.a - 0.3;
                float interiorBack = interiorFloor ? interiorRange.a + {{UnderFloor}} : interiorRange.a;
                if (interiorDepth < interiorBack && interiorDepth > interiorFront(interiorRange)
                    || interiorFromEye(interiorRange, interiorDepth)) discard;
            }
        """;

    /// <summary>
    /// <paramref name="fragment"/> (a legacy GLSL text) with <see cref="Cut"/> at the top of its <c>main</c> and its two uniforms declared, for
    /// <see cref="NativeShaders.Port"/> to map (<c>uInteriorMask</c> a 2D texture, <c>uInteriorCut</c> a bool expression).
    /// </summary>
    internal static string WithCut(string fragment)
    {
        var main = System.Text.RegularExpressions.Regex.Match(fragment, @"void\s+main\s*\(\s*\)\s*\{",
            System.Text.RegularExpressions.RegexOptions.RightToLeft);
        if (!main.Success) throw new InvalidOperationException("InteriorMaskRenderer.WithCut: no main() in the fragment text.");
        string result = fragment.Insert(main.Index + main.Length, "\n" + Cut);
        return fragment.Contains("uniform sampler2D uInteriorMask;", StringComparison.Ordinal)
            ? result
            : result.Insert(main.Index, "uniform sampler2D uInteriorMask;\nuniform bool uInteriorCut;\n" + FrontGlsl);
    }

    #endregion

    #region Recording

    /// <summary>
    /// Draws the masks of the buildings near <paramref name="eye"/> with the main view's eye-relative <paramref name="viewProjection"/> (RenderOrigin)
    /// into a target of the scene's size.
    /// </summary>
    public void Record(Matrix4x4 viewProjection, Vector3 eye, int width, int height)
    {
        Active = false;
        Drawn = 0;
        _boxes.Clear();
        _boxOwners.Clear();
        _drawnOwners.Clear();
        _cuts.Clear();
        _heldGround.Clear();
        _heldVolumes = 0;
        EyeInOpen = false;
        if (width <= 0 || height <= 0) return;
        _objects.InteriorMasks(eye, Range, _near, _heldGround);
        PackHeldGround(eye);
        _holdsEye = KeepMasksHoldingEye(eye);
        if (_near.Count == 0) return;
        var target = EnsureTarget(width, height);
        var cmd = _gpu.BeginNative("interior mask");
        var viewport = new PixelViewport(0, 0, width, height, 0, 1);
        var t = PassTargets.Of(target, null).At(viewport);
        t = t with { Colour = t.Colour with { Load = LoadOp.Clear, Clear = new ClearColour(NoFront, 0f, _holdsEye ? NoFront : 0f, 0f) } };
        cmd.BeginRendering(t.Rendering);

        // Min on the colour (the nearest face), max on the alpha (the farthest); no depth test (the game's target has no depth). Two culled
        // passes as the game's, never one unculled draw told apart by gl_FrontFacing: an AMD driver (RX 7600, 26.8.1) drops the eye-facing
        // faces of an unculled draw here every other frame, so R kept NoFront and rocks in front of a building were cut from the eye (#2094).
        var blend = new BlendState(true, BlendingFactor.One, BlendingFactor.One, BlendOperation.Min, BlendOperation.Max);
        _draws.Clear();
        BeginPass(cmd, t, DrawState.For(t.Formats, _gpu.DepthClamp, CullMode.Front, blend: blend, mask: ColorMask.R | ColorMask.G | ColorMask.B));

        // eye-relative: camera-relative placement keeps the precision far from the origin
        var relative = viewProjection;
        foreach (var v in _near) DrawVolume(cmd, v, eye, relative);
        var all = ColorMask.R | ColorMask.G | ColorMask.B | ColorMask.A;
        BeginPass(cmd, t, DrawState.For(t.Formats, _gpu.DepthClamp, CullMode.Back, blend: blend, mask: all));
        foreach (var d in _draws) DrawMesh(cmd, d, d.FromEye ? NoFront : ShutFront);
        cmd.EndRendering();
        cmd.Order();
        _gpu.EndNative(cmd);
        if (Drawn == 0) return;
        RegisterBindless(target);
        Active = true;
    }

    /// <summary>
    /// While the eye is inside a building with a mask (<see cref="HoldsEye"/>), leaves only the buildings whose masks hold it in
    /// <see cref="_near"/> (docs/render-interior-cut.md "Meitou"): another building's mask behind the room's wall would put its near face into R
    /// and start the cut there instead of at the eye, so the room's dust showed in that building's outline (#1449). Returns whether one holds it.
    /// </summary>
    bool KeepMasksHoldingEye(Vector3 eye)
    {
        if (!_near.Exists(v => HoldsEye(v, eye))) return false;

        _near.RemoveAll(v => !HoldsEye(v, eye));
        return true;
    }

    /// <summary>
    /// Packs up to four nearest held-ground hulls (32 footprint edges in all) for <see cref="ApplyHeldGround"/>.
    /// </summary>
    void PackHeldGround(Vector3 eye)
    {
        if (_heldGround.Count == 0) return;
        if (_heldGround.Count > 1) _heldGround.Sort((a, b) => a.Distance(eye).CompareTo(b.Distance(eye)));
        int volumes = 0, planes = 0;
        foreach (var v in _heldGround)
        {
            if (volumes == 4) break;
            var f = v.Footprint;
            if (f.Length < 3 || planes + f.Length > 32) continue;
            _heldRanges[volumes++] = new Vector4(planes, f.Length, v.YMin, v.YMax);
            for (int i = 0; i < f.Length; i++)
            {
                var e = f[(i + 1) % f.Length] - f[i];
                var n = e.LengthSquared() > 1e-8f ? Vector2.Normalize(new Vector2(-e.Y, e.X)) : Vector2.Zero;
                _heldPlanes[planes++] = new Vector4(n, Vector2.Dot(n, f[i]), 0);
            }
        }
        _heldVolumes = (uint)volumes;
    }

    /// <summary>
    /// Whether <paramref name="eye"/> is inside <paramref name="volume"/>: in its indoor space as the interior view takes a point to be
    /// (<see cref="InteriorVolume.Contains"/> by <see cref="InteriorView.InsideMargin"/>, the trigger's shapes) and within the bounds of one of
    /// its mask meshes, in the building's space. The bounds alone are no test: a Y-House's mask box takes in the street between its arms, and an
    /// eye there dropped the masks of the buildings beside it, so their terrain came through their floors (#2343). Not the mask mesh itself:
    /// most are open (the Storm House's has 3 open edges), so a count of its faces above the eye is no test either.
    /// </summary>
    bool HoldsEye(InteriorVolume volume, Vector3 eye)
    {
        if (!volume.Contains(eye, InteriorView.InsideMargin) || !Matrix4x4.Invert(volume.Node, out var toBox)) return false;

        var p = Vector3.Transform(eye, toBox);
        foreach (var path in volume.MaskMeshes)
            if (Mesh(path) is { Vertices: not null } mesh && Vector3.Clamp(p, mesh.Min, mesh.Max) == p) return true;
        return false;
    }

    /// <summary>
    /// The target of the scene's size: kept while the size holds, remade (and its bindless index freed) when it does not.
    /// </summary>
    GpuTexture EnsureTarget(int width, int height)
    {
        if (_target is { } kept && kept.Desc.Width == width && kept.Desc.Height == height) return kept;

        if (_bindless is { } old) _gpu.Bindless.Free(BindlessKind.Texture2D, old.Index);
        _bindless = null;
        _target?.Dispose();
        _target = _gpu.CreateTexture(new TextureDesc(InternalFormat.Rgba16F, width, height, Use: TextureUse.ColourTarget | TextureUse.Sampled,
            Name: "interior mask"));
        return _target;
    }

    /// <summary>
    /// Sets <paramref name="state"/> and its pipeline for the mask draws that follow.
    /// </summary>
    void BeginPass(IGpuCommandList cmd, PassTargets t, DrawState state)
    {
        state.Record(cmd, t);
        cmd.BindPipeline(_segment.Get(state, t.Formats, _vertexSource));
    }

    /// <summary>
    /// Draws one mask mesh with the pass's state; <paramref name="farFront"/> is what it writes to R (0: its depth, the R pass).
    /// </summary>
    void DrawMesh(IGpuCommandList cmd, MaskDraw d, float farFront)
    {
        Matrix4x4 mvp = d.Mvp, node = d.Node;
        _program.Set(_mvp, in mvp);
        _program.Set(_node, in node);
        _program.Set(_floor, CutUnderFloor ? 1f : 0f);
        _program.Set(_open, d.Open);
        _program.Set(_farFront, farFront);
        _program.Flush(cmd);
        cmd.BindVertexBuffers(0, [new GpuBufferBinding(d.Vertices, 0)]);
        cmd.Draw((uint)d.Count);
    }

    /// <summary>
    /// Draws the mask meshes of one building volume (placed by <paramref name="relative"/>) and keeps the X/Z box they cover.
    /// </summary>
    void DrawVolume(IGpuCommandList cmd, InteriorVolume v, Vector3 eye, Matrix4x4 relative)
    {
        var node = v.Node;
        node.Translation -= eye;
        var m = node * relative;
        bool any = false;
        bool viewed = _objects.InteriorView.ContainsKey(v.PlacementId);
        bool rainCut = _objects.CutRainOverViewed && viewed;
        int open = _holdsEye ? 2 : rainCut ? 1 : 0;
        bool fromEye = viewed || _holdsEye;
        var min = new Vector2(float.MaxValue);
        var max = new Vector2(float.MinValue);
        foreach (var path in v.MaskMeshes)
        {
            if (Mesh(path) is not { Vertices: { } buffer } mesh) continue;
            var draw = new MaskDraw(buffer.Handle, mesh.Count, m, node, open, fromEye);
            _draws.Add(draw);
            DrawMesh(cmd, draw, 0);
            Drawn++;
            any = true;
            if (Matrix4x4.Invert(v.Node, out var toBox)) _cuts.Add(InteriorMaskCut.Of(v.Node, toBox, mesh.Min, mesh.Max));
            for (int c = 0; c < 8; c++)
            {
                var corner = Vector3.Transform(new Vector3((c & 1) == 0 ? mesh.Min.X : mesh.Max.X, (c & 2) == 0 ? mesh.Min.Y : mesh.Max.Y,
                    (c & 4) == 0 ? mesh.Min.Z : mesh.Max.Z), v.Node);
                min = Vector2.Min(min, new Vector2(corner.X, corner.Z));
                max = Vector2.Max(max, new Vector2(corner.X, corner.Z));
            }
        }

        if (!any) return;
        _boxes.Add((min, max));
        _boxOwners.Add(v.PlacementId);
        _drawnOwners.Add(v.PlacementId);
        EyeInOpen |= _holdsEye && rainCut;
    }

    /// <summary>
    /// Registers the drawn target as a bindless texture, once per target (the fragment programs read the cut through it).
    /// </summary>
    void RegisterBindless(GpuTexture target)
    {
        if (_bindless is not { } known || known.Texture != target)
            _bindless = (target, _gpu.Bindless.Register(BindlessKind.Texture2D, new SampledTexture(Nearest(), target.View())));
    }

    #endregion

    #region Meshes and sampler

    /// <summary>
    /// A building's interior mask mesh, loaded once from the record's file (no vertices when not found or unreadable).
    /// </summary>
    sealed class MaskMesh
    {
        /// <summary>
        /// The positions (three floats a vertex; null: none).
        /// </summary>
        public DeviceBuffer? Vertices;

        /// <summary>
        /// The vertices to draw.
        /// </summary>
        public int Count;

        /// <summary>
        /// The bounds of the positions, in building space.
        /// </summary>
        public Vector3 Min, Max;
    }

    /// <summary>
    /// The mask meshes by the record's path (case-insensitive).
    /// </summary>
    readonly Dictionary<string, MaskMesh> _meshes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A mask mesh's triangles (positions, unindexed) on the GPU, read the first time it is asked for; null when it cannot be read.
    /// </summary>
    MaskMesh? Mesh(string recordPath)
    {
        if (_meshes.TryGetValue(recordPath, out var known)) return known;
        var mesh = new MaskMesh();
        _meshes[recordPath] = mesh;
        try
        {
            if (_objects.FindRecordFile(recordPath) is not { } path) return mesh;
            var ogre = OgreMeshReader.ReadFile(path);
            var data = new List<float>();
            foreach (var sub in ogre.SubMeshes)
            {
                if (sub.Operation != OgreOperationType.TriangleList
                    || (sub.VertexData ?? ogre.SharedVertexData) is not { } v
                    || v.ReadPositions() is not { } positions) continue;
                var indices = sub.Indices.Indices;
                for (int i = 0; i + 2 < indices.Length; i += 3)
                    for (int k = 0; k < 3; k++)
                    {
                        var p = positions[indices[i + k]];
                        (mesh.Min, mesh.Max) = data.Count == 0 ? (p, p) : (Vector3.Min(mesh.Min, p), Vector3.Max(mesh.Max, p));
                        data.AddRange([p.X, p.Y, p.Z]);
                    }
            }
            if (data.Count == 0) return mesh;
            mesh.Vertices = DeviceBuffer.Create(_gpu, sizeof(float) * (ulong)data.Count, BufferUse.Vertex, "interior mask mesh");
            using (var batch = _gpu.Uploads.Begin()) batch.Write(mesh.Vertices, 0, MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(data)));
            mesh.Count = data.Count / 3;
        }
        catch (Exception e) when (e is IOException or InvalidDataException)
        {
            Console.Error.WriteLine($"interior mask {recordPath} skipped: {e.Message}");
        }
        return mesh;
    }

    /// <summary>
    /// The nearest-filtering, edge-clamped sampler the target is read with.
    /// </summary>
    GpuSampler Nearest() => _gpu.Samplers.Get(SamplerDesc.Clamped(TextureMinFilter.Nearest, TextureMagFilter.Nearest));

    #endregion

    /// <summary>
    /// Frees the target's bindless entry, the target, the mask meshes and the program.
    /// </summary>
    public void Dispose()
    {
        if (_bindless is { } b) _gpu.Bindless.Free(BindlessKind.Texture2D, b.Index);
        _target?.Dispose();
        foreach (var m in _meshes.Values) m.Vertices?.Dispose();
        _program.Dispose();
    }
}