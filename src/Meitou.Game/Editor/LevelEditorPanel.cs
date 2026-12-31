using System.Numerics;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.Fcs;
using Meitou.Data.Ui;
using Meitou.Data.World;
using Meitou.Game.Building;
using Meitou.Game.Rendering.Objects;
using Meitou.Game.Rendering.Overlays;
using Meitou.Game.Ui;
using Meitou.Localisation;
using Meitou.Simulation;

namespace Meitou.Game.Editor;

/// <summary>
/// What the level editor needs from the host: placing and clearing level buildings, what it placed so far, and the save.
/// </summary>
public sealed class LevelEditorServices
{
    /// <summary>
    /// Places the confirmed ghosts as level buildings (not construction sites).
    /// </summary>
    public required Action<IReadOnlyList<QueuedGhost>> Place { get; init; }
    /// <summary>
    /// The buildings placed in this session, which the right click can clear.
    /// </summary>
    public required Func<IReadOnlyCollection<BuildingPlacement>> Added { get; init; }
    /// <summary>
    /// Clears the building of a key (placed here or of the level data); false when there is none.
    /// </summary>
    public required Func<string, bool> Clear { get; init; }
    /// <summary>
    /// Clears a player-built site right-clicked in the editor; null or false when the target is not a player-built site.
    /// </summary>
    public Func<string, bool>? ClearPlayerBuilding { get; init; }
    /// <summary>
    /// Whether the level data building of a key was cleared.
    /// </summary>
    public required Func<string, bool> IsCleared { get; init; }
    /// <summary>
    /// Writes the edits into the editor's mod; returns the message to show.
    /// </summary>
    public required Func<string> Save { get; init; }
    /// <summary>
    /// "Fix stuff": repairs the loaded zones' buildings and returns the message to show; null on a server's client.
    /// </summary>
    public Func<string>? Fix { get; init; }
    /// <summary>
    /// Places a record of a list window's tool (its top bar button's name) at a world position; the placed thing's key, null when it cannot stand
    /// there. Null on a server's client.
    /// </summary>
    public Func<string, string, Vector3, string?>? PlaceRecord { get; init; }
    /// <summary>
    /// A listed record's ghost parts at the origin.
    /// </summary>
    public Func<string, IReadOnlyList<PlacedMesh>>? RecordParts { get; init; }
    /// <summary>
    /// The nearest map feature a ray meets within a distance, by key.
    /// </summary>
    public Func<(Vector3 Origin, Vector3 Direction), float, string?>? PickFeature { get; init; }
    /// <summary>
    /// Leaves a copy of the map feature of a key where it stands.
    /// </summary>
    public Func<string, bool>? CopyFeature { get; init; }
    /// <summary>
    /// Deletes the map feature of a key.
    /// </summary>
    public Func<string, bool>? DeleteFeature { get; init; }
    /// <summary>
    /// The scale the map feature of a key stands with.
    /// </summary>
    public Func<string, Vector3>? FeatureScale { get; init; }
    /// <summary>
    /// Moves, rotates and scales the map feature of a key; returns its key afterwards, null when gone.
    /// </summary>
    public Func<string, Vector3, Quaternion, Vector3, string?>? MoveFeature { get; init; }
    /// <summary>
    /// Reads the current <see cref="MapFeature"/> of a key (for undo/redo); null when gone.
    /// </summary>
    public Func<string, MapFeature?>? FeatureOf { get; init; }
    /// <summary>
    /// Places an exact <see cref="MapFeature"/> (for undo/redo) and returns its key; null outside the map.
    /// </summary>
    public Func<MapFeature, string?>? RestoreFeature { get; init; }
    /// <summary>
    /// Leaves a copy of the map feature of a key where it stands and returns the copy's key; null when gone.
    /// </summary>
    public Func<string, string?>? DuplicateFeature { get; init; }
    /// <summary>
    /// The renderer placement id and floor for outlining the selected map feature; null when none.
    /// </summary>
    public Func<string, (string PlacementId, float Floor)?>? FeatureOutline { get; init; }
    /// <summary>
    /// Local-space ghost preview parts of a level building (including interiors, layout furniture and ruined state); null when gone.
    /// </summary>
    public Func<string, Vector3, IReadOnlyList<PlacedMesh>?>? PreviewBuilding { get; init; }
    /// <summary>
    /// The world rotation of a level building matching <c>(parentId, near)</c> (for <c>PARENT</c> axis mode on interior furniture/turrets).
    /// </summary>
    public Func<string, Vector3, Quaternion?>? ParentRotation { get; init; }
    /// <summary>
    /// The placed fog volumes; null on a server's client.
    /// </summary>
    internal LevelEditorFog? Fog { get; init; }
    /// <summary>
    /// The placed towns; null on a server's client.
    /// </summary>
    internal LevelEditorTowns? Towns { get; init; }
    /// <summary>
    /// The building layouts; null on a server's client.
    /// </summary>
    internal LevelEditorLayouts? Layouts { get; init; }
    /// <summary>
    /// The navmesh and road tools; null on a server's client.
    /// </summary>
    internal LevelEditorRoads? Roads { get; init; }
    /// <summary>
    /// The name of the mod the edits are saved into, shown on the bar.
    /// </summary>
    public required string ModName { get; init; }
    /// <summary>
    /// The mod saved into: the one chosen, else <see cref="ModName"/>.
    /// </summary>
    public required Func<string> ChosenMod { get; init; }
    /// <summary>
    /// The names of the mods that can be saved into.
    /// </summary>
    public required Func<IReadOnlyList<string>> ModNames { get; init; }
    /// <summary>
    /// Chooses the mod to save into, by name.
    /// </summary>
    public required Action<string> ChooseMod { get; init; }
    /// <summary>
    /// Where the building of a key stands and where it comes from (the Transform window's lines); null when there is none.
    /// </summary>
    public Func<string, LevelTransform?>? Inspect { get; init; }
    /// <summary>
    /// Stands the building of a key at a world position (absolute height) and rotation; returns its key afterwards (another one when it moved into
    /// another zone), null when there is none.
    /// </summary>
    public Func<string, Vector3, Quaternion, string?>? Move { get; init; }
    /// <summary>
    /// REVERT: the building of a key back where the layers before the editor's mod put it; returns its key, null when there is none.
    /// </summary>
    public Func<string, string?>? Revert { get; init; }
    /// <summary>
    /// The ground height at a world X and Z (RESET in POSITION mode stands the building on it).
    /// </summary>
    public Func<float, float, float>? Ground { get; init; }
}

