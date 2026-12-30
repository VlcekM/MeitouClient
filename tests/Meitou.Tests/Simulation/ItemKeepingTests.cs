using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.Save;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Items;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Production;
using Meitou.Simulation.Saving;
using Meitou.Simulation.Trading;
using Xunit;
using static Meitou.Tests.Gameplay.EconomyTests;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Where an item may be kept (<see cref="ItemKeeping"/>): each test claims its own item ids, so the process-wide claims never touch another test.
/// </summary>
public class ItemKeepingTests
{
    static string Fresh(string name) => $"keeping-test-{name}-{Guid.NewGuid():N}";

    static ItemInstance Bag(string record) => new() { Record = record, Section = "backpack_attach", Contents = new Inventory(6, 6) };

    [Fact]
    public void AnItemNoModNamesGoesAnywhere()
    {
        string item = Fresh("free");

        Assert.False(ItemKeeping.Limited(item));
        Assert.True(ItemKeeping.Holds("any-chest", item));
    }

    [Fact]
    public void AClaimedItemGoesOnlyIntoTheHoldersNamedAndClaimsAddUp()
    {
        string item = Fresh("baby");
        ItemKeeping.Claim(item, ["carrier"]);
        ItemKeeping.Claim(item, ["crib"]);

        Assert.True(ItemKeeping.Limited(item));
        Assert.True(ItemKeeping.Holds("carrier", item));
        Assert.True(ItemKeeping.Holds("crib", item));
        Assert.False(ItemKeeping.Holds("chest", item));
    }

    [Fact]
    public void AnotherBagRefusesItButTheMainGridAndTheNamedBagTakeIt()
    {
        string item = Fresh("baby");
        ItemKeeping.Claim(item, ["carrier"]);
        var baby = new ItemInstance { Record = item, Width = 2, Height = 2 };
        var withPack = new Inventory(2, 2);
        withPack.Items.Add(Bag("pack"));
        var withCarrier = new Inventory(0, 0);
        withCarrier.Items.Add(Bag("carrier"));

        Assert.True(withPack.Add(baby));
        Assert.Equal("main", baby.Section);
        Assert.False(withPack.Add(new ItemInstance { Record = item, Width = 2, Height = 2 }));
        Assert.True(withCarrier.Add(new ItemInstance { Record = item, Width = 2, Height = 2 }));
        Assert.False(InventoryCommands.FitsInBag(baby, Bag("pack")));
        Assert.True(InventoryCommands.FitsInBag(baby, Bag("carrier")));
    }

    [Fact]
    public void ABuildingStorageRefusesItUnlessNamedAndABagHoldingItStaysOutToo()
    {
        string item = Fresh("baby");
        ItemKeeping.Claim(item, ["crib"]);
        var crib = new MachineData { Id = "crib", Name = "Crib" };
        var chest = new MachineData { Id = "chest", Name = "Chest" };
        var bag = Bag("pack");
        Assert.True(bag.Contents!.Add(new ItemInstance { Record = item, Width = 2, Height = 2 }));

        Assert.True(crib.TakesByHand(item, FcsRecordType.Item));
        Assert.False(chest.TakesByHand(item, FcsRecordType.Item));
        Assert.False(chest.Accepts(item, FcsRecordType.Item));
        Assert.False(InventoryCommands.KeptIn("chest", bag));
        Assert.True(InventoryCommands.KeptIn("chest", Bag("pack")));
    }

    // ------------------------------------------------------------------ registration through the mod host

    /// <summary>
    /// A mod that keeps <paramref name="item"/> in <paramref name="holders"/>, then throws when <paramref name="fails"/>.
    /// </summary>
    sealed class KeepingMod(string item, string[] holders, bool fails = false) : IMod
    {
        public void Initialize(ModContext context)
        {
            context.KeepItemIn(item, holders);
            if (fails) throw new InvalidOperationException("fails after keeping its item");
        }
    }

    static LoadedMod Mod(string name, IMod entry)
    {
        var info = new ModInfo(name, Path.Combine(Path.GetTempPath(), name, name + ".mod"), ModSource.Local);
        return new LoadedMod(info, new CodeModManifest(name.ToLowerInvariant(), 3, [name + ".dll"], "X.Y")) { Instance = entry };
    }

    static ModHost Started(params LoadedMod[] mods)
    {
        var host = ModHost.WithPrepared(mods);
        host.Start(new ModHostOptions([], new GameDatabase(), SyntheticTown.Data(SyntheticTown.Database()), () => null));
        return host;
    }

