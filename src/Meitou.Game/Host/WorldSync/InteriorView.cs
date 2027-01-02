using System.Collections.ObjectModel;
using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation;

namespace Meitou.Game.Host.WorldSync;

/// <summary>
/// The interior view (docs/render-objects.md, "Closed interiors"): buildings with a player character inside show their interior and hide their upper
/// floors.
/// </summary>
sealed partial class InteriorView(GameHost host)
{
    /// <summary>
    /// The value behind <see cref="ViewedFloor"/> (0..3 for vanilla buildings; wider when an open or followed building reaches below 0 or above 3).
    /// </summary>
    internal int ViewedFloorValue;
    /// <summary>
    /// The lowest floor the view can show this frame: at most 0, the lowest bottom floor among the viewed, furnished, held-open and followed
    /// buildings.
    /// </summary>
    int _minFloor;
    /// <summary>
    /// The highest floor the view can show this frame: at least 3, the highest top floor among the viewed, furnished, held-open and followed
    /// buildings.
    /// </summary>
    int _maxFloor = 3;
    /// <summary>
    /// The buildings in the interior view this frame and the floor each shows (<see cref="FloorSurfaces.AllFloors"/> for one held open), by
    /// placement id; handed to the object renderer.
    /// </summary>
    internal readonly Dictionary<string, int> InteriorFloors = new(StringComparer.Ordinal);
    /// <summary>
    /// A read-only wrapper over <see cref="InteriorFloors"/> for code mods (<c>ModFrame.ShownFloors</c>), so mods cannot mutate the host's table.
    /// </summary>
    ReadOnlyDictionary<string, int>? _readOnlyInteriorFloors;
    /// <summary>
    /// A read-only view of <see cref="InteriorFloors"/>.
    /// </summary>
    internal IReadOnlyDictionary<string, int> ReadOnlyInteriorFloors => _readOnlyInteriorFloors ??= new(InteriorFloors);
    /// <summary>
    /// The buildings that hold a player character this frame, shown at the viewed floor.
    /// </summary>
    readonly List<InteriorVolume> _viewed = [];
    /// <summary>
    /// Buildings a player character was in lately and the game time (seconds) one was last inside: left, a building shows every floor for 10 s after,
    /// then closes (game: the interior's keep-open timer, 10 s of game time set each frame while occupied, FUN_1407f7230 / FUN_14054a790; left
    /// buildings get floor 4, all).
    /// </summary>
    readonly Dictionary<string, (InteriorVolume Room, double Occupied)> _keepOpen = new(StringComparer.Ordinal);
    /// <summary>
    /// The buildings left within the keep-open time, shown with every floor this frame (<see cref="HoldLeftOpen"/>).
    /// </summary>
    readonly List<InteriorVolume> _held = [];

    /// <summary>
    /// The buildings build mode opens this frame for an interior-furniture ghost (<see cref="OpenForFurniture"/>), shown at the viewed floor with no
    /// keep-open after.
    /// </summary>
    readonly List<InteriorVolume> _furnished = [];

    /// <summary>
    /// The ids of the buildings <see cref="OpenForFurniture"/> opens this frame (reused).
    /// </summary>
    readonly HashSet<string> _furnishIds = new(StringComparer.Ordinal);
    /// <summary>
    /// The keep-open entries that closed this frame, removed after the loop.
    /// </summary>
    readonly List<string> _expired = [];
    /// <summary>
    /// The characters not drawn: those above the shown floor of a building in the view (game: <c>FUN_1409fb540</c> hides objects above their
    /// building's floor), and those standing in a building still streaming in (<see cref="HideInArriving"/>). One inside a building seen from outside
    /// stays drawn in the game: that sweep shows every floor of a building not in the view (<c>FUN_14092bf70</c> gives 4), and closing an interior
    /// hides only its furniture, buildings and item slots, never a character; Meitou hides it when the building covers it
    /// (<see cref="Rendering.Objects.ClosedBuildings"/>, <see cref="HideClosedIn"/>).
    /// </summary>
    internal readonly HashSet<CharacterId> HiddenIndoors = [];
    /// <summary>
    /// Each character's last closed-building answer (<see cref="HideClosedIn"/>).
    /// </summary>
    readonly Dictionary<CharacterId, ClosedCover> _npcCover = [];
    /// <summary>
    /// The characters the mods' interior opener filters decided otherwise about this frame (<see cref="AskOpeners"/>): the viewer's own that do
    /// not open the building they stand in, and others that do. Empty without a filter.
    /// </summary>
    readonly HashSet<CharacterId> _overruled = [];
    /// <summary>
    /// The buildings holding one of the viewer's characters a filter refused this frame: the simulation still takes them as shown
    /// (<see cref="PublishShown"/>). Empty without a filter.
    /// </summary>
    readonly HashSet<string> _refused = new(StringComparer.Ordinal);
    /// <summary>
    /// The buildings the filters open this frame, one entry for each character that does (<see cref="AskOpeners"/>, reused).
    /// </summary>
    readonly List<InteriorVolume> _toOpen = [];
    /// <summary>
    /// The carriers the mods cut away from view (<see cref="Modding.ModFrame.HiddenCarriers"/>): what stands on their floors is treated as what
    /// stands above a building's shown floor.
    /// </summary>
    internal readonly CarrierCutaway Carriers = new();
    /// <summary>
    /// The buildings last handed to the simulation as shown (<see cref="WorldSession.ShownInteriors"/>), a new set each time the view changes.
    /// </summary>
    HashSet<string> _published = new(StringComparer.Ordinal);
    /// <summary>
    /// The followed character the viewed floor follows (game: PI+0x270): the viewed floor follows that character's floor changes only.
    /// </summary>
    CharacterId? _floorFollow;
    /// <summary>
    /// Sentinel for <see cref="_followedFloor"/> when no character is followed.
    /// </summary>
    const int NoFloor = int.MinValue;
    /// <summary>
    /// The floor <see cref="_floorFollow"/> was last seen on (game: PI+0x290); <see cref="NoFloor"/> without one.
    /// </summary>
    int _followedFloor = NoFloor;
    /// <summary>
    /// The floor shown per building for <see cref="CameraFloor"/> (0 for a building not in the view); made once.
    /// </summary>
    Func<string, int>? _cameraFloorOf;
    /// <summary>
    /// How far (units) outside the indoor hull a character still counts as inside (engine choice: the feet stand on the floor at the hull's bottom).
    /// </summary>
    internal const float InsideMargin = 2;
    /// <summary>
    /// How far a character or ground item moves before <see cref="InClosedBuilding(Rendering.Objects.IObjectSpace, Vector3, ref ClosedCover)"/> asks
    /// its building's cover again, world units.
    /// </summary>
    const float CoverMove = 0.5f;
    /// <summary>
    /// How far (units) above a building's floor collision a raised navmesh surface may sit to count as that floor's deck (Recast rounds spans up by
    /// up to a height cell; well under any storey step).
    /// </summary>
    const float DeckSurfaceMargin = 4;

