using System.IO.Compression;
using System.Numerics;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.Ogre;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Navigation;
using Meitou.Simulation.Perception;
using Meitou.Simulation.Population;
using Meitou.Simulation.Saving;

namespace Meitou.Benchmarks;

/// <summary>
/// Which stress-base workload a benchmark or profile run drives.
/// </summary>
public enum StressScenario
{
    /// <summary>
    /// Steady base simulation after settle (crafting, hauling, AI, town duty).
    /// </summary>
    Idle,

    /// <summary>
    /// Six bandits spawned beside the player squad with an attack order (decision look, combat, aggro, ragdolls).
    /// </summary>
    Fight,

    /// <summary>
    /// Fight plus periodic random squad/member move orders every 15 ticks (pathfinding + AI + combat).
    /// </summary>
    PathsAndFight,
}

/// <summary>
/// Loads the immutable game data, level data, navmesh, collision geometry and <c>stress-base-2026-11-26</c> save once so every benchmark iteration
/// can construct a fresh, identical headless <see cref="World"/> in ~150-250 ms without touching Vulkan or a window.
/// </summary>
public sealed class StressBaseFixture : IDisposable
{
    #region State

    /// <summary>
    /// Environment variable pointing at a custom save folder (overrides <c>assets/benchmark/stress-base-2026-11-26.zip</c>).
    /// </summary>
    public const string SaveEnvVar = "MEITOU_BENCH_SAVE";

    /// <summary>
    /// Relative path to the frozen stress-base archive from the repository root.
    /// </summary>
    const string ArchiveRelativePath = "assets/benchmark/stress-base-2026-11-26.zip";

    /// <summary>
    /// Folder name inside the archive and under the data cache.
    /// </summary>
    const string SaveName = "stress-base-2026-11-26";

    /// <summary>
    /// Reach around the player start for synchronous building collision gather before the first tick.
    /// </summary>
    const float CollisionReach = 800;

    /// <summary>
    /// Maximum loading-screen population warm-up steps before the first tick.
    /// </summary>
    const int LoadingSteps = 600;

    /// <summary>
    /// Merged base + core game database.
    /// </summary>
    readonly GameDatabase _db;

    /// <summary>
    /// Population data shared across fresh worlds (relations are reset on each <see cref="SaveLoader.Load"/>).
    /// </summary>
    readonly PopulationData _data;

    /// <summary>
    /// The parsed save kept immutable in memory for fast per-iteration reloads.
    /// </summary>
    readonly SaveGame _save;

    /// <summary>
    /// Preloaded 3x3 navmesh around the base, including the save's player buildings.
    /// </summary>
    readonly NavSystem _nav;

    /// <summary>
    /// Walkability adapter backed by <see cref="_nav"/>.
    /// </summary>
    readonly NavAdapter _walk;

    /// <summary>
    /// Synchronous building collision geometry for sight rays, bolts and ragdolls.
    /// </summary>
    readonly RagdollGeometry _buildings;

    /// <summary>
    /// Character rigs used by ragdoll physics.
    /// </summary>
    readonly CharacterRigs _rigs;

    /// <summary>
    /// Animation clip lengths used by combat and movement.
    /// </summary>
    readonly AnimationLengths _lengths;

    /// <summary>
    /// The bandit character record spawned for <see cref="StressScenario.Fight"/> (matching PlayBench's default <c>Bandit</c>).
    /// </summary>
    readonly string? _banditRecordId;

    /// <summary>
    /// The navmesh walkability adapter, for direct pathfinding micro-benchmarks.
    /// </summary>
    public IWalkability Walkability => _walk;

    /// <summary>
    /// Shared process-wide fixture reused across in-process BenchmarkDotNet suites so game data and navmesh load once per run.
    /// </summary>
    static StressBaseFixture? s_shared;

    /// <summary>
    /// Returns the process-wide shared fixture, loading it on first call.
    /// </summary>
    public static StressBaseFixture Shared(string? saveFolder = null) => s_shared ??= Load(saveFolder);

    /// <summary>
    /// Disposes the process-wide shared fixture if loaded.
    /// </summary>
    public static void DisposeShared()
    {
        s_shared?.Dispose();
        s_shared = null;
    }

    /// <summary>
    /// Default simulation thread count matching the game's <c>Math.Clamp(ProcessorCount / 2, 1, 8)</c>.
    /// </summary>
    public static int DefaultThreads => Math.Clamp(Environment.ProcessorCount / 2, 1, 8);

