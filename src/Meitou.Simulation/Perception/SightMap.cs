using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.World;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Perception;

/// <summary>
/// The indoor volume and the lights of a town's building, from the level data (the host's; null on <see cref="PopulationData"/>: everyone stays
/// outdoors and unlit).
/// </summary>
public interface ISightSource
{
    /// <summary>
    /// The building's indoor volume (<see cref="InteriorVolume.For"/>), or null when it has none.
    /// </summary>
    InteriorVolume? Room(TownBuilding building);
    /// <summary>
    /// The building's lights, its interior and exterior layouts' included (<see cref="WorldLights.ForBuilding"/>).
    /// </summary>
    IReadOnlyList<WorldLight> Lights(TownBuilding building);
    /// <summary>
    /// Works out <see cref="Room"/> and <see cref="Lights"/> of a building about to be added, which its adding then finds made. Called on the build
    /// thread; does nothing by default.
    /// </summary>
    void Prepare(TownBuilding building) { }
    /// <summary>
    /// A completed player building's lights (placed as the renderer lights them; none by default).
    /// </summary>
    IReadOnlyList<WorldLight> SiteLights(Construction.BuildSite site) => [];
    /// <summary>
    /// A completed player building's indoor volume (<see cref="InteriorVolume.For"/> at its placement), or null when it has none (and by default).
    /// </summary>
    InteriorVolume? SiteRoom(Construction.BuildSite site) => null;
    /// <summary>
    /// BUILDING <paramref name="record"/>'s <c>enforce ceiling</c>, as <see cref="EnforcesCeiling(TownBuilding)"/> (false by default).
    /// </summary>
    bool EnforcesCeiling(string record) => false;
    /// <summary>
    /// BUILDING <paramref name="record"/>'s <c>cavernous</c>: too large inside for the weapons' indoors modifier (false by default).
    /// </summary>
    bool IsCavernous(string record) => false;
    /// <summary>
    /// BUILDING <c>ceiling placement</c>: the building hangs from a ceiling (false by default).
    /// </summary>
    bool HangsFromCeiling(string record) => false;
    /// <summary>
    /// BUILDING <paramref name="record"/>'s functionality is BF_LIGHT (<see cref="WorldLights.LightFunction"/>): its outdoor lights have power only
    /// while it is not daytime (false by default).
    /// </summary>
    bool IsLightBuilding(string record) => false;
    /// <summary>
    /// BUILDING <c>enforce ceiling</c> (7 true): nobody on an upper floor of it is on top (<c>Character::threadedUpdatePeriodic</c>,
    /// <b>Verified</b>).
    /// </summary>
    bool EnforcesCeiling(TownBuilding building) => false;
    /// <summary>
    /// Where a ground ray cast straight down over <paramref name="at"/> (X, Z) from height <paramref name="from"/> meets the building's group-9
    /// surfaces first, as it stands or as a ruin (<see cref="BuildingShape.GroundTriangles"/>); null when none lies under it (and by default).
    /// </summary>
    GroundHit? TopAt(TownBuilding building, bool destroyed, System.Numerics.Vector2 at, float from = float.PositiveInfinity) => null;
    /// <summary>
    /// The signature before <c>from</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    GroundHit? TopAt(TownBuilding building, bool destroyed, System.Numerics.Vector2 at) =>
        TopAt(building, destroyed, at, float.PositiveInfinity);
    /// <summary>
    /// As <see cref="TopAt(TownBuilding, bool, System.Numerics.Vector2, float)"/> for any placed BUILDING <paramref name="record"/> (a player's site,
    /// a camp piece), cached by <paramref name="id"/>; null by default.
    /// </summary>
    GroundHit? TopAt(string record, string id, System.Numerics.Vector3 position, System.Numerics.Quaternion rotation, bool destroyed,
        System.Numerics.Vector2 at, float from = float.PositiveInfinity) => null;
    /// <summary>
    /// The signature before <c>from</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    GroundHit? TopAt(string record, string id, System.Numerics.Vector3 position, System.Numerics.Quaternion rotation, bool destroyed,
        System.Numerics.Vector2 at) =>
        TopAt(record, id, position, rotation, destroyed, at, float.PositiveInfinity);
    /// <summary>
    /// Where the weather's shelter ray cast straight down over <paramref name="at"/> (X, Z) meets a placed BUILDING <paramref name="record"/> first
    /// (<see cref="BuildingShape.RoofTriangles"/>), cached by <paramref name="id"/>; null when nothing of it lies there (and by default).
    /// </summary>
    GroundHit? RoofAt(string record, string id, System.Numerics.Vector3 position, System.Numerics.Quaternion rotation, bool destroyed,
        System.Numerics.Vector2 at) => null;
    /// <summary>
    /// The X/Z box outside which <see cref="TopAt(TownBuilding, bool, System.Numerics.Vector2, float)"/> meets nothing of the building; null when it is
    /// not known (and by default).
    /// </summary>
    (System.Numerics.Vector2 Min, System.Numerics.Vector2 Max)? TopBox(TownBuilding building, bool destroyed) => null;
    /// <summary>
    /// As <see cref="TopBox(TownBuilding, bool)"/> for any placed BUILDING <paramref name="record"/>; null by default.
    /// </summary>
    (System.Numerics.Vector2 Min, System.Numerics.Vector2 Max)? TopBox(string record, string id, System.Numerics.Vector3 position,
        System.Numerics.Quaternion rotation, bool destroyed) => null;
    /// <summary>
    /// The radius of the building's bounding box, as it stands or as a ruin (<see cref="BuildingShape.BoundsRadius"/>); 0 by default.
    /// </summary>
    float BoundsRadius(TownBuilding building, bool destroyed) => 0;

    /// <summary>
    /// The box round BUILDING <paramref name="building"/>'s drawn parts in its own space (<see cref="BuildingShape.OwnBox"/>); null when no part's
    /// bounds can be read (and by default).
    /// </summary>
    (Vector3 Min, Vector3 Max)? OwnBox(Meitou.Data.GameRecord building) => null;
}

/// <summary>
/// Where each character is for sight and how lit it is (docs/game/perception.md "Sight"): the original keeps both on the character (its location
/// handle and light level <c>+0xd8</c>); here they are worked out in the schedule phase of every tick from the last tick's positions and read by
/// every sight test (<see cref="Sees"/>). Derived, not state.
/// <list type="bullet">
/// <item><b>Place</b>: the building whose indoor volume holds the character (a carried one takes its carrier's, a caged or bedded one its fixture's
/// building), else outdoors. Standing in a building with nothing over it (a roof, a roofless part: the original's overhead query <c>0x8079e00</c>)
/// is <b>on top</b>.</item>
/// <item><b>Light</b> (<c>FUN_140a0af10</c>): 1 while the daylight factor is above 0.5, else 2 x daylight plus the powered lamps (<see cref="Powered"/>)
/// within their radius:
/// <c>1.5 x power x (1 - d^2 / r^2)</c> (x the spot cone) for a lamp of the character's own indoor state, and on its floor when both are inside;
/// interior lamps lit at any daylight with <see cref="InteriorLampsAllDay"/>. An NPC keeps the bare daylight factor while it is 0.75 or
/// more.</item>
/// </list>
/// Rooms are the registered towns' buildings and the player's completed buildings, keyed by the site id their doors take (ruins and buildings
/// under construction are outdoors); the lamps of completed player buildings and the lanterns characters carry (at their owner) light too.
/// </summary>
public sealed class SightMap
{
    /// <summary>
    /// The original's sight inside a building (<c>FUN_140851bc0</c>, Verified literal; no race multiplier).
    /// </summary>
    public const float IndoorSight = 500;
    /// <summary>
    /// The light sampler's daylight cut: above it everyone is fully lit (Verified literal).
    /// </summary>
    public const float LitDaylight = 0.5f;
    /// <summary>
    /// An NPC's light is the bare daylight factor from this up (the update's gate, Verified literal).
    /// </summary>
    public const float NpcDaylight = 0.75f;
    /// <summary>
    /// A lamp's contribution factor (Verified literal).
    /// </summary>
    public const float LampGain = 1.5f;
    /// <summary>
    /// The ambient light's floor in the sight test: a looker inside a building, outside one (Verified literals).
    /// </summary>
    public const float InsideFloor = 0.2f, OutsideFloor = 0.4f;

    /// <summary>
    /// The side of the square grid cells the rooms and lamps are indexed by.
    /// </summary>
    const float Cell = 500;

    /// <summary>
    /// A building's indoor volume, its key, whether it enforces its ceiling and whether it is <c>cavernous</c>.
    /// </summary>
    readonly record struct Room(string Key, InteriorVolume Volume, bool EnforcesCeiling, bool Cavernous);
    /// <summary>
    /// A lamp, the room it lights (-1: outdoors or not an interior lamp), its floor there, whether the <c>interiorlamps</c> switch lights it at
    /// any daylight (a town building's interior lamp, as the renderer draws those; a player lamp keeps its own rule, as drawn), whether it has
    /// power only while it is not daytime (an outdoor light of a light building, <see cref="ISightSource.IsLightBuilding"/>), and the player
    /// building it stands on (null for a town building's), whose machine's power factor scales it (<see cref="PowerFactor"/>).
    /// </summary>
    readonly record struct Lamp(WorldLight Light, int Room, int Floor, bool AllDay, bool Clocked, string? Site = null);
    /// <summary>
    /// A player building's room (-1: it has none), the record and transform it was made for (an upgrade or move makes it anew) and whether it is
    /// in the cells now.
    /// </summary>
    readonly record struct SiteRoom(int Room, string Record, Vector3 Position, Quaternion Rotation, bool Live);