/// <summary>
/// The level editor (docs/game/level-editor.md): the original's top bar (<c>Kenshi_LevelEditor</c>) and its tools (Town Placement, Reset Population,
/// Buildings, Items, Fix stuff, Navmesh Tools, Terrain Features, Terrain Fog, Save Mod and Exit). With no tool on, a click on a building opens its
/// Transform window (<see cref="LevelTransformWindow"/>), one with an interior its Layout window too (<see cref="LevelLayoutWindow"/>).
/// </summary>
sealed class LevelEditorPanel(PlayerInterface player)
{
    /// <summary>
    /// What the editor needs from the host; null while the host has not set it (the editor does not open).
    /// </summary>
    internal LevelEditorServices? Services;
    /// <summary>
    /// Whether the top bar is open, and whether its BUILDINGS tool (build mode in the editor's mode) is on.
    /// </summary>
    internal bool LevelEditor, LevelBuild;
    /// <summary>
    /// Whether confirmed editor placements are created as destroyed ruins (rebuildable by players).
    /// </summary>
    internal bool PlaceAsRuin;
    /// <summary>
    /// Whether confirmed editor placements outside a player outpost belong to the nearest town rather than static level data or the admin's own
    /// faction; enabled automatically when opening the editor on a server replica.
    /// </summary>
    internal bool PlaceTownOwned;
    /// <summary>
    /// Every BUILDING record id of the build menu's catalog, made on first use: the editor offers them all.
    /// </summary>
    HashSet<string>? _levelEveryBuilding;
    /// <summary>
    /// The Transform window, made on first use.
    /// </summary>
    LevelTransformWindow? _transform;

    /// <summary>
    /// The Transform window: a click on a building with no tool on opens it, to move or turn the building.
    /// </summary>
    internal LevelTransformWindow Transform => _transform ??= new(player, this);

    /// <summary>
    /// The list window, made on first use.
    /// </summary>
    LevelRecordWindow? _records;

