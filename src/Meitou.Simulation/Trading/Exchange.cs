using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.Gameplay.Economy;
using Meitou.Data.Save;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Trading;

/// <summary>
/// Opens a negotiation or counter, or activates a row of a private panel.
/// </summary>
public sealed record ExchangeCommand(int Other, string Site, int Revision, int Row, int Price, int Count) : SimCommand
{
    /// <summary>
    /// Item quality grade for shop sale prices and buy orders (<see cref="ShopQuality.Any"/> for any quality, or <c>0..5</c>).
    /// </summary>
    public sbyte QualityGrade { get; init; } = ShopQuality.Any;

    /// <summary>
    /// When true and <see cref="QualityGrade"/> is <c>0..4</c>, only items of that exact grade match; otherwise that grade or higher matches.
    /// </summary>
    public bool ExactQuality { get; init; }

    /// <summary>
    /// When true on an active barter deal, returns the seat's currently held inventory item to its slot and adds it to the player's offer.
    /// </summary>
    public bool OfferHeld { get; init; }

    /// <summary>
    /// When true on a shop buy order, keeps the order open continuously without decrementing its count until storage is full or funds run out.
    /// </summary>
    public bool Permanent { get; init; }
}

/// <summary>
/// Sets a sale price or buy order on a player shop counter for any valid item record in the game catalog.
/// </summary>
public sealed record ShopOrderCommand(string Site, string ItemRecord, int Price, int Count, bool BuyOrder) : SimCommand
{
    /// <summary>
    /// Item quality grade for sale prices and buy orders (<see cref="ShopQuality.Any"/> for any quality, or <c>0..5</c>).
    /// </summary>
    public sbyte QualityGrade { get; init; } = ShopQuality.Any;

    /// <summary>
    /// When true and <see cref="QualityGrade"/> is <c>0..4</c>, only items of that exact grade match; otherwise that grade or higher matches.
    /// </summary>
    public bool ExactQuality { get; init; }

    /// <summary>
    /// When true on an active barter deal, returns the seat's currently held inventory item to its slot and adds it to the player's offer.
    /// </summary>
    public bool OfferHeld { get; init; }

    /// <summary>
    /// When true on a buy order, keeps the order open continuously without decrementing its count until storage is full or funds run out.
    /// </summary>
    public bool Permanent { get; init; }
}

/// <summary>
/// What a row or term in <see cref="ExchangeView"/> represents so the UI can group and lay out controls cleanly.
/// </summary>
public enum ExchangeRowKind : byte
{
    /// <summary>
    /// Cancel or decline a player-to-player trade.
    /// </summary>
    Decline,

    /// <summary>
    /// Set the cats offered in a player-to-player trade.
    /// </summary>
    SetMoney,

    /// <summary>
    /// Toggle acceptance of the current player-to-player trade terms.
    /// </summary>
    Accept,

    /// <summary>
    /// Remove an offered character from the player's side of the trade.
    /// </summary>
    RemoveMember,

    /// <summary>
    /// Remove an offered item from the player's side of the trade.
    /// </summary>
    RemoveItem,

    /// <summary>
    /// Remove an offered property from the player's side of the trade.
    /// </summary>
    RemoveProperty,

    /// <summary>
    /// Add a selected character to the player's offer.
    /// </summary>
    OfferMember,

    /// <summary>
    /// Add an item from a selected character's inventory to the player's offer.
    /// </summary>
    OfferItem,

    /// <summary>
    /// Add an owned house or outpost to the player's offer.
    /// </summary>
    OfferProperty,

    /// <summary>
    /// Refresh a shop counter's stock and orders.
    /// </summary>
    Refresh,

    /// <summary>
    /// Toggle a shop counter open or closed.
    /// </summary>
    ShopToggle,

    /// <summary>
    /// Set the unit sale price of an item on a shop counter.
    /// </summary>
    ShopSellPrice,

    /// <summary>
    /// Set a buy order (price and quantity) for an item on a shop counter.
    /// </summary>
    ShopBuyOrder,

    /// <summary>
    /// Remove an active buy order from a shop counter.
    /// </summary>
    ShopRemoveOrder,

    /// <summary>
    /// Buy one unit of an item from a shop counter.
    /// </summary>
    ShopBuy,

    /// <summary>
    /// Sell one unit of an item to a shop counter's buy order.
    /// </summary>
    ShopSell,

    /// <summary>
    /// Toggle whether NPC townsfolk shoppers may buy from a shop counter.
    /// </summary>
    ShopTownsfolkToggle,

    /// <summary>
    /// Remove a specific sale price entry (item record and quality rule) from a shop counter.
    /// </summary>
    ShopRemovePrice,

    /// <summary>
    /// Add a completed technology (or all completed technologies) to the player's barter offer.
    /// </summary>
    OfferTech,

    /// <summary>
    /// Remove an offered technology (or all technologies) from the player's side of the barter trade.
    /// </summary>
    RemoveTech,
}

/// <summary>
/// A choice issued by the server.
/// </summary>
public sealed record ExchangeRow(ExchangeRowKind Kind, string Label, string Button, string Detail = "")
{
    /// <summary>
    /// Item record id for item rows so the UI can draw its icon; empty for non-item rows.
    /// </summary>
    public string Record { get; init; } = "";

    /// <summary>
    /// Stocked unit count in the shop counter for this item (0 when none in counter or not applicable).
    /// </summary>
    public int Stock { get; init; }

    /// <summary>
    /// Item or buy-order quality tier (<c>0..5</c>), or <see cref="ShopQuality.Any"/> when not applicable.
    /// </summary>
    public sbyte QualityGrade { get; init; } = ShopQuality.Any;

    /// <summary>
    /// Multi-line inspection summary (character stats or building type and location) shown on hover or click; empty when none.
    /// </summary>
    public string Info { get; init; } = "";

    /// <summary>
    /// The item an item row names, for its tooltip (grade, maker, stats); null for other rows and for buy orders, which name a record only.
    /// </summary>
    public InventoryItemView? Item { get; init; }

    /// <summary>
    /// Default game value in cats for this item row (0 when not applicable).
    /// </summary>
    public int DefaultPrice { get; init; }
}

/// <summary>
/// A read-only incoming offer entry or active shop buy order shown in <see cref="ExchangeView"/>.
/// </summary>
public sealed record ExchangeTerm(ExchangeRowKind Kind, string Label, string Detail = "")
{
    /// <summary>
    /// Item record id for item terms so the UI can draw its icon; empty for non-item terms.
    /// </summary>
    public string Record { get; init; } = "";

    /// <summary>
    /// Required quality tier (<c>0..5</c>) for shop buy orders, or <see cref="ShopQuality.Any"/> when any quality is accepted.
    /// </summary>
    public sbyte QualityGrade { get; init; } = ShopQuality.Any;

    /// <summary>
    /// Multi-line inspection summary (character stats or building type and location) shown on hover or click; empty when none.
    /// </summary>
    public string Info { get; init; } = "";

    /// <summary>
    /// The item an item row names, for its tooltip (grade, maker, stats); null for other rows and for buy orders, which name a record only.
    /// </summary>
    public InventoryItemView? Item { get; init; }

    /// <summary>
    /// Default game value in cats for this item row (0 when not applicable).
    /// </summary>
    public int DefaultPrice { get; init; }
}

/// <summary>
/// Immutable choices and current terms.
/// </summary>
public sealed record ExchangeView(int Revision, string Title, IReadOnlyList<ExchangeRow> Rows, IReadOnlyList<ExchangeTerm> Terms, bool Shop,
    bool Manager, bool Ready, bool OtherReady, int MyMoney, int OtherMoney)
{
    /// <summary>
    /// Shop counter building site id when <see cref="Shop"/> is true; empty for barter.
    /// </summary>
    public string Site { get; init; } = "";

    /// <summary>
    /// Whether NPC townsfolk shoppers may buy from this shop counter when <see cref="Shop"/> is true.
    /// </summary>
    public bool SellToTownsfolk { get; init; }
}

/// <summary>
/// Private menus. Each click consumes its revision and checks authority again; one from a counter's menu just replaced finds its offer in the new
/// menu (<see cref="Panel.Finds"/>).
/// </summary>
internal sealed class Exchange
{
    /// <summary>
    /// Server policy.
    /// </summary>
    internal bool Disabled { get; set; }

    /// <summary>
    /// Current menu per seat.
    /// </summary>
    readonly Dictionary<PlayerSeat, Panel> _open = [];

    /// <summary>
    /// One negotiation per faction.
    /// </summary>
    readonly Dictionary<PlayerFaction, Deal> _deals = [];

    /// <summary>
    /// Orders tied to the actual counter.
    /// </summary>
    readonly Dictionary<BuildSite, Counter> _shops = [];

    /// <summary>
    /// Live counters registered with the exchange, for market summaries and proximity notices.
    /// </summary>
    internal IReadOnlyDictionary<BuildSite, Counter> Shops => _shops;

    /// <summary>
    /// Monotonic counter bumped whenever any shop counter's open state, prices, or buy orders change.
    /// </summary>
    internal int ShopVersion { get; private set; }

    /// <summary>
    /// Single-use menu serial.
    /// </summary>
    int _revision;

    /// <summary>
    /// Removes any registered shop counter state for <paramref name="site"/> when it is dismantled, ruined or transferred.
    /// </summary>
    internal void ForgetSite(BuildSite site)
    {
        site.ShopOrderTimes = null;
        if (!_shops.Remove(site)) return;

        ClosePanels(site);
        ShopVersion++;
    }

    /// <summary>
    /// Whether <paramref name="owner"/>'s shops are suspended by server inactivity rules (or the faction is dissolved or missing).
    /// </summary>
    internal static bool IsAbandoned(World world, PlayerFaction owner, long now)
    {
        if (world.Settings.Server is not { SuspendAbandonedShops: true } rules) return false;
        if (!owner.Exists || owner.Dissolved) return true;

        float days = rules.AbandonedHouseReclaimFor(world.Players.Mode);
        return days > 0 && world.Players.IsInactive(owner, now, days);
    }

    /// <summary>
    /// Once per real second on a server: removes invalid counters, updates abandoned-shop suspension, and stamps legacy or expires inactive buy
    /// orders. Physical goods, sale prices and faction funds are never modified.
    /// </summary>
    internal void Maintain(World world, long now)
    {
        if (world.Settings.Server is not { } rules) return;
        if (!rules.SuspendAbandonedShops && rules.MarketOrderExpiryDays <= 0) return;

        bool changed = false;
        List<BuildSite>? invalid = null;

        foreach (var (site, counter) in _shops)
        {
            if (rules.SuspendAbandonedShops && IsInvalidSite(world, site, counter))
            {
                (invalid ??= []).Add(site);
                continue;
            }

            if (rules.SuspendAbandonedShops)
            {
                bool suspended = IsAbandoned(world, counter.Owner, now);
                if (counter.Suspended != suspended)
                {
                    counter.Suspended = suspended;
                    changed = true;
                    if (suspended) CloseCustomerPanels(site);
                }
            }
            else if (counter.Suspended)
            {
                counter.Suspended = false;
                changed = true;
            }

            if (rules.MarketOrderExpiryDays > 0 && counter.MaintainOrders(site, now, rules.MarketOrderExpiryDays))
                changed = true;
        }

        if (invalid is not null)
        {
            foreach (var site in invalid)
            {
                site.ShopOrderTimes = null;
                _shops.Remove(site);
                ClosePanels(site);
                changed = true;
            }
        }

        if (changed) ShopVersion++;
    }

    /// <summary>
    /// Whether <paramref name="site"/> is no longer a valid counter for <paramref name="counter"/> (destroyed, removed or changed owner).
    /// Hibernated counters are preserved.
    /// </summary>
    static bool IsInvalidSite(World world, BuildSite site, Counter counter) =>
        site.Destroyed || !counter.Owner.Exists || site.Owner != counter.Owner.Index || world.Buildings.Find(site.Id) != site;

    /// <summary>
    /// Closes open customer panels pointing at <paramref name="site"/> (leaving the owner's panel intact).
    /// </summary>
    void CloseCustomerPanels(BuildSite site)
    {
        foreach (var entry in _open.Where(p => p.Value.View.Shop && p.Value.View.Site == site.Id && !p.Value.View.Manager).ToArray())
            _open.Remove(entry.Key);
    }

    /// <summary>
    /// Closes all open panels pointing at <paramref name="site"/>.
    /// </summary>
    void ClosePanels(BuildSite site)
    {
        foreach (var entry in _open.Where(p => p.Value.View.Shop && p.Value.View.Site == site.Id).ToArray())
            _open.Remove(entry.Key);
    }

    /// <summary>
    /// Returns the live counter state for <paramref name="site"/> when still owned by that counter's faction, or null.
    /// </summary>
    internal Counter? CounterOf(BuildSite site) =>
        _shops.TryGetValue(site, out var counter) && counter.Owner.Index == site.Owner ? counter : null;

    /// <summary>
    /// Returns the live counter state for <paramref name="site"/> when townsfolk sales are enabled and it is not suspended, or null.
    /// </summary>
    internal Counter? TownsfolkCounterOf(BuildSite site) =>
        CounterOf(site) is { SellToTownsfolk: true, Suspended: false } counter ? counter : null;

