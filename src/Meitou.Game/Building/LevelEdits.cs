using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Simulation.Saving;

namespace Meitou.Game.Building;

/// <summary>
/// What the level editor changed in the level data (docs/game/level-editor.md): buildings it placed and level-data buildings it cleared, by key.
/// <see cref="Save"/> writes them as the zone files of a mod's <c>leveldata/</c> folder; nothing of the original's files is touched.
/// </summary>
public sealed class LevelEdits
{
    /// <summary>
    /// The mod the editor saves into, a folder of <c>mods/</c> made by Meitou (Meitou's choice; the original saves into a mod picked from the active
    /// ones).
    /// </summary>
    public const string ModName = "Meitou Level Editor";

    /// <summary>
    /// A file in the mod folder that marks it as Meitou's: a folder of that name without it is someone else's and is never written.
    /// </summary>
    public const string MarkerFile = "meitou-level-editor.txt";

    /// <summary>
    /// The buildings the editor placed this session, by placement key.
    /// </summary>
    readonly Dictionary<string, BuildingPlacement> _added = new(StringComparer.Ordinal);
    /// <summary>
    /// The level-data buildings the editor cleared, by placement key.
    /// </summary>
    readonly Dictionary<string, BuildingPlacement> _cleared = new(StringComparer.Ordinal);
    /// <summary>
    /// The level-data buildings the editor moved within their zone, by placement key: where the level data had it before the first move, and where
    /// it stands now (same instance id and state).
    /// </summary>
    readonly Dictionary<string, (BuildingPlacement Before, BuildingPlacement Now)> _moved = new(StringComparer.Ordinal);
    /// <summary>
    /// The level buildings whose state "Fix stuff" repaired, by placement key: the floor they stand on and whether they are outside
    /// (docs/game/level-editor.md "Fix stuff").
    /// </summary>
    readonly Dictionary<string, FixedState> _states = new(StringComparer.Ordinal);
    /// <summary>
    /// The level buildings the editor gave other layouts, by placement key (docs/game/interior-editor.md); one placed here has them in its
    /// placement.
    /// </summary>
    readonly Dictionary<string, LaidLayouts> _laid = new(StringComparer.Ordinal);
    /// <summary>
    /// Per zone, the number the next placed building's instance id takes (above the zone's highest <c>nextId</c>).
    /// </summary>
    readonly Dictionary<ZoneCoordinate, int> _nextId = [];

    /// <summary>
    /// The buildings the editor placed.
    /// </summary>
    public IReadOnlyCollection<BuildingPlacement> Added => _added.Values;
    /// <summary>
    /// The level-data buildings the editor cleared.
    /// </summary>
    public IReadOnlyCollection<BuildingPlacement> Cleared => _cleared.Values;
    /// <summary>
    /// The level-data buildings the editor moved, where they stand now.
    /// </summary>
    public IEnumerable<BuildingPlacement> Moved => _moved.Values.Select(m => m.Now);
    /// <summary>
    /// The level-data buildings the editor moved: where each stood before its first move, and where it stands now.
    /// </summary>
    public IReadOnlyCollection<(BuildingPlacement Before, BuildingPlacement Now)> MovedEntries => _moved.Values;
    /// <summary>
    /// Whether the level-data building with this key was cleared.
    /// </summary>
    public bool IsCleared(string key) => _cleared.ContainsKey(key);
    /// <summary>
    /// Whether the building of this key was placed in this session.
    /// </summary>
    public bool IsAdded(string key) => _added.ContainsKey(key);
    /// <summary>
    /// Whether the level-data building of this key was moved in this session.
    /// </summary>
    public bool IsMoved(string key) => _moved.ContainsKey(key);
    /// <summary>
    /// Whether nothing was placed, cleared, moved, repaired or given other layouts.
    /// </summary>
    public bool IsEmpty => _added.Count == 0 && _cleared.Count == 0 && _moved.Count == 0 && _states.Count == 0 && _laid.Count == 0;
    /// <summary>
    /// The repaired states.
    /// </summary>
    public IReadOnlyCollection<FixedState> FixedStates => _states.Values;

