using System.Globalization;
using Meitou.Data.Ui;
using Meitou.Simulation.Progression;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The layouts of the Multiplayer window, the Host menu, the players window and the chat panel, written in the original's own widgets (the skins of its windows, as the
/// feedback form's is), so the control channel's <c>ui-tree</c> lists them: the Host menu and the players window are open in both UI modes (the Meitou
/// UI draws them itself), the Multiplayer window shows in the Faithful one (the Meitou UI draws it as <see cref="MeitouMultiplayerWindow"/>); and the two
/// buttons added to the title and the game menu.
/// </summary>
static class MultiplayerLayouts
{
    #region Widgets

    /// <summary>
    /// The multiplayer window's screen id.
    /// </summary>
    public const string DialogScreen = "multiplayer";

    /// <summary>
    /// The host menu's screen id.
    /// </summary>
    public const string HostScreen = "host";

    /// <summary>
    /// The players window's screen id.
    /// </summary>
    public const string PlayersScreen = "players";

    /// <summary>
    /// The unified Clans MOTD &amp; onboarding guide screen id.
    /// </summary>
    public const string MotdScreen = "motd";

    /// <summary>
    /// The moderator's warning screen id (<see cref="WarningPrompt"/>).
    /// </summary>
    public const string WarningScreen = "warning";

    /// <summary>
    /// The server join rules screen id (<see cref="ServerRulesPrompt"/>).
    /// </summary>
    public const string RulesScreen = "server-rules";

    /// <summary>
    /// The widgets of the host menu's main page, hidden while its import options page is open.
    /// </summary>
    public static readonly string[] HostMainPage =
    [
        "lbMode", "ModeCoop", "ModeClans", "MutualWarButton", "lbSaves", "SavesList", "lbSaveName", HostMenuWindow.SaveNameBox,
        "SaveButton", "QuickSaveButton", "LoadButton", "ImportButton", "PlayersButton", "CancelButton",
    ];

    /// <summary>
    /// The widgets of the host menu's import options page, hidden on its main page.
    /// </summary>
    public static readonly string[] HostImportPage =
    [
        "lbImportSave", "ImportResetButton", "ImportBuildingsButton", "ImportResearchButton", "ImportDeadNpcsButton",
        "ImportRelationsButton", "lbImportWarning", "ConfirmImportButton", "BackImportButton",
    ];

    /// <summary>
    /// The widgets of the players window an admin sees, hidden for any other player: the players with what can be done to them on the left, the bans
    /// and the warnings on the right.
    /// </summary>
    public static readonly string[] ModerationWidgets =
    [
        PlayersWindow.Backdrop, "lbPlayers", "PlayersList", "KickButton", "MuteButton", "AdminButton", "lbReason", PlayersWindow.ReasonBox,
        "WarnButton", "lbDuration", "DurationPrev", "DurationName", "DurationNext", "BanButton", "lbGive", "GivePrev", "GiveName", "GiveNext",
        "GiveButton", "OwnerButton", "lbBans", "lbSearch", PlayersWindow.SearchBox, "BansList", "UnbanButton", "lbWarnings", "WarningsList",
        "StatusText",
    ];

    /// <summary>
    /// The title's button that opens the Multiplayer window.
    /// </summary>
    public const string TitleButton = "MultiplayerButton";

    /// <summary>
    /// The game menu's button that opens the host menu (the players window for an admin who is not the host).
    /// </summary>
    public const string MenuButton = "HostMenuButton";

    /// <summary>
    /// The game menu's panel in its layout file (Kenshi_MainMenuPopupPanel.layout).
    /// </summary>
    const string MenuPanel = "MainMenuPopupPanel";

    /// <summary>
    /// The game menu's button that triggers multiplayer character unstuck for the selected characters.
    /// </summary>
    public const string UnstuckButton = "UnstuckButton";

    /// <summary>
    /// The game menu's button that restarts a multiplayer game (<see cref="WithMenuButton"/>).
    /// </summary>
    public const string RestartButton = "RestartButton";

    /// <summary>
    /// A number as layout text.
    /// </summary>
    static string F(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);

    /// <summary>
    /// A widget element of <paramref name="type"/> and <paramref name="skin"/> at (<paramref name="x"/>, <paramref name="y"/>, <paramref name="w"/>,
    /// <paramref name="h"/>) of its window, with <c>Property</c> children from <paramref name="properties"/> (key, value pairs).
    /// </summary>
    static string Widget(string type, string skin, string name, double x, double y, double w, double h, params string[] properties)
    {
        var props = new System.Text.StringBuilder();
        for (int i = 0; i + 1 < properties.Length; i += 2) props.Append($"""<Property key="{properties[i]}" value="{properties[i + 1]}"/>""");

        return $"""<Widget type="{type}" skin="{skin}" position_real="{F(x)} {F(y)} {F(w)} {F(h)}" name="{name}">{props}</Widget>""";
    }

    /// <summary>
    /// Light text on a dark panel. Leave short status lines unwrapped for horizontal alignment in both painters.
    /// </summary>
    static string Label(string name, double x, double y, double w, double h, string align = "Left VCenter", bool wrap = true) =>
        Widget("TextBox", "Kenshi_TextboxStandardText", name, x, y, w, h,
            "TextAlign", align, "WordWrap", wrap ? "true" : "false", "TextColour", MyGuiColours.PanelInk);

    /// <summary>
    /// A button of the game's own skin.
    /// </summary>
    static string Button(string name, double x, double y, double w, double h) => Widget("Button", "Kenshi_Button1", name, x, y, w, h);

    /// <summary>
    /// A one-line edit box of the game's own skin, with more <c>Property</c> children from <paramref name="properties"/> (key, value pairs).
    /// </summary>
    static string Edit(string name, double x, double y, double w, double h, int maxLength, params string[] properties) =>
        Widget("EditBox", "Kenshi_EditBox", name, x, y, w, h, ["MaxTextLength", maxLength.ToString(CultureInfo.InvariantCulture), .. properties]);

    /// <summary>
    /// A list of rows with columns (the save window's).
    /// </summary>
    static string List(string name, double x, double y, double w, double h) => Widget("MultiListBox", "Kenshi_MultiListBox", name, x, y, w, h);

    /// <summary>
    /// A window of the load window's panel skin, <paramref name="w"/> by <paramref name="h"/> of the screen and centred, with a painted title.
    /// </summary>
    static string Window(double w, double h, string children) => $"""
        <MyGUI type="Layout">
          <Widget type="Widget" skin="Kenshi_FloatingPanelSkin" position_real="{F((1 - w) / 2)} {F((1 - h) / 2)} {F(w)} {F(h)}" layer="Window" name="Root">
            <Property key="Depth" value="1"/>
            <Widget type="TextBox" skin="Kenshi_TextboxPaintedText" position_real="0.01 0.012 0.98 0.06" align="HStretch Top" name="lbTitle">
              <Property key="TextAlign" value="Center"/>
              <Property key="FontName" value="Kenshi_PaintedTextFont_Large"/>
            </Widget>
            {children}
          </Widget>
        </MyGUI>
        """;

    #endregion

    #region Windows

    /// <summary>
    /// Original skins for the tournament notice, facing columns of names, ring controls and referee row.
    /// </summary>
    public static MyGuiLayout Arena()
    {
        var c = new System.Text.StringBuilder();
        c.Append(Widget("Widget", "Kenshi_GenericTextBoxSkin", "Notice", 0.024, 0.078, 0.952, 0.118));
        c.Append(ArenaInk("Heading", 0.045, 0.084, 0.40, 0.055, "Left VCenter", large: true));
        c.Append(ArenaInk("Rules", 0.045, 0.139, 0.60, 0.041, "Left VCenter"));
        c.Append(ArenaInk("Phase", 0.45, 0.084, 0.19, 0.055));
        c.Append(ArenaInk("Count", 0.65, 0.087, 0.30, 0.045, "Right VCenter"));
        c.Append(ArenaInk("Purse", 0.65, 0.134, 0.30, 0.045, "Right VCenter"));

        c.Append("""<Widget type="Widget" skin="PanelEmpty" position_real="0 0 1 1" name="PublicBoard">""");
        ArenaRows(c);
        ArenaActions(c);
        c.Append("</Widget>");
        ArenaEditor(c);
        c.Append(Label("Location", 0.03, 0.922, 0.49, 0.052, wrap: false));
        c.Append(Button("Hub", 0.53, 0.922, 0.286, 0.052));
        c.Append(Button("CloseButton", 0.826, 0.922, 0.144, 0.052));
        return MyGuiReader.ParseLayout(Window(0.76, 0.78, c.ToString()));
    }

