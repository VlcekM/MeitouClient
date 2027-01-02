using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Saving;

/// <summary>
/// The player's buildings and construction sites in a save (docs/formats/zones.md "Placement keys", docs/formats/save.md). Each is an instance of its
/// zone file's <c>0-buildinglist</c>, id <c>&lt;n&gt;-zone&lt;X&gt;.&lt;Y&gt;-INGAME</c>, with a GAMESTATE_BUILDING state <c>&lt;id&gt;-S23</c> in
/// the keys of the original's writer (<c>FUN_1405547f0</c>, <b>Verified</b> by code): <c>name</c>, <c>owner faction ID</c>, <c>floornum</c>,
/// <c>destroyed</c>, <c>flags</c>, <c>is complete</c>, <c>pause</c>, <c>construction progress</c>, <c>&lt;i&gt;construction mats</c> (delivered of
/// entry i), <c>world Y pos</c> (absolute), <c>player furniture Y offset</c> (relative to the parent's origin) and the handles <c>handle</c>,
/// <c>isInsideBuilding</c>, <c>town</c>, <c>residents</c>. Instance Y is written relative to terrain outdoors, to the parent indoors
/// (docs/formats/save.md); reading takes <c>world Y pos</c>. Meitou's own key <c>meitou parent</c> (the parent's instance id) carries a parent the
/// original's handle cannot name, and wins on load. <c>town</c> is the handle of the player outpost the site belongs to (<see cref="WriteTowns"/>).
/// </summary>
public static class BuildingSave
{
    /// <summary>
    /// Meitou's GAMESTATE_BUILDING key naming the parent's instance id (wins over the original's handle on load).
    /// </summary>
    public const string MeitouParent = "meitou parent";

    /// <summary>
    /// A player building's custom name (<see cref="BuildSite.CustomName"/>), a string of its GAMESTATE_BUILDING written only when set. Meitou's key,
    /// not the original's.
    /// </summary>
    public const string CustomNameKey = "meitou custom name";

    /// <summary>
    /// A player building marked for public use (<see cref="BuildSite.PublicUse"/>), a bool of its GAMESTATE_BUILDING written only when set. Meitou's
    /// key, not the original's.
    /// </summary>
    public const string PublicUseKey = "meitou public use";

    /// <summary>
    /// A shop counter's sign (<see cref="BuildSite.ShopSign"/>), a string of its GAMESTATE_BUILDING written only when set. Meitou's key, not the
    /// original's.
    /// </summary>
    public const string ShopSignKey = "meitou shop sign";

    /// <summary>
    /// Serialized last-activity Unix timestamps for a shop counter's buy orders (<see cref="BuildSite.ShopOrderTimes"/>).
    /// </summary>
    public const string ShopOrderTimesKey = "meitou shop order times";

    /// <summary>
    /// Unix seconds stored as decimal text to outlive the 32-bit GAMESTATE_BUILDING integer range.
    /// </summary>
    const string ExpiryKey = "meitou site expiry";

    /// <summary>
    /// Earlier servers saved a deadline only for campfires.
    /// </summary>
    const string FormerExpiryKey = "meitou campfire expiry";

    /// <summary>
    /// In-game hour deadline (<see cref="BuildSite.ExpiryGameHours"/>) stored as invariant decimal text to keep full double precision.
    /// </summary>
    const string ExpiryHoursKey = "meitou site expiry hours";

    /// <summary>
    /// A hibernated building (<see cref="BuildSite.Hibernated"/>), written only when hibernated so normal saves add no keys.
    /// </summary>
    public const string HibernatedKey = "meitou hibernated";

    /// <summary>
    /// Exact saved Y coordinate of a hibernated building (<see cref="BuildSite.Hibernated"/>), written only when hibernated.
    /// </summary>
    public const string HibernatedYKey = "meitou hibernated y";

    #region Shared

    /// <summary>
    /// The container serial of every zone container (<b>Verified</b>, 1496 of 1496 handles).
    /// </summary>
    const int ContainerSerial = 11111;

    /// <summary>
    /// The <c>version</c> key of a building state (<b>Observed</b> 270 in every sample state).
    /// </summary>
    const int StateVersion = 270;

    /// <summary>
    /// The suffix of a building's GAMESTATE_BUILDING state id.
    /// </summary>
    const string StateSuffix = "-S23";   // the hex of GAMESTATE_BUILDING (35)
    /// <summary>
    /// The name prefix of a player town's GAMESTATE_TOWN state (the rest is the town's name).
    /// </summary>
    const string TownStatePrefix = "Town state ";
    /// <summary>
    /// Meitou's key on the town instance list for the highest outpost handle container ever given (the original has none).
    /// </summary>
    const string TownContainerKey = "meitou town container";
    /// <summary>
    /// The suffix of a player town's GAMESTATE_TOWN state id.
    /// </summary>
    const string TownStateSuffix = "-S5e";   // the hex of GAMESTATE_TOWN (94)

    /// <summary>
    /// A town without a material of its own uses this one (docs/formats/zones.md "Materials"; the template has none).
    /// </summary>
    const string DefaultTownMaterial = "742-gamedata.base";
    /// <summary>
    /// The owner faction id of a building with no faction (the original's <c>nofac</c>, the faction of NO_TOWN).
    /// </summary>
    const string NoFaction = "nofac";
    /// <summary>
    /// Meitou's key on a GAMESTATE_BUILDING placed as an admin town expansion site (<see cref="BuildSite.TownBuilt"/>).
    /// </summary>
    internal const string TownBuiltKey = "meitou town built";
    /// <summary>
    /// Meitou's key on a <see cref="BuildSite.TownBuilt"/> GAMESTATE_BUILDING naming the static town site it expands.
    /// </summary>
    const string TownSiteKey = "meitou town site";

    /// <summary>
    /// Meitou's key on a GAMESTATE_BUILDING naming the faction no player plays that owns the site (what stands in a house sold back to its city),
    /// whose <c>owner faction ID</c> is the player's as every site's is.
    /// </summary>
    const string SiteOwnerKey = "meitou site owner";

    /// <summary>
    /// Whether a building instance is a saved non-level site: a registry id, a state that is not a town's construction and either owned by the
    /// player faction or marked as an admin town-expansion site (<see cref="TownBuiltKey"/>). Not a level building a code mod took over, whose id can
    /// have the same pattern.
    /// </summary>
    static bool IsPlayerBuilt(string instanceId, FcsRecord? state, string playerFactionId) =>
        state is not null
        && (state.Strings.GetValueOrDefault("owner faction ID") == playerFactionId || state.Bools.GetValueOrDefault(TownBuiltKey))
        && !Locks.FixtureRegistry.HasRebuildSite(state)
        && !state.Bools.GetValueOrDefault(Locks.FixtureRegistry.TakenOverKey)
        && BuildingRegistry.TryParseId(instanceId, out _, out _);

    #endregion

    #region Reading

    /// <summary>
    /// Reserves the ids of every <c>-zone&lt;X&gt;.&lt;Y&gt;-INGAME</c> building of the save (generated interiors share the pattern) and reads the
    /// player faction's into the world's registry, by zone and then by id. Returns how many sites it made.
    /// </summary>
    public static int Read(SaveGame save, World world, GameDatabase db, string playerFactionId, int playerIndex, PopulationData? population = null)
    {
        var states = HeldSave.BuildingStates(save);
        var handles = save.BuildHandles();
        int made = ReadSitesAndTowns(save, world.Buildings, db, playerFactionId, playerIndex, population, states, handles);

        AttachWalls(world, db);

        // Meitou's own saves from before the #1522 fix left buildings beyond an outpost's radius in NO_TOWN (#1589).
        if (save.Camera.Record.Strings.ContainsKey(SaveLoader.SeedKey)) world.SystemOf<ConstructionSystem>()?.RejoinNoTown(world, playerIndex);

        // The saved centre and radius stay as saved: the original refits a town only on a placement or dismantle (loadGame has no reassessment).
        return made;
    }

