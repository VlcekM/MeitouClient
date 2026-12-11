using Meitou.Game.Ui;
using Meitou.Simulation;

namespace Meitou.Tests.Ui;

/// <summary>
/// The portrait atlas cells of the player's characters (<see cref="PortraitCellTable"/>): a character keeps its cell after it stops being
/// shown, so its portrait is not drawn again when it shows again.
/// </summary>
public class PortraitCellTableTests
{
    /// <summary>
    /// Characters 1 to 6.
    /// </summary>
    static readonly CharacterId[] Ids = [.. Enumerable.Range(1, 6).Select(i => new CharacterId(i, 1))];

    /// <summary>
    /// The cells of <paramref name="table"/> for the characters numbered <paramref name="wanted"/>.
    /// </summary>
    static int[] Assign(PortraitCellTable table, params int[] wanted) =>
        [.. table.Assign([.. wanted.Select(i => Ids[i - 1])]).Select(p => p.Cell)];

    /// <summary>
    /// The first characters take the cells in order.
    /// </summary>
    [Fact]
    public void FirstCharactersTakeCellsInOrder()
    {
        var table = new PortraitCellTable(4);

        Assert.Equal([0, 1, 2], Assign(table, 1, 2, 3));
    }

    /// <summary>
    /// Making another squad active (its members first) keeps every character's cell, so the first squad's portraits are still drawn when it is
    /// shown again: the bug where they went blank after switching squads.
    /// </summary>
    [Fact]
    public void SwitchingSquadsKeepsEachCharactersCell()
    {
        var table = new PortraitCellTable(6);
        Assign(table, 1, 2, 3);

        Assert.Equal([3, 4], Assign(table, 4, 5));
        Assert.Equal([0, 1, 2, 3, 4], Assign(table, 1, 2, 3, 4, 5));
        Assert.Equal([3, 4, 0, 1, 2], Assign(table, 4, 5, 1, 2, 3));
    }

    /// <summary>
    /// A newly shown character takes a never given cell before one whose character is not shown now.
    /// </summary>
    [Fact]
    public void NewCharacterTakesANeverUsedCellFirst()
    {
        var table = new PortraitCellTable(4);
        Assign(table, 1, 2);
        Assign(table, 3);

        Assert.Equal(1, table.CellOf(Ids[1]));
        Assert.Equal(2, table.CellOf(Ids[2]));
        Assert.Equal([3], Assign(table, 4));
    }

    /// <summary>
    /// With every cell given, a newly shown character takes the cell of the one shown longest ago.
    /// </summary>
    [Fact]
    public void FullTableGivesUpTheCellShownLongestAgo()
    {
        var table = new PortraitCellTable(2);
        Assign(table, 1, 2);
        Assign(table, 2);

        Assert.Equal([0], Assign(table, 3));
        Assert.Null(table.CellOf(Ids[0]));
        Assert.Equal(1, table.CellOf(Ids[1]));
    }

    /// <summary>
    /// Past the capacity the last wanted characters get no cell, and never take one a wanted character holds.
    /// </summary>
    [Fact]
    public void PastCapacityTheLastGetNone()
    {
        var table = new PortraitCellTable(2);

        Assert.Equal([0, 1], Assign(table, 1, 2, 3));
        Assert.Null(table.CellOf(Ids[2]));
    }

    /// <summary>
    /// Asking again with the same characters changes nothing.
    /// </summary>
    [Fact]
    public void SameWantedListIsStable()
    {
        var table = new PortraitCellTable(2);
        Assign(table, 1, 2);
        Assign(table, 3);

        Assert.Equal([0], Assign(table, 3));
        Assert.Equal([0], Assign(table, 3));
        Assert.Equal(1, table.CellOf(Ids[1]));
    }

    /// <summary>
    /// The spare cells are those no shown character holds: never given ones first, then by how long ago their character was shown.
    /// </summary>
    [Fact]
    public void SpareCellsLeaveOutShownCharacters()
    {
        var table = new PortraitCellTable(5);
        Assign(table, 1, 2, 3);
        Assign(table, 2);
        Assign(table, 3);

        Assert.Equal([3, 4, 0, 1], table.Spare().ToArray());
    }
}