    /// <summary>
    /// Parchment ink follows the installed skin's palette.
    /// </summary>
    static string ArenaInk(string name, double x, double y, double w, double h, string align = "Center", bool large = false) =>
        Widget("TextBox", "Kenshi_TextboxStandardText", name, x, y, w, h, "TextAlign", align, "TextColour", MyGuiColours.InkText,
            "FontName", large ? "Kenshi_StandardFont_Large" : "Kenshi_StandardFont");

    /// <summary>
    /// The roster, bracket and results share a parchment inset. Only paired rows use opposing columns.
    /// </summary>
    static void ArenaRows(System.Text.StringBuilder c)
    {
        for (int i = 0; i < 6; i++) c.Append(Button("Page" + i, 0.025 + i * 0.107, 0.213, 0.104, 0.056));
        c.Append(Widget("Widget", "Kenshi_GenericTextBoxSkin", "Sheet", 0.024, 0.277, 0.642, 0.458));

        for (int i = 0; i < ArenaWindow.Rows; i++)
        {
            double y = 0.298 + i * 0.059;
            c.Append(ArenaInk("Rank" + i, 0.039, y, 0.035, 0.056));
            c.Append(ArenaInk("Line" + i, 0.081, y, 0.556, 0.056, "Left VCenter"));
            c.Append(ArenaInk("Left" + i, 0.081, y, 0.213, 0.056, "Left VCenter"));
            c.Append(ArenaInk("Vs" + i, 0.296, y, 0.096, 0.056));
            c.Append(ArenaInk("Right" + i, 0.396, y, 0.211, 0.056, "Right VCenter"));
            c.Append(ArenaInk("Seed" + i, 0.614, y, 0.035, 0.056));
        }

        c.Append(ArenaInk("Empty", 0.055, 0.468, 0.58, 0.066));
        c.Append(Button("PreviousPage", 0.025, 0.749, 0.15, 0.052));
        c.Append(Label("Paging", 0.18, 0.749, 0.33, 0.052, "Center", wrap: false));
        c.Append(Button("NextPage", 0.514, 0.749, 0.15, 0.052));
    }

    /// <summary>
    /// The scorecard occupies the space used by the casual modes before a fight.
    /// </summary>
    static void ArenaActions(System.Text.StringBuilder c)
    {
        int count = HubArena.MaxPits;
        for (int i = 0; i < count; i++) c.Append(Button("Court" + i, 0.681 + i * 0.291 / count, 0.213, 0.291 / count - 0.003, 0.056));
        c.Append(Button("ViewPit", 0.681, 0.273, 0.289, 0.053));
        c.Append(Label("Actions", 0.681, 0.326, 0.289, 0.048, "Center", wrap: false));
        for (int i = 0; i < 6; i++) c.Append(Button("Play" + i, 0.681, 0.378 + i * 0.071, 0.289, 0.063));

        c.Append(Widget("Widget", "Kenshi_GenericTextBoxSkin", "Scorecard", 0.681, 0.378, 0.289, 0.219));
        c.Append(ArenaInk("Clock", 0.7, 0.382, 0.25, 0.048, large: true));
        for (int i = 0; i < 2; i++)
        {
            double y = 0.430 + i * 0.079;
            c.Append(ArenaInk("Fighter" + i, 0.697, y, 0.157, 0.054, "Left VCenter"));
            c.Append(ArenaInk("Value" + i, 0.855, y, 0.10, 0.054, "Right VCenter"));
            c.Append(Widget("Widget", "Kenshi_ProgressBarEmptySkin", "Track" + i, 0.697, y + 0.053, 0.257, 0.02));
            c.Append(Widget("Widget", "Kenshi_ProgressBarFilledSkin", "Hp" + i, 0.697, y + 0.053, 0.257, 0.02));
        }

        for (int i = 0; i < 3; i++) c.Append(Button("Bout" + i, 0.681, 0.607 + i * 0.067, 0.289, 0.061));
        c.Append(Label("Rounds", 0.03, 0.829, 0.94, 0.066, "Center", wrap: false));
        c.Append(Label("Admin", 0.03, 0.817, 0.39, 0.038));
        c.Append(Label("StartHint", 0.34, 0.811, 0.63, 0.048, "Right VCenter", wrap: false));
        for (int i = 0; i < 7; i++) c.Append(Button("Ref" + i, 0.026 + i * 0.136, 0.86, 0.131, 0.056));
    }

    /// <summary>
    /// A separate page prevents hidden text inputs from intercepting public board clicks.
    /// </summary>
    static void ArenaEditor(System.Text.StringBuilder c)
    {
        c.Append("""<Widget type="Widget" skin="PanelEmpty" position_real="0 0 1 1" name="Editor">""");
        c.Append(Label("Operation", 0.10, 0.22, 0.8, 0.065, "Center", wrap: false));
        for (int i = 0; i < ArenaForm.Rows; i++)
        {
            double y = 0.30 + i * 0.089;
            c.Append(Label("Caption" + i, 0.08, y, 0.33, 0.07, wrap: false));
            c.Append(Edit("Field" + i, 0.42, y, 0.50, 0.07, 100));
            c.Append(Button("Less" + i, 0.42, y, 0.055, 0.07));
            c.Append(Label("Choice" + i, 0.48, y, 0.38, 0.07, "Center", wrap: false));
            c.Append(Button("More" + i, 0.865, y, 0.055, 0.07));
        }

        c.Append(Label("Hint", 0.08, 0.75, 0.84, 0.064, "Center", wrap: false));
        c.Append(Button("Back", 0.08, 0.827, 0.24, 0.074));
        c.Append(Button("Submit", 0.68, 0.827, 0.24, 0.074));
        c.Append("</Widget>");
    }

    /// <summary>
    /// A page of the live restoration bill, with donation limits on the same row as each resource.
    /// </summary>
    public static MyGuiLayout Hub()
    {
        var controls = new System.Text.StringBuilder();
        controls.Append(Label("HubTarget", 0.035, 0.09, 0.93, 0.06, "Center", wrap: false));
        controls.Append(Label("HubBonus", 0.035, 0.15, 0.93, 0.06, "Center", wrap: false));
        controls.Append(Label("HubCarrier", 0.035, 0.22, 0.93, 0.07, "Center", wrap: false));
        controls.Append(Label("HubQuantities", 0.55, 0.285, 0.414, 0.055, "Center", wrap: false));

        for (int row = 0; row < HubWindow.PageSize; row++)
        {
            double top = 0.35 + row * 0.10;
            controls.Append(Label("Milestone" + row, 0.04, top, 0.92, 0.085, "Center", wrap: false));
            controls.Append(Label("Resource" + row, 0.035, top, 0.255, 0.06));
            controls.Append(Label("Balance" + row, 0.29, top, 0.245, 0.06, "Right", wrap: false));
            controls.Append(Widget("Widget", "Kenshi_ProgressBarEmptySkin", "Track" + row, 0.035, top + 0.063, 0.50, 0.015));
            controls.Append(Widget("Widget", "Kenshi_ProgressBarFilledSkin", "Paid" + row, 0.035, top + 0.063, 0.50, 0.015));
            for (int i = 0; i < HubWindow.Choices; i++)
                controls.Append(Button(HubWindow.Button(row, i), 0.55 + i * 0.105, top, 0.099, 0.085));
        }

        controls.Append(Label("HubHint", 0.035, 0.735, 0.93, 0.10, "Center", wrap: false));
        controls.Append(Button("PreviousPage", 0.035, 0.865, 0.2, 0.09));
        controls.Append(Button("NextPage", 0.245, 0.865, 0.2, 0.09));
        controls.Append(Button("Arena", 0.475, 0.865, 0.25, 0.09));
        controls.Append(Button("CloseButton", 0.755, 0.865, 0.21, 0.09));
        return MyGuiReader.ParseLayout(Window(0.65, 0.62, controls.ToString()));
    }

