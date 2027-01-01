using System.Text.RegularExpressions;
using Meitou.Game.Rendering.Gpu;
using SharpMetal.Metal;

namespace Meitou.Game.Rendering.Metal;

/// <summary>
/// One stage's argument buffer layout, read from the MSL: the members' offsets in entries (8 bytes each) and the arrays each kind got. Metal packs
/// the members sequentially in declaration order — the MSL's <c>[[id]]</c> decorations do not move them (verified with the pipeline reflection) — and
/// a compiler drops an array a stage never reads, so the offsets differ per program: a program's buffer is filled to its own layout.
/// </summary>
internal sealed class MetalTableLayout : IEquatable<MetalTableLayout>
{
    #region State

    /// <summary>
    /// Each kind's texture array offset in entries; -1 when the stage's layout lacks it.
    /// </summary>
    readonly int[] _textureAt = Filled();
    /// <summary>
    /// Each kind's sampler array offset in entries; -1 when the stage's layout lacks it.
    /// </summary>
    readonly int[] _samplerAt = Filled();
    /// <summary>
    /// Cached value hash of <see cref="Entries"/>, <see cref="_textureAt"/> and <see cref="_samplerAt"/>, computed once in <see cref="Parse"/>
    /// (and for <see cref="Empty"/>) so stages with identical layouts share one argument buffer per frame slot.
    /// </summary>
    int _hash;

    /// <summary>
    /// The empty layout (a program that does not read the table).
    /// </summary>
    public static readonly MetalTableLayout Empty = new();

    /// <summary>
    /// Initializes an empty layout with its value hash.
    /// </summary>
    MetalTableLayout() => _hash = ComputeHash();

    #endregion

    #region Properties

    /// <summary>
    /// The buffer's total entries.
    /// </summary>
    public int Entries { get; private set; }

    /// <summary>
    /// Whether the stage's layout has no table members (it never reads the table).
    /// </summary>
    public bool IsEmpty => Entries == 0;

    /// <summary>
    /// A kind's texture array offset in entries; -1 when the layout lacks it.
    /// </summary>
    public int TextureAt(int kind) => _textureAt[kind];
    /// <summary>
    /// A kind's sampler array offset in entries; -1 when the layout lacks it.
    /// </summary>
    public int SamplerAt(int kind) => _samplerAt[kind];

    #endregion

    #region Parsing

    /// <summary>
    /// An offset array with every kind missing (-1).
    /// </summary>
    static int[] Filled()
    {
        var at = new int[BindlessTable.ArrayCount];
        Array.Fill(at, -1);
        return at;
    }

    /// <summary>
    /// The layout of the MSL's argument buffer struct (the first <c>spvDescriptorSetBuffer</c> struct's members, in order).
    /// </summary>
    public static MetalTableLayout Parse(string msl)
    {
        var layout = new MetalTableLayout();

        // The table's set is the parameter moved to [[buffer(TableBinding)]]; programs with other sets carry their structs too
        // (the terrain has sets 0 and 2), and the first struct in the file is not the table's.
        var parameter = Regex.Match(
            msl, @"constant\s+spvDescriptorSetBuffer(?<set>\d+)&[^,\n]*\[\[buffer\(" + MslTranslator.TableBinding + @"\)\]\]");
        if (!parameter.Success) return layout;
        var buffer = Regex.Match(msl, @"struct\s+spvDescriptorSetBuffer" + parameter.Groups["set"].Value + @"\s*\{(?<body>[^}]*)\}");
        if (!buffer.Success) return layout;
        int at = 0;
        const string memberPattern = @"array<[^,]+(?:<[^>]*>)?,\s*(?<count>\d+)>\s+\w+\s+\[\[id\((?<id>\d+)\)\]\]";
        foreach (Match member in Regex.Matches(buffer.Groups["body"].Value, memberPattern))
        {
            int count = int.Parse(member.Groups["count"].Value);
            if (MetalShaderLayout.TableKindOf(uint.Parse(member.Groups["id"].Value)) is var (kind, sampler))
            {
                if (sampler) layout._samplerAt[kind] = at;
                else layout._textureAt[kind] = at;
            }

            at += count;
        }

        layout.Entries = at;
        layout._hash = layout.ComputeHash();
        return layout;
    }