    /// <summary>
    /// Initializes the fixture from the already-loaded immutable assets.
    /// </summary>
    StressBaseFixture(GameDatabase db, PopulationData data, SaveGame save, NavSystem nav, RagdollGeometry buildings,
        CharacterRigs rigs, AnimationLengths lengths, string? banditRecordId)
    {
        _db = db;
        _data = data;
        _save = save;
        _nav = nav;
        _walk = new NavAdapter(nav.Walkability);
        _buildings = buildings;
        _rigs = rigs;
        _lengths = lengths;
        _banditRecordId = banditRecordId;
    }

    #endregion

    #region Loading

    /// <summary>
    /// Loads the Kenshi install, base game data, <c>stress-base-2026-11-26</c> save, navmesh and collision once.
    /// </summary>
    public static StressBaseFixture Load(string? saveFolder = null)
    {
        var install = GameInstall.Locate()
            ?? throw new InvalidOperationException("Kenshi install not found. Set KENSHI_PATH or meitou.local.json.");

        var order = LoadOrder.BaseGame(install);
        var db = BenchProgress.Step("setup", "game data (FCS)...", () => GameDatabase.Load(order));
        var (levels, height, layouts) = BenchProgress.Step("setup", "levels, heightmap & building layouts...", () =>
        {
            var lvl = WorldLevelData.Load(install, order, includeInteriors: true);
            var map = TerrainHeightmap.Open(install);
            var gate = new Lock();
            Func<float, float, float> h = (x, z) =>
            {
                lock (gate)
                {
                    return map.HeightAt(x, z);
                }
            };

            var lay = new BuildingLayouts(db, lvl.Interiors);
            lvl.ApplyBuildingSwaps(db, lay);
            ResidentRuins.Apply(db, lvl, lay);
            return (lvl, h, lay);
        });

        var data = BenchProgress.Step("setup", "population & foliage resource nodes...", () =>
        {
            var pop = BuildPopulationData(install, db, levels, layouts, height);
            pop.ResourceNodes = BuildResourceNodes(install, db, levels);
            return pop;
        });

        var save = BenchProgress.Step("setup", "stress-base save...", () => SaveGame.Load(SaveFolder.Open(ResolveSaveFolder(saveFolder))));
        var start = SavedStart(save);
        var zones = ZoneActivation.ZonesAround(start, 1);

        var nav = BenchProgress.Step("setup", "navmesh (3x3 zones + base buildings)...",
            () => LoadNavmesh(install, db, levels, layouts, data, save, zones, height));
        var (buildings, rigs, lengths) = BenchProgress.Step("setup", "building collision, rigs & animations...", () =>
        {
            var col = LoadCollision(install, db, levels, height, nav, start);
            var assets = new AssetLocator(install);
            var r = new CharacterRigs(db,
                p => assets.Configured.Find(Path.GetFileName(p.Replace('\\', '/'))) ?? assets.Find(p),
                n => assets.Find(n));
            var len = AnimationLengths.Load(install.Root, db);
            return (col, r, len);
        });

        string? banditId = FindBanditRecordId(db);
        return new StressBaseFixture(db, data, save, nav, buildings, rigs, lengths, banditId);
    }

    /// <summary>
    /// Resolves an explicit save path, <see cref="SaveEnvVar"/>, or extracts <c>assets/benchmark/stress-base-2026-11-26.zip</c> into a cache folder.
    /// </summary>
    static string ResolveSaveFolder(string? explicitPath)
    {
        string? candidate = explicitPath ?? Environment.GetEnvironmentVariable(SaveEnvVar);
        if (!string.IsNullOrWhiteSpace(candidate)) return Path.GetFullPath(candidate);

        string zip = FindRepoArchive()
            ?? throw new FileNotFoundException($"Could not locate {ArchiveRelativePath} from current or base directory.");

        string cacheRoot = DataFolder.Folder("bench-saves", SaveName);
        string nested = Path.Combine(cacheRoot, SaveName);
        if (File.Exists(Path.Combine(nested, "quick.save"))) return nested;
        if (File.Exists(Path.Combine(cacheRoot, "quick.save"))) return cacheRoot;

        if (Directory.Exists(cacheRoot)) Directory.Delete(cacheRoot, recursive: true);
        Directory.CreateDirectory(cacheRoot);
        ZipFile.ExtractToDirectory(zip, cacheRoot);

        return File.Exists(Path.Combine(nested, "quick.save")) ? nested : cacheRoot;
    }

