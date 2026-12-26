using System.Diagnostics;
using Meitou.Data;
using Meitou.Simulation;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Trading;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// Local echo of dialogue and trade opening and closing on a replica (docs/replication.md "Responsiveness"): opening a conversation
/// (<see cref="TalkOrder"/>) or a trade (<see cref="OpenTrade"/>) when already in talk range shows the window on the next render frame until the
/// server's fast-tracked <see cref="ConversationView"/> or <see cref="TradeView"/> arrives, and closing a conversation
/// (<see cref="EndConversation"/>) or character trade (<see cref="CloseCharacterTrade"/>) hides it immediately.
/// </summary>
sealed class InteractionEcho
{
    #region Pending

    /// <summary>
    /// Extra tick margin for <see cref="TalkOrder"/> and <see cref="OpenTrade"/> openings, which enqueue order 12 on one server tick and arrive on
    /// the next (<see cref="PlayerTalks"/>). Valid openings yield immediately once the server's real view arrives.
    /// </summary>
    const int OpenAckMargin = 3;

    /// <summary>
    /// Default shop stock grid width and height used for a predicted trade opening with a trader not yet seen in this session.
    /// </summary>
    const int DefaultStockSize = 10;

    /// <summary>
    /// Predicted open or closed conversation override.
    /// </summary>
    sealed record ConversationOverride(ConversationView? Conversation, bool IsOpenPrediction, uint Ping, long SentAt);

    /// <summary>
    /// Predicted trade opening override (trade closing is echoed by <see cref="InventoryEcho"/>).
    /// </summary>
    sealed record TradeOpenOverride(TradeView Trade, uint Ping, long SentAt);

    /// <summary>
    /// Predicted <see cref="CloseCharacterTrade"/> override.
    /// </summary>
    sealed record CharacterTradeCloseOverride(uint Ping, long SentAt);

    /// <summary>
    /// Pending conversation open or close override, if any.
    /// </summary>
    ConversationOverride? _conversation;

    /// <summary>
    /// Pending trade opening override, if any.
    /// </summary>
    TradeOpenOverride? _tradeOpen;

    /// <summary>
    /// Pending character trade close override, if any.
    /// </summary>
    CharacterTradeCloseOverride? _characterTradeClosed;

    /// <summary>
    /// Optional game database accessor used to skip predicting <see cref="TalkOrder"/> for characters marked <c>dumb</c>.
    /// </summary>
    public Func<GameDatabase?>? Database { get; set; }

    /// <summary>
    /// Whether any dialogue or trade interaction override is active.
    /// </summary>
    public bool Active => _conversation is not null || _tradeOpen is not null || _characterTradeClosed is not null;

    /// <summary>
    /// Whether <paramref name="command"/> is a dialogue or trade open/close command this echo handles.
    /// </summary>
    public static bool Echoes(SimCommand command) => command is TalkOrder
        or EndConversation
        or OpenTrade
        or CloseTrade
        or CloseCharacterTrade;

    /// <summary>
    /// Records the local prediction for <paramref name="command"/> against <paramref name="shown"/> and <paramref name="details"/>.
    /// Returns whether the shown state changed.
    /// </summary>
    public bool Add(SimCommand command, uint ping, WorldSnapshot shown, SeatDetailMemory details)
    {
        long now = Stopwatch.GetTimestamp();
        return command switch
        {
            TalkOrder talk => ApplyTalk(talk, ping, now, shown),
            EndConversation => ApplyEndConversation(ping, now, shown),
            OpenTrade trade => ApplyOpenTrade(trade, ping, now, shown, details),
            CloseTrade => ClearTradeOpen(),
            CloseCharacterTrade => ApplyCloseCharacterTrade(ping, now, shown),
            _ => false,
        };
    }

