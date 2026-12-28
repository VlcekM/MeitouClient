using System.Diagnostics;
using System.Numerics;
using Meitou.Game.Host.Input;
using Meitou.Simulation;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Player;
using Meitou.Simulation.Production;
using Meitou.Simulation.Replication;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Session;
using Meitou.Simulation.Trading;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// A session that shows a server's world and plays one seat of it (docs/replication.md "Replica session"): no world of its own, no ticks. The
/// snapshots are rebuilt from the frames the server sends (<see cref="ReplicaConnection"/>), the frame is drawn between the last two of them
/// slightly behind the newest, the commands go to the server, and the seat's inputs go up in one interest message. The clocks are the server's: the
/// speed and pause buttons ask for a speed (<see cref="SetTimeScale"/>) and the clock shows what the snapshot says.
/// </summary>
public sealed class ReplicaSession : ClientSession
{
    #region Session

    /// <summary>
    /// The connection to the server.
    /// </summary>
    readonly ReplicaConnection _connection;

    /// <summary>
    /// The walkability of the client's own navmesh round the camera.
    /// </summary>
    readonly IWalkability _walkability;

    /// <summary>
    /// What the shown snapshot pair is made of; the newest the receive thread made until the game's thread takes it (<see cref="AdvanceSimulation"/>).
    /// </summary>
    ReplicaFrame _frame;

    /// <summary>
    /// The epoch of the world the camera was last placed in: a frame of another (the server loaded a game or started one) puts it on the seat's
    /// characters again.
    /// </summary>
    long _cameraEpoch;

    /// <summary>
    /// The faction the camera was last placed on (-1 until placed): a frame where the seat plays another (a clan restart, a faction the host gave) or
    /// where its characters arrive after joining puts it on the seat's characters again, once one of them is in the frame.
    /// </summary>
    int _cameraFaction;

    /// <summary>
    /// The active squad whose characters the camera still waits for: it was placed on another squad's because the frame showed none of this one's
    /// (<see cref="ReplicaStart.ActiveLeader"/>). -1: none.
    /// </summary>
    int _cameraAwaits = -1;
    /// <summary>
    /// Where the camera was placed when that wait began: it ends once the player moved the camera.
    /// </summary>
    Vector2 _cameraPlacedAt;

    /// <summary>
    /// A session that shows the server <paramref name="connection"/> holds, which has applied its first frame; the camera rig works over
    /// <paramref name="ground"/> and the nearby picks ask <paramref name="walkability"/>.
    /// </summary>
    public ReplicaSession(ReplicaConnection connection, Vector3 focus, (double X0, double Z0, double X1, double Z1) region,
        Func<float, float, float> ground, double tickRate, IWalkability walkability, InputBindings? bindings = null)
        : base(focus, region, ground, tickRate, bindings)
    {
        _connection = connection;
        _walkability = walkability;
        _frame = connection.Latest ?? throw new InvalidOperationException("the replica has no frame yet");
        (_cameraEpoch, _shownSequence, _fedEpoch) = (_frame.Epoch, _frame.Sequence, _frame.Epoch);
        _cameraFaction = ReplicaStart.SeatLeader(_frame.Current) is not null ? _frame.Current.Viewer.Faction : -1;
        AwaitActiveSquad(_frame.Current);
        _events = new ReplicaSessionEvents(() => ShownTick);
        connection.Events = _events.Feed;
        _events.WantedChanged += _ => _interestDue = true;
        Simulation = new SimulationClock();
        Clock = _frame.Current.Clock.ToGameClock();
        TakeClock(_frame.Current.Clock);
        _visualClock.Reset(_frame.Epoch, _frame.Previous, _frame.Current, _alpha, Clock.GameSeconds);
    }

    /// <summary>
    /// The seat this session plays on the server.
    /// </summary>
    public int Seat => _connection.Welcome?.Seat ?? 0;

    /// <summary>
    /// The server's address.
    /// </summary>
    public string Remote => _connection.Remote;

    /// <summary>
    /// How late frames come (seconds), and how far behind the newest frame the picture is held (<see cref="ReplicaTimeline"/>).
    /// </summary>
    public (double Jitter, double Delay) Buffering => (_timeline.Jitter, _timeline.Delay);

    /// <inheritdoc/>
    public override string? NetStatusText => RoundTripSeconds is not { } rtt ? null : string.Create(System.Globalization.CultureInfo.InvariantCulture,
        $"ping {rtt * 1000:0} ms  buffer {_timeline.Delay * 1000:0} ms");

    /// <inheritdoc/>
    public override double? RoundTripSeconds => _connection.Pings.Samples > 0 ? _connection.Pings.Rtt : null;

    /// <summary>
    /// What the link counts (frames applied and failed, bytes), for the log.
    /// </summary>
    public ReplicaLink Link => _connection.Link;

    /// <summary>
    /// Marks the camera as already placed for the current faction. <paramref name="kept"/>: where it looked before a reconnect, so it does not go to
    /// the active squad once that is shown.
    /// </summary>
    internal void MarkCameraPlaced(bool kept)
    {
        _cameraFaction = _frame.Current.Viewer.Faction;
        _cameraPlacedAt = Camera.Strategy.PivotXz;
        if (kept) _cameraAwaits = -1;
    }

    /// <inheritdoc/>
    public override void Dispose()
    {
        Ragdolls?.Dispose();
        _connection.Dispose();
    }

    #endregion

    #region Shown frame

    /// <summary>
    /// The server's terrain and map patches, put in the layer the readers follow.
    /// </summary>
    readonly ReplicaGround _ground = new();

    /// <summary>
    /// How far between the previous and the current snapshot the frame is (<see cref="_timeline"/>'s tick between them).
    /// </summary>
    float _alpha;

    /// <summary>
    /// Recent receive, display and clock measurements for automatic stall reports.
    /// </summary>
    readonly ReplicaLag _lag = new();

    /// <summary>
    /// Which tick of the server's the picture shows (<see cref="ReplicaTimeline"/>).
    /// </summary>
    readonly ReplicaTimeline _timeline = new();

    /// <summary>
    /// Display-rate visual game clock decoupled from the server's send cadence (<see cref="ReplicaVisualClock"/>).
    /// </summary>
    readonly ReplicaVisualClock _visualClock = new();

    /// <summary>
    /// The sequence number of the last frame given to <see cref="_timeline"/>, of the last one taken as the shown frame, and of the newest frame
    /// fast-tracked for inventory UI state.
    /// </summary>
    long _fedSequence, _shownSequence, _latestSeenSequence;

    /// <summary>
    /// The process epoch of the frames the timeline was last given.
    /// </summary>
    long _fedEpoch;

    /// <summary>
    /// What the player's commands that the server has not shown yet change in the shown frame (<see cref="SeatEcho"/>).
    /// </summary>
    readonly SeatEcho _echo = new();

    /// <summary>
    /// Local echo of inventory, machine-slot, container, dye, and trade actions on this replica (<see cref="InventoryEcho"/>).
    /// </summary>
    readonly InventoryEcho _inventoryEcho = new();

    /// <summary>
    /// Local echo of research queue, crafting queue, furnace, and character perma-job actions on this replica (<see cref="ProductionEcho"/>).
    /// </summary>
    readonly ProductionEcho _productionEcho = new();

    /// <summary>
    /// Local echo of squad management, faction rename, building/outpost settings, and map pin edits on this replica (<see cref="ManagementEcho"/>).
    /// </summary>
    readonly ManagementEcho _managementEcho = new();

