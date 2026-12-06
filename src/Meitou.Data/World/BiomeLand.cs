using System.Runtime.CompilerServices;
using Meitou.Content;
using Meitou.Data.Fcs;

namespace Meitou.Data.World;

/// <summary>
/// The biome maps with the biome patches in force painted over them (docs/game/map-patches.md): the cells a patch touches are derived again
/// (<see cref="BiomeCell"/>), every other cell reads the files. What every reader of the biomes asks while a biome patch is in force: the terrain's
/// slots, blend and ground colour, the foliage, the footsteps, the ambient light, the water. Immutable; one derivation per set of patches is shared
/// (<see cref="Of"/>).
/// </summary>
public sealed class BiomeLand
{
    /// <summary>
    /// Guards <see cref="s_last"/>.
    /// </summary>
    static readonly Lock Gate = new();

    /// <summary>
    /// Each database's BIOMES colours by record id.
    /// </summary>
    static readonly ConditionalWeakTable<GameDatabase, Dictionary<string, uint>> Colours = [];

    /// <summary>
    /// The land last derived.
    /// </summary>
    static volatile BiomeLand? s_last;

    /// <summary>
    /// The derived cells by <c>z × cells + x</c>.
    /// </summary>
    readonly Dictionary<int, BiomeCell> _cells;

    /// <summary>
    /// Each derived cell's stamp of the patches over it and its neighbours (<see cref="MapPatches.Stamp"/>), to keep the cell while they stay the
    /// same.
    /// </summary>
    readonly Dictionary<int, ulong> _stamps;

    /// <summary>
    /// Each painted cell's patches' stamp, to keep its painting while they stay the same.
    /// </summary>
    readonly Dictionary<int, ulong> _paintStamps;

    /// <summary>
    /// The land of <paramref name="files"/> under <paramref name="patches"/>.
    /// </summary>
    BiomeLand(BiomeFiles files, MapPatches patches, Dictionary<int, BiomeCell> cells, Dictionary<int, ulong> stamps,
        Dictionary<int, ulong> paintStamps, IReadOnlyList<string> unknown) =>
        (Files, Patches, _cells, _stamps, _paintStamps, UnknownBiomes) = (files, patches, cells, stamps, paintStamps, unknown);

    /// <summary>
    /// The files painted over.
    /// </summary>
    public BiomeFiles Files { get; }

    /// <summary>
    /// The biome patches in force.
    /// </summary>
    public MapPatches Patches { get; }

    /// <summary>
    /// The BIOMES record ids patches name that the game data has not (those patches paint nothing).
    /// </summary>
    public IReadOnlyList<string> UnknownBiomes { get; }

    /// <summary>
    /// The derived cells that got more than five biomes, so the lightest were left out.
    /// </summary>
    public int TrimmedCells => _cells.Values.Count(c => c.Trimmed);

    #region Shared derivation

    /// <summary>
    /// The cached derivation for <paramref name="patches"/> if it is already derived (<see cref="Of(GameInstall, IReadOnlyDictionary{string, uint}, MapPatches)"/>),
    /// else null. Never blocks, reads files or derives cells.
    /// </summary>
    public static BiomeLand? Cached(MapPatches patches) =>
        !patches.IsEmpty && s_last is { } last && ReferenceEquals(last.Patches, patches) ? last : null;

    /// <summary>
    /// The land under <paramref name="patches"/> (biome patches) of the files the game reads, or null with none in force or files that do not fit
    /// (<see cref="BiomeFiles.Fit"/>). Derived once per set of patches for every reader, from the last derivation's cells where their patches stayed
    /// the same. Can read the files and derive cells: call it off the tick and render threads.
    /// </summary>
    public static BiomeLand? Of(GameInstall install, GameDatabase db, MapPatches patches) => Of(install, ColoursOf(db), patches);

    /// <summary>
    /// <see cref="Of(GameInstall, GameDatabase, MapPatches)"/> with the BIOMES <c>index</c> colours by record id <paramref name="colours"/>
    /// (<see cref="ColoursOf"/>'s).
    /// </summary>
    public static BiomeLand? Of(GameInstall install, IReadOnlyDictionary<string, uint> colours, MapPatches patches)
    {
        if (patches.IsEmpty)
        {
            if (s_last is not null) s_last = null;
            return null;
        }
        if (BiomeFiles.Of(install) is not { } files) return null;

        lock (Gate)
        {
            if (s_last is { } last && ReferenceEquals(last.Patches, patches) && ReferenceEquals(last.Files, files)) return last;

            var land = Derive(files, colours, patches, s_last is { } previous && ReferenceEquals(previous.Files, files) ? previous : null);
            s_last = land;
            return land;
        }
    }

