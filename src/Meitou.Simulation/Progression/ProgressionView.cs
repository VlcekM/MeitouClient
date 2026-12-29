namespace Meitou.Simulation.Progression;

/// <summary>
/// An authenticated admin's requested Hub tier. A stale selection must not undo a concurrent upgrade.
/// </summary>
public sealed record DebugHubTier(int From, int To) : SimCommand;

/// <summary>
/// Server-defined actions in the two menus.
/// </summary>
public enum ProjectAction : byte
{
    /// <summary>
    /// Donate the quoted resource.
    /// </summary>
    Give,
    /// <summary>
    /// Buy 24 hours or select an already paid badge.
    /// </summary>
    Wear,
    /// <summary>
    /// Change color without a new payment.
    /// </summary>
    Ink,
    /// <summary>
    /// Opt in or out of automatic renewal.
    /// </summary>
    Renew,
    /// <summary>
    /// Give an eligible recruit to the Slave Traders.
    /// </summary>
    Donate,
}

/// <summary>
/// A private seat command. Selection is the open Hub tier or the selected badge. The actor and item must still match at execution.
/// </summary>
public sealed record ProjectOrder(ProjectAction Action, int Value, int Selection, string Item, CharacterId Actor, long Quote) : SimCommand;

/// <summary>
/// One line of the currently open community bill.
/// </summary>
public sealed record ProjectCost(string Id, string Name, int Paid, int Target);

/// <summary>
/// One clan's cumulative donated total for a Hub resource.
/// </summary>
public sealed record ContributorRank(string Clan, long Amount);

/// <summary>
/// Ranked contributor list for a single Hub resource (<see cref="Id"/>: <c>"cats"</c> or item record ID).
/// </summary>
public sealed record ResourceLeaderboard(string Id, string Name, IReadOnlyList<ContributorRank> Ranks);

/// <summary>
/// Independent paid terms. Only the selected badge can renew.
/// </summary>
public readonly record struct BadgeTerms(long Inquisitor, long Noble, long Unbroken)
{
    /// <summary>
    /// Paid deadline for the requested badge, zero if available to rent.
    /// </summary>
    public long End(int badge) => badge switch { 1 => Inquisitor, 2 => Noble, 3 => Unbroken, _ => 0 };

    /// <summary>
    /// Change one lease without disturbing the other two.
    /// </summary>
    internal BadgeTerms Paid(int badge, long until) => badge switch
    {
        1 => this with { Inquisitor = until },
        2 => this with { Noble = until },
        3 => this with { Unbroken = until },
        _ => this,
    };

    /// <summary>
    /// Clear expired leases and preserve remaining paid time over a server suspension.
    /// </summary>
    internal BadgeTerms Advance(long now, long pause = 0) =>
        new(Inquisitor > now ? Inquisitor + pause : 0, Noble > now ? Noble + pause : 0, Unbroken > now ? Unbroken + pause : 0);
}

/// <summary>
/// Owner-only project status. No account IDs or proofs of other players are published.
/// </summary>
public sealed record ProgressionView(bool Hub, bool Titles, int Tier, long Due, IReadOnlyList<ProjectCost> Costs,
    int Badge, int Leased, int Ink, BadgeTerms Terms, bool Renew, bool Pure, bool Cpu, int Donations, bool Noble, bool Defended, int Contributors)
{
    /// <summary>
    /// Whether the server offers the F10 tier control to administrators.
    /// </summary>
    public bool AdminHubTier { get; init; }

    /// <summary>
    /// Permanent awards for the viewer's server identity.
    /// </summary>
    public int Awards { get; init; }

    /// <summary>
    /// Per-resource contributor leaderboards, ordered by resource and then descending contribution amount.
    /// </summary>
    public IReadOnlyList<ResourceLeaderboard> Leaderboard { get; init; } = [];

    /// <summary>
    /// Deadline of the selected badge. Awards and plain chat have no deadline.
    /// </summary>
    public long Until => Terms.End(Leased);

    /// <summary>
    /// Cumulative gate watch target.
    /// </summary>
    public static int Guards(int tier) => tier switch { 1 => 48, 2 => 96, 3 => 156, 4 => 228, 5 => 300, _ => 0 };

    /// <summary>
    /// Cumulative public housing target.
    /// </summary>
    public static int Homes(int tier) => tier is >= 1 and <= 5 ? tier * HubDistrict.HomesPerTier : 0;

    /// <summary>
    /// Extra trade cash per Hub vendor at the completed tier.
    /// </summary>
    internal static int VendorBonus(int tier) => tier * 10_000;

    /// <summary>
    /// Price for one day in cats.
    /// </summary>
    public static int Rent(int badge) => badge == 2 ? 5000 : 2500;

    /// <summary>
    /// One-time fee for a noble charter.
    /// </summary>
    public const int Charter = 250000;

    /// <summary>
    /// Badge and approved palette index, zero for plain chat.
    /// </summary>
    public byte Style => Badge == 0 ? (byte)0 : ChatBadge.Style(Badge, Ink);
}
