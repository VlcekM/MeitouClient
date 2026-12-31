using Meitou.Simulation.Navigation;

namespace Meitou.Simulation.Movement.GroupTravel;

/// <summary>
/// How the player's characters travel together (docs/game/group-travel.md). Never changed in place, so a path thread can hold on to one.
/// </summary>
public sealed record GroupTravelRules
{
    /// <summary>
    /// The settings' ranges, in the order of the properties they bound.
    /// </summary>
    public const int MinCheckMetres = 20, MaxCheckMetres = 400, MinGhosts = 1, MaxGhosts = 20, MinGapMetres = 1, MaxGapMetres = 50,
        MinMostSlowdownMetres = 5, MaxMostSlowdownMetres = 200;

    /// <summary>
    /// Members of a move order who start near each other share one route for the whole trip and change it together.
    /// </summary>
    public bool SharedRoutes { get; init; } = true;

    /// <summary>
    /// The way ahead of a group's front is walked through in advance for its largest member.
    /// </summary>
    public bool ChecksAhead { get; init; } = true;

    /// <summary>
    /// How far ahead that goes, in metres; farther for a fast group at a high game speed.
    /// </summary>
    public int CheckMetres { get; init; } = 400;

    /// <summary>
    /// How many places on a group's way are tested at once: the farthest, and the others evenly between it and the front.
    /// </summary>
    public int Ghosts { get; init; } = 8;

    /// <summary>
    /// Dead ends found on a trip are kept for later trips, and in the save.
    /// </summary>
    public bool RemembersDeadEnds { get; init; } = true;

    /// <summary>
    /// A group takes shorter ways it comes past, plans from the spot that blocks it instead of from where it stands, keeps to the squad's way through
    /// water, and leaves small cut-off spots over the ground.
    /// </summary>
    public bool SmarterRoutes { get; init; } = true;

    /// <summary>
    /// In Group speed, members ahead slow down for those behind.
    /// </summary>
    public bool WaitsForSlow { get; init; } = true;

    /// <summary>
    /// The gap in metres to the next member behind over which a member slows down.
    /// </summary>
    public int SlowFromMetres { get; init; } = 10;

    /// <summary>
    /// The gap in metres to the next member behind under which it stops slowing down.
    /// </summary>
    public int SlowUntilMetres { get; init; } = 5;

    /// <summary>
    /// The most a member slows down, in percent of the slowest member's top speed (100: a halt).
    /// </summary>
    public int MostSlowdownPercent { get; init; } = 50;

    /// <summary>
    /// The gap in metres to the next member behind at which it slows down the most.
    /// </summary>
    public int MostSlowdownMetres { get; init; } = 50;

    /// <summary>
    /// The player's characters all speed up and turn as a human does, whatever the race.
    /// </summary>
    public bool SameAcceleration { get; init; }

    /// <summary>
    /// A move order to a place that cannot be reached walks to the nearest place that can (<see cref="NavmeshWalkability.StopsNear"/>).
    /// </summary>
    public bool StopsNear { get; init; } = true;

    /// <summary>
    /// Long routes are planned on a finer grid and by map square, for everyone (<see cref="NavmeshWalkability.PlansFinely"/>).
    /// </summary>
    public bool PlansFinely { get; init; } = true;

    /// <summary>
    /// Hands the rules on how routes are planned to the ground. Not on a server, whose players' own machines foresee their routes.
    /// </summary>
    internal void ApplyTo(World world)
    {
        if (NavmeshWalkability.Of(world.Walkability) is not { } nav) return;

        bool here = world.Settings.Server is null;
        (nav.StopsNear, nav.PlansFinely) = (here && StopsNear, here && PlansFinely);
    }

    /// <summary>
    /// The rules with every number inside its range, for settings read from a file.
    /// </summary>
    public GroupTravelRules Bounded()
    {
        int slowFrom = Math.Clamp(SlowFromMetres, MinGapMetres, MaxGapMetres);
        return this with
        {
            CheckMetres = Math.Clamp(CheckMetres, MinCheckMetres, MaxCheckMetres),
            Ghosts = Math.Clamp(Ghosts, MinGhosts, MaxGhosts),
            SlowFromMetres = slowFrom,
            SlowUntilMetres = Math.Clamp(SlowUntilMetres, MinGapMetres, slowFrom),
            MostSlowdownPercent = Math.Clamp(MostSlowdownPercent, 0, 100),
            MostSlowdownMetres = Math.Clamp(MostSlowdownMetres, MinMostSlowdownMetres, MaxMostSlowdownMetres),
        };
    }
}
