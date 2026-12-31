using Meitou.Content;

namespace Meitou.Data.World;

/// <summary>
/// The world heightmap, <c>data/newland/land/fullmap.tif</c>: 16385 × 16385 unsigned 16-bit samples, column
/// along world +X, row along world +Z, <see cref="WorldLayout.RawToHeight"/> to world units
/// (docs/formats/terrain.md). Reads from the file on demand; threads sharing one heightmap take the file in turn (<see cref="TiffImage"/>), so a
/// worker that reads much opens its own. Every read applies the holes and needles fix (<see cref="Repair"/>), then the terrain patches in force
/// (<see cref="Edits"/>, docs/game/terrain-patches.md).
/// </summary>
public sealed class TerrainHeightmap : IDisposable
{
    /// <summary>
    /// Path of the heightmap relative to the install's <c>data/</c> folder.
    /// </summary>
    public const string RelativePath = "newland/land/fullmap.tif";

    /// <summary>
    /// A heightmap over <paramref name="image"/>.
    /// </summary>
    TerrainHeightmap(TiffImage image, string? path)
    {
        Image = image;
        FilePath = path;
    }

    /// <summary>
    /// The TIFF the samples are read from.
    /// </summary>
    public TiffImage Image { get; }
    /// <summary>
    /// The file the heightmap was opened from, or null for a stream.
    /// </summary>
    public string? FilePath { get; }
    /// <summary>
    /// The holes and needles fix applied to every sample read (<see cref="HeightmapRepair"/>), or null.
    /// </summary>
    public HeightmapRepair? Repair { get; private init; }
    /// <summary>
    /// The layer of terrain patches applied to every read after <see cref="Repair"/>, or null for the ground as the file has it.
    /// </summary>
    public TerrainEditLayer? Edits { get; private init; }
    /// <summary>
    /// Samples per side.
    /// </summary>
    public int Size => Image.Width;

    /// <summary>
    /// Opens the install's heightmap (<see cref="RelativePath"/>), or the file an enabled mod rebinds it to (<see cref="PathOf"/>).
    /// </summary>
    public static TerrainHeightmap Open(GameInstall install) => Open(PathOf(install));

    /// <summary>
    /// The heightmap file the game reads: <see cref="RelativePath"/>, or an enabled mod's rebind of it (<see cref="ReKenshiRebinds"/>).
    /// </summary>
    public static string PathOf(GameInstall install) => ReKenshiRebinds.DataFile(install, RelativePath);

    /// <summary>
    /// Opens the heightmap at <paramref name="path"/>, with the holes and needles fix when it applies to that file
    /// (<see cref="HeightmapRepair.For"/>) and the game's terrain patches (<see cref="TerrainEditLayer.Shared"/>).
    /// </summary>
    public static TerrainHeightmap Open(string path) => Open(path, TerrainEditLayer.Shared);

    /// <summary>
    /// Opens the heightmap at <paramref name="path"/>, with the holes and needles fix when it applies to that file and the patches of
    /// <paramref name="edits"/> (none when null): a reader that must see the patches at a moment of its own choosing (the navmesh's) follows a layer
    /// of its own.
    /// </summary>
    public static TerrainHeightmap Open(string path, TerrainEditLayer? edits) =>
        FromImage(TiffImage.Open(path), path, HeightmapRepair.For(path), edits);