    /// <summary>
    /// Reads the player's outposts and building sites from <paramref name="save"/> into <paramref name="reg"/> without touching a <see cref="World"/>
    /// (shared by <see cref="Read"/> and <see cref="SaveNavSeed"/>).
    /// </summary>
    internal static int ReadSitesAndTowns(SaveGame save, BuildingRegistry reg, GameDatabase db, string playerFactionId, int playerIndex,
        PopulationData? population, Dictionary<string, FcsRecord> states, SaveHandles handles)
    {
        ReserveIds(save, reg);
        var idOf = ParentIds(save, states, playerFactionId);
        var townOf = ReadTowns(save, reg, db, playerFactionId, playerIndex, population);
        var foreign = ForeignTownHands(save, states, playerFactionId, townOf);
        int made = 0;
        var unsized = new List<BuildSite>();
        foreach (var zone in save.Zones.Values)
        {
            if (zone.BuildingList is not { } list) continue;

            // A loaded zone makes its buildings in the string order of their ids (FUN_14036d7e0, an ordered map; docs/game/factions-squads-towns.md).
            foreach (var instance in list.Instances.OrderBy(i => i.Id, StringComparer.Ordinal))
            {
                if (instance.IsRemoved || IsStaleCopy(save, zone, instance)
                    || !states.TryGetValue(BuildingKey.Of(zone.Coordinate, instance.Id), out var state)
                    || !IsPlayerBuilt(instance.Id, state, playerFactionId))
                    continue;

                if (db.Find(instance.Target) is not { Type: FcsRecordType.Building } record) continue;

                bool townBuilt = state.Bools.GetValueOrDefault(TownBuiltKey);
                int owner = ResolveOwner(state, playerFactionId, playerIndex, population, townBuilt);
                int townSiteIndex = townBuilt ? ResolveTownSite(state, instance.Position, population) : -1;
                var levelTown = population is not null && (uint)townSiteIndex < (uint)population.Sites.Count
                    ? population.Sites[townSiteIndex].Town
                    : null;

                string? parent = state.Strings.GetValueOrDefault(MeitouParent) is { Length: > 0 } own
                    ? own
                    : state.Bools.GetValueOrDefault("is inside building") && handles.Building(Hand.Read(state, "isInsideBuilding")) is { } building
                        ? idOf.GetValueOrDefault(building)
                        : null;
                string? mount = handles.Building(Hand.Read(state, "mounted")) is { } stoodOn ? idOf.GetValueOrDefault(stoodOn) : null;
                if (mount == parent) mount = null;   // the parent names it already (WriteMount)
                SiteLinks links;
                if (townBuilt)
                {
                    links = new SiteLinks(parent, mount, 0, Hand.NoTown, true);
                }
                else
                {
                    var townHand = Hand.Read(state, "town");
                    int town = townHand.IsNull ? 0 : townOf.GetValueOrDefault((townHand.C, CS: townHand.Cs));
                    bool live = town == 0 && !townHand.IsNull && foreign.TryGetValue((townHand.C, townHand.Cs), out _);
                    links = new SiteLinks(parent, mount, town, live ? townHand : null, live && foreign[(townHand.C, townHand.Cs)]);
                }

                var site = SiteFrom(instance.Id, record, instance.Position, instance.Rotation, state, owner, links, levelTown, db);
                site.ListedIn(zone.Coordinate);
                if (townBuilt) site.TownSiteIndex = townSiteIndex;

                reg.Add(site);
                if (FullSizeWalls.Unsized(db, site, state)) unsized.Add(site);
                made++;
            }
        }

        FullSizeWalls.Restore(reg, db, unsized);
        return made;
    }

    /// <summary>
    /// What a site is linked to, resolved by the caller: its parent building's and mount's ids, its outpost's number, and the other town (a level
    /// town's handle) it stands in.
    /// </summary>
    internal readonly record struct SiteLinks(string? Parent, string? MountedOn, int Town, Hand? ForeignTown, bool InNoTown);

    /// <summary>
    /// Resolves the live owner faction index for a loaded site: <paramref name="playerIndex"/> for normal player sites (the faction of
    /// <see cref="SiteOwnerKey"/> when it names one), or the saved <c>owner faction ID</c> resolved through <paramref name="population"/> (-1 when
    /// unknown) for <see cref="BuildSite.TownBuilt"/> sites.
    /// </summary>
    static int ResolveOwner(FcsRecord state, string playerFactionId, int playerIndex, PopulationData? population, bool townBuilt)
    {
        if (!townBuilt)
            return state.Strings.GetValueOrDefault(SiteOwnerKey) is { Length: > 0 } npc && population?.FactionIndex(npc) is >= 0 and var index
                ? index
                : playerIndex;

        string ownerId = state.Strings.GetValueOrDefault("owner faction ID", "");
        if (ownerId.Length == 0) return -1;
        if (ownerId == playerFactionId) return playerIndex;

        return population?.FactionIndex(ownerId) ?? -1;
    }

    /// <summary>
    /// Resolves the static town site index of a saved <see cref="BuildSite.TownBuilt"/> site from <see cref="TownSiteKey"/>, falling back to the
    /// nearest static town in <paramref name="population"/>.
    /// </summary>
    internal static int ResolveTownSite(FcsRecord state, Vector3 position, PopulationData? population)
    {
        if (population is null) return -1;

        if (state.Strings.GetValueOrDefault(TownSiteKey) is { Length: > 0 } savedId)
        {
            for (int i = 0; i < population.Sites.Count; i++)
                if (population.Sites[i].InstanceId == savedId) return population.Sites[i].Index;

            int byRecord = -1;
            float bestD2 = float.MaxValue;
            for (int i = 0; i < population.Sites.Count; i++)
            {
                var site = population.Sites[i];
                if (site.Record.Id != savedId) continue;

                float d2 = DistanceSquaredXz(site.Position, position);
                if (d2 < bestD2) (byRecord, bestD2) = (site.Index, d2);
            }

            if (byRecord >= 0) return byRecord;
        }

        return ConstructionSystem.NearestStaticTown(population, position);
    }

    /// <summary>
    /// The site a building state describes (the original's keys, <see cref="WriteSiteKeys"/>), placed at <paramref name="position"/> and
    /// <paramref name="rotation"/> (its Y is the state's <c>world Y pos</c> when it has one) for <paramref name="owner"/>.
    /// </summary>
    internal static BuildSite SiteFrom(string id, GameRecord record, Vector3 position, Quaternion rotation, FcsRecord state, int owner,
        SiteLinks links, TownData? levelTown = null, GameDatabase? db = null)
    {
        if (db is not null) record = FullSizeWalls.Saved(db, record, state);
        var data = BuildingBuildData.From(record);
        var materials = new MaterialSlot[data.Materials.Count];
        for (int k = 0; k < materials.Length; k++)
        {
            var material = data.Materials[k];
            materials[k] = new MaterialSlot(material.Item, material.Required) { Delivered = state.Floats.GetValueOrDefault($"{k}construction mats") };
        }

        float target = data.Target;
        bool complete = state.Bools.GetValueOrDefault("is complete", true);   // absent means complete
        bool townBuilt = state.Bools.GetValueOrDefault(TownBuiltKey);
        string? deadline = state.Strings.GetValueOrDefault(ExpiryKey) ?? state.Strings.GetValueOrDefault(FormerExpiryKey);
        string? deadlineHours = state.Strings.GetValueOrDefault(ExpiryHoursKey);
        bool hibernated = state.Bools.GetValueOrDefault(HibernatedKey);
        float y = hibernated && state.Floats.TryGetValue(HibernatedYKey, out float hibY)
            ? hibY
            : state.Floats.TryGetValue("world Y pos", out float absolute) ? absolute : position.Y;
        return new BuildSite
        {
            Id = id,
            LevelTown = levelTown,
            Record = data.Id,
            Name = data.Name,
            Position = new Vector3(position.X, y, position.Z),
            Rotation = rotation,
            Floor = state.Ints.GetValueOrDefault("floornum"),
            Parent = links.Parent,
            Outside = links.Parent is not null
                && (state.Ints.TryGetValue("flags", out int flags) ? (flags & 1) != 0 : state.Bools.GetValueOrDefault("is outside")),
            MountedOn = links.MountedOn,
            Hibernated = hibernated,
            ExpiryUnixSeconds = long.TryParse(deadline, out long expiry) && expiry > 0 ? expiry : 0,
            ExpiryGameHours = double.TryParse(deadlineHours, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double expiryHours) && double.IsFinite(expiryHours) && expiryHours > 0
                ? expiryHours
                : 0,
            Town = townBuilt ? 0 : links.Town,
            ForeignTown = townBuilt ? Hand.NoTown : links.ForeignTown,
            InNoTown = townBuilt || links.InNoTown,
            TownBuilt = townBuilt,
            Owner = owner,
            Materials = materials,
            Target = target,
            Rate = data.Rate,
            Progress = complete ? target : MathF.Min(state.Floats.GetValueOrDefault("construction progress"), target),
            Complete = complete,
            Paused = state.Bools.GetValueOrDefault("pause"),
            Public = state.Bools.GetValueOrDefault("is public day", true),
            EntryAccess = ReadAccessTier(state, "meitou entry access", state.Bools.GetValueOrDefault("is public day", true)
                ? Data.Gameplay.AccessTier.Public : Data.Gameplay.AccessTier.Private),
            Destroyed = state.Bools.GetValueOrDefault("destroyed"),
            CustomName = Construction.RenameSite.Clean(state.Strings.GetValueOrDefault(CustomNameKey)),
            PublicUse = state.Bools.GetValueOrDefault(PublicUseKey),
            UseAccess = ReadAccessTier(state, "meitou use access", state.Bools.GetValueOrDefault(PublicUseKey)
                ? Data.Gameplay.AccessTier.Public : ConstructionSystem.DefaultUseAccess(db, record)),
            TradeAccess = ReadAccessTier(state, "meitou trade access", Data.Gameplay.AccessTier.Public),
            ShopSign = state.Strings.GetValueOrDefault(ShopSignKey) is { Length: > 0 } sign ? sign : null,
            ShopOrderTimes = state.Strings.GetValueOrDefault(ShopOrderTimesKey) is { Length: > 0 } orderTimes ? orderTimes : null,
        };
    }

