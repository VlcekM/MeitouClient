using System.Globalization;
using System.Text;
using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation.Movement;

namespace Meitou.Simulation.Ai;

/// <summary>
/// Which characters the <see cref="ActionLog"/> follows.
/// </summary>
public enum ActionLogScope : byte
{
    /// <summary>
    /// None: the log is off.
    /// </summary>
    Off,
    /// <summary>
    /// The player's characters (<see cref="CharacterCold.IsPlayer"/>), with the decision behind each of their changes.
    /// </summary>
    Squad,
    /// <summary>
    /// Every awake character's task changes, the player's, the NPCs' and the animals', without the decisions (the host's default).
    /// </summary>
    Everyone,
}

/// <summary>
/// The action log (<b>engine</b>, a debugging aid; the host writes it to log_actions.txt beside log.txt, every character's by default): at each
/// tick's end and after the orders given while paused, a line for every followed character whose task changed: the task it left and why, the task
/// it took up and the provenance of the start (<see cref="CharacterCold.Running"/>: the source, the row, the job, the target and the site); while
/// it follows only the player's characters (<see cref="ActionLogScope.Squad"/>), also the decision step's trace of that tick
/// (<see cref="DecisionSystem.Tracing"/>, which the log turns on then). A character's line that repeats is counted, not written
/// (<see cref="ActionLogRepeats"/>). It only reads the world: nothing it does is saved, hashed or seen by the simulation. Serial (the world's tick
/// boundary).
/// </summary>
public sealed class ActionLog
{
    /// <summary>
    /// A followed character's change since the last boundary: the task it had, whether a new start was recorded (its provenance replaced) and whether
    /// its task was ended through <see cref="TaskStart.End"/>.
    /// </summary>
    readonly record struct Change(CharacterTask Was, bool Started, bool Ended);

    /// <summary>
    /// The characters followed, set from any thread (the host's debug menu); read once per <see cref="Observe"/>.
    /// </summary>
    volatile ActionLogScope _scope;
    /// <summary>
    /// The world the remembered tasks are of; another world (a load) starts afresh.
    /// </summary>
    World? _world;
    /// <summary>
    /// The table's boundary count (<see cref="CharacterTable.Ticks"/>) at the last <see cref="Observe"/>: an end stamped after it is news.
    /// </summary>
    long _boundary = -1;
    /// <summary>
    /// Per slot, the slot's generation at the last <see cref="Observe"/> (-1: not followed then).
    /// </summary>
    int[] _generation = [];
    /// <summary>
    /// The task each slot had at the last <see cref="Observe"/>.
    /// </summary>
    byte[] _task = [];
    /// <summary>
    /// The provenance each slot had at the last <see cref="Observe"/>.
    /// </summary>
    RunningTask?[] _running = [];
    /// <summary>
    /// The decision trace last written for each slot: one is written once, though a paused step and the tick after it share a number.
    /// </summary>
    DecisionTrace?[] _decision = [];
    /// <summary>
    /// Goal 148's note last written for each slot (<see cref="AiMind.BedRescueNote"/>).
    /// </summary>
    BedRescueNote[] _rescue = [];
    /// <summary>
    /// The count of each slot's repeating lines.
    /// </summary>
    readonly ActionLogRepeats _repeats = new();
    /// <summary>
    /// Whether each slot has something to look at this time (<see cref="FindNews"/>).
    /// </summary>
    bool[] _news = [];
    /// <summary>
    /// The slots one job of <see cref="FindNews"/> takes.
    /// </summary>
    const int NewsBlock = 512;
    /// <summary>
    /// The line being built.
    /// </summary>
    readonly StringBuilder _line = new();

    /// <summary>
    /// The log written to (the host's file); null: nothing is written.
    /// </summary>
    public TextWriter? Writer { get; set; }

    /// <summary>
    /// Dedicated character history follows tick boundaries independently of the diagnostic log's scope.
    /// </summary>
    internal Action<World>? History { get; set; }

    /// <summary>
    /// Which characters are followed (<see cref="ActionLogScope.Off"/> by default).
    /// </summary>
    public ActionLogScope Scope
    {
        get => _scope;
        set => _scope = value;
    }

