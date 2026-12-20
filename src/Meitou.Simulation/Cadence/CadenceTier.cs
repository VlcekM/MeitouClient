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

    /// <summary>
    /// Moving within reach of a led character while the server is busy.
    /// </summary>
    Walking,

    /// <summary>
    /// Visible background characters on a busy server.
    /// </summary>
    Visible,

    /// <summary>
    /// Stationary residents without a task.
    /// </summary>
    IdleTown,
}