    /// <summary>
    /// The list window of the tools that place a record.
    /// </summary>
    internal LevelRecordWindow Records => _records ??= new(player, this);

    /// <summary>
    /// The fog window, made on first use.
    /// </summary>
    LevelFogWindow? _fog;

    /// <summary>
    /// The Terrain Fog tool's window.
    /// </summary>
    internal LevelFogWindow Fog => _fog ??= new(player, this);

    /// <summary>
    /// The Layout window, made on first use.
    /// </summary>
    LevelLayoutWindow? _layout;

    /// <summary>
    /// The Layout window: the layouts of the building clicked, and interior edit mode.
    /// </summary>
    internal LevelLayoutWindow Layout => _layout ??= new(player, this);

    /// <summary>
    /// The Navigation window, made on first use.
    /// </summary>
    LevelNavigationWindow? _navigation;

    /// <summary>
    /// The Navmesh Tools window (NavMesh and Roads tabs).
    /// </summary>
    internal LevelNavigationWindow Navigation => _navigation ??= new(player, this);

    /// <summary>
    /// The interactive road and foliage-disc tool, made on first use.
    /// </summary>
    LevelRoadTool? _roadTool;

    /// <summary>
    /// The interactive road and foliage-disc editing tool.
    /// </summary>
    internal LevelRoadTool RoadTool => _roadTool ??= new(player, this);

    /// <summary>
    /// The undo/redo history for Terrain Features, Transform window edits and Terrain Fog, made on first use.
    /// </summary>
    LevelEditorHistory? _history;

    /// <summary>
    /// The level editor's undo/redo history (<c>Ctrl+Z</c>, <c>Ctrl+Y</c>, <c>Ctrl+Shift+Z</c>).
    /// </summary>
    internal LevelEditorHistory History => _history ??= new(player, this);

    /// <summary>
    /// The width the open tool's window takes at the left of the screen, in layout pixels; 0 with none open.
    /// </summary>
    internal float ToolWidth => Records.Tool is not null ? LevelRecordWindow.WindowSize.X : Fog.Shown ? LevelFogWindow.WindowSize.X : 0;

    /// <summary>
    /// Closes the tools' windows: one tool's closes the others'.
    /// </summary>
    internal void CloseTools()
    {
        Records.Close();
        Fog.Close();
        Navigation.Close();
    }

    /// <summary>
    /// Another world came: what was chosen in the one before is let go of.
    /// </summary>
    internal void WorldReplaced()
    {
        History.Clear();
        Fog.Choose(null);
        Records.Close();
        Transform.Close();
        Layout.Close();
        Navigation.Close();
    }

    /// <summary>
    /// Selection outline colour for a selected terrain feature in the level editor (warm brass-gold).
    /// </summary>
    static readonly Vector4 SelectedFeatureOutline = new(0.95f, 0.78f, 0.35f, 1.0f);

    /// <summary>
    /// Appends the level editor's selection outline (currently the selected terrain feature) to <paramref name="outlines"/>.
    /// </summary>
    internal void AddOutlines(List<(string Key, float Floor, Vector4 Colour)> outlines)
    {
        if (!LevelEditor || Transform.Feature is not { } featureKey) return;
        if (Services?.FeatureOutline?.Invoke(featureKey) is not { } hit) return;

        outlines.Add((hit.PlacementId, hit.Floor, SelectedFeatureOutline));
    }

    /// <summary>
    /// The editor's marks over the picture: roads/discs, the chosen fog block's edges, the edited building's objects and the Transform window's gizmo.
    /// </summary>
    internal void Draw(DebugOverlay o, Vector2 pointer)
    {
        RoadTool.Draw(o, pointer);
        Fog.Draw(o);
        Layout.Draw(o);
        Transform.Draw(o, pointer);
    }

    /// <summary>
    /// A drag's or a held record's ghost wants drawing.
    /// </summary>
    internal bool WantsGhost => Transform.WantsGhost || Records.Holding;

    /// <summary>
    /// What the editor needs from the host (the host sets it).
    /// </summary>
    public LevelEditorServices? LevelHost { get => Services; set => Services = value; }

    /// <summary>
    /// Opens the top bar (the F10 menu's Tools); the game keeps running under it.
    /// </summary>
    public void OpenLevelEditor()
    {
        if (Services is null || !player.Session.MayCheat) return;

        if (!LevelEditor) PlaceTownOwned = player.Session is not Host.WorldSession;
        LevelEditor = true;
        player.FaithfulScreens.Open("leveleditor");
    }

