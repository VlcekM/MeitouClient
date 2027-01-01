using System.Collections.Concurrent;
using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.World;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Navigation;
using Meitou.Simulation.Towns;

namespace Meitou.Simulation.Population;

/// <summary>
/// Roaming squads (docs/game/factions-squads-towns.md 6.4, 6.3; ai.md "Unloaded squads"; game-loop.md "Factions and squads").
/// <list type="bullet">
/// <item><b>Pool</b>: the original's towns never make roaming squads over time (only nests call the pool spawner,
/// docs/game/factions-squads-towns.md "Off-screen world"), so by default no town does here; the roaming platoons are a save's, a campaign's and a code
/// mod's. With <see cref="PopulationSettings.RoamingShare"/> above 0 (engine extension) a TOWN's <c>roaming squads</c> (template, v0 = weight) feed
/// its second pool, its budget that share of the faction's <c>roaming population</c>: a loaded town below it draws one squad per look, each entry
/// weighted by <c>max(0, v0 - squads of that template the town already has)</c> (6.2's town branch with k = 1); a town not loaded makes none.</item>
/// <item><b>Travel</b> (engine choice on the Observed destination chooser <c>FUN_14092c5e0</c>: the nearest 4 towns by distance, hostile ones
/// skipped, one at random): out to a town, a wait, then home to the origin, a wait, then out again. Settlements only (outposts, towns,
/// villages, military).</item>
/// <item><b>Active and unloaded halves</b> (game-loop.md): a <see cref="Platoon"/> whose position is in an active zone has its characters; one that
/// is not for <see cref="PopulationSettings.RoamUnloadGraceSeconds"/> loses them and goes on as a stand-in at its job's speed
/// (<see cref="StandInSpeed"/>), stepped in parallel; it gets its characters back (kept, or made again from its key) on walkable ground when a zone
/// near it is active.</item>
/// </list>
/// </summary>
public sealed partial class PopulationSystem
{
    #region State and tests

    /// <summary>
    /// The roaming squads built on the build thread, waiting to be taken in.
    /// </summary>
    readonly ConcurrentQueue<BuiltRoamer> _builtRoamers = new();
    /// <summary>
    /// A server's roster by id slice, rebuilt on additions and removals.
    /// </summary>
    readonly PlatoonSlices _slices = new();
    /// <summary>
    /// The player characters' places (XZ) for <see cref="FillPools"/>, listed once per look.
    /// </summary>
    readonly List<Vector2> _playerPositions = [];

    /// <summary>
    /// A platoon's characters built on the build thread: the squad made afresh, or the saved members with their parts.
    /// </summary>
    sealed record BuiltRoamer(int Platoon, BuiltSquad? Squad, List<(Saving.SavedMember Member, Saving.SavedParts Parts)>? Saved = null,
        bool Failed = false);

    /// <summary>
    /// Whether a town type is a settlement (town, village, outpost or military).
    /// </summary>
    static bool IsSettlement(TownType t) => t is TownType.Town or TownType.Village or TownType.Outpost or TownType.Military;

    /// <summary>
    /// A site's position on the ground plane (X, Z).
    /// </summary>
    Vector2 SiteCentre(int site) => new(_data.Sites[site].Position.X, _data.Sites[site].Position.Z);

    /// <summary>
    /// Whether a platoon should have its characters: it is inside the trimmed box of an active zone (<see cref="ZoneActivation.InLoadedBox"/>,
    /// <c>FUN_1404febd0</c>), or (a town's own saved squad, <see cref="TownBound"/>) its town's zone is, as the town's fresh squads are made with the
    /// town. False when suppressed by <see cref="MapKind.Clear"/> (<see cref="SuppressedByClear"/>).
    /// </summary>
    bool Wanted(World world, Platoon p) =>
        !SuppressedByClear(world, p)
        && (ZoneActivation.InLoadedBox(p.Position.X, p.Position.Y, _active) || TownBound(world, p) && _active.Contains(_data.Sites[p.Origin].Zone));

    /// <summary>
    /// Whether a platoon is suppressed by a <see cref="MapKind.Clear"/> (<see cref="MapPatch.ClearBuildings"/>) patch on its town or saved position.
    /// </summary>
    bool SuppressedByClear(World world, Platoon p)
    {
        var maps = world.Maps.Patches;
        if (maps.Clear.IsEmpty) return false;
        if (TownBound(world, p) && maps.ClearsBuildings(_data.Sites[p.Origin].Zone)) return true;
        return (p.Saved is not null || p.Pinned) && maps.ClearsBuildings(WorldLayout.ZoneOf(p.Position.X, p.Position.Y));
    }

    /// <summary>
    /// Whether a wanted platoon may be made now: the host's <see cref="ZoneGate"/> holds it back until the navmesh is ready, in its town's zones for
    /// a town's own (<see cref="TownBound"/>) when its town is active (<see cref="TownZonesReady"/>; its members may stand in a neighbouring
    /// zone), else in its own zone (so a resident carried away from its town still loads where it was saved).
    /// </summary>
    bool Ready(World world, Platoon p)
    {
        if (TownBound(world, p) && _active.Contains(_data.Sites[p.Origin].Zone)) return TownZonesReady(_data.Sites[p.Origin]);

        return ZoneGate is not { } gate || gate(WorldLayout.ZoneOf(p.Position.X, p.Position.Y));
    }

    /// <summary>
    /// A town's own platoon that comes and goes with its town (engine choice): pinned, of a placed town and under no contract. A hired squad
    /// (bodyguards following their employer, a base defence at the player's town) is wanted and made by its own place, as the original checks every
    /// platoon by its own (<c>FUN_1404febd0</c>; at a game load by its zone, <c>FUN_1407f85f0</c>), so it is not held back for a town far behind it
    /// (#858).
    /// </summary>
    bool TownBound(World world, Platoon p) => p.Pinned && p.Origin >= 0 && PlatoonContracts.ContractOf(world, p) is null;

    /// <summary>
    /// The activation dwell (<c>FUN_1407ebf30</c>): with its zone ready, a platoon outside the zone's box
    /// (<see cref="ZoneActivation.TrimmedBox(ZoneCoordinate, IReadOnlySet{ZoneCoordinate}, float)"/>, trim 170) waits 2 s again, inside it counts
    /// <paramref name="dt"/> down; true once below 0. A zone not ready changes nothing.
    /// </summary>
    bool Dwelt(World world, Platoon p, float dt)
    {
        if (!Ready(world, p)) return false;
        var zone = WorldLayout.ZoneOf(p.Position.X, p.Position.Y);   // the zone at the platoon's own position, as the original
        var (minX, minZ, maxX, maxZ) = ZoneActivation.TrimmedBox(zone, _active, ZoneActivation.ActivationTrim);
        if (p.Position.X < minX || p.Position.X > maxX || p.Position.Y < minZ || p.Position.Y > maxZ) p.DwellLeft = 2;
        else p.DwellLeft -= dt;
        return p.DwellLeft < 0;
    }

    #endregion

    #region The look at the roaming squads, in the slow phase

    /// <summary>
    /// The original's orphan timer: a platoon it does not keep is activated, and so despawned, after this many seconds unloaded.
    /// </summary>
    const float OrphanLimitSeconds = 60;

    /// <summary>
    /// The stand-ins that move this step.
    /// </summary>
    readonly List<Platoon> _movers = [];

    /// <summary>
    /// Stand-ins one worker job steps (engine choice: a job costs more than a few stand-ins).
    /// </summary>
    const int MoversPerJob = 64;

    /// <summary>
    /// The original's TRAVEL_TARGET speed off screen without a campaign (docs/game/factions-squads-towns.md "Off-screen world").
    /// </summary>
    const float TravelTargetSpeed = 25;

    /// <summary>
    /// The trim of the box inside which an unloaded platoon in a loaded zone stops (<c>DAT_141718a0c</c> = 178.49998, <b>Verified</b>,
    /// <c>FUN_1407ee790</c>); the activation box's is <see cref="ZoneActivation.ActivationTrim"/>.
    /// </summary>
    const float StandInStopTrim = 178.49998f;

    /// <summary>
    /// The original unloaded mover's top speed (its constructor's 70; no other writer found, Observed).
    /// </summary>
    public const float StandInSpeedCap = 70;

    /// <summary>
    /// The roaming step of a single player's world: the stand-ins, then every platoon, on the check's tick.
    /// </summary>
    void StepSquads(World world)
    {
        MoveStandIns(world);
        StepPlatoons(world, world.Platoons.All);
    }

    /// <summary>
    /// The roaming step of a server's world, spread over the check's period (<see cref="TickPhases.ServerSquads"/>; <b>Engine</b>): the stand-ins
    /// with the first slice, then on each slice's tick the platoons whose id falls in it, so each platoon still has one step a period.
    /// </summary>
    void StepSquadSlice(World world)
    {
        for (int slice = 0; slice < TickPhases.ServerSquadSlices; slice++)
        {
            if (!world.Beat(_settings.CheckEveryTicks, TickPhases.ServerSquads + slice * TickPhases.ServerSquadGap)) continue;

            if (slice == 0) MoveStandIns(world);
            StepPlatoons(world, _slices.Of(world.Platoons, slice));
        }
    }

    /// <summary>
    /// The stand-ins' part of the roaming step: the travelling ones move on in parallel, then the slaves follow their masters and the held ones step.
    /// </summary>
    void MoveStandIns(World world)
    {
        float dt = _settings.CheckEveryTicks * world.TickSeconds;
        var platoons = world.Platoons.All;

        // The off-screen step (docs/simulation.md "Off-screen tier"): every travelling stand-in moves on, in parallel; each changes only its own
        // platoon and reads nothing another one changes, so the result does not depend on the order. What changes the registry or the world follows,
        // serially, in id order.
        _movers.Clear();
        foreach (var p in platoons)
        {
            // a campaign's are moved by it (they follow their leader, StandIn); its orphan timer counts here; a town's own moves only when hired
            if (p.State == PlatoonState.Unloaded && (!p.Pinned || PlatoonContracts.ContractOf(world, p) is not null)) _movers.Add(p);
        }

        world.ParallelFor((_movers.Count + MoversPerJob - 1) / MoversPerJob, job =>
        {
            for (int i = job * MoversPerJob, end = Math.Min(_movers.Count, i + MoversPerJob); i < end; i++) StepOffscreen(world, _movers[i], dt);
        });
        FollowMasters(world, platoons, dt);
        foreach (var p in platoons)
        {
            if (p.Held) StepModHold(world, p);
        }
    }

    /// <summary>
    /// Processes arrivals, loading and unloading in id order over a stable roster. A step can change the registry.
    /// </summary>
    void StepPlatoons(World world, IEnumerable<Platoon> platoons)
    {
        float dt = _settings.CheckEveryTicks * world.TickSeconds;

        foreach (var p in platoons)
        {
            if (RaidRetirement.Due(world, p) && RetireRaidSquad(world, p, world.Grid, false)) continue;

            switch (p.State)
            {
                case PlatoonState.Unloaded:
                    if (p.OrphanSeconds > OrphanLimitSeconds)
                    {
                        Despawn(world, p);
                        break;
                    }

                    if (p.AwaitsLeave)
                    {
                        if (!Wanted(world, p)) p.AwaitsLeave = false;
                        break;
                    }

                    if (p.State == PlatoonState.Unloaded && Dwelt(world, p, dt) && Wanted(world, p) && !WithheldResidents.AllOut(p))
                        Activate(world, p);
                    break;
                case PlatoonState.Loaded:
                    StepLoaded(world, p, dt);
                    break;
            }
        }
    }

    /// <summary>
    /// The operator may skip the post-release wait. Preview uses the same eligibility and mod vetoes.
    /// </summary>
    internal (int Eligible, int Deferred) CleanupRaids(World world, bool preview)
    {
        int eligible = 0, deferred = 0;

        // An operator may run before the first tick. Take one position index for the entire sweep.
        var grid = world.NextGrid();
        foreach (var p in world.Platoons.All.Where(RaidRetirement.Released).ToArray())
        {
            if (RetireRaidSquad(world, p, grid, preview)) eligible++;
            else deferred++;
        }

        return (eligible, deferred);
    }

    /// <summary>
    /// Remove through the regular platoon path so inventories, the save and removal observers agree.
    /// </summary>
    bool RetireRaidSquad(World world, Platoon p, SpatialGrid grid, bool preview)
    {
        if (OriginalKeeps(p) || !RaidRetirement.Safe(world, _data, p, grid) || DespawnVetoed(world, p)) return false;

        if (!preview) Despawn(world, p);
        return true;
    }

    /// <summary>
    /// The roaming check, on every <see cref="PopulationSettings.RoamCheckTicks"/>: the pools grown and filled, the respawns, the homeless squads and
    /// the off-screen fights, in this order in the check's tick or, with <paramref name="spread"/> (a server), a part at a time
    /// (<see cref="RoamPartDue"/>).
    /// </summary>
    void CheckRoaming(World world, bool check, bool spread)
    {
        if (RoamPartDue(world, 0, check, spread)) CheckPools(world);
        if (HasHomeless)
        {
            if (RoamPartDue(world, 1, check, spread)) PatrolHomeless(world);
            else PatrolWaiting(world);
        }
        if (HasHomeless && RoamPartDue(world, 2, check, spread)) RefillSectors(world);
        if (RoamPartDue(world, 3, check, spread)) CheckCampsAndFights(world);
    }

    /// <summary>
    /// Whether part <paramref name="part"/> of the roaming check runs now: on a server each a population check after the one before, from
    /// <see cref="TickPhases.ServerRoamCheck"/>; else all on the population check's tick (<paramref name="check"/>).
    /// </summary>
    bool RoamPartDue(World world, int part, bool check, bool spread) => spread
        ? world.Beat(_settings.RoamCheckTicks, TickPhases.ServerRoamCheck + part * _settings.CheckEveryTicks)
        : check && world.Beat(_settings.RoamCheckTicks, TickPhases.RoamCheck);

    /// <summary>
    /// The roaming check's first part: the pools grown and filled, with the respawns and the towns' wipes between.
    /// </summary>
    void CheckPools(World world)
    {
        EnsurePools(world);
        GrowPools(world);
        _nestRespawn.Step(world);
        _barRecruits.Step(world);
        _redress.Step(world);
        _recovery.Step(world);
        _replenishment.Step(world);
        CheckTownWipes(world);
        FillPools(world);
    }

    /// <summary>
    /// The roaming check's last part: the vendors, the camps' loot, the replaced platoons and the off-screen fights.
    /// </summary>
    void CheckCampsAndFights(World world)
    {
        _vendors.Step(world);
        _animalRestock.Step(world);
        _campLoot.Step(world);
        RemoveReplaced(world);
        if (OffscreenFights) Fights(world);
    }

    /// <summary>
    /// Whether a platoon out of the world keeps its characters (the original's keep test <c>FUN_1407ec570</c>, <b>Verified</b>): persistent (a save's
    /// <c>persistent</c>, an occupier of a town, docs/game/ai.md "Package classes"; never a platoon declared <see cref="Platoon.Dead"/>, which clears
    /// the flag), else not in spawn mode 3 (<see cref="Platoon.ReplacedHome"/>) and held by a faction campaign whose record is not in phase 2
    /// (<see cref="CampaignKept"/>; the original's empty-squad refusal is <c>RemoveWiped</c> before this runs). The Meitou switches
    /// (<see cref="KeepWild"/> for a save's wild one, else <see cref="KeepRoamers"/>) keep the rest but one whose house was bought
    /// (<see cref="Platoon.MovedOut"/>), and a code mod's spawn is always kept (<see cref="Platoon.ModSpawned"/>; engine API).
    /// </summary>
    bool Kept(Platoon p) =>
        OriginalKeeps(p) || !p.Dead && (p.ModSpawned || !p.ReplacedHome && !p.MovedOut && (HeldByWildSwitch(p) ? KeepWild : KeepRoamers));

    /// <summary>
    /// Whether <see cref="KeepWild"/> decides on a platoon rather than <see cref="KeepRoamers"/>: a save's wild one, or slaves made with one.
    /// </summary>
    static bool HeldByWildSwitch(Platoon p) => p.Wild || p.SlaveCreated && p.Origin < 0;

    /// <summary>
    /// <see cref="Kept(Platoon)"/>, or a code mod's veto keeps the loaded platoon as it leaves the world
    /// (<see cref="Bodies.RemovalKind.PlatoonDespawned"/>). Serial.
    /// </summary>
    bool Kept(World world, Platoon p) => Kept(p) || DespawnVetoed(world, p);

    /// <summary>
    /// Whether a code mod's veto keeps the platoon from being despawned or thinned as it leaves the world. Serial.
    /// </summary>
    static bool DespawnVetoed(World world, Platoon p) => world.RemovalVetoes.KeepsPlatoon(world, p.Id, Bodies.RemovalKind.PlatoonDespawned);

    /// <summary>
    /// The original's own keep test (see <see cref="Kept"/>): a platoon that is not declared dead and occupies a town or is persistent, or a
    /// campaign's force that has not been spent.
    /// </summary>
    bool OriginalKeeps(Platoon p) => !p.Dead && (AiSystem.Occupies(_data.Ai, p.Package) || PersistentPlatoon(p)) || CampaignKept(p);