    /// <summary>
    /// The land of <paramref name="files"/> under <paramref name="patches"/>, each patch's biome looked up in <paramref name="colours"/> (BIOMES id
    /// to <c>index</c> colour), keeping <paramref name="previous"/>'s cells whose patches are the same: the cells a patch covers are painted, then
    /// they and their neighbours get their slot masks again (a leaf reads its 3 × 3 pixels across cell borders).
    /// </summary>
    public static BiomeLand Derive(BiomeFiles files, IReadOnlyDictionary<string, uint> colours, MapPatches patches, BiomeLand? previous)
    {
        var painted = new List<(MapPatch, uint)>();
        var unknown = new List<string>();
        foreach (var patch in patches.All)
        {
            if (colours.TryGetValue(patch.Biome!, out uint colour)) painted.Add((patch, colour));
            else if (!unknown.Contains(patch.Biome!)) unknown.Add(patch.Biome!);
        }

        var paintings = Paintings(files, patches, painted, previous, out var paintStamps);
        var cells = new Dictionary<int, BiomeCell>();
        var stamps = new Dictionary<int, ulong>();
        int count = files.Info.Cells;
        for (int key = 0; key < count * count; key++)
        {
            ulong stamp = BlockStamp(files, patches, key % count, key / count);
            if (stamp == 0) continue;

            stamps[key] = stamp;
            cells[key] = previous is not null && previous._stamps.GetValueOrDefault(key) == stamp && previous._cells.TryGetValue(key, out var kept)
                ? kept
                : Masked(files, paintings, key % count, key / count);
        }

        return new BiomeLand(files, patches, cells, stamps, paintStamps, unknown);
    }

    /// <summary>
    /// The cells <paramref name="patches"/> cover, painted by <paramref name="painted"/> (or <paramref name="previous"/>'s painting where the
    /// patches over the cell are the same), with each one's stamp.
    /// </summary>
    static Dictionary<int, BiomeCell.Painting> Paintings(BiomeFiles files, MapPatches patches, List<(MapPatch, uint)> painted, BiomeLand? previous,
        out Dictionary<int, ulong> stamps)
    {
        var paintings = new Dictionary<int, BiomeCell.Painting>();
        stamps = [];
        int count = files.Info.Cells, side = files.PixelsPerCell;
        for (int cz = 0; cz < count; cz++)
        {
            for (int cx = 0; cx < count; cx++)
            {
                ulong stamp = patches.Stamp(cx * side, cz * side, (cx + 1) * side, (cz + 1) * side);
                if (stamp == 0) continue;

                int key = cz * count + cx;
                stamps[key] = stamp;
                bool same = previous is not null && previous._paintStamps.GetValueOrDefault(key) == stamp;
                paintings[key] = same && previous!._cells.TryGetValue(key, out var kept)
                    ? kept.Painted
                    : BiomeCell.Paint(files, cx, cz, Over(painted, cx * side, cz * side, side));
            }
        }

        return paintings;
    }

    /// <summary>
    /// The stamp of the patches over cell (<paramref name="cx"/>, <paramref name="cz"/>) and its eight neighbours: what its slot masks depend on.
    /// </summary>
    static ulong BlockStamp(BiomeFiles files, MapPatches patches, int cx, int cz)
    {
        int side = files.PixelsPerCell, grid = BiomeFiles.Grid;
        int column0 = Math.Max(0, (cx - 1) * side), row0 = Math.Max(0, (cz - 1) * side);
        return patches.Stamp(column0, row0, Math.Min(grid, (cx + 2) * side), Math.Min(grid, (cz + 2) * side));
    }

    /// <summary>
    /// The patches of <paramref name="painted"/> over the <paramref name="side"/>² pixels from (<paramref name="column0"/>, <paramref name="row0"/>).
    /// </summary>
    static List<(MapPatch Patch, uint Colour)> Over(List<(MapPatch Patch, uint Colour)> painted, int column0, int row0, int side) =>
        painted.Where(p => p.Patch.Column0 < column0 + side && p.Patch.Column0 + p.Patch.Columns > column0
            && p.Patch.Row0 < row0 + side && p.Patch.Row0 + p.Patch.Rows > row0).ToList();

