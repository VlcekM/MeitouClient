using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Ui;
using Meitou.Game.Building;
using Meitou.Game.DevTools;
using Meitou.Game.Rendering.Objects;
using Meitou.Game.Ui;

namespace Meitou.Game.Editor;

/// <summary>
/// The level editor's list window (the original's <c>GamedataSelectionList</c>, docs/game/level-editor.md "List windows"): every record of a tool's
/// type by name with a filter under it. A record picked hangs on the pointer as a ghost; a left click in the world places it there and lets go of it
/// (Ctrl held: keeps it for the next click), a right click lets go of it. One tool's window closes the others'.
/// </summary>
sealed class LevelRecordWindow(PlayerInterface player, LevelEditorPanel panel)
{
    #region Names

    /// <summary>
    /// The screen's id.
    /// </summary>
    internal const string Screen = "levelrecords";

    /// <summary>
    /// The window, its list and its filter box.
    /// </summary>
    const string Root = "Root", List = "RecordList", Filter = "FilterBox";

    /// <summary>
    /// The window's size in layout pixels (at a 1080 line screen; the original's), and its top-left corner.
    /// </summary>
    internal static readonly Vector2 WindowSize = new(384, 720), WindowCorner = new(0, 84);

    #endregion

    #region State

    /// <summary>
    /// The top bar button whose tool the window shows; null while closed.
    /// </summary>
    string? _tool;

    /// <summary>
    /// The tool's records by name, and those the filter leaves.
    /// </summary>
    List<UiListItem> _all = [], _shown = [];

    /// <summary>
    /// The record that hangs on the pointer; null for none.
    /// </summary>
    string? _held;

    /// <summary>
    /// Lets go of the record held: the list's choice goes with it, so a click on the same row picks it again.
    /// </summary>
    void LetGo()
    {
        _held = null;
        player.FaithfulScreens.ClearSelection(Screen, List);
    }

    /// <summary>
    /// The tool shown (its top bar button's name), null while the window is closed.
    /// </summary>
    internal string? Tool => player.FaithfulScreens.IsRegistered(Screen) && player.FaithfulScreens.IsOpen(Screen) ? _tool : null;

    /// <summary>
    /// A record hangs on the pointer: its ghost wants drawing and the clicks are the window's.
    /// </summary>
    internal bool Holding => _held is not null && Tool is not null;

    #endregion

    #region Lifetime

    /// <summary>
    /// A tool's button: opens its list, or closes it when it is the one shown.
    /// </summary>
    internal void Toggle(string tool, string caption, FcsRecordType type)
    {
        bool same = Tool == tool;
        panel.CloseTools();
        if (same || player.GameDb?.Invoke() is not { } db) return;

        if (panel.LevelBuild) player.Build.SetBuildMode(false);
        (_tool, _caption) = (tool, caption);
        _all = [.. db.OfType(type)
            .Where(r => r.Name.Length > 0)
            .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.StringId, StringComparer.Ordinal)
            .Select(r => new UiListItem(r.StringId, r.Name))];
        _shown = _all;

        if (!player.FaithfulScreens.IsRegistered(Screen)) player.FaithfulScreens.RegisterPanel(Screen, Layout());
        player.FaithfulScreens.Open(Screen);
        player.FaithfulScreens.SetText(Screen, Filter, "");
    }

    /// <summary>
    /// The window's caption: the tool's name on the bar.
    /// </summary>
    string _caption = "";

    /// <summary>
    /// Closes the window and lets go of the record held.
    /// </summary>
    internal void Close()
    {
        _held = null;
        if (Tool is not null) player.FaithfulScreens.Close(Screen);
        _tool = null;
    }

    /// <summary>
    /// The window's layout: the original builds it in code, Meitou from the game's skins.
    /// </summary>
    static MyGuiLayout Layout() => MyGuiReader.ParseLayout($"""
        <MyGUI type="Layout">
          <Widget type="Window" skin="Kenshi_WindowCX" position_real="0 0 0.2 0.67" layer="Window" name="{Root}">
            <Widget type="ListBox" skin="Kenshi_ListBoxEmpty" position_real="0.02 0.01 0.96 0.92" name="{List}"/>
            <Widget type="EditBox" skin="Kenshi_EditBox" position_real="0.02 0.945 0.96 0.045" name="{Filter}">
              <Property key="MaxTextLength" value="40"/><Property key="TextAlign" value="Left VCenter"/>
            </Widget>
          </Widget>
        </MyGUI>
        """);

    #endregion

    #region Bindings and events

    /// <summary>
    /// The window's bindings: its place and size, the caption and the list with the held record picked.
    /// </summary>
    internal void Bind(UiBindings b)
    {
        float scale = player.UiScale;
        b.TemplateScale = scale;
        b.WindowPosition = WindowCorner * scale;
        b.Positions[Root] = new(0, 0, WindowSize.X * scale, WindowSize.Y * scale);
        b.Text[Root] = _caption;
        b.Lists[List] = _shown;
        b.SelectedItems[List] = _shown.FindIndex(r => r.Id == _held);
        b.Disabled.Remove(Filter);
    }

    /// <summary>
    /// A widget's event: the filter typed in, or a record picked (picked again: let go of).
    /// </summary>
    internal void Action(MyGuiEvent e)
    {
        switch (e.Widget, e.Action)
        {
            case (Filter, "text"):
                _shown = e.Text.Length == 0 ? _all : [.. _all.Where(r => r.Caption.Contains(e.Text, StringComparison.OrdinalIgnoreCase))];
                break;
            case (List, "select"):
                if (_held == e.Text) LetGo();
                else _held = e.Text;
                break;
        }
    }

    #endregion

    #region Placing

    /// <summary>
    /// Where the pointer meets the world: the ground or what stands on it; null over the interface or the sky.
    /// </summary>
    Vector3? PointerGround() =>
        !player.OverHud(player.Mouse) && player.Ray(player.Mouse) is { } ray ? player.Picking.MoveHit(ray.Origin, ray.Direction) : null;

    /// <summary>
    /// A left press in the world with a record held: places it there. True: the press is the window's.
    /// </summary>
    internal bool Press(bool keep)
    {
        if (!Holding || panel.Services?.PlaceRecord is not { } place) return false;
        if (PointerGround() is not { } at) return true;

        string record = _held!;
        if (place(_tool!, record, at) is not { } key)
        {
            player.Notice("Oi, You can't place that there.", true);
            return true;
        }

        player.InterfaceSounds.Sound("Building_Confirm");
        if (!keep) LetGo();
        panel.Transform.Show(key);
        return true;
    }

    /// <summary>
    /// A right press in the world with a record held lets go of it. True: the press is the window's.
    /// </summary>
    internal bool Drop()
    {
        if (!Holding) return false;

        LetGo();
        return true;
    }

    /// <summary>
    /// The held record's ghost where the pointer meets the world.
    /// </summary>
    internal void AppendGhost(List<WorldObjectRenderer.GhostDraw> draws)
    {
        if (!Holding || panel.Services?.RecordParts is not { } parts || PointerGround() is not { } at) return;

        draws.Add(new(parts(_held!), BuildMode.World(at, Quaternion.Identity), WorldObjectRenderer.GhostState.Valid));
    }

    #endregion
}
