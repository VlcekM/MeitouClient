using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Game.Building;
using Meitou.Game.Host.WorldSync;
using Meitou.Game.Rendering.Objects;
using Meitou.Localisation;
using Meitou.Simulation;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Population;

namespace Meitou.Game.Editor;

/// <summary>
/// The level editor's host side (docs/game/level-editor.md), opened from the F10 menu's Tools: every edit is merged into the running world's level
/// data as if a mod's zone file had been read at load (<see cref="WorldLevelData.ApplyEdit"/>), so a placed building is a level building for the
/// picking, the building panel, the interior and the lights, and a cleared one is gone from them; the renderer and the navmesh are told too (runtime
/// placements, hidden keys, zones built again). Save Mod writes the edits as zone files of Meitou's own mod (<see cref="Building.LevelEdits"/>).
/// </summary>
sealed class LevelEditorHost(GameHost host)
{
    /// <summary>
    /// What the level editor placed and cleared in this world's level data.
    /// </summary>
    internal readonly LevelEdits LevelEdits = new();
    /// <summary>
    /// The epoch of the world the edits belong to; on another world they are taken back out of the level data and dropped
    /// (<see cref="LevelEditsFollowWorld"/>).
    /// </summary>
    long _levelEditsWorld;
    /// <summary>
    /// The edits of the game save just loaded, until the host has met the new world.
    /// </summary>
    internal IReadOnlyDictionary<ZoneCoordinate, byte[]>? PendingLevelEdits;
    /// <summary>
    /// The editor's other files of the game save just loaded (<see cref="SaveGame.LevelEditorFiles"/>), until then too.
    /// </summary>
    internal IReadOnlyDictionary<string, byte[]>? PendingEditorFiles;
    /// <summary>
    /// The level data's buildings by key (for the level data and revision they were read from), to find one to clear.
    /// </summary>
    (WorldLevelData Levels, int Revision, Dictionary<string, BuildingPlacement> ByKey)? _levelPlacements;
    /// <summary>
    /// The level editor's moves (made on first use: they work on this host's edits).
    /// </summary>
    LevelEditorMoves? _moves;

    /// <summary>
    /// The level editor's moves of buildings (the Transform window's).
    /// </summary>
    internal LevelEditorMoves Moves => _moves ??= new(host, this);

    /// <summary>
    /// The level editor's "Fix stuff" (made on first use).
    /// </summary>
    LevelEditorFixes? _fixes;

    /// <summary>
    /// The level editor's "Fix stuff".
    /// </summary>
    internal LevelEditorFixes Fixes => _fixes ??= new(host, this);

    /// <summary>
    /// The mod the level editor saves into (made on first use).
    /// </summary>
    LevelEditorMod? _mod;

    /// <summary>
    /// The mod the level editor saves into.
    /// </summary>
    internal LevelEditorMod Mod => _mod ??= new(host, this);

    /// <summary>
    /// The level editor's Terrain Features (made on first use).
    /// </summary>
    LevelEditorFeatures? _features;

    /// <summary>
    /// The level editor's Terrain Features.
    /// </summary>
    internal LevelEditorFeatures Features => _features ??= new(host, this);

    /// <summary>
    /// The level editor's Terrain Fog (made on first use).
    /// </summary>
    LevelEditorFog? _fog;

    /// <summary>
    /// The level editor's Terrain Fog.
    /// </summary>
    internal LevelEditorFog Fog => _fog ??= new(host, this);

    /// <summary>
    /// The level editor's Town Placement (made on first use).
    /// </summary>
    LevelEditorTowns? _towns;

    /// <summary>
    /// The level editor's Town Placement.
    /// </summary>
    internal LevelEditorTowns Towns => _towns ??= new(host, this);

    /// <summary>
    /// The level editor's building layouts (made on first use).
    /// </summary>
    LevelEditorLayouts? _layouts;

    /// <summary>
    /// The level editor's building layouts.
    /// </summary>
    internal LevelEditorLayouts Layouts => _layouts ??= new(host, this);

    /// <summary>
    /// The level editor's Navmesh Tools (made on first use).
    /// </summary>
    LevelEditorRoads? _roads;

    /// <summary>
    /// The level editor's Navmesh Tools (sector rebuild, roads and foliage removal).
    /// </summary>
    internal LevelEditorRoads Roads => _roads ??= new(host, this);

