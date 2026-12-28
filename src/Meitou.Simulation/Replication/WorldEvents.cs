using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Combat;

namespace Meitou.Simulation.Replication;

/// <summary>
/// One thing that happened in a tick for the host to show or play (docs/replication.md "World events"): immutable, stamped with the tick of the
/// first snapshot that shows its outcome, placed (an event without a place goes to every client) and addressed. What a single player's host
/// drains from the world's queues, a server's collector (<see cref="WorldEventCollector"/>) makes these of.
/// </summary>
public abstract class WorldEvent
{
    /// <summary>
    /// An event at <paramref name="tick"/> for <paramref name="audience"/>, without a place.
    /// </summary>
    protected WorldEvent(long tick, EventAudience audience)
    {
        Tick = tick;
        Audience = audience;
    }

    /// <summary>
    /// An event at <paramref name="tick"/> for <paramref name="audience"/> at <paramref name="position"/>.
    /// </summary>
    protected WorldEvent(long tick, EventAudience audience, Vector3 position)
        : this(tick, audience)
    {
        Positional = true;
        Position = position;
        Zone = WorldLayout.ZoneOf(position.X, position.Z);
    }

    /// <summary>
    /// The tick of the first snapshot that shows what the event did (the world's tick after the tick it happened in); a replica releases it when
    /// the tick it shows reaches this.
    /// </summary>
    public long Tick { get; }

    /// <summary>
    /// Encoded size assigned by the decoder for queue accounting, zero for locally produced events.
    /// </summary>
    internal int WireBytes { get; set; }

    /// <summary>
    /// Who the event is for.
    /// </summary>
    public EventAudience Audience { get; }

    /// <summary>
    /// Whether the event has a place (<see cref="Position"/>), by which it goes only to the clients that have that zone in view.
    /// </summary>
    public bool Positional { get; }

    /// <summary>
    /// Where it happened; the origin when it has no place.
    /// </summary>
    public Vector3 Position { get; }

    /// <summary>
    /// The zone of <see cref="Position"/>.
    /// </summary>
    public ZoneCoordinate Zone { get; }

    /// <summary>
    /// What the event is.
    /// </summary>
    public abstract WorldEventKind Kind { get; }

    /// <summary>
    /// The stream a client turns on to get it.
    /// </summary>
    public virtual EventStreams Stream => Kind switch
    {
        WorldEventKind.Sound or WorldEventKind.SoundStop => EventStreams.Sounds,
        WorldEventKind.Blood => EventStreams.Blood,
        WorldEventKind.BlockSpark => EventStreams.Sparks,
        WorldEventKind.Floater => EventStreams.Floaters,
        WorldEventKind.CombatHit => EventStreams.Hits,
        _ => EventStreams.Notices,
    };

    /// <summary>
    /// Whether a client that sets <see cref="EventStreams.Derived"/> makes this event itself from the snapshots, so the server does not send it to
    /// it (docs/replication.md "Derived effects").
    /// </summary>
    public virtual bool Derivable => false;
}

/// <summary>
/// A sound-worthy happening (<see cref="World.Sounds"/>); a code mod's carries <see cref="HandleId"/> by which a later
/// <see cref="SoundStopWorldEvent"/> names it.
/// </summary>
public sealed class SoundWorldEvent : WorldEvent
{
    /// <summary>
    /// A sound at <paramref name="position"/>.
    /// </summary>
    public SoundWorldEvent(long tick, EventAudience audience, Vector3 position, in SoundEvent sound, uint handleId)
        : base(tick, audience, position)
    {
        Sound = sound;
        HandleId = handleId;
    }

    /// <summary>
    /// A sound without a place (the interface's), heard wherever the client is.
    /// </summary>
    public SoundWorldEvent(long tick, EventAudience audience, in SoundEvent sound, uint handleId)
        : base(tick, audience)
    {
        Sound = sound;
        HandleId = handleId;
    }

    /// <summary>
    /// The sound; its <see cref="SoundEvent.Handle"/> is the mod's own, null on a replica (the host makes one).
    /// </summary>
    public SoundEvent Sound { get; }

    /// <summary>
    /// The number of the playback a mod's stop names (0: none).
    /// </summary>
    public uint HandleId { get; }

    /// <inheritdoc />
    public override WorldEventKind Kind => WorldEventKind.Sound;

    /// <inheritdoc />
    public override bool Derivable => Sound.Kind is SoundKind.Hit or SoundKind.Down or SoundKind.Alert
        or SoundKind.WallBroken or SoundKind.Shot or SoundKind.BoltStuck;
}

/// <summary>
/// A mod ended a sound it posted (<see cref="SoundHandle.Stop"/>), fading out over <see cref="Fade"/> seconds.
/// </summary>
public sealed class SoundStopWorldEvent(long tick, uint handleId, float fade) : WorldEvent(tick, EventAudience.Public)
{
    /// <summary>
    /// The playback (<see cref="SoundWorldEvent.HandleId"/>).
    /// </summary>
    public uint HandleId { get; } = handleId;

    /// <summary>
    /// The fade-out in seconds.
    /// </summary>
    public float Fade { get; } = fade;

