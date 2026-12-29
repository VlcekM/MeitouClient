using System.Numerics;
using Meitou.Data.World;
using Meitou.Game.Building;
using Meitou.Game.Rendering.Objects;
using Meitou.Simulation;
using Meitou.Simulation.Construction;

namespace Meitou.Game.Editor;

/// <summary>
/// Where a level building stands and where it comes from, for the level editor's Transform window (docs/game/level-editor.md "Moving").
/// </summary>
/// <param name="Name">The building's name (its record's).</param>
/// <param name="BuildingId">Its BUILDING record's id.</param>
/// <param name="Position">Its world position (the height absolute).</param>
/// <param name="Rotation">Its rotation.</param>
/// <param name="State">The state line: where the building comes from relative to the editor's mod.</param>
/// <param name="CanRevert">Whether REVERT shows: a building of an earlier layer that the editor's mod or this session changed.</param>
public sealed record LevelTransform(string Name, string BuildingId, Vector3 Position, Quaternion Rotation, LevelObjectState State, bool CanRevert)
{
    /// <summary>
    /// The parent building's rotation when this object stands inside or mounted on another building; null when unparented.
    /// </summary>
    public Quaternion? ParentRotation { get; init; }

    /// <summary>
    /// The object's XYZ scale when scale editing is supported (map features); null otherwise.
    /// </summary>
    public Vector3? Scale { get; init; }

    /// <summary>
    /// The files that place the object in the world; null when no level file does (placed in this session, a layout's piece, a player's site).
    /// </summary>
    public LevelFileOrigin? Placement { get; init; }
}

/// <summary>
/// The Transform window's state line (the original's <c>TransformWindow</c>, docs/game/level-editor.md "Moving").
/// </summary>
public enum LevelObjectState
{
    /// <summary>
    /// Nothing to say: a building of an earlier layer that nothing here changed.
    /// </summary>
    None,

    /// <summary>
    /// Placed in this session.
    /// </summary>
    New,

    /// <summary>
    /// A later layer than the editor's mod changes it, so the editor's changes would be overridden.
    /// </summary>
    Locked,

    /// <summary>
    /// The editor's mod made it.
    /// </summary>
    Owned,

    /// <summary>
    /// The editor's mod changed it.
    /// </summary>
    Modified,

    /// <summary>
    /// Moved in this session.
    /// </summary>
    Changed,
}

/// <summary>
/// The level editor's moves (docs/game/level-editor.md "Moving"): a building moved within its zone keeps its instance id and state, as an entry of
/// the same id at the new transform over the level data; one moved into another zone is cleared there and placed anew in the new zone, as the
/// original gives it a new id there. Each move reaches the level data, the renderer, the navmesh, the lights and the town simulation (taken out of
/// its town and put back, the user's choice).
/// </summary>
sealed class LevelEditorMoves(GameHost host, LevelEditorHost editor)
{
    #region Inspecting

    /// <summary>
    /// How far a building's reference height (its stored height subtracted from where it stands) may lie from the ground under it and still be
    /// taken as standing on the ground rather than on a parent building; the ground the level data was stood on (the base heightmap's building
    /// ground) can lie up to ~16 units from the live terrain (docs/formats/zones.md "Placement height").
    /// </summary>
    const float OnGroundSlack = 20;

    /// <summary>
    /// Where the building of <paramref name="key"/> stands and where it comes from; null when there is none.
    /// </summary>
    internal LevelTransform? Inspect(string key)
    {
        if (host.Scene.Objects is not { } objects || Find(objects, key) is not { } placement) return null;

        var edits = editor.LevelEdits;
        string name = host.Scene.Database?.Find(placement.BuildingId)?.Name ?? placement.BuildingId;
        var world = WorldPosition(placement);
        var parentRotation = placement.ContainerId is { } parentKey && Find(objects, parentKey) is { } parent ? parent.Rotation : (Quaternion?)null;
        if (edits.IsAdded(key))
            return new(name, placement.BuildingId, world, placement.Rotation, LevelObjectState.New, false) { ParentRotation = parentRotation };

        var (state, modChanged, earlier, files) = Provenance(objects.Levels, placement);
        if (edits.IsMoved(key)) state = LevelObjectState.Changed;
        return new(name, placement.BuildingId, world, placement.Rotation, state, earlier && (modChanged || edits.IsMoved(key)))
        {
            ParentRotation = parentRotation,
            Placement = files,
        };
    }

