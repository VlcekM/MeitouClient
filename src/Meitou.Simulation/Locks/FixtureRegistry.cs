using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.World;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Crime;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Towns;

namespace Meitou.Simulation.Locks;

/// <summary>
/// The world's doors, lockable containers, cages and beds (docs/simulation.md "Cages, beds and locks"; the original's rules in docs/game/locks.md and
/// docs/game/economy.md 11.5). A town's fixtures are registered once, when the population first spawns it (<see cref="RegisterSite"/>), in building
/// order, and stay when the town unloads. Lock levels are rolled from the world seed and the fixture's id, so the order towns load in never changes
/// them. Everything here runs in serial phases (or before the first tick).
/// <list type="bullet">
/// <item><b>Locks</b>: level = owner faction's <c>doors lock level</c> + uniform int in [-r, r] (<c>lock level random</c>) + the record's <c>lock
/// level bonus</c> (a door's own, its hardness the parent's), doors at least 1, others at least 0, at most 100; locks start unlocked; the owner is
/// the placement's <c>owner faction ID</c>, else the town's.</item>
/// <item><b>Doors</b>: the squad's <c>initial door state</c> applies when its home is assigned (<see cref="ApplyInitialDoorState"/>).
/// <see cref="Doors"/> hears a building as
/// blocked for paths while every one of its doors is effectively locked and none broken (<b>engine choice</b>: the navmesh has one door state per
/// building).</item>
/// <item><b>Cages</b>: <see cref="FindCage"/> (the original's weights, cages a carrier cannot reach left out), <see cref="Imprison"/> (recorded in
/// <see cref="CagingsOf"/> and <see cref="Caged"/>),
/// <see cref="Release"/>, <see cref="GetOut"/>, <see cref="LiftOut"/>; beds <see cref="FindBed"/> (the original's bed search), <see cref="EnterBed"/>
/// / <see cref="LeaveBed"/> (orders and trips: <see cref="BedSystem"/>).</item>
/// </list>
/// </summary>
public sealed partial class FixtureRegistry
{
    #region Fixtures and lookups

    /// <summary>
    /// The cage finder's distance scale: weight clamp(1 - d^2 / 4608^2, 1e-5, 1), x100 for the carrier's faction, x100 in its home (economy.md 11.7,
    /// <b>Observed</b>).
    /// </summary>
    public const float CageSearchScale = 4608;

    /// <summary>
    /// BuildingDesignation 7, the police station (the bounty desk squads' and the police's <c>building designation</c>).
    /// </summary>
    const int PoliceDesignation = 7;

    /// <summary>
    /// A sentence above this bounty is <see cref="LifeSentence"/> hours (economy.md 11.5).
    /// </summary>
    public const int LifeBounty = 25000;

    /// <summary>
    /// A life sentence's length.
    /// </summary>
    public const float LifeSentence = 999999;

    /// <summary>
    /// Every fixture, in registration order.
    /// </summary>
    readonly List<Fixture> _all = [];

    /// <summary>
    /// The fixtures by id.
    /// </summary>
    readonly Dictionary<string, Fixture> _byId = new(StringComparer.Ordinal);

    /// <summary>
    /// The fixtures of each registered building, by building key.
    /// </summary>
    readonly Dictionary<string, List<Fixture>> _byBuilding = new(StringComparer.Ordinal);

    /// <summary>
    /// The registered buildings' keys, in registration order.
    /// </summary>
    readonly List<string> _buildings = [];

    /// <summary>
    /// Fixture registration changes outside the player-building pass also have to be checked at the next structural revision.
    /// </summary>
    internal Construction.SiteJournal BuildingChanges { get; } = new();

    /// <summary>
    /// The sites whose buildings are registered.
    /// </summary>
    readonly HashSet<int> _sites = [];

    /// <summary>
    /// The buildings whose squad's initial door state was applied.
    /// </summary>
    readonly HashSet<string> _initialApplied = new(StringComparer.Ordinal);

    /// <summary>
    /// The cages of the nests out of the world that the original would have in its zone files: the ones that held somebody, and the loaded save's own
    /// (<see cref="NestPiece.FromSave"/>), as they were left.
    /// </summary>
    readonly List<CampCage> _leftCages = [];

