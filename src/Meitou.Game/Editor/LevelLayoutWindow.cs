using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Ui;
using Meitou.Game.Building;
using Meitou.Game.Rendering.Overlays;
using Meitou.Game.Ui;
using Meitou.Localisation;

namespace Meitou.Game.Editor;

/// <summary>
/// The level editor's Layout window (the original's <c>InteriorModeButtonWindow</c>, <c>Kenshi_InteriorMode.layout</c>,
/// docs/game/interior-editor.md): opened by a click on a building with an interior, it lists the interior and exterior layouts of the building's
/// type. A line gives the building that layout; the boxes and buttons under a list save the building's under a name, or delete one. In interior edit
/// mode the building's objects are marked, picked, moved and deleted, and what the BUILDINGS tool places goes into its layout.
/// </summary>
sealed class LevelLayoutWindow(PlayerInterface player, LevelEditorPanel panel)
{
    #region Names

    /// <summary>
    /// The screen's id.
    /// </summary>
    internal const string Screen = "levellayout";

    /// <summary>
    /// The game's own layout of the window.
    /// </summary>
    const string LayoutFile = "Kenshi_InteriorMode.layout";

    /// <summary>
    /// The window, its title line and the button that centres the camera on the building.
    /// </summary>
    const string Root = "Root", Title = "titlelabel", CentreButton = "centerbutton";

    /// <summary>
    /// The buttons under the lists: interior edit mode, whether it shows the interior, and the two that empty the building.
    /// </summary>
    const string EditButton = "interiorMode", ShowButton = "showhide", ClearButton = "clear", ClearNodesButton = "clearnodes";

    /// <summary>
    /// The widgets of one side: its list, name box, Save and Del.
    /// </summary>
    sealed record Side(string List, string Name, string Save, string Delete, bool Exterior);

    /// <summary>
    /// The interior and exterior sides.
    /// </summary>
    static readonly Side[] Sides =
    [
        new("intlistbox", "intnamebox", "intsave", "intdel", Exterior: false),
        new("extlistbox", "extnamebox", "extsave", "extdel", Exterior: true),
    ];

    /// <summary>
    /// Where the window stands on the screen and how large it is, as shares of it (the original's).
    /// </summary>
    static readonly Vector2 Corner = new(0.7f, 0.1f), Size = new(0.125f, 0.625f);

    #endregion

    #region State

    /// <summary>
    /// The building the window shows, by key; null for none.
    /// </summary>
    string? _key;

    /// <summary>
    /// Interior edit mode, and whether it shows the building's interior.
    /// </summary>
    bool _editing, _showInterior = true;

    /// <summary>
    /// The selection when the window last looked: a click on a building selects it anew.
    /// </summary>
    BuildingSelection.SelectedBuilding? _lastSelected;

    /// <summary>
    /// The layouts' host side; null on a server's client.
    /// </summary>
    LevelEditorLayouts? Layouts => panel.Services?.Layouts;

    /// <summary>
    /// The window is open.
    /// </summary>
    internal bool Shown => player.FaithfulScreens.IsRegistered(Screen) && player.FaithfulScreens.IsOpen(Screen);

    /// <summary>
    /// The building in interior edit mode, by key; null while none is.
    /// </summary>
    internal string? EditedBuilding => _editing && Shown ? _key : null;

    /// <summary>
    /// The building whose interior the mode shows, by key; null for none.
    /// </summary>
    internal string? OpenBuilding => _showInterior ? EditedBuilding : null;

    /// <summary>
    /// The building the window shows, with its layouts.
    /// </summary>
    LayoutBuilding? Building => _key is { } key ? Layouts?.Find(key) : null;

    #endregion

    #region Lifetime

    /// <summary>
    /// Once a frame with the editor open: a click on a building with an interior, or on furniture in one, opens the window for it.
    /// </summary>
    internal void Update()
    {
        if (!Shown) _editing = false;

        var selected = player.BuildingSelection.Selected;
        if (ReferenceEquals(selected, _lastSelected)) return;

        _lastSelected = selected;
        if (selected is not { Record: not null, SiteId: null }) return;

        string key = BuildingSelection.HouseKeyOf(selected.Instance);
        if (Layouts?.Find(key) is { } building && HasInterior(building)) Choose(key, building);
    }

