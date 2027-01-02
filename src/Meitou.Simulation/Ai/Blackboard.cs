using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.World;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Ai;

/// <summary>
/// The package classes the engine builds, from the package's <c>signal func</c> (docs/game/ai.md "Signal functions and the package classes", Verified
/// mapping). <see cref="Retreat"/> follows docs/game/perception.md 7.3 (Observed); the trader, the passing-by assault and the occupation follow their
/// decoded classes (docs/game/ai.md "Package classes"); the rest are engine choices (docs/simulation.md "AI", Package classes).
/// </summary>
public enum PackageClass : byte
{
    /// <summary>
    /// The base <c>AIPackage</c> (signals 0, 2, 3, 7, 8, 9, 18, 21): can always start, never finishes.
    /// </summary>
    Plain = 0,
    /// <summary>
    /// <c>RetreatAndRefresh</c> (5): starts when the squad is not intact, finishes when it is.
    /// </summary>
    Retreat = 1,
    /// <summary>
    /// <c>GoOutOnPatrol</c> (6) and <c>GoOutOnPatrol_Cannibal</c> (4): starts while the leader is out of every town or after 8 hours in one, and
    /// is finished after 12 hours or once the squad is not intact (<see cref="AiSystem"/>'s <c>PatrolCanStart</c>, <c>PatrolFinished</c>).
    /// </summary>
    Patrol = 2,
    /// <summary>
    /// <c>GoOutOnPatrol_Running</c> (23): the same at a run.
    /// </summary>
    PatrolRunning = 3,
    /// <summary>
    /// <c>Package_HangAroundBar</c> with argument 0 (17): the squad's home becomes the town's bar.
    /// </summary>
    Bar = 4,
    /// <summary>
    /// <c>Package_HangAroundBar</c> with argument 1 (26, outdoors only): the squad stays out of doors.
    /// </summary>
    BarOutdoors = 5,
    /// <summary>
    /// The contract classes (12 to 15, 33): started only as a contract (<see cref="StartContract"/>), finished when its hours are over.
    /// </summary>
    Contract = 6,
    /// <summary>
    /// The unread classes: not built; never start (except as a lone slot-0 package), never finish.
    /// </summary>
    Unbuilt = 7,
    /// <summary>
    /// <c>CannibalRetreatFromRaid</c> (1) and <c>CannibalRetreatFromRaid_nearestNest</c> (25): back to the mission town while someone carries
    /// (AiSystem.Captives.cs).
    /// </summary>
    CannibalRetreat = 8,
    /// <summary>
    /// <c>Package_CannibalsAtHome</c> (27): while the squad is in its home town.
    /// </summary>
    CannibalsAtHome = 9,
    /// <summary>
    /// <c>PrisonerGathering</c> (10) and <c>PrisonerGathering_unholy</c> (24): while a town near the leader holds prisoners to gather.
    /// </summary>
    PrisonerGathering = 10,
    /// <summary>
    /// <c>SlaverPrisonerShipping_Camps</c> (11) and <c>_AnywhereTownsIncluded</c> (28): while the squad has slaves, to its mission town.
    /// </summary>
    SlaverShipping = 11,
    /// <summary>
    /// <c>Package_WanderingTrader</c> (16): to a town the chooser draws, a stay there, then on (docs/game/ai.md "Package classes", Verified by code).
    /// </summary>
    WanderingTrader = 12,
    /// <summary>
    /// <c>Package_PassingByTownAssault</c> (29): attacks a player town its leader walks into while the player's people are about.
    /// </summary>
    PassingAssault = 13,
    /// <summary>
    /// <c>Package_OccupyTown</c> (30): stays in the player town it took (only by <c>Leads to</c>: it can never start of itself).
    /// </summary>
    OccupyTown = 14,
    /// <summary>
    /// <c>Package_Refugee</c> (22): a broken or tiny squad flees to the nearest other town of its faction and joins a healthy squad there
    /// (docs/game/ai.md "Package classes", Verified by code).
    /// </summary>
    Refugee = 15,
    /// <summary>
    /// <c>Package_WarBase</c> (19, a campaign's assembly): finished once its platoon is out of its campaign; no update and an empty sensing hook
    /// (docs/game/ai.md "Package classes", Verified by code). Started only as a campaign's override (engine choice; the original's can always start).
    /// The campaign march moves its squad.
    /// </summary>
    WarBase = 16,
    /// <summary>
    /// <c>Package_WarAssault</c> (20, a campaign's assault): as <see cref="WarBase"/>, and its update marks every member of its squad "ordered"
    /// (<c>CharacterCold.Ordered</c>, Verified by code).
    /// </summary>
    WarAssault = 17,
    /// <summary>
    /// <c>Package_WarAssault_Cannibal</c> (32): as <see cref="WarAssault"/>, and its update then runs the cannibals' carrier rule (Verified by code;
    /// Meitou keeps that rule in the campaign, <c>PopulationCampaigns.CannibalsLoaded</c>).
    /// </summary>
    WarAssaultCannibal = 18,
    /// <summary>
    /// <c>Campaign_DefendPlayerBase</c> (31, an ally's defence of the player's town): <c>Contract_DefendPlayerBase</c> (15) but for its finished
    /// test, which after the contract hours waits while a hostile campaign runs (docs/game/ai.md "Package classes", Verified by code).
    /// </summary>
    CampaignDefend = 19,
}

/// <summary>
/// The <see cref="PackageClass"/> of each package signal.
/// </summary>
public static class PackageClasses
{
    /// <summary>
    /// Whether <paramref name="kind"/> is a <c>Package_HangAroundBar</c> or the at-home package on its base, which share its mission town.
    /// </summary>
    internal static bool IsBar(PackageClass kind) => kind is PackageClass.Bar or PackageClass.BarOutdoors or PackageClass.CannibalsAtHome;

    /// <summary>
    /// The class of package signal <paramref name="signal"/>.
    /// </summary>
    public static PackageClass Of(int signal) => signal switch
    {
        0 or 2 or 3 or 7 or 8 or 9 or 18 or 21 => PackageClass.Plain,
        5 => PackageClass.Retreat,
        4 or 6 => PackageClass.Patrol,
        23 => PackageClass.PatrolRunning,
        17 => PackageClass.Bar,
        26 => PackageClass.BarOutdoors,
        12 or 13 or 14 or 15 or 33 => PackageClass.Contract,
        1 or 25 => PackageClass.CannibalRetreat,
        27 => PackageClass.CannibalsAtHome,
        10 or 24 => PackageClass.PrisonerGathering,
        11 or 28 => PackageClass.SlaverShipping,
        16 => PackageClass.WanderingTrader,
        29 => PackageClass.PassingAssault,
        30 => PackageClass.OccupyTown,
        22 => PackageClass.Refugee,
        19 => PackageClass.WarBase,
        20 => PackageClass.WarAssault,
        32 => PackageClass.WarAssaultCannibal,
        31 => PackageClass.CampaignDefend,
        _ => PackageClass.Unbuilt,
    };

    /// <summary>
    /// The class package signal <paramref name="signal"/> is built as when it runs as the blackboard's override (a contract, a campaign's phase
    /// package): signal 0 becomes 33, <c>Contract_Timed</c> (<c>FUN_140272240</c>, <b>Verified</b>), so a plain package given that way runs for its
    /// hours; every other signal keeps its class.
    /// </summary>
    public static PackageClass OfOverride(int signal) => signal == 0 ? PackageClass.Contract : Of(signal);
}

/// <summary>
/// What a package of a class needs from the world when the blackboard chooses (<see cref="AiSystem"/> gives it; null: the base-class rules only).
/// </summary>
public interface IPackageRules
{
    /// <summary>
    /// Whether a package of the class may start now (the original's package start test).
    /// </summary>
    bool CanStart(Blackboard board, AiPackage package, PackageClass kind);
    /// <summary>
    /// Whether the running package of the class is finished (the original's finished test).
    /// </summary>
    bool Finished(Blackboard board, AiPackage package, PackageClass kind);

    /// <summary>
    /// A package of the class just started (a patrol stamps its hour, a bar package moves the home).
    /// </summary>
    void Started(Blackboard board, AiPackage package, PackageClass kind);

    /// <summary>
    /// The running package gives way to another (the original's deactivate, package vtable +0x38).
    /// </summary>
    void Ended(Blackboard board, AiPackage package, PackageClass kind) { }

    /// <summary>
    /// A finished package may hand over to its <c>Leads to</c> (the original's vtable +0x90; the base class always may).
    /// </summary>
    bool MayLead(Blackboard board, AiPackage package, PackageClass kind) => true;
}

/// <summary>
/// A guarded gate: its door leaf's centre at the leaf's foot, the unit X/Z way through it towards the side its guards stand on, and half the leaf's
/// width. <paramref name="Inside"/>: its guards stand on the town's side of the leaf (a gate the player built, so they never pass through it).
/// </summary>
public readonly record struct GatePost(TownBuilding Building, Vector3 Door, Vector2 Out, float HalfWidth, bool Inside = false)
{
    /// <summary>
    /// The gate's guard posts, which the door setup makes at run time (<c>FUN_14038b650</c>, docs/game/ai-tasks.md "Gate posts"), facing out; empty
    /// headless (no leaf known).
    /// </summary>
    public IReadOnlyList<HomeSpot> Posts { get; init; } = [];

    /// <summary>
    /// The signature before <c>Inside</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public GatePost(TownBuilding building, Vector3 door, Vector2 outward, float halfWidth)
        : this(building, door, outward, halfWidth, false)
    {
    }

    /// <summary>
    /// The signature before <c>Inside</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public void Deconstruct(out TownBuilding building, out Vector3 door, out Vector2 outward, out float halfWidth)
    {
        building = Building;
        door = Door;
        outward = Out;
        halfWidth = HalfWidth;
    }
}

/// <summary>
/// A reserved use-node spot on a registered shared seat (<see cref="Production.FurnitureUse"/>) held by an autonomous AI character for its bar,
/// staying-home, or sitting-around seat claim. Derived on the serial cadence, not saved or hashed; read-only in parallel planning.
/// </summary>
internal readonly record struct SharedSeatHold(
    string Key,
    string Record,
    int Owner,
    int Node,
    Vector3 Position,
    float Yaw,
    float FaithfulYaw,
    string? Clip);

/// <summary>
/// A seat a member sitting around claimed: the piece <paramref name="Index"/> (<see cref="TownBuilding.SeatAt"/>) of <paramref name="Building"/>;
/// for a town guard post (<see cref="Post"/>), the <paramref name="Index"/>-th guard post off <paramref name="Building"/>'s doors.
/// </summary>
public readonly record struct SeatClaim(TownBuilding Building, int Index)
{
    /// <summary>
    /// A guard post made off one of the building's doors (<see cref="AiMind.TownPost"/>), not one of its seats; null for a seat.
    /// </summary>
    public HomeSpot? Post { get; init; }

    /// <summary>
    /// The seat piece or door post the claim names.
    /// </summary>
    public HomeSpot Spot => Post ?? Building.SeatAt(Index);
}

/// <summary>
/// A member's entry in the crowding count: who acts out which goal type, aimed at whom (<see cref="AiSystem.CrowdTarget"/>).
/// </summary>
public readonly record struct CrowdEntry(CharacterId Who, TaskType Type, CharacterId Target);

/// <summary>
/// A squad's AI state (docs/game/ai.md "Blackboard update"): its packages by slot, the package running and the role lists it loaded, a contract
/// package that overrides the slots, and what the running package needs: a home building, a patrol's start hour. Changed only in <see cref="AiSystem"/>'s
/// serial step; the members' think reads it.
/// </summary>
public sealed class Blackboard
{
    /// <summary>
    /// The empty role lists of a board with no package running.
    /// </summary>
    static readonly IReadOnlyList<AiGoal>[] NoRoles = [[], [], [], [], []];

    /// <summary>
    /// The squad's packages by slot, lowest slot first.
    /// </summary>
    readonly SortedList<int, List<AiPackage>> _slots = [];

    /// <summary>
    /// Makes the board with the template's packages by slot; no package runs until the first <see cref="Update"/>.
    /// </summary>
    public Blackboard(IEnumerable<SlottedPackage> packages)
    {
        foreach (var (slot, package) in packages)
        {
            if (!_slots.TryGetValue(slot, out var list)) _slots[slot] = list = [];
            list.Add(package);
        }
    }

