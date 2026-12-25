using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Economy;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Items;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Population;
using Meitou.Simulation.Trading;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// The code mods' stock fill filters (docs/modding.md "Stock fills") asked for a building shop's and a home's fill, on the synthetic town.
/// </summary>
public class StockFillFilterTests
{
    static readonly Vector3 VaultAt = SyntheticTown.Centre + new Vector3(0, 0, 100), HutAt = SyntheticTown.Centre + new Vector3(0, 0, -100);
    static readonly ZoneCoordinate VaultZone = WorldLayout.ZoneOf(VaultAt.X, VaultAt.Z), HutZone = WorldLayout.ZoneOf(HutAt.X, HutAt.Z);
    static readonly string VaultKey = BuildingKey.Of(VaultZone, "vault");

    /// <summary>
    /// Testville (items worth up to 5000) with three books (100) and a core (1000), and two homes held by their level-data template: a vault, the
    /// shop of a trader squad of three whose template takes items up to 500, with two lockable chests; and a hut, whose template takes items up to
    /// 5000 and whose interior the level data does not name. <paramref name="takes"/> false: neither template takes any. <paramref name="squadless"/>:
    /// the vault's template makes no squad and is no trader, so its vendor lists stock the chests when the town is made (the Lost Armoury's, #758).
    /// </summary>
    static PopulationData Data(bool takes = true, bool squadless = false)
    {
        var chest = SyntheticTown.Rec("chest-t", FcsRecordType.Building, "Chest");
        chest.Bools["has lock"] = true;
        chest.Bools["has inventory"] = true;
        var house = SyntheticTown.Rec("house-t", FcsRecordType.Building, "House");
        var book = SyntheticTown.Rec("book-t", FcsRecordType.Item, "Book");
        book.Ints["value"] = 100;
        book.Ints["stackable"] = 10;
        var core = SyntheticTown.Rec("core-t", FcsRecordType.Item, "Core");
        core.Ints["value"] = 1000;
        var idol = SyntheticTown.Rec("idol-t", FcsRecordType.Item, "Idol");
        idol.Ints["value"] = 100000;
        var junk = SyntheticTown.Rec("junk-t", FcsRecordType.Item, "Junk");
        junk.Ints["value"] = 5;
        var vendor = SyntheticTown.Rec("vl-t", FcsRecordType.VendorList, "Junk vendor");
        vendor.References["items"] = [SyntheticTown.Ref("junk-t", 100)];
        var vault = SyntheticTown.Rec("vault-t", FcsRecordType.SquadTemplate, "Vault keeper");
        if (!squadless)
        {
            vault.References["leader"] = [SyntheticTown.Ref("2-t", 1)];
            vault.References["squad"] = [SyntheticTown.Ref("2-t", 2)];
        }

        vault.Bools["is trader"] = !squadless;
        vault.References["vendors"] = [SyntheticTown.Ref("vl-t", 100)];
        vault.Ints["vendors fill total amount"] = 2;
        vault.Ints["item artifacts base value"] = takes ? 500 : 0;
        var hut = SyntheticTown.Rec("hut-t", FcsRecordType.SquadTemplate, "Hut");
        hut.Ints["item artifacts base value"] = takes ? 5000 : 0;
        var artifacts = SyntheticTown.Rec("art-t", FcsRecordType.Artifacts, "Artifacts");
        artifacts.References["items"] = [SyntheticTown.Ref("book-t", 3), SyntheticTown.Ref("core-t", 1)];
        var db = SyntheticTown.Database(overrideFlag: true, extra: [chest, house, book, core, idol, junk, vendor, vault, hut, artifacts],
                changeTown: t =>
        {
            t.References["residents"] = [SyntheticTown.Ref("vault-t", 1), SyntheticTown.Ref("hut-t", 1)];
            t.Ints["item artifacts max value"] = 5000;
        });
        TownFixture Chest(int i) => new($"{VaultKey}/{i}", "chest-t", false, VaultAt, 0)
        {
            Function = TownBuildings.GeneralStorageFunction, StorageWidth = 4, StorageHeight = 4,
        };
        var vaultHome = new TownBuilding("vault", "house-t", "Vault", VaultAt, 0, true, false, [])
        {
            Zone = VaultZone, CanHouse = true, Furnished = true, InteriorLayout = "Vault", HandleSerial = 1, Fixtures = [Chest(0),
                    Chest(1)],
        };
        var hutHome = new TownBuilding("hut", "house-t", "Hut", HutAt, 0, false, false, []) { Zone = HutZone, CanHouse = true, Furnished = true,
                HandleSerial = 2 };
        return PopulationData.Create(db, [new TownPlacement("inst", "30-t", SyntheticTown.Centre, null)],
            buildings: new Dictionary<string, List<TownBuilding>> { ["inst"] = [vaultHome, hutHome] });
    }

