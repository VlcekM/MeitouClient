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
}
