using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Population;
using Meitou.Simulation.Towns;

namespace Meitou.Simulation.Locks;

/// <summary>
/// The registry's usable test: which faction may use a cage, bed or container.
/// </summary>
public sealed partial class FixtureRegistry
{
    /// <summary>
    /// The weight factor of a law enforcer for a cage inside a building that is not open to the public (<c>DAT_1416a2578</c>, <b>Verified</b>; the
    /// weight floor's value).
    /// </summary>
    public const float NotPublicPolice = 1e-5f;

    /// <summary>
    /// The population data the registered buildings came from (relations, factions, towns): what the usable test reads. Derived, not hashed.
    /// </summary>
    PopulationData? _usableData;

    /// <summary>
    /// A town building's Open to public flag at registration (the saved state, else the level's <c>is public day</c>, public when absent: the AI's
    /// reading, AiSystem places); derived.
    /// </summary>
    readonly Dictionary<string, bool> _levelPublic = new(StringComparer.Ordinal);

    /// <summary>
    /// Placed buildings flagged `is inside building` (a piece of another building, saved state first, else the level's); derived.
    /// </summary>
    readonly HashSet<string> _nested = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether a fixture stands inside another building, the original's parent hand (vfunc <c>0x1d8</c>) being set (<b>Observed</b>): an item of a
    /// building's interior layout, or a placed building flagged <c>is inside building</c> (the parent's own key is not kept, so its flags are the
    /// fixture building's).
    /// </summary>
    public bool IsInside(Fixture f) => f.Id != f.Building || _nested.Contains(f.Building);

    /// <summary>
    /// Whether a building is open to the public (the original's <c>Building::isPublic</c> <c>+0xc8</c>, <b>Observed</b>): as the player set it, else
    /// as its state reads, else public.
    /// </summary>
    public bool IsPublic(string building) => PublicFlagOf(building) ?? (_levelPublic.TryGetValue(building, out bool open) ? open : true);

    /// <summary>
    /// The population data for usable and town lookups: cached on site registration, else read from the world's population or AI system.
    /// </summary>
    PopulationData? UsableData(World world) =>
        _usableData ?? world.SystemOf<PopulationSystem>()?.Data ?? world.SystemOf<AiSystem>()?.Data;

    /// <summary>
    /// The town a fixture's building stands in (<c>FUN_1400f6c20</c>): its site, its nest, its player outpost when registered as one, else the town
    /// whose radius holds it.
    /// </summary>
    internal CampaignTown TownOfFixture(World world, Fixture f) => TownOfFixture(world, f, UsableData(world));

    /// <summary>
    /// <see cref="TownOfFixture(World, Fixture)"/> with pre-resolved <paramref name="data"/>.
    /// </summary>
    static CampaignTown TownOfFixture(World world, Fixture f, PopulationData? data)
    {
        if (f.Site >= 0) return CampaignTown.OfSite(f.Site);
        if (f.Wild >= 0) return CampaignTown.OfNest(f.Wild);
        if (world.Buildings.Find(f.Building) is { } site && Construction.TownLookup.MemberTown(world, site) is { } outpost)
            return CampaignTown.OfPlayer(outpost.Number);
        return data is not null ? AiSystem.TownAt(data, world, f.Position) : CampaignTown.None;
    }

    /// <summary>
    /// The town of the level data, or the nest, whose building <paramref name="building"/> is, from its property or its fixtures; none when it is
    /// neither's or not registered.
    /// </summary>
    internal CampaignTown LevelTownOf(string building)
    {
        if (_properties.TryGetValue(building, out var house)) return CampaignTown.OfSite(house.Site);
        if (!_byBuilding.TryGetValue(building, out var fixtures)) return CampaignTown.None;

        foreach (var f in fixtures)
        {
            if (f.Site >= 0) return CampaignTown.OfSite(f.Site);
            if (f.Wild >= 0) return CampaignTown.OfNest(f.Wild);
        }

        return CampaignTown.None;
    }

    /// <summary>
    /// The cage finder gathers the buildings within the town radius times this of its centre (<c>DAT_1416b1640</c>, <b>Verified</b>).
    /// </summary>
    public const float TownReach = 1.1f;

