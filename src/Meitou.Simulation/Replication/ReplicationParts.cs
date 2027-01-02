using System.Buffers;
using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;
using Meitou.Simulation.Production;

namespace Meitou.Simulation.Replication;

/// <summary>
/// What one publish hands to replication (docs/replication.md "Snapshot members"): the public characters and views shared by every viewer, made once;
/// a <see cref="FactionPart"/> for each human faction and a <see cref="SeatPart"/> for each seat asked for, each made on first request and kept for
/// the publish; and the full <see cref="WorldSnapshot"/> any seat would see, built from them. Valid until the next publish (the characters are the
/// publish's reused objects, docs/simulation.md "Snapshots"). <see cref="World.PublishedParts"/> makes it on request for any world; a server's
/// world asks for it every tick.
/// </summary>
public sealed class ReplicationParts
{
    #region Public part

    /// <summary>
    /// The world the parts are of.
    /// </summary>
    readonly World _world;

    /// <summary>
    /// What the publish found of the world that every viewer's fills share.
    /// </summary>
    readonly World.PublishFacts _facts;

    /// <summary>
    /// The public characters by slot (null: none alive there).
    /// </summary>
    readonly CharacterSnapshot?[] _bySlot;

    /// <summary>
    /// The public characters by zone, made on first use (<see cref="ByZone"/>).
    /// </summary>
    Dictionary<ZoneCoordinate, List<CharacterSnapshot>>? _byZone;

    /// <summary>
    /// The machines with no storage shown, made on first use (<see cref="PublicMachines"/>).
    /// </summary>
    IReadOnlyList<MachineSnapshot>? _publicMachines;

    /// <summary>
    /// The sites of <see cref="PublicMachines"/>, in its order, made on first use (<see cref="MachineSites"/>).
    /// </summary>
    IReadOnlyList<string>? _machineSites;

    /// <summary>
    /// The zone key of each machine's site, made on first use (<see cref="MachineZone"/>).
    /// </summary>
    FactionPartCache.ZoneIndex? _machineZones;

    /// <summary>
    /// Frozen per-zone ground item revisions captured before background encode, so spatial encoding only re-boxes dirty zones.
    /// </summary>
    IReadOnlyDictionary<int, long>? _groundZoneRevisions;

    /// <summary>
    /// Frozen per-zone machine revisions captured before background encode on a server, so spatial encoding only re-boxes dirty machine zones.
    /// </summary>
    IReadOnlyDictionary<int, long>? _machineZoneRevisions;

    /// <summary>
    /// Frozen per-zone building revisions captured before background encode, so spatial encoding only re-boxes dirty building zones.
    /// </summary>
    IReadOnlyDictionary<int, long>? _buildingZoneRevisions;

    /// <summary>
    /// Frozen building list indices grouped by building stream zone key, captured before background encode.
    /// </summary>
    IReadOnlyDictionary<int, List<int>>? _buildingZonePlaces;

    /// <summary>
    /// The snapshot of the publish. Read only its <see cref="SnapshotBucket.Public"/> members and its characters' public ones: the others hold the
    /// first player's values (<see cref="World.Player"/>), which <see cref="FactionOf"/> and <see cref="SeatOf"/> give for any viewer.
    /// </summary>
    public WorldSnapshot Snapshot { get; }

    /// <summary>
    /// The parts of the last publish of <paramref name="world"/>.
    /// </summary>
    internal ReplicationParts(World world, WorldSnapshot snapshot, World.PublishFacts facts)
    {
        _world = world;
        Snapshot = snapshot;
        _facts = facts;
        PublishSerial = world.PublishSerial;
        var shownSlots = world.ShownSlots;
        if (shownSlots.Length >= world.Characters.Previous.Length)
        {
            _bySlot = shownSlots;
        }
        else
        {
            _bySlot = new CharacterSnapshot?[world.Characters.Previous.Length];
            foreach (var c in snapshot.Characters)
            {
                if ((uint)c.Id.Slot < (uint)_bySlot.Length) _bySlot[c.Id.Slot] = c;
            }
        }
    }

    /// <summary>
    /// The tick of the publish.
    /// </summary>
    public long Tick => Snapshot.Tick;

    /// <summary>
    /// The count of publishes the world had made when this one was (<see cref="World.PublishSerial"/>).
    /// </summary>
    public long PublishSerial { get; }

    /// <summary>
    /// The world the parts are of.
    /// </summary>
    internal World World => _world;

    /// <summary>
    /// The relation table of the publish (null: the world has none): which human factions are allied.
    /// </summary>
    internal Meitou.Data.Gameplay.FactionRelations? Relations => _facts.Population?.Relations;

    /// <summary>
    /// The living characters in slot order, one object each, made once for the publish: read only their <see cref="SnapshotBucket.Public"/> members.
    /// </summary>
    public IReadOnlyList<CharacterSnapshot> Characters => Snapshot.Characters;

    /// <summary>
    /// The public character in <paramref name="slot"/> (null: none alive there).
    /// </summary>
    public CharacterSnapshot? Character(int slot) => (uint)slot < (uint)_bySlot.Length ? _bySlot[slot] : null;

    /// <summary>
    /// The zone <paramref name="c"/> stands in (<see cref="WorldLayout.ZoneOf"/> of its position).
    /// </summary>
    public static ZoneCoordinate ZoneOf(CharacterSnapshot c) => WorldLayout.ZoneOf(c.Position.X, c.Position.Z);

