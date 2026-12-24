using System.Collections.Concurrent;
using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Simulation;
using Meitou.Simulation.Scripting;

namespace Meitou.Lua;

/// <summary>
/// Per-part health snapshot exposed to Lua.
/// </summary>
public sealed record LuaBodyPartSnap(string Name, double Flesh, double Stun, double MaxHp, bool Fatal, double Wear = 0, double JuryRig = 0, bool Robotic = false, double StoredMaxHp = -1);

/// <summary>
/// Character snapshot exposed to Lua.
/// </summary>
public sealed record LuaCharSnap(
    int Slot,
    int Gen,
    string Name,
    int Faction,
    bool IsPlayer,
    double X,
    double Y,
    double Z,
    double Hp,
    bool Down,
    bool Dead,
    bool InCombat,
    int SquadId,
    IReadOnlyList<LuaBodyPartSnap>? Parts = null,
    double Toughness = 1,
    double Blood = 100,
    double MaxBlood = 100,
    bool Unconscious = false,
    int Relation = 0,
    bool IsEnemy = false,
    bool IsAlly = false,
    bool IsTrader = false,
    int Bounty = 0,
    string TemplateId = "",
    bool IsAnimal = false,
    double Age = 1.0,
    string RaceId = "",
    string RaceStringId = "",
    bool IsFemale = false,
    bool IsHuman = true)
{
    /// <summary>
    /// Members of the full squad, including characters outside the scan. A character without a squad counts as one.
    /// </summary>
    public int SquadSize { get; init; } = 1;

    /// <summary>
    /// Seconds remaining on the medical knockout timer.
    /// </summary>
    public float KnockoutTimer { get; init; }

    /// <summary>
    /// Numeric Kenshi slave state, including zero for free.
    /// </summary>
    public byte SlaveState { get; init; }

    /// <summary>
    /// Whether the character wears locked shackles.
    /// </summary>
    public bool Chained { get; init; }

    /// <summary>
    /// The original character kidnapping predicate.
    /// </summary>
    public bool Kidnapped { get; init; }

    /// <summary>
    /// Whether the prisoner's sentence has been served.
    /// </summary>
    public bool FreeToGo { get; init; }

    /// <summary>
    /// The id of the fixture or work site in use.
    /// </summary>
    public string? InWhat { get; init; }
}

/// <summary>
/// Door/gate snapshot exposed to Lua.
/// </summary>
public sealed record LuaDoorSnap(
    string Id,
    string Building,
    int Owner,
    bool IsPlayer,
    double X,
    double Y,
    double Z,
    double OpenAmount,
    string Motion,
    bool Locked,
    bool Broken,
    bool IsGate);

/// <summary>
/// Building snapshot exposed to Lua.
/// </summary>
public sealed record LuaBuildingSnap(
    string Id,
    string Name,
    string Record,
    int Owner,
    bool IsPlayer,
    double X,
    double Y,
    double Z,
    bool Complete,
    double Progress);

/// <summary>
/// Inventory item snapshot exposed to Lua.
/// </summary>
public sealed record LuaItemSnap(string Record, string Name, string Type, string Section, int Qty, int Level);

/// <summary>
/// Immutable world scan snapshot read by Lua on UI frames.
/// </summary>
public sealed record LuaWorldSnapshot(
    IReadOnlyList<LuaCharSnap> Characters,
    IReadOnlyList<LuaDoorSnap> Doors,
    IReadOnlyList<LuaBuildingSnap> Buildings,
    IReadOnlyDictionary<(int Slot, int Gen), IReadOnlyList<LuaItemSnap>>? Inventories = null)
{
    /// <summary>
    /// Empty snapshot used before a world is loaded.
    /// </summary>
    public static readonly LuaWorldSnapshot Empty = new([], [], [], new Dictionary<(int, int), IReadOnlyList<LuaItemSnap>>());
}

/// <summary>
/// Camera snapshot exposed to Lua.
/// </summary>
public sealed record LuaCameraSnap(
    double X,
    double Y,
    double Z,
    double FwdX,
    double FwdY,
    double FwdZ,
    double Yaw,
    double Pitch,
    double FovY,
    double Aspect = 16.0 / 9.0)
{
    /// <summary>
    /// How far the view is turned about its forward direction, in radians (0: level), as a camera modifier rolls it.
    /// </summary>
    public double Roll { get; init; }
}

/// <summary>
/// Narrow read-only game event forwarded to Lua handlers.
/// </summary>
public sealed record LuaGameEvent(string Name, IReadOnlyDictionary<string, object?> Payload);

