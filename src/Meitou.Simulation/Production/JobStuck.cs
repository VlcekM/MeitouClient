using Meitou.Data.Gameplay.Ai;

namespace Meitou.Simulation.Production;

/// <summary>
/// Why a job of a character's list cannot run although the character would take it up (docs/meitou-ui.md "Command dock"): a cause the player can
/// act on. A job with nothing to do (nothing to haul, no patient, a growing farm, a code mod's hold) has none (<see cref="JobStuckKind.None"/>).
/// </summary>
public enum JobStuckKind : byte
{
    /// <summary>
    /// Not stuck, or nothing to show.
    /// </summary>
    None,
    /// <summary>
    /// The job's building is not finished.
    /// </summary>
    Unbuilt,
    /// <summary>
    /// The job's building lies beyond the job range (<see cref="ProductionSystem.JobRangeSq"/>).
    /// </summary>
    TooFar,
    /// <summary>
    /// Every operator place of the machine, seat, turret or dummy is taken by others.
    /// </summary>
    InUse,
    /// <summary>
    /// Neither of the character's arms works (state 38 <c>hasOneWorkingArm</c>, which no row provides).
    /// </summary>
    NoArm,
    /// <summary>
    /// The machine has no power (state 93).
    /// </summary>
    NoPower,
    /// <summary>
    /// The machine is broken.
    /// </summary>
    Broken,
    /// <summary>
    /// The bench's crafting or research queue is empty.
    /// </summary>
    QueueEmpty,
    /// <summary>
    /// An input is empty and the character neither carries its item nor can fetch it (<see cref="JobStuck.Item"/>: the item).
    /// </summary>
    NoSupply,
    /// <summary>
    /// The machine's output is full and no hauling is on (state 63).
    /// </summary>
    MachineFull,
    /// <summary>
    /// The output is full and the character has no room to carry its item (<see cref="JobStuck.Item"/>) away.
    /// </summary>
    NoRoomToCarry,
    /// <summary>
    /// The output is full and no storage takes its item (<see cref="JobStuck.Item"/>): none, or all full.
    /// </summary>
    NowhereToStore,
    /// <summary>
    /// A "Hauling to" storage has no room for the item (<see cref="JobStuck.Item"/>) the character carries for it.
    /// </summary>
    StorageFull,
    /// <summary>
    /// Leftovers in a drawn input (state 169) that nobody hauls away.
    /// </summary>
    Leftovers,
    /// <summary>
    /// A follow job's character has left the world; one only down, or a loaded one not found yet, is no cause.
    /// </summary>
    NoOneToFollow,
    /// <summary>
    /// The clan that owns or rents the job's building (<see cref="JobStuck.Item"/>: its name) is offline, on a server that freezes its base.
    /// </summary>
    OwnerOffline,
}

/// <summary>
/// A job's stuck cause (<see cref="JobStuckKind"/>) and the shown name of the item or clan it names (null: none), set where the job pass decides the job
/// cannot run (<see cref="Ai.DecisionCheck"/>); its text is made only when shown (<see cref="Text"/>).
/// </summary>
public readonly record struct JobStuck(JobStuckKind Kind, string? Item = null)
{
    /// <summary>
    /// Whether there is a cause to show.
    /// </summary>
    public bool Shown => Kind != JobStuckKind.None;

    /// <summary>
    /// The cause in the player's language. The original's job pass shows no text (docs/game/ai-tasks.md "Perma-jobs"): the lines of states 63 and
    /// 93, the panel word "Production queue empty" and the staffing tooltip are the game's own, the rest Meitou's.
    /// </summary>
    public string Text => Kind switch
    {
        JobStuckKind.Unbuilt => Loc.Tr("The building is not finished."),
        JobStuckKind.TooFar => Loc.Tr("It is too far away."),
        JobStuckKind.InUse => Loc.Tr("The machine is fully staffed."),
        JobStuckKind.NoArm => Loc.Tr("No working arm."),
        JobStuckKind.NoPower => Loc.Tr("It needs electricity."),
        JobStuckKind.Broken => Loc.Tr("It is broken."),
        JobStuckKind.QueueEmpty => Loc.Tr("Production queue empty"),
        JobStuckKind.NoSupply => Loc.Tr("Out of {1}.", Item),
        JobStuckKind.MachineFull => StateLine(StateType.IsMachineOutputFull),
        JobStuckKind.NoRoomToCarry => Loc.Tr("No room to carry {1}.", Item),
        JobStuckKind.NowhereToStore => Loc.Tr("Nowhere to store {1}.", Item),
        JobStuckKind.StorageFull => Loc.Tr("{1} storage is full.", Item),
        JobStuckKind.Leftovers => Loc.Tr("Leftovers block an input."),
        JobStuckKind.NoOneToFollow => Loc.Tr("There is no one to follow."),
        JobStuckKind.OwnerOffline => Loc.Tr("{1} is offline.", Item),
        _ => "",
    };

    /// <summary>
    /// The failure line of <paramref name="state"/> (<see cref="StateFailureLines"/>) in the player's language.
    /// </summary>
    internal static string StateLine(StateType state) => StateFailureLines.Of(state) is { } line ? Loc.Tr(line) : "";
}

