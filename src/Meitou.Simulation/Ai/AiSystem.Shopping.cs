using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Kidnap;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Trading;

namespace Meitou.Simulation.Ai;

/// <summary>
/// Goal 118/119, the buying (docs/game/ai-tasks.md "Shopping"): the think starts the shopper's timer on arrival; this serial step buys, as it changes
/// the shops' stock and the squads' purses.
/// </summary>
public sealed partial class AiSystem
{
    /// <summary>
    /// Set by a think that started a shopper's timer (AiMind.NextBuyTick); the step runs while any shopper is waiting.
    /// </summary>
    /// <summary>
    /// Per-partition mailbox for shoppers newly arriving at a counter during parallel think.
    /// </summary>
    readonly SlotMailbox _shopMailbox = new();

    /// <summary>
    /// Shoppers currently waiting on <see cref="AiMind.NextBuyTick"/>, kept in ascending slot order.
    /// </summary>
    readonly List<int> _activeShoppers = [];

    /// <summary>
    /// Reused scratch list for draining <see cref="_shopMailbox"/>.
    /// </summary>
    readonly List<int> _newShoppers = [];

    /// <summary>
    /// Set by the think when a shopper starts waiting at a shop counter; cleared and re-armed by <see cref="BuyForShoppers"/>.
    /// </summary>
    int _shopping;
    /// <summary>
    /// The trade system that does the buying, resolved on first use.
    /// </summary>
    TradeSystem? _trade;

    /// <summary>
    /// Where goal 118 goes (<c>FUN_1409997f0</c>, <b>Verified</b>): the building it picks (<see cref="ShopFor"/>) in the shopper's town
    /// (<see cref="ShopTown"/>), the shop counter in it that is the goal's target, drawn at random among its counters (<c>FUN_14054d8f0</c>;
    /// <see cref="CountersIn"/>), and where the walk there ends: the counter's use spot on its floor nearest the shopper, as for any store
    /// (<see cref="TownDutySystem.StoreSpot"/>). A building without a counter is the target itself, its origin on any floor. Null when it picks
    /// none. Only looks: the planner asks it for goals the character does not take up.
    /// </summary>
    (TownBuilding Shop, string? Counter, Vector3 At)? ShopVisit(World world, CharacterId self, int town, AiMind mind)
    {
        ulong roll = TargetRoll(world, self, AiBehaviour.Shop);
        var (places, _, random) = ShopTown(world, self.Slot, town);
        if (ShopFor(places, mind, roll, random) is not { } shop) return null;

        int counters = CountersIn(world, places, shop).Count;
        if (counters > 0 && CountersIn(world, places, shop, Rng.Int(Rng.Mix(roll), counters)).Picked is { } counter
            && TownDutySystem.StoreSpot(world, data.Db, counter, world.Characters.Next[self.Slot].Position) is { } spot)
            return (shop, counter, spot);

        return (shop, null, new Vector3(shop.Position.X, float.NaN, shop.Position.Z));
    }

    /// <summary>
    /// How many shop counters stand in <paramref name="building"/> (the BF_SHOP pieces of its interior, function 9): its own
    /// (<see cref="TownFixture.SellsToShoppers"/>), then those the players built in it (<see cref="TownPlaces.PlayerCounters"/>); and the id of the
    /// one numbered <paramref name="pick"/>, null for a number out of range. Asked at every shopping desire, so it allocates nothing.
    /// </summary>
    static (int Count, string? Picked) CountersIn(World world, TownPlaces places, TownBuilding building, int pick = -1)
    {
        int count = 0;
        string? picked = null;
        for (int k = 0; k < building.Fixtures.Count; k++)
        {
            var f = building.Fixtures[k];
            if (!f.SellsToShoppers || world.Fixtures.Find(f.Id) is null) continue;
            if (count++ == pick) picked = f.Id;
        }

        if (places.PlayerCounters.Count == 0 || !places.PlayerCounters.TryGetValue(building.Key, out var built)) return (count, picked);

        for (int k = 0; k < built.Count; k++)
        {
            if (world.Machines.Find(built[k]) is null) continue;   // taken down since the places were built
            if (count++ == pick) picked = built[k];
        }

        return (count, picked);
    }

