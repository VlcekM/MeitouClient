using Meitou.Data.World;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Publishing;

/// <summary>
/// What the world holds of one town building of the level data that the game's own files do not say (<see cref="WorldSnapshot.LevelBuildings"/>):
/// its town, who owns it by the housing's rule, whether its save says it is destroyed, and the name and squad template a save or a town override gave it.
/// </summary>
/// <param name="Key">The building's key (<see cref="TownBuilding.Key"/>).</param>
/// <param name="Site">The town's index in the population's sites.</param>
/// <param name="Owner">The faction owning it now (<see cref="Locks.FixtureRegistry.OwnerNow"/>: property or fixture owner, else saved or housing
/// owner).</param>
/// <param name="Destroyed">Its saved state says it is destroyed (<see cref="Locks.FixtureRegistry.SavedDestroyed"/>).</param>
/// <param name="Name">The name its town override or its save gave it ("" none).</param>
/// <param name="SquadTemplate">The squad template that runs it by the same ("" none).</param>
public sealed record LevelBuildingState(string Key, int Site, int Owner, bool Destroyed, string Name, string SquadTemplate);

/// <summary>
/// A placed town of the world as the interface names it (<see cref="WorldSnapshot.Sites"/>, <see cref="LevelBuildingState.Site"/> is its place in
/// the list).
/// </summary>
/// <param name="Id">The TOWN record's string id; "" for one the level editor took off the map (<see cref="Data.Gameplay.TownData.Removed"/>).</param>
/// <param name="Name">The town's name (its replacement's when it has one).</param>
/// <param name="Position">Where the town is.</param>
/// <param name="Secret">The town is <c>secret</c>: its owner is not shown before it is explored.</param>
public readonly record struct SiteView(string Id, string Name, System.Numerics.Vector3 Position, bool Secret)
{
    /// <summary>
    /// Live multiplier for the build exclusion radius, including funded town extensions.
    /// </summary>
    public float RadiusMultiplier { get; init; }

    /// <summary>
    /// The TOWN record that took the town's place (<see cref="TownSite.Replacement"/>); null while it stands as its own (<see cref="Id"/>).
    /// </summary>
    public string? Replacement { get; init; }

    /// <summary>
    /// The FACTION record the town belongs to under its <see cref="Replacement"/>, which may name none and leave it the one before, or the one a code
    /// mod's claim gave it (<see cref="TownSite.Claim"/>); null for none and for a town neither replaced nor claimed.
    /// </summary>
    public string? Faction { get; init; }

    /// <summary>
    /// Resolve the replica's town record, its replacement's when it has one, with the server's current build and interaction radius.
    /// </summary>
    internal Data.Gameplay.TownData? Resolve(Data.GameDatabase db)
    {
        if (TownOf(db, Id) is not { } town) return null;

        if (ReplacementIn(db) is { } taken) town = TownSite.WithReplacement(town, taken);
        else if (Faction is { } claimant) town = town with { Faction = claimant };
        return RadiusMultiplier > 0 ? town with { TownRadiusMult = RadiusMultiplier } : town;
    }

    /// <summary>
    /// The <see cref="Replacement"/> from the game data with the town's <see cref="Faction"/>, for <see cref="PopulationData.SetReplacement"/>;
    /// null for none.
    /// </summary>
    internal Data.Gameplay.TownData? ReplacementIn(Data.GameDatabase db) =>
        Replacement is { } id && TownOf(db, id) is { } town ? town with { Faction = Faction } : null;

    /// <summary>
    /// The TOWN record <paramref name="id"/>; null when the game data has none.
    /// </summary>
    static Data.Gameplay.TownData? TownOf(Data.GameDatabase db, string id) =>
        db.Find(id) is { Type: Data.Fcs.FcsRecordType.Town } record ? Data.Gameplay.TownData.From(record) : null;
}

/// <summary>
/// The level buildings' state of a world as its publish shows it: made again when what it is made from changes (the towns' building lists, the
/// towns' versions and factions, the loaded save's states), the same list otherwise.
/// </summary>
internal sealed class LevelViews(World world)
{
    /// <summary>
    /// What the list was made from: the population's building revision, the saved states, the towns' versions, the town buildings'
    /// custom-names revision and their owners revision.
    /// </summary>
    (PopulationData? Data, int Buildings, object? Saved, int Towns, long CustomNames, long Owners) _made = (null, -1, null, -1, -1, -1);

    /// <summary>
    /// The list as last made.
    /// </summary>
    IReadOnlyList<LevelBuildingState> _states = [];

    /// <summary>
    /// The placed towns as last made, with <see cref="_states"/>.
    /// </summary>
    IReadOnlyList<SiteView> _sites = [];

    /// <summary>
    /// The placed towns (made with <see cref="States"/>, so call it first); the same list while the states are.
    /// </summary>
    public IReadOnlyList<SiteView> Sites => _sites;

    /// <summary>
    /// How often the list changed (<see cref="WorldSnapshot.LevelBuildingsRevision"/>).
    /// </summary>
    public long Revision { get; private set; }

    /// <summary>
    /// The state of every town building of <paramref name="data"/> now.
    /// </summary>
    public IReadOnlyList<LevelBuildingState> States(PopulationData? data)
    {
        if (data is null) return _states;

        var made = (data, data.BuildingsRevision, (object?)world.Fixtures.Saved, data.SitesVersion, world.Fixtures.CustomNamesRevision,
            world.Fixtures.OwnersRevision);
        if (made == _made) return _states;

        _made = made;
        Revision++;
        _sites = [.. data.Sites.Select(static s => new SiteView(s.Town.Removed ? "" : s.Town.Id, s.Town.Name, s.Position, s.Town.IsSecret)
        {
            RadiusMultiplier = s.Town.TownRadiusMult,
            Replacement = s.Replacement?.Id,
            Faction = s.Replacement is null && s.Claim?.Faction is null ? null : s.Town.Faction,
        })];
        return _states = Make(data);
    }

    /// <summary>
    /// The states of the town buildings, town by town.
    /// </summary>
    IReadOnlyList<LevelBuildingState> Make(PopulationData data)
    {
        var states = new List<LevelBuildingState>();

        foreach (var site in data.Sites)
        {
            int townFaction = data.FactionOfSite(site.Index);
            foreach (var b in site.Buildings) states.Add(StateOf(data, site.Index, townFaction, b));
        }

        return states;
    }

    /// <summary>
    /// The state of the building <paramref name="b"/> of town <paramref name="site"/>, <paramref name="townFaction"/>'s.
    /// </summary>
    LevelBuildingState StateOf(PopulationData data, int site, int townFaction, TownBuilding b)
    {
        var saved = world.Fixtures.Saved?.GetValueOrDefault(b.Key);
        string name = world.Fixtures.CustomNameOf(b.Key) ?? b.Naming?.Name ?? saved?.Strings.GetValueOrDefault(ResidentRuins.NameKey) ?? "";
        string template = b.Naming?.SquadTemplate ?? saved?.Strings.GetValueOrDefault(ResidentRuins.SquadTemplateKey) ?? "";

        return new LevelBuildingState(b.Key, site, world.Fixtures.OwnerNow(data, b, townFaction), world.Fixtures.SavedDestroyed(b), name, template);
    }
}
