using System.Numerics;
using Meitou.Data.Characters;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Publishing;
using Meitou.Simulation.Weather;

namespace Meitou.Simulation;

/// <summary>
/// The world's publish: the partitions, the snapshot buffers and the character views the host draws.
/// </summary>
public sealed partial class World
{
    #region Partitions

    /// <summary>
    /// The partition <paramref name="i"/> of the parallel phases.
    /// </summary>
    internal Partition PartitionAt(int i) => _phaseSlots[i];

    /// <summary>
    /// The effect buffer of partition <paramref name="i"/>.
    /// </summary>
    internal EffectBuffer BufferAt(int i) => _buffers[i];

    #endregion

    #region Snapshot buffers

    /// <summary>
    /// Slots a publish job takes at a time: the characters are made on the worker pool, each one reading only the tick's state. Small enough that
    /// a few hundred characters still spread over the workers.
    /// </summary>
    const int PublishChunk = 64;

    /// <summary>
    /// The points the characters look at this publish, by slot (<see cref="Movement.LookTargets"/>; read by the fills, not hashed).
    /// </summary>
    readonly Dictionary<int, Vector3> _looks = [];

    /// <summary>
    /// Per-thread scratch list for <see cref="WatchersOf"/> so sneaking characters with no active watchers allocate nothing.
    /// </summary>
    [ThreadStatic]
    static List<WatcherView>? s_watcherScratch;

    /// <summary>
    /// Points the control channel's <c>look</c> command has characters look at, over their tasks' (a debug aid for head turning captures; not hashed
    /// or saved).
    /// </summary>
    public System.Collections.Concurrent.ConcurrentDictionary<CharacterId, Vector3> DebugLooks { get; } = new();

    /// <summary>
    /// A set of character snapshots the publish fills in place: one object per slot, reused tick after tick. Four of them: the shown pair
    /// (<see cref="Snapshot"/> and <see cref="PreviousSnapshot"/>) stays untouched while the next ticks, run ahead, publish twice into the other two
    /// (docs/simulation.md "Snapshots").
    /// </summary>
    sealed class SnapshotBuffer
    {
        /// <summary>
        /// Per slot, the snapshot this publish shows: the object the buffer filled (<see cref="Own"/>, else <see cref="Spare"/>), or the last
        /// publish's for a character the far cadence skipped.
        /// </summary>
        public CharacterSnapshot?[] Slots = [];
        /// <summary>
        /// Per slot, the object this buffer fills and its spare (swapped in while another buffer still shows the own one).
        /// </summary>
        public CharacterSnapshot?[] Own = [], Spare = [];
        /// <summary>
        /// The living characters' snapshots in slot order, the published list.
        /// </summary>
        public readonly List<CharacterSnapshot> List = [];
    }

    /// <summary>
    /// How many buffers the ring has: the one a publish fills is none of the shown pair and the one before it, so a publish's buffer is filled
    /// again by the publish this many after it (<see cref="Replication.ReplicationCapture.IsIntact"/> reads the characters beside later ticks on
    /// that).
    /// </summary>
    internal const int SnapshotSets = 4;

    /// <summary>
    /// The buffers the publishes take in turn (<see cref="SnapshotBuffer"/>).
    /// </summary>
    readonly SnapshotBuffer[] _snapshotRing = [.. Enumerable.Range(0, SnapshotSets).Select(static _ => new SnapshotBuffer())];

    /// <summary>
    /// The jobs arrays the snapshots hand out, kept per slot while unchanged (<see cref="FillOrders"/>).
    /// </summary>
    readonly SlotArrays<Production.PermaJob> _publishedJobs = new();

    /// <summary>
    /// The stuck-bolt arrays the snapshots hand out, kept per slot while unchanged (<see cref="FillIdentity"/>).
    /// </summary>
    readonly SlotArrays<StuckBolt> _publishedBolts = new();

    /// <summary>
    /// The <see cref="Tick"/> at which <see cref="Publish"/> last ran (-1 before the first publish), so far-cadence reuse only skips slots that
    /// have not stepped since the previous publish.
    /// </summary>
    long _lastPublishedTick = -1;

    /// <summary>
    /// The buffers <see cref="Snapshot"/>, <see cref="PreviousSnapshot"/> and the snapshot before that were filled from (null:
    /// <see cref="WorldSnapshot.Empty"/>).
    /// </summary>
    SnapshotBuffer? _shownBuffer, _previousBuffer, _olderBuffer;

    /// <summary>
    /// The other factions' squads the world map shows (<see cref="WorldSnapshot.MapSquads"/>).
    /// </summary>
    readonly Population.MapSquads _mapSquads = new();

    /// <summary>
    /// Population and occupation figures for world map tooltips (<see cref="WorldSnapshot.MapPlacePopulations"/>).
    /// </summary>
    readonly Population.MapPlacePopulations _mapPlacePopulations = new();
    /// <summary>
    /// <see cref="_mapPlacePopulations"/> as a server publishes it: a count over every town and camp, for the map's tooltips.
    /// </summary>
    readonly SlowView<IReadOnlyList<Population.MapPlacePopulation>> _slowMapPlaces = new(phase: 0, every: 30);
    /// <summary>
    /// The benches' smiths (<see cref="Production.ProductionSystem.SmithsView"/>) as a server publishes them.
    /// </summary>
    readonly SlowView<IReadOnlyDictionary<string, Production.CraftSmithView>> _slowSmiths = new(phase: 1);
    /// <summary>
    /// <see cref="ShopListings"/> as a server publishes them.
    /// </summary>
    readonly SlowView<IReadOnlyList<Trading.PlayerShopListing>> _slowShopListings = new(phase: 2);
    /// <summary>
    /// <see cref="ShopSignList"/> as a server publishes it.
    /// </summary>
    readonly SlowView<IReadOnlyList<Trading.ShopSignPlacement>> _slowShopSigns = new(phase: 4);
    /// <summary>
    /// <see cref="Locks.FixtureRegistry.ContainerSpots"/> as a server publishes them: every container's lock is looked at for it.
    /// </summary>
    readonly SlowView<IReadOnlyList<Locks.ContainerSpot>> _slowContainers = new(phase: 3, every: 4);

    /// <summary>
    /// The containers a take by the player's faction would steal from (<see cref="WorldSnapshot.TheftContainers"/>), kept between publishes.
    /// </summary>
    readonly Crime.TheftContainerView _theftContainers = new();

    /// <summary>
    /// The buffer's object to fill for slot <paramref name="i"/>: never one another buffer of the ring still shows (a far character's object is
    /// shared across publishes and the render thread may be reading it). The two the buffer owns alternate; one more is made only when both are shown
    /// elsewhere.
    /// </summary>
    CharacterSnapshot Fresh(SnapshotBuffer buffer, int i)
    {
        ref var own = ref buffer.Own[i];
        if (own is null || !ShownElsewhere(buffer, own, i)) return own ??= new();

        ref var spare = ref buffer.Spare[i];
        if (spare is not null && ShownElsewhere(buffer, spare, i)) spare = null;

        (own, spare) = (spare ?? new(), own);
        return own;
    }

    /// <summary>
    /// Whether another buffer of the ring shows <paramref name="s"/> at slot <paramref name="i"/>.
    /// </summary>
    bool ShownElsewhere(SnapshotBuffer buffer, CharacterSnapshot s, int i)
    {
        foreach (var b in _snapshotRing)
            if (b != buffer && i < b.Slots.Length && ReferenceEquals(b.Slots[i], s)) return true;

        return false;
    }

    /// <summary>
    /// Keeps <see cref="PreviousSnapshot"/> across a publish (a paused publish, loading): its buffer stays out of the ring with it.
    /// </summary>
    void KeepPrevious(WorldSnapshot previous, SnapshotBuffer? buffer) => (PreviousSnapshot, _previousBuffer) = (previous, buffer);

    #endregion

    #region Publish

    /// <summary>
    /// The facts of one publish every viewer's fills share (<see cref="Fill"/>).
    /// </summary>
    /// <param name="Aggro">The senses: the threat to each character and the stealth KO's spotted test.</param>
    /// <param name="Talk">The dialogue system, for the trader flag.</param>
    /// <param name="Combat">The fights.</param>
    /// <param name="BodyConstants">The body system's constants.</param>
    /// <param name="Population">The population data.</param>
    /// <param name="ModJobs">The code mods' job types and their names (<see cref="SimulationExtensions.JobTypes"/>; null: none), for the Goal
    /// line.</param>
    /// <param name="Player">The player system (for unstuck progress bars; null when absent).</param>
    internal readonly record struct PublishFacts(AggroSystem? Aggro, Dialogue.DialogueSystem? Talk, Combat.CombatSystem? Combat,
        GameConstants? BodyConstants, PopulationData? Population,
        IReadOnlyDictionary<Data.Gameplay.Ai.TaskType, string>? ModJobs, PlayerSystem? Player);

    /// <summary>
    /// What one viewer's fills read of its seat (<see cref="FillSeat"/>, <see cref="FillFaction"/>): who it is and the figures its selection sets.
    /// </summary>
    /// <param name="Viewer">The viewer: <see cref="Player"/> for the host's own publish, any seat's view for a server's
    /// (<see cref="PlayerRoster.ViewOf"/>).</param>
    /// <param name="KoSlot">The selection's first member that could knock someone out from behind (-1: none).</param>
    /// <param name="LeadSlot">The selection's lead (-1: none).</param>
    /// <param name="Pointed">The character under the viewer's pointer.</param>
    /// <param name="OwnerSlot">The inventory window's default character (<see cref="InventoryOwnerSlot"/>; -1: none).</param>
    /// <param name="Trade">The trade the viewer's snapshot shows, for the inventory of its held customer.</param>
    /// <param name="AllSelectedGrids">Every selected character gets its grid (<see cref="PlayerState.AllSelectedGrids"/>).</param>
    /// <param name="Highlight">The camera focus outlined by the Highlight key (<see cref="PlayerState.HighlightCentre"/>), null when released.</param>
    /// <param name="Talk">What the context menu and pointer ask about the NPCs the viewer shows (<see cref="TalkViews"/>), asked once here: the fills
    /// only read it.</param>
    internal readonly record struct ViewerFacts(PlayerState Viewer, int KoSlot, int LeadSlot, CharacterId Pointed, int OwnerSlot,
        Trading.TradeView? Trade, bool AllSelectedGrids, Vector3? Highlight, TalkViews Talk)
    {
        /// <summary>
        /// The viewer has a knock-out attacker distinct from the target.
        /// </summary>
        internal bool HasOtherAttacker(int slot) => KoSlot >= 0 && KoSlot != slot;
    }

    /// <summary>
    /// True on a headless dedicated server with no local player on seat 0: <see cref="Publish"/> fills only <see cref="SnapshotBucket.Public"/>
    /// members and skips seat 0's faction/seat views that replication discards.
    /// </summary>
    internal bool PublicOnlyPublish { get; set; }

    /// <summary>
    /// The slot-indexed character snapshots of the latest publish (<see cref="_shownBuffer"/>), shared by <see cref="Replication.ReplicationParts"/>
    /// to avoid allocating a per-send LOH array.
    /// </summary>
    internal CharacterSnapshot?[] ShownSlots => _shownBuffer?.Slots ?? [];

    /// <summary>
    /// Whether the last publish was of a tick already published: a paused game's, after a command. What a server keeps between publishes is made
    /// again then, as no later tick brings it up to date.
    /// </summary>
    internal bool RepeatedPublish { get; private set; }

    /// <summary>
    /// Ensures <see cref="Snapshot"/> reflects the current <see cref="Tick"/> when publishing was deferred on a dedicated server.
    /// </summary>
    internal void EnsurePublished(TickProfile? prof = null)
    {
        if (_lastPublishedTick != Tick || ReferenceEquals(Snapshot, WorldSnapshot.Empty))
            Publish(prof, farShared: true, views: true);
    }

    /// <summary>
    /// Builds the <see cref="WorldSnapshot"/> of the tick that just ended from the state it left in <see cref="CharacterTable.Previous"/>, as the
    /// first player (<see cref="Player"/>) sees it.
    /// </summary>
    /// <param name="farShared">A tick's publish: a character the far cadence skipped this tick (<see cref="Steps"/>) is published as the last publish
    /// had it, the same object.</param>
    /// <param name="views">False: only what the host interpolates from is new (the characters, the projectiles); the other views are the last
    /// snapshot's (<see cref="MotionOf"/>).</param>
    internal void Publish(TickProfile? prof = null, bool farShared = false, bool views = true)
    {
        RepeatedPublish = _lastPublishedTick == Tick;
        int count = Characters.HighWater;
        var viewer = Player;
        _production?.EnsureDoorBuildings(this);
        var facts = SharedFacts();
        var buffer = Array.Find(_snapshotRing, b => b != _shownBuffer && b != _previousBuffer && b != _olderBuffer)!;

        if (buffer.Slots.Length < count)
        {
            Array.Resize(ref buffer.Slots, count);
            Array.Resize(ref buffer.Own, count);
            Array.Resize(ref buffer.Spare, count);
        }

        _publishedJobs.Reserve(count);
        _publishedBolts.Reserve(count);
        bool publicOnly = PublicOnlyPublish;
        ViewerFacts viewerFacts = default;
        if (!publicOnly)
        {
            var trade = views ? _trades?.PublishTrade(this, viewer.Seat) : Snapshot.Trade;
            viewerFacts = ViewerFactsOf(viewer, trade);
            _publishedPointed = viewerFacts.Pointed;
            _publishedAllGrids = viewerFacts.AllSelectedGrids;
            _publishedHighlight = viewerFacts.Highlight;
        }
        else
        {
            _publishedPointed = CharacterId.None;
            _publishedAllGrids = false;
            _publishedHighlight = null;
        }

        _publishedClockMode = ClockMode;
        _publishedFocusZone = _production?.FocusZone(this);
        Movement.LookTargets.Gather(this, _looks);

        var list = PublishCharacters(buffer, count, facts, viewerFacts, publicOnly, farShared);
        prof?.Part("publish characters");   // F12, in a tick only (a paused publish has no lap to measure from)

        (_olderBuffer, _previousBuffer, _shownBuffer) = (_previousBuffer, _shownBuffer, buffer);
        PreviousSnapshot = Snapshot;
        Snapshot = !views ? MotionOf(list)
            : publicOnly ? PublicViewsOf(list, facts.Population)
            : SnapshotOf(list, in facts, in viewerFacts);
        (_publishedFacts, _publishedParts) = (facts, null);
        _lastPublishedTick = Tick;
        Volatile.Write(ref _publishSerial, _publishSerial + 1);
        prof?.Part("publish views");
    }

    /// <summary>
    /// Fills the current slots in parallel and collects the shown characters in slot order.
    /// </summary>
    List<CharacterSnapshot> PublishCharacters(SnapshotBuffer buffer, int count, PublishFacts facts, ViewerFacts viewerFacts,
        bool publicOnly, bool farShared)
    {
        var slots = buffer.Slots;

        // A character the far cadence skipped since the last publish has not changed: the last publish's object stands for it again
        // (docs/simulation.md "Far cadence").
        var kept = farShared ? _shownBuffer?.Slots : null;
        long lastPublished = _lastPublishedTick;
        ParallelFor((count + PublishChunk - 1) / PublishChunk, chunk =>
        {
            var state = Characters.Previous;

            for (int i = chunk * PublishChunk, end = Math.Min(count, i + PublishChunk); i < end; i++)
            {
                if (!Shown(state, i))
                {
                    slots[i] = null;
                    continue;
                }

                if (kept is not null && !Steps(i) && lastPublished >= 0 && _steps.SteppedBefore(i, lastPublished)
                    && i < kept.Length && kept[i] is { } last && last.Id == new CharacterId(i, state[i].Generation)
                    && last.Dormant == state[i].Dormant)
                {
                    slots[i] = last;
                    continue;
                }

                if (publicOnly) FillPublicOnly(slots[i] = Fresh(buffer, i), i, in facts);
                else Fill(slots[i] = Fresh(buffer, i), i, in facts, in viewerFacts);
            }
        });

        // The workers cleared every hidden slot, so collection need not read the character table again.
        var list = buffer.List;
        list.Clear();
        for (int i = 0; i < count; i++)
        {
            if (slots[i] is { } shown) list.Add(shown);
        }

        return list;
    }

    /// <summary>
    /// The facts every viewer's fills share this publish.
    /// </summary>
    PublishFacts SharedFacts()
    {
        var bodies = SystemOf<BodySystem>();
        var population = SystemOf<PopulationSystem>()?.Data;

        return new PublishFacts(SystemOf<AggroSystem>(), SystemOf<Dialogue.DialogueSystem>(), SystemOf<Combat.CombatSystem>(), bodies?.Constants,
            population, Extensions()?.JobTypes, SystemOf<PlayerSystem>());
    }

    /// <summary>
    /// What <paramref name="viewer"/>'s fills read of its seat this publish: its selection's lead and knock-out member, its pointer and the trade
    /// its snapshot shows.
    /// </summary>
    internal ViewerFacts ViewerFactsOf(PlayerState viewer, Trading.TradeView? trade)
    {
        var (koSlot, leadSlot) = SelectionSlots(viewer);

        var pointed = viewer.Pointed;
        var highlight = viewer.HighlightCentre;

        return new ViewerFacts(viewer, koSlot, leadSlot, pointed, InventoryOwnerSlot(viewer), trade, viewer.AllSelectedGrids, highlight,
            TalkViews.Of(this, viewer, pointed, highlight));
    }

    /// <summary>
    /// The snapshot of a tick the host only interpolates from (a frame's second-to-last, docs/simulation.md "Snapshots"): the characters and the
    /// projectiles of the tick, every other view the last snapshot's.
    /// </summary>
    WorldSnapshot MotionOf(List<CharacterSnapshot> list)
    {
        var extras = PublishExtras();

        return Snapshot with
        {
            Tick = Tick,
            Characters = list,
            Projectiles = _projectiles?.PublishProjectiles() ?? [],
            Extras = extras,
            ModExtras = ModExtrasOf(extras),
            Clock = RuleViews.Clock(),
        };
    }

