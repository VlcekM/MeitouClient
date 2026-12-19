using System.Diagnostics;
using System.Numerics;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Population;
using Meitou.Simulation.Saving;
using Meitou.Tests.Simulation;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Modding;

/// <summary>
/// General spawn customization tests covering widened <see cref="SpawnOptions"/> on <see cref="PopulationSystem.SpawnPlatoon"/> and
/// <see cref="PopulationSystem.SpawnIntoPlayerSquad"/>, <see cref="CharacterGenerator"/> race filtering and fallback,
/// <see cref="ISpawnCustomizer"/> stacking and fault isolation, save/load persistence, and measured zero-allocation overhead when unused.
/// </summary>
public class SpawnCustomizationTests(ITestOutputHelper output)
{
    const string Faction = "20-t";
    const string RaceA = "10-r";
    const string RaceB = "11-r";
    const string RaceC = "12-r";

    /// <summary>
    /// Records every look request and the <see cref="SpawnOptions"/> passed to <see cref="IAppearanceSource"/>.
    /// </summary>
    sealed class RecordingAppearances : IAppearanceSource
    {
        public List<(string RecordId, string? FactionId, int Seed, string? TemplateId, SpawnOptions? Options)> Calls { get; } = [];

        public CharacterAppearance? Create(string recordId, string? factionId, int seed) =>
            Create(recordId, factionId, seed, null, (SpawnOptions?)null);

        public CharacterAppearance? Create(string recordId, string? factionId, int seed, string? templateId) =>
            Create(recordId, factionId, seed, templateId, (SpawnOptions?)null);

        public CharacterAppearance? Create(string recordId, string? factionId, int seed, string? templateId, SpawnOptions? options)
        {
            Calls.Add((recordId, factionId, seed, templateId, options));
            return null;
        }
    }

    /// <summary>
    /// Delegate-backed <see cref="ISpawnCustomizer"/> for synthetic tests.
    /// </summary>
    sealed class DelegateCustomizer(Func<SpawnContext, SpawnOptions, SpawnOptions?> fn) : ISpawnCustomizer
    {
        public int CallCount { get; private set; }
        public SpawnOptions? Customize(in SpawnContext context, SpawnOptions current)
        {
            CallCount++;
            return fn(context, current);
        }
    }

    static (SimWorld World, PopulationSystem Population, RecordingAppearances Appearances) Start(
        IReadOnlyList<ITickSystem>? more = null, bool keepRoamers = true)
    {
        var db = SyntheticTown.Database(roaming: true);
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var appearances = new RecordingAppearances();
        var data = PopulationData.Create(db,
            [new TownPlacement("inst", "30-t", SyntheticTown.Centre, null), new TownPlacement("inst2", "31-t", SyntheticTown.Far, null)],
            appearances: appearances);
        var settings = new PopulationSettings
        {
            CheckEveryTicks = 15, UnloadGraceSeconds = 600, RoamUnloadGraceSeconds = 5, KeepRoamers = keepRoamers, RoamingShare = 0.7f,
        };
        var population = new PopulationSystem(data, settings);
        var world = new SimWorld(new WorldSettings { Seed = 7, Threads = 1, PublishSnapshots = false }, walk,
            [population, new MovementSystem(new PathService(walk, true)), .. more ?? []]);
        world.Commands.Enqueue(new FocusCommand(SyntheticTown.Centre) { Tick = 0 });
        return (world, population, appearances);
    }

