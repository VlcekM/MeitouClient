using System.Numerics;
using Meitou.Content;

namespace Meitou.Data.World;

/// <summary>
/// Everything the foliage placer reads, opened once, so a zone's foliage is one <see cref="Zone"/> call
/// (docs/formats/foliage.md): the FOLIAGE catalog, the heightmap (its own handle), the blend file's per-zone biome list,
/// <c>biomemap.png</c>, the overlay tiles (cached) and the towns with their <c>no-foliage range</c>. The rules read the ground as the world was made;
/// under a terrain patch the placed foliage then follows the patched ground (<see cref="Terrain"/>, docs/game/terrain-patches.md).
/// Not thread-safe: use one instance per worker thread.
/// </summary>
public sealed class FoliageWorld : IDisposable
{
    /// <summary>
    /// The game install the maps are read from.
    /// </summary>
    readonly GameInstall _install;
    /// <summary>
    /// The merged game database (towns).
    /// </summary>
    readonly GameDatabase _db;
    /// <summary>
    /// The world's level data (towns).
    /// </summary>
    readonly WorldLevelData _world;

    /// <summary>
    /// Level building floors shared with the other foliage workers.
    /// </summary>
    FoliageFloors? _floors;

    /// <summary>
    /// The layout cache; null places every zone.
    /// </summary>
    readonly FoliageLayoutCache? _cache;
    /// <summary>
    /// The heightmap as the world was made, without terrain patches. It and the three below are opened on the first zone that is actually placed (or
    /// that a patch touches): a zone read from the layout cache needs none of them.
    /// </summary>
    TerrainHeightmap? _map;
    /// <summary>
    /// The heightmap under the patches of <see cref="_patchedLayer"/>, opened when a patch first touches a zone.
    /// </summary>
    TerrainHeightmap? _patched;
    /// <summary>
    /// The terrain patches of the zone being followed (<see cref="FollowGround(ZoneCoordinate)"/>): one snapshot of <see cref="Terrain"/> per zone.
    /// </summary>
    readonly TerrainEditLayer _patchedLayer = new();
    /// <summary>
    /// The blend info file (the zone's biome list).
    /// </summary>
    BlendInfoFile? _blend;
    /// <summary>
    /// The biome map.
    /// </summary>
    FoliageBiomeMap? _biomes;
    /// <summary>
    /// The towns that keep foliage away.
    /// </summary>
    List<FoliageTown>? _towns;
    /// <summary>
    /// The <see cref="PlayerTowns"/> snapshot <see cref="_towns"/> was read with: a load that changes the player's towns makes a pooled world read
    /// them again (it kept the first snapshot's for good, and placed a save's zones with the title's ownership).
    /// </summary>
    IReadOnlySet<(int X, int Z)>? _townsOwned;

    /// <summary>
    /// Largest level town range in the current snapshot, used to check placement cache eligibility.
    /// </summary>
    float _levelRange;

    /// <summary>
    /// The overlay tiles read, by tile (at most four kept) when no shared cache is given.
    /// </summary>
    readonly Dictionary<(int, int), byte[]> _tiles = [];
    /// <summary>
    /// The overlay tiles shared between workers, by tile; null keeps a cache of this instance's own.
    /// </summary>
    readonly System.Collections.Concurrent.ConcurrentDictionary<(int, int), Lazy<byte[]>>? _sharedTiles;
    /// <summary>
    /// Reusable overlay window buffer (<see cref="FoliageOverlay.Window"/>² × 4 bytes) kept on this worker so placement avoids per-zone LOH arrays.
    /// </summary>
    byte[]? _overlayScratch;
    /// <summary>
    /// Reusable height grid buffer (<see cref="FoliageGround.Size"/>² floats) used by <see cref="ZoneMeshes"/> when the ground grid is not kept.
    /// </summary>
    float[]? _groundScratch;
    /// <summary>
    /// Reusable instance list backing <see cref="ZoneMeshes"/> across zones placed on this pooled world.
    /// </summary>
    List<FoliageInstance>? _instancesScratch;