    /// <summary>
    /// A mod whose Initialize throws after naming holders claims nothing (its item stays free, or keeps only the other mods' holders), while two
    /// mods that start add their holders up. Catches a claim made at the call instead of at the commit, which outlived the failed mod.
    /// </summary>
    [Fact]
    public void AModThatFailsToStartClaimsNothingAndTheModsThatStartAddUp()
    {
        string shared = Fresh("shared"), alone = Fresh("alone");

        var host = Started(
            Mod("Carriers", new KeepingMod(shared, ["carrier"])),
            Mod("Cribs", new KeepingMod(shared, ["crib"])),
            Mod("Broken", new KeepingMod(shared, ["chest"], fails: true)),
            Mod("Lonely", new KeepingMod(alone, ["chest"], fails: true)));

        Assert.Equal(["Carriers", "Cribs"], host.Mods.Select(m => m.Info.Name));
        Assert.Equal(2, host.Notices.Count);
        Assert.True(ItemKeeping.Holds("carrier", shared));
        Assert.True(ItemKeeping.Holds("crib", shared));
        Assert.False(ItemKeeping.Holds("chest", shared));
        Assert.False(ItemKeeping.Limited(alone));
        Assert.True(ItemKeeping.Holds("chest", alone));
    }

    /// <summary>
    /// Several mods naming one item: a holder either names takes it, by every reader (a bag, a building's storage by hand and from a hauler).
    /// </summary>
    [Fact]
    public void HoldersSeveralModsNameForOneItemAllTakeItAndNothingElseDoes()
    {
        string item = Fresh("shared");
        Started(Mod("Carriers", new KeepingMod(item, ["carrier"])), Mod("Cribs", new KeepingMod(item, ["crib"])));
        var baby = Baby(item);

        Assert.True(InventoryCommands.FitsInBag(baby, Bag("carrier")));
        Assert.False(InventoryCommands.FitsInBag(baby, Bag("pack")));
        Assert.True(new MachineData { Id = "crib", Name = "Crib" }.TakesByHand(item, FcsRecordType.Item));
        Assert.True(new MachineData { Id = "carrier", Name = "Carrier" }.Accepts(item, FcsRecordType.Item));
        Assert.False(new MachineData { Id = "chest", Name = "Chest" }.TakesByHand(item, FcsRecordType.Item));
    }

    // ------------------------------------------------------------------ moving it by hand: loot and give

    static ItemInstance Baby(string record) => new() { Record = record, Width = 2, Height = 2, Type = FcsRecordType.Item };

    /// <summary>
    /// A character's inventory with a 2 x 2 main grid (full when <paramref name="full"/>) wearing the bag <paramref name="bag"/>.
    /// </summary>
    static Inventory Wearing(string bag, bool full)
    {
        var root = new Inventory(2, 2);
        root.Items.Add(Bag(bag));
        if (full) root.Items.Add(new ItemInstance { Record = "rock", Width = 2, Height = 2, Section = "main" });
        return root;
    }

    /// <summary>
    /// Looting a body or giving to another character (<see cref="InventoryCommands.MoveInto"/>, bag first): the item goes into the taker's main grid
    /// or a named bag, and with only another bag left the move is refused and the item stays where it was, in its place.
    /// </summary>
    [Fact]
    public void LootingOrGivingItPutsItInTheGridOrANamedBagAndElseLeavesItWithItsOwner()
    {
        string item = Fresh("baby");
        ItemKeeping.Claim(item, ["carrier"]);

        var body = new Inventory(4, 4);
        var baby = Baby(item);
        Assert.True(body.Add(baby));
        var packOnly = Wearing("pack", full: true);
        Assert.Equal(0, InventoryCommands.MoveInto(body, baby, 1, packOnly, true, out _));
        Assert.Same(baby, Assert.Single(body.Items));
        Assert.Empty(packOnly.Backpack!.Contents!.Items);

        var packAndRoom = Wearing("pack", full: false);
        Assert.Equal(1, InventoryCommands.MoveInto(body, baby, 1, packAndRoom, true, out _));
        Assert.Equal("main", baby.Section);
        Assert.Empty(packAndRoom.Backpack!.Contents!.Items);

        var carrier = Wearing("carrier", full: true);
        Assert.Equal(1, InventoryCommands.MoveInto(packAndRoom, baby, 1, carrier, true, out _));
        Assert.Same(baby, Assert.Single(carrier.Backpack!.Contents!.Items));
        Assert.Equal(0, InventoryCommands.MoveInto(carrier.Backpack.Contents, baby, 1, packOnly, true, out _, bagOnly: true));
    }

    // ------------------------------------------------------------------ a filled carrier

