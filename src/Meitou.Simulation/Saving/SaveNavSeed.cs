using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Navigation;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Saving;

/// <summary>
/// The navmesh runtime overlay (buildings and player foliage towns) extracted read-only from a <see cref="SaveGame"/> before its zones are loaded,
/// so the initial zone load computes the final <c>BuildingHash</c> and hits the on-disk cache without building twice.
/// </summary>
public sealed record SaveNavState(IReadOnlyList<BuildingPlacement> Buildings, IReadOnlyList<FoliageTown> Towns)
{
    /// <summary>
    /// The player's buildings and sites on the ground, finished or not, whose rocks stay away (<see cref="BuiltOverRocks"/>).
    /// </summary>
    internal IReadOnlyList<BuiltSite> Built { get; init; } = [];
}

/// <summary>
/// Computes a save's <see cref="SaveNavState"/> without mutating <see cref="PopulationData"/> or creating a <see cref="World"/>: player-built sites,
/// player foliage towns, bought town houses, player town construction sites, saved ruins and relaid town layouts.
/// </summary>
public static class SaveNavSeed
{
    #region Extraction

    /// <summary>
    /// Extracts the runtime navmesh buildings and player foliage towns of <paramref name="save"/> against <paramref name="data"/> (and optional
    /// <paramref name="levels"/> to filter level-ruin construction overlays matching the level data).
    /// </summary>
    public static SaveNavState Extract(SaveGame save, PopulationData data, WorldLevelData? levels = null)
    {
        ArgumentNullException.ThrowIfNull(save);
        ArgumentNullException.ThrowIfNull(data);

        var playerFaction = save.PlayerFaction;
        int playerIndex = playerFaction is not null && data.FactionIndex(playerFaction.Id) is var pi and >= 0 ? pi : data.PlayerFaction;
        string? playerId = playerFaction?.Id;
        var states = HeldSave.BuildingStates(save);
        var handles = save.BuildHandles();
        var buildCache = new Dictionary<string, BuildingBuildData?>(StringComparer.Ordinal);
        var placements = new Dictionary<string, BuildingPlacement>(StringComparer.Ordinal);
        var towns = new List<FoliageTown>();
        var built = new List<BuiltSite>();
        var townInstances = new HashSet<string>(StringComparer.Ordinal);
        float outpostRange = FoliageWorld.OutpostRange(data.Db);

        if (playerFaction is not null)
        {
            ReadPlayerSitesAndTowns(save, data, playerFaction.Id, playerIndex, states, handles, buildCache, placements, towns, built,
                townInstances, outpostRange);
        }

        ReadTownOverlays(save, data, levels, playerIndex, playerId, states, handles, buildCache, placements, towns, townInstances, outpostRange);
        return new SaveNavState([.. placements.Values], towns) { Built = built };
    }

    /// <summary>
    /// Reads the player's placed buildings and outposts through <see cref="BuildingSave.ReadSitesAndTowns"/> and filters them by the host's navmesh
    /// membership rule (<c>path mode != 0</c>, and complete or <c>build threshold == 0</c>).
    /// </summary>
    static void ReadPlayerSitesAndTowns(
        SaveGame save,
        PopulationData data,
        string playerFactionId,
        int playerIndex,
        Dictionary<string, FcsRecord> states,
        SaveHandles handles,
        Dictionary<string, BuildingBuildData?> buildCache,
        Dictionary<string, BuildingPlacement> placements,
        List<FoliageTown> towns,
        List<BuiltSite> built,
        HashSet<string> townInstances,
        float outpostRange)
    {
        var reg = new BuildingRegistry();
        BuildingSave.ReadSitesAndTowns(save, reg, data.Db, playerFactionId, playerIndex, data, states, handles);

        foreach (var town in reg.Towns)
        {
            if (reg.IsTownHibernated(town.Number)) continue;
            towns.Add(new FoliageTown(new Vector2(town.Position.X, town.Position.Z), outpostRange, Owned: true));
            if (town.SaveTemplate is not null && town.SaveInstance is { Length: > 0 } instance) townInstances.Add(instance);
        }

        foreach (var site in reg.All)
        {
            if (site.Hibernated) continue;
            if (site.Parent is null || site.Outside) built.Add(new BuiltSite(site.Record, site.Position, site.Rotation));

            var build = BuildDataOf(data.Db, site.Record, buildCache);
            if (build is null || build.PathMode == 0 || !site.Complete && build.BuildThreshold != 0) continue;

            bool contained = site.Parent is not null && !site.Outside;
            placements[site.Id] = new BuildingPlacement(
                WorldLayout.ZoneOf(site.Position.X, site.Position.Z),
                site.Id,
                site.Record,
                site.Position,
                site.Rotation,
                null,
                site.Position.Y)
            {
                Key = site.Id,
                DestroyedOverride = site.Destroyed ? (bool?)true : null,
                Contained = contained,
                OutsideWhenUncovered = contained,
                ContainerId = site.Parent,
                OwnFloor = site.Parent is not null ? site.Floor : null,
                PlayerOwned = true,
            };
        }
    }