    /// <summary>
    /// What each <see cref="ISnapshotSource"/> publishes with this tick, in the systems' order (a mod's that throws is stopped and left out). The
    /// mods' own views, built from the world as the mod sees it: they are not split per seat (<see cref="SnapshotBucket.Host"/>).
    /// </summary>
    IReadOnlyList<object> PublishExtras()
    {
        var sources = SystemsOf<ISnapshotSource>();
        if (sources.Length == 0) return [];

        var list = new List<object>(sources.Length);
        foreach (var source in sources)
        {
            int index = _systems.IndexOf(source);
            if (ModFaults.IsStopped(index)) continue;

            try
            {
                using var setup = BeginCharacterSetup();
                if (source.Publish(this) is { } view) list.Add(view);
                setup.Complete();
            }
            catch (Exception e) when (ModFaults.IsMod(index))
            {
                ModFaults.Fault(index, "publishing", e);
            }
        }

        return list;
    }

    /// <summary>
    /// The viewer's selection slots the context figures are against: its first member that could knock someone out from behind (the stealth KO
    /// chances) and its lead (the kidnap chances); -1 for none.
    /// </summary>
    (int Ko, int Lead) SelectionSlots(PlayerState viewer)
    {
        var table = Characters;

        // The selection's first member that could knock someone out from behind: the stealth KO chances are against it.
        int koSlot = -1;

        foreach (var s in viewer.Selection)
        {
            if (table.TryResolveNext(s, out int k) && table.Cold(k) is { } c && Carrying.CarrySystem.CanKnockOut(c))
            {
                koSlot = k;
                break;
            }
        }

        // The selection's lead: the kidnap chances are against it.
        int leadSlot = -1;

        foreach (var s in viewer.Selection)
        {
            if (table.TryResolveNext(s, out int l))
            {
                leadSlot = l;
                break;
            }
        }

        return (koSlot, leadSlot);
    }

    /// <summary>
    /// The viewer's selected character with the lowest slot (as <see cref="ViewedBy"/> counts one selected), -1 for none: the snapshot lists the
    /// characters by slot, and the host's inventory window shows the first selected one it finds unless a selected looter opened a window.
    /// </summary>
    int InventoryOwnerSlot(PlayerState viewer)
    {
        var table = Characters;
        var state = table.Previous;
        int owner = -1;

        foreach (var s in viewer.Selection)
        {
            int k = s.Slot;
            bool listed = (uint)k < (uint)state.Length && state[k].Alive && state[k].Generation == s.Generation;
            if (listed && (owner < 0 || k < owner) && table.Cold(k) is { IsPlayer: true }) owner = k;
        }

        return owner;
    }

    /// <summary>
    /// The world's snapshot of the tick over the published <paramref name="list"/> as <paramref name="vf"/>'s viewer sees it: the public views
    /// (<see cref="PublicViewsOf"/>), then the viewer's faction's (<see cref="FactionViewsOf"/>) and seat's (<see cref="SeatViewsOf"/>) on top.
    /// </summary>
    WorldSnapshot SnapshotOf(List<CharacterSnapshot> list, in PublishFacts f, in ViewerFacts vf)
    {
        var machines = MachineViews(vf.Viewer);
        var publicViews = PublicViewsOf(list, f.Population);
        var faction = FactionViewsOf(vf.Viewer.Seat.Faction);
        var seat = SeatViewsOf(in vf, machines, f.Combat);

        return publicViews.WithViewer(faction, seat);
    }

    /// <summary>
    /// The views every viewer gets alike (<see cref="SnapshotBucket.Public"/>): the characters, the projectiles and the world's buildings, fixtures,
    /// ground items and the machines' version. The members of the other buckets hold their neutral values.
    /// </summary>
    WorldSnapshot PublicViewsOf(List<CharacterSnapshot> list, PopulationData? population)
    {
        RefreshPublicMachines();
        return WorldViewsOf(list, population) with
        {
            Epoch = Epoch,
            Clock = RuleViews.Clock(),
            Rules = RuleViews.Rules(population),
            RulesRevision = RuleViews.RulesRevision,
            HumanFactions = FactionViews.Humans(population),
            Players = FactionViews.Players(),
            FactionDirectory = FactionViews.Directory(population),
            Treaties = FactionViews.Treaties,
            Coalitions = FactionViews.Coalitions,
            ActiveWars = FactionViews.ActiveWars,
            FactionsRevision = FactionViews.FactionsRevision,
            WeatherRegions = GroundViews.WeatherRegions(),
            WeatherRegionsRevision = GroundViews.WeatherRegionsRevision,
            ForcedWeatherId = ForcedWeatherId,
            ForcedWeatherRevision = ForcedWeatherRevision,
            HazardZones = GroundViews.HazardZones(),
            HazardZonesRevision = GroundViews.HazardZonesRevision,
            TerrainPatches = GroundViews.TerrainPatches,
            TerrainPatchesRevision = GroundViews.TerrainPatchesRevision,
            MapPatches = GroundViews.MapPatches(),
            MapPatchesRevision = GroundViews.MapPatchesRevision,
            MapOrigin = GroundViews.MapOrigin,
            MapOriginShiftSeq = GroundViews.MapOriginShiftSeq,
            MapOriginCameraOffset = GroundViews.MapOriginCameraOffset,
            MapFeatureEdits = GroundViews.MapFeatureEdits,
            MapFeatureEditsRevision = GroundViews.MapFeatureEditsRevision,
            FogVolumeEdits = GroundViews.FogVolumeEdits,
            FogVolumeEditsActive = GroundViews.FogVolumeEditsActive,
            FogVolumeEditsRevision = GroundViews.FogVolumeEditsRevision,
            LevelBuildings = LevelViews.States(population),
            LevelBuildingsRevision = LevelViews.Revision,
            PlayedTownBuildings = Fixtures.PlayedProperties(this),
            HouseListings = HouseMarket.Published(this, population),
            PlayerShops = _slowShopListings.Of(this, () => ShopListings.Published(this, population)),
            ShopSigns = _slowShopSigns.Of(this, () => ShopSignList.Published(this, population)),
            HouseListingsRevision = HouseMarket.Revision,
            Sites = LevelViews.Sites,
            NavShapes = GroundViews.NavShapes,
            NavShapesRevision = GroundViews.NavShapesRevision,
        };
    }

    /// <summary>
    /// The public views of the world's own things: the characters, the projectiles, the buildings, fixtures and ground items.
    /// </summary>
    WorldSnapshot WorldViewsOf(List<CharacterSnapshot> list, PopulationData? population)
    {
        var extras = PublishExtras();

        return new WorldSnapshot(Tick, list)
        {
            Projectiles = _projectiles?.PublishProjectiles() ?? [],
            Extras = extras,
            ModExtras = ModExtrasOf(extras),
            Speech = PublishSpeech(),
            Buildings = Buildings.Published(this),
            CarrierFloors = CarrierSpaces.Floors,
            BuildingsRevision = Buildings.Revision,
            NestBuildings = NestBuildings.Published(),
            NestMeshes = NestBuildings.Meshes(),
            NestBuildingsRevision = NestBuildings.Revision,
            Ruins = Fixtures.PublishedRuins(),
            RuinsRevision = Fixtures.RuinsRevision,
            TownBuildingConditions = Fixtures.PublishedConditions(),
            EmptiedHouses = Fixtures.PublishedEmptied(),
            EmptiedHousesRevision = Fixtures.EmptiedRevision,
            GroundItems = GroundItems.Published(),
            GroundItemsRevision = GroundItems.Revision,
            Doors = Fixtures.PublishedDoors(this),
            Containers = _slowContainers.Of(this, () => Fixtures.ContainerSpots),
            TheftContainers = _theftContainers.Of(this),
            Beds = Fixtures.BedSpots,
            Dummies = Fixtures.TrainingSpots,
            Seats = Fixtures.SeatSpots,
            Cages = Fixtures.CageSpots(Characters, Offline),
            DoorPicks = Fixtures.DoorPicks,
            MachinesVersion = Machines.Version,
            Outposts = _production?.OutpostView(this) ?? [],
            WorkSites = _production?.WorkSitesView(this) ?? [],
            MapSquads = _mapSquads.Published(this),
            MapPlacePopulations = _slowMapPlaces.Of(this, () => _mapPlacePopulations.Published(this)),
            Smiths = _slowSmiths.Of(this, () => _production?.SmithsView(this) ?? Snapshot.Smiths),
        };
    }

    /// <summary>
    /// The views of the faction <paramref name="faction"/> (<see cref="SnapshotBucket.Faction"/>): what its players know and own, its research and
    /// its squads. In a snapshot's other members they hold their neutral values. Made in two halves (docs/replication.md "Snapshot members"): the
    /// members whose makers keep caches (<see cref="CachedFactionViewsOf"/>), then the ones that only read
    /// (<see cref="ScanFaction"/>).
    /// </summary>
    internal WorldSnapshot FactionViewsOf(PlayerFaction faction)
    {
        var census = FactionCensus.Of(this, [faction])[faction];
        var views = CachedFactionViewsOf(faction, census);

        return views.Finish(ScanFaction(faction, census, _tutorialScratch));
    }

    /// <summary>
    /// Captures the members whose makers keep caches, with the heads <paramref name="census"/> counted for <paramref name="faction"/>.
    /// Each worker reads its own faction after the tick thread has prepared the shared inputs.
    /// </summary>
    internal CachedFactionViews CachedFactionViewsOf(PlayerFaction faction, FactionCensus census)
    {
        var population = SystemOf<PopulationSystem>()?.Data;
        var (standings, standingsRevision) = FactionViews.StandingsOf(faction, population?.Relations);
        var craftStations = _production?.CraftStationsView(this, faction) ?? [];

        return new CachedFactionViews(Tick, _dialogues?.PublishCut(faction), faction.Towns, faction.Camps, FactionViews.KnownOf(faction),
            faction.SquadAi, faction.FactionColour, census.Heads, census.Capped, faction.Research.Offered(CopperDrills, StockBuildings),
            Fixtures.OwnedProperties(faction.Index), Construction.FactionProperties.ForFaction(this, population, faction.Index),
            Settings.Server is null ? [] : Players.Upkeep.Ledger.For(faction.Index),
            _production?.ResearchView(this, faction) ?? Production.ResearchSnapshot.Empty, _production?.OwnedTownsView(this, faction) ?? [],
            craftStations, _production?.CraftsView(this, faction, craftStations) ?? Snapshot.Crafts, standings, standingsRevision,
            SquadAiKeys.FormationOf(this, faction.Index, population?.Factions), faction.HaulReach,
            Trading.MarketListings.ForFaction(this, population, faction));
    }

    /// <summary>
    /// First pass of a faction capture. Keep just these values in the batch until the scan completes so only the finished snapshot is allocated.
    /// </summary>
    internal readonly record struct CachedFactionViews(long Tick, Dialogue.CameraCut? CameraCut, IReadOnlyList<TownKnowledge> Towns,
        IReadOnlyList<CampView> Camps, IReadOnlySet<int> KnownFactions, SquadAi SquadAi, string? FactionColour, int FactionHeads, int CappedHeads,
        IReadOnlySet<string> UnlockedBuildings, IReadOnlySet<string> OwnedTownBuildings,
        IReadOnlyList<Construction.FactionPropertyEntry> FactionProperties, IReadOnlyList<Data.Save.PropertyTransaction> PropertyLedger,
        Production.ResearchSnapshot Research, IReadOnlyList<Production.OutpostSnapshot> OwnedTowns,
        IReadOnlyList<Production.CraftStationView> CraftStations, IReadOnlyDictionary<string, IReadOnlyList<Production.CraftOptionView>> Crafts,
        IReadOnlyList<FactionStanding> Standings, long StandingsRevision, int FactionFormation, HaulReach HaulReach,
        IReadOnlyList<Trading.MarketOutpostListing> MarketListings)
    {
        /// <summary>
        /// Combines the two passes, keeping the other buckets neutral. Neither the published snapshot nor its lists refer to the batch storage.
        /// </summary>
        public WorldSnapshot Finish(in FactionScan scan) => new(Tick, [])
        {
            CameraCut = CameraCut,
            Towns = Towns,
            Camps = Camps,
            KnownFactions = KnownFactions,
            SquadAi = SquadAi,
            FactionColour = FactionColour,
            FactionHeads = FactionHeads,
            CappedHeads = CappedHeads,
            UnlockedBuildings = UnlockedBuildings,
            OwnedTownBuildings = OwnedTownBuildings,
            FactionProperties = FactionProperties,
            PropertyLedger = PropertyLedger,
            Research = Research,
            OwnedTowns = OwnedTowns,
            CraftStations = CraftStations,
            Crafts = Crafts,
            Standings = Standings,
            StandingsRevision = StandingsRevision,
            FactionFormation = FactionFormation,
            HaulReach = HaulReach,
            MarketListings = MarketListings,
            PlayerSquads = scan.PlayerSquads,
            IndependentSquads = scan.IndependentSquads,
            TutorialFacts = scan.TutorialFacts,
            SeatSelections = scan.SeatSelections,
            CoalitionMapPips = scan.CoalitionMapPips,
            ActivePings = scan.ActivePings,
        };
    }

    /// <summary>
    /// The members of a faction's views (<see cref="FactionViewsOf(PlayerFaction)"/>) that walk its squads, the characters or the seats, read the
    /// tick's state and reuse immutable views per faction (<see cref="ScanFaction"/>), so workers can scan different factions together.
    /// </summary>
    /// <param name="PlayerSquads">The squads the faction leads (<see cref="WorldSnapshot.PlayerSquads"/>).</param>
    /// <param name="IndependentSquads">Its squads it does not lead (<see cref="WorldSnapshot.IndependentSquads"/>).</param>
    /// <param name="TutorialFacts">What its tutorial triggers read (<see cref="WorldSnapshot.TutorialFacts"/>).</param>
    /// <param name="SeatSelections">Its seats' selections (<see cref="WorldSnapshot.SeatSelections"/>).</param>
    /// <param name="CoalitionMapPips">Its allies' map pins (<see cref="WorldSnapshot.CoalitionMapPips"/>).</param>
    /// <param name="ActivePings">The tactical pings it sees (<see cref="WorldSnapshot.ActivePings"/>).</param>
    internal readonly record struct FactionScan(IReadOnlyList<SquadView> PlayerSquads, IReadOnlyList<SquadView> IndependentSquads,
        TutorialFacts TutorialFacts, IReadOnlyList<SeatSelection> SeatSelections, IReadOnlyList<Factions.AllyMapPip> CoalitionMapPips,
        IReadOnlyList<Factions.TacticalPingView> ActivePings);

    /// <summary>
    /// The members of <paramref name="faction"/>'s views that only read (<see cref="FactionScan"/>), with the squads <paramref name="census"/> sorted
    /// out for it and <paramref name="scratch"/> for the tutorial walk's lists: any thread, while the world does not change, with a scratch of its
    /// own. It reads the squads, the seats, the characters' rows, the towns, the fixtures, the relations and the pings, and calls no mod.
    /// </summary>
    internal FactionScan ScanFaction(PlayerFaction faction, FactionCensus census, TutorialScratch scratch,
        IReadOnlyDictionary<int, List<int>>? playerSlotsByFaction = null)
    {
        var population = SystemOf<PopulationSystem>()?.Data;
        IReadOnlyList<int>? ownSlots = null;
        if (playerSlotsByFaction is not null) ownSlots = playerSlotsByFaction.TryGetValue(faction.Index, out var found) ? found : [];

        var (led, independent) = FactionViews.Squads.Of(this, faction, census.PlayerSquads);

        return new FactionScan(led, independent,
            PublishTutorialFacts(faction, population, scratch, ownSlots), SeatSelectionsOf(faction),
            AllyMapPipsOf(faction, population, playerSlotsByFaction),
            Players.Coalitions.PingsVisibleToReadOnly(faction.Index, population?.Relations, Tick));
    }

    /// <summary>
    /// Live world map character pins of all living characters belonging to <paramref name="faction"/>'s coalition mates or permanent allies, but
    /// not of those out of the world with their player offline (<see cref="Shown"/>).
    /// Runs on a worker in a send's capture (<see cref="ScanFaction"/>): reads only, no cache, no mod, no
    /// <see cref="ParallelFor(int, Action{int})"/>.
    /// </summary>
    IReadOnlyList<Factions.AllyMapPip> AllyMapPipsOf(PlayerFaction faction, PopulationData? population,
        IReadOnlyDictionary<int, List<int>>? playerSlotsByFaction = null)
    {
        if (Players.Factions.Count < 2 || population?.Relations is not { } relations) return [];

        List<Factions.AllyMapPip>? pips = null;
        var table = Characters;
        var current = table.Previous;

        if (playerSlotsByFaction is not null)
        {
            foreach (int otherFaction in relations.TacticalAlliesOf(faction.Index))
            {
                if (!playerSlotsByFaction.TryGetValue(otherFaction, out var slots)) continue;

                bool isCoal = relations.IsCoalitionMate(faction.Index, otherFaction);
                for (int k = 0; k < slots.Count; k++)
                {
                    int s = slots[k];
                    if (!Shown(current, s) || table.Cold(s) is not { IsPlayer: true } cold) continue;

                    pips ??= [];
                    var pos = current[s].Position;
                    bool downed = cold.Medical is { Incapacitated: true };
                    pips.Add(new(cold.Faction, table.IdOf(s), cold.Name, pos.X, pos.Z, downed, isCoal));
                }
            }

            if (pips is null) return [];
            if (pips.Count > 1) pips.Sort(static (a, b) => a.Character.Slot.CompareTo(b.Character.Slot));
            return pips;
        }

        foreach (int s in table.Slots(ColdColumn.Player))
        {
            if (!Shown(current, s) || table.Cold(s) is not { IsPlayer: true } cold) continue;
            if (cold.Faction == faction.Index) continue;

            bool isCoal = relations.IsCoalitionMate(faction.Index, cold.Faction);
            bool isAlly = isCoal || relations.Treaty(faction.Index, cold.Faction) == Meitou.Data.Gameplay.FactionTreaty.Allied;
            if (!isAlly) continue;

            pips ??= [];
            var pos = current[s].Position;
            bool downed = cold.Medical is { Incapacitated: true };
            pips.Add(new(cold.Faction, table.IdOf(s), cold.Name, pos.X, pos.Z, downed, isCoal));
        }

        return pips is null ? [] : pips;
    }