    /// <summary>
    /// The package running (null: none could start; the members take only their default goals).
    /// </summary>
    public AiPackage? Current { get; private set; }
    /// <summary>
    /// The class of the running package (<see cref="PackageClass.Plain"/> without one).
    /// </summary>
    public PackageClass CurrentClass => Current is { } p ? PackageClasses.Of(p.Signal) : PackageClass.Plain;
    /// <summary>
    /// The slot of the running package (-1: none, or a contract).
    /// </summary>
    public int CurrentSlot { get; private set; } = -1;

    /// <summary>
    /// The current package's place in its slot's list (-1: none, or a contract).
    /// </summary>
    public int CurrentIndex { get; private set; } = -1;

    /// <summary>
    /// Raised whenever another package starts, so the members choose again at once.
    /// </summary>
    public int Version { get; private set; }

    /// <summary>
    /// The current package's goals per <see cref="AiRole"/>.
    /// </summary>
    public IReadOnlyList<AiGoal>[] Roles { get; private set; } = NoRoles;

    /// <summary>
    /// The members' lists widened with the leader's Relaxing goal while the leader relaxes (Fixes setting, <see cref="World.RelaxWithLeaderFix"/>), made
    /// from <see cref="Roles"/> when a package starts.
    /// </summary>
    public RelaxWithLeader RelaxWithLeader { get; } = new();

    /// <summary>
    /// How many members act out each goal type (the crowding count of the original's <c>TaskInfo</c>), as last counted
    /// (<see cref="AiSystem.CountCrowd"/>).
    /// </summary>
    public Dictionary<TaskType, int> Crowd { get; } = [];

    /// <summary>
    /// Each member's current goal as the original's <c>TaskInfo</c> entry holds it (character, goal type, goal target), counted with
    /// <see cref="Crowd"/>.
    /// </summary>
    public List<CrowdEntry> CrowdEntries { get; } = [];

    /// <summary>
    /// A member took or left a goal whose score falls with the crowd (<see cref="TaskProfile.Crowd"/>) since the last count. Set by the parallel
    /// think, only ever to true; the serial step of the same tick counts again and clears it (not hashed).
    /// </summary>
    internal bool CrowdMoved { get; set; }

    /// <summary>
    /// The crowding count of a goal for <paramref name="asker"/> (<c>FUN_140268f30</c>, docs/game/ai-tasks.md "Scoring"): the other members whose
    /// entry has the goal's type and is not the goal's target character, and, for a row that needs a target, whose entry target is the same.
    /// </summary>
    public int CrowdOf(TaskType type, bool needsTarget, CharacterId target, CharacterId asker)
    {
        int n = 0;
        foreach (var e in CrowdEntries)
            if (e.Who != asker && e.Type == type && e.Who != target && (!needsTarget || e.Target == target)) n++;
        return n;
    }

    /// <summary>
    /// All packages in slot order (highest first), as listed.
    /// </summary>
    public IEnumerable<SlottedPackage> Packages
    {
        get
        {
            for (int i = _slots.Count - 1; i >= 0; i--)
            {
                int slot = _slots.GetKeyAtIndex(i);
                foreach (var package in _slots.GetValueAtIndex(i)) yield return new SlottedPackage(slot, package);
            }
        }
    }

    /// <summary>
    /// A contract package (the original's <c>contractjob</c>, set by dialogue's <c>AI contract</c>): while it runs it takes precedence over every
    /// slot.
    /// </summary>
    public AiPackage? Contract { get; private set; }

    /// <summary>
    /// The game hours (<see cref="World.GameHours"/>) the contract ends at.
    /// </summary>
    public double ContractEnd { get; private set; }

    /// <summary>
    /// The contract is a campaign's phase package (<c>AiSystem.InstallPhasePackage</c>): it ends by its class's finished test, as the original ends
    /// every override (<c>FUN_140272570</c> asks the override's +0x68 on each visit, <b>Verified</b>), so a retreat outlives its campaign until its
    /// own test passes. No war or retreat class's finished test reads <see cref="ContractEnd"/>; of the finished tests checked, the contract classes'
    /// do (<c>Contract_Timed</c> among them, <see cref="PackageClasses.OfOverride"/>) and the campaign's defence's. A contract dialogue or a code mod
    /// started ends at its hours whatever its class (engine choice), but for the two slave contracts (<see cref="SlaveContract"/>). Saved as
    /// <see cref="Saving.AiSave.PhaseKey"/>; hashed only while set.
    /// </summary>
    public bool PhaseContract { get; private set; }

    /// <summary>
    /// The running contract's employer turned on the squad (the package's +0xa8, which slot +0x40, KenshiLib's <c>AIPackage::notifyBetrayal</c>,
    /// sets when a member sees one of the employer's faction commit a crime against its own, <c>FUN_140289620</c> and <c>FUN_140285760</c>,
    /// <b>Verified</b>; set by the crime system, <see cref="NotifyBetrayal"/>). The hired ally and both base defences finish on it
    /// (<see cref="ContractEnded"/>), the other packages run on. Not saved, as the original (a package saves only its handles,
    /// <c>FUN_140269640</c>); hashed only while set.
    /// </summary>
    public bool EmployerTurned { get; private set; }

    /// <summary>
    /// The war classes' mission target (package <c>+0x28</c>, written once by their start <c>FUN_14028fc80</c>, <b>Verified</b>): the platoon id of
    /// the campaign's lead as it was when the package started, for a platoon that was not the lead then; -1 for the lead platoon, a campaign with no
    /// lead yet and any other package, whose 215 aims at the campaign's target. Nothing refreshes the copy while the package runs (the war update
    /// <c>FUN_140287670</c> is empty). Not saved: a loaded package starts again and copies the campaign's lead then (<c>FUN_140272c20</c>
    /// installs the saved override, whose activation runs the start). Hashed while set.
    /// </summary>
    public int WarLead { get; set; } = -1;

    /// <summary>
    /// The campaign's <c>travel speed loaded</c>, copied by the war classes' start for 215's pace (<see cref="MissionFormation"/>). Hashed with
    /// <see cref="WarLead"/>.
    /// </summary>
    public MoveSpeed WarSpeed { get; set; } = MoveSpeed.Run;

    /// <summary>
    /// The point 215 walks to while it aims at the campaign's target (<see cref="WarLead"/> -1): the target town's own point (Town vfunc 0x38,
    /// <see cref="TownExit"/>), found again on each package cadence by the serial step (<c>AiSystem.StepWar</c>); null without a target. Hashed while
    /// set.
    /// </summary>
    public Vector2? WarPoint { get; set; }

    /// <summary>
    /// The town the squad belongs to (a site index, -1: none) and the building it lives in (null: none known); <see cref="OwnHome"/> is the one it
    /// was given, <see cref="Home"/> the one in use (a bar package moves it to the bar). An autonomous player squad's is its assigned home's town
    /// (<see cref="SquadAutonomy"/>). The town goals' finders read the squad's town through <see cref="HomeTown"/>, which also answers an outpost.
    /// </summary>
    public int Town { get; set; } = -1;

    /// <summary>
    /// The player town (<see cref="Construction.PlayerTown.Number"/>; 0: none) an autonomous squad's player-built home stands in, the squad's town in
    /// place of a site (<see cref="Town"/> is then -1; <see cref="SquadAutonomy"/>, docs/simulation.md "Autonomous player squads"). Derived from the
    /// home, not hashed or saved.
    /// </summary>
    public int Outpost { get; set; }

    /// <summary>
    /// The squad's home town as either kind: <see cref="Town"/>'s site, else <see cref="Outpost"/>; none without either.
    /// </summary>
    public CampaignTown HomeTown => Town >= 0
        ? CampaignTown.OfSite(Town)
        : Outpost > 0
            ? CampaignTown.OfPlayer(Outpost)
            : CampaignTown.None;

    /// <summary>
    /// The town's turrets (<see cref="PopulationData.Turrets"/>) and the turret index each member's slot claimed to man, as the last serial step
    /// found them (derived, not hashed).
    /// </summary>
    public IReadOnlyList<TownBuilding> Turrets { get; set; } = [];
    /// <summary>
    /// The turret index each member's slot claimed to man (see <see cref="Turrets"/>; derived, not hashed).
    /// </summary>
    public Dictionary<int, int> TurretClaims { get; } = [];

    /// <summary>
    /// The turret finder's factor for each claim (<see cref="AiSystem"/>'s <c>TurretFactor</c>: 1 near, 0.3 far; in melee mode 0.8 and 0.05), as the
    /// last serial step found it (derived, not hashed).
    /// </summary>
    public Dictionary<int, float> TurretFactors { get; } = [];

    /// <summary>
    /// The seat of the bar (<see cref="Home"/> under a bar package) each relaxing member's slot claimed, as the last serial step found it (derived,
    /// not hashed).
    /// </summary>
    public Dictionary<int, HomeSpot> SeatClaims { get; internal set; } = [];

    /// <summary>
    /// The building of each home or bar seat claim, for exact seat identity and live eligibility checks.
    /// </summary>
    internal Dictionary<int, TownBuilding> SeatClaimBuildings { get; } = [];

    /// <summary>
    /// The bed (a fixture id) each member going to bed or lying in one claimed, as the last serial step found it
    /// (<see cref="HomeBedClaims"/>; derived, not hashed).
    /// </summary>
    public Dictionary<int, string> BedClaims { get; } = [];

    /// <summary>
    /// The members (slots) the last bed claim pass skipped because they gave up the walk home or had a sleeping desire of 0
    /// (<see cref="HomeBedClaims"/>; derived, not hashed).
    /// </summary>
    public HashSet<int> BedAwake { get; } = [];

    /// <summary>
    /// The slots of <see cref="SeatClaims"/> whose seat is a staying-home piece in <see cref="OwnHome"/> rather than a bar seat for
    /// <c>RelaxInTownPackage</c> (derived with the claims, not hashed).
    /// </summary>
    public HashSet<int> StaySeatClaims { get; } = [];

    /// <summary>
    /// The slots of <see cref="SeatClaims"/> whose seat is a workstation without power (state 93 false for row 221 there, so staying home has no
    /// plan; derived with the claims, not hashed).
    /// </summary>
    public HashSet<int> UnpoweredSeats { get; } = [];

    /// <summary>
    /// Drops member <paramref name="slot"/>'s home or bar seat claim with its building and its staying-home and unpowered marks: the one place that
    /// removes a <see cref="SeatClaims"/> entry with what hangs off it.
    /// </summary>
    internal void DropSeatClaim(int slot)
    {
        SeatClaims.Remove(slot);
        SeatClaimBuildings.Remove(slot);
        StaySeatClaims.Remove(slot);
        UnpoweredSeats.Remove(slot);
    }

    /// <summary>
    /// The furniture each member sitting around (275) claimed (a seat of <see cref="TownBuilding.SeatAt"/> numbering, in any building the finder
    /// allows), as the last serial step found it (derived, not hashed).
    /// </summary>
    public Dictionary<int, SeatClaim> SitClaims { get; } = [];

    /// <summary>
    /// The gate the squad guards (its home when that is a gate, else for a gate guard goal the town's gate nearest the squad), as the last serial
    /// step found it (derived, not hashed); null: none, or its door's place not known.
    /// </summary>
    public GatePost? Gate { get; set; }

    /// <summary>
    /// How many of <see cref="Gate"/>'s posts no member held after the last serial step's claims (<see cref="TownPlaceClaims.ClaimGatePosts"/>;
    /// derived, not hashed).
    /// </summary>
    public int GatePostsFree { get; set; }

    /// <summary>
    /// The home the gate guard post was first resolved to (the blackboard's HOME_GATE hand, <c>FUN_14026b410</c>): taken from <see cref="OwnHome"/>
    /// once it is set, then kept even when the home changes.
    /// </summary>
    public TownBuilding? GateHome { get; set; }
    /// <summary>
    /// The home building the squad was given (see <see cref="Town"/>); <see cref="Home"/> is the one in use.
    /// </summary>
    public TownBuilding? OwnHome { get; set; }

    /// <summary>
    /// Whether the squad's given home was open to the public when attached (true when the squad has no given home); live checks read
    /// <see cref="Locks.FixtureRegistry.IsPublic"/> on the building itself.
    /// </summary>
    public bool HomePublic { get; init; } = true;
    /// <summary>
    /// The home building in use: <see cref="OwnHome"/>, or the bar a bar package moved it to.
    /// </summary>
    public TownBuilding? Home { get; set; }