    /// <summary>
    /// Reads an optional <see cref="Data.Gameplay.AccessTier"/> int save key, falling back to <paramref name="fallback"/> for older saves.
    /// </summary>
    static Data.Gameplay.AccessTier ReadAccessTier(FcsRecord state, string key, Data.Gameplay.AccessTier fallback) =>
        state.Ints.TryGetValue(key, out int raw) && Enum.IsDefined((Data.Gameplay.AccessTier)raw)
            ? (Data.Gameplay.AccessTier)raw
            : fallback;

    /// <summary>
    /// Whether <paramref name="instance"/> is listed outside the zone its position lies in while that zone lists it too. The original lists a
    /// building in the zone it was built from, which may not be its position's (<b>Observed</b>, an imported vanilla save of #493); Meitou before
    /// it removed that entry wrote a second one in the position's zone, and the newer copy wins.
    /// </summary>
    static bool IsStaleCopy(SaveGame save, SaveZone zone, FcsInstance instance)
    {
        var home = WorldLayout.ZoneOf(instance.Position.X, instance.Position.Z);
        if (home == zone.Coordinate || !save.Zones.TryGetValue(home, out var own)) return false;

        return own.BuildingList?.Instances.Any(i => i.Id == instance.Id && !i.IsRemoved) == true;
    }

    /// <summary>
    /// Reserves the instance id of every building in the save's zone building lists.
    /// </summary>
    static void ReserveIds(SaveGame save, BuildingRegistry reg)
    {
        foreach (var zone in save.Zones.Values)
        {
            if (zone.BuildingList is { } list)
            {
                foreach (var i in list.Instances) reg.Reserve(i.Id);
            }
        }
    }

    /// <summary>
    /// The id each building state's record stands for: a player building's instance id, else its zone-qualified runtime identity (how an interior's
    /// parent is named).
    /// </summary>
    static Dictionary<FcsRecord, string> ParentIds(SaveGame save, Dictionary<string, FcsRecord> states, string playerFactionId)
    {
        // Player sites have globally reserved ids; level houses use their zone-qualified runtime identity.
        var idOf = new Dictionary<FcsRecord, string>(ReferenceEqualityComparer.Instance);
        foreach (var zone in save.Zones.Values)
        {
            if (zone.BuildingList is not { } ids) continue;

            foreach (var i in ids.Instances)
            {
                if (states.TryGetValue(BuildingKey.Of(zone.Coordinate, i.Id), out var record))
                    idOf[record] = IsPlayerBuilt(i.Id, record, playerFactionId) ? i.Id : BuildingKey.Of(zone.Coordinate, i.Id);
            }
        }

        return idOf;
    }

    /// <summary>
    /// Attaches the wall subsections to the sites. The save holds no wall links; zone load rebuilds them.
    /// </summary>
    internal static void AttachWalls(World world, GameDatabase db)
    {
        // Wall subsection links are not saved; zone load rebuilds them (docs/game/buildings-production.md "Walls").
        var reg = world.Buildings;
        var wallData = new Dictionary<string, BuildingBuildData?>(StringComparer.Ordinal);
        BuildingBuildData? DataOf(string id) =>
            wallData.TryGetValue(id, out var d)
                ? d
                : wallData[id] = db.Find(id) is { Type: FcsRecordType.Building } r ? BuildingBuildData.From(r) : null;
        ConstructionSystem.AttachWalls(reg, DataOf, reg.All.ToList());
    }

    /// <summary>
    /// The player's outposts from town-instance entries and player-faction level-town states.
    /// </summary>
    static Dictionary<(int C, int CS), int> ReadTowns(SaveGame save, BuildingRegistry reg, GameDatabase db, string playerFactionId, int playerIndex,
        PopulationData? population)
    {
        var byId = new Dictionary<string, FcsRecord>(StringComparer.Ordinal);
        foreach (var record in save.Quick.Records) byId[record.StringId] = record;

        var byInstance = new Dictionary<string, PlayerTown>(StringComparer.Ordinal);

        if (save.TownInstanceList is { } list)
            reg.TownContainerFloor = list.Ints.GetValueOrDefault(TownContainerKey);

        // The original instantiates the towns of the level data first, then the save's list entries (FUN_140373f00), and normalises overlaps in that
        // order; a level town that also has a list entry is read from the entry, at the level town's place in the order.
        var read = new HashSet<string>(StringComparer.Ordinal);
        ReadLevelTowns(save, population, reg, db, playerFactionId, playerIndex, byInstance, byId, read);
        if (save.TownInstanceList is { } instances)
            foreach (var instance in instances.Instances.Where(i => !read.Contains(i.Id)))
                ReadTownInstance(instance, byId, save, reg, db, playerFactionId, playerIndex, byInstance);

        NormalizeTownOverlap(reg);
        return TownHandles(reg);
    }

    /// <summary>
    /// Imports one nonremoved player-owned town after collecting all its runtime states; <paramref name="name"/> is its name until a state names it
    /// (a level town's own, the outpost default for one the player built).
    /// </summary>
    static void ReadTownInstance(FcsInstance instance, Dictionary<string, FcsRecord> byId, SaveGame save, BuildingRegistry reg,
        GameDatabase db, string playerFactionId, int playerIndex, Dictionary<string, PlayerTown> byInstance, string name = PlayerTown.DefaultName)
    {
        if (instance.IsRemoved) return;

        var states = PlayerTownStates(save, instance, instance.Id, instance.Target, byId, db, playerFactionId);
        if (states is null) return;

        var town = byInstance.GetValueOrDefault(instance.Id) ?? reg.AddTown(instance.Position, playerIndex, name);
        byInstance[instance.Id] = town;
        reg.ImportedTownInstances.Add(instance.Id);
        if (instance.Target != PlayerTown.Template) town.SaveTemplate = instance.Target;
        ApplyTownStates(town, instance.Id, instance.Position, states);
    }

    /// <summary>
    /// Enumerates town states linked by state id or instance id, without repeating the same record.
    /// </summary>
    static IEnumerable<FcsRecord> TownStates(FcsInstance instance, Dictionary<string, FcsRecord> byId, SaveGame save)
    {
        var seen = new HashSet<FcsRecord>(ReferenceEqualityComparer.Instance);
        foreach (var id in instance.States)
            if (byId.GetValueOrDefault(id) is { RecordType: FcsRecordType.GamestateTown } state && seen.Add(state)) yield return state;

        foreach (var state in save.Towns.Select(town => town.Record).Where(state => state.Strings.GetValueOrDefault("instance") == instance.Id))
            if (seen.Add(state)) yield return state;
    }

    /// <summary>
    /// A town state as the original applies it: the state, whether its owner was the player at that point and the TOWN template's
    /// <c>is public</c> (what a foreign owner's application leaves <c>public</c> as).
    /// </summary>
    internal readonly record struct AppliedState(FcsRecord Record, bool Player, bool TemplatePublic);

