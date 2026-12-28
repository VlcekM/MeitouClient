using System.Numerics;
using Meitou.Data;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Construction;

/// <summary>
/// Dedicated-server infrastructure maintenance (docs/simulation.md "Infrastructure maintenance"):
/// <list type="bullet">
/// <item>Broken NPC town gates repair automatically after <see cref="ServerScaling.NpcGateRepairHours"/> game hours.</item>
/// <item>Destroyed or damaged NPC doors repair overnight when <see cref="ServerScaling.NpcDoorRepair"/> is enabled.</item>
/// <item>Damaged NPC buildings gradually repair while out of combat over <see cref="ServerScaling.NpcBuildingRepairHours"/> game hours.</item>
/// <item>Broken NPC turret sites repair after <see cref="ServerScaling.NpcTurretRepairHours"/> game hours (default 48).</item>
/// <item>Abandoned player-owned city houses are reclaimed after <see cref="ServerScaling.AbandonedHouseReclaimDays"/> real days of clan inactivity.</item>
/// <item>Empty player outposts with no meaningful structures remaining are removed when <see cref="ServerScaling.RemoveEmptyOutposts"/> is enabled.</item>
/// </list>
/// Partially built player structures are never repaired or removed here.
/// </summary>
sealed class InfrastructureMaintenance
{
    #region Constants and state

    /// <summary>
    /// Game hour at which destroyed NPC doors repair each day (03:00).
    /// </summary>
    const double OvernightHour = 3.0;

    /// <summary>
    /// Squared horizontal distance (60 m) within which a character in combat delays NPC building or turret repair.
    /// </summary>
    const float CombatRadiusSq = 600f * 600f;

    /// <summary>
    /// Game hour at the previous maintenance step; negative until initialised.
    /// </summary>
    double _lastGameHours = -1;

    /// <summary>
    /// Last overnight repair day index (<see cref="OvernightDay"/>); negative until initialised.
    /// </summary>
    int _lastOvernightDay = -1;

    /// <summary>
    /// First observed game hour each broken or damaged NPC town gate needs repair.
    /// </summary>
    readonly Dictionary<string, double> _brokenGates = new(StringComparer.Ordinal);

    /// <summary>
    /// First observed game hour each broken or damaged NPC turret site needs repair.
    /// </summary>
    readonly Dictionary<string, double> _brokenTurrets = new(StringComparer.Ordinal);

    /// <summary>
    /// Cached check of whether a BUILDING record is a turret.
    /// </summary>
    readonly Dictionary<string, bool> _turretRecords = new(StringComparer.Ordinal);

    /// <summary>
    /// Real seconds between two looks for abandoned houses (their limit counts days), and between two looks for empty outposts while no building
    /// changes (a camp plan's expiry and a bed's occupant change without one).
    /// </summary>
    const int LookSeconds = 60;

    /// <summary>
    /// When the next look for abandoned houses is due (Unix seconds).
    /// </summary>
    long _nextHouseLook;

    /// <summary>
    /// When the next look for abandoned buildings to auto-dismantle is due (Unix seconds).
    /// </summary>
    long _nextDismantleLook;

    /// <summary>
    /// When the next look for empty outposts is due whatever happens to the buildings (Unix seconds).
    /// </summary>
    long _nextOutpostLook;

    /// <summary>
    /// <see cref="BuildingRegistry.Revision"/> at the last look for empty outposts.
    /// </summary>
    long _outpostsSeenAt = -1;

    #endregion

    #region Entry points

    /// <summary>
    /// Real-time maintenance (once per real second from <see cref="World.MaintainServer"/>): reclaims abandoned city houses and removes empty
    /// outposts.
    /// </summary>
    internal void StepRealTime(World world, long now)
    {
        if (world.Settings.Server is not { } rules) return;

        var mode = world.Players.Mode;
        float houseReclaimDays = rules.AbandonedHouseReclaimFor(mode);
        if (houseReclaimDays > 0 && world.SystemOf<PopulationSystem>()?.Data is { } data)
            ReclaimAbandonedHouses(world, data, now, houseReclaimDays);

        float dismantleDays = rules.AbandonedBuildingDismantleFor(mode);
        if (dismantleDays > 0)
            DismantleAbandonedBuildings(world, now, dismantleDays);

        if (rules.RemoveEmptyOutpostsFor(mode))
            RemoveEmptyOutposts(world, now);
    }

