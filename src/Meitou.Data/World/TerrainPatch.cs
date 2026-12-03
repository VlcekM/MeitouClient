namespace Meitou.Data.World;

/// <summary>
/// Raw heightmap samples that stand in for the ground's over a rectangle of the heightmap (docs/game/terrain-patches.md; Meitou's): a code mod
/// reshapes the ground with one (a levelled plot, a cut road). Only the samples it owns apply; the others show what lies under it. Immutable: its
/// arrays are copied in.
/// </summary>
public sealed class TerrainPatch
{
    /// <summary>
    /// The most samples a patch spans on a side.
    /// </summary>
    public const int MaxSide = 2049;

    /// <summary>
    /// The most UTF-8 bytes a patch's id may take (matched by <see cref="Save.SaveTerrainPatches"/>).
    /// </summary>
    public const int MaxIdBytes = 1024;

    /// <summary>
    /// The samples, row-major.
    /// </summary>
    readonly ushort[] _raw;

    /// <summary>
    /// Whether each sample applies, row-major; null when every one does.
    /// </summary>
    readonly bool[]? _owned;

    /// <summary>
    /// <see cref="Hash"/> once worked out; 0 before.
    /// </summary>
    ulong _hash;

    /// <summary>
    /// A patch <paramref name="id"/> of <paramref name="columns"/> × <paramref name="rows"/> <paramref name="raw"/> samples from heightmap sample
    /// (<paramref name="column0"/>, <paramref name="row0"/>), of which the samples <paramref name="owned"/> marks apply (all when null).
    /// </summary>
    public TerrainPatch(string id, int column0, int row0, int columns, int rows, ReadOnlySpan<ushort> raw, ReadOnlySpan<bool> owned = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        if (System.Text.Encoding.UTF8.GetByteCount(id) > MaxIdBytes)
            throw new ArgumentException($"Patch id exceeds {MaxIdBytes} UTF-8 bytes.", nameof(id));
        ArgumentOutOfRangeException.ThrowIfLessThan(columns, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(rows, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(columns, MaxSide);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(rows, MaxSide);
        if (column0 < 0 || row0 < 0 || column0 > WorldLayout.HeightmapSize - columns || row0 > WorldLayout.HeightmapSize - rows)
            throw new ArgumentOutOfRangeException(nameof(column0), $"{columns}x{rows} samples at ({column0}, {row0}) leave the heightmap.");
        if (raw.Length != columns * rows) throw new ArgumentException($"{raw.Length} samples for a {columns}x{rows} patch.", nameof(raw));
        if (!owned.IsEmpty && owned.Length != raw.Length)
            throw new ArgumentException($"{owned.Length} owned marks for {raw.Length} samples.", nameof(owned));

        (Id, Column0, Row0, Columns, Rows) = (id, column0, row0, columns, rows);
        _raw = raw.ToArray();
        _owned = owned.IsEmpty || !owned.Contains(false) ? null : owned.ToArray();
    }

    /// <summary>
    /// The patch's id: a second patch of the same id replaces it (<see cref="TerrainPatches.With"/>).
    /// </summary>
    public string Id { get; }

    /// <summary>
    /// The heightmap column of the patch's first sample (world +X).
    /// </summary>
    public int Column0 { get; }

    /// <summary>
    /// The heightmap row of the patch's first sample (world +Z).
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
    /// The samples, row-major.
    /// </summary>
    public ReadOnlySpan<ushort> Raw => _raw;

    /// <summary>
    /// Whether every sample applies.
    /// </summary>
    public bool OwnsAll => _owned is null;

    /// <summary>
    /// Whether patch sample (<paramref name="i"/>, <paramref name="j"/>) applies.
    /// </summary>
    public bool Owns(int i, int j) => _owned is null || _owned[j * Columns + i];

    /// <summary>
    /// The patch's sample at heightmap (<paramref name="column"/>, <paramref name="row"/>), when the patch covers and owns it.
    /// </summary>
    public bool TryGet(int column, int row, out ushort value)
    {
        value = 0;
        int i = column - Column0, j = row - Row0;
        if ((uint)i >= (uint)Columns || (uint)j >= (uint)Rows || !Owns(i, j)) return false;

        value = _raw[j * Columns + i];
        return true;
    }

    /// <summary>
    /// Writes the owned samples of heightmap row <paramref name="row"/> into <paramref name="samples"/> (the whole row, column 0 first).
    /// </summary>
    public void ApplyRow(int row, Span<ushort> samples)
    {
        int j = row - Row0;
        if ((uint)j >= (uint)Rows) return;

        var source = _raw.AsSpan(j * Columns, Columns);
        int width = Math.Min(Columns, samples.Length - Column0);
        if (width <= 0) return;

        if (_owned is null)
        {
            source[..width].CopyTo(samples[Column0..]);
            return;
        }

        var owned = _owned.AsSpan(j * Columns, Columns);
        for (int i = 0; i < width; i++)
        {
            if (owned[i]) samples[Column0 + i] = source[i];
        }
    }

    /// <summary>
    /// Whether the patch overlaps heightmap columns <paramref name="column0"/>..<paramref name="column1"/> and rows <paramref name="row0"/>..
    /// <paramref name="row1"/> (ends excluded).
    /// </summary>
    public bool Touches(int column0, int row0, int column1, int row1) =>
        column0 < Column1 && Column0 < column1 && row0 < Row1 && Row0 < row1;

    /// <summary>
    /// The same patch under <paramref name="id"/>.
    /// </summary>
    public TerrainPatch WithId(string id) => new(id, Column0, Row0, Columns, Rows, _raw, _owned);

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
    /// <see cref="Hash"/>, worked out (never 0).
    /// </summary>
    ulong WorkOutHash()
    {
        ulong hash = 14695981039346656037;
        foreach (char c in Id) hash = Mix(hash, c);
        foreach (int part in (int[])[Column0, Row0, Columns, Rows]) hash = Mix(hash, (ulong)part);
        foreach (ushort sample in _raw) hash = Mix(hash, sample);
        if (_owned is not null)
        {
            foreach (bool owned in _owned) hash = Mix(hash, owned ? 1UL : 2UL);
        }

        return hash == 0 ? 1 : hash;
    }

    /// <summary>
    /// One FNV-1a step.
    /// </summary>
    static ulong Mix(ulong hash, ulong part) => (hash ^ part) * 1099511628211;
}
