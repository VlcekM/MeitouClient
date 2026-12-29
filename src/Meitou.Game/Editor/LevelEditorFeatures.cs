using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.World;
using Meitou.Game.Rendering.Objects;
using Meitou.Simulation.Ground;

namespace Meitou.Game.Editor;

/// <summary>
/// The level editor's Terrain Features (docs/game/level-editor.md "Terrain features"): map features (rocks, cliffs, wrecks: MAP_FEATURES records)
/// placed, picked, moved and deleted. The edits stand in the running game's one copy of the feature file (<see cref="MapFeatureFile.Shared"/>), so
/// the renderer, the camera's floors and the navmesh all take them; the changed zones are laid out and built again.
/// </summary>
sealed class LevelEditorFeatures(GameHost host, LevelEditorHost editor)
{
    #region Selected features

    /// <summary>
    /// What a feature's key starts with: the Transform window tells features from buildings by it.
    /// </summary>
    internal const string KeyPrefix = "feature:";

    /// <summary>
    /// The features that were given a key (placed or picked), with their zone: a placement has no id of its own in the file.
    /// </summary>
    readonly Dictionary<string, (ZoneCoordinate Zone, MapFeature Feature)> _keyed = new(StringComparer.Ordinal);

    /// <summary>
    /// The original unedited base-file zone and pose of each keyed feature (null for features placed in this session or unmatched in base data).
    /// </summary>
    readonly Dictionary<string, (ZoneCoordinate Zone, MapFeature Feature)?> _origins = new(StringComparer.Ordinal);

    /// <summary>
    /// The number the next key takes.
    /// </summary>
    int _nextKey;

    /// <summary>
    /// The running game's feature file.
    /// </summary>
    MapFeatureFile File => MapFeatureFile.Shared(host.Install);

    /// <summary>
    /// Whether <paramref name="key"/> names a map feature.
    /// </summary>
    internal static bool IsFeature(string key) => key.StartsWith(KeyPrefix, StringComparison.Ordinal);

    /// <summary>
    /// The key of a feature, the same for one that has a key already. When <paramref name="isNew"/> is false, resolves the feature's unedited base
    /// origin so REVERT and the state line (<c>CHANGED</c> vs <c>NEW</c>) work even across saves and multiplayer.
    /// </summary>
    string KeyOf(ZoneCoordinate zone, MapFeature feature, bool isNew = false)
    {
        foreach (var (known, at) in _keyed)
            if (ReferenceEquals(at.Feature, feature)) return known;

        string key = KeyPrefix + _nextKey++;
        _keyed[key] = (zone, feature);
        _origins[key] = isNew ? null : FindOriginal(zone, feature);
        return key;
    }

    /// <summary>
    /// Finds the original unedited base <c>features.dat</c> entry corresponding to <paramref name="feature"/> in <paramref name="zone"/> (exact
    /// match first, then same slot index with matching record id for previously edited features); null when newly placed.
    /// </summary>
    (ZoneCoordinate Zone, MapFeature Feature)? FindOriginal(ZoneCoordinate zone, MapFeature feature)
    {
        var original = File.OriginalIn(zone);
        foreach (var orig in original)
            if (ReferenceEquals(orig, feature) || orig == feature) return (zone, orig);

        var current = File.In(zone);
        int index = FindFeature(current, feature);
        if (index >= 0 && index < original.Count && original[index].StringId == feature.StringId)
            return (zone, original[index]);

        return null;
    }

    /// <summary>
    /// Minimum and maximum allowed per-axis scale for a map feature edited in the level editor.
    /// </summary>
    internal const float MinScale = 0.05f, MaxScale = 100f;

    /// <summary>
    /// Where the feature of <paramref name="key"/> stands, for the Transform window; null when it is gone. Base features show <c>CHANGED</c> and
    /// enable <c>REVERT</c> once moved, rotated or scaled; newly placed features show <c>NEW</c>.
    /// </summary>
    internal LevelTransform? Inspect(string key)
    {
        if (!_keyed.TryGetValue(key, out var at)) return null;

        var (zone, f) = at;
        string name = host.Scene.Database?.Find(f.StringId)?.Name ?? f.StringId;
        var origin = _origins.GetValueOrDefault(key);
        LevelObjectState state;
        bool canRevert;
        if (origin is null)
        {
            state = LevelObjectState.New;
            canRevert = false;
        }
        else
        {
            bool changed = zone != origin.Value.Zone || f != origin.Value.Feature;
            state = changed ? LevelObjectState.Changed : LevelObjectState.None;
            canRevert = changed;
        }

        return new(name, f.StringId, f.Position, f.Rotation, state, CanRevert: canRevert) { Scale = f.Scale };
    }