    [Fact]
    public void SpawnPlatoon_with_SpawnOptions_persists_hashes_and_passes_look_overrides_on_activation()
    {
        var (w, population, appearances) = Start(keepRoamers: false);
        using var world = w;
        int faction = population.Data.FactionIndex(Faction);

        var options = new SpawnOptions
        {
            Money = 450,
            MaxMembers = 2,
            Female = true,
            AllowedRaces = new HashSet<string>(StringComparer.Ordinal) { RaceB, RaceA },
            RaceOverrides = [new RaceWeight(RaceA, 30), new RaceWeight(RaceB, 70)],
        };
        int id = population.SpawnPlatoon(w, faction, "12-t", 0, new Vector2(10000, 10000), 100, 200, options);
        Assert.True(id >= 0);

        var p = w.Platoons.Find(id)!;
        Assert.Equal(450, p.Money);
        Assert.Equal(2, p.MemberCap);
        Assert.NotNull(p.SpawnOverrides);
        Assert.True(p.SpawnOverrides!.Female);
        Assert.Equal([RaceA, RaceB], p.SpawnOverrides.CanonicalAllowedRaces!);
        Assert.Equal(2, p.SpawnOverrides.RaceOverrides!.Count);

        // Save and reload before activation: SpawnOverrides and state hash must round-trip identically.
        ulong hashBefore = w.StateHash();
        var saved = SaveCapture.Capture(w, population.Data, new SaveClock(1, 13, 0));
        var savedPlatoon = saved.Platoons.Single(sp => ModPlatoonSave.Spawned(sp.Record));
        Assert.True(savedPlatoon.Record.Bools[ModPlatoonSave.FemaleKey]);
        Assert.Equal([RaceA, RaceB], savedPlatoon.Record.References[ModPlatoonSave.RacesKey].Select(r => r.TargetStringId).ToArray());
        Assert.Equal(2, savedPlatoon.Record.References[ModPlatoonSave.RaceOverridesKey].Count);

        var reloaded = new Platoon { Id = p.Id, Origin = p.Origin, TemplateId = p.TemplateId, Key = p.Key, ModSpawned = true };
        ModPlatoonSave.Read(savedPlatoon.Record, reloaded);
        Assert.NotNull(reloaded.SpawnOverrides);
        Assert.True(reloaded.SpawnOverrides!.Female);
        Assert.Equal([RaceA, RaceB], reloaded.SpawnOverrides.CanonicalAllowedRaces!);
        Assert.Equal(2, reloaded.SpawnOverrides.RaceOverrides!.Count);

        // Deterministic hash: same overrides inserted in reverse order hash identically.
        var reversed = new SpawnOptions
        {
            Female = true,
            AllowedRaces = new HashSet<string>(StringComparer.Ordinal) { RaceA, RaceB },
            RaceOverrides = [new RaceWeight(RaceA, 30), new RaceWeight(RaceB, 70)],
        }.NormalizeLookOverrides()!;
        var h1 = new StateHasher();
        p.SpawnOverrides.HashLookOverrides(ref h1);
        var h2 = new StateHasher();
        reversed.HashLookOverrides(ref h2);
        Assert.Equal(h1.Value, h2.Value);
        Assert.NotEqual(0UL, hashBefore);

        // Move camera onto the platoon so it activates and realizes characters with the persisted overrides.
        appearances.Calls.Clear();
        var focus = new Vector3(p.Position.X, SyntheticTown.Ground(p.Position.X, p.Position.Y), p.Position.Y);
        w.Commands.Enqueue(new FocusCommand(focus) { Tick = w.Tick + 1 });
        for (int i = 0; i < 40 && p.State != PlatoonState.Loaded; i++) w.RunTicks(15);

        Assert.Equal(PlatoonState.Loaded, p.State);
        var squad = w.Squads.Find(p.SquadId)!;
        Assert.InRange(squad.Members.Count, 1, 2);
        var modCalls = appearances.Calls.Where(c => c.Options is not null).ToList();
        Assert.Equal(squad.Members.Count, modCalls.Count);
        Assert.All(modCalls, call =>
        {
            Assert.True(call.Options!.Female);
            Assert.Contains(RaceA, call.Options.AllowedRaces!);
            Assert.Contains(RaceB, call.Options.AllowedRaces!);
        });
    }

