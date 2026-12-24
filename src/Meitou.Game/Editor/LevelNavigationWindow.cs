using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Data.World;
using Meitou.Game.DevTools;
using Meitou.Game.Ui;
using Meitou.Localisation;

namespace Meitou.Game.Editor;

/// <summary>
/// The level editor's "Navigation" window (the original's Navmesh Tools, docs/game/level-editor.md): NavMesh tab ("Regenerate sector") and Roads
/// tab (Foliage removal toggle, Render all, Render selection, Erase selection, Project roads, Validate road network, Hidden tick and Road width
/// slider/box).
/// </summary>
sealed class LevelNavigationWindow(PlayerInterface player, LevelEditorPanel panel)
{
    #region Names and layout constants

    /// <summary>
    /// The screen's id.
    /// </summary>
    internal const string Screen = "levelnav";

    /// <summary>
    /// The window's widget names.
    /// </summary>
    const string Root = "Root", TabNav = "tab_navmesh", TabRoads = "tab_roads",
        PanelNav = "panel_navmesh", PanelRoads = "panel_roads",
        RegenerateButton = "regenerate", FoliageButton = "foliage",
        RenderAllButton = "render_all", RenderSelButton = "render_sel", EraseSelButton = "erase_sel",
        ProjectButton = "project", ValidateButton = "validate",
        HiddenButton = "hidden", WidthLabel = "width_label", WidthBar = "width_bar", WidthBox = "width_box",
        WidthSubmit = "road-width";

    /// <summary>
    /// The window's size at 1920×1080 (matching the original's 384×367) and top offset below the editor bar.
    /// </summary>
    internal static readonly Vector2 WindowSize = new(384, 367);

    /// <summary>
    /// Top Y offset at 1920×1080 (the original's 108).
    /// </summary>
    const float TopOffset = 108;

    /// <summary>
    /// Slider steps across <see cref="RoadDraft.MinWidth"/>..<see cref="RoadDraft.MaxWidth"/>.
    /// </summary>
    const int SliderSteps = 190;

    #endregion

    #region State

    /// <summary>
    /// Active tab index: 0 = NavMesh, 1 = Roads.
    /// </summary>
    int _tab;

    /// <summary>
    /// The road service; null on a server's client.
    /// </summary>
    LevelEditorRoads? Roads => panel.Services?.Roads;

    /// <summary>
    /// The window is currently open.
    /// </summary>
    internal bool Shown => player.FaithfulScreens.IsRegistered(Screen) && player.FaithfulScreens.IsOpen(Screen);

    /// <summary>
    /// Whether the Roads tab is currently open.
    /// </summary>
    internal bool RoadsTabOpen => Shown && _tab == 1;

    #endregion

    #region Lifetime

    /// <summary>
    /// The NAVMESH TOOLS button: opens the Navigation window, or closes it.
    /// </summary>
    internal void Toggle()
    {
        bool shown = Shown;
        panel.CloseTools();
        if (shown || Roads is null) return;

        if (!player.FaithfulScreens.IsRegistered(Screen)) player.FaithfulScreens.RegisterPanel(Screen, Layout());
        player.FaithfulScreens.Open(Screen);
        SyncTool();
    }

    /// <summary>
    /// Closes the window and deactivates the road tool.
    /// </summary>
    internal void Close()
    {
        if (Shown) player.FaithfulScreens.Close(Screen);
        panel.RoadTool.Reset();
    }

    /// <summary>
    /// Per-frame update: keeps the road tool synchronized with the window's open/tab state.
    /// </summary>
    internal void Update()
    {
        SyncTool();
        panel.RoadTool.Update();
    }

    /// <summary>
    /// Synchronizes <see cref="LevelRoadTool.Active"/> with <see cref="RoadsTabOpen"/>.
    /// </summary>
    void SyncTool()
    {
        bool active = RoadsTabOpen;
        if (panel.RoadTool.Active == active) return;

        if (!active) panel.RoadTool.CancelInProgress();
        panel.RoadTool.Active = active;
    }