    /// <summary>
    /// The population data of the next world: the game's with the towns, roads and layouts of the save it is loaded from (null: a new game) and those
    /// Save Mod wrote. The running world keeps its own.
    /// </summary>
    internal PopulationData ForNextWorld(PopulationData data, SaveGame? save)
    {
        var files = FilesOf(save?.LevelEditorFiles);
        return Layouts.ForNextWorld(Roads.ForNextWorld(Towns.ForNextWorld(data, files), files), ZonesOf(save?.LevelEdits), files);
    }

    /// <summary>
    /// The zone files whose edits a world loaded from <paramref name="save"/> (null: none) starts with: those Save Mod wrote into an active mod since
    /// the game started, then the save's own.
    /// </summary>
    List<KeyValuePair<ZoneCoordinate, byte[]>> ZonesOf(IReadOnlyDictionary<ZoneCoordinate, byte[]>? save) =>
        [.. Mod.SavedZones, .. save ?? new Dictionary<ZoneCoordinate, byte[]>()];

    /// <summary>
    /// The editor's other files a world loaded from <paramref name="save"/> (null: none) starts with: the save's, and when it has no towns and roads
    /// those Save Mod wrote into an active mod since the game started.
    /// </summary>
    IReadOnlyDictionary<string, byte[]>? FilesOf(IReadOnlyDictionary<string, byte[]>? save)
    {
        if (Mod.SavedLevelFile is not { } saved || save?.ContainsKey(LevelEditorTowns.FileName) == true) return save;

        return new Dictionary<string, byte[]>(save ?? new Dictionary<string, byte[]>(), StringComparer.Ordinal) { [LevelEditorTowns.FileName] = saved };
    }

    /// <summary>
    /// Opens the level editor's top bar from the F10 menu's Tools, closing the menu. On a server replica, only admins
    /// (<see cref="Host.ClientSession.MayCheat"/>) may open it.
    /// </summary>
    internal void OpenLevelEditor()
    {
        if (host.Replica is not null && !host.Session.MayCheat)
        {
            host.Player.Notice(Host.Replica.ReplicaRefusals.HostOnly(), true);
            return;
        }

        host.Player.LevelEditorPanel.LevelHost ??= MakeLevelEditorServices();
        host.DebugMenu.DebugMenuOpen = false;
        host.Player.LevelEditorPanel.OpenLevelEditor();
    }

    /// <summary>
    /// First-time Shift+F12 notice explaining where to open the level editor (<paramref name="debugMenuKey"/> -&gt; Tools) and recommending the
    /// Meitou UI for player-built buildings; dismissed with Enter or Ok. Returns <see langword="true"/> when shown.
    /// </summary>
    internal bool ShowShiftF12Hint(string debugMenuKey)
    {
        if (host.Config.LevelEditorShortcutHintSeen || !host.Player.UiVisible || host.Player.TitleOpen || host.Player.ModalOpen)
            return false;

        host.Config.LevelEditorShortcutHintSeen = true;
        host.Config.Save();

        string text = Loc.Tr(
            "The level editor is now in {1} -> Tools -> Level editor.\n\n"
            + "For player-built buildings, try using the Meitou UI first for the 3D move/rotate gizmo in Buildings mode, "
            + "or click any building with the editor bar open for the Transform window.\n\n"
            + "Press Enter to close.",
            debugMenuKey);
        host.Player.PlainMessageBox(Loc.Mark("Level editor"), text, large: true);
        host.Player.UpdateMenuPause();
        return true;
    }

