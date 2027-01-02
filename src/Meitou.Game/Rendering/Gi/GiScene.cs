using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Data.World;
using Meitou.Game.Rendering.Foliage;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Gpu.Core;
using Meitou.Game.Rendering.Objects;
using Meitou.Game.Rendering.Profiling;
using Meitou.Game.Rendering.Terrain;
using Silk.NET.Vulkan;
using RayObject = Meitou.Game.Rendering.Objects.WorldObjectRenderer.RayObject;

namespace Meitou.Game.Rendering.Gi;

/// <summary>
/// What a traced hit reads of its geometry (64 bytes, <c>GiShaders.Geometry</c>): the vertex positions (three floats at the start of each vertex,
/// <see cref="Stride"/> apart) and the triangle's three 32-bit indices, by device address.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct GeometryRecord
{
    /// <summary>
    /// The device addresses of the vertices and of the indices.
    /// </summary>
    public ulong Vertices, Indices;

    /// <summary>
    /// The bytes from one vertex to the next, and what the geometry is (<see cref="Terrain"/>, <see cref="Object"/> or <see cref="Foliage"/>).
    /// </summary>
    public uint Stride, Kind;

    /// <summary>
    /// The surface's diffuse map in the bindless table (0: none, the probes take a constant albedo), written each frame per instance.
    /// </summary>
    public uint Texture;

    /// <summary>
    /// For a cut-out geometry (not opaque in its structure: leaves): the map whose alpha cuts it and the threshold (a hit below it is passed
    /// through).
    /// </summary>
    public uint AlphaTexture;

    /// <summary>
    /// The alpha below which a hit on a cut-out geometry is passed through.
    /// </summary>
    public float AlphaThreshold;

    /// <summary>
    /// The frame's interior lamp owner (0: no emitter), excluded from its own lamp's shadow query.
    /// </summary>
    public uint Emitter;

    /// <summary>
    /// The map that cuts a part of an object, for the traced sun and the GI's rays (<c>solid</c>).
    /// </summary>
    public uint SunMap;

    /// <summary>
    /// The threshold of <see cref="SunMap"/>.
    /// </summary>
    public float SunCut;

    /// <summary>
    /// For a character: its part's diffuse map and head map in the bindless table (0: none), and its tint (RGBA8; alpha 0: a hair, whose map is a
    /// brightness).
    /// </summary>
    public uint CharacterDiffuse, CharacterHead, CharacterTint;

    /// <summary>
    /// Bit 0: an object lit as an interior (<c>WorldObjectRenderer.RayInterior</c>): a ray's hit on it takes the probes' light in full, none of the
    /// sky's. Bit 1: the floor view hides it (<c>WorldObjectRenderer.RayHidden</c>): the radiance cache's and the traced sun's rays may
    /// pass it. Bit 2 (<see cref="MapFeature"/>): an interior mask cuts it. Bits 8 to 15: how much of a caster not wholly shown the sun's rays
    /// take (<see cref="Fade"/>; 0: all of it).
    /// </summary>
    public uint Interior;

    /// <summary>
    /// <see cref="Interior"/>'s bit for a map feature: like the rocks and plants (told by their <see cref="Kind"/>) it is not drawn inside a
    /// building's interior mask, so a lamp's rays pass it there (<see cref="LampTiles"/>).
    /// </summary>
    public const uint MapFeature = 4;

    /// <summary>
    /// <see cref="Interior"/>'s bits for a caster shown by <paramref name="weight"/> (0 to 1): none when whole, else 1 to 254 of 255 in bits 8 to 15.
    /// </summary>
    public static uint Fade(float weight) => weight >= 0.999f ? 0 : (uint)Math.Clamp((int)(weight * 255), 1, 254) << 8;

    /// <summary>
    /// The record's size in bytes.
    /// </summary>
    public const int Size = 64;

    /// <summary>
    /// <see cref="Kind"/>: what the geometry is (the debug views colour by it; a terrain hit takes the ground colour map). Grass: the traced sun's
    /// cards (<see cref="TracedGrass"/>); Character: <see cref="TracedCharacters"/>.
    /// </summary>
    public const uint Terrain = 0, Object = 1, Foliage = 2, Grass = 3, Character = 4;
}

/// <summary>
/// The scene the global illumination traces (docs/render-gi.md "The traced scene"): the terrain as two height-field grids around the eye (fine and
/// coarse, built from the CPU height snapshot on a worker and rebuilt when the eye has moved an eighth of their side), one bottom-level structure
/// per object mesh (from the mesh's own vertex and index buffers, its finest held level) and a top-level structure over everything within
/// <see cref="Range"/>, rebuilt every frame. Positions are relative to <see cref="Origin"/> (the eye, rounded), so floats keep their precision
/// far from the world's centre. Render thread only.
/// </summary>
internal sealed unsafe class GiScene : IDisposable
{
    #region Settings

    /// <summary>
    /// Most instances in the top-level structure, and most geometry records. At 16384 a stand of bushes (save trees-shadows: 12000 to 15000 small
    /// foliage casters in reach and over 3 pixels, 1600 to 1900 trees) overflowed the foliage's share, and the bushes left out, the smallest on screen,
    /// changed as the eye moved: their shadows came and went (the user's "unstable blobs" on and round foliage).
    /// </summary>
    public const int MaxInstances = 65536, MaxRecords = 196608;

    /// <summary>
    /// The objects' range the probes need (<see cref="Range"/>'s default; the traced sun takes it to the shadows' range).
    /// </summary>
    public const float ProbeRange = 6000;

    /// <summary>
    /// How far the eye may leave the origin before the origin follows (rounded to 64), and the grid the object set is selected on.
    /// </summary>
    const float OriginSlack = 1024, SelectionSnap = 128;

    /// <summary>
    /// Most new object structures built in one frame (the rest wait for the next).
    /// </summary>
    public int MaxBuildsPerFrame { get; set; } = 32;

    /// <summary>
    /// Objects whose bounds come this close to the eye are in the scene.
    /// </summary>
    public float Range { get; set; } = ProbeRange;

    /// <summary>
    /// Foliage (trees, bushes, rocks) whose bounding radius is at least <see cref="FoliageMinSize"/> (0: none) and whose bounds come within
    /// <see cref="FoliageRange"/> of the eye is in the scene.
    /// </summary>
    public float FoliageRange { get; set; } = 4000;

    /// <summary>
    /// The smallest bounding radius of foliage in the scene (0: no foliage), aligned with <see cref="FoliageSizes.LargeFrom"/> so large rocks and
    /// trees are not demoted into the small-foliage budget.
    /// </summary>
    public float FoliageMinSize { get; set; } = FoliageSizes.LargeFrom;

    /// <summary>
    /// True (default; the bench's gi-top-reuse switch): the origin and the object set change in coarse steps and a top level whose instances are
    /// those of its slot's last build is not built again.
    /// </summary>
    public bool ReuseTop { get; set; } = true;

    /// <summary>
    /// True when the last <see cref="Update"/> left the top level as it was.
    /// </summary>
    public bool TopReused { get; private set; }

    /// <summary>
    /// True: the top level is built for tracing (the build takes longer); the default while it is built rarely (<see cref="ReuseTop"/>), the bench's
    /// gi-top-trace switch.
    /// </summary>
    public bool TopFastTrace { get; set; } = true;

    /// <summary>
    /// True (default; the bench's gi-lazy-scene switch; needs <see cref="ReuseTop"/>): everything that changes the traced scene changes at once, when
    /// the eye crosses into another cell of
    /// <see cref="EpochSize"/>: the object selection, the foliage block, the origin and the terrain grids that have finished sampling. Between those
    /// commits the instances stay as they are and the top level is not built. A moving camera used to change one of them nearly every frame (the
    /// selection snap 128 units, the foliage 250, a terrain grid 512 and its completion later).
    /// </summary>
    public bool LazyScene { get; set; } = true;

    /// <summary>
    /// True (default; the bench's gi-top-shared switch): one top-level structure for all frame slots. The frame's full barrier orders each frame's
    /// builds after the traces of the frames before, so the slots need none of their own, and a changed scene is built once, not once per slot.
    /// </summary>
    public bool SharedTop { get; set; } = true;

    /// <summary>
    /// This frame's sun is traced (docs/render-shadows.md "Traced sun"): what the probes do not need joins the scene under instance masks of its
    /// own (the small foliage near the eye, the grass, the characters), and the cut-out parts of the objects report their candidates. Set before
    /// <see cref="Update"/>.
    /// </summary>
    public bool Traced { get; set; }

    /// <summary>
    /// This frame's lamps trace their shadows (docs/render-lights.md "Traced lamp shadows"): the small foliage and the grass join the scene as for
    /// <see cref="Traced"/>. Set before <see cref="Update"/>.
    /// </summary>
    public bool LampShadows { get; set; }

    /// <summary>
    /// Characters are kept in the traced scene for their gathered indirect light (<c>PostOptions.CharacterOcclusion</c>, docs/render-gi.md
    /// "Characters") even when neither <see cref="Traced"/> nor <see cref="LampShadows"/> is active. Set before <see cref="Update"/>.
    /// </summary>
    public bool TraceCharacters { get; set; }

    /// <summary>
    /// The scene holds no terrain and no foliage this frame (the character editor's bar; the objects are filtered by
    /// <see cref="WorldObjectRenderer.Isolated"/>).
    /// </summary>
    public bool SkipWorld { get; set; }

    /// <summary>
    /// How far from the eye the grass is traced (<see cref="TracedGrass"/>): where the traced sun's share ends, set before <see cref="Update"/>.
    /// </summary>
    public float GrassReach { get; set; } = TracedGrass.MinRange;

    /// <summary>
    /// The skin scattering table's bindless index (<c>CharacterRenderer.SkinTable</c>; 0: skin shades plainly), for the lamps' shadow pass.
    /// </summary>
    public uint SkinTable { get; set; }

    /// <summary>
    /// Whether the traced sun sees grass at all (<c>PostOptions.TracedGrass</c>).
    /// </summary>
    public bool GrassShadows { get; set; } = true;

    /// <summary>
    /// The interior masks near the eye, whose grass leaves the traced scene (<see cref="InteriorMaskRenderer.Cuts"/>).
    /// </summary>
    public IReadOnlyList<InteriorMaskCut> InteriorCuts { get; set; } = [];

    /// <summary>
    /// The main view's pixels per radian (set each frame): what a caster's size on screen is judged with. Bushes, small trees and characters cast in
    /// the traced sun while their bounds are at least <see cref="CasterPixels"/> across, up to <see cref="Range"/> (the shadow distance); a fixed
    /// 3000 units (4000 for characters) left them without a shadow while still plainly in view, further off or through a long lens.
    /// </summary>
    public float PixelsPerRadian { get; set; } = 1080 / (2 * MathF.Tan(Data.World.KenshiCamera.FieldOfView / 2));

    /// <summary>
    /// The pixels across a caster's bounds must reach on screen for it to cast in the traced sun (see <see cref="PixelsPerRadian"/>).
    /// </summary>
    public float CasterPixels { get; set; } = 3;

    #endregion

    #region Scene state

    /// <summary>
    /// The cell of the eye (a cube of this many units) that <see cref="LazyScene"/> commits on.
    /// </summary>
    const float EpochSize = 1024;

    /// <summary>
    /// Foliage under <see cref="FoliageMinSize"/> traced for the sun alone: this radius and up, this far from the eye (past the traced range by the
    /// scene's commit step).
    /// </summary>
    const float TracedFoliageMinSize = 0.5f;

    /// <summary>
    /// Instances kept for small foliage, grass, and far/near objects (preventing distant foliage from starving cliffblocks, towns, and landmarks),
    /// and records kept free for objects and dynamic casters.
    /// </summary>
    const int SmallFoliageInstances = 10000, GrassInstances = TracedGrass.MaxInstances, ObjectReserve = 8192, RecordsKept = 32000;

    /// <summary>
    /// Refits of the top level over moving characters before it is built again.
    /// </summary>
    const int TopRefits = 30;

    /// <summary>
    /// Maximum incremental terrain tile BLAS builds per frame across all three grids.
    /// </summary>
    const int TerrainBuildBudget = 4;

    /// <summary>
    /// Shared per-frame GPU BLAS build cost budget (weighted triangle-equivalents across terrain, objects, foliage, grass, and characters)
    /// keeping <c>gpu_gi_scene</c> within 4.5 ms.
    /// </summary>
    const int FrameBlasCostBudget = 65_000;

    /// <summary>
    /// The most instances that may differ from the top level's last build for it to be refitted over them rather than built again: a walking
    /// character or a turning object changes its own, a new set of instances shifts the list and changes most.
    /// </summary>
    const int TopRefitChanges = 256;

    /// <summary>
    /// A mesh's structure not used for this many frames is dropped.
    /// </summary>
    const int KeepFrames = 600;

    /// <summary>
    /// The <see cref="EpochSize"/> cell of the eye at the last commit (<see cref="LazyScene"/>).
    /// </summary>
    (int X, int Y, int Z) _epochCell;

    /// <summary>
    /// Whether a cell was committed yet.
    /// </summary>
    bool _epochSet;

    /// <summary>
    /// Whether <see cref="Origin"/> was placed yet.
    /// </summary>
    bool _originSet;

    /// <summary>
    /// This frame's native list of the scene (null until <see cref="Open"/>).
    /// </summary>
    CommandList? _seg;

