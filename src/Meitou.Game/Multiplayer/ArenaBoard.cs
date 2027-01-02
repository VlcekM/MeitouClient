using Meitou.Data.Ui;
using Meitou.Simulation.Progression;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// One page of the arena, including the same available actions, matchup order and referee permissions in both interfaces.
/// </summary>
sealed class ArenaBoard(ArenaView view, int tab, int offset)
{
    #region Event

    /// <summary>
    /// The Stephouse bar only opens at tier II. Point the first visitors to the pass itself.
    /// </summary>
    internal static string Location(ProgressionView? projects) => projects?.Tier == HubArena.First
        ? Loc.Tr("Arena · The Hub's north pass")
        : Loc.Tr("Arena · north of the Stephouse bar");

    /// <summary>
    /// The public server snapshot. All names remain plain text until the paint boundary.
    /// </summary>
    internal ArenaView View => view;

    /// <summary>
    /// Announced name, or the default heading between tournaments.
    /// </summary>
    internal string Title => view.Name.Length == 0 ? Loc.Tr("Tournament") : view.Name;

    /// <summary>
    /// Registration count against the configured capacity.
    /// </summary>
    internal string Count => view.Roster.Length + " / " + view.Capacity;

    /// <summary>
    /// First place payout.
    /// </summary>
    internal string Purse => "c. " + HubWindow.Number(view.Prize);

    /// <summary>
    /// Number of elimination rounds, including a round with byes.
    /// </summary>
    internal int Rounds => view.Round > 0 ? (int)Math.Ceiling(Math.Log2(Math.Max(2, view.Roster.Length))) : 0;

    /// <summary>
    /// Public phase including the round after seeding.
    /// </summary>
    internal string Phase => view.Phase switch
    {
        "open" => Loc.Tr("Open"),
        "running" => Loc.Tr("Round {1}", view.Round),
        "paused" => Loc.Tr("Paused") + "  ·  " + Loc.Tr("Round {1}", view.Round),
        _ => Loc.Tr("Closed"),
    };

    /// <summary>
    /// Tournament rules and optional schedule.
    /// </summary>
    internal string Rules()
    {
        string mode = view.Unarmed ? Loc.Tr("Unarmed") : Loc.Tr("Melee");
        string draw = view.Draw switch
        {
            "manual" => Loc.Tr("Manual"),
            "seeded" => Loc.Tr("Seeded"),
            _ => Loc.Tr("Random"),
        };

        return mode + "  ·  " + view.Seconds + " s  ·  " + draw + "  ·  " + (view.BestOfThree ? "BO3" : "BO1")
            + (view.ClanLimit > 0 ? "   ·   " + Loc.Tr("Clan") + " ≤ " + view.ClanLimit : "")
            + (view.Start > 0 ? "   ·   " + Time(view.Deadline) + " → " + Time(view.Start) + " UTC" : "");
    }

    /// <summary>
    /// Convert a UTC timestamp to a compact month, day and time.
    /// </summary>
    static string Time(long seconds) => seconds == 0 ? "—" : DateTimeOffset.FromUnixTimeSeconds(seconds).ToString("MM-dd HH:mm");

    /// <summary>
    /// Temporary health applies only to a bout in the ring.
    /// </summary>
    internal bool Live => view.Left.Length > 0;

    /// <summary>
    /// The bout underway or the first pair called to the ring.
    /// </summary>
    internal bool Called => Live || view.Pairs.Length >= 2;

    /// <summary>
    /// Side of the live score or check-in card. A check belongs to the called pair only.
    /// </summary>
    internal (string Name, string Value, int Hp) Side(bool right)
    {
        if (Live)
            return right ? (view.Right, view.RightHp.ToString(), view.RightHp) : (view.Left, view.LeftHp.ToString(), view.LeftHp);

        int side = right ? 1 : 0;
        bool ready = (view.Ready & 1 << side) != 0;
        return (Fighter(view.Pairs[side]), ready ? Loc.Tr("Ready") : Loc.Tr("Waiting"), ready ? 100 : 0);
    }

    /// <summary>
    /// Bout clock and best-of-three score.
    /// </summary>
    internal string Clock => (Live ? view.Remaining + " s" : Loc.Tr("Waiting"))
        + (view.LeftWins + view.RightWins > 0 ? "    " + view.LeftWins + " – " + view.RightWins : "");

    #endregion

    #region Board

    /// <summary>
    /// Numeric bracket slot labels, distinct from house fighter names.
    /// </summary>
    static string Seed(int n) => n > 0 ? "#" + n : "—";

    /// <summary>
    /// The same tab indices are used by both HUDs.
    /// </summary>
    internal string[] Tabs { get; } =
        [Loc.Tr("Bracket"), Loc.Tr("Players"), Loc.Tr("Results"), Loc.Tr("Rankings"), Loc.Tr("Champions"), Loc.Tr("Queue")];

