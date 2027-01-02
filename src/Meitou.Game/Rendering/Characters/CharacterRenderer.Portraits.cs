using System.Numerics;
using Meitou.Data.Characters;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using InternalFormat = Meitou.Game.Rendering.Gpu.InternalFormat;

namespace Meitou.Game.Rendering.Characters;

/// <summary>
/// A portrait the host wants this frame: the character by its draw-list key, the atlas cell to draw it in, and the number that turns its camera.
/// </summary>
public readonly record struct PortraitRequest(long Key, int Cell, uint Serial)
{
    /// <summary>
    /// Optional vertical camera target offset in model units (negative lowers the camera, e.g. for beard previews).
    /// </summary>
    public float VerticalOffset { get; init; }

    /// <summary>
    /// A front-facing crop centred and sized in fractions of the body's height.
    /// </summary>
    public (float Centre, float Height)? BodyFraming { get; init; }
}

/// <summary>
/// The squad portraits (docs/character-renderer.md "Portraits"): each requested character drawn into its cell of one atlas, from the camera the
/// original places by the race's <c>portrait distance</c> and <c>portrait offset</c> round the head bone, lit by its portrait key or the studio.
/// </summary>
internal sealed unsafe partial class CharacterRenderer
{
    /// <summary>
    /// The fog distance that marks a view lit by the original portrait key (<see cref="PortraitPose.KeyLight"/>) in <see cref="CharacterShaders"/>.
    /// </summary>
    internal const float PortraitKeyView = -6;

    /// <summary>
    /// A cell's pitch in pixels and the atlas's cells across and down. A portrait fills <see cref="PortraitSizeFor"/> of its cell from the corner:
    /// the original's 128 px faithfully, the whole 256 px enhanced (the squad bar shows them 120 to 230 px wide from 1080 to 4K lines, so a 128 px
    /// one is stretched and soft). The pitch stays when the look changes, so the interface keeps the same atlas.
    /// </summary>
    public const int PortraitCell = 256, FaithfulPortraitSize = 128, PortraitColumns = 16, PortraitRows = 19;
    /// <summary>
    /// The cells of the world's characters (the squads', the trade rows' and the conversation's): the first 17 rows, so the player's characters have
    /// at least the original's 256 (its 2048 px atlas of 128 px cells, docs/game/ui-screens.md "Portrait cells") besides the conversation's two. The
    /// cells after them show CHARACTER records for code mods (docs/character-renderer.md "Portraits"), from hidden instances the host lists.
    /// </summary>
    public const int LivePortraitCells = PortraitColumns * 17;

    /// <summary>
    /// The atlas's last cell, kept for the crafting Details mannequin (<see cref="Host.CraftItemPreviews"/>).
    /// </summary>
    public const int CraftPreviewCell = PortraitColumns * PortraitRows - 1;

    /// <summary>
    /// Whether the crafting cell shows the outfit <paramref name="key"/> asked for.
    /// </summary>
    public bool HasCraftPreview(long key) => _portraitShown.TryGetValue(CraftPreviewCell, out var shown) && shown.Key == key;
    /// <summary>
    /// How much of its cell a portrait fills under <paramref name="look"/> (<see cref="PortraitCell"/>).
    /// </summary>
    public static int PortraitSizeFor(PreviewLook look) => look.Enhanced ? PortraitCell : FaithfulPortraitSize;
    /// <summary>
    /// The maximum supersampling each way for enhanced portraits (<see cref="PreviewLook"/>): follows <see cref="PreviewLook.Supersample"/> up to 2×
    /// (512² with AA, 256² without), keeping a still crisp in a 256 px cell without the 16× pixel cost on low-end GPUs.
    /// </summary>
    const int PortraitMaxSupersample = 2;
    /// <summary>
    /// The vertical field of view of the portrait camera.
    /// </summary>
    const float PortraitFieldOfView = 25 * MathF.PI / 180;
    /// <summary>
    /// The live cells (<see cref="LivePortraitCells"/>) drawn in one frame, as the original's one (docs/character-renderer.md "Animals and
    /// portraits"): the other cells due wait their turn (<see cref="SelectPortraits"/>) instead of all being drawn in one frame (an enhanced portrait
    /// costs about 4 ms of GPU, so the squads screen's 256 took up to a second). Nothing is limited under a loading screen (<see cref="Covered"/>).
    /// </summary>
    const int PortraitsPerFrame = 1;
    /// <summary>
    /// Milliseconds a cell waits after noticing sharper streamed textures before redrawing, coalescing multi-step mip streaming into one redraw.
    /// </summary>
    const long PortraitRefreshDebounceMs = 500;
    /// <summary>
    /// Minimum milliseconds between texture-only portrait refreshes in play, so streaming upgrades never stall consecutive frames.
    /// </summary>
    const long PortraitRefreshCooldownMs = 250;
    /// <summary>
    /// The portraits whose finer textures are asked for at once (<see cref="RequestPortraitTextures"/>), so a full squads page streams them a few
    /// characters at a time instead of all together.
    /// </summary>
    const int PortraitsSharpened = 8;
    /// <summary>
    /// Texture budgets (<see cref="MipStreaming"/>, 5 s) a portrait may stay the first asked for before the next one is.
    /// </summary>
    const int PortraitSharpenPasses = 10;
    /// <summary>
    /// The request <see cref="RequestPortraitTextures"/> looks at first next time.
    /// </summary>
    int _portraitSharpenNext;
    /// <summary>
    /// The budgets <see cref="_portraitSharpenNext"/>'s portrait has been the first asked for.
    /// </summary>
    int _portraitSharpenPasses;

