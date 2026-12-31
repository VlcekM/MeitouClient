using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Economy;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Trading;

/// <summary>
/// A trader squad's shop: the stock it sells, its trade terms and when it restocks (docs/game/economy.md section 9). The purse is the squad's
/// <see cref="Squad.Money"/>, the game's <c>Platoon+0x88</c>, with each player faction's share (<see cref="PurseFor"/>) on a server. A building
/// shop's goods lie in its home's stock containers (<see cref="Containers"/>), as in the original; a homeless NPC squad whose members wear backpacks
/// keeps its goods in those worn backpacks (<see cref="UsesBags"/>, <c>FUN_14095ab10</c> / <c>FUN_140953850</c>, <b>Verified</b>); a code mod's
/// faction shop or a homeless squad without worn backpacks holds one <see cref="Width"/> x <see cref="Height"/> <see cref="Stock"/> grid. In all
/// cases the trader window is a copy of the goods (<see cref="Window"/>, <see cref="ShopView"/>), as the original's shop wrapper
/// <c>FUN_140953850</c> is.
/// </summary>
public sealed class Shop
{
    /// <summary>
    /// The stock grid's size in cells (<see cref="Width"/> x <see cref="Height"/>).
    /// </summary>
    public const int Width = 18, Height = 18;
    /// <summary>
    /// The stock section's stack bonus (<c>ShopTraderInventory::vfunc_1</c> sets the section's minimum 1 and mult 50, <b>Observed</b> decompile): a
    /// cell holds 50 x the item's <c>stackable</c>.
    /// </summary>
    public const float StockStackMult = 50;

    /// <summary>
    /// The stock: a squad shop's own goods, a building shop's trader window (<see cref="ShopView"/>); cells hold <see cref="StockStackMult"/> x each
    /// item's <c>stackable</c>. The trader window grows on demand as items are added to it.
    /// </summary>
    public Inventory Stock { get; internal set; } = new(Width, Height) { StackBonusMult = StockStackMult };
    /// <summary>
    /// A squad shop's trader window (<see cref="Window"/>).
    /// </summary>
    Inventory _window = new(Width, Height) { StackBonusMult = StockStackMult };
    /// <summary>
    /// The grid the trade window shows and trades on: a copy of the goods (<see cref="ShopView"/>), so their money items and the cells those take
    /// are not in it; a building shop's is its <see cref="Stock"/>, a squad shop's a grid of its own.
    /// </summary>
    internal Inventory Window
    {
        get => Building is null ? _window : Stock;
        set
        {
            if (Building is null) _window = value;
            else Stock = value;
        }
    }
    /// <summary>
    /// The trader's terms the prices read. Changed only when its squad changes faction (<see cref="Factions.Defection.DefectSquad"/>).
    /// </summary>
    public required Trader Terms { get => _terms; init => _terms = value; }

    /// <summary>
    /// <see cref="Terms"/>'s value.
    /// </summary>
    Trader _terms;

    /// <summary>
    /// Gives the shop its squad's new terms (<see cref="Factions.Defection.DefectSquad"/>).
    /// </summary>
    internal void SetTerms(Trader terms) => _terms = terms;
    /// <summary>
    /// A building shop's building (<see cref="Meitou.Data.World.TownBuilding.Key"/>), whose stock containers hold its goods; null for a squad shop.
    /// </summary>
    public string? Building { get; init; }
    /// <summary>
    /// Whether this squad shop's goods lie in its squad's members' worn backpacks (<c>FUN_14095ab10</c>, <c>FUN_140953850</c>, <b>Verified</b>)
    /// instead of <see cref="Stock"/>: true for a homeless NPC squad whose members wear backpacks, false for a building shop, a code mod's faction
    /// shop or a squad without worn backpacks.
    /// </summary>
    public bool UsesBags { get; init; }
    /// <summary>
    /// The <see cref="World.ClockTick"/> of the next restock. For daily restocks this projects the scheduled midnight.
    /// </summary>
    public long NextRestockTick { get; set; }
    /// <summary>
    /// The absolute game hour of the next daily restock, or null for a template timer.
    /// </summary>
    internal double? RestockMidnight { get; set; }

    /// <summary>
    /// Legacy mod API. The daily restock no longer waits for a trade.
    /// </summary>
    public bool RestockWaits { get; set; }
    /// <summary>
    /// How many times the stock was filled: the key of the next fill's rolls.
    /// </summary>
    public int Fills { get; set; }
    /// <summary>
    /// The stock containers of a building shop (fixture ids), in the building's order; empty for a squad shop.
    /// </summary>
    public IReadOnlyList<string> Containers { get; init; } = [];
    /// <summary>
    /// A building shop's trader window: its columns and the rows it starts with.
    /// </summary>
    public (int Columns, int Rows) ViewSize { get; init; } = (Width, Height);
    /// <summary>
    /// The trader window's state (<see cref="ShopView"/>).
    /// </summary>
    internal ShopView View { get; } = new();
    /// <summary>
    /// The game hour since which the shop has had no vendor on duty (the server's vendor respawn, <see cref="Population.ShopVendorRespawn"/>); NaN
    /// while it has one. Saved as <c>meitou vendor gone</c>.
    /// </summary>
    public double VendorGoneHours { get; set; } = double.NaN;
    /// <summary>
    /// The vendor that went (its lasting id; none when it was not found), retired when a new one comes. Saved as <c>meitou vendor</c>.
    /// </summary>
    public LastingId MissingVendor { get; set; }
    /// <summary>
    /// The CHARACTER record of the vendor that went, the new one's (null: the squad template's). Saved as <c>meitou vendor record</c>.
    /// </summary>
    public string? MissingVendorRecord { get; set; }

