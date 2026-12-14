using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Economy;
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
    /// Required item quality grade for shop buy orders (<see cref="ShopQuality.Any"/> for any quality, or <c>0..5</c>).
    /// </summary>
    public sbyte QualityGrade { get; init; } = ShopQuality.Any;

    /// <summary>
    /// When true and <see cref="QualityGrade"/> is <c>0..4</c>, only items of that exact grade match; otherwise that grade or higher matches.
    /// </summary>
    public bool ExactQuality { get; init; }
}

/// <summary>
/// Sets a sale price or buy order on a player shop counter for any valid item record in the game catalog.
/// </summary>
public sealed record ShopOrderCommand(string Site, string ItemRecord, int Price, int Count, bool BuyOrder) : SimCommand
{
    /// <summary>
    /// Required item quality grade for buy orders (<see cref="ShopQuality.Any"/> for any quality, or <c>0..5</c>).
    /// </summary>
    public sbyte QualityGrade { get; init; } = ShopQuality.Any;

    /// <summary>
    /// When true and <see cref="QualityGrade"/> is <c>0..4</c>, only items of that exact grade match; otherwise that grade or higher matches.
    /// </summary>
    public bool ExactQuality { get; init; }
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
}

/// <summary>
/// Private menus. Each click consumes its revision and checks authority again.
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
    /// Applies a direct catalog <see cref="ShopOrderCommand"/> (buy order or sale price for any valid item record) from the counter's owner.
    /// </summary>
    internal void ApplyOrder(World world, PopulationData data, ShopOrderCommand command)
    {
        if (Disabled || world.Players.SeatOf(command) is not { Faction.Exists: true } seat || world.Players.Factions.Count < 2) return;
        if (command.Price < 0 || command.Count < 0 || string.IsNullOrEmpty(command.Site) || string.IsNullOrEmpty(command.ItemRecord)) return;
        if (world.Buildings.Find(command.Site) is not { } site || PlayerShops.CounterOf(world, site, site.Owner) is null) return;
        if (world.Players.Factions.FirstOrDefault(f => f.Index == site.Owner && f.Exists) is not { } owner || seat.Faction != owner) return;
        if (owner.Roles.Owner != seat.MemberKey && seat.Id != 0) return;
        if (data.Db.Find(command.ItemRecord) is not { } record || !VendorList.IsItemType(record.Type)) return;

        if (!_shops.TryGetValue(site, out var counter) || counter.Owner != owner) _shops[site] = counter = new(owner);

        string shownName = record.Name.Length > 0 ? record.Name : command.ItemRecord;
        if (command.BuyOrder)
            counter.SetOrder(command.ItemRecord, record.Type, command.Price, command.Count, shownName, command.QualityGrade, command.ExactQuality);
        else
            counter.SetPrice(command.ItemRecord, command.Price);

        ShopVersion++;
        if (_open.TryGetValue(seat, out var panel) && panel.View.Shop && panel.View.Site == command.Site) Shop(world, seat, command.Site);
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
        if (world.Players.SeatOf(command) is not { Faction.Exists: true } seat || world.Players.Factions.Count < 2) return;
        if (command.Price < 0 || command.Count < 0 || command.Site is null) return;

        if (command.Revision == 0)
        {
            if (command.Site.Length > 0) Shop(world, seat, command.Site);
            else Start(world, data, seat, command.Other);
            return;
        }

        if (!_open.TryGetValue(seat, out var panel) || panel.View.Revision != command.Revision || !panel.Valid(seat)) return;

        _open.Remove(seat);
        if (command.Row < 0 || command.Row >= panel.Actions.Count) return;

        panel.Actions[command.Row](command);
    }

    /// <summary>
    /// Server-only actions corresponding to the published buttons.
    /// </summary>
    sealed record Panel(Deal? Deal, ExchangeView View, Func<PlayerSeat, bool> Valid, List<Action<ExchangeCommand>> Actions);

    /// <summary>
    /// Opens the same negotiation from either side. An invitation alone cannot reserve the target faction.
    /// </summary>
    void Start(World world, PopulationData data, PlayerSeat seat, int other)
    {
        if (world.Players.Mode != PlayerMode.FreeClans) return;

        var own = seat.Faction;
        var target = world.Players.Factions.FirstOrDefault(f => f.Index == other && f.Exists);
        if (target is null || target == own || !own.Roles.Leads(seat.MemberKey)) return;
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
        foreach (var seat in world.Players.Seats) ShowSeat(world, data, deal, seat);
    }

    /// <summary>
    /// Publish only to eligible leaders.
    /// </summary>
    void ShowSeat(World world, PopulationData data, Deal deal, PlayerSeat seat)
    {
        var faction = seat.Faction;
        if (faction != deal.Left.Owner && faction != deal.Right.Owner) return;
        if (!faction.Roles.Leads(seat.MemberKey)) return;
        if (_deals.TryGetValue(faction, out var busy) && busy != deal) return;
        if (faction != deal.A && _open.TryGetValue(seat, out var existing) && existing.Deal != deal && existing.Valid(seat)) return;

        var mine = deal.Side(faction);
        var other = deal.Other(mine);
        var rows = new List<ExchangeRow>();
        var actions = new List<Action<ExchangeCommand>>();
        void Add(ExchangeRowKind kind, string label, string button, Action<ExchangeCommand> action, string detail = "", string record = "",
            int stock = 0)
        {
            rows.Add(new(kind, label, button, detail) { Record = record, Stock = stock });
            actions.Add(action);
        }

        Add(ExchangeRowKind.Decline, "", Loc.Tr("Decline"), _ => End(deal));
        Add(ExchangeRowKind.SetMoney, "c.", Loc.Tr("Offer"), c => mine.Money = c.Price);
        Add(ExchangeRowKind.Accept, mine.Ready ? "✓" : "", Loc.Tr("Accept"), _ => mine.Ready = !mine.Ready);
        mine.Options(world, seat, Add);

        string title = ClanMembership.FactionLabel(data, other.Owner);
        var view = new ExchangeView(++_revision, title, rows, [.. other.Terms()], false, false, mine.Ready, other.Ready, mine.Money, other.Money);
        bool Valid(PlayerSeat s) => world.Players.Mode == PlayerMode.FreeClans && s.Faction == faction && faction.Roles.Leads(s.MemberKey);
        _open[seat] = new(deal, view, Valid, actions.Select((a, i) => Wrap(a, i)).ToList());

        Action<ExchangeCommand> Wrap(Action<ExchangeCommand> act, int index) => c =>
        {
            if (!ReferenceEquals(_deals.GetValueOrDefault(deal.A), deal)) return;
            if (_deals.TryGetValue(deal.B, out var active) && active != deal)
            {
                End(deal);
                return;
            }

            _deals[faction] = deal;
            if (index == 2) mine.Signer = seat;
            if (index != 2) mine.Ready = other.Ready = false;
            act(c);
            if (index == 0) return;

            if (mine.Ready && other.Ready)
            {
                deal.Settle(world, data);
                End(deal);
            }
            else Show(world, data, deal);
        };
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
    /// Builds a counter menu for its operator or customer.
    /// </summary>
    void Shop(World world, PlayerSeat seat, string id)
    {
        if (_deals.ContainsKey(seat.Faction)) return;
        if (Disabled || world.Buildings.Find(id) is not { } site || PlayerShops.CounterOf(world, site, site.Owner) is not { } stock) return;
        if (world.Players.Factions.FirstOrDefault(f => f.Index == site.Owner && f.Exists) is not { } owner) return;

        if (!_shops.TryGetValue(site, out var counter) || counter.Owner != owner) _shops[site] = counter = new(owner);
        var faction = seat.Faction;
        bool Valid(PlayerSeat s) => !Disabled && s.Faction == faction && site.Owner == owner.Index && world.Buildings.Find(id) == site
            && PlayerShops.CounterOf(world, site, site.Owner) == stock && (owner != faction || owner.Roles.Owner == s.MemberKey);

        if (!Valid(seat)) return;

        var rows = new List<ExchangeRow>();
        var actions = new List<Action<ExchangeCommand>>();
        void Add(ExchangeRowKind kind, string label, string button, Action<ExchangeCommand> action, string detail = "", string record = "",
            int stock = 0, sbyte qualityGrade = ShopQuality.Any)
        {
            rows.Add(new(kind, label, button, detail) { Record = record, Stock = stock, QualityGrade = qualityGrade });
            actions.Add(c =>
            {
                action(c);
                ShopVersion++;
                Shop(world, seat, id);
            });
        }

        Add(ExchangeRowKind.Refresh, "", Loc.Tr("Refresh"), _ => { });
        counter.Options(world, seat, site, stock, Add);
        var view = new ExchangeView(++_revision, Loc.Tr("Trade"), rows, counter.Summary(), true, owner == faction, counter.Enabled, false, 0, 0)
        {
            Site = id,
        };
        _open[seat] = new(null, view, Valid, actions);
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
        if (!Left.Check(world, data, Right) || !Right.Check(world, data, Left))
        {
            world.Post(A, Loc.Tr("The offer is no longer open."));
            world.Post(B, Loc.Tr("The offer is no longer open."));
            return;
        }

        Left.Give(world, data, B);
        Right.Give(world, data, A);
        SquadManagement.KeepActive(world);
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
    /// Single units from selected characters.
    /// </summary>
    readonly Dictionary<ItemInstance, CharacterId> _items = [];

    /// <summary>
    /// Consenting player.
    /// </summary>
    internal PlayerSeat? Signer { get; set; }

    /// <summary>
    /// Receiving inventory.
    /// </summary>
    Inventory? _destination;

    /// <summary>
    /// Presents all non-money offered assets for the opposite side to inspect.
    /// </summary>
    internal IEnumerable<ExchangeTerm> Terms()
    {
        foreach (var name in _members.Values) yield return new(ExchangeRowKind.OfferMember, name);
        foreach (var item in _items.Keys) yield return new(ExchangeRowKind.OfferItem, item.ShownName()) { Record = item.Record };
        foreach (var property in _property.Values) yield return new(ExchangeRowKind.OfferProperty, property.Name);
    }

    /// <summary>
    /// Select assets and remove previously offered ones.
    /// </summary>
    internal void Options(World world, PlayerSeat seat, Action<ExchangeRowKind, string, string, Action<ExchangeCommand>, string, string, int> add)
    {
        foreach (var (id, name) in _members) add(ExchangeRowKind.RemoveMember, name, Loc.Tr("Remove"), _ => _members.Remove(id), "", "", 0);
        foreach (var (item, id) in _items)
        {
            string holder = world.Characters.Cold(id.Slot)?.Name ?? "";
            add(ExchangeRowKind.RemoveItem, item.ShownName(), Loc.Tr("Remove"), _ => _items.Remove(item), holder, item.Record, 0);
        }
        foreach (var (key, value) in _property) add(ExchangeRowKind.RemoveProperty, value.Name, Loc.Tr("Remove"), _ => _property.Remove(key), "", "", 0);

        foreach (var id in seat.Selection.Where(id => Clans.Movable(world.Characters, seat, id)))
        {
            var cold = world.Characters.Cold(id.Slot)!;
            if (!_members.ContainsKey(id)) add(ExchangeRowKind.OfferMember, cold.Name, Loc.Tr("Offer"), _ => _members[id] = cold.Name, "", "", 0);
            if (cold.Inventory is not { } bag) continue;

            foreach (var item in Counter.Goods(bag).Where(i => !_items.ContainsKey(i)))
                add(ExchangeRowKind.OfferItem, item.ShownName(), Loc.Tr("Offer"), _ => _items[item] = id, cold.Name, item.Record, 0);
        }

        var houses = world.Fixtures.OwnedProperties(owner.Index).Select(PropertyRef.House);
        var towns = world.Buildings.Towns.Where(t => t.Owner == owner.Index).Select(t => PropertyRef.Outpost(t.Number));
        foreach (var key in towns.Concat(houses).Concat(Plots(world)))
        {
            if (_property.ContainsKey(key) || world.Players.Reclaims.Locks(key)) continue;
            if (PropertyScope.Of(world, key, owner.Index) is not { } scope) continue;

            var value = (scope.Name, scope.Fingerprint);
            add(ExchangeRowKind.OfferProperty, scope.Name, Loc.Tr("Offer"), _ => _property[key] = value, "", "", 0);
        }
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
    /// Checks funds, authority, membership, property contents and available inventory space.
    /// </summary>
    internal bool Check(World world, PopulationData data, Offer receiving)
    {
        var target = receiving.Owner;
        if (Signer is not { } seat || seat.Away || seat.Faction != owner || !owner.Roles.Leads(seat.MemberKey)) return false;
        if (!owner.Exists || owner.Money < Money || target.Money > long.MaxValue - Money) return false;
        if (_members.Keys.Any(id => !Clans.Movable(world.Characters, seat, id))) return false;
        if (_members.Count > 0 && SquadManagement.FactionHeads(world, owner) <= _members.Count) return false;
        if (ClanMembership.Admitted(world, data, target, [.. _members.Keys]).Count != _members.Count) return false;
        if (_property.Any(p => PropertyScope.Of(world, p.Key, owner.Index)?.Fingerprint != p.Value.Key)) return false;
        if (_property.Keys.Any(world.Players.Reclaims.Locks)) return false;
        if (_items.Count == 0) return true;

        foreach (var (item, id) in _items)
        {
            if (!Clans.Movable(world.Characters, seat, id) || _members.ContainsKey(id)) return false;
            if (world.Characters.Cold(id.Slot)?.Inventory is not { } bag || !Counter.Goods(bag).Contains(item)) return false;
        }

        var recipient = receiving.Signer;
        if (recipient is null) return false;

        foreach (var id in recipient.Selection.Where(id => Clans.Movable(world.Characters, recipient, id)))
        {
            if (receiving._members.ContainsKey(id) || InventoryCommands.MainClosed(world.Characters.Cold(id.Slot))) continue;
            if (world.Characters.Cold(id.Slot)?.Inventory is not { } bag) continue;

            var copy = bag.Copy();
            if (!_items.Keys.All(i => copy.Add(Counter.Unit(i)))) continue;

            _destination = bag;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Transfers the validated assets.
    /// </summary>
    internal void Give(World world, PopulationData data, PlayerFaction target)
    {
        owner.Money -= Money;
        target.Money += Money;

        foreach (var (item, id) in _items)
        {
            _destination!.Add(Counter.Unit(item));
            world.Characters.Cold(id.Slot)!.Inventory!.RemoveOne(item);
        }

        foreach (var key in _property.Keys) PropertyTransfers.Give(world, PropertyScope.Of(world, key, owner.Index)!, target.Index);
        if (_members.Count > 0) Clans.Join(world, data, target, [.. _members.Keys]);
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
    /// Public sales switch.
    /// </summary>
    internal bool Enabled { get; private set; }

    /// <summary>
    /// Key distinguishing buy orders by item record and quality requirement on one counter.
    /// </summary>
    internal readonly record struct BuyOrderKey(string Record, sbyte QualityGrade, bool ExactQuality);

    /// <summary>
    /// Active buy order terms stored on a shop counter.
    /// </summary>
    internal readonly record struct BuyOrder(int Price, int Count, string Name, FcsRecordType Type);

    /// <summary>
    /// Sale prices.
    /// </summary>
    readonly Dictionary<string, int> _prices = [];

    /// <summary>
    /// Outstanding buy orders, keyed by item record and quality requirement.
    /// </summary>
    readonly Dictionary<BuyOrderKey, BuyOrder> _orders = [];

    /// <summary>
    /// Sale prices by item record id, for market summaries.
    /// </summary>
    internal IReadOnlyDictionary<string, int> Prices => _prices;

    /// <summary>
    /// Outstanding buy orders by item record and quality requirement, for market summaries.
    /// </summary>
    internal IReadOnlyDictionary<BuyOrderKey, BuyOrder> Orders => _orders;

    /// <summary>
    /// Sets or clears the unit sale price for <paramref name="record"/>.
    /// </summary>
    internal void SetPrice(string record, int price)
    {
        if (price <= 0) _prices.Remove(record);
        else _prices[record] = price;
    }

    /// <summary>
    /// Sets or clears a buy order for <paramref name="record"/> with an optional quality tier requirement.
    /// </summary>
    internal void SetOrder(string record, FcsRecordType type, int price, int count, string name, sbyte qualityGrade = ShopQuality.Any,
        bool exactQuality = false)
    {
        sbyte grade = ShopQuality.NormalizeGrade(type, qualityGrade);
        bool exact = ShopQuality.NormalizeExact(grade, exactQuality);
        var key = new BuyOrderKey(record, grade, exact);
        if (price <= 0 || count <= 0) _orders.Remove(key);
        else _orders[key] = new(price, count, name, type);
    }

    /// <summary>
    /// Formats a buy order's price, quantity, and optional quality filter label.
    /// </summary>
    static string FormatOrderDetail(int price, int count, FcsRecordType type, sbyte grade, bool exact)
    {
        string text = "c." + price + " x " + count;
        string quality = ShopQuality.FilterLabel(type, grade, exact);
        return quality.Length > 0 ? text + " · " + quality : text;
    }

    /// <summary>
    /// Formats an item name with its quality grade tag when graded (e.g. <c>Samurai Armour [Specialist]</c>).
    /// </summary>
    static string ItemLabelWithGrade(ItemInstance item)
    {
        string grade = ShopQuality.ItemGradeLabel(item);
        return grade.Length > 0 ? item.ShownName() + " [" + grade + "]" : item.ShownName();
    }

    /// <summary>
    /// Finds the highest-paying active buy order on this counter that <paramref name="item"/> satisfies.
    /// </summary>
    bool TryMatchOrder(ItemInstance item, out BuyOrderKey bestKey, out BuyOrder bestBid)
    {
        bestKey = default;
        bestBid = default;
        bool found = false;

        foreach (var (key, bid) in _orders)
        {
            if (key.Record != item.Record || bid.Price <= 0 || bid.Count <= 0) continue;
            if (!ShopQuality.Matches(item, key.QualityGrade, key.ExactQuality)) continue;
            if (found && bid.Price <= bestBid.Price) continue;

            found = true;
            bestKey = key;
            bestBid = bid;
        }

        return found;
    }

    /// <summary>
    /// Unequipped goods without nested inventories.
    /// </summary>
    internal static IEnumerable<ItemInstance> Goods(Inventory bag) => bag.Items.Where(i => i.Section == "main" && i.Contents is null && i.Quantity > 0);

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
    /// Outstanding buy orders visible even without matching goods.
    /// </summary>
    internal IReadOnlyList<ExchangeTerm> Summary() => !Enabled ? [] : _orders
        .Where(pair => pair.Value.Count > 0 && pair.Value.Price > 0)
        .Select(pair => new ExchangeTerm(ExchangeRowKind.ShopBuyOrder, pair.Value.Name,
            FormatOrderDetail(pair.Value.Price, pair.Value.Count, pair.Value.Type, pair.Key.QualityGrade, pair.Key.ExactQuality))
        {
            Record = pair.Key.Record,
            QualityGrade = pair.Key.QualityGrade,
        })
        .ToArray();

    /// <summary>
    /// Lists orders for the owner and matching trades for customers.
    /// </summary>
    internal void Options(World world, PlayerSeat seat, BuildSite site, Inventory stock,
        Action<ExchangeRowKind, string, string, Action<ExchangeCommand>, string, string, int, sbyte> add)
    {
        var bags = seat.Selection.Where(id => Clans.Movable(world.Characters, seat, id))
            .Select(id => world.Characters.Cold(id.Slot)!.Inventory)
            .OfType<Inventory>();
        var stockCounts = CountByRecord(stock);

        if (seat.Faction == owner)
        {
            add(ExchangeRowKind.ShopToggle, Loc.Tr("Trade"), Enabled ? Loc.Tr("On") : Loc.Tr("Off"), _ => Enabled = !Enabled, "", "", 0,
                ShopQuality.Any);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in Goods(stock).Concat(bags.SelectMany(Goods)).DistinctBy(i => i.Record))
            {
                string key = item.Record;
                var itemType = item.Type;
                string itemName = item.ShownName();
                seen.Add(key);
                int price = _prices.GetValueOrDefault(key);
                int inStock = stockCounts.GetValueOrDefault(key);
                string sellDetail = price > 0 ? "c." + price : "";
                add(ExchangeRowKind.ShopSellPrice, itemName, Loc.Tr("Sell"), c => SetPrice(key, c.Price), sellDetail, key, inStock,
                    ShopQuality.Any);
                add(ExchangeRowKind.ShopBuyOrder, itemName, Loc.Tr("Buy order"),
                    c => SetOrder(key, itemType, c.Price, c.Count, itemName, c.QualityGrade, c.ExactQuality), "", key, inStock, ShopQuality.Any);
            }

            foreach (var (key, price) in _prices)
            {
                if (price <= 0 || seen.Contains(key)) continue;

                string name = world.SystemOf<PopulationSystem>()?.Data.Db.Find(key)?.Name ?? key;
                add(ExchangeRowKind.ShopSellPrice, name, Loc.Tr("Sell"), c => SetPrice(key, c.Price), "c." + price, key, 0, ShopQuality.Any);
            }

            foreach (var (orderKey, bid) in _orders)
            {
                if (bid.Count <= 0 || bid.Price <= 0) continue;

                var captured = orderKey;
                string detail = FormatOrderDetail(bid.Price, bid.Count, bid.Type, captured.QualityGrade, captured.ExactQuality);
                add(ExchangeRowKind.ShopRemoveOrder, bid.Name, Loc.Tr("Remove"), _ => _orders.Remove(captured), detail, captured.Record,
                    stockCounts.GetValueOrDefault(captured.Record), captured.QualityGrade);
            }

            return;
        }

        if (!Enabled) return;

        foreach (var item in Goods(stock))
        {
            int price = _prices.GetValueOrDefault(item.Record);
            if (price <= 0) continue;

            sbyte grade = (sbyte)ShopQuality.GradeOf(item.Type, item.GearLevel);
            add(ExchangeRowKind.ShopBuy, ItemLabelWithGrade(item), Loc.Tr("Buy"), _ => Fill(world, seat, site, stock, item, default, price, true),
                "c." + price, item.Record, stockCounts.GetValueOrDefault(item.Record), grade);
        }

        foreach (var item in bags.SelectMany(Goods))
        {
            if (!TryMatchOrder(item, out var orderKey, out var bid)) continue;

            var capturedKey = orderKey;
            sbyte grade = (sbyte)ShopQuality.GradeOf(item.Type, item.GearLevel);
            string detail = FormatOrderDetail(bid.Price, bid.Count, bid.Type, capturedKey.QualityGrade, capturedKey.ExactQuality);
            add(ExchangeRowKind.ShopSell, ItemLabelWithGrade(item), Loc.Tr("Sell"),
                _ => Fill(world, seat, site, stock, item, capturedKey, bid.Price, false), detail, item.Record, bid.Count, grade);
        }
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
    /// Trades one unit at the quoted price only while still in reach, funded, and (for buy orders) matching the quality requirement.
    /// </summary>
    void Fill(World world, PlayerSeat seat, BuildSite site, Inventory stock, ItemInstance item, BuyOrderKey orderKey, int price, bool buy)
    {
        if (!Enabled) return;

        BuyOrder bid = default;
        if (buy)
        {
            if (_prices.GetValueOrDefault(item.Record) != price) return;
        }
        else
        {
            if (!_orders.TryGetValue(orderKey, out bid) || bid.Price != price || bid.Count <= 0) return;
            if (!ShopQuality.Matches(item, orderKey.QualityGrade, orderKey.ExactQuality)) return;
        }

        var payer = buy ? seat.Faction : owner;
        var seller = buy ? owner : seat.Faction;
        if (payer.Money < price || seller.Money > long.MaxValue - price) return;

        foreach (var id in seat.Selection.Where(id => Clans.Movable(world.Characters, seat, id)))
        {
            if (InventoryCommands.MainClosed(world.Characters.Cold(id.Slot))) continue;
            if (Vector3.DistanceSquared(world.Characters.Next[id.Slot].Position, site.Position) > 400) continue;
            if (world.Characters.Cold(id.Slot)?.Inventory is not { } bag) continue;

            var source = buy ? stock : bag;
            var destination = buy ? bag : stock;
            if (!Goods(source).Contains(item) || !destination.Add(Unit(item))) continue;

            source.RemoveOne(item);
            payer.Money -= price;
            seller.Money += price;
            if (!buy) _orders[orderKey] = bid with { Count = bid.Count - 1 };
            return;
        }
    }
}
