using Meitou.Data.Ui;
using Meitou.Game.Host;
using Meitou.Game.Title;

namespace Meitou.Game.Ui;

/// <summary>
/// What the player filled in on the feedback form: the kind of report (<see cref="FeedbackPanel.KindBug"/>, <see cref="FeedbackPanel.KindFeature"/>
/// or <see cref="FeedbackPanel.KindOther"/>), the attachments are the ticked ones the game can make, and the Discord name and GitHub account given.
/// The logs always go along.
/// </summary>
sealed record FeedbackForm(string Title, string Body, string? Kind, bool Screenshot, bool Navmesh, bool Save, string? Discord, string? Github);

/// <summary>
/// The form's ticks, the Discord name and the GitHub account, kept in meitou.user.json (<see cref="UserConfig.Feedback"/>) so the next report starts
/// from them.
/// </summary>
sealed class FeedbackSettings
{
    /// <summary>
    /// Attach a screenshot of the game (default on).
    /// </summary>
    public bool Screenshot { get; set; } = true;

    /// <summary>
    /// A second screenshot with the navmesh drawn over the world (off by default: it takes a moment to make).
    /// </summary>
    public bool Navmesh { get; set; }

    /// <summary>
    /// Make a save when sending and attach it (default on).
    /// </summary>
    public bool Save { get; set; } = true;

    /// <summary>
    /// Send <see cref="DiscordName"/> with the report (default on), so it can be followed up on Discord.
    /// </summary>
    public bool Discord { get; set; } = true;

    /// <summary>
    /// The player's Discord name.
    /// </summary>
    public string DiscordName { get; set; } = "";

    /// <summary>
    /// Send <see cref="GithubName"/> with the report (default on), so it can be followed up on GitHub.
    /// </summary>
    public bool Github { get; set; } = true;

    /// <summary>
    /// The player's GitHub account name.
    /// </summary>
    public string GithubName { get; set; } = "";
}

/// <summary>
/// Meitou's feedback button, always at the top right in both UI modes, and the form it opens: a title, the text, the kind of report (bug, feature or
/// other, which becomes the issue's type), ticks for a screenshot (taken when the button is pressed, without the menus), a navmesh screenshot and a
/// save made when sending, and the player's Discord name and GitHub account, each sent unless unticked. log.txt and the action and dialogue logs always
/// go along. The form warns when neither contact is given and when <see cref="ManyMods"/> mods or more are active, and Send asks first about a
/// newer version being out and about a bug sent with any mod active. Its window grows to fit its texts (<see cref="FeedbackFormFit"/>). The ticks,
/// the name and the account are remembered (<see cref="FeedbackSettings"/>); the kind is chosen anew for each report. The host (FeedbackCapture)
/// takes the picture, makes the files and sends them to the reports service, which opens a GitHub issue (docs/feedback.md).
/// </summary>
sealed class FeedbackPanel(PlayerInterface player)
{
    #region State

    /// <summary>
    /// The form's screen id.
    /// </summary>
    internal const string FeedbackScreen = "feedback";

    /// <summary>
    /// The button's widget name.
    /// </summary>
    internal const string FeedbackButton = "MeitouFeedbackButton";

    /// <summary>
    /// Widget name of the multiplayer ticket shortcut.
    /// </summary>
    internal const string AdminHelpButton = "MeitouAdminHelpButton";

    /// <summary>
    /// The report kinds the form sends: the service makes them the issue's type (Bug, Feature, Task).
    /// </summary>
    internal const string KindBug = "bug", KindFeature = "feature", KindOther = "other";

    /// <summary>
    /// The number of mods (data files beside the core ones) from which the form asks the player to rule the mods out first.
    /// </summary>
    internal const int ManyMods = 100;

    /// <summary>
    /// The title edit box.
    /// </summary>
    const string FeedbackTitleBox = "TitleEditBox";

    /// <summary>
    /// The text edit box.
    /// </summary>
    const string FeedbackBodyBox = "BodyEditBox";

    /// <summary>
    /// The kind ticks: bug, feature, other (one is chosen, like radio buttons).
    /// </summary>
    const string FeedbackBugTick = "BugTickBox", FeedbackFeatureTick = "FeatureTickBox", FeedbackOtherTick = "OtherTickBox";

    /// <summary>
    /// The screenshot tick.
    /// </summary>
    const string FeedbackShotTick = "ScreenshotTickBox";

    /// <summary>
    /// The navmesh screenshot tick.
    /// </summary>
    const string FeedbackNavTick = "NavmeshTickBox";

    /// <summary>
    /// The save tick.
    /// </summary>
    const string FeedbackSaveTick = "SaveTickBox";

    /// <summary>
    /// The Discord name tick.
    /// </summary>
    const string FeedbackDiscordTick = "DiscordTickBox";

