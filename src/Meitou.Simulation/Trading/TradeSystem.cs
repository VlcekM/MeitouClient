using System.Collections.Concurrent;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Gameplay.Economy;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Trading;

/// <summary>
/// The player opens a trade between one of their characters and a trader (Meitou's Trade order): the customer gets order 12 Talking on the trader
/// in its queue, walks up and the trade window opens in reach instead of the conversation (<see cref="Dialogue.DialogueOrders.Trade"/>).
/// </summary>
public sealed record OpenTrade(CharacterId Customer, CharacterId Trader) : OrderCommand;
/// <summary>
/// The dialogue's DA_TRADE: the trade window opens where the conversation stands, with no order (<c>FUN_140791830</c> only queues the window).
/// </summary>
sealed record OpenTradeNow(CharacterId Customer, CharacterId Trader) : SimCommand;
/// <summary>
/// Closes the open trade.
/// </summary>
public sealed record CloseTrade : SimCommand;
/// <summary>
/// A code mod gives a squad of the player's faction a shop (<paramref name="On"/>) or ends it (docs/modding.md "Shopkeepers of the player's faction";
/// Meitou only: the original's squad factory fills no shop for the player's faction). The shop trades only while the squad is independent and keeps
/// its own purse, which this command gives it when it has none. <paramref name="Template"/>: the string id of a SQUAD_TEMPLATE for its terms (buy
/// mult, stolen and illegal goods), filled and restocked from its vendor lists when it is a trader's (an id that names none refuses the command);
/// none: terms of no template, the stock the mod's own (<see cref="Shop.Stock"/>). <paramref name="Owner"/>: the mod's manifest id, so a load
/// without the mod ends the shop (one that names none keeps the noted one; another mod's shop is left alone by a command naming that other mod).
/// </summary>
public sealed record SetSquadShop(int Squad, bool On, string? Template = null, string? Owner = null) : SimCommand;
/// <summary>
/// Buys <see cref="Quantity"/> units of the stock item <see cref="Item"/> (its index in the shop's stock) into the customer's inventory: at the cell
/// <see cref="X"/>, <see cref="Y"/> of <see cref="Section"/> (<c>main</c> or <c>backpack_content</c>, the cell the item was dropped on) when that is
/// free, else wherever it fits. A backpack may also target the single <c>backpack_attach</c> equipment slot.
/// </summary>
public sealed record BuyItem(InventoryItemToken Item, int Quantity) : SimCommand
{
    /// <summary>
    /// The section of the cell the item was dropped on (<c>main</c>, <c>backpack_content</c> or <c>backpack_attach</c>); null: wherever it fits.
    /// </summary>
    public string? Section { get; init; }
    /// <summary>
    /// The column of the cell dropped on.
    /// </summary>
    public int X { get; init; }
    /// <summary>
    /// The row of the cell dropped on.
    /// </summary>
    public int Y { get; init; }
    /// <summary>
    /// The window's right click (no cell chosen): one unit goes into the equipment slot that takes it when that is free, before the grids
    /// (<see cref="InventoryCommands.TryEquip"/>).
    /// </summary>
    public bool Equip { get; init; }
    /// <summary>
    /// With <see cref="Equip"/>: the receiving character's bag window is open, so the units go into the worn bag first, then as
    /// <see cref="Equip"/> says (the right click's target window is the bag's before the character's, <c>FUN_140714a20</c> -> <c>FUN_14070dcd0</c>).
    /// </summary>
    public bool IntoBag { get; init; }
    /// <summary>
    /// The character whose window it goes into: the trade passes to them (<see cref="TradeSystem.TradeWith"/>). None: the customer, or the
    /// selection's.
    /// </summary>
    public CharacterId Into { get; init; } = CharacterId.None;
}

/// <summary>
/// Sells <see cref="Quantity"/> units of the customer's item <see cref="Item"/> (its index in the customer's inventory) to the shop, at the stock
/// cell dropped on when free.
/// </summary>
public sealed record SellItem(InventoryItemToken Item, int Quantity) : SimCommand
{
    /// <summary>
    /// The column of the stock cell dropped on; null: wherever it fits.
    /// </summary>
    public int? X { get; init; }
    /// <summary>
    /// The row of the stock cell dropped on.
    /// </summary>
    public int Y { get; init; }
    /// <summary>
    /// The character whose window it comes from: the trade passes to them (<see cref="TradeSystem.TradeWith"/>). None: the customer, or the
    /// selection's.
    /// </summary>
    public CharacterId From { get; init; } = CharacterId.None;
    /// <summary>
    /// The machine of the player's whose window it comes from (a storage's grid, a bench's or mine's output): <see cref="Item"/> names the item there
    /// as a lift does, and <see cref="From"/> is unused. Null: a character's window.
    /// </summary>
    public string? Site { get; init; }
}

/// <summary>
/// One item of a trade window, with what it costs (stock) or fetches (the customer's goods) as a whole stack.
/// </summary>
public sealed record TradeItemView(int Index, string Record, string Name, string Section, int X, int Y, int Width, int Height, int Quantity,
    float Quality, long Price, long UnitPrice, bool Stolen)
{
    /// <summary>
    /// The item's shared code-mod mark ("" none; the mods' shown text, docs/modding.md "Shown text").
    /// </summary>
    public string ModTag { get; init; } = "";

    /// <summary>
    /// The item's code-mod marks as stored (<see cref="Meitou.Content.ItemTags"/>: the shared <see cref="ModTag"/> and each mod's own; "" none),
    /// which the engine copies, compares and passes on.
    /// </summary>
    public string Tags { get; init; } = "";

    /// <summary>
    /// The current transfer reverses a purchase or sale from this trade window at its original price.
    /// </summary>
    public bool Buyback { get; init; }
    /// <summary>
    /// How many of the stack's units are a buy-back (<see cref="Buyback"/>): the units the open trade moved, which may be fewer than the stack's.
    /// </summary>
    public int BuybackUnits { get; init; }
    /// <summary>
    /// A bag (a container with a contents grid): it trades whole, and may go into the backpack slot.
    /// </summary>
    public bool Container { get; init; }
    /// <summary>
    /// The item's material record ("" none), which picks its icon.
    /// </summary>
    public string Material { get; init; } = "";
    /// <summary>
    /// The item lies turned a quarter (<see cref="Items.ItemInstance.Rotated"/>): its size is the turned footprint's, and the icon is drawn turned.
    /// </summary>
    public bool Rotated { get; init; }
    /// <summary>
    /// The COLOR_DATA it is dyed with (<see cref="Items.ItemInstance.ColourId"/>), which picks its icon.
    /// </summary>
    public string Colour { get; init; } = "";

    /// <summary>
    /// Explicit faction dye choice for this item. Null follows the equipment dye setting.
    /// </summary>
    public bool? DyeEnabled { get; init; }
    /// <summary>
    /// How full the item is (0 to 1); null: no charge bar.
    /// </summary>
    public float? Charge { get; init; }
    /// <summary>
    /// The item's manufacturer record (<c>company sid</c>; "" none), model level and charges, and the trader factor of its price
    /// (<c>FUN_14079e6d0</c>, 1: none).
    /// </summary>
    public string Company { get; init; } = "";
    /// <summary>
    /// The item's model level.
    /// </summary>
    public int Level { get; init; }
    /// <summary>
    /// The item's charges.
    /// </summary>
    public float Charges { get; init; }
    /// <summary>
    /// The charges of a full unit.
    /// </summary>
    public float MaxCharges { get; init; }
    /// <summary>
    /// The trader factor of its price (1: none).
    /// </summary>
    public float PriceFactor { get; init; } = 1;
    /// <summary>
    /// The trader's town market factor of the item (<see cref="Market.MarketFactor"/>, 1: none); with <see cref="PriceFactor"/> it makes a trade
    /// item's <c>Price mark-up</c>.
    /// </summary>
    public float MarketFactor { get; init; } = 1;
    /// <summary>
    /// The faction a stolen item was stolen from, -1 when it is not stolen.
    /// </summary>
    public int StolenFrom { get; init; } = -1;
    /// <summary>
    /// The name of the character a stolen item was taken from, "" when that character is not in the world, null when the item is not stolen or its
    /// mark names no character (as <see cref="InventoryItemView.StolenOwner"/>).
    /// </summary>
    public string? StolenOwner { get; init; }
    /// <summary>
    /// The item's <c>unique</c> flag (<see cref="Items.ItemInstance.Unique"/>): the tooltip's [Unique] row.
    /// </summary>
    public bool Unique { get; init; }
    /// <summary>
    /// The faction whose uniform the piece is ("" none; as <see cref="InventoryItemView.Uniform"/>).
    /// </summary>
    public string Uniform { get; init; } = "";
    /// <summary>
    /// How many items a bag holds (-1: not a bag); an empty one's tooltip name ends in " (empty)".
    /// </summary>
    public int BagItems { get; init; } = -1;
    /// <summary>
    /// The item's own lock (shackles; <see cref="ItemLockView.Of"/>), for its tooltip's State and Strength rows; null for an item without one.
    /// </summary>
    public ItemLockView? Lock { get; init; }
    /// <summary>
    /// The tooltip's two prices of one unit (<c>FUN_14079e7a0</c> calls slot 81, <b>Verified</b>): what the shop asks for it (Value) and what it pays
    /// (Sell value).
    /// </summary>
    public long Value { get; init; }
    /// <summary>
    /// What the shop pays for one unit.
    /// </summary>
    public long SellValue { get; init; }
    /// <summary>
    /// The stack's weight in kg.
    /// </summary>
    public float Weight { get; init; }
    /// <summary>
    /// A stolen good of the customer's that the shop would roll on (<c>FUN_140792830</c>, whoever it was stolen from): the chance (0 to 1) a sale
    /// goes through unnoticed, <see cref="TradeSystem"/>'s fence odds, the hover box's number; null otherwise.
    /// </summary>
    public float? FenceChance { get; init; }
    /// <summary>
    /// A stolen good of the customer's that a shop which is no fence would buy only with a risk: the chance (0 to 1, below 1) a sale goes through
    /// unnoticed, whoever it was stolen from (<c>FUN_140715290</c> asks "Fence it anyway?" with the opposite in per cent); null when the sale is safe
    /// or the item is not stolen.
    /// </summary>
    public float? FenceOdds { get; init; }
    /// <summary>
    /// A good of the customer's that the culture of the trader's faction lists as illegal (the smuggling prompt, <c>FUN_140712920</c>).
    /// </summary>
    public bool Illegal { get; init; }
    /// <summary>
    /// The token addressing the item in its inventory.
    /// </summary>
    public InventoryItemToken Token => new(Index, Record, Section, X, Y, Quantity, Quality);
}

/// <summary>
/// Arranges the open trade's stock (the trader window's ARRANGE button): the stock's grid as <see cref="InventoryCommands.Arrange"/>.
/// </summary>
public sealed record ArrangeStock : SimCommand;

/// <summary>
/// The open trade as the UI shows it (published with the snapshot).
/// </summary>
public sealed record TradeView(CharacterId Customer, CharacterId Trader, string TraderName, long ShopMoney, long PlayerMoney,
    int StockWidth, int StockHeight,
    IReadOnlyList<TradeItemView> Stock, IReadOnlyList<TradeItemView> Goods, bool BuysStolen, bool BuysIllegal = false)
{
    /// <summary>
    /// The held item (<see cref="PlayerState.Held"/>) priced as stock (lifted from the stock) or as a seller's goods (lifted from one in
    /// <see cref="GoodsOf"/>); null otherwise.
    /// </summary>
    public TradeItemView? Held { get; init; }
    /// <summary>
    /// The movable items of every player character who could take the trade over (the customer's are <see cref="Goods"/>), priced for that seller;
    /// keyed by character.
    /// </summary>
    public IReadOnlyDictionary<CharacterId, IReadOnlyList<TradeItemView>> GoodsOf { get; init; } =
        new Dictionary<CharacterId, IReadOnlyList<TradeItemView>>();
    /// <summary>
    /// The player has selected no character since the trade opened: the inventory window shows the customer, not the selection
    /// (<see cref="TradeSystem"/>'s hold on the customer, #1760).
    /// </summary>
    public bool HoldsCustomer { get; init; }
    /// <summary>
    /// The game hours until the shop restocks (the server's daily restock, <see cref="World.DailyRestock"/>); null: the rule is off and the window
    /// shows no restock line.
    /// </summary>
    public float? RestockHours { get; init; }
}

/// <summary>
/// A system that has an open trade to publish (the trade system).
/// </summary>
public interface ITradeSource
{
    /// <summary>
    /// The open trade as the window shows it; null: none.
    /// </summary>
    TradeView? PublishTrade();

    /// <summary>
    /// The trade open in <paramref name="seat"/>'s window as the window shows it; null: none. A source with one window (the default) shows it to
    /// seat 0 only.
    /// </summary>
    TradeView? PublishTrade(World world, PlayerSeat seat) => seat.Id == 0 ? PublishTrade() : null;
}

/// <summary>
/// Settings of the <see cref="TradeSystem"/>.
/// </summary>
public sealed class TradeSettings
{
    /// <summary>
    /// How close a player's character must stand to the trader for the open trade's items to move through its window (and for another to take the
    /// trade over): the original's item move between two characters' inventories allows 1000 when unflagged, and a paid trade's move is unflagged
    /// (<c>FUN_14070d290</c>, the flag being the stealing test; docs/game/economy.md "Trading range"). The trade itself stays open farther.
    /// </summary>
    public float PassRange { get; init; } = 1000;
    /// <summary>
    /// Ticks between looks at the squads for new shops and due restocks (engine choice: half a game second).
    /// </summary>
    public int CheckEveryTicks { get; init; } = 15;
}

/// <summary>
/// The economy in play (docs/simulation.md "Trade", docs/game/economy.md sections 8 and 9):
/// <list type="bullet">
/// <item><b>Shops</b>: a squad made from a template with <c>is trader</c> and vendor lists gets a <see cref="Shop"/> when it appears (the game's
/// first fill at squad creation), filled by <see cref="ShopFiller"/>, with the purse in <see cref="Squad.Money"/>; it restocks every <c>vendors
/// refresh time</c> game hours (9.3). Squads of the player's faction get one only from a code mod (<see cref="SetSquadShop"/>, Meitou only:
/// a faction shop, a squad shop that trades with the player's money against the squad's own purse, which no fill sets). A housed one gets a
/// building shop when its home has stock containers (<see cref="Shop.ForBuilding"/>).</item>
/// <item><b>Trading</b> (the trade window <c>FUN_140715560</c>, <b>Observed</b>): a purchase is priced by <see cref="Market.StackPrice"/> without the
/// sell flag, a sale with it; when the payer cannot afford the stack the number of units it can afford moves instead, none: "You can't afford that."
/// (3) or "The shopkeeper can't afford that." (4). What does not fit: "No room for that item." (2). The cats move between the player's purse and the
/// shop's.</item>
/// <item><b>Fencing</b> (8.4, <b>Observed</b>): a stolen item sold to a shop that is not a knowing fence (<c>buys stolen</c>; a knowing fence only
/// for goods stolen from its own squad) is caught unless a roll is below lerp(thievery / 100, 0.4, 1.25), halved when the item was stolen from the
/// shop's own faction and again from its own squad (never caught when it was stolen from a bandit or adventurer faction, or from one the shop's
/// faction is not allied to whose home town is not the trader's, <see cref="FenceOdds"/>); the seller trains thievery either way; caught: "Got caught
/// selling stolen item." (9), the sale is refused and the seller gets a pending Fencing crime against the shop's faction, booked at once with the
/// shopkeeper as the witness. The prompt that shows the chance is the UI's. An illegal item (the culture of the town's faction) is refused by a
/// trader that does not buy illegal goods: "Attempted smuggling!" (<see cref="Smuggling"/>); the rest of the smuggling rules (the trader's answer for
/// a smuggler, read by no caller seen) are not built.</item>
/// </list>
/// A squad shop's stock and every shop's restock time are in the state hash (through the squads; a building shop's goods through its containers).
/// The open trade is not, but the buyback receipts it leaves on items are, and they are not saved: a save made mid-trade reloads with a different
/// hash (docs/simulation.md, trading).
/// </summary>
public sealed class TradeSystem : ITickSystem, ITradeSource
{
    /// <summary>
    /// The world's data: shops, templates, factions and the game database.
    /// </summary>
    readonly PopulationData _data;
    /// <summary>
    /// Re-dresses a character whose worn gear changed in a trade.
    /// </summary>
    readonly CharacterAssembly _assembly;
    /// <summary>
    /// The prices, made on first use.
    /// </summary>
    Market? _market;
    /// <summary>
    /// Initial NPC pay and the server's optional daily shopping budgets.
    /// </summary>
    readonly SquadWages _wages;

    /// <summary>
    /// The trade system over <paramref name="data"/> (default settings when none are given).
    /// </summary>
    public TradeSystem(PopulationData data, TradeSettings? settings = null)
    {
        this._data = data;
        _assembly = new(data);
        Settings = settings ?? new TradeSettings();
        _wages = new(data);
        _uniques = new(this, data);
    }

    /// <summary>
    /// The settings.
    /// </summary>
    public TradeSettings Settings { get; }
    /// <summary>
    /// The crime system a caught fence is reported to (null: no crimes).
    /// </summary>
    public Crime.CrimeSystem? Crimes { get; set; }
    /// <summary>
    /// The prices of this world (made at the first tick, from the loaded save's town states and the world's seed).
    /// </summary>
    public Market Market(World world) => _market ??= new Market(_data, world.Seed, world.Saved?.TownStates);

    /// <summary>
    /// The level editor placed a town: the market made already takes it in.
    /// </summary>
    internal void TownAdded(World world) => _market?.TownAdded(world.Seed);

    /// <summary>
    /// Top up the first purchase attempt of the day. Exclude player squads and traders, including those still waiting for their first stock pass.
    /// </summary>
    internal void TopUpShopper(World world, Squad squad, ServerScaling server)
    {
        if (!server.DailyNpcWages && server.NpcShoppingAllowanceFor(world.Players.Mode) <= 0) return;
        if (PlayersSquad(world, squad) || squad.Shop is not null || TemplateOf(squad.TemplateId) is not null) return;

        _wages.TopUp(world, squad, server);
    }

