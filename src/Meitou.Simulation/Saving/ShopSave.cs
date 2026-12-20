using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Population;
using Meitou.Simulation.Trading;

namespace Meitou.Simulation.Saving;

/// <summary>
/// A trader squad's shop on its PLATOON (docs/game/economy.md "Shops and transactions"): the original's <c>inventory refresh time</c>
/// (absolute game hours of the next restock) and Meitou's own <c>meitou shop</c> (a virtual squad shop's stock, as <see cref="ContainerSave"/>'s
/// JSON; <c>[]</c> when sold out, and always for a building shop or a bag-backed squad shop whose goods are saved with its containers or its
/// members' worn backpacks), <c>meitou shop fills</c> (<see cref="Shop.Fills"/>, the next fill's roll key) and <c>meitou shop bags</c>
/// (<see cref="Shop.UsesBags"/>, written only when set). The purse is the platoon's <c>money</c>, the player factions' shares of it
/// <c>meitou player purses</c>. A save without <c>meitou shop</c> (the original's) keeps a building shop or a bag-backed homeless trader squad as
/// filled, its goods in its containers or worn backpacks, until its <c>inventory refresh time</c>; a bagless squad shop there gets a fresh fill. An
/// older Meitou save kept a building shop's or homeless trader's stock under the key with its containers or bags empty: read, it goes to the
/// containers (<see cref="ShopView.Adopt"/>) or the worn backpacks. A player squad's shop a code mod gave it (<see cref="SetSquadShop"/>) is saved
/// on its player platoon under Meitou keys only (<see cref="WritePlayer"/>); its purse is the squad's own (<see cref="ModSquadSave"/>).
/// </summary>
internal static class ShopSave
{
    /// <summary>
    /// The PLATOON keys: the original's restock time, and Meitou's stock, fill key and bag-backed mark.
    /// </summary>
    public const string RefreshKey = "inventory refresh time", StockKey = "meitou shop", FillsKey = "meitou shop fills",
        BagsKey = "meitou shop bags";
    /// <summary>
    /// A player platoon's further shop keys: the next restock in absolute game hours, the mod that gave the shop and its template.
    /// </summary>
    public const string PlayerRestockKey = "meitou shop restock", OwnerKey = "meitou shop owner", TemplateKey = "meitou shop template";
    /// <summary>
    /// The PLATOON keys of a shop waiting for a new vendor (the server's vendor respawn, written only while it waits): since when in absolute game
    /// hours (<see cref="Shop.VendorGoneHours"/>), the lasting id of the vendor that went as 16 hex digits (<see cref="Shop.MissingVendor"/>) and
    /// its CHARACTER record (<see cref="Shop.MissingVendorRecord"/>).
    /// </summary>
    public const string VendorGoneKey = "meitou vendor gone", MissingVendorKey = "meitou vendor", MissingVendorRecordKey = "meitou vendor record";
    /// <summary>
    /// The PLATOON key of a shop whose restock countdown waits for its first trade (<see cref="Shop.RestockWaits"/>, the server's daily restock),
    /// written only while it waits.
    /// </summary>
    public const string RestockWaitsKey = "meitou restock waits";
    /// <summary>
    /// The PLATOON key of the player factions' shares of the purse (<see cref="Shop.PlayerPurses"/>, the server's per-player vendor cats): a JSON
    /// object of faction string ids and cats, written only while a faction has a share.
    /// </summary>
    public const string PlayerPursesKey = "meitou player purses";
    /// <summary>
    /// The rows of the grid an older save's building shop stock is read into (its packed stock was at most a few hundred rows high).
    /// </summary>
    const int OldStockRows = 4096;

    /// <summary>
    /// Writes the shop over the platoon's keys; a squad with no shop keeps what was read.
    /// </summary>
    public static void Write(FcsRecord platoon, Shop? shop, World world, PopulationData data)
    {
        if (shop is null) return;
        platoon.Floats[RefreshKey] = (float)(world.GameHours + (shop.NextRestockTick - world.Tick) * BodySystem.HoursPerTick);
        platoon.Ints[FillsKey] = shop.Fills;
        // A building or bag-backed shop's goods are saved with its containers or bags, unless not handed over yet.
        bool own = shop.Building is null && !shop.UsesBags || shop.View.Pending;
        platoon.Strings[StockKey] = own ? ContainerSave.Write(shop.Stock) ?? "[]" : "[]";
        WriteBags(platoon, shop);
        WriteRestockWait(platoon, shop);
        WritePlayerPurses(platoon, shop, data);
        WriteVendorWait(platoon, shop);
    }