    /// <summary>
    /// The public characters by the zone they stand in, in slot order within a zone: what a zone's chunk is encoded from. Made on first use, once
    /// for the publish.
    /// </summary>
    public IReadOnlyDictionary<ZoneCoordinate, List<CharacterSnapshot>> ByZone => LazyInitializer.EnsureInitialized(ref _byZone, GroupByZone);

    /// <summary>
    /// The machines' views with no storage shown: <see cref="WorldSnapshot.Machines"/>'s neutral value, which a seat's
    /// <see cref="SeatPart.ShownMachines"/> replace in their places.
    /// </summary>
    public IReadOnlyList<MachineSnapshot> PublicMachines => _publicMachines ??= _world.NeutralMachines();

    /// <summary>
    /// The sites of <see cref="PublicMachines"/> in its order: what a replica orders the machines it holds by.
    /// </summary>
    public IReadOnlyList<string> MachineSites => _machineSites ??= _world.FactionParts.MachineSites(_world, PublicMachines);

    /// <summary>
    /// The key of the zone the machine at <paramref name="site"/> stands in (0 for a site that is no machine of the publish).
    /// </summary>
    public int MachineZone(string site) => MachineZones().BySite.GetValueOrDefault(site);

    /// <summary>
    /// The zone key of each machine's site, reused while machines and buildings have not changed.
    /// </summary>
    internal FactionPartCache.ZoneIndex MachineZones() => _machineZones ??= _world.FactionParts.MachineZones(_world);

    /// <summary>
    /// Frozen per-zone ground item revisions for <see cref="SpatialLists"/>.
    /// </summary>
    internal IReadOnlyDictionary<int, long> GroundZoneRevisions => _groundZoneRevisions ??= _world.GroundItems.PublishedZoneRevisions();

    /// <summary>
    /// Frozen per-zone machine revisions for <see cref="SpatialLists"/> on a server (null outside a server, where neutral views are not cached in
    /// <see cref="MachineRegistry.Published"/>).
    /// </summary>
    internal IReadOnlyDictionary<int, long>? MachineZoneRevisions =>
        _world.Settings.Server is null ? null : _machineZoneRevisions ??= _world.Machines.PublishedZoneRevisions();

    /// <summary>
    /// Frozen per-zone building revisions for <see cref="SpatialLists"/>.
    /// </summary>
    internal IReadOnlyDictionary<int, long> BuildingZoneRevisions => _buildingZoneRevisions ??= _world.Buildings.PublishedZoneRevisions();

    /// <summary>
    /// Frozen building list indices grouped by building stream zone key for <see cref="SpatialLists"/>.
    /// </summary>
    internal IReadOnlyDictionary<int, List<int>> BuildingZonePlaces => _buildingZonePlaces ??= _world.Buildings.PublishedZonePlaces();

    /// <summary>
    /// Makes every part that is made on first use and reads the live world (the machines, their sites and zones), so
    /// that what reads the parts after this does not touch the world: the capture of a send does it on the world's thread
    /// (<see cref="ReplicationCapture"/>).
    /// </summary>
    internal void Freeze()
    {
        _ = MachineSites;
        _ = MachineZones();
        _ = GroundZoneRevisions;
        _ = MachineZoneRevisions;
        _ = BuildingZoneRevisions;
        _ = BuildingZonePlaces;
    }

    /// <summary>
    /// The characters grouped by <see cref="ZoneOf"/>.
    /// </summary>
    Dictionary<ZoneCoordinate, List<CharacterSnapshot>> GroupByZone()
    {
        var zones = new Dictionary<ZoneCoordinate, List<CharacterSnapshot>>();

        foreach (var c in Characters)
        {
            var zone = ZoneOf(c);
            if (!zones.TryGetValue(zone, out var list)) zones[zone] = list = [];

            list.Add(c);
        }

        return zones;
    }

    #endregion

    #region Faction parts

    /// <summary>
    /// Reusable tutorial scratch lists per worker thread for <see cref="FinishFaction"/> so faction captures do not allocate per faction.
    /// </summary>
    [ThreadStatic]
    static World.TutorialScratch? s_tutorialScratch;

    /// <summary>
    /// The faction parts made so far, by <see cref="PlayerFaction.Index"/>.
    /// </summary>
    readonly Dictionary<int, FactionPart> _factions = [];

    /// <summary>
    /// The characters every faction gets for their hidden slots (null: not made, or none are, <see cref="Wearers"/>).
    /// </summary>
    CosmeticWearers? _wearers;

    /// <summary>
    /// The human characters (<see cref="CharacterSnapshot.IsPlayer"/>) of the publish, in slot order, made on first use.
    /// </summary>
    List<CharacterSnapshot>? _humans;

    /// <summary>
    /// What <see cref="CountFactions"/> counted, by faction. An empty set until the first request.
    /// </summary>
    Dictionary<PlayerFaction, FactionCensus> _censuses = [];

    /// <summary>
    /// The shopkeepers by the faction their shop is open to, made on first use (<see cref="ShopKeepers"/>).
    /// </summary>
    Dictionary<int, List<CharacterSnapshot>>? _shopKeepers;