    /// <summary>
    /// The active floor range <c>(Min, Max)</c> for this frame (0..3 for vanilla buildings; wider when an open or followed building reaches below
    /// 0 or above 3).
    /// </summary>
    internal (int Min, int Max) FloorBounds => (_minFloor, _maxFloor);

    /// <summary>
    /// The viewed floor (the game's global floor): 0 at the start, stepped by PageUp / PageDown (<see cref="StepFloor"/>), and set to the
    /// followed character's floor when the camera starts following it or that character changes floor. Clamped to <c>[_minFloor, _maxFloor]</c>
    /// (0..3 for vanilla buildings; wider when an open or followed building has basements or floors above 3).
    /// </summary>
    internal int ViewedFloor
    {
        get => ViewedFloorValue;
        set => ViewedFloorValue = Math.Clamp(value, _minFloor, _maxFloor);
    }

    /// <summary>
    /// Puts a building in the view at the current floor (the agent channel's <c>interior-view</c>).
    /// </summary>
    internal void AddViewed(InteriorVolume room)
    {
        if (InteriorFloors.TryAdd(room.PlacementId, ViewedFloorValue)) _viewed.Add(room);
    }

    /// <summary>
    /// Holds the viewed floor for the agent channel's <c>interior-view</c>, widening bounds to the viewed buildings first.
    /// </summary>
    internal void SetForcedFloor(int floor)
    {
        foreach (var room in _viewed) WidenFloorBounds(room, ref _minFloor, ref _maxFloor);

        ViewedFloor = floor;
    }

    /// <summary>
    /// The game's floor_up / floor_down (PageUp / PageDown): one floor up or down, clamped to the active floor bounds.
    /// </summary>
    internal void StepFloor(int step) => ViewedFloor = ViewedFloorValue + step;

    /// <summary>
    /// Every frame: each non-destroyed building that holds a player character (its indoor hull contains the character) is put in the interior view at
    /// the viewed floor; one left within the last 10 s of game time stays in it with every floor shown; every other building shows its outside. Game:
    /// the player interface's per-frame interior driver over the player's characters. Then the characters in those buildings above their shown floor
    /// are marked to be left out of the draw list (<see cref="CharacterAboveViewed"/>). With nothing looking (<paramref name="looked"/> false: a
    /// server with a hub that no agent, benchmark or screen reads, <c>HeadlessGameLoop.AnyoneLooks</c>) the view is still made and handed on, as
    /// the simulation, the code mods and the camera read it, but nothing is marked hidden (<see cref="ForgetHidden"/>).
    /// </summary>
    internal void UpdateInteriorView(bool looked = true)
    {
        if (host.ObjectSpace is not { } objects)
        {
            ClearSurfaceHide();
            return;
        }

        var characters = host.Session.CurrentSnapshot.Characters;
        OpenInteriors(objects, characters);
        PublishView(objects);
        if (looked) HideFromView(objects, characters);
        else ForgetHidden();
    }

    /// <summary>
    /// <see cref="UpdateInteriorView"/>'s buildings in the view and the floor each shows: those holding one of the viewer's characters, those build
    /// mode furnishes, the agent channel's, those held open after being left; then the floor bounds, the followed character's floor and the viewed
    /// floor shown.
    /// </summary>
    void OpenInteriors(Rendering.Objects.IObjectSpace objects, IReadOnlyList<CharacterSnapshot> characters)
    {
        // Before the view is cleared: a filter reading ModFrame.ShownFloors gets the last frame's, whole.
        bool filtered = AskOpeners(objects, characters);
        InteriorFloors.Clear();
        _viewed.Clear();
        _furnished.Clear();
        OpenOccupied(objects, characters, filtered);
        // A furniture preview would otherwise reveal the whole town even when only cursor or camera views were requested.
        var config = host.Config;
        bool selective = ViewedFloorValue == 0 && config.InteriorViewsEnabled && config.InteriorsBuildOnly
            && !config.BuildInteriors && (config.CameraInteriors || config.HoverInteriors);
        if (!selective) OpenForFurniture(objects);
        OpenGroundFloors(objects);
        OpenForEditor(objects);
        host.AgentInterior.ApplyForcedInteriorView(objects);
        HoldLeftOpen(objects);
        UpdateFloorBounds(objects);
        FollowFloor(objects);
        host.AgentInterior.ApplyForcedFloor();
        ShowViewedFloor();
    }

    /// <summary>
    /// While a mod filters the openers (<see cref="Ui.UiRegistration.AddInteriorOpenerFilter"/>), asks once about every character standing in a
    /// building: the buildings to open go in <see cref="_toOpen"/>, the characters answered otherwise than by default in <see cref="_overruled"/>
    /// and the buildings of the viewer's own among them in <see cref="_refused"/>. False without a filter. A carried character stands where its
    /// carrier does, as for the hiding (<see cref="HideClosedIn"/>, whose kept answers the lookup shares), so a body and its carrier agree.
    /// </summary>
    bool AskOpeners(Rendering.Objects.IObjectSpace objects, IReadOnlyList<CharacterSnapshot> characters)
    {
        _overruled.Clear();
        _refused.Clear();
        if (host.Player is not { HasModInteriorOpeners: true } player) return false;

        _toOpen.Clear();
        PruneCover(characters.Count);
        var followed = player.Follow;
        foreach (var c in characters)
        {
            var at = host.Characters.TrackedPosition(c);
            if (InteriorOf(objects, at, ref CoverOf(c.Id)) is not { } building) continue;

            bool own = IsOwnPlayer(c);
            bool opens = player.ModOpensInterior(new Ui.UiInteriorOpenerContext(c, building.PlacementId, own, followed == c.Id, own));
            if (opens) _toOpen.Add(building);
            if (opens == own) continue;

            _overruled.Add(c.Id);
            if (own) _refused.Add(building.PlacementId);
        }

        return true;
    }