    /// <summary>
    /// Local echo of dialogue and trade opening and closing on this replica (<see cref="InteractionEcho"/>).
    /// </summary>
    readonly InteractionEcho _interactionEcho = new();

    /// <summary>
    /// The panels the seat's own characters last came with, which the echo shows on one it selects ahead of the server (<see cref="SeatDetailMemory"/>).
    /// </summary>
    readonly SeatDetailMemory _details = new();

    /// <summary>
    /// The pinned inventory characters last requested via <see cref="ShowInventoryCommand"/>, whose cached grids stay visible while the server's
    /// snapshot is in flight.
    /// </summary>
    IReadOnlyList<CharacterId> _pinnedCharacters = [];

    /// <summary>
    /// Whether the most recent <see cref="Enqueue"/> updated <see cref="_inventoryEcho"/>.
    /// </summary>
    bool _echoedLastInventory;

    /// <summary>
    /// <see cref="_frame"/> with the echo played over it; null when it has to be made again (a new frame, a command, a settled command).
    /// </summary>
    ReplicaFrame? _shown;

    /// <summary>
    /// The shown snapshot before the seat's own commands were echoed on it: what the server selected and sent panels for.
    /// </summary>
    WorldSnapshot? _unechoed;

    /// <summary>
    /// The latest pending move and its ping and send time.
    /// </summary>
    (MovePrediction Move, uint Ping, long SentAt)? _prediction;

    /// <summary>
    /// Visual walk-start prediction outside the authoritative snapshots (<see cref="WalkPrediction"/>).
    /// </summary>
    readonly WalkPrediction _walk = new();

    /// <summary>
    /// Spreads a visible NPC's less frequent steps over the intervening pictures.
    /// </summary>
    readonly NpcMotion _npcMotion = new();

    /// <inheritdoc/>
    public override Vector3 VisualOffset(CharacterId id) => _walk.OffsetOf(id) + _npcMotion.Offset(id, _alpha);

    /// <summary>
    /// The frame the interface and the effects read: the server's with the echo.
    /// </summary>
    ReplicaFrame Shown => _shown ??= ShowFrame();

    /// <summary>
    /// Keeps prediction entirely outside the authoritative snapshot pair.
    /// </summary>
    ReplicaFrame ShowFrame()
    {
        var frame = FastTrackUi(_frame);
        var cached = FillCachedInventories(frame.Current);
        if (!ReferenceEquals(cached, frame.Current)) frame = frame with { Current = cached };

        var managed = _managementEcho.Apply(frame.Current);
        if (!ReferenceEquals(managed, frame.Current)) frame = frame with { Current = managed };

        _unechoed = frame.Current;
        frame = _echo.Apply(frame, _details);

        var produced = _productionEcho.Apply(frame.Current);
        if (!ReferenceEquals(produced, frame.Current)) frame = frame with { Current = produced };

        var interacted = _interactionEcho.Apply(frame.Current);
        if (!ReferenceEquals(interacted, frame.Current)) frame = frame with { Current = interacted };

        var inv = _inventoryEcho.Apply(frame.Current);
        if (!ReferenceEquals(inv, frame.Current)) frame = frame with { Current = inv };

        if (_prediction is not { } prediction) return frame;

        return frame with { Current = prediction.Move.Show(frame.Current) };
    }

    /// <summary>
    /// Overlays arrived UI, selection, inspection, panel detail, inventory, production, and management state from the newest server frame onto
    /// <paramref name="frame"/> so clicking units, buildings, inventories, squads, research, and crafts never waits behind the 3D interpolation buffer
    /// (<see cref="_timeline"/>), while 3D world positions, poses, and animations stay smoothly interpolated on <paramref name="frame"/>.
    /// </summary>
    ReplicaFrame FastTrackUi(ReplicaFrame frame)
    {
        if (_connection.Latest is not { } latest || latest.Epoch != frame.Epoch || latest.Sequence <= frame.Sequence) return frame;

        var cur = frame.Current;
        var fresh = latest.Current;
        bool canPromoteSelection = CanPromoteSelection(cur.Characters, fresh.Characters);
        var chars = FastTrackCharacters(cur, fresh, canPromoteSelection);

        int activeSquad = canPromoteSelection ? fresh.ActiveSquad : cur.ActiveSquad;
        bool canPromoteLoot = fresh.OpenLoot.IsNone || HasCharacter(cur.Characters, fresh.OpenLoot);
        var openLoot = canPromoteLoot ? fresh.OpenLoot : cur.OpenLoot;
        var lootOpener = canPromoteLoot ? fresh.LootOpener : cur.LootOpener;

        bool canPromoteTrade = fresh.Trade is null || HasCharacter(cur.Characters, fresh.Trade.Trader);
        var trade = canPromoteTrade ? fresh.Trade : cur.Trade;

        bool canPromoteConversation = fresh.Conversation is null
            || (HasCharacter(cur.Characters, fresh.Conversation.Npc) && HasCharacter(cur.Characters, fresh.Conversation.Player));
        var conversation = canPromoteConversation ? fresh.Conversation : cur.Conversation;

        bool canPromoteCharacterTrade = fresh.CharacterTrade is null || HasCharacter(cur.Characters, fresh.CharacterTrade.Slaver);
        var characterTrade = canPromoteCharacterTrade ? fresh.CharacterTrade : cur.CharacterTrade;

        bool canPromoteViewer = fresh.Viewer.Faction == cur.Viewer.Faction
            && fresh.Viewer.Exists == cur.Viewer.Exists
            && fresh.Viewer.InCreation == cur.Viewer.InCreation;
        var viewer = canPromoteViewer ? fresh.Viewer : cur.Viewer;

        bool topChanged = activeSquad != cur.ActiveSquad
            || openLoot != cur.OpenLoot
            || lootOpener != cur.LootOpener
            || fresh.OpenContainer != cur.OpenContainer
            || fresh.ContainerOpener != cur.ContainerOpener
            || !ReferenceEquals(trade, cur.Trade)
            || !ReferenceEquals(conversation, cur.Conversation)
            || !ReferenceEquals(characterTrade, cur.CharacterTrade)
            || !ReferenceEquals(fresh.DialogueRequest, cur.DialogueRequest)
            || !Equals(fresh.Held, cur.Held)
            || fresh.HeldSerial != cur.HeldSerial
            || fresh.InventoriesClosed != cur.InventoriesClosed
            || !ReferenceEquals(fresh.Machines, cur.Machines)
            || fresh.MachinesVersion != cur.MachinesVersion
            || !ReferenceEquals(fresh.ContainerSections, cur.ContainerSections)
            || !ReferenceEquals(fresh.InspectedBuilding, cur.InspectedBuilding)
            || !Nullable.Equals(fresh.InspectedRichness, cur.InspectedRichness)
            || !ReferenceEquals(fresh.InspectedProperty, cur.InspectedProperty)
            || !ReferenceEquals(fresh.InspectedReclaim, cur.InspectedReclaim)
            || !ReferenceEquals(fresh.InspectedLease, cur.InspectedLease)
            || !ReferenceEquals(fresh.InspectedInnRental, cur.InspectedInnRental)
            || !ReferenceEquals(fresh.InspectedSale, cur.InspectedSale)
            || fresh.InspectedGateOpens != cur.InspectedGateOpens
            || !Nullable.Equals(fresh.InspectedLevelPower, cur.InspectedLevelPower)
            || !ReferenceEquals(fresh.InspectedTownMachine, cur.InspectedTownMachine)
            || fresh.InspectedOwnMachine != cur.InspectedOwnMachine
            || !Nullable.Equals(fresh.InspectedTurret, cur.InspectedTurret)
            || !ReferenceEquals(fresh.Research, cur.Research)
            || !ReferenceEquals(fresh.Crafts, cur.Crafts)
            || !ReferenceEquals(fresh.CraftStations, cur.CraftStations)
            || !ReferenceEquals(fresh.Smiths, cur.Smiths)
            || !ReferenceEquals(fresh.PlayerSquads, cur.PlayerSquads)
            || fresh.FactionHeads != cur.FactionHeads
            || fresh.CappedHeads != cur.CappedHeads
            || fresh.SquadAi != cur.SquadAi
            || fresh.FactionFormation != cur.FactionFormation
            || fresh.HaulReach != cur.HaulReach
            || !ReferenceEquals(fresh.Outposts, cur.Outposts)
            || !ReferenceEquals(fresh.MapPins, cur.MapPins)
            || !ReferenceEquals(viewer, cur.Viewer)
            || !ReferenceEquals(fresh.HumanFactions, cur.HumanFactions);

        if (chars is null && !topChanged) return frame;

        return frame with
        {
            Current = cur with
            {
                Characters = chars ?? cur.Characters,
                ActiveSquad = activeSquad,
                OpenLoot = openLoot,
                LootOpener = lootOpener,
                OpenContainer = fresh.OpenContainer,
                ContainerOpener = fresh.ContainerOpener,
                Trade = trade,
                Conversation = conversation,
                CharacterTrade = characterTrade,
                DialogueRequest = fresh.DialogueRequest,
                Held = fresh.Held,
                HeldSerial = fresh.HeldSerial,
                InventoriesClosed = fresh.InventoriesClosed,
                Machines = fresh.Machines,
                MachinesVersion = fresh.MachinesVersion,
                ContainerSections = fresh.ContainerSections,
                InspectedBuilding = fresh.InspectedBuilding,
                InspectedRichness = fresh.InspectedRichness,
                InspectedProperty = fresh.InspectedProperty,
                InspectedReclaim = fresh.InspectedReclaim,
                InspectedLease = fresh.InspectedLease,
                InspectedInnRental = fresh.InspectedInnRental,
                InspectedSale = fresh.InspectedSale,
                InspectedGateOpens = fresh.InspectedGateOpens,
                InspectedLevelPower = fresh.InspectedLevelPower,
                InspectedTownMachine = fresh.InspectedTownMachine,
                InspectedOwnMachine = fresh.InspectedOwnMachine,
                InspectedTurret = fresh.InspectedTurret,
                Research = fresh.Research,
                Crafts = fresh.Crafts,
                CraftStations = fresh.CraftStations,
                Smiths = fresh.Smiths,
                PlayerSquads = fresh.PlayerSquads,
                FactionHeads = fresh.FactionHeads,
                CappedHeads = fresh.CappedHeads,
                SquadAi = fresh.SquadAi,
                FactionFormation = fresh.FactionFormation,
                HaulReach = fresh.HaulReach,
                Outposts = fresh.Outposts,
                MapPins = fresh.MapPins,
                Viewer = viewer,
                HumanFactions = fresh.HumanFactions,
            },
        };
    }