    /// <summary>
    /// Applies the attached state, then the full runtime states in save order, returning them (with the owner at each) only if the final owner is
    /// the player. Of the attached states only the LAST listed one applies (<b>Verified</b>, <c>FUN_1400f40e0</c>: the instance keeps its states in
    /// a map by record type).
    /// </summary>
    static List<AppliedState>? PlayerTownStates(SaveGame save, FcsInstance? instance, string instanceId, string? template,
        Dictionary<string, FcsRecord> byId, GameDatabase? db, string playerFactionId)
    {
        var applied = new List<AppliedState>();
        string? owner = TownFaction(null, template, db, playerFactionId);
        bool templatePublic = template is not null && db?.Find(template) is { Type: FcsRecordType.Town } record && record.GetBool("is public");
        var attached = instance?.States.Select(id => byId.GetValueOrDefault(id)).LastOrDefault(state => state is { RecordType: FcsRecordType.GamestateTown });
        if (attached is not null && !attached.Bools.GetValueOrDefault("is nest"))
        {
            owner = TownFaction(attached, template, db, playerFactionId);
            applied.Add(new AppliedState(attached, owner == playerFactionId, templatePublic));
        }

        foreach (var town in save.Towns)
        {
            if (town.Instance != instanceId || town.IsNest || owner == playerFactionId && !town.Discovered) continue;

            owner = TownFaction(town.Record, template, db, playerFactionId);
            applied.Add(new AppliedState(town.Record, owner == playerFactionId, templatePublic));
        }

        return owner == playerFactionId ? applied : null;
    }

    /// <summary>
    /// Resolves this state's faction, then the TOWN template's faction reference, otherwise no faction.
    /// </summary>
    static string? TownFaction(FcsRecord? state, string? template, GameDatabase? db, string playerFactionId)
    {
        string? faction = ResolveFaction(state?.Strings.GetValueOrDefault("faction"), db, playerFactionId);
        if (faction is not null) return faction;

        var record = template is null ? null : db?.Find(template);
        string? fallback = record is { Type: FcsRecordType.Town }
            ? record.GetReferences("faction").FirstOrDefault().TargetStringId
            : null;
        return ResolveFaction(fallback, db, playerFactionId);
    }

    /// <summary>
    /// The caller's player id is already resolved; other ids must resolve to a FACTION in the game database.
    /// </summary>
    static string? ResolveFaction(string? id, GameDatabase? db, string playerFactionId) =>
        id == playerFactionId || id is not null && db?.Find(id) is { Type: FcsRecordType.Faction } ? id : null;

    /// <summary>
    /// Imports the level towns in the population's order, using the same ordered state rules as dynamic instances: a level town with an entry in the
    /// save's town list is read from that entry. The instance ids read are added to <paramref name="read"/>.
    /// </summary>
    static void ReadLevelTowns(SaveGame save, PopulationData? population, BuildingRegistry reg, GameDatabase db, string playerFactionId, int playerIndex,
        Dictionary<string, PlayerTown> byInstance, Dictionary<string, FcsRecord> byId, HashSet<string> read)
    {
        if (population is null) return;

        var linked = save.Towns.Select(town => town.Instance).ToHashSet(StringComparer.Ordinal);
        foreach (var site in population.Sites)
        {
            string instanceId = site.InstanceId;
            if (save.TownInstanceList?.Instances.FirstOrDefault(instance => instance.Id == instanceId) is { } entry)
            {
                read.Add(instanceId);
                ReadTownInstance(entry, byId, save, reg, db, playerFactionId, playerIndex, byInstance, site.Town.ShownName());
                if (byInstance.GetValueOrDefault(instanceId) is { } listed) listed.PlacedRadius = site.Town.Radius;
                continue;
            }

            if (!linked.Contains(instanceId)) continue;

            var states = PlayerTownStates(save, null, instanceId, site.Town.Id, byId, db, playerFactionId);
            if (states is null) continue;

            var town = byInstance.GetValueOrDefault(instanceId) ?? reg.AddTown(site.Position, playerIndex, site.Town.ShownName());
            byInstance[instanceId] = town;
            reg.ImportedTownInstances.Add(instanceId);
            town.SaveTemplate = site.Record.Id;
            town.PlacedRadius = site.Town.Radius;   // marks it as a twin for the overlap normalisation below
            ApplyTownStates(town, instanceId, site.Position, states);
        }
    }

    /// <summary>
    /// Combines linked town properties in save order, restoring runtime names and keeping the first nonnull handle.
    /// </summary>
    internal static void ApplyTownStates(PlayerTown town, string instanceId, Vector3 position, IEnumerable<AppliedState> states)
    {
        town.SaveInstance = instanceId;
        town.Position = position;
        bool named = false;
        foreach (var (state, player, templatePublic) in states)
        {
            // A state's `name` always names it; an older Meitou state's record label only while no state has.
            string name = TownName(state);
            if (name.Length > 0 && (state.Strings.GetValueOrDefault("name", "").Length > 0 || !named))
            {
                town.Name = name;
                named = true;
            }

            // FUN_1403715c0 (Verified): `public` is assigned by every application (a missing key is false) and for a foreign owner replaced by the
            // template's `is public`; `override` is read only for the player's own state and only when present.
            town.Public = player ? state.Bools.GetValueOrDefault("public") : templatePublic;
            if (player)
            {
                town.TradeVisibility = state.Ints.TryGetValue("meitou trade visibility", out int visRaw)
                    && Enum.IsDefined((OutpostTradeVisibility)visRaw)
                    ? (OutpostTradeVisibility)visRaw
                    : state.Bools.GetValueOrDefault("meitou trade allies only")
                        ? OutpostTradeVisibility.AlliesOnly
                        : OutpostTradeVisibility.Everyone;
                town.AllyBuildAccess = state.Ints.TryGetValue("meitou ally build access", out int buildRaw)
                    && Enum.IsDefined((OutpostBuildAccess)buildRaw)
                    ? (OutpostBuildAccess)buildRaw
                    : OutpostBuildAccess.Off;
            }
            if (player && state.Floats.TryGetValue("override", out float radius)) town.Override = radius;
            else if (player && state.Ints.TryGetValue("override", out int oldRadius)) town.Override = oldRadius;   // earlier Meitou builds wrote an integer

            var hand = Hand.Read(state, "hand");
            if (!hand.IsNull && town.SaveHandle is null) town.SaveHandle = hand;
            ModTagSave.Read(state, town.ModTags);
        }
    }

    /// <summary>
    /// Restores the runtime display name, with a record-label fallback for older Meitou saves.
    /// </summary>
    static string TownName(FcsRecord state)
    {
        if (state.Strings.GetValueOrDefault("name") is { Length: > 0 } name) return name;
        if (!state.Name.StartsWith(TownStatePrefix, StringComparison.Ordinal)) return "";

        return state.Name[TownStatePrefix.Length..];
    }

    /// <summary>
    /// Removes a player town strictly inside its nearest other player town without changing building handles or town numbers.
    /// </summary>
    internal static void NormalizeTownOverlap(World world) => NormalizeTownOverlap(world.Buildings);

    /// <summary>
    /// Removes a player town strictly inside its nearest other player town without changing building handles or town numbers. A placed town's twin
    /// neither goes nor makes an outpost go (engine choice: it merges with none while the game runs either, <see cref="TownRefit.Reassess"/>).
    /// </summary>
    static void NormalizeTownOverlap(BuildingRegistry reg)
    {
        foreach (var current in reg.Towns.Where(town => !town.Twin).ToList())
        {
            if (!reg.Towns.Contains(current)) continue;

            var other = reg.Towns
                .Where(town => town != current && !town.Twin)
                .MinBy(town => DistanceSquaredXz(current.Position, town.Position));
            if (other is not null && DistanceSquaredXz(current.Position, other.Position) < other.Radius * other.Radius)
                reg.RemoveTown(current);
        }
    }

    /// <summary>
    /// Maps surviving saved town container identities to their live outpost numbers.
    /// </summary>
    static Dictionary<(int C, int CS), int> TownHandles(BuildingRegistry reg)
    {
        var map = new Dictionary<(int, int), int>();
        foreach (var town in reg.Towns)
            if (town.SaveHandle is { } hand) map.TryAdd((hand.C, hand.Cs), town.Number);

        return map;
    }

    /// <summary>
    /// The town handles of the save that name a live town which is no player outpost, each with whether it is NO_TOWN: a handle a non-player
    /// building state carries (a level town's, or NO_TOWN's, which faction-less buildings across the whole world carry; <b>Observed</b>, 3015 and 177
    /// building states of the original's save) and the handle of a non-player town state. A player-owned building with one of them was kept in that
    /// town by the original (it resolves), unlike one whose own outpost is gone (the original saves that as the null handle).
    /// </summary>
    static Dictionary<(int C, int CS), bool> ForeignTownHands(SaveGame save, IReadOnlyDictionary<string, FcsRecord> states, string playerFactionId,
        Dictionary<(int C, int CS), int> townOf)
    {
        // NO_TOWN exists independently of the level buildings loaded into this save (GOG TownNull constructor 0x140934720).
        var found = new Dictionary<(int C, int CS), bool> { [(Hand.NoTown.C, Hand.NoTown.Cs)] = true };
        foreach (var state in states.Values)
        {
            if (!state.Strings.TryGetValue("owner faction ID", out var owner) || owner == playerFactionId) continue;

            var hand = Hand.Read(state, "town");
            if (hand.IsNull || townOf.ContainsKey((hand.C, hand.Cs))) continue;

            found[(hand.C, hand.Cs)] = found.GetValueOrDefault((hand.C, hand.Cs)) || owner == NoFaction;
        }

        foreach (var town in save.Towns)
        {
            var hand = town.Handle;
            if (!hand.IsNull && town.FactionId != playerFactionId && !townOf.ContainsKey((hand.C, hand.Cs))) found.TryAdd((hand.C, hand.Cs), false);
        }

        return found;
    }

