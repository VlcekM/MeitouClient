using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Data.Textures;
using Meitou.Data.World;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Sky;

namespace Meitou.Game.Rendering.Terrain;

/// <summary>
/// The blood on the ground (docs/game/blood-decals.md): the decal cells nearest the eye within <see cref="Range"/>, up to <see
/// cref="FaithfulSlots"/> or <see cref="MaxSlots"/>, each drawn into a layer of a <c>Decal Resolution</c>² texture array (the game's
/// <c>Kenshi_Decal_Texture_n</c>), which the terrain's colour shader lays over its albedo (<see cref="Apply"/>). A layer is drawn again only when its
/// cell changes or a new cell takes it. Each decal is its texture × its colour, alpha blended into the colour and added into the alpha, as the game's
/// <c>Quad2DMaterial</c> draws it: one instanced draw per layer, each decal's texture by its bindless index.
/// </summary>
public sealed unsafe partial class TerrainDecalRenderer : IDisposable
{
    /// <summary>
    /// The cells drawn at once: the game's eight decal textures (<see cref="Meitou"/> off), up to <see cref="MaxSlots"/> with it on.
    /// </summary>
    public const int FaithfulSlots = 8, MaxSlots = 32;

    /// <summary>
    /// The most memory the Meitou layers take (<see cref="MaxSlots"/> at 1024², 16 at 2048²); the game's 8 whatever it costs.
    /// </summary>
    const long LayerBudget = 256L << 20;

    /// <summary>
    /// Milliseconds memory pressure with excess layers must hold before shrinking the decal array.
    /// </summary>
    const long ShrinkHoldMs = 10_000;

    /// <summary>
    /// When a near decal cell was last drawn, and when excess layers under memory pressure first held (0 when not shrinking).
    /// </summary>
    long _lastNear, _shrinkSince;

    /// <summary>
    /// Whether the world is reclaiming resident video memory.
    /// </summary>
    internal bool UnderPressure { get; set; }

    /// <summary>
    /// The decal vertex stage: one instanced quad per decal, its corners from the vertex index, in a layer's clip space.
    /// </summary>
    const string Vertex = """
        #version 450
        layout(location = 0) in vec4 aQuad;     // the centre and the width axis, in clip space
        layout(location = 1) in vec4 aColour;   // its alpha at most the life
        layout(location = 2) in vec2 aAxisH;    // the height axis
        layout(location = 3) in uint aSprite;   // the texture's bindless index
        layout(location = 0) out vec2 vUv;
        layout(location = 1) out vec4 vColour;
        layout(location = 2) flat out uint vSprite;
        void main()
        {
            vec2 q = vec2(gl_VertexIndex & 1, gl_VertexIndex >> 1);
            vUv = q;
            vColour = aColour;
            vSprite = aSprite;
            gl_Position = vec4(aQuad.xy + (q.x - 0.5) * aQuad.zw + (q.y - 0.5) * aAxisH, 0.0, 1.0);
        }
        """;

    /// <summary>
    /// The decal fragment stage: the decal's texture (by its bindless index) × its colour.
    /// </summary>
    static readonly string Fragment = "#version 450\n" + BindlessTable.Declarations(NativeShaders.BindlessSet) + """
        layout(location = 0) in vec2 vUv;
        layout(location = 1) in vec4 vColour;
        layout(location = 2) flat in uint vSprite;
        layout(location = 0) out vec4 fragColour;
        void main() { fragColour = texture(textures2D[nonuniformEXT(vSprite)], vUv) * vColour; }
        """;

    /// <summary>
    /// One decal's instance row (<see cref="Vertex"/>'s inputs).
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    struct DecalInstance
    {
        /// <summary>
        /// The row's bytes.
        /// </summary>
        public const int Size = 48;

        /// <summary>
        /// Quad: the centre and the width axis in clip space; Colour: the decal's colour, its alpha at most the life.
        /// </summary>
        public Vector4 Quad, Colour;

        /// <summary>
        /// The height axis in clip space.
        /// </summary>
        public Vector2 AxisH;

        /// <summary>
        /// The texture's bindless index, and padding to 48 bytes.
        /// </summary>
        public uint Sprite, Pad;
    }

