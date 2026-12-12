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
        (Property.IsOutpost ? [] : new[] { Property.Building })
            .Concat(Sites.Select(s => s.Id))
            .Concat(Rocks.Select(s => s.Id));

    #endregion

    #region Finding

    /// <summary>
    /// The scope of <paramref name="property"/> while <paramref name="owner"/> owns it and may give it; null when it does not, the property is gone,
    /// or is no outpost the faction built (a placed town's twin is the level town's) nor a house it bought.
    /// </summary>
    public static PropertyScope? Of(World world, PropertyRef property, int owner)
    {
        if (owner < 0) return null;

        return property.IsOutpost ? OfOutpost(world, property, owner) : OfHouse(world, property, owner);
    }

    /// <summary>
    /// The property <paramref name="building"/> (a site, or a town house's key) belongs to when <paramref name="owner"/> may give it: the house it
    /// is, or stands in, else the outpost it or its root building joined; null for none.
    /// </summary>
    public static PropertyRef? RefOf(World world, string? building, int owner)
    {
        if (building is null || owner < 0) return null;

        var reg = world.Buildings;
        var site = reg.Find(building);
        string root = site is null ? building : reg.TownRoot(site) is var top && top.Container is { } house ? house : top.Id;
        if (world.Fixtures.IsGivableHouse(root, owner)) return PropertyRef.House(root);
        if (site is null) return null;

        int town = TownOf(reg, site);
        return reg.FindTown(town) is { Twin: false } outpost && outpost.Owner == owner ? PropertyRef.Outpost(town) : null;
    }

    /// <summary>
    /// The outpost's scope.
    /// </summary>
    static PropertyScope? OfOutpost(World world, PropertyRef property, int owner)
    {
        var reg = world.Buildings;
        if (reg.FindTown(property.Town) is not { Twin: false } town || town.Owner != owner) return null;

        var scope = new PropertyScope { Property = property, Owner = owner, Name = town.Name, Town = town };
        foreach (var site in reg.All)
        {
            if (site.Owner == owner && site.LevelPlacement is null && TownOf(reg, site) == town.Number) scope.Sites.Add(site);
        }

        if (world.SystemOf<ProductionSystem>() is { } production) scope.Rocks.AddRange(production.RocksOf(town.Number, owner));
        return scope;
    }

    /// <summary>
    /// The house's scope.
    /// </summary>
    static PropertyScope? OfHouse(World world, PropertyRef property, int owner)
    {
        string key = property.Building;
        if (!world.Fixtures.IsGivableHouse(key, owner)) return null;

        var reg = world.Buildings;
        var scope = new PropertyScope { Property = property, Owner = owner, Name = world.Fixtures.PropertyName(key) ?? key };
        foreach (var site in reg.All)
        {
            if (site.Owner == owner && reg.TownRoot(site) is var root && (root.Id == key || root.Container == key)) scope.Sites.Add(site);
        }

        return scope;
    }

    /// <summary>
    /// The player town <paramref name="site"/> belongs to by membership: its own, else its root building's (furniture loaded without one); 0 for none.
    /// </summary>
    static int TownOf(BuildingRegistry reg, BuildSite site) => site.Town != 0 ? site.Town : reg.TownRoot(site).Town;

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
