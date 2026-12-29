using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Gpu.Shaders;
using Meitou.Game.Rendering.Profiling;

namespace Meitou.Tests.Rendering;

/// <summary>
/// Regression tests for <see cref="WorldTextureCache"/> bindless slot-pressure eviction, soft/hard headroom guards, and cooldown throttling.
/// Runs cross-platform against a small in-memory <see cref="IGpuBindlessTable"/> that mirrors deferred <c>FrameRingDepth</c> frees.
/// </summary>
public class WorldTextureCacheBindlessTests
{
    /// <summary>
    /// Stand-in bindless index returned when hard headroom prevents registering a new slot.
    /// </summary>
    const uint StandIn = 9999;

    /// <summary>
    /// Reaching soft headroom in <see cref="WorldTextureCache.Index"/> drops secondary <see cref="WorldTexture.IndexB"/> slots without unloading
    /// textures, and throttles repeat sweeps while within the 250 ms cooldown.
    /// </summary>
    [Fact]
    public void Index_soft_headroom_drops_secondary_entries_and_respects_cooldown()
    {
        // cap2D = 16 -> softFloor = 8, hardFloor = 12.
        long now = 10_000;
        var bindless = new FakeBindlessTable(16);
        using var cache = CreateCache(bindless, () => now);

        var held = new WorldTexture[4];
        for (int i = 0; i < held.Length; i++)
        {
            held[i] = cache.RegisterSolid($"t{i}", 255, 0, 0, 255);
            cache.Index(held[i].Number, 0f, StandIn);
            cache.Index(held[i].Number, -0.5f, StandIn);
        }

        Assert.Equal(8, bindless.RegisteredOf(BindlessKind.Texture2D));
        Assert.All(held, t => Assert.True(t.HasA && t.HasB));

        // First call at soft headroom triggers a secondary-slot sweep and still registers the new texture.
        var t4 = cache.RegisterSolid("t4", 0, 255, 0, 255);
        uint idx4 = cache.Index(t4.Number, 0f, StandIn);

        Assert.NotEqual(StandIn, idx4);
        Assert.True(t4.HasA);
        Assert.All(held, t => Assert.True(t.HasA && !t.HasB && t.State == WorldTexture.Residency.Resident));
        Assert.Equal(4, bindless.PendingFreeCount);
        Assert.Equal(0, cache.Unloads);

        // Within the 250 ms cooldown: giving held[0] a second bias and indexing another texture must not re-sweep.
        now += 50;
        cache.Index(held[0].Number, 0.25f, StandIn);
        Assert.True(held[0].HasB);

        var t5 = cache.RegisterSolid("t5", 0, 0, 255, 255);
        cache.Index(t5.Number, 0f, StandIn);
        Assert.True(held[0].HasB);

        // Once the 250 ms cooldown passes, the next soft-headroom lookup sweeps secondary slots again.
        now += 250;
        var t6 = cache.RegisterSolid("t6", 255, 255, 0, 255);
        cache.Index(t6.Number, 0f, StandIn);
        Assert.False(held[0].HasB);
        Assert.True(held[0].HasA);
    }

