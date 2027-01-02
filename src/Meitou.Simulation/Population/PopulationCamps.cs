using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Economy;
using Meitou.Data.World;
using Meitou.Simulation.Perception;

namespace Meitou.Simulation.Population;

/// <summary>
/// The camps (docs/game/factions-squads-towns.md "Nest furniture"): what a nest, or a town with <c>spawn in town centre</c>, scatters at its place
/// (<see cref="NestFurniture"/>). A nest's stands while its zone is loaded; a town's once it is first made, for good (its fixtures stay registered as
/// the town's do). The items go down once per camp, and only in a zone the loaded save has no file of (the original lays them only in a zone loaded
/// fresh).
/// </summary>
public sealed partial class PopulationSystem
{
    /// <summary>
    /// A camp's buildings and meshes go up (the old ones of the camp come down first), their cages and locks registered as its faction's, and its
    /// items laid when due: <paramref name="fresh"/> (laid only in a zone the save has no file of), the camp's first time, and only its
    /// <see cref="NestDrop.Fresh"/> ones; the server's loot respawn lays the missing ones again later (<see cref="CampLootRespawn"/>).
    /// <paramref name="furniture"/> is what its pieces give the homes they stand round.
    /// </summary>
    void StandCamp(World world, int camp, NestLayout layout, int owner, Vector2 centre, string record, int site, bool fresh,
        IReadOnlyDictionary<string, List<HomeSpot>>? furniture = null)
    {
        FoldCamp(world, camp);
        world.NestBuildings.Set(camp, layout, owner, centre, record, furniture);
        world.Fixtures.RegisterCamp(world, _data, layout.Pieces, owner, site, camp >= 0 ? camp : -1);
        if (fresh && layout.Drops.Exists(static d => d.Fresh) && world.NestBuildings.Stock(camp))
            LayItems(world, camp, layout.Drops.FindAll(static d => d.Fresh), owner, centre, site);
    }

    /// <summary>
    /// A camp's buildings and meshes come down (a nest's when it unloads; it stands them up again when it loads).
    /// </summary>
    static void FoldCamp(World world, int camp)
    {
        var pieces = world.NestBuildings.Of(camp);
        if (pieces.Count > 0) world.Fixtures.UnregisterNestBuildings(world, pieces);
        world.NestBuildings.Remove(camp);
    }

    /// <summary>
    /// A town's camp, stood up when the town is made and again only when its TOWN record changed since: a town with <c>spawn in town centre</c>
    /// scatters at its own position (<c>Town::setup</c> queues it), and every town stands its residents' nests round their homes
    /// (<see cref="ResidentNests"/>). The items go down once, in fresh zones only.
    /// </summary>
    void StandTownCamp(World world, TownSite site)
    {
        var town = site.Town;
        int camp = NestBuildings.TownCamp(site.Index);
        if (world.NestBuildings.RecordOf(camp) == town.Id) return;

        var at = new Vector2(site.Position.X, site.Position.Z);
        int owner = _data.FactionOfSite(site.Index);
        var layout = town.SpawnInTownCentre && !site.ClearedCamps.Contains(TownCamps.Centre)
            ? NestFurniture.Scatter(_data.Db, town, at, world.Walkability, world.Seed, $"{TownCampPrefix}{site.Index}:")
            : new NestLayout([], [], []);
        if (world.SavedZones.Contains(WorldLayout.ZoneOf(at.X, at.Y))) Stale(layout.Drops);

        var furniture = ResidentNests(world, site, layout);
        world.Fixtures.AddSavedTownCages(world, _data, layout, site);
        if (!layout.IsEmpty) StandCamp(world, camp, layout, owner, at, town.Id, site.Index, fresh: true, furniture);
        else if (world.NestBuildings.RecordOf(camp) is not null) FoldCamp(world, camp);
    }

