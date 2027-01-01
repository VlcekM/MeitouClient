using System.Runtime.InteropServices;
using Meitou.Content;
using Meitou.Data;
using Meitou.Simulation.Replication;
using Meitou.Simulation.Replication.Bots;
using Meitou.Simulation.Replication.Transport;

namespace Meitou.Game.Host;

/// <summary>
/// <c>--connect &lt;address&gt; --bots &lt;n&gt;</c> (docs/replication.md "Transport and fan-out", "Bots"): the process runs n bot clients against a hub
/// and no world, window or sound. They need the game data (the records a frame names), so the install and its mods are loaded.
/// </summary>
static class BotMode
{
    /// <summary>
    /// Connects the bots and runs them until <c>--quit-after</c> or SIGINT or SIGTERM; returns the exit code (2 when the address is bad, 3 when no
    /// bot could connect).
    /// </summary>
    public static int Run(GameInstall install, GameOptions options)
    {
        if (!TransportAddress.TryParse(options.Connect!, options.EffectiveTransport, out var address))
        {
            Console.Error.WriteLine("--connect needs host:port, udp://host:port or tcp://host:port");
            return 2;
        }

        BotProfile? profile;
        BenchmarkIdentities? keys;
        try
        {
            profile = BotProfile.Load(Environment.GetEnvironmentVariable("MEITOU_BOT_PROFILE"), options.Bots);
            if (profile is not null && address.Host is not ("127.0.0.1" or "::1"))
            {
                Console.Error.WriteLine("Benchmark profiles require a loopback connection.");
                return 2;
            }

            keys = BenchmarkIdentities.ForBots(options.Bots, profile?.Keys);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException)
        {
            Console.Error.WriteLine("Cannot load bot profile or benchmark keys. Check the input files, roles and bot count.");
            return 2;
        }

        using var ownedKeys = keys;
        return RunSwarm(install, options, address, profile, ownedKeys);
    }

    /// <summary>
    /// Load the matching game data and run the bot workers until cancellation or the time limit.
    /// </summary>
    static int RunSwarm(GameInstall install, GameOptions options, TransportAddress address, BotProfile? profile, BenchmarkIdentities? keys)
    {
        // Read as the server does (the code mods' data phase included, the ground repair configured as a game run configures it), so the bots'
        // mod manifest is the server's.
        Data.World.HeightmapRepair.Configure(install, UserConfig.Load(readOnly: true).FixGround);
        var db = new Modding.ModDataPhase(install, includeServerOnly: false).LoadData();
        Replica.ModParityLocal.Of(install, db);
        // At 400 clients and 15 frames/s, four workers saturate at 0.67 ms per replica frame.
        int workers = Math.Clamp(Environment.ProcessorCount / 2, 1, 8);
        using var swarm = new BotSwarm(Math.Min(options.Bots, workers));

        using var cancel = new CancellationTokenSource();
        using var term = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context => Stop(context, cancel));
        using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, context => Stop(context, cancel));
        TimeSpan? duration = options.QuitAfter is { } seconds ? TimeSpan.FromSeconds(seconds) : null;
        bool Join() => Connect(swarm, options, address, new DatabaseRecords(db), profile, keys, cancel.Token);

        return swarm.Run(Join, duration, cancel.Token, Console.WriteLine) ? 0 : 3;
    }

    /// <summary>
    /// Connects <c>--bots</c> bots, staggering by the plan's admission gap. False when none connected.
    /// </summary>
    static bool Connect(BotSwarm swarm, GameOptions options, TransportAddress address, IWireRecords records, BotProfile? profile,
        BenchmarkIdentities? keys, CancellationToken cancel)
    {
        for (int i = 0; i < options.Bots && !cancel.IsCancellationRequested; i++)
        {
            try
            {
                var connection = Transports.ConnectAsync(address).GetAwaiter().GetResult();
                swarm.Add(connection, $"bot-{i:D4}", records, options.BotOrderSeconds, i, profile, keys?[i]);
            }
            catch (Exception e) when (Transports.IsConnectFailure(e))
            {
                Console.Error.WriteLine($"bot {i}: cannot connect to {address}: {e.Message}");
            }

            if (i + 1 < options.Bots && cancel.WaitHandle.WaitOne(profile?.ConnectGapMs ?? BotProfile.DefaultGapMs)) break;
        }

        Console.WriteLine($"bots      {swarm.Bots.Count} of {options.Bots} connected to {address}");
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