    /// <summary>
    /// Chat titles modal dialog: available titles and active-badge controls above the unlock requirements.
    /// </summary>
    public static MyGuiLayout Titles()
    {
        var controls = new System.Text.StringBuilder();
        controls.Append(Label("TitlesAvailableHeading", 0.04, 0.085, 0.92, 0.045));
        controls.Append(Label("TitlesEmpty", 0.04, 0.14, 0.92, 0.06, "Center", wrap: false));
        for (int i = 0; i < TitlesWindow.MaxOptions; i++)
            controls.Append(Button(TitlesWindow.OptionButton(i), 0.04, 0.135 + i * 0.062, 0.92, 0.056));

        controls.Append(Label("TitlesColorLabel", 0.04, 0.455, 0.22, 0.05));
        for (int i = 0; i < TitlesWindow.ColorCount; i++)
            controls.Append(Button(TitlesWindow.ColorButton(i), 0.27 + i * 0.115, 0.452, 0.105, 0.052));

        controls.Append(Button("TitleRenew", 0.04, 0.515, 0.48, 0.055));
        controls.Append(Button("TitleHide", 0.54, 0.515, 0.42, 0.055));

        controls.Append(Label("TitlesReqHeading", 0.04, 0.585, 0.92, 0.045));
        controls.Append(Label("TitlesRequirements", 0.04, 0.635, 0.92, 0.195, "Left Top"));
        controls.Append(Button(TitlesWindow.DeliverButton(1), 0.04, 0.835, 0.295, 0.05));
        controls.Append(Button(TitlesWindow.DeliverButton(2), 0.352, 0.835, 0.295, 0.05));
        controls.Append(Button(TitlesWindow.DeliverButton(3), 0.665, 0.835, 0.295, 0.05));
        controls.Append(Button("TitleDonate", 0.04, 0.895, 0.34, 0.07));
        controls.Append(Button("CloseButton", 0.74, 0.895, 0.22, 0.07));
        return MyGuiReader.ParseLayout(Window(0.50, 0.72, controls.ToString()));
    }

    /// <summary>
    /// Review public attachments and optional contact information before opening the GitHub issue.
    /// </summary>
    public static MyGuiLayout Review() => MyGuiReader.ParseLayout(Window(0.52, 0.79, string.Concat(
        Label("lbIntro", 0.04, 0.08, 0.92, 0.065, "Center"),
        Label("lbTitleBox", 0.04, 0.15, 0.92, 0.05, "Center"),
        ReviewTick("ScreenshotTickBox", 0.21),
        ReviewTick("NavmeshTickBox", 0.27),
        ReviewTick("SaveTickBox", 0.33),
        Label("lbLogs", 0.04, 0.39, 0.92, 0.08),
        ReviewTick("DiscordTickBox", 0.48, "DiscordEditBox"),
        ReviewTick("GithubTickBox", 0.55, "GithubEditBox"),
        Label("ContactNote", 0.04, 0.62, 0.92, 0.08),
        Label("ModsNote", 0.04, 0.70, 0.92, 0.08),
        Label("StatusText", 0.04, 0.78, 0.92, 0.08),
        Button("SendButton", 0.04, 0.88, 0.49, 0.08),
        Button("PreviousButton", 0.55, 0.88, 0.19, 0.08),
        Button("CancelButton", 0.76, 0.88, 0.20, 0.08))));

    /// <summary>
    /// A checkbox, its label and an optional account field.
    /// </summary>
    static string ReviewTick(string name, double y, string? account = null) =>
        Widget("Button", "Kenshi_TickBoxSkin", name, 0.04, y, 0.05, 0.055)
        + Label("lb" + name, 0.10, y, account is null ? 0.86 : 0.41, 0.055)
        + (account is null ? "" : Edit(account, 0.52, y, 0.44, 0.055, 64));

    /// <summary>
    /// The public report questionnaire precedes the attachments and contact review.
    /// </summary>
    public static MyGuiLayout BugReport() => MyGuiReader.ParseLayout(Window(0.52, 0.86, string.Concat(
        Label("PublicHint", 0.04, 0.075, 0.92, 0.05, "Center"),
        Label("lbTitleBox", 0.04, 0.13, 0.92, 0.04),
        Edit("TitleEditBox", 0.04, 0.17, 0.92, 0.055, 100),
        Question("ActivityBox", 0.235, 0.08, 700),
        Question("BodyEditBox", 0.37, 0.115, 1800),
        Question("ExpectedBox", 0.54, 0.08, 700),
        Question("StepsBox", 0.675, 0.08, 1100),
        Label("FrequencyLabel", 0.04, 0.81, 0.43, 0.07),
        Button("FrequencyButton", 0.52, 0.81, 0.44, 0.07),
        Button("SwitchButton", 0.04, 0.90, 0.43, 0.07),
        Button("ContinueButton", 0.49, 0.90, 0.23, 0.07),
        Button("CloseButton", 0.74, 0.90, 0.22, 0.07))));

    /// <summary>
    /// A wrapped multiline answer and its prompt.
    /// </summary>
    static string Question(string name, double y, double height, int limit) =>
        Label("lb" + name, 0.04, y, 0.92, 0.045)
        + Widget("EditBox", "Kenshi_WordWrap", name, 0.04, y + 0.045, 0.92, height, "Static", "false",
            "MaxTextLength", limit.ToString(CultureInfo.InvariantCulture), "MultiLine", "true", "WordWrap", "true", "TextAlign", "Left Top");

    /// <summary>
    /// Help destinations, with secondary Discord support below the three report routes.
    /// </summary>
    public static MyGuiLayout Help() => MyGuiReader.ParseLayout(Window(0.42, 0.60, string.Concat(
        Button("UpButton", 0.05, 0.026, 0.23, 0.09),
        Button("DownButton", 0.72, 0.026, 0.23, 0.09),
        HelpRoute("AssistanceButton", "ServerHint", 0.145, "#F2CE91"),
        HelpRoute("ReportBug", "BugHint", 0.34, "#EFB49A"),
        HelpRoute("SuggestButton", "SuggestHint", 0.535, "#B4D7C6"),
        Label("CommunityHint", 0.04, 0.735, 0.92, 0.075, "Center", wrap: false),
        Button("CommunityButton", 0.05, 0.835, 0.59, 0.095),
        Button("CloseButton", 0.66, 0.835, 0.29, 0.095))));

    /// <summary>
    /// Give Faithful buttons their own large, high-contrast captions on the original dark skin.
    /// </summary>
    static string HelpRoute(string action, string hint, double y, string colour) =>
        Widget("Button", "Kenshi_Button1", action, 0.05, y, 0.90, 0.098, "TextColour", colour, "FontName", "Kenshi_StandardFont_Large")
        + Label(hint, 0.04, y + 0.10, 0.92, 0.078, "Center");

