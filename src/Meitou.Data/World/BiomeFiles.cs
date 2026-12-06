using Meitou.Content;
using Meitou.Data.Textures;

namespace Meitou.Data.World;

/// <summary>
/// The three biome maps as the files have them (the install's, or an enabled mod's): <c>blendinfo.dat</c>, <c>blendMap.png</c> and
/// <c>biomemap.png</c>, which a biome patch paints over together (<see cref="BiomeLand"/>, docs/game/map-patches.md). Read once a biome patch is in
/// force and kept for the same files; immutable.
/// </summary>
public sealed class BiomeFiles
{
    /// <summary>
    /// The pixels a side of the blend and biome maps a biome patch's grid matches (<see cref="MapPatch.GridSize"/>).
    /// </summary>
    public const int Grid = 1024;

    /// <summary>
    /// Guards <see cref="s_last"/>.
    /// </summary>
    static readonly Lock Gate = new();

    /// <summary>
    /// The files last read, by their three paths.
    /// </summary>
    static (string Key, BiomeFiles? Files)? s_last;

    /// <summary>
    /// Files of the blend information <paramref name="info"/>, blend map <paramref name="blend"/> and biome map <paramref name="biome"/> (each
    /// <see cref="Grid"/>² RGBA, row = +Z).
    /// </summary>
    BiomeFiles(BlendInfoFile info, byte[] blend, byte[] biome) => (Info, Blend, Biome) = (info, blend, biome);

    /// <summary>
    /// The blend information: each cell's slots and slot masks.
    /// </summary>
    public BlendInfoFile Info { get; }

    /// <summary>
    /// The blend map, <see cref="Grid"/>² RGBA rows from −Z: the weights of each pixel's cell's slots 0..3 (slot 4 takes the remainder).
    /// </summary>
    public byte[] Blend { get; }

    /// <summary>
    /// The biome map, <see cref="Grid"/>² RGBA rows from −Z: the BIOMES <c>index</c> colour of each pixel.
    /// </summary>
    public byte[] Biome { get; }

    /// <summary>
    /// Blend and biome pixels a cell of <see cref="Info"/> spans on a side.
    /// </summary>
    public int PixelsPerCell => Grid / Info.Cells;

    /// <summary>
    /// The files from their parts, or null when they do not fit a biome patch's grid: both maps <see cref="Grid"/>² and the blend information
    /// matching the base game's 32 × 32 cells of 32² pixels (the cell size <see cref="FoliageMapReach"/> widens to).
    /// </summary>
    public static BiomeFiles? Fit(BlendInfoFile info, RgbaImage blend, RgbaImage biome)
    {
        const int expectedCells = 32, expectedResolution = Grid / expectedCells;
        bool maps = blend.Width == Grid && blend.Height == Grid && biome.Width == Grid && biome.Height == Grid;
        if (!maps || info.Cells != expectedCells || info.Resolution != expectedResolution) return null;

        return new BiomeFiles(info, blend.Pixels, biome.Pixels);
    }

    /// <summary>
    /// The files the game reads (the install's, or an enabled mod's), kept while their paths stay the same; null when they do not fit
    /// (<see cref="Fit"/>). Reads from disk the first time: call it off the tick and render threads.
    /// </summary>
    public static BiomeFiles? Of(GameInstall install)
    {
        string infoPath = BlendInfoFile.PathOf(install), blendPath = TerrainMaps.BlendMapPath(install), biomePath = TerrainMaps.BiomeMapPath(install);
        string key = string.Join('\n', infoPath, blendPath, biomePath);
        lock (Gate)
        {
            if (s_last is { } last && last.Key == key) return last.Files;

            var info = BlendInfoFile.Read(File.ReadAllBytes(infoPath));
            var blend = TextureLoader.LoadImage(File.ReadAllBytes(blendPath));
            var biome = TextureLoader.LoadImage(File.ReadAllBytes(biomePath));
            var files = Fit(info, blend, biome);
            s_last = (key, files);
            return files;
        }
    }

    /// <summary>
    /// The file's blend pixels of cell (<paramref name="cx"/>, <paramref name="cz"/>), RGBA rows from −Z, into <paramref name="rgba"/>.
    /// </summary>
    public void CellBlend(int cx, int cz, Span<byte> rgba)
    {
        int side = PixelsPerCell;
        for (int j = 0; j < side; j++) Blend.AsSpan(((cz * side + j) * Grid + cx * side) * 4, side * 4).CopyTo(rgba[(j * side * 4)..]);
    }

    /// <summary>
    /// The file's slot colours of cell (<paramref name="cx"/>, <paramref name="cz"/>) into <paramref name="slots"/>.
    /// </summary>
    public void CellSlots(int cx, int cz, Span<uint> slots)
    {
        for (int k = 0; k < BlendInfoFile.SlotsPerCell; k++) slots[k] = Info.Slot(cx, cz, k);
    }

    /// <summary>
    /// The file's biome colour (0xRRGGBB) at pixel (<paramref name="column"/>, <paramref name="row"/>).
    /// </summary>
    public uint BiomePixel(int column, int row)
    {
        int o = (row * Grid + column) * 4;
        return (uint)(Biome[o] << 16 | Biome[o + 1] << 8 | Biome[o + 2]);
    }
}
