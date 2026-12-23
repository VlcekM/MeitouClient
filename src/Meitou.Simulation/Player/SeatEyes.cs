using System.Numerics;
using Meitou.Simulation.Cadence;

namespace Meitou.Simulation.Player;

/// <summary>
/// The remote seats' views on a server, read once a tick (serial) from <see cref="PlayerSeat.ViewPosition"/> and <see cref="PlayerSeat.Reach"/>, which
/// the network layer sets from any thread, so every reader of a tick sees the same: the far cadence's near zones (<c>CadenceZones</c>) and the in-view
/// flag (<see cref="Bodies.MedicalClock.CameraSees"/>). Empty in a single player's world (docs/simulation.md "Server scaling").
/// </summary>
sealed class SeatEyes
{
    /// <summary>
    /// The seats' views with their near radii, and with their gigantic ones: the seats alone, apart from the host's camera, and filled every tick
    /// whether or not the far cadence runs, so <see cref="Sees"/> looks up the few views round a point instead of scanning them all.
    /// </summary>
    readonly ProximityGrid _nearReach = new(), _giganticReach = new();

    /// <summary>
    /// Reads the seats' views for this tick: on a server, each seat with a view (a seat away has none), with the near radii its client's renderer gave,
    /// else the world's own (<see cref="World.NearRadius"/>).
    /// </summary>
    internal void Gather(World world)
    {
        _nearReach.Clear();
        _giganticReach.Clear();

        if (world.Settings.Server is null) return;

        foreach (var seat in world.Players.Seats)
        {
            if (seat.ViewPosition is not { } at) continue;

            var reach = seat.Reach;
            _nearReach.Add(at, reach?.Near ?? world.NearRadius);
            _giganticReach.Add(at, reach?.Gigantic ?? world.GiganticNearRadius);
        }

        _nearReach.Build();
        _giganticReach.Build();
    }

    /// <summary>
    /// Whether <paramref name="at"/> is within a seat's near radius of its view (its gigantic one for a <paramref name="gigantic"/> race): where that
    /// seat's client draws such a character. Read-only, so safe from several threads between two <see cref="Gather"/>s.
    /// </summary>
    internal bool Sees(Vector3 at, bool gigantic) => (gigantic ? _giganticReach : _nearReach).Covers(at);
}
