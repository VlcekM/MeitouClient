using System.Globalization;
using System.Collections.Concurrent;
using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.World;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Population;

/// <summary>
/// What fills a wild site: the homeless squads of an area sector (6.2) or the roaming pool of a nest (6.3).
/// </summary>
public enum WildKind : byte
{
    /// <summary>
    /// An area sector's homeless squads (6.2).
    /// </summary>
    Sector,
    /// <summary>
    /// A nest's roaming pool (6.3).
    /// </summary>
    Nest
}

/// <summary>
/// A nest standing in the world as a town: its wild site's index and its centre (X/Z).
/// </summary>
public readonly record struct PlacedNest(int Site, Vector2 Centre);

/// <summary>
/// A place in the wild that gets squads while its zone is active: an area sector (one zone cell and its BIOME_GROUP) or a nest of a biome group.
/// <see cref="Spots"/> are the seeded candidate centres of a nest (the first walkable one is used when it loads); a sector has none.
/// <see cref="SaveInstance"/> is the town-list entry of a nest that came from a save (its one spot is the saved position). <see cref="Key"/> keys a
/// nest's squads: its layout roll's, or for a saved nest no roll gives, its entry's (so a nest makes the same squads whatever its index).
/// </summary>
public sealed record WildSite(int Index, WildKind Kind, ZoneCoordinate Zone, int Group, TownData? Nest, int Faction, IReadOnlyList<Vector2> Spots,
    string? SaveInstance = null, ulong Key = 0)
{
    /// <summary>
    /// A sector an area patch took its cell from (docs/game/map-patches.md): out of its zone's sites, it loads no more and refills nothing; its squads
    /// in the world stay and count where they stand until its zone unloads.
    /// </summary>
    public bool Retired { get; init; }

    /// <summary>
    /// Original spot of a relocated nest, used to match its seeded layout roll after a reload.
    /// </summary>
    internal Vector2? OriginalSpot { get; init; }

    /// <summary>
    /// The saved horizontal coordinates of the original spot.
    /// </summary>
    internal const string OriginalX = "meitou nest origin x", OriginalZ = "meitou nest origin z";

    /// <summary>
    /// A saved nest's original spot if it moved.
    /// </summary>
    internal static Vector2? OriginOf(Saving.SavedNest nest)
    {
        var values = nest.State.Floats;
        return values.TryGetValue(OriginalX, out float x) && values.TryGetValue(OriginalZ, out float z) ? new Vector2(x, z) : null;
    }
}

/// <summary>
/// The wild population (docs/game/factions-squads-towns.md 6.2, 6.3): homeless squads of the area sectors and the animals (and camps) of the nests.
/// Runs only when <see cref="PopulationData.Biomes"/> is set.
/// <list type="bullet">
/// <item><b>Sectors</b> (6.2; patrols and the area tick's refill in <c>PopulationHomeless.cs</c>). Every zone cell is a sector of its BIOME_GROUP.
/// When its zone activates it gets ceil(P x <c>homeless spawn amount</c>) squads: what the original's area tick reaches for a sector loaded alone (it
/// spawns while the island's population is below P x the sum of the amounts and the sector's own count below its share; with one sector that stops at
/// the ceiling), but no more than the island's room (<see cref="IslandRoom"/>: the sum over its loaded sectors less their squads and the save's
/// homeless squads in them). The counters a and b and the "town nearby" halving are not modelled (engine choice). Template weights are 6.2's
/// homeless branch, <c>max(0, v0 - k x count)</c> with k = (sum of v0) / (P x amount) and the counts of this
/// sector's own picks; world-state gated templates are skipped. The spot: a random point of the sector, pushed out of the nearest town to twice its
/// radius and out of other towns of another faction to their radius, clear of players (<see cref="PatrolClearance"/>), walkable, terrain
/// no lower than <see cref="SpawnFloor"/>; 40 tries (the original's 4 rounds of 10), else that squad is not
/// made. A sector whose nearest town is the player's makes none, nor does one a town stands in, nor one whose own town is a nest with roaming
/// squads.</item>
/// <item><b>Nests</b> (6.3). The original adds one nest per area tick until a group has <c>num nests</c> x the nests multiplier; here the layout is
/// made at once from the world seed (engine choice; the end state is the same count): each nest's TOWN is a weighted pick from the group's
/// <c>nests</c> (v0, 0 as 100, the TOWN's <c>world state</c> gate), its place a seeded cell of the group's area no town stands in and without a
/// town of its own (any cell once 10 draws a nest found none), with candidate spots away from placed towns and on terrain no lower than
/// <see cref="SpawnFloor"/>, or for groups with <c>nests at fixed markers only</c> one of the placed
/// NEST_MARKER towns of the area. When its zone activates the nest fills its roaming pool to its pool's floor(<c>pop2</c>) members (0.7 x
/// <c>nest resident population</c> at first; <c>PopulationPools.cs</c>) from the TOWN's <c>roaming squads</c> (weight max(0, v0 - count), k = 1;
/// an entry whose expected size passes the free capacity is skipped, unless the pool is empty and more than 4 are free), the squads wandering round
/// the nest. While loaded it tops up one squad per look and can be wiped out for good (<c>PopulationPools.cs</c>).</item>
/// <item><b>Saves</b> (docs/formats/save.md "Nests", "Wild and nest platoons"): a loaded save's nests are the layout's first (at their saved places),
/// the seeded roll (with the seed the save restores) only tops each group up to its count, leaving out the rolls whose nests the save holds, so a
/// Meitou save (which writes only the nests that have loaded) loads with its other nests where they were. The save's wild platoons stay as
/// themselves: a nest's counts its members against the nest's pool, a homeless one counts as one of its sector's squads (the sector its position is
/// in), so a site makes only the rest.</item>
/// <item><b>Loading</b> follows the towns: the same zone gate, the same unload grace; the squads are built on the population thread and taken in at a
/// tick boundary; on unload they are removed. Every roll is keyed by the world seed and the sector's zone or the nest's index and the squad's number,
/// never by the tick, so a reload makes the same squads (their spots can differ when the player stands elsewhere).</item>
/// </list>
/// </summary>
public sealed partial class PopulationSystem
{
    #region Wild sites and their state

    /// <summary>
    /// The wild squads built on the build thread, waiting to be taken in.
    /// </summary>
    readonly ConcurrentQueue<BuiltWild> _builtWild = new();
    /// <summary>
    /// The wild sites of the world's biome map (null: not laid out yet, or no biome data).
    /// </summary>
    List<WildSite>? _wildSites;
    /// <summary>
    /// Each wild site's state, by wild site.
    /// </summary>
    SiteState[] _wildStates = [];

    /// <summary>
    /// The wild sites a squad belongs to, maintained even when a sector refiles its residents.
    /// </summary>
    readonly WildSquadSites _wildMembership = new();

    /// <summary>
    /// The wild sites by the zone they are in.
    /// </summary>
    readonly Dictionary<ZoneCoordinate, List<int>> _wildByZone = [];
    /// <summary>
    /// The wild sites loaded or loading, in index order.
    /// </summary>
    readonly SortedSet<int> _wildLoaded = [];
    /// <summary>
    /// A scratch list of wild sites for <see cref="StepWild"/>.
    /// </summary>
    readonly List<int> _wildBuffer = [];

    /// <summary>
    /// The squads an unloaded wild site keeps as their characters (the Meitou <see cref="KeepWild"/> switch, an occupier or a code mod's veto), by
    /// site; made again, where they stood, when it loads.
    /// </summary>
    readonly SortedDictionary<int, List<KeptWild>> _keptWild = [];

    /// <summary>
    /// The nest each nest squad was made for, by squad id (see <see cref="NestOf"/>).
    /// </summary>
    readonly Dictionary<int, TownData> _nestSquads = [];

    /// <summary>
    /// The wild site of the nest each nest squad was made for, by squad id (see <see cref="NestSiteOf"/>).
    /// </summary>
    readonly Dictionary<int, int> _nestSites = [];

    /// <summary>
    /// The wild squads made since the last take of the log.
    /// </summary>
    readonly List<WildSpawn> _wildLog = [];

    /// <summary>
    /// The players' side made last (<see cref="SideOf"/>), main thread only.
    /// </summary>
    PlayerSide? _side;

    /// <summary>
    /// The tick <see cref="_side"/> was made in.
    /// </summary>
    long _sideTick = -1;

    /// <summary>
    /// Immutable snapshot shared by sector loads and refills on the same tick, invalidated when the server refreshes its cameras.
    /// </summary>
    PatrolClearance? _patrolClearance;

    /// <summary>
    /// Tick of the last patrol placement snapshot.
    /// </summary>
    long _patrolClearanceTick = -1;

    /// <summary>
    /// A kept wild squad: its characters, what it was made from, the circle it keeps to, its patrol's group (<see cref="Squad.PatrolGroup"/>) and
    /// its stay in a town (<see cref="Ai.TownStay"/>).
    /// </summary>
    internal sealed record KeptWild(StoredSquad Stored, string TemplateId, int Faction, SquadPurse Purse, int SpawnSize, Vector2 Centre, float Radius,
        bool SlaveCreated = false, int PatrolGroup = -1, Ai.TownStay? Stay = null, Vector2? PatrolOrigin = null);

    /// <summary>
    /// The squads an unloaded wild site keeps (empty: none, or the site is loaded).
    /// </summary>
    internal IReadOnlyList<KeptWild> KeptWildOf(int site) => _keptWild.TryGetValue(site, out var kept) ? kept : [];

    /// <summary>
    /// A wild site's squads, built. <paramref name="Rolls"/>: the nest rolls used (the next top-up's keys follow them);
    /// <paramref name="Exhausted"/>: a nest roll found no entry that fits or weighs anything; <paramref name="Layout"/>: what a loading nest
    /// scatters (<see cref="NestFurniture"/>).
    /// </summary>
    sealed record BuiltWild(int Site, long LoadId, Vector2 Centre, List<BuiltSquad> Squads, int Rolls = 0, bool Exhausted = false, bool TopUp = false,
        NestLayout? Layout = null);

    /// <summary>
    /// What a nest build may make: members up to <paramref name="Cap"/> with <paramref name="Members"/> there already, <paramref name="Counts"/>
    /// squads per entry, rolls keyed from <paramref name="First"/>, at most <paramref name="Rolls"/> of them and <paramref name="Squads"/> squads;
    /// <paramref name="Place"/> false only weighs (a player is near); <paramref name="Guard"/> also only weighs when a player's character is within
    /// <see cref="NestGuardRadius"/> of the centre the build picks (a load, whose centre is not known before).
    /// </summary>
    sealed record NestBudget(int Cap, int Members, int[] Counts, int First, int Rolls, int Squads, bool Place = true, Vector2? Centre = null,
        bool Guard = false);

    /// <summary>
    /// Whether any of <paramref name="players"/> is within <paramref name="radius"/> of <paramref name="at"/>.
    /// </summary>
    static bool PlayerNear(Vector2[] players, Vector2 at, float radius) => players.Any(p => Vector2.DistanceSquared(p, at) < radius * radius);

    /// <summary>
    /// A town a player built (<see cref="Construction.PlayerTown"/>) as the wild rules see it: its number, position, radius
    /// (<see cref="Construction.PlayerTown.Radius"/>) and owning faction.
    /// </summary>
    readonly record struct OutpostSpot(int Number, Vector3 Position, float Radius, int Owner)
    {
        /// <summary>
        /// Its place on the ground plane.
        /// </summary>
        public Vector2 Centre => new(Position.X, Position.Z);
    }

    /// <summary>
    /// The players' side of the world as the wild spawn rules read it. The original's spot finder, sector rules and patrol ask its one town list,
    /// which holds the players' outposts (<c>FUN_140927f10</c>, <b>Verified</b>, docs/game/buildings-production.md "Placement"), where
    /// <see cref="PopulationData.Sites"/> holds only the placed towns: <see cref="Towns"/> are the towns the players built (a placed town's twin
    /// left out, <see cref="TownTwins.SiteOf"/>: its placed town stands for it, as in the campaign lists), <see cref="Factions"/> every faction a
    /// human plays (<see cref="PopulationData.PlayerFactionsOf"/>), <see cref="PlayerSide.TownZones"/> the zones a town stands in, those towns'
    /// included.
    /// Taken on the main thread (<see cref="SideOf"/>); the builds on the population thread only read it.
    /// </summary>
    sealed record PlayerSide(OutpostSpot[] Towns, int[] Factions, HashSet<ZoneCoordinate> TownZones)
    {
        /// <summary>
        /// Whether a human plays <paramref name="faction"/>.
        /// </summary>
        public bool IsPlayer(int faction) => Array.IndexOf(Factions, faction) >= 0;
    }

    /// <summary>
    /// The players' side of <paramref name="world"/> now: made at most once a tick (the population's look, a refill pass and the patrols of a tick
    /// share it).
    /// </summary>
    PlayerSide SideOf(World world)
    {
        if (_side is { } side && _sideTick == world.Tick) return side;

        var towns = new List<OutpostSpot>();
        foreach (var t in world.Buildings.Towns)
            if (TownTwins.SiteOf(_data, t) < 0 && !world.Buildings.IsTownHibernated(t.Number))
                towns.Add(new OutpostSpot(t.Number, t.Position, t.Radius, t.Owner));
        OutpostSpot[] built = [.. towns];
        _sideTick = world.Tick;
        return _side = new PlayerSide(built, _data.PlayerFactionsOf(world), TownZones(_data, built, world.Maps.Patches));
    }

    /// <summary>
    /// The wild sites (sectors and nests), made at the first look of a world with biomes; empty before or without.
    /// </summary>
    public IReadOnlyList<WildSite> WildSites => _wildSites ?? [];

    /// <summary>
    /// The nest (its TOWN record) a squad was made for, as the nest spawned it (derived, not saved: a load's nests spawn theirs again); null: not a
    /// nest's.
    /// </summary>
    public TownData? NestOf(int squad) => _nestSquads.GetValueOrDefault(squad);

