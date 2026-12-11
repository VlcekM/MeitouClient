using Meitou.Localisation;
using Meitou.Simulation.Player;
using Meitou.Simulation.Session;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// What the players of a shared game ask of the clock, as the speed buttons and the pause banners show it (<see cref="ClockView.Votes"/>,
/// docs/replication.md "Replica session"): how many ask for each button, who, and who holds the pause. Nothing in a game of one's own, which has no
/// votes.
/// </summary>
internal static class ClockVotes
{
    /// <summary>
    /// The speed button <paramref name="vote"/> asks for: 0 for the pause, else the button of its speed among <paramref name="speeds"/> (the play
    /// speeds, button 1 first); -1 for a speed no button holds.
    /// </summary>
    public static int ButtonOf(ClockVote vote, IReadOnlyList<double> speeds)
    {
        if (vote.Paused) return 0;

        for (int step = 0; step < speeds.Count; step++)
        {
            if (speeds[step] == vote.Speed) return step + 1;
        }

        return -1;
    }

    /// <summary>
    /// The players who ask for speed button <paramref name="button"/> (0 the pause) in <paramref name="clock"/>, in seat order.
    /// </summary>
    public static List<string> NamesAt(ClockView clock, int button) =>
    [
        .. clock.Votes
            .Where(v => ButtonOf(v, clock.Mode.Speeds) == button)
            .Select(Name)
    ];

    /// <summary>
    /// The line naming who holds the pause in <paramref name="clock"/> ("Paused by alice, bob"); null when no player does (a game of one's own, or
    /// a shared one nobody paused).
    /// </summary>
    public static string? PausedBy(ClockView clock)
    {
        var names = NamesAt(clock, 0);
        return names.Count == 0 ? null : Loc.Tr("Paused by {1}", string.Join(", ", names));
    }

    /// <summary>
    /// The tooltip line naming who asks for a speed button (<paramref name="names"/>, at least one).
    /// </summary>
    public static string AskedBy(List<string> names) => Loc.Tr("Asked for by {1}", string.Join(", ", names));

    /// <summary>
    /// The name a vote is shown by: its player's id, else its seat's number.
    /// </summary>
    static string Name(ClockVote vote) => PlayerSeat.NameOf(vote.PlayerId, vote.Seat);
}