    /// <summary>
    /// Puts in the view the buildings the filters open (<paramref name="filtered"/>: <see cref="AskOpeners"/> ran), else each one holding one of the
    /// viewer's characters.
    /// </summary>
    void OpenOccupied(Rendering.Objects.IObjectSpace objects, IReadOnlyList<CharacterSnapshot> characters, bool filtered)
    {
        if (filtered)
        {
            foreach (var building in _toOpen)
                if (InteriorFloors.TryAdd(building.PlacementId, 0)) _viewed.Add(building);
            return;
        }

        foreach (var c in characters)
            if (IsOwnPlayer(c) && objects.InteriorAt(host.Characters.DrawnPosition(c), InsideMargin) is { } building
                    && InteriorFloors.TryAdd(building.PlacementId, 0))
                _viewed.Add(building);
    }

    /// <summary>
    /// Hands the view on: the mods' hidden surface and carriers, the buildings shown to the simulation (<see cref="PublishShown"/>), the object
    /// space's view and the renderer's, and the camera's floor rays.
    /// </summary>
    void PublishView(Rendering.Objects.IObjectSpace objects)
    {
        ShowHiddenSurface(objects);
        Carriers.Update(host.Session.CurrentSnapshot);
        PublishShown();
        objects.InteriorView = InteriorFloors;
        objects.HiddenCarrierSites = Carriers.Sites;
        ShowOnRenderer();
        host.Session.Camera.Floors ??= CameraFloor;
        host.Session.Camera.BasementFloors ??= CameraBasementFloor;
        host.Session.Camera.Features ??= CameraFeature;
    }

    /// <summary>
    /// What the view leaves out of the draw and the picks: the characters above their building's shown floor or on a carrier cut away, those
    /// covered in a closed building, those in an arriving one, then the ground items (<see cref="GroundItemSync.UpdateGroundVisibility"/>).
    /// </summary>
    void HideFromView(Rendering.Objects.IObjectSpace objects, IReadOnlyList<CharacterSnapshot> characters)
    {
        HiddenIndoors.Clear();
        if (InteriorFloors.Count > 0 || Carriers.Hidden.Count > 0)
        {
            foreach (var c in characters)
                if (CharacterAboveViewed(c)) HiddenIndoors.Add(c.Id);
        }

        HideClosedIn(objects, characters);
        if (host.ActiveObjects is { } drawn) HideInArriving(drawn, characters);
        host.GroundItemSync.UpdateGroundVisibility();
        if (host.Player?.Markers?.Christmas is { } scene) scene.HideWrappedItems();
    }

    /// <summary>
    /// With nothing looking: no character or ground item is hidden (nothing reads them: they only feed the draw, the picks, the interface and the
    /// agent's reports), and the closed-building answers kept are dropped, so a frame that looks again asks afresh rather than from a stale place.
    /// </summary>
    void ForgetHidden()
    {
        HiddenIndoors.Clear();
        _npcCover.Clear();
        host.GroundItemSync.ForgetGroundVisibility();
    }

    /// <summary>
    /// What only the object renderer reads of the view: the carriers' moving parts cut away, the cut and rain switches and the hidden ground items.
    /// </summary>
    void ShowOnRenderer()
    {
        if (host.ActiveObjects is not { } objects) return;

        objects.Moving.CutAway(Carriers.Hidden);
        objects.CutIntoViewed = host.Config.FixPartsInBuildings;
        objects.CutRainOverViewed = host.Config.FixRainInBuildings;
        objects.KeepHeldGround = host.Config.FixRuinGround;
        objects.HiddenItems = host.GroundItemSync.HiddenGroundKeys;
    }

    /// <summary>
    /// Whether <paramref name="c"/> is one of the viewer's own characters (<see cref="PlayerInterface.IsViewers"/>; falls back to
    /// <see cref="CharacterSnapshot.IsPlayer"/> before the interface exists). In multiplayer another player's clan's characters are player characters
    /// too and do not open interiors for this client.
    /// </summary>
    bool IsOwnPlayer(CharacterSnapshot c) => host.Player?.IsViewers(c) ?? c.IsPlayer;

    /// <summary>
    /// Whether <paramref name="c"/> opens the interiors it enters this frame, so a closed or arriving building never hides it: the viewer's own
    /// characters, except as the mods' filters decided (<see cref="_overruled"/>).
    /// </summary>
    bool IsOpener(CharacterSnapshot c) => IsOwnPlayer(c) != _overruled.Contains(c.Id);

    /// <summary>
    /// The closed-building answer kept for character <paramref name="id"/> (<see cref="_npcCover"/>), empty at first.
    /// </summary>
    ref ClosedCover CoverOf(CharacterId id) =>
        ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(_npcCover, id, out _);

    /// <summary>
    /// Drops the kept answers once they are far more than the <paramref name="characters"/> there are.
    /// </summary>
    void PruneCover(int characters)
    {
        if (_npcCover.Count > characters * 2 + 64) _npcCover.Clear();
    }

