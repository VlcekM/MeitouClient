using Meitou.Simulation;
using Meitou.Simulation.Session;

namespace Meitou.Game.Host;

/// <summary>
/// What the game's interface, effects and mods see and do of the simulation, and nothing more: the shown snapshots, the tick to stamp commands
/// with, the one command sink, the clocks and the seat's inputs. <see cref="WorldSession"/> implements it over its own world (single player, a
/// listen host); a replica session implements it over packets, with no world (docs/replication.md "Client session seam").
/// </summary>
public interface ISessionView : ISeatInterest
{
    /// <summary>
    /// The snapshot shown: the one the last simulation tick published (held while ticks run ahead). A new object each time the picture moves on,
    /// as the interface's caches key on it.
    /// </summary>
    WorldSnapshot CurrentSnapshot { get; }

    /// <summary>
    /// The snapshot before <see cref="CurrentSnapshot"/>, for interpolating by <see cref="SimulationAlpha"/>.
    /// </summary>
    WorldSnapshot PreviousSnapshot { get; }

    /// <summary>
    /// The simulation tick the shown snapshot is of.
    /// </summary>
    long ShownTick { get; }

    /// <summary>
    /// Where the frame is between the previous and the current simulation tick.
    /// </summary>
    float SimulationAlpha { get; }

    /// <summary>
    /// Identifies the simulation the session shows: another value after a new game, a load or a resync (never repeated in a process, never 0).
    /// What a cache of per-world state keys on, instead of holding the world and comparing references.
    /// </summary>
    long Epoch { get; }

    /// <summary>
    /// The tick a command is stamped with (<c>Tick = Session.CommandTick</c>) and a once-per-tick throttle compares against: the simulation's live
    /// tick, which is ahead of <see cref="ShownTick"/> while ticks run ahead.
    /// </summary>
    long CommandTick { get; }

    /// <summary>
    /// The world's drain-once events for the host's consumers (sounds, blood, sparks, floaters, hits, notices), in place of the queues a host plugged
    /// into the world (docs/replication.md "World events").
    /// </summary>
    ISessionEvents Events { get; }

    /// <summary>
    /// The one command sink: queues a command for the simulation's next tick (a replica sends it to the server, which stamps its seat).
    /// </summary>
    void Enqueue(SimCommand command);

    /// <summary>
    /// The simulation clock's state: the speed, the pause and the loading hold. Read it; change it through the <c>Request</c> members.
    /// </summary>
    SimulationClock Simulation { get; }

    /// <summary>
    /// The game clock: the hour, the day and the date. Read it.
    /// </summary>
    GameClock Clock { get; }

    /// <summary>
    /// Asks for the game speed (0: a player pause that the speed buttons resume).
    /// </summary>
    void RequestSpeed(double speed);

    /// <summary>
    /// Asks for a player pause that the pause key resumes at the speed before it.
    /// </summary>
    void RequestPause();

    /// <summary>
    /// Asks to resume a paused game at its last speed, or to pause a running one.
    /// </summary>
    void RequestTogglePause();

    /// <summary>
    /// Whether a menu or a modal window asks the game to hold (set each frame); a hold that leaves the speed alone.
    /// </summary>
    bool MenuPauseRequested { get; set; }

    /// <summary>
    /// Whether the game stops for this player's own windows (build mode's pause, the character editor's resume): true for a game of one's own, false
    /// for a shared one, which no one player's window holds.
    /// </summary>
    bool PausesForWindows { get; }
}
