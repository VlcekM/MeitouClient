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
    internal static void Bind(UiBindings b, ArenaWindow window, ArenaBoard? board, ProgressionView? projects, bool admin)
    {
        Button(b, "CloseButton", "CloseButton", Loc.Tr("Close"));
        b.Text["lbTitle"] = "#eadcc6" + Loc.Tr("Arena");
        b.Text["Location"] = MyGuiColours.Literal(window.Status.Text);
        if (board == null || projects == null)
        {
            b.Text["Heading"] = Loc.Tr("Disabled");
            b.Hidden.UnionWith(["PublicBoard", "Editor", "Hub"]);
            return;
        }

        Button(b, "Hub", "Hub", Loc.Tr("Hub contributions"));
        b.Text["Heading"] = MyGuiColours.Literal(board.Title);
        b.Text["Phase"] = board.Phase;
        b.Text["Rules"] = board.Rules();
        b.Text["Count"] = Loc.Tr("Players") + "      " + board.Count;
        b.Text["Purse"] = Loc.Tr("Prize") + "      " + board.Purse;
        if (window.Form is { } form)
        {
            b.Hidden.Add("PublicBoard");
            Editor(b, form);
            return;
        }

        b.Hidden.Add("Editor");
        DrawPage(b, board);
        b.Text["Actions"] = MyGuiColours.Literal(window.Caption(projects));
        Ring(b, board);
        var choices = board.Choices(projects);
        Slots(b, "Play", 6, board.Called ? [] : choices);
        Slots(b, "Bout", 3, board.Called ? choices : []);
        Slots(b, "Ref", 7, admin ? board.Referee() : []);
        if (admin)
        {
            b.Text["Admin"] = Loc.Tr("Admin") + (board.Pit.First > 0 ? "   /   " + ArenaBoard.Label(board.Pit.Number) : "");
            if (board.View.Phase == "open" && board.View.Roster.Length < 2)
                b.Text["StartHint"] = Loc.Tr("Add at least two fighters to start");
        }
        else if (board.Rounds > 0)
        {
            var rounds = Enumerable.Range(1, board.Rounds)
                .Select(n => n == board.View.Round ? "[ " + Loc.Tr("Round {1}", n) + " ]" : Loc.Tr("Round {1}", n));
            b.Text["Rounds"] = string.Join("      >      ", rounds);
        }
    }

    /// <summary>
    /// Only expose controls for the active operation. A selector and an edit never share the hit area.
    /// </summary>
    static void Editor(UiBindings b, ArenaForm form)
    {
        b.Text["Operation"] = form.Title;
        for (int i = 0; i < ArenaForm.Rows; i++)
        {
            var field = i < form.Fields.Length ? form.Fields[i] : null;
            if (field != null) b.Text["Caption" + i] = field.Label;
            if (field?.Choice is { } choice)
            {
                b.Hidden.Add("Field" + i);
                Button(b, "Less" + i, "Less" + i, "<");
                Button(b, "More" + i, "More" + i, ">");
                b.Text["Choice" + i] = MyGuiColours.Literal(choice);
            }
            else
            {
                b.Hidden.UnionWith(["Less" + i, "More" + i, "Choice" + i]);
                if (field == null) b.Hidden.Add("Field" + i);
            }
        }

        Button(b, "Back", "Back", Loc.Tr("Cancel"));
        Button(b, "Submit", "Submit", Loc.Tr("Apply"));
        bool invalid = form.Command() == null;
        if (invalid) b.Disabled.Add("Submit");
        b.Text["Hint"] = form.Guidance(invalid);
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

        if (board.Total == 0) b.Text["Empty"] = board.Empty;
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
        int index = board.Start + i;
        string pit = board.Versus(index);
        b.Text["Vs" + i] = board.Selected(index) ? "[ " + pit + " ]" : pit;
        b.Text["Right" + i] = MyGuiColours.Literal(right);
        b.Text["Seed" + i] = MyGuiColours.Literal(seed);
    }

    /// <summary>
    /// The called pair remains visible even when the public board is on a different page.
    /// </summary>
    static void Ring(UiBindings b, ArenaBoard board)
    {
        for (int i = 0; i < HubArena.MaxPits; i++)
        {
            string widget = "Court" + i;
            if (i >= board.View.Pits.Length)
            {
                b.Hidden.Add(widget);
                continue;
            }

            var pit = board.View.Pits[i];
            string text = pit.Number == board.Pit.Number ? "[" + pit.Number + "]" : pit.Number.ToString();
            Button(b, widget, "Pit" + pit.Number, text);
        }

        Button(b, "ViewPit", "ViewPit", Loc.Tr("View pit {1}", board.Pit.Number));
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
            "leave" or "unregister" or "cancel" => "#efad8d",
            "join" or "ready" or "start" => "#d4df93",
            _ => "#eadcc6",
        };

        b.Text[widget] = ink + label;
        b.Actions[widget] = action;
    }
}
