using Meitou.Data.Gameplay.Construction;
using Meitou.Simulation;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Items;
using Meitou.Simulation.Kidnap;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Server food and crop candidates must follow machine order and see unannounced changes to inventory or crop state at the next look.
/// </summary>
public class TownFoodSearchTests
{
    /// <summary>
    /// A machine's capabilities come from its inventory or crop in these searches.
    /// </summary>
    static readonly MachineData Data = new() { Id = "machine", Name = "machine" };

    /// <summary>
    /// Crosses word and worker boundaries and merges unassigned stores with those explicitly owned by one town.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void FoodCandidatesRespectOrderAndReadLiveStacks(int threads)
    {
        using var world = new SimWorld(new WorldSettings { Threads = threads }, new OpenGroundWalkability((_, _) => 0));
        for (int i = 0; i <= 512; i++)
        {
            string id = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            int town = i == 65 ? 2 : i % 2;
            AddSite(world, id, town);

            var storage = new Inventory();
            if (i is 0 or 63 or 64 or 65 or 512)
                storage.Items.Add(new ItemInstance { Record = "raw", ItemFunction = FeedSystem.RawFoodFunction });

            world.Machines.Add(new Machine { Data = Data, Site = id, Storage = storage });
        }

        var stores = new TownFoodStores();
        stores.Prepare(world);
        Assert.Equal(new[] { "0", "63", "64", "512" }, Candidates(stores, CampaignTown.OfPlayer(1)));
        Assert.Equal(new[] { "0", "63", "64", "65", "512" }, Candidates(stores, CampaignTown.None));

        world.Machines.Find("63")!.Storage!.Items.Clear();
        world.Machines.Find("64")!.Storage!.Items[0].ItemFunction = 0;
        world.Machines.Find("66")!.Storage!.Items.Add(new ItemInstance { Record = "cooked", IsFood = true });
        stores.Prepare(world);
        Assert.Equal(new[] { "0", "66", "512" }, Candidates(stores, CampaignTown.OfPlayer(1)));

        world.Buildings.Find("65")!.Town = 1;
        world.Buildings.Find("512")!.Complete = false;
        stores.Prepare(world);
        Assert.Equal(new[] { "0", "65", "66" }, Candidates(stores, CampaignTown.OfPlayer(1)));
    }

    /// <summary>
    /// Stash searches can use empty storage, skip other inventory machines and fall back to the full live list after a membership change.
    /// </summary>
    [Fact]
    public void StashSearchIncludesEmptyStorageAndFallsBackOnLayoutChanges()
    {
        using var world = new SimWorld(new WorldSettings(), new OpenGroundWalkability((_, _) => 0));
        var storage = Data with { Function = MachineData.GeneralStorageFunction, HasInventory = true };
        foreach (var id in new[] { "b", "a", "c", "bench" })
        {
            AddSite(world, id, id == "c" ? 2 : 1);
            world.Machines.Add(new Machine { Data = id == "bench" ? Data : storage, Site = id, Storage = new Inventory() });
        }

        var stores = new TownFoodStores();
        stores.Prepare(world);
        Assert.Equal(new[] { "b", "a" }, stores.StorageFor(world, 1).Select(m => m.Site));
        Assert.Empty(stores.StorageFor(world, 3));

        world.Buildings.Find("c")!.Town = 1;
        Assert.Same(world.Machines.Stores, stores.StorageFor(world, 1));

        stores.Prepare(world);
        Assert.Equal(new[] { "b", "a", "c" }, stores.StorageFor(world, 1).Select(m => m.Site));
        Assert.Empty(stores.StorageFor(world, 2));
    }

    /// <summary>
    /// A new pass and a job's standalone look each see current crop eaters, growth and direct changes to site membership.
    /// </summary>
    [Fact]
    public void CropCandidatesRefreshWithinTheSameTick()
    {
        using var world = new SimWorld(new WorldSettings(), new OpenGroundWalkability((_, _) => 0));
        foreach (var id in new[] { "b", "a", "c" })
        {
            AddSite(world, id, id == "c" ? 2 : 1);
            world.Machines.Add(new Machine { Data = Data, Site = id, Farm = new FarmState(1) { Growth = 1 } });
        }

        var crops = new TownCropTargets();
        var eater = new CaptiveJob { Kind = CaptiveJobKind.EatCrops, Cage = "a", Worker = default, Captive = default, Faction = 0 };
        Assert.Equal(new[] { "b" }, crops.Find(world, 1, [eater], looking: true));
        Assert.Equal(new[] { "c" }, crops.Find(world, 2, [eater], looking: true));
        crops.EndLook();

        Assert.Equal(new[] { "b", "a" }, crops.Find(world, 1, [], looking: false));
        world.Machines.Find("b")!.Farm!.Harvested = 1;
        Assert.Equal(new[] { "a" }, crops.Find(world, 1, [], looking: false));

        world.Buildings.Find("c")!.Town = 1;
        Assert.Equal(new[] { "a", "c" }, crops.Find(world, 1, [], looking: true));
        crops.EndLook();
    }

    /// <summary>
    /// Adds the machine's complete building to its town.
    /// </summary>
    static void AddSite(SimWorld world, string id, int town) =>
        world.Buildings.Add(new BuildSite { Id = id, Record = Data.Id, Town = town, Materials = [], Complete = true });

    /// <summary>
    /// Collects the stores in the order the finder would evaluate them.
    /// </summary>
    static List<string> Candidates(TownFoodStores stores, CampaignTown town)
    {
        var search = stores.Candidates(town);
        var sites = new List<string>();
        while (search.TryTake(out var store)) sites.Add(store.Machine.Site);

        return sites;
    }
}
