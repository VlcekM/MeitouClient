using Meitou.Simulation;
using Meitou.Simulation.Replication;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// What a replica's event feed carried, counted by kind for the control channel's <c>world-events</c> (docs/replication.md "World events"): the events
/// the server sent and the ones the replica derived itself from the snapshots (<see cref="ReplicaDerivedEvents"/>), each with the tick it is stamped
/// with, so the two can be paired and their timing compared. Display only.
/// </summary>
public sealed class ReplicaEventStats
{
    #region Counts

    /// <summary>
    /// The most events the log keeps (the oldest go first).
    /// </summary>
    const int MaxLogged = 60000;

    /// <summary>
    /// Guards the counts and the log (events come from the receive thread and the game's thread).
    /// </summary>
    readonly Lock _gate = new();

    /// <summary>
    /// How many of each kind came, by origin and label.
    /// </summary>
    readonly Dictionary<string, int> _counts = [];

    /// <summary>
    /// The newest events in the order they came.
    /// </summary>
    readonly List<Logged> _log = [];

    /// <summary>
    /// One logged event.
    /// </summary>
    /// <param name="Derived">Whether the replica made it (else the server sent it).</param>
    /// <param name="Label">Its kind (<see cref="LabelOf"/>).</param>
    /// <param name="Who">The character it is about (<see cref="CharacterId.None"/> for none).</param>
    /// <param name="Tick">The tick it is stamped with.</param>
    readonly record struct Logged(bool Derived, string Label, CharacterId Who, long Tick);

    /// <summary>
    /// Notes an event the server sent.
    /// </summary>
    public void Received(WorldEvent e) => Note(false, e);

    /// <summary>
    /// Notes an event the replica derived.
    /// </summary>
    public void Derived(WorldEvent e) => Note(true, e);

    /// <summary>
    /// Counts something the deriving saw that made no event (a blow that found no victim or showed no outcome), for the control channel.
    /// </summary>
    public void Saw(string what)
    {
        lock (_gate) _counts["saw " + what] = _counts.GetValueOrDefault("saw " + what) + 1;
    }

    /// <summary>
    /// Forgets everything counted and logged.
    /// </summary>
    public void Reset()
    {
        lock (_gate)
        {
            _counts.Clear();
            _log.Clear();
        }
    }

    /// <summary>
    /// Counts and logs one event.
    /// </summary>
    void Note(bool derived, WorldEvent e)
    {
        string label = LabelOf(e);
        lock (_gate)
        {
            string key = (derived ? "derived " : "server ") + label;
            _counts[key] = _counts.GetValueOrDefault(key) + 1;
            if (_log.Count >= MaxLogged) _log.RemoveRange(0, MaxLogged / 4);

            _log.Add(new Logged(derived, label, WhoOf(e), e.Tick));
        }
    }

    /// <summary>
    /// The kind of an event with what it is within the kind: a sound's, a blood mark's.
    /// </summary>
    public static string LabelOf(WorldEvent e) => e switch
    {
        SoundWorldEvent sound => "Sound." + sound.Sound.Kind,
        BloodWorldEvent blood => "Blood." + blood.Mark.Kind,
        _ => e.Kind.ToString(),
    };

    /// <summary>
    /// The character an event is about.
    /// </summary>
    static CharacterId WhoOf(WorldEvent e) => e switch
    {
        SoundWorldEvent sound => sound.Sound.Subject,
        BloodWorldEvent blood => blood.Mark.Who,
        SparkWorldEvent spark => spark.Who,
        _ => CharacterId.None,
    };

    /// <summary>
    /// The counts, one <c>origin label=count</c> each, in name order.
    /// </summary>
    public string Report()
    {
        lock (_gate)
        {
            if (_counts.Count == 0) return "no events";

            return string.Join(" ", _counts.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => $"{c.Key.Replace(' ', ':')}={c.Value}"));
        }
    }

    #endregion

    #region Pairing

    /// <summary>
    /// How many ticks apart a derived and a server event of one character and label may be to be taken as the same happening.
    /// </summary>
    const int PairWindow = 30;

    /// <summary>
    /// The server's events paired with the derived ones of the same label and character, nearest tick first: per label how many of each there were,
    /// how many pairs were made and the mean and largest tick gap (derived minus server; negative: the replica was earlier).
    /// </summary>
    public string Pairing()
    {
        lock (_gate)
        {
            var lines = new List<string>();
            foreach (var group in _log.GroupBy(l => l.Label).OrderBy(g => g.Key, StringComparer.Ordinal))
                lines.Add(PairLabel(group.Key, group.ToList()));

            return lines.Count == 0 ? "nothing logged" : string.Join("; ", lines);
        }
    }

    /// <summary>
    /// The server's events of <paramref name="label"/> that no derived one matched, as <c>character@tick</c>.
    /// </summary>
    public string Unpaired(string label)
    {
        lock (_gate)
        {
            var server = _log.Where(l => !l.Derived && l.Label == label).ToList();
            foreach (var made in _log.Where(l => l.Derived && l.Label == label))
            {
                int at = server.FindIndex(s => s.Who == made.Who && Math.Abs(s.Tick - made.Tick) <= PairWindow);
                if (at >= 0) server.RemoveAt(at);
            }

            return string.Join(" ", server.Select(s => $"{s.Who.Slot}.{s.Who.Generation}@{s.Tick}"));
        }
    }

    /// <summary>
    /// The pairing of one label's events.
    /// </summary>
    static string PairLabel(string label, List<Logged> events)
    {
        var server = events.Where(l => !l.Derived).ToList();
        var derived = events.Where(l => l.Derived).ToList();
        var gaps = new List<long>();
        foreach (var made in derived)
        {
            int at = server.FindIndex(s => s.Who == made.Who && Math.Abs(s.Tick - made.Tick) <= PairWindow);
            if (at < 0) continue;

            gaps.Add(made.Tick - server[at].Tick);
            server.RemoveAt(at);
        }

        string gap = gaps.Count == 0 ? "" : $" gap mean {gaps.Average():0.0} min {gaps.Min()} max {gaps.Max()} ticks";
        return $"{label}: derived {derived.Count} server {events.Count - derived.Count} paired {gaps.Count}{gap}";
    }

    #endregion
}
