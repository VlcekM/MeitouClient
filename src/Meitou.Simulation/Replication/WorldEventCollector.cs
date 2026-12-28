using System.Collections.Concurrent;
using System.Numerics;
using Meitou.Simulation.Combat;

namespace Meitou.Simulation.Replication;

/// <summary>
/// A server world's collector of what the host drains from the world's queues in a single player's game (docs/replication.md "World events"):
/// it plugs its own queues into the world for the streams somebody wants, and at the end of each tick (and in a paused step and when a send is
/// made, for what was posted between ticks) empties them into one immutable list of <see cref="WorldEvent"/>s stamped with their tick, each with
/// its place and its audience, kept in <see cref="Log"/>. Nothing else may drain those queues of a world that has a collector: the host's own sink reads the log
/// instead (<c>Meitou.Game.Host.WorldSessionEvents</c>). Display only: nothing in the simulation reads the events, so they cannot change a run.
/// </summary>
public sealed class WorldEventCollector
{
    #region Streams wanted

    /// <summary>
    /// The streams the connected clients want together (<see cref="Wanted"/>), as the <see cref="EventStreams"/> number.
    /// </summary>
    int _clientWanted;

    /// <summary>
    /// The streams the server's own host wants (<see cref="LocalWanted"/>).
    /// </summary>
    int _localWanted;

    /// <summary>
    /// The streams an active replay recorder wants (<see cref="ReplayWanted"/>).
    /// </summary>
    int _replayWanted;

    /// <summary>
    /// The world's sound queue while sounds are wanted.
    /// </summary>
    readonly ConcurrentQueue<SoundEvent> _sounds = new();

    /// <summary>
    /// The world's blood queue while blood is wanted.
    /// </summary>
    readonly ConcurrentQueue<BloodMark> _blood = new();

    /// <summary>
    /// The world's parry queue while sparks are wanted.
    /// </summary>
    readonly ConcurrentQueue<CharacterId> _sparks = new();

    /// <summary>
    /// The world's floater queue while floaters are wanted.
    /// </summary>
    readonly ConcurrentQueue<Floater> _floaters = new();

    /// <summary>
    /// The world's hit feed while hits are wanted.
    /// </summary>
    readonly ConcurrentQueue<CombatHit> _hits = new();

    /// <summary>
    /// Makes the collector of <paramref name="world"/>, which it becomes <see cref="World.EventCollector"/> of; it collects no stream until one is
    /// wanted (the notices always).
    /// </summary>
    public WorldEventCollector(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        World = world;
        world.EventCollector = this;
    }

    /// <summary>
    /// The world it collects for.
    /// </summary>
    public World World { get; }

    /// <summary>
    /// The events collected so far, for the readers.
    /// </summary>
    public WorldEventLog Log { get; } = new();

    /// <summary>
    /// What a loose sound file of a mod is called on the wire; set before mods post any (null: they are dropped, as no replica can find them).
    /// </summary>
    public IModSoundAssets? Assets { get; set; }

    /// <summary>
    /// The streams the connected clients want together (their <see cref="EventViewer.Wanted"/> or-ed): set by the hub whenever it changes. A
    /// stream nobody wants is not collected, as a queue left null records nothing.
    /// </summary>
    public EventStreams Wanted
    {
        get => (EventStreams)Volatile.Read(ref _clientWanted);
        set
        {
            Volatile.Write(ref _clientWanted, (int)value);
            Plug();
        }
    }

    /// <summary>
    /// The streams the server's own host wants (a listen server shows its player the same events); set by its session.
    /// </summary>
    public EventStreams LocalWanted
    {
        get => (EventStreams)Volatile.Read(ref _localWanted);
        set
        {
            Volatile.Write(ref _localWanted, (int)value);
            Plug();
        }
    }

    /// <summary>
    /// The streams an active replay recorder wants (independent of connected clients and the local host).
    /// </summary>
    public EventStreams ReplayWanted
    {
        get => (EventStreams)Volatile.Read(ref _replayWanted);
        set
        {
            Volatile.Write(ref _replayWanted, (int)value);
            Plug();
        }
    }