    /// <summary>
    /// A player building's lights, what they were made from (record, place and whether it stands indoors) and their position in registry order.
    /// </summary>
    readonly record struct SiteLightsRead(string Record, Vector3 Position, Quaternion Rotation, bool Indoors, IReadOnlyList<WorldLight> Lights,
        long Order);

    /// <summary>
    /// The player buildings' lights as last read, by site id: placing one building changes no other's, and reading thousands takes tens of
    /// milliseconds.
    /// </summary>
    Dictionary<string, SiteLightsRead> _siteLights = new(StringComparer.Ordinal);

    /// <summary>
    /// The keys of the buildings added.
    /// </summary>
    readonly HashSet<string> _added = new(StringComparer.Ordinal);
    /// <summary>
    /// Each added building's room (-1: none) and lamps, and those a ruin took out of the cells (Remove).
    /// </summary>
    readonly Dictionary<string, (int Room, List<int> Lamps)> _entries = new(StringComparer.Ordinal);
    /// <summary>
    /// The keys of the buildings a ruin took out.
    /// </summary>
    readonly HashSet<string> _hidden = new(StringComparer.Ordinal);
    /// <summary>
    /// The rooms, by place number.
    /// </summary>
    readonly List<Room> _rooms = [];
    /// <summary>
    /// The place number of each building with a room, by key (a ruin's removed).
    /// </summary>
    readonly Dictionary<string, int> _roomOf = new(StringComparer.Ordinal);
    /// <summary>
    /// The rooms whose footprint overlaps each cell.
    /// </summary>
    readonly Dictionary<(int, int), List<int>> _roomCells = [];
    /// <summary>
    /// The town buildings' lamps.
    /// </summary>
    readonly List<Lamp> _lamps = [];
    /// <summary>
    /// The lamps whose radius overlaps each cell.
    /// </summary>
    readonly Dictionary<(int, int), List<int>> _lampCells = [];
    /// <summary>
    /// The completed player buildings' lamps, rebuilt when the building registry or the rooms change (outdoor lights, but those in a town building
    /// with the building over them light its room).
    /// </summary>
    readonly List<Lamp> _siteLamps = [];
    /// <summary>
    /// Each completed player building that has a lamp. Keep registry order across upgrades and removals so the light sum rounds identically.
    /// </summary>
    readonly SortedList<long, (Construction.BuildSite Site, IReadOnlyList<WorldLight> Lights)> _siteSources = [];
    /// <summary>
    /// Structural edits since the last registry pass, independent of the host's snapshot cadence.
    /// </summary>
    readonly Construction.SiteChanges _siteChanges = new();
    /// <summary>
    /// The completed player buildings' lamps whose radius overlaps each cell.
    /// </summary>
    readonly Dictionary<(int, int), List<int>> _siteCells = [];
    /// <summary>
    /// The room of each player building seen complete, by site id; one ruined, under construction or gone keeps its place number out of the cells.
    /// </summary>
    readonly Dictionary<string, SiteRoom> _siteRooms = new(StringComparer.Ordinal);
    /// <summary>
    /// The building registry's revision <see cref="_siteLamps"/> were built for (-1: never).
    /// </summary>
    long _sitesRevision = -1;
    /// <summary>
    /// Counts the rooms coming and going (a lamp in a town building takes its room); starts at 1 so <c>default(Probe)</c> never matches.
    /// </summary>
    int _roomsRevision = 1;
    /// <summary>
    /// The <see cref="_roomsRevision"/> that <see cref="_siteLamps"/> were built for.
    /// </summary>
    int _sitesRooms = -1;
    /// <summary>
    /// The sight source of the first building added, else the population's (for the player buildings' lamps).
    /// </summary>
    ISightSource? _source;

    /// <summary>
    /// Each character's place: its room, -1 outdoors.
    /// </summary>
    int[] _place = [];
    /// <summary>
    /// Each character stands on top of its building (nothing over it).
    /// </summary>
    bool[] _onTop = [];
    /// <summary>
    /// Each character's light of this tick.
    /// </summary>
    float[] _light = [];
    /// <summary>
    /// The characters known this tick (the table's high water at the update).
    /// </summary>
    int _count;

    /// <summary>
    /// The <c>interiorlamps</c> switch's Meitou side, as the renderer's <c>WorldLamps.InteriorAllDay</c>: interior lamps count at every daylight (the
    /// game: night-only ones at daylight 0.1 or less), so a lamp that is drawn on also lights. Set by the host.
    /// </summary>
    public bool InteriorLampsAllDay { get; set; } = true;

    /// <summary>
    /// The daylight factor of this tick (<see cref="WorldLights.DaylightFactor"/>).
    /// </summary>
    public float Daylight { get; private set; } = 1;
    /// <summary>
    /// The world's machines, whose power factor scales the player buildings' lamps (<see cref="PowerFactor"/>; null before the first update).
    /// </summary>
    Production.MachineRegistry? _machines;

    /// <summary>
    /// Adds a town building's room and lamps once (when its town registers, <see cref="Locks.FixtureRegistry.RegisterSite"/>).
    /// </summary>
    public void Add(ISightSource source, TownBuilding building)
    {
        this._source ??= source;
        if (building.Destroyed || !_added.Add(building.Key)) return;
        int room = -1;
        if (source.Room(building) is { } volume)
        {
            room = _rooms.Count;
            _rooms.Add(new Room(building.Key, volume, source.EnforcesCeiling(building), source.IsCavernous(building.BuildingId)));
            _roomOf[building.Key] = room;
            RoomCells(room, add: true);
            _roomsRevision++;
        }
        var own = new List<int>();
        foreach (var l in source.Lights(building))
        {
            if (!Lights(l)) continue;
            own.Add(_lamps.Count);
            _lamps.Add(new Lamp(l, l.Interior ? room : -1, LampFloor(l, l.Interior ? room : -1), l.Interior, Clocked(source, l)));
            LampCells(_lamps.Count - 1, add: true);
        }
        _entries[building.Key] = (room, own);
    }

    /// <summary>
    /// A registered building became a ruin (a town override's residents, docs/game/buildings-production.md "Ruined by residents"): its room and lamps
    /// go.
    /// </summary>
    public void Remove(string building)
    {
        if (!_entries.TryGetValue(building, out var e) || !_hidden.Add(building)) return;
        if (e.Room >= 0)
        {
            RoomCells(e.Room, add: false);
            _roomOf.Remove(building);
            _roomsRevision++;
        }
        foreach (int k in e.Lamps) LampCells(k, add: false);
    }

    /// <summary>
    /// Permanently removes a registered building's room and lamps (for example a level-editor clear or move) so a later placement of the same key
    /// registers anew.
    /// </summary>
    public void Forget(string building)
    {
        Remove(building);
        _added.Remove(building);
        _hidden.Remove(building);
        _entries.Remove(building);
    }

    /// <summary>
    /// A registered building laid out afresh (a town override's residents, <see cref="PopulationData.Relay"/>): its old room and lamps go and its new
    /// ones come, unless it is a ruin.
    /// </summary>
    public void Relay(ISightSource source, TownBuilding building)
    {
        if (!_added.Contains(building.Key)) return;
        Forget(building.Key);
        Add(source, building);
    }

    /// <summary>
    /// The floor a lamp lights in <paramref name="room"/>: a furniture light's that of the spot its furniture stands on, as an object's
    /// <c>getFloor</c> (<see cref="FloorAt"/>), else its part's (<see cref="WorldLight.Floor"/>).
    /// </summary>
    int LampFloor(WorldLight l, int room) => l.FloorAnchor is { } at && room >= 0 ? _rooms[room].Volume.FloorAt(at) : l.Floor;

    /// <summary>
    /// A ruin stands again: the room and lamps it had come back, or are added now when it was a ruin when its town registered.
    /// </summary>
    public void Restore(ISightSource source, TownBuilding building)
    {
        if (!_hidden.Remove(building.Key))
        {
            Add(source, building with { Destroyed = false, Resolved = building.Resolved is { } r ? r with { Destroyed = false } : null });
            return;
        }
        var e = _entries[building.Key];
        if (e.Room >= 0)
        {
            RoomCells(e.Room, add: true);
            _roomOf[building.Key] = e.Room;
            _roomsRevision++;
        }
        foreach (int k in e.Lamps) LampCells(k, add: true);
    }

    /// <summary>
    /// Adds or removes room <paramref name="room"/> in the cells its footprint's bounds cover.
    /// </summary>
    void RoomCells(int room, bool add)
    {
        var footprint = _rooms[room].Volume.Footprint;
        var min = new Vector2(footprint.Min(p => p.X), footprint.Min(p => p.Y));
        var max = new Vector2(footprint.Max(p => p.X), footprint.Max(p => p.Y));
        for (int x = CellOf(min.X); x <= CellOf(max.X); x++)
            for (int z = CellOf(min.Y); z <= CellOf(max.Y); z++)
                Toggle(_roomCells, (x, z), room, add);
    }

    /// <summary>
    /// Adds or removes lamp <paramref name="lamp"/> in the cells its radius covers.
    /// </summary>
    void LampCells(int lamp, bool add)
    {
        var l = _lamps[lamp].Light;
        float reach = l.Reach;
        for (int x = CellOf(l.Position.X - reach); x <= CellOf(l.Position.X + reach); x++)
            for (int z = CellOf(l.Position.Z - reach); z <= CellOf(l.Position.Z + reach); z++)
                Toggle(_lampCells, (x, z), lamp, add);
    }