    /// <summary>
    /// The human characters whose hidden slots only their own faction sees, by that faction, made on first use (<see cref="OwnLooks"/>).
    /// </summary>
    Dictionary<int, List<CharacterSnapshot>>? _ownLooks;

    /// <summary>
    /// The sleepers by the faction that owns a building round them, made on first use (<see cref="SleepersIn"/>).
    /// </summary>
    Dictionary<int, List<CharacterSnapshot>>? _sleepersIn;

    /// <summary>
    /// The NPCs fighting a human faction's character by that faction's index, made on first use (<see cref="Fighters"/>).
    /// </summary>
    Dictionary<int, List<CharacterSnapshot>>? _fighters;

    /// <summary>
    /// The owners of <see cref="PublicMachines"/>, made on first use (<see cref="FindMachineOwners"/>).
    /// </summary>
    MachineOwnership? _machineOwners;

    /// <summary>
    /// The part of <paramref name="faction"/>: made once for the publish, however many seats play it.
    /// </summary>
    public FactionPart FactionOf(PlayerFaction faction)
    {
        if (_factions.TryGetValue(faction.Index, out var part)) return part;

        PrepareFactions([faction]);
        return _factions[faction.Index];
    }

    /// <summary>
    /// Counts the squads and characters of <paramref name="factions"/> for the next faction parts and groups player slots on the same pass.
    /// </summary>
    public void CountFactions(IEnumerable<PlayerFaction> factions) => _censuses = _world.FactionParts.Census.Recount(_world, factions);

    /// <summary>
    /// Makes the missing parts of <paramref name="factions"/>, already distinct by <see cref="PlayerFaction.Index"/> in
    /// <see cref="ReplicationCapture.Take"/>. Runs the views whose makers keep caches as one parallel batch (<see cref="StartFactions"/>),
    /// then the shared inputs (<see cref="MakeShared"/>), then each faction's views that only read, its characters and its friendly machines
    /// (<see cref="FinishFaction"/>) on the world's workers, a faction's by one worker, while the calling thread waits (fewer than
    /// <see cref="World.ParallelFromJobs"/> factions: on the calling thread, in order). A worker reads the tick's state and writes its faction's
    /// pending part alone, and the parts are put together here in the order given, so the result is the same whatever the thread count. A faction's
    /// machines are the list it was handed at the publish before while they are the same views (<see cref="FactionPartCache"/>). Called on the
    /// thread that ticks the world, between ticks.
    /// </summary>
    internal void PrepareFactions(PlayerFaction[] factions)
    {
        var wanted = _factions.Count == 0 ? factions : factions.Where(f => !_factions.ContainsKey(f.Index)).ToArray();
        if (wanted.Length == 0) return;

        // A direct FactionOf request may ask for a faction outside the send's census.
        foreach (var faction in wanted)
        {
            if (_censuses.ContainsKey(faction)) continue;

            CountFactions(wanted);
            break;
        }

        var pending = ArrayPool<PendingFaction>.Shared.Rent(wanted.Length);
        try
        {
            StartFactions(wanted, pending);
            var production = MakeShared();

            _world.ParallelFor(wanted.Length, World.ParallelFromJobs, i => FinishFaction(ref pending[i], production));
            KeepFactions(pending.AsSpan(0, wanted.Length));
        }
        finally
        {
            ArrayPool<PendingFaction>.Shared.Return(pending, clearArray: true);
        }
    }

    /// <summary>
    /// Publishes the finished views in request order. No worker or sender retains a reference to the staging array.
    /// </summary>
    void KeepFactions(ReadOnlySpan<PendingFaction> pending)
    {
        var kept = _world.FactionParts;
        _factions.EnsureCapacity(_factions.Count + pending.Length);

        foreach (ref readonly var made in pending)
        {
            int index = made.Faction.Index;
            _factions[index] = made.Finish(kept.KeepMachines(index, made.Machines));
        }
    }

    /// <summary>
    /// The parts of the factions of <paramref name="wanted"/> that have none yet, up to their views and relation rows
    /// (<see cref="World.CachedFactionViewsOf"/>). Shared batch inputs (standing crafting stations, market settlements, research benches, plot
    /// outposts) are prepared once on the tick thread, then each faction's views run in parallel on the world's workers.
    /// </summary>
    void StartFactions(PlayerFaction[] wanted, PendingFaction[] pending)
    {
        _world.ViewBatch.Open();
        try
        {
            _world.PrepareFactionViewBatch(wanted);
            _world.ParallelFor(wanted.Length, World.ParallelFromJobs, i => pending[i] = StartFaction(wanted[i]));
        }
        finally
        {
            _world.ViewBatch.Close();
        }
    }

    /// <summary>
    /// A faction's part up to what runs on the workers: its census, its views whose makers keep caches and its relation row.
    /// </summary>
    PendingFaction StartFaction(PlayerFaction faction)
    {
        var census = _censuses[faction];
        var views = _world.CachedFactionViewsOf(faction, census);
        var relations = _facts.Population?.Relations;
        bool hostileToAll = relations is null || faction.Index < 0;
        IReadOnlyList<bool> hostileRow = hostileToAll ? [] : _world.HostileRowOf(faction, relations!);

        return new PendingFaction(faction, census, views, hostileToAll, hostileRow);
    }

