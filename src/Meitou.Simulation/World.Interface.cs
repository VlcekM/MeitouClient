using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;

namespace Meitou.Simulation;

/// <summary>
/// The world's interface steps between ticks: the paused commands, the system lookup and the held item.
/// </summary>
public sealed partial class World
{
    /// <summary>
    /// The first system of each type (see <see cref="SystemOf"/>).
    /// </summary>
    readonly System.Collections.Concurrent.ConcurrentDictionary<Type, object?> _systemsByType = new();

    /// <summary>
    /// The character under the pointer when the last snapshot was published (<see cref="PlayerState.Pointed"/>).
    /// </summary>
    CharacterId _publishedPointed;

    /// <summary>
    /// <see cref="PlayerState.HighlightCentre"/> when the last snapshot was published.
    /// </summary>
    System.Numerics.Vector3? _publishedHighlight;

    /// <summary>
    /// <see cref="PlayerState.AllSelectedGrids"/> when the last snapshot was published.
    /// </summary>
    bool _publishedAllGrids;

    /// <summary>
    /// <see cref="World.ClockMode"/> when the last snapshot was published.
    /// </summary>
    Session.ClockMode? _publishedClockMode;

    /// <summary>
    /// The camera focus zone (<see cref="Production.ProductionSystem.FocusZone"/>) when the last snapshot was published.
    /// </summary>
    Data.World.ZoneCoordinate? _publishedFocusZone;

    /// <summary>
    /// The shown machines the last machine views were made for (<see cref="PlayerState.ShownMachines"/>; null: none made yet).
    /// </summary>
    IReadOnlyList<string>? _publishedShownMachines;

    /// <summary>
    /// Whether any remote seat's interest (shown machines, pointed character, highlight, selected grids) changed since the last paused publish.
    /// </summary>
    bool _seatInterestChanged;

    /// <summary>
    /// The machines' views of the last publish with no storage shown (a server's world only; <see cref="NeutralMachines"/>).
    /// </summary>
    IReadOnlyList<Production.MachineSnapshot>? _publicMachines;

    /// <summary>
    /// What the last publish hands out for replication (<see cref="PublishedParts"/>; null: not made yet for this publish).
    /// </summary>
    Replication.ReplicationParts? _publishedParts;

    /// <summary>
    /// What marks the shown storages' items stolen for their owner (made at the first machine views).
    /// </summary>
    Production.StorageHolders? _storageHolders;

    /// <summary>
    /// True while handling interface, operator or held commands between ticks. Systems that also run per-tick work in Inputs must skip it here.
    /// </summary>
    public bool ApplyingPausedInputs { get; private set; }

    /// <summary>
    /// The batch of faction views being made for a send, which the views' makers share their common part in
    /// (<see cref="Publishing.FactionViewBatch"/>).
    /// </summary>
    internal Publishing.FactionViewBatch ViewBatch { get; } = new();

    /// <summary>
    /// The market's settlement listings as last made and as last handed to each faction (<see cref="Trading.MarketListingCache"/>).
    /// </summary>
    internal Trading.MarketListingCache MarketViews { get; } = new();

    /// <summary>
    /// Each human faction's remote property ledger as last made (<see cref="Construction.FactionPropertyCache"/>).
    /// </summary>
    internal Construction.FactionPropertyCache PropertyViews { get; } = new();

    /// <summary>
    /// What the faction parts of one publish keep for the next (<see cref="Replication.FactionPartCache"/>).
    /// </summary>
    internal Replication.FactionPartCache FactionParts { get; } = new();

    /// <summary>
    /// Reusable grouping of the seats requesting each character during replication.
    /// </summary>
    internal Replication.SeatFillIndex SeatFills { get; } = new();