    /// <summary>
    /// Drops settled overrides against the newest arrived snapshot <paramref name="newest"/> and <paramref name="fastTick"/>.
    /// Predicted openings yield immediately as soon as the server's real view arrives.
    /// </summary>
    public bool Settle(long fastTick, WorldSnapshot newest, ReplicaPings pings, double timeoutSeconds)
    {
        bool changed = false;

        if (_conversation is { } conv)
        {
            bool done = conv.IsOpenPrediction
                ? newest.Conversation is not null || SeatEcho.Applied(conv.Ping, conv.SentAt, fastTick, pings, timeoutSeconds, OpenAckMargin)
                : SeatEcho.Applied(conv.Ping, conv.SentAt, fastTick, pings, timeoutSeconds);
            if (done)
            {
                _conversation = null;
                changed = true;
            }
        }

        if (_tradeOpen is { } trade)
        {
            bool arrived = newest.Trade is { } live && live.Trader == trade.Trade.Trader;
            bool diverted = newest.Conversation is not null;
            if (arrived || diverted || SeatEcho.Applied(trade.Ping, trade.SentAt, fastTick, pings, timeoutSeconds, OpenAckMargin))
            {
                _tradeOpen = null;
                changed = true;
            }
        }

        if (_characterTradeClosed is { } closed && SeatEcho.Applied(closed.Ping, closed.SentAt, fastTick, pings, timeoutSeconds))
        {
            _characterTradeClosed = null;
            changed = true;
        }

        return changed;
    }

    /// <summary>
    /// Clears all pending dialogue and trade overrides (new world or resync).
    /// </summary>
    public void Clear()
    {
        _conversation = null;
        _tradeOpen = null;
        _characterTradeClosed = null;
    }

    /// <summary>
    /// Conservative client-side talk-range test matching <see cref="DialogueSystem.InTalkRange"/> without target radius (so a client hit is always
    /// within the server's reach unless the target moves away in flight).
    /// </summary>
    internal static bool InTalkRange(System.Numerics.Vector3 talkerPos, bool talkerStopped, System.Numerics.Vector3 targetPos)
    {
        float reach = talkerStopped ? DialogueSystem.TalkReach * 2 : DialogueSystem.TalkReach;
        float dx = talkerPos.X - targetPos.X;
        float dz = talkerPos.Z - targetPos.Z;
        return dx * dx + dz * dz < reach * reach
            && MathF.Abs(talkerPos.Y - targetPos.Y) < DialogueSystem.TalkHeight;
    }

    #endregion

    #region Showing

    /// <summary>
    /// Patches <paramref name="snapshot"/> with any pending dialogue or trade open/close overrides. Predicted openings never overwrite a real view
    /// that has already arrived from the server.
    /// </summary>
    public WorldSnapshot Apply(WorldSnapshot snapshot)
    {
        if (!Active) return snapshot;

        var conversation = snapshot.Conversation;
        if (_conversation is { } conv)
        {
            if (conv.IsOpenPrediction)
            {
                if (conversation is null) conversation = conv.Conversation;
            }
            else
            {
                conversation = null;
            }
        }

        var trade = snapshot.Trade;
        if (_tradeOpen is { } open && conversation is null && (trade is null || trade.Trader != open.Trade.Trader))
            trade = open.Trade;

        var characterTrade = _characterTradeClosed is not null ? null : snapshot.CharacterTrade;

        if (ReferenceEquals(conversation, snapshot.Conversation)
            && ReferenceEquals(trade, snapshot.Trade)
            && ReferenceEquals(characterTrade, snapshot.CharacterTrade))
        {
            return snapshot;
        }

        return snapshot with
        {
            Conversation = conversation,
            Trade = trade,
            CharacterTrade = characterTrade,
        };
    }

    #endregion

    #region Commands

