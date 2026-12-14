using Meitou.Game.Host.Replica;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Replication.Hub;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The chat's join and leave notices (docs/replication.md "Join and leave"): each snapshot's seats (<see cref="Simulation.WorldSnapshot.Players"/>) against
/// the last ones seen. A seat that appears held, or comes back, joined; one that goes away, or is gone, left. The first snapshot of a server or of a world
/// only sets what is compared with, and seat zero (the server's) is never told. This game's own seat joined when it first shows held on a connection (a
/// load does not tell it again) and left when that connection closes or another replaces it. The words come from <see cref="SeatAnnouncer"/>.
/// </summary>
sealed class SeatPresence
{
    /// <summary>
    /// The names of the other seats held at the last snapshot compared, by seat.
    /// </summary>
    readonly Dictionary<int, string> _held = [];

    /// <summary>
    /// The other seats held now, filled per comparison (kept to spare an allocation).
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
    /// The connection compared; null when none.
    /// </summary>
    ReplicaConnection? _connection;

    /// <summary>
    /// The own seat's name once its join was told on <see cref="_connection"/>; null before, and after its leave was told.
    /// </summary>
    string? _own;

    /// <summary>
    /// Whether the own seat's join was told on the connection compared, and not yet its leave.
    /// </summary>
    public bool OwnJoined => _own is not null;

    /// <summary>
    /// Starts over: the next snapshot only sets what is compared with, and the own seat is told again.
    /// </summary>
    public void Forget()
    {
        _held.Clear();
        _last = null;
        _epoch = 0;
        _connection = null;
        _own = null;
    }

    /// <summary>
    /// Tells <paramref name="notice"/> who joined and who left since the last snapshot of <paramref name="connection"/> compared.
    /// </summary>
    public void Compare(ReplicaConnection? connection, Action<string> notice)
    {
        if (!ReferenceEquals(connection, _connection)) Switch(connection, notice);
        if (connection is null) return;

        if (connection.State != LinkState.Seated)
        {
            TellOwnLeft(notice);
            return;
        }

        if (connection.Latest is not { } frame || ReferenceEquals(frame.Current.Players, _last)) return;

        CompareFrame(frame, connection.Welcome?.Seat ?? -1, notice);
    }

    /// <summary>
    /// Another connection (or none): the own seat left the one before, and the next snapshot only sets what is compared with.
    /// </summary>
    void Switch(ReplicaConnection? connection, Action<string> notice)
    {
        TellOwnLeft(notice);
        Forget();
        _connection = connection;
    }

    /// <summary>
    /// A snapshot's seats against the last: the others' joins and leaves (unless it is the first of its world), then the own seat's join.
    /// </summary>
    void CompareFrame(ReplicaFrame frame, int ownSeat, Action<string> notice)
    {
        bool baseline = frame.Epoch != _epoch;
        _last = frame.Current.Players;
        _epoch = frame.Epoch;
        Collect(_last, ownSeat);
        if (!baseline) Tell(notice);

        _held.Clear();
        foreach (var (seat, name) in _now) _held[seat] = name;

        TellOwnJoined(_last, ownSeat, notice);
    }

    /// <summary>
    /// Fills <see cref="_now"/> with the other seats held in <paramref name="seats"/>, leaving out the server's and <paramref name="ownSeat"/>.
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

    /// <summary>
    /// The own seat's join, once per connection: when <paramref name="ownSeat"/> first shows held in <paramref name="seats"/>.
    /// </summary>
    void TellOwnJoined(IReadOnlyList<SeatListing> seats, int ownSeat, Action<string> notice)
    {
        if (_own is not null || HeldName(seats, ownSeat) is not { } name) return;

        _own = name;
        notice(SeatAnnouncer.JoinedText(_own));
    }

    /// <summary>
    /// The name of seat <paramref name="seat"/> while it is held (not away) in <paramref name="seats"/>; null when it is not, and for the server's
    /// seat or none.
    /// </summary>
    internal static string? HeldName(IReadOnlyList<SeatListing> seats, int seat)
    {
        if (seat <= 0) return null;

        foreach (var listing in seats)
        {
            if (listing.Seat == seat && !listing.Away) return listing.Name;
        }

        return null;
    }

    /// <summary>
    /// The own seat's leave, when its join was told.
    /// </summary>
    void TellOwnLeft(Action<string> notice)
    {
        if (_own is null) return;

        notice(SeatAnnouncer.LeftText(_own));
        _own = null;
    }
}
