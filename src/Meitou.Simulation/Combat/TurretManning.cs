using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Gameplay.Combat;
using Meitou.Data.World;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Perception;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Combat;

/// <summary>
/// The turrets' manning (docs/game/combat.md "Turrets"): each turret building's gun state, kept from its first manning, and which character mans
/// which turret each tick (a player character operating its turret, an NPC standing at the turret its squad gave it). The firing is
/// <see cref="CombatSystem"/>'s (CombatSystem.Turrets.cs), which owns this.
/// </summary>
sealed class TurretManning
{
    /// <summary>
    /// The GAMESTATE_BUILDING int that holds a turret gun's loaded harpoons (<c>GunClass::serialise</c> <c>FUN_1404390a0</c>, called by
    /// <c>TurretBuilding::serialise</c>).
    /// </summary>
    public const string ShotsKey = "current shots";

    /// <summary>
    /// The gun state of every turret manned since loading, by key.
    /// </summary>
    readonly SortedDictionary<string, TurretState> _turrets = new(StringComparer.Ordinal);

    #region Turret state

    /// <summary>
    /// The turret guns by BUILDING id (null: no turret fires).
    /// </summary>
    public TurretCatalog? TurretGuns { get; set; }

    /// <summary>
    /// The towns' buildings, for the wall a town turret is mounted on (null: no mount bonus).
    /// </summary>
    public PopulationData? Towns { get; set; }

    /// <summary>
    /// The turrets' states in key order (the firing's order).
    /// </summary>
    internal SortedDictionary<string, TurretState>.ValueCollection States => _turrets.Values;

    /// <summary>
    /// The state of the turret <paramref name="key"/>, when it has been manned since loading.
    /// </summary>
    internal bool TryGet(string key, [NotNullWhen(true)] out TurretState? t) => _turrets.TryGetValue(key, out t);

    /// <summary>
    /// The turret a character mans as of the last tick (its <see cref="CharacterCold.Gunning"/> key), for the snapshot; null when it mans none.
    /// </summary>
    public TurretView? TurretOf(string? key) =>
        key is not null && _turrets.TryGetValue(key, out var t)
            ? new TurretView(t.Gun.BuildingId, t.Gun.Gun.StringId, t.Position, t.Yaw, t.Aim, [.. t.Angles])
            : null;

    /// <summary>
    /// The gun numbers of the turret building <paramref name="instance"/> for its panel (<see cref="TurretPanelView"/>); a turret nobody has manned
    /// yet has the gun's fresh state. Null for a building that is not a turret.
    /// </summary>
    public TurretPanelView? TurretPanelOf(World world, string? instance)
    {
        if (instance is null || TurretGuns is not { } catalog) return null;
        var site = world.Buildings.Find(instance);
        var town = site is null ? FindTownTurret(instance) : null;
        var camp = site is null && town is null ? world.NestBuildings.Find(instance)?.Piece : null;
        if ((site?.Record ?? town?.Building.BuildingId ?? camp?.Record) is not { } record || catalog.Get(record) is not { } gun) return null;

        var g = gun.Gun;
        var at = site?.Position ?? town?.Building.Position ?? camp!.Position;
        float ground = world.Walkability.TerrainHeight(at.X, at.Z);
        if (!_turrets.TryGetValue(instance, out var t))
        {
            float mount = town is { } found
                ? TownMount(catalog, found.Site, found.Building.Turret?.MountedOn) : PlacedMount(world, catalog, site?.Container);
            return new(instance, g.Range, g.AimSpeed, g.AccuracyDeviationAtZeroSkill, mount, 1, 0, null)
            {
                HeightMetres = (int)((at.Y - ground) * 0.1f),
                Loaded = SavedShots(world, instance, gun),
                Shots = g.NumShots,
                ReloadMin = g.ReloadTimeMin,
                ReloadMax = g.ReloadTimeMax,
            };
        }

        float? perception = null, crossbows = null;
        if (t.User >= 0 && t.User < world.Characters.HighWater && world.Characters.Previous[t.User].Generation == t.UserGeneration
            && world.Characters.Cold(t.User) is { Stats: not null, Medical: not null } user)
        {
            perception = CombatSystem.Eff(user, StatsEnumerated.Perception);
            crossbows = user.Stats![StatsEnumerated.Crossbows];
        }

        float height = t.Aim is { } aim ? RangedFormulas.HeightFactor(t.Position.Y, aim.Y) : 1;
        return new(instance, g.Range, g.AimSpeed, g.AccuracyDeviationAtZeroSkill, t.Mount, height, t.UserSkill, perception)
        {
            HeightMetres = (int)((at.Y - (t.Aim?.Y ?? ground)) * 0.1f),
            Manned = t.Manned,
            Loaded = t.Loaded,
            Shots = g.NumShots,
            ReloadLeft = t.Reloading && t.ReloadTime > 0 ? t.ReloadLeft / t.ReloadTime : 0,
            ReloadMin = g.ReloadTimeMin,
            ReloadMax = g.ReloadTimeMax,
            Crossbows = crossbows,
        };
    }