    /// <summary>
    /// The original's <c>editor_toggle</c> (Shift+F12): opens the level editor, or closes it.
    /// </summary>
    public void ToggleLevelEditor()
    {
        if (LevelEditor) CloseLevelEditor();
        else OpenLevelEditor();
    }

    /// <summary>
    /// Closes the top bar, and build mode with it while the BUILDINGS tool is on.
    /// </summary>
    void CloseLevelEditor()
    {
        if (LevelBuild) player.Build.SetBuildMode(false);
        LevelEditor = false;
        player.FaithfulScreens.Close("leveleditor");
        Transform.Close();
        Layout.Close();
        CloseTools();
    }

    /// <summary>
    /// Once a frame, before build mode's update: Esc may have closed the bar; a building clicked opens the Transform window.
    /// </summary>
    internal void UpdateLevelEditor()
    {
        if (LevelEditor && (!player.FaithfulScreens.IsOpen("leveleditor") || !player.Session.MayCheat)) CloseLevelEditor();
        if (LevelBuild && !player.Build.Active) LevelBuild = false;
        if (!LevelEditor) return;

        Fog.Update();
        Records.Update();
        Navigation.Update();

        // The Transform window asks it which object of the edited building a click was on.
        Layout.Update();
        Transform.Update();
    }

    /// <summary>
    /// How far past the ground a click still reaches a map feature (its collision lies on or a little in it; engine choice).
    /// </summary>
    const float FeatureSlack = 5;

    /// <summary>
    /// A left press in the world with the bar open: the road/disc tool, the gizmo's handle, a held record's place, or the map feature under the
    /// pointer, which opens the Transform window (a building in front of it is the selection's). True: the press is the editor's.
    /// </summary>
    internal bool WorldPress(Vector2 p, bool ctrl, bool shift)
    {
        if (RoadTool.Press(p, shift)) return true;
        if (Transform.Press(p, copy: ctrl) || Records.Press(keep: ctrl, shift) || Layout.Press(p)) return true;
        if (LevelBuild || Services?.PickFeature is not { } pick || player.Ray(p) is not { } ray) return false;
        if (player.Picking.Pick(p) is not null) return false;

        float reach = player.BuildingSelection.PickBuildingAt(p)?.T
            ?? player.Picking.PickReach(ray.Origin, ray.Direction, FeatureReach).Reach + FeatureSlack;
        if (pick(ray, reach) is not { } key) return false;

        Transform.Show(key);
        return true;
    }

    /// <summary>
    /// Pointer move while the editor is open: the Transform gizmo drag or the road/disc tool.
    /// </summary>
    internal bool WorldMove(Vector2 p, bool shift) => Transform.Drag(p) || (LevelEditor && RoadTool.Move(p, shift));

    /// <summary>
    /// Left release while the editor is open: the Transform gizmo drag or the road/disc tool.
    /// </summary>
    internal bool WorldRelease(Vector2 p) => Transform.Release() || (LevelEditor && RoadTool.Release(p));

    /// <summary>
    /// Right press in the world while the editor is open: cancels/stops road or disc edits.
    /// </summary>
    internal bool WorldRightPress(Vector2 p) => LevelEditor && RoadTool.RightPress(p);

    /// <summary>
    /// How far a click reaches a map feature where the ray meets no ground (engine choice).
    /// </summary>
    const float FeatureReach = 6000;

    /// <summary>
    /// Handles level-editor undo/redo shortcuts (<c>Ctrl+Z</c>, <c>Ctrl+Y</c>, <c>Ctrl+Shift+Z</c>) when the editor bar is open and build mode is
    /// not active; returns true when taken.
    /// </summary>
    internal bool ShortcutKey(Host.Input.Key key, bool ctrl, bool shift)
    {
        if (!LevelEditor || LevelBuild || !ctrl) return false;
        if (key == Host.Input.Key.Z && !shift) return History.Undo();
        if (key == Host.Input.Key.Y || (key == Host.Input.Key.Z && shift)) return History.Redo();
        return false;
    }