    /// <summary>
    /// Each player faction's share of the purse with the server's per-player vendor cats (<see cref="World.PerPlayerVendorCats"/>): what its trades
    /// put in (more than 0) or took out (less) since the last fill, by <see cref="Player.PlayerFaction.Index"/>, in key order (hash and save).
    /// Saved as <c>meitou player purses</c>.
    /// </summary>
    readonly SortedDictionary<int, long> _playerPurses = new();

    /// <summary>
    /// <see cref="_playerPurses"/>, for the save.
    /// </summary>
    internal IReadOnlyDictionary<int, long> PlayerPurses => _playerPurses;

    /// <summary>
    /// The cats the shop has for the trades of player faction <paramref name="faction"/>: the squad's purse <paramref name="shared"/> with its
    /// share, never below 0.
    /// </summary>
    internal long PurseFor(int faction, long shared) => Math.Max(0, shared + _playerPurses.GetValueOrDefault(faction));

    /// <summary>
    /// Adds <paramref name="amount"/> cats to the share of player faction <paramref name="faction"/> (negative: the shop paid it).
    /// </summary>
    internal void AddToPurse(int faction, long amount)
    {
        long share = _playerPurses.GetValueOrDefault(faction) + amount;
        if (share == 0) _playerPurses.Remove(faction);
        else _playerPurses[faction] = share;
    }

    /// <summary>
    /// Drops every player faction's share: a fill set the purse anew.
    /// </summary>
    internal void ClearPlayerPurses() => _playerPurses.Clear();

    /// <summary>
    /// Whether the shop is waiting for a new vendor (<see cref="VendorGoneHours"/> set).
    /// </summary>
    public bool VendorAway => !double.IsNaN(VendorGoneHours);

    /// <summary>
    /// Ends the wait for a new vendor: one is on duty again.
    /// </summary>
    public void ClearVendorWait()
    {
        VendorGoneHours = double.NaN;
        MissingVendor = LastingId.None;
        MissingVendorRecord = null;
    }

    /// <summary>
    /// A building shop of <paramref name="building"/> (the shop wrapper <c>FUN_140953850</c>, <b>Observed</b>): null when the building has no stock
    /// container. Its trader window is one grid as wide as the widest container (at least 18) and ceil(cells / width) high for the containers' cells
    /// together (18 x 18 without cells); <see cref="ShopView"/> fills it with copies of what they hold.
    /// </summary>
    public static Shop? ForBuilding(Meitou.Data.World.TownBuilding building, Trader terms)
    {
        var boxes = building.Fixtures.Where(f => f.HoldsShopStock).ToList();
        if (boxes.Count == 0) return null;

        int columns = Math.Max(Width, boxes.Max(f => f.StorageWidth));
        int cells = boxes.Sum(f => f.StorageWidth * f.StorageHeight);
        int rows = cells > 0 ? (cells + columns - 1) / columns : columns;

        return new Shop
        {
            Terms = terms,
            Building = building.Key,
            Containers = [.. boxes.Select(f => f.Id)],
            ViewSize = (columns, rows),
            Stock = new Inventory(columns, rows) { StackBonusMult = StockStackMult },
        };
    }

    /// <summary>
    /// Whether <paramref name="fixture"/> is one of this building shop's stock containers.
    /// </summary>
    public bool Holds(string fixture) => Containers.Contains(fixture);

    /// <summary>
    /// Adds the next restock tick, the fill count, a bag-backed mark or a virtual squad shop's stock, a midnight deadline, the player factions' purse
    /// shares and a vendor wait to the world hash (a building shop's goods are hashed with its containers and a bag-backed squad shop's with its
    /// members' inventories; the trader window is not state).
    /// </summary>
    internal void Hash(ref StateHasher h)
    {
        if (RestockMidnight is { } midnight) h.Add(midnight);
        else h.Add(NextRestockTick);

        h.Add(Fills);
        if (UsesBags) h.Add(true);
        if (Building is null && !UsesBags) Stock.Hash(ref h);

        foreach (var (faction, share) in _playerPurses)
        {
            h.Add(faction);
            h.Add(share);
        }

        if (!VendorAway) return;

        h.Add(VendorGoneHours);
        h.Add(MissingVendor.Value);
    }
}