    /// <summary>
    /// The saved-state key of a turret: a player building's zone and id, a town building's own key.
    /// </summary>
    static string SaveKeyOf(World world, string key) => world.Buildings.Find(key) is { } site ? BuildingKey.Of(site.Zone, site.Id) : key;

    /// <summary>
    /// The harpoons a turret first manned since loading starts with: its building's saved <see cref="ShotsKey"/> capped at the gun's shots
    /// (<c>GunClass::loadFromSerialise</c> <c>FUN_140439140</c>: min(saved, <c>+0x1c</c>); a missing key reads 0). Meitou's cap is the reload's
    /// <c>max(num shots, 1)</c> and it floors at 0.
    /// </summary>
    static int SavedShots(World world, string key, TurretGun gun) =>
        world.Fixtures.Saved?.GetValueOrDefault(SaveKeyOf(world, key)) is { } state && state.Ints.TryGetValue(ShotsKey, out int shots)
            ? Math.Clamp(shots, 0, Math.Max(gun.Gun.NumShots, 1))
            : 0;

    /// <summary>
    /// Writes the loaded harpoons of every turret manned since loading into its building's state (<paramref name="buildings"/>, by
    /// <see cref="BuildingKey"/>); the others keep the loaded record's value. The reload, aim and turn are not saved, as in the original.
    /// </summary>
    public void WriteTurretShots(World world, IReadOnlyDictionary<string, Data.Fcs.FcsRecord> buildings)
    {
        foreach (var t in _turrets.Values)
            if (buildings.TryGetValue(SaveKeyOf(world, t.Key), out var state)) state.Ints[ShotsKey] = t.Loaded;
    }

    /// <summary>
    /// Adds every turret manned since loading, in key order.
    /// </summary>
    internal void Hash(ref StateHasher h)
    {
        // Only once a turret has been manned, so worlds without gunners hash as before.
        if (_turrets.Count == 0) return;

        h.Add(_turrets.Count);
        foreach (var t in _turrets.Values) t.Hash(ref h);
    }

    #endregion

    #region Manning

    /// <summary>
    /// A character keeps its <see cref="CharacterCold.TurretHand"/> while its mover runs no faster than this (6, <c>DAT_141693f2c</c>, the
    /// character update <c>FUN_1405ccd90</c>, <b>Verified</b>).
    /// </summary>
    const float HandKeptBelow = 6;

    /// <summary>
    /// The towns' turret buildings by key with their site index, for a player gunner at a town turret (null: build it again).
    /// </summary>
    Dictionary<string, (int Site, TownBuilding Building)>? _townTurrets;

    /// <summary>
    /// The <see cref="PopulationData.BuildingsRevision"/> <see cref="_townTurrets"/> was built for.
    /// </summary>
    int _townTurretsRevision = -1;

    /// <summary>
    /// A gunner's turret this tick: its key, BUILDING, place, facing, whole rotation (a unit quaternion, its lean included), efficiency and
    /// research damage multiplier, for a town turret its site, and the building it is mounted on (a town turret's wall, a placed turret's
    /// <see cref="Construction.BuildSite.Container"/>; read only when the turret's state is made).
    /// </summary>
    readonly record struct Post(string Key, string BuildingId, Vector3 Position, float Yaw, Quaternion Rotation, float Efficiency,
        float DamageMult, int Site = -1, string? MountedOn = null)
    {
        /// <summary>
        /// The turret moves with what carries it (a carrier seat's): its state takes the post's place and facing each tick.
        /// </summary>
        public bool Moves { get; init; }
    }

