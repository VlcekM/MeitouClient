using Meitou.Data.Ui;
using Meitou.Game.Title;

namespace Meitou.Game.Ui;

/// <summary>
/// Route requests before capturing a screenshot or collecting diagnostic files.
/// </summary>
sealed class HelpWindow(PlayerInterface player)
{
    /// <summary>
    /// Modal shared by both interfaces.
    /// </summary>
    internal const string Screen = "help-reports";

    /// <summary>
    /// Community invitation published on the Meitou website.
    /// </summary>
    internal const string Discord = "https://discord.gg/DVAHH2n9DR";

    /// <summary>
    /// First visible destination on short viewports.
    /// </summary>
    int _offset;

    /// <summary>
    /// Hide one row only when the full layout would crowd the available height.
    /// </summary>
    bool Scrollable => player.Tickets.Offered && player.Height < 405 * player.InterfaceScale;

    /// <summary>
    /// Keep unread replies visible without a second HUD button.
    /// </summary>
    internal string Caption => player.Tickets.Attention ? Loc.Tr("Help & Reports ({1})", player.Tickets.Count) : Loc.Tr("Help & Reports");

    /// <summary>
    /// Open over the current screen.
    /// </summary>
    internal void Open()
    {
        _offset = 0;
        player.FaithfulScreens.Open(Screen);
        player.UpdateMenuPause();
    }

    /// <summary>
    /// Only servers with an inbox offer private assistance.
    /// </summary>
    internal void Bind(UiBindings b)
    {
        var tickets = player.Tickets;
        b.Text["lbTitle"] = FrontendScreens.UpperCaption("Help & Reports");
        b.Properties["lbTitle"] = new Dictionary<string, string> { ["TextColour"] = "#F5E3BC", ["FontName"] = "Kenshi_StandardFont_Large" };
        b.Properties["CommunityButton"] = b.Properties["CloseButton"] = new Dictionary<string, string> { ["TextColour"] = MyGuiColours.PanelInk };
        b.Text["AssistanceButton"] = tickets.Moderator ? tickets.Caption : Loc.Tr("Get server assistance");
        b.Text["ServerHint"] = Loc.Tr("{1} / Private tickets for recovery, player reports and lag", tickets.Server);
        b.Text["ReportBug"] = Loc.Tr("Report a game bug");
        b.Text["BugHint"] = Loc.Tr("Public GitHub issue / Crashes, glitches and broken mechanics");
        b.Text["SuggestButton"] = Loc.Tr("Suggest an improvement");
        b.Text["SuggestHint"] = Loc.Tr("Discord #suggestions / Features and balance");
        b.Text["CommunityHint"] = Loc.Tr("Need help with installation, mods or gameplay?");
        b.Text["CommunityButton"] = Loc.Tr("Ask on Discord");
        b.Text["CloseButton"] = Loc.Tr("Close");
        FrontendScreens.Enable(b, "ReportBug", "SuggestButton", "CommunityButton", "CloseButton");
        if (tickets.Offered) FrontendScreens.Enable(b, "AssistanceButton");

        Arrange(b);
    }

    /// <summary>
    /// Centre a compact panel. Keep the footer fixed while the middle rows scroll.
    /// </summary>
    void Arrange(UiBindings b)
    {
        bool scroll = Scrollable;
        bool fewer = !player.Tickets.Offered || scroll;
        int first = player.Tickets.Offered ? scroll ? _offset : 0 : 1;
        float factor = fewer ? 0.805f : 1f;
        float scale = Math.Clamp(player.UiScale, 0.85f, 1.65f);
        float w = Math.Min(0.94f, 548f * scale / player.Width);
        float h = Math.Min(0.94f, 436f * scale * factor / player.Height);

        if (!scroll) b.Hidden.UnionWith(["UpButton", "DownButton"]);
        else
        {
            b.Text["UpButton"] = Loc.Tr("Previous");
            b.Text["DownButton"] = Loc.Tr("Next");
            FrontendScreens.Enable(b, first == 0 ? "DownButton" : "UpButton");
        }

        if (first == 1) b.Hidden.UnionWith(["AssistanceButton", "ServerHint"]);
        else if (scroll) b.Hidden.UnionWith(["SuggestButton", "SuggestHint"]);

        foreach (var widget in player.FaithfulScreens.Layout(Screen).Widgets)
        {
            if (widget.Name == "Root") b.RelativePositions[widget] = new((1 - w) / 2, (1 - h) / 2, w, h);
            else if (widget.Name == "lbTitle") b.RelativePositions[widget] = new(0.02f, 0.02f, 0.96f, 0.10f / factor);
            else if (widget.Name is not ("UpButton" or "DownButton"))
            {
                var r = widget.Position;
                float shift = r.Y >= 0.7f && fewer ? 0.195f : first * 0.195f;
                bool route = widget.Name is "AssistanceButton" or "ReportBug" or "SuggestButton";
                float height = player.NativeMeitouHud && route ? 0.175f : r.Height;
                b.RelativePositions[widget] = new(r.X, (r.Y - shift) / factor, r.Width, height / factor);
            }
        }
    }

    /// <summary>
    /// Consume the wheel over the modal rather than zooming the world behind it.
    /// </summary>
    internal bool Wheel(float steps)
    {
        if (!player.FaithfulScreens.IsOpen(Screen)) return false;
        if (Scrollable) _offset = steps < 0 ? 1 : 0;

        return true;
    }

    /// <summary>
    /// Discord opens externally and receives no game data.
    /// </summary>
    internal void Action(MyGuiEvent e)
    {
        if (e.Widget is "UpButton" or "DownButton")
        {
            _offset = e.Widget == "DownButton" ? 1 : 0;
            return;
        }

        if (e.Widget is "SuggestButton" or "CommunityButton")
        {
            BrowserLink.Open(Discord);
            return;
        }

        if (e.Widget is not ("AssistanceButton" or "ReportBug" or "CloseButton")) return;

        player.FaithfulScreens.Close(Screen);
        if (e.Widget == "AssistanceButton") player.Tickets.Open();
        else if (e.Widget == "ReportBug") Report();

        player.UpdateMenuPause();
    }

    /// <summary>
    /// Open the questions, preserving any existing answers.
    /// </summary>
    internal void Report()
    {
        player.FaithfulScreens.Open(player.FeedbackPanel.FeedbackSending ? FeedbackPanel.FeedbackScreen : BugReport.Screen);
        player.UpdateMenuPause();
    }
}
