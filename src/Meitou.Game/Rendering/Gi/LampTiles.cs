using Meitou.Game.Rendering.Objects;
using System.Numerics;
using System.Runtime.InteropServices;
using InternalFormat = Meitou.Game.Rendering.Gpu.InternalFormat;
using Meitou.Data.World;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Gpu.Core;
using Silk.NET.Vulkan;

namespace Meitou.Game.Rendering.Gi;

/// <summary>
/// The lamps' visibility cache for what stands still (docs/render-lights.md "Lamp tiles"): each lamp around the eye holds a tile of one atlas, the
/// distance to the first thing its rays hit in every direction, traced once from the lamp and again only when what stands in its reach changes
/// (<see cref="GiScene.CastersAround"/>); a carried lamp's tile is traced whole each frame. <c>LampShaders.TileVisibility</c> reads them, so every
/// lamp of a pixel is shadowed for a few lookups. Characters are not in the tiles: <see cref="LampShadowPass"/> traces them per pixel. Render thread
/// only.
/// </summary>
sealed unsafe class LampTiles : IDisposable
{
    #region Atlas

    /// <summary>
    /// The atlas's largest side in texels.
    /// </summary>
    public const int AtlasSize = 8192;

    /// <summary>
    /// The atlas's side when made: it doubles (<see cref="Grow"/>) when a tile finds no room, up to <see cref="AtlasSize"/>. At 8192 from the
    /// start it held 128 MB of video memory by day with a handful of lamps; the carried lamps' slots take a quarter of 2048.
    /// </summary>
    const int StartSize = 2048;

    /// <summary>
    /// The smallest tile's side: the unit tile places are given in.
    /// </summary>
    public const int MinTile = 64;

    /// <summary>
    /// The largest tile's side.
    /// </summary>
    public const int MaxTile = 2048;

    /// <summary>
    /// The device the atlas and the kernel live on.
    /// </summary>
    readonly GpuContext _ctx;

    /// <summary>
    /// The tiles: per texel the distance to the first hit over the lamp's reach (1: nothing).
    /// </summary>
    GpuTexture _atlas;

    /// <summary>
    /// The atlas's side now.
    /// </summary>
    int _size = StartSize;

    /// <summary>
    /// The atlas's free squares.
    /// </summary>
    readonly Squares _squares = new(StartSize);

    /// <summary>
    /// The fill kernel, the atlas cleared to nothing hit and the carried lamps' slots taken.
    /// </summary>
    public LampTiles(GpuContext ctx)
    {
        this._ctx = ctx;
        _program = ctx.Shaders.Compute(LampShadowShaders.TileFill, "lamp tile fill",
        [
            (0, DescriptorType.AccelerationStructureKhr),
            (1, DescriptorType.StorageBuffer),
            (2, DescriptorType.UniformBuffer),
            (3, DescriptorType.StorageImage),
        ], GpuSetLayout.Bindless);
        _pipeline = ctx.Pipelines.Get(new ComputePipelineDesc(_program, "lamp tile fill"));
        _atlas = MakeAtlas(StartSize, null);

        for (int i = 0; i < MovingSlots; i++)
        {
            _squares.Allocate(MovingSide, out int x, out int y);
            _movingTiles[i] = (x, y);
        }
    }

    /// <summary>
    /// The tiles' atlas.
    /// </summary>
    public GpuTexture Atlas => _atlas;

    /// <summary>
    /// An atlas of <paramref name="size"/> cleared to nothing hit, with <paramref name="from"/>'s texels copied into its corner. The move into the
    /// general layout goes on the clear's own buffer: made mid-frame (the first frame with tiled lamps), it went on the frame's pre-frame buffer,
    /// which runs after this one, and its move from the undefined layout let the driver drop the clear.
    /// </summary>
    GpuTexture MakeAtlas(int size, GpuTexture? from)
    {
        var use = TextureUse.Storage | TextureUse.Sampled | TextureUse.TransferDst | TextureUse.TransferSrc;
        var cmd = _ctx.Device.BeginImmediate();
        var atlas = _ctx.CreateTexture(new TextureDesc(InternalFormat.R16, size, size, Use: use, Name: "lamp tiles"), cmd);
        var clear = new ClearColorValue(1f, 1f, 1f, 1f);
        var range = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1);
        _ctx.Device.Vk.CmdClearColorImage(cmd, _ctx.Device.NativeImage(atlas), ImageLayout.General, &clear, 1, &range);
        if (from is not null) CopyCorner(cmd, from, atlas);
        _ctx.Device.EndImmediate(cmd);