    /// <summary>
    /// The war manager's record for the platoon exists and is not in phase 2 (<c>FUN_140283500</c>, <c>FUN_1407ec570</c>), outside spawn mode 3: a
    /// campaign's force that has not been spent is kept, a victorious or retreating one is not.
    /// </summary>
    internal static bool CampaignKept(Platoon p) => !p.ReplacedHome && p.Campaign is { Phase: not 2 };

    /// <summary>
    /// One stand-in's off-screen step (any thread): the Faithful orphan timer (a stand-in out of range counts up; despawned in the serial pass past
    /// the limit; never a town's own, whose residents the original makes persistent), then its travel (<see cref="StandIn"/>, or a code mod's
    /// <see cref="ModTravel"/> while held).
    /// </summary>
    void StepOffscreen(World world, Platoon p, float dt)
    {
        bool orphaned = !p.Pinned && !Kept(p) && (p.ReplacedHome || !Wanted(world, p));
        if (orphaned && !world.RemovalVetoes.KeepsPlatoon(world, p.Id, Bodies.RemovalKind.PlatoonOrphaned)) p.OrphanSeconds += dt;
        else p.OrphanSeconds = 0;
        if (p.OrphanSeconds > OrphanLimitSeconds) return;

        var from = p.Position;
        if (p.Held) ModTravel(world, p, dt);
        else StandIn(world, p, dt);

        // One that has not moved has not left, wherever in the town it stood: at a gate or in a house past the reach, which a stand-in cannot test
        // with the town out of the world. Slaves are moved in the serial pass (FollowMasters).
        bool moved = p.Position != from || p.MasterPlatoon >= 0;
        if (moved && p.Stay is { } stay && (!p.Wild || p.ModDrafted) && LeftTown(world, stay.Town, p.Position))
            p.Stay = stay.OnTheRoad;
    }

    /// <summary>
    /// Whether <paramref name="at"/> is out of <paramref name="town"/>, as a leader's status town is left (<see cref="AiSystem.StayReach"/>), or the
    /// town is gone.
    /// </summary>
    bool LeftTown(World world, CampaignTown town, Vector2 at)
    {
        if (AiSystem.TownCircle(_data, world, town) is not { } circle) return true;

        float reach = circle.Radius * AiSystem.StayReach;
        return Vector2.DistanceSquared(at, circle.Centre) > reach * reach;
    }

    /// <summary>
    /// Takes a platoon out of the world for good (serial phase), as the original does with one it does not keep: its characters (if made) and its
    /// stand-in; a save's platoon is marked so a save leaves it out. The platoon observers hear <paramref name="why"/> (beaten by platoon
    /// <paramref name="by"/> for a lost fight).
    /// </summary>
    void Despawn(World world, Platoon p, bool killed = false, bool release = true, PlatoonGone why = PlatoonGone.Despawned, int by = -1)
    {
        if (release) ReleaseUniques(world, p, killed);
        NoteCarriedGone(world, p);
        if (world.Squads.Find(p.SquadId) is { } squad)
        {
            foreach (var m in squad.Members) RemoveMember(world, m);
            world.Squads.Remove(squad.Id);
            ForgetSquad(squad.Id);
        }

        if (p.Saved is { } saved)
        {
            saved.Despawned = true;
            saved.PlatoonId = -1;
        }

        world.Platoons.Remove(p.Id, why, by);
    }

    /// <summary>
    /// A despawned platoon's members go with what they carry: in the world, stored with the platoon, or in the save's record of a platoon not made
    /// since the load (the registers of tracked copies hear of every item).
    /// </summary>
    static void NoteCarriedGone(World world, Platoon p)
    {
        if (world.Squads.Find(p.SquadId) is { } squad)
        {
            foreach (var m in squad.Members) Trading.ItemsGone.Note(world, m);
        }

        if (p.Stored is { } stored) NoteCarriedGone(world, stored);

        if (p.Saved is not { } saved) return;

        foreach (var m in saved.Members)
        {
            if (m.Gone || !m.Live.IsNone) continue;

            if (m.Inventory is { } carried) Trading.ItemsGone.Note(world, carried);
            else Trading.ItemsGone.Note(world, Saving.SavedCharacters.SavedItemsOf(m.Source));
        }
    }

    /// <summary>
    /// The same for a squad kept as its characters.
    /// </summary>
    static void NoteCarriedGone(World world, StoredSquad stored)
    {
        foreach (var m in stored.Members) Trading.ItemsGone.Note(world, m.Cold.Inventory);
        foreach (var m in stored.Dead) Trading.ItemsGone.Note(world, m.Cold.Inventory);
    }

    /// <summary>
    /// The unloaded half: moves a stand-in for the squad towards its target, with no physics (the original's <c>UnloadedPlatoon</c>).
    /// </summary>
    void StandIn(World world, Platoon p, float dt)
    {
        // a wild one stays where it was; a campaign moves its own; a hired squad follows its employer; a town's own saved squad stays where it was,
        // and so does one a code mod drafted and holds no more
        if (p.Wild && !p.ModDrafted || p.Campaign is not null) return;
        if (FollowEmployer(world, p, dt) || p.Pinned || p.ModDrafted || p.MasterPlatoon >= 0) return;

        // GOHOME only issues a goto (FUN_1407ee790, Verified): the mover's speed is reset to 0 each step and only the platoon-handle branch (meaning
        // Unknown, none in Meitou) sets 55, so it stands still.
        if (p.Job == PlatoonJob.GoHome) return;

        if (StandsStill(world, p) || LaidInBed(world, p)) return;

        // Job 0 of a persistent platoon becomes GOHOME (FUN_1407ee790, Verified): it stands still too, whatever its distance from home (9216 only
        // picks GOHOME over the idle hook); only a non-persistent one takes the engine's travel.
        if (p.Job == PlatoonJob.None && (PersistentPlatoon(p) || AiSystem.Occupies(_data.Ai, p.Package))) return;

        if (MissionGoal(p) is >= 0 and var mission)
        {
            // TRAVEL_TARGET / _FAST (FUN_1407ee790, FUN_140269cd0): on to the mission target, then it stays there (a shipping squad's slaves are
            // handed over once it loads, Deliver 192).
            p.Target = mission;
            p.Point = null;
            var at = SiteCentre(mission);
            float left = Vector2.Distance(p.Position, at);
            if (left > MathF.Max(_data.Sites[mission].Radius, _settings.RoamArrivalRadius)) Travel(p, at, StandInSpeed(p, left) * dt);
            return;
        }

        if (p.WaitLeft > 0)
        {
            p.WaitLeft -= dt;
            if (p.WaitLeft <= 0) ChooseNext(world, p);
            return;
        }

        if (Goal(p) is not { } goal)
        {
            ChooseNext(world, p);
            return;
        }

        var to = goal - p.Position;
        float d = to.Length();
        if (d <= (p.Point is not null ? PlatoonJobs.PatrolArrive : _settings.RoamArrivalRadius))
        {
            Arrive(world, p);
            return;
        }

        Travel(p, goal, StandInSpeed(p, d) * dt);
    }

    /// <summary>
    /// Distance within which a non-pinned slave stand-in stops behind its master platoon off screen.
    /// </summary>
    const float FollowMasterGap = 30;

    /// <summary>
    /// Moves each non-pinned roaming slave stand-in straight toward its master platoon's position so a master patrol and its slaves reunite when
    /// activated again (serial: reads the master platoon's updated position). Clears <see cref="Platoon.MasterPlatoon"/> once the master is gone or
    /// no living slave in the platoon still obeys it.
    /// </summary>
    void FollowMasters(World world, IEnumerable<Platoon> platoons, float dt)
    {
        foreach (var sp in platoons)
        {
            if (sp.MasterPlatoon < 0 || world.Platoons.Find(sp.Id) is null) continue;

            var master = world.Platoons.Find(sp.MasterPlatoon);
            if (master is null || master.Dead || !ServesMaster(world, sp, master))
            {
                sp.MasterPlatoon = -1;
                continue;
            }

            if (sp.State != PlatoonState.Unloaded || sp.Pinned || sp.Held || StandsStill(world, sp)) continue;

            var to = master.Position - sp.Position;
            float d = to.Length();
            if (d <= FollowMasterGap) continue;

            float move = MathF.Min(StandInSpeedCap * dt, d - FollowMasterGap);
            sp.Position += to / d * move;
        }
    }

    /// <summary>
    /// Whether slave platoon <paramref name="sp"/> still holds a living member obeying <paramref name="master"/>. Returns true while
    /// <paramref name="master"/> is mid-activation so the link survives the async transition.
    /// </summary>
    static bool ServesMaster(World world, Platoon sp, Platoon master)
    {
        if (master.State == PlatoonState.Activating) return true;

        int masterSquad = MasterSquadId(master);
        if (masterSquad < 0) return false;

        if (sp.State == PlatoonState.Loaded && world.Squads.Find(sp.SquadId) is { } squad)
        {
            var table = world.Characters;
            foreach (var m in squad.Members)
            {
                if (Living(world, m) && table.Cold(m.Slot) is { SlaveState: 1 } c && c.SlaveMaster == masterSquad) return true;
            }

            return false;
        }

        if (sp.Stored is { } stored)
        {
            foreach (var m in stored.Members)
            {
                if (m.Cold is { SlaveState: 1, Medical.Dead: not true } c && c.SlaveMaster == masterSquad) return true;
            }

            return false;
        }

        return sp.Saved is { } saved && saved.Members.Any(m => !m.Dead && !m.Gone);
    }

    /// <summary>
    /// The squad id currently representing <paramref name="master"/> (-1 when none is known).
    /// </summary>
    static int MasterSquadId(Platoon master) =>
        master.State == PlatoonState.Loaded ? master.SquadId : master.Stored?.SquadId ?? master.Saved?.SquadId ?? -1;

    /// <summary>
    /// A hired squad's stand-in (<see cref="PlatoonContracts.EmployerGoal"/>) on toward its employer (gone from the world: its contract's mission
    /// town; a base defender's: its outpost) at its contract's job speed, its road route kept while the goal stays within <see cref="ModFollowSlack"/>; it stands still with no goal,
    /// as any stand-in of the player's faction, one left with a member caged and one that waits to be made (<c>FUN_1407ee790</c>, <b>Verified</b>).
    /// False when it runs no such contract. Any thread: changes this platoon only.
    /// </summary>
    bool FollowEmployer(World world, Platoon p, float dt)
    {
        if (PlatoonContracts.EmployerGoal(world, p, _data, _settings.RoamArrivalRadius) is not { } contract) return false;

        p.Job = contract.Job;
        if (contract.At is not { } target || p.Faction >= 0 && _data.IsPlayerFaction(world, p.Faction) || p.Captive || WaitsToLoad(p.Position))
            return true;

        var goal = p.RouteGoal is { } last && Vector2.Distance(last, target) < ModFollowSlack ? last : target;
        float d = Vector2.Distance(p.Position, goal);
        if (d > contract.Reach) Travel(p, goal, StandInSpeed(p, d) * dt);
        return true;
    }

    /// <summary>
    /// The stand-ins the unloaded step stops before running any job, a campaign's too (<c>FUN_1407ee790</c>, <b>Verified</b>): a platoon of the
    /// player's faction, one off the zone grid or inside the trimmed box of a loaded zone (it waits to be made), and one left with a member caged
    /// (or, Meitou, loaded with them all caged: <see cref="Platoon.CagedAtLoad"/>).
    /// </summary>
    bool StandsStill(World world, Platoon p) => p.Faction >= 0 && _data.IsPlayerFaction(world, p.Faction) || p.Captive || WaitsToLoad(p.Position);

    /// <summary>
    /// A stand-in stops off the zone grid and inside the trimmed box of a loaded zone, where it waits to be made (<c>FUN_1407ee790</c>,
    /// <b>Verified</b>).
    /// </summary>
    bool WaitsToLoad(Vector2 at)
    {
        var zone = WorldLayout.ZoneOf(at.X, at.Y);
        if (!zone.IsInsideGrid) return true;
        if (!_active.Contains(zone)) return false;

        var (minX, minZ, maxX, maxZ) = ZoneActivation.TrimmedBox(zone, _active, StandInStopTrim);
        return at.X >= minX && at.X <= maxX && at.Y >= minZ && at.Y <= maxZ;
    }

    /// <summary>
    /// Moves a stand-in <paramref name="step"/> units on its way to <paramref name="goal"/> (any thread; only this platoon changes): by the roads
    /// when the original's rule takes them (<see cref="RoadNetwork.Route"/>, worked out when the goal changes), point after point, else straight.
    /// </summary>
    void Travel(Platoon p, Vector2 goal, float step)
    {
        // A road the squad's leader was on as it unloaded is kept on a short trip, which looks for no new one (0x14065fbf0 leaves the follower).
        bool handed = p.RouteGoal is null && p.Route is not null && Vector2.Distance(p.Position, goal) <= RoadNetwork.MinTrip;
        if (handed) p.RouteGoal = goal;
        if (p.RouteGoal != goal)
        {
            p.RouteGoal = goal;
            p.Route = _data.Roads is { } roads && p.Faction >= 0 && p.Faction < _data.Factions.Count
                ? roads.Route(p.Position, goal, _data.FactionRecord(p.Faction).RoadPreference)
                : null;
            p.RouteStep = 0;
        }
        while (step > 0)
        {
            bool onRoute = p.Route is { } route && p.RouteStep < route.Count;
            var next = onRoute ? p.Route![p.RouteStep] : goal;
            var to = next - p.Position;
            float d = to.Length();
            if (d > step)
            {
                p.Position += to / d * step;
                return;
            }

            p.Position = next;
            step -= d;
            if (!onRoute) return;
            p.RouteStep++;
        }
    }

    /// <summary>
    /// A stand-in's speed in units per second, <paramref name="d"/> from its goal: the original's per job (docs/game/factions-squads-towns.md
    /// "Off-screen world": TRAVEL_TARGET 25, TRAVEL_TARGET_FAST 60 or 90 beyond 25000), else the engine's travel stand-in (25, 90 far; a short-range
    /// patrol keeps walking at 25, where the original's stands still), all capped at the original mover's 70.
    /// </summary>
    float StandInSpeed(Platoon p, float d)
    {
        bool far = d > _settings.StandInFarDistance;
        float speed = p.Job switch
        {
            PlatoonJob.TravelTarget => TravelTargetSpeed,
            PlatoonJob.TravelTargetFast => far ? 90 : 60,
            PlatoonJob.PatrolShortRange => _settings.StandInSpeed,
            _ => far ? _settings.StandInFarSpeed : _settings.StandInSpeed,
        };
        return MathF.Min(speed, StandInSpeedCap);
    }

    /// <summary>
    /// The town (a slave camp, or the anywhere kind's town with pens) a kept stand-in ships its slaves to, -1 when it does not (docs/simulation.md "Captives", off screen): its package is a shipping
    /// one (signal 11 or 28, whose <c>unloaded func</c> is 5 TRAVEL_TARGET in the data) and someone of it is a living slave (state 1). The original's
    /// unloaded TRAVEL_TARGET heads for the package's mission target and does not move inside it (docs/game/factions-squads-towns.md "Off-screen
    /// world"): the town chosen when the package started (kept in <see cref="Platoon.Target"/> as the squad unloads), else the loaded package's rule
    /// (<see cref="Ai.SlaveShipping.Town(PopulationData, Vector2, int, int)"/>). A save's platoon not made yet reads its members from the save (slave role, <c>slavestate</c> 1, not
    /// dead). Any thread: reads the data and this platoon only.
    /// </summary>
    int ShippingCamp(Platoon p)
    {
        if (p.Package is not { } id || !IsShipping(id)) return -1;
        bool slaves = false;
        if (p.Stored is { } stored)
        {
            foreach (var m in stored.Members)
            {
                if (m.Cold is { SlaveState: 1, Role: (int)SquadRole.Slave, Medical.Dead: false })
                {
                    slaves = true;
                    break;
                }
            }
        }
        else if (p.Saved is { } saved)
        {
            foreach (var m in saved.Members)
            {
                bool slave = m.Cold is { } left
                    ? left.Role == (int)SquadRole.Slave && left.SlaveState == 1 && left.Medical is not { Dead: true }
                    : !m.Dead && m.Source.SquadMemberType == (int)SquadRole.Slave
                        && m.Source.GameState?.Ints.GetValueOrDefault(Saving.SlaveSave.StateKey) == 1;
                if (!m.Gone && slave)
                {
                    slaves = true;
                    break;
                }
            }
        }

        if (!slaves) return -1;

        int signal = _data.Ai.Package(id)!.Signal;
        if (Ai.SlaveShipping.IsDestination(_data, p.Target, signal)) return p.Target;
        return Ai.SlaveShipping.Town(_data, p.Position, p.Faction, signal);
    }

