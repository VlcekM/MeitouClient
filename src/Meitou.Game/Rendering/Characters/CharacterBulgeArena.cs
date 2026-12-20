using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Data.Ogre;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Objects;

namespace Meitou.Game.Rendering.Characters;

/// <summary>
/// Precomputed bind-space AABB and outward growth of one valid <see cref="MeshBulge"/> inside a <see cref="BulgeSequence"/>.
/// </summary>
internal readonly record struct BulgeBox(Vector3 Min, Vector3 Max, float OutwardGrow);

/// <summary>
/// Steady-state cache binding held on a <see cref="CharacterAsset"/> by <see cref="CharacterBulgeArena"/> so unchanged characters refresh their
/// resident entries in O(parts) time with zero dictionary lookups or bounds checks.
/// </summary>
internal sealed class BulgeBinding
{
    /// <summary>
    /// Arena instance this binding belongs to.
    /// </summary>
    public required CharacterBulgeArena Arena;

    /// <summary>
    /// The exact <see cref="BulgeSequence"/> reference this binding was built for.
    /// </summary>
    public required BulgeSequence Sequence;

    /// <summary>
    /// The asset's <see cref="CharacterAsset.MorphBase"/> when bound.
    /// </summary>
    public uint MorphBase;

    /// <summary>
    /// Arena eviction epoch when bound (retried on eviction when <see cref="Partial"/> is true).
    /// </summary>
    public int EvictEpoch;

    /// <summary>
    /// True if any touched submesh could not fit in the arena at bind time and should retry after an eviction.
    /// </summary>
    public bool Partial;

    /// <summary>
    /// Resident cache entries owned by this asset's touched submeshes.
    /// </summary>
    public required CharacterBulgeArena.Entry[] Entries;
}

/// <summary>
/// An immutable sequence of bind-space bulges (<see cref="MeshBulge"/>) with precomputed structural hash and tight bind-space bounding boxes,
/// shared as the cache key of <see cref="CharacterBulgeArena"/> so identical NPCs share one delta slot.
/// </summary>
internal sealed class BulgeSequence : IEquatable<BulgeSequence>
{
    /// <summary>
    /// The placed bind-space bulges in application order.
    /// </summary>
    public MeshBulge[] Items { get; }

    /// <summary>
    /// Precomputed per-bulge bind-space AABBs and outward growth caps for fast <see cref="CharacterBulgeArena.TouchesPart"/> tests,
    /// aligned 1-to-1 with <see cref="Packed"/>.
    /// </summary>
    internal BulgeBox[] Boxes { get; }

    /// <summary>
    /// Precomputed GPU-ready bulge structs (same validation, push clamping and stretch axes as <see cref="OgreMeshBulge"/>), aligned 1-to-1
    /// with <see cref="Boxes"/> and reused by both compute uploads and <see cref="CharacterBulgeArena.ExpandPickBoxes"/>.
    /// </summary>
    internal CharacterBulgeArena.GpuBulge[] Packed { get; }

    /// <summary>
    /// Combined AABB enclosing every active bulge in <see cref="Boxes"/>.
    /// </summary>
    internal Vector3 BoundsMin { get; }

    /// <summary>
    /// Combined AABB enclosing every active bulge in <see cref="Boxes"/>.
    /// </summary>
    internal Vector3 BoundsMax { get; }

    /// <summary>
    /// Precomputed structural hash over <see cref="Items"/>.
    /// </summary>
    readonly int _hash;

    /// <summary>
    /// Wraps <paramref name="items"/> and computes its structural hash, packed GPU structs and bind-space bounding boxes once.
    /// </summary>
    public BulgeSequence(MeshBulge[] items)
    {
        Items = items;
        var hash = new HashCode();
        var boxes = new List<BulgeBox>(items.Length);
        var packed = new List<CharacterBulgeArena.GpuBulge>(items.Length);
        var bMin = new Vector3(float.PositiveInfinity);
        var bMax = new Vector3(float.NegativeInfinity);
        for (int i = 0; i < items.Length; i++)
        {
            var b = items[i];
            hash.Add(b);
            if (CharacterBulgeArena.Prepare(b) is not { } gpu) continue;
            var ext = CharacterBulgeArena.EllipsoidHalfExtents(b);
            var min = b.Centre - ext;
            var max = b.Centre + ext;
            float grow = gpu.CentrePush.W > 0f ? gpu.CentrePush.W : 0f;
            boxes.Add(new BulgeBox(min, max, grow));
            packed.Add(gpu);
            bMin = Vector3.Min(bMin, min);
            bMax = Vector3.Max(bMax, max);
        }
        Boxes = [.. boxes];
        Packed = [.. packed];
        BoundsMin = bMin;
        BoundsMax = bMax;
        _hash = hash.ToHashCode();
    }

    /// <inheritdoc/>
    public bool Equals(BulgeSequence? other) =>
        ReferenceEquals(this, other) || other is not null && _hash == other._hash && Items.AsSpan().SequenceEqual(other.Items);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is BulgeSequence other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => _hash;
}

/// <summary>
/// GPU compute-baked per-vertex bulge deltas for characters (docs/character-renderer.md "Look bulges"): evaluates stacked bind-space
/// <see cref="MeshBulge"/> edits sequentially with an analytic Jacobian once on change into a bounded, free-listed <see cref="BufferArena"/>
/// (16 bytes per vertex: float3 position delta and octahedral normal). Face morphs are folded into the same slot ahead of bulges (engine choice: jaw
/// and cheek bulges follow the sculpted face cleanly, and every render, shadow, visibility-resolve, ray-traced and GI pass reads one delta in O(1)
/// time). Unbulged looks allocate nothing and stay on the legacy <see cref="MorphArena"/> path; editor slider glides reuse a rotating scratch ring
/// with zero arena growth. Render thread only.
/// </summary>
internal sealed unsafe class CharacterBulgeArena : IDisposable
{
    #region Kernel and structs

    /// <summary>
    /// Sentinel written to the packed normal word when no bulge moved a vertex (or the vertex had a zero normal): readers keep the mesh's own normal
    /// and tangent untouched.
    /// </summary>
    public const uint NormalUnchanged = 0x80008000u;

    /// <summary>
    /// Shared GLSL octahedral normal decoder (<c>octDecode</c>), used by every render and GI shader that reads <see cref="CharacterBulgeArena"/>.
    /// </summary>
    internal const string OctDecodeGlsl = """
        vec3 octDecode(vec2 e)
        {
            vec3 n = vec3(e.x, e.y, 1.0 - abs(e.x) - abs(e.y));
            if (n.z < 0.0)
            {
                vec2 s = vec2(n.x >= 0.0 ? 1.0 : -1.0, n.y >= 0.0 ? 1.0 : -1.0);
                n.xy = (1.0 - abs(n.yx)) * s;
            }
            return normalize(n);
        }
        """;