/// <summary>
/// The units a fill made, its money stacks first, and the special items it adds (unique), with the purse a building shop's <c>vendor money</c>
/// gives (null: none set, the purse comes from the placed units' value).
/// </summary>
public sealed record ShopFill(List<ItemInstance> Units, List<ItemInstance> Specials, long? VendorPurse)
{
    /// <summary>
    /// The units a stock multiplier above 1 (<see cref="ServerScaling.VendorStockMult"/>) added to the normal fill, among <see cref="Units"/>;
    /// null: none.
    /// </summary>
    internal HashSet<ItemInstance>? Extra { get; init; }

    /// <summary>
    /// The units in the turns they are placed: the normal fill, then what a stock multiplier added, in the room that is left. A turn places its
    /// dearest first, so in one turn a multiplied stock's dear goods took the room of the cheap ones the shop normally shows (#4704).
    /// </summary>
    internal IEnumerable<IReadOnlyList<ItemInstance>> Turns()
    {
        if (Extra is not { Count: > 0 } extra) return [Units];

        return [Units.FindAll(u => !extra.Contains(u)), Units.FindAll(extra.Contains)];
    }
}

/// <summary>
/// Fills a shop as the squad filler <c>FUN_14095ab10</c> and the building filler <c>FUN_14095b210</c> do (docs/game/economy.md "Building shops" and
/// 9.2, <b>Verified</b>, decompile and disassembly where cited):
/// <list type="number">
/// <item>n = round(U(0.8, 1.2) x <c>vendors fill total amount</c> x wealth), half away from zero; wealth is 1 (the game's faction wealth function is
/// a stub returning 1); a building fill makes at least one.</item>
/// <item>Every list's money roll (<see cref="Money"/>) goes into one sum, made into money stacks (<see cref="ItemFactory.MoneyStacks"/>) at the
/// head of the units.</item>
/// <item>The vendor lists share n by their raw v0 (<see cref="Shares"/>), the last taking what the rounding left; each draws its share from its
/// table (<see cref="VendorTables"/>, <see cref="Draw"/>).</item>
/// <item>A squad shop (<see cref="StockSquad"/>) puts the units into its stock dearest first; a building shop's are spread over its containers
/// (<c>TradeSystem</c>). The purse is trunc(clamp(0.25 x the placed units' value, 3000, 25000) x wealth), a building shop's <c>vendor money</c>
/// +/- 0.4 x it when that is set (<see cref="Purse"/>); a fill that makes no unit leaves the purse as it was.</item>
/// </list>
/// </summary>
public static class ShopFiller
{
    /// <summary>
    /// The armour grade chances when a faction has none (the editor's defaults, economy.md 9.2).
    /// </summary>
    static readonly int[] DefaultGradeChances = [50, 100, 50, 2, 0, 0];

    /// <summary>
    /// The vendor lists a fill rolls from (<c>FUN_140958560</c>, <b>Verified</b>): the template's <c>vendors</c>; when it has none, for a building fill
    /// only (the squad filler passes no building; a squad shop always has <c>vendors</c>), by its building designation the owner FACTION's 2 BARRACKS
    /// / 5 ARMOURY <c>item spawns armoury</c>, 3 BAR <c>item spawns bar</c>, 6 TREASURE <c>item spawns treasure</c>, 8 HQ <c>item spawns HQ</c>, 9
    /// RESIDENTIAL <c>item spawns resident</c>, 11 RESIDENTIAL_SMALL <c>item spawns resident small</c>; other designations none.
    /// </summary>
    public static IReadOnlyList<RecordLink> VendorLinks(SquadTemplate template, GameRecord? faction)
    {
        if (template.Vendors.Count > 0 || faction is null) return template.Vendors;

        string? list = template.BuildingDesignation switch
        {
            2 or 5 => "item spawns armoury",
            3 => "item spawns bar",
            6 => "item spawns treasure",
            8 => "item spawns HQ",
            9 => "item spawns resident",
            11 => "item spawns resident small",
            _ => null,
        };
        return list is null
            ? [] : [.. faction.GetReferences(list).Select(r => new RecordLink(r.TargetStringId, r.Values.Value0, r.Values.Value1, r.Values.Value2))];
    }

    /// <summary>
    /// Rolls a fill: the units, the special items when <paramref name="specials"/> (the first fill), and a building shop's <c>vendor money</c>
    /// purse. Counts the fill (<see cref="Shop.Fills"/>, the key of its rolls).
    /// </summary>
    public static ShopFill Roll(Shop shop, SquadTemplate template, Market market, PopulationData data, VendorTables tables, ulong seed, ulong key,
        bool specials) =>
        Roll(shop, template, market, data, tables, seed, key, specials, 1);

