using System.Numerics;

namespace Meitou.Simulation.Player;

/// <summary>
/// The remote seats' views on a server, read once a tick (serial) from <see cref="PlayerSeat.ViewPosition"/> and <see cref="PlayerSeat.Reach"/>, which
/// the network layer sets from any thread, so every reader of a tick sees the same: the far cadence's near zones (<c>CadenceZones</c>) and the in-view
/// flag (<see cref="Bodies.MedicalClock.CameraSees"/>). Empty in a single player's world (docs/simulation.md "Server scaling").
/// </summary>
sealed class SeatEyes
{
    /// <summary>
    /// One seat's view: where it looks and its near radii round that place, for a plain and a gigantic race.
    /// </summary>
    internal readonly record struct View(Vector3 At, float Near, float Gigantic);

    /// <summary>
    /// The views of the seats that sent one, as of the last <see cref="Gather"/>.
    /// </summary>
    readonly List<View> _views = [];

    /// <summary>
    /// The views of the seats that sent one, as of the last <see cref="Gather"/>.
    /// </summary>
    internal IReadOnlyList<View> All => _views;

    /// <summary>
    /// Reads the seats' views for this tick: on a server, each seat with a view (a seat away has none), with the near radii its client's renderer gave,
    /// else the world's own (<see cref="World.NearRadius"/>).
    /// </summary>
    internal void Gather(World world)
    {
        _views.Clear();

        if (world.Settings.Server is null) return;

        foreach (var seat in world.Players.Seats)
        {
            if (seat.ViewPosition is not { } at) continue;

            var reach = seat.Reach;
            _views.Add(new View(at, reach?.Near ?? world.NearRadius, reach?.Gigantic ?? world.GiganticNearRadius));
        }
    }

    /// <summary>
    /// Whether <paramref name="at"/> is within a seat's near radius of its view (its gigantic one for a <paramref name="gigantic"/> race): where that
    /// seat's client draws such a character.
    /// </summary>
    internal bool Sees(Vector3 at, bool gigantic)
    {
        foreach (var view in _views)
        {
            float reach = gigantic ? view.Gigantic : view.Near;
            if (Vector3.DistanceSquared(at, view.At) <= reach * reach) return true;
        }

        return false;
    }
}