    /// <inheritdoc/>
    public bool Equals(MetalTableLayout? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null || Entries != other.Entries || _hash != other._hash) return false;
        return _textureAt.AsSpan().SequenceEqual(other._textureAt)
            && _samplerAt.AsSpan().SequenceEqual(other._samplerAt);
    }

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is MetalTableLayout other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => _hash;

    /// <summary>
    /// Value hash over <see cref="Entries"/>, <see cref="_textureAt"/> and <see cref="_samplerAt"/>.
    /// </summary>
    int ComputeHash()
    {
        var hash = new HashCode();
        hash.Add(Entries);
        for (int k = 0; k < BindlessTable.ArrayCount; k++)
        {
            hash.Add(_textureAt[k]);
            hash.Add(_samplerAt[k]);
        }

        return hash.ToHashCode();
    }

    #endregion
}

/// <summary>
/// The engine's bindless table on Metal (docs/metal-backend.md, "The bindless table"): the bindless set is one Metal 3
/// tier-2 argument buffer per frame slot and per program layout (a stage's unused arrays are not in its layout, so the offsets
/// move). The entries are the textures' and samplers' <c>gpuResourceID</c>s; the float and shadow kinds carry a sampler per
/// entry, the integer kinds' fetches never read one. The journal contract is the Vulkan table's (<see cref="BindlessTable"/>):
/// a registration or update is visible in the frame that is open and in every frame that begins after it, and a freed index is
/// handed out again once the frames that could read it have finished. Render thread only.
/// </summary>
internal sealed unsafe class MetalBindlessTable : IGpuBindlessTable
{
    #region State

    /// <summary>
    /// Texture usages that can be written by a GPU pass and therefore need per-encoder <c>useResources:count:usage:</c> read declarations for
    /// Metal automatic pass-to-pass hazard tracking even when <see cref="_residencySet"/> handles virtual-memory residency.
    /// </summary>
    const TextureUse GpuWrittenUse = TextureUse.ColourTarget | TextureUse.DepthTarget | TextureUse.Storage;

    /// <summary>
    /// The backend: frame numbers and the shared buffers the slots are made of.
    /// </summary>
    readonly MetalContext _ctx;
    /// <summary>
    /// Per kind: the entries' texture ids.
    /// </summary>
    readonly ulong[][] _textures = new ulong[BindlessTable.ArrayCount][];
    /// <summary>
    /// Per kind: the entries' sampler ids (where the layout has them).
    /// </summary>
    readonly ulong[][] _samplers = new ulong[BindlessTable.ArrayCount][];
    /// <summary>
    /// Per kind: the entries' textures, told to the encoder as resident (<see cref="UseResources"/>).
    /// </summary>
    readonly MTLTexture?[][] _live = new MTLTexture?[BindlessTable.ArrayCount][];
    /// <summary>
    /// Per kind: whether the entry's backing texture can be GPU-written (<see cref="GpuWrittenUse"/>) and thus needs per-encoder hazard tracking.
    /// </summary>
    readonly bool[][] _hazard = new bool[BindlessTable.ArrayCount][];
    /// <summary>
    /// Per kind: the indices freed and past the frames in flight, handed out again first.
    /// </summary>
    readonly Stack<uint>[] _free = new Stack<uint>[BindlessTable.ArrayCount];
    /// <summary>
    /// Per kind: the next index never handed out.
    /// </summary>
    readonly uint[] _next = new uint[BindlessTable.ArrayCount];
    /// <summary>
    /// Freed indices with the frame they were freed in, waiting for the ring to pass.
    /// </summary>
    readonly List<(long Frame, BindlessKind Kind, uint Index)> _pendingFree = [];
    /// <summary>
    /// The argument buffers by program layout and frame slot.
    /// </summary>
    readonly Dictionary<(MetalTableLayout Layout, int Slot), Slot> _slots = [];

    /// <summary>
    /// Bumped when an entry changed (the slots refill from it).
    /// </summary>
    long _version;

    /// <summary>
    /// The distinct live textures' native handles, the first <see cref="_residentCount"/> of them, as of <see cref="_residentVersion"/>.
    /// </summary>
    nint[] _resident = new nint[256];
    /// <summary>
    /// How many of <see cref="_resident"/> are valid.
    /// </summary>
    int _residentCount;
    /// <summary>
    /// The <see cref="_version"/> <see cref="_resident"/> was gathered at; -1 before the first gather.
    /// </summary>
    long _residentVersion = -1;

    /// <summary>
    /// <see cref="GatherResident"/>'s set of the handles seen, kept with its capacity: made at each gather it was the Metal host's largest allocation
    /// (thousands of textures, large arrays, at every streamed texture's change).
    /// </summary>
    readonly HashSet<nint> _seen = [];