    /// <summary>
    /// Whether a building has a room to furnish: <c>interior</c> parts, or layouts made for its type.
    /// </summary>
    bool HasInterior(LayoutBuilding building) =>
        building.Record.GetReferences("interior").Count > 0 || Layouts!.Names(building.Record, exterior: false).Count > 0;

    /// <summary>
    /// Shows a building: the name boxes have its layouts' names.
    /// </summary>
    void Choose(string key, LayoutBuilding building)
    {
        if (!Open()) return;

        bool other = _key != key;
        _key = key;
        if (!other) return;

        foreach (var side in Sides)
        {
            player.FaithfulScreens.ClearSelection(Screen, side.List);
            SetName(side, Data.World.EditedLayouts.BaseName(building.Name(side.Exterior)));
        }

        if (_editing) WarnReplacements();
    }

    /// <summary>
    /// Opens the window; false when the game has no layout for it.
    /// </summary>
    bool Open()
    {
        if (!player.FaithfulScreens.IsRegistered(Screen))
        {
            if (player.UiResolve?.Invoke(LayoutFile) is not { } file) return false;

            player.FaithfulScreens.RegisterPanel(Screen, MyGuiReader.ReadLayout(file));
        }

        if (!player.FaithfulScreens.IsOpen(Screen)) player.FaithfulScreens.Open(Screen);
        return true;
    }

    /// <summary>
    /// Closes the window: interior edit mode ends and no building is chosen.
    /// </summary>
    internal void Close()
    {
        _editing = false;
        _key = null;
        _lastSelected = player.BuildingSelection.Selected;
        if (Shown) player.FaithfulScreens.Close(Screen);
    }

    #endregion

    #region Bindings

    /// <summary>
    /// The window's bindings: its place, the captions the exe sets, the lists and the buttons that can be used now.
    /// </summary>
    internal void Bind(UiBindings b)
    {
        b.TemplateScale = player.UiScale;
        b.WindowPosition = new(Corner.X * player.Width, Corner.Y * player.Height);
        b.Positions[Root] = new(0, 0, Size.X * player.Width, Size.Y * player.Height);
        b.Text[ShowButton] = "Show Interior";
        b.Text[ClearNodesButton] = "Clear Nodes";
        b.Text[EditButton] = "Interior edit mode";

        var building = Building;
        b.Text[Title] = building?.Record.Name ?? "None selected";
        foreach (string name in new[] { CentreButton, EditButton, ShowButton, ClearButton, ClearNodesButton }) Enable(b, name, building is not null);
        b.Properties[EditButton] = Ticked(_editing);
        b.Properties[ShowButton] = Ticked(_showInterior);
        foreach (var side in Sides) BindSide(b, side, building);
    }

    /// <summary>
    /// One side's list, name box and buttons: Save in interior edit mode with a name, Del with a name.
    /// </summary>
    void BindSide(UiBindings b, Side side, LayoutBuilding? building)
    {
        b.Disabled.Remove(side.Name);
        bool named = building is not null && NameOf(side).Length > 0;
        Enable(b, side.Save, named && _editing);
        Enable(b, side.Delete, named);

        var names = building is null ? [] : Layouts!.Names(building.Record, side.Exterior);
        b.Lists[side.List] = [.. names.Select(n => new UiListItem(n, ColourOf(building!, n, side.Exterior) + n))];
        b.SelectedItems[side.List] = building is null ? -1 : names.IndexOf(Data.World.EditedLayouts.BaseName(building.Name(side.Exterior)));
    }

    /// <summary>
    /// Makes a button usable, or greys it out.
    /// </summary>
    static void Enable(UiBindings b, string name, bool on)
    {
        b.Actions[name] = name;
        if (on) b.Disabled.Remove(name);
        else b.Disabled.Add(name);
    }

    /// <summary>
    /// A tick button's state.
    /// </summary>
    static Dictionary<string, string> Ticked(bool on) => new() { ["Checked"] = on ? "true" : "false", ["StateSelected"] = on ? "true" : "false" };