    /// <summary>
    /// Shared support form. Players see a single-pane form; admins get a ticket browser on the left and the selected ticket on the right.
    /// </summary>
    public static MyGuiLayout Tickets() => MyGuiReader.ParseLayout(Window(0.60, 0.68, string.Concat(
        Button("CharacterButton", 0.04, 0.18, 0.29, 0.07),
        Button("ItemsButton", 0.355, 0.18, 0.29, 0.07),
        Button("BuildingButton", 0.67, 0.18, 0.29, 0.07),
        Button("PlayerButton", 0.04, 0.265, 0.29, 0.07),
        Button("PerformanceButton", 0.355, 0.265, 0.29, 0.07),
        Button("OtherButton", 0.67, 0.265, 0.29, 0.07),
        Label("TicketPrompt", 0.04, 0.35, 0.92, 0.095),
        Button("SwitchButton", 0.04, 0.86, 0.35, 0.095),
        Button("EarlierButton", 0.04, 0.405, 0.20, 0.065),
        Label("MessageNumber", 0.25, 0.405, 0.50, 0.065, "Center"),
        Button("LaterButton", 0.76, 0.405, 0.20, 0.065),
        Button("ReplyButton", 0.33, 0.86, 0.14, 0.095),
        Button("ClaimButton", 0.33, 0.74, 0.13, 0.075),
        Button(TicketWindow.FilterAllButton, 0.03, 0.095, 0.135, 0.052),
        Button(TicketWindow.FilterOpenButton, 0.175, 0.095, 0.135, 0.052),
        Button(TicketWindow.FilterResolvedButton, 0.32, 0.095, 0.14, 0.052),
        List(TicketWindow.ListName, 0.03, 0.16, 0.43, 0.56),
        Label("TicketStatus", 0.04, 0.09, 0.92, 0.065, "Center"),
        Label("TicketText", 0.04, 0.17, 0.92, 0.22, "Left Top"),
        Label("TicketLabel", 0.04, 0.46, 0.92, 0.055),
        Label("TicketReply", 0.04, 0.52, 0.92, 0.27, "Left Top"),
        Widget("EditBox", "Kenshi_WordWrap", TicketWindow.Editor, 0.04, 0.52, 0.92, 0.26,
            "Static", "false", "MaxTextLength", Simulation.Replication.Protocol.TicketPage.Limit.ToString(CultureInfo.InvariantCulture),
            "MultiLine", "true", "WordWrap", "true", "TextAlign", "Left Top"),
        Label("TicketError", 0.04, 0.79, 0.92, 0.06, "Center"),
        Button("PreviousTicket", 0.04, 0.86, 0.17, 0.095), Button("NextTicket", 0.22, 0.86, 0.17, 0.095),
        Button("SubmitTicket", 0.41, 0.86, 0.34, 0.095), Button("CloseButton", 0.77, 0.86, 0.19, 0.095))));

    /// <summary>
    /// The Multiplayer window: two pages (Join and Host) of one panel, their widgets hidden by the page. Join shows the public server browser
    /// (<see cref="ServerBrowserPage"/>) with Favorite and Join IP; Host shows the saves and <see cref="ServerRulesPage"/> on the left
    /// beside the server settings on the right.
    /// </summary>
    public static MyGuiLayout Dialog() => MyGuiReader.ParseLayout(Window(0.66, 0.86, string.Concat(
        Button("JoinTabButton", 0.03, 0.082, 0.46, 0.055), Button("HostTabButton", 0.51, 0.082, 0.46, 0.055),
        Label(ServerBrowserPage.SummaryLabel, 0.03, 0.15, 0.64, 0.045),
        Button(ServerBrowserPage.FavoriteButton, 0.68, 0.148, 0.14, 0.05), Button(ServerBrowserPage.RefreshButton, 0.83, 0.148, 0.14, 0.05),
        List(ServerBrowserPage.ListName, 0.03, 0.205, 0.94, 0.49),
        Label(ServerBrowserPage.SearchLabel, 0.03, 0.71, 0.08, 0.05), Edit(ServerBrowserPage.SearchBox, 0.115, 0.708, 0.24, 0.052, 64),
        Button(ServerBrowserPage.FullButton, 0.37, 0.707, 0.16, 0.055), Button(ServerBrowserPage.BuildButton, 0.54, 0.707, 0.22, 0.055),
        Button(ServerBrowserPage.FavoritesButton, 0.77, 0.707, 0.20, 0.055),
        Label("lbSaves", 0.03, 0.15, 0.45, 0.035), List("HostSaves", 0.03, 0.188, 0.45, 0.22),
        List(ServerRulesPage.ListName, 0.03, 0.42, 0.45, 0.22), Label(ServerRulesPage.HintLabel, 0.03, 0.645, 0.45, 0.075, "Left Top"),
        Button(ServerRulesPage.SwitchButton, 0.03, 0.725, 0.16, 0.05),
        Label(ServerRulesPage.ValueLabel, 0.03, 0.725, 0.20, 0.05), Edit(ServerRulesPage.ValueBox, 0.24, 0.723, 0.24, 0.052, 4000),
        Label("lbStart", 0.50, 0.155, 0.10, 0.05), Button("StartPrev", 0.61, 0.155, 0.05, 0.05), Label("StartName", 0.67, 0.155, 0.24, 0.05, "Center"),
        Button("StartNext", 0.92, 0.155, 0.05, 0.05),
        Label("lbPort", 0.50, 0.22, 0.10, 0.05), Edit(MultiplayerDialog.PortBox, 0.61, 0.218, 0.12, 0.052, 5),
        Label("lbMaxPlayers", 0.74, 0.22, 0.13, 0.05, "Right VCenter"), Edit(MultiplayerDialog.MaxPlayersBox, 0.88, 0.218, 0.09, 0.052, 3),
        Label("lbMode", 0.50, 0.285, 0.12, 0.05), Button("ModeCoop", 0.64, 0.282, 0.15, 0.055), Button("ModeClans", 0.81, 0.282, 0.16, 0.055),
        Label("lbCharsPerPlayer", 0.50, 0.35, 0.28, 0.05), Edit(MultiplayerDialog.CharsPerPlayerBox, 0.80, 0.348, 0.10, 0.052, 4),
        Label("lbCoopFactionSize", 0.50, 0.35, 0.28, 0.05), Edit(MultiplayerDialog.CoopFactionSizeBox, 0.80, 0.348, 0.10, 0.052, 4),
        Label("lbCoopSquadSize", 0.50, 0.415, 0.15, 0.05), Edit(MultiplayerDialog.CoopSquadSizeBox, 0.66, 0.413, 0.075, 0.052, 4),
        Label("lbCoopMaxSquads", 0.745, 0.415, 0.14, 0.05, "Right VCenter"), Edit(MultiplayerDialog.CoopMaxSquadsBox, 0.895, 0.413, 0.075, 0.052, 4),
        Label("lbTransport", 0.50, 0.48, 0.15, 0.05), Button("TransportButton", 0.66, 0.477, 0.31, 0.055),
        Button(MultiplayerDialog.PublicButton, 0.50, 0.545, 0.17, 0.055),
        Label("lbServerName", 0.68, 0.547, 0.10, 0.05, "Right VCenter"),
        Edit(MultiplayerDialog.ServerNameBox, 0.79, 0.545, 0.18, 0.052, Online.ServerText.MaxNameLength),
        Label("lbAdminPassword", 0.50, 0.613, 0.18, 0.05),
        Edit(MultiplayerDialog.AdminPasswordBox, 0.69, 0.611, 0.28, 0.052, 128, "Password", "true"),
        Label("lbServerPassword", 0.50, 0.679, 0.18, 0.05),
        Edit(MultiplayerDialog.ServerPasswordBox, 0.69, 0.677, 0.28, 0.052, 128, "Password", "true"),
        Label("lbName", 0.03, 0.795, 0.12, 0.05), Edit(MultiplayerDialog.NameBox, 0.16, 0.793, 0.32, 0.052, 64),
        Button(MultiplayerDialog.AdvancedOptionsButton, 0.50, 0.793, 0.24, 0.055),
        Label("StatusText", 0.03, 0.855, 0.94, 0.05),
        Button(ServerBrowserPage.JoinIpButton, 0.34, 0.915, 0.18, 0.06),
        Button("ActionButton", 0.54, 0.915, 0.21, 0.06), Button("CancelButton", 0.77, 0.915, 0.20, 0.06))));