    /// <summary>
    /// Adds <paramref name="item"/> to the cell's list, or takes it out.
    /// </summary>
    static void Toggle(Dictionary<(int, int), List<int>> cells, (int, int) key, int item, bool add)
    {
        if (add) Into(cells, key, item);
        else if (cells.TryGetValue(key, out var list)) list.Remove(item);
    }

    /// <summary>
    /// The cell of coordinate <paramref name="v"/>.
    /// </summary>
    static int CellOf(float v) => (int)MathF.Floor(v / Cell);

    /// <summary>
    /// Adds <paramref name="item"/> to the cell's list, made when there is none.
    /// </summary>
    static void Into(Dictionary<(int, int), List<int>> cells, (int, int) key, int item)
    {
        if (!cells.TryGetValue(key, out var list)) cells[key] = list = [];
        list.Add(item);
    }

    /// <summary>
    /// The slots one job of <see cref="Update"/>'s two passes takes.
    /// </summary>
    const int Block = 512;
    /// <summary>
    /// The world <see cref="Update"/>'s jobs read.
    /// </summary>
    World? _world;
    /// <summary>
    /// The place pass over one block, made once (<see cref="PlaceBlock"/>).
    /// </summary>
    Action<int>? _placeBlock;
    /// <summary>
    /// The light pass over one block, made once (<see cref="LightBlock"/>).
    /// </summary>
    Action<int>? _lightBlock;
    /// <summary>
    /// The brightest light each job of the light pass found.
    /// </summary>
    float[] _brightestOf = [];
    /// <summary>
    /// The rooms holding a lit carried light whose owner's floor is not worked out yet (<see cref="ResolveCarriedFloors"/>).
    /// </summary>
    readonly HashSet<int> _lanternRooms = [];

    /// <summary>
    /// Works out every character's place and light from the last tick's positions (the schedule phase). The places and the lights are each a
    /// pass over the slots, a block a job on the workers: a slot's place and light are written by its own job only and read what no job writes.
    /// What one character takes from another runs serially in between: a carried body's place (<see cref="PlaceCarried"/>) and the floors of
    /// the carried lights' owners (<see cref="ResolveCarriedFloors"/>).
    /// </summary>
    public void Update(World world)
    {
        Daylight = WorldLights.DaylightFactor((float)(world.GameHours % 24), world.Settings.Sunrise, world.Settings.Sunset);
        _machines = world.Machines;
        _world = world;
        _relations = world.SystemOf<AggroSystem>()?.Relations;
        _combat = world.SystemOf<CombatSystem>();
        _count = world.Characters.HighWater;
        if (_place.Length < _count) Grow();

        int jobs = (_count + Block - 1) / Block;
        world.ParallelFor(jobs, World.ParallelFromJobs, _placeBlock ??= PlaceBlock);
        PlaceCarried(world);
        RefreshSites(world);
        _carried.Clear();
        if (Daylight <= LitDaylight)
        {
            CollectCarriedLights(world);
            ResolveCarriedFloors(world);
        }

        SampleLights(world, jobs);
    }

    /// <summary>
    /// The place pass over the slots of block <paramref name="job"/>: the far cadence's skipped characters keep their last place, posture and
    /// facing.
    /// </summary>
    void PlaceBlock(int job)
    {
        var world = _world!;
        for (int s = job * Block, end = Math.Min(s + Block, _count); s < end; s++)
            if (world.Steps(s)) Place(world, s);
    }

    /// <summary>
    /// A carried body is where its carrier is (the original's location of a carried character is its carrier's).
    /// </summary>
    void PlaceCarried(World world)
    {
        var table = world.Characters;
        var prev = table.Previous;

        foreach (int s in table.Slots(ColdColumn.Carried))
        {
            if (prev[s].Alive && table.Cold(s) is { CarriedBy.IsNone: false } c && table.TryResolveNext(c.CarriedBy, out int carrier)
                && carrier < _count)
            {
                (_place[s], _onTop[s]) = (_place[carrier], _onTop[carrier]);
                _probed[s] = default;
            }
        }
    }

    /// <summary>
    /// Works out, before the light pass, each floor the pass would ask of another character: a character lit indoors compares its floor with the
    /// floor of every carried light's owner in its room (<see cref="LightOf"/>), and an owner's floor not known yet is worked out by whoever
    /// asks first, from the light's position, or from its own feet when it asks itself. Taken here in slot order, the first asker of each room
    /// sets its own floor and then its room's owners', as the pass in slot order did; the jobs then only read them.
    /// </summary>
    void ResolveCarriedFloors(World world)
    {
        if (_carried.Count == 0) return;

        _lanternRooms.Clear();
        foreach (var (owner, _, _) in _carried)
            if (Inside(owner) && _floorOf[owner] == UnsetFloor) _lanternRooms.Add(_place[owner]);

        var table = world.Characters;
        var alive = table.PreviousAlive;
        for (int s = 0; s < _count && _lanternRooms.Count > 0; s++)
        {
            if (alive[s] == 0 || !_wanted[s] || !Inside(s) || !_lanternRooms.Contains(_place[s])) continue;
            if (!table.Has(ColdColumn.Player, s) && Daylight >= NpcDaylight) continue;

            FloorOf(s, PreviousAt(table, s));
            foreach (var (owner, _, at) in _carried)
                if (Inside(owner) && _place[owner] == _place[s]) FloorOf(owner, at);

            _lanternRooms.Remove(_place[s]);
        }
    }

    /// <summary>
    /// The light pass on the workers, then the brightest light of a living character.
    /// </summary>
    void SampleLights(World world, int jobs)
    {
        if (Daylight == 1)
        {
            FullDaylight(world.Characters);
            return;
        }

        if (_brightestOf.Length < jobs) _brightestOf = new float[jobs];

        world.ParallelFor(jobs, World.ParallelFromJobs, _lightBlock ??= LightBlock);
        _brightest = 0;
        for (int job = 0; job < jobs; job++) _brightest = MathF.Max(_brightest, _brightestOf[job]);
    }

    /// <summary>
    /// At full daylight the bare, sampled and empty-slot values are all 1. Only living players consume their requests
    /// (<see cref="SampleLight"/>). NPC requests wait for the daylight to fall below <see cref="NpcDaylight"/>.
    /// </summary>
    void FullDaylight(CharacterTable table)
    {
        _light.AsSpan(0, _count).Fill(1);
        var alive = table.PreviousAlive;
        _brightest = alive.ContainsAnyExcept((byte)0) ? 1 : 0;

        foreach (int slot in table.Slots(ColdColumn.Player))
            if (alive[slot] != 0) _wanted[slot] = false;
    }

    /// <summary>
    /// The light pass over the slots of block <paramref name="job"/>: each living character's light, 1 for an empty slot.
    /// </summary>
    void LightBlock(int job)
    {
        var table = _world!.Characters;
        var alive = table.PreviousAlive;
        float brightest = 0;

        for (int s = job * Block, end = Math.Min(s + Block, _count); s < end; s++)
        {
            if (alive[s] == 0)
            {
                _light[s] = 1;
                continue;
            }

            _light[s] = SampleLight(table, s);
            brightest = MathF.Max(brightest, _light[s]);
        }

        _brightestOf[job] = brightest;
    }

    /// <summary>
    /// The last tick's position of the character in <paramref name="slot"/>, from the table's columns.
    /// </summary>
    static Vector3 PreviousAt(CharacterTable table, int slot) => new(table.PreviousX[slot], table.PreviousY[slot], table.PreviousZ[slot]);

    /// <summary>
    /// Grows the per-character arrays to hold <see cref="_count"/> characters (at least doubling them); new places are -1.
    /// </summary>
    void Grow()
    {
        int size = Math.Max(_count, _place.Length * 2);
        int was = _place.Length;
        Array.Resize(ref _place, size);
        _place.AsSpan(was).Fill(-1);
        Array.Resize(ref _onTop, size);
        Array.Resize(ref _light, size);
        Array.Resize(ref _wanted, size);
        Array.Resize(ref _floorOf, size);
        _floorOf.AsSpan(was).Fill(UnsetFloor);
        Array.Resize(ref _probed, size);
        Array.Resize(ref _low, size);
        Array.Resize(ref _player, size);
        Array.Resize(ref _side, size);
        Array.Resize(ref _contested, size);
        Array.Resize(ref _perception, size);
        Array.Resize(ref _facing, size);
        Array.Resize(ref _facingSin, size);
        Array.Resize(ref _facingCos, size);
    }

    /// <summary>
    /// Character <paramref name="s"/>'s posture, facing and place from the last tick's position: the building of what holds it, else the room it
    /// stands in and whether it is on top.
    /// </summary>
    void Place(World world, int s)
    {
        var table = world.Characters;
        var prev = table.Previous;
        bool alive = prev[s].Alive;
        var c = alive ? table.Cold(s) : null;
        _place[s] = -1;
        _low[s] = c?.Medical is { Prone: true };
        _player[s] = c is { IsPlayer: true };
        Contest(world, s, c);
        float yaw = c?.Animation is { HasDrawYaw: true } drawn ? drawn.DrawYaw : prev[s].Yaw;
        _facing[s] = yaw;
        _facingSin[s] = StrictMathF.Sin(yaw);
        _facingCos[s] = StrictMathF.Cos(yaw);
        if (!alive || _rooms.Count == 0)
        {
            _onTop[s] = false;
            _probed[s] = default;
            return;
        }
        var at = prev[s].Position;
        if (c?.InWhat is { } held && world.Fixtures.Find(held) is { } fixture)
        {
            // In a bed or cage: in its building, on its floor (docs/formats/collision.md "Floor number").
            _place[s] = HolderRoom(world, fixture);
            _onTop[s] = false;
            _floorOf[s] = HeldFloor(world, fixture, _place[s]);
            _probed[s] = default;
        }
        else if (_probed[s] is var probed && probed.RoomsRevision == _roomsRevision && probed.Generation == prev[s].Generation && probed.At == at)
        {
            _place[s] = probed.Room;
        }
        else if (RoomAt(at) is var r and >= 0)
        {
            _place[s] = r;

            // The overhead and floor queries are triangle searches: kept while the character stays put in the same room.
            _floorOf[s] = _rooms[r].EnforcesCeiling ? _rooms[r].Volume.FloorAt(at) : UnsetFloor;
            _onTop[s] = OnTop(_rooms[r], at, _floorOf[s]);
            _probed[s] = new Probe(at, r, prev[s].Generation, _roomsRevision);
        }
        else
        {
            _onTop[s] = false;
            _probed[s] = new Probe(at, -1, prev[s].Generation, _roomsRevision);
        }
    }

