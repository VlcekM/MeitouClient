using Meitou.Simulation;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Replication;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// The events of a world that is not here (a replica's, or a listen server's own seat reading its collector): fed the decoded events of the
/// server's stream (<see cref="Feed"/>, from any thread) and handing each stream's events to its consumer in order, each when the tick the
/// session shows has reached the event's own, so a sound lines up with the motion drawn (docs/replication.md "World events"). A code mod's
/// posted sound gets a handle here, which a later stop of the server's stops.
/// </summary>
public sealed class ReplicaSessionEvents(Func<long> shownTick) : ISessionEvents
{
    #region Held events

    /// <summary>
    /// The most mod sounds whose handles are kept for a stop to find.
    /// </summary>
    const int MaxHandles = 4096;

    /// <summary>
    /// Allow a minute at 30 ticks per second for playback lag without letting a distant tick block a stream.
    /// </summary>
    const int MaxLead = 60 * (int)ReplicaTimeline.TicksPerSecond;

    /// <summary>
    /// Guards the queues and the handles (the feed is another thread's).
    /// </summary>
    readonly Lock _gate = new();

    /// <summary>
    /// Each stream's events in the order they came, which is the order of their ticks.
    /// </summary>
    readonly PendingEvents _sounds = new(), _blood = new(), _sparks = new(), _floaters = new(), _hits = new(), _messages = new(),
        _said = new(), _knockouts = new(), _faults = new();

    /// <summary>
    /// The handles of the mods' sounds played, by the server's playback number.
    /// </summary>
    readonly Dictionary<uint, SoundHandle> _handles = [];

    /// <summary>
    /// The streams some consumer wants (<see cref="Wanted"/>).
    /// </summary>
    EventStreams _wanted;

    /// <inheritdoc />
    public EventStreams Wanted
    {
        get
        {
            lock (_gate) return _wanted;
        }
    }

    /// <summary>
    /// What the feed carried, by kind, for the control channel.
    /// </summary>
    public ReplicaEventStats Stats { get; } = new();

    /// <summary>
    /// Raised when <see cref="Wanted"/> changes, for the session to tell the server (its interest message).
    /// </summary>
    public event Action<EventStreams>? WantedChanged;

    /// <summary>
    /// Whether the session makes some sounds and blood marks itself (<see cref="ReplicaDerivedEvents"/>), which it tells the server by
    /// <see cref="EventStreams.Derived"/>. Off for a session that reads the full stream (a listen server's own seat).
    /// </summary>
    public bool Derives { get; set; }

    /// <summary>
    /// Verification: the server keeps sending the kinds the session derives, and what the session makes is only logged (<see cref="Stats"/>), not
    /// played, so the two can be paired.
    /// </summary>
    public bool Comparing { get; set; }

    /// <summary>
    /// The streams the server is told to send: what the consumers want and always the notices (the faction's messages, dialogue lines, knock-outs and
    /// fault notices, which <see cref="Feed"/> takes whether a consumer asked or not), except that a session that derives its effects asks for the
    /// sounds without the derived kinds and for the blood's bursts alone (<see cref="EventStreams.Derived"/>).
    /// </summary>
    public EventStreams ServerWanted
    {
        get
        {
            var wanted = Wanted | EventStreams.Notices;
            return Derives && !Comparing ? (wanted | EventStreams.Derived).Collected() : wanted;
        }
    }

    /// <summary>
    /// Adds an event the session derived itself (<see cref="ReplicaDerivedEvents"/>) to its stream's queue like one the server sent, when a
    /// consumer wants the stream (and unless the session is only <see cref="Comparing"/>).
    /// </summary>
    public void FeedDerived(WorldEvent e)
    {
        Stats.Derived(e);
        if (Comparing) return;

        lock (_gate)
        {
            if ((_wanted & e.Stream) != 0) QueueOf(e.Kind).Enqueue(e);
        }
    }

    /// <summary>
    /// Adds the events a segment decoded to, at the end of their streams; those of a stream nobody wants are dropped. The server sent only what
    /// was wanted when it made the segment, so this drops what was turned off since.
    /// </summary>
    public void Feed(IReadOnlyList<WorldEvent> events)
    {
        lock (_gate)
        {
            long shown = shownTick();
            foreach (var e in events)
            {
                if (e.Tick > shown && unchecked((ulong)(e.Tick - shown)) > MaxLead) continue;

                Stats.Received(e);
                if ((_wanted & e.Stream) != 0 || e.Stream == EventStreams.Notices) QueueOf(e.Kind).Enqueue(e);
            }
        }
    }

    /// <summary>
    /// The queue the events of <paramref name="kind"/> wait in.
    /// </summary>
    PendingEvents QueueOf(WorldEventKind kind) => kind switch
    {
        WorldEventKind.Sound or WorldEventKind.SoundStop => _sounds,
        WorldEventKind.Blood => _blood,
        WorldEventKind.BlockSpark => _sparks,
        WorldEventKind.Floater => _floaters,
        WorldEventKind.CombatHit => _hits,
        WorldEventKind.Message => _messages,
        WorldEventKind.Said => _said,
        WorldEventKind.Knockout => _knockouts,
        _ => _faults,
    };