    /// <summary>
    /// The Discord name edit box.
    /// </summary>
    const string FeedbackDiscordBox = "DiscordEditBox";

    /// <summary>
    /// The GitHub account tick.
    /// </summary>
    const string FeedbackGithubTick = "GithubTickBox";

    /// <summary>
    /// The GitHub account edit box.
    /// </summary>
    const string FeedbackGithubBox = "GithubEditBox";

    /// <summary>
    /// The screens a feedback screenshot leaves out: the game menu and what it opens, and the form itself.
    /// </summary>
    internal static readonly HashSet<string> FeedbackShotHides =
        ["menu", "message", "save", "load", "import", "new-game", "file", Multiplayer.TicketWindow.Screen, FeedbackScreen];

    /// <summary>
    /// Where the last arranged frame put the button (empty: not shown).
    /// </summary>
    UiRect _feedbackButtonBounds;

    /// <summary>
    /// Bounds of the adjacent multiplayer shortcut, empty when hidden.
    /// </summary>
    UiRect _adminHelpBounds;

    /// <summary>
    /// Name of the shortcut pressed, so a release on its neighbour cannot activate it.
    /// </summary>
    string? _pressedShortcut;

    /// <summary>
    /// A screenshot was taken when the button was pressed.
    /// </summary>
    bool _feedbackHasShot;

    /// <summary>
    /// A navmesh screenshot can be made (in a world with a navmesh).
    /// </summary>
    bool _feedbackHasNav;

    /// <summary>
    /// The status line is an error.
    /// </summary>
    bool _feedbackStatusError;

    /// <summary>
    /// Why no save can be made now; null when one can.
    /// </summary>
    string? _feedbackSaveMissing;

    /// <summary>
    /// The send's progress or why it failed; empty for none.
    /// </summary>
    string _feedbackStatus = "";

    /// <summary>
    /// The player chose to send from this older version anyway (until the form is opened again).
    /// </summary>
    bool _feedbackOldConfirmed;

    /// <summary>
    /// The player chose to send a bug with mods active anyway (until the form is opened again).
    /// </summary>
    bool _feedbackModsConfirmed;

    /// <summary>
    /// The kind of report chosen (<see cref="KindBug"/>, <see cref="KindFeature"/>, <see cref="KindOther"/>); null until one is.
    /// </summary>
    string? _feedbackKind;

    /// <summary>
    /// The mods active when the form opened: the data files beside the core ones and the code mods.
    /// </summary>
    int _feedbackMods;

    /// <summary>
    /// The form's size grown to fit its texts.
    /// </summary>
    readonly FeedbackFormFit _fit = new(player);

    /// <summary>
    /// The button's layout (<see cref="FeedbackButtonLayout"/>); null before the UI is read.
    /// </summary>
    internal MyGuiLayout? ButtonLayout;

    /// <summary>
    /// This frame is the feedback screenshot: drawn without the menus, the form and the button.
    /// </summary>
    public bool ShotWithoutMenus { get; set; }

    /// <summary>
    /// Whether screen <paramref name="screenId"/> is left out of this frame because it is the feedback screenshot (<see cref="FeedbackShotHides"/>).
    /// The one test for it, asked by the classic screens and every native Meitou window that draws one of these screens; never test
    /// <see cref="ShotWithoutMenus"/> against <see cref="FeedbackShotHides"/> directly.
    /// </summary>
    public bool HiddenInShot(string screenId) => ShotWithoutMenus && FeedbackShotHides.Contains(screenId);

    /// <summary>
    /// A send is under way: the form's Send waits for it.
    /// </summary>
    public bool FeedbackSending { get; set; }

    /// <summary>
    /// The form's ticks, Discord name and GitHub account: the host hands in the saved ones and saves them on a send.
    /// </summary>
    public FeedbackSettings FeedbackPrefs { get; set; } = new();

    /// <summary>
    /// The tag of a newer Meitou than the running one (<see cref="LatestRelease"/>), or null: the form says so and Send asks first.
    /// </summary>
    public string? FeedbackNewer { get; set; }

    #endregion

    #region Layouts

    /// <summary>
    /// Both shortcuts use the same Kenshi button skin. Their final positions come from the HUD dock or screen edge.
    /// </summary>
    internal static MyGuiLayout FeedbackButtonLayout()
    {
        var layout = MyGuiReader.ParseLayout(
            $"""<MyGUI type="Layout"><Widget type="Button" skin="Kenshi_Button1" position_real="0.9 0 0.1 0.03" layer="Info" name="{FeedbackButton}"/></MyGUI>""");
        var feedback = layout.Roots[0];

        return new(layout.Version, [feedback, feedback with { Name = AdminHelpButton }, feedback with { Name = Multiplayer.HubWindow.Banner }]);
    }