    /// <summary>
    /// The services the level editor's bar runs on: placing, the edits so far, clearing, the cleared test and the save, all on this world's edits.
    /// </summary>
    internal LevelEditorServices MakeLevelEditorServices() => new()
    {
        ModName = LevelEdits.ModName,
        ChosenMod = () => Mod.Name,
        ModNames = () => Mod.Names,
        ChooseMod = Mod.Choose,
        Place = LevelPlace,
        Added = () =>
        {
            LevelEditsFollowWorld();
            return LevelEdits.Added;
        },
        Clear = key => LevelClear(key),
        ClearPlayerBuilding = LevelClearPlayerBuilding,
        IsCleared = key => _levelEditsWorld == host.Session.Epoch && LevelEdits.IsCleared(key),
        Save = Mod.Save,
        Fix = host.Replica is null ? Fixes.Run : null,
        Inspect = InspectObject,
        Move = MoveObject,
        PlaceRecord = (_, record, at) => Features.Place(record, at),
        RecordParts = Features.Parts,
        PickFeature = Features.Pick,
        CopyFeature = Features.Copy,
        DeleteFeature = Features.Delete,
        FeatureScale = Features.ScaleOf,
        MoveFeature = (key, pos, rot, scale) => Features.Move(key, pos, rot, scale),
        FeatureOf = Features.SnapshotOf,
        RestoreFeature = Features.PlaceExact,
        DuplicateFeature = Features.Duplicate,
        FeatureOutline = Features.OutlineOf,
        PreviewBuilding = (key, to) => host.Replica is null ? Moves.PreviewParts(key, to) : null,
        ParentRotation = ParentRotationOf,
        Fog = Fog,
        Towns = host.Replica is null ? Towns : null,
        Layouts = host.Replica is null ? Layouts : null,
        Roads = host.Replica is null ? Roads : null,
        Revert = key => LevelEditorFeatures.IsFeature(key) ? Features.Revert(key) : host.Replica is null ? Moves.Revert(key) : null,
        Ground = (x, z) => host.ActiveGround(x, z),
    };

    /// <summary>
    /// The world rotation of a level building matching <paramref name="parentId"/> near <paramref name="near"/> (for <c>PARENT</c> axis mode on
    /// furniture inside purchased or town buildings); null when none matches.
    /// </summary>
    System.Numerics.Quaternion? ParentRotationOf(string parentId, System.Numerics.Vector3 near)
    {
        if (host.Scene.Objects is not { } objects) return null;

        var byKey = LevelBuildingsByKey(objects);
        if (byKey.TryGetValue(parentId, out var direct)) return direct.Rotation;

        return byKey.Values.Where(b => b.InstanceId == parentId).MinBy(b => ConstructionSystem.DistanceXz(b.Position, near))?.Rotation;
    }

    /// <summary>
    /// A building, map feature or fog handle for the Transform window; null when there is none.
    /// </summary>
    LevelTransform? InspectObject(string key)
    {
        if (LevelEditorFeatures.IsFeature(key)) return Features.Inspect(key);
        if (LevelEditorFog.IsFog(key)) return Fog.Inspect();
        if (host.Replica is not null) return null;
        if (LevelEditorLayouts.IsPiece(key)) return Layouts.Inspect(key);

        return Moves.Inspect(key);
    }

    /// <summary>
    /// Stands a building, map feature or fog handle elsewhere for the Transform window; its key afterwards, null when there is none.
    /// </summary>
    string? MoveObject(string key, System.Numerics.Vector3 position, System.Numerics.Quaternion rotation)
    {
        if (LevelEditorFeatures.IsFeature(key)) return Features.Move(key, position, rotation);
        if (LevelEditorFog.IsFog(key)) return Fog.Move(position, rotation) ? key : null;
        if (host.Replica is not null) return null;
        if (LevelEditorLayouts.IsPiece(key)) return Layouts.Move(key, position, rotation) ? key : null;

        return Moves.Move(key, position, rotation);
    }