    /// <summary>
    /// Active tab.
    /// </summary>
    internal int Tab => tab;

    /// <summary>
    /// Show the registration list before seeding, and past results after the final.
    /// </summary>
    internal bool Drawn => tab == 0 && view.Pairs.Length >= 2;

    /// <summary>
    /// Source for pages other than a live bracket.
    /// </summary>
    int List => tab == 0 ? (view.Phase == "open" ? 1 : 2) : tab;

    /// <summary>
    /// Number of exposed rows before paging.
    /// </summary>
    internal int Total => Drawn ? view.Pairs.Length / 2 : Entries.Length;

    /// <summary>
    /// Unformatted rows in server order.
    /// </summary>
    string[] Entries => List switch
    {
        1 => view.Roster,
        2 => view.Results,
        3 => view.Standings,
        4 => view.Champions,
        _ => view.Queue,
    };

    /// <summary>
    /// Empty bracket doubles as the venue guide.
    /// </summary>
    internal bool Guide => tab == 0 && Total == 0;

    /// <summary>
    /// Keep a valid page when the active round advances.
    /// </summary>
    internal int Start => offset >= Total ? 0 : offset;

    /// <summary>
    /// Current page and total page count.
    /// </summary>
    internal string Page => (Start / ArenaWindow.Rows + 1) + " / " + Math.Max(1, (Total + ArenaWindow.Rows - 1) / ArenaWindow.Rows);

    /// <summary>
    /// Roster numbers are one-based and stay stable throughout the draw.
    /// </summary>
    string Fighter(int number) => number < 1 || number > view.Roster.Length ? "—" : view.Roster[number - 1];

    /// <summary>
    /// Names, seeds or standings for one row. Newest results come first.
    /// </summary>
    internal (string Number, string Left, string Right, string Seed) Row(int index)
    {
        if (!Drawn)
        {
            int source = List == 2 ? Total - 1 - index : index;
            return ((index + 1).ToString(), Entries[source], "", "");
        }

        int a = view.Pairs[index * 2], b = view.Pairs[index * 2 + 1];
        return (Seed(a), Fighter(a), Fighter(b), Seed(b));
    }

    /// <summary>
    /// Explain available modes before the first registration.
    /// </summary>
    internal static (string Title, string Detail) Mode(int index) => index switch
    {
        0 => (Loc.Tr("Sparring"), Loc.Tr("Invite a nearby fighter to spar in the ring.")),
        1 => (Loc.Tr("Ranked 1v1"), Loc.Tr("Queue for a duel or challenge an NPC.")),
        _ => (Loc.Tr("Tournament"), Loc.Tr("Enter with one fighter and check in when called.")),
    };

    #endregion

    #region Controls

    /// <summary>
    /// Public actions in display order. Drop unavailable actions without leaving gaps.
    /// </summary>
    internal IEnumerable<(string Key, string Text)> Choices(ProgressionView projects)
    {
        bool casual = view.Phase is "closed" or "open";
        bool before = view.Deadline == 0 || DateTimeOffset.UtcNow.ToUnixTimeSeconds() < view.Deadline;
        if (view.Phase == "open" && view.Roster.Length < view.Capacity && before) yield return ("join", Loc.Tr("Join"));
        if (view.Phase == "running" && !Live) yield return ("ready", Loc.Tr("Ready"));
        if (casual) yield return ("queue", Loc.Tr("Ranked 1v1"));
        if (casual && !Live)
        {
            yield return ("spar", Loc.Tr("Offer to spar"));
            for (int i = 1; i <= 3; i++)
            {
                string prize = (projects.HouseWins & 1 << i) == 0 ? "c. " + HubWindow.Number(ArenaDirector.HousePrize(i)) : "✓";
                if (projects.HouseWait > 0) prize = projects.HouseWait + " s";
                yield return (i.ToString(), "NPC " + i + "    ·    " + prize);
            }
        }

        yield return ("leave", Loc.Tr("Leave"));
    }

    /// <summary>
    /// Contextual command example for the referee field.
    /// </summary>
    internal string Example => view.Phase switch
    {
        "closed" => "create 64 25000 North Pass Open",
        "open" => "rules 180 2 melee 3",
        _ => "win 1 decision",
    };

    /// <summary>
    /// The referee row for the current phase.
    /// </summary>
    internal IEnumerable<(string Key, string Text)> Referee()
    {
        if (view.Phase == "closed")
        {
            yield return ("create", Loc.Tr("Create") + " 64");
            yield break;
        }

        if (view.Phase == "open") yield return ("start", Loc.Tr("Start"));
        else
        {
            if (view.Phase == "running") yield return ("pause", Loc.Tr("Pause"));
            if (view.Phase == "paused") yield return ("resume", Loc.Tr("Resume"));
            yield return ("replay", Loc.Tr("Replay"));
        }

        yield return ("cancel", Loc.Tr("Cancel"));
    }

    #endregion
}
