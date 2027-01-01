using System.Numerics;
using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Production;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Trading;

namespace Meitou.Simulation.Replication.Bots;

/// <summary>
/// A benchmark seat's work and shopping decisions. Only the replica supplies targets. A successful send records an attempt,
/// and subsequent decisions use the server's published result.
/// </summary>
internal sealed class BotEconomy
{
    #region Decisions

    /// <summary>
    /// Tick of the last send. A stalled replica must not repeat a transaction or order for the same frame.
    /// </summary>
    long _sentAt = -1;

    /// <summary>
    /// Last command accepted by the link, for aggregate bot activity counts.
    /// </summary>
    internal string LastAction { get; private set; } = "";

    /// <summary>
    /// Suppress fallback travel while a previous command runs.
    /// </summary>
    internal bool Busy { get; private set; }

    /// <summary>
    /// A bench worker or customer, rotating through the controllable characters. Leave ongoing jobs alone.
    /// </summary>
    CharacterSnapshot? Available(IReadOnlyList<CharacterSnapshot> mine, Random random)
    {
        Busy = false;
        int offset = random.Next(mine.Count);
        for (int i = 0; i < mine.Count; i++)
        {
            var c = mine[(offset + i) % mine.Count];
            if (c.Animal || !c.Conscious || c.InCombat || c.Imprisoned || c.Down || c.Asleep) continue;
            if (c.Task is CharacterTask.Idle or CharacterTask.Wander or CharacterTask.GoTo) return c;
        }

        Busy = true;
        return null;
    }

    /// <summary>
    /// Count only commands actually sent. The server still validates ownership, access, money, reach and inventory tokens.
    /// </summary>
    bool Send(ReplicaLink link, string label, SimCommand command)
    {
        if (!link.SendCommand(command)) return false;

        _sentAt = command.Tick;
        LastAction = label;
        return true;
    }

    #endregion

    #region Base management

    /// <summary>
    /// Sites that belong to this seat's faction and can be used in the current snapshot.
    /// </summary>
    readonly HashSet<string> _sites = new(StringComparer.Ordinal);

    /// <summary>
    /// Prefer the last bench once the server shows the recipe queued on it.
    /// </summary>
    string? _queuedAt;

    /// <summary>
    /// A bench window requests the contents of that machine's storage. Close it when leaving to build or prospect.
    /// </summary>
    string? _shown;

    /// <summary>
    /// Publish only changes, as the game does.
    /// </summary>
    void ShowMachine(ReplicaLink link, string? site)
    {
        if (site == _shown) return;

        var message = BotClient.WantedInterest with { ShownMachines = site is null ? [] : [site] };
        if (link.SendSeatInterest(message)) _shown = site;
    }

    /// <summary>
    /// Build or repair a nearby plan, give a job at a completed machine, or prospect and manage inventory on an undeveloped start.
    /// </summary>
    internal bool Manager(WorldSnapshot snapshot, IReadOnlyList<CharacterSnapshot> mine, ReplicaLink link, Random random)
    {
        Busy = true;
        if (_sentAt == snapshot.Tick || Available(mine, random) is not { } worker) return false;

        var plan = FindSites(snapshot, worker.Position);
        var machine = PickMachine(snapshot, random);
        if (plan is not null && (machine is null || (_queuedAt is null && random.Next(2) == 0)))
        {
            ShowMachine(link, null);
            return Send(link, "build", new BuildOrder([worker.Id], plan.Id) { Tick = snapshot.Tick });
        }

        ShowMachine(link, machine?.Site);
        if (machine is not null) return RunMachine(snapshot, worker, machine, link, random);

        _queuedAt = null;
        if (random.Next(3) == 0) return Send(link, "prospect", new ProspectOrder(worker.Id) { Tick = snapshot.Tick });

        return random.Next(2) == 0 && Arrange(snapshot, worker, link);
    }

    /// <summary>
    /// Collect completed personal sites once for the machine lookup and find the nearest active construction or repair site.
    /// </summary>
    BuildingSnapshot? FindSites(WorldSnapshot snapshot, Vector3 at)
    {
        _sites.Clear();
        BuildingSnapshot? nearest = null;
        float best = float.MaxValue;
        foreach (var site in snapshot.Buildings)
        {
            if (site.Owner != snapshot.Viewer.Faction || site.Hibernated || site.Stowed || site.Dismantling || site.Paused) continue;

            if (site.Complete && !site.Destroyed) _sites.Add(site.Id);
            if (!site.NeedsWork || site.WallParent is not null) continue;

            float distance = Vector3.DistanceSquared(at, site.Position);
            if (distance >= best) continue;

            best = distance;
            nearest = site;
        }

        return nearest;
    }

    /// <summary>
    /// Sample owned workstations without building a candidate list. Automatic producers use the game's auto-haul order.
    /// </summary>
    MachineSnapshot? PickMachine(WorldSnapshot snapshot, Random random)
    {
        MachineSnapshot? picked = null;
        int eligible = 0;
        foreach (var machine in snapshot.Machines)
        {
            if (!machine.Operable || !_sites.Contains(machine.Site)) continue;
            if (!machine.IsAutomatic && machine.MaxOperators > 0 && machine.Operators >= machine.MaxOperators) continue;
            if (machine.Site == _queuedAt && machine.Craft is { Queue.Count: > 0 }) return machine;

            if (random.Next(++eligible) == 0) picked = machine;
        }

        return picked;
    }