    /// <summary>
    /// Diagnostic (<c>MEITOU_DIAG_FAULT=1</c>): the step label pending for the next <see cref="Open"/> call and the last label marked on
    /// <see cref="_seg"/>.
    /// </summary>
    string? _nextStep, _markedStep;

    /// <summary>
    /// Whether this frame's list is cut into timed parts (the pass meter is on).
    /// </summary>
    bool _split;

    /// <summary>
    /// The GI diagnostics' GPU span of the update step running (from its first recorded command to the next step's, the top level's or the
    /// list's close) and its column.
    /// </summary>
    GiDiagnostics.GpuSpan _stepSpan;

    /// <summary>
    /// See <see cref="_stepSpan"/>.
    /// </summary>
    GiDiag _stepColumn;

    /// <summary>
    /// The foliage the block is rebuilt from, nearest first (reused between rebuilds).
    /// </summary>
    readonly List<(FoliageRayMesh Mesh, Matrix4x4 Transform, float Distance, Vector4 Sphere, long Appeared)> _rayFoliage = [];

    /// <summary>
    /// The small foliage candidates collected alongside <see cref="_rayFoliage"/> in a single zone scan (reused between rebuilds).
    /// </summary>
    readonly List<(FoliageRayMesh Mesh, Matrix4x4 Transform, float Distance, Vector4 Sphere, long Appeared)> _raySmallFoliage = [];

    /// <summary>
    /// When each instance of the foliage block became drawable (<c>FoliageRenderer.AppearedAt</c>).
    /// </summary>
    readonly List<long> _foliageAppeared = [];

    /// <summary>
    /// The latest of <see cref="_foliageAppeared"/>: no instance fades in once it is older than the fade.
    /// </summary>
    long _foliageNewest;

    /// <summary>
    /// The fewest updates between two gatherings that only new plants ask for (a zone's meshes come in over several frames).
    /// </summary>
    const int AppearRebuildFrames = 60;

    /// <summary>
    /// The traced sun's grass (<see cref="TracedGrass"/>), made the first frame that traces it.
    /// </summary>
    TracedGrass? _grass;

    /// <summary>
    /// The traced characters (<see cref="TracedCharacters"/>), made the first frame that traces them.
    /// </summary>
    TracedCharacters? _people;

    /// <summary>
    /// The traced characters, null before the first frame that traces them.
    /// </summary>
    internal TracedCharacters? People => _people;

    /// <summary>
    /// The <see cref="CasterAngle"/> the small foliage of the block was gathered with.
    /// </summary>
    float _foliageAngle;

    /// <summary>
    /// This frame's objects gathered by <see cref="WorldObjectRenderer.RayInstances"/> (reused).
    /// </summary>
    readonly List<RayObject> _nearObjects = [];

    /// <summary>
    /// Objects past <see cref="ProbeRange"/> paired with their angular importance key (surface distance over radius, ascending), sorted before
    /// insertion so large cliffblocks, landmarks, and nearer structures always claim TLAS slots first.
    /// </summary>
    readonly List<RayObject> _farObjects = [];

    /// <summary>
    /// The far objects' order by angular size. Reused while the snapped selection has the same priority keys.
    /// </summary>
    readonly KeySort<float, RayObject> _objectSort = new();

    /// <summary>
    /// The device context the builds are recorded on.
    /// </summary>
    readonly GpuContext _ctx;

    /// <summary>
    /// The device the structures and buffers live on.
    /// </summary>
    readonly VulkanDevice _device;

    /// <summary>
    /// Shared scratch for every Vulkan build and refit in this scene.
    /// </summary>
    readonly AccelerationStructureScratch _scratch;

    /// <summary>
    /// Compacted sizes requested for static meshes, read as each frame slot comes round.
    /// </summary>
    readonly StaticBlasQueries _compaction;

    /// <summary>
    /// The terrain grids: fine, middle and coarse, updated in that order (they share the fine one's indices; the coarse one is sunk under the
    /// middle one).
    /// </summary>
    readonly TerrainTiles[] _terrain;

    /// <summary>
    /// The object meshes' bottom-level structures, by mesh.
    /// </summary>
    readonly Dictionary<object, MeshEntry> _meshes = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Per frame slot: its instances and records buffers and its top level, allocated lazily on first <see cref="Update"/>.
    /// </summary>
    FrameSlot[]? _slots;

    /// <summary>
    /// This frame's top-level instances.
    /// </summary>
    readonly List<InstanceRecord> _instances = [];

    /// <summary>
    /// This frame's geometry records, indexed by the instances' custom index.
    /// </summary>
    readonly List<GeometryRecord> _records = [];

    /// <summary>
    /// The meshes found unused for too long by <see cref="Evict"/> (reused).
    /// </summary>
    readonly List<object> _stale = [];

    /// <summary>
    /// The updates run so far, by which the meshes' use is told.
    /// </summary>
    long _frame;

    /// <summary>
    /// The foliage instances in the foliage block.
    /// </summary>
    public int FoliageInstances { get; private set; }

    /// <summary>
    /// The characters' share of the last <see cref="Update"/> (<see cref="TracedCharacters"/>), for the statistics.
    /// </summary>
    public string CharacterStats => _people?.Describe() ?? "none";

    /// <summary>
    /// The mask pass's <c>grass</c> constants: the reach (0: no grass this frame), the tallest blade, the blind range and its fade.
    /// </summary>
    public Vector4 GrassRayParams => Casters && _grass is not null ? _grass.RayParams : default;

    /// <summary>
    /// The foliage's generated levels as the traced sun's rays take them (<see cref="FoliageRenderer.RayLodParams"/>), with z the smoothed rocks'
    /// deviation (<see cref="Terrain.RockSmoothing.RayDeviation"/>), from the last <see cref="Update"/>.
    /// </summary>
    public Vector4 FoliageLodParams { get; private set; }

    /// <summary>
    /// The fine terrain grid's square relative to the traced origin (<c>Square</c>; the mask's <c>fine</c>): the coarse grid counts from where a ray
    /// leaves it.
    /// </summary>
    public Vector4 FineTerrainSquare => _terrain[0].Square(Origin);

    /// <summary>
    /// The middle terrain grid's square relative to the traced origin (the mask's <c>mid</c>).
    /// </summary>
    public Vector4 MidTerrainSquare => _terrain[1].Square(Origin);

    /// <summary>
    /// Whether a traced blade may stand within <paramref name="radius"/> of <paramref name="centre"/> (<see cref="TracedGrass.Within"/>).
    /// </summary>
    public bool GrassWithin(Vector3 centre, float radius) => Casters && _grass is not null && _grass.Within(centre, radius);

    /// <summary>
    /// How far from the eye the grass is traced this frame (<see cref="TracedGrass.Range"/>: at least its least reach, also at night and without
    /// the traced sun, where <see cref="GrassReach"/> is 0); 0 without traced grass.
    /// </summary>
    public float GrassRange => Casters && _grass is not null ? _grass.Range : 0;

    /// <summary>
    /// The traced blades' map (<see cref="TracedGrass.Map"/>); null without traced grass.
    /// </summary>
    public TracedGrass.MapView? GrassMap => Casters && _grass is not null ? _grass.Map : null;

    /// <summary>
    /// What the probes leave out is in the scene: the small foliage, the grass and the objects' cut-out maps.
    /// </summary>
    bool Casters => Traced || LampShadows;

    /// <summary>
    /// Whether characters join the traced scene this frame (traced sun, lamp shadows, or traced character GI).
    /// </summary>
    bool HasCharacters => Casters || TraceCharacters;

    /// <summary>
    /// Instance slots reserved at the end of the top level for traced grass and characters.
    /// </summary>
    int DynamicReserve => (Casters ? GrassInstances : 0) + (HasCharacters ? TracedCharacters.MaxCharacters : 0);

    /// <summary>
    /// A caster's least radius over its distance (<see cref="CasterPixels"/> at this frame's lens).
    /// </summary>
    float CasterAngle => CasterPixels / (2 * MathF.Max(PixelsPerRadian, 1));

    /// <summary>
    /// The world position the traced coordinates are relative to (this frame's).
    /// </summary>
    public Vector3 Origin { get; private set; }

    /// <summary>
    /// This frame's top-level structure (null before the first <see cref="Update"/>).
    /// </summary>
    public AccelerationStructure? Top { get; private set; }

    /// <summary>
    /// This frame's geometry records (a storage buffer range).
    /// </summary>
    public GpuBufferBinding Records { get; private set; }

    /// <summary>
    /// The instances in the last update's top level.
    /// </summary>
    public int InstanceCount { get; private set; }

    /// <summary>
    /// A hash of the last update's terrain (its tiles' instances and records): equal while no tile was added, dropped or rebuilt and the origin
    /// held, so the sun map's cache of the ground holds (<see cref="TracedSunCache"/>).
    /// </summary>
    public ulong GroundHash { get; private set; }

    /// <summary>
    /// The still solids of each update compared with the last's, for the sun map's cache (noted while the sun is traced).
    /// </summary>
    public TracedSunChanges SunChanges { get; } = new();

    /// <summary>
    /// The object and foliage meshes with a bottom-level structure.
    /// </summary>
    public int MeshCount => _meshes.Count;

    /// <summary>
    /// The bottom-level structures built in the last update.
    /// </summary>
    public int BuiltThisFrame { get; private set; }

    /// <summary>
    /// Remaining weighted BLAS build cost for the current frame, prior frame's character BLAS cost, and whether any BLAS built this frame.
    /// </summary>
    int _blasCostRemaining, _lastCharacterBlasCost;

    /// <summary>
    /// See <see cref="_blasCostRemaining"/>.
    /// </summary>
    bool _blasBuiltAny;

    /// <summary>
    /// The bytes of the object and foliage structures held.
    /// </summary>
    public long MeshBytes { get; private set; }

    /// <summary>
    /// Render-thread time of the last <see cref="Update"/>.
    /// </summary>
    public float UpdateMs { get; private set; }

    /// <summary>
    /// A mesh's bottom-level structure and the geometry records of its parts.
    /// </summary>
    internal sealed class MeshEntry
    {
        /// <summary>
        /// The mesh's bottom-level structure.
        /// </summary>
        public required AccelerationStructure Blas;

        /// <summary>
        /// The original build address, retained as the caster identity after compaction.
        /// </summary>
        public required ulong CasterIdentity;

        /// <summary>
        /// The records of the mesh's geometries, copied per instance.
        /// </summary>
        public required GeometryRecord[] Records;

        /// <summary>
        /// Per record, the part of the mesh it is (its material in the instance's set).
        /// </summary>
        public required int[] Parts;

        /// <summary>
        /// The buffers it was built from: a reshape (BuildingLodMesh) puts new parts into the same GpuObjectMesh and frees these, so the records
        /// would point at freed memory (a hit reads its triangle: device lost).
        /// </summary>
        public required object[] Sources;

        /// <summary>
        /// The update (<see cref="_frame"/>) the structure was last in the scene.
        /// </summary>
        public long LastUsed;

        /// <summary>
        /// Whether this entry belongs to the cached foliage block.
        /// </summary>
        public bool IsFoliage;
    }

    /// <summary>
    /// A byte range occupied by the prepared foliage block. The stamp changes on a rebuild, origin or record shift, compaction or texture change.
    /// A zero length means the frame has no reusable block (including while plants are fading in).
    /// </summary>
    readonly record struct FoliageBytes(int Start, int Length, long Stamp)
    {
        /// <summary>
        /// Copies a whole scene buffer except for a block still in place in this particular destination.
        /// </summary>
        public void Copy(ReadOnlySpan<byte> source, Span<byte> destination, ref FoliageBytes held)
        {
            if (Length == 0 || this != held)
            {
                source.CopyTo(destination);
                held = this;
                return;
            }

            source[..Start].CopyTo(destination);
            int end = Start + Length;
            source[end..].CopyTo(destination[end..]);
        }
    }

    /// <summary>
    /// One frame slot's upload buffers and top level.
    /// </summary>
    sealed class FrameSlot
    {
        /// <summary>
        /// The slot's top-level instances and geometry records (upload memory).
        /// </summary>
        public required BufferAllocation Instances, Records;

        /// <summary>
        /// The unchanged ranges in the two upload buffers and the CPU copy of the last top-level build. The top may belong to another frame slot.
        /// </summary>
        public FoliageBytes InstanceBlock, RecordBlock, BuiltBlock;

        /// <summary>
        /// The slot's top-level structure (null on slots past 0 while <see cref="SharedTop"/> is true).
        /// </summary>
        public AccelerationStructure? Top;

        /// <summary>
        /// The instances (bytes) the slot's top level was last built over (ReuseTop).
        /// </summary>
        public byte[]? BuiltBytes;

        /// <summary>
        /// The bytes of <see cref="BuiltBytes"/> in use (-1: none).
        /// </summary>
        public int BuiltLength;

        /// <summary>
        /// Whether the slot's top level was last built for tracing (<see cref="TopFastTrace"/>).
        /// </summary>
        public bool BuiltTrace;

        /// <summary>
        /// The top level was built refittable (characters in it).
        /// </summary>
        public bool BuiltUpdatable;

        /// <summary>
        /// How many times the top level was refitted since it was built.
        /// </summary>
        public int Refits;
    }

    #endregion

    #region Update

