using System.Text.Json;

namespace Meitou.Data.Save;

/// <summary>
/// One player-owned town house listed for sale or rent on the global multiplayer market (<see cref="SaveGame.HouseListings"/>).
/// </summary>
/// <param name="Building">The town house's building key.</param>
/// <param name="SellerFactionId">The selling human faction's string id.</param>
/// <param name="Price">The asking price in cats, or the rent per game day.</param>
/// <param name="Rent">Whether the house is listed for rent.</param>
public sealed record SavedHouseListing(string Building, string SellerFactionId, long Price, bool Rent = false);

/// <summary>
/// The last market price a house was bought at, the basis of its eminent domain compensation (<see cref="SaveGame.HouseDeeds"/>).
/// </summary>
/// <param name="Building">The house's building key.</param>
/// <param name="HolderId">The buying human faction's string id.</param>
/// <param name="Paid">The price paid in cats.</param>
public sealed record SavedHouseDeed(string Building, string HolderId, long Paid);

/// <summary>
/// A reclaim of a house by eminent domain under notice (<see cref="SaveGame.HouseReclaims"/>).
/// </summary>
/// <param name="Building">The house's building key.</param>
/// <param name="Name">The house's name as the notice gave it.</param>
/// <param name="LandlordId">The string id of the faction owning the town, which takes the house back.</param>
/// <param name="ByAdmin">Whether a server admin reclaims it for a town no human faction owns (the town pays).</param>
/// <param name="HolderId">The holding human faction's string id.</param>
/// <param name="Cost">The compensation in cats.</param>
/// <param name="Due">The game hour the reclaim completes at.</param>
public sealed record SavedHouseReclaim(string Building, string Name, string LandlordId, bool ByAdmin, string HolderId, long Cost, double Due);

/// <summary>
/// A house of an outpost held by another faction than the outpost's owner, and which outpost it belongs to (<see cref="SaveGame.HousePlots"/>): the
/// outpost is named by its owner and centre, as the two sides' save files cannot name each other's outposts.
/// </summary>
/// <param name="Building">The house's site id.</param>
/// <param name="OutpostOwnerId">The string id of the faction owning the outpost.</param>
/// <param name="X">The outpost centre's X.</param>
/// <param name="Z">The outpost centre's Z.</param>
public sealed record SavedHousePlot(string Building, string OutpostOwnerId, float X, float Z);

/// <summary>
/// A house rented out between human factions (<see cref="SaveGame.HouseLeases"/>).
/// </summary>
/// <param name="Building">The house's building key.</param>
/// <param name="Name">The house's name.</param>
/// <param name="LandlordId">The string id of the faction renting it out.</param>
/// <param name="TenantId">The string id of the faction renting it.</param>
/// <param name="Rent">The rent per game day in cats.</param>
/// <param name="Due">The game hour the next rent is due at.</param>
/// <param name="Warned">Whether the tenant was told the rent is overdue.</param>
/// <param name="EndsAt">The game hour the landlord's notice runs out at; below 0 while none is given.</param>
/// <param name="Site">Whether the house is a site (not a level town house).</param>
public sealed record SavedHouseLease(string Building, string Name, string LandlordId, string TenantId, long Rent, double Due, bool Warned,
    double EndsAt, bool Site);

/// <summary>
/// A daily inn rent set on a player-built bed or storage chest (<see cref="SaveGame.InnRates"/>).
/// </summary>
/// <param name="Site">The bed or storage chest's site id.</param>
/// <param name="Rent">Rent per game day in cats.</param>
public sealed record SavedInnRate(string Site, long Rent);

/// <summary>
/// A storage chest linked to a bed as an inn combo (<see cref="SaveGame.InnLinks"/>).
/// </summary>
/// <param name="Chest">The storage chest's site id.</param>
/// <param name="Bed">The bed's site id.</param>
public sealed record SavedInnLink(string Chest, string Bed);