    /// <summary>
    /// Rolls a fill with <paramref name="stockMult"/> scaling the rolled item count: the units (above 1: the normal fill's, and what the multiplier
    /// adds, <see cref="ShopFill.Extra"/>), the special items when <paramref name="specials"/> (the first fill), and a building shop's
    /// <c>vendor money</c> purse. Counts the fill (<see cref="Shop.Fills"/>, the key of its rolls).
    /// </summary>
    public static ShopFill Roll(Shop shop, SquadTemplate template, Market market, PopulationData data, VendorTables tables, ulong seed, ulong key,
        bool specials, float stockMult)
    {
        var rng = new RandomStream(seed, Rng.Mix(key ^ ((ulong)shop.Fills << 40)), RngPurpose.Trade);
        shop.Fills++;

        float mult = MathF.Max(stockMult, 0);
        float amount = (0.8f + 0.4f * rng.NextFloat()) * template.VendorsFillTotalAmount;
        int n = UnitCount(shop, amount * MathF.Min(mult, 1));
        int extra = mult > 1 ? UnitCount(shop, amount * mult) - n : 0;

        int factionIndex = shop.Terms.Faction;
        var faction = (uint)factionIndex < (uint)data.Factions.Count ? data.Db.Find(data.FactionRecord(factionIndex).Id) : null;
        var units = new List<ItemInstance>();
        var draw = new DrawContext(units, faction, factionIndex, template, market, data, tables);
        var added = DrawLists(draw, Lists(template, faction, data.Db), n, extra, mult, ref rng);

        var special = specials ? Specials(template.Id, data.Db, market) : [];
        return new ShopFill(units, special, shop.Building is null ? null : VendorPurse(template, ref rng)) { Extra = added };
    }

    /// <summary>
    /// The units an <paramref name="amount"/> asks for: rounded, at least one for a building shop (the building filler makes at least one).
    /// </summary>
    static int UnitCount(Shop shop, float amount)
    {
        int n = (int)MathF.Round(amount, MidpointRounding.AwayFromZero);
        return shop.Building is not null ? Math.Max(n, 1) : n;
    }

    /// <summary>
    /// Rolls every list's money into one sum made into money stacks at the head of the units (<c>FUN_140959800</c> rolls them before the first
    /// draw), then draws every list's share of <paramref name="n"/> from its table. With a <paramref name="stockMult"/> above 1 each list then draws
    /// its share of the <paramref name="extra"/> units from what the table has left, new units after the others; returns those (null: none).
    /// </summary>
    static HashSet<ItemInstance>? DrawLists(DrawContext draw, List<(VendorList List, float Weight)> lists, int n, int extra, float stockMult,
        ref RandomStream rng)
    {
        int cats = 0;
        foreach (var (list, _) in lists) cats += Money(list, ref rng);
        draw.Units.AddRange(draw.Market.Items.MoneyStacks(cats));

        var shares = Shares(lists, n);
        bool more = stockMult > 1;
        var extraShares = more ? Shares(lists, extra) : [];
        var added = draw with { Units = [] };

        for (int l = 0; l < lists.Count; l++)
        {
            var list = lists[l].List;
            var table = draw.Tables.Fetch(draw.Data, list, draw.FactionIndex);
            int own = ListCount(list, MathF.Min(stockMult, 1));
            Draw(draw, table, shares[l] < 0 ? own : shares[l], list, ref rng);
            if (more) Draw(added, table, extraShares[l] < 0 ? ListCount(list, stockMult) - own : extraShares[l], list, ref rng);
        }

        if (added.Units.Count == 0) return null;

        draw.Units.AddRange(added.Units);
        return [.. added.Units];
    }

    /// <summary>
    /// The units a list with a share below 0 draws: its <c>items count</c>, scaled by <paramref name="stockMult"/> (at least one of what it has).
    /// </summary>
    static int ListCount(VendorList list, float stockMult) => stockMult == 1 || list.ItemsCount <= 0
        ? list.ItemsCount
        : Math.Max(1, (int)MathF.Round(list.ItemsCount * stockMult, MidpointRounding.AwayFromZero));

    /// <summary>
    /// The template's vendor lists with their weights: each link's raw v0 (<c>FUN_140959800</c>, <b>Verified</b> by disassembly: it converts the
    /// int with no test, so a v0 of 0 weighs 0, unlike a list entry's).
    /// </summary>
    static List<(VendorList List, float Weight)> Lists(SquadTemplate template, GameRecord? faction, GameDatabase db)
    {
        var lists = new List<(VendorList List, float Weight)>();

        foreach (var link in VendorLinks(template, faction))
        {
            if (db.Find(link.Id) is { Type: FcsRecordType.VendorList } record)
                lists.Add((VendorList.From(db, record), link.V0));
        }

        return lists;
    }

    /// <summary>
    /// Each list's share of <paramref name="n"/> (<c>FUN_140959800</c>, <b>Verified</b> by disassembly): (w / sum) x n in floats, rounded by
    /// <see cref="RoundAway"/>, taken off what is left; the last list adds what is left when that is above 0, so the total can exceed n. A share below
    /// 0 (a negative weight, or 0 / 0 when every weight is 0) draws the list's own <c>items count</c> (<see cref="ListCount"/>).
    /// </summary>
    static int[] Shares(List<(VendorList List, float Weight)> lists, int n)
    {
        float total = 0;
        foreach (var (_, weight) in lists) total += weight;

        var shares = new int[lists.Count];
        int left = n;

        for (int l = 0; l < lists.Count; l++)
        {
            shares[l] = RoundAway(lists[l].Weight / total * n);
            left = unchecked(left - shares[l]);

            if (l == lists.Count - 1 && left > 0) shares[l] = unchecked(shares[l] + left);
        }

        return shares;
    }

