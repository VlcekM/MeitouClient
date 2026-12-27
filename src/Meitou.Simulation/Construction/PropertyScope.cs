using Meitou.Data;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;

namespace Meitou.Simulation.Construction;

/// <summary>
/// What one gift of a property moves (docs/simulation.md "Property transfer", <b>Engine</b>), found by membership and parent links, never by
/// distance. A house: the town house and its rebuild site, and the sites standing in or on it (through <see cref="BuildSite.Parent"/> chains, the
/// top one's <see cref="BuildSite.Container"/>: a turret mounted on it too). An
/// outpost: every site of the owner whose own town, or its root building's (<see cref="BuildingRegistry.TownRoot"/>), is the outpost (walls, gates,
/// farms, unfinished sites, furniture and fixtures), and the worked rocks that joined it. Only what the owner owns; never characters, squads,
/// research, money, the neighbouring buildings or the town around a house.
/// </summary>
internal sealed class PropertyScope
{
    #region Contents

    /// <summary>
    /// The property.
    /// </summary>
    public required PropertyRef Property { get; init; }

    /// <summary>
    /// The owning faction.
    /// </summary>
    public required int Owner { get; init; }

    /// <summary>
    /// The property's name: the outpost's, or the house's building's.
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// The outpost given (null for a house).
    /// </summary>
    public PlayerTown? Town { get; init; }

    /// <summary>
    /// The sites given (a house's rebuild site among them), in registry order.
    /// </summary>
    public List<BuildSite> Sites { get; } = [];

    /// <summary>
    /// The worked rocks given, in id order.
    /// </summary>
    public List<BuildSite> Rocks { get; } = [];

    /// <summary>
    /// The ids of every building given: the house's key, the sites' and the rocks'.
    /// </summary>
    public IEnumerable<string> Ids =>
        (Property.IsHouse ? new[] { Property.Building } : [])
            .Concat(Sites.Select(s => s.Id))
            .Concat(Rocks.Select(s => s.Id));

    #endregion

    #region Finding

    /// <summary>
    /// The scope of <paramref name="property"/> while <paramref name="owner"/> owns it and may give it; null when it does not, the property is gone,
    /// or is no outpost the faction built (a placed town's twin is the level town's), building of an outpost nor house it bought.
    /// </summary>
    public static PropertyScope? Of(World world, PropertyRef property, int owner)
    {
        if (owner < 0) return null;
        if (property.IsOutpost) return OfOutpost(world, property, owner);

        return property.IsPlot ? OfPlot(world, property, owner) : OfHouse(world, property, owner);
    }

    /// <summary>
    /// The property <paramref name="building"/> (a site, or a town house's key) belongs to when <paramref name="owner"/> may give it: the house it
    /// is, or stands in, else the outpost it or its root building joined, else the building of another faction's outpost it holds
    /// (<see cref="PlotRefOf"/>); null for none.
    /// </summary>
    public static PropertyRef? RefOf(World world, string? building, int owner)
    {
        if (building is null || owner < 0) return null;

        var reg = world.Buildings;
        var site = reg.Find(building);
        string root = RootKey(world, reg, site, building);
        if (world.Fixtures.IsGivableHouse(root, owner) || IsTownBuiltHouse(world, reg.Find(root), owner)) return PropertyRef.House(root);
        if (site is null) return null;

        int town = TownOf(reg, site);
        if (reg.FindTown(town) is { Twin: false } outpost && outpost.Owner == owner) return PropertyRef.Outpost(town);

        return PlotRefOf(world, building, owner);
    }

    /// <summary>
    /// The property <paramref name="building"/> belongs to as <paramref name="owner"/> may sell it on the house market (docs/simulation.md "Eminent
    /// domain"): the house it is or stands in, else the building of an outpost whose root it is or stands in (an outpost owner's own building
    /// too); null for none.
    /// </summary>
    public static PropertyRef? SaleRefOf(World world, string? building, int owner) =>
        RefOf(world, building, owner) is { IsOutpost: false } held ? held : PlotRefOf(world, building, owner);

    /// <summary>
    /// The building of an outpost <paramref name="building"/> is the root of, or stands in, when <paramref name="owner"/> holds it as a plot
    /// (<see cref="PlotOf"/>); always null without landlords (<see cref="World.Landlords"/>).
    /// </summary>
    public static PropertyRef? PlotRefOf(World world, string? building, int owner) => world.Landlords ? PlotOf(world, building, owner) : null;

    /// <summary>
    /// The scope a lease of <paramref name="building"/> hands back from <paramref name="tenant"/> (docs/simulation.md "Renting"): the town house of
    /// that key, else the root site of that id the tenant owns and what stands in or on it. Found without landlords too, since turning them off ends
    /// every lease, and whether or not the site is still a plot (its outpost may be gone).
    /// </summary>
    public static PropertyScope? OfLease(World world, string building, int tenant)
    {
        if (tenant < 0) return null;
        if (OfHouse(world, PropertyRef.House(building), tenant) is { } house) return house;

        var reg = world.Buildings;
        if (reg.Find(building) is not { LevelPlacement: null } root || root.Owner != tenant || reg.TownRoot(root) != root) return null;

        var property = PlotOf(world, building, tenant) ?? PropertyRef.House(building);
        var scope = new PropertyScope { Property = property, Owner = tenant, Name = SiteName(world, root) };
        AddSubtree(world, reg, scope, building, tenant);
        return scope;
    }