    /// <summary>
    /// The town a TRAVEL_TARGET / _FAST platoon outside a campaign heads for, -1 for any other job (<c>FUN_140269cd0</c>, <b>Verified</b>: the
    /// campaign's target, else the saved mission target, else the platoon's home; a campaign's is <see cref="Platoon.CampaignGoal"/>, the saved one
    /// <see cref="Platoon.Target"/>, set where the squad unloads and saved as <see cref="Saving.SaveCapture.MissionTownKey"/>). A shipping squad
    /// with slaves and no chosen camp takes the nearest one (<see cref="ShippingCamp"/>). No move when it already stands in that town (the caller).
    /// Any thread.
    /// </summary>
    int MissionGoal(Platoon p)
    {
        if (p.Job is not (PlatoonJob.TravelTarget or PlatoonJob.TravelTargetFast) || p.Campaign is not null) return -1;
        if (ShippingCamp(p) is >= 0 and var camp) return camp;
        return p.Target >= 0 && p.Target < _data.Sites.Count ? p.Target : p.Origin;
    }

    /// <summary>
    /// A shipping package (signal 11 or 28) whose off-screen job is TRAVEL_TARGET (<c>unloaded func</c> 5, as all four in the base data).
    /// </summary>
    bool IsShipping(string package) => _data.Ai.Package(package) is { Signal: 11 or 28, Unloaded: (int)PlatoonJob.TravelTarget };

    /// <summary>
    /// A stand-in reached its goal: it waits a random <see cref="PopulationSettings.RoamWaitMin"/> to <see cref="PopulationSettings.RoamWaitMax"/>
    /// seconds, then a patrol point is cleared or a new goal is chosen.
    /// </summary>
    void Arrive(World world, Platoon p)
    {
        ulong roll = Rng.Hash(world.Seed, (ulong)p.Id, RngPurpose.Wander, (ulong)world.Tick);
        p.WaitLeft = _settings.RoamWaitMin + Rng.Float(roll) * (_settings.RoamWaitMax - _settings.RoamWaitMin);
        if (p.Point is not null)
        {
            p.Point = null;   // a short-range patrol point: the next one after the wait
            return;
        }

        p.GoingHome = p.Origin >= 0 && p.Target != p.Origin;   // having reached another town, the way home is next
    }

    /// <summary>
    /// Where a platoon is heading: its campaign's goal, else its patrol point, else its target town's centre; null when it has none.
    /// </summary>
    Vector2? Goal(Platoon p) => p.CampaignGoal ?? p.Point ?? (p.Target >= 0 ? SiteCentre(p.Target) : null);

    /// <summary>
    /// Picks where a platoon goes next: home after a visit, else one of the 4 nearest settlements that are not hostile to it.
    /// </summary>
    void ChooseNext(World world, Platoon p)
    {
        // The off-screen job of its package (docs/simulation.md "AI", Off screen): a point near home, or home; the rest travel as below.
        if (p.Job == PlatoonJob.PatrolShortRange)
        {
            p.Point = PatrolPoint(world, p);
            p.Target = p.Origin;
            p.GoingHome = false;
            return;
        }

        if (p.Job == PlatoonJob.GoHome)
        {
            p.Target = p.Origin;
            p.GoingHome = false;
            return;
        }

        if (p.GoingHome)
        {
            p.Target = p.Origin;
            return;
        }

        var candidates = new List<(float Distance, int Site)>();
        foreach (var site in _data.Sites)
        {
            if (site.Index == p.Origin || !IsSettlement(site.Town.Type)) continue;
            int theirs = _data.FactionOfSite(site.Index);
            if (p.Faction >= 0 && theirs >= 0 && _data.Relations.IsHostile(p.Faction, theirs)) continue;
            candidates.Add((Vector2.Distance(p.Position, SiteCentre(site.Index)), site.Index));
        }

        candidates.Sort(static (a, b) => a.Distance != b.Distance ? a.Distance.CompareTo(b.Distance) : a.Site.CompareTo(b.Site));
        if (candidates.Count == 0)
        {
            p.Target = p.Origin;
            return;
        }

        int n = Math.Min(4, candidates.Count);
        ulong roll = Rng.Hash(world.Seed, (ulong)p.Id, RngPurpose.Wander, (ulong)world.Tick ^ SeedSalts.RoamNext);
        p.Target = candidates[(int)(Rng.Float(roll) * n) % n].Site;
        p.GoingHome = false;
    }

    /// <summary>
    /// A walkable point within <see cref="Ai.PlatoonJobs.PatrolRange"/> of the home town, or of where it stands for a platoon with none (seeded;
    /// 8 tries, else the middle).
    /// </summary>
    Vector2 PatrolPoint(World world, Platoon p)
    {
        var home = p.Origin >= 0 ? SiteCentre(p.Origin) : p.Position;
        for (int k = 0; k < 8; k++)
        {
            ulong roll = Rng.Hash(world.Seed, (ulong)p.Id, RngPurpose.Wander, (ulong)world.Tick ^ SeedSalts.PlatoonPatrol ^ (ulong)k << 32);
            var at = Rng.PointInDisc(roll, home, PlatoonJobs.PatrolRange);
            if (world.Walkability.IsWalkable(at.X, at.Y)) return at;
        }

        return home;
    }

    #endregion

    #region Loaded roaming squads

    /// <summary>
    /// The squared distance (600) within which a member goes with a leader that is out of the zone (<c>DAT_141714bd4</c> = 360000, <b>Verified</b>).
    /// </summary>
    const float LeaderOutOfZoneRadiusSq = 600 * 600;

    /// <summary>
    /// The seconds an original platoon stays active outside every loaded zone before it unloads (<c>FUN_1404febd0</c>, <b>Verified</b>).
    /// </summary>
    const float OutOfZoneSeconds = 4;

    /// <summary>
    /// The members of a squad being thinned that stay and that go.
    /// </summary>
    readonly List<CharacterId> _thinStay = [], _thinGo = [];

    /// <summary>
    /// Whether a platoon kept only by a Meitou rule (<see cref="KeepRoamers"/>, <see cref="KeepWild"/>, a code mod's spawn) holds its loaded state
    /// because a member lies knocked out inside the loaded zones (engine choice, #912). The original keeps no such platoon and thins it member by
    /// member (<see cref="ThinOutOfZone"/>), so a member it finds inside the zones stays while its leader walks off. A captive (imprisoned, or
    /// carried away) does not hold it: the unload splits him off (<see cref="SplitCaptives(World, Platoon, Squad)"/>).
    /// </summary>
    bool MemberDownInZone(World world, Platoon p, Squad squad)
    {
        if (p.Pinned || !Kept(world, p) || OriginalKeeps(p)) return false;

        var table = world.Characters;
        foreach (var m in squad.Members)
        {
            if (!Living(world, m) || !table.TryResolveNext(m, out int slot)) continue;
            if (table.Cold(slot) is not { Medical.Incapacitated: true } cold) continue;
            if (IsCaptive(world, cold)) continue;
            if (!OutOfZone(table.Next[slot].Position)) return true;
        }

        return false;
    }

    /// <summary>
    /// A member is carrying a character of the player's faction: the platoon holds its loaded state whatever the zone at its place
    /// (<c>FUN_1404febd0</c>, <b>Verified</b>: a carry flag and a carried hand whose owner faction is a player faction). The original tests it 0.5 s
    /// after the countdown began; here at once. A suspended NPC on a player's shoulder also keeps its squad loaded: storage skips
    /// suspended slots and would orphan that member.
    /// </summary>
    bool PlayerCarryKeepsLoaded(World world, Squad squad)
    {
        var table = world.Characters;
        foreach (var m in squad.Members)
        {
            if (!table.TryResolveKept(m, out int slot) || table.Cold(slot) is not { } c) continue;
            if ((c.Departed || !table.Next[slot].Alive) && OfflineDepartures.CarrierOf(table, c) is not null) return true;
            if (c.Carrying.IsNone) continue;
            if (table.TryResolveNext(c.Carrying, out int carried) && table.Cold(carried) is { } load
                && (load.IsPlayer || load.Faction >= 0 && _data.IsPlayerFaction(world, load.Faction)))
                return true;
        }

        return false;
    }

    /// <summary>
    /// A platoon with no member left (wiped out, removed, or all split off): the pool is free to make another (a saved platoon's characters are
    /// marked, for the next save). A saved one none of whose characters is left, and that does not regenerate, is declared dead as the original's
    /// <c>declareDead</c> does with a platoon of no living member, so a save leaves its record out: written with no characters, it was made afresh
    /// from its template at the next load: a recruited captive's old squad stood at the cage.
    /// </summary>
    void RemoveWiped(World world, Platoon p, Squad? squad)
    {
        if (squad is not null && KeepsEmptied(world, p, squad))
        {
            KeepEmptied(world, p, squad);
            return;
        }

        if (p.Saved is { } gone)
        {
            if (p.Stored is null) Saving.SavedCharacters.Store(world, gone, p.Position, leavingWorld: false);
            gone.PlatoonId = -1;
            if (!KeptWiped(p) && gone.Members.All(m => m.Gone)) gone.Despawned = true;
        }

        if (squad is not null) { world.Squads.Remove(squad.Id); ForgetSquad(squad.Id); }
        world.Platoons.Remove(p.Id, PlatoonGone.NoMembers);
    }

    /// <summary>
    /// Whether a wiped platoon whose last dead have left it stays a stand-in rather than being dropped (Meitou, the server's respawns): a shop squad
    /// waiting for its new vendor (<see cref="KeepsEmptyShop"/>), or a town's squad marked to be made afresh for a returning unique
    /// (<see cref="BossRespawn.AwaitsHome"/>), which dropped would leave the unique to come back alone in a squad of its own.
    /// </summary>
    bool KeepsEmptied(World world, Platoon p, Squad squad) =>
        KeepsEmptyShop(world, p, squad)
        || _bosses.AwaitsHome(world, p);

    /// <summary>
    /// Whether an emptied or wiped town shop squad stays a stand-in for its new vendor (<see cref="ShopVendorRespawn.KeepsEmptied"/>), starting its
    /// vendor wait and marking it to be made afresh when <c>RemoveWiped</c> runs before <c>DeclareDead</c> (for example after <c>SplitCaptives</c> or
    /// corpse removal).
    /// </summary>
    bool KeepsEmptyShop(World world, Platoon p, Squad squad)
    {
        if (ShopVendorRespawn.KeepsEmptied(world, p, squad)) return true;
        if (!p.Pinned || p.Dead || !TownAlive(p.Origin)) return false;
        if (squad.Members.Count > 0 && !AllDead(world, squad)) return false;
        if (!_vendors.Awaits(world, squad)) return false;

        p.Regenerate = true;
        return true;
    }

    /// <summary>
    /// A wiped shop squad kept for its new vendor, or a unique's home kept for its return, whose last dead have left it (<see cref="KeepsEmptied"/>):
    /// it leaves the world as a stand-in, as an unload keeps one, its shop and home with it, and is made afresh at its next activation (after the
    /// day for a shop, <see cref="ShopVendorRespawn.Holds"/>; a unique's home within seconds while its town is loaded, the unique with it once due,
    /// <see cref="BossRespawn.BeforeRegenerate"/>). A population-made one gets a stored squad to carry its shop.
    /// </summary>
    void KeepEmptied(World world, Platoon p, Squad squad)
    {
        if (squad.Members.Count > 0) SplitBodies(world, squad);
        if (p.Saved is null) p.Stored ??= new StoredSquad { Name = squad.Name, HomeBuilding = squad.HomeBuilding, Pinned = p.Pinned };
        KeepCharacters(world, p, squad);
        foreach (var m in squad.Members) { world.Uniques.Left(m); RemoveMember(world, m); }
        BecomeStandIn(world, p, squad);
        if (p.Pinned && (uint)p.Origin < (uint)_data.Sites.Count)
        {
            var site = _data.Sites[p.Origin];
            p.Position = new Vector2(site.Position.X, site.Position.Z);
        }
    }

    /// <summary>
    /// Turns a wiped home squad in a loaded town into an unloaded regenerating stand-in once its boss is due (<see cref="BossRespawn"/>): any
    /// remaining bodies are split off (<see cref="SplitBodies"/>) so carried, caged or undecayed corpses cannot hold the town's home squad loaded,
    /// and the stand-in rebuilds with its boss on its next activation.
    /// </summary>
    internal void RemakeWipedHome(World world, Squad squad)
    {
        var site = _data.Sites[squad.Town];
        var townAt = new Vector2(site.Position.X, site.Position.Z);
        if (world.Platoons.Find(squad.PlatoonId) is not { } p)
        {
            p = SquadPlatoon(world, squad, squad.Town, townAt, squad.Ai?.Current?.Id, TownSquadState(squad), loaded: true);
            squad.PlatoonId = p.Id;
            squad.Pinned = true;
            world.Platoons.Add(p);
            _states[squad.Town].Squads.Remove(squad.Id);
        }

        p.Regenerate = true;
        KeepEmptied(world, p, squad);
        p.Position = townAt;
        p.AwaitsLeave = false;
    }

    /// <summary>
    /// One loaded platoon's tick: gone when wiped, its position and death, its unload timer (and the unload when it runs out), else its trip.
    /// </summary>
    void StepLoaded(World world, Platoon p, float dt)
    {
        var squad = world.Squads.Find(p.SquadId);
        // A squad whose every member a code mod withholds leaves the world at once, kept, and is not made again until one is given back.
        if (squad is { Members.Count: 0, Withheld.Count: > 0 })
        {
            Unload(world, p, squad);
            return;
        }

        if (squad is null || squad.Members.Count == 0 || squad.Leader.IsNone)
        {
            RemoveWiped(world, p, squad);
            return;
        }

        p.Position = PlatoonPosition(world, squad, p.Position);
        if (!p.Dead && (p.Faction < 0 || !_data.IsPlayerFaction(world, p.Faction)) && AllDead(world, squad)) DeclareDead(world, p, squad);

        if (SuppressedByClear(world, p) && !PlayerCarryKeepsLoaded(world, squad))
        {
            Unload(world, p, squad);
            return;
        }

        // Away from every active zone for long enough: only the stand-in goes on.
        if (Wanted(world, p) || PlayerCarryKeepsLoaded(world, squad) || MemberDownInZone(world, p, squad)) p.UnloadAtTick = -1;
        // A town's own squad keeps the town's grace (it leaves with its town), a hired one the original's timer, a roaming one the roaming grace.
        else if (p.UnloadAtTick < 0)
        {
            float grace = TownBound(world, p) ? _settings.TownUnloadGraceSeconds
                : p.Pinned ? OutOfZoneSeconds
                : _settings.RoamUnloadGraceSeconds;
            p.UnloadAtTick = world.Tick + (long)Math.Ceiling(grace / world.TickSeconds);
        }

        else if (world.Tick >= p.UnloadAtTick)
        {
            // Before the stay is decided (FUN_14079c600), so a body the player carries near an absent leader does not go with him.
            if (squad.Members.Count >= 2 && HoldsCaptive(world, squad)) SplitCaptives(world, p, squad, unloading: false);
            if (AwaitsRemake(world, p, squad))
            {
                SplitBodies(world, squad);
                if (squad.Members.Count == 0)
                {
                    KeepEmptied(world, p, squad);
                    return;
                }
            }

            if (!StaysActive(world, p, squad))
            {
                Unload(world, p, squad);
                return;
            }
        }

        StepTrip(world, p, squad);
    }

    /// <summary>
    /// Whether a platoon whose unload timer ran out stays active (<c>FUN_14079c600</c>, <b>Verified</b>): a kept one (or a pinned one) while a member
    /// is on screen (<see cref="MemberInView"/>), whatever its zone; one the original does not keep, a town's own with no one alive among them
    /// (<see cref="WipedForGood"/>), is not unloaded whole (Faithful): each member out of the zone is destroyed, and the platoon stays while any is
    /// left (<see cref="ThinOutOfZone"/>). A code mod's veto keeps either (<see cref="DespawnVetoed"/>).
    /// </summary>
    bool StaysActive(World world, Platoon p, Squad squad) =>
        (p.Pinned ? !WipedForGood(world, p, squad) || DespawnVetoed(world, p) : Kept(world, p))
            ? MemberInView(world, squad)
            : ThinOutOfZone(world, p, squad);

    /// <summary>
    /// Whether the platoon is declared dead (<see cref="DeclareDead"/>) with no one alive in it, so that the original no longer keeps it
    /// (<c>FUN_140797090</c> clears its persistent flag, <b>Verified</b>) unless a campaign holds it.
    /// </summary>
    static bool WipedForGood(World world, Platoon p, Squad squad) => p.Dead && AllDead(world, squad) && !CampaignKept(p);

    /// <summary>
    /// Whether a town's own platoon with no one alive is marked to be made afresh (<see cref="DeclareDead"/>) only for the server's vendor or boss
    /// respawn (<see cref="KeptWiped(World, Platoon, Squad)"/>), its template not regenerating: the original would declare it dead.
    /// </summary>
    bool AwaitsRemake(World world, Platoon p, Squad squad) =>
        p is { Pinned: true, Regenerate: true, Dead: false } && AllDead(world, squad) && !Regenerates(p) && !CampaignKept(p);

