using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Publishing;

/// <summary>
/// The seat views of a world as its publish shows them (<see cref="WorldSnapshot.Viewer"/>): one for each seat, made again each publish and kept
/// as the same object while nothing in it changes.
/// </summary>
internal sealed class SeatViewCache
{
    /// <summary>
    /// The views as last published, by <see cref="PlayerSeat.Id"/>.
    /// </summary>
    readonly Dictionary<int, SeatView> _views = [];

    /// <summary>
    /// The view of <paramref name="viewer"/>'s seat now; the one last published while it is the same.
    /// </summary>
    public SeatView Of(PlayerState viewer, PopulationData? population)
    {
        var seat = viewer.Seat;
        string factionId = population?.Relations.FactionOf(seat.Faction.Index)?.Id ?? "";
        var fresh = SeatView.Of(seat, factionId);
        if (_views.TryGetValue(seat.Id, out var kept) && kept == fresh) return kept;

        return _views[seat.Id] = fresh;
    }
}