    /// <summary>
    /// The squared horizontal distance between two saved town centres.
    /// </summary>
    static float DistanceSquaredXz(Vector3 a, Vector3 b)
    {
        float x = a.X - b.X, z = a.Z - b.Z;
        return x * x + z * z;
    }

    #endregion

    #region Writing

    /// <summary>
    /// Writes the registry into the save: every site's instance and state in its zone file (a zone without a file gets one), and removes the
    /// player-built entries the world no longer has (a dismantled building). Everything else in the zone files is left as it was. Returns the town
    /// handle each player town (by number) was written with. The game database resolves template ownership when pruning obsolete outposts;
    /// production callers supply it, with the population system as a fallback.
    /// </summary>
    public static IReadOnlyDictionary<int, Hand> Write(SaveGame game, World world, string playerFactionId, ulong seed = 0, GameDatabase? db = null) =>
        Write(game, world, playerFactionId, seed, db, null);

    /// <summary>
    /// Writes the registry and refreshes the capture's building index for both the parent links and the later job targets.
    /// </summary>
    internal static IReadOnlyDictionary<int, Hand> Write(SaveGame game, World world, string playerFactionId, ulong seed, GameDatabase? db,
        Dictionary<string, FcsRecord>? buildings)
    {
        var reg = world.Buildings;

        // A clan's placed site is the clans' sidecar's: one the player gave a clan (docs/simulation.md "Property transfer") leaves the zone files.
        // A level house's rebuild site keeps its null entry whoever owns it.
        var live = reg.All
            .Where(s => s.LevelPlacement is not null || !world.Players.IsOtherHuman(s.Owner))
            .ToDictionary(s => s.Id, s => s.LevelPlacement is null ? TownLookup.FileZoneOf(world, s) : (ZoneCoordinate?)null, StringComparer.Ordinal);
        RemoveDismantled(game, playerFactionId, live);
        db ??= world.SystemOf<PopulationSystem>()?.Data.Db;
        var townHands = WriteTowns(game, world, playerFactionId, seed, db);
        if (reg.Count == 0 && buildings is null) return townHands;

        if (reg.Count > 0) WriteSites(game, world, playerFactionId, seed, townHands, db);

        // Dismantling can remove the last site, so refresh the capture's index even for an empty registry.
        buildings = HeldSave.BuildingStates(game, buildings ?? new(StringComparer.Ordinal));
        WriteParents(game, world, buildings, db);

        return townHands;
    }

    /// <summary>
    /// Writes the current sites using one building and inventory index per zone, running distinct zones in parallel.
    /// </summary>
    static void WriteSites(SaveGame game, World world, string playerFactionId, ulong seed, IReadOnlyDictionary<int, Hand> townHands,
        GameDatabase? db)
    {
        var byZone = new Dictionary<ZoneCoordinate, (SaveZone Zone, List<(BuildSite Site, float GroundY)> Sites)>();
        var groups = new List<(SaveZone Zone, List<(BuildSite Site, float GroundY)> Sites)>();
        foreach (var site in world.Buildings.All)
        {
            if (site.LevelPlacement is not null || world.Players.IsOtherHuman(site.Owner)) continue;

            var home = TownLookup.FileZoneOf(world, site);
            if (!byZone.TryGetValue(home, out var group))
            {
                if (!game.Zones.TryGetValue(home, out var zone)) game.Zones[home] = zone = new SaveZone(home, new SaveFile());
                group = (zone, []);
                byZone[home] = group;
                groups.Add(group);
            }

            group.Sites.Add((site, world.Walkability.BuildingGround(site.Position.X, site.Position.Z)));
        }

        void WriteZone(int i)
        {
            var (zone, sites) = groups[i];
            var records = new SiteRecords(zone);
            foreach (var (site, groundY) in sites)
            {
                var town = site.TownBuilt
                    ? Hand.NoTown
                    : site.Town == 0 && site.ForeignTown is { } kept
                        ? kept
                        : townHands.GetValueOrDefault(site.Town, Hand.Null);
                WriteSite(records, site, groundY, playerFactionId, seed, town, world, db);
            }
        }

        if (groups.Count >= 2) world.ParallelFor(groups.Count, WriteZone);
        else if (groups.Count == 1) WriteZone(0);
    }

    /// <summary>
    /// Removes the player-built buildings of the save that the world no longer has, with their state records (the building's and, listed before it,
    /// the inventory's: <b>Observed</b>, docs/formats/save.md "Zone files") and their slots, and a live site's entry in a zone other than the one it
    /// is written in (<paramref name="live"/> maps each site to that zone, null for a level house's). The inventory's items go with it.
    /// </summary>
    static void RemoveDismantled(SaveGame game, string playerFactionId, Dictionary<string, ZoneCoordinate?> live)
    {
        foreach (var zone in game.Zones.Values)
        {
            if (zone.BuildingList is not { } list) continue;

            var byId = new Dictionary<string, FcsRecord>(zone.File.Records.Count, StringComparer.Ordinal);
            foreach (var r in zone.File.Records) byId[r.StringId] = r;
            foreach (var instance in list.Instances.ToList())
            {
                if (live.TryGetValue(instance.Id, out var home) && (home is null || home == zone.Coordinate)) continue;

                var state = ListedBuilding(instance, byId);
                if (!IsPlayerBuilt(instance.Id, state, playerFactionId)) continue;

                list.Instances.Remove(instance);
                MachineSave.WriteInventory(zone.File, zone.Coordinate, instance, null, []);
                foreach (string id in instance.States)
                {
                    if (byId.GetValueOrDefault(id) is { } owned) zone.File.Records.Remove(owned);
                }

                if (Hand.Read(state!, "handle") is { IsNull: false } h && zone.File.SlotLists.Count > 0)
                    zone.File.SlotLists[0] = [.. zone.File.SlotLists[0].Where(slot => slot != h.I)];
            }
        }
    }

    /// <summary>
    /// The first GAMESTATE_BUILDING named in an instance's state list.
    /// </summary>
    static FcsRecord? ListedBuilding(FcsInstance instance, Dictionary<string, FcsRecord> byId)
    {
        foreach (string id in instance.States)
            if (byId.GetValueOrDefault(id) is { RecordType: FcsRecordType.GamestateBuilding } state) return state;

        return null;
    }

    /// <summary>
    /// Writes the parent of each site inside a building, and the height of the site above its parent's floor (the parent pass runs last, as the
    /// parents may be sites written before it).
    /// </summary>
    static void WriteParents(SaveGame game, World world, Dictionary<string, FcsRecord> states, GameDatabase? db)
    {
        var reg = world.Buildings;
        foreach (var site in reg.All)
        {
            if (site.LevelPlacement is not null) continue;
            if (!states.TryGetValue(TownLookup.FileKeyOf(world, site), out var state)) continue;

            if (site.Parent is { } parent)
            {
                state.Strings[MeitouParent] = parent;
                state.Bools["is inside building"] = true;
                string host = TownLookup.ParentKeyOf(world, site) ?? parent;
                var built = reg.Find(host);
                if (!states.TryGetValue(host, out var p) && built is not null) states.TryGetValue(TownLookup.FileKeyOf(world, built), out p);
                var hostHand = p is not null && Hand.IsComplete(p, "handle") ? Hand.Read(p, "handle") : Hand.Null;
                hostHand.Write(state, "isInsideBuilding");
                float? parentY = built?.Position.Y ?? world.Fixtures.PropertyPosition(host)?.Y;
                if (parentY is null && p is not null && p.Floats.TryGetValue("world Y pos", out float savedY)) parentY = savedY;
                if (parentY is { } y)
                {
                    float offset = site.Position.Y - y;
                    state.Floats["player furniture Y offset"] = offset;

                    // Zero means "use instance Y" to the original loader; keep that fallback parent-relative too.
                    var instance = game.Zones[TownLookup.FileZoneOf(world, site)].BuildingList!.Instances.First(i => i.Id == site.Id);
                    instance.Position = instance.Position with { Y = offset };
                }

                if (IsMounted(site, db)) WriteMount(state, site, hostHand);
                else ClearMount(state, site);
            }
            else
            {
                state.Strings.Remove(MeitouParent);
                state.Bools["is inside building"] = false;
                state.Floats["player furniture Y offset"] = 0;
                Hand.Null.Write(state, "isInsideBuilding");
                ClearMount(state, site);

                if (site.MountedOn is { Length: > 0 } mounted && Hand.IsComplete(state, "mounted"))
                {
                    string host = TownLookup.HostKeyOf(world, site, mounted);
                    var built = reg.Find(host);
                    if (!states.TryGetValue(host, out var p) && built is not null) states.TryGetValue(TownLookup.FileKeyOf(world, built), out p);
                    float? hostY = built?.Position.Y ?? world.Fixtures.PropertyPosition(host)?.Y;
                    if (hostY is null && p is not null && p.Floats.TryGetValue("world Y pos", out float savedY)) hostY = savedY;
                    if (hostY is { } y)
                    {
                        var instance = game.Zones[TownLookup.FileZoneOf(world, site)].BuildingList!.Instances.First(i => i.Id == site.Id);
                        instance.Position = instance.Position with { Y = site.Position.Y - y };
                    }
                }
            }
        }
    }

