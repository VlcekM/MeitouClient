using Meitou.Data.Ui;
using Meitou.Game.Host;
using Meitou.Game.Title;
using Meitou.Game.Ui;
using Meitou.Online;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// Guided private request. Keep diagnostic context separate from the player's thousand-character description.
/// </summary>
sealed class TicketRequest(PlayerInterface player)
{
    /// <summary>
    /// A category determines the prompt and the metadata sent to the server.
    /// </summary>
    static readonly string[] Categories = ["CharacterButton", "ItemsButton", "BuildingButton", "PlayerButton", "PerformanceButton", "OtherButton"];

    /// <summary>
    /// No default category.
    /// </summary>
    string? _selected;

    /// <summary>
    /// Forget the previous selection when leaving the inbox or starting a different request.
    /// </summary>
    internal void Reset() => _selected = null;

    /// <summary>
    /// Category is independent of the free text, so filler cannot pass on the strength of the category.
    /// </summary>
    internal bool Ready(string text) => _selected is not null && ReportText.Meaningful(text);

    /// <summary>
    /// Server derives login, name, clan and time. Only selection and view are known exclusively on the client.
    /// </summary>
    internal string Context()
    {
        var p = player.Session.Camera.Current.Target;
        string selected = string.Join(", ", player.Selected().Select(c => $"{c.Name} [{c.LastingId.Value}]"));
        string category = _selected?.Replace("Button", "", StringComparison.Ordinal) ?? "";
        return FormattableString.Invariant($"{category} / {BuildVersion.Tag} / XYZ {p.X:F0}, {p.Y:F0}, {p.Z:F0} / {selected}");
    }

    /// <summary>
    /// Private request or ticket history. Public reporting is always a separate, explicit action.
    /// </summary>
    internal void Bind(UiBindings b, bool compose, string draft)
    {
        if (!compose)
        {
            b.Hidden.UnionWith(Categories);
            b.Hidden.UnionWith(["SwitchButton", "TicketPrompt"]);
            return;
        }

        b.Text["TicketStatus"] = Loc.Tr("{1} / Private tickets for recovery, player reports and lag", player.Tickets.Server);
        b.Text["CharacterButton"] = Loc.Tr("Character");
        b.Text["ItemsButton"] = Loc.Tr("Items");
        b.Text["BuildingButton"] = Loc.Tr("Building");
        b.Text["PlayerButton"] = Loc.Tr("Player");
        b.Text["PerformanceButton"] = Loc.Tr("Performance");
        b.Text["OtherButton"] = Loc.Tr("Other");
        b.Text["TicketPrompt"] = Prompt();
        b.Text["SwitchButton"] = Loc.Tr("Report a game bug");
        FrontendScreens.Enable(b, Categories);
        FrontendScreens.Enable(b, "SwitchButton");
        if (_selected is { } key)
            b.Properties[key] = new Dictionary<string, string> { ["StateSelected"] = "true", ["TextColour"] = "#F2CE91" };

        if (BugReport.SuggestBug(draft)) b.Text.TryAdd("TicketError", Loc.Tr("Game bug? Switch to a public report."));
        var editor = player.FaithfulScreens.Layout(TicketWindow.Screen).Widgets.First(w => w.Name == TicketWindow.Editor);
        b.RelativePositions[editor] = new(0.04f, 0.45f, 0.92f, 0.33f);
    }

    /// <summary>
    /// Ask for details that cannot be inferred from the current selection.
    /// </summary>
    string Prompt() => _selected switch
    {
        "CharacterButton" => Loc.Tr("Which character is missing or stuck? Where and since when?"),
        "ItemsButton" => Loc.Tr("Which items, how many and when were they lost?"),
        "BuildingButton" => Loc.Tr("Which building, where and who owns it?"),
        "PlayerButton" => Loc.Tr("Which player? What happened and when?"),
        "PerformanceButton" => Loc.Tr("What slowed down, for how long and who else was affected?"),
        "OtherButton" => Loc.Tr("What do you need help with?"),
        _ => Loc.Tr("Choose a category and describe what happened."),
    };

    /// <summary>
    /// Keep a private draft private unless its author explicitly agrees to review the text on the public route.
    /// </summary>
    internal bool Action(MyGuiEvent e, string draft)
    {
        if (Categories.Contains(e.Widget))
        {
            _selected = e.Widget;
            return true;
        }

        if (e.Widget != "SwitchButton") return false;

        if (draft.Length == 0) Switch();
        else player.Confirm("Report a game bug", Loc.Tr("Copy your text to a public draft? Remove private details before sending."), Switch,
            "Continue", cancel: "Cancel");
        return true;

        void Switch()
        {
            player.FaithfulScreens.Close(TicketWindow.Screen);
            player.FeedbackPanel.Report.Import(draft);
        }
    }
}