    /// <summary>
    /// Compute kernel that bakes a mesh part's optional face morph and sequential bulges into dense 16-byte vertex deltas (<c>uvec4</c>: position
    /// delta bits in <c>xyz</c>, octahedral normal or <see cref="NormalUnchanged"/> in <c>w</c>). Kept as a static string so
    /// <c>MetalComputeKernelTests</c> verifies its Metal translation on every platform.
    /// </summary>
    internal static readonly string Kernel = $$"""
        #version 450
        layout(local_size_x = 64) in;

        struct GpuBulge
        {
            vec4 centrePush;    // xyz: centre in bind space, w: clamped push
            vec4 forwardMode;   // xyz: unit forward (zero when all round), w: 1 directional, 0 all round
            vec4 axisX;         // xyz: rotated X axis / reach.x
            vec4 axisY;         // xyz: rotated Y axis / reach.y
            vec4 axisZ;         // xyz: rotated Z axis / reach.z
        };

        layout(std430, set = 0, binding = 0) readonly buffer SourceVerts { uint words[]; } srcVerts;
        layout(std430, set = 0, binding = 1) readonly buffer Morphs { vec4 deltas[]; } morphs;
        layout(std430, set = 0, binding = 2) readonly buffer Bulges { GpuBulge items[]; } bulges;
        layout(std430, set = 0, binding = 3) writeonly buffer OutDeltas { uvec4 deltas[]; } dst;

        layout(push_constant) uniform Push
        {
            uint vertexCount;
            uint bulgeOffset;
            uint bulgeCount;
            uint morphBase;
            uint dstBase;
            uint pad0;
            uint pad1;
            uint pad2;
        } pc;

        vec2 octEncode(vec3 n)
        {
            n /= (abs(n.x) + abs(n.y) + abs(n.z));
            if (n.z < 0.0)
            {
                vec2 s = vec2(n.x >= 0.0 ? 1.0 : -1.0, n.y >= 0.0 ? 1.0 : -1.0);
                n.xy = (1.0 - abs(n.yx)) * s;
            }
            return clamp(n.xy, vec2(-1.0), vec2(1.0));
        }

        void main()
        {
            uint v = gl_GlobalInvocationID.x;
            if (v >= pc.vertexCount) return;

            uint w = v * {{GpuVertex.CharacterSize / 4}}u;
            vec3 basePos = vec3(
                uintBitsToFloat(srcVerts.words[w]),
                uintBitsToFloat(srcVerts.words[w + 1u]),
                uintBitsToFloat(srcVerts.words[w + 2u]));
            vec3 n = vec3(
                unpackSnorm2x16(srcVerts.words[w + 3u]),
                unpackSnorm2x16(srcVerts.words[w + 4u]).x);
            float nLen2 = dot(n, n);
            bool hasNormal = nLen2 > 1e-12;
            if (hasNormal) n *= inversesqrt(nLen2);

            // Engine choice: face morphs apply before bulges so jaw and cheek bulges follow the sculpted face cleanly and every draw pass
            // reads one combined delta; torso and limb vertices have zero face morphs, so both orders are identical there.
            vec3 p = basePos;
            uint slot = srcVerts.words[w + 9u];
            if (pc.morphBase != 0u && slot != 0u && slot < 0x1000000u) p += morphs.deltas[pc.morphBase + slot].xyz;

            bool moved = false;
            for (uint i = 0u; i < pc.bulgeCount; i++)
            {
                GpuBulge b = bulges.items[pc.bulgeOffset + i];
                vec3 u = p - b.centrePush.xyz;
                float r = length(u);
                vec3 ex = b.axisX.xyz;
                vec3 ey = b.axisY.xyz;
                vec3 ez = b.axisZ.xyz;
                vec3 q = vec3(dot(u, ex), dot(u, ey), dot(u, ez));
                float t = length(q);
                if (!(r > 0.0 && t < 1.0)) continue;

                vec3 d = u / r;
                float f = 1.0;
                vec3 gradF = vec3(0.0);
                if (b.forwardMode.w > 0.5)
                {
                    vec3 fwd = b.forwardMode.xyz;
                    f = dot(d, fwd);
                    if (f <= 0.0) continue;
                    gradF = (fwd - f * d) / r;
                }

                float push = b.centrePush.w;
                float fall = 1.0 - t;
                float fall2 = fall * fall;
                vec3 gradT = t > 1e-12 ? (q.x * ex + q.y * ey + q.z * ez) / t : vec3(0.0);

                float s;
                vec3 gradS;
                if (push >= 0.0)
                {
                    s = push * f * fall2;
                    gradS = (push * fall2) * gradF - (2.0 * push * f * fall) * gradT;
                }
                else
                {
                    s = 2.0 * push * f * t * fall2;
                    gradS = (2.0 * push * t * fall2) * gradF + (2.0 * push * f * fall * (1.0 - 3.0 * t)) * gradT;
                }

                p += d * s;
                moved = true;

                if (hasNormal)
                {
                    // Analytic inverse transpose of J = (1 + s/r)I + d * (gradS - (s/r)d)^T via Sherman-Morrison.
                    vec3 g = gradS - (s / r) * d;
                    vec3 movedN = (1.0 + dot(gradS, d)) * n - dot(d, n) * g;
                    float mLen2 = dot(movedN, movedN);
                    if (mLen2 > 1e-12) n = movedN * inversesqrt(mLen2);
                }
            }

            uint packedN = {{NormalUnchanged}}u;
            if (moved && hasNormal)
            {
                packedN = packSnorm2x16(octEncode(n));
                if (packedN == {{NormalUnchanged}}u) packedN = 0x80018001u;
            }

            dst.deltas[pc.dstBase + v] = uvec4(floatBitsToUint(p - basePos), packedN);
        }
        """;

    /// <summary>
    /// One prepared bulge uploaded to the compute kernel (80 bytes, std430).
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct GpuBulge
    {
        /// <summary>
        /// Size in bytes in the storage buffer.
        /// </summary>
        public const int Size = 80;

        /// <summary>
        /// Bind-space centre in <c>XYZ</c> and clamped push in <c>W</c>.
        /// </summary>
        public Vector4 CentrePush;

        /// <summary>
        /// Unit forward direction in <c>XYZ</c> and directional flag (<c>1</c> directional, <c>0</c> all round) in <c>W</c>.
        /// </summary>
        public Vector4 ForwardMode;

        /// <summary>
        /// Rotated stretch axes scaled by inverse reach (<c>axis / (radius * stretch)</c>).
        /// </summary>
        public Vector4 AxisX, AxisY, AxisZ;
    }