    /// <inheritdoc />
    public override WorldEventKind Kind => WorldEventKind.SoundStop;
}

/// <summary>
/// Blood left on the ground (<see cref="World.BloodMarks"/>); its place is the mark's.
/// </summary>
public sealed class BloodWorldEvent(long tick, in BloodMark mark) : WorldEvent(tick, EventAudience.Public, mark.Position)
{
    /// <summary>
    /// The mark.
    /// </summary>
    public BloodMark Mark { get; } = mark;

    /// <inheritdoc />
    public override WorldEventKind Kind => WorldEventKind.Blood;

    /// <inheritdoc />
    public override EventStreams Stream => Mark.Kind == BloodMarkKind.Explosion ? EventStreams.Blood | EventStreams.Bursts : EventStreams.Blood;

    /// <inheritdoc />
    public override bool Derivable => Mark.Kind != BloodMarkKind.Explosion;
}

/// <summary>
/// A character parried a blow (<see cref="World.BlockSparks"/>), at its place when the tick ended.
/// </summary>
public sealed class SparkWorldEvent(long tick, CharacterId who, Vector3 position) : WorldEvent(tick, EventAudience.Public, position)
{
    /// <summary>
    /// The parrying character.
    /// </summary>
    public CharacterId Who { get; } = who;

    /// <inheritdoc />
    public override WorldEventKind Kind => WorldEventKind.BlockSpark;
}

/// <summary>
/// A floating number or word (<see cref="World.Floaters"/>); its place is the floater's.
/// </summary>
public sealed class FloaterWorldEvent(long tick, in Floater floater) : WorldEvent(tick, EventAudience.Public, floater.Position)
{
    /// <summary>
    /// The floater; on a replica its words are made again from its kind in the replica's language (<see cref="Floater.Phrase"/>).
    /// </summary>
    public Floater Floater { get; } = floater;

    /// <summary>
    /// This event with damage tint flags resolved for <paramref name="viewer"/>, or <c>this</c> when nothing changes.
    /// </summary>
    public FloaterWorldEvent ForViewer(EventViewer viewer)
    {
        var resolved = Floater.ForViewer(viewer.Faction, viewer.Seat, out bool changed);
        return changed ? new FloaterWorldEvent(Tick, in resolved) : this;
    }

    /// <inheritdoc />
    public override WorldEventKind Kind => WorldEventKind.Floater;
}

/// <summary>
/// A resolved hit of the mods' hit feed (<see cref="World.CombatHitFeed"/>), at the victim.
/// </summary>
public sealed class HitWorldEvent(long tick, in CombatHit hit) : WorldEvent(tick, EventAudience.Public, hit.VictimPosition)
{
    /// <summary>
    /// The hit.
    /// </summary>
    public CombatHit Hit { get; } = hit;

    /// <inheritdoc />
    public override WorldEventKind Kind => WorldEventKind.CombatHit;
}

/// <summary>
/// A message for a human faction (<see cref="World.TakeMessages(Player.PlayerFaction)"/>), as the server's text.
/// </summary>
public sealed class MessageWorldEvent(long tick, EventAudience audience, string text) : WorldEvent(tick, audience)
{
    /// <summary>
    /// The message.
    /// </summary>
    public string Text { get; } = text;

    /// <inheritdoc />
    public override WorldEventKind Kind => WorldEventKind.Message;
}

/// <summary>
/// A line of the dialogue log (<see cref="World.TakeSaid"/>): a conversation's goes to the player's faction, an ambient one to whoever has its
/// speaker in view.
/// </summary>
public sealed class SaidWorldEvent : WorldEvent
{
    /// <summary>
    /// A conversation's line for <paramref name="audience"/>.
    /// </summary>
    public SaidWorldEvent(long tick, EventAudience audience, in SaidLine line)
        : base(tick, audience)
    {
        Line = line;
    }

    /// <summary>
    /// An ambient line at the speaker's <paramref name="position"/>.
    /// </summary>
    public SaidWorldEvent(long tick, Vector3 position, in SaidLine line)
        : base(tick, EventAudience.Public, position)
    {
        Line = line;
    }

    /// <summary>
    /// The line.
    /// </summary>
    public SaidLine Line { get; }

    /// <inheritdoc />
    public override WorldEventKind Kind => WorldEventKind.Said;
}

/// <summary>
/// A stealth knock-out of a player's character, for its faction.
/// </summary>
public sealed class KnockoutWorldEvent(long tick, EventAudience audience, in KnockoutNotice notice) : WorldEvent(tick, audience)
{
    /// <summary>
    /// The notice.
    /// </summary>
    public KnockoutNotice Notice { get; } = notice;

    /// <inheritdoc />
    public override WorldEventKind Kind => WorldEventKind.Knockout;
}

/// <summary>
/// A notice that a mod's tick system stopped after a fault (<see cref="World.TryTakeModFaultNotice"/>), for every client.
/// </summary>
public sealed class FaultWorldEvent(long tick, string text) : WorldEvent(tick, EventAudience.Public)
{
    /// <summary>
    /// The notice.
    /// </summary>
    public string Text { get; } = text;

    /// <inheritdoc />
    public override WorldEventKind Kind => WorldEventKind.ModFault;
}
