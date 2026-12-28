using System.Numerics;
using System.Text;
using Meitou.Data.World;

namespace Meitou.Simulation.Ground;

/// <summary>
/// Replaces one or more zones' placed map features (<c>features.dat</c> overrides) from the level editor's Terrain Features tool
/// (docs/game/level-editor.md): replicated to every multiplayer client and persisted in <c>meitou-level-edits/features.dat</c>.
/// </summary>
public sealed record DebugSetMapFeatureZones(IReadOnlyList<MapFeatureZoneEdit> Zones) : SimCommand;

/// <summary>
/// The world's map feature zone overrides (level editor Terrain Features, docs/game/level-editor.md): set by <see cref="DebugSetMapFeatureZones"/>
/// in the serial inputs, replicated in <see cref="WorldSnapshot.MapFeatureEdits"/>, hashed, and kept in the save's
/// <c>meitou-level-edits/features.dat</c>.
/// </summary>
public sealed class WorldMapFeatures
{
    /// <summary>
    /// Maximum feature placements kept in a single edited zone.
    /// </summary>
    public const int MaxFeaturesPerZone = 4096;

    /// <summary>
    /// Maximum UTF-8 byte length of a <c>MAP_FEATURES</c> record id (stored with a 1-byte length prefix in <c>features.dat</c>).
    /// </summary>
    public const int MaxIdBytes = 255;

    /// <summary>
    /// Deterministic ordering of zones by <c>y * 64 + x</c>, matching <see cref="MapFeatureFile"/>.
    /// </summary>
    static readonly IComparer<ZoneCoordinate> ZoneOrder =
        Comparer<ZoneCoordinate>.Create((a, b) => (a.Y * WorldLayout.ZoneCount + a.X).CompareTo(b.Y * WorldLayout.ZoneCount + b.X));

    /// <summary>
    /// Edited zones in deterministic order.
    /// </summary>
    readonly SortedDictionary<ZoneCoordinate, IReadOnlyList<MapFeature>> _zones = new(ZoneOrder);

    /// <summary>
    /// The edited zones currently in force, in deterministic order.
    /// </summary>
    public IReadOnlyList<MapFeatureZoneEdit> Edits { get; private set; } = [];

    /// <summary>
    /// How often <see cref="Edits"/> changed (a zone edited or a save loaded): the snapshot's revision.
    /// </summary>
    public long Revision { get; private set; }

    /// <summary>
    /// Whether any zone has been edited.
    /// </summary>
    public bool Any => _zones.Count > 0;

    /// <summary>
    /// Applies every <see cref="DebugSetMapFeatureZones"/> command among <paramref name="commands"/>, in order. Serial phases only.
    /// </summary>
    internal void Take(IReadOnlyList<SimCommand> commands)
    {
        bool changed = false;
        foreach (var command in commands)
        {
            if (command is not DebugSetMapFeatureZones set) continue;

            foreach (var edit in set.Zones)
            {
                if (!edit.Zone.IsInsideGrid || edit.Features.Count > MaxFeaturesPerZone) continue;

                var clean = CleanFeatures(edit.Features);
                _zones[edit.Zone] = clean;
                changed = true;
            }
        }

        if (changed) Publish();
    }

    /// <summary>
    /// Adds the edited zones to the state hash.
    /// </summary>
    internal void Hash(ref StateHasher hasher)
    {
        hasher.Add(_zones.Count);
        foreach (var (zone, features) in _zones)
        {
            hasher.Add(zone.X);
            hasher.Add(zone.Y);
            hasher.Add(features.Count);
            foreach (var f in features)
            {
                hasher.Add(f.StringId.Length);
                foreach (char c in f.StringId) hasher.Add((int)c);
                hasher.Add(f.Position);
                hasher.Add(f.Scale);
                hasher.Add(f.Rotation.X);
                hasher.Add(f.Rotation.Y);
                hasher.Add(f.Rotation.Z);
                hasher.Add(f.Rotation.W);
            }
        }
    }

    /// <summary>
    /// Writes the edited zones as an <c>MF01</c> binary file (<see cref="MapFeatureFile.WriteZones"/>), or null when none are edited.
    /// </summary>
    public byte[]? Write() => Any ? MapFeatureFile.WriteZones(Edits) : null;

    /// <summary>
    /// Replaces the edited zones with those stored in <paramref name="file"/> (null clears them); false when the file cannot be read.
    /// </summary>
    public bool Load(byte[]? file)
    {
        _zones.Clear();
        if (file is null)
        {
            Publish();
            return true;
        }

        var read = MapFeatureFile.ReadZones(file);
        if (read is null)
        {
            Publish();
            return false;
        }

        foreach (var edit in read)
        {
            if (!edit.Zone.IsInsideGrid || edit.Features.Count > MaxFeaturesPerZone) continue;
            _zones[edit.Zone] = CleanFeatures(edit.Features);
        }

        Publish();
        return true;
    }

    /// <summary>
    /// Rebuilds <see cref="Edits"/> and advances <see cref="Revision"/>.
    /// </summary>
    void Publish()
    {
        Edits = _zones.Count == 0 ? [] : [.. _zones.Select(kv => new MapFeatureZoneEdit(kv.Key, kv.Value))];
        Revision++;
    }

    /// <summary>
    /// Filters out malformed entries and normalizes rotations so stored features are always valid for <c>features.dat</c> and rendering.
    /// </summary>
    static IReadOnlyList<MapFeature> CleanFeatures(IReadOnlyList<MapFeature> raw)
    {
        if (raw.Count == 0) return [];

        var list = new List<MapFeature>(raw.Count);
        foreach (var f in raw)
        {
            if (string.IsNullOrEmpty(f.StringId) || Encoding.UTF8.GetByteCount(f.StringId) > MaxIdBytes) continue;
            if (!Finite(f.Position) || !Finite(f.Scale) || !Finite(f.Rotation) || f.Rotation.LengthSquared() <= 1e-6f) continue;

            list.Add(f with { Rotation = Quaternion.Normalize(f.Rotation) });
        }

        return list;
    }

    /// <summary>
    /// Whether every component of <paramref name="v"/> is finite.
    /// </summary>
    static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    /// <summary>
    /// Whether every component of <paramref name="q"/> is finite.
    /// </summary>
    static bool Finite(Quaternion q) => float.IsFinite(q.X) && float.IsFinite(q.Y) && float.IsFinite(q.Z) && float.IsFinite(q.W);
}
