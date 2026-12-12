using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;

namespace Meitou.Simulation.Saving;

/// <summary>
/// The clans' buildings in the clans' sidecar (docs/formats/save.md "Clans"): the original's files never hold a clan's outposts, the buildings it
/// built, the level buildings it owns or the rocks it works, so each is kept as the keys the original's writer gives the player's
/// (<see cref="BuildingSave"/>, <see cref="RockMachineSave"/>) and read back through the same readers. A clan's outpost is named by an instance id
/// of its own, which its buildings and rocks name instead of a town number. What a building holds (machines, items, interiors) is not kept.
/// </summary>
static class ClanBuildingSave
{
    /// <summary>
    /// The site key naming the clan outpost (its instance id) a building belongs to.
    /// </summary>
    const string TownKey = "meitou clan town";

    /// <summary>
    /// An outpost instance id of clan <paramref name="clan"/> no outpost of the world holds (numbers change at a load, so a number alone could
    /// repeat).
    /// </summary>
    static string FreshInstance(World world, string clan)
    {
        var held = world.Buildings.Towns.Select(t => t.SaveInstance).ToHashSet(StringComparer.Ordinal);
        for (int n = 1; ; n++)
        {
            string id = $"{clan}-outpost-{n}";
            if (!held.Contains(id)) return id;
        }
    }

    /// <summary>
    /// The key of an outpost that is a level town's twin: the radius of the town it was placed from.
    /// </summary>
    const string PlacedRadiusKey = "meitou placed radius";

    #region Capture

    /// <summary>
    /// Fills <paramref name="clan"/> with the outposts, buildings, level buildings and rocks of <paramref name="faction"/>.
    /// </summary>
    internal static void Capture(World world, PopulationData data, PlayerFaction faction, SaveClan clan)
    {
        CaptureOutposts(world, faction.Index, clan);
        CaptureSites(world, data, faction.Index, clan);

        foreach (var (building, state) in world.Fixtures.ClanProperties(faction.Index))
            clan.Properties.Add(new SaveClanProperty { Building = building, State = state });

        clan.Rocks = CaptureRocks(world, faction.Index);
    }

    /// <summary>
    /// The clan's outposts, each with the town state keys the original writes for the player's.
    /// </summary>
    static void CaptureOutposts(World world, int clan, SaveClan saved)
    {
        foreach (var town in world.Buildings.Towns.Where(t => t.Owner == clan))
        {
            string instance = town.SaveInstance ??= FreshInstance(world, saved.Id);
            var state = new FcsRecord();
            BuildingSave.WriteTownState(world, town, instance, state, Hand.Null, saved.Id);
            if (town.PlacedRadius > 0) state.Floats[PlacedRadiusKey] = town.PlacedRadius;

            saved.Outposts.Add(new SaveClanOutpost
            {
                Instance = instance,
                Target = town.SaveTemplate ?? PlayerTown.Template,
                Position = town.Position,
                State = SaveKeys.Of(state),
            });
        }
    }

    /// <summary>
    /// The buildings the clan built, each with the building state keys the original writes for the player's, its doors, its parent and its outpost.
    /// </summary>
    static void CaptureSites(World world, PopulationData data, int clan, SaveClan saved)
    {
        var sites = world.Buildings.All.Where(s => s.LevelPlacement is null && s.Owner == clan).OrderBy(s => s.Id, StringComparer.Ordinal);
        foreach (var site in sites)
        {
            var state = new FcsRecord();
            BuildingSave.WriteSiteKeys(state, site, saved.Id, Hand.Null, Hand.Null);
            BuildingSave.WriteDoors(state, site, world.Fixtures, data.Db);
            if (site.Parent is { } parent) state.Strings[BuildingSave.MeitouParent] = parent;
            if (world.Buildings.FindTown(site.Town)?.SaveInstance is { } town) state.Strings[TownKey] = town;

            saved.Sites.Add(new SaveClanSite
            {
                Id = site.Id,
                Target = site.Record,
                Position = site.Position,
                Rotation = site.Rotation,
                State = SaveKeys.Of(state),
            });
        }
    }

    /// <summary>
    /// The rocks the clan works as rock machine keys (null: none).
    /// </summary>
    static SaveKeys? CaptureRocks(World world, int clan)
    {
        if (world.Systems.OfType<ProductionSystem>().FirstOrDefault() is not { } production) return null;

        var keys = new FcsRecord();
        RockMachineSave.WriteClan(keys, world, production, clan);
        return keys.Strings.Count == 0 ? null : SaveKeys.Of(keys);
    }

    #endregion

    #region Load

