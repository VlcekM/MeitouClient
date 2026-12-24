using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Building;
using Meitou.Game.Rendering.Objects;
using Meitou.Game.Rendering.Overlays;
using Meitou.Game.Ui;
using Meitou.Simulation.Construction;

namespace Meitou.Game.Editor;

/// <summary>
/// The level editor's Transform window (the original's <c>TransformWindow</c>, docs/game/level-editor.md "Moving"): with no tool on, a click on a
/// building opens it, captioned with the building's name. Its lines: where the building comes from (the state), POSITION / ORIENTATION, GLOBAL /
/// LOCAL, the three values (typed ones apply on Enter), RESET and REVERT. A gizmo stands on the building: arrows in POSITION mode, a ring about each
/// axis in ORIENTATION mode; a drag shows the building's ghost where it goes, and the release moves it there.
/// </summary>
sealed class LevelTransformWindow(PlayerInterface player, LevelEditorPanel panel)
{
    #region Names

    /// <summary>
    /// The screen's id.
    /// </summary>
    internal const string Screen = "leveltransform";

    /// <summary>
    /// The window (its caption is the building's name), the state's label and value, and the mode, axis, RESET and REVERT buttons.
    /// </summary>
    const string Root = "Root", StateLabel = "StateLabel", StateValue = "State", ModeButton = "Mode", AxisButton = "Axis", ResetButton = "Reset",
        RevertButton = "Revert";

    /// <summary>
    /// The three values' labels and boxes.
    /// </summary>
    static readonly string[] Labels = ["LabelX", "LabelY", "LabelZ"], Fields = ["FieldX", "FieldY", "FieldZ"];

    /// <summary>
    /// The action a value box raises on Enter.
    /// </summary>
    const string FieldSubmit = "transform-set";

    /// <summary>
    /// The window's size in layout pixels (at a 1080 line screen), and its top-left corner (right of an open tool's window).
    /// </summary>
    static readonly Vector2 WindowSize = new(320, 330), WindowCorner = new(24, 120);

    /// <summary>
    /// The original's tooltips of RESET and REVERT (exe strings).
    /// </summary>
    const string ResetTip = "Reset the current transform to default values.\nSnaps to the ground if in movement mode.",
        RevertTip = "Clean any changes the active mod made to this object";

    #endregion

    #region State

    /// <summary>
    /// The level building the window shows, by key; null when editing a player-built site or before the first selection.
    /// </summary>
    string? _key;

    /// <summary>
    /// The player-built site the window shows, by id; null when editing a level building or before the first selection.
    /// </summary>
    string? _siteId;

    /// <summary>
    /// Optimistic transform kept until the simulation snapshot reflects a committed <see cref="MoveBuilding"/> (or the grace deadline passes).
    /// </summary>
    (Vector3 Position, Quaternion Rotation, long Until)? _pendingSite;

    /// <summary>
    /// Milliseconds to hold an optimistic player-site transform while the move command round-trips to the simulation.
    /// </summary>
    const long PendingSiteTimeoutMs = 1000;

    /// <summary>
    /// The selection when the window last looked: a click on a building (which selects it anew, also the same one) opens the window for it.
    /// </summary>
    BuildingSelection.SelectedBuilding? _lastSelected;

    /// <summary>
    /// What the window shows of the building, read again after every change.
    /// </summary>
    LevelTransform? _shown;

    /// <summary>
    /// The window's caption: the building's name as its selection shows it (its own name, else its record's).
    /// </summary>
    string _caption = "";

    /// <summary>
    /// ORIENTATION mode (else POSITION), and the LOCAL axis (else GLOBAL).
    /// </summary>
    bool _orientation, _local;

    /// <summary>
    /// The gizmo on the building.
    /// </summary>
    readonly TransformGizmo _gizmo = new();

    /// <summary>
    /// Where a drag takes the building (its ghost is drawn there); null while none is under way.
    /// </summary>
    (Vector3 Position, Quaternion Rotation)? _preview;

