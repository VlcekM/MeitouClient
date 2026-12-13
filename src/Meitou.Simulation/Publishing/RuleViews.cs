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
    /// The seats' clock votes as last published, kept while they are the same.
    /// </summary>
    IReadOnlyList<ClockVote> _votes = [];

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
        if (!VotesChanged()) return _votes;

        List<ClockVote> votes = [];
        foreach (var (seat, request) in world.Players.ClockRequests()) votes.Add(Vote(seat, request));

        return _votes = votes;
    }

    /// <summary>
    /// Whether the present seats ask the clock for something else than the last published votes say (a paused world publishes again for it: a
    /// player who leaves stops asking).
    /// </summary>
    public bool VotesChanged()
    {
        int k = 0;
        foreach (var (seat, request) in world.Players.ClockRequests())
        {
            if (k >= _votes.Count || _votes[k] != Vote(seat, request)) return true;

            k++;
        }

        return k != _votes.Count;
    }

    /// <summary>
    /// The vote <paramref name="seat"/>'s <paramref name="request"/> stands for.
    /// </summary>
    static ClockVote Vote(Player.PlayerSeat seat, Player.PlayerSeat.ClockRequest request) =>
        new(seat.Id, request.Paused, request.Speed) { PlayerName = seat.PlayerName, Forced = request.Forced };

    /// <summary>
    /// The rules now, <paramref name="population"/>'s body options in them.
    /// </summary>
    public WorldRules Rules(Population.PopulationData? population) => _rules.Update(WorldRules.Of(world, population?.BodyOptions));
}