    /// <summary>
    /// The instance rows' layout (one binding, per instance).
    /// </summary>
    static readonly VertexLayout Rows = new(
        new VertexInput(0, InternalFormat.Rgba32F, DecalInstance.Size, true),
        new VertexInput(1, InternalFormat.Rgba32F, DecalInstance.Size, true),
        new VertexInput(2, InternalFormat.Rg32F, DecalInstance.Size, true),
        new VertexInput(3, InternalFormat.R32Ui, DecalInstance.Size, true));

    /// <summary>
    /// The colour alpha blended (red, green, blue), the alpha added: the game's separate blend in one pass.
    /// </summary>
    static readonly BlendState Blend = new(true, BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha,
        AlphaSrc: BlendingFactor.One, AlphaDst: BlendingFactor.One);

    /// <summary>
    /// The context the layers, the program and the bindless entries go through.
    /// </summary>
    readonly IGpuContext _gpu;

    /// <summary>
    /// The frame the decal program is made in.
    /// </summary>
    readonly NativeFrame _frame;

    /// <summary>
    /// The decal program.
    /// </summary>
    readonly GpuProgram _program;

    /// <summary>
    /// Its pipeline (made on the first draw).
    /// </summary>
    GpuPipeline? _pipeline;

    /// <summary>
    /// The decal textures per <see cref="TerrainDecalType"/>, their variants in order (null: the file could not be read).
    /// </summary>
    readonly SampledImage?[][] _sprites;

    /// <summary>
    /// Each sprite's bindless index (<see cref="uint.MaxValue"/>: none), registered with the samplers of <see cref="_spriteBias"/> (the upscaler's
    /// LOD bias, as the images give them).
    /// </summary>
    readonly uint[][] _spriteIndex;

    /// <summary>
    /// The LOD bias the sprites were registered with (NaN: not yet).
    /// </summary>
    float _spriteBias = float.NaN;

    /// <summary>
    /// The instance rows of a layer's draw (grown as needed).
    /// </summary>
    DecalInstance[] _instances = new DecalInstance[256];

    /// <summary>
    /// Maximum hold time before a dense cell is redrawn whole for pool growth (milliseconds). Light cells redraw every simulation tick for smooth
    /// pooling; dense battle cells throttle linearly up to this cap between <see cref="GrowthImmediateCount"/> and <see cref="GrowthFullHoldCount"/>.
    /// </summary>
    const long GrowthHoldMs = 250;

    /// <summary>
    /// Cell decal count up to which growing pools redraw with zero hold, count at which full <see cref="GrowthHoldMs"/> applies, and per-frame
    /// decal budget for multi-cell growth redraws.
    /// </summary>
    const int GrowthImmediateCount = 256, GrowthFullHoldCount = 2048, GrowthFrameBudget = 1024;

    /// <summary>
    /// Scratch buffers for selecting which visible grown cells redraw this frame (<see cref="SelectGrownCells"/>).
    /// </summary>
    readonly List<(int Index, long Whole, int Count)> _grownDue = [];
    readonly HashSet<int> _grownNow = [];

    /// <summary>
    /// What a layer shows: its cell, the cell's version (0: nothing yet), the rewrite and growth it was drawn whole at
    /// (<see cref="TerrainDecalStore.CellRewrite"/>, <see cref="TerrainDecalStore.CellGrowth"/>), how many of the cell's appended decals it holds
    /// since, and when it was last drawn whole (<see cref="Environment.TickCount64"/>).
    /// </summary>
    readonly record struct Slot(uint Key, int Version, int Rewrite, int Growth, int Appended, long Whole);

    /// <summary>
    /// What each layer shows.
    /// </summary>
    readonly Slot[] _slots = new Slot[MaxSlots];

    /// <summary>
    /// This frame's near cells with their visibility and distances to the camera target and eye, visible and nearest first.
    /// </summary>
    readonly List<(bool Visible, float FocusDistance, float EyeDistance, uint Key)> _near = [];

    /// <summary>
    /// The cells on a layer this frame (<see cref="Drawn"/>).
    /// </summary>
    HashSet<uint> _drawn = [];

    /// <summary>
    /// The cells that were on a layer the frame before: a cell not among them is new to the layers, and its decals are drawn as the game draws a
    /// cell that gets a target (alpha at most the life left).
    /// </summary>
    HashSet<uint> _drawnBefore = [];

    /// <summary>
    /// Per near cell: its column, row and layer, for the colour shader.
    /// </summary>
    readonly Vector4[] _cells = new Vector4[MaxSlots];

