using Meitou.Game.Host;
using Meitou.Localisation;
using Meitou.Simulation;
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
    /// How many players ask for speed button <paramref name="button"/> (0 the pause) in <paramref name="clock"/>.
    /// </summary>
    public static int CountAt(ClockView clock, int button)
    {
        int count = 0;
        foreach (var vote in clock.Votes)
        {
            if (ButtonOf(vote, clock.Mode.Speeds) == button) count++;
        }

        return count;
    }

    /// <summary>
    /// The names of those among <paramref name="votes"/> that ask for speed button <paramref name="button"/> (0 the pause) of
    /// <paramref name="clock"/> and say whose they are, in seat order.
    /// </summary>
    static List<string> NamesAt(ClockView clock, IReadOnlyList<ClockVote> votes, int button) =>
    [
        .. votes
            .Where(v => v.Seat != ClockVote.HiddenSeat && ButtonOf(v, clock.Mode.Speeds) == button)
            .Select(static v => v.Name)
    ];

    /// <summary>
    /// The vote of <paramref name="snapshot"/>'s viewer: among those only it is told where the server hides who votes
    /// (<see cref="SeatView.ClockVotes"/>), else among everybody's; null when it asks for nothing.
    /// </summary>
    public static ClockVote? Own(WorldSnapshot snapshot) =>
        Of(snapshot.Viewer.ClockVotes, snapshot.Viewer.SeatId) ?? Of(snapshot.Clock.Votes, snapshot.Viewer.SeatId);

    /// <summary>
    /// The vote of seat <paramref name="seat"/> among <paramref name="votes"/>; null when none is.
    /// </summary>
    static ClockVote? Of(IReadOnlyList<ClockVote> votes, int seat)
    {
        foreach (var vote in votes)
        {
            if (vote.Seat == seat) return vote;
        }

        return null;
    }

    /// <summary>
    /// The line naming who holds the pause in <paramref name="clock"/> ("Paused by alice, bob"); null when no player does (a game of one's own, or
    /// a shared one nobody paused).
    /// </summary>
    public static string? PausedBy(ClockView clock)
    {
        var names = NamesAt(clock, clock.Votes, 0);
        return names.Count == 0 ? null : Loc.Tr("Paused by {1}", string.Join(", ", names));
    }

    /// <summary>
    /// The tooltip line saying who asks for speed button <paramref name="button"/>, as far as <paramref name="snapshot"/>'s viewer is told: every
    /// name, or on a server that hides them from it an admin's pause or force, else only that the viewer does; null when there is nobody to tell of.
    /// </summary>
    static string? AskedBy(WorldSnapshot snapshot, int button)
    {
        var clock = snapshot.Clock;
        var told = snapshot.Viewer.ClockVotes;
        var names = NamesAt(clock, told.Count == clock.Votes.Count ? told : clock.Votes, button);
        if (names.Count > 0) return Loc.Tr("Asked for by {1}", string.Join(", ", names));

        return Own(snapshot) is { } own && ButtonOf(own, clock.Mode.Speeds) == button ? Loc.Tr("You voted for this speed") : null;
    }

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
    /// clock or that the slowest vote counts, and the server's load), who asks for button <paramref name="button"/> as far as
    /// <paramref name="snapshot"/>'s viewer is told and, for an admin who <paramref name="mayForce"/>, how to force it; null when none.
    /// </summary>
    public static string? Tip(WorldSnapshot snapshot, int button, bool mayForce)
    {
        var clock = snapshot.Clock;
        bool ownerSet = clock.Mode.Hold == ClockHold.Operator;
        string?[] lines =
        [
            ownerSet ? Loc.Tr("The server's owner has set the speed") : ForcedBy(clock) ?? SlowestCounts(clock),
            HeldByLoad(clock),
            AskedBy(snapshot, button),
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
}