    /// <summary>
    /// A new building at <paramref name="position"/> (absolute height): its instance id is <c>&lt;n&gt;-zone&lt;x&gt;.&lt;z&gt;-INGAME</c>, n
    /// counting on from the zone's highest <c>nextId</c> (the original's form for an id made in game, docs/formats/zones.md "Placement keys"), its
    /// state id the instance id with <c>-S23</c>.
    /// </summary>
    public BuildingPlacement Add(string record, Vector3 position, Quaternion rotation, float ground, WorldLevelData levels,
        string? interiorLayout = null, string? exteriorLayout = null) =>
        Add(record, position, rotation, ground, levels, interiorLayout, exteriorLayout, idTaken: null);

    /// <summary>
    /// A new building at <paramref name="position"/> (absolute height), skipping ids already in the zone's level data or flagged by
    /// <paramref name="idTaken"/> (existing player sites in a loaded save).
    /// </summary>
    public BuildingPlacement Add(string record, Vector3 position, Quaternion rotation, float ground, WorldLevelData levels,
        string? interiorLayout, string? exteriorLayout, Func<string, bool>? idTaken)
    {
        var zone = WorldLayout.ZoneOf(position.X, position.Z);
        int n = _nextId.TryGetValue(zone, out int next) ? next : levels.ZoneInfo.TryGetValue(zone, out var info) ? info.NextId : 1;
        string id;
        do id = $"{n++}-zone{zone.X}.{zone.Y}-INGAME";
        while (levels.Zones.TryGetValue(zone, out var db) && db.Records.Values.Any(r => r.Instances.ContainsKey(id))
            || idTaken is not null && idTaken(id));
        _nextId[zone] = n;
        var at = new Vector3(position.X, position.Y - ground, position.Z);
        var placement = new BuildingPlacement(zone, id, record, at, rotation, StateIdOf(id), position.Y)
        {
            InteriorLayout = interiorLayout,
            ExteriorLayout = exteriorLayout,
        };
        _added[placement.Key] = placement;
        return placement;
    }

    /// <summary>
    /// Clears a building: one placed here is forgotten (true), a level-data one is noted for the save (false). Null when it was cleared already.
    /// </summary>
    public bool? Clear(BuildingPlacement placement)
    {
        if (_added.Remove(placement.Key)) return true;
        return _cleared.TryAdd(placement.Key, placement) ? false : null;
    }

    /// <summary>
    /// Moves a building within its zone to <paramref name="now"/>: one placed here takes the new transform, a level-data one is noted with where it
    /// stood before its first move (<paramref name="before"/>).
    /// </summary>
    public void Move(BuildingPlacement before, BuildingPlacement now)
    {
        if (_added.ContainsKey(now.Key))
        {
            _added[now.Key] = now;
            return;
        }

        _moved[now.Key] = (_moved.TryGetValue(now.Key, out var earlier) ? earlier.Before : before, now);
    }

    /// <summary>
    /// Forgets the move of a level-data building (REVERT, or a cross-zone move that clears it): where the level data had it before, null when it
    /// was not moved.
    /// </summary>
    public BuildingPlacement? Unmove(string key) => _moved.Remove(key, out var moved) ? moved.Before : null;

    /// <summary>
    /// Notes a repaired state (a building repaired twice keeps what it had before the first, and the house the first gave it).
    /// </summary>
    public void FixState(FixedState state)
    {
        if (_states.TryGetValue(state.Key, out var earlier))
            state = state with { Before = earlier.Before, Now = state.Now with { House = state.Now.House ?? earlier.Now.House } };
        _states[state.Key] = state;
    }

    /// <summary>
    /// The repair of the building of <paramref name="key"/>, null when its state was not repaired.
    /// </summary>
    public FixedState? RepairOf(string key) => _states.GetValueOrDefault(key);

    /// <summary>
    /// Notes the layouts a building has now (what it had before stays the first edit's).
    /// </summary>
    internal void Lay(LaidLayouts laid)
    {
        if (_added.TryGetValue(laid.Key, out var placed))
        {
            _added[laid.Key] = placed with { InteriorLayout = laid.Interior, ExteriorLayout = laid.Exterior };
            return;
        }

        if (_laid.TryGetValue(laid.Key, out var earlier)) laid = laid with { InteriorBefore = earlier.InteriorBefore, ExteriorBefore = earlier.ExteriorBefore };
        _laid[laid.Key] = laid;
    }

    /// <summary>
    /// The level buildings with other layouts.
    /// </summary>
    internal IReadOnlyDictionary<string, LaidLayouts> Laid => _laid;