    /// <summary>
    /// A loaded save or a new game replaces the world: the edits of the old one are taken out of the level data, the renderer, the navmesh and the
    /// town lists again (their runtime placements go with <see cref="BuildingSync.ForgetBuildings"/>). Run by <see
    /// cref="BuildingSync.UpdateBuildings"/> as soon as the world is another, and by every editor action; then <see cref="ReplayPending"/> puts
    /// back those saved into an active mod and the loaded save's own.
    /// </summary>
    internal void LevelEditsFollowWorld()
    {
        if (_levelEditsWorld == host.Session.Epoch) return;
        _levelEditsWorld = host.Session.Epoch;
        host.Player.LevelEditorPanel.WorldReplaced();

        Mod.WorldReplaced(savesOwnTowns: PendingEditorFiles?.ContainsKey(LevelEditorTowns.FileName) == true);

        // First of all: the buildings put back below go to the towns the new world has. A server's world comes with its own edits.
        bool local = host.Replica is null;
        var files = local ? FilesOf(PendingEditorFiles) : null;
        var levelFile = files?.GetValueOrDefault(LevelEditorTowns.FileName);
        Towns.FollowWorld(levelFile);
        Roads.FollowWorld(levelFile);

        // Then the layouts, whose names the buildings put back below are laid out by.
        Layouts.FollowWorld(local ? ZonesOf(PendingLevelEdits) : [], files?.GetValueOrDefault(LevelEditorLayouts.FileName));

        // The level data (and the town lists of the shared population data) outlive the world: take the edits back out of them.
        if (host.Scene.Objects is { } objects)
        {
            var townBuilder = MakeTownBuilder(objects);
            foreach (var added in LevelEdits.Added)
            {
                objects.Levels.ApplyEdit(added.Zone, LevelEdits.ClearedFile(added), LevelEdits.ModName);
                host.Nav?.LevelChanged(added.Position);
                host.ActiveLamps?.RemoveRuntime(added.InstanceId);
                host.ActiveEffects?.RemoveBuildingEffects(added.InstanceId);
                host.Session.Enqueue(new DebugClearBuilding(added.Key) { Tick = host.Session.CommandTick });
            }
            foreach (var cleared in LevelEdits.Cleared)
            {
                objects.Levels.ApplyEdit(cleared.Zone, LevelEdits.RestoredFile(cleared), LevelEdits.ModName);
                host.Nav?.LevelChanged(cleared.Position);
                host.ActiveLamps?.RemoveRuntime(cleared.InstanceId);   // the world's own lamps of it shine again
                TownPlaced(townBuilder, cleared);
            }
            Moves.Forget(objects, townBuilder);
            Fixes.Forget(objects);
        }
        Features.ClearKeys();
        Fog.ClearHandle();
        foreach (var cleared in LevelEdits.Cleared) host.ObjectSpace?.SetCleared(cleared, false);
        LevelEdits.Forget();
    }

    /// <summary>
    /// The builder of town buildings from placements (the boot pass's own), null without the population or the database.
    /// </summary>
    internal TownBuildingBuilder? MakeTownBuilder(WorldObjects objects) =>
        host.PopData is null || host.Scene.Database is not { } database ? null
            : new TownBuildingBuilder(database, objects.Levels, objects.Layouts, (x, z) => host.ActiveGround((float)x, (float)z));

    /// <summary>
    /// The edits a game save holds (<see cref="SaveGame.LevelEdits"/>) or Save Mod wrote (<paramref name="source"/> names it in the log), applied to
    /// the world just loaded as the live edits were: called once the host has met the new world (<see cref="ReplayPending"/>). Placed buildings join
    /// the level data, the renderer, the navmesh, the lights and the town simulation as a placement does, cleared ones are cleared as a click does;
    /// both go among <see cref="LevelEdits"/> again, so the next save and Save Mod hold them. A building the level data has already (the mod written
    /// by Save Mod is active) is a level building like any other: only a move of it is noted.
    /// </summary>
    internal void ReplayLevelEdits(IReadOnlyDictionary<ZoneCoordinate, byte[]> files, string source = "the save")
    {
        if (host.Scene.Objects is not { } objects || files.Count == 0) return;
        LevelEditsFollowWorld();
        var townBuilder = MakeTownBuilder(objects);
        int placed = 0, cleared = 0, moved = 0;
        foreach (var (zone, bytes) in files)
        {
            var (adds, clearKeys, moves) = LevelEdits.ReadEdits(zone, bytes);
            foreach (var placement in adds)
            {
                if (LevelBuildingsByKey(objects).TryGetValue(placement.Key, out var existing) && existing.BuildingId == placement.BuildingId)
                {
                    bool stays = existing.Position == placement.Position && existing.Rotation == placement.Rotation;
                    if (!stays && Moves.Replay(placement)) moved++;
                    continue;
                }

                LevelEdits.Restore(placement);
                ApplyPlaced(objects, placement,
                    host.BuildingSync.BuildData().TryGetValue(placement.BuildingId, out var data) ? data.PathMode : 2, townBuilder);
                placed++;
            }
            foreach (string key in clearKeys)
                if (LevelClear(key)) cleared++;
            foreach (var move in moves)
                if (Moves.Replay(move)) moved++;
            Fixes.Replay(objects, zone, bytes);
        }
        Console.WriteLine($"level     replayed {placed} placed, {cleared} cleared and {moved} moved buildings from {source}");
    }

