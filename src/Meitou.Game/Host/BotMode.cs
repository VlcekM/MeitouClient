using System.Runtime.InteropServices;
using Meitou.Content;
using Meitou.Data;
using Meitou.Simulation.Replication;
using Meitou.Simulation.Replication.Bots;
using Meitou.Simulation.Replication.Transport;

namespace Meitou.Game.Host;

/// <summary>
/// <c>--connect &lt;host:port&gt; --bots &lt;n&gt;</c> (docs/replication.md "Transport and fan-out", "Bots"): the process runs n bot clients against a hub
/// and no world, window or sound. They need the game data (the records a frame names), so the install and its mods are loaded.
/// </summary>
static class BotMode
{
    /// <summary>
    /// The seconds between the bots' connections (a stagger, so a hundred do not arrive in one tick).
    /// </summary>
    const double ConnectGap = 0.02;

    /// <summary>
    /// Connects the bots and runs them until <c>--quit-after</c> or SIGINT or SIGTERM; returns the exit code (2 when the address is bad, 3 when no
    /// bot could connect).
    /// </summary>
    public static int Run(GameInstall install, GameOptions options)
    {
        if (!TryParse(options.Connect!, out string host, out int port))
        {
            Console.Error.WriteLine("--connect needs host:port");
            return 2;
        }

        // Read as the server does (the code mods' data phase included), so the bots' mod manifest is the server's.
        var db = new Modding.ModDataPhase(install).LoadData();
        Replica.ModParityLocal.Of(install, db);
        using var swarm = new BotSwarm(Math.Clamp(Environment.ProcessorCount / 2, 1, 4));
        if (!Connect(swarm, options, host, port, new DatabaseRecords(db))) return 3;

        using var cancel = new CancellationTokenSource();
        using var term = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context => Stop(context, cancel));
        using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, context => Stop(context, cancel));
        TimeSpan? duration = options.QuitAfter is { } seconds ? TimeSpan.FromSeconds(seconds) : null;
        swarm.Run(duration, cancel.Token, line => Console.WriteLine(line));
        return 0;
    }

    /// <summary>
    /// Splits <paramref name="address"/> at its last colon.
    /// </summary>
    static bool TryParse(string address, out string host, out int port)
    {
        int colon = address.LastIndexOf(':');
        host = colon > 0 ? address[..colon] : "";
        port = 0;
        return colon > 0 && int.TryParse(address[(colon + 1)..], out port) && port is > 0 and < 65536;
    }

    /// <summary>
    /// Connects <c>--bots</c> bots, one every <see cref="ConnectGap"/>; false when none connected.
    /// </summary>
    static bool Connect(BotSwarm swarm, GameOptions options, string host, int port, IWireRecords records)
    {
        for (int i = 0; i < options.Bots; i++)
        {
            try
            {
                var connection = TcpConnection.ConnectAsync(host, port).GetAwaiter().GetResult();
                swarm.Add(connection, $"bot-{i:D4}", records, options.BotOrderSeconds);
            }
            catch (Exception e) when (e is System.Net.Sockets.SocketException or TimeoutException)
            {
                Console.Error.WriteLine($"bot {i}: cannot connect to {host}:{port}: {e.Message}");
            }

            Thread.Sleep(TimeSpan.FromSeconds(ConnectGap));
        }

        Console.WriteLine($"bots      {swarm.Bots.Count} of {options.Bots} connected to {host}:{port}");
        return swarm.Bots.Count > 0;
    }

    /// <summary>
    /// A signal ends the run instead of the process.
    /// </summary>
    static void Stop(PosixSignalContext context, CancellationTokenSource cancel)
    {
        context.Cancel = true;
        cancel.Cancel();
    }
}