    /// <summary>
    /// Ctrl was held when the drag began: a map feature leaves a copy where it stood.
    /// </summary>
    bool _copy;

    /// <summary>
    /// The window is open.
    /// </summary>
    internal bool Shown => player.FaithfulScreens.IsRegistered(Screen) && player.FaithfulScreens.IsOpen(Screen);

    /// <summary>
    /// The gizmo and the ghost show: the window is open on a building and no tool of the bar is on.
    /// </summary>
    bool Live => Shown && !panel.LevelBuild && _shown is not null;

    /// <summary>
    /// A drag's ghost wants drawing.
    /// </summary>
    internal bool WantsGhost => _preview is not null;

    #endregion

    #region Lifetime

    /// <summary>
    /// Once a frame with the editor open: a click on a level building or movable player-built site opens the window for it (with no tool on), also
    /// after the window was closed; the window stays on its building when the click lands on nothing, and keeps a player site synced with live
    /// snapshots.
    /// </summary>
    internal void Update()
    {
        var selected = player.BuildingSelection.Selected;
        if (!ReferenceEquals(selected, _lastSelected))
        {
            _lastSelected = selected;
            if (!panel.LevelBuild && selected is { Record: not null })
            {
                if (selected.SiteId is { } siteId) SelectSite(siteId);
                else SelectLevel(selected);
            }
        }

        if (Shown && _siteId is not null) SyncSite();
    }

    /// <summary>
    /// Opens the window on a static level building selected by <paramref name="selected"/>.
    /// </summary>
    void SelectLevel(BuildingSelection.SelectedBuilding selected)
    {
        string key = panel.Layout.PieceOf(selected.Instance) ?? BuildingSelection.HouseKeyOf(selected.Instance);
        if (panel.Services?.Inspect?.Invoke(key) is not { } shown) return;

        (_key, _siteId, _pendingSite, _shown, _caption) = (key, null, null, shown, selected.Name);
        Open();
    }

    /// <summary>
    /// Opens the window on a map feature (placed or clicked) or a fog volume's handle by its key.
    /// </summary>
    internal void Show(string key)
    {
        if (panel.Services?.Inspect?.Invoke(key) is not { } shown) return;

        (_key, _siteId, _pendingSite, _shown, _caption) = (key, null, null, shown, shown.Name);
        Open();
    }

    /// <summary>
    /// The map feature the window shows, by key; null when it is closed or on a building.
    /// </summary>
    internal string? Feature => Shown && _key is { } key && LevelEditorFeatures.IsFeature(key) ? key : null;

    /// <summary>
    /// The window shows the thing of <paramref name="key"/>.
    /// </summary>
    internal bool Shows(string key) => Shown && _key == key;

    /// <summary>
    /// The window shows an object of a building's layout.
    /// </summary>
    internal bool ShowsPiece => Piece is not null;

    /// <summary>
    /// The layout object the window shows, by key; null when it is closed or on something else.
    /// </summary>
    internal string? Piece => Shown && _key is { } key && LevelEditorLayouts.IsPiece(key) ? key : null;

    /// <summary>
    /// The window shows a fog volume's handle.
    /// </summary>
    internal bool ShowsFog => Shown && LevelEditorFog.IsFog(_key);

    /// <summary>
    /// Opens the window on a movable player-built site (resolving a wall's short piece, connector or wedge under the cursor by itself, matching the
    /// original editor's per-piece wall picking).
    /// </summary>
    void SelectSite(string siteId)
    {
        string targetId = player.Build.PickPieceAt(player.Mouse) is { } piece && player.Build.WallOf(piece.Site).Id == siteId
            ? piece.Site.Id
            : siteId;
        if (player.Build.Gizmo.FindSite(targetId) is not { } site || !BuildGizmo.CanRelocateSite(site, player.Viewer.Faction)) return;

        (_key, _siteId, _pendingSite, _shown, _caption) = (null, site.Id, null, SiteTransform(site), player.Build.ShownSiteName(site));
        Open();
    }