    /// <summary>
    /// Whether a member of the squad, dead or alive, is in view (the original's <c>Character+0x1a9</c>, <see cref="InView"/>):
    /// a kept platoon stays active while one is (<c>FUN_14079c600</c>, <b>Verified</b>; tested again each frame), so a knocked-out guard put down
    /// in view does not vanish with its squad. A world never told a camera has none on screen.
    /// </summary>
    static bool MemberInView(World world, Squad squad)
    {
        if (world.View is null) return false;

        var table = world.Characters;
        foreach (var m in squad.Members)
        {
            if (table.TryResolveNext(m, out int slot) && InView(world, slot)) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether the character in <paramref name="slot"/> is in view (<see cref="Bodies.MedicalClock.InView"/>, at its position this tick); never in a
    /// world never told a camera.
    /// </summary>
    static bool InView(World world, int slot)
    {
        if (world.View is null || world.Characters.Cold(slot) is not { } cold) return false;

        return Bodies.MedicalClock.InView(world, slot, cold, world.Characters.Next[slot].Position);
    }

    /// <summary>
    /// Debug (the save probe's <c>cycle</c> mode): takes a loaded platoon's squad out of the world now, as its unload timer running out does. False
    /// when the platoon has no squad in the world. Serial phases only.
    /// </summary>
    internal bool ForceUnload(World world, Platoon p)
    {
        if (p.State != PlatoonState.Loaded || world.Squads.Find(p.SquadId) is not { } squad) return false;

        Unload(world, p, squad);
        return true;
    }

    /// <summary>
    /// The platoon leaves the world: its prisoners split off, its package and target kept, its characters kept or despawned (Faithful: a
    /// platoon the original does not keep), the squad released; the platoon goes on as a stand-in.
    /// </summary>
    void Unload(World world, Platoon p, Squad squad)
    {
        var table = world.Characters;
        if (squad.Members.Count >= 2) SplitCaptives(world, p, squad);   // before the members are released: a prisoner is not a stray
        if (squad.Members.Count == 0 && squad.Withheld.Count == 0)
        {
            RemoveWiped(world, p, squad);
            return;
        }

        p.Imprisoned = squad.Members.Any(m => table.TryResolveNext(m, out int ms) && table.Cold(ms)!.IsImprisoned);
        p.CagedAtLoad = false;
        if (squad.Ai is { } flagged) p.IntactFlag = flagged.Intact;   // kept as it was at unload (+0x100)
        if (squad.Ai?.Current is { } running) FollowPackage(world, p, running);

        // where its package was taking it
        if (squad.Ai is { } squadBoard && AiSystem.BoardMoves(squadBoard) && MissionSite(squadBoard) is >= 0 and var mission) p.Target = mission;
        // the camp it ships to (ShippingCamp)
        else if (p.Package is { } shipping && IsShipping(shipping) && squad.Ai is { MissionTown: >= 0 and var camp }) p.Target = camp;

        // Faithful: a platoon the original does not keep (not a town's own, not in a campaign, not occupying) is despawned as it leaves; a save's
        // wild one by the wild switch, which keeps a homeless one only while its sector has room. Neither switch keeps a stranded one.
        bool full = !p.Pinned && Kept(p) && (SectorFull(world, p, squad) || Stranded(world, p, squad));
        if (full || !p.Pinned && !Kept(world, p))
        {
            PayRoamerDespawn(world, p, squad);
            Despawn(world, p);
            if (full) DropKeptSlaves(world, squad.Id);
            return;
        }

        var road = LeaderRoad(world, squad);
        KeepCharacters(world, p, squad);

        foreach (var m in squad.Members) { world.Uniques.Left(m); RemoveMember(world, m); }
        BecomeStandIn(world, p, squad);
        p.Route = road;
    }

    /// <summary>
    /// The rest of the road the squad's leader walks, which its stand-in goes on along (<c>FUN_1407ef4b0</c>, <b>Verified</b>: the leader's road
    /// follower is handed to the new mover); null when he follows none.
    /// </summary>
    List<Vector2>? LeaderRoad(World world, Squad squad)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(EffectiveLeader(world, squad), out int slot) || table.Cold(slot) is not { } cold) return null;
        if (MovementSystem.NextRoadWaypoints(in table.Next[slot], cold, out int start) is not { } road) return null;

        // The last point is the walk's own goal, not the road's.
        var rest = new List<Vector2>();
        for (int i = start; i < road.Length - 1; i++) rest.Add(new Vector2(road[i].Position.X, road[i].Position.Z));

        return rest.Count > 0 ? rest : null;
    }

    /// <summary>
    /// The platoon's squad, its characters gone, is released and the platoon goes on as a stand-in from where the squad stood: the route it had
    /// before it was loaded lies behind it, so it is dropped (<c>FUN_1407ef4b0</c>, <b>Verified</b>: each unload makes a new mover there).
    /// </summary>
    void BecomeStandIn(World world, Platoon p, Squad squad)
    {
        world.Squads.Remove(squad.Id);
        ForgetSquad(squad.Id);
        p.State = PlatoonState.Unloaded;
        p.DwellLeft = 5;
        p.SquadId = -1;
        p.UnloadAtTick = -1;
        p.DropRoute();
    }

    /// <summary>
    /// An unloading platoon that is kept: a save's squad stays in Stored, and its money, shop, AI, memory and package go with it.
    /// </summary>
    void KeepCharacters(World world, Platoon p, Squad squad)
    {
        if (squad.Shop is { } openShop) Trading.TradeSystem.Settle(world, squad, openShop);

        // a made never-made one keeps its squad in Stored
        if (p.Saved is { } saved && p.Stored is null)
        {
            p.Position = PlatoonPosition(world, squad, p.Position);
            Saving.SavedCharacters.Store(world, saved, p.Position);
            WithheldResidents.Store(squad, null);
        }

        p.Purse = squad.Purse;

        // One on the road takes the town it is in when it comes back as already entered, like a squad just made (AiSystem.Attach), and goes on to
        // the town its package was taking it to.
        if (!p.Pinned && squad.Ai is not null) p.Stay = Ai.TownStay.Of(squad) is { } stay && (!stay.Town.IsNone || stay.Mission is not null) ? stay : null;

        // Meitou: a roaming squad the population made keeps its characters from now on.
        if (p.Stored is null && p.Saved is null && !p.Pinned) p.Stored = new StoredSquad { Name = squad.Name, Pinned = false };
        if (p.Stored is { } stored)
        {
            stored.Shop = squad.Shop;
            stored.Ai = Saving.AiSave.OfSquad(squad);
            stored.Memory = Memory?.Take(squad.Id);
            stored.HomeFilled = squad.HomeFilled;
            stored.Package = p.Package = squad.Ai?.Current?.Id ?? stored.Package;
            p.Position = Store(world, squad, stored);
        }
    }

    /// <summary>
    /// A loaded platoon's step beside its squad's own AI: its campaign's step. Every other loaded platoon acts out its package's goals itself, one
    /// without packages stands idle (docs/game/factions-squads-towns.md "Squads without packages"), a held one's too, so the population orders no
    /// leader; the stand-in chooses afresh once it unloads (a held one's travel stays the mod's, <see cref="ModTravel"/>).
    /// </summary>
    void StepTrip(World world, Platoon p, Squad squad)
    {
        if (p.Campaign is not null)
        {
            StepCampaignLoaded(world, p, squad);
            return;
        }

        if (p.Pinned || p.Wild || p.Dead || p.Captive) return;
        (p.Target, p.WaitLeft, p.Point) = (-1, 0, null);
    }

    /// <summary>
    /// The town (site index) a travelling package heads for: its mission town, else its mission town hand's placed town; -1: none.
    /// </summary>
    internal static int MissionSite(Blackboard board) => board.MissionTown >= 0 ? board.MissionTown : board.Destination.Site;

    /// <summary>
    /// A squad unloading with <paramref name="running"/> as its package: the platoon keeps it and takes its off-screen job (<c>FUN_1407ee790</c>
    /// re-reads the job from the blackboard's current package each step, <c>FUN_140268840</c>, <b>Verified</b>). A job that goes to fixed places
    /// (home, a patrol round it) starts at once: no wait, a new destination.
    /// </summary>
    void FollowPackage(World world, Platoon p, Meitou.Data.Gameplay.Ai.AiPackage running)
    {
        p.Package = running.Id;
        var job = PlatoonJobs.WarJob(p, running) ?? PlatoonJobs.JobOf(running.Unloaded);
        if (job == p.Job) return;
        p.Job = job;
        if (job is not (PlatoonJob.GoHome or PlatoonJob.PatrolShortRange) || p.Campaign is not null || p.Pinned || p.Wild) return;
        p.Point = null;
        p.WaitLeft = 0;
        ChooseNext(world, p);
    }

    /// <summary>
    /// Whether a point is out of the loaded zones (<c>FUN_1407c06f0</c>, <b>Verified</b>): its zone is not active, or it lies outside that zone's box
    /// trimmed by <see cref="ZoneActivation.ActivationTrim"/> (the box of <see cref="Dwelt"/>).
    /// </summary>
    internal bool OutOfZone(Vector3 at)
    {
        var zone = WorldLayout.ZoneOf(at.X, at.Z);
        if (!_active.Contains(zone)) return true;
        var (minX, minZ, maxX, maxZ) = ZoneActivation.TrimmedBox(zone, _active, ZoneActivation.ActivationTrim);
        return at.X < minX || at.Z < minZ || at.X > maxX || at.Z > maxZ;
    }

    /// <summary>
    /// A member the squad's place may follow: there, not down (<see cref="Ai.SquadIntact.Down"/>, the original's <c>isDown</c>: dead, out cold,
    /// playing dead, carried or whole-body ragdolled) and not in a bed or cage; when <paramref name="awakeOnly"/> is true, also not dormant on an
    /// unloaded zone edge.
    /// </summary>
    static bool Standing(CharacterTable table, CharacterId id, bool awakeOnly = false) =>
        !Ai.SquadIntact.Down(table, id) && table.TryResolveNext(id, out int s)
        && (!awakeOnly || !table.Previous[s].Dormant)
        && table.Cold(s) is { InSomething: Locks.HeldState.None };

    /// <summary>
    /// The squad's effective leader (<c>FUN_140792b90</c>, <b>Verified</b>): its leader while standing, else the cached <see cref="Squad.Backup"/>
    /// while standing (and, an engine guard, still in the squad), else the first member (in list order) that is not down and stands in an active
    /// zone, which is cached as the backup; else the leader itself, down or not. The member scan is skipped while the leader is in a bed or cage: the
    /// original tests the <i>leader's</i> bed or cage state there, not the member's (<b>Verified</b> by the decompile; possibly a slip of the original).
    /// </summary>
    internal CharacterId EffectiveLeader(World world, Squad squad)
    {
        var lead = FindEffectiveLeader(world, squad, out bool scanned);
        if (scanned) squad.Backup = lead;

        return lead;
    }

    /// <summary>
    /// <see cref="EffectiveLeader"/> without caching a backup: a pure read, safe in any phase (the AI's think reads it from its partitions).
    /// </summary>
    internal CharacterId ActingLeader(World world, Squad squad) => FindEffectiveLeader(world, squad, out _);

    /// <summary>
    /// The squad's effective leader (<see cref="ActingLeader"/>) from any phase: its leader while standing (checked first, without looking up this
    /// system), else as <see cref="ActingLeader"/> finds it; the stored leader without a population system.
    /// </summary>
    internal static CharacterId ActingLeaderOf(World world, Squad squad) =>
        Standing(world.Characters, squad.Leader, awakeOnly: world.Settings.Server is not null)
            ? squad.Leader
            : world.SystemOf<PopulationSystem>()?.ActingLeader(world, squad) ?? squad.Leader;

    /// <summary>
    /// <see cref="EffectiveLeader"/>'s search; <paramref name="scanned"/> when the answer came from the member scan, the one the original caches.
    /// </summary>
    CharacterId FindEffectiveLeader(World world, Squad squad, out bool scanned)
    {
        scanned = false;
        var table = world.Characters;
        bool awakeOnly = world.Settings.Server is not null;
        if (Standing(table, squad.Leader, awakeOnly)) return squad.Leader;

        // A backup that has left the squad since it was cached (split off, recruited, moved) is passed over (engine guard).
        if (Standing(table, squad.Backup, awakeOnly) && squad.Members.Contains(squad.Backup)) return squad.Backup;
        if (table.TryResolveNext(squad.Leader, out int ls) && table.Cold(ls) is { InSomething: not Locks.HeldState.None }) return squad.Leader;
        foreach (var m in squad.Members)
        {
            if (Ai.SquadIntact.Down(table, m) || !table.TryResolveNext(m, out int s)) continue;
            if (awakeOnly && table.Previous[s].Dormant) continue;

            var at = table.Previous[s].Position;
            if (!_active.Contains(WorldLayout.ZoneOf(at.X, at.Z))) continue;
            scanned = true;
            return m;
        }

        return squad.Leader;
    }

    /// <summary>
    /// A loaded platoon's place (<c>FUN_1404fed50</c>, <b>Verified</b>): its effective leader's while that one is not down, else the mean of the
    /// members that are not dead (a knocked-out one counts; divided by the number summed), else where it was.
    /// </summary>
    Vector2 PlatoonPosition(World world, Squad squad, Vector2 last)
    {
        var table = world.Characters;
        var lead = EffectiveLeader(world, squad);
        if (!Ai.SquadIntact.Down(table, lead) && table.TryResolveNext(lead, out int ls))
        {
            var at = table.Previous[ls].Position;
            return new Vector2(at.X, at.Z);
        }

        var sum = Vector2.Zero;
        int n = 0;
        foreach (var m in squad.Members)
        {
            if (!table.TryResolveNext(m, out int s) || table.Cold(s) is not { } cold || cold.DiedTick >= 0 || cold.Medical is { Dead: true }) continue;
            sum += new Vector2(table.Previous[s].Position.X, table.Previous[s].Position.Z);
            n++;
        }

        return n > 0 ? sum / n : last;
    }

    /// <summary>
    /// The squad member <paramref name="member"/> when it is a character that is not dead (a knocked-out one counts); null otherwise.
    /// </summary>
    internal static CharacterCold? NotDead(World world, CharacterId member)
    {
        var table = world.Characters;
        return table.TryResolveKept(member, out int s) && table.Cold(s) is { } cold && cold.DiedTick < 0 && cold.Medical is not { Dead: true }
            ? cold
            : null;
    }

    /// <summary>
    /// Whether no member is a character that is not dead (<c>FUN_1404fed50</c> counts every member but a dead character; a knocked-out one counts).
    /// </summary>
    internal static bool AllDead(World world, Squad squad)
    {
        if (squad.Withheld.Count > 0) return false;   // a code mod's withheld residents live on out of the world (WithheldResidents)

        foreach (var m in squad.Members)
        {
            if (NotDead(world, m) is not null) return false;
        }

        return true;
    }

    /// <summary>
    /// <c>Platoon::declareDead</c> (<c>FUN_140797090</c>, <b>Verified</b>), once: a squad of a template with <c>regenerates</c> whose town lives is
    /// only marked to be made afresh at its next activation (and may declare again); any other platoon is <see cref="Platoon.Dead"/>: out of its
    /// town's pools at once (<see cref="FillPools"/> no longer counts it), not kept, destroyed when it unloads. Its dead lie where they fell. A body
    /// split off a town's squad (<see cref="SplitOff"/>) is declared dead whatever its template (engine choice: the original keeps such a persistent
    /// platoon marked and unloads it with the body when nobody looks, and a server's players each look elsewhere).
    /// </summary>
    void DeclareDead(World world, Platoon p, Squad squad)
    {
        if (KeptWiped(world, p, squad)) p.Regenerate = true;
        else p.Dead = true;
    }

    /// <summary>
    /// The unload of a platoon the original does not keep (<c>FUN_14079c600</c>, <b>Verified</b>; serial phase): not the whole squad at once but each
    /// member, dead or alive, by its own place (neither the loop nor its zone test <c>FUN_1407c06f0</c> asks whether it is dead), so a corpse on the
    /// player's shoulder stays wherever its squad was left. One out of the zone is destroyed ("wandered out of zone"); while the anchor (the
    /// effective leader, <see cref="EffectiveLeader"/>) is out of it, so is every member within 600 of it ("leader wandered out of zone"). A member
    /// in the zone and not near an absent leader stays, and the platoon with it; a member on screen (<see cref="InView"/>, <c>Character+0x1a9</c>) is
    /// never out of the zone nor taken with its leader. True when some stay (the others are gone, the squad goes on); false when none would, which
    /// leaves the whole squad to the caller's despawn (and its pool payment) unchanged.
    /// </summary>
    bool ThinOutOfZone(World world, Platoon p, Squad squad)
    {
        var table = world.Characters;
        _thinStay.Clear();
        _thinGo.Clear();
        var anchor = EffectiveLeader(world, squad);
        bool leaderOut = false;
        var anchorAt = Vector3.Zero;
        if (table.TryResolveNext(anchor, out int anchorSlot))
        {
            anchorAt = table.Next[anchorSlot].Position;
            leaderOut = !InView(world, anchorSlot) && OutOfZone(anchorAt);
        }

        foreach (var m in squad.Members)
        {
            if (!table.TryResolveNext(m, out int slot)) continue;

            var at = table.Next[slot].Position;
            bool near = leaderOut && Vector3.DistanceSquared(at, anchorAt) < LeaderOutOfZoneRadiusSq;
            if (!InView(world, slot) && (OutOfZone(at) || near)) _thinGo.Add(m);
            else _thinStay.Add(m);
        }

        if (_thinStay.Count == 0) return false;
        foreach (var m in _thinGo)
        {
            if (!Living(world, m))
            {
                Bodies.Deaths.RemoveBody(world, m);
                continue;
            }

            if (table.Cold(m.Slot) is { } cold) ReleaseUnique(world, cold.RecordId, m, false);
            RemoveMember(world, m);
        }

        squad.Members.RemoveAll(m => _thinGo.Contains(m));
        if (_thinGo.Contains(squad.Leader)) squad.Leader = SquadRegistry.Successor(_thinStay, table);

        // The dead do not move the platoon's place (PlatoonPosition).
        if (Living(world, squad.Leader) && table.TryResolveNext(squad.Leader, out int lead))
            p.Position = new Vector2(table.Next[lead].Position.X, table.Next[lead].Position.Z);
        return true;
    }