    /// <summary>
    /// Cage membership by the two search discs, in registry order. Workers in the same arrest round can ask for a new area at once.
    /// Only positions are indexed. Occupants, permissions, reservations and lost walks are checked for each request.
    /// </summary>
    readonly TownAreaIndex<Fixture> _cagesByArea = new(static f => f.Position);

    /// <summary>
    /// The containers (<see cref="Containers"/>) by search area, as <see cref="_cagesByArea"/>.
    /// </summary>
    readonly TownAreaIndex<Fixture> _containersByArea = new(static f => f.Position);

    /// <summary>
    /// Which cages the finder of goals 112/281 considers for <paramref name="carrier"/> at <paramref name="at"/> (the gatherer <c>FUN_1408cbea0</c>
    /// with <c>FUN_140a00690</c>, <b>Verified</b>): those of <see cref="TownCandidates"/>' towns (a standing nest the carrier is in among them, so a
    /// Fog Prince in its nest eats only on that nest's poles, #2642). A cage in the carrier's ignore map (a lost walk's 20 s,
    /// <see cref="CharacterCold.IsIgnored"/>) does not qualify (<c>FUN_1408d0770</c> asks <c>FUN_1405b0290</c> of each cage's hand,
    /// <b>Verified</b>). Pass the result to <see cref="FindCage"/> as part of its skip test; serial phases only.
    /// </summary>
    public Func<Fixture, bool> CageCandidates(World world, PopulationData data, CharacterCold carrier, Vector3 at)
    {
        var area = GatherArea(world, data, carrier, at);
        long tick = world.Tick;
        return f => area.Contains(f.Position) && !carrier.IsUnreachable(f.Id, tick);
    }

    /// <summary>
    /// Cages inside the town and home discs. Index the union on demand so overlapping discs contribute a cage only once, in its original
    /// place among equal weights. No town means the finder visits every cage.
    /// </summary>
    internal IReadOnlyList<Fixture> CagesInReach(World world, PopulationData? data, CharacterCold carrier, Vector3 at) =>
        data is null ? Cages : CagesIn(GatherArea(world, data, carrier, at));

    /// <summary>
    /// <see cref="CagesInReach"/> of a character of <paramref name="carrier"/>'s squad whose town is <paramref name="town"/> (none: every cage).
    /// </summary>
    internal IReadOnlyList<Fixture> CagesAround(World world, PopulationData data, CharacterCold carrier, CampaignTown town) =>
        CagesIn(GatherArea(world, data, WithHome(world, carrier, town)));

    /// <summary>
    /// The cages of <paramref name="area"/>, indexed on its first ask.
    /// </summary>
    IReadOnlyList<Fixture> CagesIn(TownArea area) => _cagesByArea.In(area, Cages);

    /// <summary>
    /// The containers of <paramref name="area"/>, in the order of <see cref="Containers"/>.
    /// </summary>
    internal IReadOnlyList<Fixture> ContainersIn(in TownArea area) => _containersByArea.In(area, Containers);

    /// <summary>
    /// The building gatherer's town rule (<c>FUN_1408cbea0</c> -> <c>FUN_140a00690</c>, <b>Verified</b>) as a test on a position: within
    /// <see cref="TownReach"/> x the radius of the character's status town (<c>+0x88</c>, <see cref="AiSystem.HeldStatusTown"/>: a standing nest
    /// too, of radius <see cref="AiSystem.NestTownRadius"/>), else of its faction's nearest town within <see cref="BedSearchRange"/> (squared
    /// 1.5625e7; nest markers, town type 8, left out), or of its squad's home town; membership is by the spatial query, not the building's own town,
    /// so an outpost's storages count by where they stand. Every position when it has no town at all. The towns' fixtures are registered (a town no
    /// one has loaded has its cages all the same). Used by the cage finders and the material finder (<c>FUN_14059d000</c>, mask <c>0x4002436</c>).
    /// </summary>
    public Func<Vector3, bool> TownCandidates(World world, PopulationData data, CharacterCold carrier, Vector3 at) =>
        GatherArea(world, data, carrier, at).Contains;

