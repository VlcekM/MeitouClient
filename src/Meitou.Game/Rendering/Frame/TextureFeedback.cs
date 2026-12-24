using Meitou.Game.Rendering.Gpu;

namespace Meitou.Game.Rendering.Frame;

/// <summary>
/// GPU visibility and mip feedback for <see cref="WorldTextureCache"/> (objects and foliage): a 16 KB storage buffer (<c>uint need[4096]</c>,
/// indexed by bindless 2D texture slot) written via <c>atomicMax</c> by 1 in 256 pixels of the main-view opaque and blended passes (progressively
/// jittered with a 16×16 Morton pattern so 16 frames cover a 4×4 grid across the viewport), read back without blocking and merged into a
/// two-bucket sliding peak (<see cref="FeedbackPeak"/>).
/// </summary>
sealed class TextureFeedback : IDisposable
{
    /// <summary>
    /// Number of bindless 2D texture slots tracked (indices <c>0..4095</c>).
    /// </summary>
    public const int Slots = 4096;

    /// <summary>
    /// Number of progressively jittered frames required for full 4×4 screen coverage before feedback activates and trims excess top mips.
    /// </summary>
    public const int InitialTrimFrames = FeedbackPeak.SettleFrames;

    /// <summary>
    /// Duration of one sliding peak bucket in milliseconds (two overlapping buckets retain demand for 2–4 seconds).
    /// </summary>
    const long WindowMs = 2000;

    /// <summary>
    /// Minimum wall-clock interval in milliseconds between feedback-recording frames after initial coverage completes (4 Hz: still provides 8 samples
    /// per 2 s sliding peak window while avoiding alternating-frame SSBO atomic spikes on low-end GPUs).
    /// </summary>
    const long SampleIntervalMs = 250;

    /// <summary>
    /// The storage buffer bound at set 2, binding 0, and its readback ring.
    /// </summary>
    readonly FeedbackReadback _readback;

    /// <summary>
    /// Sliding-window peak of quantized mip demand (<c>ceil((8 - lod) * 16)</c>, 0 = unseen) per bindless slot.
    /// </summary>
    readonly FeedbackPeak _peak = new(Slots, WindowMs);

    /// <summary>
    /// Frame counter driving the 16×16 progressive Morton jitter seed.
    /// </summary>
    uint _seed;

    /// <summary>
    /// Timestamp of the last sampled scene frame.
    /// </summary>
    long _lastSampleMs;

    /// <summary>
    /// Allocates the 16 KB storage buffer and its set-2 descriptor layout/set, and publishes <c>uTexFeedbackSeed</c> to the frame globals.
    /// </summary>
    public TextureFeedback(IGpuContext gpu)
    {
        _readback = new FeedbackReadback(gpu, Slots, "texture feedback");
        SetLayout = GpuSetLayout.Fixed([new GpuSlot(0, GpuSlotKind.StorageBuffer, GpuStage.Fragment, 1)]);

        var binding = new GpuBinding(0, GpuBindingKind.StorageBuffer, Buffer: new GpuBufferBinding(_readback.Buffer, 0, _readback.Bytes));
        Set = gpu.CreateSet(SetLayout, [binding]);
        gpu.Globals.PublishUniform("uTexFeedbackSeed", () => Seed);
    }

    /// <summary>
    /// Whether the backend supports fragment-stage storage writes and atomics for texture mip feedback.
    /// </summary>
    public bool Enabled => _readback.Enabled;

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
    public long Frames => _peak.Frames;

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
    public bool Active => Enabled && _peak.Settled;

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
        long now = Environment.TickCount64;
        if (!Enabled || (_peak.Settled && now - _lastSampleMs < SampleIntervalMs))
        {
            EndScene();
            return;
        }

        _lastSampleMs = now;
        ActiveThisFrame = true;
        Seed = FeedbackReadback.JitterSeed(_seed++);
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
    public void RecordClear(IGpuCommandList cmd) => _readback.RecordClear(cmd);

    /// <summary>
    /// Copies the feedback buffer into the next ring readback slot after the main-view scene finishes (caller orders fragment writes before transfer).
    /// </summary>
    public void RecordCopy(IGpuCommandList cmd) => _readback.RecordCopy(cmd);

    /// <summary>
    /// Drains all completed readback slots without blocking and merges them into the sliding-window peak.
    /// </summary>
    public void Poll()
    {
        bool merged = false;
        while (_readback.TryTakeCompleted(out var need))
        {
            if (_peak.Merge(need)) TrimGeneration++;
            merged = true;
        }

        if (merged) Generation++;
    }

    /// <summary>
    /// Quantized sliding-window peak demand for bindless 2D texture slot <paramref name="bindlessIndex"/> (0 = unseen or out of range).
    /// </summary>
    public uint PeakOf(uint bindlessIndex) => bindlessIndex < Slots ? _peak[(int)bindlessIndex] : 0u;

    /// <summary>
    /// Releases the storage buffer, descriptor set and all allocated readback buffers.
    /// </summary>
    public void Dispose()
    {
        Seed = 0f;
        _readback.Dispose();
    }
}
