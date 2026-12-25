using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Meitou.Game.Administration;

/// <summary>
/// Player output for one UTC day, including partial days at the end of the report.
/// </summary>
sealed record DailyGdp(string Day, double Cats);

/// <summary>
/// Production belongs to the producing faction. Membership and cash are current snapshots.
/// </summary>
sealed record FactionGdp(string Id, string Name, int Members, long WealthCats, double GdpCats, double? SharePercent,
    double? PerMemberCats, double? GrowthPercent, double MiningCats, double AgricultureCats, double ManufacturingCats,
    double ConstructionCats, long ImportsCats, long ExportsCats)
{
    /// <summary>
    /// Player-counter exports less imports in cats.
    /// </summary>
    public long TradeBalanceCats => ExportsCats - ImportsCats;

    /// <summary>
    /// Ratio for the selected window, unavailable for zero or negative production.
    /// </summary>
    public double? WealthToGdp => GdpCats > 0 ? WealthCats / GdpCats : null;
}

/// <summary>
/// Player production over the selected UTC dates. The previous window is used only when it fits inside retention.
/// </summary>
sealed record GdpReport(int Days, double TotalCats, double? GrowthPercent, DailyGdp[] Daily, FactionGdp[] Factions)
{
    /// <summary>
    /// Merge persisted and unflushed increments. Keep historical production if a faction has since disbanded.
    /// </summary>
    internal static GdpReport Create(DateTime now, int days, List<GdpRow> rows, FactionDailyRow[] active)
    {
        var dates = Enumerable.Range(1 - days, days)
            .Select(offset => now.Date.AddDays(offset).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
            .ToArray();
        var current = rows.Where(r => string.CompareOrdinal(r.Day, dates[0]) >= 0).ToLookup(r => r.Id);
        var previous = rows.Where(r => string.CompareOrdinal(r.Day, dates[0]) < 0).ToLookup(r => r.Id);
        var roster = active.ToDictionary(f => f.FactionId, StringComparer.Ordinal);
        var entries = current.SelectMany(group => group).ToArray();
        var byDay = entries.ToLookup(r => r.Day);
        var daily = dates.Select(day => new DailyGdp(day, byDay[day].Sum(r => r.Output))).ToArray();
        double total = daily.Sum(d => d.Cats);

        var factions = new List<FactionGdp>();
        foreach (string id in roster.Keys.Union(current.Select(g => g.Key), StringComparer.Ordinal))
        {
            var present = current[id].ToArray();
            roster.TryGetValue(id, out var faction);
            double prior = previous[id].Sum(r => r.Output);
            factions.Add(Summarize(id, faction, present, total, prior, days));
        }

        double previousTotal = previous.Sum(g => g.Sum(r => r.Output));
        var ranked = factions.OrderByDescending(f => f.GdpCats)
            .ThenBy(f => f.Id, StringComparer.Ordinal)
            .ToArray();
        return new GdpReport(days, total, Growth(total, previousTotal, days), daily, ranked);
    }

    /// <summary>
    /// Negative net output is retained, including input costs in a period with no harvest.
    /// </summary>
    static FactionGdp Summarize(string id, FactionDailyRow? faction, GdpRow[] rows, double total, double previous, int days)
    {
        string name = faction?.FactionName ?? rows[^1].Name;
        int members = faction?.Members ?? 0;
        long wealth = faction is null ? 0 : faction.EndCats + faction.OwnPurseCats;
        double value = rows.Sum(r => r.Output);

        return new FactionGdp(id, name, members, wealth, value, total > 0 ? 100 * value / total : null,
            members > 0 ? value / members : null, Growth(value, previous, days),
            rows.Sum(r => r.Mining), rows.Sum(r => r.Agriculture), rows.Sum(r => r.Manufacturing),
            rows.Sum(r => r.Construction), rows.Sum(r => r.Imports), rows.Sum(r => r.Exports));
    }

    /// <summary>
    /// Never compare a full interval with a truncated one at the retention boundary.
    /// </summary>
    static double? Growth(double value, double previous, int days) =>
        days * 2 <= EconomyStore.RetentionDays && previous > 0 ? 100 * (value - previous) / previous : null;

    /// <summary>
    /// Return either the aggregate report or a single exact name or record id. Shares refer to all player GDP.
    /// </summary>
    internal string Command(string? filter, bool json)
    {
        if (filter is null) return json ? JsonSerializer.Serialize(this, JsonSerializerOptions.Web) : Text(Factions);

        var match = Factions.FirstOrDefault(f => f.Id.Equals(filter, StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            var names = Factions.Where(f => f.Name.Equals(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (names.Length == 0) return "error: no matching player faction";
            if (names.Length > 1) return "error: ambiguous faction name, use the faction id";

            match = names[0];
        }

        if (!json) return Text([match]);

        return JsonSerializer.Serialize(new { Days, TotalCats, Faction = match }, JsonSerializerOptions.Web);
    }

    /// <summary>
    /// Compact leaderboard for the server console.
    /// </summary>
    string Text(FactionGdp[] rows)
    {
        var text = new StringBuilder();
        text.AppendLine(FormattableString.Invariant($"Player GDP ({Days} UTC days) {TotalCats:N0} cats, growth {Percent(GrowthPercent)}"));
        foreach (var f in rows)
        {
            string perMember = f.PerMemberCats?.ToString("N0", CultureInfo.InvariantCulture) ?? "n/a";
            text.Append(FormattableString.Invariant($"{f.Name} [{f.Id}] {f.GdpCats:N0} cats, share {Percent(f.SharePercent)}, per member {perMember}"));
            text.Append(FormattableString.Invariant($", growth {Percent(f.GrowthPercent)}, mining {f.MiningCats:N0}, farming {f.AgricultureCats:N0}"));
            text.Append(FormattableString.Invariant($", manufacturing {f.ManufacturingCats:N0}, building {f.ConstructionCats:N0}"));
            text.AppendLine(FormattableString.Invariant($", imports {f.ImportsCats:N0}, exports {f.ExportsCats:N0}"));
        }

        return text.ToString().TrimEnd();
    }

    /// <summary>
    /// Missing comparisons have no percentage.
    /// </summary>
    static string Percent(double? value) => value is { } n ? FormattableString.Invariant($"{n:F1}%") : "n/a";
}