    /// <summary>
    /// Plugs the queues of the wanted streams into the world and unplugs the others, which are emptied.
    /// </summary>
    void Plug()
    {
        var wanted = Wanted | LocalWanted | ReplayWanted;
        World.Sounds = Choose(wanted, EventStreams.Sounds, _sounds);
        World.BloodMarks = Choose(wanted, EventStreams.Blood | EventStreams.Bursts, _blood);
        World.BlockSparks = Choose(wanted, EventStreams.Sparks, _sparks);
        World.Floaters = Choose(wanted, EventStreams.Floaters, _floaters);
        World.CombatHitFeed = Choose(wanted, EventStreams.Hits, _hits);
    }

    /// <summary>
    /// <paramref name="queue"/> when any of <paramref name="stream"/> is in <paramref name="wanted"/>, else null with the queue emptied.
    /// </summary>
    static ConcurrentQueue<T>? Choose<T>(EventStreams wanted, EventStreams stream, ConcurrentQueue<T> queue)
    {
        if ((wanted & stream) != 0) return queue;

        queue.Clear();
        return null;
    }

    #endregion

    #region Sends

    /// <summary>
    /// The number of the first log entry no send has taken.
    /// </summary>
    long _sealed;

    /// <summary>
    /// The log entry the last <see cref="Seal"/> started from: a send that is then not made hands it to <see cref="Reopen"/>.
    /// </summary>
    public long SealedFrom { get; private set; }

    /// <summary>
    /// Serial, after the publish a send is made from: the events of every tick since the previous send (what was posted between ticks too),
    /// for the clients' segments (<see cref="WorldEventSend.Segment"/>).
    /// </summary>
    public WorldEventSend Seal()
    {
        Sweep();
        SealedFrom = _sealed;
        var ticks = Log.Since(_sealed, out _sealed);
        if (ticks.Count == 0) return new WorldEventSend(World.Tick, [], Assets);
        if (ticks.Count == 1 && ticks[0].Events is WorldEvent[] single) return new WorldEventSend(World.Tick, single, Assets);

        int total = 0;
        for (int i = 0; i < ticks.Count; i++) total += ticks[i].Events.Count;

        var events = new WorldEvent[total];
        int offset = 0;
        for (int i = 0; i < ticks.Count; i++)
        {
            var batch = ticks[i].Events;
            for (int j = 0; j < batch.Count; j++) events[offset++] = batch[j];
        }

        return new WorldEventSend(World.Tick, events, Assets);
    }

    /// <summary>
    /// Serial: the next <see cref="Seal"/> takes again the events of the seal that started at <paramref name="from"/> (<see cref="SealedFrom"/>), for a
    /// send that was abandoned; what the log no longer holds is lost.
    /// </summary>
    public void Reopen(long from)
    {
        if (from < _sealed) _sealed = from;
    }

    #endregion

    #region Per tick

    /// <summary>
    /// Reusable buffer filled during <see cref="Collect"/> before copying non-empty batches into the log.
    /// </summary>
    readonly List<WorldEvent> _scratch = [];

    /// <summary>
    /// Serial, at the end of a tick (<see cref="World.RunTick(bool, bool)"/>, before the tick count moves on): the events of the tick, stamped
    /// with the tick of the snapshot that shows them.
    /// </summary>
    internal void EndTick(World world) => Collect(world, world.Tick + 1);

    /// <summary>
    /// Serial, between ticks (a paused step, or a send is being made): what was posted since the last tick ended (a mod's sound, a message
    /// of a paused game), stamped with the tick the world shows now.
    /// </summary>
    public void Sweep() => Collect(World, World.Tick);

    /// <summary>
    /// Empties every queue into one list stamped <paramref name="stamp"/> and adds it to the log.
    /// </summary>
    void Collect(World world, long stamp)
    {
        _scratch.Clear();
        DrainSounds(world, stamp, _scratch);
        DrainBlood(stamp, _scratch);
        DrainSparks(world, stamp, _scratch);
        DrainFloaters(stamp, _scratch);
        DrainHits(stamp, _scratch);
        DrainMessages(world, stamp, _scratch);
        DrainSaid(world, stamp, _scratch);
        DrainKnockouts(world, stamp, _scratch);
        DrainFaults(world, stamp, _scratch);
        if (_scratch.Count == 0) return;

        Log.Add(stamp, _scratch.ToArray());
        _scratch.Clear();
    }