    /// <summary>
    /// Another world came: its buildings with other layouts take the old one's place (<see cref="Forget"/> leaves them alone).
    /// </summary>
    internal void ReplaceLaid(IEnumerable<LaidLayouts> laid)
    {
        _laid.Clear();
        foreach (var l in laid) _laid[l.Key] = l;
    }

    /// <summary>
    /// The zone file that gives a building's state other layouts; its other fields stay.
    /// </summary>
    internal static FcsFile LayoutFile(string stateId, string interior, string exterior)
    {
        var data = new FcsFile { FileType = FcsFileType.V15 };
        var state = new FcsRecord { Type = (int)FcsRecordType.GamestateBuilding, Name = "0", StringId = stateId };
        PutLayouts(state, interior, exterior);
        data.Records.Add(state);
        return data;
    }

    /// <summary>
    /// Puts layout names into a state record.
    /// </summary>
    static void PutLayouts(FcsRecord state, string interior, string exterior)
    {
        state.Strings[ResidentRuins.InteriorKey] = interior;
        state.Strings[ResidentRuins.ExteriorKey] = exterior;
    }

    /// <summary>
    /// The states a zone file of a game save gives other layouts, by state id: its state records that are no whole building's and name them.
    /// </summary>
    internal static List<(string StateId, string Interior, string Exterior)> ReadLaid(byte[] bytes) =>
    [
        .. PatchedStates(bytes)
            .Where(r => r.Strings.ContainsKey(ResidentRuins.InteriorKey))
            .Select(r => (r.StringId, r.Strings[ResidentRuins.InteriorKey], r.Strings.GetValueOrDefault(ResidentRuins.ExteriorKey, ""))),
    ];

    /// <summary>
    /// The state records of a zone file of a game save that patch a level building's state; none when the file does not read.
    /// </summary>
    static List<FcsRecord> PatchedStates(byte[] bytes)
    {
        try
        {
            return [.. LevelFile.Read(bytes).Data.Records.Where(r => r.Type == (int)FcsRecordType.GamestateBuilding && !IsWhole(r))];
        }
        catch (Exception e) when (e is FcsFormatException or EndOfStreamException or InvalidDataException)
        {
            return [];
        }
    }

    /// <summary>
    /// The zone file that gives a building's state <paramref name="now"/>'s floor, outside flag and house; its other fields stay (a later layer's
    /// record merges field by field).
    /// </summary>
    public static FcsFile StateFile(string stateId, StateRepair now)
    {
        var data = new FcsFile { FileType = FcsFileType.V15 };
        data.Records.Add(StatePatch(stateId, now));
        return data;
    }

    /// <summary>
    /// The state record of <see cref="StateFile"/>.
    /// </summary>
    static FcsRecord StatePatch(string stateId, StateRepair now)
    {
        var state = new FcsRecord { Type = (int)FcsRecordType.GamestateBuilding, Name = "0", StringId = stateId };
        Patch(state, now);
        return state;
    }

    /// <summary>
    /// Puts a repair's fields into a state record: its house too when the repair gave (or takes back) one.
    /// </summary>
    static void Patch(FcsRecord state, StateRepair now)
    {
        state.Ints["floornum"] = now.Floor;
        state.Ints["flags"] = now.Flags;
        if (now.House is not { } house) return;

        state.Bools["is inside building"] = !house.IsNull;
        house.Write(state, "isInsideBuilding");
    }

    /// <summary>
    /// Drops every edit (a new world or level data) but the layouts, which <see cref="ReplaceLaid"/> replaces.
    /// </summary>
    public void Forget()
    {
        _states.Clear();
        _added.Clear();
        _cleared.Clear();
        _moved.Clear();
        _nextId.Clear();
    }

    /// <summary>
    /// The zone file that adds <paramref name="placement"/> to the level data, as the saved mod holds it (<see cref="Save"/>): its state and its
    /// building-list entry. Merged into the running world's level data with <see cref="WorldLevelData.ApplyEdit"/>, the building is then a level
    /// building like one read at load.
    /// </summary>
    public static FcsFile PlacedFile(BuildingPlacement placement, string recordName) => EditFile(placement, recordName, null, cleared: false);

    /// <summary>
    /// <see cref="PlacedFile(BuildingPlacement, string)"/> with the state of a finished, switched-on building of its record in
    /// <paramref name="db"/> (<see cref="State"/>).
    /// </summary>
    internal static FcsFile PlacedFile(BuildingPlacement placement, string recordName, GameDatabase? db) =>
        EditFile(placement, recordName, db, cleared: false);