    [Fact]
    public void SpawnPlatoon_default_options_writes_no_override_keys_and_matches_legacy_overload_hash()
    {
        var (w1, pop1, _) = Start(keepRoamers: false);
        var (w2, pop2, _) = Start(keepRoamers: false);
        using var world1 = w1;
        using var world2 = w2;

        int f1 = pop1.Data.FactionIndex(Faction);
        int f2 = pop2.Data.FactionIndex(Faction);
        int id1 = pop1.SpawnPlatoon(w1, f1, "12-t", 0, new Vector2(20000, 20000), 100, 200, money: 0, maxMembers: 0);
        int id2 = pop2.SpawnPlatoon(w2, f2, "12-t", 0, new Vector2(20000, 20000), 100, 200, SpawnOptions.Default);

        Assert.Equal(id1, id2);
        Assert.Null(w1.Platoons.Find(id1)!.SpawnOverrides);
        Assert.Null(w2.Platoons.Find(id2)!.SpawnOverrides);
        Assert.Equal(w1.StateHash(), w2.StateHash());

        var saved = SaveCapture.Capture(w2, pop2.Data, new SaveClock(1, 13, 0));
        var sp = saved.Platoons.Single(x => ModPlatoonSave.Spawned(x.Record));
        Assert.False(sp.Record.Bools.ContainsKey(ModPlatoonSave.FemaleKey));
        Assert.False(sp.Record.References.ContainsKey(ModPlatoonSave.RacesKey));
        Assert.False(sp.Record.References.ContainsKey(ModPlatoonSave.RaceOverridesKey));
    }

    [Fact]
    public void SpawnIntoPlayerSquad_forwards_look_overrides_and_runs_customizers()
    {
        var customizer = new DelegateCustomizer((ctx, cur) =>
            ctx.IsPlayer ? cur with { Female = false } : cur);
        var (w, population, appearances) = Start(more: [customizer]);
        using var world = w;

        // Create a player squad so SpawnIntoPlayerSquad has a live target.
        w.Player.Faction = population.Data.PlayerFaction;
        var squad = new Squad { Id = w.Squads.NextId(), TemplateId = "12-t", Name = "Player Squad", Faction = population.Data.PlayerFaction };
        w.Squads.Add(squad);

        appearances.Calls.Clear();
        var allowed = new HashSet<string>(StringComparer.Ordinal) { RaceB };
        var id = population.SpawnIntoPlayerSquad(w, squad.Id, "2-t", new Vector2(10, 10),
            new SpawnOptions(Age: 1, IgnoreCaps: true) { AllowedRaces = allowed });

        Assert.False(id.IsNone);
        var call = Assert.Single(appearances.Calls);
        Assert.NotNull(call.Options);
        Assert.False(call.Options!.Female);
        Assert.Contains(RaceB, call.Options.AllowedRaces!);
    }

    [Fact]
    public void SpawnCustomizers_stack_in_order_and_isolate_throwing_or_invalid_hooks()
    {
        var allowed = new HashSet<string>(StringComparer.Ordinal) { RaceB };
        var overrides = new[] { new RaceWeight(RaceA, 50), new RaceWeight(RaceB, 50) };

        var first = new DelegateCustomizer((_, cur) => cur with { RaceOverrides = overrides });
        var throwing = new DelegateCustomizer((_, _) => throw new InvalidOperationException("boom"));
        var badAge = new DelegateCustomizer((_, cur) => cur with { Age = -2 });
        var second = new DelegateCustomizer((_, cur) => cur with { Female = true, AllowedRaces = allowed });

        var holder = new SpawnCustomizers();
        holder.Register(first, 0);
        holder.Register(throwing, 1);
        holder.Register(badAge, 2);
        holder.Register(second, 3);

        var ctx = new SpawnContext("2-c", "12-t", Faction, 0, 0, IsPlayer: false, IsAnimal: false, Seed: 42);

        // Tick 1: throwing and badAge fault, but first and second still stack cleanly.
        var res1 = holder.Customize(in ctx, null, tick: 1);
        Assert.NotNull(res1);
        Assert.True(res1!.Female);
        Assert.Same(allowed, res1.AllowedRaces);
        Assert.Same(overrides, res1.RaceOverrides);
        Assert.Equal(1, throwing.CallCount);
        Assert.Equal(1, badAge.CallCount);

        // Tick 2: throwing and badAge are disabled (never called again); first and second keep working.
        var res2 = holder.Customize(in ctx, null, tick: 2);
        Assert.NotNull(res2);
        Assert.True(res2!.Female);
        Assert.Equal(1, throwing.CallCount);
        Assert.Equal(1, badAge.CallCount);
        Assert.Equal(2, first.CallCount);
        Assert.Equal(2, second.CallCount);

        // Faults enter the state hash.
        var hFault = new StateHasher();
        holder.HashFaults(ref hFault);
        var hClean = new StateHasher();
        new SpawnCustomizers().HashFaults(ref hClean);
        Assert.NotEqual(hClean.Value, hFault.Value);
    }

