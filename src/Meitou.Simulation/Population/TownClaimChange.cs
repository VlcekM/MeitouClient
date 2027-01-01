namespace Meitou.Simulation.Population;

/// <summary>
/// A town whose claim changed (<see cref="PopulationSystem.ClaimTown"/>): the world's tick, the town (a position in the population's site list), the
/// mod whose claim it is, the claim before and now (null: none), the owner before and now (a position in the faction list, -1 none), and the
/// unloaded platoons left homeless by a change that makes the residents afresh, which go unless an observer moves them
/// (<see cref="PopulationSystem.RehomePlatoon"/>).
/// </summary>
public readonly record struct TownClaimChange(long Tick, int Site, string Mod, TownClaim? From, TownClaim? To, int FromFaction, int ToFaction,
    IReadOnlyList<int> Homeless);
