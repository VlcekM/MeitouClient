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
    public static readonly TerrainPatches Empty = new([]);

    /// <summary>
    /// The patches, oldest first.
    /// </summary>
    readonly TerrainPatch[] _patches;

    /// <summary>
    /// The rectangle every patch lies in (ends excluded); empty when there are none.
    /// </summary>
    readonly (int Column0, int Row0, int Column1, int Row1) _bounds;

    /// <summary>
    /// <see cref="Hash"/> once worked out; 0 before.
    /// </summary>
    ulong _hash;

    /// <summary>
    /// A set of <paramref name="patches"/>, oldest first.
    /// </summary>
    TerrainPatches(TerrainPatch[] patches)
    {
        _patches = patches;
        _bounds = patches.Length == 0
            ? (0, 0, 0, 0)
            : (patches.Min(p => p.Column0), patches.Min(p => p.Row0), patches.Max(p => p.Column1), patches.Max(p => p.Row1));
    }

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
    public IReadOnlyList<TerrainPatch> All => _patches;

    /// <summary>
    /// The number of patches.
    /// </summary>
    public int Count => _patches.Length;

    /// <summary>
    /// Whether there are none.
    /// </summary>
    public bool IsEmpty => _patches.Length == 0;

    #region Changing

    /// <summary>
    /// This set with <paramref name="patch"/>: in place of the patch of its id, else after every other.
    /// </summary>
    public TerrainPatches With(TerrainPatch patch)
    {
        ArgumentNullException.ThrowIfNull(patch);
        int at = IndexOf(patch.Id);
        if (at >= 0)
        {
            var replaced = (TerrainPatch[])_patches.Clone();
            replaced[at] = patch;
            return new TerrainPatches(replaced);
        }

        return new TerrainPatches([.. _patches, patch]);
    }

    /// <summary>
    /// This set without the patch <paramref name="id"/> (this set when it has none): what lies under it shows again.
    /// </summary>
    public TerrainPatches Without(string id)
    {
        int at = IndexOf(id);
        if (at < 0) return this;

        return _patches.Length == 1 ? Empty : new TerrainPatches([.. _patches[..at], .. _patches[(at + 1)..]]);
    }

    /// <summary>
    /// The patch <paramref name="id"/>, or null.
    /// </summary>
    public TerrainPatch? Find(string id) => IndexOf(id) is >= 0 and var at ? _patches[at] : null;

    /// <summary>
    /// The index of the patch <paramref name="id"/>, or -1.
    /// </summary>
    int IndexOf(string id) => Array.FindIndex(_patches, p => string.Equals(p.Id, id, StringComparison.Ordinal));

    #endregion

    #region Reading

    /// <summary>
    /// The patched sample at heightmap (<paramref name="column"/>, <paramref name="row"/>): the newest patch's that owns it; false where none does.
    /// </summary>
    public bool TryGet(int column, int row, out ushort value)
    {
        value = 0;
        if (!Touches(column, row, column + 1, row + 1)) return false;

        for (int k = _patches.Length - 1; k >= 0; k--)
        {
            if (_patches[k].TryGet(column, row, out value)) return true;
        }

        return false;
    }

    /// <summary>
    /// Writes the patched samples of heightmap row <paramref name="row"/> into <paramref name="samples"/> (the whole row, column 0 first), the newest
    /// patch's last.
    /// </summary>
    public void ApplyRow(int row, Span<ushort> samples)
    {
        if (row < _bounds.Row0 || row >= _bounds.Row1) return;

        foreach (var patch in _patches) patch.ApplyRow(row, samples);
    }

    /// <summary>
    /// Whether any patch overlaps heightmap columns <paramref name="column0"/>..<paramref name="column1"/> and rows <paramref name="row0"/>..
    /// <paramref name="row1"/> (ends excluded).
    /// </summary>
    public bool Touches(int column0, int row0, int column1, int row1)
    {
        if (IsEmpty) return false;
        if (column0 >= _bounds.Column1 || _bounds.Column0 >= column1 || row0 >= _bounds.Row1 || _bounds.Row0 >= row1) return false;

        foreach (var patch in _patches)
        {
            if (patch.Touches(column0, row0, column1, row1)) return true;
        }

        return false;
    }

    #endregion

    #region Hashes and changes

    /// <summary>
    /// A hash of every patch in order (<see cref="TerrainPatch.Hash"/>), the same in every process; 0 for none.
    /// </summary>
    public ulong Hash
    {
        get
        {
            if (_hash == 0 && !IsEmpty) _hash = Stamp(0, 0, WorldLayout.HeightmapSize, WorldLayout.HeightmapSize);
            return _hash;
        }
    }

    /// <summary>
    /// A hash of the patches that overlap heightmap columns <paramref name="column0"/>..<paramref name="column1"/> and rows
    /// <paramref name="row0"/>..<paramref name="row1"/> (ends excluded), in order, for a cache of that rectangle; 0 when none does, so the cache's key
    /// stays as without patches.
    /// </summary>
    public ulong Stamp(int column0, int row0, int column1, int row1)
    {
        ulong hash = 0;
        foreach (var patch in _patches)
        {
            if (!patch.Touches(column0, row0, column1, row1)) continue;

            hash = ((hash == 0 ? 14695981039346656037 : hash) ^ patch.Hash) * 1099511628211;
        }

        return hash;
    }

    /// <summary>
    /// The heightmap rectangles (ends excluded) where this set may read differently from <paramref name="previous"/>: each patch one of them has and
    /// the other has not, and, when the order of the patches both have changed, theirs too.
    /// </summary>
    public IReadOnlyList<(int Column0, int Row0, int Column1, int Row1)> ChangedSince(TerrainPatches previous)
    {
        ArgumentNullException.ThrowIfNull(previous);
        if (ReferenceEquals(previous, this)) return [];

        var kept = _patches.Intersect(previous._patches).ToArray();
        bool reordered = !kept.SequenceEqual(previous._patches.Intersect(_patches));
        var changed = reordered ? _patches.Union(previous._patches) : _patches.Except(previous._patches).Union(previous._patches.Except(_patches));

        return [.. changed.Select(p => (p.Column0, p.Row0, p.Column1, p.Row1))];
    }

    #endregion
}