    #endregion

    #region Unloaded to loaded

    /// <summary>
    /// The built roamers taken from the queue, taken in by platoon id.
    /// </summary>
    readonly List<BuiltRoamer> _readyRoamers = [];

    /// <summary>
    /// Spawn mode 3 (<c>FUN_1404ffad0</c>, <b>Verified</b>): a platoon whose home no longer fits its home town's version (<see cref="HomeRefused"/>)
    /// is not activated. Its template's leader being unique, the template's uniques it holds are released and the flag stays (the keep test refuses
    /// it unless persistent); otherwise the persistent flag is cleared as well. Either way the keep test then fails (<see cref="Kept"/>) and the
    /// platoon goes with the orphan timer. Whether it was refused.
    /// </summary>
    bool RefuseReplacedHome(World world, Platoon p)
    {
        if (!HomeRefused(p))
        {
            p.ReplacedHome = false;
            return false;
        }

        p.ReplacedHome = true;
        p.State = PlatoonState.Unloaded;
        if (_data.Db.Find(p.TemplateId) is { } template
            && UniqueCharacters.IsUnique(template.GetReferences("leader") is { Count: > 0 } l ? _data.Db.Find(l[0].TargetStringId) : null))
            ReleaseUniques(world, p);
        else p.PersistentCleared = true;
        return true;
    }

    /// <summary>
    /// Whether spawn mode 3 refuses a platoon (<see cref="RefuseReplacedHome"/>): a saved one whose <c>basetown</c> no longer fits its home town's
    /// replacement (<see cref="HomeFits(Platoon)"/>), or one stored this session from an older version of its town (<see cref="Outdated"/>). A
    /// mod's guest (<see cref="Platoon.Guest"/>) never.
    /// </summary>
    bool HomeRefused(Platoon p)
    {
        if (p.Guest || (uint)p.Origin >= (uint)_data.Sites.Count) return false;
        if (p.Saved is not null && !p.Superseded) return !HomeFits(p);

        return Outdated(p, _data.Sites[p.Origin]);
    }

    /// <summary>
    /// In Meitou mode (<see cref="OffscreenOverrides"/>), a town platoon stored this session from an older version of its town (one still in the
    /// world when the town changed: a squad chasing the player, say) goes at its activation as the others went at the change
    /// (<see cref="DropHomeless"/>), so it does not come back beside the new residents; Faithful refuses it (<see cref="RefuseReplacedHome"/>).
    /// One a code mod's claim replaced goes in either (<see cref="Platoon.Superseded"/>). Whether it went.
    /// </summary>
    bool DropOutdated(World world, Platoon p)
    {
        if ((!OffscreenOverrides || p.Saved is not null) && !p.Superseded || (uint)p.Origin >= (uint)_data.Sites.Count) return false;
        if (!Outdated(p, _data.Sites[p.Origin])) return false;

        Despawn(world, p);
        return true;
    }

    /// <summary>
    /// The home-hand test of activation: the platoon's <c>basetown</c> (unset: its town's own TOWN) names the town's own TOWN when it has no
    /// replacement, else the replacement.
    /// </summary>
    bool HomeFits(Platoon p) =>
        HomeFits(p.Saved!.LegacyBaseTown,
            p.Saved.RetaggedBaseTown ?? p.Saved.Source.Record.Strings.GetValueOrDefault("basetown", ""),
            _data.Sites[p.Origin].Record.Id, _data.Sites[p.Origin].Replacement?.Id);

    /// <summary>
    /// The activation's home test: an older Meitou save's platoon always fits; else an unset or own <paramref name="home"/> fits only a town with no
    /// replacement, otherwise <paramref name="home"/> must be the replacement.
    /// </summary>
    internal static bool HomeFits(bool legacy, string home, string own, string? replacement) =>
        legacy || (home.Length == 0 || home == own ? replacement is null : home == replacement);

    /// <summary>
    /// Where a travelling stand-in comes back. Inside a cliff the short rings can miss every surface (#3064). Try the same wider start search
    /// its stranded walkers would use before they have to walk out through the rock. Keep raised floors and wall tops out of that fallback.
    /// </summary>
    static Vector2 ActivationSpot(IWalkability walk, Vector2 at)
    {
        if (WalkableSpots.Nearest(walk, at, out var spot)) return spot;
        if (walk is not NavmeshWalkability nav) return at;

        var from = new Vector3(at.X, walk.TerrainHeight(at.X, at.Y), at.Y);
        if (!nav.World.TryFindPolygon(from, NavQuery.StrandedStartReach, out _, out var point)) return at;

        var ground = new Vector2(point.X, point.Z);
        return WalkableSpots.GroundLevel(walk, ground) is null ? at : ground;
    }

    /// <summary>
    /// Registers the buildings of the town a platoon has its home in before its members come in (<b>Engine</b>, #3653). A saved resident whose own
    /// zone is active comes in while its town still waits for the town's zone (<see cref="Ready"/>). Without the home's doors its shopkeeper found
    /// none left to open and cleared the squad's house flag, so the shop the save had locked up for the night was never opened again.
    /// </summary>
    void RegisterHomeTown(World world, Platoon p)
    {
        if (!p.Pinned || p.Origin < 0 || world.Fixtures.IsRegistered(p.Origin)) return;

        if (HomeOf(world, p, _data.Sites[p.Origin]) is not null) world.Fixtures.RegisterSite(world, _data, p.Origin);
    }

    /// <summary>
    /// Report failure separately from an empty squad, which would delete the platoon.
    /// </summary>
    void QueueRoamer(int id, Func<BuiltRoamer> build)
    {
        _work!.Add(new PopulationBuild(
            () => _builtRoamers.Enqueue(build()),
            () => _builtRoamers.Enqueue(new BuiltRoamer(id, null, Failed: true))));
    }

    /// <summary>
    /// Starts bringing a platoon's characters into the world: a stand-in that travelled comes back on walkable ground, and its characters are built
    /// (on the build thread when there is one). A wiped shop squad kept for its new vendor stays out until its shop's day is up
    /// (<see cref="ShopVendorRespawn.Holds"/>).
    /// </summary>
    void Activate(World world, Platoon p)
    {
        if (DropOutdated(world, p) || RefuseReplacedHome(world, p) || _vendors.Holds(world, p)) return;
        p.State = PlatoonState.Activating;
        RegisterHomeTown(world, p);

        // A stand-in that travelled comes back on walkable ground (it went in straight lines, over water and through buildings); one that did not
        // keeps its characters' places.
        var anchor = p.Stored?.Anchor ?? p.Saved?.Anchor;
        bool travelled = anchor is not { } a || Vector2.DistanceSquared(a, p.Position) > 1;
        if (travelled && !TownBound(world, p) && (!p.Wild || p.ModDrafted))
            p.Position = ActivationSpot(world.Walkability, p.Position);
        if (world.RaidGateFix) EvictFromPlayerBase(world, p);

        ulong seed = world.Seed;
        var position = p.Position;
        int id = p.Id;

        // A save's never-made squad: made from its template into this platoon (FUN_1404ffad0). With no one planned it has nothing to come as: it is
        // dropped (its record stays in the save, which will try again at the next load).
        if (p.Unmade)
        {
            using var setup = world.BeginCharacterSetup();
            p.Regenerate = false;   // built from its template either way (FUN_1404ffad0)
            if (MakeUnmade(world, p) is null)
            {
                if (p.Saved is { } none) none.PlatoonId = -1;
                world.Platoons.Remove(p.Id, PlatoonGone.NoMembers);
            }

            setup.Complete();
            return;
        }

        // A town's or nest's squad that lost too many: made afresh (its characters are gone), or with the fix only its missing members return while
        // someone survives. Not behind the loading screen, where the original's Loading... panel shows: it then brings the squad in as it is and
        // keeps the mark for its next activation (FUN_1404ffad0), so a save's squad loads with its saved characters (#1744).
        if (p.Regenerate && !_preparingLoad)
        {
            if (world.RegenerateMembersOnlyFix && HasLivingToKeep(world, p))
            {
                p.Regenerate = false;
                p.TopUp = true;
            }
            else
            {
                bool bossReturned = _bosses.BeforeRegenerate(world, p);
                p.Regenerate = false;
                using var setup = world.BeginCharacterSetup();
                var remade = p.Origin < 0 ? RegenerateWild(world, p)
                    : p.Pinned ? Regenerate(world, p)
                    : RenewRoamer(world, p);
                setup.Complete();
                if (remade is not null)
                {
                    if (bossReturned) _bosses.ResetLoot(world, remade.Town, remade.HomeBuilding);
                    return;
                }   // else (the template plans no one now) it comes back as it is
            }
        }

        if (OffscreenHealing) Recover(world, p);

        // A stored squad: its own characters, at once (nothing to build).
        if (p.Stored is not null)
        {
            FinishRoamer(world, new BuiltRoamer(id, null));
            return;
        }

        // A save's platoon: its saved characters (their records read on the build thread, like a new squad's looks).
        if (p.Saved is { } saved && world.Saved is { } context)
        {
            if (_work is null)
                FinishRoamer(world, new BuiltRoamer(id, null, Saving.SavedCharacters.Prepare(saved, _data, context.Appearances, context)));
            else
            {
                QueueRoamer(id, () => new BuiltRoamer(id, null, Saving.SavedCharacters.Prepare(saved, _data, context.Appearances, context)));
            }

            return;
        }

        // A player-owned platoon with nobody to bring is never filled from its template (FUN_1404ffad0, Verified): it is removed.
        if (p.Faction >= 0 && _data.IsPlayerFaction(world, p.Faction))
        {
            world.Platoons.Remove(p.Id, PlatoonGone.NoMembers);
            return;
        }

        var overrides = p.SpawnOverrides;
        var customizers = CustomizersOf(world);
        long tick = world.Tick;
        int siteIndex = p.Origin;
        var states = StatesOf(p);
        if (_work is null)
        {
            var built = BuildRoamer(p.TemplateId, p.Faction, p.Key, seed, position, p.MemberCap, overrides, siteIndex, customizers, tick, states);
            FinishRoamer(world, new BuiltRoamer(id, built));
        }
        else
        {
            string template = p.TemplateId;
            int faction = p.Faction;
            ulong key = p.Key;
            int cap = p.MemberCap;
            QueueRoamer(id, () => new BuiltRoamer(id,
                BuildRoamer(template, faction, key, seed, position, cap, overrides, siteIndex, customizers, tick, states)));
        }
    }

    /// <summary>
    /// Null when the template is gone or plans no one now (e.g. a save's platoon whose members are all dead or unique). A code mod's spawn
    /// keeps its member cap (<paramref name="cap"/>, 0: none) and look overrides (<paramref name="spawnOverrides"/>).
    /// <paramref name="states"/>: the world states it is gated by (null: the shared ones).
    /// </summary>
    BuiltSquad? BuildRoamer(string templateId, int faction, ulong key, ulong seed, Vector2 position, int cap = 0,
        SpawnOptions? spawnOverrides = null, int siteIndex = -1, SpawnCustomizers? customizers = null, long tick = 0,
        IWorldStates? states = null)
    {
        if (_data.Db.Find(templateId) is not { } record) return null;
        var townFaction = faction >= 0 ? _data.FactionRecord(faction) : null;
        return BuildOne(SquadTemplate.From(record), faction, townFaction, key, seed, position, cap, spawnOverrides, siteIndex, customizers, tick,
            states: states);
    }