    /// <summary>
    /// At hard headroom, <see cref="WorldTextureCache.Index"/> reuses an existing <see cref="WorldTexture.IndexA"/> slot or returns
    /// <c>standIn</c> without throwing, emergency-evicts only idle textures (protecting textures used in the current frame burst), throttles repeat
    /// emergency trims, and resumes normal registration after freed slots drain.
    /// </summary>
    [Fact]
    public void Index_hard_headroom_falls_back_protects_current_frame_and_respects_cooldown()
    {
        // cap2D = 16 -> softFloor = 8, hardFloor = 12.
        long now = 10_000;
        var bindless = new FakeBindlessTable(16);
        using var cache = CreateCache(bindless, () => now);

        var oldTextures = new WorldTexture[6];
        for (int i = 0; i < oldTextures.Length; i++)
        {
            oldTextures[i] = cache.RegisterSolid($"old{i}", 10, 20, 30, 255);
            cache.Index(oldTextures[i].Number, 0f, StandIn);
        }

        // Advance past EmergencyMinIdleMs (100 ms) and create a fresh current-frame burst reaching hardFloor (12).
        now = 10_500;
        var freshTextures = new WorldTexture[6];
        for (int i = 0; i < freshTextures.Length; i++)
        {
            freshTextures[i] = cache.RegisterSolid($"fresh{i}", 40, 50, 60, 255);
            cache.Index(freshTextures[i].Number, 0f, StandIn);
        }

        Assert.Equal(12, bindless.RegisteredOf(BindlessKind.Texture2D));

        // A new LOD bias on a texture that already has IndexA reuses IndexA without throwing or trimming.
        uint reused = cache.Index(freshTextures[0].Number, -0.5f, StandIn);
        Assert.Equal(freshTextures[0].IndexA, reused);
        Assert.Equal(12, bindless.RegisteredOf(BindlessKind.Texture2D));
        Assert.Equal(0, cache.Unloads);

        // A texture with no slot yet falls back to standIn, unloads only the idle textures, and keeps the current-frame burst resident.
        var incoming = cache.RegisterSolid("incoming", 200, 200, 200, 255);
        uint fallback = cache.Index(incoming.Number, 0f, StandIn);

        Assert.Equal(StandIn, fallback);
        Assert.False(incoming.HasA);
        Assert.Equal(WorldTexture.Residency.Resident, incoming.State);
        Assert.Equal(6, cache.Unloads);
        Assert.All(oldTextures, t => Assert.Equal(WorldTexture.Residency.Unloaded, t.State));
        Assert.All(freshTextures, t => Assert.Equal(WorldTexture.Residency.Resident, t.State));

        // Even once freshTextures age past 100 ms, the 250 ms emergency-trim cooldown prevents wiping them while freed slots drain.
        now = 10_650;
        Assert.Equal(StandIn, cache.Index(incoming.Number, 0f, StandIn));
        Assert.Equal(6, cache.Unloads);
        Assert.All(freshTextures, t => Assert.Equal(WorldTexture.Residency.Resident, t.State));

        // Advancing FrameRingDepth frames drains pending frees so the incoming texture can register normally.
        bindless.AdvanceFrames(3);
        Assert.Equal(6, bindless.RegisteredOf(BindlessKind.Texture2D));

        uint registered = cache.Index(incoming.Number, 0f, StandIn);
        Assert.NotEqual(StandIn, registered);
        Assert.True(incoming.HasA);
    }

    /// <summary>
    /// <see cref="WorldTextureCache.Trim"/> triggers proactive slot-pressure eviction at 75% <see cref="BindlessKind.Texture2D"/> occupancy,
    /// dropping secondary <see cref="WorldTexture.IndexB"/> entries first and then unloading LRU textures idle past
    /// <see cref="WorldTextureCache.PressureIdleSeconds"/> down to 60%, stopping once below the threshold.
    /// </summary>
    [Fact]
    public void Trim_slot_pressure_evicts_secondary_slots_first_then_lru_down_to_low_water()
    {
        // cap2D = 320 -> Trim triggers at 75% (240) down to 60% (192), below Index()'s softFloor (256).
        long now = 10_000;
        var bindless = new FakeBindlessTable(320);
        using var cache = CreateCache(bindless, () => now);
        cache.HighWaterMb = double.PositiveInfinity;
        cache.IdleSeconds = 60;
        cache.PressureIdleSeconds = 5;

        var textures = new WorldTexture[238];
        for (int i = 0; i < textures.Length; i++)
        {
            textures[i] = cache.RegisterSolid($"tex{i}", 128, 128, 128, 255);
            cache.Index(textures[i].Number, 0f, StandIn);
        }

        // Give two active textures a second LOD bias to reach exactly 240/320 (75%).
        cache.Index(textures[200].Number, -0.5f, StandIn);
        cache.Index(textures[201].Number, -0.5f, StandIn);
        Assert.Equal(240, bindless.RegisteredOf(BindlessKind.Texture2D));
        Assert.True(textures[200].HasB && textures[201].HasB);

        // Age 0..59 past PressureIdleSeconds (5 s) while keeping 60..237 recent; oldest 0..45 should be evicted (238 -> 192).
        now = 20_000;
        for (int i = 0; i < 60; i++) textures[i].LastUsed = 10_000 + i;
        for (int i = 60; i < textures.Length; i++) textures[i].LastUsed = 19_000;

        cache.Trim();

        // Secondary entries on active textures were reclaimed without unloading them.
        Assert.False(textures[200].HasB);
        Assert.False(textures[201].HasB);
        Assert.Equal(WorldTexture.Residency.Resident, textures[200].State);
        Assert.Equal(WorldTexture.Residency.Resident, textures[201].State);

        // Exactly 46 oldest textures unloaded (240 - 2 secondary - 46 = 192 == 60% low water).
        Assert.Equal(46, cache.Unloads);
        for (int i = 0; i < 46; i++) Assert.Equal(WorldTexture.Residency.Unloaded, textures[i].State);
        for (int i = 46; i < textures.Length; i++) Assert.Equal(WorldTexture.Residency.Resident, textures[i].State);

        // Once freed slots drain below 75%, a subsequent Trim does not evict remaining textures still under IdleSeconds.
        bindless.AdvanceFrames(3);
        Assert.Equal(192, bindless.RegisteredOf(BindlessKind.Texture2D));
        now = 30_000;
        cache.Trim();
        Assert.Equal(46, cache.Unloads);
    }