    /// <summary>
    /// The turret a character mans now, or null. Any gunner must be awake, free (not fighting, carrying, carried or caged) and have a working arm
    /// (task 146's <c>hasOneWorkingArm</c>). A player character operates a turret (<see cref="CharacterTask.Operate"/> at the site,
    /// <see cref="Production.ProductionSystem"/>): one of its own has the machine's power grant as efficiency (0 unpowered) and the research
    /// multiplier of the building on its damage; a town's has an NPC gunner's numbers (<see cref="TownPost"/>). An NPC stands at the turret of its town its squad gave it (the AI's turret goals,
    /// <see cref="Ai.AiBehaviour.Turret"/>); <b>engine choice</b>: efficiency 1 (NPC towns have no power grid here). Either stands at the turret
    /// Self preservation's 146 holds (<see cref="GuardPost"/>).
    /// </summary>
    Post? Manning(World world, int i, CharacterCold cold)
    {
        if (TurretGuns is null) return null;
        if (cold.CarriedTurret is { } carried) return CarriedPost(carried, cold);
        if (TurretGuns is not { } catalog || !MayHavePost(world, i, cold) || !CanMan(cold)) return null;
        if (cold.IsPlayer) return PlayerPost(world, catalog, i, cold) ?? GuardPost(world, catalog, i, cold);

        return NpcPost(world, catalog, i, cold);
    }

    /// <summary>
    /// The turret a mod has a character man (Meitou, <see cref="Carriers.CarriedTurret"/>): where its mod has it this tick, efficiency 1 (it
    /// needs no power); its gunner must be awake with a working arm, and may be in a fight (it is the gunner).
    /// </summary>
    static Post? CarriedPost(Carriers.CarriedTurret turret, CharacterCold cold)
    {
        if (cold.Medical is not { Incapacitated: false } medical || !(medical.ArmWorks(left: false) || medical.ArmWorks(left: true))) return null;

        return new Post(turret.Key, turret.Building, turret.Position, turret.Yaw, TurretRig.Upright(turret.Yaw), 1, 1) { Moves = true };
    }

    /// <summary>
    /// Whether the character's task or AI goal could give it a post at all, which <see cref="PlayerPost"/>, <see cref="GuardPost"/> and
    /// <see cref="NpcPost"/> each need: a player character operating, or a mind guarding a turret (146), or an NPC's turret goal. A cheap test
    /// first, so the rest of the world skips <see cref="CanMan"/>'s limb walk every tick; the posts found are the same.
    /// </summary>
    static bool MayHavePost(World world, int i, CharacterCold cold)
    {
        if (cold.Ai is { } mind && (Ai.AiSystem.GuardsTurret(mind) || !cold.IsPlayer && mind.Behaviour == Ai.AiBehaviour.Turret)) return true;

        return cold.IsPlayer && cold.Operating && world.Characters.Next[i].Task == (byte)CharacterTask.Operate;
    }

    /// <summary>
    /// Whether a character is free to man a turret at all: a body, awake, not fighting, carrying or carried, not caged, with a working arm.
    /// </summary>
    static bool CanMan(CharacterCold cold) =>
        cold.Stats is not null && cold.Race is not null && cold.Medical is { Incapacitated: false } medical && !cold.InCombat && !cold.IsImprisoned
        && cold.CarriedBy.IsNone && cold.Carrying.IsNone && (medical.ArmWorks(left: false) || medical.ArmWorks(left: true));

    /// <summary>
    /// The post of a player character operating its own turret building (<see cref="Manning"/>).
    /// </summary>
    Post? PlayerPost(World world, TurretCatalog catalog, int i, CharacterCold cold)
    {
        if (world.Characters.Next[i].Task != (byte)CharacterTask.Operate || !cold.Operating || cold.OperateSite is not { } id) return null;
        if (Production.ProductionSystem.IsTownWork(id))
        {
            string key = id[Production.ProductionSystem.TownWorkPrefix.Length..];
            if (FindTownTurret(key) is not { } found) return CampPost(world, catalog, key);

            return found.Building.Turret is { } post ? TownPost(world, found.Site, found.Building, post) : null;
        }

        return OwnPost(world, catalog, id);
    }

    /// <summary>
    /// The post of a camp's turret (<see cref="NestBuildings"/>), keyed by its piece: efficiency 1 and no research multiplier, as a town's
    /// (<see cref="TownPost"/>); null for a piece that no longer stands or has no gun.
    /// </summary>
    static Post? CampPost(World world, TurretCatalog catalog, string key)
    {
        if (world.NestBuildings.Find(key)?.Piece is not { } piece || catalog.Get(piece.Record) is null) return null;

        return new Post(key, piece.Record, piece.Position, TownBuildings.YawOf(piece.Rotation), TownBuildings.UnitOf(piece.Rotation), 1, 1);
    }