/// <summary>
/// The stuck causes of a character's jobs from the job pass's last walk (<see cref="CharacterCold.StuckJobs"/>): the jobs it walked and each one's
/// cause, the jobs below the one it picked none. Display only: not saved, not hashed. Never changed once made, as the snapshots share it.
/// </summary>
public sealed class JobStuckMarks
{
    /// <summary>
    /// The job list the walk went over, in order.
    /// </summary>
    readonly PermaJob[] _jobs;

    /// <summary>
    /// Each job's cause, aligned with <see cref="_jobs"/>.
    /// </summary>
    readonly JobStuck[] _causes;

    /// <summary>
    /// The marks of <paramref name="jobs"/> with <paramref name="causes"/>.
    /// </summary>
    JobStuckMarks(PermaJob[] jobs, JobStuck[] causes)
    {
        _jobs = jobs;
        _causes = causes;
    }

    /// <summary>
    /// The marks after a walk over <paramref name="jobs"/> that found <paramref name="walked"/> for its first jobs: <paramref name="last"/> when
    /// nothing changed, null when no cause is shown.
    /// </summary>
    internal static JobStuckMarks? After(List<PermaJob> jobs, List<JobStuck> walked, JobStuckMarks? last)
    {
        if (!AnyShown(walked)) return null;
        if (last is not null && last.Same(jobs, walked)) return last;

        var causes = new JobStuck[jobs.Count];
        for (int k = 0; k < walked.Count && k < causes.Length; k++)
            causes[k] = walked[k];

        return new JobStuckMarks([.. jobs], causes);
    }

    /// <summary>
    /// The causes aligned with <paramref name="jobs"/>; empty when the list changed since the walk (the next walk marks it again).
    /// </summary>
    public IReadOnlyList<JobStuck> For(IReadOnlyList<PermaJob> jobs) => Matches(jobs) ? _causes : [];

    /// <summary>
    /// Whether any of <paramref name="walked"/> has a cause to show.
    /// </summary>
    static bool AnyShown(List<JobStuck> walked)
    {
        foreach (var cause in walked)
        {
            if (cause.Shown) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether these marks are those of <paramref name="jobs"/> with <paramref name="walked"/>.
    /// </summary>
    bool Same(List<PermaJob> jobs, List<JobStuck> walked)
    {
        if (!Matches(jobs)) return false;

        for (int k = 0; k < _causes.Length; k++)
        {
            var cause = k < walked.Count ? walked[k] : default;
            if (_causes[k] != cause) return false;
        }

        return true;
    }

    /// <summary>
    /// Whether <paramref name="jobs"/> holds the same job objects, in the same order, as the walk did.
    /// </summary>
    bool Matches(IReadOnlyList<PermaJob> jobs)
    {
        if (jobs.Count != _jobs.Length) return false;

        for (int k = 0; k < _jobs.Length; k++)
        {
            if (!ReferenceEquals(jobs[k], _jobs[k])) return false;
        }

        return true;
    }
}
