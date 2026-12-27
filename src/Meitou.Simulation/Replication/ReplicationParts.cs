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
    /// What <see cref="CountFactions"/> counted, by faction (null: not asked; <see cref="FactionOf"/> counts the one faction it makes).
    /// </summary>
    Dictionary<PlayerFaction, FactionCensus>? _censuses;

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
    /// The unconscious and sleeping NPCs of the publish with the owners of the buildings round them, made on first use.
    /// </summary>
    List<(CharacterSnapshot Character, List<int> Owners)>? _downed;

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
    /// Counts the squads and characters of <paramref name="factions"/> in one pass each, for the parts <see cref="PrepareFactions"/> and
    /// <see cref="FactionOf"/> make next.
    /// </summary>
    public void CountFactions(IEnumerable<PlayerFaction> factions) => _censuses = FactionCensus.Of(_world, factions);

    /// <summary>
    /// Makes the parts of <paramref name="factions"/> that are not made yet, one per <see cref="PlayerFaction.Index"/>: each faction's views whose
    /// makers keep caches one after the other, in order, as one batch (<see cref="StartFactions"/>), then what the factions' other members are made
    /// from alike (<see cref="MakeShared"/>), then each faction's views that only read, its characters and its friendly machines
    /// (<see cref="FinishFaction"/>) on the world's workers, a faction's by one worker, while the calling thread waits (fewer than
    /// <see cref="World.ParallelFromJobs"/> factions: on the calling thread, in order). A worker reads the tick's state and writes its faction's
    /// pending part alone, and the parts are put together here in the order given, so the result is the same whatever the thread count. A faction's
    /// machines are the list it was handed at the publish before while they are the same views (<see cref="FactionPartCache"/>). Called on the
    /// thread that ticks the world, between ticks.
    /// </summary>
    internal void PrepareFactions(IReadOnlyCollection<PlayerFaction> factions)
    {
        var pending = StartFactions(factions);
        if (pending.Length == 0) return;

        var production = MakeShared();

        _world.ParallelFor(pending.Length, World.ParallelFromJobs, i => FinishFaction(pending[i], production));

        var kept = _world.FactionParts;
        _factions.EnsureCapacity(_factions.Count + pending.Length);

        foreach (var made in pending) _factions[made.Faction.Index] = made.Finish(kept.KeepMachines(made.Faction.Index, made.Machines));
    }

    /// <summary>
    /// The parts of the factions of <paramref name="factions"/> that have none yet, up to their views and relation rows
    /// (<see cref="World.CachedFactionViewsOf"/>). Shared batch inputs (standing crafting stations, market settlements, research benches, plot
    /// outposts) are prepared once on the tick thread, then each faction's views run in parallel on the world's workers.
    /// </summary>
    PendingFaction[] StartFactions(IReadOnlyCollection<PlayerFaction> factions)
    {
        var wanted = factions.Where(f => !_factions.ContainsKey(f.Index)).DistinctBy(static f => f.Index).ToArray();
        var pending = new PendingFaction[wanted.Length];
        if (wanted.Length == 0) return pending;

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

        return pending;
    }

    /// <summary>
    /// A faction's part up to what runs on the workers: its census, its views whose makers keep caches and its relation row.
    /// </summary>
    PendingFaction StartFaction(PlayerFaction faction)
    {
        var census = _censuses is not null && _censuses.TryGetValue(faction, out var counted) ? counted : FactionCensus.Of(_world, [faction])[faction];
        var views = _world.CachedFactionViewsOf(faction, census);
        var relations = _facts.Population?.Relations;
        bool hostileToAll = relations is null || faction.Index < 0;
        IReadOnlyList<bool> hostileRow = hostileToAll ? [] : _world.HostileRowOf(faction, relations!);

        return new PendingFaction(faction, census, views, hostileToAll, hostileRow);
    }

    /// <summary>
    /// Living player character slots grouped by faction index, built once per capture in <see cref="MakeShared"/> so faction scans do not rescan
    /// all player characters per faction.
    /// </summary>
    Dictionary<int, List<int>>? _playerSlotsByFaction;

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
        _ = PlayerSlotsByFaction();
        _ = ShopKeepers();
        _ = SleepersIn();
        _ = Fighters();
        _ = OwnLooks();
        _ = Wearers();

        return production;
    }

    /// <summary>
    /// Groups living player character slots by faction index in a single pass over <see cref="ColdColumn.Player"/>.
    /// </summary>
    Dictionary<int, List<int>> PlayerSlotsByFaction()
    {
        if (_playerSlotsByFaction is not null) return _playerSlotsByFaction;

        var table = _world.Characters;
        var prev = table.Previous;
        var next = table.Next;
        var roster = _world.Players;
        var byFaction = new Dictionary<int, List<int>>(roster.Factions.Count);
        int fallbackFaction = roster.Factions[0].Index;
        foreach (int slot in table.Slots(ColdColumn.Player))
        {
            if ((!prev[slot].Alive && !next[slot].Alive) || table.Cold(slot) is not { IsPlayer: true } cold) continue;

            int faction = roster.Of(cold.Faction)?.Index ?? fallbackFaction;
            if (!byFaction.TryGetValue(faction, out var list)) byFaction[faction] = list = [];
            list.Add(slot);
        }

        return _playerSlotsByFaction = byFaction;
    }

    /// <summary>
    /// Makes the views of <paramref name="pending"/>'s faction that only read (<see cref="World.ScanFaction"/>, with a tutorial scratch of its own)
    /// and puts them in its views, fills the characters it singles out and picks its friendly machines; run by one worker for a faction, beside
    /// the other factions'. It reads the tick's state as the publish's own fills do (<see cref="World.ForFaction"/>), the publish's characters,
    /// the relations, the faction's census and what <see cref="MakeShared"/> made, and writes <paramref name="pending"/> alone: no cache, no
    /// shared list, no mod, no <see cref="World.ParallelFor(int, System.Action{int})"/> (the pool is not reentrant).
    /// </summary>
    void FinishFaction(PendingFaction pending, ProductionSystem? production)
    {
        var scan = _world.ScanFaction(pending.Faction, pending.Census, s_tutorialScratch ??= new World.TutorialScratch(), _playerSlotsByFaction);
        pending.Views = World.WithScan(pending.Views, in scan);
        pending.Characters = SingledOutByFaction(pending);
        pending.Machines = FriendlyMachines(pending.Faction, production);
    }

    /// <summary>
    /// A faction's part while its views that only read are made, its characters filled and its machines picked.
    /// </summary>
    sealed class PendingFaction(PlayerFaction faction, FactionCensus census, WorldSnapshot views, bool hostileToAll, IReadOnlyList<bool> hostileRow)
    {
        /// <summary>
        /// The faction.
        /// </summary>
        public PlayerFaction Faction { get; } = faction;

        /// <summary>
        /// The faction's squads and heads as the send counted them.
        /// </summary>
        public FactionCensus Census { get; } = census;

        /// <summary>
        /// The faction's views: those whose makers keep caches (<see cref="World.CachedFactionViewsOf"/>), then with those that only read put in
        /// (<see cref="FinishFaction"/>).
        /// </summary>
        public WorldSnapshot Views { get; set; } = views;

        /// <summary>
        /// <see cref="FactionPart.HostileToAll"/>.
        /// </summary>
        public bool HostileToAll { get; } = hostileToAll;

        /// <summary>
        /// <see cref="FactionPart.HostileRow"/>.
        /// </summary>
        public IReadOnlyList<bool> HostileRow { get; } = hostileRow;

        /// <summary>
        /// The characters the faction singles out, filled for it, in slot order.
        /// </summary>
        public IReadOnlyList<CharacterSnapshot> Characters { get; set; } = [];

        /// <summary>
        /// The faction's friendly machines as this publish finds them (reusing the cached list reference when unchanged).
        /// </summary>
        public IReadOnlyList<MachineSnapshot> Machines { get; set; } = [];

        /// <summary>
        /// The part, with the fills made and <paramref name="machines"/> for its friendly machines.
        /// </summary>
        public FactionPart Finish(IReadOnlyList<MachineSnapshot> machines) => new(Faction, Views, Characters, HostileToAll, HostileRow, machines);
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
    IReadOnlyList<CharacterSnapshot> SingledOutByFaction(PendingFaction pending)
    {
        var (sources, apart, singled) = s_singled ??= ([], [], []);
        FindSources(pending.Faction, sources);
        singled.Clear();

        if (_wearers is not { } wearers)
        {
            foreach (var source in sources) singled.Add(SeenBy(pending.Faction, source));
            return singled.ToArray();
        }

        wearers.PlacesApart(pending.Faction, pending.HostileToAll, pending.HostileRow, apart);
        if (sources.Count == 0 && apart.Count == 0) return wearers.ToStrangers;

        bool asStranger = AddWithWearers(pending.Faction, sources, wearers, apart, singled);
        return asStranger ? wearers.ToStrangers : singled.ToArray();
    }

    /// <summary>
    /// Fills <paramref name="sources"/> with the public characters <paramref name="faction"/> singles out besides the wearers, in slot order, each
    /// once.
    /// </summary>
    void FindSources(PlayerFaction faction, List<CharacterSnapshot> sources)
    {
        sources.Clear();
        AddSources(sources, ShopKeepers(), faction);
        AddSources(sources, SleepersIn(), faction);
        AddSources(sources, Fighters(), faction);
        AddSources(sources, OwnLooks(), faction);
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
    /// Merges <paramref name="sources"/> and every one of <paramref name="wearers"/> into <paramref name="singled"/> by slot, filled for
    /// <paramref name="faction"/>: the sources and the wearers in the places <paramref name="apart"/> asked one by one, the others as strangers see
    /// them. Returns whether that is the strangers' list again.
    /// </summary>
    bool AddWithWearers(PlayerFaction faction, List<CharacterSnapshot> sources, CosmeticWearers wearers, List<int> apart,
        List<CharacterSnapshot> singled)
    {
        int next = 0, asked = 0;
        bool asStranger = true;
        for (int place = 0; place < wearers.Sources.Count; place++)
        {
            var wearer = wearers.Sources[place];
            for (; next < sources.Count && sources[next].Id.Slot < wearer.Id.Slot; next++) AddOther(sources[next]);
            while (asked < apart.Count && apart[asked] < place) asked++;

            bool isSource = next < sources.Count && sources[next].Id.Slot == wearer.Id.Slot;
            if (isSource) next++;

            bool ask = isSource || asked < apart.Count && apart[asked] == place;
            var view = ask ? SeenBy(faction, wearer) : wearers.ToStrangers[place];
            asStranger &= ReferenceEquals(view, wearers.ToStrangers[place]);
            singled.Add(view);
        }

        for (; next < sources.Count; next++) AddOther(sources[next]);
        return asStranger;

        void AddOther(CharacterSnapshot source)
        {
            singled.Add(SeenBy(faction, source));
            asStranger = false;
        }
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
        foreach (var (sleeper, owners) in Downed())
        {
            for (int i = 0; i < owners.Count; i++)
            {
                int owner = owners[i];
                if (owner == sleeper.Faction) continue;

                bool seen = false;
                for (int j = 0; j < i; j++)
                    if (owners[j] == owner) { seen = true; break; }
                if (seen) continue;

                if (!sleepers.TryGetValue(owner, out var list)) sleepers[owner] = list = [];

                list.Add(sleeper);
            }
        }

        return _sleepersIn = sleepers;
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

    /// <summary>
    /// The unconscious and sleeping NPCs, each with the owners of the complete buildings with doors round it (found in one pass over the buildings
    /// for every faction at once).
    /// </summary>
    List<(CharacterSnapshot Character, List<int> Owners)> Downed()
    {
        if (_downed is not null) return _downed;

        var downed = new List<(CharacterSnapshot, List<int>)>();
        var scratch = new List<int>();
        for (int slot = 0; slot < _bySlot.Length; slot++)
        {
            if (!_world.MayBeDowned(slot) || Character(slot) is not { } c || !_world.IsDownedNpc(slot)) continue;

            scratch.Clear();
            _world.BuildingOwnersAt(c.Position, scratch);
            if (scratch.Count > 0) downed.Add((c, [.. scratch]));
        }

        return _downed = downed;
    }

    #endregion

    #region Seat parts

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
        CollectDetails(_seats.Values.Where(p => p.Seat.Faction.Index == faction.Index));

    /// <summary>
    /// Capture membership while seats are stable. Preserve insertion order including parts made earlier in this publish.
    /// </summary>
    internal ILookup<int, SeatPart> DetailSeats() => _seats.Values.ToLookup(static p => p.Seat.Faction.Index);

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
        if (first is null) return [];

        List<CharacterSnapshot>? list = null;
        foreach (var c in first.Characters)
        {
            if (c.Selected || c.Inspected) (list ??= []).Add(c);
        }

        return list is null ? [] : list;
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
        var wanted = seats.Where(s => !_seats.ContainsKey(s.Id)).DistinctBy(static s => s.Id).ToArray();
        if (wanted.Length == 0) return;

        var pending = new PendingSeat[wanted.Length];
        _world.PrepareSeatViewBatch(_censuses);
        try
        {
            _world.ParallelFor(wanted.Length, World.ParallelFromJobs, i => pending[i] = StartSeat(wanted[i]));
        }
        finally
        {
            _world.EndSeatViewBatch();
        }

        FillSingled(pending);

        _seats.EnsureCapacity(_seats.Count + pending.Length);
        foreach (var made in pending) _seats[made.Seat.Id] = made.Finish();
    }

    /// <summary>
    /// A seat's part up to its characters' fills: what its viewer reads of the world, its views and the characters it singles out.
    /// </summary>
    PendingSeat StartSeat(PlayerSeat seat)
    {
        var viewer = _world.Players.ViewOf(seat);
        var vf = _world.ViewerFactsOf(viewer, _world.TradeOf(seat));
        var machines = _world.ShownMachines(PublicMachines, viewer.ShownMachines);
        var views = _world.SeatViewsOf(in vf, machines, _facts.Combat);
        var koAttacker = vf.KoSlot >= 0 ? _world.Characters.IdOf(vf.KoSlot) : CharacterId.None;

        return new PendingSeat(seat, vf, views, SingledOutBy(in vf), [.. viewer.ShownMachines], koAttacker);
    }

    /// <summary>
    /// Fills the singled-out characters of <paramref name="pending"/> for their seats, a slot's characters for all the seats that single it out
    /// together on one worker (<see cref="World.ForViewers"/>: what the seats of a faction who look at it alike have in common is filled once).
    /// </summary>
    void FillSingled(PendingSeat[] pending)
    {
        var bySlot = new Dictionary<int, List<(PendingSeat Seat, int Place)>>(pending.Sum(static s => s.Sources.Length));

        foreach (var seat in pending)
        {
            for (int k = 0; k < seat.Sources.Length; k++)
            {
                int slot = seat.Sources[k].Id.Slot;
                if (!bySlot.TryGetValue(slot, out var list)) bySlot[slot] = list = [];

                list.Add((seat, k));
            }
        }

        var groups = bySlot.Values.ToArray();
        _world.ParallelFor(groups.Length, World.ParallelFromJobs, g => FillSlot(groups[g]));
    }

    /// <summary>
    /// Fills one slot's character for each of the seats of <paramref name="asked"/> (each a seat and the place of the character in its sources).
    /// </summary>
    void FillSlot(List<(PendingSeat Seat, int Place)> asked)
    {
        var source = asked[0].Seat.Sources[asked[0].Place];
        if (asked.Count == 1)
        {
            var (seat, place) = asked[0];
            seat.Filled[place] = _world.ForViewer(source, _facts, in seat.Facts);
            return;
        }

        var viewers = asked.Select(static a => a.Seat.Facts).ToArray();
        var filled = new CharacterSnapshot[asked.Count];

        _world.ForViewers(source, _facts, viewers, filled);

        for (int k = 0; k < asked.Count; k++) asked[k].Seat.Filled[asked[k].Place] = filled[k];
    }

    /// <summary>
    /// A seat's part while its characters are being filled.
    /// </summary>
    sealed class PendingSeat(PlayerSeat seat, World.ViewerFacts facts, WorldSnapshot views, CharacterSnapshot[] sources, string[] shownMachines,
        CharacterId koAttacker)
    {
        /// <summary>
        /// The seat.
        /// </summary>
        public PlayerSeat Seat { get; } = seat;

        /// <summary>
        /// What the seat's viewer read of the world.
        /// </summary>
        public readonly World.ViewerFacts Facts = facts;

        /// <summary>
        /// The public characters the seat singles out, in slot order.
        /// </summary>
        public CharacterSnapshot[] Sources { get; } = sources;

        /// <summary>
        /// The characters of <see cref="Sources"/> filled for the seat, by place.
        /// </summary>
        public CharacterSnapshot[] Filled { get; } = new CharacterSnapshot[sources.Length];

        /// <summary>
        /// The part, with the fills made.
        /// </summary>
        public SeatPart Finish() => new(Seat, views, Filled, shownMachines, koAttacker) { Facts = Facts };
    }

    /// <summary>
    /// The public characters the viewer of <paramref name="vf"/> singles out, in slot order: whoever its seat members can differ for.
    /// </summary>
    CharacterSnapshot[] SingledOutBy(in World.ViewerFacts vf)
    {
        var viewer = vf.Viewer;
        var ids = new List<CharacterId>(viewer.Selection) { viewer.Inspected, vf.Pointed, viewer.OpenLoot };
        ids.AddRange(viewer.InventoryShown);
        ids.AddRange(vf.Talk.Characters);   // with the NPCs the held Highlight key outlines, whose talk facts the outline colours read
        if (vf.Trade is { HoldsCustomer: true } trade) ids.Add(trade.Customer);

        var slots = new SortedDictionary<int, CharacterSnapshot>();
        foreach (var id in ids)
        {
            if (id.IsNone || Character(id.Slot) is not { } c || c.Id != id) continue;

            slots[id.Slot] = c;
        }

        return [.. slots.Values];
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

        return Snapshot.WithViewer(faction.Views, part.Views) with { Characters = characters };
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

        return Snapshot.WithViewer(faction.Views, part.Views) with { Characters = characters };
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