    /// <summary>
    /// Registers both towns before a finder takes their current reach or reads the cage index.
    /// </summary>
    internal TownArea GatherArea(World world, PopulationData data, CharacterCold carrier, Vector3 at) =>
        GatherArea(world, data, CandidateTowns(world, data, carrier, at));

    /// <summary>
    /// The search area of the towns of <paramref name="towns"/>, both registered first.
    /// </summary>
    internal TownArea GatherArea(World world, PopulationData data, (CampaignTown Town, CampaignTown Home) towns)
    {
        _usableData ??= data;
        var (town, home) = towns;

        if (town.Site >= 0) RegisterSite(world, data, town.Site);
        if (home.Site >= 0) RegisterSite(world, data, home.Site);

        return AreaOf(world, data, town, home);
    }

    /// <summary>
    /// <see cref="TownCandidates"/> as a pure read: the towns' fixtures are those registered so far.
    /// </summary>
    public Func<Vector3, bool> RegisteredTownCandidates(World world, PopulationData data, CharacterCold carrier, Vector3 at) =>
        RegisteredArea(world, data, carrier, at).Contains;

    /// <summary>
    /// <see cref="GatherArea(World, PopulationData, CharacterCold, Vector3)"/> as a pure read, for the parallel think (row 94's finder): the towns'
    /// fixtures are those registered so far.
    /// </summary>
    internal TownArea RegisteredArea(World world, PopulationData data, CharacterCold carrier, Vector3 at)
    {
        var (town, home) = CandidateTowns(world, data, carrier, at);
        return AreaOf(world, data, town, home);
    }

    /// <summary>
    /// Whether <see cref="TownCandidates"/> for <paramref name="carrier"/> at <paramref name="at"/> would write nothing: its towns are registered and
    /// the usable data is set, so the call is a pure read (a server's look round asks before a worker makes it).
    /// </summary>
    internal bool CandidateTownsRegistered(World world, PopulationData data, CharacterCold carrier, Vector3 at)
    {
        if (_usableData is null) return false;

        var (town, home) = CandidateTowns(world, data, carrier, at);
        return (town.Site < 0 || IsRegistered(town.Site)) && (home.Site < 0 || IsRegistered(home.Site));
    }

    /// <summary>
    /// The towns of <see cref="TownCandidates"/>: the character's status town, else its faction's nearest; and its squad's home town when that
    /// differs (none: <see cref="CampaignTown.None"/>).
    /// </summary>
    static (CampaignTown Town, CampaignTown Home) CandidateTowns(World world, PopulationData data, CharacterCold carrier, Vector3 at)
    {
        var town = AiSystem.HeldStatusTown(data, world, carrier, at);
        return WithHome(world, carrier, town.IsNone ? NearestTownOf(world, data, carrier.Faction, at) : town);
    }

    /// <summary>
    /// <paramref name="town"/> and the home town of <paramref name="carrier"/>'s squad when that is another one; no home without a town.
    /// </summary>
    static (CampaignTown Town, CampaignTown Home) WithHome(World world, CharacterCold carrier, CampaignTown town)
    {
        if (town.IsNone) return (town, CampaignTown.None);

        var home = world.Squads.Find(carrier.SquadId) is { Town: >= 0 } squad ? CampaignTown.OfSite(squad.Town) : CampaignTown.None;
        return (town, home == town ? CampaignTown.None : home);
    }

    /// <summary>
    /// The discs of <see cref="TownCandidates"/> at the time of the query. A changed radius or centre gives a different area.
    /// </summary>
    static TownArea AreaOf(World world, PopulationData data, CampaignTown town, CampaignTown home) =>
        town.IsNone ? default : new(Reach(world, data, town), home.IsNone ? null : Reach(world, data, home));

    /// <summary>
    /// A gatherer's search area, shared by the cage index and the other position tests.
    /// </summary>
    internal readonly record struct TownArea((Vector2 Centre, float Radius)? Town, (Vector2 Centre, float Radius)? Home)
    {
        /// <summary>
        /// Within <see cref="TownReach"/> times the radius of either town, or anywhere without a town.
        /// </summary>
        public bool Contains(Vector3 position)
        {
            if (Town is not { } town) return true;

            var p = new Vector2(position.X, position.Z);
            return Inside(p, town) || Home is { } home && Inside(p, home);
        }

        /// <summary>
        /// Whether a position lies in a search disc, including its rim.
        /// </summary>
        static bool Inside(Vector2 p, (Vector2 Centre, float Radius) disc) =>
            Vector2.DistanceSquared(p, disc.Centre) <= disc.Radius * disc.Radius;
    }