    /// <summary>
    /// The host menu: the mode, mutual war, the saves, Save, Quick save, Load, Import, Players (the players window), Close, and the import options
    /// page.
    /// </summary>
    public static MyGuiLayout HostMenu() => MyGuiReader.ParseLayout(Window(0.44, 0.78, string.Concat(
        Label("lbMode", 0.04, 0.085, 0.22, 0.055), Button("ModeCoop", 0.27, 0.085, 0.22, 0.055), Button("ModeClans", 0.51, 0.085, 0.22, 0.055),
        Button("MutualWarButton", 0.75, 0.085, 0.21, 0.055),
        Label("lbSaves", 0.04, 0.16, 0.92, 0.038), List("SavesList", 0.04, 0.20, 0.92, 0.32),
        Label("lbSaveName", 0.04, 0.54, 0.22, 0.055), Edit(HostMenuWindow.SaveNameBox, 0.27, 0.54, 0.69, 0.055, 80),
        Button("SaveButton", 0.04, 0.615, 0.21, 0.06), Button("QuickSaveButton", 0.265, 0.615, 0.25, 0.06),
        Button("LoadButton", 0.53, 0.615, 0.20, 0.06), Button("ImportButton", 0.745, 0.615, 0.215, 0.06),
        Button("PlayersButton", 0.04, 0.69, 0.24, 0.06), Button("CancelButton", 0.76, 0.69, 0.20, 0.06),
        Label("lbImportSave", 0.04, 0.085, 0.92, 0.055),
        Button("ImportResetButton", 0.04, 0.155, 0.92, 0.062),
        Button("ImportBuildingsButton", 0.04, 0.23, 0.92, 0.062),
        Button("ImportResearchButton", 0.04, 0.305, 0.92, 0.062),
        Button("ImportDeadNpcsButton", 0.04, 0.38, 0.92, 0.062),
        Button("ImportRelationsButton", 0.04, 0.455, 0.92, 0.062),
        Label("lbImportWarning", 0.04, 0.535, 0.92, 0.145, "Left Top"),
        Button("ConfirmImportButton", 0.50, 0.695, 0.23, 0.06), Button("BackImportButton", 0.75, 0.695, 0.21, 0.06),
        Label("StatusText", 0.04, 0.775, 0.92, 0.14))));

    /// <summary>
    /// The players window: for an admin (<see cref="ModerationWidgets"/>) the players with Kick and Mute, a reason with Warn, a ban's length
    /// with Ban and the faction recovery on the left, and on the right the bans searched, with Unban, over the warnings; for any other player the
    /// public list alone. A click on the backdrop behind them (<see cref="PlayersWindow.Backdrop"/>) leaves the player selected.
    /// </summary>
    public static MyGuiLayout Players() => MyGuiReader.ParseLayout(Window(0.84, 0.84, string.Concat(
        Widget("Widget", "PanelEmpty", PlayersWindow.Backdrop, 0, 0.08, 1, 0.92),
        Label("lbPlayers", 0.02, 0.095, 0.47, 0.035),
        Label("lbPlayerSearch", 0.02, 0.135, 0.1, 0.05), Edit(PlayersWindow.PlayerSearchBox, 0.13, 0.135, 0.36, 0.05, 64),
        List("PlayersList", 0.02, 0.195, 0.47, 0.19), List("PublicPlayers", 0.02, 0.195, 0.96, 0.655),
        Button("KickButton", 0.02, 0.395, 0.153, 0.055), Button("MuteButton", 0.183, 0.395, 0.112, 0.055),
        Button("AdminButton", 0.305, 0.395, 0.185, 0.055),
        Label("lbReason", 0.02, 0.465, 0.105, 0.055), Edit(PlayersWindow.ReasonBox, 0.132, 0.465, 0.25, 0.055, 200),
        Button("WarnButton", 0.388, 0.465, 0.102, 0.055),
        Label("lbDuration", 0.02, 0.535, 0.105, 0.055), Button("DurationPrev", 0.132, 0.535, 0.031, 0.055),
        Label("DurationName", 0.168, 0.535, 0.153, 0.055, "Center"), Button("DurationNext", 0.327, 0.535, 0.031, 0.055),
        Button("BanButton", 0.388, 0.535, 0.102, 0.055),
        Label("lbGive", 0.02, 0.605, 0.105, 0.055), Button("GivePrev", 0.132, 0.605, 0.031, 0.055),
        Label("GiveName", 0.168, 0.605, 0.153, 0.055, "Center"), Button("GiveNext", 0.327, 0.605, 0.031, 0.055),
        Button("GiveButton", 0.388, 0.605, 0.102, 0.055),
        Button("OwnerButton", 0.02, 0.675, 0.47, 0.055),
        Label("lbBans", 0.52, 0.095, 0.46, 0.035),
        Label("lbSearch", 0.52, 0.135, 0.1, 0.05), Edit(PlayersWindow.SearchBox, 0.63, 0.135, 0.35, 0.05, 64),
        List("BansList", 0.52, 0.195, 0.46, 0.19), Button("UnbanButton", 0.52, 0.395, 0.12, 0.05),
        Label("lbWarnings", 0.52, 0.465, 0.46, 0.035), List("WarningsList", 0.52, 0.5, 0.46, 0.235),
        Label("StatusText", 0.02, 0.75, 0.96, 0.1), Button("MuteVoiceButton", 0.02, 0.875, 0.15, 0.08),
        Button("IgnoreButton", 0.18, 0.875, 0.15, 0.08), Button("CancelButton", 0.86, 0.875, 0.12, 0.08))));

    /// <summary>
    /// The moderator's warning (<see cref="WarningPrompt"/>): the title large in the stamp face, the reason, who warned and when, the box the phrase is
    /// typed in and Close.
    /// </summary>
    public static MyGuiLayout Warning() => MyGuiReader.ParseLayout(Window(0.8, 0.6, string.Concat(
        Widget("TextBox", "Kenshi_TextboxStandardText", "WarningTitle", 0.03, 0.08, 0.94, 0.22,
            "TextAlign", "Center", "FontName", "Kenshi_UI_Messages", "TextColour", MyGuiColours.PanelInk),
        Widget("TextBox", "Kenshi_TextboxStandardText", "WarningReason", 0.06, 0.33, 0.88, 0.26,
            "TextAlign", "Center", "WordWrap", "true", "FontName", "Kenshi_StandardFont_Large", "TextColour", MyGuiColours.PanelInk),
        Label("WarningBy", 0.06, 0.6, 0.88, 0.05, "Center"),
        Label("lbUnderstood", 0.06, 0.68, 0.88, 0.05, "Center"),
        Edit(WarningPrompt.TypedBox, 0.3, 0.75, 0.4, 0.08, 40),
        Button("CloseButton", 0.38, 0.87, 0.24, 0.08))));

    /// <summary>
    /// The server join rules window (<see cref="ServerRulesPrompt"/>): subtitle, checkable rules list, full text of the selected rule, countdown or
    /// confirmation instruction, phrase edit box, Leave server and Accept/Close.
    /// </summary>
    public static MyGuiLayout ServerRules() => MyGuiReader.ParseLayout(Window(0.76, 0.82, string.Concat(
        Label("lbRulesSubtitle", 0.04, 0.082, 0.92, 0.04, "Center"),
        List("ServerRulesList", 0.04, 0.13, 0.92, 0.44),
        Label("RuleDetailText", 0.04, 0.585, 0.74, 0.12, "Left Top"),
        Button("CheckRuleButton", 0.80, 0.60, 0.16, 0.065),
        Label("lbRulesStatus", 0.04, 0.72, 0.92, 0.05, "Center"),
        Edit(ServerRulesPrompt.TypedBox, 0.30, 0.785, 0.40, 0.065, 40),
        Button("LeaveServerButton", 0.04, 0.885, 0.24, 0.07),
        Button("AcceptRulesButton", 0.72, 0.885, 0.24, 0.07))));