    /// <summary>
    /// The layer array (null until a cell is near).
    /// </summary>
    GpuTexture? _target;

    /// <summary>
    /// The layers in it.
    /// </summary>
    int _layers;

    /// <summary>
    /// The layer array's bindless entry (null: not registered for the current array).
    /// </summary>
    (GpuTexture Texture, uint Index)? _bindless;

    /// <summary>
    /// The near cells in <see cref="_cells"/>.
    /// </summary>
    int _count;

    /// <summary>
    /// A renderer of <paramref name="sprites"/> (see <see cref="Create"/>).
    /// </summary>
    TerrainDecalRenderer(IGpuContext gpu, SampledImage?[][] sprites)
    {
        this._gpu = gpu;
        this._sprites = sprites;
        _soles = new FootprintSoles(gpu);
        _frame = new NativeFrame(gpu);
        _program = _frame.Program(Vertex, Fragment, "terrain decals");
        _spriteIndex = [.. sprites.Select(list => Enumerable.Repeat(uint.MaxValue, list.Length).ToArray())];
    }

    /// <summary>
    /// The renderer for the decal textures <paramref name="files"/> (per <see cref="TerrainDecalType"/>, its variants in order); a file that cannot
    /// be read draws nothing.
    /// </summary>
    public static TerrainDecalRenderer Create(IGpuContext gpu, IReadOnlyList<IReadOnlyList<string>> files)
    {
        var sprites = new SampledImage?[(int)TerrainDecalType.Footprint + 1][];
        for (int t = 0; t < (int)TerrainDecalType.Footprint; t++)
        {
            var list = t < files.Count ? files[t] : [];
            sprites[t] = new SampledImage?[list.Count];
            for (int v = 0; v < list.Count; v++)
            {
                try { sprites[t][v] = SampledImage.FromDds(gpu, DdsReader.ReadFile(list[v]), repeat: false, $"blood {(TerrainDecalType)t} {v}"); }
                catch (Exception e) when (e is IOException or InvalidDataException or NotSupportedException)
                {
                    Console.Error.WriteLine($"blood texture skipped: {list[v]}: {e.Message}");
                }
            }
        }
        sprites[(int)TerrainDecalType.Footprint] = [];
        return new TerrainDecalRenderer(gpu, sprites);
    }

    /// <summary>
    /// The game's <c>Decal Resolution</c>: the side of each cell's texture (512, 1024 or 2048); a change draws every cell again.
    /// </summary>
    public int Resolution { get; set; } = 1024;

    /// <summary>
    /// How far from the eye (X/Z, to the cell's square) cells are drawn, at least: the default of the game's <c>Decal Range</c>. Engine choice:
    /// the game sets no distance (it takes the terrain patches in view and never reads that setting); it bounds the cells the ground's shader
    /// looks through.
    /// </summary>
    public const float DefaultRange = 1000;

    /// <summary>
    /// How far from the eye (X/Z, to the cell's square) cells are drawn: <see cref="DefaultRange"/>, or the install's <c>Decal Range</c> when larger.
    /// </summary>
    public float Range { get; set; } = DefaultRange;

    /// <summary>
    /// The <c>blood</c> switch: every cell within <see cref="Range"/> is drawn, up to <see cref="MaxSlots"/> (fewer at a large <see
    /// cref="Resolution"/>), the array growing by 8 layers as more are near; off: the game's <see cref="FaithfulSlots"/> nearest, so a battle's blood
    /// ends at a cell edge.
    /// </summary>
    public bool Meitou { get; set; } = true;

    /// <summary>
    /// Whether <paramref name="key"/>'s cell is on a layer now (its decals then do not expire: <see cref="TerrainDecalStore.Age"/>).
    /// </summary>
    public bool Drawn(uint key) => _drawn.Contains(key);

    /// <summary>
    /// Picks the cells near <paramref name="eye"/> and draws the layers whose cell changed. Before the scene (outside a pass).
    /// </summary>
    public void Record(TerrainDecalStore store, Vector3 eye) => Record(store, eye, eye, null, null);