    /// <summary>
    /// Whether the original keeps a <c>mounted</c> handle for a site on the outside of its parent: a turret (<c>TurretBuilding</c>) or a light that
    /// snaps to a <c>Node Light Mount</c> (<c>LightBuilding</c>). Another building that snaps to a node (GunPlank) has none
    /// (docs/formats/zones.md "Mounted buildings").
    /// </summary>
    static bool IsMounted(BuildSite site, GameDatabase? db)
    {
        if (!site.Outside || db?.Find(site.Record) is not { } record) return false;
        if (record.GetReferences("gun turret").Count > 0) return true;

        bool snapsToNode = record.GetReferences("snaps to") is [var snap, ..] && db.Find(snap.TargetStringId)?.GetBool("is node") == true;
        return snapsToNode && MachineData.From(db, record)?.IsLight == true;
    }

    /// <summary>
    /// Links a mounted site (<see cref="IsMounted"/>) to the building it is mounted on as the original does: by <c>mounted</c>, and on a floor
    /// above the ground by <c>isInsideBuilding</c> too. On the ground floor it is in no building, and the original counts its height above the host from
    /// the instance Y. Without the handle the original sets a turret lower at each load.
    /// </summary>
    static void WriteMount(FcsRecord state, BuildSite site, Hand host)
    {
        host.Write(state, "mounted");
        if (host.IsNull || site.Floor > 0) return;

        state.Bools["is inside building"] = false;
        state.Floats["player furniture Y offset"] = 0;
        Hand.Null.Write(state, "isInsideBuilding");
    }

    /// <summary>
    /// Drops the <c>mounted</c> handle an earlier save gave a site that has since been moved off its host; one loaded with the handle alone keeps it
    /// (<see cref="BuildSite.MountedOn"/>).
    /// </summary>
    static void ClearMount(FcsRecord state, BuildSite site)
    {
        if (site.MountedOn is null && !Hand.Read(state, "mounted").IsNull) Hand.Null.Write(state, "mounted");
    }

    /// <summary>
    /// Writes one site: its instance in the zone's building list, its state record and its keys.
    /// </summary>
    static void WriteSite(SiteRecords records, BuildSite site, float groundY, string playerFactionId, ulong seed, Hand town, World world,
        GameDatabase? db)
    {
        var state = records.GetOrAddState(site.Id + StateSuffix);
        var instance = records.GetOrAddInstance(site.Id);
        var at = site.Position;
        instance.Target = StockBuildings.WithoutFullSize(site.Record);

        // Outdoor height above the building ground; the parent pass supplies indoor and mounted heights (docs/formats/save.md).
        instance.Position = at with { Y = at.Y - groundY };
        instance.Rotation = site.Rotation;
        records.KeepInventoryStates(instance);
        instance.States.Add(state.StringId);

        var hand = WriteSlot(records.Zone.File, records.Zone, state, site, seed);
        string ownerId = OwnerFactionId(world, site, playerFactionId);
        WriteSiteKeys(state, site, ownerId, hand, town, db);
        WriteTownSiteKey(world, site, state);
        WriteSiteOwnerKey(world, site, state);
        WriteDoors(state, site, world.Fixtures, db);
    }

    /// <summary>
    /// The <c>owner faction ID</c> written for <paramref name="site"/>: <paramref name="playerFactionId"/> for normal player sites, or the site's
    /// actual owning faction id for <see cref="BuildSite.TownBuilt"/> sites.
    /// </summary>
    static string OwnerFactionId(World world, BuildSite site, string playerFactionId)
    {
        if (!site.TownBuilt) return playerFactionId;
        if (site.Owner == world.Player.Faction && playerFactionId.Length > 0) return playerFactionId;

        var data = world.SystemOf<PopulationSystem>()?.Data;
        if (data is not null && site.Owner >= 0 && data.FactionId(site.Owner) is { Length: > 0 } id) return id;

        return NoFaction;
    }

    /// <summary>
    /// Writes <see cref="TownSiteKey"/> when <paramref name="site"/> is a <see cref="BuildSite.TownBuilt"/> site referencing a live static town.
    /// </summary>
    internal static void WriteTownSiteKey(World world, BuildSite site, FcsRecord state)
    {
        if (!site.TownBuilt || site.TownSiteIndex < 0) return;
        if (world.SystemOf<PopulationSystem>()?.Data is not { } data || (uint)site.TownSiteIndex >= (uint)data.Sites.Count) return;

        var townSite = data.Sites[site.TownSiteIndex];
        state.Strings[TownSiteKey] = townSite.InstanceId is { Length: > 0 } inst ? inst : townSite.Record.Id;
    }

    /// <summary>
    /// Writes <see cref="SiteOwnerKey"/> for a normal site of a faction no player plays; the record is patched, so another's loses it.
    /// </summary>
    static void WriteSiteOwnerKey(World world, BuildSite site, FcsRecord state)
    {
        state.Strings.Remove(SiteOwnerKey);
        if (site.TownBuilt || site.Owner < 0 || world.Players.Of(site.Owner) is not null) return;
        if (world.SystemOf<PopulationSystem>()?.Data.FactionId(site.Owner) is { Length: > 0 } id) state.Strings[SiteOwnerKey] = id;
    }

    /// <summary>
    /// The building states, instances and inventory ids of a zone while its player sites are written.
    /// </summary>
    internal sealed class SiteRecords
    {
        /// <summary>
        /// The building collection holding the sites.
        /// </summary>
        readonly FcsRecord _list;

        /// <summary>
        /// The first building record by id, in case a file has duplicate entries.
        /// </summary>
        readonly Dictionary<string, FcsRecord> _states = new(StringComparer.Ordinal);

        /// <summary>
        /// The first building instance by id.
        /// </summary>
        readonly Dictionary<string, FcsInstance> _instances = new(StringComparer.Ordinal);

        /// <summary>
        /// The ids of all inventory states, which the site writer leaves in place.
        /// </summary>
        readonly HashSet<string> _inventories = new(StringComparer.Ordinal);

        /// <summary>
        /// The zone being updated.
        /// </summary>
        public SaveZone Zone { get; }

        /// <summary>
        /// Indexes the existing records, adding the building list when the zone has none.
        /// </summary>
        public SiteRecords(SaveZone zone)
        {
            Zone = zone;
            _list = zone.BuildingList ?? AddBuildingList(zone.File);

            foreach (var record in zone.File.Records)
            {
                if (record.RecordType == FcsRecordType.GamestateBuilding) _states.TryAdd(record.StringId, record);
                if (record.RecordType == FcsRecordType.InventoryState) _inventories.Add(record.StringId);
            }

            foreach (var instance in _list.Instances) _instances.TryAdd(instance.Id, instance);
        }

        /// <summary>
        /// Finds or appends a player site's building state.
        /// </summary>
        public FcsRecord GetOrAddState(string id)
        {
            if (_states.TryGetValue(id, out var state)) return state;

            var file = Zone.File;
            state = new FcsRecord { Type = (int)FcsRecordType.GamestateBuilding, Id = NextNumber(file), Name = "0", StringId = id };
            file.Records.Add(state);
            _states.Add(id, state);
            return state;
        }

