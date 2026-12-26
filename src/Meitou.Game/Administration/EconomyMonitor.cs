using System.Globalization;
using System.Text;
using System.Text.Json;
using Meitou.Simulation;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Items;
using Meitou.Simulation.Production;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Trading;
using Microsoft.AspNetCore.Http;

namespace Meitou.Game.Administration;

/// <summary>
/// Dedicated server economy statistics and monitoring (phase 1). Tracks circulating player cats, daily inflows/outflows by source with
/// reconciliation, wealth distribution, per-active-faction wealth, mutually exclusive NPC/player trade volumes, item cashflows (with buyback
/// reversals and honest definitions), and unusual wealth growth alerts. Retained 30 real UTC days in <c>economy.sqlite3</c> across restarts.
/// Read-only telemetry: never changes gameplay, saves, or state hashes.
/// </summary>
sealed class EconomyMonitor : IEconomyObserver, IDisposable
{
    #region Constants and configuration

    /// <summary>
    /// Milliseconds between SQLite flush batches.
    /// </summary>
    const long FlushIntervalMs = 60_000;

    /// <summary>
    /// Milliseconds between persisted balance/distribution snapshots and wealth growth alert checks.
    /// </summary>
    const long SnapshotIntervalMs = 5 * 60_000;

    /// <summary>
    /// Milliseconds between live UI state refreshes while a browser is watching the Economy tab.
    /// </summary>
    const long LiveIntervalMs = 5_000;

    /// <summary>
    /// How long after the last HTTP request the live state continues refreshing at <see cref="LiveIntervalMs"/>.
    /// </summary>
    const long WatchedMs = 15_000;

    /// <summary>
    /// Rolling window for unusual wealth growth detection (1 real hour).
    /// </summary>
    const long AlertWindowMs = 60 * 60_000;

    /// <summary>
    /// Minimum cooldown between repeated alerts for the same faction unless growth doubled.
    /// </summary>
    const long AlertCooldownMs = 30 * 60_000;

    /// <summary>
    /// Absolute 1-hour wealth gain threshold triggering an alert.
    /// </summary>
    const long AlertAbsJumpCats = 50_000;

    /// <summary>
    /// Minimum 1-hour gain required for a relative-growth alert when starting wealth is positive.
    /// </summary>
    const long AlertRelMinCats = 10_000;

    /// <summary>
    /// Minimum 1-hour gain required for an alert when starting wealth is zero.
    /// </summary>
    const long AlertFromZeroCats = 25_000;

    /// <summary>
    /// Relative 1-hour gain ratio (delta / startCats) triggering an alert.
    /// </summary>
    const double AlertRelRatio = 2.0;

    /// <summary>
    /// Upper bound on distinct item records kept in one pending flush batch; overflow rolls into <see cref="OtherItemRecord"/>.
    /// </summary>
    const int MaxPendingItems = 2048;

    /// <summary>
    /// Upper bound on cached item display names.
    /// </summary>
    const int MaxCachedNames = 4096;

    /// <summary>
    /// Maximum recent attribution entries retained per faction for alert summaries.
    /// </summary>
    const int MaxAttributionEntries = 256;

    /// <summary>
    /// Maximum pending alerts buffered before the next flush.
    /// </summary>
    const int MaxPendingAlerts = 64;

    /// <summary>
    /// Maximum factions emitted in JSON reports (richest first).
    /// </summary>
    const int MaxReportedFactions = 200;

    /// <summary>
    /// Maximum items emitted per ranking list in JSON reports.
    /// </summary>
    const int MaxReportedItems = 25;

    /// <summary>
    /// Maximum recent alerts emitted in JSON reports.
    /// </summary>
    const int MaxReportedAlerts = 50;

    /// <summary>
    /// Synthetic item key used when a flush exceeds <see cref="MaxPendingItems"/> distinct records.
    /// </summary>
    const string OtherItemRecord = "__other__";

    /// <summary>
    /// Fixed wealth histogram buckets (inclusive lower, exclusive upper except the last).
    /// </summary>
    static readonly (string Label, long Min, long Max)[] WealthBuckets =
    [
        ("0", 0, 1),
        ("1-1k", 1, 1_000),
        ("1k-10k", 1_000, 10_000),
        ("10k-50k", 10_000, 50_000),
        ("50k-250k", 50_000, 250_000),
        ("250k-1M", 250_000, 1_000_000),
        ("1M+", 1_000_000, long.MaxValue),
    ];

    /// <summary>
    /// Honest item ranking definition returned in JSON and shown in the dashboard.
    /// </summary>
    const string ItemProfitDefinition =
        "Gross player sales revenue minus gross player purchase spend per item record over the selected window, "
        + "with same-window trade buybacks subtracted as reversals. Does not include crafting, looting, or prior inventory cost basis.";

    /// <summary>
    /// Honest reconciliation definition returned in JSON and shown in the dashboard.
    /// </summary>
    const string ReconciliationDefinition =
        "Expected change = inflows - outflows - dissolvedExits. Unattributed = (endCats - startCats) - expected change, "
        + "measured continuously per loaded world. Server restarts, save loads, and imports reset the live baseline (counted in baselineResets).";

    #endregion

    #region Internal accumulator types

    /// <summary>
    /// Mutable flow counter for the pending batch.
    /// </summary>
    sealed class FlowAcc
    {
        /// <summary>
        /// Total cats moved.
        /// </summary>
        public long Cats;

        /// <summary>
        /// Transaction count.
        /// </summary>
        public long Count;

        /// <summary>
        /// Units moved (0 for pure cash transfers).
        /// </summary>
        public long Units;
    }

    /// <summary>
    /// Mutable trade-channel counter for the pending batch.
    /// </summary>
    sealed class ChannelAcc
    {
        /// <summary>
        /// Gross non-buyback cats traded.
        /// </summary>
        public long Cats;

        /// <summary>
        /// Non-buyback transaction count.
        /// </summary>
        public long Count;

        /// <summary>
        /// Non-buyback units traded.
        /// </summary>
        public long Units;

        /// <summary>
        /// Units delivered into the buyer's inventory (excludes NPC shopping consumption).
        /// </summary>
        public long DeliveredUnits;

        /// <summary>
        /// Buyback reversal cats traded in this channel.
        /// </summary>
        public long BuybackCats;

        /// <summary>
        /// Buyback reversal units traded in this channel.
        /// </summary>
        public long BuybackUnits;
    }

    /// <summary>
    /// Mutable item cashflow counter for the pending batch.
    /// </summary>
    sealed class ItemAcc(string name)
    {
        /// <summary>
        /// Cached display name of the item record.
        /// </summary>
        public string Name = name;

        /// <summary>
        /// Cats players received selling this item (non-buyback).
        /// </summary>
        public long SellCats;

        /// <summary>
        /// Units players sold (non-buyback).
        /// </summary>
        public long SellUnits;

        /// <summary>
        /// Deal count of player sales (non-buyback).
        /// </summary>
        public long SellDeals;

        /// <summary>
        /// Cats received from NPC buyers (trade window or NPC shopping).
        /// </summary>
        public long NpcSellCats;

        /// <summary>
        /// Cats received from player buyers (player shops or counters).
        /// </summary>
        public long PlayerSellCats;

        /// <summary>
        /// Cats players spent buying this item (non-buyback).
        /// </summary>
        public long BuyCats;

        /// <summary>
        /// Units players bought (non-buyback).
        /// </summary>
        public long BuyUnits;

        /// <summary>
        /// Deal count of player purchases (non-buyback).
        /// </summary>
        public long BuyDeals;

        /// <summary>
        /// Buyback purchases reversing prior sales (<see cref="EconomySource.BuybackBuy"/>).
        /// </summary>
        public long BuybackSellRevCats;

        /// <summary>
        /// Units of buyback purchases reversing prior sales.
        /// </summary>
        public long BuybackSellRevUnits;

        /// <summary>
        /// Buyback sales reversing prior purchases (<see cref="EconomySource.BuybackSell"/>).
        /// </summary>
        public long BuybackBuyRevCats;

        /// <summary>
        /// Units of buyback sales reversing prior purchases.
        /// </summary>
        public long BuybackBuyRevUnits;
    }

    /// <summary>
    /// Cumulative daily counters for one active player faction.
    /// </summary>
    sealed class FactionAcc(string name)
    {
        /// <summary>
        /// Last seen display label.
        /// </summary>
        public string Name = name;

        /// <summary>
        /// Cumulative inflows today.
        /// </summary>
        public long InflowCats;

        /// <summary>
        /// Cumulative outflows today.
        /// </summary>
        public long OutflowCats;

        /// <summary>
        /// Cumulative transfers received today.
        /// </summary>
        public long TransferInCats;

        /// <summary>
        /// Cumulative transfers paid today.
        /// </summary>
        public long TransferOutCats;

