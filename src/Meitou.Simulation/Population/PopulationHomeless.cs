using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.World;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Factions;

namespace Meitou.Simulation.Population;

/// <summary>
/// The homeless squads of the loaded area sectors after they are made (docs/game/factions-squads-towns.md "Homeless squads"), at every roaming look
/// (2 s):
/// <list type="bullet">
/// <item><b>Patrols</b> (<c>Task_Patrol</c>, <c>FUN_1408fc730</c>): a squad whose leader acts out a PATROL goal outside a patrol-class package walks
/// from sector to sector of its biome group: a neighbouring sector (the four diagonal or the four straight ones, a coin flip), a random point in it,
/// or with <c>patrol approaches towns</c> sometimes a town of it, aimed 200 outside its gate or wall (<see cref="OutsideTown"/>); near the point it
/// picks the next. Neighbours are weighted by how crowded they are (<see cref="SectorWeight"/>); the leader walks to the point
/// (<see cref="Squad.PatrolPoint"/>), its squad following, and the next is drawn once it is within <see cref="PointArrive"/>.</item>
/// <item><b>Refill</b> (area tick <c>FUN_1408f9240</c>): while an island of loaded sectors (<see cref="IslandsOfSectors"/>) holds fewer squads than
/// the sum of its sectors' P × <c>homeless spawn amount</c>, one sector of it below its own share and with no town in it makes one squad.</item>
/// <item><b>Sectors by place</b>: a squad belongs to the sector it stands in (<see cref="Refile"/>), so one that walks out of the loaded sectors
/// leaves the world (after a grace and away from the player, <see cref="MayRefile"/>) (kept by its new sector with <see cref="KeepWild"/>, up to that
/// sector's count; an occupier, or one a code mod's veto keeps, is kept all the same, past the count too) and its old sector is refilled, while the
/// total stays bounded.</item>
/// </list>
/// </summary>
public sealed partial class PopulationSystem
{
    /// <summary>
    /// Each patrolling homeless squad's point, how many it has picked and the distance to the point at which it picks the next, by squad id.
    /// </summary>
    readonly Dictionary<int, (Vector2 Point, int Picks, float Arrive)> _homelessPatrols = [];
    /// <summary>
    /// Whether a squad template's patrol approaches towns, cached by template id.
    /// </summary>
    readonly Dictionary<string, bool> _approachesTowns = new(StringComparer.Ordinal);
    /// <summary>
    /// The squads seen in this patrol pass; a patrol of one no longer seen is dropped.
    /// </summary>
    readonly HashSet<int> _patrolSeen = [];
    /// <summary>
    /// The squads <see cref="PatrolWaiting"/> has drawn for since the last pass.
    /// </summary>
    readonly HashSet<int> _patrolWaited = [];
    /// <summary>
    /// Leaders waiting for a point this tick, gathered by character slot and drawn in squad id order.
    /// </summary>
    readonly List<(Squad Squad, int Slot)> _waitingPatrols = [];
    /// <summary>
    /// Whether <see cref="PatrolHomeless"/> has populated <see cref="_patrolStanding"/> and homeless squad groups at least once.
    /// </summary>
    bool _patrolPassRan;
    /// <summary>
    /// The homeless squads standing in each zone (living leader), counted at the start of each patrol pass for <see cref="SectorWeight"/>.
    /// </summary>
    readonly Dictionary<ZoneCoordinate, float> _patrolStanding = [];
    /// <summary>
    /// The functionality cache of <see cref="OutsideTown"/>'s gate tests (main thread only).
    /// </summary>
    readonly Dictionary<string, Meitou.Data.GameRecord?> _gateCache = new(StringComparer.Ordinal);
    /// <summary>
    /// Each homeless squad's home sector, its patrol's tether (<see cref="HomeCell"/>; null: none), by squad id.
    /// </summary>
    readonly Dictionary<int, HomelessHome> _homelessHomes = [];

    /// <summary>
    /// A homeless squad's home as first worked out (<see cref="HomeOf"/>).
    /// </summary>
    readonly record struct HomelessHome
    {
        /// <summary>
        /// No home.
        /// </summary>
        public static HomelessHome None => new() { Site = -1 };

        /// <summary>
        /// The sector of its home, its patrol's tether (null: none).
        /// </summary>
        public (int X, int Z)? Cell { get; init; }

        /// <summary>
        /// Its home town's site (-1: none, -2: a nest).
        /// </summary>
        public int Site { get; init; }
    }

    /// <summary>
    /// The distance from a loaded patrol's point (a sector point or a town's, <see cref="OutsideTown"/>) at which the next is drawn. The original
    /// sends the character to that exact point and draws the next once the move has ended (<c>CharMovement::setPatrolInput</c> mode 3,
    /// <c>FUN_1405c6b30</c> mode 1: Verified); the leader walks there exactly (Ai.AiSystem's patrol act-out), and this step draws the next within
    /// this distance (looked at every 2 s, the engine's reading of an arrival) or at once when the leader's move is over
    /// (<see cref="PatrolWaiting"/>, <see cref="AiSystem.PatrolMoveOver"/>). The 500 of <c>FUN_1407ee790</c> is the off-screen rule only
    /// (<see cref="Ai.PlatoonJobs.PatrolArrive"/>).
    /// </summary>
    const float PointArrive = 100;

    /// <summary>
    /// Whether the world has homeless squads: its wild sites and biomes are known.
    /// </summary>
    bool HasHomeless => _wildSites is not null && _data.Biomes is not null;

    /// <summary>
    /// Moves the loaded sectors' homeless squads on: each picks its next patrol point, and one that walked into another sector's zone may be filed
    /// under it.
    /// </summary>
    void PatrolHomeless(World world)
    {
        var table = world.Characters;
        _patrolSeen.Clear();
        _patrolWaited.Clear();
        _sectorSeen.Clear();
        _refiles.Clear();
        _patrolStanding.Clear();
        foreach (int i in _wildLoaded)
        {
            if (_wildSites![i].Kind != WildKind.Sector || _wildStates[i].Status != SiteStatus.Loaded) continue;
            foreach (int id in _wildStates[i].Squads)
            {
                if (world.Squads.Find(id) is not { } squad || !TryPatrolLeader(world, table, squad, out int slot))
                    continue;

                var zone = StandingZone(world, slot);
                _patrolStanding[zone] = _patrolStanding.GetValueOrDefault(zone) + (SquadIntact(world, squad) ? 1 : 0.5f);
            }
        }

        AddPlatoonLoad(world, _patrolStanding, null);
        foreach (int i in _wildLoaded)
        {
            var site = _wildSites![i];
            if (site.Kind != WildKind.Sector || _wildStates[i].Status != SiteStatus.Loaded) continue;
            foreach (int id in _wildStates[i].Squads)
            {
                if (world.Squads.Find(id) is not { } squad) continue;
                if (!_homelessHomes.ContainsKey(id)) _ = HomeSite(world, squad, site.Zone);
                if (!TryPatrolLeader(world, table, squad, out int slot)) continue;

                _sectorSeen.Add(id);
                var zone = StandingZone(world, slot);
                if (zone != site.Zone && SectorAt(zone) is var to and >= 0 && !SlaveInMasterSector(world, i, squad)
                    && MayRefile(world, id, to, zone, slot))
                    _refiles.Add((id, i, to));
                PatrolStep(world, squad, slot, PatrolGroupOf(world, squad, site.Group), site.Zone);
            }
        }

        PatrolLoadedSquads(world);
        _groupSectors.Clear();
        foreach (var (id, from, to) in _refiles) Refile(world, id, from, to);
        if (_homelessPatrols.Count > _patrolSeen.Count) DropPatrols(world);
        if (_outsideSince.Count > 0)
            foreach (int id in _outsideSince.Keys.Where(k => !_sectorSeen.Contains(k)).ToList()) _outsideSince.Remove(id);
        if (_homelessHomes.Count > _sectorSeen.Count)
            foreach (int id in _homelessHomes.Keys.Where(k => world.Squads.Find(k) is null).ToList()) _homelessHomes.Remove(id);
        _patrolPassRan = true;
    }

    /// <summary>
    /// Draws the next point at once for each patrol whose leader stands waiting for one, between the passes of <see cref="PatrolHomeless"/>: a leader
    /// that has just begun its patrol, or whose move is over (<c>Task_Patrol</c>'s start and update order the next move themselves,
    /// <c>FUN_140335fd0</c>, <c>FUN_140336120</c>, <b>Verified</b>). Once a squad between two passes (engine choice): one whose points have no
    /// way to them would else search a path at every tick.
    /// </summary>
    void PatrolWaiting(World world)
    {
        if (!_patrolPassRan) return;

        var table = world.Characters;
        var squads = table.SquadColumn;
        bool server = world.Settings.Server is not null;
        _waitingPatrols.Clear();

        // A member can take over at any tick. Check the move first and resolve leadership only for patrols that could draw now.
        foreach (int slot in table.Slots(ColdColumn.Patrol))
        {
            if (world.Squads.Find(squads[slot]) is not { } squad) continue;
            if (squad.PatrolPoint is { } point && !AiSystem.PatrolMoveOver(table.Previous[slot], point)) continue;
            if (squad.Members.Count == 0 || _patrolWaited.Contains(squad.Id)) continue;
            if (squad.Ai is null && world.Players.IsPlayed(squad.Faction)) continue;
            if (server && table.TryResolveNext(squad.Leader, out int leadSlot) && table.Previous[leadSlot].Dormant
                && (!table.TryResolveNext(squad.Backup, out int backSlot) || table.Previous[backSlot].Dormant))
                continue;
            if (!TryPatrolLeader(world, table, squad, out int leader) || leader != slot) continue;

            _waitingPatrols.Add((squad, slot));
        }

        _waitingPatrols.Sort(static (a, b) => a.Squad.Id.CompareTo(b.Squad.Id));
        foreach (var (squad, slot) in _waitingPatrols)
        {
            _patrolWaited.Add(squad.Id);
            PatrolFromPlace(world, squad, slot);
        }

        _groupSectors.Clear();
    }