    /// <summary>
    /// The factor of the pick, which multiplies the goal's desire (<c>FUN_1409997f0</c>, <b>Verified</b>): 1 for a building with a shop counter in it
    /// (<see cref="CountersIn"/>), else <see cref="ShopNoCounterFactor"/>.
    /// </summary>
    static float ShopFactor(World world, TownPlaces places, TownBuilding building) =>
        CountersIn(world, places, building).Count > 0 ? 1 : ShopNoCounterFactor;

    /// <summary>
    /// Goal 118 acted out: the walk to the counter it drew (<see cref="ShopVisit"/>, once per target), over as soon as it is within the counter's
    /// use range on its floor (<see cref="TownDutySystem.AtStore"/>, <c>isAtLocation</c>), or to within <see cref="WorkReach"/> of a building
    /// without one. There <c>Task_Shopping</c> (119) runs: it faces the counter (<c>FUN_140337d00</c>, <b>Verified</b>) and buys its first unit a
    /// second on, then one a second (<see cref="BuyForShoppers"/>).
    /// </summary>
    void ActShop(World world, int slot, AiMind mind, Blackboard board)
    {
        var table = world.Characters;
        if (mind.Target is null)
        {
            var visit = ShopVisit(world, table.IdOf(slot), board.Town, mind);
            (mind.ShopAt, mind.ShopCounter, mind.Target) = (visit?.Shop, visit?.Counter, visit?.At);
        }

        if (mind.Target is not { } goTo)
        {
            Become(world, slot, CharacterTask.Idle);
            return;
        }

        ref var n = ref table.Next[slot];
        bool there;
        if (mind.ShopCounter is not { } counter)
        {
            there = GoToSpot(world, slot, mind, Flat(goTo), GiveUp.Target, SpeedMode.Walk, WorkReach);
        }
        else if (there = TownDutySystem.AtStore(world, in n, counter))
        {
            mind.Walking = false;
            mind.FailedWalks = 0;
        }
        else if (GoToSpot(world, slot, mind, Flat(goTo), GiveUp.Target, SpeedMode.Walk, height: goTo.Y))
        {
            // Its walk ended out of the counter's reach: it buys from as near as it came (engine choice: drawing again would walk it there for
            // ever). With the counter gone the next think draws again.
            there = CounterAt(world, counter) is not null;
            if (!there) mind.Target = null;
        }

        if (!there)
        {
            mind.NextBuyTick = 0;   // walking: the task is not running
            return;
        }

        Become(world, slot, CharacterTask.Idle);
        if (mind.ShopCounter is { } faced && CounterAt(world, faced) is { } at) DialogueOrders.Face(table, slot, at);

        if (mind.ShopAt is null || mind.NextBuyTick != 0) return;

        mind.NextBuyTick = world.Tick + BuyTicks(world);
        PostSlot(_shopMailbox, slot);
        Interlocked.Exchange(ref _shopping, 1);
    }

    /// <summary>
    /// Where the shop counter <paramref name="id"/>, a town's fixture or a player's machine, stands; null once it is gone.
    /// </summary>
    static Vector3? CounterAt(World world, string id) => world.Fixtures.Find(id)?.Position ?? world.Machines.Find(id)?.Position;

    /// <summary>
    /// Ticks between two units (Task_Shopping's timer is 1.0 s, FUN_14033a4c0 / FUN_140337d00, Verified).
    /// </summary>
    static long BuyTicks(World world) => (long)MathF.Ceiling(1 / world.TickSeconds);