/// <summary>
/// FCS record lookup result for <c>world.gamedata:getDataByName</c>.
/// </summary>
public sealed record LuaGameDataRecord(string Id, string Name, int Type);

/// <summary>
/// Queued simulation action emitted by Lua and applied on the next deterministic tick.
/// </summary>
public sealed record LuaWorldAction(
    string Kind,
    string? TargetId = null,
    int TargetSlot = 0,
    int TargetGen = 0,
    double X = 0,
    double Y = 0,
    double Z = 0,
    bool Flag = false,
    string? Text = null,
    int Amount = 0,
    int Level = 0,
    FcsRecord? Appearance = null);

/// <summary>
/// Engine abstraction consumed by <see cref="KenshiLuaHost"/> so Lua compatibility can run both
/// against live <see cref="World"/> instances and in headless unit tests.
/// </summary>
public interface ILuaWorldBridge
{
    /// <summary>
    /// Current in-game hours, or null before a world is active.
    /// </summary>
    double? GameHours { get; }

    /// <summary>
    /// Current player cats, or null before a world is active.
    /// </summary>
    long? PlayerCats { get; }

    /// <summary>
    /// Primary selected character name, if any.
    /// </summary>
    string? SelectedName { get; }

    /// <summary>
    /// Current viewport size in pixels.
    /// </summary>
    (int Width, int Height) ViewSize { get; }

    /// <summary>
    /// Latest read-only snapshot of characters, doors, buildings, and inventories.
    /// </summary>
    LuaWorldSnapshot Scan { get; }

    /// <summary>
    /// Latest camera snapshot.
    /// </summary>
    LuaCameraSnap? Camera { get; }

    /// <summary>
    /// Looks up an FCS record by name (and optional itemType).
    /// </summary>
    LuaGameDataRecord? LookupGameData(string name, int? kind);

    /// <summary>
    /// Looks up an FCS record by string id (and optional itemType).
    /// </summary>
    LuaGameDataRecord? LookupGameDataById(string stringId, int? kind) => LookupGameData(stringId, kind);

    /// <summary>
    /// Spawns during a script input callback. An unavailable or rejected spawn returns no id.
    /// </summary>
    CharacterId SpawnCharacter(int faction, int? squad, string record, Vector3 position, float age, string? home) => CharacterId.None;

    /// <summary>
    /// The current squad size, including characters spawned since the last scan.
    /// </summary>
    int? SquadSize(int squad) => null;

    /// <summary>
    /// The furniture behind a character's inWhat handle, with its current operators.
    /// </summary>
    ScriptFurniture? GetFurniture(string id) => null;

    /// <summary>
    /// A character outside the bounded scan, including a new arrival.
    /// </summary>
    LuaCharSnap? ResolveCharacter(CharacterId id) => null;

    /// <summary>
    /// Enqueues a world action to be applied on the next simulation tick.
    /// </summary>
    void EnqueueAction(LuaWorldAction action);

    /// <summary>
    /// The interface's pointer in screen pixels.
    /// </summary>
    (int X, int Y) MousePosition => default;

    /// <summary>
    /// Whether the key with this Meitou key name is held now; false for an unknown name, while the player types, or without a host.
    /// </summary>
    bool IsKeyDown(string keyName) => false;

    /// <summary>
    /// Where the mods' <c>settings</c> values live; null without a game host (<c>settings.get</c> then gives the defaults and sets are refused).
    /// </summary>
    ILuaSettingsStore? Settings => null;

    /// <summary>
    /// Whether character A regards character B as an enemy (the original's <c>Character::isEnemy</c>, slot 125, with the disguise flag set); false
    /// when either is gone or without a world.
    /// </summary>
    bool RegardsEnemy(int aSlot, int aGeneration, int bSlot, int bGeneration) => false;

    /// <summary>
    /// Whether faction A regards faction B as an enemy (the original's <c>FactionRelations::isEnemy</c>: another faction, relation -30 or less);
    /// false for an unknown faction or without relations.
    /// </summary>
    bool FactionEnemy(int a, int b) => false;

    /// <summary>
    /// Whether <paramref name="faction"/> is allied with the player's faction (same faction, or relation at or above
    /// <see cref="FactionRelations.AllyThreshold"/>); null when the bridge has no relation table.
    /// </summary>
    bool? FactionAlly(int faction) => null;

    /// <summary>
    /// The player's faction (its index in the faction list); -1 before a world is loaded or without one.
    /// </summary>
    int PlayerFaction => -1;

