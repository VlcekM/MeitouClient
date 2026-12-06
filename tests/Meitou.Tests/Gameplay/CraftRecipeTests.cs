using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Construction;

namespace Meitou.Tests.Gameplay;

/// <summary>
/// What a crafting bench charges for an item (<see cref="CraftBench.Recipe"/>; docs/game/buildings-production.md "Crafting", Inputs), over invented
/// records: armour draws its own <c>ingredients</c> when it has them, each at <c>total coverage</c> / 100.
/// </summary>
public class CraftRecipeTests
{
    const string Leather = "1-t";
    const string Plates = "2-t";
    const string Hide = "3-t";
    const string Vest = "10-t";
    const string Gadget = "11-t";
    const string Chest = "101-gamedata.quack";

    static FcsRecord Rec(string id, FcsRecordType type, string name) => new() { StringId = id, Flags = 0x10, Name = name, RecordType = type };

    /// <summary>
    /// A vest covering the chest 40 (x 1.5: 60 total coverage), <c>fabrics amount</c> 0.5, drawing <paramref name="ingredients"/> (v0 each).
    /// </summary>
    static FcsRecord VestRecord(params FcsReference[] ingredients)
    {
        var vest = Rec(Vest, FcsRecordType.Armour, "Test Vest");
        vest.References["part coverage"] = [new FcsReference(Chest, 40, 0, 0)];
        vest.Floats["fabrics amount"] = 0.5f;
        if (ingredients.Length > 0) vest.References["ingredients"] = [.. ingredients];
        return vest;
    }

    /// <summary>
    /// A bench crafting the vest and a gadget of 2 hide (v0 200), consuming leather and Fabrics (v1 100 each), <paramref name="overrides"/>
    /// its records' ingredients.
    /// </summary>
    static (GameDatabase Db, CraftBench Bench, IReadOnlyList<RecipeInput> Consumes) Bench(FcsRecord vest, bool overrides = false)
    {
        var function = Rec("20-t", FcsRecordType.BuildingFunctionality, "Test Bench");
        function.Ints["function"] = CraftBench.CraftingFunction;
        function.Bools["overrides ingredients"] = overrides;
        function.References["armour crafts"] = [new FcsReference(Vest, 1, 0, 0)];
        function.References["item crafts"] = [new FcsReference(Gadget, 1, 0, 0)];
        function.References["consumes"] = [new FcsReference(Leather, 5, 100, 0), new FcsReference(CraftBench.Fabrics, 5, 100, 0)];
        var gadget = Rec(Gadget, FcsRecordType.Item, "Gadget");
        gadget.References["ingredients"] = [new FcsReference(Hide, 200, 0, 0)];

        var file = new FcsFile();
        file.Records.AddRange([Rec(Leather, FcsRecordType.Item, "Leather"), Rec(Plates, FcsRecordType.Item, "Plates"),
            Rec(Hide, FcsRecordType.Item, "Hide"), Rec(CraftBench.Fabrics, FcsRecordType.Item, "Fabrics"), vest, gadget, function]);
        var db = new GameDatabase();
        db.Apply(file, "test.mod");
        var bench = CraftBench.From(db, db.Find("20-t")!)!;
        RecipeInput[] consumes = [new(Leather, 5, 1), new(CraftBench.Fabrics, 5, 1)];
        return (db, bench, consumes);
    }

    /// <summary>
    /// The inputs the bench charges for one <paramref name="item"/>.
    /// </summary>
    static IReadOnlyList<CraftInput> Inputs(GameDatabase db, CraftBench bench, IReadOnlyList<RecipeInput> consumes, string item)
    {
        var option = bench.Options.First(o => o.Item == item);
        return bench.Recipe(db, GameConstants.Default, option, consumes).Inputs;
    }

    /// <summary>
    /// Asserts the same items in order, each amount to 4 places.
    /// </summary>
    static void Same(CraftInput[] expected, IReadOnlyList<CraftInput> actual)
    {
        Assert.Equal(expected.Select(i => i.Item), actual.Select(i => i.Item));
        for (int k = 0; k < expected.Length; k++) Assert.Equal(expected[k].PerItem, actual[k].PerItem, 4);
    }

    /// <summary>
    /// Armour without <c>ingredients</c> draws the bench's <c>consumes</c>: the main material at total coverage / 100 and Fabrics at that x
    /// <c>fabrics amount</c> (the bench has 2 sections). Catches a fix that broke the vanilla case.
    /// </summary>
    [Fact]
    public void Armour_without_ingredients_draws_the_bench_consumes_at_its_coverage()
    {
        var (db, bench, consumes) = Bench(VestRecord());

        var inputs = Inputs(db, bench, consumes, Vest);

        Assert.Equal(2, bench.Sections);
        Same([new CraftInput(Leather, 0.6f), new CraftInput(CraftBench.Fabrics, 0.3f)], inputs);
    }

    /// <summary>
    /// Armour with <c>ingredients</c> draws its own items, each at total coverage / 100 whatever the list's value, and an ingredient that is
    /// Fabrics at that x <c>fabrics amount</c>; the bench's leather is not charged. Catches the old rule that charged armour only the bench's
    /// <c>consumes</c>, and one that took the ingredient's v0 / 100.
    /// </summary>
    [Fact]
    public void Armour_with_ingredients_draws_its_own_items_at_its_coverage()
    {
        var vest = VestRecord(new FcsReference(Plates, 300, 0, 0), new FcsReference(CraftBench.Fabrics, 50, 0, 0));
        var (db, bench, consumes) = Bench(vest);

        var inputs = Inputs(db, bench, consumes, Vest);

        Same([new CraftInput(Plates, 0.6f), new CraftInput(CraftBench.Fabrics, 0.3f)], inputs);
    }

    /// <summary>
    /// A bench with <c>overrides ingredients</c> charges armour its <c>consumes</c> even when the armour lists ingredients, at the armour amounts;
    /// a non-armour item on any bench keeps its ingredient's v0 / 100. Catches an armour fix that ignored the override or leaked into other items.
    /// </summary>
    [Fact]
    public void An_overriding_bench_charges_armour_its_consumes_and_items_keep_their_amounts()
    {
        var vest = VestRecord(new FcsReference(Plates, 300, 0, 0));
        var (db, bench, consumes) = Bench(vest, overrides: true);
        var (plainDb, plainBench, plainConsumes) = Bench(vest);

        var inputs = Inputs(db, bench, consumes, Vest);
        var gadget = Inputs(plainDb, plainBench, plainConsumes, Gadget);

        Same([new CraftInput(Leather, 0.6f), new CraftInput(CraftBench.Fabrics, 0.3f)], inputs);
        Same([new CraftInput(Hide, 2)], gadget);
    }
}