    /// <summary>
    /// <paramref name="db"/>'s BIOMES <c>index</c> colours by record id (made once per database).
    /// </summary>
    public static IReadOnlyDictionary<string, uint> ColoursOf(GameDatabase db) =>
        Colours.GetValue(db, d => d.OfType(FcsRecordType.Biomes).ToDictionary(r => r.StringId, r => (uint)r.GetInt("index") & 0xFFFFFF,
            StringComparer.Ordinal));

    #endregion

    #region Slot masks

    /// <summary>
    /// Cell (<paramref name="cx"/>, <paramref name="cz"/>) as <paramref name="paintings"/> paint it (the file's where none does), with its slot masks
    /// by the files' rule (docs/formats/terrain.md, every leaf of the base game's file): a leaf holds the cell's slots whose colour has weight at
    /// any of the 3 × 3 pixels round it, across cell borders and clamped at the map's edge; a parent the OR of its children; a cell of one slot
    /// stores its root alone.
    /// </summary>
    static BiomeCell Masked(BiomeFiles files, Dictionary<int, BiomeCell.Painting> paintings, int cx, int cz)
    {
        int count = files.Info.Cells, side = files.PixelsPerCell, leaves = side * side;
        var painting = paintings.GetValueOrDefault(cz * count + cx) ?? BiomeCell.FromFile(files, cx, cz);
        var nodes = new byte[2 * leaves];
        for (int j = 0; j < side; j++)
        {
            for (int i = 0; i < side; i++)
                nodes[leaves | BlendInfoFile.Morton(i, j)] = Leaf(files, paintings, painting.Slots, cx * side + i, cz * side + j);
        }

        return new BiomeCell(painting, Tree(nodes, leaves));
    }

    /// <summary>
    /// The leaf mask of pixel (<paramref name="column"/>, <paramref name="row"/>) over its cell's <paramref name="slots"/> (<see cref="Masked"/>).
    /// </summary>
    static byte Leaf(BiomeFiles files, Dictionary<int, BiomeCell.Painting> paintings, uint[] slots, int column, int row)
    {
        Span<uint> found = stackalloc uint[BlendInfoFile.SlotsPerCell];
        int mask = 0, last = BiomeFiles.Grid - 1;
        for (int dj = -1; dj <= 1; dj++)
        {
            for (int di = -1; di <= 1; di++)
            {
                int n = ColoursAt(files, paintings, Math.Clamp(column + di, 0, last), Math.Clamp(row + dj, 0, last), found);
                for (int c = 0; c < n; c++) mask |= SlotBits(slots, found[c]);
            }
        }

        return (byte)mask;
    }

    /// <summary>
    /// The colours with weight at pixel (<paramref name="column"/>, <paramref name="row"/>) as <paramref name="paintings"/> paint it (the file's where
    /// none does) into <paramref name="into"/>; their count.
    /// </summary>
    static int ColoursAt(BiomeFiles files, Dictionary<int, BiomeCell.Painting> paintings, int column, int row, Span<uint> into)
    {
        int side = files.PixelsPerCell, cx = column / side, cz = row / side;
        if (paintings.TryGetValue(cz * files.Info.Cells + cx, out var painting))
            return painting.ColoursAt((row % side) * side + column % side, into);

        Span<uint> slots = stackalloc uint[BlendInfoFile.SlotsPerCell];
        for (int k = 0; k < slots.Length; k++) slots[k] = files.Info.Slot(cx, cz, k);
        return BiomeCell.ColoursAt(slots, files.Blend.AsSpan((row * BiomeFiles.Grid + column) * 4, 4), into);
    }

    /// <summary>
    /// The bits of the slots of <paramref name="slots"/> holding <paramref name="colour"/>.
    /// </summary>
    static int SlotBits(uint[] slots, uint colour)
    {
        int bits = 0;
        for (int k = 0; k < slots.Length; k++)
        {
            if (slots[k] == colour) bits |= 1 << k;
        }

        return bits;
    }

    /// <summary>
    /// The quadtree over leaf masks <paramref name="nodes"/> (leaves from <paramref name="leaves"/>): parents the OR of their children, each node with
    /// its count in the top three bits, byte 0 the root again; the root alone when it has one slot.
    /// </summary>
    static byte[] Tree(byte[] nodes, int leaves)
    {
        for (int n = leaves / 2 - 1; n >= 1; n--) nodes[n] = (byte)(nodes[4 * n] | nodes[4 * n + 1] | nodes[4 * n + 2] | nodes[4 * n + 3]);
        for (int n = 1; n < nodes.Length; n++) nodes[n] = (byte)(nodes[n] | System.Numerics.BitOperations.PopCount(nodes[n]) << 5);
        nodes[0] = nodes[1];
        return BlendInfoFile.MaskCount(nodes[1]) == 1 ? [nodes[1]] : nodes;
    }