    /// <summary>
    /// The form's layout. Positions are written as in the first form (a 0.62 high window) and scaled to the window's height. Under the text box come
    /// the kind ticks and the attachment ticks, one 0.055 row each; then the line saying the logs go along, wrapped with room for two lines; then the
    /// Discord and GitHub rows, whose edit boxes are taller (0.07 apart); then the two warnings (contact, mods), the status and the buttons, each room
    /// for two lines. <see cref="FeedbackFormFit"/> grows the window when a text still does not fit.
    /// </summary>
    internal static MyGuiLayout FeedbackLayout()
    {
        const double oldHeight = 0.62, height = 0.84, row = 0.055, kinds = 0.52, logs = kinds + 4 * row, discord = logs + 0.09, github = discord + 0.07;
        const double contactNote = github + 0.07, modsNote = contactNote + 0.09, status = modsNote + 0.09, buttons = status + 0.095;
        static string F(double old) => (old * oldHeight / height).ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
        static string Tick(string tick, double y) =>
            $"""
            <Widget type="Button" skin="Kenshi_TickBoxSkin" position_real="0.03 {F(y)} 0.05 {F(0.054)}" name="{tick}"/>
            <Widget type="TextBox" skin="Kenshi_TextboxStandardText" position_real="0.09 {F(y)} 0.88 {F(0.054)}" name="lb{tick}"><Property key="TextAlign" value="Left VCenter"/></Widget>
            """;
        return MyGuiReader.ParseLayout($"""
            <MyGUI type="Layout">
              <Widget type="Window" skin="Kenshi_WindowCX" position_real="0 0 0.36 {height.ToString(System.Globalization.CultureInfo.InvariantCulture)}" layer="Window" name="Root">
                <Property key="Caption" value="SEND FEEDBACK"/>
                <Widget type="TextBox" skin="Kenshi_TextboxStandardText" position_real="0.03 {F(0.02)} 0.94 {F(0.1)}" name="lbIntro"><Property key="WordWrap" value="true"/><Property key="TextAlign" value="Left Top"/></Widget>
                <Widget type="TextBox" skin="Kenshi_TextboxStandardText" position_real="0.03 {F(0.13)} 0.94 {F(0.045)}" name="lbTitleBox"><Property key="TextAlign" value="Left VCenter"/></Widget>
                <Widget type="EditBox" skin="Kenshi_EditBox" position_real="0.03 {F(0.175)} 0.94 {F(0.065)}" name="{FeedbackTitleBox}"><Property key="MaxTextLength" value="100"/></Widget>
                <Widget type="TextBox" skin="Kenshi_TextboxStandardText" position_real="0.03 {F(0.255)} 0.94 {F(0.045)}" name="lbBodyBox"><Property key="TextAlign" value="Left VCenter"/></Widget>
                <Widget type="EditBox" skin="Kenshi_WordWrap" position_real="0.03 {F(0.3)} 0.94 {F(0.2)}" name="{FeedbackBodyBox}">
                  <Property key="Static" value="false"/><Property key="MaxTextLength" value="5000"/><Property key="MultiLine" value="true"/><Property key="WordWrap" value="true"/><Property key="TextAlign" value="Left Top"/>
                </Widget>
                <Widget type="Button" skin="Kenshi_TickBoxSkin" position_real="0.03 {F(kinds)} 0.05 {F(0.054)}" name="{FeedbackBugTick}"/>
                <Widget type="TextBox" skin="Kenshi_TextboxStandardText" position_real="0.09 {F(kinds)} 0.22 {F(0.054)}" name="lb{FeedbackBugTick}"><Property key="TextAlign" value="Left VCenter"/></Widget>
                <Widget type="Button" skin="Kenshi_TickBoxSkin" position_real="0.34 {F(kinds)} 0.05 {F(0.054)}" name="{FeedbackFeatureTick}"/>
                <Widget type="TextBox" skin="Kenshi_TextboxStandardText" position_real="0.4 {F(kinds)} 0.28 {F(0.054)}" name="lb{FeedbackFeatureTick}"><Property key="TextAlign" value="Left VCenter"/></Widget>
                <Widget type="Button" skin="Kenshi_TickBoxSkin" position_real="0.7 {F(kinds)} 0.05 {F(0.054)}" name="{FeedbackOtherTick}"/>
                <Widget type="TextBox" skin="Kenshi_TextboxStandardText" position_real="0.76 {F(kinds)} 0.21 {F(0.054)}" name="lb{FeedbackOtherTick}"><Property key="TextAlign" value="Left VCenter"/></Widget>
                {Tick(FeedbackShotTick, kinds + row)}
                {Tick(FeedbackNavTick, kinds + 2 * row)}
                {Tick(FeedbackSaveTick, kinds + 3 * row)}
                <Widget type="TextBox" skin="Kenshi_TextboxStandardText" position_real="0.03 {F(logs)} 0.94 {F(0.085)}" name="lbLogs"><Property key="WordWrap" value="true"/><Property key="TextAlign" value="Left Top"/></Widget>
                <Widget type="Button" skin="Kenshi_TickBoxSkin" position_real="0.03 {F(discord)} 0.05 {F(0.054)}" name="{FeedbackDiscordTick}"/>
                <Widget type="TextBox" skin="Kenshi_TextboxStandardText" position_real="0.09 {F(discord)} 0.4 {F(0.054)}" name="lb{FeedbackDiscordTick}"><Property key="TextAlign" value="Left VCenter"/></Widget>
                <Widget type="EditBox" skin="Kenshi_EditBox" position_real="0.5 {F(discord - 0.005)} 0.47 {F(0.065)}" name="{FeedbackDiscordBox}"><Property key="MaxTextLength" value="64"/></Widget>
                <Widget type="Button" skin="Kenshi_TickBoxSkin" position_real="0.03 {F(github)} 0.05 {F(0.054)}" name="{FeedbackGithubTick}"/>
                <Widget type="TextBox" skin="Kenshi_TextboxStandardText" position_real="0.09 {F(github)} 0.4 {F(0.054)}" name="lb{FeedbackGithubTick}"><Property key="TextAlign" value="Left VCenter"/></Widget>
                <Widget type="EditBox" skin="Kenshi_EditBox" position_real="0.5 {F(github - 0.005)} 0.47 {F(0.065)}" name="{FeedbackGithubBox}"><Property key="MaxTextLength" value="64"/></Widget>
                <Widget type="TextBox" skin="Kenshi_TextboxStandardText" position_real="0.03 {F(contactNote)} 0.94 {F(0.085)}" name="ContactNote"><Property key="WordWrap" value="true"/><Property key="TextAlign" value="Left Top"/></Widget>
                <Widget type="TextBox" skin="Kenshi_TextboxStandardText" position_real="0.03 {F(modsNote)} 0.94 {F(0.085)}" name="ModsNote"><Property key="WordWrap" value="true"/><Property key="TextAlign" value="Left Top"/></Widget>
                <Widget type="TextBox" skin="Kenshi_TextboxStandardText" position_real="0.03 {F(status)} 0.94 {F(0.085)}" name="StatusText"><Property key="WordWrap" value="true"/><Property key="TextAlign" value="Left Top"/></Widget>
                <Widget type="Button" skin="Kenshi_Button1" position_real="0.53 {F(buttons)} 0.215 {F(0.08)}" name="SendButton"><Property key="DefaultAction" value="true"/></Widget>
                <Widget type="Button" skin="Kenshi_Button1" position_real="0.765 {F(buttons)} 0.215 {F(0.08)}" name="CancelButton"/>
              </Widget>
            </MyGUI>
            """);
    }

