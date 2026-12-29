using System.Globalization;
using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Economy;
using Meitou.Data.World;
using Meitou.Game.Building;
using Meitou.Game.Rendering.Objects;
using Meitou.Localisation;
using Meitou.Simulation.Population;

namespace Meitou.Game.Editor;

/// <summary>
/// A building whose layouts the level editor shows or edits: where it stands and the names of the layouts it has.
/// </summary>
sealed record LayoutBuilding(BuildingPlacement Placement, GameRecord Record, GameRecord State, Vector3 Position, string Interior, string Exterior)
{
    /// <summary>
    /// The name of one side's layout; "" for none.
    /// </summary>
    internal string Name(bool exterior) => exterior ? Exterior : Interior;
}

/// <summary>
/// An object of a building's layout as it stands in the world: its key (<see cref="LevelEditorLayouts.KeyOf"/>), what it is and its place among the
/// furniture of its side (-1 for an item group), which names its fixture.
/// </summary>
sealed record PlacedPiece(string Key, string Id, GameRecord Record, Vector3 Position, Quaternion Rotation, int Floor, bool Outside, bool Exterior, int Index);

/// <summary>
/// The level editor's building layouts (docs/game/interior-editor.md): a building is given another layout, or one of its own that its furniture is
/// edited in, which is saved as a layout of the chosen mod.
/// </summary>
sealed class LevelEditorLayouts(GameHost host, LevelEditorHost editor)
{
    #region The building

    /// <summary>
    /// The edited layouts.
    /// </summary>
    internal readonly LevelLayoutEdits Edits = new();

    /// <summary>
    /// The building of <paramref name="key"/> with its layouts; null for one without a state to name them, a ruin, and a house the player emptied.
    /// </summary>
    internal LayoutBuilding? Find(string key)
    {
        if (host.Scene.Objects is not { } objects || editor.Moves.Find(objects, key) is not { } placement) return null;

        return Resolve(objects, placement);
    }

    /// <summary>
    /// <paramref name="placement"/> with its layouts (<see cref="Find"/>).
    /// </summary>
    LayoutBuilding? Resolve(WorldObjects objects, BuildingPlacement placement)
    {
        if (host.TownChanges.IsEmptied(placement.Key)) return null;
        if (objects.Database.Find(placement.BuildingId) is not { } record || placement.StateIn(objects.Levels) is not { } state) return null;

        // A town override or the loaded save gave it others than its state names, unless they were edited since.
        var ruin = host.TownChanges.ShownRuins.GetValueOrDefault(placement.Key);
        if (ruin?.Destroyed ?? state.GetBool("destroyed")) return null;

        bool edited = editor.LevelEdits.Laid.ContainsKey(placement.Key) || editor.LevelEdits.IsAdded(placement.Key);
        string Name(bool exterior) => !edited && ruin is not null ? ruin.Building.LayoutName(exterior) : placement.LayoutName(state, exterior);

        return new(placement, record, state, editor.Moves.WorldPosition(placement), Name(false), Name(true));
    }

