namespace Meitou.Data.World;

/// <summary>
/// The world maps a <see cref="MapPatch"/> paints over (docs/game/map-patches.md; Meitou's). Each is a square grid over the whole world, column 0 at
/// world X −147456 and row 0 at world Z −147456, as the heightmap's.
/// </summary>
public enum MapKind
{
    /// <summary>
    /// The ground paint of the <c>new_overlay.X.Y.png</c> tiles: 8192 pixels a side (36 units each), a sample the pixel's bytes R, G, B, A
    /// little-endian in a <c>uint</c> (R the low byte): R and G grass, B dirt, A road.
    /// </summary>
    Paint,

    /// <summary>
    /// The biomes of <c>biomemap.png</c>, <c>blendMap.png</c> and <c>blendinfo.dat</c>: 1024 pixels a side (288 units each), a sample the strength
    /// (0..255) the patch's <see cref="MapPatch.Biome"/> is painted with over what lies under it.
    /// </summary>
    Biome,

    /// <summary>
    /// The areas (BIOME_GROUP records) of <c>areasmap.tga</c>: one cell per zone, 64 a side (4608 units each), a sample the area's colour
    /// <c>0xRRGGBB</c> (0 the unpainted area, where nothing spawns).
    /// </summary>
    Area,

    /// <summary>
    /// Boot-time static content suppression per zone (64 a side, 4608 units each): bitwise-OR flags across mods
    /// (<see cref="MapPatch.ClearFeatures"/>, <see cref="MapPatch.ClearBuildings"/>, <see cref="MapPatch.ClearAll"/>).
    /// </summary>
    Clear,
}

/// <summary>
/// Raw samples that stand in for a world map's over a rectangle of its grid (docs/game/map-patches.md; Meitou's): a code mod paints a road or a
/// grass patch, a swamp into a desert, a zone into another area. Only the samples it owns apply; the others show what lies under it. Immutable: its
/// arrays are copied in.
/// </summary>
public sealed class MapPatch : GridPatch
{
    /// <summary>
    /// The most bytes a biome patch's BIOMES record id may take as UTF-8 (matched by <see cref="Save.SaveMapPatches"/>).
    /// </summary>
    public const int MaxBiomeBytes = 1024;

    /// <summary>
    /// <see cref="MapKind.Clear"/> flags: nothing cleared.
    /// </summary>
    public const uint ClearNone = 0;

    /// <summary>
    /// <see cref="MapKind.Clear"/> flag: suppress <c>features.dat</c> map features (visuals, floors, navmesh geometry) in the zone.
    /// </summary>
    public const uint ClearFeatures = 1;

    /// <summary>
    /// <see cref="MapKind.Clear"/> flag: suppress boot-time <c>leveldata</c> buildings, distant towns, town residents and unloaded saved platoons.
    /// </summary>
    public const uint ClearBuildings = 2;

    /// <summary>
    /// <see cref="MapKind.Clear"/> flags: suppress both map features and boot-time buildings/towns.
    /// </summary>
    public const uint ClearAll = ClearFeatures | ClearBuildings;

    /// <summary>
    /// The samples, row-major.
    /// </summary>
    readonly uint[] _samples;

    /// <summary>
    /// A patch <paramref name="id"/> of <paramref name="kind"/>'s map of <paramref name="columns"/> × <paramref name="rows"/>
    /// <paramref name="samples"/> from grid point (<paramref name="column0"/>, <paramref name="row0"/>), of which the samples <paramref name="owned"/>
    /// marks apply (all when empty); a <see cref="MapKind.Biome"/> patch names the BIOMES record it paints (<paramref name="biome"/>), the others none.
    /// </summary>
    public MapPatch(MapKind kind, string id, int column0, int row0, int columns, int rows, ReadOnlySpan<uint> samples,
        ReadOnlySpan<bool> owned = default, string? biome = null)
        : base(id, column0, row0, columns, rows, samples.Length, owned, GridSize(kind), MaxSide(kind))
    {
        CheckBiome(kind, biome);
        CheckSamples(kind, samples);
        (Kind, Biome) = (kind, biome);
        _samples = samples.ToArray();
    }

    /// <summary>
    /// The map the patch paints.
    /// </summary>
    public MapKind Kind { get; }

    /// <summary>
    /// The string id of the BIOMES record a <see cref="MapKind.Biome"/> patch paints; null for the other kinds.
    /// </summary>
    public string? Biome { get; }

    /// <summary>
    /// The samples, row-major.
    /// </summary>
    public ReadOnlySpan<uint> Samples => _samples;