    /// <summary>
    /// Whether every selected or inspected character in <paramref name="fresh"/> is already present in <paramref name="cur"/> so promoting selection
    /// never clears the HUD to empty while a newly spawned or entered character is still catching up in the timeline.
    /// </summary>
    static bool CanPromoteSelection(IReadOnlyList<CharacterSnapshot> cur, IReadOnlyList<CharacterSnapshot> fresh)
    {
        for (int i = 0; i < fresh.Count; i++)
        {
            var f = fresh[i];
            if ((f.Selected || f.Inspected) && !HasCharacter(cur, f.Id)) return false;
        }

        return true;
    }

    /// <summary>
    /// Copies arrived UI, selection, inspection, panel detail, inventory, order, job, and squad state from <paramref name="fresh"/> onto matching
    /// characters of <paramref name="cur"/> without touching interpolated 3D world motion.
    /// </summary>
    static CharacterSnapshot[]? FastTrackCharacters(WorldSnapshot cur, WorldSnapshot fresh, bool promoteSelection)
    {
        var byId = new Dictionary<CharacterId, CharacterSnapshot>(fresh.Characters.Count);
        for (int i = 0; i < fresh.Characters.Count; i++)
            byId[fresh.Characters[i].Id] = fresh.Characters[i];

        CharacterSnapshot[]? updated = null;
        for (int i = 0; i < cur.Characters.Count; i++)
        {
            var c = cur.Characters[i];
            if (!byId.TryGetValue(c.Id, out var f)) continue;

            bool sel = promoteSelection ? f.Selected : c.Selected;
            bool first = promoteSelection ? f.FirstSelected : c.FirstSelected;
            bool insp = promoteSelection ? f.Inspected : c.Inspected;

            if (SameUiState(c, f, sel, first, insp)) continue;

            updated ??= [.. cur.Characters];
            var copy = c.Copy();
            (copy.Selected, copy.FirstSelected, copy.Inspected) = (sel, first, insp);
            SeatDetailMemory.CopyPanelDetails(f, copy);
            copy.ItemGrid = f.ItemGrid;
            copy.ClosedSlots = f.ClosedSlots;
            copy.HiddenSlots = f.HiddenSlots;
            copy.HeadgearHair = f.HeadgearHair;
            copy.CarriesShackles = f.CarriesShackles;
            copy.HasMedkit = f.HasMedkit;
            copy.HasSplintKit = f.HasSplintKit;
            copy.ShacklesLocked = f.ShacklesLocked;
            copy.ShackleLevel = f.ShackleLevel;
            copy.ShacklesOpen = f.ShacklesOpen;
            copy.CanBeShackled = f.CanBeShackled;
            copy.StealthKoChance = f.StealthKoChance;
            copy.KidnapChance = f.KidnapChance;
            copy.Activity = f.Activity;
            copy.BossImmune = f.BossImmune;
            copy.CanTalk = f.CanTalk;
            copy.CanTalkAsCustomer = f.CanTalkAsCustomer;
            copy.RegardsLeadFriendly = f.RegardsLeadFriendly;
            copy.Orders = f.Orders;
            copy.RunSpeed = f.RunSpeed;
            copy.Jobs = f.Jobs;
            copy.SquadId = f.SquadId;
            copy.IsPlayer = f.IsPlayer;
            updated[i] = copy;
        }

        return updated;
    }