    /// <summary>
    /// Keeps an open player-site window aligned with the latest simulation snapshot, closing it when the site disappears or can no longer move.
    /// </summary>
    void SyncSite()
    {
        if (_siteId is null || player.Build.Gizmo.FindSite(_siteId) is not { } site || !BuildGizmo.CanRelocateSite(site, player.Viewer.Faction))
        {
            Close();
            return;
        }

        if (_pendingSite is { } pending)
        {
            bool arrived = site.Position == pending.Position && site.Rotation == pending.Rotation;
            if (!arrived && Environment.TickCount64 < pending.Until) return;
            _pendingSite = null;
        }

        if (_gizmo.Dragging) return;
        if (_shown is not null && _shown.Position == site.Position && _shown.Rotation == site.Rotation) return;

        _shown = SiteTransform(site);
        WriteFields();
    }

    /// <summary>
    /// Builds the Transform window's display record for player-built <paramref name="site"/>.
    /// </summary>
    LevelTransform SiteTransform(BuildingSnapshot site) =>
        new(player.Build.ShownSiteName(site), site.Record, site.Position, site.Rotation, LevelObjectState.None, CanRevert: false);

    /// <summary>
    /// Registers the window on first use and opens it. It is a panel, so Esc passes it by (the original's window stays on Esc) and closes the bar.
    /// </summary>
    void Open()
    {
        if (!player.FaithfulScreens.IsRegistered(Screen)) player.FaithfulScreens.RegisterPanel(Screen, Layout());
        if (!player.FaithfulScreens.IsOpen(Screen)) player.FaithfulScreens.Open(Screen);
        WriteFields();
    }

    /// <summary>
    /// The editor closed (or the building is gone): the window goes, and the next click on a building opens it again.
    /// </summary>
    internal void Close()
    {
        if (_gizmo.Dragging) _gizmo.Release();
        _preview = null;
        _pendingSite = null;
        _lastSelected = player.BuildingSelection.Selected;
        if (Shown) player.FaithfulScreens.Close(Screen);
    }

    /// <summary>
    /// The window's layout: the original builds it in code, Meitou from the game's skins.
    /// </summary>
    static MyGuiLayout Layout() => MyGuiReader.ParseLayout($"""
        <MyGUI type="Layout">
          <Widget type="Window" skin="Kenshi_WindowCX" position_real="0 0 0.17 0.3" layer="Window" name="{Root}">
            {Text(StateLabel, "0.05 0.02 0.3 0.11", "Left VCenter")}
            {Text(StateValue, "0.36 0.02 0.6 0.11", "Left VCenter")}
            {Button(ModeButton, "0.05 0.15 0.9 0.12")}
            {Button(AxisButton, "0.05 0.29 0.9 0.12")}
            {Row(0, "0.45")}
            {Row(1, "0.58")}
            {Row(2, "0.71")}
            {Button(ResetButton, "0.05 0.85 0.43 0.12")}
            {Button(RevertButton, "0.52 0.85 0.43 0.12")}
          </Widget>
        </MyGUI>
        """);

    /// <summary>
    /// A text line of the window's light ink.
    /// </summary>
    static string Text(string name, string position, string align) => $"""
        <Widget type="TextBox" skin="Kenshi_TextboxStandardText" position_real="{position}" name="{name}">
          <Property key="TextAlign" value="{align}"/><Property key="TextColour" value="{MyGuiColours.PanelInk}"/>
        </Widget>
        """;

    /// <summary>
    /// A button of the game's own skin.
    /// </summary>
    static string Button(string name, string position) => $"""<Widget type="Button" skin="Kenshi_Button1" position_real="{position}" name="{name}"/>""";