    /// <summary>
    /// Makes the terrain grids and, per frame slot, the instances and records buffers and a top level; needs ray queries.
    /// </summary>
    public GiScene(GpuContext ctx)
    {
        if (!ctx.Device.HasRayQuery)
            throw new NotSupportedException("the global illumination needs ray queries (VK_KHR_ray_query)");

        _ctx = ctx;
        _device = ctx.Device;
        _scratch = new AccelerationStructureScratch(_device);
        _compaction = new StaticBlasQueries(ctx);

        // The fine grid follows the drawn ground's smooth surface at half its samples' spacing: the heightmap's 18-unit facets (resampled at 16)
        // cast saw-toothed shadow edges along ridges. The middle grid uses a 1-tile slack (4096 units) so full-zoom orbits stay inside without
        // ping-ponging mid/coarse hole rebuilds.
        var fine = new TerrainTiles(_ctx, _scratch, "gi terrain fine", TracedSunShaders.FineTerrainCells, 8, maxCache: 64);
        var mid = new TerrainTiles(_ctx, _scratch, "gi terrain mid", TracedSunShaders.MidTerrainCells, TracedSunShaders.MidTerrainSpacing, fine,
            slack: 1.0f, maxCache: 24);
        _terrain = [fine, mid, new TerrainTiles(_ctx, _scratch, "gi terrain coarse", TracedSunShaders.CoarseTerrainCells,
            TracedSunShaders.CoarseTerrainSpacing, fine, mid, maxCache: 16)];
    }

    /// <summary>
    /// Allocates the per-frame-slot upload buffers and top-level structure on first use so ray-query GPUs with GI off pay no VRAM at startup.
    /// </summary>
    FrameSlot[] EnsureSlots()
    {
        if (_slots is not null) return _slots;

        int count = _device.Frames.Count;
        var slots = new FrameSlot[count];
        for (int i = 0; i < count; i++)
        {
            slots[i] = new FrameSlot
            {
                Instances = SceneUpload(8192 * InstanceRecord.Size, "gi instances"),
                Records = SceneUpload(32768 * GeometryRecord.Size, "gi geometry records"),
                Top = i == 0 || !SharedTop ? AccelerationStructure.CreateTop(_device, MaxInstances, "gi top level", _scratch) : null,
            };
        }
        return _slots = slots;
    }

    /// <summary>
    /// Allocates mapped storage readable by both builds and tracing shaders.
    /// </summary>
    BufferAllocation SceneUpload(ulong bytes, string name)
    {
        const BufferUsageFlags use = BufferUsageFlags.ShaderDeviceAddressBit | BufferUsageFlags.StorageBufferBit
            | BufferUsageFlags.AccelerationStructureBuildInputReadOnlyBitKhr;

        return _device.Allocator.CreateBuffer(bytes, use, MemoryKind.Upload, name);
    }

    /// <summary>
    /// Uploads this frame's scene, preserving a slot's unchanged foliage unless the buffer has to grow.
    /// </summary>
    void Upload(ref BufferAllocation buffer, ReadOnlySpan<byte> bytes, string name, FoliageBytes block, ref FoliageBytes held)
    {
        if ((ulong)bytes.Length > buffer.Size)
        {
            var replacement = SceneUpload(BitOperations.RoundUpToPowerOf2((ulong)bytes.Length), name);
            _device.DeferFree(buffer);
            buffer = replacement;
            held = default;
        }

        block.Copy(bytes, new Span<byte>(buffer.Mapped, bytes.Length), ref held);
    }