    /// <summary>
    /// The post of a placed turret building: the machine's power grant as efficiency (0 unpowered) and the research multiplier of the building
    /// on its damage; null for one unfinished, gone, broken or without a gun.
    /// </summary>
    static Post? OwnPost(World world, TurretCatalog catalog, string id)
    {
        if (world.Buildings.Find(id) is not { Complete: true } site || catalog.Get(site.Record) is not { } gun) return null;

        // broken: manning is impossible (Task_UseTurret ends)
        if (world.Machines.Find(id) is { Broken: true }) return null;

        float e = 1;
        if (gun.IsConsumer) e = world.Machines.Find(id) is { } m ? m.HasPower ? m.Power : 0 : 0;

        float research = world.Players.ResearchOf(site.Owner).Upgrade(site.Record).ProductionMult;
        return new Post(site.Id, site.Record, site.Position, TownBuildings.YawOf(site.Rotation), TownBuildings.UnitOf(site.Rotation), e, research,
            MountedOn: site.Container);
    }

    /// <summary>
    /// The post of a character standing at the turret Self preservation's 146 holds (<see cref="Ai.AiMind.Guard"/>; the original's
    /// <c>Task_UseTurret</c> under the plan [146, 234, 32]), of any faction: a town's turret as an NPC gunner's (<see cref="TownPost"/>), a
    /// placed one as its owner's (<see cref="OwnPost"/>).
    /// </summary>
    Post? GuardPost(World world, TurretCatalog catalog, int i, CharacterCold cold)
    {
        var n = world.Characters.Next[i];
        if (cold.Ai is not { Guard: { } guard } mind || !Ai.AiSystem.GuardsTurret(mind)) return null;
        if (n.Task != (byte)CharacterTask.Idle || !Ai.AiSystem.Holds(n, cold) || !InReach(world, n, guard.Post)) return null;

        return guard.Building is { } building ? TownPost(world, guard.Site, building, guard.Post) : OwnPost(world, catalog, guard.Key);
    }

    /// <summary>
    /// Whether a standing character is within a turret's reach (<see cref="TurretReach.Within"/>, with the range doubled as for one that has
    /// stopped: its callers ask only of an idle one).
    /// </summary>
    static bool InReach(World world, in CharacterHot n, in TurretPost post) => TurretReach.Within(world, n.Position, post, stopped: true);

    /// <summary>
    /// The post of an NPC gunner standing at the turret its squad gave it (a turret goal, <see cref="Ai.AiBehaviour.Turret"/>), or at the turret
    /// Self preservation's 146 holds (<see cref="GuardPost"/>) (<see cref="Manning"/>).
    /// </summary>
    Post? NpcPost(World world, TurretCatalog catalog, int i, CharacterCold cold)
    {
        var n = world.Characters.Next[i];
        if (cold.Ai is not { } mind) return null;
        if (Ai.AiSystem.GuardsTurret(mind)) return GuardPost(world, catalog, i, cold);
        if (mind.Squad.Ai is not { } board || n.Task != (byte)CharacterTask.Idle || !Ai.AiSystem.Holds(n, cold)) return null;
        if (!NpcTurret(i, mind, board, out int site, out var building) || building.Turret is not { } post || !InReach(world, n, post)) return null;

        return TownPost(world, site, building, post);
    }

    /// <summary>
    /// The town turret an NPC's turret goal mans: its squad's turret claim.
    /// </summary>
    static bool NpcTurret(int i, Ai.AiMind mind, Ai.Blackboard board, out int site, [NotNullWhen(true)] out TownBuilding? building)
    {
        (site, building) = (-1, null);
        if (mind.Behaviour != Ai.AiBehaviour.Turret || !board.TurretClaims.TryGetValue(i, out int claimed)) return false;
        if ((uint)claimed >= (uint)board.Turrets.Count) return false;

        (site, building) = (board.Town, board.Turrets[claimed]);
        return true;
    }