    /// <summary>
    /// Task_Shopping's update (<c>FUN_140337d00</c>) for every shopper whose timer ran out, in slot order: it buys one unit (<see cref="BuyOnce"/>)
    /// and waits another second; a call that buys nothing ends the task (as finished when it had bought, else as impossible: <b>Observed</b>, Meitou
    /// ends both alike), so the shopper picks its shop again at its next think. A shopper the AI no longer runs, or no longer at its shop, loses its
    /// timer.
    /// </summary>
    void BuyForShoppers(World world)
    {
        if (_shopMailbox.Drain(_newShoppers))
        {
            bool added = false;
            for (int k = 0; k < _newShoppers.Count; k++)
            {
                int slot = _newShoppers[k];
                if (!_activeShoppers.Contains(slot))
                {
                    _activeShoppers.Add(slot);
                    added = true;
                }
            }

            if (added && _activeShoppers.Count > 1) _activeShoppers.Sort();
        }

        var table = world.Characters;
        int write = 0;
        for (int k = 0; k < _activeShoppers.Count; k++)
        {
            int s = _activeShoppers[k];
            if ((uint)s >= (uint)table.HighWater || table.Cold(s) is not { Ai: { NextBuyTick: not 0 } mind } cold) continue;

            ref var n = ref table.Next[s];
            if (!n.Alive || mind.Behaviour != AiBehaviour.Shop || mind.ShopAt is not { } shop || mind.Walking || !Holds(n, cold))
            {
                mind.NextBuyTick = 0;
                continue;
            }

            if (world.Tick < mind.NextBuyTick)
            {
                _activeShoppers[write++] = s;
                continue;
            }

            if (BuyOnce(world, s, mind, shop))
            {
                mind.NextBuyTick = world.Tick + BuyTicks(world);
                _activeShoppers[write++] = s;
            }
            else
            {
                mind.NextBuyTick = 0;
                mind.Target = null;
                mind.ShopAt = null;
            }
        }

        if (write < _activeShoppers.Count) _activeShoppers.RemoveRange(write, _activeShoppers.Count - write);
        if (_activeShoppers.Count > 0) Interlocked.Exchange(ref _shopping, 1);
    }

    /// <summary>
    /// The player faction a shopper buys for: its own when a human plays it (its money, its shop counters), else the player's
    /// (<see cref="PopulationData.PlayerFactionOf"/>), whose counters an NPC shopper buys from.
    /// </summary>
    int ShopperPlayerFaction(World world, int slot) =>
        world.Characters.Cold(slot) is { } cold && world.Players.Of(cold.Faction) is { } side ? side.Index : data.PlayerFactionOf(world);

    /// <summary>
    /// One call of the buying step (<c>FUN_1409a14b0</c>, <b>Verified</b>): the first open entry of the list; each attempt counts a unit of it before
    /// the sale, and a sale that fails (cannot pay, no room) tries again while the entry has units left; a function no seller has an item of is set
    /// aside for the call and the next open entry is taken. True after the first unit bought; false when nothing was left to try.
    /// </summary>
    bool BuyOnce(World world, int slot, AiMind mind, TownBuilding shop)
    {
        _trade ??= world.SystemOf<TradeSystem>();
        if (_trade is null) return false;
        var market = _trade.Market(world);
        var list = mind.Shopping;
        var id = world.Characters.IdOf(slot);
        int playerFaction = ShopperPlayerFaction(world, slot);
        list.Begin(ShopTown(world, slot, mind.Squad.Ai?.Town ?? -1).Key, ShoppingList.DayOf(world.GameHours), world.Hour);
        Span<int> skipped = stackalloc int[list.Count];
        int skips = 0;
        int k = list.NextOpen(skipped[..0]);
        for (int attempt = 0; k >= 0; attempt++)
        {
            int function = list.FunctionOf(k);
            ulong roll = Rng.Hash(world.Seed, Rng.Key(id), RngPurpose.Trade, SeedSalts.AiShop ^ (ulong)world.Tick << 8 ^ (ulong)attempt);
            var sale = NpcTrade.Buy(world, market, playerFaction, slot, shop, function, roll);
            if (sale == NpcSale.NoItem)
            {
                skipped[skips++] = function;
                k = list.NextOpen(skipped[..skips]);
                continue;
            }

            list.Use(k);
            if (sale == NpcSale.Sold) return true;
            if (!list.IsOpen(k)) k = list.NextOpen(skipped[..skips]);
        }

        return false;
    }
}