    #endregion

    #region Town overlays

    /// <summary>
    /// Extracts town-building navmesh overlays (bought houses, player level repairs, saved ruins, town-override ruins and relaid layouts) and
    /// player-owned level-town twins without mutating <paramref name="data"/>.
    /// </summary>
    static void ReadTownOverlays(
        SaveGame save,
        PopulationData data,
        WorldLevelData? levels,
        int playerIndex,
        string? playerId,
        Dictionary<string, FcsRecord> states,
        SaveHandles handles,
        Dictionary<string, BuildingBuildData?> buildCache,
        Dictionary<string, BuildingPlacement> placements,
        List<FoliageTown> towns,
        HashSet<string> townInstances,
        float outpostRange)
    {
        var townStates = TownStates(save);
        var savedZones = SavedZones(save);
        var resident = FixtureRegistry.ResidentLayouts(save, handles, data);
        var functions = new Dictionary<string, GameRecord?>(StringComparer.Ordinal);
        var guests = new GuestResidents();

        foreach (var site in data.Sites)
        {
            var (effectiveTown, hasReplacement, furnished) = EffectiveTown(site, townStates, data, guests);
            int townFaction = effectiveTown.Faction is { } fid ? data.FactionIndex(fid) : -1;

            if (playerIndex >= 0 && townFaction == playerIndex
                && effectiveTown.Type is not (TownType.NestMarker or TownType.Null)
                && site.InstanceId.Length > 0 && townInstances.Add(site.InstanceId))
            {
                towns.Add(new FoliageTown(new Vector2(site.Position.X, site.Position.Z), outpostRange, Owned: true));
            }

            if (site.Buildings.Count == 0) continue;

            var stock = SwappedStock(data, site, effectiveTown, hasReplacement, save, townStates, states, playerIndex,
                list => HomesIn(data, site, effectiveTown, townFaction, list, PlayerOwned(data, list, states, playerIndex), guests, playerIndex));
            var swapped = SwappedKeys(site, stock, placements);
            var buildings = WithSavedFurniture(stock?.Standing ?? site.BootedBuildings(), states, swapped);
            var relaid = CollectSaveLayouts(data, buildings, states, savedZones, resident, playerIndex);
            var ruins = CollectSaveRuins(data, buildings, states, playerIndex, playerId);
            if (furnished)
                ApplyReplacementRuins(data, site, effectiveTown, townFaction, buildings, states, guests, playerIndex, playerId, relaid, ruins);

            EmitSiteOverlays(data, levels, townFaction, playerIndex, playerId, buildings, states, relaid, ruins, swapped, buildCache, functions,
                placements);
        }
    }

    /// <summary>
    /// The buildings of a town whose faction swapped them (<see cref="FixtureRegistry.SwapsFromSave"/>), and the saved states of others in their
    /// places left out of <paramref name="states"/>; null for a town that has the boot's.
    /// </summary>
    static TownStock? SwappedStock(PopulationData data, TownSite site, TownData town, bool replaced, SaveGame save,
        Dictionary<string, FcsRecord> townStates, Dictionary<string, FcsRecord> states, int playerIndex, HousedTemplates homes)
    {
        if (data.Swaps is not { } swaps || !townStates.TryGetValue(site.InstanceId, out var state)) return null;

        bool unknown = !replaced && state.Strings.GetValueOrDefault("replacementTown") is { Length: > 0 };
        var unswapped = FixtureRegistry.UnswappedIn(save, state);
        if (unknown || !replaced && unswapped != UnswappedZones.None) return null;

        var booted = swaps.Booted(site.InstanceId, site.BootedBuildings());
        var stock = swaps.Loaded(site.ForSwaps with { Town = town }, booted, save.Zones, unswapped,
            b => IsPlayerSaved(data, b, states, playerIndex), homes);
        if (ReferenceEquals(stock, booted)) return null;

        foreach (var b in stock.Standing)
            if (TownSwaps.Outdated(b, save.Zones)) states.Remove(b.Key);

        return stock;
    }