    /// <summary>
    /// The room of the building a bed or cage stands in: its own room, else that of the building it is placed in
    /// (<see cref="Construction.BuildSite.Container"/>, read through <see cref="RoomOfParent"/>), so a character held in a cage placed inside a
    /// house, a player's or a town's, is in the house; -1 outdoors (docs/game/perception.md "Place"). The original takes the fixture's
    /// parent alone, one step, and uses that object's handle whatever it is; a room index can name only a building with a room, so this one
    /// climbs on to the first container that has one.
    /// </summary>
    int HolderRoom(World world, Locks.Fixture fixture)
    {
        if (_roomOf.TryGetValue(fixture.Building, out int own)) return own;

        var site = world.Buildings.Find(fixture.Building);
        for (int depth = 0; depth < MaxContainerDepth && site?.Container is { } parent; depth++)
        {
            if (RoomOfParent(site, parent) is var room and >= 0) return room;
            site = world.Buildings.Find(parent);
        }

        return -1;
    }

    /// <summary>
    /// The floor of a character held in <paramref name="fixture"/>, in <paramref name="room"/> (<see cref="HolderRoom"/>): the floor the
    /// fixture stores when it names that room's building (a placed bed or cage stores its parent's, <c>FixtureRegistry.FloorOf</c>), else
    /// the room's floor at its position; outdoors <see cref="FloorOfFixture(Locks.Fixture)"/>.
    /// </summary>
    int HeldFloor(World world, Locks.Fixture fixture, int room)
    {
        if (room < 0) return FloorOfFixture(fixture);
        if (fixture.Floor is { } stored && StoredKey(world, fixture, stored.Building) == _rooms[room].Key) return stored.Floor;

        return _rooms[room].Volume.FloorAt(fixture.Position);
    }

    /// <summary>
    /// The room key of <paramref name="building"/> as <paramref name="fixture"/>'s stored floor names it: a placed piece's parent read through
    /// <see cref="ParentKey"/>, a layout object's building as it is.
    /// </summary>
    string StoredKey(World world, Locks.Fixture fixture, string building) =>
        world.Buildings.Find(fixture.Building) is { } site ? ParentKey(site, building) : building;

    /// <summary>
    /// The lights characters carry (lanterns; docs/formats/lights.md "Carried lanterns"), at their owner, lit as their night flag allows.
    /// </summary>
    void CollectCarriedLights(World world)
    {
        var table = world.Characters;
        var prev = table.Previous;
        foreach (int s in table.Slots(ColdColumn.CarriedLight))
        {
            if (s >= _count) break;
            if (!prev[s].Alive || table.Cold(s)?.Appearance is not { Lights.Count: > 0 } look) continue;
            foreach (var cl in look.Lights)
            {
                if (Lights(cl.Light) && WorldLights.IsLit(cl.Light, Daylight))
                    _carried.Add((s, cl.Light, prev[s].Position + new Vector3(0, cl.Light.Position.Y, 0)));
            }
        }
    }

    /// <summary>
    /// Each character's light request (Character +0xdc): raised by a sight test on its looker and target, and by the stat multiplier; the resample
    /// clears it (set from any worker, only ever to true).
    /// </summary>
    bool[] _wanted = [];

    /// <summary>
    /// A character's light value for this tick (<c>FUN_1405ccd90</c>:53-60, <b>Verified</b>): every update first overwrites it with the bare daylight
    /// factor; only when its request was raised since (a sight test on it, as looker or target, or the stat multiplier) and it is player-controlled
    /// or the daylight is at or below the threshold is the request cleared and the light sampled in full (lamps, ray, indoor flag;
    /// <see cref="LightOf"/>). So a first test after a quiet period reads bare daylight.
    /// </summary>
    float SampleLight(CharacterTable table, int slot)
    {
        if (!_wanted[slot]) return Daylight;

        bool player = table.Has(ColdColumn.Player, slot);
        if (!player && Daylight >= NpcDaylight) return Daylight;

        _wanted[slot] = false;
        return LightOf(slot, PreviousAt(table, slot), player);
    }

    /// <summary>
    /// Raises the light request of <paramref name="slot"/>.
    /// </summary>
    void Request(int slot)
    {
        if ((uint)slot < (uint)_wanted.Length) _wanted[slot] = true;
    }

    /// <summary>
    /// The brightest light of a living character this tick (the sight range's light term).
    /// </summary>
    float _brightest = 1;

    /// <summary>
    /// Where a character's overhead and floor queries were last made (<see cref="SightMap._floorOf"/> <see cref="UnsetFloor"/>: not asked yet there).
    /// </summary>
    readonly record struct Probe(Vector3 At, int Room, int Generation, int RoomsRevision);
    /// <summary>
    /// Each character's last overhead and floor query.
    /// </summary>
    Probe[] _probed = [];
    /// <summary>
    /// Each character crawling or staying low at the last update (the sight test's ground posture).
    /// </summary>
    bool[] _low = [];
    /// <summary>
    /// Each character of the player's faction at the last update (its sight has no view cone, <see cref="AllRound"/>).
    /// </summary>
    bool[] _player = [];
    /// <summary>
    /// Each character's human faction at the last update (<see cref="Meitou.Simulation.Player.PlayerRoster.OfCharacter"/>), null for any other.
    /// </summary>
    Meitou.Simulation.Player.PlayerFaction?[] _side = [];
    /// <summary>
    /// Each character a code mod marked as a contested sneaker at the last update (<see cref="CharacterCold.ContestedSneak"/>).
    /// </summary>
    bool[] _contested = [];
    /// <summary>
    /// Each player character's perception at the last update as a share of 100, the crossbows' term (<see cref="StatGetter"/>: the worn gear's
    /// bonus, the light and the body), clamped to [0, 1]; 0 for any other.
    /// </summary>
    float[] _perception = [];
    /// <summary>
    /// The relations <see cref="Contests"/> reads for treaties and coalitions between human factions (the aggro system's), null without them.
    /// </summary>
    FactionRelations? _relations;

    /// <summary>
    /// The turrets, whose lamps shine where their guns point (<see cref="CombatSystem.TurretTurn"/>); set at each update.
    /// </summary>
    CombatSystem? _combat;
    /// <summary>
    /// Each character's sight-cone forward: its drawn facing (<see cref="CharacterAnimation.DrawYaw"/>), else its facing.
    /// </summary>
    float[] _facing = [];
    /// <summary>
    /// Precomputed <see cref="StrictMathF.Sin"/> of <see cref="_facing"/> so <see cref="Sees"/> avoids recomputing trig per target.
    /// </summary>
    float[] _facingSin = [];
    /// <summary>
    /// Precomputed <see cref="StrictMathF.Cos"/> of <see cref="_facing"/> so <see cref="Sees"/> avoids recomputing trig per target.
    /// </summary>
    float[] _facingCos = [];
    /// <summary>
    /// Sentinel in <see cref="_floorOf"/> meaning a character's floor has not been worked out yet at its current probe.
    /// </summary>
    const int UnsetFloor = int.MinValue;
    /// <summary>
    /// The most containers <see cref="HolderRoom"/> climbs: a bound against a parent chain that loops back on itself (a corrupt save or
    /// mod), far over any real nesting (a piece in a house in a compound).
    /// </summary>
    const int MaxContainerDepth = 64;
    /// <summary>
    /// Each character's floor in its room (<see cref="UnsetFloor"/>: not known yet, worked out when needed).
    /// </summary>
    int[] _floorOf = [];
    /// <summary>
    /// The carried lights of this update: owner slot, light, position.
    /// </summary>
    readonly List<(int Owner, WorldLight Light, Vector3 At)> _carried = [];

    /// <summary>
    /// The farthest the looker can see anyone this tick (<see cref="Range"/> with the brightest target and full ambient): a query radius.
    /// </summary>
    public float MaxRange(int looker, float outdoor)
    {
        bool top = Known(looker) && _onTop[looker];
        float range = (Inside(looker) ? IndoorSight : outdoor) * (0.5f + 0.5f * Daylight) * (top ? 2 : 1);
        return range * Math.Clamp(MathF.Max(_brightest, 1) - PeekLight(looker) + 1, 1, 2);
    }

    /// <summary>
    /// The room (<see cref="PlaceOf"/>'s numbering) a point lies in, -1 outdoors: an item's location as <c>FUN_14099b1d0</c> compares it with a
    /// character's.
    /// </summary>
    public int PlaceAt(Vector3 at) => RoomAt(at);

    /// <summary>
    /// Whether <paramref name="at"/> lies in a room of a building with a real interior (not <see cref="InteriorVolume.BlankInterior"/>).
    /// </summary>
    public bool InsideRealInterior(Vector3 at) => RoomAt(at) is var r and >= 0 && !_rooms[r].Volume.BlankInterior;