    /// <summary>
    /// The present seats playing <paramref name="faction"/> that select characters, each with a copy of its selection (<b>engine</b>, multiplayer:
    /// the name tags name who selects a character). None in a game of one seat; never a server's seat 0, which no client plays but which keeps the
    /// loaded save's selection. Runs on a worker in a send's capture (<see cref="ScanFaction"/>): reads only, no cache, no mod, no
    /// <see cref="ParallelFor(int, Action{int})"/>.
    /// </summary>
    IReadOnlyList<SeatSelection> SeatSelectionsOf(PlayerFaction faction)
    {
        if (Players.Seats.Count < 2) return [];

        List<SeatSelection>? selections = null;
        foreach (var seat in Players.SeatsPlaying(faction))
        {
            if (seat.Away || seat.HideName || seat.Selection.Count == 0) continue;
            if (seat.Id == 0 && Settings.Server is not null) continue;

            selections ??= [];
            selections.Add(new SeatSelection(seat.Id, [.. seat.Selection]) { PlayerName = seat.PlayerName });
        }

        return selections is null ? [] : FactionViews.KeepSeatSelections(faction.Index, selections);
    }

    /// <summary>
    /// Whether <paramref name="faction"/>'s relation to each faction of <paramref name="relations"/> is hostile, kept while the relations do not
    /// change.
    /// </summary>
    internal IReadOnlyList<bool> HostileRowOf(PlayerFaction faction, Meitou.Data.Gameplay.FactionRelations relations) =>
        FactionViews.HostileRowOf(faction, relations);

    /// <summary>
    /// The views of one viewer's seat (<see cref="SnapshotBucket.Seat"/>): its windows, sessions, held item and selection's panels. In a snapshot's
    /// other members they hold their neutral values.
    /// </summary>
    internal WorldSnapshot SeatViewsOf(in ViewerFacts vf, IReadOnlyList<Production.MachineSnapshot> machines, Combat.CombatSystem? combat)
    {
        var viewer = vf.Viewer;
        var seat = viewer.Seat;
        var population = SystemOf<PopulationSystem>()?.Data;
        var panels = PanelsOf(viewer, population, combat);

        return new WorldSnapshot(Tick, [])
        {
            Trade = vf.Trade,
            Conversation = _dialogues?.PublishConversation(this, seat),
            CharacterTrade = _dialogues?.PublishCharacterTrade(seat),
            DialogueRequest = _dialogues?.PublishRequest(seat),
            ActiveSquad = viewer.Squad,
            OpenLoot = viewer.OpenLoot,
            LootOpener = viewer.LootOpener,
            ContainerOpener = viewer.OpenContainer is null ? CharacterId.None : viewer.ContainerOpener,
            OpenContainer = viewer.OpenContainer,
            ContainerOpenings = viewer.ContainerOpenings,
            Held = viewer.Held is { } held ? Items.HeldItemView.Of(held) : null,
            HeldSerial = viewer.HeldSerial,
            InventoriesClosed = viewer.InventoriesClosed,
            InspectedBuilding = panels?.Detail,
            InspectedRichness = panels?.Richness,
            InspectedProperty = panels?.Property,
            ClaimableProperty = panels?.Claimable,
            InspectedReclaim = panels?.Reclaim,
            InspectedGateOpens = panels is { GateOpens: true },
            InspectedLease = panels?.Lease,
            InspectedInnRental = panels?.InnRental,
            InspectedSale = panels?.Sale,
            InspectedLevelPower = panels?.LevelPower,
            InspectedTownMachine = panels?.TownMachine,
            InspectedOwnMachine = panels?.OwnMachine,
            InspectedTurret = panels?.Turret,
            Machines = OpenContainerView(viewer) is { } container ? Production.ShownMachineList.WithExtra(machines, container) : machines,
            ContainerSections = Items.ContainerSections.Published(this, viewer.Seat),
            Viewer = SeatViews.Of(viewer, population),
            Prospected = ProspectedOf(seat.Id),
            ArrivalResult = ArrivalResultOf(),
            PointedVerbs = vf.Talk.Verbs,
            MapPins = Players.Pins.VisibleTo(seat, population?.Relations),
        };
    }

    /// <summary>
    /// Held while the panels of a seat's selected building are made (<see cref="PanelsOf"/>). A send's capture makes the seats' views in parallel
    /// (<see cref="Replication.ReplicationParts.PrepareSeats"/>), and the panels fill caches the production system keeps (a rock's yield, a town's
    /// power, the one level machine), which two players' panels would write at once.
    /// </summary>
    readonly Lock _inspectedPanels = new();

    /// <summary>
    /// The panels of the building <paramref name="viewer"/> selects (null: none): on a server the seat's last ones while they hold
    /// (<see cref="Publishing.InspectedPanels.Holds"/>), else made now.
    /// </summary>
    Publishing.InspectedPanels? PanelsOf(PlayerState viewer, PopulationData? population, Combat.CombatSystem? combat)
    {
        if (viewer.InspectedBuilding is not { } inspected) return null;
        if (viewer.Seat.KeptPanels is { } kept && kept.Holds(this, viewer)) return kept;

        lock (_inspectedPanels) return viewer.Seat.KeptPanels = MakePanels(viewer, inspected, population, combat);
    }

    /// <summary>
    /// The panels of building <paramref name="inspected"/> as <paramref name="viewer"/> sees them now, under <see cref="_inspectedPanels"/>.
    /// </summary>
    Publishing.InspectedPanels MakePanels(PlayerState viewer, string inspected, PopulationData? population, Combat.CombatSystem? combat) =>
        new(inspected, viewer.Faction, Tick)
        {
            Detail = InspectedBuildingOf(SystemOf<Locks.BedSystem>(), viewer, population),
            Richness = _production?.RichnessOf(this, inspected),
            Property = Construction.PropertyTransfers.ListingOf(this, inspected, viewer.Faction),
            Claimable = Construction.PropertyTransfers.ClaimListingOf(this, inspected, viewer.Faction),
            Reclaim = Players.Reclaims.ViewOf(this, population, inspected, viewer.Faction),
            GateOpens = Construction.TownLookup.HeldGateTown(this, inspected, viewer.Faction) is not null,
            Lease = Players.Leases.ViewOf(this, inspected, viewer.Faction),
            InnRental = Players.InnRentals.ViewOf(this, population, inspected, viewer.Faction),
            Sale = Construction.PropertyTransfers.SaleListingOf(this, inspected, viewer.Faction),
            LevelPower = _production?.LevelPowerOf(this, inspected),
            TownMachine = _production?.TownMachineOf(this, inspected),
            OwnMachine = _production?.OwnTownMachineOf(this, inspected, viewer.Faction),
            Turret = combat?.TurretPanelOf(this, inspected),
        };

    /// <summary>
    /// Pre-warms shared per-tick caches before parallel <see cref="SeatViewsOf"/> calls run across distinct seats; <paramref name="census"/>: the
    /// heads already counted for the seats' factions (null: none).
    /// </summary>
    internal void PrepareSeatViewBatch(IReadOnlyDictionary<PlayerFaction, Factions.FactionCensus>? census = null)
    {
        SeatCensus = census;
        _storageHolders ??= new(this);
        _ = ArrivalResultOf();
        (_seatGrid ??= new SpatialGrid(SeatGridCell)).BuildPrevious(Characters);
        SeatGrid = _seatGrid;
        if (Departures.Any && Players.Mode == PlayerMode.FreeClans) Departures.KeepJoined(this);
    }

    /// <summary>
    /// Ends the batch of <see cref="PrepareSeatViewBatch"/>: the world may change again.
    /// </summary>
    internal void EndSeatViewBatch()
    {
        SeatGrid = null;
        SeatCensus = null;
        Departures.ForgetJoined();
    }

    /// <summary>
    /// The heads of the factions of the seats whose views a batch makes, counted once for it (null outside one, or not counted): each talk that could
    /// recruit asks whether its faction is full.
    /// </summary>
    internal IReadOnlyDictionary<PlayerFaction, Factions.FactionCensus>? SeatCensus { get; private set; }

    /// <summary>
    /// The edge of a cell of <see cref="SeatGrid"/>: a quarter of the circle a seat's talkable characters are looked for in.
    /// </summary>
    const float SeatGridCell = 500;

    /// <summary>
    /// The grid <see cref="SeatGrid"/> gives out, kept for its arrays.
    /// </summary>
    SpatialGrid? _seatGrid;

    /// <summary>
    /// The living characters of the last tick by place while a batch of seats' views is made (null outside one): so a seat looks at those around it
    /// and not at every character of the world.
    /// </summary>
    internal SpatialGrid? SeatGrid { get; private set; }

    /// <summary>
    /// Pre-warms shared batch caches, owned-property sets and per-faction ordinal slots before parallel <see cref="CachedFactionViewsOf"/> calls run
    /// across distinct factions.
    /// </summary>
    internal void PrepareFactionViewBatch(IReadOnlyList<PlayerFaction> factions)
    {
        int maxOrdinal = -1;
        for (int i = 0; i < factions.Count; i++)
        {
            if (factions[i].Ordinal > maxOrdinal) maxOrdinal = factions[i].Ordinal;

            _ = Fixtures.OwnedProperties(factions[i].Index);
        }

        if (maxOrdinal < 0) return;

        var population = SystemOf<PopulationSystem>()?.Data;
        _production?.PrepareFactionViewBatch(this, factions, maxOrdinal);
        MarketViews.PrepareBatch(this, population);
        PropertyViews.PrepareBatch(this);
    }

    /// <summary>
    /// The arrival banter's last result (null without a dialogue system), cached so seats and sends reuse the same reference while unchanged.
    /// </summary>
    Dialogue.ArrivalResultView? ArrivalResultOf()
    {
        if (SystemOf<Dialogue.DialogueSystem>() is not { } dialogues) return null;

        var (serial, forget) = dialogues.ArrivalResult;
        if (_lastArrivalResult is { } cached && cached.Serial == serial && cached.Forget == forget) return cached;

        return _lastArrivalResult = new Dialogue.ArrivalResultView(serial, forget);
    }

    /// <summary>
    /// The inspected building's detail (<see cref="WorldSnapshot.InspectedBuilding"/>), attaching <see cref="Locks.FixtureRegistry.SalePriceForSite"/>
    /// when inspecting an unbought town-built <see cref="Construction.BuildSite"/> (including ruins without registered door fixtures).
    /// </summary>
    Locks.BuildingDetail? InspectedBuildingOf(Locks.BedSystem? beds, PlayerState viewer, PopulationData? population)
    {
        var detail = beds?.DetailOf(this, viewer.InspectedBuilding, viewer.Faction)
            ?? Fixtures.DetailOf(viewer.InspectedBuilding, viewer.Faction);
        if (viewer.InspectedBuilding is not { } key) return detail;

        if (detail?.SalePrice is null && Buildings.Find(key) is { TownBuilt: true } site
            && Fixtures.SalePriceForSite(this, population, site, viewer.Faction) is { } price)
        {
            detail = detail is null ? new Locks.BuildingDetail(key, []) { SalePrice = price } : detail with { SalePrice = price };
        }

        return detail;
    }

    /// <summary>
    /// The dialogue's speech bubbles, then the <see cref="Bark"/>s still due whose speaker has no dialogue line on show; expired barks are dropped.
    /// </summary>
    IReadOnlyList<Dialogue.SpeechBubble> PublishSpeech()
    {
        var speech = _dialogues?.PublishSpeech() ?? [];
        if (_barks.Count == 0) return speech;
        foreach (var gone in _barks
            .Where(b => Tick >= b.Value.Until || !Characters.TryResolveNext(b.Key, out _))
            .Select(b => b.Key)
            .ToArray()) _barks.Remove(gone);
        if (_barks.Count == 0) return speech;

        var all = new List<Dialogue.SpeechBubble>(speech);
        foreach (var (who, (text, _)) in _barks)
            if (!speech.Any(s => s.Speaker == who)) all.Add(new Dialogue.SpeechBubble(who, text, false));

        return all;
    }

    /// <summary>
    /// The viewer's open container (<see cref="PlayerState.OpenContainer"/>) shaped as a machine with a storage grid, so the host shows it in the
    /// storage window the research bench uses. <c>Site</c> is the fixture id, <c>Record</c> its BUILDING record. Null when none is open.
    /// </summary>
    Production.MachineSnapshot? OpenContainerView(PlayerState viewer)
    {
        if (viewer.OpenContainer is not { } id || Items.GroundBags.Find(this, id) is not { Contents: not null } f) return null;

        float? steal = Characters.TryResolveNext(viewer.ContainerOpener, out int thief)
            ? Crime.CrimeSystem.StealChanceOf(this, thief, Crime.StealSource.Of(f))
            : null;
        var population = SystemOf<PopulationSystem>()?.Data;
        var storage = ContainerStorage(id, f.Contents, f.Owner, population, steal);
        var (heading, capacity) = population?.Db is { } db && db.Find(f.RecordId) is { } rec
            ? Data.Gameplay.Construction.MachineData.StorageWindow(db, rec)
            : default;

        return new Production.MachineSnapshot(id, f.RecordId, [], null, storage, null, 0, 0, 0)
        {
            IsContainer = true,
            StorageLimitName = heading,
            StorageCapacity = capacity,
        };
    }

    /// <summary>
    /// A mod container's items in its own sections show in its mod's window and keep their indices. Build the filter only for an open container.
    /// </summary>
    InventoryView ContainerStorage(string id, Items.Inventory grid, int owner, PopulationData? population, float? steal)
    {
        var sections = Items.ContainerSections.Of(this, id, out _);
        var items = grid.Items.Select(ContainerItem);
        if (sections.Count > 0) items = items.Where(view => !sections.Any(s => s.Name == grid.Items[view.Index].Section));

        return new InventoryView(grid.Width, grid.Height, 0, 0, Array.AsReadOnly(items.ToArray()));

        // An item of the container, stolen for the container's owner faction as a storage's.
        InventoryItemView ContainerItem(Items.ItemInstance item, int index) =>
            WithStolenMark(InventoryItemView.Of(index, item), item, owner, population) with { Section = "main", StealChance = steal };
    }

    /// <summary>
    /// Whether the character in slot <paramref name="i"/> of <paramref name="state"/> is published: in the table and not out of the world with its
    /// player (<see cref="CharacterCold.Departed"/>, which the tick's end puts back in the table like any suspended one).
    /// </summary>
    bool Shown(ReadOnlySpan<CharacterHot> state, int i) => state[i].Alive && Characters.Cold(i) is not { Departed: true };

    #endregion

    #region Character fills

    /// <summary>
    /// What a publish finds of one character whatever the viewer (<see cref="Viewed"/>).
    /// </summary>
    /// <param name="Id">The character.</param>
    /// <param name="Cold">Its cold row.</param>
    /// <param name="Sneaking">One of the players', sneaking.</param>
    /// <param name="Watchers">The lookers watching it sneak.</param>
    /// <param name="Fought">The human faction whose character the NPC fights (<see cref="FoughtFaction"/>), null for none.</param>
    readonly record struct PublishedCharacter(CharacterId Id, CharacterCold? Cold, bool Sneaking, WatcherView[] Watchers, PlayerFaction? Fought);

    /// <summary>
    /// How a viewer looks at one character this publish (<see cref="ViewedBy"/>).
    /// </summary>
    /// <param name="Selected">One of the viewer's, selected.</param>
    /// <param name="Inspected">Inspected (not selected).</param>
    /// <param name="Detailed">Selected or inspected: the panels' details are filled.</param>
    /// <param name="Shown">Detailed or under the pointer: the context menu's figures are filled.</param>
    /// <param name="Windowed">An inventory window shows the character (<see cref="GridShown"/>): its closed sections and grid are filled.</param>
    readonly record struct ViewedCharacter(bool Selected, bool Inspected, bool Detailed, bool Shown, bool Windowed);

    /// <summary>
    /// Fills only the public members of a character's snapshot for a dedicated server publish with no local viewer.
    /// </summary>
    void FillPublicOnly(CharacterSnapshot s, int i, in PublishFacts f)
    {
        var v = Viewed(i, f, computeFought: false);
        FillPublic(s, i, in v, in f);
    }

    /// <summary>
    /// Fills a character's snapshot as the viewer of <paramref name="vf"/> sees it: the public members (<see cref="FillPublic"/>), then the
    /// viewer's faction's and seat's. Every property is written on every fill: the object held another character's last time.
    /// </summary>
    void Fill(CharacterSnapshot s, int i, in PublishFacts f, in ViewerFacts vf)
    {
        var v = Viewed(i, f, computeFought: true);
        FillPublic(s, i, in v, in f);
        FillFaction(s, i, in v, in f, vf.Viewer.Seat.Faction);
        FillSeat(s, i, in v, in f, in vf);
    }

    /// <summary>
    /// What a publish finds of the character in <paramref name="i"/> whatever the viewer: sneaking (and its watchers), and optionally the human
    /// faction whose character it fights.
    /// </summary>
    PublishedCharacter Viewed(int i, in PublishFacts f, bool computeFought = true)
    {
        var table = Characters;
        var state = table.Previous;
        var id = new CharacterId(i, state[i].Generation);
        var cold = table.Cold(i);

        bool sneaking = cold is { IsPlayer: true } && (cold.Orders & CharacterOrders.Sneak) != 0 && cold.Medical is not { Incapacitated: true };
        var watchers = sneaking ? WatchersOf(cold!) : [];

        return new PublishedCharacter(id, cold, sneaking, watchers, computeFought ? FoughtFaction(i, in f) : null);
    }