    /// <summary>
    /// Delete with selected roads/discs, a placed town held, or the Transform window on a map feature or a layout's object, deletes it; true when it
    /// did.
    /// </summary>
    internal bool DeleteSelected()
    {
        if (LevelEditor && RoadTool.DeleteSelected()) return true;
        if (LevelEditor && Records.DeleteHeld()) return true;
        if (!LevelEditor) return false;

        if (Transform.Piece is { } piece)
        {
            if (!Layout.Delete(piece)) return false;
            player.InterfaceSounds.Sound("Building_Undo");
            Transform.Close();
            return true;
        }

        if (Transform.Feature is not { } feature) return false;

        var before = Services?.FeatureOf?.Invoke(feature);
        if (Services?.DeleteFeature?.Invoke(feature) != true) return false;

        if (before is not null) History.RecordFeatureDeleted(feature, before);
        player.InterfaceSounds.Sound("Building_Undo");
        Transform.Close();
        return true;
    }

    /// <summary>
    /// Stops placing without leaving the editor or build mode: the list's choice and the ghost go, the queued ghosts stay (Meitou's choice, the
    /// original's way is <b>Unknown</b>).
    /// </summary>
    internal void DropPlacementChoice()
    {
        player.Build.BuildDiscarded = true;
        player.Build.BuildMember = null;
        player.Build.Ghost = null;
        player.Build.WallLine = null;
        player.Build.WallPieces.Clear();
        player.FaithfulScreens.ClearSelection("build", "BuildingsList");
    }

    /// <summary>
    /// Esc in the editor's build window drops the placement choice first; true when there was one (a second Esc closes the window as before).
    /// </summary>
    internal bool LevelEscape()
    {
        if (!LevelBuild || !player.Build.Active || player.Build.CurrentBuilding() is null || player.FaithfulScreens.OpenScreens[^1] != "build")
            return false;
        DropPlacementChoice();
        return true;
    }

    /// <summary>
    /// Every BUILDING counts as available in the editor, but the stock town buildings' copies (<see cref="StockBuildings.IsCopy"/>): the town
    /// records they copy are listed, and a level naming a copy would name a record only Meitou makes.
    /// </summary>
    internal IReadOnlySet<string> LevelEveryBuilding() => _levelEveryBuilding ??= player.Build.Services is { } host
        ? [.. host.Menu.Catalog.Select(b => b.Id).Where(IsLevelBuilding)] : [];

    /// <summary>
    /// Whether the editor offers BUILDING <paramref name="id"/>: not a stock town building's copy.
    /// </summary>
    bool IsLevelBuilding(string id) =>
        player.GameDb?.Invoke() is not { } db || !StockBuildings.IsCopy(db, id);

    /// <summary>
    /// The top bar, centred at the top of the screen as in the original (its layout puts it at the left).
    /// </summary>
    internal static MyGuiLayout LevelEditorBar(MyGuiLayout layout) =>
        layout with { Roots = [.. layout.Roots.Select(r => r.RealPosition
            ? r with { Position = r.Position with { X = (1 - r.Position.Width) / 2 }, Children = [.. r.Children, .. SwitchButtons()] } : r)] };

    /// <summary>
    /// Meitou's own switches of the BUILDINGS tool: placed buildings are the town's, and placed as ruins.
    /// </summary>
    const string TownSwitch = "townowned", RuinSwitch = "ruin";

    /// <summary>
    /// The switches' buttons, in the bar's free place under Reset Population.
    /// </summary>
    static IReadOnlyList<MyGuiWidget> SwitchButtons() => MyGuiReader.ParseLayout($"""
        <MyGUI type="Layout">
          <Widget type="Button" skin="Kenshi_Button1" position_real="0.0131579 0.625 0.114 0.3125" name="{TownSwitch}"/>
          <Widget type="Button" skin="Kenshi_Button1" position_real="0.127158 0.625 0.0965 0.3125" name="{RuinSwitch}"/>
        </MyGUI>
        """).Roots;

    /// <summary>
    /// The top bar's buttons in layout order.
    /// </summary>
    static readonly string[] LevelEditorButtons = ["towns", "populate", "buildings", "items", "snaps", "navmesh", "features",
        "fogfeatures", "save", "exit", TownSwitch, RuinSwitch];