/// <summary>
/// An active inn lease between human factions (<see cref="SaveGame.InnLeases"/>).
/// </summary>
/// <param name="Site">The rented bed or chest's primary site id.</param>
/// <param name="Name">The unit's display name.</param>
/// <param name="LandlordId">The owning faction's string id.</param>
/// <param name="TenantId">The renting faction's string id.</param>
/// <param name="Rent">Rent per game day in cats.</param>
/// <param name="Due">The game hour the next rent is due at.</param>
/// <param name="Warned">Whether the tenant was warned the rent is overdue.</param>
/// <param name="EndsAt">The game hour the landlord's notice expires at; below 0 for none.</param>
public sealed record SavedInnLease(string Site, string Name, string LandlordId, string TenantId, long Rent, double Due, bool Warned, double EndsAt);

/// <summary>
/// What a player shop counter sells and buys (<see cref="SaveGame.ShopCounters"/>).
/// </summary>
/// <param name="Site">The counter's site id.</param>
/// <param name="OwnerId">The string id of the faction that runs it.</param>
/// <param name="Open">Whether its Trade switch is on.</param>
/// <param name="Prices">The unit sale prices, in the order they were set.</param>
/// <param name="Orders">The buy orders, in the order they were made.</param>
public sealed record SavedShopCounter(string Site, string OwnerId, bool Open, IReadOnlyList<SavedShopPrice> Prices,
    IReadOnlyList<SavedShopOrder> Orders)
{
    /// <summary>
    /// Whether NPC townsfolk shoppers may buy from this counter (defaults to <see langword="false"/>).
    /// </summary>
    public bool SellToTownsfolk { get; init; }
}

/// <summary>
/// A unit sale price of a <see cref="SavedShopCounter"/>.
/// </summary>
/// <param name="Item">The item's record id.</param>
/// <param name="Price">The price of one in cats.</param>
public sealed record SavedShopPrice(string Item, int Price)
{
    /// <summary>
    /// Quality grade this sale price applies to (0 to 5); -1 for any/default quality.
    /// </summary>
    public sbyte Grade { get; init; } = -1;

    /// <summary>
    /// Whether only that exact grade matches, rather than that grade or higher.
    /// </summary>
    public bool Exact { get; init; }
}

/// <summary>
/// A buy order of a <see cref="SavedShopCounter"/>.
/// </summary>
/// <param name="Item">The item's record id.</param>
/// <param name="Price">The price paid for one in cats.</param>
/// <param name="Count">How many are still wanted.</param>
/// <param name="Grade">The quality grade asked for (0 to 5); -1 for any.</param>
/// <param name="Exact">Whether only that grade counts, not a better one.</param>
public sealed record SavedShopOrder(string Item, int Price, int Count, sbyte Grade, bool Exact)
{
    /// <summary>
    /// Whether this buy order stays open continuously without decrementing its count (defaults to <see langword="false"/>).
    /// </summary>
    public bool Permanent { get; init; }
}

/// <summary>
/// Persisted dedicated-server daily property upkeep billing state (<see cref="SaveGame.PropertyUpkeep"/>).
/// </summary>
/// <param name="LastDay">The last in-game day index (<c>floor(gameHours / 24)</c>) initialized or billed for upkeep.</param>
/// <param name="Carries">Fractional remainder of daily town property upkeep in <c>(0, 1)</c>, keyed by faction string id.</param>
public sealed record SavedPropertyUpkeep(int LastDay, IReadOnlyDictionary<string, double> Carries)
{
    /// <summary>
    /// Activity on LastDay, independent of the billing calculation.
    /// </summary>
    public IReadOnlyList<SavedPropertyAccount> Accounts { get; init; } = [];

    /// <summary>
    /// Recent transactions by persistent faction id, newest first.
    /// </summary>
    public IReadOnlyDictionary<string, PropertyTransaction[]> Ledger { get; init; } = new Dictionary<string, PropertyTransaction[]>();
}

/// <summary>
/// A faction's daily transactions for a house key or an outpost instance id.
/// </summary>
public sealed record SavedPropertyAccount(string Faction, string Building, string Town, PropertyFinances Amounts);