    /// <summary>
    /// The feature placement currently stored under <paramref name="key"/>; null when gone.
    /// </summary>
    internal MapFeature? SnapshotOf(string key) => _keyed.TryGetValue(key, out var at) ? at.Feature : null;

    /// <summary>
    /// Returns the renderer placement id (<c>"feature {zone} {index}"</c>) and unclipped floor for outlining the selected feature; null when gone.
    /// </summary>
    internal (string PlacementId, float Floor)? OutlineOf(string key)
    {
        if (!_keyed.TryGetValue(key, out var at)) return null;

        int index = FindFeature(File.In(at.Zone), at.Feature);
        return index >= 0 ? ($"feature {at.Zone} {index}", float.NegativeInfinity) : null;
    }

    #endregion

    #region Picking

    /// <summary>
    /// How near a ray passes a feature without collision to pick it (engine choice).
    /// </summary>
    const float BarePick = 15;

    /// <summary>
    /// The nearest feature of the loaded zones (or nearby zones on a server replica) the ray meets within <paramref name="reach"/>, by its
    /// collision; null for none.
    /// </summary>
    internal string? Pick((Vector3 Origin, Vector3 Direction) ray, float reach)
    {
        if (host.Scene.Objects is not { } objects) return null;

        (ZoneCoordinate Zone, MapFeature Feature)? best = null;
        IEnumerable<ZoneCoordinate> zones = host.LocalWorld?.LoadedZones ?? ZonesNear(ray.Origin);
        foreach (var zone in zones)
        {
            foreach (var feature in File.In(zone))
            {
                if (RayT(objects, ray, feature) is not { } t || t >= reach) continue;

                (reach, best) = (t, (zone, feature));
            }
        }

        return best is { } hit ? KeyOf(hit.Zone, hit.Feature) : null;
    }

    /// <summary>
    /// The 5×5 grid of in-bounds zones round <paramref name="origin"/> (covering <c>FeatureReach</c> on a replica without a local world).
    /// </summary>
    static IEnumerable<ZoneCoordinate> ZonesNear(Vector3 origin)
    {
        var centre = WorldLayout.ZoneOf(origin.X, origin.Z);
        for (int dy = -2; dy <= 2; dy++)
        {
            for (int dx = -2; dx <= 2; dx++)
            {
                var zone = new ZoneCoordinate(centre.X + dx, centre.Y + dy);
                if (zone.IsInsideGrid) yield return zone;
            }
        }
    }

    /// <summary>
    /// Where the ray meets a feature: its collision, else a short stretch of its upright axis.
    /// </summary>
    static float? RayT(WorldObjects objects, (Vector3 Origin, Vector3 Direction) ray, MapFeature f)
    {
        if (objects.FeatureCollision(f) is not { } mesh)
            return Ui.WorldPicking.RaySegment(ray.Origin, ray.Direction, f.Position, f.Position + new Vector3(0, BarePick, 0), BarePick);

        // The ray in the feature's own space, its direction not normalised: the distance along it stays the world's, whatever the scale.
        if (!Matrix4x4.Invert(WorldObjectLayout.InstanceTransform(f.Position, f.Rotation, f.Scale), out var inverse)) return null;

        var local = (Vector3.Transform(ray.Origin, inverse), Vector3.TransformNormal(ray.Direction, inverse));
        return Ui.WorldPicking.RayMesh(local, [mesh], Vector3.Zero, Quaternion.Identity);
    }

    #endregion

    #region Editing

    /// <summary>
    /// Places a feature of <paramref name="record"/> at <paramref name="at"/>, unturned and at its own size as the original's click does; its key, or
    /// null outside the map.
    /// </summary>
    internal string? Place(string record, Vector3 at) => Add(new MapFeature(record, at, Vector3.One, Quaternion.Identity));

