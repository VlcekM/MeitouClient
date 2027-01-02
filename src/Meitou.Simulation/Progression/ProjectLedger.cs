using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Progression;

/// <summary>
/// World-owned state captured with the market. All deadlines use Unix seconds. What belongs to a clan is filed under its faction id
/// (<see cref="KeyOf"/>), the one key that means the same clan after a restart; never under <see cref="PlayerFaction.Ordinal"/>, which moves when a
/// save leaves a dissolved clan out.
/// </summary>
sealed class ProjectLedger
{
    /// <summary>
    /// Arena results and the current tournament.
    /// </summary>
    public ArenaBook Arena { get; set; } = new();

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
    /// Distinct participating factions across the project, by <see cref="KeyOf"/> or <see cref="GoneKey"/>.
    /// </summary>
    public HashSet<string> Contributors { get; init; } = [];

    /// <summary>
    /// Cumulative Hub donations by item record ID (or <c>"cats"</c>), then by <see cref="KeyOf"/> or <see cref="GoneKey"/>.
    /// </summary>
    public Dictionary<string, Dictionary<string, long>> Contributions { get; init; } = [];

    /// <summary>
    /// Last known display name of each contributing faction, by the key of <see cref="Contributors"/>.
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
    /// Permanent admin-granted custom titles by server identity, independent of clan membership.
    /// </summary>
    public Dictionary<string, List<CustomTitle>> CustomTitles { get; init; } = [];

    /// <summary>
    /// Proofs and display settings by faction and player (<see cref="MemberKeyOf"/>).
    /// </summary>
    public Dictionary<string, Charter> Members { get; init; } = [];

    /// <summary>
    /// Stable character IDs prevent repeat donations after emancipation or reload.
    /// </summary>
    public HashSet<ulong> Donated { get; init; } = [];

    /// <summary>
    /// The key of a living clan's entries: its faction id, which the save keeps.
    /// </summary>
    internal static string KeyOf(PopulationData data, PlayerFaction clan) => data.FactionRecord(clan.Index).Id;

    /// <summary>
    /// The key of a player's <see cref="Members"/> entry in <paramref name="clan"/>.
    /// </summary>
    internal static string MemberKeyOf(PopulationData data, PlayerFaction clan, string player) => KeyOf(data, clan) + "/" + player;

    /// <summary>
    /// The key the donations of a dissolved clan stay under: its name. Not its id, which a later clan may be given once a save left the clan out
    /// (<see cref="ClanMembership.FreeId"/>).
    /// </summary>
    static string GoneKey(string name) => "gone/" + name;

    /// <summary>
    /// Files the donations of the dissolved clan <paramref name="clan"/> under its name and drops its members' proofs, which nobody can use again.
    /// </summary>
    internal void Dissolved(PopulationData data, PlayerFaction clan)
    {
        string key = KeyOf(data, clan);
        string name = ClanMembership.FactionLabel(data, clan);
        Refile(key, GoneKey(name), name);
        foreach (string member in Members.Keys.Where(k => k.StartsWith(key + "/", StringComparison.Ordinal)).ToList()) Members.Remove(member);
    }

    /// <summary>
    /// Files the entries of a save from before the clan ids, whose keys are clan ordinals, under the clans' ids. That save may have left out
    /// dissolved clans, which moves the later ones' ordinals down, so a donor is found by its saved name. One renamed since its last donation is
    /// the clan of its ordinal, unless that clan gave under its own name. A player's proofs go to the clan the player is bound to: the first filed
    /// under its ordinal or one above it that hold anything, as such a save may have begun an empty entry at the moved ordinal. Run once the clans
    /// and their players are restored; changes nothing in a ledger filed by id.
    /// </summary>
    internal void FileByClanId(World world, PopulationData data)
    {
        var clans = world.Players.Factions.Where(f => !f.Dissolved).ToList();
        var named = new HashSet<string>(ContributorNames.Where(n => IsOrdinal(n.Key, out _)).Select(n => n.Value), StringComparer.Ordinal);
        foreach (string key in Contributors.Concat(Contributions.Values.SelectMany(c => c.Keys)).Distinct().ToList())
        {
            if (!IsOrdinal(key, out int ordinal)) continue;

            string? name = ContributorNames.GetValueOrDefault(key);
            var clan = clans.FirstOrDefault(f => ClanMembership.FactionLabel(data, f) == name)
                ?? clans.FirstOrDefault(f => f.Ordinal == ordinal && !named.Contains(ClanMembership.FactionLabel(data, f)));
            string shown = clan is null ? name ?? "#" + key : ClanMembership.FactionLabel(data, clan);
            Refile(key, clan is null ? GoneKey(shown) : KeyOf(data, clan), shown);
        }

        var old = new List<(string Key, int Ordinal, string Player)>();
        foreach (string key in Members.Keys)
        {
            int slash = key.IndexOf('/', StringComparison.Ordinal);
            if (slash > 0 && IsOrdinal(key[..slash], out int ordinal)) old.Add((key, ordinal, key[(slash + 1)..]));
        }

        foreach (var (player, clan) in world.Players.Bindings)
        {
            var own = old.Where(o => o.Player == player && o.Ordinal >= clan.Ordinal)
                .OrderBy(o => Members[o.Key].Empty).ThenBy(o => o.Ordinal).FirstOrDefault();
            if (own.Key is not null) Members[MemberKeyOf(data, clan, player)] = Members[own.Key];
        }

        foreach (var (key, _, _) in old) Members.Remove(key);
    }

    /// <summary>
    /// Moves the donations filed under <paramref name="from"/> to <paramref name="to"/>, adding to what is there already.
    /// </summary>
    void Refile(string from, string to, string name)
    {
        if (Contributors.Remove(from))
        {
            Contributors.Add(to);
            ContributorNames[to] = name;
        }

        ContributorNames.Remove(from);
        foreach (var byClan in Contributions.Values)
        {
            if (byClan.Remove(from, out long amount)) byClan[to] = byClan.GetValueOrDefault(to) + amount;
        }
    }

    /// <summary>
    /// Whether <paramref name="key"/> is a clan ordinal, the key of saves from before the clan ids (no faction id is a bare number).
    /// </summary>
    static bool IsOrdinal(string key, out int ordinal) =>
        int.TryParse(key, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out ordinal);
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
    /// Name of the selected custom title when <see cref="Badge"/> is <see cref="ChatBadge.Custom"/>.
    /// </summary>
    public string CustomTitle { get; set; } = "";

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

    /// <summary>
    /// Whether the player has earned and paid for nothing yet.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Empty => !Cpu && Donations == 0 && !Noble && !Defended && Proofs == 0 && Terms == default;
}

/// <summary>
/// A tier's suspended project balance and seconds left on a funded build.
/// </summary>
sealed record ParkedBill(Dictionary<string, int> Paid, long Remaining);