    /// <summary>
    /// Forgets the patrols not seen in this pass (their leader no longer patrols, or the squad is gone): a later patrol draws afresh from where its
    /// leader stands, as the original's <c>Task_Patrol</c> start does.
    /// </summary>
    void DropPatrols(World world)
    {
        foreach (int id in _homelessPatrols.Keys.Where(k => !_patrolSeen.Contains(k)).ToList())
        {
            _homelessPatrols.Remove(id);
            if (world.Squads.Find(id) is { } squad) squad.PatrolPoint = null;
        }
    }

    /// <summary>
    /// The homeless squads seen in this patrol pass (their homes of squads not seen are dropped).
    /// </summary>
    readonly HashSet<int> _sectorSeen = [];

    /// <summary>
    /// What <see cref="GroupSpot"/> draws from, by biome group, as this patrol pass found it: a pass moves no platoon and changes no zone before its
    /// last draw.
    /// </summary>
    readonly Dictionary<int, GroupSectors> _groupSectors = [];

    /// <summary>
    /// The squads to file under another sector after this pass: the squad, the sector it leaves and the one it joins.
    /// </summary>
    readonly List<(int Squad, int From, int To)> _refiles = [];
    /// <summary>
    /// The tick each homeless squad's leader was first seen outside the active zones, by squad id.
    /// </summary>
    readonly Dictionary<int, long> _outsideSince = [];

    /// <summary>
    /// Whether a squad standing in another sector moves to it now: at once into a loaded one; into one that is not loaded only once its leader has
    /// been outside the active zones for <see cref="PopulationSettings.RoamUnloadGraceSeconds"/> and is
    /// <see cref="PopulationSettings.HomelessPlayerDistance"/> from every player character (engine choice, as roaming squads leave the world, so it
    /// does not vanish in view). One that a carried player character, or a body on a departed player's shoulder, keeps loaded stays
    /// (<see cref="PlayerCarryKeepsLoaded"/>).
    /// </summary>
    bool MayRefile(World world, int id, int to, ZoneCoordinate zone, int slot)
    {
        if (_wildStates[to].Status == SiteStatus.Loaded) return true;
        if (_active.Contains(zone))
        {
            _outsideSince.Remove(id);
            return false;
        }

        if (world.Squads.Find(id) is { } squad && PlayerCarryKeepsLoaded(world, squad)) return false;
        if (!_outsideSince.TryGetValue(id, out long since)) _outsideSince[id] = since = world.Tick;
        if (world.Tick - since < (long)Math.Ceiling(_settings.RoamUnloadGraceSeconds / world.TickSeconds)) return false;
        var p = world.Characters.Previous[slot].Position;
        var at = new Vector2(p.X, p.Z);
        foreach (var player in PlayerSpots(world))
            if (Vector2.DistanceSquared(player, at) < _settings.HomelessPlayerDistance * _settings.HomelessPlayerDistance) return false;
        _outsideSince.Remove(id);
        return true;
    }

    /// <summary>
    /// The sector site of a zone, or -1.
    /// </summary>
    int SectorAt(ZoneCoordinate zone)
    {
        if (_wildByZone.TryGetValue(zone, out var list))
        {
            foreach (int i in list)
                if (_wildSites![i].Kind == WildKind.Sector) return i;
        }

        return -1;
    }

    /// <summary>
    /// A homeless squad that walked into another sector is that sector's (the original files a platoon in the sector it stands in,
    /// <c>FUN_1408f6c80</c>): a loaded one takes it as it is; an unloaded one keeps it as its kept squads (the Meitou <see cref="KeepWild"/> switch),
    /// or, Faithful, it leaves the world as the original's off-screen homeless platoons do. A squad that would leave is kept all the same when a code
    /// mod's veto keeps it (<see cref="VetoKeeps(World, Squad)"/>), as an occupier is.
    /// </summary>
    internal void Refile(World world, int id, int from, int to)
    {
        _wildStates[from].Squads.Remove(id);
        var state = _wildStates[to];
        if (state.Status == SiteStatus.Loaded)
        {
            state.Squads.Add(id);
            RefileSlaves(world, id, from, to, keep: false, loaded: true);
            return;
        }

        SplitLeaving(world, id);
        KeepOrDrop(world, id, from, to);
    }

    /// <summary>
    /// Takes homeless squad <paramref name="id"/>, already off sector <paramref name="from"/>'s list, out of the world with its slaves there: kept
    /// by the unloaded (or unloading) sector <paramref name="to"/> while that has room (<see cref="SectorKeepsAnother"/>) or its own master remains
    /// (<see cref="MasterRemains(World, Squad)"/>), it is bound to a player (<see cref="BoundToPlayer(World, Squad)"/>) or a code mod's veto keeps it
    /// (<see cref="VetoKeeps(World, Squad)"/>), else dropped, and with it the slaves it has out of the world (<see cref="DropKeptSlaves"/>).
    /// </summary>
    void KeepOrDrop(World world, int id, int from, int to)
    {
        var one = new SiteState();
        one.Squads.Add(id);

        // An occupier always, as the original's persistent one, and one a code mod's veto keeps.
        var squad = world.Squads.Find(id);
        bool kept = squad is not null && (Occupying(squad) || KeepWild && (MasterRemains(world, squad) || BoundToPlayer(world, squad)));
        if (!kept && (!KeepWild || !SectorKeepsAnother(world, to)) && (squad is null || !VetoKeeps(world, squad)))
        {
            Drop(world, one);
            var stay = RefileSlaves(world, id, from, to, keep: false, loaded: false);
            if (KeepWild) DropKeptSlaves(world, id, stay);
            return;
        }

        KeepAlso(world, to, one);
        RefileSlaves(world, id, from, to, keep: true, loaded: false);
    }

    /// <summary>
    /// A homeless squad about to leave the world splits off its captives first, as a platoon's unload does (<c>FUN_14079c1c0</c>): the body a player
    /// carries stays when its squad mates walk out of the loaded zones.
    /// </summary>
    void SplitLeaving(World world, int id)
    {
        if (world.Squads.Find(id) is { Members.Count: >= 2 } squad) SplitCaptives(world, squad, FromOf(world, squad));
    }

    /// <summary>
    /// The Meitou <see cref="KeepWild"/> unload of a sector: each homeless squad filed in it is kept or dropped (<see cref="KeepOrDrop"/>), in the
    /// order the sector got them (its own, then those that walked in), slaves with their master.
    /// </summary>
    void KeepSectorSquads(World world, int site, SiteState state)
    {
        for (int i = state.Squads.Count - 1; i >= 0; i--)
        {
            if (world.Squads.Find(state.Squads[i]) is null) state.Squads.RemoveAt(i);
        }

        foreach (int id in state.Squads.ToArray())
        {
            // A slave squad whose master is filed here goes with him, in his turn.
            if (world.Squads.Find(id) is not { } squad || SlaveInMasterSector(world, site, squad)) continue;

            state.Squads.Remove(id);
            KeepOrDrop(world, id, site, site);
        }

        // Squads that are slaves of one another: no master's turn took them.
        while (state.Squads.Count > 0)
        {
            int id = state.Squads[0];
            state.Squads.RemoveAt(0);
            if (world.Squads.Find(id) is not null) KeepOrDrop(world, id, site, site);
        }
    }

    /// <summary>
    /// Whether an unloaded sector keeps one more squad: only up to the number one of its group makes (<see cref="HomelessCount"/>), so sectors round
    /// where the player goes, and towns that traders stop at, do not pile them up (engine choice: the original keeps none). The one limit of
    /// <see cref="KeepWild"/>, for the squads a sector keeps (<see cref="KeptWildOf"/>), a save's homeless platoons in it and the squads of members
    /// left behind knocked out (<see cref="LeftBehind"/>, which <see cref="KeepRoamers"/> keeps) together. Those kept
    /// whatever the limit take no place in it: occupiers, persistent platoons, a code mod's spawns, those bound to a player
    /// (<see cref="BoundToPlayer(World, Platoon)"/>), and slaves while their master remains, so a master and his slaves are one squad whichever of
    /// them left first. One a code mod's veto keeps past the limit takes a place in it.
    /// </summary>
    bool SectorKeepsAnother(World world, int sector)
    {
        int most = HomelessCount(_data.Biomes!.Groups[_wildSites![sector].Group], _settings.PopulationMultiplier);
        if (most <= 0) return false;

        int kept = 0;
        foreach (var k in KeptWildOf(sector))
        {
            if (AiSystem.Occupies(_data.Ai, k.Stored.Package) || MasterRemains(world, k.Stored) || BoundToPlayer(world, k.Stored)) continue;
            if (++kept >= most) return false;
        }

        foreach (var p in world.Platoons.All)
        {
            if (p.State != PlatoonState.Unloaded || !SectorCounts(p) || SectorOf(p) != sector || p.ModSpawned || OriginalKeeps(p)) continue;
            if (BoundToPlayer(world, p)) continue;

            bool none = p.Saved is { } sp
                ? !HoldsSomeone(world, p, sp) || MasterRemains(world, p, sp)
                : LivingOf(world, p) == 0 || p.Stored is { } stored && MasterRemains(world, stored, p.Id);
            if (none) continue;
            if (++kept >= most) return false;
        }

        return true;
    }

