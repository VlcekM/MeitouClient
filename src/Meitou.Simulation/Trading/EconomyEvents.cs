namespace Meitou.Simulation.Trading;

/// <summary>
/// How a money event changes circulating player cats.
/// </summary>
internal enum EconomyFlowKind : byte
{
    /// <summary>
    /// Player cats entered active circulation.
    /// </summary>
    Inflow,

    /// <summary>
    /// Player cats left active circulation (paid to NPC systems or removed).
    /// </summary>
    Outflow,

    /// <summary>
    /// Player cats moved between active player purses (zero net change to circulating player cats).
    /// </summary>
    Transfer,

    /// <summary>
    /// An NPC-to-NPC transaction with zero impact on player cats, tracked for NPC trading volume.
    /// </summary>
    NpcOnly,

    /// <summary>
    /// Cats left active circulation because a clan dissolved (balance remains on the dissolved faction record).
    /// </summary>
    DissolvedExit,
}

/// <summary>
/// Mutually exclusive trading channel for volume tracking without double counting.
/// </summary>
internal enum TradeChannel : byte
{
    /// <summary>
    /// Non-trade cash movement (bounty, bail, rent, dialogue, admin, etc.).
    /// </summary>
    None,

    /// <summary>
    /// An NPC bought from NPC stock.
    /// </summary>
    NpcToNpc,

    /// <summary>
    /// An NPC bought from a player shop counter.
    /// </summary>
    NpcToPlayer,

    /// <summary>
    /// A player bought from or sold to an NPC trader or NPC building stock.
    /// </summary>
    PlayerToNpc,

    /// <summary>
    /// A player traded with another player faction (shop counter, faction shop, or barter).
    /// </summary>
    PlayerToPlayer,
}

/// <summary>
/// Source category of a recorded economy event.
/// </summary>
internal enum EconomySource : byte
{
    /// <summary>
    /// Starting cats granted when a player faction is initialized.
    /// </summary>
    StartingCats,

    /// <summary>
    /// Fresh purchase in the trade window.
    /// </summary>
    TradeWindowBuy,

    /// <summary>
    /// Fresh sale in the trade window (including from a machine window).
    /// </summary>
    TradeWindowSell,

    /// <summary>
    /// Buyback purchase in the trade window, undoing an earlier sale at its original coins.
    /// </summary>
    BuybackBuy,

    /// <summary>
    /// Buyback sale in the trade window, undoing an earlier purchase at its original coins.
    /// </summary>
    BuybackSell,

    /// <summary>
    /// Fee paid to learn a blueprint or map in place from trader stock.
    /// </summary>
    BlueprintRead,

    /// <summary>
    /// An NPC shopper buying from a player shop counter.
    /// </summary>
    NpcShopSale,

    /// <summary>
    /// A player character buying from NPC building stock.
    /// </summary>
    PlayerNpcPurchase,

    /// <summary>
    /// An NPC shopper buying from NPC building stock.
    /// </summary>
    NpcToNpcShopping,

    /// <summary>
    /// A trade completed through a player-built shop counter.
    /// </summary>
    PlayerShopCounter,

    /// <summary>
    /// Cats transferred in a player-to-player clan barter deal.
    /// </summary>
    Barter,

    /// <summary>
    /// Player house lease rent or unused-period refund.
    /// </summary>
    HouseLease,

    /// <summary>
    /// Player inn bed/chest rental payment or unused-period refund.
    /// </summary>
    InnRental,

    /// <summary>
    /// Player-to-player house sale via the house market.
    /// </summary>
    HouseMarket,

    /// <summary>
    /// Eminent domain house reclaim compensation.
    /// </summary>
    HouseReclaim,

    /// <summary>
    /// Purchasing a town house or town-built site from an NPC town.
    /// </summary>
    BuildingPurchase,

    /// <summary>
    /// Claiming a bounty reward from an NPC faction.
    /// </summary>
    Bounty,

