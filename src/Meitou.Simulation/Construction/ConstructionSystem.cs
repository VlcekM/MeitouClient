using System.Numerics;
using Meitou.Data;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Towns;
using TownArea = Meitou.Simulation.Locks.FixtureRegistry.TownArea;

namespace Meitou.Simulation.Construction;

/// <summary>
/// The numbers of <see cref="ConstructionSystem"/>; the engine choices where the original is Unknown say so (docs/simulation.md "Buildings").
/// </summary>
public sealed class ConstructionSettings
{
    /// <summary>
    /// The <i>Building speed</i> option (0.5 to 2): multiplies build work. Its default is Unknown; 1 is neutral.
    /// </summary>
    public float BuildingSpeed { get; init; } = 1;
    /// <summary>
    /// The footprint radius of a BUILDING record (the host knows it from the mesh); null: 0. A dismantled building's refund falls within this far
    /// (X/Z, at least 20) of its position.
    /// </summary>
    public Func<string, float>? Footprint { get; init; }
    /// <summary>
    /// The X/Z gap from a point to a site's footprint hull, 0 inside (the host knows the hull); null, or a null answer: the gap to its position
    /// (<see cref="SiteReach"/>).
    /// </summary>
    public Func<BuildSite, Vector2, float?>? EdgeGap { get; init; }
}

/// <summary>
/// Player construction (docs/simulation.md "Buildings"; the original's rules in docs/game/buildings-production.md "Construction" and
/// docs/game/ai-tasks.md "Build tasks").
/// <list type="bullet">
/// <item><b>Sites</b> (<see cref="World.Buildings"/>): <see cref="PlaceBuildings"/> creates one per plan that passes the data half of the placement
/// rules (a BUILDING, unlocked by research, not
/// too close to another faction's town); the geometric half is the host's. <see cref="CancelSite"/> removes a site with nothing delivered,
/// <see cref="PauseSite"/> sets its <c>pause</c> flag; <see cref="RenameSite"/> its custom name.</item>
/// <item><b>Builders</b>: <see cref="BuildOrder"/> (orders 2 and 95) and <see cref="DismantleOrder"/> (96) set <see cref="CharacterTask.Build"/> /
/// <see cref="CharacterTask.Dismantle"/> and
/// <see cref="CharacterCold.BuildSite"/> (an unfinished site, or a damaged complete building to repair: <see cref="BuildSite.NeedsWork"/>);
/// <c>Schedule</c> walks the character to the site (the
/// first-aid pattern), <c>SlowWorld</c> works it, all serial. At the site the builder pushes build work each tick until the site stalls
/// (<c>sum(min(delivered, required)) &lt;= progress</c>); then, if it carries a missing material, it fills the 5 s delivery bar
/// (<see cref="CharacterTask.DeliverMaterials"/>), hands over one unit per missing type, fills it again while it still carries a missing one,
/// then goes on building; empty-handed it fetches a missing
/// material (<see cref="CharacterTask.FetchMaterials"/>, task 247: <see cref="Source"/>) and comes back, or stops when there is none.</item>
/// <item><b>Work</b> per tick (<b>Verified</b>): <c>lerp(0.3, 2, engineering/100) x dt x Building speed x CONSTANTS build speed x 0.75^k</c>, k the
/// builders that have worked the site this tick
/// (capped at 15; the reset is <b>Unknown</b>, per tick is the engine reading), progress += <c>build speed mult / (1200/11)</c> x that. Dismantling:
/// <c>dt x lerp(0.05, 4, engineering/100) x 4</c> x rate
/// off the progress; at 0 the delivered materials (60 to 100 %, at least 1 each) fall on the ground, one item per unit.</item>
/// <item><b>Engineer job</b> (125, run by the production system's job lists): <see cref="EngineerWork"/> picks the best-scoring unpaused site,
/// or a door of a complete one that needs repair (<c>max(2 (1 - d^2/9000^2), 0.0001) / (n + 1)</c>, n builders on it), skipping a stalled site
/// the character carries nothing for and no material source can feed; <see cref="StartBuilding"/> sends the character there.</item>
/// </list>
/// Placed after the carry system and before combat. Everything here is serial and reads only the world's state and the command order.
/// </summary>
public sealed class ConstructionSystem : ITickSystem, ITaskOwner, ITaskHandler, IOrderOwner
{
    #region State and wiring

    /// <summary>
    /// The delivery bar fills at this much per second (<b>Verified</b>, <c>Task_AddMaterialsToBuilding</c>: 5 s).
    /// </summary>
    public const float BarRate = 0.2f;

    /// <summary>
    /// The 0.75 falloff counter is capped at this (<b>Verified</b>); above <see cref="CounterRestart"/> it restarts at 0.
    /// </summary>
    public const int CounterCap = 15, CounterRestart = 100;

    /// <summary>
    /// A fetch takes at most this many units from a building (<b>Verified</b>, <c>Task_EmptyMachine_BuildMats</c> slot 5 <c>FUN_1403411c0</c>).
    /// </summary>
    public const int PickupUnits = 2;

    /// <summary>
    /// Buildings holding materials count within this squared distance of the builder (about 6517; <b>Verified</b>, <c>FUN_14059d000</c>: the AI's
    /// default range mode 2, docs/game/buildings-production.md "Material delivery").
    /// </summary>
    public const float SourceRangeSquared = 4.246733e7f;

    /// <summary>
    /// The builder's line when a building to take apart still holds furniture.
    /// </summary>
    public const string FurnitureFirst = "I have to dismantle the furniture first.";

    /// <summary>
    /// The builder's line when a building to take apart still has buildings mounted on it.
    /// </summary>
    public const string UnmountFirst = "I have to unmount the buildings first.";

    /// <summary>
    /// The 0.75 falloff of each counter value: 0.75^k by repeated multiplication, so the factor never depends on a library's pow.
    /// </summary>
    static readonly float[] Falloff = BuildFalloff();

    /// <summary>
    /// The game data: the buildings' records.
    /// </summary>
    readonly GameDatabase _db;

    /// <summary>
    /// The game's constants.
    /// </summary>
    readonly GameConstants _constants;

    /// <summary>
    /// Makes the materials a dismantling refunds.
    /// </summary>
    readonly ItemFactory _items;

    /// <summary>
    /// The XP building and dismantling gain.
    /// </summary>
    readonly XpService _xp;

    /// <summary>
    /// The towns a placement is tested against, as last made (<see cref="LevelTowns"/>).
    /// </summary>
    IReadOnlyList<PlacementTown> _towns;

    /// <summary>
    /// The <see cref="PopulationData.SitesVersion"/> <see cref="_towns"/> was made at.
    /// </summary>
    int _townsVersion;

    /// <summary>
    /// The one way to read the level's towns a placement is tested against: made again once a town's version or owner changed.
    /// </summary>
    IReadOnlyList<PlacementTown> LevelTowns
    {
        get
        {
            if (_data is not null && _townsVersion != _data.SitesVersion) RefreshTowns();
            return _towns;
        }
    }

    /// <summary>
    /// The player faction's record id (empty: none).
    /// </summary>
    readonly string _playerFactionId;

    /// <summary>
    /// The level buildings' ids a new site's id skips (null: no level data).
    /// </summary>
    readonly LevelBuildingIds? _levelIds;

    /// <summary>
    /// The population data used to resolve static towns for admin town-expansion placements (null when constructed without it).
    /// </summary>
    readonly PopulationData? _data;

    /// <summary>
    /// The build data of each record, by record id (null: not a BUILDING); derived from the data.
    /// </summary>
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, BuildingBuildData?> _buildData = new(StringComparer.Ordinal);

    /// <summary>
    /// A wall subsection (short piece, connector, wedge) to the BUILDINGs that list it in <c>wall subsections</c> (built on first use).
    /// </summary>
    Dictionary<string, List<string>>? _sectionOf;

    /// <summary>
    /// Some character may still hold a site that is gone (the sweep in Schedule ends its task).
    /// </summary>
    bool _sweep;
    /// <summary>
    /// The search for the player's home building, run at each serial step's start (<see cref="PlayerHome.Find"/>).
    /// </summary>
    readonly PlayerHome _home = new();

    /// <summary>
    /// BuildingFunction 19 SHELL_WITH_INTERIOR (a house): its functionality's <c>function</c>.
    /// </summary>
    const int ShellWithInterior = 19;

    /// <summary>
    /// Whether each BUILDING record is a shell with interior, by record id (<see cref="IsShell"/>).
    /// </summary>
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _shells = new(StringComparer.Ordinal);

    /// <summary>
    /// A construction system on the game data and the towns placements are tested against.
    /// </summary>
    public ConstructionSystem(GameDatabase db, GameConstants constants, BodyOptions options, ItemFactory items, IReadOnlyList<PlacementTown> towns,
        string playerFactionId, ConstructionSettings? settings = null)
    {
        this._db = db;
        this._constants = constants;
        this._items = items;
        this._towns = towns;
        this._playerFactionId = playerFactionId;
        Settings = settings ?? new ConstructionSettings();
        _xp = new XpService(constants, options);
    }

    /// <summary>
    /// A construction system on the population's data (its sites as the towns).
    /// </summary>
    public ConstructionSystem(PopulationData data, ConstructionSettings? settings = null)
        : this(data.Db, data.Bodies.Constants, data.BodyOptions, data.Items, TownsOf(data),
            data.PlayerFaction >= 0 ? data.FactionRecord(data.PlayerFaction).Id : "", settings)
    {
        _data = data;
        _levelIds = data.LevelBuildingIds;
    }

    /// <summary>
    /// The settings (the defaults when none were given).
    /// </summary>
    public ConstructionSettings Settings { get; }

    /// <summary>
    /// The game's constants.
    /// </summary>
    public GameConstants Constants => _constants;

    /// <summary>
    /// Builds <see cref="Falloff"/>.
    /// </summary>
    static float[] BuildFalloff()
    {
        var table = new float[CounterCap + 1];
        float f = 1;
        for (int k = 0; k <= CounterCap; k++, f *= 0.75f) table[k] = f;
        return table;
    }

    /// <summary>
    /// The population's sites as placement towns.
    /// </summary>
    static List<PlacementTown> TownsOf(PopulationData data)
    {
        var list = new List<PlacementTown>(data.Sites.Count);
        foreach (var site in data.Sites) list.Add(new PlacementTown(site.Town, new Vector2(site.Position.X, site.Position.Z)));
        return list;
    }

    /// <summary>
    /// <paramref name="research"/> allows a plan: its record is offered (<see cref="ResearchState.Offered(bool, bool)"/>, with the copper drills
    /// and the stock town buildings Meitou added as <paramref name="world"/>'s switches say), or it is a wall subsection of an unlocked BUILDING (a
    /// wall line lays those pieces; no research enables them, docs/game/buildings-production.md "Walls") of an offered one.
    /// </summary>
    bool Unlocked(ResearchState research, string record, World world)
    {
        if (research.Offered(world.CopperDrills, world.StockBuildings).Contains(record)) return true;
        if (_sectionOf is null)
        {
            _sectionOf = new(StringComparer.Ordinal);
            foreach (var r in _db.OfType(Meitou.Data.Fcs.FcsRecordType.Building))
            {
                foreach (var s in r.GetReferences("wall subsections"))
                    (_sectionOf.TryGetValue(s.TargetStringId, out var owners) ? owners : _sectionOf[s.TargetStringId] = []).Add(r.StringId);
            }
        }

        var offered = research.Offered(world.CopperDrills, world.StockBuildings);
        return _sectionOf.TryGetValue(record, out var masters) && masters.Exists(offered.Contains);
    }

    /// <summary>
    /// Whether a BUILDING record is a shell with interior (its functionality's <c>function</c> 19); read once.
    /// </summary>
    bool IsShell(string record) => _shells.GetOrAdd(record, static (id, db) =>
    {
        return db.Find(id) is { } r && TownBuildings.FunctionOf(db, r, []) is { } f && f.GetInt("function") == ShellWithInterior;
    }, _db);

    /// <summary>
    /// The build data of a BUILDING record (null for any other record); read once.
    /// </summary>
    public BuildingBuildData? Data(string record) => _buildData.GetOrAdd(record, static (id, system) => system.ReadData(id), this);

    /// <summary>
    /// <see cref="Data"/>'s first read of a record.
    /// </summary>
    BuildingBuildData? ReadData(string record) =>
        _db.Find(record) is { Type: Meitou.Data.Fcs.FcsRecordType.Building } r ? BuildingBuildData.From(r) : null;

    #endregion

    #region Orders

    /// <summary>
    /// The progress an upgrade keeps at most, and a downgrade (material units; <b>Verified</b>, Building slots 75 / 76 cap +0x164 at 50 / 80).
    /// </summary>
    public const float UpgradeProgressCap = 50, DowngradeProgressCap = 80;


    /// <summary>
    /// Whether the player may order work on a site (the build verb, <c>FUN_1407a6bc0</c>, Verified): its own (<paramref name="own"/>), and any
    /// other faction's that is unfinished and standing; a destroyed site of another faction has no menu. The order and the work test no owner in
    /// the original (docs/game/ui-input.md, Verified), so the work is as for an own site.
    /// </summary>
    static bool MayBeBuilt(BuildSite site, bool own) => own || !site.Complete && !site.Destroyed;

    /// <summary>
    /// Gives the build order (row 2) on a site that needs work and may be built by <paramref name="faction"/> (the ordering seat's) to each
    /// character named.
    /// </summary>
    void OrderBuild(World world, IReadOnlyList<CharacterId> who, BuildSite? target, bool queued, int faction)
    {
        // Build and Repair are both Task_Build: an unfinished site is built, a damaged one (progress below its target) repaired; a whole building has
        // nothing to do.
        if (target is not { NeedsWork: true } site || !MayBeBuilt(site, world.Players.MayRepair(faction, site.Owner))) return;
        var table = world.Characters;
        foreach (var id in who)
            if (table.TryResolveNext(id, out int slot)) PlayerOrders.Give(world, slot, new OrderEntry(TaskType.Build, this) { Site = site.Id }, queued);
    }

    /// <summary>
    /// The site orders: building 2 (a site of the player's that needs work), repairing 95 (a door of the player's that needs work) and demolishing 96
    /// (a whole building of the player's that nothing blocks); else the order leaves the queue. Any character that can work (<see cref="Able"/>), and
    /// for 2 has a working arm (state 38): the order and <c>Task_Build</c> test no owner or faction (docs/game/ui-input.md, <b>Verified</b>), the
    /// site's town is its own and the materials come from the builder's faction's stores (<see cref="Source"/>).
    /// </summary>
    OrderCheck IOrderOwner.CanRun(World world, int slot, OrderEntry order)
    {
        var cold = world.Characters.Cold(slot)!;
        var reg = world.Buildings;
        if (order.Row == TaskType.JobBuilder) return EngineerEntryCheck(world, slot, cold);
        if (order.Site is not { } id) return OrderCheck.Gone;
        switch (order.Row)
        {
            case TaskType.Repair:
                if (world.Fixtures.Find(id) is not { Kind: Locks.FixtureKind.Door } door || !world.Players.MayRepair(WorkOwner(cold), door.Owner)
                    || !DoorNeedsWork(door))
                    return OrderCheck.Gone;

                return Able(cold) ? OrderCheck.Run : OrderCheck.Blocked();
            case TaskType.Dismantle:
                if (reg.Find(id) is not { LevelPlacement: null } doomed || !world.Players.IsPlayed(doomed.Owner)
                    || !CanDismantleSite(world, doomed, cold))
                    return OrderCheck.Gone;

                // the builder says it (a bark), as the task's first update does
                if (Blocker(reg, doomed) is { } refusal) return OrderCheck.Blocked(Loc.Tr(refusal));
                return Able(cold) ? OrderCheck.Run : OrderCheck.Blocked();
            default:
                if (reg.Find(id) is not { NeedsWork: true } site || !MayBeBuilt(site, world.Players.MayRepair(WorkOwner(cold), site.Owner)))
                    return OrderCheck.Gone;
                return Able(cold) && HasWorkingArm(cold) && !NoRoomToFetch(world, slot, cold, site) ? OrderCheck.Run : OrderCheck.Blocked();
        }
    }

    /// <summary>
    /// Starts the order's task: a build (a stalled site with no materials to be had gets the builder's complaint), else the dismantle or repair; a
    /// loaded 125 entry builds the site its finder picks (<see cref="StartEngineerEntry"/>).
    /// </summary>
    void IOrderOwner.Start(World world, int slot, OrderEntry order)
    {
        if (order.Row == TaskType.JobBuilder)
        {
            StartEngineerEntry(world, slot);
            return;
        }

        if (order.Row != TaskType.Build)
        {
            Start(world, slot, new TaskRequest(order.Row == TaskType.Dismantle ? CharacterTask.Dismantle : CharacterTask.Build, order.Row,
                TaskSource.Order) { Site = order.Site });
            return;
        }

        var site = world.Buildings.Find(order.Site!)!;
        var cold = world.Characters.Cold(slot)!;
        if (site.LevelPlacement is not null) Touch(world, site);
        if (Stalled(world, site) && !Carries(cold, site) && Source(world, slot, cold, site, ignoreClaims: true) is null)
            world.Bark(world.Characters.IdOf(slot), MissingLine(world, site));

        Start(world, slot, new TaskRequest(CharacterTask.Build, TaskType.Build, TaskSource.Order) { Site = site.Id });
    }