        /// <summary>
        /// Cumulative trade deals today.
        /// </summary>
        public long TradeDeals;

        /// <summary>
        /// Rolling 1-hour wealth history samples (UTC ms, total wealth including own-purse).
        /// </summary>
        public Queue<(long UtcMs, long Cats)> History { get; } = new();

        /// <summary>
        /// Recent attribution events inside the rolling 1-hour window.
        /// </summary>
        public Queue<(long UtcMs, string Source, long Inflow, long Outflow, long TransferIn, long TransferOut)> Recent { get; } = new();

        /// <summary>
        /// UTC ms when this faction last triggered an alert.
        /// </summary>
        public long LastAlertUtcMs;

        /// <summary>
        /// Delta cats of the last alert for deduplication.
        /// </summary>
        public long LastAlertDelta;
    }

    /// <summary>
    /// Summary of wealth inequality and distribution metrics across active factions.
    /// </summary>
    readonly record struct DistributionStats(int Count, long Total, long Min, long Max, double Mean, long P50, long P90, double Gini,
        double Top1Share, double Top10Share, (string Label, int Count)[] Histogram);

    /// <summary>
    /// Live balance breakdown across player purses.
    /// </summary>
    readonly record struct BalanceBreakdown(long Circulating, long ActiveFactions, long ReservedHost, long OwnPurse, long Dissolved,
        int ActiveFactionCount);

    /// <summary>
    /// Immutable snapshot of current world balances, active factions, and unflushed pending deltas.
    /// </summary>
    sealed record LiveView(long UtcMs, string UtcDay, long Tick, double GameHours, BalanceBreakdown Balances, DistributionStats Distribution,
        FactionDailyRow[] Factions, int TotalFactions, ReconciliationRow TodayReconciliation, FlowRow[] PendingFlows, ChannelRow[] PendingChannels,
        ItemRow[] PendingItems, EconomyAlertRow[] PendingAlerts, long PendingSeq, GdpRow[] PendingGdp);

    #endregion

    #region Fields

    /// <summary>
    /// Persistent SQLite store.
    /// </summary>
    readonly EconomyStore _store;

    /// <summary>
    /// Player output and intermediate goods at fixed prices, independent of the cash reconciliation.
    /// </summary>
    readonly PlayerProduction _production = new();

    /// <summary>
    /// Synchronizes access to <see cref="_inFlight"/> and <see cref="_latestLive"/> between frame, writer, and HTTP threads.
    /// Never held during simulation event recording.
    /// </summary>
    readonly object _stateLock = new();

    /// <summary>
    /// Flushed batches not yet confirmed committed by SQLite.
    /// </summary>
    readonly List<EconomyFlushBatch> _inFlight = [];

    /// <summary>
    /// Pending flow deltas accumulated since the last flush (frame thread only).
    /// </summary>
    readonly Dictionary<(string Kind, string Source), FlowAcc> _pendingFlows = [];

    /// <summary>
    /// Pending trade-channel deltas accumulated since the last flush (frame thread only).
    /// </summary>
    readonly Dictionary<string, ChannelAcc> _pendingChannels = [];

    /// <summary>
    /// Pending item cashflow deltas accumulated since the last flush (frame thread only).
    /// </summary>
    readonly Dictionary<string, ItemAcc> _pendingItems = [];

    /// <summary>
    /// Per-faction daily accumulators and rolling 1-hour alert windows (frame thread only).
    /// </summary>
    readonly Dictionary<string, FactionAcc> _factions = new(StringComparer.Ordinal);

    /// <summary>
    /// Pending alerts buffered since the last flush (frame thread only).
    /// </summary>
    readonly List<EconomyAlertRow> _pendingAlerts = [];

    /// <summary>
    /// Bounded cache of item record display names (frame thread only).
    /// </summary>
    readonly Dictionary<string, string> _itemNames = new(StringComparer.Ordinal);

    /// <summary>
    /// Currently attached world (reference identity detects save loads and imports).
    /// </summary>
    World? _activeWorld;

    /// <summary>
    /// Last seen population data for resolving item and faction ids/labels.
    /// </summary>
    PopulationData? _activeData;

    /// <summary>
    /// Current UTC calendar date (<c>yyyy-MM-dd</c>).
    /// </summary>
    string _utcDay;

    /// <summary>
    /// Last persisted end balance loaded on startup, used once to detect restart jumps.
    /// </summary>
    long? _seedLastEndCats;

    /// <summary>
    /// Whether the first world of this server run has been attached.
    /// </summary>
    bool _hadWorld;

    /// <summary>
    /// Whether today's <see cref="_dayStartCats"/> has been initialized.
    /// </summary>
    bool _dayInitialized;

    /// <summary>
    /// Circulating cats at the start of the current UTC day.
    /// </summary>
    long _dayStartCats;

    /// <summary>
    /// Cumulative inflows recorded for the current UTC day (including persisted seed).
    /// </summary>
    long _dayInflows;

    /// <summary>
    /// Cumulative outflows recorded for the current UTC day (including persisted seed).
    /// </summary>
    long _dayOutflows;

    /// <summary>
    /// Cumulative dissolved exits recorded for the current UTC day (including persisted seed).
    /// </summary>
    long _dayDissolvedExit;

    /// <summary>
    /// Persisted/frozen unattributed cats from earlier sessions/worlds on the current UTC day.
    /// </summary>
    long _dayUnattributedBase;

    /// <summary>
    /// Baseline resets counted on the current UTC day (restarts with changed balance, loads, imports).
    /// </summary>
    long _dayBaselineResets;

    /// <summary>
    /// Circulating cats at the start of the active world session (or UTC day rollover).
    /// </summary>
    long _baselineCirculating;

    /// <summary>
    /// Inflows recorded in the active world session since <see cref="_baselineCirculating"/>.
    /// </summary>
    long _sessionInflows;

    /// <summary>
    /// Outflows recorded in the active world session since <see cref="_baselineCirculating"/>.
    /// </summary>
    long _sessionOutflows;

    /// <summary>
    /// Dissolved exits recorded in the active world session since <see cref="_baselineCirculating"/>.
    /// </summary>
    long _sessionDissolvedExit;

    /// <summary>
    /// Monotonic sequence number for flush batches.
    /// </summary>
    long _nextSeq;

    /// <summary>
    /// Next monotonic tick deadline for flushing to SQLite.
    /// </summary>
    long _nextFlushAt;

    /// <summary>
    /// Next monotonic tick deadline for taking a snapshot and checking alerts.
    /// </summary>
    long _nextSnapshotAt;

    /// <summary>
    /// Next monotonic tick deadline for refreshing <see cref="_latestLive"/>.
    /// </summary>
    long _nextLiveAt;

    /// <summary>
    /// When a browser last requested <c>/api/economy</c> (monotonic ms).
    /// </summary>
    long _askedAt = long.MinValue / 2;

    /// <summary>
    /// Immutable live view read by HTTP and RCON queries.
    /// </summary>
    volatile LiveView? _latestLive;

    /// <summary>
    /// True once <see cref="Dispose"/> begins so shutdown flushes cleanly once.
    /// </summary>
    bool _disposed;

    #endregion

    #region Lifetime and observer entry points

    /// <summary>
    /// Opens the 30-day SQLite store and seeds today's reconciliation state.
    /// </summary>
    internal EconomyMonitor()
    {
        _utcDay = DayText(DateTime.UtcNow);
        _store = new EconomyStore(OnBatchCommitted);
        var seed = _store.LoadSeed(_utcDay);
        _seedLastEndCats = seed.LastEndCats;

        if (seed.TodayReconciliation is { } rec)
        {
            _dayInitialized = true;
            _dayStartCats = rec.StartCats;
            _dayInflows = rec.InflowsCats;
            _dayOutflows = rec.OutflowsCats;
            _dayDissolvedExit = rec.DissolvedExitCats;
            _dayUnattributedBase = rec.UnattributedCats;
            _dayBaselineResets = rec.BaselineResets;
        }

        foreach (var f in seed.TodayFactions)
        {
            _factions[f.FactionId] = new FactionAcc(f.FactionName)
            {
                InflowCats = f.InflowCats,
                OutflowCats = f.OutflowCats,
                TransferInCats = f.TransferInCats,
                TransferOutCats = f.TransferOutCats,
                TradeDeals = f.TradeDeals,
            };
        }

        long now = Environment.TickCount64;
        _nextFlushAt = now + FlushIntervalMs;
        _nextSnapshotAt = now + SnapshotIntervalMs;
        _nextLiveAt = now;
    }

