using Meitou.Game.Host.Replica;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Replication.Hub;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The chat's join and leave notices (docs/replication.md "Chat"): each snapshot's seats (<see cref="Simulation.WorldSnapshot.Players"/>) against the last
/// ones seen. A seat that appears held, or comes back, joined; one that goes away, or is gone, left. The first snapshot of a server or of a world only
/// sets what is compared with; seat zero (the server's) and this game's own seat are never told. The words are the server's message-log notices'
/// (<see cref="SeatAnnouncer"/>).
/// </summary>
sealed class SeatPresence
{
    /// <summary>
    /// The names of the seats held at the last snapshot compared, by seat.
    /// </summary>
    readonly Dictionary<int, string> _held = [];

    /// <summary>
    /// The seats held now, filled per comparison (kept to spare an allocation).
    /// </summary>
    readonly Dictionary<int, string> _now = [];

    /// <summary>
    /// The seat list compared last (a snapshot keeps the same list while it is unchanged).
    /// </summary>
    IReadOnlyList<SeatListing>? _last;

    /// <summary>
    /// The epoch of the world <see cref="_held"/> is of (<see cref="ReplicaFrame.Epoch"/>); 0 before any.
    /// </summary>
    long _epoch;

    /// <summary>
    /// Starts over: the next snapshot only sets what is compared with.
    /// </summary>
    public void Forget()
    {
        _held.Clear();
        _last = null;
        _epoch = 0;
    }

    /// <summary>
    /// Tells <paramref name="notice"/> who joined and who left since the last snapshot compared; <paramref name="ownSeat"/> is this game's.
    /// </summary>
    public void Compare(ReplicaFrame? frame, int ownSeat, Action<string> notice)
    {
        if (frame is null || ReferenceEquals(frame.Current.Players, _last)) return;

        bool baseline = frame.Epoch != _epoch;
        _last = frame.Current.Players;
        _epoch = frame.Epoch;
        Collect(_last, ownSeat);
        if (!baseline) Tell(notice);

        _held.Clear();
        foreach (var (seat, name) in _now) _held[seat] = name;
    }

    /// <summary>
    /// Fills <see cref="_now"/> with the seats held in <paramref name="seats"/>, leaving out the server's and <paramref name="ownSeat"/>.
    /// </summary>
    void Collect(IReadOnlyList<SeatListing> seats, int ownSeat)
    {
        _now.Clear();
        foreach (var seat in seats)
        {
            if (seat.Seat == 0 || seat.Seat == ownSeat || seat.Away) continue;

            _now[seat.Seat] = seat.Name;
        }
    }

    /// <summary>
    /// The joins (held now, not before), then the leaves (held before, not now; by the name they had).
    /// </summary>
    void Tell(Action<string> notice)
    {
        foreach (var (seat, name) in _now)
        {
            if (!_held.ContainsKey(seat)) notice(SeatAnnouncer.JoinedText(name));
        }

        foreach (var (seat, name) in _held)
        {
            if (!_now.ContainsKey(seat)) notice(SeatAnnouncer.LeftText(name));
        }
    }
}