    /// <summary>
    /// The <c>closedinteriors</c> switch: leaves out the characters that do not open interiors (<see cref="IsOpener"/>) covered inside a closed
    /// building (<see cref="InClosedBuilding(Rendering.Objects.IObjectSpace, Vector3, ref ClosedCover)"/>); they live on, unposed and undrawn.
    /// </summary>
    void HideClosedIn(Rendering.Objects.IObjectSpace objects, IReadOnlyList<CharacterSnapshot> characters)
    {
        if (!Rendering.Objects.ClosedBuildings.HideInside) return;

        PruneCover(characters.Count);

        // For a crowd in open country, checking the loaded zones once saves a room lookup for every character.
        if (characters.Count >= 256 && !objects.LoadedInteriors().Any()) return;

        foreach (var c in characters)
        {
            if (IsOpener(c)) continue;

            ref var cover = ref CoverOf(c.Id);
            var at = host.Characters.TrackedPosition(c);
            if (InClosedBuilding(objects, at, ref cover, character: true)) HiddenIndoors.Add(c.Id);
        }
    }

    /// <summary>
    /// Whether <paramref name="at"/> lies under the cover of a closed building (one not in <see cref="InteriorFloors"/> and not a construction site):
    /// <see cref="InteriorVolume.CoveredWhenReady"/>, so a building whose floor collision is still being built answers no rather than stall the
    /// frame. <paramref name="cover"/> keeps the answer while the point moves less than <see cref="CoverMove"/> in the same building.
    /// </summary>
    internal bool InClosedBuilding(Rendering.Objects.IObjectSpace objects, Vector3 at, ref ClosedCover cover) =>
        InClosedBuilding(objects, at, ref cover, character: false);

    /// <summary>
    /// The building holding <paramref name="at"/>, or null, through the lookup <paramref name="cover"/> keeps.
    /// </summary>
    static InteriorVolume? InteriorOf(Rendering.Objects.IObjectSpace objects, Vector3 at, ref ClosedCover cover) =>
        objects is Rendering.Objects.WorldObjectRenderer renderer
            ? renderer.InteriorAt(at, InsideMargin, ref cover.Interior)
            : objects.InteriorAt(at, InsideMargin);

    /// <summary>
    /// A character stays visible under the canopy of an open-sided warehouse. Ground items keep the normal closed-building rule.
    /// </summary>
    bool InClosedBuilding(Rendering.Objects.IObjectSpace objects, Vector3 at, ref ClosedCover cover, bool character)
    {
        var room = InteriorOf(objects, at, ref cover);
        if (room is null || (character && room.UnmaskedTerrain)) return false;
        if (InteriorFloors.ContainsKey(room.PlacementId)) return false;
        if (objects.Construction?.ContainsKey(room.PlacementId) == true) return false;

        if (ReferenceEquals(cover.Room, room) && Vector3.DistanceSquared(at, cover.At) <= CoverMove * CoverMove) return cover.Covered;

        bool covered = room.CoveredWhenReady(at);
        // Kept only once the collision is built: until then the answer is "not yet", asked again next frame.
        (cover.Room, cover.At, cover.Covered) = (room.CoverReady ? room : null, at, covered);
        return covered;
    }

    /// <summary>
    /// Leaves out the characters standing in a building still streaming in, those that open it (<see cref="IsOpener"/>) excepted: they appear with
    /// it, as its furniture does (docs/render-objects.md "Arriving buildings").
    /// </summary>
    void HideInArriving(Rendering.Objects.WorldObjectRenderer objects, IReadOnlyList<CharacterSnapshot> characters)
    {
        if (!objects.AnyArriving) return;
        foreach (var c in characters)
        {
            if (IsOpener(c) || objects.InteriorAt(host.Characters.TrackedPosition(c), InsideMargin) is not { } building) continue;
            if (objects.BuildingArriving(building.PlacementId)) HiddenIndoors.Add(c.Id);
        }
    }

    /// <summary>
    /// Clamps the viewed floor to this frame's bounds and has each viewed and furnished building show it (its bottom floor at the least).
    /// </summary>
    void ShowViewedFloor()
    {
        ViewedFloorValue = Math.Clamp(ViewedFloorValue, _minFloor, _maxFloor);
        foreach (var room in _viewed) InteriorFloors[room.PlacementId] = Math.Max(ViewedFloorValue, room.BottomFloor);
        foreach (var room in _furnished) InteriorFloors[room.PlacementId] = Math.Max(ViewedFloorValue, room.BottomFloor);
    }

    /// <summary>
    /// Computes <see cref="_minFloor"/> and <see cref="_maxFloor"/> from the viewed, furnished, held-open and followed buildings (at least 0..3).
    /// </summary>
    void UpdateFloorBounds(Rendering.Objects.IObjectSpace objects)
    {
        int min = 0;
        int max = 3;
        foreach (var room in _viewed) WidenFloorBounds(room, ref min, ref max);
        foreach (var room in _furnished) WidenFloorBounds(room, ref min, ref max);
        foreach (var room in _held) WidenFloorBounds(room, ref min, ref max);
        if (FollowedBuilding(objects) is { } followed) WidenFloorBounds(followed, ref min, ref max);

        _minFloor = min;
        _maxFloor = max;
    }

    /// <summary>
    /// Widens <paramref name="min"/> and <paramref name="max"/> to <paramref name="room"/>'s bottom and top floors.
    /// </summary>
    static void WidenFloorBounds(InteriorVolume room, ref int min, ref int max)
    {
        min = Math.Min(min, room.BottomFloor);
        max = Math.Max(max, room.TopFloor);
    }

    /// <summary>
    /// The building the camera's followed character is in, or null.
    /// </summary>
    InteriorVolume? FollowedBuilding(Rendering.Objects.IObjectSpace objects)
    {
        if (host.Player?.Follow is not { } id) return null;

        foreach (var c in host.Session.CurrentSnapshot.Characters)
            if (c.Id == id) return objects.InteriorAt(host.Characters.DrawnPosition(c), InsideMargin);

        return null;
    }

    /// <summary>
    /// When a viewed or furnished building covers (<paramref name="x"/>, <paramref name="z"/>) and either shows a basement floor (below 0) or its
    /// shown floor sits below the terrain (such as a sunken Ash Dome), returns that floor height so the strategy and free cameras can descend into it;
    /// null otherwise.
    /// </summary>
    float? CameraBasementFloor(float x, float z)
    {
        if (_viewed.Count == 0 && _furnished.Count == 0) return null;

        float terrain = host.Nav is { } nav ? MathF.Max(nav.Walkability.TerrainHeight(x, z), Data.World.WorldWater.Height) : float.NegativeInfinity;
        var viewed = BasementFloorIn(_viewed, x, z, terrain);
        var furnished = BasementFloorIn(_furnished, x, z, terrain);
        return viewed is null ? furnished : furnished is null ? viewed : MathF.Max(viewed.Value, furnished.Value);
    }