    /// <summary>
    /// Applies the interface's commands between ticks while paused, without advancing time or running simulation phases:
    /// selection, order toggles, job lists, crafting and research queues, squads, inventory, open-shop transactions, shop counters and barter,
    /// building and town settings, the terrain and map patches (<see cref="Ground.SetTerrainPatch"/>, <see cref="Ground.SetMapPatch"/>), the script mods' changes
    /// (<see cref="Scripting.ScriptCommand"/>), the Stop order and every order (<see cref="OrderCommand"/>: each goes into
    /// its characters' queues through the one order path, <see cref="PlayerOrders.Give"/>, and sets their tasks; nobody moves or fights until
    /// the next tick), the commands marked <see cref="IPausedCommand"/> while a system takes them (<see cref="IPausedCommandHandler"/>), and the host's
    /// session commands (a seat joining, the mode, a treaty), so a paused server seats a player who joins.
    /// </summary>
    public void ApplyPausedInterfaceCommands()
    {
        if (Characters.Phase != TablePhase.Outside)
            throw new InvalidOperationException("interface commands require a tick boundary");

        bool modCommands = SystemOf<IPausedCommandHandler>() is not null;
        var due = Commands.TakeDue(Tick, c => (modCommands && c is IPausedCommand) || IsInterfaceCommand(c) || Population.SessionCommands.Is(c));
        due = Simulation.Player.OrderGiver.SkipGettingUp(this, due);
        if (due.Count == 0)
        {
            // The pointer moved onto another character, the Highlight key went down, up or the focus moved, the selection's grids are wanted or no longer, or a machine window opened or closed:
            // publish again, as what its menu offers with a chance (stealth KO, kidnap) is published only for the character pointed at, selected or
            // inspected (#878), and a storage's items only for a shown machine.
            StateObservers.Loaded?.TellPending(this);
            bool clockChanged = !ReferenceEquals(ClockMode, _publishedClockMode) || RuleViews.VotesChanged();
            bool focusChanged = _production?.FocusZone(this) != _publishedFocusZone;
            bool seat0Changed = !PublicOnlyPublish && (Player.Pointed != _publishedPointed
                || Player.HighlightCentre != _publishedHighlight
                || Player.AllSelectedGrids != _publishedAllGrids
                || !ReferenceEquals(Player.ShownMachines, _publishedShownMachines));
            if (seat0Changed || clockChanged || focusChanged || _seatInterestChanged)
            {
                PublishPaused();
            }
            return;
        }

        ApplyInputsNow(due);
    }

    /// <summary>
    /// Applies a server operator's commands (RCON and the web console: the cheats, spawns, buildings, clan restarts) at once between ticks, paused
    /// or not, as the paused step applies the interface's (<see cref="ApplyPausedInterfaceCommands"/>), without advancing time; each command's
    /// <see cref="SimCommand.Seat"/> says whose it is. The population takes the session commands and the debug spawns of them.
    /// </summary>
    internal void ApplyOperatorCommands(IReadOnlyList<SimCommand> commands)
    {
        if (Characters.Phase != TablePhase.Outside)
            throw new InvalidOperationException("operator commands require a tick boundary");

        ApplyInputsNow(commands);
    }

    /// <summary>
    /// The paused step's work on <paramref name="due"/>: the inputs phase without a tick, the order queues' replans, the tick-end bookkeeping and a
    /// publish.
    /// </summary>
    void ApplyInputsNow(IReadOnlyList<SimCommand> due)
    {
        Characters.BeginTick();
        Characters.Phase = TablePhase.Inputs;
        try
        {
            due = TakenOrders(due);
            TakeTerrain(due);
            RunPausedInputs(due);
            Decisions.Run(this, paused: true);   // addOrder replans at once: the order queues' fronts
            Players.Exchange.SyncDeals(this);    // goods moved between ticks take back a barter's approvals too
        }
        finally
        {
            Characters.Phase = TablePhase.Outside;
            Characters.EndTick();
        }

        StateObservers.Loaded?.TellPending(this);
        Events.EndTick(this);
        ActionLog?.Observe(this);
        foreach (var trade in _systems.OfType<Trading.TradeSystem>()) trade.RefreshView(this);
        foreach (var talk in _systems.OfType<Dialogue.DialogueSystem>()) talk.RefreshView(this);
        _production?.RefreshPanels(this);
        PublishPaused();
    }