    /// <summary>
    /// Returns the live counter state for <paramref name="site"/> when townsfolk sales are enabled and its owner is not suspended, or null.
    /// </summary>
    internal Counter? TownsfolkCounterOf(World world, BuildSite site) =>
        TownsfolkCounterOf(site) is { } counter
        && (world.Settings.Server is not { SuspendAbandonedShops: true }
            || !IsAbandoned(world, counter.Owner, DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
            ? counter
            : null;

    /// <summary>
    /// Whether <paramref name="site"/> is a player shop counter configured to sell to NPC townsfolk.
    /// </summary>
    internal bool SellsToTownsfolk(BuildSite site) => TownsfolkCounterOf(site) is not null;

    /// <summary>
    /// Whether <paramref name="site"/> is a player shop counter configured to sell to NPC townsfolk and not suspended.
    /// </summary>
    internal bool SellsToTownsfolk(World world, BuildSite site) => TownsfolkCounterOf(world, site) is not null;

    /// <summary>
    /// Applies a direct catalog <see cref="ShopOrderCommand"/> (buy order or sale price for any valid item record) from the counter's owner.
    /// </summary>
    internal void ApplyOrder(World world, PopulationData data, ShopOrderCommand command)
    {
        if (Disabled || world.Players.SeatOf(command) is not { Faction.Exists: true } seat) return;
        if (command.Price < 0 || command.Count < 0 || string.IsNullOrEmpty(command.Site) || string.IsNullOrEmpty(command.ItemRecord)) return;
        if (world.Buildings.Find(command.Site) is not { } site || PlayerShops.CounterOf(world, site, site.Owner) is null) return;
        if (world.Players.Factions.FirstOrDefault(f => f.Index == site.Owner && f.Exists) is not { } owner || seat.Faction != owner) return;
        if (!Leadership.Leads(seat)) return;
        if (data.Db.Find(command.ItemRecord) is not { } record || !VendorList.IsItemType(record.Type)) return;

        if (!_shops.TryGetValue(site, out var counter) || counter.Owner != owner) _shops[site] = counter = new(owner);

        if (command.BuyOrder)
        {
            long now = world.Settings.Server is not null ? DateTimeOffset.UtcNow.ToUnixTimeSeconds() : 0;
            counter.SetOrder(record, command.Price, command.Count, command.QualityGrade, command.ExactQuality, now, command.Permanent);
            counter.SaveOrderTimes(site);
        }
        else
        {
            counter.SetPrice(record, command.Price, command.QualityGrade, command.ExactQuality);
        }

        ShopVersion++;
        if (_open.TryGetValue(seat, out var panel) && panel.View.Shop && panel.View.Site == command.Site) Shop(world, seat, command.Site);
        RefreshLeaders(world, seat, command.Site);
    }

    /// <summary>
    /// The counters that are open or have a price or a buy order, for the save, in ordinal site order. One that is gone, or whose building changed
    /// hands since, is left out: its terms no longer apply.
    /// </summary>
    internal IEnumerable<SavedShopCounter> Snapshot(World world, PopulationData data) => _shops
        .Where(s => !s.Value.IsBlank && s.Key.Owner == s.Value.Owner.Index && world.Buildings.Find(s.Key.Id) == s.Key)
        .OrderBy(static s => s.Key.Id, StringComparer.Ordinal)
        .Select(s => s.Value.Save(s.Key.Id, data.FactionRecord(s.Value.Owner.Index).Id));

    /// <summary>
    /// Restores the saved counters, once the factions and buildings are loaded. A counter whose site the world lacks or another faction owns is
    /// dropped, and so are the terms of an item the game's data lacks.
    /// </summary>
    internal void Restore(World world, PopulationData data, IEnumerable<SavedShopCounter> counters)
    {
        _shops.Clear();
        foreach (var saved in counters)
        {
            int index = data.FactionIndex(saved.OwnerId);
            if (index < 0 || world.Buildings.Find(saved.Site) is not { } site || site.Owner != index) continue;
            if (world.Players.Factions.FirstOrDefault(f => f.Index == index) is not { } owner) continue;

            var counter = Counter.Load(owner, data, saved, site.ShopOrderTimes);
            counter.SaveOrderTimes(site);
            _shops[site] = counter;
        }

        ShopVersion++;
    }

    /// <summary>
    /// A seat's last published choices.
    /// </summary>
    internal ExchangeView? View(PlayerSeat seat) => _open.TryGetValue(seat, out var panel) && panel.Valid(seat) ? panel.View : null;

    /// <summary>
    /// Opens or acts on a menu.
    /// </summary>
    internal void Apply(World world, PopulationData data, ExchangeCommand command)
    {
        if (world.Players.SeatOf(command) is not { Faction.Exists: true } seat) return;
        if (command.Price < 0 || command.Count < 0 || command.Site is null) return;

        if (command.Revision == 0)
        {
            if (command.Site.Length > 0) Shop(world, seat, command.Site);
            else if (world.Players.Factions.Count >= 2) Start(world, data, seat, command.Other);
            return;
        }

        if (!_open.TryGetValue(seat, out var panel)) return;
        if (!panel.View.Shop && world.Players.Factions.Count < 2) return;
        if (!panel.Finds(command, out int row) || !panel.Valid(seat))
        {
            // A counter's button whose offer changed or closed since (a new price, the last unit gone, the shop gone): nothing trades.
            if (panel.View.Shop && !command.OfferHeld) world.Post(seat.Faction, Loc.Tr("The offer is no longer open."));
            return;
        }

        if (command.OfferHeld)
        {
            if (panel.Deal is { } deal) OfferHeldItem(world, data, seat, deal);
            return;
        }

        _open.Remove(seat);
        if (row < 0 || row >= panel.Actions.Count) return;

        if (panel.Deal is { } barter) Respond(world, data, seat, barter, panel, command);
        else panel.Actions[row](command);
    }

    /// <summary>
    /// Returns <paramref name="seat"/>'s currently held item to its inventory slot and adds it to the active barter deal when eligible.
    /// </summary>
    void OfferHeldItem(World world, PopulationData data, PlayerSeat seat, Deal deal)
    {
        if (!ReferenceEquals(_deals.GetValueOrDefault(deal.A), deal)) return;
        if (seat.Held is not { } held) return;

        var item = held.Item;
        var ownerId = held.From.Holder == ItemHolder.Character ? held.From.Character : CharacterId.None;
        bool eligible = held.From.Holder == ItemHolder.Character
            && Offer.CanTradeFrom(world, seat, ownerId)
            && !item.LockedOn
            && !item.Death
            && !InventoryCommands.IsLimbSection(held.Section)
            && InventoryCommands.FitsInBag(item);

        world.SystemOf<PlayerSystem>()?.ReturnHeldItem(world, seat);
        if (!eligible) return;

        var cold = world.Characters.Cold(ownerId.Slot);
        if (cold?.Inventory is not { } bag) return;

        var offered = Offer.FindMatchingItem(bag, item);
        if (offered is null) return;

        var faction = seat.Faction;
        _deals[faction] = deal;
        var mine = deal.Side(faction);
        if (mine.HasMember(ownerId)) return;

        var other = deal.Other(mine);
        if (!Offer.InTradeRange(world, ownerId, other.Owner))
        {
            world.Post(faction, "Out of trading range.");
            return;
        }

        mine.Ready = other.Ready = false;
        mine.AddItem(offered, ownerId);
        Show(world, data, deal);
    }

    /// <summary>
    /// Server-only actions corresponding to the published buttons.
    /// </summary>
    sealed record Panel(Deal? Deal, ExchangeView View, Func<PlayerSeat, bool> Valid, List<Action<ExchangeCommand>> Actions)
    {
        /// <summary>
        /// How many replaced menus are kept: as many quick clicks can be under way before the first one's answer is seen.
        /// </summary>
        const int EarlierKept = 8;

        /// <summary>
        /// The counter's menus this one replaced, oldest first; none for barter, whose terms each click changes.
        /// </summary>
        IReadOnlyList<ExchangeView> Earlier { get; init; } = [];

        /// <summary>
        /// This menu as the one that replaces <paramref name="before"/>, the seat's menu of the same counter until now (null: just opened).
        /// </summary>
        internal Panel After(Panel? before) =>
            before is null ? this : this with { Earlier = [.. before.Earlier.TakeLast(EarlierKept - 1), before.View] };

        /// <summary>
        /// The row <paramref name="command"/> means in this menu. A second click on a counter made before the new menu arrived names an earlier
        /// one (#3660): its row is looked up there, and the first row here that offers the same at the same terms stands for it. False when
        /// nothing does.
        /// </summary>
        internal bool Finds(ExchangeCommand command, out int row)
        {
            row = command.Row;
            if (View.Revision == command.Revision) return true;
            if (Earlier.FirstOrDefault(v => v.Revision == command.Revision) is not { } shown || row >= shown.Rows.Count) return false;
            if (row < 0) return true;

            var offer = shown.Rows[row];
            for (int i = 0; i < View.Rows.Count; i++)
            {
                if (!SameOffer(offer, View.Rows[i])) continue;

                row = i;
                return true;
            }

            return false;
        }

        /// <summary>
        /// Whether two rows offer the same thing at the same terms; the units left may differ.
        /// </summary>
        static bool SameOffer(ExchangeRow a, ExchangeRow b) => a.Kind == b.Kind && a.Record == b.Record && a.Label == b.Label
            && a.Button == b.Button && a.QualityGrade == b.QualityGrade && Terms(a) == Terms(b);

        /// <summary>
        /// A row's terms without the units left: a sale to a buy order names them (<see cref="ExchangeRow.Stock"/>) in its detail.
        /// </summary>
        static string Terms(ExchangeRow row) => row.Kind == ExchangeRowKind.ShopSell
            ? row.Detail.Replace(" x " + row.Stock, "", StringComparison.Ordinal)
            : row.Detail;
    }

    /// <summary>
    /// Opens the same negotiation from either side. An invitation alone cannot reserve the target faction.
    /// </summary>
    void Start(World world, PopulationData data, PlayerSeat seat, int other)
    {
        if (world.Players.Mode != PlayerMode.FreeClans) return;

        var own = seat.Faction;
        var target = world.Players.Factions.FirstOrDefault(f => f.Index == other && f.Exists);
        if (target is null || target == own) return;
        if (_open.TryGetValue(seat, out var panel) && panel.Deal is null) _open.Remove(seat);

        if (!_deals.TryGetValue(own, out var deal))
        {
            if (_deals.TryGetValue(target, out var pending) && pending.B == own) deal = pending;
            else
            {
                if (_deals.ContainsKey(target)) return;

                deal = new Deal(own, target);
            }
            _deals[own] = deal;
        }

        Show(world, data, deal);
    }

    /// <summary>
    /// Unpublishes old choices and builds both sides from the same revision of the terms.
    /// </summary>
    void Show(World world, PopulationData data, Deal deal)
    {
        deal.Left.StampCarried(world);
        deal.Right.StampCarried(world);
        foreach (var seat in world.Players.Seats) ShowSeat(world, data, deal, seat);
    }

    /// <summary>
    /// Reconciles active barter deals with live character inventories each tick so adding or removing equipped or carried items on an offered
    /// character (or removing an individually offered item) immediately resets approvals and republishes the updated trade view.
    /// </summary>
    internal void SyncDeals(World world)
    {
        if (_deals.Count == 0) return;
        if (world.SystemOf<PopulationSystem>()?.Data is not { } data) return;

        foreach (var (faction, deal) in _deals)
        {
            if (faction != deal.A) continue;

            bool leftChanged = deal.Left.SyncWithInventories(world);
            bool rightChanged = deal.Right.SyncWithInventories(world);
            if (!leftChanged && !rightChanged) continue;

            deal.Left.Ready = deal.Right.Ready = false;
            Show(world, data, deal);
        }
    }

    /// <summary>
    /// Publishes the faction's shared offer with the actions this member may take.
    /// </summary>
    void ShowSeat(World world, PopulationData data, Deal deal, PlayerSeat seat)
    {
        var faction = seat.Faction;
        if (faction != deal.Left.Owner && faction != deal.Right.Owner) return;
        if (_deals.TryGetValue(faction, out var busy) && busy != deal) return;
        if (faction != deal.A && _open.TryGetValue(seat, out var existing) && existing.Deal != deal && existing.Valid(seat)) return;

        var mine = deal.Side(faction);
        var other = deal.Other(mine);
        var rows = new List<ExchangeRow>();
        var actions = new List<Action<ExchangeCommand>>();
        void Add(ExchangeRowKind kind, string label, string button, Action<ExchangeCommand> action, string detail = "", string record = "",
            int stock = 0, string info = "", InventoryItemView? item = null)
        {
            rows.Add(new(kind, label, button, detail) { Record = record, Stock = stock, Info = info, Item = item });
            actions.Add(action);
        }

        Add(ExchangeRowKind.Decline, "", Loc.Tr("Decline"), _ => End(deal));
        Add(ExchangeRowKind.SetMoney, "c.", Loc.Tr("Offer"), c => mine.Money = c.Price);

        if (mine.CanSign(seat))
            Add(ExchangeRowKind.Accept, mine.Ready ? "✓" : "", Loc.Tr("Accept"), _ => mine.Ready = !mine.Ready);

        mine.Options(world, data, seat, other.Owner, Add);

        string title = ClanMembership.FactionLabel(data, other.Owner);
        var view = new ExchangeView(++_revision, title, rows, [.. other.Terms(world, data, faction)], false, false, mine.Ready, other.Ready,
            mine.Money, other.Money);

        // A role change invalidates this seat's buttons, including an unclicked property offer.
        bool leads = Leadership.Leads(seat);
        bool Valid(PlayerSeat s) => world.Players.Mode == PlayerMode.FreeClans && s.Faction == faction && Leadership.Leads(s) == leads;
        _open[seat] = new(deal, view, Valid, actions);
    }

    /// <summary>
    /// Applies a barter action. Only acceptance signs the terms, and editing either side clears both approvals.
    /// </summary>
    void Respond(World world, PopulationData data, PlayerSeat seat, Deal deal, Panel panel, ExchangeCommand command)
    {
        if (!ReferenceEquals(_deals.GetValueOrDefault(deal.A), deal)) return;
        if (_deals.TryGetValue(deal.B, out var active) && active != deal)
        {
            End(deal);
            return;
        }

        var mine = deal.Side(seat.Faction);
        var other = deal.Other(mine);
        var kind = panel.View.Rows[command.Row].Kind;
        _deals[seat.Faction] = deal;

        if (kind == ExchangeRowKind.Accept) mine.Signer = seat;
        else mine.Ready = other.Ready = false;

        panel.Actions[command.Row](command);
        if (kind == ExchangeRowKind.Decline) return;

        if (mine.Ready && other.Ready)
        {
            deal.Settle(world, data);
            End(deal);
        }
        else Show(world, data, deal);
    }

    /// <summary>
    /// Clears both parties.
    /// </summary>
    void End(Deal deal)
    {
        foreach (var owner in new[] { deal.A, deal.B })
        {
            if (ReferenceEquals(_deals.GetValueOrDefault(owner), deal)) _deals.Remove(owner);
        }

        foreach (var entry in _open.Where(p => ReferenceEquals(p.Value.Deal, deal)).ToArray()) _open.Remove(entry.Key);
    }

    /// <summary>
    /// Bumps <see cref="ShopVersion"/> when a counter's trade access changes so market caches refresh.
    /// </summary>
    internal void TouchShops() => ShopVersion++;

    /// <summary>
    /// Rebuilds the menu of counter <paramref name="id"/> for the other leaders of <paramref name="seat"/>'s faction who have it open, after
    /// <paramref name="seat"/> changed the counter: a button still showing the old state would undo the change.
    /// </summary>
    void RefreshLeaders(World world, PlayerSeat seat, string id)
    {
        foreach (var other in world.Players.Seats)
        {
            if (other != seat && other.Faction == seat.Faction && _open.TryGetValue(other, out var panel) && panel.View.Shop
                && panel.View.Site == id && panel.Valid(other))
                Shop(world, other, id, panel);
        }
    }

    /// <summary>
    /// Builds a counter menu for its operator or customer, in place of <paramref name="before"/> when the seat had one of this counter open.
    /// </summary>
    void Shop(World world, PlayerSeat seat, string id, Panel? before = null)
    {
        if (_deals.ContainsKey(seat.Faction)) return;
        if (Disabled || world.Buildings.Find(id) is not { } site || PlayerShops.CounterOf(world, site, site.Owner) is not { } stock) return;
        if (world.Players.Factions.FirstOrDefault(f => f.Index == site.Owner && f.Exists) is not { } owner) return;
        if (owner != seat.Faction && !world.Players.MayTradeSite(seat.Faction.Index, site))
        {
            world.Post(seat.Faction, Loc.Tr("This shop counter is not open to your faction."));
            return;
        }

        if (owner == seat.Faction && !Leadership.Leads(seat))
        {
            world.Post(seat.Faction, Leadership.CounterRefusal());
            return;
        }

        if (!_shops.TryGetValue(site, out var counter) || counter.Owner != owner) _shops[site] = counter = new(owner);
        long now = world.Settings.Server is not null ? DateTimeOffset.UtcNow.ToUnixTimeSeconds() : 0;
        if (owner == seat.Faction && counter.Suspended && !IsAbandoned(world, owner, now))
        {
            counter.Suspended = false;
            ShopVersion++;
        }

        if (owner != seat.Faction && (counter.Suspended || IsAbandoned(world, owner, now)))
        {
            world.Post(seat.Faction, Loc.Tr("This shop is closed."));
            return;
        }

        var faction = seat.Faction;
        bool Valid(PlayerSeat s) => !Disabled && s.Faction == faction && site.Owner == owner.Index && world.Buildings.Find(id) == site
            && PlayerShops.CounterOf(world, site, site.Owner) == stock
            && (owner == faction
                ? Leadership.Leads(s)
                : !counter.Suspended && !IsAbandoned(world, owner, DateTimeOffset.UtcNow.ToUnixTimeSeconds()));

        if (!Valid(seat)) return;

        Panel? panel = null;
        var rows = new List<ExchangeRow>();
        var actions = new List<Action<ExchangeCommand>>();
        void Add(ExchangeRowKind kind, string label, string button, Action<ExchangeCommand> action, string detail = "", string record = "",
            int stock = 0, sbyte qualityGrade = ShopQuality.Any, InventoryItemView? item = null, int defaultPrice = 0)
        {
            rows.Add(new(kind, label, button, detail)
            {
                Record = record,
                Stock = stock,
                QualityGrade = qualityGrade,
                Item = item,
                DefaultPrice = defaultPrice,
            });
            actions.Add(c =>
            {
                action(c);
                ShopVersion++;
                Shop(world, seat, id, panel);
                if (owner == faction) RefreshLeaders(world, seat, id);
            });
        }

        var stocks = PlayerShops.StockOf(world, site, stock);
        var db = world.SystemOf<PopulationSystem>()?.Data.Db;
        Add(ExchangeRowKind.Refresh, "", Loc.Tr("Refresh"), _ => { });
        counter.Options(world, seat, site, stocks, Add);
        string title = PlayerShops.NameOf(world, PlayerShops.BuildingOf(world, site));
        var rules = world.Settings.Server;
        bool hideUnfunded = owner != faction && rules?.HideUnfundedBuyOrders == true;
        float expiryDays = rules?.MarketOrderExpiryDays ?? 0;
        var view = new ExchangeView(++_revision, title, rows, counter.Summary(db, stocks, hideUnfunded, now, expiryDays), true, owner == faction,
            counter.Enabled, false, 0, 0)
        {
            Site = id,
            SellToTownsfolk = counter.SellToTownsfolk,
        };
        _open[seat] = panel = new Panel(null, view, Valid, actions).After(before);
    }
}

/// <summary>
/// Both offers are checked before either is delivered.
/// </summary>
sealed class Deal(PlayerFaction first, PlayerFaction second)
{
    /// <summary>
    /// Initiating faction.
    /// </summary>
    internal PlayerFaction A => first;

    /// <summary>
    /// Invited faction.
    /// </summary>
    internal PlayerFaction B => second;

    /// <summary>
    /// Initiator.
    /// </summary>
    internal Offer Left { get; } = new(first);

    /// <summary>
    /// Recipient.
    /// </summary>
    internal Offer Right { get; } = new(second);

    /// <summary>
    /// The caller's side.
    /// </summary>
    internal Offer Side(PlayerFaction owner) => owner == A ? Left : Right;

    /// <summary>
    /// Opposite side.
    /// </summary>
    internal Offer Other(Offer mine) => mine == Left ? Right : Left;

    /// <summary>
    /// Delivers valid offers together.
    /// </summary>
    internal void Settle(World world, PopulationData data)
    {
        if (!Left.Check(world, data, Right) || !Right.Check(world, data, Left) || !ExchangeItems(world, data))
        {
            world.Post(A, Loc.Tr("The offer is no longer open."));
            world.Post(B, Loc.Tr("The offer is no longer open."));
            return;
        }

        Left.Give(world, data, B);
        Right.Give(world, data, A);
        SquadManagement.KeepActive(world);
    }

    /// <summary>
    /// Withdraws both offers before placing either. An outgoing backpack cannot receive goods, and outgoing stacks cannot absorb incoming units.
    /// A character who traded away worn gear is refreshed, so its fighter and look no longer use the removed item.
    /// </summary>
    bool ExchangeItems(World world, PopulationData data)
    {
        var undo = new Stack<ArrangeSnapshot>();
        var changed = new HashSet<CharacterId>();
        if (Left.Withdraw(world, undo, changed) is { } left && Right.Withdraw(world, undo, changed) is { } right
            && Right.Receive(world, left, undo, changed) && Left.Receive(world, right, undo, changed))
        {
            foreach (var id in changed)
            {
                if (world.Characters.Cold(id.Slot) is { } cold)
                    CharacterRefresh.Refresh(data, cold, CharacterRefreshKind.Equipment);
            }

            return true;
        }

        while (undo.TryPop(out var snapshot)) snapshot.Restore();

        return false;
    }
}

/// <summary>
/// An offer from one faction.
/// </summary>
sealed class Offer(PlayerFaction owner)
{
    /// <summary>
    /// Offering faction.
    /// </summary>
    internal PlayerFaction Owner => owner;

    /// <summary>
    /// Cats offered.
    /// </summary>
    internal int Money { get; set; }

    /// <summary>
    /// Consent for the displayed terms.
    /// </summary>
    internal bool Ready { get; set; }

    /// <summary>
    /// Selected characters.
    /// </summary>
    readonly Dictionary<CharacterId, string> _members = [];

    /// <summary>
    /// Selected property.
    /// </summary>
    readonly Dictionary<PropertyRef, (string Name, ulong Key)> _property = [];

    /// <summary>
    /// Offered item units from selected characters, mapped to their holder and unit count.
    /// </summary>
    readonly Dictionary<ItemInstance, (CharacterId Holder, int Count)> _items = [];

    /// <summary>
    /// Specific completed research record ids offered to the partner faction.
    /// </summary>
    readonly HashSet<string> _techs = new(StringComparer.Ordinal);

    /// <summary>
    /// When true, all completed technologies unknown to the partner faction are offered.
    /// </summary>
    bool _allTechs;

    /// <summary>
    /// Last published 64-bit fingerprint of the carried and equipped items of every offered character in <see cref="_members"/>.
    /// </summary>
    ulong _carriedFingerprint;

    /// <summary>
    /// Consenting player.
    /// </summary>
    internal PlayerSeat? Signer { get; set; }

    /// <summary>
    /// Records the current carried/equipped items fingerprint of <see cref="_members"/> so subsequent ticks detect inventory changes.
    /// </summary>
    internal void StampCarried(World world) => _carriedFingerprint = CarriedFingerprint(world);

    /// <summary>
    /// Reconciles individually offered items with live inventories and checks whether any offered character's carried or equipped gear changed.
    /// </summary>
    internal bool SyncWithInventories(World world)
    {
        bool changed = false;

        if (_items.Count > 0)
        {
            List<ItemInstance>? removed = null;
            List<(ItemInstance Item, CharacterId Holder, int Count)>? clamped = null;

            foreach (var (item, (holderId, count)) in _items)
            {
                var bag = world.Characters.Cold(holderId.Slot)?.Inventory;
                bool stillHeld = bag is not null && OfferableItems(bag).Any(g => ReferenceEquals(g.Item, item));
                if (!stillHeld || item.Quantity <= 0)
                {
                    (removed ??= []).Add(item);
                    changed = true;
                }
                else if (item.Quantity < count)
                {
                    (clamped ??= []).Add((item, holderId, item.Quantity));
                    changed = true;
                }
            }

            if (removed is not null)
            {
                foreach (var item in removed) _items.Remove(item);
            }

            if (clamped is not null)
            {
                foreach (var (item, holderId, count) in clamped) _items[item] = (holderId, count);
            }
        }

        ulong fingerprint = CarriedFingerprint(world);
        if (fingerprint != _carriedFingerprint)
        {
            _carriedFingerprint = fingerprint;
            changed = true;
        }

        return changed;
    }

    /// <summary>
    /// Computes a 64-bit FNV-1a fingerprint of the grouped carried and equipped items of every offered character in <see cref="_members"/>.
    /// </summary>
    ulong CarriedFingerprint(World world)
    {
        if (_members.Count == 0) return 0;

        ulong hash = 14695981039346656037ul;
        foreach (var id in _members.Keys)
        {
            hash = Mix(hash, (ulong)id.Slot);
            hash = Mix(hash, (ulong)id.Generation);
            if (world.Characters.Cold(id.Slot)?.Inventory is not { } bag) continue;

            foreach (var (sample, where, count) in GroupCarried(bag))
            {
                hash = MixString(hash, sample.Record);
                hash = MixString(hash, sample.MaterialId);
                hash = MixString(hash, sample.CompanyId);
                hash = MixString(hash, sample.Tags);
                hash = MixString(hash, where);
                hash = Mix(hash, (ulong)sample.GearLevel);
                hash = Mix(hash, (ulong)count);
                hash = Mix(hash, (ulong)sample.Mark.Faction);
                hash = Mix(hash, (ulong)sample.Mark.Owner.Slot);
                hash = Mix(hash, (ulong)sample.Mark.Owner.Generation);
                hash = Mix(hash, (ulong)sample.Mark.Squad);
            }
        }

        return hash;
    }

    /// <summary>
    /// Mixes a 64-bit value into an FNV-1a hash.
    /// </summary>
    static ulong Mix(ulong hash, ulong value) => (hash ^ value) * 1099511628211ul;

    /// <summary>
    /// Mixes a string into an FNV-1a hash.
    /// </summary>
    static ulong MixString(ulong hash, string text)
    {
        hash = Mix(hash, (ulong)text.Length);
        for (int i = 0; i < text.Length; i++) hash = Mix(hash, text[i]);
        return hash;
    }

    /// <summary>
    /// Only a leader or owner can sign away faction property or technologies. Any member can sign for incoming property or technologies.
    /// </summary>
    internal bool CanSign(PlayerSeat seat) => (_property.Count == 0 && !_allTechs && _techs.Count == 0) || Leadership.Leads(seat);

    /// <summary>
    /// Whether character <paramref name="id"/> is already offered on this side of the deal.
    /// </summary>
    internal bool HasMember(CharacterId id) => _members.ContainsKey(id);

    /// <summary>
    /// Offers character <paramref name="id"/> (automatically including all their equipment, inventory, and backpack) and clears any separately
    /// offered items held by them so they cannot conflict.
    /// </summary>
    internal void AddMember(CharacterId id, string name)
    {
        _members[id] = name;
        foreach (var item in _items.Where(p => p.Value.Holder == id).Select(p => p.Key).ToArray())
            _items.Remove(item);
    }

    /// <summary>
    /// Adds one unit of <paramref name="item"/> held by character <paramref name="holder"/> to this side's offer when unoffered units remain.
    /// </summary>
    internal void AddItem(ItemInstance item, CharacterId holder)
    {
        if (_items.TryGetValue(item, out var existing))
        {
            if (existing.Count < item.Quantity) _items[item] = (holder, existing.Count + 1);
            return;
        }

        if (item.Quantity > 0) _items[item] = (holder, 1);
    }

    /// <summary>
    /// Adds one unoffered unit from the first available stack in <paramref name="sources"/> held by <paramref name="holder"/>.
    /// </summary>
    void OfferOne(List<ItemInstance> sources, CharacterId holder)
    {
        foreach (var item in sources)
        {
            int offered = _items.TryGetValue(item, out var existing) ? existing.Count : 0;
            if (offered >= item.Quantity) continue;

            _items[item] = (holder, offered + 1);
            return;
        }
    }

    /// <summary>
    /// Presents all non-money offered assets for the opposite side to inspect, including character stats, every offered character's equipment and
    /// backpack contents (with stackable items grouped), building type/location, and offered technologies.
    /// </summary>
    internal IEnumerable<ExchangeTerm> Terms(World world, PopulationData data, PlayerFaction receiving)
    {
        foreach (var (id, name) in _members)
        {
            var (brief, info) = DescribeCharacter(world, id);
            yield return new(ExchangeRowKind.OfferMember, name, brief) { Info = info };

            if (world.Characters.Cold(id.Slot)?.Inventory is not { } bag) continue;

            foreach (var (sample, where, count) in GroupCarried(bag))
            {
                string detail = where.Length > 0 ? $"{name} ({where})" : name;
                yield return new(ExchangeRowKind.OfferItem, ItemLabel(sample, count), detail)
                {
                    Record = sample.Record,
                    Item = ItemView(world, data, sample, count, owner.Index),
                };
            }
        }

        foreach (var (sample, _, count, _) in GroupOfferedItems(world, byHolder: false))
        {
            yield return new(ExchangeRowKind.OfferItem, ItemLabel(sample, count))
            {
                Record = sample.Record,
                Item = ItemView(world, data, sample, count, owner.Index),
            };
        }

        foreach (var (key, property) in _property)
        {
            var (detail, info) = DescribeProperty(world, data, key, owner.Index);
            yield return new(ExchangeRowKind.OfferProperty, property.Name, detail) { Info = info };
        }

        if (_allTechs)
        {
            var (detail, info) = DescribeAllTechs(OfferableTechs(data, receiving));
            yield return new(ExchangeRowKind.OfferTech, Loc.Tr("All technologies"), detail) { Info = info };
            yield break;
        }

        foreach (var (_, tech, times) in OfferedTechEntries(data))
        {
            var (detail, info) = DescribeTech(tech, times);
            yield return new(ExchangeRowKind.OfferTech, TechLabel(tech, times), detail) { Info = info };
        }
    }

    /// <summary>
    /// Adds one barter row and the server action for its button to a seat's panel.
    /// </summary>
    internal delegate void AddRow(ExchangeRowKind kind, string label, string button, Action<ExchangeCommand> action, string detail, string record,
        int stock, string info, InventoryItemView? item);

    /// <summary>
    /// Shows the shared offer to all members. Only leaders and owners can add property or technologies.
    /// </summary>
    internal void Options(World world, PopulationData data, PlayerSeat seat, PlayerFaction otherFaction, AddRow add)
    {
        RemovalOptions(world, data, otherFaction, add);
        CharacterOptions(world, data, seat, otherFaction, add);
        if (Leadership.Leads(seat)) PropertyOptions(world, data, add);
        if (Leadership.Leads(seat)) TechOptions(data, otherFaction, add);
    }

    /// <summary>
    /// The faction's contributions and their removal buttons.
    /// </summary>
    void RemovalOptions(World world, PopulationData data, PlayerFaction otherFaction, AddRow add)
    {
        foreach (var (id, name) in _members)
        {
            var (brief, info) = DescribeCharacter(world, id);
            add(ExchangeRowKind.RemoveMember, name, Loc.Tr("Remove"), _ => _members.Remove(id), brief, "", 0, info, null);

            if (world.Characters.Cold(id.Slot)?.Inventory is not { } bag) continue;

            foreach (var (sample, where, count) in GroupCarried(bag))
            {
                string detail = where.Length > 0 ? $"{name} ({where})" : name;
                var view = ItemView(world, data, sample, count, owner.Index);
                add(ExchangeRowKind.RemoveItem, ItemLabel(sample, count), "", _ => { }, detail, sample.Record, 0, "", view);
            }
        }

        foreach (var (sample, holder, count, sources) in GroupOfferedItems(world, byHolder: true))
        {
            add(ExchangeRowKind.RemoveItem, ItemLabel(sample, count), Loc.Tr("Remove"), _ =>
            {
                foreach (var src in sources) _items.Remove(src);
            }, holder, sample.Record, 0, "", ItemView(world, data, sample, count, owner.Index));
        }

        foreach (var (key, value) in _property)
        {
            var (detail, info) = DescribeProperty(world, data, key, owner.Index);
            add(ExchangeRowKind.RemoveProperty, value.Name, Loc.Tr("Remove"), _ => _property.Remove(key), detail, "", 0, info, null);
        }

        if (_allTechs)
        {
            var (detail, info) = DescribeAllTechs(OfferableTechs(data, otherFaction));
            add(ExchangeRowKind.RemoveTech, Loc.Tr("All technologies"), Loc.Tr("Remove"), _ => _allTechs = false, detail, "", 0, info, null);
            return;
        }

        foreach (var (id, tech, times) in OfferedTechEntries(data))
        {
            var (detail, info) = DescribeTech(tech, times);
            string captured = id;
            add(ExchangeRowKind.RemoveTech, TechLabel(tech, times), Loc.Tr("Remove"), _ => _techs.Remove(captured), detail, "", 0, info, null);
        }
    }

    /// <summary>
    /// Offerable characters in the active squad or selection, and their items within range of the other faction.
    /// </summary>
    void CharacterOptions(World world, PopulationData data, PlayerSeat seat, PlayerFaction otherFaction, AddRow add)
    {
        bool canOfferMoreMembers = SquadManagement.FactionHeads(world, owner) > _members.Count + 1;
        foreach (var id in OfferCandidates(world, seat))
        {
            var cold = world.Characters.Cold(id.Slot)!;
            if (_members.ContainsKey(id)) continue;

            if (canOfferMoreMembers && Clans.CanTake(world.Characters, seat, id))
            {
                var (brief, info) = DescribeCharacter(world, id);
                add(ExchangeRowKind.OfferMember, cold.Name, Loc.Tr("Offer"), _ => AddMember(id, cold.Name), brief, "", 0, info, null);
            }

            if (cold.Inventory is not { } bag || !CanTradeFrom(world, seat, id) || !InTradeRange(world, id, otherFaction)) continue;

            foreach (var (sample, where, remaining, sources) in GroupOfferableItems(bag))
            {
                string detail = where.Length > 0 ? $"{cold.Name} ({where})" : cold.Name;
                var view = ItemView(world, data, sample, remaining, owner.Index);
                add(ExchangeRowKind.OfferItem, ItemLabel(sample, remaining), Loc.Tr("Offer"), _ => OfferOne(sources, id), detail, sample.Record,
                    0, "", view);
            }
        }
    }

    /// <summary>
    /// Unlocked houses, outposts and plots this faction can offer.
    /// </summary>
    void PropertyOptions(World world, PopulationData data, AddRow add)
    {
        var houses = world.Fixtures.OwnedProperties(owner.Index).Select(PropertyRef.House);
        var towns = world.Buildings.Towns.Where(t => t.Owner == owner.Index).Select(t => PropertyRef.Outpost(t.Number));
        foreach (var key in towns.Concat(houses).Concat(Plots(world)))
        {
            if (_property.ContainsKey(key) || world.Players.Locks(key)) continue;
            if (PropertyScope.Of(world, key, owner.Index) is not { } scope) continue;

            var value = (scope.Name, scope.Fingerprint);
            var (detail, info) = DescribeProperty(world, data, key, owner.Index);
            add(ExchangeRowKind.OfferProperty, scope.Name, Loc.Tr("Offer"), _ => _property[key] = value, detail, "", 0, info, null);
        }
    }

    /// <summary>
    /// Completed technologies this faction knows that <paramref name="otherFaction"/> does not yet know, with an All technologies option first.
    /// </summary>
    void TechOptions(PopulationData data, PlayerFaction otherFaction, AddRow add)
    {
        if (_allTechs) return;

        var offerable = OfferableTechs(data, otherFaction);
        if (offerable.Count == 0) return;

        var (allDetail, allInfo) = DescribeAllTechs(offerable);
        add(ExchangeRowKind.OfferTech, Loc.Tr("All technologies"), Loc.Tr("Offer"), _ =>
        {
            _allTechs = true;
            _techs.Clear();
        }, allDetail, "", 0, allInfo, null);

        foreach (var (id, tech, times) in offerable)
        {
            if (_techs.Contains(id)) continue;

            var (detail, info) = DescribeTech(tech, times);
            string captured = id;
            add(ExchangeRowKind.OfferTech, TechLabel(tech, times), Loc.Tr("Offer"), _ => _techs.Add(captured), detail, "", 0, info, null);
        }
    }

    /// <summary>
    /// Completed technologies of <see cref="Owner"/> whose completion count exceeds <paramref name="otherFaction"/>'s, sorted by display name.
    /// </summary>
    List<(string Id, ResearchData Data, int Times)> OfferableTechs(PopulationData data, PlayerFaction otherFaction)
    {
        var list = new List<(string Id, ResearchData Data, int Times)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string id in owner.Research.Completed)
        {
            if (!seen.Add(id)) continue;

            int times = owner.Research.Times(id);
            if (times <= otherFaction.Research.Times(id)) continue;
            if (data.Db.Find(id) is not { Type: FcsRecordType.Research } record) continue;

            list.Add((id, ResearchData.From(record), times));
        }

        list.Sort(static (a, b) =>
        {
            int cmp = StringComparer.OrdinalIgnoreCase.Compare(TechLabel(a.Data, a.Times), TechLabel(b.Data, b.Times));
            return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a.Id, b.Id);
        });
        return list;
    }

