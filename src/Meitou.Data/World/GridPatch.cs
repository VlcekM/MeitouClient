namespace Meitou.Data.World;

/// <summary>
/// A rectangle of raw samples over one of the world's grids (the heightmap, <see cref="TerrainPatch"/>; the ground paint, the biome blend map and the
/// area cells, <see cref="MapPatch"/>) that stands in for the map's own under it (docs/game/terrain-patches.md, docs/game/map-patches.md; Meitou's).
/// Only the samples it owns apply; the others show what lies under it. Immutable.
/// </summary>
public abstract class GridPatch
{
    /// <summary>
    /// The most UTF-8 bytes a patch's id may take (matched by the save files).
    /// </summary>
    public const int MaxIdBytes = 1024;

    /// <summary>
    /// Whether each sample applies, row-major; null when every one does.
    /// </summary>
    readonly bool[]? _owned;

    /// <summary>
    /// <see cref="Hash"/> once worked out; 0 before.
    /// </summary>
    ulong _hash;

    /// <summary>
    /// A patch <paramref name="id"/> of <paramref name="columns"/> × <paramref name="rows"/> samples (<paramref name="samples"/> given) from grid point
    /// (<paramref name="column0"/>, <paramref name="row0"/>) of a <paramref name="gridSize"/>-square grid, at most <paramref name="maxSide"/> a side, of
    /// which the samples <paramref name="owned"/> marks apply (all when empty).
    /// </summary>
    private protected GridPatch(string id, int column0, int row0, int columns, int rows, int samples, ReadOnlySpan<bool> owned, int gridSize,
        int maxSide)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        if (System.Text.Encoding.UTF8.GetByteCount(id) > MaxIdBytes)
            throw new ArgumentException($"Patch id exceeds {MaxIdBytes} UTF-8 bytes.", nameof(id));
        ArgumentOutOfRangeException.ThrowIfLessThan(columns, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(rows, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(columns, maxSide);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(rows, maxSide);
        if (column0 < 0 || row0 < 0 || column0 > gridSize - columns || row0 > gridSize - rows)
            throw new ArgumentOutOfRangeException(nameof(column0), $"{columns}x{rows} samples at ({column0}, {row0}) leave the map.");
        if (samples != columns * rows) throw new ArgumentException($"{samples} samples for a {columns}x{rows} patch.", nameof(samples));
        if (!owned.IsEmpty && owned.Length != samples)
            throw new ArgumentException($"{owned.Length} owned marks for {samples} samples.", nameof(owned));

        (Id, Column0, Row0, Columns, Rows) = (id, column0, row0, columns, rows);
        _owned = owned.IsEmpty || !owned.Contains(false) ? null : owned.ToArray();
    }

    /// <summary>
    /// The patch's id: a second patch of the same id replaces it.
    /// </summary>
    public string Id { get; }

    /// <summary>
    /// The grid column of the patch's first sample (world +X).
    /// </summary>
    public int Column0 { get; }

    /// <summary>
    /// The grid row of the patch's first sample (world +Z).
    /// </summary>
    public int Row0 { get; }

    /// <summary>
    /// Samples along X.
    /// </summary>
    public int Columns { get; }

    /// <summary>
    /// Samples along Z.
    /// </summary>
    public int Rows { get; }

    /// <summary>
    /// The column past the patch's last.
    /// </summary>
    public int Column1 => Column0 + Columns;

    /// <summary>
    /// The row past the patch's last.
    /// </summary>
    public int Row1 => Row0 + Rows;

    /// <summary>
    /// Whether every sample applies.
    /// </summary>
    public bool OwnsAll => _owned is null;

    /// <summary>
    /// Whether patch sample (<paramref name="i"/>, <paramref name="j"/>) applies.
    /// </summary>
    public bool Owns(int i, int j) => _owned is null || _owned[j * Columns + i];

    /// <summary>
    /// The owned marks, row-major, or null when every sample applies (for a copy under another id).
    /// </summary>
    private protected bool[]? OwnedMarks => _owned;

    /// <summary>
    /// Whether another patch of this id covers the same rectangle with the same samples and ownership. A hash alone cannot distinguish every edit.
    /// </summary>
    internal bool SameContent(GridPatch other)
    {
        if (Column0 != other.Column0 || Row0 != other.Row0 || Columns != other.Columns || Rows != other.Rows) return false;
        if (!_owned.AsSpan().SequenceEqual(other._owned)) return false;

        return (this, other) switch
        {
            (TerrainPatch a, TerrainPatch b) => a.Raw.SequenceEqual(b.Raw),
            (MapPatch a, MapPatch b) => a.Kind == b.Kind && a.Biome == b.Biome && a.Samples.SequenceEqual(b.Samples),
            _ => false,
        };
    }

    /// <summary>
    /// Whether the patch overlaps grid columns <paramref name="column0"/>..<paramref name="column1"/> and rows <paramref name="row0"/>..
    /// <paramref name="row1"/> (ends excluded).
    /// </summary>
    public bool Touches(int column0, int row0, int column1, int row1) =>
        column0 < Column1 && Column0 < column1 && row0 < Row1 && Row0 < row1;

    /// <summary>
    /// A hash of the id, the rectangle, the samples and which apply, the same in every process (FNV-1a), for state hashes and cache keys.
    /// </summary>
    public ulong Hash
    {
        get
        {
            if (_hash == 0) _hash = WorkOutHash();
            return _hash;
        }
    }

    /// <summary>
    /// <see cref="Hash"/>, worked out (never 0): the id, the rectangle, <see cref="MixSamples"/>, then the owned marks.
    /// </summary>
    ulong WorkOutHash()
    {
        ulong hash = 14695981039346656037;
        foreach (char c in Id) hash = Mix(hash, c);
        foreach (int part in (int[])[Column0, Row0, Columns, Rows]) hash = Mix(hash, (ulong)part);
        hash = MixSamples(hash);
        if (_owned is not null)
        {
            foreach (bool owned in _owned) hash = Mix(hash, owned ? 1UL : 2UL);
        }

        return hash == 0 ? 1 : hash;
    }

    /// <summary>
    /// Mixes the patch's own content (its samples, and anything else that makes it) into <paramref name="hash"/>.
    /// </summary>
    private protected abstract ulong MixSamples(ulong hash);

    /// <summary>
    /// One FNV-1a step.
    /// </summary>
    private protected static ulong Mix(ulong hash, ulong part) => (hash ^ part) * 1099511628211;
}

/// <summary>
/// The ordered list behind a set of <see cref="GridPatch"/>es (<see cref="TerrainPatches"/>, <see cref="MapPatches"/>): oldest first, a patch of an id
/// already in it replacing that one in its place. Immutable; each change makes a new list.
/// </summary>
internal sealed class GridPatchList<TPatch> where TPatch : GridPatch
{
    /// <summary>
    /// No patches.
    /// </summary>
    public static readonly GridPatchList<TPatch> Empty = new([]);