    /// <summary>
    /// Push constants of <see cref="Kernel"/> (32 bytes, 16-byte aligned for Metal).
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    struct BakePush
    {
        /// <summary>
        /// Vertices in the source part, first bulge in the frame's bulge buffer, bulge count, optional face morph base and destination delta offset.
        /// </summary>
        public uint VertexCount, BulgeOffset, BulgeCount, MorphBase, DstBase, Pad0, Pad1, Pad2;
    }

    #endregion

    #region Arena state and lifetime

    /// <summary>
    /// Bytes per vertex delta entry (<c>uvec4</c>).
    /// </summary>
    const ulong EntryBytes = 16;

    /// <summary>
    /// Initial arena capacity allocated when the first bulged character appears (4 MB).
    /// </summary>
    const ulong InitialBytes = 4ul << 20;

    /// <summary>
    /// Maximum arena capacity on discrete GPUs (64 MB) and integrated GPUs (32 MB).
    /// </summary>
    const ulong MaxBytesDiscrete = 64ul << 20, MaxBytesIntegrated = 32ul << 20;

    /// <summary>
    /// Frames an unseen cached delta entry is kept normally (past <c>TracedCharacters.KeepFrames</c> so ray-traced entries evict first) and under
    /// capacity pressure.
    /// </summary>
    const long IdleEvictFrames = 180, PressureEvictFrames = 16;

    /// <summary>
    /// Cache key for a permanent baked delta slot: the base mesh submesh, its optional face morph base and the placed bulges.
    /// </summary>
    readonly record struct CacheKey(GpuObjectPart Part, uint SourceMorphBase, BulgeSequence Bulges);

    /// <summary>
    /// One cached permanent delta block in <see cref="_arena"/>.
    /// </summary>
    internal sealed class Entry
    {
        /// <summary>
        /// Allocated byte range inside <see cref="_arena"/>.
        /// </summary>
        public required ArenaRange Range;

        /// <summary>
        /// Vertex offset in <see cref="_arena"/> (<c>Range.Offset / 16</c>).
        /// </summary>
        public uint VertexOffset => (uint)(Range.Offset / EntryBytes);

        /// <summary>
        /// Last renderer update stamp that used this entry.
        /// </summary>
        public long LastUsedFrame;

        /// <summary>
        /// False once evicted from <see cref="_entries"/> so bound <see cref="CharacterAsset"/>s re-resolve cleanly.
        /// </summary>
        public bool Alive = true;
    }

    /// <summary>
    /// One compute dispatch queued for the current frame.
    /// </summary>
    readonly record struct BakeJob(GpuObjectPart Part, uint SourceMorphBase, uint BulgeOffset, uint BulgeCount, uint DstBase);

    /// <summary>
    /// Device the arena and compute pipeline live on.
    /// </summary>
    readonly IGpuContext _gpu;

    /// <summary>
    /// Maximum bytes this device's arena may hold.
    /// </summary>
    readonly ulong _maxBytes;

    /// <summary>
    /// Frames in the editor blend scratch ring (at least 3, matching <see cref="MorphArena.Scratch"/>).
    /// </summary>
    readonly int _ringCount;

    /// <summary>
    /// Free-listed device buffer arena; null until the first bulged character is baked (zero allocation when unused).
    /// </summary>
    BufferArena? _arena;

    /// <summary>
    /// Compute shader program and pipeline; created lazily on first bulge bake.
    /// </summary>
    GpuProgram? _program;

    /// <summary>
    /// Compute pipeline for <see cref="_program"/>.
    /// </summary>
    GpuComputePipeline _pipeline;

    /// <summary>
    /// Cached permanent delta entries by <see cref="CacheKey"/>.
    /// </summary>
    readonly Dictionary<CacheKey, Entry> _entries = [];

    /// <summary>
    /// Reusable set deduplicating shared <see cref="CharacterAsset"/> instances in <see cref="BakeFrame"/>.
    /// </summary>
    readonly HashSet<CharacterAsset> _seenAssets = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Reusable eviction list.
    /// </summary>
    readonly List<CacheKey> _evict = [];

    /// <summary>
    /// Reusable LRU sort buffer when capacity pressure forces early eviction.
    /// </summary>
    readonly List<(CacheKey Key, long LastUsed)> _lru = [];

    /// <summary>
    /// Frame-local compute jobs and packed GPU bulges, cleared each frame.
    /// </summary>
    readonly List<BakeJob> _jobs = [];

    /// <summary>
    /// Packed GPU bulges uploaded once per frame that has bakes.
    /// </summary>
    readonly List<GpuBulge> _gpuBulges = [];

    /// <summary>
    /// Rotating scratch ring range inside <see cref="_arena"/> for blended editor previews (zero growth while dragging sliders).
    /// </summary>
    ArenaRange _scratchRange;

    /// <summary>
    /// Vertex capacity of each ring slot in <see cref="_scratchRange"/>, and the current frame's turn index.
    /// </summary>
    int _scratchSlotVerts, _scratchTurn;

    /// <summary>
    /// Last frame stamp on which idle eviction ran.
    /// </summary>
    long _lastSweepFrame;

    /// <summary>
    /// Whether the capacity-full warning has been logged once.
    /// </summary>
    bool _capWarned;

    /// <summary>
    /// Incremented whenever entries are evicted so cap-skipped assets retry cleanly once space opens.
    /// </summary>
    int _evictEpoch;

    /// <summary>
    /// Reusable entry list used while building a <see cref="BulgeBinding"/> for one asset.
    /// </summary>
    readonly List<Entry> _boundEntries = [];

    /// <summary>
    /// Creates an empty, unallocated bulge arena for <paramref name="gpu"/>, optionally overriding the memory cap for tests.
    /// </summary>
    public CharacterBulgeArena(IGpuContext gpu, ulong? maxBytes = null)
    {
        _gpu = gpu;
        _maxBytes = maxBytes ?? (gpu.IsIntegrated ? MaxBytesIntegrated : MaxBytesDiscrete);
        _ringCount = Math.Max(gpu.FramesInFlight + 1, 3);
    }

    /// <summary>
    /// Active cached entries, for diagnostics.
    /// </summary>
    public int Entries => _entries.Count;

    /// <summary>
    /// Current allocated GPU buffer bytes (0 until first bulged character).
    /// </summary>
    public long Bytes => _arena is { } a ? (long)a.Buffer.Size : 0;

