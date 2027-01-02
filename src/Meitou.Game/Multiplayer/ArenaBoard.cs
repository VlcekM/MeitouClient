using Meitou.Data.Ui;
using Meitou.Simulation.Progression;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// One page of the arena, including the same available actions, matchup order and referee permissions in both interfaces.
/// </summary>
sealed class ArenaBoard(ArenaView view, ArenaPitView pit, int tab, int offset)
{
    #region Event

    /// <summary>
    /// The Stephouse bar only opens at tier II. Point the first visitors to the pass itself.
    /// </summary>
    internal static string Location(ProgressionView? projects) => projects?.Tier == HubArena.First
        ? Loc.Tr("Arena / The Hub's north pass")
        : Loc.Tr("Arena / north of the Stephouse bar");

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
    internal string Purse => HubWindow.Cats(view.Prize);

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
        "paused" => Loc.Tr("Paused") + "  /  " + Loc.Tr("Round {1}", view.Round),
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

        return mode + "  /  " + view.Seconds + " s  /  " + draw + "  /  " + (view.BestOfThree ? "BO3" : "BO1")
            + (view.ClanLimit > 0 ? "   /   " + Loc.Tr("Clan") + " ≤ " + view.ClanLimit : "")
            + (view.Start > 0 ? "   /   " + Time(view.Deadline) + " → " + Time(view.Start) + " UTC" : "");
    }

    /// <summary>
    /// Convert a UTC timestamp to a compact month, day and time.
    /// </summary>
    static string Time(long seconds) => seconds == 0 ? "—" : DateTimeOffset.FromUnixTimeSeconds(seconds).ToString("MM-dd HH:mm");

    /// <summary>
    /// The court being watched and refereed.
    /// </summary>
    internal ArenaPitView Pit => pit;

    /// <summary>
    /// A court selector always shows the physical number, even with missing plots.
    /// </summary>
    internal static string Label(int number) => Loc.Tr("Pit {1}", number);

    /// <summary>
    /// Identify the selected pit's row independently of the order in which earlier bouts finished.
    /// </summary>
    internal bool Selected(int index) => Drawn && view.Pairs[index * 2] == pit.First;

    /// <summary>
    /// Show which court is calling this pair. Unassigned pairs wait their turn.
    /// </summary>
    internal string Versus(int index)
    {
        int first = view.Pairs[index * 2];
        var assigned = view.Pits.FirstOrDefault(p => p.First == first);
        return assigned == null ? "VS" : Label(assigned.Number);
    }

    /// <summary>
    /// Temporary health applies only to a bout in the ring.
    /// </summary>
    internal bool Live => pit.Left.Length > 0;

    /// <summary>
    /// The bout underway or the pair called to this pit.
    /// </summary>
    internal bool Called => Live || pit.First > 0;

    /// <summary>
    /// Side of the live score or check-in card. A check belongs to the called pair only.
    /// </summary>
    internal (string Name, string Value, int Hp) Side(bool right)
    {
        if (Live)
            return right ? (Display(pit.Right), pit.RightHp.ToString(), pit.RightHp) : (Display(pit.Left), pit.LeftHp.ToString(), pit.LeftHp);

        int side = right ? 1 : 0;
        bool ready = (pit.Ready & 1 << side) != 0;
        return (Fighter(right ? pit.Second : pit.First), ready ? Loc.Tr("Ready") : Loc.Tr("Waiting"), ready ? 100 : 0);
    }

    /// <summary>
    /// Bout clock and best-of-three score.
    /// </summary>
    internal string Clock => (Live ? pit.Remaining + " s" : Loc.Tr("Waiting"))
        + (pit.First > 0 && view.LeftWins + view.RightWins > 0 ? "    " + view.LeftWins + " – " + view.RightWins : "");

    #endregion

    #region Board

    /// <summary>
    /// Numeric bracket slot labels, distinct from house fighter names.
    /// </summary>
    static string Seed(int n) => n > 0 ? "#" + n : "—";

    /// <summary>
    /// Older saves can include dotted labels in stored results, NPC names and champion records.
    /// </summary>
    internal static string Display(string text) => text.Replace(" · ", " / ", StringComparison.Ordinal);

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
    /// Only a seeded draw shows pairs. Registration has its own Players tab.
    /// </summary>
    internal bool Drawn => tab == 0 && view.Pairs.Length >= 2;

    /// <summary>
    /// Number of exposed rows before paging.
    /// </summary>
    internal int Total => tab switch
    {
        0 => view.Pairs.Length / 2,
        5 => pit.Waiting,
        _ => Entries.Length,
    };

    /// <summary>
    /// The public queue is grouped by physical pit. Only display the waiting players in the selected pit.
    /// </summary>
    int QueueStart
    {
        get
        {
            int start = 0;
            foreach (var other in view.Pits)
            {
                if (other.Number == pit.Number) break;

                start += other.Waiting;
            }

            return start;
        }
    }

    /// <summary>
    /// Unformatted rows in server order.
    /// </summary>
    string[] Entries => tab switch
    {
        0 => [],
        1 => view.Roster,
        2 => view.Results,
        3 => view.Standings,
        4 => view.Champions,
        _ => view.Queue,
    };

    /// <summary>
    /// Each empty page names the selected view.
    /// </summary>
    internal string Empty => tab == 0 && view.Phase == "open"
        ? Loc.Tr("The bracket appears when the tournament starts")
        : Tabs[tab] + "   /   " + Loc.Tr("No entries yet.").TrimEnd('.', '。');

    /// <summary>
    /// Empty bracket doubles as the venue guide.
    /// </summary>
    internal bool Guide => tab == 0 && view.Phase == "closed" && Total == 0;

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
    string Fighter(int number) => number < 1 || number > view.Roster.Length ? "—" : Display(view.Roster[number - 1]);

    /// <summary>
    /// Names, seeds or standings for one row. Newest results come first.
    /// </summary>
    internal (string Number, string Left, string Right, string Seed) Row(int index)
    {
        if (!Drawn)
        {
            int source = tab switch
            {
                2 => Total - 1 - index,
                5 => QueueStart + index,
                _ => index,
            };
            return ((index + 1).ToString(), Display(Entries[source]), "", "");
        }

        int a = view.Pairs[index * 2], b = view.Pairs[index * 2 + 1];
        return (Seed(a), Fighter(a), Fighter(b), Seed(b));
    }

    /// <summary>
    /// Explain available modes before the first registration.
    /// </summary>
    internal static (string Title, string Detail) Mode(int index)
    {
        var (title, detail) = index switch
        {
            0 => (Loc.Tr("Sparring"), Loc.Tr("Invite a nearby fighter to spar in the ring.")),
            1 => (Loc.Tr("Ranked 1v1"), Loc.Tr("Queue for a duel or challenge an NPC.")),
            _ => (Loc.Tr("Tournament"), Loc.Tr("Enter with one fighter and check in when called.")),
        };

        return (title, detail.TrimEnd('.', '。'));
    }

    #endregion

    #region Controls

    /// <summary>
    /// The draw and registration deadline both close signups.
    /// </summary>
    bool Accepting
    {
        get
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            return view.Phase == "open" && view.Roster.Length < view.Capacity
                && (view.Deadline == 0 || now < view.Deadline) && (view.Start == 0 || now < view.Start);
        }
    }

    /// <summary>
    /// Public actions belong to the viewer's account, even if a different fighter is selected.
    /// </summary>
    internal IEnumerable<(string Key, string Text)> Choices(ProgressionView projects)
    {
        bool casual = view.Phase is "closed" or "open";
        int number = projects.ArenaNumber;
        int side = number <= 0 || casual || pit.Second == 0 ? -1
            : pit.First == number ? 0
            : pit.Second == number ? 1
            : -1;
        if (Accepting && number == 0 && !projects.ArenaFighting) yield return ("join", Loc.Tr("Join tournament"));
        if (view.Phase == "running" && !Live && side >= 0 && (pit.Ready & 1 << side) == 0)
            yield return ("ready", Loc.Tr("Ready"));

        if (casual && !projects.ArenaQueued && !projects.ArenaFighting)
            yield return ("queue", Loc.Tr("Ranked 1v1") + (pit.Waiting == 0 ? "" : "   /   " + Loc.Tr("Queue") + " " + pit.Waiting));
        if (casual && !Live && !projects.ArenaQueued && !projects.ArenaFighting)
        {
            yield return ("spar", Loc.Tr("Offer to spar"));
            for (int i = 1; i <= 3; i++)
            {
                string prize = (projects.HouseWins & 1 << i) == 0 ? HubWindow.Cats(ArenaDirector.HousePrize(i)) : Loc.Tr("Completed");
                if (projects.HouseWait > 0) prize = projects.HouseWait + " s";
                yield return (i.ToString(), "NPC " + i + "    /    " + prize);
            }
        }

        if (projects.ArenaQueued) yield return ("unqueue", Loc.Tr("Leave queue"));
        if (view.Phase == "open" && number > 0) yield return ("unregister", Loc.Tr("Leave tournament"));
        if (projects.ArenaFighting && projects.ArenaPit == pit.Number || side >= 0) yield return ("leave", Loc.Tr("Concede"));
    }

    /// <summary>
    /// Keep the viewer's registration number visible after joining.
    /// </summary>
    internal static string Membership(ProgressionView projects)
    {
        string entry = projects.ArenaNumber > 0 ? Loc.Tr("Registered") + " #" + projects.ArenaNumber : "";
        if (!projects.ArenaQueued) return entry;

        return entry.Length == 0 ? Loc.Tr("Queued") : entry + "   /   " + Loc.Tr("Queued");
    }

    /// <summary>
    /// The referee row for the current phase.
    /// </summary>
    internal IEnumerable<(string Key, string Text)> Referee()
    {
        if (view.Phase == "closed")
        {
            yield return ("create", Loc.Tr("Create tournament"));
            yield break;
        }

        if (view.Phase == "open")
        {
            yield return ("start", Loc.Tr("Start"));
            yield return ("rules", Loc.Tr("Rules"));
            yield return ("schedule", Loc.Tr("Schedule"));
            if (Accepting) yield return ("npc", Loc.Tr("Add NPCs"));
            if (view.Roster.Length >= 2) yield return ("swap", Loc.Tr("Swap"));
            if (view.Roster.Length > 0) yield return ("remove", Loc.Tr("Remove"));
        }
        else
        {
            if (view.Phase == "running") yield return ("pause", Loc.Tr("Pause"));
            if (view.Phase == "paused") yield return ("resume", Loc.Tr("Resume"));
            if (pit.First > 0 && pit.Second > 0)
            {
                yield return ("replay", Loc.Tr("Replay"));
                yield return ("win", Loc.Tr("Award win"));
                yield return ("dq", Loc.Tr("Disqualify"));
            }
        }

        yield return ("cancel", Loc.Tr("Cancel"));
    }

    #endregion
}