    /// <summary>
    /// The names of the layouts a building can have, by name.
    /// </summary>
    internal List<string> Names(GameRecord building, bool exterior) =>
        host.Scene.Objects is not { } objects ? []
        :
        [
            .. objects.Layouts.Names(building, exterior)
                .Where(n => n.Length > 0 && !EditedLayouts.IsWorking(n))
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.OrdinalIgnoreCase),
        ];

    /// <summary>
    /// Whether the town a building stands in puts other buildings in place of its own, so what is edited there can be lost (the original warns).
    /// </summary>
    internal bool HasReplacements(string key) =>
        host.PopData?.Sites.FirstOrDefault(s => s.Buildings.Any(b => b.Key == key)) is { } site
        && host.Scene.Database?.Find(site.Record.Id)?.GetReferences("buildings replacements").Count > 0;

    #endregion

    #region The lists' colours

    /// <summary>
    /// The layers' files, read when a colour or an id is first asked for.
    /// </summary>
    InteriorLayers? _layers;

    /// <summary>
    /// The layers' files.
    /// </summary>
    InteriorLayers Layers => _layers ??= new(host.Scene.Objects!.Levels);

    /// <summary>
    /// The mod each layout was saved into since the game started, by string id.
    /// </summary>
    readonly Dictionary<string, string> _savedInto = new(StringComparer.Ordinal);

    /// <summary>
    /// The place of a mod among the level layers: after all of them while it is not loaded.
    /// </summary>
    int LayerOf(string mod)
    {
        var layers = host.Scene.Objects!.Levels.Layers;
        int index = layers.FindIndex(l => l.Name == mod);
        return index < 0 ? layers.Count : index;
    }

    /// <summary>
    /// Where a layout comes from, seen from the chosen mod: made or changed by it, changed by a later one, or neither.
    /// </summary>
    internal LevelObjectState SourceOf(GameRecord building, string name, bool exterior)
    {
        if (host.Scene.Objects is not { } objects || objects.Layouts.Find(building, name, exterior) is not { } layout) return LevelObjectState.None;

        var layers = Layers.Of(layout.StringId).ToList();
        if (_savedInto.TryGetValue(layout.StringId, out string? saved)) layers.Add(LayerOf(saved));
        if (layers.Count == 0) return LevelObjectState.None;

        int mod = LayerOf(editor.Mod.Name), last = layers.Max();
        if (last > mod) return LevelObjectState.Locked;
        if (layers.Min() == mod) return LevelObjectState.Owned;
        return last == mod ? LevelObjectState.Modified : LevelObjectState.None;
    }

    #endregion

    #region Giving a building layouts

    /// <summary>
    /// Shows layout <paramref name="name"/> on one side of the building of <paramref name="key"/>: what it held on that side goes.
    /// </summary>
    internal bool Show(string key, string name, bool exterior)
    {
        if (Find(key) is not { } building) return false;

        Give(building, exterior ? building.Interior : name, exterior ? name : building.Exterior, before: Order(building), renamed: null);
        return true;
    }

    /// <summary>
    /// CLEAR: the building has no layout on either side.
    /// </summary>
    internal void Clear(string key)
    {
        if (Find(key) is { } building) Give(building, "", "", before: Order(building), renamed: null);
    }

    /// <summary>
    /// Clear Nodes: the building's layouts lose their nodes.
    /// </summary>
    internal void ClearNodes(string key)
    {
        foreach (bool exterior in (ReadOnlySpan<bool>)[false, true])
        {
            if (Find(key) is not { } building || !DraftOf(building, exterior).Pieces.Any(p => IsNode(p.Target))) continue;

            Edit(building, exterior, draft => draft.Pieces.RemoveAll(p => IsNode(p.Target)));
        }
    }

    /// <summary>
    /// Whether a record is a node.
    /// </summary>
    bool IsNode(string record) => host.Scene.Database?.Find(record)?.GetBool("is node") == true;

    /// <summary>
    /// Gives a building layouts by name, among the edits and in the running world. <paramref name="before"/> is where its objects were
    /// (<see cref="Order"/>), <paramref name="renamed"/> the ids that changed since.
    /// </summary>
    void Give(LayoutBuilding building, string interior, string exterior, Dictionary<string, string> before, IReadOnlyDictionary<string, string>? renamed)
    {
        var objects = host.Scene.Objects!;
        var placement = building.Placement;
        editor.LevelEdits.Lay(new LaidLayouts(placement.Key, placement.Zone, placement.StateId!,
            building.State.GetString(ResidentRuins.InteriorKey), building.State.GetString(ResidentRuins.ExteriorKey), interior, exterior));
        objects.Levels.ApplyEdit(placement.StateZone ?? placement.Zone, LevelEdits.LayoutFile(placement.StateId!, interior, exterior), LevelEdits.ModName);

        DropUnused(building, interior, exterior);
        Publish();
        Redraw(building with { Interior = interior, Exterior = exterior }, before, renamed, editor.MakeTownBuilder(objects));
    }

    /// <summary>
    /// Forgets the building's working layouts that it no longer has.
    /// </summary>
    void DropUnused(LayoutBuilding building, string interior, string exterior)
    {
        if (EditedLayouts.IsWorking(building.Interior) && building.Interior != interior)
            Edits.DropWorking(LevelLayoutEdits.IdOf(building.Record.StringId, building.Interior, exterior: false));
        if (EditedLayouts.IsWorking(building.Exterior) && building.Exterior != exterior)
            Edits.DropWorking(LevelLayoutEdits.IdOf(building.Record.StringId, building.Exterior, exterior: true));
    }

    /// <summary>
    /// Shows the edited layouts to everything that reads the level data's.
    /// </summary>
    void Publish() => host.Scene.Objects!.Levels.LayoutEdits = Edits.All;

    /// <summary>
    /// Lays a building out again in the running world: the renderer, the navmesh, the lights and the town simulation, its containers keeping what
    /// they hold where their object is still there.
    /// </summary>
    void Redraw(LayoutBuilding building, Dictionary<string, string> before, IReadOnlyDictionary<string, string>? renamed, TownBuildingBuilder? builder)
    {
        var objects = host.Scene.Objects!;
        var placed = PlacedAs(building);
        host.ObjectSpace?.AddRuntime(placed);
        if (host.Nav is { } nav)
        {
            if (nav.Runtime.All().Any(p => p.Key == placed.Key)) nav.AddRuntimeBuilding(placed);
            nav.LevelChanged(placed.Position);
        }

        editor.Moves.Relocated(objects, placed, Kept(before, Order(building), renamed), builder);
    }

    /// <summary>
    /// A building's placement with its layouts' names, standing where a town override stood up a ruin.
    /// </summary>
    BuildingPlacement PlacedAs(LayoutBuilding building) => building.Placement with
    {
        InteriorLayout = building.Interior,
        ExteriorLayout = building.Exterior,
        DestroyedOverride = host.TownChanges.ShownRuins.ContainsKey(building.Placement.Key) ? false : null,
    };

    /// <summary>
    /// The fixture ids of a building's layout objects after its key (<c>/3</c>, <c>/exterior/0</c>), by side and instance id.
    /// </summary>
    Dictionary<string, string> Order(LayoutBuilding building)
    {
        var order = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var piece in Pieces(building))
            if (piece.Index >= 0) order[SideOf(piece.Exterior) + piece.Id] = piece.Exterior ? $"/exterior/{piece.Index}" : $"/{piece.Index}";

        return order;
    }

    /// <summary>
    /// The objects still there, by their fixture id before: what it is now. <paramref name="renamed"/> gives the ids that changed, by side and id.
    /// </summary>
    static Dictionary<string, string> Kept(Dictionary<string, string> before, Dictionary<string, string> now, IReadOnlyDictionary<string, string>? renamed)
    {
        var kept = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (id, fixture) in before)
            if (now.TryGetValue(renamed?.GetValueOrDefault(id) ?? id, out string? place)) kept[fixture] = place;

        return kept;
    }

    #endregion

    #region Objects

    /// <summary>
    /// What an object's key starts with, and what stands between its building's key, its side and its id.
    /// </summary>
    const string PiecePrefix = "layout|";

    /// <summary>
    /// Whether a key of the Transform window is a layout object's.
    /// </summary>
    internal static bool IsPiece(string key) => key.StartsWith(PiecePrefix, StringComparison.Ordinal);

    /// <summary>
    /// A side's letter in keys.
    /// </summary>
    static string SideOf(bool exterior) => exterior ? "e|" : "i|";

    /// <summary>
    /// An object's key.
    /// </summary>
    internal static string KeyOf(string building, bool exterior, string id) => $"{PiecePrefix}{building}|{SideOf(exterior)}{id}";

    /// <summary>
    /// The building, side and id of an object's key.
    /// </summary>
    internal static (string Building, bool Exterior, string Id) Parse(string key)
    {
        string[] parts = key.Split('|', 4);
        return (parts[1], parts[2] == "e", parts[3]);
    }

    /// <summary>
    /// The objects of a building's layouts, where they stand.
    /// </summary>
    internal List<PlacedPiece> Pieces(LayoutBuilding building)
    {
        var pieces = new List<PlacedPiece>();
        foreach (bool exterior in (ReadOnlySpan<bool>)[false, true])
        {
            if (LayoutOf(building, exterior) is not { } layout) continue;

            var layouts = host.Scene.Objects!.Layouts;
            int index = 0;
            foreach (var item in layouts.Items(layout, building.Placement)) pieces.Add(PlacedAt(building, item, exterior, index++));
            foreach (var item in layouts.ItemGroups(layout)) pieces.Add(PlacedAt(building, item, exterior, -1));
        }

        return pieces;
    }

    /// <summary>
    /// A layout's object where its building stands it.
    /// </summary>
    static PlacedPiece PlacedAt(LayoutBuilding building, LayoutItem item, bool exterior, int index)
    {
        var (at, rotation) = BuildingLayouts.Place(building.Position, building.Placement.Rotation, item);
        string key = KeyOf(building.Placement.Key, exterior, item.InstanceId);

        // A sign is made outside whatever its state says (docs/game/interior-editor.md).
        bool outside = item.Outside || item.Building.GetBool("is sign");

        return new(key, item.InstanceId, item.Building, at, rotation, item.Floor, outside, exterior, index);
    }

    /// <summary>
    /// The object of <paramref name="key"/>; null when it is gone.
    /// </summary>
    PlacedPiece? PieceOf(string key) => Find(Parse(key).Building) is { } building ? Pieces(building).FirstOrDefault(p => p.Key == key) : null;

    /// <summary>
    /// An object for the Transform window; null when it is gone.
    /// </summary>
    internal LevelTransform? Inspect(string key)
    {
        if (Find(Parse(key).Building) is not { } building || Pieces(building).FirstOrDefault(p => p.Key == key) is not { } piece) return null;

        var state = piece.Id.StartsWith('~') ? LevelObjectState.New : LevelObjectState.None;
        return new(piece.Record.Name, piece.Record.StringId, piece.Position, piece.Rotation, state, CanRevert: false)
        {
            ParentRotation = building.Placement.Rotation,
        };
    }

    #endregion

    #region Editing

    /// <summary>
    /// A building's layout of one side; null for none.
    /// </summary>
    GameRecord? LayoutOf(LayoutBuilding building, bool exterior) =>
        host.Scene.Objects!.Layouts.Find(building.Record, building.Name(exterior), exterior);

    /// <summary>
    /// A draft of a building's layout of one side.
    /// </summary>
    LayoutDraft DraftOf(LayoutBuilding building, bool exterior) => new(LayoutOf(building, exterior), host.Scene.Objects!.Layouts.Record);

    /// <summary>
    /// Changes one side's layout of a building: its working layout, made from the one it has on the first change, so no other building's changes.
    /// </summary>
    void Edit(LayoutBuilding building, bool exterior, Action<LayoutDraft> change)
    {
        var before = Order(building);
        var draft = DraftOf(building, exterior);
        change(draft);

        string name = EditedLayouts.WorkingName(building.Placement.Key, building.Name(exterior));
        Edits.PutWorking(name, building.Record.StringId, exterior, draft);
        Give(building, exterior ? building.Interior : name, exterior ? name : building.Exterior, before, renamed: null);
    }

    /// <summary>
    /// The floor an object of <paramref name="record"/> stands on at a place in a building and whether it is outside, as the building's rooms have
    /// it; <paramref name="floor"/> where they have none, inside while they are not loaded.
    /// </summary>
    (int Floor, bool Outside) FloorAt(string building, Vector3 at, GameRecord record, int floor = 0)
    {
        if (host.ObjectSpace?.InteriorFor(building, ruins: true) is not { KnowsCover: true } room) return (floor, false);

        var state = LevelEditorFixes.InRoom(room, at, record, new StateRepair(floor, 0));
        return (state.Floor, state.Flags != 0);
    }

    /// <summary>
    /// Stands an object elsewhere in its building, on the floor it is over there; false when it is gone.
    /// </summary>
    internal bool Move(string key, Vector3 position, Quaternion rotation)
    {
        var (owner, exterior, id) = Parse(key);
        if (PieceOf(key) is not { } shown || Find(owner) is not { } building) return false;

        var (floor, outside) = FloorAt(owner, position, shown.Record, shown.Floor);
        var (at, turn) = BuildingLayouts.Local(building.Position, building.Placement.Rotation, position, rotation);
        Edit(building, exterior, draft =>
        {
            if (draft.Pieces.FirstOrDefault(p => p.Id == id) is not { } piece) return;

            var moved = piece with { Position = at, Rotation = turn };
            bool sameFloor = (floor, outside) == (shown.Floor, shown.Outside);
            draft.Replace(sameFloor ? moved : moved.OnFloor(floor, outside, StateOf(piece)));
        });
        return true;
    }

    /// <summary>
    /// The state an object is made from; null for one without.
    /// </summary>
    GameRecord? StateOf(LayoutPiece piece)
    {
        if (piece.Own is { } own) return GameRecord.Local(own, "");

        var records = host.Scene.Objects!.Layouts;
        return piece.States
            .Select(records.Record)
            .LastOrDefault(s => s?.Type is FcsRecordType.GamestateBuilding or FcsRecordType.ItemPlacementGroup);
    }

    /// <summary>
    /// Takes an object out of its building's layout; false when it is gone.
    /// </summary>
    internal bool Delete(string key)
    {
        var (owner, exterior, id) = Parse(key);
        if (PieceOf(key) is null || Find(owner) is not { } building) return false;

        Edit(building, exterior, draft => draft.Pieces.RemoveAll(p => p.Id == id));
        return true;
    }

    /// <summary>
    /// Whether a BUILDING can stand in a building's layout: furniture, a sign or a node (the original refuses any other in interior edit mode).
    /// </summary>
    internal static bool Fits(GameRecord record) =>
        record.GetBool("is interior furniture") || record.GetBool("is exterior furniture") || record.GetBool("is sign") || record.GetBool("is node");

    /// <summary>
    /// Adds the confirmed ghosts to the layouts of the building of <paramref name="key"/>: a sign to the exterior one, all else to the interior one.
    /// </summary>
    internal void Add(string key, IReadOnlyList<QueuedGhost> ghosts)
    {
        if (host.Scene.Database is not { } db) return;

        var fitting = ghosts.Where(g => db.Find(g.Building.Id) is { } record && Fits(record)).ToList();
        if (fitting.Count < ghosts.Count) host.Player.Notice("Nope - You are in interior edit mode", true);

        foreach (var side in fitting.GroupBy(g => db.Find(g.Building.Id)!.GetBool("is sign")))
            Add(key, exterior: side.Key, [.. side.Select(g => (db.Find(g.Building.Id)!, g.Position, g.Rotation))]);
    }

    /// <summary>
    /// How far the pointer reaches a floor (engine choice).
    /// </summary>
    const float FloorReach = 6000;

    /// <summary>
    /// The building whose open interior the ray meets on the floor in view, by key, and where; null for none.
    /// </summary>
    internal (string Building, Vector3 At)? RoomUnder((Vector3 Origin, Vector3 Direction) ray) =>
        host.ObjectSpace?.FloorHit(ray.Origin, ray.Direction, host.Interiors.ViewedFloorValue, FloorReach) is { } hit
            ? (hit.Room.PlacementId, hit.Position)
            : null;

    /// <summary>
    /// The first item of ITEM_PLACEMENT_GROUP <paramref name="record"/> at the origin, its ghost; empty for a group without valid items, null for
    /// another record.
    /// </summary>
    internal IReadOnlyList<PlacedMesh>? ItemParts(string record)
    {
        if (host.Scene.Database is not { } db || db.Find(record) is not { Type: FcsRecordType.ItemPlacementGroup } group) return null;

        return
        [
            .. ItemPlacementGroup.From(db, group).Items.Entries
                .Select(e => db.Find(e.Id) is { } item ? WorldObjectLayout.Item(item, record, Vector3.Zero, Quaternion.Identity) : null)
                .OfType<PlacedMesh>()
                .Take(1),
        ];
    }

    /// <summary>
    /// Adds an item group to the interior layout of the building of <paramref name="key"/>, turned by <paramref name="yaw"/> or, for a <c>random
    /// yaw</c> group, at random; false when the building has none to edit.
    /// </summary>
    internal bool AddItems(string key, string record, Vector3 at, float yaw)
    {
        if (host.Scene.Database?.Find(record) is not { } group) return false;

        if (group.GetBool("random yaw")) yaw = Random.Shared.NextSingle() * MathF.Tau;
        return Add(key, exterior: false, [(group, at, Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw))]);
    }

    /// <summary>
    /// Adds objects to one side's layout; false when there is no such building.
    /// </summary>
    bool Add(string key, bool exterior, List<(GameRecord Record, Vector3 At, Quaternion Rotation)> added)
    {
        if (Find(key) is not { } building) return false;

        string owner = building.State.GetString("owner faction ID");
        Edit(building, exterior, draft =>
        {
            foreach (var (record, world, rotation) in added)
            {
                var (at, turn) = BuildingLayouts.Local(building.Position, building.Placement.Rotation, world, rotation);
                var (floor, outside) = FloorAt(key, world, record);
                draft.Add(record.StringId, at, turn, LayoutDraft.NewState(host.Scene.Database!, record, floor, outside, at, world.Y, owner));
            }
        });
        return true;
    }

    /// <summary>
    /// "Fix stuff" for the furniture of a building's layouts: each piece gets the floor it stands on and whether it is outside; how many had another.
    /// </summary>
    internal int FixStates(string key)
    {
        if (host.ObjectSpace?.InteriorFor(key, ruins: true) is not { KnowsCover: true }) return 0;

        int repaired = 0;
        foreach (bool exterior in (ReadOnlySpan<bool>)[false, true])
        {
            if (Find(key) is not { } building) return repaired;

            var wrong = Pieces(building).Where(p => p.Exterior == exterior && p.Index >= 0 && !p.Record.GetBool("is node") && IsMisplaced(key, p)).ToList();
            if (wrong.Count == 0) continue;

            Edit(building, exterior, draft =>
            {
                foreach (var p in wrong)
                {
                    var (floor, outside) = FloorAt(key, p.Position, p.Record, p.Floor);
                    if (draft.Pieces.FirstOrDefault(x => x.Id == p.Id) is { } piece) draft.Replace(piece.OnFloor(floor, outside, StateOf(piece)));
                }
            });
            repaired += wrong.Count;
        }

        return repaired;
    }

    /// <summary>
    /// Whether an object's state has another floor or side of the walls than it stands on.
    /// </summary>
    bool IsMisplaced(string building, PlacedPiece piece) => FloorAt(building, piece.Position, piece.Record, piece.Floor) != (piece.Floor, piece.Outside);

    #endregion

    #region Saving

    /// <summary>
    /// Saves a building's layout of one side under <paramref name="name"/> into the chosen mod, at once as the original does: the building has that
    /// layout then, and so does every other that names it. The message to show, null for none.
    /// </summary>
    internal string? Save(string key, string name, bool exterior)
    {
        if (Find(key) is not { } building || host.Scene.Database is not { } db) return null;

        var layouts = host.Scene.Objects!.Layouts;
        var target = new LayoutTarget(building.Record.StringId, name, exterior);
        var users = Users(target, except: key);
        var before = Order(building);

        var draft = DraftOf(building, exterior);
        var (buildings, nodes) = LayoutDuplicates.Drop(draft, db);
        var ids = Edits.Save(target, draft, layouts.Record, Layers, editor.Mod.Name);
        var refused = WriteFile(target.Id);

        var renamed = ids.ToDictionary(i => SideOf(exterior) + i.Key, i => SideOf(exterior) + i.Value, StringComparer.Ordinal);
        Give(building, exterior ? building.Interior : name, exterior ? name : building.Exterior, before, renamed);
        LayOutAgain(users);

        if (refused is not null) return refused;
        return buildings + nodes == 0
            ? null
            : Loc.Tr("Skipped {1} duplicated buildings and {2} duplicated nodes saving this layout", buildings, nodes);
    }

    /// <summary>
    /// Deletes a layout for every building: the one of <paramref name="key"/> keeps the furniture as a layout of its own. The message to show, null
    /// for none.
    /// </summary>
    internal string? Delete(string key, string name, bool exterior)
    {
        if (Find(key) is not { } building || host.Scene.Objects!.Layouts.Find(building.Record, name, exterior) is not { } layout) return null;

        if (building.Name(exterior) == name) Edit(building, exterior, _ => { });

        var target = new LayoutTarget(layout.GetString("associated building") is { Length: > 0 } owner ? owner : building.Record.StringId, name, exterior);
        var users = Users(target, except: key);
        Edits.Delete(layout.StringId);
        var refused = WriteFile(layout.StringId);
        Publish();
        LayOutAgain(users);
        return refused;
    }

    /// <summary>
    /// Writes a layout as it is now into the chosen mod's file; the refusal, null when it is written.
    /// </summary>
    string? WriteFile(string id)
    {
        string mod = editor.Mod.Name;
        var below = Layers.Below(LayerOf(mod));
        if (editor.Mod.SaveLayouts(earlier => Edits.FileWith(id, earlier, below)) is { } refused) return refused;

        _savedInto[id] = mod;
        Console.WriteLine($"level     saved layout {id} into {mod}");
        return null;
    }

    /// <summary>
    /// The buildings that have a layout, with where their objects are now.
    /// </summary>
    List<(string Key, Dictionary<string, string> Order)> Users(LayoutTarget target, string except)
    {
        var objects = host.Scene.Objects!;
        return
        [
            .. editor.LevelBuildingsByKey(objects).Values
                .Where(p => p.Key != except && SharesLayouts(objects, p.BuildingId, target.Building))
                .Select(p => Resolve(objects, p))
                .OfType<LayoutBuilding>()
                .Where(b => b.Name(target.Exterior) == target.Name)
                .Select(b => (b.Placement.Key, Order(b))),
        ];
    }

    /// <summary>
    /// Whether a BUILDING takes the layouts of another: its own, and those of the ones it shares interiors with.
    /// </summary>
    static bool SharesLayouts(WorldObjects objects, string building, string owner) =>
        building == owner
        || objects.Database.Find(building)?.GetReferences("shares interiors with").Any(r => r.TargetStringId == owner) == true;

    /// <summary>
    /// Lays the buildings out again whose layout was saved or deleted (engine choice: the original's follow when their zone loads again).
    /// </summary>
    void LayOutAgain(List<(string Key, Dictionary<string, string> Order)> users)
    {
        if (users.Count == 0) return;

        var builder = editor.MakeTownBuilder(host.Scene.Objects!);
        foreach (var (key, order) in users)
            if (Find(key) is { } building) Redraw(building, order, renamed: null, builder);
    }

    #endregion

    #region World change

    /// <summary>
    /// The file's name, in a game save's editor folder and in a saved mod.
    /// </summary>
    internal const string FileName = WorldLevelData.InteriorsFileName;

    /// <summary>
    /// The level buildings the editor's zone files give other layouts, with those their states name in the game's files.
    /// </summary>
    List<LaidLayouts> ReadLaid(WorldLevelData levels, IReadOnlyList<KeyValuePair<ZoneCoordinate, byte[]>> zones)
    {
        var laid = new List<LaidLayouts>();
        foreach (var (zone, bytes) in zones)
        {
            var names = LevelEdits.ReadLaid(bytes);
            if (names.Count == 0) continue;

            var buildings = levels.Buildings().Where(b => b.Zone == zone && b.StateId is not null)
                .GroupBy(b => b.StateId!, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            foreach (var (stateId, interior, exterior) in names)
            {
                if (!buildings.TryGetValue(stateId, out var b) || b.StateIn(levels) is not { } state) continue;

                var (interiorBefore, exteriorBefore) = FilesNames(b.Key, state);
                laid.Add(new LaidLayouts(b.Key, zone, stateId, interiorBefore, exteriorBefore, interior, exterior));
            }
        }

        return laid;
    }

    /// <summary>
    /// The layouts a building's state names without this world's edits.
    /// </summary>
    (string Interior, string Exterior) FilesNames(string key, GameRecord state) =>
        editor.LevelEdits.Laid.TryGetValue(key, out var laid)
            ? (laid.InteriorBefore, laid.ExteriorBefore)
            : (state.GetString(ResidentRuins.InteriorKey), state.GetString(ResidentRuins.ExteriorKey));

    /// <summary>
    /// The population data of the next world, its buildings laid out with the edits it starts with (the editor's zone files and its other files), so
    /// what stands in them comes from the save. The running world keeps its own data, whatever becomes of the load.
    /// </summary>
    internal PopulationData ForNextWorld(PopulationData data, IReadOnlyList<KeyValuePair<ZoneCoordinate, byte[]>> zones,
        IReadOnlyDictionary<string, byte[]>? files)
    {
        if (host.Scene.Objects is not { } objects || data.Layouts is not { } layouts) return data;

        var edits = Edits.ForSave(files?.GetValueOrDefault(FileName));
        var laid = ReadLaid(objects.Levels, zones);
        if (laid.Count + editor.LevelEdits.Laid.Count + edits.Records.Count + objects.Levels.LayoutEdits.Records.Count == 0) return data;

        var names = editor.LevelEdits.Laid.Values.ToDictionary(l => l.Key, l => (l.InteriorBefore, l.ExteriorBefore), StringComparer.Ordinal);
        foreach (var l in laid) names[l.Key] = (l.Interior, l.Exterior);

        var next = data.WithLayouts(layouts.With(edits));
        next.LayOut(next.Sites
            .SelectMany(s => s.Buildings)
            .Select(b => LaidOut(next, b, names))
            .OfType<TownBuilding>()
            .DistinctBy(b => b.Key)
            .ToDictionary(b => b.Key, StringComparer.Ordinal));
        return next;
    }

    /// <summary>
    /// A town's building with the layouts <paramref name="names"/> gives it, or laid out again when its own was saved or deleted since the game
    /// started; null when it stays as it is.
    /// </summary>
    TownBuilding? LaidOut(PopulationData data, TownBuilding b, Dictionary<string, (string Interior, string Exterior)> names)
    {
        var layouts = data.Layouts!;
        if (names.TryGetValue(b.Key, out var given)) return TownBuildings.LayAgain(data.Db, layouts, TownBuildings.Relay(data.Db, layouts, b, given.Interior, given.Exterior));
        if (b.Resolved?.Record is not { } record) return null;

        var saved = Edits.SavedLayouts;
        bool changed = saved.Contains(LayoutId(b, record, exterior: false)) || saved.Contains(LayoutId(b, record, exterior: true));
        return changed ? TownBuildings.LayAgain(data.Db, layouts, b) : null;
    }

    /// <summary>
    /// The string id of the layout a town's building has on one side.
    /// </summary>
    static string LayoutId(TownBuilding b, GameRecord record, bool exterior) => LevelLayoutEdits.IdOf(record.StringId, b.LayoutName(exterior), exterior);

    /// <summary>
    /// Another world came, its towns laid out already (<see cref="ForNextWorld"/>): the level data loses the old one's layouts and takes those of the
    /// zone files the new one starts with, and the drawn world, the navmesh and the lights follow.
    /// </summary>
    internal void FollowWorld(IReadOnlyList<KeyValuePair<ZoneCoordinate, byte[]>> zones, byte[]? working)
    {
        if (host.Scene.Objects is not { } objects) return;

        var old = editor.LevelEdits.Laid.Values.ToList();
        var laid = ReadLaid(objects.Levels, zones);
        if (old.Count + laid.Count == 0 && working is null && !Edits.HasWorking)
        {
            host.PopData?.Layouts?.UseSwaps(objects.Levels);
            return;
        }

        foreach (var l in old) objects.Levels.ApplyEdit(l.Zone, LevelEdits.LayoutFile(l.StateId, l.InteriorBefore, l.ExteriorBefore), LevelEdits.ModName);
        foreach (var l in laid) objects.Levels.ApplyEdit(l.Zone, LevelEdits.LayoutFile(l.StateId, l.Interior, l.Exterior), LevelEdits.ModName);

        Edits.FollowWorld(working);
        editor.LevelEdits.ReplaceLaid(laid);
        Publish();
        host.PopData?.Layouts?.UseSwaps(objects.Levels);

        var buildings = editor.LevelBuildingsByKey(objects);
        foreach (string key in old.Concat(laid).Select(l => l.Key).Distinct(StringComparer.Ordinal))
            if (buildings.TryGetValue(key, out var placement)) ShowAfterLoad(objects, placement);
    }

    /// <summary>
    /// A building whose layouts changed with the world, in the renderer, the navmesh and the lights.
    /// </summary>
    void ShowAfterLoad(WorldObjects objects, BuildingPlacement placement)
    {
        host.Nav?.LevelChanged(placement.Position);
        if (Resolve(objects, placement) is not { } building) return;

        var placed = PlacedAs(building);
        host.ObjectSpace?.AddRuntime(placed);
        host.ActiveEffects?.RemovePlacementEffects(placed.Key);
        editor.LightPlaced(objects, placed);
    }

    #endregion
}