    /// <summary>
    /// Creates a <see cref="WorldTextureCache"/> backed by <paramref name="bindless"/> and deterministic millisecond <paramref name="clock"/>.
    /// </summary>
    static WorldTextureCache CreateCache(FakeBindlessTable bindless, Func<long> clock) =>
        new(new FakeGpuContext(bindless), null!, "test textures") { Clock = clock };

    /// <summary>
    /// Minimal <see cref="IGpuBindlessTable"/> mirroring <c>BindlessTable</c> / <c>MetalBindlessTable</c>: deferred frees wait
    /// <see cref="FrameRingDepth"/> frames before returning to the free stack, so <see cref="RegisteredOf"/> stays elevated until frames advance.
    /// </summary>
    sealed class FakeBindlessTable : IGpuBindlessTable
    {
        /// <summary>
        /// Deferred-free ring depth matching the real backends.
        /// </summary>
        const int FrameRingDepth = 3;

        /// <summary>
        /// Next never-issued index per kind.
        /// </summary>
        readonly uint[] _next = new uint[BindlessTable.ArrayCount];

        /// <summary>
        /// Recycled indices per kind.
        /// </summary>
        readonly Stack<uint>[] _free = new Stack<uint>[BindlessTable.ArrayCount];

        /// <summary>
        /// Freed indices waiting for <see cref="FrameRingDepth"/> frames to pass.
        /// </summary>
        readonly List<(long Frame, BindlessKind Kind, uint Index)> _pendingFree = [];

        /// <summary>
        /// Monotonic frame counter incremented by <see cref="AdvanceFrames"/>.
        /// </summary>
        long _frame;

        /// <summary>
        /// Initializes a table with <paramref name="texture2DCapacity"/> 2D slots and small capacities for other kinds.
        /// </summary>
        public FakeBindlessTable(uint texture2DCapacity)
        {
            Capacity = [texture2DCapacity, 16, 16, 16, 16, 16, 16];
            for (int k = 0; k < _free.Length; k++) _free[k] = new Stack<uint>();
        }

        /// <inheritdoc/>
        public uint[] Capacity { get; }

        /// <inheritdoc/>
        public int Registered
        {
            get
            {
                int total = 0;
                for (int k = 0; k < _next.Length; k++) total += RegisteredOf((BindlessKind)k);
                return total;
            }
        }

        /// <summary>
        /// Number of freed indices still waiting in the in-flight ring.
        /// </summary>
        public int PendingFreeCount => _pendingFree.Count;

        /// <inheritdoc/>
        public int SetIndex => 0;

        /// <inheritdoc/>
        public int RegisteredOf(BindlessKind kind) => (int)_next[(int)kind] - _free[(int)kind].Count;

        /// <inheritdoc/>
        public uint Register(BindlessKind kind, in SampledTexture texture)
        {
            int k = (int)kind;
            return _free[k].Count > 0 ? _free[k].Pop()
                : _next[k] < Capacity[k] ? _next[k]++
                : throw new InvalidOperationException($"bindless {kind} array is full ({Capacity[k]})");
        }

        /// <inheritdoc/>
        public BindlessHandle Register(GpuTexture texture, GpuSampler sampler, bool shadow = false) =>
            new(BindlessKind.Texture2D, Register(BindlessKind.Texture2D, new SampledTexture(sampler, texture.View())));

