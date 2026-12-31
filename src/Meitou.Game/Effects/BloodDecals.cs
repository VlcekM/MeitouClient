using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Ogre;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Game.Audio;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Objects;
using Meitou.Game.Rendering.Particles;
using Meitou.Game.Rendering.Terrain;
using Meitou.Simulation;
using Meitou.Simulation.Replication;

namespace Meitou.Game.Effects;

/// <summary>
/// The blood on the ground (docs/game/blood-decals.md): with the game's <c>Blood</c> setting on, the simulation's <see cref="World.BloodMarks"/>
/// become terrain decals in a <see cref="TerrainDecalStore"/> that ages with game time, drawn by the world frame's <see cref="TerrainDecalRenderer"/>
/// near the eye at <c>Decal Resolution</c> (the install's <c>settings.cfg</c>). Display only: the simulation is not affected.
/// </summary>
sealed partial class BloodDecals(GameHost host)
{
    #region Blood

    /// <summary>
    /// The <c>Blood</c> resource group's folders by decal type (<see cref="TerrainDecalType"/>), the game's names for them.
    /// </summary>
    static readonly string[] BloodFolders = ["line", "splash", "pool", "smear"];

    /// <summary>
    /// How far above the ground a mark is still left on it (an engine rule: a character on an upper floor of a building bleeds onto the floor, which
    /// has no decals).
    /// </summary>
    internal const float BloodAboveGround = 20;

    /// <summary>
    /// The terrain blood decals; null with the <c>Blood</c> setting off (<see cref="SetUpBlood"/>).
    /// </summary>
    internal TerrainDecalStore? DecalStore;
    /// <summary>
    /// The epoch of the world the store was emptied and hooked for (<see cref="BloodForNewWorld"/>); another starts afresh.
    /// </summary>
    long _bloodFor;
    /// <summary>
    /// The world tick the decals were last aged to.
    /// </summary>
    long _bloodTick;
    /// <summary>
    /// The shown game time (ticks plus the simulation's alpha) the debris last moved to.
    /// </summary>
    double _debrisClock;
    /// <summary>
    /// The blood picked up from terrain pools and carried a few steps.
    /// </summary>
    readonly BloodFootprints _footprints = new(host);
    /// <summary>
    /// The random of every blood decal, debris piece and spark (a look only, not the simulation's).
    /// </summary>
    internal readonly Random BloodRandom = new();

    /// <summary>
    /// The default <c>blood colour</c> (RACE, 0x800000), the red the blood particles' textures already are.
    /// </summary>
    const uint DefaultBloodColour = 0x800000;

    /// <summary>
    /// GPU context retained from <see cref="SetUpBlood"/> so blood decals can initialize immediately if the Blood setting is enabled at runtime.
    /// </summary>
    IGpuContext? _context;

    /// <summary>
    /// Reusable buffer for querying walkable floor heights under a surface blood mark (<see cref="FloorHeightAt"/>).
    /// </summary>
    readonly List<float> _floorHeights = [];

    /// <summary>
    /// Whether blood decals were active on the previous frame (cleared once when disabled at runtime).
    /// </summary>
    bool _bloodWasOn;

    /// <summary>
    /// Last <see cref="Host.Replays.ReplaySession.SeekGeneration"/> synchronized with the effect pools.
    /// </summary>
    int _replaySeekGen;

    /// <summary>
    /// Persistent blood mark count last rebuilt into <see cref="DecalStore"/> during replay scrubbing (-1: unbuilt).
    /// </summary>
    int _lastRebuiltBloodCount = -1;

    /// <summary>
    /// Whether a deferred replay blood rebuild is waiting for the scrub throttle or slider release.
    /// </summary>
    bool _bloodRebuildPending;

    /// <summary>
    /// Timestamp (<see cref="Environment.TickCount64"/>) of the last replay blood decal rebuild during an active slider drag.
    /// </summary>
    long _lastBloodRebuildMs;