    /// <summary>
    /// The table a bar package reserved for the squad: an index into <see cref="Home"/>'s <see cref="TownBuilding.Tables"/>, 0 for an outdoor table
    /// (the home itself); -1: none.
    /// </summary>
    public int BarTable { get; set; } = -1;

    /// <summary>
    /// The squad size of the intact rule: its template's expected size (<see cref="Factions.SquadFactory.PlatoonSize"/>), so a squad a save holds with
    /// few left still counts its losses; a player's squad and one with no template, the members it had when the board was made (engine choice).
    /// </summary>
    public int Size { get; set; }

    /// <summary>
    /// Whether every member the squad had since the board was made is an animal (active platoon <c>+0x70</c>, cleared by the first member that is
    /// none, <c>FUN_140797240</c>, <b>Verified</b>): such a squad stays intact while anyone is able.
    /// </summary>
    internal bool AnimalsOnly { get; set; } = true;

    /// <summary>
    /// The squad is intact (docs/game/perception.md 7.3), as the last serial step found it.
    /// </summary>
    public bool Intact { get; set; } = true;

    /// <summary>
    /// The game hour the running patrol package started (<c>GoOutOnPatrol</c> +0xb0, stamped by its activation), from which its 12 hours count.
    /// </summary>
    public double PatrolStart { get; set; }

    /// <summary>
    /// The town (site index) a retreat or slave shipping package goes to, or the one a homeless squad's bar package started with
    /// (<see cref="SquadTown.StartBarTown"/>), set when it starts; -1: none.
    /// </summary>
    public int MissionTown { get; set; } = -1;

    /// <summary>
    /// The <see cref="MissionTown"/> of the running bar package, which its platoon keeps while the squad is out of the world and in a save
    /// (<see cref="TownStay"/>); null: another package or a contract runs, or it has none.
    /// </summary>
    internal int? BarMission => Contract is null && MissionTown >= 0 && Current is not null && PackageClasses.IsBar(CurrentClass) ? MissionTown : null;

    /// <summary>
    /// The mission town its platoon held for the bar package the board starts first (<see cref="CampaignTown.None"/>: a save that names none), put
    /// over what the start finds (<see cref="SquadTown.StartBarTown"/>); null: no such platoon. Cleared by the first start; hashed while held.
    /// </summary>
    internal CampaignTown? HeldMission { get; set; }

    /// <summary>
    /// The town the squad is in (the original's Blackboard +0x138, docs/game/ai.md "Package classes": its leader's status town, a nest included,
    /// else the town whose radius holds the squad) and the game hour it came in (+0x140); <see cref="CampaignTown.None"/> outside every town. Set
    /// on the package cadence before the choice.
    /// </summary>
    public CampaignTown InTown { get; set; } = CampaignTown.None;
    /// <summary>
    /// The game hour the squad came into <see cref="InTown"/> (the original's +0x140).
    /// </summary>
    public double InTownSince { get; set; }

    /// <summary>
    /// The running package's mission town (its <c>mission town</c> hand): the trader's next town, the assaulted or occupied player town; for a
    /// contract the blackboard's target town (+0xf0, saved as <c>target town</c>), which a base defender's start sets to its outpost and a
    /// bodyguard's clears (the contract's own mission town is <see cref="ContractTown"/>); none for other classes.
    /// </summary>
    public CampaignTown Destination { get; set; } = CampaignTown.None;

    /// <summary>
    /// The trader's state (<c>Package_WanderingTrader</c> +0xe0: 0 on the way, 1 just in the town, 2 done there) and the hours it stays in a town
    /// before it may go on (+0xd4, uniform [5, 8) at each start). Kept while other packages run, as the original's package object.
    /// </summary>
    public int TraderState { get; set; }
    /// <summary>
    /// The hours the trader stays in a town before it may go on (+0xd4, uniform [5, 8) at each start; see <see cref="TraderState"/>).
    /// </summary>
    public float TraderWait { get; set; }
    /// <summary>
    /// A <see cref="VisitTown"/> stay waits for the trader to reach its destination: the step there restarts <see cref="InTownSince"/>, so time
    /// spent before the command, or in another town, does not count toward the stay (engine API, not in the original).
    /// </summary>
    public bool VisitArrivalPending { get; set; }
    /// <summary>
    /// The town the trader last left (+0xb0, set when it drops its town): any other town it is in counts as arriving, so a town it only passes
    /// through on the way is a stop too. Not saved, like the trader's other state.
    /// </summary>
    public CampaignTown TraderLeft { get; set; } = CampaignTown.None;
    /// <summary>
    /// A war assault package (20, 32) marked the members "ordered" on a package step (<c>AiSystem.StepWar</c>); the first step after it stops
    /// running clears the marks. Not saved (nor are the marks); hashed only while set.
    /// </summary>
    public bool MarksOrdered { get; set; }
    /// <summary>
    /// A bar package started while its town was not loaded, so it holds no table yet and takes one once the town is loaded (the original's start
    /// needs the town's zone loaded and is run again by the target query until then, docs/game/ai-tasks.md "Hang-around-bar package"). Not saved:
    /// the package starts again at a load and works the wait out afresh.
    /// </summary>
    public bool BarWaits { get; set; }

    /// <summary>
    /// The passing-by assault (<c>Package_PassingByTownAssault</c>): the game hour it started (+0xb8), the faction it attacks (+0x100, the town's),
    /// whether it is spent (+0xb4: it never starts again) and the squad's wait after its faction's last such assault ended (+0xb0, hours).
    /// </summary>
    public double AssaultStart { get; set; }
    /// <summary>
    /// The faction the passing-by assault attacks (+0x100, the town's; -1: none).
    /// </summary>
    public int AssaultEnemy { get; set; } = -1;
    /// <summary>
    /// The passing-by assault is spent (+0xb4): it never starts again.
    /// </summary>
    public bool AssaultDone { get; set; }
    /// <summary>
    /// How long after its faction's last passing-by assault ended this squad may start one, in hours (+0xb0); -1 until it is rolled, as the
    /// package is made (<c>FUN_14028dc60</c>).
    /// </summary>
    public float AssaultCooldown { get; set; } = -1;

    /// <summary>
    /// The passing-by assault's target set (+0xd8): the town faction's people within <see cref="AiSystem.AssaultReach"/> of the town at the start,
    /// plus every character its members sense as enemies (<c>AggroSystem.AssaultTargetEffect</c>). Nothing leaves it while the package runs
    /// (<c>FUN_1402900c0</c>, <c>FUN_1402903c0</c>, <c>FUN_140294980</c>). Not saved or hashed: a loaded assault seeds it again from the start rule
    /// (<see cref="AssaultSeeded"/>) and refills from the scan.
    /// </summary>
    public HashSet<CharacterId> AssaultTargets { get; } = [];
    /// <summary>
    /// Whether <see cref="AssaultTargets"/> was seeded from the start rule since the assault started or was loaded.
    /// </summary>
    public bool AssaultSeeded { get; set; }

    /// <summary>
    /// The occupation's clock (<c>Package_OccupyTown</c> +0xc0): game seconds in a row with no able member in the town; past 4 it ends.
    /// </summary>
    public float OccupyAway { get; set; }

    /// <summary>
    /// The refugee package (<c>Package_Refugee</c>): the squad was not intact when it started (+0xb0), and the squad it makes for to join (its
    /// mission target, +0x28; -1: none yet).
    /// </summary>
    public bool RefugeeBroken { get; set; }
    /// <summary>
    /// The squad the refugee package makes for to join (its mission target, +0x28; -1: none yet).
    /// </summary>
    public int RefugeeTarget { get; set; } = -1;

    /// <summary>
    /// One pass of the original's package choice (docs/game/ai.md "Blackboard update", Verified): a running contract first, until it has ended
    /// (<see cref="ContractEnded"/>); then slots from the highest down until one reports success. In a slot the list is scanned in order: the
    /// current package stays while it is not finished, or hands over to its <c>Leads to</c> package when it is; an entry before it that can start
    /// pre-empts it; a lone slot-0 package starts even when it cannot. Without <paramref name="rules"/> every package keeps the base class's rules
    /// except that only plain packages can start.
    /// </summary>
    public void Update(IPackageRules? rules = null, double hours = 0)
    {
        if (Contract is { } contract)
        {
            if (!ContractEnded(contract, rules, hours)) return;
            EndRunning(contract);
        }

        // Priority runs backwards through the sorted slots. Avoid materializing a reversed copy on every squad update.
        for (int i = _slots.Count - 1; i >= 0; i--)
        {
            if (TrySlot(_slots.GetKeyAtIndex(i), _slots.GetValueAtIndex(i), rules)) return;
        }
    }

    /// <summary>
    /// Whether the running contract has ended at <paramref name="hours"/>: at its <see cref="ContractEnd"/>; a campaign's phase package
    /// (<see cref="PhaseContract"/>) by the finished test of the class it is built as (<see cref="PackageClasses.OfOverride"/>: the contract classes
    /// read the hours, a plain one never finishes). The slave contracts end by their own tests, whoever started them (<see cref="SlaveContract"/>).
    /// An unbuilt class keeps the hours (engine stand-in), as does a board with no rules. The hired
    /// ally and the base defences also end once their employer turned on them (<see cref="EmployerTurned"/>; <c>FUN_140289720</c>,
    /// <c>FUN_14028a760</c>, <b>Verified</b>).
    /// </summary>
    bool ContractEnded(AiPackage contract, IPackageRules? rules, double hours)
    {
        if (EmployerTurned && AnswersBetrayal(contract)) return true;

        var kind = PackageClasses.OfOverride(contract.Signal);
        if (rules is not null && SlaveContract(contract)) return rules.Finished(this, contract, kind);
        if (!PhaseContract || rules is null || kind is PackageClass.Contract or PackageClass.Unbuilt) return hours >= ContractEnd;

        return kind != PackageClass.Plain && rules.Finished(this, contract, kind);
    }

    /// <summary>
    /// Whether <paramref name="contract"/> is <c>Contract_UntilExSlave</c> (13) or <c>Contract_UntilOutOfDanger</c> (14), whose finished tests look
    /// at the squad's members (<c>FUN_140288b20</c>, <c>FUN_140289870</c>, <b>Verified</b>; <see cref="IPackageRules.Finished"/>).
    /// </summary>
    static bool SlaveContract(AiPackage contract) => contract.Signal is AiSystem.UntilExSlaveSignal or AiSystem.UntilOutOfDangerSignal;

    /// <summary>
    /// Whether <paramref name="contract"/> is of the classes that end over a betrayal and have the member say so: <c>Contract_HiredAlly</c>,
    /// <c>Contract_DefendPlayerBase</c> and <c>Campaign_DefendPlayerBase</c> (<c>FUN_140289620</c>, <b>Verified</b>).
    /// </summary>
    static bool AnswersBetrayal(AiPackage contract) =>
        contract.Signal is AiSystem.HiredAllySignal or AiSystem.DefendBaseSignal or AiSystem.CampaignDefendSignal;

    /// <summary>
    /// Tells the running contract that a member saw one of its employer's faction commit a crime against the squad's own
    /// (<see cref="EmployerTurned"/>). True when the member says so (<see cref="AnswersBetrayal"/>); the squad's next update ends such a contract.
    /// </summary>
    internal bool NotifyBetrayal()
    {
        if (Contract is not { } contract) return false;

        EmployerTurned = true;
        return AnswersBetrayal(contract);
    }