    /// <summary>
    /// Writes <see cref="BagsKey"/> while the squad shop keeps its goods in its members' worn backpacks, or removes it.
    /// </summary>
    static void WriteBags(FcsRecord platoon, Shop shop)
    {
        if (shop.UsesBags) platoon.Bools[BagsKey] = true;
        else platoon.Bools.Remove(BagsKey);
    }

    /// <summary>
    /// Writes <see cref="RestockWaitsKey"/> while the shop's restock waits for its first trade, or removes it.
    /// </summary>
    static void WriteRestockWait(FcsRecord platoon, Shop shop)
    {
        if (shop.RestockWaits) platoon.Bools[RestockWaitsKey] = true;
        else platoon.Bools.Remove(RestockWaitsKey);
    }

    /// <summary>
    /// Writes <see cref="PlayerPursesKey"/> while a player faction has a share of the shop's purse, or removes it.
    /// </summary>
    static void WritePlayerPurses(FcsRecord platoon, Shop shop, PopulationData data)
    {
        var shares = new JsonObject();
        foreach (var (faction, share) in shop.PlayerPurses)
        {
            if (data.Relations.Contains(faction)) shares[data.Relations.Record(faction).Id] = share;
        }

        WriteName(platoon, PlayerPursesKey, shares.Count > 0 ? shares.ToJsonString() : null);
    }

    /// <summary>
    /// Reads the player factions' shares of the shop's purse (<see cref="WritePlayerPurses"/>); a faction the data does not have is skipped, and
    /// a value that is not a JSON object reads none.
    /// </summary>
    static void ReadPlayerPurses(FcsRecord platoon, Shop shop, PopulationData data)
    {
        if (platoon.Strings.GetValueOrDefault(PlayerPursesKey) is not { Length: > 0 } text) return;

        JsonNode? json;
        try
        {
            json = JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            return;
        }

        if (json is not JsonObject shares) return;
        foreach (var (id, value) in shares)
        {
            if (data.FactionIndex(id) is var faction and >= 0 && value is JsonValue v && v.TryGetValue(out long share))
                shop.AddToPurse(faction, share);
        }
    }

    /// <summary>
    /// Writes the shop's wait for a new vendor over the platoon's keys (<see cref="VendorGoneKey"/> and the next two), or removes them when it has
    /// a vendor.
    /// </summary>
    static void WriteVendorWait(FcsRecord platoon, Shop shop)
    {
        if (!shop.VendorAway)
        {
            platoon.Floats.Remove(VendorGoneKey);
            platoon.Strings.Remove(MissingVendorKey);
            platoon.Strings.Remove(MissingVendorRecordKey);
            return;
        }

        platoon.Floats[VendorGoneKey] = (float)shop.VendorGoneHours;
        WriteName(platoon, MissingVendorKey, shop.MissingVendor.IsNone ? null : shop.MissingVendor.ToString());
        WriteName(platoon, MissingVendorRecordKey, shop.MissingVendorRecord);
    }

    /// <summary>
    /// Whether a PLATOON was saved with its shop waiting for a new vendor (<see cref="VendorGoneKey"/>).
    /// </summary>
    public static bool WaitsForVendor(FcsRecord platoon) => platoon.Floats.ContainsKey(VendorGoneKey);

    /// <summary>
    /// Reads the shop's wait for a new vendor from the platoon's keys (<see cref="WriteVendorWait"/>); none without <see cref="VendorGoneKey"/>.
    /// </summary>
    static void ReadVendorWait(FcsRecord platoon, Shop shop)
    {
        if (!platoon.Floats.TryGetValue(VendorGoneKey, out float since)) return;

        shop.VendorGoneHours = since;
        string? vendor = platoon.Strings.GetValueOrDefault(MissingVendorKey);
        if (ulong.TryParse(vendor, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong id))
            shop.MissingVendor = new LastingId(id);
        shop.MissingVendorRecord = platoon.Strings.GetValueOrDefault(MissingVendorRecordKey) is { Length: > 0 } record ? record : null;
    }

    /// <summary>
    /// Drops a town platoon's stock and fill key, so the shop it left (settled into its old town's containers) is not read back for it.
    /// </summary>
    public static void Forget(FcsRecord platoon)
    {
        platoon.Strings.Remove(StockKey);
        platoon.Ints.Remove(FillsKey);
        platoon.Bools.Remove(BagsKey);
    }