    /// <summary>
    /// The keys of <paramref name="stock"/>'s buildings that are not the boot's or are furnished otherwise; those of the boot's that are gone go
    /// into <paramref name="placements"/> as placements of no building.
    /// </summary>
    static HashSet<string> SwappedKeys(TownSite site, TownStock? stock, Dictionary<string, BuildingPlacement> placements)
    {
        var swapped = new HashSet<string>(StringComparer.Ordinal);
        if (stock is null) return swapped;

        var booted = site.BootedBuildings().ToDictionary(b => b.Key, StringComparer.Ordinal);
        foreach (var b in stock.Standing)
            if (booted.GetValueOrDefault(b.Key)?.BuildingId != b.BuildingId || b.Resolved?.Placement.FurnitureOwner is not null) swapped.Add(b.Key);

        foreach (var (key, b) in stock.Gone)
            if (booted.ContainsKey(key) && new RuinedBuilding(b, false) { Gone = true }.Shown() is { } nothing) placements[key] = nothing;

        return swapped;
    }

    /// <summary>
    /// <paramref name="buildings"/> with the furniture owners their saved states name (<see cref="FixtureRegistry.FurnitureOwnerKey"/>), matching
    /// <see cref="FixtureRegistry.LayoutsFromSave"/>; their keys join <paramref name="swapped"/>.
    /// </summary>
    static List<TownBuilding> WithSavedFurniture(IReadOnlyList<TownBuilding> buildings, Dictionary<string, FcsRecord> states,
        HashSet<string> swapped) =>
        buildings
            .Select(b =>
            {
                if (b.Resolved is not { } resolved) return b;

                string? owner = states.GetValueOrDefault(b.Key)?.Strings.GetValueOrDefault(FixtureRegistry.FurnitureOwnerKey);
                if (owner is not { Length: > 0 }) return b;

                swapped.Add(b.Key);
                return b with { Resolved = resolved with { Placement = resolved.Placement with { FurnitureOwner = owner } } };
            })
            .ToList();

    /// <summary>
    /// Non-nest town states of <paramref name="save"/> by placement instance id (first wins, matching <c>SaveLoader.NewContext</c>).
    /// </summary>
    static Dictionary<string, FcsRecord> TownStates(SaveGame save)
    {
        var map = new Dictionary<string, FcsRecord>(StringComparer.Ordinal);
        foreach (var town in save.Towns)
            if (!town.IsNest && town.Instance.Length > 0) map.TryAdd(town.Instance, town.Record);

        return map;
    }

    /// <summary>
    /// Saved non-imported zones of <paramref name="save"/> (matching <c>SaveLoader.HasSavedBuildingState</c>).
    /// </summary>
    static HashSet<ZoneCoordinate> SavedZones(SaveGame save)
    {
        var set = new HashSet<ZoneCoordinate>();
        foreach (var (coord, zone) in save.Zones)
            if (zone.BuildingList?.Bools.ContainsKey("imported") != true) set.Add(coord);

        return set;
    }

    /// <summary>
    /// The save's effective <see cref="TownData"/> for <paramref name="site"/> (with its saved <c>replacementTown</c> and claim if any), whether it
    /// is replaced and whether its homes were furnished for new residents, reading its guest flag into <paramref name="guests"/>.
    /// </summary>
    static (TownData Town, bool Replaced, bool Furnished) EffectiveTown(
        TownSite site,
        Dictionary<string, FcsRecord> townStates,
        PopulationData data,
        GuestResidents guests)
    {
        if (site.InstanceId.Length == 0 || !townStates.TryGetValue(site.InstanceId, out var state)) return (site.Record, false, false);

        guests.Read(site.Index, state);
        var (town, replaced) = SavedVersion(site, state, data.Db);
        if (TownClaims.Read(state) is not { } held) return (town, replaced, replaced);

        bool known = held.Claim.Faction is { } id && data.FactionIndex(id) >= 0;
        return (held.Claim.Over(town, known), replaced, replaced || held.Furnished);
    }