        /// <inheritdoc/>
        public void Update(BindlessKind kind, uint index, in SampledTexture texture) { }

        /// <inheritdoc/>
        public void Update(BindlessHandle handle, in SampledTexture texture) { }

        /// <inheritdoc/>
        public void Free(BindlessKind kind, uint index) => _pendingFree.Add((_frame, kind, index));

        /// <inheritdoc/>
        public void Free(BindlessHandle handle) => Free(handle.Kind, handle.Index);

        /// <inheritdoc/>
        public void BeginFrame(int slot)
        {
            for (int i = 0; i < _pendingFree.Count;)
            {
                var (frame, kind, index) = _pendingFree[i];
                if (frame + FrameRingDepth > _frame)
                {
                    i++;
                    continue;
                }

                _free[(int)kind].Push(index);
                _pendingFree.RemoveAt(i);
            }
        }

        /// <inheritdoc/>
        public void EndFrame() { }

        /// <inheritdoc/>
        public void Dispose() { }

        /// <summary>
        /// Advances <paramref name="frames"/> frames and drains matured pending frees.
        /// </summary>
        public void AdvanceFrames(int frames)
        {
            for (int i = 0; i < frames; i++)
            {
                _frame++;
                BeginFrame((int)(_frame % FrameRingDepth));
            }
        }
    }

    /// <summary>
    /// Minimal <see cref="IGpuSamplers"/> assigning unique sampler indices per description.
    /// </summary>
    sealed class FakeSamplers : IGpuSamplers
    {
        /// <summary>
        /// Cached sampler indices by description.
        /// </summary>
        readonly Dictionary<SamplerDesc, int> _samplers = [];

        /// <inheritdoc/>
        public int MaxAnisotropy { get; set; } = 16;

        /// <inheritdoc/>
        public int Generation => 0;

        /// <inheritdoc/>
        public GpuSampler Get(in SamplerDesc desc)
        {
            if (!_samplers.TryGetValue(desc, out int id)) _samplers[desc] = id = _samplers.Count + 1;
            return new GpuSampler(id, desc);
        }
    }

    /// <summary>
    /// Minimal <see cref="IGpuUploads"/> whose batches accept writes and mip-generation calls as no-ops.
    /// </summary>
    sealed class FakeUploads(FakeGpuContext gpu) : IGpuUploads
    {
        /// <inheritdoc/>
        public IGpuUploadBatch Begin() => new FakeUploadBatch(gpu);
    }

    /// <summary>
    /// No-op upload batch backed by <see cref="FakeCommandList"/>.
    /// </summary>
    sealed class FakeUploadBatch(FakeGpuContext gpu) : IGpuUploadBatch
    {
        /// <inheritdoc/>
        public IGpuCommandList Commands { get; } = new FakeCommandList(gpu);

        /// <inheritdoc/>
        public GpuTexture Create(TextureDesc desc) => gpu.CreateTexture(desc);

        /// <inheritdoc/>
        public void Write(GpuTexture target, int level, int layer, in PixelRect region, ReadOnlySpan<byte> data) { }

        /// <inheritdoc/>
        public void Write(DeviceBuffer target, ulong offset, ReadOnlySpan<byte> data) { }

        /// <inheritdoc/>
        public void Dispose() { }
    }

    /// <summary>
    /// Minimal <see cref="IGpuFrame"/> exposing only <see cref="PreFrame"/> for <see cref="WorldTextureCache.RegisterSolid"/>.
    /// </summary>
    sealed class FakeFrame(FakeGpuContext gpu) : IGpuFrame
    {
        /// <inheritdoc/>
        public long Number => 0;
        /// <inheritdoc/>
        public int Slot => 0;
        /// <inheritdoc/>
        public bool Open => true;
        /// <inheritdoc/>
        public IGpuCommandList Commands { get; } = new FakeCommandList(gpu);
        /// <inheritdoc/>
        public IGpuCommandList PreFrame { get; } = new FakeCommandList(gpu);
        /// <inheritdoc/>
        public ResourceStates States => throw new NotSupportedException();
        /// <inheritdoc/>
        public GpuStats Stats => throw new NotSupportedException();
        /// <inheritdoc/>
        public Transient WriteConstants(ReadOnlySpan<byte> data, ulong alignment = 16) => throw new NotSupportedException();
        /// <inheritdoc/>
        public Transient AllocateConstants(ulong size, ulong alignment = 16) => throw new NotSupportedException();
        /// <inheritdoc/>
        public IGpuTimestamps Timestamps => throw new NotSupportedException();
    }

