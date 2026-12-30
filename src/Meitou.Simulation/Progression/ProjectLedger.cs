namespace Meitou.Simulation.Progression;

/// <summary>
/// World-owned state captured with the market. All deadlines use Unix seconds.
/// </summary>
sealed class ProjectLedger
{
    /// <summary>
    /// Completed tiers.
    /// </summary>
    public int Tier { get; set; }

    /// <summary>
    /// Deadline of the current funded tier.
    /// </summary>
    public long Due { get; set; }

    /// <summary>
    /// Amount delivered by item record for this tier.
    /// </summary>
    public Dictionary<string, int> Paid { get; init; } = [];

    /// <summary>
    /// Contributions and remaining build time parked while an administrator visits another tier.
    /// </summary>
    public Dictionary<int, ParkedBill> Parked { get; init; } = [];

    /// <summary>
    /// Distinct participating factions across the project.
    /// </summary>
    public HashSet<string> Contributors { get; init; } = [];

    /// <summary>
    /// Cumulative Hub donations by item record ID (or <c>"cats"</c>), then by faction ordinal string.
    /// </summary>
    public Dictionary<string, Dictionary<string, long>> Contributions { get; init; } = [];

    /// <summary>
    /// Last known display name of each contributing faction (by ordinal string), preserved even if the faction later dissolves.
    /// </summary>
    public Dictionary<string, string> ContributorNames { get; init; } = [];

    /// <summary>
    /// Persistent homes already restored.
    /// </summary>
    public HashSet<string> Homes { get; init; } = [];

    /// <summary>
    /// Plots already built. A purchase, sale or demolition never authorizes a second construction on the same plot.
    /// </summary>
    public HashSet<int> Plots { get; init; } = [];

    /// <summary>
    /// Wall clock when construction was suspended.
    /// </summary>
    public long HubPause { get; set; }

    /// <summary>
    /// Wall clock when badge rentals were suspended.
    /// </summary>
    public long TitlePause { get; set; }

    /// <summary>
    /// Permanent admin awards by server identity, independent of clan membership.
    /// </summary>
    public Dictionary<string, int> Awards { get; init; } = [];

    /// <summary>
    /// Proofs and display settings by faction and player.
    /// </summary>
    public Dictionary<string, Charter> Members { get; init; } = [];

    /// <summary>
    /// Stable character IDs prevent repeat donations after emancipation or reload.
    /// </summary>
    public HashSet<ulong> Donated { get; init; } = [];
}

/// <summary>
/// One member’s faction proofs and prepaid time.
/// </summary>
sealed class Charter
{
    /// <summary>
    /// CPU handed in.
    /// </summary>
    public bool Cpu { get; set; }

    /// <summary>
    /// Successful recruit transfers.
    /// </summary>
    public int Donations { get; set; }

    /// <summary>
    /// Charter fee paid.
    /// </summary>
    public bool Noble { get; set; }

    /// <summary>
    /// Survived a qualifying defense.
    /// </summary>
    public bool Defended { get; set; }

    /// <summary>
    /// Completed bounty and faction-leader delivery proofs (<see cref="TitleProofs"/>).
    /// </summary>
    public int Proofs { get; set; }

    /// <summary>
    /// Leased insignia.
    /// </summary>
    public int Badge { get; set; }

    /// <summary>
    /// Hide the insignia without losing the remainder of the lease.
    /// </summary>
    public bool Hidden { get; set; }

    /// <summary>
    /// Approved color.
    /// </summary>
    public int Ink { get; set; }

    /// <summary>
    /// Time already paid for.
    /// </summary>
    public BadgeTerms Terms { get; set; }

    /// <summary>
    /// Deadline for the selected badge.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public long Until => Terms.End(Badge);

    /// <summary>
    /// Explicit one-day renewal consent.
    /// </summary>
    public bool Renew { get; set; }
}

/// <summary>
/// A tier's suspended project balance and seconds left on a funded build.
/// </summary>
sealed record ParkedBill(Dictionary<string, int> Paid, long Remaining);