    /// <summary>
    /// The place (<see cref="PlaceOf"/>) a character standing at <paramref name="at"/> gets, worked out afresh: the room holding it unless it is on
    /// top, else -1.
    /// </summary>
    public int PlaceAtPoint(Vector3 at)
    {
        int r = RoomAt(at);
        if (r < 0) return -1;

        var room = _rooms[r];
        return OnTop(room, at, room.EnforcesCeiling ? room.Volume.FloorAt(at) : -1) ? -1 : r;
    }

    /// <summary>
    /// Whether a character at <paramref name="at"/> in <paramref name="room"/> on <paramref name="floor"/> stands on top: a building that enforces
    /// its ceiling has nobody on top above its ground floor; elsewhere the overhead query decides.
    /// </summary>
    static bool OnTop(Room room, Vector3 at, int floor) => !(room.EnforcesCeiling && floor != 0) && !room.Volume.Covered(at);

    /// <summary>
    /// The room holding <paramref name="at"/>, -1 outdoors.
    /// </summary>
    int RoomAt(Vector3 at)
    {
        if (!_roomCells.TryGetValue((CellOf(at.X), CellOf(at.Z)), out var list)) return -1;
        int room = -1;
        foreach (int r in list)
            if (_rooms[r].Volume.Contains(at) && _rooms[r].Volume.Within(room < 0 ? null : _rooms[room].Volume)) room = r;
        return room;
    }

    /// <summary>
    /// Whether <paramref name="at"/> lies inside an intact basement building whose interior mask cuts the terrain (not a buried ruin whose mask
    /// holds its ground, and never a vanilla building without negative floors). Used so sight, fire, weather and ragdolls ignore the terrain inside
    /// a basement.
    /// </summary>
    public bool InsideCutRoom(Vector3 at) =>
        RoomAt(at) is var r and >= 0 && _rooms[r].Volume is { BottomFloor: < 0, MaskMeshes.Count: > 0, MaskHoldsGround: false };

    /// <summary>
    /// The full light at <paramref name="at"/>: 1 above <see cref="LitDaylight"/>, else 2 x daylight plus the building lamps, the player buildings'
    /// lamps and the carried lights (an NPC keeps the bare daylight from <see cref="NpcDaylight"/>).
    /// </summary>
    float LightOf(int slot, Vector3 at, bool player)
    {
        if (!player && Daylight >= NpcDaylight) return Daylight;
        if (Daylight > LitDaylight) return 1;
        float sum = 2 * Daylight;
        var cell = (CellOf(at.X), CellOf(at.Z));
        bool lamped = _lampCells.TryGetValue(cell, out var list), sited = _siteCells.TryGetValue(cell, out var siteList);
        if (!lamped && !sited && _carried.Count == 0) return sum;
        bool inside = Inside(slot);
        int floor = 0;
        if (inside && (floor = _floorOf[slot]) == UnsetFloor) floor = _floorOf[slot] = _rooms[_place[slot]].Volume.FloorAt(at);

        if (list is not null)
        {
            foreach (int k in list) sum += Gain(_lamps[k], slot, at, inside, floor);
        }

        if (siteList is not null)
        {
            foreach (int k in siteList) sum += Gain(_siteLamps[k], slot, at, inside, floor);
        }

        foreach (var (owner, l, p) in _carried)
        {
            // Counted with the same indoor and floor rules as a building's light: the owner's place and floor stand in for the light's.
            if (Inside(owner) != inside) continue;
            if (inside && (_place[owner] != _place[slot] || FloorOf(owner, p) != floor)) continue;
            float d2 = Vector3.DistanceSquared(p, at), r2 = l.Radius * l.Radius;
            if (d2 <= r2) sum += LampGain * l.Intensity * (1 - d2 / r2);
        }
        return sum;
    }

    /// <summary>
    /// The town and player-building lamps of the cell <paramref name="at"/> lies in, each with the room and floor it lights and its share of
    /// <paramref name="slot"/>'s light there (the probe's <c>light</c> mode).
    /// </summary>
    internal IEnumerable<(WorldLight Light, int Room, int Floor, float Gain)> LampsAt(int slot, Vector3 at)
    {
        var cell = (CellOf(at.X), CellOf(at.Z));
        bool inside = Inside(slot);
        int floor = FloorOf(slot, at);
        var lamps = (_lampCells.GetValueOrDefault(cell) ?? []).Select(k => _lamps[k]);
        var sites = (_siteCells.GetValueOrDefault(cell) ?? []).Select(k => _siteLamps[k]);
        foreach (var lamp in lamps.Concat(sites)) yield return (lamp.Light, lamp.Room, lamp.Floor, Gain(lamp, slot, at, inside, floor));
    }

    /// <summary>
    /// One lamp's share of a character's light (0 when it is off, of the other indoor state or floor, or out of reach).
    /// </summary>
    float Gain(Lamp lamp, int slot, Vector3 at, bool inside, int floor)
    {
        var (l, room, lampFloor, _, _, _) = lamp;
        if (!Powered(lamp) || l.Interior != inside) return 0;
        // The original also matches the light's floor when both are inside; a lamp of another building's interior is taken as on another floor.
        if (inside && (room != _place[slot] || lampFloor != floor)) return 0;
        // A lamp on a turret's gun shines where the gun points: the original's sampler reads the light node's place and direction as they are now
        // (FUN_140a08da0, getDerivedPosition and getDerivedDirection, Verified).
        var (source, direction) = (l.Position, l.Direction);
        if (l.Joints is { } joints && _combat is { } combat)
        {
            float reach = l.Reach;
            if (Vector3.DistanceSquared(l.Position, at) > reach * reach) return 0;

            var turn = combat.TurretTurn(l.PlacementId, joints);
            (source, direction) = (Vector3.Transform(source, turn), Vector3.TransformNormal(direction, turn));
        }

        float d2 = Vector3.DistanceSquared(source, at), r2 = l.Radius * l.Radius;
        if (d2 > r2) return 0;
        float f = 1 - d2 / r2;
        if (l.Type == WorldLightType.Spot)
        {
            var to = at - source;
            float len = to.Length();
            float cos = len > 1e-4f ? Vector3.Dot(to / len, direction) : 1;
            float cosOuter = StrictMathF.Cos(l.OuterAngle * 0.5f), cosInner = StrictMathF.Cos(l.InnerAngle * 0.5f);
            f *= Math.Clamp(cosInner != cosOuter ? (cos - cosOuter) / (cosInner - cosOuter) : cos >= cosOuter ? 1 : 0, 0, 1);
        }
        return LampGain * l.Intensity * PowerFactor(lamp) * f;
    }

    /// <summary>
    /// The share of a player building's lamp power its machine has (the original's slot 109 the light's power scale is multiplied by,
    /// docs/formats/lights.md "Each update"): 0 while inactive, else the grid's granted / demand (1 without demand) x health; 1 for a town
    /// building's lamp (a town's machines always have power) and a building without a machine.
    /// </summary>
    float PowerFactor(Lamp lamp)
    {
        if (lamp.Site is null || _machines?.Find(lamp.Site) is not { } machine) return 1;

        return machine.Active ? machine.Power * machine.Health : 0;
    }

    /// <summary>
    /// Whether a lamp counts now. The original's sampler reads each light's power scale, not whether it is drawn (<c>FUN_140a08da0</c>): its
    /// building's update sets it to the rolled power x slot 109, 0 while slot 164 is false, so an outdoor light of a light building counts only
    /// while it is not daytime (the daylight factor 0) and any other building's light at every daylight the sampler looks at (a campfire at
    /// dusk). An indoor light keeps its building's on state; the <c>interiorlamps</c> switch lights interior lamps at any daylight.
    /// </summary>
    bool Powered(Lamp lamp)
    {
        if (lamp.AllDay && InteriorLampsAllDay) return true;
        if (lamp.Light.Rule != WorldLightRule.Night) return WorldLights.IsLit(lamp.Light, Daylight);

        return !lamp.Clocked || Daylight <= 0;
    }

    /// <summary>
    /// Whether <paramref name="light"/> has power only while it is not daytime: an outdoor (night-flagged) light of a light building.
    /// </summary>
    static bool Clocked(ISightSource source, WorldLight light) => light.Rule == WorldLightRule.Night && source.IsLightBuilding(light.BuildingId);

    /// <summary>
    /// Updates the completed player buildings' rooms and lamps when the building registry changed (a level-placed building bought is a town
    /// building, already counted), and their lamps when a room comes or goes. The source is the population's own until a town building brings one,
    /// so a base with no town loaded near it has its rooms and lamps too. Per registry or room change, serial.
    /// </summary>
    void RefreshSites(World world)
    {
        _source ??= world.SystemOf<PopulationSystem>()?.Data.Sight;
        bool sites = world.Buildings.Revision != _sitesRevision;
        if (_source is null || !sites && _roomsRevision == _sitesRooms) return;

        if (sites)
        {
            _sitesRevision = world.Buildings.Revision;
            ReadSites(world);
        }

        _sitesRooms = _roomsRevision;
        PlaceSiteLamps();
    }

