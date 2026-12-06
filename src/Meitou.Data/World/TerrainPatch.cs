namespace Meitou.Data.World;

/// <summary>
/// Raw heightmap samples that stand in for the ground's over a rectangle of the heightmap (docs/game/terrain-patches.md; Meitou's): a code mod
/// reshapes the ground with one (a levelled plot, a cut road). Only the samples it owns apply; the others show what lies under it. Immutable: its
/// arrays are copied in.
/// </summary>
public sealed class TerrainPatch : GridPatch
{
    /// <summary>
    /// The most samples a patch spans on a side.
    /// </summary>
    public const int MaxSide = 2049;

    /// <summary>
    /// The most UTF-8 bytes a patch's id may take (matched by <see cref="Save.SaveTerrainPatches"/>).
    /// </summary>
    public new const int MaxIdBytes = GridPatch.MaxIdBytes;

    /// <summary>
    /// The samples, row-major.
    /// </summary>
    readonly ushort[] _raw;

    /// <summary>
    /// A patch <paramref name="id"/> of <paramref name="columns"/> × <paramref name="rows"/> <paramref name="raw"/> samples from heightmap sample
    /// (<paramref name="column0"/>, <paramref name="row0"/>), of which the samples <paramref name="owned"/> marks apply (all when null).
    /// </summary>
    public TerrainPatch(string id, int column0, int row0, int columns, int rows, ReadOnlySpan<ushort> raw, ReadOnlySpan<bool> owned = default)
        : base(id, column0, row0, columns, rows, raw.Length, owned, WorldLayout.HeightmapSize, MaxSide) =>
        _raw = raw.ToArray();

    /// <summary>
    /// The samples, row-major.
    /// </summary>
    public ReadOnlySpan<ushort> Raw => _raw;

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
    public void ApplyRow(int row, Span<ushort> samples) => GridRows.Apply(this, _raw, row, samples);

    /// <summary>
    /// The same patch under <paramref name="id"/>.
    /// </summary>
    public TerrainPatch WithId(string id) => new(id, Column0, Row0, Columns, Rows, _raw, OwnedMarks);

    /// <summary>
    /// Mixes the samples into <paramref name="hash"/>.
    /// </summary>
    private protected override ulong MixSamples(ulong hash)
    {
        foreach (ushort sample in _raw) hash = Mix(hash, sample);
        return hash;
    }
}

/// <summary>
/// Writing a patch's row of samples over a whole grid row, shared by the patch kinds.
/// </summary>
internal static class GridRows
{
    /// <summary>
    /// Writes the owned samples of grid row <paramref name="row"/> of <paramref name="patch"/> (samples <paramref name="source"/>, row-major) into
    /// <paramref name="samples"/> (the whole row, column 0 first).
    /// </summary>
    public static void Apply<T>(GridPatch patch, T[] source, int row, Span<T> samples)
    {
        int j = row - patch.Row0;
        if ((uint)j >= (uint)patch.Rows) return;

        var from = source.AsSpan(j * patch.Columns, patch.Columns);
        int width = Math.Min(patch.Columns, samples.Length - patch.Column0);
        if (width <= 0) return;

        if (patch.OwnsAll)
        {
            from[..width].CopyTo(samples[patch.Column0..]);
            return;
        }

        for (int i = 0; i < width; i++)
        {
            if (patch.Owns(i, j)) samples[patch.Column0 + i] = from[i];
        }
    }
}