        return atlas;
    }

    /// <summary>
    /// <paramref name="from"/>'s texels into the same places of <paramref name="to"/>, after the clear before it.
    /// </summary>
    void CopyCorner(CommandBuffer cmd, GpuTexture from, GpuTexture to)
    {
        var after = AccessFlags.TransferWriteBit | AccessFlags.TransferReadBit;
        var barrier = new MemoryBarrier(StructureType.MemoryBarrier, null, AccessFlags.TransferWriteBit, after);
        _ctx.Device.Vk.CmdPipelineBarrier(cmd, PipelineStageFlags.TransferBit, PipelineStageFlags.TransferBit, 0, 1, &barrier, 0, null, 0, null);
        var layers = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1);
        var region = new ImageCopy(layers, default, layers, default, new Extent3D((uint)from.Desc.Width, (uint)from.Desc.Height, 1));
        _ctx.Device.Vk.CmdCopyImage(cmd, _ctx.Device.NativeImage(from), ImageLayout.General, _ctx.Device.NativeImage(to), ImageLayout.General, 1,
            &region);
    }

    /// <summary>
    /// The atlas twice as wide, the tiles kept where they are: the device is let finish what it was writing into the old one (the frames in
    /// flight), which is copied into the new one's corner and freed after them.
    /// </summary>
    void Grow()
    {
        _ctx.Device.WaitIdle();
        var old = _atlas;
        _size *= 2;
        _atlas = MakeAtlas(_size, old);
        _squares.Grow();
        old.Dispose();
    }

    /// <summary>
    /// The tiles held and last frame's fill, for the console.
    /// </summary>
    public string Describe()
    {
        string tiles = $"{_entries.Values.Count(e => e.Ready)} tiles of {_entries.Count} lamps";
        string fill = $"last frame {FilledLast} filled ({RaysLast} rays), {WaitingLast} waiting";
        string moving = $"{_scene?.MovingObjects} objects moving: {_scene?.MovingDescribe}";

        return tiles + ", " + fill + "; " + moving;
    }

    /// <summary>
    /// The kernel and the atlas go.
    /// </summary>
    public void Dispose()
    {
        _ctx.Shaders.Dispose(_program);
        _atlas.Dispose();
    }

    /// <summary>
    /// The free squares of the atlas, a quadtree: a freed square joins its three siblings when they are free.
    /// </summary>
    sealed class Squares
    {
        /// <summary>
        /// Per level (side <see cref="MinTile"/> times its power of two) the free squares' corners.
        /// </summary>
        readonly HashSet<(int X, int Y)>[] _free;

        /// <summary>
        /// The level of the whole atlas now.
        /// </summary>
        int _top;

        /// <summary>
        /// One free square of <paramref name="size"/>.
        /// </summary>
        public Squares(int size)
        {
            int levels = Level(size) + 1;
            _free = new HashSet<(int, int)>[Level(AtlasSize) + 1];
            for (int i = 0; i < _free.Length; i++) _free[i] = [];
            _free[levels - 1].Add((0, 0));
            _top = levels - 1;
        }

        /// <summary>
        /// The atlas doubled: the old one is the new one's first quarter, the three others free (joined with it when it was free whole).
        /// </summary>
        public void Grow()
        {
            int side = MinTile << _top;
            _top++;
            if (_free[_top - 1].Remove((0, 0)))
            {
                _free[_top].Add((0, 0));
                return;
            }

            _free[_top - 1].Add((side, 0));
            _free[_top - 1].Add((0, side));
            _free[_top - 1].Add((side, side));
        }

        /// <summary>
        /// A free square of <paramref name="size"/>, a larger one split for it; false when none is left.
        /// </summary>
        public bool Allocate(int size, out int x, out int y)
        {
            (x, y) = (0, 0);
            int want = Level(size), at = want;
            while (at <= _top && _free[at].Count == 0) at++;
            if (at > _top) return false;

            var pick = _free[at].First();
            _free[at].Remove(pick);
            for (; at > want; at--)
            {
                int half = (MinTile << at) / 2;
                _free[at - 1].Add((pick.X + half, pick.Y));
                _free[at - 1].Add((pick.X, pick.Y + half));
                _free[at - 1].Add((pick.X + half, pick.Y + half));
            }

            (x, y) = pick;
            return true;
        }

        /// <summary>
        /// The square at <paramref name="x"/>, <paramref name="y"/> free again, joined with its siblings up the levels while they are all free.
        /// </summary>
        public void Release(int x, int y, int size)
        {
            int level = Level(size);
            while (level + 1 <= _top)
            {
                int parent = MinTile << (level + 1), px = x & ~(parent - 1), py = y & ~(parent - 1), s = MinTile << level;
                var free = _free[level];
                var s0 = (px, py);
                var s1 = (px + s, py);
                var s2 = (px, py + s);
                var s3 = (px + s, py + s);
                var cur = (x, y);
                if ((s0 != cur && !free.Contains(s0)) || (s1 != cur && !free.Contains(s1))
                    || (s2 != cur && !free.Contains(s2)) || (s3 != cur && !free.Contains(s3)))
                    break;

                free.Remove(s0);
                free.Remove(s1);
                free.Remove(s2);
                free.Remove(s3);
                (x, y) = (px, py);
                level++;
            }

            _free[level].Add((x, y));
        }

        /// <summary>
        /// The level of a square of <paramref name="size"/>.
        /// </summary>
        static int Level(int size) => BitOperations.Log2((uint)(size / MinTile));
    }

    #endregion

    #region Placement

    /// <summary>
    /// World units a tile's texel covers at the end of the lamp's reach, within the closest band (<see cref="BandEdges"/>; beyond it the first
    /// halving returns to 1.25 units per texel).
    /// </summary>
    const float TexelAtReach = 0.625f;

    /// <summary>
    /// Past this distance from the eye (to the lamp's reach) a lamp has no tile: the traced scene ends about here.
    /// </summary>
    const float TileRange = 5500;

    /// <summary>
    /// The carried lamps with a tile: the first this many within <see cref="MovingRange"/> of the eye.
    /// </summary>
    const int MovingSlots = 16;

    /// <summary>
    /// The most of the <see cref="MovingSlots"/> that lamps on turning parts take, so a base's turrets leave the carried lamps theirs (engine choice).
    /// </summary>
    const int TurningSlots = MovingSlots / 2;

    /// <summary>
    /// The side of the carried lamps' tiles.
    /// </summary>
    const int MovingSide = 256;

    /// <summary>
    /// How far from the eye a carried lamp has a tile.
    /// </summary>
    const float MovingRange = 2000;

    /// <summary>
    /// The distances from the eye where a tile's side halves (close-up band within 300 units gets 2x finer tiles for crisp interior contact
    /// shadows; beyond 300 units keeps the 1.25-unit texel budget).
    /// </summary>
    static readonly float[] BandEdges = [300, 1500, 3500];

    /// <summary>
    /// Within this distance from the eye a tile waits <see cref="NearRefillFrames"/> before being traced again, past it <see cref="FarRefillFrames"/>.
    /// </summary>
    const float NearRefillRange = 600;

    /// <summary>
    /// Frames a tile near the eye waits before being traced again.
    /// </summary>
    const int NearRefillFrames = 2;

    /// <summary>
    /// Frames a tile far from the eye waits before being traced again.
    /// </summary>
    const int FarRefillFrames = 16;

    /// <summary>
    /// A lamp's source radius per world unit of its reach.
    /// </summary>
    const float SourcePerReach = 0.005f;

    /// <summary>
    /// The smallest source radius, in world units.
    /// </summary>
    const float MinSource = 1;

    /// <summary>
    /// The largest source radius, in world units.
    /// </summary>
    const float MaxSource = 2.5f;

    /// <summary>
    /// Each placed lamp's tile.
    /// </summary>
    readonly Dictionary<WorldLight, Entry> _entries = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The tiles waiting to be traced this frame.
    /// </summary>
    readonly List<Entry> _queue = [];

    /// <summary>
    /// The carried lamps' slots in the atlas.
    /// </summary>
    readonly (int X, int Y)[] _movingTiles = new (int, int)[MovingSlots];

    /// <summary>
    /// This frame's carried lamps with a tile, their slots and the rooms they are in.
    /// </summary>
    readonly List<(WorldLight Light, int Slot, InteriorVolume? Room)> _movingNow = [];

    /// <summary>
    /// How many lamps on turning parts asked for a slot this frame.
    /// </summary>
    int _turningNow;

    /// <summary>
    /// This frame's number.
    /// </summary>
    long _frame;

    /// <summary>
    /// This frame's eye.
    /// </summary>
    Vector3 _eye;

    /// <summary>
    /// This frame's traced scene (null: none).
    /// </summary>
    GiScene? _scene;

    /// <summary>
    /// Debug (console <c>lamps tiles</c>): off goes back to the per-pixel rays for everything.
    /// </summary>
    public static bool Enabled { get; set; } = true;

    /// <summary>
    /// A new frame: its eye and its traced scene.
    /// </summary>
    public void BeginFrame(Vector3 eyeNow, GiScene? sceneNow)
    {
        _frame++;
        (_eye, _scene) = (eyeNow, sceneNow);
        _movingNow.Clear();
        _turningNow = 0;
    }

    /// <summary>
    /// The radius of the lamp's source, in world units, for its penumbra: the LIGHT record has no size (docs/formats/lights.md), so it comes from
    /// what the record does give, its reach: a torch's flame about 20 cm across, a long-throw projector's bright part about 50 cm.
    /// </summary>
    public static float SourceRadius(WorldLight l) => Math.Clamp(l.Radius * SourcePerReach, MinSource, MaxSource);

    /// <summary>
    /// A placed lamp's tile for this frame's lamp data: x its place (in units of <see cref="MinTile"/>, x + 128 y), y its side, negative for a
    /// sphere (0: no tile yet). <paramref name="room"/> is the room it belongs to, when known: what the room's mask cuts out of the picture there
    /// does not shadow the lamp (<see cref="WorldObjectRenderer.CutRoomAt"/>).
    /// </summary>
    public Vector2 Place(WorldLight l, float visibleRange, InteriorVolume? room, WorldObjectRenderer? objects)
    {
        if (!_entries.TryGetValue(l, out var e)) _entries[l] = e = new Entry { Light = l, Oct = Sphere(l) };

        e.LastUsed = _frame;
        e.EyeDistance = MathF.Max(Vector3.Distance(_eye, l.Position) - l.Radius, 0);
        e.Wanted = e.EyeDistance > MathF.Min(TileRange, visibleRange) ? 0 : SizeFor(l, e.EyeDistance, ref e.Band);
        if (_scene is { } s && e.Version != s.CasterVersion)
        {
            e.Version = s.CasterVersion;
            ulong signature = s.CastersAround(l.Position, l.Radius);
            var cut = objects?.CutRoomAt(l.Position, room);
            if (signature != e.Signature || !ReferenceEquals(cut, e.Room)) (e.Signature, e.Room, e.Dirty) = (signature, cut, true);
        }

        // A tile that holds something waits its turn before being traced again, shorter near the eye.
        if (e.Wanted > 0 && (e.Dirty || e.Wanted != e.Size)
            && (!e.Ready || _frame - e.LastFilled >= (e.EyeDistance < NearRefillRange ? NearRefillFrames : FarRefillFrames)))
            _queue.Add(e);

        return EntryTile(e);
    }

    /// <summary>
    /// The current atlas placement of <paramref name="l"/> after <see cref="Fill"/> (see <see cref="EntryTile"/>).
    /// </summary>
    public Vector2 TileOf(WorldLight l) => _entries.TryGetValue(l, out var e) ? EntryTile(e) : default;

    /// <summary>
    /// The atlas placement encoded for <c>uLightData</c>: positive/negative side when traced, <c>(0, -0.5)</c> when queued and still waiting for
    /// its first fill (so <c>lampTileVisibility</c> holds it occluded instead of flashing unshadowed through walls), and <c>(0, 0)</c> past range.
    /// </summary>
    static Vector2 EntryTile(Entry e) =>
        e.Ready ? new Vector2(Packed(e.X, e.Y), e.Oct ? -e.Size : e.Size) : e.Wanted > 0 ? new Vector2(0, WaitingSide) : default;

    /// <summary>
    /// The side of the placement of a tile that waits for its first fill.
    /// </summary>
    const float WaitingSide = -0.5f;

    /// <summary>
    /// Whether <paramref name="tile"/> (<see cref="Place"/>, <see cref="TileOf"/>) waits for its first fill.
    /// </summary>
    public static bool Waits(Vector2 tile) => tile.Y == WaitingSide;

    /// <summary>
    /// The tile of a carried lamp, or of one on a turning part (<paramref name="turning"/>, at most <see cref="TurningSlots"/>): one of the slots
    /// traced whole this frame, first come (none past <see cref="MovingRange"/> or the slots).
    /// </summary>
    public Vector2 PlaceMoving(WorldLight l, WorldObjectRenderer? objects, bool turning = false)
    {
        if (_movingNow.Count == MovingSlots || Vector3.Distance(_eye, l.Position) - l.Radius > MovingRange) return default;
        if (turning && ++_turningNow > TurningSlots) return default;

        var (x, y) = _movingTiles[_movingNow.Count];
        _movingNow.Add((l, _movingNow.Count, objects?.CutRoomAt(l.Position, null)));

        return new Vector2(Packed(x, y), Sphere(l) ? -MovingSide : MovingSide);
    }

    /// <summary>
    /// Whether the lamp's tile is a direction-mapped sphere: a point lamp, or a cone too wide for one plane.
    /// </summary>
    static bool Sphere(WorldLight l) => l.Type != WorldLightType.Spot || MathF.Max(l.InnerAngle, l.OuterAngle) > MathF.PI * 5 / 6;

    /// <summary>
    /// The tile's side for a lamp: its reach over the texel wanted, halved per band of distance from the eye; a band changes only 15 % past its edge.
    /// </summary>
    static int SizeFor(WorldLight l, float distance, ref int band)
    {
        int b = 0;
        while (b < BandEdges.Length && distance > BandEdges[b] * (b < band ? 1 : 1.15f)) b++;
        band = b;

        float span = Sphere(l) ? 3.5f * l.Radius : 2 * MathF.Tan(MathF.Max(l.InnerAngle, l.OuterAngle) * 0.5f) * l.Radius;
        int size = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(span / TexelAtReach, 1));

        return Math.Clamp(size >> b, MinTile, MaxTile);
    }

    /// <summary>
    /// A tile's place as the lamp data holds it: in units of <see cref="MinTile"/>, x + 128 y.
    /// </summary>
    static float Packed(int x, int y) => x / MinTile + y / MinTile * 128;

    /// <summary>
    /// A placed lamp's tile and when it was traced.
    /// </summary>
    sealed class Entry
    {
        /// <summary>
        /// The lamp.
        /// </summary>
        public required WorldLight Light;

        /// <summary>
        /// The tile's corner in the atlas, x.
        /// </summary>
        public int X;

        /// <summary>
        /// The tile's corner in the atlas, y.
        /// </summary>
        public int Y;

        /// <summary>
        /// The tile's side (0: no square held).
        /// </summary>
        public int Size;

        /// <summary>
        /// The band of distance from the eye the tile's side was last sized for.
        /// </summary>
        public int Band;

        /// <summary>
        /// Whether the tile has been traced and can be read.
        /// </summary>
        public bool Ready;

        /// <summary>
        /// Whether what stands in the lamp's reach changed since the tile was traced.
        /// </summary>
        public bool Dirty = true;

        /// <summary>
        /// Whether the tile is a direction-mapped sphere (<see cref="Sphere"/>).
        /// </summary>
        public bool Oct;

        /// <summary>
        /// The signature of what stands in the lamp's reach (<see cref="GiScene.CastersAround"/>).
        /// </summary>
        public ulong Signature;

        /// <summary>
        /// The room the lamp hangs in, whose mask cuts rocks, plants and ground out of the picture (null: none).
        /// </summary>
        public InteriorVolume? Room;

        /// <summary>
        /// The scene's caster version the signature was taken at.
        /// </summary>
        public long Version = -1;

        /// <summary>
        /// The frame the lamp was last placed.
        /// </summary>
        public long LastUsed;

        /// <summary>
        /// The frame the tile was last traced.
        /// </summary>
        public long LastFilled = long.MinValue / 2;

        /// <summary>
        /// The side this frame wants (0: no tile).
        /// </summary>
        public int Wanted;

        /// <summary>
        /// The distance from the eye to the lamp's reach.
        /// </summary>
        public float EyeDistance;
    }

    #endregion

    #region Fill

    /// <summary>
    /// The fill kernel's descriptor bindings.
    /// </summary>
    const int Bindings = 4;

    /// <summary>
    /// Most tiles a frame's fill traces: the kernel's job array.
    /// </summary>
    const int JobLimit = 80;

    /// <summary>
    /// Most footprint edges of the rooms of a frame's jobs, a room shared by its lamps counted once (engine choice: with the jobs under the 16 KB
    /// every device takes as a uniform block).
    /// </summary>
    const int PlaneLimit = 512;

    /// <summary>
    /// Rays spent on tiles in a frame (at least one tile is filled): what a town costs to come in, spread over a few frames.
    /// </summary>
    const long RaysPerFrame = 3_000_000;

    /// <summary>
    /// Entries unused for this many frames give their place back.
    /// </summary>
    const int KeepFrames = 900;

    /// <summary>
    /// World units a ray from the lamp leaves out at its start: the lamp's own housing and mast. Standing that near the source a blocker's penumbra
    /// would cover everything the lamp lights.
    /// </summary>
    const float NearSkip = 15;

    /// <summary>
    /// On a large lamp a ray leaves out this many of the source's radii instead, when that is more than <see cref="NearSkip"/>.
    /// </summary>
    const float FixtureSources = 8;

    /// <summary>
    /// A lamp whose housing the rays pass by name (its emitter: interior lamps and standalone outdoor light fixtures/fires) leaves out this many of
    /// the source's radii alone: 0.5 to 1.25 units. With <see cref="NearSkip"/> (15 units) a campfire or torch beside a wall skipped the wall's inner
    /// face, hitting its outer face (leaking a bright strip along the wall's base) or missing the wall entirely; at 2 radii a campfire touching a
    /// wall still skipped the inner face.
    /// </summary>
    public const float EmitterSources = 0.5f;

    /// <summary>
    /// What a ray from <paramref name="l"/> leaves out at its start (world units): see <see cref="NearSkip"/> and <see cref="EmitterSources"/>.
    /// The traced rays to the lamp end as short of it (<c>LampShadowShaders</c>' <c>lampSkipOf</c>).
    /// </summary>
    static float SkipOf(WorldLight l, uint emitter) =>
        emitter != 0 ? EmitterSources * SourceRadius(l) : MathF.Max(NearSkip, FixtureSources * SourceRadius(l));

    /// <summary>
    /// The fill kernel's program.
    /// </summary>
    readonly GpuProgram _program;

    /// <summary>
    /// The fill kernel's pipeline.
    /// </summary>
    readonly GpuComputePipeline _pipeline;

    /// <summary>
    /// The entries to clear or forget.
    /// </summary>
    readonly List<Entry> _stale = [];

    /// <summary>
    /// This frame's jobs.
    /// </summary>
    readonly Job[] _jobs = new Job[JobLimit];

    /// <summary>
    /// The kernel's constants: a header, the jobs and their rooms' edges.
    /// </summary>
    readonly byte[] _block = new byte[16 + JobLimit * JobVectors * 16 + PlaneLimit * 16];

    /// <summary>
    /// A job's vectors in the constants.
    /// </summary>
    const int JobVectors = 5;

    /// <summary>
    /// The edges of this frame's rooms (<see cref="_rooms"/>): the inward normal in X/Z and its offset, relative to the scene's origin.
    /// </summary>
    readonly Vector4[] _planes = new Vector4[PlaneLimit];

    /// <summary>
    /// The edges in <see cref="_planes"/>.
    /// </summary>
    int _planeCount;

    /// <summary>
    /// The rooms of this frame's jobs and what a job holds of each (<see cref="Job.Room"/>).
    /// </summary>
    readonly List<(InteriorVolume Room, Vector4 Value)> _rooms = [];

    /// <summary>
    /// Tiles traced last frame.
    /// </summary>
    public int FilledLast { get; private set; }

    /// <summary>
    /// Tiles waiting last frame.
    /// </summary>
    public int WaitingLast { get; private set; }

    /// <summary>
    /// Rays spent on tiles last frame.
    /// </summary>
    public long RaysLast { get; private set; }

    /// <summary>
    /// Traces the carried lamps' tiles and those waiting, what has no tile yet first and then nearest the eye, within the frame's rays.
    /// <paramref name="scene"/> holds this frame's top level.
    /// </summary>
    public void Fill(GiScene scene, WorldLamps lamps)
    {
        (FilledLast, RaysLast, WaitingLast) = (0, 0, _queue.Count);
        Forget();
        if (scene.Top is null)
        {
            _queue.Clear();
            return;
        }

        _queue.Sort((a, b) => a.Ready != b.Ready ? a.Ready.CompareTo(b.Ready) : a.EyeDistance.CompareTo(b.EyeDistance));
        var done = new List<(Entry E, int X, int Y, int Size)>();
        uint groups = 0;
        int count = AddJobs(scene, lamps, done, ref groups, out long rays);
        _queue.Clear();
        if (count == 0) return;

        RecordFill(scene, count, groups);
        foreach (var (e, x, y, size) in done)
        {
            if (e.Size > 0 && size != e.Size) _squares.Release(e.X, e.Y, e.Size);
            (e.X, e.Y, e.Size, e.Ready, e.Dirty, e.LastFilled) = (x, y, size, true, false, _frame);
        }

        FilledLast = done.Count;
        RaysLast = rays;
    }

    /// <summary>
    /// The carried lamps' jobs, then the waiting tiles' within the frame's jobs and rays, a place reserved for each; returns the jobs.
    /// </summary>
    int AddJobs(GiScene scene, WorldLamps lamps, List<(Entry E, int X, int Y, int Size)> done, ref uint groups, out long rays)
    {
        int count = 0;
        rays = 0;
        _rooms.Clear();
        _planeCount = 0;
        foreach (var (l, slot, room) in _movingNow)
        {
            var (x, y) = _movingTiles[slot];
            var cut = RoomValue(scene, lamps, room, PlaneLimit - WorldLamps.MaxRoomEdges) ?? default;
            _jobs[count++] = JobFor(scene, l, x, y, MovingSide, Sphere(l), lamps.Emitter(l.PlacementId), cut, ref groups);
        }

        foreach (var e in _queue)
        {
            if (count == JobLimit) break;

            long cost = (long)e.Wanted * e.Wanted;
            if (done.Count > 0 && rays + cost > RaysPerFrame) break;

            // No place left for its room's edges: it waits for the next frame.
            if (RoomValue(scene, lamps, e.Room, PlaneLimit) is not { } cut) break;

            int x, y, size = e.Wanted;
            if (size == e.Size) (x, y) = (e.X, e.Y);
            else if (!Reserve(size, e, out x, out y)) continue;

            _jobs[count++] = JobFor(scene, e.Light, x, y, size, e.Oct, lamps.Emitter(e.Light.PlacementId), cut, ref groups);
            done.Add((e, x, y, size));
            rays += cost;
        }

        return count;
    }

    /// <summary>
    /// What a job holds of <paramref name="room"/> (<see cref="Job.Room"/>), its edges added to <see cref="_planes"/> the first time a frame asks;
    /// zero for no room, null when the edges do not fit under <paramref name="limit"/> (the carried lamps leave room for one waiting tile's).
    /// </summary>
    Vector4? RoomValue(GiScene scene, WorldLamps lamps, InteriorVolume? room, int limit)
    {
        if (room is null) return Vector4.Zero;
        foreach (var (known, held) in _rooms)
            if (ReferenceEquals(known, room)) return held;

        var footprint = lamps.RoomFootprint(room);
        if (_planeCount + footprint.Length > limit) return null;

        var value = new Vector4(_planeCount, footprint.Length, room.CutHeights.Min - scene.Origin.Y, room.CutHeights.Max - scene.Origin.Y);
        var origin = new Vector2(scene.Origin.X, scene.Origin.Z);
        for (int i = 0; i < footprint.Length; i++) _planes[_planeCount++] = new Vector4(WorldLamps.RoomEdge(footprint, i, origin), 0);

        _rooms.Add((room, value));
        return value;
    }

    /// <summary>
    /// The jobs into the frame's constants and the kernel over them, one workgroup per 8 texels square.
    /// </summary>
    void RecordFill(GiScene scene, int count, uint groups)
    {
        var header = new Vector4(count, 0, 0, 0);
        MemoryMarshal.Write(_block, in header);
        MemoryMarshal.AsBytes(_jobs.AsSpan(0, count)).CopyTo(_block.AsSpan(16));
        MemoryMarshal.AsBytes(_planes.AsSpan(0, _planeCount)).CopyTo(_block.AsSpan(16 + JobLimit * JobVectors * 16));
        var constants = _ctx.Frame.Constants.Write<byte>(_block, 256);

        var cmd = (CommandList)_ctx.BeginNative("lamp tiles");
        cmd.BeginLabel("lamp tiles");
        cmd.Barrier(BarrierBatch.Full);
        Push(cmd, scene, constants, (ulong)_block.Length);
        cmd.BindPipeline(_pipeline);
        cmd.BindBindlessTable(_program, 1, GpuBindPoint.Compute);
        cmd.Dispatch(groups, 1);
        cmd.Barrier(BarrierBatch.Full);
        cmd.EndLabel();
        _ctx.EndNative(cmd);
    }

    /// <summary>
    /// A lamp's job, its first workgroup <paramref name="groups"/>, which then counts its workgroups.
    /// </summary>
    static Job JobFor(GiScene scene, WorldLight l, int x, int y, int side, bool sphere, uint emitter, Vector4 room, ref uint groups)
    {
        float outer = MathF.Max(l.InnerAngle, l.OuterAngle);
        var job = new Job
        {
            Position = new Vector4(l.Position - scene.Origin, l.Radius),
            Axis = new Vector4(l.Direction, MathF.Cos(outer * 0.5f)),
            Tile = new Vector4(x, y, side, sphere ? 1 : 0),
            More = new Vector4(emitter, groups, side / 8, SkipOf(l, emitter)),
            Room = room,
        };
        groups += (uint)(side / 8 * (side / 8));

        return job;
    }

    /// <summary>
    /// A place for a tile of <paramref name="size"/>, taken from the tiles no lamp of this frame uses when the atlas is full.
    /// </summary>
    bool Reserve(int size, Entry forEntry, out int x, out int y)
    {
        if (_squares.Allocate(size, out x, out y)) return true;

        _stale.Clear();
        foreach (var e in _entries.Values)
            if (e.Size > 0 && e.LastUsed != _frame && !ReferenceEquals(e, forEntry)) _stale.Add(e);

        _stale.Sort((a, b) => a.LastUsed.CompareTo(b.LastUsed));
        foreach (var e in _stale)
        {
            Clear(e);
            if (_squares.Allocate(size, out x, out y)) return true;
        }

        // Full of tiles this frame's lamps use: the atlas grows while it can.
        while (_size < AtlasSize)
        {
            Grow();
            if (_squares.Allocate(size, out x, out y)) return true;
        }

        return false;
    }

    /// <summary>
    /// The entries unused for more than <see cref="KeepFrames"/> give their squares back and go.
    /// </summary>
    void Forget()
    {
        _stale.Clear();
        foreach (var e in _entries.Values)
            if (_frame - e.LastUsed > KeepFrames) _stale.Add(e);

        foreach (var e in _stale)
        {
            Clear(e);
            _entries.Remove(e.Light);
        }
    }

    /// <summary>
    /// The entry's square given back: it has no tile and waits to be traced.
    /// </summary>
    void Clear(Entry e)
    {
        if (e.Size > 0) _squares.Release(e.X, e.Y, e.Size);
        (e.Size, e.Ready, e.Dirty) = (0, false, true);
    }

    /// <summary>
    /// The kernel's descriptors: the top level, the geometry records, the jobs and the atlas.
    /// </summary>
    void Push(CommandList cmd, GiScene scene, Transient constants, ulong bytes)
    {
        var storage = new DescriptorImageInfo(default, _ctx.Device.ViewAt(_atlas.View().Index), ImageLayout.General);
        var top = scene.Top!.Handle;
        var asWrite = new WriteDescriptorSetAccelerationStructureKHR
        {
            SType = StructureType.WriteDescriptorSetAccelerationStructureKhr,
            AccelerationStructureCount = 1,
            PAccelerationStructures = &top,
        };
        var records = new DescriptorBufferInfo(_ctx.Device.BufferAt(scene.Records.Buffer.Index), scene.Records.Offset, scene.Records.Size);
        var uniform = new DescriptorBufferInfo(_ctx.Device.BufferAt(constants.Handle.Index), constants.Offset, bytes);

        var writes = stackalloc WriteDescriptorSet[Bindings];
        writes[0] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet, PNext = &asWrite, DstBinding = 0, DescriptorCount = 1,
            DescriptorType = DescriptorType.AccelerationStructureKhr,
        };
        writes[1] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet, DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer,
            PBufferInfo = &records,
        };
        writes[2] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet, DstBinding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.UniformBuffer,
            PBufferInfo = &uniform,
        };
        writes[3] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet, DstBinding = 3, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage,
            PImageInfo = &storage,
        };
        cmd.PushDescriptors(_program, 0, new ReadOnlySpan<WriteDescriptorSet>(writes, Bindings), GpuBindPoint.Compute);
    }

    /// <summary>
    /// One tile's job as the kernel's <c>uJob</c> reads it.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Job
    {
        /// <summary>
        /// The lamp's position relative to the scene's origin, and its reach.
        /// </summary>
        public Vector4 Position;

        /// <summary>
        /// The lamp's axis and the cosine of its outer half angle.
        /// </summary>
        public Vector4 Axis;

        /// <summary>
        /// The tile's corner, its side and whether it is a sphere.
        /// </summary>
        public Vector4 Tile;

        /// <summary>
        /// The lamp's emitter, the first workgroup, the workgroups per row and what a ray leaves out at its start.
        /// </summary>
        public Vector4 More;

        /// <summary>
        /// The room whose mask cuts rocks, plants and ground out of the picture round the lamp: its first edge in the planes, its edges (0: no
        /// room), and its height range relative to the scene's origin.
        /// </summary>
        public Vector4 Room;
    }

    #endregion
}