    /// <summary>
    /// Whether a platoon is one a sector's limit counts (<see cref="SectorKeepsAnother"/>): a save's homeless one, or members left behind.
    /// </summary>
    bool SectorCounts(Platoon p) => p.Saved is { Wild: WildKind.Sector } || LeftBehind(p);

    /// <summary>
    /// The sector a homeless platoon counts against while out of the world: the one it stands in, else the nearest by zone (-1 in a world
    /// with none). Some zones with towns that squads stop at have no sector, their biome group making no homeless squads; a squad the population
    /// made still counts against the sector it came from there, which a save does not tell (engine choice).
    /// </summary>
    int SectorOf(Platoon p)
    {
        var zone = WorldLayout.ZoneOf(p.Position.X, p.Position.Y);
        if (SectorAt(zone) is >= 0 and var at) return at;

        // Ring by ring round the zone, until no farther ring can hold a nearer one.
        int nearest = -1, least = int.MaxValue;
        for (int ring = 1; ring <= WeatherAreas.Cells && ring * ring < least; ring++)
        {
            for (int dy = -ring; dy <= ring; dy++)
            {
                int step = Math.Abs(dy) == ring ? 1 : 2 * ring;
                for (int dx = -ring; dx <= ring; dx += step)
                {
                    int distance = dx * dx + dy * dy;
                    if (distance < least && SectorAt(new ZoneCoordinate(zone.X + dx, zone.Y + dy)) is >= 0 and var found)
                        (nearest, least) = (found, distance);
                }
            }
        }

        return nearest;
    }

    /// <summary>
    /// Whether <paramref name="p"/> is no passer-by but someone a player has to do with, whom a full sector does not drop: under a running
    /// contract (bought from slavery, bailed, freed or hired: <see cref="PlatoonContracts.Runs"/>), or laid in a bed (<see cref="LaidInBed"/>).
    /// </summary>
    static bool BoundToPlayer(World world, Platoon p) =>
        PlatoonContracts.AiOf(world, p) is { } ai && PlatoonContracts.Runs(ai, world.GameHours) || LaidInBed(world, p);

    /// <summary>
    /// The same for a homeless squad without a platoon.
    /// </summary>
    static bool BoundToPlayer(World world, Squad squad) =>
        Saving.AiSave.OfSquad(squad) is { } ai && (PlatoonContracts.Runs(ai, world.GameHours) || AllInBed(world, squad));

    /// <summary>
    /// The same for a homeless squad kept as its characters.
    /// </summary>
    static bool BoundToPlayer(World world, StoredSquad stored) =>
        stored.Ai is { } ai && (PlatoonContracts.Runs(ai, world.GameHours) || AllInBed(stored));

    /// <summary>
    /// Whether <paramref name="p"/>, a homeless platoon (<see cref="SectorCounts"/>) leaving the world with <paramref name="squad"/>, finds its
    /// sector full (<see cref="SectorKeepsAnother"/>): one only a Meitou switch would keep, that no code mod holds, not bound to a player
    /// (<see cref="BoundToPlayer(World, Platoon)"/>), and no slaves whose master is in the world or kept.
    /// </summary>
    bool SectorFull(World world, Platoon p, Squad squad)
    {
        if (_wildSites is null || p.ModSpawned || !SectorCounts(p) || OriginalKeeps(p) || BoundToPlayer(world, p)) return false;
        if (SectorOf(p) is not (>= 0 and var sector) || SectorKeepsAnother(world, sector)) return false;

        return !MasterRemains(world, squad) && !world.RemovalVetoes.KeepsPlatoon(world, p.Id, Bodies.RemovalKind.PlatoonDespawned);
    }

    /// <summary>
    /// Whether any living slave in <paramref name="squad"/> has a master squad that is in the world or kept out of it. An escaped one counts too: a
    /// master that leaves the world a little before his slaves makes them escape (<see cref="Kidnap.SlaveEscape"/>), and takes them again when they
    /// are both back.
    /// </summary>
    bool MasterRemains(World world, Squad squad)
    {
        foreach (var m in squad.Members)
            if (Living(world, m) && MasterRemains(world, world.Characters.Cold(m.Slot), squad.Id, squad.PlatoonId)) return true;

        return false;
    }

    /// <summary>
    /// <see cref="MasterRemains(World, Squad)"/> for a squad kept as its characters.
    /// </summary>
    bool MasterRemains(World world, StoredSquad stored, int platoon = -1)
    {
        foreach (var m in stored.Members)
            if (MasterRemains(world, m.Cold, stored.SquadId, platoon)) return true;

        return false;
    }