    /// <summary>
    /// Applies the due character edits, creation confirmations and restarts of held seats (<see cref="OfflineProtection.Held(World, Player.PlayerSeat)"/>)
    /// before a tick, as the paused step applies them: the tick suspends the held faction, whose characters then resolve to no one, so creation and
    /// restarts before it could not find them.
    /// </summary>
    void ApplyHeldCommands()
    {
        if (!Players.Seats.Any(s => OfflineProtection.Held(this, s))) return;

        var due = Commands.TakeDue(Tick, IsHeldCommand);
        if (due.Count == 0) return;

        Characters.BeginTick();
        Characters.Phase = TablePhase.Inputs;
        try
        {
            RunPausedInputs(due);
        }
        finally
        {
            Characters.Phase = TablePhase.Outside;
            Characters.EndTick();
        }
    }

    /// <summary>
    /// Lets go of whoever the mods held whose systems stopped (<see cref="Carriers.StoppedModHolds"/>): at the tick boundary, while offline
    /// players' characters are not suspended.
    /// </summary>
    void LetGoOfStoppedMods()
    {
        ModFaults.Settle();
        if (!ModFaults.TakeStopped(out string mod)) return;

        Characters.BeginTick();
        Characters.Phase = TablePhase.Inputs;
        try
        {
            do Carriers.StoppedModHolds.LetGo(this, mod);
            while (ModFaults.TakeStopped(out mod));
        }
        finally
        {
            Characters.Phase = TablePhase.Outside;
            Characters.EndTick();
        }
    }

    /// <summary>
    /// Whether <paramref name="c"/> is a character edit, creation confirmation or restart of a held seat (<see cref="ApplyHeldCommands"/>).
    /// </summary>
    bool IsHeldCommand(SimCommand c) =>
        c is Editing.EditCharacter or Editing.FinishCreation or RestartClanCommand && Players.SeatOf(c) is { } seat && OfflineProtection.Held(this, seat);

    /// <summary>
    /// Runs an immediate operator mutation (such as RCON unstuck) safely at a tick boundary and republishes the snapshot.
    /// </summary>
    internal void RunOperatorStep(Action action)
    {
        if (Characters.Phase != TablePhase.Outside)
            throw new InvalidOperationException("operator steps require a tick boundary");

        Characters.BeginTick();
        Characters.Phase = TablePhase.Inputs;
        try
        {
            action();
        }
        finally
        {
            Characters.Phase = TablePhase.Outside;
            Characters.EndTick();
        }

        PublishPaused();
    }

