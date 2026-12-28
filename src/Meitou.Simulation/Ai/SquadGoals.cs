namespace Meitou.Simulation.Ai;

/// <summary>
/// What a squad member works on: a character (a body to lift or loot, a patient, a captive) or a place (a machine or a cage, by its id).
/// </summary>
public readonly record struct GoalTarget(CharacterId Body, string? Place)
{
    /// <summary>
    /// A target that is a character.
    /// </summary>
    public static GoalTarget Of(CharacterId body) => new(body, null);
    /// <summary>
    /// A target that is a place (a fixture or building id).
    /// </summary>
    public static GoalTarget At(string place) => new(CharacterId.None, place);
}

/// <summary>
/// A system that owns work on a target: it publishes the (worker, target) pairs it is acting out into the squads' goal list
/// (<see cref="SquadGoals.Of"/>).
/// </summary>
public interface IGoalSource
{
    /// <summary>
    /// Adds the (worker, target) pairs it acts out now to <paramref name="goals"/>.
    /// </summary>
    void Publish(World world, SquadGoals goals);
}

/// <summary>
/// The world's systems that publish their work (<see cref="IGoalSource"/>).
/// </summary>
sealed class GoalSources : IHookHolder
{
    /// <summary>
    /// The registered sources, each disabled for this world once it fails.
    /// </summary>
    readonly SerialHooks<IGoalSource> _hooks = new(0x474F414C, "goal source");

    /// <summary>
    /// External sources can ask about entries already published by earlier sources, before the book merges duplicates and old claims.
    /// </summary>
    internal bool ReadsDuringPublish { get; private set; }

    /// <summary>
    /// Whether any source is asked.
    /// </summary>
    internal bool Active => _hooks.Active;

    /// <summary>
    /// Registers <paramref name="system"/> when it is a source.
    /// </summary>
    public void Register(ITickSystem system, int systemIndex)
    {
        if (system is not IGoalSource) return;

        _hooks.Register(system, systemIndex);

        // These four sources only append. Keep the in-progress list for any other source, including future engine sources.
        if (system is not (FirstAid.FirstAidSystem or Carrying.CarrySystem or Production.ProductionSystem or Kidnap.CaptiveSystem))
            ReadsDuringPublish = true;
    }

    /// <summary>
    /// Adds the disabled sources to the world's state hash: a failed source publishes no more. Working sources add nothing.
    /// </summary>
    public void HashFaults(ref StateHasher hash) => _hooks.HashFaults(ref hash);

    /// <summary>
    /// Asks every enabled source for its work now, in system order. A mod's source that throws is disabled for this world; an engine source's throw
    /// goes on to the caller. Serial phases only.
    /// </summary>
    internal void Publish(World world, SquadGoals goals)
    {
        for (int i = 0; i < _hooks.Count; i++)
        {
            if (!_hooks.Enabled(i)) continue;

            try
            {
                _hooks[i].Publish(world, goals);
            }
            catch (Exception e) when (_hooks.IsMod(i))
            {
                _hooks.Threw(i, e);
            }
        }
    }
}

/// <summary>
/// The squads' goal list: the entries of each squad blackboard's list at +0x238 (worker, sub-target hand). Every finder that skips what a squad mate
/// already works on asks it (<c>Blackboard::howManyGuysWorkingOnThisSubTarget</c>, <c>FUN_1402690e0</c>: the entries of the asker's squad whose
/// worker is neither the asker nor the target and whose sub-target is the target; <c>isMySubTarget</c>, <c>FUN_140269190</c>: an entry of that worker
/// with that target; <b>Verified</b>, docs/game/ai-tasks.md). Each system that acts out work publishes its pairs
/// (<see cref="IGoalSource"/>) when a finder takes a snapshot, and the finder adds what it starts itself (<see cref="Add"/>).
/// </summary>
public sealed class SquadGoals
{
    /// <summary>
    /// All claims at the instant of this look. Shared as read-only by the look rounds and any later snapshots of the same claims.
    /// </summary>
    GoalWorkers? _snapshot;

    /// <summary>
    /// Claims this finder added, visible to it alone until the next snapshot. During publication, the contributions so far.
    /// </summary>
    GoalWorkers? _added;

    /// <summary>
    /// Whether only writing the book while the built-in sources publish.
    /// </summary>
    bool _bookOnly;

    /// <summary>
    /// The world's goal claims, refreshed by every pair <see cref="Add"/> records (null: none).
    /// </summary>
    GoalClaims? _book;

    /// <summary>
    /// A snapshot of every source's work now plus the claims that ended within the last <see cref="GoalClaims.Seconds"/> (an entry of the original's
    /// list stays that long after its last refresh, <c>FUN_14026a320</c>, <c>FUN_140269ff0</c>); the sources' work refreshes the world's book.
    /// </summary>
    public static SquadGoals Of(World world)
    {
        var book = world.Claims;
        book.Now = world.Tick;
        var goals = new SquadGoals { _book = book, _bookOnly = !world.GoalSources.ReadsDuringPublish };

        // Sources still run on every look. A job may start, end or change its target between two checks in the same tick.
        world.GoalSources.Publish(world, goals);
        goals._bookOnly = false;
        goals._added = null;
        goals._snapshot = book.Live(world.Tick);
        return goals;
    }

    /// <summary>
    /// Records that <paramref name="worker"/> of <paramref name="squad"/> works on <paramref name="target"/>; workers outside every squad (-1) share
    /// one list (the original has none: every character has a squad).
    /// </summary>
    public void Add(int squad, CharacterId worker, GoalTarget target)
    {
        if (target.Body.IsNone && target.Place is null) return;

        if (!_bookOnly) (_added ??= new GoalWorkers(0)).Add(squad, worker, target);
        _book?.Refresh(squad, worker, target);
    }

    /// <summary>
    /// How many other members of <paramref name="squad"/> work on <paramref name="target"/> (<c>FUN_1402690e0</c>): not the asker, nor the target
    /// itself.
    /// </summary>
    public int Working(int squad, CharacterId asker, GoalTarget target) => Count(squad, asker, target);

    /// <summary>
    /// How many workers of any squad work on <paramref name="target"/>: not the asker, nor the target itself. Engine only (the original's list is
    /// per squad, <see cref="Working"/>).
    /// </summary>
    public int WorkingAny(CharacterId asker, GoalTarget target) => Count(null, asker, target);

    /// <summary>
    /// Count both the live claims and the finder's later additions, including duplicate additions as separate entries.
    /// </summary>
    int Count(int? squad, CharacterId asker, GoalTarget target) =>
        (_snapshot?.Count(squad, asker, target) ?? 0) + (_added?.Count(squad, asker, target) ?? 0);

    /// <summary>
    /// Whether <paramref name="worker"/> itself works on <paramref name="target"/> (<c>FUN_140269190</c>).
    /// </summary>
    public bool IsMine(CharacterId worker, GoalTarget target) =>
        _snapshot?.Contains(worker, target) == true || _added?.Contains(worker, target) == true;
}