    /// <summary>
    /// Minimum milliseconds between full GPU terrain-decal rebuilds while the user is actively dragging a replay slider.
    /// </summary>
    const long ScrubBloodThrottleMs = 120;

    /// <summary>
    /// Reusable scratch buffer for rebuilding persistent blood marks on a replay seek.
    /// </summary>
    readonly List<(long Tick, BloodMark Mark)> _replayBloodScratch = [];

    /// <summary>
    /// Live world blood state stashed while temporarily inside live-rewind Replay Mode so returning to live restores decals and gear blood untouched.
    /// </summary>
    LiveBloodStash? _liveStash;

    /// <summary>
    /// Snapshot of live-world blood decals and weapon/gear stains stashed across live rewind.
    /// </summary>
    sealed record LiveBloodStash(
        List<TerrainDecal> TerrainDecals,
        List<SurfaceBloodDecal> SurfaceDecals,
        List<(long Key, float Amount, float Wet, Vector3 Colour, bool Back)> WeaponBlood,
        List<(long Key, float[] Levels)> WornStains);

    /// <summary>
    /// Whether the blood prints want footfalls this frame: the switch is on and there is blood on the terrain to step in.
    /// </summary>
    internal bool WantsFootfalls => _footprints.Wanted(DecalStore);

    /// <summary>
    /// Whether the blood prints want the character <paramref name="c"/>'s footfalls: it stands by blood or still has some on a sole.
    /// </summary>
    internal bool WantsFootfallsOf(CharacterSnapshot c) => DecalStore is { } store && _footprints.Wants(store, c);

    /// <summary>
    /// Whether blood decals are enabled (Meitou setting, seeded from Kenshi's <c>settings.cfg</c> <c>Blood</c>, default on).
    /// </summary>
    bool BloodEnabled => host.Config.Blood ?? AudioSystem.Setting(host.Install, "Blood", 1) != 0;

    /// <summary>
    /// A human footfall found from the posed body by the ground trails: the blood prints wet that foot or leave a print there.
    /// </summary>
    internal void Footfall(in Footfall step)
    {
        if (BloodEnabled && DecalStore is { } store) _footprints.Footfall(store, step);
    }

    /// <summary>
    /// Makes the debris renderer, and makes the blood decal store and renderer when the Blood setting is on (missing: on).
    /// </summary>
    internal void SetUpBlood(IGpuContext context)
    {
        _context = context;
        // Made now: its shaders compile here, not at the first burst. A world with no object renderer (the flat sandbox) still textures its debris:
        // without a resolver every bolt and piece would be drawn in the untextured colour.
        var resolver = host.Gpu.Objects?.Resolver ?? new MaterialResolver(host.Scene.Database, host.Assets.Materials, host.Assets);
        host.Gpu.Debris ??= new DebrisRenderer(context, resolver, host.Assets.Find)
        {
            SharedTextures = () => host.Gpu.Characters?.Textures,
        };
        host.Gpu.Particles?.PrepareBursts(Debris.BurstSplash, Debris.BurstSpray, SparksSystem);
        if (BloodEnabled) EnsureDecals(context);
    }

    /// <summary>
    /// Creates the blood decal store and renderer if not yet created.
    /// </summary>
    void EnsureDecals(IGpuContext context)
    {
        if (host.Gpu.Decals is not null) return;

        var files = BloodTextureFiles(host.Assets.Configured);
        DecalStore = new TerrainDecalStore([.. files.Select(list => (IReadOnlyList<(int, int)>)[.. list.Select(DdsSize)])]);
        host.Gpu.Decals = TerrainDecalRenderer.Create(context, files);
        host.Gpu.Decals.Meitou = host.WorldOptions.MeitouBlood;
        host.Gpu.Decals.GroundHeight = (x, z) => host.Gpu.Terrain.HeightAt(x, z);
        host.Gpu.Decals.FloorHeightOf = FloorHeightAt;
        host.Gpu.Decals.Surfaces = host.WorldOptions.MeitouBloodSurfaces;
        host.Gpu.Decals.Resolution = (int)AudioSystem.Setting(host.Install, "Decal Resolution", 1024, 512, 2048);
        // The game never uses its Decal Range (docs/game/blood-decals.md), so a small one must not cut the blood here: it only widens the range.
        const float least = TerrainDecalRenderer.DefaultRange;
        host.Gpu.Decals.Range = AudioSystem.Setting(host.Install, "Decal Range", least, least, 5000);
        host.Gpu.DecalStore = DecalStore;
    }

