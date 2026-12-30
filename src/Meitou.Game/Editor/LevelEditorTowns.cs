using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Ui;
using Meitou.Data.World;
using Meitou.Game.Building;
using Meitou.Simulation;
using Meitou.Simulation.Population;

namespace Meitou.Game.Editor;

/// <summary>
/// The level editor's Town Placement (docs/game/level-editor.md "Town placement"): towns placed, moved and deleted. The edits stand in the level
/// data and in the running world's list of towns; the buildings round them go to the town that holds them now.
/// </summary>
sealed class LevelEditorTowns(GameHost host, LevelEditorHost editor)
{
    #region The list

    /// <summary>
    /// The colour of a town that stands nowhere yet (the original's).
    /// </summary>
    const string Unplaced = "#ff6060";

    /// <summary>
    /// The level data of the running game.
    /// </summary>
    WorldLevelData? Levels => host.SaveLevels;

    /// <summary>
    /// The list window's lines, by name: each TOWN that can be placed, one that stands nowhere in red, one that can stand more than once with how
    /// often it does. Nests, null towns and the versions a world state brings are not listed.
    /// </summary>
    internal List<UiListItem> Lines()
    {
        if (host.Scene.Database is not { } db || Levels is not { } levels) return [];

        var counts = levels.Towns().CountBy(t => t.TownId).ToDictionary(StringComparer.Ordinal);
        return
        [
            .. db.OfType(FcsRecordType.Town)
                .Where(IsListed)
                .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(r => r.StringId, StringComparer.Ordinal)
                .Select(r => new UiListItem(r.StringId, LineOf(r, counts.GetValueOrDefault(r.StringId)))),
        ];
    }

    /// <summary>
    /// Whether the list has a TOWN record.
    /// </summary>
    static bool IsListed(GameRecord town) =>
        TypeOf(town) is not (TownType.Nest or TownType.Null) && town.GetReferences("world state").Count == 0;

    /// <summary>
    /// A town's line, standing <paramref name="count"/> times on the map.
    /// </summary>
    static string LineOf(GameRecord town, int count)
    {
        if (count == 0) return Unplaced + town.Name;

        return IsUnique(town) ? town.Name : $"{town.Name}  [{count}]";
    }

    /// <summary>
    /// A TOWN's type.
    /// </summary>
    static TownType TypeOf(GameRecord town) => (TownType)town.GetInt("type");

    /// <summary>
    /// A town of the type TOWN stands once: placing it again moves it.
    /// </summary>
    static bool IsUnique(GameRecord town) => TypeOf(town) == TownType.Town;

    #endregion

    #region The held town

    /// <summary>
    /// How far from the camera a town in view is the one that is moved (the original's bound).
    /// </summary>
    const float ViewReach = 10_000;

    /// <summary>
    /// How far past the picture's edges a town still counts as in view, as a share of the picture (the original's).
    /// </summary>
    const float ViewMargin = 0.2f;

    /// <summary>
    /// The town that a click moves; null when it makes a new one.
    /// </summary>
    TownPlacement? _held;

    /// <summary>
    /// Takes the record picked in the list: the town of it that stands already is held, when there can be only one or one is in view.
    /// </summary>
    internal void Take(string record)
    {
        _held = null;
        if (Levels is not { } levels || host.Scene.Database?.Find(record) is not { } town) return;

        var placed = levels.Towns().Where(t => t.TownId == record);
        _held = IsUnique(town) ? placed.FirstOrDefault() : placed.FirstOrDefault(t => InView(t.Position));
    }

    /// <summary>
    /// Lets go of the town held: it stays where it was.
    /// </summary>
    internal void Drop() => _held = null;

    /// <summary>
    /// Whether a place is near the camera and in the picture or just beside it.
    /// </summary>
    bool InView(Vector3 at)
    {
        var player = host.Player;
        if (Vector3.DistanceSquared(at, player.Eye) >= ViewReach * ViewReach || player.Project(at) is not { } pixel) return false;

        float x = pixel.X / player.Width, y = pixel.Y / player.Height;
        return x > -ViewMargin && x < 1 + ViewMargin && y > -ViewMargin && y < 1 + ViewMargin;
    }

    /// <summary>
    /// Where the town of a record stands, for the camera; null when it stands nowhere.
    /// </summary>
    internal Vector3? PlaceOf(string record) => Levels?.Towns().FirstOrDefault(t => t.TownId == record)?.Position;

    /// <summary>
    /// The marker's mesh and how high over the ground it hangs (the original's).
    /// </summary>
    const string MarkerMesh = "athene.mesh";

    /// <summary>
    /// See <see cref="MarkerMesh"/>.
    /// </summary>
    const float MarkerHeight = 80;

