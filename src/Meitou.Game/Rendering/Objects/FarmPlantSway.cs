using System.Diagnostics;

namespace Meitou.Game.Rendering.Objects;

/// <summary>
/// The <c>farmsway</c> switch (Meitou, optional, off): outdoor farm plants tip-sway in the wind like grass
/// (<see cref="BuildingLodShaders.Vertex"/>). Faithful and the default leave them still; indoor / hydroponic farms never sway
/// (<c>FarmData.Inside</c>). Drawing only.
/// </summary>
static class FarmPlantSway
{
    /// <summary>
    /// The switch is on.
    /// </summary>
    public static bool Enabled { get; set; }

    /// <summary>
    /// Tip offset amplitude in world units when the switch is on (modest to limit TAA smear).
    /// </summary>
    public const float TipAmplitude = 0.15f;

    /// <summary>
    /// Spare instance M34 mark for an outdoor farm plant (<see cref="Data.World.PlacedMesh.FarmOutdoor"/>): clear of furniture / emissive / shell
    /// bits 0.5–2.
    /// </summary>
    public const float OutdoorMark = 8f;

    /// <summary>
    /// The sway phase for this frame (foliage's grass phase when given, else the same formula: clock × 0.3 π, wrapped to [0, 2π)).
    /// </summary>
    public static float Phase { get; private set; }

    /// <summary>
    /// Tip amplitude to push this frame (0 when the switch is off).
    /// </summary>
    public static float Amplitude => Enabled ? TipAmplitude : 0f;

    /// <summary>
    /// Latches the phase once per GPU frame: prefer the foliage grass phase so crops and blades move together. A later call in the same
    /// frame may upgrade from the own clock to the foliage phase.
    /// </summary>
    public static void BeginFrame(long frame, float? foliagePhase)
    {
        if (frame != s_frame)
        {
            s_frame = frame;
            Phase = foliagePhase ?? (float)(Clock.Elapsed.TotalSeconds * 0.3 * Math.PI % (2 * Math.PI));
            return;
        }

        if (foliagePhase is { } phase) Phase = phase;
    }

    static readonly Stopwatch Clock = Stopwatch.StartNew();
    static long s_frame = -1;
}
