using System.Numerics;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Combat;

/// <summary>
/// The nearest character on a line of fire or a bolt's flight step. In flight, skip the friend just passed and look beyond the last entry
/// (<paramref name="after"/>), up to the first solid surface (<paramref name="limit"/>). Fractions are of the whole segment.
/// </summary>
struct BoltScan(World world, CharacterId shooter, PlayerFaction? clan, Vector3 from, Vector3 segment, int skip = -1, float after = -1, float limit = 1)
{
    /// <summary>
    /// The nearest hull's slot, or -1 while none has been found.
    /// </summary>
    public int Hit = -1;

    /// <summary>
    /// Where the segment enters that hull, or the original limit.
    /// </summary>
    public float Best = limit;

    /// <summary>
    /// Considers one character from the grid query, breaking ties between bodies by slot.
    /// </summary>
    public static void Visit(int other, ref BoltScan scan) => scan.Consider(other);

    /// <summary>
    /// Keeps the closest eligible hull ahead of the last pass.
    /// </summary>
    void Consider(int other)
    {
        if (other == shooter.Slot || other == skip || other == Hit) return;

        var table = world.Characters;
        var state = table.Previous;
        if (!CombatSystem.Shootable(state, table, other)) return;

        var half = CombatSystem.HullHalf(table.Cold(other)!);
        if (!CombatSystem.HitHull(from, segment, state[other].Position, half, out float t)) return;
        if (t <= after || t > Best || t == Best && other >= Hit) return;

        // A protected clan member takes no friendly-fire roll or pass, even in a crowd.
        if (ClanShield.ShieldsFromBolt(world, shooter, clan, other)) return;

        Best = t;
        Hit = other;
    }
}
