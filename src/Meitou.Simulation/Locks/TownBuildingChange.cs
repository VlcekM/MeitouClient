namespace Meitou.Simulation.Locks;

/// <summary>
/// A town building a code mod damaged (<see cref="FixtureRegistry.DamageBuilding"/>): the world's tick, the building's key, its condition now (0 to
/// 1 of whole; 0: it becomes a ruin right after this notice), the condition it lost and the attacking faction (-1: none named).
/// </summary>
public readonly record struct TownBuildingDamage(long Tick, string Building, float Condition, float Amount, int Attacker);

/// <summary>
/// A town building that became a ruin or stood up again (<see cref="FixtureRegistry.IsDestroyed"/>): the world's tick, the building's key and
/// whether it is a ruin now.
/// </summary>
public readonly record struct TownBuildingRuin(long Tick, string Building, bool Destroyed);

/// <summary>
/// A system that hears of town buildings damaged by code mods and of every town building of a registered town that becomes a ruin or stands up
/// again once the world is ready: a code mod's <see cref="FixtureRegistry.SetRuined"/> or damage, and a town override's housing (docs/modding.md
/// "Damaging town buildings"); not the state a load restores, and not the player's own buildings (their construction sites). Called serially on
/// the tick thread, in system order, after the change; it may read the world and change its own state. One that throws is disabled for that world,
/// and the fault enters the state hash. Engine API, not in the original.
/// </summary>
public interface ITownBuildingObserver : ITickSystem
{
    /// <summary>
    /// A code mod damaged a town building.
    /// </summary>
    void BuildingDamaged(World world, in TownBuildingDamage damage);

    /// <summary>
    /// A town building became a ruin or stood up again.
    /// </summary>
    void BuildingRuinChanged(World world, in TownBuildingRuin ruin);
}