    /// <summary>
    /// Projects a floor blood mark's height down to the highest walkable navmesh surface at or below <paramref name="at"/> (within 15 units, never
    /// snapping up to an upper storey), so ragdoll pelvis height does not float pools above interior floors, platforms, or gate platforms.
    /// </summary>
    float FloorHeightAt(Vector3 at)
    {
        if (host.Nav?.Walkability.World is not { } nav) return at.Y;

        _floorHeights.Clear();
        nav.HeightsAt(at.X, at.Z, _floorHeights);
        float best = float.NegativeInfinity;
        for (int i = 0; i < _floorHeights.Count; i++)
        {
            float h = _floorHeights[i];
            if (h <= at.Y + 2f && at.Y - h <= 15f && h > best) best = h;
        }

        return best > float.NegativeInfinity ? best : at.Y;
    }

    /// <summary>
    /// Once a frame: the marks of the ticks since the last frame into the store (bursts thrown), and the decals aged and the pieces moved by the
    /// game time they took.
    /// </summary>
    internal void UpdateBlood()
    {
        float tick = (float)host.Session.Simulation.TickSeconds;
        bool bloodOn = BloodEnabled;
        if (bloodOn && DecalStore is null && _context is not null) EnsureDecals(_context);

        // Handle replay seek/rewind resets BEFORE draining events or early returns so bursts, sparks, debris, trails, floaters and blood always rewind.
        if (host.Session is Host.Replays.ReplaySession replay)
        {
            if (_bloodFor != replay.Epoch)
            {
                BloodForNewWorld(null);
                ClearTransientEffects();
                _replaySeekGen = replay.SeekGeneration;
                _lastRebuiltBloodCount = -1;
                _bloodRebuildPending = false;
                if (replay.CurrentFrame > 0) RebuildReplayBlood(replay, tick, bloodOn);
            }
            else if (_replaySeekGen != replay.SeekGeneration)
            {
                _replaySeekGen = replay.SeekGeneration;
                ClearTransientEffects();
                int targetBlood = replay.BloodCountUpTo(replay.CurrentFrame);
                if (targetBlood != _lastRebuiltBloodCount) _bloodRebuildPending = true;
            }

            if (_bloodRebuildPending && (!replay.IsScrubbing || Environment.TickCount64 - _lastBloodRebuildMs >= ScrubBloodThrottleMs))
                RebuildReplayBlood(replay, tick, bloodOn);
        }

        UpdateBlockSparks();
        if (!bloodOn && _bloodWasOn)
        {
            DecalStore?.Clear();
            host.Gpu.Decals?.ClearSurfaces();
            host.Gpu.Decals?.ClearFootprints();
        }
        _bloodWasOn = bloodOn;

        if ((!bloodOn || DecalStore is null) && !host.Session.Luckyren && host.Debris.Pieces.Count == 0)
        {
            host.Session.Events.Want(EventStreams.Blood, false);
            host.Gpu.DebrisPieces.Clear();
            host.Debris.AddBolts();   // the bolts are drawn whatever the Blood setting
            host.Debris.AddTracers(tick);   // with their tracers
            host.Debris.UpdateFalls(tick);   // and the severed limbs falling
            host.Debris.AddRestingLimbs();   // and the severed limbs resting on the ground
            return;
        }
        if (_bloodFor != host.Session.Epoch) BloodForNewWorld(null);
        host.Session.Events.Want(EventStreams.Blood, true);
        while (host.Session.Events.TryTakeBloodMark(out var m))
        {
            if (m.Kind == BloodMarkKind.Explosion)
            {
                host.Debris.Burst(m);
                continue;
            }

            ApplyPersistentMark(in m, tick, bloodOn, BloodRandom);
        }

        RetryPendingWeapons();
        long ticks = host.Session.CommandTick - _bloodTick;
        _bloodTick = host.Session.CommandTick;
        if (ticks > 0 && DecalStore is { } aging && host.Gpu.Decals is { } decals)
        {
            aging.Age(ticks * tick, decals.Drawn);
            decals.AgeSurfaces(ticks * tick);
        }
        _footprints.Update(DecalStore);
        // The pieces move by the continuous visual tick clock so they fly smoothly at the display rate on both local worlds and replicas.
        double clock = host.Session.ShownTickPosition;
        host.Debris.UpdateDebris(tick, (float)Math.Clamp((clock - _debrisClock) * tick, 0, 0.5));
        _debrisClock = clock;
    }

