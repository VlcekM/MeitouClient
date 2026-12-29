using Meitou.Content;
using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Ai;

/// <summary>
/// The task repertoires a character plans with (<c>FUN_14060e840</c>, <b>Verified</b>, docs/game/ai-tasks.md "Planner"): the AI's mode flags are
/// tested in the order 4 imprisoned, 0x40 crippled, 0x10 chained, 1 human, 2 platoon, else 0x20 animal. Each <see cref="TaskDataRow.Category"/> is
/// the set of repertoires that register the row.
/// </summary>
public static class Repertoire
{
    /// <summary>
    /// The repertoire flags: human, platoon, imprisoned, chained, animal and crippled.
    /// </summary>
    public const int Human = 1, Platoon = 2, Imprisoned = 4, Chained = 0x10, Animal = 0x20, Crippled = 0x40;

    /// <summary>
    /// The mode flag a cage sets on entry (<c>FUN_140330600</c>): <see cref="Chained"/> when the cage's functionality restrains movement (pole,
    /// peeler), else <see cref="Imprisoned"/>; 0 outside a cage.
    /// </summary>
    public static int Confinement(World world, CharacterCold cold) =>
        cold is { IsImprisoned: true, InWhat: { } cage } ? world.Fixtures.Find(cage) is { Restrains: true } ? Chained : Imprisoned : 0;

    /// <summary>
    /// The repertoire of a character, the first of: caged (<see cref="Imprisoned"/>), prone (<see cref="Crippled"/>: the posture setter
    /// <c>FUN_1405c7e20</c> sets the bit for posture 1 staying low and 2 crippled and clears it for the others, <b>Verified</b>;
    /// <see cref="Bodies.MedicalState.StayingLow"/>, <see cref="Bodies.MedicalState.Crawling"/>), restrained (<see cref="Chained"/>), a human
    /// (<see cref="Human"/>), else <see cref="Animal"/>. The platoon repertoire is not modelled.
    /// </summary>
    public static int Of(World world, CharacterCold cold)
    {
        int confined = Confinement(world, cold);
        if (confined == Imprisoned) return Imprisoned;
        if (cold.Medical is { Crawling: true } or { StayingLow: true }) return Crippled;
        if (confined == Chained) return Chained;
        return SquadRegistry.IsAnimal(cold) ? Animal : Human;
    }

    /// <summary>
    /// Whether the character can plan its way out of a bed (<b>Verified</b>, docs/game/ai-tasks.md "Animals in beds"): a character missing a leg
    /// stays in it (#3692) unless its player ordered it to do something (<see cref="Ordered"/>, #4313: alone in the squad it was stuck for
    /// good). Otherwise the human (1) and crippled (0x40) repertoires can leave via rows 116, 208 and 257; with
    /// <see cref="World.AnimalBedFix"/> an animal can leave when in trouble (<see cref="AnimalInTrouble"/>), and a player's also on an order or once
    /// its wounds have healed (#3724, <see cref="MayGetUp"/>); until then its jobs leave it in the bed it was laid in (#3844).
    /// </summary>
    public static bool CanLeaveBed(World world, CharacterCold cold)
    {
        if (cold.Medical is { MissingLeg: true } && !Ordered(cold)) return false;

        int repertoire = Of(world, cold);
        if ((repertoire & (Human | Crippled)) != 0) return true;

        return repertoire == Animal && world.AnimalBedFix && (MayGetUp(world, cold) || AnimalInTrouble(world, cold));
    }

    /// <summary>
    /// Whether a player's character has an order in its queue that is not to lie in the bed it lies in; one just starting counts too, which
    /// <see cref="PlayerOrders.Holds"/> does not count until its task runs. A pure read.
    /// </summary>
    static bool Ordered(CharacterCold cold) =>
        DecisionSystem.Decides(cold) && cold.OrderQueue.Front is { } order && !(order.Row == TaskType.UseBed && order.Site == cold.InWhat);

    /// <summary>
    /// With <see cref="World.AnimalBedFix"/>: whether a player's animal gets out of a bed for what it is told to do: it has an order
    /// (<see cref="Ordered"/>), or nothing keeps it there: it is no longer <see cref="Wounded"/> and no bed rest filter keeps it
    /// (<see cref="Locks.IBedRestFilter"/>, a mod's own reason such as tiredness). A pure read.
    /// </summary>
    static bool MayGetUp(World world, CharacterCold cold)
    {
        if (!DecisionSystem.Decides(cold)) return false;
        if (Ordered(cold)) return true;

        return !world.BedRestFilters.Keeps(world, cold, Wounded(world, cold));
    }

