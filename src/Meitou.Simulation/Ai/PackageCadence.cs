namespace Meitou.Simulation.Ai;

/// <summary>
/// Which of the AI package cadence's work runs on a tick (<see cref="AiSystem.SlowWorld"/>). A single player's world does all of it on one beat
/// (every <see cref="AiSettings.PackageEveryTicks"/> ticks): the claims' reservation, the towns' places and every squad's update. A server's world
/// (<see cref="ServerScaling.PackageSpread"/>; <b>Engine</b>) spreads it over the period: the reservation on the beat, the towns' places in slices
/// (<see cref="TownPlaceIndex.RefreshSlice"/>), and each squad on the tick of its own offset, so a squad is still updated once a period.
/// </summary>
readonly struct PackageCadence
{
    /// <summary>
    /// The world, whose tick and speed steps decide the beat.
    /// </summary>
    readonly World _world;

    /// <summary>
    /// The period in ticks (<see cref="World.Every"/> of <see cref="AiSettings.PackageEveryTicks"/>).
    /// </summary>
    readonly int _period;

    /// <summary>
    /// The squads are spread over the period (a server's world).
    /// </summary>
    readonly bool _spread;

    /// <summary>
    /// The cadence of <paramref name="world"/> for packages every <paramref name="everyTicks"/> ticks.
    /// </summary>
    public PackageCadence(World world, int everyTicks)
    {
        _world = world;
        _period = world.Every(everyTicks);
        _spread = world.Settings.Server is { PackageSpread: true } && _period > 1;
    }

    /// <summary>
    /// The squads and the towns' places are spread over the period (a server's world).
    /// </summary>
    public bool Spread => _spread;

    /// <summary>
    /// The ticks of the period: the squads' offsets are numbered up to it, and the towns' places are found again in this many slices.
    /// </summary>
    public int Period => _period;

    /// <summary>
    /// This tick's offset from the beat (0 on the beat, up to <see cref="Period"/> - 1): the slice of the towns' places found again this tick.
    /// </summary>
    public int Slice => (int)(((_world.Tick - TickPhases.AiPackages) % _period + _period) % _period);

    /// <summary>
    /// The claims and workplaces held are reserved again this tick, before any squad claims.
    /// </summary>
    public bool Reserves => _world.Beat(_period, TickPhases.AiPackages);

    /// <summary>
    /// Whether <paramref name="squad"/> is updated this tick: on the beat, or with the squads spread on the tick of its offset from the beat.
    /// </summary>
    public bool Due(Factions.Squad squad) =>
        _world.Beat(_period, _spread ? TickPhases.AiPackages + (squad.Id & int.MaxValue) % _period : TickPhases.AiPackages);
}