    /// <summary>
    /// As <see cref="Open(string, TerrainEditLayer)"/>, and other programs may write to the file meanwhile, or replace it.
    /// </summary>
    public static TerrainHeightmap OpenShared(string path, TerrainEditLayer? edits) =>
        FromImage(TiffImage.Open(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), ownsStream: true),
            path, HeightmapRepair.For(path), edits);

    /// <summary>
    /// Opens the heightmap at <paramref name="path"/> with the holes and needles fix when it applies, but without terrain patches: the ground as the
    /// world was made, which rules placed against the original terrain read (the foliage's, docs/game/terrain-patches.md).
    /// </summary>
    public static TerrainHeightmap OpenBase(string path) => FromImage(TiffImage.Open(path), path, HeightmapRepair.For(path), null);

    /// <summary>
    /// Opens the heightmap at <paramref name="path"/> as the file holds it, without the holes and needles fix or terrain patches.
    /// </summary>
    public static TerrainHeightmap OpenUnrepaired(string path) => FromImage(TiffImage.Open(path), path, null, null);

    /// <summary>
    /// Opens the heightmap in <paramref name="stream"/>.
    /// </summary>
    public static TerrainHeightmap Open(Stream stream) => FromImage(TiffImage.Open(stream), null, null, null);

    /// <summary>
    /// Opens the heightmap in <paramref name="stream"/>, applying the patches of <paramref name="edits"/> to every read.
    /// </summary>
    public static TerrainHeightmap Open(Stream stream, TerrainEditLayer? edits) => FromImage(TiffImage.Open(stream), null, null, edits);

    /// <summary>
    /// <paramref name="image"/> as a heightmap; throws (and closes it) unless it is a square 16-bit image.
    /// </summary>
    static TerrainHeightmap FromImage(TiffImage image, string? path, HeightmapRepair? repair, TerrainEditLayer? edits)
    {
        if (image.BitsPerSample != 16 || image.Width != image.Height)
        {
            image.Dispose();
            throw new InvalidDataException($"Heightmap must be a square 16-bit image, got {image.Width}x{image.Height} at {image.BitsPerSample} bits.");
        }
        return new TerrainHeightmap(image, path) { Repair = repair, Edits = edits };
    }

    /// <summary>
    /// The patches a read applies: the layer's at this moment, or none.
    /// </summary>
    TerrainPatches Patches => Edits?.Current ?? TerrainPatches.Empty;

    /// <summary>
    /// The raw sample at (<paramref name="column"/>, <paramref name="row"/>).
    /// </summary>
    public ushort Sample(int column, int row) => Sample(column, row, Patches);

    /// <summary>
    /// The raw sample at (<paramref name="column"/>, <paramref name="row"/>) with <paramref name="patches"/> applied.
    /// </summary>
    ushort Sample(int column, int row, TerrainPatches patches)
    {
        if (patches.TryGet(column, row, out var patched)) return patched;

        return Repair is { } repair && repair.TryGet(column, row, out var value) ? value : Image.ReadSample(column, row);
    }

    /// <summary>
    /// Reads one row of raw samples into <paramref name="destination"/>.
    /// </summary>
    public void ReadRow(int row, Span<ushort> destination)
    {
        Image.ReadRow(row, destination);
        Repair?.Apply(row, destination);
        Patches.ApplyRow(row, destination);
    }

    /// <summary>
    /// Bilinearly interpolated world height at (<paramref name="x"/>, <paramref name="z"/>), assuming this
    /// heightmap covers the whole world (<see cref="WorldLayout"/>). Points outside are clamped to the edge.
    /// </summary>
    public float HeightAt(double x, double z) => HeightAt(x, z, Patches);

    /// <summary>
    /// <see cref="HeightAt(double, double)"/> under <paramref name="patches"/> in place of the layer's: the ground as another set of patches makes
    /// it.
    /// </summary>
    public float HeightAt(double x, double z, TerrainPatches patches)
    {
        ArgumentNullException.ThrowIfNull(patches);
        double scale = (Size - 1) / (double)WorldLayout.WorldSize;
        double u = Math.Clamp((x + WorldLayout.HalfWorldSize) * scale, 0, Size - 1);
        double v = Math.Clamp((z + WorldLayout.HalfWorldSize) * scale, 0, Size - 1);
        int c = Math.Min((int)u, Size - 2), r = Math.Min((int)v, Size - 2);
        double fu = u - c, fv = v - r;
        double h = Sample(c, r, patches) * (1 - fu) * (1 - fv) + Sample(c + 1, r, patches) * fu * (1 - fv) +
                   Sample(c, r + 1, patches) * (1 - fu) * fv + Sample(c + 1, r + 1, patches) * fu * fv;
        return (float)(h * (WorldLayout.MaxHeight / ushort.MaxValue));
    }

    /// <summary>
    /// The lowest ground a building stands on: the water floor (docs/formats/zones.md "Placement height").
    /// </summary>
    public const float BuildingGroundFloor = 100;

    /// <summary>
    /// The ground an outdoor building stands on in the original (docs/formats/zones.md "Placement height"): each zone keeps a coarse copy of its
    /// heights, every other sample (36 units apart), interpolated bilinearly, and nothing lower than <see cref="BuildingGroundFloor"/>. Up to ~16
    /// units off <see cref="HeightAt"/> on steep ground.
    /// </summary>
    public float BuildingGroundAt(double x, double z)
    {
        int last = (Size - 1) / 2 - 1;
        double scale = (Size - 1) / (double)WorldLayout.WorldSize / 2;
        double u = Math.Clamp((x + WorldLayout.HalfWorldSize) * scale, 0, last + 1);
        double v = Math.Clamp((z + WorldLayout.HalfWorldSize) * scale, 0, last + 1);
        int c = Math.Min((int)u, last), r = Math.Min((int)v, last);
        double fu = u - c, fv = v - r;
        var p = Patches;
        double h = Sample(2 * c, 2 * r, p) * (1 - fu) * (1 - fv) + Sample(2 * c + 2, 2 * r, p) * fu * (1 - fv) +
                   Sample(2 * c, 2 * r + 2, p) * (1 - fu) * fv + Sample(2 * c + 2, 2 * r + 2, p) * fu * fv;
        return MathF.Max(BuildingGroundFloor, (float)(h * (WorldLayout.MaxHeight / ushort.MaxValue)));
    }

    /// <summary>
    /// Every <paramref name="step"/>-th sample on both axes (point sampling, starting at 0), streaming the file
    /// once. Returns a row-major grid of <c>(Size - 1) / step + 1</c> samples per side.
    /// </summary>
    public ushort[] Downsample(int step, out int size)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(step, 1);
        size = (Size - 1) / step + 1;
        var result = new ushort[size * size];
        var bytes = new byte[Image.BytesPerRow];
        var row = new ushort[Size];
        var patches = Patches;
        for (int r = 0, y = 0; y < size; r += step, y++)
        {
            Image.ReadRowBytes(r, bytes);
            Image.DecodeRow(bytes, row);
            Repair?.Apply(r, row);
            patches.ApplyRow(r, row);
            for (int x = 0; x < size; x++)
                result[y * size + x] = row[x * step];
        }
        return result;
    }

    /// <summary>
    /// Reads a window of <paramref name="columns"/> × <paramref name="rows"/> points, every <paramref name="step"/>-th
    /// sample from (<paramref name="column0"/>, <paramref name="row0"/>), reading each needed row once. Points past the
    /// heightmap's edge take the nearest edge sample.
    /// </summary>
    public HeightWindow ReadWindow(int column0, int row0, int columns, int rows, int step = 1)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(step, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(columns, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(rows, 1);
        var raw = new ushort[columns * rows];
        var row = new ushort[Size];
        // Only the columns asked for are read; the patches write to the row as a whole, and what they write beside is not looked at.
        int first = Math.Clamp(column0, 0, Size - 1), last = Math.Clamp(column0 + (columns - 1) * step, 0, Size - 1);
        var patches = Patches;
        int lastRow = -1;
        for (int j = 0; j < rows; j++)
        {
            int r = Math.Clamp(row0 + j * step, 0, Size - 1);
            if (r != lastRow)
            {
                Image.ReadRowPart(r, first, row.AsSpan(first, last - first + 1));
                Repair?.Apply(r, row);
                patches.ApplyRow(r, row);
                lastRow = r;
            }
            for (int i = 0; i < columns; i++)
                raw[j * columns + i] = row[Math.Clamp(column0 + i * step, 0, Size - 1)];
        }
        return new HeightWindow(column0, row0, step, columns, rows, raw);
    }

    /// <summary>
    /// Calls <paramref name="visit"/> with every row in order (the span is reused between calls).
    /// </summary>
    public void ForEachRow(Action<int, ReadOnlySpan<ushort>> visit)
    {
        var bytes = new byte[Image.BytesPerRow];
        var row = new ushort[Size];
        var patches = Patches;
        for (int r = 0; r < Size; r++)
        {
            Image.ReadRowBytes(r, bytes);
            Image.DecodeRow(bytes, row);
            Repair?.Apply(r, row);
            patches.ApplyRow(r, row);
            visit(r, row);
        }
    }

    /// <summary>
    /// Closes the file.
    /// </summary>
    public void Dispose() => Image.Dispose();
}

