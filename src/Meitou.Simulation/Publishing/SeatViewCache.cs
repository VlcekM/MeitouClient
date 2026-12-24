using System.Collections.Concurrent;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Publishing;

/// <summary>
/// The seat views of a world as its publish shows them (<see cref="WorldSnapshot.Viewer"/>): one for each seat, made again each publish and kept
/// as the same object while nothing in it changes. Thread-safe across distinct seats during parallel send capture.
/// </summary>
internal sealed class SeatViewCache(World world)
{
    /// <summary>
    /// The views as last published, by <see cref="PlayerSeat.Id"/>.
    /// </summary>
    readonly ConcurrentDictionary<int, SeatView> _views = [];

    /// <summary>
    /// The view of <paramref name="viewer"/>'s seat now; the one last published while it is the same.
    /// </summary>
    public SeatView Of(PlayerState viewer, PopulationData? population)
    {
        var seat = viewer.Seat;
        string factionId = population?.Relations.FactionOf(seat.Faction.Index)?.Id ?? "";
        int departedJoined = world.Departures.Any && world.Players.Mode == PlayerMode.FreeClans
            ? world.Departures.JoinedCount(world.Characters, seat)
            : 0;
        bool stayOnLeave = world.Settings.Server is { } server && population is not null
            && world.Departures.WillStayOnLeave(world, population, server, seat);

        _views.TryGetValue(seat.Id, out var kept);
        var resolved = SeatView.OfOrKeep(seat, factionId, world.Players, world.Tick, departedJoined, stayOnLeave, kept);
        if (ReferenceEquals(resolved, kept)) return kept!;

        return _views[seat.Id] = resolved;
    }
}