    /// <summary>
    /// Game-time maintenance (once per game second on <see cref="TickPhases.Infrastructure"/>): repairs broken NPC gates, overnight NPC doors,
    /// damaged NPC buildings and broken NPC turret sites.
    /// </summary>
    internal void StepGame(World world)
    {
        if (world.Settings.Server is not { } rules) return;

        var mode = world.Players.Mode;
        float gateHours = rules.NpcGateRepairFor(mode);
        bool doors = rules.NpcDoorRepairFor(mode);
        float buildingHours = rules.NpcBuildingRepairFor(mode);
        float turretHours = rules.NpcTurretRepairFor(mode);
        bool gates = gateHours > 0;
        bool buildings = buildingHours > 0;
        bool turrets = turretHours > 0;
        if (!gates && !doors && !buildings && !turrets) return;

        double now = world.GameHours;
        if (_lastGameHours < 0)
        {
            _lastGameHours = now;
            _lastOvernightDay = OvernightDay(now);
            return;
        }

        double dtHours = Math.Max(0, now - _lastGameHours);
        _lastGameHours = now;

        if (gates) RepairNpcGates(world, now, gateHours);
        if (doors) RepairNpcDoorsOvernight(world, now);
        if (buildings && dtHours > 0) RepairNpcBuildings(world, dtHours, buildingHours, turrets);
        if (turrets) RepairNpcTurrets(world, now, turretHours);
    }

    #endregion

    #region NPC gates and doors

    /// <summary>
    /// Repairs broken or damaged NPC town gates after <paramref name="hours"/> game hours.
    /// </summary>
    void RepairNpcGates(World world, double now, float hours)
    {
        foreach (var gate in world.Fixtures.GateDoors)
        {
            if (!IsNpcFixture(world, gate) || (!gate.DoorBroken && gate.DoorProgress >= 1))
            {
                _brokenGates.Remove(gate.Id);
                continue;
            }

            if (!_brokenGates.TryGetValue(gate.Id, out double since))
            {
                _brokenGates[gate.Id] = since = now;
                continue;
            }

            if (now - since < hours || BeingBashed(world, gate.Id)) continue;

            RepairDoor(world, gate);
            _brokenGates.Remove(gate.Id);
        }
    }

    /// <summary>
    /// Repairs destroyed or damaged non-gate NPC doors once each game day when passing <see cref="OvernightHour"/>.
    /// </summary>
    void RepairNpcDoorsOvernight(World world, double now)
    {
        int day = OvernightDay(now);
        if (day <= _lastOvernightDay) return;

        _lastOvernightDay = day;
        foreach (var door in world.Fixtures.DoorFixtures)
        {
            if (door.IsGate || !IsNpcFixture(world, door)) continue;
            if ((!door.DoorBroken && door.DoorProgress >= 1) || BeingBashed(world, door.Id)) continue;

            RepairDoor(world, door);
        }
    }

    /// <summary>
    /// Restores a broken or damaged door to whole, clears lock breakage and notifies navigation.
    /// </summary>
    static void RepairDoor(World world, Fixture door)
    {
        door.DoorBroken = false;
        door.DoorProgress = 1;
        if (door.Lock is { } lockState)
        {
            lockState.Broken = false;
            if (door.WantsLock) lockState.Locked = true;
        }

        if (door.Motion is DoorMotion.Open or DoorMotion.Opening)
        {
            door.Motion = DoorMotion.Closed;
            door.OpenAmount = 0;
        }

        world.Fixtures.Touch(door);
    }

    /// <summary>
    /// Whether <paramref name="door"/> belongs to a static town and not to any human or dissolved player faction.
    /// </summary>
    static bool IsNpcFixture(World world, Fixture door) => door.Site >= 0 && (door.Owner < 0 || world.Players.Of(door.Owner) is null);

    /// <summary>
    /// The game day index shifted so each day begins at <see cref="OvernightHour"/>.
    /// </summary>
    static int OvernightDay(double gameHours) => (int)Math.Floor((gameHours - OvernightHour) / 24.0);

    #endregion

    #region NPC buildings and turrets