    /// <summary>
    /// The shop a Meitou save holds for <paramref name="squad"/> (made from a saved platoon, its home and members already set); null without one.
    /// A squad whose template fills no shop gets back the stock a trade gave it (<see cref="TradeSystem.UnfilledShop"/>; a housed or bag-backed
    /// squad's goes back to its containers or worn backpacks).
    /// </summary>
    public static Shop? Read(World world, Squad squad, FcsRecord platoon, PopulationData data)
    {
        if (!platoon.Strings.TryGetValue(StockKey, out var text)) return OriginalShop(world, squad, platoon, data);
        if (TradeSystem.TemplateRecord(data, squad.TemplateId) is not { HasShop: true } template) return Unfilled(world, text, squad, data);

        var terms = TradeSystem.TermsOf(squad, template);
        bool usesBags = squad.HomeBuilding is null && (platoon.Bools.GetValueOrDefault(BagsKey) || TradeSystem.HasBags(world, squad));
        var shop = HomeShop(squad, terms) ?? new Shop { Terms = terms, UsesBags = usesBags };
        ReadStock(world, squad, text, shop, data);
        shop.Fills = platoon.Ints.GetValueOrDefault(FillsKey);
        SetRestock(world, platoon, shop, template);
        shop.RestockWaits = platoon.Bools.GetValueOrDefault(RestockWaitsKey);
        ReadPlayerPurses(platoon, shop, data);
        ReadVendorWait(platoon, shop);
        return shop;
    }

    /// <summary>
    /// The shop of a trader the original saved (its PLATOON has the original's <c>inventory refresh time</c> and no <c>meitou shop</c>), counted as
    /// filled: the original fills a shop when its squad is made and again only once that time passes (docs/game/economy.md "Restock"), and the
    /// goods are its containers' (<see cref="FurnitureInventorySave"/>) or, for a homeless squad whose members wear backpacks, its worn backpacks'.
    /// Null for any other squad (a bagless homeless squad shop gets a fresh fill).
    /// </summary>
    static Shop? OriginalShop(World world, Squad squad, FcsRecord platoon, PopulationData data)
    {
        if (!platoon.Floats.ContainsKey(RefreshKey)) return null;
        if (TradeSystem.TemplateRecord(data, squad.TemplateId) is not { HasShop: true } template) return null;

        var terms = TradeSystem.TermsOf(squad, template);
        var shop = HomeShop(squad, terms)
            ?? (squad.HomeBuilding is null && TradeSystem.HasBags(world, squad) ? new Shop { Terms = terms, UsesBags = true } : null);
        if (shop is null) return null;

        shop.Fills = 1;
        SetRestock(world, platoon, shop, template);
        return shop;
    }

    /// <summary>
    /// The building shop the trade system makes for the squad (<see cref="TradeSystem"/> <c>MakeShop</c>): a housed trader has one when its home has
    /// stock containers, whether or not it makes prisoner or slave squads (docs/game/economy.md); null otherwise.
    /// </summary>
    static Shop? HomeShop(Squad squad, Trader terms) => squad.HomeBuilding is { } home ? Shop.ForBuilding(home, terms) : null;

    /// <summary>
    /// The next restock from the PLATOON's <c>inventory refresh time</c>, at most one refresh away (engine choice: older Meitou saves pushed it out
    /// by the save's clock at each load), or a game day with the server's daily restock (<see cref="DailyRestock.MaxHours"/>).
    /// </summary>
    static void SetRestock(World world, FcsRecord platoon, Shop shop, SquadTemplate template)
    {
        double hours = Math.Clamp(platoon.Floats.GetValueOrDefault(RefreshKey) - world.GameHours, 0, DailyRestock.MaxHours(world, template));
        shop.NextRestockTick = world.Tick + (long)Math.Ceiling(hours / BodySystem.HoursPerTick);
    }