    /// <summary>
    /// The TOWN each home's resident template names as its <c>nest</c>, scattered round that home, building by building, into the town's camp
    /// <paramref name="layout"/> (docs/formats/zones.md "Nest debris and loot"): its buildings and meshes every time (<b>Observed</b>: the Hub
    /// squatters' ruins hold a campfire, stools and a camp bed in the original after a load), its items (<c>loot spawn</c>, <c>debris</c> with
    /// physics) only round a home in a zone the save has no file of (<b>Observed</b> in original saves: within the nest's <c>size radius</c> of a
    /// home of the template, not round the town's centre). A building of the player's lays none: the original lays a home's nest when housing sets
    /// the home up (<c>FUN_14057f1f0</c> hands the town the nest with the home), and housing passes over the player's buildings
    /// (<see cref="CampFreeHomes"/>). Returns the furniture the pieces give each home (staying home takes it).
    /// </summary>
    Dictionary<string, List<HomeSpot>> ResidentNests(World world, TownSite site, NestLayout layout)
    {
        var furniture = new Dictionary<string, List<HomeSpot>>(StringComparer.Ordinal);
        var housed = new HashSet<string>(StringComparer.Ordinal);
        var campFree = CampFreeHomes(world, site);
        CampGround? ground = null;
        foreach (var home in site.Buildings)
        {
            housed.Add(world.Fixtures.ResidentsTemplate(home));
            housed.Add(home.ResidentsTemplate);
            if (campFree.Contains(home.Key)) continue;

            var nests = NestsOf(world, _data, home);
            if (nests.Count == 0) continue;

            bool fresh = !world.SavedZones.Contains(home.Zone);
            var ray = PlacementRayOf(world, home, layout, ground ??= new CampGround(world, _data, site));
            foreach (string id in nests)
            {
                var nest = NestAt(world, home.Position, id, HomeCampPrefix(site.Index, home.Key) + $"{id}:", ray);
                if (nest is not null) Merge(layout, nest, fresh, home, HomeFurniture(furniture, home.Key));
            }
        }

        if (!campFree.Contains(TownCamps.Centre)) layout.Drops.AddRange(HomelessNestDrops(world, site, housed));
        return furniture;
    }

    /// <summary>
    /// The ids of the nests that lie round <paramref name="home"/>: those its resident template names (none for an empty home).
    /// </summary>
    internal static List<string> NestsOf(World world, PopulationData data, TownBuilding home) =>
        data.Db.Find(world.Fixtures.ResidentsTemplate(home))?.GetReferences(NestLinks).Select(static l => l.TargetStringId).ToList() ?? [];

    /// <summary>
    /// The furniture list of home <paramref name="key"/> in <paramref name="furniture"/>, made when it has none yet.
    /// </summary>
    static List<HomeSpot> HomeFurniture(Dictionary<string, List<HomeSpot>> furniture, string key)
    {
        if (!furniture.TryGetValue(key, out var spots)) furniture[key] = spots = [];
        return spots;
    }

    /// <summary>
    /// Adds a home's nest scatter to the town's camp: its pieces, meshes and items (marked as <paramref name="home"/>'s, the items
    /// <see cref="NestDrop.Fresh"/> when <paramref name="fresh"/>), and each piece that is a seat or a workstation to the home's
    /// <paramref name="furniture"/>.
    /// </summary>
    void Merge(NestLayout layout, NestLayout nest, bool fresh, TownBuilding home, List<HomeSpot> furniture)
    {
        layout.Pieces.AddRange(nest.Pieces.Select(p => p with { Home = home.Key }));
        layout.Meshes.AddRange(nest.Meshes.Select(m => m with { Home = home.Key }));
        layout.Drops.AddRange(nest.Drops.Select(d => d with { Home = home.Key, Fresh = fresh }));

        foreach (var piece in nest.Pieces)
        {
            if (_data.Db.Find(piece.Record) is not { } record) continue;
            if (TownBuildings.FurnitureSpot(_data.Db, record, piece.Position, TownBuildings.YawOf(piece.Rotation)) is { } spot)
                furniture.Add(spot.Kind is HomeSpotKind.Chair or HomeSpotKind.ThroneSeat
                    ? spot with { SeatId = Locks.FixtureRegistry.CampSeatId(piece.Id) } : spot);
        }
    }

    #region Placement ray

    /// <summary>
    /// The reference list of a SQUAD_TEMPLATE naming the nests laid round its home.
    /// </summary>
    const string NestLinks = "nest";