    /// <summary>
    /// Used bytes inside the arena (allocated capacity minus free bytes).
    /// </summary>
    public long UsedBytes => _arena is { } a ? (long)(a.Buffer.Size - a.FreeBytes) : 0;

    /// <summary>
    /// Number of compute dispatches recorded in the last <see cref="BakeFrame"/>.
    /// </summary>
    public int BakesLastFrame { get; private set; }

    /// <summary>
    /// Total cached entries evicted so far, for diagnostics and tests.
    /// </summary>
    public int Evictions { get; private set; }

    /// <summary>
    /// Copies <paramref name="vertexCount"/> baked delta records starting at <paramref name="dstBase"/> into <paramref name="dst"/> for readback.
    /// </summary>
    internal void CopyRangeForReadback(uint dstBase, int vertexCount, ReadbackBuffer dst)
    {
        if (_arena is null || vertexCount <= 0) return;
        _gpu.EnsureFrame();
        var cmd = _gpu.BeginNative("character bulge readback");
        cmd.Barrier([new GpuDependency(Access.StorageWrite, Access.TransferSrc)]);
        cmd.CopyBuffer(_arena.Buffer.Handle, dst.Handle, new GpuBufferCopy((ulong)dstBase * EntryBytes, 0, (ulong)vertexCount * EntryBytes));
        cmd.Barrier([new GpuDependency(Access.TransferDst, Access.Any)]);
        cmd.Order();
        _gpu.EndNative(cmd);
    }

    /// <summary>
    /// The storage buffer binding for <paramref name="frame"/>, or <paramref name="fallback"/> when no bulge has ever been baked (zero allocation
    /// when unused).
    /// </summary>
    public GpuBufferBinding Binding(IGpuFrame frame, GpuBufferBinding fallback) =>
        _arena is { } arena ? arena.Buffer.Binding(frame) : fallback;

    /// <summary>
    /// Releases the arena buffer and compute program.
    /// </summary>
    public void Dispose()
    {
        _entries.Clear();
        _arena?.Dispose();
        _arena = null;
        if (_program is { } program)
        {
            _gpu.Pipelines.Forget(program);
            _gpu.Shaders.Dispose(program);
            _program = null;
        }
    }

    #endregion

    #region Per-frame baking

    /// <summary>
    /// Ensures every bulged character in <paramref name="assets"/> has resident GPU delta slots for <paramref name="frame"/>, baking any newly seen
    /// permanent entries and this frame's blended editor previews in one compute pass. Returns immediately with zero GPU work when no character uses
    /// bulges and no entries await eviction.
    /// </summary>
    public void BakeFrame(ReadOnlySpan<CharacterAsset> assets, GpuBufferBinding morphsFallback, long frame)
    {
        BakesLastFrame = 0;
        bool anyBulged = false;
        int blendVertsNeeded = 0;
        for (int i = 0; i < assets.Length; i++)
        {
            var asset = assets[i];
            if (asset.ActiveBulges is not { Items.Length: > 0 } active) continue;

            anyBulged = true;
            if (asset.Blending) blendVertsNeeded += CountTouchedVertices(asset, active);
        }

        if (!anyBulged)
        {
            if (_entries.Count > 0) SweepIdle(frame, force: false);
            return;
        }

        _jobs.Clear();
        _gpuBulges.Clear();
        _seenAssets.Clear();
        EnsureReady();

        BufferArena? grownFrom = null;
        bool capFullThisFrame = false;
        if (blendVertsNeeded > 0) EnsureScratch(blendVertsNeeded, frame, ref grownFrom, ref capFullThisFrame);

        int scratchCursor = 0;
        uint scratchTurnBase = _scratchSlotVerts > 0
            ? (uint)(_scratchRange.Offset / EntryBytes) + (uint)(_scratchTurn * _scratchSlotVerts)
            : 0u;
        if (blendVertsNeeded > 0 && _scratchSlotVerts > 0) _scratchTurn = (_scratchTurn + 1) % _ringCount;

        for (int i = 0; i < assets.Length; i++)
        {
            var asset = assets[i];
            if (asset.ActiveBulges is not { Items.Length: > 0 } active) continue;

            // Fast O(parts) steady-state path: unchanged, non-blending asset with all resident entries still alive.
            if (!asset.Blending && asset.BulgeBound is { } bound && ReferenceEquals(bound.Arena, this)
                && ReferenceEquals(bound.Sequence, active) && bound.MorphBase == asset.MorphBase
                && (!bound.Partial || bound.EvictEpoch == _evictEpoch))
            {
                bool allAlive = true;
                var boundList = bound.Entries;
                for (int e = 0; e < boundList.Length; e++)
                {
                    var entry = boundList[e];
                    if (!entry.Alive)
                    {
                        allAlive = false;
                        break;
                    }
                    entry.LastUsedFrame = frame;
                }
                if (allAlive) continue;
            }

            if (!_seenAssets.Add(asset)) continue;
            PrepareAsset(asset, active, frame, scratchTurnBase, ref scratchCursor, ref grownFrom, ref capFullThisFrame);
        }

        if (grownFrom is not null || _jobs.Count > 0) RecordBakes(grownFrom, morphsFallback);
        SweepIdle(frame, force: false);
    }