    /// <summary>
    /// The game's own interface commands the paused step applies (<see cref="ApplyPausedInterfaceCommands"/>).
    /// </summary>
    static bool IsInterfaceCommand(SimCommand c) =>
        c is OrderCommand or StopCommand or UnstuckCommand or SelectCommand or SetTimeScale or OrdersCommand or RunSpeedCommand
            or StandUpCommand or ManoeuvreCommand or SquadCommand or SquadAiCommand
            or SquadFormationCommand or HaulReachCommand or RenameFactionCommand or SetFactionTagCommand or SetFactionColourCommand or ChristmasCostume
            or SeenDiscoveriesCommand or AddMapPinCommand or RemoveMapPinCommand or UpdateMapPinCommand
            or Production.AddJob or Production.AddOrderJob or Production.RemoveJob or Production.MoveJob or Production.SetJobHaulReach
            or Production.QueueCraft or Production.AdjustCraftBill or Production.EditCraftBill or Production.CancelCraft or Production.MoveCraft or Production.RepeatCrafts or Production.QueueResearch or Production.CancelResearch
            or Production.MoveResearch
            or Items.CloseContainer or Locks.BuyBuilding or Construction.UpgradeSite or Construction.DowngradeSite or Construction.SetBuildingPublic
            or Construction.SetSitePublicUse or Construction.SetSiteAccessTier or Construction.SetTownAllyBuildAccess
            or Construction.RenameTown or Construction.SetTownPublic or Construction.SetTownTradeVisibility
            or Production.SetStoragePriority or Production.SetStorageShopStock or Production.SetMachinePower or Production.IncinerateFurnace
            or InspectCommand or InspectBuildingCommand or ShowInventoryCommand or Items.HeldCommand or Items.QuickMoveItem or Items.ReadMapItem
            or Items.SetItemDye
            or Items.SetSlotHidden
            or Items.SetHeadgearHair
            or Items.ArrangeInventory or Items.RotateItem or Items.ShowContainers
            or Carrying.TakeLootItem or Carrying.PutLootItem or Carrying.OfferPickUpCommand or Carrying.AcceptPickUpOfferCommand
            or Carrying.DeclinePickUpOfferCommand or Production.PutInMachine or Production.TakeFromMachine or Production.ArrangeMachine
            or Trading.BuyItem or Trading.SellItem or Trading.ReadBlueprint or Trading.ArrangeStock or Trading.CloseTrade or Dialogue.DialogueChoice
            or Dialogue.EndConversation or Dialogue.ConfirmCharacterTrade or Dialogue.CloseCharacterTrade
            or Construction.PlaceBuildings or Construction.CancelSite or Construction.ConfirmDismantle or Construction.PauseSite
            or Construction.DismantleStashCommand
            or Construction.RenameSite or Trading.SetShopSign or Trading.ExchangeCommand or Trading.ShopOrderCommand
            or Construction.MoveBuilding or Construction.DebugMoveBuilding
            or Construction.DebugPlacePlayerBuildings or Construction.DebugRemovePlayerBuilding
            or Editing.EditCharacter or Editing.FinishCreation or Editing.InPlayEditorOpened
            or Locks.ToggleDoorsOrder or Locks.ToggleDoorLocksOrder or DebugGiveItem or DebugPlaceItem or DebugAnimalAge or DebugStripItems
            or DebugPlaceBuilding or DebugClearBuilding or DebugSetRoads
            or Ground.SetTerrainPatch or Ground.RemoveTerrainPatch or Ground.SetMapPatch or Ground.RemoveMapPatch or Ground.SetMapOrigin
            or Ground.DebugSetMapFeatureZones or Ground.DebugSetFogVolumes
            or Scripting.ScriptCommand;

    /// <summary>
    /// The paused step's inputs: the systems that take its commands, in system order (a mod's through its fault isolation).
    /// </summary>
    void RunPausedInputs(IReadOnlyList<SimCommand> due)
    {
        ApplyingPausedInputs = true;
        try
        {
            DispatchPausedInputs(due);
        }
        finally
        {
            ApplyingPausedInputs = false;
        }
    }

    /// <summary>
    /// Hands commands to the systems that accept input between ticks.
    /// </summary>
    void DispatchPausedInputs(IReadOnlyList<SimCommand> due)
    {
        // The population takes only the host's session commands, the debug spawns, the shop counters' and barters' menus and the shop signs here:
        // the rest of its inputs (towns, roamers, the wild) waits for a tick.
        foreach (var population in _systems.OfType<Population.PopulationSystem>()) population.ApplySessionCommands(this, due);

        // The systems that take these commands: every order's owner, and the others' handlers.
        for (int k = 0; k < _systems.Count; k++)
        {
            var system = _systems[k];
            bool takesCommands = system is IOrderOwner or PlayerSystem or Trading.TradeSystem or Dialogue.DialogueSystem or Combat.CombatSystem
                or Combat.AttackMoves or IPausedCommandHandler;
            if (!takesCommands) continue;

            if (GuardSerial(k))
                ModFaults.Run(k, "inputs", system, this, due, static (s, w, d) => s.Inputs(w, d));
            else
                system.Inputs(this, due);
        }
    }

    /// <summary>
    /// Refreshes the shared neutral <see cref="_publicMachines"/> cache on a server (O(1) when <see cref="Production.MachineRegistry.Version"/> is
    /// unchanged), so <see cref="PublicOnlyPublish"/> keeps <see cref="NeutralMachines"/> current even without building seat 0's viewer snapshot.
    /// </summary>
    void RefreshPublicMachines()
    {
        if (_production is null || Settings.Server is null) return;

        var holders = _storageHolders ??= new(this);
        _publicMachines = Machines.Published(this, _production.Items, [], holders);
    }