    /// <summary>
    /// The portraits to draw this frame (the host fills it before <see cref="Update"/>, which also poses these characters when they are out of
    /// range).
    /// </summary>
    public List<PortraitRequest> PortraitRequests { get; } = [];
    /// <summary>
    /// The characters this update poses even out of range: the portrait requests' and the stage's (<see cref="GatherPortraitKeys"/>).
    /// </summary>
    readonly HashSet<long> _portraitKeys = [];
    /// <summary>
    /// The live index drawn alone into a portrait, icon, stage or hover mask (-1: the world's views are drawn).
    /// </summary>
    int _portraitLive = -1;
    /// <summary>
    /// The portrait atlas (sRGB, <see cref="PortraitColumns"/> × <see cref="PortraitRows"/> cells), made on first use, and its depth, made on first
    /// faithful draw.
    /// </summary>
    GpuTexture? _portraitColour, _portraitDepth;
    /// <summary>
    /// <see cref="_portraitColour"/> with a clamped bilinear sampler.
    /// </summary>
    SampledTexture? _portraitSampled;

    // The enhanced portraits (Look): each drawn into this half-float square, then resolved into its cell of the atlas above.
    /// <summary>
    /// Milliseconds without an enhanced portrait draw before the half-float square and its depth are released.
    /// </summary>
    const long PortraitHdrIdleMs = 60_000;

    /// <summary>
    /// The enhanced portraits' half-float square and its depth (<see cref="PortraitSupersample"/> times a cell's size).
    /// </summary>
    GpuTexture? _portraitHdr, _portraitHdrDepth;
    /// <summary>
    /// <see cref="_portraitHdr"/> sampled for the resolve.
    /// </summary>
    SampledTexture _portraitHdrSampled;
    /// <summary>
    /// When <see cref="DrawEnhancedPortraits"/> last ran (<see cref="Environment.TickCount64"/>).
    /// </summary>
    long _portraitHdrUsedAt;

    /// <summary>
    /// The atlas (sRGB, transparent where no character is), made on first use. Render thread.
    /// </summary>
    public (GpuTexture Texture, SampledTexture Sampled) PortraitAtlas
    {
        get
        {
            if (_portraitColour is null)
            {
                int w = PortraitCell * PortraitColumns, h = PortraitCell * PortraitRows;
                _portraitColour = Gpu.CreateTexture(new TextureDesc(InternalFormat.Srgb8Alpha8, w, h,
                    Use: TextureUse.Sampled | TextureUse.ColourTarget, Name: "portraits"));
                _portraitSampled = new SampledTexture(Gpu.Samplers.Get(SamplerDesc.Clamped(TextureMinFilter.Linear, TextureMagFilter.Linear)),
                    _portraitColour.View());
                _cleared = false;
                _portraitShown.Clear();
            }
            return (_portraitColour, _portraitSampled!.Value);
        }
    }

    /// <summary>
    /// Whether the atlas has been cleared since it was made or the portraits' size last changed (<see cref="ClearWholeAtlas"/>).
    /// </summary>
    bool _cleared;

    /// <summary>
    /// Camera distance multiplier applied to squad bar portrait cells (<c>1.0</c> normal, <c>1.28</c> in overflow framing mode).
    /// </summary>
    float _squadPortraitDistanceScale = 1f;

    /// <summary>
    /// Camera distance multiplier for squad bar portrait cells; changing it invalidates cached squad portrait cells so they redraw cleanly.
    /// </summary>
    public float SquadPortraitDistanceScale
    {
        get => _squadPortraitDistanceScale;
        set
        {
            float clamped = Math.Clamp(value, 1f, 2f);
            if (MathF.Abs(clamped - _squadPortraitDistanceScale) < 0.001f) return;
            _squadPortraitDistanceScale = clamped;
            foreach (int cell in _portraitShown.Keys.Where(c => c < LivePortraitCells - 2).ToArray())
                _portraitShown.Remove(cell);
        }
    }

    /// <summary>
    /// The keys <see cref="Update"/> poses even out of range.
    /// </summary>
    void GatherPortraitKeys()
    {
        _portraitKeys.Clear();
        foreach (var r in PortraitRequests) _portraitKeys.Add(r.Key);
        if (StageRequest is { } stage) _portraitKeys.Add(stage.Key);
    }