    /// <summary>
    /// The highest floor height (stairs included; the hull's bottom without one for a negative floor) at (<paramref name="x"/>, <paramref name="z"/>)
    /// of the buildings in <paramref name="rooms"/> that stand over the point and either show a basement floor or have their shown floor below
    /// <paramref name="terrain"/>, or null.
    /// </summary>
    float? BasementFloorIn(List<InteriorVolume> rooms, float x, float z, float terrain)
    {
        float? best = null;
        foreach (var room in rooms)
        {
            if (!InteriorFloors.TryGetValue(room.PlacementId, out int shown) || !room.ContainsGround(x, z)) continue;

            if (shown < 0)
            {
                float h = room.HighestFloorUpTo(x, z, shown, includeStairs: true) ?? room.YMin;
                if (best is null || h > best) best = h;
            }
            else if (room.YMin < terrain && room.HighestFloorUpTo(x, z, shown, includeStairs: true) is { } floor && floor < terrain)
            {
                if (best is null || floor > best) best = floor;
            }
        }

        return best;
    }

    /// <summary>
    /// While a ghost of interior furniture (or a node) is out in build mode, the buildings the player owns in the town nearest it are in the view at
    /// the viewed floor, so the piece can be placed inside one with nobody there, as the original's opener does (<c>FUN_1407f7230</c>: with the
    /// build-mode ghost's <c>is interior furniture</c> set, the nearest town to the cursor's ground point within its radius, <c>FUN_140928890</c>,
    /// and each of its buildings the player's faction owns; docs/render-objects.md "Closed interiors"). The towns are the level's (their radius, <see
    /// cref="Meitou.Simulation.Population.TownSite.Radius"/>) and the player's outposts; the player's buildings are its complete
    /// sites within the town's radius and the town houses it owns. They take no keep-open: the original's branch writes no timer. Per frame, only while such a ghost is out.
    /// </summary>
    void OpenForFurniture(Rendering.Objects.IObjectSpace objects)
    {
        if (host.Player?.Build is not { Active: true, Ghost: { } ghost } || !(ghost.Building.IsInteriorFurniture || ghost.Building.IsNode)) return;

        var snapshot = host.Session.CurrentSnapshot;
        if (NearestTown(snapshot, ghost.Position) is not var (centre, radius)) return;

        CollectOwnedIds(snapshot, centre, radius);
        if (_furnishIds.Count == 0) return;

        AddFurnishedInteriors(objects, centre, radius);
    }

    /// <summary>
    /// The last hover ray and its result, refreshed periodically as buildings stream in and out.
    /// </summary>
    (Vector3 Origin, Vector3 Direction, long Stamp, string? Room) _hover;

    /// <summary>
    /// Optional ground-floor views use the same transient list as furniture, without starting an occupancy timer.
    /// </summary>
    void OpenGroundFloors(Rendering.Objects.IObjectSpace objects)
    {
        if (!host.Config.InteriorViewsEnabled || ViewedFloorValue != 0 || host.Player is not { } player) return;
        if (host.Config.InteriorsBuildOnly && !player.Build.Active) return;
        if (player.Build.Active && host.Config.BuildInteriors)
        {
            CollectOwnedIds(host.Session.CurrentSnapshot, Vector3.Zero, float.PositiveInfinity);
            foreach (var id in _furnishIds)
                if (objects.InteriorFor(id) is { } owned && InteriorFloors.TryAdd(owned.PlacementId, 0)) _furnished.Add(owned);
        }

        if (player.TitleOpen || player.LevelEditorPanel.Layout.OpenBuilding is not null) return;
        if (host.Config.CameraInteriors && !host.Session.Camera.IsFree)
        {
            // The orbit pivot follows surfaces. Its height can be above the roof or below a raised ground floor.
            var pivot = host.Session.Camera.Strategy.PivotXz;
            if (objects.InteriorUnder(pivot.X, pivot.Y) is { } focus && objects.InteriorFor(focus.PlacementId) is not null
                && InteriorFloors.TryAdd(focus.PlacementId, 0)) _furnished.Add(focus);
        }

        if (!host.Config.HoverInteriors || player.SettingsOpen || player.ModalOpen || player.Dragging
            || player.ContextMenuWindow.ContextMenuOpen || player.UiCapturesPointer || player.UiVisible && player.PointerPanel.PointerOverUi
            || player.Ray(player.Mouse) is not { } ray) return;

        // Pick the floor independently of visible roofs, furniture and characters to avoid alternating open and closed hits.
        if (_hover.Origin != ray.Origin || _hover.Direction != ray.Direction
            || System.Diagnostics.Stopwatch.GetElapsedTime(_hover.Stamp).TotalMilliseconds > 100)
        {
            var (reach, _) = player.Picking.PickReach(ray.Origin, ray.Direction);
            var hit = objects.FloorHit(ray.Origin, ray.Direction, 0, reach);
            _hover = (ray.Origin, ray.Direction, System.Diagnostics.Stopwatch.GetTimestamp(), hit is { Floor: 0 } h ? h.Room.PlacementId : null);
        }

        if (_hover.Room is { } key && objects.InteriorFor(key) is { } room && InteriorFloors.TryAdd(room.PlacementId, 0)) _furnished.Add(room);
    }

    /// <summary>
    /// The level editor's interior edit mode opens the building it edits (docs/game/interior-editor.md).
    /// </summary>
    void OpenForEditor(Rendering.Objects.IObjectSpace objects)
    {
        if (host.Player?.LevelEditorPanel.Layout.OpenBuilding is not { } key || objects.InteriorFor(key) is not { } room) return;
        if (InteriorFloors.TryAdd(room.PlacementId, ViewedFloorValue)) _furnished.Add(room);
    }