    /// <summary>
    /// Writes the followed characters' task changes since the last call (the world's tick boundary: the end of a tick, or the orders given while
    /// paused). The first call on a world, or the first after the scope widened, only remembers the tasks.
    /// </summary>
    public void Observe(World world)
    {
        History?.Invoke(world);

        var scope = _scope;
        world.Decisions.Tracing = scope == ActionLogScope.Squad;
        if (scope == ActionLogScope.Off || Writer is not { } writer)
        {
            _world = null;   // switched on again, it starts from what the characters do then
            return;
        }

        Follow(world);
        var table = world.Characters;
        var state = table.Previous;   // the tick boundary: the state just computed
        bool wrote = false;
        FindNews(world, scope);
        for (int slot = 0; slot < state.Length; slot++)
            if (_news[slot]) wrote |= ObserveSlot(writer, world, slot, state[slot], scope);

        _boundary = table.Ticks;
        if (wrote) writer.Flush();
    }

    /// <summary>
    /// Marks the slots <see cref="ObserveSlot"/> has something to do for, on the workers: most have nothing at most boundaries.
    /// </summary>
    void FindNews(World world, ActionLogScope scope)
    {
        int count = world.Characters.Previous.Length;
        world.ParallelFor((count + NewsBlock - 1) / NewsBlock, World.ParallelFromJobs, job =>
        {
            var table = world.Characters;
            var state = table.Previous;
            for (int slot = job * NewsBlock, end = Math.Min(slot + NewsBlock, state.Length); slot < end; slot++)
                _news[slot] = HasNews(world, slot, in state[slot], table.Cold(slot), scope);
        });
    }

    /// <summary>
    /// Whether <see cref="ObserveSlot"/> would write or remember something for the slot. Only reads.
    /// </summary>
    bool HasNews(World world, int slot, in CharacterHot hot, CharacterCold? cold, ActionLogScope scope)
    {
        if (cold is null || !Followed(hot, cold, scope)) return _generation[slot] != -1;
        if (_generation[slot] != hot.Generation || _task[slot] != hot.Task || !ReferenceEquals(_running[slot], cold.Running)) return true;

        return _repeats.Due(slot, world.Tick)
            || scope == ActionLogScope.Everyone && (cold.Ai?.BedRescueNote ?? BedRescueNote.None) != _rescue[slot];
    }

    /// <summary>
    /// One slot's lines at a boundary: a count of repeats that waited long enough, goal 148's note (everyone), then its task's change. True when it
    /// wrote.
    /// </summary>
    bool ObserveSlot(TextWriter writer, World world, int slot, in CharacterHot hot, ActionLogScope scope)
    {
        var cold = world.Characters.Cold(slot);
        if (cold is null || !Followed(hot, cold, scope)) return Unfollow(writer, world, slot, hot.Generation);

        // Another character in the slot: the lines kept are not its own.
        if (_generation[slot] != hot.Generation) _repeats.Forget(slot);

        bool wrote = false;
        if (_repeats.Due(slot, world.Tick))
        {
            wrote = WriteRepeats(writer, world, slot);
            _repeats.Forget(slot);   // the next line is written in full again
        }

        if (scope == ActionLogScope.Everyone) wrote |= WriteRescue(writer, world, slot, cold);
        if (Remember(slot, hot, cold.Running) is not { } change) return wrote;

        var now = (CharacterTask)hot.Task;
        return WriteChange(writer, world, slot, cold, change with { Ended = cold.EndedTick > _boundary }, now) || wrote;
    }

    /// <summary>
    /// A slot no longer followed (asleep, dead, gone, or the scope narrowed): the count of the same character's repeats is written, and the slot
    /// forgotten. True when it wrote.
    /// </summary>
    bool Unfollow(TextWriter writer, World world, int slot, int generation)
    {
        bool wrote = _generation[slot] == generation && WriteRepeats(writer, world, slot);
        _repeats.Forget(slot);
        _generation[slot] = -1;
        _rescue[slot] = BedRescueNote.None;
        return wrote;
    }

