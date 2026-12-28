using System.Diagnostics;
using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Ui;
using Meitou.Game.Building;
using Meitou.Game.DevTools;
using Meitou.Game.Rendering.Objects;
using Meitou.Game.Ui;
using Meitou.Localisation;
using InputAction = Meitou.Game.Host.Input.InputAction;

namespace Meitou.Game.Editor;

/// <summary>
/// The level editor's list window (the original's <c>GamedataSelectionList</c>, docs/game/level-editor.md "List windows"): every record of a tool's
/// type by name with a filter under it. A record picked hangs on the pointer as a ghost; a left click in the world places it there and lets go of it
/// (Ctrl held: keeps it for the next click), a right click lets go of it. Town Placement moves a town that stands already, Delete takes it away, and
/// a right click on its line goes there. Items places an item group in the open interior under the pointer and keeps it. One tool's window closes the others'.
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
        panel.Services?.Towns?.Drop();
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
        if (same || player.GameDb?.Invoke() is null) return;

        if (panel.LevelBuild) player.Build.SetBuildMode(false);
        (_tool, _caption, _type, _filter) = (tool, caption, type, "");
        ReadLines();

        if (!player.FaithfulScreens.IsRegistered(Screen)) player.FaithfulScreens.RegisterPanel(Screen, Layout());
        player.FaithfulScreens.Open(Screen);
        player.FaithfulScreens.SetText(Screen, Filter, "");
    }

    /// <summary>
    /// The window's caption: the tool's name on the bar.
    /// </summary>
    string _caption = "";

    /// <summary>
    /// The type of the tool's records.
    /// </summary>
    FcsRecordType _type;

    /// <summary>
    /// The text typed in the filter box.
    /// </summary>
    string _filter = "";

    /// <summary>
    /// The top bar button of Town Placement.
    /// </summary>
    internal const string TownsTool = "towns";

    /// <summary>
    /// The top bar button of the Items tool.
    /// </summary>
    internal const string ItemsTool = "items";

    /// <summary>
    /// The building layouts, while Items is the tool.
    /// </summary>
    LevelEditorLayouts? Items => _tool == ItemsTool ? panel.Services?.Layouts : null;

    /// <summary>
    /// The towns, while Town Placement is the tool.
    /// </summary>
    LevelEditorTowns? Towns => _tool == TownsTool ? panel.Services?.Towns : null;

    /// <summary>
    /// Reads the tool's lines and filters them.
    /// </summary>
    void ReadLines()
    {
        _all = Towns?.Lines() ?? [.. player.GameDb!()!.OfType(_type)
            .Where(r => r.Name.Length > 0)
            .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.StringId, StringComparer.Ordinal)
            .Select(r => new UiListItem(r.StringId, r.Name))];
        _shown = _filter.Length == 0 ? _all : [.. _all.Where(r => WithoutColour(r.Caption).Contains(_filter, StringComparison.OrdinalIgnoreCase))];
    }

    /// <summary>
    /// A line's text without the colour tag a town that stands nowhere has.
    /// </summary>
    static string WithoutColour(string caption) => caption.StartsWith('#') ? caption["#rrggbb".Length..] : caption;

    /// <summary>
    /// Closes the window and lets go of the record held.
    /// </summary>
    internal void Close()
    {
        _held = null;
        panel.Services?.Towns?.Drop();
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
                _filter = e.Text;
                ReadLines();
                break;
            case (List, "select"):
                if (_held == e.Text)
                {
                    LetGo();
                    break;
                }

                _held = e.Text;
                Towns?.Take(e.Text);
                if (Items is { } items && items.ItemParts(e.Text) is not { Count: > 0 }) RefuseEmpty(e.Text);
                break;
        }
    }

    #endregion

    #region Items

    /// <summary>
    /// How far the held item group is turned about the vertical, radians.
    /// </summary>
    float _yaw;

    /// <summary>
    /// The timestamp of the last frame the group was turned in; 0 to start the frame time afresh.
    /// </summary>
    long _turnClock;

    /// <summary>
    /// The longest frame the turning counts, seconds: a hitch does not spin the group.
    /// </summary>
    const double LongestFrame = 0.1;

    /// <summary>
    /// An item group hangs on the pointer: the build window's rotate keys turn it.
    /// </summary>
    internal bool Turns => Holding && _tool == ItemsTool;

    /// <summary>
    /// Once a frame: the held rotate keys turn the item group, as fast as a building.
    /// </summary>
    internal void Update()
    {
        if (!Turns)
        {
            _turnClock = 0;
            return;
        }

        long now = Stopwatch.GetTimestamp();
        float dt = _turnClock == 0 ? 0 : (float)Math.Min(Stopwatch.GetElapsedTime(_turnClock, now).TotalSeconds, LongestFrame);
        _turnClock = now;

        int keys = (player.Build.BuildHeld(InputAction.BuildRotateRight) ? 1 : 0) - (player.Build.BuildHeld(InputAction.BuildRotateLeft) ? 1 : 0);
        _yaw += keys * BuildMode.RotateDegreesPerSecond * MathF.PI / 180 * dt;
    }

    /// <summary>
    /// A group whose lists give nothing cannot be placed.
    /// </summary>
    void RefuseEmpty(string record)
    {
        player.Notice(Loc.Tr("Item placement group '{1}' has no valid items.", player.GameDb?.Invoke()?.Find(record)?.Name ?? record), true);
        LetGo();
    }

    /// <summary>
    /// Places the held group in the open interior under the pointer, and keeps it held.
    /// </summary>
    void PlaceItems(LevelEditorLayouts layouts)
    {
        if (player.Ray(player.Mouse) is not { } ray || layouts.RoomUnder(ray) is not var (building, at) || !layouts.AddItems(building, _held!, at, _yaw))
        {
            player.Notice("Oi, You can't place that there.", true);
            return;
        }

        player.InterfaceSounds.Sound("Building_Confirm");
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
    internal bool Press(bool keep, bool shift)
    {
        if (!Holding || panel.Services?.PlaceRecord is not { } place) return false;
        if (Items is { } items)
        {
            PlaceItems(items);
            return true;
        }

        if (PointerGround() is not { } at) return true;
        if (Towns is { } towns)
        {
            PlaceTown(towns, at, shift);
            return true;
        }

        string record = _held!;
        if (place(_tool!, record, at) is not { } key)
        {
            player.Notice("Oi, You can't place that there.", true);
            return true;
        }

        if (LevelEditorFeatures.IsFeature(key) && panel.Services?.FeatureOf?.Invoke(key) is { } placed)
            panel.History.RecordFeaturePlaced(key, placed);
        player.InterfaceSounds.Sound("Building_Confirm");
        if (!keep) LetGo();
        panel.Transform.Show(key);
        return true;
    }

    /// <summary>
    /// Stands the held town at <paramref name="at"/> and lets go of it, whatever keys are held, as the original does; with
    /// <paramref name="keepBuildings"/> no building changes towns.
    /// </summary>
    void PlaceTown(LevelEditorTowns towns, Vector3 at, bool keepBuildings)
    {
        if (!towns.Place(_held!, at, keepBuildings))
        {
            player.Notice("Oi, You can't place that there.", true);
            return;
        }

        player.InterfaceSounds.Sound("Building_Confirm");
        LetGo();
        ReadLines();
    }

    /// <summary>
    /// Delete with a town held that stands on the map takes it away; true when it did.
    /// </summary>
    internal bool DeleteHeld()
    {
        if (!Holding || Towns?.Delete() is not { } name) return false;

        player.InterfaceSounds.Sound("Building_Undo");
        player.Notice($"DELETED! - {name}");
        LetGo();
        ReadLines();
        return true;
    }

    /// <summary>
    /// A right press on a line of Town Placement: the camera goes to the town, when it stands somewhere. True: the press was on a line.
    /// </summary>
    internal bool GoTo(Vector2 pointer)
    {
        if (Tool != TownsTool || player.FaithfulScreens.HitTest(pointer) is not { Screen: Screen, Control: var control }) return false;
        if (!control.Action.StartsWith("mygui:list:" + List, StringComparison.Ordinal)) return false;

        if (Towns?.PlaceOf(control.Argument) is { } place) player.FocusPosition(place);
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
        if (!Holding) return;
        if (Items is { } items)
        {
            bool over = !player.OverHud(player.Mouse) && player.Ray(player.Mouse) is not null;
            if (!over || items.ItemParts(_held!) is not { } group || items.RoomUnder(player.Ray(player.Mouse)!.Value) is not var (_, floor)) return;

            var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, _yaw);
            draws.Add(new(group, BuildMode.World(floor, turn), WorldObjectRenderer.GhostState.Valid));
            return;
        }

        if (panel.Services?.RecordParts is not { } parts || PointerGround() is not { } at) return;

        var ghost = Towns is { } towns ? towns.Marker(_held!) : parts(_held!);
        draws.Add(new(ghost, BuildMode.World(at, Quaternion.Identity), WorldObjectRenderer.GhostState.Valid));
    }

    #endregion
}