    /// <summary>
    /// Writes a player squad's shop over its platoon's Meitou keys (the stock as <see cref="Write"/> writes a squad shop's, the fill count, the
    /// restock time, the owner and template while named); a squad without one loses them, so a vanilla platoon's record is left as it was.
    /// </summary>
    public static void WritePlayer(FcsRecord platoon, Squad squad, World world)
    {
        // Only a human faction's own squads (a clan's too): another squad written through a player platoon file (a prisoner's) keeps its shop out of
        // these keys.
        if (squad.Shop is not { } shop || squad.Faction != world.Player.Faction && world.Players.Of(squad.Faction) is null)
        {
            platoon.Strings.Remove(StockKey);
            platoon.Ints.Remove(FillsKey);
            platoon.Floats.Remove(PlayerRestockKey);
            platoon.Strings.Remove(OwnerKey);
            platoon.Strings.Remove(TemplateKey);
            return;
        }

        platoon.Strings[StockKey] = ContainerSave.Write(shop.Stock) ?? "[]";
        platoon.Ints[FillsKey] = shop.Fills;
        platoon.Floats[PlayerRestockKey] = (float)(world.GameHours + (shop.NextRestockTick - world.Tick) * BodySystem.HoursPerTick);
        WriteName(platoon, OwnerKey, squad.ShopOwner);
        WriteName(platoon, TemplateKey, squad.ShopTemplate);
    }

    /// <summary>
    /// Sets the string <paramref name="key"/> to <paramref name="value"/>, or removes it for none.
    /// </summary>
    static void WriteName(FcsRecord platoon, string key, string? value)
    {
        if (value is not null) platoon.Strings[key] = value;
        else platoon.Strings.Remove(key);
    }

    /// <summary>
    /// The shop a Meitou save holds for a loaded player squad (<see cref="WritePlayer"/>), its owner and template noted on the squad; null without
    /// one. As <see cref="Trading.TradeSystem"/> makes it: a squad shop with the template's terms, its restock at most one refresh away.
    /// </summary>
    public static Shop? ReadPlayer(World world, Squad squad, FcsRecord platoon, PopulationData data)
    {
        if (!platoon.Strings.TryGetValue(StockKey, out var text)) return null;

        squad.ShopOwner = platoon.Strings.GetValueOrDefault(OwnerKey) is { Length: > 0 } owner ? owner : null;
        squad.ShopTemplate = platoon.Strings.GetValueOrDefault(TemplateKey) is { Length: > 0 } id ? id : null;
        var template = squad.ShopTemplate is { } named ? TradeSystem.TemplateRecord(data, named) : null;
        var shop = new Shop { Terms = TradeSystem.TermsOf(squad, template), Fills = platoon.Ints.GetValueOrDefault(FillsKey) };
        ContainerSave.Read(text, shop.Stock, data.Items, data.FactionIndex);

        double hours = Math.Max(platoon.Floats.GetValueOrDefault(PlayerRestockKey) - world.GameHours, 0);
        if (template is { HasShop: true }) hours = Math.Min(hours, template.VendorsRefreshTime);

        shop.NextRestockTick = world.Tick + (long)Math.Ceiling(hours / BodySystem.HoursPerTick);
        return shop;
    }

    /// <summary>
    /// A fresh unfilled shop of the squad's template with the saved stock <paramref name="text"/>; null when the template has no shop.
    /// </summary>
    static Shop? Unfilled(World world, string text, Squad squad, PopulationData data)
    {
        var shop = TradeSystem.UnfilledShop(world, squad, TradeSystem.TemplateRecord(data, squad.TemplateId));
        if (shop is not null) ReadStock(world, squad, text, shop, data);
        return shop;
    }

    /// <summary>
    /// Reads the saved stock <paramref name="text"/>: a virtual squad shop's into its stock; a building shop's (an older save's) into a grid tall
    /// enough for it, which the trade system hands to the containers once they are registered; a bag-backed squad shop's (an older save's) directly
    /// into its living members' worn backpacks, pack animals first.
    /// </summary>
    static void ReadStock(World world, Squad squad, string text, Shop shop, PopulationData data)
    {
        if (shop.Building is not null)
        {
            if (text == "[]") return;

            shop.Stock = new Inventory(shop.ViewSize.Columns, OldStockRows) { StackBonusMult = Shop.StockStackMult };
            ContainerSave.Read(text, shop.Stock, data.Items, data.FactionIndex);
            shop.View.Adopt();
            return;
        }

        if (!shop.UsesBags)
        {
            ContainerSave.Read(text, shop.Stock, data.Items, data.FactionIndex);
            return;
        }

        if (text == "[]") return;

        var old = new Inventory(Shop.Width, OldStockRows) { StackBonusMult = Shop.StockStackMult };
        ContainerSave.Read(text, old, data.Items, data.FactionIndex);
        var bags = TradeSystem.SquadBags(world, squad, standingOnly: false);

        foreach (var item in old.Items)
        {
            foreach (var bag in bags)
                if (bag.Take(item)) break;
        }
    }
}