    /// <summary>
    /// <see cref="MasterRemains(World, Squad)"/> for a save's platoon out of the world: its stored squad, else its saved members, one not made
    /// since the load by the owner its save names (<see cref="Saving.SlaveSave.OwnerPlatoon"/>).
    /// </summary>
    bool MasterRemains(World world, Platoon p, Saving.SavedPlatoon sp)
    {
        if (p.Stored is { Members.Count: > 0 } stored) return MasterRemains(world, stored, p.Id);

        foreach (var m in sp.Members)
        {
            if (m.IsDead || m.Gone) continue;

            bool remains = m.Cold is { } cold
                ? MasterRemains(world, cold, sp.SquadId, p.Id)
                : Saving.SlaveSave.OwnerPlatoon(world, m) is { } owner && owner.Id != p.Id;
            if (remains) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether a character is a slave, or an escaped one, of a squad other than its own (<paramref name="squad"/>, of <paramref name="platoon"/>)
    /// that is in the world or kept. One still waiting for the owner its save names goes by that owner's platoon
    /// (<see cref="Crime.ArrestSystem.SavedOwnerPlatoon"/>).
    /// </summary>
    bool MasterRemains(World world, CharacterCold? slave, int squad, int platoon)
    {
        if (slave is not { SlaveState: 1 or 2, SlaveMaster: var master }) return false;
        if (master < 0) return Crime.ArrestSystem.SavedOwnerPlatoon(world, slave) is { } owner && owner.Id != platoon;

        return master != squad && (world.Squads.Find(master) is not null || KeptAway(world, master));
    }

    /// <summary>
    /// Whether the characters of squad <paramref name="squadId"/>, which left the world, are kept: stored, or with a save's platoon.
    /// </summary>
    bool KeptAway(World world, int squadId)
    {
        foreach (var stored in StoredSquads(world))
            if (stored.SquadId == squadId && stored.Members.Count > 0) return true;

        foreach (var p in world.Platoons.All)
            if (p is { State: not PlatoonState.Loaded, Saved: { } sp } && sp.SquadId == squadId) return true;

        return false;
    }

    /// <summary>
    /// Drops the slave squads out of the world that only <see cref="KeepWild"/> keeps and whose master is <paramref name="masterId"/>, a homeless
    /// squad its full sector did not keep (<see cref="SectorKeepsAnother"/>): a wild site's kept ones and platoons, as <see cref="RefileSlaves"/>
    /// drops those filed with it, and theirs. A code mod's veto keeps one (<see cref="VetoKeeps(World, StoredSquad)"/>); those of
    /// <paramref name="stay"/>, kept as they left with him, are not asked for again, and one that has another master who remains stays with that one.
    /// Its other slaves in the world stay there, as they may be in view, and count as any squad when they leave.
    /// </summary>
    void DropKeptSlaves(World world, int masterId, List<int>? stay = null)
    {
        var masters = new List<int> { masterId };
        for (int i = 0; i < masters.Count; i++) DropKeptSlavesOf(world, masters[i], stay, masters);
    }

    /// <summary>
    /// <see cref="DropKeptSlaves"/> for the slaves of <paramref name="masterId"/> alone; each squad dropped is added to
    /// <paramref name="gone"/> (its own slaves are next).
    /// </summary>
    void DropKeptSlavesOf(World world, int masterId, List<int>? stay, List<int> gone)
    {
        bool Obeys(CharacterCold? c) => c is { SlaveState: 1 or 2 } && c.SlaveMaster == masterId;
        foreach (int site in _keptWild.Keys.ToArray())
        {
            var kept = _keptWild[site];
            for (int i = kept.Count - 1; i >= 0; i--)
            {
                var stored = kept[i].Stored;
                if (AiSystem.Occupies(_data.Ai, stored.Package) || !stored.Members.Any(m => Obeys(m.Cold))) continue;
                if (MasterRemains(world, stored) || stay?.Contains(stored.SquadId) == true || VetoKeeps(world, stored)) continue;

                ReleaseUniques(world, stored);
                NoteCarriedGone(world, stored);
                kept.RemoveAt(i);
                if (stored.SquadId >= 0) gone.Add(stored.SquadId);
            }

            if (kept.Count == 0) _keptWild.Remove(site);
        }

        foreach (var p in world.Platoons.All)
        {
            if (p.State != PlatoonState.Unloaded || p.Pinned || p.ModSpawned || !HeldByWildSwitch(p) || OriginalKeeps(p)) continue;

            bool obeys = p.Stored?.Members.Any(m => Obeys(m.Cold)) == true || p.Saved?.Members.Any(m => Obeys(m.Cold)) == true;
            if (!obeys || (p.Saved is { } sp ? MasterRemains(world, p, sp) : MasterRemains(world, p.Stored!, p.Id))) continue;
            if (world.RemovalVetoes.KeepsPlatoon(world, p.Id, Bodies.RemovalKind.PlatoonDespawned)) continue;

            if ((p.Stored?.SquadId ?? p.Saved?.SquadId) is >= 0 and var squad) gone.Add(squad);
            Despawn(world, p);
        }
    }

    /// <summary>
    /// Whether any living slave in <paramref name="squad"/> obeys a master squad still filed in wild site <paramref name="site"/>.
    /// </summary>
    bool SlaveInMasterSector(World world, int site, Squad squad)
    {
        var table = world.Characters;
        foreach (var m in squad.Members)
        {
            if (Living(world, m) && table.Cold(m.Slot) is { SlaveState: 1, SlaveMaster: >= 0 } c
                && _wildStates![site].Squads.Contains(c.SlaveMaster))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Moves, keeps or drops any slave squads in <paramref name="from"/> whose living slaves obey master <paramref name="masterId"/> alongside it,
    /// and theirs with them; a slave squad that would be dropped is kept when a code mod's veto keeps it (<see cref="VetoKeeps(World, Squad)"/>),
    /// else those it has out of the world go too (<see cref="DropKeptSlaves"/>). With <see cref="KeepWild"/> one that has another master who remains
    /// (<see cref="MasterRemains(World, Squad)"/>) stays filed there when <paramref name="masterId"/> is dropped. Returns the ids of those kept
    /// (null: none).
    /// </summary>
    List<int>? RefileSlaves(World world, int masterId, int from, int to, bool keep, bool loaded)
    {
        // Those with another master who remains wait for his turn: one filed here may be kept, and takes them.
        int[] filed = _wildStates![from].Squads.ToArray();
        List<int>? stay = null, waiting = null;
        for (int i = 0; i < filed.Length + (waiting?.Count ?? 0); i++)
        {
            bool waited = i >= filed.Length;
            int sId = waited ? waiting![i - filed.Length] : filed[i];
            if (world.Squads.Find(sId) is not { } slaves || !ObeysMaster(world, slaves, masterId)) continue;

            // Gone already with other slaves of his.
            if (!_wildStates[from].Squads.Contains(sId)) continue;

            if (!keep && !loaded && MasterRemains(world, slaves))
            {
                if (!waited) (waiting ??= []).Add(sId);
                if (!waited || KeepWild) continue;
            }

            _wildStates[from].Squads.Remove(sId);

            _outsideSince.Remove(sId);
            if (loaded)
            {
                _wildStates[to].Squads.Add(sId);
                RefileSlaves(world, sId, from, to, keep, loaded);
                continue;
            }

            SplitLeaving(world, sId);
            var one = new SiteState();
            one.Squads.Add(sId);
            bool stays = keep || VetoKeeps(world, slaves);
            if (stays)
            {
                (stay ??= []).Add(sId);
                KeepAlso(world, to, one);
            }
            else
            {
                Drop(world, one);
            }

            if (RefileSlaves(world, sId, from, to, stays, loaded) is { } theirs) (stay ??= []).AddRange(theirs);
            if (!stays && KeepWild) DropKeptSlaves(world, sId, stay);
        }

        return stay;
    }

    /// <summary>
    /// Whether any living slave in <paramref name="slaves"/> obeys <paramref name="masterId"/>.
    /// </summary>
    static bool ObeysMaster(World world, Squad slaves, int masterId)
    {
        var table = world.Characters;
        foreach (var m in slaves.Members)
        {
            if (Living(world, m) && table.Cold(m.Slot) is { SlaveState: 1 } c && c.SlaveMaster == masterId) return true;
        }

        return false;
    }

    /// <summary>
    /// One squad's patrol (<c>Task_Patrol</c>): when its leader acts a PATROL goal or order (<see cref="CharacterCold.Patrols"/>), it draws the next
    /// point once it reaches the last (<see cref="PatrolPoint"/>) and walks to it. Every squad does, homeless or not, whatever its package's mission town (a
    /// cannibal retreat's nest squad too, #1107): the picker's only caller is the patrol task, which reads only the platoon's <c>PatrolInfo</c>
    /// (<c>FUN_1408fd6c0</c>, <c>FUN_1408fe0d0</c>, <b>Verified</b>).
    /// </summary>
    void PatrolStep(World world, Squad squad, int slot, int group, ZoneCoordinate zone)
    {
        var table = world.Characters;

        // The patrol is walked by the squad's effective leader (FUN_140792b90): a member standing in for a leader who is down (docs/game/ai-tasks.md
        // "Precedence" step 4 gives it the leader's goals). Read without caching a backup: every squad passes here, patrolling or not.
        if (table.TryResolveNext(ActingLeader(world, squad), out int lead)) slot = lead;
        if (!table.Has(ColdColumn.Patrol, slot)) return;
        _patrolSeen.Add(squad.Id);
        var at = new Vector2(table.Previous[slot].Position.X, table.Previous[slot].Position.Z);
        _homelessPatrols.TryGetValue(squad.Id, out var patrol);

        // The next is drawn near the point, or once the leader's move to it is over, also short of it (Task_Patrol's update, FUN_1405c6b30 mode 1).
        bool near = Vector2.DistanceSquared(at, patrol.Point) <= patrol.Arrive * patrol.Arrive;
        if (patrol.Picks > 0 && squad.PatrolPoint is not null && !near && !AiSystem.PatrolMoveOver(table.Previous[slot], patrol.Point)) return;

        if (PatrolPoint(world, squad, group, zone, at, patrol.Picks) is not { } next)
        {
            // Advance picks on failure so the next pass hashes a fresh sector/spot instead of deterministically retrying the same failing one forever.
            _homelessPatrols[squad.Id] = (patrol.Point, patrol.Picks + 1, patrol.Arrive);
            return;
        }

        _homelessPatrols[squad.Id] = (next.Point, patrol.Picks + 1, PointArrive);
        squad.PatrolPoint = next.Point;
        if (world.Settings.Server is not null && table.Cold(slot)?.Ai is { } mind) mind.Replan = true;
    }

    /// <summary>
    /// Resolves the living effective leader of <paramref name="squad"/> for patrol tracking, falling back to <see cref="ActingLeader"/> when
    /// <see cref="Squad.Leader"/> is dead or down.
    /// </summary>
    bool TryPatrolLeader(World world, CharacterTable table, Squad squad, out int slot)
    {
        var leader = ActingLeader(world, squad);
        return table.TryResolveNext(leader, out slot) && table.IsAlive(leader);
    }

    /// <summary>
    /// The loaded squads outside the homeless sectors (a town's, a platoon's) whose leader acts a PATROL goal walk from sector to sector as well
    /// (a2-011).
    /// </summary>
    void PatrolLoadedSquads(World world)
    {
        var table = world.Characters;
        foreach (var squad in world.Squads.All)
        {
            if (_sectorSeen.Contains(squad.Id) || !TryPatrolLeader(world, table, squad, out int slot)) continue;
            PatrolFromPlace(world, squad, slot);
        }
    }

    /// <summary>
    /// <see cref="PatrolStep"/> from the sector the leader in <paramref name="slot"/> stands in.
    /// </summary>
    void PatrolFromPlace(World world, Squad squad, int slot)
    {
        var p = world.Characters.Previous[slot].Position;
        var (cx, cz) = WeatherAreas.CellOf(p.X, p.Z);
        int group = PatrolGroupOf(world, squad, _data.Biomes!.GroupOf(cx, cz));
        if (group >= 0) PatrolStep(world, squad, slot, group, new ZoneCoordinate(cx, cz));
    }

    /// <summary>
    /// The biome group a squad's patrol keeps to (<see cref="Squad.PatrolGroup"/>), fixed at its first patrol pass (patrolling or not, an engine
    /// reading of the original's first patrol): a save's platoon's <c>map area sid</c>,
    /// else <paramref name="standing"/> (its sector's group, or the one it stands in). The original sets the <c>PatrolInfo</c> group once, from the
    /// spawn's group or the saved <c>map area sid</c> (<c>FUN_1407ecdc0</c>, <c>FUN_1407ed0f0</c>), else from the platoon's place at its first
    /// patrol (<c>FUN_1407ee130</c>), and never again, so a squad that chased or wandered into another region patrols back to its own (#2655).
    /// </summary>
    int PatrolGroupOf(World world, Squad squad, int standing)
    {
        if (squad.PatrolGroup >= 0) return squad.PatrolGroup;

        squad.PatrolGroup = SavedPatrolGroup(world, squad) is var saved and >= 0 ? saved : standing;
        return squad.PatrolGroup;
    }

    /// <summary>
    /// The group a save's platoon names as its <c>map area sid</c> (-1: none, not a save's platoon, or no group of that id). The original looks an
    /// unknown id up as <c>1357-gamedata.base</c>, which no data has, so it gets no group either (<c>FUN_1407ed0f0</c>) and the first patrol sets it.
    /// </summary>
    int SavedPatrolGroup(World world, Squad squad)
    {
        if (squad.PlatoonId < 0 || world.Platoons.Find(squad.PlatoonId)?.Saved is not { } saved) return -1;
        if (!saved.Source.Record.Strings.TryGetValue("map area sid", out string? id) || id.Length == 0) return -1;

        var groups = _data.Biomes!.Groups;
        for (int g = 0; g < groups.Count; g++)
            if (groups[g].Id == id) return g;

        return -1;
    }

    /// <summary>
    /// The next point of a patrol from <paramref name="at"/> (<c>FUN_1408fc730</c>): a neighbouring sector of the group by
    /// <see cref="SectorWeight"/>, then in it a town (a player's at even odds with weight 1, another's at 1 in 4 with weight 0.2) when the
    /// template approaches towns, whose point is <see cref="OutsideTown"/> (<c>Town</c> true), else a placed spot (<c>FUN_1408f50d0</c>); null
    /// when none is found.
    /// </summary>
    (Vector2 Point, bool Town)? PatrolPoint(World world, Squad squad, int group, ZoneCoordinate zone, Vector2 at, int picks)
    {
        ulong key = Rng.Mix(SeedSalts.HomelessPatrol ^ (ulong)squad.Id << 20 ^ (uint)picks);
        ulong n = 0;
        ulong Roll() => Rng.Hash(world.Seed, key, RngPurpose.Wander, n++);

        var here = WeatherAreas.CellOf(at.X, at.Y);
        var local = LocalPatrol.For(world, squad, here);
        var home = HomeFor(world, squad, zone, at).Cell;

        // A homeless squad may have been assigned a distant faction town. Keep nearby home tethers, but don't send it across the map.
        if (local is { } range && home is { } townCell && LocalPatrol.Distance(range.Origin, townCell) > 1) home = null;

        var (tx, tz) = PatrolSector(group, here, home, squad.Town >= 0, local, Roll);

        // Out of its group with no neighbour of it (a squad that strayed across a region border): the original's fallback (FUN_1408fc1a0) gives
        // a point of the group, so it walks back (#2655).
        if (_data.Biomes!.GroupOf(tx, tz) == group)
        {
            if (ApproachesTowns(squad.TemplateId) && TownInSector(world, new ZoneCoordinate(tx, tz), Roll) is { } town)
            {
                return (OutsideTown(world, town), true);
            }

            if (PatrolSpot(world, tx, tz, key) is { } spot) return (spot, false);
        }

        var fallback = GroupSpot(world, group, key, Roll(), local);
        return fallback is { } placed ? (placed, false) : null;
    }

    /// <summary>
    /// Draws a neighbour by biome, home range and crowding. A server's local patrols also weigh the return toward their spawn.
    /// </summary>
    (int X, int Z) PatrolSector(int group, (int X, int Z) here, (int X, int Z)? home, bool ownsTown, LocalPatrol? local, Func<ulong> roll)
    {
        var (cx, cz) = here;
        Span<(int X, int Z)> near = stackalloc (int, int)[4];
        Span<float> weight = stackalloc float[4];
        bool diagonal = Rng.Float(roll()) < 0.5f;
        int count = 0;
        float sum = 0;

        // A squad with a town of its own that no neighbour ties to (it came into the world far from home: a released raid, a save's traveller, a
        // mod's spawn) draws among the neighbours with no tether (second pass; engine choice: the original's fallback, FUN_1408fc1a0, takes the
        // first active sector of the group, also ignoring the tether, so both stay round the loaded sectors), where a point of the home's
        // sector would walk it home across the map.
        for (int pass = 0; pass < (ownsTown ? 2 : 1) && count == 0; pass++)
        {
            for (int k = 0; k < 4; k++)
            {
                (int X, int Z) cell = diagonal
                    ? (cx + ((k & 1) == 0 ? 1 : -1), cz + (k < 2 ? 1 : -1))
                    : k switch { 0 => (cx + 1, cz), 1 => (cx, cz + 1), 2 => (cx - 1, cz), _ => (cx, cz - 1) };
                if (_data.Biomes!.GroupOf(cell.X, cell.Z) != group) continue;

                // The tether: a homed squad's sectors are within one of its home's (FUN_1408f5ad0's range factor, near 0 and far 1 from
                // Task_Patrol's start).
                if (pass == 0 && home is { } h && LocalPatrol.Distance(cell, h) > 1) continue;

                weight[count] = SectorWeight(new ZoneCoordinate(cell.X, cell.Z)) * (local?.Weight(cell) ?? 1);
                sum += weight[count];
                near[count++] = cell;
            }
        }

        int drawn = 0;
        for (float r = Rng.Float(roll()) * sum; drawn < count - 1 && r >= weight[drawn]; drawn++) r -= weight[drawn];
        if (count > 0) return near[drawn];

        // No neighbour: for a homeless squad a point of its home's sector, else of its own (engine choice; the original goes to its fallback,
        // FUN_1408fc1a0, which here takes over only where the drawn sector has no spot: GroupSpot).
        return !ownsTown && home is { } back ? back : here;
    }

    /// <summary>
    /// A patrol's spot in sector (<paramref name="x"/>, <paramref name="z"/>) (<c>FUN_1408f50d0</c> with the patrol's arguments); null when none.
    /// </summary>
    Vector2? PatrolSpot(World world, int x, int z, ulong key)
    {
        var (minX, minZ, maxX, maxZ) = WeatherAreas.CellRect(x, z);
        return PlaceInSector(minX, minZ, maxX, maxZ, -1, world.Seed, key, world.Walkability, RegionsOf(world), null, SideOf(world).Towns);
    }

    /// <summary>
    /// The patrol's fallback where the drawn sector has no spot (<c>FUN_1408fc1a0</c>, <b>Verified</b>; docs/game/factions-squads-towns.md "Patrol
    /// task"): the first active sector of <paramref name="group"/> in sector order (x, then z) but the one in view, a town's and one holding 2 or more
    /// uncounted platoons where a spot is found, else a spot of a random sector of the group (<paramref name="roll"/>). Without it a leader
    /// whose drawn sector is open sea drew the same nothing at every pass and its squad stood in the water (#2161).
    /// </summary>
    Vector2? GroupSpot(World world, int group, ulong key, ulong roll, LocalPatrol? local)
    {
        if (!_groupSectors.TryGetValue(group, out var sectors)) _groupSectors[group] = sectors = SectorsOf(world, group);
        if (local is { } patrol)
        {
            return NearbyGroupSpot(world, sectors.Eligible, key, patrol) ?? NearbyGroupSpot(world, sectors.Excluded, key, patrol);
        }

        foreach (var zone in sectors.Active)
        {
            if (PatrolSpot(world, zone.X, zone.Y, key) is { } spot) return spot;
        }

        if (sectors.All.Count == 0) return null;
        var (cx, cz) = sectors.All[Rng.Int(roll, sectors.All.Count)];
        return PatrolSpot(world, cx, cz, key);
    }

    /// <summary>
    /// Try the closest sectors of the patrol's group first, breaking ties toward the origin. A remote camera must not draw the patrol away.
    /// Try farther rings when the coast, walls or terrain rule out all the nearby spots.
    /// </summary>
    Vector2? NearbyGroupSpot(World world, List<(int X, int Z)> cells, ulong key, LocalPatrol patrol)
    {
        int ring = 0;
        while (ring != int.MaxValue)
        {
            int next = int.MaxValue;
            int best = int.MaxValue;
            Vector2? target = null;
            foreach (var cell in cells)
            {
                int distance = LocalPatrol.Distance(patrol.Here, cell);
                if (distance > ring) next = Math.Min(next, distance);
                if (distance != ring) continue;

                int back = LocalPatrol.Distance(patrol.Origin, cell);
                if (back >= best || PatrolSpot(world, cell.X, cell.Z, key) is not { } spot) continue;

                target = spot;
                best = back;
            }

            if (target is not null) return target;
            ring = next;
        }

        return null;
    }

    /// <summary>
    /// The original fallback tries eligible active sectors in sector order, then a random one from the whole group. Local patrols try
    /// eligible sectors by proximity regardless of who has them loaded, then the remaining sectors if placement failed everywhere else.
    /// </summary>
    readonly record struct GroupSectors(List<ZoneCoordinate> Active, List<(int X, int Z)> All,
        List<(int X, int Z)> Eligible, List<(int X, int Z)> Excluded);

    /// <summary>
    /// The sectors of <paramref name="group"/> as they are now (<see cref="GroupSectors"/>).
    /// </summary>
    GroupSectors SectorsOf(World world, int group)
    {
        var biomes = _data.Biomes!;
        var towns = SideOf(world).TownZones;
        var uncounted = UncountedPlatoons(world);
        var sectors = new GroupSectors([], [], [], []);
        bool local = world.Settings.Server?.LocalPatrols == true;
        for (int x = 0; x < WeatherAreas.Cells; x++)
        {
            for (int z = 0; z < WeatherAreas.Cells; z++)
            {
                if (biomes.GroupOf(x, z) != group) continue;

                sectors.All.Add((x, z));
                var zone = new ZoneCoordinate(x, z);
                bool active = _active.Contains(zone);
                if (!local && !active) continue;

                bool eligible = !InView(zone) && !towns.Contains(zone) && uncounted.GetValueOrDefault(zone) < 2;
                if (eligible && active) sectors.Active.Add(zone);
                if (local) (eligible ? sectors.Eligible : sectors.Excluded).Add((x, z));
            }
        }

        return sectors;
    }

    /// <summary>
    /// The platoons a sector files in its uncounted set (<c>FUN_1408f6c80</c>: set +0x38, its size +0x48), by the zone they stand in.
    /// </summary>
    Dictionary<ZoneCoordinate, int> UncountedPlatoons(World world)
    {
        var count = new Dictionary<ZoneCoordinate, int>();
        foreach (var p in world.Platoons.All)
        {
            if (!Uncounted(p)) continue;
            var zone = WorldLayout.ZoneOf(p.Position.X, p.Position.Y);
            count[zone] = count.GetValueOrDefault(zone) + 1;
        }

        return count;
    }

    /// <summary>
    /// Whether a sector files the platoon in its uncounted set, not its load (docs/game/factions-squads-towns.md "Sector and nest counts"): a
    /// persistent one (including a town's own pinned resident platoon that has not been declared dead or cleared, <c>FUN_14057f820</c>), one in a
    /// live campaign, or a nest's.
    /// </summary>
    bool Uncounted(Platoon p) =>
        p.Saved?.Wild == WildKind.Nest || p.Campaign is not null || PersistentPlatoon(p)
        || p.Pinned && !p.Dead && !p.PersistentCleared;

    /// <summary>
    /// The zone of the sector in view (<c>DAT_142135230</c>, set every frame from the GameWorld +0x580 object's place): the focus as RefreshZones
    /// takes it, else the first player character's; null with neither.
    /// </summary>
    ZoneCoordinate? ViewZone() =>
        (_focus ?? (this._players.Count > 0 ? this._players[0] : null)) is { } eye ? WorldLayout.ZoneOf(eye.X, eye.Z) : null;

    /// <summary>
    /// Whether <paramref name="zone"/> is the sector in view (<see cref="ViewZone"/>); a server's world has one for each camera that counts
    /// (<see cref="SeatCameras"/>).
    /// </summary>
    bool InView(ZoneCoordinate zone) => _world?.Settings.Server is not null ? _cameras.InView(zone) : ViewZone() == zone;

    /// <summary>
    /// A patrol's town in the drawn sector (<c>TownList::getTownsInArea</c>, docs/game/factions-squads-towns.md "Patrol task" step 3): the towns
    /// standing in <paramref name="sector"/>, the placed ones (no nest markers, points of interest or null towns) then those the players built
    /// (the original's one list holds both), each a player's at even odds with weight 1, another's at 1 in 4 with weight 0.2, a running weighted
    /// pick; null when none is drawn.
    /// </summary>
    CampaignTown? TownInSector(World world, ZoneCoordinate sector, Func<ulong> roll)
    {
        var side = SideOf(world);
        float total = 0;
        CampaignTown? pick = null;
        void Offer(CampaignTown town, int owner)
        {
            bool players = side.IsPlayer(owner);
            if (Rng.Float(roll()) >= (players ? 0.5f : 0.25f)) return;

            float w = players ? 1 : 0.2f;
            total += w;
            if (Rng.Float(roll()) * total < w) pick = town;
        }

        foreach (var s in _data.Sites)
        {
            if (s.Town.Type is TownType.NestMarker or TownType.PointOfInterest or TownType.Null || s.Zone != sector) continue;
            Offer(CampaignTown.OfSite(s.Index), _data.FactionOfSite(s.Index));
        }

        foreach (var t in side.Towns)
            if (WorldLayout.ZoneOf(t.Position.X, t.Position.Z) == sector) Offer(CampaignTown.OfPlayer(t.Number), t.Owner);
        return pick;
    }

    /// <summary>
    /// A town's patrol waypoint (Town vfunc <c>0x38</c>): the first of its gate set (<c>is gateway</c>), in list order, that is a gate with a door
    /// (not a ruin) outside the town walls (gate code 0, or unknown) or another wall with <c>interior</c> references, moved
    /// <see cref="TownExit.Offset"/> on as <see cref="TownExit"/> moves it; the town's position when none is; without gates past the door at the
    /// town's centre (<see cref="TownExit.Of(World, PopulationData, IGateRegions?, CampaignTown, Dictionary{string, Meitou.Data.GameRecord?})"/>: a
    /// placed town's or one a player built).
    /// </summary>
    Vector2 OutsideTown(World world, CampaignTown town)
    {
        _locks ??= world.Systems.OfType<Locks.LockSystem>().FirstOrDefault();
        return TownExit.Of(world, _data, _locks?.Regions, town, _gateCache);
    }

    /// <summary>
    /// A neighbour's weight in a patrol's pick (<c>FUN_1408f5ad0</c>, disassembly, <b>Verified</b>): 1 when its zone is not active; active, by its
    /// load n (<see cref="PatrolWeight"/>).
    /// </summary>
    float SectorWeight(ZoneCoordinate zone) => !_active.Contains(zone) ? 1 : PatrolWeight(_patrolStanding.GetValueOrDefault(zone));

    /// <summary>
    /// An active sector's weight for load n: 10 when empty, a flat 5 below 2, 1 at 2, 1 / n above (the constants 10, 2, 5, 1 of
    /// <c>FUN_1408f5ad0</c>).
    /// </summary>
    internal static float PatrolWeight(float n) => n == 0 ? 10 : n < 2 ? 5 : n > 2 ? 1 / n : 1;

    /// <summary>
    /// Every non-persistent platoon not homed to a nest counts in the area sector of its place (<c>FUN_1407ebd00</c> -> <c>FUN_1408f6c80</c> /
    /// <c>FUN_1408f68a0</c>, <b>Verified</b>), town roamers, stand-ins and a save's homeless platoons too: 1 when intact, 0.5 when not
    /// (<c>FUN_1408f6d20</c>). The homeless squads the wild sites made are added by the callers; the platoons made for a wild site are not
    /// counted twice. An unloaded platoon held only by a Meitou keep switch does not count: the original destroyed it as it left.
    /// </summary>
    void AddPlatoonLoad(World world, Dictionary<ZoneCoordinate, float> load, Dictionary<ZoneCoordinate, int>? intactIn)
    {
        foreach (var p in world.Platoons.All)
        {
            // A save's homeless platoon counts like any other; a nest's is homed to its nest.
            if (Uncounted(p)) continue;

            // One out of the world that only a Meitou keep switch holds (KeepWild, KeepRoamers) is one the original destroyed as it left (#1969:
            // a save's desert squads kept at the edge of the loaded block filled the island, and no new squad came).
            if (p.State == PlatoonState.Unloaded && !OriginalKeeps(p) && Kept(p)) continue;

            var zone = WorldLayout.ZoneOf(p.Position.X, p.Position.Y);
            bool intact = Intact(world, p);
            load[zone] = load.GetValueOrDefault(zone) + (intact ? 1 : 0.5f);
            if (intact && intactIn is not null) intactIn[zone] = intactIn.GetValueOrDefault(zone) + 1;
        }
    }

    /// <summary>
    /// Whether the squad is a save's homeless platoon: the original writes such a platoon with no <c>hometown</c> and reads none back, so its
    /// patrol has no home and no tether (<c>Task_Patrol</c>'s start, range (1, 2) without one) and it wanders out of the loaded sectors, which
    /// makes room for new squads (#1969: tethered to a home round the loaded block, a save's squads filled the island for hours).
    /// </summary>
    static bool SavedHomeless(World world, Squad squad) =>
        squad.Town < 0 && squad.PlatoonId >= 0 && world.Platoons.Find(squad.PlatoonId)?.Saved is { Wild: WildKind.Sector };

    /// <summary>
    /// A homeless squad's home, worked out once and kept (<see cref="_homelessHomes"/>): none for a save's homeless platoon, else
    /// <see cref="HomeOf"/> from <paramref name="zone"/> and <paramref name="at"/>. Engine choice: decided in the first patrol pass that finds it in
    /// its sector (<see cref="PatrolHomeless"/>) rather than as it is made, so saved and kept squads get one too. A squad a campaign drafts keeps it.
    /// </summary>
    HomelessHome HomeFor(World world, Squad squad, ZoneCoordinate zone, Vector2 at)
    {
        if (_homelessHomes.TryGetValue(squad.Id, out var known)) return known;

        var home = HomelessHome.None;
        if (!SavedHomeless(world, squad) && HomeOf(squad, zone, at, SideOf(world).Towns, out int site) is { } place)
            home = new HomelessHome { Cell = WeatherAreas.CellOf(place.X, place.Y), Site = site >= 0 ? site : -2 };

        _homelessHomes[squad.Id] = home;
        return home;
    }

    /// <summary>
    /// The home town of a squad with no town of its own, as already known (it works nothing out, so a window may ask): the nest it was made for,
    /// else its home as first worked out (<see cref="HomeFor"/>); null when that home is a nest, none without one or before the squad first
    /// asked for it.
    /// </summary>
    internal CampaignTown? KeptHomeTown(int squad)
    {
        if (NestSiteOf(squad) is >= 0 and var nest) return CampaignTown.OfNest(nest);
        if (!_homelessHomes.TryGetValue(squad, out var home) || home.Site == -1) return CampaignTown.None;

        return home.Site >= 0 ? CampaignTown.OfSite(home.Site) : null;
    }

    /// <summary>
    /// The site of a homeless squad's home town (<see cref="HomeFor"/> from its leader's place): -1 for none, -2 for a nest.
    /// </summary>
    int HomeSite(World world, Squad squad, ZoneCoordinate zone) =>
        HomeFor(world, squad, zone, PlatoonPosition(world, squad, new Vector2(squad.Position.X, squad.Position.Z))).Site;

    /// <summary>
    /// The one way to read a homeless squad's home town; never repeat the rule inline. A squad with a town of its own (a town's squad, a platoon out
    /// of one) has that town (<c>Task_Patrol</c> reads the platoon's home town, docs/game/factions-squads-towns.md "Patrol task", <b>Verified</b>;
    /// that this is the town the platoon was made out of is Meitou's reading). Else a homeless squad's (<c>FUN_1408f8060</c>, then
    /// <c>Ownerships::setHomeTown</c>), measured from <paramref name="at"/>: the town nearest its sector's centre, of the town list with the towns
    /// the players built (<paramref name="towns"/>), when it is a placed town of the squad's faction; else the faction's nearest town, or its
    /// nearest nest when that is 9216 nearer, none beyond 50000. Returns the home's place, null when none (no faction, or no town of it);
    /// <paramref name="site"/> is the town's site, -1 for a nest or none.
    /// </summary>
    Vector2? HomeOf(Squad squad, ZoneCoordinate zone, Vector2 at, OutpostSpot[] towns, out int site)
    {
        site = -1;
        if (squad.Town >= 0 && squad.Town < _data.Sites.Count)
        {
            site = squad.Town;
            var own = _data.Sites[squad.Town].Position;
            return new Vector2(own.X, own.Z);
        }

        if (squad.Faction < 0) return null;
        var (minX, minZ, maxX, maxZ) = WeatherAreas.CellRect(zone.X, zone.Y);
        var centre = new Vector2((minX + maxX) / 2, (minZ + maxZ) / 2);
        if (NearestTown(_data, centre, towns, out _) is { Site: { } local } town && town.Faction == squad.Faction)
        {
            site = local.Index;
            return town.Centre;
        }

        return FactionHome(squad.Faction, at, out site);
    }

    /// <summary>
    /// A homeless squad's home when the town nearest its sector is not its faction's (<see cref="HomeOf"/>): the faction's town nearest
    /// <paramref name="at"/>, or its nearest nest when that is 9216 nearer, none beyond 50000.
    /// </summary>
    Vector2? FactionHome(int faction, Vector2 at, out int site)
    {
        site = -1;
        float town = float.MaxValue, nest = float.MaxValue;
        Vector2 townAt = default, nestAt = default;
        int townSite = -1;
        foreach (var s in _data.Sites)
        {
            if (s.Town.Type is TownType.NestMarker or TownType.PointOfInterest or TownType.Null || _data.FactionOfSite(s.Index) != faction) continue;

            var p = new Vector2(s.Position.X, s.Position.Z);
            if (Vector2.Distance(at, p) is var d && d < town) (town, townAt, townSite) = (d, p, s.Index);
        }

        for (int i = 0; i < _wildSites!.Count; i++)
        {
            if (_wildSites[i] is not { Kind: WildKind.Nest } w || w.Faction != faction) continue;

            var p = _wildCentres[i] ?? w.Spots[0];
            if (Vector2.Distance(at, p) is var d && d < nest) (nest, nestAt) = (d, p);
        }

        if (town == float.MaxValue) return null;
        if (nest + 9216 < town) return nest > 50000 ? null : nestAt;
        if (town > 50000) return null;

        site = townSite;
        return townAt;
    }

    /// <summary>
    /// Whether a squad template's patrol approaches towns (cached).
    /// </summary>
    bool ApproachesTowns(string templateId)
    {
        if (!_approachesTowns.TryGetValue(templateId, out bool yes))
        {
            _approachesTowns[templateId] = yes = _data.Db.Find(templateId) is { } r && SquadFactory.IsTemplate(r)
                && SquadTemplate.From(r).PatrolApproachesTowns;
        }

        return yes;
    }

    /// <summary>
    /// One island of loaded sectors in a refill (<see cref="RefillSectors"/>).
    /// </summary>
    sealed class SectorIsland
    {
        /// <summary>
        /// Its loaded sectors' sites.
        /// </summary>
        public readonly List<int> Sectors = [];
        /// <summary>
        /// For each of <see cref="Sectors"/>, whether the town nearest it stands in it (<see cref="OwnTown"/>).
        /// </summary>
        public readonly List<bool> OwnTowns = [];
        /// <summary>
        /// The sum of its sectors' shares, and the load they hold.
        /// </summary>
        public float Target, Load;
        /// <summary>
        /// A squad of it is still being made, so it waits for the next look (one at a time, as the original's tick).
        /// </summary>
        public bool Busy;
    }

    /// <summary>
    /// The island each loaded (or loading) sector's zone is in, numbered from 0 in site order: the loaded zones joined by their four sides
    /// (<c>ZoneManager::_calculateIslands</c>, <c>FUN_140a0a3f0</c>, <b>Verified</b>). Players far apart, or one player's squads, have islands of
    /// their own.
    /// </summary>
    Dictionary<ZoneCoordinate, int> IslandsOfSectors(out int count)
    {
        var loaded = new HashSet<ZoneCoordinate>(_active);
        foreach (int i in _wildLoaded)
            if (_wildSites![i].Kind == WildKind.Sector) loaded.Add(_wildSites[i].Zone);

        count = 0;
        var islands = new Dictionary<ZoneCoordinate, int>();
        var open = new Stack<ZoneCoordinate>();
        foreach (int i in _wildLoaded)
        {
            var site = _wildSites![i];
            if (site.Kind != WildKind.Sector || !islands.TryAdd(site.Zone, count)) continue;

            open.Push(site.Zone);
            while (open.TryPop(out var zone))
            {
                Join(new ZoneCoordinate(zone.X - 1, zone.Y), count);
                Join(new ZoneCoordinate(zone.X + 1, zone.Y), count);
                Join(new ZoneCoordinate(zone.X, zone.Y - 1), count);
                Join(new ZoneCoordinate(zone.X, zone.Y + 1), count);
            }

            count++;
        }

        return islands;

        void Join(ZoneCoordinate zone, int island)
        {
            if (loaded.Contains(zone) && islands.TryAdd(zone, island)) open.Push(zone);
        }
    }

    /// <summary>
    /// The area tick's homeless branch (<c>FUN_1408f9240</c>, called for each island): when the load of an island's sectors (an intact squad 1,
    /// another 0.5, a persistent one nothing; a sector with a town counts at most 2) is below the sum of their shares, one sector is drawn by weight
    /// max(0, share + 1 − load), halved by its own town, (w + 1) × 2 when nobody stands in it, and 0 when a town stands in it
    /// (<see cref="PlayerSide.TownZones"/>) or the camera looks at it; one whose intact squads are below its share makes one squad (built on the
    /// population thread), else the next draw.
    /// </summary>
    void RefillSectors(World world)
    {
        var groups = _data.Biomes!.Groups;

        // Each zone's load (intact squads 1, the others 0.5) and its intact count (the original's sets B and C, FUN_1408f6d20), by where the
        // squads stand.
        var standing = new Dictionary<ZoneCoordinate, float>();
        var intactIn = new Dictionary<ZoneCoordinate, int>();
        var side = SideOf(world);
        var towns = side.TownZones;
        HashSet<int>? persistent = null;
        var islandOf = IslandsOfSectors(out int count);
        var islands = new SectorIsland[count];
        for (int k = 0; k < count; k++) islands[k] = new SectorIsland();
        var roaming = new Dictionary<ZoneCoordinate, float>();
        AddPlatoonLoad(world, roaming, intactIn);
        foreach (var (zone, held) in roaming) standing[zone] = standing.GetValueOrDefault(zone) + held;
        foreach (int i in _wildLoaded)
        {
            var site = _wildSites![i];
            if (site.Kind != WildKind.Sector) continue;
            var state = _wildStates[i];
            var island = islands[islandOf[site.Zone]];
            if (state.Status != SiteStatus.Loaded || state.Pending) island.Busy = true;
            if (island.Busy) continue;

            // A sector an area patch retired (docs/game/map-patches.md) has no share and is never drawn; its squads count where they stand.
            float held = CountSquads(world, site.Zone, state, standing, intactIn, ref persistent);
            if (site.Retired) continue;

            island.Sectors.Add(i);
            island.OwnTowns.Add(OwnTown(site, side.Towns));
            island.Target += _settings.PopulationMultiplier * groups[site.Group].HomelessSpawnAmount;
            held += roaming.GetValueOrDefault(site.Zone);

            // Clamped to [0, 2] where a town is: its own, or the sector flag (FUN_1408f62e0, +0x30).
            island.Load += island.OwnTowns[^1] || towns.Contains(site.Zone) ? Math.Min(held, 2) : held;
        }

        for (int k = 0; k < count; k++)
        {
            var island = islands[k];
            if (island.Busy || island.Sectors.Count == 0 || island.Load >= island.Target) continue;

            RefillIsland(world, k, island.Sectors, SectorWeights(groups, island.Sectors, island.OwnTowns, standing, intactIn, towns));
        }
    }

    /// <summary>
    /// Makes one squad in the island numbered <paramref name="island"/> (<see cref="RefillSectors"/>): its <paramref name="sectors"/> are tried in
    /// the order drawn by <paramref name="weights"/> until one makes it.
    /// </summary>
    void RefillIsland(World world, int island, List<int> sectors, float[] weights)
    {
        // The sectors in draw order: the original draws one by weight, takes it out of the tree and tries the next while it made no squad (a sector
        // with no usable spot), so the order is a weighted draw without replacement, the first draw as before.
        ulong key = Rng.Mix(SeedSalts.HomelessRefill ^ (ulong)world.Tick ^ ((ulong)island << 48));
        var tries = new List<(WildSite Site, long LoadId, WildHold Hold, int Number)>();
        for (ulong n = 0; Pick(weights, Rng.Hash(world.Seed, key, RngPurpose.Spawn, n)) is >= 0 and var picked; n++)
        {
            weights[picked] = 0;
            var st = _wildStates[sectors[picked]];
            st.Pending = true;
            var hold = new WildHold(0, 0, new Dictionary<string, int>(StringComparer.Ordinal));
            foreach (int id in st.Squads)
            {
                if (world.Squads.Find(id) is { } squad && squad.Members.Any(m => Living(world, m)))
                    hold.Templates[squad.TemplateId] = hold.Templates.GetValueOrDefault(squad.TemplateId) + 1;
            }

            tries.Add((_wildSites![sectors[picked]], st.LoadId, hold, st.Made));
        }

        if (tries.Count == 0) return;

        BuildTries(world, tries);
    }

    /// <summary>
    /// A loaded sector's counted squads into each zone's load and intact count by where they stand (<see cref="RefillSectors"/>); its own load
    /// (an intact squad 1, another 0.5, a persistent one or an occupier nothing).
    /// </summary>
    float CountSquads(World world, ZoneCoordinate sectorZone, SiteState state, Dictionary<ZoneCoordinate, float> standing,
        Dictionary<ZoneCoordinate, int> intactIn, ref HashSet<int>? persistent)
    {
        var table = world.Characters;
        float held = 0;
        foreach (int id in state.Squads)
        {
            // A persistent squad (a save's, an occupier) is filed in the uncounted set A.
            if (world.Squads.Find(id) is not { } squad || squad.Members.Count == 0
                || (persistent ??= PersistentSquads(world)).Contains(id) || Occupying(squad))
                continue;
            bool intact = SquadIntact(world, squad);
            held += intact ? 1 : 0.5f;
            var zone = sectorZone;
            foreach (var m in squad.Members.OrderBy(m => !Living(world, m)))
            {
                if (table.TryResolveNext(m, out int slot))
                {
                    zone = StandingZone(world, slot);
                    break;
                }
            }

            standing[zone] = standing.GetValueOrDefault(zone) + (intact ? 1 : 0.5f);
            if (intact) intactIn[zone] = intactIn.GetValueOrDefault(zone) + 1;
        }

        return held;
    }

    /// <summary>
    /// The zone a character stands in for the sectors' counts: where it stood last tick, or for one made this tick, which has no last tick yet (its
    /// previous state is unset, at the world's origin), where it was made. Without this, a sector's squads spawning were counted in the origin's zone
    /// and the sector was refilled over its share.
    /// </summary>
    static ZoneCoordinate StandingZone(World world, int slot)
    {
        var table = world.Characters;
        var at = table.Cold(slot)?.SpawnedTick == world.Tick ? table.Next[slot].Position : table.Previous[slot].Position;
        return WorldLayout.ZoneOf(at.X, at.Z);
    }

    /// <summary>
    /// Each loaded sector's draw weight: max(0, share + 1 - load), halved by its own town, (w + 1) x 2 when nobody stands in it; 0 at
    /// its share, in a town or in view.
    /// </summary>
    float[] SectorWeights(IReadOnlyList<BiomeGroupData> groups, List<int> sectors, List<bool> ownTown, Dictionary<ZoneCoordinate, float> standing,
        Dictionary<ZoneCoordinate, int> intactIn, HashSet<ZoneCoordinate> towns)
    {
        // The sector under the camera focus is never drawn.
        var weights = new float[sectors.Count];
        for (int k = 0; k < sectors.Count; k++)
        {
            var site = _wildSites![sectors[k]];
            float share = _settings.PopulationMultiplier * groups[site.Group].HomelessSpawnAmount;
            float here = standing.GetValueOrDefault(site.Zone);
            float w = MathF.Max(0, share + 1 - here);
            if (ownTown[k]) w *= 0.5f;
            if (here == 0) w = (w + 1) * 2;

            // A sector whose intact squads are at its share is drawn and passed over in the original; it never makes one. A town's sector and the one
            // in view never enter the pick.
            weights[k] = intactIn.GetValueOrDefault(site.Zone) < share && !towns.Contains(site.Zone) && !InView(site.Zone) ? w : 0;
        }

        return weights;
    }

    /// <summary>
    /// Builds the sectors tried, on the population thread when there is one, and spawns the squads made.
    /// </summary>
    void BuildTries(World world, List<(WildSite Site, long LoadId, WildHold Hold, int Number)> tries)
    {
        ulong seed = world.Seed;
        var walk = world.Walkability;
        var regions = RegionsOf(world);
        var clearance = ClearanceOf(world);
        var side = SideOf(world);
        var worldShare = WorldShareOf(world);
        var customizers = CustomizersOf(world);
        long tick = world.Tick;

        // One job builds them in order until a squad is made; the sectors it did not reach come back empty so their pending marks clear.
        List<BuiltWild> Build()
        {
            var results = new List<BuiltWild>(tries.Count);
            bool made = false;
            foreach (var t in tries)
            {
                var b = made
                    ? new BuiltWild(t.Site.Index, t.LoadId, default, [], TopUp: true)
                    : BuildSector(t.Site, t.LoadId, seed, walk, regions, clearance, side, t.Hold, worldShare, t.Number,
                        customizers: customizers, tick: tick);
                made |= b.Squads.Count > 0;
                results.Add(b);
            }

            return results;
        }

        if (_work is null) foreach (var b in Build()) SpawnWild(world, b);
        else _work.Add(new PopulationBuild(Publish, Recover));

        void Publish()
        {
            foreach (var b in Build()) _builtWild.Enqueue(b);
        }

        void Recover()
        {
            foreach (var t in tries) _builtWild.Enqueue(new BuiltWild(t.Site.Index, t.LoadId, default, [], TopUp: true));
        }
    }

    /// <summary>
    /// The loaded squads of a save's persistent platoons (the original's persistent flag +0x115, <c>FUN_1407ec570</c>): filed in a sector's uncounted
    /// set, not its load.
    /// </summary>
    static HashSet<int> PersistentSquads(World world)
    {
        HashSet<int> ids = [];
        foreach (var p in world.Platoons.All)
            if (p.SquadId >= 0 && p.Saved?.Source.Record.Bools.GetValueOrDefault("persistent") == true) ids.Add(p.SquadId);
        return ids;
    }

    /// <summary>
    /// Whether the town nearest a sector's centre stands in it (<c>FUN_1408f62e0</c>), the towns the players built (<paramref name="towns"/>)
    /// among them.
    /// </summary>
    bool OwnTown(WildSite site, OutpostSpot[] towns)
    {
        var (minX, minZ, maxX, maxZ) = WeatherAreas.CellRect(site.Zone.X, site.Zone.Y);
        return NearestTown(_data, new Vector2((minX + maxX) / 2, (minZ + maxZ) / 2), towns, out _) is { } town && town.Zone == site.Zone;
    }

    /// <summary>
    /// The zones a town stands in (<c>Town::setup</c>'s sector flag +0x30, <b>Verified</b> <c>FUN_1409353c0</c>): each town's zone list, else its
    /// position's zone, for every town type but Ruins and points of interest (a nest marker sets it); whether <c>setup</c> runs for the Null type is
    /// Unknown, so those are left out. Built afresh on each refill pass, so it follows town overrides (<see cref="TownSite.Replacement"/>).
    /// </summary>
    public static HashSet<ZoneCoordinate> TownZones(PopulationData data) => TownZones(data, maps: null);

    /// <summary>
    /// <see cref="TownZones(PopulationData)"/> excluding placed towns whose zone is suppressed by <see cref="MapPatch.ClearBuildings"/>.
    /// </summary>
    public static HashSet<ZoneCoordinate> TownZones(PopulationData data, GroundMaps? maps)
    {
        HashSet<ZoneCoordinate> zones = [];
        bool checkClear = maps is not null && !maps.Clear.IsEmpty;
        foreach (var s in data.Sites)
        {
            if (s.Town.Type is TownType.Ruins or TownType.PointOfInterest or TownType.Null) continue;
            if (checkClear && maps!.ClearsBuildings(s.Zone)) continue;
            if (s.Coverage.Count > 0) zones.UnionWith(s.Coverage);
            else zones.Add(WorldLayout.ZoneOf(s.Position.X, s.Position.Z));
        }

        return zones;
    }

    /// <summary>
    /// <see cref="TownZones(PopulationData)"/> with the zone each town the players built (<paramref name="towns"/>) stands in: its record
    /// (<c>player_town_template</c>, an outpost) runs the same <c>Town::setup</c> (vtable 0x238, called by the player town's maker
    /// <c>FUN_140934e10</c>; <b>Verified</b> by decompile), with no zone list, so at its position.
    /// </summary>
    static HashSet<ZoneCoordinate> TownZones(PopulationData data, OutpostSpot[] towns, GroundMaps? maps = null)
    {
        var zones = TownZones(data, maps);
        foreach (var o in towns) zones.Add(WorldLayout.ZoneOf(o.Position.X, o.Position.Z));
        return zones;
    }
}