namespace Meitou.Simulation.Factions;

/// <summary>
/// A first-class N-to-N war between two belligerent blocs (<see cref="SideA"/> and <see cref="SideB"/>). A classic 1v1 war is simply an
/// <see cref="ActiveWar"/> with one faction on each side. All cross-side pairs are projected into <c>FactionRelations.Treaties</c> as
/// <see cref="Data.Gameplay.FactionTreaty.War"/> by <see cref="WarRegistry.SyncTreaties"/>.
/// </summary>
public sealed class ActiveWar
{
    /// <summary>
    /// Monotonic identifier unique within the world.
    /// </summary>
    public required int Id { get; init; }

    /// <summary>
    /// Display title of the war (e.g. "Iron Pact vs Sand Syndicate").
    /// </summary>
    public string Name { get; set; } = "";

    /// <summary>
    /// Attacking side's belligerent faction indices.
    /// </summary>
    public List<int> SideA { get; } = [];

    /// <summary>
    /// Defending side's belligerent faction indices.
    /// </summary>
    public List<int> SideB { get; } = [];

    /// <summary>
    /// War leader faction index for <see cref="SideA"/>.
    /// </summary>
    public int LeaderA { get; set; }

    /// <summary>
    /// War leader faction index for <see cref="SideB"/>.
    /// </summary>
    public int LeaderB { get; set; }

    /// <summary>
    /// In-game clock hours when the war began.
    /// </summary>
    public double StartedHours { get; init; }

    /// <summary>
    /// Knock-outs / deaths suffered per belligerent faction during this war.
    /// </summary>
    public Dictionary<int, int> Casualties { get; } = [];

    /// <summary>
    /// Whether <paramref name="faction"/> fights on Side A.
    /// </summary>
    public bool OnSideA(int faction) => SideA.Contains(faction);

    /// <summary>
    /// Whether <paramref name="faction"/> fights on Side B.
    /// </summary>
    public bool OnSideB(int faction) => SideB.Contains(faction);

    /// <summary>
    /// Whether <paramref name="faction"/> fights on either side of this war.
    /// </summary>
    public bool Involves(int faction) => OnSideA(faction) || OnSideB(faction);

    /// <summary>
    /// Whether <paramref name="a"/> and <paramref name="b"/> are on opposite sides of this war.
    /// </summary>
    public bool Opposes(int a, int b) => (OnSideA(a) && OnSideB(b)) || (OnSideB(a) && OnSideA(b));

    /// <summary>
    /// Adds persistent war state to <paramref name="h"/>.
    /// </summary>
    internal void Hash(ref StateHasher h)
    {
        h.Add(Id);
        h.Add(Rng.StableHash(Name));
        h.Add(LeaderA);
        h.Add(LeaderB);
        h.Add(SideA.Count);
        for (int i = 0; i < SideA.Count; i++) h.Add(SideA[i]);
        h.Add(SideB.Count);
        for (int i = 0; i < SideB.Count; i++) h.Add(SideB[i]);
    }
}

/// <summary>
/// Pending N-to-N war proposal under <c>MutualWar</c> (runtime-only, lapses after <see cref="WarRegistry.OfferLifeSeconds"/>).
/// </summary>
public sealed class WarProposal
{
    /// <summary>
    /// Proposal identifier.
    /// </summary>
    public required int Id { get; init; }

    /// <summary>
    /// Attacking leader faction that initiated the proposal.
    /// </summary>
    public required int ProposerFaction { get; init; }

    /// <summary>
    /// Defending leader faction targeted by the proposal.
    /// </summary>
    public required int TargetFaction { get; init; }

    /// <summary>
    /// Proposed Side A faction indices (attacker + allies/coalition by default).
    /// </summary>
    public List<int> SideA { get; } = [];

    /// <summary>
    /// Proposed Side B faction indices (defender + allies/coalition by default).
    /// </summary>
    public List<int> SideB { get; } = [];

    /// <summary>
    /// Simulation tick when the proposal lapses.
    /// </summary>
    public long Expires { get; init; }
}

/// <summary>
/// Pending bloc or separate peace offer in an <see cref="ActiveWar"/> (runtime-only).
/// </summary>
public readonly record struct WarPeaceOffer(int WarId, int FromFaction, bool Separate, long Expires);

/// <summary>
/// Pending mid-war reinforcement request (runtime-only).
/// </summary>
public sealed class WarJoinRequest
{
    /// <summary>
    /// Active war identifier.
    /// </summary>
    public required int WarId { get; init; }

    /// <summary>
    /// Faction requesting to join.
    /// </summary>
    public required int Faction { get; init; }

    /// <summary>
    /// False to join Side A, true to join Side B.
    /// </summary>
    public required bool JoinSideB { get; init; }

    /// <summary>
    /// Whether Side A's war leader approved.
    /// </summary>
    public bool ApprovedA { get; set; }

    /// <summary>
    /// Whether Side B's war leader approved.
    /// </summary>
    public bool ApprovedB { get; set; }

    /// <summary>
    /// Simulation tick when the request lapses.
    /// </summary>
    public long Expires { get; init; }
}

/// <summary>
/// Casualty entry for snapshot serialization of <see cref="ActiveWarView"/>.
/// </summary>
public readonly record struct WarCasualty(int Faction, int Count);

/// <summary>
/// Immutable public snapshot of an ongoing N-to-N war (<see cref="WorldSnapshot.ActiveWars"/>).
/// </summary>
public sealed record ActiveWarView(int Id, string Name, IReadOnlyList<int> SideA, IReadOnlyList<int> SideB, int LeaderA, int LeaderB,
    double StartedHours, IReadOnlyList<WarCasualty> Casualties);

/// <summary>
/// Immutable seat-view snapshot of a pending war proposal (<see cref="SeatView.WarProposals"/>).
/// </summary>
public sealed record WarProposalView(int Id, int ProposerFaction, int TargetFaction, IReadOnlyList<int> SideA, IReadOnlyList<int> SideB,
    long Expires);

/// <summary>
/// Immutable seat-view snapshot of a pending bloc/separate peace offer (<see cref="SeatView.WarPeaceOffers"/>).
/// </summary>
public sealed record WarPeaceOfferView(int WarId, int FromFaction, bool Separate, long Expires);

/// <summary>
/// Immutable seat-view snapshot of a pending mid-war reinforcement request (<see cref="SeatView.WarJoinRequests"/>).
/// </summary>
public sealed record WarJoinRequestView(int WarId, int Faction, bool JoinSideB, bool ApprovedA, bool ApprovedB, long Expires);