    /// <summary>
    /// Applies one non-explosion blood mark to weapon blood, surface decals, and terrain decals using <paramref name="random"/>.
    /// </summary>
    void ApplyPersistentMark(in BloodMark m, float tick, bool bloodOn, Random random)
    {
        if (bloodOn && m.Kind == BloodMarkKind.Splash && m.Attacker is { } attacker && host.Gpu.Characters is { } crowd)
            crowd.WeaponHit(host.Characters.DrawKey(attacker), m.Colour, m.Amount);

        if (!bloodOn || DecalStore is not { } store) return;

        uint opaque = 0xFF000000 | Abgr(m.Colour);
        long who = (long)(uint)m.Who.Slot << 32 | (uint)m.Who.Generation;
        if (host.Gpu.Decals is { Surfaces: true } surfaces)
            SurfaceMark(surfaces, m, who, opaque, tick, random);   // the walls, floors and objects too, upper floors included
        if (m.Position.Y > host.Gpu.Terrain.HeightAt(m.Position.X, m.Position.Z) + BloodAboveGround) return;
        switch (m.Kind)
        {
            case BloodMarkKind.Pool:
                store.Bleed(who, m.Position, m.Amount, tick, opaque, random);
                break;
            case BloodMarkKind.Smear:
                store.Add(TerrainDecalType.Smear, m.Position, m.Direction, 0.2f, (uint)(Math.Clamp(m.Amount, 0, 1) * 255) << 24 | Abgr(m.Colour),
                    TerrainDecalStore.NewLife, random);
                break;
            case BloodMarkKind.Drip:
                store.Add(TerrainDecalType.Pool, m.Position, m.Direction, m.Amount, opaque, TerrainDecalStore.NewLife, random);
                break;
            case BloodMarkKind.Splash:
                store.Add(TerrainDecalType.Splash, m.Position, m.Direction, m.Amount, opaque, TerrainDecalStore.NewLife, random);
                break;
        }
    }

    /// <summary>
    /// Stashes the live world's blood decals and weapon/gear stains before entering live-rewind Replay Mode.
    /// </summary>
    internal void StashLiveBlood()
    {
        var terrain = DecalStore is { } store ? store.All.ToList() : [];
        var surfaces = host.Gpu?.Decals is { } decals ? decals.SavedSurfaces.ToList() : [];
        var weapons = host.Gpu?.Characters?.WeaponBloodNow() ?? [];
        var worn = host.Gpu?.Characters?.WornStainNow() ?? [];
        _liveStash = new LiveBloodStash(terrain, surfaces, weapons, worn);
    }