    /// <summary>
    /// The key of the building the carrier's squad lives in, the home weight of <see cref="FindCage"/> (the ownerships' home building,
    /// <c>FUN_1407956a0</c> +0x38, <b>Verified</b>); null when none.
    /// </summary>
    public static string? HomeOf(World world, CharacterCold carrier) =>
        world.Squads.Find(carrier.SquadId) is { } squad ? (squad.Ai?.OwnHome ?? squad.HomeBuilding)?.Key : null;

    /// <summary>
    /// A town's centre and TownReach x radius (a nest's radius is <see cref="AiSystem.NestTownRadius"/>, its vfunc <c>0x2a0</c>).
    /// </summary>
    static (Vector2 Centre, float Reach) Reach(World world, PopulationData data, CampaignTown town)
    {
        if (town.Nest > 0)
        {
            return world.SystemOf<PopulationSystem>()?.WildCentreOf(town.Nest - 1) is { } centre
                ? (centre, AiSystem.NestTownRadius * TownReach)
                : default;
        }

        if (town.Site >= 0)
            return (new Vector2(data.Sites[town.Site].Position.X, data.Sites[town.Site].Position.Z), data.Sites[town.Site].Town.Radius * TownReach);

        return world.Buildings.FindTown(town.PlayerTown) is { } t ? (new Vector2(t.Position.X, t.Position.Z), t.Radius * TownReach) : default;
    }

    /// <summary>
    /// The nearest town of the faction (FUN_140927f10, X/Z) when within BedSearchRange; the placed towns by their faction, the player's by
    /// their owner.
    /// </summary>
    static CampaignTown NearestTownOf(World world, PopulationData data, int faction, Vector3 at)
    {
        var here = new Vector2(at.X, at.Z);
        var best = CampaignTown.None;
        float bestD = BedSearchRange * BedSearchRange;
        foreach (var site in data.Sites)
        {
            if (site.Town.Type == TownType.NestMarker || faction < 0 || data.FactionOfSite(site.Index) != faction)
                continue;

            float d = Vector2.DistanceSquared(here, new Vector2(site.Position.X, site.Position.Z));
            if (d <= bestD) (best, bestD) = (CampaignTown.OfSite(site.Index), d);
        }

        foreach (var town in world.Buildings.Towns)
        {
            float d = Vector2.DistanceSquared(here, new Vector2(town.Position.X, town.Position.Z));
            if (town.Owner == faction && d <= bestD) (best, bestD) = (CampaignTown.OfPlayer(town.Number), d);
        }

        return best;
    }

    /// <summary>
    /// <c>Ownerships::canIUseThisBuilding</c> (<c>FUN_140621230</c>, <b>Verified</b>, docs/game/locks.md) for a cage and the carrier whose squad's
    /// ownerships it reads: true for a squad with no faction, for a cage of its faction, and for one in the town its occupation holds; false when the
    /// cage owner's faction counts the squad's as an enemy; false for a fixture with an inventory; a cage on its own (no parent building) is usable
    /// in the squad's home town, one inside a building when that building is open to the public, the squad's faction is real and the owner is not the
    /// player's; else when the owner regards the squad's faction as an ally. The original also lets a carrier with a slave state use any cage, but
    /// its gatherer (<c>FUN_140a00690</c>) tests with no character and so drops these first: not modelled. Without population data only the carrier's
    /// own faction passes.
    /// </summary>
    public bool CanUse(World world, CharacterCold carrier, Fixture f) => CanUse(world, carrier, f.Owner, f);