    /// <summary>
    /// The patches, oldest first.
    /// </summary>
    public readonly TPatch[] Items;

    /// <summary>
    /// The rectangle every patch lies in (ends excluded); empty when there are none.
    /// </summary>
    readonly (int Column0, int Row0, int Column1, int Row1) _bounds;

    /// <summary>
    /// <see cref="Hash"/> once worked out; 0 before.
    /// </summary>
    ulong _hash;

    /// <summary>
    /// A list of <paramref name="items"/>, oldest first.
    /// </summary>
    GridPatchList(TPatch[] items)
    {
        Items = items;
        _bounds = items.Length == 0
            ? (0, 0, 0, 0)
            : (items.Min(p => p.Column0), items.Min(p => p.Row0), items.Max(p => p.Column1), items.Max(p => p.Row1));
    }

    /// <summary>
    /// The rows any patch covers start here (inclusive).
    /// </summary>
    public int Row0 => _bounds.Row0;

    /// <summary>
    /// The rows any patch covers end here (exclusive).
    /// </summary>
    public int Row1 => _bounds.Row1;

    /// <summary>
    /// This list with <paramref name="patch"/>: in place of the patch of its id, else after every other.
    /// </summary>
    public GridPatchList<TPatch> With(TPatch patch)
    {
        ArgumentNullException.ThrowIfNull(patch);
        int at = IndexOf(patch.Id);
        if (at >= 0)
        {
            var replaced = (TPatch[])Items.Clone();
            replaced[at] = patch;
            return new GridPatchList<TPatch>(replaced);
        }

        return new GridPatchList<TPatch>([.. Items, patch]);
    }