    /// <summary>
    /// The entries behind <see cref="DroppedCages"/>.
    /// </summary>
    readonly HashSet<Saving.SavedPiece> _droppedCages = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The Open to public flag of the player's town buildings (the original's Building+0xc8, saved as <c>is public day</c>): set by the panel or
    /// read from a save.
    /// </summary>
    readonly Dictionary<string, bool> _publicFlags = new(StringComparer.Ordinal);

    /// <summary>
    /// The functionality record of each building record, by id; derived from the data.
    /// </summary>
    readonly Dictionary<string, GameRecord?> _functions = new(StringComparer.Ordinal);

    /// <summary>
    /// Set while <see cref="RegisterAdded"/> registers a building the level editor placed: its containers take no original contents
    /// (<see cref="ReadOriginalContents"/>).
    /// </summary>
    bool _editing;

    /// <summary>
    /// (cage id, faction) -> the game hour until which a walk there is known to fail (engine: the "no path" memo of FindCage). Sorted, so it
    /// hashes in a fixed order.
    /// </summary>
    readonly SortedDictionary<(string Cage, int Faction), double> _unreachable = new(Comparer<(string Cage, int Faction)>.Create((a, b) =>
        string.CompareOrdinal(a.Cage, b.Cage) is var c and not 0 ? c : a.Faction.CompareTo(b.Faction)));

    /// <summary>
    /// The cagings of the tick <see cref="_cagingsTick"/>.
    /// </summary>
    readonly List<Imprisonment> _cagings = [];

    /// <summary>
    /// The tick of <see cref="_cagings"/> (-1: none).
    /// </summary>
    long _cagingsTick = -1;

    /// <summary>
    /// The door gate of the paths (null: none), told when a building's doors block.
    /// </summary>
    IDoorGate? _doors;

    /// <summary>
    /// The number of fixtures.
    /// </summary>
    public int Count => _all.Count;

    /// <summary>
    /// Every fixture, in registration order.
    /// </summary>
    public IReadOnlyList<Fixture> All => _all;

    /// <summary>
    /// Every cage, in registration order (the cages of <see cref="All"/>): the finders walk this, not every fixture. Built on the first read after the
    /// fixtures changed (<see cref="DropDerivedLists"/>); a parallel read at worst builds it twice.
    /// </summary>
    public IReadOnlyList<Fixture> Cages => _cageList ??= [.. _all.Where(f => f.Kind == FixtureKind.Cage)];

    /// <summary>
    /// Every door fixture, in registration order (the doors of <see cref="All"/>).
    /// </summary>
    internal IReadOnlyList<Fixture> DoorFixtures => _doorList ??= [.. _all.Where(f => f.Kind == FixtureKind.Door)];

    /// <summary>
    /// Every door of a gate (<see cref="Fixture.IsGate"/>), in registration order; a parallel read at worst builds it twice.
    /// </summary>
    internal IReadOnlyList<Fixture> GateDoors => _gateList ??= [.. _all.Where(f => f.Kind == FixtureKind.Door && f.IsGate)];

    /// <summary>
    /// Every torture rack fixture, in registration order.
    /// </summary>
    internal IReadOnlyList<Fixture> Racks => _rackList ??= [.. _all.Where(f => f.Rack)];

    /// <summary>
    /// Whether building <paramref name="buildingId"/> has any registered bed fixture (<see cref="FixtureKind.Bed"/>).
    /// </summary>
    internal bool HasBed(string buildingId)
    {
        foreach (var f in OfBuilding(buildingId))
            if (f.Kind == FixtureKind.Bed) return true;

        return false;
    }

    /// <summary>
    /// The fixture <paramref name="id"/> (null: none).
    /// </summary>
    public Fixture? Find(string id) => _byId.GetValueOrDefault(id);

    /// <summary>
    /// Bumped whenever a fixture or a town seat is added, replaced or removed, so whenever <see cref="Find"/> or <see cref="FindSeat"/> may answer
    /// otherwise (with every <see cref="DropDerivedLists"/>, which each change of the fixtures by id calls, and each change of the seats): what a
    /// cache of a lookup by id compares. Never goes down.
    /// </summary>
    internal long IdsRevision { get; private set; }

    /// <summary>
    /// The fixtures of a placed building (its doors, own lock, interior cages, containers and beds).
    /// </summary>
    public IReadOnlyList<Fixture> OfBuilding(string buildingInstance) => _byBuilding.TryGetValue(buildingInstance, out var l) ? l : [];

    /// <summary>
    /// The doors among <see cref="OfBuilding"/> of a placed building, in its order, remembered on the site until a fixture comes or goes.
    /// </summary>
    internal Fixture[] DoorsOf(Construction.BuildSite site)
    {
        if (site.Doors is { } known && known.Revision == IdsRevision) return known.Fixtures;

        Fixture[] doors = [.. OfBuilding(site.Id).Where(f => f.Kind == FixtureKind.Door)];
        site.Doors = new Construction.BuildSite.KnownDoors(IdsRevision, doors);
        return doors;
    }

    /// <summary>
    /// Whether the site's buildings are registered.
    /// </summary>
    public bool IsRegistered(int site) => _sites.Contains(site);

    /// <summary>
    /// Navigation's door table (null: headless, nothing to tell). Setting it tells it every registered building's state.
    /// </summary>
    public IDoorGate? Doors
    {
        get => _doors;
        set
        {
            _doors = value;
            _doorPicks = null;
            _doorsByCell = null;
            _doorsByBuilding = null;
            foreach (var b in _buildings) SyncDoors(b);
        }
    }

    /// <summary>
    /// The GAMESTATE_BUILDING records of a loaded save by building instance id (<see cref="Saving.SaveLoader"/>): a building registered later takes
    /// its lock and door state from them.
    /// </summary>
    public IReadOnlyDictionary<string, FcsRecord>? Saved { get; set; }

    /// <summary>
    /// The player faction's string id in the loaded save; null without a save.
    /// </summary>
    public string? SavedPlayer { get; set; }

    /// <summary>
    /// The placements of a loaded save's building lists by building instance id (<see cref="Saving.HeldSave.BuildingSpots"/>): a prisoner whose <c>in
    /// what</c> names a generated interior cage binds to the interior cage fixture of the same record at that place (<see cref="Bind"/>).
    /// </summary>
    public IReadOnlyDictionary<string, SavedSpot>? SavedSpots { get; set; }

    /// <summary>
    /// The loaded save's entries of the towns' layout objects (<see cref="Saving.SavedPieces"/>); null without a save.
    /// </summary>
    public Saving.SavedPieces? SavedPieces { get; set; }

    /// <summary>
    /// The item factory a loaded save's container contents are made with (<see cref="ContainerSave"/>); set by the loader.
    /// </summary>
    public Items.ItemFactory? Items { get; set; }

    /// <summary>
    /// Restores stolen marks on items read from a loaded save's furniture container (<see cref="ReadOriginalContents"/>); set by the loader.
    /// </summary>
    internal Action<Items.Inventory, int>? NoteContainerOwners { get; set; }

    /// <summary>
    /// Resolves a faction id to its index for <see cref="ContainerSave.Read"/>; set by the loader.
    /// </summary>
    internal Func<string, int>? FactionIndexOf { get; set; }

    /// <summary>
    /// The factions by index for <see cref="Saving.FurnitureInventorySave.Read"/> comparison snapshots; set by the loader.
    /// </summary>
    internal IReadOnlyList<Data.Gameplay.FactionData>? SavedFactions { get; set; }

    /// <summary>
    /// The registered buildings, in registration order.
    /// </summary>
    public IReadOnlyList<string> Buildings => _buildings;

    #endregion

    #region Published spots

    /// <summary>
    /// The container spots last built (null: gather the containers and build them again).
    /// </summary>
    IReadOnlyList<ContainerSpot>? _containerSpots;

    /// <summary>
    /// Every container with an inventory in registration order, rebuilt when fixtures change.
    /// </summary>
    List<Fixture>? _containerList;

    /// <summary>
    /// Cell size (world units) of the spatial bed index (<see cref="_bedsByCell"/>).
    /// </summary>
    const float BedCellSize = 256f;

    /// <summary>
    /// Cell size (world units) of the spatial door index (<see cref="_doorsByCell"/>).
    /// </summary>
    const float DoorCellSize = 64f;

    /// <summary>
    /// Lazy spatial index over <see cref="Beds"/> keyed by 256-unit cell with registration order for exact tie-breaking; cleared on fixture or spot
    /// changes.
    /// </summary>
    Dictionary<long, List<(Fixture Bed, int Order)>>? _bedsByCell;

    /// <summary>
    /// Lazy index of <see cref="Beds"/> grouped by world zone (<see cref="WorldLayout.ZoneOf(double, double)"/>) in registration order; cleared on
    /// fixture changes.
    /// </summary>
    Dictionary<ZoneCoordinate, List<Fixture>>? _bedsByZone;

    /// <summary>
    /// Immutable spatial door cell index paired with the grid margin it was built for, published atomically via <see cref="_doorsByCell"/>.
    /// </summary>
    sealed record DoorCellIndex(Dictionary<long, List<(Fixture Door, int Order)>> Cells, float GridMargin);

    /// <summary>
    /// Lazy spatial index over <see cref="DoorFixtures"/> with resolved <see cref="DoorSpot"/>, keyed by 64-unit cell. Each door is entered into
    /// every cell overlapped by its leaf plus maximum walker/leaf query reach and grid margin; cleared on fixture set or spot changes.
    /// </summary>
    DoorCellIndex? _doorsByCell;

    /// <summary>
    /// Containers indexed by zone-sized grid cell (<see cref="WorldLayout.ZoneSize"/>) with their index in <see cref="Containers"/> for exact
    /// registration-order tie-breaking; built lazily and dropped with <see cref="DropDerivedLists"/>.
    /// </summary>
    Dictionary<long, List<(Fixture Fixture, int Order)>>? _containersByCell;

    /// <summary>
    /// Synchronizes lazy rebuilds of <see cref="_outlying"/> so parallel look-round workers do not duplicate the scan.
    /// </summary>
    readonly object _outlyingLock = new();

    /// <summary>
    /// Count of container removals so <see cref="GetOutlyingContainers"/> can incrementally check only newly appended containers when none were
    /// removed.
    /// </summary>
    long _containerRemovals;

    /// <summary>
    /// The last <see cref="OutlyingContainers"/> found.
    /// </summary>
    OutlyingContainers? _outlying;

    /// <summary>
    /// Containers shared by storage searches and the published spots. Their inventories stay live. Published with release semantics so parallel
    /// worker lookups never observe a partially initialized list on weak memory models.
    /// </summary>
    internal IReadOnlyList<Fixture> Containers
    {
        get
        {
            if (Volatile.Read(ref _containerList) is { } ready) return ready;

            var built = new List<Fixture>();
            for (int i = 0; i < _all.Count; i++)
                if (_all[i].Contents is not null) built.Add(_all[i]);

            Volatile.Write(ref _containerList, built);
            return built;
        }
    }

    /// <summary>
    /// Visits every container in cells overlapping the circle of <paramref name="radius"/> round (<paramref name="x"/>, <paramref name="z"/>),
    /// handing each its fixture and registration order in <see cref="Containers"/>. Thread-safe once built.
    /// </summary>
    internal void ForEachContainerInRange<TState>(float x, float z, float radius, ref TState state, ContainerVisitor<TState> visit)
    {
        var cells = ContainersByCell();
        float r = radius + 1e-3f;
        int x0 = CellOf(x - r), x1 = CellOf(x + r);
        int z0 = CellOf(z - r), z1 = CellOf(z + r);
        for (int cx = x0; cx <= x1; cx++)
        for (int cz = z0; cz <= z1; cz++)
        {
            if (!cells.TryGetValue(CellKey(cx, cz), out var list)) continue;

            for (int i = 0; i < list.Count; i++) visit(list[i].Fixture, list[i].Order, ref state);
        }
    }

    /// <summary>
    /// Visits every container in the 3x3 zone-sized cells round (<paramref name="x"/>, <paramref name="z"/>), covering
    /// <see cref="WorldLayout.WithinOneZone"/>.
    /// </summary>
    internal void ForEachContainerNearZone<TState>(float x, float z, ref TState state, ContainerVisitor<TState> visit)
    {
        var cells = ContainersByCell();
        int cx0 = CellOf(x), cz0 = CellOf(z);
        for (int cx = cx0 - 1; cx <= cx0 + 1; cx++)
        for (int cz = cz0 - 1; cz <= cz0 + 1; cz++)
        {
            if (!cells.TryGetValue(CellKey(cx, cz), out var list)) continue;

            for (int i = 0; i < list.Count; i++) visit(list[i].Fixture, list[i].Order, ref state);
        }
    }

    /// <summary>
    /// The containers whose own town (<see cref="TownOfFixture(World, Fixture)"/>) is not the one whose radius holds them
    /// (<see cref="AiSystem.TownAt(PopulationData, World, Vector3)"/>), as in a house past its town's radius or in a nest: the ones a search round
    /// the town's centre can miss. Updated incrementally as new containers are appended, and rebuilt whole when structural building state, player-town
    /// geometry, building moves, or container removals change.
    /// </summary>
    sealed record OutlyingContainers(IReadOnlyList<Fixture> Of, long BuildingsRevision, long TownsRevision, int Moves, long Removals,
        int ScannedCount, (Fixture Fixture, int Order)[] List);

    /// <summary>
    /// Pre-warms <see cref="_outlying"/> on the tick thread before a parallel look round reads it.
    /// </summary>
    internal void PrepareOutlyingContainers(World world, PopulationData data) => _ = GetOutlyingContainers(world, data);

    /// <summary>
    /// Visits every container of <see cref="OutlyingContainers"/> with its registration order in <see cref="Containers"/>. Thread-safe.
    /// </summary>
    internal void ForEachOutlyingContainer<TState>(World world, PopulationData data, ref TState state, ContainerVisitor<TState> visit)
    {
        var found = GetOutlyingContainers(world, data);
        foreach (var (f, order) in found.List) visit(f, order, ref state);
    }

    /// <summary>
    /// Returns the up-to-date <see cref="OutlyingContainers"/> snapshot, extending incrementally when only new containers were appended.
    /// </summary>
    OutlyingContainers GetOutlyingContainers(World world, PopulationData data)
    {
        var containers = Containers;
        long buildingsRev = world.Buildings.Revision;
        long townsRev = world.Buildings.TownsRevision;
        int moves = world.Buildings.Moves;
        long removals = _containerRemovals;
        var found = Volatile.Read(ref _outlying);
        if (found is not null && found.Of == containers && found.BuildingsRevision == buildingsRev && found.TownsRevision == townsRev
            && found.Moves == moves && found.Removals == removals)
        {
            return found;
        }

        lock (_outlyingLock)
        {
            found = Volatile.Read(ref _outlying);
            if (found is not null && found.Of == containers && found.BuildingsRevision == buildingsRev && found.TownsRevision == townsRev
                && found.Moves == moves && found.Removals == removals)
            {
                return found;
            }

            bool canExtend = found is not null && found.BuildingsRevision == buildingsRev && found.TownsRevision == townsRev
                && found.Moves == moves && found.Removals == removals && found.ScannedCount <= containers.Count;
            int start = canExtend ? found!.ScannedCount : 0;
            var list = canExtend ? new List<(Fixture, int)>(found!.List) : new List<(Fixture, int)>();

            for (int i = start; i < containers.Count; i++)
            {
                var f = containers[i];
                if (IsOutlyingContainer(world, f, data)) list.Add((f, i));
            }

            found = new OutlyingContainers(containers, buildingsRev, townsRev, moves, removals, containers.Count, [.. list]);
            Volatile.Write(ref _outlying, found);
            return found;
        }
    }

    /// <summary>
    /// Whether container <paramref name="f"/>'s own town differs from the town whose radius holds its position.
    /// </summary>
    static bool IsOutlyingContainer(World world, Fixture f, PopulationData data)
    {
        CampaignTown own;
        if (f.Site >= 0) own = CampaignTown.OfSite(f.Site);
        else if (f.Wild >= 0) own = CampaignTown.OfNest(f.Wild);
        else if (world.Buildings.Find(f.Building) is { } site && Construction.TownLookup.MemberTown(world, site) is { } outpost)
            own = CampaignTown.OfPlayer(outpost.Number);
        else return false;   // TownOfFixture falls back to AiSystem.TownAt(data, world, f.Position), which always equals itself.

        return own != AiSystem.TownAt(data, world, f.Position);
    }

    /// <summary>
    /// Visitor for <see cref="ForEachContainerInRange{TState}"/>, <see cref="ForEachContainerNearZone{TState}"/> and
    /// <see cref="ForEachOutlyingContainer{TState}"/>.
    /// </summary>
    internal delegate void ContainerVisitor<TState>(Fixture fixture, int order, ref TState state);

    /// <summary>
    /// Beds in registration order, published with release semantics so parallel lookups never observe a partially initialized list.
    /// </summary>
    internal IReadOnlyList<Fixture> Beds
    {
        get
        {
            if (Volatile.Read(ref _bedList) is { } ready) return ready;

            var built = new List<Fixture>();
            for (int i = 0; i < _all.Count; i++)
                if (_all[i].Kind == FixtureKind.Bed) built.Add(_all[i]);
            Volatile.Write(ref _bedList, built);
            return built;
        }
    }

    /// <summary>
    /// Returns (building lazily) the 256-unit cell index over <see cref="Beds"/> with registration order.
    /// </summary>
    Dictionary<long, List<(Fixture Bed, int Order)>> BedsByCell()
    {
        if (Volatile.Read(ref _bedsByCell) is { } ready) return ready;

        var beds = Beds;
        var built = new Dictionary<long, List<(Fixture, int)>>();
        for (int i = 0; i < beds.Count; i++)
        {
            var f = beds[i];
            long key = CellKey(BedCellOf(f.Position.X), BedCellOf(f.Position.Z));
            if (!built.TryGetValue(key, out var list)) built[key] = list = [];
            list.Add((f, i));
        }

        Volatile.Write(ref _bedsByCell, built);
        return built;
    }

    /// <summary>
    /// Returns (building lazily) beds grouped by world zone (<see cref="WorldLayout.ZoneOf(double, double)"/>) in registration order.
    /// </summary>
    Dictionary<ZoneCoordinate, List<Fixture>> BedsByZone()
    {
        if (Volatile.Read(ref _bedsByZone) is { } ready) return ready;

        var beds = Beds;
        var built = new Dictionary<ZoneCoordinate, List<Fixture>>();
        for (int i = 0; i < beds.Count; i++)
        {
            var f = beds[i];
            var zone = WorldLayout.ZoneOf(f.Position.X, f.Position.Z);
            if (!built.TryGetValue(zone, out var list)) built[zone] = list = [];
            list.Add(f);
        }

        Volatile.Write(ref _bedsByZone, built);
        return built;
    }

    /// <summary>
    /// Ensures the spatial and per-zone bed caches are built on the tick thread before parallel bed searches read them.
    /// </summary>
    internal void PrepareBedSearches()
    {
        BedsByCell();
        BedsByZone();
    }

    /// <summary>
    /// 256-unit cell coordinate for <see cref="BedsByCell"/>.
    /// </summary>
    static int BedCellOf(float coord) => (int)MathF.Floor(coord / BedCellSize);

    /// <summary>
    /// Returns (building lazily) the 64-unit cell index over <see cref="DoorFixtures"/> whose <see cref="DoorSpotOf"/> is known. Each door is
    /// inserted into every cell overlapped by <c>OpenReach + HalfWidth + gridCellSize</c> (covering both walker and leaf grid queries plus
    /// spatial-grid cell padding).
    /// </summary>
    internal Dictionary<long, List<(Fixture Door, int Order)>> DoorsByCell(float gridCellSize)
    {
        float margin = MathF.Max(gridCellSize, 32f);
        if (Volatile.Read(ref _doorsByCell) is { } ready && ready.GridMargin >= margin) return ready.Cells;

        var doors = DoorFixtures;
        var built = new Dictionary<long, List<(Fixture, int)>>();
        float pad = LockSystem.OpenReach + margin + 1e-3f;
        for (int i = 0; i < doors.Count; i++)
        {
            var f = doors[i];
            if (DoorSpotOf(f) is not { } spot) continue;

            float reach = spot.HalfWidth + pad;
            int x0 = DoorCellOf(spot.Centre.X - reach);
            int x1 = DoorCellOf(spot.Centre.X + reach);
            int z0 = DoorCellOf(spot.Centre.Z - reach);
            int z1 = DoorCellOf(spot.Centre.Z + reach);
            for (int cx = x0; cx <= x1; cx++)
            {
                for (int cz = z0; cz <= z1; cz++)
                {
                    long key = CellKey(cx, cz);
                    if (!built.TryGetValue(key, out var list)) built[key] = list = [];
                    list.Add((f, i));
                }
            }
        }

        Volatile.Write(ref _doorsByCell, new DoorCellIndex(built, margin));
        return built;
    }

    /// <summary>
    /// 64-unit cell coordinate for <see cref="DoorsByCell"/>.
    /// </summary>
    internal static int DoorCellOf(float coord) => (int)MathF.Floor(coord / DoorCellSize);

    /// <summary>
    /// Packs 64-unit door cell coordinates into one dictionary key.
    /// </summary>
    internal static long DoorCellKey(float x, float z) => CellKey(DoorCellOf(x), DoorCellOf(z));

    /// <summary>
    /// Returns (building lazily) the zone-sized cell index over <see cref="Containers"/>.
    /// </summary>
    Dictionary<long, List<(Fixture Fixture, int Order)>> ContainersByCell()
    {
        if (Volatile.Read(ref _containersByCell) is { } ready) return ready;

        var containers = Containers;
        var built = new Dictionary<long, List<(Fixture, int)>>();
        for (int i = 0; i < containers.Count; i++)
        {
            var f = containers[i];
            long key = CellKey(CellOf(f.Position.X), CellOf(f.Position.Z));
            if (!built.TryGetValue(key, out var list)) built[key] = list = [];
            list.Add((f, i));
        }

        Volatile.Write(ref _containersByCell, built);
        return built;
    }

    /// <summary>
    /// Zone-sized cell coordinate matching <see cref="WorldLayout.ZoneSize"/> without grid clamping.
    /// </summary>
    static int CellOf(float coord) => (int)MathF.Floor(coord / WorldLayout.ZoneSize);

    /// <summary>
    /// Packs cell coordinates into one dictionary key.
    /// </summary>
    static long CellKey(int cx, int cz) => ((long)cx << 32) | (uint)cz;

    /// <summary>
    /// The key of the containers' lock state <see cref="_containerSpots"/> was built for.
    /// </summary>
    ulong _containerSpotsKey;

    /// <summary>
    /// Every cage (null: build it again).
    /// </summary>
    List<Fixture>? _cageList;

    /// <summary>
    /// The ticks over which a server looks at every bed once (<see cref="HoldSleepers"/>).
    /// </summary>
    const int ServerBedTurns = 4;

    /// <summary>
    /// Every bed (null: build it again).
    /// </summary>
    List<Fixture>? _bedList;

    /// <summary>
    /// The cage spots last built.
    /// </summary>
    IReadOnlyList<CageSpot>? _publishedCages;

    /// <summary>
    /// The key of the cages' state <see cref="_publishedCages"/> was built for.
    /// </summary>
    ulong _publishedCagesKey;

    /// <summary>
    /// The bed spots last built (null: build them again).
    /// </summary>
    IReadOnlyList<BedSpot>? _bedSpots;

    /// <summary>
    /// The training spots last built (null: build them again).
    /// </summary>
    IReadOnlyList<TrainingSpot>? _dummySpots;

    /// <summary>
    /// The mark between a building's key and a training dummy's number.
    /// </summary>
    const string DummyMark = "@dummy";

    /// <summary>
    /// The door picks last built (null: build them again).
    /// </summary>
    IReadOnlyList<DoorPick>? _doorPicks;

    /// <summary>
    /// The doors of each building last built (null: build them again).
    /// </summary>
    ILookup<string, Fixture>? _doorsByBuilding;

    /// <summary>
    /// The door views last published.
    /// </summary>
    IReadOnlyDictionary<(string Building, int Door), DoorView> _publishedDoors = new Dictionary<(string Building, int Door), DoorView>();

    /// <summary>
    /// The key of the doors' state <see cref="_publishedDoors"/> was built for.
    /// </summary>
    ulong _publishedDoorsKey;

    /// <summary>
    /// Every door (null: build it again).
    /// </summary>
    List<Fixture>? _doorList;
    /// <summary>
    /// Every gate's door (null: build it again).
    /// </summary>
    List<Fixture>? _gateList;
    /// <summary>
    /// Every torture rack in registration order, rebuilt when the fixtures change (<see cref="DropDerivedLists"/>).
    /// </summary>
    List<Fixture>? _rackList;

    /// <summary>
    /// Where the containers with an inventory stand, for the host's picking; the list is gathered again (serial phases) when a building registers
    /// or goes, the spots whenever a container's lock, level, owner or coming refill changed, whoever changed it (a pick, a cut, a shop's restock
    /// relocking, #833).
    /// </summary>
    public IReadOnlyList<ContainerSpot> ContainerSpots
    {
        get
        {
            var containers = Containers;

            ulong key = ContainerLockKey(containers);
            if (_containerSpots is not null && key == _containerSpotsKey) return _containerSpots;

            _containerSpotsKey = key;
            return _containerSpots = [.. containers.Select(f
                    => new ContainerSpot(f.Id, f.RecordId, f.Position, f.Owner, f.Lock is { EffectivelyLocked: true }, f.Lock?.Level ?? 0, f.Yaw)
                    {
                        Town = FixtureTown.Of(f),
                        RefillDue = f.RefillDue,
                    })];
        }
    }

    /// <summary>
    /// A key over what a container spot publishes that can change in place: each container's effective lock, lock level, owner and coming refill.
    /// </summary>
    static ulong ContainerLockKey(IReadOnlyList<Fixture> containers)
    {
        ulong key = 0x426f78 ^ (ulong)containers.Count;
        for (int i = 0; i < containers.Count; i++)
        {
            var f = containers[i];
            key = Rng.Mix(key ^ (ulong)i) ^ ((ulong)(uint)(f.Lock?.Level ?? 0) << 16) ^ ((ulong)(uint)f.Owner << 40)
                ^ (f.Lock is { EffectivelyLocked: true } ? 1UL << 62 : 0) ^ Rng.Mix(BitConverter.SingleToUInt32Bits(f.RefillDue));
        }

        return key;
    }

    /// <summary>
    /// Every cage, for the host's picking, each locked by its lock alone.
    /// </summary>
    public IReadOnlyList<CageSpot> CageSpots(CharacterTable table) => CageSpots(table, null);

    /// <summary>
    /// Every cage, for the host's picking, locked while its lock keeps its occupant in (<see cref="OfflineProtection.CageLetsOut"/> by
    /// <paramref name="offline"/>); the list is rebuilt (serial phases) when a building registers or goes, the spots only when a cage's lock,
    /// occupant or owner changed.
    /// </summary>
    internal IReadOnlyList<CageSpot> CageSpots(CharacterTable table, OfflineProtection? offline)
    {
        var cages = Cages;
        ulong key = 0x43616765 ^ (ulong)cages.Count;
        for (int i = 0; i < cages.Count; i++)
        {
            var f = cages[i];
            var held = IsFree(table, f) ? CharacterId.None : f.Occupant;
            key = Rng.Mix(key ^ (ulong)i) ^ (uint)held.Slot ^ ((ulong)(uint)held.Generation << 32) ^ ((ulong)(uint)(f.Lock?.Level ?? 0) << 16)
                    ^ ((ulong)(uint)f.Owner << 40)
                ^ (ShownLocked(table, offline, f, held) ? 1UL << 62 : 0) ^ (f.OccupantSelection ? 1UL << 63 : 0)
                ^ (f.RackBusy ? 1UL << 61 : 0);
        }

        if (_publishedCages is not null && key == _publishedCagesKey) return _publishedCages;
        _publishedCagesKey = key;
        return _publishedCages = [.. cages.Select(f => CageSpotOf(table, offline, f))];
    }

    /// <summary>
    /// The published spot of cage <paramref name="f"/>.
    /// </summary>
    static CageSpot CageSpotOf(CharacterTable table, OfflineProtection? offline, Fixture f)
    {
        var held = IsFree(table, f) ? CharacterId.None : f.Occupant;
        bool locked = ShownLocked(table, offline, f, held);

        return new CageSpot(f.Id, f.RecordId, f.Position, f.Owner, locked, held, f.Lock?.Level ?? 0, f.Yaw, f.OccupantSelection)
        {
            Town = FixtureTown.Of(f),
            RackBusy = f.RackBusy,
        };
    }

    /// <summary>
    /// Whether cage <paramref name="f"/> shows locked: its lock is effectively locked and does not let <paramref name="held"/> out
    /// (<see cref="OfflineProtection.CageLetsOut"/>).
    /// </summary>
    static bool ShownLocked(CharacterTable table, OfflineProtection? offline, Fixture f, CharacterId held)
    {
        if (f.Lock is not { EffectivelyLocked: true }) return false;
        if (offline is null || held.IsNone || !table.TryResolveNext(held, out int s) || table.Cold(s) is not { } prisoner) return true;

        return !offline.CageLetsOut(f.Owner, prisoner);
    }

    /// <summary>
    /// Every bed, for the host's picking; rebuilt (serial phases) only when a building registers or goes.
    /// </summary>
    public IReadOnlyList<BedSpot> BedSpots => _bedSpots
            ??= [.. _all.Where(f => f.Kind == FixtureKind.Bed).Select(f => new BedSpot(f.Id, f.RecordId, f.Position, f.Owner, f.Yaw)
            {
                Town = FixtureTown.Of(f),
            })];

    /// <summary>
    /// Every town training dummy, for the host's picking; rebuilt (serial phases) only when a building registers or goes.
    /// </summary>
    public IReadOnlyList<TrainingSpot> TrainingSpots => _dummySpots
            ??= [.. _all.Where(f => f.Kind == FixtureKind.Training).Select(f => new TrainingSpot(f.Id, f.RecordId, f.Position, f.Owner, f.Yaw))];

    /// <summary>
    /// The fixture id of a town building's <paramref name="index"/>th training dummy (its furniture in layout order):
    /// <c>&lt;building&gt;@dummy&lt;index&gt;</c>.
    /// </summary>
    public static string DummyId(string building, int index) => string.Create(CultureInfo.InvariantCulture, $"{building}{DummyMark}{index}");

    /// <summary>
    /// Whether an id names a town training dummy (<see cref="DummyId"/>), registered or not yet.
    /// </summary>
    public static bool IsDummy(string id) => id.LastIndexOf(DummyMark, StringComparison.Ordinal) is var at and > 0 && at
            + DummyMark.Length < id.Length
        && id.AsSpan(at + DummyMark.Length).IndexOfAnyExceptInRange('0', '9') < 0;

    /// <summary>
    /// Every door, for the host's picking (<see cref="PublishedDoors"/> leaves closed unlocked town doors out); rebuilt (serial phases) only when a
    /// building registers or goes.
    /// </summary>
    public IReadOnlyList<DoorPick> DoorPicks => _doorPicks
            ??= [.. _all.Where(f => f.Kind == FixtureKind.Door).Select(f
                    => new DoorPick(f.Id, f.Building, f.DoorIndex, f.Owner, DoorSpotOf(f)?.Centre ?? f.Position, DoorSpotOf(f)?.Slide
                            ?? Vector3.Zero) { HostRecord = f.HostRecordId, Origin = f.Position, Yaw = f.Yaw, Rotation = f.Rotation })];

    /// <summary>
    /// The doors of each building, rebuilt with <see cref="DoorPicks"/> (both in the serial phases; read in parallel ones after).
    /// </summary>
    public ILookup<string, Fixture> DoorsByBuilding => _doorsByBuilding
            ??= _all.Where(f => f.Kind == FixtureKind.Door).ToLookup(f => f.Building, StringComparer.Ordinal);

    /// <summary>
    /// The doors of the player's buildings and every other door that is not plainly closed, unlocked and whole (open, moving, locked, set to lock,
    /// broken or damaged), for the snapshot; a new dictionary only when one of them changed.
    /// </summary>
    internal IReadOnlyDictionary<(string Building, int Door), DoorView> PublishedDoors(World world)
    {
        _doorList ??= [.. _all.Where(f => f.Kind == FixtureKind.Door)];
        ulong key = 0x446F6F72 ^ (ulong)_doorList.Count;
        for (int i = 0; i < _doorList.Count; i++)
        {
            var f = _doorList[i];
            if (f.Kind != FixtureKind.Door || !Shown(f)) continue;
            key = Rng.Mix(key ^ (ulong)i) ^ BitConverter.SingleToUInt32Bits(f.OpenAmount) ^ ((ulong)f.Motion << 32)
                    ^ (f.Lock is { EffectivelyLocked: true } ? 1UL << 40 : 0) ^ (f.WantsLock ? 1UL << 41 : 0) ^ (f.DoorBroken ? 1UL << 42 : 0)
                    ^ (Damaged(f) ? 1UL << 43 : 0) ^ (EntryOf(world, f) is { } tier ? (ulong)(tier + 1) << 44 : 0);
        }

        if (key == _publishedDoorsKey) return _publishedDoors;
        var doorViews = new Dictionary<(string Building, int Door), DoorView>();
        foreach (var f in _doorList)
        {
            if (Shown(f))
            {
                doorViews[(f.Building, f.DoorIndex)] = new DoorView(f.OpenAmount, f.Motion, f.Lock is { EffectivelyLocked: true }, f.WantsLock,
                        f.DoorBroken, DoorSpotOf(f)?.Centre ?? f.Position, f.RecordId, f.Lock?.Level ?? 0, Damaged(f))
                {
                    Entry = EntryOf(world, f),
                };
            }
        }

        _publishedDoorsKey = key;
        return _publishedDoors = doorViews;

        static bool Shown(Fixture f) => f.Site < 0 || f.OpenAmount > 0 || f.Motion != DoorMotion.Closed || f.WantsLock || f.DoorBroken
                || f.Lock is { EffectivelyLocked: true } || Damaged(f);

        static Data.Gameplay.AccessTier? EntryOf(World world, Fixture f) =>
            f.Lock is { EffectivelyLocked: true } && world.Players.IsPlayed(f.Owner) && !world.Offline.Frozen(f.Owner)
                ? world.Players.EntryTierOf(world, f.Building)
                : null;

        // Below its whole progress and not broken: a bash blow, or a repair not yet finished (#1571).
        static bool Damaged(Fixture f) => !f.DoorBroken && f.DoorProgress < 1;
    }

    /// <summary>
    /// The panel's view of a building's doors, or of a selected container fixture's emptiness (null for no building, or one without fixtures).
    /// </summary>
    internal BuildingDetail? DetailOf(string? instance, int faction)
    {
        if (instance is null) return null;

        // A container or cage is selected by its fixture id, which is no building's key unless it is a level building of its own.
        var own = Find(instance);
        bool empty = own is { Contents.Items.Count: 0 };
        LockDetail? lockDetail = own is { Kind: not FixtureKind.Door, Lock: { } fixtureLock }
            ? new LockDetail(fixtureLock.EffectivelyLocked, fixtureLock.Level)
            {
                CanToggle = own.Rack,
                WantsLock = own.WantsLock,
            }
            : null;

        string? customName = CustomNameOf(instance);
        if (!_byBuilding.TryGetValue(instance, out var list))
        {
            bool owned = OwnsBuilding(instance, faction);
            if (!empty && lockDetail is null && !owned && customName is null) return null;

            return new BuildingDetail(instance, [], owned, owned ? PublicOf(instance) : null)
            {
                SalePrice = SalePrice(instance, faction),
                ResidentsPublic = PublicDayOf(instance),
                Empty = empty,
                Lock = lockDetail,
                CustomName = customName,
                EntryAccess = owned ? AccessOf(instance) : null,
            };
        }

        var doorList = list.Where(f => f.Kind == FixtureKind.Door).OrderBy(f => f.DoorIndex)
            .Select(f
                    => new DoorDetail(f.Motion is DoorMotion.Open or DoorMotion.Opening, f.Lock is { EffectivelyLocked: true }, f.Lock?.Level ?? 0,
                            f.DoorBroken, f.RecordId, f.WantsLock, f.DoorProgress)).ToArray();
        return new BuildingDetail(instance, doorList, OwnsBuilding(instance, faction), PublicOf(instance))
        {
            SalePrice = SalePrice(instance, faction),
            ResidentsPublic = PublicDayOf(instance),
            Empty = empty,
            Lock = lockDetail,
            CustomName = customName,
            EntryAccess = AccessOf(instance),
        };
    }

    #endregion

    #region Registration

    /// <summary>
    /// How far outside the room's volume a character may stand and still be in it for <see cref="InStoreRoom"/> and a worker of a player's
    /// site (<see cref="Construction.SiteReach.ThroughWall"/>; engine choice: a walk to a use node at the volume's edge stopped a unit outside it).
    /// </summary>
    internal const float StoreRoomMargin = 2;

    /// <summary>
    /// The node type of a bed's use node.
    /// </summary>
    const int UseNodeType = 4;

    /// <summary>
    /// How long a use node a failed walk marked stays skipped: 0.5 on the original's world clock (<c>DAT_1421303d0 + 0xa0</c>, game hours,
    /// <b>Observed</b>: the 5-minute rule of Task_TakeIntruderOutside reads its differences x 60).
    /// </summary>
    public const double BadNodeHours = 0.5;

    /// <summary>
    /// A use node is marked when a path to the building fails within this (squared 400) of the failing position (<c>FUN_14054d410</c>).
    /// </summary>
    const float BadNodeReach = 20;

    /// <summary>
    /// The most a generated interior cage or bed of a save may stand from Meitou's fixture of the same record and still be that one: Meitou places
    /// the interior from the same layout (<b>Observed</b>: the Rebirth Slave Shop's caged prisoner's cage at distance 0, the next cage of the room
    /// 27.8 away; the 24 saved sleepers of the Rebirth garrison's beds at distance 0, the next bed of the record 33 away).
    /// </summary>
    const float SavedSpotReach = 1;

    /// <summary>
    /// A bed's up axis this close to +Y (its y) counts as level: no lean (<see cref="LeanOf"/>).
    /// </summary>
    const float LevelUp = 0.9999f;

    /// <summary>
    /// Enables simulation sub-span diagnostics when <c>MEITOU_SIM_DIAG=1</c>.
    /// </summary>
    static readonly bool SimDiag = Environment.GetEnvironmentVariable("MEITOU_SIM_DIAG") == "1";

    /// <summary>
    /// Next building index per site currently mid-registration during amortized town loading (<see cref="RegisterSiteStep"/>).
    /// </summary>
    readonly Dictionary<int, int> _partialSites = [];

    /// <summary>
    /// Whether <paramref name="site"/> has buildings partially registered without yet completing <see cref="RegisterSite"/>.
    /// </summary>
    internal bool IsPartial(int site) => _partialSites.ContainsKey(site);

    /// <summary>
    /// Registers the fixtures of a town's buildings (<see cref="TownSite.Buildings"/>) once, then binds the held characters whose
    /// <see cref="CharacterCold.InWhat"/> names one. Their rooms and lamps go to <see cref="World.Sight"/> with them.
    /// </summary>
    public void RegisterSite(World world, PopulationData data, int site) => RegisterSiteStep(world, data, site, int.MaxValue);

    /// <summary>
    /// Registers up to <paramref name="maxBuildings"/> buildings of <paramref name="site"/> in deterministic building order, returning
    /// <see langword="true"/> once every building is registered, <see cref="Bind"/> has run and <see cref="IsRegistered"/> is set.
    /// </summary>
    internal bool RegisterSiteStep(World world, PopulationData data, int site, int maxBuildings)
    {
        if (site < 0 || site >= data.Sites.Count || _sites.Contains(site)) return true;

        long t0 = SimDiag ? Stopwatch.GetTimestamp() : 0;
        var town = data.Sites[site];
        var buildings = town.Buildings;
        int cursor = _partialSites.GetValueOrDefault(site);
        int end = maxBuildings == int.MaxValue ? buildings.Count : Math.Min(buildings.Count, cursor + maxBuildings);
        int townFaction = data.FactionOfSite(site);
        for (int i = cursor; i < end; i++) RegisterWithSight(world, data, site, buildings[i], townFaction);

        if (end < buildings.Count)
        {
            _partialSites[site] = end;
            if (SimDiag)
            {
                double ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"simdiag   fixtures.step tick={world.Tick} site={site}({town.Town.Name}) bldgs={cursor}..{end}/{buildings.Count} ms={ms:F2}"));
            }

            return false;
        }

        _partialSites.Remove(site);
        _sites.Add(site);
        Bind(world);
        EmptyPurchased(world, site);
        if (SimDiag)
        {
            double ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"simdiag   fixtures.step tick={world.Tick} site={site}({town.Town.Name}) bldgs={cursor}..{end}/{buildings.Count} done ms={ms:F2}"));
        }

        return true;
    }

    /// <summary>
    /// Whether <paramref name="id"/> names a building of a town not registered yet (<see cref="RegisterSite"/>), or a fixture of one (its ids start
    /// with the building's key): it is there once the town comes into the world.
    /// </summary>
    internal bool Unregistered(PopulationData data, string id)
    {
        for (int s = 0; s < data.Sites.Count; s++)
        {
            if (_sites.Contains(s)) continue;
            foreach (var b in data.Sites[s].Buildings)
                if (b.Key.Length > 0 && id.StartsWith(b.Key, StringComparison.Ordinal) || b.Fixtures.Any(f => f.Id == id)) return true;
        }

        return false;
    }

    /// <summary>
    /// What works out the rooms and lights of the site's standing buildings ahead of <see cref="RegisterSite"/> (<see cref="ISightSource.Prepare"/>),
    /// for the build thread; null when the site is registered already.
    /// </summary>
    internal Action? SightReader(Perception.ISightSource sight, PopulationData data, int site)
    {
        if (_sites.Contains(site)) return null;

        var standing = data.Sites[site].Buildings
            .Where(b => !IsDestroyed(b))
            .Select(b => SightBuilding(b, destroyed: false))
            .ToList();
        return () => standing.ForEach(sight.Prepare);
    }

    /// <summary>
    /// Registers a town building and adds it to the sight's occluders. A gate the last labelling listed gets its first code back on its first door.
    /// </summary>
    void RegisterWithSight(World world, PopulationData data, int site, TownBuilding b, int townFaction)
    {
        RegisterBuilding(world, data, site, b, townFaction);
        world.SystemOf<LockSystem>()?.ApplyGateCode(world, b.Key);
        if (data.Sight is { } sight) world.Sight.Add(sight, SightBuilding(b, IsDestroyed(b)));
    }

    /// <summary>
    /// A building added to a town's list while the world runs (<see cref="TownEdits.Place"/>, the level editor): registered as
    /// <see cref="RegisterSite"/> registers a loaded one (doors, lock, beds, seats, containers, property, room and lamps). A town not registered yet
    /// takes it with the rest when it is.
    /// </summary>
    internal void RegisterAdded(World world, PopulationData data, int site, TownBuilding b)
    {
        if (!_sites.Contains(site)) return;

        // A building the editor places has no furniture entries of the original's (one placed again would take its save's items a second time).
        _editing = true;
        try
        {
            RegisterWithSight(world, data, site, b, data.FactionOfSite(site));
        }
        finally
        {
            _editing = false;
        }

        Bind(world);
    }

    /// <summary>
    /// The items in the containers of <paramref name="building"/>, by each container's id after the building's key: what a building the level editor
    /// moves takes along (<see cref="RestoreContents"/>).
    /// </summary>
    internal Dictionary<string, List<Items.ItemInstance>> ContentsOf(string building) =>
        OfBuilding(building)
            .Where(f => f.Contents is { Items.Count: > 0 })
            .ToDictionary(f => InBuilding(f, building), f => f.Contents!.Items.ToList(), StringComparer.Ordinal);

    /// <summary>
    /// Puts <paramref name="contents"/> (<see cref="ContentsOf"/>) into the containers of <paramref name="building"/> of the same id after the key, in
    /// place of what they were made with.
    /// </summary>
    internal void RestoreContents(string building, Dictionary<string, List<Items.ItemInstance>> contents)
    {
        foreach (var f in OfBuilding(building))
        {
            if (f.Contents is not { } box || !contents.TryGetValue(InBuilding(f, building), out var items)) continue;

            box.Items.Clear();
            box.Items.AddRange(items);
        }
    }

    /// <summary>
    /// A fixture's id after its building's key (the whole id when it does not start with it): the same container of a building under another key.
    /// </summary>
    static string InBuilding(Fixture f, string building) => f.Id.StartsWith(building, StringComparison.Ordinal) ? f.Id[building.Length..] : f.Id;

    /// <summary>
    /// Lets everyone out of a building that goes: its sleepers get up and its prisoners are put at the cage's exit, the hold cleared with no crime.
    /// So does the end of a dismantle (<c>FUN_1402a2860</c>, <b>Verified</b>: the occupant leaves the building's list and both hold clears,
    /// <c>FUN_140330600</c> and <c>FUN_14032e2f0</c>, run on it); a ruined building and one taken out of a town follow it (engine choice).
    /// </summary>
    internal void LetAllOut(World world, string building)
    {
        foreach (var f in OfBuilding(building).ToArray())
        {
            LetGoSuspended(world, f);
            if (f.Kind == FixtureKind.Bed) LeaveAll(world, f);
            else if (f.Kind == FixtureKind.Cage && !f.Occupant.IsNone) LetOut(world, f.Occupant);
        }
    }

    /// <summary>
    /// Lets go of whoever a cage or bed that goes holds while suspended with their offline player (<see cref="CharacterTable.Suspend"/>), whom no
    /// release resolves: else they would come back held by one that is no more. Only the hold is cleared, so they come back where it stood.
    /// </summary>
    static void LetGoSuspended(World world, Fixture fixture)
    {
        var table = world.Characters;
        foreach (var held in fixture.Occupants.ToArray())
        {
            if (table.TryResolveNext(held, out _) || !table.TryResolveKept(held, out int s)) continue;
            if (table.Cold(s) is not { InSomething: not HeldState.None } c || c.InWhat != fixture.Id) continue;

            fixture.RemoveOccupant(held);
            if (c.InSomething == HeldState.Bed) world.Furniture.Release(fixture.Id, held);
            Clear(c);
        }
    }

    /// <summary>
    /// A building taken out of a town's list (<see cref="TownEdits.Clear"/>): its fixtures, property with its rebuild site, public flag, room and
    /// lamps go; whoever lies in its beds or sits in its cages is let out first (<see cref="LetAllOut"/>).
    /// </summary>
    internal void RemoveBuilding(World world, string building)
    {
        LetAllOut(world, building);
        Unregister(world, building);
        TakeSite(world, building);

        // A bought house also has a runtime placement in the renderer and navmesh until PublishedEmptied drops it.
        if (_properties.Remove(building, out var property))
        {
            OwnersRevision++;
            if (property.Purchased) _emptiedRevision++;
        }

        if (_customNames.Remove(building)) CustomNamesRevision++;
        _resetBuildings.Remove(building);
        _transferredOwners.Remove(building);
        _given.Set(building, false);
        _rebuilt.Remove(building);
        if (_publicFlags.Remove(building) | _accessTiers.Remove(building)) AccessRevision++;
        _levelPublic.Remove(building);
        _nested.Remove(building);
        DropOwnedLists();
        world.Sight.Forget(building);
    }

    /// <summary>
    /// Registers a town building: its owner (a saved owner first) and property, its fixtures, then their index and their saved or level state.
    /// A building with no fixtures, no property and no seat is not kept.
    /// </summary>
    void RegisterBuilding(World world, PopulationData data, int site, TownBuilding b, int townFaction)
    {
        if (_byBuilding.ContainsKey(b.Key)) return;

        int levelOwner = data.LevelOwnerOf(b, townFaction);
        int owner = SavedOwner(data, b) ?? levelOwner;

        // Saved as a human faction's (the player's, or a clan's from the sidecar): bought, and saved again as such; unless a code mod took it over
        // with its contents (TakeOverBuilding).
        bool players = data.Relations.IsHuman(owner) && (owner != levelOwner || _given.Contains(b.Key));
        bool takenOver = data.Relations.IsHuman(owner) && SavedTakenOver(b.Key);
        RegisterProperty(world, data, site, b, owner, purchased: players && !takenOver, takenOver);
        var list = FixturesOf(world, data, site, b, owner);
        if (list.Count == 0 && !_properties.ContainsKey(b.Key) && !_seatedBuildings.Contains(b.Key)) return;

        IndexBuilding(b.Key, list);
        _usableData ??= data;
        RestoreBuilding(world, b, list, owner);
    }

    /// <summary>
    /// A building's fixtures: its doors and own lock, its lockable or storage furniture, its beds and training dummies; its seats are registered on
    /// the way. A ruin has none of its own or of its interior, only a training dummy that is no layout object (it may be a ruin itself).
    /// </summary>
    List<Fixture> FixturesOf(World world, PopulationData data, int site, TownBuilding b, int owner)
    {
        var list = new List<Fixture>();

        // A destroyed building has no doors and no lock of its own (docs/game/locks.md "Doors"), and setting it destroyed destroys its interior's
        // objects with their items (docs/game/buildings-production.md "A ruin's objects take their items with them").
        if (IsDestroyed(b))
        {
            AddDummies(site, b, owner, list, layoutObjects: false);
            return list;
        }

        var db = data.Db;
        var faction = owner >= 0 && owner < data.Factions.Count ? data.FactionRecord(owner) : null;
        if (db.Find(b.BuildingId) is { } record)
        {
            AddDoors(world, db, record, b.Key, site, owner, faction, b.Position, b.Yaw, b.Resolved?.Placement.Rotation, list);
            if (Lockable(db, record) is { } own)
                list.Add(Make(world, db, own, b.Key, b.Key, record, site, owner, faction, b.Position, b.Yaw));
        }

        foreach (var f in b.Fixtures)
        {
            if (db.Find(f.RecordId) is { } item
                && (Lockable(db, item) ?? (f.StorageWidth > 0 && f.StorageHeight > 0 ? FixtureKind.Container : null)) is { } kind)
            {
                list.Add(Make(world, db, kind, f.Id, b.Key, item, site, owner, faction, f.Position, f.Yaw, f.StorageWidth, f.StorageHeight,
                    floor: new FixtureFloor(b.Key, f.Floor)));
            }
        }

        RegisterSeats(b, site, owner);
        AddBeds(db, site, b, owner, list);
        AddDummies(site, b, owner, list, layoutObjects: true);
        return list;
    }

    /// <summary>
    /// Adds each interior bed in spot order, or the standalone building's own bed when it has no interior and is intact.
    /// </summary>
    void AddBeds(GameDatabase db, int site, TownBuilding b, int owner, List<Fixture> list)
    {
        int bed = 0;
        foreach (var spot in b.Spots)
        {
            if (spot.Kind != HomeSpotKind.Bed) continue;

            list.Add(new Fixture
            {
                Id = $"{b.Key}@bed{bed.ToString(CultureInfo.InvariantCulture)}",
                Building = b.Key,
                Kind = FixtureKind.Bed,
                Site = site,
                Owner = owner,
                Position = spot.Position,
                Yaw = spot.Yaw,
                Marker = spot.Marker,
                Rotation = Whole(spot.Rotation),
                Floor = new FixtureFloor(b.Key, spot.Floor),
                UseRange = 15,
                RecordId = spot.Record ?? "",
                Indoors = true,
                Bed = spot.Record is { } bedRecord && db.Find(bedRecord) is { } bedItem ? BedDataOf(db, bedItem) ?? default : default,
            });
            bed++;
        }

        if (bed != 0 || b.HasInterior || IsDestroyed(b) || db.Find(b.BuildingId) is not { } record || BedDataOf(db, record) is not { } outdoorBed)
            return;

        var rotation = b.Resolved?.Placement.Rotation ?? SimRotation.AroundAxis(Vector3.UnitY, b.Yaw);
        list.Add(BedOf(db, b.Key, record, site, owner, b.Position, rotation, outdoorBed, floor: null));
    }

    /// <summary>
    /// Adds a fixture for each training dummy among the building's furniture, numbered in furniture order; without
    /// <paramref name="layoutObjects"/> only the building's own (no layout object), keeping its number.
    /// </summary>
    static void AddDummies(int site, TownBuilding b, int owner, List<Fixture> list, bool layoutObjects)
    {
        int dummy = 0;
        foreach (var piece in b.Furniture)
        {
            if (piece.Kind != HomeSpotKind.Training || piece.Record is null) continue;
            if (!layoutObjects && piece.Piece is not null)
            {
                dummy++;
                continue;
            }

            list.Add(DummyOf(b.Key, dummy++, piece, site, owner, host: b.BuildingId));
        }
    }

    /// <summary>
    /// The fixture of the <paramref name="index"/>th training dummy of <paramref name="building"/>, a building of record <paramref name="host"/>.
    /// </summary>
    static Fixture DummyOf(string building, int index, HomeSpot dummy, int site, int owner, string host) => new()
    {
        Id = DummyId(building, index),
        Building = building,
        Kind = FixtureKind.Training,
        Site = site,
        Owner = owner,
        Position = dummy.Position,
        Yaw = dummy.Yaw,
        RecordId = dummy.Record!,
        HostRecordId = host,
    };

    /// <summary>
    /// Indexes the building's fixtures and drops the lists derived from them (<see cref="DropDerivedLists"/>).
    /// </summary>
    internal void IndexBuilding(string building, List<Fixture> list)
    {
        _byBuilding[building] = list;
        _buildings.Add(building);
        BuildingChanges.Note(building);
        foreach (var f in list)
        {
            f.BuildingOrder = IdsRevision;
            _all.Add(f);
            _byId[f.Id] = f;
        }

        DropDerivedLists();
    }

    /// <summary>
    /// The building's public and nested flags, then its fixtures' saved state (and a player building's own public flag), else the level's; then
    /// its doors follow.
    /// </summary>
    void RestoreBuilding(World world, TownBuilding b, List<Fixture> list, int owner)
    {
        _levelPublic[b.Key] = Saved?.GetValueOrDefault(b.Key) is { } savedState ? savedState.Bools.GetValueOrDefault("is public day", true)
                : b.LevelState?.GetBool("is public day", true) ?? true;
        if (Saved?.GetValueOrDefault(b.Key) is { } nestedState ? nestedState.Bools.GetValueOrDefault("is inside building")
                : b.LevelState?.GetBool("is inside building") ?? false)
        {
            _nested.Add(b.Key);
        }

        if (Saved?.GetValueOrDefault(b.Key) is { } state)
        {
            Restore(StateKeys.Of(state), b.Key, list, level: false);
            ReadRecord(b.Key, state);
            if (world.Players.IsHuman(owner))
            {
                if (state.Bools.TryGetValue("is public day", out bool open)) _publicFlags[b.Key] = open;
                if (state.Ints.TryGetValue("meitou entry access", out int accessRaw)
                    && Enum.IsDefined((Data.Gameplay.AccessTier)accessRaw))
                {
                    _accessTiers[b.Key] = (Data.Gameplay.AccessTier)accessRaw;
                }
            }
        }
        else if (b.LevelState is { } levelState)
        {
            Restore(StateKeys.Of(levelState), b.Key, list, level: true);
        }

        SyncDoors(b.Key);
    }

    /// <summary>
    /// One door fixture per entry of the building's <c>doors</c> list: the door's own <c>lock level bonus</c> and motion, the parent's
    /// <c>hardness</c>.
    /// </summary>
    void AddDoors(World world, GameDatabase db, GameRecord record, string instance, int site, int owner, FactionData? faction, Vector3 at, float yaw,
            Quaternion? rotation, List<Fixture> list)
    {
        var doorRefs = record.GetReferences("doors");
        bool gate = TownBuildings.IsGate(db, record, _functions);
        bool inGateSet = LockSystem.InGateSet(record);
        bool admitsAnimals = AnimalEntry.Allows(record);
        bool cavernous = record.GetBool("cavernous");
        for (int i = 0; i < doorRefs.Count; i++)
        {
            var door = db.Find(doorRefs[i].TargetStringId);
            string id = $"{instance}#{i.ToString(CultureInfo.InvariantCulture)}";
            list.Add(new Fixture
            {
                Id = id,
                Building = instance,
                Kind = FixtureKind.Door,
                RecordId = doorRefs[i].TargetStringId,
                Site = site,
                Owner = owner,
                Position = at,
                Yaw = yaw,
                Rotation = Whole(rotation),
                DoorIndex = i,
                WantsLock = door?.GetBool("always locks") ?? false,
                HostRecordId = record.StringId,
                IsGate = gate,
                InGateSet = inGateSet,
                AdmitsAnimals = admitsAnimals,
                Cavernous = cavernous,
                Leaf = door is null ? new DoorLeaf(0, 30, 1, 0) : DoorLeaf.Of(door),
                DoorTarget = DoorTargetOf(door),
                Lock = new LockState { Level = RollLevel(world.Seed, id, faction, IntOf(door, "lock level bonus"), door: true),
                        Hardness = FloatOf(record, "hardness") },
            });
        }
    }

    /// <summary>
    /// Registers the doors of a finished building of the player (<see cref="Construction.BuildSite"/>; engine: when it is complete, the lock rolled
    /// from its owner's faction) and takes their state from a loaded save; a bed the player built is a bed fixture <c>&lt;site&gt;@bed0</c> at the
    /// site's origin and facing (the ones lain in bind to it). A cage or a <c>has lock</c> building (a safe) gets its own lock as a town one does
    /// (docs/game/locks.md "Lock object": the owner's <c>doors lock level</c>, unlocked); a safe's items stay the machine's storage, so its fixture
    /// has no grid; while its machine is broken (being dismantled) that lock counts as broken. A building registered already is left as it is.
    /// </summary>
    public void RegisterPlayerBuilding(World world, PopulationData data, Construction.BuildSite site)
    {
        if (_byBuilding.ContainsKey(site.Id) || data.Db.Find(site.Record) is not { } record) return;
        var bed = BedDataOf(data.Db, record);
        var own = Lockable(data.Db, record);
        if (record.GetReferences("doors").Count == 0 && bed is null && own is null) return;
        var faction = site.Owner >= 0 && site.Owner < data.Factions.Count ? data.FactionRecord(site.Owner) : null;
        var list = new List<Fixture>();
        float yaw = TownBuildings.YawOf(site.Rotation);
        AddDoors(world, data.Db, record, site.Id, -1, site.Owner, faction, site.Position, yaw, site.Rotation, list);
        if (own is { } kind)
        {
            var made = Make(world, data.Db, kind, site.Id, site.Id, record, -1, site.Owner, faction, site.Position, yaw, host: record.StringId,
                floor: FloorOf(site));
            if (made.Lock is { } l) l.OwnerBroken = world.Machines.Find(site.Id)?.Broken == true;
            list.Add(made);
        }

        if (bed is { } b) list.Add(BedOf(data.Db, site.Id, record, -1, site.Owner, site.Position, site.Rotation, b, FloorOf(site)));
        IndexBuilding(site.Id, list);
        if (Saved?.GetValueOrDefault(site.LoadedKey) is { } state)
            Restore(StateKeys.Of(state), site.Id, list, level: false);

        SyncDoors(site.Id);
        if (bed is not null) Bind(world);
    }

    /// <summary>
    /// Whether the player's building has no doors: what a stowed one must be to keep its fixtures (docs/modding.md "Carriers").
    /// </summary>
    internal bool Doorless(PopulationData? data, Construction.BuildSite site) =>
        data?.Db.Find(site.Record) is { } record && record.GetReferences("doors").Count == 0;

    /// <summary>
    /// Updates the position, rotation and floor of every fixture belonging to a moved player building or furniture piece
    /// (<see cref="Construction.MoveBuilding"/>; a carried one's, by the carrier's mod: docs/modding.md "Carriers"), from its site as moved.
    /// </summary>
    public void RelocateBuilding(Construction.BuildSite site)
    {
        if (!_byBuilding.TryGetValue(site.Id, out var list) || list.Count == 0) return;

        float yaw = TownBuildings.YawOf(site.Rotation);
        Quaternion? whole = Whole(site.Rotation);
        var floor = FloorOf(site);
        foreach (var f in list)
        {
            f.MoveTo(site.Position, yaw, whole);
            if (f.Kind is FixtureKind.Bed or FixtureKind.Cage) f.Floor = floor;
            DropSpots(f);
        }

        SyncDoors(site.Id);
    }

    /// <summary>
    /// Drops the lists that hold the moved fixture's place (what the pointer picks), each built again on its next read: it is picked where it
    /// stands now.
    /// </summary>
    void DropSpots(Fixture f)
    {
        if (f.Contents is not null) DropContainerSpots();
        if (f.Kind == FixtureKind.Door)
        {
            _doorPicks = null;
            _doorsByCell = null;
            _publishedDoorsKey = 0;
        }
        else if (f.Kind == FixtureKind.Bed)
        {
            _bedSpots = null;
            _bedsByCell = null;
            _bedsByZone = null;
        }
        else if (f.Kind == FixtureKind.Cage) DropCageSpots();
        else if (f.Kind == FixtureKind.Training) _dummySpots = null;
    }

    /// <summary>
    /// The floor of the bed or cage <paramref name="cold"/> is held in, when that stores one (<see cref="Fixture.Floor"/>); null when it is in
    /// neither, its fixture is not known, or the fixture's floor is the surface's under it. The one way to read a held character's floor; never
    /// look its <see cref="CharacterCold.InWhat"/> up for it by hand (before binding, that can name a building's own lock).
    /// </summary>
    public FixtureFloor? HeldFloor(CharacterCold? cold) =>
        cold is { InSomething: not HeldState.None, InWhat: { } inWhat } && Find(inWhat) is { Kind: FixtureKind.Bed or FixtureKind.Cage } held
            ? held.Floor
            : null;

    /// <summary>
    /// The floor a player's piece gives its beds and cages: its site's floor in the building it was placed in or on; null outside any, where its
    /// floor is the surface's under it (as the interior view hides the piece itself, <c>PlacedMesh.OwnFloor</c>).
    /// </summary>
    static FixtureFloor? FloorOf(Construction.BuildSite site) => site.Parent is { } parent ? new FixtureFloor(parent, site.Floor) : null;

    /// <summary>
    /// Registers a camp building's cage, lock, bed, training dummy or seat (<see cref="NestBuildings"/>: a Prisoner Pole of a fog nest, a bandit
    /// camp's bedroll, #362),
    /// owned by the camp's faction: a nest's is marked (<see cref="Fixture.Nest"/>) and has its <paramref name="wild"/> site, a town's has the town's
    /// <paramref name="site"/>. Then binds the held characters whose <see cref="CharacterCold.InWhat"/> names it. A piece with none is left out.
    /// </summary>
    public void RegisterNestBuilding(World world, PopulationData data, NestPiece piece, int owner, int site = -1, int wild = -1)
    {
        RegisterCampPiece(world, data, piece, owner, site, wild);
        Bind(world, wholeCamp: false);
    }

    /// <summary>
    /// A nest can keep an occupied pole in the zone building list. Its prisoner names the zone key and the placement has ground-relative Y.
    /// </summary>
    internal void AddSavedCages(World world, PopulationData data, NestLayout layout, Data.Save.Hand nest)
    {
        if (SavedPieces is null) return;

        foreach (var piece in SavedPieces.OfNest(nest))
        {
            var at = piece.Instance.Position;
            if (SavedCage(data, piece, world.Walkability.TerrainHeight(at.X, at.Z)) is { } cage) NestFurniture.RestoreCage(layout, cage);
        }
    }

    /// <summary>
    /// The same for the occupied poles a town scattered. One standing on a home names the home and is a piece on it; the others name the town. Their
    /// height is the state's own: the ground there can be a building's.
    /// </summary>
    internal void AddSavedTownCages(World world, PopulationData data, NestLayout layout, TownSite site)
    {
        foreach (var (piece, home) in SavedTownPieces(world, site))
        {
            var (at, state) = (piece.Instance.Position, piece.State!);
            float height = state.Floats.TryGetValue("world Y pos", out float saved) ? saved : world.Walkability.TerrainHeight(at.X, at.Z);
            if (SavedCage(data, piece, height) is not { } cage) continue;

            bool outside = (state.Ints.GetValueOrDefault("flags") & 1) != 0;
            NestFurniture.RestoreCage(layout, home is null ? cage : cage with { Home = home, OnHome = true, Outside = outside });
        }
    }

    /// <summary>
    /// The saved cages a replaced town scattered go with its old version, as the rest of its saved state (<see cref="TownReplaced"/>).
    /// </summary>
    internal void DropSavedTownCages(World world, TownSite site)
    {
        foreach (var (piece, _) in SavedTownPieces(world, site)) _droppedCages.Add(piece);
    }

    /// <summary>
    /// The saved entries of the cages that went with a replaced town: a save made since leaves them out. One still standing with its prisoner stays,
    /// the old version's until the town is made again.
    /// </summary>
    internal IEnumerable<Saving.SavedPiece> DroppedCages => _droppedCages.Where(p => Find(KeyOf(p)) is not { Occupant.IsNone: false });

    /// <summary>
    /// Whether <paramref name="cage"/> is the key of a cage that went with a replaced town.
    /// </summary>
    bool IsDropped(string cage) => _droppedCages.Any(p => KeyOf(p) == cage);

    /// <summary>
    /// The zone key of a saved entry, which its piece and its fixture have as their id.
    /// </summary>
    static string KeyOf(Saving.SavedPiece piece) => BuildingKey.Of(piece.Zone.Coordinate, piece.Instance.Id);

    /// <summary>
    /// The buildings the loaded save has from the scatter of town <paramref name="site"/>, each with the key of the home it stands on (null: on the
    /// ground), without the dropped ones.
    /// </summary>
    List<(Saving.SavedPiece Piece, string? Home)> SavedTownPieces(World world, TownSite site)
    {
        var found = new List<(Saving.SavedPiece Piece, string? Home)>();
        if (SavedPieces is not { OfTowns.Count: > 0 } pieces || world.Saved is not { } saved) return found;

        foreach (var piece in pieces.OfTowns)
        {
            if (_droppedCages.Contains(piece)) continue;

            if (piece.State!.Bools.GetValueOrDefault("is inside building"))
            {
                if (SavedHome(site, Data.Save.Hand.Read(piece.State, "isInsideBuilding")) is { } home) found.Add((piece, home));
            }
            else if (saved.TownSites.TryGetValue(TownOf(piece), out int town) && town == site.Index)
            {
                found.Add((piece, null));
            }
        }

        return found;
    }

    /// <summary>
    /// The container and serial of the town handle in a saved building's state.
    /// </summary>
    static (int C, int CS) TownOf(Saving.SavedPiece piece)
    {
        var town = Data.Save.Hand.Read(piece.State!, "town");
        return (town.C, town.Cs);
    }

    /// <summary>
    /// The key of the building of <paramref name="site"/> the loaded save gave the handle <paramref name="hand"/>; null when it is none of them.
    /// </summary>
    string? SavedHome(TownSite site, Data.Save.Hand hand)
    {
        if (hand.IsNull) return null;

        foreach (var b in site.Buildings)
        {
            if (Saved?.GetValueOrDefault(b.Key) is not { } state) continue;

            var own = Data.Save.Hand.Read(state, "handle");
            if (own.C == hand.C && own.I == hand.I) return b.Key;
        }

        return null;
    }

    /// <summary>
    /// A saved entry as a camp's piece at <paramref name="height"/>, under its zone key; null when it is no cage.
    /// </summary>
    NestPiece? SavedCage(PopulationData data, Saving.SavedPiece piece, float height)
    {
        var item = piece.Instance;
        if (data.Db.Find(item.Target) is not { } record || Lockable(data.Db, record) != FixtureKind.Cage) return null;

        return new NestPiece(KeyOf(piece), item.Target, item.Position with { Y = height }, item.Rotation) { FromSave = true };
    }

    /// <summary>
    /// Registers all <paramref name="pieces"/> of a camp (<see cref="RegisterNestBuilding"/>), then binds the held characters: a prisoner is looked
    /// for by its place among all its nest's cages (<see cref="CampCageAt"/>).
    /// </summary>
    internal void RegisterCamp(World world, PopulationData data, IReadOnlyList<NestPiece> pieces, int owner, int site, int wild)
    {
        foreach (var piece in pieces) RegisterCampPiece(world, data, piece, owner, site, wild);
        if (pieces.Count > 0) Bind(world);
    }

    /// <summary>
    /// Registers the cage, lock, bed, training dummy or seat of one camp building; it binds nobody.
    /// </summary>
    void RegisterCampPiece(World world, PopulationData data, NestPiece piece, int owner, int site, int wild)
    {
        if (_byBuilding.ContainsKey(piece.Id) || data.Db.Find(piece.Record) is not { } record) return;
        var kind = Lockable(data.Db, record);
        var bed = BedDataOf(data.Db, record);
        var furniture = TownBuildings.FurnitureSpot(data.Db, record, piece.Position, TownBuildings.YawOf(piece.Rotation));
        bool seat = furniture is { } sat && IsRegisterableSeat(sat);
        bool dummy = furniture is { Kind: HomeSpotKind.Training };
        if (kind is null && bed is null && !seat && !dummy) return;
        var list = new List<Fixture>();
        if (kind is { } k)
        {
            var faction = owner >= 0 && owner < data.Factions.Count ? data.FactionRecord(owner) : null;
            var made = Make(world, data.Db, k, piece.Id, piece.Id, record, site, owner, faction, piece.Position, TownBuildings.YawOf(piece.Rotation),
                    host: record.StringId);
            list.Add(made);
        }

        if (bed is { } b) list.Add(BedOf(data.Db, piece.Id, record, site, owner, piece.Position, piece.Rotation, b, floor: null));
        if (dummy) list.Add(DummyOf(piece.Id, 0, furniture!.Value, site, owner, host: record.StringId));
        if (seat) RegisterSeat(piece.Id, 0, furniture!.Value, site, owner);
        foreach (var f in list)
        {
            f.Nest = site < 0;
            f.Wild = wild;
            f.OnHome = piece.OnHome;
        }

        if (wild >= 0 || piece.FromSave) RestoreCage(wild, piece, list);
        IndexBuilding(piece.Id, list);
    }

    /// <summary>
    /// A nest's cage takes its lock as it was when the nest last left the world, found by its site and place (its number can be another's since,
    /// <see cref="BindByPlace"/>). A saved one takes it from the loaded save the first time its nest stands.
    /// </summary>
    void RestoreCage(int wild, NestPiece cage, List<Fixture> list)
    {
        int i = _leftCages.FindIndex(l => l.Camp == wild && l.Piece.Record == cage.Record && Vector3.DistanceSquared(l.Piece.Position, cage.Position) < 1);
        if (i >= 0)
        {
            foreach (var f in list) f.Lock?.Take(_leftCages[i].Lock);
            _leftCages.RemoveAt(i);
        }
        else if (cage.FromSave && Saved?.GetValueOrDefault(cage.Id) is { } state)
        {
            Restore(StateKeys.Of(state), cage.Id, list, level: false);
        }
    }

    /// <summary>
    /// The scattered cages of the wild nests and the towns that hold somebody, or did when their nest left the world: what the original writes into
    /// the zone file (<c>FUN_140550120</c>, docs/formats/save.md "Zone files"). The loaded save's own have their entry already.
    /// </summary>
    internal IEnumerable<CampCage> HeldCampCages(World world)
    {
        foreach (int camp in world.NestBuildings.Camps)
        {
            foreach (var piece in world.NestBuildings.Of(camp))
            {
                if (!piece.FromSave && CageOf(piece) is { Occupant.IsNone: false } f) yield return new CampCage(camp, piece, f.Owner, f.Lock!);
            }
        }

        foreach (var left in _leftCages)
            if (!left.Piece.FromSave) yield return left;
    }

    /// <summary>
    /// The cage a nest's piece is, with its lock; null for any other piece.
    /// </summary>
    Fixture? CageOf(NestPiece piece) => Find(piece.Id) is { Kind: FixtureKind.Cage, Lock: not null } f ? f : null;

    /// <summary>
    /// The bed of a building standing on its own (placed by the player or by a camp) on <paramref name="floor"/>: lain in at its position marker,
    /// within 15.
    /// </summary>
    static Fixture BedOf(GameDatabase db, string id, GameRecord record, int site, int owner, Vector3 at, Quaternion rotation, BedData bed,
        FixtureFloor? floor) => new()
    {
        Id = id + "@bed0",
        Building = id,
        Floor = floor,
        Kind = FixtureKind.Bed,
        Site = site,
        Owner = owner,
        Position = at,
        Yaw = TownBuildings.YawOf(rotation),
        Rotation = Whole(rotation),
        Marker = WorldObjectLayout.PositionMarker(db, record, at, rotation),
        UseRange = 15,
        RecordId = record.StringId,
        HostRecordId = record.StringId,
        Bed = bed,
    };

    /// <summary>
    /// A placement turn as a fixture keeps it (<see cref="Fixture.Rotation"/>): normalised, null when there is none or it is degenerate.
    /// </summary>
    static Quaternion? Whole(Quaternion? rotation) =>
        rotation is { } turn && turn.LengthSquared() > 1e-12f ? Quaternion.Normalize(turn) : null;

    /// <summary>
    /// How a bed standing on a slope leans its sleeper: the turn that, applied after the sleeper's own yaw about +Y, gives the bed's whole
    /// orientation turned to that yaw (the original writes the direction marker's whole quaternion to a sleeper, tilt included: <c>FUN_1405cf130</c>,
    /// <c>FUN_140549720</c>, docs/game/locks.md "Lie spot"). Null for a level bed or one whose tilt is not known.
    /// </summary>
    public static Quaternion? LeanOf(Fixture bed)
    {
        if (bed.Rotation is not { } whole || Vector3.Transform(Vector3.UnitY, whole).Y >= LevelUp) return null;

        return whole * SimRotation.AroundAxis(Vector3.UnitY, -bed.Yaw);
    }

    /// <summary>
    /// A nest's buildings leave the world: whoever its cages hold is let out first.
    /// </summary>
    public void UnregisterNestBuildings(World world, IEnumerable<NestPiece> pieces)
    {
        foreach (var piece in pieces)
        {
            foreach (var f in OfBuilding(piece.Id))
            {
                LetGoSuspended(world, f);
                if (!f.Occupant.IsNone) Release(world, f.Occupant);
            }

            // One still taken here held somebody who left the world before it.
            if (CageOf(piece) is { Wild: >= 0 } cage && (piece.FromSave || !cage.Occupant.IsNone))
                _leftCages.Add(new CampCage(cage.Wild, piece, cage.Owner, cage.Lock!));

            Unregister(world, piece.Id);
        }
    }

    /// <summary>
    /// A BUILDING's bed data when one of its functionalities is a bed (<c>function</c> 6 BF_BED or 25 BF_SKELETON_BED): the function, the
    /// functionality's <c>animation</c> (the clip it is lain in), the sum of its construction materials
    /// (<see cref="Meitou.Data.Gameplay.Construction.BuildingBuildData.Target"/>) and its use nodes; a bed with none also carries the nodes
    /// <see cref="BedNodeDonors"/> would lend it (<see cref="BedData.LentNodes"/>). Null for anything else.
    /// </summary>
    public static BedData? BedDataOf(GameDatabase db, GameRecord building)
    {
        if (BedFunctionOf(db, building) is not { } f) return null;

        var nodes = UseNodes(db, building);
        return new BedData(f.GetInt("function"), BedClip(db, f), Data.Gameplay.Construction.BuildingBuildData.From(building).Target, nodes)
        {
            Operators = BedOperators(building, f),
            LentNodes = nodes is null ? BedNodeDonors.For(db, building) : null,
        };
    }

    /// <summary>
    /// The first bed functionality (<c>function</c> 6 BF_BED or 25 BF_SKELETON_BED) the BUILDING lists, null when it has none.
    /// </summary>
    internal static GameRecord? BedFunctionOf(GameDatabase db, GameRecord building)
    {
        foreach (var list in building.ReferenceLists)
        {
            foreach (var r in building.GetReferences(list))
            {
                if (db.Find(r.TargetStringId) is { Type: FcsRecordType.BuildingFunctionality } f && f.GetInt("function") is TownBuildings.BedFunction
                        or TownBuildings.SkeletonBedFunction)
                    return f;
            }
        }

        return null;
    }

    /// <summary>
    /// The name of the first <c>animation</c> a bed functionality lists: the clip its sleeper lies in.
    /// </summary>
    internal static string? BedClip(GameDatabase db, GameRecord functionality) =>
        functionality.GetReferences("animation").Select(a => db.Find(a.TargetStringId)?.BaseName).FirstOrDefault(n => n is not null);

    /// <summary>
    /// A bed's raw <c>max operators</c> (the exe's <c>+0x3ac</c>, as for machines, <c>FUN_1402a3750</c>): the BUILDING's unless below 0, then its bed
    /// functionality's (1 when neither says).
    /// </summary>
    static int BedOperators(GameRecord building, GameRecord function)
    {
        int own = building.GetInt("max operators", -1);

        return own >= 0 ? own : function.GetInt("max operators", 1);
    }

    /// <summary>
    /// A BUILDING's NODE_USE instances (<see cref="UseNode"/>) in instance id order, placed by the building's <c>scale</c> as its parts are; null with
    /// none (a bed with none is lain in at its position marker, <see cref="Fixture.Marker"/>).
    /// </summary>
    internal static UseNode[]? UseNodes(GameDatabase db, GameRecord building) => Scaled(UnscaledUseNodes(db, building), ScaleOf(building));

    /// <summary>
    /// The one filter and ordinal sort of a BUILDING record's active NODE_USE instances, shared by <see cref="UnscaledUseNodes"/> and
    /// <see cref="UseNodeIds"/> so index and <c>InstanceId</c> order never drift.
    /// </summary>
    static IEnumerable<GameInstance> UseNodeInstances(GameDatabase db, GameRecord building) =>
        building.Instances.Values
            .Where(i => !i.IsCleared && db.Find(i.Target) is { } n && n.GetBool("is node") && n.GetInt("node type") == UseNodeType)
            .OrderBy(i => i.Id, StringComparer.Ordinal);

    /// <summary>
    /// A BUILDING's NODE_USE instances in instance id order, as the record holds them (before its <c>scale</c>); null with none.
    /// </summary>
    internal static UseNode[]? UnscaledUseNodes(GameDatabase db, GameRecord building)
    {
        UseNode[] nodes = [.. UseNodeInstances(db, building)
            .Select(i => new UseNode(i.Position, TownBuildings.YawOf(i.Rotation) - MathF.PI / 2))];
        return nodes.Length > 0 ? nodes : null;
    }

    /// <summary>
    /// A BUILDING's NODE_USE instance ids in the exact same order as <see cref="UseNodes"/> (instance id ordinal order); null with none.
    /// Used by <c>ModContext.SetFurnitureUse</c> to resolve <see cref="Production.FurnitureNode.InstanceId"/> to its index.
    /// </summary>
    internal static string[]? UseNodeIds(GameDatabase db, GameRecord building)
    {
        string[] ids = [.. UseNodeInstances(db, building).Select(i => i.Id)];
        return ids.Length > 0 ? ids : null;
    }

    /// <summary>
    /// A BUILDING's <c>scale</c> (1 when it has none or it is not positive), which places its parts and use nodes.
    /// </summary>
    internal static float ScaleOf(GameRecord building) => building.GetFloat("scale", 1) is > 0 and var s ? s : 1;

    /// <summary>
    /// <paramref name="nodes"/> placed by <paramref name="scale"/>; null stays null.
    /// </summary>
    internal static UseNode[]? Scaled(UseNode[]? nodes, float scale) =>
        nodes is null ? null : [.. nodes.Select(n => n with { At = n.At * scale })];

    /// <summary>
    /// Where a sleeper is put in a bed and the way it faces (<c>Building::getPositionMarker</c> / <c>getDirectionMarkerQuat</c>, docs/game/locks.md
    /// "Beds"): the use node nearest <paramref name="from"/>, facing its way (a lone node is the position marker the original reads with fewer than
    /// 2: Forgotten Buildings' one-node "Bed with Pillow", #718), else the bed's position marker (its origin without a flagged part) facing the bed's way.
    /// </summary>
    public static (Vector3 At, float Yaw) LieSpot(Fixture bed, Vector3 from, double now = 0) => LieSpot(bed, from, now, borrowNodes: false);

    /// <summary>
    /// <see cref="LieSpot(Fixture, Vector3, double)"/> where a bed with no use nodes of its own may lie its sleeper at the ones
    /// <see cref="BedNodeDonors"/> lends it when <paramref name="borrowNodes"/> (<see cref="World.BedNodeFix"/>, Meitou; off: the original's rule).
    /// </summary>
    public static (Vector3 At, float Yaw) LieSpot(Fixture bed, Vector3 from, double now, bool borrowNodes)
    {
        if (bed.Bed.NodesFor(borrowNodes) is not { Length: > 0 } nodes) return (bed.Marker ?? bed.Position, bed.Yaw);

        return Nearest(bed, nodes, from, bed.BadNodes is { Count: > 0 } ? now : double.NaN)!.Value;
    }

    /// <summary>
    /// Whether the bed's use node failed within the last <see cref="BadNodeHours"/>.
    /// </summary>
    internal static bool IsBadNode(Fixture bed, int node, double now)
    {
        if (bed.BadNodes is not { Count: > 0 } bad) return false;
        for (int i = 0; i < bad.Count; i++)
            if (bad[i].Node == node && now <= bad[i].Stamp + BadNodeHours) return true;
        return false;
    }

    /// <summary>
    /// Whether character <paramref name="slot"/> has an allowed, free use node on <paramref name="bed"/> when the bed is registered with
    /// <see cref="World.Furniture"/>; always true for unregistered beds.
    /// </summary>
    internal static bool CanUseBed(World world, int slot, Fixture bed)
    {
        if (world.Furniture.UseOf(bed.RecordId) is not { } use) return true;
        if (bed.Bed.NodesFor(world.Fixtures.BorrowBedNodes) is not { Length: > 0 } nodes) return true;

        var rotation = bed.Rotation ?? SimRotation.AroundAxis(Vector3.UnitY, bed.Yaw);
        return world.Furniture.HasNodeFor(world, slot, bed.Id, bed.RecordId, Production.FurnitureKind.Bed, bed.Owner, bed.Position, rotation,
            nodes, use, bed.Capacity, flatOnNode: false, bed: bed);
    }

    /// <summary>
    /// Where sleeper <paramref name="slot"/> lies in <paramref name="bed"/> (and its claimed node index, -1 for an unregistered bed): for a
    /// registered shared bed, claims or keeps its node through <see cref="World.Furniture"/> (returning null when no allowed free node exists);
    /// otherwise <see cref="LieSpot(Fixture, Vector3, double, bool)"/>.
    /// </summary>
    static (Vector3 At, float Yaw, int Node)? BedSpot(World world, int slot, Fixture bed, bool claim)
    {
        if (world.Furniture.UseOf(bed.RecordId) is { } use && bed.Bed.NodesFor(world.Fixtures.BorrowBedNodes) is { Length: > 0 } nodes)
        {
            var rotation = bed.Rotation ?? SimRotation.AroundAxis(Vector3.UnitY, bed.Yaw);
            int node = world.Furniture.HoldNode(world, slot, bed.Id, bed.RecordId, Production.FurnitureKind.Bed, bed.Owner, bed.Position, rotation,
                nodes, use, bed.Capacity, flatOnNode: false, claim: claim, bed: bed);
            if (node < 0) return null;

            var at = bed.Position + Vector3.Transform(nodes[node].At, bed.Turn);
            return (at, MathF.IEEERemainder(bed.Yaw + nodes[node].Yaw, MathF.Tau), node);
        }

        var (plainAt, plainYaw) = LieSpot(bed, world.Characters.Next[slot].Position, world.GameHours, world.Fixtures.BorrowBedNodes);
        return (plainAt, plainYaw, -1);
    }

    /// <summary>
    /// The sleep clip for <paramref name="slot"/> on <paramref name="node"/> of <paramref name="bed"/>: per-node override and policies when
    /// registered, else the bed's default clip.
    /// </summary>
    static string? BedClip(World world, int slot, Fixture bed, int node)
    {
        if (node < 0 || world.Furniture.UseOf(bed.RecordId) is not { } use) return bed.Bed.Clip;

        return world.Furniture.ClipOf(world, world.Characters.IdOf(slot), bed.Id, bed.RecordId, Production.FurnitureKind.Bed, bed.Owner, use, node,
            bed.Bed.Clip);
    }

    /// <summary>
    /// A walk to the bed failed at <paramref name="at"/> (<c>notifyPathImpossible</c> <c>FUN_140796ed0</c> over <c>FUN_14054d410</c>,
    /// <b>Verified</b>): the use node nearest it, within 20 units, is marked bad for <see cref="BadNodeHours"/>; <see cref="LieSpot"/> skips it (and
    /// returns node 0 when every node is marked, <c>FUN_14054b850</c>). A bed with fewer than 2 nodes has nothing to mark. Serial phases only.
    /// </summary>
    public static void MarkBadNode(World world, Fixture bed, Vector3 at)
    {
        if (bed.Bed.NodesFor(world.Fixtures.BorrowBedNodes) is not { Length: >= 2 } nodes) return;
        var turn = bed.Turn;
        int best = -1;
        float bestD = BadNodeReach * BadNodeReach;
        for (int i = 0; i < nodes.Length; i++)
        {
            float d = Vector3.DistanceSquared(bed.Position + Vector3.Transform(nodes[i].At, turn), at);
            if (d < bestD) (best, bestD) = (i, d);
        }

        if (best < 0) return;
        var list = bed.BadNodes ??= [];
        list.RemoveAll(e => e.Node == best || world.GameHours > e.Stamp + BadNodeHours);
        list.Add((best, world.GameHours));
    }

    /// <summary>
    /// The exit node of a cage (the original's hold clear <c>FUN_140661f90</c>, run while the occupant is still held, docs/game/locks.md
    /// "Exit spot"): the cage's use node nearest the cage's own position (a Prisoner Cage's is on its door side, local +Z); null when the cage
    /// has none (the pole), where the occupant stays. One leaving stands at it put on the navmesh (<see cref="StepOut"/>).
    /// </summary>
    public static Vector3? ExitSpot(Fixture cage) => Nearest(cage, cage.UseNodes, cage.Position)?.At;

    /// <summary>
    /// <c>Building::getPositionMarker(from)</c> (vtable slot 0x470, FUN_14054b850, <b>Verified</b>) of a bed or cage by fixture id: the use node
    /// nearest <paramref name="from"/> (a bed skips its marked-bad nodes; a lone node is the marker), else the building's position marker
    /// (<see cref="Fixture.Marker"/>, its position without one); null for an unknown id.
    /// </summary>
    public Vector3? PositionMarker(string fixtureId, Vector3 from, double now = 0)
    {
        if (Find(fixtureId) is not { } f) return null;
        if (f.Kind == FixtureKind.Bed) return LieSpot(f, from, now, BorrowBedNodes).At;
        return Nearest(f, f.UseNodes, from)?.At ?? f.Marker ?? f.Position;
    }

    /// <summary>
    /// <see cref="PositionMarker"/> on the floor: of a cage's use nodes those with a floor within <see cref="MovementSystem.FloorSlack"/> of their
    /// height (<see cref="IWalkability.FloorNear"/>), the one nearest <paramref name="from"/>, moved onto that floor; <see cref="PositionMarker"/>
    /// for a bed or when no node has one (engine choice: the cage cuts a hole in the floor mesh, and a node at a floor's edge stands over the storey
    /// below, so an attacker downstairs was sent under an upstairs cage, #649).
    /// </summary>
    public Vector3? FloorMarker(string fixtureId, Vector3 from, IWalkability walk, double now = 0)
    {
        if (Find(fixtureId) is not { } f) return null;
        if (f.Kind == FixtureKind.Bed || f.UseNodes is not { Length: > 0 } nodes) return PositionMarker(fixtureId, from, now);

        var turn = f.Turn;
        Vector3? best = null;
        float bestD = float.MaxValue;
        foreach (var node in nodes)
        {
            var at = f.Position + Vector3.Transform(node.At, turn);
            float d = Vector3.DistanceSquared(at, from);
            if (d >= bestD || walk.FloorNear(at.X, at.Z, at.Y, MovementSystem.FloorSlack) is not { } floor) continue;
            (best, bestD) = (floor, d);
        }

        return best ?? PositionMarker(fixtureId, from, now);
    }

    /// <summary>
    /// The use node of a fixture's record (<see cref="UseNodes"/>, loaded only for cages, so read here from the record) nearest
    /// <paramref name="from"/> (squared 3D distance) that <paramref name="stand"/> turns into a standing point; that point, null when none does.
    /// </summary>
    internal static Vector3? NodeNear(GameDatabase db, Fixture f, Vector3 from, Func<Vector3, Vector3?> stand)
    {
        if (db.Find(f.RecordId) is not { } record || UseNodes(db, record) is not { } nodes) return null;

        var turn = f.Turn;
        Vector3? best = null;
        float bestD = float.MaxValue;
        foreach (var node in nodes)
        {
            var at = f.Position + Vector3.Transform(node.At, turn);
            float d = Vector3.DistanceSquared(at, from);
            if (d >= bestD || stand(at) is not { } spot) continue;
            (best, bestD) = (spot, d);
        }

        return best;
    }

    /// <summary>
    /// The one way to choose where a walk to a container ends: its use node nearest <paramref name="from"/> that stands on the container's own floor
    /// (<see cref="Perception.SightMap.OnFloorOf"/>) in its room, also for one stacked on other furniture, else that floor beside the furniture that
    /// covers the nodes; for one without use nodes, that floor beside its position (#4416); failing those, a node on any floor within
    /// <see cref="WorkHeight"/> of it there, else its position; null for no container. The original walks to <c>getPositionMarker</c>
    /// (docs/game/buildings-production.md "Work distance"). Never walk to a container's position: it lies in the container's collision, its floor
    /// point could be the terrain outside the wall, out of <see cref="InStoreRoom"/>, and under a large box the floor has no polygon (#2912).
    /// </summary>
    internal static Vector3? WalkSpot(World world, GameDatabase db, string id, Vector3 from)
    {
        if (world.Fixtures.Find(id) is not { } box) return null;

        Vector3? Stand(Vector3 node) =>
            world.Walkability.FloorNear(node.X, node.Z, box.Position.Y, WorkHeight) is { } floor && InStoreRoom(world, box, floor) ? floor : null;

        // On top of a tall chest the box can be nearer the level above than its own floor.
        const float stacked = ContainerAccess.StackedHeight;
        Vector3? OnItsFloor(Vector2 at)
        {
            var floor = world.Walkability.FloorNear(at.X, at.Y, box.Position.Y, WorkHeight);
            if (floor is not { } level || !world.Sight.OnFloorOf(world, box, level))
                floor = world.Walkability.FloorNear(at.X, at.Y, box.Position.Y - stacked / 2, stacked / 2);

            return floor is { } f && ContainerAccess.SameFloor(world, box, f) && world.Sight.OnFloorOf(world, box, f) && InStoreRoom(world, box, f)
                ? f
                : null;
        }

        // The furniture under it can cover every spot: the first floor going outward, a step at a time (engine choice), from which the container is
        // still in use range.
        float reach = MathF.Min(StillReachFactor * MathF.Max(box.UseRange, ContainerAccess.ContainerReach), ContainerAccess.TradingRange);
        var origin = new Vector2(box.Position.X, box.Position.Z);
        Vector3? Outward(Vector2 at, Vector2 way)
        {
            for (float step = 5; step < reach; step += 5)
            {
                if (OnItsFloor(at + way * step) is not { } floor) continue;

                var stand = new Vector2(floor.X, floor.Z);
                if (Vector2.Distance(stand, at) < reach && Vector2.Distance(stand, origin) <= ContainerAccess.TradingRange) return floor;
            }

            return null;
        }

        Vector3? Beside(Vector3 node)
        {
            var way = new Vector2(node.X, node.Z) - origin;
            return way.Length() < 1 ? null : Outward(new(node.X, node.Z), Vector2.Normalize(way));
        }

        // Without a use node its reach is measured from its position: of the floors found in eight directions (engine choice), the one nearest the
        // walker.
        Vector3? Around()
        {
            if (db.Find(box.RecordId) is { } record && UseNodes(db, record) is not null) return null;

            Vector3? best = null;
            for (int i = 0; i < 8; i++)
            {
                var way = new Vector2(StrictMathF.Cos(i * MathF.PI / 4), StrictMathF.Sin(i * MathF.PI / 4));
                if (Outward(origin, way) is { } floor
                    && (best is not { } b || Vector3.DistanceSquared(floor, from) < Vector3.DistanceSquared(b, from)))
                {
                    best = floor;
                }
            }

            return best;
        }

        return NodeNear(db, box, from, node => OnItsFloor(new(node.X, node.Z))) ?? NodeNear(db, box, from, Beside) ?? NodeNear(db, box, from, Stand)
                ?? Around() ?? box.Position;
    }

    /// <summary>
    /// Whether <paramref name="at"/>, taken at the container's height, lies in the room of the building holding the container <paramref name="box"/>
    /// (within <see cref="StoreRoomMargin"/>); true for a store that is a building of its own or stands in one the sight map holds no room for.
    /// Engine choice, as a player machine's (docs/game/buildings-production.md "Work distance", #1180: the original's worker walked round through
    /// the door to a bench against the wall's inside): the use range alone reached through a house's wall, and NPCs took food from a storage inside
    /// without walking to it (#2061). The container's height, as a walker can stand on the ground under a raised floor the navmesh lacks.
    /// </summary>
    internal static bool InStoreRoom(World world, Fixture box, Vector3 at)
    {
        if (box.Id == box.Building || !world.Sight.HasRoom(box.Building)) return true;

        return world.Sight.InRoomOf(box.Building, at with { Y = box.Position.Y }, StoreRoomMargin);
    }

    /// <summary>
    /// The use node of <paramref name="f"/> nearest <paramref name="from"/> in the world (squared 3D distance), with its facing; null with no nodes.
    /// When <paramref name="skipBadAt"/> is finite, skips nodes marked bad at that game hour without allocating a delegate.
    /// </summary>
    static (Vector3 At, float Yaw)? Nearest(Fixture f, UseNode[]? nodes, Vector3 from, double skipBadAt = double.NaN)
    {
        if (nodes is null) return null;

        bool checkBad = !double.IsNaN(skipBadAt);
        var turn = f.Turn;
        (Vector3 At, float Yaw)? best = null;
        float bestD = float.MaxValue;
        for (int i = 0; i < nodes.Length; i++)
        {
            if (checkBad && IsBadNode(f, i, skipBadAt)) continue;
            var at = f.Position + Vector3.Transform(nodes[i].At, turn);
            float d = Vector3.DistanceSquared(at, from);
            if (d < bestD) (best, bestD) = ((at, MathF.IEEERemainder(f.Yaw + nodes[i].Yaw, MathF.Tau)), d);
        }

        // every node skipped: node 0
        return best
                ?? (nodes.Length > 0 ? (f.Position + Vector3.Transform(nodes[0].At, turn), MathF.IEEERemainder(f.Yaw + nodes[0].Yaw, MathF.Tau))
                        : null);
    }

    /// <summary>
    /// Drops every list built from the fixtures and properties, each built again on its next read. Every step that adds, removes or re-owns
    /// fixtures calls it, so none can leave one list stale (a stale door list once drew new doors shut while people walked through them); it bumps
    /// <see cref="IdsRevision"/> for the same reason.
    /// </summary>
    void DropDerivedLists()
    {
        IdsRevision++;
        DropOwnedLists();
        _containerList = null;
        DropContainerSpots();
        _doorPicks = null;
        _doorsByCell = null;
        _doorsByBuilding = null;
        _bedSpots = null;
        _bedList = null;
        _bedsByCell = null;
        _bedsByZone = null;
        _cageList = null;
        _doorList = null;
        _gateList = null;
        _rackList = null;
        DropCageSpots();
        _dummySpots = null;
    }

    /// <summary>
    /// A moved, added or removed cage changes the published positions and the search areas it belongs to.
    /// </summary>
    void DropCageSpots()
    {
        _publishedCages = null;
        _cagesByArea.Clear();
    }

    /// <summary>
    /// A moved, added or removed container changes the published spots, the cells and the search areas it belongs to.
    /// </summary>
    void DropContainerSpots()
    {
        _containerSpots = null;
        _containersByCell = null;
        _containersByArea.Clear();
    }

    /// <summary>
    /// Forgets a building's fixtures (a player building dismantled); its doors are opened in the navmesh.
    /// </summary>
    public void Unregister(string buildingInstance) => UnregisterCore(world: null, buildingInstance);

    /// <summary>
    /// Forgets a building's fixtures and clears any shared furniture reservations for its removed beds and seats.
    /// </summary>
    internal void Unregister(World world, string buildingInstance) => UnregisterCore(world, buildingInstance);

    void UnregisterCore(World? world, string buildingInstance)
    {
        if (!_byBuilding.Remove(buildingInstance, out var list)) return;
        _buildings.Remove(buildingInstance);
        BuildingChanges.Note(buildingInstance);
        RemoveSeats(world, buildingInstance);
        foreach (var f in list)
        {
            world?.Furniture.Forget(f.Id);
            if (f.Contents is not null) _containerRemovals++;
            _all.Remove(f);
            _byId.Remove(f.Id);
        }

        DropDerivedLists();
        _initialApplied.Remove(buildingInstance);
        _doors?.SetDoorsBlocked(buildingInstance, false);
    }

    /// <summary>
    /// The fixture kind of a record: a cage by its function, a container with a lock, else none.
    /// </summary>
    FixtureKind? Lockable(GameDatabase db, GameRecord record)
    {
        if (TownBuildings.FunctionOf(db, record, _functions)?.GetInt("function") == TownBuildings.CageFunction)
            return FixtureKind.Cage;

        return record.GetBool("has lock") ? FixtureKind.Container : null;
    }

    /// <summary>
    /// The name of the first animation the functionality's <paramref name="list"/> names (null: none).
    /// </summary>
    static string? FirstClip(GameDatabase db, GameRecord functionality, string list) =>
        functionality.GetReferences(list) is [var first, ..] ? db.Find(first.TargetStringId)?.BaseName : null;

    /// <summary>
    /// A fixture of a record on <paramref name="floor"/>: its kind, place, owner, lock and storage as the record and its functionality say.
    /// </summary>
    Fixture Make(World world, GameDatabase db, FixtureKind kind, string id, string building, GameRecord record, int site, int owner,
            FactionData? faction, Vector3 at, float yaw, int storageWidth = 0, int storageHeight = 0, string host = "", FixtureFloor? floor = null)
    {
        var functionality = TownBuildings.FunctionOf(db, record, _functions);
        bool locked = kind != FixtureKind.Container || record.GetBool("has lock");
        bool rack = kind == FixtureKind.Cage && functionality is not null && TownBuildings.IsRack(functionality);
        return new Fixture
        {
            Id = id,
            Building = building,
            Floor = floor,
            Kind = kind,
            RecordId = record.StringId,
            Site = site,
            Owner = owner,
            Position = at,
            Yaw = yaw,
            HostRecordId = host,
            Clips = kind == FixtureKind.Cage && functionality is not null
                    ? new CageClips(FirstClip(db, functionality, "animation"), FirstClip(db, functionality, "animation KO"),
                            FirstClip(db, functionality, "animation dazed"), FirstClip(db, functionality, "animation lockpick")) : default,
            UseNodes = kind == FixtureKind.Cage ? UseNodes(db, record) : null,
            Rack = rack,
            WantsLock = rack,
            Restrains = functionality?.GetBool("restrains movement") ?? false,
            OccupantSelection = kind == FixtureKind.Cage && (functionality?.GetBool("occupant selection") ?? false),
            UseRange = functionality is null ? 25 : FloatOf(functionality, "use range", 25),
            Function = functionality?.GetInt("function") ?? -1,
            Contents = kind == FixtureKind.Container && storageWidth > 0 && storageHeight > 0
                    ? new Items.Inventory(storageWidth, storageHeight)
                    {
                        StackBonusMult = record.GetFloat("stackable bonus mult", 1),
                        Limited = Data.Gameplay.Construction.MachineData.Limits(db, record).Count > 0,
                    } : null,
            Lock = !locked ? null
                    : new LockState { Level = RollLevel(world.Seed, id, faction, IntOf(record, "lock level bonus"), door: false),
                            Hardness = FloatOf(record, "hardness") },
        };
    }

    /// <summary>
    /// The lock level at creation (docs/game/locks.md "Lock object", <b>Verified</b> formula; the roll is Meitou's seeded stream).
    /// </summary>
    public static int RollLevel(ulong seed, string id, FactionData? faction, int bonus, bool door)
    {
        int r = Math.Max(0, faction?.LockLevelRandom ?? 10);
        int delta = r > 0 ? Rng.Int(Rng.Hash(seed, Rng.StableHash(id), RngPurpose.Lock, 0), 2 * r + 1) - r : 0;
        int level = (faction?.DoorsLockLevel ?? 40) + delta + bonus;
        level = door ? (level < 2 ? 1 : level) : Math.Max(level, 0);
        return Math.Min(level, 100);
    }

    /// <summary>
    /// A door record's target in material units (<see cref="Data.Gameplay.Construction.BuildingBuildData.Target"/>), the whole of its progress;
    /// 1 when it has none.
    /// </summary>
    static float DoorTargetOf(GameRecord? door)
    {
        if (door is not { Type: FcsRecordType.Building }) return 1;

        float target = Data.Gameplay.Construction.BuildingBuildData.From(door).Target;
        return target > 0 ? target : 1;
    }

    /// <summary>
    /// A record's integer field, or its float rounded (0: none).
    /// </summary>
    static int IntOf(GameRecord? r, string key) =>
        r is null ? 0 : r.Ints.TryGetValue(key, out int v) ? v : r.Floats.TryGetValue(key, out float f) ? (int)MathF.Round(f) : 0;

    /// <summary>
    /// A record's float field, or its integer (<paramref name="fallback"/>: none).
    /// </summary>
    static float FloatOf(GameRecord? r, string key, float fallback = 0) =>
        r is null ? fallback : r.Floats.TryGetValue(key, out float v) ? v : r.Ints.TryGetValue(key, out int n) ? n : fallback;

    /// <summary>
    /// Binds held characters to the fixtures their <see cref="CharacterCold.InWhat"/> names (a loaded prisoner whose cage registers later).
    /// Bed sleepers are admitted in a first pass before positioning so multi-user beds see all loaded occupants when seeding held nodes. A
    /// prisoner suspended with its offline player (<see cref="CharacterTable.Suspend"/>) takes its cage too, as it keeps one it was already bound to
    /// (<see cref="Holds"/>); a suspended sleeper takes its bed when its player is back (<see cref="BindReturned"/>, <paramref name="returned"/>), if
    /// it is still free: whoever lay down in it meanwhile stays. A nest's prisoners take the cages they stand at first (<see cref="BindByPlace"/>);
    /// whoever its standing nest then has no cage or bed for goes free, unless more of its pieces may still come (<paramref name="wholeCamp"/>), and
    /// so does the prisoner of a nest that moved away (<see cref="Population.PopulationSystem.CampGone"/>).
    /// </summary>
    internal void Bind(World world, bool returned = false, bool wholeCamp = true)
    {
        BindByPlace(world);
        var table = world.Characters;
        var next = table.Next;
        List<(int Slot, Fixture Bed)>? boundBeds = null;
        var population = world.SystemOf<PopulationSystem>();
        foreach (int s in table.AnyBitSlots(ColdColumn.Held, 0xFF))
        {
            if (table.Cold(s) is not { InSomething: not HeldState.None, InWhat: { } what } c
                || !(next[s].Alive || c.InSomething == HeldState.Imprisoned && table.IsKept(s)))
                continue;

            var id = table.IdOf(s);
            var f = HeldFixture(world, id, c, what);
            if (f is not null && Holds(table, f, id)) continue;

            bool nest = world.NestBuildings.Stands(what);
            // A nest's prisoner that stands at none of its cages waits for its offline player: only then can it be put at the one its number names.
            if (nest && !next[s].Alive) continue;

            if (f is null || (returned || nest ? !IsFree(table, f) : !Claims(world, f, id, c)))
            {
                // Its nest stands and has no cage or bed for it: it goes free (engine choice). Held by nothing it stood at the old spot for good,
                // where nobody could reach it, and the cage there counted as empty and took another (#3970). The same when a server's nest moved
                // while it was out of the world: no cage is left where it stands (#4554).
                // The same for a saved pole that went with the old version of its town (DropSavedTownCages).
                bool gone = f is null && c.InSomething == HeldState.Imprisoned && (population?.CampGone(world, what) == true || IsDropped(what));
                if (nest && wholeCamp || gone)
                    ReleaseHeld(world, id);
                continue;
            }

            TakeLoaded(table, f, id, c);

            // It stands at another cage or at none, and the original keeps a held character at the building its handle names (FUN_1405cf130).
            if (nest && c.InSomething == HeldState.Imprisoned) Hold(table, s, c, f.Position, f.Yaw);
            if (c.InSomething == HeldState.Bed) (boundBeds ??= []).Add((s, f));
        }

        if (boundBeds is null) return;

        // A loaded sleeper is put at its lie spot again (engine choice: a save from before LieSpot holds it at the bed's origin, half off the
        // mattress), still sleeping: a task other than Sleep would get it up (BedSystem). It plays the bed's clip as one laid in does (EnterBed);
        // the clip is not saved. It takes the clip at once, as a character's first clips are: until its bed registered it lay in the lying clip,
        // and a fade from that one (held while a load stays paused) twisted the body across the mattress.
        foreach (var (s, f) in boundBeds)
        {
            var c = table.Cold(s)!;

            // One that took up a job or an order before its bed registered gets up for it (BedSystem). Put back to sleep, it lay there for good: the
            // job counted as started (#3438).
            if ((CharacterTask)next[s].Task is not (CharacterTask.Sleep or CharacterTask.Idle) && BedSystem.CanLeave(world, c)) continue;

            var id = table.IdOf(s);
            if (BedSpot(world, s, f, claim: true) is { } spot)
            {
                table.Place(s, spot.At, spot.Yaw, CharacterTask.Sleep);
                c.OperateClip = BedClip(world, s, f, spot.Node);
                c.OperateClipStart = world.Furniture.SleepClock(world, f, id);
            }
            else
            {
                var (at, yaw) = LieSpot(f, next[s].Position, world.GameHours, BorrowBedNodes);
                table.Place(s, at, yaw, CharacterTask.Sleep);
                c.OperateClip = f.Bed.Clip;
                c.OperateClipStart = null;
            }

            if (c.Animation is { } shown) shown.Count = 0;
        }
    }

    /// <summary>
    /// Binds each prisoner of a standing nest to the free cage it stands at (<see cref="CampCageAt"/>). All of them before anybody takes a cage by
    /// its number: a number can name another piece since (<see cref="NestBuildings.Stands"/>), at which somebody else stands.
    /// </summary>
    void BindByPlace(World world)
    {
        var table = world.Characters;
        foreach (int s in table.AnyBitSlots(ColdColumn.Held, 0xFF))
        {
            if (table.Cold(s) is not { InSomething: HeldState.Imprisoned, InWhat: { } what } c || !table.IsKept(s)) continue;
            if (!world.NestBuildings.Stands(what)) continue;

            var id = table.IdOf(s);
            if (_byId.TryGetValue(what, out var own) && Holds(table, own, id)) continue;
            if (CampCageAt(world, what, table.Next[s].Position) is { } cage) TakeLoaded(table, cage, id, c);
        }
    }

    /// <summary>
    /// Makes a held character the occupant of <paramref name="f"/>, the fixture found for it.
    /// </summary>
    static void TakeLoaded(CharacterTable table, Fixture f, CharacterId id, CharacterCold c)
    {
        string? what = c.InWhat;
        Admit(table, f, id);
        c.InWhat = f.Id;

        // A loaded prisoner plays its cage's poses as one put in does (Imprison): stand, out-cold foetal, a pole's own clip.
        if (c.InSomething == HeldState.Imprisoned && f.Kind == FixtureKind.Cage) c.CageClips = f.Clips;

        // Matched from the original's keys: the held state is the one loaded, so they are written back as read (HeldSave.Write).
        if (c.Save is { } loaded && loaded.InWhat == what) loaded.InWhat = f.Id;
    }

    /// <summary>
    /// The <see cref="OfflineProtection.Changes"/> at the last <see cref="BindReturned"/>.
    /// </summary>
    long _boundOfflineChanges;

    /// <summary>
    /// Binds the held characters again once a player left or came back: a town that registered while the player was away found its sleeper
    /// suspended, and nothing bound it later.
    /// </summary>
    void BindReturned(World world)
    {
        if (_boundOfflineChanges == world.Offline.Changes) return;

        _boundOfflineChanges = world.Offline.Changes;
        Bind(world, returned: true);
    }

    /// <summary>
    /// Whether <paramref name="held"/> takes the fixture its save names: a free one, or one a prisoner holds by the original's keys alone while
    /// <paramref name="held"/>'s are Meitou's. Two prisoners claim one cage only in a Meitou save whose load left the original's prisoner out (#1271),
    /// whose record kept the original's keys as read; the cage was empty in that game and Meitou caged the other there since, so the newer claim
    /// wins and the stale one, in the cage or still to come, is let go where it stands (engine choice: the original never saves such a pair).
    /// </summary>
    bool Claims(World world, Fixture f, CharacterId held, CharacterCold c)
    {
        var table = world.Characters;
        if (IsFree(table, f)) return true;

        // A frozen prisoner still holds the cage. A loaded claimant cannot displace it while ReleaseHeld cannot resolve it.
        var occupant = f.Occupant;
        bool present = table.TryResolveNext(occupant, out int o);
        if (!present && f.Kind == FixtureKind.Cage) return false;

        bool newer = HeldByMeitou(c);
        bool occupantNewer = present && table.Cold(o) is { } other && HeldByMeitou(other);
        if (newer == occupantNewer) return false;

        if (newer) ReleaseHeld(world, occupant);
        else ReleaseHeld(world, held);

        return newer;
    }

    /// <summary>
    /// Whether a loaded character's held state was read from Meitou's keys (<see cref="Saving.HeldSave.MeitouWhat"/>), which Meitou writes when it
    /// holds or frees a character after the load; the original's keys alone are a hold left as read.
    /// </summary>
    static bool HeldByMeitou(CharacterCold c) => c.Save?.Source.GameState?.Strings.ContainsKey(Saving.HeldSave.MeitouWhat) == true;

    /// <summary>
    /// The fixture a held character's <see cref="CharacterCold.InWhat"/> names: a fixture id, a standalone bed, a building of the player's the
    /// original's save names, or a generated interior cage or bed of the original's save. A nest's prisoner is looked for by its place before
    /// (<see cref="BindByPlace"/>); the piece its number names now may be no cage.
    /// </summary>
    Fixture? HeldFixture(World world, CharacterId held, CharacterCold c, string what)
    {
        if (_byId.TryGetValue(what, out var f) && Holds(world.Characters, f, held)) return f;
        if (c.InSomething == HeldState.Imprisoned && world.NestBuildings.Stands(what)) return f is { Kind: FixtureKind.Cage } ? f : null;

        if (f is not null) return f;
        if (StandaloneBed(c, what) is { } bed) return bed;
        if (PlayerBuildingFixture(c, what) is { } own) return own;
        if (SavedSpots?.GetValueOrDefault(what) is not { } spot) return null;
        return c.InSomething switch
        {
            HeldState.Imprisoned => InteriorCageAt(spot),
            HeldState.Bed => InteriorBedAt(spot),
            _ => null,
        };
    }

    /// <summary>
    /// The free cage of the nest that <paramref name="what"/> names a piece of, standing at <paramref name="at"/> (<see cref="SavedSpotReach"/>, on
    /// the ground plane), or null. A cage may stand there under a zone key now (<see cref="NestPiece.FromSave"/>).
    /// </summary>
    Fixture? CampCageAt(World world, string what, Vector3 at)
    {
        var table = world.Characters;
        string prefix = NestBuildings.Prefix(what);
        var spot = new Vector2(at.X, at.Z);
        foreach (var f in Cages)
        {
            bool near = Vector2.DistanceSquared(new Vector2(f.Position.X, f.Position.Z), spot) <= SavedSpotReach * SavedSpotReach;
            if (!near || !IsFree(table, f)) continue;

            if (f.Nest || NestBuildings.Prefix(f.Id) == prefix || world.NestBuildings.Find(f.Id) is { Piece.FromSave: true }) return f;
        }

        return null;
    }

    /// <summary>
    /// A standalone bed's fixture: such a bed is saved as a building, including when it belongs to a town.
    /// </summary>
    Fixture? StandaloneBed(CharacterCold c, string building) =>
        c.InSomething == HeldState.Bed && _byId.TryGetValue(building + "@bed0", out var f) && !f.Indoors ? f : null;

    /// <summary>
    /// The cage or bed of a building of the player's that the original's <c>in what</c> names: the save's state is known by its zone and instance
    /// (<see cref="BuildingKey"/>), the player's building by its instance alone (<c>BuildingSave</c>), so a prisoner in a cage the player built
    /// sat in none (#1271).
    /// </summary>
    Fixture? PlayerBuildingFixture(CharacterCold c, string what)
    {
        int colon = what.IndexOf(':');
        if (colon < 0) return null;

        string instance = what[(colon + 1)..];
        if (_byId.TryGetValue(instance, out var f) && f.Id == f.Building) return f;
        return StandaloneBed(c, instance);
    }

    /// <summary>
    /// The interior bed fixture with the spot's record standing at the spot (<see cref="SavedSpotReach"/>), or null.
    /// </summary>
    Fixture? InteriorBedAt(SavedSpot spot)
    {
        foreach (var b in BedSpots)
        {
            bool near = Vector3.DistanceSquared(b.Position, spot.Position) <= SavedSpotReach * SavedSpotReach;
            if (b.Record == spot.Record && near) return _byId.GetValueOrDefault(b.Id);
        }

        return null;
    }

    /// <summary>
    /// The interior cage fixture with the spot's record standing at the spot (<see cref="SavedSpotReach"/>), or null.
    /// </summary>
    Fixture? InteriorCageAt(SavedSpot spot)
    {
        foreach (var f in Cages)
        {
            bool near = Vector3.DistanceSquared(f.Position, spot.Position) <= SavedSpotReach * SavedSpotReach;
            if (f.Id != f.Building && f.RecordId == spot.Record && near) return f;
        }

        return null;
    }

    #endregion

    #region Doors

    /// <summary>
    /// Guards the first asking of a door's spot (<see cref="DoorSpotOf"/>): the parallel phases and a server's look rounds ask on the workers.
    /// </summary>
    readonly Lock _doorSpotGate = new();

    /// <summary>
    /// Applies a squad template's <c>initial door state</c> to the doors of its home (docs/game/locks.md "Doors", <b>Verified</b>): 0 CLOSED unlocked
    /// and whole, 1 OPEN, 2 LOCKED and closed, 3 BROKEN (lock and door). Once per building (the first squad's), and not to doors restored from a
    /// save.
    /// </summary>
    public void ApplyInitialDoorState(string buildingInstance, int state)
    {
        if (!_byBuilding.TryGetValue(buildingInstance, out var list) || !_initialApplied.Add(buildingInstance)) return;
        foreach (var d in list)
        {
            if (d.Kind != FixtureKind.Door || d.Restored || d.Lock is not { } l) continue;
            switch (state)
            {
                case 1:
                    l.Locked = false;
                    l.Broken = false;
                    d.DoorBroken = false;
                    d.DoorProgress = 1;
                    d.Motion = DoorMotion.Open;
                    d.OpenAmount = 1;
                    break;
                case 2:
                    l.Locked = true;
                    l.Broken = false;
                    d.DoorBroken = false;
                    d.DoorProgress = 1;
                    d.Motion = DoorMotion.Closed;
                    d.OpenAmount = 0;
                    break;
                case 3:
                    l.Locked = false;
                    l.Broken = true;
                    d.DoorBroken = true;
                    d.DoorProgress = 0;
                    d.Motion = DoorMotion.Closed;
                    d.OpenAmount = 0;
                    break;
                default:
                    l.Locked = false;
                    l.Broken = false;
                    d.DoorBroken = false;
                    d.DoorProgress = 1;
                    d.Motion = DoorMotion.Closed;
                    d.OpenAmount = 0;
                    break;
            }
        }

        SyncDoors(buildingInstance);
    }

    /// <summary>
    /// Locks or unlocks a fixture outright (the owner's 3.3 s lock and unlock tasks end here; the timing is the caller's).
    /// </summary>
    public void SetLocked(Fixture fixture, bool locked)
    {
        if (fixture.Lock is not { } l) return;
        l.Locked = locked;
        l.PickTime = 0;
        l.NextRoll = LockState.FirstRoll;
        Touch(fixture);
    }

    /// <summary>
    /// Starts opening a closed door (the original's <c>FUN_140297040</c>, <b>Verified</b>: only from state 0; it tests no lock, its callers do).
    /// False when it was not closed.
    /// </summary>
    public static bool OpenDoor(Fixture door)
    {
        if (door.Kind != FixtureKind.Door || door.Motion != DoorMotion.Closed) return false;
        door.Motion = DoorMotion.Opening;
        return true;
    }

    /// <summary>
    /// Starts closing an open door (<c>FUN_140298c50</c>, <b>Verified</b>: only from state 1, and never a smashed door). False when it was not open.
    /// </summary>
    public static bool CloseDoor(Fixture door)
    {
        if (door.Kind != FixtureKind.Door || door.DoorBroken || door.Motion != DoorMotion.Open) return false;
        door.Motion = DoorMotion.Closing;
        return true;
    }

    /// <summary>
    /// Has <paramref name="door"/> shut behind whoever it is opened for (<see cref="Fixture.ShutBehind"/>), its lock cleared until then.
    /// </summary>
    internal void LetPass(Fixture door)
    {
        if (door.Lock is { EffectivelyLocked: true } l)
        {
            l.Locked = false;
            door.ShutBehind = ShutBehind.Lock;
            Touch(door);
        }
        else if (door.ShutBehind == ShutBehind.None) door.ShutBehind = ShutBehind.Shut;
    }

    /// <summary>
    /// Moves every opening or closing door on by <c>door move speed</c> x <paramref name="dt"/> (the door's update, <c>FUN_140299030</c>,
    /// <b>Verified</b>): an opening one is open at 1, a closing one closed below 0, and then locked when it <c>wants lock</c> (<c>FUN_1402969f0</c>)
    /// or was locked before somebody was let through it (<see cref="Fixture.ShutBehind"/>).
    /// </summary>
    public void StepDoors(float dt)
    {
        foreach (var f in DoorFixtures)
        {
            if (f.Motion is not (DoorMotion.Opening or DoorMotion.Closing)) continue;
            if (f.Motion == DoorMotion.Opening)
            {
                bool wasNavOpen = f.OpenAmount >= DoorLeaf.NavOpen;
                f.OpenAmount += dt * f.Leaf.Speed;
                if (f.OpenAmount >= 1)
                {
                    f.OpenAmount = 1;
                    f.Motion = DoorMotion.Open;
                }

                if (!wasNavOpen && f.OpenAmount >= DoorLeaf.NavOpen) SyncDoors(f.Building);   // the navmesh counts it open now, locked or not
            }
            else if (f.Motion == DoorMotion.Closing)
            {
                bool wasNavOpen = f.OpenAmount >= DoorLeaf.NavOpen;
                f.OpenAmount -= dt * f.Leaf.Speed;
                if (wasNavOpen && f.OpenAmount < DoorLeaf.NavOpen) SyncDoors(f.Building);
                if (f.OpenAmount >= 0) continue;
                f.OpenAmount = 0;
                f.Motion = DoorMotion.Closed;
                bool relock = f.ShutBehind == ShutBehind.Lock;
                f.ShutBehind = ShutBehind.None;
                if ((f.WantsLock || relock) && f.Lock is { } l)
                {
                    l.Locked = true;
                    Touch(f);
                }
            }
        }
    }

    /// <summary>
    /// Where a door's leaf is in the world (closed), asked of the door gate once; null without a gate or when it does not know the door. Any
    /// thread: the first asking fills the spot under a lock and raises the door's flag after it.
    /// </summary>
    public DoorSpot? DoorSpotOf(Fixture door)
    {
        if (door.Kind != FixtureKind.Door) return null;
        if (door.SpotAsked) return door.Spot;
        if (_doors is not { } doors) return null;

        lock (_doorSpotGate)
        {
            if (door.SpotAsked) return door.Spot;

            door.Spot = doors.DoorSpotOf(door.HostRecordId, door.DoorIndex) is { } local ? PlacedSpot(door, local) : null;
            door.SpotAsked = true;
            return door.Spot;
        }
    }

    /// <summary>
    /// A door's <paramref name="local"/> spot (in its host's frame) as placed in the world.
    /// </summary>
    static DoorSpot PlacedSpot(Fixture door, DoorSpot local)
    {
        // The whole placement turn: a gate's leaf high on a tilted building (an Ancient Lab Ramp Gate, 231 up, placed 8-10° off level) landed
        // 30-40 units off its leaf with the yaw alone (#560). The normal stays horizontal.
        var turn = door.Rotation ?? SimRotation.AroundAxis(Vector3.UnitY, door.Yaw);
        return local with
        {
            Centre = door.Position + Vector3.Transform(local.Centre, turn),
            Normal = Level(Vector3.Transform(local.Normal, turn), local.Normal),
            Slide = Vector3.Transform(local.Slide, turn),
            Outward = local.Outward == Vector3.Zero ? Vector3.Zero : Level(Vector3.Transform(local.Outward, turn), local.Outward),
        };

        static Vector3 Level(Vector3 n, Vector3 upright)
        {
            if (n.Y == 0) return n;

            var flat = n with { Y = 0 };
            return flat.LengthSquared() > 1e-12f ? Vector3.Normalize(flat) : upright;
        }
    }

    /// <summary>
    /// Tells navigation after a door's lock changed (a pick, a break, an unlock).
    /// </summary>
    public void Touch(Fixture fixture)
    {
        if (fixture.Contents is not null) _containerSpots = null;   // its lock state is published with the spots
        if (fixture.Kind == FixtureKind.Door) SyncDoors(fixture.Building);
    }

    /// <summary>
    /// Tells the door gate whether the building's doors block paths: all closed, locked and whole.
    /// </summary>
    void SyncDoors(string building)
    {
        if (_doors is null || !_byBuilding.TryGetValue(building, out var list)) return;
        bool any = false, blocked = true;
        foreach (var d in list)
        {
            if (d.Kind != FixtureKind.Door) continue;
            any = true;
            if (!BlocksPaths(d)) blocked = false;
        }

        if (any) _doors.SetDoorsBlocked(building, blocked);
    }

    /// <summary>
    /// The building has at least one door and every door blocks paths (the same test <see cref="Doors"/> is told).
    /// </summary>
    public bool IsShut(string building)
    {
        if (!_byBuilding.TryGetValue(building, out var list)) return false;
        bool any = false;
        foreach (var d in list)
        {
            if (d.Kind != FixtureKind.Door) continue;
            any = true;
            if (!BlocksPaths(d)) return false;
        }

        return any;
    }

    /// <summary>
    /// A door blocks paths while it is whole, effectively locked and below the navigation opening threshold.
    /// </summary>
    static bool BlocksPaths(Fixture door) =>
        !door.DoorBroken && door.OpenAmount < DoorLeaf.NavOpen && door.Lock is { EffectivelyLocked: true };

    /// <summary>
    /// The building has doors and all of them are locked (effectively or not; a broken one counts as open). Night rounds test this, not
    /// <see cref="IsShut"/>.
    /// </summary>
    public bool AllDoorsLocked(string building)
    {
        if (!_byBuilding.TryGetValue(building, out var list)) return false;
        bool any = false;
        foreach (var d in list)
        {
            if (d.Kind != FixtureKind.Door) continue;
            any = true;
            if (d.DoorBroken || d.Lock is not { Locked: true, Broken: false }) return false;
        }

        return any;
    }

    /// <summary>
    /// The building has a door open, opening or broken, or no doors (<c>Building::hasAnOpenDoor</c> as the steal roll reads it).
    /// </summary>
    public bool HasOpenDoor(string building)
    {
        if (!_byBuilding.TryGetValue(building, out var list)) return true;
        bool any = false;
        foreach (var d in list)
        {
            if (d.Kind != FixtureKind.Door) continue;
            any = true;
            if (d.OpenForEntry) return true;
        }

        return !any;
    }

    /// <summary>
    /// The faction that owns a building's doors (-1: no doors).
    /// </summary>
    public int DoorOwner(string building)
    {
        if (_byBuilding.TryGetValue(building, out var list))
        {
            foreach (var d in list)
                if (d.Kind == FixtureKind.Door) return d.Owner;
        }

        return -1;
    }

    /// <summary>
    /// Locks or unlocks every door of a building at once (the end of the owner's lock/unlock tasks; their 3.3 s are the caller's); locking closes an
    /// open door first (docs/game/locks.md "Doors"). False when the building has no doors.
    /// </summary>
    public bool SetDoorsLocked(string building, bool locked)
    {
        if (!_byBuilding.TryGetValue(building, out var list)) return false;
        bool any = false;
        foreach (var d in list)
        {
            if (d.Kind != FixtureKind.Door || d.Lock is not { } l) continue;
            any = true;
            if (locked && d.Motion is DoorMotion.Open or DoorMotion.Opening) d.Motion = DoorMotion.Closing;   // the leaf slides shut; the lock holds at once
            l.Locked = locked;
            l.PickTime = 0;
            l.NextRoll = LockState.FirstRoll;
        }

        if (any) SyncDoors(building);
        return any;
    }

    #endregion

    #region Cages and beds

    /// <summary>
    /// The factor on a building's reach while the character is not moving (<c>DAT_141682ad0</c>, read from the exe).
    /// </summary>
    public const float StillReachFactor = 2;

    /// <summary>
    /// The height difference below which a character is on a cage's floor when it is not on the same floor number (<c>AI::isWithinChoppingRange</c>:
    /// 15 for a building with a containing building).
    /// </summary>
    public const float WorkHeight = 15;

    /// <summary>
    /// <see cref="WorkHeight"/> of a building outside any other one (<c>DAT_1416a1b84</c>, <c>AI::isWithinChoppingRange</c>, <b>Verified</b>).
    /// </summary>
    const float OutdoorWorkHeight = 45;

    /// <summary>
    /// The height limit of <paramref name="f"/>: <see cref="WorkHeight"/> in or on another building, <see cref="OutdoorWorkHeight"/> outside.
    /// </summary>
    static float WorkHeightOf(Fixture f) => f.Floor is null && !f.OnHome ? OutdoorWorkHeight : WorkHeight;

    /// <summary>
    /// How far (X/Z) the bed search looks: the original takes the beds of the character's town, or of the nearest town within this distance
    /// (<c>FUN_1408cbea0</c>: squared 1.5625e7); Meitou has no player towns, so it takes the beds within it (<b>engine choice</b>).
    /// </summary>
    public const float BedSearchRange = 3952.85f;

    /// <summary>
    /// The bed weight factor for a bed inside town walls (<c>amInsideTownWalls</c> above 0; <c>DAT_14168bf24</c> = 4.0, <b>Verified</b>,
    /// <c>FUN_1408cfe00</c>).
    /// </summary>
    public const float InsideWallsBedFactor = 4;

    /// <summary>
    /// Whether a bed with no use nodes of its own lies its sleeper at the ones <see cref="BedNodeDonors"/> lends it (<see cref="World.BedNodeFix"/>,
    /// Meitou, on by default); off, such a bed is lain in at its position marker, as the game does (docs/game/locks.md "Beds").
    /// </summary>
    public bool BorrowBedNodes { get; set; } = true;

    /// <summary>
    /// Raised (serially) by every <see cref="Imprison"/> once the captive is held and its sentence set: where a captive's bounty is claimed
    /// (economy.md 11.4).
    /// </summary>
    public event Action<World, Imprisonment>? Caged;

    /// <summary>
    /// How the latest holds changed, by character, until the held-state notice reads them (<see cref="TakeHeld"/>): the cause, who, and the tick.
    /// Not saved or hashed.
    /// </summary>
    readonly Dictionary<CharacterId, (HeldCause Cause, CharacterId By, long Tick)> _heldHow = [];

    /// <summary>
    /// The bed clip Task_GetOutOfBed plays backwards before leaving (<c>FUN_140345760</c> compares the bed's clip name with it, <b>Verified</b>).
    /// </summary>
    public const string GoToBedClip = "gotobed";

    /// <summary>
    /// How far round its lie spot one getting out of bed looks for floor (engine choice: a bunk on a deck leaves a hole of 16 or more round its use
    /// node).
    /// </summary>
    const float BedFloorReach = 40;

    /// <summary>
    /// The half size of the cube in which the hold clear looks for the navmesh under a cage's exit node (<c>FUN_140661f90</c> calls the snap
    /// <c>FUN_1403a2fa0</c> with 30.0 and the door filter, <b>Verified</b> by disassembly; docs/game/locks.md "Exit spot").
    /// </summary>
    const float ExitSnapReach = 30;

    /// <summary>
    /// The game hours an escaped slave (state 2) lies low before it is an ex-slave, as the status tooltip's Time remaining counts them
    /// (<c>DAT_1416adc00</c>, 12.0; docs/game/carry-loot.md "Escaped slaves lie low").
    /// </summary>
    const double EscapedSlaveHours = 12;

    /// <summary>
    /// The game hours an ex-slave (state 3) lies low before it is free, as the status tooltip's Time remaining counts them (<c>DAT_1416efde0</c>,
    /// 96.0).
    /// </summary>
    const double ExSlaveHours = 96;

    /// <summary>
    /// Approach a cage or pole on the floor used by the arrival check. Its origin can lie inside the obstacle or above a different floor.
    /// Keep the origin for a missing node or one outside the stationary use range.
    /// </summary>
    internal static Vector3 CageApproach(World world, int slot, Fixture cage)
    {
        var from = world.Characters.Next[slot].Position;
        var marker = world.Fixtures.FloorMarker(cage.Id, from, world.Walkability);
        return marker is { } at && InReach(cage, at, moving: false) ? at : cage.Position;
    }

    /// <summary>
    /// Whether a character is at a cage to use it (goal 108's <c>isAtLocation</c> for a building, <c>AI::isWithinChoppingRange</c>
    /// <c>FUN_14059c6d0</c>:114-122, docs/game/buildings-production.md "Work distance"): its flat distance to the cage's position is below the
    /// functionality's <c>use range</c>, doubled while it is not moving, and it stands on the cage's floor (<see cref="OnCageFloor"/>).
    /// </summary>
    public bool AtCage(Fixture cage, Vector3 character, bool moving, IWalkability walk) =>
        InReach(cage, character, moving) && OnCageFloor(cage, character, walk);

    /// <summary>
    /// The level half of <c>AI::isWithinChoppingRange</c> for a cage (<c>FUN_14059c6d0</c>, <b>Verified</b>: the same floor, or less than
    /// <see cref="WorkHeightOf"/> apart). Engine stand-in for the floor number: <paramref name="at"/> is within that height of the floor
    /// under the cage's use node nearest it (<see cref="FloorMarker"/>; its origin when no node has a floor), not of the cage's origin, which can
    /// stand 17 to 19 over that floor (rebirth's Storm House cages, <b>Observed</b>, #1383).
    /// </summary>
    public bool OnCageFloor(Fixture cage, Vector3 at, IWalkability walk)
    {
        float floor = FloorMarker(cage.Id, at, walk)?.Y ?? cage.Position.Y;
        return MathF.Abs(at.Y - floor) < WorkHeightOf(cage);
    }

    /// <summary>
    /// Whether a character is at a bed or a storage container to use it (<c>isAtLocation</c> for a building, <c>AI::isWithinChoppingRange</c>
    /// <c>FUN_14059c6d0</c>, <b>Verified</b>): within its reach (<see cref="InReach"/>) and less than <see cref="WorkHeightOf"/> above or below its
    /// origin.
    /// </summary>
    public static bool AtFixture(Fixture f, Vector3 character, bool moving) =>
        InReach(f, character, moving) && MathF.Abs(character.Y - f.Position.Y) < WorkHeightOf(f);

    /// <summary>
    /// The flat half of <c>AI::isWithinChoppingRange</c> for furniture: the flat distance to its position below its <c>use range</c>, doubled while
    /// the character is not moving.
    /// </summary>
    static bool InReach(Fixture f, Vector3 character, bool moving)
    {
        float reach = f.UseRange * (moving ? 1 : StillReachFactor);
        return Vector2.Distance(new(character.X, character.Z), new(f.Position.X, f.Position.Z)) < reach;
    }

    /// <summary>
    /// Whether it has room for one more (the original's "free" for a newcomer, UseableStuff slot 158 <c>FUN_1400f7bf0</c>): fewer than its
    /// <see cref="Fixture.Capacity"/> are held there (<see cref="Holds"/>). A cage, or a bed of <c>max operators</c> 1: nobody is in it.
    /// </summary>
    public static bool IsFree(CharacterTable table, Fixture f) => HeldCount(table, f) < f.Capacity;

    /// <summary>
    /// Whether <paramref name="id"/> may be in it (slot 158 <c>FUN_1400f7bf0</c>): it is held there already, or there is room
    /// (<see cref="IsFree"/>).
    /// </summary>
    public static bool IsFreeFor(CharacterTable table, Fixture f, CharacterId id) => Holds(table, f, id) || IsFree(table, f);

    /// <summary>
    /// How many of <see cref="Fixture.Occupants"/> are held there still (<see cref="Holds"/>).
    /// </summary>
    public static int HeldCount(CharacterTable table, Fixture f)
    {
        var occupants = f.Occupants;
        int n = 0;
        for (int i = 0; i < occupants.Count; i++)
            if (Holds(table, f, occupants[i])) n++;

        return n;
    }

    /// <summary>
    /// Whether the fixture and the character still name each other. Freezing an offline clan hides its prisoners from targeting,
    /// but a second arrest must not overwrite their cage's occupant.
    /// </summary>
    public static bool Holds(CharacterTable table, Fixture f, CharacterId id)
    {
        if (id.IsNone || !f.Occupants.Contains(id)) return false;

        bool present = f.Kind == FixtureKind.Cage ? table.TryResolveKept(id, out int slot) : table.TryResolveNext(id, out slot);
        return present && table.Cold(slot) is { InSomething: not HeldState.None } held && held.InWhat == f.Id;
    }

    /// <summary>
    /// The cage <paramref name="carrier"/> at <paramref name="at"/> puts a captive in (the original's finder <c>FUN_1408d0770</c>, economy.md 11.7,
    /// <b>Verified</b>): every free cage weighs clamp(1 - d^2 / 4608^2, 1e-5, 1), x100 when of the carrier's faction (any other must pass
    /// <see cref="CanUse"/> or is left out, except for a player character: <c>canIUseThisBuilding</c> belongs to the AI's Ownerships, engine
    /// reading), x100 when in <paramref name="home"/> (a building instance id), and x1e-5 for a law enforcer
    /// (<see cref="Crime.CrimeSystem.IsPoliceLike"/>) when the cage stands inside a building that is not open to the public (<see cref="IsPublic"/>);
    /// the highest wins, the first registered on a tie. <paramref name="skip"/> leaves out reserved cages, and <see cref="Reachable"/> the ones the
    /// carrier cannot get to. Null when none is free. With <paramref name="occupied"/> it is the chooser's other mode (the kill and eat goals' finder
    /// <c>FUN_1408d0d90</c> calls it with 0): the occupied cages, the same weights, no reach test.
    /// </summary>
    public Fixture? FindCage(World world, CharacterCold carrier, Vector3 at, string? home = null, Func<Fixture, bool>? skip = null,
            bool occupied = false) =>
        FindCageAmong(world, carrier, at, home, null, skip, occupied);

    /// <summary>
    /// <see cref="FindCage"/> over the carrier's <see cref="CageCandidates"/> when <paramref name="towns"/> is given, else over every cage.
    /// </summary>
    internal Fixture? FindCageAmong(World world, CharacterCold carrier, Vector3 at, string? home, PopulationData? towns,
        Func<Fixture, bool>? skip = null, bool occupied = false)
    {
        Fixture? best = null;
        float bestWeight = 0;
        int faction = carrier.Faction;
        bool police = false, policeKnown = false;
        var here = new Vector2(at.X, at.Z);
        (string? Building, bool Closed) doors = default;
        foreach (var f in CagesInReach(world, towns, carrier, at))
        {
            // An empty cage cannot supply a captive. Admits still checks a listed occupant for a stale hold.
            if (occupied && f.Occupant.IsNone) continue;

            bool own = faction >= 0 && f.Owner == faction;
            float w = CageWeight(here, f, own, home);

            // The weight only falls from here (the law enforcer's factor is below 1), so a cage that cannot beat the best is left out unasked.
            if (w <= bestWeight || towns is not null && carrier.IsUnreachable(f.Id, world.Tick)) continue;
            if (!Admits(world, carrier, f, occupied, skip, ref doors)) continue;

            if (IsInside(f) && !IsPublic(f.Building))
            {
                if (!policeKnown)
                    (police, policeKnown) = (world.SystemOf<CrimeSystem>()?.IsPoliceLike(world, carrier) == true, true);

                if (police) w *= NotPublicPolice;
            }

            if (w > bestWeight) (best, bestWeight) = (f, w);
        }

        return best;
    }

    /// <summary>
    /// Whether <see cref="FindCage"/> (a free cage, <paramref name="skip"/> as there) finds a cage: the first one that passes its tests answers, as the
    /// finder's best has a weight above 0 whatever it is.
    /// </summary>
    public bool AnyCage(World world, CharacterCold carrier, Func<Fixture, bool>? skip = null) => AnyCageAmong(world, carrier, default, null, skip);

    /// <summary>
    /// <see cref="AnyCage"/> over the carrier's <see cref="CageCandidates"/> when <paramref name="towns"/> is given, else over every cage.
    /// </summary>
    internal bool AnyCageAmong(World world, CharacterCold carrier, Vector3 at, PopulationData? towns, Func<Fixture, bool>? skip) =>
        AnyCageOf(world, carrier, CagesInReach(world, towns, carrier, at), towns is not null, skip);

    /// <summary>
    /// <see cref="AnyCage"/> over <paramref name="cages"/>, without those in the carrier's ignore map when <paramref name="ignores"/>.
    /// </summary>
    internal bool AnyCageOf(World world, CharacterCold carrier, IReadOnlyList<Fixture> cages, bool ignores, Func<Fixture, bool>? skip)
    {
        (string? Building, bool Closed) doors = default;
        foreach (var f in cages)
        {
            if (ignores && carrier.IsUnreachable(f.Id, world.Tick)) continue;
            if (Admits(world, carrier, f, occupied: false, skip, ref doors)) return true;
        }

        return false;
    }

    /// <summary>
    /// <see cref="FindCage"/>'s tests of a cage before its weight: free (or occupied, with <paramref name="occupied"/>), one the carrier can reach,
    /// not left out by <paramref name="skip"/>, and one of its own faction or one it may use (an AI ownership test: the player's characters may use
    /// any cage). <paramref name="doors"/> is the search's own note of the building it asked for last (<see cref="ClosedTo"/>): the cages of a
    /// building follow each other in the registry.
    /// </summary>
    bool Admits(World world, CharacterCold carrier, Fixture f, bool occupied, Func<Fixture, bool>? skip, ref (string? Building, bool Closed) doors)
    {
        int faction = carrier.Faction;
        if (IsFree(world.Characters, f) == occupied) return false;

        if (!occupied)
        {
            if (doors.Building != f.Building) doors = (f.Building, ClosedTo(world, f.Building, faction));
            if (doors.Closed || WalksFail(world, f, faction)) return false;
        }

        if (skip?.Invoke(f) == true) return false;

        return faction >= 0 && f.Owner == faction || carrier.IsPlayer || CanUse(world, carrier, f);
    }

    /// <summary>
    /// A cage's weight for <see cref="FindCage"/> before the law enforcer's factor: clamp(1 - d^2 / 4608^2, 1e-5, 1), x100 for the carrier's own
    /// faction, x100 in <paramref name="home"/>.
    /// </summary>
    static float CageWeight(Vector2 here, Fixture f, bool own, string? home)
    {
        float d2 = Vector2.DistanceSquared(here, new Vector2(f.Position.X, f.Position.Z));
        float w = Math.Clamp(1 - d2 / (CageSearchScale * CageSearchScale), 1e-5f, 1);
        if (own) w *= 100;
        if (home is not null && f.Building == home) w *= 100;

        return w;
    }

    /// <summary>
    /// Whether a carrier of <paramref name="faction"/> can get to a fixture (<b>engine choice</b>; the original's finder tests are not decoded): not
    /// when its building is shut (<see cref="IsShut"/>) and its doors are another faction's (an owner may unlock its own on the way), and not while a
    /// walk of that faction there is known to fail (<see cref="MarkUnreachable"/>: no path query may run inside a tick, so a failed walk stands in
    /// for one).
    /// </summary>
    public bool Reachable(World world, Fixture f, int faction) => !ClosedTo(world, f.Building, faction) && !WalksFail(world, f, faction);

    /// <summary>
    /// Whether <paramref name="building"/> is shut (<see cref="IsShut"/>) by doors that <paramref name="faction"/> neither owns nor may pass
    /// (<see cref="Player.PlayerRoster.EntersLocked"/>).
    /// </summary>
    bool ClosedTo(World world, string building, int faction) =>
        IsShut(building) && DoorOwner(building) != faction && !world.Players.EntersLocked(world, building, faction);

    /// <summary>
    /// Whether a walk of <paramref name="faction"/> to the fixture is known to fail now (<see cref="MarkUnreachable"/>).
    /// </summary>
    bool WalksFail(World world, Fixture f, int faction) =>
        _unreachable.Count > 0 && _unreachable.TryGetValue((f.Id, faction), out double until) && until > world.GameHours;

    /// <summary>
    /// Walks of <paramref name="faction"/> to the fixture keep failing: <see cref="Reachable"/> is false for <paramref name="hours"/> game hours
    /// (engine choice). Serial phases only.
    /// </summary>
    public void MarkUnreachable(World world, Fixture f, int faction, double hours = 24)
    {
        List<(string, int)>? expired = null;
        foreach (var (key, until) in _unreachable)
            if (until <= world.GameHours) (expired ??= []).Add(key);
        if (expired is not null)
            foreach (var key in expired) _unreachable.Remove(key);
        _unreachable[(f.Id, faction)] = world.GameHours + hours;
    }

    /// <summary>
    /// The bed within <paramref name="range"/> of <paramref name="at"/>, taken or not (where a sleeper lies: an AI asleep at its home's bed spot is
    /// not held in it).
    /// </summary>
    public Fixture? BedAt(Vector3 at, float range)
    {
        var byCell = BedsByCell();
        if (byCell.Count == 0) return null;

        Fixture? best = null;
        float bestD = range * range;
        int bestOrder = -1;
        float pad = range + 1e-3f;
        int x0 = BedCellOf(at.X - pad), x1 = BedCellOf(at.X + pad);
        int z0 = BedCellOf(at.Z - pad), z1 = BedCellOf(at.Z + pad);
        for (int cx = x0; cx <= x1; cx++)
        {
            for (int cz = z0; cz <= z1; cz++)
            {
                if (!byCell.TryGetValue(CellKey(cx, cz), out var list)) continue;

                for (int i = 0; i < list.Count; i++)
                {
                    var (f, order) = list[i];
                    float d2 = Vector3.DistanceSquared(at, f.Position);
                    if (d2 < bestD || (d2 == bestD && order > bestOrder))
                        (best, bestD, bestOrder) = (f, d2, order);
                }
            }
        }

        return best;
    }

    /// <summary>
    /// The bed search of a player-faction character (the original's <c>FUN_1408cfe00</c>, docs/game/locks.md "Beds", <b>Observed</b>): the bed it
    /// lies in; else among the complete BF_BED (6; a skeleton bed is not searched) beds that are free for it (<see cref="IsFree"/>) and
    /// <see cref="Reachable"/> (standing in for the original's give-up list), a bed of its own faction weighs 0.5, one of a faction that counts it as
    /// an ally (<paramref name="relations"/>, ally(bed's faction, character's)) 0.01, any other none; x3 when the bed needs more than one
    /// construction material, x2 indoors, x4 inside town walls (<see cref="InsideWallsBedFactor"/>). The heaviest wins, the first registered on a
    /// tie. The candidates are the beds within <see cref="BedSearchRange"/> (engine, for the town); <paramref name="skip"/> leaves out beds others
    /// are on their way to, and no filter is asked about them; <paramref name="refuse"/> names beds a rule of the caller refuses, which a bed filter
    /// (<see cref="IBedFilter"/>) may admit as any bed the search refuses. Null when none.
    /// </summary>
    public Fixture? FindBed(World world, int slot, FactionRelations? relations, Func<Fixture, bool>? skip = null,
        Func<Fixture, bool>? refuse = null) =>
        FindBedFor(world, slot, slot, relations, skip, refuse);

    /// <summary>
    /// <see cref="FindBed(World, int, FactionRelations?, Func{Fixture, bool}?, Func{Fixture, bool}?)"/> evaluating registered bed-node eligibility
    /// (<see cref="CanUseBed"/>) for <paramref name="sleeperSlot"/>. With the repair bed fix a carrier tries repair beds first for a robot.
    /// </summary>
    internal Fixture? FindBedFor(World world, int slot, int sleeperSlot, FactionRelations? relations, Func<Fixture, bool>? skip = null,
        Func<Fixture, bool>? refuse = null)
    {
        var table = world.Characters;
        if (table.Cold(slot) is not { } c) return null;
        if (c is { InSomething: HeldState.Bed, InWhat: { } inBed } && Find(inBed) is { } own) return own;

        Fixture? Search(int function) => c.IsPlayer
            ? FindPlayerBed(world, slot, sleeperSlot, c, function, relations, skip, refuse)
            : FindBedNpc(world, slot, sleeperSlot, c, function, skip, refuse);

        if (slot != sleeperSlot && world.RepairBedsFix && table.Cold(sleeperSlot)?.Race is { IsRobot: true })
        {
            if (Search(TownBuildings.SkeletonBedFunction) is { } repair) return repair;
        }

        return Search(TownBuildings.BedFunction);
    }

    /// <summary>
    /// Rank usable player beds of the requested function, keeping the first bed on a tie.
    /// </summary>
    Fixture? FindPlayerBed(World world, int slot, int sleeperSlot, CharacterCold c, int function, FactionRelations? relations,
        Func<Fixture, bool>? skip, Func<Fixture, bool>? refuse)
    {
        var byCell = BedsByCell();
        if (byCell.Count == 0) return null;

        var table = world.Characters;
        var at = table.Next[slot].Position;
        var at2 = new Vector2(at.X, at.Z);
        Fixture? best = null;
        float bestWeight = 0, r2 = BedSearchRange * BedSearchRange;
        int bestOrder = int.MaxValue;
        var regions = world.SystemOf<LockSystem>()?.Regions;
        bool filtered = world.BedFilters.Active;
        float pad = BedSearchRange + 1e-3f;
        int x0 = BedCellOf(at.X - pad), x1 = BedCellOf(at.X + pad);
        int z0 = BedCellOf(at.Z - pad), z1 = BedCellOf(at.Z + pad);
        for (int cx = x0; cx <= x1; cx++)
        {
            for (int cz = z0; cz <= z1; cz++)
            {
                if (!byCell.TryGetValue(CellKey(cx, cz), out var list)) continue;

                for (int i = 0; i < list.Count; i++)
                {
                    var (f, order) = list[i];
                    if (f.Bed.Function != function || f.Owner < 0) continue;

                    float weight = PlayerBedWeight(world, c, f, relations);
                    if (weight <= 0 && !filtered || Vector2.DistanceSquared(at2, new Vector2(f.Position.X, f.Position.Z)) > r2)
                        continue;

                    if (!IsFree(table, f) || !CanUseBed(world, sleeperSlot, f) || !Reachable(world, f, c.Faction) || skip?.Invoke(f) == true) continue;
                    if (refuse?.Invoke(f) == true) weight = 0;
                    if (filtered) weight = AdmittedWeight(world, slot, f, weight);
                    if (weight <= 0) continue;
                    if (f.Bed.Materials > 1) weight *= 3;
                    if (f.Indoors) weight *= 2;
                    if (regions?.CodeAt(f.Position) is > 0) weight *= InsideWallsBedFactor;
                    if (weight > bestWeight || (weight == bestWeight && order < bestOrder))
                        (best, bestWeight, bestOrder) = (f, weight, order);
                }
            }
        }

        return best;
    }

    /// <summary>
    /// Base selection weight of bed <paramref name="bed"/> for player character <paramref name="actor"/>: active inn rentals grant access only
    /// to their tenant; player-built beds follow <see cref="Construction.BuildSite.UseAccess"/> via <see cref="Player.PlayerRoster.MayUseSite"/>;
    /// other beds keep the original owner/ally weighting.
    /// </summary>
    static float PlayerBedWeight(World world, CharacterCold actor, Fixture bed, FactionRelations? relations)
    {
        if (world.Players.InnRentals.TenantOfSite(bed.Building) is >= 0 and var tenant)
            return tenant == actor.Faction ? 0.5f : 0;

        if (bed.Site < 0 && world.Buildings.Find(bed.Building) is { } site)
        {
            if (site.Owner == actor.Faction) return 0.5f;

            // A bed that charges the actor is taken by order only, so no search spends its faction's money.
            if (world.Players.InnRentals.VisitorRent(world, site, actor.Faction) > 0) return 0;

            return world.Players.MayUseSite(actor.Faction, site) ? 0.01f : 0;
        }

        if (bed.Owner == actor.Faction) return 0.5f;

        return relations is not null && relations.Knows(bed.Owner) && relations.Knows(actor.Faction)
            && relations.IsAlly(bed.Owner, actor.Faction) ? 0.01f : 0;
    }

    /// <summary>
    /// <see cref="FindBed(World, int, FactionRelations?, Func{Fixture, bool}?, Func{Fixture, bool}?)"/> without a caller's rule: the signature
    /// code mods built before it took one call.
    /// </summary>
    public Fixture? FindBed(World world, int slot, FactionRelations? relations, Func<Fixture, bool>? skip) =>
        FindBed(world, slot, relations, skip, null);

    /// <summary>
    /// A player-side bed's base weight after the bed filters (<see cref="IBedFilter"/>): <paramref name="weight"/> when they keep the game's verdict,
    /// 0 when they refuse it, and an ally's 0.01 for a bed the game refused (weight 0) that they admit.
    /// </summary>
    static float AdmittedWeight(World world, int slot, Fixture f, float weight)
    {
        if (!world.BedFilters.Pass(world, slot, f, weight > 0)) return 0;

        return weight > 0 ? weight : 0.01f;
    }

    /// <summary>
    /// <see cref="FindBed"/> for a carrier: a character that is not the player's and whose squad has no town takes only beds of its own faction or
    /// an ally's within <see cref="BedSearchRange"/> (<see cref="OutOfTownlessReach"/>, the limit of the AI's sleep search,
    /// <c>AiSystem.SpareBed</c>), and never one of the player's (engine choice: a roaming squad does not fill the player's beds with its wounded);
    /// both are the search's refusals, which a bed filter (<see cref="IBedFilter"/>) may admit. Any other character searches as
    /// <see cref="FindBed"/> does (within the 3x3 zones around it, restricted to its current status town when set).
    /// </summary>
    public Fixture? FindBedInReach(World world, int slot, FactionRelations relations, Func<Fixture, bool>? skip = null) =>
        FindBedInReachFor(world, slot, slot, relations, skip);

    /// <summary>
    /// <see cref="FindBedInReach(World, int, FactionRelations, Func{Fixture, bool}?)"/> checking registered bed-node eligibility for
    /// <paramref name="sleeperSlot"/> (the carried or rescued body). For any NPC carrier, refuses human-owned beds when the sleeper does not belong
    /// to that human faction (or whenever the carrier's squad has no town) and beds rented by another faction; a townless squad also keeps its
    /// <see cref="OutOfTownlessReach"/> limit.
    /// </summary>
    internal Fixture? FindBedInReachFor(World world, int slot, int sleeperSlot, FactionRelations relations, Func<Fixture, bool>? skip = null)
    {
        if (world.Characters.Cold(slot) is not { } c || c.IsPlayer)
            return FindBedFor(world, slot, sleeperSlot, relations, skip);

        int sleeperFaction = world.Characters.Cold(sleeperSlot)?.Faction ?? c.Faction;
        bool townless = world.Squads.Find(c.SquadId) is { Town: < 0 };
        var p = world.Characters.Next[slot].Position;
        var at = new Vector2(p.X, p.Z);
        return FindBedFor(world, slot, sleeperSlot, relations, skip,
            f => RefuseNpcBed(world, c, sleeperFaction, townless, at, relations, f));
    }

    /// <summary>
    /// Whether an NPC carrier in <paramref name="c"/> refuses bed <paramref name="f"/> for a sleeper of <paramref name="sleeperFaction"/>: a
    /// human-owned bed when the carrier's squad has no town or the sleeper does not belong to that human faction (preventing hired or allied NPCs
    /// from laying third-party NPCs into the player's beds), a bed rented by another faction, or an out-of-reach bed for a townless squad.
    /// </summary>
    static bool RefuseNpcBed(World world, CharacterCold c, int sleeperFaction, bool townless, Vector2 at, FactionRelations relations, Fixture f)
    {
        if (world.Players.IsHuman(f.Owner) && (townless || sleeperFaction != f.Owner)) return true;

        int tenant = world.Players.InnRentals.TenantOfSite(f.Building);
        if (tenant >= 0 && tenant != sleeperFaction) return true;

        return townless && OutOfTownlessReach(at, c.Faction, relations, f);
    }

    /// <summary>
    /// Whether a squad with no town leaves bed <paramref name="f"/> out of its bed search: farther than <see cref="BedSearchRange"/> from
    /// <paramref name="at"/>, or of a faction that is neither <paramref name="faction"/> nor its ally. It stands in for the original's last step, the
    /// allied BF_BED buildings in the zones around the character (engine choice for the range).
    /// </summary>
    public static bool OutOfTownlessReach(Vector2 at, int faction, FactionRelations relations, Fixture f) =>
        Vector2.DistanceSquared(at, new Vector2(f.Position.X, f.Position.Z)) > BedSearchRange * BedSearchRange
        || f.Owner != faction
            && !(f.Owner >= 0 && relations.Knows(f.Owner) && relations.Knows(faction) && relations.IsAlly(f.Owner, faction));

    /// <summary>
    /// The bed search of a character that is not the player's (the other half of <c>FUN_1408cfe00</c>, docs/game/locks.md "Beds", <b>Verified</b>):
    /// the first free bed (the give-up list stands in as <see cref="Reachable"/>) of its squad's home building; with none there, the original calls
    /// <c>FUN_1409fc450</c> across the 3 x 3 zone cells around the character, passing the character's current status town (<c>+0x88</c>) so
    /// <c>FUN_1409fb880</c> keeps only buildings of that town when it is set (every building in those 3 x 3 zones when it is not). Meitou has no
    /// designated-building steps and takes the nearest free bed among those 3 x 3 zone candidates, with no cost test (engine choices). The finders
    /// pass only an ally's building (<c>FUN_1408ca5d0</c>, <b>Verified</b>): the character's faction's or one
    /// <see cref="CanUse(World, CharacterCold, Fixture)"/> accepts, so a homeless vagrant takes a bar's bed and never one in a private house, where
    /// the residents would call it a trespasser (#618), and a hired mercenary guarding a player outpost never walks across the map back to the town
    /// it was hired in (#3251). With a bed filter registered (<see cref="IBedFilter"/>, engine API) a free, reachable bed within
    /// <see cref="BedSearchRange"/> that these rules or <paramref name="refuse"/> refuse is asked too and, admitted, is a candidate as the nearby
    /// beds are (the nearest wins, after the home's).
    /// </summary>
    Fixture? FindBedNpc(World world, int slot, int sleeperSlot, CharacterCold c, int function,
        Func<Fixture, bool>? skip, Func<Fixture, bool>? refuse)
    {
        var table = world.Characters;
        var squad = world.Squads.Find(c.SquadId);
        var at = table.Next[slot].Position;
        bool Usable(Fixture f) => f.Kind == FixtureKind.Bed && f.Bed.Function == function && IsFree(table, f)
                && CanUseBed(world, sleeperSlot, f) && Reachable(world, f, c.Faction) && skip?.Invoke(f) != true;
        if (squad?.HomeBuilding is { } home && WorldLayout.WithinOneZone(at.X, at.Z, home.Position.X, home.Position.Z))
        {
            foreach (var f in OfBuilding(home.Key))
                if (Usable(f) && world.BedFilters.Pass(world, slot, f, refuse?.Invoke(f) != true)) return f;
        }

        var byZone = BedsByZone();
        if (byZone.Count == 0) return null;

        var data = UsableData(world);
        var statusTown = data is not null ? AiSystem.HeldStatusTown(data, world, c, at) : CampaignTown.None;
        var zone = WorldLayout.ZoneOf(at.X, at.Z);

        Fixture? best = null;
        float bestD = float.MaxValue, r2 = BedSearchRange * BedSearchRange;
        bool filtered = world.BedFilters.Active;
        var at2 = new Vector2(at.X, at.Z);
        for (int dx = -1; dx <= 1; dx++)
        {
            for (int dz = -1; dz <= 1; dz++)
            {
                if (!byZone.TryGetValue(new ZoneCoordinate(zone.X + dx, zone.Y + dz), out var list)) continue;

                for (int i = 0; i < list.Count; i++)
                {
                    var f = list[i];
                    if (!Usable(f)) continue;

                    float d = Vector2.DistanceSquared(at2, new Vector2(f.Position.X, f.Position.Z));
                    bool taken = TakenByNpc(world, c, data, statusTown, f) && refuse?.Invoke(f) != true;
                    if (!taken && (!filtered || d > r2)) continue;
                    if (!world.BedFilters.Pass(world, slot, f, taken)) continue;
                    if (d < bestD) (best, bestD) = (f, d);
                }
            }
        }

        return best;
    }

    /// <summary>
    /// Whether the NPC bed search takes <paramref name="f"/> by its own rules (<c>FUN_1409fb880</c> and <c>FUN_1408ca5d0</c>): in the character's
    /// current status town when it stands in one (a placed town, player outpost or nest), of no faction or one
    /// <see cref="CanUse(World, CharacterCold, Fixture)"/> accepts.
    /// </summary>
    bool TakenByNpc(World world, CharacterCold c, PopulationData? data, CampaignTown statusTown, Fixture f) =>
        (statusTown.IsNone || TownOfFixture(world, f, data) == statusTown) && (f.Owner < 0 || CanUse(world, c, f));

    /// <summary>
    /// The sentence in game hours a bounty earns (economy.md 11.5, <b>Observed</b>): trunc(bounty x 0.02 x <c>prison time</c>), 999999 above 25000.
    /// </summary>
    public static float SentenceHours(int bounty, float prisonTime) =>
        bounty > LifeBounty ? LifeSentence : (float)Math.Truncate(bounty * 0.02 * prisonTime);

    /// <summary>
    /// The sentence is served (start + length not after <paramref name="nowHours"/>; one without a sentence always is).
    /// </summary>
    public static bool SentenceServed(CharacterCold c, double nowHours) => !c.Kidnapped && c.SlaveState == 0
            && (c.SentenceLength <= 0 || c.SentenceStart + c.SentenceLength <= nowHours);

    /// <summary>
    /// Puts a character in a free cage (the original's put-in, locks.md "Cages and beds"): imprisoned state, held at the cage's position and
    /// facing, orders and path dropped, the cage locked. A captive with a bounty for the cage owner's faction gets a sentence from now
    /// (<see cref="SentenceHours"/>); one without keeps the sentence it had (economy.md 11.5). The caller lets go of a carried captive first and
    /// names it as <paramref name="carrier"/> (None: put in by the system). False when the cage is taken or the character is held, carried or
    /// carrying. Every caging is kept for its tick (<see cref="CagingsOf"/>) and raised as <see cref="Caged"/>: the hook of the bounty claim. A
    /// character getting in by itself goes through <see cref="GetIn"/>.
    /// </summary>
    public bool Imprison(World world, CharacterId prisoner, Fixture cage, float prisonTime = 1, CharacterId? carrier = null) =>
        Imprison(world, prisoner, cage, prisonTime, carrier, splitSquad: true, putIn: true);

    /// <summary>
    /// A character getting into a free cage by itself (Task_UseCage 107, <c>FUN_140358040</c>, economy.md 11.5, <b>Verified</b>): imprisoned as
    /// <see cref="Imprison(World, CharacterId, Fixture, float, CharacterId?)"/>, but its sentence is left as it was. A running sentence keeps its
    /// deadline (the time spent out of a cage counts), so leaving one cage for another never starts it again.
    /// </summary>
    internal bool GetIn(World world, CharacterId prisoner, Fixture cage) =>
        Imprison(world, prisoner, cage, prisonTime: 1, carrier: null, splitSquad: true, putIn: false);

    /// <summary>
    /// Sets the initial fixture of a town template's pre-existing prisoners and slaves, who spawn as a captive squad.
    /// </summary>
    internal bool ImprisonAtSpawn(World world, CharacterId prisoner, Fixture cage) =>
        Imprison(world, prisoner, cage, prisonTime: 1, carrier: null, splitSquad: false, putIn: true);

    /// <summary>
    /// Claims the cage and applies the prisoner's held state, then separates a newly captured squad member when requested. Only a put-in
    /// (<paramref name="putIn"/>) sets a sentence.
    /// </summary>
    bool Imprison(World world, CharacterId prisoner, Fixture cage, float prisonTime, CharacterId? carrier, bool splitSquad, bool putIn)
    {
        var table = world.Characters;
        if (cage.Kind != FixtureKind.Cage || !IsFree(table, cage) || !table.TryResolveNext(prisoner, out int s))
            return false;

        var c = table.Cold(s)!;
        if (c.InSomething != HeldState.None || !c.CarriedBy.IsNone || !c.Carrying.IsNone) return false;

        // the task and a fight end through their handlers: a caged character works no machine, site or bed
        TaskStart.End(world, s, TaskEnd.Stopped);
        c.InSomething = HeldState.Imprisoned;
        c.InWhat = cage.Id;
        c.CageClips = cage.Clips;
        c.Escaped = false;
        cage.Occupant = prisoner;
        if (cage.Lock is { } l && (!cage.Rack || cage.WantsLock))
        {
            l.Locked = true;
            l.PickTime = 0;
            l.NextRoll = LockState.FirstRoll;
        }

        Hold(table, s, c, cage.Position, cage.Yaw);
        if (splitSquad) world.SystemOf<PopulationSystem>()?.SplitOnImprisonment(world, c);
        if (putIn) SetSentence(world, c, cage, prisonTime);

        // FUN_140330600 assigns the cage's owner handle as well as slave state 1. The resident squad stands in for that handle here.
        int master = CageMaster(world, cage);
        if (TakesSlave(c, cage, master)) Enslave(world, c, cage.Owner, master);

        NoteCaging(world, prisoner, cage, carrier);
        return true;
    }

    /// <summary>
    /// Whether caging <paramref name="c"/> makes it the cage owner's slave (<c>FUN_140330600</c>, <b>Verified</b>, docs/game/locks.md "Cages and
    /// beds"): it has an owner already, the cage's building has residents (<paramref name="master"/>, <see cref="CageMaster"/>: the original's
    /// <c>residents</c> hand must name a character or squad that resolves) and that building (<c>+0xc4</c>) is no police station. A slaver's captive
    /// or an ex-slave jailed there keeps its owner and state, and so does one in a cage no squad lives at: a fog nest's Prisoner Pole (#2097).
    /// </summary>
    bool TakesSlave(CharacterCold c, Fixture cage, int master) =>
        c.SlaveOwner >= 0 && cage.Owner >= 0 && master >= 0 && RecordOf(cage.Building)?.Designation != PoliceDesignation;

    /// <summary>
    /// A put-in captive's sentence from the captor faction's booked bounty. Without one the sentence it had stays: the original's put-in
    /// (<c>FUN_140358670</c>) calls the setter <c>FUN_140854950</c> only for a bounty above 0 (economy.md 11.5, <b>Verified</b>).
    /// </summary>
    static void SetSentence(World world, CharacterCold c, Fixture cage, float prisonTime)
    {
        if (world.SystemOf<CrimeSystem>() is { } law && c.Bounties?.BookedFor(law.Factions.Relations, cage.Owner) is { Amount: > 0 } entry)
        {
            c.SentenceStart = world.GameHours;
            c.SentenceLength = SentenceHours(entry.Amount, prisonTime);
        }
    }

    /// <summary>
    /// Records a caging for the rest of this tick and notifies the captive and crime systems.
    /// </summary>
    void NoteCaging(World world, CharacterId prisoner, Fixture cage, CharacterId? carrier)
    {
        if (_cagingsTick != world.Tick)
        {
            _cagings.Clear();
            _cagingsTick = world.Tick;
        }

        var caging = new Imprisonment(world.Tick, carrier ?? CharacterId.None, prisoner, cage);
        _cagings.Add(caging);
        Caged?.Invoke(world, caging);
    }

    /// <summary>
    /// The squad that owns the slaves of a cage's building: its resident squad (<see cref="CrimeSystem.ResidentSquad"/>, the residents hand
    /// <c>FUN_140330600</c> gives the slave to, <b>Verified</b>), not a housemate (#4930: Rebirth's Cage Guards, not the workmaster living with
    /// them, whose own list stays short enough to gather more slaves from the cages); else any squad of its owner living there; -1 without one
    /// (caging then changes no owner, <see cref="TakesSlave"/>).
    /// </summary>
    static int CageMaster(World world, Fixture cage)
    {
        if (cage.Building is { } building && CrimeSystem.ResidentSquad(world, building) is { } resident && resident.Faction == cage.Owner)
            return resident.Id;

        foreach (var squad in world.Squads.All)
        {
            if (squad.Faction == cage.Owner && (squad.Ai?.OwnHome ?? squad.HomeBuilding)?.Key == cage.Building)
                return squad.Id;
        }

        return -1;
    }

    /// <summary>
    /// The cagings of tick <paramref name="tick"/> (only the latest tick's are kept: a system placed after the caging one reads them in the same
    /// tick, as <see cref="CrimeSystem.BookingsOf"/>).
    /// </summary>
    public IReadOnlyList<Imprisonment> CagingsOf(long tick) => _cagingsTick == tick ? _cagings : [];

    /// <summary>
    /// The occupant of an unlocked cage, or of a locked one of the lifter's faction (which unlocks it), is lifted out by the character in
    /// <paramref name="lifter"/> (locks.md "Cages and beds", <c>FUN_14034fbe0</c>, <b>Observed</b>): it is no longer held (the carry link is the
    /// caller's). Lifted by a player's character out of a real faction's cage other than its own, the lifter gets a pending code 7 against the cage
    /// owner and the freed one a pending Escaping Prison and the escaped flag (<b>Verified</b>). False when it is not imprisoned or another
    /// faction's cage's lock keeps it in (<see cref="LocksIn"/>). <paramref name="stepOut"/>: no one carries it (a gatherer's take-out), so it steps
    /// out of the cage (<see cref="StepOut"/>), as every hold clear but the shoulder lift puts it (<c>FUN_140330600</c> -> <c>FUN_140661f90</c>).
    /// </summary>
    public bool LiftOut(World world, CharacterId prisoner, int lifter, CrimeSystem? crimes = null, bool stepOut = false)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(prisoner, out int s) || table.Cold(s) is not { IsImprisoned: true } c || table.Cold(lifter) is not { } lc)
            return false;

        var cage = c.InWhat is { } id ? Find(id) : null;
        bool ownCage = cage is not null && OwnedBy(cage, lc.Faction);
        if (cage is not null && !ownCage && LocksIn(world, cage, c)) return false;

        // Out of the lifter's own locked cage: the lock opens, as on Set Free (the release unlocks the own cage too).
        if (ownCage && cage!.Lock is { EffectivelyLocked: true } ownLock)
        {
            ownLock.Locked = false;
            world.EmitSound(SoundKind.Unlocked, lifter, table.Next[lifter].Position);
        }

        // A not-real owner's cage (a fogman's pole) makes no escapee and no crime, nor does a lifter no player plays (#4655).
        bool foreign = cage is { Owner: >= 0 } && cage.Owner != lc.Faction && !VoluntaryRack(cage) && world.Players.IsPlayed(lc.Faction)
            && crimes?.Factions.NotReal(cage.Owner) != true;
        if (foreign && crimes is not null)
        {
            crimes.SetPending(world, lifter, CrimeCode.Terrorism, cage!.Owner, prisoner, CrimeSystem.MinTimer);
            crimes.SetPending(world, s, CrimeCode.EscapingPrison, cage.Owner, CharacterId.None, CrimeSystem.MinTimer);
        }

        if (cage is not null && cage.Occupant == prisoner) cage.Occupant = CharacterId.None;
        bool kidnapped = c.Kidnapped;   // a kidnap victim lifted out is no escapee (the lifter's crime stays)
        if (stepOut && cage is not null) StepOut(world, s, cage);   // the cage's middle is a pocket no path leaves
        Clear(c);
        NoteHeld(world, prisoner, HeldCause.Lifted, table.IdOf(lifter));
        c.Escaped = foreign && !kidnapped;
        return true;
    }

    /// <summary>
    /// Keeps every caged character at its cage's position and facing (the original's character update <c>FUN_1405cf130</c> sets both from the
    /// building every frame while the character is held in one, docs/game/locks.md "Facing in a cage"): a prisoner that came from a save or a spawn,
    /// or turned by anything else, faces the cage's local +Z (its door side) again. Only the place is written (the original touches no path or order
    /// there, <b>Verified</b>); the sleepers are held the same way (<see cref="HoldSleepers"/>). Serial phases only.
    /// </summary>
    public void HoldCaged(World world)
    {
        BindReturned(world);
        var table = world.Characters;
        foreach (var f in Cages)
        {
            if (IsFree(table, f) || !table.TryResolveNext(f.Occupant, out int s) || table.Cold(s) is not { InSomething: HeldState.Imprisoned } c
                    || c.InWhat != f.Id)
                continue;

            ref var n = ref table.Next[s];
            if (n.Position == f.Position && n.Yaw == f.Yaw) continue;
            (byte task, var time) = (n.Task, n.TaskTime);
            table.Place(s, f.Position, f.Yaw);
            (n.Task, n.TaskTime) = (task, time);   // Place stands it: the task is kept, only the place is written
        }

        HoldSleepers(world);
    }

    /// <summary>
    /// Re-places every sleeper at the bed's use node nearest where it is now, each update (<c>FUN_1405cf130</c> mode 1: the bed's position and
    /// direction markers are asked with the character's current position, <c>FUN_14054b850</c>, and written to it, <b>Verified</b>): a sleeper moved
    /// off its node by anything else lies on the nearest one again. A server takes the beds in turns (<see cref="ServerBedTurns"/>).
    /// </summary>
    void HoldSleepers(World world)
    {
        var beds = _bedList ??= [.. _all.Where(x => x.Kind == FixtureKind.Bed)];
        int turns = world.Settings.Server is null ? 1 : ServerBedTurns;
        for (int b = (int)(world.Tick % turns); b < beds.Count; b += turns)
        {
            // By index: a foreach over the read-only list would allocate an enumerator per bed each tick.
            var f = beds[b];
            var sleepers = f.Occupants;
            for (int i = 0; i < sleepers.Count; i++)
                HoldSleeper(world, f, sleepers[i]);
        }
    }

    /// <summary>
    /// Re-places one sleeper of <paramref name="f"/> (see <see cref="HoldSleepers"/>); a stale entry is passed over.
    /// </summary>
    static void HoldSleeper(World world, Fixture f, CharacterId sleeper)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(sleeper, out int s) || table.Cold(s) is not { InSomething: HeldState.Bed } c || c.InWhat != f.Id)
            return;

        c.BedUsedHours = world.GameHours;   // Task_UseBed's update stamps the status clock (+0xc0)
        ref var n = ref table.Next[s];
        Vector3 at;
        float yaw;
        if (world.Furniture.UseOf(f.RecordId) is not null)
        {
            if (BedSpot(world, s, f, claim: true) is not { } spot) return;
            (at, yaw) = (spot.At, spot.Yaw);
            c.OperateClip = BedClip(world, s, f, spot.Node);
            c.OperateClipStart ??= world.Furniture.SleepClock(world, f, sleeper);
        }
        else
        {
            (at, yaw) = LieSpot(f, n.Position, world.GameHours, world.Fixtures.BorrowBedNodes);
        }

        if (n.Position == at && n.Yaw == yaw) return;
        (byte task, var time) = (n.Task, n.TaskTime);
        table.Place(s, at, yaw);
        (n.Task, n.TaskTime) = (task, time);   // Place stands it; a sleeper stays asleep
    }

    /// <summary>
    /// Places a character leaving <paramref name="cage"/> at the jail exit on a lawful release from a locked jail, otherwise at the cage's
    /// <see cref="ExitSpot"/>. Both snap to the navmesh and keep its facing. With neither landing it stays where it is. Stand it through the start
    /// path as <see cref="Hold"/> does (a cage keeps whatever task its occupant came in or was loaded with, <see cref="HoldCaged"/>).
    /// </summary>
    static void StepOut(World world, int slot, Fixture cage, bool lawfulRelease = false)
    {
        var table = world.Characters;
        var leaving = table.Cold(slot);
        var landing = lawfulRelease ? JailExit(world, cage, leaving) : null;

        if (landing is null && ExitSpot(cage) is { } node) landing = StandOutSpot(world.Walkability, node, leaving);
        if (landing is not { } at) return;

        table.Place(slot, at, table.Next[slot].Yaw);
        TaskStart.Step(table, slot, CharacterTask.Idle);   // the teleport stands it
    }

    /// <summary>
    /// The Meitou release point for a player in a locked jail. Use the same exterior point as a move kept outside the building.
    /// Leave the doors and the residents' lock flag alone. No door geometry or no walkable landing means the usual cage exit.
    /// </summary>
    static Vector3? JailExit(World world, Fixture cage, CharacterCold? leaving)
    {
        if (leaving is not { IsPlayer: true, SlaveState: 0 } || world.Players.IsPlayed(cage.Owner)) return null;
        if (world.SystemOf<ArrestSystem>() is not { ReleaseOutsideFix: true }) return null;

        // Residents can still report trespass after a stranger has picked the door. A locked door can also block exit without the house flag.
        if (!world.Fixtures.IsShut(cage.Building) && world.SystemOf<LockSystem>()?.IsHouseLocked(world, cage.Building) != true) return null;
        if (LockSystem.FirstDoor(world, cage.Building) is not { } door || DoorPoints.PastFirstDoor(world, door) is not { } point) return null;

        return StandOutSpot(world.Walkability, point, leaving);
    }

    /// <summary>
    /// Where one leaving a cage by its exit node <paramref name="node"/> stands (the hold clear <c>FUN_140661f90</c>, <b>Verified</b> by disassembly):
    /// the node snapped onto the navmesh within <see cref="ExitSnapReach"/>, kept its own radius clear of the mesh's edge
    /// (<see cref="Construction.RefitSnap"/>, the extent is its nav agent's radius); null when no face lies that near, where the original leaves it
    /// at the cage. A node behind a cage that faces a wall lies outside the building (the Squin jail's turned cage, #2935): the snap brings it back
    /// onto the cage's floor. Where the walkability knows no faces, the node itself.
    /// </summary>
    static Vector3? StandOutSpot(IWalkability walk, Vector3 node, CharacterCold? leaving)
    {
        float radius = Combat.CombatSteering.Radius(leaving);

        return Construction.RefitSnap.TrySnap(walk, node, ExitSnapReach, radius, out var snapped) ? snapped : node;
    }

    /// <summary>
    /// Puts a character into its fixture: placed there, standing, its path dropped. Its queued orders stay (the cage or bed entry
    /// <c>FUN_140330600</c> wipes no queue, docs/game/ai-tasks.md "What clears the queue").
    /// </summary>
    static void Hold(CharacterTable table, int slot, CharacterCold c, Vector3 at, float yaw)
    {
        table.Place(slot, at, yaw);
        TaskStart.Step(table, slot, CharacterTask.Idle);   // the teleport stands it
        c.Path = [];
    }

    /// <summary>
    /// Frees a prisoner (Task_ReleasePrisoner, economy.md 11.5, <b>Observed</b>): the cage is unlocked (unless its lock let this prisoner out by
    /// the server's offline rule, <see cref="LocksIn"/>) and emptied, the state cleared (not the sentence, economy.md 11.5, nor the slave state: a
    /// slave released by a faction other than the player's becomes that faction's slave); when the releaser's faction books bounties its entry and
    /// the jail's (the cage owner's) are erased. A <paramref name="jailer"/> release (Task_ReleasePrisoner and the engine's stand-ins for it) of a
    /// player-faction prisoner that is no slave posts "{1} has been released from prison." (<c>FUN_1403570a0</c>, slave test <c>FUN_1405c8aa0</c>,
    /// <b>Verified</b>); bail, trade, recruiting and liberators post nothing. The prisoner steps out of the cage (<see cref="StepOut"/>).
    /// False when the character is not imprisoned.
    /// </summary>
    public bool Release(World world, CharacterId prisoner, int releaserFaction = -1, CrimeSystem? crimes = null, bool jailer = false) =>
        Release(world, prisoner, releaserFaction, crimes, jailer, CrimeEndReason.Released);

    /// <summary>
    /// Releases the prisoner with the reason known by the caller, for any bounties the release clears.
    /// </summary>
    internal bool Release(World world, CharacterId prisoner, int releaserFaction, CrimeSystem? crimes, bool jailer, CrimeEndReason reason)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(prisoner, out int s) || table.Cold(s) is not { IsImprisoned: true } c) return false;
        var cage = c.InWhat is { } id ? Find(id) : null;
        if (cage is not null)
        {
            // A cage the server's offline rule opened for this prisoner keeps its lock (OfflineProtection.CageLetsOut).
            if (cage.Lock is { } l && !world.Offline.CageLetsOut(cage.Owner, c)) l.Locked = false;
            if (cage.Occupant == prisoner) cage.Occupant = CharacterId.None;

            bool lawful = jailer && releaserFaction == cage.Owner && crimes?.Factions.Books(releaserFaction) == true;
            StepOut(world, s, cage, lawful);
        }

        if (releaserFaction >= 0 && crimes is not null && crimes.Factions.Books(releaserFaction) && c.Bounties is { } ledger)
        {
            CampaignTown? town = cage is { Site: >= 0 } ? CampaignTown.OfSite(cage.Site) : null;
            if (ledger.BookedFor(crimes.Factions.Relations, releaserFaction) is { } a)
                CrimeSystem.ClearBounty(world, s, c, ledger, a, reason, town);
            if (cage is not null && ledger.BookedFor(crimes.Factions.Relations, cage.Owner) is { } b)
                CrimeSystem.ClearBounty(world, s, c, ledger, b, reason, town);
        }

        Clear(c);

        // Task_ReleasePrisoner writes no escaped flag: the task 133 it gives (to a releaser whose faction books bounties or is the player's) runs
        // after the release has cleared the hold, so its leave finds no cage (FUN_1403570a0, FUN_1403554b0, Verified; GetOutLegit). Releases that
        // are no task of the jailer's (trade, recruit, liberators) clear it as before; a caged prisoner's flag is clear anyway (Imprison).
        if (releaserFaction < 0 && !(cage is not null && crimes?.Factions.NotReal(cage.Owner) == true)) c.Escaped = false;

        // The release leaves slavery as it is (FUN_1403570a0 never sets the slave state; bail and buy-free clear it themselves, Verified); a releaser
        // that is not the player's takes a slave over (FUN_14032e430: the owner changes, the state stays).
        if (releaserFaction >= 0 && !world.Players.IsHuman(releaserFaction) && c.SlaveState != 0)
            c.SlaveOwner = releaserFaction;

        if (jailer && c.IsPlayer && c.SlaveState == 0)
            world.PostAbout(c, Loc.Tr("{1} has been released from prison.", world.ShownName(c, ShownPlace.Notice)));
        return true;
    }

    /// <summary>
    /// Whether <paramref name="cage"/> is a torture rack left unlocked by its owner (entering does not lock it and leaving is voluntary, with no
    /// escape flag or crime).
    /// </summary>
    internal static bool VoluntaryRack(Fixture cage) => cage is { Rack: true, WantsLock: false };

    /// <summary>
    /// Whether <paramref name="cage"/> has an owner and it is <paramref name="faction"/>: that faction lifts prisoners out of it while locked too.
    /// </summary>
    internal static bool OwnedBy(Fixture cage, int faction) => cage.Owner >= 0 && cage.Owner == faction;

    /// <summary>
    /// Whether the lock of <paramref name="cage"/> keeps <paramref name="prisoner"/> in: effectively locked, unless the server's offline cages let
    /// it out (<see cref="OfflineProtection.CageLetsOut"/>). The ways out ask this: escaping, Set Free, lifting out, and the views their verbs
    /// are offered from; picking, forcing, the AI's escape goals, the wardens and dialogue read the lock itself.
    /// </summary>
    internal static bool LocksIn(World world, Fixture cage, CharacterCold prisoner) =>
        cage.Lock is { EffectivelyLocked: true } && !world.Offline.CageLetsOut(cage.Owner, prisoner);

    /// <summary>
    /// The prisoner leaves its cage by itself with the escape flag (Task_GetOutOfCage 207 and 256, the player's Get out and the opportunistic walk;
    /// <see cref="LeaveCage"/>): refused while the cage's lock keeps it in (<see cref="LocksIn"/>). True when it got out.
    /// </summary>
    public bool GetOut(World world, CharacterId prisoner, CrimeSystem? crimes = null)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(prisoner, out int s) || table.Cold(s) is not { IsImprisoned: true } c) return false;
        if (c.InWhat is { } id && Find(id) is { } cage && LocksIn(world, cage, c)) return false;

        LeaveCage(world, s, c, true, crimes);
        NoteHeld(world, prisoner, HeldCause.GotOut, CharacterId.None);
        return true;
    }

    /// <summary>
    /// Task 133 Get out of cage (legit, flag 0; <see cref="LeaveCage"/>), given with the queue cleared to a prisoner bailed out
    /// (<c>FUN_1406ae170</c>), bought free (<c>FUN_1406add20</c>) or released by a jailer (<c>FUN_1403570a0</c>). The bought and the released are out
    /// of their cage before the task runs (both clear the hold themselves, <c>FUN_140330600</c>, right after the give), so its leave finds no cage and
    /// does nothing (<b>Verified</b>: the leave tests the held building's handle, which the clear set to none); only a bailed prisoner, whose hold
    /// the bail leaves (its cage stays locked), leaves through it. False when the character is in no cage (nothing to do).
    /// </summary>
    public bool GetOutLegit(World world, CharacterId prisoner, CrimeSystem? crimes = null)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(prisoner, out int s) || table.Cold(s) is not { IsImprisoned: true } c) return false;

        LeaveCage(world, s, c, false, crimes);
        NoteHeld(world, prisoner, HeldCause.Bailed, CharacterId.None);
        return true;
    }

    /// <summary>
    /// Takes a prisoner out of whatever holds it by another's hand with nothing else changed (the hold clear <c>FUN_140330600</c> with 0, which
    /// <c>Task_FirstAid</c>'s end calls for a friendly caged patient, docs/game/locks.md "Leaving", <b>Verified</b>): it steps out
    /// (<see cref="StepOut"/>); the lock, the escaped flag, the slave state and the crimes stay as they were. False when it is not imprisoned or its
    /// cage or restraint is not found.
    /// </summary>
    public bool LetOut(World world, CharacterId prisoner)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(prisoner, out int s) || table.Cold(s) is not { IsImprisoned: true } c) return false;
        if (c.InWhat is not { } id || Find(id) is not { } cage) return false;

        if (cage.Occupant == prisoner) cage.Occupant = CharacterId.None;
        StepOut(world, s, cage);
        Clear(c);
        return true;
    }

    /// <summary>
    /// Clears a prisoner's hold unconditionally for an operator unstuck: frees its cage slot if the fixture still exists and clears the hold even
    /// when the cage is gone (e.g. a nest pole shifted across a version update). Leaves locks, crimes, bounties and slave state unchanged.
    /// </summary>
    internal bool ClearHold(World world, CharacterId prisoner)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(prisoner, out int s) || table.Cold(s) is not { IsImprisoned: true } c) return false;

        if (c.InWhat is { } id && Find(id) is { } cage) cage.RemoveOccupant(prisoner);

        Clear(c);
        return true;
    }

    /// <summary>
    /// The leave of Task_GetOutOfCage (<c>FUN_1403554b0</c>, locks.md "Cages and beds", <b>Verified</b>): out of the cage at its exit spot, the hold
    /// cleared. The task's flag (1 for 207 and 256, 0 for 133) is set again at the task's start (slot 1, <c>FUN_140335250</c>, <b>Verified</b>): 0
    /// when the sentence is served (<c>FUN_1405c9f00</c>, <see cref="SentenceServed"/>), then 1 when the cage owner's faction is <c>not real</c> or of
    /// <c>fundamental type</c> 8 (bandit). A set flag is an escape: a pending Escaping Prison against the cage owner (which the crime setter refuses
    /// for a lawless owner) and a slave in state 1 becomes an escaped slave. The escaped flag <see cref="CharacterCold.Escaped"/> takes the flag only
    /// for a real cage owner; a not-real owner leaves it as it was. A kidnap victim getting out is no escape (engine choice).
    /// </summary>
    void LeaveCage(World world, int s, CharacterCold c, bool escapeFlag, CrimeSystem? crimes)
    {
        var table = world.Characters;
        var prisoner = table.IdOf(s);
        var cage = c.InWhat is { } id ? Find(id) : null;
        bool escape = cage is not null && !c.Kidnapped && !VoluntaryRack(cage) && EscapeFlag(world, c, cage, escapeFlag, crimes);
        if (cage is not null && cage.Occupant == prisoner) cage.Occupant = CharacterId.None;
        if (cage is not null) StepOut(world, s, cage, lawfulRelease: !escapeFlag);
        Clear(c);

        if (!(cage is not null && crimes?.Factions.NotReal(cage.Owner) == true)) c.Escaped = escape;
        if (escape && c.SlaveState == 1) SetSlave(world, c, 2, c.SlaveOwner);   // a slave getting out is an escaped slave (Task_GetOutOfCage)

        // The crime is set once the hold is cleared: the setter refuses an imprisoned culprit (FUN_1403554b0 sets it after FUN_140330600,
        // FUN_140852c80).
        if (escape)
            crimes?.SetPending(world, s, CrimeCode.EscapingPrison, cage!.Owner, CharacterId.None, CrimeSystem.MinTimer);
    }

    /// <summary>
    /// The task's flag at its start (<c>FUN_140335250</c>): cleared for a served sentence, set for a cage of a not-real or bandit faction.
    /// </summary>
    static bool EscapeFlag(World world, CharacterCold c, Fixture cage, bool flag, CrimeSystem? crimes)
    {
        if (SentenceServed(c, world.GameHours)) flag = false;
        if (crimes is { } k && (k.Factions.NotReal(cage.Owner) || k.Factions.Bandit(cage.Owner))) flag = true;

        return flag;
    }

    /// <summary>
    /// Lies a character down in a free bed (state 1, held at its <see cref="LieSpot"/>; beds have no lock; the original's <c>FUN_14032e2f0</c>): its
    /// task becomes <see cref="CharacterTask.Sleep"/> with the bed's clip (<see cref="CharacterCold.OperateClip"/>), its orders and path dropped.
    /// True when it lies there already. False when the bed is taken or the character is held elsewhere, carried or carrying.
    /// </summary>
    public bool EnterBed(World world, CharacterId sleeper, Fixture bed)
    {
        var table = world.Characters;
        if (bed.Kind != FixtureKind.Bed || !table.TryResolveNext(sleeper, out int s)) return false;
        var c = table.Cold(s)!;
        if (c.InSomething == HeldState.Bed && c.InWhat == bed.Id) return true;
        if (!IsFree(table, bed) || c.InSomething != HeldState.None || !c.CarriedBy.IsNone || !c.Carrying.IsNone)
            return false;

        if (BedSpot(world, s, bed, claim: true) is not { } spot) return false;
        Admit(table, bed, sleeper);
        c.InSomething = HeldState.Bed;
        c.InWhat = bed.Id;
        TaskStart.Stand(table, s);
        Hold(table, s, c, spot.At, spot.Yaw);
        TaskStart.Step(table, s, CharacterTask.Sleep);
        table.Next[s].Velocity = Vector3.Zero;
        c.OperateClip = BedClip(world, s, bed, spot.Node);
        c.OperateClipStart = world.Furniture.SleepClock(world, bed, sleeper);
        return true;
    }

    /// <summary>
    /// Adds <paramref name="id"/> to the fixture's occupants after dropping the stale ones (<see cref="Holds"/>), so a bed of
    /// <c>max operators</c> 1 holds only the newcomer, as the one-occupant fixture it replaces did.
    /// </summary>
    static void Admit(CharacterTable table, Fixture f, CharacterId id)
    {
        f.PruneOccupants(o => !Holds(table, f, o));
        f.AddOccupant(id);
    }

    /// <summary>
    /// Lets a character go from whatever holds it, a bed or a cage, with no lock or crime test (the carry link of a restored save,
    /// <c>FUN_1405ced90</c>, <b>Verified</b>).
    /// </summary>
    public void ReleaseHeld(World world, CharacterId held)
    {
        if (!world.Characters.TryResolveNext(held, out int s) || world.Characters.Cold(s) is not { InSomething: not HeldState.None } c)
            return;

        if (c.InWhat is { } id && Find(id) is { } fixture)
        {
            fixture.RemoveOccupant(held);
            if (c.InSomething == HeldState.Bed) world.Furniture.Release(id, held);
        }

        Clear(c);
    }

    /// <summary>
    /// <c>Task_GetOutOfBed</c> (<c>FUN_140345760</c> start, <c>FUN_140348480</c> update, <b>Verified</b>): a bed whose clip is
    /// <see cref="GoToBedClip"/> keeps the sleeper while the clip plays backwards (<see cref="CharacterCold.LeavingBed"/>, the animation system sets
    /// <see cref="CharacterCold.BedExitDone"/> under a tenth of the clip), then it leaves; any other bed (every base one: <c>sleepinbed</c>) is left
    /// at once (<see cref="LeaveBed"/>), as any is by an animal, which has no such clip (engine choice). True once the character is out.
    /// </summary>
    public bool GetOutOfBed(World world, CharacterId sleeper)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(sleeper, out int s) || table.Cold(s) is not { InSomething: HeldState.Bed } c)
            return true;

        bool backwards = c.InWhat is { } id && Find(id) is { } bed && bed.Bed.Clip == GoToBedClip && !Factions.SquadRegistry.IsAnimal(c);
        if (!backwards || c.BedExitDone) return LeaveBed(world, sleeper);
        c.LeavingBed = true;
        return false;
    }

    /// <summary>
    /// Gets a character out of its bed (the original's <c>FUN_140345620</c>): the bed is free and the state cleared; it stands where it lay, or
    /// beside the bed when the bed cuts the floor away under it (<see cref="StandBeside"/>). One knocked out drops the bed's pose
    /// (<see cref="DropBedPose"/>).
    /// </summary>
    public bool LeaveBed(World world, CharacterId sleeper)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(sleeper, out int s) || table.Cold(s) is not { InSomething: HeldState.Bed } c)
            return false;

        if (c.InWhat is { } id)
        {
            if (Find(id) is { } bed) bed.RemoveOccupant(sleeper);
            world.Furniture.Release(id, sleeper);
        }
        Clear(c);
        StandBeside(world, s);
        DropBedPose(c);
        return true;
    }

    /// <summary>
    /// Gets everyone out of <paramref name="bed"/> (<see cref="LeaveBed"/>), in the order they entered.
    /// </summary>
    void LeaveAll(World world, Fixture bed)
    {
        foreach (var sleeper in bed.Occupants.ToArray()) LeaveBed(world, sleeper);
    }

    /// <summary>
    /// A body knocked out when it leaves its bed goes limp from the pose it is in, and the bed's clip holds its pelvis inside the bed's collision
    /// (the Bed's box top is 8.1 over the lie spot, the pose's pelvis 6.7 x scale): the ragdoll fell through to the floor under the mattress, where
    /// the bed takes every click (#1263). Engine choice: its clips go at once, as a sleeper bound on load takes its bed's (<see cref="Bind"/>), so it
    /// goes limp from the plain pose at its lie spot, beside the bed.
    /// </summary>
    static void DropBedPose(CharacterCold c)
    {
        if (c.Medical is { Incapacitated: true } && c.Animation is { } shown) shown.Count = 0;
    }

    /// <summary>
    /// A bed's furniture cuts a hole in the floor's navmesh, and its use node may lie well inside it: a sleeper left there would stand on the storey
    /// or ground below (engine choice; how the original's body finds the floor is not mapped). It is put on the nearest floor point at its own height
    /// instead.
    /// </summary>
    static void StandBeside(World world, int slot)
    {
        var at = world.Characters.Next[slot].Position;
        if (world.Walkability.FloorNear(at.X, at.Z, at.Y, MovementSystem.FloorSlack) is not null) return;
        if (IWalkability.ScanFloor(world.Walkability, at.X, at.Z, at.Y, MovementSystem.FloorSlack, BedFloorReach) is not { } floor)
            return;

        world.Characters.Next[slot].Position = floor;   // only the place: an order that got it up keeps its task and path
    }

    /// <summary>
    /// Makes a character <paramref name="owner"/>'s slave (state 1): "{1} has been enslaved" for one of the player's faction that was free
    /// (<c>FUN_1405a4940</c>, <b>Observed</b>).
    /// </summary>
    /// <paramref name="master"/>: the squad it obeys (<see cref="CharacterCold.SlaveMaster"/>), -1 to keep the one it has.
    public static void Enslave(World world, CharacterCold c, int owner, int master = -1)
    {
        bool handed = master >= 0 && c.SlaveState != 0 && c.SlaveMaster != master;
        if (master >= 0) c.SlaveMaster = master;
        SetSlave(world, c, 1, owner);

        // Chaining and processing add job 187 again whatever the old state (FUN_14032e590, FUN_14035aa20): a slave re-chained by its own master after
        // a split obeys again.
        if (master >= 0) c.ObedienceLost = c.SlaveLetOut = false;

        // Handed to another master, or caught by another after an escape (engine choice: the original resets and re-adds job 187 where it chains or
        // processes, FUN_14032e590, FUN_14035aa20): its job names the new one.
        if (handed)
        {
            c.SlaveOwnerCharacter = CharacterId.None;
            Kidnap.ObedientSlave.Reset(world, c);
            c.Save?.DropSlaver();   // the save's owner character is not its owner any more
        }
    }

    /// <summary>
    /// Clears a character's slave state and owner (state 0) without DA 53's "Free!" (a slave bought free, <c>FUN_1406add20</c>, or bailed,
    /// <c>FUN_1406ae170</c>). Both first give it the null owner hand (<c>FUN_14032e430</c>), whose tail turns a member of type 4 (slave) into type 0
    /// (<b>Verified</b>): a bought slave alone in its squad, which the split leaves where it is, plans from the members' list, not the slaves'.
    /// </summary>
    public static void ClearSlave(World world, CharacterCold c)
    {
        if (c.Role == (int)Factions.SquadRole.Slave) c.Role = (int)Factions.SquadRole.Squad1;
        SetSlave(world, c, 0, -1);
    }

    /// <summary>
    /// Makes <paramref name="owner"/> the character owning <paramref name="slave"/> (a slave or escaped slave; the original's owner handle names a
    /// character, docs/modding.md "Slave owners"): the far-escape rule measures to it, its going down frees the slave when no member of the master
    /// squad stands, and the Obedient Slave job names it. <see cref="CharacterId.None"/>, or a character that is not alive, gives the stand-in back
    /// (the master squad's leader). Nothing for a free character. Serial phases or between ticks.
    /// </summary>
    public static void SetSlaveOwner(World world, CharacterCold slave, CharacterId owner)
    {
        if (slave.SlaveState == 0) return;

        slave.SlaveOwnerCharacter = world.Characters.IsAlive(owner) ? owner : CharacterId.None;
        slave.Save?.DropSlaver();   // the save's owner character is not its owner any more
        Kidnap.ObedientSlave.Retarget(world, slave);
    }

    /// <summary>
    /// The character owning <paramref name="slave"/> (<see cref="SetSlaveOwner"/>, else the master squad's leader); <see cref="CharacterId.None"/> when
    /// neither is known or alive.
    /// </summary>
    public static CharacterId SlaveOwnerOf(World world, CharacterCold slave) => Kidnap.ObedientSlave.OwnerOf(world, slave) ?? CharacterId.None;

    /// <summary>
    /// <c>DA_TAG_ESCAPED_SLAVE</c> (25): the character becomes an escaped slave (state 2), keeping its owner (<c>FUN_140680560</c>).
    /// </summary>
    public static void TagEscaped(World world, CharacterCold c) => SetSlave(world, c, 2, c.SlaveOwner);

    /// <summary>
    /// <c>DA_REMOVE_SLAVE_STATUS</c> (53, <c>FUN_140680560</c> case 0x35, <b>Verified</b>): a character in shackles or slave state is told "Free!"
    /// (the original floats it in green over the head) with <c>Character_Unlock_Success</c>; then, whoever it is, its slave state is set to 0
    /// (the setter: job 187 removed), its perma-jobs are destroyed (<c>FUN_140507280</c>) and its worn shackles' lock is broken (<c>FUN_140297db0</c>
    /// sets the lock's broken flag <c>+0x21</c>, as a cut does). The setter leaves the owner handle; Meitou clears it with the state (engine choice,
    /// <see cref="LayLow"/>).
    /// </summary>
    public static void FreeSlave(World world, int slot, CharacterCold c)
    {
        var shackles = LockSystem.WornShackles(c);
        if (shackles is not null || c.SlaveState != 0)
        {
            world.Bark(world.Characters.IdOf(slot), Loc.Tr("Free!"));
            world.EmitSound(SoundKind.Unlocked, slot, world.Characters.Next[slot].Position);
        }

        SetSlave(world, c, 0, -1);
        Kidnap.ObedientSlave.DropJobs(world, c);
        if (shackles?.Lock is { } l) l.Broken = true;
    }

    /// <summary>
    /// The slave state setter (<c>FUN_1405a4940</c>, <b>Observed</b>): free to slave posts "{1} has been enslaved" for a player-faction character;
    /// becoming an escaped slave sets the recently-wanted marker to 250 (status <c>+0x110</c>), so a looker who knows recognises it at once; a change
    /// to a state above 1 stamps the game hours (status <c>+0x8</c>, <see cref="CharacterCold.SlaveSince"/>; docs/game/carry-loot.md "Escaped slaves
    /// lie low").
    /// </summary>
    static void SetSlave(World world, CharacterCold c, byte state, int owner)
    {
        byte before = c.SlaveState;
        if (c.SlaveState == 0 && state == 1 && world.Players.OfCharacter(c) is not null)
            world.PostAbout(c, Loc.Tr("{1} has been enslaved", world.ShownName(c, ShownPlace.Notice)));

        if (state == 2) c.RecentlyWanted = CrimeSystem.RecentlyWantedSeconds;
        if (state > 1 && before != state) c.SlaveSince = world.GameHours;
        c.SlaveState = state;
        c.SlaveOwner = state == 0 ? -1 : owner;
        if (state == 0) (c.SlaveMaster, c.SlaveOwnerCharacter) = (-1, CharacterId.None);
        if (state == 0 && before != 0) c.Save?.DropSlaver();

        // The state setter then fixes the orders object of one that changed (FUN_14032e0d0): a slave gets job 187 Obedient Slave, one that stops
        // being a slave loses it.
        if (before != state) Kidnap.ObedientSlave.StateChanged(world, c, state);
    }

    /// <summary>
    /// An escaped slave lies low (docs/game/carry-loot.md "Escaped slaves lie low", <b>Verified</b>): for a state above 1, with <c>elapsed</c> the
    /// game hours since <see cref="CharacterCold.SlaveSince"/>, a stamp in the future (elapsed below 0) frees it at once; an ex-slave (3) is free
    /// after more than 4 days, its owner cleared and its hair grown back (<c>FUN_1405a4f50</c>, <b>Verified</b>); an escaped slave (2) becomes an
    /// ex-slave after more than 12 hours, stamped again. The original writes these states directly, not through the setter, so no message, marker or
    /// job change follows; it keeps the owner on the first path, Meitou clears it (engine choice: a free character has no owner here, in the hash and
    /// in saves). Called from the crime sweep (engine choice: the original's per-character status update runs on a cadence that is <b>Unknown</b>).
    /// </summary>
    public static void LayLow(World world, CharacterCold c)
    {
        if (c.SlaveState <= 1) return;
        double elapsed = world.GameHours - c.SlaveSince;
        if (elapsed < 0) Unowned(c);
        else if (c.SlaveState == 3 && elapsed / 24 > 4)
        {
            Unowned(c);
            c.Shaved = false;   // CharacterHuman::shaveHead(false)
            world.SystemOf<Kidnap.CaptiveSystem>()?.MatchShave(c);
        }
        else if (c.SlaveState == 2 && elapsed > 12) (c.SlaveState, c.SlaveSince) = (3, world.GameHours);
    }

    /// <summary>
    /// A character lying low is free: no slave state, owner faction, master squad or owner character.
    /// </summary>
    static void Unowned(CharacterCold c) =>
        (c.SlaveState, c.SlaveOwner, c.SlaveMaster, c.SlaveOwnerCharacter, c.SlaveLetOut) = (0, -1, -1, CharacterId.None, false);

    /// <summary>
    /// The whole game hours an escaped slave or ex-slave has left to lie low (<c>FUN_140598b10</c>, <b>Verified</b> by decompile, constants read
    /// from the binary): 12 (state 2) or 96 (state 3) less the hours since <see cref="CharacterCold.SlaveSince"/>, cut to a whole number towards
    /// zero; 0 for any other state.
    /// </summary>
    public static int SlaveHoursLeft(World world, CharacterCold c) => c.SlaveState switch
    {
        2 => (int)(EscapedSlaveHours - (world.GameHours - c.SlaveSince)),
        3 => (int)(ExSlaveHours - (world.GameHours - c.SlaveSince)),
        _ => 0,
    };

    /// <summary>
    /// Notes how <paramref name="who"/>'s hold changed this tick, for its held-state notice (<see cref="HeldStateChange.Cause"/>).
    /// </summary>
    internal void NoteHeld(World world, CharacterId who, HeldCause cause, CharacterId by) => _heldHow[who] = (cause, by, world.Tick);

    /// <summary>
    /// How <paramref name="who"/>'s hold changed, noted this tick or the one before (<paramref name="tick"/>), and forgets it; other entries that old
    /// are dropped. <see cref="HeldCause.Other"/> and none when nothing was noted.
    /// </summary>
    internal (HeldCause Cause, CharacterId By) TakeHeld(CharacterId who, long tick)
    {
        bool found = _heldHow.Remove(who, out var f) && f.Tick >= tick - 1;
        if (_heldHow.Count > 0) PruneHeld(tick);

        return found ? (f.Cause, f.By) : (HeldCause.Other, CharacterId.None);
    }

    /// <summary>
    /// Drops noted ends older than the tick before <paramref name="tick"/> (characters no notice read).
    /// </summary>
    void PruneHeld(long tick)
    {
        foreach (var (id, f) in _heldHow.ToArray())
        {
            if (f.Tick < tick - 1) _heldHow.Remove(id);
        }
    }

    /// <summary>
    /// Clears a character's hold: in nothing, not kidnapped. The sentence stays: the original's hold clear (<c>FUN_140330600</c> with 0), its
    /// get-out (<c>FUN_1403554b0</c>) and its release (<c>FUN_1403570a0</c>) never write it, so its deadline keeps running out of the cage
    /// (economy.md 11.5, <b>Verified</b>).
    /// </summary>
    internal static void Clear(CharacterCold c)
    {
        c.InSomething = HeldState.None;
        c.InWhat = null;
        c.OperateClipStart = null;
        c.LeavingBed = c.BedExitDone = false;
        c.Kidnapped = false;
    }

    #endregion

    #region Saves and the hash

    /// <summary>
    /// Takes a building's lock and door state from its saved GAMESTATE_BUILDING (docs/game/locks.md "Save keys"): <c>hardness</c> and <c>broken</c>
    /// always, level and <c>locked</c> only when the saved <c>lock lvl</c> is above 0; doors by suffix i: <c>state</c>, <c>doa</c>, <c>broken</c>,
    /// <c>wants lock</c>, <c>lock lvl</c>, <c>locked</c>, <c>hardness</c>, and the gate code set to -1 (<c>gatecode</c> is written, not read). Interior fixtures (whose save ids are not mapped) keep
    /// their rolls but count as restored, apart from Meitou's own <c>meitou lock</c> key (see <see cref="InteriorKey"/>); a container's contents come
    /// from Meitou's <c>meitou container</c> key, else from the original's entry of it (<see cref="ReadOriginalContents"/>). A <paramref name="level"/>
    /// state (the level data's, for a building no save has) marks restored only a gate's door it has a <c>state</c> for
    /// (<see cref="KeepsLevelDoorState"/>), so the squad's <c>initial door state</c> still applies to every other door.
    /// </summary>
    void Restore(StateKeys state, string building, List<Fixture> list, bool level)
    {
        foreach (var f in list)
        {
            // A rebuilt home's layout objects are new: its saved state is the old ones'.
            if (_rebuilt.Contains(building) && IsLayoutObject(f, building))
            {
                f.Restored = false;
                continue;
            }

            f.Restored = !level || KeepsLevelDoorState(f, state);
            if (f.Contents is { } grid && Items is { } factory && ContainerSave.KeyOf(f, building) is { } contentsKey)
            {
                if (state.Strings.TryGetValue(contentsKey, out var saved)) ContainerSave.Read(saved, grid, factory, FactionIndexOf);
                else if (!level) ReadOriginalContents(f, building, grid, factory, state);
            }

            if (f.Kind == FixtureKind.Door)
            {
                string i = f.DoorIndex.ToString(CultureInfo.InvariantCulture);
                ReadLock(state, f.Lock!, i, broken: false);
                if (state.Ints.TryGetValue("state" + i, out int motion))
                    f.Motion = (DoorMotion)Math.Clamp(motion, 0, 3);

                if (state.Floats.TryGetValue("doa" + i, out float doa)) f.OpenAmount = doa;
                if (state.Bools.TryGetValue("broken" + i, out bool b)) f.DoorBroken = b;
                f.GateCode = -1;   // DoorStuff::_loadFromSerialise sets -1 and never reads the saved gatecode (FUN_1402a06a0)
                if (state.Bools.TryGetValue("wants lock" + i, out bool w)) f.WantsLock = w;
                if (state.Ints.TryGetValue("meitou shut behind" + i, out int behind)) f.ShutBehind = (ShutBehind)Math.Clamp(behind, 0, 2);
                if (!level) ReadDoorProgress(state, f, i);
            }
            else if (f.Id == building && f.Lock is { } l)
            {
                ReadLock(state, l, "", broken: true);
                if (f.Rack && state.Bools.TryGetValue("wants lock", out bool w)) f.WantsLock = w;
            }
            else if (InteriorKey(f, building) is { } key && f.Lock is { } il && state.Ints.TryGetValue(key, out int packed))
            {
                il.Locked = (packed & 1) != 0;
                il.Broken = (packed & 2) != 0;
                il.Level = Math.Clamp(packed >> 2, 0, 100);
            }
        }
    }

    /// <summary>
    /// Whether a door keeps the level data's state against the squad's <c>initial door state</c>: a gate door that has a <c>state</c> key. A house door
    /// does not: the original's new game applies the template's initial state after the building's own (<c>FUN_140553210</c>, docs/game/locks.md
    /// "Initial door state"), so the Settled Nomads' huts, level-locked, stand closed and unlocked in a save the original wrote (<b>Observed</b>).
    /// A gate keeps its level state as before (the original's saves cannot tell: its guards open it either way).
    /// </summary>
    static bool KeepsLevelDoorState(Fixture f, StateKeys state) =>
        f is { Kind: FixtureKind.Door, IsGate: true } && state.Ints.ContainsKey("state" + f.DoorIndex.ToString(CultureInfo.InvariantCulture));

    /// <summary>
    /// A saved door's own construction progress, <c>construction progress&lt;i&gt;</c> in material units (the door's Building writer runs with the
    /// door's suffix, docs/game/locks.md "Save keys"). Older Meitou saves lack the key; their doors stay whole (the original reads a missing key
    /// as 0, a door to repair).
    /// </summary>
    static void ReadDoorProgress(StateKeys state, Fixture door, string i)
    {
        if (state.Floats.TryGetValue("construction progress" + i, out float progress)) door.DoorProgress = progress / door.DoorTarget;
    }

    /// <summary>
    /// A town container with no Meitou contents key takes the items of the original's own entry of it, when its house keeps its saved interior and
    /// was not bought (the purchase destroyed its furniture: <see cref="EmptyPurchased"/> takes the fixture out), it is no machine's object (whose
    /// machine owns the entry's inventory) and the level editor is not placing it (<see cref="Saving.FurnitureInventorySave"/>).
    /// </summary>
    void ReadOriginalContents(Fixture f, string building, Items.Inventory grid, Items.ItemFactory factory, StateKeys house)
    {
        if (_editing || IsEmptied(building) || !Saving.FurnitureInventorySave.Keeps(house.Ints)) return;
        if (_usableData is { } data && Saving.FurnitureInventorySave.MachineOwns(data.Db, f.RecordId)) return;
        if (SavedPieces?.Of(f.Id, f.RecordId, f.Position) is not { } entry) return;

        f.LoadedContents = Saving.FurnitureInventorySave.Read(entry, grid, factory,
            NoteContainerOwners is { } note ? g => note(g, f.Owner) : null, SavedFactions);
    }

    /// <summary>
    /// Meitou's save key for the lock of an interior cage or container, whose save ids are not mapped (the original's keys name a placed building's
    /// own lock and doors only): <c>meitou lock &lt;layout index&gt;</c>, an int of level x 4 + broken x 2 + locked, present only while the lock is
    /// locked or broken. Null for any other fixture.
    /// </summary>
    static string? InteriorKey(Fixture f, string building) =>
        f.Kind is FixtureKind.Cage or FixtureKind.Container && IsLayoutObject(f, building) ? InteriorLockPrefix + f.Id[(building.Length + 1)..] : null;

    /// <summary>
    /// The start of <see cref="InteriorKey"/>'s keys.
    /// </summary>
    internal const string InteriorLockPrefix = "meitou lock ";

    /// <summary>
    /// Whether a fixture of <paramref name="building"/> is one of its layout's objects (id <c>&lt;building&gt;/&lt;object&gt;</c>).
    /// </summary>
    static bool IsLayoutObject(Fixture f, string building) =>
        f.Id.Length > building.Length + 1 && f.Id[building.Length] == '/' && f.Id.StartsWith(building, StringComparison.Ordinal);

    /// <summary>
    /// The keys of a building state, from a save's record or the level data's.
    /// </summary>
    readonly record struct StateKeys(IReadOnlyDictionary<string, int> Ints, IReadOnlyDictionary<string, float> Floats, IReadOnlyDictionary<string,
            bool> Bools,
        IReadOnlyDictionary<string, string> Strings)
    {
        /// <summary>
        /// The keys of a save's record.
        /// </summary>
        public static StateKeys Of(FcsRecord r) => new(r.Ints, r.Floats, r.Bools, r.Strings);
        /// <summary>
        /// The keys of a level-data record.
        /// </summary>
        public static StateKeys Of(GameRecord r) => new(r.Ints, r.Floats, r.Bools, r.Strings);
    }

    /// <summary>
    /// Reads a lock's saved hardness, broken flag (when <paramref name="broken"/>), level and locked flag; the keys end in <paramref name="suffix"/>.
    /// </summary>
    static void ReadLock(StateKeys state, LockState l, string suffix, bool broken)
    {
        if (state.Floats.TryGetValue("hardness" + suffix, out float h)) l.Hardness = h;
        if (broken && state.Bools.TryGetValue("broken" + suffix, out bool b)) l.Broken = b;
        if (state.Ints.TryGetValue("lock lvl" + suffix, out int level) && level > 0)
        {
            l.Level = Math.Min(level, 100);
            l.Locked = state.Bools.GetValueOrDefault("locked" + suffix);
        }
    }

    /// <summary>
    /// Writes the lock of a cage or container that is a building of its own (the keys of <see cref="ReadLock"/> without a suffix).
    /// </summary>
    internal static void WriteLock(FcsRecord state, LockState l)
    {
        state.Ints["lock lvl"] = l.Level;
        state.Bools["locked"] = l.EffectivelyLocked;
        state.Bools["broken"] = l.Broken;
        state.Floats["hardness"] = l.Hardness;
    }

    /// <summary>
    /// Whether any container of a registered building holds items (what <see cref="WriteBuilding"/> would store as container text).
    /// </summary>
    public bool HasContents(string buildingInstance) =>
        _byBuilding.TryGetValue(buildingInstance, out var list) && list.Any(f => f.Contents is { } grid && ContainerSave.Write(grid) is not null);

    /// <summary>
    /// Writes a registered building's lock and door state into its saved state record (the keys of <see cref="Restore"/>; <c>locked</c> true only
    /// when effectively locked). False when the building is not registered.
    /// </summary>
    public bool WriteBuilding(string buildingInstance, FcsRecord state)
    {
        if (!_byBuilding.TryGetValue(buildingInstance, out var list)) return false;
        WriteReset(buildingInstance, state);
        DropObjectState(buildingInstance, state);
        WriteProperty(buildingInstance, state);
        if (_publicFlags.TryGetValue(buildingInstance, out bool open)) state.Bools["is public day"] = open;
        if (_publicFlags.ContainsKey(buildingInstance) || _accessTiers.ContainsKey(buildingInstance))
        {
            if (_accessTiers.TryGetValue(buildingInstance, out var tier)
                && tier is Data.Gameplay.AccessTier.Ally or Data.Gameplay.AccessTier.Coalition)
            {
                state.Ints["meitou entry access"] = (int)tier;
            }
            else
            {
                state.Ints.Remove("meitou entry access");
            }
        }
        WriteRecord(buildingInstance, state);
        foreach (var f in list)
        {
            if (f.Contents is { } grid && ContainerSave.KeyOf(f, buildingInstance) is { } contentsKey)
            {
                state.Strings.Remove(contentsKey);
                if (ContainerSave.Write(grid) is { } text) state.Strings[contentsKey] = text;
            }

            if (f.Lock is not { } l) continue;
            if (f.Kind == FixtureKind.Door)
            {
                string i = f.DoorIndex.ToString(CultureInfo.InvariantCulture);
                state.Ints["state" + i] = (int)f.Motion;
                state.Floats["doa" + i] = f.OpenAmount;
                state.Bools["broken" + i] = f.DoorBroken;
                state.Ints["gatecode" + i] = f.GateCode;
                state.Bools["wants lock" + i] = f.WantsLock;
                if (f.ShutBehind != ShutBehind.None) state.Ints["meitou shut behind" + i] = (int)f.ShutBehind;
                else state.Ints.Remove("meitou shut behind" + i);
                state.Bools.TryAdd("pause" + i, false);   // the original writes it with every door (Observed, 614 of 614)
                state.Floats["construction progress" + i] = f.DoorProgress * f.DoorTarget;
                state.Bools["is complete" + i] = true;   // the factory completes a door when it makes it (FUN_14057cc70)
                state.Ints["lock lvl" + i] = l.Level;
                state.Bools["locked" + i] = l.EffectivelyLocked;
                state.Floats["hardness" + i] = l.Hardness;
            }
            else if (f.Id == buildingInstance)
            {
                WriteLock(state, l);
                if (f.Rack)
                {
                    if (!f.WantsLock) state.Bools["wants lock"] = false;
                    else state.Bools.Remove("wants lock");
                }
            }
            else if (InteriorKey(f, buildingInstance) is { } key)
            {
                if (l.Locked || l.Broken) state.Ints[key] = l.Level << 2 | (l.Broken ? 2 : 0) | (l.Locked ? 1 : 0);
                else state.Ints.Remove(key);
            }
        }

        return true;
    }

    /// <summary>
    /// Writes the locks of the saved cages whose nest is out of the world into their saved states: they are not among the registered buildings.
    /// </summary>
    internal void WriteLeftCages(IReadOnlyDictionary<string, FcsRecord> states)
    {
        foreach (var left in _leftCages)
            if (left.Piece.FromSave && states.TryGetValue(left.Piece.Id, out var state)) WriteLock(state, left.Lock);
    }

    /// <summary>
    /// Writes the progress keys of a whole door for each door of a building record whose doors are not registered (an unfinished player building):
    /// <c>construction progress&lt;i&gt;</c> its target and <c>is complete&lt;i&gt;</c>, a key the state has already (read from a save) kept. The
    /// original keeps a door's own lock roll and hardness when their keys are missing, so these are enough (docs/game/locks.md "Save keys").
    /// </summary>
    public static void WriteWholeDoors(GameDatabase db, string buildingRecord, FcsRecord state)
    {
        if (db.Find(buildingRecord) is not { } record) return;

        var doors = record.GetReferences("doors");
        for (int i = 0; i < doors.Count; i++)
        {
            string suffix = i.ToString(CultureInfo.InvariantCulture);
            state.Floats.TryAdd("construction progress" + suffix, DoorTargetOf(db.Find(doors[i].TargetStringId)));
            state.Bools.TryAdd("is complete" + suffix, true);
        }
    }

    /// <summary>
    /// Gives a re-registered building's doors the state its old doors had, by door index (an upgraded or downgraded building: the original keeps its
    /// door objects and only swaps their records). The new lock keeps its own level and hardness; whether it is locked carries over.
    /// </summary>
    public void CarryDoors(string building, IReadOnlyList<Fixture> old)
    {
        if (!_byBuilding.TryGetValue(building, out var list)) return;
        foreach (var d in list)
        {
            if (d.Kind != FixtureKind.Door || old.FirstOrDefault(o => o.Kind == FixtureKind.Door && o.DoorIndex == d.DoorIndex) is not { } was)
                continue;

            d.Motion = was.Motion;
            d.OpenAmount = was.OpenAmount;
            d.DoorBroken = was.DoorBroken;
            d.DoorProgress = was.DoorProgress;
            d.WantsLock = was.WantsLock;
            d.ShutBehind = was.ShutBehind;
            d.GateCode = was.GateCode;
            if (d.Lock is { } l && was.Lock is { } wl) l.Locked = wl.Locked;
        }

        _doorPicks = null;
        _doorsByCell = null;
        _doorsByBuilding = null;
        SyncDoors(building);
    }

    /// <summary>
    /// Moves whenever a town building's public flag or entry privacy changes.
    /// </summary>
    internal long AccessRevision { get; private set; }

    /// <summary>
    /// Four-tier entry privacy on owned town buildings (kept in sync with <see cref="_publicFlags"/>; Ally/Coalition stored here).
    /// </summary>
    readonly Dictionary<string, Data.Gameplay.AccessTier> _accessTiers = new(StringComparer.Ordinal);

    /// <summary>
    /// A town building's Open to public flag as the player set it (or a save read it), null when never set.
    /// </summary>
    public bool? PublicOf(string building) => _publicFlags.TryGetValue(building, out bool open) ? open : null;

    /// <summary>
    /// A town building's four-tier entry privacy, or null when never set.
    /// </summary>
    public Data.Gameplay.AccessTier? AccessOf(string building) =>
        _accessTiers.TryGetValue(building, out var tier)
            ? tier
            : _publicFlags.TryGetValue(building, out bool open)
                ? (open ? Data.Gameplay.AccessTier.Public : Data.Gameplay.AccessTier.Private)
                : null;

    /// <summary>
    /// Sets a registered building's Open to public flag (the panel's toggle on a town building the player owns).
    /// </summary>
    public void SetPublic(string building, bool open)
    {
        _publicFlags[building] = open;
        _accessTiers[building] = open ? Data.Gameplay.AccessTier.Public : Data.Gameplay.AccessTier.Private;
        AccessRevision++;
        if (_properties.TryGetValue(building, out var p) && p.Construction is { } site) site.Public = open;
    }

    /// <summary>
    /// Sets a registered town building's four-tier entry privacy (<see cref="Data.Gameplay.AccessTier"/>).
    /// </summary>
    public void SetAccess(string building, Data.Gameplay.AccessTier tier)
    {
        _accessTiers[building] = tier;
        _publicFlags[building] = tier == Data.Gameplay.AccessTier.Public;
        AccessRevision++;
        if (_properties.TryGetValue(building, out var p) && p.Construction is { } site) site.EntryAccess = tier;
    }

    /// <summary>
    /// Hashes the properties, the custom names, the fixtures, the count of initial door states applied, the records, the town buildings'
    /// conditions, the public flags and the unreachable cages.
    /// </summary>
    internal void Hash(ref StateHasher h)
    {
        HashProperties(ref h);
        HashCustomNames(ref h);
        h.Add(0x4C6F636B);
        h.Add(_all.Count);
        foreach (var f in _all) f.Hash(ref h);
        h.Add(_initialApplied.Count);
        HashRecords(ref h);
        _conditions.Hash(ref h);
        _given.Hash(ref h);
        if (_publicFlags.Count > 0)
        {
            foreach (var (b, open) in _publicFlags.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                h.Add(Rng.StableHash(b));
                h.Add(open);
            }
        }

        if (_keptBuildings.Count > 0)
        {
            h.Add(_keptBuildings.Count);
            foreach (string key in _keptBuildings.Order(StringComparer.Ordinal)) h.Add(Rng.StableHash(key));
        }

        if (_unreachable.Count == 0) return;   // only once a walk failed, so worlds without one hash as before
        h.Add(_unreachable.Count);
        foreach (var ((cage, faction), until) in _unreachable)
        {
            h.Add(Rng.StableHash(cage));
            h.Add(faction);
            h.Add(until);
        }
    }

    #endregion
}

/// <summary>
/// One caging (<see cref="FixtureRegistry.Imprison"/>): who put whom in which cage, in which tick (<see cref="Carrier"/> None: the system did, or a
/// caller that named nobody).
/// </summary>
public readonly record struct Imprisonment(long Tick, CharacterId Carrier, CharacterId Captive, Fixture Cage);