    /// <summary>
    /// Predicts opening a conversation immediately when <paramref name="order"/> is unqueued, no conversation is open, and the talker is already in
    /// talk range of a talkable NPC.
    /// </summary>
    bool ApplyTalk(TalkOrder order, uint ping, long now, WorldSnapshot shown)
    {
        if (order.Queued || shown.Conversation is not null) return false;

        var talker = FindCharacter(shown, order.Talker);
        var target = FindCharacter(shown, order.Target);
        if (talker is null || target is null) return false;
        if (!talker.IsPlayer || talker.Faction != shown.Viewer.Faction || talker.Down) return false;
        if (target.IsPlayer || target.Down || (!target.CanTalk && !target.WantsToTalk)) return false;
        if (Database?.Invoke()?.Find(talker.RecordId)?.GetBool("dumb") == true) return false;
        if (!InTalkRange(talker.Position, talker.Path.Count == 0, target.Position)) return false;

        var view = new ConversationView(target.Id, talker.Id, target.Id, target.Name, talker.Name, "", [], [], shown.Viewer.Money)
        {
            PlayerStarted = true,
        };
        _conversation = new ConversationOverride(view, IsOpenPrediction: true, ping, now);
        return true;
    }

    /// <summary>
    /// Predicts closing the currently shown conversation immediately.
    /// </summary>
    bool ApplyEndConversation(uint ping, long now, WorldSnapshot shown)
    {
        if (shown.Conversation is null && _conversation is null) return false;

        _conversation = new ConversationOverride(null, IsOpenPrediction: false, ping, now);
        return true;
    }

    /// <summary>
    /// Predicts opening a trade window immediately when <paramref name="order"/> is unqueued and the customer is already in talk range of a
    /// non-hostile trader. Uses cached grid dimensions from <paramref name="details"/> when available and leaves stock empty until the server's
    /// authoritative <see cref="TradeView"/> arrives.
    /// </summary>
    bool ApplyOpenTrade(OpenTrade order, uint ping, long now, WorldSnapshot shown, SeatDetailMemory details)
    {
        if (order.Queued) return false;

        var customer = FindCharacter(shown, order.Customer);
        var trader = FindCharacter(shown, order.Trader);
        if (customer is null || trader is null) return false;
        if (!customer.IsPlayer || customer.Faction != shown.Viewer.Faction || customer.Down) return false;
        if (trader.Down || !trader.IsTrader || trader.HostileToPlayer || trader.FightsPlayer) return false;
        if (trader.IsPlayer && trader.SquadId == customer.SquadId) return false;
        if (!trader.IsPlayer && !trader.TradesWithoutTalk && !trader.CanTalkAsCustomer && !trader.CanTalk) return false;
        if (!InTalkRange(customer.Position, customer.Path.Count == 0, trader.Position)) return false;

        var cached = details.TradeOf(trader.Id);
        var view = new TradeView(
            customer.Id,
            trader.Id,
            trader.Name,
            cached?.ShopMoney ?? 0,
            shown.Viewer.Money,
            cached?.StockWidth ?? DefaultStockSize,
            cached?.StockHeight ?? DefaultStockSize,
            [],
            [],
            cached?.BuysStolen ?? false,
            cached?.BuysIllegal ?? false)
        {
            HoldsCustomer = true,
            RestockHours = cached?.RestockHours,
        };
        _tradeOpen = new TradeOpenOverride(view, ping, now);
        return true;
    }

    /// <summary>
    /// Drops any pending trade-open prediction when the player closes the trade window before the server responds.
    /// </summary>
    bool ClearTradeOpen()
    {
        if (_tradeOpen is null) return false;

        _tradeOpen = null;
        return true;
    }

    /// <summary>
    /// Predicts closing the character trading window immediately.
    /// </summary>
    bool ApplyCloseCharacterTrade(uint ping, long now, WorldSnapshot shown)
    {
        if (shown.CharacterTrade is null) return false;

        _characterTradeClosed = new CharacterTradeCloseOverride(ping, now);
        return true;
    }

    /// <summary>
    /// Finds character <paramref name="id"/> in <paramref name="snapshot"/>, or null.
    /// </summary>
    static CharacterSnapshot? FindCharacter(WorldSnapshot snapshot, CharacterId id)
    {
        for (int i = 0; i < snapshot.Characters.Count; i++)
            if (snapshot.Characters[i].Id == id) return snapshot.Characters[i];

        return null;
    }

    #endregion
}