    /// <summary>
    /// Finishes at most one finished roaming platoon build (the original builds one queued squad request per rendered frame, <c>FUN_140583310</c>; a
    /// tick stands for a frame here). Returns whether it made one; a build whose platoon is gone costs no frame.
    /// </summary>
    bool DrainRoamers(World world)
    {
        while (_builtRoamers.TryDequeue(out var queued)) _readyRoamers.Add(queued);
        _readyRoamers.Sort(static (a, b) => a.Platoon.CompareTo(b.Platoon));
        while (_readyRoamers.Count > 0)
        {
            var b = _readyRoamers[0];
            _readyRoamers.RemoveAt(0);
            if (world.Platoons.Find(b.Platoon) is not { State: PlatoonState.Activating }) continue;
            FinishRoamer(world, b);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Takes a built platoon into the world: its stored, saved or fresh characters as its squad, if it is still being activated.
    /// </summary>
    void FinishRoamer(World world, BuiltRoamer b)
    {
        var p = world.Platoons.Find(b.Platoon);
        if (p is null || p.State != PlatoonState.Activating) return;

        if (b.Failed)
        {
            p.State = PlatoonState.Unloaded;
            p.AwaitsLeave = true;
            return;
        }

        using var setup = world.BeginCharacterSetup();
        SpawnRoamer(world, b, p);
        setup.Complete();
    }

    /// <summary>
    /// Makes this accepted platoon's members and finishes their native squad, home and slave links.
    /// </summary>
    void SpawnRoamer(World world, BuiltRoamer b, Platoon p)
    {
        Squad? squad;
        if (p.Stored is { } stored) squad = SpawnStored(world, p, stored);
        else if (p.Saved is { Wild: not null } wild)
        {
            // A save's wild platoon wanders round its nest, or (homeless) round where it stands.
            var (centre, homeRadius, nest) = WildHome(wild, p.Position);
            squad = b.Saved is { } wildMembers ? Saving.SavedCharacters.Spawn(world, p, wild, wildMembers, _data, _assembly, centre, homeRadius) : null;
            BindNest(squad, nest, wild.WildSite);
        }
        else
        {
            var site = _data.Sites[p.Origin];
            float radius = site.Town.SizeRadius * site.Town.TownRadiusMult;
            if (b.Saved is { } members && p.Saved is { } saved)
            {
                squad = Saving.SavedCharacters.Spawn(world, p, saved, members, _data, _assembly, new Vector2(site.Position.X, site.Position.Z),
                    Math.Max(radius * 0.8f, 40));
            }
            else squad = b.Squad is null ? null : SpawnSquad(world, b.Squad, site, radius, platoonId: p.Id, spawnKind: CharacterSpawnKind.Platoon);
        }

        if (squad is null)
        {
            p.TopUp = false;
            if (HoldsDead(p) || HoldsAwaited(world, p)) return;

            // Nobody to spawn: the pool is free to make another (a saved platoon whose members are all dead lies as corpses with no squad; a save
            // keeps it by the declared-dead rule, SaveCapture.DropsDead).
            if (p.Saved is { } empty) empty.PlatoonId = -1;
            world.Platoons.Remove(p.Id, PlatoonGone.NoMembers);
            return;
        }

        if (p.Saved is { SquadId: >= 0 } sp && p.Stored is null)
        {
            RepointSlaves(world, sp.SquadId, squad.Id);
            sp.SquadId = -1;
        }

        if (p.Saved is { } back && p.Stored is null) WithheldResidents.Restore(squad, back);
        if (squad.SpawnSize == 0) squad.SpawnSize = p.Saved?.Members.Count ?? p.Size;
        squad.Purse = p.Purse;
        MoveOutOfPlayerWalls(world, squad);
        p.State = PlatoonState.Loaded;
        p.SquadId = squad.Id;
        p.UnloadAtTick = -1;
        if (b.Squad is { } made && p.Stored is null && (uint)p.Origin < (uint)_data.Sites.Count)
        {
            var originSite = _data.Sites[p.Origin];
            MakeSlavesForPlatoon(world, made, squad, p, originSite, originSite.Town.SizeRadius * originSite.Town.TownRadiusMult);
        }

        if (p.TopUp)
        {
            p.TopUp = false;
            if (world.RegenerateMembersOnlyFix) TopUpRegenerated(world, p, squad);
        }
    }

    /// <summary>
    /// A save's platoon that came in with only its dead is declared dead as it comes in (<c>Platoon::declareDead</c> <c>FUN_140797090</c>,
    /// <b>Verified</b>): one whose template <c>regenerates</c> and whose town or nest lives is only marked (+0x118) and stays, its dead lying, to be
    /// made afresh when it next comes in (<see cref="Platoon.AwaitsLeave"/>); true then. Never one a code mod drafted
    /// (<see cref="Platoon.ModDrafted"/>), which would come back as other people.
    /// </summary>
    bool HoldsDead(Platoon p)
    {
        if (p.ModDrafted || p.Saved is not { Members.Count: > 0 } saved) return false;

        bool regenerates = p.Origin >= 0 ? KeptWiped(p.TemplateId, p.Origin) : saved.WildSite >= 0 && NestRegenerates(p.TemplateId, saved.WildSite);
        if (!regenerates) return false;

        p.Regenerate = true;
        p.AwaitsLeave = true;
        p.State = PlatoonState.Unloaded;
        return true;
    }

    /// <summary>
    /// A wiped pinned town platoon kept for boss respawn whose template cannot make anyone yet (its unique is still alive with a player or waiting
    /// on its respawn clock), or (Meitou) a save's town shop squad saved waiting for its new vendor (<see cref="KeptForVendor"/>), with only its dead
    /// or no one: stays unloaded and regenerating instead of being deleted with no members.
    /// </summary>
    bool HoldsAwaited(World world, Platoon p)
    {
        if (!p.Pinned || p.Origin < 0 || !KeptWiped(p) && !KeptForVendor(world, p)) return false;

        p.Regenerate = true;
        p.AwaitsLeave = true;
        p.State = PlatoonState.Unloaded;
        return true;
    }

    /// <summary>
    /// Keeps non-player platoons from materialising inside a player outpost's sealed walls (and keeps phase-0 campaign platoons outside their gated
    /// target outpost even when its walls are partially unloaded or unsealed), relocating the stand-in to walkable ground outside the nearest outer
    /// gate before its members spawn (<see cref="World.RaidGateFix"/>). Leaves captives, dead squads, town-bound residents, wild squads, and
    /// non-campaign contracted allies/mercenaries untouched.
    /// </summary>
    void EvictFromPlayerBase(World world, Platoon p)
    {
        if (p.Faction < 0 || _data.IsPlayerFaction(world, p.Faction)) return;
        if (p.Captive || p.Dead || TownBound(world, p) || p.Wild) return;
        if (p.Campaign is null && PlatoonContracts.ContractOf(world, p) is not null) return;
        if (p.Stored is { } stored && stored.Members.Any(m => m.Cold.InSomething != Locks.HeldState.None)) return;

        var locks = world.SystemOf<Locks.LockSystem>();
        var regions = locks?.Regions;
        if (regions is not null)
        {
            float y = world.Walkability.GroundHeight(p.Position.X, p.Position.Y);
            int code = regions.CodeAt(new Vector3(p.Position.X, y, p.Position.Y));
            if (code > 0 && ContainingPlayerOutpost(world, p.Position, p.Faction) is { } walled)
            {
                bool sealedIn = p.Campaign is { Phase: 0 } || locks!.RouteState(world, code, 0, p.Position, out _) != 1;
                if (sealedIn)
                {
                    var centre = new Vector2(walled.Position.X, walled.Position.Z);
                    var exit = TownExit.HasGates(world, _data, CampaignTown.OfPlayer(walled.Number))
                        ? TownExit.Of(world, _data.Db, regions, walled, _campaignGates, p.Position)
                        : PushPastRadius(p.Position, centre, walled.Radius + 200);
                    p.Position = OutsideSpot(world, regions, exit, centre);
                    return;
                }
            }
        }

        if (p.Campaign is not { Phase: 0 } camp || camp.Target.PlayerTown <= 0) return;
        if (world.Buildings.FindTown(camp.Target.PlayerTown) is not { Twin: false } targetOutpost) return;
        if (!TownExit.HasGates(world, _data, camp.Target)) return;

        var targetCentre = new Vector2(targetOutpost.Position.X, targetOutpost.Position.Z);
        var gateExit = TownExit.Of(world, _data.Db, regions, targetOutpost, _campaignGates, p.Position);
        float distCentre = Vector2.Distance(p.Position, targetCentre);
        float distExit = Vector2.Distance(p.Position, gateExit);
        float exitCentre = Vector2.Distance(gateExit, targetCentre);
        if (distCentre < targetOutpost.Radius * 0.85f && distExit > GateArrivalReach && distCentre < exitCentre - 100)
            p.Position = OutsideSpot(world, regions, gateExit, targetCentre);
    }

    /// <summary>
    /// The non-twin player-owned outpost containing <paramref name="at"/> (first within its radius, else nearest within radius + 500) that is not
    /// owned by <paramref name="faction"/>; null when none holds it.
    /// </summary>
    Construction.PlayerTown? ContainingPlayerOutpost(World world, Vector2 at, int faction)
    {
        Construction.PlayerTown? near = null;
        float nearDistSq = float.MaxValue;
        foreach (var pt in world.Buildings.Towns)
        {
            if (pt.Twin || pt.Owner == faction || !_data.IsPlayerFaction(world, pt.Owner)) continue;

            float dSq = Vector2.DistanceSquared(at, new Vector2(pt.Position.X, pt.Position.Z));
            if (dSq <= pt.Radius * pt.Radius) return pt;

            float slack = pt.Radius + 500;
            if (dSq <= slack * slack && dSq < nearDistSq) (near, nearDistSq) = (pt, dSq);
        }

        return near;
    }

    /// <summary>
    /// Projects <paramref name="at"/> outward from <paramref name="centre"/> to <paramref name="radius"/>.
    /// </summary>
    static Vector2 PushPastRadius(Vector2 at, Vector2 centre, float radius)
    {
        var dir = at - centre;
        return centre + (dir.LengthSquared() < 1 ? Vector2.UnitX : Vector2.Normalize(dir)) * radius;
    }

    /// <summary>
    /// Finds a walkable ground spot outside walled regions near <paramref name="target"/>, stepping outward from <paramref name="centre"/> if the
    /// exact point falls on unwalkable terrain or inside walls; falls back to <see cref="ActivationSpot"/>.
    /// </summary>
    static Vector2 OutsideSpot(World world, Locks.IGateRegions? regions, Vector2 target, Vector2 centre)
    {
        var walk = world.Walkability;
        if (WalkableSpots.Nearest(walk, target, out var direct) && WalkableSpots.GroundLevel(walk, direct) is not null
            && !TownExit.InsideWalls(world, regions, direct))
            return direct;

        var away = target - centre;
        var dir = away.LengthSquared() < 1 ? Vector2.UnitX : Vector2.Normalize(away);
        ReadOnlySpan<float> distances = [100, 250, 450];
        ReadOnlySpan<float> angles = [0, 0.5f, -0.5f, 1.0f, -1.0f];
        foreach (float dist in distances)
        {
            foreach (float angle in angles)
            {
                var step = dir * StrictMathF.Cos(angle) + new Vector2(-dir.Y, dir.X) * StrictMathF.Sin(angle);
                var probe = target + step * dist;
                if (WalkableSpots.Nearest(walk, probe, out var spot) && WalkableSpots.GroundLevel(walk, spot) is not null
                    && !TownExit.InsideWalls(world, regions, spot))
                    return spot;
            }
        }

        return ActivationSpot(walk, target);
    }

    /// <summary>
    /// The repair right after a squad's characters are made (<c>FUN_1404ffad0</c>, <b>Verified</b>): a squad of a faction that is not the player's
    /// whose place is in a player town (or, with <see cref="World.RaidGateFix"/>, anywhere in the open beside a player town) and in the open (gate
    /// code 0 there) has each member that is alive, up, not in a bed or cage and inside walls (its own code above 0) moved to the place, with a red
    /// message "Character &lt;name&gt; of &lt;squad&gt; tried to spawn inside walls!" (the message is not coloured here), told only to the town's
    /// player (the original's one player). Nothing where the codes are unknown. <paramref name="last"/> is the platoon's own place, which counts
    /// for a squad made in its home (<see cref="AtHome"/>).
    /// </summary>
    void MoveOutOfPlayerWalls(World world, Squad squad, Vector2? last = null)
    {
        if (_data.PlayerFactionOf(world) < 0 || _data.IsPlayerFaction(world, squad.Faction)) return;
        if (world.SystemOf<Locks.LockSystem>()?.Regions is not { } regions) return;

        var place = last is { } at ? new Vector3(at.X, world.Walkability.GroundHeight(at.X, at.Y), at.Y) : squad.Position;
        if (regions.CodeAt(place) != 0) return;

        int placeOwner = AiSystem.TownAt(_data, world, place) is { IsNone: false } town ? town.Owner(world, _data) : -1;
        bool placeInPlayerTown = placeOwner >= 0 && _data.IsPlayerFaction(world, placeOwner);
        if (!placeInPlayerTown && !world.RaidGateFix) return;

        var table = world.Characters;
        foreach (var id in squad.Members)
        {
            if (!table.TryResolveNext(id, out int slot) || table.Cold(slot) is not { } c) continue;
            if (c.DiedTick >= 0 || c.Medical is { Incapacitated: true } || c.InSomething != Locks.HeldState.None) continue;

            var memberPos = table.Next[slot].Position;
            if (regions.CodeAt(memberPos) <= 0) continue;

            int owner = placeInPlayerTown
                ? placeOwner
                : AiSystem.TownAt(_data, world, memberPos) is { IsNone: false } memberTown ? memberTown.Owner(world, _data) : -1;
            if (owner < 0 || owner == squad.Faction || !_data.IsPlayerFaction(world, owner)) continue;

            table.Next[slot].Position = place;
            world.PostAbout(owner,
                Loc.Tr("Character {1} of {2} tried to spawn inside walls!", world.ShownName(c, ShownPlace.Notice), world.ShownName(squad)));
        }
    }

    /// <summary>
    /// Where a save's wild platoon keeps to: its nest's centre and radius, and the nest, as the nest's own squads (<c>PopulationWild.cs</c>), however
    /// far it stands from it (the original's town hand is the nest, so a stray one walks back: #771); a homeless one its own place with the homeless
    /// radius and no nest.
    /// </summary>
    (Vector2 Centre, float Radius, TownData? Nest) WildHome(Saving.SavedPlatoon sp, Vector2 at)
    {
        if (sp.Wild == WildKind.Nest && sp.WildSite >= 0 && sp.WildSite < WildSites.Count && WildSites[sp.WildSite].Nest is { } nest)
            return (_wildCentres[sp.WildSite] ?? WildSites[sp.WildSite].Spots[0], NestRadius(nest), nest);

        return (at, _settings.HomelessHomeRadius, null);
    }

    /// <summary>
    /// Binds a save's nest squad to its nest (<see cref="NestOf"/>), as the nest's own squads are: its town hand is the nest, so
    /// it patrols round it (<c>FUN_1409f9100</c> takes a nest's type 85 hand as a town, #771) and its territory is the nest's.
    /// </summary>
    void BindNest(Squad? squad, TownData? nest, int site)
    {
        if (squad is null || nest is null) return;

        _nestSquads[squad.Id] = nest;
        _nestSites[squad.Id] = site;
    }

    #endregion

    #region The pools

    /// <summary>
    /// Every loaded town with roaming squads below its cap makes one (the town branch of 6.2's choice); none while
    /// <see cref="PopulationSettings.RoamingShare"/> is 0, the original's (towns never spawn over time).
    /// </summary>
    void FillPools(World world)
    {
        if (_settings.RoamingShare <= 0) return;

        bool playersListed = false;   // the player's characters, scanned once per look and only when a town gets as far as placing a squad
        foreach (var site in _data.Sites)
        {
            if (_states[site.Index].Status != SiteStatus.Loaded || site.Town.RoamingSquads.Count == 0) continue;
            int factionIndex = _data.FactionOfSite(site.Index);
            if (factionIndex < 0) continue;
            int cap = (int)MathF.Floor(_settings.RoamingShare * _data.FactionRecord(factionIndex).RoamingPopulation * _settings.PopulationMultiplier);
            int members = PoolMembers(world, site.Index);
            if (members >= cap) continue;

            var weights = PoolWeights(world, site, out float total);
            if (total <= 0) continue;

            int id = world.Platoons.NextId();
            ulong key = Rng.Mix(SeedSalts.RoamingPool ^ (ulong)id << 8 ^ (ulong)site.Index << 40);
            var chosen = PickPoolEntry(world, key, weights, total);
            var template = SquadTemplate.From(_data.Db.Find(chosen.Id)!);
            var plan = SquadFactory.Plan(_data.Db, template, _settings.SquadSizeMultiplier, world.Seed, key, States);
            if (plan.TotalMembers == 0 || members + plan.TotalMembers > cap) continue;
            var position = Place(site, world.Seed, key, world.Walkability);
            if (NearPlayer(world.Characters, ref playersListed, position)) continue;

            AddPoolPlatoon(world, site.Index, id, key, chosen.Id, template, factionIndex, plan.TotalMembers, position);
        }
    }

    /// <summary>
    /// The members of a town's roaming pool: the characters of the platoons it made that are still in it.
    /// </summary>
    int PoolMembers(World world, int siteIndex)
    {
        int members = 0;

        // a town's own saved squads and slave platoons are not its roaming pool, nor campaign squads; a dead one is out of the pool
        foreach (var p in world.Platoons.All)
            if (p.Origin == siteIndex && !p.Pinned && p.Campaign is null && !p.Dead && PoolOf(p) == 2) members += p.Size;
        return members;
    }

    /// <summary>
    /// Each roaming squad template of the town weighted by its <c>v0</c> less the pool's platoons of that template already out, the zero ones
    /// left out; <paramref name="total"/> is their sum.
    /// </summary>
    List<(RecordLink Entry, float Weight)> PoolWeights(World world, TownSite site, out float total)
    {
        var weights = new List<(RecordLink Entry, float Weight)>();
        total = 0;
        foreach (var entry in site.Town.RoamingSquads)
        {
            if (entry.V0 <= 0 || !SquadFactory.IsTemplate(_data.Db.Find(entry.Id))) continue;
            int existing = 0;
            foreach (var p in world.Platoons.All)
                if (p.Origin == site.Index && !p.Pinned && p.Campaign is null && !p.Dead && p.TemplateId == entry.Id) existing++;

            float w = MathF.Max(0, entry.V0 - existing);
            if (w <= 0) continue;
            weights.Add((entry, w));
            total += w;
        }

        return weights;
    }

    /// <summary>
    /// The weighted roll of the pool's next template, by the new platoon's <paramref name="key"/>; the last entry when the roll runs past them all.
    /// </summary>
    static RecordLink PickPoolEntry(World world, ulong key, List<(RecordLink Entry, float Weight)> weights, float total)
    {
        float pick = Rng.Float(Rng.Hash(world.Seed, key, RngPurpose.Spawn, SeedSalts.RoamingPick)) * total;
        var chosen = weights[^1].Entry;
        foreach (var (entry, w) in weights)
        {
            if ((pick -= w) < 0) { chosen = entry; break; }
        }

        return chosen;
    }

    /// <summary>
    /// Whether <paramref name="position"/> is too near a player character for a new squad; the player's characters are listed into
    /// <see cref="_playerPositions"/> on the first call of a look (<paramref name="playersListed"/>).
    /// </summary>
    bool NearPlayer(CharacterTable table, ref bool playersListed, Vector2 position)
    {
        // Not on top of the player (6.3: within 35.4 of the view point).
        if (!playersListed)
        {
            playersListed = true;
            _playerPositions.Clear();
            for (int i = 0; i < table.Previous.Length; i++)
            {
                if (table.Previous[i].Alive && table.Cold(i) is { IsPlayer: true })
                    _playerPositions.Add(new Vector2(table.Previous[i].Position.X, table.Previous[i].Position.Z));
            }
        }

        bool crowded = false;
        foreach (var at in _playerPositions)
            if (Vector2.Distance(at, position) < 36) { crowded = true; break; }
        return crowded;
    }

    /// <summary>
    /// Makes the pool's new platoon of <paramref name="templateId"/> at <paramref name="position"/>, in the template's faction (else the
    /// town's), with its AI package and job, picks its next move and activates it.
    /// </summary>
    void AddPoolPlatoon(World world, int siteIndex, int id, ulong key, string templateId, SquadTemplate template, int factionIndex, int size,
        Vector2 position)
    {
        int squadFaction = template.Faction is { } tf && _data.FactionIndex(tf) is var ti and >= 0 ? ti : factionIndex;
        var (package, job) = PlatoonJobs.For(_data.Ai, template, _data.FactionId(squadFaction));
        var platoon = new Platoon
        {
            Id = id,
            Origin = siteIndex,
            TemplateId = templateId,
            Faction = squadFaction,
            Key = key,
            Size = size,
            Position = position,
            Package = package?.Id,
            Job = job,
        };
        world.Platoons.Add(platoon);
        ChooseNext(world, platoon);
        Activate(world, platoon);
    }

    #endregion

    #region Code-mod spawns

    /// <summary>
    /// Placement tries of a code mod's platoon (<see cref="SpawnPlatoon"/>; engine choice, as a campaign squad's 8).
    /// </summary>
    const int ModPlaceTries = 8;

    /// <summary>
    /// A code mod's spawn (engine API, not in the original): an unloaded platoon of the squad template <paramref name="templateId"/> for
    /// <paramref name="faction"/>, homed at the site <paramref name="homeSite"/>, at a walkable point between <paramref name="minRadius"/> and
    /// <paramref name="maxRadius"/> of <paramref name="around"/> (<see cref="ModSpot"/>; never outside that ring). Its package and job come from the
    /// template (<see cref="PlatoonJobs.For"/>), so a trader template walks as a trader; it loads like any roaming platoon near the player (its squad
    /// id is then <see cref="Platoon.SquadId"/>), is kept off screen whatever the keep switches say and is saved also before it first loads
    /// (<see cref="Platoon.ModSpawned"/>). Its purse starts at <paramref name="money"/>. With <paramref name="maxMembers"/> above 0 it has at
    /// most that many members, then and whenever its squad is made again (<see cref="Platoon.MemberCap"/>, <see cref="SquadPlan.Capped"/>).
    /// Returns the platoon id, or -1, adding nothing, for an unknown template, faction or site, a point or radius that is not finite, a template
    /// that plans no one, or a ring with no walkable point found. Serial phases only.
    /// </summary>
    public int SpawnPlatoon(World world, int faction, string templateId, int homeSite, Vector2 around, float minRadius, float maxRadius,
        long money = 0, int maxMembers = 0) =>
        SpawnPlatoon(world, faction, templateId, homeSite, around, minRadius, maxRadius,
            money == 0 && maxMembers == 0 ? SpawnOptions.Default : new SpawnOptions { Money = money, MaxMembers = maxMembers });

    /// <summary>
    /// The signature before <c>maxMembers</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public int SpawnPlatoon(
        World world, int faction, string templateId, int homeSite, Vector2 around, float minRadius, float maxRadius, long money) =>
        SpawnPlatoon(world, faction, templateId, homeSite, around, minRadius, maxRadius, money, 0);

    /// <summary>
    /// As <see cref="SpawnPlatoon(World, int, string, int, Vector2, float, float, long, int)"/> with unified <see cref="SpawnOptions"/>:
    /// starting <see cref="SpawnOptions.Money"/>, <see cref="SpawnOptions.MaxMembers"/>, and look overrides
    /// (<see cref="SpawnOptions.Female"/>, <see cref="SpawnOptions.AllowedRaces"/>, <see cref="SpawnOptions.RaceOverrides"/>), persisted on the
    /// platoon across save/load and applied whenever its squad is realized or regenerated. Serial phases only.
    /// </summary>
    public int SpawnPlatoon(World world, int faction, string templateId, int homeSite, Vector2 around, float minRadius, float maxRadius,
        SpawnOptions options)
    {
        if (faction < 0 || faction >= _data.Factions.Count || homeSite < 0 || homeSite >= _data.Sites.Count) return -1;
        if (!float.IsFinite(around.X) || !float.IsFinite(around.Y) || !float.IsFinite(minRadius) || !float.IsFinite(maxRadius)) return -1;
        if (_data.Db.Find(templateId) is not { Type: FcsRecordType.SquadTemplate } record) return -1;

        var effective = options ?? SpawnOptions.Default;
        int maxMembers = Math.Max(0, effective.MaxMembers);
        var template = SquadTemplate.From(record);
        int id = world.Platoons.PeekId;   // taken only once the spawn succeeds, so a refusal leaves the world as it was
        ulong key = Rng.Mix(SeedSalts.ModPlatoon ^ (ulong)id << 8 ^ (ulong)faction << 40);
        var plan = SquadFactory.Plan(_data.Db, template, _settings.SquadSizeMultiplier, world.Seed, key, States).Capped(maxMembers);
        if (plan.TotalMembers == 0 || ModSpot(world, key, around, minRadius, maxRadius) is not { } spot) return -1;

        var (package, job) = PlatoonJobs.For(_data.Ai, template, _data.FactionId(faction));
        world.Platoons.NextId();
        world.Platoons.Add(new Platoon
        {
            Id = id,
            Origin = homeSite,
            TemplateId = template.Id,
            Faction = faction,
            Key = key,
            Size = plan.TotalMembers,
            Position = spot,
            Package = package?.Id,
            Job = job,
            Money = Math.Max(0, effective.Money),
            ModSpawned = true,
            MemberCap = maxMembers,
            SpawnOverrides = effective.NormalizeLookOverrides(),
        });
        return id;
    }

    /// <summary>
    /// A code mod's player character (engine API, not in the original): one fresh character of the CHARACTER or ANIMAL_CHARACTER record
    /// <paramref name="recordId"/>, made as a new game makes the player's (a look rolled for the player's faction, body, starting items, name),
    /// stands idle on the ground at <paramref name="at"/> as a member of the player squad <paramref name="squadId"/>, leading it when it has no
    /// leader. A unique character is claimed as any spawn claims it. Only a player squad: it is saved as live characters, where an NPC squad
    /// from a save keeps only the save's members (<see cref="SpawnPlatoon"/> adds NPCs). Returns its id, or none, adding nothing, for a squad
    /// that is not a living player squad, a record of another type, a point that is not finite or not walkable, a unique already claimed, or a
    /// squad at <c>max squad size</c> or player faction at <c>max faction size</c> (the recruit's caps), and during the parallel phase, before a unique
    /// is claimed. Serial phases only.
    /// </summary>
    public CharacterId SpawnIntoPlayerSquad(World world, int squadId, string recordId, Vector2 at) =>
        SpawnIntoPlayerSquad(world, squadId, recordId, at, age: 1);

    /// <summary>
    /// <see cref="SpawnIntoPlayerSquad(World, int, string, Vector2)"/> at an age (engine API, not in the original): an ANIMAL_CHARACTER is made
    /// at <paramref name="age"/> (<see cref="CharacterCold.Age"/>: its stats multiplier, and its size by the record's <c>scale min</c> and
    /// <c>scale max</c>), as a squad template's animal is made at its rolled age (docs/game/animals.md "Ageing": below 0.4 a pup, 1 the adult
    /// that call makes, above 1.1 an elder, which grows no more). A CHARACTER ignores the age. None, adding nothing, also for an age that is not
    /// finite or below 0 (as <see cref="Bodies.BodySystem.SetAnimalAge"/> refuses one). Serial phases only.
    /// </summary>
    public CharacterId SpawnIntoPlayerSquad(World world, int squadId, string recordId, Vector2 at, float age) =>
        SpawnIntoPlayerSquad(world, squadId, recordId, at, new SpawnOptions(age));

    /// <summary>
    /// <see cref="SpawnIntoPlayerSquad(World, int, string, Vector2, float)"/> with <see cref="SpawnOptions"/> (engine API): its age, and with
    /// <see cref="SpawnOptions.IgnoreCaps"/> no <c>max squad size</c> or <c>max faction size</c> test, as the original's birth through
    /// <c>createRandomCharacter</c> checks no cap (a birth, a summon, a clone). Serial phases only.
    /// </summary>
    public CharacterId SpawnIntoPlayerSquad(World world, int squadId, string recordId, Vector2 at, SpawnOptions options)
    {
        if (world.Characters.Phase == TablePhase.Parallel) return CharacterId.None;
        if (world.Squads.Find(squadId) is not { } squad || !SquadManagement.IsPlayerSquad(world, squad)) return CharacterId.None;

        return SpawnModMember(world, squad, squad.Faction, recordId, at, options ?? SpawnOptions.Default, player: true);
    }

    /// <summary>
    /// The Lua factory adds one member to the supplied loaded squad, or lets the faction choose one (Faction::choosePlatoon).
    /// </summary>
    internal CharacterId SpawnScriptMember(World world, Scripting.ScriptSpawnCharacter spawn)
    {
        var options = new SpawnOptions(spawn.Age, IgnoreCaps: true);
        var at = new Vector2(spawn.Position.X, spawn.Position.Z);
        if (spawn.SquadId is { } id && world.Squads.Find(id)?.Faction != spawn.Faction) return CharacterId.None;

        if (world.Players.IsHuman(spawn.Faction))
        {
            if (spawn.SquadId is { } playerSquad) return SpawnIntoPlayerSquad(world, playerSquad, spawn.Record, at, options);
            if (spawn.Faction != world.Player.Faction || !world.Player.Exists || world.Player.Seat.Faction.Dissolved) return CharacterId.None;

            var current = world.Squads.Find(world.Player.Squad);
            int limit = SquadManagement.SquadSizeCap(world, _data.Bodies.MaxSquadSize);
            if (current is not null && (current.Faction != world.Player.Faction || !SquadManagement.IsPlayerSquad(world, current)
                || current.Members.Count >= limit)) current = null;

            return SpawnModMember(world, current, spawn.Faction, spawn.Record, at, options, player: true);
        }

        if ((uint)spawn.Faction >= (uint)_data.Factions.Count) return CharacterId.None;

        var squad = spawn.SquadId is { } owner
            ? world.Squads.Find(owner)
            : world.Squads.All.LastOrDefault(s => !s.Dead && s.Faction == spawn.Faction);
        if (squad is not null && !CanAddMember(world, squad)) return CharacterId.None;

        return SpawnModMember(world, squad, spawn.Faction, spawn.Record, at, options, player: false);
    }

    /// <summary>
    /// A save's platoon must have all its retained members in the loaded squad before adopting the current roster.
    /// </summary>
    static bool CanAddMember(World world, Squad squad)
    {
        if (squad.Dead) return false;
        if (world.Platoons.Find(squad.PlatoonId) is not { Saved: { } saved, Stored: null }) return true;

        foreach (var member in saved.Members)
        {
            if (member.Gone) continue;
            if (!squad.Members.Contains(member.Live) || !world.Characters.TryResolveNext(member.Live, out _)) return false;
        }

        return true;
    }

    /// <summary>
    /// Makes a member after validating all arguments. Only the ownerless factory path may create a squad.
    /// </summary>
    CharacterId SpawnModMember(World world, Squad? squad, int faction, string recordId, Vector2 at, SpawnOptions options, bool player)
    {
        if (!float.IsFinite(at.X) || !float.IsFinite(at.Y) || !world.Walkability.IsWalkable(at.X, at.Y)) return CharacterId.None;
        if (!float.IsFinite(options.Age) || options.Age < 0) return CharacterId.None;
        if (_data.Db.Find(recordId) is not { Type: FcsRecordType.Character or FcsRecordType.AnimalCharacter } record) return CharacterId.None;
        if (!options.IgnoreCaps && (squad is null || PlayerSquadFull(world, squad))) return CharacterId.None;
        if (UniqueCharacters.IsUnique(record) && !world.Uniques.TryClaim(recordId)) return CharacterId.None;

        using var setup = world.BeginCharacterSetup();
        squad ??= player ? NewPlayerSpawnSquad(world, at, world.Player.Seat) : NewNpcSpawnSquad(world, faction, at);
        var built = ModMember(world, squad, record, at, options, player);
        var site = !player && (uint)squad.Town < (uint)_data.Sites.Count ? _data.Sites[squad.Town] : null;
        if (!player) AdoptSaved(world, squad);

        var id = SpawnMember(world, built, squad, built.Members[0], !squad.Leader.IsNone, player, idle: false, yaw: 0, site);
        squad.Members.Add(id);
        if (squad.Leader.IsNone) squad.Leader = id;
        NotifyCharacterSpawned(world, id, squad, player ? CharacterSpawnKind.Player : CharacterSpawnKind.Platoon, isRespawn: false);

        setup.Complete();
        return id;
    }

    /// <summary>
    /// A faction without a loaded squad gets a blank one. SaveCapture.WriteStraySquads keeps it as a homeless platoon.
    /// </summary>
    Squad NewNpcSpawnSquad(World world, int faction, Vector2 at)
    {
        var position = new Vector3(at.X, world.Walkability.GroundHeight(at.X, at.Y), at.Y);
        return SquadManagement.NewSquad(world, faction, _data.Db, position, _data.FactionRecord(faction).Name, []);
    }

    /// <summary>
    /// A code mod's recruit (engine API, not in the original): the living character <paramref name="character"/>, not the player's, leaves its
    /// squad and joins the player squad <paramref name="squadId"/> as a player character, as a recruit joins (<c>DialogueSystem.Join</c>: the
    /// player's faction, orders and class, no AI, jobs or uniform marks, written as a new member at the next save), leading it when it has no
    /// leader. False, changing nothing, for a squad that is not a living player squad, a character that is not alive, is the player's already or
    /// is held in a cage or on a pole, a squad at <c>max squad size</c> or a faction at <c>max faction size</c> (as
    /// <see cref="SpawnIntoPlayerSquad(World, int, string, Vector2)"/>), and during the parallel phase. Serial phases only.
    /// </summary>
    public bool JoinPlayerSquad(World world, CharacterId character, int squadId)
    {
        if (world.Characters.Phase == TablePhase.Parallel) return false;
        if (world.Squads.Find(squadId) is not { } squad || !SquadManagement.IsPlayerSquad(world, squad)) return false;

        var table = world.Characters;
        if (!table.TryResolveNext(character, out int slot) || table.Cold(slot) is not { IsPlayer: false, DiedTick: < 0, IsImprisoned: false })
            return false;
        if (PlayerSquadFull(world, squad)) return false;

        Dialogue.DialogueSystem.Join(world, _data, slot, squad, world.Players.Of(squad.Faction)?.Index ?? world.Player.Faction);
        return true;
    }

    /// <summary>
    /// A code mod's defector (engine API, not in the original): <see cref="Defection.Defect"/> with this population's data.
    /// </summary>
    public bool Defect(World world, CharacterId character, int faction, int squadId = -1) =>
        Defection.Defect(world, _data, character, faction, squadId);

    /// <summary>
    /// A code mod moves a whole loaded squad to another faction (engine API, not in the original): <see cref="Defection.DefectSquad"/> with this
    /// population's data.
    /// </summary>
    public bool DefectSquad(World world, int squadId, int faction) => Defection.DefectSquad(world, _data, squadId, faction);

    /// <summary>
    /// A code mod moves an unloaded NPC platoon to another NPC faction (engine API, not in the original): <see cref="Defection.DefectPlatoon"/>
    /// with this population's data.
    /// </summary>
    public bool DefectPlatoon(World world, int platoon, int faction) => Defection.DefectPlatoon(world, _data, platoon, faction);

    /// <summary>
    /// Splits the selected living, non-withheld members (by index into <see cref="StoredSquad.Members"/> or
    /// <see cref="Saving.SavedPlatoon.Members"/>) out of unloaded NPC platoon <paramref name="platoon"/> into a new independent unloaded platoon at
    /// the same town and position (engine API, docs/modding.md "Town overrides"): the original keeps its home building, shop and remaining members;
    /// the split platoon starts without a home or shop and does not regenerate. Both platoons must keep at least one living non-withheld member.
    /// Returns the new platoon's id, or -1, changing nothing, during the parallel phase or on any invalid platoon or index selection. Serial phases
    /// only.
    /// </summary>
    public int SplitUnloadedPlatoon(World world, int platoon, IReadOnlyCollection<int> memberIndices)
    {
        if (world.Characters.Phase == TablePhase.Parallel || memberIndices is null || memberIndices.Count == 0) return -1;
        if (world.Platoons.Find(platoon) is not { State: PlatoonState.Unloaded, Campaign: null, Dead: false } p) return -1;
        if (p.Origin < 0 || p.Wild || p.Captive || p.Faction >= 0 && _data.IsPlayerFaction(world, p.Faction)) return -1;

        if (p.Stored is { } stored) return SplitStoredPlatoon(world, p, stored, memberIndices);
        if (p.Saved is { } saved) return SplitSavedPlatoon(world, p, saved, memberIndices);
        return -1;
    }

    /// <summary>
    /// Splits selected members of an unloaded <see cref="StoredSquad"/> into a new independent unloaded platoon.
    /// </summary>
    int SplitStoredPlatoon(World world, Platoon p, StoredSquad stored, IReadOnlyCollection<int> indices)
    {
        var chosen = new SortedSet<int>();
        foreach (int idx in indices)
        {
            if ((uint)idx >= (uint)stored.Members.Count || stored.Members[idx].WithheldBy is not null) return -1;
            chosen.Add(idx);
        }

        int present = stored.Members.Count(m => m.WithheldBy is null);
        if (chosen.Count == 0 || chosen.Count >= present) return -1;

        var newStored = new StoredSquad
        {
            Name = stored.Name,
            Pinned = stored.Pinned,
            Package = stored.Package,
            Ai = WithoutContract(stored.Ai),
            Anchor = stored.Anchor,
            StoredTick = stored.StoredTick,
            StoredHours = stored.StoredHours,
        };
        var kept = new List<StoredMember>(stored.Members.Count - chosen.Count);
        bool hasUnique = false;
        for (int i = 0; i < stored.Members.Count; i++)
        {
            var m = stored.Members[i];
            if (chosen.Contains(i))
            {
                newStored.Members.Add(m);
                if (!m.Cold.FormerUnique && UniqueCharacters.IsUnique(_data.Db.Find(m.Cold.RecordId))) hasUnique = true;
            }
            else kept.Add(m);
        }

        stored.Members.Clear();
        stored.Members.AddRange(kept);
        EnsureStoredLeader(stored.Members);
        EnsureStoredLeader(newStored.Members);
        p.Size = stored.Members.Count;

        return AddSplitPlatoon(world, p, newStored, hasUnique);
    }

    /// <summary>
    /// Materializes selected living members of an unloaded <see cref="Saving.SavedPlatoon"/> into a new independent unloaded stored platoon and
    /// marks them gone on the source saved platoon.
    /// </summary>
    int SplitSavedPlatoon(World world, Platoon p, Saving.SavedPlatoon saved, IReadOnlyCollection<int> indices)
    {
        if (world.Saved is not { } context) return -1;

        var chosen = new SortedSet<int>();
        foreach (int idx in indices)
        {
            if ((uint)idx >= (uint)saved.Members.Count) return -1;
            var m = saved.Members[idx];
            if (m.Gone || m.IsDead || m.WithheldBy is not null || !Saving.SavedCharacters.CanMaterializeStored(m, _data.Db)) return -1;
            chosen.Add(idx);
        }

        int present = saved.Members.Count(m => !m.Gone && !m.IsDead && m.WithheldBy is null);
        if (chosen.Count == 0 || chosen.Count >= present) return -1;

        var moved = new List<StoredMember>(chosen.Count);
        bool hasUnique = false;
        foreach (int idx in chosen)
        {
            var m = saved.Members[idx];
            var sm = Saving.SavedCharacters.MaterializeStored(world, saved, m, p.Faction, _data, _assembly, context);
            if (sm is null) return -1;
            moved.Add(sm);
            if (!sm.Cold.FormerUnique && UniqueCharacters.IsUnique(_data.Db.Find(sm.Cold.RecordId))) hasUnique = true;
        }

        foreach (var sm in moved) sm.Cold.Save = null;
        foreach (int idx in chosen)
        {
            var m = saved.Members[idx];
            m.Gone = true;
            m.Cold = null;
            m.Live = CharacterId.None;
        }

        saved.Pruned = true;
        p.Size = saved.Members.Count(m => !m.Gone && !m.IsDead);

        var newStored = new StoredSquad
        {
            Name = _data.Db.Find(p.TemplateId)?.Name ?? saved.Name,
            Pinned = saved.Pinned,
            Package = p.Package,
            Ai = WithoutContract(saved.Ai),
            Anchor = saved.Anchor,
            StoredTick = world.ClockTick,
            StoredHours = world.GameHours,
        };
        newStored.Members.AddRange(moved);
        EnsureStoredLeader(newStored.Members);

        return AddSplitPlatoon(world, p, newStored, hasUnique);
    }

    /// <summary>
    /// Drops any hired contract from a split platoon's saved AI so it does not duplicate the source platoon's employer link.
    /// </summary>
    static Saving.AiSave? WithoutContract(Saving.AiSave? ai) =>
        ai?.Replacement is { } replacement ? new Saving.AiSave(null, 0, replacement) : null;

    /// <summary>
    /// Ensures at least one non-withheld member in <paramref name="members"/> carries the leader flag (first non-animal, else first present).
    /// </summary>
    static void EnsureStoredLeader(List<StoredMember> members)
    {
        if (members.Any(m => m.Leader && m.WithheldBy is null)) return;

        int pick = members.FindIndex(m => m.WithheldBy is null && !SquadRegistry.IsAnimal(m.Cold));
        if (pick < 0) pick = members.FindIndex(m => m.WithheldBy is null);
        if (pick >= 0) members[pick] = members[pick] with { Leader = true };
    }

    /// <summary>
    /// Registers a newly split unloaded platoon with its own <see cref="StoredSquad"/>, without home, shop, regeneration or parent link.
    /// </summary>
    int AddSplitPlatoon(World world, Platoon p, StoredSquad newStored, bool hasUnique)
    {
        string? baseTown = p.BaseTown ?? ((uint)p.Origin < (uint)_data.Sites.Count ? TownIdOf(_data.Sites[p.Origin]) : null);
        var np = new Platoon
        {
            Id = world.Platoons.NextId(),
            Origin = p.Origin,
            TemplateId = p.TemplateId,
            Faction = p.Faction,
            Key = 0,
            Size = newStored.Members.Count,
            Position = p.Position,
            Package = p.Package,
            Job = p.Job,
            State = PlatoonState.Unloaded,
            Persistent = PersistentPlatoon(p) || hasUnique,
            CanRegenerate = false,
            ModSplit = true,
            BaseTown = baseTown,
            Superseded = p.Superseded,
            Guest = p.Guest,
            Stored = newStored,
        };
        world.Platoons.Add(np);
        return np.Id;
    }

    /// <summary>
    /// Whether a player squad takes no more members: it holds <c>max squad size</c>, or the player faction has <c>max faction size</c> living
    /// characters (the recruit's caps, docs/game/dialogue.md "Recruiting"); a squad a code mod keeps out of that count
    /// (<see cref="Squad.Uncounted"/>) has only the squad cap.
    /// </summary>
    bool PlayerSquadFull(World world, Squad squad)
    {
        var limits = _data.Bodies;
        if (squad.Members.Count >= SquadManagement.SquadSizeCap(world, limits.MaxSquadSize)) return true;

        var faction = world.Players.Of(squad.Faction) ?? world.Players.Factions[0];
        return !squad.Uncounted && SquadManagement.CappedHeads(world, faction) >= SquadManagement.HeadCap(world, faction, limits.MaxFactionSize);
    }

    /// <summary>
    /// The built one-member squad <see cref="SpawnIntoPlayerSquad(World, int, string, Vector2, float)"/> makes its character from: the squad's
    /// own template (a stand-in of its id and name when the data has none), a look rolled for its faction, the new character's slot as its
    /// member index, so its name roll is its own, and the requested age for an animal.
    /// </summary>
    BuiltSquad ModMember(World world, Squad squad, Meitou.Data.GameRecord record, Vector2 at, SpawnOptions options, bool player)
    {
        var next = world.Characters.PeekNextId();
        bool animal = record.Type == FcsRecordType.AnimalCharacter;
        var role = squad.Leader.IsNone ? SquadRole.Leader : SquadRole.Squad1;
        ulong key = Rng.Mix(SeedSalts.ModMember ^ Rng.Key(next));
        int lookSeed = (int)(Rng.Hash(world.Seed, key, RngPurpose.Spawn, SeedSalts.PlayerLook) & 0x7FFFFFFF);
        var customizers = CustomizersOf(world);
        var look = CreateLook(record.StringId, _data.FactionRecord(squad.Faction).Id, squad.Faction, lookSeed,
            player ? null : squad.TemplateId, player ? -1 : squad.Town, player, animal, options, customizers, world.Tick, out var resolved);
        float age = animal ? (resolved?.Age ?? options.Age) : 1;
        var member = new MemberPlan(record.StringId, role, next.Slot, default, animal, age);
        var plan = new SquadPlan(TemplateOf(squad), [member], [], []);
        return new BuiltSquad(plan, at, squad.Faction, [new BuiltMember(member, look)], Grounded: true);
    }

    /// <summary>
    /// A code mod takes over a platoon's off-screen movement, or gives it back (engine API, <see cref="Platoon.Held"/>): held, it gets no trip
    /// orders and its stand-in stays where it is until <see cref="SendPlatoon(World, int, Vector2?)"/> moves it. Loaded, its members run their
    /// package's full minds as any platoon's: the mod steers them with orders (<c>World.GiveOrder</c>), a chooser goal or a package change. This
    /// unnamed hold is not saved; <see cref="HoldPlatoon(World, int, string, bool)"/> takes one in the mod's name. False for an unknown platoon, a
    /// town's own, a campaign's, or one a mod holds in its name. Serial phases only.
    /// </summary>
    public static bool HoldPlatoon(World world, int platoon, bool held)
    {
        if (world.Platoons.Find(platoon) is not { Pinned: false, Campaign: null, HoldOwner: null } p) return false;

        if (held) p.Held = true;
        else Release(p);
        return true;
    }

    /// <summary>
    /// A code mod takes a hold in its own name, or releases it (engine API, <see cref="Platoon.HoldOwner"/>): as
    /// <see cref="HoldPlatoon(World, int, bool)"/>, but only mod <paramref name="mod"/> (its manifest id) sends or releases the platoon, and the hold
    /// is saved with its goal whenever the platoon is (a mod's spawn, a campaign's, a squad once made; a town's roaming stand-in never made is not
    /// saved, and its town makes a new one); a load without that mod running releases it (<see cref="DropUnownedHolds"/>). False for an empty mod
    /// id, an unknown platoon, a town's own or a campaign's, a hold another mod has (named or not), and a release of a hold that is not the mod's.
    /// Serial phases only.
    /// </summary>
    public static bool HoldPlatoon(World world, int platoon, string mod, bool held)
    {
        if (string.IsNullOrEmpty(mod)) return false;
        if (world.Platoons.Find(platoon) is not { Pinned: false, Campaign: null } p) return false;
        if (held ? p.Held && p.HoldOwner != mod : p.HoldOwner != mod) return false;

        if (!held)
        {
            Release(p);
            return true;
        }

        p.Held = true;
        p.HoldOwner = mod;
        return true;
    }

    /// <summary>
    /// Sends a held platoon's stand-in toward a point off screen, or stops it (null) (engine API, <see cref="Platoon.ModGoal"/>): it travels as a
    /// roaming stand-in does (by the roads, at the engine's travel speed), stops within <see cref="PopulationSettings.RoamArrivalRadius"/> of the
    /// point, where the platoon observers hear it arrived (<see cref="PlatoonEvent.Arrived"/>), and waits to be made at a loaded zone like any
    /// stand-in; once loaded, its members run their package. False for a platoon not held (<see cref="HoldPlatoon(World, int, bool)"/>), one a mod
    /// holds in its name, or a point that is not finite. Serial phases only.
    /// </summary>
    public static bool SendPlatoon(World world, int platoon, Vector2? point) =>
        world.Platoons.Find(platoon) is { Held: true, HoldOwner: null } p && Goal(p, point);

    /// <summary>
    /// Sends a platoon mod <paramref name="mod"/> holds in its name toward a point, or stops it (<see cref="SendPlatoon(World, int, Vector2?)"/>);
    /// false for a platoon that mod does not hold. Serial phases only.
    /// </summary>
    public static bool SendPlatoon(World world, int platoon, string mod, Vector2? point) =>
        !string.IsNullOrEmpty(mod) && world.Platoons.Find(platoon) is { Held: true } p && p.HoldOwner == mod && Goal(p, point);

    /// <summary>
    /// Sends a held platoon's stand-in toward a character off screen (<see cref="SendPlatoon(World, int, Vector2?)"/>): toward its last position
    /// while it is alive, then it stops where it is. False for a platoon not held, one a mod holds in its name, or a character not alive. Serial
    /// phases only.
    /// </summary>
    public static bool SendPlatoon(World world, int platoon, CharacterId follow) =>
        world.Platoons.Find(platoon) is { Held: true, HoldOwner: null } p && Follow(world, p, follow);

    /// <summary>
    /// Sends a platoon mod <paramref name="mod"/> holds in its name toward a character (<see cref="SendPlatoon(World, int, CharacterId)"/>); a
    /// character with a lasting id (<c>World.LastingIds</c>) is followed again after a load. False for a platoon that mod does not hold or a
    /// character not alive. Serial phases only.
    /// </summary>
    public static bool SendPlatoon(World world, int platoon, string mod, CharacterId follow) =>
        !string.IsNullOrEmpty(mod) && world.Platoons.Find(platoon) is { Held: true } p && p.HoldOwner == mod && Follow(world, p, follow);

    /// <summary>
    /// A code mod's despawn (engine API, not in the original): the platoon leaves the world for good as one the game does not keep leaves it (its
    /// characters, made or not, and its stand-in; its unique characters free again; a save's platoon left out of the next save), and the platoon
    /// observers hear <see cref="PlatoonGone.ByMod"/>. A loaded platoon's characters vanish where they stand. False, changing nothing, for an
    /// unknown platoon, a town's own, the player's, one whose characters are being made, during the parallel phase, and while the off-screen fights
    /// are settled (a death observer told of a fight's dead). Serial phases only.
    /// </summary>
    public bool DespawnPlatoon(World world, int platoon)
    {
        if (_fighting || world.Characters.Phase == TablePhase.Parallel) return false;
        if (world.Platoons.Find(platoon) is not { Pinned: false, State: not PlatoonState.Activating } p) return false;
        if (p.Faction >= 0 && _data.IsPlayerFaction(world, p.Faction)) return false;

        Despawn(world, p, why: PlatoonGone.ByMod);
        return true;
    }

    /// <summary>
    /// Releases the holds taken in the name of a mod that is not running (<paramref name="running"/> says which are), as a load without that mod
    /// does (between ticks, before the first): the population moves those platoons again. Returns how many were released.
    /// </summary>
    public static int DropUnownedHolds(World world, Func<string, bool> running)
    {
        int dropped = 0;
        foreach (var p in world.Platoons.All)
        {
            if (p.HoldOwner is not { } owner || running(owner)) continue;

            Release(p);
            dropped++;
        }

        return dropped;
    }

    /// <summary>
    /// Ends a platoon's hold: the population's travel takes over again.
    /// </summary>
    static void Release(Platoon p)
    {
        p.Held = false;
        p.HoldOwner = null;
        p.ModGoal = null;
        p.ModFollow = CharacterId.None;
        p.ModFollowLasting = LastingId.None;
        p.ModArrived = false;
    }

    /// <summary>
    /// Sets a held platoon's goal point (null: it stops), a new sending; false for a point that is not finite.
    /// </summary>
    static bool Goal(Platoon p, Vector2? point)
    {
        if (point is { } at && !(float.IsFinite(at.X) && float.IsFinite(at.Y))) return false;

        p.ModGoal = point;
        p.ModFollow = CharacterId.None;
        p.ModFollowLasting = LastingId.None;
        p.ModArrived = false;
        return true;
    }

    /// <summary>
    /// Sets the character a held platoon follows, with its lasting id when it has one, a new sending; false for a character not alive.
    /// </summary>
    static bool Follow(World world, Platoon p, CharacterId follow)
    {
        if (!world.Characters.IsAlive(follow) || !world.Characters.TryResolveNext(follow, out int slot)) return false;

        p.ModGoal = null;
        p.ModFollow = follow;
        p.ModFollowLasting = world.Characters.Cold(slot)?.LastingId ?? LastingId.None;
        p.ModArrived = false;
        return true;
    }

    /// <summary>
    /// A held platoon's serial look each roaming step: a named hold's followed character found again by its lasting id while the id it had is gone
    /// (after a load, or once it left the world and came back), then its arrival at its goal told once (<see cref="PlatoonEvent.Arrived"/>; off
    /// screen only).
    /// </summary>
    void StepModHold(World world, Platoon p)
    {
        if (!p.ModFollowLasting.IsNone && !world.Characters.IsAlive(p.ModFollow))
        {
            var found = world.LastingIds.Find(p.ModFollowLasting);
            if (world.Characters.IsAlive(found)) p.ModFollow = found;
        }

        if (p.ModArrived || p.State != PlatoonState.Unloaded || ModGoalOf(world, p) is not { } goal) return;
        if (Vector2.Distance(p.Position, goal) > _settings.RoamArrivalRadius) return;

        p.ModArrived = true;
        world.Platoons.Note(p, PlatoonEvent.Arrived);
    }

    /// <summary>
    /// A followed character's goal is worked out again only once it is this far from the last one, so the road route is not found every step.
    /// </summary>
    const float ModFollowSlack = 200;

    /// <summary>
    /// A held platoon's off-screen step (any thread; only this platoon changes): on toward its mod's goal (<see cref="SendPlatoon(World, int,
    /// Vector2?)"/>) until it arrives or waits to be made.
    /// </summary>
    void ModTravel(World world, Platoon p, float dt)
    {
        if (ModGoalOf(world, p) is not { } goal || WaitsToLoad(p.Position)) return;

        float d = Vector2.Distance(p.Position, goal);
        if (d <= _settings.RoamArrivalRadius) return;

        Travel(p, goal, StandInSpeed(p, d) * dt);
    }

    /// <summary>
    /// Where a held platoon heads: its point, or its followed character's last position (kept within <see cref="ModFollowSlack"/> of the route's
    /// goal); null for none, or a followed character no longer alive.
    /// </summary>
    static Vector2? ModGoalOf(World world, Platoon p)
    {
        if (p.ModFollow.IsNone) return p.ModGoal;
        if (!world.Characters.IsAlive(p.ModFollow)) return null;

        var at3 = world.Characters.Previous[p.ModFollow.Slot].Position;
        var at = new Vector2(at3.X, at3.Z);
        return p.RouteGoal is { } last && Vector2.Distance(last, at) < ModFollowSlack ? last : at;
    }

    /// <summary>
    /// A walkable point in the ring round <paramref name="around"/> (<see cref="SpawnPlatoon"/>; radii below 0 count as 0, a smaller outer one as the
    /// inner one): uniform angle and distance, tried <see cref="ModPlaceTries"/> times. Null when none is walkable (engine choice: the centre is no
    /// fallback, as it lies outside a ring with an inner radius).
    /// </summary>
    static Vector2? ModSpot(World world, ulong key, Vector2 around, float minRadius, float maxRadius)
    {
        float inner = Math.Max(0, Math.Min(minRadius, maxRadius));
        float outer = Math.Max(inner, maxRadius);
        for (int k = 0; k < ModPlaceTries; k++)
        {
            ulong angleKey = Rng.Hash(world.Seed, key, RngPurpose.Spawn, SeedSalts.ModPlatoonPlace + (ulong)(2 * k));
            ulong distanceKey = Rng.Hash(world.Seed, key, RngPurpose.Spawn, SeedSalts.ModPlatoonPlace + (ulong)(2 * k + 1));
            float angle = Rng.Float(angleKey) * MathF.Tau;
            float distance = inner + Rng.Float(distanceKey) * (outer - inner);
            var spot = around + distance * new Vector2(StrictMathF.Cos(angle), StrictMathF.Sin(angle));
            if (world.Walkability.IsWalkable(spot.X, spot.Y)) return spot;
        }

        return null;
    }

    #endregion
}