    /// <summary>
    /// The zone file that clears <paramref name="placement"/>: an entry of its id with no target, which empties the instance of the layers before.
    /// </summary>
    public static FcsFile ClearedFile(BuildingPlacement placement) => EditFile(placement, "", null, cleared: true);

    /// <summary>
    /// The zone file that puts a level building cleared earlier back (its state record was never taken out of the zone).
    /// </summary>
    public static FcsFile RestoredFile(BuildingPlacement placement) => EditFile(placement, "", null, cleared: false, withState: false);

    /// <summary>
    /// The zone file that stands a level building at another transform in its zone: its building-list entry again (same id, target and state) at
    /// the new position and rotation; its state record stays the level data's.
    /// </summary>
    public static FcsFile MovedFile(BuildingPlacement placement) => EditFile(placement, "", null, cleared: false, withState: false);

    /// <summary>
    /// A zone file with the building list entry of <paramref name="p"/>: no target when <paramref name="cleared"/>, else its building with its state
    /// id (and, with <paramref name="withState"/>, its state record, whose record <paramref name="db"/> finds).
    /// </summary>
    static FcsFile EditFile(BuildingPlacement p, string recordName, GameDatabase? db, bool cleared, bool withState = true)
    {
        var data = new FcsFile { FileType = FcsFileType.V15 };
        var list = new FcsRecord { Type = (int)FcsRecordType.InstanceCollection, Name = "0", StringId = WorldLevelData.BuildingListId };
        data.Records.Add(list);
        var instance = new FcsInstance { Id = p.InstanceId, Target = cleared ? "" : p.BuildingId, Position = p.Position, Rotation = p.Rotation };
        if (!cleared)
        {
            if (p.StateId is { } stateId) instance.States.Add(stateId);
            if (withState) data.Records.Insert(0, State(p, recordName, db));
        }
        list.Instances.Add(instance);
        return data;
    }

    /// <summary>
    /// The GAMESTATE_BUILDING state id of an instance: the instance id with <c>-S</c> and the record type in hex.
    /// </summary>
    static string StateIdOf(string instance)
    {
        string type = ((int)FcsRecordType.GamestateBuilding).ToString("x", System.Globalization.CultureInfo.InvariantCulture);
        return instance + "-S" + type;
    }

    /// <summary>
    /// Writes one <c>zone.X.Y.zone</c> per zone with an edit into <paramref name="folder"/> (the mod's <c>leveldata/</c>), merged over what the
    /// mod has there: a placed building is a <c>0-buildinglist</c> entry with its GAMESTATE_BUILDING state, a cleared one an entry of the
    /// same id with no target (the merge rule that removes an instance, docs/formats/zones.md). The zone's slot list
    /// (<see cref="ZoneLevelInfo.Slots"/>) is written as the trailer, because a layer without one empties it. Returns the zones written.
    /// </summary>
    public IReadOnlyList<ZoneCoordinate> Save(string folder, WorldLevelData levels, Func<string, string> recordName) =>
        Save(folder, levels, recordName, null, new LevelModFiles());

    /// <summary>
    /// <see cref="Save(string, WorldLevelData, Func{string, string})"/> with the states of finished, switched-on buildings of their records in
    /// <paramref name="db"/> (<see cref="State"/>), over what the mod had before the saves <paramref name="files"/> knows; a zone one of them wrote
    /// is written again when its edits were taken back since.
    /// </summary>
    internal IReadOnlyList<ZoneCoordinate> Save(string folder, WorldLevelData levels, Func<string, string> recordName, GameDatabase? db,
        LevelModFiles files)
    {
        Directory.CreateDirectory(folder);
        List<ZoneCoordinate> zones = [.. EditedZones().Union(files.ZonesIn(folder))];
        foreach (var zone in zones)
        {
            string path = Path.Combine(folder, zone.FileName);
            var data = files.Under(path) ?? new FcsFile { FileType = FcsFileType.V15 };
            files.Write(path, ZoneBytes(zone, data, levels, recordName, db, EditedLayouts.BaseName));
        }

        return zones;
    }

    /// <summary>
    /// The session's edits as one zone file per edited zone, in the saved mod's form but without an earlier file to merge over: what a game save
    /// stores (docs/game/level-editor.md "In the game save").
    /// </summary>
    public SortedDictionary<ZoneCoordinate, byte[]> Snapshot(WorldLevelData levels, Func<string, string> recordName) =>
        Snapshot(levels, recordName, null, layoutName: name => name);