    /// <summary>
    /// The colour tag of a layout's line, by where it comes from (the original's); empty for the list's own ink.
    /// </summary>
    string ColourOf(LayoutBuilding building, string name, bool exterior) => Layouts!.SourceOf(building.Record, name, exterior) switch
    {
        LevelObjectState.Locked => "#ff8000",
        LevelObjectState.Owned => "#20ff20",
        LevelObjectState.Modified => "#2020ff",
        _ => "",
    };

    /// <summary>
    /// The name typed in a side's box.
    /// </summary>
    string NameOf(Side side) => player.FaithfulScreens.GetText(Screen, side.Name).Trim();

    /// <summary>
    /// Puts a name into a side's box.
    /// </summary>
    void SetName(Side side, string name) => player.FaithfulScreens.SetText(Screen, side.Name, name);

    #endregion

    #region Events

    /// <summary>
    /// A widget's event.
    /// </summary>
    internal void Action(MyGuiEvent e)
    {
        if (_key is not { } key || Building is not { } building) return;

        if (Sides.FirstOrDefault(s => e.Widget == s.List || e.Widget == s.Save || e.Widget == s.Delete) is { } side)
        {
            SideAction(key, side, e);
            return;
        }

        switch (e.Widget)
        {
            case CentreButton:
                player.FocusPosition(building.Position);
                break;
            case EditButton:
                _editing = !_editing;
                if (_editing) WarnReplacements();
                break;
            case ShowButton:
                _showInterior = !_showInterior;
                break;
            case ClearButton:
                Change(() => Layouts!.Clear(key));
                foreach (var s in Sides)
                {
                    player.FaithfulScreens.ClearSelection(Screen, s.List);
                    SetName(s, "");
                }

                break;
            case ClearNodesButton:
                Change(() => Layouts!.ClearNodes(key));
                break;
        }
    }

    /// <summary>
    /// A line of a side's list (Shift held: only its name goes into the box, to save over it), or its Save or Del.
    /// </summary>
    void SideAction(string key, Side side, MyGuiEvent e)
    {
        if (e.Widget == side.List)
        {
            if (e.Action != "select") return;

            SetName(side, e.Text);
            if (!player.HeldModifiers.HasFlag(Host.Input.KeyModifiers.Shift)) Change(() => Layouts!.Show(key, e.Text, side.Exterior));
            return;
        }

        string name = NameOf(side);
        if (name.Length == 0) return;

        if (e.Widget == side.Delete) AskDelete(key, side, name);
        else if (_editing) Change(() => Tell(Loc.Mark("Save Layout"), Layouts!.Save(key, name, side.Exterior)));
    }

    /// <summary>
    /// Asks before a layout is deleted: every building of the type can use it.
    /// </summary>
    void AskDelete(string key, Side side, string name) =>
        player.Confirm(
            Loc.Mark("Level editor"),
            side.Exterior
                ? Loc.Mark("This will remove this exterior for all buildings of this type that reference it.\nAre you sure you want to delete it?")
                : Loc.Mark("This will remove this interior for all buildings of this type that reference it.\nAre you sure you want to delete it?"),
            () => Change(() => Tell(Loc.Mark("Level editor"), Layouts!.Delete(key, name, side.Exterior))));

    /// <summary>
    /// Changes the building's layouts: the object the Transform window shows and the selection may be gone after it.
    /// </summary>
    void Change(Action change)
    {
        if (panel.Transform.ShowsPiece) panel.Transform.Close();
        player.BuildingSelection.SetBuilding(null);
        change();
    }

    /// <summary>
    /// Shows a message box when there is something to say.
    /// </summary>
    void Tell(string title, string? text)
    {
        if (text is not null) player.PlainMessageBox(title, text);
    }

    /// <summary>
    /// The original's warning for a building of a town that swaps its buildings.
    /// </summary>
    void WarnReplacements()
    {
        if (_key is not { } key || Layouts?.HasReplacements(key) != true) return;

        player.MessageBox(Loc.Mark("Interior editor"),
            Loc.Mark("Warning: Automatic building replacements are active. You may lose data editing existing interiors in this town"));
    }

    #endregion

    #region Objects

    /// <summary>
    /// Half a marker's side and how far from its middle a click still picks it, in layout pixels (engine choice).
    /// </summary>
    const float MarkerHalf = 4, MarkerReach = 9;