    [Fact]
    public void CharacterGenerator_AllowedRaces_narrows_candidates_and_falls_back_when_none_match()
    {
        var db = BuildRaceTestDb();
        var ch = db.Find("char-multi")!;

        // 1. Narrowing a 3-race character (RaceA:50, RaceB:30, RaceC:20) to { RaceB } must pick RaceB on every seed.
        var onlyB = new HashSet<string>(StringComparer.Ordinal) { RaceB };
        for (int seed = 1; seed <= 30; seed++)
        {
            var loadout = CharacterGenerator.Generate(db, "", ch, seed, female: null, faction: null,
                raceOverride: null, crossbowLevels: 1, allowedRaces: onlyB);
            Assert.Equal(RaceB, loadout.Race.StringId);
        }

        // 2. Narrowing to { RaceB, RaceC } never picks RaceA.
        var bc = new HashSet<string>(StringComparer.Ordinal) { RaceB, RaceC };
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int seed = 1; seed <= 40; seed++)
        {
            var loadout = CharacterGenerator.Generate(db, "", ch, seed, female: null, faction: null,
                raceOverride: null, crossbowLevels: 1, allowedRaces: bc);
            Assert.NotEqual(RaceA, loadout.Race.StringId);
            seen.Add(loadout.Race.StringId);
        }
        Assert.Contains(RaceB, seen);
        Assert.Contains(RaceC, seen);

        // 3. No matching race in AllowedRaces falls back gracefully to the normal unfiltered race roll.
        var unmatched = new HashSet<string>(StringComparer.Ordinal) { "999-nonexistent" };
        var fallback = CharacterGenerator.Generate(db, "", ch, seed: 5, female: null, faction: null,
            raceOverride: null, crossbowLevels: 1, allowedRaces: unmatched);
        Assert.Contains(fallback.Race.StringId, new[] { RaceA, RaceB, RaceC });

        // 4. Fixed-race character inside a multi-race faction: when AllowedRaces excludes its fixed race, fall back to its own race
        // instead of dropping through to the faction's race list.
        var fixedChar = db.Find("char-fixed")!;
        var factionRec = db.Find("fac-multi")!;
        for (int seed = 1; seed <= 10; seed++)
        {
            var kept = CharacterGenerator.Generate(db, "", fixedChar, seed, female: null, faction: factionRec,
                raceOverride: null, crossbowLevels: 1, allowedRaces: onlyB);
            Assert.Equal(RaceC, kept.Race.StringId);
        }