    /// <summary>
    /// What reads the shapes the camp of <paramref name="site"/> will be placed over (<see cref="CampGround.ShapeReader"/>) and its pieces' own, for
    /// the build thread; null when the town stands no camp of its residents' at its load, or without building shapes.
    /// </summary>
    Action? CampShapes(World world, TownSite site)
    {
        if (_data.Sight is not { } sight || world.NestBuildings.RecordOf(NestBuildings.TownCamp(site.Index)) == site.Town.Id) return null;

        var nests = site.Buildings
            .SelectMany(home => NestsOf(world, _data, home))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (nests.Count == 0) return null;

        var readGround = new CampGround(world, _data, site).ShapeReader(world, sight);
        return () =>
        {
            readGround();
            foreach (string id in nests) ReadPieceShapes(sight, id);
        };
    }

    /// <summary>
    /// Reads the shapes of the buildings the nest <paramref name="nestId"/> may lay, so that placing them finds their files read: a piece laid is
    /// ground for the next ones.
    /// </summary>
    void ReadPieceShapes(ISightSource sight, string nestId)
    {
        if (_data.Db.Find(nestId) is not { Type: Meitou.Data.Fcs.FcsRecordType.Town } nest) return;

        foreach (var piece in TownData.From(nest).DebrisBuilding)
            sight.TopAt(piece.Id, "", Vector3.Zero, Quaternion.Identity, destroyed: false, Vector2.Zero);
    }

    /// <summary>
    /// The placement ray of the pieces of <paramref name="home"/>'s nest (<see cref="PlacementRay"/>): besides the home it may meet the town's other
    /// buildings, the player's (<paramref name="ground"/>), the pieces laid before (this town's camp so far, <paramref name="town"/>, and the other
    /// camps standing). Null with no building shapes to cast it against.
    /// </summary>
    PlacementRay? PlacementRayOf(World world, TownBuilding home, NestLayout town, CampGround ground)
    {
        if (_data.Sight is not { } sight) return null;

        return (spot, earlier, from) =>
        {
            var others = ground.Covers(spot) ? ground.Pieces : ground.AllPieces;
            return FirstHit(world, sight, home, ground, spot, town.Pieces.Concat(others).Concat(earlier), from);
        };
    }

    /// <summary>
    /// What the original's placement ray (<c>FUN_140930120</c>: straight down from 10000 over the spot, mask <c>0x204</c>, the terrain and group 9;
    /// a debris mesh's from <paramref name="from"/>) meets first: the highest group-9 surface under <paramref name="from"/> over
    /// <paramref name="spot"/> of <paramref name="home"/> (as a ruin or standing as it is now), the town's other buildings, the player's and the
    /// <paramref name="pieces"/>, marked when it is the home's (the home's wins a tie); null when the terrain is higher than all of them.
    /// </summary>
    PlacementHit? FirstHit(World world, ISightSource sight, TownBuilding home, CampGround ground, Vector2 spot, IEnumerable<NestPiece> pieces,
        float from)
    {
        bool destroyed = world.Fixtures.IsDestroyed(home);
        var own = sight.TopAt(home, destroyed, spot, from);
        var buildings = Higher(TownTop(world, sight, home, ground, spot, from), SitesTop(world, sight, ground, spot, from));
        var other = Higher(buildings, PiecesTop(sight, spot, pieces, from));
        var first = Higher(own, other);
        if (first is not { } hit || hit.Y < world.Walkability.TerrainHeight(spot.X, spot.Y)) return null;

        return new PlacementHit(hit, OnHome: hit == own) { HomeDestroyed = destroyed };
    }

    /// <summary>
    /// The higher of two surfaces; <paramref name="a"/> on a tie.
    /// </summary>
    static GroundHit? Higher(GroundHit? a, GroundHit? b) => b is { } hb && (a is not { } ha || hb.Y > ha.Y) ? b : a;