    /// <summary>
    /// Whether <paramref name="c"/> and <paramref name="f"/> already carry identical fast-tracked UI, selection, detail, inventory, and order state.
    /// </summary>
    static bool SameUiState(CharacterSnapshot c, CharacterSnapshot f, bool sel, bool first, bool insp) =>
        c.Selected == sel
        && c.FirstSelected == first
        && c.Inspected == insp
        && ReferenceEquals(c.Hud, f.Hud)
        && ReferenceEquals(c.HealthParts, f.HealthParts)
        && Nullable.Equals(c.Skills, f.Skills)
        && ReferenceEquals(c.AllSkills, f.AllSkills)
        && ReferenceEquals(c.StoredSkills, f.StoredSkills)
        && ReferenceEquals(c.SkillXpMultipliers, f.SkillXpMultipliers)
        && ReferenceEquals(c.Meters, f.Meters)
        && ReferenceEquals(c.ModSkills, f.ModSkills)
        && ReferenceEquals(c.Effects, f.Effects)
        && ReferenceEquals(c.Bounties, f.Bounties)
        && Nullable.Equals(c.Status, f.Status)
        && Nullable.Equals(c.Disguise, f.Disguise)
        && c.KidnapVictim == f.KidnapVictim
        && Nullable.Equals(c.BedRecoveryRate, f.BedRecoveryRate)
        && ReferenceEquals(c.ItemGrid, f.ItemGrid)
        && ReferenceEquals(c.ClosedSlots, f.ClosedSlots)
        && ReferenceEquals(c.HiddenSlots, f.HiddenSlots)
        && c.HeadgearHair == f.HeadgearHair
        && c.CarriesShackles == f.CarriesShackles
        && c.HasMedkit == f.HasMedkit
        && c.HasSplintKit == f.HasSplintKit
        && c.ShacklesLocked == f.ShacklesLocked
        && c.ShackleLevel == f.ShackleLevel
        && c.ShacklesOpen == f.ShacklesOpen
        && c.CanBeShackled == f.CanBeShackled
        && Nullable.Equals(c.StealthKoChance, f.StealthKoChance)
        && Nullable.Equals(c.KidnapChance, f.KidnapChance)
        && c.Activity == f.Activity
        && c.BossImmune == f.BossImmune
        && c.CanTalk == f.CanTalk
        && c.CanTalkAsCustomer == f.CanTalkAsCustomer
        && c.RegardsLeadFriendly == f.RegardsLeadFriendly
        && c.Orders == f.Orders
        && c.RunSpeed == f.RunSpeed
        && ReferenceEquals(c.Jobs, f.Jobs)
        && c.SquadId == f.SquadId
        && c.IsPlayer == f.IsPlayer;

    /// <summary>
    /// Whether <paramref name="characters"/> contains <paramref name="id"/>.
    /// </summary>
    static bool HasCharacter(IReadOnlyList<CharacterSnapshot> characters, CharacterId id)
    {
        for (int i = 0; i < characters.Count; i++)
            if (characters[i].Id == id) return true;

        return false;
    }

    /// <summary>
    /// Fills last-known storage grids for open machine windows and last-known character grids for pinned windows while the server's copy is in flight.
    /// </summary>
    WorldSnapshot FillCachedInventories(WorldSnapshot snapshot)
    {
        CharacterSnapshot[]? chars = null;
        if (_pinnedCharacters.Count > 0)
        {
            for (int i = 0; i < snapshot.Characters.Count; i++)
            {
                var c = snapshot.Characters[i];
                if (c.ItemGrid is not null || !_pinnedCharacters.Contains(c.Id) || _details.GridOf(c.Id) is not { } grid) continue;

                chars ??= [.. snapshot.Characters];
                var copy = c.Copy();
                copy.ItemGrid = grid;
                chars[i] = copy;
            }
        }

        MachineSnapshot[]? machines = null;
        if (_shownMachines.Count > 0)
        {
            for (int i = 0; i < snapshot.Machines.Count; i++)
            {
                var m = snapshot.Machines[i];
                if (m.Storage is not null || m.StorageEmpty || !_shownMachines.Contains(m.Site) || _details.StorageOf(m.Site) is not { } storage)
                    continue;

                machines ??= [.. snapshot.Machines];
                machines[i] = m with { Storage = storage };
            }
        }

        if (chars is null && machines is null) return snapshot;

        return snapshot with
        {
            Characters = chars ?? snapshot.Characters,
            Machines = machines ?? snapshot.Machines,
        };
    }

    /// <inheritdoc/>
    public override WorldSnapshot CurrentSnapshot => Shown.Current;

    /// <inheritdoc/>
    public override WorldSnapshot PreviousSnapshot => Shown.Previous;

    /// <summary>
    /// The snapshot of the newest frame the server sent, without the echo and without the delay the picture is held back by.
    /// </summary>
    public override WorldSnapshot ServerSnapshot => _connection.Latest?.Current ?? _frame.Current;

    /// <inheritdoc/>
    internal override bool PanelsAreCurrent(CharacterId id)
    {
        _ = Shown;
        // Without a command in flight the picture is the server's own frame.
        if (!_echo.Active) return true;

        var characters = _unechoed!.Characters;
        for (int i = 0; i < characters.Count; i++)
            if (characters[i].Id == id) return characters[i].Selected || characters[i].Inspected;

        return true;
    }

    /// <inheritdoc/>
    public override bool Predicts => true;

    /// <inheritdoc/>
    public override long ShownTick => _frame.Tick;

    /// <inheritdoc/>
    public override float SimulationAlpha => _alpha;

    /// <inheritdoc/>
    public override double ShownGameSeconds => _visualClock.GameSeconds;

    /// <inheritdoc/>
    public override double ShownTotalHours => _visualClock.TotalHours;

    /// <inheritdoc/>
    public override double ShownTickPosition => _visualClock.Tick;

    /// <inheritdoc/>
    public override long Epoch => _frame.Epoch;

    /// <summary>
    /// The replica's own animations (docs/replication.md "Animations on a replica"), which run <see cref="Simulation.Movement.AnimationSystem"/>
    /// locally from the server's compact <see cref="CharacterSnapshot.AnimationIntent"/>; null: the server's layers are shown as they come.
    /// </summary>
    public ReplicaAnimations? Animations { get; set; }

    /// <summary>
    /// The snapshot last shown with the replica's own animations on it (the frame before the newest).
    /// </summary>
    WorldSnapshot? _animatedBefore;

    /// <summary>
    /// The epoch of the frames the animations last ran on.
    /// </summary>
    long _animationEpoch;

    /// <summary>
    /// The replica's own ragdolls (docs/replication.md "Ragdolls on a replica"), which put the bones of every whole body, limb and carried body on
    /// the snapshots shown; null: the server's bones are shown as they come.
    /// </summary>
    public ReplicaRagdolls? Ragdolls { get; set; }

    /// <summary>
    /// The snapshot last shown with the ragdolls' bones on it (the frame before the newest), and the epoch they belong to.
    /// </summary>
    WorldSnapshot? _shownBefore;

    /// <summary>
    /// The epoch of the frames the ragdolls last ran on.
    /// </summary>
    long _ragdollEpoch;

    /// <inheritdoc/>
    internal override bool AdvanceSimulationBeforeTicks => true;

    /// <summary>
    /// Takes the frames the receive thread applied, shows the tick the timeline says (<see cref="ReplicaTimeline"/>: a little behind the newest) and
    /// places the picture between the last two frames of it, lets go of the commands the server has shown, and sends the seat's interest. Returns 1
    /// when the picture moved on to another frame, else 0.
    /// </summary>
    public override int AdvanceSimulation(double realSeconds)
    {
        var recent = _connection.Recent;
        FeedTimeline(recent);
        int moved = recent.Count == 0 ? 0 : ShowFrame(recent);

        if (recent.Count > 0) _lag.Observe(recent, _connection.Link, _timeline, _frame, _alpha);

        SettlePredictions();
        _walk.Advance(realSeconds, Simulation.IsPaused ? 0 : Simulation.Speed, _frame.Previous, _frame.Current, _alpha);
        _visualClock.Advance(realSeconds, _frame.Epoch, Simulation.IsPaused, Simulation.Speed, _frame.Previous, _frame.Current, _alpha,
            Clock.GameSeconds);
        SettleVote(CurrentSnapshot);

        SendInterest();
        return moved;
    }