    /// <summary>
    /// The building states the fixtures take when their towns register (<see cref="Locks.FixtureRegistry.Saved"/>) with the clans' level buildings
    /// and buildings put in: a level building a clan owns has the saved record's keys under its sidecar keys (the owner, the taken-over mark, the
    /// rebuild site), and a building a clan built has its own state. The original's records are not changed.
    /// </summary>
    internal static Dictionary<string, FcsRecord> Overlay(World world, PopulationData data, IReadOnlyDictionary<string, FcsRecord> states,
        SaveClans clans)
    {
        var overlay = new Dictionary<string, FcsRecord>(states, StringComparer.Ordinal);
        foreach (var clan in clans.Clans.Where(c => ClanSave.FactionOf(world, data, c.Id) is not null))
        {
            foreach (var property in clan.Properties)
            {
                var under = states.TryGetValue(property.Building, out var original) ? SaveKeys.Of(original) : new SaveKeys();
                overlay[property.Building] = Merge(under, property.State).ToRecord(FcsRecordType.GamestateBuilding, property.Building);
            }

            foreach (var site in clan.Sites)
            {
                var zone = WorldLayout.ZoneOf(site.Position.X, site.Position.Z);
                overlay[BuildingKey.Of(zone, site.Id)] = site.State.ToRecord(FcsRecordType.GamestateBuilding, site.Id);
            }
        }

        return overlay;
    }

    /// <summary>
    /// <paramref name="under"/> with every key of <paramref name="over"/> set on it.
    /// </summary>
    static SaveKeys Merge(SaveKeys under, SaveKeys over)
    {
        foreach (var (k, v) in over.Ints) under.Ints[k] = v;
        foreach (var (k, v) in over.Floats) under.Floats[k] = v;
        foreach (var (k, v) in over.Bools) under.Bools[k] = v;
        foreach (var (k, v) in over.Strings) under.Strings[k] = v;
        return under;
    }

    /// <summary>
    /// Makes the clans' outposts, buildings and rocks again, once the player's are read. A building whose BUILDING record the data lacks is skipped.
    /// </summary>
    internal static void Restore(World world, SaveClans clans, PopulationData data)
    {
        foreach (var clan in clans.Clans)
        {
            if (ClanSave.FactionOf(world, data, clan.Id) is not { } faction) continue;

            int index = faction.Index;
            var townOf = RestoreOutposts(world, clan, index);
            RestoreSites(world, data, clan, index, townOf);
            RestoreRocks(world, clan, index, townOf);
        }

        BuildingSave.AttachWalls(world, data.Db);
    }

    /// <summary>
    /// The clan's outposts; returns each one's number by its instance id.
    /// </summary>
    static Dictionary<string, int> RestoreOutposts(World world, SaveClan clan, int index)
    {
        var numbers = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var outpost in clan.Outposts)
        {
            var town = world.Buildings.AddTown(outpost.Position, index);
            town.SaveInstance = outpost.Instance;
            if (outpost.Target != PlayerTown.Template) town.SaveTemplate = outpost.Target;

            var state = outpost.State.ToRecord(FcsRecordType.GamestateTown, outpost.Instance);
            BuildingSave.ApplyTownStates(town, outpost.Instance, outpost.Position, [new BuildingSave.AppliedState(state, true, false)]);
            town.PlacedRadius = state.Floats.GetValueOrDefault(PlacedRadiusKey);
            numbers[outpost.Instance] = town.Number;
        }

        return numbers;
    }

    /// <summary>
    /// The clan's buildings, in its outposts.
    /// </summary>
    static void RestoreSites(World world, PopulationData data, SaveClan clan, int index, Dictionary<string, int> townOf)
    {
        foreach (var saved in clan.Sites)
        {
            if (world.Buildings.Find(saved.Id) is not null || data.Db.Find(saved.Target) is not { Type: FcsRecordType.Building } record) continue;

            var state = saved.State.ToRecord(FcsRecordType.GamestateBuilding, saved.Id);
            string? parent = state.Strings.GetValueOrDefault(BuildingSave.MeitouParent) is { Length: > 0 } own ? own : null;
            int town = state.Strings.TryGetValue(TownKey, out var instance) ? townOf.GetValueOrDefault(instance) : 0;
            var links = new BuildingSave.SiteLinks(parent, null, town, null, false);
            world.Buildings.Add(BuildingSave.SiteFrom(saved.Id, record, saved.Position, saved.Rotation, state, index, links));
        }
    }

    /// <summary>
    /// The rocks the clan works.
    /// </summary>
    static void RestoreRocks(World world, SaveClan clan, int index, Dictionary<string, int> townOf)
    {
        if (clan.Rocks is not { } rocks || world.Systems.OfType<ProductionSystem>().FirstOrDefault() is not { } production) return;

        RockMachineSave.ReadClan(rocks.ToRecord(FcsRecordType.Camera, "rocks"), world, production, index, townOf);
    }

    #endregion
}