    /// <summary>
    /// Reads a character's stored stats on demand keyed by KenshiLua <c>CharStats</c> field name; null when the character is gone or has no stats.
    /// </summary>
    IReadOnlyDictionary<string, double>? GetCharacterStats(int slot, int generation) => null;

    /// <summary>
    /// Reads a character's current appearance <see cref="FcsRecord"/> on demand; null when the character is gone or has none.
    /// </summary>
    FcsRecord? GetCharacterAppearance(int slot, int generation) => null;
}

/// <summary>
/// Direct <see cref="World"/> + <see cref="GameDatabase"/> + <see cref="FactionRelations"/> bridge
/// for built-in <c>Meitou.Lua</c>. Captures snapshots and turns queued actions into commands in the world's tick (<see cref="LuaSimulationStep"/>).
/// </summary>
public sealed class SimulationLuaBridge : ILuaWorldBridge
{
    /// <summary>
    /// The most queued actions the bridge holds, and the most it applies in one tick: four mods each spending a full
    /// <c>KenshiLuaHost.MaxActionsPerTick</c> (64) in one tick are all kept.
    /// </summary>
    const int MaxQueuedActions = 256;

    /// <summary>
    /// The FCS database <see cref="LookupGameData"/> searches; null in headless tests.
    /// </summary>
    readonly GameDatabase? _database;

    /// <summary>
    /// The faction relations <see cref="FactionEnemy"/> and <see cref="FactionAlly"/> read; null in headless tests.
    /// </summary>
    readonly FactionRelations? _relations;

    /// <summary>
    /// The world of the last <see cref="Observe"/>, which Lua's callbacks run right after on the same thread; <see cref="RegardsEnemy"/> asks it.
    /// </summary>
    World? _world;

    /// <summary>
    /// The scanner that turns a world into the snapshot and camera Lua reads.
    /// </summary>
    readonly LuaWorldScanner _scanner;

    /// <summary>
    /// Actions Lua queued, applied on the next simulation tick.
    /// </summary>
    readonly ConcurrentQueue<LuaWorldAction> _actions = new();

    /// <summary>
    /// The boxed in-game hours of the last tick; null before a world is active.
    /// </summary>
    volatile object? _hours;

    /// <summary>
    /// The boxed player cats of the last tick; null when there is no player.
    /// </summary>
    volatile object? _cats;

    /// <summary>
    /// The selected character name the UI host last reported.
    /// </summary>
    volatile string? _selected;

    /// <summary>
    /// The snapshot of the last tick.
    /// </summary>
    volatile LuaWorldSnapshot _scan = LuaWorldSnapshot.Empty;

    /// <summary>
    /// The camera of the last tick that had a view.
    /// </summary>
    volatile LuaCameraSnap? _camera;

    /// <summary>
    /// The camera of the last frame drawn (<see cref="SetCamera"/>).
    /// </summary>
    volatile LuaCameraSnap? _frameCamera;

    /// <summary>
    /// The viewport size in pixels the renderer last reported.
    /// </summary>
    (int Width, int Height) _viewSize = (1920, 1080);

    /// <summary>
    /// Pixel coordinates handed over together across the frame and tick threads.
    /// </summary>
    long _mouse;

    /// <summary>
    /// The host's key state query by key name; null until the game host sets one, and then every key reads as up.
    /// </summary>
    Func<string, bool>? _keyDown;

    /// <summary>
    /// Where the mods' <c>settings</c> values live; set by the game host, null in headless tests.
    /// </summary>
    public ILuaSettingsStore? Settings { get; set; }

    /// <summary>
    /// Creates a simulation bridge backed by the active database and faction relations.
    /// </summary>
    public SimulationLuaBridge(GameDatabase? database = null, FactionRelations? relations = null)
    {
        _database = database;
        _relations = relations;
        _scanner = new LuaWorldScanner(relations, database);
    }

    /// <inheritdoc />
    public double? GameHours => _hours is double h ? h : null;

    /// <inheritdoc />
    public long? PlayerCats => _cats is long c ? c : null;

    /// <inheritdoc />
    public string? SelectedName => _selected;

    /// <inheritdoc />
    public (int Width, int Height) ViewSize => _viewSize;

    /// <inheritdoc />
    public LuaWorldSnapshot Scan => _scan;

    /// <inheritdoc />
    public LuaCameraSnap? Camera => _camera;

    /// <summary>
    /// Updates the pointer position for MyGUI.InputManager.
    /// </summary>
    public void SetMousePosition(int x, int y) => Volatile.Write(ref _mouse, ((long)x << 32) | (uint)y);