    /// <summary>
    /// Minimal <see cref="IGpuCommandList"/> supporting only <see cref="CreateTexture"/> and <see cref="GenerateMips"/>.
    /// </summary>
    sealed class FakeCommandList(FakeGpuContext gpu) : IGpuCommandList
    {
        /// <inheritdoc/>
        public long Epoch => 0;
        /// <inheritdoc/>
        public object? BoundProgram { get; set; }
        /// <inheritdoc/>
        public GpuTexture CreateTexture(TextureDesc desc) => gpu.CreateTexture(desc);
        /// <inheritdoc/>
        public void GenerateMips(GpuTexture t) { }
        /// <inheritdoc/>
        public void Invalidate() { }
        /// <inheritdoc/>
        public void BeginRendering(in RenderingDesc d, bool secondaries = false) => throw new NotSupportedException();
        /// <inheritdoc/>
        public void EndRendering() => throw new NotSupportedException();
        /// <inheritdoc/>
        public void ClearDepth(float value, PixelRect rect) => throw new NotSupportedException();
        /// <inheritdoc/>
        public void Clear(bool colour, ClearColour colourValue, bool depth, float depthValue, PixelRect rect) => throw new NotSupportedException();
        /// <inheritdoc/>
        public void BindPipeline(GpuPipeline pipeline) => throw new NotSupportedException();
        /// <inheritdoc/>
        public void BindPipeline(GpuComputePipeline pipeline) => throw new NotSupportedException();
        /// <inheritdoc/>
        public void SetViewport(in PixelViewport v) => throw new NotSupportedException();
        /// <inheritdoc/>
        public void SetScissor(in PixelRect r) => throw new NotSupportedException();
        /// <inheritdoc/>
        public void SetRaster(CullMode cull, FrontFaceDirection front) => throw new NotSupportedException();
        /// <inheritdoc/>
        public void SetFrontFace(FrontFaceDirection front) => throw new NotSupportedException();
        /// <inheritdoc/>
        public void SetDepth(bool test, bool write, DepthFunction op) => throw new NotSupportedException();
        /// <inheritdoc/>
        public void SetDepthBias(bool enable, float constant, float slope) => throw new NotSupportedException();
        /// <inheritdoc/>
        public void BindVertexBuffers(uint first, ReadOnlySpan<GpuBufferBinding> bindings) => throw new NotSupportedException();
        /// <inheritdoc/>
        public void BindIndexBuffer(GpuBufferBinding binding, IndexKind type) => throw new NotSupportedException();
        /// <inheritdoc/>
        public void BindProgramResources(GpuProgram program, uint set, ReadOnlySpan<GpuBinding> bindings) => throw new NotSupportedException();
        /// <inheritdoc/>
        public void BindSets(GpuProgram program, uint first, ReadOnlySpan<GpuSet> sets, ReadOnlySpan<uint> dynamicOffsets,
            GpuBindPoint point = GpuBindPoint.Graphics) => throw new NotSupportedException();
        /// <inheritdoc/>
        public void BindBindlessTable(GpuProgram program, uint set, GpuBindPoint point = GpuBindPoint.Graphics) => throw new NotSupportedException();
        /// <inheritdoc/>
        public void PushConstants<T>(GpuProgram program, GpuStage stages, in T value, uint offset = 0) where T : unmanaged =>
            throw new NotSupportedException();
        /// <inheritdoc/>
        public void Timestamp(IGpuTimestamps arena, in QuerySlot slot, GpuStage stage = GpuStage.All) => throw new NotSupportedException();
        /// <inheritdoc/>
        public void Draw(uint vertices, uint instances = 1, uint firstVertex = 0, uint firstInstance = 0) => throw new NotSupportedException();
        /// <inheritdoc/>
        public void DrawIndexed(uint indices, uint instances = 1, uint firstIndex = 0, int vertexOffset = 0, uint firstInstance = 0) =>
            throw new NotSupportedException();
        /// <inheritdoc/>
        public void DrawIndexedIndirect(GpuBuffer args, ulong offset, uint count, uint stride = 20) => throw new NotSupportedException();
        /// <inheritdoc/>
        public void DrawIndexedIndirectCount(GpuBuffer args, ulong offset, GpuBuffer count, ulong countOffset, uint maxCount, uint stride = 20) =>
            throw new NotSupportedException();
        /// <inheritdoc/>
        public void DrawIndirectCount(GpuBuffer args, ulong offset, GpuBuffer countBuffer, ulong countOffset, uint maxCount, uint stride = 16) =>
            throw new NotSupportedException();
        /// <inheritdoc/>
        public void Dispatch(uint x, uint y = 1, uint z = 1) => throw new NotSupportedException();
        /// <inheritdoc/>
        public void FillBuffer(GpuBuffer b, ulong offset, ulong size, uint value) => throw new NotSupportedException();
        /// <inheritdoc/>
        public void CopyBuffer(GpuBuffer src, GpuBuffer dst, in GpuBufferCopy region) => throw new NotSupportedException();
        /// <inheritdoc/>
        public void CopyBufferToImage(GpuBuffer src, ulong offset, GpuTexture dst, int level, int layer) => throw new NotSupportedException();
        /// <inheritdoc/>
        public void CopyTextureToBuffer(GpuTexture src, int level, int layer, in PixelRect region, GpuBuffer dst, ulong offset) =>
            throw new NotSupportedException();
        /// <inheritdoc/>
        public void Resolve(GpuTexture src, GpuTexture dst) => throw new NotSupportedException();
        /// <inheritdoc/>
        public void Blit(GpuTexture src, GpuTexture dst, TextureMinFilter filter) => throw new NotSupportedException();
        /// <inheritdoc/>
        public void BlitLevel(GpuTexture texture, int srcLevel, int dstLevel, TextureMinFilter filter) => throw new NotSupportedException();
        /// <inheritdoc/>
        public void Barrier(ReadOnlySpan<GpuDependency> dependencies) => throw new NotSupportedException();
        /// <inheritdoc/>
        public void Order() => throw new NotSupportedException();
        /// <inheritdoc/>
        public void BeginLabel(string name) => throw new NotSupportedException();
        /// <inheritdoc/>
        public void EndLabel() => throw new NotSupportedException();
    }