    /// <summary>
    /// The version a town's saved state names (<c>replacementTown</c>), else its own record, and whether it is replaced.
    /// </summary>
    static (TownData Town, bool Replaced) SavedVersion(TownSite site, FcsRecord state, GameDatabase db)
    {
        if (state.Strings.GetValueOrDefault("replacementTown") is not { Length: > 0 } replacement) return (site.Record, false);
        if (db.Find(replacement) is not { Type: FcsRecordType.Town } record) return (site.Record, false);

        return (site.WithReplacement(TownData.From(record)), true);
    }

    /// <summary>
    /// Saved interior/exterior layout overrides for <paramref name="buildings"/>, matching <see cref="FixtureRegistry.LayoutsFromSave"/>.
    /// </summary>
    static Dictionary<string, (string Interior, string Exterior)> CollectSaveLayouts(
        PopulationData data,
        IReadOnlyList<TownBuilding> buildings,
        Dictionary<string, FcsRecord> states,
        HashSet<ZoneCoordinate> savedZones,
        FixtureRegistry.ResidentLayoutMap resident,
        int playerIndex)
    {
        var relaid = new Dictionary<string, (string Interior, string Exterior)>(StringComparer.Ordinal);
        if (data.Layouts is null) return relaid;

        foreach (var b in buildings)
        {
            if (b.Resolved is null || b.LevelState is null) continue;

            if (states.GetValueOrDefault(b.Key) is { } saved && saved.Strings.TryGetValue(ResidentRuins.InteriorKey, out string? interior))
                RecordRelay(relaid, b, EditedLayouts.Kept(b.LayoutName(exterior: false), interior),
                    EditedLayouts.Kept(b.LayoutName(exterior: true), saved.Strings.GetValueOrDefault(ResidentRuins.ExteriorKey, "")));
            else if (savedZones.Contains(b.Zone) && !IsPlayerSaved(data, b, states, playerIndex)
                && FixtureRegistry.TryResidentLayout(resident, b, out var fallback) && b.InteriorLayouts.Contains(fallback.Interior))
                RecordRelay(relaid, b, fallback.Interior, fallback.Exterior);
        }

        return relaid;
    }

    /// <summary>
    /// Saved ruin overrides for non-player <paramref name="buildings"/>, matching <see cref="FixtureRegistry.RuinsFromSave"/>.
    /// </summary>
    static Dictionary<string, bool> CollectSaveRuins(
        PopulationData data,
        IReadOnlyList<TownBuilding> buildings,
        Dictionary<string, FcsRecord> states,
        int playerIndex,
        string? playerId)
    {
        var ruins = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var b in buildings)
        {
            if (states.GetValueOrDefault(b.Key) is not { } saved || IsPlayerSaved(data, b, states, playerIndex)) continue;

            if (FixtureRegistry.HasRebuildSite(saved))
                ruins[b.Key] = FixtureRegistry.SavedDestroyed(b, saved, playerId);
            else if (!b.Destroyed && saved.Bools.GetValueOrDefault("destroyed") && !FixtureRegistry.SavedLevelRuin(b, saved))
                ruins[b.Key] = true;
            else if (FixtureRegistry.SavedStanding(data.Db, b, saved)
                     || b.Destroyed && saved.Bools.GetValueOrDefault(BuildingConditions.StoodKey))
                ruins[b.Key] = false;
        }