    /// <summary>
    /// <see cref="Snapshot(WorldLevelData, Func{string, string})"/> with the states of finished, switched-on buildings of their records in
    /// <paramref name="db"/> (<see cref="State"/>); <paramref name="layoutName"/> gives the name a building's layout has in the files.
    /// </summary>
    internal SortedDictionary<ZoneCoordinate, byte[]> Snapshot(WorldLevelData levels, Func<string, string> recordName, GameDatabase? db,
        Func<string, string> layoutName)
    {
        var order = Comparer<ZoneCoordinate>.Create((a, b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y));
        var files = new SortedDictionary<ZoneCoordinate, byte[]>(order);
        foreach (var zone in EditedZones())
            files[zone] = ZoneBytes(zone, new FcsFile { FileType = FcsFileType.V15 }, levels, recordName, db, layoutName);

        return files;
    }

    /// <summary>
    /// The zones with an edit, by row, then column.
    /// </summary>
    List<ZoneCoordinate> EditedZones() =>
    [
        .. _added.Values.Concat(_cleared.Values).Concat(Moved).Select(p => p.Zone)
            .Concat(_states.Values.Select(s => s.Zone))
            .Concat(_laid.Values.Select(l => l.Zone))
            .Distinct()
            .OrderBy(z => z.Y)
            .ThenBy(z => z.X),
    ];

    /// <summary>
    /// A zone's file: <paramref name="data"/> with the zone's cleared entries and placed buildings (with their states) put in, the building list
    /// last, the next id raised past the edits', and the zone's slot list as the trailer. <paramref name="layoutName"/> gives the name a building's
    /// layout has in the file.
    /// </summary>
    byte[] ZoneBytes(ZoneCoordinate zone, FcsFile data, WorldLevelData levels, Func<string, string> recordName, GameDatabase? db,
        Func<string, string> layoutName)
    {
        var list = data.Records.FirstOrDefault(r => r.StringId == WorldLevelData.BuildingListId);
        if (list is null)
        {
            list = new FcsRecord { Type = (int)FcsRecordType.InstanceCollection, Name = "0", StringId = WorldLevelData.BuildingListId };
            data.Records.Add(list);
        }
        foreach (var p in _cleared.Values.Where(p => p.Zone == zone))
        {
            Put(list, new FcsInstance { Id = p.InstanceId, Target = "", Position = p.Position, Rotation = p.Rotation });
            if (p.StateId is { } state) data.Records.RemoveAll(r => r.StringId == state);
        }
        foreach (var p in Moved.Where(p => p.Zone == zone))
        {
            var moved = new FcsInstance { Id = p.InstanceId, Target = p.BuildingId, Position = p.Position, Rotation = p.Rotation };
            if (p.StateId is { } state) moved.States.Add(state);
            Put(list, moved);
        }
        foreach (var p in _added.Values.Where(p => p.Zone == zone))
        {
            var instance = new FcsInstance { Id = p.InstanceId, Target = p.BuildingId, Position = p.Position, Rotation = p.Rotation };
            instance.States.Add(p.StateId!);
            Put(list, instance);
            data.Records.RemoveAll(r => r.StringId == p.StateId);
            var named = p with { InteriorLayout = NameIn(p.InteriorLayout), ExteriorLayout = NameIn(p.ExteriorLayout) };
            data.Records.Insert(data.Records.IndexOf(list), State(named, recordName(p.BuildingId), db));
        }

        foreach (var fixedState in _states.Values.Where(s => s.Zone == zone)) PutState(data, fixedState);
        foreach (var laid in _laid.Values.Where(l => l.Zone == zone && !_cleared.ContainsKey(l.Key)))
            PutLayouts(StateIn(data, laid.StateId), layoutName(laid.Interior), layoutName(laid.Exterior));

        // The building list stays the last record, as in the game's files.
        data.Records.Remove(list);
        data.Records.Add(list);
        foreach (var r in data.Records) if (r.ByteSize == 0) r.ByteSize = 1;   // the writer then puts the real size
        int highest = _nextId.GetValueOrDefault(zone);
        data.NextId = Math.Max(data.NextId, Math.Max(highest, levels.ZoneInfo.TryGetValue(zone, out var info) ? info.NextId : 0));
        using var stream = new MemoryStream();
        FcsWriter.Write(data, stream);
        using var w = new BinaryWriter(stream, FcsReader.Encoding, leaveOpen: true);
        var slots = levels.ZoneInfo.TryGetValue(zone, out var zoneInfo) ? zoneInfo.Slots : [];
        w.Write(slots.Count);
        foreach (int slot in slots) w.Write(slot);
        w.Flush();
        return stream.ToArray();

        string? NameIn(string? name) => name is null ? null : layoutName(name);
    }