    /// <summary>
    /// The human faction one of whose characters the NPC in <paramref name="i"/> fights as of the publish's tick
    /// (<see cref="Combat.CombatSystem.FoughtFaction"/>), null for none and for a human character: what
    /// <see cref="CharacterSnapshot.FightsPlayer"/> is true for, that faction's viewers alone.
    /// </summary>
    internal PlayerFaction? FoughtFaction(int i, in PublishFacts f) =>
        Characters.Cold(i) is { IsPlayer: false } cold ? f.Combat?.FoughtFaction(this, Characters.Previous, i, cold) : null;

    /// <summary>
    /// How the viewer looks at the character <paramref name="v"/>: selected, inspected, pointed at.
    /// </summary>
    ViewedCharacter ViewedBy(in PublishedCharacter v, in ViewerFacts vf)
    {
        var viewer = vf.Viewer;

        // The details only the selection shows: asked once per character, the selection is a list. An NPC is shown selected only while the seat's
        // admin "Control NPCs" is on, which alone lets one into the selection (PlayerSeat.ControlNpcs).
        bool selectable = v.Cold is { IsPlayer: true } || viewer.Seat.ControlNpcs;
        bool selected = selectable && viewer.Selection.Contains(v.Id), inspected = !selected && v.Id == viewer.Inspected;
        bool detailed = selected || inspected;
        var seen = new ViewedCharacter(selected, inspected, detailed, detailed || v.Id == vf.Pointed, false);

        return seen with { Windowed = GridShown(v.Id.Slot, in v, in seen, in vf) };
    }

    /// <summary>
    /// The members every viewer gets alike (<see cref="SnapshotBucket.Public"/>): identity and look, body, task, fight and state.
    /// </summary>
    void FillPublic(CharacterSnapshot s, int i, in PublishedCharacter v, in PublishFacts f)
    {
        FillIdentity(s, i, in v, in f);
        FillPanels(s, in v, in f);
        FillBody(s, i, in v);
        FillOrders(s, i, in v, in f);
        FillInteraction(s, i, in v, in f);
    }

    /// <summary>
    /// The identity and look: id, appearance, place, animation, faction, weapons drawn, name, squad and the NPC trader flag.
    /// </summary>
    void FillIdentity(CharacterSnapshot s, int i, in PublishedCharacter v, in PublishFacts f)
    {
        var state = Characters.Previous;
        var id = v.Id;
        var cold = v.Cold;
        var talk = f.Talk;

        s.Id = id;
        s.Appearance = LocalHiddenSlots || PvpHiddenSlots ? cold?.DrawnAppearance(ModFaults) : cold?.DrawnOwnAppearance(ModFaults);
        s.HiddenRegions = cold?.DrawnHiddenRegions(ModFaults) ?? BodyRegions.None;
        s.ShownRegions = cold?.DrawnShownRegions(ModFaults) ?? BodyRegions.None;
        s.Lean = cold is { InSomething: Locks.HeldState.Bed, InWhat: { } lainIn } && Fixtures.Find(lainIn) is { } bed
            ? Locks.FixtureRegistry.LeanOf(bed)
            : cold?.ModHold?.Lean;
        s.Position = DrawnPosition(cold, state[i].Position);
        s.Yaw = state[i].Yaw;
        if (Settings.Server is { AnimationProxy: true })
        {
            s.Animations = [];
            s.AnimationIntent = cold?.AnimationIntent;
        }
        else
        {
            s.Animations = cold?.Animation is { } anim && _animations is not null
                ? _animations.Publish(anim, s.Layers)
                : AnimationLayers.For(state[i].Animation, state[i].AnimationTime);
            s.AnimationIntent = null;
        }
        s.DrawYaw = cold?.Animation is { HasDrawYaw: true } drawn ? drawn.DrawYaw : float.NaN;
        s.Faction = cold?.Faction ?? -1;
        s.WeaponDrawn = cold is not null && cold.DrawnWeapon != WeaponKinds.None;
        s.CrossbowShots = cold?.CrossbowShots ?? 0;
        s.StuckBolts = _publishedBolts.Of(i, state[i].Generation, cold?.StuckBolts);
        s.RangedDrawn = cold is not null && cold.DrawnWeapon != WeaponKinds.None
            && cold.DrawnWeapon == HandHold.OfCategory((int)Data.Gameplay.Combat.WeaponCategory.Bow).Weapon;
        s.BackDrawn = cold?.Fighter?.WeaponIsBack ?? false;
        s.HasFlies = cold?.HasFlies ?? false;
        s.Name = cold?.Name ?? "";
        s.RecordId = cold?.RecordId ?? "";
        s.SquadId = cold?.SquadId ?? -1;
        s.IsSquadLeader = cold is { SquadId: >= 0 } && Squads.Find(cold.SquadId) is { Members.Count: > 1 } squad
            && PopulationSystem.ActingLeaderOf(this, squad) == id;
        s.Dormant = state[i].Dormant;
        s.IsPlayer = cold?.IsPlayer ?? false;
        bool withoutTalk = true;
        s.IsTrader = talk?.Trades(this, i, out withoutTalk)
            ?? (cold is { IsPlayer: false, FormerVendor: false, SquadId: >= 0 } && Squads.Find(cold.SquadId)?.Shop is not null);
        s.TradesWithoutTalk = s.IsTrader && withoutTalk;
        s.IsDiplomat = cold?.NpcClass == FundamentalType.Diplomat;
        s.WantsToTalk = _dialogues?.HasInterrupt(id) ?? false;
    }

    /// <summary>
    /// The public panels of a character: its blood, limbs, slave state, loot guilt and body.
    /// </summary>
    void FillPanels(CharacterSnapshot s, in PublishedCharacter v, in PublishFacts f)
    {
        var state = Characters.Previous;
        var cold = v.Cold;
        var population = f.Population;
        int i = v.Id.Slot;

        var medical = cold?.Medical;
        var summary = medical?.Summary ?? default;
        s.LimbBits = medical?.LimbBits ?? 0;
        s.BloodAmounts = summary.Blood;
        s.Knockdown = cold?.Knockdown ?? default;
        s.RagdollInfo = cold?.RagdollView;
        s.Slave = cold is { SlaveState: >= 1 and <= 3 }
            ? new SlaveView(cold.SlaveState, SlaveOwnerName(cold, population),
                SystemOf<Kidnap.CaptiveSystem>()?.LooksLikeSlaveLevel(cold) ?? 0, Locks.FixtureRegistry.SlaveHoursLeft(this, cold),
                cold.RecentlyWanted > 0)
            : null;
        s.NoLootGuilt = cold is { } guilt
            && (guilt.NpcClass is FundamentalType.Bandit or FundamentalType.Slave || population is { Factions: { } fl }
                && (uint)guilt.Faction < (uint)fl.Count && fl[guilt.Faction].NotReal);
        s.Body = medical is not null && cold?.Race is { } race ? BodyOf(cold, medical, race, state[i].Task, in summary) : null;
    }

    /// <summary>
    /// The name of <paramref name="cold"/>'s owner faction as its slave text shows it: the player's rename for a played faction, else the data's;
    /// empty without a known owner.
    /// </summary>
    string SlaveOwnerName(CharacterCold cold, PopulationData? population) =>
        population is { Factions: { } factions } && (uint)cold.SlaveOwner < (uint)factions.Count
            ? ShownFactionName(cold.SlaveOwner, factions[cold.SlaveOwner])
            : "";

    /// <summary>
    /// The body and its task: build, carrying, tool, mouth, work events, held state and posture.
    /// </summary>
    void FillBody(CharacterSnapshot s, int i, in PublishedCharacter v)
    {
        var state = Characters.Previous;
        var cold = v.Cold;

        // The original skips robots' appearances (FUN_140531820) and animals have none.
        s.Build = cold is { Stats: { } buildStats, Medical: { } fed, Race.IsRobot: false, Appearance: { Animal: null } look }
            ? ShapedBuild(cold, Data.Characters.CharacterShape.BuildFromStats(look.Female, buildStats, static (stats, s) => stats.Stored(s), fed.Hunger))
            : null;
        s.CarriedBy = cold?.CarriedBy ?? CharacterId.None;
        s.CarriedByConsent = cold?.CarriedByConsent ?? false;
        s.HeldBy = cold?.ModHold?.By ?? default;
        s.Carry = cold is { CarriedBy.IsNone: false } ? cold.CarryAttach ?? Carrying.CarryPose.Fallback : null;
        s.Anchor = cold?.DrawAnchor;
        s.DrawnPose = DrawnModPose(cold);
        s.BoneMeshes = cold?.BoneMeshes ?? [];
        s.Carrying = cold?.Carrying ?? CharacterId.None;
        s.WorkEvents = WorkEventsOf(state[i].Task, cold);
        s.HeldTool = HeldToolOf(state[i].Task, cold, s.WorkEvents);
        s.Mouth = cold?.Mouth?.Record;
        s.MouthTone = cold?.MouthTone ?? default;
        s.Task = (CharacterTask)state[i].Task;
        s.LookAt = _looks.TryGetValue(i, out var lookAt) ? lookAt : null;
        s.PickingLock = cold?.PickingLock is not null;
        s.WorkingShackles = cold?.Shackles is { Work: Locks.ShackleWork.Pick or Locks.ShackleWork.Cut };
        s.Engineering = cold is { SkillInUse: StatsEnumerated.Engineering } && cold.SkillInUseTick >= Tick - 1;
        s.InBed = cold is { InSomething: Locks.HeldState.Bed };
        s.BedPosition = s.InBed && cold!.InWhat is { } bed ? Fixtures.Find(bed)?.Position : null;
        s.Imprisoned = cold is { InSomething: Locks.HeldState.Imprisoned };
        s.HeldFloor = Fixtures.HeldFloor(cold);
        s.CageOpen = cold is { InSomething: Locks.HeldState.Imprisoned, InWhat: { } heldIn }
            && Fixtures.Find(heldIn) is { Kind: Locks.FixtureKind.Cage, Lock: not null } openCage
            && !Locks.FixtureRegistry.LocksIn(this, openCage, cold);
        s.StayingLow = cold?.Medical is { StayingLow: true, Prone: true, Crawling: false };
    }

    /// <summary>
    /// The fight, the shackles, the orders and jobs, the size, the weather notice, the decision trace and the human characters' activity line.
    /// </summary>
    void FillOrders(CharacterSnapshot s, int i, in PublishedCharacter v, in PublishFacts f)
    {
        var table = Characters;
        var state = Characters.Previous;
        var id = v.Id;
        var cold = v.Cold;
        var combat = f.Combat;

        s.InCombat = cold?.InCombat ?? false;
        s.Threatened = f.Aggro?.SensesOf(i) is { ThreatToMe: > 0 };
        s.Attacking = combat?.Playing(id, Tick) is { IsAttack: true };
        s.CombatMode = cold is not null && combat is not null && CharacterFacts.InCombatMode(combat, table, id, cold, true, true);
        s.Shackled = cold?.Inventory is { } worn && WearsLocked(worn);
        s.PortraitSerial = cold?.PortraitSerial ?? 0;
        s.LastingId = cold?.LastingId ?? LastingId.None;
        s.Orders = cold?.Orders ?? CharacterOrders.None;
        s.RunSpeed = cold?.RunSpeed ?? SpeedMode.Free;
        s.Jobs = _publishedJobs.Of(i, state[i].Generation, cold?.Jobs);
        s.JobsStuck = cold?.StuckJobs?.For(s.Jobs) ?? [];
        s.Scale = cold?.Animal is { } animal ? animal.Scale(cold.ShownAge) : 1;   // the size last refreshed (BodySystem.Age)
        s.TagHeight = cold is null ? CharacterSnapshot.PersonTagHeight : Combat.CombatSystem.NameTagHeight(cold);
        s.DrawDistanceScale = cold?.Race is { Gigantic: true } ? RaceData.GiganticDrawScale : 1;
        s.WeatherNotice = cold?.WeatherNotice ?? WeatherNotice.None;
        s.WeatherNoticeProtection = cold?.WeatherNoticeProtection ?? 0;
        s.Decision = Decisions.Tracing ? cold?.Decision : null;
        s.Activity = cold is { IsPlayer: true } ? Ai.AiSystem.ActivityText(state[i], cold, Tick, f.ModJobs) : null;
    }

    /// <summary>
    /// What is done with the character, whoever looks: the turret it mans, the stealth and watchers, the bars, the prison and its state.
    /// </summary>
    void FillInteraction(CharacterSnapshot s, int i, in PublishedCharacter v, in PublishFacts f)
    {
        var table = Characters;
        var state = Characters.Previous;
        var id = v.Id;
        var cold = v.Cold;
        var sneaking = v.Sneaking;
        var watchers = v.Watchers;
        var combat = f.Combat;

        // The turret the combat system runs with this gunner; else (no combat system) at the gun of the turret its squad gave it: the AI's turret
        // goal, walked to and stood at (derived from the claims, not hashed).
        s.Turret = combat?.TurretOf(cold?.Gunning) is { } gunned
            ? new MannedTurret(cold!.Gunning!, gunned.BuildingId, gunned.Position, gunned.Yaw, gunned.GunId)
            {
                Simulated = true,
                Aim = gunned.Aim,
                Angles = gunned.Angles
            }
            : cold is { Ai: { Behaviour: Ai.AiBehaviour.Turret, Squad.Ai: { } board } } && (CharacterTask)state[i].Task == CharacterTask.Idle
                && Ai.AiSystem.Holds(state[i], cold)
                && board.TurretClaims.TryGetValue(i, out int claimed) && (uint)claimed < (uint)board.Turrets.Count
                && board.Turrets[claimed] is { Turret: { } post } building
                    ? new MannedTurret(building.Key, building.BuildingId, post.Position, post.Yaw, post.GunId)
                    : null;
        s.Stealth = sneaking ? watchers.Length == 0 ? StealthExposure.Unobserved : watchers.Max(w => w.Level) : null;
        s.Light = sneaking ? Sight.PeekLight(i) : 1;
        s.Watchers = watchers;
        var gameBar = cold is { IsPlayer: true }
            ? f.Player?.Unstuck.ProgressBar(this, id) ?? PickBar(cold, state[i].Task) ?? CutBar(cold, state[i].Task) ?? LockBar(cold)
                ?? DeliverBar(cold, state[i].Task) ?? ProspectBar(cold, state[i].Task) ?? TrainBar(cold)
            : null;
        s.Bar = ModBar(cold) ?? gameBar;
        s.Prison = cold is { IsImprisoned: true }
            ? new PrisonView(!(cold.InWhat is { } cageId && Fixtures.Find(cageId) is { } cage && !Locks.FixtureRegistry.LocksIn(this, cage, cold)),
                cold.SentenceLength, cold.SentenceStart + cold.SentenceLength - GameHours)
            {
                CageOwner = cold.InWhat is { } owned && Fixtures.Find(owned) is { } jail ? jail.Owner : -1,
                CageId = cold.InWhat,
                LockLevel = cold.InWhat is { } locked && Fixtures.Find(locked)?.Lock is { } cageLock ? cageLock.Level : -1
            }
            : null;
        s.Ragdoll = _ragdolls?.Publish(id);
        s.Asleep = Carrying.CarrySystem.Asleep(table, i);
        s.Down = cold is not null && CharacterFacts.Down(cold);
        s.Conscious = cold is not null && CharacterFacts.Conscious(cold);
        s.Standing = cold is not null && CharacterFacts.Standing(cold);
        s.Animal = cold is not null && CharacterFacts.Animal(cold);
        s.CanOpenInventory = cold is not null && Carrying.CarrySystem.Openable(this, i, CharacterId.None);
        s.ModOpensInventory = s.CanOpenInventory && InventoryAccessFilters.Active && !Carrying.CarrySystem.Openable(table, i);
        s.LockpickSkill = cold is { IsPlayer: true } ? Locks.Lockpicking.Skill(cold) : 0;
    }

    #endregion

    #region Viewer fills

    /// <summary>
    /// Fills the members that depend on the viewer's faction (<see cref="SnapshotBucket.Faction"/> and the faction part of the derived ones): a
    /// human character's faction shop, a sleeper in the faction's building, an NPC fighting one of the faction's characters and the hostility to
    /// the faction.
    /// </summary>
    void FillFaction(CharacterSnapshot s, int i, in PublishedCharacter v, in PublishFacts f, PlayerFaction faction) =>
        FactionValuesOf(s, s.IsTrader, i, in v, in f, faction).Apply(s);

    /// <summary>
    /// Every faction-dependent value of a neutral character, including derived hostility. Equal views can share one copy within a publish.
    /// </summary>
    internal readonly record struct FactionValues(bool Trader, bool Fighting, bool Hostile, bool Inside, CharacterAppearance? Look)
    {
        /// <summary>
        /// Writes all faction members together, including defaults on a reused snapshot.
        /// </summary>
        internal void Apply(CharacterSnapshot target)
        {
            target.IsTrader = Trader;
            target.FightsPlayer = Fighting;
            target.HostileToPlayer = Hostile;
            target.InPlayerBuilding = Inside;
            target.OwnAppearance = Look;
        }

        /// <summary>
        /// Creates a faction view without carrying over the original viewer's seat.
        /// </summary>
        internal CharacterSnapshot Of(CharacterSnapshot source)
        {
            var copy = source.CloneNeutral();
            Apply(copy);
            return copy;
        }
    }