    /// <summary>
    /// The markers' colours: furniture and signs, nodes, item groups, and the object the Transform window shows.
    /// </summary>
    static readonly Vector4 FurnitureInk = new(1f, 0.75f, 0.2f, 0.8f), NodeInk = new(0.3f, 0.9f, 1f, 0.9f), ItemsInk = new(0.5f, 1f, 0.4f, 0.9f),
        ChosenInk = new(1f, 0.15f, 0.1f, 0.95f);

    /// <summary>
    /// The object of the edited building that a click selected by its furniture, by key; null when the click was on something else.
    /// </summary>
    internal string? PieceOf(string instance)
    {
        if (EditedBuilding is not { } key || BuildingSelection.HouseKeyOf(instance) != key || Building is not { } building) return null;

        string fixture = instance[key.Length..];
        return Layouts!.Pieces(building)
            .FirstOrDefault(p => p.Index >= 0 && fixture == (p.Exterior ? $"/exterior/{p.Index}" : $"/{p.Index}"))?.Key;
    }

    /// <summary>
    /// The objects of the edited building on the floor in view, with where they are on the screen.
    /// </summary>
    IEnumerable<(PlacedPiece Piece, Vector2 At)> Markers()
    {
        if (EditedBuilding is null || Building is not { } building) yield break;

        int floor = player.Floor?.Get() ?? 0;
        foreach (var piece in Layouts!.Pieces(building))
        {
            if (!piece.Exterior && piece.Floor != floor) continue;
            if (player.Project(piece.Position) is { } at) yield return (piece, at);
        }
    }

    /// <summary>
    /// The object whose marker is under the pointer, by key; null for none.
    /// </summary>
    string? MarkerAt(Vector2 p)
    {
        float reach = MarkerReach * player.UiScale;
        return Markers()
            .Where(m => Vector2.DistanceSquared(m.At, p) <= reach * reach)
            .OrderBy(m => Vector2.DistanceSquared(m.At, p))
            .Select(m => m.Piece.Key)
            .FirstOrDefault();
    }

    /// <summary>
    /// A left press on an object's marker opens the Transform window on it. True: the press was on one.
    /// </summary>
    internal bool Press(Vector2 p)
    {
        if (panel.LevelBuild || MarkerAt(p) is not { } hit) return false;

        panel.Transform.Show(hit);
        return true;
    }

    /// <summary>
    /// Deletes the object of <paramref name="key"/>; true when it did.
    /// </summary>
    internal bool Delete(string key)
    {
        bool gone = false;
        Change(() => gone = Layouts?.Delete(key) == true);
        return gone;
    }

    /// <summary>
    /// A right press with the BUILDINGS tool on in interior edit mode: the object under the pointer goes, never the house. True: the press is the
    /// mode's.
    /// </summary>
    internal bool ClearAt(Vector2 p)
    {
        if (EditedBuilding is null) return false;

        var picked = player.BuildingSelection.PickBuilding(p);
        if ((MarkerAt(p) ?? (picked is null ? null : PieceOf(picked.Instance))) is { } key)
        {
            if (Delete(key)) player.InterfaceSounds.Sound("Building_Undo");
            return true;
        }

        return picked is not null && BuildingSelection.HouseKeyOf(picked.Instance) == EditedBuilding;
    }

    /// <summary>
    /// The markers over the picture.
    /// </summary>
    internal void Draw(DebugOverlay o)
    {
        float half = MarkerHalf * player.UiScale;
        foreach (var (piece, at) in Markers())
        {
            bool chosen = panel.Transform.Shows(piece.Key);
            float size = chosen ? half * 1.6f : half;
            o.Rect(at.X - size, at.Y - size, at.X + size, at.Y + size, chosen ? ChosenInk : InkOf(piece));
        }
    }

    /// <summary>
    /// A marker's colour by what it marks.
    /// </summary>
    static Vector4 InkOf(PlacedPiece piece)
    {
        if (piece.Record.Type == FcsRecordType.ItemPlacementGroup) return ItemsInk;

        return piece.Record.GetBool("is node") ? NodeInk : FurnitureInk;
    }

    #endregion
}