    /// <summary>
    /// Each standing player building's lights, and its room in the cells; the rooms of those no longer standing out of them. Only a building with a
    /// lamp that lights is kept for <see cref="PlaceSiteLamps"/>: most have none, and finding a building's room is a search.
    /// </summary>
    void ReadSites(World world)
    {
        var registry = world.Buildings;
        bool incremental = _siteChanges.Read(registry);
        var sites = incremental ? _siteChanges.Sites : registry.All;
        var lights = incremental ? _siteLights : new Dictionary<string, SiteLightsRead>(_siteLights.Count, StringComparer.Ordinal);

        if (incremental) ForgetSources();
        else _siteSources.Clear();

        foreach (var site in sites)
        {
            if (!Standing(site)) continue;

            var read = LightsOf(site, registry.OrderOf(site));
            lights[site.Id] = read;
            if (read.Lights.Any(Lights)) _siteSources.Add(read.Order, (site, read.Lights));

            ShowSiteRoom(site);
        }

        // Hide rooms after allocating the new ones, keeping each site's place number even if it is later restored.
        if (incremental)
        {
            foreach (string id in _siteChanges.Ids)
            {
                if (Standing(registry.Find(id))) continue;

                lights.Remove(id);
                HideSiteRoom(id);
            }
        }
        else
        {
            foreach (string id in _siteLights.Keys)
                if (!lights.ContainsKey(id)) HideSiteRoom(id);

            _siteLights = lights;
        }
    }

    /// <summary>
    /// An existing town placement bought by a player keeps its town room and lamps.
    /// </summary>
    static bool Standing(Construction.BuildSite? site) => site is { Complete: true, Destroyed: false, LevelPlacement: null };

    /// <summary>
    /// A replacement may reuse an id at a different registry position. Keep the cached lights until we know if their inputs changed.
    /// </summary>
    void ForgetSources()
    {
        foreach (string id in _siteChanges.Ids)
            if (_siteLights.TryGetValue(id, out var read)) _siteSources.Remove(read.Order);
    }

    /// <summary>
    /// A removed or no longer standing player building loses its room.
    /// </summary>
    void HideSiteRoom(string id)
    {
        if (_siteRooms.TryGetValue(id, out var room) && room.Live) SiteRoomCells(id, room, live: false);
    }

    /// <summary>
    /// Whether <paramref name="light"/> lights anything: it has a power and a radius.
    /// </summary>
    static bool Lights(WorldLight light) => light.Intensity > 0 && light.Radius > 0;

    /// <summary>
    /// The lights of <paramref name="site"/>: those read before when it still is what they were read from.
    /// </summary>
    SiteLightsRead LightsOf(Construction.BuildSite site, long order)
    {
        bool indoors = site.Parent is not null && !site.Outside;
        if (_siteLights.TryGetValue(site.Id, out var had)
            && (had.Record, had.Position, had.Rotation, had.Indoors) == (site.Record, site.Position, site.Rotation, indoors))
        {
            return had with { Order = order };
        }

        return new SiteLightsRead(site.Record, site.Position, site.Rotation, indoors, _source!.SiteLights(site), order);
    }

    /// <summary>
    /// Puts a standing player building's room in the cells: the one it had, or one made now (when first seen, or upgraded to another record).
    /// </summary>
    void ShowSiteRoom(Construction.BuildSite site)
    {
        bool known = _siteRooms.TryGetValue(site.Id, out var had);
        if (known && had.Record == site.Record && had.Position == site.Position && had.Rotation == site.Rotation)
        {
            if (!had.Live && had.Room >= 0) SiteRoomCells(site.Id, had, live: true);
            return;
        }

        if (had.Live) SiteRoomCells(site.Id, had, live: false);
        int room = -1;
        if (_source!.SiteRoom(site) is { } volume)
        {
            var next = new Room(site.Id, volume, _source.EnforcesCeiling(site.Record), _source.IsCavernous(site.Record));
            if (known && had.Room >= 0)
            {
                room = had.Room;
                _rooms[room] = next;
            }
            else
            {
                room = _rooms.Count;
                _rooms.Add(next);
            }
        }

        _siteRooms[site.Id] = new SiteRoom(room, site.Record, site.Position, site.Rotation, false);
        if (room >= 0) SiteRoomCells(site.Id, _siteRooms[site.Id], live: true);
    }

    /// <summary>
    /// Adds a player building's room to the cells and its key, or takes it out of them.
    /// </summary>
    void SiteRoomCells(string id, SiteRoom room, bool live)
    {
        RoomCells(room.Room, add: live);
        if (live) _roomOf[id] = room.Room;
        else _roomOf.Remove(id);

        _siteRooms[id] = room with { Live = live };
        _roomsRevision++;
    }

    /// <summary>
    /// Places the completed player buildings' lamps in the cells, each lighting the room it stands in (<see cref="RoomOfLamp"/>).
    /// </summary>
    void PlaceSiteLamps()
    {
        _siteLamps.Clear();
        _siteCells.Clear();
        foreach (var (site, lights) in _siteSources.Values)
        {
            int room = RoomOfLamp(site);
            foreach (var placed in lights)
            {
                if (!Lights(placed)) continue;
                var l = room >= 0 ? placed with { Interior = true, Floor = site.Floor } : placed;
                int lamp = _siteLamps.Count;
                _siteLamps.Add(new Lamp(l, room, l.Floor, false, Clocked(_source!, l), site.Id));
                float reach = l.Reach;
                for (int x = CellOf(l.Position.X - reach); x <= CellOf(l.Position.X + reach); x++)
                    for (int z = CellOf(l.Position.Z - reach); z <= CellOf(l.Position.Z + reach); z++)
                        Into(_siteCells, (x, z), lamp);
            }
        }
    }

    /// <summary>
    /// The room key for <paramref name="site"/>'s parent (<see cref="Construction.TownLookup.HostKeyOf"/>): a town building's full key or a player
    /// building's site id. The house can be of the zone beside the site's own (#4175: furniture in a house on a zone border).
    /// </summary>
    string ParentKey(Construction.BuildSite site, string parent) =>
        _world is { } world ? Construction.TownLookup.HostKeyOf(world, site, parent)
        : parent.Contains(':') || _siteRooms.ContainsKey(parent) ? parent : BuildingKey.Of(site.Zone, parent);

    /// <summary>
    /// The room of <paramref name="parent"/>, a building <paramref name="site"/> stands in or on, by its key (<see cref="ParentKey"/>); -1 when
    /// the map holds no room for it.
    /// </summary>
    int RoomOfParent(Construction.BuildSite site, string parent) => _roomOf.TryGetValue(ParentKey(site, parent), out int room) ? room : -1;

    /// <summary>
    /// The room a player building's lamps light, -1 for outdoor ones. A lamp standing in a building with a room lights that room, on the floor it
    /// was placed on: the original counts a building's lights as indoor while the building's location is a building and its outside flag is clear
    /// (FUN_140a0af10: the location's type not 0xb outdoors, RootObject +0x240 clear, docs/render-objects.md "Closed interiors"). Placing a ghost
    /// with a parent sets that flag when a ray straight up from it hits nothing (FUN_1404d72a0), so a lamp on the building's roof stays outdoor and
    /// one hung from a ceiling is under it. The parent is a town building's instance id when placed in Meitou, its full key when read from the
    /// original's save, and a player building's site id.
    /// </summary>
    int RoomOfLamp(Construction.BuildSite site)
    {
        int room = RoomOfSite(site);
        if (room < 0) return -1;

        return _source!.HangsFromCeiling(site.Record) || _rooms[room].Volume.Covered(site.Position) ? room : -1;
    }

    /// <summary>
    /// Whether <paramref name="slot"/> was in the table at the last update.
    /// </summary>
    bool Known(int slot) => (uint)slot < (uint)_count;

    /// <summary>
    /// In a building's indoor volume with something over it: the original's indoor sight and indoor lights.
    /// </summary>
    public bool Inside(int slot) => Known(slot) && _place[slot] >= 0 && !_onTop[slot];

    /// <summary>
    /// <see cref="Inside"/> a building that is not <c>cavernous</c>: where a weapon's <c>indoors mod</c> counts (<c>FUN_140334250</c>;
    /// docs/game/combat.md "Indoors").
    /// </summary>
    public bool InCloseQuarters(int slot) => Inside(slot) && !_rooms[_place[slot]].Cavernous;

    /// <summary>
    /// In no building at all, neither inside nor on top (the original's location type 0xb, outdoors).
    /// </summary>
    public bool Outdoors(int slot) => !Known(slot) || _place[slot] < 0;

    /// <summary>
    /// The floor the character at <paramref name="at"/> (its last-tick position) stands on in its building, on top of it too (the original's
    /// <c>getFloor</c>: each movement step sets it from the surface under the character, roof or not, <c>FUN_1405c7c30</c>; <b>Verified</b> with the
    /// Kenshi harness, #796); 0 outdoors. Worked out on first ask after the character moved and kept; the parallel looks ask it too, and any worker
    /// writes the same value.
    /// </summary>
    public int FloorOf(int slot, Vector3 at)
    {
        if (Outdoors(slot)) return 0;
        if (_floorOf[slot] == UnsetFloor) _floorOf[slot] = _rooms[_place[slot]].Volume.FloorAt(at);
        return _floorOf[slot];
    }

    /// <summary>
    /// <see cref="FloorOf"/> for a character standing at <paramref name="at"/>, worked out afresh from the room holding the point (for a caller
    /// with no slot): its floor there, on top of the building too; 0 outdoors.
    /// </summary>
    public int FloorAt(Vector3 at) => RoomAt(at) is var room and >= 0 ? _rooms[room].Volume.FloorAt(at) : 0;

    /// <summary>
    /// The building a bed or cage is in, as a character held in it is (<see cref="HolderRoom"/>: its own, else the one its piece is placed
    /// in), by the key <see cref="BuildingOf"/> gives; null outdoors. The one way to ask which building a fixture is in.
    /// </summary>
    public string? BuildingOfFixture(World world, Locks.Fixture fixture) =>
        HolderRoom(world, fixture) is var room and >= 0 ? _rooms[room].Key : null;