    /// <summary>
    /// Computes the faction members before allocating a copy, using the public trader flag as the starting value.
    /// </summary>
    FactionValues FactionValuesOf(CharacterSnapshot source, bool trader, int i, in PublishedCharacter v, in PublishFacts f, PlayerFaction faction)
    {
        var cold = v.Cold;
        trader = trader || cold is { IsPlayer: true } && Trading.TradeSystem.KeepsFactionShop(this, i, faction);
        bool fighting = v.Fought == faction;
        bool hostile = cold is not null
            && CharacterFacts.HostileToPlayer(this, faction.Index, f.Talk?.Memory, f.Population?.Relations, f.Aggro?.SensesOf(i), i, cold, fighting);
        bool inside = IsDownedNpc(i) && cold!.Faction != faction.Index
            && _production?.InPublishedBuilding(Characters.Previous[i].Position, faction.Index) == true;
        var look = cold is { OwnAppearance: not null } && HideSlotsFor(source.Faction, faction, i, hostile)
            ? cold.DrawnOwnAppearance(ModFaults)
            : null;

        return new(trader, fighting, hostile, inside, look);
    }

    /// <summary>
    /// The owning faction always keeps its cosmetic view. Other factions see the wearer's equipment in PvP.
    /// </summary>
    bool HideSlotsFor(int wearerFaction, PlayerFaction viewer, int slot, bool hostile)
    {
        if (wearerFaction == viewer.Index) return LocalHiddenSlots || PvpHiddenSlots;

        return !hostile && HidesSlotsFromStrangers(slot);
    }

    /// <summary>
    /// Whether a faction that neither owns the character in <paramref name="slot"/> nor is its enemy sees its slots hidden.
    /// </summary>
    bool HidesSlotsFromStrangers(int slot) => PvpHiddenSlots && !Factions.PvpZone.Holds(this, slot);

    /// <summary>
    /// Fills the members that depend on the viewer's seat (<see cref="SnapshotBucket.Seat"/> and the seat part of the derived ones): selection and
    /// inspection, the panels of a selected or inspected character, the context menu's figures of one under the pointer. The members that do not
    /// differ between the viewers of one faction who look at the character alike (<see cref="FillShared"/>) and the viewer's own
    /// (<see cref="FillOwn"/>) are filled apart, so that a server fills the first once for all its seats (<see cref="ForViewers"/>).
    /// </summary>
    void FillSeat(CharacterSnapshot s, int i, in PublishedCharacter v, in PublishFacts f, in ViewerFacts vf)
    {
        var seen = ViewedBy(in v, in vf);
        FillShared(s, i, in v, in seen, in f, vf.Viewer.Faction);
        FillOwn(s, i, in v, in seen, in f, in vf);
    }

    /// <summary>
    /// The seat members that are the same for every viewer of the faction <paramref name="viewerFaction"/> that looks at the character as
    /// <paramref name="seen"/> says: the panels' details of a selected or inspected character, and the shackle, kit and activity lines of a shown one.
    /// </summary>
    void FillShared(CharacterSnapshot s, int i, in PublishedCharacter v, in ViewedCharacter seen, in PublishFacts f, int viewerFaction)
    {
        FillDetails(s, i, in v, in seen, in f, viewerFaction);
        FillSeatBody(s, i, in v, in seen);
        FillSeatOrders(s, i, in v, in seen, in f);
        FillSeatDetailLines(s, i, in v, in seen, in f);
        s.ClosedSlots = v.Cold is null || !(seen.Detailed || seen.Windowed) ? [] : ClosedSlotsOf(v.Cold);
        s.HiddenSlots = v.Cold is { HiddenSlotsSorted.Length: > 0, IsPlayer: true }
            && (seen.Detailed || seen.Windowed)
            && (viewerFaction < 0 || v.Cold.Faction == viewerFaction)
            ? v.Cold.HiddenSlotsSorted
            : [];
        s.HeadgearHair = v.Cold is { HeadgearHair: not HeadgearHairMode.Default, IsPlayer: true }
            && (seen.Detailed || seen.Windowed)
            && (viewerFaction < 0 || v.Cold.Faction == viewerFaction)
            ? v.Cold.HeadgearHair
            : HeadgearHairMode.Default;
    }

    /// <summary>
    /// The seat members only the viewer's own state decides: selection, the inventory window's grid, the knock-out and kidnap figures against its
    /// selection and the talk facts.
    /// </summary>
    void FillOwn(CharacterSnapshot s, int i, in PublishedCharacter v, in ViewedCharacter seen, in PublishFacts f, in ViewerFacts vf)
    {
        FillSelection(s, i, in seen, in vf);
        FillGrid(s, i, in v, in seen, in vf, f.BodyConstants, f.Population);
        FillSeatInteraction(s, i, in v, in seen, in f, in vf);
    }

    /// <summary>
    /// The selection flags: selected, the lead of the selection, inspected.
    /// </summary>
    void FillSelection(CharacterSnapshot s, int i, in ViewedCharacter seen, in ViewerFacts vf)
    {
        s.Selected = seen.Selected;
        s.FirstSelected = i == vf.LeadSlot;
        s.Inspected = seen.Inspected;
    }

    /// <summary>
    /// The panels of a selected or inspected character: skills, HUD, health, bounties, disguise and status. The same for every viewer of
    /// <paramref name="viewerFaction"/> (the disguise shows only on a character of the viewer's faction).
    /// </summary>
    void FillDetails(CharacterSnapshot s, int i, in PublishedCharacter v, in ViewedCharacter seen, in PublishFacts f, int viewerFaction)
    {
        var state = Characters.Previous;
        var id = v.Id;
        var cold = v.Cold;
        bool detailed = seen.Detailed;
        var combat = f.Combat;
        var bodyConstants = f.BodyConstants;
        var population = f.Population;

        s.Skills = detailed && cold!.Stats is { } sk
            ? new SkillSummary(sk[StatsEnumerated.MeleeAttack], sk[StatsEnumerated.MeleeDefence], sk[StatsEnumerated.Dodge], sk.Toughness,
                sk.Strength, sk.Athletics)
            : null;
        s.AllSkills = detailed && cold!.Stats is { } allStats ? AllSkillsOf(cold, allStats) : [];
        s.StoredSkills = detailed && cold!.Stats is { } storedStats ? StoredSkillsOf(cold, storedStats) : [];
        s.SkillXpMultipliers = detailed && cold!.Race is { } skillRace ? skillRace.StatMultiplierList : [];
        bool closeQuarters = detailed && Combat.CombatSystem.CloseQuarters(this, i);
        s.Hud = detailed && cold!.Medical is { } hudMed && cold.Race is { } hudRace && cold.Stats is { } hudStats
            ? HudOf(id, cold, hudMed, hudRace, hudStats, state[i], combat, bodyConstants, closeQuarters || !Sight.Outdoors(i), closeQuarters,
                population?.Db)
            : null;
        s.Meters = detailed && cold!.Meters is { } meters ? Array.AsReadOnly((Bodies.MeterReading?[])meters.Clone()) : [];
        s.ModSkills = detailed && Bodies.ModSkills.All.Count > 0 && cold!.Stats is { } modStats
            ? Array.AsReadOnly(Bodies.ModSkills.Levels(modStats))
            : [];
        s.Effects = detailed && cold!.Stats is { EffectsOrNull.Count: > 0 } effectStats
            ? Bodies.StatusEffects.Shown(effectStats, Settings.TickSeconds)
            : [];
        var dismemberment = (SystemOf<BodySystem>()?.Options ?? BodyOptions.Default).Dismemberment;
        s.HealthParts = detailed && cold!.Medical is { } health && cold.Race is { } anatomy
            ? HealthPartsOf(cold, health, anatomy, dismemberment, cold.Stats is not null, cold.Fighter)
            : [];
        s.Bounties = detailed && cold!.Bounties is not null
            ? Crime.BountyBook.Lines(cold, ClockTick, Settings.TickSeconds, Crime.CrimeSystem.LocalKey(this, i, state[i].Position),
                Settings.Server is not null && !cold.IsPlayer ? viewerFaction : null)
            : [];
        s.Disguise = detailed && cold!.Faction == viewerFaction && (cold.DisguiseLevel > 0 || cold.RecentlyWanted > 0)
            ? DisguiseOf(cold, state[i].Position, population)
            : null;
        s.Status = detailed ? StatusOf(id, cold!, state[i].Position, population) : null;
        s.KidnapVictim = detailed && cold!.KidnapVictim;
    }

    /// <summary>
    /// A character an inventory window shows (the inventory's own, the open loot, a pinned own one) gets its grid. The grid counts the item on the
    /// viewer's mouse and the open loot's stealing chances for its opener, so it is the viewer's own.
    /// </summary>
    void FillGrid(CharacterSnapshot s, int i, in PublishedCharacter v, in ViewedCharacter seen, in ViewerFacts vf, GameConstants? bodyConstants,
        PopulationData? population)
    {
        var viewer = vf.Viewer;
        var cold = v.Cold;

        s.ItemGrid = seen.Windowed && cold!.Inventory is { } grid
            ? InventoryViewOf(cold, grid, population, bodyConstants, v.Id == viewer.OpenLoot ? LootStealChance(i, viewer) : null, viewer)
            : null;
    }

    /// <summary>
    /// Whether a window can show the character's inventory, so the publish builds its grid (<see cref="CharacterSnapshot.ItemGrid"/>): the open
    /// loot's body, a pinned window's own character and the trade's held customer each get a grid. Of the selection, the first by slot, the selected
    /// loot or container opener and the lead get grids. <see cref="ViewerFacts.AllSelectedGrids"/> includes every selected character.
    /// </summary>
    bool GridShown(int i, in PublishedCharacter v, in ViewedCharacter seen, in ViewerFacts vf)
    {
        var id = v.Id;
        var viewer = vf.Viewer;
        if (vf.Trade is { HoldsCustomer: true } trade && trade.Customer == id) return true;
        if (id == viewer.OpenLoot || v.Cold is { IsPlayer: true } && viewer.InventoryShown.Contains(id)) return true;
        if (!seen.Selected) return false;

        bool opener = !viewer.OpenLoot.IsNone && id == viewer.LootOpener || viewer.OpenContainer is not null && id == viewer.ContainerOpener;
        return vf.AllSelectedGrids || i == vf.OwnerSlot || i == vf.LeadSlot || opener;
    }

    /// <summary>
    /// The path a selected or inspected character walks.
    /// </summary>
    void FillSeatBody(CharacterSnapshot s, int i, in PublishedCharacter v, in ViewedCharacter seen)
    {
        var state = Characters.Previous;
        var cold = v.Cold;

        bool pathed = seen.Detailed && (state[i].Flags & (ushort)MoveFlags.HasPath) != 0;
        s.Path = pathed ? cold!.Path.Skip(state[i].PathCursor).ToArray() : [];
        s.PathExact = pathed && cold!.PathExact != int.MaxValue ? Math.Max(cold.PathExact - state[i].PathCursor, 0) : int.MaxValue;
    }

    /// <summary>
    /// The shackle figures of a character shown, the kits a selected one carries and the activity line of a shown NPC.
    /// </summary>
    void FillSeatOrders(CharacterSnapshot s, int i, in PublishedCharacter v, in ViewedCharacter seen, in PublishFacts f)
    {
        var state = Characters.Previous;
        var cold = v.Cold;
        bool selected = seen.Selected;
        bool shown = seen.Shown;

        var shackles = shown ? Locks.LockSystem.WornShackles(cold) : null;
        s.ShacklesLocked = shackles is not null;
        s.ShackleLevel = shackles?.Lock?.Level ?? 0;
        s.ShacklesOpen = shown && cold is { IsPlayer: true } && Locks.LockSystem.OpenShackles(cold) is not null;
        s.CanBeShackled = shown && cold is { IsPlayer: false } && Locks.LockSystem.CanBeShackled(cold, true);
        s.CarriesShackles = selected && Locks.LockSystem.CarriedShackles(cold) is not null;
        s.HasMedkit = selected && cold is not null && FirstAid.FirstAidSystem.MedkitAtHand(cold);
        s.HasSplintKit = selected && cold is not null && FirstAid.FirstAidSystem.SplintKitAtHand(cold);

        // A human character's line is the same for every viewer (the public one); a shown NPC's is the viewer's.
        if (shown && cold is { IsPlayer: false }) s.Activity = Ai.AiSystem.ActivityText(state[i], cold, Tick, f.ModJobs);
    }

    /// <summary>
    /// The ranged line and bed recovery of a selected or inspected character.
    /// </summary>
    void FillSeatDetailLines(CharacterSnapshot s, int i, in PublishedCharacter v, in ViewedCharacter seen, in PublishFacts f)
    {
        var state = Characters.Previous;
        var cold = v.Cold;
        bool detailed = seen.Detailed;

        s.RangedLine = detailed && cold is not null ? f.Combat?.RangedLineOf(this, v.Id, cold) : null;
        s.BedRecoveryRate = detailed && cold is { InSomething: Locks.HeldState.Bed }
            ? SystemOf<BodySystem>()?.BedRecoveryRate(this, cold, in state[i])
            : null;
    }

    /// <summary>
    /// The stealth knock-out and kidnap figures against the viewer's selection, and the talk facts.
    /// </summary>
    void FillSeatInteraction(CharacterSnapshot s, int i, in PublishedCharacter v, in ViewedCharacter seen, in PublishFacts f, in ViewerFacts vf)
    {
        var cold = v.Cold;
        bool shown = seen.Shown;
        int koSlot = vf.KoSlot;
        int leadSlot = vf.LeadSlot;

        s.CanStealthKo = vf.HasOtherAttacker(i) && cold is { IsPlayer: false } && Carrying.CarrySystem.CanBeKnockedOut(cold);
        s.StealthKoChance = s.CanStealthKo && shown
            ? Carrying.CarrySystem.StealthKoChance(this, f.Aggro, koSlot, i, published: true)
            : null;
        s.KidnapChance = shown && leadSlot >= 0 && i != leadSlot && cold is { IsPlayer: false }
            ? Carrying.CarrySystem.KidnapChance(this, leadSlot, i)
            : null;
        s.BossImmune = shown && Carrying.CarrySystem.BossImmune(this, i);
        FillTalk(s, v.Id, in vf);
    }

    /// <summary>
    /// The talk facts of a character the viewer points at or inspects (<see cref="TalkViews"/>, asked before the fills).
    /// </summary>
    static void FillTalk(CharacterSnapshot s, CharacterId id, in ViewerFacts vf)
    {
        var fact = vf.Talk.Of(id);

        s.CanTalk = fact?.CanTalk ?? false;
        s.CanTalkAsCustomer = fact?.CanTalkAsCustomer ?? false;
        s.RegardsLeadFriendly = fact?.RegardsLead ?? false;
    }

    #endregion

    #region Published members

    /// <summary>
    /// Last published <see cref="Dialogue.ArrivalResultView"/> reused across seats and sends while unchanged.
    /// </summary>
    Dialogue.ArrivalResultView? _lastArrivalResult;

    /// <summary>
    /// The clock and the rules as the publish shows them (<see cref="WorldSnapshot.Clock"/>, <see cref="WorldSnapshot.Rules"/>).
    /// </summary>
    RuleViews RuleViews => field ??= new RuleViews(this);

    /// <summary>
    /// The human factions, treaties and standings as the publish shows them.
    /// </summary>
    FactionViewCache FactionViews => field ??= new FactionViewCache(this);

    /// <summary>
    /// The weather, hazard zones, terrain and map patches and the mods' navmesh shapes as the publish shows them.
    /// </summary>
    GroundViews GroundViews => field ??= new GroundViews(this);

    /// <summary>
    /// The level buildings' state as the publish shows it.
    /// </summary>
    LevelViews LevelViews => field ??= new LevelViews(this);

    /// <summary>
    /// The seat views as the publish shows them.
    /// </summary>
    SeatViewCache SeatViews => field ??= new SeatViewCache(this, RuleViews);

    /// <summary>
    /// <paramref name="extras"/> as the bytes their mods' codecs make of them, on a server's world only (<see cref="WorldSnapshot.ModExtras"/>): a
    /// single player's world has nobody to send them to.
    /// </summary>
    IReadOnlyList<Network.ModExtraBlob> ModExtrasOf(IReadOnlyList<object> extras) =>
        Settings.Server is null || extras.Count == 0 ? [] : Extensions()?.SnapshotExtras.Encode(extras) ?? [];

    /// <summary>
    /// Where the character in <paramref name="slot"/> is drawn (<see cref="DrawnPosition"/> of its position as of the last tick): what the
    /// interface measures its distances by.
    /// </summary>
    internal Vector3 DrawnPositionOf(int slot) => DrawnPosition(Characters.Cold(slot), Characters.Previous[slot].Position);

    #endregion

    #region Replication

    /// <summary>
    /// How many publishes the world has made (a counter that only goes up): the snapshot buffers of the ring are refilled every few of them, so a
    /// replication send trusts that a character object it saw again is unchanged only for publishes close together (<see cref="Replication.ReplicationSend"/>).
    /// </summary>
    public long PublishSerial => Volatile.Read(ref _publishSerial);

    /// <summary>
    /// <see cref="PublishSerial"/>'s count (written by the tick thread only; a send being encoded beside the ticks reads it).
    /// </summary>
    long _publishSerial;

    /// <summary>
    /// What the last publish found that every viewer's fills share (<see cref="PublishedParts"/> fills the viewers' characters from it).
    /// </summary>
    PublishFacts _publishedFacts;

    /// <summary>
    /// What the last publish hands out for replication, made on first request after it (a server's world asks every tick): the public characters
    /// and views, and the part of any faction and seat. Not made by a publish, so a single player's world pays nothing for it.
    /// </summary>
    public Replication.ReplicationParts PublishedParts => _publishedParts ??= new Replication.ReplicationParts(this, Snapshot, _publishedFacts);

    /// <summary>
    /// The trade open in <paramref name="seat"/>'s window as its snapshot shows it (null: none).
    /// </summary>
    internal Trading.TradeView? TradeOf(PlayerSeat seat) => _trades?.PublishTrade(this, seat);