    /// <summary>
    /// Places an exact <see cref="MapFeature"/> (used by undo/redo); its key, or null outside the map.
    /// </summary>
    internal string? PlaceExact(MapFeature feature) => Add(feature with { });

    /// <summary>
    /// A copy of the feature of <paramref name="key"/> where it stands (a drag with Ctrl held leaves it behind); false when there is none.
    /// </summary>
    internal bool Copy(string key) => Duplicate(key) is not null;

    /// <summary>
    /// Creates a copy of the feature of <paramref name="key"/> where it stands and returns the copy's key; null when there is none.
    /// </summary>
    internal string? Duplicate(string key)
    {
        if (!_keyed.TryGetValue(key, out var at)) return null;

        var copy = at.Feature with { };
        Commit([new MapFeatureZoneEdit(at.Zone, [.. File.In(at.Zone), copy])]);
        return KeyOf(at.Zone, copy, isNew: true);
    }

    /// <summary>
    /// Adds a feature to the zone it stands in.
    /// </summary>
    string? Add(MapFeature feature)
    {
        var zone = WorldLayout.ZoneOf(feature.Position.X, feature.Position.Z);
        if (!zone.IsInsideGrid) return null;

        editor.LevelEditsFollowWorld();
        Commit([new MapFeatureZoneEdit(zone, [.. File.In(zone), feature])]);
        return KeyOf(zone, feature, isNew: true);
    }

    /// <summary>
    /// Reverts the feature of <paramref name="key"/> back to its original base <c>features.dat</c> zone, position, rotation and scale; null when
    /// it was newly placed or is gone.
    /// </summary>
    internal string? Revert(string key)
    {
        if (!_keyed.ContainsKey(key) || !_origins.TryGetValue(key, out var origin) || origin is not { } orig) return null;

        return Move(key, orig.Feature.Position, orig.Feature.Rotation, orig.Feature.Scale);
    }

    /// <summary>
    /// Stands the feature of <paramref name="key"/> elsewhere (with optional <paramref name="scale"/>); in another zone's list when it was moved
    /// over the edge, with the original's message. Null when it is gone or the place is outside the map.
    /// </summary>
    internal string? Move(string key, Vector3 position, Quaternion rotation, Vector3? scale = null)
    {
        if (!_keyed.TryGetValue(key, out var at)) return null;

        var zone = WorldLayout.ZoneOf(position.X, position.Z);
        if (!zone.IsInsideGrid) return null;

        var nextScale = scale is { } s && float.IsFinite(s.X) && float.IsFinite(s.Y) && float.IsFinite(s.Z)
            ? Vector3.Clamp(s, new(MinScale), new(MaxScale))
            : at.Feature.Scale;
        var moved = at.Feature with { Position = position, Rotation = Quaternion.Normalize(rotation), Scale = nextScale };
        if (zone == at.Zone)
        {
            Commit([new MapFeatureZoneEdit(zone, ReplaceFeature(File.In(zone), at.Feature, moved))]);
        }
        else
        {
            var oldList = RemoveFeature(File.In(at.Zone), at.Feature);
            IReadOnlyList<MapFeature> newList = [.. File.In(zone), moved];
            Commit([new MapFeatureZoneEdit(at.Zone, oldList), new MapFeatureZoneEdit(zone, newList)]);
            host.Player.Notice($"Feature changed zones: {at.Zone} -> {zone}");
        }

        _keyed[key] = (zone, moved);
        return key;
    }

    /// <summary>
    /// Deletes the feature of <paramref name="key"/>; false when it is gone already.
    /// </summary>
    internal bool Delete(string key)
    {
        if (!_keyed.Remove(key, out var at)) return false;

        _origins.Remove(key);
        Commit([new MapFeatureZoneEdit(at.Zone, RemoveFeature(File.In(at.Zone), at.Feature))]);
        return true;
    }

    /// <summary>
    /// Applies edited zone lists locally for instant feedback and enqueues <see cref="DebugSetMapFeatureZones"/> so singleplayer saves and
    /// multiplayer replication stay authoritative.
    /// </summary>
    void Commit(IReadOnlyList<MapFeatureZoneEdit> zones)
    {
        foreach (var edit in zones)
        {
            File.Set(edit.Zone, edit.Features);
            Changed(edit.Zone);
        }

        host.Session.Enqueue(new DebugSetMapFeatureZones(zones) { Tick = host.Session.CommandTick });
    }