    /// <summary>
    /// The highest group-9 surface under <paramref name="from"/> over <paramref name="spot"/> of a town building other than <paramref name="home"/>
    /// (any town's).
    /// </summary>
    GroundHit? TownTop(World world, ISightSource sight, TownBuilding home, CampGround ground, Vector2 spot, float from)
    {
        GroundHit? top = null;
        foreach (var b in ground.Covers(spot) ? ground.TownUnder(world, sight, spot) : CampGround.AllOf(_data))
        {
            if (!CampGround.Near(b.Position, spot) || b.Key == home.Key) continue;

            top = Higher(top, sight.TopAt(b, world.Fixtures.IsDestroyed(b), spot, from));
        }

        return top;
    }

    /// <summary>
    /// The highest group-9 surface under <paramref name="from"/> over <paramref name="spot"/> of a player building of its own (not a town house's
    /// rebuild): one under construction joins group 9 once its progress reaches its target times its visual threshold (<c>FUN_14055f6e0</c> adds 14
    /// to the group below it; clamp(<c>build threshold</c> / 100, 0, 0.95), docs/game/buildings-production.md).
    /// </summary>
    GroundHit? SitesTop(World world, ISightSource sight, CampGround ground, Vector2 spot, float from)
    {
        GroundHit? top = null;
        foreach (var s in ground.Covers(spot) ? ground.SitesUnder(sight, spot) : world.Buildings.All)
        {
            if (s.LevelPlacement is not null || !CampGround.Near(s.Position, spot) || !Solid(s)) continue;

            top = Higher(top, sight.TopAt(s.Record, s.Id, s.Position, s.Rotation, s.Destroyed, spot, from));
        }

        return top;
    }

    /// <summary>
    /// Whether a site's parts are in their ground groups: complete, or built past its visual threshold.
    /// </summary>
    bool Solid(Construction.BuildSite s)
    {
        if (s.Complete) return true;
        if (_data.Db.Find(s.Record) is not { } record) return false;

        float threshold = Math.Clamp(Meitou.Data.Gameplay.Construction.BuildingBuildData.From(record).BuildThreshold / 100, 0, 0.95f);
        return s.Progress >= s.Target * threshold;
    }

    /// <summary>
    /// The highest group-9 surface under <paramref name="from"/> over <paramref name="spot"/> of one of <paramref name="pieces"/>.
    /// </summary>
    static GroundHit? PiecesTop(ISightSource sight, Vector2 spot, IEnumerable<NestPiece> pieces, float from)
    {
        GroundHit? top = null;
        foreach (var p in pieces)
        {
            if (!CampGround.Near(p.Position, spot)) continue;

            top = Higher(top, sight.TopAt(p.Record, p.Id, p.Position, p.Rotation, false, spot, from));
        }

        return top;
    }

    #endregion

    /// <summary>
    /// The nests of the town's resident templates that none of its buildings houses (<paramref name="housed"/>: the templates housed), rolled
    /// round the town's centre (<b>engine choice</b>: where the original lays these is Unknown); not <see cref="NestDrop.Fresh"/> in a zone the
    /// save has a file of.
    /// </summary>
    List<NestDrop> HomelessNestDrops(World world, TownSite site, HashSet<string> housed)
    {
        var drops = new List<NestDrop>();
        var at = new Vector2(site.Position.X, site.Position.Z);

        var nests = site.Town.Residents
            .Where(r => !housed.Contains(r.Id))
            .Select(r => _data.Db.Find(r.Id))
            .OfType<Data.GameRecord>()
            .SelectMany(t => t.GetReferences(NestLinks))
            .Select(n => n.TargetStringId)
            .Distinct(StringComparer.Ordinal);
        foreach (string id in nests) drops.AddRange(NestAt(world, site.Position, id, $"{TownCampPrefix}{site.Index}:{id}:")?.Drops ?? []);
        if (world.SavedZones.Contains(WorldLayout.ZoneOf(at.X, at.Y))) Stale(drops);

        return drops;
    }

    /// <summary>
    /// Marks <paramref name="drops"/> as lying in a zone the save has a file of: the camp's first lay passes them over
    /// (<see cref="NestDrop.Fresh"/>).
    /// </summary>
    static void Stale(List<NestDrop> drops)
    {
        for (int i = 0; i < drops.Count; i++) drops[i] = drops[i] with { Fresh = false };
    }