    /// <summary>
    /// A copy of the public snapshot <paramref name="source"/> filled as the viewer of <paramref name="vf"/> sees it: its faction's members and its
    /// seat's, the derived ones included (<see cref="CharacterSnapshot.CloneNeutral"/>, then <see cref="FillFaction"/> and <see cref="FillSeat"/>).
    /// </summary>
    internal CharacterSnapshot ForViewer(CharacterSnapshot source, in PublishFacts f, in ViewerFacts vf)
    {
        int i = source.Id.Slot;
        var v = Viewed(i, f);
        var s = source.CloneNeutral();
        FillFaction(s, i, in v, in f, vf.Viewer.Seat.Faction);
        FillSeat(s, i, in v, in f, in vf);
        return s;
    }

    /// <summary>
    /// One slot's requests in seat order. The worker borrows the facts and writes results directly to the corresponding seat.
    /// </summary>
    internal interface IViewerGroup
    {
        /// <summary>
        /// The number of requests.
        /// </summary>
        int Count { get; }

        /// <summary>
        /// The facts a seat saw when the batch started.
        /// </summary>
        ref readonly ViewerFacts Facts(int index);

        /// <summary>
        /// The destination of the request's finished snapshot.
        /// </summary>
        ref CharacterSnapshot this[int index] { get; }
    }

    /// <summary>
    /// <see cref="ForViewer"/> of the public snapshot <paramref name="source"/> for each of <paramref name="viewers"/>.
    /// Nearby talk targets can share a finished copy across factions. For shown characters, viewers of one faction share
    /// the work of <see cref="FillShared"/> before their private fills. The result of each is the one <see cref="ForViewer"/> makes.
    /// </summary>
    internal void ForViewers<T>(CharacterSnapshot source, in PublishFacts f, T viewers) where T : struct, IViewerGroup
    {
        int i = source.Id.Slot;
        var v = Viewed(i, f);
        using var scratch = ViewerScratch.Rent(viewers.Count);
        var views = scratch.Views;

        // The first viewer of a group can keep its shared snapshot. Make every copy before adding any seat-private values.
        for (int k = 0; k < viewers.Count; k++)
        {
            ref readonly var viewer = ref viewers.Facts(k);
            var seen = views[k] = ViewedBy(in v, in viewer);
            if (seen == default)
            {
                viewers[k] = NearbyView(source, in v, in f, in viewer, scratch.Nearby);
                continue;
            }

            if (k > 0 && seen == views[k - 1] && CanShareFill(v.Id, in seen, in viewers.Facts(k - 1), in viewer))
            {
                viewers[k] = viewers[k - 1];
                continue;
            }

            var key = (viewer.Viewer.Faction, seen);
            if (scratch.Common.TryGetValue(key, out var shared)) viewers[k] = shared.Copy();
            else viewers[k] = scratch.Common[key] = SharedFor(source, in v, in seen, in f, viewer.Viewer.Seat.Faction);
        }

        for (int k = 0; k < viewers.Count; k++)
        {
            if (views[k] == default) continue;
            if (k > 0 && ReferenceEquals(viewers[k - 1], viewers[k])) continue;

            FillOwn(viewers[k], i, in v, in views[k], in f, in viewers.Facts(k));
        }
    }

    /// <summary>
    /// One slot's group tables. Return only empty tables to the worker, including when a fill throws or starts another fill.
    /// </summary>
    sealed class ViewerScratch(int size) : IDisposable
    {
        /// <summary>
        /// Keep room for a busy server but never retain an unusually large group.
        /// </summary>
        const int RetainedSeats = 512;

        /// <summary>
        /// The spare set of tables on this worker.
        /// </summary>
        [ThreadStatic]
        static ViewerScratch? s_free;

        /// <summary>
        /// Value-only flags written in request order before each private fill.
        /// </summary>
        internal readonly ViewedCharacter[] Views = new ViewedCharacter[size];

        /// <summary>
        /// Completed nearby talk views by their exact visible values.
        /// </summary>
        internal readonly Dictionary<TalkViewKey, CharacterSnapshot> Nearby = [];

        /// <summary>
        /// Snapshots without private values, grouped by faction and visibility.
        /// </summary>
        internal readonly Dictionary<(int Faction, ViewedCharacter Seen), CharacterSnapshot> Common = [];

        /// <summary>
        /// Take exclusive ownership until this slot is finished.
        /// </summary>
        internal static ViewerScratch Rent(int count)
        {
            if (count > RetainedSeats) return new ViewerScratch(count);

            var scratch = s_free;
            s_free = null;
            return scratch ?? new ViewerScratch(RetainedSeats);
        }

        /// <summary>
        /// Release all references to this publish before reusing the tables.
        /// </summary>
        public void Dispose()
        {
            if (Views.Length > RetainedSeats) return;

            Nearby.Clear();
            Common.Clear();
            s_free = this;
        }
    }

    /// <summary>
    /// Without a pointer, selection, inspection or window, FillOwn only reads the talk facts and whether this character is the lead or
    /// has a distinct knock-out attacker. Include every faction value, even when two seats belong to different factions.
    /// </summary>
    readonly record struct TalkViewKey(FactionValues Faction, TalkFact? Talk, bool Lead, bool OtherAttacker);

    /// <summary>
    /// A nearby talk target can be requested by hundreds of seats. Share a finished copy only within this slot and this publish.
    /// </summary>
    CharacterSnapshot NearbyView(CharacterSnapshot source, in PublishedCharacter v, in PublishFacts f, in ViewerFacts vf,
        Dictionary<TalkViewKey, CharacterSnapshot> nearby)
    {
        int i = v.Id.Slot;
        var faction = FactionValuesOf(source, source.NeutralTrader, i, in v, in f, vf.Viewer.Seat.Faction);
        var key = new TalkViewKey(faction, vf.Talk.Of(v.Id), vf.LeadSlot == i, vf.HasOtherAttacker(i));
        if (nearby.TryGetValue(key, out var shared)) return shared;

        var copy = faction.Of(source);
        FillShared(copy, i, in v, default, in f, vf.Viewer.Faction);
        FillOwn(copy, i, in v, default, in f, in vf);
        nearby.Add(key, copy);

        return copy;
    }

    /// <summary>
    /// Two seats viewing the character alike can share the finished snapshot when the faction and the remaining inputs to FillOwn match.
    /// A window's grid depends on the viewer's held item and loot permissions, so always build it separately.
    /// </summary>
    static bool CanShareFill(CharacterId id, in ViewedCharacter seen, in ViewerFacts first, in ViewerFacts second) =>
        !seen.Windowed && first.Viewer.Faction == second.Viewer.Faction && first.LeadSlot == second.LeadSlot
        && first.KoSlot == second.KoSlot && first.Talk.Of(id) == second.Talk.Of(id);

    /// <summary>
    /// A copy of the public snapshot <paramref name="source"/> with the faction's members and the seat members that every viewer of the faction who
    /// looks at the character as <paramref name="seen"/> says has in common filled (<see cref="FillShared"/>); the viewer's own are neutral.
    /// </summary>
    CharacterSnapshot SharedFor(CharacterSnapshot source, in PublishedCharacter v, in ViewedCharacter seen, in PublishFacts f, PlayerFaction faction)
    {
        int i = source.Id.Slot;
        var s = source.CloneNeutral();
        FillFaction(s, i, in v, in f, faction);
        FillShared(s, i, in v, in seen, in f, faction.Index);
        return s;
    }

    /// <summary>
    /// The snapshot of the character in <paramref name="slot"/> filled from scratch for the viewer of <paramref name="vf"/> by <see cref="Fill"/>, as
    /// that viewer's own publish fills it.
    /// </summary>
    internal CharacterSnapshot FillFrom(int slot, in PublishFacts f, in ViewerFacts vf)
    {
        var s = new CharacterSnapshot();
        Fill(s, slot, in f, in vf);
        return s;
    }

    /// <summary>
    /// The faction members for a copy of the public snapshot with its seat and faction reset.
    /// </summary>
    internal FactionValues ForFaction(CharacterSnapshot source, in PublishFacts f, PlayerFaction faction)
    {
        int i = source.Id.Slot;
        var v = Viewed(i, f);
        return FactionValuesOf(source, source.NeutralTrader, i, in v, in f, faction);
    }

    /// <summary>
    /// <see cref="ForFaction"/> of the human character <paramref name="source"/> for any faction that has nothing to do with it: not its own, none
    /// it keeps a shop for and none it is hostile to.
    /// </summary>
    internal FactionValues ForStranger(CharacterSnapshot source)
    {
        var look = Characters.Cold(source.Id.Slot) is { OwnAppearance: not null } cold && HidesSlotsFromStrangers(source.Id.Slot)
            ? cold.DrawnOwnAppearance(ModFaults)
            : null;

        return new FactionValues(source.NeutralTrader, false, false, false, look);
    }

    /// <summary>
    /// Whether the character in <paramref name="slot"/> can be one <see cref="IsDownedNpc"/> is true for, by the slots' columns alone: out, in a
    /// bed or resting.
    /// </summary>
    internal bool MayBeDowned(int slot) =>
        slot < Characters.HighWater
        && ((Characters.ColumnOf(ColdColumn.Posture)[slot] & (byte)PostureBits.Unconscious) != 0
            || Characters.ColumnOf(ColdColumn.Held)[slot] == (byte)Locks.HeldState.Bed
            || Characters.NextTaskColumn[slot] == (byte)CharacterTask.Rest);

    /// <summary>
    /// Whether the character in <paramref name="slot"/> is an NPC asleep or unconscious: the ones <see cref="CharacterSnapshot.InPlayerBuilding"/>
    /// can be true for.
    /// </summary>
    internal bool IsDownedNpc(int slot) =>
        Characters.Cold(slot) is { IsPlayer: false } cold && (cold.Medical is { Unconscious: true } || Carrying.CarrySystem.Asleep(Characters, slot));

    /// <summary>
    /// Adds to <paramref name="owners"/> the owner of every complete building with doors round <paramref name="at"/>
    /// (<see cref="Production.ProductionSystem.BuildingOwnersAt"/>).
    /// </summary>
    internal void BuildingOwnersAt(Vector3 at, List<int> owners) => _production?.BuildingOwnersAt(this, at, owners);

    #endregion

    #region Character views

    /// <summary>
    /// The equipment slots a closed section of the inventory can be (<see cref="ClosedSlotsOf"/>).
    /// </summary>
    static readonly string[] ClosableSlots = ["head", "shirt", "boots"];

    /// <summary>
    /// The main grid, when closed (<see cref="ClosedSlotsOf"/>).
    /// </summary>
    static readonly string[] MainGrid = ["main"];

    /// <summary>
    /// Display-only world root pose for a sleigh pilot or a character actively playing a <see cref="Carriers.ModClip"/> with <see cref="Carriers.ModClip.Drawn"/>;
    /// null otherwise. Fast-paths out with one null check when unused.
    /// </summary>
    Carriers.ModClipPose? DrawnModPose(CharacterCold? cold)
    {
        if (cold?.ModClip is not { Drawn: { } pose } mod) return null;

        long publishedTick = Tick > 0 ? Tick - 1 : 0;
        if (!mod.IsCurrent(publishedTick)) return null;
        if (_animations is Movement.AnimationSystem anim && !anim.PlayingModClip(cold, publishedTick)) return null;

        return pose.Normalized();
    }

    /// <summary>
    /// Where a character is drawn: a character on the water, which the simulation keeps on the navmesh's flat surface, is lowered to what it stands
    /// on (<see cref="IWalkability.WaterBed"/>: a sunken floor, else the seabed) or, swimming, to <see cref="Bodies.Speed.WadingHeight"/> (the same
    /// surface test as <see cref="MovementSystem"/>'s water state: within <see cref="Bodies.Speed.WaterSlack"/> of the water level). Not a downed
    /// body, nor one lying in a bed: it lies at its lie spot as the original draws it (docs/game/locks.md "Lie spot"); nor one in a carrier's
    /// seat, which sits where its mod puts it. A carried body is lowered as its carrier is, so it hangs on the shoulder of a carrier drawn swimming
    /// (#1617).
    /// </summary>
    Vector3 DrawnPosition(CharacterCold? cold, Vector3 at)
    {
        if (cold?.InSomething == Locks.HeldState.Bed || cold?.ModHold is not null) return at;
        if (cold is { CarriedBy.IsNone: false }) return at with { Y = at.Y + CarrierDrop(cold.CarriedBy) };

        return Lowered(cold, at);
    }

    /// <summary>
    /// How far <paramref name="carrier"/> is drawn under its simulated height (<see cref="Lowered"/>); 0 when it is gone.
    /// </summary>
    float CarrierDrop(CharacterId carrier)
    {
        var state = Characters.Previous;
        if (!Characters.TryResolveNext(carrier, out int slot) || slot >= state.Length) return 0;

        var at = state[slot].Position;
        return Lowered(Characters.Cold(slot), at).Y - at.Y;
    }

    /// <summary>
    /// <see cref="DrawnPosition"/>'s water rule for a character that is neither carried nor in a bed.
    /// </summary>
    Vector3 Lowered(CharacterCold? cold, Vector3 at)
    {
        if (cold is not { Race: { } race, Medical: not { Incapacitated: true } } || !cold.CarriedBy.IsNone
            || at.Y > Data.World.WorldWater.Height + Speed.WaterSlack)
        {
            return at;
        }

        float bed = Walkability.WaterBed(at.X, at.Z, at.Y);
        return bed < at.Y ? at with { Y = Speed.WadingHeight(bed, 1, race.Swims) } : at;
    }

    /// <summary>
    /// The build a character is drawn with: the normal maps follow the live stats, the bone shape is made once and rebuilt only while the character
    /// is of the player's faction (<c>FUN_140531820</c> calls <c>FUN_14052e6c0</c> only then; <c>FUN_1405338f0</c> made it at creation, here the
    /// first publish; docs/animation.md "Stat-driven body"): the first player's in a single player's world, any human faction's on a server, so
    /// that a character's build is the same for every viewer (<see cref="SnapshotBucket.Public"/>).
    /// </summary>
    Data.Characters.BodyBuild ShapedBuild(CharacterCold cold, Data.Characters.BodyBuild live)
    {
        bool player = cold.Faction >= 0 && (Settings.Server is null ? cold.Faction == Player.Faction : Players.IsPlayed(cold.Faction));
        if (cold.ShapedBuild is not { } shaped || player) cold.ShapedBuild = shaped = live;

        return live.WithShapeOf(shaped);
    }

    /// <summary>
    /// A player character's disguise for the panel (<see cref="Crime.ArrestSystem"/>: the level, the uniform faction, the blown cooldown, the
    /// tooltip's factors).
    /// </summary>
    DisguiseView DisguiseOf(CharacterCold c, Vector3 at, PopulationData? data)
    {
        var marks = c.DisguiseMarks;

        bool Marked(int k) => marks is not null && marks[k] > 0;

        string name = data is { Factions: { } factions } && (uint)c.DisguiseFaction < (uint)factions.Count
            ? ShownName(factions[c.DisguiseFaction])
            : "";
        bool secure = SystemOf<Crime.ArrestSystem>()?.SecureLocation(this, c, at) ?? false;
        return new DisguiseView(c.DisguiseLevel, name, c.RecentlyWanted, Crime.ArrestSystem.SeenFaction(c) != c.Faction, secure,
            Marked(Crime.ArrestSystem.SameFactionMark), Marked(Crime.ArrestSystem.SlaveOwnerMark), Marked(Crime.ArrestSystem.KnowsMeMark));
    }

    /// <summary>
    /// The status line of the bounty panel (<c>FUN_1405d4260</c>, <b>Observed</b>, docs/game/ui-screens.md section 4), first match: a campaign's
    /// leader (<c>Character::isLeadingAWarCampaign</c>, <see cref="Ai.MissionFormation.CampaignLedBy"/>): War Leader for a hostile campaign
    /// (<c>CampaignData::_isHostile</c>), else Leader; kidnapped; Diplomatic Status for an NPC class Diplomat (<c>Character::isDiplomaticStatus</c>
    /// without its biome test, <b>Verified</b> by disassembly); for a free character a pending crime, then the escaped-prisoner flag.
    /// </summary>
    StatusView? StatusOf(CharacterId id, CharacterCold c, Vector3 at, PopulationData? data)
    {
        if (Ai.MissionFormation.CampaignLedBy(this, id.Slot) is { } inst)
        {
            return new(SystemOf<PopulationSystem>()?.CampaignOf(inst.CampaignId)?.IsHostile == true
                ? StatusKind.WarLeader
                : StatusKind.Leader);
        }

        if (CharacterFacts.Kidnapped(c)) return new(StatusKind.Kidnapped);
        if (c.NpcClass == FundamentalType.Diplomat) return new(StatusKind.Diplomatic);
        if (c.SlaveState != 0) return null;

        if (c.Pending is { } crime)
        {
            int local = c.Bounties is null ? 0 : c.Bounties.AmountFor(Crime.CrimeSystem.LocalKey(this, id.Slot, at));
            return new(StatusKind.Crime, Crime.CrimeTable.Name(crime.Code), (int)crime.Timer, local);
        }

        return c.Escaped ? new(StatusKind.EscapedPrisoner) : null;
    }

    /// <summary>
    /// The ITEM held in the <c>hands</c> point (docs/game/buildings-production.md "Held tool"; none for an animal): the operate task's tool once at
    /// the machine, the seat's while the AI has it seated, or the standing work's (<paramref name="work"/>, an AI worker or obedient slave) while it
    /// works.
    /// </summary>
    static string? HeldToolOf(byte task, CharacterCold? cold, WorkEvents? work)
    {
        if (cold is not { Appearance.Animal: null }) return null;
        if (task == (byte)CharacterTask.Operate) return cold is { OperateSite: not null, OperateToolHeld: true } ? cold.OperateTool : null;
        if (task == (byte)CharacterTask.Rest && cold is { Running.Source: Ai.TaskSource.Goal, Ai.SitTool: { } seatTool })
            return seatTool;

        return work?.Tool;
    }

