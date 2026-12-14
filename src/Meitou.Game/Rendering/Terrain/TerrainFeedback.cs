using Meitou.Game.Rendering.Gpu;

namespace Meitou.Game.Rendering.Terrain;

/// <summary>
/// GPU visibility feedback for terrain near-tier promotion: a 1 KB storage buffer (<c>uint need[256]</c>) written via <c>atomicMax</c> by 1 in
/// 256 pixels of the main-view terrain resolve pass (progressively jittered so 16 frames cover a 4×4 grid across the screen), then read back without
/// blocking so <see cref="TerrainTextures"/> promotes only layers that are actually visible at high mip demand.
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
    /// The storage buffer bound at set 2, binding 1, and its readback ring.
    /// </summary>
    readonly FeedbackReadback _readback;

    /// <summary>
    /// Frame counter driving the 16×16 progressive Morton jitter seed.
    /// </summary>
    uint _seed;

    /// <summary>
    /// Allocates the 1 KB storage buffer on <paramref name="gpu"/>.
    /// </summary>
    public TerrainFeedback(IGpuContext gpu) => _readback = new FeedbackReadback(gpu, Slots, "terrain feedback");

    /// <summary>
    /// Handle of the storage buffer bound at set 2, binding 1.
    /// </summary>
    public GpuBuffer Buffer => _readback.Buffer;

    /// <summary>
    /// Encoded progressive jitter seed for <c>uCliffExtra.w</c> (<see cref="FeedbackReadback.JitterSeed"/>; 0 when feedback is unavailable).
    /// </summary>
    public float NextSeed() => _readback.Enabled ? FeedbackReadback.JitterSeed(_seed++) : 0f;

    /// <summary>
    /// Clears the feedback buffer to zero before the main-view terrain resolve pass begins rendering.
    /// </summary>
    public void RecordClear(IGpuCommandList cmd) => _readback.RecordClear(cmd);

    /// <summary>
    /// Copies the feedback buffer into the next ring readback slot after the resolve pass finishes (caller orders fragment writes before transfer).
    /// </summary>
    public void RecordCopy(IGpuCommandList cmd) => _readback.RecordCopy(cmd);

    /// <summary>
    /// Delivers every completed readback frame's per-pair LOD demand to <paramref name="textures"/> without blocking.
    /// </summary>
    public void Poll(TerrainTextures? textures)
    {
        while (_readback.TryTakeCompleted(out var need))
            textures?.ApplyGpuFeedback(need);
    }

    /// <summary>
    /// Releases the storage buffer and all allocated readback buffers.
    /// </summary>
    public void Dispose() => _readback.Dispose();
}