    /// <summary>
    /// Reconciles the local predictions against the latest received and shown state.
    /// </summary>
    void SettlePredictions()
    {
        if (_connection.Latest is { } latest && latest.Sequence > _latestSeenSequence)
        {
            _latestSeenSequence = latest.Sequence;
            _details.Remember(latest.Current);
            _shown = null;
        }

        if (_prediction is { } prediction)
        {
            if (SeatEcho.Applied(prediction.Ping, prediction.SentAt, _frame.Tick, _connection.Pings, WaitSeconds, SeatEcho.MoveAckMargin))
                _prediction = null;
            _shown = null;
        }

        var newest = _connection.Latest is { } cur && cur.Epoch == _frame.Epoch ? cur : _frame;
        long fastTick = Math.Max(newest.Tick, _frame.Tick);
        if (_managementEcho.Settle(fastTick, _frame.Tick, _connection.Pings, WaitSeconds)) _shown = null;
        if (_echo.Settle(fastTick, _connection.Pings, WaitSeconds)) _shown = null;
        if (_productionEcho.Settle(fastTick, _connection.Pings, WaitSeconds)) _shown = null;
        if (_interactionEcho.Settle(fastTick, newest.Current, _connection.Pings, WaitSeconds)) _shown = null;
        if (_inventoryEcho.Settle(fastTick, newest.Current.HeldSerial, _connection.Pings, WaitSeconds)) _shown = null;
    }

    /// <summary>
    /// Gives the timeline the frames it has not seen, in order; a frame of another world starts it again.
    /// </summary>
    void FeedTimeline(IReadOnlyList<ReplicaFrame> recent)
    {
        if (_connection.Welcome is { SendRate: > 0 } welcome) _timeline.SendSeconds = 1.0 / welcome.SendRate;

        foreach (var frame in recent)
        {
            if (frame.Sequence <= _fedSequence) continue;

            if (frame.Epoch != _fedEpoch) _timeline.Reset();

            // The timeline uses nominal 30 Hz ticks. A slowshift tick covers twice as much game time at the same voted speed.
            var clock = frame.Current.Clock;
            double seconds = clock.TickSeconds > 0 ? clock.TickSeconds : 1 / ReplicaTimeline.TicksPerSecond;
            double rate = clock.IsPaused ? 0 : clock.Mode.Speed / (seconds * ReplicaTimeline.TicksPerSecond);
            _timeline.Arrived(frame.Tick, frame.ArrivedAt, rate);
            (_fedSequence, _fedEpoch) = (frame.Sequence, frame.Epoch);
        }
    }

    /// <summary>
    /// Picks the frame the picture is interpolating towards now and takes every frame up to it as shown, each once and in order; returns 1 when the
    /// shown frame changed.
    /// </summary>
    int ShowFrame(IReadOnlyList<ReplicaFrame> recent)
    {
        int index = ChooseFrame(recent, _timeline.TickAt(Stopwatch.GetTimestamp()), out _alpha);
        if (recent[index].Sequence <= _shownSequence) return 0;

        foreach (var frame in recent.Where(f => f.Sequence > _shownSequence && f.Sequence <= recent[index].Sequence)) Take(frame);

        _shownSequence = recent[index].Sequence;
        return 1;
    }

    /// <summary>
    /// The index of the frame the picture at server tick <paramref name="tick"/> is interpolating towards (the first at or after it; the newest when the
    /// tick is past it or the newest repeats the tick before it, as a paused world's changes do), and how far from the one before it to it.
    /// </summary>
    static int ChooseFrame(IReadOnlyList<ReplicaFrame> recent, double tick, out float alpha)
    {
        int last = recent.Count - 1;
        alpha = 1;
        if (last == 0 || recent[last].Tick <= recent[last - 1].Tick) return last;

        for (int i = 1; i <= last; i++)
        {
            if (recent[i].Tick < tick) continue;

            double from = recent[i - 1].Tick, to = recent[i].Tick;
            alpha = (float)Math.Clamp((tick - from) / Math.Max(to - from, 1), 0, 1);
            return i;
        }

        return last;
    }

    /// <summary>
    /// Makes <paramref name="latest"/> the shown frame: its animations, ragdolls, the clocks, the ground and the derived effects.
    /// </summary>
    void Take(ReplicaFrame latest)
    {
        if (latest.Epoch != _cameraEpoch) _npcMotion.Clear();

        _npcMotion.Take(latest.Current);
        var animated = WithAnimations(latest);
        _frame = WithRagdolls(animated);
        _shown = null;
        if (latest.Epoch != _cameraEpoch) FollowNewWorld(latest);
        else if (latest.Current.Viewer.Faction != _cameraFaction) FollowNewFaction(latest.Current);
        else if (_cameraAwaits >= 0) FollowActiveSquad(latest.Current);

        TakeClock(latest.Current.Clock);
        _details.Remember(latest.Current);
        SettleVote(latest.Current);
        _ground.Take(latest.Current, latest.Epoch);
        _derived?.Derive(_frame.Current, latest.Epoch);
    }

    /// <summary>
    /// Re-publishes the replica's current terrain and map patches to <see cref="Data.World.TerrainEditLayer.Shared"/> after returning from live
    /// replay rewind.
    /// </summary>
    internal void RepublishGround()
    {
        _ground.ForceRepublish();
        if (_frame is { } f) _ground.Take(f.Current, f.Epoch);
    }

    /// <summary>
    /// The server's world changed: the camera goes to the leader of the seat's active squad, keeping its heading, pitch and distance (as a load of
    /// the host's does), once one of the faction's characters is in the frame.
    /// </summary>
    void FollowNewWorld(ReplicaFrame latest)
    {
        _cameraEpoch = latest.Epoch;
        _cameraFaction = -1;
        _echo.Clear();
        _managementEcho.Clear();
        _productionEcho.Clear();
        _interactionEcho.Clear();
        _inventoryEcho.Clear();
        _details.Clear();
        _pinnedCharacters = [];
        _prediction = null;
        _walk.Clear();
        (_asked, _withdrawn) = (null, false);
        FollowNewFaction(latest.Current);
    }

    /// <summary>
    /// The seat plays another faction in the same world (a clan restart, a faction the host gave) or joined before its characters appeared: the camera
    /// goes to the leader of its active squad once one of the faction's characters is in <paramref name="snapshot"/>.
    /// </summary>
    void FollowNewFaction(WorldSnapshot snapshot)
    {
        int faction = snapshot.Viewer.Faction;
        if (ReplicaStart.SeatLeader(snapshot) is not { } lead || (faction >= 0 && lead.Faction != faction)) return;

        _cameraFaction = faction;
        AwaitActiveSquad(snapshot);
        LookAt(lead);
    }

    /// <summary>
    /// Notes whether the camera was placed on another squad's character because <paramref name="snapshot"/> shows none of the active squad's.
    /// </summary>
    void AwaitActiveSquad(WorldSnapshot snapshot) =>
        _cameraAwaits = ReplicaStart.ActiveLeader(snapshot) is null ? snapshot.ActiveSquad : -1;

    /// <summary>
    /// The camera goes to the awaited squad's leader once <paramref name="snapshot"/> shows one of its characters; no longer once the player made
    /// another squad active or moved the camera.
    /// </summary>
    void FollowActiveSquad(WorldSnapshot snapshot)
    {
        bool same = snapshot.ActiveSquad == _cameraAwaits && !Camera.IsFree && Camera.Strategy.PivotXz == _cameraPlacedAt;
        var lead = same ? ReplicaStart.ActiveLeader(snapshot) : null;
        if (same && lead is null) return;

        _cameraAwaits = -1;
        if (lead is not null) LookAt(lead);
    }

    /// <summary>
    /// Centres the camera on <paramref name="lead"/>, keeping its heading, pitch and distance.
    /// </summary>
    void LookAt(CharacterSnapshot lead)
    {
        var view = Camera.Current;
        Camera.Place(new Vector2(lead.Position.X, lead.Position.Z), view.Yaw, view.Pitch, view.Distance, lead.Position.Y);
        _cameraPlacedAt = Camera.Strategy.PivotXz;
    }

