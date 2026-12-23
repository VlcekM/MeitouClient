using System.Globalization;
using System.Text;
using Meitou.Data.Ui;

namespace Meitou.Game.DevTools;

/// <summary>
/// The Faction relations debug window's layout (<see cref="DebugRelationsEditor"/>): search boxes across the top for the edited faction and the
/// target factions, the selectable factions list on the left, a scroll view of target factions with a -100 to 100 slider and number box per row on
/// the right, and an "All factions" bulk slider, status text and help line along the bottom. The target rows follow the filtered target factions, so
/// the layout is rebuilt when the subject faction or target search changes.
/// </summary>
static class DebugRelationsLayout
{
    #region Names

    /// <summary>
    /// The screen's id.
    /// </summary>
    internal const string Screen = "debug-relations";

    /// <summary>
    /// The window's root widget (its caption).
    /// </summary>
    internal const string Root = "Root";

    /// <summary>
    /// The subject faction search's label, input box and clear button.
    /// </summary>
    internal const string SubjectSearchLabel = "SubjectSearchLabel", SubjectSearchBox = "SubjectSearchBox", SubjectClearButton = "SubjectClearButton";

    /// <summary>
    /// The target faction search's label, input box and clear button.
    /// </summary>
    internal const string TargetSearchLabel = "TargetSearchLabel", TargetSearchBox = "TargetSearchBox", TargetClearButton = "TargetClearButton";

    /// <summary>
    /// The column headings over the subject list and target relations scroll view.
    /// </summary>
    internal const string SubjectsHead = "SubjectsHead", TargetsHead = "TargetsHead";

    /// <summary>
    /// The subject factions list and its empty placeholder.
    /// </summary>
    internal const string SubjectsList = "SubjectsList", SubjectsEmpty = "SubjectsEmpty";

    /// <summary>
    /// The target relations scroll view and its empty placeholder.
    /// </summary>
    internal const string TargetsView = "TargetsView", TargetsEmpty = "TargetsEmpty";

    /// <summary>
    /// The widget name prefixes for each target row inside <see cref="TargetsView"/>, followed by the row index.
    /// </summary>
    internal const string RowPanelName = "RelRow", RowNamePrefix = "RelName", RowBarPrefix = "RelBar",
        RowValuePrefix = "RelValue", RowInfoPrefix = "RelInfo";

    /// <summary>
    /// The bottom bar's "All factions" label, slider, number box, apply button, status line and help line.
    /// </summary>
    internal const string AllLabel = "AllLabel", AllBar = "AllBar", AllValue = "AllValue",
        ApplyAllButton = "ApplyAllButton", StatusText = "StatusText", HelpText = "HelpText";

    /// <summary>
    /// Action names raised by buttons and EditBox Enter submissions.
    /// </summary>
    internal const string SubjectClearAction = "clear-subject-search", TargetClearAction = "clear-target-search",
        ApplyAllAction = "apply-all", RowSubmitAction = "relation-set", AllSubmitAction = "all-set";

    #endregion

    #region Sizes

    /// <summary>
    /// The window's size in layout pixels (at a 1080 line screen); it shrinks to the room above the squad bar.
    /// </summary>
    internal const float WindowWidth = 1280, WindowHeight = 640;

    /// <summary>
    /// Height of one target relation row inside <see cref="TargetsView"/>, in layout pixels.
    /// </summary>
    internal const float RowHeight = 44;

    /// <summary>
    /// Relation bounds and slider range (slider position 0..200 maps to -100..100).
    /// </summary>
    internal const int RelationMin = -100, RelationMax = 100, SliderRange = RelationMax - RelationMin + 1;

    /// <summary>
    /// Window caption prefix; the selected faction's name is appended when one is selected.
    /// </summary>
    internal const string Caption = "FACTION RELATIONS";

    /// <summary>
    /// The window caption for <paramref name="factionName"/>.
    /// </summary>
    internal static string CaptionFor(string factionName) => factionName.Length > 0 ? $"{Caption} - {factionName}" : Caption;

    #endregion

    #region Layout

    /// <summary>
    /// Builds the Faction relations layout with <paramref name="rowCount"/> target rows inside <see cref="TargetsView"/>.
    /// </summary>
    internal static MyGuiLayout Build(int rowCount) => MyGuiReader.ParseLayout($"""
        <MyGUI type="Layout">
          <Widget type="Window" skin="Kenshi_WindowCX" position_real="0 0 0.66 0.62" layer="Window" name="{Root}">
            <Property key="Caption" value="{Caption}"/>
            {TopBar()}
            {Columns(rowCount)}
            {BottomBar()}
          </Widget>
        </MyGUI>
        """);

    /// <summary>
    /// Top bar: subject faction search on the left, target faction search on the right.
    /// </summary>
    static string TopBar() => $"""
        {DebugWindowParts.Label(SubjectSearchLabel, "0.012 0.014 0.065 0.058", "Right VCenter")}
        {EditBox(SubjectSearchBox, "0.082 0.014 0.155 0.058", 40, "Left VCenter")}
        <Widget type="Button" skin="Kenshi_Button1" position_real="0.242 0.014 0.065 0.058" name="{SubjectClearButton}"/>
        {DebugWindowParts.Label(TargetSearchLabel, "0.320 0.014 0.115 0.058", "Right VCenter")}
        {EditBox(TargetSearchBox, "0.440 0.014 0.475 0.058", 40, "Left VCenter")}
        <Widget type="Button" skin="Kenshi_Button1" position_real="0.923 0.014 0.065 0.058" name="{TargetClearButton}"/>
        """;