    /// <summary>
    /// The building of an outpost <paramref name="building"/> is the root of, or stands in, when <paramref name="owner"/> holds it as a plot: a
    /// finished house of a human faction's outpost (not a twin's) that the faction owns; null otherwise.
    /// </summary>
    internal static PropertyRef? PlotOf(World world, string? building, int owner)
    {
        if (building is null || owner < 0 || world.Buildings.Find(building) is not { } site) return null;

        var root = world.Buildings.TownRoot(site);
        if (!IsPlot(world, root, owner) || TownLookup.MemberTown(world, root) is not { Twin: false } town) return null;

        return PropertyRef.Plot(town.Number, root.Id);
    }

    /// <summary>
    /// The outpost's scope.
    /// </summary>
    static PropertyScope? OfOutpost(World world, PropertyRef property, int owner)
    {
        var reg = world.Buildings;
        if (reg.FindTown(property.Town) is not { Twin: false } town || town.Owner != owner) return null;

        var scope = new PropertyScope { Property = property, Owner = owner, Name = town.Name, Town = town };
        foreach (var site in reg.OwnedBy(owner))
        {
            if (site.LevelPlacement is null && TownOf(reg, site) == town.Number) scope.Sites.Add(site);
        }

        if (world.SystemOf<ProductionSystem>() is { } production) scope.Rocks.AddRange(production.RocksOf(town.Number, owner));
        return scope;
    }

    /// <summary>
    /// The scope of a building of an outpost (<see cref="PlotScope"/>); always null without landlords (<see cref="World.Landlords"/>).
    /// </summary>
    static PropertyScope? OfPlot(World world, PropertyRef property, int owner) => world.Landlords ? PlotScope(world, property, owner) : null;

    /// <summary>
    /// The scope of a building of an outpost: its root site and what stands in or on it.
    /// </summary>
    internal static PropertyScope? PlotScope(World world, PropertyRef property, int owner)
    {
        var reg = world.Buildings;
        if (reg.Find(property.Building) is not { } root || !IsPlot(world, root, owner)) return null;
        if (TownLookup.MemberTown(world, root) is not { Twin: false } town || town.Number != property.Town) return null;

        var scope = new PropertyScope { Property = property, Owner = owner, Name = SiteName(world, root) };
        AddSubtree(world, reg, scope, property.Building, owner);
        return scope;
    }

    /// <summary>
    /// The name of the root site <paramref name="root"/> as a property: the player's, else the shown place name.
    /// </summary>
    static string SiteName(World world, BuildSite root) => root.CustomName ?? world.ShownName("place", root.Record, root.Name);

    /// <summary>
    /// The house's scope.
    /// </summary>
    static PropertyScope? OfHouse(World world, PropertyRef property, int owner)
    {
        string key = property.Building;
        var reg = world.Buildings;
        bool levelHouse = world.Fixtures.IsGivableHouse(key, owner);
        var townHouse = levelHouse ? null : reg.Find(key);
        if (!levelHouse && !IsTownBuiltHouse(world, townHouse, owner)) return null;

        string name = world.Fixtures.PropertyName(key)
            ?? townHouse?.CustomName
            ?? (townHouse is { Name.Length: > 0 } ? townHouse.Name : key);
        var scope = new PropertyScope { Property = property, Owner = owner, Name = name };
        AddSubtree(world, reg, scope, key, owner);
        return scope;
    }

    /// <summary>
    /// The canonical key of the building <paramref name="building"/> is, or stands in or on: <paramref name="building"/> itself when it is no site,
    /// else its <see cref="BuildingRegistry.TownRoot"/>'s resolved container key (<see cref="TownLookup.ContainerKeyOf"/>) or site id.
    /// </summary>
    internal static string RootKey(World world, BuildingRegistry reg, BuildSite? site, string building)
    {
        if (site is null) return building;

        var top = reg.TownRoot(site);
        return TownLookup.ContainerKeyOf(world, top) ?? top.Id;
    }

    /// <summary>
    /// Adds the sites of <paramref name="owner"/> standing in or on the building <paramref name="key"/> (their <see cref="BuildSite.Parent"/> chain
    /// ends at it, or its top one is mounted on it), the building's own site among them.
    /// </summary>
    static void AddSubtree(World world, BuildingRegistry reg, PropertyScope scope, string key, int owner)
    {
        foreach (var site in reg.OwnedBy(owner))
        {
            if (InBuilding(world, reg.TownRoot(site), key)) scope.Sites.Add(site);
        }
    }