    #endregion

    #region Button

    /// <summary>
    /// Default logical size of the in-play Meitou HUD feedback button (matches 150x36 at 1080p baseScale 1.11).
    /// </summary>
    internal const float LogicalWidth = 135f, LogicalHeight = 32f;

    /// <summary>
    /// Current screen-space bounds of the feedback button (used by HUD layout edit mode).
    /// </summary>
    internal UiRect ButtonBounds => _feedbackButtonBounds;

    /// <summary>
    /// Whether the feedback button currently uses the movable Meitou HUD layout dock placement (in play, outside title/menu/character editor).
    /// </summary>
    internal bool UsesHudLayout =>
        player.NativeMeitouHud && !player.TitleOpen && !player.FaithfulScreens.IsOpen("menu") && !player.CharacterEditor.EditorOpen;

    /// <summary>
    /// Arrange the independently visible HUD shortcuts, omitting them from feedback screenshots.
    /// </summary>
    internal void AddShortcuts(List<UiControl> controls)
    {
        _feedbackButtonBounds = default;
        _adminHelpBounds = default;
        player.HubWindow.Bounds = default;
        if (ButtonLayout is null || ShotWithoutMenus || player.FaithfulScreens.IsOpen(FeedbackScreen)) return;

        bool feedback = ShowFeedback();
        bool help = player.AdminHelpButtonInPlay && !player.TitleOpen && !player.CharacterEditor.EditorOpen
            && !player.ModalOpen && player.Tickets.Offered;
        bool hub = player.HubWindow.ShowBanner;
        if (!feedback && !help && !hub) return;

        var anchor = ShortcutBounds(controls);
        var b = new UiBindings();
        if (feedback)
        {
            _feedbackButtonBounds = anchor;
            b.Positions[FeedbackButton] = anchor;
            b.Text[FeedbackButton] = FrontendScreens.UpperCaption("Feedback");
            b.Actions[FeedbackButton] = "feedback-open";
        }
        else b.Hidden.Add(FeedbackButton);

        if (help)
        {
            _adminHelpBounds = feedback ? BesideFeedback(anchor) : anchor;
            b.Positions[AdminHelpButton] = _adminHelpBounds;
            b.Text[AdminHelpButton] = player.Tickets.Caption.ToUpperInvariant();
            b.Actions[AdminHelpButton] = "admin-help";
        }
        else b.Hidden.Add(AdminHelpButton);

        if (hub) player.HubWindow.BindBanner(b, controls);
        else b.Hidden.Add(Multiplayer.HubWindow.Banner);

        controls.AddRange(MyGuiPresentation.Arrange(ButtonLayout, player.Width, player.Height, b, player.UiResources.Layers));
    }