    /// <summary>
    /// Anchors blood tracking onto a newly entered live-rewind <paramref name="replay"/> starting at the live edge so existing decals remain
    /// intact until the player scrubs or steps backward.
    /// </summary>
    internal void BeginLiveRewind(Host.Replays.ReplaySession replay)
    {
        _bloodFor = replay.Epoch;
        _sparksFor = replay.Epoch;
        _replaySeekGen = replay.SeekGeneration;
        _lastRebuiltBloodCount = -1;
        _bloodRebuildPending = false;
        _bloodTick = replay.CommandTick;
        _debrisClock = replay.ShownTickPosition;
        replay.Events.Want(EventStreams.Blood, true);
        replay.Events.Want(EventStreams.Sparks, true);
    }

    /// <summary>
    /// Clears transient replay effects and restores the stashed live-world blood decals and weapon/gear stains when leaving live-rewind Replay Mode.
    /// </summary>
    internal void RestoreLiveBlood(Host.ClientSession live)
    {
        ClearTransientEffects();
        _bloodFor = live.Epoch;
        _sparksFor = live.Epoch;
        _lastRebuiltBloodCount = -1;
        _bloodRebuildPending = false;
        _bloodTick = live.CommandTick;
        _debrisClock = live.ShownTickPosition;

        var stash = _liveStash;
        _liveStash = null;
        if (stash is null) return;

        DecalStore?.Clear();
        host.Gpu?.Decals?.ClearSurfaces();
        host.Gpu?.Characters?.ClearGearBlood();

        if (DecalStore is { } store && stash.TerrainDecals.Count > 0) store.Load(stash.TerrainDecals);
        if (host.Gpu?.Decals is { } decals && stash.SurfaceDecals.Count > 0) decals.LoadSurfaces(stash.SurfaceDecals);
        if (host.Gpu?.Characters is { } crowd)
        {
            foreach (var w in stash.WeaponBlood) crowd.RestoreWeaponBlood(w.Key, w.Amount, w.Wet, w.Colour, w.Back);
            foreach (var s in stash.WornStains) crowd.RestoreWornStain(s.Key, s.Levels);
        }
    }

    /// <summary>
    /// Clears all transient visual effect pools (particle bursts, sparks, debris, bolt tracers, ground trails, splashes, footprints, floaters).
    /// </summary>
    internal void ClearTransientEffects()
    {
        host.Gpu?.Particles?.ClearBursts();
        host.Debris.ResetTransient();
        host.Trails.Reset();
        host.Splashes.Reset();
        host.Player.DamageFloaters.Floaters.Clear();
        _footprints.Clear();
        host.Gpu?.Decals?.ClearFootprints();
    }

    /// <summary>
    /// Clears persistent ground, surface, and weapon blood and deterministically replays all recorded blood marks up to
    /// <paramref name="replay"/>'s current frame so blood matches the exact playhead timestamp after any rewind or jump.
    /// </summary>
    void RebuildReplayBlood(Host.Replays.ReplaySession replay, float tick, bool bloodOn)
    {
        _bloodRebuildPending = false;
        _lastBloodRebuildMs = Environment.TickCount64;
        DecalStore?.Clear();
        host.Gpu?.Decals?.ClearSurfaces();
        host.Gpu?.Characters?.ClearGearBlood();
        _bloodTick = replay.CommandTick;
        _debrisClock = replay.ShownTickPosition;
        if (!bloodOn)
        {
            _lastRebuiltBloodCount = 0;
            return;
        }

        replay.CopyBloodUpTo(replay.CurrentFrame, _replayBloodScratch);
        _lastRebuiltBloodCount = _replayBloodScratch.Count;
        if (_replayBloodScratch.Count == 0) return;

        var deterministic = new Random(unchecked((int)replay.Metadata.StartTick ^ 0x51A7));
        long lastTick = _replayBloodScratch[0].Tick;
        for (int i = 0; i < _replayBloodScratch.Count; i++)
        {
            var (markTick, mark) = _replayBloodScratch[i];
            if (markTick > lastTick && DecalStore is { } store && host.Gpu?.Decals is { } decals)
            {
                float dt = (markTick - lastTick) * tick;
                store.Age(dt, decals.Drawn);
                decals.AgeSurfaces(dt);
                lastTick = markTick;
            }

            ApplyPersistentMark(in mark, tick, bloodOn: true, deterministic);
        }

        if (replay.CommandTick > lastTick && DecalStore is { } finalStore && host.Gpu?.Decals is { } finalDecals)
        {
            float dt = (replay.CommandTick - lastTick) * tick;
            finalStore.Age(dt, finalDecals.Drawn);
            finalDecals.AgeSurfaces(dt);
        }
    }