    /// <summary>
    /// The placed sites standing in or on the building <paramref name="key"/>, whoever owns them, without the building's own site.
    /// </summary>
    internal static List<BuildSite> ContentsOf(World world, string key)
    {
        var contents = new List<BuildSite>();
        foreach (var site in world.Buildings.All)
        {
            if (site.Id != key && site.LevelPlacement is null && InBuilding(world, world.Buildings.TownRoot(site), key)) contents.Add(site);
        }

        return contents;
    }

    /// <summary>
    /// Whether root site <paramref name="root"/> is, or stands in or on, building <paramref name="key"/> (directly by site id or full key, or by a
    /// bare level instance id that resolves to <paramref name="key"/>).
    /// </summary>
    static bool InBuilding(World world, BuildSite root, string key)
    {
        if (root.Id == key) return true;
        if (root.Container is not { Length: > 0 } container) return false;
        if (container == key) return true;
        if (container.Contains(':') || !HasInstanceSuffix(key, container)) return false;

        return TownLookup.ContainerKeyOf(world, root) == key;
    }

    /// <summary>
    /// Whether zone-qualified key <paramref name="key"/> (<c>x.y:id</c>) ends with <c>:</c> followed by <paramref name="instance"/>.
    /// </summary>
    static bool HasInstanceSuffix(string key, string instance) =>
        key.Length > instance.Length
        && key[key.Length - instance.Length - 1] == ':'
        && key.EndsWith(instance, StringComparison.Ordinal);

    /// <summary>
    /// Whether <paramref name="site"/> is an admin-placed town house (<see cref="BuildSite.TownBuilt"/>) owned by human faction
    /// <paramref name="owner"/> that may be given or listed on the house market.
    /// </summary>
    static bool IsTownBuiltHouse(World world, BuildSite? site, int owner)
    {
        if (site is not { TownBuilt: true, LevelPlacement: null, Parent: null } || site.Owner != owner || world.Players.Of(owner) is null)
            return false;

        return IsHouseRecord(world, site.Record);
    }

    /// <summary>
    /// Whether <paramref name="site"/> is a building of an outpost <paramref name="owner"/>, a human faction, may hold as a plot: a finished
    /// house standing on its own (not on a level building, not admin-placed).
    /// </summary>
    static bool IsPlot(World world, BuildSite site, int owner) =>
        site is { TownBuilt: false, LevelPlacement: null, Container: null, Complete: true } && site.Owner == owner
        && world.Players.Of(owner) is not null && IsHouseRecord(world, site.Record);

    /// <summary>
    /// Whether the BUILDING record <paramref name="record"/> is a house (<see cref="FixtureRegistry.IsHouse"/>), neither a wall piece nor a gate;
    /// true without game data.
    /// </summary>
    internal static bool IsHouseRecord(World world, string record)
    {
        if (world.SystemOf<PopulationSystem>()?.Data is not { } data) return true;

        return data.PlotHouses.GetOrAdd(record, IsHouseRecord, data.Db);
    }

    /// <summary>
    /// <see cref="IsHouseRecord(World, string)"/> read from <paramref name="db"/>.
    /// </summary>
    static bool IsHouseRecord(string record, GameDatabase db) =>
        db.Find(record) is { } r && !r.GetBool("is wall gate") && !r.GetBool("links together") && FixtureRegistry.IsHouse(db, r, []);

    /// <summary>
    /// The player town <paramref name="site"/> belongs to by membership (<see cref="TownLookup.MemberKey"/>).
    /// </summary>
    static int TownOf(BuildingRegistry reg, BuildSite site) => TownLookup.MemberKey(reg, site);

    #endregion

    #region Fingerprint and preview

    /// <summary>
    /// A hash of what the gift includes (the property, the owner, each building's id and record): an offer is void once its property's changes (a
    /// building put up, dismantled, upgraded or given away), not when a site is finished or its stock moves.
    /// </summary>
    public ulong Fingerprint
    {
        get
        {
            ulong h = Rng.Mix((ulong)Property.Town ^ Rng.StableHash(Property.Building) ^ ((ulong)(uint)Owner << 32));
            foreach (var site in Sites.Concat(Rocks)) h = Rng.Mix(h ^ Rng.StableHash(site.Id) ^ Rng.StableHash(site.Record) << 1);

            return h;
        }
    }

    /// <summary>
    /// What the gift includes, counted for its preview.
    /// </summary>
    public PropertyPreview Preview(World world)
    {
        int buildings = Property.IsOutpost || Sites.Any(s => s.Id == Property.Building) ? 0 : 1;
        int unfinished = 0, furniture = 0, storages = 0, items = 0;
        foreach (var site in Sites)
        {
            if (!site.Complete) unfinished++;
            else if (site.Container is null) buildings++;
            else furniture++;

            if (world.Machines.Find(site.Id)?.Storage is not { } storage) continue;

            storages++;
            items += storage.Items.Sum(i => i.Quantity);
        }

        return new PropertyPreview(buildings, unfinished, furniture, storages, items, Rocks.Count);
    }

    #endregion
}
