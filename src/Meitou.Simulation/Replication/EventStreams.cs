namespace Meitou.Simulation.Replication;

/// <summary>
/// The world's event streams a client can turn on: what a host plugs a queue into the world for today (docs/replication.md "World events").
/// A stream nobody wants is not collected, as a queue left null records nothing.
/// </summary>
[Flags]
public enum EventStreams : byte
{
    /// <summary>
    /// No stream.
    /// </summary>
    None = 0,

    /// <summary>
    /// The sounds (<see cref="World.Sounds"/>), the mods' posted ones with their stops.
    /// </summary>
    Sounds = 1,

    /// <summary>
    /// The blood on the ground (<see cref="World.BloodMarks"/>); off with the game's <c>Blood</c> setting.
    /// </summary>
    Blood = 2,

    /// <summary>
    /// The parries' sparks (<see cref="World.BlockSparks"/>).
    /// </summary>
    Sparks = 4,

    /// <summary>
    /// The floating numbers and words (<see cref="World.Floaters"/>).
    /// </summary>
    Floaters = 8,

    /// <summary>
    /// The resolved hits of the mods' hit feed (<see cref="World.CombatHitFeed"/>).
    /// </summary>
    Hits = 16,

    /// <summary>
    /// The notices: a faction's messages, the dialogue log's lines, the stealth knock-outs and the mod fault notices. Always collected on a server.
    /// </summary>
    Notices = 32,

    /// <summary>
    /// Not a stream but a promise: the client makes the combat sounds, the parries' sparks and the blood marks of the characters it sees itself,
    /// from the snapshots (<c>ReplicaDerivedEvents</c>, docs/replication.md "Derived effects"), so the server leaves those kinds out of its
    /// segments and, for this client, collects no blood or sparks (<see cref="EventStreamsExtensions.Collected"/>).
    /// </summary>
    Derived = 64,

    /// <summary>
    /// The luckyren bursts (<see cref="BloodMarkKind.Explosion"/>) of the blood stream alone, which no client can derive: what a client that sets
    /// <see cref="Derived"/> gets of <see cref="Blood"/>.
    /// </summary>
    Bursts = 128,

    /// <summary>
    /// Every stream.
    /// </summary>
    All = Sounds | Blood | Sparks | Floaters | Hits | Notices | Derived | Bursts,
}

/// <summary>
/// What the server does with a client's wanted streams.
/// </summary>
public static class EventStreamsExtensions
{
    /// <summary>
    /// What a client's <paramref name="wanted"/> streams make the server collect: as asked, except that a client that derives its effects
    /// (<see cref="EventStreams.Derived"/>) needs no blood marks or sparks, only the bursts a wanted blood stream holds.
    /// </summary>
    public static EventStreams Collected(this EventStreams wanted)
    {
        if ((wanted & EventStreams.Derived) == 0) return wanted;

        var bursts = (wanted & (EventStreams.Blood | EventStreams.Bursts)) != 0 ? EventStreams.Bursts : EventStreams.None;
        return wanted & ~(EventStreams.Blood | EventStreams.Sparks) | bursts;
    }
}

/// <summary>
/// What a <see cref="WorldEvent"/> is; its number is its wire key (append-only).
/// </summary>
public enum WorldEventKind : byte
{
    /// <summary>
    /// A <see cref="SoundEvent"/> (<see cref="SoundWorldEvent"/>).
    /// </summary>
    Sound = 1,

    /// <summary>
    /// A code mod stopped a sound it posted (<see cref="SoundStopWorldEvent"/>).
    /// </summary>
    SoundStop = 2,

    /// <summary>
    /// A <see cref="BloodMark"/> (<see cref="BloodWorldEvent"/>).
    /// </summary>
    Blood = 3,

    /// <summary>
    /// A character parried a blow (<see cref="SparkWorldEvent"/>).
    /// </summary>
    BlockSpark = 4,

    /// <summary>
    /// A <see cref="Floater"/> (<see cref="FloaterWorldEvent"/>).
    /// </summary>
    Floater = 5,

    /// <summary>
    /// A resolved <see cref="Combat.CombatHit"/> (<see cref="HitWorldEvent"/>).
    /// </summary>
    CombatHit = 6,

    /// <summary>
    /// A message for a faction (<see cref="MessageWorldEvent"/>).
    /// </summary>
    Message = 7,

    /// <summary>
    /// A <see cref="SaidLine"/> of the dialogue log (<see cref="SaidWorldEvent"/>).
    /// </summary>
    Said = 8,

    /// <summary>
    /// A <see cref="KnockoutNotice"/> (<see cref="KnockoutWorldEvent"/>).
    /// </summary>
    Knockout = 9,

    /// <summary>
    /// A notice about a mod system that stopped after a fault (<see cref="FaultWorldEvent"/>).
    /// </summary>
    ModFault = 10,
}

/// <summary>
/// Who an event is for.
/// </summary>
public enum EventAudienceKind : byte
{
    /// <summary>
    /// Every client that has the event's place in view (every client for an event without one).
    /// </summary>
    Public,

    /// <summary>
    /// The clients of one human faction (<see cref="EventAudience.Target"/> its position in the world's faction list).
    /// </summary>
    Faction,

    /// <summary>
    /// The client of one seat (<see cref="EventAudience.Target"/> its number).
    /// </summary>
    Seat,
}

/// <summary>
/// Who an event is for (<see cref="EventAudienceKind"/>); it decides which clients are sent the event and is not itself sent.
/// </summary>
public readonly record struct EventAudience(EventAudienceKind Kind, int Target)
{
    /// <summary>
    /// Everyone.
    /// </summary>
    public static EventAudience Public { get; } = new(EventAudienceKind.Public, 0);

    /// <summary>
    /// The human faction at <paramref name="faction"/> in the world's faction list.
    /// </summary>
    public static EventAudience OfFaction(int faction) => new(EventAudienceKind.Faction, faction);

    /// <summary>
    /// The seat <paramref name="seat"/>.
    /// </summary>
    public static EventAudience OfSeat(int seat) => new(EventAudienceKind.Seat, seat);
}