    /// <summary>
    /// Builds the Navigation window layout: two tab buttons at the top, NavMesh panel and Roads panel below.
    /// </summary>
    static MyGuiLayout Layout() => MyGuiReader.ParseLayout($"""
        <MyGUI type="Layout">
          <Widget type="Window" skin="Kenshi_WindowCX" position_real="0.4 0.1 0.2 0.34" layer="Window" name="{Root}">
            <Widget type="Button" skin="Kenshi_Button1" position_real="0.01 0.01 0.485 0.085" name="{TabNav}"/>
            <Widget type="Button" skin="Kenshi_Button1" position_real="0.505 0.01 0.485 0.085" name="{TabRoads}"/>
            <Widget type="Widget" skin="PanelEmpty" position_real="0.01 0.11 0.98 0.88" name="{PanelNav}">
              <Widget type="Button" skin="Kenshi_Button2" position_real="0.01 0.02 0.98 0.19" name="{RegenerateButton}"/>
            </Widget>
            <Widget type="Widget" skin="PanelEmpty" position_real="0.01 0.11 0.98 0.88" name="{PanelRoads}">
              <Widget type="Button" skin="Kenshi_Button2" position_real="0.01 0.01 0.98 0.115" name="{FoliageButton}"/>
              <Widget type="Button" skin="Kenshi_Button2" position_real="0.01 0.135 0.98 0.115" name="{RenderAllButton}"/>
              <Widget type="Button" skin="Kenshi_Button2" position_real="0.01 0.26 0.98 0.115" name="{RenderSelButton}"/>
              <Widget type="Button" skin="Kenshi_Button2" position_real="0.01 0.385 0.98 0.115" name="{EraseSelButton}"/>
              <Widget type="Button" skin="Kenshi_Button2" position_real="0.01 0.51 0.98 0.115" name="{ProjectButton}"/>
              <Widget type="Button" skin="Kenshi_Button2" position_real="0.01 0.635 0.98 0.115" name="{ValidateButton}"/>
              <Widget type="Button" skin="Kenshi_Button2" position_real="0.01 0.76 0.98 0.105" name="{HiddenButton}"/>
              <Widget type="TextBox" skin="Kenshi_TextboxStandardText" position_real="0.01 0.88 0.28 0.105" name="{WidthLabel}">
                <Property key="TextAlign" value="Left VCenter"/><Property key="TextColour" value="{MyGuiColours.PanelInk}"/>
              </Widget>
              <Widget type="ScrollBar" skin="Kenshi_ScrollBar" position_real="0.30 0.88 0.48 0.105" name="{WidthBar}">
                <Property key="Range" value="{SliderSteps + 1}"/><Property key="MoveToClick" value="true"/><Property key="WheelPage" value="0"/>
              </Widget>
              <Widget type="EditBox" skin="Kenshi_EditBox" position_real="0.79 0.88 0.20 0.105" name="{WidthBox}">
                <Property key="MaxTextLength" value="6"/><Property key="TextAlign" value="Left VCenter"/>
                <Property key="SubmitAction" value="{WidthSubmit}"/>
              </Widget>
            </Widget>
          </Widget>
        </MyGUI>
        """);

    #endregion

    #region Bindings

    /// <summary>
    /// Populates the Navigation window's bindings, position, tab visibility and selection-dependent controls.
    /// </summary>
    internal void Bind(UiBindings b)
    {
        if (Roads is not { } roads) return;

        float scale = player.UiScale;
        float w = WindowSize.X * scale;
        float h = WindowSize.Y * scale;
        b.TemplateScale = scale;
        b.WindowPosition = new((player.Width - w) * 0.5f, TopOffset * scale);
        b.Positions[Root] = new(0, 0, w, h);
        b.Text[Root] = "Navigation";

        b.Text[TabNav] = "NavMesh";
        b.Text[TabRoads] = "Roads";
        Enable(b, TabNav, true);
        Enable(b, TabRoads, true);
        b.Properties[TabNav] = Ticked(_tab == 0);
        b.Properties[TabRoads] = Ticked(_tab == 1);

        if (_tab == 0)
        {
            b.Hidden.Add(PanelRoads);
            b.Text[RegenerateButton] = "Regenerate sector";
            Enable(b, RegenerateButton, !roads.Rebuilding);
            return;
        }

        b.Hidden.Add(PanelNav);
        BindRoadsTab(b, roads);
    }

