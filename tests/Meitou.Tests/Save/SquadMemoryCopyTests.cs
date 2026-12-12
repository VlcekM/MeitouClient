using Meitou.Simulation;
using Meitou.Simulation.Dialogue;

namespace Meitou.Tests.Save;

/// <summary>
/// <see cref="SquadMemoryData.Copy"/>: the squads' memories a server capture freezes. A worker writes the copies while the world goes on changing
/// the originals, so a copy must share no list or value with its original.
/// </summary>
public class SquadMemoryCopyTests
{
    /// <summary>
    /// A memory with every part set: two entries, the player's entry, the TEMP_ALLY flag and two other factions' items.
    /// </summary>
    static SquadMemoryData Filled()
    {
        var data = new SquadMemoryData { Player = new SquadMemoryData.Item(CharacterId.None, 5.5, 0xF0, 0x0F), TempAlly = true };
        data.Entries.Add(new SquadMemoryData.Item(new CharacterId(3, 1), 1.25, 1, 2));
        data.Entries.Add(new SquadMemoryData.Item(new CharacterId(4, 2), 2.5, 3, 4));
        data.Others.Add(new SquadMemoryData.FactionItem(1, new SquadMemoryData.Item(CharacterId.None, 9, 7, 8), true));
        data.Others.Add(new SquadMemoryData.FactionItem(2, null, false));
        return data;
    }

    /// <summary>
    /// A copy holds what the original holds and its lists are lists of its own.
    /// </summary>
    [Fact]
    public void A_copy_holds_the_same_values_in_lists_of_its_own()
    {
        var original = Filled();

        var copy = original.Copy();

        Assert.NotSame(original, copy);
        Assert.Equal(original.Entries, copy.Entries);
        Assert.Equal(original.Others, copy.Others);
        Assert.Equal(original.Player, copy.Player);
        Assert.Equal(original.TempAlly, copy.TempAlly);
        Assert.NotSame(original.Entries, copy.Entries);
        Assert.NotSame(original.Others, copy.Others);
    }

    /// <summary>
    /// Changing the original after the copy (the world going on) leaves the copy as it was: its lists, the player's entry and the flag.
    /// </summary>
    [Fact]
    public void Changing_the_original_leaves_the_copy_alone()
    {
        var original = Filled();
        var copy = original.Copy();

        original.Entries.RemoveAt(0);
        original.Entries.Add(new SquadMemoryData.Item(new CharacterId(9, 9), 99, 9, 9));
        original.Others.Clear();
        original.Player = null;
        original.TempAlly = false;

        AssertAsFilled(copy);
    }

    /// <summary>
    /// Changing the copy leaves the original as it was (the writer may edit what it holds).
    /// </summary>
    [Fact]
    public void Changing_the_copy_leaves_the_original_alone()
    {
        var original = Filled();
        var copy = original.Copy();

        copy.Entries.Clear();
        copy.Others.Add(new SquadMemoryData.FactionItem(5, null, true));
        copy.Player = null;
        copy.TempAlly = false;

        AssertAsFilled(original);
    }

    /// <summary>
    /// A copy of a memory with no player entry has none either (<see cref="SquadMemoryData.Player"/> null is "none", not a default item).
    /// </summary>
    [Fact]
    public void A_copy_of_an_empty_memory_is_empty()
    {
        var copy = new SquadMemoryData().Copy();

        Assert.Empty(copy.Entries);
        Assert.Empty(copy.Others);
        Assert.Null(copy.Player);
        Assert.False(copy.TempAlly);
    }

    /// <summary>
    /// Fails unless <paramref name="data"/> holds what <see cref="Filled"/> made.
    /// </summary>
    static void AssertAsFilled(SquadMemoryData data)
    {
        var expected = Filled();

        Assert.Equal(expected.Entries, data.Entries);
        Assert.Equal(expected.Others, data.Others);
        Assert.Equal(expected.Player, data.Player);
        Assert.Equal(expected.TempAlly, data.TempAlly);
    }
}