    /// <summary>
    /// The centre and radius of the town or player outpost nearest <paramref name="at"/> on the ground plane that has it within its radius, or null.
    /// </summary>
    (Vector3 Centre, float Radius)? NearestTown(WorldSnapshot snapshot, Vector3 at)
    {
        (Vector3, float)? best = null;
        float nearest = float.MaxValue;
        foreach (var o in snapshot.Outposts) ConsiderTown(o.Position, o.Radius, at, ref best, ref nearest);
        if (host.PopData is not { } data) return best;

        foreach (var site in data.Sites) ConsiderTown(site.Position, site.Radius, at, ref best, ref nearest);
        return best;
    }

    /// <summary>
    /// Takes the town at <paramref name="position"/> as <paramref name="best"/> when <paramref name="at"/> is within its radius and nearer than any
    /// so far.
    /// </summary>
    static void ConsiderTown(Vector3 position, float radius, Vector3 at, ref (Vector3, float)? best, ref float nearest)
    {
        float d = FlatLengthSquared(position - at);
        if (radius <= 0 || d > radius * radius || d >= nearest) return;

        best = (position, radius);
        nearest = d;
    }

    /// <summary>
    /// Fills <see cref="_furnishIds"/> with the player's complete top-level sites within the town and the town houses it owns.
    /// </summary>
    void CollectOwnedIds(WorldSnapshot snapshot, Vector3 centre, float radius)
    {
        int faction = host.Session.CurrentSnapshot.Viewer.Faction;
        _furnishIds.Clear();
        foreach (var b in snapshot.Buildings)
        {
            bool own = b.Owner == faction && b.Complete && !b.Destroyed && b.Parent is null;
            if (own && FlatLengthSquared(b.Position - centre) <= radius * radius) _furnishIds.Add(b.Id);
        }

        _furnishIds.UnionWith(snapshot.OwnedTownBuildings);
    }

    /// <summary>
    /// Opens at the viewed floor each loaded interior in <see cref="_furnishIds"/> whose first footprint corner lies within the town.
    /// </summary>
    void AddFurnishedInteriors(Rendering.Objects.IObjectSpace objects, Vector3 centre, float radius)
    {
        foreach (var room in objects.LoadedInteriors())
        {
            if (!_furnishIds.Contains(room.PlacementId) || room.Footprint is not [var corner, ..]) continue;
            if (FlatLengthSquared(new Vector3(corner.X, 0, corner.Y) - centre) > radius * radius) continue;
            if (InteriorFloors.TryAdd(room.PlacementId, ViewedFloorValue)) _furnished.Add(room);
        }
    }

    /// <summary>
    /// The squared length of <paramref name="v"/> on the ground plane (x, z).
    /// </summary>
    static float FlatLengthSquared(Vector3 v) => v.X * v.X + v.Z * v.Z;

    /// <summary>
    /// Whether a place is above the shown floor of a building in the interior view, or on the floor of a carrier cut away from view
    /// (<see cref="Carriers"/>), so what stands there is not drawn (as a character there).
    /// </summary>
    internal bool AboveViewedFloor(System.Numerics.Vector3 at) => FloorAboveViewed(at, null);

    /// <summary>
    /// Whether a character is above the shown floor of a building in the view: one held in a bed or cage that stores its floor is on that floor
    /// and hidden with it (the original gives it that building's floor, docs/formats/collision.md "Floor number"; a sleeper's body can lie past
    /// the edge of its bed's floor, over a lower one, #2305), any other by the floor under it (<see cref="AboveViewedFloor"/>).
    /// </summary>
    bool CharacterAboveViewed(CharacterSnapshot c)
    {
        var at = host.Characters.TrackedPosition(c);
        if (c.HeldFloor is not { } held) return AboveViewedFloor(at);

        return HeldAboveViewed(held) || Carriers.Hides(at);
    }

    /// <summary>
    /// Whether a bed's or cage's stored floor is above the floor its building shows, as the renderer hides the object itself (a layout object by
    /// its layout floor, a player's piece by its site's, <c>WorldObjectRenderer.AboveParentFloor</c>); false while that building is not in the view
    /// or shows every floor.
    /// </summary>
    bool HeldAboveViewed(Simulation.Locks.FixtureFloor held)
    {
        foreach (var (key, shown) in InteriorFloors)
            if (Rendering.Objects.InteriorIndex.IsKeyOf(key, held.Building)) return shown < FloorSurfaces.AllFloors && held.Floor > shown;
        return false;
    }

    /// <summary>
    /// <see cref="AboveViewedFloor"/> for an object on <paramref name="floor"/> when it is known (a player building placed in another stores it, as
    /// the game tests it), else on the floor of where it stands.
    /// </summary>
    internal bool FloorAboveViewed(System.Numerics.Vector3 at, int? floor) =>
        ViewedAt(at) is { } inView
        && InteriorFloors[inView.PlacementId] is var shown
        && shown < inView.TopFloor
        && (floor ?? inView.FloorAt(at)) > shown
        || Carriers.Hides(at);

    /// <summary>
    /// Whether a layout object on <paramref name="floor"/> of <paramref name="building"/> (its placement id) is not drawn, as the object renderer
    /// decides: above the floor the building shows in the interior view, or, while the building shows its outside, not an <paramref name="outside"/>
    /// one.
    /// </summary>
    internal bool FloorHidden(string building, int floor, bool outside) =>
        InteriorFloors.TryGetValue(building, out int shown) ? shown < FloorSurfaces.AllFloors && floor > shown : !outside;

    /// <summary>
    /// Whether the floor at <paramref name="at"/> in <paramref name="room"/> is above the floor it shows (a held-open building: above the viewed
    /// floor), so the feature ray passes it; false for a building not in the view.
    /// </summary>
    bool FloorHiddenAt(InteriorVolume room, System.Numerics.Vector3 at)
    {
        if (!InteriorFloors.TryGetValue(room.PlacementId, out int shown)) return false;
        if (shown >= FloorSurfaces.AllFloors) return room.FloorAt(at) > ViewedFloorValue;

        return room.SurfaceUnder(at) is { } hit && hit.Floor > shown;
    }