    /// <summary>
    /// A value's line at <paramref name="top"/>: its label and its box.
    /// </summary>
    static string Row(int n, string top) => $"""
        {Text(Labels[n], "0.05 " + top + " 0.22 0.11", "Left VCenter")}
        <Widget type="EditBox" skin="Kenshi_EditBox" position_real="0.28 {top} 0.67 0.11" name="{Fields[n]}">
          <Property key="MaxTextLength" value="16"/><Property key="TextAlign" value="Left VCenter"/><Property key="SubmitAction" value="{FieldSubmit}"/>
        </Widget>
        """;

    #endregion

    #region Bindings

    /// <summary>
    /// The state line's text, colour and tooltip (the original's, docs/game/level-editor.md "Moving").
    /// </summary>
    static (string Text, string Colour, string Tip) StateLook(LevelObjectState state) => state switch
    {
        LevelObjectState.New => ("NEW", "0.5 1 0.5", "New object that has been created this session"),
        LevelObjectState.Locked => ("LOCKED", "1 0.5 0", "This object is modified by a later mod. Your changes will be overridden"),
        LevelObjectState.Owned => ("OWNED", "0 1 0", "This object was created by the current mod"),
        LevelObjectState.Modified => ("MODIFIED", "0 0 1", "This object has been changed by the current mod"),
        LevelObjectState.Changed => ("CHANGED", "0 0.5 1", "This object has local changes"),
        _ => ("", "1 1 1", ""),
    };

    /// <summary>
    /// The window's bindings: its place and size, the caption, the state, the buttons' captions (the mode's and the axis' follow the window's state)
    /// and the values' labels.
    /// </summary>
    internal void Bind(UiBindings b)
    {
        if (_shown is not { } shown) return;

        float scale = player.UiScale;
        b.TemplateScale = scale;
        b.WindowPosition = (WindowCorner + new Vector2(panel.ToolWidth, 0)) * scale;
        b.Positions[Root] = new(0, 0, WindowSize.X * scale, WindowSize.Y * scale);
        b.Text[Root] = _caption.Length > 0 ? _caption : shown.Name;
        BindState(b, shown.State);
        BindButtons(b, shown.CanRevert);
        b.Text[ModeButton] = _orientation ? "ORIENTATION" : "POSITION";
        b.Text[AxisButton] = _local ? "LOCAL" : "GLOBAL";

        string[] labels = _orientation ? ["Yaw", "Pitch", "Roll"] : ["X", "Y", "Z"];
        for (int k = 0; k < 3; k++) b.Text[Labels[k]] = labels[k];
    }

    /// <summary>
    /// The state's label and its coloured value with its tooltip.
    /// </summary>
    static void BindState(UiBindings b, LevelObjectState state)
    {
        var (text, colour, tip) = StateLook(state);
        b.Text[StateLabel] = "state";
        b.Text[StateValue] = text;
        b.Properties[StateValue] = new Dictionary<string, string>
        {
            ["TextColour"] = colour,
            [UiTooltips.Type] = "0",
            [UiTooltips.Text] = tip,
        };
    }

    /// <summary>
    /// The buttons' captions, actions and tooltips; REVERT only where it has something to revert.
    /// </summary>
    static void BindButtons(UiBindings b, bool canRevert)
    {
        foreach (string name in new[] { ModeButton, AxisButton, ResetButton, RevertButton })
        {
            b.Disabled.Remove(name);
            b.Actions[name] = name;
        }

        foreach (string field in Fields) b.Disabled.Remove(field);
        b.Text[ResetButton] = "RESET";
        b.Text[RevertButton] = "REVERT";
        b.Properties[ResetButton] = Tip(ResetTip);
        b.Properties[RevertButton] = Tip(RevertTip);
        if (!canRevert) b.Hidden.Add(RevertButton);
    }

    /// <summary>
    /// A text tooltip's properties.
    /// </summary>
    static Dictionary<string, string> Tip(string text) => new() { [UiTooltips.Type] = "0", [UiTooltips.Text] = text };


