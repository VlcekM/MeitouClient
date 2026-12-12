using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Population;
using static Meitou.Tests.Gameplay.EconomyTests;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// A town of invented houses with cages (and a chest that is no cage) for the tests of the cage index, and the plain scan of the fixtures they compare
/// it with.
/// </summary>
sealed class ScalingCages : IDisposable
{
    /// <summary>
    /// The BUILDING record of a cage: its functionality is <see cref="TownBuildings.CageFunction"/>.
    /// </summary>
    const string CageRecord = "cage-t";

    /// <summary>
    /// The BUILDING record of the chest.
    /// </summary>
    const string ChestRecord = "chest-t";

    /// <summary>
    /// The world, whose town site 0 is registered with the fixtures.
    /// </summary>
    public SimWorld World { get; }

    /// <summary>
    /// The population data of the town.
    /// </summary>
    public PopulationData Data { get; }

    /// <summary>
    /// A world with the town registered and no house yet.
    /// </summary>
    public ScalingCages()
    {
        Data = TradeTests.Data(
            Rec("fn-cage-t", FcsRecordType.BuildingFunctionality, r => r.Ints["function"] = TownBuildings.CageFunction),
            Rec(CageRecord, FcsRecordType.Building, r => r.References["functionality"] = [new FcsReference("fn-cage-t", 0, 0, 0)]),
            Rec(ChestRecord, FcsRecordType.Building, r => r.Bools["is interior furniture"] = true));
        World = new SimWorld(new WorldSettings { Seed = 1 }, new OpenGroundWalkability((_, _) => 0), [new ConstructionSystem(Data)]);
        World.Player.Faction = Data.PlayerFaction;
        World.Fixtures.RegisterSite(World, Data, 0);
    }

    /// <summary>
    /// A house, <paramref name="key"/> its instance id, with <paramref name="cages"/> cages in a row from <paramref name="x"/> and a chest.
    /// </summary>
    public static TownBuilding House(string key, int cages, float x)
    {
        var fixtures = Enumerable.Range(0, cages)
            .Select(k => new TownFixture($"{key}-cage{k}", CageRecord, true, new Vector3(x + k * 40, 300, 10), 0) { Function = TownBuildings.CageFunction })
            .ToList();
        fixtures.Insert(cages / 2, new TownFixture($"{key}-chest", ChestRecord, false, new Vector3(x, 300, 20), 0)
            { Function = TownBuildings.GeneralStorageFunction, StorageWidth = 4, StorageHeight = 4 });
        return new TownBuilding(key, key, key, new Vector3(x, 300, 0), 0, false, false, []) { Fixtures = fixtures };
    }

    /// <summary>
    /// Registers a house in the town.
    /// </summary>
    public void Add(TownBuilding house) => World.Fixtures.RegisterAdded(World, Data, 0, house);

    /// <summary>
    /// Takes a house out of the town again.
    /// </summary>
    public void Remove(TownBuilding house) => World.Fixtures.RemoveBuilding(World, house.Key);

    /// <summary>
    /// The cages by a plain scan of every fixture, in registration order.
    /// </summary>
    public List<Fixture> PlainCages() => [.. World.Fixtures.All.Where(f => f.Kind == FixtureKind.Cage)];

    /// <summary>
    /// Puts the character in the cage as a capture does: the cage names it and it is held in the cage as a prisoner.
    /// </summary>
    public void Imprison(Fixture cage, CharacterId id)
    {
        var cold = World.Characters.Cold(id.Slot)!;
        cage.Occupant = id;
        (cold.InWhat, cold.InSomething) = (cage.Id, HeldState.Imprisoned);
    }

    /// <summary>
    /// Lets the character out of the cage the way a release does: its held state ends, the cage still naming it (a stale occupant, a free cage).
    /// </summary>
    public static void Release(SimWorld world, CharacterId id)
    {
        var cold = world.Characters.Cold(id.Slot)!;
        (cold.InWhat, cold.InSomething) = (null, HeldState.None);
    }

    /// <summary>
    /// Whether the cage's occupant is held there still: it is alive, names the cage and is in a held state.
    /// </summary>
    public static bool IsHeld(SimWorld world, Fixture cage)
    {
        var table = world.Characters;
        var id = cage.Occupant;
        if (id.IsNone || id.Slot >= table.HighWater || !table.Next[id.Slot].Alive || table.Next[id.Slot].Generation != id.Generation) return false;

        return table.Cold(id.Slot) is { } cold && cold.InWhat == cage.Id && cold.InSomething != HeldState.None;
    }

    /// <inheritdoc/>
    public void Dispose() => World.Dispose();
}