    /// <summary>
    /// The placer's inputs for <paramref name="world"/>: the catalog read from <paramref name="db"/> unless given, overlay tiles shared through
    /// <paramref name="sharedTiles"/> when given, and zones cached in <paramref name="cache"/> when given.
    /// </summary>
    public FoliageWorld(GameInstall install, GameDatabase db, WorldLevelData world, FoliageCatalog? catalog = null,
        System.Collections.Concurrent.ConcurrentDictionary<(int, int), Lazy<byte[]>>? sharedTiles = null, FoliageLayoutCache? cache = null)
    {
        this._sharedTiles = sharedTiles;
        this._install = install;
        this._db = db;
        this._world = world;
        this._cache = cache;
        Catalog = catalog ?? FoliageCatalog.Load(db);
    }

    /// <summary>
    /// The FOLIAGE catalog the zones are placed from.
    /// </summary>
    public FoliageCatalog Catalog { get; }

    /// <summary>
    /// Towns beside the level's that keep foliage away: the player's outposts at their current centre (set by the caller before a zone is placed;
    /// the nearest town of both lists decides). Empty for none.
    /// </summary>
    public IReadOnlyList<FoliageTown> ExtraTowns { get; set; } = [];

    /// <summary>
    /// Place as if there were no town at all, level or extra: every copy a town could keep away. Such layouts stay out of the layout cache.
    /// </summary>
    public bool WithoutTowns { get; init; }

    /// <summary>
    /// The <see cref="FoliageTown.BuiltOver"/> rocks of <see cref="ExtraTowns"/> in the zone being placed.
    /// </summary>
    readonly List<FoliageTown> _builtOver = [];

    /// <summary>
    /// The <c>no-foliage range</c> of an outpost the player founded: its TOWN template's (<c>player_town_template</c>, 1000), 2000 without the
    /// record (the field's default).
    /// </summary>
    public static float OutpostRange(GameDatabase db) =>
        db.Find("player_town_template") is { } record ? record.GetFloat("no-foliage range", 2000) : 2000;

    /// <summary>
    /// The towns the player's faction owned when the world was loaded, by <see cref="TownKey"/> (set by the host after a load or a new game; a
    /// snapshot: a town founded or captured later changes the placement of resource rocks only when its zone is placed again,
    /// docs/formats/foliage.md "Towns").
    /// </summary>
    public static IReadOnlySet<(int X, int Z)> PlayerTowns { get; set; } = new HashSet<(int, int)>();

    /// <summary>
    /// A town's key in <see cref="PlayerTowns"/>: its X/Z rounded to whole units.
    /// </summary>
    public static (int X, int Z) TownKey(float x, float z) => ((int)MathF.Round(x), (int)MathF.Round(z));

    /// <summary>
    /// The towns that keep foliage away (not nest markers): X/Z and <c>no-foliage range</c>.
    /// </summary>
    public static List<FoliageTown> ReadTowns(GameDatabase db, WorldLevelData world) => ReadTowns(db, world, PlayerTowns);

    /// <summary>
    /// <see cref="ReadTowns(GameDatabase, WorldLevelData)"/> with <paramref name="owned"/> as the player's towns.
    /// </summary>
    static List<FoliageTown> ReadTowns(GameDatabase db, WorldLevelData world, IReadOnlySet<(int X, int Z)> owned)
    {
        var list = new List<FoliageTown>();
        foreach (var t in world.Towns())
        {
            if (db.Find(t.TownId) is { } record && record.GetInt("type") != BuildingTowns.NestMarkerType)
            {
                list.Add(new FoliageTown(new Vector2(t.Position.X, t.Position.Z), record.GetFloat("no-foliage range", 2000),
                    owned.Contains(TownKey(t.Position.X, t.Position.Z))));
            }
        }
        return list;
    }

    /// <summary>
    /// Opens the files the placer reads (the first time a zone is placed).
    /// </summary>
    void Open()
    {
        if (_blend is not null) return;
        UseTowns(PlayerTowns);
        _blend = BlendInfoFile.Open(_install);
        _biomes = FoliageBiomeMap.Open(_install);
        _map ??= TerrainHeightmap.OpenBase(TerrainHeightmap.PathOf(_install));
        _floors = FoliageFloors.For(_install, _db, _world, _map);
    }

