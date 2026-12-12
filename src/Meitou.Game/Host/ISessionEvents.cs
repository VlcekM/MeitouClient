using Meitou.Simulation;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Replication;

namespace Meitou.Game.Host;

/// <summary>
/// The world's drain-once events as the host takes them: the sounds, the blood on the ground, the parries' sparks, the floating numbers, the mods'
/// hit feed, and the notices (messages, dialogue lines, stealth knock-outs, mod faults). <see cref="WorldSession"/> drains the world's own queues
/// as the host always did; a replica session gets them from the server's event stream and releases each when the tick it shows reaches the
/// event's own (docs/replication.md "World events"). A stream nobody wants records nothing, as a queue left null does.
/// </summary>
public interface ISessionEvents
{
    /// <summary>
    /// The streams some consumer wants now (see <see cref="Want"/>).
    /// </summary>
    EventStreams Wanted { get; }

    /// <summary>
    /// Says that a consumer wants <paramref name="stream"/> (or no longer does): the events of a wanted stream are kept until taken, those of
    /// the others are not recorded. The notices are always kept.
    /// </summary>
    void Want(EventStreams stream, bool wanted);

    /// <summary>
    /// Drops what <paramref name="streams"/> hold, for a consumer that starts afresh (a new world).
    /// </summary>
    void Clear(EventStreams streams);

    /// <summary>
    /// The next sound to play, oldest first; a mod's stop of a sound it posted is applied to its handle on the way.
    /// </summary>
    bool TryTakeSound(out SoundEvent sound);

    /// <summary>
    /// The next blood mark.
    /// </summary>
    bool TryTakeBloodMark(out BloodMark mark);

    /// <summary>
    /// The next character that parried a blow.
    /// </summary>
    bool TryTakeBlockSpark(out CharacterId who);

    /// <summary>
    /// The next floating number or word, its words in this process's language.
    /// </summary>
    bool TryTakeFloater(out Floater floater);

    /// <summary>
    /// The next resolved hit of the mods' hit feed.
    /// </summary>
    bool TryTakeCombatHit(out CombatHit hit);

    /// <summary>
    /// The player's messages since the last call.
    /// </summary>
    IReadOnlyList<string> TakeMessages();

    /// <summary>
    /// The dialogue log's lines since the last call.
    /// </summary>
    IReadOnlyList<SaidLine> TakeSaid();

    /// <summary>
    /// The player's characters' stealth knock-out tries since the last call.
    /// </summary>
    IReadOnlyList<KnockoutNotice> TakeKnockouts();

    /// <summary>
    /// The next notice about a mod's system that stopped after a fault.
    /// </summary>
    bool TryTakeModFaultNotice(out string notice);
}
