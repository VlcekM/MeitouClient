using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.World;
using Meitou.Game.Rendering.Objects;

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
    /// The key of a feature, the same for one that has a key already.
    /// </summary>
    string KeyOf(ZoneCoordinate zone, MapFeature feature)
    {
        foreach (var (known, at) in _keyed)
            if (ReferenceEquals(at.Feature, feature)) return known;

        string key = KeyPrefix + _nextKey++;
        _keyed[key] = (zone, feature);
        return key;
    }

    /// <summary>
    /// Where the feature of <paramref name="key"/> stands, for the Transform window; null when it is gone. Features come from no layer, so it has
    /// no state and nothing to revert.
    /// </summary>
    internal LevelTransform? Inspect(string key)
    {
        if (!_keyed.TryGetValue(key, out var at)) return null;

        var (_, f) = at;
        string name = host.Scene.Database?.Find(f.StringId)?.Name ?? f.StringId;
        return new(name, f.StringId, f.Position, f.Rotation, LevelObjectState.None, CanRevert: false);
    }

    #endregion

    #region Picking

    /// <summary>
    /// How near a ray passes a feature without collision to pick it (engine choice).
    /// </summary>
    const float BarePick = 15;

    /// <summary>
    /// The nearest feature of the loaded zones the ray meets within <paramref name="reach"/>, by its collision; null for none.
    /// </summary>
    internal string? Pick((Vector3 Origin, Vector3 Direction) ray, float reach)
    {
        if (host.Scene.Objects is not { } objects) return null;

        (ZoneCoordinate Zone, MapFeature Feature)? best = null;
        foreach (var zone in host.LocalWorld?.LoadedZones ?? [])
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
    /// A copy of the feature of <paramref name="key"/> where it stands (a drag with Ctrl held leaves it behind); null when there is none.
    /// </summary>
    internal bool Copy(string key)
    {
        if (!_keyed.TryGetValue(key, out var at)) return false;

        Change(at.Zone, [.. File.In(at.Zone), at.Feature with { }]);
        return true;
    }

    /// <summary>
    /// Adds a feature to the zone it stands in.
    /// </summary>
    string? Add(MapFeature feature)
    {
        var zone = WorldLayout.ZoneOf(feature.Position.X, feature.Position.Z);
        if (!zone.IsInsideGrid) return null;

        editor.LevelEditsFollowWorld();
        Change(zone, [.. File.In(zone), feature]);
        return KeyOf(zone, feature);
    }

    /// <summary>
    /// Stands the feature of <paramref name="key"/> elsewhere; in another zone's list when it was moved over the edge, with the original's message.
    /// Null when it is gone or the place is outside the map.
    /// </summary>
    internal string? Move(string key, Vector3 position, Quaternion rotation)
    {
        if (!_keyed.TryGetValue(key, out var at)) return null;

        var zone = WorldLayout.ZoneOf(position.X, position.Z);
        if (!zone.IsInsideGrid) return null;

        var moved = at.Feature with { Position = position, Rotation = Quaternion.Normalize(rotation) };
        if (zone == at.Zone)
        {
            Change(zone, File.In(zone).Select(f => ReferenceEquals(f, at.Feature) ? moved : f));
        }
        else
        {
            Change(at.Zone, File.In(at.Zone).Where(f => !ReferenceEquals(f, at.Feature)));
            Change(zone, [.. File.In(zone), moved]);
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

        Change(at.Zone, File.In(at.Zone).Where(f => !ReferenceEquals(f, at.Feature)));
        return true;
    }

    /// <summary>
    /// Gives a zone its new features and has everything made from them made again.
    /// </summary>
    void Change(ZoneCoordinate zone, IEnumerable<MapFeature> features)
    {
        File.Set(zone, [.. features]);
        Changed(zone);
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
    /// A world replaced: its edits leave the file, which outlives the world.
    /// </summary>
    internal void Forget()
    {
        _keyed.Clear();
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