    /// <inheritdoc />
    public void Want(EventStreams stream, bool wanted)
    {
        EventStreams changed;
        lock (_gate)
        {
            changed = wanted ? _wanted | stream : _wanted & ~stream;
            if (changed == _wanted) return;

            _wanted = changed;
        }

        WantedChanged?.Invoke(changed);
    }

    /// <summary>
    /// Tells the server again what it is wanted to send (after <see cref="Derives"/> or <see cref="Comparing"/> changed).
    /// </summary>
    public void WantedChangedByMode() => WantedChanged?.Invoke(Wanted);

    /// <inheritdoc />
    public void Clear(EventStreams streams)
    {
        lock (_gate)
        {
            if ((streams & EventStreams.Sounds) != 0)
            {
                _sounds.Clear();
                _handles.Clear();
            }
            if ((streams & EventStreams.Blood) != 0) _blood.Clear();
            if ((streams & EventStreams.Sparks) != 0) _sparks.Clear();
            if ((streams & EventStreams.Floaters) != 0) _floaters.Clear();
            if ((streams & EventStreams.Hits) != 0) _hits.Clear();
            if ((streams & EventStreams.Notices) == 0) return;

            _messages.Clear();
            _said.Clear();
            _knockouts.Clear();
            _faults.Clear();
        }
    }

    #endregion

    #region Taking

    /// <summary>
    /// The next event of <paramref name="queue"/> whose tick the session shows by now; null when there is none yet.
    /// </summary>
    WorldEvent? Release(PendingEvents queue)
    {
        lock (_gate)
        {
            return queue.Release(shownTick());
        }
    }

    /// <inheritdoc />
    public bool TryTakeSound(out SoundEvent sound)
    {
        while (Release(_sounds) is { } e)
        {
            if (e is SoundStopWorldEvent stop)
            {
                StopSound(stop);
                continue;
            }
            if (e is not SoundWorldEvent played) continue;

            sound = played.Sound with { Handle = HandleFor(played) };
            return true;
        }

        sound = default;
        return false;
    }

    /// <summary>
    /// The handle a mod's sound plays under (none for the game's own sounds), kept for the stop that may follow.
    /// </summary>
    SoundHandle? HandleFor(SoundWorldEvent played)
    {
        if (played.HandleId == 0) return null;

        var handle = new SoundHandle(true);
        lock (_gate)
        {
            if (_handles.Count >= MaxHandles) _handles.Clear();
            _handles[played.HandleId] = handle;
        }

        return handle;
    }

    /// <summary>
    /// A mod's stop of the sound it posted.
    /// </summary>
    void StopSound(SoundStopWorldEvent stop)
    {
        SoundHandle? handle;
        lock (_gate)
        {
            if (!_handles.Remove(stop.HandleId, out handle)) return;
        }

        handle.Stop(Math.Clamp(stop.Fade, 0, SoundHandle.MaxFadeSeconds));
    }

    /// <inheritdoc />
    public bool TryTakeBloodMark(out BloodMark mark)
    {
        if (Release(_blood) is BloodWorldEvent e)
        {
            mark = e.Mark;
            return true;
        }

        mark = default;
        return false;
    }

    /// <inheritdoc />
    public bool TryTakeBlockSpark(out CharacterId who)
    {
        if (Release(_sparks) is SparkWorldEvent e)
        {
            who = e.Who;
            return true;
        }

        who = CharacterId.None;
        return false;
    }

    /// <inheritdoc />
    public bool TryTakeFloater(out Floater floater)
    {
        if (Release(_floaters) is FloaterWorldEvent e)
        {
            floater = e.Floater;
            return true;
        }

        floater = default;
        return false;
    }

    /// <inheritdoc />
    public bool TryTakeCombatHit(out CombatHit hit)
    {
        if (Release(_hits) is HitWorldEvent e)
        {
            hit = e.Hit;
            return true;
        }

        hit = default;
        return false;
    }

    /// <inheritdoc />
    public IReadOnlyList<string> TakeMessages() => TakeAll(_messages, (MessageWorldEvent e) => e.Text);

    /// <inheritdoc />
    public IReadOnlyList<SaidLine> TakeSaid() => TakeAll(_said, (SaidWorldEvent e) => e.Line);

    /// <inheritdoc />
    public IReadOnlyList<KnockoutNotice> TakeKnockouts() => TakeAll(_knockouts, (KnockoutWorldEvent e) => e.Notice);

    /// <inheritdoc />
    public bool TryTakeModFaultNotice(out string notice)
    {
        if (Release(_faults) is FaultWorldEvent e)
        {
            notice = e.Text;
            return true;
        }

        notice = "";
        return false;
    }

    /// <summary>
    /// Everything <paramref name="queue"/> releases now, <paramref name="select"/>ed.
    /// </summary>
    IReadOnlyList<T> TakeAll<TEvent, T>(PendingEvents queue, Func<TEvent, T> select)
        where TEvent : WorldEvent
    {
        List<T>? taken = null;
        while (Release(queue) is TEvent e) (taken ??= []).Add(select(e));
        return taken ?? [];
    }

    #endregion
}
