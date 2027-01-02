using System.Numerics;

namespace Meitou.Simulation.Progression;

/// <summary>
/// One physical court. Assignments use roster numbers so another court finishing cannot shift either fighter.
/// </summary>
sealed class ArenaPit(int number, Vector3 hub)
{
    /// <summary>
    /// Stable one-based location, including gaps left by blocked lots.
    /// </summary>
    internal int Number { get; } = number;

    /// <summary>
    /// Physical centre used for challenges and spawning.
    /// </summary>
    internal Vector3 Centre { get; } = HubArena.Centre(hub, number);

    /// <summary>
    /// Players waiting for a ranked opponent in this circle.
    /// </summary>
    internal readonly List<ArenaEntry> Queue = [];

    /// <summary>
    /// Tournament participants called here. A zero second slot is a bye.
    /// </summary>
    internal int First, Second;

    /// <summary>
    /// Per-side check-in flags.
    /// </summary>
    internal int Ready;

    /// <summary>
    /// Pending through the NPC spawn tick, then live until the referee releases both fighters.
    /// </summary>
    internal ArenaFight? Fight;

    /// <summary>
    /// A spawned opponent needs a commit before issuing orders.
    /// </summary>
    internal bool Pending;

    /// <summary>
    /// Return the side of a called entrant, excluding spectators and byes.
    /// </summary>
    internal int Side(int entrant)
    {
        if (entrant <= 0) return -1;
        if (First == entrant) return 0;

        return Second == entrant ? 1 : -1;
    }

    /// <summary>
    /// A fighter must still be in the same generation and the same pit.
    /// </summary>
    internal bool Inside(World world, CharacterId id) => world.Characters.TryResolveNext(id, out int slot)
        && HubWorks.InRange(world.Characters.Next[slot].Position, Centre, HubArena.Radius(Number));

    /// <summary>
    /// Do not start an official bout over an existing friendly spar.
    /// </summary>
    internal bool Busy(World world) => Fight != null || world.Players.Sparring.InCircle(world, Centre, HubArena.Radius(Number));

    /// <summary>
    /// Release a pairing without changing another court's draw or queue.
    /// </summary>
    internal void Release() => First = Second = Ready = 0;

    /// <summary>
    /// Stable public identity, current health and the local queue count.
    /// </summary>
    internal ArenaPitView View(World world)
    {
        var bout = Pending ? null : Fight;
        int remaining = bout == null ? 0 : (int)Math.Ceiling((bout.End - world.Tick) * world.TickSeconds);
        return new(Number, First, Second, bout?.Fighters[0].Name ?? "", bout?.Fighters[1].Name ?? "",
            (int)Math.Ceiling(bout?.Health[0] ?? 0), (int)Math.Ceiling(bout?.Health[1] ?? 0), Math.Max(0, remaining), Ready, Queue.Count);
    }
}
