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
    /// Everyone speeds up and turns as a human does, whatever the race.
    /// </summary>
    public bool SameAcceleration { get; init; } = true;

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