    /// <summary>
    /// Makes every part made on first use that <see cref="FinishFaction"/> reads (the public machines, their owners and public-use marks, the
    /// shopkeepers and the sleepers by faction), so that the workers only read them; returns the production system (null: the world has none).
    /// A part <see cref="FinishFaction"/> comes to read that is made on first use is made here first.
    /// </summary>
    ProductionSystem? MakeShared()
    {
        var production = _world.SystemOf<ProductionSystem>();

        FindMachineOwners(production);
        _world.FactionParts.NoteMachines(PublicMachines, _machineOwners);
        _ = ShopKeepers();
        _ = SleepersIn();
        _ = Fighters();
        _ = OwnLooks();
        _ = Wearers();

        return production;
    }

    /// <summary>
    /// Makes the views of <paramref name="pending"/>'s faction that only read (<see cref="World.ScanFaction"/>, with a tutorial scratch of its own)
    /// and puts them in its views, fills the characters it singles out and picks its friendly machines; run by one worker for a faction, beside
    /// the other factions'. It reads the tick's state as the publish's own fills do (<see cref="World.ForFaction"/>), the publish's characters,
    /// the relations, the faction's census and what <see cref="MakeShared"/> made, and writes <paramref name="pending"/> alone: no cache, no
    /// shared list, no mod, no <see cref="World.ParallelFor(int, System.Action{int})"/> (the pool is not reentrant).
    /// </summary>
    void FinishFaction(ref PendingFaction pending, ProductionSystem? production)
    {
        var scratch = s_tutorialScratch ??= new World.TutorialScratch();
        var scan = _world.ScanFaction(pending.Faction, pending.Census, scratch, _world.FactionParts.Census.Slots);

        pending.Scan = scan;
        pending.Characters = SingledOutByFaction(in pending);
        pending.Machines = FriendlyMachines(pending.Faction, production);
    }

    /// <summary>
    /// A faction's part while its views that only read are made, its characters filled and its machines picked.
    /// </summary>
    struct PendingFaction(PlayerFaction faction, FactionCensus census, World.CachedFactionViews cached, bool hostileToAll,
        IReadOnlyList<bool> hostileRow)
    {
        /// <summary>
        /// The faction.
        /// </summary>
        public readonly PlayerFaction Faction = faction;

        /// <summary>
        /// The faction's squads and heads as the send counted them.
        /// </summary>
        public readonly FactionCensus Census = census;

        /// <summary>
        /// The fields of the first pass, held inline until the second completes.
        /// </summary>
        public readonly World.CachedFactionViews Cached = cached;

        /// <summary>
        /// Fields computed in the parallel scan.
        /// </summary>
        public World.FactionScan Scan;

        /// <summary>
        /// <see cref="FactionPart.HostileToAll"/>.
        /// </summary>
        public readonly bool HostileToAll = hostileToAll;

        /// <summary>
        /// <see cref="FactionPart.HostileRow"/>.
        /// </summary>
        public readonly IReadOnlyList<bool> HostileRow = hostileRow;

        /// <summary>
        /// The characters the faction singles out, filled for it, in slot order.
        /// </summary>
        public FactionCharacters Characters;

        /// <summary>
        /// The faction's friendly machines as this publish finds them (reusing the cached list reference when unchanged).
        /// </summary>
        public IReadOnlyList<MachineSnapshot> Machines = [];

        /// <summary>
        /// The part, with the fills made and <paramref name="machines"/> for its friendly machines.
        /// </summary>
        public readonly FactionPart Finish(IReadOnlyList<MachineSnapshot> machines) =>
            new(Faction, Cached with { Scan = Scan }, Characters, HostileToAll, HostileRow, machines);
    }

    /// <summary>
    /// The scratch lists of <see cref="SingledOutByFaction"/>, one of each per thread.
    /// </summary>
    [ThreadStatic]
    static (List<CharacterSnapshot> Sources, List<int> Apart, List<CharacterSnapshot> Singled)? s_singled;

    /// <summary>
    /// The characters whose faction members differ from neutral for <paramref name="pending"/>'s faction, filled for it, in slot order: its
    /// shopkeepers, the sleepers in its buildings, NPCs fighting its characters and wearers with cosmetic overrides, each once.
    /// </summary>
    FactionCharacters SingledOutByFaction(in PendingFaction pending)
    {
        var (sources, apart, singled) = s_singled ??= ([], [], []);
        FindSources(in pending, sources, apart);
        singled.Clear();

        int additions = 0;
        foreach (var source in sources)
        {
            var view = SeenBy(pending.Faction, source);
            var shared = _wearers?.SharedAt(source.Id.Slot);
            if (ReferenceEquals(shared, view)) continue;

            if (shared is null) additions++;
            singled.Add(view);
        }

        return new FactionCharacters(singled.ToArray(), _wearers?.ToStrangers, additions);
    }

    /// <summary>
    /// Only the characters that may differ from the common list need a live faction read. Include wearers once even if several rules apply.
    /// </summary>
    void FindSources(in PendingFaction pending, List<CharacterSnapshot> sources, List<int> apart)
    {
        var faction = pending.Faction;
        sources.Clear();
        AddSources(sources, ShopKeepers(), faction);
        AddSources(sources, SleepersIn(), faction);
        AddSources(sources, Fighters(), faction);
        AddSources(sources, OwnLooks(), faction);

        if (_wearers is { } wearers)
        {
            wearers.PlacesApart(faction, pending.HostileToAll, pending.HostileRow, apart);
            foreach (int place in apart) sources.Add(wearers.Sources[place]);
        }

        if (sources.Count < 2) return;

        sources.Sort(static (a, b) => a.Id.Slot.CompareTo(b.Id.Slot));

        int kept = 1;
        for (int i = 1; i < sources.Count; i++)
        {
            if (sources[i].Id.Slot != sources[kept - 1].Id.Slot) sources[kept++] = sources[i];
        }

        sources.RemoveRange(kept, sources.Count - kept);
    }