    /// <summary>
    /// What the nest <paramref name="nestId"/> scatters round <paramref name="at"/>, its pieces placed by <paramref name="ray"/> when it is a
    /// home's; null when it is no TOWN.
    /// </summary>
    NestLayout? NestAt(World world, Vector3 at, string nestId, string idPrefix, PlacementRay? ray = null)
    {
        if (_data.Db.Find(nestId) is not { Type: Meitou.Data.Fcs.FcsRecordType.Town } nest) return null;

        ulong seed = world.Seed ^ Rng.StableHash(nestId);
        var spot = new Vector2(at.X, at.Z);
        return NestFurniture.Scatter(_data.Db, TownData.From(nest), spot, world.Walkability, seed, idPrefix, ray, at.Y);
    }

    /// <summary>
    /// The town leaves the world (<see cref="Unload"/>): the camp pieces round the houses the player bought there go, as the original's town takes
    /// its nest buildings down with it and lays none round such a house again (the pieces standing on one went at its purchase).
    /// </summary>
    void FoldBoughtCamp(World world, int site) => DropCamps(world, site, CampFreeHomes(world, _data.Sites[site]));

    /// <summary>
    /// What was laid round <paramref name="homes"/> of town <paramref name="site"/> goes, whoever lies in its beds or cages let out first.
    /// </summary>
    static void DropCamps(World world, int site, HashSet<string> homes)
    {
        if (homes.Count == 0) return;

        var gone = world.NestBuildings.DropHomes(NestBuildings.TownCamp(site), homes);
        if (gone.Count > 0) world.Fixtures.UnregisterNestBuildings(world, gone);
    }

    /// <summary>
    /// The homes of <paramref name="site"/> no camp is laid round: a human faction's, but not one it has only by a code mod's claim while the people
    /// kept there live in it, and those whose camp was cleared (<see cref="TownSite.ClearedCamps"/>, <see cref="TownCamps.Centre"/> among them).
    /// </summary>
    internal HashSet<string> CampFreeHomes(World world, TownSite site)
    {
        var free = _data.PlayerFactionsOf(world).Any(f => f >= 0) ? _data.PlayerOwnedIn(world, site.Index) : [];
        if (free.Count > 0 && site.Claim?.Faction is not null)
        {
            var livedIn = new HashSet<string>(StringComparer.Ordinal);
            AddLivedIn(world, site, livedIn);
            foreach (var b in site.Buildings)
                if (livedIn.Contains(b.Key) && world.Fixtures.OnlyWithClaim(_data, site.Index, b)) free.Remove(b.Key);
        }

        free.UnionWith(site.ClearedCamps);
        return free;
    }

    /// <summary>
    /// The town has another owner: the camp standing there is that owner's, and is laid again at the town's next load, round the homes that have one
    /// then.
    /// </summary>
    void GiveCamp(World world, int site)
    {
        int camp = NestBuildings.TownCamp(site), owner = _data.FactionOfSite(site);
        if (!world.NestBuildings.Give(camp, owner)) return;

        foreach (var piece in world.NestBuildings.Of(camp)) world.Fixtures.GiveFixtures(piece.Id, owner);
    }

    /// <summary>
    /// Mod <paramref name="mod"/> (its manifest id), which claims the town (<see cref="ClaimTown"/>), takes away what the residents of
    /// <paramref name="building"/> camp with round it (campfire, seats, beds, trash; null: the camp at the town's centre), as the town's owner does
    /// with Dismantle, or lets it be laid again when the town next loads (<paramref name="cleared"/> false). Saved, and ended when the town has
    /// another owner or the claim is released. True when it is so already, too. False, changing nothing, during the parallel phase, for an unknown
    /// town, one the mod does not claim, and a building not of the town. Serial phases only.
    /// </summary>
    public bool ClearTownCamp(World world, int site, string mod, string? building = null, bool cleared = true)
    {
        if (world.Characters.Phase == TablePhase.Parallel || (uint)site >= (uint)_data.Sites.Count) return false;

        var town = _data.Sites[site];
        if (town.Held is not { } held || held.Owner != mod) return false;
        if (building is not null && !town.Buildings.Any(b => b.Key == building)) return false;

        string home = building ?? TownCamps.Centre;
        if (cleared) ClearCamp(world, town, home);
        else if (town.MarkCamp(home, cleared: false)) world.NestBuildings.LayAgain(NestBuildings.TownCamp(site));
        return true;
    }