    /// <summary>
    /// Whether a part the body can heal in its bed is at <see cref="RowStates.RestedPast"/> of its maximum or less. <b>Engine choice</b>: the share
    /// of the part's own maximum, since <see cref="Bodies.MedicalState.RestedLevel(Meitou.Data.Gameplay.Bodies.RaceData, float)"/> stores the raw
    /// health, by which a large animal's part of 300 reads as rested at 100. A crushed limb never heals, a part without a maximum has nothing to
    /// heal, and a robotic part is repaired by a working repair bed alone: counted (as <see cref="Bodies.MedicalState.WorstPart"/> does), they would
    /// keep the animal in the bed for good.
    /// </summary>
    static bool Wounded(World world, CharacterCold cold)
    {
        if (cold is not { Medical: { } medical, Race: { } race }) return false;

        bool repairs = InWorkingRepairBed(world, cold);
        foreach (var p in medical.Parts)
        {
            bool heals = (repairs || !p.IsRobotic(race)) && p.Limb != Bodies.LimbState.Crushed && p.MaxHp > 0;
            if (heals && p.Flesh - p.Stun <= p.MaxHp * RowStates.RestedPast) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether the character lies in a repair bed that repairs: one without power or in ruins does nothing for its sleeper.
    /// </summary>
    static bool InWorkingRepairBed(World world, CharacterCold cold) =>
        cold is { InSomething: Locks.HeldState.Bed, InWhat: { } id } && world.Fixtures.Find(id) is { } bed
        && world.SystemOf<Bodies.BodySystem>()?.BedEffect(world, bed) is (Bodies.BedKind.RepairBed, > 0);

    /// <summary>
    /// A character lying in a bed (awake or not) that cannot plan its way out of it: an animal (without <see cref="World.AnimalBedFix"/>, or out of
    /// danger and an NPC's or a wounded one with no order) or a character with a missing leg and no order (#3692). It starts no task but the rows
    /// that need no leaving the bed (<see cref="TaskType.Idle"/> and <see cref="TaskType.Aoeu"/> Waking up), fights nobody and goes nowhere until
    /// someone lifts it out.
    /// </summary>
    public static bool StuckInBed(World world, CharacterCold cold) => cold.InSomething == Locks.HeldState.Bed && !CanLeaveBed(world, cold);

    /// <summary>
    /// The repertoire whose rows the planner offers as the providers of <paramref name="state"/>: <paramref name="repertoire"/>, except for the
    /// not-in-bed state while lying in a bed: stripped to 0 when <see cref="CanLeaveBed"/> is false (such as a legless character), and widened with
    /// <see cref="Human"/> for an animal allowed to leave (<see cref="World.AnimalBedFix"/>), which adds only the get-out-of-bed rows 116, 208 and
    /// 257.
    /// </summary>
    public static int ProvidersOf(World world, CharacterCold cold, int repertoire, TaskCondition state)
    {
        if (state == new TaskCondition(StateType.IsInBed, false) && cold.InSomething == Locks.HeldState.Bed)
        {
            if (!CanLeaveBed(world, cold)) return 0;
            if (repertoire == Animal) return repertoire | Human;
        }

        return repertoire;
    }

    /// <summary>
    /// With <see cref="World.AnimalBedFix"/> (Fixes settings, Meitou): the animal's danger score is above 0 (<see cref="AiSystem.SleepDanger"/>, the
    /// score that gets a person out of bed through goal 208: attacked, an enemy sensed, an alarm of its town near, a stranger in its home). A
    /// player's animal only once a fight is on it (<b>engine choice</b>): an enemy it merely senses would send a wounded one off to its jobs.
    /// </summary>
    static bool AnimalInTrouble(World world, CharacterCold cold)
    {
        if (!world.AnimalBedFix || !world.Characters.TryResolveNext(cold.Id, out int slot)) return false;
        if (DecisionSystem.Decides(cold)) return world.SystemOf<Aggro.AggroSystem>()?.SensesOf(slot) is { Threats.Count: > 0 };

        return cold.Ai is { } mind && AiSystem.BoardOf(mind, mind.Squad) is { } board && world.SystemOf<AiSystem>() is { } ai
            && ai.SleepDanger(world, board, slot, cold) > 0;
    }
}

/// <summary>
/// Which source of the original's chooser (<c>AITaskSytem::chooseGoal</c> <c>FUN_140510ef0</c>, docs/game/ai-tasks.md "Precedence") a task start
/// stands in for.
/// </summary>
public enum TaskSource : byte
{
    /// <summary>
    /// A player's order (the order queue).
    /// </summary>
    Order,
    /// <summary>
    /// A goal: Self preservation's or Hold's fight, a package goal's.
    /// </summary>
    Goal,
    /// <summary>
    /// A job of the character's list (<see cref="RunningTask.Job"/> its index), or a job pass.
    /// </summary>
    Job,
    /// <summary>
    /// An engine answer to an attack (<see cref="RetaliationSystem"/>).
    /// </summary>
    Reaction,
    /// <summary>
    /// An NPC's engine start (healing, leader rescue, looting, a kidnapper's or a guard's lift).
    /// </summary>
    Npc,
}

/// <summary>
/// The result of <see cref="TaskStart.Start"/>.
/// </summary>
public enum StartResult : byte
{
    /// <summary>
    /// The task was started.
    /// </summary>
    Started,
    /// <summary>
    /// The character's <see cref="Repertoire"/> does not register the row; nothing changed.
    /// </summary>
    NotEligible,
    /// <summary>
    /// An engine walk into a building shut to the walker (<see cref="DestinationAccess.WalkRefused"/>): its plan fails; the walk counts as one that
    /// ended short.
    /// </summary>
    Inaccessible,
    /// <summary>
    /// The character's order holds it (an NPC's, <see cref="DecisionSystem.Ordered"/>): a goal's or reaction's start that is no step of the order is
    /// refused, as the original's order step comes before every goal (docs/game/ai-tasks.md "Precedence"); nothing changed.
    /// </summary>
    Ordered,
}

/// <summary>
/// Why a task ends (<see cref="ITaskHandler.End"/>).
/// </summary>
public enum TaskEnd : byte
{
    /// <summary>
    /// Another task starts: the act-out lets go of what it holds; the new start sets the movement and the task.
    /// </summary>
    Replaced,
    /// <summary>
    /// The Stop order: the act-out lets go and the character stands, idle.
    /// </summary>
    Stopped,
    /// <summary>
    /// The act-out ended by itself (its work is done, or it cannot go on): it lets go, and the character goes back to the task its provenance names
    /// (<see cref="RunningTask.Resume"/>; one the decision step decides stands idle; engine; the end also asks the decision step to decide again,
    /// <see cref="DecisionSystem.Request(CharacterCold)"/>).
    /// </summary>
    Done,
}

/// <summary>
/// A task start (<see cref="TaskStart.Start"/>): the act-out <see cref="Task"/>, the original's <see cref="Row"/> it runs (the row the repertoire is
/// tested on) and its <see cref="Source"/>, with the job index, target character, site and point the act-out reads, and the task it goes back to when
/// it ends by itself (<see cref="Resume"/>; engine: the characters the decision step does not decide).
/// </summary>
public readonly record struct TaskRequest(CharacterTask Task, TaskType Row, TaskSource Source)
{
    /// <summary>
    /// The index in the character's job list of the job it runs (-1: none).
    /// </summary>
    public int Job { get; init; } = -1;
    /// <summary>
    /// The target character the act-out reads (none: no target).
    /// </summary>
    public CharacterId Target { get; init; } = CharacterId.None;
    /// <summary>
    /// The site (a fixture or building id) the act-out reads; null: none.
    /// </summary>
    public string? Site { get; init; }
    /// <summary>
    /// The point the act-out reads.
    /// </summary>
    public System.Numerics.Vector3 Point { get; init; }
    /// <summary>
    /// The task the character goes back to when the act-out ends by itself (engine: for the characters the decision step does not decide).
    /// </summary>
    public CharacterTask Resume { get; init; }

    /// <summary>
    /// An implicit job (a squad AI option, <see cref="SquadAi"/>: 242, 153, 275) rather than a job of the list (<see cref="TaskSource.Job"/> with
    /// <see cref="Job"/> -1).
    /// </summary>
    public bool Implicit { get; init; }

    /// <summary>
    /// The act-out's own parameters the fields above do not hold (a shackle job, a ground item, a warden's round); its handler reads them.
    /// </summary>
    public object? Detail { get; init; }

    /// <summary>
    /// An engine walk's goal (X/Z): a <see cref="CharacterTask.GoTo"/> goes there as given (<see cref="MovementSystem.GoTo"/>); without one it goes
    /// onto the floor at <see cref="Point"/>.
    /// </summary>
    public System.Numerics.Vector2? Goal { get; init; }

    /// <summary>
    /// The speed mode of a walk (null: the mode a move start leaves the mover in, <see cref="MoveStart.Start"/>).
    /// </summary>
    public byte? Mode { get; init; }

    /// <summary>
    /// The engine sets the task itself, with no plan (the stagger's 147, <see cref="Player.OrderEntry.Forced"/>): the repertoire is not tested.
    /// </summary>
    internal bool Forced { get; init; }
}

/// <summary>
/// The provenance of a character's task (<see cref="CharacterCold.Running"/>), recorded by <see cref="TaskStart.Start"/>: the act-out it started
/// (<see cref="Task"/>), the row, the source, the job index (or <see cref="Implicit"/>), the target or site, the tick and the task it goes back to
/// when it ends by itself (<see cref="Resume"/>). It speaks for the task only while <see cref="Task"/> is the character's task (<see cref="Runs"/>);
/// a follow row's (31, 45, 289) is kept through the fight that is a step of it (<see cref="TaskStart.Start"/>). Not saved (tasks are not); hashed
/// only as the markers it replaced were.
/// </summary>
public sealed record RunningTask(CharacterTask Task, TaskType Row, TaskSource Source, int Job, CharacterId Target, string? Site, long Tick)
{
    /// <summary>
    /// The task the act-out goes back to when it ends by itself (engine): the AI's and the engine's characters only; one the decision step decides
    /// stands idle and is decided again.
    /// </summary>
    public CharacterTask Resume { get; init; }

    /// <summary>
    /// Started by an implicit job of the squad AI options (<see cref="TaskRequest.Implicit"/>).
    /// </summary>
    public bool Implicit { get; init; }

    /// <summary>
    /// Whether this is the provenance of <paramref name="task"/>, the character's task now (a step of the same act-out counts,
    /// <see cref="TaskStart.ActOut"/>).
    /// </summary>
    public bool Runs(CharacterTask task) => TaskStart.ActOut(Task) == TaskStart.ActOut(task);
}

/// <summary>
/// The act-out of one <see cref="CharacterTask"/>, registered by its owning system (<see cref="ITaskOwner"/>, <see cref="World.Tasks"/>). Serial
/// phases only.
/// </summary>
public interface ITaskHandler
{
    /// <summary>
    /// Starts the act-out: the start is eligible, the fight and the task before it have ended and the provenance is recorded.
    /// </summary>
    void Start(World world, int slot, in TaskRequest request);

    /// <summary>
    /// Ends the act-out <paramref name="task"/> of the character.
    /// </summary>
    void End(World world, int slot, CharacterTask task, TaskEnd reason);

    /// <summary>
    /// Whether the act-out has nothing left to do (the original's "plan finished" replan trigger): by default, once its system has taken the
    /// character off it.
    /// </summary>
    bool Done(World world, int slot, CharacterTask task) => world.Characters.Next[slot].Task != (byte)task;
}

/// <summary>
/// A system that owns act-outs registers their handlers when the world is made.
/// </summary>
public interface ITaskOwner
{
    /// <summary>
    /// Registers its act-out handlers with <paramref name="tasks"/>.
    /// </summary>
    void RegisterTasks(TaskHandlers tasks);
}

/// <summary>
/// The act-out handlers by <see cref="CharacterTask"/> (<see cref="World.Tasks"/>): a list each owning system fills in its
/// <see cref="ITaskOwner.RegisterTasks"/>, and only there (a later system's handler replaces an earlier one's). A task with no handler is started
/// by setting it. A row may have a handler of its own, which takes the row's starts and ends from the task's handler: the lock, door, cage, item
/// and bed rows a walk acts out (<see cref="CharacterTask.GoTo"/>) are their systems', not the movement's.
/// </summary>
public sealed class TaskHandlers
{
    /// <summary>
    /// The handler of each task, by task number.
    /// </summary>
    readonly ITaskHandler?[] _handlers = new ITaskHandler?[256];
    /// <summary>
    /// The handlers of rows that have one of their own.
    /// </summary>
    readonly Dictionary<TaskType, ITaskHandler> _rows = [];
    /// <summary>
    /// The handlers of rows whose starts on a site (a fixture or building id) have one of their own.
    /// </summary>
    readonly Dictionary<TaskType, ITaskHandler> _siteRows = [];

    /// <summary>
    /// The mod whose system registers now (<see cref="RegisterMod"/>; null for an engine system's, or outside registration).
    /// </summary>
    string? _mod;

    /// <summary>
    /// The task numbers the mods claimed (job and goal types) and the mod of each, while a mod registers.
    /// </summary>
    IReadOnlyDictionary<TaskType, string>? _claimed;

    /// <summary>
    /// The faults of the world's mod systems and the registering system's index, while a mod registers: its handlers are guarded
    /// (<see cref="ModTaskHandler"/>).
    /// </summary>
    (ModSystemFaults Faults, int System)? _guard;

    /// <summary>
    /// The mod that registered each row handler from 1000 up (null until a mod does).
    /// </summary>
    Dictionary<TaskType, string>? _rowOwners;

    /// <summary>
    /// The undo of the registering mod's registrations, replayed in reverse when its <see cref="ITaskOwner.RegisterTasks"/> throws.
    /// </summary>
    List<Action>? _undo;

    /// <summary>
    /// The engine's and other mods' handlers the registering mod's take the place of (<see cref="TellTakenOver"/>).
    /// </summary>
    List<string>? _takenOver;

    /// <summary>
    /// Whether a system's <see cref="ITaskOwner.RegisterTasks"/> runs now: registering is allowed only then.
    /// </summary>
    bool _open;

    /// <summary>
    /// Registers the handler of <paramref name="task"/>. Only inside <see cref="ITaskOwner.RegisterTasks"/>, as the registrations below.
    /// </summary>
    public void Register(CharacterTask task, ITaskHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        CheckOpen();
        handler = Guarded(handler);
        if (_undo is not null)
        {
            var before = _handlers[(byte)task];
            _undo.Add(() => _handlers[(byte)task] = before);
            TellTakenOver($"task {task}", before);
        }

        _handlers[(byte)task] = handler;
    }

    /// <summary>
    /// Registers the handler of the starts of <paramref name="row"/>, whatever their act-out. A mod's system may not register a row from 1000 up that
    /// another mod claimed (a job or goal type) or registered first: one mod owns a row (docs/modding.md "Task handlers").
    /// </summary>
    public void Register(TaskType row, ITaskHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        CheckOpen();
        handler = Guarded(handler);
        if (_mod is not null) Own(row, _rows);

        _rows[row] = handler;
    }

    /// <summary>
    /// Registers the handler of the starts of <paramref name="row"/> on a site, whatever their act-out; its other starts keep the row's or the
    /// task's handler. A mod's rows from 1000 up are owned as by <see cref="Register(TaskType, ITaskHandler)"/>.
    /// </summary>
    public void RegisterOnSite(TaskType row, ITaskHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        CheckOpen();
        handler = Guarded(handler);
        if (_mod is not null) Own(row, _siteRows);

        _siteRows[row] = handler;
    }

    /// <summary>
    /// An engine system's <see cref="ITaskOwner.RegisterTasks"/>, its handlers as they are.
    /// </summary>
    internal void RegisterEngine(ITaskOwner owner)
    {
        _open = true;
        try
        {
            owner.RegisterTasks(this);
        }
        finally
        {
            _open = false;
        }
    }

    /// <summary>
    /// A mod system's <see cref="ITaskOwner.RegisterTasks"/>, with its rows from 1000 up checked against <paramref name="claimed"/> and the rows
    /// other mods registered, and its handlers guarded (<see cref="ModTaskHandler"/>: a throw stops system <paramref name="system"/>). A throw of the
    /// registration (a refused row among them) undoes that system's registrations and is logged, the world is made without them, and the system is
    /// stopped as for a throw of one of its phases, with the player's notice (<see cref="ModSystemFaults.Fault"/>).
    /// </summary>
    internal void RegisterMod(ITaskOwner owner, string mod, IReadOnlyDictionary<TaskType, string>? claimed, ModSystemFaults faults, int system)
    {
        (_mod, _claimed, _undo, _guard, _open) = (mod, claimed, [], (faults, system), true);
        try
        {
            owner.RegisterTasks(this);
            if (_takenOver is { } taken) Console.Error.WriteLine($"mod       {mod}: its task handlers take over {string.Join(", ", taken)}");
        }
        catch (Exception e)
        {
            for (int i = _undo.Count - 1; i >= 0; i--) _undo[i]();
            Console.Error.WriteLine($"mod       {mod}: task handlers not registered for this world: {e}");
            faults.Fault(system, "task registration", e);
        }
        finally
        {
            (_mod, _claimed, _undo, _guard, _open, _takenOver) = (null, null, null, null, false, null);
        }
    }

    /// <summary>
    /// Throws outside <see cref="ITaskOwner.RegisterTasks"/>: a handler registered later would not be guarded or owned.
    /// </summary>
    void CheckOpen()
    {
        if (!_open) throw new InvalidOperationException("Task handlers are registered only in ITaskOwner.RegisterTasks.");
    }

    /// <summary>
    /// <paramref name="handler"/> as registered: guarded while a mod's system registers (<see cref="RegisterMod"/>), else as it is.
    /// </summary>
    ITaskHandler Guarded(ITaskHandler handler) => _guard is { } guard ? new ModTaskHandler(handler, guard.Faults, guard.System) : handler;

    /// <summary>
    /// Notes that the registering mod's handler takes the place of <paramref name="before"/> for <paramref name="what"/>, the engine's or another
    /// mod's (null: nobody's); logged once the mod's registration went through.
    /// </summary>
    void TellTakenOver(string what, ITaskHandler? before)
    {
        if (before is null) return;

        string whose = before is ModTaskHandler { Owner: { } owner } ? owner == _mod ? "" : $"mod '{owner}'" : "the game";
        if (whose.Length > 0) (_takenOver ??= []).Add($"{what} from {whose}");
    }

    /// <summary>
    /// The registering mod takes <paramref name="row"/> in <paramref name="table"/>: a row from 1000 up another mod claimed or registered is refused
    /// (a throw); the change is noted for the undo.
    /// </summary>
    void Own(TaskType row, Dictionary<TaskType, ITaskHandler> table)
    {
        string mod = _mod!;
        if ((int)row >= SimulationExtensions.FirstModCode)
        {
            if (_claimed?.TryGetValue(row, out var claimant) == true && claimant != mod)
                throw new InvalidOperationException($"Task row {(int)row} is claimed by mod '{claimant}'.");
            if (_rowOwners?.TryGetValue(row, out var owner) == true && owner != mod)
                throw new InvalidOperationException($"Task row {(int)row} has a handler of mod '{owner}'.");

            var owners = _rowOwners ??= [];
            bool owned = owners.ContainsKey(row);
            owners[row] = mod;
            if (!owned) _undo!.Add(() => owners.Remove(row));
        }

        bool had = table.TryGetValue(row, out var before);
        if ((int)row < SimulationExtensions.FirstModCode) TellTakenOver($"task row {row}", before);
        _undo!.Add(() =>
        {
            if (had) table[row] = before!;
            else table.Remove(row);
        });
    }

    /// <summary>
    /// The handler of <paramref name="task"/>; null: none (the start just sets the task).
    /// </summary>
    public ITaskHandler? Of(CharacterTask task) => _handlers[(byte)task];

    /// <summary>
    /// The handler of a start of <paramref name="row"/> acting out <paramref name="task"/>, on <paramref name="site"/> (null: none): the row's own on
    /// a site, else the row's own, else the task's.
    /// </summary>
    public ITaskHandler? Of(CharacterTask task, TaskType row, string? site = null)
    {
        if (site is not null && _siteRows.TryGetValue(row, out var onSite)) return onSite;

        return _rows.TryGetValue(row, out var own) ? own : _handlers[(byte)task];
    }

    /// <summary>
    /// The handler of the character's task <paramref name="task"/>: the one of its running row when its provenance runs it
    /// (<see cref="RunningTask.Runs"/>), else the task's.
    /// </summary>
    public ITaskHandler? Of(CharacterCold cold, CharacterTask task) =>
        cold.Running is { } run && run.Runs(task) ? Of(task, run.Row, run.Site) : Of(task);
}

/// <summary>
/// The one task start and end path (docs/simulation.md "Task eligibility", "Task starts").
/// </summary>
public static class TaskStart
{
    /// <summary>
    /// Whether the character's <see cref="Repertoire"/> registers the row (<c>Category &amp; repertoire != 0</c>). A type with no TaskData row (the
    /// 37 named-only types) has no registration to test and is allowed. Every start has a row: Meitou's <see cref="CharacterTask"/> is the act-out,
    /// the row the <see cref="TaskType"/> (a pick-up is 225 for the order, 148 for the rescue job).
    /// </summary>
    public static bool Eligible(World world, CharacterCold cold, TaskType row) =>
        (TaskDataTable.Of(row) is not { } data || (data.Category & Repertoire.Of(world, cold)) != 0)
        && (row is TaskType.Idle or TaskType.Aoeu || !Repertoire.StuckInBed(world, cold));

    /// <summary>
    /// Starts a task (serial phases only): the row must be <see cref="Eligible"/> (unless <see cref="TaskRequest.Forced"/>); then a fight ends (a new task drops the fight task,
    /// docs/game/combat.md "Fight lifecycle and orders"), the task before ends through its handler, the provenance is recorded
    /// (<see cref="CharacterCold.Running"/>) and the act-out starts. A fight the character did not take up by an order or a job, while it runs a
    /// follow row (31, 45, 289), is a step of that row (31 and 45 need state 16, which 13 "Attacking attackers of" gives; docs/game/ai-tasks.md
    /// "Precedence"): the row's provenance is kept, so the follow is taken up again after it. An NPC its order holds
    /// (<see cref="DecisionSystem.Ordered"/>) takes no goal's or reaction's start but such a step (<see cref="StartResult.Ordered"/>).
    /// </summary>
    public static StartResult Start(World world, int slot, in TaskRequest request)
    {
        var table = world.Characters;
        if (table.Phase == TablePhase.Parallel) throw new InvalidOperationException("tasks start in the serial phases only");
        var cold = table.Cold(slot)!;
        if (!request.Forced && !Eligible(world, cold, request.Row)) return StartResult.NotEligible;
        var current = (CharacterTask)table.Next[slot].Task;
        var handler = world.Tasks.Of(request.Task, request.Row, request.Site);
        bool step = cold.Running is { } kept && Step(cold, kept, current, request);
        if (!step && Yields(cold, request.Source)) return StartResult.Ordered;

        PlayerOrders.Replacing(world, slot, request, step);
        // CharBody::setCurrentAction (FUN_1405c6ec0:48-50): any task other than MoveCusOrdered (29) leaves the character's speed group.
        if (request.Row != TaskType.MoveCusOrdered && !(request.Task == CharacterTask.Attack && GroupSpeeds.KeepsCombatPace(world, cold)))
            cold.SpeedGroup = -1;
        if (request.Task != CharacterTask.Attack) world.Tasks.Of(CharacterTask.Attack)?.End(world, slot, CharacterTask.Attack, TaskEnd.Replaced);
        if (current != CharacterTask.Attack && world.Tasks.Of(cold, current) is { } before
            && (current != request.Task || before != handler))
            before.End(world, slot, current, TaskEnd.Replaced);

        cold.Running = step && cold.Running is { } running
            ? running with { Task = request.Task, Tick = world.Tick }
            : new RunningTask(request.Task, request.Row, request.Source, request.Job, request.Target, request.Site, world.Tick)
            {
                Resume = request.Resume,
                Implicit = request.Implicit
            };
        if (handler is not null) handler.Start(world, slot, request);
        else
        {
            table.SetTask(slot, request.Task);
            table.Next[slot].TaskTime = 0;
        }

        Stamp(table, slot);
        return StartResult.Started;
    }

    /// <summary>
    /// Starts an engine walk to <paramref name="goal"/> at <paramref name="mode"/> as row <paramref name="row"/> (<see cref="Start"/> of a
    /// <see cref="CharacterTask.GoTo"/> with <see cref="TaskRequest.Goal"/>). A goal's or reaction's walk that yields to an order is refused before
    /// the destination is tested (<see cref="Yields"/>).
    /// </summary>
    public static StartResult Walk(World world, int slot, System.Numerics.Vector2 goal, byte mode, TaskType row, TaskSource source)
    {
        var point = new System.Numerics.Vector3(goal.X, float.NaN, goal.Y);
        if (Yields(world.Characters.Cold(slot)!, source)) return StartResult.Ordered;   // before a refusal would stand the order's walk
        if (DestinationAccess.WalkRefused(world, slot, row, point)) return Refuse(world, slot);

        return Start(world, slot, new TaskRequest(CharacterTask.GoTo, row, source) { Goal = goal, Mode = mode });
    }

    /// <summary>
    /// Starts an engine walk onto the floor at <paramref name="at"/> (<see cref="MovementSystem.GoToFloor"/>), as
    /// <see cref="Walk(World, int, System.Numerics.Vector2, byte, TaskType, TaskSource)"/>.
    /// </summary>
    public static StartResult Walk(World world, int slot, System.Numerics.Vector3 at, byte mode, TaskType row, TaskSource source)
    {
        if (Yields(world.Characters.Cold(slot)!, source)) return StartResult.Ordered;   // before a refusal would stand the order's walk
        if (DestinationAccess.WalkRefused(world, slot, row, at)) return Refuse(world, slot);

        return Start(world, slot, new TaskRequest(CharacterTask.GoTo, row, source) { Point = at, Mode = mode });
    }

    /// <summary>
    /// Whether a start from <paramref name="source"/> yields to the character's order (<see cref="StartResult.Ordered"/>): a goal's or a
    /// reaction's, while an NPC's order holds it (<see cref="DecisionSystem.Ordered"/>). A step of a follow row is decided by the caller.
    /// </summary>
    static bool Yields(CharacterCold cold, TaskSource source) => source is TaskSource.Goal or TaskSource.Reaction && DecisionSystem.Ordered(cold);

    /// <summary>
    /// An engine walk refused by its destination's doors (docs/game/locks.md "Locked doors on the way"): it counts as a walk that ended short, as one
    /// stopped at a locked door; a walk under way stops, its provenance kept.
    /// </summary>
    static StartResult Refuse(World world, int slot)
    {
        var table = world.Characters;
        if (table.Next[slot].Task == (byte)CharacterTask.GoTo) Stand(table, slot);
        table.Cold(slot)!.WalkEnd = WalkEnd.Failed;
        return StartResult.Inaccessible;
    }

    /// <summary>
    /// Starts an engine standing task (<see cref="CharacterTask.Idle"/>, <see cref="CharacterTask.Wander"/>, or a <see cref="CharacterTask.Follow"/>
    /// of the squad's leader) as row <paramref name="row"/>: the character stops and takes it up (the movement's handler). One the repertoire does
    /// not register gives way to 14 Idleness, which every repertoire registers (a crippled character does not wander, 24).
    /// </summary>
    public static StartResult Become(World world, int slot, CharacterTask task, TaskType row, TaskSource source) =>
        Start(world, slot, new TaskRequest(task, row, source)) is var started && started == StartResult.NotEligible && task != CharacterTask.Idle
            ? Start(world, slot, new TaskRequest(CharacterTask.Idle, TaskType.Idle, source)) : started;

    /// <summary>
    /// A start in a parallel phase, on the caller's own slot (the AI's think): it records the provenance and starts the walk to
    /// <see cref="TaskRequest.Goal"/>, or stops the character on the standing task (its <see cref="CharacterHot.TaskTime"/> restarted); nothing
    /// outside the slot is touched, so no fight or task before it is ended (the AI acts out nothing for a fighting character, and its walks and
    /// standing tasks hold nothing) and no handler runs. The row's repertoire is not tested: the AI's planner chose the row
    /// (<see cref="Ai.AiSystem"/>). Nothing for an NPC its order holds (<see cref="DecisionSystem.Ordered"/>).
    /// </summary>
    public static void StartOwn(World world, int slot, in TaskRequest request)
    {
        var table = world.Characters;
        var cold = table.Cold(slot)!;
        if (DecisionSystem.Ordered(cold)) return;   // the order's task is not the AI's to replace

        cold.Running = new RunningTask(request.Task, request.Row, request.Source, request.Job, request.Target, request.Site, world.Tick)
        {
            Resume = request.Resume,
            Implicit = request.Implicit
        };
        if (request.Goal is { } goal) MovementSystem.GoTo(table, slot, goal, request.Mode ?? MoveStart.Start(cold));
        else
        {
            MovementSystem.Stop(table, slot);
            table.SetTask(slot, request.Task);
            table.Next[slot].TaskTime = 0;
        }

        Stamp(table, slot);
    }

    /// <summary>
    /// The act-out's own system moves its character on (any phase, its own slot): to another task of the act-out, or back to a standing task once its
    /// work is over, keeping the provenance (which then no longer runs the task). Only <see cref="CharacterHot.Task"/> is written.
    /// </summary>
    public static void Step(CharacterTable table, int slot, CharacterTask task)
    {
        table.SetTask(slot, task);
        Stamp(table, slot);
    }

    /// <summary>
    /// The character stops and stands idle, keeping its provenance (any phase, its own slot; <see cref="MovementSystem.Stop"/>): a walk the act-out's
    /// system ends at its goal or gives up, a knock-out. No handler runs: the act-out's own system lets go of what it holds.
    /// </summary>
    public static void Stand(CharacterTable table, int slot)
    {
        MovementSystem.Stop(table, slot);
        Stamp(table, slot);
    }

    /// <summary>
    /// Whether the character walks for its AI (a goal's act-out, <see cref="TaskSource.Goal"/>): a walk another system may stop with
    /// <see cref="Stand"/>, the AI walking on once it decides again (the stop counts as neither arrival nor failure).
    /// </summary>
    public static bool OnAiWalk(CharacterTable table, int slot) =>
        table.Next[slot].Task == (byte)CharacterTask.GoTo && table.Cold(slot)!.Running is { Source: TaskSource.Goal };

    /// <summary>
    /// The act-out's own system walks its character on (any phase, its own slot; <see cref="MovementSystem.GoTo"/>), keeping the provenance: a walk
    /// to the act-out's next spot.
    /// </summary>
    public static void StepTo(CharacterTable table, int slot, System.Numerics.Vector2 goal, byte mode)
    {
        MovementSystem.GoTo(table, slot, goal, mode);
        Stamp(table, slot);
    }

    /// <summary>
    /// <see cref="StepTo(CharacterTable, int, System.Numerics.Vector2, byte)"/> to a point with its height, whose floor the walk keeps
    /// (<see cref="MovementSystem.GoToAt"/>): a walk to another character.
    /// </summary>
    public static void StepTo(CharacterTable table, int slot, System.Numerics.Vector3 at, byte mode)
    {
        MovementSystem.GoToAt(table, slot, at, mode);
        Stamp(table, slot);
    }

    /// <summary>
    /// Debug builds: the task the start path has just set (<see cref="CheckStarts"/>).
    /// </summary>
    [System.Diagnostics.Conditional("DEBUG")]
    static void Stamp(CharacterTable table, int slot)
    {
        var cold = table.Cold(slot)!;
        cold.TaskSetTick = table.Ticks;
        cold.TaskSet = table.Next[slot].Task;
    }

    /// <summary>
    /// The task a start of <paramref name="task"/> goes back to: when the character runs that act-out already (a medic changing patients, a builder
    /// changing sites) the running one's, else <paramref name="resume"/>.
    /// </summary>
    public static CharacterTask ResumeOf(World world, int slot, CharacterTask task, CharacterTask resume)
    {
        var current = (CharacterTask)world.Characters.Next[slot].Task;
        return ActOut(current) == ActOut(task) && world.Characters.Cold(slot)!.Running is { } run && run.Runs(current) ? run.Resume : resume;
    }

    /// <summary>
    /// The standing task an engine start of a character on <paramref name="task"/> goes back to (<see cref="RunningTask.Resume"/>): wandering or
    /// following when it does that, else idle; idle for a character the decision step decides (its routine is the step's, step 6).
    /// </summary>
    public static CharacterTask Standing(CharacterCold cold, CharacterTask task) =>
        OrderStep.ResumesRoutine(cold) && task is CharacterTask.Wander or CharacterTask.Follow ? task : CharacterTask.Idle;

    /// <summary>
    /// Whether the request is a step of the running task: a goal's or reaction's attack while a follow row runs its follow or attack, unless it is
    /// a follow order running its own row (<see cref="PlayerOrders.FollowRowRuns"/>), which a threat ends instead.
    /// </summary>
    static bool Step(CharacterCold cold, RunningTask running, CharacterTask current, in TaskRequest request) =>
        request.Task == CharacterTask.Attack && request.Source is TaskSource.Goal or TaskSource.Reaction && Production.PermaJobs.Follows(running.Row)
        && running.Runs(current) && current is CharacterTask.Follow or CharacterTask.Attack && !PlayerOrders.FollowRowRuns(cold);

    /// <summary>
    /// The act-out a task is a step of: a builder's delivering, fetching and dismantling are steps of its work (<see cref="CharacterTask.Build"/>;
    /// the construction system switches between them by itself); any other task is its own.
    /// </summary>
    public static CharacterTask ActOut(CharacterTask task) =>
        task is CharacterTask.DeliverMaterials or CharacterTask.FetchMaterials or CharacterTask.Dismantle ? CharacterTask.Build : task;

    /// <summary>
    /// Debug builds, at the end of a tick: a character whose task changed this tick had it set by the start path (<see cref="Start"/>,
    /// <see cref="End"/>, <see cref="StartOwn"/>, <see cref="Step"/>, <see cref="Stand"/>: the task it stamped is the task now) or moved on to
    /// another step of its act-out (<see cref="ActOut"/>); a direct write of <see cref="CharacterHot.Task"/> outside them throws. A character spawned
    /// or loaded this tick is not checked.
    /// </summary>
    [System.Diagnostics.Conditional("DEBUG")]
    internal static void CheckStarts(World world)
    {
        var table = world.Characters;
        var prev = table.Previous;
        var next = table.Next;
        for (int i = 0; i < table.HighWater; i++)
        {
            if (!next[i].Alive || !prev[i].Alive || prev[i].Generation != next[i].Generation || next[i].Task == prev[i].Task) continue;
            var cold = table.Cold(i)!;
            if (cold.TaskSetTick == table.Ticks && cold.TaskSet == next[i].Task) continue;

            // a step of the act-out
            if (ActOut((CharacterTask)next[i].Task) == ActOut((CharacterTask)prev[i].Task)
                && cold.Running is { } step && step.Runs((CharacterTask)prev[i].Task))
                continue;

            throw new InvalidOperationException(
                $"slot {i} went from {(CharacterTask)prev[i].Task} to {(CharacterTask)next[i].Task} at tick {world.Tick} outside the start path");
        }
    }

    /// <summary>
    /// Ends the character's task (serial phases only) and drops its provenance. <see cref="TaskEnd.Stopped"/> (from outside the act-out): the fight
    /// and the task end through their handlers and the character stands, idle (<see cref="MovementSystem.Stop"/>). <see cref="TaskEnd.Done"/> (the
    /// act-out's own end: a treatment, carry, site's work, machine's work, haul trip or prospecting): the task's handler lets go, the character
    /// stands and takes up the task its provenance goes back to (<see cref="RunningTask.Resume"/>; idle when the provenance does not run the task). A
    /// character the decision step decides stands idle: the step's next decision (the end asks for one) puts it on its routine (step 6), as the
    /// original re-plans.
    /// </summary>
    public static void End(World world, int slot, TaskEnd reason)
    {
        var table = world.Characters;
        if (table.Phase == TablePhase.Parallel) throw new InvalidOperationException("tasks end in the serial phases only");
        var cold = table.Cold(slot)!;
        PlayerOrders.Ending(world, slot, reason);
        var current = (CharacterTask)table.Next[slot].Task;
        var resume = OrderStep.ResumesRoutine(cold) && cold.Running is { } run && run.Runs(current) ? run.Resume : CharacterTask.Idle;
        if (reason != TaskEnd.Done) world.Tasks.Of(CharacterTask.Attack)?.End(world, slot, CharacterTask.Attack, reason);
        if (current != CharacterTask.Attack) world.Tasks.Of(cold, current)?.End(world, slot, current, reason);
        if (reason != TaskEnd.Replaced)
        {
            // The end of a move does not leave the speed group, only another row's start does (FUN_1405c6ec0): the next queued move keeps the pace.
            if (reason != TaskEnd.Done || cold.OrderQueue.Front is not { IsMove: true }) cold.SpeedGroup = -1;
            MovementSystem.Stop(table, slot);
        }
        if (reason == TaskEnd.Done)
        {
            table.SetTask(slot, resume);
            table.Next[slot].TaskTime = 0;
        }

        cold.Running = null;
        (cold.EndedTick, cold.Ended) = (table.Ticks, reason);   // the action log's
        // The plan finished or was stopped: the character is decided again. A plan that ended by itself with no order queued is the original's
        // plan end (FUN_14050d7d0), which asks a replan (vfunc 3).
        if (reason == TaskEnd.Done && cold.OrderQueue.Count == 0) DecisionSystem.Replan(cold);
        else DecisionSystem.Request(cold);
        Stamp(table, slot);
    }
}