        return ruins;
    }

    /// <summary>
    /// The keys of the <paramref name="buildings"/> a human faction owns in the save.
    /// </summary>
    static HashSet<string> PlayerOwned(PopulationData data, IReadOnlyList<TownBuilding> buildings, Dictionary<string, FcsRecord> states,
        int playerIndex) =>
        buildings
            .Where(b => IsPlayerSaved(data, b, states, playerIndex))
            .Select(b => b.Key)
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// The templates the residents of <paramref name="town"/> are housed by in <paramref name="buildings"/>, by building key, matching
    /// <see cref="FixtureRegistry.HomesIn"/>.
    /// </summary>
    static Dictionary<string, SquadTemplate> HomesIn(PopulationData data, TownSite site, TownData town, int townFaction,
        IReadOnlyList<TownBuilding> buildings, HashSet<string> playerOwned, GuestResidents guests, int playerIndex)
    {
        var faction = townFaction >= 0 && townFaction < data.Factions.Count ? data.FactionRecord(townFaction) : null;
        string? playerId = data.PlayerFaction >= 0 && data.PlayerFaction < data.Factions.Count ? data.FactionRecord(data.PlayerFaction).Id : null;
        var admit = ResidentAdmit(townFaction, playerIndex, guests, site.Index, data);

        return ResidentRuins.HomeTemplates(data.Db, town, faction, buildings, playerId, playerOwned, admit);
    }

    /// <summary>
    /// Applies a replaced town's resident layout and ruin overrides into <paramref name="relaid"/> and <paramref name="ruins"/>, matching
    /// <see cref="FixtureRegistry.ApplyTownRuins"/>.
    /// </summary>
    static void ApplyReplacementRuins(
        PopulationData data,
        TownSite site,
        TownData effectiveTown,
        int townFaction,
        IReadOnlyList<TownBuilding> buildings,
        Dictionary<string, FcsRecord> states,
        GuestResidents guests,
        int playerIndex,
        string? playerId,
        Dictionary<string, (string Interior, string Exterior)> relaid,
        Dictionary<string, bool> ruins)
    {
        var playerOwned = PlayerOwned(data, buildings, states, playerIndex);
        var homes = HomesIn(data, site, effectiveTown, townFaction, buildings, playerOwned, guests, playerIndex);

        foreach (var b in buildings)
        {
            if (playerOwned.Contains(b.Key)) continue;

            bool inOwnZone = b.Zone == site.Zone;
            var saved = states.GetValueOrDefault(b.Key);
            if (saved is not null && BuildingConditions.SetByMod(saved)) continue;   // the mod's state holds (FixtureRegistry.ChangedSince)

            bool home = homes.TryGetValue(b.Key, out var template);
            if (inOwnZone && data.Layouts is not null && b.Resolved is not null && b.LevelState is not null
                && saved?.Strings.ContainsKey(ResidentRuins.InteriorKey) != true)
            {
                if (home)
                    RecordRelay(relaid, b, template!.LayoutInterior, template.LayoutExterior);
                else if (b.Furnished && !IsDestroyedNow(b, saved, ruins, playerId))
                    RecordRelay(relaid, b, b.LayoutName(exterior: false), b.LayoutName(exterior: true));
                else
                    RecordRelay(relaid, b, b.LevelLayouts.Interior, b.LevelLayouts.Exterior);
            }

            if (FixtureRegistry.HasRebuildSite(saved)) continue;   // left since the replacement (FixtureRegistry.ChangedSince)

            bool ruined = home && ResidentRuins.Ruins(data.Db, template!, b);
            if (inOwnZone) ruins[b.Key] = home ? ruined : b.LevelDestroyed;
            else if (ruined || home && saved is not null && !saved.Bools.GetValueOrDefault("destroyed", true)) ruins[b.Key] = ruined;
        }
    }

    /// <summary>
    /// Emits navmesh overlay placements for one town site's player properties, bought houses, ruins and relaid buildings.
    /// </summary>
    static void EmitSiteOverlays(
        PopulationData data,
        WorldLevelData? levels,
        int townFaction,
        int playerIndex,
        string? playerId,
        IReadOnlyList<TownBuilding> buildings,
        Dictionary<string, FcsRecord> states,
        Dictionary<string, (string Interior, string Exterior)> relaid,
        Dictionary<string, bool> ruins,
        HashSet<string> swapped,
        Dictionary<string, BuildingBuildData?> buildCache,
        Dictionary<string, GameRecord?> functions,
        Dictionary<string, BuildingPlacement> placements)
    {
        foreach (var b in buildings)
        {
            var saved = states.GetValueOrDefault(b.Key);
            bool hasRelay = relaid.TryGetValue(b.Key, out var layout);
            bool hasRuin = ruins.TryGetValue(b.Key, out bool ruinDestroyed);

            bool another = swapped.Contains(b.Key);
            if (TryEmitPlayerProperty(data, levels, townFaction, playerIndex, playerId, b, saved, another, hasRelay, layout, hasRuin, ruinDestroyed,
                    buildCache, functions, placements))
                continue;

            if (!hasRuin && !hasRelay && !another) continue;
            if (b.Resolved is not { } resolved) continue;

            var build = BuildDataOf(data.Db, resolved.Record.StringId, buildCache);
            if (!another && (build is null || build.PathMode == 0)) continue;

            bool savedDestroyed = FixtureRegistry.SavedDestroyed(b, saved, playerId);
            bool destroyed = hasRuin ? ruinDestroyed : savedDestroyed;
            bool listed = destroyed != b.Destroyed || hasRelay || destroyed != savedDestroyed || another;
            if (!listed) continue;

            var placement = ApplyLayout(resolved.Placement, hasRelay, layout);
            placements[b.Key] = placement with { DestroyedOverride = destroyed };
        }
    }

    /// <summary>
    /// Handles a player-owned town property (bought house or level construction site); returns true when <paramref name="b"/> is a player property
    /// (whether or not it emits a navmesh overlay).
    /// </summary>
    static bool TryEmitPlayerProperty(
        PopulationData data,
        WorldLevelData? levels,
        int townFaction,
        int playerIndex,
        string? playerId,
        TownBuilding b,
        FcsRecord? saved,
        bool another,
        bool hasRelay,
        (string Interior, string Exterior) layout,
        bool hasRuin,
        bool ruinDestroyed,
        Dictionary<string, BuildingBuildData?> buildCache,
        Dictionary<string, GameRecord?> functions,
        Dictionary<string, BuildingPlacement> placements)
    {
        int levelOwner = data.LevelOwnerOf(b, townFaction);
        int owner = SavedOwner(data, b, saved) ?? levelOwner;
        if (playerIndex < 0 || owner != playerIndex) return false;

        if (data.Db.Find(b.BuildingId) is not { } record || record.GetBool("is wall gate") || record.GetBool("links together")) return false;

        bool players = owner != levelOwner && owner == data.PlayerFaction;
        bool takenOver = owner == data.PlayerFaction && saved?.Bools.GetValueOrDefault(FixtureRegistry.TakenOverKey) == true;
        if (!takenOver && !FixtureRegistry.IsHouse(data.Db, record, functions)) return false;

        bool purchased = players && !takenOver;
        var build = BuildDataOf(data.Db, b.BuildingId, buildCache);
        if (build is null || build.PathMode == 0) return true;

        bool destroyed = hasRuin ? ruinDestroyed : FixtureRegistry.SavedDestroyed(b, saved, playerId);
        bool complete = SavedBool(saved, b.LevelState, "is complete", true);
        float progress = Math.Clamp(SavedFloat(saved, b.LevelState, "construction progress", build.Target), 0, build.Target);
        bool isSite = destroyed || !complete || progress < build.Target || b.Destroyed
            || FixtureRegistry.HasRebuildSite(saved);

        if (isSite)
        {
            var basePlacement = b.Resolved?.Placement ?? new BuildingPlacement(
                b.Zone, b.InstanceId, b.BuildingId, b.Position, SimRotation.AroundAxis(Vector3.UnitY, b.Yaw), b.LevelState?.StringId, b.Position.Y);
            var level = ApplyLayout(basePlacement, hasRelay, layout) with { WithoutInterior = purchased };
            if (!destroyed || !LevelDestroyed(levels, level))
                placements[b.Key] = level with { Key = b.Key, WorldY = b.Position.Y, DestroyedOverride = destroyed, PlayerOwned = true };
            return true;
        }

        // A bought house stands emptied; one taken over with other layouts or furniture than the level's is listed with them (FixtureRegistry.Ruins).
        if ((purchased || hasRelay || another) && b.Resolved is { } resolved)
        {
            var placement = ApplyLayout(resolved.Placement, hasRelay, layout);
            placements[b.Key] = placement with { DestroyedOverride = false, WithoutInterior = purchased };
        }

        return true;
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Records a layout relay in <paramref name="relaid"/> when the names differ from <paramref name="b"/>'s booted layout names.
    /// </summary>
    static void RecordRelay(
        Dictionary<string, (string Interior, string Exterior)> relaid,
        TownBuilding b,
        string interior,
        string exterior)
    {
        if (b.LayoutName(exterior: false) == interior && b.LayoutName(exterior: true) == exterior)
        {
            relaid.Remove(b.Key);
            return;
        }

        relaid[b.Key] = (interior, exterior);
    }

    /// <summary>
    /// Applies relaid interior/exterior layout names to <paramref name="placement"/> when <paramref name="hasRelay"/> is true.
    /// </summary>
    static BuildingPlacement ApplyLayout(BuildingPlacement placement, bool hasRelay, (string Interior, string Exterior) layout) =>
        hasRelay ? placement with { InteriorLayout = layout.Interior, ExteriorLayout = layout.Exterior } : placement;

    /// <summary>
    /// Cached <see cref="BuildingBuildData"/> lookup for a BUILDING record id.
    /// </summary>
    static BuildingBuildData? BuildDataOf(GameDatabase db, string recordId, Dictionary<string, BuildingBuildData?> cache)
    {
        if (cache.TryGetValue(recordId, out var data)) return data;

        return cache[recordId] = db.Find(recordId) is { Type: FcsRecordType.Building } record ? BuildingBuildData.From(record) : null;
    }

    /// <summary>
    /// Saved owner faction index of <paramref name="b"/> (matching <see cref="FixtureRegistry.SavedOwner"/>).
    /// </summary>
    static int? SavedOwner(PopulationData data, TownBuilding b, FcsRecord? saved)
    {
        if (saved?.Strings.GetValueOrDefault("owner faction ID") is not { Length: > 0 } id) return null;
        if (data.FactionIndex(id) is not (>= 0 and var faction)) return null;

        return faction != data.PlayerFaction && id == b.OwnerFactionId ? null : faction;
    }

    /// <summary>
    /// Whether <paramref name="b"/> is saved as owned by <paramref name="playerIndex"/> (matching <see cref="FixtureRegistry.IsPlayers"/> while
    /// unregistered).
    /// </summary>
    static bool IsPlayerSaved(PopulationData data, TownBuilding b, Dictionary<string, FcsRecord> states, int playerIndex) =>
        playerIndex >= 0
        && states.GetValueOrDefault(b.Key)?.Strings.GetValueOrDefault("owner faction ID") is { Length: > 0 } id
        && data.FactionIndex(id) == playerIndex;

    /// <summary>
    /// Resident admission predicate for <paramref name="site"/> (matching <see cref="PopulationData.ResidentAdmit"/>).
    /// </summary>
    static Predicate<SquadTemplate>? ResidentAdmit(int townFaction, int player, GuestResidents guests, int site, PopulationData data)
    {
        if (player < 0 || townFaction != player) return null;
        if (guests.ExcludedAt(site) is not { } excluded) return _ => false;

        return t => GuestResidents.Admits(t, excluded, player, data.FactionIndex);
    }

    /// <summary>
    /// Whether <paramref name="b"/> is currently ruined during read-only overlay evaluation.
    /// </summary>
    static bool IsDestroyedNow(TownBuilding b, FcsRecord? saved, Dictionary<string, bool> ruins, string? playerId) =>
        ruins.TryGetValue(b.Key, out bool ruined) ? ruined : FixtureRegistry.SavedDestroyed(b, saved, playerId);

    /// <summary>
    /// Whether the level data has <paramref name="placement"/> as a ruin (matching <c>TownChanges.LevelDestroyed</c>).
    /// </summary>
    static bool LevelDestroyed(WorldLevelData? levels, BuildingPlacement placement) =>
        levels is not null && placement.StateId is { } id && levels.Zones.TryGetValue(placement.StateZone ?? placement.Zone, out var zone)
        && zone.Find(id)?.GetBool("destroyed") == true;

    /// <summary>
    /// Reads a bool key from <paramref name="saved"/>, else <paramref name="levelState"/>, else <paramref name="fallback"/>.
    /// </summary>
    static bool SavedBool(FcsRecord? saved, GameRecord? levelState, string key, bool fallback) =>
        saved?.Bools.GetValueOrDefault(key, fallback) ?? levelState?.GetBool(key, fallback) ?? fallback;

    /// <summary>
    /// Reads a float key from <paramref name="saved"/>, else <paramref name="levelState"/>, else <paramref name="fallback"/>.
    /// </summary>
    static float SavedFloat(FcsRecord? saved, GameRecord? levelState, string key, float fallback) =>
        saved?.Floats.GetValueOrDefault(key, fallback) ?? levelState?.GetFloat(key, fallback) ?? fallback;

    #endregion
}