    /// <summary>
    /// Picks the cells within <see cref="Range"/> of <paramref name="eye"/> (prioritising those inside <paramref name="frustum"/> and nearest
    /// <paramref name="focus"/>) and draws the layers whose cell changed. Before the scene (outside a pass).
    /// </summary>
    internal void Record(TerrainDecalStore store, Vector3 eye, Vector3 focus, Vector4[]? frustum, TerrainHeightBounds? bounds)
    {
        RegisterSprites();
        int resolution = Math.Clamp(Resolution, 64, 4096);
        CollectNear(store, eye, focus, frustum, bounds, resolution);
        if (_near.Count > 0)
        {
            _lastNear = Environment.TickCount64;
            EnsureTarget(resolution);
        }
        else if (UnderPressure || Environment.TickCount64 - _lastNear > 30000)
        {
            ReleaseTarget();
        }

        // A cell keeps its layer while it stays near; the others go to the layers left free.
        (_drawnBefore, _drawn) = (_drawn, _drawnBefore);
        _drawn.Clear();
        Span<bool> taken = stackalloc bool[MaxSlots];
        Span<int> layerOf = stackalloc int[MaxSlots];
        AssignLayers(taken, layerOf);
        DrawChangedLayers(store, layerOf);
    }

    /// <summary>
    /// Lists the cells within <see cref="Range"/> of <paramref name="eye"/>, visible cells and those nearest <paramref name="focus"/> first, up to
    /// the layers the resolution allows.
    /// </summary>
    void CollectNear(TerrainDecalStore store, Vector3 eye, Vector3 focus, Vector4[]? frustum, TerrainHeightBounds? bounds, int resolution)
    {
        _near.Clear();
        float range = MathF.Max(Range, 0);
        foreach (uint key in store.Cells)
        {
            var (x0, z0) = TerrainDecalCells.Origin(key);
            float dx = MathF.Max(MathF.Max(x0 - eye.X, eye.X - (x0 + TerrainDecalCells.Size)), 0);
            float dz = MathF.Max(MathF.Max(z0 - eye.Z, eye.Z - (z0 + TerrainDecalCells.Size)), 0);
            float d = MathF.Sqrt(dx * dx + dz * dz);
            if (d > range) continue;

            float fx = MathF.Max(MathF.Max(x0 - focus.X, focus.X - (x0 + TerrainDecalCells.Size)), 0);
            float fz = MathF.Max(MathF.Max(z0 - focus.Z, focus.Z - (z0 + TerrainDecalCells.Size)), 0);
            float fd = MathF.Sqrt(fx * fx + fz * fz);
            // Faithful: the game's nearest to the eye. Meitou: the cells in view first, then those nearest the camera target, so a cell behind
            // the camera never takes the layer of one in front of it.
            bool visible = !Meitou || frustum is null || CellVisible(frustum, bounds, x0, z0);
            _near.Add((visible, Meitou ? fd : d, d, key));
        }

        _near.Sort(CompareNear);
        long budget = _gpu.VideoMemoryBudget switch
        {
            > 0 and <= (6ul << 30) => 64L << 20,
            > (6ul << 30) and <= (8ul << 30) => 128L << 20,
            _ => LayerBudget,
        };
        long layerBytes = (long)resolution * resolution * 4;
        int limit = Meitou && !UnderPressure ? (int)Math.Clamp(budget / layerBytes / 8 * 8, FaithfulSlots, MaxSlots) : FaithfulSlots;
        if (_near.Count > limit) _near.RemoveRange(limit, _near.Count - limit);
    }

    /// <summary>
    /// Whether the decal cell at (<paramref name="x0"/>, <paramref name="z0"/>) intersects <paramref name="frustum"/>.
    /// </summary>
    static bool CellVisible(Vector4[] frustum, TerrainHeightBounds? bounds, float x0, float z0)
    {
        var (lo, hi) = bounds is not null ? bounds.Range(x0, z0, TerrainDecalCells.Size) : (-1000f, WorldLayout.MaxHeight);
        return WorldCamera.Intersects(frustum, new Vector3(x0, lo - 4, z0),
            new Vector3(x0 + TerrainDecalCells.Size, hi + 4, z0 + TerrainDecalCells.Size));
    }

    /// <summary>
    /// Orders candidate cells: those in view first, then nearest the camera target, then nearest the eye.
    /// </summary>
    static int CompareNear((bool Visible, float FocusDistance, float EyeDistance, uint Key) a,
        (bool Visible, float FocusDistance, float EyeDistance, uint Key) b)
    {
        int vis = b.Visible.CompareTo(a.Visible);
        if (vis != 0) return vis;
        int byFocus = a.FocusDistance.CompareTo(b.FocusDistance);
        return byFocus != 0 ? byFocus : a.EyeDistance.CompareTo(b.EyeDistance);
    }