    /// <summary>
    /// The machines' views for <paramref name="viewer"/>'s publish: the shown machines' storages with their items
    /// (<see cref="PlayerState.ShownMachines"/>, remembered for the first player's paused publish), their items stolen marked for the storage's owner.
    /// A server's world keeps the machines' view cache for the neutral views (<see cref="NeutralMachines"/>) and puts each viewer's shown storages
    /// on top, as every seat of one publish shows different ones.
    /// </summary>
    IReadOnlyList<Production.MachineSnapshot> MachineViews(PlayerState viewer)
    {
        var shown = viewer.ShownMachines;
        if (viewer == Player) _publishedShownMachines = shown;
        if (_production is null) return [];

        var holders = _storageHolders ??= new(this);
        if (Settings.Server is null) return Machines.Published(this, _production.Items, shown, holders);

        return ShownMachines(_publicMachines = Machines.Published(this, _production.Items, [], holders), shown, viewer.Faction);
    }

    /// <summary>
    /// The machines' views with no storage shown, the order of <see cref="Production.Machines.All"/> (<see cref="SnapshotBucket.Seat"/>'s neutral
    /// value of <see cref="WorldSnapshot.Machines"/>): the last publish's on a server, built apart from the view cache otherwise.
    /// </summary>
    internal IReadOnlyList<Production.MachineSnapshot> NeutralMachines()
    {
        if (_production is null) return [];
        if (_publicMachines is { } published && Settings.Server is not null) return published;

        var holders = _storageHolders ??= new(this);
        return [.. Machines.All.Select(m => Production.MachineSnapshot.Of(m, _production.Items, false, holders, m.HealingBonus(this)))];
    }

    /// <summary>
    /// <paramref name="neutral"/> with the storages of the machines of the sites <paramref name="shown"/> filled in; the same list when none is
    /// shown. A shown view is kept apart from the neutral one's cache (<see cref="Production.Machine.ShownView"/>) and made again only when a value
    /// it shows changed, so the seats that show one storage, and the sends that find it unchanged, get the same view. A storage rented out to another
    /// faction than <paramref name="faction"/>, the viewer's, stays neutral: what a tenant keeps there is not its landlord's to see
    /// (<see cref="Construction.InnRentals.IsBlockedFor"/>).
    /// </summary>
    internal IReadOnlyList<Production.MachineSnapshot> ShownMachines(IReadOnlyList<Production.MachineSnapshot> neutral, IReadOnlyList<string> shown,
        int faction)
    {
        if (shown.Count == 0 || _production is null) return neutral;

        var all = Machines.All;
        var holders = _storageHolders ??= new(this);
        List<(int Index, Production.MachineSnapshot View)>? replaced = null;

        for (int s = 0; s < shown.Count; s++)
        {
            if (Machines.Find(shown[s]) is not { } m || Players.InnRentals.IsBlockedFor(m.Site, faction)) continue;
            int i = m.ListIndex;
            if ((uint)i >= (uint)all.Count || (uint)i >= (uint)neutral.Count) continue;

            Production.MachineSnapshot view;
            lock (m) view = m.ShownView.ViewOf(this, m, _production.Items, true, holders);
            replaced ??= new List<(int, Production.MachineSnapshot)>(shown.Count);
            bool updated = false;
            for (int k = 0; k < replaced.Count; k++)
            {
                if (replaced[k].Index != i) continue;

                replaced[k] = (i, view);
                updated = true;
                break;
            }

            if (!updated) replaced.Add((i, view));
        }

        if (replaced is null) return neutral;

        if (replaced.Count > 1) replaced.Sort(static (a, b) => a.Index.CompareTo(b.Index));

        return new Production.ShownMachineList(neutral, [.. replaced], null);
    }

    /// <summary>
    /// Puts back every departed character a present player commands again (<see cref="Population.OfflineDepartures.Return"/>), republishing the
    /// snapshot when any returned so the seat's first frame already carries them.
    /// </summary>
    internal bool ReturnDeparted()
    {
        if (!Departures.Return(this)) return false;

        PublishPaused();
        return true;
    }

