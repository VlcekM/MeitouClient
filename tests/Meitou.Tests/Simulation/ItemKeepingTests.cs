using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Construction;
using Meitou.Simulation.Items;
using Xunit;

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

        Assert.True(crib.TakesByHand(item, Data.Fcs.FcsRecordType.Item));
        Assert.False(chest.TakesByHand(item, Data.Fcs.FcsRecordType.Item));
        Assert.False(chest.Accepts(item, Data.Fcs.FcsRecordType.Item));
        Assert.False(InventoryCommands.KeptIn("chest", bag));
        Assert.True(InventoryCommands.KeptIn("chest", Bag("pack")));
    }
}