    /// <summary>
    /// Resolves every shared-skeleton submesh of <paramref name="asset"/> against <paramref name="bulges"/>, queuing compute bakes for misses and
    /// blended frames and skipping untouched parts so they keep zero arena footprint.
    /// </summary>
    void PrepareAsset(CharacterAsset asset, BulgeSequence bulges, long frame, uint scratchTurnBase, ref int scratchCursor,
        ref BufferArena? grownFrom, ref bool capFullThisFrame)
    {
        uint bulgeOffset = uint.MaxValue;
        uint bulgeCount = 0;
        bool blending = asset.Blending;
        bool partial = false;
        if (!blending) _boundEntries.Clear();
        else asset.BulgeBound = null;

        void EnsureBulgesPacked()
        {
            if (bulgeOffset != uint.MaxValue) return;
            bulgeOffset = (uint)_gpuBulges.Count;
            _gpuBulges.AddRange(bulges.Packed);
            bulgeCount = (uint)_gpuBulges.Count - bulgeOffset;
        }

        for (int p = 0; p < asset.Parts.Count; p++)
        {
            var part = asset.Parts[p];
            if (!part.Shared) continue;

            var gps = part.Mesh.Parts;
            uint sourceMorph = part.Morphed ? asset.MorphBase : 0u;
            bool anyTouched = false;
            uint[]? bases = part.BulgeBases;

            for (int g = 0; g < gps.Count; g++)
            {
                var gp = gps[g];
                float margin = sourceMorph != 0u ? 0.5f : 0f;
                if (gp.VertexCount <= 0 || !TouchesPart(gp.BindMin, gp.BindMax, bulges, margin))
                {
                    if (bases is not null && g < bases.Length) bases[g] = sourceMorph;
                    continue;
                }

                anyTouched = true;
                if (bases is null || bases.Length != gps.Count)
                {
                    bases = new uint[gps.Count];
                    for (int k = 0; k < g; k++) bases[k] = sourceMorph;
                    part.BulgeBases = bases;
                }

                if (blending)
                {
                    if (_scratchSlotVerts <= 0 || scratchCursor + gp.VertexCount > _scratchSlotVerts)
                    {
                        bases[g] = sourceMorph;
                        continue;
                    }

                    EnsureBulgesPacked();
                    if (bulgeCount == 0)
                    {
                        bases[g] = sourceMorph;
                        continue;
                    }

                    uint dstBase = scratchTurnBase + (uint)scratchCursor;
                    scratchCursor += gp.VertexCount;
                    bases[g] = CharacterShaders.BulgeDeltaBit | dstBase;
                    _jobs.Add(new BakeJob(gp, sourceMorph, bulgeOffset, bulgeCount, dstBase));
                    continue;
                }

                var key = new CacheKey(gp, sourceMorph, bulges);
                if (_entries.TryGetValue(key, out var entry))
                {
                    entry.LastUsedFrame = frame;
                    bases[g] = CharacterShaders.BulgeDeltaBit | entry.VertexOffset;
                    _boundEntries.Add(entry);
                    continue;
                }

                if (capFullThisFrame)
                {
                    bases[g] = sourceMorph;
                    partial = true;
                    continue;
                }

                EnsureBulgesPacked();
                if (bulgeCount == 0)
                {
                    bases[g] = sourceMorph;
                    continue;
                }

                var range = Allocate((ulong)gp.VertexCount * EntryBytes, frame, ref grownFrom, ref capFullThisFrame);
                if (range.IsEmpty)
                {
                    bases[g] = sourceMorph;
                    partial = true;
                    continue;
                }

                entry = new Entry { Range = range, LastUsedFrame = frame };
                _entries[key] = entry;
                bases[g] = CharacterShaders.BulgeDeltaBit | entry.VertexOffset;
                _boundEntries.Add(entry);
                _jobs.Add(new BakeJob(gp, sourceMorph, bulgeOffset, bulgeCount, entry.VertexOffset));
            }

            if (!anyTouched) part.BulgeBases = null;
        }

        if (!blending)
        {
            asset.BulgeBound = new BulgeBinding
            {
                Arena = this,
                Sequence = bulges,
                MorphBase = asset.MorphBase,
                EvictEpoch = _evictEpoch,
                Partial = partial,
                Entries = _boundEntries.Count == 0 ? [] : [.. _boundEntries],
            };
        }
    }

    /// <summary>
    /// Allocates <paramref name="bytes"/> from <see cref="_arena"/>, evicting stale entries and growing up to <see cref="_maxBytes"/> as needed.
    /// </summary>
    ArenaRange Allocate(ulong bytes, long frame, ref BufferArena? grownFrom, ref bool capFullThisFrame)
    {
        var arena = _arena!;
        var range = arena.Allocate(bytes, EntryBytes);
        if (!range.IsEmpty) return range;

        SweepIdle(frame, force: true);
        range = arena.Allocate(bytes, EntryBytes);
        if (!range.IsEmpty) return range;

        if (arena.Buffer.Size < _maxBytes)
        {
            ulong grown = Math.Min(_maxBytes, Math.Max(arena.Buffer.Size * 2, arena.Buffer.Size + bytes));
            grown = (grown + 4095ul) & ~4095ul;
            if (grown > arena.Buffer.Size)
            {
                var next = new BufferArena(_gpu, grown, BufferUse.Storage | BufferUse.TransferSrc | BufferUse.TransferDst,
                    "character bulge deltas", arena);
                grownFrom ??= arena;
                if (!ReferenceEquals(grownFrom, arena)) arena.Dispose();
                _arena = arena = next;
                range = arena.Allocate(bytes, EntryBytes);
                if (!range.IsEmpty) return range;
            }
        }

        // At hard cap: evict least-recently-used entries older than frames in flight so future frames reclaim room.
        EvictLru(frame, bytes);
        range = arena.Allocate(bytes, EntryBytes);
        if (range.IsEmpty)
        {
            capFullThisFrame = true;
            if (!_capWarned)
            {
                _capWarned = true;
                Console.WriteLine($"characters bulge delta arena reached its {_maxBytes >> 20} MB cap ({_entries.Count} cached entries)");
            }
        }

        return range;
    }

    /// <summary>
    /// Ensures the editor scratch ring can hold at least <paramref name="vertsPerFrame"/> vertices per frame in flight.
    /// </summary>
    void EnsureScratch(int vertsPerFrame, long frame, ref BufferArena? grownFrom, ref bool capFullThisFrame)
    {
        if (vertsPerFrame <= _scratchSlotVerts) return;

        int slotVerts = Math.Max(vertsPerFrame, 4096);
        slotVerts = (slotVerts + 4095) & ~4095;
        ulong bytes = (ulong)_ringCount * (ulong)slotVerts * EntryBytes;
        var next = Allocate(bytes, frame, ref grownFrom, ref capFullThisFrame);
        if (next.IsEmpty) return;

        if (!_scratchRange.IsEmpty) _arena!.Free(_scratchRange);
        _scratchRange = next;
        _scratchSlotVerts = slotVerts;
        _scratchTurn = 0;
    }