    /// <summary>
    /// Binds every button, toggle and width control of the Roads tab.
    /// </summary>
    void BindRoadsTab(UiBindings b, LevelEditorRoads roads)
    {
        var tool = panel.RoadTool;
        bool busy = roads.Painting;
        bool hasRoads = tool.SelectedRoads.Count > 0;
        bool hasTarget = tool.FoliageMode ? tool.SelectedDisc is not null : hasRoads;

        b.Text[FoliageButton] = "Foliage removal";
        b.Text[RenderAllButton] = "Render all";
        b.Text[RenderSelButton] = "Render selection";
        b.Text[EraseSelButton] = "Erase selection";
        b.Text[ProjectButton] = "Project roads";
        b.Text[ValidateButton] = "Validate road network";
        b.Text[HiddenButton] = "Hidden";
        b.Text[WidthLabel] = "Road width";

        Enable(b, FoliageButton, true);
        b.Properties[FoliageButton] = Ticked(tool.FoliageMode);

        Enable(b, RenderAllButton, !busy);
        Enable(b, RenderSelButton, !busy && hasTarget);
        Enable(b, EraseSelButton, !busy && hasTarget);
        Enable(b, ProjectButton, true);
        Enable(b, ValidateButton, true);

        Enable(b, HiddenButton, hasRoads);
        bool allHidden = hasRoads && tool.SelectedRoads.All(r => r.Hidden);
        b.Properties[HiddenButton] = Ticked(allHidden);

        float width = hasRoads ? tool.SelectedRoads[0].Width : RoadDraft.DefaultWidth;
        float step = MathF.Round((width - RoadDraft.MinWidth) / (RoadDraft.MaxWidth - RoadDraft.MinWidth) * SliderSteps);
        player.FaithfulScreens.SetScroll(Screen, WidthBar, Math.Clamp(step, 0, SliderSteps));
        if (hasRoads)
        {
            b.Disabled.Remove(WidthBar);
            b.Disabled.Remove(WidthBox);
        }
        else
        {
            b.Disabled.Add(WidthBar);
            b.Disabled.Add(WidthBox);
        }

        if (player.FaithfulScreens.Focus is not { Screen: Screen, Widget: WidthBox })
            player.FaithfulScreens.SetText(Screen, WidthBox, width.ToString("0.#", CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Enables or disables a button widget and registers its action.
    /// </summary>
    static void Enable(UiBindings b, string name, bool on)
    {
        b.Actions[name] = name;
        if (on) b.Disabled.Remove(name);
        else b.Disabled.Add(name);
    }

    /// <summary>
    /// Tick/selected state properties for a toggle or tab button.
    /// </summary>
    static Dictionary<string, string> Ticked(bool on) => new() { ["Checked"] = on ? "true" : "false", ["StateSelected"] = on ? "true" : "false" };

    #endregion

    #region Events

    /// <summary>
    /// Handles clicks, slider moves and width box edits on the Navigation window.
    /// </summary>
    internal void Action(MyGuiEvent e)
    {
        if (Roads is not { } roads) return;

        var tool = panel.RoadTool;
        switch (e.Widget, e.Action)
        {
            case (TabNav, _):
                _tab = 0;
                SyncTool();
                break;
            case (TabRoads, _):
                _tab = 1;
                SyncTool();
                break;
            case (RegenerateButton, _):
                roads.RegenerateSector();
                break;
            case (FoliageButton, _):
                tool.CancelInProgress();
                tool.FoliageMode = !tool.FoliageMode;
                break;
            case (RenderAllButton, _):
                if (roads.Draft is { } draft) roads.RenderOverlay(draft.Roads, draft.Discs, allTiles: true, erase: false);
                break;
            case (RenderSelButton, _):
                RenderSelection(roads, tool, erase: false);
                break;
            case (EraseSelButton, _):
                RenderSelection(roads, tool, erase: true);
                break;
            case (ProjectButton, _):
                roads.ProjectRoads();
                break;
            case (ValidateButton, _):
                RunValidate(roads, tool);
                break;
            case (HiddenButton, _):
                ToggleHidden(roads, tool);
                break;
            case (WidthBar, "scroll"):
                ApplyWidth(roads, tool, RoadDraft.MinWidth + Math.Clamp(e.Value, 0f, SliderSteps) / SliderSteps
                    * (RoadDraft.MaxWidth - RoadDraft.MinWidth));
                break;
            case (WidthBox, WidthSubmit):
                if (float.TryParse(e.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed))
                    ApplyWidth(roads, tool, parsed);
                break;
        }
    }

    /// <summary>
    /// Renders or erases the selected disc (when in Foliage removal mode with one selected) or the selected roads across loaded overlay tiles.
    /// </summary>
    static void RenderSelection(LevelEditorRoads roads, LevelRoadTool tool, bool erase)
    {
        if (tool.FoliageMode && tool.SelectedDisc is { } disc)
        {
            roads.RenderOverlay([], [disc], allTiles: false, erase);
            return;
        }

        roads.RenderOverlay(tool.SelectedRoads, [], allTiles: false, erase);
    }

    /// <summary>
    /// Runs road network validation, selects any highlighted bad/duplicate road and shows the "Validate Roads" message box.
    /// </summary>
    void RunValidate(LevelEditorRoads roads, LevelRoadTool tool)
    {
        var (message, select) = roads.Validate();
        if (select is not null) tool.SelectSingle(select);
        player.PlainMessageBox(Loc.Mark("Validate Roads"), message, large: message.Contains('\n'));
    }

    /// <summary>
    /// Toggles <see cref="RoadDraftRoad.Hidden"/> across all selected roads and commits.
    /// </summary>
    static void ToggleHidden(LevelEditorRoads roads, LevelRoadTool tool)
    {
        if (tool.SelectedRoads.Count == 0) return;

        bool next = !tool.SelectedRoads.All(r => r.Hidden);
        foreach (var r in tool.SelectedRoads)
        {
            r.Hidden = next;
            r.Changed = true;
        }

        roads.Commit();
    }

    /// <summary>
    /// Applies a clamped width to all selected roads and commits.
    /// </summary>
    static void ApplyWidth(LevelEditorRoads roads, LevelRoadTool tool, float width)
    {
        if (tool.SelectedRoads.Count == 0) return;

        float clamped = Math.Clamp(width, RoadDraft.MinWidth, RoadDraft.MaxWidth);
        foreach (var r in tool.SelectedRoads)
        {
            r.Width = clamped;
            r.Changed = true;
        }

        roads.Commit();
    }

    #endregion
}
