using Meitou.Data.Fcs;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Saving;

/// <summary>
/// The zone files of a save (docs/formats/save.md "Zone files"). The original writes a file for every zone it has loaded (on unload and at save time)
/// that holds any record, and a zone file marks the zone as visited: the original then makes no town residents for it at load (they come from the
/// save's platoons). A Meitou save does the same for the zones its population has had active (<see cref="World.VisitedZones"/>): a zone the loaded
/// save has a file of keeps it (the building locks and doors and the player's buildings are written into it by <see cref="SaveCapture"/>) and gets
/// the level buildings it does not name (<see cref="SaveZoneBuilder.Complete"/>), one it has none of gets one made from the level data
/// (<see cref="SaveZoneBuilder.FromLevel"/>); the buildings written so name their town by the save's town handle.
/// </summary>
public static class ZoneSave
{
    /// <summary>
    /// Adds a zone file for each visited zone the save has none of, in grid order, and to a visited zone's file the level buildings it does not
    /// name (<see cref="SaveZoneBuilder.Complete"/>): the town writers put a building's owner, ruin state, locks and residents into its state, so
    /// a building without one saves nothing (a house bought in a zone whose file an import had cut down came back for sale and in ruins, #1046).
    /// Returns the zones a file was made for.
    /// </summary>
    public static List<ZoneCoordinate> WriteVisited(SaveGame game, World world, PopulationData data, WorldLevelData? levels) =>
        WriteVisited(game, world.VisitedZones, data, levels, world.ParallelFor);

    /// <summary>
    /// <see cref="WriteVisited(SaveGame, World, PopulationData, WorldLevelData?)"/> over an explicit visited-zone snapshot, optionally building each
    /// independent zone file in parallel through <paramref name="parallelFor"/> (used both during save capture and ahead of time on a background
    /// base-preparation worker).
    /// </summary>
    internal static List<ZoneCoordinate> WriteVisited(SaveGame game, IEnumerable<ZoneCoordinate> visited, PopulationData data,
        WorldLevelData? levels, Action<int, Action<int>>? parallelFor = null)
    {
        var made = new List<ZoneCoordinate>();
        if (levels is null) return made;

        // The files of a replaced town's zones name its buildings, also one not visited since the load.
        var swapped = data.SwapTargets();
        var ordered = visited.Union(swapped.Keys.Where(game.Zones.ContainsKey)).OrderBy(z => z.X).ThenBy(z => z.Y).ToArray();
        if (ordered.Length == 0) return made;

        var existing = new SaveZone?[ordered.Length];
        for (int i = 0; i < ordered.Length; i++) game.Zones.TryGetValue(ordered[i], out existing[i]);

        var created = new SaveZone?[ordered.Length];
        var completed = new IReadOnlyList<string>?[ordered.Length];

        void BuildOne(int i)
        {
            var z = ordered[i];
            levels.Zones.TryGetValue(z, out var db);
            var targets = swapped.GetValueOrDefault(z);
            if (existing[i] is { } saved)
            {
                var ids = SaveZoneBuilder.Complete(saved, db, data.Db, targets);
                if (ids.Count > 0) completed[i] = ids;
                return;
            }

            levels.ZoneInfo.TryGetValue(z, out var info);
            created[i] = SaveZoneBuilder.FromLevel(z, db, info, data.Db, targets);
        }

        if (parallelFor is not null && ordered.Length >= 2) parallelFor(ordered.Length, BuildOne);
        else
        {
            for (int i = 0; i < ordered.Length; i++) BuildOne(i);
        }

        // The buildings written now by zone; null for a zone whose whole file is new.
        var added = new Dictionary<ZoneCoordinate, HashSet<string>?>();
        for (int i = 0; i < ordered.Length; i++)
        {
            var z = ordered[i];
            if (completed[i] is { } ids)
            {
                added[z] = ids.ToHashSet(StringComparer.Ordinal);
            }
            else if (created[i] is { } zone)
            {
                game.Zones[z] = zone;
                made.Add(z);
                added[z] = null;
            }
        }

        if (added.Count > 0) BindTowns(game, data, added);
        return made;
    }

    /// <summary>
    /// The <c>town</c> handle of each building of a placed town written now (<paramref name="added"/>: its ids by zone, null for a whole new
    /// file): the <c>hand</c> of the town's state in the save (the original writes the town the building belongs to, <b>Observed</b>: 3726 of
    /// 6743 saved base-building states name another town container than their level state). A building inside another keeps its level value.
    /// </summary>
    static void BindTowns(SaveGame game, PopulationData data, Dictionary<ZoneCoordinate, HashSet<string>?> added)
    {
        var hands = new Dictionary<string, Hand>(StringComparer.Ordinal);
        foreach (var t in game.Towns)
            if (t.Instance.Length > 0 && !t.Handle.IsNull) hands.TryAdd(t.Instance, t.Handle);
        var states = new Dictionary<ZoneCoordinate, Dictionary<string, FcsRecord>>();
        foreach (var site in data.Sites)
        {
            if (!hands.TryGetValue(site.InstanceId, out var hand)) continue;
            foreach (var b in site.Buildings)
            {
                if (!added.TryGetValue(b.Zone, out var ids) || ids?.Contains(b.InstanceId) == false) continue;
                if (!states.TryGetValue(b.Zone, out var map)) states[b.Zone] = map = StatesByInstance(game.Zones[b.Zone]);
                if (!map.TryGetValue(b.InstanceId, out var state) || state.Bools.GetValueOrDefault("is inside building")) continue;
                hand.Write(state, "town");
            }
        }
    }

    /// <summary>
    /// The zone's building states by the instance id of the building that lists them.
    /// </summary>
    static Dictionary<string, FcsRecord> StatesByInstance(SaveZone zone)
    {
        var byId = new Dictionary<string, FcsRecord>(StringComparer.Ordinal);
        foreach (var r in zone.BuildingStates) byId[r.StringId] = r;
        var map = new Dictionary<string, FcsRecord>(StringComparer.Ordinal);
        if (zone.BuildingList is { } list)
        {
            foreach (var i in list.Instances)
            {
                foreach (var s in i.States)
                {
                    if (byId.TryGetValue(s, out var state))
                    {
                        map[i.Id] = state;
                        break;
                    }
                }
            }
        }

        return map;
    }
}