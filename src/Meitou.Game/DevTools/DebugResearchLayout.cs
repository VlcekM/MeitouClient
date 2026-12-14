using Meitou.Data.Ui;

namespace Meitou.Game.DevTools;

/// <summary>
/// The Research cheat window's layout (<see cref="DebugResearchWindow"/>): a search box and status filter buttons across the top; four columns for
/// player factions, research categories, technologies, and selected-tech details with Unlock/Forget actions; and prominent Unlock All and Reset All
/// admin buttons with a status line along the bottom.
/// </summary>
static class DebugResearchLayout
{
    #region Names

    /// <summary>
    /// The screen's id.
    /// </summary>
    internal const string Screen = "debug-research";

    /// <summary>
    /// The window's root widget (its caption).
    /// </summary>
    internal const string Root = "Root";

    /// <summary>
    /// The search label, input box, and clear button.
    /// </summary>
    internal const string SearchLabel = "SearchLabel", SearchBox = "SearchBox", ClearButton = "ClearButton";

    /// <summary>
    /// The status filter buttons (All, Unlocked, Locked) and right-aligned unlock counter.
    /// </summary>
    internal const string FilterAllButton = "FilterAllButton", FilterUnlockedButton = "FilterUnlockedButton",
        FilterLockedButton = "FilterLockedButton", SummaryText = "SummaryText";

    /// <summary>
    /// The headings over the four columns.
    /// </summary>
    internal const string FactionsHead = "FactionsHead", CategoriesHead = "CategoriesHead", TechsHead = "TechsHead", DetailHead = "DetailHead";

    /// <summary>
    /// The player factions list, research categories list, and filtered technologies list.
    /// </summary>
    internal const string FactionsList = "FactionsList", CategoriesList = "CategoriesList", TechsList = "TechsList";

    /// <summary>
    /// The selected technology's details text and the empty-list placeholder over <see cref="TechsList"/>.
    /// </summary>
    internal const string DetailText = "DetailText", TechsEmpty = "TechsEmpty";

    /// <summary>
    /// Single-technology Unlock and Forget buttons below the detail panel.
    /// </summary>
    internal const string UnlockButton = "UnlockButton", ForgetButton = "ForgetButton";

    /// <summary>
    /// Prominent faction-wide Unlock All and Reset All buttons, status feedback line, and bottom help line.
    /// </summary>
    internal const string UnlockAllButton = "UnlockAllButton", ResetAllButton = "ResetAllButton",
        StatusText = "StatusText", HelpText = "HelpText";

    /// <summary>
    /// Button action strings.
    /// </summary>
    internal const string ClearAction = "clear-search", FilterAllAction = "filter-all", FilterUnlockedAction = "filter-unlocked",
        FilterLockedAction = "filter-locked", UnlockAction = "unlock-one", ForgetAction = "forget-one",
        UnlockAllAction = "unlock-all", ResetAllAction = "reset-all";

    #endregion

    #region Sizes

    /// <summary>
    /// The window's size in layout pixels (at a 1080 line screen); it shrinks to the room above the squad bar.
    /// </summary>
    internal const float WindowWidth = 1280, WindowHeight = 620;

    #endregion

    #region Layout

    /// <summary>
    /// Builds the Research cheat window's MyGUI layout.
    /// </summary>
    internal static MyGuiLayout Build() => MyGuiReader.ParseLayout($"""
        <MyGUI type="Layout">
          <Widget type="Window" skin="Kenshi_WindowCX" position_real="0 0 0.66 0.62" layer="Window" name="{Root}">
            <Property key="Caption" value="RESEARCH"/>
            {TopBar()}
            {Columns()}
            {BottomBar()}
          </Widget>
        </MyGUI>
        """);

    /// <summary>
    /// Top search bar, status filter toggles, and right-aligned tech counter.
    /// </summary>
    static string TopBar() => $"""
        {DebugWindowParts.Label(SearchLabel, "0.012 0.014 0.075 0.058", "Right VCenter")}
        <Widget type="EditBox" skin="Kenshi_EditBox" position_real="0.092 0.014 0.285 0.058" name="{SearchBox}">
          <Property key="MaxTextLength" value="48"/><Property key="TextAlign" value="Left VCenter"/>
        </Widget>
        <Widget type="Button" skin="Kenshi_Button1" position_real="0.383 0.014 0.068 0.058" name="{ClearButton}"/>
        <Widget type="Button" skin="Kenshi_Button1" position_real="0.468 0.014 0.072 0.058" name="{FilterAllButton}"/>
        <Widget type="Button" skin="Kenshi_Button1" position_real="0.546 0.014 0.100 0.058" name="{FilterUnlockedButton}"/>
        <Widget type="Button" skin="Kenshi_Button1" position_real="0.652 0.014 0.086 0.058" name="{FilterLockedButton}"/>
        {DebugWindowParts.Label(SummaryText, "0.745 0.014 0.243 0.058", "Right VCenter")}
        """;

    /// <summary>
    /// Four columns: player factions, categories, technologies, and selected-technology details with Unlock/Forget buttons.
    /// </summary>
    static string Columns() => $"""
        {DebugWindowParts.Heading(FactionsHead, "0.012 0.084 0.195 0.044")}
        {DebugWindowParts.Heading(CategoriesHead, "0.217 0.084 0.165 0.044")}
        {DebugWindowParts.Heading(TechsHead, "0.392 0.084 0.338 0.044")}
        {DebugWindowParts.Heading(DetailHead, "0.740 0.084 0.248 0.044")}
        <Widget type="ListBox" skin="Kenshi_ListBoxEmpty" position_real="0.012 0.134 0.195 0.676" name="{FactionsList}"/>
        <Widget type="ListBox" skin="Kenshi_ListBoxEmpty" position_real="0.217 0.134 0.165 0.676" name="{CategoriesList}"/>
        <Widget type="ListBox" skin="Kenshi_ListBoxEmpty" position_real="0.392 0.134 0.338 0.676" name="{TechsList}"/>
        {DebugWindowParts.Label(TechsEmpty, "0.402 0.410 0.318 0.100", "Center")}
        {DebugWindowParts.Label(DetailText, "0.746 0.134 0.236 0.592", "Left Top")}
        <Widget type="Button" skin="Kenshi_Button1" position_real="0.740 0.738 0.120 0.072" name="{UnlockButton}"/>
        <Widget type="Button" skin="Kenshi_Button1" position_real="0.868 0.738 0.120 0.072" name="{ForgetButton}"/>
        """;

    /// <summary>
    /// Bottom admin bar: big Unlock All and Reset All buttons, status feedback, and help text.
    /// </summary>
    static string BottomBar() => $"""
        <Widget type="Button" skin="Kenshi_Button1" position_real="0.012 0.828 0.215 0.080" name="{UnlockAllButton}"/>
        <Widget type="Button" skin="Kenshi_Button1" position_real="0.237 0.828 0.185 0.080" name="{ResetAllButton}"/>
        {DebugWindowParts.Label(StatusText, "0.435 0.828 0.553 0.080", "Left VCenter")}
        {DebugWindowParts.Label(HelpText, "0.012 0.920 0.976 0.066", "Left VCenter")}
        """;

    #endregion
}
