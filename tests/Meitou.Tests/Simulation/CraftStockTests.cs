using Meitou.Data;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Construction;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Items;
using Meitou.Simulation.Production;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Settlement counts must see direct stack edits, including those between two checks in the same tick.
/// </summary>
public class CraftStockTests
{
    /// <summary>
    /// Two stacks can overflow one target, then shrink to an ordinary count. Published dictionaries stay immutable across both paths.
    /// </summary>
    [Fact]
    public void Stock_keeps_the_excess_above_the_bill_limit_and_tracks_stack_replacements()
    {
        var stock = new CraftStock(new Dictionary<string, int>());
        var machine = Bench("bench", int.MaxValue);
        var storage = new ItemInstance { Record = "ore", Quantity = 10 };
        var grid = machine.Storage!.Items;
        grid.Add(storage);
        stock.Machines.Add(machine);
        stock.Recount();
        var original = stock.Totals;
        Assert.Equal(int.MaxValue, original["ore"]);

        storage.Quantity = 3;
        stock.Recount();
        Assert.Same(original, stock.Totals);

        machine.Inputs[0].Count = 1;
        stock.Recount();
        Assert.Equal(4, stock.Totals["ore"]);
        Assert.Equal(int.MaxValue, original["ore"]);

        grid[0] = new ItemInstance { Record = "coal", Quantity = 2 };
        machine.Inputs[0].AddStray("coal", 4);
        stock.Recount();
        Assert.Equal(1, stock.Totals["ore"]);
        Assert.Equal(6, stock.Totals["coal"]);

        grid.Clear();
        machine.Inputs[0].Strays.Clear();
        machine.Inputs[0].Count = 0;
        stock.Recount();
        Assert.Empty(stock.Totals);
    }

    /// <summary>
    /// A larger group can start first on a worker. Bench order and shared totals still follow settlement membership after moving a site.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void Recounts_keep_bench_order_and_regroup_live_sites(int threads)
    {
        var db = new GameDatabase();
        var constants = GameConstants.Default;
        var production = new ProductionSystem(db, constants, BodyOptions.Default, new ItemFactory(db, constants), null);
        var stocks = new CraftBillStocks(production);
        using var world = new SimWorld(new WorldSettings { Threads = threads }, new OpenGroundWalkability(SyntheticTown.Ground));
        int last = SimWorld.ParallelFromJobs + 1;
        for (int i = 1; i <= last; i++)
        {
            string id = "bench" + i;
            int town = i == last ? 2 : i;
            world.Buildings.Add(new BuildSite { Id = id, Record = "bench", Materials = [], Town = town, Owner = 1, Complete = true });
            world.Machines.Add(Bench(id, i));
        }

        var rows = stocks.Count(world, production.SiteStamp(world));
        Assert.Equal(world.Machines.All, rows.Select(row => row.Bench));
        Assert.Same(rows[1].Stock, rows[^1].Stock);
        Assert.Equal(last + 2, rows[1].Stock.Totals["ore"]);

        world.Buildings.Find(rows[^1].Bench.Site)!.Town = 1;
        rows[^1].Bench.Craft!.Done.Add(new ItemInstance { Record = "ore", Quantity = 7 });
        rows = stocks.Count(world, production.SiteStamp(world));
        Assert.Equal(world.Machines.All, rows.Select(row => row.Bench));
        Assert.Same(rows[0].Stock, rows[^1].Stock);
        Assert.Equal(last + 8, rows[0].Stock.Totals["ore"]);
        Assert.Equal(2, rows[1].Stock.Totals["ore"]);
    }

    /// <summary>
    /// A bench with an active bill and a single ore input.
    /// </summary>
    static Machine Bench(string site, int ore)
    {
        var option = new CraftOption(CraftKind.Item, "metal", null, 0, 1);
        var recipe = new CraftRecipe(option, "Metal", 1, [], 0);
        var craft = new CraftState();
        craft.Queue.Add(new CraftJob(recipe) { Bill = new CraftBill(Guid.Empty, new CraftBillSettings("Metal", 1)) });

        return new Machine
        {
            Site = site,
            Data = new MachineData { Id = "bench", Name = "Bench" },
            Inputs = [new InputSlot(new RecipeInput("ore", int.MaxValue, 1)) { Count = ore }],
            Craft = craft,
            Storage = new Inventory()
        };
    }
}