    /// <summary>
    /// Last ghost preview built by <see cref="PreviewParts"/> (reused across drag frames while key, pose, ruined state and world revisions match).
    /// </summary>
    (string Key, Vector3 At, Quaternion Rot, bool Destroyed, long NestRevision, long BuildingsRevision, IReadOnlyList<PlacedMesh> Parts)?
        _previewCache;

    /// <summary>
    /// Local-space ghost preview parts of level building <paramref name="key"/>: includes its ruined state (when destroyed), its interior shell, its
    /// interior/exterior layout furniture (when intact and not emptied), any resident nest camp pieces and debris meshes, and any player-built
    /// furniture/turrets parented to it. Null when the building is gone.
    /// </summary>
    internal IReadOnlyList<PlacedMesh>? PreviewParts(string key, Vector3 to)
    {
        if (host.Scene.Objects is not { } objects || Find(objects, key) is not { } placement) return null;
        if (objects.Database.Find(placement.BuildingId) is not { } record) return null;

        var snapshot = host.Session.CurrentSnapshot;
        var state = placement.StateIn(objects.Levels);
        bool destroyed = host.TownChanges.ShownRuins.GetValueOrDefault(key)?.Destroyed
            ?? placement.DestroyedOverride ?? state?.GetBool("destroyed") ?? false;
        var at = WorldPosition(placement);
        if (_previewCache is { } cached && cached.Key == key && cached.At == at && cached.Rot == placement.Rotation
            && cached.Destroyed == destroyed
            && cached.NestRevision == snapshot.NestBuildingsRevision && cached.BuildingsRevision == snapshot.VisibleBuildingsRevision)
        {
            return cached.Parts;
        }

        var town = placement.Standalone ? null : objects.Towns.TownOf(state, placement.Position);
        Data.GameRecord? townMaterial;
        lock (objects.Towns) townMaterial = objects.Towns.MaterialOf(town);

        // Seed from the building's current position so the returned part list stays reference-stable during a drag (avoiding mesh re-streaming).
        var buildingState = new BuildingState(destroyed, townMaterial) { WithInterior = !destroyed, SeedPosition = at };
        var parts = WorldObjectLayout.Building(objects.Database, record, "ghost:" + placement.InstanceId, Vector3.Zero, Quaternion.Identity,
            buildingState);
        parts.RemoveAll(m => m.RenderHidden);

        if (!destroyed) AppendLayoutPreview(objects, placement, record, state, townMaterial, host.TownChanges.IsEmptied(key), parts);
        AppendAttachedPreview(objects, placement, snapshot, parts);

        _previewCache = (key, at, placement.Rotation, destroyed, snapshot.NestBuildingsRevision, snapshot.VisibleBuildingsRevision, parts);
        return parts;
    }

    /// <summary>
    /// Appends resident nest camp pieces/debris meshes and player-built sites parented to <paramref name="placement"/> in local building space.
    /// </summary>
    void AppendAttachedPreview(WorldObjects objects, BuildingPlacement placement, WorldSnapshot snapshot, List<PlacedMesh> parts)
    {
        string key = placement.Key;
        var parentPos = WorldPosition(placement);
        var invRot = Quaternion.Inverse(placement.Rotation.LengthSquared() > 1e-6f ? Quaternion.Normalize(placement.Rotation) : Quaternion.Identity);
        string keyTag = ":" + key + ":";

        foreach (var nest in snapshot.NestBuildings)
        {
            bool belongs = string.Equals(nest.Parent, key, StringComparison.Ordinal)
                || (nest.CampTown != Simulation.Locks.FixtureTown.None && nest.Id.Contains(keyTag, StringComparison.Ordinal));
            if (!belongs || objects.Database.Find(nest.Record) is not { } record) continue;

            AppendLocalBuilding(objects.Database, record, nest.Id, nest.Position, nest.Rotation, nest.Destroyed, parentPos, invRot, parts);
        }

        foreach (var mesh in snapshot.NestMeshes)
        {
            if (!string.Equals(mesh.Home, key, StringComparison.Ordinal) || objects.Database.Find(mesh.Record) is not { } record) continue;

            var localPos = Vector3.Transform(mesh.Position - parentPos, invRot);
            var localRot = Quaternion.Normalize(invRot * Quaternion.CreateFromAxisAngle(Vector3.UnitY, mesh.Yaw));
            if (WorldObjectLayout.Item(record, "ghost:nestmesh:" + mesh.Mesh, localPos, localRot, mesh.Mesh, mesh.Scale) is { } laid)
                parts.Add(laid);
        }

        AppendChildSitesPreview(objects.Database, host.PopData, placement, snapshot.Buildings, parentPos, invRot, parts);
    }

