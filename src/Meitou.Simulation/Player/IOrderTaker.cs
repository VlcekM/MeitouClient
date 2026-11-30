namespace Meitou.Simulation.Player;

/// <summary>
/// A registered system that carries out some orders itself (docs/modding.md "Carriers"; Meitou's): it is handed each tick's due commands, and the
/// commands between ticks while paused, before any system's <see cref="ITickSystem.Inputs"/> sees them, and returns those the systems still get (a
/// carrier's mod takes a move order to its driver and drives instead). Serial, the character table in its inputs phase. A mod's taker that throws
/// is stopped as its tick phases are, and the commands go on as they were.
/// </summary>
public interface IOrderTaker : ITickSystem
{
    /// <summary>
    /// The commands the systems still get: <paramref name="commands"/> itself when it takes none.
    /// </summary>
    IReadOnlyList<SimCommand> Take(World world, IReadOnlyList<SimCommand> commands);
}