    /// <summary>
    /// The title, game menu and HUD editor keep Feedback accessible even if hidden during play.
    /// </summary>
    bool ShowFeedback()
    {
        if (!UsesHudLayout) return player.FeedbackButtonInPlay || player.TitleOpen || player.FaithfulScreens.IsOpen("menu");

        var hud = player.HudComposer!;
        if (hud.EditOverlay.Active && !hud.EditOverlay.EditBuildMode) return true;

        return player.FeedbackButtonInPlay && hud.Layout.GetOrCreate(Hud.HudLayoutConfig.FeedbackButtonId).Visible;
    }

    /// <summary>
    /// Follow the movable HUD dock in play and keep clear of the character editor tabs elsewhere.
    /// </summary>
    UiRect ShortcutBounds(List<UiControl> controls)
    {
        if (UsesHudLayout)
        {
            var placement = player.HudComposer!.Layout.GetOrCreate(Hud.HudLayoutConfig.FeedbackButtonId);
            float baseScale = Hud.HudComposer.ComputeBaseScale(player.Width, player.Height, player.InterfaceScale);
            return placement.ResolveRect(player.Width, player.Height, LogicalWidth, LogicalHeight, baseScale);
        }

        float scale = player.UiScale;
        float w = 150 * scale;
        float h = 36 * scale;
        float right = player.Width;
        if (player.CharacterEditor.EditorOpen)
        {
            float tabsLeft = player.NativeMeitouHud && player.HudComposer!.CharacterEditorRightPanelLeft > 0f
                ? player.HudComposer.CharacterEditorRightPanelLeft
                : controls.FirstOrDefault(c => c.Name == "TabsPanel")?.Bounds.X ?? 0f;
            if (tabsLeft > w + 16 * scale) right = tabsLeft;
        }

        return new(right - w - 8 * scale, 8 * scale, w, h);
    }

    /// <summary>
    /// Prefer the left neighbour unless a custom dock placement leaves more room on the right.
    /// </summary>
    UiRect BesideFeedback(UiRect anchor)
    {
        float step = anchor.Width + anchor.Height * 0.2f;
        float x = anchor.X - step;
        if (x < 0 && anchor.X + step + anchor.Width <= player.Width) x = anchor.X + step;
        if (x >= 0) return anchor with { X = x };

        float row = anchor.Height * 1.2f;
        return anchor with { Y = anchor.Y + (anchor.Y >= row ? -row : row) };
    }

    /// <summary>
    /// Capture a press before the underlying HUD, except while dragging the dock in the editor.
    /// </summary>
    internal bool ShortcutDown(System.Numerics.Vector2 p)
    {
        _pressedShortcut = ShortcutAt(p);
        return _pressedShortcut is not null;
    }

    /// <summary>
    /// Activate only the shortcut that received the press.
    /// </summary>
    internal void ShortcutUp(System.Numerics.Vector2 p)
    {
        string? pressed = _pressedShortcut;
        _pressedShortcut = null;
        if (pressed is null || pressed != ShortcutAt(p)) return;

        player.InterfaceSounds.Sound("General_Click");
        if (pressed == Multiplayer.HubWindow.Banner) player.HubWindow.Open();
        else if (pressed == AdminHelpButton) player.Tickets.Open();
        else player.RaiseScreenAction(new(FeedbackScreen, FeedbackButton, "feedback-open"));
    }

    /// <summary>
    /// Hit test the same rectangles supplied to both UI styles.
    /// </summary>
    string? ShortcutAt(System.Numerics.Vector2 p)
    {
        if (!player.UiVisible || player.NativeMeitouHud && player.HudComposer!.EditOverlay.Active) return null;
        if (player.HubWindow.Bounds.Contains(p.X, p.Y)) return Multiplayer.HubWindow.Banner;
        if (_adminHelpBounds.Contains(p.X, p.Y)) return AdminHelpButton;

        return _feedbackButtonBounds.Contains(p.X, p.Y) ? FeedbackButton : null;
    }

    #endregion

    #region Form