    /// <summary>
    /// The line of a slot's counted repeats (<see cref="ActionLogRepeats.Take"/>), when it has any. True when it wrote.
    /// </summary>
    bool WriteRepeats(TextWriter writer, World world, int slot)
    {
        var line = _line.Clear();
        line.Append(EventLog.Stamp(world)).Append(EventLog.Who(world, slot)).Append(": ");
        if (!_repeats.Take(slot, line)) return false;

        writer.WriteLine(line.ToString());
        return true;
    }

    /// <summary>
    /// Starts afresh on another world (a load) and makes room for every slot of the table.
    /// </summary>
    void Follow(World world)
    {
        if (!ReferenceEquals(_world, world))
        {
            _world = world;
            Array.Fill(_generation, -1);
            Array.Fill(_rescue, BedRescueNote.None);
            _repeats.Clear();
        }

        int high = world.Characters.HighWater;
        if (_generation.Length >= high) return;
        int size = Math.Max(high, _generation.Length * 2);
        int old = _generation.Length;
        Array.Resize(ref _generation, size);
        Array.Resize(ref _task, size);
        Array.Resize(ref _running, size);
        Array.Resize(ref _decision, size);
        Array.Resize(ref _rescue, size);
        Array.Resize(ref _news, size);
        _repeats.Resize(size);
        Array.Fill(_generation, -1, old, size - old);
    }

    /// <summary>
    /// Whether the scope follows the character: an awake one, the player's only for <see cref="ActionLogScope.Squad"/>.
    /// </summary>
    static bool Followed(in CharacterHot hot, CharacterCold cold, ActionLogScope scope) =>
        hot.Alive && !hot.Dormant && (scope == ActionLogScope.Everyone || cold.IsPlayer);

    /// <summary>
    /// Remembers the slot's task and provenance; returns the change when either changed since the last call, else null (also for one newly followed:
    /// spawned, woken, or the scope widened, with nothing to compare with).
    /// </summary>
    Change? Remember(int slot, in CharacterHot hot, RunningTask? running)
    {
        bool known = _generation[slot] == hot.Generation;
        if (known && _task[slot] == hot.Task && ReferenceEquals(_running[slot], running)) return null;

        var change = new Change((CharacterTask)_task[slot], running is not null && !ReferenceEquals(_running[slot], running), false);
        (_generation[slot], _task[slot], _running[slot]) = (hot.Generation, hot.Task, running);
        return known ? change : null;
    }

    /// <summary>
    /// A line when goal 148's note of a character whose lists weigh it changed since the last one written (<see cref="AiMind.BedRescueNote"/>): whether it
    /// is eligible, wanted but not chosen (with the goal chosen instead), or lifting. True when it wrote.
    /// </summary>
    bool WriteRescue(TextWriter writer, World world, int slot, CharacterCold cold)
    {
        var note = cold.Ai?.BedRescueNote ?? BedRescueNote.None;
        if (note == _rescue[slot]) return false;

        _rescue[slot] = note;
        if (note == BedRescueNote.None) return false;

        var line = _line.Clear();
        line.Append(EventLog.Stamp(world)).Append(EventLog.Who(world, slot)).Append(": rescue 148, ").Append(RescueText(note));
        if (note == BedRescueNote.NotChosen && cold.Ai?.Goal is { } goal) line.Append(": its goal is ").Append(RowText(goal.Task.Type));
        writer.WriteLine(line.ToString());
        return true;
    }

    /// <summary>
    /// What a goal 148 note means.
    /// </summary>
    static string RescueText(BedRescueNote note) => note switch
    {
        BedRescueNote.CannotLift => "not eligible: on Hold, carrying, or not able to lift",
        BedRescueNote.NobodyDown => "not eligible: nobody is down",
        BedRescueNote.NoBody => "not eligible: no downed ally its finder takes",
        BedRescueNote.NoBed => "not eligible: no bed for it",
        BedRescueNote.NoPutIn => "not eligible: the ally found is one it would not lay in a bed",
        BedRescueNote.NotChosen => "wanted, not chosen",
        BedRescueNote.Lifting => "chosen, lifting",
        _ => note.ToString(),
    };