    /// <summary>
    /// The exe's rounding (<c>FUN_1409b32b0</c>, <b>Verified</b> by disassembly): ceil(x - 0.5) below 0, else floor(x + 0.5), truncated by
    /// <c>cvttss2si</c>, which gives int.MinValue for NaN and anything out of the int range.
    /// </summary>
    static int RoundAway(float x)
    {
        float r = x < 0 ? MathF.Ceiling(x - 0.5f) : MathF.Floor(x + 0.5f);

        return float.IsNaN(r) || r >= 2147483648f || r < -2147483648f ? int.MinValue : (int)r;
    }

    /// <summary>
    /// One list's money roll (<c>FUN_140956060</c>, <b>Verified</b>: decompile): none when <c>money item prob</c> is below U(0, 1), so 1 or more
    /// always pays; else <c>money item min</c> + an int in [0, max - min] (<c>FUN_1409b3b40</c>, clamped to [min, max], so min when max is below it).
    /// </summary>
    static int Money(VendorList list, ref RandomStream rng)
    {
        if (list.MoneyItemProb < rng.NextFloat()) return 0;

        return list.MoneyItemMax < list.MoneyItemMin
            ? list.MoneyItemMin
            : list.MoneyItemMin + rng.NextInt(list.MoneyItemMax - list.MoneyItemMin + 1);
    }

    /// <summary>
    /// A building shop's purse from <c>vendor money</c> (<c>FUN_14095b210</c>, <b>Verified</b> by disassembly): it + an int in [-trunc(0.4 x it),
    /// +trunc(0.4 x it)]; null when it is below 1.
    /// </summary>
    static long? VendorPurse(SquadTemplate template, ref RandomStream rng)
    {
        int vm = template.VendorMoney;
        if (vm < 1) return null;

        int spread = (int)(vm * 0.4);
        return vm - spread + rng.NextInt(2 * spread + 1);
    }

    /// <summary>
    /// The purse after a fill whose placed units are worth <paramref name="placedValue"/>: a building shop's <c>vendor money</c> purse when set, else
    /// trunc(clamp(0.25 x the value, 3000, 25000)) (<c>FUN_14095ab10</c>, <c>FUN_14095b210</c>: the value of the units placed, money stacks
    /// included, not of the special items nor of what the stock kept).
    /// </summary>
    public static long Purse(ShopFill fill, long placedValue) => fill.VendorPurse ?? (long)Math.Clamp(0.25f * placedValue, 3000, 25000);

    /// <summary>
    /// A virtual squad shop's stock after a fill (<c>FUN_14095ab10</c>): cleared but its unique items, the special items, then the units dearest
    /// first by unit price (a sort over reversed bounds, <c>FUN_140969ff0</c>; ties by record id here, the original's by the items' addresses); what
    /// does not fit is destroyed. Returns the purse, or null when the fill made no unit (the purse stays).
    /// </summary>
    public static long? StockSquad(Shop shop, ShopFill fill, Market market)
    {
        shop.Stock.Items.RemoveAll(i => !i.Unique);
        return StockBoxes([new StockBox(shop.Stock)], shop, fill, market);
    }

    /// <summary>
    /// Places a squad shop fill's special items and units (<see cref="ShopFill.Turns"/>) into <paramref name="boxes"/> (already cleared of non-unique
    /// items), dearest first by unit price (<c>FUN_14095ab10</c>, <c>FUN_140969ff0</c>; ties by record id here, the original's by the items'
    /// addresses); what fits nowhere is destroyed. Returns the purse, or null when the fill made no unit (the purse stays).
    /// </summary>
    internal static long? StockBoxes(IReadOnlyList<StockBox> boxes, Shop shop, ShopFill fill, Market market)
    {
        foreach (var special in fill.Specials) PlaceIn(boxes, special);
        if (fill.Units.Count == 0) return null;

        long value = 0;
        foreach (var turn in fill.Turns())
        {
            var ordered = turn
                .OrderByDescending(u => market.UnitPrice(u, false, shop.Terms, shop.Terms.Faction))
                .ThenBy(u => u.Record, StringComparer.Ordinal);
            foreach (var item in ordered) value += StockIn(boxes, shop, item, market);
        }

        return Purse(fill, value);
    }

    /// <summary>
    /// Places <paramref name="item"/> into the first box of <paramref name="boxes"/> that takes it (splitting partial stacks across boxes); true
    /// when every unit fit.
    /// </summary>
    static bool PlaceIn(IReadOnlyList<StockBox> boxes, ItemInstance item)
    {
        foreach (var box in boxes)
            if (box.Take(item)) return true;

        return false;
    }

