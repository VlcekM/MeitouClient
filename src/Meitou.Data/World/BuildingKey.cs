using System.Collections.Concurrent;
using System.Globalization;

namespace Meitou.Data.World;

/// <summary>
/// The run-time name of a placed building: its zone and its zone-file instance id, <c>"x.y:id"</c>. Instance ids are only unique within one zone file
/// (the original names a building by a handle whose container is the zone, docs/formats/save.md), so maps, door states, fixtures and the renderer's
/// placements key by this; the raw id stays where a file is read or written (the save's building lists) and where it seeds a choice (material
/// collections).
/// </summary>
public static class BuildingKey
{
    /// <summary>
    /// The most keys <see cref="Keys"/> keeps before it starts over: several times the placed buildings of a world, so a session whose
    /// buildings come and go (the level editor, mods) cannot grow it without end.
    /// </summary>
    const int MaxKept = 1 << 18;

    /// <summary>
    /// The keys made so far, by zone and instance id. A level building's key is read many times a tick (<see cref="TownBuilding.Key"/>,
    /// <see cref="BuildingPlacement.Key"/>) from several threads, and making its text anew on each read was the server's largest single source
    /// of garbage; the text of one never changes.
    /// </summary>
    static readonly ConcurrentDictionary<(ZoneCoordinate Zone, string InstanceId), string> Keys = new();

    /// <summary>
    /// The key of instance <paramref name="instanceId"/> of <paramref name="zone"/>'s file.
    /// </summary>
    public static string Of(ZoneCoordinate zone, string instanceId)
    {
        if (Keys.TryGetValue((zone, instanceId), out string? key)) return key;

        return Remember(zone, instanceId);
    }

    /// <summary>
    /// The zone <paramref name="key"/> names; null for text that is no key (the id of a building a player placed).
    /// </summary>
    public static ZoneCoordinate? ZoneOf(ReadOnlySpan<char> key)
    {
        int colon = key.IndexOf(':');
        int dot = colon > 0 ? key[..colon].IndexOf('.') : -1;
        if (dot < 0) return null;

        return int.TryParse(key[..dot], NumberStyles.None, CultureInfo.InvariantCulture, out int x)
            && int.TryParse(key[(dot + 1)..colon], NumberStyles.None, CultureInfo.InvariantCulture, out int y)
                ? new ZoneCoordinate(x, y)
                : null;
    }

    /// <summary>
    /// Makes the key's text and keeps it for the next asks.
    /// </summary>
    static string Remember(ZoneCoordinate zone, string instanceId)
    {
        if (Keys.Count >= MaxKept) Keys.Clear();

        return Keys.GetOrAdd((zone, instanceId), $"{zone.X}.{zone.Y}:{instanceId}");
    }
}
