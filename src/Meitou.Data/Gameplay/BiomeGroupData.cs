using Meitou.Data.Fcs;
using Meitou.Data.World;

namespace Meitou.Data.Gameplay;

/// <summary>
/// The population half of a BIOME_GROUP record (docs/game/factions-squads-towns.md 6.2, 6.3; the weather half is <see cref="RegionDef"/>): how many
/// nests the group's area holds and which, and the homeless (roaming) squads of its area sectors. Weights are v0 (fcs.def says v1; the data and the
/// code use v0, <b>Verified</b>, "Data corrections").
/// </summary>
public sealed record BiomeGroupData
{
    /// <summary>
    /// The BIOME_GROUP's string id.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>
    /// The BIOME_GROUP's name in the active language.
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// <c>index</c>: the colour (0xRRGGBB) that paints the group's cells in <c>areasmap.tga</c>.
    /// </summary>
    public int Colour { get; init; }

    /// <summary>
    /// <c>num nests</c>: the nests the group's area keeps (before the new game's <i>Number of nests multiplier</i>).
    /// </summary>
    public int NumNests { get; init; }

    /// <summary>
    /// <c>nests at fixed markers only</c>: the nests stand on the placed NEST_MARKER towns (TownType 8) of the area.
    /// </summary>
    public bool NestsAtFixedMarkersOnly { get; init; }

    /// <summary>
    /// <c>homeless spawn amount</c>: the target number of homeless squads per loaded sector (times the population multiplier).
    /// </summary>
    public float HomelessSpawnAmount { get; init; }

    /// <summary>
    /// <c>homeless spawns</c>: squad templates, v0 = the target share.
    /// </summary>
    public IReadOnlyList<RecordLink> HomelessSpawns { get; init; } = [];

    /// <summary>
    /// <c>nests</c>: TOWN records of type NEST, v0 = the weight (0 counts as 100).
    /// </summary>
    public IReadOnlyList<RecordLink> Nests { get; init; } = [];

    /// <summary>
    /// Reads the population fields of a BIOME_GROUP record.
    /// </summary>
    public static BiomeGroupData From(GameRecord r)
    {
        IReadOnlyList<RecordLink> Links(string list) => [.. r.GetReferences(list).Select(RecordLink.From)];

        return new BiomeGroupData
        {
            Id = r.StringId,
            Name = r.Name,
            Colour = r.GetInt("index"),
            NumNests = r.GetInt("num nests"),
            NestsAtFixedMarkersOnly = r.GetBool("nests at fixed markers only"),
            HomelessSpawnAmount = r.GetFloat("homeless spawn amount"),
            HomelessSpawns = Links("homeless spawns"),
            Nests = Links("nests"),
        };
    }

    /// <summary>
    /// Every BIOME_GROUP record, in the database's order.
    /// </summary>
    public static List<BiomeGroupData> LoadAll(GameDatabase db) => [.. db.OfType(FcsRecordType.BiomeGroup).Select(From)];
}

/// <summary>
/// The area sectors of the world (6.2): the 64 × 64 zone cells, each with the BIOME_GROUP whose colour paints it in <c>areasmap.tga</c>; a colour
/// without a group, and every cell when the map is missing, belongs to the group <c>NONE</c> (<see cref="WeatherData.NoneRegionId"/>). When two
/// groups share a colour the later record wins (as <see cref="WeatherData"/> does). The game computes the cell as <c>trunc((coordinate + 147465) /
/// 4608)</c>, 9 units off the zone grid; the engine uses the zone grid (<see cref="WeatherAreas.CellOf"/>), an engine choice.
/// </summary>
public sealed class BiomeMap
{
    /// <summary>
    /// The cells and areas map from the file, without area patches.
    /// </summary>
    readonly Painting _file;

    /// <summary>
    /// The cells and areas map in force: <see cref="_file"/>, or it with the area patches of the last <see cref="Use"/>. Swapped whole, so a reader
    /// on another thread sees one or the other.
    /// </summary>
    volatile Painting _now;

    /// <summary>
    /// A map of <paramref name="groups"/> with each of the 64 x 64 cells' group index (row by row); another cell count throws.
    /// <paramref name="areas"/>: the areas map <see cref="IsPainted"/> reads.
    /// </summary>
    public BiomeMap(IReadOnlyList<BiomeGroupData> groups, int[] cellGroups, WeatherAreas? areas = null)
    {
        if (cellGroups.Length != WeatherAreas.Cells * WeatherAreas.Cells)
            throw new ArgumentException("Expected 64 x 64 cells.", nameof(cellGroups));

        Groups = groups;
        _file = _now = new Painting(cellGroups, areas);
    }