    /// <summary>
    /// Adds a fill's <paramref name="item"/> across <paramref name="boxes"/> and returns the value of the units they took (what fit nowhere is
    /// destroyed). Counted as placed, not from the boxes afterwards: units may top up a kept unique stack.
    /// </summary>
    static long StockIn(IReadOnlyList<StockBox> boxes, Shop shop, ItemInstance item, Market market)
    {
        var piece = item.WithQuantity(item.Quantity);
        int placed = PlaceIn(boxes, item) ? piece.Quantity : piece.Quantity - item.Quantity;
        return placed > 0 ? market.StackPrice(piece.WithQuantity(placed), false, shop.Terms, shop.Terms.Faction) : 0;
    }

    /// <summary>
    /// SQUAD_TEMPLATE <c>special items</c> (ITEM references), then <c>special map items</c> (MAP_ITEM references), on a fill with specials
    /// (<c>FUN_140958740</c> from the shop refresh <c>FUN_14095b210</c>, <b>Verified</b>): both lists are stocked when both exist (the original skips
    /// both only when both are empty). Each entry's v0 items in stacks of at most the record's raw <c>stackable</c> (at least 1: a 0 loops forever in
    /// the original), also for a map item whose stack limit elsewhere is 1, each flagged unique (<c>Item::isUnique</c>), so no fill clears them.
    /// </summary>
    internal static List<ItemInstance> Specials(string templateId, GameDatabase db, Market market)
    {
        var specials = new List<ItemInstance>();
        if (db.Find(templateId) is not { } template) return specials;

        AddSpecialList(specials, template.GetReferences("special items"), FcsRecordType.Item, db, market);
        AddSpecialList(specials, template.GetReferences("special map items"), FcsRecordType.MapItem, db, market);
        return specials;
    }

    /// <summary>
    /// Adds each <paramref name="type"/> record of <paramref name="list"/>, its v0 units in unique stacks of at most its <c>stackable</c> (at least
    /// 1).
    /// </summary>
    static void AddSpecialList(List<ItemInstance> specials, IReadOnlyList<GameReference> list, FcsRecordType type, GameDatabase db, Market market)
    {
        foreach (var r in list)
        {
            if (db.Find(r.TargetStringId) is not { } record || record.Type != type) continue;

            int perStack = Math.Max(record.GetInt("stackable"), 1);

            for (int left = r.Values.Value0; left > 0;)
            {
                int stack = Math.Min(left, perStack);
                if (market.Items.Create(r.TargetStringId, stack) is { } item)
                {
                    item.Unique = true;
                    specials.Add(item);
                }

                left -= stack;
            }
        }
    }

    /// <summary>
    /// A weighted pick of <paramref name="entries"/> by one float draw (entries of weight 0 or less never picked; the first when no weight is
    /// above 0); a single entry is taken with no draw (<c>FUN_1409555d0</c>, <b>Verified</b> by disassembly: a table of one is read without a roll).
    /// </summary>
    internal static VendorEntry Pick(IReadOnlyList<VendorEntry> entries, ref RandomStream rng)
    {
        if (entries.Count == 1) return entries[0];

        long total = entries.Sum(e => (long)Math.Max(e.Weight, 0));
        if (total <= 0) return entries[0];

        long roll = (long)(rng.NextFloat() * total);

        foreach (var e in entries)
        {
            if (roll < e.Weight) return e;

            roll -= Math.Max(e.Weight, 0);
        }

        return entries[^1];
    }

    /// <summary>
    /// What every list of one fill draws with: the fill's units (a unit tops up any list's stack), the trader's faction (record and index),
    /// template, the market, the data and the session's list tables.
    /// </summary>
    readonly record struct DrawContext(List<ItemInstance> Units, GameRecord? Faction, int FactionIndex, SquadTemplate Template, Market Market,
        PopulationData Data, VendorTables Tables);

    /// <summary>
    /// Draws <paramref name="count"/> units of one list from its <paramref name="table"/> into the fill's units (<c>FUN_1409555d0</c>,
    /// <b>Verified</b> by disassembly): one pick a unit, the draw ending when no entry is left or a unit cannot be made (<see cref="DrawOne"/>).
    /// </summary>
    static void Draw(DrawContext draw, VendorTable table, int count, VendorList list, ref RandomStream rng)
    {
        for (int k = 0; k < count && table.Entries.Count > 0; k++)
        {
            if (!DrawOne(draw, table, Pick(table.Entries, ref rng), list, ref rng)) return;
        }
    }