    /// <summary>
    /// The value boxes show the building's transform (a box being typed in keeps its text): the position, or the orientation in degrees, at the
    /// original's precision (six significant digits).
    /// </summary>
    void WriteFields()
    {
        if (_shown is not { } shown) return;

        var values = _orientation ? Degrees(shown.Rotation) : shown.Position;
        var focus = player.FaithfulScreens.Focus;
        for (int k = 0; k < 3; k++)
        {
            if (focus is { } f && f.Screen == Screen && f.Widget == Fields[k]) continue;
            player.FaithfulScreens.SetText(Screen, Fields[k], Component(values, k).ToString("G6", CultureInfo.InvariantCulture));
        }
    }

    /// <summary>
    /// Component <paramref name="k"/> of <paramref name="v"/>.
    /// </summary>
    static float Component(Vector3 v, int k) => k switch
    {
        0 => v.X,
        1 => v.Y,
        _ => v.Z,
    };

    #endregion

    #region Events

    /// <summary>
    /// A widget's event: the mode and axis toggles, RESET, REVERT, or a value typed and entered.
    /// </summary>
    internal void Action(MyGuiEvent e)
    {
        if (e.Action == FieldSubmit && Array.IndexOf(Fields, e.Widget) is >= 0 and var field)
        {
            Typed(field, e.Text);
            return;
        }

        switch (e.Widget)
        {
            case ModeButton:
                _orientation = !_orientation;
                WriteFields();
                break;
            case AxisButton:
                _local = !_local;
                break;
            case ResetButton:
                Reset();
                break;
            case RevertButton:
                Revert();
                break;
        }
    }