    #region Commands and the open trades

    /// <summary>
    /// The seats' trade sessions, by <see cref="PlayerSeat.Id"/> (made when a seat is first asked for). A session is a customer, a trader, buy-back
    /// receipts and, for seat 0 only, the view published with the snapshot. Several seats may trade with one shop at once and share its live window.
    /// </summary>
    readonly List<TradeWindow> _windows = [];

    /// <summary>
    /// Keep a trader at full speed during the approach and while the window is open.
    /// </summary>
    internal void GatherTraders(HashSet<CharacterId> participants)
    {
        foreach (var window in _windows)
        {
            if (!window.Trader.IsNone) participants.Add(window.Trader);
        }
    }

    /// <summary>
    /// The trade session of <paramref name="seat"/>.
    /// </summary>
    TradeWindow WindowOf(World world, PlayerSeat seat)
    {
        while (_windows.Count <= seat.Id)
        {
            _windows.Add(new TradeWindow(world.Players.Seats[_windows.Count]));
        }

        return _windows[seat.Id];
    }

    /// <summary>
    /// The purse a trade pays from and into: the money of the human faction of <paramref name="customer"/>, the seat's own when it is of none.
    /// </summary>
    static PlayerFaction PurseOf(World world, TradeWindow w, CharacterCold? customer) => world.Players.OfCharacter(customer) ?? w.Seat.Faction;

    /// <summary>
    /// Whether <paramref name="c"/> is a character the seat of <paramref name="w"/> trades for: one of the faction it plays.
    /// </summary>
    static bool OwnedBy(World world, TradeWindow w, CharacterCold? c) => world.Players.OfCharacter(c) == w.Seat.Faction;

    /// <summary>
    /// Takes the open, close, buy, sell and arrange commands, each acting on the session of the seat that gave it: a Trade order is given
    /// (<see cref="GiveTrade"/>), DA_TRADE's open opens at once.
    /// </summary>
    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        foreach (var command in commands)
        {
            if (world.Players.SeatOf(command) is not { } seat) continue;

            Apply(world, WindowOf(world, seat), command);
        }