    /// <summary>
    /// <paramref name="latest"/> with the replica's own animations stepped to its tick and their layers on its snapshot; the pair is the last snapshot
    /// shown and this one. The frame itself without replica animations (<see cref="Animations"/>).
    /// </summary>
    ReplicaFrame WithAnimations(ReplicaFrame latest)
    {
        if (Animations is not { } animations) return latest;

        if (latest.Epoch != _animationEpoch)
        {
            animations.Reset();
            (_animationEpoch, _animatedBefore) = (latest.Epoch, null);
        }

        float tickSeconds = latest.Current.Clock.TickSeconds;
        var shown = animations.Take(latest.Current, latest.Previous, id => _npcMotion.VelocityOf(id, tickSeconds));
        var before = _animatedBefore ?? shown;
        _animatedBefore = shown;

        return latest with { Previous = before, Current = shown };
    }

    /// <summary>
    /// <paramref name="latest"/> with the replica's own ragdolls stepped to its tick and their bones on its snapshot; the pair is the last snapshot shown
    /// and this one. The frame itself without ragdolls (<see cref="Ragdolls"/>).
    /// </summary>
    ReplicaFrame WithRagdolls(ReplicaFrame latest)
    {
        if (Ragdolls is not { } ragdolls) return latest;

        if (latest.Epoch != _ragdollEpoch)
        {
            ragdolls.Reset();
            (_ragdollEpoch, _shownBefore) = (latest.Epoch, null);
        }

        var shown = ragdolls.Take(latest.Current, latest.Previous, ViewEye ?? Camera.Current.Target);
        var before = _shownBefore ?? shown;
        _shownBefore = shown;

        return latest with { Previous = before, Current = shown };
    }

    /// <inheritdoc/>
    public override long CommandTick => Math.Max(_connection.Latest?.Tick ?? 0, _frame.Tick);

    /// <summary>
    /// The world's events as the server sent them, released as the shown tick reaches them.
    /// </summary>
    readonly ReplicaSessionEvents _events;

    /// <inheritdoc/>
    public override ISessionEvents Events => _events;

    /// <summary>
    /// The effects made from the snapshots (null until <see cref="Derive"/>).
    /// </summary>
    ReplicaDerivedEvents? _derived;

    /// <summary>
    /// Makes some sounds and blood marks of the characters in view from the snapshots instead of receiving them from the
    /// server (docs/replication.md "Derived effects"); the game data and the animation library are read when they are loaded.
    /// </summary>
    public void Derive(Func<Meitou.Data.GameDatabase?> database, Func<Meitou.Data.Gameplay.AnimationLibrary?> library)
    {
        _inventoryEcho.Database = database;
        _interactionEcho.Database = database;
        _derived = new ReplicaDerivedEvents(database, library, _events.FeedDerived, _events.Stats.Saw);
        _events.Derives = true;
        _events.WantedChangedByMode();
    }

    /// <summary>
    /// The tick the character <paramref name="id"/> was last shown fighting at; <see cref="long.MinValue"/> for never.
    /// </summary>
    internal long FoughtTick(CharacterId id) => _derived?.FoughtTick(id) ?? long.MinValue;

    /// <summary>
    /// Verification: the server sends the derived kinds too and the derived events are only logged, to be paired with them.
    /// </summary>
    public bool ComparingEvents
    {
        get => _events.Comparing;
        set
        {
            _events.Comparing = value;
            _events.WantedChangedByMode();
        }
    }

    /// <summary>
    /// What the event feed carried, by kind.
    /// </summary>
    public ReplicaEventStats EventStats => _events.Stats;

    /// <summary>
    /// The bytes of the Events segments received so far.
    /// </summary>
    public long EventBytes => _connection.EventBytes;

    #endregion

    #region Commands and clocks

    /// <summary>
    /// The command types that were dropped because a remote seat cannot send them (each is named once in the log).
    /// </summary>
    readonly HashSet<Type> _dropped = [];

    /// <summary>
    /// What this player last asked of the clock in this session (null: nothing yet): the vote its next pause or speed request starts from, ahead of
    /// a snapshot that does not show it yet.
    /// </summary>
    PlayerSeat.ClockRequest? _asked;

    /// <summary>
    /// This player took its vote back (<see cref="Withdraw"/>) and has asked nothing since, whatever an older snapshot still shows of it.
    /// </summary>
    bool _withdrawn;

    /// <summary>
    /// This player asked for the pause it holds while it had no vote: taking the pause back leaves none, not one for a speed it never asked for.
    /// </summary>
    bool _pausedWithoutVote;

    /// <summary>
    /// When the last clock vote or withdrawal (<see cref="_asked"/>, <see cref="_withdrawn"/>) was sent (<see cref="Stopwatch.GetTimestamp"/>), so
    /// the local override yields once the server's snapshot reflects it or the round-trip window passes.
    /// </summary>
    long _voteSentAt;

    /// <summary>
    /// The server's speed and pause as the snapshot says, kept in the clock the interface reads.
    /// </summary>
    public override SimulationClock Simulation { get; }

    /// <summary>
    /// The server's game time as the snapshot says.
    /// </summary>
    public override GameClock Clock { get; }

    /// <summary>
    /// Sends a command to the server unless a remote seat could not send it (a world-wide one: the server derives those; a debug one unless this
    /// connection is an admin's).
    /// </summary>
    public override void Enqueue(SimCommand command)
    {
        if (!MaySend(command))
        {
            if (_dropped.Add(command.GetType())) Console.WriteLine($"replica   {command.GetType().Name} is not sent: a remote seat cannot give it");
            return;
        }

        if (ManagementEcho.ReferencesSyntheticId(command)) return;

        try
        {
            MovePrediction? prediction = null;
            if (command is OrderCommand order)
            {
                prediction = MovePrediction.PlanOrder(order, ServerSnapshot, _frame.Current, _echo, _walkability);
                if (prediction is not null && order is not (TalkOrder or OpenTrade))
                    command = order with { Routes = prediction.Routes };
            }

            _echoedLastInventory = false;
            if (!_connection.Send(command)) return;
            if (command is ShowInventoryCommand show)
            {
                _pinnedCharacters = show.Targets;
                _shown = null;
            }

            if (SeatEcho.Echoes(command)) Echo(command);
            if (ManagementEcho.Echoes(command)) EchoManagement(command);
            if (ProductionEcho.Echoes(command)) EchoProduction(command);
            if (InteractionEcho.Echoes(command)) EchoInteraction(command);
            if (InventoryEcho.Echoes(command)) EchoInventory(command);
            if (command is StopCommand stop)
            {
                _prediction = null;
                if (stop.Characters.Count > 0) foreach (var id in stop.Characters) _walk.Cancel(id);
                else _walk.CancelAll();

                _shown = null;
            }
            else if (command is OrderCommand { Queued: false })
            {
                _prediction = prediction is null ? null : (prediction, _connection.SendPing(), Stopwatch.GetTimestamp());
                // Visual forward walk prediction slid characters in idle pose from standstill (#3741) and onto in-reach pickup targets (#3732);
                // keep corridor routing and path preview while letting authoritative server interpolation drive character motion smoothly.
                _walk.CancelAll();

                _shown = null;
            }
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or NotSupportedException or WireException)
        {
            if (_dropped.Add(command.GetType())) Console.WriteLine($"replica   {command.GetType().Name} is not sent: {e.Message}");
        }
    }

