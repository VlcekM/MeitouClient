using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Game.Rendering.Gpu;

namespace Meitou.Game.Rendering.Frame;

/// <summary>
/// GPU visibility and mip feedback for <see cref="WorldTextureCache"/> (objects and foliage): a 16 KB storage buffer (<c>uint need[4096]</c>,
/// indexed by bindless 2D texture slot) written via <c>atomicMax</c> by 1 in 256 pixels of the main-view opaque and blended passes (progressively
/// jittered with a 16×16 Morton pattern so 16 frames cover a 4×4 grid across the viewport), then copied into a non-blocking ring of host-readable
/// buffers and merged with SIMD <see cref="Vector{T}"/> max operations into a two-bucket sliding peak.
/// </summary>
sealed class TextureFeedback : IDisposable
{
    /// <summary>
    /// Number of bindless 2D texture slots tracked (indices <c>0..4095</c>).
    /// </summary>
    public const int Slots = 4096;

    /// <summary>
    /// Byte size of the feedback buffer (<see cref="Slots"/> 32-bit unsigned words = 16 KB).
    /// </summary>
    public const ulong Bytes = Slots * sizeof(uint);

    /// <summary>
    /// Number of progressively jittered frames required for full 4×4 screen coverage before feedback activates and trims excess top mips.
    /// </summary>
    public const int InitialTrimFrames = 16;

    /// <summary>
    /// Duration of one sliding peak bucket in milliseconds (two overlapping buckets retain demand for 2–4 seconds).
    /// </summary>
    const long WindowMs = 2000;

    /// <summary>
    /// Minimum wall-clock interval in milliseconds between feedback-recording frames after initial coverage completes (~16 Hz, keeping plain
    /// zero-overhead object shaders active on the remaining frames).
    /// </summary>
    const long SampleIntervalMs = 60;

    /// <summary>
    /// Readback ring depth (covers frames in flight without blocking).
    /// </summary>
    const int ReadbackSlots = 4;

    /// <summary>
    /// GPU context owning the storage buffer, descriptor set and readback buffers.
    /// </summary>
    readonly IGpuContext _gpu;

    /// <summary>
    /// Device-local storage buffer cleared before the main-view scene pass and copied after it.
    /// </summary>
    readonly DeviceBuffer _buffer;

    /// <summary>
    /// Ring of host-readable readback buffers populated asynchronously after each main-view scene pass.
    /// </summary>
    readonly IGpuReadback?[] _readbacks = new IGpuReadback?[ReadbackSlots];

    /// <summary>
    /// Frame number recorded into each readback slot (0 when idle or already polled).
    /// </summary>
    readonly long[] _readbackFrame = new long[ReadbackSlots];

    /// <summary>
    /// Active sliding-window peak of quantized mip demand (<c>ceil((8 - lod) * 16)</c>, 0 = unseen) per bindless slot.
    /// </summary>
    readonly uint[] _peak = new uint[Slots];

    /// <summary>
    /// Next sliding-window bucket rotated into <see cref="_peak"/> every <see cref="WindowMs"/>.
    /// </summary>
    readonly uint[] _next = new uint[Slots];

    /// <summary>
    /// Next readback slot to copy into.
    /// </summary>
    int _nextReadback;

    /// <summary>
    /// Frame counter driving the 16×16 progressive Morton jitter seed.
    /// </summary>
    uint _seed;

    /// <summary>
    /// Timestamp and feedback frame count when <see cref="_next"/> started collecting, and timestamp of the last sampled scene frame.
    /// </summary>
    long _windowStart, _windowFrame, _lastSampleMs;

    /// <summary>
    /// Allocates the 16 KB storage buffer and its set-2 descriptor layout/set, and publishes <c>uTexFeedbackSeed</c> to the frame globals.
    /// </summary>
    public TextureFeedback(IGpuContext gpu)
    {
        _gpu = gpu;
        _buffer = DeviceBuffer.Create(gpu, Bytes, BufferUse.Storage | BufferUse.TransferSrc | BufferUse.TransferDst | BufferUse.GpuOnly,
            "texture feedback");
        SetLayout = GpuSetLayout.Fixed([new GpuSlot(0, GpuSlotKind.StorageBuffer, GpuStage.Fragment, 1)]);
        Set = gpu.CreateSet(SetLayout, [new GpuBinding(0, GpuBindingKind.StorageBuffer, Buffer: new GpuBufferBinding(_buffer.Handle, 0, Bytes))]);
        gpu.Globals.PublishUniform("uTexFeedbackSeed", () => Seed);
    }