    #endregion

    #region Reading

    /// <summary>
    /// The derived cell (<paramref name="cx"/>, <paramref name="cz"/>), or null where the files' stands.
    /// </summary>
    public BiomeCell? CellAt(int cx, int cz) => _cells.GetValueOrDefault(cz * Files.Info.Cells + cx);

    /// <summary>
    /// Slot <paramref name="k"/>'s biome colour of cell (<paramref name="cx"/>, <paramref name="cz"/>) (0 unused).
    /// </summary>
    public uint Slot(int cx, int cz, int k) => CellAt(cx, cz) is { } cell ? cell.Slot(k) : Files.Info.Slot(cx, cz, k);

    /// <summary>
    /// <see cref="BlendInfoFile.SlotMask"/> over the painted cells.
    /// </summary>
    public byte SlotMask(int cx, int cz, double u0, double v0, double u1, double v1)
    {
        if (CellAt(cx, cz) is not { } cell) return Files.Info.SlotMask(cx, cz, u0, v0, u1, v1);

        var nodes = cell.Nodes;
        if (nodes.Length == 1) return nodes[0];

        int resolution = Files.Info.Resolution;
        int Leaf(double f) => Math.Clamp((int)Math.Floor(f * resolution), 0, resolution - 1);
        int a = resolution * resolution | BlendInfoFile.Morton(Leaf(u0), Leaf(v0));
        int b = resolution * resolution | BlendInfoFile.Morton(Leaf(u1), Leaf(v1));
        while (a != b)
        {
            a >>= 2;
            b >>= 2;
        }

        return nodes[a];
    }

    /// <summary>
    /// The biome colour (0xRRGGBB) at pixel (<paramref name="column"/>, <paramref name="row"/>).
    /// </summary>
    public uint BiomePixel(int column, int row)
    {
        int side = Files.PixelsPerCell;
        return CellAt(column / side, row / side) is { } cell
            ? cell.BiomeAt(column % side, row % side, side)
            : Files.BiomePixel(column, row);
    }

    /// <summary>
    /// The biome colour (0xRRGGBB) at world (<paramref name="x"/>, <paramref name="z"/>), clamped to the map (<see cref="FoliageBiomeMap.At"/>'s rule).
    /// </summary>
    public uint BiomeAt(float x, float z)
    {
        var (column, row) = MapPatch.ToSample(MapKind.Biome, x, z);
        return BiomePixel(column, row);
    }

    /// <summary>
    /// The blend pixels of cell (<paramref name="cx"/>, <paramref name="cz"/>), RGBA rows from −Z, into <paramref name="rgba"/>.
    /// </summary>
    public void CellBlend(int cx, int cz, Span<byte> rgba)
    {
        if (CellAt(cx, cz) is { } cell) cell.Blend.CopyTo(rgba);
        else Files.CellBlend(cx, cz, rgba);
    }

    /// <summary>
    /// The slot colours of cell (<paramref name="cx"/>, <paramref name="cz"/>) into <paramref name="slots"/>.
    /// </summary>
    public void CellSlots(int cx, int cz, Span<uint> slots)
    {
        if (CellAt(cx, cz) is not { } cell)
        {
            Files.CellSlots(cx, cz, slots);
            return;
        }

        for (int k = 0; k < BlendInfoFile.SlotsPerCell; k++) slots[k] = cell.Slot(k);
    }

    /// <summary>
    /// The cells (x, z) that read differently in <paramref name="now"/> from <paramref name="before"/> (null: the files' land, unpainted).
    /// </summary>
    public static List<(int X, int Z)> Changed(BiomeLand? now, BiomeLand? before)
    {
        var changed = new List<(int, int)>();
        if (now is null && before is null) return changed;

        int count = (now ?? before)!.Files.Info.Cells;
        var nowCells = now?._cells ?? [];
        var beforeCells = before?._cells ?? [];
        foreach (int key in nowCells.Keys.Union(beforeCells.Keys).Order())
        {
            if (!ReferenceEquals(nowCells.GetValueOrDefault(key), beforeCells.GetValueOrDefault(key))) changed.Add((key % count, key / count));
        }

        return changed;
    }

    #endregion
}