    /// <summary>
    /// The unified Clans MOTD &amp; onboarding guide window: MOTD on the left, screenshot slide carousel on the right, Continue at the bottom.
    /// </summary>
    public static MyGuiLayout Motd() => MyGuiReader.ParseLayout(Window(0.84, 0.82, string.Concat(
        Label("lbMotdHeading", 0.03, 0.09, 0.34, 0.04),
        Label("MotdText", 0.03, 0.14, 0.34, 0.70, "Left Top"),
        Button("DiscordButton", 0.03, 0.86, 0.165, 0.06),
        Button("KofiButton", 0.205, 0.86, 0.165, 0.06),
        Label("lbGuideHeading", 0.40, 0.09, 0.44, 0.04),
        Label("SlideCounter", 0.85, 0.09, 0.12, 0.04, "Right VCenter"),
        Widget("ImageBox", "ImageBox", "SlideImage", 0.40, 0.14, 0.57, 0.48),
        Label("SlideTitle", 0.40, 0.635, 0.57, 0.045),
        Label("SlideDesc", 0.40, 0.685, 0.57, 0.155, "Left Top"),
        Button("PrevButton", 0.40, 0.86, 0.15, 0.06),
        Button("NextButton", 0.57, 0.86, 0.15, 0.06),
        Button("CloseButton", 0.79, 0.86, 0.18, 0.06))));

    /// <summary>
    /// The chat panel (<see cref="FaithfulChatPanel"/>): a floating panel in the top-left corner of the screen with channel filter buttons along the
    /// top, a collapse toggle button, the lines over the message being typed, a bottom-right resize grip, and under it the <c>@</c> name drop-down.
    /// </summary>
    public static MyGuiLayout Chat()
    {
        const string text = "Kenshi_TextboxStandardText";
        string tabs = string.Concat(
            Button(FaithfulChatPanel.TabAll, 0.02, 0.03, 0.09, 0.14),
            Button(FaithfulChatPanel.TabGlobal, 0.12, 0.03, 0.12, 0.14),
            Button(FaithfulChatPanel.TabLocal, 0.25, 0.03, 0.11, 0.14),
            Button(FaithfulChatPanel.TabFaction, 0.37, 0.03, 0.12, 0.14),
            Button(FaithfulChatPanel.TabCoalition, 0.50, 0.03, 0.14, 0.14),
            Button(FaithfulChatPanel.TabWhisper, 0.50, 0.03, 0.14, 0.14),
            Button(FaithfulChatPanel.CustomTabPrefix + "0", 0.02, 0.03, 0.12, 0.14),
            Button(FaithfulChatPanel.CustomTabPrefix + "1", 0.02, 0.03, 0.12, 0.14),
            Button(FaithfulChatPanel.CustomTabPrefix + "2", 0.02, 0.03, 0.12, 0.14),
            Button(FaithfulChatPanel.CustomTabPrefix + "3", 0.02, 0.03, 0.12, 0.14),
            Button(FaithfulChatPanel.CustomTabPrefix + "4", 0.02, 0.03, 0.12, 0.14),
            Button(FaithfulChatPanel.CustomTabPrefix + "5", 0.02, 0.03, 0.12, 0.14),
            Button(FaithfulChatPanel.ChannelsButton, 0.65, 0.03, 0.08, 0.14),
            Button(FaithfulChatPanel.TitlesButton, 0.65, 0.03, 0.08, 0.14),
            Button(FaithfulChatPanel.MuteVoiceToggle, 0.74, 0.03, 0.17, 0.14),
            Button(FaithfulChatPanel.ToggleButton, 0.92, 0.03, 0.06, 0.14));
        string lines = Widget("TextBox", text, FaithfulChatPanel.LinesBox, 0.03, 0.19, 0.94, 0.61, "TextAlign", "Left Bottom", "WordWrap", "true");
        string input = Widget("TextBox", text, FaithfulChatPanel.InputBox, 0.03, 0.82, 0.89, 0.14, "TextAlign", "Left VCenter");
        string grip = Button(FaithfulChatPanel.ResizeGrip, 0.93, 0.86, 0.06, 0.12);
        string suggestions = Widget("TextBox", text, FaithfulChatPanel.SuggestionsBox, 0.06, 0.04, 0.88, 0.92, "TextAlign", "Left Top");
        return MyGuiReader.ParseLayout($"""
            <MyGUI type="Layout">
              <Widget type="Widget" skin="Kenshi_FloatingPanelSkin" position_real="0.006 0.01 0.22 0.18" layer="Middle" name="{FaithfulChatPanel.RootName}">
                {tabs}
                {lines}
                {input}
                {grip}
              </Widget>
              <Widget type="Widget" skin="Kenshi_FloatingPanelSkin" position_real="0.006 0.195 0.14 0.15" layer="Middle" name="{FaithfulChatPanel.SuggestionsRoot}">
                {suggestions}
              </Widget>
            </MyGUI>
            """);
    }

    /// <summary>
    /// The Faithful UI public channels popup (<see cref="FaithfulChatPanel.AddPopup"/>), drawn above the HUD whether typing or not.
    /// </summary>
    public static MyGuiLayout ChatPopup()
    {
        var popupItems = new System.Text.StringBuilder();
        popupItems.Append(Label(FaithfulChatPanel.PopupTitle, 0.04, 0.03, 0.78, 0.08));
        popupItems.Append(Button(FaithfulChatPanel.PopupClose, 0.85, 0.03, 0.11, 0.08));
        for (int i = 0; i < FaithfulChatPanel.PopupPageSize; i++)
        {
            double y = 0.13 + i * 0.092;
            popupItems.Append(Button(FaithfulChatPanel.PopupRowPrefix + i, 0.04, y, 0.66, 0.082));
            popupItems.Append(Button(FaithfulChatPanel.PopupActPrefix + i, 0.72, y, 0.24, 0.082));
        }
        popupItems.Append(Button(FaithfulChatPanel.PopupPrev, 0.04, 0.89, 0.24, 0.08));
        popupItems.Append(Button(FaithfulChatPanel.PopupCreate, 0.30, 0.89, 0.40, 0.08));
        popupItems.Append(Button(FaithfulChatPanel.PopupNext, 0.72, 0.89, 0.24, 0.08));
        return MyGuiReader.ParseLayout($"""
            <MyGUI type="Layout">
              <Widget type="Widget" skin="Kenshi_FloatingPanelSkin"
                      position_real="0.006 0.195 0.22 0.30" layer="Window" name="{FaithfulChatPanel.PopupRoot}">
                <Property key="Depth" value="1"/>
                {popupItems}
              </Widget>
            </MyGUI>
            """);
    }

    /// <summary>
    /// The compact proximity voice indicator panel for the Faithful UI (<see cref="FaithfulVoiceHud"/>).
    /// </summary>
    public static MyGuiLayout VoiceHud()
    {
        string text = Widget("TextBox", "Kenshi_TextboxStandardText", FaithfulVoiceHud.TextBoxName, 0.05, 0.1, 0.9, 0.8, "TextAlign", "Left Top");
        return MyGuiReader.ParseLayout($"""
            <MyGUI type="Layout">
              <Widget type="Widget" skin="Kenshi_FloatingPanelSkin" position_real="0.006 0.296 0.18 0.06" layer="Middle" name="{FaithfulVoiceHud.RootName}">
                {text}
              </Widget>
            </MyGUI>
            """);
    }