    /// <summary>
    /// One mark as the <c>bloodsurfaces</c> switch's decals (<see cref="TerrainDecalRenderer.Surfaces"/>); the same marks and sizes as the terrain's.
    /// </summary>
    void SurfaceMark(TerrainDecalRenderer surfaces, BloodMark m, long who, uint opaque, float tick, Random random)
    {
        switch (m.Kind)
        {
            case BloodMarkKind.Pool:
                surfaces.BleedSurface(who, m.Position, m.Amount, tick, opaque, random);
                break;
            case BloodMarkKind.Smear:
                surfaces.AddSurface(TerrainDecalType.Smear, m.Position, m.Direction, 0.2f,
                    (uint)(Math.Clamp(m.Amount, 0, 1) * 255) << 24 | Abgr(m.Colour), random);
                break;
            case BloodMarkKind.Drip:
                surfaces.AddSurface(TerrainDecalType.Pool, m.Position, m.Direction, m.Amount, opaque, random);
                break;
            case BloodMarkKind.Splash:
                surfaces.AddSurface(TerrainDecalType.Splash, m.Position, m.Direction, m.Amount, opaque, random);
                break;
        }
    }

    /// <summary>
    /// The store emptied for the session's world and hooked to its marks, then given the decals of the save's TERRAIN_DECALS record <paramref
    /// name="saved"/> when the world was loaded from one (the load calls it before the new world's first frame).
    /// </summary>
    internal void BloodForNewWorld(FcsRecord? saved)
    {
        host.Debris.Pieces.Clear();
        if (host.Gpu is not null) host.Gpu.DebrisPieces.Clear();
        host.Session.Events.Clear(EventStreams.Blood);
        _footprints.Clear();
        _bloodFor = host.Session.Epoch;
        _pendingWeapons = [];
        _bloodTick = host.Session.CommandTick;
        _debrisClock = host.Session.ShownTickPosition;
        if (DecalStore is not { } store) return;
        store.Clear();
        host.Gpu?.Decals?.ClearFootprints();
        host.Gpu?.Decals?.ClearSurfaces();
        host.Session.Events.Want(EventStreams.Blood, true);
        if (saved is null) return;
        store.Load(SaveDecals.Read(saved));
        host.Gpu?.Decals?.LoadSurfaces(SaveSurfaceDecals.Read(saved));   // the bloodsurfaces switch's marks (Meitou-only keys)
    }

    /// <summary>
    /// The store's decals and the surfaces' into the save's TERRAIN_DECALS record (with <c>Blood</c> off the record keeps what the loaded save had).
    /// </summary>
    internal void WriteDecals(SaveGame game)
    {
        if (DecalStore is not { } store || game.Decals is not { } record) return;
        SaveDecals.Write(record, store.All);
        if (host.Gpu?.Decals is { } decals) SaveSurfaceDecals.Write(record, decals.SavedSurfaces);
    }

