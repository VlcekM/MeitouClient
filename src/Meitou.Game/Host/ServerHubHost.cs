using System.Diagnostics;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Replication.Hub;
using Meitou.Simulation.Replication.Transport;

namespace Meitou.Game.Host;

/// <summary>
/// The replication hub of a <c>--server --listen &lt;port&gt;</c> run (docs/replication.md "Transport and fan-out"): listens on the port and is given the
/// world once per loop frame, after the world's ticks. Logs the hub's figures and the world's tick time every <see cref="LogEvery"/>.
/// </summary>
sealed class ServerHubHost : IDisposable
{
    /// <summary>
    /// The seconds between the log lines.
    /// </summary>
    static readonly TimeSpan LogEvery = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The hub.
    /// </summary>
    readonly ReplicationHub _hub;

    /// <summary>
    /// The clock at the last log line.
    /// </summary>
    long _loggedAt = Stopwatch.GetTimestamp();

    /// <summary>
    /// A host for a hub accepting on <paramref name="port"/>, with the roster put in <paramref name="mode"/> before the first client joins and the
    /// loose sound files of <paramref name="mods"/> named on the wire.
    /// </summary>
    ServerHubHost(int port, Simulation.Player.PlayerMode? mode, Func<IReadOnlyList<LoadedMod>> mods)
    {
        _hub = new ReplicationHub(new TcpServerListener(port), new HubSettings { Mode = mode }) { SoundAssets = new ModSoundAssets(mods) };
        Console.WriteLine($"hub       listening on {_hub.Endpoint}");
    }

    /// <summary>
    /// Starts the hub of <paramref name="options"/>; null without <c>--listen</c>.
    /// </summary>
    public static ServerHubHost? Start(GameOptions options, Func<IReadOnlyList<LoadedMod>> mods) =>
        options.Listen is { } port ? new ServerHubHost(port, options.PlayerMode, mods) : null;

    /// <summary>
    /// What the hub measures.
    /// </summary>
    public HubStats Stats => _hub.Stats;

    /// <summary>
    /// One loop frame: the hub takes the clients' messages and sends the state when it is due. <paramref name="tickMs"/> is the world's average
    /// tick time, for the log.
    /// </summary>
    public void Frame(World world, double tickMs)
    {
        _hub.Frame(world);
        if (Stopwatch.GetElapsedTime(_loggedAt) < LogEvery) return;

        _loggedAt = Stopwatch.GetTimestamp();
        Console.WriteLine(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{DateTime.Now:HH:mm:ss} {_hub.Stats.Summary()}; world tick {tickMs:0.00} ms"));
    }

    /// <summary>
    /// Closes the connections and stops listening.
    /// </summary>
    public void Dispose() => _hub.Dispose();
}