    /// <summary>
    /// What a cell last showed: the character's key, the serial and vertical offset of its camera, its asset, its radius, the body regions the code
    /// mods' live layers hid and showed and its textures' images, so an unchanged cell is not drawn again.
    /// </summary>
    internal sealed record ShownPortrait(long Key, uint Serial, float VerticalOffset, CharacterAsset Asset, float Radius, BodyRegions HiddenRegions,
        BodyRegions ShownRegions, (GpuTexture? Image, bool Swizzled)[] Textures)
    {
        /// <summary>
        /// Whether this is <paramref name="request"/>'s character as it is now (<paramref name="asset"/>, <paramref name="radius"/>, the live
        /// layers' <paramref name="hidden"/> and <paramref name="shown"/> regions), but for its texture images: the same key, camera serial and
        /// offset, asset, radius and live regions.
        /// </summary>
        internal bool Shows(PortraitRequest request, CharacterAsset asset, float radius, BodyRegions hidden, BodyRegions shown) =>
            Key == request.Key && Serial == request.Serial && VerticalOffset == request.VerticalOffset && Asset == asset && Radius == radius
            && HiddenRegions == hidden && ShownRegions == shown;
    }
    /// <summary>
    /// The character, appearance and streamed texture images each cell last showed.
    /// </summary>
    readonly Dictionary<int, ShownPortrait> _portraitShown = [];
    /// <summary>
    /// The character whose picture each cell holds, by key: kept when <see cref="_portraitShown"/> drops a cell to have it drawn again, so a cell
    /// given to another character goes transparent instead of showing the last one's picture (<see cref="ClearOtherCharactersCells"/>).
    /// </summary>
    readonly Dictionary<int, long> _cellPictures = [];
    /// <summary>
    /// The due portraits drawn this frame, each with its character's live index (<see cref="SelectPortraits"/>).
    /// </summary>
    readonly List<(PortraitRequest Request, int Index)> _portraitsNow = [];
    /// <summary>
    /// Scratch: the due live cells waiting their turn, each with its turn (<see cref="PortraitTurn"/>), request, live index and whether it is a
    /// texture-only refresh.
    /// </summary>
    readonly List<(int Turn, PortraitRequest Request, int Index, bool Refresh)> _portraitTurns = [];
    /// <summary>
    /// When each cell first saw sharper streamed textures (<see cref="Environment.TickCount64"/>), for debouncing refreshes.
    /// </summary>
    readonly Dictionary<int, long> _portraitRefreshPending = [];
    /// <summary>
    /// When the last texture-only portrait refresh ran (<see cref="Environment.TickCount64"/>).
    /// </summary>
    long _lastPortraitRefreshMs;
    /// <summary>
    /// The still pose's bone palette and attach matrices (<see cref="PosePortrait"/>), grown as needed.
    /// </summary>
    Matrix4x4[] _portraitBones = [], _portraitAttach = [];
    /// <summary>
    /// Scratch: the still pose's layers (the idle at time 0 and the posture layers).
    /// </summary>
    readonly List<ActiveLayer> _portraitLayers = [];
    /// <summary>
    /// A portrait's posture clips in the original's order, each with the clip of the live layer whose slider it takes
    /// (<see cref="AddPortraitPostures"/>).
    /// </summary>
    static readonly (string Clip, string Slider)[] PortraitPostures =
        [("postures", "postures"), ("shoulder set", "neck set"), ("neck set", "shoulder set")];

    /// <summary>
    /// Draws the requested portraits into their cells (after <see cref="Update"/>, outside any pass). Like the original's, a portrait is a still: the
    /// character in its idle stance at its start and its posture layers, not its live animation. A cell is posed and drawn anew when its character or
    /// appearance (equipment) changes, or its size, camera serial or streamed textures change, in its turn (<see cref="SelectPortraits"/>); a
    /// character not posed this frame (not in the list) keeps what its cell last showed if it is its own picture.
    /// </summary>
    public void DrawPortraits()
    {
        if (PortraitRequests.Count == 0)
        {
            IdlePreviews();
            return;
        }

        var atlas = PortraitAtlas.Texture;   // made on first use
        if (!_cleared) ClearWholeAtlas(atlas);
        ClearOtherCharactersCells(atlas);
        SelectPortraits();
        if (_portraitsNow.Count == 0)
        {
            IdlePreviews();
            return;
        }

        if (_look.Enhanced) DrawEnhancedPortraits(atlas);
        else DrawFaithfulPortraits(atlas);
        IdlePreviews();
    }

    /// <summary>
    /// Releases idle preview targets (studio maps and the enhanced portrait square).
    /// </summary>
    void IdlePreviews()
    {
        IdleStudio();
        IdlePortraitHdr();
    }

    /// <summary>
    /// Releases the enhanced portraits' half-float square and depth after <see cref="PortraitHdrIdleMs"/> without an enhanced portrait draw.
    /// </summary>
    void IdlePortraitHdr()
    {
        if (_portraitHdr is null && _portraitHdrDepth is null) return;
        if (Environment.TickCount64 - _portraitHdrUsedAt < PortraitHdrIdleMs) return;

        DisposePortraitHdr();
    }

    /// <summary>
    /// Picks this frame's portraits (<see cref="_portraitsNow"/>) from the due requests (<see cref="Due"/>). The live cells wait their turn,
    /// <see cref="PortraitsPerFrame"/> a frame (<see cref="PortraitTurn"/>); a new or changed picture of a cell past them (code mods' records, the
    /// character editor's grid) and every due cell under a loading screen (<see cref="Covered"/>) are drawn at once.
    /// </summary>
    void SelectPortraits()
    {
        _portraitsNow.Clear();
        _portraitTurns.Clear();
        long now = Environment.TickCount64;
        for (int i = 0; i < PortraitRequests.Count; i++)
        {
            var request = PortraitRequests[i];
            if (!Due(request, out int index, out bool refresh, now)) continue;

            if (Covered || !refresh && request.Cell >= LivePortraitCells) _portraitsNow.Add((request, index));
            else _portraitTurns.Add((PortraitTurn(index, refresh, i), request, index, refresh));
        }

        _portraitTurns.Sort((a, b) => a.Turn.CompareTo(b.Turn));
        int budget = Covered ? int.MaxValue : StudioOn ? PortraitsPerFrame : PortraitsPerFrame * 2;
        int added = 0;
        for (int i = 0; i < _portraitTurns.Count && added < budget; i++)
        {
            var item = _portraitTurns[i];
            if (item.Refresh && !Covered && now - _lastPortraitRefreshMs < PortraitRefreshCooldownMs) continue;

            _portraitsNow.Add((item.Request, item.Index));
            added++;
            if (item.Refresh) _lastPortraitRefreshMs = now;
        }
    }

    /// <summary>
    /// When a due live cell is drawn, lower first (engine choice; the original takes them in its hash map's order): a new or changed
    /// picture of a character in view in the world (<see cref="Shown"/>), then one of a character out of view, then a sharper texture only
    /// (<see cref="Sharper"/>); within each, the order the host listed them in (<paramref name="order"/>: the squad bar's members first).
    /// </summary>
    int PortraitTurn(int index, bool refresh, int order)
    {
        if (refresh) return 2 * PortraitRequests.Count + order;

        ref var l = ref _live[index];
        bool inView = !l.PortraitOnly && Shown(l.Centre, l.Radius);
        return (inView ? 0 : 1) * PortraitRequests.Count + order;
    }