    /// <summary>
    /// The edits Save Mod wrote into an active mod since the game started (a restart would read them) and those a loaded game save holds, the zones'
    /// and the other files', put back once the host has met the new world. Map feature and fog
    /// overrides are loaded by <c>SaveLoader</c> into <c>World</c> and synchronized through <c>BuildingSync</c>.
    /// </summary>
    internal void ReplayPending()
    {
        if (host.Replica is null) ReplayLevelEdits(Mod.SavedZones, "the saved mod");
        if (PendingLevelEdits is { Count: > 0 } edits) ReplayLevelEdits(edits);
        PendingLevelEdits = null;
        PendingEditorFiles = null;
    }

    /// <summary>
    /// Puts the session's edits into a game save being captured (the world they belong to is the one saved); a save of a session with none holds
    /// none. Preserves <c>features.dat</c> and <c>fogfeatures.dat</c> written from <c>World</c> by <c>SaveCapture</c>.
    /// </summary>
    internal void WriteLevelEdits(SaveGame game)
    {
        var savedFeatures = game.LevelEditorFiles.GetValueOrDefault(LevelEditorFeatures.FileName);
        var savedFog = game.LevelEditorFiles.GetValueOrDefault(LevelEditorFog.FileName);
        game.LevelEdits.Clear();
        game.LevelEditorFiles.Clear();
        if (savedFeatures is not null) game.LevelEditorFiles[LevelEditorFeatures.FileName] = savedFeatures;
        if (savedFog is not null) game.LevelEditorFiles[LevelEditorFog.FileName] = savedFog;
        if (_levelEditsWorld != host.Session.Epoch || host.Scene.Objects is not { } objects) return;

        if (savedFeatures is null && Features.Edited) game.LevelEditorFiles[LevelEditorFeatures.FileName] = Features.Snapshot();
        if (savedFog is null && Fog.Edited) game.LevelEditorFiles[LevelEditorFog.FileName] = Fog.Snapshot();
        if (Towns.Edited || Roads.Edited) game.LevelEditorFiles[LevelEditorTowns.FileName] = WriteLevelData(null);
        if (Layouts.Edits.HasWorking) game.LevelEditorFiles[LevelEditorLayouts.FileName] = Layouts.Edits.Write();
        if (LevelEdits.IsEmpty) return;

        foreach (var (zone, bytes) in LevelEdits.Snapshot(objects.Levels, RecordName, host.Scene.Database, layoutName: name => name))
            game.LevelEdits[zone] = bytes;
    }

    /// <summary>
    /// The name of a building's record, as its state holds it.
    /// </summary>
    internal string RecordName(string id) => host.Scene.Database?.Find(id)?.Name ?? id;

    /// <summary>
    /// Writes edited towns and roads together into one <c>leveldata.level</c> over <paramref name="earlier"/> (a mod's own; null: none).
    /// </summary>
    internal byte[] WriteLevelData(Data.Fcs.FcsFile? earlier) =>
        LevelTownEdits.WriteLevelData(earlier, host.SaveLevels!, (file, containers) =>
        {
            if (Towns.Edited) Towns.PutInto(file, containers);
            if (Roads.Edited) Roads.PutInto(file);
        });

    /// <summary>
    /// The level data's buildings by key (made again when the level data changed).
    /// </summary>
    internal Dictionary<string, BuildingPlacement> LevelBuildingsByKey(WorldObjects objects)
    {
        if (_levelPlacements?.Levels != objects.Levels || _levelPlacements?.Revision != objects.Levels.EditRevision)
            _levelPlacements = (objects.Levels, objects.Levels.EditRevision,
                objects.Levels.Buildings().GroupBy(b => b.Key, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal));
        return _levelPlacements.Value.ByKey;
    }

    /// <summary>
    /// The layout names the next LevelPlace gives its buildings (the place-building command's --interior / --exterior); null: the building's own.
    /// </summary>
    internal string? PlaceInterior, PlaceExterior;