    /// <summary>
    /// One unit of <paramref name="entry"/>; false ends the list's draw. A weapon is always a new item and ends the draw when the list has no
    /// manufacturer or it cannot be made. Anything else first rolls its grade, then tops up the first unit of its record below the record's raw
    /// <c>stackable</c> (0 when missing, so gear, RESEARCH and records without it never stack here); else it is made anew, and a blueprint or map made
    /// anew leaves the table (<see cref="VendorTable.Take"/>), so a fill stocks each at most once per list. The original reads such an item it failed
    /// to make without a test (it would fault there); <b>engine choice</b>: the draw ends, as for a weapon.
    /// </summary>
    static bool DrawOne(DrawContext draw, VendorTable table, VendorEntry entry, VendorList list, ref RandomStream rng)
    {
        if (entry.Type == FcsRecordType.Weapon)
        {
            if (Weapon(draw, entry, list, ref rng) is not { } weapon) return false;

            draw.Units.Add(weapon);
            return true;
        }

        int grade = CharacterGenerator.QualityOfGrade(GradeOf(draw, entry, ref rng));
        if (TopUp(draw, entry)) return true;
        if (Make(draw, entry, grade) is not { } item) return false;

        draw.Units.Add(item);
        if (item.Type is FcsRecordType.Blueprint or FcsRecordType.MapItem) table.Take(entry);

        return true;
    }

    /// <summary>
    /// The grade a unit other than a weapon rolls before the top-up: a crossbow's from <see cref="CrossbowGrade"/>, a limb's from
    /// <see cref="LimbGrade"/>, anything else the faction's armour grade (<see cref="Grade"/>).
    /// </summary>
    static int GradeOf(DrawContext draw, VendorEntry entry, ref RandomStream rng) => entry.Type switch
    {
        FcsRecordType.Crossbow => CrossbowGrade(draw.Template.CrossbowLevels, ref rng),
        FcsRecordType.LimbReplacement => LimbGrade(draw.Template.RoboticsLevels, ref rng),
        _ => Grade(draw.Faction, ref rng),
    };

    /// <summary>
    /// Adds one to the first unit of <paramref name="entry"/>'s record whose quantity is below the record's raw <c>stackable</c>; false when none.
    /// </summary>
    static bool TopUp(DrawContext draw, VendorEntry entry)
    {
        int stackable = draw.Data.Db.Find(entry.Id)?.GetInt("stackable") ?? 0;

        foreach (var u in draw.Units)
        {
            if (u.Record != entry.Id || u.Quantity >= stackable) continue;

            u.Quantity++;
            return true;
        }

        return false;
    }

    /// <summary>
    /// A new unit of <paramref name="entry"/> with its rolled grade (5 / 20 / 40 / 60 / 80 / 95): armour's quality, a limb's or crossbow's level;
    /// null when the record makes none.
    /// </summary>
    static ItemInstance? Make(DrawContext draw, VendorEntry entry, int grade)
    {
        float quality = entry.Type == FcsRecordType.Armour ? grade : 0;
        if (draw.Market.Items.Create(entry.Id, 1, quality) is not { } item) return null;
        if (entry.Type is FcsRecordType.LimbReplacement or FcsRecordType.Crossbow) item.Level = grade;

        return item;
    }

    /// <summary>
    /// A new weapon of <paramref name="entry"/> with a manufacturer from the list and its model (<see cref="Maker"/>); null when the list has no
    /// manufacturer or the weapon cannot be made. Its level is the model's, nothing else (<b>Verified</b>, decompile: the draw hands the weapon
    /// factory <c>FUN_140580750</c> the manufacturer and a quality of 0, and the factory sets the level from the model it picks).
    /// </summary>
    static ItemInstance? Weapon(DrawContext draw, VendorEntry entry, VendorList list, ref RandomStream rng)
    {
        if (Maker(list, draw.Data.Db, ref rng) is not { } made) return null;
        if (draw.Market.Items.Create(entry.Id) is not { } item) return null;

        item.CompanyId = made.Maker.StringId;
        item.MaterialId = made.Model ?? "";
        item.Level = made.Level;
        return item;
    }

    /// <summary>
    /// A shop limb's grade around the template's <c>robotics levels</c> g (<c>FUN_140955370</c>, <b>Verified</b>): g weighs 100, g - 2 22 when g > 1,
    /// g - 1 44 when g > 0, g + 1 44 when g &lt; 5, g + 2 22 when g &lt; 4; the roll is an int in [0, total) against the running sums in that order
    /// (engine reading of the roll's range).
    /// </summary>
    public static int LimbGrade(int g, ref RandomStream rng) =>
        Spread([(g, 100), (g - 2, g > 1 ? 22 : 0), (g - 1, g > 0 ? 44 : 0), (g + 1, g < 5 ? 44 : 0), (g + 2, g < 4 ? 22 : 0)], g, ref rng);

    /// <summary>
    /// A shop crossbow's grade around the template's <c>crossbow levels</c> g (<see cref="SquadTemplate.CrossbowGradeWeights"/>); a single grade
    /// (g 5) is taken with no draw, else rolled as <see cref="LimbGrade"/>.
    /// </summary>
    public static int CrossbowGrade(int g, ref RandomStream rng)
    {
        Span<(int Grade, int Weight)> w = stackalloc (int, int)[5];
        int n = SquadTemplate.CrossbowGradeWeights(g, w);
        return n == 1 ? g : Spread(w[..n], g, ref rng);
    }

