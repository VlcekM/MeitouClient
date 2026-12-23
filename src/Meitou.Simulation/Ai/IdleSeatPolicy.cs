using Meitou.Data.World;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;

namespace Meitou.Simulation.Ai;

/// <summary>
/// A chair or throne the autonomous AI considers (not a player's order, job or a mod's explicit SitOn).
/// <see cref="Seat"/> is the same id as ProductionSystem.SitOn accepts for a built or registered town seat; null for unregistered layout furniture.
/// </summary>
public readonly record struct IdleSeatAsk(long Tick, CharacterId Character, string? Seat, string Building, HomeSpot Spot, bool Allowed);

/// <summary>
/// A system that can reserve furniture against autonomous sitting, reigning, bar relaxation and staying home. Implementations keep their own
/// reservations by seat id; every filter is asked in system order and any refusal wins. Explicit orders and ProductionSystem.SitOn are unaffected.
/// Read-only, deterministic, quick and thread-safe: asked from the serial and parallel phases. A throwing filter is disabled from the next tick.
/// </summary>
public interface IIdleSeatFilter : ITickSystem
{
    /// <summary>
    /// Whether the character may autonomously select or retain this seat.
    /// </summary>
    bool Allows(World world, in IdleSeatAsk ask);
}

/// <summary>
/// The autonomous seat policy, shared by discovery, claims and act-out. Explicit operators are noted serially before the AI thinks, so a
/// walking operator reserves its seat just as a seated operator does. The index is derived, not saved or hashed.
/// </summary>
sealed class IdleSeatPolicy : IHookHolder
{
    /// <summary>
    /// The registered code mod filters.
    /// </summary>
    readonly ParallelHooks<IIdleSeatFilter> _hooks = new(0x49534541, "idle seat filter");

    /// <summary>
    /// The sites with an explicit operator.
    /// </summary>
    readonly HashSet<string> _operators = new(StringComparer.Ordinal);

    /// <summary>
    /// The town seats operated through a code mod's row.
    /// </summary>
    readonly HashSet<string> _modOperators = new(StringComparer.Ordinal);

    /// <summary>
    /// Layout piece keys (<see cref="HomeSpot.Piece"/>) whose town machines are at <c>max operators</c> from explicit operators.
    /// </summary>
    readonly HashSet<string> _fullWorkstations = new(StringComparer.Ordinal);

    /// <summary>
    /// Scratch counter of explicit operators per <c>townwork:</c> site during <see cref="StampOperators"/>.
    /// </summary>
    readonly Dictionary<string, int> _workstationCounts = new(StringComparer.Ordinal);

    /// <summary>
    /// Registers a system that implements the filter.
    /// </summary>
    public void Register(ITickSystem system, int systemIndex) => _hooks.Register(system, systemIndex);

    /// <summary>
    /// Hashes the filters that faulted.
    /// </summary>
    public void HashFaults(ref StateHasher hash) => _hooks.HashFaults(ref hash);

    /// <summary>
    /// Stamps operators once in the serial schedule, including those still walking to their site.
    /// </summary>
    internal void StampOperators(World world)
    {
        _operators.Clear();
        _modOperators.Clear();
        _fullWorkstations.Clear();
        bool sharedSeats = world.Furniture.HasSharedSeats;
        if (world.Machines.Count == 0 && !sharedSeats) return;

        _workstationCounts.Clear();
        var table = world.Characters;
        foreach (int i in table.Slots(ColdColumn.Operator))
        {
            if (!table.Next[i].Alive || table.Next[i].Task != (byte)CharacterTask.Operate
                || table.Cold(i) is not { OperateSite: { } site } cold)
                continue;

            _operators.Add(site);
            if (cold.Running is { } run && (int)run.Row >= SimulationExtensions.FirstModCode) _modOperators.Add(site);
            if (sharedSeats) world.Furniture.ReserveOperatorSeat(world, i, site);

            if (Production.ProductionSystem.IsTownWork(site)
                && Production.ProductionSystem.OnOperateTask(in table.Next[i], cold, site, world.Machines.Find(site)))
            {
                _workstationCounts[site] = _workstationCounts.GetValueOrDefault(site) + 1;
            }
        }

        foreach (var (site, count) in _workstationCounts)
        {
            int max = world.Machines.Find(site)?.Data.MaxOperators ?? 1;
            if (count >= max) _fullWorkstations.Add(Production.ProductionSystem.WorkplaceKey(site));
        }
    }

    /// <summary>
    /// Whether a built piece may be offered for idle sitting: the piece itself and its containing building must be standing and public,
    /// and the containing building must not have all its doors locked. PublicUse is the separate production permission, not this rule.
    /// </summary>
    internal static bool BuiltSeatOpen(World world, BuildSite site)
    {
        if (!site.Complete || site.Destroyed || site.Hibernated || !site.Public) return false;

        var building = site.Parent is { } parent ? world.Buildings.Find(parent) : site;
        return building is { Complete: true, Destroyed: false, Hibernated: false, Public: true } && !world.Fixtures.AllDoorsLocked(building.Id);
    }

    /// <summary>
    /// Whether an autonomous claim remains eligible. The public flag of a built piece never overrides its parent's privacy, and a filter
    /// cannot override a refusal. A placed town's resident furniture keeps its original ownership rules, including furniture in private homes.
    /// </summary>
    internal bool Allows(World world, CharacterId character, TownBuilding building, in HomeSpot spot)
    {
        if (spot.Kind == HomeSpotKind.Workstation)
            return spot.Piece is not { } piece || _fullWorkstations.Count == 0 || !_fullWorkstations.Contains(piece);
        if (spot.Kind is not (HomeSpotKind.Chair or HomeSpotKind.ThroneSeat or HomeSpotKind.Training)) return true;
        bool sharedSeat = spot.Kind is HomeSpotKind.Chair or HomeSpotKind.ThroneSeat && world.Furniture.IsSharedSeat(spot.Record);
        if (building.RuntimeKey is { } key && !BuiltSeatFree(world, key, sharedSeat)) return false;

        if (spot.Kind is not (HomeSpotKind.Chair or HomeSpotKind.ThroneSeat)) return true;
        if (!_hooks.Active && (sharedSeat || _modOperators.Count == 0)) return true;

        string? seat = FixtureRegistry.SeatKeyOf(building, spot);
        if (!sharedSeat && seat is not null && _modOperators.Contains(seat)) return false;

        bool allowed = true;
        for (int i = 0; i < _hooks.Count; i++)
        {
            if (!_hooks.Asked(i, world.Tick)) continue;

            var ask = new IdleSeatAsk(world.Tick, character, seat, building.Key, spot, allowed);
            allowed &= Ask(world, i, ask);
        }

        return allowed;
    }

    /// <summary>
    /// Whether the built piece <paramref name="key"/> stands open to idle sitting (<see cref="BuiltSeatOpen"/>) with no explicit operator.
    /// </summary>
    bool BuiltSeatFree(World world, string key, bool sharedSeat) =>
        world.Buildings.Find(key) is { } site && BuiltSeatOpen(world, site) && (sharedSeat || !_operators.Contains(key));

    /// <summary>
    /// A filter's answer, with a failure leaving the previous verdict unchanged.
    /// </summary>
    bool Ask(World world, int i, in IdleSeatAsk ask)
    {
        try
        {
            return _hooks[i].Allows(world, ask);
        }
        catch (Exception e)
        {
            _hooks.Threw(i, ask.Tick, e);
            return ask.Allowed;
        }
    }
}