/// <summary>
/// A single settlement. Amount is signed before any shop withholding, which is positive and applies only to sales.
/// </summary>
public sealed record PropertyTransaction(double Hours, PropertyTransactionKind Kind, string Name, long Amount, long Withheld = 0);

/// <summary>
/// Stable transaction codes used by both the save and the faction snapshot.
/// </summary>
public enum PropertyTransactionKind : byte
{
    /// <summary>
    /// Property upkeep.
    /// </summary>
    Property = 0,

    /// <summary>
    /// Building upkeep.
    /// </summary>
    Buildings = 1,

    /// <summary>
    /// Shop sale outside a player town.
    /// </summary>
    Sale = 2,

    /// <summary>
    /// Shop sale in a player town.
    /// </summary>
    TownSale = 3,

    /// <summary>
    /// Tax collected by a town.
    /// </summary>
    TaxIncome = 4,

    /// <summary>
    /// House or inn rent.
    /// </summary>
    Rent = 5,

    /// <summary>
    /// Unused rent refunded.
    /// </summary>
    Refund = 6,

    /// <summary>
    /// House purchase or sale.
    /// </summary>
    House = 7,

    /// <summary>
    /// One-time payment for newly founded outposts.
    /// </summary>
    Founding = 8,
}

/// <summary>
/// Actual property payments and shop receipts in cats for one game day. Sales are gross and proceeds are the amount credited to the seller.
/// </summary>
public sealed record PropertyFinances(long PropertyPaid, long BuildingPaid, long Sales, long Fees, long TaxPaid, long TaxReceived, long Proceeds);

/// <summary>
/// Meitou's house-market sidecar (<see cref="SaveGame.HouseMarketName"/>, docs/formats/save.md "House market"): UTF-8 JSON
/// <c>{ "format": 1, "listings": [...], "deeds": [...], "reclaims": [...], "plots": [...], "leases": [...], "counters": [...] }</c>, all but the
/// listings left out while empty. A malformed file loads as none, with a console warning.
/// </summary>
static class HouseMarketFile
{
    #region Reading

    /// <summary>
    /// The JSON format version.
    /// </summary>
    const int Format = 1;

    /// <summary>
    /// Reads the sidecar into <paramref name="game"/>'s lists when <paramref name="folder"/> has one.
    /// </summary>
    public static void Read(SaveFolder folder, SaveGame game)
    {
        if (!folder.Exists(SaveGame.HouseMarketName)) return;

        try
        {
            using var doc = JsonDocument.Parse(folder.ReadAllBytes(SaveGame.HouseMarketName));
            ReadRoot(doc.RootElement, game);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or KeyNotFoundException or OverflowException)
        {
            Console.Error.WriteLine($"Ignoring malformed {SaveGame.HouseMarketName}: {e.Message}");
        }
    }

