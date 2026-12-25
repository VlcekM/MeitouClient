using System.Collections.Concurrent;
using Meitou.Game.Host.Replica;
using Meitou.Simulation;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Replication;

namespace Meitou.Game.Host;

/// <summary>
/// <see cref="ISessionEvents"/> over the session's own world: it plugs queues into the world for the streams somebody wants and the consumers
/// empty them each frame, as the host always did; the notices are taken from the world as before. A server's world has a collector, which drains
/// those queues itself: then this reads the collector's events for the first seat instead (<see cref="Tap"/>) and never touches the queues.
/// </summary>
sealed class WorldSessionEvents(Func<World> world) : ISessionEvents
{
    #region Streams

    /// <summary>
    /// The queues plugged into the world while their stream is wanted.
    /// </summary>
    readonly ConcurrentQueue<SoundEvent> _sounds = new();

    /// <summary>
    /// The blood marks.
    /// </summary>
    readonly ConcurrentQueue<BloodMark> _blood = new();

    /// <summary>
    /// The parrying characters.
    /// </summary>
    readonly ConcurrentQueue<CharacterId> _sparks = new();

    /// <summary>
    /// The floaters.
    /// </summary>
    readonly ConcurrentQueue<Floater> _floaters = new();

    /// <summary>
    /// The mods' hits.
    /// </summary>
    readonly ConcurrentQueue<CombatHit> _hits = new();

    /// <summary>
    /// The streams the consumers want.
    /// </summary>
    EventStreams _wanted;

    /// <summary>
    /// The world the queues are plugged into (or the collector told) as of the last <see cref="Sync"/>.
    /// </summary>
    World? _synced;

    /// <summary>
    /// The collector of <see cref="_synced"/> then, null for a world without one.
    /// </summary>
    WorldEventCollector? _syncedCollector;

    /// <summary>
    /// The streams that were wanted at the last <see cref="Sync"/>.
    /// </summary>
    EventStreams _syncedWanted;

    /// <inheritdoc />
    public EventStreams Wanted => _wanted;

    /// <inheritdoc />
    public void Want(EventStreams stream, bool wanted)
    {
        _wanted = wanted ? _wanted | stream : _wanted & ~stream;
        Sync();
    }

    /// <inheritdoc />
    public void Clear(EventStreams streams)
    {
        if ((streams & EventStreams.Sounds) != 0) _sounds.Clear();
        if ((streams & EventStreams.Blood) != 0) _blood.Clear();
        if ((streams & EventStreams.Sparks) != 0) _sparks.Clear();
        if ((streams & EventStreams.Floaters) != 0) _floaters.Clear();
        if ((streams & EventStreams.Hits) != 0) _hits.Clear();
        if (_tap is { } tap) tap.Clear(streams);
    }

    /// <summary>
    /// Brings the plugs up to date: the world the session has now (a load swaps it), whether it has a collector, and the streams wanted. Called
    /// before every take, so a consumer sees its want in effect from its next frame, as setting the queue itself was.
    /// </summary>
    void Sync()
    {
        var current = world();
        var collector = current.EventCollector;
        bool sameWorld = ReferenceEquals(current, _synced) && ReferenceEquals(collector, _syncedCollector);
        if (sameWorld && _wanted == _syncedWanted) return;

        if (!sameWorld) MoveTo(current, collector);
        _syncedWanted = _wanted;
        if (collector is null) Plug(current);
        else Subscribe(collector);
    }

    /// <summary>
    /// Leaves the world the queues were plugged into and settles into <paramref name="current"/>: a world with a collector gets a fresh tap that
    /// starts at the collector's newest event.
    /// </summary>
    void MoveTo(World current, WorldEventCollector? collector)
    {
        if (_synced is { } old) Unplug(old);
        (_synced, _syncedCollector) = (current, collector);
        _tap = collector is null ? null : new ReplicaSessionEvents(static () => long.MaxValue);
        _tapCursor = collector?.Log.Next ?? 0;
    }

    /// <summary>
    /// Tells the collector and the tap which streams this host wants.
    /// </summary>
    void Subscribe(WorldEventCollector collector)
    {
        collector.LocalWanted = _wanted;
        _tap!.Want(EventStreams.All, false);
        _tap.Want(_wanted | EventStreams.Notices, true);
    }

    /// <summary>
    /// Plugs the queues of the wanted streams into <paramref name="target"/>.
    /// </summary>
    void Plug(World target)
    {
        target.Sounds = Choose(EventStreams.Sounds, _sounds);
        target.BloodMarks = Choose(EventStreams.Blood, _blood);
        target.BlockSparks = Choose(EventStreams.Sparks, _sparks);
        target.Floaters = Choose(EventStreams.Floaters, _floaters);
        target.CombatHitFeed = Choose(EventStreams.Hits, _hits);
    }