    /// <summary>
    /// Fills the top bar's bindings: its buttons, the Town Owned and Place as Ruin toggles, the mod's name and the exe's "Fix stuff" caption.
    /// </summary>
    internal void BindLevelEditorScreen(UiBindings b)
    {
        foreach (string name in LevelEditorButtons)
        {
            b.Disabled.Remove(name);
            b.Actions[name] = name;
        }

        b.Text[TownSwitch] = PlaceTownOwned ? "Town: ON" : "Town: OFF";
        b.Text[RuinSwitch] = PlaceAsRuin ? "Ruin: ON" : "Ruin: OFF";
        b.Text["snaps"] = "Fix stuff";   // the exe sets this caption over the layout's "Update Snaps"
        BindModBox(b);
    }

    /// <summary>
    /// The mod box: the mods that can be saved into, the chosen one shown; a server's client saves into none.
    /// </summary>
    void BindModBox(UiBindings b)
    {
        if (player.Session is not Host.WorldSession || Services is not { } host)
        {
            b.Text["mod"] = "MP Server";
            return;
        }

        var names = host.ModNames();
        string chosen = host.ChosenMod();
        b.Text["mod"] = chosen;
        b.Lists["mod"] = [.. names.Select(name => new UiListItem(name, name))];
        b.SelectedItems["mod"] = names.ToList().IndexOf(chosen);
    }

    /// <summary>
    /// SAVE MOD asks first, naming the mod: it may be one of the player's own or a downloaded one, whose files change without a copy being kept.
    /// </summary>
    void AskSave(LevelEditorServices host)
    {
        if (player.Session is not Host.WorldSession)
        {
            player.Notice(host.Save());
            return;
        }

        player.Confirm(
            Loc.Mark("Level editor"),
            Loc.Tr("Are you sure you want to save the mod?") + "\n\n" + host.ChosenMod(),
            () => player.Notice(host.Save()));
    }

    /// <summary>
    /// A top bar button: opens the chosen tool, toggles Town/Ruin placement flags, saves the mod, or closes the bar.
    /// </summary>
    internal void LevelEditorAction(MyGuiEvent e)
    {
        switch (e.Widget)
        {
            case TownSwitch:
                PlaceTownOwned = !PlaceTownOwned;
                player.Notice(PlaceTownOwned
                    ? "Level editor: Town Owned ON (placements in towns belong to the town)"
                    : "Level editor: Town Owned OFF");
                break;
            case RuinSwitch:
                PlaceAsRuin = !PlaceAsRuin;
                player.Notice(PlaceAsRuin
                    ? "Level editor: Place as Ruin ON (buildings placed destroyed)"
                    : "Level editor: Place as Ruin OFF (buildings placed intact)");
                break;
            case "buildings":
                if (LevelBuild)
                {
                    player.Build.SetBuildMode(false);
                    break;
                }
                if (player.Build.Active) player.Build.SetBuildMode(false);
                CloseTools();
                LevelBuild = true;
                player.Build.SetBuildMode(true);
                if (!player.Build.Active) LevelBuild = false;
                break;
            case "snaps":
                if (Services?.Fix is { } fix) player.PlainMessageBox(Loc.Mark("Level editor"), fix());
                else player.Notice(Host.Replica.ReplicaRefusals.SingleplayerOnly(), true);
                break;
            case LevelRecordWindow.TownsTool:
                if (Services?.Towns is null) player.Notice(Host.Replica.ReplicaRefusals.SingleplayerOnly(), true);
                else Records.Toggle(e.Widget, Loc.Mark("Town Placement"), FcsRecordType.Town);
                break;
            case LevelRecordWindow.ItemsTool:
                if (Services?.Layouts is null) player.Notice(Host.Replica.ReplicaRefusals.SingleplayerOnly(), true);
                else Records.Toggle(e.Widget, Loc.Mark("Items"), FcsRecordType.ItemPlacementGroup);
                break;
            case "features":
                ToggleRecords(e.Widget, Loc.Mark("Terrain Features"), FcsRecordType.MapFeatures);
                break;
            case "fogfeatures":
                if (Services?.Fog is null) player.Notice(Host.Replica.ReplicaRefusals.HostOnly(), true);
                else Fog.Toggle();
                break;
            case "navmesh":
                if (Services?.Roads is null) player.Notice(Host.Replica.ReplicaRefusals.SingleplayerOnly(), true);
                else Navigation.Toggle();
                break;
            case "populate":
                AskResetPopulation();
                break;
            case "save":
                if (Services is { } host) AskSave(host);
                break;
            case "mod":
                if (e.Action == "select") Services?.ChooseMod(e.Text);
                break;
            case "exit":
                CloseLevelEditor();
                break;
            default:
                string caption = e.Widget == "snaps" ? "Fix stuff"
                    : player.FaithfulScreens.Layout("leveleditor").Find(e.Widget)?.Properties.GetValueOrDefault("Caption") ?? e.Widget;
                player.Notice($"{caption}: not in Meitou yet");
                break;
        }
    }