    /// <summary>
    /// Places the confirmed ghosts: on a server replica, or when the editor's town-owned or ruin toggle is enabled, sends them via
    /// <see cref="DebugPlacePlayerBuildings"/>; otherwise, inside a player outpost or player-owned building they become completed player sites
    /// (matching original Kenshi's level editor, docs/game/level-editor.md), and elsewhere they are added as level buildings applied to the level
    /// data, world and static town.
    /// </summary>
    internal void LevelPlace(IReadOnlyList<QueuedGhost> ghosts)
    {
        if (ghosts.Count == 0) return;

        if (host.Player.LevelEditorPanel.Layout.EditedBuilding is { } edited)
        {
            Layouts.Add(edited, ghosts);
            return;
        }

        bool ruin = host.Player.LevelEditorPanel.PlaceAsRuin;
        bool townOwned = host.Player.LevelEditorPanel.PlaceTownOwned;
        bool checkPlayerOutpost = PlaceInterior is null && PlaceExterior is null;
        if (host.Replica is not null || (checkPlayerOutpost && (townOwned || ruin)))
        {
            PlaceAsSites(ghosts, ruin, townOwned);
            return;
        }

        if (host.Scene.Objects is not { } objects) return;

        LevelEditsFollowWorld();
        List<PlannedBuilding>? playerPlans = null;
        TownBuildingBuilder? townBuilder = null;
        foreach (var ghost in ghosts)
        {
            if (checkPlayerOutpost && IsPlayerOutpostTarget(ghost))
            {
                playerPlans ??= [];
                playerPlans.Add(MakePlannedBuilding(ghost, destroyed: false, townOwned: false));
                continue;
            }

            townBuilder ??= MakeTownBuilder(objects);
            Mod.CountUsedIds(objects.Levels, WorldLayout.ZoneOf(ghost.Position.X, ghost.Position.Z));
            var placement = LevelEdits.Add(ghost.Building.Id, ghost.Position, ghost.Rotation,
                host.ActiveGround(ghost.Position.X, ghost.Position.Z), objects.Levels, PlaceInterior, PlaceExterior, BuildingIdTaken);
            ApplyPlaced(objects, placement, ghost.Building.PathMode, townBuilder);
        }

        if (playerPlans is { Count: > 0 })
            host.Session.Enqueue(new DebugPlacePlayerBuildings(playerPlans) { Tick = host.Session.CommandTick });
    }

    /// <summary>
    /// Sends <paramref name="ghosts"/> via <see cref="DebugPlacePlayerBuildings"/> with the editor's ruin and town-owned toggles applied (ghosts
    /// targeting a player outpost or player-owned building remain player-owned).
    /// </summary>
    void PlaceAsSites(IReadOnlyList<QueuedGhost> ghosts, bool ruin, bool townOwned)
    {
        var plans = new List<PlannedBuilding>(ghosts.Count);
        foreach (var ghost in ghosts)
        {
            bool forTown = townOwned && !IsPlayerOutpostTarget(ghost);
            plans.Add(MakePlannedBuilding(ghost, ruin, forTown));
        }

        host.Session.Enqueue(new DebugPlacePlayerBuildings(plans) { Tick = host.Session.CommandTick });
    }

    /// <summary>
    /// Converts a confirmed <see cref="QueuedGhost"/> into a <see cref="PlannedBuilding"/> with the given ruin and town-owned flags.
    /// </summary>
    PlannedBuilding MakePlannedBuilding(QueuedGhost ghost, bool destroyed, bool townOwned) =>
        new(ghost.Building.Id, ghost.Position, ghost.Rotation, ghost.Floor, ghost.Parent,
            host.Player.Build.BoundsSizeOf(ghost.Building), ghost.Outside)
        {
            Destroyed = destroyed,
            TownOwned = townOwned,
        };

    /// <summary>
    /// Whether <paramref name="instanceId"/> is already used by a live building in the current world snapshot (such as a player site loaded from a
    /// save whose <c>&lt;n&gt;-zoneX.Z-INGAME</c> id is not in static level data).
    /// </summary>
    internal bool BuildingIdTaken(string instanceId)
    {
        foreach (var b in host.Session.CurrentSnapshot.Buildings)
            if (b.Id == instanceId) return true;
        return false;
    }