    /// <summary>
    /// Resets the live reconciliation baseline for <paramref name="world"/> so initial load or save swaps never look like inflows or spikes.
    /// </summary>
    public void Attach(World world)
    {
        var data = world.SystemOf<PopulationSystem>()?.Data;
        var balances = MeasureBalances(world, data, out _);

        if (_activeWorld is not null && !ReferenceEquals(_activeWorld, world) && _hadWorld)
            _dayBaselineResets++;

        if (!_hadWorld && _seedLastEndCats is { } lastEnd && lastEnd != balances.Circulating)
            _dayBaselineResets++;

        if (!_dayInitialized)
        {
            _dayInitialized = true;
            _dayStartCats = balances.Circulating;
        }

        _activeWorld = world;
        _production.Attach(data, world.Seed);
        _activeData = data;
        _hadWorld = true;
        _baselineCirculating = balances.Circulating;
        _sessionInflows = 0;
        _sessionOutflows = 0;
        _sessionDissolvedExit = 0;

        foreach (var acc in _factions.Values)
        {
            acc.History.Clear();
            acc.Recent.Clear();
        }

        PublishLive(world, data, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    }

    /// <summary>
    /// Records one completed economy event on the simulation or frame thread. O(1), bounded memory, zero disk I/O.
    /// </summary>
    public void Record(World world, in EconomyEvent ev)
    {
        if (_disposed || ev.Amount < 0 || !ReferenceEquals(_activeWorld, world)) return;

        RollDayIfNeeded(world, _activeData, DateTime.UtcNow);
        if (ev.Amount == 0 && ev.Units <= 0) return;

        RecordFlow(ev);
        RecordChannel(ev);
        RecordItem(ev);
        RecordFaction(world, ev);

        if (ev.Source == EconomySource.PlayerShopCounter && ev.Flow == EconomyFlowKind.Transfer
            && Producer(world, ev.FromFaction) is { } buyer && Producer(world, ev.ToFaction) is { } seller)
            _production.Trade(buyer, seller, ev.Amount);
    }

    /// <summary>
    /// Production can be attributed only to an existing player faction. Skip the reserved host seat.
    /// </summary>
    GdpRow? Producer(World world, int index)
    {
        if (_disposed || !ReferenceEquals(world, _activeWorld) || _activeData is null) return null;
        if (world.Players.Of(index) is not { Exists: true, Dissolved: false } faction) return null;
        if (faction.Ordinal == 0)
        {
            var players = world.Players;
            bool hostPlays = players.Seats.Count > 0 && ClanMembership.IsPlayed(world, players.Seats[0]);
            if (players.MembersOf(faction, hostPlays).Count == 0) return null;
        }

        RollDayIfNeeded(world, _activeData, DateTime.UtcNow);
        return _production.Row(_utcDay, FactionIdOf(faction), FactionNameOf(faction));
    }

    /// <summary>
    /// Record a successful extraction, harvest or manufacturing batch.
    /// </summary>
    public void Produced(World world, int faction, Machine machine, int count, ItemInstance? crafted)
    {
        if (Producer(world, faction) is { } row) _production.Produce(row, machine, count, crafted);
    }

    /// <summary>
    /// Record farm inputs when the farm draws a physical unit from stock.
    /// </summary>
    public void Irrigated(World world, int faction, string item)
    {
        if (Producer(world, faction) is { } row) _production.Irrigate(row, item);
    }

    /// <summary>
    /// Credit the faction owning the completed building.
    /// </summary>
    public void Built(World world, BuildSite site)
    {
        if (Producer(world, site.Owner) is { } row && _activeData is { } data) _production.Build(row, data, site);
    }

    /// <summary>
    /// Periodic frame-thread pump: handles world swaps, UTC midnight rollover, live refreshes, balance snapshots, alerts, and SQLite flushes.
    /// </summary>
    internal void Sample(World world)
    {
        if (_disposed) return;

        var data = world.SystemOf<PopulationSystem>()?.Data;
        _activeData = data;

        if (!ReferenceEquals(_activeWorld, world))
        {
            Attach(world);
            return;
        }

        var utcNow = DateTime.UtcNow;
        long utcMs = new DateTimeOffset(utcNow, TimeSpan.Zero).ToUnixTimeMilliseconds();
        long mono = Environment.TickCount64;

        bool dayChanged = RollDayIfNeeded(world, data, utcNow);
        bool dueSnapshot = mono >= _nextSnapshotAt;
        bool dueFlush = mono >= _nextFlushAt || dueSnapshot || dayChanged;
        bool watched = mono - Volatile.Read(ref _askedAt) <= WatchedMs;
        bool dueLive = watched && mono >= _nextLiveAt;

        if (dueSnapshot)
        {
            _nextSnapshotAt = mono + SnapshotIntervalMs;
            EvaluateAlerts(world, utcMs);
            Flush(world, data, utcMs, includeSnapshot: true, prune: false);
            _nextFlushAt = mono + FlushIntervalMs;
            _nextLiveAt = mono + LiveIntervalMs;
            return;
        }

        if (dueFlush)
        {
            _nextFlushAt = mono + FlushIntervalMs;
            Flush(world, data, utcMs, includeSnapshot: false, prune: false);
        }

        if (dueLive)
        {
            _nextLiveAt = mono + LiveIntervalMs;
            PublishLive(world, data, utcMs);
        }
    }

    /// <summary>
    /// Performs a final flush and waits for pending SQLite batches to commit.
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;

        _disposed = true;
        if (_activeWorld is { } world)
            Flush(world, _activeData, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), includeSnapshot: true, prune: false);