    /// <summary>
    /// The town and turret building of a level instance key, for manning and inspection.
    /// </summary>
    (int Site, TownBuilding Building)? FindTownTurret(string key)
    {
        if (Towns is not { } towns) return null;
        if (_townTurrets is null || _townTurretsRevision != towns.BuildingsRevision)
        {
            _townTurretsRevision = towns.BuildingsRevision;
            _townTurrets = new(StringComparer.Ordinal);
            for (int s = 0; s < towns.Sites.Count; s++)
                foreach (var b in towns.Turrets(s)) _townTurrets[b.Key] = (s, b);
        }

        return _townTurrets.TryGetValue(key, out var found) ? found : null;
    }

    /// <summary>
    /// A town turret's post, keyed by its building (an NPC and a player gunner share its gun): the wall it stands on (<see cref="MountOf"/>),
    /// efficiency 1 and no research multiplier; null when its building is broken.
    /// </summary>
    static Post? TownPost(World world, int site, TownBuilding building, TurretPost post)
    {
        // A town turret is a TurretBuilding like the player's: its saved `broken` (FUN_1402a1750) stops manning as well. Nothing at run time breaks a
        // town's own turret (only a player owner may dismantle, slot 79; hits never damage machines, slot 62), so the zone state is its only source
        // (docs/game/buildings-production.md "Broken machines").
        string key = building.Key;
        if (world.Fixtures.Saved?.GetValueOrDefault(key)?.Bools.GetValueOrDefault("broken") == true) return null;

        return new Post(key, building.BuildingId, post.Position, post.Yaw, post.Rotation ?? TurretRig.Upright(post.Yaw), 1, 1, site, post.MountedOn);
    }

    /// <summary>
    /// The mount bonus of the building a turret's post is mounted on (<see cref="TurretFormulas.MountFactor"/> of its output; gun slot 18
    /// <c>FUN_1404353b0</c> reads any mounted building's): a town turret's wall, a placed turret's container (a player site, named by its id or its
    /// level instance id); 1 for one mounted on nothing or on a building no longer there. Read once, when the turret's state is made
    /// (<see cref="TurretState.Mount"/>).
    /// </summary>
    float MountOf(World world, TurretCatalog catalog, Post post)
    {
        if (post.MountedOn is not { } on) return 1;
        if (post.Site < 0) return PlacedMount(world, catalog, on);
        return TownMount(catalog, post.Site, on);
    }

    /// <summary>
    /// The bonus of a town turret's supporting building, or 1 for an unmounted turret.
    /// </summary>
    float TownMount(TurretCatalog catalog, int site, string? on)
    {
        if (on is null || Towns is not { } towns || site >= towns.Sites.Count) return 1;

        foreach (var b in towns.Sites[site].Buildings)
            if (b.Key == on) return TurretFormulas.MountFactor(catalog.OutputOf(b.BuildingId));

        return 1;
    }

    /// <summary>
    /// The mount bonus of a placed turret mounted on <paramref name="container"/> (its <see cref="Construction.BuildSite.Container"/>, a player
    /// site's id or level instance id; null: none).
    /// </summary>
    static float PlacedMount(World world, TurretCatalog catalog, string? container)
    {
        if (container is null) return 1;

        var site = world.Buildings.Find(container) ?? world.Buildings.All.FirstOrDefault(s => s.LevelPlacement?.InstanceId == container);
        return site is null ? 1 : TurretFormulas.MountFactor(catalog.OutputOf(site.Record));
    }

    /// <summary>
    /// Finds this tick's gunners: no turret is manned until a character mans it, the player's characters first (engine choice: one ordered onto a
    /// town turret takes it from the town's gunner, who stands by), each in slot order.
    /// </summary>
    internal void FindGunners(World world)
    {
        var table = world.Characters;
        foreach (var t in _turrets.Values) t.Manned = false;
        foreach (int i in table.Slots(ColdColumn.Player))
            if (table.Cold(i) is { IsPlayer: true } cold) FindGunner(world, table, i, cold);

        // Include former gunners until their gun and hand have both cleared, even after they lose their AI post.
        foreach (int i in table.Slots(ColdColumn.Turret))
            if (table.Cold(i) is { IsPlayer: false } cold) FindGunner(world, table, i, cold);
    }

    /// <summary>
    /// The ticks between two full checks of an NPC gunner's post on a server (<see cref="KeepsGun"/>).
    /// </summary>
    const int ServerPostTicks = 4;