    #region Grids

    /// <summary>
    /// The points a side of <paramref name="kind"/>'s grid.
    /// </summary>
    public static int GridSize(MapKind kind) => kind switch
    {
        MapKind.Paint => 8192,
        MapKind.Biome => 1024,
        MapKind.Area => 64,
        MapKind.Clear => 64,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>
    /// The most samples a patch of <paramref name="kind"/> spans on a side.
    /// </summary>
    public static int MaxSide(MapKind kind) => kind == MapKind.Paint ? 2048 : GridSize(kind);

    /// <summary>
    /// World units a side of one of <paramref name="kind"/>'s samples.
    /// </summary>
    public static float SampleSize(MapKind kind) => (float)WorldLayout.WorldSize / GridSize(kind);

    /// <summary>
    /// The grid point of <paramref name="kind"/>'s map under world (<paramref name="x"/>, <paramref name="z"/>), clamped to the grid.
    /// </summary>
    public static (int Column, int Row) ToSample(MapKind kind, float x, float z)
    {
        int size = GridSize(kind);
        float cell = SampleSize(kind);
        int column = Math.Clamp((int)MathF.Floor((x + WorldLayout.HalfWorldSize) / cell), 0, size - 1);
        int row = Math.Clamp((int)MathF.Floor((z + WorldLayout.HalfWorldSize) / cell), 0, size - 1);
        return (column, row);
    }

    #endregion

    #region Reading

    /// <summary>
    /// The patch's sample at grid point (<paramref name="column"/>, <paramref name="row"/>), when the patch covers and owns it.
    /// </summary>
    public bool TryGet(int column, int row, out uint value)
    {
        value = 0;
        int i = column - Column0, j = row - Row0;
        if ((uint)i >= (uint)Columns || (uint)j >= (uint)Rows || !Owns(i, j)) return false;

        value = _samples[j * Columns + i];
        return true;
    }

    /// <summary>
    /// Writes the owned samples of grid row <paramref name="row"/> into <paramref name="samples"/> (the whole row, column 0 first).
    /// </summary>
    public void ApplyRow(int row, Span<uint> samples) => GridRows.Apply(this, _samples, row, samples);

    /// <summary>
    /// The same patch under <paramref name="id"/>.
    /// </summary>
    public MapPatch WithId(string id) => new(Kind, id, Column0, Row0, Columns, Rows, _samples, OwnedMarks, Biome);

    #endregion

    #region Checks and hash

    /// <summary>
    /// Refuses a biome where the kind takes none, or none (or one too long) where it takes one.
    /// </summary>
    static void CheckBiome(MapKind kind, string? biome)
    {
        if (kind != MapKind.Biome)
        {
            if (biome is not null) throw new ArgumentException($"A {kind} patch names no biome.", nameof(biome));
            return;
        }

        ArgumentException.ThrowIfNullOrEmpty(biome);
        if (System.Text.Encoding.UTF8.GetByteCount(biome) > MaxBiomeBytes)
            throw new ArgumentException($"Biome id exceeds {MaxBiomeBytes} UTF-8 bytes.", nameof(biome));
    }

    /// <summary>
    /// Refuses samples out of the kind's range: a biome strength past 255, an area colour past 0xFFFFFF.
    /// </summary>
    static void CheckSamples(MapKind kind, ReadOnlySpan<uint> samples)
    {
        uint max = kind switch
        {
            MapKind.Biome => 0xFF,
            MapKind.Area => 0xFFFFFF,
            MapKind.Clear => ClearAll,
            _ => uint.MaxValue,
        };
        if (max == uint.MaxValue) return;

        foreach (uint sample in samples)
        {
            if (sample > max) throw new ArgumentOutOfRangeException(nameof(samples), $"A {kind} sample of 0x{sample:X} is past 0x{max:X}.");
        }
    }

    /// <summary>
    /// Mixes the kind, the biome and the samples into <paramref name="hash"/>.
    /// </summary>
    private protected override ulong MixSamples(ulong hash)
    {
        hash = Mix(hash, (ulong)Kind + 1);
        foreach (char c in Biome ?? "") hash = Mix(hash, c);
        foreach (uint sample in _samples) hash = Mix(hash, sample);
        return hash;
    }

    #endregion
}

/// <summary>
/// The patches in force over one world map (docs/game/map-patches.md), in the order they were set: where two cover a sample of the paint or area
/// map, the later one's applies; biome patches paint over each other in that order. Immutable, so a reader on any thread keeps one set for a whole
/// read; a change makes a new set.
/// </summary>
public sealed class MapPatches
{
    /// <summary>
    /// No paint patches.
    /// </summary>
    static readonly MapPatches NoPaint = new(MapKind.Paint, GridPatchList<MapPatch>.Empty);

