using Meitou.Data.Ui;
using Meitou.Game.Title;
using Meitou.Simulation.Progression;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// Text and button assignments for the original game's parchment and painted controls.
/// </summary>
static class FaithfulArena
{
    /// <summary>
    /// Keep Close usable even if the arena is removed while the board is open.
    /// </summary>
    internal static void Bind(UiBindings b, ArenaBoard? board, ProgressionView? projects, bool admin)
    {
        Button(b, "CloseButton", "CloseButton", Loc.Tr("Close"));
        b.Text["lbTitle"] = "#eadcc6" + Loc.Tr("Arena");
        b.Text["Location"] = Loc.Tr("Arena · north of the Stephouse bar");
        if (board == null || projects == null)
        {
            b.Text["Empty"] = Loc.Tr("Disabled");
            for (int i = 0; i < 6; i++) b.Hidden.Add("Page" + i);
            HideScore(b);
            b.Hidden.UnionWith(["ArenaCommand", "Submit", "PreviousPage", "NextPage"]);
            Slots(b, "Play", 7, []);
            Slots(b, "Bout", 3, []);
            Slots(b, "Ref", 3, []);
            return;
        }

        b.Text["Heading"] = MyGuiColours.Literal(board.Title);
        b.Text["Phase"] = board.Phase;
        b.Text["Rules"] = board.Rules();
        b.Text["Count"] = Loc.Tr("Players") + "      " + board.Count;
        b.Text["Purse"] = Loc.Tr("Prize") + "      " + board.Purse;
        DrawPage(b, board);
        Ring(b, board);
        var choices = board.Choices(projects);
        Slots(b, "Play", 7, board.Called ? [] : choices);
        Slots(b, "Bout", 3, board.Called ? choices : []);
        Slots(b, "Ref", 3, admin ? board.Referee() : []);
        if (!admin)
        {
            b.Hidden.UnionWith(["ArenaCommand", "Submit"]);
            if (board.Rounds > 0)
            {
                var rounds = Enumerable.Range(1, board.Rounds)
                    .Select(n => n == board.View.Round ? "[ " + Loc.Tr("Round {1}", n) + " ]" : Loc.Tr("Round {1}", n));
                b.Text["Rounds"] = string.Join("      >      ", rounds);
            }
            return;
        }

        b.Text["Admin"] = Loc.Tr("Admin");
        b.Text["Syntax"] = Loc.Tr("Command") + "     " + board.Example;
        Button(b, "Submit", "Submit", Loc.Tr("Apply"));
    }

    /// <summary>
    /// Paged parchment board and the introductory sheet shown at an empty venue.
    /// </summary>
    static void DrawPage(UiBindings b, ArenaBoard board)
    {
        for (int i = 0; i < board.Tabs.Length; i++)
        {
            string key = "Page" + i;
            string label = board.Tabs[i];
            Button(b, key, key, board.Tab == i ? "[ " + label + " ]" : label);
        }

        if (board.Start > 0) Button(b, "PreviousPage", "PreviousPage", Loc.Tr("Previous"));
        else b.Hidden.Add("PreviousPage");
        if (board.Start + ArenaWindow.Rows < board.Total) Button(b, "NextPage", "NextPage", Loc.Tr("Next"));
        else b.Hidden.Add("NextPage");

        if (board.Guide)
        {
            for (int i = 0; i < 3; i++)
            {
                var (title, detail) = ArenaBoard.Mode(i);
                b.Text["Rank" + i * 2] = "0" + (i + 1);
                b.Text["Line" + i * 2] = title.ToUpperInvariant();
                b.Text["Line" + (i * 2 + 1)] = detail;
            }
            return;
        }

        if (board.Total == 0) b.Text["Empty"] = Loc.Tr("No entries yet.");
        else b.Text["Paging"] = board.Page;
        for (int i = 0; i < ArenaWindow.Rows && board.Start + i < board.Total; i++)
            Match(b, board, i);
    }

    /// <summary>
    /// Keep seeds and names in separate columns, escaping player-supplied colour codes.
    /// </summary>
    static void Match(UiBindings b, ArenaBoard board, int i)
    {
        var (number, left, right, seed) = board.Row(board.Start + i);
        b.Text["Rank" + i] = MyGuiColours.Literal(number);
        if (!board.Drawn)
        {
            b.Text["Line" + i] = MyGuiColours.Literal(left);
            return;
        }

        b.Text["Left" + i] = MyGuiColours.Literal(left);
        b.Text["Vs" + i] = board.Start + i == 0 ? "· VS ·" : "vs";
        b.Text["Right" + i] = MyGuiColours.Literal(right);
        b.Text["Seed" + i] = MyGuiColours.Literal(seed);
    }

    /// <summary>
    /// The called pair remains visible even when the public board is on a different page.
    /// </summary>
    static void Ring(UiBindings b, ArenaBoard board)
    {
        b.Text["Actions"] = Loc.Tr("Actions");
        if (!board.Called)
        {
            HideScore(b);
            return;
        }

        b.Text["Clock"] = board.Clock;
        for (int i = 0; i < 2; i++)
        {
            var (name, value, hp) = board.Side(i == 1);
            b.Progress["Hp" + i] = hp / 100f;
            b.Text["Fighter" + i] = MyGuiColours.Literal(name);
            b.Text["Value" + i] = value;
        }
    }

    /// <summary>
    /// Hide the tracks with the scorecard between bouts.
    /// </summary>
    static void HideScore(UiBindings b) => b.Hidden.UnionWith(["Scorecard", "Hp0", "Hp1", "Track0", "Track1"]);

    /// <summary>
    /// Bind each occupied slot to its actual action so a phase change cannot reinterpret a click on the previous frame.
    /// </summary>
    static void Slots(UiBindings b, string prefix, int count, IEnumerable<(string Key, string Text)> actions)
    {
        int i = 0;
        foreach (var (key, text) in actions) Button(b, prefix + i++, key, text);
        while (i < count) b.Hidden.Add(prefix + i++);
    }

    /// <summary>
    /// Use light text on the game's dark button skin.
    /// </summary>
    static void Button(UiBindings b, string widget, string action, string label)
    {
        FrontendScreens.Enable(b, widget);
        string ink = action switch
        {
            "leave" or "cancel" => "#efad8d",
            "join" or "ready" or "start" => "#d4df93",
            _ => "#eadcc6",
        };

        // Painted button fonts lack the separator used in the standard body font.
        b.Text[widget] = ink + label.Replace('·', '/');
        b.Actions[widget] = action;
    }
}