    /// <summary>
    /// Whether NPC gunner <paramref name="i"/>, still idle at its turret goal and able to man, keeps the town turret it manned last tick with no
    /// look at its post (a server only, three ticks in four: a town turret and its gunner stand still).
    /// </summary>
    bool KeepsGun(World world, in CharacterHot n, int i, CharacterCold cold)
    {
        if ((world.Tick + i) % ServerPostTicks == 0 || cold.IsPlayer || cold.ModGun is not null || cold.CarriedTurret is not null) return false;
        if (cold.Gunning is not { } key || cold.Ai is not { Behaviour: Ai.AiBehaviour.Turret } mind || Ai.AiSystem.GuardsTurret(mind)) return false;
        if (!n.Alive || n.Task != (byte)CharacterTask.Idle || !CanMan(cold) || !_turrets.TryGetValue(key, out var t)) return false;
        if (t.Manned || t.Gunner != i || t.GunnerGeneration != n.Generation) return false;

        t.Manned = true;
        cold.UseSkill(StatsEnumerated.Turrets, world.Tick);
        return true;
    }

    /// <summary>
    /// Sets the turret character <paramref name="i"/> (<paramref name="cold"/>) mans this tick (its <see cref="CharacterCold.Gunning"/>), creating
    /// the turret's state on its first manning, and again when another turret building stands under its key (a camp laid out anew, a replaced town).
    /// </summary>
    void FindGunner(World world, CharacterTable table, int i, CharacterCold cold)
    {
        if (world.Settings.Server is not null && KeepsGun(world, in table.Next[i], i, cold)) return;

        cold.Gunning = cold.ModGun;
        if (cold.TurretHand is not null && table.Previous[i].Velocity.LengthSquared() > HandKeptBelow * HandKeptBelow)
            cold.TurretHand = null;
        if (!table.Next[i].Alive || Manning(world, i, cold) is not { } post) return;

        if (!_turrets.TryGetValue(post.Key, out var t) || t.Gun.BuildingId != post.BuildingId)
        {
            var catalog = TurretGuns!;
            if (catalog.Get(post.BuildingId) is not { } gun) return;

            _turrets[post.Key] = t = new TurretState(post.Key, gun, post.Position, post.Yaw, post.Rotation, MountOf(world, catalog, post),
                post.MountedOn);
            t.Loaded = SavedShots(world, post.Key, gun);
        }

        // A moving carrier turret or a relocated player turret follows its site's current transform (dropping cached mount geometry).
        if (t.Position != post.Position || t.Yaw != post.Yaw || t.Rotation != post.Rotation) t.Stand(post.Position, post.Yaw, post.Rotation);

        // One gunner a turret (max operators 1): the lowest slot.
        if (t.Manned) return;

        t.Manned = true;
        t.Efficiency = post.Efficiency;
        t.DamageMult = post.DamageMult;
        cold.Gunning = post.Key;
        cold.TurretHand = post.Key;

        // Manning sets Character +0x198 to Turrets (11) every update (Task_UseTurret FUN_1403474f0), an NPC gunner's too: the HUD's Current
        // Skill line.
        cold.UseSkill(StatsEnumerated.Turrets, world.Tick);
        int generation = table.Previous[i].Generation;
        if (t.Gunner == i && t.GunnerGeneration == generation) return;

        // A new gunner takes over the gun as it is (its loaded harpoons stay); a reload in progress was the last gunner's (the controller's timer).
        (t.Gunner, t.GunnerGeneration) = (i, generation);
        t.Reloading = false;
        t.ReloadLeft = 0;
        t.Steady = RangedFormulas.SteadyAim;
        t.Target = -1;
    }

    #endregion
}

/// <summary>
/// One turret building's gun state (the original's <c>GunClassTurret</c> and <c>TurretBuilding</c> fields, and its gunner's controller fields while
/// one mans it).
/// </summary>
internal sealed class TurretState(string key, TurretGun gun, Vector3 position, float yaw, Quaternion rotation, float mount, string? mountedOn)
{
    /// <summary>
    /// The turret's key: its building instance id (a town turret's building key).
    /// </summary>
    public readonly string Key = key;

    /// <summary>
    /// The building's gun.
    /// </summary>
    public readonly TurretGun Gun = gun;

    /// <summary>
    /// Where the building stands (moved with a carrier carrying it, docs/modding.md "Carriers").
    /// </summary>
    public Vector3 Position = position;

    /// <summary>
    /// The building's facing (radians).
    /// </summary>
    public float Yaw = yaw;

