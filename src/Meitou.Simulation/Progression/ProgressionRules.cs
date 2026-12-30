using System.Text.Json;

namespace Meitou.Simulation.Progression;

/// <summary>
/// Dedicated server policy. Both modules require the running world to be FreeClans.
/// </summary>
public sealed record ProgressionRules
{
    /// <summary>
    /// Master opt-in.
    /// </summary>
    public bool Enabled { get; init; }

    /// <summary>
    /// Shared construction and town services.
    /// </summary>
    public bool Hub { get; init; } = true;

    /// <summary>
    /// Allow administrators to change the Hub tier from F10 while restoration is active.
    /// </summary>
    public bool AdminHubTier { get; init; }

    /// <summary>
    /// Faction proofs, rentals and chat styling.
    /// </summary>
    public bool Titles { get; init; } = true;

    /// <summary>
    /// Five bills keyed by item record, with cats in their own reserved column.
    /// </summary>
    public IReadOnlyList<IReadOnlyDictionary<string, int>> Costs { get; init; } = Parse("{}");

    /// <summary>
    /// An explicitly configured tier replaces the whole bill. Zero cats and material-only or cash-only projects are valid.
    /// </summary>
    public static IReadOnlyList<IReadOnlyDictionary<string, int>> Parse(string json)
    {
        Dictionary<string, int>[] result =
        [
            Bill(5_000_000, 12000, 4000, 800, 250, 150, 100, 250),
            Bill(12_500_000, 24000, 8000, 1200, 450, 300, 200, 400),
            Bill(22_500_000, 36000, 16000, 1600, 700, 500, 350, 600),
            Bill(37_500_000, 54000, 28000, 2100, 1000, 750, 550, 850),
            Bill(72_500_000, 74000, 44000, 2800, 1400, 1100, 800, 1200),
        ];

        try
        {
            using var doc = JsonDocument.Parse(json);
            var seen = new HashSet<string>();
            foreach (var tier in doc.RootElement.EnumerateObject())
            {
                if (tier.Name is not ("1" or "2" or "3" or "4" or "5") || !seen.Add(tier.Name))
                    throw new ArgumentException("--hub-costs expects distinct tiers 1 to 5");

                var bill = new Dictionary<string, int>();
                foreach (var item in tier.Value.EnumerateObject())
                {
                    if (item.Name.Length > 128 || string.IsNullOrWhiteSpace(item.Name) || !item.Value.TryGetInt32(out int n)
                        || n < 0 || !bill.TryAdd(item.Name, n))
                        throw new ArgumentException("--hub-costs expects distinct item IDs and non-negative integer amounts");
                }

                if (bill.Count > 64 || !bill.Values.Any(n => n > 0)) throw new ArgumentException("--hub-costs expects 1 to 64 costs");
                result[tier.Name[0] - '1'] = bill;
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            throw new ArgumentException("--hub-costs expects a JSON object of tier bills", e);
        }

        return result;
    }

    /// <summary>
    /// Vanilla construction and industrial material IDs: Building Material, Iron Plates, Fabrics, Steel Bars, Copper Alloy Plates,
    /// Electrical Components, and Fuel.
    /// </summary>
    static Dictionary<string, int> Bill(int cats, int materials, int plates, int fabrics, int steel, int copperAlloy, int electrical, int fuel) =>
        new()
        {
            ["cats"] = cats,
            ["580-gamedata.base"] = materials,
            ["42159-gamedata.base"] = plates,
            ["584-gamedata.base"] = fabrics,
            ["579-gamedata.base"] = steel,
            ["42160-gamedata.base"] = copperAlloy,
            ["42164-gamedata.base"] = electrical,
            ["1514-gamedata.base"] = fuel,
        };
}