    /// <inheritdoc />
    public (int X, int Y) MousePosition
    {
        get
        {
            long value = Volatile.Read(ref _mouse);
            return ((int)(value >> 32), (int)value);
        }
    }

    /// <summary>
    /// Updates the viewport pixel size from the renderer/UI host.
    /// </summary>
    public void SetViewSize(int width, int height) =>
        _viewSize = (Math.Max(320, width), Math.Max(200, height));

    /// <summary>
    /// Updates the currently selected character name from the UI host.
    /// </summary>
    public void SetSelectedName(string? name) => _selected = name;

    /// <summary>
    /// Updates the live camera snapshot from the renderer/UI host so <c>worldToScreen</c> and <c>getCamera</c>
    /// track the active frame camera even when <see cref="World.View"/> is not populated.
    /// </summary>
    public void SetCamera(LuaCameraSnap camera) => _camera = _frameCamera = camera;

    /// <summary>
    /// The world's camera with the roll and the lens of the last frame's while that is rolled: the world is told only a wider, level cone then.
    /// </summary>
    LuaCameraSnap Rolled(LuaCameraSnap camera) =>
        _frameCamera is { Roll: not 0 } frame ? camera with { Roll = frame.Roll, FovY = frame.FovY * Math.PI / 180, Aspect = frame.Aspect } : camera;

    /// <summary>
    /// Sets the query <see cref="IsKeyDown"/> answers with: the game host's read-only key state, already false while the player types.
    /// </summary>
    public void SetKeyQuery(Func<string, bool>? keyDown) => _keyDown = keyDown;

    /// <inheritdoc />
    public bool IsKeyDown(string keyName) => _keyDown is { } query && query(keyName);

    /// <inheritdoc />
    public bool RegardsEnemy(int aSlot, int aGeneration, int bSlot, int bGeneration) =>
        _world is { } world && world.RegardsEnemy(new CharacterId(aSlot, aGeneration), new CharacterId(bSlot, bGeneration));

    /// <inheritdoc />
    public bool FactionEnemy(int a, int b) => _relations is { } relations && Simulation.Bodies.CharacterFacts.FactionEnemy(relations, a, b);

    /// <inheritdoc />
    public bool? FactionAlly(int faction)
    {
        int playerFaction = PlayerFaction;
        if (playerFaction < 0 || faction < 0) return false;
        if (faction == playerFaction) return true;
        if (_relations is null) return null;

        return _relations.IsAlly(playerFaction, faction);
    }

    /// <inheritdoc />
    public int PlayerFaction => _world is { Player.Exists: true } world ? world.Player.Faction : -1;

    /// <inheritdoc />
    public IReadOnlyDictionary<string, double>? GetCharacterStats(int slot, int generation)
    {
        if (_world is not { } world) return null;
        if (!world.Characters.TryResolveNext(new CharacterId(slot, generation), out int resolved)) return null;
        return LuaWorldScanner.CaptureStats(world.Characters.Cold(resolved)?.Stats);
    }

    /// <inheritdoc />
    public FcsRecord? GetCharacterAppearance(int slot, int generation)
    {
        if (_world is not { } world) return null;
        if (!world.Characters.TryResolveNext(new CharacterId(slot, generation), out int resolved)) return null;
        CharacterCold? cold = world.Characters.Cold(resolved);
        return cold?.Appearance?.Loadout?.Appearance.Record ?? cold?.Appearance?.Body?.Record;
    }

    /// <inheritdoc />
    public LuaGameDataRecord? LookupGameData(string name, int? kind)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;

        if (_database is not null && FindRecord(_database, name, kind) is { } found) return found;