    /// <summary>
    /// Reads the towns again when <paramref name="owned"/> is another snapshot of the player's than the one they were read with.
    /// </summary>
    void UseTowns(IReadOnlySet<(int X, int Z)> owned)
    {
        if (ReferenceEquals(owned, _townsOwned)) return;

        var towns = ReadTowns(_db, _world, owned);
        _levelRange = towns.Count == 0 ? 0 : towns.Max(t => t.Range);
        (_towns, _townsOwned) = (towns, owned);
    }

    /// <summary>
    /// The biome colours of a zone, in blend slot order: the slots with weight anywhere in the zone's box.
    /// </summary>
    public List<uint> ZoneBiomes(ZoneCoordinate zone) => ZoneBiomes(zone, null);

    /// <summary>
    /// <see cref="ZoneBiomes(ZoneCoordinate)"/> as the biome patches of <paramref name="land"/> paint them (docs/game/map-patches.md); the files'
    /// with none.
    /// </summary>
    List<uint> ZoneBiomes(ZoneCoordinate zone, BiomeLand? land)
    {
        Open();
        var (x0, z0) = WorldLayout.ZoneOrigin(zone);
        var (cx, cz) = _blend!.CellOf(x0 + WorldLayout.ZoneSize / 2.0, z0 + WorldLayout.ZoneSize / 2.0);
        double size = _blend.CellSize;
        double u0 = (x0 + WorldLayout.HalfWorldSize - cx * size) / size, v0 = (z0 + WorldLayout.HalfWorldSize - cz * size) / size;
        double du = WorldLayout.ZoneSize / size;
        const double inset = 0.001;
        byte mask = land?.SlotMask(cx, cz, u0 + inset, v0 + inset, u0 + du - inset, v0 + du - inset)
            ?? _blend.SlotMask(cx, cz, u0 + inset, v0 + inset, u0 + du - inset, v0 + du - inset);
        var list = new List<uint>();
        for (int s = 0; s < BlendInfoFile.SlotsPerCell; s++)
        {
            uint c = land?.Slot(cx, cz, s) ?? _blend.Slot(cx, cz, s);
            if ((BlendInfoFile.MaskSlots(mask) & (1 << s)) != 0 && c != 0 && !list.Contains(c)) list.Add(c);
        }

        return list;
    }

    /// <summary>
    /// The town nearest to (<paramref name="x"/>, <paramref name="z"/>), or the built-over rock there; null when there is none.
    /// </summary>
    FoliageTown? NearestTown(float x, float z)
    {
        var at = new Vector2(x, z);
        foreach (var rock in _builtOver)
            if (Vector2.DistanceSquared(rock.At, at) < rock.Range * rock.Range) return rock;

        FoliageTown? best = null;
        float bestDistance = float.MaxValue;
        foreach (var t in _towns!) Consider(t);

        var extra = ExtraTowns;
        for (int i = 0; i < extra.Count; i++)
            if (!extra[i].BuiltOver) Consider(extra[i]);

        return best;

        void Consider(FoliageTown t)
        {
            float d = Vector2.DistanceSquared(t.At, at);
            if (d < bestDistance) (bestDistance, best) = (d, t);
        }
    }

    /// <summary>
    /// The foliage of one zone: placed meshes and grass patches. Zones outside the grid are empty.
    /// </summary>
    public FoliageZone Zone(ZoneCoordinate zone) => Load(zone).Zone;

    /// <summary>
    /// The placed mesh instances of one zone without grass patches or a retained ground grid, reusing this worker's scratch buffers. The returned
    /// <see cref="FoliageZone.Instances"/> list is reused by the next <see cref="ZoneMeshes"/> call on this <see cref="FoliageWorld"/>.
    /// </summary>
    public FoliageZone ZoneMeshes(ZoneCoordinate zone)
    {
        if (!zone.IsInsideGrid) return new FoliageZone { Zone = zone };

        var owned = PlayerTowns;
        Open();
        UseTowns(owned);
        var maps = Terrain?.Maps ?? GroundMaps.Empty;
        bool cached = Cacheable(zone, maps);
        var scratch = _instancesScratch ??= [];
        FoliageZone laid;
        if (cached && _cache?.TryLoadMeshes(zone, owned, scratch) is { } hit)
        {
            laid = hit;
        }
        else
        {
            bool save = cached && _cache is not null;
            laid = Place(zone, farOnly: false, maps, save, owned, skipGrass: !save, reuseGround: !save, reuseInstances: scratch).Zone;
        }

        return FollowGround((laid, null)).Zone;
    }

