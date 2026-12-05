namespace Meitou.Data.World;

/// <summary>
/// The terrain patches in force (docs/game/terrain-patches.md), in the order they were set: where two cover a sample, the later one's applies.
/// Immutable, so a reader on any thread keeps one set for a whole read; a change makes a new set.
/// </summary>
public sealed class TerrainPatches
{
    /// <summary>
    /// No patches.
    /// </summary>
    public static readonly TerrainPatches Empty = new(GridPatchList<TerrainPatch>.Empty);

    /// <summary>
    /// The patches, oldest first.
    /// </summary>
    readonly GridPatchList<TerrainPatch> _list;

    /// <summary>
    /// A set of the patches of <paramref name="list"/>.
    /// </summary>
    TerrainPatches(GridPatchList<TerrainPatch> list) => _list = list;

    /// <summary>
    /// A set of <paramref name="patches"/>, oldest first; a later patch of an id already given replaces the earlier in its place.
    /// </summary>
    public static TerrainPatches Of(IEnumerable<TerrainPatch> patches)
    {
        var set = Empty;
        foreach (var patch in patches) set = set.With(patch);
        return set;
    }

    /// <summary>
    /// The patches, oldest first.
    /// </summary>
    public IReadOnlyList<TerrainPatch> All => _list.Items;

    /// <summary>
    /// The number of patches.
    /// </summary>
    public int Count => _list.Items.Length;

    /// <summary>
    /// Whether there are none.
    /// </summary>
    public bool IsEmpty => _list.Items.Length == 0;

    #region Changing

    /// <summary>
    /// This set with <paramref name="patch"/>: in place of the patch of its id, else after every other.
    /// </summary>
    public TerrainPatches With(TerrainPatch patch) => new(_list.With(patch));

    /// <summary>
    /// This set without the patch <paramref name="id"/> (this set when it has none): what lies under it shows again.
    /// </summary>
    public TerrainPatches Without(string id)
    {
        var list = _list.Without(id);
        if (ReferenceEquals(list, _list)) return this;

        return list.Items.Length == 0 ? Empty : new TerrainPatches(list);
    }

    /// <summary>
    /// The patch <paramref name="id"/>, or null.
    /// </summary>
    public TerrainPatch? Find(string id) => _list.Find(id);

    #endregion

    #region Reading

    /// <summary>
    /// The patched sample at heightmap (<paramref name="column"/>, <paramref name="row"/>): the newest patch's that owns it; false where none does.
    /// </summary>
    public bool TryGet(int column, int row, out ushort value)
    {
        value = 0;
        if (!Touches(column, row, column + 1, row + 1)) return false;

        var items = _list.Items;
        for (int k = items.Length - 1; k >= 0; k--)
        {
            if (items[k].TryGet(column, row, out value)) return true;
        }

        return false;
    }

    /// <summary>
    /// Writes the patched samples of heightmap row <paramref name="row"/> into <paramref name="samples"/> (the whole row, column 0 first), the newest
    /// patch's last.
    /// </summary>
    public void ApplyRow(int row, Span<ushort> samples)
    {
        if (row < _list.Row0 || row >= _list.Row1) return;

        foreach (var patch in _list.Items) patch.ApplyRow(row, samples);
    }

    /// <summary>
    /// Whether any patch overlaps heightmap columns <paramref name="column0"/>..<paramref name="column1"/> and rows <paramref name="row0"/>..
    /// <paramref name="row1"/> (ends excluded).
    /// </summary>
    public bool Touches(int column0, int row0, int column1, int row1) => _list.Touches(column0, row0, column1, row1);

    #endregion

    #region Hashes and changes

    /// <summary>
    /// A hash of every patch in order (<see cref="GridPatch.Hash"/>), the same in every process; 0 for none.
    /// </summary>
    public ulong Hash => _list.Hash(WorldLayout.HeightmapSize);

    /// <summary>
    /// A hash of the patches that overlap heightmap columns <paramref name="column0"/>..<paramref name="column1"/> and rows
    /// <paramref name="row0"/>..<paramref name="row1"/> (ends excluded), in order, for a cache of that rectangle; 0 when none does, so the cache's key
    /// stays as without patches.
    /// </summary>
    public ulong Stamp(int column0, int row0, int column1, int row1) => _list.Stamp(column0, row0, column1, row1);

    /// <summary>
    /// The heightmap rectangles (ends excluded) where this set may read differently from <paramref name="previous"/>: each patch one of them has and
    /// the other has not, and, when the order of the patches both have changed, theirs too.
    /// </summary>
    public IReadOnlyList<(int Column0, int Row0, int Column1, int Row1)> ChangedSince(TerrainPatches previous)
    {
        ArgumentNullException.ThrowIfNull(previous);
        return _list.ChangedSince(previous._list);
    }

    #endregion
}