    /// <summary>
    /// Walks up from the current and executable directories to find <see cref="ArchiveRelativePath"/>.
    /// </summary>
    static string? FindRepoArchive()
    {
        foreach (string start in new[] { Environment.CurrentDirectory, AppContext.BaseDirectory })
        {
            var dir = new DirectoryInfo(start);
            while (dir is not null)
            {
                string path = Path.Combine(dir.FullName, ArchiveRelativePath);
                if (File.Exists(path)) return path;

                dir = dir.Parent;
            }
        }

        return null;
    }

    /// <summary>
    /// Builds the level's population data (towns, buildings, biomes, roads and appearances).
    /// </summary>
    static PopulationData BuildPopulationData(GameInstall install, GameDatabase db, WorldLevelData levels,
        BuildingLayouts layouts, Func<float, float, float> height)
    {
        var buildings = TownBuildings.Build(db, levels, layouts, (x, z) => height((float)x, (float)z));
        var biomes = BiomeMap.Create(db, WeatherAreas.Load(install));
        return PopulationData.Create(db, levels.Towns().ToList(), new GeneratedAppearances(db, install.Root),
            biomes: biomes, buildings: buildings, roads: levels.Roads(), townZones: levels.TownZones(), level: levels.Level);
    }

    /// <summary>
    /// Builds the mineable resource nodes around the world.
    /// </summary>
    static FoliageResourceNodes BuildResourceNodes(GameInstall install, GameDatabase db, WorldLevelData levels)
    {
        var assets = new AssetLocator(install);
        var world = new FoliageWorld(install, db, levels, FoliageCatalog.Load(db));
        return new FoliageResourceNodes(world, db, name => assets.Find(name));
    }

    /// <summary>
    /// Seeds the save's player buildings into <see cref="NavSystem.Runtime"/> before loading the 3x3 zone navmeshes so each zone hits the on-disk
    /// cache with the final building hash instead of building twice, and wires building sight.
    /// </summary>
    static NavSystem LoadNavmesh(GameInstall install, GameDatabase db, WorldLevelData levels, BuildingLayouts layouts,
        PopulationData data, SaveGame save, IEnumerable<ZoneCoordinate> zones, Func<float, float, float> height)
    {
        var nav = new NavSystem(install, db, levels, height);
        nav.Walkability.Roads = data.Roads;
        data.Layouts = layouts;
        data.Sight = new BuildingSight(install, db, levels, layouts);

        SeedNavmeshBuildings(db, data, save, nav);
        Task.WhenAll(zones.Select(z => (Task)nav.LoadZone(z))).Wait();
        return nav;
    }

    /// <summary>
    /// Gathers synchronous building collision around <paramref name="start"/> before the first tick.
    /// </summary>
    static RagdollGeometry LoadCollision(GameInstall install, GameDatabase db, WorldLevelData levels,
        Func<float, float, float> height, NavSystem nav, Vector3 start)
    {
        var geometry = new RagdollGeometry(install, db, levels, height, nav.Runtime, synchronous: true);
        var reach = new Vector3(CollisionReach, 0, CollisionReach);
        var triangles = new List<Vector3>();
        geometry.Buildings(start - reach, start + reach, triangles);
        return geometry;
    }

