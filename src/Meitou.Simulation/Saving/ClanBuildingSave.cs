using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;

namespace Meitou.Simulation.Saving;

/// <summary>
/// The clans' buildings in the clans' sidecar (docs/formats/save.md "Clans"): the original's files never hold a clan's outposts, the buildings it
/// built, the level buildings it owns or the rocks it works, so each is kept as the keys the original's writer gives the player's
/// (<see cref="BuildingSave"/>, <see cref="RockMachineSave"/>) and read back through the same readers. A clan's outpost is named by an instance id
/// of its own, which its buildings and rocks name instead of a town number. A building's state is patched over the one it was loaded with, as the
/// player's zone record is, and holds its machine's keys (<see cref="MachineSave"/>), its containers' contents and its turrets' shots; its machine's
/// items are the site's <see cref="SaveClanSite.Items"/>. What a level building a clan owns holds stays in the zone files, as any town building's.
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
    internal static string FreshInstance(World world, string clan)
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
    /// Pre-grouped read-only index of outposts, sites, level properties and rock machines by owning clan so multi-clan capture runs in O(N) and
    /// safely in parallel across clans.
    /// </summary>
    internal sealed class CaptureIndex
    {
        /// <summary>
        /// Outposts grouped by owning faction index (with every <see cref="PlayerTown.SaveInstance"/> assigned beforehand).
        /// </summary>
        public Dictionary<int, List<PlayerTown>> Outposts { get; } = [];
        /// <summary>
        /// Non-level build sites grouped by owning faction index, sorted by site id within each clan.
        /// </summary>
        public Dictionary<int, List<BuildSite>> Sites { get; } = [];
        /// <summary>
        /// Level properties grouped by owning faction index, sorted by building key.
        /// </summary>
        public Dictionary<int, List<(string Building, SaveKeys State)>> Properties { get; }
        /// <summary>
        /// Claimed rock machines grouped by owning faction index.
        /// </summary>
        public Dictionary<int, List<(Machine Machine, int Town)>> Rocks { get; }
        /// <summary>
        /// The world's combat system, if present (cached once for turret shots).
        /// </summary>
        public CombatSystem? Combat { get; }

        /// <summary>
        /// Builds the index in one pass over towns, buildings, properties and machines, assigning any missing clan outpost save instance ids.
        /// </summary>
        public CaptureIndex(World world, PopulationData data)
        {
            var relations = data.Relations;
            HashSet<string>? heldInstances = null;
            foreach (var town in world.Buildings.Towns)
            {
                if (!relations.IsClan(town.Owner)) continue;

                if (town.SaveInstance is null)
                {
                    heldInstances ??= world.Buildings.Towns.Select(t => t.SaveInstance).Where(s => s is not null).ToHashSet(StringComparer.Ordinal)!;
                    string clanId = relations.Record(town.Owner).Id;
                    for (int n = 1; ; n++)
                    {
                        string id = $"{clanId}-outpost-{n}";
                        if (heldInstances.Add(id))
                        {
                            town.SaveInstance = id;
                            break;
                        }
                    }
                }

                if (!Outposts.TryGetValue(town.Owner, out var list)) Outposts[town.Owner] = list = [];
                list.Add(town);
            }

            foreach (var site in world.Buildings.All)
            {
                if (site.LevelPlacement is not null || !relations.IsClan(site.Owner)) continue;
                if (!Sites.TryGetValue(site.Owner, out var list)) Sites[site.Owner] = list = [];
                list.Add(site);
            }

            foreach (var list in Sites.Values) list.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));

            Properties = world.Fixtures.ClanPropertiesByOwner();
            var production = world.Systems.OfType<ProductionSystem>().FirstOrDefault();
            Rocks = production is null ? [] : RockMachineSave.ClanRocksByOwner(world, production);
            Combat = world.SystemOf<CombatSystem>();
        }
    }

    /// <summary>
    /// Fills <paramref name="clan"/> with the outposts, buildings, level buildings and rocks of <paramref name="faction"/>; <paramref name="loaded"/>
    /// is the clan as the save the capture starts from has it (null: none).
    /// </summary>
    internal static void Capture(World world, PopulationData data, PlayerFaction faction, SaveClan clan, SaveClan? loaded, CaptureIndex? index = null)
    {
        if (index is null)
        {
            CaptureOutposts(world, faction.Index, clan);
            CaptureSites(world, data, faction.Index, clan);
            foreach (var (building, state) in world.Fixtures.ClanProperties(faction.Index))
                clan.Properties.Add(new SaveClanProperty { Building = building, State = state });
            clan.Properties.AddRange(UnvisitedProperties(world, data, clan, loaded));
            clan.Rocks = CaptureRocks(world, faction.Index);
            return;
        }

        if (index.Outposts.TryGetValue(faction.Index, out var outposts)) CaptureOutposts(world, outposts, clan);
        if (index.Sites.TryGetValue(faction.Index, out var sites)) CaptureSites(world, data, sites, index.Combat, clan);
        if (index.Properties.TryGetValue(faction.Index, out var props))
        {
            foreach (var (building, state) in props) clan.Properties.Add(new SaveClanProperty { Building = building, State = state });
        }

        clan.Properties.AddRange(UnvisitedProperties(world, data, clan, loaded));
        if (index.Rocks.TryGetValue(faction.Index, out var rocks)) clan.Rocks = CaptureRocks(world, rocks);
    }

    /// <summary>
    /// The level buildings the loaded save gave the clan whose towns have not registered since (the fixtures hold a property only once its town
    /// does), kept as loaded; one whose town registered is the fixtures' to write, or gone from the clan, as is one that went with its town
    /// (<see cref="Locks.FixtureRegistry.WentWithTown"/>).
    /// </summary>
    static IEnumerable<SaveClanProperty> UnvisitedProperties(World world, PopulationData data, SaveClan clan, SaveClan? loaded)
    {
        if (loaded is null) return [];

        var written = clan.Properties.Select(p => p.Building).ToHashSet(StringComparer.Ordinal);
        return loaded.Properties.Where(p => !written.Contains(p.Building) && world.Fixtures.Unregistered(data, p.Building)
            && !world.Fixtures.WentWithTown(p.Building)).ToList();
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
    /// Captures pre-grouped outposts of one clan (with save instances already assigned).
    /// </summary>
    static void CaptureOutposts(World world, List<PlayerTown> towns, SaveClan saved)
    {
        foreach (var town in towns)
        {
            string instance = town.SaveInstance!;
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
    static void CaptureSites(World world, PopulationData data, int clan, SaveClan saved) =>
        CaptureSites(world, data, [.. world.Buildings.All.Where(s => s.LevelPlacement is null && s.Owner == clan).OrderBy(s => s.Id, StringComparer.Ordinal)],
            world.SystemOf<CombatSystem>(), saved);

    /// <summary>
    /// Captures pre-grouped sorted build sites of one clan.
    /// </summary>
    static void CaptureSites(World world, PopulationData data, List<BuildSite> sites, CombatSystem? combat, SaveClan saved)
    {
        var states = new Dictionary<string, FcsRecord>(sites.Count, StringComparer.Ordinal);
        var written = new List<(BuildSite Site, FcsRecord State, List<SaveClanItem> Items)>(sites.Count);
        foreach (var site in sites)
        {
            var state = LoadedState(world, site);
            WriteSiteState(world, data, site, saved.Id, state);
            states[TownLookup.FileKeyOf(world, site)] = state;
            written.Add((site, state, MachineItems(world, site, state)));
        }

        // The shots of the turrets manned since the load; the others keep the loaded state's.
        combat?.WriteTurretShots(world, states);
        foreach (var (site, state, items) in written) saved.Sites.Add(SiteOf(site, state, items));
    }

    /// <summary>
    /// A copy of the state the site was loaded with (<see cref="Overlay"/>, a player's zone record for a building the player gave the clan), or a
    /// new one: a key no writer sets now keeps its loaded value, as in the player's patched zone record (the contents of containers whose fixtures
    /// are not registered yet, the shots of a turret nobody manned).
    /// </summary>
    static FcsRecord LoadedState(World world, BuildSite site)
    {
        if (world.Fixtures.Saved?.GetValueOrDefault(site.LoadedKey) is not { } loaded) return new FcsRecord();

        // The sidecar orders its four field maps at serialization. No intermediate sorted copy is needed to patch these keys.
        var state = new FcsRecord { RecordType = FcsRecordType.GamestateBuilding, Name = "0", StringId = site.Id };
        state.Reserve(loaded.Ints.Count, loaded.Floats.Count, loaded.Bools.Count, loaded.Strings.Count);
        foreach (var (key, value) in loaded.Ints) state.Ints.Add(key, value);
        foreach (var (key, value) in loaded.Floats) state.Floats.Add(key, value);
        foreach (var (key, value) in loaded.Bools) state.Bools.Add(key, value);
        foreach (var (key, value) in loaded.Strings) state.Strings.Add(key, value);
        return state;
    }

    /// <summary>
    /// Writes a site's keys, doors, containers, parent and outpost into its state, preserving <see cref="BuildSite.ForeignTown"/> (such as
    /// <see cref="Hand.NoTown"/>) in the <c>town</c> handle when the site is in no player outpost, and the level town a
    /// <see cref="BuildSite.TownBuilt"/> house expands.
    /// </summary>
    static void WriteSiteState(World world, PopulationData data, BuildSite site, string clanId, FcsRecord state)
    {
        var townHand = site.TownBuilt
            ? Hand.NoTown
            : site.Town == 0 && site.ForeignTown is { } kept
                ? kept
                : Hand.Null;
        BuildingSave.WriteSiteKeys(state, site, clanId, Hand.Null, townHand, data.Db);
        BuildingSave.WriteTownSiteKey(world, site, state);
        BuildingSave.WriteDoors(state, site, world.Fixtures, data.Db);

        if (site.Parent is { } parent) state.Strings[BuildingSave.MeitouParent] = parent;
        else state.Strings.Remove(BuildingSave.MeitouParent);

        if (world.Buildings.FindTown(site.Town)?.SaveInstance is { } town) state.Strings[TownKey] = town;
        else state.Strings.Remove(TownKey);
    }

    /// <summary>
    /// Writes the site's machine keys into its state and returns what the machine holds (none without a machine). Always every item: the sidecar is
    /// made anew at each capture, so no entry is left as loaded, as an unchanged zone inventory is (<see cref="MachineSave.ChangedItems"/>).
    /// </summary>
    static List<SaveClanItem> MachineItems(World world, BuildSite site, FcsRecord state)
    {
        if (world.Machines.Find(site.Id) is not { } m) return [];

        MachineSave.WriteKeys(state, m, world.GameHours);
        return [.. MachineSave.Items(m).Select(SaveClanItem.Of)];
    }

    /// <summary>
    /// The sidecar's entry of a site.
    /// </summary>
    static SaveClanSite SiteOf(BuildSite site, FcsRecord state, List<SaveClanItem> items)
    {
        var saved = new SaveClanSite(state)
        {
            Id = site.Id,
            Target = StockBuildings.WithoutFullSize(site.Record),
            Position = site.Position,
            Rotation = site.Rotation,
        };
        saved.Items.AddRange(items);
        return saved;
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

    /// <summary>
    /// Captures pre-grouped rock machines of one clan as rock machine keys (null: none).
    /// </summary>
    static SaveKeys? CaptureRocks(World world, List<(Machine Machine, int Town)> rocks)
    {
        if (rocks.Count == 0) return null;

        var keys = new FcsRecord();
        RockMachineSave.WriteClan(keys, world, rocks);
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
    /// Makes the clans' outposts, buildings and rocks again, once the player's are read. Every clan's outposts come first, so a building a clan holds
    /// in another faction's outpost (docs/simulation.md "Eminent domain") finds it by instance id, the player's outposts' too. A building whose
    /// BUILDING record the data lacks is skipped.
    /// </summary>
    internal static void Restore(World world, SaveClans clans, PopulationData data)
    {
        var restored = new List<(SaveClan Clan, int Index)>();
        foreach (var clan in clans.Clans)
        {
            if (ClanSave.FactionOf(world, data, clan.Id) is not { } faction) continue;

            RestoreOutposts(world, clan, faction.Index);
            restored.Add((clan, faction.Index));
        }

        var townOf = OutpostNumbers(world);
        var unsized = new List<BuildSite>();
        foreach (var (clan, index) in restored)
        {
            RestoreSites(world, data, clan, index, townOf, unsized);
            RestoreRocks(world, clan, index, townOf);
        }

        FullSizeWalls.Restore(world.Buildings, data.Db, unsized);
        BuildingSave.AttachWalls(world, data.Db);
        TownRefit.ClampInflatedOutposts(world, world.SystemOf<ConstructionSystem>());
        world.Machines.RecountPriorities();
        world.Machines.Touch();
    }

    /// <summary>
    /// Every outpost's number by its save instance id (the player's and the clans').
    /// </summary>
    static Dictionary<string, int> OutpostNumbers(World world)
    {
        var numbers = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var town in world.Buildings.Towns)
        {
            if (town.SaveInstance is { } instance) numbers[instance] = town.Number;
        }

        return numbers;
    }

    /// <summary>
    /// The clan's outposts.
    /// </summary>
    static void RestoreOutposts(World world, SaveClan clan, int index)
    {
        foreach (var outpost in clan.Outposts)
        {
            var town = world.Buildings.AddTown(outpost.Position, index);
            town.SaveInstance = outpost.Instance;
            if (outpost.Target != PlayerTown.Template) town.SaveTemplate = outpost.Target;

            var state = outpost.State.ToRecord(FcsRecordType.GamestateTown, outpost.Instance);
            BuildingSave.ApplyTownStates(town, outpost.Instance, outpost.Position, [new BuildingSave.AppliedState(state, true, false)]);
            town.PlacedRadius = state.Floats.GetValueOrDefault(PlacedRadiusKey);
        }
    }

    /// <summary>
    /// The clan's buildings, in its outposts, with their machines. Preserves <see cref="BuildSite.ForeignTown"/> / <see cref="BuildSite.InNoTown"/>
    /// from the <c>town</c> handle, recovers wilderness <c>NO_TOWN</c> sites from legacy clan saves that dropped it, and detaches foreign outdoor camp
    /// items erroneously joined to another clan's outpost (#3234). A <see cref="BuildSite.TownBuilt"/> house takes its level town back, the nearest
    /// one in a save written without it (#3425). Tier V walls saved without their size go into <paramref name="unsized"/>.
    /// </summary>
    static void RestoreSites(World world, PopulationData data, SaveClan clan, int index, Dictionary<string, int> townOf, List<BuildSite> unsized)
    {
        var production = world.SystemOf<ProductionSystem>();
        foreach (var saved in clan.Sites)
        {
            if (world.Buildings.Find(saved.Id) is not null || data.Db.Find(saved.Target) is not { Type: FcsRecordType.Building } record) continue;

            var state = saved.State.ToRecord(FcsRecordType.GamestateBuilding, saved.Id);
            string? parent = state.Strings.GetValueOrDefault(BuildingSave.MeitouParent) is { Length: > 0 } own ? own : null;
            var links = RestoreLinks(world, data, record, saved.Position, state, parent, index, townOf);
            int townSite = state.Bools.GetValueOrDefault(BuildingSave.TownBuiltKey) ? BuildingSave.ResolveTownSite(state, saved.Position, data) : -1;
            var levelTown = (uint)townSite < (uint)data.Sites.Count ? data.Sites[townSite].Town : null;
            var site = BuildingSave.SiteFrom(saved.Id, record, saved.Position, saved.Rotation, state, index, links, levelTown, data.Db);
            site.ListedIn(site.Zone);   // the key Overlay puts its state under
            if (site.TownBuilt) site.TownSiteIndex = townSite;
            world.Buildings.Add(site);
            if (FullSizeWalls.Unsized(data.Db, site, state)) unsized.Add(site);
            if (production is not null) RestoreMachine(world, production, data, site, state, saved.Items);
        }
    }

    /// <summary>
    /// Resolves a restored clan site's parent, outpost and foreign-town links.
    /// </summary>
    static BuildingSave.SiteLinks RestoreLinks(World world, PopulationData data, GameRecord record, Vector3 position, FcsRecord state,
        string? parent, int owner, Dictionary<string, int> townOf)
    {
        bool hasTownKey = state.Strings.TryGetValue(TownKey, out var instance);
        int town = hasTownKey ? townOf.GetValueOrDefault(instance!) : 0;
        bool detachedCamp = town != 0 && parent is null
            && world.Buildings.FindTown(town) is { } hostTown && hostTown.Owner != owner
            && BuildingBuildData.From(record) is var build && !build.CreatesPlayerTown && !PlacementRules.IsHouse(build);
        if (detachedCamp) town = 0;

        if (town != 0) return new BuildingSave.SiteLinks(parent, null, town, null, false);

        var townHand = Hand.Read(state, "town");
        if (!townHand.IsNull)
        {
            bool isNoTown = townHand.C == Hand.NoTown.C && townHand.Cs == Hand.NoTown.Cs;
            return new BuildingSave.SiteLinks(parent, null, 0, townHand, isNoTown);
        }

        // Legacy clan saves wrote Hand.Null for NO_TOWN sites (and earlier placements could attach outdoor camp items to another clan's outpost).
        // Restore outdoor sites outside every level town as NO_TOWN so they never inflate the nearest outpost on refit.
        if ((!hasTownKey || detachedCamp) && parent is null && TownLookup.ClosestContainingLevelSite(data, position, out _) < 0)
            return new BuildingSave.SiteLinks(parent, null, 0, Hand.NoTown, true);

        return new BuildingSave.SiteLinks(parent, null, 0, null, false);
    }

    /// <summary>
    /// A site's machine, as the player's (<see cref="MachineSave.Read"/>): its keys from the state and its items, noted as loaded.
    /// </summary>
    static void RestoreMachine(World world, ProductionSystem production, PopulationData data, BuildSite site, FcsRecord state,
        List<SaveClanItem> items)
    {
        if (MachineSave.Restore(world, production, site, state) is not { } m || items.Count == 0) return;

        MachineSave.PutItems(m, [.. items.Select(i => i.ToItem())], data.Items);
        MachineSave.Loaded(m);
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