    /// <summary>
    /// Minimal <see cref="IGpuContext"/> wiring <see cref="Bindless"/>, <see cref="Samplers"/>, <see cref="Uploads"/>, <see cref="Frame"/>,
    /// texture handles, and texture views for <see cref="WorldTextureCache"/> unit tests.
    /// </summary>
    sealed class FakeGpuContext : IGpuContext
    {
        /// <summary>
        /// Next texture handle index.
        /// </summary>
        int _nextTexture;

        /// <summary>
        /// Next view handle index.
        /// </summary>
        int _nextView;

        /// <summary>
        /// Creates a fake GPU context using <paramref name="bindless"/>.
        /// </summary>
        public FakeGpuContext(IGpuBindlessTable bindless)
        {
            Bindless = bindless;
            Frame = new FakeFrame(this);
            Uploads = new FakeUploads(this);
        }

        /// <inheritdoc/>
        public IGpuFrame Frame { get; }
        /// <inheritdoc/>
        public IGpuSamplers Samplers { get; } = new FakeSamplers();
        /// <inheritdoc/>
        public IGpuUploads Uploads { get; }
        /// <inheritdoc/>
        public IGpuBindlessTable Bindless { get; }
        /// <inheritdoc/>
        public GpuTexture CreateTexture(TextureDesc desc) => new(this, desc, ++_nextTexture);
        /// <inheritdoc/>
        public GpuView View(GpuTexture texture, int baseLevel, int levels, int baseLayer, int layers, GpuViewType type, GpuSwizzle swizzle) =>
            new(++_nextView);
        /// <inheritdoc/>
        public void ReleaseTexture(GpuTexture texture) { }
        /// <inheritdoc/>
        public void EnsureFrame() { }
        /// <inheritdoc/>
        public int FramesInFlight => 3;
        /// <inheritdoc/>
        public ulong VideoMemoryBudget => 0;
        /// <inheritdoc/>
        public bool IsIntegrated => false;
        /// <inheritdoc/>
        public float LodBias { get; set; }
        /// <inheritdoc/>
        public GpuBuffer CreateBuffer(ulong size, BufferUse use, string name) => throw new NotSupportedException();
        /// <inheritdoc/>
        public void ReleaseBuffer(GpuBuffer buffer) => throw new NotSupportedException();
        /// <inheritdoc/>
        public IGpuPipelines Pipelines => throw new NotSupportedException();
        /// <inheritdoc/>
        public IGpuShaders Shaders => throw new NotSupportedException();
        /// <inheritdoc/>
        public SampledTexture Dummy(SamplerInfo sampler) => throw new NotSupportedException();
        /// <inheritdoc/>
        public uint StandIn2D => StandIn;
        /// <inheritdoc/>
        public GpuBuffer DummyVertex => throw new NotSupportedException();
        /// <inheritdoc/>
        public bool ConstantVertexAttributes => true;
        /// <inheritdoc/>
        public bool RenderTargetsBottomUp => false;
        /// <inheritdoc/>
        public GpuBuffer DummyVertexArray(ScalarKind kind) => throw new NotSupportedException();
        /// <inheritdoc/>
        public FrameGlobals Globals => throw new NotSupportedException();
        /// <inheritdoc/>
        public ulong UniformBufferAlign => 256;
        /// <inheritdoc/>
        public bool HasRayQuery => false;
        /// <inheritdoc/>
        public bool HasTessellation => false;
        /// <inheritdoc/>
        public int MaxSampleCount => 1;
        /// <inheritdoc/>
        public void DeferDelete(Action release) => release();
        /// <inheritdoc/>
        public void Finish() { }
        /// <inheritdoc/>
        public IGpuReadback CreateReadback(ulong size, string name) => throw new NotSupportedException();
        /// <inheritdoc/>
        public bool FrameCompleted(long frame) => true;
        /// <inheritdoc/>
        public GpuSet CreateSet(GpuSetLayout layout, ReadOnlySpan<GpuBinding> bindings) => throw new NotSupportedException();
        /// <inheritdoc/>
        public IGpuCommandList BeginGuest(string label) => throw new NotSupportedException();
        /// <inheritdoc/>
        public void BeginHostPass(IGpuCommandList cmd, PassTargets targets, DrawState state) => throw new NotSupportedException();
        /// <inheritdoc/>
        public void BeginHostPassParallel(IGpuCommandList cmd, PassTargets targets, DrawState state, int stage) => throw new NotSupportedException();
        /// <inheritdoc/>
        public void SetPassViewport(PixelViewport viewport, PixelRect? scissor = null) => throw new NotSupportedException();
        /// <inheritdoc/>
        public void SetPassStage(int stage) => throw new NotSupportedException();
        /// <inheritdoc/>
        public void ClearDepth(IGpuCommandList host, float value, PixelRect rect) => throw new NotSupportedException();
        /// <inheritdoc/>
        public void EndHostPassParallel(IGpuCommandList cmd) => throw new NotSupportedException();
        /// <inheritdoc/>
        public void EndHostPass(IGpuCommandList cmd) => throw new NotSupportedException();
        /// <inheritdoc/>
        public bool DepthClamp => false;
        /// <inheritdoc/>
        public bool RecordsSecondaries => false;
        /// <inheritdoc/>
        public void EndGuest(IGpuCommandList cmd) => throw new NotSupportedException();
        /// <inheritdoc/>
        public IGpuCommandList BeginNative(string label) => throw new NotSupportedException();
        /// <inheritdoc/>
        public void EndNative(IGpuCommandList cmd) => throw new NotSupportedException();
        /// <inheritdoc/>
        public bool PassOpen => false;
        /// <inheritdoc/>
        public PassTargets CurrentTargets() => throw new NotSupportedException();
        /// <inheritdoc/>
        public DrawState CurrentState() => throw new NotSupportedException();
        /// <inheritdoc/>
        public void Interleave(Action<IGpuCommandList> record) => throw new NotSupportedException();
        /// <inheritdoc/>
        public void Record(string label, RecordJob job) => throw new NotSupportedException();
        /// <inheritdoc/>
        public GpuSet AllocateConstantSet(GpuSetLayout layout, GpuBuffer buffer, ulong size) => throw new NotSupportedException();
    }
}