    /// <summary>
    /// Finds the first CHARACTER record matching <c>Bandit</c> (same match order as PlayBench's default <c>--scene-npc Bandit</c>).
    /// </summary>
    static string? FindBanditRecordId(GameDatabase db)
    {
        var chars = db.OfType(FcsRecordType.Character);
        var exact = chars.FirstOrDefault(r => string.Equals(r.Name, "Dust Bandit", StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return exact.StringId;

        return chars.FirstOrDefault(r => r.Name.Contains("Bandit", StringComparison.OrdinalIgnoreCase))?.StringId;
    }

    /// <summary>
    /// Registers the save's player buildings on <paramref name="nav"/> before any zone loads so the initial zone load matches the cached
    /// building hash on disk without a second rebuild pass.
    /// </summary>
    static void SeedNavmeshBuildings(GameDatabase db, PopulationData data, SaveGame save, NavSystem nav)
    {
        var walk = new NavAdapter(nav.Walkability);
        var options = new StandardSystemOptions
        {
            SynchronousPaths = true,
            Population = new PopulationSettings { Background = false },
        };

        using var probe = new World(new WorldSettings { Threads = 1, PublishSnapshots = false }, walk,
            StandardSystems.Build(data, walk, options).Systems);
        probe.Fixtures.Doors = walk;
        SaveLoader.Load(probe, save, data, new SaveLoadOptions
        {
            ResetRelations = true,
            ApplyRelations = true,
            Appearances = data.Appearances,
        });

        var build = BuildingBuildData.LoadAll(db)
            .GroupBy(b => b.Id, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var placements = probe.Buildings.All
            .Where(site => InNavmesh(site, build))
            .Select(site => SitePlacement(site, probe.Player.Faction))
            .ToList();
        nav.AddRuntimeBuildings(placements).Wait();
    }

    /// <summary>
    /// Whether a build site belongs in the navmesh.
    /// </summary>
    static bool InNavmesh(Simulation.Construction.BuildSite site, Dictionary<string, BuildingBuildData> build)
    {
        if (!build.TryGetValue(site.Record, out var data) || data.PathMode == 0) return false;

        return site.LevelPlacement is not null || site.Complete || data.BuildThreshold == 0;
    }

    /// <summary>
    /// Converts a build site to its navmesh placement.
    /// </summary>
    static BuildingPlacement SitePlacement(Simulation.Construction.BuildSite site, int playerFaction)
    {
        bool mine = site.Owner == playerFaction;
        if (site.LevelPlacement is { } level)
            return level with { Key = site.Id, WorldY = site.Position.Y, DestroyedOverride = site.Destroyed, PlayerOwned = mine };

        var zone = WorldLayout.ZoneOf(site.Position.X, site.Position.Z);
        return new(zone, site.Id, site.Record, site.Position, site.Rotation, null, site.Position.Y)
        {
            Key = site.Id,
            Contained = site.Parent is not null,
            ContainerId = site.Parent,
            PlayerOwned = mine,
        };
    }

    /// <summary>
    /// Position of the first player character in the save.
    /// </summary>
    static Vector3 SavedStart(SaveGame save) => save.Characters.First(c => c.Platoon.FactionId == save.PlayerFaction!.Id).Position;

    #endregion

    #region World creation

    /// <summary>
    /// Constructs a fresh headless <see cref="World"/> from the cached <c>stress-base</c> save and warms up population around the squad leader.
    /// </summary>
    public World CreateWorld(bool publishSnapshots = true, bool synchronousPaths = true, int? threads = null, ulong seed = 0)
    {
        var options = new StandardSystemOptions
        {
            SynchronousPaths = synchronousPaths,
            Dialogue = new Simulation.Dialogue.DialogueSettings { AmbientEvents = true },
            Population = new PopulationSettings { Background = false },
            RagdollEnvironment = _buildings,
            Ragdolls = _rigs,
            AnimationLengths = _lengths,
        };

        var settings = new WorldSettings
        {
            Seed = seed,
            MinPartitionSize = 128,
            Threads = Math.Max(1, threads ?? DefaultThreads),
            PublishSnapshots = publishSnapshots,
        };

        var world = new World(settings, _walk, StandardSystems.Build(_data, _walk, options).Systems);
        world.Fixtures.Doors = _walk;

        SaveLoader.Load(world, _save, _data, new SaveLoadOptions
        {
            ResetRelations = true,
            ApplyRelations = true,
            Appearances = _data.Appearances,
        });

        world.Commands.Enqueue(new GateRegionsCommand(_nav.LabelGates()) { Tick = world.Tick });
        var focus = FocusOf(world);
        world.Commands.Enqueue(new FocusCommand(focus) { Tick = world.Tick });

        for (int step = 0; step < LoadingSteps; step++)
        {
            if (world.PreparePopulation(focus)) break;
        }

        return world;
    }

    /// <summary>
    /// Advances a fresh <paramref name="world"/> into the starting state of <paramref name="scenario"/> so measurement starts in steady activity.
    /// </summary>
    public void WarmUpScenario(World world, StressScenario scenario, int settleTicks = 30)
    {
        for (int i = 0; i < settleTicks; i++) world.RunTick();
        if (scenario == StressScenario.Idle) return;

        SpawnFightEnemies(world);
        for (int i = 0; i < 30; i++) world.RunTick();

        OrderSquadAttackNearestEnemy(world);
        for (int i = 0; i < 30; i++) world.RunTick();
    }

    /// <summary>
    /// Enqueues one wave of random move orders around the leader (same pattern as PlayBench's <c>paths</c> segment).
    /// </summary>
    public static void EnqueueRandomPaths(World world, Random random, int waveIndex)
    {
        var at = FocusOf(world);
        var squad = PlayerSquadMembers(world);
        if (squad.Count == 0) return;

        if (waveIndex % 3 == 0)
        {
            world.Commands.Enqueue(new MoveOrder(squad, Somewhere(at, random)) { Tick = world.Tick });
            return;
        }

        foreach (var id in squad)
            world.Commands.Enqueue(new MoveOrder([id], Somewhere(at, random)) { Tick = world.Tick });
    }

    /// <summary>
    /// Builds deterministic <c>(From, To)</c> path queries from player characters in <paramref name="world"/> to random targets 200-2000 units away.
    /// </summary>
    public static (Vector3 From, Vector3 To)[] SamplePathQueries(World world, int count, int seed = 1)
    {
        var random = new Random(seed);
        var starts = new List<Vector3>();
        var table = world.Characters;
        for (int i = 0; i < table.HighWater; i++)
        {
            ref readonly var hot = ref table.Previous[i];
            if (!hot.Alive) continue;
            if (table.Cold(i) is { IsPlayer: true }) starts.Add(hot.Position);
        }

        if (starts.Count == 0) starts.Add(FocusOf(world));

        var queries = new (Vector3 From, Vector3 To)[count];
        for (int i = 0; i < count; i++)
        {
            var from = starts[i % starts.Count];
            queries[i] = (from, Somewhere(from, random));
        }

        return queries;
    }

    /// <summary>
    /// Spawns six bandits beside the player squad leader (same offsets as PlayBenchScript.FightBegin).
    /// </summary>
    void SpawnFightEnemies(World world)
    {
        if (_banditRecordId is null) return;

        var at = FocusOf(world);
        for (int k = 0; k < 6; k++)
        {
            var pos = new Vector2(at.X + 50 + 15 * (k % 3), at.Z - 20 + 20 * (k / 3));
            world.Commands.Enqueue(new DebugSpawn(_banditRecordId, pos) { Tick = world.Tick });
        }
    }

    /// <summary>
    /// Orders the player squad to attack the nearest non-player character within 150 units (PlayBenchScript.FightOnBegin).
    /// </summary>
    static void OrderSquadAttackNearestEnemy(World world)
    {
        var at = FocusOf(world);
        var table = world.Characters;
        CharacterId best = CharacterId.None;
        float bestDistSq = 150f * 150f;

        for (int i = 0; i < table.HighWater; i++)
        {
            ref readonly var hot = ref table.Previous[i];
            if (!hot.Alive) continue;
            if (table.Cold(i) is not { IsPlayer: false }) continue;

            float d2 = Vector3.DistanceSquared(hot.Position, at);
            if (d2 >= bestDistSq) continue;

            bestDistSq = d2;
            best = new CharacterId(i, hot.Generation);
        }

        if (best.IsNone) return;

        var squad = PlayerSquadMembers(world);
        if (squad.Count > 0) world.Commands.Enqueue(new AttackOrder(squad, best) { Tick = world.Tick });
    }

    /// <summary>
    /// Every living player character's id in <paramref name="world"/>.
    /// </summary>
    static List<CharacterId> PlayerSquadMembers(World world)
    {
        var list = new List<CharacterId>();
        var table = world.Characters;
        for (int i = 0; i < table.HighWater; i++)
        {
            ref readonly var hot = ref table.Previous[i];
            if (!hot.Alive) continue;
            if (table.Cold(i) is { IsPlayer: true }) list.Add(new CharacterId(i, hot.Generation));
        }

        return list;
    }

    /// <summary>
    /// Focus position of the player squad leader, else the first living player character.
    /// </summary>
    static Vector3 FocusOf(World world)
    {
        if (world.Squads.Find(world.Player.Squad) is { Leader.IsNone: false } squad)
            return world.Characters.Previous[squad.Leader.Slot].Position;

        var table = world.Characters;
        for (int i = 0; i < table.HighWater; i++)
        {
            if (table.Previous[i].Alive && table.Cold(i) is { IsPlayer: true })
                return table.Previous[i].Position;
        }

        return Vector3.Zero;
    }

    /// <summary>
    /// Random point 200 to 2000 units from <paramref name="at"/> in a random direction.
    /// </summary>
    static Vector3 Somewhere(Vector3 at, Random random)
    {
        double angle = random.NextDouble() * 2 * Math.PI;
        double radius = 200 + random.NextDouble() * 1800;
        return at + new Vector3((float)(Math.Cos(angle) * radius), 0, (float)(Math.Sin(angle) * radius));
    }

    /// <summary>
    /// Disposes the shared building collision and foliage resource nodes.
    /// </summary>
    public void Dispose()
    {
        _buildings.Dispose();
        (_data.ResourceNodes as IDisposable)?.Dispose();
    }

    #endregion
}