    /// <summary>
    /// Opens the form; <paramref name="screenshot"/>: a picture was taken; <paramref name="navmesh"/>: a navmesh picture can be made;
    /// <paramref name="saveMissing"/>: why no save can be made, or null; <paramref name="mods"/>: the mods active (data files beside the core ones
    /// and code mods).
    /// </summary>
    public void OpenFeedback(bool screenshot, bool navmesh, string? saveMissing, int mods)
    {
        _feedbackHasShot = screenshot;
        _feedbackHasNav = navmesh;
        _feedbackSaveMissing = saveMissing;
        _feedbackMods = mods;
        if (!FeedbackSending)
        {
            _feedbackStatus = "";
            _feedbackStatusError = false;
            _feedbackKind = null;
        }

        _feedbackOldConfirmed = false;
        _feedbackModsConfirmed = false;
        _fit.Reset();
        player.FaithfulScreens.SetText(FeedbackScreen, FeedbackDiscordBox, FeedbackPrefs.DiscordName);
        player.FaithfulScreens.SetText(FeedbackScreen, FeedbackGithubBox, FeedbackPrefs.GithubName);
        player.FaithfulScreens.Open(FeedbackScreen);
        player.UpdateMenuPause();
    }

    /// <summary>
    /// The form's title, text, kind, the ticked attachments the game has, and the Discord name and GitHub account (each when ticked and not empty).
    /// </summary>
    public FeedbackForm FeedbackValues()
    {
        string title = player.FaithfulScreens.GetText(FeedbackScreen, FeedbackTitleBox).Trim();
        string body = player.FaithfulScreens.GetText(FeedbackScreen, FeedbackBodyBox).Trim();
        string? discord = FeedbackPrefs.Discord && FeedbackPrefs.DiscordName.Trim() is { Length: > 0 } tag ? tag : null;
        string? github = FeedbackPrefs.Github && FeedbackPrefs.GithubName.Trim().TrimStart('@') is { Length: > 0 } account ? account : null;
        return new(title, body, _feedbackKind,
            FeedbackPrefs.Screenshot && _feedbackHasShot, FeedbackPrefs.Navmesh && _feedbackHasNav, FeedbackPrefs.Save && _feedbackSaveMissing is null,
            discord, github);
    }

    /// <summary>
    /// The send's progress or why it failed, under the ticks (a failure also as a notice once the form is closed).
    /// </summary>
    public void FeedbackProgress(string text, bool error = false)
    {
        (_feedbackStatus, _feedbackStatusError) = (text, error);

        // the form was closed while it sent
        if (error && !player.FaithfulScreens.IsOpen(FeedbackScreen)) player.Notice($"Feedback not sent: {text}", true);
    }

    /// <summary>
    /// The issue is open: the form closes, emptied, and a message thanks the player, shows the link and asks them to check in on it
    /// periodically in case more information is needed to reproduce it (buttons: open link, copy link, ok).
    /// </summary>
    public void FeedbackSent(int number, string url)
    {
        player.FaithfulScreens.SetText(FeedbackScreen, FeedbackTitleBox, "");
        player.FaithfulScreens.SetText(FeedbackScreen, FeedbackBodyBox, "");
        (_feedbackStatus, _feedbackStatusError) = ("", false);
        _feedbackKind = null;
        player.FaithfulScreens.Close(FeedbackScreen);
        string thanks = Loc.Tr(
            "Thanks for the feedback! It is now issue #{1} on GitHub:\n{2}\n\nPlease check in on it periodically in case we need more info to reproduce it.",
            number, url);
        player.Confirm("THANK YOU", thanks, () => BrowserLink.Open(url), "OPEN LINK",
            middle: ("COPY LINK", () => player.ClipboardWrite?.Invoke(url)), cancel: "OK");
        player.UpdateMenuPause();
    }

    /// <summary>
    /// The form's bindings: captions, the warnings (no contact, many mods), the status, the ticks as the settings and the attachments the game has
    /// allow, Send only with a title and a kind and no send under way, and the window's size grown to fit its texts (<see cref="FeedbackFormFit"/>).
    /// </summary>
    internal void BindFeedbackScreen(UiBindings b)
    {
        var form = FeedbackValues();
        BindFeedbackLabels(b);
        BindFeedbackNotes(b, form);
        BindFeedbackStatus(b, form);
        BindFeedbackButtons(b, form);
        BindFeedbackTicks(b);
        _fit.Bind(b);
    }

    /// <summary>
    /// The arranged form: its window grows when a text does not fit its box (<see cref="FeedbackFormFit"/>).
    /// </summary>
    internal void FitFeedbackForm(List<UiControl> controls) => _fit.Measure(controls);

