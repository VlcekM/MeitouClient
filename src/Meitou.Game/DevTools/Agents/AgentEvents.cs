using Meitou.Game.DevTools;
using Meitou.Simulation;
using Meitou.Simulation.Replication;

namespace Meitou.Game.DevTools.Agents;

/// <summary>
/// The <c>world-events</c> command: takes the session's world events itself (<see cref="Host.ISessionEvents"/>) and counts them, to check that a session
/// (a single player's, a listen server's, a replica's) delivers each stream. It takes what it counts, so turn it on only where nothing else plays
/// them (<c>--no-gpu</c>: no audio, no blood decals).
/// </summary>
sealed class AgentEvents(GameHost host)
{
    /// <summary>
    /// The streams the command takes.
    /// </summary>
    const EventStreams Taken = EventStreams.Sounds | EventStreams.Blood | EventStreams.Sparks | EventStreams.Floaters | EventStreams.Hits;

    /// <summary>
    /// What was taken since the command was turned on, by stream.
    /// </summary>
    readonly Dictionary<string, int> _counts = [];

    /// <summary>
    /// The last floater taken, for the report.
    /// </summary>
    string _lastFloater = "";

    /// <summary>
    /// <c>world-events on|off|reset</c>, or no argument: takes what the streams hold and prints the counts since it was turned on.
    /// </summary>
    public void Run(IReadOnlyList<string> args, DevConsole con)
    {
        var events = host.Session.Events;
        string verb = args.Count > 0 ? args[0].ToLowerInvariant() : "";
        switch (verb)
        {
            case "on":
                events.Want(Taken, true);
                break;
            case "off":
                events.Want(Taken, false);
                break;
            case "reset":
                _counts.Clear();
                (host.Session as Host.Replica.ReplicaSession)?.EventStats.Reset();
                break;
            case "stats":
                PrintReplicaStats(con);
                return;
            case "compare":
                SetComparing(args, con);
                return;
            case "":
                break;
            default:
                con.Error("usage: world-events [on|off|reset|stats|compare on|off]");
                return;
        }

        TakeAll(events);
        string counts = string.Join(" ", _counts.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => $"{c.Key}={c.Value}"));
        con.Print($"world-events wanted={events.Wanted} {(counts.Length == 0 ? "none taken" : counts)}{(_lastFloater.Length > 0 ? $" last-floater='{_lastFloater}'" : "")}");
    }

    /// <summary>
    /// A replica's feed: the Events segment bytes, the events the server sent and the ones derived, and the pairing of the two by kind and character.
    /// </summary>
    void PrintReplicaStats(DevConsole con)
    {
        if (host.Session is not Host.Replica.ReplicaSession replica)
        {
            con.Error("world-events stats: this session is not a replica's");
            return;
        }

        con.Print($"world-events stats segments={replica.EventBytes} bytes tick={replica.ShownTick} {replica.EventStats.Report()}");
        con.Print($"world-events pairs {replica.EventStats.Pairing()}");
        con.Print($"world-events unpaired Sound.Hit: {replica.EventStats.Unpaired("Sound.Hit")}");
    }

    /// <summary>
    /// <c>world-events compare on|off</c>: the server sends the kinds the replica derives too, and the derived ones are only logged, to be paired.
    /// </summary>
    void SetComparing(IReadOnlyList<string> args, DevConsole con)
    {
        if (host.Session is not Host.Replica.ReplicaSession replica || args.Count != 2)
        {
            con.Error("usage (a replica): world-events compare on|off");
            return;
        }

        replica.ComparingEvents = args[1].Equals("on", StringComparison.OrdinalIgnoreCase);
        con.Print($"world-events compare {(replica.ComparingEvents ? "on" : "off")}");
    }

    /// <summary>
    /// Takes every stream's pending events into the counts.
    /// </summary>
    void TakeAll(Host.ISessionEvents events)
    {
        while (events.TryTakeSound(out _)) Count("sounds");
        while (events.TryTakeBloodMark(out _)) Count("blood");
        while (events.TryTakeBlockSpark(out _)) Count("sparks");
        while (events.TryTakeCombatHit(out _)) Count("hits");
        while (events.TryTakeFloater(out var floater))
        {
            Count("floaters");
            _lastFloater = floater.Part;
        }
    }

    /// <summary>
    /// Counts one event of <paramref name="stream"/>.
    /// </summary>
    void Count(string stream) => _counts[stream] = _counts.GetValueOrDefault(stream) + 1;
}
