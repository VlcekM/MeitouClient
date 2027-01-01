using Meitou.Data.Gameplay;

namespace Meitou.Simulation.Population;

/// <summary>
/// What a code mod changes about a placed town while the town keeps its TOWN record (<see cref="PopulationSystem.ClaimTown"/>; docs/modding.md "Town
/// claims"): its owner and the squads it is filled with. A null member keeps what the town's version says; an empty list means none.
/// </summary>
public sealed record TownClaim
{
    /// <summary>
    /// The FACTION string id (or a clan's) the town belongs to; null: the version's own.
    /// </summary>
    public string? Faction { get; init; }

    /// <summary>
    /// The squads housed in the town's homes, as the TOWN's <c>residents</c>.
    /// </summary>
    public IReadOnlyList<RecordLink>? Residents { get; init; }

    /// <summary>
    /// Whether <see cref="Residents"/> live there alone, without the owner faction's own, as the TOWN's <c>residents override</c>.
    /// </summary>
    public bool? ResidentsOverride { get; init; }

    /// <summary>
    /// Who takes the homes left over, as the TOWN's <c>default resident</c>.
    /// </summary>
    public IReadOnlyList<RecordLink>? DefaultResident { get; init; }

    /// <summary>
    /// The squads in the town's bars, as the TOWN's <c>bar squads</c>.
    /// </summary>
    public IReadOnlyList<RecordLink>? BarSquads { get; init; }

    /// <summary>
    /// The squads the town sends out, as the TOWN's <c>roaming squads</c>.
    /// </summary>
    public IReadOnlyList<RecordLink>? RoamingSquads { get; init; }

    /// <summary>
    /// Whether nothing is claimed.
    /// </summary>
    internal bool IsEmpty =>
        Faction is null && Residents is null && ResidentsOverride is null && DefaultResident is null && BarSquads is null && RoamingSquads is null;

    /// <summary>
    /// The claim's squad lists.
    /// </summary>
    internal IEnumerable<RecordLink> Squads => (Residents ?? []).Concat(DefaultResident ?? []).Concat(BarSquads ?? []).Concat(RoamingSquads ?? []);

    /// <summary>
    /// <paramref name="version"/> with the claim over it; its own faction stays when the claim's is not in the game data
    /// (<paramref name="factionKnown"/> false: a removed mod's).
    /// </summary>
    internal TownData Over(TownData version, bool factionKnown) => version with
    {
        Faction = factionKnown && Faction is not null ? Faction : version.Faction,
        Residents = Residents ?? version.Residents,
        ResidentsOverride = ResidentsOverride ?? version.ResidentsOverride,
        DefaultResident = DefaultResident ?? version.DefaultResident,
        BarSquads = BarSquads ?? version.BarSquads,
        RoamingSquads = RoamingSquads ?? version.RoamingSquads,
    };

    /// <summary>
    /// A copy with lists of its own, which the mod that made it cannot change afterwards.
    /// </summary>
    internal TownClaim Own() => this with
    {
        Residents = Copy(Residents),
        DefaultResident = Copy(DefaultResident),
        BarSquads = Copy(BarSquads),
        RoamingSquads = Copy(RoamingSquads),
    };

    /// <summary>
    /// A copy of <paramref name="list"/>; null for none.
    /// </summary>
    static IReadOnlyList<RecordLink>? Copy(IReadOnlyList<RecordLink>? list) => list is null ? null : [.. list];

    /// <summary>
    /// Whether two claims change the same things to the same values.
    /// </summary>
    public bool Equals(TownClaim? other) =>
        other is not null && Faction == other.Faction && ResidentsOverride == other.ResidentsOverride && Same(Residents, other.Residents)
        && Same(DefaultResident, other.DefaultResident) && Same(BarSquads, other.BarSquads) && Same(RoamingSquads, other.RoamingSquads);

    /// <summary>
    /// The hash of the claimed faction and list lengths, equal for equal claims.
    /// </summary>
    public override int GetHashCode() =>
        HashCode.Combine(Faction, ResidentsOverride, Residents?.Count, DefaultResident?.Count, BarSquads?.Count, RoamingSquads?.Count);

    /// <summary>
    /// Whether two lists hold the same links in the same order, or both are null.
    /// </summary>
    static bool Same(IReadOnlyList<RecordLink>? a, IReadOnlyList<RecordLink>? b) => a is null ? b is null : b is not null && a.SequenceEqual(b);
}

/// <summary>
/// The claim on a town as the engine keeps it: the mod it belongs to, and whether the town's homes were furnished for its squads
/// (<paramref name="Furnished"/>: residents made afresh, or <see cref="PopulationSystem.ApplyTownBuildings"/>), so that a load furnishes them again.
/// </summary>
sealed record HeldTownClaim(string Owner, TownClaim Claim, bool Furnished);