    /// <summary>
    /// <paramref name="source"/> filled for <paramref name="faction"/>; factions that see it alike share the copy while there are wearers.
    /// </summary>
    CharacterSnapshot SeenBy(PlayerFaction faction, CharacterSnapshot source)
    {
        var values = _world.ForFaction(source, _facts, faction);
        return _wearers?.View(source, values) ?? values.Of(source);
    }

    /// <summary>
    /// Adds <paramref name="faction"/>'s characters of <paramref name="byFaction"/> to <paramref name="sources"/>.
    /// </summary>
    static void AddSources(List<CharacterSnapshot> sources, Dictionary<int, List<CharacterSnapshot>> byFaction, PlayerFaction faction)
    {
        if (byFaction.TryGetValue(faction.Index, out var list)) sources.AddRange(list);
    }

    /// <summary>
    /// The NPCs in a fight whose target is a human faction's character, by that faction's index (<see cref="World.FoughtFaction"/>: a faction's
    /// <see cref="CharacterSnapshot.FightsPlayer"/> ones), in slot order; made on first use.
    /// </summary>
    Dictionary<int, List<CharacterSnapshot>> Fighters()
    {
        if (_fighters is not null) return _fighters;

        var fighters = new Dictionary<int, List<CharacterSnapshot>>();
        foreach (int slot in _world.Characters.Slots(ColdColumn.InCombat))
        {
            if (Character(slot) is not { IsPlayer: false, InCombat: true } c || _world.FoughtFaction(slot, in _facts) is not { } fought) continue;
            if (!fighters.TryGetValue(fought.Index, out var list)) fighters[fought.Index] = list = [];

            list.Add(c);
        }

        return _fighters = fighters;
    }

    /// <summary>
    /// The human characters that keep a faction shop, by the faction it is open to (<see cref="Trading.TradeSystem.FactionShopOf"/>), in slot order;
    /// made on first use.
    /// </summary>
    Dictionary<int, List<CharacterSnapshot>> ShopKeepers()
    {
        if (_shopKeepers is not null) return _shopKeepers;

        var keepers = new Dictionary<int, List<CharacterSnapshot>>();
        foreach (var human in Humans())
        {
            int faction = Trading.TradeSystem.FactionShopOf(_world, human.Id.Slot);
            if (faction < 0) continue;

            if (!keepers.TryGetValue(faction, out var list)) keepers[faction] = list = [];

            list.Add(human);
        }

        return _shopKeepers = keepers;
    }

    /// <summary>
    /// The human characters with hidden slots, by their own faction, in slot order, while no other faction sees them hidden
    /// (<see cref="World.LocalHiddenSlots"/>; none otherwise); made on first use.
    /// </summary>
    Dictionary<int, List<CharacterSnapshot>> OwnLooks()
    {
        if (_ownLooks is not null) return _ownLooks;

        var looks = new Dictionary<int, List<CharacterSnapshot>>();
        if (!_world.LocalHiddenSlots) return _ownLooks = looks;

        foreach (var human in Humans())
        {
            if (CosmeticWearers.WearerOf(_world, human) is null) continue;

            if (!looks.TryGetValue(human.Faction, out var list)) looks[human.Faction] = list = [];

            list.Add(human);
        }

        return _ownLooks = looks;
    }

    /// <summary>
    /// The human characters with hidden slots while each faction sees them as its relations say (<see cref="World.PvpHiddenSlots"/>); null while
    /// that is off or there are none. Made on first use.
    /// </summary>
    CosmeticWearers? Wearers()
    {
        if (_wearers is not null || !_world.PvpHiddenSlots) return _wearers;

        var made = new CosmeticWearers(_world, Humans(), in _facts);
        return _wearers = made.Sources.Count > 0 ? made : null;
    }

    /// <summary>
    /// The unconscious and sleeping NPCs, by each faction that owns a building round them and is not their own (a faction's
    /// <see cref="CharacterSnapshot.InPlayerBuilding"/> ones), in slot order; made on first use.
    /// </summary>
    Dictionary<int, List<CharacterSnapshot>> SleepersIn()
    {
        if (_sleepersIn is not null) return _sleepersIn;

        var sleepers = new Dictionary<int, List<CharacterSnapshot>>();
        var owners = new List<int>();
        int slots = Math.Min(_bySlot.Length, _world.Characters.HighWater);
        for (int start = 0; start < slots; start += ColumnBits.Word)
        {
            ulong candidates = _world.DownedCandidates(start, Math.Min(ColumnBits.Word, slots - start));
            for (; candidates != 0; candidates &= candidates - 1)
            {
                int slot = start + BitOperations.TrailingZeroCount(candidates);
                if (Character(slot) is not { } sleeper || !_world.IsDownedNpc(slot)) continue;

                AddSleeper(sleepers, owners, sleeper);
            }
        }

        return _sleepersIn = sleepers;
    }