        /// <summary>
        /// Finds or appends a player site's building instance.
        /// </summary>
        public FcsInstance GetOrAddInstance(string id)
        {
            if (_instances.TryGetValue(id, out var instance)) return instance;

            instance = new FcsInstance { Id = id };
            _list.Instances.Add(instance);
            _instances.Add(id, instance);
            return instance;
        }

        /// <summary>
        /// Keeps the inventory links so the machine writer can find them (<see cref="MachineSave"/>). The original lists its inventory first,
        /// under any id (<b>Observed</b>, Beep Fan Club 1's Shop Counter <c>425867-zone28.29-INGAME</c>).
        /// </summary>
        public void KeepInventoryStates(FcsInstance instance) => instance.States.RemoveAll(id => !_inventories.Contains(id));

        /// <summary>
        /// Appends a missing building list as the next numbered record.
        /// </summary>
        internal static FcsRecord AddBuildingList(SaveFile file)
        {
            var list = new FcsRecord { Type = (int)FcsRecordType.InstanceCollection, Id = NextNumber(file), Name = "0",
                StringId = WorldLevelData.BuildingListId };
            file.Records.Add(list);
            return list;
        }
    }

    /// <summary>
    /// The handle of a site's state: kept while the state has one in this zone, else the next free one of the zone's slot list. The slot is recorded
    /// in the zone's list.
    /// </summary>
    static Hand WriteSlot(SaveFile file, SaveZone zone, FcsRecord state, BuildSite site, ulong seed)
    {
        // The slot: kept while the state has one in this zone, else the next free one of the zone's slot list.
        if (file.SlotLists.Count == 0) file.SlotLists.Add([]);
        var hand = Hand.Read(state, "handle");
        if (hand.IsNull || hand.C != zone.ContainerId)
        {
            int listed = file.SlotLists[0].DefaultIfEmpty(0).Max();
            int stored = file.Records.Where(r => r.RecordType == FcsRecordType.GamestateBuilding)
                .Select(r => Hand.Read(r, "handle")).Where(h => !h.IsNull && h.C == zone.ContainerId).Select(h => h.I).DefaultIfEmpty(0).Max();
            int slot = Math.Max(listed, stored) + 1;
            hand = new Hand((int)FcsRecordType.Building, zone.ContainerId, ContainerSerial, slot, (int)Rng.Mix(Rng.StableHash(site.Id) ^ seed));
        }

        if (!file.SlotLists[0].Contains(hand.I)) file.SlotLists[0] = [.. file.SlotLists[0].Append(hand.I).Order()];
        return hand;
    }

    /// <summary>
    /// Writes a site's keys into its state record.
    /// </summary>
    internal static void WriteSiteKeys(FcsRecord state, BuildSite site, string playerFactionId, Hand hand, Hand town, GameDatabase? db = null)
    {
        state.Floats["world Y pos"] = site.Position.Y;
        state.Floats["construction progress"] = site.Progress;
        for (int i = 0; i < site.Materials.Length; i++)
            state.Floats[$"{i}construction mats"] = site.Materials[i].Delivered;

        state.Ints["version"] = StateVersion;
        state.Ints["flags"] = site.Parent is null || site.Outside ? 1 : 0;   // bit 0: is outside
        state.Ints["floornum"] = site.Floor;
        state.Ints["serialised interior"] = 1;
        hand.Write(state, "handle");
        town.Write(state, "town");
        state.Bools.Remove("meitou unresolved town");
        Hand.Null.Write(state, "residents");
        state.Bools["foliage"] = false;
        state.Bools["pause"] = site.Paused;
        state.Bools["is public day"] = site.Public;
        state.Bools["is complete"] = site.Complete;
        state.Bools["is inside building"] = site.Parent is not null;
        state.Bools["destroyed"] = site.Destroyed;
        state.Strings["squad template"] = "";
        state.Strings["owner faction ID"] = playerFactionId;
        state.Strings["residents template"] = "";
        state.Strings["name"] = site.Name;
        if (site.CustomName is { } custom) state.Strings[CustomNameKey] = custom;
        else state.Strings.Remove(CustomNameKey);
        if (site.PublicUse) state.Bools[PublicUseKey] = true;
        else state.Bools.Remove(PublicUseKey);
        if (site.EntryAccess is Data.Gameplay.AccessTier.Ally or Data.Gameplay.AccessTier.Coalition)
            state.Ints["meitou entry access"] = (int)site.EntryAccess;
        else state.Ints.Remove("meitou entry access");
        if (db is not null) FullSizeWalls.Write(state, db, site.Record);
        var defaultUse = ConstructionSystem.DefaultUseAccess(db, db?.Find(site.Record));
        if (site.UseAccess != defaultUse && site.UseAccess != Data.Gameplay.AccessTier.Public)
            state.Ints["meitou use access"] = (int)site.UseAccess;
        else state.Ints.Remove("meitou use access");
        if (site.TradeAccess != Data.Gameplay.AccessTier.Public) state.Ints["meitou trade access"] = (int)site.TradeAccess;
        else state.Ints.Remove("meitou trade access");
        if (site.ShopSign is { } sign) state.Strings[ShopSignKey] = sign;
        else state.Strings.Remove(ShopSignKey);
        if (site.ShopOrderTimes is { Length: > 0 } orderTimes) state.Strings[ShopOrderTimesKey] = orderTimes;
        else state.Strings.Remove(ShopOrderTimesKey);
        state.Strings.Remove(FormerExpiryKey);
        if (site.ExpiryUnixSeconds > 0) state.Strings[ExpiryKey] = site.ExpiryUnixSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        else state.Strings.Remove(ExpiryKey);
        if (site.ExpiryGameHours > 0 && double.IsFinite(site.ExpiryGameHours))
            state.Strings[ExpiryHoursKey] = site.ExpiryGameHours.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        else state.Strings.Remove(ExpiryHoursKey);

        if (site.Hibernated)
        {
            state.Bools[HibernatedKey] = true;
            state.Floats[HibernatedYKey] = site.Position.Y;
        }
        else
        {
            state.Bools.Remove(HibernatedKey);
            state.Floats.Remove(HibernatedYKey);
        }
        if (site.TownBuilt)
        {
            state.Bools[TownBuiltKey] = true;
            if (site.LevelTown is { } levelTown && !state.Strings.ContainsKey(TownSiteKey))
                state.Strings[TownSiteKey] = levelTown.Id;
        }
        else
        {
            state.Bools.Remove(TownBuiltKey);
            state.Strings.Remove(TownSiteKey);
        }
    }

    /// <summary>
    /// Writes a site's doors, the same keys as a town building's (docs/game/locks.md "Save keys"): a standing building's registered doors, else
    /// (an unfinished one, whose doors the original has from its placement) whole doors, so the original does not load them at 0.
    /// </summary>
    internal static void WriteDoors(FcsRecord state, BuildSite site, Locks.FixtureRegistry fixtures, GameDatabase? db)
    {
        if (fixtures.WriteBuilding(site.Id, state) || site.Destroyed || db is null) return;

        Locks.FixtureRegistry.WriteWholeDoors(db, site.Record, state);
    }