    /// <summary>
    /// Immediately departs unattended characters that may leave right now (<see cref="Population.OfflineDepartures.DepartImmediate"/>),
    /// republishing the snapshot when any left so other clients stop seeing them at once.
    /// </summary>
    internal bool DepartOffline() =>
        Settings.Server is { } server
        && SystemOf<Population.PopulationSystem>() is { } pop
        && Departures.DepartImmediate(this, pop.Data, server);

    /// <summary>
    /// Notes that a remote seat's published interest (shown machines, pointer, highlight, or selected grids) changed, so a paused server republishes.
    /// </summary>
    internal void MarkSeatInterestChanged() => _seatInterestChanged = true;

    /// <summary>
    /// Publishes the snapshot between ticks while paused, keeping the previous one the renderer interpolates from.
    /// </summary>
    void PublishPaused()
    {
        _seatInterestChanged = false;
        if (!Settings.PublishSnapshots) return;

        var (previous, buffer) = (PreviousSnapshot, _previousBuffer);
        Publish();
        KeepPrevious(previous, buffer);
    }

    /// <summary>
    /// The first system of type <typeparamref name="T"/> this world runs, or null. Remembered per type (the finders ask once per candidate pair; any
    /// thread).
    /// </summary>
    public T? SystemOf<T>() where T : class =>
        (T?)_systemsByType.GetOrAdd(typeof(T), static (_, list) => list.OfType<T>().FirstOrDefault(), _systems);

    /// <summary>
    /// Every system of type <typeparamref name="T"/> this world runs, in the systems' order (empty: none). Remembered per type; any thread.
    /// </summary>
    public T[] SystemsOf<T>() where T : class =>
        (T[])_systemsByType.GetOrAdd(typeof(T[]), static (_, list) => list.OfType<T>().ToArray(), _systems)!;

    /// <summary>
    /// Closes every seat's inventory windows (<see cref="CloseInventories(PlayerSeat)"/>): for a caller that does not know whose item move or alarm
    /// it was (a town alarm names a faction, not a seat). Serial phases only.
    /// </summary>
    internal void CloseInventories()
    {
        foreach (var seat in Players.Seats)
        {
            CloseInventories(seat);
        }
    }

    /// <summary>
    /// Closes the inventory windows of every seat in <paramref name="faction"/> (<see cref="CloseInventories(PlayerSeat)"/>): for a town alarm
    /// or theft caught against one player faction so other factions' open and pinned inventories stay untouched in multiplayer. Serial phases only.
    /// </summary>
    internal void CloseInventories(int faction)
    {
        foreach (var seat in Players.Seats)
        {
            if (seat.Faction.Index == faction) CloseInventories(seat);
        }
    }

    /// <summary>
    /// Closes the inventory windows of <paramref name="seat"/>, as the original's close-all (<c>FUN_1406e5740</c>, after a town alarm against the
    /// player's or an item move caught stealing, selling stolen goods or smuggling; docs/game/economy.md "Trading range"): the open container,
    /// loot and trade now, the interface's windows when it sees <see cref="PlayerSeat.InventoriesClosed"/> change. A walk to open one goes on.
    /// Serial phases only.
    /// </summary>
    internal void CloseInventories(PlayerSeat seat)
    {
        seat.OpenContainer = null;
        seat.OpenLoot = CharacterId.None;
        SystemOf<Trading.TradeSystem>()?.EndTrade(this, seat);
        seat.InventoriesClosed++;
    }

    /// <summary>
    /// Puts every seat's item on the mouse back where it came from (<see cref="PlayerSeat.Held"/>, <see cref="PlayerSystem.ReturnHeldItems"/>):
    /// a save does this first, so the item is saved in its window. Only at a tick boundary; nothing when none is held.
    /// </summary>
    public void ReturnHeldItem()
    {
        if (!Players.Seats.Any(seat => seat.Held is not null) || Characters.Phase != TablePhase.Outside
            || SystemOf<PlayerSystem>() is not { } players)
            return;

        Characters.BeginTick();
        Characters.Phase = TablePhase.Inputs;
        try
        {
            players.ReturnHeldItems(this);
        }
        finally
        {
            Characters.Phase = TablePhase.Outside;
            Characters.EndTick();
        }
    }
}