    /// <summary>
    /// The floor of a bed or cage in the building it is in (<see cref="BuildingOfFixture"/>), as a character held in it has it: the floor
    /// it stores there (<see cref="Locks.Fixture.Floor"/>), else the one at its position; 0 outdoors. The one way to ask a fixture's floor;
    /// never work it out from its position by hand.
    /// </summary>
    public int FloorOfFixture(World world, Locks.Fixture fixture) => HeldFloor(world, fixture, HolderRoom(world, fixture));

    /// <summary>
    /// Whether a character at <paramref name="at"/> stands in the building <paramref name="fixture"/> is in (<see cref="BuildingOfFixture"/>; outdoors
    /// for one in none) on the fixture's floor (<see cref="FloorOfFixture(World, Locks.Fixture)"/>).
    /// </summary>
    internal bool OnFloorOf(World world, Locks.Fixture fixture, Vector3 at)
    {
        int room = HolderRoom(world, fixture);
        if (RoomAt(at) != room) return false;

        return room < 0 || _rooms[room].Volume.FloorAt(at) == HeldFloor(world, fixture, room);
    }

    /// <summary>
    /// The floor of a fixture's object in its own building (its <c>getFloor</c>): the floor it stores there
    /// (<see cref="Locks.Fixture.Floor"/>), else the one at its position (<see cref="FloorAt(string, Vector3)"/>). A piece placed in another
    /// building reads 0 here: ask <see cref="FloorOfFixture(World, Locks.Fixture)"/> (this one is kept for built mods).
    /// </summary>
    public int FloorOfFixture(Locks.Fixture fixture) =>
        fixture.Floor is { } stored && stored.Building == fixture.Building ? stored.Floor : FloorAt(fixture.Building, fixture.Position);

    /// <summary>
    /// The floor of <paramref name="building"/> at <paramref name="at"/> (an object's <c>getFloor</c>); 0 for a building the map does not hold.
    /// </summary>
    public int FloorAt(string building, Vector3 at) => _roomOf.TryGetValue(building, out int r) ? _rooms[r].Volume.FloorAt(at) : 0;

    /// <summary>
    /// The room (<see cref="PlaceAt"/>'s numbering) of the building holding <paramref name="site"/>, found by its parent building rather than its
    /// position (a saved origin can lie under its floor or in a wall, #1811); -1 when it has no parent or the map holds no room for it.
    /// </summary>
    public int RoomOfSite(Construction.BuildSite site) => site.Parent is { } parent ? RoomOfParent(site, parent) : -1;

    /// <summary>
    /// Whether <paramref name="place"/> (<see cref="PlaceAt"/>'s numbering) is the room of the building holding <paramref name="site"/>; true for a
    /// site in a building the map holds no room for. For a site outside any building it is outdoors or the room its position lies in (a roof). A
    /// worker measures to a site's footprint hull, the stand-in for the original's touching its collision, only from its room, as no touching
    /// happens through a wall, and its ring-searched work spot keeps to the room: the terrain beside a house's wall lies within its ground floor's
    /// height limit, and builders built an indoor piece from outside the wall (#2038); a house's ground floor lies within an outdoor site's, and a
    /// corpse carrier walked into a house to feed a furnace standing outside its wall through the wall (#2156).
    /// </summary>
    public bool InRoomOfSite(Construction.BuildSite site, int place)
    {
        bool inside = Construction.SiteReach.InBuilding(site);
        return InRoom(inside, inside ? RoomOfSite(site) : PlaceAt(site.Position), place);
    }

    /// <summary>
    /// Whether <paramref name="at"/> lies in the room of the building holding <paramref name="site"/>, widened by <paramref name="margin"/>; false
    /// when the map holds no room for it.
    /// </summary>
    internal bool NearRoomOfSite(Construction.BuildSite site, Vector3 at, float margin) =>
        RoomOfSite(site) is >= 0 and var room && NearRoom(room, at, margin);

    /// <summary>
    /// Whether <paramref name="at"/> lies in <paramref name="room"/> (<see cref="PlaceAt"/>), widened by <paramref name="margin"/>.
    /// </summary>
    internal bool NearRoom(int room, Vector3 at, float margin) => _rooms[room].Volume.Contains(at, margin);

    /// <summary>
    /// The nearest room (<see cref="PlaceAt"/>) within <paramref name="margin"/> of <paramref name="at"/>, to a quarter of it, the smaller of
    /// two as near (<see cref="InteriorVolume.Within"/>); -1 when there is none.
    /// </summary>
    internal int RoomNear(Vector3 at, float margin)
    {
        const int steps = 4;
        int room = -1, nearest = steps + 1;
        for (int x = CellOf(at.X - margin); x <= CellOf(at.X + margin); x++)
        {
            for (int z = CellOf(at.Z - margin); z <= CellOf(at.Z + margin); z++)
            {
                if (!_roomCells.TryGetValue((x, z), out var list)) continue;

                foreach (int r in list)
                {
                    while (nearest > 1 && NearRoom(r, at, margin * (nearest - 1) / steps)) (room, nearest) = (r, nearest - 1);
                    if (room >= 0 && r != room && _rooms[r].Volume.Within(_rooms[room].Volume) && NearRoom(r, at, margin * nearest / steps)) room = r;
                }
            }
        }

        return room;
    }

    /// <summary>
    /// The rule of <see cref="InRoomOfSite(Construction.BuildSite, int)"/> for a site in the place <paramref name="own"/>, in a building or not.
    /// </summary>
    static bool InRoom(bool inside, int own, int place) => place == own || (inside ? own : place) < 0;

    /// <summary>
    /// <see cref="InRoomOfSite(Construction.BuildSite, int)"/> for a search over many spots: the site's room is looked up once, not per spot.
    /// </summary>
    internal Func<Vector3, bool> InRoomOfSite(Construction.BuildSite site)
    {
        bool inside = Construction.SiteReach.InBuilding(site);
        int own = inside ? RoomOfSite(site) : PlaceAt(site.Position);
        return inside && own < 0 ? static _ => true : spot => InRoom(inside, own, PlaceAt(spot));
    }

    /// <summary>
    /// The height of floor <see cref="Construction.BuildSite.Floor"/> of the building holding <paramref name="site"/> at its X/Z position, or null
    /// when the map holds no room or no floor surface there (used by construction so a ceiling-mounted site targets its own floor rather than the
    /// slab directly above the ceiling).
    /// </summary>
    public float? FloorHeightOf(Construction.BuildSite site)
    {
        int room = RoomOfSite(site);
        if (room < 0) return null;

        return _rooms[room].Volume.HighestFloorUpTo(site.Position.X, site.Position.Z, site.Floor);
    }

    /// <summary>
    /// The height of the highest floor of the building holding <paramref name="site"/> at its X/Z position, on floors up to
    /// <see cref="Construction.BuildSite.Floor"/>, that lies no higher than <paramref name="maxY"/>; null when the map holds no room or no such floor
    /// there. A piece hung high on a wall can carry the number of the floor above it, whose slab is over the piece: the floor below then counts.
    /// </summary>
    public float? FloorHeightUnder(Construction.BuildSite site, float maxY)
    {
        int room = RoomOfSite(site);
        if (room < 0) return null;

        var volume = _rooms[room].Volume;
        for (int floor = site.Floor; floor >= volume.BottomFloor; floor--)
        {
            if (volume.HighestFloorUpTo(site.Position.X, site.Position.Z, floor) is not { } y) return null;
            if (y <= maxY) return y;
        }

        return null;
    }

    /// <summary>
    /// The height of the highest floor of the intact building room containing <paramref name="at"/> that lies no higher than
    /// <paramref name="maxY"/>; null outside any room or without a floor there. Lets dropped items and severed limbs inside a building land on the
    /// building's floor instead of an exterior terrain or map-feature layer poking through the interior.
    /// </summary>
    public float? RoomFloorAt(Vector3 at, float maxY)
    {
        int room = PlaceAt(at);
        if (room < 0) return null;

        var volume = _rooms[room].Volume;
        for (int floor = volume.FloorAt(at); floor >= volume.BottomFloor; floor--)
        {
            if (volume.HighestFloorUpTo(at.X, at.Z, floor) is { } y && y <= maxY) return y;
        }

        return null;
    }

    /// <summary>
    /// Whether the ground point (<paramref name="x"/>, <paramref name="z"/>) lies under or in <paramref name="building"/>'s indoor volume; false for
    /// a building the map does not hold.
    /// </summary>
    public bool Covers(string building, float x, float z) => _roomOf.TryGetValue(building, out int r) && _rooms[r].Volume.ContainsGround(x, z);

    /// <summary>
    /// The key of the building whose indoor volume a ray cast straight down over the ground point (<paramref name="x"/>, <paramref name="z"/>) meets
    /// first, whatever the point's height (<c>UtilityT::isIndoors_forWaypoint</c>, <c>FUN_1409b2ab0</c>, <b>Verified</b>: from 1000 above, collision
    /// group 13, the interior masks): the one with the highest top; null when none lies under it.
    /// </summary>
    internal string? BuildingUnder(float x, float z)
    {
        if (!_roomCells.TryGetValue((CellOf(x), CellOf(z)), out var list)) return null;

        int top = -1;
        foreach (int r in list)
        {
            var volume = _rooms[r].Volume;
            if ((top < 0 || volume.YMax > _rooms[top].Volume.YMax) && volume.ContainsGround(x, z)) top = r;
        }

        return top >= 0 ? _rooms[top].Key : null;
    }

    /// <summary>
    /// Whether the map holds an indoor volume for <paramref name="building"/> (the key of a fixture's building): its <c>isIndoors</c> handle is then
    /// that building, else none.
    /// </summary>
    public bool HasRoom(string building) => _roomOf.ContainsKey(building);