        return new LuaGameDataRecord(name, name, kind ?? 5);
    }

    /// <inheritdoc />
    public LuaGameDataRecord? LookupGameDataById(string stringId, int? kind)
    {
        if (string.IsNullOrWhiteSpace(stringId)) return null;

        if (_database is not null)
        {
            if (_database.Find(stringId) is { } rec && MatchesKind(rec.Type, kind))
                return new LuaGameDataRecord(rec.StringId, rec.Name, ToLuaItemType(rec.Type));
            return null;
        }

        return new LuaGameDataRecord(stringId, stringId, kind ?? 5);
    }

    /// <inheritdoc />
    public CharacterId SpawnCharacter(int faction, int? squad, string record, Vector3 position, float age, string? home)
    {
        if (_world is not { } world) return CharacterId.None;

        var spawn = new ScriptSpawnCharacter(faction, squad, record, position, age, home) { Tick = world.Tick };
        return spawn.Spawn(world);
    }

    /// <inheritdoc />
    public int? SquadSize(int squad) => _world?.Squads.Find(squad)?.Members.Count;

    /// <inheritdoc />
    public ScriptFurniture? GetFurniture(string id) => _world is { } world ? ScriptFurniture.Find(world, id) : null;

    /// <inheritdoc />
    public LuaCharSnap? ResolveCharacter(CharacterId id) => _world is { } world ? _scanner.Resolve(world, id, PlayerFaction) : null;

    /// <inheritdoc />
    public void EnqueueAction(LuaWorldAction action)
    {
        if (_actions.Count >= MaxQueuedActions) return;

        _actions.Enqueue(action);
    }

    /// <summary>
    /// Reads what the scripts see of <paramref name="world"/>: the hours, the player's cats, a fresh immutable scan and the camera. A serial phase of
    /// the tick (<see cref="LuaSimulationStep"/>) or between ticks.
    /// </summary>
    public void Observe(World world)
    {
        _world = world;
        _hours = world.GameHours;
        _cats = world.Player.Exists ? world.Player.Money : null;

        _scan = _scanner.CaptureScan(world);
        if (LuaWorldScanner.CaptureCamera(world) is { } camera) _camera = Rolled(camera);
    }

    /// <summary>
    /// The first FCS record whose string id or untranslated name (<see cref="GameRecord.BaseName"/>) equals <paramref name="name"/> (ignoring
    /// case), so a script finds the same record in every language; failing that, the first whose shown name does.
    /// </summary>
    static LuaGameDataRecord? FindRecord(GameDatabase database, string name, int? kind)
    {
        GameRecord? shown = null;
        foreach (GameRecord rec in database.Records.Values)
        {
            if (!MatchesKind(rec.Type, kind)) continue;

            bool named = string.Equals(rec.BaseName, name, StringComparison.OrdinalIgnoreCase)
                || string.Equals(rec.StringId, name, StringComparison.OrdinalIgnoreCase);
            if (named) return new LuaGameDataRecord(rec.StringId, rec.Name, ToLuaItemType(rec.Type));

            if (shown is null && string.Equals(rec.Name, name, StringComparison.OrdinalIgnoreCase)) shown = rec;
        }

        return shown is null ? null : new LuaGameDataRecord(shown.StringId, shown.Name, ToLuaItemType(shown.Type));
    }

    /// <summary>
    /// Whether an <see cref="FcsRecordType"/> matches an optional KenshiLua <c>itemType</c> filter.
    /// </summary>
    static bool MatchesKind(FcsRecordType type, int? kind) => kind switch
    {
        null => true,
        1 => type == FcsRecordType.Building,
        2 => type == FcsRecordType.Character,
        3 => type == FcsRecordType.Weapon,
        4 => type == FcsRecordType.Armour,
        5 => type is FcsRecordType.Item or FcsRecordType.Weapon or FcsRecordType.Armour or FcsRecordType.Container or FcsRecordType.Crossbow or FcsRecordType.LimbReplacement,
        6 => type == FcsRecordType.AnimalCharacter,
        7 => type == FcsRecordType.Container,
        8 => type == FcsRecordType.Town,
        9 => type == FcsRecordType.Building,
        10 => type == FcsRecordType.Race,
        _ => true,
    };

    /// <summary>
    /// Maps an <see cref="FcsRecordType"/> to the matching KenshiLua <c>itemType</c> constant.
    /// </summary>
    static int ToLuaItemType(FcsRecordType type) => type switch
    {
        FcsRecordType.Building => 1,
        FcsRecordType.Character => 2,
        FcsRecordType.Weapon => 3,
        FcsRecordType.Armour => 4,
        FcsRecordType.AnimalCharacter => 6,
        FcsRecordType.Container => 7,
        FcsRecordType.Town => 8,
        FcsRecordType.Race => 10,
        _ => 5,
    };

    /// <summary>
    /// Turns up to <see cref="MaxQueuedActions"/> queued actions into <paramref name="world"/>'s commands (<see cref="LuaActionApplier"/>); a
    /// failing action never faults the tick. After each run of the scripts, in the same serial phase.
    /// </summary>
    public void ApplyQueuedActions(World world)
    {
        int processed = 0;
        long tick = world.Tick;
        while (processed < MaxQueuedActions && _actions.TryDequeue(out LuaWorldAction? act))
        {
            processed++;
            try
            {
                LuaActionApplier.Apply(world, act, tick);
            }
            catch (Exception)
            {
                // Simulation safety: a failed Lua action never faults the tick.
            }
        }
    }
}
