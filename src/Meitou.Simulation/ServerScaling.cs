namespace Meitou.Simulation;

/// <summary>
/// How a dedicated server's world scales to many players (docs/simulation.md "Server scaling"; <b>Engine</b>, not in the original): set as
/// <see cref="WorldSettings.Server"/> by <c>--server</c>. A single player's world has none, and nothing here changes it.
/// </summary>
public sealed record ServerScaling
{
    /// <summary>
    /// The settings a <c>--server</c> run takes.
    /// </summary>
    public static ServerScaling Default { get; } = new();

    /// <summary>
    /// The path threads that take any request (engine choice: half the cores, 4 to 12, never more than the cores; a quarter of them again, at
    /// least one, take only short requests). A single player's world has <see cref="Movement.PathService.Threads"/>.
    /// </summary>
    public int PathThreads { get; init; } = Math.Min(Environment.ProcessorCount, Math.Clamp(Environment.ProcessorCount / 2, 4, 12));

    /// <summary>
    /// The most path requests a seat's characters have taken up per tick; the rest wait in the seat's own queue, in order, and are not dropped
    /// (engine choice: a squad of 30 repathing twice a second asks for 2 a tick, so only a flood of orders reaches it).
    /// </summary>
    public int PathRequestsPerSeatPerTick { get; init; } = 16;
}