    /// <summary>
    /// Queue-attached macOS 15+ <c>MTLResidencySet</c> keeping bindless textures resident across all encoders; null on older macOS or when disabled
    /// via <c>MEITOU_METAL_RESIDENCY_SET=0</c>.
    /// </summary>
    readonly MetalResidencySet? _residencySet;

    /// <summary>
    /// Native <c>MTLTexture</c> pointers currently tracked in <see cref="_residencySet"/> until their retired release (<see cref="RemoveRetiredAllocations"/>).
    /// </summary>
    readonly HashSet<nint> _residentSet = [];

    /// <summary>
    /// True when <see cref="_residencySet"/> has uncommitted additions or removals.
    /// </summary>
    bool _residencyDirty;

    #endregion

    #region Construction

    /// <summary>
    /// One argument buffer: a shared buffer, its contents' address and size, and the entry version it was last filled at.
    /// </summary>
    sealed class Slot
    {
        /// <summary>
        /// The shared buffer.
        /// </summary>
        public MTLBuffer Buffer;
        /// <summary>
        /// Its contents' CPU address.
        /// </summary>
        public byte* Pointer;
        /// <summary>
        /// Its length in bytes.
        /// </summary>
        public ulong Size;
        /// <summary>
        /// The <see cref="_version"/> it was last filled at; -1 before the first fill.
        /// </summary>
        public long Version = -1;
    }

    /// <summary>
    /// An empty table sized to <see cref="MetalShaderLayout.TableCapacity"/>.
    /// </summary>
    public MetalBindlessTable(MetalContext ctx)
    {
        this._ctx = ctx;
        for (int k = 0; k < _free.Length; k++)
        {
            _free[k] = new Stack<uint>();
            _textures[k] = new ulong[MetalShaderLayout.TableCapacity[k]];
            _samplers[k] = new ulong[MetalShaderLayout.TableCapacity[k]];
            _live[k] = new MTLTexture?[MetalShaderLayout.TableCapacity[k]];
            _hazard[k] = new bool[MetalShaderLayout.TableCapacity[k]];
        }

        _residencySet = MetalResidencySet.TryCreate(ctx.Device, ctx.Queue, initialCapacity: 256, label: "Meitou bindless residency");
    }

    #endregion

    #region Properties

    /// <summary>
    /// Whether a queue-attached <c>MTLResidencySet</c> handles bindless texture residency (per-encoder <c>useResources:count:usage:</c> then
    /// declares only GPU-written hazard-tracked targets).
    /// </summary>
    internal bool UsesResidencySet => _residencySet is not null;

    /// <summary>
    /// Number of allocations currently committed in <see cref="_residencySet"/> (0 when using the per-encoder fallback).
    /// </summary>
    internal ulong ResidentAllocationCount => _residencySet?.AllocationCount ?? 0;

    /// <summary>
    /// Trace suffix reporting the residency set's committed allocation count, size, and GPU-written hazard count; empty on the per-encoder fallback.
    /// </summary>
    internal string ResidencySummary =>
        _residencySet is { } set ? $", residency {set.AllocationCount} ({set.AllocatedSize / 1048576} MB, {_residentCount} hz)" : "";

    /// <inheritdoc/>
    public uint[] Capacity => MetalShaderLayout.TableCapacity;

    /// <inheritdoc/>
    public int Registered
    {
        get
        {
            int n = 0;
            for (int i = 0; i < _next.Length; i++) n += (int)_next[i] - _free[i].Count;
            return n;
        }
    }

    /// <summary>
    /// The table is the argument buffer, not a set: the renderers bind it through <c>BindBindlessTable</c>.
    /// </summary>
    public int SetIndex => 0;

    #endregion

    #region Registration

    /// <inheritdoc/>
    public uint Register(BindlessKind kind, in SampledTexture texture)
    {
        int k = (int)kind;
        uint index = _free[k].Count > 0 ? _free[k].Pop()
            : _next[k] < Capacity[k] ? _next[k]++
            : throw new InvalidOperationException($"bindless {kind} array is full ({Capacity[k]})");
        Set(kind, index, texture);
        return index;
    }

    /// <inheritdoc/>
    public BindlessHandle Register(GpuTexture texture, GpuSampler sampler, bool shadow = false)
    {
        var kind = BindlessTable.KindFor(texture.Desc.Format, texture.Desc.Kind, shadow);
        return new BindlessHandle(kind, Register(kind, new SampledTexture(sampler, texture.View())));
    }