    /// <summary>
    /// Paying bail to release a prisoner.
    /// </summary>
    Bail,

    /// <summary>
    /// Selling a character to a slaver.
    /// </summary>
    SlaveSale,

    /// <summary>
    /// Buying a slave free from a slaver.
    /// </summary>
    SlavePurchase,

    /// <summary>
    /// Buying an animal from an animal trader.
    /// </summary>
    AnimalPurchase,

    /// <summary>
    /// Cats given to the player by a dialogue effect (<c>DA_GIVE_MONEY</c>).
    /// </summary>
    DialogueReward,

    /// <summary>
    /// Cats taken from the player by a dialogue effect (<c>DA_TAKE_MONEY</c>).
    /// </summary>
    DialogueFee,

    /// <summary>
    /// Fee paid to a plastic surgeon.
    /// </summary>
    Surgery,

    /// <summary>
    /// Fee paid to rent an NPC inn bed.
    /// </summary>
    BedRental,

    /// <summary>
    /// Physical Cats money item converted into faction balance.
    /// </summary>
    CatsItem,

    /// <summary>
    /// Admin/debug money adjustment (<c>DebugMoney</c>).
    /// </summary>
    AdminDebug,

    /// <summary>
    /// Remaining balance brought into a target clan when the last player leaves the old clan.
    /// </summary>
    ClanMerge,

    /// <summary>
    /// Code-mod squad own-purse balance returned to its player faction purse.
    /// </summary>
    PurseMerge,

    /// <summary>
    /// Active clan balance leaving active circulation upon clan dissolution.
    /// </summary>
    DissolvedExit,

    /// <summary>
    /// Daily percentage upkeep charged on player-owned NPC-town real estate.
    /// </summary>
    PropertyUpkeep,

    /// <summary>
    /// Payment from an NPC city to the faction returning a house.
    /// </summary>
    CityBuyback,

    /// <summary>
    /// A clan founded one or more new outposts.
    /// </summary>
    OutpostFounding,
}

/// <summary>
/// Read-only economy telemetry event emitted after a balance or trade transition completes.
/// </summary>
/// <param name="Tick">World tick when the event occurred.</param>
/// <param name="Flow">How the event affects circulating player cats.</param>
/// <param name="Source">Specific engine source of the event.</param>
/// <param name="Channel">Mutually exclusive trade channel (or <see cref="TradeChannel.None"/>).</param>
/// <param name="Amount">Absolute cats moved (non-negative).</param>
/// <param name="Units">Item or character units traded (0 for pure cash transfers).</param>
/// <param name="FromFaction">Paying faction index (-1 for NPC creation or unknown).</param>
/// <param name="ToFaction">Receiving faction index (-1 for NPC sink or unknown).</param>
/// <param name="ItemRecord">Item record string id for item trades (empty otherwise).</param>
/// <param name="Delivered">Whether traded goods reached the buyer (false when consumed by NPC shopping rules).</param>
/// <param name="Buyback">Whether this event reverses an earlier trade-window deal at its original coins.</param>
internal readonly record struct EconomyEvent(long Tick, EconomyFlowKind Flow, EconomySource Source, TradeChannel Channel, long Amount, int Units,
    int FromFaction, int ToFaction, string ItemRecord, bool Delivered = true, bool Buyback = false)
{
    /// <summary>
    /// Creates a non-trade cash movement event.
    /// </summary>
    internal static EconomyEvent Cash(long tick, EconomyFlowKind flow, EconomySource source, long amount, int fromFaction, int toFaction,
        int units = 0) => new(tick, flow, source, TradeChannel.None, amount, units, fromFaction, toFaction, "");
}

/// <summary>
/// Server-only read-only observer attached to <see cref="World.Economy"/> for dedicated server economy statistics. Never affects simulation state,
/// saves, or state hashes.
/// </summary>
internal interface IEconomyObserver
{
    /// <summary>
    /// Ensures the reconciliation baseline is initialized for <paramref name="world"/> before new economy events fire.
    /// </summary>
    void Attach(World world);