    /// <summary>
    /// Two columns: the subject factions list on the left and the target relations scroll view on the right.
    /// </summary>
    static string Columns(int rowCount) => $"""
        {DebugWindowParts.Heading(SubjectsHead, "0.012 0.084 0.295 0.044")}
        {DebugWindowParts.Heading(TargetsHead, "0.320 0.084 0.668 0.044")}
        <Widget type="ListBox" skin="Kenshi_ListBoxEmpty" position_real="0.012 0.134 0.295 0.676" name="{SubjectsList}"/>
        {DebugWindowParts.Label(SubjectsEmpty, "0.022 0.410 0.275 0.100", "Center")}
        <Widget type="ScrollView" skin="Kenshi_ScrollViewEmptyLight" position_real="0.320 0.134 0.668 0.676" name="{TargetsView}">
          <Property key="VisibleHScroll" value="false"/><Property key="VisibleVScroll" value="true"/><Property key="CanvasAlign" value="Left Top"/>
          {TargetRows(rowCount)}
        </Widget>
        {DebugWindowParts.Label(TargetsEmpty, "0.330 0.410 0.648 0.100", "Center")}
        """;

    /// <summary>
    /// Bottom bar: "All factions" bulk slider, value box, Apply All button, status text and help line.
    /// </summary>
    static string BottomBar() => $"""
        {DebugWindowParts.Label(AllLabel, "0.012 0.824 0.090 0.074", "Right VCenter")}
        <Widget type="ScrollBar" skin="Kenshi_ScrollBar" position_real="0.108 0.824 0.200 0.074" name="{AllBar}">
          <Property key="Range" value="{SliderRange}"/><Property key="MoveToClick" value="true"/><Property key="WheelPage" value="0"/>
        </Widget>
        {EditBox(AllValue, "0.316 0.824 0.062 0.074", 6, "Center", AllSubmitAction)}
        <Widget type="Button" skin="Kenshi_Button1" position_real="0.386 0.824 0.112 0.074" name="{ApplyAllButton}"/>
        {DebugWindowParts.Label(StatusText, "0.512 0.824 0.476 0.074", "Left VCenter")}
        {DebugWindowParts.Label(HelpText, "0.012 0.910 0.976 0.074", "Left VCenter")}
        """;

    /// <summary>
    /// Builds <paramref name="rowCount"/> target faction rows, each with name, -100..100 slider, number box and standing/direction label.
    /// Positions are baked into <c>position_real</c> so per-frame binding never has to walk the widget tree.
    /// </summary>
    static string TargetRows(int rowCount)
    {
        if (rowCount <= 0) return "";

        var xml = new StringBuilder(rowCount * 420);
        string h = (1f / rowCount).ToString("G9", CultureInfo.InvariantCulture);
        for (int n = 0; n < rowCount; n++)
        {
            string i = n.ToString(CultureInfo.InvariantCulture);
            string y = ((float)n / rowCount).ToString("G9", CultureInfo.InvariantCulture);
            xml.AppendLine($"""
                <Widget type="Widget" skin="PanelEmpty" position_real="0 {y} 1 {h}" name="{RowPanelName}{i}">
                  <Widget type="TextBox" skin="Kenshi_TextboxStandardText" position_real="0.015 0.08 0.340 0.84" name="{RowNamePrefix}{i}">
                    <Property key="TextAlign" value="Left VCenter"/><Property key="TextColour" value="{MyGuiColours.PanelInk}"/>
                  </Widget>
                  <Widget type="ScrollBar" skin="Kenshi_ScrollBar" position_real="0.365 0 0.320 1" name="{RowBarPrefix}{i}">
                    <Property key="Range" value="{SliderRange}"/><Property key="MoveToClick" value="true"/><Property key="WheelPage" value="0"/>
                  </Widget>
                  {EditBox(RowValuePrefix + i, "0.700 0.08 0.095 0.84", 6, "Center", RowSubmitAction)}
                  <Widget type="TextBox" skin="Kenshi_TextboxStandardText" position_real="0.810 0.08 0.175 0.84" name="{RowInfoPrefix}{i}">
                    <Property key="TextAlign" value="Left VCenter"/><Property key="TextColour" value="{MyGuiColours.PanelInk}"/>
                  </Widget>
                </Widget>
                """);
        }

        return xml.ToString();
    }

    /// <summary>
    /// A one-line EditBox of at most <paramref name="length"/> characters, with an optional Enter submit action.
    /// </summary>
    static string EditBox(string name, string position, int length, string align, string? submitAction = null)
    {
        string submit = submitAction is null ? "" : $"""<Property key="SubmitAction" value="{submitAction}"/>""";
        return $"""
            <Widget type="EditBox" skin="Kenshi_EditBox" position_real="{position}" name="{name}">
              <Property key="MaxTextLength" value="{length}"/><Property key="TextAlign" value="{align}"/>{submit}
            </Widget>
            """;
    }

    #endregion
}