        WriteOpenViews(world);
    }

    /// <summary>
    /// One command on the session of the seat that gave it.
    /// </summary>
    void Apply(World world, TradeWindow w, SimCommand command)
    {
        switch (command)
        {
            case OpenTrade o:
                GiveTrade(world, w, o);
                break;
            case OpenTradeNow now:
                OpenAt(world, w, now.Customer, now.Trader);
                break;
            case CloseTrade:
                EndTrade(world, w);
                break;
            case SelectCommand select when w.Open:
                if (SelectsPlayerCharacter(world, w.Seat, select)) w.HoldsCustomer = false;
                break;
            case BuyItem buy when w.Open:
                if (CustomerTrades(world, w, buy.Into)) Buy(world, w, buy);
                break;
            case SellItem { Site: { } site } sell when w.Open:
                SellFromMachine(world, w, sell, site);
                break;
            case SellItem sell when w.Open:
                if (CustomerTrades(world, w, sell.From)) Sell(world, w, sell);
                break;
            case ReadBlueprint { From.Holder: ItemHolder.Stock } read when w.Open:
                ReadFromStock(world, w, read);
                break;
            case ReadBlueprint read:
                BlueprintReading.Read(world, w.Seat, read);
                break;
            case ArrangeStock when w.Open:
                if (Resolve(world, w, out _, out _, out var arranged))
                {
                    InventoryCommands.Arrange(world, arranged!.Window, ItemOwner.Stock, InventoryArrangeReason.Button);
                }
                break;
            case SetSquadShop given:
                SetShop(world, w.Seat, given);
                break;
        }
    }

    /// <summary>
    /// Every tick the homes a player character shows (<see cref="MarkShownHomes"/>); every <see cref="TradeSettings.CheckEveryTicks"/> the wages and
    /// the shops; then each open trade follows its seat's selection and lasts while its parties are there (<see cref="Parties"/>); last, with the
    /// tick's moves settled, the lost blueprint recovery (<see cref="LootRecovery"/>). The server's loot respawn fills the due homes again after
    /// the shops (<see cref="RefillHomes"/>), and its unique respawn looks at a town (<see cref="UniqueRespawn"/>).
    /// </summary>
    public void SlowWorld(World world)
    {
        MarkShownHomes(world);

        if (world.Beat(Settings.CheckEveryTicks, TickPhases.TradeCheck))
        {
            // The wages first: a new squad's members are paid as they are made (Character::giveBirth), before its shop's first fill sets the
            // purse (FUN_14095b210), so a trader with a waged guard starts with the fill's purse, not the guard's wages (#659).
            _wages.Pay(world);
            Stock(world);
            RefillHomes(world);
            _uniques.Step(world);
        }

        foreach (var w in _windows)
        {
            KeepOpen(world, w);
        }

        WriteOpenViews(world);
        RefreshView(world);
        world.LootRecovery.Step(world, _data);
    }

    /// <summary>
    /// An open trade follows the selection and, the original closing it by no distance (farther than <see cref="TradeSettings.PassRange"/> only its
    /// items stop moving, docs/game/economy.md "Trading range"), stays while its parties are there.
    /// </summary>
    void KeepOpen(World world, TradeWindow w)
    {
        if (!w.Open) return;

        FollowSelection(world, w);
        if (Resolve(world, w, out _, out _, out _)) return;

        if (w.Seat.Held?.From.Holder == ItemHolder.Stock)
            world.SystemOf<PlayerSystem>()?.ReturnHeldItem(world, w.Seat);

        w.Close();
    }

    /// <summary>
    /// Gives a Trade order (<see cref="OpenTrade"/>) for the seat of <paramref name="w"/>: its open trade closes; when the two may trade
    /// (<see cref="Resolve"/>, the trader's squad stocked first) the customer gets order 12 with <see cref="Dialogue.DialogueOrders.Trade"/> through its
    /// queue (<see cref="PlayerOrders.Give"/>, cleared unless <see cref="OrderCommand.Queued"/>); an enemy trader is attacked instead (the UI sends
    /// the trade for any trader; only the world knows who is hostile). A seat other than the host's trades for its own faction's characters only.
    /// </summary>
    void GiveTrade(World world, TradeWindow w, OpenTrade order)
    {
        var seat = w.Seat;
        if (seat.Id != 0 && !seat.MayOrder(world.Characters, order.Customer)) return;

        EndTrade(world, w);
        bool trades = Accepts(world, w, order.Customer, order.Trader, out int c);
        w.Close();

        // A world without the dialogue system has no talk order to give (StandardParts.Trade builds it).
        if (trades && world.OrderOwnerOf(TaskType.PlayerTalkTo) is { } owner)
        {
            var entry = new OrderEntry(TaskType.PlayerTalkTo, owner)
            {
                Target = order.Trader,
                Detail = Dialogue.DialogueOrders.Trade,
                Seat = seat.Id,
            };
            PlayerOrders.Give(world, c, entry, order.Queued);
            return;
        }

        if (world.Characters.TryResolveNext(order.Trader, out int who) && world.Characters.Cold(who) is { } tc
            && AggroSystem.IsEnemy(_data.Relations, seat.Faction.Index, tc.Faction))
        {
            var attack = new Combat.AttackOrder([order.Customer], order.Trader) { Tick = world.Tick + 1, Cause = "an order to trade with a hostile trader" };
            world.Defer(attack);
        }
    }

    /// <summary>
    /// The trade of <paramref name="seat"/> opens between <paramref name="customer"/> and <paramref name="trader"/> where they stand (a Trade order's
    /// arrival): the seat's open trade closes first, and nothing opens when the two may not trade.
    /// </summary>
    internal void OpenAt(World world, PlayerSeat seat, CharacterId customer, CharacterId trader) =>
        OpenAt(world, WindowOf(world, seat), customer, trader);

    /// <summary>
    /// The trade of the window's seat opens between <paramref name="customer"/> and <paramref name="trader"/> where they stand (a Trade order's
    /// arrival, DA_TRADE): its open trade closes first, and nothing opens when the two may not trade. Several seats may open one shop at once and
    /// share its live window.
    /// </summary>
    void OpenAt(World world, TradeWindow w, CharacterId customer, CharacterId trader)
    {
        if (!MayOpenFor(world, w.Seat, customer)) return;

        EndTrade(world, w);
        if (!Accepts(world, w, customer, trader, out int c))
        {
            w.Close();
            return;
        }

        Open(world, w, c);
    }

    /// <summary>
    /// Whether <paramref name="customer"/> may open the seat's trade: it is not a character of another human faction than the seat plays.
    /// </summary>
    static bool MayOpenFor(World world, PlayerSeat seat, CharacterId customer) =>
        !world.Characters.TryResolveNext(customer, out int c)
        || world.Players.OfCharacter(world.Characters.Cold(c)) is not { } side
        || side == seat.Faction;

    /// <summary>
    /// Makes <paramref name="customer"/> and <paramref name="trader"/> the window's parties, the trader's squad stocked when it has no shop yet
    /// (<see cref="StockFor"/>); whether they may trade (<see cref="Resolve"/>), with the customer's slot.
    /// </summary>
    bool Accepts(World world, TradeWindow w, CharacterId customer, CharacterId trader, out int c)
    {
        w.Customer = customer;
        w.Trader = trader;
        if (Parties(world, w, out _, out int stocked)) StockFor(world, stocked);

        return Resolve(world, w, out c, out _, out _);
    }

    /// <summary>
    /// Opens the trade: the customer stops where it stands (not at the trader's spot behind a counter); the trader is not held, as the original
    /// holds none for a trade (the Trade effect <c>FUN_1409524f0</c> only queues the windows, docs/game/economy.md "Trading range").
    /// </summary>
    void Open(World world, TradeWindow w, int c)
    {
        TaskStart.Stand(world.Characters, c);

        BuildView(world, w);
        w.Open = true;
        w.HoldsCustomer = true;
    }

    /// <summary>
    /// Whether the select names a character the seat can select (a living player character of a squad that is not independent, as
    /// <see cref="PlayerSystem"/>'s, and of the seat's faction), which ends the hold on the customer (a click on its portrait too, though it was
    /// selected already).
    /// </summary>
    static bool SelectsPlayerCharacter(World world, PlayerSeat seat, SelectCommand select) =>
        select.Characters.Any(id => Selectable(world, id) && (seat.Id == 0 || seat.MayOrder(world.Characters, id)));

    /// <summary>
    /// Whether <paramref name="id"/> is a living player character of a squad that is not independent.
    /// </summary>
    static bool Selectable(World world, CharacterId id) =>
        world.Characters.TryResolveNext(id, out int c)
        && world.Characters.Cold(c) is { IsPlayer: true, Medical: not { Dead: true } } cold
        && !world.Squads.IsIndependent(cold.SquadId);

    /// <summary>
    /// The open trade passes to another selected character of the seat's within <see cref="TradeSettings.PassRange"/> of the trader when its
    /// customer is no longer selected (the original buys into the window the stock is dropped on, <c>FUN_140712490</c>, <b>Observed</b>); farther the
    /// customer stays. A selection made before the trade opened does not count (<see cref="TradeWindow.HoldsCustomer"/>). False when it stays while
    /// not selected.
    /// </summary>
    bool FollowSelection(World world, TradeWindow w)
    {
        if (w.HoldsCustomer) return true;

        var selection = w.Seat.Selection;
        if (selection.Count == 0 || selection.Contains(w.Customer) || !world.Characters.TryResolveNext(w.Trader, out int t))
            return true;

        foreach (var id in selection)
        {
            if (world.Characters.TryResolveNext(id, out int c) && Trades(world, w, world.Characters.Cold(c))
                && InReach(world, c, t, Settings.PassRange))
            {
                w.Customer = id;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a buy or sell goes ahead: the trade passes to the character whose window it uses (<see cref="TradeWith"/>), or with none named follows
    /// the selection; when that character is out of reach nothing moves and "Out of trading range." is posted.
    /// </summary>
    bool CustomerTrades(World world, TradeWindow w, CharacterId window)
    {
        if (!window.IsNone) return TradeWith(world, w, window);
        if (FollowSelection(world, w)) return TradeWith(world, w, w.Customer);

        world.Post(w.Seat.Faction, "Out of trading range.");
        return false;
    }

    /// <summary>
    /// Passes the open trade of <paramref name="seat"/> to its character <paramref name="who"/> whose window the stock is dropped on or taken from
    /// (the customer's own too), when within <see cref="TradeSettings.PassRange"/> of the trader; farther it posts "Out of trading range." (another
    /// who cannot trade, not the seat's, dead or without an inventory, is refused silently), as the original refuses such a move beyond the item limit
    /// (<c>FUN_140712490</c>, docs/game/economy.md "Trading range").
    /// </summary>
    internal bool TradeWith(World world, PlayerSeat seat, CharacterId who) => TradeWith(world, WindowOf(world, seat), who);

    /// <summary>
    /// <see cref="TradeWith(World, PlayerSeat, CharacterId)"/> on the seat's session.
    /// </summary>
    bool TradeWith(World world, TradeWindow w, CharacterId who)
    {
        if (!world.Characters.TryResolveNext(who, out int c) || !world.Characters.TryResolveNext(w.Trader, out int t)) return false;
        if (who != w.Customer && (!Trades(world, w, world.Characters.Cold(c)) || SameSquad(world, c, t))) return false;

        if (InReach(world, c, t, Settings.PassRange))
        {
            w.Customer = who;
            return true;
        }

        world.Post(w.Seat.Faction, "Out of trading range.");
        return false;
    }

    /// <summary>
    /// Whether the character can trade: a player character with an inventory, not dead. A knocked-out one trades through its window too: the
    /// original buys into and sells from a carried, unconscious squad member's window (docs/game/economy.md "Trading range").
    /// </summary>
    static bool Trades(CharacterCold? c) => c is { IsPlayer: true, Inventory: not null, Medical: not { Dead: true } };

    /// <summary>
    /// Whether the character can trade (<see cref="Trades(CharacterCold)"/>) for the seat of <paramref name="w"/>: one of the faction it plays.
    /// </summary>
    static bool Trades(World world, TradeWindow w, CharacterCold? c) => Trades(c) && OwnedBy(world, w, c);

    /// <summary>
    /// Whether the characters in slots <paramref name="a"/> and <paramref name="b"/> are of one squad: a faction shop's own members never trade
    /// with it.
    /// </summary>
    static bool SameSquad(World world, int a, int b) => world.Characters.Cold(a)!.SquadId == world.Characters.Cold(b)!.SquadId;

    /// <summary>
    /// Rebuilds the published view of the open trade: seat 0's only (the snapshot shows one).
    /// </summary>
    internal void RefreshView(World world)
    {
        foreach (var w in _windows)
        {
            w.View = w.Seat.Id == 0 && w.Open && Resolve(world, w, out int ci, out int ti, out var shop) ? Publish(world, w, ci, ti, shop!) : null;
        }
    }

    /// <inheritdoc/>
    public TradeView? PublishTrade() => _windows.Count > 0 ? _windows[0].View : null;

    /// <inheritdoc/>
    public TradeView? PublishTrade(World world, PlayerSeat seat)
    {
        if (seat.Id == 0) return PublishTrade();
        if (seat.Id >= _windows.Count || _windows[seat.Id] is not { Open: true } w) return null;

        return Resolve(world, w, out int ci, out int ti, out var shop) ? Publish(world, w, ci, ti, shop!) : null;
    }

    /// <summary>
    /// Ends the open trade for <paramref name="seat"/> (<see cref="World.CloseInventories(PlayerSeat)"/>): its own session only.
    /// </summary>
    internal void EndTrade(World world, PlayerSeat seat)
    {
        if (seat.Id < _windows.Count) EndTrade(world, _windows[seat.Id]);
    }

    /// <summary>
    /// Ends every seat's open trade (<see cref="World.CloseInventories()"/>); a customer walking up to a trader goes on.
    /// </summary>
    internal void EndTrade(World world)
    {
        foreach (var w in _windows)
        {
            EndTrade(world, w);
        }
    }

    /// <summary>
    /// Ends the open trade of one session: any stock item held by its seat goes back first, then the session closes and the shop's view settles
    /// (writing changes back and dropping the window once no other seat shows it or holds its stock).
    /// </summary>
    void EndTrade(World world, TradeWindow w)
    {
        if (!w.Open) return;

        Resolve(world, w, out _, out int t, out var shop);
        var squad = shop is not null ? world.Squads.Find(world.Characters.Cold(t)!.SquadId) : null;
        if (w.Seat.Held is { From.Holder: ItemHolder.Stock, Grid: var grid } && shop is not null && ReferenceEquals(grid, shop.Window))
            world.SystemOf<PlayerSystem>()?.ReturnHeldItem(world, w.Seat);

        w.Close();
        if (shop is not null) SettleView(world, shop, squad);
    }

    #endregion

    #region Shops

    /// <summary>
    /// Sets the stream that spreads a home's stock over its containers apart from the one that rolled the stock.
    /// </summary>
    const ulong SpreadSalt = 0x5EEDB0C5UL;

    /// <summary>
    /// Storage rules for the serial stock and trade passes. Each pass still resolves the current fixture and its inventory.
    /// </summary>
    readonly Construction.StorageRecords _storageRecords = new();

    /// <summary>
    /// The squad templates by id, as homes read them (null: no such template).
    /// </summary>
    readonly Dictionary<string, SquadTemplate?> _homeTemplates = new(StringComparer.Ordinal);

    /// <summary>
    /// The squad templates by id, as shops read them (null: no such template). Concurrent: a send's capture publishes the seats' open trades in
    /// parallel (<see cref="Replication.ReplicationParts.PrepareSeats"/>).
    /// </summary>
    readonly ConcurrentDictionary<string, SquadTemplate?> _templates = new(StringComparer.Ordinal);

    /// <summary>
    /// The buildings the player's characters stand in or on at this check (<see cref="MarkShownHomes"/>), kept to spare an allocation.
    /// </summary>
    readonly HashSet<string> _playerBuildings = new(StringComparer.Ordinal);
    /// <summary>
    /// Whether any squad currently has <see cref="Squad.HomeInteriorShown"/> set, so <see cref="MarkShownHomes"/> keeps counting down its keep-open
    /// timer after all player characters leave buildings.
    /// </summary>
    bool _anyShownHome;

    /// <summary>
    /// How often a server marks the shown homes (<see cref="MarkShownHomes"/>), in ticks: the pass reads every squad.
    /// </summary>
    const int ServerShownHomesEvery = 5;

    /// <summary>
    /// The template of <paramref name="id"/> when it is a squad template with a shop, cached; null otherwise.
    /// </summary>
    SquadTemplate? TemplateOf(string id)
    {
        if (!_templates.TryGetValue(id, out var t))
        {
            _templates[id] = t = _data.Db.Find(id) is { } r && SquadFactory.IsTemplate(r) && SquadTemplate.From(r) is { HasShop: true } shop
                ? shop : null;
        }

        return t;
    }

    /// <summary>
    /// The shops of every squad: a faction shop's (<see cref="StockFactionShop"/>), else <see cref="StockSquad"/>; each squad is then marked
    /// <see cref="Squad.StockChecked"/>.
    /// </summary>
    void Stock(World world)
    {
        foreach (var squad in world.Squads.All)
        {
            if (PlayersSquad(world, squad)) StockFactionShop(world, squad);
            else StockSquad(world, squad);

            squad.StockChecked = true;
        }
    }

    /// <summary>
    /// The shop of a squad not of the player's faction: made, refilled when due, given back to its containers, or its home's contents filled.
    /// </summary>
    void StockSquad(World world, Squad squad)
    {
        bool living = Living(world, squad);
        if (squad.Shop is { } open) SettleView(world, open, squad);

        if (squad.Shop is { Building: not null } or { UsesBags: true } && !living)
        {
            // Nobody of the squad is left alive: its containers or worn backpacks keep the goods, as the original's do (artifacts included).
            squad.Shop = null;
            return;
        }

        if (squad.Shop is { Building: not null } or { UsesBags: true } && TemplateOf(squad.TemplateId) is null && !TradesWith(world, squad))
        {
            // A squad that keeps no shop traded from its home's containers or its members' worn backpacks (StockFor) only for that trade.
            squad.Shop = null;
            return;
        }

        if (squad.Shop is { } shop)
        {
            if (!DailyRestock.Due(world, shop) || TemplateOf(squad.TemplateId) is not { } again) return;

            Refill(world, squad, shop, again);
        }
        else if (living && TemplateOf(squad.TemplateId) is { } template) MakeShop(world, squad, template);
        else if (squad.HomeBuilding is { } home && HomeTemplateOf(squad.TemplateId) is { } contents
            && ShopFiller.VendorLinks(contents, FactionRecord(squad.Faction)).Count > 0)
        {
            FillHome(world, squad, contents, home);
        }
    }

    /// <summary>
    /// Whether the squad is of the player's faction (the world's or the data's).
    /// </summary>
    bool PlayersSquad(World world, Squad squad) => PlayersFaction(world, squad.Faction);

    /// <summary>
    /// The cats <paramref name="shop"/> of <paramref name="squad"/> has for the trades of <paramref name="purse"/>: with the server's per-player
    /// vendor cats its share (<see cref="Shop.PurseFor"/>), else the squad's <see cref="Squad.Money"/>.
    /// </summary>
    long ShopMoney(World world, Squad squad, Shop shop, PlayerFaction purse)
    {
        // The saved purse excludes the tier allowance. Trades can spend either part, including a player's private share.
        int bonus = squad.TownOwn && !PlayersSquad(world, squad) ? world.Projects.VendorBonus(world, squad.Town) : 0;
        long balance = squad.Money + bonus;
        if (PerPlayerPurse(world, squad)) return shop.PurseFor(purse.Index, balance);

        return Math.Max(0, balance);
    }

    /// <summary>
    /// Pays <paramref name="amount"/> cats of a trade of <paramref name="purse"/> into <paramref name="shop"/> of <paramref name="squad"/>
    /// (negative: out of it): into its share with the server's per-player vendor cats, else into the squad's <see cref="Squad.Money"/>.
    /// </summary>
    void PayShop(World world, Squad squad, Shop shop, PlayerFaction purse, long amount)
    {
        if (PerPlayerPurse(world, squad)) shop.AddToPurse(purse.Index, amount);
        else squad.Money += amount;
    }

    /// <summary>
    /// Whether the shop of <paramref name="squad"/> keeps a purse per player faction (<see cref="World.PerPlayerVendorCats"/>): never a shop of the
    /// player's faction, whose purse is that faction's own money.
    /// </summary>
    bool PerPlayerPurse(World world, Squad squad) => world.PerPlayerVendorCats && !PlayersSquad(world, squad);

    /// <summary>
    /// Sets the purse of <paramref name="shop"/> of <paramref name="squad"/> by a fill: the squad's <see cref="Squad.Money"/>, every player faction's
    /// share dropped.
    /// </summary>
    static void SetPurse(Squad squad, Shop shop, long money)
    {
        squad.Money = money;
        shop.ClearPlayerPurses();
    }

    /// <summary>
    /// Whether <paramref name="faction"/> is the player's (the world's or the data's).
    /// </summary>
    internal bool PlayersFaction(World world, int faction) => faction >= 0 && (world.Players.Of(faction) is not null || faction == _data.PlayerFaction);

    /// <summary>
    /// Tracks the squads whose standing home building a player character is in or on, or left within
    /// <see cref="World.InteriorKeepOpenSeconds"/> (<see cref="Squad.HomeInteriorShown"/>): the original's interior view (<c>FUN_1407f7230</c>,
    /// every frame over the player's characters, <c>PlayerInterface</c> <c>+0x2b0</c>) builds the interior parts of each building such a character's
    /// location (slot 59) names (<c>FUN_140562540</c>, <c>FUN_140561d10</c>) and resets its keep-open timer (<c>BuildingInterior +0x28</c>) to 10 s;
    /// once none is there, <c>FUN_14054a790</c> counts it down by game time and <c>FUN_14054b690</c> frees the parts (<c>FUN_14054b130</c>) below 0.
    /// Every tick, as the original's every frame (a server: every <see cref="ServerShownHomesEvery"/>, the keep-open time being seconds); a squad only once a stock pass has looked at it (<see cref="Squad.StockChecked"/>).
    /// </summary>
    void MarkShownHomes(World world)
    {
        if (world.Settings.Server is not null && !world.Beat(ServerShownHomesEvery, TickPhases.TradeCheck)) return;

        PlayerBuildings(world);
        if (_playerBuildings.Count == 0 && !_anyShownHome) return;

        long keepOpenUntil = world.Tick + (long)Math.Ceiling(World.InteriorKeepOpenSeconds / world.TickSeconds);
        bool anyShown = false;

        foreach (var squad in world.Squads.All)
        {
            if (!squad.StockChecked) continue;

            if (squad.HomeBuilding is { } home && _playerBuildings.Contains(home.Key) && !world.Fixtures.IsDestroyed(home))
            {
                squad.HomeInteriorShown = true;
                squad.HomeInteriorUntilTick = keepOpenUntil;
                anyShown = true;
                continue;
            }

            if (!squad.HomeInteriorShown) continue;

            if (squad.HomeBuilding is null || world.Fixtures.IsDestroyed(squad.HomeBuilding) || world.Tick > squad.HomeInteriorUntilTick)
            {
                squad.HomeInteriorShown = false;
                squad.HomeInteriorUntilTick = 0;
            }
            else anyShown = true;
        }

        _anyShownHome = anyShown;
    }

    /// <summary>
    /// Gathers into <see cref="_playerBuildings"/> the building each living player character stands in or on (<see cref="Perception.SightMap.LocationOf"/>).
    /// </summary>
    void PlayerBuildings(World world)
    {
        _playerBuildings.Clear();
        var table = world.Characters;

        foreach (int s in table.Slots(ColdColumn.Player))
        {
            if (!table.Next[s].Alive || table.Cold(s) is not { IsPlayer: true }) continue;

            int place = world.Sight.LocationOf(s);
            if (place >= 0) _playerBuildings.Add(world.Sight.PlaceKey(place));
        }
    }

    /// <summary>
    /// Makes a trader squad's shop and its first fill.
    /// </summary>
    void MakeShop(World world, Squad squad, SquadTemplate template)
    {
        // A squad with a home building stocks only that building's containers, whether or not it made prisoner or slave squads, and never a squad
        // stock; a home without stock containers gets nothing (FUN_140583a10 / FUN_1404ff5e0 / FUN_14095b210, Verified). Only a squad with no home
        // building has a squad shop (s14-f26), whose goods lie in its members' worn backpacks when they wear any (FUN_14095ab10 / FUN_140953850,
        // Verified).
        var terms = TermsOf(squad, template);
        squad.Shop = squad.HomeBuilding is { } home
            ? Shop.ForBuilding(home, terms)
            : new Shop { Terms = terms, UsesBags = HasBags(world, squad) };
        if (squad.Shop is null) return;

        Refill(world, squad, squad.Shop, template);
    }

    /// <summary>
    /// The shops over <paramref name="building"/>'s stock containers move off it, a stored squad's too: the building is no longer their squad's
    /// (<see cref="Locks.FixtureRegistry.TakeOverBuilding"/>, after its squads moved out) and its containers keep the goods (<see cref="MovedShop"/>).
    /// </summary>
    internal static void LoseBuilding(World world, string building)
    {
        foreach (var squad in world.Squads.All)
            if (squad.Shop is { } shop && shop.Building == building) squad.Shop = MovedShop(shop, squad.HomeBuilding, HasBags(world, squad));

        foreach (var platoon in world.Platoons.All)
        {
            if (platoon.Stored is { Shop: { } shop } stored && shop.Building == building)
                stored.Shop = MovedShop(shop, stored.HomeBuilding, HasBags(stored));
        }
    }

    /// <summary>
    /// A shop moved to its squad's new home: over the home's stock containers (null without), else a squad shop (bag-backed when
    /// <paramref name="usesBags"/>), as <see cref="MakeShop"/> makes one. Its fill count and restock time carry over, so the next fill is a restock
    /// and rolls no special items again.
    /// </summary>
    static Shop? MovedShop(Shop old, Meitou.Data.World.TownBuilding? home, bool usesBags)
    {
        var shop = home is not null ? Shop.ForBuilding(home, old.Terms) : new Shop { Terms = old.Terms, UsesBags = usesBags };
        if (shop is null) return null;

        shop.Fills = old.Fills;
        shop.NextRestockTick = old.NextRestockTick;
        shop.RestockMidnight = old.RestockMidnight;
        return shop;
    }

    /// <summary>
    /// The trade terms of <paramref name="squad"/>: its town and faction, and the template's buy mult and stolen and illegal goods flags.
    /// </summary>
    internal static Trader TermsOf(Squad squad, SquadTemplate? template) =>
        new(squad.Town, squad.Faction, template?.BuyMult ?? 1, template?.BuysStolen ?? false, template?.BuysIllegal ?? false);

    /// <summary>
    /// A trade opened with a member of a squad that has no shop yet: a trader squad gets its shop now; any other trades from what the original's
    /// window shows (docs/game/economy.md "Who trades"): a homeless squad (such as the Traders Guild's <c>Caravan</c>: <c>vendors</c> but no
    /// <c>is trader</c>) from its members' worn backpacks via <see cref="ShopView"/> (the pack animals' loads, <see cref="Items.PackLoad"/>, staying
    /// in their bags to be looted if killed), or from an empty stock when none wears a bag; a housed one from its home's stock containers for that
    /// trade (<see cref="Stock"/> drops a bag-backed or housed unfilled shop once the trade ends), none without.
    /// </summary>
    void StockFor(World world, int t)
    {
        if (world.Squads.Find(world.Characters.Cold(t)!.SquadId) is not { Shop: null } squad || PlayersSquad(world, squad))
            return;

        if (TemplateOf(squad.TemplateId) is { } template)
        {
            MakeShop(world, squad, template);
            return;
        }

        squad.Shop = UnfilledShop(world, squad, TemplateRecord(_data, squad.TemplateId));
    }

    /// <summary>
    /// Whether any living member of <paramref name="squad"/> wears a backpack with an inventory.
    /// </summary>
    internal static bool HasBags(World world, Squad squad)
    {
        var table = world.Characters;

        foreach (var m in squad.Members)
            if (table.TryResolveNext(m, out int slot) && table.Cold(slot) is { DiedTick: < 0, Inventory.Backpack.Contents: not null })
                return true;

        return false;
    }

    /// <summary>
    /// Whether any living member of <paramref name="stored"/> wears a backpack with an inventory.
    /// </summary>
    static bool HasBags(StoredSquad stored)
    {
        foreach (var m in stored.Members)
            if (m.Cold.Inventory?.Backpack?.Contents is not null) return true;

        return false;
    }

    /// <summary>
    /// The worn backpacks of <paramref name="squad"/>'s living members, pack animals first (<c>FUN_140952f70</c>, <c>FUN_14096a190</c>,
    /// <b>Verified</b>). With <paramref name="standingOnly"/>, skips members that are down (<see cref="CharacterFacts.Down"/>), as the squad stock
    /// filler <c>FUN_14095ab10</c> does; otherwise includes every living member, as the trader window <c>FUN_140953850</c> does.
    /// </summary>
    internal static List<StockBox> SquadBags(World world, Squad squad, bool standingOnly)
    {
        var table = world.Characters;
        var animals = new List<StockBox>();
        var people = new List<StockBox>();

        foreach (var m in squad.Members)
        {
            if (!table.TryResolveNext(m, out int slot)
                || table.Cold(slot) is not { DiedTick: < 0, Inventory.Backpack.Contents: { } bag } cold)
            {
                continue;
            }

            if (standingOnly && CharacterFacts.Down(cold)) continue;

            var box = new StockBox(bag, "backpack_content") { Bag = cold.Inventory.Backpack };
            if (CharacterFacts.Animal(cold)) animals.Add(box);
            else people.Add(box);
        }

        animals.AddRange(people);
        return animals;
    }

    /// <summary>
    /// The shop of a squad whose template fills none: a housed squad's over its home's stock containers (null without), else a bag-backed squad
    /// shop when its members wear backpacks or an empty virtual stock otherwise.
    /// </summary>
    internal static Shop? UnfilledShop(World world, Squad squad, SquadTemplate? template) =>
        squad.HomeBuilding is { } home
            ? Shop.ForBuilding(home, TermsOf(squad, template))
            : new Shop { Terms = TermsOf(squad, template), UsesBags = HasBags(world, squad) };

    /// <summary>
    /// Whether the trader of any seat's trade is of <paramref name="squad"/>.
    /// </summary>
    bool TradesWith(World world, Squad squad) => _windows.Any(w => TradesWith(world, w, squad));

    /// <summary>
    /// Whether the trader of <paramref name="w"/> is of <paramref name="squad"/>.
    /// </summary>
    static bool TradesWith(World world, TradeWindow w, Squad squad) =>
        world.Characters.TryResolveNext(w.Trader, out int t) && world.Characters.Cold(t)!.SquadId == squad.Id;

    /// <summary>
    /// The squad template <paramref name="id"/> names; null when it names none.
    /// </summary>
    internal static SquadTemplate? TemplateRecord(PopulationData data, string id) =>
        data.Db.Find(id) is { } r && SquadFactory.IsTemplate(r) ? SquadTemplate.From(r) : null;

    /// <summary>
    /// Whether someone of the squad is alive.
    /// </summary>
    static bool Living(World world, Squad squad)
    {
        var table = world.Characters;
        foreach (var m in squad.Members)
            if (table.TryResolveNext(m, out int slot) && table.Cold(slot) is { DiedTick: < 0 }) return true;

        return false;
    }

    /// <summary>
    /// A shop whose squad is dropped, unloaded, made afresh or all dead writes what its trader window changed into its containers or worn backpacks
    /// (<see cref="SettleView"/>), which keep the goods for the next shop or looting, as the original's do.
    /// </summary>
    internal static void Settle(World world, Shop shop) => world.SystemOf<TradeSystem>()?.SettleView(world, shop);

    /// <summary>
    /// <see cref="Settle(World, Shop)"/> with the squad that owns <paramref name="shop"/> (used before a bag-backed squad's members leave the
    /// world).
    /// </summary>
    internal static void Settle(World world, Squad squad, Shop shop) => world.SystemOf<TradeSystem>()?.SettleView(world, shop, squad);

    /// <summary>
    /// The FACTION record of faction <paramref name="faction"/>; null for none.
    /// </summary>
    Data.GameRecord? FactionRecord(int faction) => (uint)faction < (uint)_data.Factions.Count ? _data.Db.Find(_data.FactionRecord(faction).Id) : null;

    /// <summary>
    /// The home-filling template of <paramref name="id"/> (<see cref="HomeFill"/>), cached.
    /// </summary>
    SquadTemplate? HomeTemplateOf(string id)
    {
        if (!_homeTemplates.TryGetValue(id, out var t)) _homeTemplates[id] = t = HomeFill(_data.Db.Find(id));

        return t;
    }

    /// <summary>
    /// The squad template of a record that fills a home: a squad that is no trader with vendors, with vendors or of a housing designation.
    /// </summary>
    static SquadTemplate? HomeFill(Data.GameRecord? r)
    {
        if (r is null || !SquadFactory.IsTemplate(r) || SquadTemplate.From(r) is not { } fill) return null;
        if (fill.IsTrader && fill.Vendors.Count != 0) return null;
        return fill.Vendors.Count > 0 || fill.BuildingDesignation is 2 or 3 or 5 or 6 or 8 or 9 or 11 ? fill : null;
    }

    /// <summary>
    /// A housed squad with <c>vendors</c> that is no trader (a resident's <c>house contents</c>): the building filler fills its home's storage
    /// containers as a trader's (the squad factory <c>FUN_140583a10</c> tests <c>vendors</c>, not <c>is trader</c>, <b>Observed</b>), unlocking them;
    /// the units are spread over them as the filler does (<see cref="HomeStock"/>) and what fits nowhere is lost. Once, when the squad is made or
    /// remade (<see cref="Squad.HomeFilled"/>), with the specials: only a trader's platoon restocks on a timer, so an emptied home stays empty, and the
    /// factory's fill clears the containers it uses (docs/game/economy.md "Building shops"). The purse is not touched.
    /// </summary>
    void FillHome(World world, Squad squad, SquadTemplate template, Meitou.Data.World.TownBuilding home)
    {
        if (squad.HomeFilled) return;

        var terms = new Trader(squad.Town, squad.Faction, template.BuyMult, template.BuysStolen, template.BuysIllegal);
        squad.HomeFilled = StockHome(world, home, template, terms, (ulong)squad.Id, squad.Id, keepFilled: false);
    }

    /// <summary>
    /// A home whose template made no squad (a ruin's or a shed's contents: every list empty, or every count 0) is stocked once when the town is made:
    /// the squad factory (<c>FUN_140583a10</c>, <b>Verified</b>) calls the building filler <c>FUN_14095b210</c> with the specials when the template
    /// has vendor lists (its own or its building designation's, by the faction) or special items, and no refresh follows (no platoon restocks it).
    /// Base data: 26 empty templates hold vendors or special items (the lost libraries, ghost bars, Flotsam safehouse).
    /// </summary>
    public void StockEmptyHome(World world, Meitou.Data.World.TownBuilding home, SquadTemplate template, int site, int faction)
    {
        if (!HoldsStock(template, FactionRecord(faction))) return;

        var links = ShopFiller.VendorLinks(template, FactionRecord(faction));
        StockHome(world, home, template, new Trader(site, faction, template.BuyMult, template.BuysStolen, template.BuysIllegal),
            Rng.StableHash(home.Key), -1, keepFilled: true,
            placed: (usable, fill) => world.LootRecovery.RecordFill(_data.Db, home.Key, links, usable, fill));
    }

    /// <summary>
    /// Whether the template stocks anything: vendor lists for it and its faction, or special items or map items.
    /// </summary>
    bool HoldsStock(SquadTemplate template, Data.GameRecord? faction) =>
        ShopFiller.VendorLinks(template, faction).Count > 0
        || _data.Db.Find(template.Id) is { } r && (r.GetReferences("special items").Count > 0 || r.GetReferences("special map items").Count > 0);

    /// <summary>
    /// The building filler (<c>FUN_14095b210</c>, <b>Observed</b>) returns at once for a building that is another object's child: its location hand
    /// <c>+0x88</c> not null (set only from a parent), its parent <c>+0x238</c> set (a turret mounted on a building) or its door flag <c>+0x1a0</c>
    /// (<c>DoorStuff</c>, made only for a parent building's door). A level-data home is none of these; a turret post is. Every home fill is a first
    /// fill, with the specials. <paramref name="keepFilled"/>: a home holding anything but unique items is left as it is (engine choice for
    /// <see cref="StockEmptyHome"/>, which runs when a town is built); else the containers used are cleared but their unique items
    /// (<see cref="PlaceFill"/>). False, nothing done, while a stock container of the home is not registered yet (the fill is tried again).
    /// <paramref name="placed"/> is told the containers used and the fill once it is placed. <paramref name="specials"/> false leaves the
    /// template's special items out (a later fill of the server's loot respawn, <see cref="RefillHomes"/>). <paramref name="squad"/>: the squad the
    /// home houses, -1 for a squadless home (told to the stock fill filters, <see cref="StockFill.Squad"/>).
    /// </summary>
    bool StockHome(World world, Meitou.Data.World.TownBuilding home, SquadTemplate template, Trader terms, ulong key, int squad, bool keepFilled,
        Action<List<StockBox>, ShopFill>? placed = null, bool specials = true)
    {
        if (home.Turret is not null) return true;

        var boxes = StockBoxes(world, home, out bool all);
        if (!all) return false;
        if (boxes.Count == 0 || keepFilled && boxes.Any(b => b.Grid.Items.Any(i => !i.Unique))) return true;
        if (Shop.ForBuilding(home, terms) is not { } merged) return true;

        var usable = OpenBoxes(world, boxes, template, terms.Faction);
        if (usable.Count == 0) return true;

        merged.Fills = (int)world.Tick;
        var fill = ShopFiller.Roll(merged, template, Market(world), _data, world.VendorTables, world.Seed, key, specials);
        ReportFill(world, fill, -1, new StockFill(world.Tick, squad, terms.Site, terms.Faction, template.Id, Home: true));
        PlaceFill(world, usable, fill, terms, key, merged.Fills);
        placed?.Invoke(usable, fill);
        LockFilled(usable);
        return true;
    }

    /// <summary>
    /// Passes a fill's units through the code mods' stock fill filters (<see cref="IStockFillFilter"/>), then tells the item-created observers of its
    /// units and special items (<see cref="ItemCreatedKind.ShopStock"/>), before they are placed.
    /// </summary>
    static void ReportFill(World world, ShopFill fill, int squad, in StockFill context)
    {
        world.StockFillFilters.Pass(world, context, fill.Units);
        ItemCreatedObservers.ReportAll(world, ItemCreatedKind.ShopStock, fill.Units, CharacterId.None, squad);
        ItemCreatedObservers.ReportAll(world, ItemCreatedKind.ShopStock, fill.Specials, CharacterId.None, squad);
    }

    /// <summary>
    /// What a squad's own shop fill (trader stock, worn bags or building shop) is for, told to the stock fill filters (<see cref="ReportFill"/>).
    /// </summary>
    static StockFill SquadFill(World world, Squad squad, SquadTemplate template) =>
        new(world.Tick, squad.Id, squad.Town, squad.Faction, template.Id, Home: false);

    /// <summary>
    /// The building filler unlocks every stock container, then keeps those that can hold what the lists make (<c>FUN_14095b210</c>,
    /// <c>FUN_14095a5b0</c>); the others stay unlocked (and untouched unless <see cref="World.ShopRestockClearFix"/> clears them on a restock).
    /// </summary>
    List<StockBox> OpenBoxes(World world, List<StockBox> boxes, SquadTemplate template, int faction)
    {
        foreach (var box in boxes)
            if (box.Fixture?.Lock is { } l) l.Locked = false;

        return HomeStock.Usable(boxes, VendorEntries(world, template, faction));
    }

    /// <summary>
    /// The filler locks each container it used that holds something (<c>FUN_1409565e0</c>, #328).
    /// </summary>
    internal static void LockFilled(List<StockBox> usable)
    {
        foreach (var box in usable)
            if (box.Fixture?.Lock is { } l) l.Locked = box.Grid.Items.Count > 0;
    }

    /// <summary>
    /// The home's stock containers (<see cref="Meitou.Data.World.TownFixture.HoldsShopStock"/>) with their records' storage rules;
    /// <paramref name="all"/> false when some are not registered.
    /// </summary>
    internal List<StockBox> StockBoxes(World world, Meitou.Data.World.TownBuilding home, out bool all)
    {
        var boxes = new List<StockBox>();
        all = true;

        foreach (var f in home.Fixtures)
        {
            if (!f.HoldsShopStock) continue;

            if (world.Fixtures.Find(f.Id) is { Contents: not null } box) boxes.Add(BoxOf(box));
            else all = false;
        }

        return boxes;
    }

    /// <summary>
    /// A shop's backing inventories: a building shop's registered stock containers in order (<paramref name="all"/> false when some are not
    /// registered); a bag-backed squad shop's living members' worn backpacks, pack animals first (<see cref="SquadBags"/>); else a virtual squad
    /// shop's own <see cref="Shop.Stock"/>.
    /// </summary>
    List<StockBox> BoxesOf(World world, Shop shop, Squad? squad, out bool all)
    {
        all = true;
        if (shop.Building is null)
        {
            if (!shop.UsesBags) return [new StockBox(shop.Stock)];

            squad ??= OwnerOf(world, shop);
            return squad is null ? [] : SquadBags(world, squad, standingOnly: false);
        }

        var boxes = new List<StockBox>(shop.Containers.Count);

        foreach (var id in shop.Containers)
            if (world.Fixtures.Find(id) is { Contents: not null } box) boxes.Add(BoxOf(box));

        all = boxes.Count == shop.Containers.Count;
        return boxes;
    }

    /// <summary>
    /// The squad owning <paramref name="shop"/>; null when none holds it.
    /// </summary>
    static Squad? OwnerOf(World world, Shop shop)
    {
        foreach (var squad in world.Squads.All)
            if (ReferenceEquals(squad.Shop, shop)) return squad;

        return null;
    }

    /// <summary>
    /// A stock container with its record's storage rules.
    /// </summary>
    StockBox BoxOf(Locks.Fixture box)
    {
        var record = _data.Db.Find(box.RecordId);

        return new StockBox(box, record is null ? null : _storageRecords.Data(_data.Db, record));
    }

    /// <summary>
    /// Every entry of the tables of the vendor lists the template stocks from (<see cref="ShopFiller.VendorLinks"/>): the usable-container test
    /// fetches them from the session's list cache as the draw does (<c>FUN_14095a5b0</c> -> <c>FUN_140959d30</c> -> <c>FUN_1409592a0</c>,
    /// <b>Verified</b>, decompile).
    /// </summary>
    List<VendorEntry> VendorEntries(World world, SquadTemplate template, int faction)
    {
        var entries = new List<VendorEntry>();

        foreach (var link in ShopFiller.VendorLinks(template, FactionRecord(faction)))
        {
            if (_data.Db.Find(link.Id) is { Type: Data.Fcs.FcsRecordType.VendorList } record)
                entries.AddRange(world.VendorTables.Fetch(_data, VendorList.From(_data.Db, record), faction).Entries);
        }

        return entries;
    }

    /// <summary>
    /// Fills the shop again (the specials on its first fill), sets the squad's purse unless the fill made no unit, fills a building shop's
    /// containers (<see cref="RefillBuilding"/>), and sets the next restock (<see cref="DailyRestock.Schedule"/>). A building shop none of whose
    /// containers is registered waits: the original's filler returns while the building or its interior is missing and is called again
    /// (docs/game/economy.md "Building shops").
    /// </summary>
    void Refill(World world, Squad squad, Shop shop, SquadTemplate template)
    {
        bool done = shop.Building is not null ? RefillBuilding(world, squad, shop, template) : RefillSquad(world, squad, shop, template);
        if (!done) return;

        DailyRestock.Schedule(world, shop, template, PlayersSquad(world, squad));
    }

    /// <summary>
    /// A squad shop's fill (<c>FUN_14095ab10</c>, <see cref="ShopFiller.StockSquad"/> or <see cref="RefillSquadBags"/>), its window built again when
    /// the trade shows it; false (it waits) while an item lifted from the window is held. A faction shop's purse is left as it is, and its stock
    /// keeps no money item.
    /// </summary>
    bool RefillSquad(World world, Squad squad, Shop shop, SquadTemplate template)
    {
        if (shop.View.Live && StockHeld(world, shop)) return false;
        if (shop.UsesBags) return RefillSquadBags(world, squad, shop, template);

        float stockMult = PlayersSquad(world, squad) ? 1 : world.VendorStockMult;
        var fill = ShopFiller.Roll(shop, template, Market(world), _data, world.VendorTables, world.Seed, (ulong)squad.Id, specials: shop.Fills == 0,
            stockMult);
        ReportFill(world, fill, squad.Id, SquadFill(world, squad, template));
        ItemsGone.NoteCleared(world, shop.Stock);
        var purse = ShopFiller.StockSquad(shop, fill, Market(world));

        // A faction shop's purse holds only what trades and its mod put in (Meitou: no fill makes money for the player's faction), and the money
        // stacks a fill places (never shown in the window) are taken out, so none reaches a player character when the shop ends.
        if (purse is { } set && !PlayersSquad(world, squad)) SetPurse(squad, shop, set);
        if (PlayersSquad(world, squad)) shop.Stock.Items.RemoveAll(i => i.ItemFunction == PlayerSystem.MoneyFunction);

        ReopenView(world, shop, squad);
        return true;
    }

    /// <summary>
    /// A homeless trader squad's fill into its standing members' worn backpacks (<c>FUN_14095ab10</c>, <c>FUN_140952f70</c>, <b>Verified</b>):
    /// pack animals' bags first (<c>FUN_14096a190</c>), then humanoids', non-unique items cleared (<c>FUN_14074a5b0</c>), specials and dearest units
    /// placed first; with no standing member wearing a bag nothing is rolled or cleared and the purse stays, while the refresh time still moves on
    /// (<c>FUN_1404ff5e0</c>).
    /// </summary>
    bool RefillSquadBags(World world, Squad squad, Shop shop, SquadTemplate template)
    {
        var bags = SquadBags(world, squad, standingOnly: true);
        if (bags.Count == 0)
        {
            shop.Fills++;   // the first fill, and with it the specials, is spent
            return true;
        }

        var fill = ShopFiller.Roll(shop, template, Market(world), _data, world.VendorTables, world.Seed, (ulong)squad.Id, specials: shop.Fills == 0,
            world.VendorStockMult);
        ReportFill(world, fill, squad.Id, SquadFill(world, squad, template));
        ClearBoxes(world, bags);
        if (ShopFiller.StockBoxes(bags, shop, fill, Market(world)) is { } purse) SetPurse(squad, shop, purse);

        ReopenView(world, shop, squad);
        return true;
    }

    /// <summary>
    /// A building shop's fill (<c>FUN_14095b210</c>): every container unlocked; on a restock with <see cref="World.ShopRestockClearFix"/> on,
    /// non-unique items are cleared from every container; with none that can hold what the lists make nothing is stocked (no stock, purse or
    /// specials; the restock time still moves on, <c>FUN_1404ff5e0</c>); else the fill is placed in the usable ones (<see cref="PlaceFill"/>), the
    /// purse set from what was placed, and those holding something are locked again. False while it waits (<see cref="Refill"/>).
    /// </summary>
    bool RefillBuilding(World world, Squad squad, Shop shop, SquadTemplate template)
    {
        // Not while an item lifted from the window is held (it goes back to the grid it came from), nor before a save's goods are handed over.
        bool held = shop.View.Live && StockHeld(world, shop);
        var boxes = BoxesOf(world, shop, squad, out _);
        if (squad.HomeBuilding is null || boxes.Count == 0 || held || shop.View.Pending) return false;

        // A restock (not the first fill) waits, its time unmoved, while a player character has shown the home's interior (FUN_1404ff5e0
        // returns while the building's BuildingInterior +0x10 is set). With the server's daily restock, players inside the shop do not block it
        // (only an open container window in the building still waits, so looted containers are not cleared under an open window).
        if (shop.Fills > 0 && (world.DailyRestock ? ContainerOpenIn(world, squad.HomeBuilding.Key) : squad.HomeInteriorShown)) return false;

        template = world.Projects.Stock(world, squad.Town, template);
        var usable = OpenBoxes(world, boxes, template, shop.Terms.Faction);
        bool clearAll = world.ShopRestockClearFix && shop.Fills > 0;
        if (clearAll) ClearBoxes(world, boxes);
        if (usable.Count == 0)
        {
            if (clearAll) ReopenView(world, shop, squad);
            shop.Fills++;   // the first fill, and with it the specials, is spent
            return true;
        }

        var fill = ShopFiller.Roll(shop, template, Market(world), _data, world.VendorTables, world.Seed, (ulong)squad.Id, specials: shop.Fills == 0,
            world.VendorStockMult);
        ReportFill(world, fill, squad.Id, SquadFill(world, squad, template));
        if (PlaceFill(world, usable, fill, shop.Terms, (ulong)squad.Id, shop.Fills) is { } value)
            SetPurse(squad, shop, ShopFiller.Purse(fill, value));

        LockFilled(usable);
        ReopenView(world, shop, squad);
        return true;
    }

    /// <summary>
    /// Removes every non-unique item from each container in <paramref name="boxes"/> (<c>FUN_14074a5b0</c>).
    /// </summary>
    static void ClearBoxes(World world, List<StockBox> boxes)
    {
        foreach (var box in boxes)
        {
            ItemsGone.NoteCleared(world, box.Grid);
            box.Grid.Items.RemoveAll(i => !i.Unique);
        }
    }

    /// <summary>
    /// Places a building fill as the building filler does (<c>FUN_14095b210</c>, <b>Verified</b>, decompile): the usable containers, and only
    /// those, cleared but their unique items (<c>FUN_14074a5b0</c>); each special item into the first that takes it of a fresh shuffle of them
    /// (<c>FUN_14096ac50</c>); then the units spread over them by unit value (<see cref="HomeStock.Spread"/>, <see cref="Market.UnitValue"/>), what a
    /// stock multiplier added after them (<see cref="ShopFill.Turns"/>). What fits nowhere is lost. Returns the placed units' value at full price
    /// (the original sums the placed items' stack price, <c>vfunc 0x290</c>), or null when the fill made no unit.
    /// </summary>
    long? PlaceFill(World world, List<StockBox> usable, ShopFill fill, Trader terms, ulong key, int fills)
    {
        ClearBoxes(world, usable);

        var rng = new RandomStream(world.Seed, Rng.Mix(key ^ SpreadSalt ^ ((ulong)fills << 40)), RngPurpose.Trade);
        foreach (var special in fill.Specials) HomeStock.PlaceShuffled(usable, special, ref rng);
        if (fill.Units.Count == 0) return null;

        var market = Market(world);
        long value = 0;
        bool added = false;
        foreach (var turn in fill.Turns())
        {
            foreach (var item in HomeStock.Spread(usable, turn, market.UnitValue, ref rng, scoring: !added))
                value += market.StackPrice(item, false, terms, terms.Faction);

            added = true;
        }

        return value;
    }

    /// <summary>
    /// The shop a character trades for: its squad's (null: not a trader).
    /// </summary>
    public static Shop? ShopOf(World world, CharacterCold cold) => cold.SquadId >= 0 ? world.Squads.Find(cold.SquadId)?.Shop : null;

    #endregion

    #region Home refills (Meitou only)

    /// <summary>
    /// The server's unique respawn (<see cref="World.UniqueRespawnHours"/>): a town's unique items gone from its containers are put back.
    /// </summary>
    readonly UniqueRespawn _uniques;

    /// <summary>
    /// The towns' buildings by key with their town's site, listed again at each <see cref="RefillHomes"/> pass with a clock running (a town's
    /// override replaces its buildings).
    /// </summary>
    readonly Dictionary<string, (Meitou.Data.World.TownBuilding Building, int Site)> _refillHomes = new(StringComparer.Ordinal);
    /// <summary>
    /// <see cref="PopulationData.SitesVersion"/> at which <see cref="_refillHomes"/> was last built (-1: never).
    /// </summary>
    int _refillHomesVersion = -1;

    /// <summary>
    /// The server's loot respawn for homes (<see cref="World.LootRespawnHours"/>, <see cref="HomeRefill"/>; docs/simulation.md "Loot respawn"):
    /// each building whose clock runs is looked at (<see cref="StepRefill"/>); one that is filled again, or never will be, ends its clock.
    /// </summary>
    void RefillHomes(World world)
    {
        if (world.LootRespawnHours <= 0) return;

        var running = world.HomeRefill.Running(world);
        if (running.Count == 0) return;

        ListRefillHomes();
        foreach (string key in running)
        {
            if (world.HomeRefill.DueAt(world, key) is { } due && StepRefill(world, key, due)) world.HomeRefill.End(key);
        }
    }

    /// <summary>
    /// One building's clock; true when it ends. A building the data no longer has ends once due. One whose containers are all registered and
    /// that is never filled (<see cref="RefillTemplate"/>) ends at once, so its containers promise no refill. Else its containers are marked with
    /// the hour its stock comes again (<see cref="MarkRefill"/>, what a player reads off the container) and, once that hour has come, it is
    /// filled again (<see cref="RefillHome"/>) unless it has to wait.
    /// </summary>
    bool StepRefill(World world, string key, double due)
    {
        if (!_refillHomes.TryGetValue(key, out var home)) return world.GameHours >= due;

        var boxes = StockBoxes(world, home.Building, out bool all);
        var template = all ? RefillTemplate(world, home.Site, home.Building, boxes) : null;
        bool never = all && template is null;
        MarkRefill(world, home.Building, never ? 0 : (float)due);
        if (never) return true;
        if (template is null || world.GameHours < due || !RefillHome(world, home.Building, home.Site, boxes, template)) return false;

        MarkRefill(world, home.Building, 0);
        return true;
    }

    /// <summary>
    /// Lists every town's buildings into <see cref="_refillHomes"/> when <see cref="PopulationData.SitesVersion"/> has changed.
    /// </summary>
    void ListRefillHomes()
    {
        if (_refillHomesVersion == _data.SitesVersion) return;

        _refillHomes.Clear();
        foreach (var site in _data.Sites)
        {
            foreach (var b in site.Buildings) _refillHomes[b.Key] = (b, site.Index);
        }

        _refillHomesVersion = _data.SitesVersion;
    }

    /// <summary>
    /// Sets the hour the building's stock comes again on each of its registered containers (<see cref="Locks.Fixture.RefillDue"/>; 0: none).
    /// </summary>
    static void MarkRefill(World world, Meitou.Data.World.TownBuilding home, float due)
    {
        foreach (var f in home.Fixtures)
        {
            if (world.Fixtures.Find(f.Id) is { Contents: not null } box) box.RefillDue = due;
        }
    }

    /// <summary>
    /// Despawns and respawns a boss home building's stock containers when its boss respawns: clears every item (including uniques), ends any
    /// running home-refill clock, refills regular stock and special items from its template, and restores any missing town artifacts and specials
    /// for the building. The caller checks for shops and open containers.
    /// </summary>
    internal void ResetBossHome(World world, int site, Meitou.Data.World.TownBuilding home)
    {
        if (world.Fixtures.IsEmptied(home.Key) || world.Fixtures.IsDestroyed(home)) return;

        var boxes = StockBoxes(world, home, out bool all);
        if (!all || boxes.Count == 0 || boxes[0].Fixture is not { } first || PlayersFaction(world, first.Owner)) return;

        foreach (var box in boxes)
        {
            ItemsGone.Note(world, box.Grid);
            box.Grid.Items.Clear();
            if (box.Fixture?.Lock is { } l) l.Locked = false;
        }

        world.HomeRefill.End(home.Key);
        MarkRefill(world, home, 0);

        if (GoodsTemplate(world, site, home, first.Owner) is { } template)
        {
            var terms = new Trader(site, first.Owner, template.BuyMult, template.BuysStolen, template.BuysIllegal);
            StockHome(world, home, template, terms, Rng.StableHash(home.Key), -1, keepFilled: false, specials: true);
        }

        _uniques.RestoreForBoss(world, site, home);
    }

    /// <summary>
    /// Fills a due home again; false while it waits: a player has one of its containers open or a
    /// squad trades from its containers. Every stock container is emptied of all but its unique items, whatever a player left there, and the
    /// template's vendor lists are rolled and spread again as a home's first fill is (<see cref="StockHome"/>), without its special items, for the
    /// faction owning the containers and with no squad needed: a home whose residents are dead fills too.
    /// </summary>
    bool RefillHome(World world, Meitou.Data.World.TownBuilding home, int site, List<StockBox> boxes, SquadTemplate template)
    {
        if (StockInUse(world, home.Key)) return false;
        if (world.GuardLabLoot && (world.SystemOf<PopulationSystem>() is not { } pop || !pop.PrepareLabLootRefill(world, site, home))) return false;

        ClearBoxes(world, boxes);
        int faction = boxes[0].Fixture!.Owner;
        var terms = new Trader(site, faction, template.BuyMult, template.BuysStolen, template.BuysIllegal);
        return StockHome(world, home, template, terms, Rng.StableHash(home.Key), -1, keepFilled: false, specials: false);
    }

    /// <summary>
    /// The template a home is filled again from (<see cref="GoodsTemplate"/>, for the faction owning its stock containers
    /// <paramref name="boxes"/>, else <see cref="LostShopTemplate"/>); null for a building with no stock container, a human faction's, a bought or
    /// ruined one, a shop a trader still keeps, and one with nothing to stock.
    /// </summary>
    SquadTemplate? RefillTemplate(World world, int site, Meitou.Data.World.TownBuilding home, List<StockBox> boxes)
    {
        if (boxes.Count == 0 || boxes[0].Fixture is not { } first || PlayersFaction(world, first.Owner)) return null;
        if (world.Fixtures.IsEmptied(home.Key) || world.Fixtures.IsDestroyed(home)) return null;

        return GoodsTemplate(world, site, home, first.Owner) ?? LostShopTemplate(world, site, home);
    }

    /// <summary>
    /// The trader's template of a shop building no squad keeps a shop in any more (its traders are dead or gone, so nothing restocks it); null
    /// while a squad's shop has its stock there, and for a building that is no shop.
    /// </summary>
    SquadTemplate? LostShopTemplate(World world, int site, Meitou.Data.World.TownBuilding home)
    {
        if (world.Squads.All.Any(s => s.Shop?.Building == home.Key)) return null;

        return TemplateOf(world.Fixtures.HomeTemplate(_data, site, home)) ?? TemplateOf(world.Fixtures.ResidentsTemplate(home));
    }

    /// <summary>
    /// The template that stocks <paramref name="home"/>, of town <paramref name="site"/>, for faction <paramref name="owner"/>: the one it was
    /// housed for (<see cref="Locks.FixtureRegistry.HomeTemplate"/>), else the one it carries, when it fills a home (<see cref="HomeTemplateOf"/>,
    /// so no trader's shop, which restocks itself) and stocks something; null when neither does.
    /// </summary>
    SquadTemplate? GoodsTemplate(World world, int site, Meitou.Data.World.TownBuilding home, int owner)
    {
        SquadTemplate? Stocks(string id) => HomeTemplateOf(id) is { } template && HoldsStock(template, FactionRecord(owner)) ? template : null;

        return Stocks(world.Fixtures.HomeTemplate(_data, site, home)) ?? Stocks(world.Fixtures.ResidentsTemplate(home));
    }

    /// <summary>
    /// Server loot respawns can run with players inside. An open container window or a shop using the building's stock prevents a reset.
    /// </summary>
    internal static bool StockInUse(World world, string building) =>
        ContainerOpenIn(world, building) || world.Squads.All.Any(s => s.Shop?.Building == building);

    /// <summary>
    /// Whether a player's window is open on a container of <paramref name="building"/>.
    /// </summary>
    internal static bool ContainerOpenIn(World world, string building)
    {
        foreach (var seat in world.Players.Seats)
        {
            if (seat.OpenContainer is { } id && world.Fixtures.Find(id)?.Building == building) return true;
        }

        return false;
    }

    #endregion

    #region Shopkeepers of the player's faction (Meitou only)

    /// <summary>
    /// Whether a squad of the player's faction keeps a shop the player's characters can trade with (<see cref="SetSquadShop"/>, a faction shop): a
    /// code mod gave it one, the player does not lead it (<see cref="Squad.Independent"/>) and it keeps its own purse (<see cref="Squad.OwnPurse"/>),
    /// so what the player pays and is paid stays the faction's (docs/modding.md "Shopkeepers of the player's faction").
    /// </summary>
    public static bool FactionShopOpen(World world, Squad squad) => FactionShopOpen(squad, world.Players.Seats[0].Faction);

    /// <summary>
    /// <see cref="FactionShopOpen(World, Squad)"/> for the faction <paramref name="played"/> (a seat's own, in a trade).
    /// </summary>
    static bool FactionShopOpen(Squad squad, PlayerFaction played) => IsShopOpen(squad) && squad.Faction == played.Index;

    /// <summary>
    /// Whether the character in <paramref name="slot"/> offers Trade as a shopkeeper of the player's faction: a player character, alive, not held in
    /// a cage, not asleep and not fighting (a trade would not open, <see cref="CanOpen"/>), in a squad whose shop is open to the player
    /// (<see cref="FactionShopOpen"/>). Every such member offers it.
    /// </summary>
    public static bool KeepsFactionShop(World world, int slot) => KeepsFactionShop(world, slot, world.Players.Seats[0].Faction);

    /// <summary>
    /// <see cref="KeepsFactionShop(World, int)"/> for the shops open to <paramref name="played"/> (a seat's faction).
    /// </summary>
    public static bool KeepsFactionShop(World world, int slot, PlayerFaction played) =>
        FactionShopOf(world, slot) is >= 0 and var shop && shop == played.Index;

    /// <summary>
    /// The faction whose players the character in <paramref name="slot"/> keeps a faction shop for
    /// (<see cref="KeepsFactionShop(World, int, PlayerFaction)"/> is true for that faction only); -1 when it keeps none.
    /// </summary>
    public static int FactionShopOf(World world, int slot)
    {
        var table = world.Characters;
        if (table.Cold(slot) is not { IsPlayer: true, IsImprisoned: false, InCombat: false, SquadId: >= 0, Medical: not { Dead: true } } cold)
            return -1;

        if (Carrying.CarrySystem.Asleep(table, slot) || world.Squads.Find(cold.SquadId) is not { } squad) return -1;

        return IsShopOpen(squad) ? squad.Faction : -1;
    }

    /// <summary>
    /// Whether a squad keeps a faction shop open to its own faction's players (<see cref="FactionShopOpen(World, Squad)"/>'s test, whoever plays).
    /// </summary>
    static bool IsShopOpen(Squad squad) => squad is { Shop: not null, Independent: true, OwnPurse: true, Dead: false } && squad.Faction >= 0;

    /// <summary>
    /// Gives a squad of the player's faction a shop or ends it (<see cref="SetSquadShop"/>), noting the mod that set it; another mod's shop is left
    /// alone (<see cref="Factions.SquadManagement.MayChange"/>). A template that names no SQUAD_TEMPLATE refuses the command, with a log line. A new
    /// shop is a squad shop with the template's terms (none: of no template), first filled when that template is a trader's with vendor lists, and
    /// the squad gets its own purse when it has none. A shop it already has keeps its template and stock; only a new owner is noted.
    /// </summary>
    void SetShop(World world, PlayerSeat seat, SetSquadShop command)
    {
        if (world.Squads.Find(command.Squad) is not { Dead: false } squad || squad.Faction < 0 || squad.Faction != seat.Faction.Index) return;
        if (!Factions.SquadManagement.MayChange(squad.ShopOwner, command.Owner)) return;

        if (!command.On)
        {
            EndShop(world, squad);
            return;
        }

        string? id = command.Template is { Length: > 0 } named ? named : null;
        var template = id is not null ? TemplateRecord(_data, id) : null;
        if (id is not null && template is null && squad.Shop is null)
        {
            string from = command.Owner ?? "a mod";
            Console.WriteLine($"trade     SetSquadShop from {from}: '{id}' is no SQUAD_TEMPLATE string id; squad {squad.Id} gets no shop");
            return;
        }

        if (command.Owner is { Length: > 0 } owner) squad.ShopOwner = owner;
        GivePurse(squad);
        if (squad.Shop is not null) return;

        squad.ShopTemplate = id;
        squad.Shop = new Shop { Terms = TermsOf(squad, template) };
        if (id is not null && TemplateOf(id) is { } fills) Refill(world, squad, squad.Shop, fills);
    }

    /// <summary>
    /// A faction shop trades against its squad's own purse: a squad without one gets it here, empty and owned by no mod, so a load without the
    /// shop's mod leaves the money with the squad (only <see cref="Factions.SetSquadPurse"/> off moves it to the player's money).
    /// </summary>
    static void GivePurse(Squad squad)
    {
        if (squad.OwnPurse) return;

        squad.OwnPurse = true;
        squad.Money = 0;
    }

    /// <summary>
    /// A faction shop at each stock pass: what its window changed goes to its stock, and with a template that fills it restocks when due while a
    /// member lives, as a trader's squad shop (<see cref="Refill"/>), its purse untouched.
    /// </summary>
    void StockFactionShop(World world, Squad squad)
    {
        if (squad.Shop is not { } shop) return;

        SettleView(world, shop, squad);
        if (!DailyRestock.Due(world, shop) || squad.ShopTemplate is not { } id || TemplateOf(id) is not { } template || !Living(world, squad))
            return;

        Refill(world, squad, shop, template);
    }

    /// <summary>
    /// Ends a faction shop: an item the player holds from its window goes back into the window first, an open trade with it closes once the window
    /// is written back, and its goods go to its members (<see cref="GiveBack"/>). The purse stays (<see cref="Factions.SetSquadPurse"/> ends it).
    /// </summary>
    void EndShop(World world, Squad squad)
    {
        if (squad.Shop is { } shop)
        {
            ReturnStockHeld(world, shop);
            SettleView(world, shop, squad);
        }

        foreach (var w in _windows.Where(w => TradesWith(world, w, squad)))
        {
            EndTrade(world, w);
        }

        int dropped = GiveBack(world, squad);
        if (dropped > 0) world.PostAbout(squad.Faction, Loc.Tr("{1} item stack(s) of a closed shop were left on the ground.", dropped));
    }

    /// <summary>
    /// Puts the item each seat holds from <paramref name="shop"/>'s window back into it.
    /// </summary>
    void ReturnStockHeld(World world, Shop shop)
    {
        foreach (var w in _windows)
        {
            if (Shows(world, w, shop) && w.Seat.Held?.From.Holder == ItemHolder.Stock) world.SystemOf<PlayerSystem>()?.ReturnHeldItem(world, w.Seat);
        }
    }

    /// <summary>
    /// Takes a faction shop away: its goods go to the squad's members, else onto the ground (<see cref="HandOut"/>), and its owner and template are
    /// forgotten. Returns how many stacks went onto the ground.
    /// </summary>
    internal static int GiveBack(World world, Squad squad)
    {
        int dropped = squad.Shop is { } shop ? HandOut(world, squad, shop.Stock) : 0;

        squad.Shop = null;
        squad.ShopOwner = null;
        squad.ShopTemplate = null;
        return dropped;
    }

    /// <summary>
    /// The goods of an ended faction shop go into its squad's living members' inventories, the first member's first, where they fit (a live
    /// animal's shut grid takes none, <see cref="InventoryCommands.MainClosed"/>); what fits nowhere goes onto the ground ahead of the first living
    /// member, or with none where the squad was made (engine choice: nothing is destroyed). Returns how many stacks went onto the ground.
    /// </summary>
    static int HandOut(World world, Squad squad, Inventory stock)
    {
        int dropped = 0;

        foreach (var item in stock.Items)
        {
            item.Buyback = null;
            if (Deliver(world.Characters, squad, item)) continue;

            Drop(world, squad, item);
            dropped++;
        }

        stock.Items.Clear();
        return dropped;
    }

    /// <summary>
    /// Puts <paramref name="item"/> into the squad's living members' inventories; false when units are left over (they stay in the item).
    /// </summary>
    static bool Deliver(CharacterTable table, Squad squad, ItemInstance item)
    {
        foreach (var m in squad.Members)
        {
            if (!table.TryResolveNext(m, out int slot) || table.Cold(slot) is not { DiedTick: < 0, Inventory: { } into } cold) continue;

            item.Section = "main";
            if (into.Add(item, InventoryCommands.MainClosed(cold))) return true;
        }

        return false;
    }

    /// <summary>
    /// Puts <paramref name="item"/> on the ground ahead of the squad's first living member (<see cref="HeldItems.DropAhead"/>), else at the place
    /// the squad was made (<see cref="Squad.Position"/>).
    /// </summary>
    static void Drop(World world, Squad squad, ItemInstance item)
    {
        var table = world.Characters;

        foreach (var m in squad.Members)
        {
            if (!table.TryResolveNext(m, out int slot) || table.Cold(slot) is not { DiedTick: < 0 }) continue;

            HeldItems.DropAhead(world, slot, item);
            return;
        }

        item.Section = "main";
        world.GroundItems.Drop(item, squad.Position, 0);
    }

    /// <summary>
    /// Ends every faction shop a code mod gave whose mod is not running now (<paramref name="running"/>: whether a mod id runs), its goods going to
    /// its members or the ground (<see cref="GiveBack"/>; <paramref name="dropped"/>: the stacks on the ground). Between ticks after a load, before
    /// the first. Returns how many.
    /// </summary>
    public static int DropUnownedShops(World world, Func<string, bool> running, out int dropped)
    {
        int closed = 0;
        dropped = 0;

        foreach (var squad in world.Squads.All)
        {
            if (squad.ShopOwner is not { } owner || running(owner)) continue;

            dropped += GiveBack(world, squad);
            closed++;
        }

        return closed;
    }

    #endregion

    #region The trader window (ShopView)

    /// <summary>
    /// The trade window opens: the shop's grid is built from its goods (a building shop's containers, a bag-backed squad shop's worn backpacks, or a
    /// virtual squad shop's stock) when not already live for another seat's open trade or a held stock item.
    /// </summary>
    void BuildView(World world, TradeWindow w)
    {
        if (!Resolve(world, w, out _, out int t, out var shop) || shop is null) return;

        var squad = world.Squads.Find(world.Characters.Cold(t)!.SquadId);
        SettleView(world, shop, squad);
        if (!shop.View.Live && !shop.View.Pending) shop.View.Build(world, shop, BoxesOf(world, shop, squad, out _));
    }

    /// <summary>
    /// What every open trade changed in its shop's grid goes to its goods.
    /// </summary>
    void WriteOpenViews(World world)
    {
        foreach (var w in _windows)
        {
            WriteOpenView(world, w);
        }
    }

    /// <summary>
    /// What the open trade of one session changed in its shop's grid goes to its goods.
    /// </summary>
    void WriteOpenView(World world, TradeWindow w)
    {
        if (w.Open && Resolve(world, w, out _, out int t, out var shop))
            SettleView(world, shop!, world.Squads.Find(world.Characters.Cold(t)!.SquadId));
    }

    /// <summary>
    /// A shop's grid writes what changed into its goods: a building shop's registered containers (an older save's goods once they all are), a
    /// bag-backed squad shop's worn backpacks, or a virtual squad shop's stock; empties when no trade window shows it and no item lifted from a
    /// stock is held (the held item still goes back to it).
    /// </summary>
    internal void SettleView(World world, Shop shop, Squad? squad = null)
    {
        if (!shop.View.Live) return;

        var boxes = BoxesOf(world, shop, squad, out bool all);
        if (!all && shop.View.Pending) return;

        shop.View.Write(shop, boxes);
        if (!Shows(world, shop) && !StockHeld(world, shop)) shop.View.Drop(shop);
    }

    /// <summary>
    /// A shop's restock: a trader window that shows it is built again, else it empties.
    /// </summary>
    void ReopenView(World world, Shop shop, Squad? squad = null)
    {
        if (Shows(world, shop)) shop.View.Build(world, shop, BoxesOf(world, shop, squad, out _));
        else shop.View.Drop(shop);
    }

    /// <summary>
    /// Whether an open trade window of any seat shows <paramref name="shop"/>.
    /// </summary>
    bool Shows(World world, Shop shop) => _windows.Any(w => Shows(world, w, shop));

    /// <summary>
    /// Whether the open trade window of <paramref name="w"/> shows <paramref name="shop"/>.
    /// </summary>
    bool Shows(World world, TradeWindow w, Shop shop) =>
        w.Open && Resolve(world, w, out _, out _, out var open) && ReferenceEquals(open, shop);

    /// <summary>
    /// Whether any seat holds an item lifted from <paramref name="shop"/>'s window (it goes back to the window it came from).
    /// </summary>
    static bool StockHeld(World world, Shop shop) =>
        world.Players.Seats.Any(seat => seat.Held is { From.Holder: ItemHolder.Stock, Grid: var grid } && ReferenceEquals(grid, shop.Window));

    #endregion

    #region Trading parties

    /// <summary>
    /// The window's parties and the trader's shop; false when they cannot trade or the trader keeps no shop.
    /// </summary>
    bool Resolve(World world, TradeWindow w, out int c, out int t, out Shop? shop)
    {
        shop = null;
        if (!Parties(world, w, out c, out t)) return false;

        shop = ShopOf(world, world.Characters.Cold(t)!);
        return shop is not null;
    }

    /// <summary>
    /// Whether the customer and the trader can trade, whatever the trader stocks: both in the world, the customer the player's with an inventory;
    /// a trader of the player's faction only while its squad's shop is open to the player (<see cref="FactionShopOpen"/>) and the customer is not of
    /// its squad. An open trade needs nothing more: the original closes it for no distance, fight, knock-out or cage of either party
    /// (docs/game/economy.md "Trading range"). Opening one needs <see cref="CanOpen"/>.
    /// </summary>
    bool Parties(World world, TradeWindow w, out int c, out int t)
    {
        var table = world.Characters;
        t = -1;
        if (!table.TryResolveNext(w.Customer, out c) || !table.TryResolveNext(w.Trader, out t)) return false;

        var cc = table.Cold(c)!;
        if (!cc.IsPlayer || cc.Inventory is null) return false;

        var tc = table.Cold(t)!;
        if (tc.IsPlayer && (tc.SquadId == cc.SquadId || world.Squads.Find(tc.SquadId) is not { } own || !FactionShopOpen(own, PurseOf(world, w, cc))))
            return false;

        return w.Open || CanOpen(table, cc, t);
    }

    /// <summary>
    /// Whether a trade may open: the customer alive and awake; the trader up, not asleep (a sleeper answers no Talk,
    /// <see cref="Dialogue.DialogueSystem.SleepsThrough"/>), not held in a cage (engine choice, #641), not fighting nor an enemy, and no vendor the
    /// server's vendor respawn replaced (<see cref="CharacterCold.FormerVendor"/>).
    /// </summary>
    bool CanOpen(CharacterTable table, CharacterCold cc, int t)
    {
        var tc = table.Cold(t)!;
        if (cc.Medical is { Dead: true } or { Incapacitated: true }) return false;
        if (tc.Medical is { Incapacitated: true } || tc.InCombat || tc.IsImprisoned || tc.FormerVendor || Carrying.CarrySystem.Asleep(table, t))
            return false;

        return !AggroSystem.IsEnemy(_data.Relations, cc.Faction, tc.Faction);
    }

    /// <summary>
    /// Whether <paramref name="c"/> and <paramref name="t"/> are within <paramref name="range"/> of each other in X/Z.
    /// </summary>
    static bool InReach(World world, int c, int t, float range)
    {
        var a = world.Characters.Next[c].Position;
        var b = world.Characters.Next[t].Position;
        float dx = a.X - b.X, dz = a.Z - b.Z;
        return dx * dx + dz * dz <= range * range;
    }

    /// <summary>
    /// The item <paramref name="token"/> addresses in <paramref name="inventory"/>, when it still matches; a bag only as a single unit.
    /// </summary>
    static ItemInstance? Find(Inventory inventory, InventoryItemToken token)
    {
        var item = HeldItems.Find(inventory.All(), token);
        return item is not null && (item.Contents is null || item.Quantity == 1) ? item : null;
    }

    #endregion

    #region The held item (HeldItems, Player/HeldItems.cs)

    /// <summary>
    /// The deal <see cref="PayHeld"/> paid for, told to the trade observers once the item lands (<see cref="ReportHeld"/>); null with none.
    /// </summary>
    HeldDeal? _heldDeal;

    /// <summary>
    /// The open trade's stock and its customer while the trade's windows show; null when no trade is open or it is not <paramref name="seat"/>'s.
    /// </summary>
    internal Inventory? OpenStock(World world, PlayerSeat seat, out CharacterId buyer)
    {
        buyer = CharacterId.None;
        var w = WindowOf(world, seat);
        if (!w.Open || !Resolve(world, w, out _, out _, out var shop)) return null;

        buyer = w.Customer;
        return shop!.Window;
    }

    /// <summary>
    /// How many of <paramref name="units"/> of a held item the payer can afford (the drop caps the quantity so, <c>FUN_140715560</c>); none: "You
    /// can't afford that." or "The shopkeeper can't afford that.".
    /// </summary>
    internal int AffordHeld(World world, PlayerSeat seat, ItemInstance item, int units, bool sell)
    {
        var w = WindowOf(world, seat);
        if (!Resolve(world, w, out int c, out int t, out var shop)) return 0;

        var squad = world.Squads.Find(world.Characters.Cold(t)!.SquadId)!;
        var purse = PurseOf(world, w, world.Characters.Cold(c));
        int n = Affordable(world, w, Market(world), item, Math.Clamp(units, 0, item.Quantity), sell, shop!.Terms,
            sell ? world.Characters.Cold(c)!.Faction : squad.Faction,
            sell ? ShopMoney(world, squad, shop, purse) : purse.Money);
        if (n == 0) world.Post(w.Seat.Faction, sell ? "The shopkeeper can't afford that." : "You can't afford that.");

        return n;
    }

    /// <summary>
    /// The machine of the player's at <paramref name="site"/> when its window trades with the seat's open trade
    /// (<see cref="Production.ProductionSystem.TradesAt"/>, <paramref name="quiet"/> without its message); null when it does not or no trade is open.
    /// </summary>
    internal Production.Machine? TradesAt(World world, PlayerSeat seat, string site, bool quiet = false) =>
        TradesAt(world, WindowOf(world, seat), site, quiet);

    /// <summary>
    /// <see cref="TradesAt(World, PlayerSeat, string, bool)"/> on the seat's session.
    /// </summary>
    static Production.Machine? TradesAt(World world, TradeWindow w, string site, bool quiet = false)
    {
        var table = world.Characters;
        if (!w.Open || !table.TryResolveNext(w.Customer, out int c) || !table.TryResolveNext(w.Trader, out int t)) return null;

        return world.SystemOf<Production.ProductionSystem>()?.TradesAt(world, table.Cold(c)!, site, table.Next[t].Position, quiet);
    }

    /// <summary>
    /// A held stolen item put on the stock of a shop that is no fence: the fence roll (8.4); caught, "Got caught selling stolen item." and the
    /// pending Fencing crime (true). Out of a machine's window (<paramref name="machine"/>) nobody is the seller, so nobody is caught
    /// (<c>FUN_140793770</c> and <c>FUN_140793490</c> with no thief); only the smuggling check is left.
    /// </summary>
    internal bool CaughtSelling(World world, PlayerSeat seat, ItemInstance item, bool machine)
    {
        var w = WindowOf(world, seat);
        if (!Resolve(world, w, out int c, out int t, out var shop)) return false;

        var squad = world.Squads.Find(world.Characters.Cold(t)!.SquadId)!;
        if (machine) return Smuggling(world, w, NoSeller, item, squad, shop!.Terms);

        if (!item.IsStolenFor(world.Characters.Cold(c)!.Faction, _data) || !Fences(item, squad, shop!.Terms)
            || !Caught(world, c, t, item, squad, shop.Terms))
        {
            return Smuggling(world, w, c, item, squad, shop!.Terms);
        }

        world.Post(w.Seat.Faction, "Got caught selling stolen item.");
        world.CloseInventories(w.Seat);   // result 9 closes every inventory window (FUN_140715560)

        if (Crimes is { } crimes
            && crimes.SetPending(world, c, Crime.CrimeCode.Fencing, squad.Faction, w.Trader, Crime.CrimeSystem.MinTimer, viaWrapper: true))
        {
            crimes.Book(world, c, squad.Faction, w.Trader);
        }

        return true;
    }

    /// <summary>
    /// Whether the record is illegal where the trader of <paramref name="terms"/> trades: the culture of its town's faction lists it; never for a
    /// trader of the player's faction or with no town (<c>FUN_140794e80</c> checks only a trader of a non-player faction with a town,
    /// <b>Observed</b>).
    /// </summary>
    bool IsIllegal(World world, Market m, Trader terms, string record) =>
        !PlayersFaction(world, terms.Faction) && (uint)terms.Site < (uint)_data.SiteFactions.Count
        && m.FactionCulture(_data.FactionOfSite(terms.Site)) is { } culture && culture.Illegal.Contains(record);

    /// <summary>
    /// The seller's slot of a sale out of a machine's window.
    /// </summary>
    const int NoSeller = -1;

    /// <summary>
    /// The smuggling check of a sale (<c>FUN_140794e80</c>, <b>Observed</b>, run after the fence check): an item the culture of the trader's town's
    /// faction lists as illegal is refused by a trader that does not buy illegal goods, "Attempted smuggling!" (code 0xf), and the trader says
    /// THIEF_CAUGHT_STEALING_FROM_ME (8) at the seller, if there is one (<see cref="NoSeller"/>), when the squad would check the item for fencing.
    /// True when refused.
    /// </summary>
    bool Smuggling(World world, TradeWindow w, int seller, ItemInstance item, Squad squad, Trader terms)
    {
        if (terms.BuysIllegal || !IsIllegal(world, Market(world), terms, item.Record)) return false;

        world.Post(w.Seat.Faction, "Attempted smuggling!");
        world.CloseInventories(w.Seat);   // result 0xf closes every inventory window (FUN_140713d20, FUN_140715560)

        if (seller != NoSeller && Fences(item, squad, terms))
            world.Defer(new Dialogue.DialogueEvent(w.Trader, world.Characters.IdOf(seller), 8) { Tick = world.Tick + 1 });

        return true;
    }

    /// <summary>
    /// Pays for the first <paramref name="units"/> of a held item that changed hands (priced before it moves, a buyback at its receipt's coins): the
    /// price goes from the buyer's purse to the seller's. Returns the moved units' receipt (null when this undid an earlier trade of this window).
    /// The caller places the item, then calls <see cref="ReportHeld"/>.
    /// </summary>
    internal TradeReceipt? PayHeld(World world, PlayerSeat seat, ItemInstance item, int units, bool sell)
    {
        _heldDeal = null;
        var w = WindowOf(world, seat);
        if (units <= 0 || !Resolve(world, w, out int c, out int t, out var shop)) return null;

        var cold = world.Characters.Cold(c)!;
        var squad = world.Squads.Find(world.Characters.Cold(t)!.SquadId)!;
        var m = Market(world);
        int holder = sell ? cold.Faction : squad.Faction;
        var back = BuybackPart(w, item, units, sell);
        var receipt = Receipt(world, w, m, item, units, sell, shop!.Terms, holder);
        long price = Price(world, w, m, item, units, sell, shop.Terms, holder);

        var purse = PurseOf(world, w, cold);
        long paid = sell ? -price : price;
        purse.Money -= paid;
        PayShop(world, squad, shop, purse, paid);

        _heldDeal = new HeldDeal(seat.Id, c, t, sell, item.Record, units, price, back);
        return receipt;
    }

    /// <summary>
    /// Tells the trade observers of the deal <see cref="PayHeld"/> paid for, once the held item has landed; nothing when it paid none.
    /// </summary>
    internal void ReportHeld(World world)
    {
        if (_heldDeal is not { } d) return;

        _heldDeal = null;
        ReportDeal(world, d.Seat, d.Customer, d.Trader, d.Sell, d.Record, d.Units, d.Price, d.Back);
    }

    /// <summary>
    /// A held item's deal waiting for the item to land: the customer's and trader's slots, the direction, the item, the units, the price and its
    /// buy-back share (<see cref="BuybackPart"/>).
    /// </summary>
    readonly record struct HeldDeal(int Seat, int Customer, int Trader, bool Sell, string Record, int Units, long Price,
        (int Units, long Price) Back);

    #endregion

    #region Buying and selling

    /// <summary>
    /// A bag trades only empty (engine choice; its contents would go unpriced and unchecked for theft).
    /// </summary>
    internal const string BagNotEmpty = "That bag isn't empty.";

    /// <summary>
    /// Buys the units of the stock item into the customer's (or the receiving character's) inventory, as many as are affordable and fit.
    /// </summary>
    void Buy(World world, TradeWindow w, BuyItem buy)
    {
        if (!Resolve(world, w, out int c, out int t, out var shop)) return;

        var cold = world.Characters.Cold(c)!;
        var squad = world.Squads.Find(world.Characters.Cold(t)!.SquadId)!;
        if (Find(shop!.Window, buy.Item) is not { } item || BlueprintReading.Refuses(world, item, w.Seat.Faction)) return;

        if (item.Contents is { Items.Count: > 0 })
        {
            world.Post(w.Seat.Faction, BagNotEmpty);
            return;
        }

        var m = Market(world);
        long money = PurseOf(world, w, cold).Money;
        int units = Affordable(world, w, m, item, Math.Clamp(buy.Quantity, 1, item.Quantity), false, shop.Terms, squad.Faction, money);

        if (units == 0)
        {
            world.Post(w.Seat.Faction, "You can't afford that.");
            return;
        }

        var back = BuybackPart(w, item, units, false);
        var receipt = Receipt(world, w, m, item, units, false, shop.Terms, squad.Faction);
        long price = Price(world, w, m, item, units, false, shop.Terms, squad.Faction);
        var stock = shop.Window;
        int placed = PutInOrder(item, units, back.Units, receipt, (bought, n) => PutBought(buy, stock, item, bought, n, receipt, cold));

        if (placed == 0)
        {
            world.Post(w.Seat.Faction, "No room for that item.");
            return;
        }

        if (placed < units)
        {
            price = Price(world, w, m, item, placed, false, shop.Terms, squad.Faction);
            back = BuybackPart(w, item, placed, false);
        }

        if (item.Contents is null) Take(shop.Window, item, placed);

        var purse = PurseOf(world, w, cold);
        purse.Money -= price;
        PayShop(world, squad, shop, purse, price);
        ReportDeal(world, w.Seat.Id, c, t, false, item.Record, placed, price, back);
    }

    /// <summary>
    /// Learn in place from the open trade's stock (<see cref="BlueprintReading"/>): the customer's faction reads the blueprint or map item where it
    /// lies and pays its listed price for one unit to the shop, only when it learned something; one that cannot pay reads nothing.
    /// </summary>
    void ReadFromStock(World world, TradeWindow w, ReadBlueprint read)
    {
        if (!world.LearnInPlace || !Resolve(world, w, out int c, out int t, out var shop)) return;
        if (Find(shop!.Window, read.Item) is not { } item) return;

        var cold = world.Characters.Cold(c)!;
        var squad = world.Squads.Find(world.Characters.Cold(t)!.SquadId)!;
        var purse = PurseOf(world, w, cold);
        long price = Price(world, w, Market(world), item, 1, false, shop.Terms, squad.Faction);
        if (purse.Money < price)
        {
            world.Post(w.Seat.Faction, "You can't afford that.");
            return;
        }

        if (!BlueprintReading.Learn(world, purse, item)) return;

        purse.Money -= price;
        PayShop(world, squad, shop, purse, price);
        if (price > 0)
        {
            bool playerShop = PlayersSquad(world, squad);
            var flow = playerShop ? EconomyFlowKind.Transfer : EconomyFlowKind.Outflow;
            var channel = playerShop ? TradeChannel.PlayerToPlayer : TradeChannel.PlayerToNpc;
            world.Economy?.Record(world, new EconomyEvent(world.Tick, flow, EconomySource.BlueprintRead, channel, price, 1,
                purse.Index, squad.Faction, item.Record));
        }
    }

    /// <summary>
    /// Puts the bought units into the receiving character's inventory: at the cell dropped on, into the open bag window's bag (a right click), worn
    /// (a right click), else wherever they fit; the
    /// units placed. A live animal's shut grid takes nothing (<see cref="InventoryCommands.MainClosed"/>), only its worn bag does: stock
    /// right-clicked into a bagless dog's window is "No room for that item." in the original.
    /// </summary>
    int PutBought(BuyItem buy, Inventory stock, ItemInstance item, ItemInstance bought, int units, TradeReceipt? receipt, CharacterCold cold)
    {
        var into = cold.Inventory!;
        bool shut = InventoryCommands.MainClosed(cold);

        if (item.Contents is not null) return PutBoughtBag(buy, stock, item, receipt, cold);

        if (buy.Section == "backpack_attach") return 0;
        if (buy.Section is { } section) return PlaceAt(into, bought, units, section, buy.X, buy.Y, shut);

        int inBag = buy.Equip && buy.IntoBag ? IntoWornBag(into, bought) : 0;
        if (inBag == units) return units;

        return inBag + PutRest(buy, into, bought, units - inBag, shut, cold);
    }

    /// <summary>
    /// An empty bag moves whole with its contents inventory. A right click tries the open worn bag first, as for other goods,
    /// then the usual bag slot and main grid. Replace its receipt on success (none when undoing a sale).
    /// </summary>
    int PutBoughtBag(BuyItem buy, Inventory stock, ItemInstance item, TradeReceipt? receipt, CharacterCold cold)
    {
        var into = cold.Inventory!;
        if (item.LockedOn) return 0;

        int moved = 0;
        if (buy.Equip && buy.IntoBag && buy.Section is null)
            moved = InventoryCommands.MoveInto(stock, item, 1, into, true, out _, cold, bagOnly: true);

        if (moved == 0) moved = TransferContainer(stock, buy.Item, into, buy.Section, buy.X, buy.Y, buy.Equip, cold);
        if (moved == 0) return 0;

        item.Buyback = receipt;
        if (InventoryCommands.IsEquipmentSection(item.Section)) _assembly.RefreshEquipment(cold);

        return moved;
    }

    /// <summary>
    /// Puts as many of the bought units as fit into the worn bag's grid (stacks of it first, then free cells, <see cref="Inventory.AddTo"/>), none
    /// when the bag may not keep them (<see cref="InventoryCommands.FitsInBag(ItemInstance, ItemInstance?)"/>); the units placed, the others staying
    /// in <paramref name="bought"/>.
    /// </summary>
    static int IntoWornBag(Inventory into, ItemInstance bought)
    {
        if (into.Backpack?.Contents is not { } bag || !InventoryCommands.FitsInBag(bought, into.Backpack)) return 0;

        int units = bought.Quantity;
        return bag.AddTo("backpack_content", bought) ? units : units - bought.Quantity;
    }

    /// <summary>
    /// Puts the bought units not in the bag: with <see cref="BuyItem.Equip"/> one unit into the equipment slot that takes it when that is free,
    /// then wherever they fit; the units placed.
    /// </summary>
    int PutRest(BuyItem buy, Inventory into, ItemInstance bought, int units, bool shut, CharacterCold cold)
    {
        if (!buy.Equip || !InventoryCommands.TryEquip(into, bought.WithQuantity(1), cold)) return Place(into, bought, units, shut);

        // One unit is worn; the rest of a stack goes where it fits.
        _assembly.RefreshEquipment(cold);
        if (units == 1) return 1;

        var rest = bought.WithQuantity(units - 1);
        rest.Buyback = bought.Buyback?.Skip(1);
        return 1 + Place(into, rest, units - 1, shut);
    }

    /// <summary>
    /// Sells the units of the customer's (or the giving character's) item to the shop, as many as the shop can afford, after the fence and
    /// smuggling tests.
    /// </summary>
    void Sell(World world, TradeWindow w, SellItem sell)
    {
        if (!Resolve(world, w, out int c, out int t, out var shop)) return;

        var cold = world.Characters.Cold(c)!;
        var tc = world.Characters.Cold(t)!;
        var squad = world.Squads.Find(tc.SquadId)!;
        if (Find(cold.Inventory!, sell.Item) is not { } item || !InventoryCommands.IsMovableSection(item.Section))
            return;
        if (BlueprintReading.Refuses(world, item, w.Seat.Faction)) return;

        if (item.LockedOn)
        {
            world.Post(w.Seat.Faction, "This item is locked in place and cannot be removed.");
            return;
        }

        if (item.Contents is { Items.Count: > 0 })
        {
            world.Post(w.Seat.Faction, BagNotEmpty);
            return;
        }

        long shopMoney = ShopMoney(world, squad, shop!, PurseOf(world, w, cold));
        int units = Affordable(world, w, Market(world), item, Math.Clamp(sell.Quantity, 1, item.Quantity), true, shop!.Terms, cold.Faction,
            shopMoney);

        if (units == 0)
        {
            world.Post(w.Seat.Faction, "The shopkeeper can't afford that.");
            return;
        }

        if (item.IsStolenFor(cold.Faction, _data) && Fences(item, squad, shop.Terms) && Caught(world, c, t, item, squad, shop.Terms))
        {
            world.Post(w.Seat.Faction, "Got caught selling stolen item.");
            world.CloseInventories(w.Seat);   // result 9 closes every inventory window (FUN_140715560)

            if (Crimes is { } crimes
                && crimes.SetPending(world, c, Crime.CrimeCode.Fencing, squad.Faction, w.Trader, Crime.CrimeSystem.MinTimer, viaWrapper: true))
            {
                crimes.Book(world, c, squad.Faction, w.Trader);
            }

            return;
        }

        if (Smuggling(world, w, c, item, squad, shop.Terms)) return;

        bool equipped = InventoryCommands.IsEquipmentSection(item.Section);
        if (Deliver(world, w, sell, cold.Inventory!, item, units, c, t, shop) > 0 && equipped) _assembly.RefreshEquipment(cold);
    }

    /// <summary>
    /// Sells the units of an item straight out of the window of the player's machine at <paramref name="site"/> to the shop, as many as the shop can
    /// afford, for the customer's faction (<see cref="TradesAt(World, TradeWindow, string, bool)"/>). With no seller nobody asks about stolen goods, as
    /// at a drag's sale (<see cref="CaughtSelling"/>).
    /// </summary>
    void SellFromMachine(World world, TradeWindow w, SellItem sell, string site)
    {
        if (!Resolve(world, w, out int c, out int t, out var shop) || TradesAt(world, w, site) is not { } machine) return;
        if (Production.MachineGoods.Find(machine, sell.Item, world.SystemOf<Production.ProductionSystem>()!.Items) is not { } goods) return;

        var item = goods.Item;
        if (BlueprintReading.Refuses(world, item, w.Seat.Faction)) return;

        if (item.Contents is { Items.Count: > 0 })
        {
            world.Post(w.Seat.Faction, BagNotEmpty);
            return;
        }

        var cold = world.Characters.Cold(c)!;
        var squad = world.Squads.Find(world.Characters.Cold(t)!.SquadId)!;
        long shopMoney = ShopMoney(world, squad, shop!, PurseOf(world, w, cold));
        int units = Affordable(world, w, Market(world), item, Math.Clamp(sell.Quantity, 1, item.Quantity), true, shop!.Terms, cold.Faction,
            shopMoney);
        if (units == 0)
        {
            world.Post(w.Seat.Faction, "The shopkeeper can't afford that.");
            return;
        }

        if (Smuggling(world, w, NoSeller, item, squad, shop.Terms)) return;

        int placed = Deliver(world, w, sell with { Item = goods.Token }, goods.From, item, units, c, t, shop);
        if (placed == 0) return;

        goods.Settle();
        world.Machines.Touch();
        Crime.GoodsTakenObservers.Report(world, w.Customer, cold.Faction, CharacterId.None, site, item.Record, placed, caught: false);
    }

    /// <summary>
    /// Puts the units of a sale that passed its tests into the trader window, takes them out of <paramref name="source"/> and moves the money between
    /// the shop of the trader <paramref name="t"/> and the purse of the customer <paramref name="c"/>; the units that found room ("No room for that
    /// item." when none).
    /// </summary>
    int Deliver(World world, TradeWindow w, SellItem sell, Inventory source, ItemInstance item, int units, int c, int t, Shop shop)
    {
        var m = Market(world);
        var cold = world.Characters.Cold(c)!;
        var squad = world.Squads.Find(world.Characters.Cold(t)!.SquadId)!;
        var purse = PurseOf(world, w, cold);
        var back = BuybackPart(w, item, units, true);
        var receipt = Receipt(world, w, m, item, units, true, shop.Terms, cold.Faction);
        long price = Price(world, w, m, item, units, true, shop.Terms, cold.Faction);
        var window = shop.Window;
        int placed = item.Contents is not null
            ? TransferContainer(source, sell.Item, window, sell.X is not null ? "main" : null, sell.X ?? 0, sell.Y, false, null, grow: true)
            : PutInOrder(item, units, back.Units, receipt, (sold, n) => PutSold(sell, window, sold, n));

        if (placed == 0)
        {
            world.Post(w.Seat.Faction, "No room for that item.");
            return 0;
        }

        if (item.Contents is not null) item.Buyback = receipt;
        if (placed < units)
        {
            price = Price(world, w, m, item, placed, true, shop.Terms, cold.Faction);
            back = BuybackPart(w, item, placed, true);
        }

        if (item.Contents is null) Take(source, item, placed);

        PayShop(world, squad, shop, purse, -price);
        purse.Money += price;
        ReportDeal(world, w.Seat.Id, c, t, true, item.Record, placed, price, back);
        world.LootRecovery.NoteSold(item);
        return placed;
    }

    /// <summary>
    /// Puts the sold units into the trader window: at the cell dropped on, else wherever they fit, growing the grid when full; the units placed.
    /// </summary>
    static int PutSold(SellItem sell, Inventory window, ItemInstance sold, int units) =>
        sell.X is { } x ? PlaceAt(window, sold, units, "main", x, sell.Y, grow: true) : PlaceStock(window, sold, units);

    /// <summary>
    /// Puts a deal's <paramref name="units"/> of <paramref name="item"/> through <paramref name="put"/> (a copy of the units and their count; the
    /// units placed): its <paramref name="back"/> buy-back units first, without a receipt, then the rest with the deal's
    /// <paramref name="receipt"/>. So units that land are the ones priced and taken off the source, which go receipt first
    /// (<see cref="BuybackPart"/>), even when only some fit.
    /// </summary>
    static int PutInOrder(ItemInstance item, int units, int back, TradeReceipt? receipt, Func<ItemInstance, int, int> put)
    {
        if (back == 0 || back == units) return put(Units(item, units, receipt), units);

        int placed = put(Units(item, back, null), back);
        if (placed < back) return placed;

        return placed + put(Units(item, units - back, receipt), units - back);
    }

    /// <summary>
    /// A copy of <paramref name="units"/> units of the item carrying <paramref name="receipt"/>.
    /// </summary>
    static ItemInstance Units(ItemInstance item, int units, TradeReceipt? receipt)
    {
        var copy = item.WithQuantity(units);
        copy.Buyback = receipt;
        return copy;
    }

    /// <summary>
    /// Tells the trade observers of a deal of the window (<see cref="ITradeObserver"/>) between the customer <paramref name="c"/> and the trader
    /// <paramref name="t"/>, once its money and goods moved; the window's stock is the trader's shop, so no site. A deal that undid part of an
    /// earlier one (<paramref name="back"/>: its buy-back units and their coins, <see cref="BuybackPart"/>) is told as two sales, the buy-back and
    /// the rest.
    /// </summary>
    static void ReportDeal(World world, int seat, int c, int t, bool sell, string record, int units, long price, (int Units, long Price) back)
    {
        world.Sounds?.Enqueue(new SoundEvent(SoundKind.Traded, world.Characters.IdOf(c), CharacterId.None, default, Item: record)
        {
            TradingSeat = seat,
        });

        if (world.Economy is { } economy && units > 0)
            RecordEconomy(world, economy, seat, c, t, sell, record, units, price, back);

        if (!world.TradeObservers.Active) return;

        var customer = TradeObservers.Party(world, c);
        var trader = TradeObservers.Party(world, t);
        var kind = sell ? TradeSaleKind.WindowSell : TradeSaleKind.WindowBuy;
        var (buyer, seller) = sell ? (trader, customer) : (customer, trader);
        if (back.Units > 0) TradeObservers.Report(world, kind, record, back.Units, back.Price, buyer, seller, buyback: true);
        if (units > back.Units) TradeObservers.Report(world, kind, record, units - back.Units, price - back.Price, buyer, seller, buyback: false);
    }

    /// <summary>
    /// Reports a trade-window deal (splitting any buy-back portion from fresh units) to the dedicated server's economy observer.
    /// </summary>
    static void RecordEconomy(World world, IEconomyObserver economy, int seat, int c, int t, bool sell, string record, int units, long price,
        (int Units, long Price) back)
    {
        var customer = world.Characters.Cold(c);
        var trader = world.Characters.Cold(t);
        int customerFaction = world.Players.OfCharacter(customer)?.Index
            ?? (seat >= 0 && seat < world.Players.Seats.Count ? world.Players.Seats[seat].Faction.Index : customer?.Faction ?? -1);
        int traderFaction = trader?.Faction ?? -1;
        bool playerShop = traderFaction >= 0 && world.Players.Of(traderFaction) is not null;
        var flow = playerShop ? EconomyFlowKind.Transfer : (sell ? EconomyFlowKind.Inflow : EconomyFlowKind.Outflow);
        var channel = playerShop ? TradeChannel.PlayerToPlayer : TradeChannel.PlayerToNpc;
        int fromFaction = sell ? traderFaction : customerFaction;
        int toFaction = sell ? customerFaction : traderFaction;

        if (back.Units > 0)
        {
            var backSource = sell ? EconomySource.BuybackSell : EconomySource.BuybackBuy;
            economy.Record(world, new EconomyEvent(world.Tick, flow, backSource, channel, back.Price, back.Units,
                fromFaction, toFaction, record, Delivered: true, Buyback: true));
        }

        int freshUnits = units - back.Units;
        if (freshUnits > 0)
        {
            var freshSource = sell ? EconomySource.TradeWindowSell : EconomySource.TradeWindowBuy;
            economy.Record(world, new EconomyEvent(world.Tick, flow, freshSource, channel, price - back.Price, freshUnits,
                fromFaction, toFaction, record, Delivered: true, Buyback: false));
        }
    }

    #endregion

    #region Fencing

    /// <summary>
    /// The odds <c>FUN_140793490</c> answers for goods nobody looks for (<c>DAT_14169bb44</c>, <b>Verified</b>: 1.1).
    /// </summary>
    const float NeverCaught = 1.1f;

    /// <summary>
    /// The chance a shop that is no fence lets a stolen item through (8.4, <c>FUN_140793490</c>): lerp(thievery / 100, 0.4, 1.25) of the seller,
    /// halved when the item was stolen from the shop's faction and halved again when it was stolen from the shop's own squad; 1 or more never gets
    /// caught. The roll is the seller's and the tick's.
    /// </summary>
    public static float FenceChance(float thievery, bool stolenFromShopFaction, bool stolenFromShopSquad = false)
    {
        float p = 0.4f + (1.25f - 0.4f) * (thievery / 100f);
        if (stolenFromShopFaction) p *= 0.5f;

        return stolenFromShopSquad ? p * 0.5f : p;
    }

    /// <summary>
    /// Whether the shop's squad asks about and rolls on a stolen good at all (<c>FUN_140792830</c>, <b>Observed</b>): always, unless it buys stolen
    /// goods; a squad that does only for goods stolen from one of its own members (the item's owner handle names the squad's platoon).
    /// </summary>
    static bool Fences(ItemInstance item, Squad shopSquad, Trader terms) =>
        !terms.BuysStolen || item.OwnerSquad >= 0 && item.OwnerSquad == shopSquad.Id;

    /// <summary>
    /// The faction the shop's squad sits in regards another as its own (the game's <c>FUN_1406b2630</c>: the same faction, or a relation of 50 or
    /// more).
    /// </summary>
    bool Allied(int a, int b) => a == b || _data.Relations.Knows(a) && _data.Relations.Knows(b) && _data.Relations.IsAlly(a, b);

    /// <summary>
    /// The chance the trader (slot <paramref name="trader"/>) lets the seller's stolen item through (<c>FUN_140793490</c>, <b>Observed</b>): 1 for a
    /// trader of the player's faction (a code mod's faction shop). With the robbed character known (<see cref="StolenMark.KnowsOwner"/>): 1 when it is
    /// gone or out of the world, or of the seller's own squad, and its faction now is the one tested. Of another faction than the shop's: 1 for a
    /// shop that buys stolen goods (<see cref="Fences"/>) and for a bandit or adventurer faction;
    /// 1.1 (never caught) when the shop's faction is not allied to it and the owner's squad's home town is not the trader's status town (an item
    /// with no known owner has no home town). Else <see cref="FenceChance"/>, halved for the shop's faction and again for the shop's own squad.
    /// </summary>
    float FenceOdds(World world, float thievery, ItemInstance item, int seller, int trader, Squad shopSquad, Trader terms)
    {
        if (PlayersFaction(world, shopSquad.Faction)) return 1;   // a trader of the player's faction (faction +0x250) never catches a fence

        var table = world.Characters;
        int from = item.StolenFrom;
        CampaignTown? home = null;
        Squad? ownerSquad = null;

        if (item.Mark.KnowsOwner)
        {
            if (!table.TryResolveNext(item.Owner, out int o) || table.Cold(o) is not { } owner) return 1;
            if (item.OwnerSquad == table.Cold(seller)!.SquadId) return 1;

            from = owner.Faction;
            ownerSquad = world.Squads.Find(owner.SquadId);
            home = ownerSquad is not null ? SquadTown.OwnedHome(world, ownerSquad) : CampaignTown.None;
        }

        int shopFaction = shopSquad.Faction;

        if (from != shopFaction && from >= 0)
        {
            if (!Fences(item, shopSquad, terms)) return 1;

            var traderTown = AiSystem.HeldStatusTown(_data, world, trader);
            if (ownerSquad is not null
                && Crime.CrimeSystem.IsProtectedTownShop(world, _data.Relations, _data, ownerSquad, traderTown, shopFaction))
            {
                return FenceChance(thievery, stolenFromShopFaction: true);
            }

            if (_data.Relations.Record(from).FundamentalType is FundamentalType.Bandit or FundamentalType.Adventurer)
                return 1;
            if (!Allied(shopFaction, from) && home != traderTown)
                return NeverCaught;
        }

        return FenceChance(thievery, from == shopFaction, item.OwnerSquad >= 0 && item.OwnerSquad == shopSquad.Id);
    }

    /// <summary>
    /// Rolls the fence test of selling a stolen <paramref name="item"/> (<see cref="FenceOdds"/>) and trains the seller's thievery; true when the
    /// seller is caught.
    /// </summary>
    bool Caught(World world, int seller, int trader, ItemInstance item, Squad shopSquad, Trader terms)
    {
        var cold = world.Characters.Cold(seller)!;
        float p = FenceOdds(world, cold.Stats?[StatsEnumerated.Thieving] ?? 0, item, seller, trader, shopSquad, terms);
        ulong counter = Crimes?.DrawCounter(world) ?? (ulong)world.Tick;
        bool caught = p < 1 && Rng.Float(Rng.Hash(world.RollSeed, Rng.Key(world.Characters.IdOf(seller)), RngPurpose.Trade, counter)) >= p;

        // The seller trains thievery whenever the odds are below 0.98 (<c>FUN_140793770</c>): 5 x 2 for a fence that works, 20 x 2 for one that is
        // caught.
        if (p < Crime.CrimeSystem.FenceXpBelow)
            Crimes?.TrainThievery(world, seller, caught ? Crime.CrimeSystem.FenceCaughtXp : Crime.CrimeSystem.FenceXp);

        return caught;
    }

    #endregion

    #region Prices and placing

    /// <summary>
    /// How many of <paramref name="wanted"/> units the payer's <paramref name="money"/> covers (the trade window splits the stack to what is
    /// affordable).
    /// </summary>
    int Affordable(World world, TradeWindow w, Market m, ItemInstance item, int wanted, bool sell, Trader terms, int holderFaction, long money)
    {
        for (int n = wanted; n > 0; n--)
            if (Price(world, w, m, item, n, sell, terms, holderFaction) <= money) return n;

        return 0;
    }

    /// <summary>
    /// Containers move whole: stack copies intentionally omit Contents. Transfer validates the destination before changing either inventory. A live
    /// animal's shut grid (<see cref="InventoryCommands.MainClosed"/>) takes none, only its bag slot.
    /// </summary>
    static int TransferContainer(Inventory from, InventoryItemToken token, Inventory into, string? section, int x, int y, bool equip,
        CharacterCold? wearer, bool grow = false)
    {
        if (section is not (null or "main" or "backpack_attach")) return 0;
        if (section == "backpack_attach")
            return InventoryCommands.Transfer(from, token, into, section, 0, 0, wearer: wearer) ? 1 : 0;
        if (equip && InventoryCommands.Transfer(from, token, into, "backpack_attach", 0, 0, wearer: wearer)) return 1;
        if (InventoryCommands.MainClosed(wearer)) return 0;
        if (section == "main" && InventoryCommands.Transfer(from, token, into, section, x, y)) return 1;

        var item = Find(from, token);
        if (item is null) return 0;

        bool found = grow
            ? ShopView.FindCell(into, item.Width, item.Height, out int cx, out int cy)
            : into.FindCell("main", item.Width, item.Height, out cx, out cy);
        return found && InventoryCommands.Transfer(from, token, into, "main", cx, cy) ? 1 : 0;
    }

    /// <summary>
    /// Whether the item's receipt is of the open trade and the opposite direction (<paramref name="sell"/>): it trades back at its own coins.
    /// </summary>
    bool IsBuyback(TradeWindow w, ItemInstance item, bool sell) => item.Buyback is { } r && ReferenceEquals(r.Session, w.Session) && r.Sell == sell;

    /// <summary>
    /// How many of the item's units trade back at their receipt's coins (<see cref="IsBuyback"/>): a stack's receipt covers only the units the open
    /// trade moved (<see cref="TradeReceipt"/>).
    /// </summary>
    int BuybackUnits(TradeWindow w, ItemInstance item, bool sell) =>
        IsBuyback(w, item, sell) ? Math.Min(item.Buyback!.Units, item.Quantity) : 0;

    /// <summary>
    /// The buy-back share of a deal of the item's first <paramref name="units"/> units (units leave a stack receipt first): its units and their
    /// receipt's coins.
    /// </summary>
    (int Units, long Price) BuybackPart(TradeWindow w, ItemInstance item, int units, bool sell)
    {
        int back = Math.Min(units, BuybackUnits(w, item, sell));
        return (back, back > 0 ? item.Buyback!.Price(back) : 0);
    }

    /// <summary>
    /// The price of <paramref name="units"/> units: the buy-back units' coins (<see cref="BuybackPart"/>), the rest at the market
    /// (<see cref="MarketPrice"/>).
    /// </summary>
    long Price(World world, TradeWindow w, Market market, ItemInstance item, int units, bool sell, Trader terms, int holder)
    {
        var back = BuybackPart(w, item, units, sell);
        if (back.Units == units) return back.Price;

        return back.Price + MarketPrice(world, w, market, item, units - back.Units, sell, terms, holder);
    }

    /// <summary>
    /// The market's stack price of <paramref name="units"/> units as the price filters leave it (<see cref="ITradePriceFilter"/>).
    /// </summary>
    long MarketPrice(World world, TradeWindow w, Market market, ItemInstance item, int units, bool sell, Trader terms, int holder) =>
        Filtered(world, w, item, units, sell, market.StackPrice(item.WithQuantity(units), sell, terms, holder));

    /// <summary>
    /// <paramref name="price"/> for <paramref name="units"/> units of <paramref name="item"/> after the price filters, as the open window's
    /// customer and the trader's squad trade it; the price itself without a filter.
    /// </summary>
    long Filtered(World world, TradeWindow w, ItemInstance item, int units, bool sell, long price)
    {
        if (!world.TradePriceFilters.Active) return price;

        int shopSquad = world.Characters.TryResolveNext(w.Trader, out int t) ? world.Characters.Cold(t)?.SquadId ?? -1 : -1;
        var deal = new TradeDeal(world.Tick, item.Record, units, sell, w.Customer, shopSquad) { Item = item };
        return world.TradePriceFilters.Pass(world, deal, price);
    }

    /// <summary>
    /// The receipt of the units the deal pays the market for (those past its buy-back units, <see cref="BuybackPart"/>), each unit's share of their
    /// stack price; null when every unit is a buy-back.
    /// </summary>
    TradeReceipt? Receipt(World world, TradeWindow w, Market market, ItemInstance item, int units, bool sell, Trader terms, int holder)
    {
        int fresh = units - BuybackPart(w, item, units, sell).Units;
        if (fresh <= 0) return null;

        var coins = new long[fresh];
        long previous = 0;

        for (int n = 1; n <= fresh; n++)
        {
            long total = MarketPrice(world, w, market, item, n, sell, terms, holder);
            coins[n - 1] = total - previous;
            previous = total;
        }

        return new(w.Session, !sell, coins);
    }

    /// <summary>
    /// Puts the units at the cell they were dropped on (the trade window's <c>placeItemFromMouse</c>): the cell of <paramref name="section"/> in
    /// <paramref name="root"/> (the backpack's contents for <c>backpack_content</c>, when the bag may keep the item,
    /// <see cref="InventoryCommands.FitsInBag(ItemInstance, ItemInstance?)"/>) when the footprint is inside the grid, free and the stack within the
    /// limit; otherwise wherever they fit, as <see cref="Place"/> (or <see cref="PlaceStock"/> when <paramref name="grow"/> is set).
    /// <paramref name="mainShut"/>: the main grid takes nothing.
    /// </summary>
    static int PlaceAt(Inventory root, ItemInstance copy, int units, string section, int x, int y, bool mainShut = false, bool grow = false)
    {
        var grid = section == "main" && !mainShut ? root
            : section == "backpack_content" && InventoryCommands.FitsInBag(copy, root.Backpack) ? root.Backpack?.Contents
            : null;

        if (grid is not null && copy.Width > 0 && copy.Height > 0 && x >= 0 && y >= 0
            && x <= grid.Width - copy.Width && y <= grid.Height - copy.Height && units <= grid.LimitOf(copy)
            && grid.IsFree(section, x, y, copy.Width, copy.Height))
        {
            copy.Section = section;
            copy.X = x;
            copy.Y = y;
            grid.Items.Add(copy);
            return units;
        }

        return grow ? PlaceStock(root, copy, units) : Place(root, copy, units, mainShut);
    }

    /// <summary>
    /// Puts the sold units into the trader window's grid, growing it when full (<see cref="ShopView.Put"/>); the units placed.
    /// </summary>
    static int PlaceStock(Inventory window, ItemInstance copy, int units) => ShopView.Put(window, copy) ? units : units - copy.Quantity;

    /// <summary>
    /// Puts the units wherever they fit in <paramref name="into"/> (<see cref="Inventory.Add"/>; <paramref name="mainShut"/>: its backpack only); the
    /// units placed.
    /// </summary>
    internal static int Place(Inventory into, ItemInstance copy, int units, bool mainShut = false)
    {
        copy.Section = "main";
        return into.Add(copy, mainShut) ? units : units - copy.Quantity;
    }

    /// <summary>
    /// Takes <paramref name="units"/> off an item's stack, removing it when none are left.
    /// </summary>
    internal static void Take(Inventory from, ItemInstance item, int units)
    {
        if (units >= item.Quantity) from.Remove(item);
        else item.Quantity -= units;
    }

    #endregion

    #region The trade view

    /// <summary>
    /// The open trade for the UI: the stock, and the goods of the customer and of every other player character who could take the trade over
    /// (<see cref="Sellers"/>), each priced for its seller, so any of their windows shows sell prices and asks before fencing.
    /// </summary>
    TradeView Publish(World world, TradeWindow w, int c, int t, Shop shop)
    {
        var m = Market(world);
        var squad = world.Squads.Find(world.Characters.Cold(t)!.SquadId)!;

        TradeItemView View(ItemInstance item, int index, bool sell, int seller)
        {
            int holder = sell ? world.Characters.Cold(seller)!.Faction : squad.Faction;
            long value = Filtered(world, w, item, 1, false, m.UnitPrice(item, false, shop.Terms, holder));
            long sellValue = Filtered(world, w, item, 1, true, m.UnitPrice(item, true, shop.Terms, holder));
            bool buyback = IsBuyback(w, item, sell);

            if (buyback)
            {
                if (sell) sellValue = Price(world, w, m, item, 1, true, shop.Terms, holder);
                else value = Price(world, w, m, item, 1, false, shop.Terms, holder);
            }

            bool stolen = item.IsStolenFor(holder, _data);

            // The roll's own odds feed the hover box, the sale prompt and the roll alike; only where the shop would roll on the item at all.
            float thievery = world.Characters.Cold(seller)!.Stats?[StatsEnumerated.Thieving] ?? 0;
            float? odds = sell && stolen && Fences(item, squad, shop.Terms) ? FenceOdds(world, thievery, item, seller, t, squad, shop.Terms) : null;
            long stackPrice = Price(world, w, m, item, item.Quantity, sell, shop.Terms, holder);
            long unitPrice = Price(world, w, m, item, 1, sell, shop.Terms, holder);
            return new(index, item.Record, item.Name, item.Section, item.X, item.Y, item.Width, item.Height, item.Quantity, item.Quality, stackPrice,
                unitPrice, stolen)
            {
                ModTag = item.ModTag,
                Tags = item.Tags,
                Buyback = buyback,
                BuybackUnits = BuybackUnits(w, item, sell),
                Container = item.Contents is not null,
                BagItems = item.Contents?.Items.Count ?? -1,
                Material = item.MaterialId,
                Rotated = item.Rotated,
                Colour = item.ColourId,
                DyeEnabled = item.DyeEnabled,
                Charge = item.ChargeFraction,
                Value = value,
                SellValue = sellValue,
                Weight = item.Weight,
                PriceFactor = m.TraderFactor(item, shop.Terms, holder),
                MarketFactor = m.MarketFactor(shop.Terms.Site, item.Record),
                Company = item.CompanyId,
                Level = item.Level,
                Charges = item.Charges,
                MaxCharges = item.MaxCharges,
                Lock = ItemLockView.Of(item),
                StolenFrom = stolen ? item.StolenFrom : -1,
                StolenOwner = stolen ? world.ShownOwnerNameOf(item.Owner, ShownPlace.Tooltip) : null,
                Unique = item.Unique,
                Uniform = item.Uniform,
                FenceChance = odds is { } shown ? Math.Clamp(shown, 0, 1) : null,
                FenceOdds = odds is < 1 ? Math.Max(odds.Value, 0) : null,
                Illegal = sell && IsIllegal(world, m, shop.Terms, item.Record),
            };
        }

        var stock = StockViews(shop, item => View(item.Item, item.Index, false, c));
        var goodsOf = new Dictionary<CharacterId, IReadOnlyList<TradeItemView>>();
        foreach (int seller in Sellers(world, w, c, t))
            goodsOf[world.Characters.IdOf(seller)] = Goods(world.Characters.Cold(seller)!, item => View(item.Item, item.Index, true, seller));

        var held = HeldView(w, world, goodsOf, (item, sell, seller) => View(item, -1, sell, seller), c);
        string name = world.ShownName(world.Characters.Cold(t)!, ShownPlace.Window);
        var purse = PurseOf(world, w, world.Characters.Cold(c));
        long shopMoney = ShopMoney(world, squad, shop, purse);
        return new TradeView(w.Customer, w.Trader, name, shopMoney, purse.Money, shop.Window.Width, shop.Window.Height, stock,
            goodsOf[w.Customer], shop.Terms.BuysStolen, shop.Terms.BuysIllegal)
        {
            Held = held,
            GoodsOf = goodsOf,
            HoldsCustomer = w.HoldsCustomer,
            RestockHours = DailyRestock.HoursLeft(world, shop, !PlayersSquad(world, squad) && TemplateOf(squad.TemplateId) is not null),
        };
    }

    /// <summary>
    /// Only the window grid's own items, at their All() indices (which tokens use): a bag's contents are not loose stock.
    /// </summary>
    static List<TradeItemView> StockViews(Shop shop, Func<(ItemInstance Item, int Index), TradeItemView> view)
    {
        var stock = new List<TradeItemView>(shop.Window.Items.Count);
        int at = 0;

        foreach (var item in shop.Window.Items)
        {
            stock.Add(view((item, at)));
            at += 1 + (item.Contents?.All().Count() ?? 0);
        }

        return stock;
    }

    /// <summary>
    /// The views of the seller's items in movable sections, with their inventory index.
    /// </summary>
    static TradeItemView[] Goods(CharacterCold seller, Func<(ItemInstance Item, int Index), TradeItemView> view) =>
        seller.Inventory!
            .All()
            .Select((item, index) => (item, index))
            .Where(p => InventoryCommands.IsMovableSection(p.item.Section))
            .Select(view)
            .ToArray();

    /// <summary>
    /// The customer, then the player's other characters who could take the trade over: able to trade, within <see cref="TradeSettings.PassRange"/>
    /// of the trader and not of its squad (a faction shop's own members).
    /// </summary>
    IEnumerable<int> Sellers(World world, TradeWindow w, int c, int t)
    {
        yield return c;

        int shopSquad = world.Characters.Cold(t)!.SquadId;
        int own = w.Seat.Faction.Index;

        foreach (var squad in world.Squads.All)
        {
            if (squad.Faction < 0 || squad.Faction != own && squad.Faction != _data.PlayerFaction || squad.Id == shopSquad) continue;

            foreach (var id in squad.Members)
            {
                if (id != w.Customer && world.Characters.TryResolveNext(id, out int s) && Trades(world.Characters.Cold(s))
                    && InReach(world, s, t, Settings.PassRange))
                {
                    yield return s;
                }
            }
        }
    }

    /// <summary>
    /// The held item priced as stock (lifted from the stock) or as its seller's goods (lifted from a seller's window, <see cref="Sellers"/>); null
    /// otherwise.
    /// </summary>
    static TradeItemView? HeldView(TradeWindow w, World world, Dictionary<CharacterId, IReadOnlyList<TradeItemView>> goodsOf,
        Func<ItemInstance, bool, int, TradeItemView> view, int c) =>
        w.Seat.Held switch
        {
            { From.Holder: ItemHolder.Stock } h => view(h.Item, false, c),
            { From.Holder: ItemHolder.Character } h when goodsOf.ContainsKey(h.From.Character)
                && world.Characters.TryResolveNext(h.From.Character, out int s) => view(h.Item, true, s),
            _ => null,
        };

    #endregion
}