    #endregion

    #region Sounds

    /// <summary>
    /// The number the next posted sound's playback gets (0 means none).
    /// </summary>
    uint _lastHandleId;

    /// <summary>
    /// The stops mods asked for, from any thread, not yet made events of.
    /// </summary>
    readonly ConcurrentQueue<(uint Id, float Fade)> _stops = new();

    /// <summary>
    /// The sound kinds that sound on the interface of the player they belong to, not at a place.
    /// </summary>
    static bool IsInterfaceKind(SoundKind kind) =>
        kind is SoundKind.ShacklesOn or SoundKind.ShacklesOff or SoundKind.BountyPaid or SoundKind.DismantleDone or SoundKind.ReleasedFromPrison
            or SoundKind.PostedInterface;

    /// <summary>
    /// The sounds, then the stops of the mods' sounds.
    /// </summary>
    void DrainSounds(World world, long stamp, List<WorldEvent> into)
    {
        while (_sounds.TryDequeue(out var sound))
        {
            if (SoundOf(world, stamp, in sound) is { } made) into.Add(made);
        }
        while (_stops.TryDequeue(out var stop)) into.Add(new SoundStopWorldEvent(stamp, stop.Id, stop.Fade));
    }

    /// <summary>
    /// The event of a sound; null when it plays nothing (a mod's stopped before, a loose file no replica can find, a character that is gone).
    /// </summary>
    SoundWorldEvent? SoundOf(World world, long stamp, in SoundEvent sound)
    {
        if (sound.Posted is { Loose: true } loose && (Assets?.IdOf(loose.Event) is null)) return null;
        if (HandleIdOf(sound) is not { } handleId) return null;

        if (sound.Kind == SoundKind.Traded)
            return new SoundWorldEvent(stamp, EventAudience.OfSeat(sound.TradingSeat), in sound, handleId);

        // Character_Pick_Up_Ground plays 2D UI-mixer sounds (Inventory_Open + an item sound, no 3D attenuation), so scope it to the picker's faction.
        if (sound.Kind == SoundKind.PickedUp)
            return FactionOf(world, sound.Subject) is { } picker
                ? new SoundWorldEvent(stamp, EventAudience.OfFaction(picker), sound.Position, in sound, handleId)
                : null;

        if (IsInterfaceKind(sound.Kind))
            return InterfaceAudience(world, sound) is { } audience ? new SoundWorldEvent(stamp, audience, in sound, handleId) : null;

        var at = sound.Kind == SoundKind.Posted && !sound.Subject.IsNone ? PositionOf(world, sound.Subject) : sound.Position;
        return at is { } place ? new SoundWorldEvent(stamp, EventAudience.Public, place, in sound, handleId) : null;
    }

    /// <summary>
    /// The playback number of a mod's sound, which a stop will name (0 for a sound without a handle); null when the mod stopped it already.
    /// </summary>
    uint? HandleIdOf(in SoundEvent sound)
    {
        if (sound.Handle is not { } handle) return 0;

        uint id = ++_lastHandleId;
        return handle.Bind(fade => _stops.Enqueue((id, fade))) ? id : null;
    }

    /// <summary>
    /// The audience of an interface sound: the human faction of its subject; <see cref="EventAudience.Public"/> only for a code mod's
    /// <see cref="SoundKind.PostedInterface"/> (which has no subject); null when a player-scoped interface sound has no live human faction subject,
    /// so it is dropped rather than broadcast to every client.
    /// </summary>
    static EventAudience? InterfaceAudience(World world, in SoundEvent sound) =>
        FactionOf(world, sound.Subject) is { } faction ? EventAudience.OfFaction(faction)
        : sound.Kind == SoundKind.PostedInterface ? EventAudience.Public
        : null;

    #endregion

    #region Marks, sparks, floaters and hits