    /// <summary>
    /// Whether the backend supports fragment-stage storage writes and atomics for texture mip feedback.
    /// </summary>
    public bool Enabled => _gpu.HasFragmentStoresAndAtomics;

    /// <summary>
    /// Descriptor set layout for set 2 (binding 0: fragment storage buffer).
    /// </summary>
    public GpuSetLayout SetLayout { get; }

    /// <summary>
    /// Descriptor set bound at set 2 for programs compiled with <see cref="EnableShader"/>.
    /// </summary>
    public GpuSet Set { get; }

    /// <summary>
    /// Current main-view progressive jitter seed published as <c>uTexFeedbackSeed</c> (0 outside the main scene or on non-sampling frames).
    /// </summary>
    public float Seed { get; private set; }

    /// <summary>
    /// Whether the current main-view scene pass is actively recording texture mip feedback (every frame during initial coverage, then ~16 Hz).
    /// </summary>
    public bool ActiveThisFrame { get; private set; }

    /// <summary>
    /// Total completed readback frames merged so far.
    /// </summary>
    public long Frames { get; private set; }

    /// <summary>
    /// Incremented once each time <see cref="Poll"/> merges at least one completed frame.
    /// </summary>
    public int Generation { get; private set; }

    /// <summary>
    /// Incremented once when <see cref="Frames"/> reaches <see cref="InitialTrimFrames"/> so each attached cache runs one immediate post-settle trim.
    /// </summary>
    public int TrimGeneration { get; private set; }

    /// <summary>
    /// Whether enough progressively jittered frames have completed for <see cref="PeakOf"/> to reflect the full viewport.
    /// </summary>
    public bool Active => Enabled && Frames >= InitialTrimFrames;

    /// <summary>
    /// Enables texture feedback in a native GLSL fragment shader (adds <c>#define TEXTURE_FEEDBACK</c> after <c>#version 450</c>, and
    /// <c>layout(early_fragment_tests) in;</c> when <paramref name="earlyDepth"/> is true so storage buffer writes keep Early-Z rejection active).
    /// </summary>
    public static string EnableShader(string nativeGlsl, bool metalMap = false, bool earlyDepth = false)
    {
        const string version = "#version 450\n";
        if (!nativeGlsl.StartsWith(version, StringComparison.Ordinal))
            throw new InvalidOperationException("TextureFeedback.EnableShader expects a #version 450 shader.");

        string defines = "#define TEXTURE_FEEDBACK\n";
        if (metalMap) defines += "#define TEXTURE_FEEDBACK_METAL\n";
        if (earlyDepth) defines += "layout(early_fragment_tests) in;\n";
        return version + defines + nativeGlsl[version.Length..];
    }

    /// <summary>
    /// Decides whether this main-view scene pass samples texture mip feedback (every frame until initial coverage completes, then once per
    /// <see cref="SampleIntervalMs"/>) and advances the 16×16 progressive Morton jitter seed when active.
    /// </summary>
    public void BeginScene()
    {
        if (!Enabled)
        {
            ActiveThisFrame = false;
            Seed = 0f;
            return;
        }

        long now = Environment.TickCount64;
        if (Frames >= InitialTrimFrames && now - _lastSampleMs < SampleIntervalMs)
        {
            ActiveThisFrame = false;
            Seed = 0f;
            return;
        }

        _lastSampleMs = now;
        ActiveThisFrame = true;
        uint s = _seed++ & 255u;
        uint fx = ((s & 1u) << 3) | ((s & 4u) << 0) | ((s & 16u) >> 3) | ((s & 64u) >> 6);
        uint fy = ((s & 2u) << 2) | ((s & 8u) >> 1) | ((s & 32u) >> 4) | ((s & 128u) >> 7);
        Seed = 1f + fx + fy * 16u;
    }