    /// <summary>
    /// The foliage of one zone and the ground it was placed on (for grass blades); null ground outside the grid.
    /// <paramref name="farOnly"/>: only the far layers when that is exact (<see cref="FoliageLayout.Place"/>).
    /// With a layout cache a zone placed before (same data and code) is read back instead.
    /// </summary>
    public (FoliageZone Zone, FoliageGround? Ground) Load(ZoneCoordinate zone, bool farOnly = false)
    {
        if (!zone.IsInsideGrid) return (new FoliageZone { Zone = zone }, null);
        var owned = PlayerTowns;
        Open();
        UseTowns(owned);
        var maps = Terrain?.Maps ?? GroundMaps.Empty;
        bool cached = Cacheable(zone, maps);
        var placed = cached && _cache?.TryLoad(zone, farOnly, owned) is { } hit
            ? (hit.Zone, hit.Ground)
            : Place(zone, farOnly, maps, cached, owned);

        if (maps.HasOrigin) _floors!.ClearPlants(placed.Zone);
        return maps.HasOrigin ? placed : FollowGround(placed);
    }

    /// <summary>
    /// <see cref="Load"/> with the instances grouped for the renderer (<see cref="GroupedFoliageZone"/>, whose zone has no instance list): a layout
    /// read back from the cache is grouped straight from the file's records, a placed one from its list (which is then emptied).
    /// </summary>
    public GroupedFoliageZone LoadGrouped(ZoneCoordinate zone, bool farOnly = false)
    {
        if (!zone.IsInsideGrid) return FoliageGrouping.Group(new FoliageZone { Zone = zone }, null);
        var owned = PlayerTowns;
        Open();
        UseTowns(owned);
        var maps = Terrain?.Maps ?? GroundMaps.Empty;
        bool cached = Cacheable(zone, maps);
        bool filter = _floors!.Reaches(zone);
        if (cached && !filter && _cache?.TryLoadGrouped(zone, farOnly, owned) is { } hit) return FollowGround(hit);

        var placed = cached && filter && _cache is not null
            ? Load(zone, farOnly)
            : Place(zone, farOnly, maps, cached, owned);
        if (maps.HasOrigin) _floors!.ClearPlants(placed.Zone);
        var (laid, ground) = maps.HasOrigin ? placed : FollowGround(placed);
        var grouped = FoliageGrouping.Group(laid, ground);
        laid.Instances.Clear();
        laid.Instances.TrimExcess();
        return grouped;
    }

    /// <summary>
    /// Whether the zone's layout is the one the layout cache's key stands for: no extra town or map patch reaches it.
    /// </summary>
    bool Cacheable(ZoneCoordinate zone, GroundMaps maps) =>
        !WithoutTowns && !ExtraTownsReach(zone) && !FoliageMapReach.Reaches(maps, zone);