    /// <summary>
    /// Specifically offered technologies in <see cref="_techs"/> resolved against <paramref name="data"/>, sorted by display name.
    /// </summary>
    List<(string Id, ResearchData Data, int Times)> OfferedTechEntries(PopulationData data)
    {
        var list = new List<(string Id, ResearchData Data, int Times)>();
        foreach (string id in _techs)
        {
            if (data.Db.Find(id) is not { Type: FcsRecordType.Research } record) continue;

            int times = Math.Max(1, owner.Research.Times(id));
            list.Add((id, ResearchData.From(record), times));
        }

        list.Sort(static (a, b) =>
        {
            int cmp = StringComparer.OrdinalIgnoreCase.Compare(TechLabel(a.Data, a.Times), TechLabel(b.Data, b.Times));
            return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a.Id, b.Id);
        });
        return list;
    }

    /// <summary>
    /// Display name for a completed research record at repetition count <paramref name="times"/>.
    /// </summary>
    static string TechLabel(ResearchData tech, int times) =>
        ResearchData.NameAt(tech.Name.Length > 0 ? tech.Name : tech.Id, times - 1);

    /// <summary>
    /// Formats a short category detail and a multi-line inspection summary for technology <paramref name="tech"/>.
    /// </summary>
    static (string Detail, string Info) DescribeTech(ResearchData tech, int times)
    {
        string category = tech.Category.Length > 0 ? tech.Category : tech.BlueprintOnly ? Loc.Tr("Blueprint") : Loc.Tr("Technology");
        int level = tech.LevelAt(times - 1);
        var sb = new StringBuilder();
        sb.AppendLine(TechLabel(tech, times));
        if (level > 0) sb.Append(category).Append(" · ").Append(Loc.Tr("Tier {1}", level));
        else sb.Append(category);

        if (tech.Description.Length > 0)
        {
            sb.AppendLine();
            sb.Append(tech.Description.Trim());
        }

        return (category, sb.ToString());
    }

    /// <summary>
    /// Formats a count detail and a multi-line preview list for offering all unknown technologies.
    /// </summary>
    static (string Detail, string Info) DescribeAllTechs(List<(string Id, ResearchData Data, int Times)> techs)
    {
        string detail = Loc.Tr("{1} new", techs.Count);
        var sb = new StringBuilder();
        sb.Append(Loc.Tr("All technologies")).Append(" (").Append(techs.Count).Append(')');
        const int previewLimit = 7;
        int shown = Math.Min(techs.Count, previewLimit);
        for (int i = 0; i < shown; i++)
        {
            sb.AppendLine();
            sb.Append(TechLabel(techs[i].Data, techs[i].Times));
        }

        if (techs.Count > shown)
        {
            sb.AppendLine();
            sb.Append(Loc.Tr("and {1} more", techs.Count - shown));
        }

        return (detail, sb.ToString());
    }

    /// <summary>
    /// All living movable characters in <paramref name="seat"/>'s active squad, plus any currently selected characters outside it, deduplicated.
    /// </summary>
    static IEnumerable<CharacterId> OfferCandidates(World world, PlayerSeat seat)
    {
        var seen = new HashSet<CharacterId>();
        var squad = world.Squads.Find(seat.Squad);
        if (squad is not null)
        {
            foreach (var id in squad.Members)
            {
                if (seen.Add(id) && Clans.Movable(world.Characters, seat, id)) yield return id;
            }
        }

        foreach (var id in seat.Selection)
        {
            if (seen.Add(id) && Clans.Movable(world.Characters, seat, id)) yield return id;
        }
    }

    /// <summary>
    /// A shared offer may include items from a squad the signer cannot control.
    /// </summary>
    internal static bool CanTradeFrom(World world, PlayerSeat seat, CharacterId id) =>
        Clans.Movable(world.Characters, seat, id) && seat.MayOrder(world.Characters, id);

    /// <summary>
    /// All tradeable items carried by a character: main inventory, worn backpack contents, and equipped gear (excluding prosthetics, locked or
    /// death items, and non-empty nested containers).
    /// </summary>
    internal static IEnumerable<(ItemInstance Item, string Where)> OfferableItems(Inventory bag)
    {
        foreach (var item in bag.Items)
        {
            if (item.Quantity <= 0 || item.LockedOn || item.Death || InventoryCommands.IsLimbSection(item.Section)) continue;

            if (item.Section == "backpack_attach" && item.Contents is { } pack)
            {
                foreach (var inner in pack.Items)
                {
                    if (inner.Quantity > 0 && !inner.LockedOn && !inner.Death && InventoryCommands.FitsInBag(inner))
                        yield return (inner, Loc.Tr("Backpack"));
                }

                if (pack.Items.Count == 0) yield return (item, Loc.Tr("Equipped"));
                continue;
            }

            if (item.Contents is { Items.Count: > 0 }) continue;

            string where = item.Section == "main" ? "" : Loc.Tr("Equipped");
            yield return (item, where);
        }
    }

    /// <summary>
    /// All items transferring automatically with an offered character: equipped gear, worn backpack and its contents, and main inventory items
    /// (including nested backpack contents), excluding prosthetic limbs and death items.
    /// </summary>
    static IEnumerable<(ItemInstance Item, string Where)> CarriedItems(Inventory bag)
    {
        foreach (var item in bag.Items)
        {
            if (item.Quantity <= 0 || item.Death || InventoryCommands.IsLimbSection(item.Section)) continue;

            if (item.Section == "backpack_attach")
            {
                yield return (item, Loc.Tr("Equipped"));

                if (item.Contents is { } pack)
                {
                    foreach (var inner in pack.Items)
                    {
                        if (inner.Quantity > 0 && !inner.Death) yield return (inner, Loc.Tr("Backpack"));
                    }
                }

                continue;
            }

            string where = item.Section == "main" ? "" : Loc.Tr("Equipped");
            yield return (item, where);

            if (item.Contents is { } nested)
            {
                foreach (var inner in nested.Items)
                {
                    if (inner.Quantity > 0 && !inner.Death) yield return (inner, Loc.Tr("Backpack"));
                }
            }
        }
    }

    /// <summary>
    /// Whether <paramref name="item"/> can be grouped with matching stackable items in barter rows.
    /// </summary>
    static bool IsStackable(ItemInstance item) => !InventoryCommands.NeverStacks(item.Type) && item.Contents is null;

    /// <summary>
    /// Grouping key for stackable items: the fields two stacks join by (<see cref="InventoryCommands.Stackable"/>; keep them in step) and the
    /// location/holder tag, so a stolen, mod-tagged or death item never shares a row with one that is not.
    /// </summary>
    readonly record struct StackKey(string Record, string MaterialId, string CompanyId, string Tags, StolenMark Mark, bool Death, string Tag)
    {
        /// <summary>
        /// The key of <paramref name="item"/> at <paramref name="tag"/>.
        /// </summary>
        public static StackKey Of(ItemInstance item, string tag) =>
            new(item.Record, item.MaterialId, item.CompanyId, item.Tags, item.Mark, item.Death, tag);
    }

    /// <summary>
    /// Groups stackable items in <see cref="CarriedItems"/> by record/material/manufacturer/location while keeping non-stackable gear individual.
    /// </summary>
    static List<(ItemInstance Sample, string Where, int Count)> GroupCarried(Inventory bag)
    {
        var result = new List<(ItemInstance Sample, string Where, int Count)>();
        var index = new Dictionary<StackKey, int>();

        foreach (var (item, where) in CarriedItems(bag))
        {
            if (!IsStackable(item))
            {
                result.Add((item, where, item.Quantity));
                continue;
            }

            var key = StackKey.Of(item, where);
            if (index.TryGetValue(key, out int pos))
            {
                var cur = result[pos];
                result[pos] = (cur.Sample, cur.Where, cur.Count + item.Quantity);
            }
            else
            {
                index[key] = result.Count;
                result.Add((item, where, item.Quantity));
            }
        }

        return result;
    }

    /// <summary>
    /// Groups unoffered units in <see cref="OfferableItems"/> for stackable items while keeping non-stackable gear individual.
    /// </summary>
    List<(ItemInstance Sample, string Where, int Remaining, List<ItemInstance> Sources)> GroupOfferableItems(Inventory bag)
    {
        var result = new List<(ItemInstance Sample, string Where, int Remaining, List<ItemInstance> Sources)>();
        var index = new Dictionary<StackKey, int>();

        foreach (var (item, where) in OfferableItems(bag))
        {
            int offered = _items.TryGetValue(item, out var existing) ? existing.Count : 0;
            int remaining = item.Quantity - offered;
            if (remaining <= 0) continue;

            if (!IsStackable(item))
            {
                result.Add((item, where, remaining, [item]));
                continue;
            }

            var key = StackKey.Of(item, where);
            if (index.TryGetValue(key, out int pos))
            {
                var cur = result[pos];
                cur.Sources.Add(item);
                result[pos] = (cur.Sample, cur.Where, cur.Remaining + remaining, cur.Sources);
            }
            else
            {
                index[key] = result.Count;
                result.Add((item, where, remaining, [item]));
            }
        }

        return result;
    }

    /// <summary>
    /// Groups currently offered stackable items in <see cref="_items"/> (optionally split by holder name for the seller's side).
    /// </summary>
    List<(ItemInstance Sample, string Holder, int Count, List<ItemInstance> Sources)> GroupOfferedItems(World world, bool byHolder)
    {
        var result = new List<(ItemInstance Sample, string Holder, int Count, List<ItemInstance> Sources)>();
        var index = new Dictionary<StackKey, int>();

        foreach (var (item, (holderId, count)) in _items)
        {
            if (count <= 0) continue;

            string holder = byHolder ? world.Characters.Cold(holderId.Slot)?.Name ?? "" : "";
            if (!IsStackable(item))
            {
                result.Add((item, holder, count, [item]));
                continue;
            }

            var key = StackKey.Of(item, holder);
            if (index.TryGetValue(key, out int pos))
            {
                var cur = result[pos];
                cur.Sources.Add(item);
                result[pos] = (cur.Sample, cur.Holder, cur.Count + count, cur.Sources);
            }
            else
            {
                index[key] = result.Count;
                result.Add((item, holder, count, [item]));
            }
        }

        return result;
    }

    /// <summary>
    /// Formats an item name with its quantity when <paramref name="count"/> is greater than 1.
    /// </summary>
    static string FormatCountLabel(string name, int count) =>
        count > 1 ? name + " (" + Loc.Tr("x{1}", count) + ")" : name;

    /// <summary>
    /// An item row's label: the name with its grade (<see cref="ShopQuality.LabelWithGrade"/>) and the <paramref name="count"/> of its group.
    /// </summary>
    static string ItemLabel(ItemInstance sample, int count) => FormatCountLabel(ShopQuality.LabelWithGrade(sample), count);

    /// <summary>
    /// A trade row's view of its item for the item's tooltip: <paramref name="sample"/> as a group of <paramref name="count"/> (the weight the
    /// group's), with the stolen mark its holder's inventory shows for faction <paramref name="holder"/> (<see cref="World.WithStolenMark"/>).
    /// </summary>
    internal static InventoryItemView ItemView(World world, PopulationData? data, ItemInstance sample, int count, int holder)
    {
        var view = world.WithStolenMark(InventoryItemView.Of(0, sample), sample, holder, data);
        if (count == sample.Quantity || sample.Quantity <= 0) return view;

        return view with { Quantity = count, Weight = sample.Weight / sample.Quantity * count };
    }

    /// <summary>
    /// Finds <paramref name="target"/> (by reference first, else matching record and grade after a stack merge) in <paramref name="bag"/>.
    /// </summary>
    internal static ItemInstance? FindMatchingItem(Inventory bag, ItemInstance target)
    {
        ItemInstance? fallback = null;
        foreach (var (item, _) in OfferableItems(bag))
        {
            if (ReferenceEquals(item, target)) return item;
            if (fallback is null && item.Record == target.Record && item.GearLevel == target.GearLevel) fallback = item;
        }

        return fallback;
    }

    /// <summary>
    /// Formats a brief one-line summary and a multi-line stats sheet for character <paramref name="id"/>.
    /// </summary>
    static (string Brief, string Info) DescribeCharacter(World world, CharacterId id)
    {
        if (!world.Characters.TryResolveNext(id, out int slot) || world.Characters.Cold(slot) is not { } cold)
            return ("", "");

        string race = cold.Race?.Name ?? "";
        if (cold.Stats is not { } stats) return (race, race);

        int str = (int)MathF.Floor(stats[StatsEnumerated.Strength]);
        int tou = (int)MathF.Floor(stats[StatsEnumerated.Toughness]);
        int dex = (int)MathF.Floor(stats[StatsEnumerated.Dexterity]);
        int per = (int)MathF.Floor(stats[StatsEnumerated.Perception]);
        int atk = (int)MathF.Floor(stats[StatsEnumerated.MeleeAttack]);
        int def = (int)MathF.Floor(stats[StatsEnumerated.MeleeDefence]);
        int ma = (int)MathF.Floor(stats[StatsEnumerated.MartialArts]);
        int dodge = (int)MathF.Floor(stats[StatsEnumerated.Dodge]);
        int ath = (int)MathF.Floor(stats[StatsEnumerated.Athletics]);
        int med = (int)MathF.Floor(stats[StatsEnumerated.Medic]);
        int lab = (int)MathF.Floor(stats[StatsEnumerated.Labouring]);
        int stealth = (int)MathF.Floor(stats[StatsEnumerated.Stealth]);
        int xbow = (int)MathF.Floor(stats[StatsEnumerated.Crossbows]);
        int tur = (int)MathF.Floor(stats[StatsEnumerated.Turrets]);
        int wsmith = (int)MathF.Floor(stats[StatsEnumerated.SmithingWeapon]);
        int asmith = (int)MathF.Floor(stats[StatsEnumerated.SmithingArmour]);

        string brief = race.Length > 0 ? $"{race} | Atk {atk} / Def {def}" : $"Atk {atk} / Def {def}";
        var sb = new StringBuilder();
        sb.Append(cold.Name);
        if (race.Length > 0) sb.Append(" (").Append(race).Append(')');
        sb.AppendLine();
        sb.AppendLine($"Str {str}   Tou {tou}   Dex {dex}   Per {per}");
        sb.AppendLine($"Atk {atk}   Def {def}   MA {ma}   Dodge {dodge}");
        sb.AppendLine($"Ath {ath}   Stealth {stealth}   Xbow {xbow}   Tur {tur}");
        sb.Append($"Med {med}   Lab {lab}   W.Smith {wsmith}   A.Smith {asmith}");
        return (brief, sb.ToString());
    }

    /// <summary>
    /// Formats a concise <c>Type, Location</c> detail and a multi-line inspection block for property <paramref name="key"/>.
    /// </summary>
    static (string Detail, string Info) DescribeProperty(World world, PopulationData data, PropertyRef key, int ownerIndex)
    {
        var scope = PropertyScope.Of(world, key, ownerIndex);
        if (scope is null) return (Loc.Tr("Property"), "");

        string type;
        string location;
        Vector3 pos;
        if (key.IsOutpost)
        {
            type = Loc.Tr("Outpost");
            pos = scope.Town?.Position ?? (scope.Sites.Count > 0 ? scope.Sites[0].Position : Vector3.Zero);
            string near = HouseMarket.ResolveTownName(data, pos);
            location = near.Length > 0 ? Loc.Tr("Near {1}", near) : "";
        }
        else if (key.IsPlot)
        {
            var site = world.Buildings.Find(key.Building);
            type = site is not null && site.Name.Length > 0 ? site.Name : Loc.Tr("House");
            pos = site?.Position ?? Vector3.Zero;
            location = world.Buildings.FindTown(key.Town)?.Name ?? HouseMarket.ResolveTownName(data, pos);
        }
        else
        {
            type = world.Fixtures.PropertyTypeName(key.Building)
                ?? world.Buildings.Find(key.Building)?.Name
                ?? Loc.Tr("House");
            pos = world.Fixtures.PropertyPosition(key.Building) ?? world.Buildings.Find(key.Building)?.Position ?? Vector3.Zero;
            location = HouseMarket.ResolveTownName(data, pos);
        }

        string detail = location.Length > 0 ? $"{type}, {location}" : type;
        var preview = scope.Preview(world);
        var sb = new StringBuilder();
        sb.AppendLine(scope.Name);
        sb.AppendLine($"{Loc.Tr("Type")}: {type}");
        if (location.Length > 0) sb.AppendLine($"{Loc.Tr("Location")}: {location}");
        sb.Append($"{Loc.Tr("Buildings")}: {preview.Buildings}   |   X {(int)MathF.Round(pos.X)}, Z {(int)MathF.Round(pos.Z)}");
        return (detail, sb.ToString());
    }

    /// <summary>
    /// The houses the faction holds as plots in other factions' outposts (docs/simulation.md "Eminent domain"); never one of its own outposts,
    /// which the outpost's gift already holds (giving both in one deal would give the house twice).
    /// </summary>
    IEnumerable<PropertyRef> Plots(World world)
    {
        foreach (var site in world.Buildings.All)
        {
            if (site.Owner != owner.Index || site.Container is not null) continue;
            if (PropertyScope.PlotRefOf(world, site.Id, owner.Index) is not { } plot) continue;

            if (world.Buildings.FindTown(plot.Town)?.Owner != owner.Index) yield return plot;
        }
    }

    /// <summary>
    /// Checks funds, authority, membership, property contents and the offered units still held in range.
    /// </summary>
    internal bool Check(World world, PopulationData data, Offer receiving)
    {
        var target = receiving.Owner;
        if (Signer is not { } seat || seat.Away || seat.Faction != owner || !CanSign(seat)) return false;
        if (!owner.Exists || owner.Money < Money || target.Money > long.MaxValue - Money) return false;
        if (_members.Keys.Any(id => !Clans.CanTake(world.Characters, seat, id))) return false;
        if (_members.Count > 0 && SquadManagement.FactionHeads(world, owner) <= _members.Count) return false;
        if (ClanMembership.Admitted(world, data, target, [.. _members.Keys]).Count != _members.Count) return false;
        if (_property.Any(p => PropertyScope.Of(world, p.Key, owner.Index)?.Fingerprint != p.Value.Key)) return false;
        if (_property.Keys.Any(world.Players.Locks)) return false;
        if (_allTechs && owner.Research.Completed.Count == 0) return false;
        if (_techs.Any(id => !owner.Research.IsDone(id))) return false;
        if (_items.Count == 0) return true;

        foreach (var (item, (id, count)) in _items)
        {
            if (count <= 0 || item.Quantity < count || !CanTradeFrom(world, seat, id) || _members.ContainsKey(id)) return false;
            if (!InTradeRange(world, id, target)) return false;
            if (world.Characters.Cold(id.Slot)?.Inventory is not { } bag || !OfferableItems(bag).Any(g => ReferenceEquals(g.Item, item)))
                return false;
        }

        return true;
    }

    /// <summary>
    /// Takes the checked units, leaving any partially used unit on its original stack until the last unit moves. Records in
    /// <paramref name="changed"/> the holders whose worn gear was removed.
    /// </summary>
    internal List<(CharacterId Holder, ItemInstance Goods)>? Withdraw(World world, Stack<ArrangeSnapshot> undo, HashSet<CharacterId> changed)
    {
        var goods = new List<(CharacterId, ItemInstance)>();

        foreach (var (item, (id, count)) in _items)
        {
            var bag = world.Characters.Cold(id.Slot)!.Inventory!;
            undo.Push(Snapshot(bag));

            var moved = item.WithQuantity(count);
            moved.Buyback = null;
            goods.Add((id, moved));

            if (count < item.Quantity) item.Quantity -= count;
            else if (!bag.Remove(item)) return null;
            else if (InventoryCommands.IsEquipmentSection(item.Section)) changed.Add(id);
        }

        return goods;
    }

    /// <summary>
    /// Places each offered stack with one eligible character. A failed add can have filled some cells or merged charges, so undo it before retrying.
    /// Records in <paramref name="changed"/> any recipient who equipped an item directly into a free slot.
    /// </summary>
    internal bool Receive(World world, List<(CharacterId Holder, ItemInstance Goods)> goods, Stack<ArrangeSnapshot> undo,
        HashSet<CharacterId> changed)
    {
        if (goods.Count == 0) return true;

        var candidates = ReceiveCandidates(world, Signer!, owner).ToList();

        foreach (var (holder, item) in goods)
        {
            if (!candidates.Any(id => TryReceive(world, id, holder, item, undo, changed))) return false;
        }

        return true;
    }

    /// <summary>
    /// Tries one recipient, preserving the original goods for the next candidate if only part fits. Falls back to a free matching equipment or bag
    /// slot when no grid has room (<see cref="InventoryCommands.AddOrEquip"/>).
    /// </summary>
    bool TryReceive(World world, CharacterId id, CharacterId holder, ItemInstance item, Stack<ArrangeSnapshot> undo,
        HashSet<CharacterId> changed)
    {
        if (_members.ContainsKey(id) || !InTradeRange(world, id, holder)) return false;

        var cold = world.Characters.Cold(id.Slot);
        if (InventoryCommands.MainClosed(cold) || cold?.Inventory is not { } bag) return false;

        var before = Snapshot(bag);

        if (!InventoryCommands.AddOrEquip(bag, item.Copy(), cold, out bool worn))
        {
            before.Restore();
            return false;
        }

        if (worn) changed.Add(id);
        undo.Push(before);

        return true;
    }

    /// <summary>
    /// Captures the two grids affected by auto-placement and withdrawal, retaining the original item instances for rollback.
    /// </summary>
    static ArrangeSnapshot Snapshot(Inventory bag)
    {
        ArrangeGrid main = new(bag, "main");

        return bag.Backpack?.Contents is { } pack
            ? new([main, new(pack, "backpack_content")])
            : new([main]);
    }

    /// <summary>
    /// Whether character <paramref name="a"/> is within trading range (<see cref="TradeSettings.PassRange"/>) of character <paramref name="b"/>.
    /// </summary>
    internal static bool InTradeRange(World world, CharacterId a, CharacterId b)
    {
        if (!world.Characters.TryResolveNext(a, out int slotA) || !world.Characters.TryResolveNext(b, out int slotB)) return false;

        float range = world.SystemOf<TradeSystem>()?.Settings.PassRange ?? 1000f;
        var posA = world.Characters.Next[slotA].Position;
        var posB = world.Characters.Next[slotB].Position;
        float dx = posA.X - posB.X;
        float dz = posA.Z - posB.Z;
        return dx * dx + dz * dz <= range * range;
    }

    /// <summary>
    /// Whether character <paramref name="id"/> is within trading range (<see cref="TradeSettings.PassRange"/>) of any living member of
    /// <paramref name="otherFaction"/>.
    /// </summary>
    internal static bool InTradeRange(World world, CharacterId id, PlayerFaction otherFaction)
    {
        if (!world.Characters.TryResolveNext(id, out int slot)) return false;

        float range = world.SystemOf<TradeSystem>()?.Settings.PassRange ?? 1000f;
        float rangeSq = range * range;
        var pos = world.Characters.Next[slot].Position;

        foreach (var squad in world.Squads.All)
        {
            if (squad.Faction != otherFaction.Index) continue;

            foreach (var otherId in squad.Members)
            {
                if (!world.Characters.TryResolveNext(otherId, out int otherSlot)) continue;
                if (world.Characters.Cold(otherSlot)?.Medical is { Dead: true }) continue;

                var otherPos = world.Characters.Next[otherSlot].Position;
                float dx = pos.X - otherPos.X;
                float dz = pos.Z - otherPos.Z;
                if (dx * dx + dz * dz <= rangeSq) return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Candidates that can receive traded items: currently selected characters first, then the active squad, then any other living movable member
    /// of <paramref name="faction"/> so selling the initiating character never prevents receiving items in return.
    /// </summary>
    static IEnumerable<CharacterId> ReceiveCandidates(World world, PlayerSeat recipient, PlayerFaction faction)
    {
        var seen = new HashSet<CharacterId>();
        foreach (var id in recipient.Selection)
        {
            if (seen.Add(id) && Clans.Movable(world.Characters, recipient, id)) yield return id;
        }

        var active = world.Squads.Find(recipient.Squad);
        if (active is not null)
        {
            foreach (var id in active.Members)
            {
                if (seen.Add(id) && Clans.Movable(world.Characters, recipient, id)) yield return id;
            }
        }

        foreach (var squad in world.Squads.All)
        {
            if (squad.Faction != faction.Index) continue;

            foreach (var id in squad.Members)
            {
                if (seen.Add(id) && Clans.Movable(world.Characters, recipient, id)) yield return id;
            }
        }
    }

    /// <summary>
    /// Transfers money, property and members once all goods are delivered.
    /// </summary>
    internal void Give(World world, PopulationData data, PlayerFaction target)
    {
        owner.Money -= Money;
        target.Money += Money;
        if (Money > 0)
            world.Economy?.Record(world, EconomyEvent.Cash(world.Tick, EconomyFlowKind.Transfer, EconomySource.Barter, Money,
                owner.Index, target.Index));

        foreach (var key in _property.Keys) PropertyTransfers.Give(world, PropertyScope.Of(world, key, owner.Index)!, target.Index);
        if (_members.Count > 0) Clans.Join(world, data, target, [.. _members.Keys]);
        if (_allTechs)
        {
            target.Research.Merge(data.Db, owner.Research.Completed);
        }
        else if (_techs.Count > 0)
        {
            var ids = new List<string>();
            foreach (string id in _techs)
            {
                int times = owner.Research.Times(id);
                for (int i = 0; i < times; i++) ids.Add(id);
            }

            target.Research.Merge(data.Db, ids);
        }
    }
}

/// <summary>
/// Per-record unit prices and remaining bids.
/// </summary>
sealed class Counter(PlayerFaction owner)
{
    /// <summary>
    /// Owning faction.
    /// </summary>
    internal PlayerFaction Owner => owner;

    /// <summary>
    /// Public sales switch for visiting players.
    /// </summary>
    internal bool Enabled { get; private set; }

    /// <summary>
    /// Whether NPC townsfolk shoppers may buy stocked goods from this counter (default off).
    /// </summary>
    internal bool SellToTownsfolk { get; private set; }

    /// <summary>
    /// Whether the server has temporarily suspended this shop for owner inactivity or dissolution without altering <see cref="Enabled"/>.
    /// </summary>
    internal bool Suspended { get; set; }

    /// <summary>
    /// Key distinguishing sale prices by item record and quality requirement on one counter.
    /// </summary>
    internal readonly record struct SalePriceKey(string Record, sbyte QualityGrade, bool ExactQuality);

    /// <summary>
    /// Key distinguishing buy orders by item record and quality requirement on one counter.
    /// </summary>
    internal readonly record struct BuyOrderKey(string Record, sbyte QualityGrade, bool ExactQuality);

    /// <summary>
    /// Active buy order terms stored on a shop counter.
    /// </summary>
    internal readonly record struct BuyOrder(int Price, int Count, string Name, FcsRecordType Type)
    {
        /// <summary>
        /// Real-time Unix seconds when this order was last created, edited or partially filled; 0 marks a legacy order not yet stamped.
        /// </summary>
        public long LastActiveUtc { get; init; }

        /// <summary>
        /// Whether this buy order stays open continuously without decrementing its count until storage is full or funds run out.
        /// </summary>
        public bool Permanent { get; init; }
    }

    /// <summary>
    /// Sale prices, keyed by item record and quality requirement.
    /// </summary>
    readonly Dictionary<SalePriceKey, int> _prices = [];

    /// <summary>
    /// Outstanding buy orders, keyed by item record and quality requirement.
    /// </summary>
    readonly Dictionary<BuyOrderKey, BuyOrder> _orders = [];

    /// <summary>
    /// Sale prices by item record id and quality requirement, for market summaries.
    /// </summary>
    internal IReadOnlyDictionary<SalePriceKey, int> Prices => _prices;

    /// <summary>
    /// Outstanding buy orders by item record and quality requirement, for market summaries.
    /// </summary>
    internal IReadOnlyDictionary<BuyOrderKey, BuyOrder> Orders => _orders;

    /// <summary>
    /// Sets or clears the default (any-quality) unit sale price for <paramref name="record"/>.
    /// </summary>
    internal void SetPrice(string record, int price) => SetPrice(record, FcsRecordType.Item, price, ShopQuality.Any, false);

    /// <summary>
    /// Sets or clears the unit sale price for <paramref name="record"/> with an optional quality tier requirement.
    /// </summary>
    internal void SetPrice(string record, FcsRecordType type, int price, sbyte qualityGrade = ShopQuality.Any, bool exactQuality = false)
    {
        sbyte grade = ShopQuality.NormalizeGrade(type, qualityGrade);
        bool exact = ShopQuality.NormalizeExact(grade, exactQuality);
        var key = new SalePriceKey(record, grade, exact);
        if (price <= 0) _prices.Remove(key);
        else _prices[key] = price;
    }

    /// <summary>
    /// Sets or clears the unit sale price for the item <paramref name="record"/> with an optional quality tier requirement.
    /// </summary>
    internal void SetPrice(GameRecord record, int price, sbyte qualityGrade, bool exactQuality) =>
        SetPrice(record.StringId, record.Type, price, qualityGrade, exactQuality);

    /// <summary>
    /// Resolves the unit sale price for <paramref name="item"/>: exact quality (or max grade) wins, then highest matching minimum grade, then the
    /// any-quality fallback.
    /// </summary>
    internal bool TryGetSalePrice(ItemInstance item, out int price) => TryGetSalePrice(item, out _, out price);

    /// <summary>
    /// Resolves the unit sale price and matching <see cref="SalePriceKey"/> for <paramref name="item"/>: exact quality (or max grade) wins, then
    /// highest matching minimum grade, then the any-quality fallback.
    /// </summary>
    internal bool TryGetSalePrice(ItemInstance item, out SalePriceKey matchedKey, out int price)
    {
        matchedKey = default;
        price = 0;
        bool hasQuality = ShopQuality.HasQuality(item.Type);
        int itemGrade = hasQuality ? ShopQuality.GradeOf(item.Type, item.GearLevel) : ShopQuality.Any;
        int bestTier = 0;
        int bestGrade = ShopQuality.Any;

        foreach (var (key, value) in _prices)
        {
            if (key.Record != item.Record || value <= 0) continue;

            int tier;
            if (key.QualityGrade < 0)
            {
                tier = 1;
            }
            else if (!hasQuality || itemGrade < 0)
            {
                continue;
            }
            else if (key.ExactQuality || key.QualityGrade >= ShopQuality.MaxGrade)
            {
                if (itemGrade != key.QualityGrade) continue;

                tier = 3;
            }
            else
            {
                if (itemGrade < key.QualityGrade) continue;

                tier = 2;
            }

            if (tier > bestTier || (tier == bestTier && key.QualityGrade > bestGrade))
            {
                bestTier = tier;
                bestGrade = key.QualityGrade;
                matchedKey = key;
                price = value;
            }
        }

        return bestTier > 0;
    }

    /// <summary>
    /// Sets or clears a buy order for <paramref name="record"/> with an optional quality tier requirement.
    /// </summary>
    internal void SetOrder(string record, FcsRecordType type, int price, int count, string name, sbyte qualityGrade = ShopQuality.Any,
        bool exactQuality = false, long lastActiveUtc = 0, bool permanent = false)
    {
        sbyte grade = ShopQuality.NormalizeGrade(type, qualityGrade);
        bool exact = ShopQuality.NormalizeExact(grade, exactQuality);
        var key = new BuyOrderKey(record, grade, exact);
        if (price <= 0 || (!permanent && count <= 0)) _orders.Remove(key);
        else _orders[key] = new(price, permanent ? 1 : count, name, type) { LastActiveUtc = lastActiveUtc, Permanent = permanent };
    }

    /// <summary>
    /// Sets or clears a buy order for the item <paramref name="record"/>, shown under the record's name.
    /// </summary>
    internal void SetOrder(GameRecord record, int price, int count, sbyte qualityGrade, bool exactQuality, long lastActiveUtc = 0,
        bool permanent = false) =>
        SetOrder(record.StringId, record.Type, price, count, record.Name.Length > 0 ? record.Name : record.StringId, qualityGrade, exactQuality,
            lastActiveUtc, permanent);

    /// <summary>
    /// Whether <paramref name="bid"/> has been inactive for at least <paramref name="expiryDays"/> real days. Legacy orders with no timestamp
    /// (<see cref="BuyOrder.LastActiveUtc"/> &lt;= 0) are never expired until stamped.
    /// </summary>
    internal static bool IsExpired(BuyOrder bid, long now, float expiryDays) =>
        expiryDays > 0 && now > 0 && bid.LastActiveUtc > 0 && now - bid.LastActiveUtc >= (long)(expiryDays * TimeSpan.SecondsPerDay);

    /// <summary>
    /// Caps <paramref name="count"/> to the whole units <paramref name="owner"/> can afford at <paramref name="price"/> cats each.
    /// </summary>
    internal static int CapToFunds(int count, int price, PlayerFaction owner)
    {
        if (price <= 0 || count <= 0 || owner.Money < price) return 0;

        long affordable = owner.Money / price;
        return affordable >= count ? count : (int)affordable;
    }

    /// <summary>
    /// The advertised or fillable unit count for <paramref name="bid"/>, capped to affordable units when <paramref name="hideUnfunded"/> is on.
    /// </summary>
    internal static int EffectiveOrderCount(BuyOrder bid, PlayerFaction owner, bool hideUnfunded)
    {
        if (bid.Price <= 0 || (!bid.Permanent && bid.Count <= 0)) return 0;

        int wanted = bid.Permanent ? int.MaxValue : bid.Count;
        return hideUnfunded ? CapToFunds(wanted, bid.Price, owner) : wanted;
    }

    /// <summary>
    /// Whether the counter or any linked shop-stock storage that accepts <paramref name="record"/> has room for at least one unit.
    /// </summary>
    internal static bool HasSpaceFor(GameDatabase? db, List<(Inventory Grid, Production.Machine? Storage)> stocks, string record, FcsRecordType type)
    {
        var rec = db?.Find(record);
        var info = rec is not null ? ItemInfo.From(rec) : null;
        var probe = new ItemInstance
        {
            Record = record,
            Name = info?.Name ?? record,
            Type = type,
            Width = info?.Width ?? 1,
            Height = info?.Height ?? 1,
            StackLimit = info?.StackLimit ?? 1,
            Section = "main",
        };
        foreach (var (grid, storage) in stocks)
        {
            if (storage is not null && !storage.Data.Accepts(record, type)) continue;
            if (grid.HasRoomIn("main", probe)) return true;
        }

        return false;
    }

    /// <summary>
    /// Stamps legacy orders with <paramref name="now"/> and removes buy orders inactive for <paramref name="expiryDays"/> real days. Physical goods,
    /// sale prices and faction funds are never touched. Returns true when at least one order expired and was removed.
    /// </summary>
    internal bool MaintainOrders(BuildSite site, long now, float expiryDays)
    {
        if (_orders.Count == 0 || expiryDays <= 0 || now <= 0) return false;

        bool touched = false;
        bool removed = false;
        List<BuyOrderKey>? expired = null;
        List<(BuyOrderKey Key, BuyOrder Order)>? stamped = null;

        foreach (var (key, bid) in _orders)
        {
            if (bid.LastActiveUtc <= 0)
            {
                (stamped ??= []).Add((key, bid with { LastActiveUtc = now }));
                touched = true;
            }
            else if (IsExpired(bid, now, expiryDays))
            {
                (expired ??= []).Add(key);
                touched = true;
                removed = true;
            }
        }

        if (stamped is not null)
        {
            foreach (var (key, order) in stamped) _orders[key] = order;
        }

        if (expired is not null)
        {
            foreach (var key in expired) _orders.Remove(key);
        }

        if (touched) SaveOrderTimes(site);
        return removed;
    }

    /// <summary>
    /// Writes persisted buy-order activity timestamps to <paramref name="site"/> (or clears the key when none are stamped).
    /// </summary>
    internal void SaveOrderTimes(BuildSite site)
    {
        bool any = false;
        foreach (var bid in _orders.Values)
        {
            if (bid.LastActiveUtc > 0)
            {
                any = true;
                break;
            }
        }

        if (!any)
        {
            site.ShopOrderTimes = null;
            return;
        }

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartArray();
            foreach (var (key, bid) in _orders)
            {
                if (bid.LastActiveUtc <= 0) continue;

                writer.WriteStartArray();
                writer.WriteStringValue(key.Record);
                writer.WriteNumberValue(key.QualityGrade);
                writer.WriteBooleanValue(key.ExactQuality);
                writer.WriteNumberValue(bid.LastActiveUtc);
                writer.WriteEndArray();
            }

            writer.WriteEndArray();
        }

        site.ShopOrderTimes = Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>
    /// Reads saved buy-order activity timestamps from <paramref name="json"/>; malformed or missing data yields an empty dictionary.
    /// </summary>
    static Dictionary<BuyOrderKey, long> LoadOrderTimes(string? json)
    {
        var times = new Dictionary<BuyOrderKey, long>();
        if (string.IsNullOrEmpty(json)) return times;

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return times;

            foreach (var entry in doc.RootElement.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Array || entry.GetArrayLength() != 4) continue;
                if (entry[0].ValueKind != JsonValueKind.String) continue;
                if (entry[1].ValueKind != JsonValueKind.Number || entry[3].ValueKind != JsonValueKind.Number) continue;
                if (entry[2].ValueKind is not (JsonValueKind.True or JsonValueKind.False)) continue;

                string? record = entry[0].GetString();
                long utc = entry[3].GetInt64();
                if (string.IsNullOrEmpty(record) || utc <= 0) continue;

                var key = new BuyOrderKey(record, entry[1].GetSByte(), entry[2].GetBoolean());
                times[key] = utc;
            }
        }
        catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException or OverflowException)
        {
            return [];
        }

        return times;
    }

    /// <summary>
    /// Whether the counter is closed with townsfolk sales off, no price and no buy order: nothing to save.
    /// </summary>
    internal bool IsBlank => !Enabled && !SellToTownsfolk && _prices.Count == 0 && _orders.Count == 0;

    /// <summary>
    /// The counter's terms for the save, as the counter <paramref name="site"/> of the faction <paramref name="ownerId"/>; a filled buy order is
    /// left out.
    /// </summary>
    internal SavedShopCounter Save(string site, string ownerId) => new(site, ownerId, Enabled,
        [.. _prices.Select(static p => new SavedShopPrice(p.Key.Record, p.Value) { Grade = p.Key.QualityGrade, Exact = p.Key.ExactQuality })],
        [.. _orders.Where(static o => o.Value.Permanent || o.Value.Count > 0)
            .Select(static o => new SavedShopOrder(o.Key.Record, o.Value.Price, o.Value.Permanent ? 1 : o.Value.Count, o.Key.QualityGrade,
                o.Key.ExactQuality)
            {
                Permanent = o.Value.Permanent,
            })])
    {
        SellToTownsfolk = SellToTownsfolk,
    };

    /// <summary>
    /// The counter of <paramref name="faction"/> with the terms <paramref name="saved"/> holds, less those of items the data lacks, and any
    /// persisted buy-order activity timestamps from <paramref name="orderTimes"/>.
    /// </summary>
    internal static Counter Load(PlayerFaction faction, PopulationData data, SavedShopCounter saved, string? orderTimes = null)
    {
        var counter = new Counter(faction) { Enabled = saved.Open, SellToTownsfolk = saved.SellToTownsfolk };
        foreach (var price in saved.Prices)
        {
            if (data.Db.Find(price.Item) is { } record) counter.SetPrice(record, price.Price, price.Grade, price.Exact);
        }

        var times = LoadOrderTimes(orderTimes);
        foreach (var order in saved.Orders)
        {
            if (data.Db.Find(order.Item) is not { } record) continue;

            sbyte grade = ShopQuality.NormalizeGrade(record.Type, order.Grade);
            bool exact = ShopQuality.NormalizeExact(grade, order.Exact);
            long utc = times.GetValueOrDefault(new BuyOrderKey(record.StringId, grade, exact));
            counter.SetOrder(record, order.Price, order.Count, grade, exact, utc, order.Permanent);
        }

        return counter;
    }

    /// <summary>
    /// Formats a sale price with its optional quality filter label.
    /// </summary>
    static string FormatPriceDetail(int price, FcsRecordType type, sbyte grade, bool exact)
    {
        string text = "c." + price;
        string quality = ShopQuality.FilterLabel(type, grade, exact);
        return quality.Length > 0 ? text + " · " + quality : text;
    }

    /// <summary>
    /// Summarizes all active sale prices configured for <paramref name="record"/> on the owner's item row.
    /// </summary>
    string SummarizeItemPrices(string record, FcsRecordType type)
    {
        int count = 0;
        SalePriceKey onlyKey = default;
        int onlyPrice = 0;
        foreach (var (key, value) in _prices)
        {
            if (key.Record != record || value <= 0) continue;

            count++;
            onlyKey = key;
            onlyPrice = value;
        }

        if (count == 0) return "";
        if (count == 1) return FormatPriceDetail(onlyPrice, type, onlyKey.QualityGrade, onlyKey.ExactQuality);

        return Loc.Tr("{1} prices", count);
    }

    /// <summary>
    /// Formats a buy order's price, quantity, optional permanent/storage-full status, and optional quality filter label.
    /// </summary>
    static string FormatOrderDetail(int price, int count, FcsRecordType type, sbyte grade, bool exact, bool permanent = false,
        bool storageFull = false)
    {
        string text = permanent
            ? count < int.MaxValue
                ? "c." + price + " · " + Loc.Tr("Permanent") + " (" + Loc.Tr("x{1}", count) + ")"
                : "c." + price + " · " + Loc.Tr("Permanent")
            : "c." + price + " x " + count;
        string quality = ShopQuality.FilterLabel(type, grade, exact);
        if (quality.Length > 0) text += " · " + quality;
        if (storageFull) text += " · " + Loc.Tr("storage full");

        return text;
    }

    /// <summary>
    /// Finds the highest-paying active buy order on this counter that <paramref name="item"/> satisfies and that has storage space when permanent.
    /// </summary>
    bool TryMatchOrder(ItemInstance item, GameDatabase? db, List<(Inventory Grid, Production.Machine? Storage)> stocks, long now, float expiryDays,
        bool hideUnfunded, out BuyOrderKey bestKey, out BuyOrder bestBid, out int effectiveCount)
    {
        bestKey = default;
        bestBid = default;
        effectiveCount = 0;
        bool found = false;

        foreach (var (key, bid) in _orders)
        {
            if (key.Record != item.Record || IsExpired(bid, now, expiryDays)) continue;

            int count = EffectiveOrderCount(bid, owner, hideUnfunded);
            if (count <= 0) continue;
            if (bid.Permanent && !HasSpaceFor(db, stocks, key.Record, bid.Type)) continue;
            if (!ShopQuality.Matches(item, key.QualityGrade, key.ExactQuality)) continue;
            if (found && bid.Price <= bestBid.Price) continue;

            found = true;
            bestKey = key;
            bestBid = bid;
            effectiveCount = count;
        }

        return found;
    }

    /// <summary>
    /// Unequipped goods; a bag only while it is empty (<see cref="InventoryCommands.FitsInBag"/>), as in a trader's window.
    /// </summary>
    internal static IEnumerable<ItemInstance> Goods(Inventory bag) =>
        bag.Items.Where(i => i.Section == "main" && InventoryCommands.FitsInBag(i) && i.Quantity > 0);

    /// <summary>
    /// What a character can put on a counter: the <see cref="Goods"/> of its inventory, then those in its worn backpack.
    /// </summary>
    internal static IEnumerable<ItemInstance> CarriedGoods(Inventory bag)
    {
        var pack = bag.Backpack?.Contents?.Items ?? [];

        return Goods(bag).Concat(pack.Where(i => InventoryCommands.FitsInBag(i) && i.Quantity > 0 && !i.LockedOn && !i.Death));
    }

    /// <summary>
    /// Single unit without a previous merchant's receipt.
    /// </summary>
    internal static ItemInstance Unit(ItemInstance item)
    {
        var unit = item.Copy();
        unit.Quantity = 1;
        unit.Buyback = null;
        return unit;
    }

    /// <summary>
    /// Outstanding buy orders visible even without matching goods. Permanent orders whose storage is full are paused until room frees up.
    /// </summary>
    internal IReadOnlyList<ExchangeTerm> Summary(GameDatabase? db, List<(Inventory Grid, Production.Machine? Storage)> stocks,
        bool hideUnfunded = false, long now = 0, float expiryDays = 0)
    {
        if (!Enabled || Suspended) return [];

        var terms = new List<ExchangeTerm>();
        var activeOrders = _orders
            .Where(pair => !IsExpired(pair.Value, now, expiryDays))
            .Where(pair => !pair.Value.Permanent || HasSpaceFor(db, stocks, pair.Key.Record, pair.Value.Type))
            .Select(pair => (pair.Key, Bid: pair.Value, Count: EffectiveOrderCount(pair.Value, owner, hideUnfunded)))
            .Where(entry => entry.Count > 0)
            .OrderBy(entry => entry.Bid.Name, StringComparer.OrdinalIgnoreCase)
            .ThenByDescending(entry => entry.Key.QualityGrade)
            .ThenByDescending(entry => entry.Key.ExactQuality)
            .ThenByDescending(entry => entry.Bid.Price)
            .ThenBy(entry => entry.Key.Record, StringComparer.Ordinal);
        foreach (var (key, bid, count) in activeOrders)
        {
            terms.Add(new ExchangeTerm(ExchangeRowKind.ShopBuyOrder, bid.Name,
                FormatOrderDetail(bid.Price, count, bid.Type, key.QualityGrade, key.ExactQuality, bid.Permanent))
            {
                Record = key.Record,
                QualityGrade = key.QualityGrade,
            });
        }

        return terms;
    }

    /// <summary>
    /// Lists orders for the owner and matching trades for customers.
    /// </summary>
    internal void Options(World world, PlayerSeat seat, BuildSite site, List<(Inventory Grid, Production.Machine? Storage)> stocks,
        Action<ExchangeRowKind, string, string, Action<ExchangeCommand>, string, string, int, sbyte, InventoryItemView?, int> add)
    {
        var bags = seat.Selection.Where(id => Clans.Movable(world.Characters, seat, id))
            .Select(id => world.Characters.Cold(id.Slot)!.Inventory)
            .OfType<Inventory>();
        var stockCounts = CountByRecord(stocks);
        var data = world.SystemOf<PopulationSystem>()?.Data;
        var market = world.SystemOf<TradeSystem>()?.Market(world);
        var rules = world.Settings.Server;
        bool hideUnfunded = rules?.HideUnfundedBuyOrders == true;
        float expiryDays = rules?.MarketOrderExpiryDays ?? 0;
        long now = rules is not null ? DateTimeOffset.UtcNow.ToUnixTimeSeconds() : 0;

        if (seat.Faction == owner)
        {
            add(ExchangeRowKind.ShopToggle, Loc.Tr("Trade"), Enabled ? Loc.Tr("On") : Loc.Tr("Off"), _ => Enabled = !Enabled, "", "", 0,
                ShopQuality.Any, null, 0);
            add(ExchangeRowKind.ShopTownsfolkToggle, Loc.Tr("Sell to townsfolk"), SellToTownsfolk ? Loc.Tr("On") : Loc.Tr("Off"),
                _ => SellToTownsfolk = !SellToTownsfolk, "", "", 0, ShopQuality.Any, null, 0);

            var stockGradeCounts = CountByRecordGrade(stocks);
            var localItems = stocks
                .SelectMany(s => Goods(s.Grid))
                .Concat(bags.SelectMany(CarriedGoods))
                .DistinctBy(ItemRecordGrade)
                .OrderBy(item => item.ShownName(), StringComparer.OrdinalIgnoreCase)
                .ThenByDescending(item => ShopQuality.GradeOf(item.Type, item.GearLevel))
                .ThenBy(item => item.Record, StringComparer.Ordinal);
            foreach (var item in localItems)
            {
                string key = item.Record;
                var itemType = item.Type;
                string itemName = item.ShownName();
                string label = ShopQuality.LabelWithGrade(item);
                sbyte grade = (sbyte)ShopQuality.GradeOf(itemType, item.GearLevel);
                int inStock = stockGradeCounts.GetValueOrDefault((key, grade));
                int defaultPrice = market?.UnitValue(item) ?? 0;
                string sellDetail = SummarizeItemPrices(key, itemType);
                var itemView = Offer.ItemView(world, data, item, inStock > 0 ? inStock : item.Quantity, owner.Index);
                add(ExchangeRowKind.ShopSellPrice, label, Loc.Tr("Sell"),
                    c => SetPrice(key, itemType, c.Price, c.QualityGrade, c.ExactQuality), sellDetail, key, inStock, grade, itemView,
                    defaultPrice);
                add(ExchangeRowKind.ShopBuyOrder, label, Loc.Tr("Buy order"), c =>
                {
                    long stamp = world.Settings.Server is not null ? DateTimeOffset.UtcNow.ToUnixTimeSeconds() : 0;
                    SetOrder(key, itemType, c.Price, c.Count, itemName, c.QualityGrade, c.ExactQuality, stamp, c.Permanent);
                    SaveOrderTimes(site);
                }, "", key, inStock, grade, itemView, defaultPrice);
            }

            var priceCounts = CountByPriceKey(stocks);
            var activePrices = _prices
                .Where(pair => pair.Value > 0)
                .Select(pair =>
                {
                    var record = data?.Db.Find(pair.Key.Record);
                    return (
                        Key: pair.Key,
                        Price: pair.Value,
                        Name: record?.Name ?? pair.Key.Record,
                        Type: record?.Type ?? FcsRecordType.Item
                    );
                })
                .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                .ThenByDescending(entry => entry.Key.QualityGrade)
                .ThenByDescending(entry => entry.Key.ExactQuality)
                .ThenByDescending(entry => entry.Price)
                .ThenBy(entry => entry.Key.Record, StringComparer.Ordinal);
            foreach (var entry in activePrices)
            {
                var captured = entry.Key;
                string detail = FormatPriceDetail(entry.Price, entry.Type, captured.QualityGrade, captured.ExactQuality);
                int matchingStock = priceCounts.GetValueOrDefault(captured);
                add(ExchangeRowKind.ShopRemovePrice, entry.Name, Loc.Tr("Clear"), _ => _prices.Remove(captured), detail, captured.Record,
                    matchingStock, captured.QualityGrade, null, 0);
            }

            var activeOrders = _orders
                .Where(pair => (pair.Value.Permanent || pair.Value.Count > 0) && pair.Value.Price > 0 && !IsExpired(pair.Value, now, expiryDays))
                .OrderBy(pair => pair.Value.Name, StringComparer.OrdinalIgnoreCase)
                .ThenByDescending(pair => pair.Key.QualityGrade)
                .ThenByDescending(pair => pair.Key.ExactQuality)
                .ThenByDescending(pair => pair.Value.Price)
                .ThenBy(pair => pair.Key.Record, StringComparer.Ordinal);
            foreach (var (orderKey, bid) in activeOrders)
            {
                var captured = orderKey;
                bool storageFull = bid.Permanent && !HasSpaceFor(data?.Db, stocks, captured.Record, bid.Type);
                int displayCount = bid.Permanent ? int.MaxValue : bid.Count;
                string detail = FormatOrderDetail(bid.Price, displayCount, bid.Type, captured.QualityGrade, captured.ExactQuality, bid.Permanent,
                    storageFull);
                add(ExchangeRowKind.ShopRemoveOrder, bid.Name, Loc.Tr("Remove"), _ =>
                {
                    _orders.Remove(captured);
                    SaveOrderTimes(site);
                }, detail, captured.Record, stockCounts.GetValueOrDefault(captured.Record), captured.QualityGrade, null, 0);
            }

            return;
        }

        if (!Enabled || Suspended || Exchange.IsAbandoned(world, owner, now)) return;

        var forSale = new List<(Inventory Source, ItemInstance Item, SalePriceKey PriceKey, int Price, sbyte Grade, string Name)>();
        foreach (var (source, _) in stocks)
        {
            foreach (var item in Goods(source))
            {
                if (!TryGetSalePrice(item, out var priceKey, out int price)) continue;

                sbyte grade = (sbyte)ShopQuality.GradeOf(item.Type, item.GearLevel);
                forSale.Add((source, item, priceKey, price, grade, item.ShownName()));
            }
        }

        foreach (var entry in forSale
            .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ThenByDescending(e => e.Grade)
            .ThenByDescending(e => e.Price)
            .ThenBy(e => e.Item.Record, StringComparer.Ordinal))
        {
            var capturedSource = entry.Source;
            var capturedItem = entry.Item;
            var capturedPriceKey = entry.PriceKey;
            int capturedPrice = entry.Price;
            string detail = capturedItem.Quantity > 1
                ? "c." + capturedPrice + " (" + Loc.Tr("x{1}", capturedItem.Quantity) + ")"
                : "c." + capturedPrice;
            add(ExchangeRowKind.ShopBuy, ShopQuality.LabelWithGrade(capturedItem), Loc.Tr("Buy"),
                c => Fill(world, seat, site, stocks, capturedSource, capturedItem, default, capturedPriceKey, capturedPrice, true,
                    Math.Max(1, c.Count)),
                detail, capturedItem.Record, stockCounts.GetValueOrDefault(capturedItem.Record), entry.Grade,
                Offer.ItemView(world, data, capturedItem, capturedItem.Quantity, owner.Index), 0);
        }

        var sellable = new List<(ItemInstance Item, BuyOrderKey OrderKey, BuyOrder Bid, int EffectiveCount, sbyte Grade, string Name)>();
        foreach (var item in bags.SelectMany(CarriedGoods))
        {
            if (!TryMatchOrder(item, data?.Db, stocks, now, expiryDays, hideUnfunded, out var orderKey, out var bid, out int effectiveCount))
                continue;

            sbyte grade = (sbyte)ShopQuality.GradeOf(item.Type, item.GearLevel);
            sellable.Add((item, orderKey, bid, effectiveCount, grade, item.ShownName()));
        }

        foreach (var entry in sellable
            .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ThenByDescending(e => e.Grade)
            .ThenByDescending(e => e.Bid.Price)
            .ThenBy(e => e.Item.Record, StringComparer.Ordinal))
        {
            var capturedItem = entry.Item;
            var capturedKey = entry.OrderKey;
            var capturedBid = entry.Bid;
            string detail = FormatOrderDetail(capturedBid.Price, entry.EffectiveCount, capturedBid.Type, capturedKey.QualityGrade,
                capturedKey.ExactQuality, capturedBid.Permanent);
            add(ExchangeRowKind.ShopSell, ShopQuality.LabelWithGrade(capturedItem), Loc.Tr("Sell"),
                c => Fill(world, seat, site, stocks, stocks[0].Grid, capturedItem, capturedKey, default, capturedBid.Price, false,
                    Math.Max(1, c.Count)),
                detail, capturedItem.Record, entry.EffectiveCount, entry.Grade,
                Offer.ItemView(world, data, capturedItem, capturedItem.Quantity, seat.Faction.Index), 0);
        }
    }

    /// <summary>
    /// Counts stocked units across <paramref name="stocks"/> grouped by the active <see cref="SalePriceKey"/> that
    /// <see cref="TryGetSalePrice(ItemInstance, out SalePriceKey, out int)"/> resolves for each item.
    /// </summary>
    Dictionary<SalePriceKey, int> CountByPriceKey(IEnumerable<(Inventory Grid, Production.Machine? Storage)> stocks)
    {
        var counts = new Dictionary<SalePriceKey, int>();
        foreach (var (grid, _) in stocks)
        {
            foreach (var item in Goods(grid))
            {
                if (!TryGetSalePrice(item, out var matchedKey, out _)) continue;

                counts[matchedKey] = counts.GetValueOrDefault(matchedKey) + item.Quantity;
            }
        }

        return counts;
    }

    /// <summary>
    /// Key pairing an item record id with its <see cref="ShopQuality.GradeOf"/> tier (<see cref="ShopQuality.Any"/> for non-graded items).
    /// </summary>
    static (string Record, sbyte Grade) ItemRecordGrade(ItemInstance item) =>
        (item.Record, (sbyte)ShopQuality.GradeOf(item.Type, item.GearLevel));

    /// <summary>
    /// Counts stocked units across <paramref name="stocks"/> grouped by item record id and quality tier.
    /// </summary>
    static Dictionary<(string Record, sbyte Grade), int> CountByRecordGrade(IEnumerable<(Inventory Grid, Production.Machine? Storage)> stocks)
    {
        var counts = new Dictionary<(string Record, sbyte Grade), int>();
        foreach (var (grid, _) in stocks)
        {
            foreach (var item in Goods(grid))
            {
                var key = ItemRecordGrade(item);
                counts[key] = counts.GetValueOrDefault(key) + item.Quantity;
            }
        }

        return counts;
    }

    /// <summary>
    /// Counts stocked units across <paramref name="stocks"/> grouped by item record id.
    /// </summary>
    internal static Dictionary<string, int> CountByRecord(IEnumerable<(Inventory Grid, Production.Machine? Storage)> stocks)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (grid, _) in stocks)
            foreach (var item in Goods(grid)) counts[item.Record] = counts.GetValueOrDefault(item.Record) + item.Quantity;

        return counts;
    }

    /// <summary>
    /// Counts stocked units in <paramref name="stock"/> grouped by item record id.
    /// </summary>
    internal static Dictionary<string, int> CountByRecord(Inventory stock)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var item in Goods(stock)) counts[item.Record] = counts.GetValueOrDefault(item.Record) + item.Quantity;

        return counts;
    }

    /// <summary>
    /// Trades up to <paramref name="requested"/> units at the quoted price while still in reach, funded, stocked, and (for buy orders) matching the
    /// quality requirement; if no unit can be traded, tells the customer's faction why (<see cref="Terms"/>, <see cref="Hand"/>).
    /// </summary>
    void Fill(World world, PlayerSeat seat, BuildSite site, List<(Inventory Grid, Production.Machine? Storage)> stocks, Inventory stock,
        ItemInstance item, BuyOrderKey orderKey, SalePriceKey priceKey, int price, bool buy, int requested = 1)
    {
        var payer = buy ? seat.Faction : owner;
        var seller = buy ? owner : seat.Faction;
        long now = world.Settings.Server is not null ? DateTimeOffset.UtcNow.ToUnixTimeSeconds() : 0;
        int limit = Math.Clamp(requested, 1, 10_000);
        string record = item.Record;
        sbyte targetGrade = (sbyte)ShopQuality.GradeOf(item.Type, item.GearLevel);
        var currentStock = stock;
        var currentItem = item;
        int traded = 0;
        long totalPrice = 0;

        for (int step = 0; step < limit; step++)
        {
            if (step > 0 && !TryNextTradeItem(world, seat, site, stocks, record, targetGrade, orderKey, priceKey, price, buy, ref currentStock,
                ref currentItem))
                break;

            if (Terms(world, currentItem, orderKey, priceKey, price, buy, payer, seller, now, out var bid) is { } refused)
            {
                if (traded == 0) world.Post(seat.Faction, refused);
                break;
            }

            if (Hand(world, seat, site, stocks, currentStock, currentItem, buy) is { } unhanded)
            {
                if (traded == 0) world.Post(seat.Faction, unhanded);
                break;
            }

            payer.Money -= price;
            totalPrice += price;
            traded++;

            if (!buy)
            {
                if (bid.Permanent)
                {
                    _orders[orderKey] = bid with { LastActiveUtc = now };
                }
                else
                {
                    int left = bid.Count - 1;
                    if (left > 0) _orders[orderKey] = bid with { Count = left, LastActiveUtc = now };
                    else _orders.Remove(orderKey);
                }
            }
        }

        if (traded <= 0) return;

        world.Players.Upkeep.Accounts.SettleSale(world, site, seller, totalPrice);
        if (!buy) SaveOrderTimes(site);

        if (totalPrice > 0)
        {
            world.Economy?.Record(world, new EconomyEvent(world.Tick, EconomyFlowKind.Transfer, EconomySource.PlayerShopCounter,
                TradeChannel.PlayerToPlayer, totalPrice, traded, payer.Index, seller.Index, record));
        }
    }

    /// <summary>
    /// Advances <paramref name="currentStock"/> and <paramref name="currentItem"/> to the next matching unit during a bulk trade.
    /// </summary>
    bool TryNextTradeItem(World world, PlayerSeat seat, BuildSite site, List<(Inventory Grid, Production.Machine? Storage)> stocks, string record,
        sbyte targetGrade, BuyOrderKey orderKey, SalePriceKey priceKey, int price, bool buy, ref Inventory currentStock,
        ref ItemInstance currentItem)
    {
        if (buy)
        {
            if (Goods(currentStock).Contains(currentItem)) return true;

            foreach (var (grid, _) in stocks)
            {
                foreach (var candidate in Goods(grid))
                {
                    if (candidate.Record != record) continue;
                    if ((sbyte)ShopQuality.GradeOf(candidate.Type, candidate.GearLevel) != targetGrade) continue;
                    if (!TryGetSalePrice(candidate, out var key, out int p) || key != priceKey || p != price) continue;

                    currentStock = grid;
                    currentItem = candidate;
                    return true;
                }
            }

            return false;
        }

        var production = world.SystemOf<Production.ProductionSystem>();
        foreach (var id in seat.Selection.Where(id => Clans.Movable(world.Characters, seat, id)))
        {
            var cold = world.Characters.Cold(id.Slot);
            if (InventoryCommands.MainClosed(cold) || cold?.Inventory is not { } bag) continue;
            if (production?.InTradingReach(site, world.Characters.Next[id.Slot].Position) != true) continue;
            if (CarriedGoods(bag).Contains(currentItem)) return true;

            foreach (var candidate in CarriedGoods(bag))
            {
                if (candidate.Record != record) continue;
                if (!ShopQuality.Matches(candidate, orderKey.QualityGrade, orderKey.ExactQuality)) continue;

                currentItem = candidate;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Why the counter's terms refuse a trade now: the shop closed or suspended, the price or buy order changed or expired since the menu was built
    /// (or the item no longer meets the order's quality), or the payer short of cats; null when they stand. <paramref name="bid"/> is the buy order
    /// a sale fills.
    /// </summary>
    string? Terms(World world, ItemInstance item, BuyOrderKey orderKey, SalePriceKey priceKey, int price, bool buy, PlayerFaction payer,
        PlayerFaction seller, long now, out BuyOrder bid)
    {
        bid = default;
        if (!Enabled || Suspended || Exchange.IsAbandoned(world, owner, now)) return Loc.Tr("This shop is closed.");

        float expiryDays = world.Settings.Server?.MarketOrderExpiryDays ?? 0;
        bool changed = buy
            ? !TryGetSalePrice(item, out var nowKey, out int nowPrice) || nowKey != priceKey || nowPrice != price
            : !_orders.TryGetValue(orderKey, out bid) || bid.Price != price || (!bid.Permanent && bid.Count <= 0)
                || IsExpired(bid, now, expiryDays)
                || !ShopQuality.Matches(item, orderKey.QualityGrade, orderKey.ExactQuality);
        if (changed) return Loc.Tr("The offer is no longer open.");

        // the base game's own lines, as the trade window posts them (HeldItems), translated by its catalog
        if (payer.Money < price) return buy ? "You can't afford that." : "The shopkeeper can't afford that.";
        if (seller.Money > long.MaxValue - price) return Loc.Tr("The offer is no longer open.");

        return null;
    }

    /// <summary>
    /// Moves one unit between the shop and the first of the customer's selected characters with an open inventory in reach of the counter that
    /// holds it (selling) or has room for it (buying); null when moved, else why not: no such character selected, none in reach, no room, or the
    /// unit gone (the counter sold out of it, or no one in reach holds it any more). The reach is that of an item moved by hand in or out of
    /// another faction's building (<see cref="Production.ProductionSystem.InTradingReach"/>): a counter's ends lie 17 from its middle, so a
    /// reach of 20 from the middle refused a customer standing against an end (#3374).
    /// </summary>
    string? Hand(World world, PlayerSeat seat, BuildSite site, List<(Inventory Grid, Production.Machine? Storage)> stocks, Inventory stock,
        ItemInstance item, bool buy)
    {
        bool any = false, near = false, full = false;
        var production = world.SystemOf<Production.ProductionSystem>();
        foreach (var id in seat.Selection.Where(id => Clans.Movable(world.Characters, seat, id)))
        {
            var cold = world.Characters.Cold(id.Slot);
            if (InventoryCommands.MainClosed(cold) || cold?.Inventory is not { } bag) continue;

            any = true;
            if (production?.InTradingReach(site, world.Characters.Next[id.Slot].Position) != true) continue;

            near = true;
            var source = buy ? stock : bag;
            if (!(buy ? Goods(stock) : CarriedGoods(bag)).Contains(item)) continue;

            bool worn = false;
            if (buy)
            {
                if (!InventoryCommands.AddOrEquip(bag, Unit(item), cold, out worn))
                {
                    full = true;
                    continue;
                }
            }
            else if (!PlaceIntoShop(stocks, item))
            {
                full = true;
                continue;
            }

            source.RemoveOne(item);
            if (worn && world.SystemOf<PopulationSystem>()?.Data is { } data)
                CharacterRefresh.Refresh(data, cold, CharacterRefreshKind.Equipment);
            return null;
        }

        if (!any) return Loc.Tr("No character selected");
        if (!near) return Loc.Tr("It is too far away.");
        if (full) return buy ? Loc.Tr("No room to carry {1}.", item.ShownName()) : Loc.Tr("{1} storage is full.", item.ShownName());

        return Loc.Tr("The offer is no longer open.");
    }

    /// <summary>
    /// Places one unit of <paramref name="item"/> into the counter first, then any linked shop-stock storage that accepts it.
    /// </summary>
    static bool PlaceIntoShop(List<(Inventory Grid, Production.Machine? Storage)> stocks, ItemInstance item)
    {
        var unit = Unit(item);
        foreach (var (grid, storage) in stocks)
        {
            if (storage is not null && !Production.ProductionSystem.Keeps(storage, unit)) continue;
            if (grid.Add(unit)) return true;
        }

        return false;
    }
}