    /// <summary>
    /// Finds the index of <paramref name="target"/> in <paramref name="list"/> (exact reference match first, then value equality).
    /// </summary>
    static int FindFeature(IReadOnlyList<MapFeature> list, MapFeature target)
    {
        for (int i = 0; i < list.Count; i++)
            if (ReferenceEquals(list[i], target)) return i;
        for (int i = 0; i < list.Count; i++)
            if (list[i] == target) return i;
        return -1;
    }

    /// <summary>
    /// Returns a copy of <paramref name="list"/> with <paramref name="before"/> replaced by <paramref name="after"/>.
    /// </summary>
    static IReadOnlyList<MapFeature> ReplaceFeature(IReadOnlyList<MapFeature> list, MapFeature before, MapFeature after)
    {
        int index = FindFeature(list, before);
        var copy = list.ToList();
        if (index >= 0) copy[index] = after;
        else copy.Add(after);
        return copy;
    }

    /// <summary>
    /// Returns a copy of <paramref name="list"/> without <paramref name="target"/>.
    /// </summary>
    static IReadOnlyList<MapFeature> RemoveFeature(IReadOnlyList<MapFeature> list, MapFeature target)
    {
        int index = FindFeature(list, target);
        if (index < 0) return [.. list];

        var copy = list.ToList();
        copy.RemoveAt(index);
        return copy;
    }

    /// <summary>
    /// The renderer lays the zone out again, the navmesh builds it and those round it.
    /// </summary>
    void Changed(ZoneCoordinate zone)
    {
        host.ObjectSpace?.FeaturesChanged(zone);
        host.Nav?.FeaturesChanged(zone);
    }

    #endregion

    #region Saving and world change

    /// <summary>
    /// The file's name, in a game save's editor folder and in a saved mod.
    /// </summary>
    internal const string FileName = "features.dat";

    /// <summary>
    /// Whether a feature was changed in this session.
    /// </summary>
    internal bool Edited => File.Edited;

    /// <summary>
    /// The changed zones, for the game save.
    /// </summary>
    internal byte[] Snapshot() => File.WriteEdits();

    /// <summary>
    /// The whole feature file with the edits, for the saved mod (the game reads one file, not layers).
    /// </summary>
    internal byte[] Whole() => File.Write();

    /// <summary>
    /// The same over the file the mod has (<paramref name="earlier"/>, null: none).
    /// </summary>
    internal byte[] WholeOver(byte[]? earlier) => File.WriteOver(earlier);

    /// <summary>
    /// Drops the session's selection keys when the world changes (the shared feature file itself is synchronized from the snapshot by
    /// <c>BuildingSync</c>).
    /// </summary>
    internal void ClearKeys()
    {
        _keyed.Clear();
        _origins.Clear();
    }

    /// <summary>
    /// A world replaced: its edits leave the file, which outlives the world.
    /// </summary>
    internal void Forget()
    {
        _keyed.Clear();
        _origins.Clear();
        foreach (var zone in File.Restore()) Changed(zone);
    }

    /// <summary>
    /// The changed zones a game save holds, applied to the world just loaded.
    /// </summary>
    internal void Replay(byte[] edits)
    {
        foreach (var zone in File.Apply(edits)) Changed(zone);
    }

    #endregion

    #region Records

    /// <summary>
    /// The parts of a feature record's ghost at the origin: its one mesh.
    /// </summary>
    internal IReadOnlyList<PlacedMesh> Parts(string record) =>
        host.Scene.Database is { } db
        && WorldObjectLayout.Feature(db, new MapFeature(record, Vector3.Zero, Vector3.One, Quaternion.Identity), "ghost") is { } mesh ? [mesh] : [];

    /// <summary>
    /// The scale the feature of <paramref name="key"/> was placed with (its ghost while it is dragged has it too).
    /// </summary>
    internal Vector3 ScaleOf(string key) => _keyed.TryGetValue(key, out var at) ? at.Feature.Scale : Vector3.One;

    #endregion
}