    /// <summary>
    /// The window's caption, the intro, the boxes' and ticks' labels, and the line saying the logs go along.
    /// </summary>
    void BindFeedbackLabels(UiBindings b)
    {
        b.Text["Root"] = FrontendScreens.UpperCaption("Send feedback");
        b.Text["lbIntro"] = "Tell us what went wrong or what you think. It becomes a public issue on GitHub, with your Meitou version, settings and load order.";
        b.Text["lbTitleBox"] = "Title";
        b.Text["lbBodyBox"] = "What happened";
        b.Text["lb" + FeedbackBugTick] = "Bug";
        b.Text["lb" + FeedbackFeatureTick] = "Feature request";
        b.Text["lb" + FeedbackOtherTick] = "Other";
        b.Text["lb" + FeedbackShotTick] =
            _feedbackHasShot ? "Attach a screenshot of the game" : "Attach a screenshot (none was taken)";
        b.Text["lb" + FeedbackNavTick] =
            _feedbackHasNav ? "Attach a screenshot with the navmesh drawn over it" : "Attach a navmesh screenshot (only in a game)";
        b.Text["lb" + FeedbackSaveTick] =
            _feedbackSaveMissing is null ? "Save the game now and attach the save" : Loc.Tr("Attach a save ({1})", _feedbackSaveMissing);
        b.Text["lbLogs"] = "log.txt and the action and dialogue logs are attached (they show folder names; your user name is hidden)";
        b.Text["lb" + FeedbackDiscordTick] = "Include my Discord name";
        b.Text["lb" + FeedbackGithubTick] = "Include my GitHub account";
    }

    /// <summary>
    /// The red warnings: no contact given, and many mods in the load order (<see cref="ManyMods"/>).
    /// </summary>
    void BindFeedbackNotes(UiBindings b, FeedbackForm form)
    {
        b.Text["ContactNote"] = form.Discord is null && form.Github is null
            ? "Without a Discord name or GitHub account we cannot ask you about this report, and it may be closed if we need more."
            : "";
        b.Text["ModsNote"] = _feedbackMods >= ManyMods
            ? Loc.Tr("You have {1} mods: please check that none of them causes this before sending.", _feedbackMods)
            : "";
        b.Properties["ContactNote"] = new Dictionary<string, string> { ["TextColour"] = PlayerInterface.BadColour };
        b.Properties["ModsNote"] = new Dictionary<string, string> { ["TextColour"] = PlayerInterface.BadColour };
    }

    /// <summary>
    /// The status: the send's progress or failure first, then why Send is off (no kind chosen), then a newer version being out.
    /// </summary>
    void BindFeedbackStatus(UiBindings b, FeedbackForm form)
    {
        bool needsKind = _feedbackStatus.Length == 0 && form.Kind is null && form.Title.Length > 0;
        bool old = _feedbackStatus.Length == 0 && !needsKind && FeedbackNewer is not null;
        string status = _feedbackStatus;
        if (needsKind) status = "Choose Bug, Feature request or Other to send it.";
        else if (old) status = $"You are on {BuildVersion.Tag}; {FeedbackNewer} is out. Please check whether this still happens there first.";
        b.Text["StatusText"] = status;
        if (_feedbackStatusError || old) b.Properties["StatusText"] = new Dictionary<string, string> { ["TextColour"] = PlayerInterface.BadColour };
    }

    /// <summary>
    /// Send and Close, and which of the form's buttons and ticks take a click: Send only with a title and a kind and no send under way, an
    /// attachment's tick only when the game can make it.
    /// </summary>
    void BindFeedbackButtons(UiBindings b, FeedbackForm form)
    {
        b.Text["SendButton"] = FrontendScreens.UpperCaption(FeedbackSending ? "Sending" : "Send");
        b.Text["CancelButton"] = FrontendScreens.UpperCaption("Close");
        Enable(b, "CancelButton", FeedbackBugTick, FeedbackFeatureTick, FeedbackOtherTick, FeedbackDiscordTick, FeedbackGithubTick);
        if (!FeedbackSending && form.Title.Length > 0 && form.Kind is not null) Enable(b, "SendButton");
        if (_feedbackHasShot) Enable(b, FeedbackShotTick);
        if (_feedbackHasNav) Enable(b, FeedbackNavTick);
        if (_feedbackSaveMissing is null) Enable(b, FeedbackSaveTick);
    }

    /// <summary>
    /// The ticks as the kind chosen, the settings and the attachments the game has; the Discord and GitHub boxes off while their tick is.
    /// </summary>
    void BindFeedbackTicks(UiBindings b)
    {
        Tick(b, FeedbackBugTick, _feedbackKind == KindBug);
        Tick(b, FeedbackFeatureTick, _feedbackKind == KindFeature);
        Tick(b, FeedbackOtherTick, _feedbackKind == KindOther);
        Tick(b, FeedbackShotTick, FeedbackPrefs.Screenshot && _feedbackHasShot);
        Tick(b, FeedbackNavTick, FeedbackPrefs.Navmesh && _feedbackHasNav);
        Tick(b, FeedbackSaveTick, FeedbackPrefs.Save && _feedbackSaveMissing is null);
        Tick(b, FeedbackDiscordTick, FeedbackPrefs.Discord);
        Tick(b, FeedbackGithubTick, FeedbackPrefs.Github);
        if (!FeedbackPrefs.Discord) b.Disabled.Add(FeedbackDiscordBox);
        if (!FeedbackPrefs.Github) b.Disabled.Add(FeedbackGithubBox);
    }