    /// <summary>
    /// The standalone Faithful trade window (<see cref="Ui.ExchangeWindow"/>): title, close button, and two side-by-side framed columns.
    /// </summary>
    public static MyGuiLayout Exchange() => MyGuiReader.ParseLayout("""
        <MyGUI type="Layout">
          <Widget type="Widget" skin="Kenshi_FloatingPanelSkin" position_real="0.18 0.14 0.64 0.70" layer="Window" name="Root">
            <Property key="Depth" value="1"/>
            <Widget type="TextBox" skin="Kenshi_TextboxPaintedText" position_real="0.02 0.014 0.86 0.065" align="HStretch Top" name="lbTitle">
              <Property key="TextAlign" value="Left VCenter"/>
              <Property key="FontName" value="Kenshi_PaintedTextFont_Large"/>
            </Widget>
            <Widget type="Button" skin="Kenshi_Button1" position_real="0.89 0.018 0.09 0.055" align="Right Top" name="CloseButton"/>
            <Widget type="Widget" skin="Kenshi_GenericTextBoxSkin" position_real="0.02 0.095 0.47 0.88" align="Stretch" name="LeftFrame">
              <Widget type="Widget" skin="PanelEmpty" position_real="0.02 0.015 0.96 0.97" align="Stretch" name="ExchangeLeftPanel"/>
            </Widget>
            <Widget type="Widget" skin="Kenshi_GenericTextBoxSkin" position_real="0.51 0.095 0.47 0.88" align="Stretch" name="RightFrame">
              <Widget type="Widget" skin="PanelEmpty" position_real="0.02 0.015 0.96 0.97" align="Stretch" name="ExchangeRightPanel"/>
            </Widget>
          </Widget>
        </MyGUI>
        """);

    /// <summary>
    /// The Faithful HUD banner shown when admin-dismantled buildings or unclaimed ingredients are waiting (<see cref="Ui.DismantleStashWindow"/>).
    /// </summary>
    public static MyGuiLayout DismantleStashBanner() => MyGuiReader.ParseLayout($"""
        <MyGUI type="Layout">
          <Widget type="Widget" skin="Kenshi_FloatingPanelSkin" position_real="0.33 0.012 0.34 0.068" layer="Middle" name="DismantleStashBanner">
            <Widget type="TextBox" skin="Kenshi_TextboxStandardText" position_real="0.03 0.08 0.68 0.42" name="DismantleStashTitle">
              <Property key="TextAlign" value="Left VCenter"/>
              <Property key="TextColour" value="{MyGuiColours.PanelInk}"/>
            </Widget>
            <Widget type="TextBox" skin="Kenshi_TextboxStandardText" position_real="0.03 0.50 0.68 0.42" name="DismantleStashDetail">
              <Property key="TextAlign" value="Left VCenter"/>
              <Property key="TextColour" value="{MyGuiColours.PanelInk}"/>
            </Widget>
            <Widget type="Button" skin="Kenshi_Button1" position_real="0.74 0.16 0.23 0.68" name="DismantleStashOpenButton"/>
          </Widget>
        </MyGUI>
        """);

    /// <summary>
    /// The standalone Faithful window for claiming ingredients from admin-dismantled buildings (<see cref="Ui.DismantleStashWindow"/>).
    /// </summary>
    public static MyGuiLayout DismantleStash() => MyGuiReader.ParseLayout("""
        <MyGUI type="Layout">
          <Widget type="Widget" skin="Kenshi_FloatingPanelSkin" position_real="0.30 0.18 0.40 0.60" layer="Window" name="Root">
            <Property key="Depth" value="1"/>
            <Widget type="TextBox" skin="Kenshi_TextboxPaintedText" position_real="0.03 0.018 0.78 0.07" align="HStretch Top" name="lbTitle">
              <Property key="TextAlign" value="Left VCenter"/>
              <Property key="FontName" value="Kenshi_PaintedTextFont_Large"/>
            </Widget>
            <Widget type="Button" skin="Kenshi_Button1" position_real="0.83 0.022 0.14 0.06" align="Right Top" name="CloseButton"/>
            <Widget type="Widget" skin="Kenshi_GenericTextBoxSkin" position_real="0.03 0.11 0.94 0.86" align="Stretch" name="DismantleStashFrame">
              <Widget type="Widget" skin="PanelEmpty" position_real="0.02 0.02 0.96 0.96" align="Stretch" name="DismantleStashPanel"/>
            </Widget>
          </Widget>
        </MyGUI>
        """);

    /// <summary>
    /// The Faithful HUD trade deal notification widget (<see cref="Ui.ExchangeWindow"/>) at top-center.
    /// </summary>
    public static MyGuiLayout TradeOfferBanner() => MyGuiReader.ParseLayout($"""
        <MyGUI type="Layout">
          <Widget type="Widget" skin="Kenshi_FloatingPanelSkin" position_real="0.33 0.012 0.34 0.068" layer="Middle" name="TradeOfferBanner">
            <Widget type="TextBox" skin="Kenshi_TextboxStandardText" position_real="0.03 0.08 0.68 0.42" name="TradeOfferTitle">
              <Property key="TextAlign" value="Left VCenter"/>
              <Property key="TextColour" value="{MyGuiColours.PanelInk}"/>
            </Widget>
            <Widget type="TextBox" skin="Kenshi_TextboxStandardText" position_real="0.03 0.50 0.68 0.42" name="TradeOfferStatus">
              <Property key="TextAlign" value="Left VCenter"/>
              <Property key="TextColour" value="{MyGuiColours.PanelInk}"/>
            </Widget>
            <Widget type="Button" skin="Kenshi_Button1" position_real="0.74 0.16 0.23 0.68" name="TradeOfferOpenButton"/>
          </Widget>
        </MyGUI>
        """);

    /// <summary>
    /// The Faithful HUD banner of the town's player shops (<see cref="Ui.TownShopsNotice"/>), below the trade offer banner.
    /// </summary>
    public static MyGuiLayout TownShopsBanner() => MyGuiReader.ParseLayout($"""
        <MyGUI type="Layout">
          <Widget type="Widget" skin="Kenshi_FloatingPanelSkin" position_real="0.38 0.088 0.24 0.04" layer="Middle" name="TownShopsBanner">
            <Widget type="TextBox" skin="Kenshi_TextboxStandardText" position_real="0.04 0.1 0.82 0.8" name="TownShopsTitle">
              <Property key="TextAlign" value="Center"/>
              <Property key="TextColour" value="{MyGuiColours.PanelInk}"/>
            </Widget>
            <Widget type="Button" skin="Kenshi_Button1" position_real="0.88 0.12 0.10 0.76" name="TownShopsClose"/>
          </Widget>
        </MyGUI>
        """);

    /// <summary>
    /// The Faithful HUD banner shown while the camera is inside the server's PvP zone and briefly after leaving it (<see cref="Ui.PvpZoneBanner"/>).
    /// </summary>
    public static MyGuiLayout PvpZoneBanner() => MyGuiReader.ParseLayout($"""
        <MyGUI type="Layout">
          <Widget type="Widget" skin="Kenshi_FloatingPanelSkin" position_real="0.38 0.012 0.24 0.036" layer="Middle" name="PvpZoneBanner">
            <Widget type="TextBox" skin="Kenshi_TextboxStandardText" position_real="0.03 0.08 0.94 0.84" name="PvpZoneTitle">
              <Property key="TextAlign" value="Center"/>
              <Property key="TextColour" value="{MyGuiColours.PanelInk}"/>
              <Property key="NeedMouse" value="false"/>
            </Widget>
          </Widget>
        </MyGUI>
        """);

    /// <summary>
    /// The Faithful HUD notification widget for incoming player pick-up offers (<see cref="Ui.CarryOfferBanner"/>), below the town shops banner.
    /// </summary>
    public static MyGuiLayout CarryOfferBanner() => MyGuiReader.ParseLayout($"""
        <MyGUI type="Layout">
          <Widget type="Widget" skin="Kenshi_FloatingPanelSkin" position_real="0.31 0.136 0.38 0.072" layer="Middle" name="CarryOfferBanner">
            <Widget type="TextBox" skin="Kenshi_TextboxStandardText" position_real="0.03 0.08 0.56 0.42" name="CarryOfferTitle">
              <Property key="TextAlign" value="Left VCenter"/>
              <Property key="TextColour" value="{MyGuiColours.PanelInk}"/>
            </Widget>
            <Widget type="TextBox" skin="Kenshi_TextboxStandardText" position_real="0.03 0.50 0.56 0.42" name="CarryOfferDetail">
              <Property key="TextAlign" value="Left VCenter"/>
              <Property key="TextColour" value="{MyGuiColours.PanelInk}"/>
            </Widget>
            <Widget type="Button" skin="Kenshi_Button1" position_real="0.61 0.16 0.18 0.68" name="CarryOfferAcceptButton"/>
            <Widget type="Button" skin="Kenshi_Button1" position_real="0.80 0.16 0.18 0.68" name="CarryOfferDeclineButton"/>
          </Widget>
        </MyGUI>
        """);

