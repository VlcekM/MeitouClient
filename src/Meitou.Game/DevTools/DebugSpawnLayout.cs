using Meitou.Data.Ui;

namespace Meitou.Game.DevTools;

/// <summary>
/// The Spawn window's layout: a search box for the records and one for the factions across the top; under them the kinds, the records of the picked
/// kind, the picked one's portraits and what it is made of, and the factions as four columns; the count with its steps, the spawn button and the
/// last result at the bottom (<see cref="DebugSpawnWindow"/>). The layout never changes: its lists and texts are bound.
/// </summary>
static class DebugSpawnLayout
{
    #region Names

    /// <summary>
    /// The screen's id.
    /// </summary>
    internal const string Screen = "debug-spawn";

    /// <summary>
    /// The window's root widget (its caption).
    /// </summary>
    internal const string Root = "Root";

    /// <summary>
    /// The record search's label, its box and the button that empties it.
    /// </summary>
    internal const string SearchLabel = "SearchLabel", SearchBox = "SearchBox", ClearButton = "ClearButton";

    /// <summary>
    /// The faction search's label and its box.
    /// </summary>
    internal const string FactionSearchLabel = "FactionSearchLabel", FactionSearchBox = "FactionSearchBox";

    /// <summary>
    /// The headings over the four columns.
    /// </summary>
    internal const string KindsHead = "KindsHead", RecordsHead = "RecordsHead", DetailHead = "DetailHead", FactionsHead = "FactionsHead";

    /// <summary>
    /// The kinds list, the list of the picked kind's records and the factions list.
    /// </summary>
    internal const string KindsList = "KindsList", RecordsList = "RecordsList", FactionsList = "FactionsList";

    /// <summary>
    /// What the picked record is made of, and the text shown over the records list while it has nothing to show.
    /// </summary>
    internal const string DetailText = "DetailText", RecordsEmpty = "RecordsEmpty";

    /// <summary>
    /// The empty box at the top of the details column the portraits of the picked record are laid out in.
    /// </summary>
    internal const string PortraitArea = "PortraitArea";

    /// <summary>
    /// The count's label, its box and the buttons that step it down and up.
    /// </summary>
    internal const string CountLabel = "CountLabel", CountBox = "CountBox", LessButton = "LessButton", MoreButton = "MoreButton";

    /// <summary>
    /// The button that spawns, and the line that says what the last spawn did.
    /// </summary>
    internal const string SpawnButton = "SpawnButton", StatusText = "StatusText";

    /// <summary>
    /// The line at the bottom that says where a spawn goes and what the count means.
    /// </summary>
    internal const string HelpText = "HelpText";

    /// <summary>
    /// The actions the buttons raise.
    /// </summary>
    internal const string ClearAction = "clear-search", LessAction = "count-less", MoreAction = "count-more", SpawnAction = "spawn";

    #endregion

    #region Sizes

    /// <summary>
    /// The window's size in layout pixels (at a 1080 line screen); it shrinks to the room above the squad bar.
    /// </summary>
    internal const float WindowWidth = 1280, WindowHeight = 600;

    #endregion

    #region Layout

    /// <summary>
    /// The window's layout.
    /// </summary>
    internal static MyGuiLayout Build() => MyGuiReader.ParseLayout($"""
        <MyGUI type="Layout">
          <Widget type="Window" skin="Kenshi_WindowCX" position_real="0 0 0.62 0.6" layer="Window" name="{Root}">
            <Property key="Caption" value="SPAWN"/>
            {DebugWindowParts.Label(SearchLabel, "0.012 0.012 0.1 0.062", "Right VCenter")}
            {EditBox(SearchBox, "0.117 0.012 0.27 0.062", 40)}
            <Widget type="Button" skin="Kenshi_Button1" position_real="0.392 0.012 0.075 0.062" name="{ClearButton}"/>
            {DebugWindowParts.Label(FactionSearchLabel, "0.6 0.012 0.14 0.062", "Right VCenter")}
            {EditBox(FactionSearchBox, "0.745 0.012 0.243 0.062", 40)}
            {Columns()}
            {BottomRow()}
          </Widget>
        </MyGUI>
        """);

    /// <summary>
    /// The four columns: their headings, the three lists, the detail text and the records list's empty text.
    /// </summary>
    static string Columns() => $"""
        {DebugWindowParts.Heading(KindsHead, "0.012 0.085 0.14 0.05")}
        {DebugWindowParts.Heading(RecordsHead, "0.165 0.085 0.3 0.05")}
        {DebugWindowParts.Heading(DetailHead, "0.48 0.085 0.252 0.05")}
        {DebugWindowParts.Heading(FactionsHead, "0.745 0.085 0.243 0.05")}
        <Widget type="ListBox" skin="Kenshi_ListBoxEmpty" position_real="0.012 0.14 0.14 0.66" name="{KindsList}"/>
        <Widget type="ListBox" skin="Kenshi_ListBoxEmpty" position_real="0.165 0.14 0.3 0.66" name="{RecordsList}"/>
        {DebugWindowParts.Label(RecordsEmpty, "0.175 0.4 0.28 0.1", "Center")}
        {DebugWindowParts.Label(PortraitArea, "0.488 0.14 0.24 0.3", "Left Top")}
        {DebugWindowParts.Label(DetailText, "0.488 0.46 0.24 0.34", "Left Top")}
        <Widget type="ListBox" skin="Kenshi_ListBoxEmpty" position_real="0.745 0.14 0.243 0.66" name="{FactionsList}"/>
        """;

    /// <summary>
    /// The bottom row (the count, its steps, the spawn button and the last result) and the help line under it.
    /// </summary>
    static string BottomRow() => $"""
        {DebugWindowParts.Label(CountLabel, "0.012 0.82 0.07 0.07", "Right VCenter")}
        <Widget type="Button" skin="Kenshi_Button1" position_real="0.087 0.82 0.04 0.07" name="{LessButton}"/>
        {EditBox(CountBox, "0.132 0.82 0.06 0.07", 2)}
        <Widget type="Button" skin="Kenshi_Button1" position_real="0.197 0.82 0.04 0.07" name="{MoreButton}"/>
        <Widget type="Button" skin="Kenshi_Button1" position_real="0.25 0.82 0.12 0.07" name="{SpawnButton}"/>
        {DebugWindowParts.Label(StatusText, "0.385 0.82 0.603 0.07", "Left VCenter")}
        {DebugWindowParts.Label(HelpText, "0.012 0.905 0.976 0.085", "Left VCenter")}
        """;

    /// <summary>
    /// A one-line text box of at most <paramref name="length"/> characters.
    /// </summary>
    static string EditBox(string name, string position, int length) => $"""
        <Widget type="EditBox" skin="Kenshi_EditBox" position_real="{position}" name="{name}">
          <Property key="MaxTextLength" value="{length}"/><Property key="TextAlign" value="Left VCenter"/>
        </Widget>
        """;

    #endregion
}