    /// <summary>
    /// Reads the root object's arrays; a root of another format is ignored with a warning.
    /// </summary>
    static void ReadRoot(JsonElement root, SaveGame game)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("format", out var format)
            || format.ValueKind != JsonValueKind.Number
            || format.GetInt32() != Format
            || !root.TryGetProperty("listings", out var listings)
            || listings.ValueKind != JsonValueKind.Array)
        {
            Console.Error.WriteLine($"Ignoring invalid {SaveGame.HouseMarketName}: unexpected JSON format.");
            return;
        }

        foreach (var item in listings.EnumerateArray())
        {
            if (ReadListing(item) is { } entry) game.HouseListings.Add(entry);
        }

        foreach (var item in Items(root, "deeds"))
        {
            if (ReadDeed(item) is { } deed) game.HouseDeeds.Add(deed);
        }

        foreach (var item in Items(root, "reclaims"))
        {
            if (ReadReclaim(item) is { } reclaim) game.HouseReclaims.Add(reclaim);
        }

        foreach (var item in Items(root, "plots"))
        {
            if (ReadPlot(item) is { } plot) game.HousePlots.Add(plot);
        }

        foreach (var item in Items(root, "leases"))
        {
            if (ReadLease(item) is { } lease) game.HouseLeases.Add(lease);
        }

        foreach (var item in Items(root, "innRates"))
        {
            if (ReadInnRate(item) is { } rate) game.InnRates.Add(rate);
        }

        foreach (var item in Items(root, "innLinks"))
        {
            if (ReadInnLink(item) is { } link) game.InnLinks.Add(link);
        }

        foreach (var item in Items(root, "innLeases"))
        {
            if (ReadInnLease(item) is { } lease) game.InnLeases.Add(lease);
        }

        foreach (var item in Items(root, "counters"))
        {
            if (ReadCounter(item) is { } counter) game.ShopCounters.Add(counter);
        }

        game.PropertyUpkeep = ReadUpkeep(root);
        if (root.TryGetProperty("projects", out var projects)) game.ClanProjects = projects.GetRawText();
    }

    /// <summary>
    /// The objects of the array <paramref name="name"/> of <paramref name="root"/>; none when it is missing or no array.
    /// </summary>
    static IEnumerable<JsonElement> Items(JsonElement root, string name) =>
        root.TryGetProperty(name, out var array) && array.ValueKind == JsonValueKind.Array
            ? array.EnumerateArray().Where(static e => e.ValueKind == JsonValueKind.Object)
            : Enumerable.Empty<JsonElement>();

    /// <summary>
    /// One listing; null for an incomplete or non-positive one.
    /// </summary>
    static SavedHouseListing? ReadListing(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object) return null;
        if (Text(item, "building") is not { Length: > 0 } building || Text(item, "sellerFactionId") is not { } seller) return null;
        if (Number(item, "price") is not { } priceEl) return null;

        long price = priceEl.GetInt64();
        return price > 0 ? new SavedHouseListing(building, seller, price, Flag(item, "rent")) : null;
    }

    /// <summary>
    /// One deed; null for an incomplete one.
    /// </summary>
    static SavedHouseDeed? ReadDeed(JsonElement item)
    {
        if (Text(item, "building") is not { Length: > 0 } building || Text(item, "holder") is not { Length: > 0 } holder) return null;

        return Number(item, "paid") is { } paid ? new SavedHouseDeed(building, holder, Math.Max(0, paid.GetInt64())) : null;
    }

    /// <summary>
    /// One pending reclaim; null for an incomplete one.
    /// </summary>
    static SavedHouseReclaim? ReadReclaim(JsonElement item)
    {
        if (Text(item, "building") is not { Length: > 0 } building
            || Text(item, "landlord") is not { Length: > 0 } landlord
            || Text(item, "holder") is not { Length: > 0 } holder
            || Number(item, "cost") is not { } cost
            || Number(item, "due") is not { } due)
            return null;

        return new SavedHouseReclaim(building, Text(item, "name") ?? building, landlord, Flag(item, "byAdmin"), holder, Math.Max(0, cost.GetInt64()),
            due.GetDouble());
    }

    /// <summary>
    /// One plot's outpost; null for an incomplete one.
    /// </summary>
    static SavedHousePlot? ReadPlot(JsonElement item)
    {
        if (Text(item, "building") is not { Length: > 0 } building || Text(item, "owner") is not { Length: > 0 } owner) return null;
        if (Number(item, "x") is not { } x || Number(item, "z") is not { } z) return null;

        return new SavedHousePlot(building, owner, x.GetSingle(), z.GetSingle());
    }

    /// <summary>
    /// One lease; null for an incomplete one or one without rent.
    /// </summary>
    static SavedHouseLease? ReadLease(JsonElement item)
    {
        if (Text(item, "building") is not { Length: > 0 } building
            || Text(item, "landlord") is not { Length: > 0 } landlord
            || Text(item, "tenant") is not { Length: > 0 } tenant
            || Number(item, "rent") is not { } rent
            || Number(item, "due") is not { } due
            || rent.GetInt64() < 1)
            return null;

        double endsAt = Number(item, "endsAt") is { } ends ? ends.GetDouble() : -1;
        return new SavedHouseLease(building, Text(item, "name") ?? building, landlord, tenant, rent.GetInt64(), due.GetDouble(),
            Flag(item, "warned"), endsAt, Flag(item, "site"));
    }

    /// <summary>
    /// One inn rental rate; null for an incomplete or non-positive one.
    /// </summary>
    static SavedInnRate? ReadInnRate(JsonElement item)
    {
        if (Text(item, "site") is not { Length: > 0 } site || Number(item, "rent") is not { } rent || rent.GetInt64() < 1) return null;

        return new SavedInnRate(site, rent.GetInt64());
    }

    /// <summary>
    /// One chest-to-bed link; null for an incomplete one.
    /// </summary>
    static SavedInnLink? ReadInnLink(JsonElement item)
    {
        if (Text(item, "chest") is not { Length: > 0 } chest || Text(item, "bed") is not { Length: > 0 } bed || chest == bed) return null;

        return new SavedInnLink(chest, bed);
    }

    /// <summary>
    /// One inn lease; null for an incomplete one or one without rent.
    /// </summary>
    static SavedInnLease? ReadInnLease(JsonElement item)
    {
        if (Text(item, "site") is not { Length: > 0 } site
            || Text(item, "landlord") is not { Length: > 0 } landlord
            || Text(item, "tenant") is not { Length: > 0 } tenant
            || Number(item, "rent") is not { } rent
            || Number(item, "due") is not { } due
            || rent.GetInt64() < 1)
            return null;

        double endsAt = Number(item, "endsAt") is { } ends ? ends.GetDouble() : -1;
        return new SavedInnLease(site, Text(item, "name") ?? site, landlord, tenant, rent.GetInt64(), due.GetDouble(), Flag(item, "warned"), endsAt);
    }

    /// <summary>
    /// One shop counter with its prices and buy orders, those incomplete or not positive left out; null for an incomplete counter.
    /// </summary>
    static SavedShopCounter? ReadCounter(JsonElement item)
    {
        if (Text(item, "site") is not { Length: > 0 } site || Text(item, "owner") is not { Length: > 0 } owner) return null;

        var prices = new List<SavedShopPrice>();
        foreach (var entry in Items(item, "prices"))
        {
            if (Text(entry, "item") is not { Length: > 0 } record || Positive(entry, "price") is not { } price) continue;

            sbyte grade = Number(entry, "grade") is { } asked ? asked.GetSByte() : (sbyte)-1;
            prices.Add(new(record, price) { Grade = grade, Exact = Flag(entry, "exact") });
        }

        var orders = new List<SavedShopOrder>();
        foreach (var entry in Items(item, "orders"))
        {
            bool permanent = Flag(entry, "permanent");
            if (Text(entry, "item") is not { Length: > 0 } record || Positive(entry, "price") is not { } price) continue;

            int count = Positive(entry, "count") ?? (permanent ? 1 : 0);
            if (count <= 0) continue;

            sbyte grade = Number(entry, "grade") is { } asked ? asked.GetSByte() : (sbyte)-1;
            orders.Add(new(record, price, count, grade, Flag(entry, "exact")) { Permanent = permanent });
        }

        return new SavedShopCounter(site, owner, Flag(item, "open"), prices, orders)
        {
            SellToTownsfolk = Flag(item, "sellToTownsfolk"),
        };
    }

    /// <summary>
    /// Persisted daily property upkeep billing state; null when missing or malformed.
    /// </summary>
    static SavedPropertyUpkeep? ReadUpkeep(JsonElement root)
    {
        if (!root.TryGetProperty("upkeep", out var upkeep) || upkeep.ValueKind != JsonValueKind.Object) return null;
        if (Number(upkeep, "lastDay") is not { } lastDayEl || !lastDayEl.TryGetInt32(out int lastDay)) return null;

        var carries = new Dictionary<string, double>(StringComparer.Ordinal);
        if (upkeep.TryGetProperty("carries", out var carriesEl) && carriesEl.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in carriesEl.EnumerateObject())
            {
                if (prop.Name.Length == 0 || prop.Value.ValueKind != JsonValueKind.Number) continue;
                if (!prop.Value.TryGetDouble(out double value) || !double.IsFinite(value) || value <= 0 || value >= 1) continue;

                carries[prop.Name] = value;
            }
        }

        return new SavedPropertyUpkeep(lastDay, carries) { Accounts = ReadAccounts(upkeep), Ledger = ReadLedger(upkeep) };
    }

    /// <summary>
    /// Keep a damaged ledger independent of ownership and billing state.
    /// </summary>
    static Dictionary<string, PropertyTransaction[]> ReadLedger(JsonElement upkeep)
    {
        if (!upkeep.TryGetProperty("ledger", out var ledger) || ledger.ValueKind != JsonValueKind.Object) return [];

        try
        {
            return ledger.Deserialize<Dictionary<string, PropertyTransaction[]>>() ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>
    /// Older saves have no activity. Ignore malformed report rows independently of the billing state.
    /// </summary>
    static List<SavedPropertyAccount> ReadAccounts(JsonElement upkeep)
    {
        List<SavedPropertyAccount> result = [];
        if (!upkeep.TryGetProperty("accounts", out var rows) || rows.ValueKind != JsonValueKind.Array) return result;

        foreach (var row in rows.EnumerateArray())
        {
            try
            {
                if (row.Deserialize<SavedPropertyAccount>() is { Faction.Length: > 0, Building: not null, Town: not null, Amounts: not null } account)
                    result.Add(account);
            }
            catch (JsonException)
            {
                continue;
            }
        }

        return result;
    }

    /// <summary>
    /// The number member <paramref name="name"/> as an int above 0; null when missing, no number or not positive.
    /// </summary>
    static int? Positive(JsonElement item, string name) => Number(item, name) is { } e && e.GetInt32() is > 0 and var value ? value : null;

    /// <summary>
    /// Whether the member <paramref name="name"/> is true; false when missing.
    /// </summary>
    static bool Flag(JsonElement item, string name) => item.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.True;

    /// <summary>
    /// The string member <paramref name="name"/>; null when missing or no string.
    /// </summary>
    static string? Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;

    /// <summary>
    /// The number member <paramref name="name"/>; null when missing or no number.
    /// </summary>
    static JsonElement? Number(JsonElement item, string name) =>
        item.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.Number ? e : null;

    #endregion

    #region Writing

    /// <summary>
    /// Whether <paramref name="game"/> has nothing for the sidecar (then no file is written).
    /// </summary>
    public static bool IsEmpty(SaveGame game) =>
        game.HouseListings.Count == 0 && game.HouseDeeds.Count == 0 && game.HouseReclaims.Count == 0 && game.HousePlots.Count == 0
        && game.HouseLeases.Count == 0 && game.InnRates.Count == 0 && game.InnLinks.Count == 0 && game.InnLeases.Count == 0
        && game.ShopCounters.Count == 0 && game.PropertyUpkeep is null && game.ClanProjects is null;

    /// <summary>
    /// The sidecar's bytes for <paramref name="game"/>.
    /// </summary>
    public static byte[] Write(SaveGame game)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteNumber("format", Format);
            WriteListings(w, game.HouseListings);
            if (game.HouseDeeds.Count > 0) WriteDeeds(w, game.HouseDeeds);
            if (game.HouseReclaims.Count > 0) WriteReclaims(w, game.HouseReclaims);
            if (game.HousePlots.Count > 0) WritePlots(w, game.HousePlots);
            if (game.HouseLeases.Count > 0) WriteLeases(w, game.HouseLeases);
            if (game.InnRates.Count > 0) WriteInnRates(w, game.InnRates);
            if (game.InnLinks.Count > 0) WriteInnLinks(w, game.InnLinks);
            if (game.InnLeases.Count > 0) WriteInnLeases(w, game.InnLeases);
            if (game.ShopCounters.Count > 0) WriteCounters(w, game.ShopCounters);
            if (game.ClanProjects is { } projects)
            {
                w.WritePropertyName("projects");
                w.WriteRawValue(projects);
            }

            if (game.PropertyUpkeep is { } upkeep) WriteUpkeep(w, upkeep);
            w.WriteEndObject();
        }

        return stream.ToArray();
    }

    /// <summary>
    /// The listings array.
    /// </summary>
    static void WriteListings(Utf8JsonWriter w, List<SavedHouseListing> listings)
    {
        w.WriteStartArray("listings");
        foreach (var listing in listings)
        {
            w.WriteStartObject();
            w.WriteString("building", listing.Building);
            w.WriteString("sellerFactionId", listing.SellerFactionId);
            w.WriteNumber("price", listing.Price);
            if (listing.Rent) w.WriteBoolean("rent", true);
            w.WriteEndObject();
        }

        w.WriteEndArray();
    }

    /// <summary>
    /// The deeds array.
    /// </summary>
    static void WriteDeeds(Utf8JsonWriter w, List<SavedHouseDeed> deeds)
    {
        w.WriteStartArray("deeds");
        foreach (var deed in deeds)
        {
            w.WriteStartObject();
            w.WriteString("building", deed.Building);
            w.WriteString("holder", deed.HolderId);
            w.WriteNumber("paid", deed.Paid);
            w.WriteEndObject();
        }

        w.WriteEndArray();
    }

    /// <summary>
    /// The pending reclaims array.
    /// </summary>
    static void WriteReclaims(Utf8JsonWriter w, List<SavedHouseReclaim> reclaims)
    {
        w.WriteStartArray("reclaims");
        foreach (var reclaim in reclaims)
        {
            w.WriteStartObject();
            w.WriteString("building", reclaim.Building);
            w.WriteString("name", reclaim.Name);
            w.WriteString("landlord", reclaim.LandlordId);
            if (reclaim.ByAdmin) w.WriteBoolean("byAdmin", true);
            w.WriteString("holder", reclaim.HolderId);
            w.WriteNumber("cost", reclaim.Cost);
            w.WriteNumber("due", reclaim.Due);
            w.WriteEndObject();
        }

        w.WriteEndArray();
    }

    /// <summary>
    /// The plots array.
    /// </summary>
    static void WritePlots(Utf8JsonWriter w, List<SavedHousePlot> plots)
    {
        w.WriteStartArray("plots");
        foreach (var plot in plots)
        {
            w.WriteStartObject();
            w.WriteString("building", plot.Building);
            w.WriteString("owner", plot.OutpostOwnerId);
            w.WriteNumber("x", plot.X);
            w.WriteNumber("z", plot.Z);
            w.WriteEndObject();
        }

        w.WriteEndArray();
    }

    /// <summary>
    /// The leases array.
    /// </summary>
    static void WriteLeases(Utf8JsonWriter w, List<SavedHouseLease> leases)
    {
        w.WriteStartArray("leases");
        foreach (var lease in leases)
        {
            w.WriteStartObject();
            w.WriteString("building", lease.Building);
            w.WriteString("name", lease.Name);
            w.WriteString("landlord", lease.LandlordId);
            w.WriteString("tenant", lease.TenantId);
            w.WriteNumber("rent", lease.Rent);
            w.WriteNumber("due", lease.Due);
            if (lease.Warned) w.WriteBoolean("warned", true);
            if (lease.EndsAt >= 0) w.WriteNumber("endsAt", lease.EndsAt);
            if (lease.Site) w.WriteBoolean("site", true);
            w.WriteEndObject();
        }

        w.WriteEndArray();
    }

    /// <summary>
    /// The inn rental rates array.
    /// </summary>
    static void WriteInnRates(Utf8JsonWriter w, List<SavedInnRate> rates)
    {
        w.WriteStartArray("innRates");
        foreach (var rate in rates)
        {
            w.WriteStartObject();
            w.WriteString("site", rate.Site);
            w.WriteNumber("rent", rate.Rent);
            w.WriteEndObject();
        }

        w.WriteEndArray();
    }

    /// <summary>
    /// The inn chest-to-bed links array.
    /// </summary>
    static void WriteInnLinks(Utf8JsonWriter w, List<SavedInnLink> links)
    {
        w.WriteStartArray("innLinks");
        foreach (var link in links)
        {
            w.WriteStartObject();
            w.WriteString("chest", link.Chest);
            w.WriteString("bed", link.Bed);
            w.WriteEndObject();
        }

        w.WriteEndArray();
    }

    /// <summary>
    /// The active inn leases array.
    /// </summary>
    static void WriteInnLeases(Utf8JsonWriter w, List<SavedInnLease> leases)
    {
        w.WriteStartArray("innLeases");
        foreach (var lease in leases)
        {
            w.WriteStartObject();
            w.WriteString("site", lease.Site);
            w.WriteString("name", lease.Name);
            w.WriteString("landlord", lease.LandlordId);
            w.WriteString("tenant", lease.TenantId);
            w.WriteNumber("rent", lease.Rent);
            w.WriteNumber("due", lease.Due);
            if (lease.Warned) w.WriteBoolean("warned", true);
            if (lease.EndsAt >= 0) w.WriteNumber("endsAt", lease.EndsAt);
            w.WriteEndObject();
        }

        w.WriteEndArray();
    }

    /// <summary>
    /// The player shop counters array.
    /// </summary>
    static void WriteCounters(Utf8JsonWriter w, List<SavedShopCounter> counters)
    {
        w.WriteStartArray("counters");
        foreach (var counter in counters)
        {
            w.WriteStartObject();
            w.WriteString("site", counter.Site);
            w.WriteString("owner", counter.OwnerId);
            if (counter.Open) w.WriteBoolean("open", true);
            if (counter.SellToTownsfolk) w.WriteBoolean("sellToTownsfolk", true);
            if (counter.Prices.Count > 0) WritePrices(w, counter.Prices);
            if (counter.Orders.Count > 0) WriteOrders(w, counter.Orders);
            w.WriteEndObject();
        }

        w.WriteEndArray();
    }

    /// <summary>
    /// A counter's sale prices.
    /// </summary>
    static void WritePrices(Utf8JsonWriter w, IReadOnlyList<SavedShopPrice> prices)
    {
        w.WriteStartArray("prices");
        foreach (var price in prices)
        {
            w.WriteStartObject();
            w.WriteString("item", price.Item);
            w.WriteNumber("price", price.Price);
            if (price.Grade >= 0) w.WriteNumber("grade", price.Grade);
            if (price.Exact) w.WriteBoolean("exact", true);
            w.WriteEndObject();
        }

        w.WriteEndArray();
    }

    /// <summary>
    /// A counter's buy orders.
    /// </summary>
    static void WriteOrders(Utf8JsonWriter w, IReadOnlyList<SavedShopOrder> orders)
    {
        w.WriteStartArray("orders");
        foreach (var order in orders)
        {
            w.WriteStartObject();
            w.WriteString("item", order.Item);
            w.WriteNumber("price", order.Price);
            w.WriteNumber("count", order.Count);
            if (order.Grade >= 0) w.WriteNumber("grade", order.Grade);
            if (order.Exact) w.WriteBoolean("exact", true);
            if (order.Permanent) w.WriteBoolean("permanent", true);
            w.WriteEndObject();
        }

        w.WriteEndArray();
    }

    /// <summary>
    /// The persisted daily property upkeep billing state.
    /// </summary>
    static void WriteUpkeep(Utf8JsonWriter w, SavedPropertyUpkeep upkeep)
    {
        w.WriteStartObject("upkeep");
        w.WriteNumber("lastDay", upkeep.LastDay);
        if (upkeep.Ledger.Count > 0)
        {
            w.WritePropertyName("ledger");
            JsonSerializer.Serialize(w, upkeep.Ledger);
        }

        if (upkeep.Accounts.Count > 0)
        {
            w.WritePropertyName("accounts");
            JsonSerializer.Serialize(w, upkeep.Accounts);
        }

        if (upkeep.Carries.Count > 0)
        {
            w.WriteStartObject("carries");
            foreach (var (id, value) in upkeep.Carries.OrderBy(static c => c.Key, StringComparer.Ordinal))
            {
                if (value > 0 && value < 1 && double.IsFinite(value)) w.WriteNumber(id, value);
            }

            w.WriteEndObject();
        }

        w.WriteEndObject();
    }

    #endregion
}