    /// <summary>
    /// Records the optional arena grow copy and all queued bulge bake dispatches in one native command list, synchronized for all downstream vertex,
    /// fragment and compute readers.
    /// </summary>
    void RecordBakes(BufferArena? grownFrom, GpuBufferBinding morphsFallback)
    {
        _gpu.EnsureFrame();
        var cmd = _gpu.BeginNative("character bulges");
        var arena = _arena!;
        if (grownFrom is not null)
        {
            cmd.CopyBuffer(grownFrom.Buffer.Handle, arena.Buffer.Handle, new GpuBufferCopy(0, 0, grownFrom.Buffer.Size));
            cmd.Barrier([new GpuDependency(Access.TransferDst, Access.StorageRead | Access.StorageWrite)]);
            cmd.Order();
            grownFrom.Dispose();
        }

        if (_jobs.Count > 0)
        {
            var bulgeBytes = MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(_gpuBulges));
            var bulgeSlice = _gpu.Frame.WriteConstants(bulgeBytes, 256);
            var bulgeBinding = new GpuBufferBinding(bulgeSlice.Handle, bulgeSlice.Offset, (ulong)bulgeBytes.Length);
            var dstBinding = arena.Buffer.Binding(_gpu.Frame);

            cmd.BindPipeline(_pipeline);
            Span<GpuBinding> bindings = stackalloc GpuBinding[4];
            bindings[1] = GpuBinding.Storage(1, morphsFallback);
            bindings[2] = GpuBinding.Storage(2, bulgeBinding);
            bindings[3] = GpuBinding.Storage(3, dstBinding);

            for (int i = 0; i < _jobs.Count; i++)
            {
                var job = _jobs[i];
                bindings[0] = GpuBinding.Storage(0, job.Part.Vertices.Binding(_gpu.Frame));
                cmd.BindProgramResources(_program!.Value, 0, bindings);
                var push = new BakePush
                {
                    VertexCount = (uint)job.Part.VertexCount,
                    BulgeOffset = job.BulgeOffset,
                    BulgeCount = job.BulgeCount,
                    MorphBase = job.SourceMorphBase,
                    DstBase = job.DstBase,
                };
                cmd.PushConstants(_program.Value, GpuStage.Compute, in push);
                cmd.Dispatch((uint)((job.Part.VertexCount + 63) / 64));
            }

            cmd.Barrier([new GpuDependency(Access.StorageWrite, Access.StorageRead)]);
            cmd.Order();
            BakesLastFrame = _jobs.Count;
        }