    /// <summary>
    /// A value entered in box <paramref name="field"/>: the building moves (or turns) to it; text that is no number puts the value back.
    /// </summary>
    void Typed(int field, string text)
    {
        if (_shown is not { } shown) return;

        if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) || !float.IsFinite(value))
        {
            WriteFields();
            return;
        }

        if (_orientation)
        {
            var degrees = With(Degrees(shown.Rotation), field, value);
            Commit(shown.Position, FromDegrees(degrees));
        }
        else
        {
            Commit(With(shown.Position, field, value), shown.Rotation);
        }
    }

    /// <summary>
    /// <paramref name="v"/> with component <paramref name="k"/> set to <paramref name="value"/>.
    /// </summary>
    static Vector3 With(Vector3 v, int k, float value) => k switch
    {
        0 => v with { X = value },
        1 => v with { Y = value },
        _ => v with { Z = value },
    };

    /// <summary>
    /// RESET: in POSITION mode the building stands on the ground where it is (its X and Z kept); in ORIENTATION mode it turns back to no rotation.
    /// </summary>
    void Reset()
    {
        if (_shown is not { } shown) return;

        if (_orientation)
        {
            Commit(shown.Position, Quaternion.Identity);
            return;
        }

        float groundY = panel.Services?.Ground?.Invoke(shown.Position.X, shown.Position.Z) ?? player.Ground(shown.Position.X, shown.Position.Z);
        Commit(shown.Position with { Y = groundY }, shown.Rotation);
    }

    /// <summary>
    /// REVERT: the building back where the layers before the editor's mod put it.
    /// </summary>
    void Revert()
    {
        if (_key is null || panel.Services?.Revert is not { } revert) return;

        player.InterfaceSounds.Sound("Building_Undo");
        DropSelection();
        if (revert(_key) is { } key) _key = key;
        Reread();
    }

    /// <summary>
    /// Moves the building (static level building or player-built site) to <paramref name="position"/> and <paramref name="rotation"/> and refreshes
    /// the window (a level building moving into another zone gets a new key there).
    /// </summary>
    void Commit(Vector3 position, Quaternion rotation)
    {
        if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z)) return;
        if (!float.IsFinite(rotation.X) || !float.IsFinite(rotation.Y) || !float.IsFinite(rotation.Z)
            || !float.IsFinite(rotation.W) || rotation.LengthSquared() < 1e-6f)
            return;

        var normalized = Quaternion.Normalize(rotation);
        if (_siteId is { } siteId)
        {
            CommitSite(siteId, position, normalized);
            return;
        }

        if (_key is null || panel.Services?.Move is not { } move) return;

        DropSelection();
        if (move(_key, position, normalized) is { } key) _key = key;
        Reread();
    }

    /// <summary>
    /// Relocates player-built site <paramref name="siteId"/> through <see cref="MoveBuilding"/> and holds the target transform optimistically until
    /// the simulation snapshot catches up.
    /// </summary>
    void CommitSite(string siteId, Vector3 position, Quaternion rotation)
    {
        if (player.Build.Gizmo.FindSite(siteId) is not { } site || !BuildGizmo.CanRelocateSite(site, player.Viewer.Faction))
        {
            Close();
            return;
        }

        DropSelection();
        player.Say(new MoveBuilding(site.Id, position, rotation, site.Floor, site.Parent, site.Outside) { Tick = player.Session.CommandTick });
        _shown = (_shown ?? SiteTransform(site)) with { Position = position, Rotation = rotation };
        _pendingSite = (position, rotation, Environment.TickCount64 + PendingSiteTimeoutMs);
        WriteFields();
    }

    /// <summary>
    /// The selection of the building the window shows goes before it moves: it holds where the building stood (its outline, its panel) and, for a move
    /// into another zone, a key that is gone.
    /// </summary>
    void DropSelection()
    {
        if (player.BuildingSelection.Selected is not { } selected) return;

        bool match = _siteId is not null
            ? selected.SiteId == _siteId
                || (player.Build.Gizmo.FindSite(_siteId) is { } site && selected.SiteId == player.Build.WallOf(site).Id)
            : BuildingSelection.HouseKeyOf(selected.Instance) == _key;
        if (match) player.BuildingSelection.SetBuilding(null);
    }

    /// <summary>
    /// Reads the building again after a change, and shows its values; the window closes when it is gone.
    /// </summary>
    void Reread()
    {
        _shown = _key is null ? null : panel.Services?.Inspect?.Invoke(_key);
        if (_shown is null)
        {
            Close();
            return;
        }

        WriteFields();
    }

    #endregion

    #region Orientation

    /// <summary>
    /// A rotation as yaw (about the vertical), pitch (about X) and roll (about Z) in degrees, the inverse of <see cref="FromDegrees"/>.
    /// </summary>
    static Vector3 Degrees(Quaternion q)
    {
        float sinPitch = Math.Clamp(2 * (q.W * q.X - q.Y * q.Z), -1, 1);
        float yaw = MathF.Atan2(2 * (q.W * q.Y + q.X * q.Z), 1 - 2 * (q.X * q.X + q.Y * q.Y));
        float pitch = MathF.Asin(sinPitch);
        float roll = MathF.Atan2(2 * (q.W * q.Z + q.X * q.Y), 1 - 2 * (q.X * q.X + q.Z * q.Z));
        return new Vector3(yaw, pitch, roll) * (180 / MathF.PI);
    }

    /// <summary>
    /// The rotation of a yaw, pitch and roll in degrees (roll first, then pitch, then yaw).
    /// </summary>
    static Quaternion FromDegrees(Vector3 degrees)
    {
        var radians = degrees * (MathF.PI / 180);
        return Quaternion.CreateFromYawPitchRoll(radians.X, radians.Y, radians.Z);
    }

    #endregion

    #region Gizmo

    /// <summary>
    /// The gizmo's subject: the building where it stands (or where a drag takes it), the arrows in POSITION mode, the rings in ORIENTATION mode,
    /// about the world's axes or, LOCAL, the building's own.
    /// </summary>
    GizmoSubject? Subject()
    {
        if (!Live) return null;

        var (position, rotation) = _preview ?? (_shown!.Position, _shown.Rotation);
        return new GizmoSubject(position, MoveTo)
        {
            Frame = _local ? rotation : Quaternion.Identity,
            Arrows = !_orientation,
            Orientation = _orientation ? () => (_preview ?? (_shown!.Position, _shown.Rotation)).Rotation : null,
            SetOrientation = _orientation ? TurnTo : null,
        };
    }

    /// <summary>
    /// A drag along an arrow: the ghost goes to <paramref name="position"/>.
    /// </summary>
    void MoveTo(Vector3 position) => Preview(position, (_preview ?? (_shown!.Position, _shown.Rotation)).Rotation);

    /// <summary>
    /// A drag round a ring: the ghost turns to <paramref name="rotation"/>.
    /// </summary>
    void TurnTo(Quaternion rotation) => Preview((_preview ?? (_shown!.Position, _shown.Rotation)).Position, rotation);

    /// <summary>
    /// Where the drag stands now: a fog volume has no ghost and follows it at once.
    /// </summary>
    void Preview(Vector3 position, Quaternion rotation)
    {
        _preview = (position, rotation);
        if (ShowsFog) panel.Services?.Move?.Invoke(_key!, position, rotation);
    }

    /// <summary>
    /// A left press: takes the gizmo's handle under the pointer, starting a drag; true when it did.
    /// </summary>
    internal bool Press(Vector2 p, bool copy)
    {
        if (Subject() is not { } subject || !_gizmo.Press(player, subject, p)) return false;

        _copy = copy;

        _preview = (_shown!.Position, _shown.Rotation);
        return true;
    }

    /// <summary>
    /// A pointer move while dragging: the ghost follows; true when the drag took it.
    /// </summary>
    internal bool Drag(Vector2 p)
    {
        if (!_gizmo.Dragging) return false;

        _gizmo.Drag(player, p);
        return true;
    }

    /// <summary>
    /// The left release: a drag ends and the building moves where its ghost stands (a map feature dragged with Ctrl held at the press leaves a copy
    /// behind); true when a drag ended.
    /// </summary>
    internal bool Release()
    {
        if (!_gizmo.Dragging) return false;

        _gizmo.Release();
        if (_copy && _preview is not null && Feature is { } feature) panel.Services?.CopyFeature?.Invoke(feature);
        if (_preview is { } to && _shown is { } shown && (to.Position != shown.Position || to.Rotation != shown.Rotation))
            Commit(to.Position, to.Rotation);
        _preview = null;
        return true;
    }

    /// <summary>
    /// The gizmo over the picture, with its handle under <paramref name="pointer"/> lit.
    /// </summary>
    internal void Draw(DebugOverlay o, Vector2 pointer)
    {
        if (Subject() is { } subject) _gizmo.Draw(o, player, subject, pointer);
    }

    /// <summary>
    /// The drag's ghost: the building's parts where the drag takes it.
    /// </summary>
    internal void AppendGhost(BuildServices host, List<WorldObjectRenderer.GhostDraw> draws)
    {
        if (_preview is not { } to || _shown?.BuildingId is not { } record || ShowsFog) return;

        if (Feature is { } feature)
        {
            if (panel.Services?.RecordParts is not { } parts) return;

            var scale = Matrix4x4.CreateScale(panel.Services.FeatureScale?.Invoke(feature) ?? Vector3.One);
            draws.Add(new(parts(record), scale * BuildMode.World(to.Position, to.Rotation), WorldObjectRenderer.GhostState.Valid));
            return;
        }

        // An item group's ghost is its first item.
        if (ShowsPiece && panel.Services?.Layouts?.ItemParts(record) is { } items)
        {
            draws.Add(new(items, BuildMode.World(to.Position, to.Rotation), WorldObjectRenderer.GhostState.Valid));
            return;
        }

        draws.Add(new(host.PartsAt(record, to.Position), BuildMode.World(to.Position, to.Rotation), WorldObjectRenderer.GhostState.Valid));
    }

    #endregion
}
