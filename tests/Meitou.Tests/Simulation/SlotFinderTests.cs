using Meitou.Simulation;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// <see cref="SlotFinder"/> (docs/simulation.md "Server scaling"): the slots its test finds, whatever the worker count and table size, are those the
/// full serial scan it replaced finds, in slot order.
/// </summary>
public class SlotFinderTests
{
    /// <summary>
    /// The slots one job of the finder tests (a block boundary lies at each multiple).
    /// </summary>
    const int Block = 512;

    /// <summary>
    /// The faction of the characters the tests look for.
    /// </summary>
    const int Wanted = 1;

    /// <summary>
    /// The test the finder runs: a living character of the wanted faction. It reads the table only, as a finder's test must.
    /// </summary>
    static bool IsWanted(CharacterTable table, int slot) => table.Next[slot].Alive && table.Cold(slot) is { Faction: Wanted };

    /// <summary>
    /// The scan the finder replaced: every slot below the high-water mark, in order, on the calling thread.
    /// </summary>
    static List<int> PlainScan(CharacterTable table, Func<CharacterTable, int, bool> test)
    {
        var found = new List<int>();
        for (int slot = 0; slot < table.HighWater; slot++)
        {
            if (test(table, slot)) found.Add(slot);
        }

        return found;
    }

    /// <summary>
    /// A world of <paramref name="size"/> characters in which the wanted ones stand on every block boundary, on the last slot and on a pseudo-random
    /// fifth of the rest; some of them (and some others, not the last slot) are removed again, so freed slots lie below the high-water mark.
    /// </summary>
    static SimWorld Crowd(int threads, int size)
    {
        var world = ScalingCrowd.World(threads);
        var random = new Random(11);
        var wanted = new HashSet<int> { 0, Block - 1, Block, Block + 1, 2 * Block - 1, 2 * Block, size - 1 };
        for (int slot = 0; slot < size; slot++)
        {
            bool matches = wanted.Contains(slot) || random.Next(5) == 0;
            ScalingCrowd.Spawn(world, slot, 0, matches ? Wanted : 0);
        }

        var table = world.Characters;
        foreach (int slot in new[] { Block, 2 * Block - 1, size - 2, 7, 100, 1000 })
        {
            if (slot < size) table.Remove(table.IdOf(slot));
        }

        return world;
    }

    /// <summary>
    /// With one worker, with several, on a table too small to be handed to them and on one of many blocks whose last block is partial, the finder
    /// lists exactly the slots of the plain scan: those at the edges of a block, the last slot and none of the freed ones.
    /// </summary>
    [Theory]
    [InlineData(1, 300)]
    [InlineData(4, 300)]
    [InlineData(1, 5000)]
    [InlineData(4, 5000)]
    [InlineData(8, 4096)]
    public void The_finder_lists_the_slots_a_plain_scan_finds(int threads, int size)
    {
        using var world = Crowd(threads, size);
        var expected = PlainScan(world.Characters, IsWanted);

        var found = new SlotFinder().Find(world, IsWanted);

        Assert.True(expected.Count > size / 10, "the table has many slots to find");
        Assert.Equal(expected, found);
        Assert.Equal(expected.Order(), found);
    }

    /// <summary>
    /// A finder asked again returns only what the new test finds: no slot of an earlier answer is left in a block, whether the new answer is smaller,
    /// empty or the whole table.
    /// </summary>
    [Fact]
    public void A_finder_asked_again_keeps_nothing_of_its_earlier_answer()
    {
        using var world = Crowd(4, 5000);
        var finder = new SlotFinder();
        var tests = new Func<CharacterTable, int, bool>[]
        {
            IsWanted,
            static (table, slot) => IsWanted(table, slot) && slot % 3 == 0,
            static (_, _) => false,
            static (table, slot) => table.Next[slot].Alive,
            IsWanted,
        };

        foreach (var test in tests)
        {
            Assert.Equal(PlainScan(world.Characters, test), finder.Find(world, test));
        }
    }

    /// <summary>
    /// A table in which nothing passes the test has no answer, and an empty table has none either.
    /// </summary>
    [Theory]
    [InlineData(4, 5000)]
    [InlineData(4, 0)]
    public void Nothing_found_is_an_empty_list(int threads, int size)
    {
        using var world = ScalingCrowd.World(threads);
        for (int slot = 0; slot < size; slot++) ScalingCrowd.Spawn(world, slot, 0, faction: 0);

        var found = new SlotFinder().Find(world, IsWanted);

        Assert.Empty(found);
    }
}