    /// <summary>
    /// Makes the layer array (cleared slots) when cells are near and it is missing, of another size, or too short for them.
    /// </summary>
    void EnsureTarget(int resolution)
    {
        int need = Math.Max(FaithfulSlots, (_near.Count + 7) / 8 * 8);
        bool matches = _target?.Desc.Width == resolution;
        if (matches && _layers >= need)
        {
            if (!UnderPressure || _layers == need)
            {
                _shrinkSince = 0;
                return;
            }

            long now = Environment.TickCount64;
            if (_shrinkSince == 0) _shrinkSince = now;
            if (now - _shrinkSince < ShrinkHoldMs) return;
        }

        var desc = new TextureDesc(InternalFormat.Rgba8, resolution, resolution, Layers: need, Kind: TextureKind.Texture2DArray,
            Use: TextureUse.ColourTarget | TextureUse.Sampled, Name: "terrain decals");
        var replacement = _gpu.CreateTexture(desc);
        ReleaseTarget();
        (_target, _layers) = (replacement, need);
        Array.Clear(_slots);
    }

    /// <summary>
    /// Gives the layer array and its sampling entry back to the GPU.
    /// </summary>
    void ReleaseTarget()
    {
        if (_bindless is { } old) _gpu.Bindless.Free(BindlessKind.Texture2DArray, old.Index);
        _bindless = null;
        _target?.Dispose();
        _target = null;
        _layers = 0;
        _shrinkSince = 0;
    }

    /// <summary>
    /// Gives each near cell its layer (<paramref name="layerOf"/>): the one it has, else a free one, which is then reset for it.
    /// </summary>
    void AssignLayers(Span<bool> taken, Span<int> layerOf)
    {
        for (int i = 0; i < _near.Count; i++)
        {
            layerOf[i] = -1;
            for (int s = 0; s < _layers; s++)
                if (!taken[s] && _slots[s].Version != 0 && _slots[s].Key == _near[i].Key)
                {
                    layerOf[i] = s;
                    taken[s] = true;
                    break;
                }
        }
        for (int i = 0; i < _near.Count; i++)
        {
            if (layerOf[i] >= 0) continue;
            for (int s = 0; s < _layers; s++)
                if (!taken[s])
                {
                    layerOf[i] = s;
                    taken[s] = true;
                    _slots[s] = new Slot(_near[i].Key, 0, 0, 0, 0, 0);
                    break;
                }
        }
    }

    /// <summary>
    /// Draws each near cell whose layer shows another version of it, and lists the cells for the colour shader.
    /// </summary>
    void DrawChangedLayers(TerrainDecalStore store, Span<int> layerOf)
    {
        IGpuCommandList? cmd = null;
        SelectGrownCells(store, layerOf);
        _count = 0;
        for (int i = 0; i < _near.Count; i++)
        {
            uint key = _near[i].Key;
            int layer = layerOf[i];
            _drawn.Add(key);
            var (column, row) = TerrainDecalCells.Cell(key);
            _cells[_count++] = new Vector4(column, row, layer, 0);
            bool grown = _grownNow.Contains(i);
            if (_slots[layer].Version != store.CellVersion(key) || grown) UpdateLayer(ref cmd, layer, store, key, grown);
        }

        if (cmd is not null)
        {
            cmd.Order();
            _gpu.EndNative(cmd);
        }
        if (_count > 0 && _target is not null && (_bindless is not { } known || known.Texture != _target))
            _bindless = (_target, _gpu.Bindless.Register(BindlessKind.Texture2DArray, new SampledTexture(Linear(), _target.View())));
    }

    /// <summary>
    /// Hold time (ms) before redrawing a cell of <paramref name="count"/> decals for pool growth: 0 for light cells (smooth 30 Hz pooling), ramping
    /// linearly to <see cref="GrowthHoldMs"/> in dense battle cells.
    /// </summary>
    static long GrowthHoldFor(int count)
    {
        if (count <= GrowthImmediateCount) return 0;
        if (count >= GrowthFullHoldCount) return GrowthHoldMs;

        return GrowthHoldMs * (count - GrowthImmediateCount) / (GrowthFullHoldCount - GrowthImmediateCount);
    }