    /// <summary>
    /// Gradually repairs damaged or destroyed NPC-owned building sites while no combat is nearby.
    /// </summary>
    void RepairNpcBuildings(World world, double dtHours, float fullRepairHours, bool separateTurrets)
    {
        var db = world.SystemOf<PopulationSystem>()?.Data.Db;
        float conditionStep = (float)(dtHours / fullRepairHours);
        world.Fixtures.RepairDamagedConditions(world, conditionStep, pos => !InCombatNear(world, pos));

        foreach (var site in world.Buildings.All)
        {
            if (!NeedsNpcRepair(world, site)) continue;
            if (separateTurrets && db is not null && IsTurret(db, site.Record)) continue;
            if (BeingBashed(world, site.Id) || InCombatNear(world, site.Position)) continue;

            if (site.Target <= 0)
            {
                RestoreWhole(world, site);
                continue;
            }

            float step = site.Target * (float)(dtHours / fullRepairHours);
            site.Progress = MathF.Min(site.Target, site.Progress + step);
            if (site.Progress >= site.Target)
            {
                RestoreWhole(world, site);
            }
            else if (site.Destroyed && site.Progress > 0)
            {
                StandUp(world, site);
                site.Complete = true;
                world.Buildings.ChangedSite(site);
            }
            else
            {
                world.Buildings.Touch();
            }
        }
    }

    /// <summary>
    /// Repairs broken or damaged NPC-owned turret sites after <paramref name="respawnHours"/> game hours, matching guard replenishment.
    /// </summary>
    void RepairNpcTurrets(World world, double now, float respawnHours)
    {
        if (world.SystemOf<PopulationSystem>()?.Data.Db is not { } db) return;

        foreach (var site in world.Buildings.All)
        {
            if (!IsTurret(db, site.Record)) continue;
            if (!NeedsNpcRepair(world, site))
            {
                _brokenTurrets.Remove(site.Id);
                continue;
            }

            if (!_brokenTurrets.TryGetValue(site.Id, out double since))
            {
                _brokenTurrets[site.Id] = since = now;
                continue;
            }

            if (now - since < respawnHours || BeingBashed(world, site.Id) || InCombatNear(world, site.Position)) continue;

            RestoreWhole(world, site);
            _brokenTurrets.Remove(site.Id);
        }
    }

    /// <summary>
    /// Restores a site to complete, undamaged state and marks the registry changed.
    /// </summary>
    static void RestoreWhole(World world, BuildSite site)
    {
        site.Progress = site.Target;
        site.Complete = true;
        StandUp(world, site);
        world.Buildings.ChangedSite(site);
    }

    /// <summary>
    /// Ends a site's ruin; a town building's rebuild site gets its doors and indoor sight back, as when a player's builders start on it.
    /// </summary>
    static void StandUp(World world, BuildSite site)
    {
        bool shell = site.Destroyed && site.LevelPlacement is not null;
        site.Destroyed = false;
        site.Ruined = false;
        if (shell) world.Fixtures.RestoreTownShell(world, site);
    }

    /// <summary>
    /// Whether <paramref name="site"/> is an NPC-owned completed or destroyed site needing repair, or a town house an earlier owner left half
    /// rebuilt.
    /// </summary>
    static bool NeedsNpcRepair(World world, BuildSite site) =>
        site.Owner >= 0 && world.Players.Of(site.Owner) is null && site.NeedsWork
        && (site.Destroyed || site.Complete || site.LevelPlacement is not null);

    /// <summary>
    /// Whether <paramref name="record"/> defines a turret building (cached per record id).
    /// </summary>
    bool IsTurret(GameDatabase db, string record)
    {
        if (_turretRecords.TryGetValue(record, out bool cached)) return cached;

        bool turret = false;
        if (db.Find(record) is { } r && r.GetReferences("functionality") is [var link, ..] && db.Find(link.TargetStringId) is { } fn)
            turret = fn.GetInt("function") == Data.World.ObjectRanges.TurretFunction;

        _turretRecords[record] = turret;
        return turret;
    }

    #endregion

    #region Abandoned city houses and empty outposts