    /// <summary>
    /// Faction <paramref name="faction"/> dismantles the camp that <paramref name="piece"/> is of: all that is laid round that home, in a town of its
    /// own (<b>engine choice</b>: the original has no player's town with a camp in it, so none to remove). Nothing for a piece of a nest's camp or
    /// one in another faction's town.
    /// </summary>
    internal void DismantleCamp(World world, string piece, int faction)
    {
        if (world.NestBuildings.Find(piece) is not { Camp: < 0 } found) return;

        var town = _data.Sites[NestBuildings.TownOf(found.Camp)];
        if (_data.FactionOfSite(town.Index) == faction) ClearCamp(world, town, found.Piece.Home ?? TownCamps.Centre);
    }

    /// <summary>
    /// Work begins on ruined house <paramref name="key"/>: when its owner has it by a code mod's claim, the camp laid in it is cleared, as a purchase
    /// clears a bought one's (<b>engine choice</b>: a claimed house is never bought).
    /// </summary>
    internal void RebuildStarted(World world, string key)
    {
        foreach (var site in _data.Sites)
        {
            if (site.Claim?.Faction is null || site.Buildings.FirstOrDefault(b => b.Key == key) is not { } house) continue;

            if (world.Fixtures.OnlyWithClaim(_data, site.Index, house)) ClearCamp(world, site, key);
            return;
        }
    }

    /// <summary>
    /// Takes the camp laid round <paramref name="home"/> away for good (<see cref="TownSite.ClearedCamps"/>); its loose items stay lying as anyone's.
    /// </summary>
    static void ClearCamp(World world, TownSite town, string home)
    {
        town.MarkCamp(home, cleared: true);
        CampLootRespawn.Release(world, NestBuildings.TownCamp(town.Index), home);
        DropCamps(world, town.Index, [home]);
    }

    /// <summary>
    /// The camp's items on the ground: a <c>debris</c> item as it is, a <c>loot spawn</c> entry rolled from its VENDOR_LIST as an item slot's is
    /// (<see cref="Items.ItemSlots.Roll"/>, with the camp's faction for the grade). Loose, owned by nobody, tagged as the camp's (kept past the
    /// dropped-item limit, saved with its <c>persist</c> handle), told to the item-created observers with the camp's town <paramref name="site"/>.
    /// <paramref name="salt"/> sets a later lay's rolls apart from the first's.
    /// </summary>
    internal void LayItems(World world, int camp, List<NestDrop> drops, int owner, Vector2 centre, int site, ulong salt = 0)
    {
        ulong key = Rng.Mix(SeedSalts.NestFurniture ^ (ulong)(uint)(int)centre.X ^ (ulong)(uint)(int)centre.Y << 32 ^ 0x1007UL) ^ salt;
        var rng = new RandomStream(world.Seed, key, RngPurpose.Loot);

        foreach (var drop in drops)
        {
            var item = drop.List ? Loot(world, drop, owner, ref rng) : _data.Items.Create(drop.Record, 1, 0);
            if (item is null) continue;

            Items.ItemCreatedObservers.ReportLoot(world, item, Items.ItemCreatedPlace.Ground, "", site);
            world.GroundItems.Place(item, drop.Position, drop.Yaw, null, -1, camp);
        }
    }

    /// <summary>
    /// A <c>loot spawn</c> entry's item, rolled from its list's table, fetched for the entry from the session's list cache
    /// (<c>FUN_140938440</c>, <b>Verified</b>, decompile); null for a missing list or no item.
    /// </summary>
    Items.ItemInstance? Loot(World world, NestDrop drop, int owner, ref RandomStream rng)
    {
        if (_data.Db.Find(drop.Record) is not { } record) return null;

        var list = VendorList.From(_data.Db, record);
        return Items.ItemSlots.Roll(_data, list, world.VendorTables.Fetch(_data, list, owner), owner, ref rng).Item;
    }
}