    /// <summary>
    /// Whether this connection may give <paramref name="command"/>: a seat's command or a mod's, or a debug command over an admin's connection.
    /// </summary>
    bool MaySend(SimCommand command) => CommandWire.EntryOf(command.GetType()) is not { } entry
        || entry.Access == CommandAccess.Seat
        || entry.Access == CommandAccess.Debug && MayCheat;

    /// <inheritdoc/>
    public override bool MayCheat => _connection.IsAdmin;

    /// <inheritdoc/>
    internal override bool EchoedLastInventory => _echoedLastInventory;

    /// <inheritdoc/>
    internal override Simulation.Items.HeldItemView? EchoedHeldItem => _inventoryEcho.PredictedHeld;

    /// <summary>
    /// Shows the effect of <paramref name="command"/> at once: the server is pinged right after it, whose answer says which snapshot can show it.
    /// </summary>
    void Echo(SimCommand command)
    {
        _echo.Add(command, _connection.SendPing(), CurrentSnapshot);
        _shown = null;
    }

    /// <summary>
    /// Shows the effect of a squad, faction, building, outpost, or map pin <paramref name="command"/> on the next render frame until the server's
    /// snapshot catches up.
    /// </summary>
    void EchoManagement(SimCommand command)
    {
        if (_managementEcho.Add(command, _connection.SendPing(), CurrentSnapshot)) _shown = null;
    }

    /// <summary>
    /// Shows the effect of a research, crafting, furnace, or job <paramref name="command"/> on the next render frame until the server's snapshot
    /// catches up.
    /// </summary>
    void EchoProduction(SimCommand command)
    {
        if (_productionEcho.Add(command, _connection.SendPing(), CurrentSnapshot)) _shown = null;
    }

    /// <summary>
    /// Shows the effect of a dialogue or trade open/close <paramref name="command"/> on the next render frame until the server's snapshot catches up.
    /// </summary>
    void EchoInteraction(SimCommand command)
    {
        if (_interactionEcho.Add(command, _connection.SendPing(), CurrentSnapshot, _details)) _shown = null;
    }

    /// <summary>
    /// Shows the effect of an inventory or trade <paramref name="command"/> on the next render frame until the server's snapshot catches up.
    /// </summary>
    void EchoInventory(SimCommand command)
    {
        _echoedLastInventory = _inventoryEcho.Add(command, _connection.SendPing(), CurrentSnapshot);
        if (_echoedLastInventory) _shown = null;
    }

    /// <summary>
    /// How long the interface waits for the server to show a command's effect before it takes the server's picture again: the round trip a few times
    /// over plus the observed send interval (so slow-tick / slow-send servers do not prematurely time out echoes) and a margin, within bounds (seconds).
    /// </summary>
    double WaitSeconds => Math.Clamp(3 * (RoundTripSeconds ?? 0) + 4 * _timeline.Interval + 0.5, 0.75, 5);

    /// <inheritdoc/>
    public override double HeldWaitSeconds => Math.Max(1, WaitSeconds);

    /// <summary>
    /// Puts the clocks at what the snapshot's view says.
    /// </summary>
    void TakeClock(ClockView view)
    {
        var mode = view.Mode;
        var speeds = Simulation.Speeds;
        if (mode.Speeds.Count >= 3 && (speeds[1] != mode.Speeds[1] || speeds[2] != mode.Speeds[2])) Simulation.SetFastSpeeds(mode.Speeds[1], mode.Speeds[2]);

        Simulation.RestoreSpeeds(new SimulationClock.SpeedState(mode.Speed, mode.LastSpeed, mode.LastSpeed));
        Simulation.RequestedPause = mode.RequestedPause;
        Simulation.LoadingHold = mode.LoadingHold;
        Clock.SetTotalHours(view.GameHours);
    }

    /// <inheritdoc/>
    public override void RequestSpeed(double speed)
    {
        if (speed == 0) RequestPause();
        else if (OwnVote() is { Paused: false, Forced: false } vote && vote.Speed == speed) Withdraw();
        else Ask(paused: false, speed);
    }

    /// <summary>
    /// An admin forces the clock to <paramref name="speed"/> (0: the pause) over every vote (<see cref="SetTimeScale.Forced"/>); the speed it already
    /// forces takes the force back. A player who is no admin asks as <see cref="RequestSpeed"/> does.
    /// </summary>
    public void RequestForcedSpeed(double speed)
    {
        if (!MayCheat)
        {
            RequestSpeed(speed);
            return;
        }

        bool paused = speed == 0;
        if (OwnVote() is { Forced: true } vote && vote.Paused == paused && (paused || vote.Speed == speed)) Withdraw();
        else Ask(paused, paused ? OwnSpeed : speed, forced: true);
    }

    /// <summary>
    /// Holds the pause. Nothing from a player who is no admin in free clans: the server takes the pause out of the request (<c>CommandGate</c>), which
    /// would leave a vote for a speed.
    /// </summary>
    public override void RequestPause()
    {
        if (CurrentSnapshot.Viewer.Mode != PlayerMode.FreeClans || MayCheat) Ask(paused: true, OwnSpeed);
    }

    /// <summary>
    /// Takes back this player's pause, or holds the pause, whatever the others ask: the world stays paused while any other player holds it. The vote
    /// it had before the pause stands again: its speed, or none.
    /// </summary>
    public override void RequestTogglePause()
    {
        if (OwnVote() is not { Paused: true }) RequestPause();
        else if (_pausedWithoutVote) Withdraw();
        else Ask(paused: false, OwnSpeed);
    }

    /// <summary>
    /// This player's vote on the clock: what it last asked in this session, else what the snapshot shows of its seat; null when it never asked or took
    /// its vote back.
    /// </summary>
    PlayerSeat.ClockRequest? OwnVote()
    {
        if (_withdrawn) return null;
        if (_asked is not null) return _asked;

        return SnapshotVote(CurrentSnapshot);
    }

    /// <summary>
    /// This seat's clock vote as <paramref name="snapshot"/> shows it, or null when the seat holds none.
    /// </summary>
    static PlayerSeat.ClockRequest? SnapshotVote(WorldSnapshot snapshot)
    {
        int seat = snapshot.Viewer.SeatId;
        foreach (var vote in snapshot.Clock.Votes)
        {
            if (vote.Seat == seat) return new(vote.Paused, vote.Speed) { Forced = vote.Forced };
        }

        return null;
    }

    /// <summary>
    /// Lets go of the local clock-vote override (<see cref="_asked"/>, <see cref="_withdrawn"/>) once <paramref name="snapshot"/> reflects it or
    /// the round-trip window has passed, so a server-side withdrawal (such as the idle 1x timeout) takes effect for the next click.
    /// </summary>
    void SettleVote(WorldSnapshot snapshot)
    {
        if (!_withdrawn && _asked is null) return;

        var live = SnapshotVote(snapshot);
        bool matched = _withdrawn ? live is null : Equals(live, _asked);
        if (matched || Stopwatch.GetElapsedTime(_voteSentAt).TotalSeconds > WaitSeconds) (_asked, _withdrawn) = (null, false);
    }

    /// <summary>
    /// The speed this player asks for (kept through its pause): its vote's, else the speed the others ask for, else the clock's last running
    /// speed.
    /// </summary>
    double OwnSpeed => OwnVote()?.Speed ?? VotedSpeed(CurrentSnapshot.Clock) ?? Simulation.LastNonZeroSpeed;