    /// <summary>
    /// <paramref name="queue"/> when <paramref name="stream"/> is wanted, else null (the world records nothing).
    /// </summary>
    ConcurrentQueue<T>? Choose<T>(EventStreams stream, ConcurrentQueue<T> queue) => (_wanted & stream) != 0 ? queue : null;

    /// <summary>
    /// Takes this session's queues out of a world it leaves (a queue somebody else plugged stays).
    /// </summary>
    void Unplug(World old)
    {
        if (ReferenceEquals(old.Sounds, _sounds)) old.Sounds = null;
        if (ReferenceEquals(old.BloodMarks, _blood)) old.BloodMarks = null;
        if (ReferenceEquals(old.BlockSparks, _sparks)) old.BlockSparks = null;
        if (ReferenceEquals(old.Floaters, _floaters)) old.Floaters = null;
        if (ReferenceEquals(old.CombatHitFeed, _hits)) old.CombatHitFeed = null;
        if (old.EventCollector is { } collector) collector.LocalWanted = EventStreams.None;
    }

    #endregion

    #region Tap

    /// <summary>
    /// While the world has a collector: the first seat's events, read from the collector's log.
    /// </summary>
    ReplicaSessionEvents? _tap;

    /// <summary>
    /// The number of the first log entry this has not read.
    /// </summary>
    long _tapCursor;

    /// <summary>
    /// The collector's events for the first seat that this has not read yet, handed to <see cref="_tap"/>; null while the world has no collector.
    /// </summary>
    ReplicaSessionEvents? Tap()
    {
        if (_tap is not { } tap || _synced?.EventCollector is not { } collector) return null;
        if (collector.Log.Next == _tapCursor) return tap;

        var viewer = new EventViewer(FirstFaction(collector.World), 0, _wanted | EventStreams.Notices, null);
        foreach (var entry in collector.Log.Since(_tapCursor, out _tapCursor))
        {
            tap.Feed([.. entry.Events
                .Where(viewer.Admits)
                .Select(e => e is FloaterWorldEvent floater ? floater.ForViewer(viewer) : e)]);
        }

        return tap;
    }

    /// <summary>
    /// The first human faction's position in the world's faction list.
    /// </summary>
    static int FirstFaction(World server) => server.Players.Factions.Count > 0 ? server.Players.Factions[0].Index : -1;

    #endregion

    #region Taking

    /// <inheritdoc />
    public bool TryTakeSound(out SoundEvent sound)
    {
        Sync();
        return Tap() is { } tap ? tap.TryTakeSound(out sound) : _sounds.TryDequeue(out sound);
    }

    /// <inheritdoc />
    public bool TryTakeBloodMark(out BloodMark mark)
    {
        Sync();
        return Tap() is { } tap ? tap.TryTakeBloodMark(out mark) : _blood.TryDequeue(out mark);
    }

    /// <inheritdoc />
    public bool TryTakeBlockSpark(out CharacterId who)
    {
        Sync();
        return Tap() is { } tap ? tap.TryTakeBlockSpark(out who) : _sparks.TryDequeue(out who);
    }

    /// <inheritdoc />
    public bool TryTakeFloater(out Floater floater)
    {
        Sync();
        return Tap() is { } tap ? tap.TryTakeFloater(out floater) : _floaters.TryDequeue(out floater);
    }

    /// <inheritdoc />
    public bool TryTakeCombatHit(out CombatHit hit)
    {
        Sync();
        return Tap() is { } tap ? tap.TryTakeCombatHit(out hit) : _hits.TryDequeue(out hit);
    }

    /// <inheritdoc />
    public IReadOnlyList<string> TakeMessages()
    {
        Sync();
        return Tap() is { } tap ? tap.TakeMessages() : world().TakeMessages();
    }

    /// <inheritdoc />
    public IReadOnlyList<SaidLine> TakeSaid()
    {
        Sync();
        return Tap() is { } tap ? tap.TakeSaid() : world().TakeSaid();
    }

    /// <inheritdoc />
    public IReadOnlyList<KnockoutNotice> TakeKnockouts()
    {
        Sync();
        if (Tap() is { } tap) return tap.TakeKnockouts();

        return [.. WorldEventSources.TakeKnockouts(world()).Select(k => k.Notice)];
    }

    /// <inheritdoc />
    public bool TryTakeModFaultNotice(out string notice)
    {
        Sync();
        return Tap() is { } tap ? tap.TryTakeModFaultNotice(out notice) : world().TryTakeModFaultNotice(out notice);
    }

    #endregion
}
