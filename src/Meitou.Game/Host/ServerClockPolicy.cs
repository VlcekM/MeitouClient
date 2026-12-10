using Meitou.Simulation;
using Meitou.Simulation.Player;
using Meitou.Simulation.Session;

namespace Meitou.Game.Host;

/// <summary>
/// The clock of a server with players connected (docs/replication.md "Replica session"). A seat asks for a speed or a pause with
/// <see cref="SetTimeScale"/>; in <see cref="PlayerMode.SharedCoop"/> the world runs at the slowest speed any present seat asks and is paused
/// while any present seat holds pause; in <see cref="PlayerMode.FreeClans"/> the clock is fixed at 1x and the requests are refused. A seat that is
/// away asks for nothing, so a player who leaves does not keep the world paused. Run once per loop frame, before the world's ticks.
/// </summary>
sealed class ServerClockPolicy
{
    /// <summary>
    /// What the present seats asked for as a whole when the clock was last set (null: none asked), so only a change of it touches the clock.
    /// </summary>
    PlayerSeat.ClockRequest? _applied;

    /// <summary>
    /// The clock was fixed at 1x for <see cref="PlayerMode.FreeClans"/>.
    /// </summary>
    bool _fixedAtOne;

    /// <summary>
    /// Sets <paramref name="clock"/> from the present seats' requests in <paramref name="world"/> when they changed since the last call.
    /// </summary>
    public void Apply(World world, SimulationClock clock)
    {
        if (world.Players.Mode == PlayerMode.FreeClans)
        {
            FixAtOne(clock);
            return;
        }

        _fixedAtOne = false;
        var wanted = Combined(world.Players);
        if (Equals(wanted, _applied)) return;

        var previous = _applied;
        _applied = wanted;
        if (wanted is null) Release(previous, clock);
        else Set(wanted, clock);
    }

    #region Steps

    /// <summary>
    /// The slowest speed and whether any present seat holds pause, among the seats that asked; null when none has.
    /// </summary>
    static PlayerSeat.ClockRequest? Combined(PlayerRoster players)
    {
        PlayerSeat.ClockRequest? combined = null;
        foreach (var seat in players.Seats)
        {
            if (seat.Away || seat.TimeRequest is not { } request) continue;

            combined = combined is null
                ? request
                : new PlayerSeat.ClockRequest(combined.Paused || request.Paused, Math.Min(combined.Speed, request.Speed));
        }

        return combined;
    }

    /// <summary>
    /// Runs the clock at the requested speed, or pauses it (the speed kept for the resume).
    /// </summary>
    static void Set(PlayerSeat.ClockRequest wanted, SimulationClock clock)
    {
        clock.SetSpeed(wanted.Speed);
        if (wanted.Paused) clock.SetSpeed(0);
    }

    /// <summary>
    /// Nobody asks any more: a pause the seats held ends; a speed they chose stays.
    /// </summary>
    static void Release(PlayerSeat.ClockRequest? previous, SimulationClock clock)
    {
        if (previous is { Paused: true }) clock.SetSpeed(clock.LastNonZeroSpeed);
    }

    /// <summary>
    /// Puts the clock at 1x once for <see cref="PlayerMode.FreeClans"/>.
    /// </summary>
    void FixAtOne(SimulationClock clock)
    {
        if (_fixedAtOne) return;

        clock.SetSpeed(1);
        _fixedAtOne = true;
        _applied = null;
    }

    #endregion
}