    /// <summary>
    /// Whether a fixture gathered by <c>FUN_1408cbea0</c> -> <c>FUN_140a00690</c> passes both the gatherer's <c>canIUseThisBuilding</c> test on its
    /// top-level host building (no parent handle, so the <see cref="IsPublic"/> branch never fires: only own faction, occupied town, squad's home
    /// town or ally passes) before <c>FUN_1408d0770</c> unpacks <c>interior</c> (<c>+0x1f0</c>), and <see cref="CanUse(World, CharacterCold, Fixture)"/>
    /// on the fixture itself (<b>Verified</b>, disassembly of <c>FUN_140a00690</c> and <c>FUN_1408d0770</c>; #1923).
    /// </summary>
    public bool CanUseGathered(World world, CharacterCold carrier, Fixture f) =>
        CanUseGathered(world, carrier, f.Owner, new UsedBuilding(TownOfFixture(world, f), f.Site, f.Building, IsInside(f), f.Contents is not null));

    /// <summary>
    /// <see cref="CanUseGathered(World, CharacterCold, Fixture)"/> for a <see cref="UsedBuilding"/>.
    /// </summary>
    public bool CanUseGathered(World world, CharacterCold carrier, int owner, UsedBuilding building)
    {
        if (building.Inside && !CanUse(world, carrier, owner, building with { Inside = false, HasInventory = false }))
            return false;

        return CanUse(world, carrier, owner, building);
    }

    /// <summary>
    /// The one <c>canIUseThisBuilding</c> test (<c>FUN_140621230</c>) of every function-mask building finder: <paramref name="f"/> is the building's
    /// fixture, or null for a standalone building that is no fixture (a player's machine, with no town of its own), whose owner faction is
    /// <paramref name="owner"/>.
    /// </summary>
    public bool CanUse(World world, CharacterCold carrier, int owner, Fixture? f) =>
        f is null
            ? CanUse(world, carrier, owner, (UsedBuilding?)null)
            : CanUse(world, carrier, owner, new UsedBuilding(TownOfFixture(world, f), f.Site, f.Building, IsInside(f), f.Contents is not null));

    /// <summary>
    /// <see cref="CanUse(World, CharacterCold, int, Fixture?)"/> for a player's standalone building <paramref name="site"/>; <b>Engine</b>: also one
    /// whose <see cref="Construction.BuildSite.UseAccess"/> permits <paramref name="carrier"/>'s faction.
    /// </summary>
    public bool CanUse(World world, CharacterCold carrier, Construction.BuildSite site) =>
        world.Players.MayUse(carrier, site) || CanUse(world, carrier, site.Owner, (Fixture?)null);

    /// <summary>
    /// A building <see cref="CanUse(World, CharacterCold, int, UsedBuilding?)"/> tests: its town, its site (-1: none), the building it stands in or
    /// is, whether it stands inside another, and whether it holds an inventory.
    /// </summary>
    public readonly record struct UsedBuilding(CampaignTown Town, int Site, string Building, bool Inside, bool HasInventory);

    /// <summary>
    /// <c>canIUseThisBuilding</c> (<c>FUN_140621230</c>) of <paramref name="building"/> owned by <paramref name="owner"/>: a fixture's, or a town
    /// building that is no fixture (a corpse disposal); null for a standalone building with no town of its own.
    /// </summary>
    public bool CanUse(World world, CharacterCold carrier, int owner, UsedBuilding? building)
    {
        var squad = world.Squads.Find(carrier.SquadId);
        int faction = squad?.Faction ?? carrier.Faction;
        if (faction < 0 || owner == faction) return true;
        if (UsableData(world) is not { } data) return false;
        if (building is { } b && squad?.Ai is { CurrentClass: PackageClass.OccupyTown, Destination.IsNone: false } board && b.Town == board.Destination)
            return true;

        var relations = data.Relations;
        bool known = owner >= 0 && relations.Knows(owner) && relations.Knows(faction);
        if (known && relations.IsHostile(owner, faction) || building?.HasInventory == true) return false;
        if (building is { Inside: false } own && squad is { Town: >= 0 } && own.Site == squad.Town) return true;
        if (building is { Inside: true } nested && IsPublic(nested.Building) && faction < data.Factions.Count && !data.FactionRecord(faction).NotReal
                && !world.Players.IsPlayed(owner))
            return true;

        return known && relations.IsAlly(owner, faction);
    }
}