    /// <summary>
    /// Each sleeper is visited once, so duplicate owners can only repeat the last slot of a faction's list.
    /// </summary>
    void AddSleeper(Dictionary<int, List<CharacterSnapshot>> sleepers, List<int> owners, CharacterSnapshot sleeper)
    {
        owners.Clear();
        _world.BuildingOwnersAt(sleeper.Position, owners);
        foreach (int owner in owners)
        {
            if (owner == sleeper.Faction) continue;
            if (!sleepers.TryGetValue(owner, out var list)) sleepers[owner] = list = [];

            if (list.Count == 0 || list[^1] != sleeper) list.Add(sleeper);
        }
    }

    /// <summary>
    /// The machines of the buildings of <paramref name="faction"/> and its allies (<see cref="ProductionSystem.IsFriendlyOwner"/>) and of those marked
    /// for public use (<see cref="Construction.BuildSite.PublicUse"/>), neutral views, in the order of <see cref="PublicMachines"/>: what the
    /// faction's windows list wherever the machines stand. None without a production system. Reads the owners and marks
    /// <see cref="FindMachineOwners"/> found and the relations.
    /// </summary>
    IReadOnlyList<MachineSnapshot> FriendlyMachines(PlayerFaction faction, ProductionSystem? production)
    {
        if (production is null || _machineOwners is not { } owners) return [];

        return _world.FactionParts.FriendlyMachines(_world, faction, production, owners);
    }

    /// <summary>
    /// Finds the owners of <see cref="PublicMachines"/> (<see cref="FactionPartCache.MachineOwners"/>).
    /// </summary>
    void FindMachineOwners(ProductionSystem? production) =>
        _machineOwners ??= _world.FactionParts.MachineOwners(_world, PublicMachines, production);

    /// <summary>
    /// The human characters of the publish, collected via <see cref="ColdColumn.Player"/> instead of scanning all NPCs.
    /// </summary>
    List<CharacterSnapshot> Humans()
    {
        if (_humans is not null) return _humans;

        var humans = new List<CharacterSnapshot>();
        foreach (int slot in _world.Characters.Slots(ColdColumn.Player))
        {
            if (Character(slot) is { IsPlayer: true } c) humans.Add(c);
        }

        return _humans = humans;
    }

    #endregion

    #region Seat parts

    /// <summary>
    /// The current seat's candidate slots. No private snapshots are retained between fills.
    /// </summary>
    [ThreadStatic]
    static List<int>? s_requestedSlots;

    /// <summary>
    /// The seat parts made so far, by <see cref="PlayerSeat.Id"/>.
    /// </summary>
    readonly Dictionary<int, SeatPart> _seats = [];

    /// <summary>
    /// The part of <paramref name="seat"/>: made on first request, once for the publish. It holds the seat's views and only the characters it
    /// singles out (<see cref="SeatPart.Characters"/>), not every character per seat.
    /// </summary>
    public SeatPart SeatOf(PlayerSeat seat)
    {
        if (_seats.TryGetValue(seat.Id, out var part)) return part;

        PrepareSeats([seat]);
        return _seats[seat.Id];
    }

    /// <summary>
    /// The characters any made seat part of <paramref name="faction"/> selects or inspects, in slot order, each as the first seat that has it filled
    /// it: read only the members of <see cref="OverlayUnits.Details"/> from them, which the character and the faction decide, so they are the same
    /// whichever seat's copy this is. What a send puts in the faction's overlay once, for all its seats (docs/replication.md "Zone chunks and overlays").
    /// </summary>
    public IReadOnlyList<CharacterSnapshot> DetailsOf(PlayerFaction faction) =>
        CollectDetails(_seats.Values.Where(p => p.FactionIndex == faction.Index));

    /// <summary>
    /// Capture membership while seats are stable. Preserve insertion order including parts made earlier in this publish.
    /// </summary>
    internal SeatPart[] DetailSeats() => [.. _seats.Values];

    /// <summary>
    /// Merge only the frozen character lists. The encoding worker must never dereference a live player seat.
    /// </summary>
    internal static IReadOnlyList<CharacterSnapshot> CollectDetails(IEnumerable<SeatPart> seats)
    {
        SeatPart? first = null;
        SortedDictionary<int, CharacterSnapshot>? bySlot = null;
        foreach (var part in seats)
        {
            if (first is null)
            {
                first = part;
                continue;
            }

            if (bySlot is null)
            {
                bySlot = [];
                AddSelectedOrInspected(bySlot, first.Characters);
            }

            AddSelectedOrInspected(bySlot, part.Characters);
        }

        if (bySlot is not null) return bySlot.Count == 0 ? [] : [.. bySlot.Values];
        return first is null ? [] : DetailsOf(first);
    }

    /// <summary>
    /// A solo player usually asks for details of every singled-out character. Their frozen array is already in slot order.
    /// </summary>
    internal static IReadOnlyList<CharacterSnapshot> DetailsOf(SeatPart seat)
    {
        var characters = seat.Sources;
        int count = 0;
        foreach (var c in characters)
        {
            if (c.Selected || c.Inspected) count++;
        }

        if (count == characters.Length) return characters;
        if (count == 0) return [];

        var selected = new CharacterSnapshot[count];
        int i = 0;
        foreach (var c in characters)
        {
            if (c.Selected || c.Inspected) selected[i++] = c;
        }

        return selected;
    }