    /// <summary>
    /// The blood marks; only the bursts when no one wants the whole stream (the clients that derive their blood take the bursts alone).
    /// </summary>
    void DrainBlood(long stamp, List<WorldEvent> into)
    {
        bool all = ((Wanted | LocalWanted | ReplayWanted) & EventStreams.Blood) != 0;
        while (_blood.TryDequeue(out var mark))
        {
            if (all || mark.Kind == BloodMarkKind.Explosion) into.Add(new BloodWorldEvent(stamp, in mark));
        }
    }

    /// <summary>
    /// The parries, each placed at its character (the queue holds only its id); one whose character is gone is dropped, as the host would find no
    /// weapon to spark.
    /// </summary>
    void DrainSparks(World world, long stamp, List<WorldEvent> into)
    {
        while (_sparks.TryDequeue(out var who))
        {
            if (PositionOf(world, who) is { } at) into.Add(new SparkWorldEvent(stamp, who, at));
        }
    }

    /// <summary>
    /// The floaters.
    /// </summary>
    void DrainFloaters(long stamp, List<WorldEvent> into)
    {
        while (_floaters.TryDequeue(out var floater)) into.Add(new FloaterWorldEvent(stamp, in floater));
    }

    /// <summary>
    /// The resolved hits.
    /// </summary>
    void DrainHits(long stamp, List<WorldEvent> into)
    {
        while (_hits.TryDequeue(out var hit)) into.Add(new HitWorldEvent(stamp, in hit));
    }

    #endregion

    #region Notices

    /// <summary>
    /// The messages of every human faction, each for its own.
    /// </summary>
    static void DrainMessages(World world, long stamp, List<WorldEvent> into)
    {
        foreach (var faction in world.Players.Factions)
        {
            if (!faction.Exists) continue;

            foreach (string message in world.TakeMessages(faction))
                into.Add(new MessageWorldEvent(stamp, EventAudience.OfFaction(faction.Index), message));
        }
    }

    /// <summary>
    /// The dialogue log's lines.
    /// </summary>
    static void DrainSaid(World world, long stamp, List<WorldEvent> into)
    {
        foreach (var line in world.TakeSaid())
        {
            if (FactionOf(world, line.Viewer) is { } faction) into.Add(new SaidWorldEvent(stamp, EventAudience.OfFaction(faction), in line));
            else if (PositionOf(world, line.Speaker) is { } at) into.Add(new SaidWorldEvent(stamp, at, in line));
            else into.Add(new SaidWorldEvent(stamp, EventAudience.Public, in line));
        }
    }

    /// <summary>
    /// The stealth knock-outs of the players' characters, each for its faction.
    /// </summary>
    static void DrainKnockouts(World world, long stamp, List<WorldEvent> into)
    {
        foreach (var (notice, faction) in WorldEventSources.TakeKnockouts(world))
        {
            var audience = faction >= 0 ? EventAudience.OfFaction(faction) : EventAudience.Public;
            into.Add(new KnockoutWorldEvent(stamp, audience, in notice));
        }
    }

    /// <summary>
    /// The notices about the mods' systems that stopped.
    /// </summary>
    static void DrainFaults(World world, long stamp, List<WorldEvent> into)
    {
        while (world.TryTakeModFaultNotice(out string notice)) into.Add(new FaultWorldEvent(stamp, notice));
    }

    #endregion

    #region Characters

    /// <summary>
    /// Where character <paramref name="id"/> stands as of the last tick; null when it is gone or none.
    /// </summary>
    static Vector3? PositionOf(World world, CharacterId id)
    {
        var table = world.Characters;
        return table.IsAlive(id) ? table.Previous[id.Slot].Position : null;
    }

    /// <summary>
    /// The human faction character <paramref name="id"/> belongs to; null for none, a character that is gone and one of no human faction.
    /// </summary>
    static int? FactionOf(World world, CharacterId id)
    {
        var table = world.Characters;
        if (!table.IsAlive(id)) return null;

        return world.Players.OfCharacter(table.Cold(id.Slot))?.Index;
    }

    #endregion
}
