using System.Runtime.InteropServices;
using Meitou.Game.Rendering.Gpu;

namespace Meitou.Game.Rendering.Terrain;

/// <summary>
/// GPU visibility feedback for terrain near-tier promotion: a 1 KB storage buffer (<c>uint need[256]</c>) written via <c>atomicMax</c> by 1 in
/// 256 pixels of the main-view terrain resolve pass (progressively jittered so 16 frames cover a 4×4 grid across the screen), then copied into a
/// non-blocking ring of host-readable buffers so <see cref="TerrainTextures"/> promotes only layers that are actually visible at high mip demand.
/// </summary>
sealed class TerrainFeedback : IDisposable
{
    /// <summary>
    /// Number of far-array pair slots tracked (matches <c>TerrainTextures.MaxFarLayers</c>).
    /// </summary>
    public const int Slots = 256;

    /// <summary>
    /// Byte size of the feedback buffer (<see cref="Slots"/> 32-bit unsigned words).
    /// </summary>
    public const ulong Bytes = Slots * sizeof(uint);

    /// <summary>
    /// Readback ring depth (covers frames in flight without blocking).
    /// </summary>
    const int ReadbackSlots = 4;

    /// <summary>
    /// GPU context owning the storage and readback buffers.
    /// </summary>
    readonly IGpuContext _gpu;

    /// <summary>
    /// Device-local storage buffer cleared before the main-view resolve pass and copied after it.
    /// </summary>
    readonly DeviceBuffer _buffer;

    /// <summary>
    /// Ring of host-readable readback buffers populated asynchronously after each resolve pass.
    /// </summary>
    readonly IGpuReadback?[] _readbacks = new IGpuReadback?[ReadbackSlots];

    /// <summary>
    /// Frame number recorded into each readback slot (0 when idle or already polled).
    /// </summary>
    readonly long[] _readbackFrame = new long[ReadbackSlots];

    /// <summary>
    /// Next readback slot to copy into.
    /// </summary>
    int _nextReadback;

    /// <summary>
    /// Frame counter driving the 16×16 progressive Morton jitter seed.
    /// </summary>
    uint _seed;

    /// <summary>
    /// Allocates the 1 KB storage buffer on <paramref name="gpu"/> (always allocated so set 2 binding 1 stays valid even when feedback is inactive).
    /// </summary>
    public TerrainFeedback(IGpuContext gpu)
    {
        _gpu = gpu;
        _buffer = DeviceBuffer.Create(gpu, Bytes, BufferUse.Storage | BufferUse.TransferSrc | BufferUse.TransferDst | BufferUse.GpuOnly,
            "terrain feedback");
    }

    /// <summary>
    /// Whether the backend supports fragment-stage storage writes and atomics for visibility feedback.
    /// </summary>
    public bool Enabled => _gpu.HasFragmentStoresAndAtomics;

    /// <summary>
    /// Handle of the storage buffer bound at set 2, binding 1.
    /// </summary>
    public GpuBuffer Buffer => _buffer.Handle;

    /// <summary>
    /// Encoded progressive 16×16 jitter seed for <c>uCliffExtra.w</c> (0 when disabled; <c>1 + fx + fy * 16</c> otherwise so 4 frames cover 8×8,
    /// 16 frames cover 4×4, and 256 frames cover every pixel).
    /// </summary>
    public float NextSeed()
    {
        if (!Enabled) return 0f;

        uint s = _seed++ & 255u;
        uint fx = ((s & 1u) << 3) | ((s & 4u) << 0) | ((s & 16u) >> 3) | ((s & 64u) >> 6);
        uint fy = ((s & 2u) << 2) | ((s & 8u) >> 1) | ((s & 32u) >> 4) | ((s & 128u) >> 7);
        return 1f + fx + fy * 16u;
    }

    /// <summary>
    /// Clears the feedback buffer to zero before the main-view terrain resolve pass begins rendering.
    /// </summary>
    public void RecordClear(IGpuCommandList cmd)
    {
        if (!Enabled) return;

        cmd.FillBuffer(_buffer.Handle, 0, Bytes, 0);
        cmd.Barrier([new GpuDependency(Access.TransferDst, Access.StorageRead | Access.StorageWrite)]);
    }

    /// <summary>
    /// Copies the feedback buffer into the next ring readback slot after the resolve pass finishes (caller orders fragment writes before transfer).
    /// </summary>
    public void RecordCopy(IGpuCommandList cmd)
    {
        if (!Enabled) return;

        int slot = _nextReadback;
        var rb = _readbacks[slot] ??= _gpu.CreateReadback(Bytes, $"terrain feedback {slot}");
        cmd.CopyBuffer(_buffer.Handle, rb.Handle, new GpuBufferCopy(0, 0, Bytes));
        _readbackFrame[slot] = _gpu.Frame.Number;
        _nextReadback = (slot + 1) % ReadbackSlots;
    }

    /// <summary>
    /// Delivers every completed readback frame's per-pair LOD demand to <paramref name="textures"/> without blocking.
    /// </summary>
    public void Poll(TerrainTextures? textures)
    {
        if (!Enabled) return;

        for (int i = 0; i < ReadbackSlots; i++)
        {
            long frame = _readbackFrame[i];
            var rb = _readbacks[i];
            if (frame == 0 || rb is null || !_gpu.FrameCompleted(frame)) continue;

            _readbackFrame[i] = 0;
            if (textures is null) continue;

            var values = MemoryMarshal.Cast<byte, uint>(rb.Read(0, Bytes));
            textures.ApplyGpuFeedback(values);
        }
    }

    /// <summary>
    /// Releases the storage buffer and all allocated readback buffers.
    /// </summary>
    public void Dispose()
    {
        _buffer.Dispose();
        for (int i = 0; i < ReadbackSlots; i++)
        {
            _readbacks[i]?.Dispose();
            _readbacks[i] = null;
        }
    }
}
