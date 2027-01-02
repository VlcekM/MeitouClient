using System.Globalization;
using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Towns;

namespace Meitou.Simulation.Locks;

/// <summary>
/// Confirms the quoted price of a town house; the simulation rechecks eligibility and funds.
/// </summary>
public sealed record BuyBuilding(string Building, long Price) : SimCommand;

/// <summary>
/// The registry's town properties: the houses the player can buy, own and rebuild.
/// </summary>
public sealed partial class FixtureRegistry
{
    /// <summary>
    /// A town house a faction can own (or a building a code mod gave the player, <see cref="TakeOverBuilding"/>): its data, site, building, owner,
    /// whether the player bought it or took it over and its rebuild site.
    /// </summary>
    sealed class Property(PopulationData data, int site, TownBuilding building, int owner)
    {
        /// <summary>
        /// The population data the house came from.
        /// </summary>
        public PopulationData Data { get; } = data;
        /// <summary>
        /// The town site of the house.
        /// </summary>
        public int Site { get; } = site;
        /// <summary>
        /// The house's building.
        /// </summary>
        public TownBuilding Building { get; } = building;
        /// <summary>
        /// The owner faction (-1: none).
        /// </summary>
        public int Owner { get; set; } = owner;
        /// <summary>
        /// Whether the player bought it.
        /// </summary>
        public bool Purchased
        {
            get;
            set
            {
                field = value;
                WasTaken |= value;
            }
        }
        /// <summary>
        /// Whether a code mod gave it to the player with its contents (<see cref="TakeOverBuilding"/>).
        /// </summary>
        public bool TakenOver
        {
            get;
            set
            {
                field = value;
                WasTaken |= value;
            }
        }
        /// <summary>
        /// Whether the player bought it or took it over: its residents moved out and its owner is saved.
        /// </summary>
        public bool Taken => Purchased || TakenOver;
        /// <summary>
        /// Whether it is or was <see cref="Taken"/>: a save then writes whether it is a ruin, as the takeover dropped the lists that wrote it and its
        /// record may still say what it was before (#4088). It stays when the house goes back to its city.
        /// </summary>
        public bool WasTaken { get; private set; }
        /// <summary>
        /// The construction site the player rebuilds it through (null: none).
        /// </summary>
        public BuildSite? Construction { get; set; }
    }

    /// <summary>
    /// The save's key of a building state's owner faction (a FACTION string id).
    /// </summary>
    const string OwnerKey = "owner faction ID";
    /// <summary>
    /// The Meitou key of a building state a code mod gave the player with its contents (<see cref="TakeOverBuilding"/>): the loader registers it as
    /// the player's property and keeps its interior, where a player owner alone would count as a bought, emptied house.
    /// </summary>
    internal const string TakenOverKey = "meitou taken over";
    /// <summary>
    /// The Meitou key of a building state that has a rebuild site (<see cref="Property.Construction"/>): its progress and materials are the state's.
    /// Read through <see cref="HasRebuildSite"/>.
    /// </summary>
    const string RebuildKey = "meitou town construction";
    /// <summary>
    /// The Meitou key of a town building's custom name (matching <see cref="Saving.BuildingSave.CustomNameKey"/>), written only when set.
    /// </summary>
    const string CustomNameKey = "meitou custom name";
    /// <summary>
    /// The Meitou GAMESTATE_BUILDING key of a taken-over building: the faction whose building swaps furnished it, when a town change chose one
    /// (absent: the level's).
    /// </summary>
    internal const string FurnitureOwnerKey = "meitou furniture owner";