    /// <summary>
    /// The grade of <paramref name="w"/> an int draw in [0, total) falls on against the running sums; <paramref name="g"/> when none.
    /// </summary>
    static int Spread(ReadOnlySpan<(int Grade, int Weight)> w, int g, ref RandomStream rng)
    {
        int total = 0;
        foreach (var (_, weight) in w) total += weight;

        int roll = rng.NextInt(total);

        foreach (var (grade, weight) in w)
        {
            if (roll < weight) return grade;

            roll -= weight;
        }

        return g;
    }

    /// <summary>
    /// A grade 0..5 by the faction's <c>armors 0</c> .. <c>armors 5</c> chances (<c>FUN_140954c80</c> builds the table, <c>FUN_14063cea0</c> draws,
    /// <b>Verified</b>): only chances above 0 count (a faction with none: grade 0), no faction gives 50 / 80 / 25 / 5 for grades 0..3; a single grade
    /// is taken with no draw, else one float(0, total) draw against the running sums.
    /// </summary>
    internal static int Grade(GameRecord? faction, ref RandomStream rng)
    {
        Span<int> w = stackalloc int[6];
        int total = 0, kinds = 0, only = 0;

        for (int g = 0; g < 6; g++)
        {
            w[g] = Math.Max(faction is null ? NoFactionGradeChances[g] : faction.GetInt($"armors {g}", DefaultGradeChances[g]), 0);
            total += w[g];

            if (w[g] > 0)
            {
                kinds++;
                only = g;
            }
        }

        if (kinds <= 1) return only;

        float roll = rng.NextFloat() * total;

        for (int g = 0; g < 6; g++)
        {
            if (w[g] > 0 && roll < w[g]) return g;

            roll -= w[g];
        }

        return only;
    }

    /// <summary>
    /// The grade chances of an item list made with no faction (<c>FUN_140954c80</c>, constants read from the exe).
    /// </summary>
    static readonly int[] NoFactionGradeChances = [50, 80, 25, 5, 0, 0];

    /// <summary>
    /// A manufacturer from the list (v0, 0 counting as 100), then a model from its <c>weapon models</c> (v1, 0 counting as 100) whose v0 is the
    /// level; none or level 0: the fixed fallback model.
    /// </summary>
    internal static (GameRecord Maker, string? Model, int Level)? Maker(VendorList list, GameDatabase db, ref RandomStream rng)
    {
        var makers = list.Manufacturers
            .Select(m => (Record: db.Find(m.Id), Weight: m.V0 == 0 ? 100 : m.V0))
            .Where(m => m.Record is not null && m.Weight > 0)
            .ToList();
        if (makers.Count == 0) return null;

        var maker = PickWeighted(makers, m => m.Weight, ref rng).Record!;   // the list is not empty and every weight is above 0
        return MakerModel(maker, db, ref rng);
    }

    /// <summary>
    /// The model a weapon of <paramref name="maker"/> is made of: one from its <c>weapon models</c> (v1, 0 counting as 100) whose v0 is the level;
    /// none or level 0: the fixed fallback manufacturer and model (<c>FUN_140580750</c>, <b>Verified</b>).
    /// </summary>
    internal static (GameRecord Maker, string? Model, int Level) MakerModel(GameRecord maker, GameDatabase db, ref RandomStream rng)
    {
        var models = maker.GetReferences("weapon models").Where(r => db.Find(r.TargetStringId) is not null).ToList();

        // No model or a model of level 0: the factory substitutes manufacturer 1057 and model 1058 (FUN_140580750, Verified).
        if (models.Count == 0 || Model(models, ref rng) is not { Values.Value0: not 0 } picked)
        {
            var (fallback, model, level) = CharacterGenerator.FallbackWeaponMaker(db, maker);
            return (fallback, model?.StringId, level);
        }

        return (maker, picked.TargetStringId, picked.Values.Value0);
    }

    /// <summary>
    /// The weighted pick of a weapon model (v1 the weight, 0 counting 100; negative ones left out).
    /// </summary>
    static GameReference? Model(List<GameReference> models, ref RandomStream rng) =>
        PickWeighted(models.Where(r => r.Values.Value1 >= 0).ToList(), r => r.Values.Value1 == 0 ? 100 : r.Values.Value1, ref rng);

    /// <summary>
    /// The factory's weighted choice (<c>FUN_14057fd40</c>, <b>Verified</b>): candidates of weight above 0 (a weight of 0 counts 100); none gives
    /// none, one is taken with no draw, else one float(0, total) draw against the running sums. Used for the manufacturer (v0), the model (v1) and an animal's weapon type (v0).
    /// </summary>
    internal static T? PickWeighted<T>(List<T> candidates, Func<T, int> weight, ref RandomStream rng)
    {
        var live = candidates.Where(c => weight(c) > 0).ToList();
        if (live.Count == 0) return default;
        if (live.Count == 1) return live[0];

        int roll = rng.NextInt(live.Sum(weight));

        foreach (var c in live)
        {
            if (roll < weight(c)) return c;

            roll -= weight(c);
        }

        return live[^1];
    }
}