    /// <summary>
    /// Applies the player's building commands in order (<see cref="Apply"/>).
    /// </summary>
    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        foreach (var command in commands) Apply(world, command);
    }

    /// <summary>
    /// Remove at most one abandoned ruin each second, children first. Wall removal also takes its pieces, so scan before mutating.
    /// </summary>
    internal void CheckExpiry(World world, long now)
    {
        double gameHours = world.GameHours;
        List<BuildSite>? expired = null;
        HashSet<string>? parents = null;
        bool ruinSelected = false;
        foreach (var site in world.Buildings.All)
        {
            var deadline = SiteLifetime.Evaluate(world, site, Data(site.Record), now, gameHours);
            if (deadline.UnixSeconds != site.ExpiryUnixSeconds || deadline.GameHours != site.ExpiryGameHours)
            {
                site.ExpiryUnixSeconds = deadline.UnixSeconds;
                site.ExpiryGameHours = deadline.GameHours;
                world.Buildings.Touch(site);
            }

            bool dueUnix = deadline.UnixSeconds > 0 && deadline.UnixSeconds <= now;
            bool dueHours = deadline.GameHours > 0 && deadline.GameHours <= gameHours;
            if ((!dueUnix && !dueHours) || deadline.Abandoned && ruinSelected) continue;
            if (site.Carried is not null || site.Hibernated) continue;
            if (Occupied(world, site) || RentalRefusal(world, site.Id) is not null) continue;
            parents ??= world.Buildings.All
                .Select(child => child.Container)
                .OfType<string>()
                .ToHashSet(StringComparer.Ordinal);
            if (parents.Contains(site.Id)) continue;

            (expired ??= []).Add(site);
            ruinSelected |= deadline.Abandoned;
        }

        if (expired is null) return;

        foreach (var site in expired)
            if (world.Buildings.Find(site.Id) == site) Remove(world, site);
    }

    /// <summary>
    /// An expired bed waits for its last occupant to get up, including a sleeper held offline.
    /// </summary>
    static bool Occupied(World world, BuildSite site)
    {
        foreach (var fixture in world.Fixtures.OfBuilding(site.Id))
            if (Locks.FixtureRegistry.HeldCount(world.Characters, fixture) > 0) return true;

        return false;
    }

    /// <summary>
    /// Applies one command, as its seat's faction (a seat not at the world gives none): placing, building and repair orders, dismantling,
    /// cancelling, upgrades and downgrades, then the settings (<see cref="ApplySetting"/>).
    /// </summary>
    void Apply(World world, SimCommand command)
    {
        if (world.Players.SeatOf(command) is not { } seat) return;

        int faction = seat.Faction.Index;
        var reg = world.Buildings;
        if (RentedOut(world, command)) return;

        switch (command)
        {
            case PlaceBuildings place:
                PlaceAll(world, place, faction, seat);
                break;
            case BuildOrder order when world.Fixtures.Find(order.Site) is { Kind: Locks.FixtureKind.Door } door:
                RepairDoor(world, order, door, faction);
                break;
            case BuildOrder order:
                OrderBuild(world, world.Ordered(order, order.Characters), Root(reg, reg.Find(order.Site)), order.Queued, faction);
                break;
            case DismantleOrder order:
                OrderDismantle(world, order, faction);
                break;
            case ConfirmDismantle confirm:
                if (Root(reg, reg.Find(confirm.Site)) is { LevelPlacement: null, TownBuilt: false } doomed && doomed.Owner == faction)
                    DismantleAtOnce(world, doomed);
                else world.SystemOf<PopulationSystem>()?.DismantleCamp(world, confirm.Site, faction);

                break;
            case CancelSite cancel:
                if (Root(reg, reg.Find(cancel.Site)) is not { Complete: false, LevelPlacement: null, TownBuilt: false } cancelled
                    || cancelled.Owner != faction)
                    break;
                if (cancelled.Deliverable > 0) world.Post(command, "Dismantle it to get the materials back.");
                else Remove(world, cancelled);
                break;
            case UpgradeSite up:
                if (reg.Find(up.Site) is { } picked) Upgrade(world, WallOf(reg, picked), faction);
                break;
            case DowngradeSite down:
                if (reg.Find(down.Site) is { LevelPlacement: null } downgraded && CanDowngrade(world, downgraded, faction) is { } lower)
                    Swap(world, downgraded, lower, DowngradeProgressCap, upgrade: false);

                break;
            case MoveBuilding move:
                RelocateSite(world, move.Site, move.Position, move.Rotation, move.Floor, move.Parent, move.Outside, faction, admin: false);
                break;
            case DebugMoveBuilding editorMove:
                RelocateSite(world, editorMove.Site, editorMove.Position, editorMove.Rotation, editorMove.Floor, editorMove.Parent,
                    editorMove.Outside, faction, admin: true);
                break;
            case DismantleStashCommand stash:
                DismantleStash.Apply(world, _items, stash);
                break;
            case DebugPlacePlayerBuildings editorPlace:
                PlaceEditorSites(world, editorPlace, faction, seat);
                break;
            case DebugRemovePlayerBuilding editorRemove:
                RemoveEditorSite(world, editorRemove);
                break;
            default:
                ApplySetting(world, command, faction);
                break;
        }
    }

    /// <summary>
    /// Places the plans, gives the walls their town and attaches them, reassesses once with the last placed building's town, then orders the selection to build the last
    /// building placed. The sites are <paramref name="faction"/>'s, the placing seat's.
    /// </summary>
    void PlaceAll(World world, PlaceBuildings place, int faction, PlayerSeat? seat)
    {
        var reg = world.Buildings;
        var placed = new List<BuildSite>(place.Plans.Count);
        foreach (var plan in place.Plans)
            if (Place(world, plan, faction, seat) is { } site) placed.Add(site);

        Settle(world, placed, faction, seat);

        // Confirm ends by sending the selection to build the last building created (FUN_1404d72a0: order 2 through FUN_1407f9e20, Shift ignored).
        if (placed.Count > 0) OrderBuild(world, world.Ordered(place, []), Root(reg, placed[^1]), queued: false, faction);
    }

    /// <summary>
    /// Whether <paramref name="q"/> is finite and long enough to normalise into a rotation.
    /// </summary>
    static bool SoundRotation(Quaternion q) =>
        float.IsFinite(q.X) && float.IsFinite(q.Y) && float.IsFinite(q.Z) && float.IsFinite(q.W) && q.LengthSquared() > 1e-6f;

    /// <summary>
    /// Moves one site in place, with its machine and its fixtures.
    /// </summary>
    static void RelocateOne(World world, BuildSite site, Vector3 pos, Quaternion rot, int floor, string? parent, bool outside)
    {
        site.Relocate(pos, rot, floor, parent, outside);
        if (world.Machines.Find(site.Id) is { } machine) machine.MoveTo(pos);
        world.Fixtures.RelocateBuilding(site);
    }

    /// <summary>
    /// Relocates an already-placed non-level building or furniture piece in place (<see cref="MoveBuilding"/>, or <see cref="DebugMoveBuilding"/>
    /// with <paramref name="admin"/> set), keeping its construction progress, machine inventory and fixture locks intact while carrying any parented
    /// or mounted child sites along by the same rigid transform and updating the host's runtime geometry, rooms, fixtures and navmesh via
    /// <see cref="BuildingRegistry.Changed"/>. A wall's short pieces, connectors and wedges stay where they are, and a piece moves alone, as in the
    /// original's level editor (<b>Verified</b> in 1.0.68: a short dragged away left its wall and the other shorts standing, and the wall dragged
    /// away left its shorts); the wall links round it are then made again (<see cref="Rejoin"/>, an engine choice).
    /// </summary>
    void RelocateSite(World world, string siteId, Vector3 position, Quaternion rotation, int floor, string? parent, bool outside, int faction,
        bool admin)
    {
        if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z)) return;
        if (world.Buildings.Find(siteId) is not { LevelPlacement: null } site) return;
        if (site.Hibernated || site.Carried is not null) return;
        if (!admin && (site.Owner != faction || site.Destroyed || ForeignParent(world, parent, position, faction))) return;

        if (!admin)
        {
            bool clans = world.Players.Mode == PlayerMode.FreeClans;
            var fail = Data(site.Record) is { } data
                ? GroundBlock(world, data, position, faction, parent is not null, checkTowns: clans)
                : PlacementFailure.None;
            if (fail != PlacementFailure.None)
            {
                world.PostAbout(faction, PlacementRules.Message(fail));
                return;
            }
        }

        var oldPos = site.Position;
        var oldRot = SoundRotation(site.Rotation) ? Quaternion.Normalize(site.Rotation) : Quaternion.Identity;
        var rot = SoundRotation(rotation) ? Quaternion.Normalize(rotation) : Quaternion.Identity;
        var deltaRot = Quaternion.Normalize(rot * Quaternion.Inverse(oldRot));

        RelocateOne(world, site, position, rot, floor, parent, outside);

        // Carry furniture, lights and turrets parented inside or mounted on this building along by the same rigid transform.
        if (position != oldPos || rot != oldRot)
        {
            RelocateChildren(world, site.Id, oldPos, position, deltaRot);
            Rejoin(world.Buildings, site);
        }

        world.Buildings.Changed();
    }

    /// <summary>
    /// Whether <paramref name="site"/> is attached to <paramref name="parentId"/> as indoor/rooftop furniture or a mounted turret.
    /// </summary>
    static bool AttachedTo(BuildSite site, string parentId) =>
        string.Equals(site.Parent, parentId, StringComparison.Ordinal)
        || string.Equals(site.MountedOn, parentId, StringComparison.Ordinal);

    /// <summary>
    /// The wall links round a moved wall site made again by the rule a load uses (<see cref="Saving.BuildingSave"/> runs <see cref="AttachWalls"/>
    /// over every site, the links being unsaved), so the session agrees with the next load: the site's own link and its pieces' links are dropped,
    /// then every unlinked piece looks for a wall where it now stands, taking that wall's share of progress as on a load. A piece moved away so no
    /// longer takes its old wall's work, orders or removal, and a piece moved onto another wall joins it (engine choice). Runs once per committed
    /// move of a wall (level editor only); nothing for a site that is not a wall.
    /// </summary>
    void Rejoin(BuildingRegistry reg, BuildSite site)
    {
        if (!IsWall(site)) return;
        site.WallParent = null;
        foreach (var c in reg.PiecesOf(site.Id)) c.WallParent = null;
        AttachWalls(reg, Data, reg.All.ToList());
    }

    /// <summary>
    /// Rigid-transforms every non-level, uncarried child site parented to or mounted on <paramref name="rootId"/> (transitively, cycle-safe),
    /// keeping its machine and fixtures aligned with its parent building's move.
    /// </summary>
    static void RelocateChildren(World world, string rootId, Vector3 oldRootPos, Vector3 newRootPos, Quaternion deltaRot)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal) { rootId };
        var frontier = new Queue<BuildSite>();
        EnqueueAttached(world, rootId, visited, frontier);
        while (frontier.Count > 0)
        {
            var child = frontier.Dequeue();
            RelocateChild(world, child, oldRootPos, newRootPos, deltaRot, child.Parent);
            EnqueueAttached(world, child.Id, visited, frontier);
        }
    }

    /// <summary>
    /// Rigid-transforms every non-level, uncarried child site parented to or mounted on level building <paramref name="fromKey"/> (matching either
    /// full building keys or bare instance ids via <see cref="TownLookup.ContainerKeyOf"/>) and transitively their own children. Re-keys
    /// <see cref="BuildSite.Parent"/> to <paramref name="toKey"/> (or <paramref name="toInstanceId"/> when bare) if the level building moved across
    /// zones.
    /// </summary>
    internal static void RelocateLevelChildren(World world, string fromKey, string toKey, string fromInstanceId, string toInstanceId,
        Vector3 oldRootPos, Vector3 newRootPos, Quaternion deltaRot)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var nested = new Queue<BuildSite>();
        bool moved = false;
        foreach (var site in world.Buildings.All)
        {
            if (site.LevelPlacement is not null || site.Destroyed || site.Carried is not null) continue;
            if (!string.Equals(TownLookup.ContainerKeyOf(world, site), fromKey, StringComparison.Ordinal)) continue;
            if (!visited.Add(site.Id)) continue;

            string? parent = RemapLevelParent(site.Parent, fromKey, toKey, fromInstanceId, toInstanceId);
            RelocateChild(world, site, oldRootPos, newRootPos, deltaRot, parent);
            EnqueueAttached(world, site.Id, visited, nested);
            moved = true;
        }

        if (!moved) return;

        while (nested.Count > 0)
        {
            var child = nested.Dequeue();
            RelocateChild(world, child, oldRootPos, newRootPos, deltaRot, child.Parent);
            EnqueueAttached(world, child.Id, visited, nested);
        }

        world.Buildings.Changed();
    }

    /// <summary>
    /// Applies a parent building's rigid transform to one child site, updating its parent reference to <paramref name="parent"/>.
    /// </summary>
    static void RelocateChild(World world, BuildSite child, Vector3 oldRootPos, Vector3 newRootPos, Quaternion deltaRot, string? parent)
    {
        var childPos = newRootPos + Vector3.Transform(child.Position - oldRootPos, deltaRot);
        var childRot = SoundRotation(child.Rotation)
            ? Quaternion.Normalize(deltaRot * Quaternion.Normalize(child.Rotation))
            : deltaRot;
        RelocateOne(world, child, childPos, childRot, child.Floor, parent, child.Outside);
    }

    /// <summary>
    /// Updates a child site's <see cref="BuildSite.Parent"/> when its host level building moved across zones, keeping full-key vs bare-id form.
    /// </summary>
    static string? RemapLevelParent(string? parent, string fromKey, string toKey, string fromInstanceId, string toInstanceId)
    {
        if (parent is null || string.Equals(fromKey, toKey, StringComparison.Ordinal)) return parent;
        if (string.Equals(parent, fromKey, StringComparison.Ordinal)) return toKey;
        if (string.Equals(parent, fromInstanceId, StringComparison.Ordinal)) return toInstanceId;
        return parent;
    }

    /// <summary>
    /// Queues the player sites (not level ones, destroyed or carried) attached to <paramref name="parentId"/> that <paramref name="visited"/> has not
    /// seen yet.
    /// </summary>
    static void EnqueueAttached(World world, string parentId, HashSet<string> visited, Queue<BuildSite> frontier)
    {
        foreach (var c in world.Buildings.All)
        {
            if (c.LevelPlacement is not null || c.Destroyed || c.Carried is not null || !AttachedTo(c, parentId)) continue;
            if (visited.Add(c.Id)) frontier.Enqueue(c);
        }
    }

    /// <summary>
    /// A code mod's buildings for the player's faction (engine API, not in the original): a site for each plan, in order, as build mode's Confirm
    /// makes them (<see cref="PlaceBuildings"/>: the same town block, the same player town or new outpost, walls joined, the town reassessed once),
    /// without research's gate, without a message and without sending anyone to build. <paramref name="complete"/> makes every site standing
    /// already: built to its target with all its materials delivered (as a saved complete building is, so dismantling it refunds them), with no
    /// "construction complete" message; else each waits for builders as a placed ghost does. The game gives a standing site its doors, beds,
    /// seats and machine on its next step. Furniture goes inside a building by a plan whose <see cref="PlannedBuilding.Parent"/> is that
    /// building's site id, so place the building first and its furniture in a second call; the position is absolute, and nothing checks that it
    /// lies inside. A plan's <see cref="PlannedBuilding.BoundsSize"/> moves a new outpost's centre as a ghost's does (zero: the building's
    /// position). Returns the sites in plan order (<see cref="BuildSite.Id"/> for <c>SetSquadHome</c> or a parent, <see cref="BuildSite.Town"/>
    /// for <see cref="BuildingRegistry.FindTown"/>), null for a plan refused: a record that is not a BUILDING, a position that is not finite, too
    /// close to a town (<see cref="PlacementRules.TownBlock"/>) or in another player's faction's building, and every plan when the world has no
    /// player faction or during the parallel phase. Serial phases and <see cref="IWorldReady"/>; costs as much as build mode's Confirm.
    /// </summary>
    public BuildSite?[] PlaceSites(World world, IReadOnlyList<PlannedBuilding> plans, bool complete)
    {
        var sites = new BuildSite?[plans.Count];
        int faction = world.Player.Faction;
        if (world.Characters.Phase == TablePhase.Parallel || faction < 0) return sites;

        var placed = new List<BuildSite>(plans.Count);
        for (int i = 0; i < plans.Count; i++)
        {
            var plan = plans[i];
            if (!float.IsFinite(plan.Position.X) || !float.IsFinite(plan.Position.Y) || !float.IsFinite(plan.Position.Z)) continue;
            if (Data(plan.Record) is not { } data || Blocked(world, data, plan, faction) != PlacementFailure.None) continue;

            sites[i] = NewSite(world, plan, data, complete, faction);
            placed.Add(sites[i]!);
        }

        Settle(world, placed, faction);
        return sites;
    }

    /// <summary>
    /// Places unowned/public buildings (<see cref="BuildSite.Owner"/> = -1, <see cref="BuildSite.TownBuilt"/> = true) for server/admin/mod town
    /// facilities (such as public terminals in NPC towns), bypassing the player town-exclusion check while still validating coordinates and building
    /// records. Serial phases and <see cref="IWorldReady"/> only; never creates or refits a player outpost.
    /// </summary>
    public BuildSite?[] PlacePublicSites(World world, IReadOnlyList<PlannedBuilding> plans, bool complete = true)
    {
        var sites = new BuildSite?[plans.Count];
        if (world.Characters.Phase == TablePhase.Parallel) return sites;

        var placed = new List<BuildSite>(plans.Count);
        var population = _data ?? world.SystemOf<PopulationSystem>()?.Data;
        for (int i = 0; i < plans.Count; i++)
        {
            var plan = plans[i];
            if (!float.IsFinite(plan.Position.X) || !float.IsFinite(plan.Position.Y) || !float.IsFinite(plan.Position.Z)) continue;
            if (Data(plan.Record) is not { } data) continue;

            int townSiteIndex = NearestStaticTown(population, plan.Position);
            var levelTown = population is not null && (uint)townSiteIndex < (uint)population.Sites.Count
                ? population.Sites[townSiteIndex].Town
                : null;
            sites[i] = NewSite(world, plan, data, complete, -1, assignTown: false, destroyed: plan.Destroyed,
                townBuilt: true, townSiteIndex: townSiteIndex, levelTown: levelTown);
            placed.Add(sites[i]!);
        }

        if (placed.Count > 0) AttachWalls(world.Buildings, Data, placed);
        return sites;
    }

    /// <summary>
    /// Level editor placements (<see cref="DebugPlacePlayerBuildings"/>): creates normal plans as player sites settled into outposts, and
    /// <see cref="PlannedBuilding.TownOwned"/> plans as static-town-owned expansion sites (<see cref="BuildSite.TownBuilt"/>) without creating or
    /// refitting a player outpost.
    /// </summary>
    void PlaceEditorSites(World world, DebugPlacePlayerBuildings place, int faction, PlayerSeat? seat)
    {
        if (faction < 0) return;

        var normal = new List<BuildSite>();
        var townPlaced = new List<BuildSite>();
        var population = _data ?? world.SystemOf<PopulationSystem>()?.Data;
        foreach (var plan in place.Plans)
        {
            if (!float.IsFinite(plan.Position.X) || !float.IsFinite(plan.Position.Y) || !float.IsFinite(plan.Position.Z)) continue;
            if (Data(plan.Record) is not { } data) continue;

            if (plan.TownOwned) townPlaced.Add(NewTownSite(world, plan, data, faction, population));
            else normal.Add(NewSite(world, plan, data, complete: !plan.Destroyed, faction, destroyed: plan.Destroyed, seat: seat));
        }

        if (normal.Count > 0) Settle(world, normal, faction, seat);
        if (townPlaced.Count > 0) AttachWalls(world.Buildings, Data, townPlaced);
    }

    /// <summary>
    /// Rebuild the static town limits used to authorize construction after a town expands.
    /// </summary>
    internal void RefreshTowns()
    {
        if (_data is null) return;

        _townsVersion = _data.SitesVersion;
        _towns = TownsOf(_data);
    }

    /// <summary>
    /// Preserve homes with a clan owner, contents or attached improvements when an administrator lowers the Hub tier.
    /// </summary>
    internal bool WithdrawHome(World world, TownSite site, BuildSite house)
    {
        if (_data is null || house.Owner != _data.FactionOfSite(site.Index) || world.Players.IsPlayed(house.Owner)) return false;
        if (world.Fixtures.HasContents(house.Id) || world.Buildings.All.Any(b => b.Container == house.Id)) return false;

        Remove(world, house);
        world.Buildings.Touch();
        return true;
    }

    /// <summary>
    /// A completed, purchasable town house. An adjacent settlement cannot receive a project house.
    /// </summary>
    internal bool AddTownHome(World world, TownSite site, PlannedBuilding plan)
    {
        if (_data is null || NearestStaticTown(_data, plan.Position) != site.Index || Data(plan.Record) is not { } data) return false;

        NewTownSite(world, plan, data, _data.FactionOfSite(site.Index), _data);
        return true;
    }

    /// <summary>
    /// Creates an admin-placed town expansion site owned by the nearest static town's faction (falling back to <paramref name="fallbackFaction"/>)
    /// without assigning it to or creating a player outpost.
    /// </summary>
    BuildSite NewTownSite(World world, PlannedBuilding plan, BuildingBuildData data, int fallbackFaction, PopulationData? population)
    {
        int townSiteIndex = NearestStaticTown(population, plan.Position);
        int owner = population is not null && townSiteIndex >= 0 ? population.FactionOfSite(townSiteIndex) : -1;
        if (owner < 0) owner = fallbackFaction;

        var levelTown = population is not null && (uint)townSiteIndex < (uint)population.Sites.Count
            ? population.Sites[townSiteIndex].Town
            : null;
        return NewSite(world, plan, data, complete: !plan.Destroyed, owner, assignTown: false, destroyed: plan.Destroyed, townBuilt: true,
            townSiteIndex: townSiteIndex, levelTown: levelTown);
    }

    /// <summary>
    /// The index in <see cref="PopulationData.Sites"/> of the nearest static town (excluding nests, nest markers and null towns) by horizontal
    /// distance; -1 when there is none.
    /// </summary>
    internal static int NearestStaticTown(PopulationData? data, Vector3 position)
    {
        if (data is null) return -1;

        int best = -1;
        float bestD2 = float.MaxValue;
        for (int i = 0; i < data.Sites.Count; i++)
        {
            var site = data.Sites[i];
            if (site.Town.Type is TownType.Nest or TownType.NestMarker or TownType.Null) continue;

            float d2 = DistanceXzSquared(site.Position, position);
            if (d2 < bestD2) (best, bestD2) = (site.Index, d2);
        }

        return best;
    }

    /// <summary>
    /// Level editor right-click clear on a non-level site (<see cref="DebugRemovePlayerBuilding"/>): removes the site, all attached wall pieces
    /// (<see cref="BuildSite.WallParent"/>) and all nested children (furniture, mounted turrets) at once without material refunds. A wall's short
    /// piece, connector or wedge goes by itself, as the editor selects and moves it by itself.
    /// </summary>
    void RemoveEditorSite(World world, DebugRemovePlayerBuilding remove)
    {
        var reg = world.Buildings;
        if (reg.Find(remove.Site) is not { LevelPlacement: null } doomed) return;

        var toRemove = EditorRemovalSites(reg, doomed);
        for (int i = toRemove.Count - 1; i >= 0; i--) Remove(world, toRemove[i]);
        reg.Touch();
    }

    /// <summary>
    /// Collects <paramref name="doomed"/> together with all attached wall pieces (<see cref="BuildSite.WallParent"/>) and nested children
    /// (<see cref="BuildSite.Container"/>) that <see cref="RemoveEditorSite"/> deletes.
    /// </summary>
    internal static List<BuildSite> EditorRemovalSites(BuildingRegistry reg, BuildSite doomed)
    {
        var pending = new Queue<BuildSite>();
        var toRemove = new List<BuildSite>();
        var seen = new HashSet<string>(StringComparer.Ordinal) { doomed.Id };
        pending.Enqueue(doomed);
        while (pending.Count > 0)
        {
            var current = pending.Dequeue();
            toRemove.Add(current);
            foreach (var child in reg.All)
            {
                if ((child.Container == current.Id || child.WallParent == current.Id) && seen.Add(child.Id)) pending.Enqueue(child);
            }
        }

        return toRemove;
    }

    /// <summary>
    /// Settles a batch of new sites into towns: queued walls take their town, every site its final town, walls are joined, and each touched player
    /// town is reassessed once (FUN_1404d72a0).
    /// </summary>
    void Settle(World world, List<BuildSite> placed, int faction, PlayerSeat? seat = null)
    {
        TownForWalls(world, placed, faction, seat);
        AssignFinalTowns(world, placed);
        AttachWalls(world.Buildings, Data, placed);
        if (placed.Count == 0) return;

        HashSet<int>? reassessed = null;
        for (int i = placed.Count - 1; i >= 0; i--)
        {
            var site = placed[i];
            if (site.InNoTown || TownLookup.PlayerTownOf(world, site) is not { } town) continue;

            if (reassessed is null)
            {
                TownRefit.Reassess(world, town, town.Owner, this);
                if (placed.Count == 1) break;

                reassessed = [town.Number];
            }
            else if (reassessed.Add(town.Number))
            {
                TownRefit.Reassess(world, town, town.Owner, this);
            }
        }
    }

    /// <summary>
    /// Order 95 on a broken door (FUN_1407fc6e0): a door is a building of its own, repaired by build work (a damaged but standing one takes it too,
    /// engine reading).
    /// </summary>
    void RepairDoor(World world, BuildOrder order, Locks.Fixture door, int faction)
    {
        if (!world.Players.MayRepair(faction, door.Owner) || !DoorNeedsWork(door)) return;

        var table = world.Characters;
        foreach (var id in world.Ordered(order, order.Characters))
        {
            if (table.TryResolveNext(id, out int slot))
                PlayerOrders.Give(world, slot, new OrderEntry(TaskType.Repair, this) { Site = door.Id }, order.Queued);
        }
    }

    /// <summary>
    /// Gives the dismantle order on a player building. Taking apart a building with furniture or mounted buildings is refused by the builder when
    /// the task runs (Task_Dismantle update FUN_1403518c0: it speaks, then ends), not at the order.
    /// </summary>
    void OrderDismantle(World world, DismantleOrder order, int faction)
    {
        var reg = world.Buildings;
        if (Root(reg, reg.Find(order.Site)) is not { LevelPlacement: null, TownBuilt: false } site || site.Owner != faction) return;

        var table = world.Characters;
        foreach (var id in world.Ordered(order, order.Characters))
        {
            if (table.TryResolveNext(id, out int slot))
                PlayerOrders.Give(world, slot, new OrderEntry(TaskType.Dismantle, this) { Site = site.Id }, order.Queued);
        }
    }

    /// <summary>
    /// Why <paramref name="id"/> may not be changed because of an active house or inn lease; null when free.
    /// </summary>
    static string? RentalRefusal(World world, string id)
    {
        var leases = world.Players.Leases;
        bool rented = leases.IsLeased(id) || Root(world.Buildings, world.Buildings.Find(id)) is { } root && leases.IsLeased(root.Id);
        if (rented) return Loc.Tr("That house is rented out; it can't be changed while the lease lasts.");

        var inn = world.Players.InnRentals;
        if (inn.IsLeasedSite(id) || inn.HasActiveLeaseInBuilding(world, id))
            return Loc.Tr("That rental is active; it can't be changed while the lease lasts.");

        return null;
    }

    /// <summary>
    /// Whether <paramref name="command"/> would dismantle, cancel, upgrade, downgrade or move a house that is rented out (docs/simulation.md
    /// "Renting"): refused, posting why; what stands in it is the tenant's to change.
    /// </summary>
    static bool RentedOut(World world, SimCommand command)
    {
        string? id = command switch
        {
            DismantleOrder order => order.Site,
            ConfirmDismantle confirm => confirm.Site,
            CancelSite cancel => cancel.Site,
            UpgradeSite up => up.Site,
            DowngradeSite down => down.Site,
            MoveBuilding move => move.Site,
            _ => null,
        };
        if (id is null || RentalRefusal(world, id) is not { } reason) return false;

        world.Post(command, reason);
        return true;
    }

    /// <summary>
    /// Applies a setting of a site, a building or a town: paused, public, a town's name and public tick (any other command is not this system's).
    /// </summary>
    void ApplySetting(World world, SimCommand command, int faction)
    {
        var reg = world.Buildings;
        switch (command)
        {
            case PauseSite pause:
                if (Root(reg, reg.Find(pause.Site)) is { } paused && paused.Owner == faction && paused.Paused != pause.Paused)
                {
                    paused.Paused = pause.Paused;
                    reg.Touch();
                }

                break;
            case RenameSite rename:
                if (PlayerNames.ScriptError(world, RenameSite.Clean(rename.Name)) is { } error)
                {
                    world.Post(rename, error);
                    break;
                }

                if (reg.Find(rename.Site) is { LevelPlacement: null } named && named.Owner == faction)
                    named.CustomName = RenameSite.Clean(rename.Name);
                else if (reg.Find(rename.Site) is { LevelPlacement: not null } rebuild && rebuild.Owner == faction)
                    world.Fixtures.RenameOwned(world, rebuild.Id, faction, rename.Name);
                else world.Fixtures.RenameOwned(world, rename.Site, faction, rename.Name);

                break;
            case SetBuildingPublic open:
                if (reg.Find(open.Building) is { } shown && shown.Owner == faction && shown.Public != open.Public)
                    shown.Public = open.Public;

                break;

            // Only a building with a machine (production or storage) takes it.
            case SetSitePublicUse use:
                if (reg.Find(use.Site) is { } shared && shared.Owner == faction && shared.PublicUse != use.PublicUse
                    && world.Machines.Find(shared.Id) is not null)
                    shared.PublicUse = use.PublicUse;

                break;

            case SetSiteAccessTier access:
                ApplyAccessTier(world, reg, faction, access);
                break;

            // The panel enables its name box and tick only for a town of the player's faction (FUN_140722de0).
            case RenameTown rename:
                if (reg.FindTown(rename.Town) is { } renamed && renamed.Owner == faction
                    && RenameTown.Clean(rename.Name) is { Length: > 0 } townName)
                    renamed.Name = townName;

                break;
            case SetTownPublic tick:
                if (reg.FindTown(tick.Town) is { } outpost && outpost.Owner == faction) outpost.Public = tick.Public;

                break;
            case SetTownTradeVisibility vis:
                if (reg.FindTown(vis.Town) is { } tradeOutpost && tradeOutpost.Owner == faction)
                    tradeOutpost.TradeVisibility = vis.Visibility;

                break;
            case SetTownAllyBuildAccess build:
                if (Enum.IsDefined(build.Access) && reg.FindTown(build.Town) is { } buildOutpost && buildOutpost.Owner == faction)
                    buildOutpost.AllyBuildAccess = build.Access;

                break;
        }
    }

    /// <summary>
    /// Updates <see cref="BuildSite.EntryAccess"/>, <see cref="BuildSite.UseAccess"/>, or <see cref="BuildSite.TradeAccess"/> on a player-owned
    /// site according to <paramref name="access"/>.
    /// </summary>
    static void ApplyAccessTier(World world, BuildingRegistry reg, int faction, SetSiteAccessTier access)
    {
        if (!Enum.IsDefined(access.Tier)) return;
        if (reg.Find(access.Site) is not { } site || site.Owner != faction) return;

        switch (access.Target)
        {
            case AccessTarget.Entry when site.EntryAccess != access.Tier:
                site.EntryAccess = access.Tier;
                break;
            case AccessTarget.Use when site.UseAccess != access.Tier
                && (world.Machines.Find(site.Id) is not null || world.Fixtures.HasBed(site.Id)):
                site.UseAccess = access.Tier;

                if (world.Fixtures.HasBed(site.Id))
                {
                    InnRentals.EvictSleepers(world, site.Id,
                        actor => !world.Players.IsHuman(actor) || world.Players.MayUseSite(actor, site)
                            || world.SystemOf<Locks.BedSystem>()?.HasPaid(world, site.Id, actor) == true);
                }

                break;
            case AccessTarget.Trade when site.TradeAccess != access.Tier && world.Machines.Find(site.Id) is not null:
                site.TradeAccess = access.Tier;
                world.Players.Exchange.TouchShops();
                break;
        }
    }

    /// <summary>
    /// The BUILDING a site of the player's can be upgraded to (docs/game/buildings-production.md "Upgrades"): its record's upgrade, unlocked by
    /// research (<see cref="UpgradeTarget"/>). A building with a machine gets one for the new record that keeps its stock
    /// (<see cref="Production.ProductionSystem"/>).
    /// </summary>
    public string? CanUpgrade(World world, BuildSite site) => CanUpgrade(world, site, world.Player.Faction);

    /// <summary>
    /// The BUILDING a site of <paramref name="faction"/> can be upgraded to (<see cref="CanUpgrade(World, BuildSite)"/> for the first player's
    /// faction).
    /// </summary>
    internal string? CanUpgrade(World world, BuildSite site, int faction) => Swappable(site, faction) ? UpgradeTarget(world, site) : null;

    /// <summary>
    /// The BUILDING an unfinished site of the player's goes back to (the one that upgrades to it), shown while it is not complete. Not walls: the
    /// WallBuilding panel offers no downgrade (slot 116 <c>FUN_1402ff760</c>).
    /// </summary>
    public string? CanDowngrade(World world, BuildSite site) => CanDowngrade(world, site, world.Player.Faction);

    /// <summary>
    /// The BUILDING an unfinished site of <paramref name="faction"/> goes back to (<see cref="CanDowngrade(World, BuildSite)"/> for the first
    /// player's faction).
    /// </summary>
    internal string? CanDowngrade(World world, BuildSite site, int faction) =>
        !site.Complete && Swappable(site, faction) && !IsWallBuilding(site) && BuildingUpgrades.DowngradeOf(_db, site.Record) is { } lower
            && Data(lower) is not null
                ? lower
                : null;

    /// <summary>
    /// Whether a site may be upgraded or downgraded: <paramref name="faction"/>'s, standing, no attached piece (its button upgrades its wall,
    /// <see cref="WallOf"/>).
    /// </summary>
    static bool Swappable(BuildSite site, int faction) => site.Owner == faction && !site.Destroyed && site.WallParent is null;

    /// <summary>
    /// A site's upgrade target with build data (Building slot 77, <see cref="BuildingUpgrades.UnlockedUpgradeOf"/>), whoever owns it: one its
    /// owner's research offers (<see cref="ResearchState.Offered(bool, bool)"/>), as the panel's upgrade button reads.
    /// </summary>
    string? UpgradeTarget(World world, BuildSite site)
    {
        var offered = world.Players.ResearchOf(site.Owner).Offered(world.CopperDrills, world.StockBuildings);
        return BuildingUpgrades.UnlockedUpgradeOf(_db, site.Record, IsWallBuilding(site), offered.Contains) is { } target && Data(target) is not null
            ? target
            : null;
    }

    /// <summary>
    /// Whether the site is a WallBuilding: its record links together and is no wall gate (a gate is a GatewayBuilding and upgrades alone).
    /// </summary>
    bool IsWallBuilding(BuildSite site) => Data(site.Record) is { LinksTogether: true, IsWallGate: false };

    /// <summary>
    /// The site an upgrade button acts on: an attached piece's wall (<b>Verified</b>, WallBuilding slot 116 <c>FUN_1402ff760</c> binds the button to
    /// the building its parent handle names, else to itself), else the site.
    /// </summary>
    static BuildSite WallOf(BuildingRegistry reg, BuildSite site) =>
        site.WallParent is { } parent && reg.Find(parent) is { } wall ? wall : site;

    /// <summary>
    /// Upgrades a site of the player's in place (Building slot 75). A wall first upgrades each attached piece that has an upgrade of its own to it,
    /// then itself (<b>Verified</b>, WallBuilding slot 75 <c>FUN_1402a5e20</c>: only when the wall itself has a target; pieces without one stay).
    /// The site is <paramref name="faction"/>'s, the upgrading seat's.
    /// </summary>
    void Upgrade(World world, BuildSite site, int faction)
    {
        if (site.LevelPlacement is not null || CanUpgrade(world, site, faction) is not { } higher) return;

        if (IsWallBuilding(site))
        {
            foreach (var piece in world.Buildings.PiecesOf(site.Id))
            {
                if (UpgradeTarget(world, piece) is { } pieceTarget) Swap(world, piece, pieceTarget, UpgradeProgressCap, upgrade: true);
            }
        }

        Swap(world, site, higher, UpgradeProgressCap, upgrade: true);
    }

    /// <summary>
    /// Makes a site the BUILDING <paramref name="record"/> in place (Building slots 75 / 76, docs/game/buildings-production.md "Upgrades"): no longer
    /// complete or paused, progress capped at <paramref name="cap"/>, the new record's materials with everything delivered so far
    /// (<see cref="CarriedOver"/>), the name the new record's. An <paramref name="upgrade"/> then takes each material still owed from
    /// the building's own stock, one unit at a time (<see cref="PullOwn"/>); a downgrade whose delivered materials already cover the new record is
    /// finished at once. Its doors stay while it is built (<see cref="BuildSite.Upgrading"/>).
    /// </summary>
    void Swap(World world, BuildSite site, string record, float cap, bool upgrade)
    {
        var data = Data(record)!;
        site.Materials = CarriedOver(site.Materials, data.Materials);

        site.Record = data.Id;
        site.Name = data.Name;
        site.Target = data.Target;
        site.Rate = data.Rate;
        site.Complete = false;
        site.Paused = false;
        site.Upgrading = true;
        site.Progress = MathF.Min(site.Progress, MathF.Min(cap, site.Target));
        if (upgrade) PullOwn(world, site);
        if (!upgrade && site.Deliverable >= site.Target) Finish(world, site);
        else world.Buildings.ChangedSite(site);
        SyncChildren(world, site);
    }

    /// <summary>
    /// The material entries of a site whose record is swapped for one costing <paramref name="costs"/>: one per cost, with all that was
    /// <paramref name="delivered"/> of the item even where it is more than the new record needs, then an entry of 0 required for each other item
    /// that was delivered (<b>Verified</b>, <c>FUN_14055ba20</c>: only the required amounts are set anew), so a later upgrade or the refund still
    /// has them.
    /// </summary>
    static MaterialSlot[] CarriedOver(MaterialSlot[] delivered, IReadOnlyList<MaterialCost> costs)
    {
        var slots = new List<MaterialSlot>(costs.Count);
        foreach (var cost in costs) slots.Add(new MaterialSlot(cost.Item, cost.Required));
        foreach (var had in delivered)
        {
            if (had.Delivered <= 0) continue;

            var last = slots.FindLast(s => s.Item == had.Item);
            if (last is null) slots.Add(last = new MaterialSlot(had.Item, 0));
            float left = had.Delivered;
            foreach (var slot in slots)
            {
                if (slot.Item != had.Item) continue;

                float given = slot == last ? left : Math.Clamp(slot.Required - slot.Delivered, 0, left);
                slot.Delivered += given;
                left -= given;
            }
        }

        return [.. slots];
    }

    /// <summary>
    /// An upgrade's materials from the building's own inventory (<b>Verified</b>, Building slot 75: for each material, int(required - delivered)
    /// times, an item of it is taken from the building's inventory and destroyed and one unit delivered, stopping when none is left). Meitou's
    /// inventory of a building is its machine's storage, then its input and output stock. Observers hear each unit (no user).
    /// </summary>
    static void PullOwn(World world, BuildSite site)
    {
        if (world.Machines.Find(site.Id) is not { } m) return;
        bool took = false;
        foreach (var slot in site.Materials)
        {
            for (int owed = (int)(slot.Required - slot.Delivered); owed > 0; owed--)
            {
                if (m.Storage?.Items.Find(i => i.Record == slot.Item && i.Quantity > 0) is { } item) m.Storage.RemoveOne(item);
                else if (Array.Find(m.Inputs, i => i.Item == slot.Item && i.Count > 0) is { } input) input.Count--;
                else if (m.Output is { Count: > 0 } output && output.Recipe.Item == slot.Item) output.Count--;
                else break;
                slot.Delivered++;
                took = true;
                ItemUseObservers.Report(world, ItemUseKind.BuildingMaterial, slot.Item, CharacterId.None, site.Id, 1, true);
            }
        }

        if (took) world.Machines.Touch();
    }

    /// <summary>
    /// Why a site cannot be taken apart yet: a building standing in it (<b>Observed</b>; the original's texts, <b>Verified</b>, refuse while
    /// furniture or mounted buildings exist). Furniture is what is placed inside (interior furniture or a node), the rest counts as mounted.
    /// </summary>
    string? Blocker(BuildingRegistry reg, BuildSite site)
    {
        string? text = null;
        foreach (var other in reg.All)
        {
            if (other.Parent != site.Id) continue;
            var data = Data(other.Record);
            if (data is { IsInteriorFurniture: true } or { IsNode: true }) return FurnitureFirst;
            text = UnmountFirst;
        }

        return text;
    }

    /// <summary>
    /// Places a planned building as a new site of <paramref name="faction"/> (or of the allied outpost owner when building inside a permitted allied
    /// outpost; null, with the reason posted, when it is not available or the town blocks it).
    /// </summary>
    BuildSite? Place(World world, PlannedBuilding plan, int faction, PlayerSeat? seat = null)
    {
        var data = Data(plan.Record);
        if (data is null || !Unlocked(world.Players.ResearchOf(faction), plan.Record, world))
        {
            world.PostAbout(faction, PlacementRules.Message(PlacementFailure.NotAvailable));
            return null;
        }

        var allyTown = AllyBuildTown(world, plan, faction);
        var fail = Blocked(world, data, plan, faction, allyTown);
        if (fail != PlacementFailure.None)
        {
            world.PostAbout(faction, PlacementRules.Message(fail));
            return null;
        }

        if (allyTown is not null)
        {
            var allySite = NewSite(world, plan, data, complete: false, allyTown.Owner, assignTown: false, seat: seat);
            JoinTown(allySite, allyTown.Number);
            return allySite;
        }

        return NewSite(world, plan, data, complete: false, faction, seat: seat);
    }

    /// <summary>
    /// Whether the plan stands in another player's faction's building (<see cref="ForeignParent"/>, unless permitted by <paramref name="allyTown"/>),
    /// or a town keeps it off its ground (<see cref="PlacementRules.TownBlock"/>, the level's towns and the outposts made in play); a plan with any
    /// other parent stands in a building the host found ours.
    /// </summary>
    PlacementFailure Blocked(World world, BuildingBuildData data, PlannedBuilding plan, int faction, PlayerTown? allyTown = null)
    {
        if (allyTown is null && ForeignParent(world, plan.Parent, plan.Position, faction)) return PlacementFailure.NotOwnedBuilding;

        return GroundBlock(world, data, plan.Position, faction, plan.Parent is not null, checkTowns: true);
    }

    /// <summary>
    /// The town and road limits shared by new placements and Clans building moves. Other modes keep their road-only move check.
    /// </summary>
    PlacementFailure GroundBlock(World world, BuildingBuildData data, Vector3 position, int faction, bool inBuilding, bool checkTowns)
    {
        // A carrier's open floor may be the player's own wherever it stands (Meitou, Carriers.CarrierSpaces.OpenAt): no town's ground.
        if (world.CarrierSpaces.OpenAt(position) is not null) return PlacementFailure.None;

        var at = new Vector2(position.X, position.Z);
        if (checkTowns)
        {
            var town = PlacementRules.TownBlock(data, at, TownsWithOutposts(world, faction), PlacingFactionId(world, faction), inBuilding);
            if (town != PlacementFailure.None) return town;
        }

        if (world.Settings.Server?.NoRoadBuilding != true || !PlacementRules.BlocksRoad(data, inBuilding)) return PlacementFailure.None;

        var roads = world.SystemOf<PopulationSystem>()?.Data.Roads;
        return roads?.TooCloseToRoad(at, PlacementRules.RoadBlockMargin) == true ? PlacementFailure.TooCloseToRoad : PlacementFailure.None;
    }

    /// <summary>
    /// The allied player outpost granting <paramref name="faction"/> build permission for <paramref name="plan"/>, if any: for a parented building,
    /// the parent site's outpost when owned by that outpost's owner and permitting <paramref name="faction"/>; for an outdoor placement outside every
    /// outpost owned by <paramref name="faction"/>, the nearest permitted allied outpost containing <paramref name="plan"/>'s position. Null when the
    /// placement belongs to <paramref name="faction"/> itself or no allied outpost permits it.
    /// </summary>
    static PlayerTown? AllyBuildTown(World world, PlannedBuilding plan, int faction)
    {
        if (world.CarrierSpaces.OpenAt(plan.Position) is not null) return null;

        if (plan.Parent is { } parent)
        {
            if (world.Buildings.Find(parent) is not { } home || home.Owner == faction) return null;

            return TownLookup.MemberTown(world, home) is { } hostTown
                && hostTown.Owner == home.Owner
                && world.Players.MayBuildInTown(world, hostTown, faction)
                    ? hostTown
                    : null;
        }

        PlayerTown? best = null;
        float bestDistSq = float.MaxValue;
        foreach (var town in world.Buildings.Towns)
        {
            float distSq = DistanceXzSquared(town.Position, plan.Position);
            if (distSq >= town.Radius * town.Radius || world.Buildings.IsTownHibernated(town.Number)) continue;

            // The placing faction's own outpost always takes precedence over an overlapping allied outpost.
            if (town.Owner == faction) return null;
            if (!world.Players.MayBuildInTown(world, town, faction) || distSq >= bestDistSq) continue;

            best = town;
            bestDistSq = distSq;
        }

        return best;
    }

    /// <summary>
    /// The faction id <see cref="PlacementRules.TownBlock"/> treats as the player's for <paramref name="faction"/>: the one the system was made
    /// with for the first player's faction, else the faction's own, a clan's included (a code mod may claim a town for one).
    /// </summary>
    string PlacingFactionId(World world, int faction)
    {
        if (faction == world.Player.Faction) return _playerFactionId;

        return faction >= 0 && world.SystemOf<PopulationSystem>()?.Data is { } data ? data.FactionRecord(faction).Id : "";
    }

    /// <summary>
    /// The level's towns and the world's outposts, an outpost of the placing <paramref name="faction"/> counting as the player's and an allied
    /// outpost permitting <paramref name="faction"/> marked <see cref="PlacementTown.AllyAllowed"/>.
    /// </summary>
    List<PlacementTown> TownsWithOutposts(World world, int faction)
    {
        var towns = new List<PlacementTown>(LevelTowns.Count + world.Buildings.Towns.Count);
        foreach (var town in world.Buildings.Towns)
        {
            if (world.Buildings.IsTownHibernated(town.Number)) continue;
            var at = new Vector2(town.Position.X, town.Position.Z);
            bool mine = town.Owner == faction;
            bool allyAllowed = !mine && world.Players.MayBuildInTown(world, town, faction);
            towns.Add(PlacementTown.Outpost(at, town.Radius, mine) with
            {
                AllyAllowed = allyAllowed,
                ClanOutpost = world.Players.Mode == PlayerMode.FreeClans && !town.Twin,
            });
        }

        towns.AddRange(LevelTowns);
        if (_data is not null && world.Projects.ReservesHub(world, _data)) Progression.HubDistrict.ReserveGround(towns);

        return towns;
    }

    /// <summary>
    /// Default <see cref="BuildSite.UseAccess"/> for a building record: <see cref="AccessTier.Ally"/> for beds and skeleton repair beds,
    /// <see cref="AccessTier.Private"/> for everything else.
    /// </summary>
    internal static AccessTier DefaultUseAccess(GameDatabase? db, GameRecord? building) =>
        db is not null && building is not null && Locks.FixtureRegistry.BedFunctionOf(db, building) is not null
            ? AccessTier.Ally
            : AccessTier.Private;

    /// <summary>
    /// Adds the plan's site for <paramref name="faction"/>, in its town (<see cref="TownFor"/>): a ghost, or <paramref name="complete"/> built to its
    /// target with every material delivered. A record whose target is 0 is complete at once unless <paramref name="destroyed"/> is set.
    /// </summary>
    BuildSite NewSite(World world, PlannedBuilding plan, BuildingBuildData data, bool complete, int faction, bool assignTown = true,
        bool destroyed = false, bool townBuilt = false, int townSiteIndex = -1, TownData? levelTown = null, PlayerSeat? seat = null)
    {
        var reg = world.Buildings;
        var materials = new MaterialSlot[data.Materials.Count];
        for (int i = 0; i < materials.Length; i++)
        {
            float required = data.Materials[i].Required;
            materials[i] = new MaterialSlot(data.Materials[i].Item, required) { Delivered = complete && !destroyed ? required : 0 };
        }

        var site = new BuildSite
        {
            Id = reg.NewId(WorldLayout.ZoneOf(plan.Position.X, plan.Position.Z), _levelIds),
            LevelTown = levelTown,
            Record = data.Id,
            Name = data.Name,
            Position = plan.Position,
            Rotation = plan.Rotation,
            Floor = plan.Floor,
            Parent = plan.Parent,
            Outside = plan.Outside,
            Owner = faction,
            Materials = materials,
            Target = data.Target,
            Rate = data.Rate,
            Destroyed = destroyed,
            TownBuilt = townBuilt,
            TownSiteIndex = townSiteIndex,
            UseAccess = DefaultUseAccess(_db, _db.Find(data.Id)),
        };
        site.Complete = !destroyed && (complete || site.Target <= 0);   // a total of 0 completes at once (Verified)
        if (complete && !destroyed) site.Progress = site.Target;
        if (townBuilt) LeaveForNoTown(site);
        else if (assignTown) site.Town = TownFor(world, site, data, plan.BoundsSize, faction, seat);

        reg.Add(site);
        return site;
    }

    #endregion

    #region Player towns

    /// <summary>
    /// A ghost joins the nearest player town within this far (X/Z) (<b>Verified</b>, <c>FUN_1404d6d90</c>).
    /// </summary>
    public const float JoinTownRange = 5000;

    /// <summary>
    /// ... or the town of the nearest player building within this far (<b>Verified</b>).
    /// </summary>
    public const float JoinBuildingRange = 2500;

    /// <summary>
    /// A new outpost takes in the player buildings whose nearest town within this far is it (<b>Verified</b>).
    /// </summary>
    public const float AdoptRange = 8000;

    /// <summary>
    /// Queued walls without a town take the nearest town within this far of their mean position, else a new outpost there (<b>Verified</b>,
    /// <c>FUN_1404db180</c>).
    /// </summary>
    public const float WallTownRange = 16000;

    /// <summary>
    /// A reassessed town's radius: this much beyond its farthest building, at least <see cref="TownRadiusStart"/>, within [1000, 20000]
    /// (<b>Verified</b>, <c>FUN_1405488f0</c>).
    /// </summary>
    public const float TownRadiusMargin = 200, TownRadiusStart = PlacementRules.OutpostStartRadius, TownRadiusMin = 1000, TownRadiusMax = 20000;

    /// <summary>
    /// The repair of the NO_TOWN buildings older Meitou saves carry (#1589).
    /// </summary>
    readonly NoTownRepair _noTown = new();

    /// <summary>
    /// After a Meitou save's buildings are read: the player buildings it left in NO_TOWN join the outposts their placement proposes, which are
    /// refitted once their navmesh is live (<see cref="NoTownRepair"/>). Admin town-expansion sites (<see cref="BuildSite.TownBuilt"/>) and their
    /// contents stay out of player outposts.
    /// </summary>
    internal void RejoinNoTown(World world, int faction)
    {
        var skipped = new List<BuildSite>();
        foreach (var site in world.Buildings.All)
        {
            if (!site.InNoTown || !world.Buildings.TownRoot(site).TownBuilt) continue;

            site.InNoTown = false;
            skipped.Add(site);
        }

        _noTown.Rejoin(world, this, faction);
        foreach (var site in skipped) site.InNoTown = true;
    }

    /// <summary>
    /// The player town a new site belongs to (docs/game/buildings-production.md "Placement", Outposts): its parent building's (a level building's
    /// town within <see cref="JoinTownRange"/> is not a player town: none); else the nearest player town within <see cref="JoinTownRange"/>; else the
    /// town of the nearest player building within <see cref="JoinBuildingRange"/>; else, for a <c>creates player town</c> building that is not a
    /// wall, a new outpost at its position plus the size of the ghost's bounds box (<b>Verified</b>, <c>FUN_1404d6d90</c>: <c>Aabb::getSize</c>, the
    /// full X, Y and Z extent), which also takes in the player buildings whose nearest town within <see cref="AdoptRange"/> it is. 0 when none.
    /// </summary>
    int TownFor(World world, BuildSite site, BuildingBuildData data, Vector3 boundsSize, int faction, PlayerSeat? seat = null)
    {
        var reg = world.Buildings;
        if (OnCarrier(world, site)) return 0;
        if (site.Parent is { } parent && reg.Find(parent) is { } home) return home.Town;
        if (site.Parent is { } level && LevelTownOf(world, level, site.Position) is { } centre && DistanceXz(centre, site.Position) <= JoinTownRange)
            return 0;
        int existing = ExistingTown(reg, site, faction);
        if (existing > 0) return existing;

        // Only complete or already-started buildings create new outposts as player towns.
        // An unstarted ghost doesn't claim land - it must be built first (#4945).
        if (data.CreatesPlayerTown && !site.Complete && site.Progress <= 0) return 0;

        if (data.LinksTogether || !data.CreatesPlayerTown) return 0;
        string name = OutpostNaming.DefaultName(world, faction, seat);
        var town = reg.AddTown(site.Position + boundsSize, faction, name);   // the ghost's position plus its bounds' size (FUN_1404d6d90)
        foreach (var s in reg.All)
        {
            if (s.Owner == faction && s.Carried is null && !s.TownBuilt && !reg.TownRoot(s).TownBuilt
                && (s.ForeignTown is null || s.InNoTown) && NearestTown(reg, s.Position, AdoptRange) == town.Number)
                JoinTown(s, town.Number);
        }

        return town.Number;
    }

    /// <summary>
    /// The town an existing outpost gives a site of <paramref name="faction"/> (<b>Verified</b>, <c>FUN_1404d6d90</c>): the nearest of the faction's
    /// towns within <see cref="JoinTownRange"/> (X/Z), else the town of the faction's nearest other building within <see cref="JoinBuildingRange"/>;
    /// 0 when neither gives one.
    /// </summary>
    internal static int ExistingTown(BuildingRegistry reg, BuildSite site, int faction)
    {
        PlayerTown? nearest = null;
        float best = float.MaxValue;
        foreach (var t in reg.Towns)
        {
            if (t.Owner != faction || reg.IsTownHibernated(t.Number)) continue;
            float d = DistanceXz(t.Position, site.Position);
            if (d < best) { best = d; nearest = t; }
        }

        if (nearest is not null && best <= JoinTownRange) return nearest.Number;

        BuildSite? near = null;
        best = float.MaxValue;
        foreach (var s in reg.All)
        {
            if (s.Owner != faction || s == site || s.Carried is not null || s.Hibernated) continue;
            float d = Vector3.Distance(s.Position, site.Position);
            if (d < best) { best = d; near = s; }
        }

        return near is not null && best < JoinBuildingRange ? Math.Max(0, TownLookup.MemberKey(reg, near)) : 0;
    }

    /// <summary>
    /// Finalises each placed site's town after the ghost and wall town passes (<c>FUN_14057cc70</c>): a proposed player town is kept regardless of its
    /// current radius so reassessment can extend the outpost; a site with no proposed town takes the closest containing non-nest town or the canonical
    /// NO_TOWN handle. A parent in a level building keeps its existing NPC-town association.
    /// </summary>
    void AssignFinalTowns(World world, List<BuildSite> placed)
    {
        foreach (var site in placed)
        {
            if (OnCarrier(world, site))
            {
                LeaveForNoTown(site);
                continue;
            }

            if (site.Parent is { } parent && KeepParentTown(world, site, parent)) continue;

            int town = ProposedTownHolds(world, site, site.Owner) ? site.Town : ClosestContainingTown(world, site.Position, site.Owner);
            if (town != 0) JoinTown(site, Math.Max(0, town));
            else LeaveForNoTown(site);
        }
    }

    /// <summary>
    /// Whether a site stands on a carrier's open floor or is carried (Meitou, docs/modding.md "Carriers"): in no town, wherever the carrier is.
    /// </summary>
    static bool OnCarrier(World world, BuildSite site) => site.Carried is not null || world.CarrierSpaces.OpenAt(site.Position) is not null;

    /// <summary>
    /// Gives a site with a parent its parent's town: a placed parent's town and handles, or nothing to change inside a level parent's town (within
    /// <see cref="JoinTownRange"/>). False when the parent decides nothing.
    /// </summary>
    static bool KeepParentTown(World world, BuildSite site, string parent)
    {
        if (world.Buildings.Find(parent) is { } home)
        {
            site.Town = home.Town;
            site.ForeignTown = home.ForeignTown;
            site.InNoTown = home.InNoTown;
            return true;
        }

        return LevelTownOf(world, parent, site.Position) is { } centre && DistanceXz(centre, site.Position) <= JoinTownRange;
    }

    /// <summary>
    /// Whether the town the ghost or wall pass proposed is a live outpost of <paramref name="faction"/>.
    /// </summary>
    static bool ProposedTownHolds(World world, BuildSite site, int faction) =>
        world.Buildings.FindTown(site.Town) is { } candidate
        && candidate.Owner == faction;

    /// <summary>
    /// Puts the site in player town <paramref name="town"/> (0: a level town, kept as the unresolved handle), clearing any foreign handle.
    /// </summary>
    static void JoinTown(BuildSite site, int town)
    {
        site.Town = town;
        site.ForeignTown = null;
        site.InNoTown = false;
    }

    /// <summary>
    /// Puts the site outside every town: the canonical NO_TOWN handle.
    /// </summary>
    static void LeaveForNoTown(BuildSite site)
    {
        site.Town = 0;
        site.ForeignTown = Hand.NoTown;
        site.InNoTown = true;
    }

    /// <summary>
    /// The closest non-nest town whose actual radius contains <paramref name="at"/> (horizontal distance), using <see cref="TownLookup.NearestKey"/>
    /// keys; 0 when none contains it. Another human faction's outpost is skipped so an outdoor placement never joins a foreign clan's outpost. A level
    /// town keeps the existing unresolved-handle representation and nearest-town power fallback.
    /// </summary>
    static int ClosestContainingTown(World world, Vector3 at, int faction)
    {
        int closest = 0;
        float best = float.MaxValue;
        foreach (var town in world.Buildings.Towns)
        {
            if (town.Owner != faction) continue;

            float distance = DistanceXz(town.Position, at);
            if (distance > town.Radius || distance >= best) continue;

            (closest, best) = (town.Number, distance);
        }

        if (world.SystemOf<PopulationSystem>()?.Data is not { } data) return closest;

        int level = TownLookup.ClosestContainingLevelSite(data, at, out float levelDistance);
        if (level >= 0 && levelDistance < best) return -(level + 1);

        return closest;
    }

    /// <summary>
    /// The centre of the placed town a level building (its instance id, what a site built in it names as its parent) belongs to; null when it is of
    /// no town. Instance ids are unique only within a zone (a mod's <c>19-rebirth-INGAME</c> is in dozens), so of the buildings with that id the one
    /// nearest <paramref name="near"/> (X/Z), where the site stands, is meant.
    /// </summary>
    static Vector3? LevelTownOf(World world, string instance, Vector3 near) => NearestLevelBuilding(world, instance, near)?.Town;

    /// <summary>
    /// The world's <see cref="PopulationData.NearestBuilding"/>.
    /// </summary>
    internal static (TownBuilding Building, Vector3 Town)? NearestLevelBuilding(World world, string instance, Vector3 near) =>
        world.SystemOf<PopulationSystem>()?.Data?.NearestBuilding(instance, near);

    /// <summary>
    /// Whether <paramref name="parent"/>, the building a plan or a moved site stands in at <paramref name="at"/>, is another player's faction's
    /// (Meitou, multiplayer): a site it owns, or a level building (by instance id) whose town house it owns.
    /// </summary>
    static bool ForeignParent(World world, string? parent, Vector3 at, int faction)
    {
        if (parent is null) return false;
        if (world.Buildings.Find(parent) is { } site) return site.Owner != faction && world.Players.IsPlayed(site.Owner);

        return NearestLevelBuilding(world, parent, at) is { } level
            && world.Fixtures.PropertyOwner(level.Building.Key) is { } owner
            && owner != faction
            && world.Players.IsPlayed(owner);
    }

    /// <summary>
    /// Confirm's second pass (<b>Verified</b>, <c>FUN_1404db180</c>): queued walls still without a town take the last player town of the queue, else
    /// the nearest town within <see cref="WallTownRange"/> of their mean position, else a new outpost there. A nearest town of another faction leaves
    /// them without one (engine: <see cref="BuildSite.Town"/> names player towns only).
    /// </summary>
    void TownForWalls(World world, List<BuildSite> placed, int faction, PlayerSeat? seat = null)
    {
        int count = 0, last = 0;
        var sum = Vector3.Zero;
        foreach (var s in placed)
        {
            if (Data(s.Record) is { LinksTogether: true } && s.Town == 0)
            {
                count++;
                sum += s.Position;
            }
            else if (s.Town > 0 && s.Owner == faction)
            {
                last = s.Town;
            }
        }

        if (count == 0) return;
        int town = last;
        if (town == 0)
        {
            var mean = sum / count;
            town = NearestTown(world.Buildings, mean, WallTownRange);
            if (town == 0) town = world.Buildings.AddTown(mean, faction, OutpostNaming.DefaultName(world, faction, seat)).Number;
            else if (town < 0) return;
        }

        foreach (var s in placed)
            if (Data(s.Record) is { LinksTogether: true } && s.Town == 0) s.Town = town;
    }

    /// <summary>
    /// The nearest town (X/Z) within <paramref name="radius"/> of any faction: a player town's number, -1 for a placed town of the level data, 0 for
    /// none.
    /// </summary>
    internal int NearestTown(BuildingRegistry reg, Vector3 at, float radius)
    {
        int found = 0;
        float best = radius * radius;
        var p = new Vector2(at.X, at.Z);
        foreach (var t in LevelTowns)
        {
            float d = Vector2.DistanceSquared(t.Position, p);
            if (d <= best) { best = d; found = -1; }
        }

        foreach (var t in reg.Towns)
        {
            float d = Vector2.DistanceSquared(new Vector2(t.Position.X, t.Position.Z), p);
            if (d <= best) { best = d; found = t.Number; }
        }

        return found;
    }

    /// <summary>
    /// Takes a building a mod carries (docs/modding.md "Carriers") out of the outpost it stands in, as one placed on a carrier's floor is in
    /// none, and refits that outpost. For a building that was in a town before it was carried. Serial phases.
    /// </summary>
    public static void LeaveTown(World world, BuildSite site)
    {
        var town = TownLookup.MemberTown(world, site);
        LeaveForNoTown(site);
        if (town is not null) ReassessTown(world, town);
    }

    /// <summary>
    /// Reassesses a player town the placement or dismantle touched (<c>FUN_14054d080</c>, <b>Observed</b>, <see cref="TownRefit"/>): refits it, then
    /// refits every other player-faction town (removing an empty one), then merges the first overlapping town into the larger one.
    /// </summary>
    public static void ReassessTown(World world, PlayerTown town) => TownRefit.Reassess(world, town, town.Owner, world.SystemOf<ConstructionSystem>());

    /// <summary>
    /// The building function key of a BUILDING record as the original's constructors give it (<b>Verified</b>, <c>FUN_14055ca90</c>,
    /// <c>FUN_140551b20</c>, <c>FUN_140563140</c>, <c>FUN_140592570</c>): 21 for a wall gate, 20 for a wall piece, the functionality's
    /// <c>function</c> when it names one other than 0 and 18, 19 for a building with an interior, else 18.
    /// </summary>
    public int FunctionKey(string record) => FunctionKey(_db, Data(record), record);

    /// <summary>
    /// <see cref="FunctionKey(string)"/> of <paramref name="record"/> with its build data <paramref name="data"/> (null: not a BUILDING).
    /// </summary>
    internal static int FunctionKey(GameDatabase db, BuildingBuildData? data, string record)
    {
        if (data is null) return TownRefit.Fluff;
        if (data.IsWallGate) return TownRefit.Gate;
        if (data.LinksTogether) return TownRefit.Wall;

        int function = db.Find(record) is { } r && TownBuildings.FunctionOf(db, r, []) is { } f ? f.GetInt("function") : 0;
        if (function is not (0 or TownRefit.Fluff)) return function;

        return data.HasInterior ? TownRefit.Shell : TownRefit.Fluff;
    }

    /// <summary>
    /// Whether a BUILDING record is a wall piece, which the radius of a town ignores (a gate is not one).
    /// </summary>
    public bool IsWallPiece(string record) => Data(record) is { LinksTogether: true, IsWallGate: false };

    /// <summary>
    /// The ground distance between two points.
    /// </summary>
    internal static float DistanceXz(Vector3 a, Vector3 b)
    {
        float dx = a.X - b.X, dz = a.Z - b.Z;
        return MathF.Sqrt(dx * dx + dz * dz);
    }

    /// <summary>
    /// The squared horizontal distance between two outpost centres.
    /// </summary>
    internal static float DistanceXzSquared(Vector3 a, Vector3 b)
    {
        float dx = a.X - b.X, dz = a.Z - b.Z;
        return dx * dx + dz * dz;
    }

    /// <summary>
    /// Removes a site and the wall pieces attached to it (slot 73 forwards a dismantle to the children).
    /// </summary>
    void Remove(World world, BuildSite site)
    {
        var reg = world.Buildings;
        if (IsWall(site))
        {
            foreach (var child in reg.PiecesOf(site.Id))
            {
                world.Players.Reclaims.ForgetDeed(child.Id);
                world.Players.Exchange.ForgetSite(child);
                reg.Remove(child);
            }
        }

        world.Players.Reclaims.ForgetDeed(site.Id);
        world.Players.Exchange.ForgetSite(site);
        reg.Remove(site);
        if (!site.TownBuilt) TownRefit.Reassess(world, TownLookup.PlayerTownOf(world, site), site.Owner, this);
        _sweep = true;
    }

    #endregion

    #region Attached wall pieces

    /// <summary>
    /// Two link points closer than the square root of this are joined (<b>Verified</b>; <c>WallLine.JoinDistanceSquared</c>).
    /// </summary>
    public const float JoinDistanceSquared = 10;

    /// <summary>
    /// Whether the site is a wall (its record links together).
    /// </summary>
    bool IsWall(BuildSite site) => Data(site.Record) is { LinksTogether: true };

    /// <summary>
    /// The site that takes a site's work and orders: the root of its <see cref="BuildSite.WallParent"/> chain, else the site itself (a child's slot
    /// 69 forwards to its parent's).
    /// </summary>
    public static BuildSite? Root(BuildingRegistry reg, BuildSite? site)
    {
        for (int guard = 0; guard < 64 && site?.WallParent is { } up && reg.Find(up) is { } parent; guard++) site = parent;
        return site;
    }

    /// <summary>
    /// Attaches each short piece, connector or wedge (<c>link type</c> 4, 1, 2) of <paramref name="sites"/> without a parent or children to a nearby
    /// wall site (<b>Observed</b>, <c>FUN_14029ac50</c> on Confirm and zone load; its check <c>FUN_14029a890</c>: another building, the same complete
    /// flag, the candidate's root taken). Nearby: one of the piece's link points or its middle within sqrt(<see cref="JoinDistanceSquared"/>) of a
    /// link point of the candidate (the original finder's radius is <b>Unknown</b>; the middle catches a crest short centred on a joint). Engine
    /// choice: a root that is a normal wall or single wins over one that is itself a subsection; gates are never parents (not WallBuildings).
    /// </summary>
    public static void AttachWalls(BuildingRegistry reg, Func<string, BuildingBuildData?> data, IEnumerable<BuildSite> sites)
    {
        foreach (var child in sites)
        {
            if (child.WallParent is not null || data(child.Record) is not { LinksTogether: true, LinkType: 1 or 2 or 4 } cd
                || reg.Find(child.Id) != child)
                continue;

            if (reg.All.Any(s => s.WallParent == child.Id)) continue;
            var (c0, c1) = LinkEnds(cd, child);
            var mid = (c0 + c1) / 2;
            BuildSite? pick = null, fallback = null;
            foreach (var w in reg.All)
            {
                if (w == child || w.Owner != child.Owner || data(w.Record) is not { LinksTogether: true } wd) continue;
                var (w0, w1) = LinkEnds(wd, w);
                if (!Joined(c0, w0, w1) && !Joined(c1, w0, w1) && !Joined(mid, w0, w1)) continue;
                var root = Root(reg, w)!;
                if (root == child || root.Owner != child.Owner || root.Complete != child.Complete || root.Destroyed != child.Destroyed
                    || data(root.Record) is not { IsWallGate: false } rd)
                    continue;
                if (rd.LinkType is 0 or 3)
                {
                    pick = root;
                    break;
                }

                fallback ??= root;
            }

            if ((pick ?? fallback) is not { } parent) continue;
            child.WallParent = parent.Id;
            child.Progress = Share(parent, child);
            reg.Touch();
        }
    }

    /// <summary>
    /// Whether <paramref name="p"/> is within the join distance of either end.
    /// </summary>
    static bool Joined(Vector3 p, Vector3 a, Vector3 b) =>
        Vector3.DistanceSquared(p, a) < JoinDistanceSquared || Vector3.DistanceSquared(p, b) < JoinDistanceSquared;

    /// <summary>
    /// A wall's start (its position) and end (position + rotation x (0, 0, link length)), as WallLine.Ends.
    /// </summary>
    internal static (Vector3 Start, Vector3 End) LinkEnds(BuildingBuildData wall, BuildSite site)
    {
        var rotation = SoundRotation(site.Rotation) ? Quaternion.Normalize(site.Rotation) : Quaternion.Identity;
        return (site.Position, site.Position + Vector3.Transform(new Vector3(0, 0, wall.LinkLength), rotation));
    }

    /// <summary>
    /// An attached piece's progress (<b>Verified</b>, parent slot 71): <c>min(parent progress / parent target, 1) x child target</c>.
    /// </summary>
    static float Share(BuildSite parent, BuildSite child) =>
        (parent.Target > 0 ? MathF.Min(parent.Progress / parent.Target, 1) : 1) * child.Target;

    /// <summary>
    /// Sets the attached pieces' progress and complete flag from their wall's (slots 71, 72).
    /// </summary>
    void SyncChildren(World world, BuildSite parent)
    {
        if (!IsWall(parent)) return;
        var reg = world.Buildings;
        foreach (var c in reg.PiecesOf(parent.Id))
        {
            c.Progress = Share(parent, c);
            reg.Touch(c);
            if (c.Complete == parent.Complete) continue;
            c.Complete = parent.Complete;
            if (c.Complete) c.Destroyed = c.Ruined = false;
            reg.ChangedSite(c);
        }
    }

    #endregion

    #region Builders

    /// <summary>
    /// Whether the task is one of this system's (build, dismantle, deliver, fetch).
    /// </summary>
    static bool IsWork(byte task) =>
        task is (byte)CharacterTask.Build or (byte)CharacterTask.Dismantle or (byte)CharacterTask.DeliverMaterials
            or (byte)CharacterTask.FetchMaterials;

    /// <summary>
    /// The character's running build work (building, fetching or delivering, not dismantling) is for a site that still needs work and takes
    /// <paramref name="record"/>: a unit of it it carries goes with it to the site, owed or not (another builder may have brought the last one),
    /// until the work ends (<see cref="World.KeepMaterialsFix"/>).
    /// </summary>
    internal static bool BuildsWith(World world, int slot, string record)
    {
        byte task = world.Characters.Next[slot].Task;
        if (!IsWork(task) || task == (byte)CharacterTask.Dismantle || world.Characters.Cold(slot)?.BuildSite is not { } id) return false;

        return Root(world.Buildings, world.Buildings.Find(id)) is { NeedsWork: true } site && Array.Exists(site.Materials, m => m.Item == record);
    }

    /// <summary>
    /// A character that can work a site: awake, not carried. Carrying someone is no gate: rows 2, 95 and 96 need nothing of it (docs/game/ai-tasks.md
    /// "Planner"; #361). A fight is none either: an order's new task ends it (<see cref="TaskStart.Start"/>; docs/game/combat.md "Fight lifecycle and
    /// orders"), and a fight that starts ends the work the same way. Nor is a cage: rows 2, 95, 96 and 125 do not register the imprisoned or chained
    /// repertoire (<see cref="TaskStart.Eligible"/>), and a caging ends the task (<see cref="Locks.FixtureRegistry.Imprison"/>).
    /// </summary>
    static bool Able(CharacterCold cold) =>
        cold.Medical is not { Incapacitated: true } && cold.CarriedBy.IsNone;

    /// <summary>
    /// State 38 <c>hasOneWorkingArm</c>, which the Building (2) and Repairing (95) rows need and no row provides (<b>Observed</b>,
    /// docs/game/ai-tasks.md "Planner"): an order or the engineer job (125) cannot start without it.
    /// </summary>
    public static bool HasWorkingArm(CharacterCold cold) => cold.Medical is not { } arms || arms.ArmWorks(left: true) || arms.ArmWorks(left: false);

    /// <summary>
    /// A builder's reach of a site (<see cref="SiteReach.Building"/>, a wall's <see cref="SiteReach.Wall"/>).
    /// </summary>
    float ReachOf(BuildSite site) => IsWall(site) ? SiteReach.Wall : SiteReach.Building;

    /// <summary>
    /// Whether the worker is near enough its goal (<see cref="SiteReach.Within"/>): a site by its footprint, a ground item by its position (within
    /// <see cref="PickUps.PickUpReach"/>, twice that once stopped); for a site also on its floor (<see cref="OnSiteFloor"/>)
    /// and not through its building's wall (<see cref="SiteReach.ThroughWall"/>).
    /// </summary>
    bool Arrived(World world, int slot, in CharacterHot n, (Vector3 At, BuildSite? Site, float Reach) goal)
    {
        if (goal.Site is not { } site)
            return SiteReach.Within(n, Vector2.Distance(new(n.Position.X, n.Position.Z), new(goal.At.X, goal.At.Z)), goal.Reach);

        // The footprint hull only from the site's room (Perception.SightMap.InRoomOfSite, #2038).
        bool inRoom = world.Sight.InRoomOfSite(site, world.Sight.LocationOf(slot));
        if (!SiteReach.Within(n, SiteReach.Gap(inRoom ? Settings.EdgeGap : null, site, n.Position), goal.Reach)) return false;

        return OnSiteFloor(world, slot, n, site) && (inRoom || !SiteReach.ThroughWall(world, site, n.Position));
    }

    /// <summary>
    /// The floor half of <c>AI::isWithinChoppingRange</c>: the same floor whatever the height, else within <see cref="SiteReach.HeightLimit"/>
    /// (<see cref="SiteReach.AtHeight(in CharacterHot, BuildSite, float, bool)"/>). The floors compared are the worker's (0 outdoors) and the site's
    /// <c>floornum</c> (Building <c>+0xa4</c>, <b>Verified</b>: the state reader <c>FUN_140552b70</c> and writer <c>FUN_140552320</c>). Meitou knows the floor
    /// of neither a player building nor one standing in it, so only an outdoor worker at a floor-0 site outdoors counts as the same floor
    /// (<see cref="SiteReach.SameFloorOutdoors"/>): a site
    /// whose origin lies far below the ground it stands on is built from that ground (#1255: a sunk Outpost s-V big, 219 under its slab), and a
    /// light snapped to a building's outside wall from the ground under it (#1246: a Spotlight 56 over the builders).
    /// </summary>
    bool OnSiteFloor(World world, int slot, in CharacterHot n, BuildSite site) =>
        SiteReach.SameFloorOutdoors(world, slot, n, site) || SiteReach.AtHeight(n, site, FloorHeight(world, site), HasDoor(world, site));

    /// <summary>
    /// Whether the site is a building with a door, for <see cref="SiteReach.HeightLimit"/>.
    /// </summary>
    static bool HasDoor(World world, BuildSite site) => world.Fixtures.DoorsByBuilding[site.Id].Any();

    /// <summary>
    /// Sends the worker toward its goal: for a site, to its work spot (<see cref="SiteSpot"/>), which <see cref="Arrived"/> then passes; for a ground
    /// item, to the floor it lies on or over (<see cref="MovementSystem.ItemApproach"/>). The spot's height is the walk's floor: a site upstairs is
    /// walked to, not stood under (#353).
    /// </summary>
    void WalkTo(World world, ref CharacterHot n, CharacterCold cold, (Vector3 At, BuildSite? Site, float Reach) goal)
    {
        WalkToSpot(ref n, cold,
            goal.Site is { } site ? SiteSpot(world, site, goal.Reach, n.Position) : MovementSystem.ItemApproach(world, goal.At));
    }

    /// <summary>
    /// Sends the worker to <paramref name="spot"/>, on the floor at its height.
    /// </summary>
    static void WalkToSpot(ref CharacterHot n, CharacterCold cold, Vector3 spot)
    {
        n.Goal = new Vector2(spot.X, spot.Z);
        (cold.GoalHeight, cold.GoalHeightAt) = (spot.Y, n.Goal);
        n.Flags |= (ushort)MoveFlags.NeedPath;
    }

    /// <summary>
    /// The spot on the ground round an outdoor ground site (<see cref="SiteReach.OutdoorGround"/>) for a worker whose walk to the site's own height
    /// ended short: outdoors it is on the site's floor at any height (<see cref="OnSiteFloor"/>). A turret on a town wall stands on the wall's top, a
    /// walkable surface no ramp led to, so its builders fetched materials and put them back again and again (#4352). Null when the walk went to
    /// something else or to the ground already.
    /// </summary>
    Vector3? GroundSpot(World world, BuildSite site, float reach, in CharacterHot n, CharacterCold cold)
    {
        if (!SiteReach.OutdoorGround(site) || cold.GoalHeightAt != n.Goal) return null;

        var walk = world.Walkability;
        var last = new Vector3(n.Goal.X, cold.GoalHeight, n.Goal.Y);
        float limit = SiteReach.HeightLimit(HasDoor(world, site), inBuilding: false);
        if (SiteReach.Gap(Settings.EdgeGap, site, last) >= reach) return null;
        if (SiteReach.OnGround(walk, last.X, last.Z, limit, out float y) && MathF.Abs(last.Y - y) <= SiteReach.FloorAbove) return null;

        return SiteReach.SpotOnGround(walk, Settings.EdgeGap, site, limit, reach, n.Position, world.Sight.InRoomOfSite(site));
    }

    /// <summary>
    /// The spot on the site's floor within <paramref name="reach"/> nearest <paramref name="from"/>, else for an outdoor ground site on the surface
    /// under it (<see cref="SiteReach.SpotOrGround"/>).
    /// </summary>
    Vector3 SiteSpot(World world, BuildSite site, float reach, Vector3 from)
    {
        float limit = SiteReach.HeightLimit(HasDoor(world, site), SiteReach.InBuilding(site));
        return SiteReach.SpotOrGround(world.Walkability, Settings.EdgeGap, site, FloorHeight(world, site), limit, reach, from,
            world.Sight.InRoomOfSite(site), SiteReach.OutdoorGround(site));
    }

    /// <summary>
    /// The height of the floor a site belongs to: inside a building, and for a <c>ceiling placement</c> site anywhere, the floor under it (a lamp
    /// hangs from the ceiling, #592, and a piece placed on a wall's face hangs where it was put; the original's same-floor test passes their builder
    /// whatever the height); any other site's its own height. The room map's floor counts only when it lies under the site
    /// (<see cref="Perception.SightMap.FloorHeightUnder"/>); without one, the navmesh's (<see cref="SiteReach.FloorAt(IWalkability, Vector3, float?)"/>).
    /// </summary>
    float FloorHeight(World world, BuildSite site)
    {
        var at = site.Position;
        if (!SiteReach.InBuilding(site) && Data(site.Record) is not { CeilingPlacement: true }) return at.Y;

        float? roomFloor = world.Sight.FloorHeightUnder(site, at.Y + SiteReach.RoomFloorTolerance);
        return SiteReach.FloorAt(world.Walkability, at, roomFloor);
    }

    /// <summary>
    /// Where a worker goes and from how near it works: the site, or for a fetcher its source (a storage by its machine's <c>use range</c>, the
    /// original's <c>UseableStuff::getReachRange</c>; a ground item). Null when the fetcher's source is gone.
    /// </summary>
    (Vector3 At, BuildSite? Site, float Reach)? Goal(World world, CharacterCold cold, byte task, BuildSite site)
    {
        if (task != (byte)CharacterTask.FetchMaterials) return (site.Position, site, ReachOf(site));
        if (cold.FetchItem is { } item) return world.GroundItems.Find(item) is { } loose ? (loose.Position, null, PickUps.PickUpReach) : null;
        return cold.FetchSite is { } from && world.Buildings.Find(from) is { Complete: true } store && world.Machines.Find(from) is { } machine
            ? (store.Position, store, machine.Data.UseRange) : null;
    }

    /// <summary>
    /// Gives the character a site to work (serial phases): it stands, then walks there unless it is there already. A builder of a stalled site it
    /// carries nothing for goes for a material first (<see cref="FetchFirst"/>).
    /// </summary>
    void Begin(World world, int slot, BuildSite site, CharacterTask task)
    {
        var table = world.Characters;
        var cold = table.Cold(slot)!;
        ref var n = ref table.Next[slot];
        TaskStart.Stand(table, slot);
        table.SetTask(slot, task);
        n.Mode = MoveStart.Start(cold);
        n.TaskTime = 0;
        cold.BuildSite = site.Id;
        cold.BuildBar = 0;
        cold.BuildWorkTick = -1;
        ClearFetch(cold);
        _sweep = true;
        if (task == CharacterTask.Build && FetchFirst(world, slot, cold, site)) return;

        var goal = (site.Position, (BuildSite?)site, ReachOf(site));
        if (!Arrived(world, slot, n, goal)) WalkTo(world, ref n, cold, goal);
    }

    /// <summary>
    /// Sends a builder starting on a stalled site it carries nothing for straight to a material's source, as the original's plan for row 2
    /// starts: 2 Building needs 51 (the site has its materials), whose provider 71 Adding materials needs 50 (the builder carries them), whose
    /// provider chain 115 -> 247 Collecting resource walks to the 115 finder's source first (<b>Verified</b>, the TaskData rows of
    /// <c>FUN_140319a60</c>; docs/game/buildings-production.md "Material delivery"). Walking to the site first could carry the builder out of the
    /// finder's reach of a loose item (1200), so the engineer job's finder dropped the site and the job flipped on and off at that edge. False
    /// when it builds at the site: the site is not stalled, the builder carries a material for it, or no source is found.
    /// </summary>
    bool FetchFirst(World world, int slot, CharacterCold cold, BuildSite site)
    {
        var root = Root(world.Buildings, site);
        if (root is null || !Stalled(world, root) || Carries(cold, root) || Source(world, slot, cold, root) is not { } source) return false;

        FetchOrMakeRoom(world, slot, cold, source);
        return true;
    }

    /// <summary>
    /// Ends the work by itself (serial phases; <see cref="TaskEnd.Done"/>): back to the task before it, path dropped.
    /// </summary>
    static void End(World world, int slot)
    {
        if (IsWork(world.Characters.Next[slot].Task))
        {
            TaskStart.End(world, slot, TaskEnd.Done);
            return;
        }

        var cold = world.Characters.Cold(slot)!;
        cold.BuildSite = null;
        cold.BuildBar = 0;
        cold.BuildWorkTick = -1;
        ClearFetch(cold);
    }

    /// <summary>
    /// Forgets the material a worker was fetching.
    /// </summary>
    static void ClearFetch(CharacterCold cold)
    {
        cold.FetchSite = null;
        cold.FetchItem = null;
        cold.FetchRecord = null;
    }

    /// <summary>
    /// The engineer job's start (job <paramref name="job"/> of the list; <see cref="Production.ProductionSystem"/> runs the lists): the character
    /// works <paramref name="work"/>, a site or a door.
    /// </summary>
    public void StartBuilding(World world, int slot, EngineerTarget work, int job) =>
        Start(world, slot, new TaskRequest(CharacterTask.Build, TaskType.JobBuilder, TaskSource.Job) { Job = job, Site = work.Id });

    /// <summary>
    /// Starts work through <see cref="TaskStart.Start"/>; a worker already at work keeps the task it goes back to.
    /// </summary>
    static void Start(World world, int slot, TaskRequest request) =>
        TaskStart.Start(world, slot, request with { Resume = TaskStart.ResumeOf(world, slot, request.Task, request.Resume) });

    /// <summary>
    /// Registers the build, dismantle, deliver and fetch tasks with the task step.
    /// </summary>
    public void RegisterTasks(TaskHandlers tasks)
    {
        tasks.Register(CharacterTask.Build, this);
        tasks.Register(CharacterTask.Dismantle, this);
        tasks.Register(CharacterTask.DeliverMaterials, this);
        tasks.Register(CharacterTask.FetchMaterials, this);
    }

    /// <summary>
    /// Work on <see cref="TaskRequest.Site"/>: a door to repair (row 95 on a door fixture), else a site to build or repair (2, 95, the engineer job
    /// 125) or take apart (96).
    /// </summary>
    void ITaskHandler.Start(World world, int slot, in TaskRequest request)
    {
        if (world.Fixtures.Find(request.Site!) is { Kind: Locks.FixtureKind.Door } door) BeginDoor(world, slot, door);
        else Begin(world, slot, world.Buildings.Find(request.Site!)!, request.Task);
    }

    /// <summary>
    /// Work that ends lets go of its site and of the material it was fetching (the task it goes back to is the new start's, or its provenance's when
    /// it ends by itself).
    /// </summary>
    void ITaskHandler.End(World world, int slot, CharacterTask task, TaskEnd reason)
    {
        var cold = world.Characters.Cold(slot)!;
        cold.BuildSite = null;
        cold.BuildBar = 0;
        cold.BuildWorkTick = -1;
        ClearFetch(cold);
    }

    /// <summary>
    /// The per-tick walk of the workers: one whose task another order replaced lets go of the work; a door's worker and a site's are scheduled
    /// (<see cref="ScheduleDoor"/>, <see cref="ScheduleSite"/>). First, a repaired outpost whose navmesh is live is refitted
    /// (<see cref="NoTownRepair"/>).
    /// </summary>
    public void Schedule(World world)
    {
        _noTown.RefitWhenMeshed(world, this);

        var reg = world.Buildings;
        if (reg.Count == 0 && !_sweep) return;

        var table = world.Characters;
        var next = table.Next;
        float dt = world.TickSeconds;
        bool doorWork = false;
        foreach (int i in table.Slots(ColdColumn.BuildSite))
        {
            ref var n = ref next[i];
            if (!n.Alive) continue;
            var cold = table.Cold(i)!;
            if (cold.BuildSite is not { } id) continue;
            if (!IsWork(n.Task))
            {
                // Another order replaced the work.
                cold.BuildSite = null;
                cold.BuildBar = 0;
                ClearFetch(cold);
                continue;
            }

            if (world.Fixtures.Find(id) is { Kind: Locks.FixtureKind.Door } door)
            {
                doorWork |= ScheduleDoor(world, i, cold, door);
                continue;
            }

            ScheduleSite(world, i, ref n, cold, id, dt);
        }

        if (reg.Count == 0 && !doorWork) _sweep = false;
    }

    /// <summary>
    /// A site worker's walk: the work ends without its site, when it can't work or the site needs none; there, it stands still for the slow world's
    /// work; else its path is asked for (again after a wait, noting a target it can't reach).
    /// </summary>
    void ScheduleSite(World world, int i, ref CharacterHot n, CharacterCold cold, string id, float dt)
    {
        var reg = world.Buildings;
        var site = Root(reg, reg.Find(id));
        if (site is null || !Able(cold)
            || (n.Task == (byte)CharacterTask.Dismantle
                ? !CanDismantleSite(world, site, cold)
                : !site.NeedsWork || !MayBeBuilt(site, world.Players.MayRepair(WorkOwner(cold), site.Owner))))
        {
            End(world, i);
            return;
        }

        if (Goal(world, cold, n.Task, site) is not { } goal)
        {
            FetchFailed(world, i, cold, site);
            return;
        }

        const ushort path = (ushort)MoveFlags.AnyPath;
        if (Arrived(world, i, n, goal))
        {
            // There: stand still and let the slow world work.
            if ((n.Flags & path) != 0)
            {
                n.Flags = (ushort)(n.Flags & ~path);
                n.PathCursor = 0;
                cold.PathRequest = 0;
            }

            n.TaskTime = 0;
            return;
        }

        // On the way, at a locked door on it, or not started (a path that failed or ended short is asked for again after a wait).
        if ((n.Flags & (ushort)MoveFlags.OnItsWay) != 0) return;
        string? ended = n.TaskTime > 0 ? UnreachableKey(world, i, cold, site) : null;
        if (ended is null)
        {
            n.TaskTime -= dt;
            if (n.TaskTime > 0) return;
        }

        // Asked once as a walk ends, not on every tick of the wait: a ring search.
        var ground = goal.Site is { } to ? GroundSpot(world, to, goal.Reach, n, cold) : null;
        if (ended is not null && ground is null)
        {
            LeaveUnreachable(world, i, cold, site, ended);
            return;
        }

        n.Mode = MoveStart.Start(cold);
        if (ground is { } spot) WalkToSpot(ref n, cold, spot);
        else WalkTo(world, ref n, cold, goal);
        n.TaskTime = PursuitSystem.RepathSeconds;
    }

    #endregion

    #region Unreachable targets

    /// <summary>
    /// How long a target whose path ended short is ignored (<c>FUN_140796ed0</c> stores 20.0 in the AI's ignore map, <b>Verified</b>; its decay is
    /// <b>Unknown</b>, taken as seconds).
    /// </summary>
    public const float UnreachableSeconds = 20;

    /// <summary>
    /// What a worker whose path ended short leaves alone: the site, or the loose item or the storage of a later stop it fetches from; null for a
    /// fetcher at anything else, which tries again.
    /// </summary>
    static string? UnreachableKey(World world, int slot, CharacterCold cold, BuildSite site) =>
        world.Characters.Next[slot].Task != (byte)CharacterTask.FetchMaterials ? site.Id
        : cold.FetchItem is { } item ? LooseSource.Key(item)
        : Onward(world, cold, site) ? cold.FetchSite
        : null;

    /// <summary>
    /// The path of a worker ended short of its target (<c>FUN_14059c6d0</c>, "Task impossible: X can't get to Y"): the site, or the loose item it
    /// fetches (<paramref name="key"/>, <see cref="UnreachableKey"/>), is ignored for <see cref="UnreachableSeconds"/> (readers: <see cref="EngineerWork"/>, <see cref="Source"/>). A fetcher of a loose
    /// item picks another source, and one on a later stop of <see cref="FetchOnward"/>'s takes its load back (<see cref="FetchFailed"/>); a worker
    /// of the site itself ends the work, as the plan step ends a task whose target the movement cannot reach (<c>FUN_14050d970</c>, <b>Verified</b>,
    /// docs/game/combat.md), so the engineer job picks another site.
    /// </summary>
    void LeaveUnreachable(World world, int slot, CharacterCold cold, BuildSite site, string key)
    {
        IgnoreTarget(world, cold, key);

        if (world.Characters.Next[slot].Task == (byte)CharacterTask.FetchMaterials) FetchFailed(world, slot, cold, site);
        else End(world, slot);
    }

    /// <summary>
    /// Records a construction target whose walk ended short, shared by sites, fetched loose materials and door repairs.
    /// </summary>
    static void IgnoreTarget(World world, CharacterCold cold, string key) =>
        cold.NoteUnreachable(key, world.Tick + (long)MathF.Ceiling(UnreachableSeconds / world.TickSeconds));

    /// <summary>
    /// Whether the worker still ignores the target <paramref name="key"/>.
    /// </summary>
    static bool IsUnreachable(World world, CharacterCold cold, string key) => cold.IsUnreachable(key, world.Tick);

    #endregion

    #region The work

    /// <summary>
    /// The serial step: the sites' builder counts and flags reset, then every worker at its door or site works (<see cref="WorkAt"/>).
    /// </summary>
    public void SlowWorld(World world)
    {
        var reg = world.Buildings;
        _home.Find(world, this);
        if (reg.Count == 0 && !_sweep) return;

        _doorBuilders.Clear();
        ResetSites(reg);
        var table = world.Characters;
        var next = table.Next;
        float dt = world.TickSeconds;
        foreach (int i in table.Slots(ColdColumn.BuildSite))
        {
            ref var n = ref next[i];
            if (!n.Alive || !IsWork(n.Task)) continue;

            var cold = table.Cold(i)!;
            if (cold.BuildSite is not { } id) continue;
            if (world.Fixtures.Find(id) is { Kind: Locks.FixtureKind.Door } door)
            {
                DoorStep(world, i, cold, door, dt);
                continue;
            }

            WorkAt(world, i, ref n, cold, id, dt);
        }
    }

    /// <summary>
    /// Clears each site's builder count and dismantling flag; a destroyed attached piece of a standing wall follows its wall again.
    /// </summary>
    static void ResetSites(BuildingRegistry reg)
    {
        foreach (var s in reg.All)
        {
            s.BuilderCounter = 0;
            if (s.Dismantling)
            {
                s.Dismantling = false;
                reg.Touch(s);
            }

            // Nothing ruins a destroyed building by itself (only a builder's or a delivery's first touch, Touch). A destroyed attached piece of a
            // standing wall follows its wall again (what the original does with it is Unknown).
            if (s is { Destroyed: true, WallParent: { } wp } && reg.Find(wp) is { Destroyed: false } wall)
            {
                s.Destroyed = s.Ruined = false;
                s.Complete = wall.Complete;
                s.Progress = Share(wall, s);
                reg.ChangedSite(s);
            }
        }
    }

    /// <summary>
    /// One worker's work at its site: the work ends without its site or when it can't work; once there (and not staggered) it faces the goal and
    /// builds, delivers, dismantles or fetches.
    /// </summary>
    void WorkAt(World world, int i, ref CharacterHot n, CharacterCold cold, string id, float dt)
    {
        var reg = world.Buildings;
        var site = Root(reg, reg.Find(id));
        if (site is null || !Able(cold))
        {
            End(world, i);
            return;
        }

        if (Goal(world, cold, n.Task, site) is not { } goal)
        {
            FetchFailed(world, i, cold, site);
            return;
        }

        if (!Arrived(world, i, n, goal)) return;
        if (cold.StaggeredUntil > world.Tick) return;   // a stagger interrupts the work

        if (n.Task != (byte)CharacterTask.FetchMaterials) cold.BuildWorkTick = world.Tick;
        if (n.Velocity.X == 0 && n.Velocity.Z == 0) n.Yaw = StrictMathF.Atan2(goal.At.X - n.Position.X, goal.At.Z - n.Position.Z);
        switch ((CharacterTask)n.Task)
        {
            case CharacterTask.Build: BuildStep(world, i, cold, site, dt); break;
            case CharacterTask.DeliverMaterials: DeliverStep(world, i, cold, site, dt); break;
            case CharacterTask.Dismantle: DismantleStep(world, i, cold, site, dt); break;
            case CharacterTask.FetchMaterials: FetchStep(world, i, cold, site); break;
        }
    }

    /// <summary>
    /// The stored Engineering stat, with no medical multiplier: build and dismantle read the raw value (<b>Verified</b>, <c>FUN_14034a440</c>,
    /// <c>FUN_1403518c0</c>).
    /// </summary>
    static float Engineering(CharacterCold cold) => cold.Stats?[StatsEnumerated.Engineering] ?? 0;

    /// <summary>
    /// The linear blend of <paramref name="a"/> and <paramref name="b"/> at <paramref name="t"/>.
    /// </summary>
    static float Lerp(float a, float b, float t) => a + (b - a) * t;

    /// <summary>
    /// One builder's build work at its site this tick (the work ends once the site needs none).
    /// </summary>
    void BuildStep(World world, int slot, CharacterCold cold, BuildSite site, float dt)
    {
        if (world.Offline.Frozen(site.Owner)) return;
        if (!MayBeBuilt(site, world.Players.MayRepair(WorkOwner(cold), site.Owner)))
        {
            End(world, slot);
            return;
        }

        var table = world.Characters;
        Touch(world, site);
        if (!site.NeedsWork)
        {
            End(world, slot);
            return;
        }

        if (Stalled(world, site))
        {
            // Everything given is built: hand over what is carried, else fetch a missing material (the planner's 115 -> 247), else the work ends.
            if (Carries(cold, site))
            {
                TaskStart.Step(table, slot, CharacterTask.DeliverMaterials);
                cold.BuildBar = 0;
            }
            else if (Source(world, slot, cold, site) is { } source) FetchOrMakeRoom(world, slot, cold, source);
            else End(world, slot);
            return;
        }

        float skill = Engineering(cold);
        float amount = Lerp(0.3f, 2f, Math.Clamp(skill, 0, 100) / 100) * dt;
        int k = site.BuilderCounter;
        if (k > CounterRestart) k = site.BuilderCounter = 0;
        site.BuilderCounter++;
        float scaled = amount * Settings.BuildingSpeed * _constants.BuildSpeed * Falloff[Math.Min(k, CounterCap)];
        if (Data(site.Record) is { IsDoor: true }) scaled *= DoorWorkFactor;   // the door byte (+0x1a0) of a DoorStuff building, FUN_1405595a0
        site.Progress = world.Players.OfCharacter(cold) is { FastBuild: true } ? FastBuildProgress(world, site, dt)
            : site.Rate > 0 ? site.Progress + site.Rate * scaled
            : site.Target;
        if (site.Progress > 0) SetBroken(world, site, false);
        world.Buildings.Touch(site);
        cold.UseSkill(StatsEnumerated.Engineering, world.Tick);
        if (cold.Stats is { } stats && cold.Race is { } race) _xp.Engineering(stats, race, world.FrameSeconds(dt));

        // A repair (a complete building never stalls, so it takes no materials) stops at the target (the clamp is the engine's; Task_Build ends at
        // progress / target >= 1).
        if (site.Complete) site.Progress = MathF.Min(site.Progress, site.Target);
        if (site.Progress >= site.Target && !site.Complete) Finish(world, site);
        else SyncChildren(world, site);
    }

    /// <summary>
    /// The site's progress after a tick of build work with the debug "1s build" (<see cref="PlayerFaction.FastBuild"/>): the whole target in
    /// <see cref="DebugCheats.FastWorkSeconds"/>, an unfinished site no further than its delivered materials (all of it with "Free building").
    /// </summary>
    static float FastBuildProgress(World world, BuildSite site, float dt)
    {
        float next = site.Progress + site.Target * dt / DebugCheats.FastWorkSeconds;
        float cap = site.Complete || FreeBuild(world, site) ? site.Target : MathF.Max(site.Progress, site.Deliverable);
        return MathF.Min(next, cap);
    }

    /// <summary>
    /// Whether a builder at the site waits for materials (<see cref="BuildSite.Stalled"/>). With <see cref="World.CoveredUpgradeFix"/> (Meitou fix,
    /// #1786) an unfinished site with every material delivered is not: an upgrade to a record that needs no more than was delivered keeps its
    /// progress at the new target, and its build work then finishes it (docs/optional-fixes.md "Upgrades that owe nothing"). Nor is a site of a
    /// faction with the debug "Free building" on (<see cref="FreeBuild"/>).
    /// </summary>
    static bool Stalled(World world, BuildSite site) =>
        site.Stalled && !(world.CoveredUpgradeFix && site.Deliverable >= site.Target) && !FreeBuild(world, site);

    /// <summary>
    /// Whether the site's owner has the debug "Free building" on (<see cref="PlayerFaction.FreeBuild"/>): its build work needs no materials, so
    /// nothing is fetched or used and a dismantle gives back only what was delivered before.
    /// </summary>
    static bool FreeBuild(World world, BuildSite site) => world.Players.Of(site.Owner) is { FreeBuild: true };

    /// <summary>
    /// Completes the site: whole, standing, its attached pieces and machine following; the player is told of an own one.
    /// </summary>
    void Finish(World world, BuildSite site)
    {
        if (!site.Upgrading && !site.Ruined && !site.TownBuilt && !FreeBuild(world, site) && site.Target > 0)
            world.Economy?.Built(world, site);

        site.Progress = site.Target;
        site.Complete = true;
        site.Destroyed = false;
        site.Upgrading = false;
        site.Ruined = false;
        world.Buildings.ChangedSite(site);
        SyncChildren(world, site);
        SetBroken(world, site, false);

        // Completion (slot 72, FUN_140562340) switches the machine on (slot 99 with 1), one switched off while unfinished included.
        if (world.Machines.Find(site.Id) is { } machine) machine.PowerOn = true;

        if (world.Players.IsPlayed(site.Owner))
        {
            string name = world.ShownName("place", site.Record, site.Name);
            if (TownLookup.PlayerTownOf(world, site) is { } town && town.Owner == site.Owner)
                world.PostAbout(site.Owner, Loc.Tr("Building '{1}' construction complete at '{2}'.", name, world.ShownName(town)));
            else
                world.PostAbout(site.Owner, Loc.Tr("Building '{1}' construction complete.", name));
        }
    }

    /// <summary>
    /// A builder's or a delivery's touch (Building slot 70, <c>FUN_1405595a0</c>, from the build event and the add-materials task): a destroyed
    /// building is ruined (<see cref="Ruin"/>) and is no longer destroyed; a purchased town ruin gets its shell back; attached wall pieces follow.
    /// One of a faction frozen while its players are away stays as it is.
    /// </summary>
    void Touch(World world, BuildSite site)
    {
        if (!site.Destroyed || world.Offline.Frozen(site.Owner)) return;
        Ruin(world, site);
        site.Destroyed = false;
        if (site.LevelPlacement is not null)
        {
            world.Fixtures.RestoreTownShell(world, site);
            world.SystemOf<PopulationSystem>()?.RebuildStarted(world, site.Id);
        }

        SyncChildren(world, site);
        foreach (var c in world.Buildings.PiecesOf(site.Id))
        {
            if (!c.Destroyed) continue;

            c.Destroyed = c.Ruined = false;
            c.Complete = site.Complete;
            c.Progress = Share(site, c);
        }
    }

    /// <summary>
    /// The first tick on a destroyed building (<b>Verified</b>, <c>FUN_1405595a0</c>): no longer complete, progress 0.4 x target, each delivered
    /// amount floor(delivered x U[0.3, 0.5) + 0.5).
    /// </summary>
    static void Ruin(World world, BuildSite site)
    {
        if (world.Offline.Frozen(site.Owner)) return;

        site.Complete = false;
        site.Ruined = true;
        site.Progress = 0.4f * site.Target;
        if (site.Progress > 0) SetBroken(world, site, false);
        ulong key = Rng.StableHash(site.Id);
        for (int i = 0; i < site.Materials.Length; i++)
        {
            float u = 0.3f + 0.2f * Rng.Float(Rng.Hash(world.Seed, key, RngPurpose.Build, 1000 + (ulong)i));
            site.Materials[i].Delivered = MathF.Floor(site.Materials[i].Delivered * u + 0.5f);
        }

        world.Buildings.ChangedSite(site);
    }

    #endregion

    #region Doors

    /// <summary>
    /// A door's build work counts three times (Building slot 70 with the door byte <c>+0x1a0</c> set, <c>FUN_1405595a0</c>, <b>Verified</b>), for a
    /// door fixture and for a site whose record is a door. The same function never completes a door by its own progress (the parent building does,
    /// <b>Verified</b>); Meitou's door fixtures are whole at progress 1 and no door site is a child that its parent completes, so a door site keeps
    /// the progress test.
    /// </summary>
    public const float DoorWorkFactor = 3;

    /// <summary>
    /// Builders that have worked each door this tick (the 0.75 falloff counter of the door's own Building; per tick as for sites).
    /// </summary>
    readonly Dictionary<string, int> _doorBuilders = new(StringComparer.Ordinal);

    /// <summary>
    /// A door that is broken or below its whole progress (<see cref="Locks.Fixture.DoorProgress"/>, 1 when whole): order 95 and the build work apply.
    /// </summary>
    static bool DoorNeedsWork(Locks.Fixture door) => door.DoorBroken || door.DoorProgress < 1;

    /// <summary>
    /// Gives the character a door to repair (serial phases): it stands, then walks there unless it is there already (<see cref="Begin"/>'s pattern,
    /// the door's work spot).
    /// </summary>
    void BeginDoor(World world, int slot, Locks.Fixture door)
    {
        var table = world.Characters;
        var cold = table.Cold(slot)!;
        ref var n = ref table.Next[slot];
        TaskStart.Stand(table, slot);
        table.SetTask(slot, CharacterTask.Build);
        n.Mode = MoveStart.Start(cold);
        n.TaskTime = 0;
        cold.BuildSite = door.Id;
        cold.BuildBar = 0;
        cold.BuildWorkTick = -1;
        ClearFetch(cold);
        if (!Locks.LockSystem.AtWorkSpot(world, door, n, out var at, out _)) WalkDoor(world, slot, door, at);

        _sweep = true;
    }

    /// <summary>
    /// One <see cref="Schedule"/> step of a door repairer: ends when the door is whole, the worker cannot work or its path ended short; else walks
    /// it to the door. True while it works or walks there.
    /// </summary>
    bool ScheduleDoor(World world, int slot, CharacterCold cold, Locks.Fixture door)
    {
        var table = world.Characters;
        ref var n = ref table.Next[slot];
        if (!Able(cold) || !DoorNeedsWork(door) || !world.Players.MayRepair(WorkOwner(cold), door.Owner)
            || n.Task != (byte)CharacterTask.Build)
        {
            End(world, slot);
            return false;
        }

        const ushort path = (ushort)MoveFlags.AnyPath;
        if (Locks.LockSystem.AtWorkSpot(world, door, n, out var at, out _))
        {
            if ((n.Flags & path) != 0)
            {
                n.Flags = (ushort)(n.Flags & ~path);
                n.PathCursor = 0;
                cold.PathRequest = 0;
            }

            n.TaskTime = 0;
            return true;
        }

        if ((n.Flags & (ushort)MoveFlags.OnItsWay) != 0) return true;
        if (n.TaskTime > 0)
        {
            IgnoreTarget(world, cold, door.Id);
            End(world, slot);
            return false;
        }

        WalkDoor(world, slot, door, at);
        n.TaskTime = PursuitSystem.RepathSeconds;
        return true;
    }

    /// <summary>
    /// Aims the door worker onto the walkable floor at its work spot, keeping the leaf's foot height.
    /// </summary>
    static void WalkDoor(World world, int slot, Locks.Fixture door, Vector2 at)
    {
        var table = world.Characters;
        var cold = table.Cold(slot)!;
        var point = Locks.LockSystem.WorkPoint(world, door, at);
        var floor = world.Walkability.FloorNear(point.X, point.Z, point.Y, MovementSystem.FloorSlack) ?? point;
        var flat = new Vector2(floor.X, floor.Z);
        MovementSystem.Aim(table, slot, flat, MoveStart.Start(cold));
        (cold.GoalHeight, cold.GoalHeightAt) = (floor.Y, flat);
    }

    /// <summary>
    /// A door repairer at its door pushes build work as <see cref="BuildStep"/> does, three times over, on the door's own progress (Building slot 70,
    /// <b>Verified</b>): above 0 the door is no longer broken (slot 98), and the task ends once progress / target reaches 1 (<c>FUN_14034a440</c>). A
    /// complete building never stalls, so no materials. The door's progress is kept as a fraction of its record's target (its materials), where the
    /// original keeps material units.
    /// </summary>
    void DoorStep(World world, int slot, CharacterCold cold, Locks.Fixture door, float dt)
    {
        if (world.Offline.Frozen(door.Owner)) return;

        var table = world.Characters;
        ref var n = ref table.Next[slot];
        if (!Able(cold) || !DoorNeedsWork(door) || !world.Players.MayRepair(WorkOwner(cold), door.Owner)
            || n.Task != (byte)CharacterTask.Build) return;   // Schedule ends it
        if (!Locks.LockSystem.AtWorkSpot(world, door, n, out _, out _) || cold.StaggeredUntil > world.Tick) return;
        cold.BuildWorkTick = world.Tick;
        if (world.Fixtures.DoorSpotOf(door) is { } spot && n.Velocity.X == 0 && n.Velocity.Z == 0)
            n.Yaw = StrictMathF.Atan2(spot.Centre.X - n.Position.X, spot.Centre.Z - n.Position.Z);

        float skill = Engineering(cold);
        float amount = Lerp(0.3f, 2f, Math.Clamp(skill, 0, 100) / 100) * dt;
        _doorBuilders.TryGetValue(door.Id, out int k);
        if (k > CounterRestart) k = 0;
        _doorBuilders[door.Id] = k + 1;
        float scaled = amount * Settings.BuildingSpeed * _constants.BuildSpeed * Falloff[Math.Min(k, CounterCap)] * DoorWorkFactor;
        var data = Data(door.RecordId);

        // A rate of 0 or below, or no target, makes it whole at once (slot 70).
        door.DoorProgress = data is { Rate: > 0, Target: > 0 } ? door.DoorProgress + data.Rate * scaled / data.Target : 1;
        cold.UseSkill(StatsEnumerated.Engineering, world.Tick);
        if (cold.Stats is { } stats && cold.Race is { } race) _xp.Engineering(stats, race, world.FrameSeconds(dt));
        if (door.DoorProgress > 0 && door.DoorBroken)
        {
            door.DoorBroken = false;
            world.Fixtures.Touch(door);
        }

        if (door.DoorProgress >= 1)
        {
            door.DoorProgress = 1;
            End(world, slot);
        }
    }

    #endregion

    #region Materials

    /// <summary>
    /// Registered storage around the builder, in machine order. Contents, permissions and mod filters are evaluated live.
    /// </summary>
    readonly Production.MachineNeighborhood _materialStores = new(MathF.Sqrt(SourceRangeSquared), registeredOnly: true);

    /// <summary>
    /// Nearby producers. Their output can change between consecutive builders.
    /// </summary>
    readonly Production.MachineNeighborhood _materialSuppliers = new(MathF.Sqrt(SourceRangeSquared), registeredOnly: true);

    /// <summary>
    /// One unit of <paramref name="record"/> in the inventory, then in its backpack (<b>Verified</b>, the order of
    /// <c>Task_AddMaterialsToBuilding</c>).
    /// </summary>
    static (ItemInstance Item, Inventory Owner)? Find(Inventory? inventory, string record)
    {
        if (inventory is null) return null;
        foreach (var item in inventory.Items)
            if (item.Record == record && item.Quantity > 0 && item.Contents is null) return (item, inventory);
        if (inventory.Backpack?.Contents is { } bag)
        {
            foreach (var item in bag.Items)
                if (item.Record == record && item.Quantity > 0) return (item, bag);
        }

        return null;
    }

    /// <summary>
    /// The builder's line for a stalled site it has no material for: the game's "I don't have any building materials.", or with
    /// <see cref="World.MissingMaterialsFix"/> (Meitou fix) the materials the site still owes, by their shown names in the site's order ("I don't have
    /// any Iron Plates."), since the game's line reads as a lie from a builder carrying Building Materials for a site that wants Iron Plates.
    /// </summary>
    string MissingLine(World world, BuildSite site)
    {
        if (!world.MissingMaterialsFix) return Loc.Tr("I don't have any building materials.");

        var names = new List<string>();
        foreach (var m in site.Materials)
        {
            if (m.Required <= m.Delivered) continue;

            string name = ShownText.Record(m.Item, _db.Find(m.Item)?.Name ?? m.Item);
            if (!names.Contains(name)) names.Add(name);
        }

        return Loc.Tr("I don't have any {1}.", string.Join(", ", names));
    }

    /// <summary>
    /// The character carries a unit of something the site still needs.
    /// </summary>
    static bool Carries(CharacterCold cold, BuildSite site)
    {
        foreach (var m in site.Materials)
            if (m.Required > m.Delivered && Find(cold.Inventory, m.Item) is not null) return true;
        return false;
    }

    /// <summary>
    /// Where a builder fetches a material from: a building (<paramref name="Site"/>) or a ground item (<paramref name="Ground"/>), and the record it
    /// takes.
    /// </summary>
    readonly record struct MaterialSource(string? Site, int? Ground, string Record);

    /// <summary>
    /// Material queries for one engineer pick share the builder's origin, town reach and current stock, including misses.
    /// </summary>
    sealed class MaterialSearch
    {
        /// <summary>
        /// The first lookup registers the builder's towns and captures their reach.
        /// </summary>
        public TownArea? InTown;

        /// <summary>
        /// The first source found per record, or null when none has stock.
        /// </summary>
        public readonly Dictionary<string, MaterialSource?> Sources = new(StringComparer.Ordinal);
    }

    /// <summary>
    /// The material finder (<b>Verified</b>, the 115 "Finding building mats" target finder <c>FUN_1405a2a60</c> -> <c>FUN_14059d000</c>;
    /// docs/game/buildings-production.md "Material delivery"): for each material still owed, in the site's order, the first that has a source wins: a
    /// loose item of it (<see cref="LooseSource.Nearest"/>), else the player storage holding it within <see cref="SourceRangeSquared"/> that
    /// the storage filters let the builder take it from (<see cref="Items.IStorageFilter"/>; the highest take priority, then the nearest:
    /// <see cref="MaterialStore"/>), else the nearest player machine whose output holds it.
    /// The buildings are those of the builder's town (<see cref="FixtureRegistry.TownCandidates"/>). Engine choices: no per-material memory of the
    /// last source (the original's is a cache emptied at each AI update, so it changes no answer), the exact record (the original also lets any
    /// record of the same type stand in for a non-ITEM material). With <paramref name="beyondCarried"/> (<see cref="FetchOnward"/>), a material the
    /// builder already carries all the site owes of is passed over, and the ranges are measured from the site, so a chain of stops stays near it.
    /// With FetchAllFix, active builders' loads and fetch claims reduce the demand before source selection.
    /// </summary>
    MaterialSource? Source(World world, int slot, CharacterCold cold, BuildSite site, bool beyondCarried = false,
        MaterialSearch? search = null, bool ignoreClaims = false)
    {
        var at = beyondCarried ? site.Position : world.Characters.Next[slot].Position;

        // The buildings are those of the builder's town (FUN_1408cbea0); a world with no town data has no such limit.
        var data = world.SystemOf<PopulationSystem>()?.Data;
        TownArea inTown = search?.InTown ?? (data is null ? default : world.Fixtures.GatherArea(world, data, cold, at));
        if (search is not null) search.InTown = inTown;

        var sources = search?.Sources;
        foreach (var material in site.Materials)
        {
            if (material.Required <= material.Delivered) continue;
            string want = material.Item;
            if (world.FetchAllFix && !ignoreClaims && Unclaimed(world, slot, cold, site, want) <= 0) continue;

            if (sources is null || !sources.TryGetValue(want, out var source))
            {
                source = FindMaterial(world, data, cold, at, want, inTown);
                sources?.Add(want, source);
            }

            if (source is not null) return source;
        }

        return null;
    }

    /// <summary>
    /// The first source for one record at a fixed search origin, independent of which site needs it.
    /// </summary>
    MaterialSource? FindMaterial(World world, PopulationData? data, CharacterCold cold, Vector3 at, string want, in TownArea inTown)
    {
        if (LooseSource.Nearest(world, data, cold, at, want) is { } loose) return new MaterialSource(null, loose.Id, want);

        var from = MaterialStore(world, cold, at, want, inTown) ?? MaterialMachine(world, cold, at, want, inTown);

        return from is null ? null : new MaterialSource(from, null, want);
    }

    /// <summary>
    /// The builder's faction's complete storage within <see cref="SourceRangeSquared"/> of <paramref name="at"/> (and in its town) holding a loose
    /// stack of <paramref name="want"/> that the storage filters let it take from (<see cref="Items.IStorageFilter"/>): the one of the highest take
    /// priority (<see cref="Items.IStoragePriority"/>, engine API), the nearest among equals (a tie keeps the first); null with none.
    /// </summary>
    string? MaterialStore(World world, CharacterCold cold, Vector3 at, string want, in TownArea inTown)
    {
        string? store = null;
        float storeGap = float.MaxValue;
        var storeRank = Items.StoragePriority.Forbidden;
        foreach (var m in _materialStores.WithinFor(world, world.Buildings.Revision, world.Machines.Stores, at, WorkOwner(cold),
            includeOpen: true, world.Machines.StoresRevision))
        {
            if (!m.Data.IsStorage || m.Storage is not { } inv || OwnSource(world, cold, m, at, inTown) is not { } d) continue;

            bool nearer = d < storeGap;
            if (!nearer && !world.StorageMayOutrank(storeRank) || Stack(inv, want) is null) continue;

            var rank = world.StorageRank(cold, m.Site, Items.StorageUse.Take, want);
            if (rank == Items.StoragePriority.Forbidden || rank < storeRank || rank == storeRank && !nearer) continue;

            (store, storeGap, storeRank) = (m.Site, d, rank);
        }

        return store;
    }

    /// <summary>
    /// The builder's faction's nearest complete machine within <see cref="SourceRangeSquared"/> of <paramref name="at"/> (and in its town) whose
    /// output holds <paramref name="want"/> (a tie keeps the first); null with none.
    /// </summary>
    string? MaterialMachine(World world, CharacterCold cold, Vector3 at, string want, in TownArea inTown)
    {
        string? machine = null;
        float machineGap = float.MaxValue;
        foreach (var m in _materialSuppliers.WithinFor(world, world.Buildings.Revision, world.Machines.Suppliers, at, WorkOwner(cold),
            includeOpen: true, world.Machines.SuppliersRevision))
        {
            if (m.Data.IsStorage || m.Output is not { Count: > 0 } output || output.Recipe.Item != want) continue;
            if (OwnSource(world, cold, m, at, inTown) is not { } d) continue;

            if (d < machineGap) (machine, machineGap) = (m.Site, d);
        }

        return machine;
    }

    /// <summary>
    /// The squared distance from <paramref name="at"/> to a complete building of the builder's faction, or one marked for public use
    /// (<see cref="BuildSite.PublicUse"/>), within <see cref="SourceRangeSquared"/> and in its town (<paramref name="inTown"/>, default: no limit);
    /// null for any other.
    /// </summary>
    static float? OwnSource(World world, CharacterCold cold, Production.Machine m, Vector3 at, in TownArea inTown)
    {
        if (world.Buildings.Find(m.Site) is not { Complete: true } building
            || !world.Players.MayUseSite(WorkOwner(cold), building))
            return null;

        float d = Vector3.DistanceSquared(building.Position, at);
        if (d > SourceRangeSquared || !inTown.Contains(building.Position)) return null;

        return d;
    }

    /// <summary>
    /// A loose stack of <paramref name="record"/> in a storage's grid.
    /// </summary>
    static ItemInstance? Stack(Inventory storage, string record) =>
        storage.Items.Find(i => i.Record == record && i.Section == "main" && i.Quantity > 0 && i.Contents is null);

    /// <summary>
    /// Sends a builder for a material (serial phases); <c>Schedule</c> walks it there.
    /// </summary>
    static void Fetch(World world, int slot, CharacterCold cold, MaterialSource source)
    {
        var table = world.Characters;
        TaskStart.Stand(table, slot);
        ref var n = ref table.Next[slot];
        TaskStart.Step(table, slot, CharacterTask.FetchMaterials);
        n.Mode = MoveStart.Start(cold);
        n.TaskTime = 0;
        cold.BuildBar = 0;
        cold.FetchSite = source.Site;
        cold.FetchItem = source.Ground;
        cold.FetchRecord = source.Record;
    }

    /// <summary>
    /// A fetcher goes back to building its site (it walks there next <c>Schedule</c>).
    /// </summary>
    static void BackToSite(CharacterTable table, int slot, CharacterCold cold)
    {
        ref var n = ref table.Next[slot];
        ClearFetch(cold);
        TaskStart.Step(table, slot, CharacterTask.Build);
        n.Flags = (ushort)(n.Flags & ~(ushort)MoveFlags.AnyPath);
        n.TaskTime = 0;
    }

    /// <summary>
    /// A fetcher whose source failed (its walk ended short, or the source is gone) decides again where it stands, as the planner replans the
    /// building row from the failed 247 (docs/game/buildings-production.md "Material delivery"): back to the site when the site is not stalled any
    /// more or it carries a material for it, else to another source (the failed loose item is ignored now), else the work ends. Walking back to
    /// the site empty-handed only sent it for the same material again (#1487).
    /// </summary>
    void FetchFailed(World world, int slot, CharacterCold cold, BuildSite site)
    {
        ClearFetch(cold);
        if (!Stalled(world, site) || Carries(cold, site)) BackToSite(world.Characters, slot, cold);
        else if (Source(world, slot, cold, site) is { } source) FetchOrMakeRoom(world, slot, cold, source);
        else End(world, slot);
    }

    /// <summary>
    /// A fetcher at its source: a loose item goes into the inventory whole (what does not fit stays on the ground, <c>Task_Pickup</c>); a building
    /// gives up to <see cref="PickupUnits"/> units, or with <see cref="World.FetchAllFix"/> the units the site still owes, while the character has
    /// room (<b>Verified</b>, <c>Task_EmptyMachine</c> update <c>FUN_14033cd10</c>; the original takes the first record the building lists, Meitou the
    /// material). With something taken it goes on (<see cref="FetchOnward"/>); with nothing taken but something the site owes carried (with
    /// <see cref="World.FetchAllFix"/>: a later stop of <see cref="FetchOnward"/>'s, emptied meanwhile) it goes on as well, else the work ends.
    /// </summary>
    void FetchStep(World world, int slot, CharacterCold cold, BuildSite site)
    {
        int taken = 0;
        if (cold.Inventory is { } inv && cold.FetchRecord is { } record)
        {
            int limit = world.FetchAllFix ? Unclaimed(world, slot, cold, site, record, pickingUp: true) : int.MaxValue;
            if (cold.FetchItem is { } id && world.GroundItems.Find(id) is { } loose)
                taken = PickUpLoose(world, slot, inv, id, loose, limit);
            else if (cold.FetchSite is { } from && world.Machines.Find(from) is { } m)
            {
                if (!world.FetchAllFix) limit = PickupUnits;
                taken = TakeFrom(world, m, inv, record, limit);
            }
        }

        if (taken > 0) FetchOnward(world, slot, cold, site);
        else if (Onward(world, cold, site)) FetchOnward(world, slot, cold, site);
        else if (cold.FetchRecord is { } wanted && !HasRoom(cold, wanted)) NoRoom(world, slot, cold);
        else End(world, slot);
    }

    /// <summary>
    /// A fetcher that took something: with <see cref="World.FetchAllFix"/> it goes on to the next source of what the site still owes beyond what it
    /// carries while a unit of that fits (#2805), so stock spread over several storages is one trip, not one per storage; else, or with no such
    /// source, back to the site. The original takes 2 units from one building a trip.
    /// </summary>
    void FetchOnward(World world, int slot, CharacterCold cold, BuildSite site)
    {
        if (world.FetchAllFix && Source(world, slot, cold, site, beyondCarried: true) is { } next && HasRoom(cold, next.Record))
        {
            Fetch(world, slot, cold, next);
            return;
        }

        BackToSite(world.Characters, slot, cold);
    }

    /// <summary>
    /// Sends a builder for a material when a unit of it fits its inventory or backpack: 247 Collecting resource needs state 82
    /// <c>gotInventoryRoomForResources</c>, which no row provides, so without room the plan fails (docs/game/buildings-production.md "Material
    /// delivery"); then <see cref="NoRoom"/>.
    /// </summary>
    void FetchOrMakeRoom(World world, int slot, CharacterCold cold, MaterialSource source)
    {
        if (HasRoom(cold, source.Record)) Fetch(world, slot, cold, source);
        else NoRoom(world, slot, cold);
    }

    /// <summary>
    /// Whether a unit of <paramref name="record"/> fits the character's inventory or backpack (state 82 <c>FUN_14059bd80</c>, <b>Verified</b>; of a
    /// storage, the engine reading of <c>AiSystem</c>'s 82: the record fetched).
    /// </summary>
    bool HasRoom(CharacterCold cold, string record) =>
        cold.Inventory is { } inv && _items.Create(record, 1) is { } one && inv.HasRoomFor(one);

    /// <summary>
    /// A builder's plan for <paramref name="site"/> fails on state 82: the site is stalled, the builder carries nothing it still needs, and a
    /// source has a material no unit of which fits its inventory or backpack (<see cref="HasRoom"/>). False when no source is found (another
    /// failure, <see cref="WeighSite"/>).
    /// </summary>
    internal bool NoRoomToFetch(World world, int slot, CharacterCold cold, BuildSite site) =>
        Root(world.Buildings, site) is { } root && Stalled(world, root) && !Carries(cold, root) && Source(world, slot, cold, root) is { } source
            && !HasRoom(cold, source.Record);

    /// <summary>
    /// Whether row 125's plan on the engineer finder's pick can be made: a pick whose plan fails on state 82 (<see cref="NoRoomToFetch"/>)
    /// fails the job, which the pick passes over for the next candidate (<c>FUN_14050df10</c>, docs/game/ai-tasks.md "Pick"); the finder is not
    /// asked for another site. With <see cref="World.KeepMaterialsFix"/> the job runs when the builder can make room first
    /// (<see cref="Production.ProductionSystem.CanMakeRoom"/>).
    /// </summary>
    internal bool EngineerPlans(World world, int slot, EngineerTarget pick)
    {
        var cold = world.Characters.Cold(slot)!;
        if (pick.Site is not { } site || !NoRoomToFetch(world, slot, cold, site)) return true;

        return world.KeepMaterialsFix && world.SystemOf<Production.ProductionSystem>()?.CanMakeRoom(world, slot) == true;
    }

    /// <summary>
    /// A builder with no room for the material it needs: the plan fails and the work ends, so the job pass takes its next job (an order stays
    /// queued, <see cref="IOrderOwner.CanRun"/>). With <see cref="World.KeepMaterialsFix"/>, on the builder job, it first ditches resources into a
    /// storage when its squad's Ditch items is on and a storage near takes some (<see cref="Production.ProductionSystem.MakeRoom"/>), the builder
    /// job going on through the trip.
    /// </summary>
    void NoRoom(World world, int slot, CharacterCold cold)
    {
        bool job = cold.Running is { Source: TaskSource.Job, Implicit: false, Row: TaskType.JobBuilder or TaskType.Build } run && run.Job >= 0;
        var production = world.SystemOf<Production.ProductionSystem>();
        if (world.KeepMaterialsFix && job && production?.MakeRoom(world, slot, cold.Running!.Job) == true) return;

        End(world, slot);
    }

    /// <summary>
    /// Picks up a loose material item whole, or what of it fits (<c>Task_Pickup</c>); the units taken.
    /// </summary>
    static int PickUpLoose(World world, int slot, Inventory inv, int id, GroundItem loose, int limit)
    {
        if (limit <= 0) return 0;

        int before = Math.Min(loose.Item.Quantity, limit);
        var item = before == loose.Item.Quantity ? loose.Item : loose.Item.WithQuantity(before);
        int taken;
        if (inv.Add(item))
        {
            taken = before;
            if (ReferenceEquals(item, loose.Item)) world.GroundItems.Take(id);
            else loose.Item.Quantity -= taken;
        }
        else
        {
            taken = before - item.Quantity;
            if (!ReferenceEquals(item, loose.Item)) loose.Item.Quantity -= taken;
        }

        if (taken > 0) world.EmitSound(SoundKind.PickedUp, slot, world.Characters.Next[slot].Position);
        return taken;
    }

    /// <summary>
    /// Moves up to <paramref name="limit"/> units of <paramref name="record"/> from a storage's grid or a machine's output into the inventory, one
    /// at a time while it has room; the units taken.
    /// </summary>
    int TakeFrom(World world, Production.Machine m, Inventory inv, string record, int limit)
    {
        int taken = 0;
        for (; taken < limit; taken++)
        {
            if (m.Storage is { } storage && m.Data.IsStorage)
            {
                if (Stack(storage, record) is not { } stack || !inv.Add(stack.WithQuantity(1))) break;
                storage.RemoveOne(stack);
            }
            else if (m.Output is { Count: > 0 } output && output.Recipe.Item == record && _items.Create(record, 1) is { } unit)
            {
                if (!inv.Add(unit)) break;
                output.Count--;
            }
            else break;
        }

        if (taken > 0) world.Machines.Touch();
        return taken;
    }

    /// <summary>
    /// Demand left after this builder's load, other active builders' loads and their fetch claims. At pickup, earlier slots have first claim,
    /// so fetches restored from an older save cannot wait on each other. Claims are derived from live tasks and vanish on interruption.
    /// </summary>
    int Unclaimed(World world, int slot, CharacterCold cold, BuildSite site, string record, bool pickingUp = false)
    {
        int left = Owed(site, record) - (cold.Inventory is { } inv ? Count(inv, record) : 0);
        var table = world.Characters;
        foreach (int other in table.Slots(ColdColumn.BuildSite))
        {
            if (other == slot || MaterialWorker(world, other, site) is not { Inventory: { } load }) continue;

            left -= Count(load, record);
        }

        if (left <= 0) return 0;
        Dictionary<int, int>? looseLeft = null;
        Dictionary<string, int>? siteLeft = null;
        foreach (int other in table.Slots(ColdColumn.BuildSite))
        {
            if (other == slot || pickingUp && other > slot || table.Next[other].Task != (byte)CharacterTask.FetchMaterials) continue;
            if (MaterialWorker(world, other, site) is not { } worker || worker.FetchRecord != record) continue;

            int taken = FetchCapacity(world, worker, record, left, ref looseLeft, ref siteLeft);
            left -= taken;
            if (left <= 0) return 0;
        }

        return left;
    }

    /// <summary>
    /// A living, available builder whose current task can deliver materials to this root site; stale task targets hold no claim.
    /// </summary>
    static CharacterCold? MaterialWorker(World world, int slot, BuildSite site)
    {
        var table = world.Characters;
        ref var hot = ref table.Next[slot];
        if (!hot.Alive || !IsWork(hot.Task) || hot.Task == (byte)CharacterTask.Dismantle) return null;
        var cold = table.Cold(slot)!;
        if (!Able(cold) || world.Offline.Frozen(WorkOwner(cold)) || cold.BuildSite is not { } id) return null;

        return Root(world.Buildings, world.Buildings.Find(id))?.Id == site.Id ? cold : null;
    }

    /// <summary>
    /// The units an active fetch can supply from its current source, bounded by shared source stock, inventory room and remaining demand. No
    /// inventory is changed or copied.
    /// </summary>
    int FetchCapacity(World world, CharacterCold cold, string record, int demand,
        ref Dictionary<int, int>? looseLeft, ref Dictionary<string, int>? siteLeft)
    {
        int stock = 0;
        int? looseKey = null;
        string? siteKey = null;
        if (cold.FetchItem is { } id && world.GroundItems.Find(id) is { } loose)
        {
            looseKey = id;
            looseLeft ??= [];
            if (!looseLeft.TryGetValue(id, out stock)) stock = loose.Item.Quantity;
        }
        else if (cold.FetchSite is { } from && world.Machines.Find(from) is { } machine)
        {
            siteKey = from;
            siteLeft ??= new(StringComparer.Ordinal);
            if (!siteLeft.TryGetValue(from, out stock))
            {
                if (machine.Data.IsStorage && machine.Storage is { } store)
                {
                    foreach (var item in store.Items)
                        if (item.Record == record && item.Section == "main" && item.Contents is null) stock += item.Quantity;
                }
                else if (machine.Output is { } output && output.Recipe.Item == record) stock = output.Count;
            }
        }

        if (stock <= 0 || cold.Inventory is not { } inventory || _items.Create(record, 1) is not { } unit) return 0;

        int limit = Math.Min(stock, demand);
        int count = Math.Min(limit, InventoryRoom(inventory, unit, limit));
        if (looseKey is { } lk) looseLeft![lk] = stock - count;
        else if (siteKey is { } sk) siteLeft![sk] = stock - count;
        return count;
    }

    /// <summary>
    /// Units of <paramref name="unit"/> (capped at <paramref name="limit"/>) that fit in <paramref name="inventory"/> and its backpack without
    /// allocating copies: counts stack top-up room plus non-overlapping free grid cells.
    /// </summary>
    static int InventoryRoom(Inventory inventory, ItemInstance unit, int limit)
    {
        int total = SectionRoom(inventory, "main", unit, limit);
        if (total < limit && InventoryCommands.FitsInBag(unit, inventory.Backpack) && inventory.Backpack?.Contents is { } bag)
            total += SectionRoom(bag, "backpack_content", unit, limit - total);

        return Math.Min(total, limit);
    }

    /// <summary>
    /// Units of <paramref name="unit"/> (capped at <paramref name="limit"/>) that fit in one inventory <paramref name="section"/>.
    /// </summary>
    static int SectionRoom(Inventory inv, string section, ItemInstance unit, int limit)
    {
        int stackLimit = Math.Max(inv.LimitOf(unit), 1);
        int room = 0;
        if (stackLimit > 1)
        {
            foreach (var other in inv.Items)
            {
                if (other.Section != section || !Inventory.SameStack(other, unit) || other.Contents is not null) continue;
                room += Math.Max(stackLimit - other.Quantity, 0);
                if (room >= limit) return limit;
            }
        }

        int w = Math.Max(unit.Width, 1), h = Math.Max(unit.Height, 1);
        if (w > inv.Width || h > inv.Height) return room;

        int cells = inv.Width * inv.Height;
        Span<bool> used = cells <= 256 ? stackalloc bool[cells] : new bool[cells];
        foreach (var item in inv.Items)
        {
            if (item.Section != section) continue;
            int iw = item.Rotated ? item.Height : item.Width;
            int ih = item.Rotated ? item.Width : item.Height;
            for (int y = Math.Max(0, item.Y); y < Math.Min(inv.Height, item.Y + ih); y++)
                for (int x = Math.Max(0, item.X); x < Math.Min(inv.Width, item.X + iw); x++)
                    used[y * inv.Width + x] = true;
        }

        for (int y = 0; y <= inv.Height - h; y++)
        {
            for (int x = 0; x <= inv.Width - w; x++)
            {
                bool fits = true;
                for (int dy = 0; dy < h && fits; dy++)
                    for (int dx = 0; dx < w; dx++)
                        if (used[(y + dy) * inv.Width + x + dx]) { fits = false; break; }

                if (!fits) continue;
                for (int dy = 0; dy < h; dy++)
                    for (int dx = 0; dx < w; dx++)
                        used[(y + dy) * inv.Width + x + dx] = true;
                room += stackLimit;
                if (room >= limit) return limit;
            }
        }

        return room;
    }

    /// <summary>
    /// Whether a fetcher is on a later stop of <see cref="FetchOnward"/>'s: the fix is on and it carries something the site owes.
    /// </summary>
    static bool Onward(World world, CharacterCold cold, BuildSite site) => world.FetchAllFix && Carries(cold, site);

    /// <summary>
    /// The whole units of <paramref name="record"/> the site still owes (required less delivered, over all its entries of that record).
    /// </summary>
    static int Owed(BuildSite site, string record)
    {
        float owed = 0;
        foreach (var m in site.Materials)
            if (m.Item == record && m.Required > m.Delivered) owed += m.Required - m.Delivered;
        return (int)MathF.Ceiling(owed);
    }

    /// <summary>
    /// The units of <paramref name="record"/> in the inventory and its backpack, as delivery finds them (<see cref="Find"/>).
    /// </summary>
    static int Count(Inventory inv, string record)
    {
        int count = 0;
        foreach (var item in inv.Items)
            if (item.Record == record && item.Contents is null) count += item.Quantity;
        if (inv.Backpack?.Contents is { } bag)
        {
            foreach (var item in bag.Items)
                if (item.Record == record) count += item.Quantity;
        }

        return count;
    }

    /// <summary>
    /// One deliverer's step: the delivery bar fills, and when full one of each owed material carried goes into the site (with
    /// <see cref="World.FetchAllFix"/> all it carries of each, <see cref="Give"/>); the bar fills again while an owed material is still carried, then
    /// back to building (docs/game/buildings-production.md "Material delivery").
    /// </summary>
    void DeliverStep(World world, int slot, CharacterCold cold, BuildSite site, float dt)
    {
        if (world.Offline.Frozen(site.Owner)) return;

        var table = world.Characters;
        Touch(world, site);
        cold.BuildBar += dt * BarRate;
        if (cold.BuildBar < 1) return;
        cold.BuildBar = 0;
        int given = 0;
        foreach (var m in site.Materials)
            given += Give(world, slot, cold, site, m);

        if (given > 0) world.Buildings.Touch(site);

        // The task goes on while something owed is carried (Task_AddMaterialsToBuilding), so a builder hands over all it brought before building.
        if (given > 0 && Carries(cold, site)) return;

        // On with building; with nothing handed over the planner's next step is the building task's own (fetch or end when stalled).
        TaskStart.Step(table, slot, CharacterTask.Build);
    }

    /// <summary>
    /// Hands one full delivery bar's worth of material slot <paramref name="m"/> over: one unit while it is owed and carried
    /// (<b>Verified</b>, <c>FUN_14054a3a0</c>), or with <see cref="World.FetchAllFix"/> every carried unit while it is owed, since a builder that
    /// fetched the whole load would otherwise feed it in one unit per 5 s, each unit un-stalling the site for a moment and sending the other engineers
    /// there and back (#1999). The units given.
    /// </summary>
    static int Give(World world, int slot, CharacterCold cold, BuildSite site, MaterialSlot m)
    {
        int given = 0;
        while (m.Required > m.Delivered && (given == 0 || world.FetchAllFix) && Find(cold.Inventory, m.Item) is { } found)
        {
            found.Owner.RemoveOne(found.Item);
            m.Delivered += 1;
            given++;
        }

        if (given > 0) ItemUseObservers.Report(world, ItemUseKind.BuildingMaterial, m.Item, world.Characters.IdOf(slot), site.Id, given, true);
        return given;
    }

    #endregion

    #region Dismantling

    /// <summary>
    /// The selection panel's refusal while other buildings are mounted on the site (<b>Verified</b> string, slot 84 <c>FUN_14054db30</c>).
    /// </summary>
    public const string MountedRefusal = "You cannot delete this building while it has mounted buildings.";

    /// <summary>
    /// The least half-width of the refund's drop square (<see cref="Refund"/>).
    /// </summary>
    const float RefundSpread = 20;

    /// <summary>
    /// How far from the building's height the floor a refunded item is moved onto may be (<see cref="ItemSpot"/>; engine choice: under the 15
    /// the ground showed below a house's floor through a research bench's hole, #2662).
    /// </summary>
    const float RefundFloorSlack = 5;

    /// <summary>
    /// A machine's broken flag (UseableStuff <c>setBroken</c>, <c>+0x3b6</c>; plain buildings have none, docs/game/buildings-production.md "Broken
    /// machines"): every dismantle step sets it (<c>Building::addDismantleProgress</c> <c>FUN_1402a2860</c>); a build step leaving progress above 0
    /// (<c>FUN_1405595a0</c>) and completion (<c>FUN_140562340</c>) clear it. A cage's or safe's own lock follows it
    /// (<see cref="Locks.LockState.OwnerBroken"/>).
    /// </summary>
    static void SetBroken(World world, BuildSite site, bool broken)
    {
        if (world.Machines.Find(site.Id) is { } m && m.Broken != broken) m.Broken = broken;
        if (world.Fixtures.Find(site.Id)?.Lock is { } own) own.OwnerBroken = broken;
    }

    /// <summary>
    /// Whether <paramref name="cold"/> may still dismantle <paramref name="site"/> (same owner, player-built, and not blocked by an active lease).
    /// </summary>
    static bool CanDismantleSite(World world, BuildSite site, CharacterCold cold) =>
        site.Owner == WorkOwner(cold) && !site.TownBuilt && RentalRefusal(world, site.Id) is null;

    /// <summary>
    /// One dismantler's step: a complete building first drops below its target, then the progress falls; at nothing the materials are refunded and
    /// the building goes with its mounted turrets.
    /// </summary>
    void DismantleStep(World world, int slot, CharacterCold cold, BuildSite site, float dt)
    {
        if (world.Offline.Frozen(site.Owner)) return;
        if (!CanDismantleSite(world, site, cold))
        {
            End(world, slot);
            return;
        }

        if (site.Complete)
        {
            // A complete building drops to target - 1 first and stops being complete.
            site.Complete = false;
            site.Progress = MathF.Min(site.Progress, MathF.Max(site.Target - 1, 0));
            world.Buildings.ChangedSite(site);
        }

        float amount = dt * Lerp(0.05f, 4f, Math.Clamp(Engineering(cold), 0, 100) / 100) * 4;
        site.Progress = site.Rate > 0 ? site.Progress - amount * site.Rate : 0;
        site.Dismantling = true;
        SetBroken(world, site, true);
        world.Buildings.Touch(site);
        SyncChildren(world, site);
        cold.UseSkill(StatsEnumerated.Engineering, world.Tick);
        if (cold.Stats is { } stats && cold.Race is { } race) _xp.Engineering(stats, race, world.FrameSeconds(dt));
        if (site.Progress > 0) return;
        Refund(world, site);
        foreach (var c in world.Buildings.PiecesOf(site.Id)) Refund(world, c);   // nothing unless a save from before the link gave it materials
        world.EmitSound(SoundKind.DismantleDone, slot, world.Characters.Next[slot].Position);
        DestroyMountedTurrets(world, site);
        Remove(world, site);
    }

    /// <summary>
    /// The turrets mounted on a building go with it when its dismantle completes, without a refund (<b>Verified</b>, <c>FUN_1402a2860</c>:
    /// <c>BuildingFinderTurretsOnCertainBuilding</c> and the destroy routine <c>FUN_140799af0</c> with the reason "dismantled"): the turrets that
    /// stand on it or, loaded from a save, name it as their mount (<see cref="BuildSite.Container"/>). A gunner's Operate task ends because its
    /// site is gone.
    /// </summary>
    void DestroyMountedTurrets(World world, BuildSite site)
    {
        foreach (var child in world.Buildings.All.Where(o => o.Container == site.Id).ToList())
            if (Combat.PlacedTurrets.PostOf(_db, child) is not null) Remove(world, child);
    }

    /// <summary>
    /// The panel's Dismantle after its confirmation (<c>Building::confirmDismantle</c> <c>FUN_14054fea0</c>, <b>Observed</b>): refused with
    /// <see cref="MountedRefusal"/> while a building other than furniture stands in it or is mounted on it (the panel's own test, engine
    /// reading: Meitou's mounted buildings are the non-furniture children and the loaded turrets that name it as their mount); otherwise its
    /// furniture is destroyed (no refund) and the dismantle step runs with an endless amount
    /// (slot 73 with <c>FLT_MAX</c>), so the site goes at once with the usual refund.
    /// </summary>
    void DismantleAtOnce(World world, BuildSite site)
    {
        if (world.Offline.Frozen(site.Owner)) return;

        var children = world.Buildings.All.Where(o => o.Container == site.Id).ToList();
        if (HasMountedBuilding(children))
        {
            world.PostAbout(site.Owner, MountedRefusal);
            return;
        }

        FinishDismantle(world, site, children);
    }

    /// <summary>
    /// A server operator dismantles <paramref name="siteId"/> at once (RCON <c>dismantle</c>, docs/dedicated-server.md "RCON"): follows a wall
    /// piece to its root, refuses level buildings, admin town-built sites, active leases and buildings holding non-furniture children, destroys
    /// interior furniture without refund, refunds the site's and attached wall pieces' delivered materials onto the ground, and removes it.
    /// </summary>
    internal (string Id, string Name, int FurnitureRemoved)? OperatorDismantle(World world, string siteId, out string error)
    {
        var reg = world.Buildings;
        if (reg.Find(siteId) is not { } found)
        {
            error = $"no building '{siteId}'";
            return null;
        }

        var site = Root(reg, found)!;
        if (site.LevelPlacement is not null)
        {
            error = $"'{site.Id}' is a level building (use 'ruin' for town houses)";
            return null;
        }

        if (site.TownBuilt)
        {
            error = $"'{site.Id}' is a town-built building (use 'unbuild' to remove without refund)";
            return null;
        }

        if (RentalRefusal(world, site.Id) is { } leaseError)
        {
            error = leaseError;
            return null;
        }

        var children = reg.All.Where(o => o.Container == site.Id).ToList();
        if (HasMountedBuilding(children))
        {
            error = MountedRefusal;
            return null;
        }

        string id = site.Id;
        string name = site.CustomName ?? (site.Name.Length > 0 ? site.Name : _db.Find(site.Record)?.Name ?? site.Record);
        int furniture = children.Count;
        world.RunOperatorStep(() => FinishDismantle(world, site, children));
        error = "";
        return (id, name, furniture);
    }

    /// <summary>
    /// Whether any child in <paramref name="children"/> blocks dismantling (anything other than interior furniture or a node).
    /// </summary>
    bool HasMountedBuilding(List<BuildSite> children) =>
        children.Any(o => Data(o.Record) is not ({ IsInteriorFurniture: true } or { IsNode: true }));

    /// <summary>
    /// Summary returned by <see cref="OperatorDismantleBulk"/>.
    /// </summary>
    internal readonly record struct BulkDismantleResult(int Buildings, int FurnitureRemoved, int ItemsStashed, int FactionsAffected,
        int SkippedMounted, int SkippedLeased);

    /// <summary>
    /// A server operator dismantles player-built buildings matching <paramref name="ownerFilter"/> and/or within <paramref name="radius"/> of
    /// <paramref name="centre"/> (RCON <c>dismantle --all</c> / <c>--radius</c>): puts every refunded ingredient into each owner faction's
    /// <see cref="DismantleStash"/>, increments its removed count, and posts an immediate notice to online members.
    /// </summary>
    internal BulkDismantleResult OperatorDismantleBulk(World world, PlayerFaction? ownerFilter, Vector2? centre, float? radius) =>
        DismantleBulk(world, ownerFilter, centre, radius, insideStep: false);

    /// <summary>
    /// Automatically dismantles all player-built buildings of an inactive, solo, unallied faction during <see cref="World.MaintainServer"/>
    /// (<c>TablePhase.Inputs</c>), placing refunded ingredients into its <see cref="DismantleStash"/> for collection on login.
    /// </summary>
    internal BulkDismantleResult DismantleAbandoned(World world, PlayerFaction owner) =>
        DismantleBulk(world, owner, centre: null, radius: null, insideStep: true);

    /// <summary>
    /// Shared implementation for operator and automatic abandoned-building bulk dismantles.
    /// </summary>
    BulkDismantleResult DismantleBulk(World world, PlayerFaction? ownerFilter, Vector2? centre, float? radius, bool insideStep)
    {
        var reg = world.Buildings;
        var roots = new List<BuildSite>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var candidate in reg.All)
        {
            if (candidate.LevelPlacement is not null || candidate.TownBuilt) continue;
            if (world.Players.Of(candidate.Owner) is null) continue;
            if (ownerFilter is not null && candidate.Owner != ownerFilter.Index) continue;
            if (centre is { } c && radius is { } r
                && Vector2.Distance(new Vector2(candidate.Position.X, candidate.Position.Z), c) > r)
                continue;

            var site = Root(reg, candidate)!;
            if (site.LevelPlacement is not null || site.TownBuilt || !seen.Add(site.Id)) continue;
            if (ownerFilter is not null && site.Owner != ownerFilter.Index) continue;
            if (world.Players.Of(site.Owner) is null) continue;

            roots.Add(site);
        }

        if (roots.Count == 0) return default;

        // Dismantle child structures (e.g. turrets mounted on roofs/walls) before their parents so they refund cleanly into their owners' stashes.
        roots.Sort((a, b) => SiteDepth(reg, b).CompareTo(SiteDepth(reg, a)));

        int buildings = 0, furniture = 0, skippedMounted = 0, skippedLeased = 0;
        var byFaction = new Dictionary<int, (int Removed, Dictionary<string, int> Items)>();
        void Run()
        {
            foreach (var site in roots)
            {
                if (reg.Find(site.Id) is not { } current) continue;
                if (RentalRefusal(world, current.Id) is not null)
                {
                    skippedLeased++;
                    continue;
                }

                var children = reg.All.Where(o => o.Container == current.Id).ToList();
                if (HasMountedBuilding(children))
                {
                    skippedMounted++;
                    continue;
                }

                if (!byFaction.TryGetValue(current.Owner, out var bucket))
                    byFaction[current.Owner] = bucket = (0, new Dictionary<string, int>(StringComparer.Ordinal));

                FinishDismantleToStash(world, current, children, bucket.Items);
                byFaction[current.Owner] = (bucket.Removed + 1, bucket.Items);
                buildings++;
                furniture += children.Count;
            }

            if (buildings > 0) reg.Touch();
        }

        if (insideStep) Run();
        else world.RunOperatorStep(Run);

        int totalItems = 0;
        foreach (var (ownerIndex, (removed, items)) in byFaction)
        {
            if (world.Players.Of(ownerIndex) is not { } faction || removed <= 0) continue;

            foreach (var (record, qty) in items)
            {
                faction.DismantleStash.Add(record, qty);
                totalItems += qty;
            }

            faction.DismantleStash.AddRemoved(removed);
            world.Post(faction, DismantleStash.NoticeText(removed, items.Count > 0));
        }

        return new BulkDismantleResult(buildings, furniture, totalItems, byFaction.Count, skippedMounted, skippedLeased);
    }

    /// <summary>
    /// Nesting depth of <paramref name="site"/> via <see cref="BuildSite.Container"/> so children dismantle before their parents.
    /// </summary>
    static int SiteDepth(BuildingRegistry reg, BuildSite site)
    {
        int depth = 0;
        var cur = site;
        for (int guard = 0; guard < 16 && cur.Container is { } parentId && reg.Find(parentId) is { } parent; guard++)
        {
            depth++;
            cur = parent;
        }

        return depth;
    }

    /// <summary>
    /// Destroys interior <paramref name="children"/>, refunds <paramref name="site"/> and attached wall pieces into <paramref name="into"/>, and
    /// removes <paramref name="site"/>.
    /// </summary>
    void FinishDismantleToStash(World world, BuildSite site, List<BuildSite> children, Dictionary<string, int> into)
    {
        var reg = world.Buildings;
        foreach (var child in children) Remove(world, child);

        site.Complete = false;
        site.Progress = 0;
        site.Dismantling = true;
        SetBroken(world, site, true);
        RefundTo(world, site, into);
        foreach (var c in reg.PiecesOf(site.Id)) RefundTo(world, c, into);
        Remove(world, site);
    }

    /// <summary>
    /// Destroys interior <paramref name="children"/>, refunds <paramref name="site"/> and any attached wall pieces, removes <paramref name="site"/>,
    /// and marks the registry changed.
    /// </summary>
    void FinishDismantle(World world, BuildSite site, List<BuildSite> children)
    {
        var reg = world.Buildings;
        foreach (var furniture in children) Remove(world, furniture);
        site.Complete = false;
        site.Progress = 0;
        site.Dismantling = true;
        SetBroken(world, site, true);
        Refund(world, site);
        foreach (var c in reg.PiecesOf(site.Id)) Refund(world, c);
        Remove(world, site);
        reg.Touch();
    }

    /// <summary>
    /// The refund (<b>Verified</b>, <c>FUN_14029dc10</c>): each entry with something delivered gives <c>max(1, trunc(U[m, 1) x delivered))</c> units,
    /// m = CONSTANTS <c>min dismantle materials percentage</c> / 100, each a ground item of its own at a random point of the building's bounds.
    /// Engine choice: the bounds are the square of the footprint radius (at least <see cref="RefundSpread"/>) about the building's position.
    /// </summary>
    void Refund(World world, BuildSite site) => RefundTo(world, site, into: null);

    /// <summary>
    /// Computes the dismantle refund for <paramref name="site"/>, dropping items onto the ground when <paramref name="into"/> is null or adding
    /// their counts into <paramref name="into"/> for a <see cref="DismantleStash"/>.
    /// </summary>
    void RefundTo(World world, BuildSite site, Dictionary<string, int>? into)
    {
        float m = _constants.MinDismantleMaterialsFraction;
        float r = MathF.Max(Settings.Footprint?.Invoke(site.Record) ?? 0, RefundSpread);
        ulong key = Rng.StableHash(site.Id);
        for (int i = 0; i < site.Materials.Length; i++)
        {
            var material = site.Materials[i];
            if (material.Delivered <= 0) continue;
            float u = m + (1 - m) * Rng.Float(Rng.Hash(world.Seed, key, RngPurpose.Build, (ulong)i));
            int count = Math.Max(1, (int)(u * material.Delivered));
            if (into is not null)
            {
                into[material.Item] = into.GetValueOrDefault(material.Item) + count;
                continue;
            }

            for (int k = 0; k < count; k++)
            {
                if (_items.Create(material.Item, 1) is not { } item) break;
                ulong stream = 2000 + ((ulong)i << 16) + 2 * (ulong)k;
                float x = (2 * Rng.Float(Rng.Hash(world.Seed, key, RngPurpose.Build, stream)) - 1) * r;
                float z = (2 * Rng.Float(Rng.Hash(world.Seed, key, RngPurpose.Build, stream + 1)) - 1) * r;
                world.GroundItems.Drop(item, ItemSpot(world, site.Position + new Vector3(x, 0, z), site.Parent is not null), 0);
            }
        }
    }

    /// <summary>
    /// The one way to place an item put down at a building's <paramref name="spot"/> (the building's height; <paramref name="furniture"/> for a piece
    /// standing in a building or a town's container): a refund, a drop out of the building's window (<see cref="Player.HeldItems"/>); never drop one
    /// at a building's own height. The original's refund (<b>Verified</b>, <c>FUN_14029dc10</c>) takes the navmesh point nearest the spot within
    /// 100, else for furniture the building's height or the terrain's if higher, else the ground under it; its window drop takes the floor's height
    /// (<c>FUN_14054e630</c>). Meitou's nearest point is the walkable floor round the spot at about the building's height
    /// (<see cref="IWalkability.FloorNear"/>): furniture cuts holes in the floor's mesh, and the ground under the spot lies below an indoor floor
    /// (#2662); outdoors at the building's height a slope's items hung in the air (#1761).
    /// </summary>
    internal static Vector3 ItemSpot(World world, Vector3 spot, bool furniture)
    {
        var walk = world.Walkability;
        if (walk.FloorNear(spot.X, spot.Z, spot.Y, RefundFloorSlack) is { } floor) return floor;

        spot.Y = furniture
            ? MathF.Max(spot.Y, walk.TerrainHeight(spot.X, spot.Z))
            : walk.GroundHeight(spot.X, spot.Z, spot.Y);
        return spot;
    }

    #endregion

    #region The engineer job

    /// <summary>
    /// What the engineer job (125) works next (<b>Verified</b>, <c>BuildingFinderForEngineers</c> <c>FUN_1409a6900</c> / <c>FUN_1409a6c10</c>):
    /// of the character's faction's unpaused, not dismantled sites, not a destroyed house (function 19; any other destroyed building is ruined by
    /// the engineer's first touch), one that needs work is a candidate; every door of the faction's buildings and town houses that needs work
    /// (slot 101, progress below target: a damaged or broken door) is a candidate of its own, whatever its building's state; score
    /// <c>max(2 (1 - d^2/9000^2), 0.0001) / (n + 1)</c>, d the 3D distance, n the others working it; the highest wins (the first on a tie). A
    /// stalled site the character carries nothing for counts only when <see cref="Source"/> finds a material; a door never stalls. Null: none.
    /// </summary>
    public EngineerTarget? EngineerWork(World world, int slot) => EngineerPick(world, slot).Work;

    /// <summary>
    /// Whether the finder of the character's running engineer job still has any work for it (its score above 0). The site it is on answers
    /// first, as any candidate scores above 0; the whole search runs only when that site is none.
    /// </summary>
    internal bool EngineerHasWork(World world, int slot, CharacterCold cold)
    {
        MaterialSearch? sources = null;
        if (cold.BuildSite is { } id && Root(world.Buildings, world.Buildings.Find(id)) is { NeedsWork: true } site
            && site.Owner == WorkOwner(cold) && EngineerCandidate(world, cold, site) && HasMaterial(world, slot, cold, site, ref sources))
            return true;

        return EngineerWork(world, slot) is not null;
    }

    /// <summary>
    /// Whether what a character on the engineer job walks to or works at (its door, its site, or the source it fetches from) lies within
    /// <see cref="Production.ProductionSystem.JobRangeSq"/>. True on the trip that makes room and for a target that is gone, which the work's own
    /// step ends.
    /// </summary>
    internal bool EngineerTargetInRange(World world, int slot, CharacterCold cold)
    {
        if (cold.BuildSite is not { } id) return true;

        ref readonly var hot = ref world.Characters.Next[slot];
        Vector3 target;
        if (world.Fixtures.Find(id) is { Kind: Locks.FixtureKind.Door } door) target = DoorAt(world, door);
        else if (Root(world.Buildings, world.Buildings.Find(id)) is { } site && Goal(world, cold, hot.Task, site) is { } goal) target = goal.At;
        else return true;

        return Vector3.DistanceSquared(hot.Position, target) < Production.ProductionSystem.JobRangeSq;
    }

    /// <summary>
    /// A loaded 125 Engineer entry's score in the second list (<c>FUN_14060fd80</c>, <b>Verified</b>): row 125's desire (AI slot 19, 1; its stub
    /// jumps through the AI vtable at <c>+0x98</c>) times its finder's value (<c>FUN_140999060</c>, the pick's score of <see cref="EngineerWork"/>;
    /// 0 with none).
    /// </summary>
    internal float EngineerEntryScore(World world, int slot) => EngineerPick(world, slot).Score;

    /// <summary>
    /// Whether a loaded 125 entry can start, as the engineer job can (<c>Production.ProductionSystem</c>'s list jobs): its finder picks work
    /// (the saved hand is not asked) that row 2, the provider of 125's effect 2, can do: a character that can work with a working arm (state
    /// 38), not getting up, the work within <see cref="Production.ProductionSystem.JobRangeSq"/> (the walk the pick plans needs state 27).
    /// </summary>
    OrderCheck EngineerEntryCheck(World world, int slot, CharacterCold cold)
    {
        if (!Able(cold) || !HasWorkingArm(cold) || CharacterFacts.GettingUp(cold, world.Tick)) return OrderCheck.Blocked();
        if (EngineerWork(world, slot) is not { } pick || !EngineerPlans(world, slot, pick)) return OrderCheck.Blocked();

        var at = world.Characters.Next[slot].Position;
        return Vector3.DistanceSquared(at, pick.Position) < Production.ProductionSystem.JobRangeSq ? OrderCheck.Run : OrderCheck.Blocked();
    }

    /// <summary>
    /// Starts a loaded 125 entry: row 2 Building on the work its finder picks now, as the build order starts it (serial).
    /// </summary>
    void StartEngineerEntry(World world, int slot)
    {
        if (EngineerWork(world, slot) is not { } work) return;

        if (work.Site is { LevelPlacement: not null } site) Touch(world, site);
        Start(world, slot, new TaskRequest(CharacterTask.Build, TaskType.Build, TaskSource.Order) { Site = work.Id });
    }

    /// <summary>
    /// The faction whose sites, town houses and material sources <paramref name="cold"/> works for: its master's faction while an obedient slave
    /// (<c>SlaveState == 1</c>), else its own faction.
    /// </summary>
    static int WorkOwner(CharacterCold cold) => cold is { SlaveState: 1, SlaveOwner: >= 0 } ? cold.SlaveOwner : cold.Faction;

    /// <summary>
    /// <see cref="EngineerWork"/>'s pick and its score (0 with none).
    /// </summary>
    (EngineerTarget? Work, float Score) EngineerPick(World world, int slot)
    {
        var reg = world.Buildings;
        var cold = world.Characters.Cold(slot)!;
        int owner = WorkOwner(cold);
        var search = new EngineerSearch(world.Characters, slot);

        // Stock can change before StartPick, so discard this search after the pick.
        MaterialSearch? sources = null;

        int known = reg.OwnedBy(owner).Count;
        foreach (var site in WorkSites(world, owner)) WeighBuilding(world, slot, cold, site, ref sources, ref search);

        // Source registers the builder's town on first use (FixtureRegistry.TownCandidates), which adds its properties' construction sites to the
        // registry meanwhile (a first tick after a load); they are appended and get looked at too.
        for (int i = known; i < reg.OwnedBy(owner).Count; i++) WeighBuilding(world, slot, cold, reg.OwnedBy(owner)[i], ref sources, ref search);

        // The town houses the faction owns are its buildings too; one that is a site was weighed above.
        foreach (var house in world.Fixtures.OwnedPropertyKeys(owner))
        {
            if (reg.Find(house) is null) WeighDoors(world, cold, world.Fixtures.OfBuilding(house), ref search);
        }

        // In multiplayer, tactical allies (permanent treaty allies and coalition mates) may also repair each other's gates, doors and damaged
        // buildings.
        if (world.Players.Factions.Count > 1 && world.Players.Relations is not null)
        {
            foreach (var other in world.Players.SideOf(owner))
            {
                if (other.Index == owner || world.Offline.Frozen(other.Index)) continue;

                foreach (var site in WorkSites(world, other.Index))
                {
                    bool canBuildSite = site.Complete
                        || TownLookup.MemberTown(world, site) is { } allyTown && world.Players.MayBuildInTown(world, allyTown, owner);
                    if (canBuildSite && site.NeedsWork && EngineerCandidate(world, cold, site))
                        WeighSite(world, slot, cold, site, ref sources, ref search);
                    WeighDoors(world, cold, world.Fixtures.DoorsOf(site), ref search);
                }

                foreach (var house in world.Fixtures.OwnedPropertyKeys(other.Index))
                {
                    if (reg.Find(house) is null) WeighDoors(world, cold, world.Fixtures.OfBuilding(house), ref search);
                }
            }
        }

        return (search.Best, search.Score);
    }

    /// <summary>
    /// The faction's buildings with work on them or one of their doors, in registry order: listed once a tick (and again when a building or door came,
    /// went or changed hands), as in a big outpost with many builders each one's pick would walk every building otherwise. One damaged after the listing is found
    /// at the next tick.
    /// </summary>
    List<BuildSite> WorkSites(World world, int owner)
    {
        lock (_workSites)
        {
            var stamp = (world.Epoch, world.Tick, world.Buildings.RegisteredAccessRevision, world.Fixtures.IdsRevision);
            if (_workStamp != stamp)
            {
                _workSites.Clear();
                _workStamp = stamp;
            }

            if (_workSites.TryGetValue(owner, out var sites)) return sites;

            sites = [];
            var owned = world.Buildings.OwnedBy(owner);
            for (int i = 0; i < owned.Count; i++)
            {
                if (owned[i].NeedsWork || Array.Exists(world.Fixtures.DoorsOf(owned[i]), DoorNeedsWork)) sites.Add(owned[i]);
            }

            _workSites.Add(owner, sites);
            return sites;
        }
    }

    /// <summary>
    /// <see cref="WorkSites"/>'s lists by owner, and what they were made at. Derived: not saved, not hashed.
    /// </summary>
    readonly Dictionary<int, List<BuildSite>> _workSites = [];
    (long Epoch, long Tick, long Buildings, long Fixtures) _workStamp;

    /// <summary>
    /// Weighs a building of the character's faction, when it needs work, and its doors.
    /// </summary>
    void WeighBuilding(World world, int slot, CharacterCold cold, BuildSite site, ref MaterialSearch? sources, ref EngineerSearch search)
    {
        if (site.NeedsWork && EngineerCandidate(world, cold, site)) WeighSite(world, slot, cold, site, ref sources, ref search);

        WeighDoors(world, cold, world.Fixtures.DoorsOf(site), ref search);
    }

    /// <summary>
    /// The finder's tests of a site of the character's faction (<c>FUN_1409a6900</c>): not ignored as unreachable (its first condition), not
    /// paused, dismantled or a wall line's member, and not a destroyed house.
    /// </summary>
    bool EngineerCandidate(World world, CharacterCold cold, BuildSite site) =>
        !IsUnreachable(world, cold, site.Id) && !site.Paused && !site.Hibernated && !(site.Destroyed && IsShell(site.Record))
            && !site.Dismantling && site.WallParent is null;

    /// <summary>
    /// Weighs a site that needs work; a stalled one counts only when the character carries its material or a source has it.
    /// </summary>
    void WeighSite(World world, int slot, CharacterCold cold, BuildSite site, ref MaterialSearch? sources,
        ref EngineerSearch search)
    {
        if (HasMaterial(world, slot, cold, site, ref sources)) search.Weigh(site.Id, site.Position, site);
    }

    /// <summary>
    /// Whether the character can go on building the site: it is not stalled, the character carries a material for it or a source has one.
    /// </summary>
    bool HasMaterial(World world, int slot, CharacterCold cold, BuildSite site, ref MaterialSearch? sources)
    {
        if (!Stalled(world, site) || Carries(cold, site)) return true;

        sources ??= new MaterialSearch();
        return Source(world, slot, cold, site, search: sources) is not null;
    }

    /// <summary>
    /// Weighs the doors among a building's <paramref name="fixtures"/> that need work (<see cref="DoorNeedsWork"/>) and are not ignored as unreachable, each at its leaf. A door is a
    /// candidate of its own, whatever its building's state (complete or not, paused, being dismantled): the factory puts every door in its zone's
    /// building map, which the finder walks, and the door's owner, pause and dismantle state are its own (docs/game/buildings-production.md
    /// "Builders and dismantle").
    /// </summary>
    static void WeighDoors(World world, CharacterCold cold, IReadOnlyList<Locks.Fixture> fixtures, ref EngineerSearch search)
    {
        for (int i = 0; i < fixtures.Count; i++)
        {
            var door = fixtures[i];
            if (door.Kind != Locks.FixtureKind.Door || !DoorNeedsWork(door) || IsUnreachable(world, cold, door.Id)) continue;

            search.Weigh(door.Id, DoorAt(world, door), null);
        }
    }

    /// <summary>
    /// Where a door's work is scored and its job range measured from: its leaf, else its fixture's position.
    /// </summary>
    static Vector3 DoorAt(World world, Locks.Fixture door) => world.Fixtures.DoorSpotOf(door)?.Centre ?? door.Position;

    /// <summary>
    /// One engineer's choice. Count the other builders only if there is a candidate, and only for this pick. A later order in the same tick
    /// can already see different assignments.
    /// </summary>
    struct EngineerSearch(CharacterTable table, int slot)
    {
        /// <summary>
        /// Other workers by site or door, allocated only when another builder is working.
        /// </summary>
        Dictionary<string, int>? _workers;

        /// <summary>
        /// Winning site or door id. Null until the first eligible candidate.
        /// </summary>
        string? _id;

        /// <summary>
        /// Work point of the current winner.
        /// </summary>
        Vector3 _position;

        /// <summary>
        /// Building under construction or repair, null for a door.
        /// </summary>
        BuildSite? _site;

        /// <summary>
        /// Materialize only the winning target after the scan.
        /// </summary>
        public readonly EngineerTarget? Best => _id is null ? null : new EngineerTarget(_id, _position, _site);

        /// <summary>
        /// Score of the current choice, zero before any candidate.
        /// </summary>
        public float Score { get; private set; }

        /// <summary>
        /// A site with no other builders has its highest possible score. Equal scores keep the earlier candidate.
        /// </summary>
        public void Weigh(string id, Vector3 position, BuildSite? site)
        {
            float d2 = Vector3.DistanceSquared(table.Next[slot].Position, position);
            float unshared = MathF.Max(2 * (1 - d2 / (9000f * 9000f)), 0.0001f);
            if (_id is null) CountWorkers();
            else if (unshared <= Score) return;

            int workers = _workers?.GetValueOrDefault(id) ?? 0;
            float score = unshared / (workers + 1);
            if (_id is not null && score <= Score) return;

            _id = id;
            _position = position;
            _site = site;
            Score = score;
        }

        /// <summary>
        /// Read the live assignments in the next state, excluding the engineer making the choice.
        /// </summary>
        void CountWorkers()
        {
            var next = table.Next;
            foreach (int i in table.Slots(ColdColumn.BuildSite))
            {
                if (i == slot || !next[i].Alive || !IsWork(next[i].Task)) continue;
                if (table.Cold(i)?.BuildSite is not { } site) continue;

                _workers ??= new(StringComparer.Ordinal);
                _workers[site] = _workers.GetValueOrDefault(site) + 1;
            }
        }
    }

    #endregion
}