    /// <summary>
    /// Adds every selected or inspected character from <paramref name="characters"/> to <paramref name="bySlot"/>, keeping the first seen per slot.
    /// </summary>
    static void AddSelectedOrInspected(SortedDictionary<int, CharacterSnapshot> bySlot, IReadOnlyList<CharacterSnapshot> characters)
    {
        for (int i = 0; i < characters.Count; i++)
        {
            var c = characters[i];
            if (c.Selected || c.Inspected) bySlot.TryAdd(c.Id.Slot, c);
        }
    }

    /// <summary>
    /// Makes the parts of <paramref name="seats"/> that are not made yet: each seat's facts and views run in parallel on the world's workers
    /// (dialogue dry-run dice and seat view caches are thread-safe), then the fills of every character any of them singles out run together on the
    /// workers.
    /// </summary>
    public void PrepareSeats(IReadOnlyCollection<PlayerSeat> seats)
    {
        var wanted = seats.Where(s => !_seats.ContainsKey(s.Id))
            .DistinctBy(static s => s.Id)
            .ToArray();

        PrepareNewSeats(wanted);
    }

    /// <summary>
    /// Capture walks the roster once, so the first batch already contains distinct seats. Earlier requests may have populated some parts.
    /// </summary>
    internal void PrepareRoster(IReadOnlyList<PlayerSeat> seats)
    {
        if (_seats.Count == 0) PrepareNewSeats(seats);
        else PrepareSeats(seats);
    }

    /// <summary>
    /// Build a unique batch and publish it only after every character has been filled.
    /// </summary>
    void PrepareNewSeats(IReadOnlyList<PlayerSeat> wanted)
    {
        if (wanted.Count == 0) return;

        var pending = new SeatPart[wanted.Count];
        _world.PrepareSeatViewBatch(_censuses);
        try
        {
            _world.ParallelFor(wanted.Count, World.ParallelFromJobs, i => pending[i] = StartSeat(wanted[i]));
        }
        finally
        {
            _world.EndSeatViewBatch();
        }

        FillSingled(pending);

        _seats.EnsureCapacity(_seats.Count + pending.Length);
        foreach (var made in pending) _seats[made.Seat.Id] = made;
    }

    /// <summary>
    /// A seat's part up to its characters' fills: what its viewer reads of the world, its views and the characters it singles out.
    /// </summary>
    SeatPart StartSeat(PlayerSeat seat)
    {
        var viewer = _world.Players.ViewOf(seat);
        var vf = _world.ViewerFactsOf(viewer, _world.TradeOf(seat));
        var machines = _world.ShownMachines(PublicMachines, viewer.ShownMachines, viewer.Faction);
        var views = _world.SeatViewsOf(in vf, machines, _facts.Combat);
        var koAttacker = vf.KoSlot >= 0 ? _world.Characters.IdOf(vf.KoSlot) : CharacterId.None;

        return new SeatPart(seat, in views, SingledOutBy(in vf), [.. viewer.ShownMachines], koAttacker, in vf);
    }

    /// <summary>
    /// Fills the singled-out characters of <paramref name="pending"/> for their seats, a slot's characters for all the seats that single it out
    /// together on one worker (<see cref="World.ForViewers"/>: what the seats of a faction who look at it alike have in common is filled once).
    /// </summary>
    void FillSingled(SeatPart[] pending)
    {
        var groups = _world.SeatFills;
        groups.Begin(_bySlot.Length);
        for (int i = 0; i < pending.Length; i++)
        {
            var characters = pending[i].Sources;
            for (int k = 0; k < characters.Length; k++) groups.Add(characters[k].Id.Slot, i, k);
        }

        if (groups.Count == 0) return;

        var destinations = groups.Destinations(PublishSerial);
        _world.ParallelFor(groups.Count, World.ParallelFromJobs, g => FillSlot(pending, groups[g], destinations));
    }

    /// <summary>
    /// Replaces each public source with its viewer's copy. One job owns every destination for this slot.
    /// </summary>
    void FillSlot(SeatPart[] pending, List<(int Seat, int Place)> asked, SeatSnapshotBuffer destinations)
    {
        var (first, place) = asked[0];
        var source = pending[first].Sources[place];

        // For just two different factions, skip grouping even if the talk views might match.
        bool separatePair = asked.Count == 2 && pending[first].Facts.Viewer.Faction != pending[asked[1].Seat].Facts.Viewer.Faction;
        if (asked.Count == 1 || separatePair)
        {
            foreach (var (index, destination) in asked)
            {
                var seat = pending[index];
                seat.Sources[destination] = _world.ForViewer(source, _facts, in seat.Facts, destinations);
            }
            return;
        }

        _world.ForViewers(source, _facts, new SlotViewers(pending, asked), destinations);
    }

    /// <summary>
    /// One worker owns these destinations until it finishes the slot. Read the original facts and fill the seat arrays directly.
    /// </summary>
    readonly struct SlotViewers(SeatPart[] pending, List<(int Seat, int Place)> asked) : World.IViewerGroup
    {
        /// <summary>
        /// Number of seats asking for this character.
        /// </summary>
        public int Count => asked.Count;

        /// <summary>
        /// The viewer's facts from the parallel seat pass.
        /// </summary>
        public ref readonly World.ViewerFacts Facts(int index) => ref pending[asked[index].Seat].Facts;

        /// <summary>
        /// The seat's place for the character, initially its public source.
        /// </summary>
        public ref CharacterSnapshot this[int index]
        {
            get
            {
                var (seat, place) = asked[index];
                return ref pending[seat].Sources[place];
            }
        }
    }