    /// <summary>
    /// A tool that places a record of <paramref name="type"/>: its list window opens or closes. A server's client cannot place them.
    /// </summary>
    void ToggleRecords(string tool, string caption, FcsRecordType type)
    {
        if (Services?.PlaceRecord is null) player.Notice(Host.Replica.ReplicaRefusals.HostOnly(), true);
        else Records.Toggle(tool, caption, type);
    }

    /// <summary>
    /// RESET POPULATION asks first (engine choice: the original clears the world at once), as nobody comes back from it.
    /// </summary>
    void AskResetPopulation() =>
        player.Confirm(
            Loc.Mark("Reset population"),
            Loc.Mark("This deletes everybody in the world, your own squads too. Towns stay empty. Save first if you want to play on.\n\n"
                + "Delete everybody?"),
            () => player.Session.Enqueue(new DebugResetPopulation { Tick = player.Session.CommandTick }),
            large: true);

    /// <summary>
    /// The COMMANDS box in the editor: the original's lines (exe strings; the screenshot shows them in this order) with Meitou's keys.
    /// </summary>
    internal static readonly string[] LevelCommandLines =
    [
        "Place Building: Left-Click", "Clear Building: Right-Click", "Rotate: < > or , . keys", "Change Height: + and -", "Change Slope: [ and ]",
        "Undo: Backspace", "Cancel All: Esc",
        "Press [Confirm] when finished",
    ];

    /// <summary>
    /// The COMMANDS box text in the editor's build window, with the current Town Owned and Place as Ruin toggle states appended.
    /// </summary>
    internal string LevelCommandsText() =>
        string.Join('\n', LevelCommandLines)
        + "\n"
        + (PlaceTownOwned ? "Town Owned: ON" : "Town Owned: OFF")
        + " | "
        + (PlaceAsRuin ? "Place as Ruin: ON" : "Place as Ruin: OFF");

    /// <summary>
    /// CONFIRM in the editor's build mode: places the queued ghosts as level buildings and clears the queue.
    /// </summary>
    internal void LevelConfirm()
    {
        if (Services is null || player.Build.BuildQueue.Count == 0) return;
        player.InterfaceSounds.Sound("Building_Confirm");
        Services.Place([.. player.Build.BuildQueue]);
        player.Build.BuildQueue.Clear();
    }

    /// <summary>
    /// Picks the nearest session-placed level-editor building hit by <paramref name="ray"/> closer than <paramref name="maxT"/>, handling tilted
    /// meshes, footprints, plots, and collisionless items alike. The one shared picker for both right-click clearing and gizmo selection.
    /// </summary>
    internal (Data.World.BuildingPlacement Placement, float T)? PickAddedLevelBuilding((Vector3 Origin, Vector3 Direction) ray, float maxT,
        float? terrain = null)
    {
        if (Services is not { } host || player.Build.Services is not { } buildHost) return null;

        float bestT = maxT;
        Data.World.BuildingPlacement? best = null;
        foreach (var b in host.Added())
        {
            if (AddedRayT(ray, b, buildHost.Placement, terrain) is { } t && t < bestT) (bestT, best) = (t, b);
        }

        return best is null ? null : (best, bestT);
    }