    /// <summary>
    /// The machine whose <c>animation events</c> sound on the character's clip: the player's operate task while it works (its functionality on
    /// <see cref="CharacterCold.OperateClip"/>), or an AI worker's or obedient slave's standing work while its <see cref="CharacterCold.ActionClip"/>
    /// is still that work's clip; null otherwise.
    /// </summary>
    static WorkEvents? WorkEventsOf(byte task, CharacterCold? cold)
    {
        if (task == (byte)CharacterTask.Operate)
        {
            return cold is { Operating: true, OperateSite: not null, OperateFunctionality: { } works, OperateClip: { } workClip }
                ? new WorkEvents(works, workClip)
                : null;
        }

        return task == (byte)CharacterTask.Idle && cold is { ActionWork: { } standing, ActionClip: { } clip } && clip == standing.Clip
            ? standing
            : null;
    }

    /// <summary>
    /// The inventory sections closed on the character. Out of Fill: a lambda capturing its locals would make the compiler allocate a closure on
    /// every character's fill, selected or not.
    /// </summary>
    static string[] ClosedSlotsOf(CharacterCold cold) =>
        [.. ClosableSlots.Where(slot => Items.InventoryCommands.SectionClosed(cold, slot) && !Items.InventoryCommands.MayOpen(cold, slot)),
            .. Items.InventoryCommands.MainClosed(cold) ? MainGrid : []];

    /// <summary>
    /// Effective skills list (<see cref="CharacterSnapshot.AllSkills"/>), reusing the cached array while every value matches.
    /// </summary>
    static IReadOnlyList<float> AllSkillsOf(CharacterCold cold, CharacterStats stats)
    {
        if (cold.CachedAllSkills is { } cached && stats.MatchesEffective(cached)) return cold.CachedAllSkillsView!;

        var fresh = stats.ToEffectiveArray();
        cold.CachedAllSkills = fresh;
        return cold.CachedAllSkillsView = Array.AsReadOnly(fresh);
    }

    /// <summary>
    /// Stored skills list (<see cref="CharacterSnapshot.StoredSkills"/>), reusing the cached array while every value matches.
    /// </summary>
    static IReadOnlyList<float> StoredSkillsOf(CharacterCold cold, CharacterStats stats)
    {
        if (cold.CachedStoredSkills is { } cached && stats.MatchesStored(cached)) return cold.CachedStoredSkillsView!;

        var fresh = stats.ToArray();
        cold.CachedStoredSkills = fresh;
        return cold.CachedStoredSkillsView = Array.AsReadOnly(fresh);
    }

    /// <summary>
    /// The health panel's rows: each body part's name as the mods' text sources show it, flesh, stun, bandage and rig. In the medical state's order, as
    /// the original's panel shows its part array (<see cref="BodyPartTemplate.PartOrder"/>: the chest above the stomach, docs/game/character-stats.md
    /// "Part order"), so the rows read in the order bandaging treats them. Reuses the cached list on <paramref name="cold"/> when every part and
    /// armour input matches.
    /// </summary>
    static IReadOnlyList<HealthPartView> HealthPartsOf(CharacterCold cold, MedicalState health, RaceData anatomy, Dismemberment dismemberment,
        bool hasStats, Combat.Fighter? fighter)
    {
        long shownRevision = ShownText.Revision;
        if (cold.CachedHealthParts is { } cached
            && ReferenceEquals(cached.Anatomy, anatomy)
            && cached.Dismemberment == dismemberment
            && cached.HasStats == hasStats
            && cached.HasStatsObject == health.HasStatsObject
            && ReferenceEquals(cached.Armour, fighter)
            && cached.ShownRevision == shownRevision
            && HealthPartsMatch(cached.View, health.PartSpan))
        {
            return cached.View;
        }

        var parts = health.PartSpan;
        var built = new HealthPartView[parts.Length];
        for (int i = 0; i < parts.Length; i++)
            built[i] = PartViewOf(health, parts[i], anatomy, dismemberment, hasStats, fighter);

        var view = Array.AsReadOnly(built);
        cold.CachedHealthParts = (view, anatomy, dismemberment, hasStats, health.HasStatsObject, fighter, shownRevision);
        return view;
    }

    /// <summary>
    /// Whether every part's displayed health fields in <paramref name="parts"/> match <paramref name="cached"/>.
    /// </summary>
    static bool HealthPartsMatch(IReadOnlyList<HealthPartView> cached, ReadOnlySpan<HealthPart> parts)
    {
        if (cached.Count != parts.Length) return false;

        for (int i = 0; i < parts.Length; i++)
        {
            var c = cached[i];
            var p = parts[i];
            if (c.Flesh != p.Flesh || c.Stun != p.Stun || c.Bandage != p.Bandage || c.Rig != p.Rig
                || c.Wear != p.Wear || c.Maximum != p.MaxHp || c.Limb != p.Limb || c.Id != p.Template.StringId)
                return false;
        }

        return true;
    }

    /// <summary>
    /// One part's health panel row (<see cref="HealthPartsOf"/>); a non-vital part a blow can cut off is <see cref="HealthPartView.Severable"/>, and
    /// <see cref="HealthPartView.Armour"/> holds its combined worn armour when covered.
    /// </summary>
    static HealthPartView PartViewOf(MedicalState health, HealthPart p, RaceData anatomy, Dismemberment dismemberment, bool hasStats,
        Combat.Fighter? fighter)
    {
        string name = ShownText.Record(p.Template.StringId, p.Template.Name);
        return new HealthPartView(p.Template.StringId, name, p.Flesh, p.Stun, p.Bandage, p.Rig, p.MaxHp, p.IsRobotic(anatomy))
        {
            Vital = p.Template.Vital,
            Type = p.Template.Type,
            Limb = p.Limb,
            Wear = p.Wear,
            Severable = !p.IsVital && health.BlowSevers(p, dismemberment, hasStats),
            Armour = PartArmourOf(fighter, p),
        };
    }

    /// <summary>
    /// Combined worn armour protecting <paramref name="part"/> (<see cref="Combat.ArmourStack.ForPart"/>) and the covering pieces in worn order;
    /// null for a stump, without a fighter or when no worn piece covers the part.
    /// </summary>
    static PartArmourView? PartArmourOf(Combat.Fighter? fighter, HealthPart part)
    {
        if (fighter is null || part.Limb == LimbState.Stump) return null;

        var armour = fighter.Armour;
        if (armour.Length == 0) return null;

        string partId = part.Template.StringId;
        var (coverage, avg, max, efficiency) = Combat.ArmourStack.ForPart(armour, partId);
        if (coverage <= 0) return null;

        var layers = new List<PartArmourLayer>(armour.Length);
        var items = fighter.ArmourItems;
        for (int i = 0; i < armour.Length; i++)
        {
            int percent = Math.Clamp(armour[i].Data.CoverageOf(partId), 0, 100);
            if (percent <= 0) continue;

            string rawName = i < items.Count ? items[i].Name : armour[i].Data.Name;
            string name = ShownText.Record(armour[i].Data.StringId, rawName);
            layers.Add(new PartArmourLayer(name, percent));
        }

        return new PartArmourView(coverage, avg.CutReduction, avg.BluntReduction, avg.PierceFlat, efficiency,
            max.CutReduction, max.BluntReduction, max.PierceFlat, Array.AsReadOnly(layers.ToArray()));
    }

    /// <summary>
    /// The inventory window's view: Total Weight is the carried weight (<see cref="Bodies.Encumbrance.CarriedWeight"/>, a carried person included
    /// and a living holder's death items left out, as the original's panel <c>FUN_1405d4260</c>, docs/game/ui-screens.md), the maximum from the
    /// holder's strength times the stats multiplier (an animal's age) and the burden factor from its strength; both with code mods' carry
    /// modifiers. The weight counts the item on the <paramref name="viewer"/>'s mouse. A live animal's shut grid
    /// (<see cref="Items.InventoryCommands.MainClosed"/>) leaves its death items out, so its window can show goods that got in there.
    /// </summary>
    InventoryView InventoryViewOf(CharacterCold cold, Items.Inventory grid, PopulationData? population, GameConstants? constants,
        Func<Items.ItemInstance, float?>? steal, PlayerState viewer)
    {
        float items = grid.ContentWeight(viewer.Held, skipDeath: cold.Medical is not { Dead: true });
        bool carrying = !cold.Carrying.IsNone;
        float strengthMult = cold.Medical?.StatMultiplier(StatsEnumerated.Strength) ?? 1;
        var stats = constants is null ? null : cold.Stats;
        var carry = stats?.CarryModifiersOrNull;
        int bagW = grid.Backpack?.Contents?.Width ?? 0;
        int bagH = grid.Backpack?.Contents?.Height ?? 0;
        float totalWeight = constants is null ? items : Encumbrance.CarriedWeight(constants, items, carrying);
        float? carryCapacity = stats is null ? null : Encumbrance.WindowCapacity(constants!, stats.Strength * stats.Scale, strengthMult, carry, stats.Terms);
        float burden = stats is null || items <= 0 && !carrying
            ? 1
            : Encumbrance.Factor(constants!, items, carrying, stats.Strength, strengthMult, carry, stats.Terms);
        bool withoutDeath = Items.InventoryCommands.MainClosed(cold);
        bool cacheable = steal is null && viewer.Held is null;
        var cached = cacheable ? cold.CachedInventoryView : null;
        bool scalarsMatch = cached is not null
            && cached.Width == grid.Width && cached.Height == grid.Height
            && cached.BagWidth == bagW && cached.BagHeight == bagH
            && cached.TotalWeight.Equals(totalWeight)
            && Nullable.Equals(cached.CarryCapacity, carryCapacity)
            && cached.Burden.Equals(burden);

        var shownItems = ItemsOf(grid, cold.Faction, population, steal, withoutDeath, cached?.Items);
        if (scalarsMatch && ReferenceEquals(shownItems, cached!.Items)) return cached;

        var view = new InventoryView(grid.Width, grid.Height, bagW, bagH, shownItems)
        {
            TotalWeight = totalWeight,
            CarryCapacity = carryCapacity,
            Burden = burden,
        };
        if (cacheable) cold.CachedInventoryView = view;
        return view;
    }

    /// <summary>
    /// The stealing chance of an item of the open loot, slot <paramref name="owner"/>, for its opener
    /// (<see cref="Crime.CrimeSystem.StealChanceOf(World, int, int, Items.ItemInstance)"/>); null when no one holds the viewer's window open.
    /// </summary>
    Func<Items.ItemInstance, float?>? LootStealChance(int owner, PlayerState viewer)
    {
        if (!Characters.TryResolveNext(viewer.LootOpener, out int thief)) return null;

        return item => Crime.CrimeSystem.StealChanceOf(this, thief, owner, item);
    }

    /// <summary>
    /// Thread-local staging list reused by <see cref="ItemsOf"/> so publishing avoids LINQ and resize allocations.
    /// </summary>
    [ThreadStatic]
    static List<InventoryItemView>? s_itemViews;

    /// <summary>
    /// The inventory panel's items shown in a grid, with <paramref name="steal"/>'s stealing chance of each (null: none);
    /// <paramref name="withoutDeath"/>: none of the main grid's death items. Reuses <paramref name="previous"/> when every item matches.
    /// </summary>
    IReadOnlyList<InventoryItemView> ItemsOf(Items.Inventory grid, int faction, PopulationData? population,
        Func<Items.ItemInstance, float?>? steal = null, bool withoutDeath = false, IReadOnlyList<InventoryItemView>? previous = null)
    {
        if (grid.Items.Count == 0) return previous is { Count: 0 } ? previous : Array.Empty<InventoryItemView>();

        var views = s_itemViews ??= [];
        views.Clear();
        try
        {
            bool same = previous is not null;
            foreach (var shown in grid.Shown())
            {
                if (withoutDeath && shown.Item is { Death: true, Section: "main" }) continue;

                var before = previous is not null && views.Count < previous.Count ? previous[views.Count] : null;
                var view = ItemViewOf(shown.Index, shown.Item, faction, population, steal?.Invoke(shown.Item), before);
                same &= ReferenceEquals(view, before);
                views.Add(view);
            }

            if (same && previous is not null && previous.Count == views.Count) return previous;

            return views.Count == 0 ? Array.Empty<InventoryItemView>() : Array.AsReadOnly(views.ToArray());
        }
        finally
        {
            views.Clear();
        }
    }

    /// <summary>
    /// One item of <see cref="ItemsOf"/>, with its stolen mark for its holder's <paramref name="faction"/> (<see cref="WithStolenMark"/>).
    /// </summary>
    InventoryItemView ItemViewOf(int index, Items.ItemInstance item, int faction, PopulationData? population, float? steal, InventoryItemView? before)
    {
        var (from, owner) = VisibleMark(item, faction, population);
        if (before is not null && before.StolenFrom == from && before.StolenOwner == owner && before.Matches(index, item, steal))
            return before;

        return MarkedItem(InventoryItemView.Of(index, item, steal), from, owner);
    }

    /// <summary>
    /// <paramref name="view"/> of <paramref name="item"/> with the stolen faction and the robbed character's name, only when the item counts as
    /// stolen for its holder's <paramref name="faction"/> (<see cref="Items.ItemInstance.IsStolenFor"/>): a character's, or a storage's or
    /// container's owner faction, the building being the holder there (<c>FUN_14079e550</c>, <b>Verified</b> in the decompile).
    /// </summary>
    internal InventoryItemView WithStolenMark(InventoryItemView view, Items.ItemInstance item, int faction, PopulationData? population)
    {
        var (from, owner) = VisibleMark(item, faction, population);
        return MarkedItem(view, from, owner);
    }

    /// <summary>
    /// Apply a visible theft mark to an otherwise neutral view.
    /// </summary>
    static InventoryItemView MarkedItem(InventoryItemView view, int from, string? owner) =>
        from < 0 ? view : view with { StolenFrom = from, StolenOwner = owner };

    /// <summary>
    /// Read the holder-dependent fields even when the item and its stack have not changed.
    /// </summary>
    (int From, string? Owner) VisibleMark(Items.ItemInstance item, int faction, PopulationData? population) =>
        item.IsStolenFor(faction, population)
            ? (item.StolenFrom, ShownOwnerNameOf(item.Owner, ShownPlace.Tooltip))
            : (-1, null);

    /// <summary>
    /// A code mod's bar (<see cref="CharacterCold.ModTaskBar"/>) as drawn: no caption shows as an empty one, and a fill that is not a number
    /// as empty.
    /// </summary>
    static TaskBar? ModBar(CharacterCold? c) => c?.ModTaskBar is { } bar
        ? new TaskBar(bar.Text ?? "", float.IsFinite(bar.Progress) ? Math.Clamp(bar.Progress, 0, 1) : 0)
        : null;

    /// <summary>
    /// The bar of Task_PickLock and Task_PickLock_Shackles (docs/game/locks.md "Lockpicking"): "Lockpicking (Chance {p}%)" with the cage penalty,
    /// filled pick time / next-roll time, while the picker is at the lock (not walking to it).
    /// </summary>
    TaskBar? PickBar(CharacterCold c, byte task)
    {
        if (task == (byte)CharacterTask.GoTo) return null;

        var l = c.PickingLock is { } id ? Fixtures.Find(id)?.Lock
            : c.Shackles is { Work: Locks.ShackleWork.Pick } job && Characters.TryResolveNext(job.Wearer, out int w)
                ? Locks.LockSystem.WornShackles(Characters.Cold(w))?.Lock
                : null;
        if (l is not { EffectivelyLocked: true }) return null;

        float chance = Locks.Lockpicking.RollChance(c, l.Level);
        string text = Loc.Tr("Lockpicking (Chance {1}%)", MathF.Round(chance * 100));
        return new TaskBar(text, l.NextRoll > 0 ? Math.Clamp(l.PickTime / l.NextRoll, 0, 1) : 0);
    }

    /// <summary>
    /// The bar of Task_CutLock and Task_CutShackles (docs/game/locks.md "Cutting and breaking"): "Cutting: {n}", n the lock's hardness x 10 cut to a
    /// whole number (<c>FUN_140359f80</c>, <b>Verified</b>), while the cutter is at the lock (not walking to it). The original sets the caption only;
    /// the fill stays empty (engine choice).
    /// </summary>
    TaskBar? CutBar(CharacterCold c, byte task)
    {
        if (task == (byte)CharacterTask.GoTo) return null;

        var l = c.ForcingLock is { } id && c.Force == Locks.LockForce.Tools ? Fixtures.Find(id)?.Lock
            : c.Shackles is { Work: Locks.ShackleWork.Cut } job && Characters.TryResolveNext(job.Wearer, out int w)
                ? Locks.LockSystem.WornShackles(Characters.Cold(w))?.Lock
                : null;
        if (l is not { EffectivelyLocked: true }) return null;

        return new TaskBar(Loc.Tr("Cutting: {1,num}", (int)(l.Hardness * 10)), 0);
    }

    /// <summary>
    /// The bar of Task_LockDoor and Task_UnlockDoor (<c>ProgressBarTask</c>, captions "Locking" and "Unlocking", <b>Verified</b>
    /// <c>FUN_140351fd0</c>, <c>FUN_140352140</c>), while the character works the lock (<see cref="CharacterCold.LockWork"/>).
    /// </summary>
    TaskBar? LockBar(CharacterCold c) => c.LockWork.Tick >= 0 && c.LockWork.Tick >= Tick - 1   // -1 is never (also tick - 1 at tick 0)
        ? new TaskBar(c.LockWork.Locking ? Loc.Tr("Locking") : Loc.Tr("Unlocking"), c.LockWork.Fill)
        : null;

    /// <summary>
    /// The bar of Task_AddMaterialsToBuilding (docs/game/buildings-production.md "Material delivery"): "Adding materials", filled from 0 to 1 over
    /// 5 seconds (<see cref="CharacterCold.BuildBar"/>) once delivery starts at the site (not while walking to it).
    /// </summary>
    static TaskBar? DeliverBar(CharacterCold c, byte task) => (CharacterTask)task == CharacterTask.DeliverMaterials && c.BuildBar > 0
        ? new TaskBar(Loc.Tr("Adding materials"), Math.Clamp(c.BuildBar, 0, 1))
        : null;