    /// <summary>
    /// Records this frame's builds into a native command list: the terrain grids that finished on their worker, new object structures, and the
    /// top-level structure over the terrain and the objects of <paramref name="objects"/> near <paramref name="eye"/>. Ends with a barrier to the
    /// tracing shaders.
    /// </summary>
    public void Update(Vector3 eye, HeightSnapshot heights, WorldObjectRenderer? objects, FoliageRenderer? foliage = null, WorldLamps? lamps = null,
        Characters.CharacterRenderer? characters = null, Vector3? focus = null)
    {
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        _frame++;
        FoliageLodParams = (foliage?.RayLodParams ?? default) with { Z = Terrain.RockSmoothing.RayDeviation };

        // The scene's step (LazyScene): commit is true on the frames where the eye is in another cell than on the last commit (always, with the old
        // behaviour).
        bool lazy = ReuseTop && LazyScene, commit = true;
        if (lazy) commit = EnterCell(eye);
        var origin = Origin;
        MoveOrigin(eye, commit);
        NoteCell(commit, Origin != origin);
        var slots = EnsureSlots();
        var slot = slots[_ctx.Frame.Slot];

        // The top level and what it was built over: the first slot's for all of them, or each slot's own.
        var topSlot = SharedTop ? slots[0] : slot;
        var top = topSlot.Top ??= AccelerationStructure.CreateTop(_device, MaxInstances, "gi top level", _scratch);
        ClearFrame();
        _scratch.BeginFrame();

        // With the pass meter (MEITOU_PASS_STATS=1) the native list is cut after its barrier and before the top level, to time the barrier, the
        // bottom-level builds and the top level apart.
        _split = StageClock.OnClose is not null;
        if (_split) Open();

        long lap = GiDiagnostics.Now();
        AddScene(eye, focus, heights, objects, foliage, lamps, characters, lazy, commit, ref lap);
        Evict();
        BuildTop(slot, topSlot, top);
        _scratch.TrimIdle();
        GiDiagnostics.Lap(ref lap, GiDiag.CpuTop);

        var records = MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(_records));
        Upload(ref slot.Records, records, "gi geometry records", _recordBlock, ref slot.RecordBlock);
        CloseScene();
        Top = top;
        Records = new GpuBufferBinding(slot.Records.Handle, 0, (ulong)(Math.Max(_records.Count, 1) * GeometryRecord.Size));
        InstanceCount = _instances.Count;
        NoteTotals();
        GiDiagnostics.Lap(ref lap, GiDiag.CpuRecords);
        UpdateMs = (float)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    }

    /// <summary>
    /// The scene's instances and records, a step at a time (each a step of the native list, <see cref="BeginStep"/>, and a lap of the GI
    /// diagnostics from <paramref name="lap"/>): the compacted copies, the terrain, the near objects, the foliage block, the far objects, the
    /// compacted-size queries and the casters' cells, the grass and the characters.
    /// </summary>
    void AddScene(Vector3 eye, Vector3? focus, HeightSnapshot heights, WorldObjectRenderer? objects, FoliageRenderer? foliage, WorldLamps? lamps,
        Characters.CharacterRenderer? characters, bool lazy, bool commit, ref long lap)
    {
        BeginStep("gi scene, compact");
        CompactMeshes();
        GiDiagnostics.Lap(ref lap, GiDiag.CpuCompact);
        BeginStep("gi scene, terrain");
        AddTerrain(eye, heights, commit);
        GroundHash = HashGround();
        GiDiagnostics.Lap(ref lap, GiDiag.CpuTerrain);
        BeginStep("gi scene, objects");
        AddNearObjects(eye, objects, lamps, lazy);
        GiDiagnostics.Lap(ref lap, GiDiag.CpuObjects);
        if (SkipWorld) foliage = null;
        BeginStep("gi scene, foliage");
        if (foliage is not null && FoliageMinSize > 0) AddFoliageBlock(eye, focus, foliage, lazy, commit);
        else SunChanges.ClearFoliage();
        GiDiagnostics.Lap(ref lap, GiDiag.CpuFoliage);
        BeginStep("gi scene, far objects");
        if (objects is not null) AddFarObjects(eye, objects);
        SunChanges.Finish();
        GiDiagnostics.Lap(ref lap, GiDiag.CpuFarObjects);
        BeginStep("gi scene, blas queries");
        _compaction.Flush(Open);
        if (LampShadows) UpdateCasters();
        GiDiagnostics.Lap(ref lap, GiDiag.CpuBlasQueries);
        BeginStep("gi scene, grass");
        UpdateGrass(eye, foliage);
        GiDiagnostics.Lap(ref lap, GiDiag.CpuGrass);
        BeginStep("gi scene, characters");
        UpdateCharacters(eye, characters);
        GiDiagnostics.Lap(ref lap, GiDiag.CpuCharacters);
    }

    /// <summary>
    /// The GI diagnostics of the scene's step: the commit cell, whether it committed, and the origin and whether it moved.
    /// </summary>
    void NoteCell(bool commit, bool shifted)
    {
        if (!GiDiagnostics.Recording) return;

        GiDiagnostics.Set(GiDiag.CellX, _epochCell.X);
        GiDiagnostics.Set(GiDiag.CellY, _epochCell.Y);
        GiDiagnostics.Set(GiDiag.CellZ, _epochCell.Z);
        GiDiagnostics.Set(GiDiag.Commit, commit ? 1 : 0);
        GiDiagnostics.Set(GiDiag.OriginShift, shifted ? 1 : 0);
        GiDiagnostics.Set(GiDiag.OriginX, Origin.X);
        GiDiagnostics.Set(GiDiag.OriginY, Origin.Y);
        GiDiagnostics.Set(GiDiag.OriginZ, Origin.Z);
    }

    /// <summary>
    /// The GI diagnostics of the update's totals: the structures held, the records, the foliage block's instances and the characters.
    /// </summary>
    void NoteTotals()
    {
        if (!GiDiagnostics.Recording) return;

        GiDiagnostics.Set(GiDiag.MeshStructures, _meshes.Count);
        GiDiagnostics.Set(GiDiag.SceneRecords, _records.Count);
        GiDiagnostics.Set(GiDiag.FoliageInstances, FoliageInstances);
        GiDiagnostics.Set(GiDiag.CharactersShown, CharactersShown);
    }

    /// <summary>
    /// <see cref="GroundHash"/> over the instances and records so far: the terrain's, which come first.
    /// </summary>
    ulong HashGround()
    {
        var hash = TracedSunCache.Mix(TracedSunCache.Seed, MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(_instances)));
        return TracedSunCache.MixRecords(hash, CollectionsMarshal.AsSpan(_records));
    }

    /// <summary>
    /// Whether the eye is in another <see cref="EpochSize"/> cell than on the last commit (the cell then becomes the commit's).
    /// </summary>
    bool EnterCell(Vector3 eye)
    {
        var cell = ((int)MathF.Round(eye.X / EpochSize), (int)MathF.Round(eye.Y / EpochSize), (int)MathF.Round(eye.Z / EpochSize));
        bool commit = !_epochSet || cell != _epochCell;
        if (commit)
        {
            _epochCell = cell;
            _epochSet = true;
        }

        return commit;
    }

    /// <summary>
    /// The origin follows the eye in steps of OriginSlack, not 64 units: the instances (their transforms are relative to it) then stay the same
    /// while the eye walks, and the top level of a frame whose instances are those of its slot's last build is not built again (ReuseTop).
    /// </summary>
    void MoveOrigin(Vector3 eye, bool commit)
    {
        var rounded = new Vector3(MathF.Round(eye.X / 64) * 64, MathF.Round(eye.Y / 64) * 64, MathF.Round(eye.Z / 64) * 64);
        if (!ReuseTop || !_originSet || commit && MathF.Max(MathF.Abs(eye.X - Origin.X), MathF.Max(MathF.Abs(eye.Y - Origin.Y),
                MathF.Abs(eye.Z - Origin.Z))) > OriginSlack)
        {
            Origin = rounded;
            _originSet = true;
        }
    }

    /// <summary>
    /// Empties this frame's instances, records, casters and movers, and forgets the last frame's list.
    /// </summary>
    void ClearFrame()
    {
        _instances.Clear();
        _records.Clear();
        _instanceBlock = _recordBlock = default;
        _objectCasters.Clear();
        MovingObjects = 0;
        _movingNames.Clear();
        _movingSpheres.Clear();
        BuiltThisFrame = 0;
        _blasBuiltAny = false;
        _blasCostRemaining = _frame <= 2 ? int.MaxValue / 4
            : Math.Max(TerrainTiles.TileBuildCost, FrameBlasCostBudget - _lastCharacterBlasCost);
        _seg = null;
        _nextStep = null;
        _markedStep = null;
        _stepSpan = default;
    }

    /// <summary>
    /// The terrain grids' tiles as instances and records, each grid updated first (its builds recorded into the scene's list); none with
    /// <see cref="SkipWorld"/>.
    /// </summary>
    void AddTerrain(Vector3 eye, HeightSnapshot heights, bool commit)
    {
        int tileCap = _frame <= 2 ? TerrainBuildBudget : Math.Min(1, _blasCostRemaining / TerrainTiles.TileBuildCost);
        int budget = tileCap;
        foreach (var grid in _terrain)
        {
            if (SkipWorld) break;

            grid.Update(Open, eye, heights, commit, ref budget);
            var mask = grid.Mask;
            foreach (var tile in grid.Tiles)
            {
                if (tile.Entry is not { } entry) continue;

                // Facing culled: the grid is coarser than the drawn terrain, so a surface in a hollow lies under it and its rays must pass up through
                // it (the grid's triangles are counter-clockwise seen from above, which Vulkan's ray tracing takes as the front: RayQueryTests).
                var world = Matrix4x4.CreateTranslation(tile.Corner - Origin);
                _instances.Add(InstanceRecord.Of(world, (uint)_records.Count, mask, entry.Blas.Address, 0));
                _records.Add(tile.Record);
            }
        }
        int built = tileCap - budget;
        if (built > 0)
        {
            _blasBuiltAny = true;
            _blasCostRemaining = Math.Max(0, _blasCostRemaining - built * TerrainTiles.TileBuildCost);
        }
    }

    /// <summary>
    /// The objects near the eye that the probes need (within <see cref="ProbeRange"/>): their instances, and their parts' records with this frame's
    /// textures and emitters. Those past it go to <see cref="_farObjects"/>.
    /// </summary>
    void AddNearObjects(Vector3 eye, WorldObjectRenderer? objects, WorldLamps? lamps, bool lazy)
    {
        // The objects are those near the eye snapped to a grid of SelectionSnap (the range widened by the snap's half diagonal, so every object
        // within Range is in): the set then changes when the
        // snapped eye does, not whenever an object crosses the range, and the top level can be left as it is.
        var snapped = new Vector3(MathF.Round(eye.X / SelectionSnap), MathF.Round(eye.Y / SelectionSnap), MathF.Round(eye.Z / SelectionSnap))
            * SelectionSnap;
        var selectionEye = lazy ? new Vector3(_epochCell.X, _epochCell.Y, _epochCell.Z) * EpochSize : ReuseTop ? snapped : eye;
        float selectionRange = ReuseTop ? Range + SelectionSnap * 0.87f : Range;

        // The objects the probes need first (within ProbeRange); those past it (the traced sun's longer range) wait until the foliage and the
        // casters' reserve are in, so a longer object range never pushes the trees out of the scene.
        _farObjects.Clear();
        if (objects is null) return;

        objects.RayInstances(selectionEye, selectionRange, _nearObjects, lamps, Casters ? eye : null);
        foreach (ref readonly var item in CollectionsMarshal.AsSpan(_nearObjects))
        {
            if (item.Priority > ProbeRange + SelectionSnap)
            {
                _farObjects.Add(item with { Priority = item.Priority / MathF.Max(item.Instance.Radius, 1f) });
                continue;
            }

            if (!TryAddObject(in item, eye, objects, MaxInstances)) break;
        }
    }

    /// <summary>
    /// Background foliage gather task and reusable worker scratch.
    /// </summary>
    Task<FoliageGather>? _foliageJob;

    /// <summary>
    /// See <see cref="_foliageJob"/>.
    /// </summary>
    readonly List<FoliageRayScene.GatherGroup> _foliageGatherGroups = [];

    /// <summary>
    /// See <see cref="_foliageJob"/>.
    /// </summary>
    readonly FoliageRayScene.GatherScratch _foliageGatherScratch = new();

    /// <summary>
    /// Completed background foliage gather result installed into <see cref="_foliageBlock"/> on the render thread.
    /// </summary>
    sealed record FoliageGather(
        string Reason,
        Vector3 Anchor,
        float GatherRange,
        bool Casters,
        float CasterAngle,
        ulong AppearStamp,
        int Room,
        List<(FoliageRayMesh Mesh, Matrix4x4 Transform, float Distance, Vector4 Sphere, long Appeared)> Big,
        List<(FoliageRayMesh Mesh, Matrix4x4 Transform, float Distance, Vector4 Sphere, long Appeared)> Small);

    /// <summary>
    /// The foliage's cached block (rebuilt asynchronously on a worker when stale), moved to this frame's origin, its records with this frame's
    /// texture indices (a texture can be unloaded or move in the table between rebuilds). The block's structures stay while it holds them,
    /// including frames <see cref="SkipWorld"/> leaves the world foliage out. With <see cref="Casters"/> it leaves room for the grass and the
    /// characters.
    /// </summary>
    void AddFoliageBlock(Vector3 eye, Vector3? focus, FoliageRenderer foliage, bool lazy, bool commit)
    {
        if (_foliageJob is { IsCompleted: true })
        {
            InstallFoliage(foliage, _foliageJob.Result);
            _foliageJob = null;
        }

        var anchor = FoliageAnchor(eye, focus, out float anchorGap);
        if (_foliageJob is null && FoliageStaleReason(anchor, foliage, lazy, commit) is { } stale)
        {
            StartFoliageGather(anchor, anchorGap, foliage, stale);
            if (_foliageFrame < 0)
            {
                _foliageJob!.Wait();
                InstallFoliage(foliage, _foliageJob.Result);
                _foliageJob = null;
            }
        }

        if (HasDisposedFoliage())
        {
            SunChanges.ClearFoliage();
            return;
        }
        foreach (var entry in _foliageEntries) entry.LastUsed = _frame;
        int firstRecord = _records.Count;
        int recCount = _foliageRecords.Count;
        if (firstRecord + recCount > MaxRecords)
        {
            SunChanges.ClearFoliage();
            return;
        }

        if (_foliageBlockCompactSeen != _foliageCompactionVersion)
        {
            var blockSpan = CollectionsMarshal.AsSpan(_foliageBlock);
            var entrySpan = CollectionsMarshal.AsSpan(_foliageBlockEntries);
            for (int i = 0; i < blockSpan.Length; i++) blockSpan[i].Reference = entrySpan[i].Blas.Address;
            _foliageBlockCompactSeen = _foliageCompactionVersion;
        }

        int reserved = DynamicReserve + Math.Min(_farObjects.Count, ObjectReserve);
        int count = FoliageRoom(_foliageBlock.Count, _instances.Count, MaxInstances, reserved);
        if (count == 0)
        {
            SunChanges.ClearFoliage();
            return;
        }

        int start = _instances.Count;
        AppendFoliageInstances(start, count, firstRecord);
        AppendFoliageRecords(foliage, firstRecord, recCount);

        if (Traced) NoteFoliage(start, count, firstRecord);
        else SunChanges.ClearFoliage();

        if (Casters && FadeFoliage(start, count, firstRecord, foliage)) return;

        _instanceBlock = new(start * InstanceRecord.Size, count * InstanceRecord.Size, _blockStamp);
        _recordBlock = new(firstRecord * GeometryRecord.Size, recCount * GeometryRecord.Size, _blockStamp);
    }

    /// <summary>
    /// Appends the foliage placements with their current origin, mesh addresses and geometry record offsets.
    /// </summary>
    void AppendFoliageInstances(int start, int count, int firstRecord)
    {
        CollectionsMarshal.SetCount(_instances, start + count);
        if (_foliageReadyCount != count || _foliageReadyOrigin != Origin || _foliageReadyFirstRecord != firstRecord
            || _foliageReadyVersion != _foliageVersion || _foliageReadyCompact != _foliageCompactionVersion)
        {
            PrepareFoliageInstances(count, firstRecord);
            (_foliageReadyCount, _foliageReadyOrigin, _foliageReadyFirstRecord, _foliageReadyVersion, _foliageReadyCompact) =
                (count, Origin, firstRecord, _foliageVersion, _foliageCompactionVersion);
            _blockStamp++;
        }

        _foliageReadyInstances.AsSpan(0, count).CopyTo(CollectionsMarshal.AsSpan(_instances)[start..]);
    }

    /// <summary>
    /// Repositions the block relative to the scene and points each placement at its first record.
    /// </summary>
    void PrepareFoliageInstances(int count, int firstRecord)
    {
        if (_foliageReadyInstances.Length < count)
            _foliageReadyInstances = new InstanceRecord[Math.Max(count, Math.Max(_foliageReadyInstances.Length * 2, 4096))];

        var shift = _foliageOrigin - Origin;
        var source = CollectionsMarshal.AsSpan(_foliageBlock);
        var ready = _foliageReadyInstances.AsSpan(0, count);
        for (int i = 0; i < count; i++)
        {
            var r = source[i];
            if (shift != Vector3.Zero)
            {
                r.Transform[3] += shift.X;
                r.Transform[7] += shift.Y;
                r.Transform[11] += shift.Z;
            }

            r.CustomIndexAndMask += (uint)firstRecord;
            ready[i] = r;
        }
    }

    /// <summary>
    /// Applies current texture bindings and appends the block's records to the scene.
    /// </summary>
    void AppendFoliageRecords(FoliageRenderer foliage, int firstRecord, int recCount)
    {
        ulong texHash = RefreshFoliageTextures(foliage);
        if (texHash != _foliageTexHash || !_foliageRecordsSynced)
        {
            _blockStamp++;
            var folRecs = CollectionsMarshal.AsSpan(_foliageRecords);
            var sources = CollectionsMarshal.AsSpan(_foliageSources);
            for (int k = 0; k < recCount; k++)
            {
                var (mesh, part) = sources[k];
                (folRecs[k].Texture, folRecs[k].AlphaTexture) = mesh.Textures[part];
            }
            _foliageTexHash = texHash;
            _foliageRecordsSynced = true;
        }

        CollectionsMarshal.SetCount(_records, firstRecord + recCount);
        CollectionsMarshal.AsSpan(_foliageRecords).CopyTo(CollectionsMarshal.AsSpan(_records).Slice(firstRecord, recCount));
    }

    /// <summary>
    /// The foliage instances that still fit in the top-level structure ahead of the dynamic reserve (0 when near objects already filled it).
    /// </summary>
    internal static int FoliageRoom(int blockCount, int instanceCount, int maxInstances, int reserved) =>
        Math.Min(blockCount, Math.Max(0, maxInstances - instanceCount - reserved));

    /// <summary>
    /// Refreshes this frame's bindless textures once per unique mesh in <see cref="_foliageMeshes"/> and hashes their active indices so
    /// <see cref="AddFoliageBlock"/> skips patching tens of thousands of unchanged records.
    /// </summary>
    ulong RefreshFoliageTextures(FoliageRenderer foliage)
    {
        ulong hash = TracedSunCache.Seed;
        foreach (var mesh in _foliageMeshes)
        {
            foliage.RefreshRayTextures(mesh);
            var tex = mesh.Textures;
            for (int p = 0; p < tex.Length; p++)
            {
                hash = (hash ^ ((ulong)tex[p].Diffuse | ((ulong)tex[p].Alpha << 32))) * 1099511628211UL;
            }
        }
        return hash;
    }

    /// <summary>
    /// The plants of the block still fading in (<c>FoliageRenderer.AppearGain</c>) block their drawn share of the sun, as an object does
    /// (<see cref="GeometryRecord.Fade"/>): their instances report candidates and their records hold the share. After the sun map's keys, which
    /// take such a caster whole. Returns true during a fade, when this frame's bytes cannot be kept for later uploads.
    /// </summary>
    bool FadeFoliage(int start, int count, int firstRecord, FoliageRenderer foliage)
    {
        long now = Environment.TickCount64;
        if (foliage.AppearGain(_foliageNewest, now) >= 1) return false;

        var instances = CollectionsMarshal.AsSpan(_instances);
        var records = CollectionsMarshal.AsSpan(_records);
        for (int i = 0; i < count; i++)
        {
            uint fade = GeometryRecord.Fade(foliage.AppearGain(_foliageAppeared[i], now));
            if (fade == 0) continue;

            instances[start + i].OffsetAndFlags |= (uint)GeometryInstanceFlagsKHR.ForceNoOpaqueBitKhr << 24;
            int first = (int)(_foliageBlock[i].CustomIndexAndMask & 0xFFFFFF);
            int end = i + 1 < _foliageBlock.Count ? (int)(_foliageBlock[i + 1].CustomIndexAndMask & 0xFFFFFF) : _foliageRecords.Count;
            for (int k = first; k < end; k++) records[firstRecord + k].Interior |= fade;
        }

        return true;
    }

    /// <summary>
    /// The <paramref name="count"/> foliage instances from <paramref name="start"/> on, whose records start at <paramref name="firstRecord"/>, among
    /// the sun map's still solids.
    /// </summary>
    void NoteFoliage(int start, int count, int firstRecord)
    {
        // Only recompute and diff the foliage sun-cache keys when the block version, origin, compaction, texture indices or count changed.
        var stamp = (_foliageVersion, Origin, _foliageTexHash ^ ((ulong)_foliageBlockCompactSeen * 0x9E3779B97F4A7C15UL), count);
        if (stamp == _foliageKeysFor) return;

        _foliageKeysFor = stamp;
        _foliageKeys.Clear();
        CollectionsMarshal.SetCount(_foliageKeys, count);

        // Pre-hash each unique foliage mesh's GeometryRecords once (~50 meshes) instead of hashing ~77k records per rebuild.
        _foliageRecordHashes.Clear();
        var keys = CollectionsMarshal.AsSpan(_foliageKeys);
        var instSpan = CollectionsMarshal.AsSpan(_instances);
        var entrySpan = CollectionsMarshal.AsSpan(_foliageBlockEntries);
        var recSpan = CollectionsMarshal.AsSpan(_records);
        var blockSpan = CollectionsMarshal.AsSpan(_foliageBlock);
        int totalRecs = _foliageRecords.Count;
        for (int i = 0; i < count; i++)
        {
            var entry = entrySpan[i];
            if (!_foliageRecordHashes.TryGetValue(entry, out ulong recHash))
            {
                int first = (int)(blockSpan[i].CustomIndexAndMask & 0xFFFFFF);
                int end = i + 1 < blockSpan.Length ? (int)(blockSpan[i + 1].CustomIndexAndMask & 0xFFFFFF) : totalRecs;
                recHash = TracedSunChanges.Key(TracedSunCache.Seed, recSpan.Slice(firstRecord + first, end - first));
                _foliageRecordHashes[entry] = recHash;
            }
            var r = instSpan[start + i];
            r.CustomIndexAndMask &= 0xFF000000;
            ulong placement = HashInstance(in r);
            keys[i] = (placement ^ recHash) * 1099511628211UL;
        }

        SunChanges.UpdateFoliage(keys, CollectionsMarshal.AsSpan(_foliageSpheres)[..count]);
    }

    /// <summary>
    /// Fast 64-bit word-wise FNV-1a hash of a 64-byte <see cref="InstanceRecord"/> (8x fewer serial multiplies than byte-by-byte hashing).
    /// </summary>
    static ulong HashInstance(in InstanceRecord r)
    {
        var words = MemoryMarshal.Cast<InstanceRecord, ulong>(new ReadOnlySpan<InstanceRecord>(in r));
        ulong h = TracedSunCache.Seed;
        for (int i = 0; i < words.Length; i++) h = (h ^ words[i]) * 1099511628211UL;
        return h;
    }

    /// <summary>
    /// The objects past <see cref="ProbeRange"/> (<see cref="_farObjects"/>), sorted by angular size (largest/nearest on screen first) while room
    /// is left for the grass and the characters.
    /// </summary>
    void AddFarObjects(Vector3 eye, WorldObjectRenderer objects)
    {
        int room = MaxInstances - DynamicReserve;
        if (_instances.Count >= room) return;

        var items = CollectionsMarshal.AsSpan(_farObjects);
        foreach (int i in _objectSort.Order(items, static item => item.Priority))
            if (!TryAddObject(in items[i], eye, objects, room)) break;
    }

    /// <summary>
    /// The object into the scene when it has a structure (built now within the frame's budget) and the instances stay under
    /// <paramref name="limit"/>; false when full.
    /// </summary>
    bool TryAddObject(in RayObject item, Vector3 eye, WorldObjectRenderer objects, int limit)
    {
        if (_instances.Count >= limit) return false;

        var entry = EntryFor(item.Instance.Gpu!, objects.RayLevel(item.Instance, eye));
        if (entry is null) return true;
        if (_records.Count + entry.Records.Length > MaxRecords) return false;

        entry.LastUsed = _frame;
        AddObject(in item, entry, objects);
        return true;
    }

    /// <summary>
    /// An object's instance and its records. A part cut by its map makes the instance report candidates, whose records hold the map for the sun and
    /// the GI's rays.
    /// </summary>
    void AddObject(in RayObject item, MeshEntry entry, WorldObjectRenderer objects)
    {
        var inst = item.Instance;
        var world = inst.Transform;
        bool hidden = item.Hidden;
        bool moving = NoteObjectCaster(inst, entry, world, hidden);
        world.Translation -= Origin;
        uint first = (uint)_records.Count;

        // A caster not wholly shown (fading in, or at its range's edge) reports candidates too: the sun's ray takes its share (GeometryRecord.Fade).
        bool cut = item.Fading;
        uint feature = inst.Placed.Kind == PlacedKind.MapFeature ? GeometryRecord.MapFeature : 0;

        for (int k = 0; k < entry.Records.Length; k++)
        {
            var record = entry.Records[k];
            (record.Texture, record.SunMap, record.SunCut) = objects.RayMaps(inst.Materials!, entry.Parts[k]);
            record.Emitter = item.Emitter;
            record.Interior = item.Interior | feature;
            cut |= record.SunCut > 0;
            _records.Add(record);
        }

        // Hidden floor-view parts report candidates too so lamp shadow queries can pass them without forcing every visible caster non-opaque.
        var flags = GeometryInstanceFlagsKHR.TriangleFacingCullDisableBitKhr | (cut || hidden ? GeometryInstanceFlagsKHR.ForceNoOpaqueBitKhr : 0);
        _instances.Add(InstanceRecord.Of(world, first, moving ? TracedSunShaders.Moving : TracedSunShaders.Objects, entry.Blas.Address, flags));
        if (Traced && !moving) NoteStill(_instances.Count - 1, _records.Count, inst.Centre, inst.Radius);
    }

    /// <summary>
    /// Instance <paramref name="instance"/>, whose records end at <paramref name="recordsEnd"/>, among the sun map's still solids
    /// (<see cref="SunChanges"/>): its instance without its first record's index (which moves as the list does), and its records.
    /// </summary>
    void NoteStill(int instance, int recordsEnd, Vector3 centre, float radius)
    {
        SunChanges.Note(StillKey(instance, recordsEnd), centre, radius);
    }

    /// <summary>
    /// The sun map's key of instance <paramref name="instance"/>, whose records end at <paramref name="recordsEnd"/> (<see cref="NoteStill"/>).
    /// </summary>
    ulong StillKey(int instance, int recordsEnd)
    {
        var r = _instances[instance];
        int first = (int)(r.CustomIndexAndMask & 0xFFFFFF);
        r.CustomIndexAndMask &= 0xFF000000;
        ulong placement = HashInstance(in r);
        var records = CollectionsMarshal.AsSpan(_records)[first..recordsEnd];
        return TracedSunChanges.Key(placement, records);
    }

    /// <summary>
    /// Whether the object has moved in the last second (it then counts among this frame's movers), else notes it among the cached casters.
    /// </summary>
    bool NoteObjectCaster(ObjectStreamer.Instance inst, MeshEntry entry, in Matrix4x4 world, bool hidden)
    {
        // What keeps moving (a lift, a rotor, a falling thing) counts only once it has stood still a while: the lamps round it would be traced again
        // every frame. A door counts at once, its shadow must follow it.
        ulong casterHash = CasterHash(entry.CasterIdentity, in world);

        // First seen it stands still; an object that has moved in the last second is for the lamps' per-pixel rays, and goes into their tiles once
        // it has stopped.
        if (inst.CasterHash == 0) (inst.CasterHash, inst.CasterChanged) = (casterHash, _frame - CasterSettleFrames);
        else if (inst.CasterHash != casterHash) (inst.CasterHash, inst.CasterChanged) = (casterHash, _frame);
        bool moving = _frame - inst.CasterChanged < CasterSettleFrames;
        if (moving)
        {
            MovingObjects++;
            _movingSpheres.Add((inst.Centre, inst.Radius));
            if (_movingNames.Count < 64) _movingNames.Add(System.IO.Path.GetFileName(inst.Placed.MeshPath));
        }
        else _objectCasters.Add((hidden ? casterHash ^ 0x517CC1B727220A95UL : casterHash, inst.Centre, inst.Radius));

        return moving;
    }

    /// <summary>
    /// The traced sun's grass: its structures, within their budget, and its instances (nearest first, after everything else).
    /// </summary>
    void UpdateGrass(Vector3 eye, FoliageRenderer? foliage)
    {
        if (!Casters || foliage is null || !GrassShadows)
        {
            _grass?.Release();
            return;
        }

        _grass ??= new TracedGrass(_ctx, _scratch);
        int grassCostBudget = _frame <= 2 ? TracedGrass.MaxBuildTriangles : _blasCostRemaining;
        int grassCountBudget = _frame <= 2 ? TracedGrass.MaxBuilds
            : Math.Clamp(_blasCostRemaining / 6000 + (!_blasBuiltAny ? 1 : 0), 0, TracedGrass.MaxBuilds);
        int spent = _grass.Update(Open, foliage, eye, _frame, InteriorCuts, GrassReach, grassCountBudget, grassCostBudget,
            allowUrgentOne: !_blasBuiltAny);
        if (spent > 0)
        {
            _blasBuiltAny = true;
            _blasCostRemaining = Math.Max(0, _blasCostRemaining - spent);
        }
        _grass.Emit(_instances, _records, Origin, MaxInstances, MaxRecords);
    }

    /// <summary>
    /// The characters of the traced sun and lamps (docs/render-lights.md "Traced lamp shadows"): skinned with this update's palettes, their
    /// structures refitted, their instances last.
    /// </summary>
    void UpdateCharacters(Vector3 eye, Characters.CharacterRenderer? characters)
    {
        if (!HasCharacters || characters is null)
        {
            _people?.Release();
            _lastCharacterBlasCost = 0;
            return;
        }

        _people ??= new TracedCharacters(_ctx, _scratch);
        _people.Stamp(Open(), 0);
        _people.Update(Open, characters, eye, _frame, Range, CasterAngle);
        double skinMs = _people.GpuMs.Skin;
        _lastCharacterBlasCost = skinMs > 0
            ? Math.Clamp((int)(skinMs * 65_000), 0, FrameBlasCostBudget / 2)
            : Math.Min(_people.Shown * 1_500, 45_000);
        _people.Emit(_instances, _records, Origin, MaxInstances, MaxRecords);
    }

    /// <summary>
    /// The top level, over this frame's instances: built again only when they are not those of its slot's last build (the eye still or walking,
    /// the origin and the object set hold, see ReuseTop). The instances are plain data, so equal bytes are an equal structure. Characters and the
    /// near grass move: their structures were refitted this frame, so the top level is refitted over them, and over the few instances that
    /// differ (a walking character's place, a turning object: an update may change the instances' definitions and transforms, not their count);
    /// built again now and then, as it loses quality.
    /// </summary>
    void BuildTop(FrameSlot slot, FrameSlot topSlot, AccelerationStructure top)
    {
        var bytes = MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(_instances));
        bool equal = false, close = false;
        if (ReuseTop && topSlot.BuiltTrace == TopFastTrace && topSlot.BuiltBytes is { } built && topSlot.BuiltLength == bytes.Length)
            (equal, close) = CompareInstances(bytes, built.AsSpan(0, bytes.Length), TopRefitChanges);
        bool blasMoving = (_people?.Shown ?? 0) > 0 || (Casters && _grass is { SwayedTriangles: > 0 });
        bool moving = blasMoving || MovingObjects > 0, same = equal && !blasMoving;
        bool refitTop = close && moving && topSlot.BuiltUpdatable && topSlot.Refits < TopRefits;
        NoteTop(topSlot, bytes, same, refitTop, close, moving);
        TopReused = same;
        if (same) return;

        var cmd = _seg ?? OpenForTop();
        EndStepSpan();

        // The new bottom levels must be complete before the top level reads them.
        var barrier = GiDiagnostics.Begin(_ctx, cmd);
        cmd.Barrier(AccelerationStructure.BuildToTrace);
        GiDiagnostics.End(_ctx, barrier, GiDiag.GpuTopBarrier, cmd);
        if (_split)
        {
            cmd.EndLabel();
            _ctx.EndNative(cmd);
            StageClock.Sub("gi scene blas");
            cmd = _seg = (CommandList)_ctx.BeginNative("gi scene");
            cmd.BeginLabel("gi scene");
            _markedStep = null;
        }

        MarkNow(cmd, "gi scene, top");
        Upload(ref slot.Instances, bytes, "gi instances", _instanceBlock, ref slot.InstanceBlock);
        var info = new BufferDeviceAddressInfo { SType = StructureType.BufferDeviceAddressInfo, Buffer = slot.Instances.Buffer };
        ulong address = _device.Vk.GetBufferDeviceAddress(_device.Device, in info);
        var build = GiDiagnostics.Begin(_ctx, cmd);
        top.RebuildTop(cmd, address, (uint)_instances.Count, TopFastTrace, updatable: moving, refit: refitTop);
        GiDiagnostics.End(_ctx, build, GiDiag.GpuTopBuild, cmd);
        topSlot.Refits = refitTop ? topSlot.Refits + 1 : 0;
        topSlot.BuiltUpdatable = moving;
        if (!equal) RememberTop(topSlot, bytes);
    }

    /// <summary>
    /// The GI diagnostics of the top level, before it is built: its instances and refits, those that differ from its last build, what it does
    /// (<paramref name="same"/>: reused, <paramref name="refit"/>: refitted, else built) and why it is built.
    /// </summary>
    void NoteTop(FrameSlot topSlot, ReadOnlySpan<byte> bytes, bool same, bool refit, bool close, bool moving)
    {
        if (!GiDiagnostics.Recording) return;

        GiDiagnostics.Set(GiDiag.TopInstances, _instances.Count);
        GiDiagnostics.Set(GiDiag.TopRefits, topSlot.Refits);
        if (topSlot.BuiltBytes is { } built && topSlot.BuiltLength == bytes.Length)
            GiDiagnostics.Set(GiDiag.TopChanged, CountChanged(bytes, built.AsSpan(0, bytes.Length)));

        GiDiagnostics.Note(GiDiagText.TopMode, same ? "reuse" : refit ? "refit" : "rebuild");
        if (!same && !refit) GiDiagnostics.Note(GiDiagText.TopReason, TopReason(topSlot, bytes.Length, close, moving));
    }

    /// <summary>
    /// How many instances of <paramref name="now"/> differ from <paramref name="was"/> (the same length).
    /// </summary>
    static int CountChanged(ReadOnlySpan<byte> now, ReadOnlySpan<byte> was)
    {
        int changed = 0;
        for (int at = 0; at < now.Length; at += InstanceRecord.Size)
            if (!now.Slice(at, InstanceRecord.Size).SequenceEqual(was.Slice(at, InstanceRecord.Size))) changed++;

        return changed;
    }

    /// <summary>
    /// Why the top level is built rather than reused or refitted, as <see cref="BuildTop"/> decides it.
    /// </summary>
    string TopReason(FrameSlot topSlot, int length, bool close, bool moving) =>
        !ReuseTop ? "no-reuse"
        : topSlot.BuiltBytes is null ? "first"
        : topSlot.BuiltTrace != TopFastTrace ? "trace-flag"
        : topSlot.BuiltLength != length ? "count"
        : !close ? "changes"
        : !moving ? "static-change"
        : !topSlot.BuiltUpdatable ? "not-updatable"
        : "refit-cap";

    /// <summary>
    /// Compares <paramref name="now"/> and <paramref name="was"/> in a single SIMD pass: <c>Equal</c> when byte-identical, <c>Close</c> when at
    /// most <paramref name="limit"/> instances differ.
    /// </summary>
    static (bool Equal, bool Close) CompareInstances(ReadOnlySpan<byte> now, ReadOnlySpan<byte> was, int limit)
    {
        int at = now.CommonPrefixLength(was);
        if (at >= now.Length) return (true, true);

        for (int differ = 1; differ <= limit; differ++)
        {
            // Past the differing instance.
            at = (at / InstanceRecord.Size + 1) * InstanceRecord.Size;
            if (at >= now.Length) return (false, true);

            at += now[at..].CommonPrefixLength(was[at..]);
            if (at >= now.Length) return (false, true);
        }

        return (false, false);
    }

    /// <summary>
    /// Keeps the instances <paramref name="topSlot"/>'s top level was just built over (with <see cref="ReuseTop"/>), and what it was built for.
    /// </summary>
    void RememberTop(FrameSlot topSlot, ReadOnlySpan<byte> bytes)
    {
        if (ReuseTop)
        {
            if (topSlot.BuiltBytes is null || topSlot.BuiltBytes.Length < bytes.Length)
            {
                topSlot.BuiltBytes = new byte[Math.Max(bytes.Length * 5 / 4, 4096)];
                topSlot.BuiltBlock = default;
            }

            _instanceBlock.Copy(bytes, topSlot.BuiltBytes, ref topSlot.BuiltBlock);
            topSlot.BuiltLength = bytes.Length;
        }
        else topSlot.BuiltBytes = null;

        topSlot.BuiltTrace = TopFastTrace;
    }

    /// <summary>
    /// Closes this frame's list, if one was opened, with the barrier to the tracing shaders (the characters' last stamp before it).
    /// </summary>
    void CloseScene()
    {
        if (_seg is not { } open) return;

        EndStepSpan();
        if (_people is { Shown: > 0 }) _people.Stamp(open, 2);
        var barrier = GiDiagnostics.Begin(_ctx, open);
        open.Barrier(AccelerationStructure.BuildToTrace);
        GiDiagnostics.End(_ctx, barrier, GiDiag.GpuSceneClose, open);
        open.EndLabel();
        _ctx.EndNative(open);
        _seg = null;
        _nextStep = null;
        _markedStep = null;
    }

    /// <summary>
    /// Diagnostic (<c>MEITOU_DIAG_FAULT=1</c>): names the current update step so the next <see cref="Open"/> marks it on the segment without
    /// opening a segment when the step records no GPU work.
    /// </summary>
    void BeginStep(string label) => _nextStep = label;

    /// <summary>
    /// Diagnostic (<c>MEITOU_DIAG_FAULT=1</c>): marks <paramref name="label"/> on <paramref name="cmd"/> immediately.
    /// </summary>
    void MarkNow(CommandList cmd, string label)
    {
        if (_markedStep == label) return;

        _ctx.MarkStep(cmd, label);
        _nextStep = label;
        _markedStep = label;
    }

    /// <summary>
    /// Opens the scene's native list for the top-level build when no earlier step opened it.
    /// </summary>
    CommandList OpenForTop()
    {
        _nextStep = "gi scene, top";
        return Open();
    }

    /// <summary>
    /// This frame's native list of the scene, opened on first use (a frame that builds nothing records none) with the barrier for the frame's
    /// uploads.
    /// </summary>
    CommandList Open()
    {
        if (_seg is null)
        {
            var c = (CommandList)_ctx.BeginNative("gi scene");
            c.BeginLabel("gi scene");
            var barrier = GiDiagnostics.Begin(_ctx, c);
            c.Barrier(BarrierBatch.Full);
            GiDiagnostics.End(_ctx, barrier, GiDiag.GpuSceneBarrier, c);
            if (_split)
            {
                c.EndLabel();
                _ctx.EndNative(c);
                StageClock.Sub("gi scene barrier");
                c = (CommandList)_ctx.BeginNative("gi scene");
                c.BeginLabel("gi scene");
            }
            _seg = c;
            _markedStep = null;
        }

        if (_nextStep is { } step && step != _markedStep)
        {
            _ctx.MarkStep(_seg, step);
            _markedStep = step;
            BeginStepSpan(step);
        }

        return _seg;
    }

    /// <summary>
    /// Ends the last step's span and starts <paramref name="step"/>'s, when it has a column.
    /// </summary>
    void BeginStepSpan(string step)
    {
        EndStepSpan();
        if (StepColumn(step) is not { } column) return;

        _stepColumn = column;
        _stepSpan = GiDiagnostics.Begin(_ctx, _seg);
    }

    /// <summary>
    /// Ends the running step's span, if any.
    /// </summary>
    void EndStepSpan()
    {
        if (_stepSpan.IsValid && _seg is { } cmd) GiDiagnostics.End(_ctx, _stepSpan, _stepColumn, cmd);
        _stepSpan = default;
    }

    /// <summary>
    /// The GI diagnostics' GPU column of an update step (<see cref="BeginStep"/>'s label); null for the top level, timed apart.
    /// </summary>
    static GiDiag? StepColumn(string step) => step switch
    {
        "gi scene, compact" => GiDiag.GpuStepCompact,
        "gi scene, terrain" => GiDiag.GpuStepTerrain,
        "gi scene, objects" => GiDiag.GpuStepObjects,
        "gi scene, foliage" => GiDiag.GpuStepFoliage,
        "gi scene, far objects" => GiDiag.GpuStepFarObjects,
        "gi scene, blas queries" => GiDiag.GpuStepBlasQueries,
        "gi scene, grass" => GiDiag.GpuStepGrass,
        "gi scene, characters" => GiDiag.GpuStepCharacters,
        _ => null,
    };

    /// <summary>
    /// Effective per-frame object/foliage BLAS build cap after the opening frames, preventing large town-entry mesh spikes.
    /// </summary>
    int MeshBuildBudget => _frame <= 2 ? MaxBuildsPerFrame : Math.Min(MaxBuildsPerFrame, 4);

    /// <summary>
    /// The mesh's structure at <paramref name="requestedLevel"/>, built now when there is budget left this frame (falling back to an already-built
    /// base entry if over budget so crossing an LOD boundary never drops the caster for a frame; null when not yet built or nothing to trace).
    /// </summary>
    MeshEntry? EntryFor(GpuObjectMesh gpu, int requestedLevel)
    {
        var source = ObjectSource(gpu, requestedLevel, out int sourceLevel);
        object key = source.RayKey(sourceLevel);

        // The streamer cannot replace a buffer within a gather. Check a mesh once, even when it supplies thousands of instances.
        _meshes.TryGetValue(key, out var entry);
        if (entry is not null && entry.LastUsed == _frame) return entry;
        if (entry is null && BuiltThisFrame >= MeshBuildBudget)
            return _meshes.TryGetValue(gpu, out var fallback) && BuiltFrom(fallback.Sources, gpu) ? fallback : null;

        if (entry is not null)
        {
            if (BuiltFrom(entry.Sources, source)) return entry;

            Drop(key, entry);
            if (BuiltThisFrame >= MeshBuildBudget)
                return _meshes.TryGetValue(gpu, out var dropFallback) && BuiltFrom(dropFallback.Sources, gpu) ? dropFallback : null;
        }

        return BuildObject(gpu, key, source, sourceLevel);
    }

    /// <summary>
    /// The mesh's source and part level for <paramref name="requestedLevel"/> (clamped to <see cref="GpuObjectMesh.MinLevel"/>), using the manual
    /// mesh when one stands in at that level. Both tracing backends use the same source.
    /// </summary>
    internal static GpuObjectMesh ObjectSource(GpuObjectMesh gpu, int requestedLevel, out int sourceLevel)
    {
        int maxLevel = Math.Max(gpu.LevelCount - 1, 0);
        int level = Math.Clamp(Math.Max(requestedLevel, gpu.MinLevel), 0, maxLevel);
        var source = gpu.Manual.Length > level && gpu.Manual[level] is { } manual ? manual : gpu;
        sourceLevel = ReferenceEquals(source, gpu) ? level : 0;

        return source;
    }

    /// <summary>
    /// Builds the object's bottom level from its resident triangles if the frame has the budget for them.
    /// </summary>
    MeshEntry? BuildObject(GpuObjectMesh gpu, object key, GpuObjectMesh source, int sourceLevel)
    {
        var sources = source.Parts.Select(p => (object)p.Vertices).Prepend(source).ToArray();
        var geometries = new List<TriangleGeometry>();
        var recs = new List<GeometryRecord>();
        var partOf = new List<int>();
        int triangles = 0;
        for (int p = 0; p < source.Parts.Count; p++)
        {
            var part = source.Parts[p];
            if (part.Count.Length <= sourceLevel) continue;
            int count = part.Count[sourceLevel];
            if (count < 3) continue;
            int partTris = count / 3;
            triangles += partTris;
            ulong vertices = _ctx.Device.Address(part.Vertices.Handle),
                indices = _ctx.Device.Address(part.Indices.Handle) + (ulong)part.Offset[sourceLevel] * 4;
            geometries.Add(new TriangleGeometry(vertices, (uint)part.Stride, (uint)(part.Vertices.Size / (ulong)part.Stride), indices,
                (uint)partTris));
            recs.Add(new GeometryRecord { Vertices = vertices, Indices = indices, Stride = (uint)part.Stride, Kind = GeometryRecord.Object });
            partOf.Add(p);
        }
        int cost = triangles * 2 + geometries.Count * 2_500;
        if (_frame > 2 && _blasBuiltAny && cost > _blasCostRemaining)
            return _meshes.TryGetValue(gpu, out var costFallback) && BuiltFrom(costFallback.Sources, gpu) ? costFallback : null;
        var built = Build(key, sources, geometries, recs, partOf, "gi object", isFoliage: false);
        if (built is not null)
        {
            _blasBuiltAny = true;
            _blasCostRemaining = Math.Max(0, _blasCostRemaining - cost);
        }
        return built;
    }

    /// <summary>
    /// A foliage mesh's structure (FoliageRayMesh: its key is the resident GpuMesh, which a reload replaces, so it never changes under it).
    /// </summary>
    MeshEntry? FoliageEntryFor(FoliageRayMesh mesh)
    {
        if (_meshes.TryGetValue(mesh.Key, out var entry)) return entry;
        if (BuiltThisFrame >= MeshBuildBudget) return null;
        var geometries = new List<TriangleGeometry>();
        var recs = new List<GeometryRecord>();
        var partOf = new List<int>();
        int triangles = 0;
        for (int p = 0; p < mesh.Parts.Length; p++)
        {
            var part = mesh.Parts[p];
            if (part.IndexCount < 3) continue;
            int partTris = part.IndexCount / 3;
            triangles += partTris;
            ulong vertices = _ctx.Device.Address(part.Vertices.Handle);
            ulong indices = _ctx.Device.Address(part.Indices.Handle) + (ulong)part.FirstIndex * 4;

            // Cut-out parts (leaves) are not opaque: the trace tests their alpha at each candidate hit.
            geometries.Add(new TriangleGeometry(vertices, GpuVertex.ObjectSize, (uint)(part.Vertices.Size / GpuVertex.ObjectSize), indices,
                (uint)partTris, part.AlphaThreshold <= 0));
            recs.Add(new GeometryRecord
            {
                Vertices = vertices,
                Indices = indices,
                Stride = GpuVertex.ObjectSize,
                AlphaThreshold = part.AlphaThreshold,
                Kind = mesh.Rock ? GeometryRecord.Terrain : GeometryRecord.Foliage,
            });
            partOf.Add(p);
        }
        int cost = triangles * 2 + geometries.Count * 2_500;
        if (_frame > 2 && _blasBuiltAny && cost > _blasCostRemaining) return null;
        var built = Build(mesh.Key, [mesh.Key], geometries, recs, partOf, "gi foliage", isFoliage: true);
        if (built is not null)
        {
            _blasBuiltAny = true;
            _blasCostRemaining = Math.Max(0, _blasCostRemaining - cost);
        }
        return built;
    }

    #endregion

    #region Casters and movers

    /// <summary>
    /// What stands still is counted per cell of the world of this many units, for the lamps' cached tiles (<see cref="LampTiles"/>); the terrain's
    /// grids follow the eye and are not counted.
    /// </summary>
    const float CasterCell = 128;

    /// <summary>
    /// The frames an object must stand still before it counts as a cached caster.
    /// </summary>
    const int CasterSettleFrames = 60;

    /// <summary>
    /// The caster cells across the world's wrapped table (a power of two).
    /// </summary>
    const int CasterCells = 256;

    /// <summary>
    /// Per wrapped cell, the mixed hashes of the casters over it.
    /// </summary>
    readonly ulong[] _casterCells = new ulong[CasterCells * CasterCells];

    /// <summary>
    /// This frame's still objects and the foliage block's instances: hash, centre and radius.
    /// </summary>
    readonly List<(ulong Hash, Vector3 Centre, float Radius)> _objectCasters = [], _foliageCasterList = [];

    /// <summary>
    /// The sum of every caster's hash the cells were last worked out for.
    /// </summary>
    ulong _casterTotal;

    /// <summary>
    /// The meshes of this frame's moving objects (debug, at most 64).
    /// </summary>
    readonly List<string> _movingNames = [];

    /// <summary>
    /// This frame's moving objects, as the spheres they fit in.
    /// </summary>
    readonly List<(Vector3 Centre, float Radius)> _movingSpheres = [];

    /// <summary>
    /// Goes up when something that casts a cached shadow came, went or settled (a building, a tree, a zone streamed in).
    /// </summary>
    public long CasterVersion { get; private set; }

    /// <summary>
    /// How many objects of this frame's scene have moved in the last second.
    /// </summary>
    public int MovingObjects { get; private set; }

    /// <summary>
    /// The objects of this frame's scene that have moved in the last second, as the spheres they fit in.
    /// </summary>
    internal ReadOnlySpan<(Vector3 Centre, float Radius)> MovingObjectSpheres => CollectionsMarshal.AsSpan(_movingSpheres);

    /// <summary>
    /// The most frequent meshes among this frame's moving objects, with their counts (debug).
    /// </summary>
    public string MovingDescribe => string.Join(", ", _movingNames
        .GroupBy(n => n)
        .OrderByDescending(g => g.Count())
        .Take(6)
        .Select(g => $"{g.Key} x{g.Count()}"));

    /// <summary>
    /// How many characters the traced scene holds this frame.
    /// </summary>
    public int CharactersShown => _people?.Shown ?? 0;

    /// <summary>
    /// What moves in this frame's scene, characters and objects, as the spheres it fits in.
    /// </summary>
    public void CollectMovers(List<(Vector3 Centre, float Radius)> into)
    {
        _people?.CollectSpheres(into);
        into.AddRange(_movingSpheres);
    }

    /// <summary>
    /// A value that changes when what stands within <paramref name="radius"/> of <paramref name="at"/> does.
    /// </summary>
    public ulong CastersAround(Vector3 at, float radius)
    {
        ulong sum = 0;
        int x0 = (int)MathF.Floor((at.X - radius) / CasterCell), x1 = (int)MathF.Floor((at.X + radius) / CasterCell);
        int z0 = (int)MathF.Floor((at.Z - radius) / CasterCell), z1 = (int)MathF.Floor((at.Z + radius) / CasterCell);
        for (int z = z0; z <= z1; z++)
            for (int x = x0; x <= x1; x++)
                sum ^= _casterCells[CasterIndex(x, z)];
        return sum;
    }

    /// <summary>
    /// Works the cells out again when this frame's casters are not those of the last time, and counts <see cref="CasterVersion"/> up.
    /// </summary>
    void UpdateCasters()
    {
        ulong total = 0;
        foreach (var (hash, _, _) in _objectCasters) total += hash;
        foreach (var (hash, _, _) in _foliageCasterList) total += hash;
        if (total == _casterTotal) return;

        _casterTotal = total;
        Array.Clear(_casterCells);
        NoteCasters(_objectCasters);
        NoteCasters(_foliageCasterList);
        CasterVersion++;
    }

    /// <summary>
    /// Mixes each caster's hash into the cells its bounds cover.
    /// </summary>
    void NoteCasters(List<(ulong Hash, Vector3 Centre, float Radius)> list)
    {
        foreach (var (hash, centre, radius) in list)
        {
            int x0 = (int)MathF.Floor((centre.X - radius) / CasterCell), x1 = (int)MathF.Floor((centre.X + radius) / CasterCell);
            int z0 = (int)MathF.Floor((centre.Z - radius) / CasterCell), z1 = (int)MathF.Floor((centre.Z + radius) / CasterCell);
            for (int z = z0; z <= z1; z++)
                for (int x = x0; x <= x1; x++)
                    _casterCells[CasterIndex(x, z)] ^= hash * CellMix(x, z);
        }
    }

    /// <summary>
    /// A caster's hash: its structure and placement (fast 64-bit bit mix).
    /// </summary>
    static ulong CasterHash(ulong blas, in Matrix4x4 m)
    {
        ulong h = blas ^ 0x9E3779B97F4A7C15UL;
        h = (h ^ ((ulong)BitConverter.SingleToUInt32Bits(m.M11) | ((ulong)BitConverter.SingleToUInt32Bits(m.M13) << 32))) * 0xBF58476D1CE4E5B9UL;
        h = (h ^ ((ulong)BitConverter.SingleToUInt32Bits(m.M31) | ((ulong)BitConverter.SingleToUInt32Bits(m.M33) << 32))) * 0x94D049BB133111EBUL;
        h = (h ^ ((ulong)BitConverter.SingleToUInt32Bits(m.M41) | ((ulong)BitConverter.SingleToUInt32Bits(m.M43) << 32))) * 0xBF58476D1CE4E5B9UL;
        h = (h ^ ((ulong)BitConverter.SingleToUInt32Bits(m.M22) | ((ulong)BitConverter.SingleToUInt32Bits(m.M42) << 32))) * 0x94D049BB133111EBUL;
        return h ^ (h >> 31);
    }

    /// <summary>
    /// An odd multiplier per world cell, so that a caster's hash differs from cell to cell.
    /// </summary>
    static ulong CellMix(int x, int z) => (ulong)(uint)(x * 73856093 ^ z * 19349663) * 0x9E3779B97F4A7C15UL | 1;

    /// <summary>
    /// The wrapped table's index of world cell (<paramref name="x"/>, <paramref name="z"/>).
    /// </summary>
    static int CasterIndex(int x, int z) => (z & (CasterCells - 1)) * CasterCells + (x & (CasterCells - 1));

    #endregion

    #region Foliage block

    /// <summary>
    /// Which prepared foliage bytes can stay in the scene buffers this frame.
    /// </summary>
    FoliageBytes _instanceBlock, _recordBlock;

    /// <summary>
    /// Advanced whenever the prepared instance or record data changes.
    /// </summary>
    long _blockStamp;

    /// <summary>
    /// The foliage block's instances: rebuilt now and then (the foliage does not move), not every frame (FoliageRenderer.RayInstances walks every
    /// zone).
    /// </summary>
    readonly List<InstanceRecord> _foliageBlock = [];

    /// <summary>
    /// The foliage block's geometry records.
    /// </summary>
    readonly List<GeometryRecord> _foliageRecords = [];

    /// <summary>
    /// Per foliage record, the mesh and the part it is.
    /// </summary>
    readonly List<(FoliageRayMesh Mesh, int Part)> _foliageSources = [];

    /// <summary>
    /// Per foliage block instance, its bounding sphere (world centre, radius).
    /// </summary>
    readonly List<Vector4> _foliageSpheres = [];

    /// <summary>
    /// Per foliage block instance, its sun map key (<see cref="StillKey"/>), for what they were worked out over: the block's version, the origin,
    /// the block's records and the instances taken.
    /// </summary>
    readonly List<ulong> _foliageKeys = [];

    /// <summary>
    /// What <see cref="_foliageKeys"/> were worked out over.
    /// </summary>
    (long Version, Vector3 Origin, ulong Records, int Count) _foliageKeysFor;

    /// <summary>
    /// Counts the foliage block's rebuilds.
    /// </summary>
    long _foliageVersion;

    /// <summary>
    /// The origin the block's transforms are relative to, and the eye it was gathered at.
    /// </summary>
    Vector3 _foliageOrigin, _foliageEye;

    /// <summary>
    /// The update the block was rebuilt in.
    /// </summary>
    long _foliageFrame = long.MinValue / 2;

    /// <summary>
    /// The local residency stamp (<see cref="FoliageRenderer.RayStamp"/>) the foliage block was gathered at.
    /// </summary>
    ulong _foliageAppearStamp;

    /// <summary>
    /// Whether every foliage mesh of the block had its structure (false: rebuilt again soon).
    /// </summary>
    bool _foliageComplete;

    /// <summary>
    /// Per foliage block instance, the bottom-level entry whose current compacted address <see cref="AddFoliageBlock"/> writes into the TLAS.
    /// </summary>
    readonly List<MeshEntry> _foliageBlockEntries = [];

    /// <summary>
    /// The unique foliage meshes referenced by <see cref="_foliageBlock"/>, checked each frame for buffer disposal without global invalidations.
    /// </summary>
    readonly HashSet<FoliageRayMesh> _foliageMeshes = [];

    /// <summary>
    /// The unique foliage mesh structures currently referenced by <see cref="_foliageBlock"/>, kept alive across frames so <see cref="Evict"/>
    /// never drops them without requiring a periodic full foliage rebuild.
    /// </summary>
    readonly HashSet<MeshEntry> _foliageEntries = [];

    /// <summary>
    /// Per-rebuild cache mapping unique <see cref="FoliageRayMesh"/> instances to their resolved <see cref="MeshEntry"/> (avoids 30k+ dictionary
    /// lookups and HashSet insertions per rebuild).
    /// </summary>
    readonly Dictionary<FoliageRayMesh, MeshEntry?> _foliageRebuildEntries = [];

    /// <summary>
    /// Per-unique-mesh precomputed record hash for <see cref="NoteFoliage"/>.
    /// </summary>
    readonly Dictionary<MeshEntry, ulong> _foliageRecordHashes = [];

    /// <summary>
    /// Ready-to-copy foliage instances already shifted to <see cref="_foliageReadyOrigin"/> and offset by <see cref="_foliageReadyFirstRecord"/>,
    /// eliminating the per-frame 30k-instance transform/offset patch loop when origin and record offset hold.
    /// </summary>
    InstanceRecord[] _foliageReadyInstances = [];

    /// <summary>
    /// Key describing what <see cref="_foliageReadyInstances"/> holds.
    /// </summary>
    int _foliageReadyCount, _foliageReadyFirstRecord;

    /// <summary>
    /// See <see cref="_foliageReadyCount"/>.
    /// </summary>
    long _foliageReadyVersion, _foliageReadyCompact;

    /// <summary>
    /// See <see cref="_foliageReadyCount"/>.
    /// </summary>
    Vector3 _foliageReadyOrigin;

    /// <summary>
    /// Squared distance from <see cref="_foliageEye"/> within which foliage instances can reach any cached lamp tile (<see cref="LampTiles"/>).
    /// </summary>
    const float FoliageCasterRangeSq = 6200f * 6200f;

    /// <summary>
    /// Last texture-index hash applied to <see cref="_foliageRecords"/>, and whether <see cref="_foliageRecords"/> already hold current bindless
    /// texture indices.
    /// </summary>
    ulong _foliageTexHash;

    /// <summary>
    /// See <see cref="_foliageTexHash"/>.
    /// </summary>
    bool _foliageRecordsSynced;

    /// <summary>
    /// Incremented whenever a foliage BLAS compacts so <see cref="AddFoliageBlock"/> patches <see cref="_foliageBlock"/> addresses only then.
    /// </summary>
    long _foliageCompactionVersion, _foliageBlockCompactSeen;

    /// <summary>
    /// The caster range <see cref="_foliageBlock"/> was gathered with (clamped to the foliage renderer's actual draw reach).
    /// </summary>
    float _foliageRange;

    /// <summary>
    /// Whether the foliage block was gathered with <see cref="Casters"/> (the small foliage in it).
    /// </summary>
    bool _foliageCasters;

    /// <summary>
    /// Anchors the foliage gather centre to <paramref name="focus"/> clamped within <see cref="Data.World.KenshiCamera.MaxDistance"/> of
    /// <paramref name="eye"/>, so camera orbits around a fixed pivot do not trigger foliage rebuilds.
    /// </summary>
    static Vector3 FoliageAnchor(Vector3 eye, Vector3? focus, out float gap)
    {
        if (focus is not { } target)
        {
            gap = 0f;
            return eye;
        }

        float dist = Vector3.Distance(eye, target);
        if (dist > Data.World.KenshiCamera.MaxDistance)
        {
            gap = Data.World.KenshiCamera.MaxDistance;
            return eye + (target - eye) * (Data.World.KenshiCamera.MaxDistance / dist);
        }

        gap = dist;
        return target;
    }

    /// <summary>
    /// How far the anchor may move from where the foliage block was gathered for <paramref name="gatherRange"/> before it is gathered again.
    /// </summary>
    static float FoliageMoveLimitFor(float gatherRange) => MathF.Min(2048f, MathF.Max(512f, gatherRange * 0.12f));

    /// <summary>
    /// How far the eye can be from where the block was gathered for <paramref name="gatherRange"/>: the move limit, the anchor-to-eye gap, and
    /// with <see cref="LazyScene"/> the diagonal of the cell it may cross without a commit. Small foliage is gathered as it would be seen from
    /// anywhere that close (<see cref="FoliageRayScene.Instances"/>), else a rock that came within its size on screen after the gathering cast
    /// nothing until the next one.
    /// </summary>
    float SmallFoliageSlackFor(float gatherRange, float anchorGap)
    {
        float limit = FoliageMoveLimitFor(gatherRange) + anchorGap;
        return ReuseTop && LazyScene ? limit + EpochSize * 1.7321f : limit;
    }

    /// <summary>
    /// The distance out to which the foliage block gathers plants for <paramref name="casters"/> and <paramref name="range"/>, clamped to
    /// <paramref name="foliage"/>'s actual maximum draw reach so weather/fog view-distance fluctuations never cause spurious rebuilds.
    /// </summary>
    float FoliageGatherRange(bool casters, float range, FoliageRenderer foliage) =>
        MathF.Min(casters ? MathF.Max(FoliageRange, range) : FoliageRange, MathF.Max(foliage.FarReach, FoliageRange));

    /// <summary>
    /// Whether any GPU buffer backing a mesh in the current foliage block has been disposed.
    /// </summary>
    bool HasDisposedFoliage()
    {
        foreach (var mesh in _foliageMeshes)
            if (!mesh.IsAlive) return true;
        return false;
    }

    /// <summary>
    /// Whether a structure the cached foliage block still names is no longer in <see cref="_meshes"/>.
    /// </summary>
    bool HasMissingFoliageStructures()
    {
        foreach (var mesh in _foliageMeshes)
            if (!_meshes.ContainsKey(mesh.Key)) return true;
        return false;
    }

    /// <summary>
    /// Why the foliage block is due again, null when it is not: on the first update or when <see cref="Casters"/> changed, when the clamped gather
    /// range or the caster angle changed significantly, on a commit (else when the eye moved past the hysteresis threshold), when a mesh in the block
    /// was unloaded or its structure is gone, when new plants or levels came in within the block's range, or soon after a block that lacked meshes.
    /// </summary>
    string? FoliageStaleReason(Vector3 anchor, FoliageRenderer foliage, bool lazy, bool commit)
    {
        if (_foliageFrame < 0) return "first";
        if (_foliageCasters != Casters) return "casters";

        float gatherRange = FoliageGatherRange(Casters, Range, foliage);
        if (MathF.Abs(gatherRange - _foliageRange) > MathF.Max(1000f, 0.10f * _foliageRange)) return "range";
        if (Casters && MathF.Abs(CasterAngle - _foliageAngle) > 0.15f * _foliageAngle) return "angle";
        float moveLimit = FoliageMoveLimitFor(_foliageRange);
        if ((!lazy || commit) && Vector3.DistanceSquared(anchor, _foliageEye) > moveLimit * moveLimit)
            return "moved";
        if (HasDisposedFoliage()) return "disposed";
        if (HasMissingFoliageStructures()) return "missing";
        if (_frame - _foliageFrame >= AppearRebuildFrames && foliage.RayStamp(_foliageEye, _foliageRange) != _foliageAppearStamp) return "appeared";
        return !_foliageComplete && _frame - _foliageFrame >= 2 ? "incomplete" : null;
    }

    /// <summary>
    /// Snapshots ready foliage groups on the render thread and starts scanning/selecting candidates on a background worker.
    /// </summary>
    void StartFoliageGather(Vector3 anchor, float anchorGap, FoliageRenderer foliage, string reason)
    {
        long gather = GiDiagnostics.Now();
        GiDiagnostics.Note(GiDiagText.FoliageStale, reason);
        float gatherRange = FoliageGatherRange(Casters, Range, foliage);
        bool casters = Casters;
        float angle = CasterAngle;
        int room = Math.Max(0, MaxInstances - ObjectReserve - (casters ? SmallFoliageInstances : 0) - DynamicReserve);
        bool sortTop = !_foliageComplete;
        int extra = sortTop ? 2048 : 0;
        ulong stamp = foliage.RayStamp(anchor, gatherRange);
        float smallSlack = SmallFoliageSlackFor(gatherRange, anchorGap);

        // The small threshold also culls whole groups. Keep probe-sized foliage even without shadow casters.
        float minRadius = casters ? TracedFoliageMinSize : FoliageMinSize;
        var lod = foliage.PrepareRayGather(anchor, gatherRange, FoliageMinSize, minRadius,
            casters ? angle : 0f, _foliageGatherGroups, smallSlack);
        _rayFoliage.Clear();
        _raySmallFoliage.Clear();
        var bigInto = _rayFoliage;
        var smallInto = _raySmallFoliage;
        var groups = _foliageGatherGroups;
        var scratch = _foliageGatherScratch;

        _foliageJob = Task.Run(() =>
        {
            FoliageRayScene.RunGatherPair(groups, scratch, anchor, FoliageMinSize, minRadius,
                casters ? angle : 0f, smallSlack, lod, bigInto, room + extra, smallInto,
                casters ? room + SmallFoliageInstances + extra : 0, sortTop);
            return new FoliageGather(reason, anchor, gatherRange, casters, angle, stamp, room, bigInto, smallInto);
        });
        GiDiagnostics.Lap(ref gather, GiDiag.CpuFoliageGather);
    }

    /// <summary>
    /// Installs a completed <see cref="FoliageGather"/> into <see cref="_foliageBlock"/> on the render thread.
    /// </summary>
    void InstallFoliage(FoliageRenderer foliage, FoliageGather done)
    {
        long gather = GiDiagnostics.Now();
        _foliageVersion++;
        _foliageRecordsSynced = false;
        _foliageBlockCompactSeen = _foliageCompactionVersion;
        _foliageBlock.Clear();
        _foliageBlockEntries.Clear();
        _foliageRecords.Clear();
        _foliageSources.Clear();
        _foliageSpheres.Clear();
        _foliageCasterList.Clear();
        _foliageAppeared.Clear();
        _foliageEntries.Clear();
        _foliageMeshes.Clear();
        _foliageRebuildEntries.Clear();

        (_foliageOrigin, _foliageEye, _foliageFrame, _foliageComplete, _foliageCasters, _foliageRange, _foliageAngle, _foliageNewest, _foliageAppearStamp) =
            (Origin, done.Anchor, _frame, true, done.Casters, done.GatherRange, done.CasterAngle, 0, done.AppearStamp);

        var bigSpan = CollectionsMarshal.AsSpan(done.Big);
        for (int i = 0; i < bigSpan.Length; i++)
        {
            if (_foliageBlock.Count >= done.Room || _foliageRecords.Count >= MaxRecords - RecordsKept) break;
            ref readonly var item = ref bigSpan[i];
            if (!item.Mesh.IsAlive) continue;
            AddFoliage(foliage, item.Mesh, in item.Transform, item.Sphere, TracedSunShaders.Foliage, item.Appeared);
        }

        if (done.Casters)
        {
            var smallSpan = CollectionsMarshal.AsSpan(done.Small);
            int smallRoom = done.Room + SmallFoliageInstances;
            for (int i = 0; i < smallSpan.Length; i++)
            {
                if (_foliageBlock.Count >= smallRoom || _foliageRecords.Count >= MaxRecords - RecordsKept) break;
                ref readonly var item = ref smallSpan[i];
                if (!item.Mesh.IsAlive) continue;
                AddFoliage(foliage, item.Mesh, in item.Transform, item.Sphere, TracedSunShaders.SmallFoliage, item.Appeared);
            }
        }

        FoliageInstances = _foliageBlock.Count;
        _foliageTexHash = HashFoliageTextures();
        _foliageRecordsSynced = true;
        GiDiagnostics.Add(GiDiag.FoliageCandidates, done.Big.Count);
        GiDiagnostics.Add(GiDiag.FoliageSmallCandidates, done.Small.Count);
        GiDiagnostics.Lap(ref gather, GiDiag.CpuFoliageGather);
    }

    /// <summary>
    /// Hashes the already-refreshed bindless texture indices of <see cref="_foliageMeshes"/>.
    /// </summary>
    ulong HashFoliageTextures()
    {
        ulong hash = TracedSunCache.Seed;
        foreach (var mesh in _foliageMeshes)
        {
            var tex = mesh.Textures;
            for (int p = 0; p < tex.Length; p++)
                hash = (hash ^ ((ulong)tex[p].Diffuse | ((ulong)tex[p].Alpha << 32))) * 1099511628211UL;
        }
        return hash;
    }

    /// <summary>
    /// The foliage the probes leave out, for the sun alone: a bush casts a shadow as a tree does.
    /// </summary>

    /// <summary>
    /// A foliage instance into the block, unless its structure is not built yet (the block is then incomplete).
    /// </summary>
    void AddFoliage(FoliageRenderer foliage, FoliageRayMesh mesh, in Matrix4x4 transform, Vector4 sphere, byte mask, long appeared)
    {
        if (!_foliageRebuildEntries.TryGetValue(mesh, out var entry))
        {
            entry = FoliageEntryFor(mesh);
            _foliageRebuildEntries[mesh] = entry;
            if (entry is not null)
            {
                entry.LastUsed = _frame;
                foliage.RefreshRayTextures(mesh);
                var tex = mesh.Textures;
                for (int k = 0; k < entry.Records.Length; k++)
                    (entry.Records[k].Texture, entry.Records[k].AlphaTexture) = tex[entry.Parts[k]];
                _foliageEntries.Add(entry);
                _foliageMeshes.Add(mesh);
            }
        }
        if (entry is null)
        {
            _foliageComplete = false;
            return;
        }

        _foliageBlockEntries.Add(entry);
        var world = transform;
        world.M14 = 0;
        if (Vector3.DistanceSquared(world.Translation, _foliageEye) <= FoliageCasterRangeSq)
            _foliageCasterList.Add((CasterHash(entry.CasterIdentity, in world), world.Translation, 32));
        world.Translation -= _foliageOrigin;
        _foliageBlock.Add(InstanceRecord.Of(world, (uint)_foliageRecords.Count, mask, entry.Blas.Address));
        _foliageSpheres.Add(sphere);
        _foliageAppeared.Add(appeared);
        if (appeared > _foliageNewest) _foliageNewest = appeared;
        var entryRecs = entry.Records;
        var entryParts = entry.Parts;
        for (int k = 0; k < entryRecs.Length; k++)
        {
            _foliageRecords.Add(entryRecs[k]);
            _foliageSources.Add((mesh, entryParts[k]));
        }
    }

    /// <summary>
    /// Builds the bottom-level structure of <paramref name="geometries"/> into the scene's list and keeps it under <paramref name="key"/> with its
    /// records; null when there are none.
    /// </summary>
    MeshEntry? Build(object key, object[] sources, List<TriangleGeometry> geometries, List<GeometryRecord> recs, List<int> partOf, string name,
        bool isFoliage)
    {
        if (geometries.Count == 0) return null;
        var cmd = Open();
        var blas = AccelerationStructure.BuildBottom(_device, cmd, CollectionsMarshal.AsSpan(geometries), name, _scratch,
            compactable: _compaction.HasRoom);
        BuiltThisFrame++;
        GiDiagnostics.Add(isFoliage ? GiDiag.FoliageNewMeshes : GiDiag.ObjectNewMeshes, 1);
        MeshBytes += (long)blas.Bytes;
        var entry = new MeshEntry
        {
            Blas = blas,
            CasterIdentity = blas.Address,
            Records = [.. recs],
            Parts = [.. partOf],
            Sources = sources,
            LastUsed = _frame,
            IsFoliage = isFoliage,
        };

        _compaction.Enqueue(key, entry.Blas, name);
        _meshes[key] = entry;
        return entry;
    }

    #endregion

    #region Mesh compaction

    /// <summary>
    /// Replaces completed static builds before gathering this frame's instances.
    /// </summary>
    void CompactMeshes()
    {
        foreach (var (key, blas, name, size) in _compaction.Read())
        {
            if (!_meshes.TryGetValue(key, out var entry) || entry.Blas != blas) continue;

            long saved = StaticBlasQueries.Compact(ref entry.Blas, Open, size, name);
            MeshBytes -= saved;
            if (saved <= 0) continue;

            GiDiagnostics.Add(GiDiag.MeshCompacted, 1);
            GiDiagnostics.Add(GiDiag.MeshCompactedKb, saved / 1024.0);
            if (entry.IsFoliage) _foliageCompactionVersion++;
        }
    }

    #endregion

    #region Eviction and disposal

    /// <summary>
    /// Drops the meshes' structures not in the scene for <see cref="KeepFrames"/> updates. A structure the cached foliage block still names stays,
    /// even on frames <see cref="SkipWorld"/> does not add that block.
    /// </summary>
    void Evict()
    {
        _stale.Clear();
        foreach (var (key, entry) in _meshes)
            if (_frame - entry.LastUsed > KeepFrames && !_foliageEntries.Contains(entry)) _stale.Add(key);
        foreach (var key in _stale) Drop(key, _meshes[key]);
    }

    /// <summary>
    /// Whether the bottom level's sources are still <paramref name="source"/> and its current parts' vertex buffers.
    /// </summary>
    internal static bool BuiltFrom(object[] sources, GpuObjectMesh source)
    {
        if (sources.Length != source.Parts.Count + 1 || !ReferenceEquals(sources[0], source)) return false;

        for (int i = 0; i < source.Parts.Count; i++)
            if (!ReferenceEquals(sources[i + 1], source.Parts[i].Vertices)) return false;

        return true;
    }

    /// <summary>
    /// Frees <paramref name="entry"/>'s structure and forgets it.
    /// </summary>
    void Drop(object key, MeshEntry entry)
    {
        MeshBytes -= (long)entry.Blas.Bytes;
        entry.Blas.Dispose();
        _meshes.Remove(key);
    }

    /// <summary>
    /// A line describing the last update, the structures held, the terrain grids, the grass and the characters, for the log.
    /// </summary>
    public string Describe() =>
        $"{UpdateMs:0.00} ms{(TopReused ? " (top level as it was)" : "")}, {InstanceCount} instances ({FoliageInstances} foliage), "
        + $"{_meshes.Count} object structures ({MeshBytes / (1024 * 1024)} MB), {BuiltThisFrame} built this frame, "
        + $"terrain {string.Join(" + ", _terrain.Select(t => t.Describe()))}"
        + $"{(_grass is { } g ? $", {g.Describe()}" : "")}{(_people is { } c ? $", {c.Describe()}" : "")}";

    /// <summary>
    /// Frees the terrain grids, the grass and characters, the mesh structures and the slots' buffers and top levels.
    /// </summary>
    public void Dispose()
    {
        _foliageJob?.Wait();
        _compaction.Dispose();
        _scratch.Dispose();
        foreach (var t in _terrain) t.Dispose();
        _grass?.Dispose();
        _people?.Dispose();
        foreach (var e in _meshes.Values) e.Blas.Dispose();
        _meshes.Clear();
        if (_slots is not null)
        {
            foreach (var s in _slots)
            {
                s.Top?.Dispose();
                _device.DeferFree(s.Instances);
                _device.DeferFree(s.Records);
            }
        }
    }

    #endregion
}