    /// <summary>
    /// The marker of the held record, standing at the origin.
    /// </summary>
    internal IReadOnlyList<PlacedMesh> Marker(string record) =>
        host.Scene.Database?.Find(record) is { } town
            ? [new PlacedMesh(MarkerMesh, Matrix4x4.CreateTranslation(0, MarkerHeight, 0), town, town, "town-marker", PlacedKind.MapFeature)]
            : [];

    #endregion

    #region Placing

    /// <summary>
    /// The edits of this world.
    /// </summary>
    readonly LevelTownEdits _edits = new();

    /// <summary>
    /// The town each building was given to since the world came, by building key (null: none): the simulation follows a tick later.
    /// </summary>
    readonly Dictionary<string, string?> _givenTo = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether a town was edited in this world.
    /// </summary>
    internal bool Edited => !_edits.IsEmpty;

    /// <summary>
    /// Stands the held town, or a new one of <paramref name="record"/>, at <paramref name="at"/>; false outside the map. The buildings round where it
    /// stood and stands go to the town that holds them now, unless <paramref name="keepBuildings"/> (Shift held).
    /// </summary>
    internal bool Place(string record, Vector3 at, bool keepBuildings)
    {
        if (Levels is not { } levels || !WorldLayout.ZoneOf(at.X, at.Z).IsInsideGrid) return false;

        editor.LevelEditsFollowWorld();
        var before = _held;
        var now = before is null ? NewTown(record, at, levels) : before with { Position = at };
        _held = null;

        Edit(levels, now.InstanceId, before, now, keepBuildings);
        return true;
    }

    /// <summary>
    /// Deletes the held town: its name, null when none is held.
    /// </summary>
    internal string? Delete()
    {
        if (Levels is not { } levels || _held is not { } gone) return null;

        editor.LevelEditsFollowWorld();
        _held = null;
        Edit(levels, gone.InstanceId, gone, null, keepBuildings: false);
        return host.Scene.Database?.Find(gone.TownId)?.Name ?? gone.TownId;
    }

    /// <summary>
    /// A new town's placement: its id counts on from the level files', with the mod's name in it as the original's has.
    /// </summary>
    TownPlacement NewTown(string record, Vector3 at, WorldLevelData levels)
    {
        var taken = levels.Level.OfType(FcsRecordType.GamestateTownInstanceList).SelectMany(l => l.Instances.Keys).ToHashSet(StringComparer.Ordinal);
        int n = Math.Max(1, levels.LevelInfo.NextId);
        string id;
        do id = $"{n++}-{editor.Mod.Name}-INGAME";
        while (taken.Contains(id));

        return new TownPlacement(id, record, at, LevelTownEdits.StateIdOf(id));
    }

    /// <summary>
    /// Makes one town what it is <paramref name="now"/> (null: deleted) in the level data and the world, then gives the buildings their towns.
    /// </summary>
    void Edit(WorldLevelData levels, string id, TownPlacement? before, TownPlacement? now, bool keepBuildings)
    {
        _ = Boot;
        var zonesBefore = levels.TownZones().GetValueOrDefault(id) ?? [];
        var builder = Builder(levels, [.. levels.Towns().Where(t => t.InstanceId != id), .. now is null ? Array.Empty<TownPlacement>() : [now]]);
        var owners = ReadOwners(host.PopData!);
        var moves = keepBuildings || builder is null ? [] : Moves(levels, builder, [before, now], key => OwnerNow(owners, key)).ToList();
        var zones = now is null ? [] : Covered(levels, builder, now);

        _edits.Note(new LevelTownEdit(id, before, zonesBefore, now, zones));
        levels.ApplyLevelEdit(LevelTownEdits.FileOf(id, now, zones, levels), LevelEdits.ModName);
        TownsChanged(levels);
        Tell(id, now, zones, moves);
    }

    /// <summary>
    /// Tells the simulation: the town first, then the buildings that change towns.
    /// </summary>
    void Tell(string id, TownPlacement? now, IReadOnlyList<ZoneCoordinate> zones, List<BuildingMove> moves)
    {
        long tick = host.Session.CommandTick;
        host.Session.Enqueue(now is null ? new DebugRemoveTown(id) { Tick = tick } : new DebugPutTown(now, zones) { Tick = tick });

        foreach (var move in moves)
        {
            _givenTo[move.Key] = move.To;
            host.Session.Enqueue(move is { To: { } town, Building: { } building }
                ? new DebugPlaceBuilding(town, building) { Tick = tick, MovedFrom = move.From is null ? null : move.Key }
                : new DebugClearBuilding(move.Key) { Tick = tick });
        }
    }

    /// <summary>
    /// What reads the towns of the level data takes them afresh: the saves, the buildings' materials and the foliage of the zones placed from now on.
    /// </summary>
    void TownsChanged(WorldLevelData levels)
    {
        host.TownPlacements = [.. levels.Towns()];
        host.Saves.PreparedBase = null;
        host.Scene.Objects?.Towns.Refresh(levels);
        host.Saves.SnapshotPlayerTowns();
    }

