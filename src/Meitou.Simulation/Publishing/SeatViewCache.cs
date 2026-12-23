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
        var fresh = SeatView.Of(seat, factionId, world.Players, world.Tick);
        if (world.Departures.Any && world.Players.Mode == PlayerMode.FreeClans)
            fresh = fresh with { DepartedJoined = world.Departures.JoinedCount(world.Characters, seat) };
        if (world.Settings.Server is { } server && population is not null
            && world.Departures.WillStayOnLeave(world, population, server, seat))
        {
            fresh = fresh with { CharactersStayOnLeave = true };
        }

        if (!_views.TryGetValue(seat.Id, out var kept)) return _views[seat.Id] = fresh;

        // The invitations are a list, so a made-again list equal to the kept one is the kept one for the record's comparison.
        if (kept.Invites.SequenceEqual(fresh.Invites)) fresh = fresh with { Invites = kept.Invites };
        if (kept.PropertyOffers.SequenceEqual(fresh.PropertyOffers)) fresh = fresh with { PropertyOffers = kept.PropertyOffers };
        if (kept.PeaceOffers.SequenceEqual(fresh.PeaceOffers)) fresh = fresh with { PeaceOffers = kept.PeaceOffers };
        if (kept.CarryOffers.SequenceEqual(fresh.CarryOffers)) fresh = fresh with { CarryOffers = kept.CarryOffers };
        if (kept.CoalitionInvites.SequenceEqual(fresh.CoalitionInvites)) fresh = fresh with { CoalitionInvites = kept.CoalitionInvites };
        if (kept.CoalitionInvitesSent.SequenceEqual(fresh.CoalitionInvitesSent))
            fresh = fresh with { CoalitionInvitesSent = kept.CoalitionInvitesSent };
        if (kept.WarProposals.SequenceEqual(fresh.WarProposals)) fresh = fresh with { WarProposals = kept.WarProposals };
        if (kept.WarPeaceOffers.SequenceEqual(fresh.WarPeaceOffers)) fresh = fresh with { WarPeaceOffers = kept.WarPeaceOffers };
        if (kept.WarJoinRequests.SequenceEqual(fresh.WarJoinRequests)) fresh = fresh with { WarJoinRequests = kept.WarJoinRequests };

        return kept == fresh ? kept : _views[seat.Id] = fresh;
    }
}