    /// <summary>
    /// Whether <paramref name="at"/> lies in the indoor volume of <paramref name="building"/>, widened by <paramref name="margin"/>
    /// (<see cref="InteriorVolume.Contains"/>); false when the map holds none for it.
    /// </summary>
    public bool InRoomOf(string building, Vector3 at, float margin) =>
        _roomOf.TryGetValue(building, out int room) && _rooms[room].Volume.Contains(at, margin);

    /// <summary>
    /// The <see cref="TownBuilding.Key"/> of the building the character is <see cref="Inside"/>; null outdoors or on top.
    /// </summary>
    public string? BuildingOf(int slot) => Inside(slot) ? _rooms[_place[slot]].Key : null;

    /// <summary>
    /// The key of the building a place (<see cref="PlaceOf"/>) is in.
    /// </summary>
    public string PlaceKey(int place) => _rooms[place].Key;

    /// <summary>
    /// The indoor volume (room index) the character stands in, -1 outdoors or on top of a building.
    /// </summary>
    public int PlaceOf(int slot) => Inside(slot) ? _place[slot] : -1;

    /// <summary>
    /// The building the character is in, on top of it too (room index, -1 outdoors): the original's location (Character slot 59), which standing on
    /// top does not change (the on-top flag is slot 60, read by the sight test only). The medic finder compares it (docs/game/ai-tasks.md "Medic
    /// jobs").
    /// </summary>
    public int LocationOf(int slot) => Known(slot) ? _place[slot] : -1;

    /// <summary>
    /// The <see cref="TownBuilding.Key"/> of the building the character is in, on top of it too (<see cref="LocationOf"/>: Character slot 59,
    /// <c>isIndoors</c>, which standing on a roof keeps); null outdoors.
    /// </summary>
    public string? LocationBuildingOf(int slot) => LocationOf(slot) is var p and >= 0 ? _rooms[p].Key : null;

    /// <summary>
    /// The light level of the character (1 in daylight; see the class remarks).
    /// </summary>
    public float Light(int slot)
    {
        Request(slot);
        return PeekLight(slot);
    }

    /// <summary>
    /// The light level without raising the character's light request (the HUD and the query bound read it, no sight test or stat multiplier does).
    /// </summary>
    public float PeekLight(int slot) => Known(slot) ? _light[slot] : 1;

    /// <summary>
    /// The range a looker sees <paramref name="target"/> to before the view cone (<c>FUN_140857b10</c>, <c>FUN_140852f70</c>, <c>FUN_140851bc0</c>):
    /// 0 when they are in different places (outdoors and inside a building, or two buildings) and neither stands on top; else 500 inside a building
    /// or <paramref name="outdoor"/> (the looker's outdoor sight, race multiplier applied), twice that on top, times lerp(daylight, 0.5, 1); times
    /// lerp(ambient, 0.2 inside or 0.4 outside, 1) and the contrast clamp(target light - looker light + 1, 0, 2), ambient = clamp(mean of both
    /// lights, 0, 1).
    /// </summary>
    public float Range(int looker, int target, float outdoor)
    {
        if (!SharePlace(looker, target)) return 0;
        int lp = Known(looker) ? _place[looker] : -1;
        bool lTop = Known(looker) && _onTop[looker];
        float range = BareRange(looker, outdoor);
        if (lTop) range *= 2;
        float ll = Light(looker), tl = Light(target);
        float contrast = Math.Clamp(tl - ll + 1, 0, 2);
        float ambient = Math.Clamp((tl + ll) * 0.5f, 0, 1);
        float floor = lp >= 0 ? InsideFloor : OutsideFloor;
        return range * (floor + (1 - floor) * ambient) * contrast;
    }

    /// <summary>
    /// The whole sight test of a looker at <paramref name="eye"/>, its cone along its drawn facing as the schedule phase found it (FUN_140852f70
    /// reads the drawn node), on the character in <paramref name="target"/> at <paramref name="at"/>: the view factor
    /// (<see cref="AggroSystem.Visibility"/>, or <see cref="AggroSystem.SneakVisibility"/> with the target's <paramref name="stealth"/> when it
    /// sneaks) within <see cref="Range"/>. A looker of the player's faction has no cone (<see cref="AllRound"/>), except on a sneaker it
    /// contests (<see cref="Contests"/>), which it sees as an NPC does, with the sneaker's stealth less its perception (<see cref="SneakStealth"/>).
    /// </summary>
    public float Sees(int looker, int target, Vector3 eye, Vector3 at, float outdoor, float stealth = -1)
    {
        if (Known(looker) && _player[looker] && !(stealth >= 0 && Contests(looker, target)))
            return AllRound(looker, target, eye, at, outdoor);
        stealth = SneakStealth(looker, target, stealth);
        float range = Range(looker, target, outdoor);
        if (!(range > 0)) return 0;
        // A target crawling or staying low is half as visible (FUN_140852f70: ground posture x0.5, before the sneaking factors).
        float posture = (uint)target < (uint)_count && _low[target] ? 0.5f : 1;
        // a looker made this tick has no facing captured yet: yaw 0 (sin=0, cos=1) until the next schedule phase
        float sinYaw = (uint)looker < (uint)_count ? _facingSin[looker] : 0;
        float cosYaw = (uint)looker < (uint)_count ? _facingCos[looker] : 1;
        return stealth >= 0
            ? AggroSystem.SneakVisibility(eye, sinYaw, cosYaw, at, range, stealth, posture)
            : AggroSystem.Visibility(eye, sinYaw, cosYaw, at, range, posture);
    }

    /// <summary>
    /// Whether the player's character in <paramref name="looker"/> spots the sneaker in <paramref name="target"/> as an NPC spots the player's
    /// (<b>Engine</b>, docs/game/perception.md "Contested sneaking"): the target is of a human faction off the looker's side (multiplayer), or a
    /// code mod marked it (<see cref="CharacterCold.ContestedSneak"/>), and is not of the looker's side (<see cref="AggroSystem.SameSide"/>: the
    /// same human faction, or allied by treaty or coalition). A mark is not weighed against NPC relations: the mod chose it. An NPC looker never
    /// contests: it has the cone anyway.
    /// </summary>
    public bool Contests(int looker, int target)
    {
        if (!Known(looker) || !_player[looker] || !Known(target)) return false;

        var a = _side[looker];
        var b = _side[target];
        bool sameSide = _relations is not null ? AggroSystem.SameSide(_relations, a, b) : a is not null && a == b;
        if (sameSide) return false;

        return _contested[target] || b is not null;
    }

    /// <summary>
    /// The stealth term the looker tests the sneaker in <paramref name="target"/> with (<see cref="Meitou.Simulation.Player.Orders.Stealth"/>,
    /// 0 to 1): for a sneaker it contests (<see cref="Contests"/>) the term less the looker's perception share, at least 0; else
    /// <paramref name="stealth"/> as given (-1: not sneaking). Both the view test and the spot meter's time read it.
    /// </summary>
    public float SneakStealth(int looker, int target, float stealth) =>
        stealth >= 0 && Contests(looker, target) ? MathF.Max(0, stealth - _perception[looker]) : stealth;

    /// <summary>
    /// Character <paramref name="s"/>'s side, mod mark and perception for <see cref="Contests"/> (place pass; its own slot only).
    /// </summary>
    void Contest(World world, int s, CharacterCold? c)
    {
        bool player = c is { IsPlayer: true };
        _side[s] = player ? world.Players.OfCharacter(c) : null;
        _contested[s] = c is { ContestedSneak: true };
        _perception[s] = player ? Math.Clamp(StatGetter.Get(c!, StatsEnumerated.Perception, unmodified: false) * 0.01f, 0, 1) : 0;
    }

    /// <summary>
    /// The places rule of the sight test (<c>FUN_140857b10</c>): looker and target share a place (outdoors, or one building), or either stands on
    /// top.
    /// </summary>
    internal bool SharePlace(int looker, int target)
    {
        int lp = Known(looker) ? _place[looker] : -1, tp = Known(target) ? _place[target] : -1;
        bool lTop = Known(looker) && _onTop[looker], tTop = Known(target) && _onTop[target];
        return lp == tp || lTop || tTop;
    }

    /// <summary>
    /// The looker's sight range R (<c>FUN_140851bc0</c>): 500 inside a building, else <paramref name="outdoor"/> (race multiplier and weather
    /// applied), times lerp(daylight, 0.5, 1).
    /// </summary>
    float BareRange(int looker, float outdoor) => (Inside(looker) ? IndoorSight : outdoor) * (0.5f + 0.5f * Daylight);

    /// <summary>
    /// The looker's sight range R (<see cref="BareRange"/>): twice it bounds a squad's shared sightings (<c>FUN_140857b10</c>).
    /// </summary>
    public float SightRange(int looker, float outdoor) => BareRange(looker, outdoor);

    /// <summary>
    /// The sight test of a looker of the player's faction (<c>FUN_140857b10</c>, <b>Verified</b> in the running original: the view-cone test
    /// <c>FUN_140852f70</c> runs only for a looker whose faction has no player flag, <c>+0x250</c>): seen (1) when they share a place
    /// (<see cref="SharePlace"/>) and the target is within R (<see cref="BareRange"/>, 3D); no cone, light, posture, on-top or stealth factor. A
    /// sneaker still has to fill the looker's spot meter, and the sight ray still ends the test (<see cref="SightRay"/>).
    /// </summary>
    float AllRound(int looker, int target, Vector3 eye, Vector3 at, float outdoor)
    {
        if (!SharePlace(looker, target)) return 0;
        float range = BareRange(looker, outdoor);
        return Vector3.DistanceSquared(eye, at) <= range * range ? 1 : 0;
    }
}