    /// <summary>
    /// Makes the widgets <paramref name="names"/> take a click, each raising its own name as the action.
    /// </summary>
    static void Enable(UiBindings b, params string[] names)
    {
        foreach (string name in names)
        {
            b.Disabled.Remove(name);
            b.Actions[name] = name;
        }
    }

    /// <summary>
    /// Shows the tick <paramref name="name"/> ticked or not.
    /// </summary>
    static void Tick(UiBindings b, string name, bool on)
    {
        b.Properties[name] = new Dictionary<string, string> { ["StateSelected"] = on ? "true" : "false", ["Checked"] = on ? "true" : "false" };
    }

    /// <summary>
    /// A form event: Close, a kind chosen, a tick flipped, the Discord name or GitHub account typed, or Send (with a title and a kind, not while
    /// sending).
    /// </summary>
    internal void FeedbackFormAction(MyGuiEvent e)
    {
        if (e.Action != "text") player.InterfaceSounds.Sound("General_Click");
        if (e.Widget == "CancelButton") player.FaithfulScreens.Close(FeedbackScreen);
        else if (e.Widget == FeedbackBugTick) _feedbackKind = KindBug;
        else if (e.Widget == FeedbackFeatureTick) _feedbackKind = KindFeature;
        else if (e.Widget == FeedbackOtherTick) _feedbackKind = KindOther;
        else if (e.Widget == FeedbackShotTick) FeedbackPrefs.Screenshot = !FeedbackPrefs.Screenshot;
        else if (e.Widget == FeedbackNavTick) FeedbackPrefs.Navmesh = !FeedbackPrefs.Navmesh;
        else if (e.Widget == FeedbackSaveTick) FeedbackPrefs.Save = !FeedbackPrefs.Save;
        else if (e.Widget == FeedbackDiscordTick) FeedbackPrefs.Discord = !FeedbackPrefs.Discord;
        else if (e.Widget == FeedbackDiscordBox && e.Action == "text") FeedbackPrefs.DiscordName = e.Text;
        else if (e.Widget == FeedbackGithubTick) FeedbackPrefs.Github = !FeedbackPrefs.Github;
        else if (e.Widget == FeedbackGithubBox && e.Action == "text") FeedbackPrefs.GithubName = e.Text;
        else if (e.Widget == "SendButton" && !FeedbackSending && FeedbackValues() is { Title.Length: > 0, Kind: not null }) SendFeedbackOrAsk();
        player.UpdateMenuPause();
    }

    /// <summary>
    /// Send, but each question asked first, once until the form is opened again: from an older version than the newest, to try the newest one; a
    /// bug with mods active (<see cref="_feedbackMods"/>), to check whether it also happens without them. Going back from a question leaves the
    /// form as it was.
    /// </summary>
    void SendFeedbackOrAsk()
    {
        if (FeedbackNewer is { } newer && !_feedbackOldConfirmed) AskOlderVersion(newer);
        else if (_feedbackKind == KindBug && _feedbackMods > 0 && !_feedbackModsConfirmed) AskModsActive();
        else Send();
    }

    /// <summary>
    /// Asks the player on an older version than <paramref name="newer"/> to update and check there first, or send anyway.
    /// </summary>
    void AskOlderVersion(string newer)
    {
        string warning = $"You are playing {BuildVersion.Tag}, and {newer} is out. It may already be fixed there: please update and check "
            + "whether it still happens before sending.";
        player.Confirm("Newer version out", warning, SendFromOlderVersion, "Send anyway", cancel: "Cancel");
    }

    /// <summary>
    /// The player sends from the older version anyway: the form does not ask again until it is opened again; the next question follows.
    /// </summary>
    void SendFromOlderVersion()
    {
        _feedbackOldConfirmed = true;
        SendFeedbackOrAsk();
    }

    /// <summary>
    /// Asks the player sending a bug with mods active to check whether it also happens without them, or send anyway.
    /// </summary>
    void AskModsActive()
    {
        player.Confirm("Mods active",
            "You have mods active, and a mod may cause this bug. It helps to check whether it also happens without mods before sending.",
            SendWithMods, "Send anyway", cancel: "Go back");
    }

    /// <summary>
    /// The player sends the bug with mods active anyway: the form does not ask again until it is opened again.
    /// </summary>
    void SendWithMods()
    {
        _feedbackModsConfirmed = true;
        SendFeedbackOrAsk();
    }

    /// <summary>
    /// Raises the form's send for the host, which makes the attachments and sends the report.
    /// </summary>
    void Send() => player.RaiseScreenAction(new(FeedbackScreen, "SendButton", "feedback-send"));

    #endregion
}