    /// <summary>
    /// Whether a level-editor ghost belongs to the player: parented inside a player-owned building (site, purchased town house, or player-faction
    /// level building), or standing outdoors inside a player outpost whose centre is closer than any containing non-nest static town (mirroring
    /// <see cref="ConstructionSystem"/>'s closest-containing-town rule on the host snapshot).
    /// </summary>
    bool IsPlayerOutpostTarget(QueuedGhost ghost)
    {
        var snapshot = host.Session.CurrentSnapshot;
        int playerFaction = snapshot.Viewer.Faction;
        if (playerFaction < 0) return false;

        if (ghost.Parent is { } parent)
            return IsPlayerOwnedParent(snapshot, playerFaction, parent, ghost.Position);

        float bestPlayerDist = float.MaxValue;
        foreach (var outpost in snapshot.Outposts)
        {
            float d = ConstructionSystem.DistanceXz(outpost.Position, ghost.Position);
            if (d <= outpost.Radius && d < bestPlayerDist) bestPlayerDist = d;
        }

        if (bestPlayerDist == float.MaxValue) return false;

        if (host.PopData?.Sites is { } sites)
        {
            foreach (var site in sites)
            {
                if (site.Town.Type is Data.Gameplay.TownType.Nest or Data.Gameplay.TownType.NestMarker) continue;
                float d = ConstructionSystem.DistanceXz(site.Position, ghost.Position);
                if (d <= site.Town.Radius && d < bestPlayerDist) return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Whether <paramref name="parent"/> names a building owned by the player's faction: a player-built site, a purchased town house (whose
    /// <see cref="WorldSnapshot.OwnedTownBuildings"/> entry is zone-qualified while the ghost names the bare instance id), or a level building whose
    /// owning faction is the player's.
    /// </summary>
    bool IsPlayerOwnedParent(WorldSnapshot snapshot, int playerFaction, string parent, System.Numerics.Vector3 near)
    {
        foreach (var b in snapshot.Buildings)
            if (b.Id == parent && b.Owner == playerFaction) return true;

        if (snapshot.OwnedTownBuildings.Contains(parent)) return true;

        var pop = host.PopData;
        if (pop?.NearestBuilding(parent, near)?.Building is not { } house)
            return snapshot.OwnedTownBuildings.Contains(BuildingKey.Of(WorldLayout.ZoneOf(near.X, near.Z), parent));

        if (snapshot.OwnedTownBuildings.Contains(house.Key)) return true;
        if (playerFaction < 0 || playerFaction >= pop.Factions.Count) return false;

        string player = pop.Factions[playerFaction].Id;
        if (house.OwnerFactionId is { } owner) return owner == player;

        var town = pop.Sites.First(s => s.Buildings.Any(b => b.Key == house.Key));
        return pop.FactionOfSite(town.Index) is >= 0 and var f && f < pop.Factions.Count && pop.Factions[f].Id == player;
    }

    /// <summary>
    /// Clears a non-level building site right-clicked in the level editor (any non-level site when <see cref="Host.ClientSession.MayCheat"/> is
    /// true, including town-built and other factions' sites; otherwise only the player faction's own); false if no matching site exists.
    /// </summary>
    internal bool LevelClearPlayerBuilding(string siteId)
    {
        var snapshot = host.Session.CurrentSnapshot;
        int playerFaction = snapshot.Viewer.Faction;
        bool mayCheat = host.Session.MayCheat;
        BuildingSnapshot? target = null;
        foreach (var b in snapshot.Buildings)
        {
            if (b.Id == siteId)
            {
                target = b;
                break;
            }
        }

        if (target is null || target.LevelPlacement is not null) return false;
        if (!mayCheat && target.Owner != playerFaction) return false;

        host.Session.Enqueue(new DebugRemovePlayerBuilding(target.Id) { Tick = host.Session.CommandTick });
        return true;
    }

    /// <summary>
    /// A placement (made in the session, or read from a game save) into the level data, the renderer, the navmesh, the lights and the town
    /// simulation.
    /// </summary>
    internal void ApplyPlaced(WorldObjects objects, BuildingPlacement placement, int pathMode, TownBuildingBuilder? townBuilder)
    {
        objects.Levels.ApplyEdit(placement.Zone,
            LevelEdits.PlacedFile(placement, host.Scene.Database?.Find(placement.BuildingId)?.Name ?? placement.BuildingId, host.Scene.Database),
            LevelEdits.ModName);
        host.ObjectSpace?.AddRuntime(placement);
        if (pathMode != 0) host.Nav?.AddRuntimeBuilding(placement);
        else host.Nav?.LevelChanged(placement.Position);
        LightPlaced(objects, placement);
        TownPlaced(townBuilder, placement);
    }

    /// <summary>
    /// The simulation side of a placed building: made a <see cref="TownBuilding"/> as the boot pass makes every level building and handed to the
    /// simulation, which adds it to its town's list and registers its doors, beds, fixtures, item slots and sight like a loaded one's. A building no
    /// town takes is in no list, as a loaded one outside every town is not. A building the editor moved names its key before (<paramref
    /// name="movedFrom"/>): the simulation replaces that one with it, its containers keeping their contents, those of <paramref name="pieces"/> when its
    /// layouts changed. Returns whether a town took it.
    /// </summary>
    internal bool TownPlaced(TownBuildingBuilder? builder, BuildingPlacement placement, string? movedFrom = null,
        IReadOnlyDictionary<string, string>? pieces = null)
    {
        if (builder?.Build(placement) is not var (town, building)) return false;

        host.Session.Enqueue(new DebugPlaceBuilding(town, building) { Tick = host.Session.CommandTick, MovedFrom = movedFrom, Pieces = pieces });
        return true;
    }

    /// <summary>
    /// The lamps and effects of a placed building: the world's were read from the level files once at load, so a building made since adds its own
    /// (keyed by its instance id, which names its lights).
    /// </summary>
    internal void LightPlaced(WorldObjects objects, BuildingPlacement placement)
    {
        if (host.Scene.Database is not { } db
                || BuildingPlacements.Resolve(placement, db, objects.Levels,
                (x, z) => host.ActiveGround((float)x, (float)z)) is not { } resolved)
            return;
        host.ActiveLamps?.SetRuntime(placement.InstanceId, WorldLights.ForBuilding(db, objects.Levels, resolved, objects.Layouts));
        host.ActiveEffects?.SetBuildingEffects(placement.InstanceId, BuildingEffects.ForBuilding(db, objects.Levels, resolved, objects.Layouts));
    }

    /// <summary>
    /// Clears the building of a key (one placed here or of the level data) from the edits, its town (unless <paramref name="town"/> is false: a move
    /// takes it out there itself) and the world; false when there is none.
    /// </summary>
    internal bool LevelClear(string key, bool town = true)
    {
        if (host.Replica is not null || host.Scene.Objects is not { } objects) return false;
        LevelEditsFollowWorld();
        var placement = LevelEdits.Added.FirstOrDefault(p => p.Key == key);
        if (placement is null)
        {
            if (!LevelBuildingsByKey(objects).TryGetValue(key, out placement)) return false;
        }
        // A building moved in this session is cleared where the level data had it.
        if (Moves.TakeBack(objects, key) is { } before) placement = before;
        var result = LevelEdits.Clear(placement);
        // Out of its town's list and registries.
        if (town && result is not null) host.Session.Enqueue(new DebugClearBuilding(placement.Key) { Tick = host.Session.CommandTick });
        switch (result)
        {
            case true:
                // Placed in this session: it leaves the level data again (an entry with no target), the renderer and the navmesh.
                objects.Levels.ApplyEdit(placement.Zone, LevelEdits.ClearedFile(placement), LevelEdits.ModName);
                // The renderer's and the navmesh's runtime placements are named by the key.
                host.ObjectSpace?.RemoveRuntime(placement.Key);
                if (host.Nav is not null && host.Nav.Runtime.All().Any(p => p.Key == placement.Key)) host.Nav.RemoveRuntimeBuilding(placement.Key);
                else host.Nav?.LevelChanged(placement.Position);
                host.ActiveLamps?.RemoveRuntime(placement.InstanceId);
                host.ActiveEffects?.RemoveBuildingEffects(placement.InstanceId);
                return true;
            case false:
                // A level building: gone from the level data (the picking, the panel, the lights), hidden in the renderer, and the navmesh zones it
                // shaped are built again without it.
                objects.Levels.ApplyEdit(placement.Zone, LevelEdits.ClearedFile(placement), LevelEdits.ModName);
                host.ObjectSpace?.SetCleared(placement, true);
                host.Nav?.LevelChanged(placement.Position);
                host.ActiveLamps?.SetRuntime(placement.InstanceId, []);   // replaces the world's lamps of it with none
                return true;
            default:
                return false;
        }
    }
}