    /// <summary>
    /// No biome patches.
    /// </summary>
    static readonly MapPatches NoBiome = new(MapKind.Biome, GridPatchList<MapPatch>.Empty);

    /// <summary>
    /// No area patches.
    /// </summary>
    static readonly MapPatches NoArea = new(MapKind.Area, GridPatchList<MapPatch>.Empty);

    /// <summary>
    /// No static-content clear patches.
    /// </summary>
    static readonly MapPatches NoClear = new(MapKind.Clear, GridPatchList<MapPatch>.Empty);

    /// <summary>
    /// The patches, oldest first.
    /// </summary>
    readonly GridPatchList<MapPatch> _list;

    /// <summary>
    /// A set of <paramref name="kind"/>'s patches of <paramref name="list"/>.
    /// </summary>
    MapPatches(MapKind kind, GridPatchList<MapPatch> list) => (Kind, _list) = (kind, list);

    /// <summary>
    /// The set of no <paramref name="kind"/> patches.
    /// </summary>
    public static MapPatches Empty(MapKind kind) => kind switch
    {
        MapKind.Paint => NoPaint,
        MapKind.Biome => NoBiome,
        MapKind.Area => NoArea,
        MapKind.Clear => NoClear,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>
    /// The map the patches paint.
    /// </summary>
    public MapKind Kind { get; }

    /// <summary>
    /// The patches, oldest first.
    /// </summary>
    public IReadOnlyList<MapPatch> All => _list.Items;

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
    /// This set with <paramref name="patch"/> (of this set's kind): in place of the patch of its id, else after every other.
    /// </summary>
    public MapPatches With(MapPatch patch)
    {
        ArgumentNullException.ThrowIfNull(patch);
        if (patch.Kind != Kind) throw new ArgumentException($"A {patch.Kind} patch in a set of {Kind} patches.", nameof(patch));

        return new MapPatches(Kind, _list.With(patch));
    }

    /// <summary>
    /// This set without the patch <paramref name="id"/> (this set when it has none): what lies under it shows again.
    /// </summary>
    public MapPatches Without(string id)
    {
        var list = _list.Without(id);
        if (ReferenceEquals(list, _list)) return this;

        return list.Items.Length == 0 ? Empty(Kind) : new MapPatches(Kind, list);
    }

    /// <summary>
    /// The patch <paramref name="id"/>, or null.
    /// </summary>
    public MapPatch? Find(string id) => _list.Find(id);

    #endregion

    #region Reading

    /// <summary>
    /// The patched sample at grid point (<paramref name="column"/>, <paramref name="row"/>) of a paint or area map: the newest patch's that owns it;
    /// false where none does.
    /// </summary>
    public bool TryGet(int column, int row, out uint value)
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
    /// Writes the patched samples of grid row <paramref name="row"/> of a paint or area map into <paramref name="samples"/> (the whole row, column 0
    /// first), the newest patch's last.
    /// </summary>
    public void ApplyRow(int row, Span<uint> samples)
    {
        if (row < _list.Row0 || row >= _list.Row1) return;

        foreach (var patch in _list.Items) patch.ApplyRow(row, samples);
    }

    /// <summary>
    /// Whether any patch overlaps grid columns <paramref name="column0"/>..<paramref name="column1"/> and rows <paramref name="row0"/>..
    /// <paramref name="row1"/> (ends excluded).
    /// </summary>
    public bool Touches(int column0, int row0, int column1, int row1) => _list.Touches(column0, row0, column1, row1);

    #endregion

    #region Hashes and changes

    /// <summary>
    /// A hash of every patch in order (<see cref="GridPatch.Hash"/>), the same in every process; 0 for none.
    /// </summary>
    public ulong Hash => _list.Hash(MapPatch.GridSize(Kind));

    /// <summary>
    /// A hash of the patches that overlap grid columns <paramref name="column0"/>..<paramref name="column1"/> and rows <paramref name="row0"/>..
    /// <paramref name="row1"/> (ends excluded), in order, for a cache of that rectangle; 0 when none does.
    /// </summary>
    public ulong Stamp(int column0, int row0, int column1, int row1) => _list.Stamp(column0, row0, column1, row1);

    /// <summary>
    /// The grid rectangles (ends excluded) where this set may read differently from <paramref name="previous"/> (<see cref="TerrainPatches.ChangedSince"/>'s
    /// rule).
    /// </summary>
    public IReadOnlyList<(int Column0, int Row0, int Column1, int Row1)> ChangedSince(MapPatches previous)
    {
        ArgumentNullException.ThrowIfNull(previous);
        if (previous.Kind != Kind) throw new ArgumentException($"{previous.Kind} patches against {Kind} patches.", nameof(previous));

        return _list.ChangedSince(previous._list);
    }

    #endregion
}

/// <summary>
/// The map patches in force over every world map at one moment (docs/game/map-patches.md): what the world in play publishes to the layer the maps'
/// readers follow (<see cref="TerrainEditLayer.Maps"/>). Immutable.
/// </summary>
public sealed record GroundMaps(MapPatches Paint, MapPatches Biome, MapPatches Area)
{
    /// <summary>
    /// No map patches.
    /// </summary>
    public static readonly GroundMaps Empty =
        new(MapPatches.Empty(MapKind.Paint), MapPatches.Empty(MapKind.Biome), MapPatches.Empty(MapKind.Area));