    /// <summary>
    /// Puts a repaired state into a zone's file.
    /// </summary>
    static void PutState(FcsFile data, FixedState state) => Patch(StateIn(data, state.StateId), state.Now);

    /// <summary>
    /// The state record a zone's file has (a building placed here, an earlier save), else a new one at its start for the fields that change.
    /// </summary>
    static FcsRecord StateIn(FcsFile data, string stateId)
    {
        if (data.Records.FirstOrDefault(r => r.StringId == stateId) is { } known) return known;

        var state = new FcsRecord { Type = (int)FcsRecordType.GamestateBuilding, Name = "0", StringId = stateId };
        data.Records.Insert(0, state);
        return state;
    }

    /// <summary>
    /// Whether a zone file's state record is a placed building's whole state, not a repair of two fields.
    /// </summary>
    static bool IsWhole(FcsRecord state) => state.Bools.TryGetValue("is complete", out _);

    /// <summary>
    /// The states a zone file of a game save repairs: its state records with flags that are no whole building's (<see cref="StatePatch"/> writes no
    /// <c>is complete</c>), and a placed building's that names a house, by state id.
    /// </summary>
    public static List<(string StateId, StateRepair Repair)> ReadFixedStates(byte[] bytes)
    {
        try
        {
            return
            [
                .. LevelFile.Read(bytes).Data.Records
                    .Where(r => r.Type == (int)FcsRecordType.GamestateBuilding && (!IsWhole(r) && r.Ints.ContainsKey("flags") || HouseOf(r) is not null))
                    .Select(r => (r.StringId, new StateRepair(r.Ints.GetValueOrDefault("floornum"), r.Ints.GetValueOrDefault("flags"), HouseOf(r)))),
            ];
        }
        catch (Exception e) when (e is FcsFormatException or EndOfStreamException or InvalidDataException)
        {
            return [];
        }
    }

    /// <summary>
    /// The house a state record names (<c>isInsideBuilding</c>), null when it names none.
    /// </summary>
    static Hand? HouseOf(FcsRecord state) => Hand.Read(state, "isInsideBuilding") is { IsNull: false } house ? house : null;

    /// <summary>
    /// Puts the instance into the building list, replacing one of the same id.
    /// </summary>
    static void Put(FcsRecord list, FcsInstance instance)
    {
        list.Instances.RemoveAll(i => i.Id == instance.Id);
        list.Instances.Add(instance);
    }

    /// <summary>
    /// The buildings a zone file made by <see cref="Snapshot"/> places and the keys of those it clears (<see cref="ReadEdits"/> without the moves).
    /// </summary>
    public static (List<BuildingPlacement> Placed, List<string> ClearedKeys) ReadSnapshot(ZoneCoordinate zone, byte[] bytes)
    {
        var (placed, clearedKeys, _) = ReadEdits(zone, bytes);
        return (placed, clearedKeys);
    }