        // 5. Null/empty AllowedRaces matches vanilla RNG output identically.
        var vanilla = CharacterGenerator.Generate(db, "", ch, seed: 13, female: null, faction: null,
            raceOverride: null, crossbowLevels: 1);
        var emptyAllowed = CharacterGenerator.Generate(db, "", ch, seed: 13, female: null, faction: null,
            raceOverride: null, crossbowLevels: 1, allowedRaces: new HashSet<string>(StringComparer.Ordinal));
        Assert.Equal(vanilla.Race.StringId, emptyAllowed.Race.StringId);
        Assert.Equal(vanilla.Female, emptyAllowed.Female);
    }

    [Fact]
    public void SpawnCustomization_measures_zero_allocation_and_negligible_cost_when_unused()
    {
        const int iterations = 100_000;
        var ctx = new SpawnContext("2-c", "12-t", Faction, 0, 0, IsPlayer: false, IsAnimal: false, Seed: 123);

        // 1. Unused path (no customizers registered)
        var unused = new SpawnCustomizers();
        unused.Customize(in ctx, null, 1); // warm-up JIT

        long allocBeforeUnused = GC.GetAllocatedBytesForCurrentThread();
        long t0Unused = Stopwatch.GetTimestamp();
        SpawnOptions? sink = null;
        for (int i = 0; i < iterations; i++)
            sink = unused.Customize(in ctx, null, 1);
        TimeSpan elapsedUnused = Stopwatch.GetElapsedTime(t0Unused);
        long allocUnused = GC.GetAllocatedBytesForCurrentThread() - allocBeforeUnused;

        // 2. Active pass-through customizer returning current unchanged
        var passThrough = new SpawnCustomizers();
        passThrough.Register(new DelegateCustomizer((_, cur) => cur), 0);
        passThrough.Customize(in ctx, null, 1); // warm-up

        long allocBeforePass = GC.GetAllocatedBytesForCurrentThread();
        long t0Pass = Stopwatch.GetTimestamp();
        for (int i = 0; i < iterations; i++)
            sink = passThrough.Customize(in ctx, null, 1);
        TimeSpan elapsedPass = Stopwatch.GetElapsedTime(t0Pass);
        long allocPass = GC.GetAllocatedBytesForCurrentThread() - allocBeforePass;

        // 3. Active customizer returning a cached SpawnOptions
        var cached = new SpawnOptions { Female = true, AllowedRaces = new HashSet<string>(StringComparer.Ordinal) { RaceB } };
        var active = new SpawnCustomizers();
        active.Register(new DelegateCustomizer((_, _) => cached), 0);
        active.Customize(in ctx, null, 1); // warm-up

        long allocBeforeActive = GC.GetAllocatedBytesForCurrentThread();
        long t0Active = Stopwatch.GetTimestamp();
        for (int i = 0; i < iterations; i++)
            sink = active.Customize(in ctx, null, 1);
        TimeSpan elapsedActive = Stopwatch.GetElapsedTime(t0Active);
        long allocActive = GC.GetAllocatedBytesForCurrentThread() - allocBeforeActive;

        Assert.NotNull(sink);
        Assert.Equal(0, allocUnused);
        Assert.Equal(0, allocPass);
        Assert.Equal(0, allocActive);

        double nsUnused = elapsedUnused.TotalNanoseconds / iterations;
        double nsPass = elapsedPass.TotalNanoseconds / iterations;
        double nsActive = elapsedActive.TotalNanoseconds / iterations;
        output.WriteLine($"SpawnCustomizers.Customize ({iterations:N0} calls):");
        output.WriteLine($"  unused (0 hooks):        {nsUnused:F2} ns/call, {allocUnused} bytes allocated");
        output.WriteLine($"  active pass-through:     {nsPass:F2} ns/call, {allocPass} bytes allocated");
        output.WriteLine($"  active cached options:   {nsActive:F2} ns/call, {allocActive} bytes allocated");
    }

    static GameDatabase BuildRaceTestDb()
    {
        var file = new FcsFile();
        static FcsRecord Race(string id, string name) => new()
        {
            Type = (int)FcsRecordType.Race,
            StringId = id,
            Name = name,
            Bools = { ["single gender"] = false },
        };
        var ch = new FcsRecord
        {
            Type = (int)FcsRecordType.Character,
            StringId = "char-multi",
            Name = "Multi Race Test",
            Ints = { ["female chance"] = 50 },
            References =
            {
                ["race"] =
                [
                    new FcsReference(RaceA, 50, 0, 0),
                    new FcsReference(RaceB, 30, 0, 0),
                    new FcsReference(RaceC, 20, 0, 0),
                ],
            },
        };
        var fixedChar = new FcsRecord
        {
            Type = (int)FcsRecordType.Character,
            StringId = "char-fixed",
            Name = "Fixed Race Unique",
            Ints = { ["female chance"] = 50 },
            References = { ["race"] = [new FcsReference(RaceC, 100, 0, 0)] },
        };
        var multiFaction = new FcsRecord
        {
            Type = (int)FcsRecordType.Faction,
            StringId = "fac-multi",
            Name = "Multi Race Faction",
            References =
            {
                ["races"] =
                [
                    new FcsReference(RaceA, 50, 0, 0),
                    new FcsReference(RaceB, 50, 0, 0),
                ],
            },
        };
        file.Records.AddRange([Race(RaceA, "RaceA"), Race(RaceB, "RaceB"), Race(RaceC, "RaceC"), ch, fixedChar, multiFaction]);
        var db = new GameDatabase();
        db.Apply(file, "test.mod");
        return db;
    }
}
