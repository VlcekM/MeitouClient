using System.Runtime.InteropServices;

namespace Meitou.Game.Rendering.Gpu;

/// <summary>
/// A GPU feedback buffer of <c>uint</c> words that fragment shaders raise with <c>atomicMax</c> on a jittered 1 in 256 pixels, cleared before the
/// pass that writes it and copied after it into a ring of host-readable buffers read back without blocking (terrain and texture mip feedback).
/// </summary>
sealed class FeedbackReadback : IDisposable
{
    /// <summary>
    /// Readback ring depth (covers frames in flight without blocking).
    /// </summary>
    const int ReadbackSlots = 4;

    /// <summary>
    /// GPU context owning the storage and readback buffers.
    /// </summary>
    readonly IGpuContext _gpu;

    /// <summary>
    /// Name the buffers are labelled with.
    /// </summary>
    readonly string _name;

    /// <summary>
    /// Device-local storage buffer cleared before the feedback pass and copied after it.
    /// </summary>
    readonly DeviceBuffer _buffer;

    /// <summary>
    /// Ring of host-readable readback buffers filled asynchronously after each feedback pass.
    /// </summary>
    readonly IGpuReadback?[] _readbacks = new IGpuReadback?[ReadbackSlots];

    /// <summary>
    /// Frame number recorded into each readback slot (0 when idle or already taken).
    /// </summary>
    readonly long[] _readbackFrame = new long[ReadbackSlots];

    /// <summary>
    /// Next readback slot to copy into.
    /// </summary>
    int _nextReadback;

    /// <summary>
    /// Allocates the storage buffer of <paramref name="slots"/> words on <paramref name="gpu"/> (always, so its binding stays valid even when
    /// feedback is inactive).
    /// </summary>
    public FeedbackReadback(IGpuContext gpu, int slots, string name)
    {
        _gpu = gpu;
        _name = name;
        Bytes = (ulong)slots * sizeof(uint);
        _buffer = DeviceBuffer.Create(gpu, Bytes, BufferUse.Storage | BufferUse.TransferSrc | BufferUse.TransferDst | BufferUse.GpuOnly, name);
    }

    /// <summary>
    /// Byte size of the storage buffer.
    /// </summary>
    public ulong Bytes { get; }

    /// <summary>
    /// Whether the backend supports fragment-stage storage writes and atomics, which the feedback needs.
    /// </summary>
    public bool Enabled => _gpu.HasFragmentStoresAndAtomics;

    /// <summary>
    /// Handle of the storage buffer the feedback shaders write.
    /// </summary>
    public GpuBuffer Buffer => _buffer.Handle;

    /// <summary>
    /// The jitter seed of feedback frame <paramref name="frame"/>: <c>1 + fx + fy * 16</c> with (fx, fy) the frame's place in a 16×16 Morton
    /// order, so 4 frames cover 8×8, 16 frames cover 4×4, and 256 frames cover every pixel (0 is left for "no feedback").
    /// </summary>
    public static float JitterSeed(uint frame)
    {
        uint s = frame & 255u;
        uint fx = ((s & 1u) << 3) | (s & 4u) | ((s & 16u) >> 3) | ((s & 64u) >> 6);
        uint fy = ((s & 2u) << 2) | ((s & 8u) >> 1) | ((s & 32u) >> 4) | ((s & 128u) >> 7);
        return 1f + fx + fy * 16u;
    }

    /// <summary>
    /// Clears the feedback buffer to zero before the pass that writes it.
    /// </summary>
    public void RecordClear(IGpuCommandList cmd)
    {
        if (!Enabled) return;

        cmd.FillBuffer(_buffer.Handle, 0, Bytes, 0);
        cmd.Barrier([new GpuDependency(Access.TransferDst, Access.StorageRead | Access.StorageWrite)]);
    }

    /// <summary>
    /// Copies the feedback buffer into the next ring readback slot after the pass (the caller orders fragment writes before the transfer).
    /// </summary>
    public void RecordCopy(IGpuCommandList cmd)
    {
        if (!Enabled) return;

        int slot = _nextReadback;
        var rb = _readbacks[slot] ??= _gpu.CreateReadback(Bytes, $"{_name} {slot}");
        cmd.CopyBuffer(_buffer.Handle, rb.Handle, new GpuBufferCopy(0, 0, Bytes));
        _readbackFrame[slot] = _gpu.Frame.Number;
        _nextReadback = (slot + 1) % ReadbackSlots;
    }

    /// <summary>
    /// Takes the words of one readback whose frame has completed, without blocking; false when none is waiting.
    /// </summary>
    public bool TryTakeCompleted(out ReadOnlySpan<uint> need)
    {
        for (int i = 0; Enabled && i < ReadbackSlots; i++)
        {
            long frame = _readbackFrame[i];
            var rb = _readbacks[i];
            if (frame == 0 || rb is null || !_gpu.FrameCompleted(frame)) continue;

            _readbackFrame[i] = 0;
            need = MemoryMarshal.Cast<byte, uint>(rb.Read(0, Bytes));
            return true;
        }

        need = default;
        return false;
    }

    /// <summary>
    /// Releases the storage buffer and every readback buffer.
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