    /// <summary>
    /// Picks visible grown cells whose adaptive hold has elapsed, oldest first, within <see cref="GrowthFrameBudget"/> decals per frame (always
    /// admitting at least one due cell so a very dense cell still updates).
    /// </summary>
    void SelectGrownCells(TerrainDecalStore store, ReadOnlySpan<int> layerOf)
    {
        _grownDue.Clear();
        _grownNow.Clear();
        long now = Environment.TickCount64;
        for (int i = 0; i < _near.Count; i++)
        {
            uint key = _near[i].Key;
            ref readonly var slot = ref _slots[layerOf[i]];
            if (!_near[i].Visible || slot.Version == 0 || slot.Growth == store.CellGrowth(key)) continue;

            int count = store.In(key).Length;
            if (now - slot.Whole < GrowthHoldFor(count)) continue;

            _grownDue.Add((i, slot.Whole, count));
        }

        if (_grownDue.Count == 0) return;

        _grownDue.Sort(static (a, b) => a.Whole.CompareTo(b.Whole));
        int budget = 0;
        for (int i = 0; i < _grownDue.Count; i++)
        {
            var entry = _grownDue[i];
            if (i > 0 && budget + entry.Count > GrowthFrameBudget) break;

            _grownNow.Add(entry.Index);
            budget += entry.Count;
        }
    }

    /// <summary>
    /// Brings <paramref name="layer"/> up to its cell. Only decals added since it was drawn: those drawn over it (a battle's cells change every few
    /// ticks); any gone, or <paramref name="grown"/>: the layer cleared and drawn again.
    /// </summary>
    void UpdateLayer(ref IGpuCommandList? cmd, int layer, TerrainDecalStore store, uint key, bool grown)
    {
        var slot = _slots[layer];
        int rewrite = store.CellRewrite(key);
        var appended = store.Appended(key);
        bool whole = grown || slot.Version == 0 || slot.Rewrite != rewrite || slot.Appended > appended.Length;
        var decals = whole ? store.In(key) : appended[slot.Appended..];
        if (whole || !decals.IsEmpty)
        {
            cmd ??= _gpu.BeginNative("terrain decals");
            DrawLayer(cmd, layer, store, decals, clear: whole, fresh: whole && !_drawnBefore.Contains(key));
        }

        var (growth, drawnWhole) = whole ? (store.CellGrowth(key), Environment.TickCount64) : (slot.Growth, slot.Whole);
        _slots[layer] = new Slot(key, store.CellVersion(key), rewrite, growth, appended.Length, drawnWhole);
    }