    /// <summary>
    /// Records one completed economy event on the simulation or frame thread.
    /// </summary>
    void Record(World world, in EconomyEvent ev);

    /// <summary>
    /// A machine completed output. Crafted gear retains its actual quality and material for valuation.
    /// </summary>
    void Produced(World world, int faction, Production.Machine machine, int count, Items.ItemInstance? crafted = null);

    /// <summary>
    /// A farm consumed one unit of stored irrigation supplies.
    /// </summary>
    void Irrigated(World world, int faction, string item);

    /// <summary>
    /// A new structure was completed.
    /// </summary>
    void Built(World world, Construction.BuildSite site);
}

/// <summary>
/// Stable string identifiers for economy enums stored in SQLite and returned in JSON.
/// </summary>
internal static class EconomyNames
{
    /// <summary>
    /// Canonical key for a <see cref="EconomyFlowKind"/> value.
    /// </summary>
    internal static string Flow(EconomyFlowKind kind) => kind switch
    {
        EconomyFlowKind.Inflow => "inflow",
        EconomyFlowKind.Outflow => "outflow",
        EconomyFlowKind.Transfer => "transfer",
        EconomyFlowKind.NpcOnly => "npc_only",
        EconomyFlowKind.DissolvedExit => "dissolved_exit",
        _ => "unknown",
    };

    /// <summary>
    /// Canonical key for a <see cref="TradeChannel"/> value.
    /// </summary>
    internal static string Channel(TradeChannel channel) => channel switch
    {
        TradeChannel.NpcToNpc => "npc_to_npc",
        TradeChannel.NpcToPlayer => "npc_to_player",
        TradeChannel.PlayerToNpc => "player_to_npc",
        TradeChannel.PlayerToPlayer => "player_to_player",
        _ => "none",
    };

    /// <summary>
    /// Canonical key for an <see cref="EconomySource"/> value.
    /// </summary>
    internal static string Source(EconomySource source) => source switch
    {
        EconomySource.StartingCats => "starting_cats",
        EconomySource.TradeWindowBuy => "trade_buy",
        EconomySource.TradeWindowSell => "trade_sell",
        EconomySource.BuybackBuy => "buyback_buy",
        EconomySource.BuybackSell => "buyback_sell",
        EconomySource.BlueprintRead => "blueprint_read",
        EconomySource.NpcShopSale => "npc_shop_sale",
        EconomySource.PlayerNpcPurchase => "player_npc_purchase",
        EconomySource.NpcToNpcShopping => "npc_shopping",
        EconomySource.PlayerShopCounter => "player_shop_counter",
        EconomySource.Barter => "barter",
        EconomySource.HouseLease => "house_lease",
        EconomySource.InnRental => "inn_rental",
        EconomySource.HouseMarket => "house_market",
        EconomySource.HouseReclaim => "house_reclaim",
        EconomySource.BuildingPurchase => "building_purchase",
        EconomySource.Bounty => "bounty",
        EconomySource.Bail => "bail",
        EconomySource.SlaveSale => "slave_sale",
        EconomySource.SlavePurchase => "slave_purchase",
        EconomySource.AnimalPurchase => "animal_purchase",
        EconomySource.DialogueReward => "dialogue_reward",
        EconomySource.DialogueFee => "dialogue_fee",
        EconomySource.Surgery => "surgery",
        EconomySource.BedRental => "bed_rental",
        EconomySource.CatsItem => "cats_item",
        EconomySource.AdminDebug => "admin_debug",
        EconomySource.ClanMerge => "clan_merge",
        EconomySource.PurseMerge => "purse_merge",
        EconomySource.DissolvedExit => "dissolved_exit",
        EconomySource.OutpostFounding => "outpost_founding",
        EconomySource.PropertyUpkeep => "property_upkeep",
        EconomySource.CityBuyback => "city_buyback",
        _ => "unknown",
    };
}