    #endregion

    #region The buildings' towns

    /// <summary>
    /// A building without a town's radius round it goes to one this near when it has an interior (docs/formats/zones.md "Town membership").
    /// </summary>
    const float InteriorReach = 10_000;

    /// <summary>
    /// How many zones a town covers at most, and how far from its own (docs/game/ui-screens.md "Map").
    /// </summary>
    const int MostZones = 6, ZoneReach = 2;

    /// <summary>
    /// A building that goes from one town to another (null: none), with itself as the town lists it.
    /// </summary>
    sealed record BuildingMove(string Key, string? From, string? To, TownBuilding? Building);

    /// <summary>
    /// A builder that gives the buildings to <paramref name="towns"/>; null without the game's data.
    /// </summary>
    TownBuildingBuilder? Builder(WorldLevelData levels, IEnumerable<TownPlacement> towns) =>
        host.Scene.Database is { } db && host.PopData is { } data
            ? new TownBuildingBuilder(db, levels, data.Layouts, (x, z) => host.ActiveGround((float)x, (float)z), contents: true, towns)
            : null;

    /// <summary>
    /// The level buildings within reach of the places of <paramref name="round"/>.
    /// </summary>
    IEnumerable<BuildingPlacement> BuildingsRound(WorldLevelData levels, IReadOnlyList<TownPlacement?> round)
    {
        var circles = round.OfType<TownPlacement>().Select(t => (At: Flat(t.Position), Reach: ReachOf(t))).ToList();
        return levels.Buildings().Where(b => circles.Any(c => Vector2.DistanceSquared(Flat(b.Position), c.At) <= c.Reach * c.Reach));
    }

    /// <summary>
    /// How far from a town a building can be its own.
    /// </summary>
    float ReachOf(TownPlacement town) =>
        host.Scene.Database?.Find(town.TownId) is { } record ? Math.Max(InteriorReach, TownData.From(record).Radius) : InteriorReach;

    /// <summary>
    /// A place on the ground plane.
    /// </summary>
    static Vector2 Flat(Vector3 at) => new(at.X, at.Z);

    /// <summary>
    /// The buildings round <paramref name="round"/> whose town is not the one <paramref name="owner"/> knows any more, with the new one.
    /// </summary>
    IEnumerable<BuildingMove> Moves(WorldLevelData levels, TownBuildingBuilder builder, IReadOnlyList<TownPlacement?> round,
        Func<string, (string? Town, TownBuilding? Building)> owner)
    {
        foreach (var placement in BuildingsRound(levels, round))
        {
            var (from, known) = owner(placement.Key);
            string? to = builder.TownOf(placement);
            if (from == to) continue;

            // A building a town has is taken as it is there, with the layout its residents gave it.
            var building = to is null ? null : known ?? builder.Build(placement)?.Building;
            if (to is null || building is not null) yield return new BuildingMove(placement.Key, from, to, building);
        }
    }

    /// <summary>
    /// The town that has a building of <paramref name="owners"/> (the running world's), and the building as it is there; none for one in no town.
    /// </summary>
    (string? Town, TownBuilding? Building) OwnerNow(Dictionary<string, (string? Town, TownBuilding? Building)> owners, string key)
    {
        var (town, building) = owners.GetValueOrDefault(key);
        return _givenTo.TryGetValue(key, out string? given) ? (given, building) : (town, building);
    }

    /// <summary>
    /// The buildings of the towns of <paramref name="data"/> by key.
    /// </summary>
    static Dictionary<string, (string? Town, TownBuilding? Building)> ReadOwners(PopulationData data)
    {
        var owners = new Dictionary<string, (string?, TownBuilding?)>(StringComparer.Ordinal);
        foreach (var site in data.Sites)
        {
            foreach (var b in site.Buildings) owners[b.Key] = (site.InstanceId, b);
        }

        return owners;
    }

    /// <summary>
    /// The zones a town covers: its own and those its buildings stand in.
    /// </summary>
    IReadOnlyList<ZoneCoordinate> Covered(WorldLevelData levels, TownBuildingBuilder? builder, TownPlacement town)
    {
        var own = WorldLayout.ZoneOf(town.Position.X, town.Position.Z);
        if (builder is null) return [own];

        var zones = BuildingsRound(levels, [town])
            .Where(b => builder.TownOf(b) == town.InstanceId)
            .GroupBy(b => b.Zone)
            .Where(g => Math.Abs(g.Key.X - own.X) <= ZoneReach && Math.Abs(g.Key.Y - own.Y) <= ZoneReach)
            .OrderByDescending(g => g.Count())
            .Select(g => g.Key);
        return [.. zones.Prepend(own).Distinct().Take(MostZones)];
    }