    /// <summary>
    /// Reads a zone file made by <see cref="Snapshot"/>: the buildings it places (with the height from their state), the keys of the level
    /// buildings it clears and the level buildings it moves (an entry whose state the file does not hold: the level data keeps it). A file that does
    /// not read gives nothing.
    /// </summary>
    public static (List<BuildingPlacement> Placed, List<string> ClearedKeys, List<BuildingPlacement> Moved) ReadEdits(ZoneCoordinate zone,
        byte[] bytes)
    {
        var placed = new List<BuildingPlacement>();
        var clearedKeys = new List<string>();
        var moved = new List<BuildingPlacement>();
        FcsFile data;
        try
        {
            data = LevelFile.Read(bytes).Data;
        }
        catch (Exception e) when (e is FcsFormatException or EndOfStreamException or InvalidDataException)
        {
            return (placed, clearedKeys, moved);
        }
        var states = data.Records.ToDictionary(r => r.StringId, StringComparer.Ordinal);
        foreach (var list in data.Records.Where(r => r.StringId == WorldLevelData.BuildingListId))
            foreach (var i in list.Instances)
            {
                if (i.Target.Length == 0)
                {
                    clearedKeys.Add(BuildingKey.Of(zone, i.Id));
                    continue;
                }
                string? stateId = i.States.FirstOrDefault();
                if (stateId is null || !states.TryGetValue(stateId, out var whole) || !IsWhole(whole))
                {
                    moved.Add(new BuildingPlacement(zone, i.Id, i.Target, i.Position, i.Rotation, stateId, null));
                    continue;
                }

                float? worldY = stateId is not null && states.TryGetValue(stateId, out var state)
                    && state.Floats.TryGetValue("world Y pos", out float y) ? y : null;
                string? interior = stateId is not null && states.TryGetValue(stateId, out var layoutState)
                    && layoutState.Strings.TryGetValue("interior layout name", out string? il) && il.Length > 0 ? il : null;
                string? exterior = stateId is not null && states.TryGetValue(stateId, out var layoutState2)
                    && layoutState2.Strings.TryGetValue("exterior layout name", out string? el) && el.Length > 0 ? el : null;
                placed.Add(new BuildingPlacement(zone, i.Id, i.Target, i.Position, i.Rotation, stateId, worldY)
                {
                    InteriorLayout = interior,
                    ExteriorLayout = exterior,
                });
            }
        return (placed, clearedKeys, moved);
    }

    /// <summary>
    /// Takes a building read from a game save back among the session's edits (the level data and the world are told by the host), so the next save
    /// and Save Mod hold it again.
    /// </summary>
    public void Restore(BuildingPlacement placement)
    {
        _added[placement.Key] = placement;
        int dash = placement.InstanceId.IndexOf('-');
        if (dash > 0 && int.TryParse(placement.InstanceId.AsSpan(0, dash), out int n))
            _nextId[placement.Zone] = Math.Max(_nextId.GetValueOrDefault(placement.Zone), n + 1);
    }

    /// <summary>
    /// The placed building's state: complete, not destroyed, its absolute height (the keys a level building's state carries; the full set a save
    /// writes is in docs/formats/zones.md). With its record in <paramref name="db"/>, also the construction and power keys of a finished building
    /// switched on (<see cref="InteriorSave.WriteFinished"/>), as the original's editor makes it live: a generator placed in a town whose zone the
    /// save holds takes its switch and health from them (docs/game/level-editor.md "Simulation side").
    /// </summary>
    static FcsRecord State(BuildingPlacement p, string name, GameDatabase? db)
    {
        var state = new FcsRecord { Type = (int)FcsRecordType.GamestateBuilding, Name = "0", StringId = p.StateId! };
        state.Bools["is complete"] = true;
        state.Bools["destroyed"] = false;
        state.Floats["world Y pos"] = p.WorldY ?? p.Position.Y;
        state.Ints["version"] = 270;
        state.Ints["floornum"] = 0;
        state.Ints["flags"] = 1;   // bit 0: outside
        state.Strings["name"] = name;
        if (db?.Find(p.BuildingId) is { } record) InteriorSave.WriteFinished(state, db, record);

        // The layouts the player (or the agent-playtest place-building command) chose: the keys a level building's state
        // carries (docs/formats/zones.md).
        if (p.InteriorLayout is { Length: > 0 } interior) state.Strings["interior layout name"] = interior;
        if (p.ExteriorLayout is { Length: > 0 } exterior) state.Strings["exterior layout name"] = exterior;
        return state;
    }
}

/// <summary>
/// The layouts the level editor gave a level building, and those its state named before.
/// </summary>
internal sealed record LaidLayouts(string Key, ZoneCoordinate Zone, string StateId, string InteriorBefore, string ExteriorBefore, string Interior,
    string Exterior);

/// <summary>
/// What "Fix stuff" sets in a building's state: the floor it stands on, its <c>flags</c> and, for furniture that named no building, the handle of the
/// one it stands in (null: left as it is; the null handle: none again).
/// </summary>
public readonly record struct StateRepair(int Floor, int Flags, Hand? House = null);

/// <summary>
/// A level building's state repaired by "Fix stuff": what it had before and has now.
/// </summary>
public sealed record FixedState(string Key, ZoneCoordinate Zone, string StateId, StateRepair Before, StateRepair Now);