    #endregion

    #region Entries

    /// <inheritdoc/>
    public void Update(BindlessKind kind, uint index, in SampledTexture texture) => Set(kind, index, texture);

    /// <inheritdoc/>
    public void Update(BindlessHandle handle, in SampledTexture texture) => Update(handle.Kind, handle.Index, texture);

    /// <summary>
    /// Writes an entry: its texture's and sampler's resource ids (zero for a null texture), and bumps <see cref="_version"/>.
    /// </summary>
    void Set(BindlessKind kind, uint index, in SampledTexture texture)
    {
        int k = (int)kind;
        if (texture.IsNull)
        {
            _textures[k][index] = 0;
            _live[k][index] = null;
            _hazard[k][index] = false;
            if (MetalShaderLayout.HasSamplers(k)) _samplers[k][index] = 0;
        }
        else
        {
            var entry = _ctx.ViewEntry(texture.View);
            var image = entry.Image;
            _textures[k][index] = image.GpuResourceID._impl;
            _live[k][index] = image;
            _hazard[k][index] = (entry.Of.Desc.Use & GpuWrittenUse) != 0;
            if (MetalShaderLayout.HasSamplers(k)) _samplers[k][index] = _ctx.Samplers.Backend(texture.Sampler).GpuResourceID._impl;
            if (_residencySet is { } set)
            {
                nint parentPtr = entry.Of.Image.NativePtr;
                if (parentPtr != IntPtr.Zero && _residentSet.Add(parentPtr))
                {
                    set.AddAllocation(parentPtr);
                    _residencyDirty = true;
                }

                if (entry.OwnsImage && image.NativePtr != IntPtr.Zero && _residentSet.Add(image.NativePtr))
                {
                    set.AddAllocation(image.NativePtr);
                    _residencyDirty = true;
                }
            }
        }

        _version++;
    }

    /// <summary>
    /// Removes retired texture allocations from <see cref="_residencySet"/> and commits immediately before the caller disposes their Metal objects
    /// (called only after <see cref="MetalContext.FrameRingDepth"/> and command-buffer completion so in-flight frames never lose residency).
    /// </summary>
    internal void RemoveRetiredAllocations(ReadOnlySpan<nint> allocations)
    {
        if (_residencySet is not { } set || allocations.Length == 0) return;

        Span<nint> removed = allocations.Length <= 64 ? stackalloc nint[allocations.Length] : new nint[allocations.Length];
        int count = 0;
        for (int i = 0; i < allocations.Length; i++)
        {
            nint ptr = allocations[i];
            if (ptr != IntPtr.Zero && _residentSet.Remove(ptr)) removed[count++] = ptr;
        }

        if (count == 0) return;

        set.RemoveAllocations(removed[..count]);
        _residencyDirty = true;
        CommitResidency();
    }

    /// <summary>
    /// Commits any pending additions or removals to <see cref="_residencySet"/> before command buffers are submitted on the queue.
    /// </summary>
    internal void CommitResidency()
    {
        if (_residencySet is null || !_residencyDirty) return;

        _residencySet.Commit();
        _residencyDirty = false;
    }

    /// <summary>
    /// Drops the residency of every entry that holds one of <paramref name="images"/> (native texture pointers about to be released); the entry's
    /// resource id stays, as the frames already recorded may read it until its index is freed. An owner that releases a texture without freeing
    /// its index first (or frees it only when it next draws, as the motion meshes' depth is after a resize) would otherwise leave a pointer to
    /// freed memory in the list every encoder is told to keep resident.
    /// </summary>
    public void Forget(HashSet<nint> images)
    {
        bool changed = false;
        for (int k = 0; k < _live.Length; k++)
        {
            var live = _live[k];
            var hazard = _hazard[k];
            for (int i = 0; i < live.Length; i++)
            {
                if (live[i] is not { NativePtr: not 0 } image || !images.Contains(image.NativePtr)) continue;

                live[i] = null;
                hazard[i] = false;
                changed = true;
            }
        }

        if (changed) _version++;
    }

    /// <inheritdoc/>
    public void Free(BindlessKind kind, uint index) => _pendingFree.Add((_ctx.FrameNumber, kind, index));

    /// <inheritdoc/>
    public void Free(BindlessHandle handle) => Free(handle.Kind, handle.Index);

    #endregion

    #region Frames