    /// <summary>
    /// Writes player outpost placements and their states into quick.save (docs/formats/save.md "Player outposts"). The original has sparse
    /// instance-linked states and separate full runtime states; Meitou synchronizes live properties across existing non-nest states. Saved
    /// instances and handles are retained; new outposts receive the next town container. Returns handles for the buildings' town references.
    /// </summary>
    static Dictionary<int, Hand> WriteTowns(SaveGame game, World world, string playerFactionId, ulong seed, GameDatabase? db)
    {
        var hands = new Dictionary<int, Hand>();
        var towns = world.Buildings.Towns.Where(t => !world.Players.IsOtherHuman(t.Owner)).ToList();
        var quick = game.Quick;
        var byId = new Dictionary<string, FcsRecord>(StringComparer.Ordinal);
        foreach (var r in quick.Records) byId[r.StringId] = r;
        RemoveObsoleteTowns(game, world, playerFactionId, byId, db);
        if (towns.Count == 0) return hands;

        FcsRecord? list = null;
        int container = Math.Max(world.Buildings.TownContainerFloor, game.Towns.Select(t => t.Handle).Where(h => !h.IsNull).Select(h => h.C).DefaultIfEmpty(0).Max());
        foreach (var town in towns)
        {
            list ??= game.TownInstanceList ?? AddTownInstanceList(game, quick);
            var instance = town.SaveInstance is { } known ? list.Instances.FirstOrDefault(i => i.Id == known) : null;
            if (instance is null)
            {
                instance = new FcsInstance { Id = town.SaveInstance ?? QuickId(NextQuick(quick)) };
                list.Instances.Add(instance);
            }

            string id = instance.Id;
            var states = TownStates(instance, byId, game).Where(state => !state.Bools.GetValueOrDefault("is nest")).ToList();
            var state = states.FirstOrDefault();
            bool fresh = state is null;
            if (state is null)
            {
                int n = NextQuick(quick);
                state = new FcsRecord { Type = (int)FcsRecordType.GamestateTown, Id = n, StringId = id + TownStateSuffix };

                // With the other town states, before the list (the original's order).
                int at = quick.Records.IndexOf(list);
                quick.Records.Insert(at < 0 ? quick.Records.Count : at, state);
                byId[state.StringId] = state;
                game.Towns.Add(new SaveTown(state));
                states.Add(state);
            }

            // Every player town gets an entry, a level town too (the writer walks the player list, FUN_14092a6c0), with the TOWN it is made from.
            instance.Target = town.SaveTemplate ?? PlayerTown.Template;
            instance.Position = town.Position;
            instance.Rotation = new Quaternion(0, 0, 0, 0);
            instance.States.Clear();
            instance.States.AddRange(states.Select(linked => linked.StringId));

            var hand = town.SaveHandle ?? (Hand.Read(state, "hand") is { IsNull: false } h
                ? h
                : new Hand((int)FcsRecordType.Town, ++container, (int)Rng.Mix(Rng.StableHash(id) ^ seed), 0, 0));
            hands[town.Number] = hand;
            world.Buildings.ImportedTownInstances.Add(id);

            if (fresh) WriteFreshTownKeys(state);
            foreach (var linked in states) WriteTownState(world, town, id, linked, hand, playerFactionId);
        }

        world.Buildings.TownContainerFloor = container;
        if (list is not null) list.Ints[TownContainerKey] = container;
        return hands;
    }

    /// <summary>
    /// Writes the same live town properties to each linked runtime state so neither load pass can restore stale values.
    /// </summary>
    internal static void WriteTownState(World world, PlayerTown town, string instanceId, FcsRecord state, Hand hand, string playerFactionId)
    {
        state.Name = TownStatePrefix + town.Name;
        state.Strings["name"] = town.Name;
        state.Bools["public"] = town.Public;   // Town +0x380, the panel's Open to public
        if (town.TradeVisibility == OutpostTradeVisibility.AlliesOnly) state.Bools["meitou trade allies only"] = true;
        else state.Bools.Remove("meitou trade allies only");
        if (town.TradeVisibility != OutpostTradeVisibility.Everyone) state.Ints["meitou trade visibility"] = (int)town.TradeVisibility;
        else state.Ints.Remove("meitou trade visibility");
        if (town.AllyBuildAccess != OutpostBuildAccess.Off) state.Ints["meitou ally build access"] = (int)town.AllyBuildAccess;
        else state.Ints.Remove("meitou ally build access");
        hand.Write(state, "hand");
        state.Strings["faction"] = playerFactionId;
        state.Strings["instance"] = instanceId;
        state.Ints.Remove("override");
        state.Floats["override"] = town.Override;
        ModTagSave.Write(state, town.ModTags);
        if (world.SystemOf<PopulationSystem>() is { } population)
            state.Ints["plevel"] = population.TownLevel(world, town.Number);
        var zone = WorldLayout.ZoneOf(town.Position.X, town.Position.Z);
        state.Ints["zzX0"] = zone.X;
        state.Ints["zzY0"] = zone.Y;
    }

    /// <summary>
    /// Reconciles saved player outposts with the live registry: removes only what was imported as a player town and is gone now, preserving
    /// foreign towns, nests and player-faction states that were never imported. A placed town that is no longer the player's leaves the town list
    /// and keeps its state (<see cref="LeavePlayer"/>).
    /// </summary>
    static void RemoveObsoleteTowns(SaveGame game, World world, string playerFactionId, Dictionary<string, FcsRecord> byId, GameDatabase? db)
    {
        var imported = world.Buildings.ImportedTownInstances;
        var live = world.Buildings.Towns.Where(town => !world.Players.IsOtherHuman(town.Owner)).Select(town => town.SaveInstance).OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
        if (game.TownInstanceList is { } list)
        {
            foreach (var instance in list.Instances.ToList())
            {
                if (live.Contains(instance.Id) || !imported.Contains(instance.Id)) continue;

                list.Instances.Remove(instance);
                if (instance.Target != PlayerTown.Template) continue;   // a placed town, whose state is below

                RemoveTownStates(game, TownStates(instance, byId, game).Where(state => !state.Bools.GetValueOrDefault("is nest")).ToList());
            }
        }

        foreach (var group in game.Towns.GroupBy(town => town.Instance).ToList())
        {
            if (live.Contains(group.Key) || !imported.Contains(group.Key)) continue;
            if (game.TownInstanceList?.Instances.Any(instance => instance.Id == group.Key) == true) continue;

            foreach (var town in group.Where(town => !town.IsNest)) LeavePlayer(world, town, playerFactionId);
        }

        imported.ExceptWith(imported.Where(id => !live.Contains(id)).ToList());
    }

    /// <summary>
    /// A placed town's state once the town is no longer the player's: its owner is the town's now, its public flag the TOWN's again, and what only
    /// a player's town has goes. What was found out about the town, its people and its handle stay.
    /// </summary>
    static void LeavePlayer(World world, SaveTown town, string playerFactionId)
    {
        var state = town.Record;
        var data = world.SystemOf<PopulationSystem>()?.Data;
        var site = data?.Sites.FirstOrDefault(s => s.InstanceId == town.Instance);
        if (town.FactionId == playerFactionId) town.FactionId = site is null ? "" : TownClaims.SavedFaction(data!, site);

        state.Bools["public"] = site?.Town.IsPublic ?? false;
        state.Bools.Remove("meitou trade allies only");
        state.Ints.Remove("meitou trade visibility");
        state.Ints.Remove("meitou ally build access");
        state.Ints.Remove("override");
        state.Floats.Remove("override");
        ModTagSave.Write(state, new Dictionary<string, string>());
    }

    /// <summary>
    /// Removes obsolete town states from both the serialized records and their indexed views.
    /// </summary>
    static void RemoveTownStates(SaveGame game, List<FcsRecord> states)
    {
        foreach (var state in states) game.Quick.Records.Remove(state);
        game.Towns.RemoveAll(town => states.Contains(town.Record));
    }

    /// <summary>
    /// The keys a new town state gets besides the ones every write sets.
    /// </summary>
    static void WriteFreshTownKeys(FcsRecord state)
    {
        // Town::vfunc_85 / TownBase's keys; FUN_140934e10 clears `public`. `discovered` and `explored` are Meitou's choice (the player made it).
        foreach (var k in new[] { "started", "recently discovered", "ded", "is nest", "public" }) state.Bools[k] = false;

        state.Bools["discovered"] = true;
        state.Bools["explored"] = true;
        foreach (var k in new[] { "pop", "pop2", "popd", "popd2", "tod" }) state.Floats[k] = 0;

        state.Ints["artifacts count"] = 0;
        state.Ints["plevel"] = 0;
        state.Floats["override"] = 0;
        state.Strings["building material"] = DefaultTownMaterial;
        state.Strings["replacementTown"] = "";
    }

    /// <summary>
    /// Adds the save's town instance list to <c>quick.save</c>, for a save that has none.
    /// </summary>
    static FcsRecord AddTownInstanceList(SaveGame game, SaveFile quick)
    {
        int n = NextQuick(quick);
        var list = new FcsRecord { Type = (int)FcsRecordType.GamestateTownInstanceList, Id = n, Name = "0", StringId = QuickId(n) };
        quick.Records.Add(list);
        game.TownInstanceList = list;
        return list;
    }

    /// <summary>
    /// The id of number <paramref name="n"/> in <c>quick.save</c>.
    /// </summary>
    static string QuickId(int n) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{n}-{SaveFolder.QuickSaveName}-INGAME");

    /// <summary>
    /// Takes the next number of <c>quick.save</c>'s id counter.
    /// </summary>
    static int NextQuick(SaveFile file)
    {
        int n = SaveBuilder.NextNumber(file);
        file.Data.NextId = n;
        return n;
    }

    /// <summary>
    /// One more than the highest numeric id of the file's records.
    /// </summary>
    static int NextNumber(SaveFile file) =>
        file.Records.Count == 0 ? Math.Max(file.Data.NextId, 0) + 1 : Math.Max(file.Data.NextId, file.Records.Max(r => r.Id)) + 1;

    #endregion
}
