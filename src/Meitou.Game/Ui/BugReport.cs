using Meitou.Data.Ui;
using Meitou.Game.Title;
using Meitou.Online;

namespace Meitou.Game.Ui;

/// <summary>
/// Public bug report draft. The review step selects files only after the player completes the required fields.
/// </summary>
sealed class BugReport(PlayerInterface player)
{
    /// <summary>
    /// The questions shared by both interfaces.
    /// </summary>
    internal const string Screen = "bug-report";

    /// <summary>
    /// The frequency starts unknown so one-off crashes can be reported.
    /// </summary>
    int _frequency;

    /// <summary>
    /// Short public summary.
    /// </summary>
    internal string Title => Text("TitleEditBox");

    /// <summary>
    /// All required answers must carry information.
    /// </summary>
    internal bool Ready => ReportText.Meaningful(Title) && ReportText.Meaningful(Text("ActivityBox"))
        && ReportText.Meaningful(Text("BodyEditBox")) && ReportText.Meaningful(Text("ExpectedBox"));

    /// <summary>
    /// Trim only when reading, so the editable draft survives switching routes.
    /// </summary>
    string Text(string name) => player.FaithfulScreens.GetText(Screen, name).Trim();

    /// <summary>
    /// The selected frequency, also used in the public report.
    /// </summary>
    string Frequency => _frequency switch
    {
        1 => Loc.Tr("Once"),
        2 => Loc.Tr("Sometimes"),
        3 => Loc.Tr("Always"),
        _ => Loc.TrIn("admin", "Unknown"),
    };

    /// <summary>
    /// Issue body in the reporter's language. Omit an empty optional section.
    /// </summary>
    internal string Body()
    {
        var sections = new List<string>();
        Add(Loc.Tr("What were you doing?"), Text("ActivityBox"));
        Add(Loc.Tr("What happened"), Text("BodyEditBox"));
        Add(Loc.Tr("What did you expect?"), Text("ExpectedBox"));
        Add(Loc.Tr("How often?"), Frequency);
        Add(Loc.Tr("Steps to reproduce (optional)"), Text("StepsBox"));
        return string.Join("\n\n", sections);

        void Add(string heading, string answer)
        {
            if (answer.Length > 0) sections.Add($"### {heading}\n{answer}");
        }
    }

    /// <summary>
    /// Only clear answers after the issue is created.
    /// </summary>
    internal void Clear()
    {
        foreach (var name in new[] { "TitleEditBox", "ActivityBox", "BodyEditBox", "ExpectedBox", "StepsBox" })
            player.FaithfulScreens.SetText(Screen, name, "");

        _frequency = 0;
    }

    /// <summary>
    /// A player explicitly moving to a public draft can review the description. Never transfer server metadata.
    /// </summary>
    internal void Import(string description)
    {
        if (Text("BodyEditBox").Length == 0) player.FaithfulScreens.SetText(Screen, "BodyEditBox", description);
        player.Help.Report();
    }

    /// <summary>
    /// Show the alternative only while a private inbox is available.
    /// </summary>
    internal void Bind(UiBindings b)
    {
        b.Text["lbTitle"] = Loc.Tr("Report a game bug");
        b.Text["PublicHint"] = Loc.Tr("Public GitHub issue / Crashes, glitches and broken mechanics");
        b.Text["lbTitleBox"] = Loc.Tr("Title");
        b.Text["lbActivityBox"] = Loc.Tr("What were you doing?");
        b.Text["lbBodyEditBox"] = Loc.Tr("What happened");
        b.Text["lbExpectedBox"] = Loc.Tr("What did you expect?");
        b.Text["lbStepsBox"] = Loc.Tr("Steps to reproduce (optional)");
        b.Text["FrequencyLabel"] = Loc.Tr("How often?");
        b.Text["FrequencyButton"] = Frequency;
        b.Text["ContinueButton"] = Loc.Tr("Continue");
        b.Text["CloseButton"] = Loc.Tr("Close");
        FrontendScreens.Enable(b, "FrequencyButton", "CloseButton");
        if (Ready) FrontendScreens.Enable(b, "ContinueButton");
        else b.Disabled.Add("ContinueButton");

        if (!player.Tickets.Offered || player.Tickets.Moderator)
        {
            b.Hidden.Add("SwitchButton");
            return;
        }

        b.Text["SwitchButton"] = Loc.Tr("Get server assistance");
        FrontendScreens.Enable(b, "SwitchButton");
        if (SuggestServer(Title) || SuggestServer(Text("BodyEditBox")))
            b.Text["PublicHint"] = Loc.Tr("Need recovery or moderation? Switch to a private ticket.");
    }

    /// <summary>
    /// Recognise common recovery requests. Suggestions never prevent a bug report.
    /// </summary>
    static bool SuggestServer(string text) => ContainsAny(text, "restore", "stuck", "lost", "missing", "grief", "refund",
        "admin", "unban", "lag", "застрял", "верните", "恢复", "找回", "feststeck", "recuperar", "récupérer", "復旧", "복구", "поверніть", "ripristina");

    /// <summary>
    /// Common bug symptoms typed into a server ticket.
    /// </summary>
    internal static bool SuggestBug(string text) => ContainsAny(text, "crash", "bug", "glitch", "reproducible", "freeze", "texture",
        "absturz", "вылет", "краш", "збій", "崩溃", "闪退", "クラッシュ", "충돌", "plantage", "travamento", "cuelgue");

    /// <summary>
    /// Local hints never send unfinished drafts to a service.
    /// </summary>
    static bool ContainsAny(string text, params ReadOnlySpan<string> terms)
    {
        foreach (string term in terms)
            if (text.Contains(term, StringComparison.OrdinalIgnoreCase)) return true;

        return false;
    }

    /// <summary>
    /// Continue to the attachment review or leave the draft intact.
    /// </summary>
    internal void Action(MyGuiEvent e)
    {
        switch (e.Widget)
        {
            case "FrequencyButton":
                _frequency = (_frequency + 1) % 4;
                break;
            case "ContinueButton" when Ready:
                player.FaithfulScreens.Close(Screen);
                player.RaiseScreenAction(new(FeedbackPanel.FeedbackScreen, FeedbackPanel.FeedbackButton, "feedback-open"));
                break;
            case "SwitchButton" when player.Tickets.Offered:
                player.FaithfulScreens.Close(Screen);
                player.Tickets.Import(Text("BodyEditBox"));
                break;
            case "CloseButton":
                player.FaithfulScreens.Close(Screen);
                break;
        }

        player.UpdateMenuPause();
    }
}