    /// <inheritdoc/>
    public void BeginFrame(int slot)
    {
        // The frames that could have read an index freed when frame f was open are done once the ring wraps past it.
        for (int i = 0; i < _pendingFree.Count;)
        {
            var (frame, kind, index) = _pendingFree[i];
            if (frame + MetalContext.FrameRingDepth > _ctx.FrameNumber)
            {
                i++;
                continue;
            }

            _free[(int)kind].Push(index);
            Set(kind, index, default);
            _pendingFree.RemoveAt(i);
        }
    }

    /// <summary>
    /// Nothing to do: a slot's argument buffer refills when it is next asked for (<see cref="BufferFor"/>).
    /// </summary>
    public void EndFrame() { }

    #endregion

    #region Buffers

    /// <summary>
    /// The stage's argument buffer for this frame slot, refilled from the entries when one changed since the last fill; null
    /// when the stage's layout has no members (it never reads the table).
    /// </summary>
    public MTLBuffer? BufferFor(MetalTableLayout layout, int slot)
    {
        if (layout.IsEmpty) return null;
        if (!_slots.TryGetValue((layout, slot), out var made))
        {
            var shared = _ctx.NewSharedBuffer((ulong)layout.Entries * 8, $"bindless table {slot}");
            made = _slots[(layout, slot)] = new Slot { Buffer = shared.Buffer, Pointer = shared.Pointer, Size = shared.Size };
        }

        if (made.Version == _version) return made.Buffer;
        for (int k = 0; k < BindlessTable.ArrayCount; k++)
        {
            int at = layout.TextureAt(k);
            if (at >= 0) Copy(_textures[k], made.Pointer + at * 8);
            at = layout.SamplerAt(k);
            if (at >= 0) Copy(_samplers[k], made.Pointer + at * 8);
        }

        made.Version = _version;
        return made.Buffer;

        static void Copy(ulong[] entries, byte* to)
        {
            fixed (ulong* from = entries) Buffer.MemoryCopy(from, to, entries.Length * 8, entries.Length * 8);
        }
    }

    /// <summary>
    /// The entries' version: what a list compares to know whether its encoder has been told the current textures (<see cref="UseResources"/>).
    /// </summary>
    public long Version => _version;

    /// <summary>
    /// The current slice of distinct native texture handles that need per-encoder <c>useResources:count:usage:</c> declarations (only GPU-written
    /// hazard-tracked targets when <see cref="UsesResidencySet"/> is active; all live textures on the fallback), refreshing the cache if needed.
    /// </summary>
    internal ReadOnlySpan<nint> EncoderResources
    {
        get
        {
            if (_residentVersion != _version) GatherResident();
            return _resident.AsSpan(0, _residentCount);
        }
    }

    /// <summary>
    /// Tells the list's open encoder which bindless textures need per-encoder <c>useResources:count:usage:</c> declarations, in one call:
    /// GPU-written hazard-tracked targets alone when <see cref="_residencySet"/> handles residency, or all distinct live textures on the fallback.
    /// The list is gathered only when an entry changed.
    /// </summary>
    public void UseResources(MetalCommandList list)
    {
        var resources = EncoderResources;
        if (!resources.IsEmpty) list.UseResources(_resident, resources.Length);
    }

    /// <summary>
    /// Gathers the distinct live textures that need per-encoder <c>useResources:count:usage:</c> into <see cref="_resident"/> (only GPU-written
    /// targets when <see cref="UsesResidencySet"/> is active; all live textures on the fallback).
    /// </summary>
    void GatherResident()
    {
        _seen.Clear();
        _residentCount = 0;
        bool hazardOnly = UsesResidencySet;
        for (int k = 0; k < _live.Length; k++)
        {
            var live = _live[k];
            var hazard = _hazard[k];
            for (int i = 0; i < live.Length; i++)
            {
                if (hazardOnly && !hazard[i]) continue;
                if (live[i] is not { NativePtr: not 0 } image || !_seen.Add(image.NativePtr)) continue;

                if (_residentCount == _resident.Length) Array.Resize(ref _resident, _resident.Length * 2);
                _resident[_residentCount++] = image.NativePtr;
            }
        }

        _residentVersion = _version;
    }

    #endregion

    #region Lifetime

    /// <summary>
    /// Releases the residency set and argument buffers.
    /// </summary>
    public void Dispose()
    {
        _residencySet?.Dispose();
        _residentSet.Clear();
        _residencyDirty = false;
        foreach (var (_, made) in _slots) made.Buffer.Dispose();
        _slots.Clear();
    }

    #endregion
}