    /// <summary>
    /// The line of one change: when, who, the task left and why, the task taken up and its provenance; then the decision behind it. A line that
    /// repeats the character's last ones is counted instead (<see cref="ActionLogRepeats"/>), and the count of a run this line breaks is written
    /// before it. True when it wrote.
    /// </summary>
    bool WriteChange(TextWriter writer, World world, int slot, CharacterCold cold, Change change, CharacterTask now)
    {
        var line = _line.Clear();
        line.Append(EventLog.Who(world, slot)).Append(": ");
        if (change.Was != now) line.Append(change.Was).Append(" -> ").Append(now);
        else line.Append(now).Append(" (started again)");

        if (change.Ended) line.Append(", left it: ").Append(EndText(cold.Ended));
        AppendCause(line, world, cold, change, now);
        if (_repeats.Counts(slot, line, world.Tick)) return false;

        string text = line.ToString();
        WriteRepeats(writer, world, slot);
        _repeats.Keep(slot, text, world.Tick);
        writer.Write(EventLog.Stamp(world));
        writer.WriteLine(text);
        WriteDecision(writer, world, slot, cold);
        return true;
    }

    /// <summary>
    /// What took the character to its task: the new start's provenance, a step of the running row, else its own system (unless an end explains it).
    /// </summary>
    static void AppendCause(StringBuilder line, World world, CharacterCold cold, Change change, CharacterTask now)
    {
        var run = cold.Running;
        if (run is not null && run.Runs(now))
        {
            if (change.Started) AppendStart(line, world, cold, run);
            else line.Append(", a step of ").Append(RowText(run.Row));
        }
        else if (!change.Ended)
        {
            line.Append(", ended by itself (a walk arrived, a fight or a work step ended)");
        }
    }

    /// <summary>
    /// The decision step's trace behind the change (the player's characters), once: the one of this boundary, not written before.
    /// </summary>
    void WriteDecision(TextWriter writer, World world, int slot, CharacterCold cold)
    {
        if (cold.Decision is not { } decision || decision.Tick != world.Tick || ReferenceEquals(decision, _decision[slot]))
            return;

        _decision[slot] = decision;
        writer.WriteLine($"    decided: {decision.Winner}");
        foreach (var reason in decision.Lines) writer.WriteLine("      " + reason);
    }

    /// <summary>
    /// The start's provenance: what asked for it, the row, the job of the list, the target and the site.
    /// </summary>
    static void AppendStart(StringBuilder line, World world, CharacterCold cold, RunningTask run)
    {
        line.Append(", started by ").Append(SourceText(run.Source));
        if (run.Source == TaskSource.Job)
        {
            if (run.Implicit) line.Append(" (implicit)");
            else if (run.Job >= 0 && run.Job < cold.Jobs.Count)
                line.Append(' ').Append((run.Job + 1).ToString(CultureInfo.InvariantCulture)).Append(" of the list");
        }
        line.Append(" as ").Append(RowText(run.Row));
        if (run.Target != CharacterId.None)
        {
            var target = world.Characters.IsAlive(run.Target) ? world.Characters.Cold(run.Target.Slot) : null;
            line.Append(", target ").Append(target?.Name is { Length: > 0 } name ? name : "(gone)")
                .Append(" #").Append(run.Target.Slot.ToString(CultureInfo.InvariantCulture));
        }
        if (run.Site is { } site) line.Append(", at ").Append(site);
    }

    /// <summary>
    /// A row as the game names it, with its number: "Staying close (31)".
    /// </summary>
    static string RowText(TaskType row) =>
        TaskDataTable.Of(row) is { Text.Length: > 0 } data ? $"{data.Text} ({(int)row})" : $"{row} ({(int)row})";

    /// <summary>
    /// What a <see cref="TaskSource"/> stands for.
    /// </summary>
    static string SourceText(TaskSource source) => source switch
    {
        TaskSource.Order => "an order",
        TaskSource.Goal => "a goal",
        TaskSource.Job => "a job",
        TaskSource.Reaction => "an answer to an attack",
        TaskSource.Npc => "the engine (NPC)",
        _ => source.ToString(),
    };

    /// <summary>
    /// Why a task ended (<see cref="TaskEnd"/>).
    /// </summary>
    static string EndText(TaskEnd end) => end switch
    {
        TaskEnd.Done => "done",
        TaskEnd.Stopped => "stopped by order",
        TaskEnd.Replaced => "replaced",
        _ => end.ToString(),
    };
}