    /// <summary>
    /// The Faithful shop sign picker (<see cref="Building.ShopSignPicker"/>): a floating panel at the top right, clear of the building panel and its
    /// storage window, with its title, the search box, the list of signs (No sign first) and Close; not modal, so the camera can be turned to the
    /// shop meanwhile.
    /// </summary>
    public static MyGuiLayout ShopSignPicker() => MyGuiReader.ParseLayout($"""
        <MyGUI type="Layout">
          <Widget type="Widget" skin="Kenshi_FloatingPanelSkin" position_real="0.74 0.1 0.24 0.38" layer="Window" name="Root">
            <Widget type="TextBox" skin="Kenshi_TextboxPaintedText" position_real="0.02 0.012 0.96 0.07" name="lbTitle">
              <Property key="TextAlign" value="Center"/>
              <Property key="FontName" value="Kenshi_PaintedTextFont_Large"/>
            </Widget>
            <Widget type="EditBox" skin="Kenshi_EditBox" position_real="0.05 0.1 0.9 0.06" name="{Building.ShopSignPicker.SearchName}">
              <Property key="MaxTextLength" value="40"/>
            </Widget>
            <Widget type="MultiListBox" skin="Kenshi_MultiListBox" position_real="0.05 0.18 0.9 0.68" name="{Building.ShopSignPicker.ListName}"/>
            <Widget type="Button" skin="Kenshi_Button1" position_real="0.55 0.89 0.4 0.08" name="CancelButton"/>
          </Widget>
        </MyGUI>
        """);

    #endregion

    #region Added buttons

    /// <summary>
    /// The distance from one ESC menu button to the next, in button heights, when the layout file does not have its buttons one under the other (the
    /// game's own file: 0.145 of the panel for a height of 0.131).
    /// </summary>
    const float DefaultMenuPitch = 1.11f;

    /// <summary>
    /// The title layout with <see cref="TitleButton"/> after Import game (a copy of it), the column of buttons spaced again for one more. The Meitou
    /// title places its own buttons and does not show Import game.
    /// </summary>
    public static MyGuiLayout WithTitleButton(MyGuiLayout title)
    {
        var root = title.Roots[0];
        var background = root.Children[0];
        var import = background.Children.First(w => w.Name == "ImportGameButton");
        var added = import with { Name = TitleButton, Properties = new Dictionary<string, string>(import.Properties) { ["Caption"] = "MULTIPLAYER (EXPERIMENTAL)" } };
        var replays = import with { Name = "ReplaysButton", Properties = new Dictionary<string, string>(import.Properties) { ["Caption"] = "REPLAYS" } };
        var order = new[] { "ContinueButton", "NewGameButton", "LoadGameButton", "ImportGameButton", TitleButton, "ReplaysButton", "OptionsButton", "CreditsButton", "ExitButton" };
        var buttons = background.Children.Append(added).Append(replays).Where(w => order.Contains(w.Name)).ToDictionary(w => w.Name);
        const double top = 0.1, bottom = 0.9;
        double height = buttons["ExitButton"].Position.Height, pitch = (bottom - top - height) / (order.Length - 1);
        var spaced = order.Select((name, i) => buttons[name] with { Position = buttons[name].Position with { Y = (float)(top + i * pitch) } }).ToList();
        var others = background.Children.Where(w => !order.Contains(w.Name));
        var widened = background with { Children = [.. spaced, .. others] };
        return title with { Roots = [root with { Children = [widened, .. root.Children.Skip(1)] }, .. title.Roots.Skip(1)] };
    }

    /// <summary>
    /// The game menu layout with <see cref="MenuButton"/>, <see cref="UnstuckButton"/> and room for Restart after Load game.
    /// </summary>
    public static MyGuiLayout WithMenuButton(MyGuiLayout menu)
    {
        var root = menu.Roots[0];
        var panel = root.Children.First(w => w.Name == MenuPanel);
        var load = panel.Children.First(w => w.Name == "LoadGameButton");
        var replays = load with { Name = "ReplaysButton", Properties = new Dictionary<string, string>(load.Properties) { ["Caption"] = "REPLAYS" } };
        var host = load with { Name = MenuButton, Properties = new Dictionary<string, string>(load.Properties) { ["Caption"] = "HOST MENU" } };
        var tickets = load with { Name = TicketWindow.Button };
        var unstuck = load with { Name = UnstuckButton, Properties = new Dictionary<string, string>(load.Properties) { ["Caption"] = "UNSTUCK" } };
        var restart = load with { Name = RestartButton, Properties = new Dictionary<string, string>(load.Properties) { ["Caption"] = "RESTART" } };
        var ordered = panel.Children
            .TakeWhile(w => w.Name != "OptionsButton")
            .Append(replays)
            .Append(host)
            .Append(unstuck)
            .Append(tickets)
            .Append(restart)
            .Concat(panel.Children.SkipWhile(w => w.Name != "OptionsButton"))
            .ToList();
        var filled = panel with { Children = ordered };

        return menu with { Roots = [root with { Children = [.. root.Children.Select(w => w.Name == panel.Name ? filled : w)] }, .. menu.Roots.Skip(1)] };
    }

    /// <summary>
    /// Lays the ESC menu's shown buttons (those not in <paramref name="b"/>'s hidden ones) one under the other at the layout file's own button size,
    /// distance, margins and gap above the last (RESUME), and grows or shrinks the panel around its middle to hold them, <paramref name="scale"/>
    /// times its size (clamped to the viewport).
    /// </summary>
    public static void PlaceMenuButtons(MyGuiLayout menu, UiBindings b, float scale)
    {
        var panel = menu.Roots[0].Children.First(w => w.Name == MenuPanel);
        var buttons = panel.Children.Where(w => w.Type == "Button").OrderBy(w => w.Position.Y).ToList();
        var file = buttons
            .Where(w => w.Name is not (MenuButton or UnstuckButton or TicketWindow.Button or RestartButton))
            .Select(w => w.Position)
            .ToList();
        var shown = buttons.Where(w => !b.Hidden.Contains(w.Name)).ToList();
        if (file.Count == 0 || shown.Count == 0) return;

        float margin = Math.Max(0, file[0].Y), unit = file[0].Height, pitch = file.Count > 1 ? file[1].Y - file[0].Y : 0;
        if (pitch < unit) pitch = unit * DefaultMenuPitch;
        float apart = file.Count > 2 ? Math.Max(0, file[^1].Y - file[^2].Y - pitch) : 0, below = Math.Max(0, 1 - file[^1].Y - file[^1].Height);
        float height = margin + (shown.Count - 1) * pitch + apart + unit + below;
        for (int i = 0; i < shown.Count; i++)
        {
            float y = margin + i * pitch + (i == shown.Count - 1 ? apart : 0);
            b.RelativePositions[shown[i]] = shown[i].Position with { Y = y / height, Height = unit / height };
        }

        var outer = panel.Position;
        float w = MathF.Min(1, outer.Width * scale), h = MathF.Min(1, outer.Height * height * scale);
        float x = Math.Clamp(outer.X - (w - outer.Width) / 2, 0, 1 - w);
        float top = Math.Clamp(outer.Y - (h - outer.Height) / 2, 0, 1 - h);
        b.RelativePositions[panel] = new(x, top, w, h);
    }

    #endregion
}
