using System.Diagnostics;
using System.Numerics;
using Meitou.Simulation;

namespace Meitou.Game.DevTools.Agents;

/// <summary>
/// The selection latency trial: the squad's first two characters selected alone by turns (the interface's own select).
/// </summary>
sealed class SelectLatency(GameHost host, int wanted) : LatencyTrial(host, wanted)
{
    /// <summary>
    /// The two characters the selection moves between.
    /// </summary>
    CharacterId[] _pair = [];

    /// <summary>
    /// The stopwatch time the characters were last asked to be selected while getting ready.
    /// </summary>
    long _askedAt;

    /// <inheritdoc/>
    protected override bool Prepare()
    {
        if (_pair.Length < 2) _pair = [.. LatencyChecks.Own(Host.Session.ServerSnapshot).Take(2).Select(c => c.Id)];
        if (_pair.Length < 2)
        {
            Failure = "the seat has fewer than two characters to select between";
            return false;
        }

        var wanted = _pair[Samples.Count % 2];
        if (LatencyChecks.SoleSelected(Host.Session.ServerSnapshot, wanted)) return true;

        if (Stopwatch.GetElapsedTime(_askedAt).TotalSeconds >= 1)
        {
            _askedAt = Stopwatch.GetTimestamp();
            Host.Player.Select([wanted], false);
        }

        return false;
    }

    /// <inheritdoc/>
    protected override void Give(int index)
    {
        Host.Player.Select([_pair[(index + 1) % 2]], false);
        StartClock(Stopwatch.GetTimestamp());
    }

    /// <inheritdoc/>
    protected override bool Shown() => LatencyChecks.SoleSelected(Host.Session.CurrentSnapshot, _pair[(Samples.Count + 1) % 2]);

    /// <inheritdoc/>
    protected override bool Confirmed() => LatencyChecks.SoleSelected(Host.Session.ServerSnapshot, _pair[(Samples.Count + 1) % 2]);
}

/// <summary>
/// The walk latency trial: the first character, selected alone, is ordered 12 m to one side and the other by turns; the effect is the character's
/// first step drawn.
/// </summary>
sealed class WalkLatency(GameHost host, int wanted) : LatencyTrial(host, wanted)
{
    /// <summary>
    /// How far the character must have moved for the walk to count as begun (metres).
    /// </summary>
    const float Begun = 0.3f;

    /// <summary>
    /// How long the character must stand still before the next order (seconds).
    /// </summary>
    const double StandStill = 0.6;

    /// <summary>
    /// The character that walks.
    /// </summary>
    CharacterId _walker;

    /// <summary>
    /// Where the walker stood when the order was given.
    /// </summary>
    Vector3 _from;

    /// <summary>
    /// The walker's place at the last look and the stopwatch time it last changed.
    /// </summary>
    Vector3 _last;

    /// <summary>
    /// The stopwatch time the walker last moved, and when it was last asked to be selected or to stop.
    /// </summary>
    long _movedAt, _askedAt;

    /// <inheritdoc/>
    protected override bool Prepare()
    {
        var server = Host.Session.ServerSnapshot;
        if (_walker.IsNone && LatencyChecks.Own(server).FirstOrDefault() is { } first) _walker = first.Id;
        if (_walker.IsNone)
        {
            Failure = "the seat has no character to walk";
            return false;
        }

        if (!LatencyChecks.SoleSelected(server, _walker)) return Ask(() => Host.Player.Select([_walker], false));

        return Stood(LatencyChecks.Find(server, _walker));
    }

    /// <summary>
    /// Runs <paramref name="ask"/> at most once a second; false (not ready).
    /// </summary>
    bool Ask(Action ask)
    {
        if (Stopwatch.GetElapsedTime(_askedAt).TotalSeconds < 1) return false;

        _askedAt = Stopwatch.GetTimestamp();
        ask();
        return false;
    }

    /// <summary>
    /// Whether <paramref name="walker"/> has stood still for <see cref="StandStill"/> seconds.
    /// </summary>
    bool Stood(CharacterSnapshot? walker)
    {
        if (walker is null) return false;

        if (Vector3.Distance(walker.Position, _last) > 0.02f || _movedAt == 0)
        {
            (_last, _movedAt) = (walker.Position, Stopwatch.GetTimestamp());
            return false;
        }

        return Stopwatch.GetElapsedTime(_movedAt).TotalSeconds >= StandStill;
    }

    /// <inheritdoc/>
    protected override void Give(int index)
    {
        _from = _last;
        Host.Player.Move(_from + new Vector3(index % 2 == 0 ? 12 : -12, 0, 0), false);
        StartClock(Stopwatch.GetTimestamp());
    }

    /// <inheritdoc/>
    protected override bool Shown() => DrawnAway();

    /// <inheritdoc/>
    protected override bool Confirmed() => Stepped(Host.Session.ServerSnapshot);

    /// <summary>
    /// Whether the walker is drawn away from where it was ordered: its place between the shown snapshots by the session's alpha, as the renderer
    /// draws it.
    /// </summary>
    bool DrawnAway()
    {
        var from = LatencyChecks.Find(Host.Session.PreviousSnapshot, _walker);
        var to = LatencyChecks.Find(Host.Session.CurrentSnapshot, _walker);
        return from is not null && to is not null && Vector3.Distance(Vector3.Lerp(from.Position, to.Position, Host.Session.SimulationAlpha), _from) > Begun;
    }

    /// <summary>
    /// Whether <paramref name="snapshot"/> has the walker away from where it was ordered.
    /// </summary>
    bool Stepped(WorldSnapshot snapshot) => LatencyChecks.Find(snapshot, _walker) is { } c && Vector3.Distance(c.Position, _from) > Begun;

    /// <inheritdoc/>
    protected override bool Settled()
    {
        var server = Host.Session.ServerSnapshot;
        if (LatencyChecks.Find(server, _walker) is not { } walker) return false;

        if (Vector3.Distance(walker.Position, _from) > Begun && Stopwatch.GetElapsedTime(_askedAt).TotalSeconds >= 1)
        {
            _askedAt = Stopwatch.GetTimestamp();
            Host.Session.Enqueue(new StopCommand([_walker]) { Tick = Host.Session.CommandTick });
        }

        return Stood(walker);
    }
}

/// <summary>
/// What the trials look at in a snapshot.
/// </summary>
static class LatencyChecks
{
    /// <summary>
    /// The seat's living characters.
    /// </summary>
    public static IEnumerable<CharacterSnapshot> Own(WorldSnapshot snapshot) =>
        snapshot.Characters.Where(c => c.IsPlayer && c.Body is not { Dead: true });

    /// <summary>
    /// The character <paramref name="id"/>, or null.
    /// </summary>
    public static CharacterSnapshot? Find(WorldSnapshot snapshot, CharacterId id) => snapshot.Characters.FirstOrDefault(c => c.Id == id);

    /// <summary>
    /// Whether <paramref name="id"/> is the only selected character.
    /// </summary>
    public static bool SoleSelected(WorldSnapshot snapshot, CharacterId id)
    {
        var selected = snapshot.Characters.Where(c => c.Selected).Take(2).ToList();
        return selected.Count == 1 && selected[0].Id == id;
    }
}