    /// <summary>
    /// The bar of Task_Prospecting (docs/game/ai-tasks.md "Prospecting"): "Prospecting", filled from 0 to 1 over
    /// <see cref="Production.ProductionSystem.ProspectSeconds"/> (<see cref="CharacterCold.Prospecting"/>).
    /// </summary>
    static TaskBar? ProspectBar(CharacterCold c, byte task) => (CharacterTask)task == CharacterTask.Prospect && c.Prospecting is { } p
        ? new TaskBar(Loc.Tr("Prospecting"), Math.Clamp(p / Production.ProductionSystem.ProspectSeconds, 0, 1))
        : null;

    /// <summary>
    /// The bar of Task_UseTrainingDummy (docs/game/ai-tasks.md "Finders of the jobs"): "Training", filled with the trained stat's fraction, while the
    /// user works the dummy.
    /// </summary>
    TaskBar? TrainBar(CharacterCold c)
    {
        if (!c.Operating || c.OperateSite is not { } site || Machines.Find(site) is not { Data.IsTraining: true } m || c.Stats is not { } stats)
            return null;

        float stat = stats[(StatsEnumerated)m.Data.Stat];
        return new TaskBar(Loc.Tr("Training"), stat - MathF.Floor(stat));
    }

    /// <summary>
    /// The lookers watching a sneaker (its watcher list), for the stealth arrows.
    /// </summary>
    WatcherView[] WatchersOf(CharacterCold cold)
    {
        if (cold.Watchers is not { Count: > 0 } list) return [];

        long lapse = Tick - (long)MathF.Ceiling(AggroSystem.WatcherSeconds / TickSeconds);
        var views = s_watcherScratch ??= [];
        views.Clear();

        foreach (var w in list)
        {
            if (w.Tick >= lapse && Characters.TryResolveNext(w.Looker, out int slot) && Characters.Cold(slot) is { CarriedBy.IsNone: true })
                views.Add(new WatcherView(Characters.Previous[slot].Position, w.Level));
        }

        return views.Count == 0 ? [] : views.ToArray();
    }

    /// <summary>
    /// Shackles worn in the boots or armour section, locked or not (<see cref="Locks.LockSystem.CuffSection"/>; the original's flag 0x10,
    /// <c>FUN_1405c8a10</c>). A loop, not Any with a lambda: it runs for every character on every publish.
    /// </summary>
    static bool WearsLocked(Items.Inventory worn)
    {
        foreach (var item in worn.Items)
            if (item.IsLocked && Locks.LockSystem.CuffSection(item.Section)) return true;

        return false;
    }

    /// <summary>
    /// The body status of a character: blood, worst part, hunger, its care and whether it needs first aid or repairs.
    /// </summary>
    static BodyStatus BodyOf(CharacterCold cold, MedicalState med, RaceData race, byte task, in MedicalState.PartSummary summary)
    {
        // The quick right click's tests (FUN_1407fb410): the organic need score above 0.01 is first aid (order 25), else the robot one is robot
        // repair (60).
        float capacity = MathF.Max(MedicalState.BloodCapacity(race, cold.Stats?.Strength ?? 50, med.HasStatsObject, med.ScaleK, med.ScaleZ), 1);
        var (organicNeed, robotScore) = med.FirstAidNeeds(race, capacity, med.ExtraBloodLoss);
        bool organic = organicNeed > MedicalState.AidNeedFloor;
        bool robotNeed = robotScore > MedicalState.AidNeedFloor;
        bool robot = !organic && robotNeed;
        return new(med.Blood / capacity, summary.Worst, med.Hunger, med.Unconscious, med.Dead, organic || robot,
            task == (byte)CharacterTask.Treat ? CareKind.Treating : task == (byte)CharacterTask.Rest ? CareKind.Resting : CareKind.None,
            cold.MedicJob, cold.RescueJob,
            med.NeedsSplint(race, 50), med.KoTimer, med.PlayingDead, med is { StayingLow: true, Prone: true, Crawling: false }, robot)
        { NeedsOrganicAid = organic, NeedsRepairs = robotNeed, BeingEaten = med.EatenCountdown > 0, Coma = med.Coma, Crawling = med.Crawling,
            RightArmDisabled = summary.Aggregates.RightArmDisabled, Bleeding = cold.WaterState == 0 && !med.Dead ? med.Bleeding : 0 };
    }

    #endregion

    #region HUD and skills

    /// <summary>
    /// The HUD's numbers of a selected character (docs/game/ui-screens.md section 4). The stats panel lists what the character fights with:
    /// Crossbows, Precision and Perception in ranged mode with a crossbow, else Martial Arts unarmed or Attack and Defense with a melee weapon; then
    /// Strength, Dexterity, Toughness and, but in ranged mode, Dodge; the lines and their tooltips are <see cref="HudTips"/>'s.
    /// </summary>
    HudView HudOf(CharacterId id, CharacterCold cold, MedicalState med, RaceData race, CharacterStats stats, in CharacterHot hot,
        Combat.CombatSystem? combat,
        GameConstants? constants, bool inBuilding, bool inside, Data.GameDatabase? db = null)
    {
        if (Settings.Server is null) return MakeHud(id, cold, med, race, stats, in hot, combat, constants, inBuilding, inside, db);

        if (!RepeatedPublish && cold.KeptHud is { } kept && Tick - kept.Tick < ServerHudTicks)
        {
            var prior = kept.View;
            if (prior.Blood.Equals(med.Blood) && prior.Bleeding.Equals(med.Bleeding) && prior.Fed.Equals(med.Fed)) return prior;

            return prior with { Blood = med.Blood, Bleeding = med.Bleeding, Fed = med.Fed };
        }

        var view = MakeHud(id, cold, med, race, stats, in hot, combat, constants, inBuilding, inside, db);
        cold.KeptHud = new Publishing.KeptHud(Tick, view);
        return view;
    }

    /// <summary>
    /// The ticks a server keeps a character's stat lines and tooltips for: they are long lists of texts, and every player's selection asks for them at
    /// each update. Its blood and food are always the tick's.
    /// </summary>
    const int ServerHudTicks = 10;

    /// <summary>
    /// The HUD <see cref="HudOf"/> gives, made from the character's state now.
    /// </summary>
    HudView MakeHud(CharacterId id, CharacterCold cold, MedicalState med, RaceData race, CharacterStats stats, in CharacterHot hot,
        Combat.CombatSystem? combat, GameConstants? constants, bool inBuilding, bool inside, Data.GameDatabase? db)
    {
        // Movement +0x24 currentlyMoving: the current speed (+0xb8, the Athletics line's too) above 0.1 (CharMovement::update).
        bool moving = hot.Velocity.X * hot.Velocity.X + hot.Velocity.Z * hot.Velocity.Z > 0.1f * 0.1f;
        int mode = combat?.StatsDisplayMode(id, cold, moving) ?? (cold.Fighter is { Unarmed: false } ? 0 : 1);
        var hc = combat?.HudNumbers(this, id.Slot, cold);
        var bodies = SystemOf<BodySystem>();
        var rawExtended = (!cold.IsPlayer || cold.Extended.RunValue <= 0) && bodies is not null
            ? bodies.ExtendedFor(this, id.Slot, cold, med, race, stats, in hot)
            : cold.Extended;
        var lines = HudTips.Lines(cold, med, stats, hc, constants, inBuilding, inside, mode, rawExtended);
        bool combatMode = combat is not null && CharacterFacts.InCombatMode(combat, Characters, id, cold, true, true);
        var extended = bodies is not null ? bodies.WithCombatMode(rawExtended, cold, combatMode) : rawExtended;
        bool stealthMode = (cold.Orders & CharacterOrders.Sneak) != 0 && !combatMode;
        return new HudView(med.Blood, MedicalState.BloodCapacity(race, stats.Strength, med.HasStatsObject, med.ScaleK, med.ScaleZ), med.Bleeding,
            cold.Fighter?.EncumbranceFactor ?? 1, lines.AsReadOnly(), extended)
        {
            BleedRate = race.BleedRate,
            Fed = med.Fed,
            Robot = race.IsRobot,
            RaceHungerRate = race.HungerRate,
            ExtendedTips = extended is { } x ? HudTips.Extended(cold, med, race, stats, x, constants, stealthMode) : null,
            Skill = SkillLine(id, cold, med, race, stats, hot, combat, mode),
            KoPoint = constants is null ? null : MedicalState.KoPoint(constants, stats.ScaledToughness),
            BloodDownBelow = med.BloodDownBelow,
            StarvationKoPoint = constants is null ? null : MedicalState.StarvationKoThreshold(constants, stats.ScaledToughness, med.Fed > 0),
            StatReadouts = HudTips.StatsWindow(cold, med, race, stats, hc, constants, db, rawExtended),
            RaceName = race.Name,
            EffectiveSkills = Array.AsReadOnly(HudTips.EffectiveSkills(cold, med, stats, hc, constants, inBuilding, inside, rawExtended)),
        };
    }

    /// <summary>
    /// The state panel's "Current Skill" line (the HUD update's panel 3, docs/game/ui-screens.md section 4): the skill the job used this tick at its
    /// effective level with its tooltip (<see cref="SkillTermsOf"/>); else, with the stats display mode 2 or the ranged controller's combat mode, the
    /// crossbow's accuracy error; else, in a melee fight, the class of the weapon in hand at its trained level with its damage; else Stealth when
    /// sneaking, Athletics when moving faster than 9 units a second. Swimming replaces it with the swim speed. Picking a lock is Lockpicking.
    /// </summary>
    CurrentSkillView? SkillLine(CharacterId id, CharacterCold cold, MedicalState med, RaceData race, CharacterStats stats, in CharacterHot hot,
        Combat.CombatSystem? combat,
        int mode)
    {
        float encumbrance = cold.Fighter?.EncumbranceFactor ?? 1;
        if (cold.WaterState == 3)
            return new(StatsEnumerated.Swimming, "Swimming", cold.SwimSpeed, Speed: true) { Swim = SwimTermsOf(cold, med, race, stats, encumbrance) };

        var stat = cold.SkillInUseTick >= Tick - 1
            ? cold.SkillInUse
            : PickBar(cold, hot.Task) is not null ? StatsEnumerated.Lockpicking : StatsEnumerated.None;

        if (stat != StatsEnumerated.None)
        {
            var terms = SkillTermsOf(cold, med, stats, stat);
            return new(stat, null, MathF.Round(terms.Total), terms.Penalised, Terms: terms);
        }

        // getGUIStatsDisplayMode 2 or the ranged controller's combat mode (a shooting fight, a manned turret; no target test), with a crossbow: its
        // accuracy with Crossbows, or with Turrets when Character +0x3d8 (the last weapon category the HUD saw in a melee fight) is 7.
        bool aiming = mode == 2 || Combat.CombatSystem.RangedCombatMode(cold);

        if (aiming)
        {
            var aimStat = cold.LastWeaponCategory == (int)Data.Gameplay.Combat.WeaponCategory.Turret
                ? StatsEnumerated.Turrets
                : StatsEnumerated.Crossbows;
            if (Combat.CombatSystem.HudAccuracy(cold, aimStat) is { } aim)
                return new(aimStat, "Accuracy Error:", aim.Deviation) { Accuracy = new(aim.Weapon, aim.Skill, aim.Deviation) };
        }
        else if (combat?.MeleeCombatMode(id, cold) == true)
        {
            // The HUD writes Character +0x3d8 from the weapon in hand (getCurrentWeapon; the FISTS weapon with nothing drawn), then labels by it. The
            // only writer besides the constructor, so this display state lives on the character; each character is published by one worker, so the
            // write does not race.
            cold.LastWeaponCategory = Combat.CombatSystem.HandCategory(cold);
            // A weapon naming a code mod's skill is labelled by that skill (Meitou; the original has none).
            var (label, skill) = Combat.CombatSystem.HandModSkill(cold) is { } mod
                ? (mod.Label + ":", cold.Fighter!.Weapon!.Skill)
                : cold.LastWeaponCategory switch
                {
                    3 => ("Heavy:", StatsEnumerated.HeavyWeapons),
                    0 => ("Katana:", StatsEnumerated.Katanas),
                    4 => ("Hacker:", StatsEnumerated.Hackers),
                    1 => ("Sabre:", StatsEnumerated.Sabres),
                    5 => ("Martial Arts:", StatsEnumerated.MartialArts),
                    8 => ("Polearm:", StatsEnumerated.Polearms),
                    _ => ((string?)null, StatsEnumerated.None),
                };
            if (label is not null)
                return new(skill, label, (int)stats[skill]) { Damage = combat.HudDamage(this, id.Slot, cold) };
        }

        if ((cold.Orders & CharacterOrders.Sneak) != 0)
        {
            float s = Orders.Stealth(cold);
            int total = (int)(s * 100), trained = (int)stats[StatsEnumerated.Stealth];
            // FUN_14088f9a0's "Max speed:" lerps once more from the stats' S (the panel's run speed), which already carries the sneaking cap.
            float t = MathF.Max(0, (s - 0.1f) / 0.8f), top = cold.StatsTopSpeed ?? hot.MaxSpeed;
            return new(StatsEnumerated.Stealth, "Stealth:", total)
            {
                Base = trained,
                Stealth = new(trained, 12 + (top - 12) * t, XpService.SneakRate(BodySystem.PaidExposureOf(this, id.Slot, cold)),
                !cold.Carrying.IsNone, med.Prone, (int)((1 - encumbrance) * 100), (int)((med.StealthBodyFactor(stats.ScaledToughness) - 1) * 100),
                (int)(((cold.Fighter?.StealthMult ?? 1) - 1) * 100), (int)((med.LegItemFactor(StatsEnumerated.Stealth) - 1) * 100), total)
            };
        }

        float speed = MathF.Sqrt(hot.Velocity.X * hot.Velocity.X + hot.Velocity.Z * hot.Velocity.Z);
        if (speed <= 9) return null;

        return new(StatsEnumerated.Athletics, "Athletics:", (int)stats.Athletics)
        {
            Athletics = new((int)stats.Athletics, Speed.RunValue(race, stats), (int)((1 - Speed.LegFactor(med)) * 100),
                (int)((1 - encumbrance) * 100), cold.Fighter?.AthleticsFactor ?? 1, (int)((med.LegItemFactor(StatsEnumerated.Athletics) - 1) * 100),
                cold.StatsTopSpeed ?? hot.MaxSpeed)   // FUN_14088e780's "Total speed:", the stats' S
        };
    }

    /// <summary>
    /// The Swimming line's tooltip (the HUD update): the trained level, the base swim speed (<see cref="Bodies.Speed.SwimBase"/>), the leg term with
    /// 0.6 per unusable arm, the hunger term, the encumbrance and the limb items' factor (all four limbs) as percentages, whether both arms are
    /// broken, and the current swim speed.
    /// </summary>
    static SwimTerms SwimTermsOf(CharacterCold cold, MedicalState med, RaceData race, CharacterStats stats, float encumbrance)
    {
        bool left = med.ArmWorks(left: true), right = med.ArmWorks(left: false);
        float legs = Speed.LegFactor(med) * (left ? 1 : 0.6f) * (right ? 1 : 0.6f);
        float items = med.LegItemFactor(StatsEnumerated.Swimming) * med.ArmItemFactor(StatsEnumerated.Swimming);
        return new(stats[StatsEnumerated.Swimming], Speed.SwimBase(race, stats), (int)((1 - legs) * 100),
            (int)((1 - Speed.HungerFactor(med.Hunger)) * 100),
            (int)((1 - encumbrance) * 100), (int)((1 - items) * 100), !left && !right, cold.SwimSpeed);
    }

    /// <summary>
    /// A skill's tooltip terms (<c>FUN_140890b00</c>): the stat multiplier (<c>FUN_1406457e0</c>) asked for one term at a time, injuries (the limb
    /// term), hunger, weather (the dust factor), darkness (the light term), robotics (fitted limbs and the disabled-arm 0.66) and, but for strength
    /// and perception, the worn gear (perception has its armour bonus, added to the level before the multiplier, instead); for strength the 0.66 of a
    /// disabled arm again as the missing arm penalty. The total is the stat with every term.
    /// </summary>
    internal static (float Level, int Penalty) EffectiveSkill(CharacterCold cold, MedicalState med, CharacterStats stats, StatsEnumerated stat)
    {
        var factors = (cold.Fighter?.Factors ?? StatFactors.None) with { Stun = med.DustStatFactor };
        float multiplier = med.StatMultiplier(stat, StatUse.All, factors);
        return ((stats[stat] + Combat.CombatSystem.GearBonus(cold, stat)) * multiplier, (int)((1 - multiplier) * 100));
    }

    /// <summary>
    /// The terms of a skill's effective level for the skill line: the stat factors and penalties that apply to it.
    /// </summary>
    static SkillTerms SkillTermsOf(CharacterCold cold, MedicalState med, CharacterStats stats, StatsEnumerated stat)
    {
        var factors = (cold.Fighter?.Factors ?? StatFactors.None) with { Stun = med.DustStatFactor };

        int Term(StatUse use) => (int)((1 - med.StatMultiplier(stat, use, factors)) * 100);

        bool robotics = med.Parts.Any(p => p.Limb == LimbState.Replaced && p.Replacement is not null);
        int gear = stat is StatsEnumerated.Strength or StatsEnumerated.Perception ? 0 : Term(StatUse.LimbItems);
        int missingArm = stat == StatsEnumerated.Strength && med.Aggregates().EitherArmDisabled ? 33 : 0;
        int bonus = Combat.CombatSystem.GearBonus(cold, stat);
        return new(stats[stat], Term(StatUse.Limbs), Term(StatUse.Hunger), Term(StatUse.Stun), Term(StatUse.Light), Term(StatUse.DamageState),
            robotics, gear, missingArm, (stats[stat] + bonus) * med.StatMultiplier(stat, StatUse.All, factors), bonus);
    }

    #endregion
}