    /// <summary>
    /// The wild site of the nest a squad was made for (its Ownerships home town in the original, docs/game/ai-tasks.md "36 Patrolling town"); -1:
    /// not a nest's. Derived like <see cref="NestOf"/>; the parallel steps read it.
    /// </summary>
    internal int NestSiteOf(int squad) => _nestSites.GetValueOrDefault(squad, -1);

    /// <summary>
    /// Where the squads of wild site <paramref name="site"/> are in their life.
    /// </summary>
    public SiteStatus WildStatusOf(int site) => _wildStates[site].Status;
    /// <summary>
    /// The squad ids a wild site has now.
    /// </summary>
    public IReadOnlyList<int> WildSquadsOf(int site) => _wildStates[site].Squads;
    /// <summary>
    /// Where a nest site stands: its centre when it last loaded, else its saved position for a save's nest (null: unplaced rolled nest, or not a
    /// nest).
    /// </summary>
    internal Vector2? WildCentreOf(int site) => site >= 0 && site < _wildCentres.Length
        ? _wildCentres[site] ?? (_wildSites![site] is { Kind: WildKind.Nest, SaveInstance: not null, Spots.Count: > 0 } s ? s.Spots[0] : null)
        : null;

    /// <summary>
    /// The nests standing in the world as towns (the original's town list keeps its <c>Nest</c> objects in a second list, <c>TownList +0x88</c>,
    /// which the status town falls back to): every nest site whose centre is decided, but a nest marker (radius 0, it holds nobody). A nest gets
    /// its centre when it first loads (engine choice: the original places a nest when it makes it), and keeps its place in the list when it is
    /// wiped out (the wipe <c>FUN_14092f010</c> only posts the message and stamps the hour, <b>Verified</b>). A new array on every change, so
    /// the parallel steps read it freely.
    /// </summary>
    internal PlacedNest[] PlacedNests => _placedNests ??= BuildPlacedNests();

    /// <summary>
    /// The nearest standing nest. A new or moved nest advances the centre revision and replaces the placement list.
    /// </summary>
    internal PlacedNest? NearestNest(Vector2 at)
    {
        var nests = PlacedNests;
        if (nests.Length == 0) return null;

        int i = TownSiteIndex.Nearest(ref _nestIndex, _wildCentresRevision, nests, static n => n.Centre, at).Position;
        return i < 0 ? null : nests[i];
    }

    /// <summary>
    /// The faction of nest wild site <paramref name="site"/>; -1 when it is no nest.
    /// </summary>
    internal int NestFaction(int site) => _wildSites is { } sites && site >= 0 && site < sites.Count && sites[site].Kind == WildKind.Nest
        ? sites[site].Faction
        : -1;

    /// <summary>
    /// Lists the nests with a decided centre (or a saved position, as the original's <c>TownList +0x88</c> holds every saved nest from load time)
    /// for <see cref="PlacedNests"/>.
    /// </summary>
    PlacedNest[] BuildPlacedNests()
    {
        var nests = new List<PlacedNest>();
        var sites = WildSites;
        for (int i = 0; i < sites.Count && i < _wildCentres.Length; i++)
        {
            if (sites[i] is not { Kind: WildKind.Nest, Nest.Type: not TownType.NestMarker } site) continue;

            var centre = _wildCentres[i] ?? (site.SaveInstance is not null && site.Spots.Count > 0 ? site.Spots[0] : (Vector2?)null);
            if (centre is { } c) nests.Add(new PlacedNest(i, c));
        }

        return [.. nests];
    }

    /// <summary>
    /// A wild squad made: when, by a sector or a nest (its biome group or nest name), the squad, its members.
    /// </summary>
    public readonly record struct WildSpawn(long Tick, WildKind Kind, string Place, string Squad, int Members);
    /// <summary>
    /// The wild squads made since the last call (for the host's log; not part of the state).
    /// </summary>
    public List<WildSpawn> TakeWildLog()
    {
        var list = new List<WildSpawn>(_wildLog);
        _wildLog.Clear();
        return list;
    }

    #endregion

    #region The layout (pure given the data, the settings and the seed)

    /// <summary>
    /// The lowest terrain height a nest or homeless squad spot may have: the original's spot finder refuses a point whose terrain is under 95
    /// (<c>FUN_1408f4d70</c>, <c>DAT_141685034</c>; <b>Verified</b>), so neither stands deeper than 5 in the water (surface 100).
    /// </summary>
    const float SpawnFloor = 95;

    /// <summary>
    /// The sector draws the original makes for a new nest's spot before it takes one unchecked (<c>FUN_1408f6350</c>; <b>Verified</b>).
    /// </summary>
    const int NestDraws = 10;

    /// <summary>
    /// Lays out the wild sites once, when the data has a biome map (with a loaded save's nests first).
    /// </summary>
    void EnsureWild(World world)
    {
        if (_wildSites is not null || _data.Biomes is not { } biomes) return;
        var saved = world.Saved;
        _wildSites = LayOut(world, biomes, saved?.Nests, saved?.WipedNests);
        _wildStates = new SiteState[_wildSites.Count];
        _wildCentres = new Vector2?[_wildSites.Count];
        _wildCentresRevision++;
        _placedNests = null;
        for (int i = 0; i < _wildStates.Length; i++) _wildStates[i] = new SiteState(_wildMembership, i);
        foreach (var site in _wildSites)
        {
            if (!_wildByZone.TryGetValue(site.Zone, out var list)) _wildByZone[site.Zone] = list = [];
            list.Add(site.Index);
        }

        FollowAreas(biomes);
        if (saved is not null)
        {
            RefindCamps(world, biomes, saved);
            BindSavedWild(world, saved);
        }
    }

    /// <summary>
    /// The wild sites of this world with <paramref name="nests"/> standing and the rolls of <paramref name="wiped"/> spent.
    /// </summary>
    List<WildSite> LayOut(World world, BiomeMap biomes, IReadOnlyList<Saving.SavedNest>? nests, IReadOnlyList<Saving.SavedNest>? wiped) =>
        BuildWildSites(_data, _settings, biomes, world.Seed, nests, wiped, States, world.Walkability.TerrainHeight, SideOf(world).Towns);

    /// <summary>
    /// The camps the save's clans know to their nests' sites, by place (docs/formats/save.md, "Clans"). One from a save without places has only its
    /// number: where wiped-out nests are left out it is read in the layout those saves were numbered by, in which they still had a site.
    /// </summary>
    void RefindCamps(World world, BiomeMap biomes, Saving.SavedPopulation saved)
    {
        bool renumbered = saved.WipedNests.Count > 0 && world.Players.Factions.Any(f => f.Camps.Any(c => c.Position is null));
        var numbered = renumbered ? LayOut(world, biomes, saved.NestEntries, null) : _wildSites!;
        foreach (var faction in world.Players.Factions)
        {
            faction.RefindCamps(camp => camp.Position is { } p
                ? NestStandingAt(camp.TownId, new Vector2(p.X, p.Z))
                : !renumbered ? camp.Site
                : camp.Site >= 0 && camp.Site < numbered.Count && numbered[camp.Site].Nest?.Id == camp.TownId
                    ? NestStandingAt(camp.TownId, numbered[camp.Site].Spots[0])
                    : null,
                camp => WildCentreOf(camp.Site) is { } c && _wildSites![camp.Site].Nest?.Id == camp.TownId ? new Vector3(c.X, 0, c.Y) : null);
        }
    }

    /// <summary>
    /// The site of the nest of TOWN <paramref name="townId"/> at <paramref name="place"/> (within 1, as <see cref="SameSpot"/>); null when none stands
    /// there.
    /// </summary>
    int? NestStandingAt(string townId, Vector2 place) =>
        _wildSites!.FirstOrDefault(s => s.Nest?.Id == townId && Vector2.DistanceSquared(s.Spots[0], place) < 1)?.Index;

    /// <summary>
    /// The save's wild platoons to their sites (a nest platoon to the site of its nest, a twin's to the nest it repeats, a homeless one to the sector
    /// it stands in), and the nests the save's player knows (their states' <c>discovered</c> / <c>explored</c>) to the map.
    /// </summary>
    void BindSavedWild(World world, Saving.SavedPopulation saved)
    {
        var twins = SavedTwins(saved.Nests);
        var byInstance = SitesByInstance(twins);
        BindWildPlatoons(saved, byInstance);
        KnowSavedNests(world, saved, byInstance);

        foreach (var nest in saved.Nests)
        {
            if (!twins.ContainsKey(nest) && byInstance.TryGetValue(nest.Instance, out int site))
            {
                _nestSaveIds[site] = (nest.Instance, nest.Handle);
                NestPools(world, _wildSites![site]);   // a save's nest grows from now on, visited or not (rolled ones exist once they load)
            }
        }
    }

    /// <summary>
    /// The site of each saved nest by its town-list instance; a twin (<paramref name="twins"/>) is the site of the nest it repeats.
    /// </summary>
    Dictionary<string, int> SitesByInstance(Dictionary<Saving.SavedNest, Saving.SavedNest> twins)
    {
        var byInstance = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var site in _wildSites!)
            if (site.SaveInstance is { } instance) byInstance.TryAdd(instance, site.Index);

        foreach (var (twin, first) in twins)
            if (byInstance.TryGetValue(first.Instance, out int kept)) byInstance.TryAdd(twin.Instance, kept);