        _gpu.EndNative(cmd);
    }

    /// <summary>
    /// Allocates the initial arena and compiles the compute kernel on first bulge use.
    /// </summary>
    void EnsureReady()
    {
        if (_arena is null)
        {
            _arena = new BufferArena(_gpu, Math.Min(InitialBytes, _maxBytes), BufferUse.Storage | BufferUse.TransferSrc | BufferUse.TransferDst,
                "character bulge deltas");
        }

        if (_program is null)
        {
            _program = _gpu.Shaders.Compute(Kernel, "character bulge bake");
            _pipeline = _gpu.Pipelines.Get(new ComputePipelineDesc(_program.Value, "character bulge bake"));
        }
    }

    /// <summary>
    /// Frees cached entries unseen past the idle threshold (tighter when usage exceeds 75% of <see cref="_maxBytes"/>).
    /// </summary>
    void SweepIdle(long frame, bool force)
    {
        if (_arena is null || _entries.Count == 0) return;
        if (!force && frame - _lastSweepFrame < 30) return;
        _lastSweepFrame = frame;

        bool pressure = (ulong)UsedBytes * 4 >= _maxBytes * 3;
        long keep = pressure ? PressureEvictFrames : IdleEvictFrames;
        long safeMin = Math.Max(_gpu.FramesInFlight + 1, 3);
        keep = Math.Max(keep, safeMin);

        _evict.Clear();
        foreach (var (key, entry) in _entries)
            if (frame - entry.LastUsedFrame > keep) _evict.Add(key);

        for (int i = 0; i < _evict.Count; i++)
        {
            var key = _evict[i];
            var evicted = _entries[key];
            evicted.Alive = false;
            _arena.Free(evicted.Range);
            _entries.Remove(key);
            Evictions++;
        }
        if (_evict.Count > 0) _evictEpoch++;
    }

    /// <summary>
    /// Frees the oldest entries not used within frames in flight until at least <paramref name="needBytes"/> have been queued for release.
    /// </summary>
    void EvictLru(long frame, ulong needBytes)
    {
        if (_arena is null || _entries.Count == 0) return;

        long safeMin = Math.Max(_gpu.FramesInFlight + 1, 3);
        _lru.Clear();
        foreach (var (key, entry) in _entries)
            if (frame - entry.LastUsedFrame > safeMin) _lru.Add((key, entry.LastUsedFrame));

        if (_lru.Count == 0) return;
        _lru.Sort((a, b) => a.LastUsed.CompareTo(b.LastUsed));

        ulong freed = 0;
        for (int i = 0; i < _lru.Count && freed < needBytes; i++)
        {
            var key = _lru[i].Key;
            var evicted = _entries[key];
            evicted.Alive = false;
            _arena.Free(evicted.Range);
            _entries.Remove(key);
            freed += evicted.Range.Size;
            Evictions++;
        }
        if (freed > 0) _evictEpoch++;
    }

    #endregion

    #region Packing, bounds, pick boxes and editor blend

    /// <summary>
    /// Prepares one <see cref="MeshBulge"/> into a <see cref="GpuBulge"/> (same validation, push clamping and stretch axes as
    /// <see cref="OgreMeshBulge"/>); null when the bulge can move nothing.
    /// </summary>
    internal static GpuBulge? Prepare(MeshBulge b)
    {
        if (b.Push == 0 || !Finite(b.Centre) || OgreMeshBulge.Problem(b.Radius, b.Push, b.Forward, b.Stretch, b.Axes) is not null)
            return null;

        bool directional = b.Forward != Vector3.Zero;
        var forward = directional ? Vector3.Normalize(b.Forward) : Vector3.Zero;
        var reach = b.Radius * b.Stretch;
        float shortest = MathF.Min(reach.X, MathF.Min(reach.Y, reach.Z));
        float limit = OgreMeshBulge.MaxPushShare * shortest;
        float push = Math.Clamp(b.Push, -limit, limit);
        var axes = Quaternion.Normalize(b.Axes);
        var ex = Vector3.Transform(Vector3.UnitX, axes) / reach.X;
        var ey = Vector3.Transform(Vector3.UnitY, axes) / reach.Y;
        var ez = Vector3.Transform(Vector3.UnitZ, axes) / reach.Z;
        return new GpuBulge
        {
            CentrePush = new Vector4(b.Centre, push),
            ForwardMode = new Vector4(forward, directional ? 1f : 0f),
            AxisX = new Vector4(ex, 0f),
            AxisY = new Vector4(ey, 0f),
            AxisZ = new Vector4(ez, 0f),
        };
    }

    /// <summary>
    /// Counts vertices of <paramref name="asset"/>'s shared-skeleton submeshes touched by <paramref name="bulges"/> to size the editor scratch ring.
    /// </summary>
    static int CountTouchedVertices(CharacterAsset asset, BulgeSequence bulges)
    {
        int total = 0;
        for (int p = 0; p < asset.Parts.Count; p++)
        {
            var part = asset.Parts[p];
            if (!part.Shared) continue;
            float margin = part.Morphed && asset.MorphBase != 0u ? 0.5f : 0f;
            var gps = part.Mesh.Parts;
            for (int g = 0; g < gps.Count; g++)
            {
                var gp = gps[g];
                if (gp.VertexCount > 0 && TouchesPart(gp.BindMin, gp.BindMax, bulges, margin)) total += gp.VertexCount;
            }
        }

        return total;
    }

    /// <summary>
    /// Fast path of <see cref="TouchesPart(Vector3, Vector3, ReadOnlySpan{MeshBulge}, float)"/> using <paramref name="bulges"/>'s precomputed
    /// bind-space bounding boxes.
    /// </summary>
    internal static bool TouchesPart(Vector3 min, Vector3 max, BulgeSequence bulges, float margin = 0f)
    {
        if (min.X > max.X || min.Y > max.Y || min.Z > max.Z) return true;
        var boxes = bulges.Boxes;
        if (boxes.Length == 0) return false;
        if (margin > 0f)
        {
            min -= new Vector3(margin);
            max += new Vector3(margin);
        }

        if (max.X < bulges.BoundsMin.X || min.X > bulges.BoundsMax.X || max.Y < bulges.BoundsMin.Y || min.Y > bulges.BoundsMax.Y
            || max.Z < bulges.BoundsMin.Z || min.Z > bulges.BoundsMax.Z)
            return false;

        bool touched = false;
        for (int i = 0; i < boxes.Length; i++)
        {
            ref readonly var b = ref boxes[i];
            if (max.X < b.Min.X || min.X > b.Max.X || max.Y < b.Min.Y || min.Y > b.Max.Y || max.Z < b.Min.Z || min.Z > b.Max.Z)
                continue;

            touched = true;
            if (b.OutwardGrow > 0f)
            {
                min -= new Vector3(b.OutwardGrow);
                max += new Vector3(b.OutwardGrow);
            }
        }

        return touched;
    }

    /// <summary>
    /// Whether any bulge in <paramref name="bulges"/> intersects the bind-space axis-aligned box [<paramref name="min"/>, <paramref name="max"/>]
    /// (padded by <paramref name="margin"/> and conservatively expanding as earlier outward bulges touch it). Untouched parts keep zero delta memory.
    /// </summary>
    internal static bool TouchesPart(Vector3 min, Vector3 max, ReadOnlySpan<MeshBulge> bulges, float margin = 0f)
    {
        if (min.X > max.X || min.Y > max.Y || min.Z > max.Z) return true;
        if (margin > 0f)
        {
            min -= new Vector3(margin);
            max += new Vector3(margin);
        }

        bool touched = false;
        for (int i = 0; i < bulges.Length; i++)
        {
            var b = bulges[i];
            if (!OgreMeshBulge.Moves(b)) continue;

            var ext = EllipsoidHalfExtents(b);
            var bMin = b.Centre - ext;
            var bMax = b.Centre + ext;
            if (max.X < bMin.X || min.X > bMax.X || max.Y < bMin.Y || min.Y > bMax.Y || max.Z < bMin.Z || min.Z > bMax.Z)
                continue;

            touched = true;
            if (b.Push > 0)
            {
                var reach = b.Radius * b.Stretch;
                float shortest = MathF.Min(reach.X, MathF.Min(reach.Y, reach.Z));
                float grow = MathF.Min(b.Push, OgreMeshBulge.MaxPushShare * shortest);
                min -= new Vector3(grow);
                max += new Vector3(grow);
            }
        }

        return touched;
    }

    /// <summary>
    /// Expands <paramref name="boxes"/> in bind space to enclose vertices displaced by <paramref name="bulges"/> so mouse picking, IK foot height,
    /// gear sway colliders and water capsules match the GPU-deformed silhouette without baking vertices on the CPU.
    /// </summary>
    internal static PickBox[] ExpandPickBoxes(PickBox[] boxes, ReadOnlySpan<MeshBulge> bulges) =>
        boxes.Length == 0 || bulges.Length == 0 ? boxes : ExpandPickBoxes(boxes, new BulgeSequence(bulges.ToArray()));

    /// <summary>
    /// Fast path of <see cref="ExpandPickBoxes(PickBox[], ReadOnlySpan{MeshBulge})"/> using <paramref name="bulges"/>'s precomputed AABBs and
    /// packed transforms, filtering each box to only its overlapping bulges so render-thread asset builds stay sub-millisecond.
    /// </summary>
    internal static PickBox[] ExpandPickBoxes(PickBox[] boxes, BulgeSequence bulges)
    {
        var bulgeBoxes = bulges.Boxes;
        var packed = bulges.Packed;
        if (boxes.Length == 0 || bulgeBoxes.Length == 0) return boxes;

        var result = new PickBox[boxes.Length];
        Span<int> active = bulgeBoxes.Length <= 64 ? stackalloc int[bulgeBoxes.Length] : new int[bulgeBoxes.Length];

        for (int i = 0; i < boxes.Length; i++)
        {
            var box = boxes[i];
            Vector3 min = box.Min, max = box.Max;
            if (max.X < bulges.BoundsMin.X || min.X > bulges.BoundsMax.X || max.Y < bulges.BoundsMin.Y || min.Y > bulges.BoundsMax.Y
                || max.Z < bulges.BoundsMin.Z || min.Z > bulges.BoundsMax.Z)
            {
                result[i] = box;
                continue;
            }

            Vector3 rMin = min, rMax = max;
            int activeCount = 0;
            for (int b = 0; b < bulgeBoxes.Length; b++)
            {
                ref readonly var bb = ref bulgeBoxes[b];
                if (rMax.X < bb.Min.X || rMin.X > bb.Max.X || rMax.Y < bb.Min.Y || rMin.Y > bb.Max.Y || rMax.Z < bb.Min.Z || rMin.Z > bb.Max.Z)
                    continue;

                active[activeCount++] = b;
                if (bb.OutwardGrow > 0f)
                {
                    rMin -= new Vector3(bb.OutwardGrow);
                    rMax += new Vector3(bb.OutwardGrow);
                }
            }

            if (activeCount == 0)
            {
                result[i] = box;
                continue;
            }

            var subset = active[..activeCount];
            Vector3 outMin = new(float.MaxValue), outMax = new(float.MinValue);

            // Sample the surface of a 5x5x5 grid across the box plus per-bulge closest/extremal points through only the overlapping packed bulges
            // so curved lateral peaks on box faces are enclosed tightly without O(boxes * allBulges) render-thread stalls.
            for (int ix = 0; ix < 5; ix++)
            {
                float x = float.Lerp(min.X, max.X, ix * 0.25f);
                bool edgeX = ix == 0 || ix == 4;
                for (int iy = 0; iy < 5; iy++)
                {
                    float y = float.Lerp(min.Y, max.Y, iy * 0.25f);
                    bool edgeXY = edgeX || iy == 0 || iy == 4;
                    for (int iz = 0; iz < 5; iz++)
                    {
                        if (!edgeXY && iz != 0 && iz != 4) continue;
                        float z = float.Lerp(min.Z, max.Z, iz * 0.25f);
                        var p = MovePacked(new Vector3(x, y, z), packed, subset);
                        outMin = Vector3.Min(outMin, p);
                        outMax = Vector3.Max(outMax, p);
                    }
                }
            }

            for (int k = 0; k < subset.Length; k++)
            {
                ref readonly var g = ref packed[subset[k]];
                var centre = new Vector3(g.CentrePush.X, g.CentrePush.Y, g.CentrePush.Z);
                var c = Vector3.Clamp(centre, min, max);
                var movedC = MovePacked(c, packed, subset);
                outMin = Vector3.Min(outMin, movedC);
                outMax = Vector3.Max(outMax, movedC);

                if (g.ForwardMode.W > 0.5f)
                {
                    var dir = new Vector3(g.ForwardMode.X, g.ForwardMode.Y, g.ForwardMode.Z);
                    ref readonly var bb = ref bulgeBoxes[subset[k]];
                    float step = MathF.Max(bb.Max.X - bb.Min.X, MathF.Max(bb.Max.Y - bb.Min.Y, bb.Max.Z - bb.Min.Z)) * 0.125f;
                    var front = Vector3.Clamp(centre + dir * step, min, max);
                    var movedF = MovePacked(front, packed, subset);
                    outMin = Vector3.Min(outMin, movedF);
                    outMax = Vector3.Max(outMax, movedF);
                }
            }

            result[i] = new PickBox(box.Bone, outMin, outMax);
        }

        return result;
    }

    /// <summary>
    /// Interpolates placed bulges from <paramref name="from"/> to <paramref name="to"/> at <paramref name="t"/> (0..1) for smooth editor slider
    /// glides: matching placements interpolate push directly, newly added bulges grow from zero and removed bulges shrink to zero.
    /// </summary>
    internal static BulgeSequence? BlendBulges(BulgeSequence? from, BulgeSequence? to, float t)
    {
        if (from is null && to is null) return null;
        if (t <= 0f) return from;
        if (t >= 1f) return to;

        var a = from?.Items ?? [];
        var b = to?.Items ?? [];
        if (a.Length == 0 && b.Length == 0) return null;

        var used = a.Length > 0 ? new bool[a.Length] : [];
        var blended = new List<MeshBulge>(Math.Max(a.Length, b.Length));

        for (int i = 0; i < b.Length; i++)
        {
            var tb = b[i];
            float fromPush = 0f;
            for (int j = 0; j < a.Length; j++)
            {
                if (!used[j] && SamePlacement(a[j], tb))
                {
                    used[j] = true;
                    fromPush = a[j].Push;
                    break;
                }
            }

            float push = fromPush + (tb.Push - fromPush) * t;
            if (MathF.Abs(push) > 1e-5f) blended.Add(tb with { Push = push });
        }

        for (int j = 0; j < a.Length; j++)
        {
            if (used[j]) continue;
            float push = a[j].Push * (1f - t);
            if (MathF.Abs(push) > 1e-5f) blended.Add(a[j] with { Push = push });
        }

        return blended.Count == 0 ? null : new BulgeSequence([.. blended]);
    }

    /// <summary>
    /// Moves <paramref name="p"/> through the indexed subset of pre-packed <see cref="GpuBulge"/>s (matching <see cref="OgreMeshBulge.Move"/>
    /// without per-point validation or quaternion work).
    /// </summary>
    static Vector3 MovePacked(Vector3 p, GpuBulge[] packed, ReadOnlySpan<int> indices)
    {
        for (int k = 0; k < indices.Length; k++)
        {
            ref readonly var g = ref packed[indices[k]];
            var from = p - new Vector3(g.CentrePush.X, g.CentrePush.Y, g.CentrePush.Z);
            float r = from.Length();
            if (!(r > 0f)) continue;

            var q = new Vector3(
                Vector3.Dot(from, new Vector3(g.AxisX.X, g.AxisX.Y, g.AxisX.Z)),
                Vector3.Dot(from, new Vector3(g.AxisY.X, g.AxisY.Y, g.AxisY.Z)),
                Vector3.Dot(from, new Vector3(g.AxisZ.X, g.AxisZ.Y, g.AxisZ.Z)));
            float t = q.Length();
            if (!(t < 1f)) continue;

            var d = from / r;
            float facing = g.ForwardMode.W > 0.5f ? Vector3.Dot(d, new Vector3(g.ForwardMode.X, g.ForwardMode.Y, g.ForwardMode.Z)) : 1f;
            if (facing <= 0f) continue;

            float fall = 1f - t;
            float shift = g.CentrePush.W * facing * fall * fall;
            if (shift < 0f) shift *= 2f * t;
            p += d * shift;
        }

        return p;
    }

    /// <summary>
    /// Tight axis-aligned half-extents of <paramref name="b"/>'s ellipsoid in bind space.
    /// </summary>
    internal static Vector3 EllipsoidHalfExtents(MeshBulge b)
    {
        var reach = b.Radius * b.Stretch;
        var axes = Quaternion.Normalize(b.Axes);
        var ax = Vector3.Transform(Vector3.UnitX, axes) * reach.X;
        var ay = Vector3.Transform(Vector3.UnitY, axes) * reach.Y;
        var az = Vector3.Transform(Vector3.UnitZ, axes) * reach.Z;
        return new Vector3(
            MathF.Sqrt(ax.X * ax.X + ay.X * ay.X + az.X * az.X),
            MathF.Sqrt(ax.Y * ax.Y + ay.Y * ay.Y + az.Y * az.Y),
            MathF.Sqrt(ax.Z * ax.Z + ay.Z * ay.Z + az.Z * az.Z));
    }

    /// <summary>
    /// Whether two placed bulges share the same geometry (everything but <see cref="MeshBulge.Push"/>).
    /// </summary>
    static bool SamePlacement(MeshBulge a, MeshBulge b) =>
        a.Centre == b.Centre && a.Forward == b.Forward && a.Radius == b.Radius && a.Stretch == b.Stretch && a.Axes == b.Axes;

    /// <summary>
    /// Whether every component of <paramref name="v"/> is finite.
    /// </summary>
    static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    #endregion
}