/// <summary>
/// A square tile of raw little-endian unsigned 16-bit samples without a header, as in the legacy
/// <c>data/land/grasssplits/fullmap.X.Y.raw</c> (257 × 257). Neighbouring tiles share their edge samples.
/// </summary>
public sealed class RawHeightTile
{
    /// <summary>
    /// A tile of <paramref name="size"/>² <paramref name="samples"/>.
    /// </summary>
    RawHeightTile(int size, ushort[] samples)
    {
        Size = size;
        Samples = samples;
    }

    /// <summary>
    /// Samples per side.
    /// </summary>
    public int Size { get; }

    /// <summary>
    /// Row-major samples, <see cref="Size"/> × <see cref="Size"/>.
    /// </summary>
    public ushort[] Samples { get; }

    /// <summary>
    /// The raw sample at (<paramref name="column"/>, <paramref name="row"/>).
    /// </summary>
    public ushort this[int column, int row] => Samples[row * Size + column];

    /// <summary>
    /// Reads the tile file at <paramref name="path"/> (<see cref="GameFiles.Resolve"/>d ignoring case).
    /// </summary>
    public static RawHeightTile ReadFile(string path) => Read(File.ReadAllBytes(GameFiles.Resolve(path)));

    /// <summary>
    /// Parses a tile; throws unless the data is a square grid of 16-bit samples.
    /// </summary>
    public static RawHeightTile Read(ReadOnlySpan<byte> data)
    {
        int size = (int)Math.Round(Math.Sqrt(data.Length / 2.0));
        if (data.Length % 2 != 0 || size * size * 2 != data.Length)
            throw new InvalidDataException($"{data.Length} bytes is not a square grid of 16-bit samples.");
        var samples = new ushort[size * size];
        for (int i = 0; i < samples.Length; i++)
            samples[i] = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(data[(i * 2)..]);
        return new RawHeightTile(size, samples);
    }

    /// <summary>
    /// Parses the tile indices from <c>fullmap.X.Y.raw</c>.
    /// </summary>
    public static bool TryParseFileName(string path, out int x, out int y)
    {
        x = y = 0;
        var parts = Path.GetFileName(path).Split('.');
        return parts is [_, var a, var b, var ext] && ext.Equals("raw", StringComparison.OrdinalIgnoreCase) &&
               int.TryParse(a, out x) && int.TryParse(b, out y);
    }
}