    /// <summary>
    /// The viewed or held-open building <paramref name="at"/> is in, the smaller where one stands within another
    /// (<see cref="InteriorVolume.Within"/>).
    /// </summary>
    internal InteriorVolume? ViewedAt(System.Numerics.Vector3 at)
    {
        InteriorVolume? best = null;
        InnermostAt(_viewed, at, ref best);
        InnermostAt(_furnished, at, ref best);
        InnermostAt(_held, at, ref best);
        return best;
    }

    /// <summary>
    /// <see cref="ViewedAt"/>'s step over one list: a building of <paramref name="list"/> that holds <paramref name="at"/> and stands within
    /// <paramref name="best"/> becomes it (a loop: a lambda here made a closure and a delegate per character per frame).
    /// </summary>
    static void InnermostAt(List<InteriorVolume> list, System.Numerics.Vector3 at, ref InteriorVolume? best)
    {
        foreach (var b in list)
            if (b.Within(best) && b.Contains(at, InsideMargin)) best = b;
    }

    /// <summary>
    /// Whether <paramref name="at"/> is inside a loaded building this client shows from outside (not in <see cref="InteriorFloors"/>): what stands
    /// there is drawn, under the roof.
    /// </summary>
    internal bool InClosedHull(System.Numerics.Vector3 at) => InteriorAt(at) is { } building && !InteriorFloors.ContainsKey(building.PlacementId);

    /// <summary>
    /// The viewed or held-open building a loose item at <paramref name="at"/> lies in or on: the one whose hull holds it (<see cref="ViewedAt"/>), else
    /// the one whose floor collision the downward ray from the item meets highest, so an item on a table on an open deck above the hull is on that
    /// building's floor (game: the sweep <c>FUN_1409fb540</c> takes the item's building handle and its floor from that ray, <c>FUN_1409b6dd0</c>,
    /// never a hull).
    /// </summary>
    internal InteriorVolume? ViewedUnder(System.Numerics.Vector3 at)
    {
        if (ViewedAt(at) is { } inside) return inside;

        InteriorVolume? best = null;
        float bestY = float.NegativeInfinity;
        HighestUnder(_viewed, at, ref best, ref bestY);
        HighestUnder(_furnished, at, ref best, ref bestY);
        HighestUnder(_held, at, ref best, ref bestY);
        return best;
    }

    /// <summary>
    /// <see cref="ViewedUnder"/>'s step over one list: a building of <paramref name="list"/> whose floor collision under <paramref name="at"/> is
    /// higher than <paramref name="bestY"/> becomes <paramref name="best"/>.
    /// </summary>
    static void HighestUnder(List<InteriorVolume> list, System.Numerics.Vector3 at, ref InteriorVolume? best, ref float bestY)
    {
        foreach (var b in list)
        {
            if (b.SurfaceUnder(at) is not { } hit || hit.Y <= bestY) continue;
            best = b;
            bestY = hit.Y;
        }
    }

    /// <summary>
    /// The keep-open time: the occupied buildings' last occupied time is now; a building left within 10 s of game time of it is put in the interior
    /// view with every floor shown (<see cref="_held"/>), and one past it (the timer runs only while the building is complete, a construction site
    /// stays open: <c>FUN_14054a790</c> reads the owner's is-complete byte, <b>Verified</b>), or no longer loaded (unloaded, removed, destroyed),
    /// closes. Game time is the simulation's (it stops while paused and runs faster at higher speeds); a time ahead of now (a loaded save's clock
    /// went back) closes at once.
    /// </summary>
    void HoldLeftOpen(Rendering.Objects.IObjectSpace objects)
    {
        _held.Clear();
        _expired.Clear();
        double now = host.Session.CommandTick * host.Session.Simulation.TickSeconds;
        foreach (var b in _viewed) _keepOpen[b.PlacementId] = (b, now);
        foreach (var (id, open) in _keepOpen)
        {
            if (InteriorFloors.ContainsKey(id)) continue;   // occupied: in the view already
            if (now - open.Occupied > World.InteriorKeepOpenSeconds && objects.Construction?.ContainsKey(id) != true || open.Occupied > now
                    || objects.LoadedInterior(open.Room) is not { } room)
                _expired.Add(id);
            else
            {
                InteriorFloors.Add(id, FloorSurfaces.AllFloors);
                _held.Add(room);
            }
        }
        foreach (var id in _expired) _keepOpen.Remove(id);
    }

    /// <summary>
    /// Hands the buildings in the view this frame to the simulation (<see cref="WorldSession.ShownInteriors"/>) when they changed: a new set, as the
    /// ticks may run beside the frame. One holding a character of the viewer's own that a mod keeps from opening it (<see cref="_refused"/>) counts
    /// as shown there, so what is said inside it, and the reactions such lines carry, stay as without the mod.
    /// </summary>
    void PublishShown()
    {
        int refused = 0;
        bool same = true;
        foreach (string id in _refused)
        {
            same &= _published.Contains(id);
            if (!InteriorFloors.ContainsKey(id)) refused++;
        }
        if (same && _published.Count == InteriorFloors.Count + refused && InteriorFloors.Keys.All(_published.Contains)
                && host.Session.ShownInteriors == _published)
            return;

        _published = new HashSet<string>(InteriorFloors.Keys, StringComparer.Ordinal);
        _published.UnionWith(_refused);
        host.Session.ShownInteriors = _published;
    }

    /// <summary>
    /// Focusing a character (<see cref="PlayerInterface.CentreOn"/>) sets the viewed floor to the character's floor, one the camera follows already
    /// too. While the camera follows a character, a change of that floor later sets it as well; a PageUp / PageDown in between stays until then
    /// (game: FUN_1407f5400 and the per-frame FUN_140801630).
    /// </summary>
    void FollowFloor(Rendering.Objects.IObjectSpace objects)
    {
        if (host.Player is { FloorFocus: { } focused } player)
        {
            player.FloorFocus = null;
            if (host.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == focused) is { } shown) ViewedFloor = FloorOf(objects, shown);
        }