    /// <summary>
    /// A craft order needs a separate worker order. Give at most one permanent machine job to an idle character with no existing jobs.
    /// </summary>
    bool RunMachine(WorldSnapshot snapshot, CharacterSnapshot worker, MachineSnapshot machine, ReplicaLink link, Random random)
    {
        bool followUp = _queuedAt == machine.Site;
        _queuedAt = null;
        if (!followUp && machine.Craft is { Queue.Count: 0 } && snapshot.Crafts.TryGetValue(machine.Site, out var options))
        {
            var recipe = PickRecipe(options, random);
            if (recipe is not null && Send(link, "craft", new QueueCraft(machine.Site, recipe.Key) { Tick = snapshot.Tick }))
            {
                _queuedAt = machine.Site;
                return true;
            }
        }

        if (!followUp && !worker.Selected && random.Next(2) == 0)
            return Send(link, "select", new SelectCommand([worker.Id]) { Tick = snapshot.Tick });

        if (worker.Selected && worker.Jobs.Count == 0 && random.Next(2) == 0)
        {
            var task = machine.IsAutomatic ? TaskType.OperateAutomaticMachinery : TaskType.OperateMachinery;
            return Send(link, "job", new AddJob([worker.Id], task, machine.Site) { Tick = snapshot.Tick });
        }

        return Send(link, "operate", new OperateOrder([worker.Id], machine.Site) { Tick = snapshot.Tick });
    }

    /// <summary>
    /// Pick one of the listed, unlocked recipes on the replica's craft panel.
    /// </summary>
    static CraftOptionView? PickRecipe(IReadOnlyList<CraftOptionView> options, Random random)
    {
        CraftOptionView? result = null;
        int count = 0;
        foreach (var option in options)
        {
            if (option.Listed && option.Unlocked && random.Next(++count) == 0) result = option;
        }

        return result;
    }

    #endregion

    #region Trading

    /// <summary>
    /// Give a customer time to walk up and trade. A failed path or closed shop must not stall this bot permanently.
    /// </summary>
    int _walkRemaining;

    /// <summary>
    /// Finish an open session on the decision after a transaction attempt.
    /// </summary>
    bool _closing;

    /// <summary>
    /// Avoid immediately reopening the same merchant after a transaction or a failed approach.
    /// </summary>
    CharacterId _lastTrader = CharacterId.None;

    /// <summary>
    /// Walk up through a normal trade order. Wait for the trade panel, act once, close, then travel or try another merchant.
    /// </summary>
    internal bool Trader(WorldSnapshot snapshot, IReadOnlyList<CharacterSnapshot> mine, ReplicaLink link, Random random)
    {
        Busy = true;
        if (_sentAt == snapshot.Tick) return false;

        Busy = false;
        if (snapshot.Trade is { } trade)
        {
            _walkRemaining = 0;
            if (!_closing && Transact(trade, snapshot.Tick, link, random))
            {
                _closing = true;
                return true;
            }

            return Send(link, "closeTrade", new CloseTrade { Tick = snapshot.Tick });
        }

        _closing = false;
        if (_walkRemaining > 0)
        {
            _walkRemaining--;
            Busy = true;
            return false;
        }

        if (Available(mine, random) is not { } customer) return false;
        var trader = Merchant(snapshot, customer);
        _lastTrader = trader?.Id ?? CharacterId.None;
        if (trader is null) return random.Next(3) == 0 && Arrange(snapshot, customer, link);
        if (!Send(link, "openTrade", new OpenTrade(customer.Id, trader.Id) { Tick = snapshot.Tick })) return false;

        _walkRemaining = 6;
        return true;
    }

    /// <summary>
    /// Choose a visible, non-hostile trader in walking range. A hostile trader would turn the order into an attack.
    /// </summary>
    CharacterSnapshot? Merchant(WorldSnapshot snapshot, CharacterSnapshot customer)
    {
        CharacterSnapshot? nearest = null;
        float best = 500 * 500;
        foreach (var c in snapshot.Characters)
        {
            if (!c.IsTrader || !c.Standing || c.HostileToPlayer || c.Asleep || c.Imprisoned) continue;
            if (c.Id == customer.Id || c.Id == _lastTrader) continue;

            float distance = Vector3.DistanceSquared(customer.Position, c.Position);
            if (distance >= best) continue;

            best = distance;
            nearest = c;
        }

        return nearest;
    }

    /// <summary>
    /// Trade one affordable unit, using the current window's token. Sell only ordinary loose goods from the customer's main grid.
    /// </summary>
    bool Transact(TradeView trade, long tick, ReplicaLink link, Random random)
    {
        var sell = Offer(trade.Goods, trade.ShopMoney, true, random);
        var buy = Offer(trade.Stock, trade.PlayerMoney, false, random);
        if (sell is not null && (buy is null || random.Next(2) == 0))
            return Send(link, "sell", new SellItem(sell.Token, 1) { Tick = tick, From = trade.Customer });

        return buy is not null && Send(link, "buy", new BuyItem(buy.Token, 1) { Tick = tick, Into = trade.Customer });
    }

    /// <summary>
    /// Ignore gear, special items and transactions that require a crime confirmation.
    /// </summary>
    static TradeItemView? Offer(IReadOnlyList<TradeItemView> items, long money, bool sell, Random random)
    {
        TradeItemView? picked = null;
        int eligible = 0;
        foreach (var item in items)
        {
            if (item.Stolen || item.Illegal || item.Unique || item.Container || item.Lock is not null || item.Buyback) continue;
            if (sell && item.Section != ContainerSections.MainGrid) continue;
            if (item.Quantity < 1 || item.UnitPrice <= 0 || item.UnitPrice > money) continue;

            if (random.Next(++eligible) == 0) picked = item;
        }

        return picked;
    }

    /// <summary>
    /// An inventory action that does not interrupt an outstanding walk or job.
    /// </summary>
    bool Arrange(WorldSnapshot snapshot, CharacterSnapshot worker, ReplicaLink link) =>
        Send(link, "arrange", new ArrangeInventory(worker.Id) { Tick = snapshot.Tick });

    #endregion
}