    /// <summary>
    /// Tries the packages of one slot: starts or keeps one that can run; true when the slot's package runs.
    /// </summary>
    bool TrySlot(int slot, List<AiPackage> list, IPackageRules? rules)
    {
        if (slot == 0 && list.Count == 1)
        {
            if (Current != list[0]) Start(list[0], 0, rules);
            else if (Finished(list[0], rules))
            {
                // Finished and alone: its Leads to, else itself again once it can start (a patrol never does: its start test refuses the
                // finished running package, so it stays as it is).
                if (list[0].LeadsTo is { } hop && Find(hop) is { } follow && MayLead(list[0], rules)) Start(follow.Package, follow.Slot, rules);
                else if (CanStart(list[0], rules)) Start(list[0], 0, rules);
            }

            return true;
        }

        foreach (var p in list)
        {
            if (p == Current)
            {
                if (!Finished(p, rules)) return true;
                if (p.LeadsTo is { } next && Find(next) is { } follow && MayLead(p, rules))
                {
                    Start(follow.Package, follow.Slot, rules);
                    return true;
                }

                return false;
            }

            if (CanStart(p, rules))
            {
                Start(p, slot, rules);
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether package <paramref name="p"/> may start: a plain one always, another by the class rules (none given: never).
    /// </summary>
    bool CanStart(AiPackage p, IPackageRules? rules)
    {
        var kind = PackageClasses.Of(p.Signal);
        return kind == PackageClass.Plain || (rules?.CanStart(this, p, kind) ?? false);
    }

    /// <summary>
    /// Whether package <paramref name="p"/> is finished: never a plain one, another by the class rules (none given: never).
    /// </summary>
    bool Finished(AiPackage p, IPackageRules? rules)
    {
        var kind = PackageClasses.Of(p.Signal);
        return kind != PackageClass.Plain && (rules?.Finished(this, p, kind) ?? false);
    }

    /// <summary>
    /// Whether finished package <paramref name="p"/> may hand over to its <c>Leads to</c> (no rules given: yes).
    /// </summary>
    bool MayLead(AiPackage p, IPackageRules? rules) => rules?.MayLead(this, p, PackageClasses.Of(p.Signal)) ?? true;

    /// <summary>
    /// The package with id <paramref name="id"/> and its slot; null when the board has none.
    /// </summary>
    SlottedPackage? Find(string id)
    {
        foreach (var (slot, list) in _slots)
        {
            foreach (var p in list)
                if (p.Id == id) return new SlottedPackage(slot, p);
        }

        return null;
    }

    /// <summary>
    /// Whether any package on any slot's list (<see cref="_slots"/>, running or not) matches <paramref name="match"/>; a non-allocating pass
    /// where <paramref name="state"/> carries the caller's values so a static lambda can answer.
    /// </summary>
    internal bool AnySlottedPackage<TState>(TState state, Func<TState, AiPackage, bool> match)
    {
        for (int slot = 0; slot < _slots.Count; slot++)
        {
            var list = _slots.GetValueAtIndex(slot);
            for (int i = 0; i < list.Count; i++)
                if (match(state, list[i])) return true;
        }

        return false;
    }

    /// <summary>
    /// Starts a package in <paramref name="slot"/> (-1: a contract): ends the one it replaces, loads its roles, bumps the version, resets the home,
    /// bar table, mission town, destination and refugee state, then tells the rules it started.
    /// </summary>
    void Start(AiPackage package, int slot, IPackageRules? rules)
    {
        if (Current is { } old && old != package) rules?.Ended(this, old, PackageClasses.Of(old.Signal));
        Current = package;
        CurrentSlot = slot;
        CurrentIndex = slot >= 0 && _slots.TryGetValue(slot, out var list) ? list.IndexOf(package) : -1;
        Roles = package.Roles;
        RelaxWithLeader.Load(Roles);
        Version++;
        Home = OwnHome;
        BarTable = -1;
        BarWaits = false;
        MissionTown = -1;
        Destination = CampaignTown.None;
        WarLead = -1;
        WarPoint = null;
        RefugeeBroken = false;
        RefugeeTarget = -1;
        rules?.Started(this, package, PackageClasses.Of(package.Signal));
    }

    /// <summary>
    /// Makes the members think again at once (the squad's home or autonomy changed).
    /// </summary>
    public void Touch() => Version++;

    /// <summary>
    /// Starts a contract package that runs for <paramref name="hours"/> game hours from <paramref name="now"/> (docs/game/ai.md "Dialogue and AI":
    /// under 1 hour means 10 minutes, Observed), aimed at <paramref name="target"/> (its goals aimed at the squad's mission, as a bodyguard's, follow
    /// it). It takes precedence over the slots until it ends; then the slots choose again. Starting the contract already running does nothing (end
    /// time and target kept); a different one replaces it and the old one ends first, its end talk to the old target (<c>FUN_140272240</c>,
    /// <c>FUN_14026a110</c>, <b>Verified</b>); to start it again, end it first (<see cref="EndContract"/>). <paramref name="anyRange"/>: see
    /// <see cref="MissionAnyRange"/>. <paramref name="phase"/>: a campaign's phase package, which ends by its class's test
    /// (<see cref="PhaseContract"/>); given for the contract already running, it marks that one so.
    /// </summary>
    public void StartContract(AiPackage package, double now, double hours, IPackageRules? rules = null, CharacterId? target = null,
        bool anyRange = false, bool phase = false)
    {
        if (Contract is { } running)
        {
            if (running.Id == package.Id)
            {
                PhaseContract |= phase;
                return;
            }

            _ended = (running, MissionEmployer);
        }

        Contract = package;
        PhaseContract = phase;
        EmployerTurned = false;
        ContractEnd = now + (hours < 1 ? 10.0 / 60 : hours);
        ContractTown = Population.CampaignTown.None;
        MissionTarget = MissionEmployer = target ?? CharacterId.None;
        MissionAnyRange = anyRange && !MissionTarget.IsNone;
        Start(package, -1, rules);
    }

    /// <summary>
    /// The signature before <c>phase</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public void StartContract(AiPackage package, double now, double hours, IPackageRules? rules, CharacterId? target, bool anyRange) =>
        StartContract(package, now, hours, rules, target, anyRange, false);

    /// <summary>
    /// Ends the running contract now, as its hours running out would (engine API for code mods, not in the original): its end talk to its target,
    /// and the slots choose again on the next update. False when none runs.
    /// </summary>
    public bool EndContract()
    {
        if (Contract is not { } running) return false;

        EndRunning(running);
        return true;
    }

    /// <summary>
    /// The running contract ends: kept for its end talk to its employer (<see cref="TakeEnded"/>; <c>FUN_14026a110</c> aims event 30 at the
    /// package's <c>mission employer</c>), the mission target and employer cleared, and the slots choose again.
    /// </summary>
    void EndRunning(AiPackage contract)
    {
        _ended = (contract, MissionEmployer);
        Contract = null;
        PhaseContract = false;
        EmployerTurned = false;
        ContractTown = Population.CampaignTown.None;
        MissionTarget = MissionEmployer = CharacterId.None;
        MissionAnyRange = false;
        Current = null;
    }

    /// <summary>
    /// Makes a package of the slots the current one again without its start (the original keeps the running package object on its platoon while the
    /// squad is out of the world); false when no slot lists it.
    /// </summary>
    public bool Resume(AiPackage package)
    {
        foreach (var (slot, list) in _slots)
        {
            if (list.Contains(package))
            {
                Start(package, slot, null);
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// A saved contract (<see cref="Saving.AiSave"/>) running again until <paramref name="end"/>, aimed at <paramref name="target"/> (none: the
    /// save named none, or a character that is not in the world) for <paramref name="employer"/> (none: the target). As the original's load
    /// (<c>FUN_140272c20</c>), the package starts first, then the saved state replaces what the start set: the blackboard's target town
    /// <paramref name="targetTown"/> (<see cref="Destination"/>) when the save names one, and the package's mission town <paramref name="town"/>
    /// (<see cref="ContractTown"/>; none when the save names none; for a class whose start set its own <see cref="MissionTown"/>, a retreat or a
    /// shipping, the saved town replaces that when it names a placed town, and an unnamed one keeps what the start chose).
    /// <paramref name="phase"/>: see <see cref="PhaseContract"/>.
    /// </summary>
    public void ResumeContract(AiPackage package, double end, IPackageRules? rules = null, CharacterId? target = null, bool anyRange = false,
        CharacterId? employer = null, CampaignTown? town = null, CampaignTown? targetTown = null, bool phase = false)
    {
        Contract = package;
        PhaseContract = phase;
        EmployerTurned = false;
        ContractEnd = end;
        MissionTarget = target ?? CharacterId.None;
        MissionEmployer = employer is { IsNone: false } hirer ? hirer : MissionTarget;
        MissionAnyRange = anyRange && !MissionTarget.IsNone;
        Start(package, -1, rules);
        if (targetTown is { IsNone: false } saved) Destination = saved;
        if (town is not { } mission) return;

        if (MissionTown < 0) ContractTown = mission;
        else if (mission.Site >= 0) (MissionTown, Destination) = (mission.Site, targetTown is { IsNone: false } kept ? kept : mission);
    }

    /// <summary>
    /// The signature before <c>phase</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public void ResumeContract(AiPackage package, double end, IPackageRules? rules, CharacterId? target, bool anyRange, CharacterId? employer,
        CampaignTown? town, CampaignTown? targetTown) =>
        ResumeContract(package, end, rules, target, anyRange, employer, town, targetTown, false);

    /// <summary>
    /// The package <c>change AI</c> put in place of the template's (saved as <c>replacementAI</c>); null: the template's.
    /// </summary>
    public AiPackage? Replacement { get; private set; }

    /// <summary>
    /// The packages a code mod's <see cref="SetSquadPackages"/> put in place of the template's, by slot as given (saved as <c>meitou packages</c>,
    /// with <see cref="Replacement"/> the first of the highest slot); null: none (the template's, or <see cref="Replacement"/> alone).
    /// </summary>
    public IReadOnlyList<SlottedPackage>? Replacements { get; private set; }

    /// <summary>
    /// The squad's mission target: whom its running contract is aimed at (none without one).
    /// </summary>
    public CharacterId MissionTarget { get; private set; } = CharacterId.None;

    /// <summary>
    /// The running contract's <c>mission town</c> (the package's hand +0x8): the town of the player's faction nearest the squad when it started
    /// (<c>Contract_HiredAlly</c>'s start <c>FUN_140289490</c> and <c>Contract_DefendPlayerBase</c>'s <c>FUN_14028a170</c>, <b>Verified</b>): where a
    /// bodyguard's stand-in goes once its employer is gone from the world, the outpost a base defender guards (whose start also makes it the
    /// blackboard's target town, <see cref="Destination"/>, and its mission target, <see cref="AimMissionAtTown"/>); while a contract runs it is the
    /// squad's town for its town goals (<c>FUN_140269cd0</c>). None without one. Saved with the contract (<see cref="Saving.AiSave"/>); not hashed.
    /// </summary>
    public Population.CampaignTown ContractTown { get; set; } = Population.CampaignTown.None;

    /// <summary>
    /// The running contract's mission town (the override's own +0x8 hand, which the original saves as <c>mission town</c>): a retreat's or a
    /// shipping's (<see cref="MissionTown"/>, set by its start), else the contract classes' (<see cref="ContractTown"/>, none without one).
    /// </summary>
    public Population.CampaignTown ContractMissionTown =>
        MissionTown >= 0 ? Population.CampaignTown.OfSite(MissionTown) : ContractTown;

    /// <summary>
    /// Whom the running contract works for (the package's <c>mission employer</c>, <c>FUN_140285ba0</c> writes the dialogue target into it and the
    /// mission target): its end talk's partner; none without a contract.
    /// </summary>
    public CharacterId MissionEmployer { get; private set; } = CharacterId.None;

    /// <summary>
    /// The contract's mission is its mission town, not a character (<c>Contract_DefendPlayerBase</c>'s start copies the town hand over the
    /// mission target, <c>FUN_14028a170</c>): the mission target is cleared; the employer stays.
    /// </summary>
    public void AimMissionAtTown()
    {
        MissionTarget = CharacterId.None;
        MissionAnyRange = false;
    }

    /// <summary>
    /// The contract's assault takes its mission target wherever it is, not only within the manoeuvre mode's reach (engine API for code mods,
    /// <see cref="StartContract.AnyRange"/>; saved as <see cref="Saving.AiSave.AnyRangeKey"/>). False without a mission target.
    /// </summary>
    public bool MissionAnyRange { get; private set; }

    /// <summary>
    /// The contract that ended on the last <see cref="Update"/> and its employer, until <see cref="TakeEnded"/> takes it.
    /// </summary>
    (AiPackage Package, CharacterId Target)? _ended;

    /// <summary>
    /// The contract that ended since the last call (the AI fires the leader's <c>contract end talk passive</c>, event 30), or null.
    /// </summary>
    public (AiPackage Package, CharacterId Target)? TakeEnded()
    {
        var e = _ended;
        _ended = null;
        return e;
    }

    /// <summary>
    /// Dialogue's <c>change AI</c> (<c>FUN_140272430</c>): the squad's packages become <paramref name="package"/> alone and it starts at once (every
    /// member chooses again). A running contract keeps running.
    /// </summary>
    public void Replace(AiPackage package, IPackageRules? rules = null)
    {
        Replacement = package;
        Replacements = null;
        _slots.Clear();
        _slots[0] = [package];
        if (Contract is null) Start(package, 0, rules);
        else Version++;
    }

    /// <summary>
    /// A code mod's <see cref="SetSquadPackages"/>: the squad's packages become <paramref name="packages"/>, each in its slot (a slot's in the order
    /// given, a repeat left out), and every member chooses again; without a running contract the board chooses at once (<see cref="Update"/>), so a
    /// package that cannot start leaves the one running until a slot's package can.
    /// </summary>
    public void ReplaceAll(IReadOnlyList<SlottedPackage> packages, IPackageRules? rules = null)
    {
        ArgumentOutOfRangeException.ThrowIfZero(packages.Count);
        _slots.Clear();
        foreach (var (slot, package) in packages)
        {
            if (!_slots.TryGetValue(slot, out var list)) _slots[slot] = list = [];
            if (!list.Contains(package)) list.Add(package);
        }

        Replacements = [.. Packages];
        Replacement = Replacements[0].Package;
        Version++;
        if (Contract is null) Update(rules);
    }

    /// <summary>
    /// Adds <paramref name="packages"/> to slot 0 after its own, each one the slot does not hold yet (<c>FUN_14026c160</c>): a restored platoon's
    /// faction <c>AI fallback</c>, which its constructor adds after its saved <c>replacementAI</c> (<c>FUN_1407ee2d0</c>). The running package stays.
    /// </summary>
    public void AddAtSlotZero(IEnumerable<AiPackage> packages)
    {
        if (!_slots.TryGetValue(0, out var list)) _slots[0] = list = [];
        foreach (var p in packages)
            if (!list.Contains(p)) list.Add(p);
    }

    /// <summary>
    /// Adds the board's state to the world's state hash (the derived claims are left out).
    /// </summary>
    internal void Hash(ref StateHasher hasher)
    {
        hasher.Add(CurrentSlot);
        hasher.Add(CurrentIndex);
        hasher.Add(Version);
        hasher.Add(Contract is not null);
        hasher.Add(ContractEnd);
        if (!MissionTarget.IsNone) hasher.Add(MissionTarget);
        if (!MissionEmployer.IsNone && MissionEmployer != MissionTarget) hasher.Add(MissionEmployer);   // differs only for a town mission
        if (MissionAnyRange) hasher.Add(0x416E7952);   // only when a code mod set it, so worlds without one hash as before
        if (PhaseContract) HashPhase(ref hasher);
        if (EmployerTurned) hasher.Add(0x5475726E);
        if (Replacement is not null) hasher.Add(Rng.StableHash(Replacement.Id));
        if (Replacements is { } slots) HashReplacements(ref hasher, slots);
        hasher.Add(Intact);
        hasher.Add(PatrolStart);
        hasher.Add(Home?.Position ?? default);
        if (BarTable >= 0) hasher.Add(BarTable);
        if (MissionTown >= 0) hasher.Add(MissionTown + 0x4D69);
        if (HeldMission is { } held) hasher.Add(held.Site + 0x48654C64);

        // The package classes' own state, only once one has run (worlds without them hash as before).
        if (BarWaits) hasher.Add(0x62617277);
        if (MarksOrdered) hasher.Add(0x4F726472);
        if (!Destination.IsNone)
        {
            hasher.Add(Destination.Site);
            hasher.Add(Destination.PlayerTown);
        }

        if (TraderWait > 0)
        {
            hasher.Add(TraderState);
            hasher.Add(TraderWait);
            hasher.Add(InTown.Site);
            hasher.Add(InTown.PlayerTown);
            if (InTown.Nest > 0) hasher.Add(InTown.Nest + 0x4E657374);   // only in a nest, so the other worlds hash as before
            hasher.Add(InTownSince);
            if (!TraderLeft.IsNone)
            {
                hasher.Add(TraderLeft.Site);
                hasher.Add(TraderLeft.PlayerTown);
                if (TraderLeft.Nest > 0) hasher.Add(TraderLeft.Nest + 0x4E657374);
            }
        }

        // Only a code mod's visit sets it, so a world without one hashes as before.
        if (VisitArrivalPending) hasher.Add(VisitArrivalPending);

        if (AssaultEnemy >= 0 || AssaultDone)
        {
            hasher.Add(AssaultStart);
            hasher.Add(AssaultEnemy);
            hasher.Add(AssaultDone);
        }

        if (AssaultCooldown >= 0) hasher.Add(AssaultCooldown);

        if (OccupyAway > 0) hasher.Add(OccupyAway);
        if (RefugeeBroken || RefugeeTarget >= 0)
        {
            hasher.Add(RefugeeBroken);
            hasher.Add(RefugeeTarget);
        }
    }

    /// <summary>
    /// A code mod's packages by slot (<see cref="Replacements"/>); only a mod sets them, so worlds without one hash as before.
    /// </summary>
    static void HashReplacements(ref StateHasher hasher, IReadOnlyList<SlottedPackage> slots)
    {
        hasher.Add(0x506B6773 + slots.Count);
        foreach (var (slot, package) in slots)
        {
            hasher.Add(slot);
            hasher.Add(Rng.StableHash(package.Id));
        }
    }

    /// <summary>
    /// A campaign's phase package: its mark, and the war classes' mission (<see cref="ContractTown"/>, <see cref="WarLead"/>,
    /// <see cref="WarSpeed"/>, <see cref="WarPoint"/>) once their start set it. Only a campaign sets these, so worlds without one hash as before.
    /// </summary>
    void HashPhase(ref StateHasher hasher)
    {
        hasher.Add(0x50686173);
        if (!ContractTown.IsNone)
        {
            hasher.Add(ContractTown.Site);
            hasher.Add(ContractTown.PlayerTown);
            hasher.Add(ContractTown.Nest);
        }

        if (WarLead >= 0)
        {
            hasher.Add(WarLead);
            hasher.Add((int)WarSpeed);
        }

        if (WarPoint is { } point) hasher.Add(point);
    }
}

/// <summary>
/// A flight the think asks the <see cref="FleeSystem"/> to start (<see cref="AiMind.FleeRequest"/>).
/// </summary>
public enum FleeAsk : byte
{
    /// <summary>
    /// No flight asked.
    /// </summary>
    None = 0,
    /// <summary>
    /// Self preservation's provider 35: from the threats attacking it, until none is left (<see cref="CharacterCold.FleesAlone"/>).
    /// </summary>
    Threat = 1,
    /// <summary>
    /// A goal 35 of its lists: from the enemies it senses, until none is in sight and nobody attacks it (the squads' rule).
    /// </summary>
    Enemies = 2,
}

/// <summary>
/// Where goal 148 Find and rescue if there's beds stood for a character whose goal lists weigh it, at the carry system's last rescue beat
/// (<see cref="AiMind.BedRescueNote"/>): a debugging aid the action log writes (docs/simulation.md "Action log").
/// </summary>
public enum BedRescueNote : byte
{
    /// <summary>
    /// Not looked at: its goal lists do not hold 148, or no beat ran yet.
    /// </summary>
    None = 0,
    /// <summary>
    /// Not eligible: on Hold, carrying, or it is not able to lift (no usable left arm, or the row is not in its repertoire).
    /// </summary>
    CannotLift = 1,
    /// <summary>
    /// Not eligible: nobody in the world is knocked out.
    /// </summary>
    NobodyDown = 2,
    /// <summary>
    /// Not eligible: no downed ally its finder takes (own or allied faction, sensed or in sight, not given up; none while its squad fights).
    /// </summary>
    NoBody = 3,
    /// <summary>
    /// Not eligible: a downed ally, but the bed search finds no bed for it.
    /// </summary>
    NoBed = 4,
    /// <summary>
    /// Wanted, not chosen: its think chose another goal.
    /// </summary>
    NotChosen = 5,
    /// <summary>
    /// The lift started (row 148).
    /// </summary>
    Lifting = 8,
    /// <summary>
    /// Not eligible: the downed ally found is one goal 106 would not lay in a bed (a grudge tag, a bounty owed to a police-like rescuer, not regarded
    /// as friendly).
    /// </summary>
    NoPutIn = 9,
}

/// <summary>
/// What the AI decided for one character (<see cref="CharacterCold.Ai"/>): the goal it acts out, where its post and bed are, the fight it asks for.
/// </summary>
public sealed class AiMind
{
    /// <summary>
    /// Notifies the character table when a goal or post changes one of its sweep columns.
    /// </summary>
    internal event Action<ColdColumn>? PostChanged;

    /// <summary>
    /// The squad it thinks for (fixed for the mind's life: a character does not change squads), held so the think needs no lookup. Not hashed (the
    /// squad is).
    /// </summary>
    public required Squad Squad { get; init; }

    /// <summary>
    /// Its place among the squad's members when the mind was made: which bed and which node of the home it takes.
    /// </summary>
    public int MemberIndex { get; init; }

    /// <summary>
    /// The goal being acted out (null before the first think).
    /// </summary>
    public AiGoal? Goal
    {
        get;
        set
        {
            if (ReferenceEquals(field, value)) return;

            bool patrol = PatrolGoal;
            if (Squad.Ai is { } board && (Crowds(field) || Crowds(value))) board.CrowdMoved = true;
            field = value;

            PostChanged?.Invoke(ColdColumn.FollowMeDirty);
            if (patrol != PatrolGoal) PostChanged?.Invoke(ColdColumn.Patrol);
        }
    }

    /// <summary>
    /// Whether this mind acts a patrol goal, even while waiting for its first point.
    /// </summary>
    internal bool PatrolGoal => Goal is { Task.Type: TaskType.Patrol };

    /// <summary>
    /// Whether a goal's score falls with each squad mate on it.
    /// </summary>
    static bool Crowds(AiGoal? goal) => goal is not null && TaskProfiles.Of(goal.Task.Type).Crowd != 1;

    /// <summary>
    /// The current goal's held score: the type it was scored for and the score its last think gave it after the desire filters' held-score asks
    /// (<see cref="GoalDesireKind.HeldScore"/>); kept only while a desire filter is registered, NaN before. Derived from the think, not saved or
    /// hashed (it follows the hashed goal and the filters' answers).
    /// </summary>
    internal (TaskType Type, float Score) HeldScore { get; set; } = (TaskType.None, float.NaN);

    /// <summary>
    /// The goal's plan (<see cref="TaskPlanner"/>), leaf first: the step carried out is the first. A planned goal keeps it while it stays the current
    /// goal, its running step ending by its own tests (<see cref="PlanSteps"/>); a goal that is its own plan is planned again at every think.
    /// </summary>
    public List<PlanStep> Plan { get; } = [];

    /// <summary>
    /// The plan's first step (None without a plan).
    /// </summary>
    public TaskType Step => Plan.Count > 0 ? Plan[0].Type : TaskType.None;
    /// <summary>
    /// The behaviour the engine acts the goal out with (<see cref="TaskBehaviours.Of"/>).
    /// </summary>
    public AiBehaviour Behaviour
    {
        get;
        set
        {
            bool changed = (field == AiBehaviour.Turret) != (value == AiBehaviour.Turret);
            field = value;
            if (changed) PostChanged?.Invoke(ColdColumn.Turret);
        }
    }

    /// <summary>
    /// The <see cref="Blackboard.Version"/> the goal was chosen under.
    /// </summary>
    public int Version { get; set; } = -1;

    /// <summary>
    /// Its own spot: where it stood when the AI took it over (the stand-in where the home has no node or bed for it).
    /// </summary>
    public Vector2 Post { get; set; }

    /// <summary>
    /// The game hours (<see cref="World.GameHours"/>) until which it is committed to its goal: the goal's timer (<c>AITaskSytem</c> <c>+0x280</c>,
    /// docs/game/ai-tasks.md "Desire and commitment"). Not saved.
    /// </summary>
    public double CommitUntil { get; set; }

    /// <summary>
    /// The task's timer (<c>AITaskSytem</c> <c>+0x288</c>, <c>FUN_14050d130</c>, <b>Verified</b>): rolled from now at each start of a step whose
    /// commit step commits (<see cref="AiSystem.CommitStep"/>); a row with TaskData <c>+0x21</c> ends when it passes. Not saved.
    /// </summary>
    public double TaskCommitUntil { get; set; }

    /// <summary>
    /// Its <c>+0x21</c> commitment ended at this think (<see cref="TierRungs.Begin"/>): the serial looks that skip a committed character look at it
    /// again before its next choice (<see cref="Kidnap.CaptiveGoals"/>). Consumed by that look or cleared by the next think. Hashed while set.
    /// </summary>
    public bool CommitEnded { get; set; }

    /// <summary>
    /// Its staying-home (<c>43</c>) task commitment ended (<see cref="TierRungs"/>): the next seat-claim pass
    /// (<see cref="TownPlaceClaims.ClaimSeats"/>) draws a fresh piece of furniture instead of keeping the one it just finished, even if staying home
    /// won again in the same think. Cleared by the next seat-claim pass; hashed while set.
    /// </summary>
    internal bool RedrawStaySeat { get; set; }

    /// <summary>
    /// The tick its current goal was taken up (<see cref="AiSystem"/>'s act-out): an engine task started before it does not displace that goal's plan.
    /// Runtime only: not saved or hashed.
    /// </summary>
    public long GoalTick { get; set; }

    /// <summary>
    /// Where its town goal goes (a node, a shop, a town; null: not picked yet, picked when the goal is acted out).
    /// </summary>
    public Vector3? Target { get; set; }

    /// <summary>
    /// The centre and radius <see cref="MovementSystem"/>'s wander uses instead of the squad's home (radius 0: the squad's).
    /// </summary>
    public Vector2 WanderCentre { get; set; }
    /// <summary>
    /// The radius of the wander round <see cref="WanderCentre"/> (0: the squad's home's).
    /// </summary>
    public float WanderRadius { get; set; }

    /// <summary>
    /// A player-faction character's mind (always with <see cref="PlayerSide"/>). Its own lists' goals are weighed only once their type is on the
    /// chooser's rungs or a code mod's (<see cref="AiSystem.OnRungs"/>); the rest stay the sources' (<see cref="DecisionSystem"/>).
    /// </summary>
    public bool Player { get; init; }

    /// <summary>
    /// The mind <c>Character::setupAI</c> (<c>FUN_140621b70</c>, <b>Verified</b>) gives a player-faction character (with <see cref="Player"/>): its
    /// own lists in <see cref="RaceGoals"/>, the role lists of its squad's package when the AI runs the squad (<see cref="SquadAutonomy"/>, else
    /// none: the player's platoon runs no package), and the one chooser (<see cref="Ladder"/>) with the sources' rungs for a player character. Made
    /// each tick for any member that lacks it (<c>AiSystem</c>'s schedule step); not saved, as the original builds it at every load.
    /// </summary>
    public bool PlayerSide { get; init; }

    /// <summary>
    /// The tick and row of the last task the think started for a player character (<see cref="RunningTask.Tick"/>, <see cref="RunningTask.Row"/>):
    /// while that provenance runs its task, the task is the AI's own (<see cref="Owns"/>). Hashed with <see cref="Player"/>.
    /// </summary>
    public long OwnTick { get; set; }
    /// <summary>
    /// The row of the task started at <see cref="OwnTick"/>.
    /// </summary>
    public TaskType OwnRow { get; set; }

    /// <summary>
    /// Whether <paramref name="run"/> is the provenance of a task the think started for this mind's character (a goal's, of its tick and row).
    /// </summary>
    public bool Owns(RunningTask run) => run.Source == TaskSource.Goal && run.Tick == OwnTick && run.Row == OwnRow;

    /// <summary>
    /// Its own goal lists beside its squad's (<c>setupAI</c> <c>FUN_140621b70</c>, <b>Verified</b>): its faction's <c>AI Goals</c> when no contract
    /// ran as the mind was made, then its race's (<see cref="AiDatabase.OwnGoals"/>; a debug spawn that must aggro also gets Attack enemies),
    /// looked up once when the mind is made (the lookup takes a lock; the think runs on every worker). Follows from the race and faction, so not
    /// hashed.
    /// </summary>
    public IReadOnlyList<AiGoal> RaceGoals { get; init; } = [];

    /// <summary>
    /// It was sent walking to a spot and has not arrived.
    /// </summary>
    public bool Walking { get; set; }

    /// <summary>
    /// The spot its last walk ended at on its own (the movement followed the path to its last point, <see cref="WalkEnd.Finished"/>, and no fight or
    /// flight took it): the original counts a finished path as arrival before any distance test (<c>isAtLocation</c> <c>FUN_1405a2450</c>, Verified).
    /// Cleared when it walks again; <see cref="ArrivedFrom"/> is where the walk ended.
    /// </summary>
    public Vector2? ArrivedAt { get; set; }

    /// <summary>
    /// Where it stood when the walk to <see cref="ArrivedAt"/> finished. Not hashed: it follows the position.
    /// </summary>
    public Vector3 ArrivedFrom { get; set; }

    /// <summary>
    /// How far (units, X/Z) it may have moved from <see cref="ArrivedFrom"/> and still count as arrived at <see cref="ArrivedAt"/> (engine choice:
    /// shoves from its neighbours stay within it, another system's walk, a round to a door, does not).
    /// </summary>
    public const float ArrivedDrift = 20;

    /// <summary>
    /// How far up or down it may have moved from <see cref="ArrivedFrom"/> and still count as arrived: the original's |dy| slack of
    /// <c>isAtLocation</c> (20). Past it, it is on another floor, as one a fight took from a roof to the floor under it (#1446).
    /// </summary>
    public const float ArrivedRise = 20;

    /// <summary>
    /// Its last walk finished at <paramref name="target"/> and it still stands where that walk ended (<see cref="ArrivedDrift"/>, on the same floor:
    /// <see cref="ArrivedRise"/>).
    /// </summary>
    public bool ArrivedThere(Vector2 target, Vector3 here)
    {
        if (ArrivedAt != target || MathF.Abs(here.Y - ArrivedFrom.Y) >= ArrivedRise) return false;

        float dx = here.X - ArrivedFrom.X;
        float dz = here.Z - ArrivedFrom.Z;
        return dx * dx + dz * dz <= ArrivedDrift * ArrivedDrift;
    }

    /// <summary>
    /// Walks in a row that ended away from the spot (no way there, or interrupted); at <see cref="AiSystem.MaxFailedWalks"/> it gives the spot up.
    /// </summary>
    public int FailedWalks { get; set; }

    /// <summary>
    /// The home's spots kept failing: it uses <see cref="Post"/> instead until its home changes.
    /// </summary>
    public bool HomeUnreachable { get; set; }

    /// <summary>
    /// Walks to its seat kept failing: it does not relax or sit there any more.
    /// </summary>
    public bool SeatUnreachable { get; set; }

    /// <summary>
    /// The guard post of its town it holds for 157 Static town guard, one made off a town building's door (<see cref="SeatClaim.Post"/>;
    /// <see cref="AiSystem"/>'s serial step draws it on the package cadence); null on another goal or when no post
    /// was free. Not saved: a load draws again (derived, not hashed).
    /// </summary>
    public SeatClaim? TownPost { get; set; }

    /// <summary>
    /// The guard (or fallback general) post of its home building it goes to for 38 / 268 Static guard
    /// (<see cref="TownPlaceClaims.ClaimHomeGuardPosts"/>); walkers may share one, only <see cref="HomeGuardHeld"/> holds it. Null when another
    /// goal is active, when none was free or when another guard held it on arrival. Not saved: a load draws again (derived, not hashed).
    /// </summary>
    public SeatClaim? HomeGuardPost { get; set; }

    /// <summary>
    /// Whether it holds <see cref="HomeGuardPost"/>: it reached the post while nobody else held it (<c>Task_StandAtNode</c>'s update
    /// <c>FUN_140354b90</c> writes the holder), until its goal ends (<c>FUN_140354d30</c> clears it). Derived, not hashed.
    /// </summary>
    public bool HomeGuardHeld { get; set; }

    /// <summary>
    /// The tick <see cref="HomeGuardPost"/> was chosen on for the current 38 / 268 goal; a goal taken up after it chooses again. Derived, not hashed.
    /// </summary>
    public long HomeGuardPostTick { get; set; } = -1;

    /// <summary>
    /// Set when it reached its home guard post and another guard held it (<c>FUN_140354b90</c> sets the task's failed flag): the next think ends the
    /// goal (<see cref="AiSystem.EndStep"/>), which clears it. Derived, not hashed.
    /// </summary>
    public bool HomeGuardPostLost { get; set; }

    /// <summary>
    /// The post of its squad's gate it holds (an index of <see cref="GatePost.Posts"/>) for a guard post goal of a gate it lives in (the serial step
    /// draws it on the package cadence, <see cref="TownPlaceClaims.ClaimGatePosts"/>); null on another goal or when none was free. Not saved: a load
    /// draws again (derived, not hashed).
    /// </summary>
    public (TownBuilding Gate, int Index)? GatePost { get; set; }

    /// <summary>
    /// The sitting clip of the chair it sits on (<see cref="HomeSpot.SitClip"/>), for <see cref="AnimationSystem"/>; null when not seated. Follows
    /// from the goal and seat, so not hashed.
    /// </summary>
    public string? SitClip
    {
        get;
        set
        {
            bool changed = (field is null) != (value is null);
            field = value;
            if (changed) PostChanged?.Invoke(ColdColumn.Sitting);
        }
    }

    /// <summary>
    /// That chair's held tool (<see cref="HomeSpot.SitTool"/>), which <c>Task_OperateMachine</c> attaches for every seated user
    /// (docs/game/buildings-production.md "Held tool"); null when not seated or the seat has none. Held only while the AI's own rest row runs
    /// (<see cref="CharacterCold.Running"/>), as a player's rest order leaves it behind. Set with <see cref="SitClip"/>, so not hashed.
    /// </summary>
    public string? SitTool { get; set; }

    /// <summary>
    /// That chair's functionality <c>hunger rate</c> (<see cref="HomeSpot.HungerRate"/>; 1 when not seated). Set with <see cref="SitClip"/>, so not
    /// hashed.
    /// </summary>
    public float SitHungerRate { get; set; } = 1;

    /// <summary>
    /// Reserved node on a registered shared seat for this character's <see cref="Blackboard.SeatClaims"/> entry (bar relaxation or staying home);
    /// null when unclaimed or on an unregistered seat. Derived, not saved or hashed.
    /// </summary>
    internal SharedSeatHold? SeatHold { get; set; }

    /// <summary>
    /// Reserved node on a registered shared seat for this character's <see cref="Blackboard.SitClaims"/> entry (sitting around or reigning);
    /// null when unclaimed or on an unregistered seat. Derived, not saved or hashed.
    /// </summary>
    internal SharedSeatHold? SitHold { get; set; }

    /// <summary>
    /// The shared-seat node reservation matching <paramref name="sitting"/> (<see cref="SitHold"/> for sitting around/reigning, else
    /// <see cref="SeatHold"/>).
    /// </summary>
    internal SharedSeatHold? SharedSeatOf(bool sitting) => sitting ? SitHold : SeatHold;

    /// <summary>
    /// Clears the chair sitting clip, held tool and hunger rate; the one place that resets an AI seat pose.
    /// </summary>
    public void ClearSeatPose()
    {
        SitClip = null;
        SitTool = null;
        SitHungerRate = 1;
    }

    /// <summary>
    /// The work goals' pick of building (<see cref="AiBehaviour.Work"/>): the number of picks made since it last stopped working, so the plan's
    /// finder and the act-out name the same building (the pick is a roll of this and the character), and whether it is working now.
    /// </summary>
    public int WorkEpoch { get; set; }

    /// <summary>
    /// The roll that picks this goal's node among the home's (uniform; 0: not drawn yet, the member's round robin stands in) and the number of draws:
    /// renewed when a goal is taken up anew.
    /// </summary>
    public ulong NodeRoll { get; set; }
    /// <summary>
    /// The number of node draws behind <see cref="NodeRoll"/>.
    /// </summary>
    public int NodeEpoch { get; set; }
    /// <summary>
    /// Whether it is working now (see <see cref="WorkEpoch"/>).
    /// </summary>
    public bool WorkActive { get; set; }

    /// <summary>
    /// The town building it operates this tick (Task_OperateMachine, row 87, at the building) or empties the output of (row 92), and the faction
    /// owning its machine; set by the think, applied by <see cref="Production.ProductionSystem"/> (derived, not hashed).
    /// </summary>
    public TownBuilding? WorkOperate
    {
        get;
        set
        {
            bool changed = (field is null) != (value is null);
            field = value;
            if (changed) PostChanged?.Invoke(ColdColumn.Operator);
        }
    }
    /// <summary>
    /// The town building it empties the output of this tick (row 92; see <see cref="WorkOperate"/>; derived, not hashed).
    /// </summary>
    public TownBuilding? CollectFrom
    {
        get;
        set
        {
            bool changed = (field is null) != (value is null);
            field = value;
            if (changed) PostChanged?.Invoke(ColdColumn.Operator);
        }
    }
    /// <summary>
    /// The workstation or training dummy of its home it pretend-operates (row 221 from 3 or 275); set by the think, applied by
    /// <see cref="Production.ProductionSystem"/> (derived, not hashed).
    /// </summary>
    public HomeSpot? PretendAt
    {
        get;
        set
        {
            bool changed = (field is null) != (value is null);
            field = value;
            if (changed) PostChanged?.Invoke(ColdColumn.Operator);
        }
    }

    /// <summary>
    /// The town building it fills (Task_FillMachine, row 93, at the building) with the inputs it carries this tick; set by the think, applied by
    /// <see cref="Production.ProductionSystem"/> (derived, not hashed).
    /// </summary>
    public TownBuilding? FillTo
    {
        get;
        set
        {
            bool changed = (field is null) != (value is null);
            field = value;
            if (changed) PostChanged?.Invoke(ColdColumn.Operator);
        }
    }

    /// <summary>
    /// The plan's step 93 Filling machine into the ditch target (rows 113, 114, 242) is due: the think sets it, <see cref="Kidnap.TownDutySystem"/>
    /// starts the errand and clears it (derived, not hashed).
    /// </summary>
    public bool DitchRequest
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            PostChanged?.Invoke(ColdColumn.TownRequest);
        }
    }
    /// <summary>
    /// The plan's step 92 Collecting resource from a loose item or a storage (row 94's sources) is due: the think sets it,
    /// <see cref="Kidnap.TownDutySystem"/> starts the errand and clears it (derived, not hashed).
    /// </summary>
    public bool FetchRequest
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            PostChanged?.Invoke(ColdColumn.TownRequest);
        }
    }
    /// <summary>
    /// The plan's step 69 Putting down is due: the think sets it, the AI's serial step has the carry system put the body down and clears it
    /// (derived, not hashed).
    /// </summary>
    public bool PutDownRequest { get; set; }
    /// <summary>
    /// The faction owning the machine of <see cref="WorkOperate"/> (-1: none; derived, not hashed).
    /// </summary>
    public int WorkOwner { get; set; }

    /// <summary>
    /// The building its work goals picked (set with <see cref="WorkClip"/>).
    /// </summary>
    public TownBuilding? WorkBuilding { get; set; }

    /// <summary>
    /// The workplace it holds an operator slot of while on 189 / 190 (<see cref="AiSystem"/>'s serial step claims it on the package cadence); null on
    /// another goal or when no workplace had a free slot. Not saved: a load claims again (derived, not hashed).
    /// </summary>
    public TownBuilding? WorkPost
    {
        get;
        set
        {
            bool changed = (field is null) != (value is null);
            field = value;
            if (changed) PostChanged?.Invoke(ColdColumn.Operator);
        }
    }

    /// <summary>
    /// The town the worker goals (189, 190) find their workplaces in: the character's own status town, as their finders read it
    /// (<c>FUN_1408cac60</c>, status <c>+0x88</c>); stamped by the serial schedule, a player-faction mind's every tick, an NPC mind's on the package
    /// cadence (derived, not hashed).
    /// </summary>
    public CampaignTown WorkTown { get; set; } = CampaignTown.None;

    /// <summary>
    /// The clip it plays at its work (the ANIMATION its building's functionality names), cleared with <see cref="CharacterCold.ActionClip"/> when it
    /// stops; null when not working.
    /// </summary>
    public string? WorkClip { get; set; }

    /// <summary>
    /// Its work building's BUILDING_FUNCTIONALITY (string id; null without one), whose <c>animation events</c> sound on <see cref="WorkClip"/>. Set
    /// with it, so not hashed.
    /// </summary>
    public string? WorkFunctionality { get; set; }

    /// <summary>
    /// Its work building's functionality <c>hunger rate</c> (1 by default), what <c>Task_OperateMachine</c> gives its operator. Set with
    /// <see cref="WorkClip"/>, so not hashed.
    /// </summary>
    public float WorkHungerRate { get; set; } = 1;

    /// <summary>
    /// How near it must come to the building it walks to for its work (<see cref="AiSystem.WorkRangeOf"/>). Set with that building each think, so not
    /// hashed.
    /// </summary>
    public float WorkRange { get; set; } = AiSystem.WorkReach;

    /// <summary>
    /// Its first think puts it where its plan's walk ends (<see cref="Squad.Resume"/>: back from its town's time unloaded); cleared by that think.
    /// </summary>
    public bool Resume { get; set; }

    /// <summary>
    /// Where the serial step puts it this tick (set by the think that took <see cref="Resume"/> up); null otherwise.
    /// </summary>
    public Vector3? PlaceAt { get; set; }

    /// <summary>
    /// The bed the serial step lies it in this tick (set by the think that arrived at its home's bed spot to sleep); null otherwise.
    /// </summary>
    public string? BedAt { get; set; }

    /// <summary>
    /// Whom its follow goal follows instead of the squad leader: the contract's mission target for a goal aimed at it (none: the leader).
    /// </summary>
    public CharacterId FollowTarget { get; set; } = CharacterId.None;

    /// <summary>
    /// Whom the think picked to assault (<see cref="AiBehaviour.Assault"/>); the serial step sends the attack and clears it.
    /// </summary>
    public CharacterId AssaultTarget { get; set; } = CharacterId.None;

    /// <summary>
    /// The Medic goal's finder result (<see cref="AiBehaviour.Medic"/>): the patient and score <see cref="FirstAid.FirstAidSystem.FindPatient"/> gave
    /// on the character's last sweep turn (none and 0: no patient). The finder shares scratch lists, so it runs in the serial sweep and the parallel
    /// think reads what it kept.
    /// </summary>
    public CharacterId MedicPatient { get; set; } = CharacterId.None;
    /// <summary>
    /// The finder's score for <see cref="MedicPatient"/> (0: no patient).
    /// </summary>
    public float MedicScore { get; set; }

    /// <summary>
    /// The think chose the Medic goal: the serial step of the same tick starts the treatment
    /// (<see cref="FirstAid.FirstAidSystem.SendGoalTreatments"/>) and clears it (not hashed).
    /// </summary>
    public bool MedicAsk { get; set; }

    /// <summary>
    /// The think reached Fixing Legs' own step (<see cref="AiBehaviour.HealLegs"/>): the serial step of the same tick starts the treatment of the
    /// character itself (<see cref="FirstAid.FirstAidSystem.SendGoalTreatments"/>) and clears it (not hashed).
    /// </summary>
    public bool HealLegsAsk { get; set; }

    /// <summary>
    /// The think acts 129 Approaching fast out: the serial step of the same tick has the campaign's announcement said (<c>AiSystem.SendAnnouncements</c>,
    /// <see cref="PopulationSystem.Announce"/>) and clears it (not hashed).
    /// </summary>
    public bool AnnounceAsk { get; set; }

    /// <summary>
    /// The announcement of the running 129 has been said (<c>Task_MakeAnnouncement</c> +0x78, set as its line starts, cleared when the goal is taken
    /// up anew): with the character's message delivered after it, its finished test holds (<see cref="TaskFinished"/>). Hashed while set.
    /// </summary>
    public bool Announced { get; set; }

    /// <summary>
    /// The running 129 has said its arrival line (<c>Task_MakeAnnouncement</c> +0x7a, once per run: cleared when the goal is taken up anew). Hashed
    /// while set.
    /// </summary>
    public bool ArrivalSaid { get; set; }

    /// <summary>
    /// The engine and mod goal types whose start answered false for this character (<see cref="IDutyGoal.Start"/>, <see cref="IModGoal.Start"/>), each
    /// weighed at 0 until its tick (exclusive), so a goal its system will not start does not hold the character standing; null when none. An entry
    /// goes at the first think after its tick, and the list with its last entry. Hashed while set.
    /// </summary>
    public List<(TaskType Type, long Until)>? Backoffs { get; internal set; }

    /// <summary>
    /// The goal record whose act-out an engine system runs for this character (<see cref="DutyGoals"/>): the goal holds the character, so the AI
    /// keeps thinking for it (<see cref="AiSystem.Holds"/>) and a goal that scores higher takes it over. Null when none. Set and cleared by the AI's
    /// serial step; hashed while set.
    /// </summary>
    public AiGoal? Duty { get; internal set; }

    /// <summary>
    /// The start tick of the task the engine goal's start left running (<see cref="Duty"/>): that task, or a goal's task started since, is the
    /// act-out (<see cref="AiSystem.OnDuty"/>).
    /// </summary>
    public long DutyTick { get; internal set; }

    /// <summary>
    /// The think chose an engine goal (<see cref="AiBehaviour.Duty"/>): the serial step of the same tick starts it (<see cref="DutyGoals"/>) and clears
    /// it (not hashed).
    /// </summary>
    public bool DutyAsk { get; internal set; }

    /// <summary>
    /// The think chose another goal over the running <see cref="Duty"/>: the serial step of the same tick ends it and clears this (not hashed).
    /// </summary>
    public bool DutyLeave { get; internal set; }

    /// <summary>
    /// Whether goal <paramref name="type"/> is backed off at <paramref name="tick"/> (<see cref="Backoffs"/>).
    /// </summary>
    internal bool BackedOff(TaskType type, long tick)
    {
        if (Backoffs is not { } list) return false;

        foreach (var (t, until) in list)
        {
            if (t == type) return tick < until;
        }

        return false;
    }

    /// <summary>
    /// Backs goal <paramref name="type"/> off until <paramref name="until"/>, replacing an earlier entry of the type.
    /// </summary>
    internal void BackOff(TaskType type, long until)
    {
        var list = Backoffs ??= [];
        list.RemoveAll(e => e.Type == type);
        list.Add((type, until));
    }

    /// <summary>
    /// Drops the back-offs that ended by <paramref name="tick"/>, and the list once empty (the think, on its own mind).
    /// </summary>
    internal void PruneBackoff(long tick)
    {
        if (Backoffs is not { } list) return;

        list.RemoveAll(e => e.Until <= tick);
        if (list.Count == 0) Backoffs = null;
    }

    /// <summary>
    /// The detour nest of its running travel step (<c>Task_TravelToTargetTown</c> <c>+0x90</c>, <see cref="TownTravel"/>): set when the way to a nest
    /// town failed; none at the step's start. Not saved (a task is not); hashed while set.
    /// </summary>
    public CampaignTown TravelDetour { get; internal set; } = CampaignTown.None;

    /// <summary>
    /// The package call its travel step's exit asks of the serial step of the same tick (<see cref="TownTravel.Step"/>), which clears it (not
    /// hashed).
    /// </summary>
    public TravelAsk TravelAsk { get; internal set; }

    /// <summary>
    /// Where the stranger the static guard's finder drew on its latest run is (<see cref="AiSystem"/>'s <c>GuardFactor</c>, FUN_14099edd0); null:
    /// the plain guard post. Derived by the think; hashed while set.
    /// </summary>
    public Vector3? GuardVisitorAt { get; set; }

    /// <summary>
    /// The stranger a static guard stands beside: <see cref="GuardVisitorAt"/> as it was when the goal was taken up, kept while the goal stays
    /// current (the pick keeps a current goal without setting its target again, FUN_140510650); null: the plain guard post. Hashed while set.
    /// </summary>
    public Vector3? GuardVisitorHeld { get; set; }

    /// <summary>
    /// What the think asks of the <see cref="FleeSystem"/> this tick: to run the character from its threats (Self preservation's provider 35) or from
    /// the enemies it senses (a goal 35 of its lists). Set by the think on the mind's own character, taken and cleared by the serial flee step of the
    /// same tick, so it is never set between ticks (not hashed).
    /// </summary>
    public FleeAsk FleeRequest { get; set; }

    /// <summary>
    /// The fight the think chose for it (a combat goal's, <see cref="AiBehaviour.Fight"/>): the goal and the character the goal's finder (and, for
    /// the protect goals, row 13) picked. Set by the think on the mind's own character, taken and cleared by <see cref="AiSystem"/>'s serial step of
    /// the same tick, which starts the fight; never set between ticks (not hashed).
    /// </summary>
    public TaskType FightGoal { get; set; }
    /// <summary>
    /// The <c>targeting</c> of the goal <see cref="FightGoal"/> came from: the target hand 45 Bodyguard resolves its pick on (LEADER the squad
    /// leader, SQUAD_MISSION the contract's mission target). Set with <see cref="FightGoal"/> by the think, read by the serial step's re-pick of the
    /// same tick (never set between ticks; not hashed).
    /// </summary>
    public TaskTargetType FightTargeting { get; set; }
    /// <summary>
    /// The character the goal's finder picked for <see cref="FightGoal"/> (none: no fight asked).
    /// </summary>
    public CharacterId FightTarget { get; set; } = CharacterId.None;

    /// <summary>
    /// <see cref="FightTarget"/> is asked over the AI's own running fight, for a combat goal chosen in it that was not the current one: the serial
    /// step starts it though the character fights. Set and cleared with <see cref="FightTarget"/> (never set between ticks; not hashed).
    /// </summary>
    public bool FightOver { get; set; }

    /// <summary>
    /// The turret 234's finder took for Self preservation's plan [146, 234, 32] at this tick's think (<see cref="AiSystem"/>'s
    /// <c>GuardTurretPick</c>), for the serial claim of the same tick (<c>ClaimGuards</c>), which clears it; never set between ticks (not hashed).
    /// </summary>
    public GuardTurret? GuardAsk { get; set; }

    /// <summary>
    /// The turret Self preservation's 146 mans, as the serial claim granted it (no squad mate holds it); cleared when the plan leaves it. Hashed
    /// while set; not saved (a plan is not).
    /// </summary>
    public GuardTurret? Guard
    {
        get;
        set
        {
            bool changed = (field is null) != (value is null);
            field = value;
            if (changed) PostChanged?.Invoke(ColdColumn.Turret);
        }
    }

    /// <summary>
    /// Where goal 148 stood at the last rescue beat (a debugging aid for the action log; written by the rescue goals' serial look,
    /// <see cref="Carrying.RescueGoals"/>, read only by the log, so it changes nothing in the world). Not saved, not hashed.
    /// </summary>
    public BedRescueNote BedRescueNote { get; set; }

    /// <summary>
    /// The tick the last fight the serial step started for it begins (<see cref="CharacterCold.Running"/>'s <c>Tick</c> of that fight; 0: none yet):
    /// while it runs, the fight is the AI's own, a plan step of its combat goal, and the character thinks in it (<see cref="AiSystem.Holds"/>).
    /// </summary>
    public long FightFrom { get; set; }

    /// <summary>
    /// The think of a fighter chose a goal that is no fight, or an urgent goal outscored the character's own Fixing Legs treatment: the serial step
    /// of the same tick ends the fight or the treatment, and it thinks again at the next tick.
    /// Never set between ticks (not hashed).
    /// </summary>
    public bool LeaveFight { get; set; }

    /// <summary>
    /// It thinks at the next tick whatever its cadence, its goal kept (a plain "think again", Meitou's own asks: a sighting of its own or of a squad
    /// mate, a new enemy sensed while it fights (<see cref="AggroSystem"/>), an alert near it, a mate's fight start, a duty's or a mod goal's end);
    /// cleared by that think. The original's replan request sets it too (<see cref="AskReplan"/>).
    /// </summary>
    public bool Replan
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            PostChanged?.Invoke(ColdColumn.OffTurn);
        }
    }

    /// <summary>
    /// The original's replan request is pending (<c>AITaskSytem</c> <c>+0x1b0</c>, set by its vfunc 3 <c>FUN_140506cf0</c>, <b>Verified</b>): the next
    /// think runs no plan step, clears the current goal and its plan unless it commits and its commitment has not run out, and chooses with no
    /// continuity (<c>FUN_140511130</c>; docs/game/ai-tasks.md "Precedence"). Set only by <see cref="AskReplan"/>; cleared by that think. Not saved;
    /// hashed while set.
    /// </summary>
    public bool ReplanAsked { get; set; }

    /// <summary>
    /// Its last think used up a replan request (<see cref="ReplanAsked"/>): the task that ended asked for it. Written by every think and read only
    /// with the fight that think asked (<see cref="FightTarget"/>, <c>AiSystem.SendFights</c>), so it carries nothing between ticks (not hashed).
    /// </summary>
    public bool Replanned { get; set; }

    /// <summary>
    /// The original's replan request (vfunc 3: an order added or pushed to the front, a job or second-list entry added, a plan or task that ended
    /// with nothing queued, a melee alert or a hit with the fight off): the think at the next tick chooses afresh (<see cref="ReplanAsked"/>). Any
    /// phase, its own slot or a serial one.
    /// </summary>
    public void AskReplan()
    {
        Replan = true;
        ReplanAsked = true;
    }

    /// <summary>
    /// The AI task system's plan reset (<c>FUN_1405074a0</c>): the pending steps and the committed goal go, so the next think chooses again.
    /// </summary>
    public void ResetPlan()
    {
        Plan.Clear();
        CommitUntil = 0;
        Replan = true;
    }

    /// <summary>
    /// What it wants to buy (goal 118, <see cref="ShoppingList"/>); made with the mind from its record and the world seed, not saved.
    /// </summary>
    public ShoppingList Shopping { get; init; } = new();

    /// <summary>
    /// The shop it walks to for goal 118 (set when the target is picked, so the arrival knows what the shop stocks); follows from the target, so not
    /// hashed.
    /// </summary>
    public TownBuilding? ShopAt { get; set; }

    /// <summary>
    /// The shop counter in <see cref="ShopAt"/> it goes to and faces (a container's fixture id or a player's counter's site id); null in a building
    /// without one. Drawn with the target, so not hashed.
    /// </summary>
    public string? ShopCounter { get; set; }

    /// <summary>
    /// The world tick of its next unit at the shop (<c>Task_Shopping</c>, goal 119: a second after it arrived, then a second after each sale); 0: the
    /// task is not running. Not saved (the task is not).
    /// </summary>
    public long NextBuyTick { get; set; }

    /// <summary>
    /// The cage the kill and eat goals chose last (the AI memory's hand <c>+0x88</c>, <c>FUN_1408d0d90</c>, <b>Verified</b>): asked again while it
    /// still holds a captive, the finder returns it as it is. One memory for goals 135, 139, 282 and the eat goals. Not saved.
    /// </summary>
    public string? FateCage { get; set; }

    /// <summary>
    /// The investigation's look-about count in seconds (<see cref="Crime.CrimeSystem.LookAboutSeconds"/>; the task starts it at 15).
    /// </summary>
    public float LookAbout { get; set; } = Crime.CrimeSystem.FirstLookAboutSeconds;

    /// <summary>
    /// Adds the mind's state to the world's state hash.
    /// </summary>
    internal void Hash(ref StateHasher hasher)
    {
        if (PlayerSide) hasher.Add(0x506C5364);   // "PlSd"
        if (Player)
        {
            hasher.Add(0x506C6179);
            hasher.Add(OwnTick);
            hasher.Add((int)OwnRow);
        }

        hasher.Add((int)(Goal?.Task.Type ?? TaskType.None));
        hasher.Add(Plan.Count);
        foreach (var step in Plan)
        {
            hasher.Add((int)step.Type);
            hasher.Add(step.Target.Kind);
            hasher.Add(step.Target.Position);
            if (step.Target.Character is { } character) hasher.Add(character);   // a finder's character or fixture: only while set
            if (step.Target.Fixture is { } fixture) hasher.Add(Rng.StableHash(fixture));
            if (step.Target.Record is { } record) hasher.Add(Rng.StableHash(record));
            if (step.Target.Item >= 0) hasher.Add(step.Target.Item);
        }
        hasher.Add((int)Behaviour);
        hasher.Add(Version);
        hasher.Add(Post);
        hasher.Add(WanderCentre);
        hasher.Add(WanderRadius);
        hasher.Add(Walking);
        hasher.Add(FailedWalks);
        if (ArrivedAt is { } arrived)
        {
            hasher.Add(0x41727276);
            hasher.Add(arrived);
        }   // only while set
        hasher.Add(HomeUnreachable);
        hasher.Add(SeatUnreachable);
        hasher.Add(CommitUntil);
        if (TaskCommitUntil != 0) hasher.Add(TaskCommitUntil);
        if (CommitEnded) hasher.Add(0x436D4564);   // "CmEd": only between the think that ended an +0x21 commitment and the next
        if (RedrawStaySeat) hasher.Add(0x52645374);   // "RdSt": only between a staying-home commitment end and the next seat-claim pass
        hasher.Add(Target ?? new Vector3(float.NaN));
        if (WorkActive || WorkEpoch != 0)
        {
            hasher.Add(WorkEpoch);
            hasher.Add(WorkActive);
        }

        if (NodeRoll != 0) hasher.Add(NodeRoll);
        if (Resume) hasher.Add(0x52657375);
        if (PlaceAt is { } place) hasher.Add(place);
        if (BedAt is { } bed) hasher.Add(Rng.StableHash(bed));
        if (!FollowTarget.IsNone) hasher.Add(FollowTarget);
        if (!AssaultTarget.IsNone) hasher.Add(AssaultTarget);
        if (MedicScore != 0)
        {
            hasher.Add(MedicPatient);
            hasher.Add(MedicScore);
        }

        if (GuardVisitorAt is { } visitor)
        {
            hasher.Add(0x47756172);
            hasher.Add(visitor);
        }

        if (GuardVisitorHeld is { } held)
        {
            hasher.Add(0x47486c64);
            hasher.Add(held);
        }

        if (FightFrom != 0) hasher.Add(FightFrom);
        if (Guard is { } guard)
        {
            hasher.Add(0x47726454);   // "GrdT": only while Self preservation holds a turret
            hasher.Add(guard.Site);
            hasher.Add(Rng.StableHash(guard.Key));
        }

        if (!TravelDetour.IsNone)
        {
            hasher.Add(0x54726176);   // "Trav": only while a travel step walks to a detour nest
            hasher.Add(TravelDetour.Nest);
        }

        if (Announced) hasher.Add(0x416E6E63);   // "Annc": only while the running 129 has said its line
        if (ArrivalSaid) hasher.Add(0x41727253);   // "ArrS": only while the running 129 has said its arrival line
        if (Duty is { } duty)
        {
            hasher.Add(0x44757479);   // "Duty": only while an engine goal holds the character
            hasher.Add((int)duty.Task.Type);
            hasher.Add((int)duty.Task.Target);
            hasher.Add(DutyTick);
        }

        if (Backoffs is { } backoff)
        {
            hasher.Add(0x4D6F6452);   // "ModR": only while a refused engine or mod goal is backed off
            foreach (var (t, until) in backoff)
            {
                hasher.Add((int)t);
                hasher.Add(until);
            }
        }

        if (Replan) hasher.Add(0x5265706C);
        if (ReplanAsked) hasher.Add(0x52706C41);   // "RplA": only while the original's replan request waits for the think
        if (LookAbout != Crime.CrimeSystem.FirstLookAboutSeconds) hasher.Add(LookAbout);
        if (NextBuyTick != 0) hasher.Add(NextBuyTick);
        if (FateCage is { } fateCage) hasher.Add(Rng.StableHash(fateCage));
        Shopping.Hash(ref hasher);
    }
}

/// <summary>
/// A turret Self preservation's 234 took (<see cref="AiMind.Guard"/>): a town's (its site and building) or a placed one (site -1, no town
/// building), with its key (a town building's key, a placed building's id) and its post.
/// </summary>
public sealed record GuardTurret(int Site, string Key, TurretPost Post, TownBuilding? Building)
{
    /// <summary>
    /// Where the turret building stands.
    /// </summary>
    public Vector3 Position => Building?.Position ?? Post.Position;
}