    /// <summary>
    /// A carrier holding the item may go wherever the item may: into a character's grid, not into another bag (no bag takes a filled bag), a
    /// container, a building's storage by hand, a hauler's storage or a shop's stock container that does not name the item; emptied, it goes in.
    /// </summary>
    [Fact]
    public void AFilledCarrierStaysOutOfEveryStorageThatDoesNotNameWhatItHolds()
    {
        string item = Fresh("baby");
        ItemKeeping.Claim(item, ["carrier", "crib"]);
        var carrier = new ItemInstance
        {
            Record = "carrier", Section = "main", Width = 2, Height = 2, Type = FcsRecordType.Container, Contents = new Inventory(6, 6),
        };
        Assert.True(carrier.Contents!.Add(Baby(item)));

        var chest = new Fixture { Id = "chest-1", Building = "chest", Kind = FixtureKind.Container, RecordId = "chest", Contents = new Inventory(6, 6) };
        var store = new Machine { Site = "store", Data = new MachineData { Id = "bags", Name = "Bags", ItemTypeLimit = FcsRecordType.Container },
                Storage = new Inventory(6, 6) };
        var crib = new Machine { Site = "crib", Data = new MachineData { Id = "crib", Name = "Crib", ItemTypeLimit = FcsRecordType.Container },
                Storage = new Inventory(6, 6) };

        Assert.False(ContainerAccess.Takes(null, chest, carrier));
        Assert.False(ProductionSystem.Keeps(store, carrier));
        Assert.False(ProductionSystem.Stores(store, carrier));
        Assert.True(ProductionSystem.Keeps(crib, carrier));
        Assert.False(new StockBox(chest, null).Take(carrier));
        Assert.Empty(chest.Contents.Items);
        Assert.False(InventoryCommands.FitsInBag(carrier, Bag("carrier")));

        carrier.Contents.Items.Clear();
        Assert.True(ContainerAccess.Takes(null, chest, carrier));
        Assert.True(ProductionSystem.Stores(store, carrier));
        Assert.True(new StockBox(chest, null).Take(carrier));
    }

    // ------------------------------------------------------------------ hauling and restocking

    /// <summary>
    /// A hauler's storage (<see cref="ProductionSystem.Stores"/>) and a restock's containers (<see cref="StockBox.Take"/>: a stock container and a
    /// member's worn bag) take the item only where a mod names them; another item still goes in.
    /// </summary>
    [Fact]
    public void HaulersAndRestocksPutItOnlyWhereAModNamesIt()
    {
        string item = Fresh("baby");
        ItemKeeping.Claim(item, ["crib", "carrier"]);
        MachineData Storage(string id) => new() { Id = id, Name = id, ItemTypeLimit = FcsRecordType.Item };
        Machine Store(string id) => new() { Site = id, Data = Storage(id), Storage = new Inventory(6, 6) };
        var baby = Baby(item);
        baby.Section = "main";
        var rock = new ItemInstance { Record = "rock", Width = 1, Height = 1, Section = "main", Type = FcsRecordType.Item };

        Assert.False(ProductionSystem.Stores(Store("chest"), baby));
        Assert.True(ProductionSystem.Stores(Store("chest"), rock));
        Assert.True(ProductionSystem.Stores(Store("crib"), baby));

        var box = new Fixture { Id = "box-1", Building = "box", Kind = FixtureKind.Container, RecordId = "box", Contents = new Inventory(6, 6) };
        Assert.False(new StockBox(box, Storage("box")).Take(Baby(item)));
        Assert.True(new StockBox(box, Storage("box")).Take(new ItemInstance { Record = "rock", Width = 1, Height = 1, Type = FcsRecordType.Item }));
        var cribBox = new Fixture { Id = "crib-1", Building = "crib", Kind = FixtureKind.Container, RecordId = "crib", Contents = new Inventory(6, 6) };
        Assert.True(new StockBox(cribBox, Storage("crib")).Take(Baby(item)));

        var pack = Bag("pack");
        Assert.False(new StockBox(pack.Contents!, "backpack_content") { Bag = pack }.Take(Baby(item)));
        Assert.Empty(pack.Contents!.Items);
        var carrier = Bag("carrier");
        Assert.True(new StockBox(carrier.Contents!, "backpack_content") { Bag = carrier }.Take(Baby(item)));
    }

    // ------------------------------------------------------------------ a mod's container