    /// <summary>
    /// Appends non-level sites parented to <paramref name="placement"/> (and transitively their children) in local building space.
    /// </summary>
    static void AppendChildSitesPreview(Data.GameDatabase db, Simulation.Population.PopulationData? data, BuildingPlacement placement,
        IReadOnlyList<BuildingSnapshot> buildings, Vector3 parentPos, Quaternion invRot, List<PlacedMesh> parts)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var frontier = new Queue<string>();
        foreach (var site in buildings)
        {
            if (site.LevelPlacement is not null || site.Hibernated || site.Stowed || site.Destroyed) continue;
            bool direct = string.Equals(site.Parent, placement.Key, StringComparison.Ordinal)
                || (string.Equals(site.Parent, placement.InstanceId, StringComparison.Ordinal)
                    && (data?.NearestBuilding(placement.InstanceId, site.Position)?.Building.Key ?? placement.Key) == placement.Key);
            if (!direct || !visited.Add(site.Id)) continue;

            if (db.Find(site.Record) is { } record)
                AppendLocalBuilding(db, record, site.Id, site.Position, site.Rotation, site.Destroyed, parentPos, invRot, parts);
            frontier.Enqueue(site.Id);
        }

        while (frontier.Count > 0)
        {
            string parentId = frontier.Dequeue();
            foreach (var child in buildings)
            {
                if (child.LevelPlacement is not null || child.Hibernated || child.Stowed || child.Destroyed) continue;
                if (!string.Equals(child.Parent, parentId, StringComparison.Ordinal) || !visited.Add(child.Id)) continue;

                if (db.Find(child.Record) is { } record)
                    AppendLocalBuilding(db, record, child.Id, child.Position, child.Rotation, child.Destroyed, parentPos, invRot, parts);
                frontier.Enqueue(child.Id);
            }
        }
    }

    /// <summary>
    /// Lays out one attached building in its host's local space and appends its visible meshes to <paramref name="parts"/>.
    /// </summary>
    static void AppendLocalBuilding(Data.GameDatabase db, Data.GameRecord record, string id, Vector3 worldPos, Quaternion worldRot,
        bool destroyed, Vector3 parentPos, Quaternion invParentRot, List<PlacedMesh> parts)
    {
        var localPos = Vector3.Transform(worldPos - parentPos, invParentRot);
        var rot = worldRot.LengthSquared() > 1e-6f ? Quaternion.Normalize(worldRot) : Quaternion.Identity;
        var localRot = Quaternion.Normalize(invParentRot * rot);
        var laid = WorldObjectLayout.Building(db, record, "ghost:" + id, localPos, localRot,
            new BuildingState(destroyed) { WithInterior = !destroyed });
        laid.RemoveAll(m => m.RenderHidden);
        parts.AddRange(laid);
    }

    /// <summary>
    /// Appends a level building's exterior and interior layout furniture in local building space to <paramref name="parts"/>.
    /// </summary>
    static void AppendLayoutPreview(WorldObjects objects, BuildingPlacement placement, Data.GameRecord record, Data.GameRecord? state,
        Data.GameRecord? townMaterial, bool emptied, List<PlacedMesh> parts)
    {
        foreach (bool exterior in (ReadOnlySpan<bool>)[true, false])
        {
            if (!exterior && (placement.WithoutInterior || emptied)) continue;
            if (placement.LayoutName(state, exterior) is not { Length: > 0 } layoutName) continue;
            if (objects.Layouts.Find(record, layoutName, exterior) is not { } layout) continue;

            foreach (var item in objects.Layouts.Items(layout, placement))
            {
                var (at, rot) = BuildingLayouts.Place(Vector3.Zero, Quaternion.Identity, item);
                var laid = WorldObjectLayout.Building(objects.Database, item.Building, $"ghost:{placement.InstanceId}/{item.InstanceId}", at, rot,
                    new BuildingState(false, townMaterial));
                laid.RemoveAll(m => m.RenderHidden);
                parts.AddRange(laid);
            }
        }
    }

    /// <summary>
    /// The building of <paramref name="key"/>: placed in this session, else the level data's as it stands now.
    /// </summary>
    internal BuildingPlacement? Find(WorldObjects objects, string key)
    {
        editor.LevelEditsFollowWorld();
        return editor.LevelEdits.Added.FirstOrDefault(p => p.Key == key)
            ?? (editor.LevelBuildingsByKey(objects).TryGetValue(key, out var placement) ? placement : null);
    }

    /// <summary>
    /// A placement's world position: its X and Z, and its absolute height (its stored height on the ground under it when none is known).
    /// </summary>
    internal Vector3 WorldPosition(BuildingPlacement p) =>
        new(p.Position.X, p.WorldY ?? p.Position.Y + host.ActiveGround(p.Position.X, p.Position.Z), p.Position.Z);

    /// <summary>
    /// The state of a level building relative to the editor's mod (the original compares the layer that made it and the last one that changed it
    /// with the active mod's): whether the editor's mod changed it, whether an earlier layer made it, and the files of the layers that place it (null
    /// when none lists it). The editor's mod is the layer of
    /// <see cref="LevelEditorMod.Name"/>, after every layer while it is not loaded.
    /// </summary>
    (LevelObjectState State, bool ModChanged, bool Earlier, LevelFileOrigin? Files) Provenance(WorldLevelData levels,
        BuildingPlacement placement)
    {
        int mod = levels.Layers.FindIndex(l => l.Name == editor.Mod.Name);
        if (mod < 0) mod = levels.Layers.Count;

        var entries = levels.LayerEntries(placement.Zone, placement.InstanceId);
        if (entries.Count == 0) return (LevelObjectState.None, false, false, null);

        int made = entries[0].Layer, last = entries[^1].Layer;
        bool modChanged = entries.Any(e => e.Layer == mod);
        var state = last > mod ? LevelObjectState.Locked
            : made == mod ? LevelObjectState.Owned
            : modChanged ? LevelObjectState.Modified
            : LevelObjectState.None;
        var files = entries.ConvertAll(e => levels.Layers[e.Layer].FileName);
        return (state, modChanged, made < mod, new LevelFileOrigin(files[0], files[1..]));
    }

    #endregion

    #region Moving

    /// <summary>
    /// Stands the building of <paramref name="key"/> at <paramref name="world"/> (absolute height) turned to <paramref name="rotation"/>; returns its
    /// key afterwards (another one when it moved into another zone), null when there is no such building.
    /// </summary>
    internal string? Move(string key, Vector3 world, Quaternion rotation)
    {
        if (!Finite(world) || !Finite(rotation) || rotation.LengthSquared() < 1e-6f) return null;
        if (host.Scene.Objects is not { } objects || Find(objects, key) is not { } before) return null;

        rotation = Quaternion.Normalize(rotation);

        var zone = WorldLayout.ZoneOf(world.X, world.Z);
        if (zone != before.Zone) return MoveAcrossZones(objects, before, world, rotation);

        var now = before with
        {
            Position = new Vector3(world.X, world.Y - ReferenceHeight(before, world), world.Z),
            Rotation = rotation,
            WorldY = world.Y,
        };
        if (editor.LevelEdits.IsAdded(key)) MoveAdded(objects, before, now);
        else MoveLevel(objects, before, now);
        return key;
    }

    /// <summary>
    /// Counts the height of the building of <paramref name="key"/> from the house it stands in, <paramref name="above"/> over
    /// <paramref name="houseY"/>, no longer from the ground ("Fix stuff" gave furniture its house).
    /// </summary>
    internal void StandInHouse(string key, float houseY, float above)
    {
        if (host.Scene.Objects is not { } objects || Find(objects, key) is not { } before) return;

        var now = before with { Position = before.Position with { Y = above }, WorldY = houseY + above };
        if (editor.LevelEdits.IsAdded(key)) MoveAdded(objects, before, now);
        else MoveLevel(objects, before, now);
    }

    /// <summary>
    /// Whether every component of <paramref name="v"/> is finite (a gizmo drag off the terrain gives none).
    /// </summary>
    static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    /// <summary>
    /// Whether every component of <paramref name="q"/> is finite.
    /// </summary>
    static bool Finite(Quaternion q) => float.IsFinite(q.X) && float.IsFinite(q.Y) && float.IsFinite(q.Z) && float.IsFinite(q.W);

    /// <summary>
    /// The height a building's stored height counts from at <paramref name="world"/>: the ground there when it stood on the ground, else the same
    /// reference as before (the building it is mounted on).
    /// </summary>
    float ReferenceHeight(BuildingPlacement before, Vector3 world)
    {
        float reference = WorldPosition(before).Y - before.Position.Y;
        bool onGround = MathF.Abs(reference - host.ActiveGround(before.Position.X, before.Position.Z)) <= OnGroundSlack;
        return onGround ? host.ActiveGround(world.X, world.Z) : reference;
    }

    /// <summary>
    /// A building placed in this session moved within its zone: its placement is replaced everywhere it went.
    /// </summary>
    void MoveAdded(WorldObjects objects, BuildingPlacement before, BuildingPlacement now)
    {
        editor.LevelEdits.Move(before, now);
        string name = host.Scene.Database?.Find(now.BuildingId)?.Name ?? now.BuildingId;
        objects.Levels.ApplyEdit(now.Zone, LevelEdits.PlacedFile(now, name, host.Scene.Database), LevelEdits.ModName);
        if (editor.LevelEdits.RepairOf(now.Key) is { } repair)
            objects.Levels.ApplyEdit(now.Zone, LevelEdits.StateFile(repair.StateId, repair.Now), LevelEdits.ModName);
        host.ObjectSpace?.AddRuntime(now);
        if (host.Nav is { } nav && nav.Runtime.All().Any(p => p.Key == now.Key)) nav.AddRuntimeBuilding(now);
        else NavChanged(before, now);

        Relocated(objects, now);
    }

    /// <summary>
    /// A level-data building moved within its zone: an entry of the same id at the new transform over the level data, stood at its new height; the
    /// renderer draws it from a runtime placement of the same key, which takes the level data's place.
    /// </summary>
    void MoveLevel(WorldObjects objects, BuildingPlacement before, BuildingPlacement now)
    {
        editor.LevelEdits.Move(before, now);
        ApplyLevel(objects, now);
        NavChanged(before, now);
        Relocated(objects, now);
    }

    /// <summary>
    /// Puts a level-data building's transform into the level data and the renderer.
    /// </summary>
    void ApplyLevel(WorldObjects objects, BuildingPlacement placement)
    {
        objects.Levels.ApplyEdit(placement.Zone, LevelEdits.MovedFile(placement), LevelEdits.ModName);
        objects.Levels.StandAt(placement.Key, placement.WorldY);
        host.ObjectSpace?.AddRuntime(placement);
    }

    /// <summary>
    /// The navmesh zones the building shaped before and shapes now are built again.
    /// </summary>
    void NavChanged(BuildingPlacement before, BuildingPlacement now)
    {
        host.Nav?.LevelChanged(before.Position);
        if (now.Position != before.Position) host.Nav?.LevelChanged(now.Position);
    }

    /// <summary>
    /// The lights and the town simulation of a building at its new transform: its lamps and effects made again there, and the building taken out of
    /// its town and put back (sleepers leave its beds, caged ones are let out, its containers keep their contents, the goods lying in its item slots
    /// go and the slots fill afresh; the user's choice over moving its fixtures in place). Its layouts can have changed too
    /// (<paramref name="pieces"/>, <see cref="DebugPlaceBuilding.Pieces"/>).
    /// </summary>
    internal void Relocated(WorldObjects objects, BuildingPlacement now, IReadOnlyDictionary<string, string>? pieces = null,
        TownBuildingBuilder? builder = null)
    {
        // The world's effects of a level building are named by its key (and its layout objects'), the editor's by its instance id.
        host.ActiveEffects?.RemovePlacementEffects(now.Key);
        editor.LightPlaced(objects, now);
        TownMoved(now, now.Key, builder ?? editor.MakeTownBuilder(objects), pieces);
    }

    /// <summary>
    /// The town simulation of a moved building: the building of <paramref name="movedFrom"/> replaced by <paramref name="now"/>, its containers'
    /// contents carried over; only taken out when no town takes it now.
    /// </summary>
    void TownMoved(BuildingPlacement now, string movedFrom, TownBuildingBuilder? builder, IReadOnlyDictionary<string, string>? pieces = null)
    {
        if (editor.TownPlaced(builder, now, movedFrom, pieces)) return;

        host.Session.Enqueue(new DebugClearBuilding(movedFrom) { Tick = host.Session.CommandTick, TakeSlotItems = true });
    }

    /// <summary>
    /// A building moved into another zone: cleared where it was and placed anew in the new zone (a new instance id there, as the original's;
    /// the same record and layouts), with the original's message. Returns the new key.
    /// </summary>
    string MoveAcrossZones(WorldObjects objects, BuildingPlacement before, Vector3 world, Quaternion rotation)
    {
        var (interior, exterior) = Layouts(objects.Levels, before);
        editor.LevelClear(before.Key, town: false);
        editor.Mod.CountUsedIds(objects.Levels, WorldLayout.ZoneOf(world.X, world.Z));

        var placement = editor.LevelEdits.Add(before.BuildingId, world, rotation, host.ActiveGround(world.X, world.Z), objects.Levels,
            interior, exterior, editor.BuildingIdTaken);
        int pathMode = host.BuildingSync.BuildData().TryGetValue(placement.BuildingId, out var data) ? data.PathMode : 2;
        editor.ApplyPlaced(objects, placement, pathMode, townBuilder: null);
        TownMoved(placement, before.Key, editor.MakeTownBuilder(objects));

        string name = host.Scene.Database?.Find(before.BuildingId)?.Name ?? before.BuildingId;
        host.Player.Notice($"Moved building {name} [{before.InstanceId}] to a zone {placement.Zone}");
        return placement.Key;
    }

    /// <summary>
    /// The interior and exterior layout names a building's state gives it (null for its record's own).
    /// </summary>
    static (string? Interior, string? Exterior) Layouts(WorldLevelData levels, BuildingPlacement placement)
    {
        if (placement.InteriorLayout is not null || placement.ExteriorLayout is not null) return (placement.InteriorLayout, placement.ExteriorLayout);

        var stateZone = placement.StateZone ?? placement.Zone;
        if (placement.StateId is not { } stateId || !levels.Zones.TryGetValue(stateZone, out var db) || db.Find(stateId) is not { } state)
            return (null, null);

        return (Named(state.Strings.GetValueOrDefault("interior layout name")), Named(state.Strings.GetValueOrDefault("exterior layout name")));

        static string? Named(string? name) => string.IsNullOrEmpty(name) ? null : name;
    }

    #endregion

    #region Reverting

    /// <summary>
    /// REVERT ("Clean any changes the active mod made to this object"): the building stands where the layers before the editor's mod put it; a move of
    /// this session is forgotten. Returns its key, null when there is no such building.
    /// </summary>
    internal string? Revert(string key)
    {
        if (host.Scene.Objects is not { } objects || Find(objects, key) is not { } now) return null;

        int mod = objects.Levels.Layers.FindIndex(l => l.Name == editor.Mod.Name);
        if (mod < 0) mod = objects.Levels.Layers.Count;
        var earlier = objects.Levels.LayerEntries(now.Zone, now.InstanceId).LastOrDefault(e => e.Layer < mod);
        if (earlier.Entry is not { IsRemoved: false } entry) return key;

        // Where the level data had it before this session (the session's move is forgotten): back there, nothing left to save. Else the editor's
        // mod moved it: a move to the earlier layers' transform, which Save Mod writes over the mod's entry.
        var before = editor.LevelEdits.Unmove(key);
        bool back = before is not null && before.Position == entry.Position && before.Rotation == entry.Rotation;
        var target = back ? before! : now with
        {
            Position = entry.Position,
            Rotation = entry.Rotation,
            WorldY = entry.Position.Y + ReferenceHeight(now, entry.Position),
        };
        if (!back) editor.LevelEdits.Move(before ?? now, target);

        ApplyLevel(objects, target);
        NavChanged(now, target);
        Relocated(objects, target);
        return key;
    }

    #endregion

    #region World change

    /// <summary>
    /// A world replaced: the session's moves are taken back out of the level data (which outlives the world), standing each building where it was
    /// before; the renderer's runtime placements go with the world.
    /// </summary>
    internal void Forget(WorldObjects objects, TownBuildingBuilder? townBuilder)
    {
        foreach (var (before, now) in editor.LevelEdits.MovedEntries)
        {
            StandBack(objects, before, now);
            WorldLightsBack(objects, before);
            host.Session.Enqueue(new DebugClearBuilding(now.Key) { Tick = host.Session.CommandTick });
            editor.TownPlaced(townBuilder, before);
        }
    }

    /// <summary>
    /// A moved building's lamps and effects back where the world read them at load: the editor's (named by its instance id) go, the world's lamps
    /// of it shine again, and its effects (named by its key, read once at startup and dropped by the move) are made again there.
    /// </summary>
    internal void WorldLightsBack(WorldObjects objects, BuildingPlacement before)
    {
        host.ActiveLamps?.RemoveRuntime(before.InstanceId);
        host.ActiveEffects?.RemoveBuildingEffects(before.InstanceId);
        if (host.ActiveEffects is not { } effects || host.Scene.Database is not { } db
                || BuildingPlacements.Resolve(before, db, objects.Levels, (x, z) => host.ActiveGround((float)x, (float)z)) is not { } resolved)
            return;

        foreach (var group in BuildingEffects.ForBuilding(db, objects.Levels, resolved, objects.Layouts).GroupBy(e => e.PlacementId))
            effects.SetBuildingEffects(group.Key, [.. group]);
    }

    /// <summary>
    /// A level building moved in this session that is being cleared: its move is forgotten and it stands where the level data had it, so it is
    /// cleared there (and comes back there when the world is replaced). Returns where it stood before, null when it was not moved.
    /// </summary>
    internal BuildingPlacement? TakeBack(WorldObjects objects, string key)
    {
        if (editor.LevelEdits.IsAdded(key) || editor.LevelEdits.Unmove(key) is not { } before) return null;

        var now = editor.LevelBuildingsByKey(objects).GetValueOrDefault(key) ?? before;
        StandBack(objects, before, now);
        host.ObjectSpace?.RemoveRuntime(key);
        WorldLightsBack(objects, before);
        return before;
    }

    /// <summary>
    /// The level data and the navmesh with a moved building back at <paramref name="before"/>.
    /// </summary>
    void StandBack(WorldObjects objects, BuildingPlacement before, BuildingPlacement now)
    {
        objects.Levels.ApplyEdit(before.Zone, LevelEdits.MovedFile(before), LevelEdits.ModName);
        objects.Levels.StandAt(before.Key, before.WorldY);
        NavChanged(now, before);
    }

    /// <summary>
    /// A move a game save holds (<see cref="LevelEdits.ReadEdits"/>), applied to the world just loaded as the live move was: the level building of
    /// its key stands at the saved transform, its height counted as the move counted it.
    /// </summary>
    internal bool Replay(BuildingPlacement saved)
    {
        if (host.Scene.Objects is not { } objects || Find(objects, saved.Key) is not { } before) return false;

        float reference = ReferenceHeight(before, saved.Position);
        var world = saved.Position with { Y = saved.Position.Y + reference };
        return Move(saved.Key, world, saved.Rotation) is not null;
    }

    #endregion
}
