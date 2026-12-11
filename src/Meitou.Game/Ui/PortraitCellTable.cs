using Meitou.Simulation;

namespace Meitou.Game.Ui;

/// <summary>
/// Which portrait atlas cell each of the player's characters is drawn into. A character keeps its cell while it is wanted, and after: a cell is
/// given to another only when a newly wanted character finds no free one, and then the cell wanted longest ago goes. So switching the active
/// squad, or closing and reopening the squads screen, finds the portraits already drawn instead of drawing every one again in a new cell.
/// </summary>
sealed class PortraitCellTable(int capacity)
{
    #region Fields

    /// <summary>
    /// Each cell's character (none while never given).
    /// </summary>
    readonly CharacterId?[] _owners = new CharacterId?[capacity];

    /// <summary>
    /// Each cell's last <see cref="Assign"/> that wanted its character.
    /// </summary>
    readonly long[] _wantedAt = new long[capacity];

    /// <summary>
    /// The cell of each character that has one.
    /// </summary>
    readonly Dictionary<CharacterId, int> _cellOf = [];

    /// <summary>
    /// The number of <see cref="Assign"/> calls whose wanted list changed, the clock of <see cref="_wantedAt"/>.
    /// </summary>
    long _clock;

    /// <summary>
    /// The last wanted list, so a frame's repeated calls with the same list change nothing.
    /// </summary>
    CharacterId[] _lastWanted = [];

    #endregion

    #region Entry Points

    /// <summary>
    /// The number of cells.
    /// </summary>
    public int Capacity => capacity;

    /// <summary>
    /// Gives each of <paramref name="wanted"/> (in priority order) a cell: its own, else a never given one, else the one whose character was wanted
    /// longest ago and is not wanted now. Past <see cref="Capacity"/> the last ones get none. Returns the cell of each wanted character that has one.
    /// </summary>
    public IReadOnlyList<(CharacterId Id, int Cell)> Assign(IReadOnlyList<CharacterId> wanted)
    {
        if (!wanted.SequenceEqual(_lastWanted))
        {
            _lastWanted = [.. wanted];
            _clock++;
            Stamp(wanted);
            GiveCells(wanted);
        }

        return Cells(wanted);
    }

    /// <summary>
    /// The cell <paramref name="id"/> was last given, or null.
    /// </summary>
    public int? CellOf(CharacterId id) => _cellOf.TryGetValue(id, out int cell) ? cell : null;

    /// <summary>
    /// The cells no character of the last wanted list holds: never given ones first, then the others from the one wanted longest ago. Another
    /// user of the atlas (a trade row, a live portrait) draws into these; a character whose portrait it covers is drawn again when next wanted.
    /// </summary>
    public IEnumerable<int> Spare()
    {
        var held = _lastWanted.Select(CellOf).OfType<int>().ToHashSet();
        return Enumerable.Range(0, capacity)
            .Where(c => !held.Contains(c))
            .OrderBy(c => _owners[c] is null ? 0 : 1)
            .ThenBy(c => _wantedAt[c]);
    }

    #endregion

    #region Steps

    /// <summary>
    /// Marks the cells of the wanted characters that already have one as wanted now.
    /// </summary>
    void Stamp(IReadOnlyList<CharacterId> wanted)
    {
        foreach (var id in wanted)
        {
            if (_cellOf.TryGetValue(id, out int cell)) _wantedAt[cell] = _clock;
        }
    }

    /// <summary>
    /// Gives the wanted characters without a cell one each, in order, while a free or unwanted cell is left.
    /// </summary>
    void GiveCells(IReadOnlyList<CharacterId> wanted)
    {
        foreach (var id in wanted)
        {
            if (_cellOf.ContainsKey(id)) continue;
            if (FreeCell() is not { } cell) return;

            if (_owners[cell] is { } old) _cellOf.Remove(old);
            _owners[cell] = id;
            _cellOf[id] = cell;
            _wantedAt[cell] = _clock;
        }
    }

    /// <summary>
    /// A never given cell, else the one wanted longest ago that is not wanted now; null when every cell is wanted now.
    /// </summary>
    int? FreeCell()
    {
        int best = -1;
        for (int c = 0; c < capacity; c++)
        {
            if (_owners[c] is null) return c;
            if (_wantedAt[c] < _clock && (best < 0 || _wantedAt[c] < _wantedAt[best])) best = c;
        }

        return best < 0 ? null : best;
    }

    /// <summary>
    /// The cell of each wanted character that has one, in the wanted order.
    /// </summary>
    List<(CharacterId Id, int Cell)> Cells(IReadOnlyList<CharacterId> wanted)
    {
        var cells = new List<(CharacterId, int)>(wanted.Count);
        foreach (var id in wanted)
        {
            if (_cellOf.TryGetValue(id, out int cell)) cells.Add((id, cell));
        }

        return cells;
    }

    #endregion
}