        return byInstance;
    }

    /// <summary>
    /// The save's wild platoons to their sites: a nest platoon to its nest's (<paramref name="byInstance"/>), a homeless one to the sector it stands in.
    /// </summary>
    void BindWildPlatoons(Saving.SavedPopulation saved, Dictionary<string, int> byInstance)
    {
        var sectorOf = new Dictionary<ZoneCoordinate, int>();
        foreach (var site in _wildSites!)
            if (site is { Kind: WildKind.Sector, Retired: false }) sectorOf.TryAdd(site.Zone, site.Index);

        foreach (var sp in saved.Platoons)
        {
            if (sp.Wild is not { } kind) continue;
            if (kind == WildKind.Nest) sp.WildSite = sp.Nest is { } n && byInstance.TryGetValue(n.Instance, out int s) ? s : -1;
            else sp.WildSite = sectorOf.TryGetValue(WorldLayout.ZoneOf(sp.Source.Position.X, sp.Source.Position.Z), out int s) ? s : -1;
        }
    }

    /// <summary>
    /// The save's twin nests, each to the nest it repeats: the same TOWN within 1 (X/Z) of an earlier nest of the save. A save made before #2653's fix
    /// holds one when a nest's roll had missed its saved nest (<c>WildSiteBuilder.Claim</c>) and made it again; each twin had its own camp, items and
    /// squads. They load as the one nest.
    /// </summary>
    static Dictionary<Saving.SavedNest, Saving.SavedNest> SavedTwins(IReadOnlyList<Saving.SavedNest>? saved)
    {
        var twins = new Dictionary<Saving.SavedNest, Saving.SavedNest>(ReferenceEqualityComparer.Instance);
        var kept = new List<Saving.SavedNest>();
        foreach (var n in saved ?? [])
        {
            if (kept.Find(k => SameSpot(k, n)) is { } first) twins[n] = first;
            else kept.Add(n);
        }

        return twins;
    }

    /// <summary>
    /// Whether two saved nests are the same TOWN within 1 (X/Z) of each other.
    /// </summary>
    static bool SameSpot(Saving.SavedNest a, Saving.SavedNest b)
    {
        var d = new Vector2(a.Position.X - b.Position.X, a.Position.Z - b.Position.Z);
        return a.TownId == b.TownId && d.LengthSquared() < 1;
    }

    /// <summary>
    /// The nests the save's player knows (their states' <c>discovered</c> / <c>explored</c>) to the map.
    /// </summary>
    void KnowSavedNests(World world, Saving.SavedPopulation saved, Dictionary<string, int> byInstance)
    {
        var sites = _wildSites!;
        foreach (var nest in saved.Nests)
        {
            var state = nest.State;
            var flags = (state.Bools.GetValueOrDefault("discovered") ? TownKnowledge.Discovered : 0)
                | (state.Bools.GetValueOrDefault("explored") ? TownKnowledge.Explored : 0)
                | (state.Bools.GetValueOrDefault("recently discovered") ? TownKnowledge.Recent : 0);
            if (flags == 0 || !byInstance.TryGetValue(nest.Instance, out int site) || sites[site].Nest is not { } town) continue;
            var faction = sites[site].Faction >= 0 ? _data.FactionRecord(sites[site].Faction) : null;
            world.Player.KnowCamp(new CampView(site, town.Id, town.Name, faction?.Id ?? town.Faction ?? "", faction?.NotReal ?? false, nest.Position,
                flags), flags);
        }
    }

    /// <summary>
    /// The town-list entry and handle each nest site has in a save (a save's nests from the start; a rolled nest once a capture wrote it), so later
    /// saves reuse them.
    /// </summary>
    readonly Dictionary<int, (string Instance, Data.Save.Hand Handle)> _nestSaveIds = [];
    /// <summary>
    /// The save instance and handle remembered for nest site <paramref name="site"/>; false when none is.
    /// </summary>
    internal bool NestSaveId(int site, out (string Instance, Data.Save.Hand Handle) id) => _nestSaveIds.TryGetValue(site, out id);
    /// <summary>
    /// Remembers the save instance and handle of nest site <paramref name="site"/>.
    /// </summary>
    internal void RememberNest(int site, string instance, Data.Save.Hand handle) => _nestSaveIds[site] = (instance, handle);

    /// <summary>
    /// The nest site whose remembered handle is <paramref name="handle"/> (by its container and serial, as handles are matched); -1 for none.
    /// </summary>
    internal int NestSiteOf(Data.Save.Hand handle)
    {
        foreach (var (site, id) in _nestSaveIds)
            if (id.Handle.C == handle.C && id.Handle.Cs == handle.Cs) return site;

        return -1;
    }

    /// <summary>
    /// What a wild site holds already when it loads: the save's platoons bound to it that still have someone (squads, members, squads per template).
    /// </summary>
    sealed record WildHold(int Squads, int Members, Dictionary<string, int> Templates);

    /// <summary>
    /// What the homeless maker reads of the world: the loaded squads with someone alive per template and faction, and the zones loaded
    /// (<c>FUN_1408f8060</c>, <c>FUN_1406b9d10</c>).
    /// </summary>
    sealed record WorldShare(Dictionary<(string Template, int Faction), int> Counts, int Zones);

    /// <summary>
    /// The world's share now: the squads in the world with someone alive, per template and faction, and the zones loaded (the active ones, at least
    /// the sectors loaded or loading). Unloaded platoons (a save's, a nest's kept squads) do not count: the original counts only a faction's platoons
    /// with a squad object (+0x1d8; #1969: counting the nests' kept squads all over the map held their templates back, so the rare soldiers won).
    /// </summary>
    WorldShare WorldShareOf(World world)
    {
        bool server = world.Settings.Server is not null;
        if (server && _worldShare is { } known && CountHolds(world, known.Tick)) return known.Share;

        var share = CountWorldShare(world);
        if (server) _worldShare = (world.Tick, share);
        return share;
    }

    /// <summary>
    /// The share a server's world last counted and its tick: the sites made within <see cref="SharedCountSeconds"/> share it (<b>Engine</b>), as with
    /// many bases one is made almost every tick.
    /// </summary>
    (long Tick, WorldShare Share)? _worldShare;

    /// <summary>
    /// What <see cref="SavedSquadsBySector"/> last counted on a server and its tick.
    /// </summary>
    (long Tick, Dictionary<int, int> BySector)? _savedSquads;

    /// <summary>
    /// The seconds a server uses a count of the whole population for (<see cref="WorldShareOf"/>, <see cref="SavedSquadsBySector"/>).
    /// </summary>
    const float SharedCountSeconds = 1;

    /// <summary>
    /// Whether a count made on <paramref name="tick"/> is still used (<see cref="SharedCountSeconds"/>).
    /// </summary>
    static bool CountHolds(World world, long tick) => (world.Tick - tick) * world.TickSeconds < SharedCountSeconds;

    /// <summary>
    /// <see cref="WorldShareOf"/>, counted.
    /// </summary>
    WorldShare CountWorldShare(World world)
    {
        var counts = new Dictionary<(string, int), int>();
        foreach (var squad in world.Squads.All)
        {
            if (!squad.Members.Any(m => Living(world, m))) continue;
            var key = (squad.TemplateId, squad.Faction);
            counts[key] = counts.GetValueOrDefault(key) + 1;
        }

        // The zone manager's loaded zones: the active ones, at least the sectors loaded (or loading) now.
        int sectors = _wildLoaded.Count(i => _wildSites![i].Kind == WildKind.Sector);

        return new WorldShare(counts, Math.Max(Math.Max(_active.Count, sectors), 1));
    }

    /// <summary>
    /// What the save's kept wild platoons bound to the site hold (one a code mod drafted is bound to none); null when none does.
    /// </summary>
    WildHold? HoldOf(World world, int site)
    {
        WildHold? hold = null;
        int squads = 0, members = 0;
        foreach (var k in KeptWildOf(site))
        {
            hold ??= new WildHold(0, 0, new Dictionary<string, int>(StringComparer.Ordinal));
            squads++;
            members += k.Stored.Members.Count;
            hold.Templates[k.TemplateId] = hold.Templates.GetValueOrDefault(k.TemplateId) + 1;
        }

        if (world.Saved is null) return hold is null ? null : hold with { Squads = squads, Members = members };
        foreach (var p in world.Platoons.All)
        {
            if (p.ModDrafted || p.Saved is not { Wild: not null } sp || sp.WildSite != site) continue;
            int alive = HeldMembers(world, p, sp);
            if (alive == 0) continue;
            hold ??= new WildHold(0, 0, new Dictionary<string, int>(StringComparer.Ordinal));
            squads++;
            members += alive;
            hold.Templates[p.TemplateId] = hold.Templates.GetValueOrDefault(p.TemplateId) + 1;
        }

        return hold is null ? null : hold with { Squads = squads, Members = members };
    }

    /// <summary>
    /// Members charged against a site's population by one saved platoon.
    /// </summary>
    int HeldMembers(World world, Platoon p, Saving.SavedPlatoon sp)
    {
        // A never-made one (SaveLoader.UnmadeWild) counts its `char count`, then, once made (or made afresh), its squad's living (LivingOf):
        // it has no saved members that count. A nest's in the world counts its living now, as the pool counts an active platoon
        // (FUN_140792f90): its saved members only learn of a death when it leaves.
        return sp.Members.Count == 0 || p.Stored is not null || NestSquadInWorld(world, p, sp)
            ? LivingOf(world, p)
            : sp.Members.Count(LivesInSave);
    }

    /// <summary>
    /// Whether <see cref="HeldMembers"/> counts anyone, without counting them all.
    /// </summary>
    bool HoldsSomeone(World world, Platoon p, Saving.SavedPlatoon sp) =>
        sp.Members.Count == 0 || p.Stored is not null || NestSquadInWorld(world, p, sp) ? LivingOf(world, p) > 0 : sp.Members.Any(LivesInSave);

    /// <summary>
    /// Whether a save's member counts among its platoon's living (<see cref="HeldMembers"/>).
    /// </summary>
    static bool LivesInSave(Saving.SavedMember m) =>
        !m.Dead && !m.Gone && (m.Position is not null || m.Source.Medical?.Bools.GetValueOrDefault("dead") != true);

    /// <summary>
    /// Whether a save's platoon is a nest's with its squad in the world.
    /// </summary>
    static bool NestSquadInWorld(World world, Platoon p, Saving.SavedPlatoon sp) =>
        sp.Wild == WildKind.Nest && p.State == PlatoonState.Loaded && world.Squads.Find(p.SquadId) is not null;

    /// <summary>
    /// The sectors (every in-map zone whose group has homeless spawns), then the nests of every group in record order: the <paramref name="saved"/>
    /// nests in it (a save's), then rolled ones up to the group's count. <paramref name="terrain"/>: the terrain height a nest spot is tested
    /// against <see cref="SpawnFloor"/> with (null: none is).
    /// </summary>
    public static List<WildSite> BuildWildSites(PopulationData data, PopulationSettings settings, BiomeMap biomes, ulong seed,
        IReadOnlyList<Saving.SavedNest>? saved = null, IWorldStates? states = null, Func<float, float, float>? terrain = null) =>
        BuildWildSites(data, settings, biomes, seed, saved, null, states, terrain, []);

    /// <summary>
    /// <see cref="BuildWildSites(PopulationData, PopulationSettings, BiomeMap, ulong, IReadOnlyList{Saving.SavedNest}?, IWorldStates?,
    /// Func{float, float, float}?)"/> in a world whose players built <paramref name="towns"/>: a nest rolled now keeps out of them as out of the
    /// placed towns, as the original's new nest does of the towns of its time (its spot finder's one town list, <c>FUN_140927f10</c>).
    /// <paramref name="wiped"/>: the save's wiped-out nests, whose rolls are spent.
    /// </summary>
    static List<WildSite> BuildWildSites(PopulationData data, PopulationSettings settings, BiomeMap biomes, ulong seed,
        IReadOnlyList<Saving.SavedNest>? saved, IReadOnlyList<Saving.SavedNest>? wiped, IWorldStates? states,
        Func<float, float, float>? terrain, OutpostSpot[] towns)
    {
        states ??= data.States;
        var builder = new WildSiteBuilder(data, settings, biomes, seed, states, terrain, towns, wiped ?? []);
        builder.AddSectors();
        builder.NoteSaved(saved);
        for (int g = 0; g < biomes.Groups.Count; g++) builder.AddNests(g);
        builder.AddUngrouped();
        return builder.Sites;
    }

    /// <summary>
    /// Builds the wild sites of one world: its sectors, the save's nests and the rolled ones, in the order <c>BuildWildSites</c> gives.
    /// </summary>
    sealed class WildSiteBuilder
    {
        /// <summary>
        /// The population data.
        /// </summary>
        readonly PopulationData _data;

        /// <summary>
        /// The population settings (the nest multiplier).
        /// </summary>
        readonly PopulationSettings _settings;

        /// <summary>
        /// The biome map.
        /// </summary>
        readonly BiomeMap _biomes;

        /// <summary>
        /// The world seed.
        /// </summary>
        readonly ulong _seed;

        /// <summary>
        /// The world states gating towns.
        /// </summary>
        readonly IWorldStates _states;

        /// <summary>
        /// The terrain height a nest spot is tested with (null: no test).
        /// </summary>
        readonly Func<float, float, float>? _terrain;

        /// <summary>
        /// The biome groups.
        /// </summary>
        readonly IReadOnlyList<BiomeGroupData> _groups;

        /// <summary>
        /// Each group's cells.
        /// </summary>
        readonly List<(int X, int Z)>[] _cellsOf;

        /// <summary>
        /// The cells a town stands in (<see cref="TownZones(PopulationData, OutpostSpot[])"/>): no nest is rolled there.
        /// </summary>
        readonly HashSet<ZoneCoordinate> _townZones;

        /// <summary>
        /// A save's nests by the group of the cell they stand in.
        /// </summary>
        readonly Dictionary<int, List<Saving.SavedNest>> _savedOf = new();

        /// <summary>
        /// The group each saved nest is filed under (the group of the cell it stands in; -1: none).
        /// </summary>
        readonly Dictionary<Saving.SavedNest, int> _filed = new(ReferenceEqualityComparer.Instance);

        /// <summary>
        /// A save's nests (its <see cref="SavedTwins"/> left out), in the save's order.
        /// </summary>
        readonly List<Saving.SavedNest> _saved = [];

        /// <summary>
        /// How near one of a roll's spots its saved nest stands: it was written at the spot it loaded at.
        /// </summary>
        const float RollReach = 1;

        /// <summary>
        /// How near its marker a saved nest stands.
        /// </summary>
        const float MarkerReach = 100;

        /// <summary>
        /// The save's wiped-out nests, in the save's order. The original draws a new nest at random; the layout rolls the same ones at every load, so a
        /// wiped nest's roll is left out for good, or it would stand at its old place again.
        /// </summary>
        readonly IReadOnlyList<Saving.SavedNest> _wiped;

        /// <summary>
        /// The saved nests a roll took over (<see cref="Claim"/>).
        /// </summary>
        readonly HashSet<Saving.SavedNest> _claimed = new(ReferenceEqualityComparer.Instance);

        /// <summary>
        /// The site index of each saved nest added, until a roll takes it over.
        /// </summary>
        readonly Dictionary<Saving.SavedNest, int> _savedSite = new(ReferenceEqualityComparer.Instance);

        /// <summary>
        /// The sites built so far.
        /// </summary>
        readonly List<WildSite> _sites = new();

        /// <summary>
        /// The towns the players built (<see cref="PlayerSide.Towns"/>), in the town list with the placed ones.
        /// </summary>
        readonly OutpostSpot[] _towns;

        /// <summary>
        /// The sites, in the order built.
        /// </summary>
        public List<WildSite> Sites => _sites;

        /// <summary>
        /// Takes the world's data and the towns its players built; the groups' cell lists start empty.
        /// </summary>
        public WildSiteBuilder(PopulationData data, PopulationSettings settings, BiomeMap biomes, ulong seed, IWorldStates states,
            Func<float, float, float>? terrain, OutpostSpot[] towns, IReadOnlyList<Saving.SavedNest> wiped)
        {
            (_data, _settings, _biomes, _seed, _states, _terrain, _towns) = (data, settings, biomes, seed, states, terrain, towns);
            _wiped = wiped;
            _groups = _biomes.Groups;
            _cellsOf = new List<(int X, int Z)>[_groups.Count];
            for (int g = 0; g < _groups.Count; g++) _cellsOf[g] = [];
            _townZones = TownZones(data, towns);
        }

        /// <summary>
        /// Every in-map zone whose group has homeless spawns is a sector; each group's cells are noted. From the areas file's map: area patches
        /// change the sectors afterwards (<see cref="FollowAreas"/>) and never the nests.
        /// </summary>
        public void AddSectors()
        {
            for (int z = 0; z < WeatherAreas.Cells; z++)
            {
                for (int x = 0; x < WeatherAreas.Cells; x++)
                {
                    int g = _biomes.FileGroupOf(x, z);
                    if (g < 0) continue;
                    _cellsOf[g].Add((x, z));
                    if (HasSectors(_groups[g]))
                        _sites.Add(new WildSite(_sites.Count, WildKind.Sector, new ZoneCoordinate(x, z), g, null, -1, []));
                }
            }
        }

        /// <summary>
        /// Files a save's nests by the group of the cell they stand in (-1: outside every group; they are kept all the same), each nest once
        /// (<see cref="SavedTwins"/>).
        /// </summary>
        public void NoteSaved(IReadOnlyList<Saving.SavedNest>? saved)
        {
            var twins = SavedTwins(saved);
            foreach (var n in saved ?? [])
            {
                if (twins.ContainsKey(n) || _data.Db.Find(n.TownId) is not { Type: Meitou.Data.Fcs.FcsRecordType.Town }) continue;

                var (cx, cz) = WeatherAreas.CellOf(n.Position.X, n.Position.Z);
                int g = _biomes.FileGroupOf(cx, cz);
                if (!_savedOf.TryGetValue(g, out var list)) _savedOf[g] = list = [];
                list.Add(n);
                _filed[n] = g;
                _saved.Add(n);
            }
        }

        /// <summary>
        /// The saved nests outside every group.
        /// </summary>
        public void AddUngrouped()
        {
            foreach (var n in _savedOf.GetValueOrDefault(-1) ?? []) AddSaved(n, -1);
        }

        /// <summary>
        /// The nests of a group: the saved ones in it, then rolled ones up to its count.
        /// </summary>
        public void AddNests(int g)
        {
            var group = _groups[g];
            var mine = _savedOf.GetValueOrDefault(g) ?? [];
            foreach (var n in mine) AddSaved(n, g);
            int count = (int)MathF.Round(group.NumNests * _settings.NestsMultiplier);
            if (count <= 0 || group.Nests.Count == 0 || _cellsOf[g].Count == 0) return;
            ulong groupKey = Rng.Mix(SeedSalts.NestLayout ^ Rng.StableHash(group.Id));
            if (group.NestsAtFixedMarkersOnly)
            {
                AddMarkerNests(g, group, groupKey, count, mine.Count);
                return;
            }

            // The roll runs in a fixed order as for a world without a save and leaves out each roll whose nest the save holds (a saved nest stands at
            // one of its spots: a Meitou save writes a rolled nest at the spot it loaded at), until the group has its count. A save
            // holds only the nests made so far (docs/formats/save.md "Nests"), so whichever of them it holds, the others come out as before: a
            // left-out roll takes no room, a held one is never rolled twice, and the saved nest takes over that roll's key, whatever group the save
            // filed it under (Claim). A roll whose cell has no dry spot makes nothing, so the rolls go on past the count, up to the original's 10
            // sector draws a nest (FUN_1408f6350).
            int room = count - mine.Count;
            int rolls = count * NestDraws;
            for (int i = 0; i < rolls && room > 0; i++)
            {
                if (RollNest(g, group, RollKey(groupKey, i), anyCell: false)) room--;
            }

            // A nest whose 10 draws found no sector takes a random one of the group, a town's too (FUN_1408f6350's fallback), so a group whose
            // cells all hold towns still gets its count; the spots keep their tests (engine choice: the original takes that sector's spot
            // unchecked). Each wiped-out nest spent a roll, so the group gets as many more.
            for (int i = rolls; i < rolls + count * NestDraws + _wiped.Count && room > 0; i++)
            {
                if (RollNest(g, group, RollKey(groupKey, i), anyCell: true)) room--;
            }
        }

        /// <summary>
        /// The key of roll <paramref name="i"/> of a group.
        /// </summary>
        static ulong RollKey(ulong groupKey, int i) => Rng.Mix(groupKey ^ (ulong)i << 16);

        /// <summary>
        /// The nests of a group that makes them at its markers only, one a marker: rolled ones up to <paramref name="count"/>, of which the save holds
        /// <paramref name="held"/>.
        /// </summary>
        void AddMarkerNests(int g, BiomeGroupData group, ulong groupKey, int count, int held)
        {
            var order = MarkerOrder(g, groupKey);
            int room = Math.Min(count, order.Count) - held;
            foreach (var (marker, key) in order)
            {
                if (room <= 0) return;

                List<Vector2> spots = [marker];
                bool added = SavedAt(_saved, spots, MarkerReach) is { } nest ? Claim(nest, g, key) : AddRolled(g, group, spots, key);
                if (added) room--;
            }
        }

        /// <summary>
        /// A group's markers with their rolls' keys, in the order nests take them: a seeded draw without repeats, then the markers of wiped-out nests,
        /// free again as in the original, where a new nest takes any free marker (<b>Observed</b>, 1.0.65: 4 of 4 took another one than the wiped
        /// nest's). Last, so a wiped nest comes back at its marker only when no other is free (engine choice).
        /// </summary>
        List<(Vector2 Spot, ulong Key)> MarkerOrder(int g, ulong groupKey)
        {
            var markers = _data.Sites.Where(s => s.Town.Type == TownType.NestMarker
                && WeatherAreas.CellOf(s.Position.X, s.Position.Z) is var (cx, cz) && _biomes.FileGroupOf(cx, cz) == g).ToList();

            // A marker within 2500 (3D) of its nearest town (by XZ) is never used (FUN_1408f6350).
            markers.RemoveAll(m => NearestTown(_data, new Vector2(m.Position.X, m.Position.Z), _towns, out _) is { } town
                && Vector3.DistanceSquared(m.Position, town.Position) < MarkerTownGap * MarkerTownGap);

            var order = new List<(Vector2 Spot, ulong Key)>();
            for (int i = 0; i < markers.Count; i++)
            {
                ulong key = RollKey(groupKey, i);
                int m = i + Rng.Int(Rng.Hash(_seed, key, RngPurpose.Spawn, SeedSalts.NestPlace), markers.Count - i);
                (markers[i], markers[m]) = (markers[m], markers[i]);
                order.Add((new Vector2(markers[i].Position.X, markers[i].Position.Z), key));
            }

            return [.. order.OrderBy(o => SavedAt(_wiped, [o.Spot], MarkerReach) is not null)];
        }

        /// <summary>
        /// One roll of a group's nest: up to 8 spots in a random cell that takes a nest (<see cref="CellTakesNest"/>), then a saved nest there takes it
        /// over (<see cref="Claim"/>), a wiped-out one leaves it empty, else a town is picked. <paramref name="anyCell"/>: the fallback's roll, which
        /// takes any cell. Returns whether the roll takes a place of the group's count.
        /// </summary>
        bool RollNest(int g, BiomeGroupData group, ulong key, bool anyCell)
        {
            ulong place = SeedSalts.NestPlace;
            ulong Place() => Rng.Hash(_seed, key, RngPurpose.Spawn, place++);
            var spots = new List<Vector2>();
            var (cx, cz) = _cellsOf[g][Rng.Int(Place(), _cellsOf[g].Count)];
            var (minX, minZ, maxX, maxZ) = WeatherAreas.CellRect(cx, cz);
            for (int t = 0; t < 16 && spots.Count < 8; t++)
            {
                var raw = new Vector2(minX + Rng.Float(Place()) * (maxX - minX), minZ + Rng.Float(Place()) * (maxZ - minZ));
                var p = PushFromTowns(_data, raw, NestNearShare, NestOtherShare, -1, _towns);
                if (!InsideNearestTown(_data, p, _towns) && !Refused(p)) spots.Add(p);
            }

            if (spots.Count == 0) return false;
            if (SavedAt(_saved, spots, RollReach) is { } held) return Claim(held, g, key);
            if (SavedAt(_wiped, spots, RollReach) is not null) return false;

            // After the save's nest took its roll: that nest is its cell's own town, and may stand in a town's zone.
            if (!anyCell && !CellTakesNest(cx, cz)) return false;

            return AddRolled(g, group, spots, key);
        }

        /// <summary>
        /// A rolled nest added at its spots with a town picked from the group's; false when the group has none to give.
        /// </summary>
        bool AddRolled(int g, BiomeGroupData group, List<Vector2> spots, ulong key)
        {
            ulong pick = 0;
            ulong Pick() => Rng.Hash(_seed, key, RngPurpose.Spawn, pick++);
            if (SquadFactory.WeightedPick(group.Nests, Gated, Pick) is not { } townId || _data.Db.Find(townId) is not { } record) return false;
            var town = TownData.From(record);
            var zone = WorldLayout.ZoneOf(spots[0].X, spots[0].Y);
            int faction = town.Faction is { } f ? _data.FactionIndex(f) : -1;
            _sites.Add(new WildSite(_sites.Count, WildKind.Nest, zone, g, town, faction, spots, Key: key));
            return true;
        }

        /// <summary>
        /// Whether the original draws a sector for a new nest (<c>FUN_1408f6350</c>, <b>Verified</b>): no town stands in it (the sector flag
        /// +0x30, <see cref="TownZones(PopulationData, OutpostSpot[])"/>) and it has no town of its own (<c>FUN_1408f62e0</c>): the town nearest its
        /// centre does not stand in it. That town is a placed one, one the players built or a nest made before, at its first spot
        /// (<b>Observed</b>: a nest is a sector's own town, docs/game/factions-squads-towns.md). So no nest is made in a town's zones, and a cell
        /// gets a second nest only when another town is nearer its centre than the first.
        /// </summary>
        bool CellTakesNest(int cx, int cz)
        {
            var cell = new ZoneCoordinate(cx, cz);
            if (_townZones.Contains(cell)) return false;

            var (minX, minZ, maxX, maxZ) = WeatherAreas.CellRect(cx, cz);
            var centre = new Vector2((minX + maxX) / 2, (minZ + maxZ) / 2);
            var town = NearestTown(_data, centre, _towns, out float nearest);
            ZoneCoordinate? own = town?.Zone;
            foreach (var s in _sites)
            {
                if (s.Kind != WildKind.Nest || s.Spots.Count == 0) continue;
                float d = Vector2.Distance(centre, s.Spots[0]);
                if (d < nearest) (own, nearest) = (s.Zone, d);
            }

            return own != cell;
        }

        /// <summary>
        /// Whether the original's spot finder refuses a spot at layout time: terrain under <see cref="SpawnFloor"/> or a black pixel of the
        /// areas file's map (the gate code is tested when the nest loads, <see cref="BuildNest"/>).
        /// </summary>
        bool Refused(Vector2 p) => _terrain is not null && _terrain(p.X, p.Y) < SpawnFloor || !_biomes.FileIsPainted(p.X, p.Y);

        /// <summary>
        /// A saved nest added as a site of the group: keyed by <paramref name="rollKey"/>, the roll it takes over, else by its instance until a
        /// roll takes it over.
        /// </summary>
        void AddSaved(Saving.SavedNest n, int g, ulong? rollKey = null)
        {
            if (rollKey is null) _savedSite[n] = _sites.Count;

            var town = TownData.From(_data.Db.Find(n.TownId)!);
            int faction = town.Faction is { } f ? _data.FactionIndex(f) : -1;
            _sites.Add(new WildSite(_sites.Count, WildKind.Nest, WorldLayout.ZoneOf(n.Position.X, n.Position.Z), g, town, faction,
                [new Vector2(n.Position.X, n.Position.Z)], n.Instance,
                rollKey ?? Rng.Mix(SeedSalts.NestLayout ^ Rng.StableHash(n.Instance))) { OriginalSpot = WildSite.OriginOf(n) });
        }

        /// <summary>
        /// The nest of <paramref name="nests"/> (the save's standing or wiped-out ones) at one of <paramref name="spots"/> (within
        /// <paramref name="near"/>), whatever group it is filed under; null for none.
        /// </summary>
        static Saving.SavedNest? SavedAt(IReadOnlyList<Saving.SavedNest> nests, List<Vector2> spots, float near) =>
            nests.FirstOrDefault(n =>
            {
                var origin = WildSite.OriginOf(n) ?? new Vector2(n.Position.X, n.Position.Z);
                return spots.Any(s => Vector2.DistanceSquared(s, origin) < near * near);
            });

        /// <summary>
        /// The save's nest <paramref name="held"/> takes over roll <paramref name="key"/> of group <paramref name="g"/>; returns whether it takes a
        /// place of that group's count. A nest stands in the cell its roll drew unless the spot was pushed out of a town, which can carry it into
        /// another group's cell, the group it is filed under (#2653: the roll missed it and made a twin at every load). Such a nest moves to the
        /// rolling group and takes its place there; one whose group was laid out already stays a site of that group, which rolled one nest fewer.
        /// A nest taken over before takes nothing.
        /// </summary>
        bool Claim(Saving.SavedNest held, int g, ulong key)
        {
            if (!_claimed.Add(held)) return false;

            int filed = _filed[held];
            if (_savedSite.Remove(held, out int at))
            {
                _sites[at] = _sites[at] with { Key = key };
                return filed != g;
            }

            _savedOf[filed].Remove(held);
            AddSaved(held, g, key);
            return true;
        }

        /// <summary>
        /// Whether a town is left out by a world state it needs.
        /// </summary>
        bool Gated(string townId) => _data.Db.Find(townId) is not { } r
            || r.GetReferences("world state").Any(w => !IWorldStates.Passes(_states, _data.Db, w.TargetStringId, w.Values.Value0));
    }

    /// <summary>
    /// Whether a group's cells are sectors: it has homeless spawns.
    /// </summary>
    static bool HasSectors(BiomeGroupData group) => group.HomelessSpawnAmount > 0 && group.HomelessSpawns.Count > 0;

    #endregion

    #region Area patches (docs/game/map-patches.md)

    /// <summary>
    /// The area patches the sectors were last brought in line with (the file's empty set until a patch is in force).
    /// </summary>
    MapPatches _areasSeen = MapPatches.Empty(MapKind.Area);

    /// <summary>
    /// Brings the sectors in line with the areas map in force (<see cref="BiomeMap.Use"/>) once its patches changed: in cell order, a cell whose
    /// group now differs from its sector's retires that sector and, when the new group has homeless spawns, gets a new one at the end of the sites.
    /// The layout is made from the file's map, and a load meets its save's patches here as one change. One reference check while nothing changed.
    /// </summary>
    void FollowAreas(BiomeMap biomes)
    {
        if (ReferenceEquals(biomes.Patches, _areasSeen)) return;

        _areasSeen = biomes.Patches;
        for (int z = 0; z < WeatherAreas.Cells; z++)
        {
            for (int x = 0; x < WeatherAreas.Cells; x++) FollowCell(biomes, x, z);
        }
        int added = _wildSites!.Count - _wildStates!.Length;
        if (added > 0)
        {
            int old = _wildStates.Length;
            Array.Resize(ref _wildStates, _wildSites.Count);
            Array.Resize(ref _wildCentres, _wildSites.Count);
            _wildCentresRevision++;
            for (int i = old; i < _wildStates.Length; i++) _wildStates[i] = new SiteState(_wildMembership, i);
        }
    }

    /// <summary>
    /// One cell of <see cref="FollowAreas"/>.
    /// </summary>
    void FollowCell(BiomeMap biomes, int x, int z)
    {
        var zone = new ZoneCoordinate(x, z);
        int at = SectorAt(zone);
        int g = biomes.GroupOf(x, z);
        int want = g >= 0 && HasSectors(biomes.Groups[g]) ? g : -1;
        int have = at >= 0 ? _wildSites![at].Group : -1;
        if (want == have) return;

        if (at >= 0) RetireSector(zone, at);
        if (want >= 0) AddSector(zone, want);
    }

    /// <summary>
    /// Retires sector <paramref name="site"/>: marked for the save's binding and out of its zone's sites, so it loads no more and nothing waits for
    /// it; a loaded one stays in the loaded list and unloads with its zone.
    /// </summary>
    void RetireSector(ZoneCoordinate zone, int site)
    {
        _wildSites![site] = _wildSites[site] with { Retired = true };
        _wildByZone[zone].Remove(site);
    }

    /// <summary>
    /// A new sector of group <paramref name="group"/> at the end of the sites.
    /// </summary>
    void AddSector(ZoneCoordinate zone, int group)
    {
        int index = _wildSites!.Count;
        _wildSites.Add(new WildSite(index, WildKind.Sector, zone, group, null, -1, []));
        if (!_wildByZone.TryGetValue(zone, out var list)) _wildByZone[zone] = list = [];
        list.Add(index);
    }

    #endregion

    #region The look, in the slow phase (after the towns)

    /// <summary>
    /// The build being spawned one squad per tick (docs/game/ai.md "Squad factory queue"), and the next of its squads.
    /// </summary>
    (BuiltWild Build, int Next)? _spawningWild;

    /// <summary>
    /// The wild builds taken from the queue, waiting to spawn.
    /// </summary>
    readonly List<BuiltWild> _readyWild = [];

    /// <summary>
    /// Active sites waiting to start a background build, replaced in site order at each population check.
    /// </summary>
    readonly Queue<int> _wildStarts = [];

    /// <summary>
    /// Whether the active sites' background builds are started one a tick: on a server, whose many cameras activate sites all the time.
    /// </summary>
    bool SpreadsWildStarts(World world) => _work is not null && (world.Settings.Server is not null || world.ReduceBackgroundWork);

    /// <summary>
    /// Starts the waiting sites' background builds, one a tick where they are spread (<see cref="SpreadsWildStarts"/>): preparing one is serial. A
    /// closed gate consumes no budget.
    /// </summary>
    void StartWildBuilds(World world)
    {
        int remaining = SpreadsWildStarts(world) ? 1 : int.MaxValue;
        while (remaining > 0 && _wildStarts.TryDequeue(out int i))
        {
            var site = _wildSites![i];
            var state = _wildStates[i];
            if (!_active.Contains(site.Zone) || state.Status != SiteStatus.Unloaded) continue;

            LoadWild(world, site, state);
            if (state.Status != SiteStatus.Unloaded) remaining--;
        }
    }

    /// <summary>
    /// The wild step: the sites of the active zones load, the loaded ones unload once inactive past <paramref name="grace"/>.
    /// </summary>
    void StepWild(World world, long grace)
    {
        EnsureWild(world);
        if (_wildSites is null) return;
        FollowAreas(_data.Biomes!);
        _wildBuffer.Clear();
        foreach (var zone in _active)
            if (_wildByZone.TryGetValue(zone, out var list)) _wildBuffer.AddRange(list);
        _wildBuffer.Sort();

        _wildStarts.Clear();
        foreach (int i in _wildBuffer)
        {
            var state = _wildStates[i];
            if (state.Status != SiteStatus.Unloaded) state.UnloadAtTick = -1;
            else if (SpreadsWildStarts(world)) _wildStarts.Enqueue(i);
            else LoadWild(world, _wildSites[i], state);
        }

        StartWildBuilds(world);

        _wildBuffer.Clear();
        _wildBuffer.AddRange(_wildLoaded);
        foreach (int i in _wildBuffer)
        {
            var state = _wildStates[i];
            if (_active.Contains(_wildSites[i].Zone)) continue;
            if (AnyMemberActive(world, state)) { state.UnloadAtTick = -1; continue; }
            if (state.UnloadAtTick < 0) state.UnloadAtTick = world.Tick + grace;
            else if (world.Tick >= state.UnloadAtTick)
            {
                if (KeepWild && _wildSites[i].Kind == WildKind.Sector) KeepSectorSquads(world, i, state);
                else if (KeepWild) KeepWildSquads(world, i, state);
                else
                {
                    KeepOccupiers(world, i, state);
                    PayNestDespawn(world, _wildSites[i], state);
                }

                Drop(world, state);
                FoldCamp(world, i);
                _wildLoaded.Remove(i);
            }
        }
    }

    /// <summary>
    /// The Meitou <see cref="KeepWild"/> unload: each squad of <paramref name="state"/> with someone alive keeps its characters
    /// (<see cref="StoredSquad"/>), so the site makes the same ones, wounds and all, where they stood when it loads again; nothing leaves a nest's
    /// pool, and a sector gives only the squads it has room for (<see cref="KeepSectorSquads"/>). Faithful: they are dropped and a nest pays for
    /// the hurt ones (<c>PayNestDespawn</c>).
    /// </summary>
    void KeepWildSquads(World world, int site, SiteState state)
    {
        List<KeptWild>? kept = null;
        foreach (int id in state.Squads)
        {
            if (world.Squads.Find(id) is not { } squad) continue;
            if (squad.Shop is { } openShop) Trading.TradeSystem.Settle(world, squad, openShop);
            var stored = new StoredSquad { Name = squad.Name, Shop = squad.Shop, HomeFilled = squad.HomeFilled,
                Package = squad.Ai?.Current?.Id, Ai = Saving.AiSave.OfSquad(squad), Memory = Memory?.Take(squad.Id) };

            // An occupier takes up its town by itself (AiSystem.Attach).
            var stay = Occupying(squad) ? null : Ai.TownStay.Of(squad);
            Store(world, squad, stored);
            world.Squads.Remove(id);
            if (stored.Members.Count == 0) continue;
            (kept ??= []).Add(new KeptWild(stored, squad.TemplateId, squad.Faction, squad.Purse, squad.SpawnSize, squad.HomeCentre,
                squad.HomeRadius, squad.SlaveCreated, squad.PatrolGroup, stay, squad.PatrolOrigin));
        }

        if (kept is not null) _keptWild[site] = kept;
    }

    /// <summary>
    /// A squad running an occupation, whose platoon the original makes persistent while it lasts (docs/game/ai.md "Package classes"): kept out of the
    /// world by every switch.
    /// </summary>
    static bool Occupying(Squad squad) => squad.Ai is { CurrentClass: Ai.PackageClass.OccupyTown };

    /// <summary>
    /// Whether a code mod's veto keeps <paramref name="squad"/>, a wild squad about to leave the world unkept
    /// (<see cref="Bodies.RemovalKind.WildSquadDropped"/>): asked member by member, living or dead while in the world, until one is kept, and not
    /// while nobody in it lives (such a squad leaves all the same, as one kept would). Serial.
    /// </summary>
    static bool VetoKeeps(World world, Squad squad)
    {
        var vetoes = world.RemovalVetoes;
        if (!vetoes.Active || !squad.Members.Any(m => Living(world, m))) return false;

        var table = world.Characters;
        foreach (var m in squad.Members)
        {
            if (table.TryResolveNext(m, out _) && vetoes.Keeps(world, m, Bodies.RemovalKind.WildSquadDropped))
                return true;
        }

        return false;
    }

    /// <summary>
    /// The same for a kept wild squad, out of the world already: asked once, by its characters (<see cref="Bodies.RemovalAsk.Stored"/>).
    /// </summary>
    static bool VetoKeeps(World world, StoredSquad stored) => world.RemovalVetoes.KeepsStored(world, stored, Bodies.RemovalKind.WildSquadDropped);

    /// <summary>
    /// The Faithful unload's exception: the site's occupiers, and the squads a code mod's veto keeps (<see cref="VetoKeeps(World, Squad)"/>) with
    /// the slave squads that obey those, slaves of slaves too, are kept as with <see cref="KeepWild"/> (taken out of <paramref name="state"/>), the
    /// rest left to be dropped. A slave squad of the site follows its master, as a refile's do (<c>RefileSlaves</c>), and is asked for itself only
    /// when its master is not kept by a veto.
    /// </summary>
    void KeepOccupiers(World world, int site, SiteState state)
    {
        var kept = new SiteState();
        foreach (int id in state.Squads)
            if (world.Squads.Find(id) is { } squad && Occupying(squad)) kept.Squads.Add(id);
        if (world.RemovalVetoes.Active) KeepVetoed(world, state, kept);
        KeepChosen(world, site, state, kept);
    }

    /// <summary>
    /// Takes the squads of <paramref name="kept"/> out of <paramref name="state"/>, the unloading site's, and keeps them.
    /// </summary>
    void KeepChosen(World world, int site, SiteState state, SiteState kept)
    {
        if (kept.Squads.Count == 0) return;

        foreach (int id in kept.Squads) state.Squads.Remove(id);
        KeepAlso(world, site, kept);
    }

    /// <summary>
    /// Adds to <paramref name="kept"/> the squads of <paramref name="state"/> a veto keeps: first those that obey no squad of the site, then the
    /// slave squads, masters before their own slaves: each kept unasked with a master kept so, else asked for itself.
    /// </summary>
    static void KeepVetoed(World world, SiteState state, SiteState kept)
    {
        var vetoed = new List<int>();
        var slaves = new List<Squad>();
        foreach (int id in state.Squads)
        {
            if (kept.Squads.Contains(id) || world.Squads.Find(id) is not { } squad) continue;

            if (state.Squads.Exists(m => m != id && ObeysMaster(world, squad, m))) slaves.Add(squad);
            else if (VetoKeeps(world, squad)) vetoed.Add(id);
        }

        while (slaves.Count > 0)
        {
            // One whose master's turn is over; the first when they all wait for one another.
            int next = Math.Max(0, slaves.FindIndex(s => !slaves.Exists(m => m != s && ObeysMaster(world, s, m.Id))));
            var squad = slaves[next];
            slaves.RemoveAt(next);
            if (vetoed.Exists(m => ObeysMaster(world, squad, m)) || VetoKeeps(world, squad)) vetoed.Add(squad.Id);
        }

        foreach (int id in vetoed) kept.Squads.Add(id);
    }

    /// <summary>
    /// Keeps the squads of <paramref name="state"/> (<see cref="KeepWildSquads"/>) after the ones <paramref name="site"/> keeps already.
    /// </summary>
    void KeepAlso(World world, int site, SiteState state)
    {
        _keptWild.Remove(site, out var before);
        KeepWildSquads(world, site, state);
        if (before is null) return;
        if (_keptWild.TryGetValue(site, out var now)) before.AddRange(now);
        _keptWild[site] = before;
    }

    /// <summary>
    /// The site's kept squads into the world (serial, as it loads), counted as its own.
    /// </summary>
    void SpawnKeptWild(World world, int site, SiteState state)
    {
        if (!_keptWild.TryGetValue(site, out var kept)) return;
        foreach (var k in kept)
        {
            if (OffscreenHealing) RecoverStored(world, k.Stored);
            using var setup = world.BeginCharacterSetup();
            if (SpawnKept(world, k.Stored, k.TemplateId, k.Faction, -1, -1, k.Stored.Anchor, k.Centre, k.Radius, k.SpawnSize) is not { } squad)
                continue;

            squad.Purse = k.Purse;
            squad.SlaveCreated = k.SlaveCreated;
            squad.PatrolGroup = k.PatrolGroup;
            squad.PatrolOrigin = k.PatrolOrigin;
            if (k.Stay is { } stay) (squad.StayTown, squad.StaySince, squad.StayMission) = (stay.Town, stay.Since, stay.Mission);
            state.Squads.Add(squad.Id);
            if (_wildSites![site].Kind == WildKind.Nest) BindNest(squad, _wildSites[site].Nest, site);
            setup.Complete();
        }

        // Only now: slaves still to come are told the squad their master came back as (RepointSlaves).
        _keptWild.Remove(site);
    }

    /// <summary>
    /// A failed wild build must release the site's loading or top-up reservation without declaring a nest exhausted.
    /// </summary>
    void QueueWild(WildSite site, long loadId, Vector2? centre, Func<BuiltWild> build)
    {
        var fallback = centre ?? site.Spots.FirstOrDefault();
        _work!.Add(new PopulationBuild(
            () => _builtWild.Enqueue(build()),
            () => _builtWild.Enqueue(new BuiltWild(site.Index, loadId, fallback, [], TopUp: centre.HasValue))));
    }

    /// <summary>
    /// Starts loading a wild site: its squads built (on the build thread when there is one) with the players' spots it keeps clear of.
    /// </summary>
    void LoadWild(World world, WildSite site, SiteState state)
    {
        if (ZoneGate is { } gate && !gate(site.Zone)) return;   // retried at the next look
        if (site.Kind == WildKind.Nest && !NestZonesReady(world, site) && !WaitedForLayout(world, state)) return;

        state.Status = SiteStatus.Loading;
        state.LoadId++;
        _wildLoaded.Add(site.Index);
        var hold = HoldOf(world, site.Index);
        if (site.Kind == WildKind.Nest) LoadNest(world, site, state, hold);
        else LoadSector(world, site, state, hold);
    }

    /// <summary>
    /// The nest's pool (docs/simulation.md "Off-screen tier"): up to its current max, less the save's members it holds. A wiped-out nest makes none.
    /// </summary>
    void LoadNest(World world, WildSite site, SiteState state, WildHold? hold)
    {
        long loadId = state.LoadId;
        ulong seed = world.Seed;
        var walk = world.Walkability;
        var regions = RegionsOf(world);
        var players = PlayerSpots(world);

        // Its save's squads that lost too many are marked to be made afresh first, their losses held for them (FUN_14092a020).
        var pools = NestPools(world, site);
        int remade = CheckNestRegeneration(world, site, state);
        int cap = pools.Ded ? 0 : (int)MathF.Floor(pools.Roaming.Current);
        var counts = new int[site.Nest!.RoamingSquads.Count];
        for (int i = 0; hold is not null && i < counts.Length; i++) counts[i] = hold.Templates.GetValueOrDefault(site.Nest.RoamingSquads[i].Id);

        var customizers = CustomizersOf(world);
        long tick = world.Tick;
        var budget = new NestBudget(cap, (hold?.Members ?? 0) + remade, counts, 0, 64, 64, Guard: true);
        if (_work is null) SpawnWild(world, Build());
        else QueueWild(site, loadId, null, Build);

        BuiltWild Build() => BuildNest(site, loadId, seed, walk, regions, players, budget, customizers, tick);
    }

    /// <summary>
    /// Reserve room and capture the sector's placement inputs before the worker takes over.
    /// </summary>
    void LoadSector(World world, WildSite site, SiteState state, WildHold? hold)
    {
        int room = IslandRoom(world, site.Zone);
        int held = hold?.Squads ?? 0;
        int share = HomelessCount(_data.Biomes!.Groups[site.Group], _settings.PopulationMultiplier);
        state.Planned = Math.Max(0, Math.Min(share, held + room) - held);

        long loadId = state.LoadId;
        ulong seed = world.Seed;
        var walk = world.Walkability;
        var regions = RegionsOf(world);
        var side = SideOf(world);
        var worldShare = WorldShareOf(world);
        var clearance = ClearanceOf(world);
        var customizers = CustomizersOf(world);
        long tick = world.Tick;

        if (_work is null) SpawnWild(world, Build());
        else QueueWild(site, loadId, null, Build);

        BuiltWild Build() => BuildSector(site, loadId, seed, walk, regions, clearance, side, hold, worldShare,
            room: room, customizers: customizers, tick: tick);
    }

    /// <summary>
    /// Whether the navmesh a nest needs is ready: that under its spots up to the first it can stand at, and that its layout there looks at
    /// (<see cref="LayoutZonesReady"/>).
    /// </summary>
    bool NestZonesReady(World world, WildSite site)
    {
        if (ZoneGate is null) return true;

        var regions = RegionsOf(world);
        foreach (var spot in site.Spots)
        {
            if (!NavmeshReady(WorldLayout.ZoneOf(spot.X, spot.Y))) return false;
            if (SpotGround(spot, world.Walkability, regions) is not null) return LayoutZonesReady(site.Nest!, spot);
        }

        return true;
    }

    /// <summary>
    /// The squads the island of the loading sector at <paramref name="zone"/> still has room for (6.2, the area tick <c>FUN_1408f9240</c>: it makes
    /// squads while the load of an island's sectors is below the sum of P x <c>homeless spawn amount</c> over them, <b>Verified</b>): the sum over
    /// that island's loaded sectors (<see cref="IslandsOfSectors"/>; the one loading among them) less their squads in the world, those asked for and
    /// not spawned yet, and the save's homeless squads standing in them. A sector's load-time fill makes no more than that, so a save whose homeless
    /// squads already fill the island adds none.
    /// </summary>
    int IslandRoom(World world, ZoneCoordinate zone)
    {
        var islandOf = IslandsOfSectors(out _);
        int island = islandOf[zone];
        var occupied = SavedSquadsBySector(world);
        float target = 0, load = 0;
        foreach (int i in _wildLoaded)
        {
            var sector = _wildSites![i];
            if (sector.Kind != WildKind.Sector || islandOf[sector.Zone] != island) continue;

            var state = _wildStates[i];
            target += MathF.Max(0, _settings.PopulationMultiplier * _data.Biomes!.Groups[sector.Group].HomelessSpawnAmount);
            int squads = state.Planned + KeptWildOf(i).Count + occupied.GetValueOrDefault(i);
            foreach (var id in state.Squads)
                if (world.Squads.Find(id) is not null) squads++;

            load += squads;
        }

        return (int)MathF.Max(0, MathF.Ceiling(target - load - 1e-4f));
    }

    /// <summary>
    /// The number of the save's homeless squads with someone alive bound to each sector, by site (one a code mod drafted is
    /// bound to none, <see cref="Platoon.ModDrafted"/>). A server counts them once in
    /// <see cref="SharedCountSeconds"/> (<b>Engine</b>, as <see cref="WorldShareOf"/>).
    /// </summary>
    Dictionary<int, int> SavedSquadsBySector(World world)
    {
        bool server = world.Settings.Server is not null;
        if (server && _savedSquads is { } known && CountHolds(world, known.Tick)) return known.BySector;

        var count = new Dictionary<int, int>();
        foreach (var p in world.Saved is null ? [] : world.Platoons.All)
        {
            if (p.ModDrafted || p.Saved is not { Wild: not null, WildSite: >= 0 } sp || _wildSites![sp.WildSite].Kind != WildKind.Sector) continue;
            if (!HoldsSomeone(world, p, sp)) continue;

            count[sp.WildSite] = count.GetValueOrDefault(sp.WildSite) + 1;
        }

        if (server) _savedSquads = (world.Tick, count);
        return count;
    }

    /// <summary>
    /// Share a single position index across the sectors of even a fully loaded server.
    /// </summary>
    PatrolClearance ClearanceOf(World world)
    {
        if (_patrolClearance is { } current && _patrolClearanceTick == world.Tick) return current;

        var cameras = world.Settings.Server?.AdaptivePatrolSpawns == true ? _cameras : null;
        _patrolClearanceTick = world.Tick;
        return _patrolClearance = new PatrolClearance(PlayerSpots(world), _settings.HomelessPlayerDistance, cameras);
    }

    /// <summary>
    /// The living player characters' places on the ground plane.
    /// </summary>
    static Vector2[] PlayerSpots(World world)
    {
        var list = new List<Vector2>();
        var table = world.Characters;
        foreach (int i in table.Slots(ColdColumn.Player))
        {
            if (table.Previous[i] is { Alive: true } p) list.Add(new Vector2(p.Position.X, p.Position.Z));
        }

        return [.. list];
    }

    /// <summary>
    /// Spawns at most one squad of the finished wild builds (the original builds one queued squad request per rendered frame,
    /// <c>FUN_140583310</c>; a tick stands for a frame here). Returns whether it made one. A build is finished (its site marked loaded, the nest
    /// scattered) with its last squad.
    /// </summary>
    bool DrainWild(World world)
    {
        int waiting = _readyWild.Count;
        while (_builtWild.TryDequeue(out var queued)) _readyWild.Add(queued);
        if (_readyWild.Count != waiting) _readyWild.Sort(static (a, b) => a.Site.CompareTo(b.Site));

        while (true)
        {
            if (_spawningWild is null)
            {
                if (_readyWild.Count == 0) return false;
                var b = _readyWild[0];
                _readyWild.RemoveAt(0);
                if (!BeginWild(world, b)) continue;
                _spawningWild = (b, 0);
            }

            var (build, next) = _spawningWild.Value;
            if (_wildStates[build.Site].LoadId != build.LoadId) { _spawningWild = null; continue; }   // unloaded meanwhile
            if (next >= build.Squads.Count) { EndWild(world, build); _spawningWild = null; continue; }   // nothing (more) to make costs no frame
            SpawnWildSquad(world, build, build.Squads[next]);
            _spawningWild = (build, next + 1);
            if (next + 1 >= build.Squads.Count) { EndWild(world, build); _spawningWild = null; }
            return true;
        }
    }

    /// <summary>
    /// A build made and applied at once (no worker thread).
    /// </summary>
    void SpawnWild(World world, BuiltWild b)
    {
        if (!BeginWild(world, b)) return;
        foreach (var built in b.Squads) SpawnWildSquad(world, b, built);
        EndWild(world, b);
    }

    /// <summary>
    /// Begins spawning a wild build: false when the site was unloaded meanwhile; else its state takes the build's rolls, a nest's centre and camp are
    /// stood up.
    /// </summary>
    bool BeginWild(World world, BuiltWild b)
    {
        var state = _wildStates[b.Site];
        if (state.LoadId != b.LoadId || state.Status != (b.TopUp ? SiteStatus.Loaded : SiteStatus.Loading)) return false;   // unloaded meanwhile
        state.Pending = false;
        state.Made = (b.TopUp ? state.Made : 0) + b.Rolls;
        var site = _wildSites![b.Site];
        // A load that found a centre has a layout (empty or not), also when a player near it held its squads back; a dormant nest has none.
        bool found = b.Squads.Count > 0 || site.SaveInstance is not null || b.Layout is not null;
        if (site.Kind == WildKind.Nest && found)
        {
            _wildCentres[b.Site] = b.Centre;
            _wildCentresRevision++;
            _placedNests = null;
        }

        if (!b.TopUp) SpawnKeptWild(world, b.Site, state);
        if (b.Layout is { } layout)
        {
            if (site.SaveInstance is not null && site.Spots[0] == b.Centre && NestSaveId(site.Index, out var saved))
                world.Fixtures.AddSavedCages(world, _data, layout, saved.Handle);

            if (layout.IsEmpty) return true;

            bool fresh = !world.SavedZones.Contains(WorldLayout.ZoneOf(b.Centre.X, b.Centre.Y));
            StandCamp(world, site.Index, layout, site.Faction, b.Centre, site.Nest!.Id, -1, fresh);
        }

        return true;
    }

    /// <summary>
    /// Makes one squad of a wild build in the world; a nest's wanders round it.
    /// </summary>
    void SpawnWildSquad(World world, BuiltWild b, BuiltSquad built)
    {
        var state = _wildStates[b.Site];
        var site = _wildSites![b.Site];

        // A worker build can wait several ticks for its turn. A newly arrived player or camera can rule it out meanwhile.
        if (site.Kind == WildKind.Sector && world.Settings.Server?.AdaptivePatrolSpawns == true && ClearanceOf(world).Score(built.Position) < 0)
            return;

        using var setup = world.BeginCharacterSetup();
        var squad = SpawnSquad(world, built, null, 0, spawnKind: CharacterSpawnKind.Wild);
        if (site.Kind == WildKind.Nest)
        {
            squad.HomeCentre = b.Centre;
            squad.HomeRadius = NestRadius(site.Nest!);
            BindNest(squad, site.Nest, b.Site);
        }
        else
        {
            squad.HomeRadius = _settings.HomelessHomeRadius;
            if (LocalPatrol.Enabled(world, built.Plan.Template)) squad.PatrolOrigin = built.Position;
        }

        state.Squads.Add(squad.Id);
        if (SpawnTrace is { Count: > 0 } trace && trace[^1].SquadId == squad.Id)
        {
            string source = site.Kind == WildKind.Nest
                ? "nest:" + site.Nest!.Name
                : "sector:" + _data.Biomes!.Groups[site.Group].Name;
            trace[^1] = trace[^1] with { Source = source };
        }

        if (_wildLog.Count < 256)
        {
            _wildLog.Add(new WildSpawn(world.Tick, site.Kind, site.Kind == WildKind.Nest ? site.Nest!.Name : _data.Biomes!.Groups[site.Group].Name,
                squad.Name, squad.Members.Count));
        }

        MakeSlavesWild(world, built, squad, site, site.Kind == WildKind.Nest ? b.Centre : default, squad.HomeRadius, state);
        setup.Complete();
    }

    /// <summary>
    /// A wild build is done: the site is loaded; a nest that ran out of rolls may be wiped out for good.
    /// </summary>
    void EndWild(World world, BuiltWild b)
    {
        var state = _wildStates[b.Site];
        var site = _wildSites![b.Site];
        state.Status = SiteStatus.Loaded;
        if (!b.TopUp) state.UnloadAtTick = -1;
        if (!b.TopUp) state.Planned = 0;
        if (site.Kind == WildKind.Nest && b.Exhausted) CheckWipe(world, site, state);
    }

    /// <summary>
    /// The radius a nest's squads wander in: its town radius, at least 100.
    /// </summary>
    static float NestRadius(TownData nest) => Math.Max(nest.SizeRadius * nest.TownRadiusMult, 100);

    #endregion

    #region Building (pure given its arguments; any thread)

    /// <summary>
    /// How near a town a nest marker may not be used (<b>Verified</b>, 6,250,000 squared in <c>FUN_1408f6350</c>).
    /// </summary>
    const float MarkerTownGap = 2500;

    /// <summary>
    /// The number of homeless squads a sector loaded on its own reaches (6.2): ceil(P x amount).
    /// </summary>
    public static int HomelessCount(BiomeGroupData group, float populationMultiplier) =>
        (int)MathF.Ceiling(MathF.Max(0, populationMultiplier * group.HomelessSpawnAmount) - 1e-4f);

    /// <summary>
    /// The template weights of 6.2's homeless branch for one sector (<c>FUN_1408f7e80</c>, <b>Verified</b>): <c>max(0, v0 - k x count)</c>, k = (sum
    /// of v0) / (zones x P x amount) with <paramref name="zones"/> the zones loaded and <paramref name="counts"/> the loaded squads with someone
    /// alive of each entry's template and spawn faction; entries that are no template or are gated get 0.
    /// </summary>
    public static float[] HomelessWeights(
        BiomeGroupData group, float populationMultiplier, IReadOnlyList<int> counts, Func<string, bool> usable, int zones = 1)
    {
        var entries = group.HomelessSpawns;
        var w = new float[entries.Count];
        float sum = 0;
        foreach (var e in entries) sum += Math.Max(0, e.V0);
        float target = populationMultiplier * group.HomelessSpawnAmount;
        if (target <= 0 || sum <= 0) return w;
        // Engine choice: a sector makes ceil(P x amount) squads at once, so that is the share each zone is balanced to.
        float k = sum / (HomelessCount(group, populationMultiplier) * Math.Max(zones, 1));
        for (int i = 0; i < entries.Count; i++)
            w[i] = entries[i].V0 > 0 && usable(entries[i].Id) ? MathF.Max(0, entries[i].V0 - k * counts[i]) : 0;

        return w;
    }

    /// <summary>
    /// One roll over a weight table (the running sum that first exceeds roll x total), or -1 when every weight is 0.
    /// </summary>
    public static int Pick(IReadOnlyList<float> weights, ulong roll)
    {
        float total = 0;
        foreach (var w in weights) total += w;
        if (total <= 0) return -1;
        float pick = Rng.Float(roll) * total;
        int last = -1;
        for (int i = 0; i < weights.Count; i++)
        {
            if (weights[i] <= 0) continue;
            last = i;
            if ((pick -= weights[i]) < 0) return i;
        }

        return last;
    }

    /// <summary>
    /// Whether a squad template exists, is a template and its world states pass now.
    /// </summary>
    internal bool TemplateUsable(string id) =>
        _data.Db.Find(id) is { } r && SquadFactory.IsTemplate(r)
            && SquadTemplate.From(r).WorldState.All(w => IWorldStates.Passes(States, _data.Db, w.Id, w.V0));

    /// <summary>
    /// A sector's squads as it loads, or with <paramref name="topUp"/> ≥ 0 the one squad of the area tick's refill number <paramref name="topUp"/>
    /// (<c>PopulationHomeless.cs</c>). The towns the players built (<paramref name="side"/>) count among the towns as the placed ones do.
    /// </summary>
    BuiltWild BuildSector(WildSite site, long loadId, ulong seed, IWalkability walk, Locks.IGateRegions? regions, PatrolClearance clearance,
        PlayerSide side, WildHold? hold, WorldShare worldShare, int topUp = -1, int room = int.MaxValue, SpawnCustomizers? customizers = null,
        long tick = 0)
    {
        var squads = new List<BuiltSquad>();
        var group = _data.Biomes!.Groups[site.Group];
        var (minX, minZ, maxX, maxZ) = WeatherAreas.CellRect(site.Zone.X, site.Zone.Y);
        var centre = new Vector2((minX + maxX) / 2, (minZ + maxZ) / 2);

        if (!MakesPatrols(site, centre, side)) return new BuiltWild(site.Index, loadId, centre, squads, TopUp: topUp >= 0);

        int n = HomelessCount(group, _settings.PopulationMultiplier);
        var counts = new int[group.HomelessSpawns.Count];

        // The maker counts the faction's platoons of each entry's template that have a squad in the world (FUN_1406b9d10, Verified).
        for (int i = 0; i < counts.Length; i++) counts[i] = LoadedCount(worldShare, group.HomelessSpawns[i].Id);
        int first = hold?.Squads ?? 0;

        // At load no more than the island has room for (IslandRoom).
        if (topUp < 0 && room < n - first) n = first + Math.Max(0, room);

        // A refill's key follows the load's (n of them) and the refills before it.
        if (topUp >= 0) (first, n) = (n + topUp, n + topUp + 1);
        for (int s = first; s < n; s++)
        {
            ulong key = Rng.Mix(SeedSalts.HomelessSquad ^ (ulong)site.Zone.X << 40 ^ (ulong)site.Zone.Y << 24 ^ (uint)s);
            var weights = HomelessWeights(group, _settings.PopulationMultiplier, counts, TemplateUsable, worldShare.Zones);
            int e = Pick(weights, Rng.Hash(seed, key, RngPurpose.Spawn, SeedSalts.HomelessPick));
            if (e < 0) break;
            counts[e]++;
            var template = SquadTemplate.From(_data.Db.Find(group.HomelessSpawns[e].Id)!);
            int faction = _data.SpawnFactionOf(template);
            if (PlaceInSector(minX, minZ, maxX, maxZ, faction, seed, key, walk, regions, clearance, side.Towns) is not { } spot) continue;
            var owner = faction >= 0 ? _data.FactionRecord(faction) : null;
            if (BuildOne(template, faction, owner, key, seed, spot, customizers: customizers, tick: tick) is { } one)
                squads.Add(one with { Grounded = true });
        }

        return topUp >= 0
            ? new BuiltWild(site.Index, loadId, centre, squads, Rolls: 1, TopUp: true)
            : new BuiltWild(site.Index, loadId, centre, squads);
    }

    /// <summary>
    /// Which sectors may make biome patrols at load and during refills.
    /// </summary>
    bool MakesPatrols(WildSite site, Vector2 centre, PlayerSide side)
    {
        // A sector whose nearest town is a player's, a placed town or one a player built, makes nothing (6.2).
        if (NearestTown(_data, centre, side.Towns, out _) is { } nearest && side.IsPlayer(nearest.Faction)) return false;

        // A sector a town stands in is never drawn by the area tick (Town::setup's flag +0x30, FUN_1408f9240), so its load-time fill makes none
        // either (#1311: Outlaw Farmers made in a United Cities town's own sector).
        if (side.TownZones.Contains(site.Zone)) return false;

        // The original draws from an owning nest's roaming pool within its free budget (docs/game/factions-squads-towns.md "Homeless squads").
        // Meitou leaves those squads to the nest's own site.
        return OwnNest(site, centre, side.Towns) is not { RoamingSquads.Count: > 0 };
    }

    /// <summary>
    /// The squads in the world of template <paramref name="id"/> and the faction it spawns for (the spawn entry's faction); 0 when it is no template.
    /// </summary>
    int LoadedCount(WorldShare share, string id)
    {
        if (_data.Db.Find(id) is not { } record || !SquadFactory.IsTemplate(record)) return 0;

        int faction = _data.SpawnFactionOf(SquadTemplate.From(record));
        return share.Counts.GetValueOrDefault((id, faction));
    }

    /// <summary>
    /// The nest that is a sector's own town (<c>FUN_1408f62e0</c>: the town nearest the sector's centre, when it stands in the sector): the nearest
    /// nest site when no level-data town is nearer and it stands in the sector, or the nearest level-data town when it is a nest standing in the
    /// sector, else null. A rolled nest counts at its first spot (it settles among its spots as it loads).
    /// </summary>
    TownData? OwnNest(WildSite sector, Vector2 centre, OutpostSpot[] towns)
    {
        var town = NearestTown(_data, centre, towns, out float nearest);
        WildSite? own = null;
        foreach (var s in _wildSites!)
        {
            if (s.Kind != WildKind.Nest || s.Spots.Count == 0) continue;
            float d = Vector2.Distance(centre, s.Spots[0]);
            if (d < nearest) (own, nearest) = (s, d);
        }

        if (own is not null) return own.Zone == sector.Zone ? own.Nest : null;
        return town is { Site: { Town.Type: TownType.Nest } nest } && nest.Zone == sector.Zone ? nest.Town : null;
    }

    /// <summary>
    /// A town as the wild rules see it: a placed town (<see cref="Site"/>) or one a player built (<see cref="Number"/>, no site), with its owner.
    /// </summary>
    readonly record struct WildTown(Vector3 Position, float Radius, int Faction, ZoneCoordinate Zone, TownSite? Site, int Number)
    {
        /// <summary>
        /// Its place on the ground plane.
        /// </summary>
        public Vector2 Centre => new(Position.X, Position.Z);

        /// <summary>
        /// A placed town: its <c>getRadius</c> (<see cref="TownData.Radius"/>) and owner.
        /// </summary>
        public static WildTown Of(PopulationData data, TownSite site) =>
            new(site.Position, site.Town.Radius, data.FactionOfSite(site.Index), site.Zone, site, 0);

        /// <summary>
        /// A town a player built, at the zone of its position.
        /// </summary>
        public static WildTown Of(OutpostSpot o) =>
            new(o.Position, o.Radius, o.Owner, WorldLayout.ZoneOf(o.Position.X, o.Position.Z), null, o.Number);
    }

    /// <summary>
    /// The town nearest <paramref name="p"/> in the original's one town list (<c>FUN_140927f10</c> with type filter 10, <b>Verified</b>): the placed
    /// town <see cref="NearestTown(PopulationData, Vector2, out float)"/> finds, or one of <paramref name="towns"/> (built by players) nearer than
    /// it, with its distance; null when there is none.
    /// </summary>
    static WildTown? NearestTown(PopulationData data, Vector2 p, OutpostSpot[] towns, out float distance)
    {
        var site = NearestTown(data, p, out distance);
        WildTown? best = site is null ? null : WildTown.Of(data, site);
        foreach (var o in towns)
        {
            float d = Vector2.Distance(p, o.Centre);
            if (d < distance) (best, distance) = (WildTown.Of(o), d);
        }

        return best;
    }

    /// <summary>
    /// The placed town of <paramref name="data"/> nearest <paramref name="p"/> (no nest markers, points of interest or null towns), with its
    /// distance; null when there is none.
    /// </summary>
    static TownSite? NearestTown(PopulationData data, Vector2 p, out float distance)
    {
        TownSite? best = null;
        distance = float.MaxValue;
        foreach (var s in data.Sites)
        {
            if (s.Town.Type is TownType.NestMarker or TownType.PointOfInterest or TownType.Null) continue;
            float d = Vector2.Distance(p, new Vector2(s.Position.X, s.Position.Z));
            if (d < distance) (best, distance) = (s, d);
        }

        return best;
    }

    /// <summary>
    /// The spot of a homeless squad (6.2, <c>FUN_1408f50d0</c>): 40 seeded tries of a point of the sector, pushed out of towns and away from the
    /// player, walkable and not <see cref="SpotRefused"/>. With <paramref name="clearance"/>, the maker's call (<c>FUN_1408f8060</c>: camera
    /// flag 1, out of the nearest town's 2 x radius and another faction's 1 x), also refusing points inside the nearest town (<see cref="InsideNearestTown"/>);
    /// else the patrol's (<c>FUN_1408fc730</c>: flag 0, factors 1 and 1, faction none, so every town with a faction pushes; <b>Verified</b>). The
    /// towns the players built (<paramref name="towns"/>) push and refuse as the placed towns do.
    /// </summary>
    Vector2? PlaceInSector(float minX, float minZ, float maxX, float maxZ, int faction, ulong seed, ulong key, IWalkability walk,
        Locks.IGateRegions? regions, PatrolClearance? clearance, OutpostSpot[] towns)
    {
        Vector2? fallback = null;
        float best = -1;
        bool spawn = clearance is not null;
        for (int t = 0; t < 40; t++)
        {
            ulong roll = Rng.Hash(seed, key, RngPurpose.Spawn, SeedSalts.WildPlace + (ulong)t);
            var p = new Vector2(minX + Rng.Float(roll) * (maxX - minX), minZ + Rng.Float(Rng.Mix(roll)) * (maxZ - minZ));
            p = PushFromTowns(_data, p, spawn ? 2 : 1, 1, faction, towns);

            float score = clearance?.Score(p) ?? 0;
            if (score <= best || spawn && InsideNearestTown(_data, p, towns) || SpotGround(p, walk, regions) is null) continue;
            if (clearance is null || score >= clearance.PreferredSquared) return p;

            // Keep the most clearance available, but give all 40 normal rolls a chance before using it.
            best = score;
            fallback = p;
        }

        return fallback;
    }

    /// <summary>
    /// Whether a point stands within the radius of the placed town nearest it, unless that town is Ruins (<c>FUN_1408f50d0</c>'s last test with
    /// <c>FUN_140927f10</c> and <c>FUN_140926d50</c> x 1, <b>Verified</b>): a point the push left inside another town is refused. The finder skips nest
    /// markers; a null town has radius 0 and holds nothing. The list holds the towns the players built (<paramref name="towns"/>) too: outposts,
    /// never ruins.
    /// </summary>
    static bool InsideNearestTown(PopulationData data, Vector2 p, OutpostSpot[] towns)
    {
        TownSite? nearest = null;
        float best = float.MaxValue;
        foreach (var s in data.Sites)
        {
            if (s.Town.Type == TownType.NestMarker || s.Town.Removed) continue;
            float d = Vector2.DistanceSquared(p, new Vector2(s.Position.X, s.Position.Z));
            if (d < best) (nearest, best) = (s, d);
        }

        float radius = nearest is null || nearest.Town.Type == TownType.Ruins ? 0 : nearest.Town.Radius;
        foreach (var o in towns)
        {
            float d = Vector2.DistanceSquared(p, o.Centre);
            if (d < best) (best, radius) = (d, o.Radius);
        }

        return best < radius * radius;
    }

    /// <summary>
    /// The height of a wild spot the original's spot finder accepts, or null: walkable at ground level (<see cref="WalkableSpots.GroundLevel"/>;
    /// Meitou refuses a spot with only raised surfaces and draws again instead of moving it, engine choice) and not <see cref="SpotRefused"/>.
    /// </summary>
    float? SpotGround(Vector2 p, IWalkability walk, Locks.IGateRegions? regions) =>
        WalkableSpots.GroundLevel(walk, p) is { } y && !SpotRefused(p, y, walk, regions) ? y : null;

    /// <summary>
    /// Whether the original's spot finder refuses a point (<c>FUN_1408f50d0</c>, <b>Verified</b>): terrain under <see cref="SpawnFloor"/>, a black
    /// pixel of the areas map, or ground inside town walls (gate code above 0, <c>NavMesh::getGateCode</c>; only where the navmesh is loaded), the
    /// code read on the surface at height <paramref name="y"/>.
    /// </summary>
    bool SpotRefused(Vector2 p, float y, IWalkability walk, Locks.IGateRegions? regions)
    {
        if (walk.TerrainHeight(p.X, p.Y) < SpawnFloor || _data.Biomes?.IsPainted(p.X, p.Y) == false) return true;
        return regions?.CodeAt(new Vector3(p.X, y, p.Y)) > 0;
    }

    /// <summary>
    /// The world's gate codes, when the lock system has them.
    /// </summary>
    static Locks.IGateRegions? RegionsOf(World world) => world.SystemOf<Locks.LockSystem>()?.Regions;

    /// <summary>
    /// The nest spot finder's factors (<c>FUN_1408f6350</c> to <c>FUN_1408f50d0</c>, <b>Verified</b>, read from the exe): out of the nearest town's
    /// 1.4 x radius (<c>DAT_14169bb48</c>) and every town with a faction's 3 x (<c>DAT_14168a254</c>; the call passes no faction).
    /// </summary>
    const float NestNearShare = 1.4f;

    /// <summary>
    /// See <see cref="NestNearShare"/>.
    /// </summary>
    const float NestOtherShare = 3;

    /// <summary>
    /// The spot finder's push (<c>FUN_1408f50d0</c>): out of the nearest town's radius x <paramref name="nearShare"/>, then out of each town of a
    /// faction other than <paramref name="faction"/> (-1: none, so every town with a faction) to its radius x <paramref name="otherShare"/>. The
    /// towns are the placed ones and those the players built (<paramref name="towns"/>), as the original's one list holds both.
    /// </summary>
    static Vector2 PushFromTowns(PopulationData data, Vector2 p, float nearShare, float otherShare, int faction, OutpostSpot[] towns)
    {
        if (NearestTown(data, p, towns, out _) is { } nearest) p = PushOut(p, nearest.Centre, nearest.Radius, nearShare);
        foreach (var s in data.Sites)
        {
            if (s.Town.Type is TownType.NestMarker or TownType.PointOfInterest or TownType.Null) continue;
            if (data.FactionOfSite(s.Index) != faction) p = PushOut(p, new Vector2(s.Position.X, s.Position.Z), s.Town.Radius, otherShare);
        }

        foreach (var o in towns)
            if (o.Owner != faction) p = PushOut(p, o.Centre, o.Radius, otherShare);
        return p;
    }

    /// <summary>
    /// Pushes <paramref name="p"/> out of the town at <paramref name="c"/> to its <paramref name="radius"/> times <paramref name="share"/> (a point
    /// at the centre goes +X). The radius is the town's <c>getRadius</c> (vfunc 0x2a0, <see cref="TownData.Radius"/>, a player town's
    /// <see cref="Construction.PlayerTown.Radius"/>; <b>Verified</b>, <c>FUN_1408f50d0</c>), not its <c>size radius</c> (#1311: a United Cities
    /// town's small one let Outlaw Farmers spawn in its streets).
    /// </summary>
    static Vector2 PushOut(Vector2 p, Vector2 c, float radius, float share)
    {
        float r = radius * share;
        var d = p - c;
        float len = d.Length();
        if (len >= r || r <= 0) return p;
        return len < 1e-3f ? c + new Vector2(r, 0) : c + d / len * r;
    }

    /// <summary>
    /// Builds a nest's roaming squads as it loads: its centre (the budget's, else its first walkable spot not inside town walls) and the squads its
    /// pool lacks.
    /// </summary>
    BuiltWild BuildNest(WildSite site, long loadId, ulong seed, IWalkability walk, Locks.IGateRegions? regions, Vector2[] players, NestBudget budget,
        SpawnCustomizers? customizers = null, long tick = 0)
    {
        var squads = new List<BuiltSquad>();
        var nest = site.Nest!;
        Vector2? centre = budget.Centre;
        if (centre is null)
        {
            foreach (var s in site.Spots)
                if (SpotGround(s, walk, regions) is not null) { centre = s; break; }
        }

        bool topUp = budget.Centre is not null;

        // no walkable spot: the nest is dormant this load
        if (centre is not { } c) return new BuiltWild(site.Index, loadId, site.Spots[0], squads, TopUp: topUp);

        // A player's character near the centre stops the load's fill as it stops a top-up (FUN_1407866d0): the rolls only weigh.
        bool place = budget.Place && !(budget.Guard && PlayerNear(players, c, NestGuardRadius));
        int cap = budget.Cap;
        var entries = nest.RoamingSquads;
        var counts = (int[])budget.Counts.Clone();
        var templates = new SquadTemplate?[entries.Count];
        for (int i = 0; i < entries.Count; i++)
            if (entries[i].V0 > 0 && TemplateUsable(entries[i].Id)) templates[i] = SquadTemplate.From(_data.Db.Find(entries[i].Id)!);
        float radius = NestRadius(nest);

        // The members already of its pool (the save's squads, or the nest's in the world) count against the cap, their templates against the weights.
        int members = budget.Members;
        var weights = new float[entries.Count];
        bool exhausted = false;
        int rolls = 0;
        for (int s = 0; s < budget.Rolls && squads.Count < budget.Squads && (members < cap || topUp); s++)
        {
            // An entry fits the free room, or any size does while the pool is empty and more than 4 are free (FUN_1408f7e80).
            int free = cap - members;
            for (int i = 0; i < entries.Count; i++)
            {
                weights[i] = templates[i] is { } t && (SquadFactory.ExpectedSize(t, _settings.SquadSizeMultiplier) <= free || members == 0 && free > 4)
                    ? MathF.Max(0, entries[i].V0 - counts[i]) : 0;
            }

            ulong key = Rng.Mix(Rng.Mix(SeedSalts.NestSquad ^ site.Key) ^ (uint)(budget.First + s));
            rolls++;
            int e = Pick(weights, Rng.Hash(seed, key, RngPurpose.Spawn, SeedSalts.NestPick));
            if (e < 0)
            {
                exhausted = true;
                break;
            }

            if (!place) break;
            counts[e]++;
            var template = templates[e]!;
            int faction = _data.SpawnFactionOf(template, site.Nest is not null ? site.Faction : null);
            Vector2? spot = null;
            for (int t = 0; t < 12 && spot is null; t++)
            {
                var p = Rng.PointInDisc(Rng.Hash(seed, key, RngPurpose.Spawn, SeedSalts.WildPlace + (ulong)t), c, radius * 0.6f);
                bool tooClose = false;
                foreach (var at in players)
                    if (Vector2.DistanceSquared(at, p) < _settings.NestPlayerDistance * _settings.NestPlayerDistance) { tooClose = true; break; }
                if (!tooClose && WalkableSpots.GroundLevel(walk, p) is not null) spot = p;
            }

            if (spot is null) continue;
            var owner = faction >= 0 ? _data.FactionRecord(faction) : null;
            if (BuildOne(template, faction, owner, key, seed, spot.Value, customizers: customizers, tick: tick) is not { } one) continue;
            squads.Add(one with { Grounded = true });
            members += one.Plan.TotalMembers;
        }

        // keyed by place: a save names its cages
        var layout = topUp ? null : NestLayoutAt(nest, c, walk, seed);
        return new BuiltWild(site.Index, loadId, c, squads, rolls, exhausted, topUp, layout);
    }

    /// <summary>
    /// Both initial placement and relocation name the camp's cages by position.
    /// </summary>
    NestLayout NestLayoutAt(TownData nest, Vector2 c, IWalkability walk, ulong seed) =>
        NestFurniture.Scatter(_data.Db, nest, c, walk, seed, $"{CampPrefix}{(int)c.X},{(int)c.Y}:");

    /// <summary>
    /// What the ids of a nest's camp pieces start with, before the camp's place (<see cref="NestLayoutAt"/>).
    /// </summary>
    const string CampPrefix = "nest";

    /// <summary>
    /// What the ids of a town's camp pieces start with, before the town's index (<see cref="StandTownCamp"/>, <see cref="ResidentNests"/>).
    /// </summary>
    const string TownCampPrefix = "town";

    /// <summary>
    /// What the ids of the camp pieces laid round home <paramref name="home"/> (its building's key) of town <paramref name="site"/> start with
    /// (<see cref="ResidentNests"/>).
    /// </summary>
    public static string HomeCampPrefix(int site, string home) => $"{TownCampPrefix}{site}:{home}:";

    /// <summary>
    /// The nests (wild sites) by the places their camps may stand at, in whole units as the camp pieces' ids have them; null until first asked.
    /// </summary>
    Dictionary<(int X, int Z), List<int>>? _nestsByPlace;

    /// <summary>
    /// Whether <paramref name="id"/> (a camp piece, its fixture or its work site) is of a camp of this world that is not laid yet, a nest's or a
    /// town's: a loaded order there waits for it, as one at a town's furniture does (<see cref="Locks.FixtureRegistry.Unregistered"/>). Asked each
    /// tick while an order waits, so it allocates nothing.
    /// </summary>
    internal bool CampAwaited(World world, string id) => CampOf(world, id) == CampState.Awaited;

    /// <summary>
    /// Whether <paramref name="id"/> is of a camp at a place no nest is at any more: its nest moved to another place since (<see cref="MoveNest"/>),
    /// so nothing puts that piece up again. Whoever its cage held is held by nothing (<see cref="Locks.FixtureRegistry.Bind"/>).
    /// </summary>
    internal bool CampGone(World world, string id) => CampOf(world, id) == CampState.Gone;

    /// <summary>
    /// What became of the camp an id names a piece of (<see cref="CampOf"/>).
    /// </summary>
    enum CampState
    {
        /// <summary>
        /// The id names no camp piece, or one of a camp that stands.
        /// </summary>
        Settled,
        /// <summary>
        /// The camp is still to be laid, or was not at its nest's last load.
        /// </summary>
        Awaited,
        /// <summary>
        /// No nest is at the camp's place any more.
        /// </summary>
        Gone,
    }

    /// <summary>
    /// The state of the camp that <paramref name="id"/> (a camp piece, its fixture or its work site) is of.
    /// </summary>
    CampState CampOf(World world, string id)
    {
        var key = id.AsSpan(Production.ProductionSystem.IsTownWork(id) ? Production.ProductionSystem.TownWorkPrefix.Length : 0);
        int end = key.IndexOf(':');
        if (end < 0) return CampState.Settled;

        var place = key[..end];
        if (place.StartsWith(TownCampPrefix, StringComparison.Ordinal))
            return int.TryParse(place[TownCampPrefix.Length..], CultureInfo.InvariantCulture, out int town) && (uint)town < (uint)_states.Length
                && _states[town].Status != SiteStatus.Loaded && world.NestBuildings.RecordOf(NestBuildings.TownCamp(town)) is null
                    ? CampState.Awaited : CampState.Settled;

        int comma = place.IndexOf(',');
        if (comma < 0 || !place.StartsWith(CampPrefix, StringComparison.Ordinal)
            || !int.TryParse(place[CampPrefix.Length..comma], CultureInfo.InvariantCulture, out int x)
            || !int.TryParse(place[(comma + 1)..], CultureInfo.InvariantCulture, out int z))
            return CampState.Settled;

        // A character's first look can come before the world's nests are laid out (EnsureWild).
        if (_wildSites is not { } sites) return _data.Biomes is not null ? CampState.Awaited : CampState.Settled;
        if (!(_nestsByPlace ??= NestsByPlace(sites)).TryGetValue((x, z), out var nests)) return CampState.Gone;

        foreach (int nest in nests)
            if (world.NestBuildings.RecordOf(nest) is null) return CampState.Awaited;

        return CampState.Settled;
    }

    /// <summary>
    /// The nests of <paramref name="sites"/> by each place they may stand at (<see cref="_nestsByPlace"/>).
    /// </summary>
    static Dictionary<(int X, int Z), List<int>> NestsByPlace(List<WildSite> sites)
    {
        var places = new Dictionary<(int X, int Z), List<int>>();
        for (int i = 0; i < sites.Count; i++)
        {
            if (sites[i].Nest is null) continue;

            foreach (var spot in sites[i].Spots)
            {
                var at = ((int)spot.X, (int)spot.Y);
                if (!places.TryGetValue(at, out var nests)) places[at] = nests = [];
                nests.Add(i);
            }
        }

        return places;
    }

    #endregion

    #region Server nest relocation

    /// <summary>
    /// Only freely placed nests may move. Fixed markers and ungrouped saves retain their positions.
    /// </summary>
    internal bool CanRelocate(WildSite site) => site.Group >= 0 && _data.Biomes is { } biomes && !biomes.Groups[site.Group].NestsAtFixedMarkersOnly;

    /// <summary>
    /// Wait for the loaded zone so the navmesh can validate the new camp. Leave an occupied old camp alone.
    /// </summary>
    internal bool TryRelocate(World world, WildSite site, NestRespawn respawn)
    {
        var state = _wildStates[site.Index];
        if (state.Status != SiteStatus.Loaded || state.Pending || !_active.Contains(site.Zone)) return false;

        var old = WildCentreOf(site.Index) ?? site.Spots[0];
        var players = PlayerSpots(world);
        if (PlayerNear(players, old, NestGuardRadius) || FocusBlocksNest(world, old)) return false;

        var (x, z) = WorldLayout.ZoneOrigin(site.Zone);
        ulong draw = SeedSalts.NestPlace;
        float Offset() => WorldLayout.ZoneSize * Rng.Float(Rng.Hash(world.Seed, site.Key ^ (ulong)world.Tick, RngPurpose.Spawn, draw++));

        for (int i = 0; i < 16; i++)
        {
            var next = new Vector2((float)x + Offset(), (float)z + Offset());
            if (Vector2.DistanceSquared(old, next) < NestGuardRadius * NestGuardRadius) continue;
            if (!ClearNestSpot(world, site, next, players) || !respawn.Free(world, site, next)) continue;

            MoveNest(world, site, old, next);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Keep the nest in its biome and away from players, towns and other nests.
    /// </summary>
    bool ClearNestSpot(World world, WildSite site, Vector2 at, Vector2[] players)
    {
        var (cx, cz) = WeatherAreas.CellOf(at.X, at.Y);
        if (_data.Biomes!.GroupOf(cx, cz) != site.Group || WorldLayout.ZoneOf(at.X, at.Y) != site.Zone) return false;
        if (PlayerNear(players, at, NestGuardRadius) || FocusBlocksNest(world, at)) return false;
        if (InsideNearestTown(_data, at, SideOf(world).Towns)) return false;
        if (SpotGround(at, world.Walkability, RegionsOf(world)) is null) return false;

        foreach (var other in WildSites)
        {
            if (other.Index == site.Index || other.Nest is null) continue;

            float gap = Math.Max(NestGuardRadius, other.Nest.SizeRadius + site.Nest!.SizeRadius);
            var centre = WildCentreOf(other.Index) ?? other.Spots[0];
            if (Vector2.DistanceSquared(centre, at) < gap * gap) return false;
        }

        return ZoneGate is null || LayoutZonesReady(site.Nest!, at);
    }

    /// <summary>
    /// Keep the site and its save handle. Rebuild the furniture without issuing another set of loot.
    /// </summary>
    void MoveNest(World world, WildSite site, Vector2 old, Vector2 next)
    {
        int i = site.Index;
        var layout = NestLayoutAt(site.Nest!, next, world.Walkability, world.Seed);
        if (layout.IsEmpty) FoldCamp(world, i);
        else StandCamp(world, i, layout, site.Faction, next, site.Nest!.Id, -1, fresh: false);

        _wildSites![i] = site with { Spots = [next], OriginalSpot = site.OriginalSpot ?? old };
        _wildCentres[i] = next;
        _wildCentresRevision++;
        _placedNests = null;
        _nestsByPlace = null;

        foreach (var faction in world.Players.Factions) faction.ForgetCamp(i);
    }

    #endregion
}