    /// <summary>
    /// Whether an extra town can change the zone's placement: it lies within the larger of its own range and the level towns' largest range of the
    /// zone's box (a new town can become the nearest one for a point a level town's range covered). Such a layout is neither read from nor saved to
    /// the layout cache, whose key knows only the level's towns.
    /// </summary>
    bool ExtraTownsReach(ZoneCoordinate zone)
    {
        var extra = ExtraTowns;
        if (extra.Count == 0) return false;

        Open();
        var (x0, z0) = WorldLayout.ZoneOrigin(zone);
        for (int i = 0; i < extra.Count; i++)
        {
            var t = extra[i];
            if (Reaches(t, t.Reach(_levelRange), (float)x0, (float)z0)) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether <paramref name="town"/> comes within <paramref name="reach"/> of the box of the zone whose corner is (<paramref name="x0"/>,
    /// <paramref name="z0"/>).
    /// </summary>
    static bool Reaches(FoliageTown town, float reach, float x0, float z0)
    {
        float dx = MathF.Max(MathF.Max(x0 - town.At.X, town.At.X - (x0 + WorldLayout.ZoneSize)), 0);
        float dz = MathF.Max(MathF.Max(z0 - town.At.Y, town.At.Y - (z0 + WorldLayout.ZoneSize)), 0);
        return dx * dx + dz * dz <= reach * reach;
    }

    /// <summary>
    /// Takes the built-over rocks in the zone out of <see cref="ExtraTowns"/>, so a copy is not compared with the whole world's.
    /// </summary>
    void UseBuiltOver(ZoneCoordinate zone)
    {
        _builtOver.Clear();
        var (x0, z0) = WorldLayout.ZoneOrigin(zone);
        foreach (var town in ExtraTowns)
            if (town.BuiltOver && Reaches(town, town.Range, (float)x0, (float)z0)) _builtOver.Add(town);
    }

    /// <summary>
    /// Places one zone's foliage from the maps with the map patches <paramref name="maps"/> (docs/game/map-patches.md), and saves it to the layout
    /// cache when there is one and <paramref name="save"/> is set.
    /// </summary>
    (FoliageZone Zone, FoliageGround? Ground) Place(ZoneCoordinate zone, bool farOnly, GroundMaps maps, bool save,
        IReadOnlySet<(int X, int Z)>? owned, bool skipGrass = false, bool reuseGround = false, List<FoliageInstance>? reuseInstances = null)
    {
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        Open();
        int zonesPerTile = WorldLayout.ZoneCount / TerrainMaps.OverlayTiles;
        var key = (zone.X / zonesPerTile, zone.Y / zonesPerTile);
        byte[] tile;
        if (_sharedTiles is not null) tile = _sharedTiles.GetOrAdd(key, _ => new Lazy<byte[]>(() => FoliageOverlay.ReadTile(_install, zone))).Value;
        else if (!_tiles.TryGetValue(key, out tile!))
        {
            if (_tiles.Count >= 4) _tiles.Clear();
            _tiles[key] = tile = FoliageOverlay.ReadTile(_install, zone);
        }
        var groundScratch = reuseGround ? (_groundScratch ??= new float[FoliageGround.Size * FoliageGround.Size]) : null;
        var ground = maps.HasOrigin && FollowGround(zone)
            ? FoliageGround.Read(_patched!, zone, groundScratch)
            : FoliageGround.Read(_map!, zone, groundScratch);
        var overlayScratch = _overlayScratch ??= new byte[FoliageOverlay.Window * FoliageOverlay.Window * 4];
        var land = FoliageMapReach.ReachesBiomes(maps, zone) ? BiomeLand.Of(_install, _db, maps.Biome) : null;
        var (ox, oz) = maps.OriginWorld;
        UseBuiltOver(zone);
        var input = new FoliageZoneInput
        {
            Zone = zone,
            Ground = ground,
            Overlay = new FoliageOverlay(zone, tile, maps.Paint, overlayScratch),
            Biomes = ZoneBiomes(zone, land),
            BiomeAt = land is null ? _biomes!.At : land.BiomeAt,
            NearestTown = WithoutTowns || maps.ClearsBuildings(zone) ? null : NearestTown,
            OriginX = ox,
            OriginZ = oz,
        };
        var laid = FoliageLayout.Place(input, Catalog, farOnly, skipGrass, reuseInstances);
        double took = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        if (save) _cache?.Save(zone, farOnly, laid, ground, took, owned ?? _townsOwned!);
        return (laid, reuseGround ? null : ground);
    }

    #region Terrain patches

    /// <summary>
    /// The terrain patches the placed foliage stands on (docs/game/terrain-patches.md) and the map patches it is placed with
    /// (docs/game/map-patches.md): the game's (<see cref="TerrainEditLayer.Shared"/>) by default; null: none. The placement and the layout cache know
    /// nothing of the terrain patches; a zone the map patches reach (<see cref="FoliageMapReach"/>) is placed with them and kept out of the layout
    /// cache.
    /// </summary>
    public TerrainEditLayer? Terrain { get; set; } = TerrainEditLayer.Shared;

    /// <summary>
    /// <paramref name="placed"/> on the patched ground (<see cref="FollowGround(ZoneCoordinate)"/>): each instance over a patch carried by the change
    /// of the ground under it, and the ground read again with the patches.
    /// </summary>
    (FoliageZone Zone, FoliageGround? Ground) FollowGround((FoliageZone Zone, FoliageGround? Ground) placed)
    {
        var (zone, ground) = placed;
        _floors!.ClearPlants(zone);

        if (!FollowGround(zone.Zone)) return (zone, ground);

        var instances = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(zone.Instances);
        for (int i = 0; i < instances.Length; i++)
        {
            var p = instances[i].Position;
            if (GroundChange(p.X, p.Z) is { } change) instances[i] = instances[i] with { Position = p with { Y = p.Y + change } };
        }

        return (zone, ground is null ? null : FoliageGround.Read(_patched!, zone.Zone));
    }

    /// <summary>
    /// <paramref name="grouped"/> on the patched ground, as <see cref="FollowGround((FoliageZone, FoliageGround?))"/>: the records' translations and
    /// height range moved (their spheres are filled later, from the transforms).
    /// </summary>
    GroupedFoliageZone FollowGround(GroupedFoliageZone grouped)
    {
        if (!FollowGround(grouped.Zone.Zone)) return grouped;

        float minY = grouped.MinY, maxY = grouped.MaxY;
        foreach (var group in grouped.Groups)
        {
            for (int i = 0; i < group.Instances.Length; i++)
            {
                ref var r = ref group.Instances[i];
                if (GroundChange(r.Transform.M41, r.Transform.M43) is not { } change) continue;

                r.Transform.M42 += change;
                (minY, maxY) = (MathF.Min(minY, r.Transform.M42), MathF.Max(maxY, r.Transform.M42));
            }
        }

        var ground = grouped.Ground is null ? null : FoliageGround.Read(_patched!, grouped.Zone.Zone);
        return new GroupedFoliageZone
        {
            Zone = grouped.Zone,
            Ground = ground,
            Groups = grouped.Groups,
            InstanceCount = grouped.InstanceCount,
            MinY = minY,
            MaxY = maxY,
        };
    }

    /// <summary>
    /// Takes a snapshot of <see cref="Terrain"/>'s patches for <paramref name="zone"/>; whether one touches the zone or the sample past it (then the
    /// heightmaps are open).
    /// </summary>
    bool FollowGround(ZoneCoordinate zone)
    {
        var patches = Terrain?.Current ?? TerrainPatches.Empty;
        int column0 = zone.X * WorldLayout.SamplesPerZone - 1, row0 = zone.Y * WorldLayout.SamplesPerZone - 1;
        if (!patches.Touches(column0, row0, column0 + WorldLayout.SamplesPerZone + 3, row0 + WorldLayout.SamplesPerZone + 3)) return false;

        _patchedLayer.Publish(patches);
        _map ??= TerrainHeightmap.OpenBase(TerrainHeightmap.PathOf(_install));
        _patched ??= TerrainHeightmap.Open(TerrainHeightmap.PathOf(_install), _patchedLayer);
        return true;
    }

    /// <summary>
    /// How far a patch moved the ground at (<paramref name="x"/>, <paramref name="z"/>); null where none is near.
    /// </summary>
    float? GroundChange(float x, float z)
    {
        var (column, row) = WorldLayout.ToSample(x, z);
        int c = (int)Math.Floor(column), r = (int)Math.Floor(row);
        if (!_patchedLayer.Current.Touches(c, r, c + 2, r + 2)) return null;

        return _patched!.HeightAt(x, z) - _map!.HeightAt(x, z);
    }

    #endregion

    /// <summary>
    /// Closes the heightmaps.
    /// </summary>
    public void Dispose()
    {
        _map?.Dispose();
        _patched?.Dispose();
    }
}