    /// <summary>
    /// Makes the whole atlas transparent, so no cell holds a picture: once it is made, and when the portraits' size changes with the look
    /// (<see cref="Look"/>).
    /// </summary>
    void ClearWholeAtlas(GpuTexture atlas)
    {
        ClearPortraitRects(atlas, [new PixelRect(0, 0, (uint)atlas.Desc.Width, (uint)atlas.Desc.Height)]);
        _cellPictures.Clear();
        _cleared = true;
    }

    /// <summary>
    /// Scratch: the rectangles <see cref="ClearOtherCharactersCells"/> clears.
    /// </summary>
    readonly List<PixelRect> _replacedCells = [];

    /// <summary>
    /// A requested cell holding the picture of another character or record than its request's (the cell was given to another) goes transparent
    /// until its own portrait is drawn: the interface shows the cell at once, while its portrait may wait its turn (<see cref="SelectPortraits"/>)
    /// or its look still be loading (not posed), and it must not show the one it held. A cell holding its own character's picture keeps it meanwhile.
    /// </summary>
    void ClearOtherCharactersCells(GpuTexture atlas)
    {
        _replacedCells.Clear();
        foreach (var request in PortraitRequests)
        {
            if (!_cellPictures.TryGetValue(request.Cell, out long key) || key == request.Key) continue;

            _cellPictures.Remove(request.Cell);
            _portraitShown.Remove(request.Cell);
            var (x, y) = CellCorner(request.Cell);
            _replacedCells.Add(new PixelRect(x, y, PortraitCell, PortraitCell));
        }

        if (_replacedCells.Count > 0) ClearPortraitRects(atlas, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_replacedCells));
    }

    /// <summary>
    /// The pixel corner of atlas cell <paramref name="cell"/>.
    /// </summary>
    static (int X, int Y) CellCorner(int cell) => (cell % PortraitColumns * PortraitCell, cell / PortraitColumns * PortraitCell);

    /// <summary>
    /// Makes <paramref name="rects"/> of the atlas transparent: the whole of it (<see cref="ClearWholeAtlas"/>) or cells given to another
    /// (<see cref="ClearOtherCharactersCells"/>; each cell drawn clears its own square).
    /// </summary>
    void ClearPortraitRects(GpuTexture atlas, ReadOnlySpan<PixelRect> rects)
    {
        var clear = Gpu.BeginNative("portraits clear");
        var whole = PassTargets.Of(atlas, _portraitDepth);
        clear.BeginRendering(new RenderingDesc(whole.Colour, whole.Depth, whole.Width, whole.Height));
        Gpu.BeginHostPass(clear, whole, DrawState.Scene(whole.Formats));
        foreach (var rect in rects) clear.Clear(true, default, false, 1, rect);
        Gpu.EndHostPass(clear);
        clear.EndRendering();
        Gpu.EndNative(clear);
    }

    /// <summary>
    /// Meitou: each due cell alone, up to <see cref="PortraitMaxSupersample"/> times larger each way into the half-float square, then resolved into
    /// its cell (a still: drawn once).
    /// </summary>
    void DrawEnhancedPortraits(GpuTexture atlas)
    {
        _portraitHdrUsedAt = Environment.TickCount64;
        int scale = Math.Clamp(_look.Supersample, 1, PortraitMaxSupersample);
        var supersampled = _look with { Supersample = scale };
        int wantSize = PortraitCell * scale;
        if (_portraitHdr is null || _portraitHdr.Desc.Width != wantSize)
        {
            DisposePortraitHdr();
            (_portraitHdr, _portraitHdrDepth, _portraitHdrSampled) = PreviewResolve.Targets(Gpu, PortraitCell, PortraitCell, supersampled,
                    "portrait hdr");
        }

        _preview ??= new PreviewResolve(Gpu);

        foreach (var (request, index) in _portraitsNow)
        {
            bool studio = request.BodyFraming is null && StudioOn && StudioMapsReady(PortraitStudioShadowSize, PortraitStudioSkyDirections, PortraitStudioSkyTile);
            var pose = BeginPortraitPose(request, index);
            try
            {
                DrawPortraitHdr(index, in pose, studio);
            }
            finally
            {
                EndPortraitPose(index, pose);
            }

            var (x, y) = CellCorner(request.Cell);
            _preview.Run(_portraitHdrSampled, atlas, supersampled, [new PixelRect(x, y, PortraitCell, PortraitCell)]);
        }
    }

    /// <summary>
    /// <paramref name="index"/>'s posed character into the whole half-float square, through the studio when it is on.
    /// </summary>
    void DrawPortraitHdr(int index, in PortraitPose pose, bool studio)
    {
        int size = _portraitHdr!.Desc.Width;
        var constants = studio ? PortraitStudioView(index, in pose, pose.View * pose.Projection, size) : pose.KeyLight;

        var cmd = Gpu.BeginNative("portrait");
        var target = PassTargets.Of(_portraitHdr, _portraitHdrDepth);
        cmd.BeginRendering(new RenderingDesc(target.Colour, target.Depth with { Load = LoadOp.Clear, DepthClear = 1f }, target.Width,
            target.Height));
        Gpu.BeginHostPass(cmd, target, DrawState.Scene(target.Formats));
        var whole = new PixelRect(0, 0, (uint)target.Width, (uint)target.Height);
        DrawPortraitView(cmd, index, new PixelViewport(0, 0, target.Width, target.Height, 0, 1), whole, constants, pose.Eye);
        Gpu.EndHostPass(cmd);
        cmd.EndRendering();
        Gpu.EndNative(cmd);
    }

    /// <summary>
    /// The studio's shadow and occlusion for a portrait, its sun from the front on the camera's right; returns the colour draw's view constants.
    /// </summary>
    ViewConstants PortraitStudioView(int index, in PortraitPose pose, Matrix4x4 viewProjection, int size)
    {
        // Level: the camera is at the head's height, above the body's centre, so the way to it already climbs.
        var toEye = Vector3.Normalize(new Vector3(pose.Eye.X - _live[index].Centre.X, 0, pose.Eye.Z - _live[index].Centre.Z));
        var right = Vector3.Normalize(Vector3.Cross(toEye, Vector3.UnitY));
        var toSun = 0.6f * toEye - 0.35f * right + 0.49f * Vector3.UnitY;
        return StudioView(index, viewProjection, pose.Projection, pose.Eye, toSun, _portraitHdr!, _portraitHdrDepth!, size, size,
            PortraitStudioShadowSize, PortraitStudioSkyDirections, PortraitStudioSkyTile);
    }

    /// <summary>
    /// Faithful: every due cell in one pass over the atlas, the original's 128 px in the cell's corner, the whole cell cleared.
    /// </summary>
    void DrawFaithfulPortraits(GpuTexture atlas)
    {
        _portraitDepth ??= Gpu.CreateTexture(new TextureDesc(InternalFormat.DepthComponent24, atlas.Desc.Width, atlas.Desc.Height,
            Use: TextureUse.DepthTarget, Name: "portraits depth"));

        var pass = Gpu.BeginNative("portraits");
        var cells = PassTargets.Of(atlas, _portraitDepth);
        pass.BeginRendering(new RenderingDesc(cells.Colour, cells.Depth with { Load = LoadOp.Clear, DepthClear = 1f }, cells.Width, cells.Height));
        Gpu.BeginHostPass(pass, cells, DrawState.Scene(cells.Formats));
        foreach (var (request, index) in _portraitsNow)
        {
            var (x, y) = CellCorner(request.Cell);
            var viewport = new PixelViewport(x, y, FaithfulPortraitSize, FaithfulPortraitSize, 0, 1);
            DrawPortraitCell(pass, request, index, viewport, new PixelRect(x, y, PortraitCell, PortraitCell));
        }
        Gpu.EndHostPass(pass);
        pass.EndRendering();
        Gpu.EndNative(pass);
    }

    /// <summary>
    /// Poses <paramref name="request"/>'s character still and draws it into <paramref name="rect"/> (cleared first) of the open pass.
    /// </summary>
    void DrawPortraitCell(IGpuCommandList cmd, PortraitRequest request, int index, PixelViewport viewport, PixelRect rect)
    {
        var pose = BeginPortraitPose(request, index);
        try
        {
            DrawPortraitView(cmd, index, viewport, rect, pose.KeyLight, pose.Eye);
        }
        finally
        {
            EndPortraitPose(index, pose);
        }
    }

    /// <summary>
    /// The still pose and camera of a portrait being drawn, and what <see cref="EndPortraitPose"/> puts back.
    /// </summary>
    readonly record struct PortraitPose(Vector3 Eye, Matrix4x4 View, Matrix4x4 Projection, Matrix4x4 World, Vector3 Centre,
        Transient Bones, Transient PreviousBones, int BoneBase, int AttachBase, bool Weapon, bool Ranged)
    {
        /// <summary>
        /// The original portrait workspace's key (<c>Deferred_RTT</c> in deferred.material: towards the light (1, 1, 2)), in its unrotated scene.
        /// </summary>
        public ViewConstants KeyLight => new()
        {
            ViewProjection = View * Projection,
            Eye = Eye,
            LightDir = new(1, 1, 2),
            FogDistance = PortraitKeyView,
        };
    }

    /// <summary>
    /// Poses <paramref name="index"/>'s character still for <paramref name="request"/>'s portrait (this view's own bone memory and attachments past
    /// the frame's, weapon sheathed), alone at the origin of its scene and unrotated, and places its camera; <see cref="EndPortraitPose"/> restores
    /// the live pose.
    /// </summary>
    PortraitPose BeginPortraitPose(PortraitRequest request, int index)
    {
        ref var l = ref _live[index];
        var head = PosePortrait(in l);
        _portraitShown[request.Cell] = new ShownPortrait(request.Key, request.Serial, request.VerticalOffset, l.Asset, l.Radius, l.HiddenRegions,
            l.ShownRegions, l.Asset.Parts.SelectMany(p => p.Material.Tex.Concat(p.Material.DecalTex))
                .Select(t => (t?.Native, t?.Swizzled ?? false)).ToArray());
        _cellPictures[request.Cell] = request.Key;
        _portraitRefreshPending.Remove(request.Cell);

        // Kenshi draws the character unrotated at the origin, however it lies or hangs in the world (a bed's lean, a carrier's shoulder). Its key and
        // environment maps stay fixed as the portrait camera turns.
        float scale = l.World.ScaleLength();
        var portraitWorld = Matrix4x4.CreateScale(scale);
        var (eye, target) = request.BodyFraming is { } framing
            ? BodyPreviewCamera(l.Asset.Height * l.World.ScaleLength(), framing)
            : PortraitCamera(in l, portraitWorld, head, request.Serial, PortraitDistanceScale(request), request.VerticalOffset);
        var view = Matrix4x4.CreateLookAt(eye, target, Vector3.UnitY);
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(PortraitFieldOfView, 1, 0.5f, 400);

        // The still pose's palette in place of the live one, the live one kept in the pose for EndPortraitPose.
        var pose = new PortraitPose(eye, view, projection, l.World, l.Centre, _bones, _previousBones, l.BoneBase, l.AttachBase, l.WeaponDrawn,
            l.RangedDrawn);
        int bonesCount = l.Asset.PaletteCount;
        _bones = _previousBones = AllocateConstants((ulong)Math.Max(bonesCount, 1) * 64, 256);
        _portraitBones.AsSpan(0, bonesCount).CopyTo(new Span<Matrix4x4>(_bones.Pointer, bonesCount));
        if (_attach.Length < _attachCount + l.Asset.AttachCount)
            Array.Resize(ref _attach, _attachCount + l.Asset.AttachCount);
        _portraitAttach.AsSpan(0, l.Asset.AttachCount).CopyTo(_attach.AsSpan(_attachCount));

        // The portrait's world and the body's sphere in it (the studio's maps are placed round it) in place of the live ones; stowed: the parts
        // ShowsInPortrait names, whose records the update kept.
        l.World = portraitWorld;
        l.Centre = new Vector3(0, l.Asset.Height * 0.5f * scale, 0);
        (l.BoneBase, l.AttachBase, l.WeaponDrawn, l.RangedDrawn) = (0, _attachCount, false, false);

        return pose;
    }

    /// <summary>
    /// Puts back the live pose <see cref="BeginPortraitPose"/> replaced.
    /// </summary>
    void EndPortraitPose(int index, in PortraitPose pose)
    {
        ref var l = ref _live[index];
        (_bones, _previousBones) = (pose.Bones, pose.PreviousBones);
        (l.World, l.Centre) = (pose.World, pose.Centre);
        (l.BoneBase, l.AttachBase, l.WeaponDrawn, l.RangedDrawn) = (pose.BoneBase, pose.AttachBase, pose.Weapon, pose.Ranged);
    }

    /// <summary>
    /// Whether <paramref name="part"/> shows in <paramref name="l"/>'s portrait: as with the weapon stowed (<see cref="BeginPortraitPose"/>), so
    /// <see cref="CollectSlotParts"/> keeps its material's record while the weapon is in the hands.
    /// </summary>
    static bool ShowsInPortrait(AssetPart part, in Live l) => part.Showing.With(false, false, l.Shots, l.BackDrawn);

    /// <summary>
    /// The posed portrait character (<see cref="_portraitLive"/>) into <paramref name="rect"/> (cleared first) of the open pass, with
    /// <paramref name="constants"/>.
    /// </summary>
    void DrawPortraitView(IGpuCommandList cmd, int index, PixelViewport viewport, PixelRect rect, in ViewConstants constants, Vector3 eye)
    {
        cmd.Clear(true, default, true, 1, rect);
        Gpu.SetPassViewport(viewport, rect);

        // Both the portrait key and the studio are independent of the world sky. The enhanced resolve finishes the HDR view.
        // A mod's glow or tint marks the character in the world (docs/modding.md "Glow"), not its portrait: Vital Sense turned the squad green.
        var glow = _live[index].Glow;
        _live[index].Glow = null;
        _portraitLive = index;
        try
        {
            DrawView(constants, eye, []);
        }
        finally
        {
            _portraitLive = -1;
            _live[index].Glow = glow;
        }
    }

    /// <summary>
    /// Frees the enhanced portraits' square and its depth.
    /// </summary>
    void DisposePortraitHdr()
    {
        _portraitHdr?.Dispose();
        _portraitHdrDepth?.Dispose();
        (_portraitHdr, _portraitHdrDepth) = (null, null);
    }

    /// <summary>
    /// Whether <paramref name="request"/>'s cell needs drawing: its character is in the list and the cell shows someone else or another
    /// appearance, size, camera serial, live hidden or shown body regions, or sharper streamed texture images (<see cref="Sharper"/>);
    /// <paramref name="refresh"/> is true when only the texture images are the reason (debounced by <see cref="PortraitRefreshDebounceMs"/> in
    /// play).
    /// </summary>
    bool Due(PortraitRequest request, out int index, out bool refresh, long now)
    {
        index = -1;
        refresh = false;
        if (request.Cell < 0 || request.Cell >= PortraitColumns * PortraitRows) return false;

        index = LiveIndex(request.Key);
        if (index < 0) return false;

        ref var l = ref _live[index];
        if (!_portraitShown.TryGetValue(request.Cell, out var shown) || !shown.Shows(request, l.Asset, l.Radius, l.HiddenRegions, l.ShownRegions))
        {
            _portraitRefreshPending.Remove(request.Cell);
            return true;
        }
        refresh = true;
        int texture = 0;
        bool sharper = false;
        foreach (var part in l.Asset.Parts)
        {
            foreach (var t in part.Material.Tex)
            {
                if (texture >= shown.Textures.Length || Sharper(shown.Textures[texture], t, request, in l, part))
                {
                    sharper = true;
                    break;
                }
                texture++;
            }

            if (!sharper)
            {
                foreach (var t in part.Material.DecalTex)
                {
                    if (texture >= shown.Textures.Length || Sharper(shown.Textures[texture], t, request, in l, part))
                    {
                        sharper = true;
                        break;
                    }
                    texture++;
                }
            }

            if (sharper) break;
        }

        if (sharper)
        {
            if (Covered) return true;
            if (!_portraitRefreshPending.TryGetValue(request.Cell, out long since))
            {
                _portraitRefreshPending[request.Cell] = now;
                return false;
            }

            return now - since >= PortraitRefreshDebounceMs;
        }

        _portraitRefreshPending.Remove(request.Cell);
        refresh = false;
        return texture != shown.Textures.Length;
    }

    /// <summary>
    /// Whether <paramref name="texture"/>'s image now would make <paramref name="request"/>'s cell, which shows <paramref name="was"/> on
    /// <paramref name="part"/>, look different for the better: another file, another swizzle, an image where there was none, or more pixels while the
    /// shown image lacks some the picture samples (<see cref="SharpEnough"/>).
    /// </summary>
    bool Sharper((GpuTexture? Image, bool Swizzled) was, WorldTexture? texture, PortraitRequest request, in Live l, AssetPart part)
    {
        if (was.Swizzled != (texture?.Swizzled ?? false)) return true;
        if (texture?.Native is not { } image || ReferenceEquals(was.Image, image)) return false;
        if (was.Image is null) return true;

        var (before, after) = (was.Image.Desc, image.Desc);
        if (before.Name != after.Name) return true;

        return (long)after.Width * after.Height > (long)before.Width * before.Height
            && !SharpEnough(was.Image, texture, PortraitNeed(request, in l, part));
    }

    /// <summary>
    /// Whether a picture that samples <paramref name="texture"/> at <paramref name="need"/> loses nothing with <paramref name="shown"/>, an image of
    /// the same file: it has every level the picture can show, or all the texture quality setting leaves.
    /// </summary>
    bool SharpEnough(GpuTexture? shown, WorldTexture texture, float need)
    {
        if (texture.State == WorldTexture.Residency.Missing) return true;
        if (shown is null) return false;
        if (texture.FileWidth == 0 || texture.CannotDrop) return true;

        int drop = Math.Max(_content.Textures.Mips.Drop(texture.FileWidth, texture.FileHeight, need), texture.QualityDrop);
        return Math.Max(shown.Desc.Width, shown.Desc.Height) >= Math.Max(texture.FileWidth, texture.FileHeight) >> drop;
    }

    /// <summary>
    /// The need of <paramref name="part"/>'s textures in <paramref name="request"/>'s picture of <paramref name="l"/>
    /// (<see cref="MipStreaming.OffscreenNeed"/>), from how far its camera stands.
    /// </summary>
    float PortraitNeed(PortraitRequest request, in Live l, AssetPart part)
    {
        float distance = request.BodyFraming is { } framing
            ? BodyPreviewCamera(l.Asset.Height * l.World.ScaleLength(), framing).Eye.Z
            : l.Asset.Appearance.Race.GetFloat("portrait distance", 10) * PortraitDistanceScale(request);
        int pixels = PortraitSizeFor(_look) * (_look.Enhanced ? Math.Clamp(_look.Supersample, 1, PortraitMaxSupersample) : 1);
        return OffscreenNeed(part, distance, pixels, PortraitFieldOfView);
    }

    /// <summary>
    /// How much farther than the original's <paramref name="request"/>'s camera stands (<see cref="SquadPortraitDistanceScale"/>; the conversation's
    /// two cells and those past the live ones keep the original's).
    /// </summary>
    float PortraitDistanceScale(PortraitRequest request) => request.Cell < LivePortraitCells - 2 ? _squadPortraitDistanceScale : 1f;

    /// <summary>
    /// <see cref="MipStreaming.OffscreenNeed"/> of <paramref name="part"/>'s textures, with its material's own mip bias.
    /// </summary>
    float OffscreenNeed(AssetPart part, float distance, int pixels, float fieldOfView) =>
        _content.Textures.Mips.OffscreenNeed(distance, part.UvScale, pixels, fieldOfView) * MathF.Pow(2, part.Material.MipmapBias);

    /// <summary>
    /// Asks for the levels the portraits show of their textures: the world loads a character's for how far away it stands, which left a portrait
    /// blurry, a Skeleton's most as its head has a small piece of one large body texture (#4698). Only cells whose picture lacks some, the same
    /// <see cref="PortraitsSharpened"/> until they are sharp; the first of them gives way after <see cref="PortraitSharpenPasses"/> budgets, as its
    /// images may be refused. A cell is drawn again once they are there (<see cref="Due"/>) and keeps its picture when the world drops them. Render
    /// thread, once a texture budget.
    /// </summary>
    void RequestPortraitTextures()
    {
        int count = PortraitRequests.Count, asked = 0, first = -1;
        for (int n = 0; n < count && asked < PortraitsSharpened; n++)
        {
            int at = (_portraitSharpenNext + n) % count;
            if (!RequestPortraitTextures(PortraitRequests[at])) continue;

            if (asked++ == 0) first = at;
        }

        if (first < 0) return;

        _portraitSharpenPasses = first == _portraitSharpenNext ? _portraitSharpenPasses + 1 : 1;
        _portraitSharpenNext = first;
        if (_portraitSharpenPasses < PortraitSharpenPasses) return;

        _portraitSharpenNext = first + 1;
        _portraitSharpenPasses = 0;
    }

    /// <summary>
    /// Asks for every texture <paramref name="request"/>'s picture shows while it lacks one, so those it has stay until the picture is drawn again
    /// with all of them; false when it lacks none or its character is not posed.
    /// </summary>
    bool RequestPortraitTextures(PortraitRequest request)
    {
        int index = LiveIndex(request.Key);
        if (index < 0) return false;

        ref var l = ref _live[index];
        var shown = _portraitShown.GetValueOrDefault(request.Cell);
        if (shown?.Asset != l.Asset) shown = null;

        if (!LacksTextures(request, in l, shown)) return false;

        foreach (var part in l.Asset.Parts)
        {
            if (!ShowsInPortrait(part, in l)) continue;

            float need = PortraitNeed(request, in l, part);
            foreach (var t in part.Material.Tex) t?.RequestOffscreen(need);
            foreach (var t in part.Material.DecalTex) t?.RequestOffscreen(need);
        }

        return true;
    }

    /// <summary>
    /// Whether <paramref name="request"/>'s picture <paramref name="shown"/> (null: none yet) of <paramref name="l"/> lacks levels of a texture it
    /// shows (<see cref="SharpEnough"/>).
    /// </summary>
    bool LacksTextures(PortraitRequest request, in Live l, ShownPortrait? shown)
    {
        int texture = -1;
        foreach (var part in l.Asset.Parts)
        {
            bool shows = ShowsInPortrait(part, in l);
            float need = shows ? PortraitNeed(request, in l, part) : 0;
            foreach (var t in part.Material.Tex)
            {
                texture++;
                if (!shows || t is null) continue;
                if (!SharpEnough(shown is not null && texture < shown.Textures.Length ? shown.Textures[texture].Image : null, t, need)) return true;
            }
            foreach (var t in part.Material.DecalTex)
            {
                texture++;
                if (!shows || t is null) continue;
                if (!SharpEnough(shown is not null && texture < shown.Textures.Length ? shown.Textures[texture].Image : null, t, need)) return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Poses <paramref name="l"/> still for its portrait (its idle stance at time 0 and its posture layers) into <see cref="_portraitBones"/> and
    /// <see cref="_portraitAttach"/>; returns the head bone's position in the model's space.
    /// </summary>
    Vector3 PosePortrait(in Live l)
    {
        var asset = l.Asset;
        var rig = asset.Rig;
        _portraitLayers.Clear();
        if (rig.Layer(_content.Database, asset.Idle, asset.Animal) is { } idle)
            _portraitLayers.Add(new ActiveLayer(idle, 0, 1));
        AddPortraitPostures(asset.Fixed);
        if (_portraitBones.Length < asset.PaletteCount) _portraitBones = new Matrix4x4[asset.PaletteCount];
        if (_portraitAttach.Length < asset.AttachCount) _portraitAttach = new Matrix4x4[asset.AttachCount];
        var scratch = rig.Rent();
        try
        {
            // The original's portrait skeleton plays its tracks' translations at scale 1, not at the body shape's movement scale.
            var layers = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_portraitLayers);
            scratch.Pose(asset.Shape, layers, _portraitBones, unitMovement: true);

            // A still pose: swinging gear hangs as posed, its bones' copies equal the bones (CharacterAsset.SwayPalette).
            if (asset.SwayPalette) _portraitBones.AsSpan(0, rig.BoneCount).CopyTo(_portraitBones.AsSpan(rig.BoneCount));
            foreach (var part in asset.Parts)
            {
                if (part.AttachIndex >= 0)
                    _portraitAttach[part.AttachIndex] = scratch.TagTransform(part.Bone, part.Offset);
            }

            return asset.HeadBone >= 0 ? scratch.BoneTransform(asset.HeadBone).Translation : new Vector3(0, asset.Height * 0.85f, 0);
        }
        finally
        {
            rig.Return(scratch);
        }
    }

    /// <summary>
    /// Adds the posture layers of a portrait in the order the original's portrait routine enables them, each clip with the clip whose slider it is
    /// held at: <c>shoulder set</c> at the <c>Neck position</c> slider and <c>neck set</c> at <c>Shoulder set</c>, exchanged, unlike the live body
    /// (docs/game/ui-screens.md "Portrait cells").
    /// </summary>
    void AddPortraitPostures(List<(LayerDef Def, float Time)> postures)
    {
        foreach (var (clip, slider) in PortraitPostures)
        {
            int layer = postures.FindIndex(p => p.Def.Clip.Name == clip);
            int held = postures.FindIndex(p => p.Def.Clip.Name == slider);
            if (layer < 0) continue;

            var def = postures[layer].Def;
            float time = held < 0 ? postures[layer].Time : SliderShare(postures[held]) * def.Clip.Length;
            _portraitLayers.Add(new ActiveLayer(def, time, 1));
        }
    }

    /// <summary>
    /// The slider a posture layer is held at, as a share of its clip (0 to 1).
    /// </summary>
    static float SliderShare((LayerDef Def, float Time) posture) => posture.Def.Clip.Length > 0 ? posture.Time / posture.Def.Clip.Length : 0;

    /// <summary>
    /// The original's portrait camera (docs/character-renderer.md "Portraits"): it looks at the head bone moved by the race's <c>portrait offset</c>
    /// (in the model's axes, times the character's size) from <c>portrait distance</c> along the model's front, turned about the vertical by up to 45
    /// degrees either way and about the side axis by a few degrees, both by the character's serial.
    /// </summary>
    static (Vector3 Eye, Vector3 Target) PortraitCamera(in Live l, Matrix4x4 world, Vector3 head, uint serial, float distanceScale = 1f,
        float verticalOffset = 0f)
    {
        var race = l.Asset.Appearance.Race;
        float scale = world.ScaleLength();
        var offset = new Vector3(race.GetFloat("portrait offset x"), race.GetFloat("portrait offset y") + verticalOffset,
            race.GetFloat("portrait offset z"));
        var target = Vector3.Transform(head, world) + Vector3.TransformNormal(offset, world);
        float yaw = (serial % 500 / 1000f - 0.25f) * MathF.PI, pitch = (serial % 252 / 1000f - 0.083f) * MathF.PI;
        var local = Vector3.Transform(new Vector3(0, 0, race.GetFloat("portrait distance", 10) * distanceScale), Quaternion.CreateFromAxisAngle(Vector3.UnitY,
            yaw) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, pitch));
        var direction = Vector3.TransformNormal(local, world) / Math.Max(scale, 1e-3f);
        return (target + direction, target);
    }

    /// <summary>
    /// Uses a fixed front view of the armour-wearing body.
    /// </summary>
    static (Vector3 Eye, Vector3 Target) BodyPreviewCamera(float bodyHeight, (float Centre, float Height) framing)
    {
        float height = MathF.Max(bodyHeight, 1f);
        var target = new Vector3(0, height * framing.Centre, 0);
        float distance = height * framing.Height / (2 * MathF.Tan(PortraitFieldOfView * 0.5f));
        return (target + new Vector3(0, 0, distance), target);
    }

    /// <summary>
    /// Frees the atlas, its depth and the enhanced square.
    /// </summary>
    void DisposePortraits()
    {
        _portraitColour?.Dispose();
        _portraitDepth?.Dispose();
        (_portraitColour, _portraitDepth, _portraitSampled) = (null, null, null);
        DisposePortraitHdr();
    }
}