    /// <summary>
    /// The public characters the viewer of <paramref name="vf"/> singles out, in slot order: whoever its seat members can differ for.
    /// </summary>
    CharacterSnapshot[] SingledOutBy(in World.ViewerFacts vf)
    {
        var viewer = vf.Viewer;
        var slots = s_requestedSlots ??= [];
        slots.Clear();

        foreach (var id in viewer.Selection) Take(id);
        Take(viewer.Inspected);
        Take(vf.Pointed);
        Take(viewer.OpenLoot);
        foreach (var id in viewer.InventoryShown) Take(id);

        // Includes the NPCs the held Highlight key outlines, whose talk facts the outline colours read.
        foreach (var fact in vf.Talk.Facts) Take(fact.Character);
        if (vf.Trade is { HoldsCustomer: true } trade) Take(trade.Customer);

        if (slots.Count == 0) return [];

        SortedIndices.SortUnique(slots);
        var characters = new CharacterSnapshot[slots.Count];
        for (int i = 0; i < slots.Count; i++) characters[i] = _bySlot[slots[i]]!;

        return characters;

        void Take(CharacterId id)
        {
            if (!id.IsNone && Character(id.Slot)?.Id == id) slots.Add(id.Slot);
        }
    }

    #endregion

    #region Snapshots of a seat

    /// <summary>
    /// The snapshot <paramref name="seat"/> would see as the first player does (<see cref="World.Snapshot"/>), built from the parts with every
    /// character filled for it: the reference a replica's rebuild is compared with. O(characters) a call; not for a tick's use.
    /// </summary>
    public WorldSnapshot FullFor(PlayerSeat seat)
    {
        var faction = FactionOf(seat.Faction);
        var part = SeatOf(seat);
        var facts = part.Facts;
        var characters = new List<CharacterSnapshot>(Characters.Count);

        foreach (var c in Characters) characters.Add(_world.ForViewer(c, _facts, in facts));

        return Snapshot.WithViewer(in faction.Fields, in part.Fields) with { Characters = characters };
    }

    /// <summary>
    /// The snapshot <paramref name="seat"/> sees as a replica rebuilds it from the parts it is sent: the public characters, the characters the
    /// faction and the seat single out, the faction's and seat's views, and the derived members worked out from the faction's relation row and
    /// the seat's knock-out member (<see cref="SnapshotDerive"/>). Equal to <see cref="FullFor"/>. O(characters) a call.
    /// </summary>
    public WorldSnapshot ComposeFor(PlayerSeat seat)
    {
        var faction = FactionOf(seat.Faction);
        var part = SeatOf(seat);
        var bySeat = part.Characters.ToDictionary(static c => c.Id.Slot);
        var byFaction = faction.Characters.ToDictionary(static c => c.Id.Slot);
        var details = DetailsOf(seat.Faction).ToDictionary(static c => c.Id.Slot);
        var characters = new List<CharacterSnapshot>(Characters.Count);

        foreach (var c in Characters)
        {
            var rebuilt = bySeat.TryGetValue(c.Id.Slot, out var own)
                ? Composed(c, own, details)
                : byFaction.GetValueOrDefault(c.Id.Slot)?.Copy() ?? c.CloneNeutral();
            SnapshotDerive.Apply(rebuilt, faction, part);
            characters.Add(rebuilt);
        }

        return Snapshot.WithViewer(in faction.Fields, in part.Fields) with { Characters = characters };
    }

    /// <summary>
    /// The public character <paramref name="pub"/> as a replica composes it for a seat that singles it out as <paramref name="own"/> does: the seat's
    /// members of <see cref="OverlayUnits.Seat"/> and, when the seat selects or inspects it, the faction's <paramref name="details"/> (by slot).
    /// </summary>
    static CharacterSnapshot Composed(CharacterSnapshot pub, CharacterSnapshot own, Dictionary<int, CharacterSnapshot> details)
    {
        var c = pub.Copy();
        foreach (var unit in OverlayUnits.Seat.Units) unit.Copy(own, c);

        if (own.Selected || own.Inspected)
        {
            foreach (var unit in OverlayUnits.Details.Units) unit.Copy(details[c.Id.Slot], c);
        }

        return c;
    }

    /// <summary>
    /// Every character as <paramref name="seat"/>'s own publish would fill it (the single fill of <see cref="World.Player"/>'s publish, for that
    /// seat's viewer), each a new object: the reference <see cref="FullFor"/> and <see cref="ComposeFor"/> are checked against, since it does not go
    /// through the public copies they are made from. O(characters) a call, and allocating; for checks only.
    /// </summary>
    public IReadOnlyList<CharacterSnapshot> ReferenceCharactersFor(PlayerSeat seat)
    {
        var facts = SeatOf(seat).Facts;
        var characters = new List<CharacterSnapshot>(Characters.Count);

        foreach (var c in Characters) characters.Add(_world.FillFrom(c.Id.Slot, _facts, in facts));

        return characters;
    }

    #endregion
}