    /// <summary>
    /// A world on <paramref name="data"/> with the population, movement and <paramref name="parts"/>, and the <paramref name="extra"/> systems.
    /// </summary>
    static SimWorld World(PopulationData data, StandardParts parts = 0, params ITickSystem[] extra)
    {
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var world = new SimWorld(new WorldSettings { Seed = 7, PublishSnapshots = false }, walk,
            SyntheticTown.Standard(data, walk, StandardParts.Population | StandardParts.Movement | parts,
                    new PopulationSettings { CheckEveryTicks = 1, UnloadGraceSeconds = 1 }).Systems.Concat(extra));
        world.Player.Faction = data.PlayerFaction;
        return world;
    }

    /// <summary>
    /// Brings the player's view to the town and runs <paramref name="ticks"/> ticks.
    /// </summary>
    static void Visit(SimWorld world, int ticks)
    {
        world.Commands.Enqueue(new FocusCommand(SyntheticTown.Centre) { Tick = world.Tick });
        world.RunTicks(ticks);
    }

    /// <summary>
    /// The vault's chests.
    /// </summary>
    static List<Fixture> Chests(SimWorld world) => [.. world.Fixtures.OfBuilding(VaultKey).Where(f => f.Contents is not null)];

    /// <summary>
    /// Takes the junk out of every fill and notes what each fill was for.
    /// </summary>
    sealed class NoJunk : IStockFillFilter
    {
        internal readonly List<StockFill> Fills = [];

        public void Filter(SimWorld world, in StockFill fill, List<ItemInstance> units)
        {
            Fills.Add(fill);
            units.RemoveAll(u => u.Record == "junk-t");
        }
    }

    /// <summary>
    /// Catches a stock fill filter not asked for a building shop's fill, its change not reaching the chests, or the artifacts handed to it.
    /// </summary>
    [Fact]
    public void A_stock_fill_filter_changes_what_a_building_shop_places()
    {
        var filter = new NoJunk();
        using var world = World(Data(), StandardParts.Trade, filter);
        Visit(world, 30);

        var squad = world.Squads.All.Single(s => s.TemplateId == "vault-t");
        var fill = Assert.Single(filter.Fills);
        Assert.Equal((squad.Id, 0, squad.Faction, "vault-t", false), (fill.Squad, fill.Town, fill.Faction, fill.Template, fill.Home));
        var items = Chests(world).SelectMany(c => c.Contents!.Items).ToList();
        Assert.DoesNotContain(items, i => i.Record == "junk-t");
        Assert.Equal(3, items.Where(i => i.Record == "book-t" && i.Unique).Sum(i => i.Quantity));
    }

    /// <summary>
    /// Catches a home's fill (a squadless home's here) passing the filters by.
    /// </summary>
    [Fact]
    public void A_stock_fill_filter_is_asked_for_a_homes_fill()
    {
        var filter = new NoJunk();
        using var world = World(Data(squadless: true), StandardParts.Trade, filter);
        Visit(world, 2);

        var fill = Assert.Single(filter.Fills);
        Assert.Equal((-1, "vault-t", true), (fill.Squad, fill.Template, fill.Home));
        Assert.DoesNotContain(Chests(world).SelectMany(c => c.Contents!.Items), i => i.Record == "junk-t");
    }

    /// <summary>
    /// Empties every fill, then throws.
    /// </summary>
    sealed class Throws : IStockFillFilter
    {
        internal int Asked;

        public void Filter(SimWorld world, in StockFill fill, List<ItemInstance> units)
        {
            Asked++;
            units.Clear();
            throw new InvalidOperationException("test");
        }
    }

    /// <summary>
    /// Catches a throwing filter's change kept (the fill left empty), or the filters after it not asked.
    /// </summary>
    [Fact]
    public void A_throwing_stock_fill_filter_is_undone_and_the_next_still_has_its_say()
    {
        var thrower = new Throws();
        var after = new NoJunk();
        using var world = World(Data(), StandardParts.Trade, thrower, after);
        Visit(world, 30);

        Assert.Equal(1, thrower.Asked);
        Assert.Single(after.Fills);
        var items = Chests(world).SelectMany(c => c.Contents!.Items).ToList();
        Assert.DoesNotContain(items, i => i.Record == "junk-t");
        Assert.Equal(3, items.Where(i => i.Record == "book-t" && i.Unique).Sum(i => i.Quantity));
    }

    /// <summary>
    /// Catches a throwing filter's change kept: the fill is placed as the vendor lists rolled it.
    /// </summary>
    [Fact]
    public void A_throwing_stock_fill_filter_leaves_the_fill_as_rolled()
    {
        using var world = World(Data(), StandardParts.Trade, new Throws());
        Visit(world, 30);

        Assert.Contains(Chests(world).SelectMany(c => c.Contents!.Items), i => i.Record == "junk-t");
    }
}
