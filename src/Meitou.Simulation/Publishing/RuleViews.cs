using Meitou.Simulation.Player;
using Meitou.Simulation.Session;

namespace Meitou.Simulation.Publishing;

/// <summary>
/// The clock and the rules of a world as its publish shows them (<see cref="WorldSnapshot.Clock"/>, <see cref="WorldSnapshot.Rules"/>): made again
/// each publish, the rules kept as the same object (and counted) while nothing in them changes.
/// </summary>
internal sealed class RuleViews(World world)
{
    /// <summary>
    /// The mode of a world with no host clock: running at 1x.
    /// </summary>
    static readonly ClockMode NoHostMode = new();

    /// <summary>
    /// The clock as last published, kept while it is the same.
    /// </summary>
    ClockView? _clock;

    /// <summary>
    /// The seats' clock votes as last published, each with its voter, kept while they are the same.
    /// </summary>
    IReadOnlyList<ClockVote> _votes = [];

    /// <summary>
    /// <see cref="_votes"/> as everybody is told them (<see cref="ClockView.Votes"/>): the same list, or the one without voters while
    /// <see cref="_votersHidden"/>.
    /// </summary>
    IReadOnlyList<ClockVote> _publicVotes = [];

    /// <summary>
    /// Whether the last published votes hide their voters (<see cref="PlayerRoster.ClockVotersHidden"/>).
    /// </summary>
    bool _votersHidden;

    /// <summary>
    /// The seats that see hidden voters (<see cref="PlayerSeat.SeesClockVoters"/>) as last published, in seat order.
    /// </summary>
    readonly List<int> _seers = [];

    /// <summary>
    /// Each voter's own vote as a list, by seat (<see cref="VotesSeenBy"/>); empty unless <see cref="_votersHidden"/>.
    /// </summary>
    Dictionary<int, ClockVote[]> _ownVotes = [];

    /// <summary>
    /// The rules as last published.
    /// </summary>
    readonly Kept<WorldRules> _rules = new(new WorldRules());

    /// <summary>
    /// How often the rules changed (<see cref="WorldSnapshot.RulesRevision"/>).
    /// </summary>
    public long RulesRevision => _rules.Revision;

    /// <summary>
    /// The clock of the tick the publish is of: the world's game hours and tick length, in the host's mode.
    /// </summary>
    public ClockView Clock()
    {
        var fresh = new ClockView
        {
            GameHours = world.GameHours, TickSeconds = world.TickSeconds, Mode = world.ClockMode ?? NoHostMode, Votes = Votes(),
        };

        return _clock is not null && _clock == fresh ? _clock : _clock = fresh;
    }

    /// <summary>
    /// What the present seats ask of the clock now (<see cref="ClockView.Votes"/>), the last list itself while nothing in it changed.
    /// </summary>
    IReadOnlyList<ClockVote> Votes()
    {
        if (!VotesChanged()) return _publicVotes;

        List<ClockVote> votes = [];
        foreach (var (seat, request) in world.Players.ClockRequests()) votes.Add(Vote(seat, request));

        _seers.Clear();
        foreach (var seat in world.Players.Seats)
        {
            if (seat.SeesClockVoters) _seers.Add(seat.Id);
        }

        _votersHidden = world.Players.ClockVotersHidden;
        _votes = votes;
        _ownVotes = _votersHidden ? votes.ToDictionary(static v => v.Seat, static v => new[] { v }) : [];
        return _publicVotes = _votersHidden ? ShownToAll(votes) : votes;
    }

    /// <summary>
    /// <paramref name="votes"/> as every player is told them on a server that hides who votes (<see cref="ClockVote.ShownToAll"/>): the nameless
    /// ones first, by speed, as their places in seat order would give the voters away; then the admins' in seat order, as the clock reads them.
    /// </summary>
    static List<ClockVote> ShownToAll(List<ClockVote> votes)
    {
        var shown = votes.ConvertAll(static v => v.ShownToAll);
        return
        [
            .. shown.Where(static v => v.Seat == ClockVote.HiddenSeat).OrderBy(static v => v.Speed),
            .. shown.Where(static v => v.Seat != ClockVote.HiddenSeat),
        ];
    }

    /// <summary>
    /// The last published votes whose voters <paramref name="seat"/> is told although the server hides them (<see cref="SeatView.ClockVotes"/>):
    /// all of them for an admin, its own for any other player; none on a server that hides nobody. The same list while unchanged; reads only, so
    /// distinct seats may ask in parallel.
    /// </summary>
    public IReadOnlyList<ClockVote> VotesSeenBy(PlayerSeat seat)
    {
        if (!_votersHidden) return [];
        if (seat.SeesClockVoters) return _votes;

        return _ownVotes.TryGetValue(seat.Id, out var own) ? own : [];
    }

    /// <summary>
    /// Whether the last published votes no longer say what the present seats ask the clock for, or to whom (a paused world publishes again for it:
    /// a player who leaves stops asking, one who becomes an admin sees who asks).
    /// </summary>
    public bool VotesChanged()
    {
        if (_votersHidden != world.Players.ClockVotersHidden || SeersChanged()) return true;

        int k = 0;
        foreach (var (seat, request) in world.Players.ClockRequests())
        {
            if (k >= _votes.Count || _votes[k] != Vote(seat, request)) return true;

            k++;
        }

        return k != _votes.Count;
    }

    /// <summary>
    /// Whether other seats see hidden voters now than <see cref="_seers"/>.
    /// </summary>
    bool SeersChanged()
    {
        int k = 0;
        foreach (var seat in world.Players.Seats)
        {
            if (!seat.SeesClockVoters) continue;
            if (k >= _seers.Count || _seers[k] != seat.Id) return true;

            k++;
        }

        return k != _seers.Count;
    }

    /// <summary>
    /// The vote <paramref name="seat"/>'s <paramref name="request"/> stands for.
    /// </summary>
    static ClockVote Vote(PlayerSeat seat, PlayerSeat.ClockRequest request) =>
        new(seat.Id, request.Paused, request.Speed) { PlayerName = seat.PlayerName, Forced = request.Forced };

    /// <summary>
    /// The rules now, <paramref name="population"/>'s body options in them.
    /// </summary>
    public WorldRules Rules(Population.PopulationData? population) => _rules.Update(WorldRules.Of(world, population?.BodyOptions));
}