    /// <summary>
    /// A mod's container with one section, whose own rule lets everything in.
    /// </summary>
    sealed class Lenient(Fixture box) : IContainerSource
    {
        public Fixture? Container(SimWorld world, string site) => site == box.Id ? box : null;
        public IReadOnlyList<ContainerSection> Sections(SimWorld world, string site) => site == box.Id ? [new("slot", 4, 4)] : [];
        public string? Refuses(SimWorld world, in ContainerSectionAsk ask) => null;
        public void Hash(ref StateHasher hasher) { }
    }

    /// <summary>
    /// A mod container's main grid and its sections refuse the item unless a mod names the container's record, even when the container's own mod
    /// lets everything in, and take an item no mod limits.
    /// </summary>
    [Fact]
    public void AModContainersGridAndSectionsRefuseItUnlessNamed()
    {
        string item = Fresh("baby");
        ItemKeeping.Claim(item, ["cradle"]);
        Fixture Box(string id, string record) =>
            new() { Id = id, Building = id, Kind = FixtureKind.Container, RecordId = record, Contents = new Inventory(6, 6) };
        var trunk = Box("trunk-1", "trunk");
        var cradle = Box("cradle-1", "cradle");
        using var world = new SimWorld(new WorldSettings { Seed = 3, PublishSnapshots = false }, new OpenGroundWalkability(SyntheticTown.Ground),
                [new Lenient(trunk), new Lenient(cradle)]);
        var baby = Baby(item);
        var rock = new ItemInstance { Record = "rock", Width = 1, Height = 1 };

        Assert.False(ContainerAccess.Takes(world, null, trunk.Id, trunk, baby));
        Assert.Equal("Invalid container type.", ContainerSections.GridRefusal(world, trunk.Id, trunk, baby, CharacterId.None, StorageUse.Put));
        Assert.Null(ContainerSections.GridRefusal(world, trunk.Id, trunk, baby, CharacterId.None, StorageUse.Take));
        Assert.Equal("Invalid container type.", ContainerSections.PutRefusal(world, ContainerSections.Find(world, trunk.Id, "slot")!.Value, baby,
                CharacterId.None));

        Assert.True(ContainerAccess.Takes(world, null, trunk.Id, trunk, rock));
        Assert.Null(ContainerSections.GridRefusal(world, trunk.Id, trunk, rock, CharacterId.None, StorageUse.Put));
        Assert.Null(ContainerSections.PutRefusal(world, ContainerSections.Find(world, trunk.Id, "slot")!.Value, rock, CharacterId.None));

        Assert.True(ContainerAccess.Takes(world, null, cradle.Id, cradle, baby));
        Assert.Null(ContainerSections.GridRefusal(world, cradle.Id, cradle, baby, CharacterId.None, StorageUse.Put));
        Assert.Null(ContainerSections.PutRefusal(world, ContainerSections.Find(world, cradle.Id, "slot")!.Value, baby, CharacterId.None));
    }

    // ------------------------------------------------------------------ saves from before the claim

    /// <summary>
    /// A save made before a mod limited the item, with it in a pack and in a chest's storage, loads with it where it was (nothing is lost or moved
    /// by the claim); once taken out, the pack refuses it again.
    /// </summary>
    [Fact]
    public void ASavedItemAlreadyInAnotherHolderLoadsWhereItWas()
    {
        string item = Fresh("baby");
        var data = TradeTests.Data(Rec(item, FcsRecordType.Item, r => r.Name = "Baby"), Rec("pack-k", FcsRecordType.Container, r =>
        {
            r.Ints["inventory footprint width"] = 2;
            r.Ints["inventory footprint height"] = 2;
            r.Ints["storage size width"] = 4;
            r.Ints["storage size height"] = 4;
            r.Ints["slot"] = 12;
        }));
        ItemKeeping.Claim(item, ["carrier"]);
        var saved = new List<SaveItem>
        {
            new() { BaseId = "pack-k", Section = "backpack_attach", Contents = [new() { BaseId = item, Section = "backpack_content", X = 1, Y = 2 }] },
        };

        var inventory = SavedKit.ToInventory(saved, data.Items);
        var baby = Assert.Single(inventory.Backpack!.Contents!.Items);
        Assert.Equal((item, "backpack_content", 1, 2), (baby.Record, baby.Section, baby.X, baby.Y));

        var chest = SavedKit.ToGrid([new() { BaseId = item, Section = "main", X = 3, Y = 0 }], data.Items, 6, 6);
        Assert.Equal((item, 3, 0), chest.Items.Select(i => (i.Record, i.X, i.Y)).Single());

        inventory.Backpack.Contents.Items.Clear();
        Assert.False(InventoryCommands.FitsInBag(baby, inventory.Backpack));
    }
}