    /// <summary>
    /// The building's whole rotation, its lean included (a unit quaternion): the frame its parts turn in (<see cref="TurretRig"/>).
    /// </summary>
    public Quaternion Rotation = rotation;

    /// <summary>
    /// The <see cref="TurretFormulas.MountFactor"/> of the wall it stands on.
    /// </summary>
    public readonly float Mount = mount;

    /// <summary>
    /// The building it is mounted on (TurretBuilding <c>+0x478</c>, <c>getMountedBuilding</c>): a town turret's wall, a placed turret's container
    /// (the building whose turret node it snapped to); null for none.
    /// </summary>
    public readonly string? MountedOn = mountedOn;

    /// <summary>
    /// The collision triangles of <see cref="MountedOn"/>, read the first time a line of fire meets a building; null until then.
    /// </summary>
    public List<Vector3>? MountTriangles;

    /// <summary>
    /// The turret's roll entity, from its key.
    /// </summary>
    public readonly ulong Entity = Rng.StableHash(key) ^ 0x5475727265744755UL;

    /// <summary>
    /// The turn of its parts (radians, <c>TurretGun.Parts</c> order).
    /// </summary>
    public readonly float[] Angles = new float[gun.Parts.Count];

    /// <summary>
    /// The aim point (gun slot 5, building <c>+0x4a8</c>), set while the gun is loaded and has a target; it stays when the target goes.
    /// </summary>
    public Vector3? Aim;

    /// <summary>
    /// The largest error its parts still had to turn this tick, degrees (<c>+0x448</c>; -99 when it did not turn).
    /// </summary>
    public float Worst = -99;

    /// <summary>
    /// Harpoons loaded (the gun's <c>+0x20</c>, "current shots"; a new gun starts empty) and fired (part of the roll keys).
    /// </summary>
    public int Loaded, Shots;

    /// <summary>
    /// The gunner's controller: reloading, its time left and length, the steady-aim timer.
    /// </summary>
    public bool Reloading;

    /// <summary>
    /// The reload's time left and length, and the steady-aim timer (game seconds).
    /// </summary>
    public float ReloadLeft, ReloadTime, Steady = RangedFormulas.SteadyAim;

    /// <summary>
    /// The gunner and its target (slot and generation; -1: none).
    /// </summary>
    public int Gunner = -1, GunnerGeneration, Target = -1, TargetGeneration;

    /// <summary>
    /// The target whose engaged list the last harpoon put its gunner on (the shot handler's push), and that gunner; none once taken off.
    /// </summary>
    public CharacterId PushedOn = CharacterId.None, PushedBy = CharacterId.None;

    /// <summary>
    /// This tick's gunner efficiency e (health x power grant) and research damage multiplier.
    /// </summary>
    public float Efficiency = 1, DamageMult = 1;

    /// <summary>
    /// A gunner mans it this tick.
    /// </summary>
    public bool Manned;

    /// <summary>
    /// The last gunner (the gun's user hand <c>+0x30</c>) and its Turrets level x 0.01 (<c>+0x2c</c>), both set by gun slot 16
    /// <c>FUN_140446ef0</c> every frame the reload step runs and on each shot; kept when the gunner leaves. Only the panel reads them (not
    /// hashed; the original does not save them).
    /// </summary>
    public int User = -1, UserGeneration;

    /// <summary>
    /// The last gunner's Turrets level x 0.01 (see <see cref="User"/>).
    /// </summary>
    public float UserSkill;

    /// <summary>
    /// Puts the turret where its building stands now; its mount's collision is read again.
    /// </summary>
    public void Stand(Vector3 at, float facing, Quaternion turned)
    {
        (Position, Yaw, Rotation) = (at, facing, turned);
        MountTriangles = null;
    }

    /// <summary>
    /// Adds the gun's and its gunner's controller state (not the panel's last user).
    /// </summary>
    public void Hash(ref StateHasher h)
    {
        h.Add(Rng.StableHash(Key));
        foreach (var a in Angles) h.Add(a);
        h.Add(Aim ?? new Vector3(float.NaN));
        h.Add(Worst);
        h.Add(Loaded);
        h.Add(Shots);
        h.Add(Reloading);
        h.Add(ReloadLeft);
        h.Add(ReloadTime);
        h.Add(Steady);
        h.Add(Gunner);
        h.Add(GunnerGeneration);
        h.Add(Target);
        h.Add(TargetGeneration);
        h.Add(PushedOn);
        h.Add(PushedBy);
    }
}