    /// <summary>
    /// The recolour a blood particle burst takes for a race's <c>blood colour</c> <paramref name="rgb"/> (<see cref="ParticleRenderer.Burst"/>): none
    /// for the default red, which the textures show as they are; else the colour scaled as the default would be to full red, so a race's blood is as
    /// bright against its hue as red blood is.
    /// </summary>
    internal static Vector3? BloodRecolour(uint rgb) =>
        rgb == DefaultBloodColour ? null : new Vector3(rgb >> 16 & 0xFF, rgb >> 8 & 0xFF, rgb & 0xFF) / 0x80;

    /// <summary>
    /// 0xRRGGBB as the decal's ABGR colour bytes (alpha 0).
    /// </summary>
    internal static uint Abgr(uint rgb) => (rgb >> 16 & 0xFF) | (rgb & 0xFF00) | (rgb & 0xFF) << 16;

    /// <summary>
    /// The <c>.dds</c> files of the <c>Blood</c> group's folders, by <see cref="BloodFolders"/> type, in registration order and by name within a
    /// folder.
    /// </summary>
    static List<IReadOnlyList<string>> BloodTextureFiles(OgreScriptResources resources)
    {
        var files = BloodFolders.Select(_ => new List<string>()).ToList();
        foreach (var location in resources.Locations)
        {
            if (!location.Group.Equals("Blood", StringComparison.Ordinal) || !Directory.Exists(location.Path)) continue;
            int type = Array.FindIndex(BloodFolders,
                f => f.Equals(Path.GetFileName(Path.TrimEndingDirectorySeparator(location.Path)), StringComparison.OrdinalIgnoreCase));
            if (type < 0) continue;
            files[type].AddRange(Directory.EnumerateFiles(location.Path, "*.dds").Order(StringComparer.OrdinalIgnoreCase));
        }
        return [.. files.Cast<IReadOnlyList<string>>()];
    }

    /// <summary>
    /// A DDS file's size in texels from its header (0 × 0 when unreadable).
    /// </summary>
    static (int Width, int Height) DdsSize(string path)
    {
        try
        {
            Span<byte> header = stackalloc byte[20];
            using var file = File.OpenRead(path);
            file.ReadExactly(header);
            return (BitConverter.ToInt32(header[16..]), BitConverter.ToInt32(header[12..]));
        }
        catch (IOException)
        {
            return (0, 0);
        }
    }

    #endregion

    #region Block sparks

    /// <summary>
    /// The EFFECT `small- sparks1` (5463-nodes_furniture1_otto.mod) the original throws on a parry: its particle system.
    /// </summary>
    const string SparksSystem = "kenshi_sparks";
    /// <summary>
    /// The epoch of the session's world whose parries are taken (0: none yet).
    /// </summary>
    long _sparksFor;

    /// <summary>
    /// Once a frame: the parries of the ticks since the last frame throw <see cref="SparksSystem"/> at the parrying character's <c>Bip01 Prop2</c>
    /// (its weapon), 0 or 1 unit higher at random, when that character is drawn (the original's <c>FUN_1404394f0</c>: only for a character on screen;
    /// docs/game/combat.md "Block sparks").
    /// </summary>
    void UpdateBlockSparks()
    {
        if (host.Gpu.Particles is not { } particles || host.Gpu.Characters is not { } characters)
        {
            host.Session.Events.Want(EventStreams.Sparks, false);
            return;
        }
        if ((host.Session.Events.Wanted & EventStreams.Sparks) == 0 || _sparksFor != host.Session.Epoch)
        {
            host.Session.Events.Clear(EventStreams.Sparks);
            host.Session.Events.Want(EventStreams.Sparks, true);
            _sparksFor = host.Session.Epoch;
        }
        while (host.Session.Events.TryTakeBlockSpark(out var who))
            if (characters.BonePosition(host.Characters.DrawKey(who), "Bip01 Prop2") is { } at)
                particles.Burst(SparksSystem, at + new Vector3(0, BloodRandom.Next(2), 0), Quaternion.Identity, 0.1f);
    }

    #endregion
}