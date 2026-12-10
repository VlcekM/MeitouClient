namespace Meitou.Simulation.Cadence;

/// <summary>
/// How often a character steps (docs/simulation.md "Far cadence", "Server scaling").
/// </summary>
enum CadenceTier
{
    /// <summary>
    /// Every tick.
    /// </summary>
    Near,

    /// <summary>
    /// Once in <see cref="ServerScaling.MidTicks"/> ticks (a server's world only).
    /// </summary>
    Middle,

    /// <summary>
    /// Once in the far period: <see cref="WorldSettings.FarTickPeriod"/>, or <see cref="ServerScaling.FarTicks"/> on a server.
    /// </summary>
    Far,
}
