using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Game.Building;
using Meitou.Game.Host.WorldSync;
using Meitou.Game.Rendering.Objects;
using Meitou.Simulation;
using Meitou.Simulation.Construction;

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
    /// The level data's buildings by key (for the level data and revision they were read from), to find one to clear.
    /// </summary>
    (WorldLevelData Levels, int Revision, Dictionary<string, BuildingPlacement> ByKey)? _levelPlacements;

    /// <summary>
    /// Opens the level editor's top bar from the F10 menu's Tools, closing the menu.
    /// </summary>
    internal void OpenLevelEditor()
    {
        if (host.Replica is not null)
        {
            host.Player.Notice(Host.Replica.ReplicaRefusals.HostOnly(), true);
            return;
        }

        host.DebugMenu.DebugMenuOpen = false;
        host.Player.LevelEditorPanel.OpenLevelEditor();
    }

    /// <summary>
    /// The services the level editor's bar runs on: placing, the edits so far, clearing, the cleared test and the save, all on this world's edits.
    /// </summary>
    internal LevelEditorServices MakeLevelEditorServices() => new()
    {
        ModName = LevelEdits.ModName,
        Place = LevelPlace,
        Added = () =>
        {
            LevelEditsFollowWorld();
            return LevelEdits.Added;
        },
        Clear = LevelClear,
        ClearPlayerBuilding = LevelClearPlayerBuilding,
        Move = LevelMove,
        IsCleared = key => _levelEditsWorld == host.Session.Epoch && LevelEdits.IsCleared(key),
        Save = LevelSave,
    };

    /// <summary>
    /// A loaded save or a new game replaces the world: the edits of the old one are taken out of the level data, the renderer, the navmesh and the
    /// town lists again (their runtime placements go with <see cref="BuildingSync.ForgetBuildings"/>). Run by <see
    /// cref="BuildingSync.UpdateBuildings"/> as soon as the world is another, and by every editor action; then <see cref="ReplayLevelEdits"/> puts
    /// back the loaded save's own.
    /// </summary>
    internal void LevelEditsFollowWorld()
    {
        if (_levelEditsWorld == host.Session.Epoch) return;
        _levelEditsWorld = host.Session.Epoch;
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
        }
        foreach (var cleared in LevelEdits.Cleared) host.ObjectSpace?.SetCleared(cleared, false);
        _loadedModKeys.Clear();
        LevelEdits.Forget();
    }

    /// <summary>
    /// Session-added keys that already existed in the loaded zone data (e.g. when the <see cref="LevelEdits.ModName"/> mod is active at load) and
    /// therefore render from the static zone rather than <see cref="Rendering.Objects.IObjectSpace.AddRuntime"/>.
    /// </summary>
    readonly HashSet<string> _loadedModKeys = new(StringComparer.Ordinal);

    /// <summary>
    /// The builder of town buildings from placements (the boot pass's own), null without the population or the database.
    /// </summary>
    TownBuildingBuilder? MakeTownBuilder(WorldObjects objects) =>
        host.PopData is null || host.Scene.Database is not { } database ? null
            : new TownBuildingBuilder(database, objects.Levels, objects.Layouts, (x, z) => host.ActiveGround((float)x, (float)z));

    /// <summary>
    /// The edits a game save holds (<see cref="SaveGame.LevelEdits"/>), applied to the world just loaded as the live edits were: Called once the host
    /// has met the new world (<see cref="BuildingSync.UpdateBuildings"/>). Placed buildings join the level data, the renderer, the navmesh, the
    /// lights and the town simulation as a placement does, cleared ones are cleared as a click does; both go among <see cref="LevelEdits"/> again, so
    /// the next save and Save Mod hold them. A building the level data has already (the mod written by Save Mod is active) is only noted.
    /// </summary>
    internal void ReplayLevelEdits(IReadOnlyDictionary<ZoneCoordinate, byte[]> files)
    {
        if (host.Scene.Objects is not { } objects || files.Count == 0) return;
        LevelEditsFollowWorld();
        var townBuilder = MakeTownBuilder(objects);
        int placed = 0, cleared = 0;
        foreach (var (zone, bytes) in files)
        {
            var (adds, clearKeys) = LevelEdits.ReadSnapshot(zone, bytes);
            foreach (var placement in adds)
            {
                bool known = LevelBuildingsByKey(objects).TryGetValue(placement.Key, out var existing) && existing.BuildingId == placement.BuildingId;
                LevelEdits.Restore(placement);
                if (known)
                    _loadedModKeys.Add(placement.Key);
                else
                    ApplyPlaced(objects, placement,
                        host.BuildingSync.BuildData().TryGetValue(placement.BuildingId, out var data) ? data.PathMode : 2, townBuilder);
                placed++;
            }
            foreach (string key in clearKeys)
                if (LevelClear(key)) cleared++;
        }
        Console.WriteLine($"level     replayed {placed} placed and {cleared} cleared buildings from the save");
    }

    /// <summary>
    /// Puts the session's edits into a game save being captured (the world they belong to is the one saved); a save of a session with none holds
    /// none.
    /// </summary>
    internal void WriteLevelEdits(SaveGame game)
    {
        game.LevelEdits.Clear();
        if (_levelEditsWorld != host.Session.Epoch || LevelEdits.IsEmpty || host.Scene.Objects is not { } objects) return;
        foreach (var (zone, bytes) in LevelEdits.Snapshot(objects.Levels, id => host.Scene.Database?.Find(id)?.Name ?? id))
            game.LevelEdits[zone] = bytes;
    }

    /// <summary>
    /// The level data's buildings by key (made again when the level data changed).
    /// </summary>
    Dictionary<string, BuildingPlacement> LevelBuildingsByKey(WorldObjects objects)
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
    /// Places the confirmed ghosts: inside a player outpost or player-owned building they become completed player sites (matching original Kenshi's
    /// level editor, docs/game/level-editor.md); elsewhere they are added as level buildings applied to the level data, world and static town.
    /// </summary>
    internal void LevelPlace(IReadOnlyList<QueuedGhost> ghosts)
    {
        if (host.Scene.Objects is not { } objects) return;
        LevelEditsFollowWorld();
        List<PlannedBuilding>? playerPlans = null;
        TownBuildingBuilder? townBuilder = null;
        bool checkPlayerOutpost = PlaceInterior is null && PlaceExterior is null;
        foreach (var ghost in ghosts)
        {
            if (checkPlayerOutpost && IsPlayerOutpostTarget(ghost))
            {
                playerPlans ??= [];
                playerPlans.Add(new PlannedBuilding(ghost.Building.Id, ghost.Position, ghost.Rotation, ghost.Floor, ghost.Parent,
                    host.Player.Build.BoundsSizeOf(ghost.Building), ghost.Outside));
                continue;
            }

            townBuilder ??= MakeTownBuilder(objects);
            var placement = LevelEdits.Add(ghost.Building.Id, ghost.Position, ghost.Rotation,
                host.ActiveGround(ghost.Position.X, ghost.Position.Z), objects.Levels, PlaceInterior, PlaceExterior);
            ApplyPlaced(objects, placement, ghost.Building.PathMode, townBuilder);
        }

        if (playerPlans is { Count: > 0 })
            host.Session.Enqueue(new DebugPlacePlayerBuildings(playerPlans) { Tick = host.Session.CommandTick });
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

        var zone = WorldLayout.ZoneOf(near.X, near.Z);
        if (snapshot.OwnedTownBuildings.Contains(parent) || snapshot.OwnedTownBuildings.Contains(BuildingKey.Of(zone, parent)))
            return true;

        if (host.PopData is not { } pop) return false;

        string playerFactionId = playerFaction < pop.Factions.Count ? pop.Factions[playerFaction].Id : "";
        string? nearestKey = null;
        string? nearestOwner = null;
        float bestDist = float.MaxValue;
        foreach (var site in pop.Sites)
        {
            string? townOwner = site.Index < pop.SiteFactions.Count && pop.SiteFactions[site.Index] is >= 0 and var f && f < pop.Factions.Count
                ? pop.Factions[f].Id : null;
            foreach (var b in site.Buildings)
            {
                if (b.InstanceId != parent) continue;
                float d = ConstructionSystem.DistanceXz(b.Position, near);
                if (d < bestDist)
                {
                    bestDist = d;
                    nearestKey = b.Key;
                    nearestOwner = b.OwnerFactionId ?? townOwner;
                }
            }
        }

        return nearestKey is not null
            && (snapshot.OwnedTownBuildings.Contains(nearestKey)
                || (playerFactionId.Length > 0 && nearestOwner == playerFactionId));
    }

    /// <summary>
    /// Clears a player-built site (non-level placement) right-clicked in the level editor; false if it is not a player-built site.
    /// </summary>
    internal bool LevelClearPlayerBuilding(string siteId)
    {
        int playerFaction = host.Session.CurrentSnapshot.Viewer.Faction;
        foreach (var b in host.Session.CurrentSnapshot.Buildings)
        {
            if (b.Id == siteId && b.LevelPlacement is null && b.Owner == playerFaction)
            {
                host.Session.Enqueue(new DebugRemovePlayerBuilding(siteId) { Tick = host.Session.CommandTick });
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// A placement (made in the session, or read from a game save) into the level data, the renderer, the navmesh, the lights and the town
    /// simulation.
    /// </summary>
    void ApplyPlaced(WorldObjects objects, BuildingPlacement placement, int pathMode, TownBuildingBuilder? townBuilder,
        string? replaceNavKey = null)
    {
        objects.Levels.ApplyEdit(placement.Zone,
            LevelEdits.PlacedFile(placement, host.Scene.Database?.Find(placement.BuildingId)?.Name ?? placement.BuildingId), LevelEdits.ModName);
        host.ObjectSpace?.AddRuntime(placement);
        if (pathMode != 0)
        {
            if (replaceNavKey is not null) host.Nav?.UpdateRuntimeBuildings([replaceNavKey], [placement]);
            else host.Nav?.AddRuntimeBuilding(placement);
        }
        else
        {
            if (replaceNavKey is not null) host.Nav?.RemoveRuntimeBuilding(replaceNavKey);
            host.Nav?.LevelChanged(placement.Position);
        }
        LightPlaced(objects, placement);
        TownPlaced(townBuilder, placement);
    }

    /// <summary>
    /// The simulation side of a placed building: made a <see cref="TownBuilding"/> as the boot pass makes every level building and handed to the
    /// simulation, which adds it to its town's list and registers its doors, beds, fixtures, item slots and sight like a loaded one's. A building no
    /// town takes is in no list, as a loaded one outside every town is not.
    /// </summary>
    void TownPlaced(TownBuildingBuilder? builder, BuildingPlacement placement)
    {
        if (builder?.Build(placement) is not var (town, building)) return;
        host.Session.Enqueue(new DebugPlaceBuilding(town, building) { Tick = host.Session.CommandTick });
    }

    /// <summary>
    /// The lamps and effects of a placed building: the world's were read from the level files once at load, so a building made since adds its own
    /// (keyed by its instance id, which names its lights).
    /// </summary>
    void LightPlaced(WorldObjects objects, BuildingPlacement placement)
    {
        if (host.Scene.Database is not { } db
                || BuildingPlacements.Resolve(placement, db, objects.Levels,
                (x, z) => host.ActiveGround((float)x, (float)z)) is not { } resolved)
            return;
        host.ActiveLamps?.SetRuntime(placement.InstanceId, WorldLights.ForBuilding(db, objects.Levels, resolved, objects.Layouts));
        host.ActiveEffects?.SetBuildingEffects(placement.InstanceId, BuildingEffects.ForBuilding(db, objects.Levels, resolved, objects.Layouts));
    }

    /// <summary>
    /// Removes a session-placed level building's lights, effects, and town simulation registration (and optionally its navmesh entry when not
    /// swapped atomically into a replacement).
    /// </summary>
    void TearDownPlaced(BuildingPlacement placement, bool removeNav)
    {
        if (removeNav)
        {
            if (host.Nav is not null && host.Nav.Runtime.Contains(placement.Key)) host.Nav.RemoveRuntimeBuilding(placement.Key);
            else host.Nav?.LevelChanged(placement.Position);
        }

        host.ActiveLamps?.RemoveRuntime(placement.InstanceId);
        host.ActiveEffects?.RemoveBuildingEffects(placement.InstanceId);
        host.Session.Enqueue(new DebugClearBuilding(placement.Key) { Tick = host.Session.CommandTick });
    }

    /// <summary>
    /// Relocates a level building placed in this session to <paramref name="position"/> (absolute height) and <paramref name="rotation"/>: removes
    /// its old level-data entry, renderer placement, navmesh entry, lights, effects and town registration, then re-applies it at the new transform.
    /// Returns the resulting placement key (null if <paramref name="key"/> is not a session-placed level building).
    /// </summary>
    internal string? LevelMove(string key, System.Numerics.Vector3 position, System.Numerics.Quaternion rotation)
    {
        if (host.Scene.Objects is not { } objects) return null;
        if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z)) return null;
        if (!float.IsFinite(rotation.X) || !float.IsFinite(rotation.Y) || !float.IsFinite(rotation.Z) || !float.IsFinite(rotation.W)) return null;
        LevelEditsFollowWorld();

        bool loadedFromMod = _loadedModKeys.Contains(key);
        var rot = rotation.LengthSquared() > 1e-6f ? System.Numerics.Quaternion.Normalize(rotation) : System.Numerics.Quaternion.Identity;
        if (LevelEdits.Move(key, position, rot, host.ActiveGround(position.X, position.Z), objects.Levels, out var previous,
                forceNewKey: loadedFromMod) is not { } moved || previous is null)
        {
            return null;
        }

        if (loadedFromMod) _loadedModKeys.Remove(key);

        if (loadedFromMod || moved.Zone != previous.Zone)
        {
            objects.Levels.ApplyEdit(previous.Zone, LevelEdits.ClearedFile(previous), LevelEdits.ModName);
            if (loadedFromMod)
            {
                host.ObjectSpace?.SetCleared(previous, true);
                host.ActiveLamps?.SetRuntime(previous.InstanceId, []);
            }
            else
            {
                host.ObjectSpace?.RemoveRuntime(previous.Key);
            }
        }

        bool hadRuntimeNav = host.Nav is not null && host.Nav.Runtime.Contains(previous.Key);
        TearDownPlaced(previous, removeNav: !hadRuntimeNav);
        if (loadedFromMod) host.ActiveLamps?.SetRuntime(previous.InstanceId, []);   // keep static-zone lamps silenced

        int pathMode = host.BuildingSync.BuildData().TryGetValue(moved.BuildingId, out var data) ? data.PathMode : 2;
        ApplyPlaced(objects, moved, pathMode, MakeTownBuilder(objects), replaceNavKey: hadRuntimeNav ? previous.Key : null);
        return moved.Key;
    }

    /// <summary>
    /// Clears the building of a key (one placed here or of the level data) from the edits, its town and the world; false when there is none.
    /// </summary>
    internal bool LevelClear(string key)
    {
        if (host.Scene.Objects is not { } objects) return false;
        LevelEditsFollowWorld();
        var placement = LevelEdits.Added.FirstOrDefault(p => p.Key == key);
        if (placement is null)
        {
            if (!LevelBuildingsByKey(objects).TryGetValue(key, out placement)) return false;
        }
        bool loadedFromMod = _loadedModKeys.Remove(placement.Key);
        var result = LevelEdits.Clear(placement);
        switch (result)
        {
            case true:
                // Placed in this session: it leaves the level data again (an entry with no target), the renderer and the navmesh.
                objects.Levels.ApplyEdit(placement.Zone, LevelEdits.ClearedFile(placement), LevelEdits.ModName);
                if (loadedFromMod) host.ObjectSpace?.SetCleared(placement, true);
                else host.ObjectSpace?.RemoveRuntime(placement.Key);
                TearDownPlaced(placement, removeNav: true);
                if (loadedFromMod) host.ActiveLamps?.SetRuntime(placement.InstanceId, []);
                return true;
            case false:
                // A level building: gone from the level data (the picking, the panel, the lights), hidden in the renderer, and the navmesh zones it
                // shaped are built again without it.
                objects.Levels.ApplyEdit(placement.Zone, LevelEdits.ClearedFile(placement), LevelEdits.ModName);
                host.ObjectSpace?.SetCleared(placement, true);
                host.Nav?.LevelChanged(placement.Position);
                host.ActiveLamps?.SetRuntime(placement.InstanceId, []);   // replaces the world's lamps of it with none
                host.Session.Enqueue(new DebugClearBuilding(placement.Key) { Tick = host.Session.CommandTick });
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Save Mod: the zone files go into <c>mods/&lt;LevelEdits.ModName&gt;/leveldata/</c>, a folder Meitou made (it carries <see
    /// cref="LevelEdits.MarkerFile"/>).
    /// </summary>
    string LevelSave()
    {
        if (host.Scene.Objects is not { } objects) return "Level editor: no level data loaded";
        LevelEditsFollowWorld();
        if (LevelEdits.IsEmpty) return "Level editor: nothing to save";
        string mod = Path.Combine(host.Install.ModsDirectory, LevelEdits.ModName);
        string marker = Path.Combine(mod, LevelEdits.MarkerFile);
        if (Directory.Exists(mod) && !File.Exists(marker))
            return $"Level editor: mods/{LevelEdits.ModName} exists and is not Meitou's; nothing saved";
        try
        {
            Directory.CreateDirectory(mod);
            if (!File.Exists(marker)) File.WriteAllText(marker,
                "Written by Meitou's level editor (docs/game/level-editor.md). Meitou only writes into this folder while this file is here.\n");
            // The mod's own game-data file, empty, so the launcher lists it and the game loads its leveldata/ once it is active.
            string data = Path.Combine(mod, LevelEdits.ModName + ".mod");
            if (!File.Exists(data))
                Data.Fcs.FcsWriter.WriteFile(new Data.Fcs.FcsFile { Author = "Meitou", Description = "Buildings placed with Meitou's level editor" },
                    data);
            var zones = LevelEdits.Save(Path.Combine(mod, "leveldata"), objects.Levels, id => host.Scene.Database?.Find(id)?.Name ?? id);
            Console.WriteLine($"level     saved {LevelEdits.Added.Count} placed and {LevelEdits.Cleared.Count} cleared buildings "
                + $"in {zones.Count} zones to {mod}");
            return $"Saved mod {LevelEdits.ModName}";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"Level editor: saving failed: {e.Message}";
        }
    }
}