    /// <summary>
    /// Reclaims player-owned city houses whose owning clan has been inactive for at least <paramref name="days"/> real days. The clans are asked
    /// first: the houses are looked through only while one is inactive that long.
    /// </summary>
    void ReclaimAbandonedHouses(World world, PopulationData data, long now, float days)
    {
        if (now < _nextHouseLook) return;

        _nextHouseLook = now + LookSeconds;
        if (!world.Players.Factions.Any(f => f.Exists && world.Players.IsInactive(f, now, days))) return;

        var houses = world.Fixtures.TownHouses(world).ToList();
        foreach (string building in houses)
            world.Players.Reclaims.ReclaimAbandoned(world, data, building, now, days);
    }

    /// <summary>
    /// Automatically dismantles player-built buildings of solo, unallied factions inactive for at least <paramref name="days"/> real days, moving
    /// refunded ingredients into each faction's claimable <see cref="DismantleStash"/>.
    /// </summary>
    void DismantleAbandonedBuildings(World world, long now, float days)
    {
        if (now < _nextDismantleLook) return;

        _nextDismantleLook = now + LookSeconds;
        if (world.SystemOf<ConstructionSystem>() is not { } construction) return;

        foreach (var faction in world.Players.Factions)
        {
            if (!world.Players.IsInactive(faction, now, days) || !world.Players.IsSoloWithoutAllies(faction)) continue;

            construction.DismantleAbandoned(world, faction);
        }
    }

    /// <summary>
    /// Removes non-twin, non-hibernated player outposts once no meaningful structures remain, clearing the town link on any leftover temporary camp
    /// items so they continue their normal expiry. Looks when a building has changed since the last look, else every <see cref="LookSeconds"/>.
    /// </summary>
    void RemoveEmptyOutposts(World world, long now)
    {
        if (world.Buildings.Revision == _outpostsSeenAt && now < _nextOutpostLook) return;

        _outpostsSeenAt = world.Buildings.Revision;
        _nextOutpostLook = now + LookSeconds;
        var kept = TownsInUse(world, now);
        var empty = world.Buildings.Towns
            .Where(town => !town.Twin && !kept.Contains(town.Number) && !world.Buildings.IsTownHibernated(town.Number))
            .ToList();
        foreach (var town in empty)
        {
            foreach (var site in world.Buildings.All)
                if (site.Town == town.Number) site.Town = 0;

            world.Buildings.RemoveTown(town);
        }
    }

    /// <summary>
    /// The numbers of the towns that still contain a meaningful or occupied site (partially built structures always count), from one pass over the
    /// sites where asking each town alone walks them all for every town.
    /// </summary>
    static HashSet<int> TownsInUse(World world, long now)
    {
        double gameHours = world.GameHours;
        var used = new HashSet<int>();
        foreach (var site in world.Buildings.All)
        {
            if (site.Town == 0 || used.Contains(site.Town)) continue;
            if (SiteLifetime.IsMeaningful(site, now, gameHours) || Occupied(world, site)) used.Add(site.Town);
        }

        return used;
    }

    /// <summary>
    /// Whether any fixture of <paramref name="site"/> holds an occupant.
    /// </summary>
    static bool Occupied(World world, BuildSite site)
    {
        foreach (var fixture in world.Fixtures.OfBuilding(site.Id))
            if (FixtureRegistry.HeldCount(world.Characters, fixture) > 0) return true;

        return false;
    }

    #endregion

    #region Combat checks

    /// <summary>
    /// Whether any living character is currently bashing <paramref name="id"/> (or its root wall line).
    /// </summary>
    static bool BeingBashed(World world, string id)
    {
        var table = world.Characters;
        foreach (int s in table.Slots(ColdColumn.Bashing))
        {
            if (!table.Next[s].Alive || table.Cold(s) is not { Bashing: { } target }) continue;
            if (target == id || LockSystem.LineOf(world, target)?.Id == id) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether any living character is in combat within <see cref="CombatRadiusSq"/> of <paramref name="position"/>.
    /// </summary>
    static bool InCombatNear(World world, Vector3 position)
    {
        var table = world.Characters;
        var next = table.Next;
        var at = new Vector2(position.X, position.Z);
        for (int s = 0; s < table.HighWater; s++)
        {
            if (!next[s].Alive || table.Cold(s) is not { InCombat: true }) continue;
            if (Vector2.DistanceSquared(new Vector2(next[s].Position.X, next[s].Position.Z), at) <= CombatRadiusSq) return true;
        }

        return false;
    }

    #endregion
}