    /// <summary>
    /// This list without the patch <paramref name="id"/> (this list when it has none).
    /// </summary>
    public GridPatchList<TPatch> Without(string id)
    {
        int at = IndexOf(id);
        if (at < 0) return this;

        return Items.Length == 1 ? Empty : new GridPatchList<TPatch>([.. Items[..at], .. Items[(at + 1)..]]);
    }

    /// <summary>
    /// The patch <paramref name="id"/>, or null.
    /// </summary>
    public TPatch? Find(string id) => IndexOf(id) is >= 0 and var at ? Items[at] : null;

    /// <summary>
    /// The index of the patch <paramref name="id"/>, or -1.
    /// </summary>
    int IndexOf(string id) => Array.FindIndex(Items, p => string.Equals(p.Id, id, StringComparison.Ordinal));

    /// <summary>
    /// Whether any patch overlaps grid columns <paramref name="column0"/>..<paramref name="column1"/> and rows <paramref name="row0"/>..
    /// <paramref name="row1"/> (ends excluded).
    /// </summary>
    public bool Touches(int column0, int row0, int column1, int row1)
    {
        if (Items.Length == 0) return false;
        if (column0 >= _bounds.Column1 || _bounds.Column0 >= column1 || row0 >= _bounds.Row1 || _bounds.Row0 >= row1) return false;

        foreach (var patch in Items)
        {
            if (patch.Touches(column0, row0, column1, row1)) return true;
        }

        return false;
    }

    /// <summary>
    /// A hash of every patch in order over a <paramref name="gridSize"/>-square grid, the same in every process; 0 for none.
    /// </summary>
    public ulong Hash(int gridSize)
    {
        if (_hash == 0 && Items.Length > 0) _hash = Stamp(0, 0, gridSize, gridSize);
        return _hash;
    }

    /// <summary>
    /// A hash of the patches that overlap grid columns <paramref name="column0"/>..<paramref name="column1"/> and rows <paramref name="row0"/>..
    /// <paramref name="row1"/> (ends excluded), in order, for a cache of that rectangle; 0 when none does, so the cache's key stays as without patches.
    /// </summary>
    public ulong Stamp(int column0, int row0, int column1, int row1)
    {
        ulong hash = 0;
        foreach (var patch in Items)
        {
            if (!patch.Touches(column0, row0, column1, row1)) continue;

            hash = ((hash == 0 ? 14695981039346656037 : hash) ^ patch.Hash) * 1099511628211;
        }

        return hash;
    }

    /// <summary>
    /// The grid rectangles (ends excluded) where this list may read differently from <paramref name="previous"/>: each patch one of them has and the
    /// other has not, and, when the order of the patches both have changed, theirs too.
    /// </summary>
    public IReadOnlyList<(int Column0, int Row0, int Column1, int Row1)> ChangedSince(GridPatchList<TPatch> previous)
    {
        ArgumentNullException.ThrowIfNull(previous);
        if (ReferenceEquals(previous, this)) return [];

        var current = MatchPrevious(previous);
        var kept = current.Intersect(previous.Items);
        bool reordered = !kept.SequenceEqual(previous.Items.Intersect(current));
        var changed = reordered
            ? current.Union(previous.Items)
            : current.Except(previous.Items).Union(previous.Items.Except(current));

        return [.. changed.Select(p => (p.Column0, p.Row0, p.Column1, p.Row1))];
    }

    /// <summary>
    /// A save can be decoded twice into separate objects. Reuse the previous references for identical patches so the set operations compare
    /// by reference and each patch's samples are compared at most once.
    /// </summary>
    TPatch[] MatchPrevious(GridPatchList<TPatch> previous)
    {
        if (Items.Length == 0 || previous.Items.Length == 0) return Items;

        var byId = previous.Items.ToDictionary(p => p.Id, StringComparer.Ordinal);
        TPatch[]? matched = null;
        for (int i = 0; i < Items.Length; i++)
        {
            var patch = Items[i];
            if (!byId.TryGetValue(patch.Id, out var old) || ReferenceEquals(old, patch) || !patch.SameContent(old)) continue;

            matched ??= (TPatch[])Items.Clone();
            matched[i] = old;
        }

        return matched ?? Items;
    }
}