    /// <summary>
    /// Where <paramref name="ray"/> meets a session-placed building (null: it misses): its tilted mesh, else its footprint, else its plot, else a
    /// short upright segment for an item with neither.
    /// </summary>
    float? AddedRayT((Vector3 Origin, Vector3 Direction) ray, Data.World.BuildingPlacement b, Building.PlacementServices placement, float? terrain)
    {
        var worldPos = player.Build.Gizmo.WorldPositionOf(b);
        var bounds = placement.Footprint(b.BuildingId);
        if (bounds is not null && Ui.WorldPicking.Tilted(b.Rotation)
                && player.Picking.TiltedBuildingRayT(ray, b.BuildingId, worldPos, b.Rotation) is { } tiltedT)
            return tiltedT;

        var yaw = Quaternion.CreateFromAxisAngle(Vector3.UnitY, Building.PlacementCheck.YawOf(b.Rotation));
        if (bounds is { } footprint)
        {
            return player.Picking.BuildingRayT(ray, footprint.Place(worldPos, yaw), footprint.YMin, footprint.YMax, b.BuildingId, worldPos,
                worldPos.Y, yaw);
        }

        if (placement.Plot(b.BuildingId) is { } plot) return Ui.WorldPicking.BareT(ray, plot, worldPos, yaw, terrain, built: false);
        return Ui.WorldPicking.RaySegment(ray.Origin, ray.Direction, worldPos, worldPos + new Vector3(0f, 16f, 0f), 12f);
    }

    /// <summary>
    /// A right click with the editor's BUILDINGS tool open: cancels an active gizmo drag, else drops the queued ghost under the cursor, else clears
    /// the nearest building the ray meets before the ground (one placed in this session or a level-data one), and a right click on nothing drops the
    /// placement choice. In interior edit mode it clears an object of the edited building. True: the click is the editor's.
    /// </summary>
    internal bool LevelClearAt(Vector2 p)
    {
        if (!LevelBuild || Services is not { } host || player.Ray(p) is not { } ray) return false;
        if (player.Build.Gizmo.Dragging)
        {
            player.Build.Gizmo.EndDrag(player.Build, cancel: true);
            return true;
        }

        var (ground, terrain) = player.Picking.PickReach(ray.Origin, ray.Direction, 6000);
        var groundPoint = player.Picking.GroundHit(ray.Origin, ray.Direction);
        int queued = player.Build.FindQueuedUnderRay(ray);
        if (queued < 0 && groundPoint is { } g)
            queued = player.Build.BuildQueue.FindLastIndex(q => q.Hull is { } hull && Inside(hull, new Vector2(g.X, g.Z)));
        if (queued >= 0)
        {
            player.InterfaceSounds.Sound("Building_Undo");
            player.Build.BuildQueue.RemoveAt(queued);
            return true;
        }

        if (Layout.ClearAt(p)) return true;

        string? best = PickAddedLevelBuilding(ray, ground, terrain)?.Placement.Key;
        // Furniture selects itself; the editor clears the house it stands in (or a player/town-built site directly). A wall's short piece,
        // connector or wedge is cleared by itself, as the gizmo selects it.
        if (best is null && player.BuildingSelection.PickBuilding(p) is { } picked)
        {
            if (picked.SiteId is { } wallOrSite)
            {
                string siteId = player.Build.PickPieceAt(p) is { } piece && player.Build.WallOf(piece.Site).Id == wallOrSite
                    ? piece.Site.Id
                    : wallOrSite;
                if (host.ClearPlayerBuilding?.Invoke(siteId) == true)
                {
                    if (player.BuildingSelection.Selected?.SiteId == siteId)
                        player.BuildingSelection.SetBuilding(null);
                    player.InterfaceSounds.Sound("Building_Undo");
                    return true;
                }
            }
            else if (player.Session is Host.WorldSession && picked.Record is not null)
            {
                best = BuildingSelection.HouseKeyOf(picked.Instance);
            }
        }
        if (best is null) DropPlacementChoice();
        else if (host.Clear(best))
        {
            if (player.BuildingSelection.Selected is { } selected && BuildingSelection.HouseKeyOf(selected.Instance) == best)
                player.BuildingSelection.SetBuilding(null);
            player.InterfaceSounds.Sound("Building_Undo");
        }
        return true;

        static bool Inside(Vector2[] polygon, Vector2 point)
        {
            bool inside = false;
            for (int i = 0, j = polygon.Length - 1; i < polygon.Length; j = i++)
                if ((polygon[i].Y > point.Y) != (polygon[j].Y > point.Y)
                    && point.X < (polygon[j].X - polygon[i].X) * (point.Y - polygon[i].Y) / (polygon[j].Y - polygon[i].Y) + polygon[i].X)
                    inside = !inside;
            return inside;
        }
    }
}