        var follow = host.Player?.Follow;
        if (follow is not { } id || host.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == id) is not { } c)
        {
            (_floorFollow, _followedFloor) = (null, NoFloor);
            return;
        }
        int floor = FloorOf(objects, c);
        if (_floorFollow != id || floor != _followedFloor) ViewedFloor = floor;
        (_floorFollow, _followedFloor) = (id, floor);
    }

    /// <summary>
    /// The floor a character is on: 0 outside a building; in a bed or cage that stores its floor, that one (as <see cref="CharacterAboveViewed"/>).
    /// </summary>
    int FloorOf(Rendering.Objects.IObjectSpace objects, CharacterSnapshot c)
    {
        if (c.HeldFloor is { } held) return held.Floor;

        var at = host.Characters.DrawnPosition(c);
        return objects.InteriorAt(at, InsideMargin) is { } building ? building.FloorAt(at) : 0;
    }

    /// <summary>
    /// The highest building floor at (x, z) that the strategy camera's pivot rides on, or null (docs/formats/camera.md "Height"): every building's
    /// ground floor, and a building in the interior view's floors up to the viewed one (never <see cref="FloorSurfaces.AllFloors"/> for a held-open
    /// building, which would snap the camera to the roof when leaving), so a followed character's floor stays the view's centre when panning lets go
    /// of it.
    /// </summary>
    float? CameraFloor(float x, float z) => host.ObjectSpace?.FloorHeightAt(x, z, _cameraFloorOf ??= CameraFloorOf);

    /// <summary>
    /// The floor <see cref="CameraFloor"/> rides on in a building (its placement id): its shown floor, the viewed one (0 at the least) for one held
    /// open, 0 for one not in the view.
    /// </summary>
    int CameraFloorOf(string key)
    {
        if (!InteriorFloors.TryGetValue(key, out int shown)) return 0;

        return shown < FloorSurfaces.AllFloors ? shown : Math.Max(0, ViewedFloorValue);
    }

    /// <summary>
    /// The highest map feature surface at (x, z) at or under a height, or null: the camera's group-14 ray (docs/formats/camera.md "Height").
    /// </summary>
    float? CameraFeature(float x, float z, float top) => host.ObjectSpace?.FeatureHeightBelow(x, z, top);

    /// <summary>
    /// Whether <paramref name="at"/> lies on a hidden floor of a viewed or furnished building: an open deck or walkable roof whose trigger stops
    /// below it so standing there counts as outdoors. Held-open buildings draw every floor, so their decks stay clickable.
    /// </summary>
    bool HiddenOpenedSurface(System.Numerics.Vector3 at) =>
        HiddenOpenedSurface(_viewed, at) || HiddenOpenedSurface(_furnished, at);

    /// <summary>
    /// <see cref="HiddenOpenedSurface(System.Numerics.Vector3)"/> over one opened-building list.
    /// </summary>
    bool HiddenOpenedSurface(List<InteriorVolume> list, System.Numerics.Vector3 at)
    {
        foreach (var room in list)
        {
            if (!InteriorFloors.TryGetValue(room.PlacementId, out int shown) || shown >= room.TopFloor) continue;
            if (room.SurfaceUnder(at) is { } hit && at.Y - hit.Y <= DeckSurfaceMargin && hit.Floor > shown) return true;
        }
        return false;
    }

    /// <summary>
    /// Where a click ray first comes down onto a walkable navmesh surface clear of the terrain (a wall top, a ramp, a deck) within <paramref
    /// name="distance"/>; the terrain and room picks do not see those, so a click there went to the blocked ground under it. A surface inside a
    /// building's rooms and under its ceiling is left to the room pick (it honours the viewed floor); an open deck or roof walk, whether inside or
    /// above its building's trigger hull, is picked here unless its building is opened and that floor hidden, or it is the floor of a carrier cut
    /// away from view. Null when there is none.
    /// </summary>
    internal System.Numerics.Vector3? SurfaceMoveHit(System.Numerics.Vector3 origin, System.Numerics.Vector3 direction, float distance)
    {
        if (host.Nav is null) return null;
        var heights = new List<float>();
        float previousY = origin.Y;
        // Engine choices: 2-unit steps (a cell), at most 6000 units along the ray, and a surface counts when it stands more than a step (MaxClimb 5)
        // above the terrain.
        for (float t = 2; t <= Math.Min(distance, 6000); t += 2)
        {
            var p = origin + direction * t;
            heights.Clear();
            host.Nav.Walkability.World.HeightsAt(p.X, p.Z, heights);
            foreach (float h in heights)
            {
                if (h > previousY + 0.5f || h < p.Y - 0.5f || h - host.Nav.Walkability.TerrainHeight(p.X, p.Z) <= 5) continue;
                var at = new System.Numerics.Vector3(p.X, h, p.Z);
                // Inside the rooms only under a ceiling: an open deck or roof walk is picked here, unless its building is opened with that floor
                // hidden above the viewed one (including a deck whose trigger stops under it so standing on it counts as outdoors).
                if (SurfaceHiddenAround is { } hidden && !hidden.SurfaceCull(at, 0)) continue;
                if (Carriers.Hides(at)) continue;   // the floor of a carrier cut away from view
                if (host.ObjectSpace?.InteriorAt(at, InsideMargin) is { } room && (room.Covered(at) || FloorHiddenAt(room, at))) continue;
                if (!HiddenOpenedSurface(at)) return at;
            }
            previousY = p.Y;
        }
        return null;
    }

    /// <summary>
    /// The height of the highest walkable navmesh surface at <paramref name="p"/>'s (x, z) that is at most half a unit over it: what stands at the
    /// foot of a face a click met there. Null when the mesh has none there.
    /// </summary>
    internal float? SurfaceBelow(System.Numerics.Vector3 p)
    {
        if (host.Nav is null) return null;

        var heights = new List<float>();
        host.Nav.Walkability.World.HeightsAt(p.X, p.Z, heights);
        float? best = null;
        foreach (float h in heights)
        {
            if (h <= p.Y + 0.5f && (best is null || h > best)) best = h;
        }

        return best;
    }
}