    /// <summary>
    /// Original shacks kept for municipal use as the Hub's residential districts expand.
    /// </summary>
    internal HashSet<string> MunicipalShacks { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// The town properties by building key.
    /// </summary>
    readonly Dictionary<string, Property> _properties = new(StringComparer.Ordinal);
    /// <summary>
    /// The custom names owners gave to level town buildings, by building key (<see cref="RenameOwned"/>).
    /// </summary>
    readonly Dictionary<string, string> _customNames = new(StringComparer.Ordinal);
    /// <summary>
    /// The properties each faction owns, by faction (null: made again, for every faction in one pass over the properties). Never changed once made, so
    /// workers may ask for it.
    /// </summary>
    volatile Dictionary<int, OwnedKeys>? _ownedProperties;
    /// <summary>
    /// The last <see cref="_ownedProperties"/> made: a faction whose properties are the same keeps its lists, so what was built from them stays.
    /// </summary>
    Dictionary<int, OwnedKeys> _ownedBefore = [];
    /// <summary>
    /// Held while <see cref="_ownedProperties"/> is made, so workers asking at once make it once.
    /// </summary>
    readonly Lock _ownedPropertiesLock = new();

    /// <summary>
    /// The building keys of one faction's properties: in registration order, and as a set.
    /// </summary>
    sealed record OwnedKeys(string[] Keys, IReadOnlySet<string> Set)
    {
        /// <summary>
        /// A faction's without a property.
        /// </summary>
        public static readonly OwnedKeys None = new([], new HashSet<string>(StringComparer.Ordinal));
    }

    /// <summary>
    /// The cache of <see cref="PlayedProperties"/> and the <see cref="PlayerRoster.Version"/> it was made for (null: made again).
    /// </summary>
    (IReadOnlySet<string> Keys, int Roster)? _playedProperties;

    /// <summary>
    /// Bumped whenever a town building's custom name changes so <see cref="Publishing.LevelViews"/> republishes level building names.
    /// </summary>
    public long CustomNamesRevision { get; private set; }

    /// <summary>
    /// Bumped whenever a town building's owner changes so <see cref="Publishing.LevelViews"/> republishes level building owners.
    /// </summary>
    public long OwnersRevision { get; private set; }

    /// <summary>
    /// Registers a town building as a property when it is a house (function 19, or no function and an interior), or any building taken over
    /// (<paramref name="takenOver"/>), that is not a gate or linked wall.
    /// </summary>
    void RegisterProperty(World world, PopulationData data, int site, TownBuilding building, int owner, bool purchased, bool takenOver)
    {
        var record = data.Db.Find(building.BuildingId);
        if (record is null || record.GetBool("is wall gate") || record.GetBool("links together")) return;
        if (!takenOver && !IsHouse(data, record)) return;

        if (!_customNames.ContainsKey(building.Key)
            && RenameSite.Clean(Saved?.GetValueOrDefault(building.Key)?.Strings.GetValueOrDefault(CustomNameKey)) is { } customName)
        {
            _customNames[building.Key] = customName;
        }

        _properties[building.Key] = new(data, site, building, owner) { Purchased = purchased, TakenOver = takenOver };
        DropOwnedLists();
        RegisterTownConstruction(world, _properties[building.Key]);
    }

    /// <summary>
    /// Whether a building record is a house: function 19, or no function and an interior.
    /// </summary>
    bool IsHouse(PopulationData data, GameRecord record) => IsHouse(data.Db, record, _functions);

    /// <summary>
    /// Whether a building record is a house: function 19, or no function and an interior.
    /// </summary>
    internal static bool IsHouse(GameDatabase db, GameRecord record, Dictionary<string, GameRecord?> functions)
    {
        int? function = TownBuildings.FunctionOf(db, record, functions)?.GetInt("function");
        return function == 19 || function is null && record.GetReferences("interior").Count > 0;
    }

    /// <summary>
    /// Whether <paramref name="faction"/> owns <paramref name="building"/> as a town house it bought or was given with its contents: what it can give
    /// another human faction (docs/simulation.md "Property transfer").
    /// </summary>
    internal bool IsGivableHouse(string building, int faction) =>
        faction >= 0 && _properties.TryGetValue(building, out var p) && p.Owner == faction && p.Taken;

    /// <summary>
    /// The custom name the owner gave town building <paramref name="building"/> (<see cref="RenameSite"/>); null when none is set.
    /// </summary>
    public string? CustomNameOf(string building)
    {
        if (_customNames.TryGetValue(building, out string? name)) return name;
        if (_properties.ContainsKey(building)) return null;

        return RenameSite.Clean(Saved?.GetValueOrDefault(building)?.Strings.GetValueOrDefault(CustomNameKey));
    }

    /// <summary>
    /// Sets or clears the custom name of an owned town property <paramref name="building"/> (<see cref="RenameSite"/>), syncing its rebuild site
    /// when one exists. Returns true when <paramref name="building"/> is an owned property of <paramref name="faction"/>.
    /// </summary>
    internal bool RenameOwned(World world, string building, int faction, string? name)
    {
        if (faction < 0 || PropertyOwner(building) != faction) return false;

        string? cleaned = RenameSite.Clean(name);
        string? previous = _customNames.GetValueOrDefault(building);
        bool changed = !string.Equals(previous, cleaned, StringComparison.Ordinal);

        if (cleaned is null)
        {
            _customNames.Remove(building);
            Saved?.GetValueOrDefault(building)?.Strings.Remove(CustomNameKey);
        }
        else
        {
            _customNames[building] = cleaned;
        }

        if (changed) CustomNamesRevision++;

        if (_properties.TryGetValue(building, out var p) && p.Construction is { } site
            && !string.Equals(site.CustomName, cleaned, StringComparison.Ordinal))
        {
            site.CustomName = cleaned;
            world.Buildings.Touch();
        }

        return true;
    }

    /// <summary>
    /// The name of property <paramref name="building"/>'s building (its custom name first); null when it is no property.
    /// </summary>
    internal string? PropertyName(string building) =>
        CustomNameOf(building) ?? (_properties.TryGetValue(building, out var p) ? p.Building.Name : null);

    /// <summary>
    /// The underlying building type name (ignoring any player custom name) of property <paramref name="building"/>; null when it is no property.
    /// </summary>
    internal string? PropertyTypeName(string building) =>
        _properties.TryGetValue(building, out var p) ? p.Building.Name : null;

    /// <summary>
    /// The town building of property <paramref name="building"/>; null when it is no property.
    /// </summary>
    internal TownBuilding? PropertyBuilding(string building) => _properties.TryGetValue(building, out var p) ? p.Building : null;

    /// <summary>
    /// Looks up a registered town property's building metadata, town site index, and destroyed state.
    /// </summary>
    internal bool TryGetPropertyInfo(string building, out TownBuilding townBuilding, out int siteIndex, out bool destroyed)
    {
        if (_properties.TryGetValue(building, out var p))
        {
            townBuilding = p.Building;
            siteIndex = p.Site;
            destroyed = IsDestroyed(p.Building);
            return true;
        }

        townBuilding = default!;
        siteIndex = -1;
        destroyed = false;
        return false;
    }

    /// <summary>
    /// The rebuild site of property <paramref name="building"/>; null for none.
    /// </summary>
    internal BuildSite? PropertySite(string building) => _properties.TryGetValue(building, out var p) ? p.Construction : null;

    /// <summary>
    /// The building keys of all town houses currently owned by <paramref name="faction"/>.
    /// </summary>
    internal List<string> OwnedHouses(int faction)
    {
        var list = new List<string>();
        foreach (var (key, p) in _properties)
        {
            if (p.Owner == faction) list.Add(key);
        }

        return list;
    }

    /// <summary>
    /// Collects player-owned (bought or taken-over) static town properties currently registered, for dedicated-server upkeep billing.
    /// </summary>
    internal void CollectOwnedNpcTownProperties(World world,
        List<(string Key, int Site, int Owner, string Record)> into)
    {
        foreach (var (key, p) in _properties)
        {
            if (Billable(world, p)) into.Add((key, p.Site, p.Owner, p.Building.BuildingId));
        }
    }

    /// <summary>
    /// The same static property assessment inputs for a single house in Plots.
    /// </summary>
    internal (int Site, int Owner, string Record)? UpkeepHouse(World world, string key) =>
        _properties.TryGetValue(key, out var p) && Billable(world, p) ? (p.Site, p.Owner, p.Building.BuildingId) : null;

    /// <summary>
    /// A registered house with a player owner.
    /// </summary>
    static bool Billable(World world, Property p) => p.Taken && p.Owner >= 0 && world.Players.Of(p.Owner) is not null;

    /// <summary>
    /// Gives house <paramref name="building"/> to <paramref name="faction"/> as it stands (docs/simulation.md "Property transfer"): its owner, its
    /// rebuild site's, its own fixtures' and its item slots' (with the items lying in them), without the purchase's emptying, opening of the doors and
    /// turning private (<see cref="TakeOver"/>'s).
    /// </summary>
    internal void GiveHouse(World world, string building, int faction)
    {
        if (!_properties.TryGetValue(building, out var p)) return;

        if (p.Owner != faction)
        {
            p.Owner = faction;
            OwnersRevision++;
        }

        NoteGiven(world, p, faction);
        if (p.Construction is { } site) site.Owner = faction;
        GiveFixtures(building, faction);
        world.ItemSlots.TransferBuilding(world, p.Building, faction);
    }

    /// <summary>
    /// Transfers a town home building (house property or non-property houseable building such as a gatehouse) and its fixtures to
    /// <paramref name="faction"/> without emptying or opening doors.
    /// </summary>
    internal void GiveTownHome(World world, TownBuilding home, int faction)
    {
        if (faction < 0) return;

        if (_properties.TryGetValue(home.Key, out var p))
        {
            if (p.Owner != faction)
            {
                p.Owner = faction;
                OwnersRevision++;
            }

            if (p.Construction is { } site) site.Owner = faction;
        }

        GiveFixtures(home.Key, faction);
        world.ItemSlots.TransferBuilding(world, home, faction);
    }

    /// <summary>
    /// The fixtures of <paramref name="building"/> (its doors, own lock, beds, cages, containers, dummies) become <paramref name="faction"/>'s; the
    /// lists derived from their owners are made again.
    /// </summary>
    internal void GiveFixtures(string building, int faction)
    {
        bool levelChanged = false;
        foreach (var f in OfBuilding(building))
        {
            if (f.Owner == faction) continue;

            f.Owner = faction;
            if (f.Site >= 0) levelChanged = true;
        }

        if (levelChanged) OwnersRevision++;
        DropDerivedLists();
    }

    /// <summary>
    /// Puts town house <paramref name="building"/> up for sale again, after a city buyback or an admin reclaim.
    /// </summary>
    internal void ForSaleAgain(string building)
    {
        if (_properties.TryGetValue(building, out var p)) p.Purchased = false;
        _given.Set(building, false);
    }

    /// <summary>
    /// Whether a code mod gave the building to the player with its contents (<see cref="TakeOverBuilding"/>).
    /// </summary>
    public bool IsTakenOver(string building) => _properties.TryGetValue(building, out var p) && p.TakenOver;

    /// <summary>
    /// Whether a code mod took the building from its residents: given to the player (<see cref="TakeOverBuilding"/>) or made a ruin
    /// (<see cref="SetRuined"/>, condition 0). Its squads moved out to another house of their town, else to none
    /// (<see cref="MoveResidentsOut"/>), and one that comes into the world later does too.
    /// </summary>
    internal bool IsLostToMod(string building) => IsTakenOver(building) || _conditions.Of(building) <= 0;

    /// <summary>
    /// Whether a loaded save names the building as taken over (<see cref="TakenOverKey"/>).
    /// </summary>
    bool SavedTakenOver(string building) => Saved?.GetValueOrDefault(building)?.Bools.GetValueOrDefault(TakenOverKey) == true;

    /// <summary>
    /// The owner faction of property <paramref name="building"/>; null when it is no property.
    /// </summary>
    public int? PropertyOwner(string building) => _properties.TryGetValue(building, out var p) ? p.Owner : null;

    /// <summary>
    /// The faction owning <paramref name="building"/>: its property's owner, else the owner its doors were registered with; -1 for neither.
    /// </summary>
    public int OwnerOf(string building) => PropertyOwner(building) ?? DoorOwner(building);

    /// <summary>
    /// Where property <paramref name="building"/> stands; null when it is no property.
    /// </summary>
    internal Vector3? PropertyPosition(string building) => _properties.TryGetValue(building, out var p) ? p.Building.Position : null;

    /// <summary>
    /// Whether <paramref name="faction"/> owns a house in the town site <paramref name="site"/> (a registered site's properties only).
    /// </summary>
    public bool OwnsPropertyIn(int site, int faction)
    {
        if (site < 0 || faction < 0) return false;
        foreach (var p in _properties.Values)
            if (p.Site == site && p.Owner == faction) return true;
        return false;
    }

    /// <summary>
    /// Whether any human faction of <paramref name="humans"/> owns a house in the town site <paramref name="site"/>: <see cref="OwnsPropertyIn"/>
    /// for every faction in one pass over the properties.
    /// </summary>
    public bool HumanOwnsPropertyIn(int site, PlayerRoster humans)
    {
        if (site < 0) return false;
        foreach (var p in _properties.Values)
            if (p.Site == site && humans.Of(p.Owner) is not null) return true;
        return false;
    }

    /// <summary>
    /// The town site house <paramref name="building"/> stands in: a static town house's, else an admin-placed town house's
    /// (<see cref="BuildSite.TownBuilt"/>); null for any other building.
    /// </summary>
    internal int? TownSiteOf(World world, string building)
    {
        if (_properties.TryGetValue(building, out var p)) return p.Site;

        return world.Buildings.Find(building) is { TownBuilt: true } site ? site.TownSiteIndex : null;
    }

    /// <summary>
    /// The town houses: the static towns' properties, then the admin-placed ones (<see cref="BuildSite.TownBuilt"/>), in registration order.
    /// </summary>
    internal IEnumerable<string> TownHouses(World world)
    {
        foreach (string key in _properties.Keys) yield return key;

        foreach (var site in world.Buildings.All)
        {
            if (site.TownBuilt && !_properties.ContainsKey(site.Id)) yield return site.Id;
        }
    }

    /// <summary>
    /// Whether <paramref name="faction"/> owns the building: as its property's owner, else as owner of one of its fixtures.
    /// </summary>
    public bool OwnsBuilding(string building, int faction)
    {
        if (faction < 0) return false;
        if (_properties.TryGetValue(building, out var p)) return p.Owner == faction;

        return FixtureOwnedBy(building, faction);
    }

    /// <summary>
    /// Whether <paramref name="faction"/> owns one of the building's fixtures (looked through by index, allocating nothing).
    /// </summary>
    bool FixtureOwnedBy(string building, int faction)
    {
        var fixtures = OfBuilding(building);
        for (int i = 0; i < fixtures.Count; i++)
            if (fixtures[i].Owner == faction) return true;

        return false;
    }

    /// <summary>
    /// Whether a human faction owns the building (<see cref="OwnsBuilding"/>), other than <paramref name="except"/> (none by default):
    /// <see cref="OwnsBuilding"/> for every human faction in one pass over the property's owner or the building's fixtures.
    /// </summary>
    internal bool OwnedByHuman(World world, string building, int except = -1)
    {
        var humans = world.Players;
        if (_properties.TryGetValue(building, out var p)) return IsHumanOtherThan(humans, p.Owner, except);

        var fixtures = OfBuilding(building);
        for (int i = 0; i < fixtures.Count; i++)
            if (IsHumanOtherThan(humans, fixtures[i].Owner, except)) return true;

        return false;
    }

    /// <summary>
    /// Whether <paramref name="faction"/> is a human faction of <paramref name="humans"/> other than <paramref name="except"/> (a negative one
    /// never is).
    /// </summary>
    static bool IsHumanOtherThan(PlayerRoster humans, int faction, int except) => faction != except && humans.Of(faction) is not null;

    /// <summary>
    /// The building keys of the properties <paramref name="faction"/> owns, in registration order (deterministic, unlike
    /// <see cref="OwnedProperties"/>'s set). Cached: an engineer asks for its own and each ally's at every look for work.
    /// </summary>
    internal string[] OwnedPropertyKeys(int faction)
    {
        return OwnedBy(faction).Keys;
    }

    /// <summary>
    /// The building keys of the properties <paramref name="faction"/> owns (cached).
    /// </summary>
    public IReadOnlySet<string> OwnedProperties(int faction) => OwnedBy(faction).Set;

    /// <summary>
    /// The properties <paramref name="faction"/> owns, from <see cref="_ownedProperties"/>.
    /// </summary>
    OwnedKeys OwnedBy(int faction)
    {
        if (faction < 0) return OwnedKeys.None;

        return (_ownedProperties ?? IndexOwnedProperties()).GetValueOrDefault(faction, OwnedKeys.None);
    }

    /// <summary>
    /// Makes <see cref="_ownedProperties"/> unless another thread just did.
    /// </summary>
    Dictionary<int, OwnedKeys> IndexOwnedProperties()
    {
        lock (_ownedPropertiesLock)
        {
            if (_ownedProperties is { } made) return made;

            _ownedBefore = _properties
                .GroupBy(p => p.Value.Owner, p => p.Key)
                .ToDictionary(g => g.Key, g => KeptOrNew(g.Key, [.. g]));

            return _ownedProperties = _ownedBefore;
        }
    }

    /// <summary>
    /// The lists of <paramref name="faction"/>, which owns <paramref name="keys"/>: the ones it had while the keys are the same.
    /// </summary>
    OwnedKeys KeptOrNew(int faction, string[] keys)
    {
        if (_ownedBefore.TryGetValue(faction, out var before) && before.Keys.AsSpan().SequenceEqual(keys)) return before;

        return new OwnedKeys(keys, keys.ToHashSet(StringComparer.Ordinal));
    }

    /// <summary>
    /// The building keys of the properties a played faction owns, any player's (cached): what another player's faction may not build in.
    /// </summary>
    internal IReadOnlySet<string> PlayedProperties(World world)
    {
        int roster = world.Players.Version;
        if (_playedProperties is { } cached && cached.Roster == roster) return cached.Keys;

        var keys = _properties
            .Where(p => world.Players.IsPlayed(p.Value.Owner))
            .Select(p => p.Key)
            .ToHashSet(StringComparer.Ordinal);
        _playedProperties = (keys, roster);
        return keys;
    }

    /// <summary>
    /// Drops the lists built from the properties' owners (<see cref="OwnedProperties"/>, <see cref="OwnedPropertyKeys"/>,
    /// <see cref="PlayedProperties"/>).
    /// </summary>
    void DropOwnedLists()
    {
        _ownedProperties = null;
        _playedProperties = null;
    }

    /// <summary>
    /// The first town house <paramref name="faction"/> owns that can be the player's home (<see cref="Meitou.Simulation.Player.PlayerHome"/>:
    /// it has an interior; a property is never a gate or a wall), by key, or null.
    /// </summary>
    public string? FirstHome(int faction)
    {
        string? first = null;
        foreach (string key in OwnedPropertyKeys(faction))
        {
            if (!_properties[key].Building.HasInterior) continue;
            if (first is null || string.CompareOrdinal(key, first) < 0) first = key;
        }

        return first;
    }

    /// <summary>
    /// The templates of the squads that took a building as their home since the boot or the load, by building key (<see cref="StampResidents"/>).
    /// </summary>
    readonly Dictionary<string, string> _residentStamps = new(StringComparer.Ordinal);

    /// <summary>
    /// The squad template <paramref name="b"/> carries now (the original's <c>Building+0xf0</c>; "" none), saved as its <c>residents template</c>
    /// and <c>squad template</c>: the last squad's that took it as home (<see cref="StampResidents"/>), else a town override's housing, else a
    /// loaded save's, else the boot's housing (<see cref="TownBuilding.ResidentsTemplate"/>).
    /// </summary>
    public string ResidentsTemplate(TownBuilding b) => ResidentsTemplate(b, b.Key);

    /// <summary>
    /// Uses the same resolved runtime key as the owner lookup when collecting map demographics.
    /// </summary>
    internal string ResidentsTemplate(TownBuilding b, string key) =>
        _residentStamps.TryGetValue(key, out string? stamped) ? stamped
        : b.Naming is { } naming ? naming.SquadTemplate
        : Saved?.GetValueOrDefault(key)?.Strings.GetValueOrDefault(ResidentRuins.ResidentsTemplateKey) ?? b.ResidentsTemplate;

    /// <summary>
    /// The squad template <paramref name="b"/>, of town <paramref name="site"/>, was housed for, whose goods it holds ("" none): the one it
    /// carries (<see cref="ResidentsTemplate"/>), or, when that is only a housemate's (its guards made again after the home's own squad), the
    /// template among its town's residents that names it in its <c>housemates</c>; of several, the one the building was last assigned or housed
    /// with, else the first. A town override's housing and the town's default resident are homes of their own too. The one way to read what fills
    /// a home's containers; never take <see cref="ResidentsTemplate"/> for it.
    /// </summary>
    public string HomeTemplate(PopulationData data, int site, TownBuilding b)
    {
        string carried = ResidentsTemplate(b);
        return carried.Length == 0 ? carried : HostResidentOf(data, site, b, carried);
    }

    /// <summary>
    /// Resolves <paramref name="templateId"/> on building <paramref name="buildingKey"/> in town <paramref name="site"/> to the town resident
    /// template that lists it in <c>housemates</c>, or returns <paramref name="templateId"/> unchanged when it is already a direct resident, the
    /// naming template, the default resident, or has no owning resident template in that town.
    /// </summary>
    internal string HostResidentOf(PopulationData data, int site, string buildingKey, string templateId)
    {
        if (templateId.Length == 0 || site < 0 || site >= data.Sites.Count) return templateId;

        var b = data.Sites[site].Buildings.FirstOrDefault(x => x.Key == buildingKey);
        return HostResidentOf(data, site, b, templateId);
    }

    /// <summary>
    /// <see cref="HostResidentOf(PopulationData, int, string, string)"/> for a known building <paramref name="b"/>.
    /// </summary>
    string HostResidentOf(PopulationData data, int site, TownBuilding? b, string templateId)
    {
        if (IsDirectResident(data, site, b, templateId, out var residents)) return templateId;

        string? assigned = b is not null ? RecordOf(b.Key)?.Template : null, first = null;
        foreach (var entry in residents)
        {
            if (data.Db.Find(entry.Id) is not { } r || !ResidentHomes.IsTemplate(r)) continue;
            if (!r.GetReferences("housemates").Any(m => m.TargetStringId == templateId)) continue;
            if (entry.Id == assigned || entry.Id == b?.ResidentsTemplate) return entry.Id;

            first ??= entry.Id;
        }

        return first ?? templateId;
    }

    /// <summary>
    /// Whether <paramref name="candidateId"/> is a housemate template (not a direct resident, naming template, or default resident of town
    /// <paramref name="site"/>) listed in <paramref name="host"/>'s <c>housemates</c>.
    /// </summary>
    internal bool IsHousemateOf(PopulationData data, int site, string buildingKey, string candidateId, SquadTemplate host)
    {
        if (candidateId.Length == 0 || candidateId == host.Id || site < 0 || site >= data.Sites.Count) return false;
        if (!host.Housemates.Any(m => m.Id == candidateId)) return false;

        var b = data.Sites[site].Buildings.FirstOrDefault(x => x.Key == buildingKey);
        return !IsDirectResident(data, site, b, candidateId, out _);
    }

    /// <summary>
    /// Whether <paramref name="templateId"/> is listed in town <paramref name="site"/>'s residents, is its default resident, or matches
    /// <paramref name="b"/>'s naming template.
    /// </summary>
    static bool IsDirectResident(PopulationData data, int site, TownBuilding? b, string templateId, out List<RecordLink> residents)
    {
        int faction = data.FactionOfSite(site);
        var (town, owner) = (data.Sites[site].Town, faction >= 0 ? data.FactionRecord(faction) : null);
        residents = ResidentHomes.Entries(town, owner);
        return residents.Exists(e => e.Id == templateId)
            || b?.Naming?.SquadTemplate == templateId
            || ResidentHomes.DefaultResident(town, owner)?.Id == templateId;
    }

    /// <summary>
    /// A squad of <paramref name="templateId"/> made from its template takes <paramref name="home"/> as its home: the building carries its template
    /// from now on, whoever's it carried (<c>FUN_140553210</c>, Verified: the squad factory calls it each time it makes a squad's members, so a
    /// housemate squad made after the home's own leaves the building with the housemate's).
    /// </summary>
    public void StampResidents(TownBuilding home, string templateId) => _residentStamps[home.Key] = templateId;

    /// <summary>
    /// Writes the template each town building carries into its saved record, as <c>residents template</c> and <c>squad template</c> (the original
    /// writes the same id under both, Observed: all 18518 building states of the save METARU). A building whose template is not its record's loses
    /// the record's <c>residents</c> handle, which named the squad of the old one; the platoon writer names the new squad
    /// (<c>SaveCapture</c>).
    /// </summary>
    public void WriteResidents(PopulationData data, IReadOnlyDictionary<string, FcsRecord> states)
    {
        foreach (var b in data.Sites.SelectMany(s => s.Buildings))
        {
            if (!states.TryGetValue(b.Key, out var state)) continue;

            string template = ResidentsTemplate(b);
            if (state.Strings.GetValueOrDefault(ResidentRuins.ResidentsTemplateKey, "") != template || Saved?.ContainsKey(b.Key) != true)
                Hand.Null.Write(state, "residents");

            state.Strings[ResidentRuins.ResidentsTemplateKey] = template;
            state.Strings[ResidentRuins.SquadTemplateKey] = template;
        }
    }

    /// <summary>
    /// The owner a loaded save names for a town building, when it is to be believed: null for no saved owner, a faction that is not loaded, or one
    /// that is only the level data's string and not the player's. The original saves the live owner, which the housing has set
    /// (<see cref="PopulationData.LevelOwnerOf"/>; Observed: all 3244 town buildings of the save METARU hold that rule's owner), while Meitou's
    /// saves before <see cref="WriteOwners"/> kept the level's string, which names the wrong faction for a home of another faction's residents.
    /// </summary>
    public int? SavedOwner(PopulationData data, TownBuilding b)
    {
        if (Saved?.GetValueOrDefault(b.Key)?.Strings.GetValueOrDefault(OwnerKey) is not { Length: > 0 } id) return null;
        if (data.FactionIndex(id) is not (>= 0 and var faction)) return null;

        return faction != data.PlayerFaction && id == b.OwnerFactionId ? null : faction;
    }

    /// <summary>
    /// The faction that owns a town building now: its property's owner, else its fixtures', else a loaded save's (<see cref="SavedOwner"/>), else
    /// the housing's (<see cref="PopulationData.LevelOwnerOf"/>).
    /// </summary>
    public int OwnerNow(PopulationData data, TownBuilding b, int townFaction) =>
        LiveOwner(b.Key)
        ?? SavedOwner(data, b)
        ?? data.LevelOwnerOf(b, townFaction);

    /// <summary>
    /// The owner this world has given a building: its property's, else its fixtures'; null when it has neither. A building without fixtures has its
    /// owner only in its property.
    /// </summary>
    int? LiveOwner(string building) => PropertyOwner(building) ?? OfBuilding(building).FirstOrDefault()?.Owner;

    /// <summary>
    /// Writes each town building's owner into its saved record as <c>owner faction ID</c>: the original saves the live owner, not the level's
    /// string (Observed: the save METARU has Sho-Battai's Slave Shop as the Slave Traders', where its level state names the Tech Hunters). The
    /// player's buildings keep what <see cref="WriteProperty"/> and the level gave them, but in a town a code mod claimed for it, whose level names
    /// another. A clan's town leaves none, as a clan is not in the original's files: the town's owner is theirs. One its town's owner was given
    /// apart from the town is marked (<see cref="GivenBuildings"/>).
    /// </summary>
    public void WriteOwners(PopulationData data, IReadOnlyDictionary<string, FcsRecord> states)
    {
        foreach (var site in data.Sites)
        {
            int townFaction = data.FactionOfSite(site.Index);
            foreach (var b in site.Buildings)
            {
                if (!states.TryGetValue(b.Key, out var state)) continue;

                int owner = OwnerNow(data, b, townFaction);
                bool named = owner != data.PlayerFaction || owner == townFaction && site.Claim?.Faction is not null;
                if (named && (uint)owner < (uint)data.Factions.Count) state.Strings[OwnerKey] = data.FactionRecord(owner).Id;
                else if (owner == townFaction && data.Relations.IsClan(owner)) state.Strings.Remove(OwnerKey);

                GivenBuildings.Write(state, owner == townFaction && _given.Contains(b.Key));
            }
        }
    }

    /// <summary>
    /// The buildings the human owners of towns were given apart from their town.
    /// </summary>
    readonly GivenBuildings _given = new();

    /// <summary>
    /// Reads a loaded save's buildings given apart from their town, once the towns have their owners and before anything asks who was given one.
    /// </summary>
    internal void GivenFromSave(World world, PopulationData data)
    {
        if (Saved is { } saved) _given.Read(world, data, saved);
    }

    /// <summary>
    /// A property was given to <paramref name="faction"/> (bought, taken over, handed on): marked when the faction's own town holds it.
    /// </summary>
    void NoteGiven(World world, Property p, int faction) =>
        _given.Set(p.Building.Key, world.Players.Of(faction) is not null && p.Data.FactionOfSite(p.Site) == faction);

    /// <summary>
    /// A town has another owner, <paramref name="was"/> the one before. When a code mod's claim changed (<paramref name="claim"/>), what a human
    /// faction had only with the town is no one's until the change's own step gives it its new owner. Returns the buildings a human faction keeps,
    /// for <see cref="TownOwnerSettled"/>; null when no human faction owns the town now.
    /// </summary>
    internal HashSet<string>? TownOwnerChanging(World world, PopulationData data, int site, int was, bool claim)
    {
        int now = data.FactionOfSite(site);
        if (was == now) return null;
        if (claim && world.Players.Of(was) is not null) GiveUpTown(world, data, site, was, now);

        _given.Forget(data.Sites[site]);
        if (world.Players.Of(now) is null) return null;

        return data.Sites[site].Buildings
            .Where(b => HumanOwned(data, site, b, world))
            .Select(b => b.Key)
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// The change is made: what the town's new human owner had before is marked as given apart from the town, and in a town it has by a code mod's
    /// claim (<paramref name="claim"/>) a ruin it got with it is its to rebuild. <paramref name="kept"/>: <see cref="TownOwnerChanging"/>'s answer.
    /// </summary>
    internal void TownOwnerSettled(World world, PopulationData data, int site, HashSet<string>? kept, bool claim)
    {
        if (kept is null) return;

        int now = data.FactionOfSite(site);
        foreach (var b in data.Sites[site].Buildings)
        {
            if (OwnerNow(data, b, now) != now) continue;

            if (kept.Contains(b.Key)) _given.Set(b.Key, true);
            else if (claim && _properties.TryGetValue(b.Key, out var p)) RegisterTownConstruction(world, p);
        }
    }

    /// <summary>
    /// The buildings <paramref name="was"/> had only with the town leave it: no one's, its windows on them, on what stands in them and on the town's
    /// camp closed.
    /// </summary>
    void GiveUpTown(World world, PopulationData data, int site, int was, int now)
    {
        PropertyTransfers.Leave(world, was, world.NestBuildings.Of(NestBuildings.TownCamp(site)).SelectMany(CampWindowIds)
            .ToHashSet(StringComparer.Ordinal));
        var lost = data.Sites[site].Buildings.Where(b => HadWithTown(data, b, was, now)).ToList();
        if (lost.Count == 0) return;

        PropertyTransfers.Leave(world, was, lost.SelectMany(WindowIds).ToHashSet(StringComparer.Ordinal));
        SetTownOwners(world, data, site, lost.Select(b => (b, -1)));
        OwnersRevision++;
        DropDerivedLists();
    }

    /// <summary>
    /// Whether <paramref name="was"/> has town building <paramref name="b"/> only through the town it owned: it is the town's, neither bought, taken
    /// over nor given apart from it.
    /// </summary>
    bool HadWithTown(PopulationData data, TownBuilding b, int was, int now)
    {
        if (_given.Contains(b.Key) || SavedTakenOver(b.Key)) return false;
        if (_properties.TryGetValue(b.Key, out var p) && p.Taken) return false;

        return OwnerNow(data, b, was) == was && data.LevelOwnerOf(b, was) == was && data.LevelOwnerOf(b, now) != was;
    }

    /// <summary>
    /// Whether town building <paramref name="b"/> is its owner's only with the town, which a code mod claimed for that owner
    /// (<see cref="HadWithTown"/>): whoever lives there keeps the home (docs/modding.md "Town claims").
    /// </summary>
    internal bool OnlyWithClaim(PopulationData data, int site, TownBuilding b)
    {
        if ((uint)site >= (uint)data.Sites.Count || data.Sites[site] is not { Claim.Faction: not null } town) return false;

        int before = town.Version.Faction is { } id ? data.FactionIndex(id) : -1;
        return HadWithTown(data, b, data.FactionOfSite(site), before);
    }

    /// <summary>
    /// The ids an open window can name at town building <paramref name="b"/>: its own, its fixtures' and its machines'.
    /// </summary>
    IEnumerable<string> WindowIds(TownBuilding b) =>
        OfBuilding(b.Key).Select(f => f.Id)
            .Concat(b.LayoutBuildings.Select(piece => Production.ProductionSystem.TownWorkPrefix + piece.Id))
            .Append(Production.ProductionSystem.TownWorkId(b))
            .Append(b.Key);

    /// <summary>
    /// The ids an open window can name at camp piece <paramref name="piece"/>: its own, its fixtures' and its machine's.
    /// </summary>
    IEnumerable<string> CampWindowIds(NestPiece piece) =>
        OfBuilding(piece.Id).Select(f => f.Id).Append(Production.ProductionSystem.TownWorkPrefix + piece.Id).Append(piece.Id);

    /// <summary>
    /// Writes every renamed town building's custom name into its saved record (<see cref="CustomNameKey"/>), and drops the key from registered
    /// properties whose custom name was cleared.
    /// </summary>
    public void WriteCustomNames(IReadOnlyDictionary<string, FcsRecord> states)
    {
        foreach (var (key, name) in _customNames)
        {
            if (states.TryGetValue(key, out var state)) state.Strings[CustomNameKey] = name;
        }

        foreach (string key in _properties.Keys)
        {
            if (!_customNames.ContainsKey(key) && states.TryGetValue(key, out var state)) state.Strings.Remove(CustomNameKey);
        }
    }

    /// <summary>
    /// The price of a property for the player; null when it is not for sale to the player (unowned, the player's, bought, in a town of the player's
    /// or hostile owner, or of a type that sells none).
    /// </summary>
    public long? SalePrice(string building, int player)
    {
        if (player < 0 || !_properties.TryGetValue(building, out var p) || p.Owner < 0 || p.Owner == player || p.Purchased)
            return null;

        if (Progression.HubDistrict.IsPublic(p.Building) || MunicipalShacks.Contains(building)) return null;

        var data = p.Data;
        if (data.Sites[p.Site].Town.Type is not (TownType.Outpost or TownType.Town or TownType.Village)
            || data.FactionOfSite(p.Site) == player || data.Relations.IsHostile(p.Owner, player)) return null;
        var saved = Saved?.GetValueOrDefault(building);
        var state = p.Building.LevelState;

        // FUN_14029c500 (Verified): a building that carries no template is for sale, else its template's `sell home` decides.
        // It also requires a real interior (Interior+0x2c clear, docs/game/ui-screens.md): blank-interior platforms are never for sale.
        bool sale = data.Db.Find(ResidentsTemplate(p.Building))?.GetBool("sell home") ?? true;
        bool inside = saved is not null ? saved.Bools.GetValueOrDefault("is inside building") : state?.GetBool("is inside building") ?? false;
        if (!sale || inside || data.Db.Find(p.Building.BuildingId) is not { } record
            || !InteriorVolume.HasRealInterior(data.Db, record))
        {
            return null;
        }

        return HousePrice(data, record, data.FactionRecord(p.Owner).Id, RuinOrUnfinished(p.Building));
    }

    /// <summary>
    /// The purchase price of an admin-placed town-owned house site (<see cref="BuildSite.TownBuilt"/>) for <paramref name="buyer"/>; null when it is
    /// not for sale to that faction.
    /// </summary>
    public long? SalePriceForSite(World world, PopulationData? data, BuildSite site, int buyer)
    {
        if (buyer < 0 || !site.TownBuilt || site.LevelPlacement is not null || site.Parent is not null || site.Owner < 0
            || world.Players.IsPlayed(site.Owner) || data is null || data.Relations.IsHostile(site.Owner, buyer))
            return null;

        if (data.Db.Find(site.Record) is not { } record || record.GetBool("is wall gate") || record.GetBool("links together")
            || !IsHouse(data.Db, record, _functions) || !InteriorVolume.HasRealInterior(data.Db, record))
        {
            return null;
        }

        return HousePrice(data, record, data.FactionId(site.Owner), RuinOrUnfinished(site));
    }

    /// <summary>
    /// Quote the NPC owner and the price the city would charge for the same building in its current condition.
    /// </summary>
    internal (int City, long Price)? CityPrice(World world, PopulationData data, string building, int seller)
    {
        if (_properties.TryGetValue(building, out var p))
        {
            if (!p.Purchased || p.TakenOver || p.Owner != seller || data.Db.Find(p.Building.BuildingId) is not { } record) return null;

            int town = data.FactionOfSite(p.Site);
            if (world.Players.IsPlayed(town)) return null;

            int owner = data.LevelOwnerOf(p.Building, town);
            if (owner < 0 || world.Players.IsPlayed(owner)) return null;

            long? price = HousePrice(data, record, data.FactionRecord(owner).Id, RuinOrUnfinished(p.Building));
            return price is > 0 ? (owner, price.Value) : null;
        }

        if (world.Buildings.Find(building) is not { TownBuilt: true, LevelPlacement: null, Container: null } site) return null;
        if (site.Owner != seller || site.TownSiteIndex < 0 || !PropertyScope.IsHouseRecord(world, site.Record)) return null;

        int city = data.FactionOfSite(site.TownSiteIndex);
        if (city < 0 || world.Players.IsPlayed(city) || data.Db.Find(site.Record) is not { } house) return null;

        long? value = HousePrice(data, house, data.FactionId(city), RuinOrUnfinished(site));
        return value is > 0 ? (city, value.Value) : null;
    }

    /// <summary>
    /// Whether a town building is a ruin, or was one and is not rebuilt yet: a house has the ruin's price then (<see cref="HousePrice"/>).
    /// </summary>
    internal bool RuinOrUnfinished(TownBuilding b) => PropertySite(b.Key) is { } rebuild ? RuinOrUnfinished(rebuild) : IsDestroyed(b);

    /// <summary>
    /// Whether a house's site has the ruin's price. An unfinished one has it too (engine choice; the original sells none): the first hour of work
    /// ends the ruin, and a city would buy a hardly begun house back for more than it asked.
    /// </summary>
    static bool RuinOrUnfinished(BuildSite site) => site.Destroyed || !site.Complete;

    /// <summary>
    /// Shared price for purchases and city buybacks. Apply the same faction multiplier and ruin discount in both directions.
    /// </summary>
    static long? HousePrice(PopulationData data, GameRecord record, string? factionId, bool destroyed)
    {
        float multiplier = factionId is null ? 1 : data.Db.Find(factionId)?.GetFloat("building cost mult", 1) ?? 1;
        float price = (destroyed ? 0.375f : 1f) * BuildingBuildData.From(record).Target * multiplier * 400;
        return float.IsFinite(price) && price >= 0 && price <= int.MaxValue ? (long)price : null;
    }

    /// <summary>
    /// Buys a town house at its quoted price (docs/simulation.md "Town house purchases"): it becomes the player's and private, with what an earlier
    /// owner built in it (<see cref="Construction.PropertyTransfers.GiveContents"/>), its own furniture and
    /// loose items go (<see cref="EmptyInterior"/>, <see cref="Meitou.Simulation.Items.ItemSlots.EmptyBuilding"/>), so does its residents' camp
    /// (<see cref="ClearCamp"/>), and the squads living in it move out (<see cref="Meitou.Simulation.Ai.AiSystem.Evict"/>). Also handles buying
    /// admin-placed town-owned house sites (<see cref="BuildSite.TownBuilt"/>).
    /// </summary>
    public void Buy(World world, BuyBuilding order)
    {
        if (world.Players.SeatOf(order)?.Faction is not { } buyer) return;

        if (!_properties.ContainsKey(order.Building))
        {
            BuyTownSite(world, order, buyer);
            return;
        }

        if (SalePrice(order.Building, buyer.Index) is not { } price || price != order.Price) return;
        if (!PayTown(world, order, buyer, price)) return;

        Purchase(world, _properties[order.Building], buyer.Index);
    }

    /// <summary>
    /// Takes <paramref name="price"/> from <paramref name="buyer"/> for the house <paramref name="order"/> names, paid to its town; false, with the
    /// buyer told, when the server's house limit or its money refuses.
    /// </summary>
    static bool PayTown(World world, BuyBuilding order, PlayerFaction buyer, long price)
    {
        if (HouseCap.Refuses(world, order.Building, buyer.Index, order)) return false;
        if (buyer.Money < price)
        {
            world.Post(buyer, Loc.Tr("You can't afford that."));
            return false;
        }

        buyer.Money -= price;
        if (price > 0)
            world.Economy?.Record(world, Trading.EconomyEvent.Cash(world.Tick, Trading.EconomyFlowKind.Outflow,
                Trading.EconomySource.BuildingPurchase, price, buyer.Index, -1));
        return true;
    }

    /// <summary>
    /// Buys an admin-placed town-owned house site (<see cref="BuildSite.TownBuilt"/>) at its quoted price.
    /// </summary>
    void BuyTownSite(World world, BuyBuilding order, PlayerFaction buyer)
    {
        if (world.Buildings.Find(order.Building) is not { } site) return;

        var data = _usableData ?? world.SystemOf<PopulationSystem>()?.Data;
        if (SalePriceForSite(world, data, site, buyer.Index) is not { } price || price != order.Price) return;
        if (!PayTown(world, order, buyer, price)) return;

        site.Owner = buyer.Index;
        site.Public = false;
        GiveFixtures(site.Id, buyer.Index);
        PropertyTransfers.GiveContents(world, site.Id, buyer.Index);
        foreach (var f in OfBuilding(site.Id).ToList()) OpenDoor(f);

        world.Buildings.Changed();
        string name = site.CustomName ?? world.ShownName("place", site.Record, site.Name);
        world.Post(buyer, Loc.Tr("Bought {1} for c.{2,num}.", name, price));
    }

    /// <summary>
    /// The purchase's change, paid or not: the house becomes <paramref name="faction"/>'s (<see cref="TakeOver"/>), is emptied, loses its residents'
    /// camp, and the squads living in it move out.
    /// </summary>
    void Purchase(World world, Property p, int faction)
    {
        string key = p.Building.Key;
        bool ruin = IsDestroyed(p.Building);
        p.Purchased = true;
        _resetBuildings.Remove(key);
        _transferredOwners.Remove(key);
        _rebuilt.Remove(key);
        TakeOver(world, p, faction);
        PropertyTransfers.GiveContents(world, key, faction);

        world.ItemSlots.EmptyBuilding(world, p.Building);
        EmptyInterior(world, key, spill: false);
        ClearCamp(world, p, ruin);
        world.SystemOf<Ai.AiSystem>()?.EvictFromBought(world, key);
    }

    /// <summary>
    /// Gives a town building to the player without emptying it (docs/modding.md "Taking over buildings"; engine API, not in the original): the
    /// purchase's ownership change at no cost (<see cref="TakeOver"/>), the loose items inside pass to the player, its residents' camp goes, the
    /// squads living in it move out and a shop squad of it loses its containers. A ruined house has nothing to keep and is taken as bought. False,
    /// changing nothing, in the parallel phase, for a building of no town in the world, the player's, a wall or gate, and a ruin that is no house.
    /// </summary>
    public bool TakeOverBuilding(World world, string building)
    {
        int faction = world.Player.Faction;   // a code mod's call is the first player's
        if (world.Characters.Phase == TablePhase.Parallel || TakeableProperty(world, building, faction) is not { } p) return false;
        if (IsDestroyed(p.Building))
        {
            Purchase(world, p, faction);
            return true;
        }

        p.TakenOver = true;
        _transferredOwners.Remove(building);
        TakeOver(world, p, faction);
        PropertyTransfers.GiveContents(world, building, faction);

        world.ItemSlots.TransferBuilding(world, p.Building, p.Owner);
        ClearCamp(world, p, ruin: false);
        MoveResidentsOut(world, building);
        return true;
    }

    /// <summary>
    /// The squads living in a building that is no longer theirs move out (<see cref="Ai.AiSystem.Evict"/>: another house of their town for sale,
    /// else none) and a shop over its stock containers moves to their new home's, else to a squad stock, its fill count and restock time kept
    /// (<see cref="Trading.TradeSystem.LoseBuilding"/>): a building a code mod took over or ruined.
    /// </summary>
    void MoveResidentsOut(World world, string building)
    {
        world.SystemOf<Ai.AiSystem>()?.Evict(world, building);
        Trading.TradeSystem.LoseBuilding(world, building);
    }

    /// <summary>
    /// The property <see cref="TakeOverBuilding"/> takes: the building's, else one made now for a standing building of a registered town that is no
    /// gate or wall; null when there is none or the player has it already.
    /// </summary>
    Property? TakeableProperty(World world, string building, int player)
    {
        if (player < 0) return null;
        if (_properties.TryGetValue(building, out var known)) return known.Taken || known.Owner == player ? null : known;
        if (RegisteredBuilding(world, building) is not var (data, site, b) || IsDestroyed(b) || OwnsBuilding(building, player)) return null;
        if (data.Db.Find(b.BuildingId) is not { } record || record.GetBool("is wall gate") || record.GetBool("links together")) return null;

        var p = new Property(data, site, b, OwnerOf(building));
        _properties[building] = p;
        DropOwnedLists();
        if (!_byBuilding.ContainsKey(building)) IndexBuilding(building, []);   // so a save writes it (WriteBuilding)
        return p;
    }

    /// <summary>
    /// The population data, town site and building of <paramref name="building"/> in a registered town; null when no registered town has it.
    /// </summary>
    (PopulationData Data, int Site, TownBuilding Building)? RegisteredBuilding(World world, string building)
    {
        if ((_usableData ?? world.SystemOf<PopulationSystem>()?.Data) is not { } data) return null;

        foreach (int site in _sites)
        {
            if (site >= data.Sites.Count) continue;
            if (data.Sites[site].Buildings.FirstOrDefault(b => b.Key == building) is { } found) return (data, site, found);
        }

        return null;
    }

    /// <summary>
    /// The bought house's share of its town's camp goes, as the original's purchase (<c>FUN_1407ad6c0</c>, <c>FUN_140928ee0</c>,
    /// <c>FUN_1408146f0</c>; docs/formats/zones.md "Nest debris and loot"): when its residents' nest stands, the pieces standing on the house
    /// (its interior objects there), sleepers let out first, and the camp's debris meshes within the radius of the house's bounding box, as it
    /// was when bought (<paramref name="ruin"/>), of its position. The pieces on the ground beside it stay.
    /// </summary>
    void ClearCamp(World world, Property p, bool ruin)
    {
        var b = p.Building;
        float radius = p.Data.Sight?.BoundsRadius(b, ruin) ?? 0;
        var gone = world.NestBuildings.ClearHome(b.Key, new Vector2(b.Position.X, b.Position.Z), radius);
        if (gone.Count > 0) UnregisterNestBuildings(world, gone);
    }

    /// <summary>
    /// The bought or taken-over building's owner, fixtures and public flag become the player's; a ruin becomes the player's construction site.
    /// </summary>
    void TakeOver(World world, Property p, int faction)
    {
        string key = p.Building.Key;
        if (p.Owner != faction)
        {
            p.Owner = faction;
            OwnersRevision++;
        }

        NoteGiven(world, p, faction);
        if (p.Construction is { } rebuild) rebuild.Owner = faction;   // a house sold back to its city keeps its rebuild site
        bool ruin = IsDestroyed(p.Building);
        GiveFixtures(key, p.Owner);

        // Every door is opened (FUN_1407ad6c0 calls FUN_140297040, from closed; Verified); the sleepers leave their beds with the interior's emptying
        // below.
        foreach (var f in OfBuilding(key).ToList()) OpenDoor(f);
        DropDerivedLists();
        SetPublic(key, false);
        RegisterTownConstruction(world, p, ruin);

        // Whole again, but the mark of a ruin a mod stood up stays: once the building is back with its city, a load must not ruin it again. A
        // taken-over building without a site keeps its listing, as after a load: the host shows the layout a town version gave it, and a save
        // writes its names.
        _conditions.Set(key, 1);
        if (!p.TakenOver || p.Construction is not null) Unlist(key);
        if (!ruin && Saved?.GetValueOrDefault(key) is { } saved) saved.Bools["destroyed"] = false;   // a town override stood it up since the load
    }

    /// <summary>
    /// A town replaced (docs/game/factions-squads-towns.md "Town overrides"): its buildings that are no human faction's go back to their level owner
    /// under the town's new faction. Those in the town's own zone also lose their saved state, as the original drops it from the zone file
    /// (<c>FUN_1409fe340</c>): they are registered again as the level has them (locks, doors, contents), and a held character is bound to its cage or
    /// bed again. Before that its new faction's building swaps are taken (<see cref="SwapBuildings"/>). The replacement's homes in every zone are
    /// furnished anew (<see cref="IsRebuilt"/>). A town not registered yet takes all of that when it is.
    /// </summary>
    public void TownReplaced(World world, PopulationData data, int site)
    {
        var town = data.Sites[site];
        ClearKeptBuildings(town);
        var swapped = SwapBuildings(world, data, site, reset: true);
        var reset = town.Buildings
            .Where(b => b.Zone == town.Zone && !HumanOwned(data, site, b, world))
            .Select(b => b.Key)
            .ToHashSet(StringComparer.Ordinal);
        var rebuilt = HousedHomes(world, data, site);
        foreach (string key in rebuilt) MarkRebuilt(key);
        var relaid = reset
            .Union(rebuilt)
            .Union(swapped)
            .ToHashSet(StringComparer.Ordinal);
        RelayTown(world, data, site, relaid);
        ApplyTownRuins(world, data, site, reset, housed: true);
        ResetState(data, site, reset);
        if (!_sites.Contains(site))
        {
            TransferTownOwners(world, data, site);   // the saved owners of its other zones' buildings
            return;
        }

        RegisterAgain(world, data, site, reset, rebuilt);
        OwnersRevision++;
        Bind(world);
        DropDerivedLists();
    }

    /// <summary>
    /// The keys of a replaced town's homes that are no human faction's, in all its zones: the original's housing pass houses the replacement's
    /// residents in the town's buildings wherever they stand (<c>FUN_1409370d0</c>), each home through <c>FUN_14092e4b0</c>, which clears its
    /// interior and lays it out from the template's names.
    /// </summary>
    HashSet<string> HousedHomes(World world, PopulationData data, int site)
    {
        var players = data.PlayerOwnedIn(world, site);
        return HomesIn(world, data, site, data.Sites[site].Buildings).Keys
            .Where(key => !players.Contains(key))
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// The own zone's buildings <paramref name="reset"/> lose their saved state, their residents' stamps and the condition code mods' damage left,
    /// and are listed as reset with their level owner.
    /// </summary>
    void ResetState(PopulationData data, int site, HashSet<string> reset)
    {
        var town = data.Sites[site];
        int townFaction = data.FactionOfSite(site);
        if (Saved is { } saved && reset.Any(saved.ContainsKey))
            Saved = saved.Where(s => !reset.Contains(s.Key)).ToDictionary(s => s.Key, s => s.Value, StringComparer.Ordinal);
        foreach (string key in reset)
        {
            _residentStamps.Remove(key);
            _conditions.Forget(key);
            if (_customNames.Remove(key)) CustomNamesRevision++;
        }

        foreach (var b in town.Buildings)
        {
            if (!reset.Contains(b.Key)) continue;

            _transferredOwners.Remove(b.Key);
            _resetBuildings[b.Key] = (b, data, data.LevelOwnerOf(b, townFaction));
        }
    }

    /// <summary>
    /// A registered town's buildings after its override: the reset ones registered again as the level has them, the homes furnished anew in other
    /// zones registered again with their saved state but new objects (<see cref="Rebuild"/>), and every one that is no human faction's handed to its
    /// level owner with its fixtures and item slots.
    /// </summary>
    void RegisterAgain(World world, PopulationData data, int site, HashSet<string> reset, HashSet<string> rebuilt)
    {
        var town = data.Sites[site];
        int townFaction = data.FactionOfSite(site);
        foreach (var b in town.Buildings)
        {
            if (reset.Contains(b.Key))
            {
                Unregister(world, b.Key);
                _properties.Remove(b.Key);   // its rebuild site went with the housing (SetRuin)
                RegisterBuilding(world, data, site, b, townFaction);
                world.ItemSlots.PlaceBuilding(world, data, site, b);   // a house stood up again has its slots back
            }
            else if (HumanOwned(data, site, b, world)) continue;
            else if (rebuilt.Contains(b.Key)) Rebuild(world, data, site, b, townFaction);

            int owner = data.LevelOwnerOf(b, townFaction);
            if (_properties.TryGetValue(b.Key, out var p))
            {
                p.Owner = owner;
                if (p.Construction is { } rebuild) rebuild.Owner = owner;
            }

            GiveFixtures(b.Key, owner);
            world.ItemSlots.TransferBuilding(world, b, owner);
        }
    }

    /// <summary>
    /// A home outside the replaced town's zone furnished anew: registered again from its saved state, which keeps its doors and own lock while its
    /// layout's objects start new (<see cref="Restore"/>), its doors as they stand now; its item slots go with their items and its layout's come
    /// (<c>FUN_14054f4d0</c> destroys the interior's item groups).
    /// </summary>
    void Rebuild(World world, PopulationData data, int site, TownBuilding b, int townFaction)
    {
        var old = OfBuilding(b.Key).ToList();
        Unregister(world, b.Key);
        RegisterBuilding(world, data, site, b, townFaction);
        CarryDoors(b.Key, old);

        world.ItemSlots.EmptyBuilding(world, b);
        world.ItemSlots.PlaceBuilding(world, data, site, b);
    }

    /// <summary>
    /// The homes a town override furnished anew since the load (<see cref="TownReplaced"/>), the player's left out; a building the player buys
    /// afterwards leaves it.
    /// </summary>
    readonly HashSet<string> _rebuilt = new(StringComparer.Ordinal);
    /// <summary>
    /// Every home furnished anew, in order, once per override (<see cref="RebuiltHouses"/>).
    /// </summary>
    readonly List<string> _rebuiltLog = [];

    /// <summary>
    /// The homes town overrides furnished anew since the load, in order, a home once per override: production drops their objects' machines.
    /// </summary>
    public IReadOnlyList<string> RebuiltHouses => _rebuiltLog;

    /// <summary>
    /// Whether a town override furnished the home anew since the load and the player has not bought it since: its layout's objects are new, so no
    /// saved state of the old ones applies to them, and a save drops the old ones' entries (docs/formats/save.md "Zone files").
    /// </summary>
    public bool IsRebuilt(string building) => _rebuilt.Contains(building);

    /// <summary>
    /// Lists a home as furnished anew.
    /// </summary>
    void MarkRebuilt(string key)
    {
        _rebuilt.Add(key);
        _rebuiltLog.Add(key);
    }

    /// <summary>
    /// Takes the saved state of a rebuilt home's old layout objects (Meitou's container and lock keys) off its record, which a save patches: the
    /// live objects write their own. A bought house's go too: its layout objects are gone (<see cref="EmptyInterior"/>), so a key left behind
    /// would put its items back at every load, where <see cref="EmptyPurchased"/> drops them on the ground again.
    /// </summary>
    void DropObjectState(string building, FcsRecord state)
    {
        if (!_rebuilt.Contains(building) && !IsEmptied(building) && RuinNow(building) != true) return;

        state.Strings.Remove(FurnitureOwnerKey);
        var contents = state.Strings.Keys
            .Where(k => k.StartsWith(ContainerSave.KeyPrefix, StringComparison.Ordinal))
            .ToList();
        foreach (string key in contents) state.Strings.Remove(key);

        var locks = state.Ints.Keys
            .Where(k => k.StartsWith(InteriorLockPrefix, StringComparison.Ordinal))
            .ToList();
        foreach (string key in locks) state.Ints.Remove(key);
    }

    /// <summary>
    /// The buildings a town override reset to the level, with their level owner then: their saved record (patched, not rewritten, by a save) must not
    /// bring the old state back. A building the player buys afterwards leaves it.
    /// </summary>
    readonly Dictionary<string, (TownBuilding Building, PopulationData Data, int Owner)> _resetBuildings = new(StringComparer.Ordinal);

    /// <summary>
    /// Non-human town buildings whose owner changed in a kept town version switch without a full zone reset
    /// (<see cref="TransferTownOwners"/>), so a save over a pre-cloned zone record still writes the new owner without resetting locks or contents.
    /// </summary>
    readonly Dictionary<string, (PopulationData Data, int Owner)> _transferredOwners = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether a town building got its owner with its town since the load (<see cref="TransferTownOwners"/>), whoever the loaded save names.
    /// </summary>
    internal bool WentWithTown(string building) => _transferredOwners.ContainsKey(building);

    /// <summary>
    /// Transfers every non-human building of <paramref name="site"/> (its saved owner, property, doors, cages, containers, and item slots) to its
    /// level owner under the town's current faction without resetting locks, interiors or contents. Returns whether any building was updated.
    /// </summary>
    bool TransferTownOwners(World world, PopulationData data, int site)
    {
        int townFaction = data.FactionOfSite(site);
        var given = data.Sites[site].Buildings
            .Where(b => !HumanOwned(data, site, b, world))
            .Select(b => (b, data.LevelOwnerOf(b, townFaction)))
            .ToList();
        SetTownOwners(world, data, site, given);
        return given.Count > 0;
    }

    /// <summary>
    /// Gives buildings of town <paramref name="site"/> to the owner named beside each as they stand: the owner a loaded save has for them, and in a
    /// registered town their property, fixtures and item slots.
    /// </summary>
    void SetTownOwners(World world, PopulationData data, int site, IEnumerable<(TownBuilding Building, int Owner)> given)
    {
        bool registered = _sites.Contains(site);
        Dictionary<string, FcsRecord>? updatedSaved = null;
        foreach (var (b, owner) in given)
        {
            _transferredOwners[b.Key] = (data, owner);
            if (Saved is { } states && states.GetValueOrDefault(b.Key) is { } saved)
            {
                // Clone before mutating: a save being prepared may be copying the loaded dictionary concurrently.
                var whole = saved.Clone();
                if ((uint)owner < (uint)data.Factions.Count) whole.Strings[OwnerKey] = data.FactionRecord(owner).Id;
                else whole.Strings.Remove(OwnerKey);   // no one's, or a clan's with its town: the original's files know no clan
                updatedSaved ??= new Dictionary<string, FcsRecord>(states, StringComparer.Ordinal);
                updatedSaved[b.Key] = whole;
            }

            if (registered)
            {
                if (_properties.TryGetValue(b.Key, out var p))
                {
                    p.Owner = owner;
                    if (p.Construction is { } rebuild) rebuild.Owner = owner;
                }

                GiveFixtures(b.Key, owner);
                world.ItemSlots.TransferBuilding(world, b, owner);
            }
        }

        if (updatedSaved is not null) Saved = updatedSaved;
        if (registered) DropOwnedLists();
    }

    /// <summary>
    /// Whether a town override reset the building to the level (<see cref="TownReplaced"/>) and the player has not bought it since.
    /// </summary>
    public bool IsReset(string building) => _resetBuildings.ContainsKey(building);

    /// <summary>
    /// A reset building's keys the live writers do not touch: its owner (<see cref="LiveOwner"/>, else the one it was reset to) and its level
    /// <c>destroyed</c>.
    /// </summary>
    void WriteReset(string building, FcsRecord state)
    {
        if (!_resetBuildings.TryGetValue(building, out var reset)) return;
        int owner = LiveOwner(building) ?? reset.Owner;
        if ((uint)owner < (uint)reset.Data.Factions.Count)
            state.Strings["owner faction ID"] = reset.Data.FactionRecord(owner).Id;
        else if (!reset.Data.Relations.IsClan(owner)) state.Strings.Remove("owner faction ID");

        state.Bools["destroyed"] = IsDestroyed(reset.Building);
        if (!IsTakenOver(building)) state.Strings.Remove(FurnitureOwnerKey);
    }

    /// <summary>
    /// Writes <see cref="WriteReset"/>'s keys into the saved records of every reset building, by instance id: also those with no fixtures or whose
    /// town was not registered, which <see cref="WriteBuilding"/> never sees; then the ruins (<see cref="WriteRuins"/>) and every building's
    /// condition (<see cref="Condition"/>).
    /// </summary>
    public void WriteResets(IReadOnlyDictionary<string, FcsRecord> states)
    {
        foreach (var building in _resetBuildings.Keys)
            if (states.TryGetValue(building, out var state)) WriteReset(building, state);

        foreach (var (building, (data, transferred)) in _transferredOwners)
        {
            if (_resetBuildings.ContainsKey(building) || !states.TryGetValue(building, out var state)) continue;

            int owner = LiveOwner(building) ?? transferred;
            if ((uint)owner < (uint)data.Factions.Count)
                state.Strings["owner faction ID"] = data.FactionRecord(owner).Id;
            else if (!data.Relations.IsClan(owner)) state.Strings.Remove("owner faction ID");
        }

        // A rebuilt or ruined home with no live objects has no WriteBuilding pass to strip its old keys.
        foreach (var building in _rebuilt)
            if (!_byBuilding.ContainsKey(building) && states.TryGetValue(building, out var state)) DropObjectState(building, state);
        foreach (var (building, ruin) in _ruins)
            if (ruin.Destroyed && !_byBuilding.ContainsKey(building) && states.TryGetValue(building, out var state)) DropObjectState(building, state);
        WriteRuins(states);
        _conditions.Write(states);
    }

    /// <summary>
    /// Whether a town building is a ruin: its saved <c>destroyed</c>, but a level ruin stays one unless the player's repair saved it (<c>meitou town
    /// construction</c>, or the original's repair: saved standing as the player's): a save from before the residents' ruins were laid out
    /// (docs/game/buildings-production.md "Ruined by residents") wrote those buildings intact. A saved level ruin its residents stand up is not one
    /// (<see cref="SavedLevelRuin"/>).
    /// </summary>
    public bool SavedDestroyed(TownBuilding b) => SavedDestroyed(b, Saved?.GetValueOrDefault(b.Key), SavedPlayer);

    /// <summary>
    /// <see cref="SavedDestroyed(TownBuilding)"/> from a saved state (null: none) and the save's player faction id, for readers that run before the
    /// registry has the save (the navmesh seed): a level ruin stands only when the player's repair saved it or a code mod stood it up
    /// (<see cref="BuildingConditions.StoodKey"/>).
    /// </summary>
    internal static bool SavedDestroyed(TownBuilding b, FcsRecord? saved, string? playerId)
    {
        if (saved is null) return b.Destroyed;
        bool kept = HasRebuildSite(saved) || saved.Bools.GetValueOrDefault(BuildingConditions.StoodKey);
        if (b.Destroyed && !kept && !RepairedByPlayer(saved, playerId)) return true;

        return saved.Bools.GetValueOrDefault("destroyed", b.Destroyed) && !SavedLevelRuin(b, saved);
    }

    /// <summary>
    /// Whether a saved state is the original's repair of a level ruin: standing and the player's, with no Meitou construction keys (the original
    /// loads a building's saved <c>destroyed</c> as it is, docs/game/buildings-production.md "Ruined by residents").
    /// </summary>
    static bool RepairedByPlayer(FcsRecord saved, string? playerId) =>
        playerId is { Length: > 0 } player && !saved.Bools.GetValueOrDefault("destroyed", true)
        && saved.Strings.GetValueOrDefault("owner faction ID") == player;

    /// <summary>
    /// Whether a saved <c>destroyed</c> is only the level file's, written by a save from before such buildings stood (docs/game/
    /// buildings-production.md "Ruined by residents"): the building stands though its level file has it destroyed, and the save has the same
    /// residents (or nobody) in it, no rebuild site of the player's and no ruin a code mod made.
    /// </summary>
    internal static bool SavedLevelRuin(TownBuilding b, FcsRecord saved) =>
        b.RestoredByResidents && !HasRebuildSite(saved)
        && saved.Floats.GetValueOrDefault(BuildingConditions.SaveKey, 1) > 0
        && saved.Strings.GetValueOrDefault(ResidentRuins.ResidentsTemplateKey) == b.ResidentsTemplate;

    /// <summary>
    /// Writes a property's Meitou keys into its building state: its rebuild site's state when it has one; a bought or taken-over building's owner,
    /// its doors' owners (<c>owner faction ID&lt;i&gt;</c>) and its empty <c>residents</c> link, and whether it was taken over (docs/formats/save.md
    /// "Zone files").
    /// </summary>
    void WriteProperty(string building, FcsRecord state)
    {
        if (!_properties.TryGetValue(building, out var p)) return;

        // The contents of a taken-over house are keyed by its layout's objects, and one with a construction site is on no list that writes the names.
        if (p.TakenOver) WriteLayouts(p.Building, state);
        WriteFurnitureOwner(p, state);

        // A clan's property is not in the original's files: it is kept in the clans' sidecar (ClanProperties).
        if (p.Data.Relations.IsClan(p.Owner))
        {
            DropPlayerOwner(p, state);
            return;
        }

        WritePropertyKeys(building, p, state);
    }

    /// <summary>
    /// A human faction's taken-over building names the faction whose swaps furnished it: its town houses no residents in it, so a load cannot work
    /// that out again, and its containers, locks and beds are numbered by the pieces those swaps leave (<see cref="FurnitureOwnerKey"/>). One back
    /// with its city is furnished by the town again.
    /// </summary>
    static void WriteFurnitureOwner(Property p, FcsRecord state)
    {
        if (p.TakenOver && p.Data.Relations.IsHuman(p.Owner) && p.Building.Resolved?.Placement.FurnitureOwner is { } owner)
            state.Strings[FurnitureOwnerKey] = owner;
        else state.Strings.Remove(FurnitureOwnerKey);
    }

    /// <summary>
    /// A clan's house whose record a loaded save wrote as the player's (one the player gave the clan, docs/simulation.md "Property transfer"): its
    /// owner keys, the house's and its doors', name the level's owner again, so the original's files never give the player a clan's house (the
    /// clans' sidecar names the clan over them at a load).
    /// </summary>
    static void DropPlayerOwner(Property p, FcsRecord state)
    {
        var data = p.Data;
        if (data.PlayerFaction < 0) return;

        string player = data.FactionRecord(data.PlayerFaction).Id;
        if (state.Strings.GetValueOrDefault(OwnerKey) != player) return;

        int level = data.LevelOwnerOf(p.Building, data.FactionOfSite(p.Site));
        bool clans = data.Relations.IsClan(level);   // its town is a clan's: then the files name no owner
        if (!clans && (uint)level >= (uint)data.Factions.Count) return;

        string owner = clans ? "" : data.FactionRecord(level).Id;
        var named = state.Strings
            .Where(k => k.Key.StartsWith(OwnerKey, StringComparison.Ordinal) && k.Value == player)
            .Select(k => k.Key)
            .ToList();
        foreach (string key in named)
        {
            if (clans) state.Strings.Remove(key);
            else state.Strings[key] = owner;
        }
    }

    /// <summary>
    /// The level buildings clan <paramref name="clan"/> owns (bought or taken over, or rebuilding), each with the keys <see cref="WriteProperty"/>
    /// writes for the player's, in building key order: what the clans' sidecar keeps of them (docs/formats/save.md "Clans").
    /// </summary>
    internal IEnumerable<(string Building, SaveKeys State)> ClanProperties(int clan)
    {
        var owned = _properties.Where(p => p.Value.Owner == clan && (p.Value.Taken || p.Value.Construction is not null));
        foreach (var (key, p) in owned.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var keys = new FcsRecord();
            WritePropertyKeys(key, p, keys);
            yield return (key, SaveKeys.Of(keys));
        }
    }

    /// <summary>
    /// Groups every owned or rebuilding level building by its owning faction in one pass, sorted by building key within each faction, so multi-clan
    /// capture avoids scanning <see cref="_properties"/> once per clan.
    /// </summary>
    internal Dictionary<int, List<(string Building, SaveKeys State)>> ClanPropertiesByOwner()
    {
        var byOwner = new Dictionary<int, List<(string Building, Property Property)>>();
        foreach (var (key, p) in _properties)
        {
            if (p.Owner < 0 || !p.Taken && p.Construction is null) continue;
            if (!byOwner.TryGetValue(p.Owner, out var list)) byOwner[p.Owner] = list = [];
            list.Add((key, p));
        }

        var result = new Dictionary<int, List<(string Building, SaveKeys State)>>(byOwner.Count);
        foreach (var (owner, list) in byOwner)
        {
            list.Sort((a, b) => string.CompareOrdinal(a.Building, b.Building));
            var rows = new List<(string Building, SaveKeys State)>(list.Count);
            foreach (var (key, p) in list)
            {
                var keys = new FcsRecord();
                WritePropertyKeys(key, p, keys);
                rows.Add((key, SaveKeys.Of(keys)));
            }

            result[owner] = rows;
        }

        return result;
    }

    /// <summary>
    /// Writes a property's keys (<see cref="WriteProperty"/>) into <paramref name="state"/>.
    /// </summary>
    void WritePropertyKeys(string building, Property p, FcsRecord state)
    {
        // The record is patched, not rewritten: a key a loaded save had goes when it no longer applies.
        if (p.TakenOver) state.Bools[TakenOverKey] = true;
        else state.Bools.Remove(TakenOverKey);

        if (_customNames.TryGetValue(building, out string? customName)) state.Strings[CustomNameKey] = customName;
        else state.Strings.Remove(CustomNameKey);

        if (p.Construction is { } site)
        {
            state.Bools[RebuildKey] = true;
            state.Bools["destroyed"] = site.Destroyed;
            state.Bools["is complete"] = site.Complete;
            state.Bools["pause"] = site.Paused;
            state.Floats["construction progress"] = site.Progress;
            for (int i = 0; i < site.Materials.Length; i++) state.Floats[$"{i}construction mats"] = site.Materials[i].Delivered;
        }
        else if (p.WasTaken) state.Bools["destroyed"] = IsDestroyed(p.Building);

        if (!p.Taken && p.Construction is null) return;
        state.Strings["owner faction ID"] = p.Data.FactionRecord(p.Owner).Id;
        state.Bools["sell home"] = false;
        state.Bools["is public night"] = false;

        // Nobody lives in a bought house: the original's save of one has no residents link (Observed, ShopCounterSold; no player-owned building
        // of three original saves has one), where the record kept the evicted squad's. A taken-over building's moved out too.
        if (p.Taken) Hand.Null.Write(state, "residents");

        // Each door's owner is the house's (Observed: all 466 doors of five original saves, ShopCounterSold's bought Longhouse among them).
        foreach (var door in OfBuilding(building).Where(f => p.Taken && f.Kind == FixtureKind.Door))
            state.Strings["owner faction ID" + door.DoorIndex.ToString(CultureInfo.InvariantCulture)] = p.Data.FactionRecord(p.Owner).Id;
    }

    /// <summary>
    /// Whether a saved building state has a rebuild site.
    /// </summary>
    internal static bool HasRebuildSite(FcsRecord? saved) => saved?.Bools.GetValueOrDefault(RebuildKey) == true;

    /// <summary>
    /// Takes away the rebuild site an earlier human owner left on town building <paramref name="b"/>, the live one and the loaded save's, so none
    /// comes back with a registration or the next save (<see cref="WriteEndedRebuilds"/>): the town has the building as its own state says.
    /// </summary>
    void DropRebuildSite(World world, PopulationData data, TownBuilding b)
    {
        TakeSite(world, b.Key);
        if (Saved is not { } states || states.GetValueOrDefault(b.Key) is not { } saved || !HasRebuildSite(saved)) return;

        // Another record in its place: a save being prepared may be copying the loaded one meanwhile.
        var whole = saved.Clone();
        EndRebuild(data, b, whole);
        Saved = new Dictionary<string, FcsRecord>(states, StringComparer.Ordinal) { [b.Key] = whole };
    }

    /// <summary>
    /// Takes the live rebuild site of town building <paramref name="building"/> out of the world, if it has one.
    /// </summary>
    void TakeSite(World world, string building)
    {
        if (!_properties.TryGetValue(building, out var p) || p.Construction is not { } site) return;

        world.Buildings.Remove(site);
        p.Construction = null;
    }

    /// <summary>
    /// A building state that had a rebuild site is that of a finished building.
    /// </summary>
    static void EndRebuild(PopulationData data, TownBuilding b, FcsRecord state)
    {
        state.Bools.Remove(RebuildKey);
        if (data.Db.Find(b.BuildingId) is not { } record) return;

        var build = BuildingBuildData.From(record);
        state.Bools["is complete"] = true;
        state.Bools["pause"] = false;
        state.Floats["construction progress"] = build.Target;
        for (int i = 0; i < build.Materials.Count; i++) state.Floats[$"{i}construction mats"] = build.Materials[i].Required;
    }

    /// <summary>
    /// Ends the rebuild in every saved record that still names a site neither the world nor <see cref="Saved"/> has: the records are patched, not
    /// rewritten, and the site went since (<see cref="DropRebuildSite"/>), or the building with its state (a reset or swapped one).
    /// </summary>
    public void WriteEndedRebuilds(PopulationData data, IReadOnlyDictionary<string, FcsRecord> states)
    {
        var ended = states
            .Where(s => HasRebuildSite(s.Value) && PropertySite(s.Key) is null && !HasRebuildSite(Saved?.GetValueOrDefault(s.Key)))
            .Select(s => s.Key)
            .ToHashSet(StringComparer.Ordinal);
        if (ended.Count == 0) return;

        foreach (var b in data.Sites.SelectMany(s => s.Buildings).Where(b => ended.Contains(b.Key)))
        {
            EndRebuild(data, b, states[b.Key]);
            states[b.Key].Bools["destroyed"] = IsDestroyed(b);
        }
    }

    /// <summary>
    /// Registers a human faction's property as a town construction site, its state from the save, else the level's. A city's house has one only when
    /// the save names it: an earlier owner's, who sold the house back or lost it. The site shows and keeps the building's state from then on, not
    /// the ruins list.
    /// </summary>
    void RegisterTownConstruction(World world, Property p, bool? ruin = null)
    {
        if (p.Construction is not null) return;

        var b = p.Building;
        var saved = Saved?.GetValueOrDefault(b.Key);
        bool rebuilt = HasRebuildSite(saved);
        bool human = world.Players.IsHuman(p.Owner);
        if (!human && !rebuilt) return;

        bool Bool(string key, bool fallback) => saved?.Bools.GetValueOrDefault(key, fallback) ?? b.LevelState?.GetBool(key, fallback) ?? fallback;
        float Float(string key, float fallback) => saved?.Floats.GetValueOrDefault(key, fallback) ?? b.LevelState?.GetFloat(key, fallback)
                ?? fallback;
        var data = BuildingBuildData.From(p.Data.Db.Find(b.BuildingId)!);
        bool destroyed = ruin ?? IsDestroyed(b), complete = Bool("is complete", true);
        float progress = Math.Clamp(Float("construction progress", data.Target), 0, data.Target);

        // Keep a repaired level ruin in the overlay even after completion, to replace its original ruin mesh.
        if (!destroyed && complete && progress >= data.Target && !b.Destroyed && !rebuilt) return;

        var placement = b.Resolved?.Placement ?? new BuildingPlacement(b.Zone, b.InstanceId, b.BuildingId, b.Position,
            SimRotation.AroundAxis(Vector3.UnitY, b.Yaw), b.LevelState?.StringId, b.Position.Y);

        // A bought house's furniture is gone (EmptyInterior), and a level ruin its city got back rebuilt is laid out with none.
        placement = placement with { WithoutInterior = p.Purchased || !human && b.Destroyed };

        var site = new BuildSite
        {
            Id = b.Key,
            Record = b.BuildingId,
            Name = b.Name,
            Position = b.Position,
            Rotation = placement.Rotation,
            LevelPlacement = placement,
            LevelTown = p.Data.Sites[p.Site].Town,
            Owner = p.Owner,
            Target = data.Target,
            Rate = data.Rate,
            Complete = complete,
            Destroyed = destroyed,
            Progress = progress,
            Paused = Bool("pause", false),
            CustomName = CustomNameOf(b.Key),
            Public = _publicFlags.GetValueOrDefault(b.Key, Bool("is public day", true)),
            EntryAccess = AccessOf(b.Key)
                ?? (Bool("is public day", true) ? Data.Gameplay.AccessTier.Public : Data.Gameplay.AccessTier.Private),
            Materials = data.Materials.Select((m, i) => new MaterialSlot(m.Item, m.Required)
            { Delivered = Math.Clamp(Float($"{i}construction mats", complete ? m.Required : 0), 0, m.Required) }).ToArray(),
        };
        p.Construction = site;
        world.Buildings.Add(site);
        Unlist(b.Key);
    }

    /// <summary>
    /// Restore doors and indoor sight when a purchased ruin enters construction; keep its interior fixtures and ownership.
    /// </summary>
    public void RestoreTownShell(World world, BuildSite site)
    {
        if (!_properties.TryGetValue(site.Id, out var p)) return;
        if (p.Data.Sight is { } sight) world.Sight.Add(sight, SightBuilding(p.Building, false));
        if (!_byBuilding.TryGetValue(site.Id, out var list)
            || list.Any(f => f.Kind == FixtureKind.Door) || p.Data.Db.Find(site.Record) is not { } record) return;
        var doors = new List<Fixture>();
        AddDoors(world, p.Data.Db, record, site.Id, p.Site, p.Owner, p.Data.FactionRecord(p.Owner), site.Position, p.Building.Yaw,
            p.Building.Resolved?.Placement.Rotation, doors);
        foreach (var door in doors)
        {
            list.Add(door);
            _all.Add(door);
            _byId[door.Id] = door;
        }

        // A stale door list keeps the new doors out of the snapshot: the renderer then draws them shut while walkers pass (#522).
        DropDerivedLists();
        SyncDoors(site.Id);
    }

    /// <summary>
    /// The building with its destroyed flag set for the host's sight.
    /// </summary>
    static TownBuilding SightBuilding(TownBuilding b, bool destroyed) => b with
    {
        Destroyed = destroyed,
        Resolved = b.Resolved is { } r ? r with { Destroyed = destroyed } : null,
    };

    /// <summary>
    /// Adds the player's and bought properties' owners to the world's state hash, in key order.
    /// </summary>
    void HashProperties(ref StateHasher h)
    {
        foreach (var (key, p) in _properties.Where(p => p.Value.Purchased || p.Value.Owner == p.Value.Data.PlayerFaction).OrderBy(p => p.Key,
                StringComparer.Ordinal))
        {
            h.Add(Rng.StableHash(key));
            h.Add(p.Owner);
        }
    }

    /// <summary>
    /// Adds the town buildings' custom names to the world's state hash, in key order, when any are set.
    /// </summary>
    void HashCustomNames(ref StateHasher h)
    {
        if (_customNames.Count == 0) return;

        h.Add(0x434E616D);
        h.Add(_customNames.Count);
        foreach (var (key, name) in _customNames.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            h.Add(Rng.StableHash(key));
            h.Add(Rng.StableHash(name));
        }
    }
}