    /// <summary>
    /// Disables fragment writes after the main-view scene pass finishes so reflection, icon and shadow passes leave the buffer untouched.
    /// </summary>
    public void EndScene()
    {
        ActiveThisFrame = false;
        Seed = 0f;
    }

    /// <summary>
    /// Clears the feedback buffer to zero before the main-view scene pass begins rendering.
    /// </summary>
    public void RecordClear(IGpuCommandList cmd)
    {
        if (!Enabled) return;

        cmd.FillBuffer(_buffer.Handle, 0, Bytes, 0);
        cmd.Barrier([new GpuDependency(Access.TransferDst, Access.StorageRead | Access.StorageWrite)]);
    }

    /// <summary>
    /// Copies the feedback buffer into the next ring readback slot after the main-view scene finishes (caller orders fragment writes before transfer).
    /// </summary>
    public void RecordCopy(IGpuCommandList cmd)
    {
        if (!Enabled) return;

        int slot = _nextReadback;
        var rb = _readbacks[slot] ??= _gpu.CreateReadback(Bytes, $"texture feedback {slot}");
        cmd.CopyBuffer(_buffer.Handle, rb.Handle, new GpuBufferCopy(0, 0, Bytes));
        _readbackFrame[slot] = _gpu.Frame.Number;
        _nextReadback = (slot + 1) % ReadbackSlots;
    }

    /// <summary>
    /// Drains all completed readback slots without blocking and merges them into the sliding-window peak using SIMD <see cref="Vector{T}"/>.
    /// </summary>
    public void Poll()
    {
        if (!Enabled) return;

        bool merged = false;
        for (int i = 0; i < ReadbackSlots; i++)
        {
            long frame = _readbackFrame[i];
            var rb = _readbacks[i];
            if (frame == 0 || rb is null || !_gpu.FrameCompleted(frame)) continue;

            _readbackFrame[i] = 0;
            Merge(MemoryMarshal.Cast<byte, uint>(rb.Read(0, Bytes)));
            merged = true;
        }

        if (merged) Generation++;
    }

    /// <summary>
    /// Quantized sliding-window peak demand for bindless 2D texture slot <paramref name="bindlessIndex"/> (0 = unseen or out of range).
    /// </summary>
    public uint PeakOf(uint bindlessIndex) => bindlessIndex < Slots ? _peak[bindlessIndex] : 0u;

    /// <summary>
    /// Merges one completed frame of quantized mip demand into the two-bucket sliding peak via portable SIMD <see cref="Vector{T}"/> max.
    /// </summary>
    void Merge(ReadOnlySpan<uint> frameNeed)
    {
        int count = Math.Min(frameNeed.Length, Slots);
        int i = 0;
        if (Vector.IsHardwareAccelerated && count >= Vector<uint>.Count)
        {
            int width = Vector<uint>.Count;
            int limit = count - width;
            for (; i <= limit; i += width)
            {
                var incoming = new Vector<uint>(frameNeed.Slice(i, width));
                Vector.Max(new Vector<uint>(_peak, i), incoming).CopyTo(_peak, i);
                Vector.Max(new Vector<uint>(_next, i), incoming).CopyTo(_next, i);
            }
        }
        for (; i < count; i++)
        {
            uint v = frameNeed[i];
            if (v > _peak[i]) _peak[i] = v;
            if (v > _next[i]) _next[i] = v;
        }

        Frames++;
        long now = Environment.TickCount64;
        if (_windowStart == 0) (_windowStart, _windowFrame) = (now, 0);
        if (Frames == InitialTrimFrames) TrimGeneration++;
        if (now - _windowStart >= WindowMs && Frames - _windowFrame >= InitialTrimFrames)
        {
            Array.Copy(_next, _peak, Slots);
            Array.Clear(_next);
            (_windowStart, _windowFrame) = (now, Frames);
        }
    }

    /// <summary>
    /// Releases the storage buffer, descriptor set and all allocated readback buffers.
    /// </summary>
    public void Dispose()
    {
        Seed = 0f;
        _buffer.Dispose();
        for (int i = 0; i < ReadbackSlots; i++)
        {
            _readbacks[i]?.Dispose();
            _readbacks[i] = null;
        }
    }
}