    /// <summary>
    /// Clears <paramref name="layer"/> when <paramref name="clear"/> and draws <paramref name="decals"/> into it (<c>FUN_1408dec40</c>): a quad
    /// centred on the decal's place in the cell, its sides the half sizes / 10240 in clip space along the rotation, the texture × the colour. The
    /// alpha is at most the life left when <paramref name="fresh"/> (the cell has just got its layer, as the game draws it); else the decal's own:
    /// a drawn cell keeps its aged decals, so Meitou's own redraws (a pool grown, the array resized) must not erase them. The colour is alpha
    /// blended (red, green, blue only) and the alpha added, the game's separate blend; one instanced draw in the decals' order.
    /// </summary>
    void DrawLayer(IGpuCommandList cmd, int layer, TerrainDecalStore store, ReadOnlySpan<TerrainDecal> decals, bool clear, bool fresh)
    {
        if (_instances.Length < decals.Length)
            _instances = new DecalInstance[Math.Max(decals.Length, _instances.Length * 2)];
        int n = 0;

        // The terrain reads a layer with v = the cell's Z fraction from row 0: Vulkan's row 0 is NDC -1, Metal's is NDC +1, so Metal draws mirrored in Y.
        float rowSign = _gpu.RenderTargetsBottomUp ? 1 : -1;
        foreach (var d in decals)
        {
            var indices = _spriteIndex[(int)d.Type];
            if (d.Variant >= indices.Length || indices[d.Variant] == uint.MaxValue) continue;
            float angle = d.Rotation / 1000f, s = MathF.Sin(angle), c = MathF.Cos(angle);
            uint abgr = d.Colour;
            float alpha = (abgr >> 24) / 255f;
            if (fresh) alpha = MathF.Min(alpha, store.LifeLeft(d));
            _instances[n++] = new DecalInstance
            {
                Quad = new Vector4(d.LocalX * 2 / 1000f - 1, (d.LocalZ * 2 / 1000f - 1) * rowSign, d.HalfWidth / 10240f * s,
                        d.HalfWidth / 10240f * c * rowSign),
                AxisH = new Vector2(d.HalfHeight / 10240f * c, -d.HalfHeight / 10240f * s * rowSign),
                Colour = new Vector4((abgr & 0xFF) / 255f, (abgr >> 8 & 0xFF) / 255f, (abgr >> 16 & 0xFF) / 255f, alpha),
                Sprite = indices[d.Variant],
            };
        }
        var t = PassTargets.Of(_target, null);
        var colourTarget = new RenderTarget(_target!.Attachment(0, layer), clear ? LoadOp.Clear : LoadOp.Load,
            clear ? new ClearColour(0f, 0f, 0f, 0f) : default);
        t = t with { Colour = colourTarget };
        cmd.BeginRendering(t.Rendering);
        if (n > 0)
        {
            var rows = _gpu.Frame.AllocateConstants((ulong)(n * DecalInstance.Size), 16);
            MemoryMarshal.AsBytes(_instances.AsSpan(0, n)).CopyTo(new Span<byte>(rows.Pointer, n * DecalInstance.Size));
            var state = DrawState.For(t.Formats, _gpu.DepthClamp, blend: Blend);
            state.Record(cmd, t);
            cmd.BindPipeline(_pipeline ??=
                _gpu.Pipelines.Get(state.Pipeline(_program, Rows, PrimitiveType.TriangleStrip, t.Formats, "terrain decals")));
            _frame.Bind(cmd, _program, default);
            Span<GpuBufferBinding> buffers =
            [
                new(rows.Handle, rows.Offset),
                new(rows.Handle, rows.Offset + 16),
                new(rows.Handle, rows.Offset + 32),
                new(rows.Handle, rows.Offset + 40),
            ];
            cmd.BindVertexBuffers(0, buffers);
            cmd.Draw(4, (uint)n);
        }
        cmd.EndRendering();
    }

    /// <summary>
    /// The sprites into the bindless table, again with new samplers when the LOD bias they are sampled with changed.
    /// </summary>
    void RegisterSprites()
    {
        if (_gpu.LodBias == _spriteBias) return;
        _spriteBias = _gpu.LodBias;
        for (int t = 0; t < _sprites.Length; t++)
            for (int v = 0; v < _sprites[t].Length; v++)
            {
                if (_sprites[t][v] is not { } image) continue;
                if (_spriteIndex[t][v] == uint.MaxValue)
                    _spriteIndex[t][v] = _gpu.Bindless.Register(BindlessKind.Texture2D, image.Sampled());
                else _gpu.Bindless.Update(BindlessKind.Texture2D, _spriteIndex[t][v], image.Sampled());
            }
    }

    /// <summary>
    /// The cells for the terrain's colour shader (<c>uBlood</c>, <c>uBloodCount</c>, <c>uBloodCellSize</c>, <c>uBloodCells</c>): none until a cell is
    /// drawn.
    /// </summary>
    internal void Apply(ref TerrainConstants c)
    {
        if (_count == 0 || _bindless is not { } b) return;
        c.Blood = b.Index;
        c.BloodCount = _count;
        c.BloodCellSize = TerrainDecalCells.Size;
        for (int i = 0; i < _count; i++) c.BloodCells[i] = _cells[i];
    }

    /// <summary>
    /// The linear, edge-clamped sampler the colour shader reads the layers with.
    /// </summary>
    GpuSampler Linear() => _gpu.Samplers.Get(SamplerDesc.Clamped(TextureMinFilter.Linear, TextureMagFilter.Linear));

    /// <summary>
    /// Frees the surfaces, the layer array and every bindless entry.
    /// </summary>
    public void Dispose()
    {
        DisposeSurfaces();
        ReleaseTarget();
        foreach (var list in _spriteIndex)
            foreach (uint index in list)
                if (index != uint.MaxValue) _gpu.Bindless.Free(BindlessKind.Texture2D, index);
        foreach (var list in _sprites)
            foreach (var image in list) image?.Dispose();
        _gpu.Pipelines.Forget(_program);
        _gpu.Shaders.Dispose(_program);
        _frame.Dispose();
    }
}