    #endregion

    #region Saving and world change

    /// <summary>
    /// The file's name, in a game save's editor folder and in a saved mod.
    /// </summary>
    internal const string FileName = WorldLevelData.LevelFileName;

    /// <summary>
    /// The towns the game started with: what each world begins from.
    /// </summary>
    IReadOnlyList<TownSite>? _boot;

    /// <summary>
    /// The towns the game started with, kept from the first edit on, and on a client from before its towns first follow the server's
    /// (<see cref="Host.WorldSync.BuildingSync.ShownTowns"/>).
    /// </summary>
    internal IReadOnlyList<TownSite> Boot => _boot ??= host.PopData!.Sites;

    /// <summary>
    /// The edits as a level file over <paramref name="earlier"/> (a mod's own; null: none).
    /// </summary>
    internal byte[] Write(FcsFile? earlier = null) => _edits.Write(earlier, Levels!);

    /// <summary>
    /// Writes edited towns into <paramref name="file"/>, adding any new town's container number to <paramref name="containers"/>.
    /// </summary>
    internal void PutInto(FcsFile file, List<int> containers)
    {
        if (Levels is { } levels) _edits.PutInto(file, levels, containers);
    }

    /// <summary>
    /// The population data of the next world: the game's towns with the edits of the save it is loaded from (null: none). The running world keeps
    /// its own towns, whatever becomes of the load.
    /// </summary>
    internal PopulationData ForNextWorld(PopulationData data, IReadOnlyDictionary<string, byte[]>? files)
    {
        var edits = files?.GetValueOrDefault(FileName) is { } bytes ? LevelTownEdits.Read(bytes) : [];
        if (edits.Count == 0) return _boot is null ? data : data.WithSites(_boot);
        if (Levels is not { } levels) return data;

        var next = data.WithSites(Boot);
        var before = _edits.Undone(levels.Towns()).ToDictionary(t => t.InstanceId, StringComparer.Ordinal);
        var towns = new Dictionary<string, TownPlacement>(before, StringComparer.Ordinal);
        foreach (var (id, now, zones) in edits)
        {
            if (now is null)
            {
                next.RemoveTown(id);
                towns.Remove(id);
                continue;
            }

            next.PutTown(now, zones);
            towns[id] = now;
        }

        GiveBuildings(next, levels, towns.Values, [.. edits.SelectMany(e => new[] { before.GetValueOrDefault(e.Id), e.Now })]);
        return next;
    }

    /// <summary>
    /// The buildings round the edited places of <paramref name="round"/> go to their town in <paramref name="data"/>, which no world has yet.
    /// </summary>
    void GiveBuildings(PopulationData data, WorldLevelData levels, IEnumerable<TownPlacement> towns, IReadOnlyList<TownPlacement?> round)
    {
        if (Builder(levels, towns) is not { } builder) return;

        var owners = ReadOwners(data);
        foreach (var move in Moves(levels, builder, round, key => owners.GetValueOrDefault(key)).ToList())
        {
            data.TakeBuilding(move.Key);
            if (move is { To: { } town, Building: { } building }) data.PutBuilding(town, building);
        }
    }

    /// <summary>
    /// Another world came, its towns already in its data (<see cref="ForNextWorld"/>): the level data, which outlives the worlds, loses the old
    /// one's edits and takes those of the save the new one came from (null: none).
    /// </summary>
    internal void FollowWorld(byte[]? saved)
    {
        _held = null;
        _givenTo.Clear();
        if (Levels is not { } levels || _edits.IsEmpty && saved is null) return;

        foreach (var t in _edits.Towns)
            levels.ApplyLevelEdit(LevelTownEdits.FileOf(t.Id, t.Before, t.ZonesBefore, levels), LevelEdits.ModName);

        _edits.Forget();
        if (saved is not null) Replay(levels, saved);
        TownsChanged(levels);
    }

    /// <summary>
    /// The edits a game save holds, into the level data and among the edits again.
    /// </summary>
    void Replay(WorldLevelData levels, byte[] saved)
    {
        var edits = LevelTownEdits.Read(saved);
        if (edits.Count == 0) return;

        var before = levels.Towns().ToDictionary(t => t.InstanceId, StringComparer.Ordinal);
        var zonesBefore = levels.TownZones();
        foreach (var (id, now, zones) in edits)
            _edits.Note(new LevelTownEdit(id, before.GetValueOrDefault(id), zonesBefore.GetValueOrDefault(id) ?? [], now, zones));

        levels.ApplyLevelEdit(LevelFile.Read(saved).Data, LevelEdits.ModName);
        Console.WriteLine($"level     replayed {edits.Count} town(s) from the save");
    }

    #endregion
}