    /// <summary>
    /// Per-zone static-content suppression patches (<see cref="MapKind.Clear"/>).
    /// </summary>
    public MapPatches Clear { get; init; } = MapPatches.Empty(MapKind.Clear);

    /// <summary>
    /// Virtual zone origin offset in whole zones along X (0 in normal play).
    /// </summary>
    public int OriginZoneX { get; init; }

    /// <summary>
    /// Virtual zone origin offset in whole zones along Z (0 in normal play).
    /// </summary>
    public int OriginZoneZ { get; init; }

    /// <summary>
    /// Whether a nonzero virtual zone origin offset is active.
    /// </summary>
    public bool HasOrigin => OriginZoneX != 0 || OriginZoneZ != 0;

    /// <summary>
    /// Virtual zone origin offset in world units.
    /// </summary>
    public (float X, float Z) OriginWorld => (OriginZoneX * WorldLayout.ZoneSize, OriginZoneZ * WorldLayout.ZoneSize);

    /// <summary>
    /// The patches of <paramref name="kind"/>'s map.
    /// </summary>
    public MapPatches this[MapKind kind] => kind switch
    {
        MapKind.Paint => Paint,
        MapKind.Biome => Biome,
        MapKind.Area => Area,
        MapKind.Clear => Clear,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>
    /// Whether no map has a patch and the virtual zone origin is (0, 0).
    /// </summary>
    public bool IsEmpty => Paint.IsEmpty && Biome.IsEmpty && Area.IsEmpty && Clear.IsEmpty && !HasOrigin;

    /// <summary>
    /// These maps with <paramref name="patches"/> in place of their kind's.
    /// </summary>
    public GroundMaps With(MapPatches patches) => patches.Kind switch
    {
        MapKind.Paint => this with { Paint = patches },
        MapKind.Biome => this with { Biome = patches },
        MapKind.Area => this with { Area = patches },
        _ => this with { Clear = patches },
    };

    /// <summary>
    /// These maps with virtual zone origin (<paramref name="zoneX"/>, <paramref name="zoneZ"/>).
    /// </summary>
    public GroundMaps WithOrigin(int zoneX, int zoneZ) =>
        OriginZoneX == zoneX && OriginZoneZ == zoneZ ? this : this with { OriginZoneX = zoneX, OriginZoneZ = zoneZ };

    /// <summary>
    /// Bitwise-OR of all active <see cref="MapKind.Clear"/> flags covering zone (<paramref name="column"/>, <paramref name="row"/>).
    /// </summary>
    public uint ClearAt(int column, int row)
    {
        if (Clear.IsEmpty || !Clear.Touches(column, row, column + 1, row + 1)) return MapPatch.ClearNone;

        uint flags = MapPatch.ClearNone;
        foreach (var patch in Clear.All)
        {
            if (patch.TryGet(column, row, out uint value)) flags |= value;
        }

        return flags;
    }

    /// <summary>
    /// Whether <paramref name="zone"/> has <see cref="MapPatch.ClearFeatures"/> set by any active patch.
    /// </summary>
    public bool ClearsFeatures(ZoneCoordinate zone) => (ClearAt(zone.X, zone.Y) & MapPatch.ClearFeatures) != 0;

    /// <summary>
    /// Whether <paramref name="zone"/> has <see cref="MapPatch.ClearBuildings"/> set by any active patch.
    /// </summary>
    public bool ClearsBuildings(ZoneCoordinate zone) => (ClearAt(zone.X, zone.Y) & MapPatch.ClearBuildings) != 0;
}