        _store.Dispose();
    }

    #endregion

    #region Event accumulation

    /// <summary>
    /// Accumulates an event into pending daily flow counters and session reconciliation totals.
    /// </summary>
    void RecordFlow(in EconomyEvent ev)
    {
        switch (ev.Flow)
        {
            case EconomyFlowKind.Inflow:
                _dayInflows += ev.Amount;
                _sessionInflows += ev.Amount;
                break;
            case EconomyFlowKind.Outflow:
                _dayOutflows += ev.Amount;
                _sessionOutflows += ev.Amount;
                break;
            case EconomyFlowKind.DissolvedExit:
                _dayDissolvedExit += ev.Amount;
                _sessionDissolvedExit += ev.Amount;
                break;
        }

        var key = (EconomyNames.Flow(ev.Flow), EconomyNames.Source(ev.Source));
        if (!_pendingFlows.TryGetValue(key, out var acc)) _pendingFlows[key] = acc = new FlowAcc();
        acc.Cats += ev.Amount;
        acc.Count++;
        acc.Units += ev.Units;
    }

    /// <summary>
    /// Accumulates a trade event into its mutually exclusive channel (no double counting).
    /// </summary>
    void RecordChannel(in EconomyEvent ev)
    {
        if (ev.Channel == TradeChannel.None) return;

        string key = EconomyNames.Channel(ev.Channel);
        if (!_pendingChannels.TryGetValue(key, out var acc)) _pendingChannels[key] = acc = new ChannelAcc();

        if (ev.Buyback)
        {
            acc.BuybackCats += ev.Amount;
            acc.BuybackUnits += ev.Units;
            return;
        }

        acc.Cats += ev.Amount;
        acc.Count++;
        acc.Units += ev.Units;
        if (ev.Delivered) acc.DeliveredUnits += ev.Units;
    }

    /// <summary>
    /// Accumulates item-level player sales revenue, purchase spend, and buyback reversals (NPC-only trades excluded).
    /// </summary>
    void RecordItem(in EconomyEvent ev)
    {
        if (ev.Flow == EconomyFlowKind.NpcOnly || ev.ItemRecord.Length == 0 || ev.Channel == TradeChannel.None) return;

        string key = _pendingItems.ContainsKey(ev.ItemRecord) || _pendingItems.Count < MaxPendingItems
            ? ev.ItemRecord
            : OtherItemRecord;
        if (!_pendingItems.TryGetValue(key, out var acc))
        {
            string name = key == OtherItemRecord ? "Other items" : ItemNameOf(key);
            _pendingItems[key] = acc = new ItemAcc(name);
        }

        switch (ev.Source)
        {
            case EconomySource.BuybackBuy:
                acc.BuybackSellRevCats += ev.Amount;
                acc.BuybackSellRevUnits += ev.Units;
                break;
            case EconomySource.BuybackSell:
                acc.BuybackBuyRevCats += ev.Amount;
                acc.BuybackBuyRevUnits += ev.Units;
                break;
            case EconomySource.TradeWindowSell:
            case EconomySource.NpcShopSale:
                acc.SellCats += ev.Amount;
                acc.SellUnits += ev.Units;
                acc.SellDeals++;
                acc.NpcSellCats += ev.Amount;
                break;
            case EconomySource.TradeWindowBuy:
            case EconomySource.PlayerNpcPurchase:
            case EconomySource.BlueprintRead:
                acc.BuyCats += ev.Amount;
                acc.BuyUnits += ev.Units;
                acc.BuyDeals++;
                break;
            case EconomySource.PlayerShopCounter:
                acc.SellCats += ev.Amount;
                acc.SellUnits += ev.Units;
                acc.SellDeals++;
                acc.PlayerSellCats += ev.Amount;
                acc.BuyCats += ev.Amount;
                acc.BuyUnits += ev.Units;
                acc.BuyDeals++;
                break;
        }
    }

    /// <summary>
    /// Attributes cashflows and rolling 1-hour history to the involved player factions.
    /// </summary>
    void RecordFaction(World world, in EconomyEvent ev)
    {
        if (ev.Flow is EconomyFlowKind.NpcOnly or EconomyFlowKind.DissolvedExit) return;

        string source = EconomyNames.Source(ev.Source);
        long utcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        bool isTrade = ev.Channel != TradeChannel.None && !ev.Buyback;

        if (ev.FromFaction >= 0 && world.Players.Of(ev.FromFaction) is { Dissolved: false } payer)
        {
            var acc = FactionAccOf(payer);
            if (ev.Flow == EconomyFlowKind.Outflow) acc.OutflowCats += ev.Amount;
            else if (ev.Flow == EconomyFlowKind.Transfer) acc.TransferOutCats += ev.Amount;

            if (isTrade) acc.TradeDeals++;
            PushRecent(acc, utcMs, source, 0, ev.Flow == EconomyFlowKind.Outflow ? ev.Amount : 0, 0,
                ev.Flow == EconomyFlowKind.Transfer ? ev.Amount : 0);
        }

        if (ev.ToFaction >= 0 && world.Players.Of(ev.ToFaction) is { Dissolved: false } payee)
        {
            var acc = FactionAccOf(payee);
            if (ev.Flow == EconomyFlowKind.Inflow) acc.InflowCats += ev.Amount;
            else if (ev.Flow == EconomyFlowKind.Transfer) acc.TransferInCats += ev.Amount;

            if (isTrade) acc.TradeDeals++;
            PushRecent(acc, utcMs, source, ev.Flow == EconomyFlowKind.Inflow ? ev.Amount : 0, 0,
                ev.Flow == EconomyFlowKind.Transfer ? ev.Amount : 0, 0);
        }
    }

    /// <summary>
    /// Gets or creates the daily accumulator for <paramref name="faction"/>.
    /// </summary>
    FactionAcc FactionAccOf(PlayerFaction faction)
    {
        string id = FactionIdOf(faction);
        string name = FactionNameOf(faction);
        if (!_factions.TryGetValue(id, out var acc)) _factions[id] = acc = new FactionAcc(name);
        else acc.Name = name;

        return acc;
    }

    /// <summary>
    /// Appends one rolling attribution event to a faction's bounded 1-hour window.
    /// </summary>
    static void PushRecent(FactionAcc acc, long utcMs, string source, long inflow, long outflow, long transferIn, long transferOut)
    {
        long cutoff = utcMs - AlertWindowMs;
        while (acc.Recent.Count > 0 && acc.Recent.Peek().UtcMs < cutoff) acc.Recent.Dequeue();
        while (acc.Recent.Count >= MaxAttributionEntries) acc.Recent.Dequeue();

        acc.Recent.Enqueue((utcMs, source, inflow, outflow, transferIn, transferOut));
    }

    #endregion

    #region Snapshots, alerts and flushing

    /// <summary>
    /// Flushes pending deltas on UTC midnight rollover, resets daily counters, and triggers 30-day retention pruning.
    /// </summary>
    bool RollDayIfNeeded(World world, PopulationData? data, DateTime utcNow)
    {
        string today = DayText(utcNow);
        if (today == _utcDay) return false;

        long utcMs = new DateTimeOffset(utcNow, TimeSpan.Zero).ToUnixTimeMilliseconds();
        Flush(world, data, utcMs, includeSnapshot: true, prune: true, pruneMinDay: EconomyStore.MinRetainedDay(utcNow),
            pruneMinUtcMs: utcMs - EconomyStore.RetentionDays * 86_400_000L);

        var balances = MeasureBalances(world, data, out _);
        _utcDay = today;
        _dayStartCats = balances.Circulating;
        _dayInflows = 0;
        _dayOutflows = 0;
        _dayDissolvedExit = 0;
        _dayUnattributedBase = 0;
        _dayBaselineResets = 0;
        _baselineCirculating = balances.Circulating;
        _sessionInflows = 0;
        _sessionOutflows = 0;
        _sessionDissolvedExit = 0;

        foreach (var acc in _factions.Values)
        {
            acc.InflowCats = 0;
            acc.OutflowCats = 0;
            acc.TransferInCats = 0;
            acc.TransferOutCats = 0;
            acc.TradeDeals = 0;
        }

        return true;
    }

    /// <summary>
    /// Checks each active faction's rolling 1-hour wealth growth against Phase 1 thresholds and emits deduplicated alerts.
    /// </summary>
    void EvaluateAlerts(World world, long utcMs)
    {
        var ownPurses = SumOwnPursesByFaction(world);
        var players = world.Players;
        bool hostPlays = players.Seats.Count > 0 && ClanMembership.IsPlayed(world, players.Seats[0]);
        long cutoff = utcMs - AlertWindowMs;

        foreach (var faction in players.Factions)
        {
            if (faction is not { Exists: true, Dissolved: false }) continue;
            if (faction.Ordinal == 0 && players.MembersOf(faction, hostPlays).Count == 0) continue;

            long wealth = faction.Money + ownPurses.GetValueOrDefault(faction.Index);
            var acc = FactionAccOf(faction);
            while (acc.History.Count > 0 && acc.History.Peek().UtcMs < cutoff) acc.History.Dequeue();

            if (acc.History.TryPeek(out var earliest)) CheckFactionAlert(acc, FactionIdOf(faction), earliest, utcMs, wealth);
            acc.History.Enqueue((utcMs, wealth));
        }
    }

    /// <summary>
    /// Evaluates one faction against absolute and relative 1-hour wealth growth thresholds with cooldown deduplication.
    /// </summary>
    void CheckFactionAlert(FactionAcc acc, string factionId, (long UtcMs, long Cats) earliest, long utcMs, long currentWealth)
    {
        if (_pendingAlerts.Count >= MaxPendingAlerts) return;

        long delta = currentWealth - earliest.Cats;
        if (delta <= 0) return;

        double ratio = earliest.Cats > 0 ? (double)delta / earliest.Cats : 0;
        string? kind = null;
        if (delta >= AlertAbsJumpCats) kind = "abs_jump_1h";
        else if (earliest.Cats > 0 && delta >= AlertRelMinCats && ratio >= AlertRelRatio) kind = "rel_jump_1h";
        else if (earliest.Cats <= 0 && delta >= AlertFromZeroCats) kind = "from_zero_1h";

        if (kind is null) return;
        if (utcMs - acc.LastAlertUtcMs < AlertCooldownMs && delta < acc.LastAlertDelta * 2) return;

        (long inflow, long outflow, long txIn, long txOut, string topSource) = SummarizeRecent(acc, utcMs - AlertWindowMs);
        long netTx = txIn - txOut;
        string detail = string.Create(CultureInfo.InvariantCulture,
            $"+{delta:N0} cats over {Math.Max(1, (utcMs - earliest.UtcMs) / 60_000)}m (top source: {topSource})");

        acc.LastAlertUtcMs = utcMs;
        acc.LastAlertDelta = delta;
        _pendingAlerts.Add(new EconomyAlertRow(0, utcMs, _utcDay, factionId, acc.Name, kind, delta, earliest.Cats, currentWealth,
            Math.Round(ratio, 3), topSource, inflow, outflow, netTx, detail));
    }

    /// <summary>
    /// Summarizes a faction's recent 1-hour attribution queue into totals and its largest source key.
    /// </summary>
    static (long Inflow, long Outflow, long TransferIn, long TransferOut, string TopSource) SummarizeRecent(FactionAcc acc, long cutoff)
    {
        long inflow = 0, outflow = 0, txIn = 0, txOut = 0;
        var bySource = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var entry in acc.Recent)
        {
            if (entry.UtcMs < cutoff) continue;

            inflow += entry.Inflow;
            outflow += entry.Outflow;
            txIn += entry.TransferIn;
            txOut += entry.TransferOut;
            long positive = entry.Inflow + entry.TransferIn;
            if (positive > 0) bySource[entry.Source] = bySource.GetValueOrDefault(entry.Source) + positive;
        }

        string topSource = "unattributed";
        long best = 0;
        foreach (var (source, amount) in bySource)
        {
            if (amount <= best) continue;

            best = amount;
            topSource = source;
        }

        return (inflow, outflow, txIn, txOut, topSource);
    }

    /// <summary>
    /// Captures and enqueues the pending delta batch to SQLite, tracking it in flight until committed.
    /// </summary>
    void Flush(World world, PopulationData? data, long utcMs, bool includeSnapshot, bool prune, string pruneMinDay = "", long pruneMinUtcMs = 0)
    {
        var live = BuildLiveView(world, data, utcMs);
        var flows = live.PendingFlows;
        var channels = live.PendingChannels;
        var items = live.PendingItems;
        var alerts = live.PendingAlerts;
        BalanceSnapshotRow? snap = includeSnapshot ? ToSnapshotRow(live) : null;

        long seq = ++_nextSeq;
        var batch = new EconomyFlushBatch
        {
            Seq = seq,
            UtcDay = _utcDay,
            Flows = flows,
            Channels = channels,
            Items = items,
            Production = live.PendingGdp,
            Reconciliation = live.TodayReconciliation,
            Snapshot = snap,
            Factions = live.Factions,
            Alerts = alerts,
            Prune = prune,
            PruneMinDay = pruneMinDay,
            PruneMinUtcMs = pruneMinUtcMs,
        };

        _pendingFlows.Clear();
        _pendingChannels.Clear();
        _pendingItems.Clear();
        _production.Clear();
        _pendingAlerts.Clear();

        lock (_stateLock)
        {
            _inFlight.Add(batch);
            _latestLive = live with { PendingFlows = [], PendingChannels = [], PendingItems = [], PendingAlerts = [], PendingGdp = [], PendingSeq = seq };
        }

        _store.Enqueue(batch);
    }

    /// <summary>
    /// Removes a committed batch from the in-flight list under <see cref="_stateLock"/>.
    /// </summary>
    void OnBatchCommitted(long seq)
    {
        lock (_stateLock)
        {
            _inFlight.RemoveAll(b => b.Seq <= seq);
        }
    }

    /// <summary>
    /// Publishes the latest immutable live view for HTTP and RCON consumers.
    /// </summary>
    void PublishLive(World world, PopulationData? data, long utcMs)
    {
        var live = BuildLiveView(world, data, utcMs);
        lock (_stateLock)
        {
            _latestLive = live;
        }
    }

    /// <summary>
    /// Builds an immutable live snapshot from the frame thread's current world state and pending deltas.
    /// </summary>
    LiveView BuildLiveView(World world, PopulationData? data, long utcMs)
    {
        var balances = MeasureBalances(world, data, out var activeRows);
        var distribution = ComputeDistribution(activeRows);
        long unattr = _dayUnattributedBase + CurrentSessionUnattributed(balances.Circulating);
        var reconciliation = new ReconciliationRow(_utcDay, _dayStartCats, balances.Circulating, _dayInflows, _dayOutflows,
            _dayDissolvedExit, unattr, _dayBaselineResets);

        var flows = _pendingFlows.Select(static kv => new FlowRow(kv.Key.Kind, kv.Key.Source, kv.Value.Cats, kv.Value.Count, kv.Value.Units))
            .ToArray();
        var channels = _pendingChannels.Select(static kv => new ChannelRow(kv.Key, kv.Value.Cats, kv.Value.Count, kv.Value.Units,
            kv.Value.DeliveredUnits, kv.Value.BuybackCats, kv.Value.BuybackUnits)).ToArray();
        var items = _pendingItems.Select(static kv => new ItemRow(kv.Key, kv.Value.Name, kv.Value.SellCats, kv.Value.SellUnits,
            kv.Value.SellDeals, kv.Value.NpcSellCats, kv.Value.PlayerSellCats, kv.Value.BuyCats, kv.Value.BuyUnits, kv.Value.BuyDeals,
            kv.Value.BuybackSellRevCats, kv.Value.BuybackSellRevUnits, kv.Value.BuybackBuyRevCats, kv.Value.BuybackBuyRevUnits)).ToArray();
        var alerts = _pendingAlerts.ToArray();

        return new LiveView(utcMs, _utcDay, world.Tick, world.GameHours, balances, distribution,
            activeRows, activeRows.Length, reconciliation, flows, channels, items, alerts, _nextSeq, _production.Snapshot());
    }

    /// <summary>
    /// Converts a live view into a persisted snapshot row.
    /// </summary>
    static BalanceSnapshotRow ToSnapshotRow(LiveView live) => new(live.UtcMs, live.UtcDay, live.Tick, live.GameHours,
        live.Balances.Circulating, live.Balances.ActiveFactions, live.Balances.ReservedHost, live.Balances.OwnPurse,
        live.Balances.Dissolved, live.Distribution.Count, Math.Round(live.Distribution.Gini, 4), live.Distribution.P50,
        live.Distribution.P90, Math.Round(live.Distribution.Top1Share, 4), Math.Round(live.Distribution.Top10Share, 4));

    /// <summary>
    /// Computes the unexplained balance delta since <see cref="_baselineCirculating"/> for the active world session.
    /// </summary>
    long CurrentSessionUnattributed(long currentCirculating) =>
        (currentCirculating - _baselineCirculating) - (_sessionInflows - _sessionOutflows - _sessionDissolvedExit);

    #endregion

    #region Balance and distribution measurement

    /// <summary>
    /// Measures circulating player cats and builds per-active-faction rows matching <c>clans --json</c> (plus explicit reserved/own-purse/dissolved).
    /// </summary>
    BalanceBreakdown MeasureBalances(World world, PopulationData? data, out FactionDailyRow[] activeRows)
    {
        var ownPurses = SumOwnPursesByFaction(world);
        var players = world.Players;
        bool hostPlays = players.Seats.Count > 0 && ClanMembership.IsPlayed(world, players.Seats[0]);
        long activeFactionCats = 0, reservedHostCats = 0, ownPurseCats = 0, dissolvedCats = 0;
        var rows = new List<FactionDailyRow>();

        // One pass over the characters for all factions: counting each faction alone walks every player character per faction.
        var censuses = FactionCensus.Of(world, players.Factions.Where(static f => f is { Exists: true, Dissolved: false }));

        foreach (var faction in players.Factions)
        {
            if (!faction.Exists) continue;

            long squadOwn = ownPurses.GetValueOrDefault(faction.Index);
            if (faction.Dissolved)
            {
                dissolvedCats += faction.Money + squadOwn;
                continue;
            }

            ownPurseCats += squadOwn;
            var members = players.MembersOf(faction, hostPlays);
            if (faction.Ordinal == 0 && members.Count == 0)
            {
                reservedHostCats += faction.Money;
                continue;
            }

            activeFactionCats += faction.Money;
            string id = data is not null ? data.FactionRecord(faction.Index).Id : $"faction_{faction.Index}";
            string name = data is not null ? ClanMembership.FactionLabel(data, faction) : faction.FactionName ?? id;
            int online = players.Seats.Count(s => s.Faction == faction && ClanMembership.IsPlayed(world, s));
            int chars = censuses[faction].Capped;
            _factions.TryGetValue(id, out var acc);

            rows.Add(new FactionDailyRow(id, name, faction.Money, squadOwn,
                acc?.InflowCats ?? 0, acc?.OutflowCats ?? 0, acc?.TransferInCats ?? 0, acc?.TransferOutCats ?? 0,
                acc?.TradeDeals ?? 0, chars, online, members.Count));
        }

        rows.Sort(static (a, b) => (b.EndCats + b.OwnPurseCats).CompareTo(a.EndCats + a.OwnPurseCats));
        activeRows = [.. rows];
        long circulating = activeFactionCats + reservedHostCats + ownPurseCats;
        return new BalanceBreakdown(circulating, activeFactionCats, reservedHostCats, ownPurseCats, dissolvedCats, rows.Count);
    }

    /// <summary>
    /// Sums code-mod squad own-purse balances keyed by owning faction index.
    /// </summary>
    static Dictionary<int, long> SumOwnPursesByFaction(World world)
    {
        var totals = new Dictionary<int, long>();
        foreach (var squad in world.Squads.All)
        {
            if (!squad.OwnPurse) continue;

            totals[squad.Faction] = totals.GetValueOrDefault(squad.Faction) + squad.Money;
        }

        return totals;
    }

    /// <summary>
    /// Computes exact wealth distribution metrics (Gini, median, p90, mean, top-1, top-10%, and fixed histogram) across active factions.
    /// </summary>
    static DistributionStats ComputeDistribution(FactionDailyRow[] factions)
    {
        int n = factions.Length;
        var counts = new int[WealthBuckets.Length];
        if (n == 0) return new DistributionStats(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, HistogramOf(counts));

        long[] sorted = new long[n];
        long total = 0;
        for (int i = 0; i < n; i++)
        {
            long wealth = Math.Max(0, factions[i].EndCats + factions[i].OwnPurseCats);
            sorted[i] = wealth;
            total += wealth;
            for (int b = 0; b < WealthBuckets.Length; b++)
            {
                if (wealth >= WealthBuckets[b].Min && wealth < WealthBuckets[b].Max)
                {
                    counts[b]++;
                    break;
                }
            }
        }

        Array.Sort(sorted);
        long p50 = n % 2 == 1 ? sorted[n / 2] : (sorted[n / 2 - 1] + sorted[n / 2]) / 2;
        long p90 = sorted[Math.Clamp((int)Math.Ceiling(0.9 * n) - 1, 0, n - 1)];
        double gini = 0;
        if (total > 0 && n > 1)
        {
            double weighted = 0;
            for (int i = 0; i < n; i++) weighted += (i + 1.0) * sorted[i];
            gini = Math.Clamp((2.0 * weighted / (n * (double)total)) - ((n + 1.0) / n), 0, 1);
        }

        int top10Count = Math.Max(1, (int)Math.Ceiling(n * 0.1));
        long top10Sum = 0;
        for (int i = n - top10Count; i < n; i++) top10Sum += sorted[i];

        double top1Share = total > 0 ? (double)sorted[n - 1] / total : 0;
        double top10Share = total > 0 ? (double)top10Sum / total : 0;
        return new DistributionStats(n, total, sorted[0], sorted[n - 1], (double)total / n, p50, p90, gini, top1Share, top10Share,
            HistogramOf(counts));
    }

    /// <summary>
    /// Pairs histogram bucket counts with their display labels.
    /// </summary>
    static (string Label, int Count)[] HistogramOf(int[] counts)
    {
        var result = new (string, int)[WealthBuckets.Length];
        for (int i = 0; i < WealthBuckets.Length; i++) result[i] = (WealthBuckets[i].Label, counts[i]);
        return result;
    }

    #endregion

    #region Reports (HTTP and RCON)

    /// <summary>
    /// Handles <c>GET /api/economy?days=7</c> without touching live simulation structures on the HTTP thread.
    /// </summary>
    internal IResult HttpReport(HttpRequest request)
    {
        Volatile.Write(ref _askedAt, Environment.TickCount64);
        int days = 7;
        if (int.TryParse(request.Query["days"], NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
            days = Math.Clamp(parsed, 1, EconomyStore.RetentionDays);

        string json = BuildJson(days);
        return Results.Text(json, "application/json; charset=utf-8");
    }

    /// <summary>
    /// Refresh the frame-thread snapshot for the player GDP subcommand.
    /// </summary>
    internal string ReportGdp(int days, string? faction, bool json)
    {
        if (_activeWorld is { } world) PublishLive(world, _activeData, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

        return GatherReport(days).Gdp.Command(faction, json);
    }

    /// <summary>
    /// Builds the JSON report for RCON <c>economy --json</c> (refreshes the live snapshot on the frame thread first).
    /// </summary>
    internal string ReportJson(int days)
    {
        days = Math.Clamp(days, 1, EconomyStore.RetentionDays);
        if (_activeWorld is { } world) PublishLive(world, _activeData, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        return BuildJson(days);
    }

    /// <summary>
    /// Builds a concise plain-text report for RCON <c>economy</c>.
    /// </summary>
    internal string ReportText(int days)
    {
        days = Math.Clamp(days, 1, EconomyStore.RetentionDays);
        if (_activeWorld is { } world) PublishLive(world, _activeData, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

        var data = GatherReport(days);
        var sb = new StringBuilder();
        sb.AppendLine(FormattableString.Invariant($"Player GDP ({days} UTC days) {data.Gdp.TotalCats:N0} cats"));
        var rec = SumReconciliation(data.Reconciliations, data.Live?.Balances.Circulating ?? 0);
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"economy ({days}d window, {EconomyStore.RetentionDays}d retained): circulating={data.Live?.Balances.Circulating ?? rec.End:N0} cats "
            + $"(active={data.Live?.Balances.ActiveFactions ?? 0:N0}, ownPurse={data.Live?.Balances.OwnPurse ?? 0:N0}, "
            + $"reserved={data.Live?.Balances.ReservedHost ?? 0:N0}, dissolved={data.Live?.Balances.Dissolved ?? 0:N0})"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"flows: inflows={rec.Inflows:N0}, outflows={rec.Outflows:N0}, dissolvedExit={rec.DissolvedExit:N0}, "
            + $"net={rec.Inflows - rec.Outflows - rec.DissolvedExit:N0}, unattributed={rec.Unattributed:N0}, resets={rec.Resets}"));
        if (data.Live is { } live)
        {
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"wealth: factions={live.Distribution.Count}, gini={live.Distribution.Gini:0.000}, "
                + $"median={live.Distribution.P50:N0}, p90={live.Distribution.P90:N0}, top1={live.Distribution.Top1Share * 100:0.0}%"));
        }

        if (data.Channels.Length > 0)
        {
            sb.Append("trade volume: ");
            sb.AppendLine(string.Join(", ", data.Channels.Select(c =>
                string.Create(CultureInfo.InvariantCulture, $"{c.Channel}={c.Cats:N0} ({c.Count} deals, bb={c.BuybackCats:N0})"))));
        }

        sb.Append(string.Create(CultureInfo.InvariantCulture, $"alerts: {data.Alerts.Length} recent"));
        return sb.ToString();
    }

    /// <summary>
    /// Merged persisted + in-flight + pending data for one report window.
    /// </summary>
    sealed record ReportData(int Days, string MinDay, string MaxDay, LiveView? Live, FlowRow[] Flows, ChannelRow[] Channels,
        ItemRow[] Items, ReconciliationRow[] Reconciliations, BalanceSnapshotRow[] Snapshots, EconomyAlertRow[] Alerts, GdpReport Gdp);

    /// <summary>
    /// Reads persisted SQLite totals and merges in-flight + pending deltas atomically with respect to batch commits.
    /// </summary>
    ReportData GatherReport(int days)
    {
        var now = DateTime.UtcNow;
        string maxDay = DayText(now);
        string minDay = now.Date.AddDays(-(days - 1)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        long minSnapMs = new DateTimeOffset(now.AddDays(-days), TimeSpan.Zero).ToUnixTimeMilliseconds();
        long minAlertMs = new DateTimeOffset(now.AddDays(-EconomyStore.RetentionDays), TimeSpan.Zero).ToUnixTimeMilliseconds();

        return _store.ReadConsistent(() =>
        {
            string comparison = DayText(now.Date.AddDays(1 - 2 * days));
            var production = _store.ReadProduction(comparison, maxDay);
            var flows = _store.ReadFlows(minDay, maxDay).ToList();
            var channels = _store.ReadChannels(minDay, maxDay).ToList();
            var items = _store.ReadItems(minDay, maxDay).ToList();
            var recs = _store.ReadReconciliations(minDay, maxDay).ToList();
            var snaps = _store.ReadSnapshots(minSnapMs, limit: 144).ToList();
            var alerts = _store.ReadAlerts(minAlertMs, MaxReportedAlerts).ToList();

            LiveView? live;
            EconomyFlushBatch[] inFlight;
            lock (_stateLock)
            {
                live = _latestLive;
                inFlight = [.. _inFlight];
            }

            foreach (var batch in inFlight)
            {
                if (string.CompareOrdinal(batch.UtcDay, minDay) < 0 || string.CompareOrdinal(batch.UtcDay, maxDay) > 0) continue;

                production.AddRange(batch.Production);
                flows.AddRange(batch.Flows);
                channels.AddRange(batch.Channels);
                items.AddRange(batch.Items);
                if (batch.Reconciliation is { } rec) UpsertRec(recs, rec);
                if (batch.Snapshot is { } snap && snap.UtcMs >= minSnapMs) snaps.Add(snap);
                alerts.AddRange(batch.Alerts);
            }

            if (live is not null && string.CompareOrdinal(live.UtcDay, minDay) >= 0 && string.CompareOrdinal(live.UtcDay, maxDay) <= 0)
            {
                production.AddRange(live.PendingGdp);
                flows.AddRange(live.PendingFlows);
                channels.AddRange(live.PendingChannels);
                items.AddRange(live.PendingItems);
                UpsertRec(recs, live.TodayReconciliation);
                alerts.AddRange(live.PendingAlerts);
            }

            recs.Sort(static (a, b) => string.CompareOrdinal(a.UtcDay, b.UtcDay));
            snaps.Sort(static (a, b) => a.UtcMs.CompareTo(b.UtcMs));
            if (snaps.Count > 144) snaps.RemoveRange(0, snaps.Count - 144);

            alerts.Sort(static (a, b) => b.UtcMs.CompareTo(a.UtcMs));
            if (alerts.Count > MaxReportedAlerts) alerts.RemoveRange(MaxReportedAlerts, alerts.Count - MaxReportedAlerts);

            return new ReportData(days, minDay, maxDay, live, MergeFlows(flows), MergeChannels(channels), MergeItems(items),
                [.. recs], [.. snaps], [.. alerts], GdpReport.Create(now, days, production, live?.Factions ?? []));
        });
    }

    /// <summary>
    /// Replaces an existing day row in <paramref name="recs"/> or appends it.
    /// </summary>
    static void UpsertRec(List<ReconciliationRow> recs, ReconciliationRow next)
    {
        for (int i = 0; i < recs.Count; i++)
        {
            if (recs[i].UtcDay == next.UtcDay)
            {
                recs[i] = next;
                return;
            }
        }

        recs.Add(next);
    }

    /// <summary>
    /// Combines flow rows sharing (flowKind, source).
    /// </summary>
    static FlowRow[] MergeFlows(List<FlowRow> raw)
    {
        var map = new Dictionary<(string, string), FlowRow>();
        foreach (var r in raw)
        {
            var key = (r.FlowKind, r.Source);
            map[key] = map.TryGetValue(key, out var prev)
                ? prev with { Cats = prev.Cats + r.Cats, Count = prev.Count + r.Count, Units = prev.Units + r.Units }
                : r;
        }

        return [.. map.Values.OrderBy(static r => r.FlowKind, StringComparer.Ordinal).ThenByDescending(static r => r.Cats)];
    }

    /// <summary>
    /// Combines channel rows sharing the same mutually exclusive channel key.
    /// </summary>
    static ChannelRow[] MergeChannels(List<ChannelRow> raw)
    {
        var map = new Dictionary<string, ChannelRow>(StringComparer.Ordinal);
        foreach (var r in raw)
        {
            map[r.Channel] = map.TryGetValue(r.Channel, out var prev)
                ? new ChannelRow(r.Channel, prev.Cats + r.Cats, prev.Count + r.Count, prev.Units + r.Units,
                    prev.DeliveredUnits + r.DeliveredUnits, prev.BuybackCats + r.BuybackCats, prev.BuybackUnits + r.BuybackUnits)
                : r;
        }

        return [.. map.Values.OrderBy(static r => r.Channel, StringComparer.Ordinal)];
    }

    /// <summary>
    /// Combines item rows sharing the same item record id.
    /// </summary>
    static ItemRow[] MergeItems(List<ItemRow> raw)
    {
        var map = new Dictionary<string, ItemRow>(StringComparer.Ordinal);
        foreach (var r in raw)
        {
            map[r.Record] = map.TryGetValue(r.Record, out var prev)
                ? new ItemRow(r.Record, r.Name,
                    prev.SellCats + r.SellCats, prev.SellUnits + r.SellUnits, prev.SellDeals + r.SellDeals,
                    prev.NpcSellCats + r.NpcSellCats, prev.PlayerSellCats + r.PlayerSellCats,
                    prev.BuyCats + r.BuyCats, prev.BuyUnits + r.BuyUnits, prev.BuyDeals + r.BuyDeals,
                    prev.BuybackSellRevCats + r.BuybackSellRevCats, prev.BuybackSellRevUnits + r.BuybackSellRevUnits,
                    prev.BuybackBuyRevCats + r.BuybackBuyRevCats, prev.BuybackBuyRevUnits + r.BuybackBuyRevUnits)
                : r;
        }

        return [.. map.Values];
    }

    /// <summary>
    /// Sums reconciliation rows over the selected window.
    /// </summary>
    static (long Start, long End, long Inflows, long Outflows, long DissolvedExit, long Unattributed, long Resets)
        SumReconciliation(ReconciliationRow[] recs, long fallbackEnd)
    {
        if (recs.Length == 0) return (fallbackEnd, fallbackEnd, 0, 0, 0, 0, 0);

        long inflows = 0, outflows = 0, diss = 0, unattr = 0, resets = 0;
        foreach (var r in recs)
        {
            inflows += r.InflowsCats;
            outflows += r.OutflowsCats;
            diss += r.DissolvedExitCats;
            unattr += r.UnattributedCats;
            resets += r.BaselineResets;
        }

        return (recs[0].StartCats, recs[^1].EndCats, inflows, outflows, diss, unattr, resets);
    }

    /// <summary>
    /// Serializes a full economy report as JSON matching <c>economy --json</c> and <c>GET /api/economy</c>.
    /// </summary>
    string BuildJson(int days)
    {
        var data = GatherReport(days);
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteNumber("retentionDays", EconomyStore.RetentionDays);
            w.WriteNumber("windowDays", data.Days);
            w.WriteString("minDay", data.MinDay);
            w.WriteString("maxDay", data.MaxDay);
            w.WriteNumber("generatedUtcMs", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            WriteCirculatingAndReconciliation(w, data);
            WriteFlowsAndChannels(w, data);
            WriteWealthAndFactions(w, data.Live);
            w.WritePropertyName("gdp");
            JsonSerializer.Serialize(w, data.Gdp, JsonSerializerOptions.Web);
            WriteItems(w, data.Items);
            WriteDailyAndSnapshots(w, data.Reconciliations, data.Snapshots);
            WriteAlerts(w, data.Alerts);
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>
    /// Writes circulating balances and reconciliation equation totals.
    /// </summary>
    static void WriteCirculatingAndReconciliation(Utf8JsonWriter w, ReportData data)
    {
        var rec = SumReconciliation(data.Reconciliations, data.Live?.Balances.Circulating ?? 0);
        long expected = rec.Inflows - rec.Outflows - rec.DissolvedExit;

        w.WriteStartObject("circulating");
        if (data.Live is { } live)
        {
            w.WriteNumber("total", live.Balances.Circulating);
            w.WriteNumber("activeFactions", live.Balances.ActiveFactions);
            w.WriteNumber("ownPurse", live.Balances.OwnPurse);
            w.WriteNumber("reservedHost", live.Balances.ReservedHost);
            w.WriteNumber("dissolved", live.Balances.Dissolved);
            w.WriteNumber("activeFactionCount", live.Balances.ActiveFactionCount);
            w.WriteNumber("tick", live.Tick);
            w.WriteNumber("gameHours", Math.Round(live.GameHours, 2));
        }
        else
        {
            w.WriteNumber("total", rec.End);
            w.WriteNumber("activeFactions", 0);
            w.WriteNumber("ownPurse", 0);
            w.WriteNumber("reservedHost", 0);
            w.WriteNumber("dissolved", 0);
            w.WriteNumber("activeFactionCount", 0);
            w.WriteNumber("tick", 0);
            w.WriteNumber("gameHours", 0);
        }
        w.WriteEndObject();

        w.WriteStartObject("reconciliation");
        w.WriteString("definition", ReconciliationDefinition);
        w.WriteNumber("startCats", rec.Start);
        w.WriteNumber("endCats", rec.End);
        w.WriteNumber("inflowsCats", rec.Inflows);
        w.WriteNumber("outflowsCats", rec.Outflows);
        w.WriteNumber("dissolvedExitCats", rec.DissolvedExit);
        w.WriteNumber("expectedNetCats", expected);
        w.WriteNumber("actualNetCats", rec.End - rec.Start);
        w.WriteNumber("unattributedCats", rec.Unattributed);
        w.WriteNumber("baselineResets", rec.Resets);
        w.WriteEndObject();
    }

    /// <summary>
    /// Writes flow breakdown by source and mutually exclusive trading channel volumes.
    /// </summary>
    static void WriteFlowsAndChannels(Utf8JsonWriter w, ReportData data)
    {
        w.WriteStartArray("flows");
        foreach (var f in data.Flows)
        {
            w.WriteStartObject();
            w.WriteString("flowKind", f.FlowKind);
            w.WriteString("source", f.Source);
            w.WriteNumber("cats", f.Cats);
            w.WriteNumber("count", f.Count);
            w.WriteNumber("units", f.Units);
            w.WriteEndObject();
        }
        w.WriteEndArray();

        w.WriteStartArray("tradeChannels");
        foreach (var c in data.Channels)
        {
            w.WriteStartObject();
            w.WriteString("channel", c.Channel);
            w.WriteNumber("cats", c.Cats);
            w.WriteNumber("count", c.Count);
            w.WriteNumber("units", c.Units);
            w.WriteNumber("deliveredUnits", c.DeliveredUnits);
            w.WriteNumber("consumedUnits", Math.Max(0, c.Units - c.DeliveredUnits));
            w.WriteNumber("buybackCats", c.BuybackCats);
            w.WriteNumber("buybackUnits", c.BuybackUnits);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    /// <summary>
    /// Writes wealth distribution stats, histogram, and richest active factions.
    /// </summary>
    static void WriteWealthAndFactions(Utf8JsonWriter w, LiveView? live)
    {
        w.WriteStartObject("wealthDistribution");
        if (live is { } lv)
        {
            var d = lv.Distribution;
            w.WriteNumber("count", d.Count);
            w.WriteNumber("total", d.Total);
            w.WriteNumber("min", d.Min);
            w.WriteNumber("max", d.Max);
            w.WriteNumber("mean", Math.Round(d.Mean, 1));
            w.WriteNumber("p50", d.P50);
            w.WriteNumber("p90", d.P90);
            w.WriteNumber("gini", Math.Round(d.Gini, 4));
            w.WriteNumber("top1Share", Math.Round(d.Top1Share, 4));
            w.WriteNumber("top10Share", Math.Round(d.Top10Share, 4));
            w.WriteStartArray("histogram");
            foreach (var (label, count) in d.Histogram)
            {
                w.WriteStartObject();
                w.WriteString("label", label);
                w.WriteNumber("count", count);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        else
        {
            w.WriteNumber("count", 0);
            w.WriteNumber("total", 0);
            w.WriteStartArray("histogram");
            w.WriteEndArray();
        }
        w.WriteEndObject();

        w.WriteStartObject("factions");
        int totalFactions = live?.TotalFactions ?? 0;
        w.WriteNumber("totalCount", totalFactions);
        w.WriteStartArray("items");
        if (live is { } view)
        {
            long sumTotal = view.Distribution.Total;
            int limit = Math.Min(view.Factions.Length, MaxReportedFactions);
            for (int i = 0; i < limit; i++)
            {
                var f = view.Factions[i];
                long wealth = f.EndCats + f.OwnPurseCats;
                double share = sumTotal > 0 ? (double)wealth / sumTotal : 0;
                w.WriteStartObject();
                w.WriteString("id", f.FactionId);
                w.WriteString("name", f.FactionName);
                w.WriteNumber("money", f.EndCats);
                w.WriteNumber("ownPurse", f.OwnPurseCats);
                w.WriteNumber("totalWealth", wealth);
                w.WriteNumber("share", Math.Round(share, 4));
                w.WriteNumber("inflowsToday", f.InflowCats);
                w.WriteNumber("outflowsToday", f.OutflowCats);
                w.WriteNumber("transferInToday", f.TransferInCats);
                w.WriteNumber("transferOutToday", f.TransferOutCats);
                w.WriteNumber("tradeDealsToday", f.TradeDeals);
                w.WriteNumber("characters", f.Characters);
                w.WriteNumber("online", f.Online);
                w.WriteEndObject();
            }
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }

    /// <summary>
    /// Writes item cashflow rankings with the honest definition and buyback reversals separated.
    /// </summary>
    static void WriteItems(Utf8JsonWriter w, ItemRow[] items)
    {
        w.WriteStartObject("topItems");
        w.WriteString("definition", ItemProfitDefinition);
        var ranked = items
            .Select(static i =>
            {
                long netSellCats = Math.Max(0, i.SellCats - i.BuybackSellRevCats);
                long netSellUnits = Math.Max(0, i.SellUnits - i.BuybackSellRevUnits);
                long netBuyCats = Math.Max(0, i.BuyCats - i.BuybackBuyRevCats);
                long netBuyUnits = Math.Max(0, i.BuyUnits - i.BuybackBuyRevUnits);
                long netCash = netSellCats - netBuyCats;
                double avgSell = netSellUnits > 0 ? (double)netSellCats / netSellUnits : 0;
                double avgBuy = netBuyUnits > 0 ? (double)netBuyCats / netBuyUnits : 0;
                return (Item: i, netSellCats, netSellUnits, netBuyCats, netBuyUnits, netCash, avgSell, avgBuy);
            })
            .OrderByDescending(static x => x.netCash)
            .ThenByDescending(static x => x.netSellCats)
            .Take(MaxReportedItems);

        w.WriteStartArray("items");
        foreach (var x in ranked)
        {
            w.WriteStartObject();
            w.WriteString("record", x.Item.Record);
            w.WriteString("name", x.Item.Name);
            w.WriteNumber("netCashflowCats", x.netCash);
            w.WriteNumber("sellRevenueCats", x.netSellCats);
            w.WriteNumber("sellUnits", x.netSellUnits);
            w.WriteNumber("npcSellCats", x.Item.NpcSellCats);
            w.WriteNumber("playerSellCats", x.Item.PlayerSellCats);
            w.WriteNumber("buySpendCats", x.netBuyCats);
            w.WriteNumber("buyUnits", x.netBuyUnits);
            w.WriteNumber("buybackReversalCats", x.Item.BuybackSellRevCats + x.Item.BuybackBuyRevCats);
            w.WriteNumber("avgSellPrice", Math.Round(x.avgSell, 1));
            w.WriteNumber("avgBuyPrice", Math.Round(x.avgBuy, 1));
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }

    /// <summary>
    /// Writes the daily reconciliation/flow series and recent balance trend snapshots.
    /// </summary>
    static void WriteDailyAndSnapshots(Utf8JsonWriter w, ReconciliationRow[] recs, BalanceSnapshotRow[] snaps)
    {
        w.WriteStartArray("daily");
        foreach (var r in recs)
        {
            w.WriteStartObject();
            w.WriteString("day", r.UtcDay);
            w.WriteNumber("startCats", r.StartCats);
            w.WriteNumber("endCats", r.EndCats);
            w.WriteNumber("inflowsCats", r.InflowsCats);
            w.WriteNumber("outflowsCats", r.OutflowsCats);
            w.WriteNumber("dissolvedExitCats", r.DissolvedExitCats);
            w.WriteNumber("unattributedCats", r.UnattributedCats);
            w.WriteNumber("baselineResets", r.BaselineResets);
            w.WriteEndObject();
        }
        w.WriteEndArray();

        w.WriteStartArray("snapshots");
        foreach (var s in snaps)
        {
            w.WriteStartObject();
            w.WriteNumber("utcMs", s.UtcMs);
            w.WriteString("day", s.UtcDay);
            w.WriteNumber("circulatingCats", s.CirculatingCats);
            w.WriteNumber("activeFactionCats", s.ActiveFactionCats);
            w.WriteNumber("ownPurseCats", s.OwnPurseCats);
            w.WriteNumber("gini", s.Gini);
            w.WriteNumber("activeFactions", s.ActiveFactions);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    /// <summary>
    /// Writes recent unusual wealth growth alerts and the active detection thresholds.
    /// </summary>
    static void WriteAlerts(Utf8JsonWriter w, EconomyAlertRow[] alerts)
    {
        w.WriteStartObject("alerts");
        w.WriteStartObject("thresholds");
        w.WriteNumber("windowMinutes", AlertWindowMs / 60_000);
        w.WriteNumber("absJumpCats", AlertAbsJumpCats);
        w.WriteNumber("relMinCats", AlertRelMinCats);
        w.WriteNumber("relRatio", AlertRelRatio);
        w.WriteNumber("fromZeroCats", AlertFromZeroCats);
        w.WriteNumber("cooldownMinutes", AlertCooldownMs / 60_000);
        w.WriteEndObject();

        w.WriteStartArray("items");
        foreach (var a in alerts)
        {
            w.WriteStartObject();
            w.WriteNumber("utcMs", a.UtcMs);
            w.WriteString("day", a.UtcDay);
            w.WriteString("factionId", a.FactionId);
            w.WriteString("factionName", a.FactionName);
            w.WriteString("kind", a.Kind);
            w.WriteNumber("deltaCats", a.DeltaCats);
            w.WriteNumber("startCats", a.StartCats);
            w.WriteNumber("endCats", a.EndCats);
            w.WriteNumber("growthRatio", a.GrowthRatio);
            w.WriteString("topSource", a.TopSource);
            w.WriteNumber("inflowsCats", a.InflowsCats);
            w.WriteNumber("outflowsCats", a.OutflowsCats);
            w.WriteNumber("netTransfersCats", a.NetTransfersCats);
            w.WriteString("detail", a.Detail);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Stable UTC calendar day key (<c>yyyy-MM-dd</c>).
    /// </summary>
    static string DayText(DateTime utc) => utc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>
    /// Resolves a player faction's stable record id.
    /// </summary>
    string FactionIdOf(PlayerFaction faction) =>
        _activeData is { } data ? data.FactionRecord(faction.Index).Id : $"faction_{faction.Index}";

    /// <summary>
    /// Resolves a player faction's shown label.
    /// </summary>
    string FactionNameOf(PlayerFaction faction) =>
        _activeData is { } data ? ClanMembership.FactionLabel(data, faction) : faction.FactionName ?? FactionIdOf(faction);

    /// <summary>
    /// Resolves and caches an item record's display name (bounded cache size).
    /// </summary>
    string ItemNameOf(string record)
    {
        if (_itemNames.TryGetValue(record, out string? cached)) return cached;

        string name = _activeData?.Db.Find(record) is { Name.Length: > 0 } found ? found.Name : record;
        if (_itemNames.Count < MaxCachedNames) _itemNames[record] = name;
        return name;
    }

    #endregion
}