    /// <summary>
    /// The speed the votes of <paramref name="clock"/> set: an admin's forced one, else the slowest; null when nobody asks. Not the clock's own
    /// speed, which a loaded server holds under what was asked (<see cref="LoadSpeedLimit"/>): a pause would turn that into this player's vote.
    /// </summary>
    static double? VotedSpeed(ClockView clock)
    {
        double? slowest = null;
        foreach (var vote in clock.Votes)
        {
            if (vote.Forced) return vote.Speed;

            if (!(vote.Speed >= slowest)) slowest = vote.Speed;
        }

        return slowest;
    }

    /// <summary>
    /// Asks the server for <paramref name="paused"/> at <paramref name="speed"/> (<see cref="SetTimeScale"/>), the seat's whole vote; an admin's
    /// <paramref name="forced"/> one sets the clock over every other.
    /// </summary>
    void Ask(bool paused, double speed, bool forced = false)
    {
        var before = OwnVote();
        if (paused && before is not { Paused: true }) _pausedWithoutVote = before is null;
        (_asked, _withdrawn, _voteSentAt) = (new(paused, speed) { Forced = forced }, false, Stopwatch.GetTimestamp());
        Enqueue(new SetTimeScale(paused, speed) { Forced = forced, Tick = CommandTick });
    }

    /// <summary>
    /// Takes this player's vote back (its own speed pressed again): it asks the clock for nothing, and the other players' votes set it.
    /// </summary>
    void Withdraw()
    {
        (_asked, _withdrawn, _voteSentAt) = (null, true, Stopwatch.GetTimestamp());
        Enqueue(new SetTimeScale(false, Simulation.LastNonZeroSpeed) { Withdraw = true, Tick = CommandTick });
    }

    /// <inheritdoc/>
    public override bool PausesForWindows => false;

    /// <summary>
    /// No menu or build mode holds the server's game (a shared game is not paused for one player's window); the flag reads false.
    /// </summary>
    public override bool MenuPauseRequested
    {
        get => false;
        set { }
    }

    /// <summary>
    /// The pause and speed keys ask the server for the speed.
    /// </summary>
    protected override void TakeClockActions(ActionState actions)
    {
        if (actions.Pressed(InputAction.Pause) && (!MayCheat || CurrentSnapshot.Rules.AdminPauseKey)) RequestTogglePause();
        if (actions.Pressed(InputAction.Speed1)) RequestSpeed(1);
        if (actions.Pressed(InputAction.Speed2)) RequestSpeed(Simulation.Speeds[1]);
        if (actions.Pressed(InputAction.Speed3)) RequestSpeed(Simulation.Speeds[2]);
        if (actions.Pressed(InputAction.TimeFaster)) RequestSpeed(Simulation.Speeds.FirstOrDefault(s => s > OwnSpeed, Simulation.Speeds[^1]));
        if (actions.Pressed(InputAction.TimeSlower)) RequestSpeed(Simulation.Speeds.LastOrDefault(s => s < OwnSpeed, Simulation.Speeds[0]));
    }

    #endregion

    #region Seat interest

    /// <summary>
    /// The least seconds between interest messages.
    /// </summary>
    const double InterestEvery = 0.05;

    /// <summary>
    /// The message last sent.
    /// </summary>
    SeatInterestMessage? _sent;

    /// <summary>
    /// The clock the last message was sent at (<see cref="Stopwatch.GetTimestamp"/>).
    /// </summary>
    long _sentAt;

    /// <summary>
    /// Whether something that is not part of the message changed that the server should hear of at once.
    /// </summary>
    bool _interestDue;

    /// <summary>
    /// Backing list for <see cref="ShownMachines"/>.
    /// </summary>
    IReadOnlyList<string> _shownMachines = [];

    /// <inheritdoc/>
    public override CharacterId Pointed { get; set; } = CharacterId.None;

    /// <inheritdoc/>
    public override Vector3? HighlightCentre { get; set; }

    /// <inheritdoc/>
    public override IReadOnlyList<string> ShownMachines
    {
        get => _shownMachines;
        set
        {
            if (_shownMachines.SequenceEqual(value)) return;

            _shownMachines = value;
            _shown = null;
        }
    }

    /// <inheritdoc/>
    public override bool AllSelectedGrids { get; set; }

    /// <inheritdoc/>
    public override Vector3? ViewEye { get; set; }

    /// <inheritdoc/>
    public override IReadOnlySet<string>? ShownInteriors { get; set; }

    /// <inheritdoc/>
    public override bool StorageLevelsApply { get; set; } = true;

    /// <inheritdoc/>
    public override Func<(float Near, float Gigantic)?>? NearReach { get; set; }

    /// <inheritdoc/>
    public override bool FormationDrag { get; set; }

    /// <inheritdoc/>
    public override bool SquadFormations { get; set; }

    /// <summary>
    /// Sends the interest message when it differs from the last one (at most every <see cref="InterestEvery"/> seconds, except open machine/grid
    /// changes which go out immediately).
    /// </summary>
    void SendInterest()
    {
        bool urgent = _sent is null
            || AllSelectedGrids != _sent.AllSelectedGrids
            || !_shownMachines.SequenceEqual(_sent.ShownMachines);
        if (!urgent && Stopwatch.GetElapsedTime(_sentAt).TotalSeconds < InterestEvery) return;

        var message = InterestNow();
        if (!urgent && message.Says(_sent) && !_interestDue) return;

        // Retry a full send queue. The first update also tells the server that the view is ready.
        if (!_connection.Send(message)) return;

        (_sent, _sentAt, _interestDue) = (message, Stopwatch.GetTimestamp(), false);
    }

    /// <summary>
    /// What the seat looks at and wants now.
    /// </summary>
    SeatInterestMessage InterestNow()
    {
        var near = NearReach?.Invoke();
        var view = ViewEye ?? Camera.Current.Target;
        return new SeatInterestMessage(view, Pointed, HighlightCentre, ShownMachines, AllSelectedGrids, ShownInteriors, near?.Near ?? 0,
            near?.Gigantic ?? 0, FormationDrag, SquadFormations, _events.ServerWanted)
        {
            HighlightReach = HighlightReach,
            VoiceMuted = VoiceMuted,
        };
    }

    #endregion

    #region Host settings and answers

    /// <summary>
    /// The seconds between the Faction tab's questions while it is open.
    /// </summary>
    const double FactionInfoEvery = 1;

    /// <summary>
    /// When the Faction tab's lists were asked for last (<see cref="Stopwatch.GetTimestamp"/>).
    /// </summary>
    long _askedAt;

    /// <inheritdoc/>
    public override IWalkability Walkability => _walkability;

    /// <inheritdoc/>
    public override bool InsideCutRoom(Vector3 at) => false;

    /// <summary>
    /// The server's Luckyren rule; a write is ignored.
    /// </summary>
    public override bool Luckyren
    {
        get => CurrentSnapshot.Rules.Luckyren;
        set { }
    }

    /// <summary>
    /// A server rule: ignored.
    /// </summary>
    public override int GroundItemLimit
    {
        set { }
    }

    /// <summary>
    /// The server's own setting: ignored.
    /// </summary>
    public override bool InteriorLampsAllDay
    {
        set { }
    }

    /// <inheritdoc/>
    public override (IReadOnlyList<FactionInfoLine> Contracts, IReadOnlyList<FactionInfoLine> Events) FactionInfo(Func<int, string?> factionName)
    {
        if (Stopwatch.GetElapsedTime(_askedAt).TotalSeconds >= FactionInfoEvery)
        {
            _askedAt = Stopwatch.GetTimestamp();
            _connection.AskFactionInfo();
        }

        return _connection.FactionInfo ?? ([], []);
    }

    /// <inheritdoc/>
    public override bool ThievesGuildMember => _connection.ThievesGuildMember;

    #endregion
}
