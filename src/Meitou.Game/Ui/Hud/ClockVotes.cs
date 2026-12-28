using Meitou.Game.Host;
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
    /// The speed button an admin forces in <paramref name="clock"/> (<see cref="ClockVote.Forced"/>; 0 the pause), -1 when none does, as the clock
    /// follows the first admin's.
    /// </summary>
    public static int ForcedButton(ClockView clock) =>
        Forced(clock) is { } vote ? ButtonOf(vote, clock.Mode.Speeds) : -1;

    /// <summary>
    /// The tooltip line naming the admin who forces the clock in <paramref name="clock"/>; null when none does.
    /// </summary>
    public static string? ForcedBy(ClockView clock) =>
        Forced(clock) is { } vote ? Loc.Tr("Speed forced by admin {1}", vote.Name) : null;

    /// <summary>
    /// The tooltip line saying that the slowest vote counts (<see cref="ServerClockPolicy"/>); null while the players agree.
    /// </summary>
    static string? SlowestCounts(ClockView clock)
    {
        foreach (var vote in clock.Votes)
        {
            if (vote.Speed != clock.Votes[0].Speed) return Loc.Tr("The slowest speed asked for counts");
        }

        return null;
    }

    /// <summary>
    /// The tooltip line saying that the server runs slower than asked because of its load (<see cref="LoadSpeedLimit"/>); null when it does not.
    /// </summary>
    static string? HeldByLoad(ClockView clock) =>
        clock is { IsPaused: false, Mode: { Hold: ClockHold.Load, Speed: var runs } }
            ? Loc.Tr("The server is too busy to run faster than {1}x", runs)
            : null;

    /// <summary>
    /// A speed button's tooltip lines: what sets the speed (on every button: the server's operator over everybody, else the admin who forces the
    /// clock or that the slowest vote counts, and the server's load), who asks for it (<paramref name="voters"/>) and, for an admin who
    /// <paramref name="mayForce"/>, how to force it; null when none.
    /// </summary>
    public static string? Tip(ClockView clock, List<string> voters, bool mayForce)
    {
        bool ownerSet = clock.Mode.Hold == ClockHold.Operator;
        string?[] lines =
        [
            ownerSet ? Loc.Tr("The server's owner has set the speed") : ForcedBy(clock) ?? SlowestCounts(clock),
            HeldByLoad(clock),
            voters.Count > 0 ? AskedBy(voters) : null,
            mayForce ? Loc.Tr("Shift+click: force it for everyone (again to release)") : null
        ];
        var shown = lines.OfType<string>().ToList();
        return shown.Count == 0 ? null : string.Join("\n", shown);
    }

    /// <summary>
    /// The first admin's forced vote in <paramref name="clock"/>, the one the server's clock follows; null when none.
    /// </summary>
    static ClockVote? Forced(ClockView clock)
    {
        foreach (var vote in clock.Votes)
        {
            if (vote.Forced) return vote;
        }

        return null;
    }

    /// <summary>
    /// The name a vote is shown by: its player's id, else its seat's number.
    /// </summary>
    static string Name(ClockVote vote) => vote.Name;
}