    /// <summary>
    /// The groups the cells index.
    /// </summary>
    public IReadOnlyList<BiomeGroupData> Groups { get; }

    /// <summary>
    /// The group of a cell, a position in <see cref="Groups"/>; -1 outside the map or when no group applies.
    /// </summary>
    public int GroupOf(int cx, int cz) => WeatherAreas.InMap(cx, cz) ? _now.Cells[cz * WeatherAreas.Cells + cx] : -1;

    /// <summary>
    /// Whether the areas map is not black at a world point (<see cref="WeatherAreas.IsPainted"/>); true without a map.
    /// </summary>
    public bool IsPainted(float x, float z) => _now.Areas?.IsPainted(x, z) ?? true;

    /// <summary>
    /// Paints the cells from the areas map's colours (null: every cell is NONE).
    /// </summary>
    public static BiomeMap Create(IReadOnlyList<BiomeGroupData> groups, WeatherAreas? areas) => new(groups, CellGroups(groups, areas), areas);

    /// <summary>
    /// Each cell's group from the areas map's colours (null: every cell is NONE).
    /// </summary>
    static int[] CellGroups(IReadOnlyList<BiomeGroupData> groups, WeatherAreas? areas)
    {
        var byColour = new Dictionary<int, int>();
        int none = -1;
        for (int i = 0; i < groups.Count; i++)
        {
            byColour[groups[i].Colour] = i;
            if (groups[i].Id == WeatherData.NoneRegionId) none = i;
        }

        var cells = new int[WeatherAreas.Cells * WeatherAreas.Cells];
        for (int z = 0; z < WeatherAreas.Cells; z++)
            for (int x = 0; x < WeatherAreas.Cells; x++)
            {
                int colour = areas?.ColourOf(x, z) ?? 0;
                cells[z * WeatherAreas.Cells + x] = areas is not null && byColour.TryGetValue(colour, out int g) ? g : none;
            }

        return cells;
    }

    #region Area patches

    /// <summary>
    /// The cells' groups and the areas map they were painted from.
    /// </summary>
    sealed record Painting(int[] Cells, WeatherAreas? Areas);

    /// <summary>
    /// The area patches in force (docs/game/map-patches.md).
    /// </summary>
    public MapPatches Patches => _now.Areas?.Patches ?? MapPatches.Empty(MapKind.Area);

    /// <summary>
    /// Puts <paramref name="areas"/> in force over the file's map: the cells an area patch owns take the group of its colour, and their spawn spots
    /// are painted where that colour is not 0 (a blank map under the patches when the file is missing). Every holder of this map reads the change.
    /// The simulation's map takes the world in play's patches (as <see cref="TerrainEditLayer.Shared"/> holds its terrain): its <c>WorldMaps</c>
    /// puts them in force in the serial step at the start of each tick, so a world that ticks after another has its own. One reference check while
    /// they stay the same.
    /// </summary>
    public void Use(MapPatches areas)
    {
        if (ReferenceEquals(areas, Patches) || areas.IsEmpty && Patches.IsEmpty) return;
        if (areas.IsEmpty)
        {
            _now = _file;
            return;
        }

        var patched = (_file.Areas ?? new WeatherAreas(new int[WeatherAreas.Cells * WeatherAreas.Cells])).With(areas);
        _now = new Painting(CellGroups(Groups, patched), patched);
    }

    /// <summary>
    /// <see cref="GroupOf"/> in the file's map, without area patches.
    /// </summary>
    public int FileGroupOf(int cx, int cz) => WeatherAreas.InMap(cx, cz) ? _file.Cells[cz * WeatherAreas.Cells + cx] : -1;

    /// <summary>
    /// <see cref="IsPainted"/> in the file's map, without area patches.
    /// </summary>
    public bool FileIsPainted(float x, float z) => _file.Areas?.IsPainted(x, z) ?? true;

    #endregion

    /// <summary>
    /// Paints the cells of every BIOME_GROUP of <paramref name="db"/> from the areas map's colours.
    /// </summary>
    public static BiomeMap Create(GameDatabase db, WeatherAreas? areas) => Create(BiomeGroupData.LoadAll(db), areas);
}
