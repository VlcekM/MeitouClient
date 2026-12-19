using System.Diagnostics;
using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Game.Host.WorldSync;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Carriers;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Replication;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Run the animation allocation measurement without concurrent tests changing shared animation state.
/// </summary>
[CollectionDefinition(DisableParallelization = true)]
public sealed class ModClipTimingCollection;

/// <summary>
/// A mod clip's own timing (<see cref="ModClip.Start"/>, <see cref="ModClip.Rate"/>) and display-only pose (<see cref="ModClip.Drawn"/>):
/// shared-clock sync on both local and multiplayer proxy paths, 64-bit precision, input validation, separate snapshot pose publication,
/// replication, interpolation/reanchoring, and zero hot-path allocation.
/// </summary>
[Collection<ModClipTimingCollection>]
public class ModClipTimingTests
{
    const float TickSeconds = 1f / 30;

    static readonly AnimationLibrary Library = new([
        Clip("stand 1", idle: true),
        Clip("hold"),
        Clip("once", loop: false),
        Clip("stance", playSpeed: 0),
        Clip("walk_mod", moveSpeed: 20, synchs: true),
        Clip("crawl use"),
        Clip(CarrySystem.LiftClip),
    ]);

    static AnimationDefinition Clip(string name, bool idle = false, bool loop = true, float playSpeed = 1, float moveSpeed = 0, bool synchs = false) => new()
    {
        Id = name, Name = name, Clip = name, Area = AnimationArea.All, PlaySpeed = playSpeed, MoveSpeed = moveSpeed, Synchs = synchs, Loop = loop, Idle = idle,
    };

    static AnimationSystem System() => new(Library, new AnimationLengths()
        .Add("stand 1", 2).Add("hold", 4).Add("once", 3).Add("stance", 2).Add("walk_mod", 4).Add("crawl use", 4).Add(CarrySystem.LiftClip, 1));

    static float HeldTime(AnimationSystem system, CharacterCold cold, long from, long to, CharacterAnimation? a = null,
        string clipName = "hold")
    {
        a ??= new CharacterAnimation();
        for (long tick = from; tick <= to; tick++) system.Update(a, cold, 0, TickSeconds, 1, 2, tick);

        int held = Library.IndexOf(clipName);
        for (int k = 0; k < a.Count; k++)
            if (a.Layers[k].Definition == held) return a.Layers[k].Time;

        throw new InvalidOperationException($"the held clip '{clipName}' is not playing");
    }

    static float Advance(AnimationSystem system, CharacterCold cold)
    {
        var a = new CharacterAnimation();
        float before = HeldTime(system, cold, 0, 20, a);
        float after = HeldTime(system, cold, 21, 30, a);
        return ((after - before) % 4 + 4) % 4;
    }

    [Fact]
    public void SharedStartPlaysInStep()
    {
        var system = System();
        var clip = new ModClip("hold", long.MaxValue) { Start = 100 };
        float early = HeldTime(system, new CharacterCold { ModClip = clip }, 100, 160);
        float late = HeldTime(system, new CharacterCold { ModClip = clip }, 140, 160);

        Assert.Equal(60 * TickSeconds, early, 3);
        Assert.Equal(early, late, 3);
    }

    [Fact]
    public void RateSetsTheClipsSpeedAndSanitizesInvalidValues()
    {
        var system = System();
        Assert.Equal(10 * TickSeconds * 0.5f,
            Advance(system, new CharacterCold { ModClip = new ModClip("hold", long.MaxValue) { Rate = 0.5f } }), 3);

        var timed = new ModClip("hold", long.MaxValue) { Start = 0, Rate = 2 };
        Assert.Equal(150 * TickSeconds * 2 % 4, HeldTime(system, new CharacterCold { ModClip = timed }, 140, 150), 3);

        foreach (float bad in new[] { -2f, float.NaN, float.PositiveInfinity, float.NegativeInfinity })
        {
            var cold = new CharacterCold { ModClip = new ModClip("hold", long.MaxValue) { Start = 0, Rate = bad } };
            Assert.Equal(0f, HeldTime(system, cold, 10, 20), 4);
        }
    }

    [Fact]
    public void PlainClipKeepsItsOwnTime()
    {
        Assert.Equal(10 * TickSeconds, Advance(System(), new CharacterCold { ModClip = new ModClip("hold", long.MaxValue) }), 3);
    }

    [Fact]
    public void LongRunningWorldKeepsSingleTickPrecision()
    {
        // Beyond 2^24 ticks (16,777,216), casting tick - start to 32-bit float loses single-tick precision.
        var system = System();
        var clip = new ModClip("hold", long.MaxValue) { Start = 0 };
        const long farTick = 20_000_000L;
        float t0 = HeldTime(system, new CharacterCold { ModClip = clip }, farTick, farTick);
        float t1 = HeldTime(system, new CharacterCold { ModClip = clip }, farTick + 1, farTick + 1);

        float diff = ((t1 - t0) % 4f + 4f) % 4f;
        Assert.Equal(TickSeconds, diff, 4);
    }

    [Fact]
    public void OneShotModClipClampsAtEnd()
    {
        var system = System();
        var clip = new ModClip("once", long.MaxValue) { Start = 0, Rate = 1 };
        float time = HeldTime(system, new CharacterCold { ModClip = clip }, 200, 200, clipName: "once");
        Assert.Equal(3f * 0.999f, time, 3);
    }

    [Fact]
    public void MultiplayerProxyPropagatesStartAndRateStandingAndDownInBed()
    {
        var serverAnim = System();
        var clientAnim = System();
        using var world = new SimWorld(new WorldSettings { Seed = 1, Threads = 1, Server = new ServerScaling { AnimationProxy = true } },
            new OpenGroundWalkability((_, _) => 150), [serverAnim]);

        var clip = new ModClip("hold", long.MaxValue) { Start = 0, Rate = 1.5f };
        var standingId = world.Characters.Spawn(new CharacterHot { Position = new(100, 150, 100), Health = 100 },
            new CharacterCold { Name = "Standing", IsPlayer = true, ModClip = clip }, 0);
        var bedMed = MedicalState.Create(Bodies.BodyFixtures.Human, 50);
        bedMed.KnockOut(60);
        var inBedId = world.Characters.Spawn(new CharacterHot { Position = new(105, 150, 100), Health = 100, Task = (byte)CharacterTask.Sleep },
            new CharacterCold { Name = "InBed", IsPlayer = true, Medical = bedMed, InSomething = HeldState.Bed, ModClip = clip }, 0);

        world.RunTicks(10);

        float expected = (9 * TickSeconds * 1.5f) % 4f;
        foreach (var id in new[] { standingId, inBedId })
        {
            var snap = world.Snapshot.Characters.Single(c => c.Id == id);
            Assert.NotNull(snap.AnimationIntent);
            Assert.Equal(Library.IndexOf("hold"), snap.AnimationIntent!.HeldClip);
            Assert.Equal(1.5f, snap.AnimationIntent.HeldRate, 3);
            Assert.True(snap.AnimationIntent.Has(AnimationIntentFlags.HeldFlat));
            Assert.Equal(expected, snap.AnimationIntent.HeldTime, 3);

            var remoteAnim = new CharacterAnimation();
            var remoteCold = new CharacterCold();
            clientAnim.StepRemote(remoteAnim, remoteCold, snap, snap.AnimationIntent, 0, TickSeconds, 1, 2, world.Tick, true, true);
            int heldIdx = Library.IndexOf("hold");
            float clientTime = Enumerable.Range(0, remoteAnim.Count)
                .Select(k => remoteAnim.Layers[k])
                .Single(l => l.Definition == heldIdx).Time;
            Assert.Equal(expected, clientTime, 3);
        }
    }

    [Fact]
    public void DrawnPosePublishesSeparatelyAndTracksActivePlayback()
    {
        var anim = System();
        using var world = new SimWorld(new WorldSettings { Seed = 1, Threads = 1 }, new OpenGroundWalkability((_, _) => 150), [anim]);
        var at = new Vector3(100, 150, 200);
        var id = world.Characters.Spawn(new CharacterHot { Position = at, Yaw = 0.7f, Health = 100 }, new CharacterCold { Name = "Ana" }, 0);
        var cold = world.Characters.Cold(id.Slot)!;

        // Unnormalized quaternion is normalized cleanly; CharacterSnapshot.Position stays at simulation position.
        var unnormalized = Quaternion.CreateFromYawPitchRoll(1.2f, 0.1f, 1.4f) * 3f;
        var expectedRot = Quaternion.Normalize(unnormalized);
        var pose = new ModClipPose(new Vector3(103, 151, 198), unnormalized);
        cold.ModClip = new ModClip("hold", world.Tick + 2) { Drawn = pose };
        world.RunTicks(1);

        var snap = world.Snapshot.Characters.Single(c => c.Id == id);
        Assert.Equal(at, snap.Position);
        Assert.Equal(at, world.Characters.Previous[id.Slot].Position);
        Assert.NotNull(snap.DrawnPose);
        Assert.Equal(pose.Position, snap.DrawnPose!.Value.Position);
        Assert.True(MathF.Abs(Quaternion.Dot(snap.DrawnPose.Value.Rotation, expectedRot)) > 0.9999f);

        // Still active through tick == until + 1 (publishedTick = 3 when until = 2), then clears cleanly.
        world.RunTicks(3);
        Assert.NotNull(world.Snapshot.Characters.Single(c => c.Id == id).DrawnPose);
        world.RunTicks(1);
        Assert.Null(world.Snapshot.Characters.Single(c => c.Id == id).DrawnPose);

        // Missing clip name or degenerate zero quaternion never publishes DrawnPose.
        cold.ModClip = new ModClip("nonexistent clip", long.MaxValue) { Drawn = pose };
        world.RunTicks(1);
        Assert.Null(world.Snapshot.Characters.Single(c => c.Id == id).DrawnPose);

        cold.ModClip = new ModClip("hold", long.MaxValue) { Drawn = new ModClipPose(pose.Position, default) };
        world.RunTicks(1);
        Assert.Null(world.Snapshot.Characters.Single(c => c.Id == id).DrawnPose);

        // Huge finite quaternion whose LengthSquared overflows to +Infinity is rejected instead of collapsing to (0,0,0,0).
        cold.ModClip = new ModClip("hold", long.MaxValue) { Drawn = new ModClipPose(pose.Position, new Quaternion(1e20f, 1e20f, 1e20f, 1e20f)) };
        world.RunTicks(1);
        Assert.Null(world.Snapshot.Characters.Single(c => c.Id == id).DrawnPose);
    }

    [Fact]
    public void ReviewRegressions_DefaultModClip_Lift_Stance_MoveClipRate_Crawl()
    {
        var system = System();

        // default(ModClip) has null Name and must not throw at tick 0/1.
        var defaultCold = new CharacterCold { ModClip = default(ModClip) };
        var a0 = new CharacterAnimation();
        system.Update(a0, defaultCold, 0, TickSeconds, 1, 2, 0);
        Assert.Equal(-1, a0.HeldIndex);

        // PlaySpeed == 0 stance clip with Start (no Rate) holds frame 0, matching non-Start playback.
        float stanceTime = HeldTime(system, new CharacterCold { ModClip = new ModClip("stance", long.MaxValue) { Start = 0 } }, 30, 30, clipName: "stance");
        Assert.Equal(0f, stanceTime, 4);

        // Rate (without Start) still drives a movement/synched clip at its flat rate even while standing (speed == 0).
        var walkAnim = new CharacterAnimation();
        var walkCold = new CharacterCold { ModClip = new ModClip("walk_mod", long.MaxValue) { Rate = 1.5f } };
        float wBefore = HeldTime(system, walkCold, 0, 10, walkAnim, clipName: "walk_mod");
        float wAfter = HeldTime(system, walkCold, 11, 20, walkAnim, clipName: "walk_mod");
        float wDiff = ((wAfter - wBefore) % 4f + 4f) % 4f;
        Assert.Equal(10 * TickSeconds * 1.5f, wDiff, 3);

        // PickLift overrides ModClip and clears HeldIndex so DrawnPose is suppressed while lifting.
        using var world = new SimWorld(new WorldSettings { Seed = 1, Threads = 1 }, new OpenGroundWalkability((_, _) => 150), [System()]);
        var pose = new ModClipPose(new Vector3(5, 150, 5), Quaternion.Identity);
        var lifter = world.Characters.Spawn(new CharacterHot { Position = new(100, 150, 100), Health = 100, Task = (byte)CharacterTask.PickUp },
            new CharacterCold { Name = "Lifter", IsPlayer = true, LiftTime = 0.2f, ModClip = new ModClip("hold", long.MaxValue) { Drawn = pose } }, 0);
        world.RunTicks(2);
        Assert.Null(world.Snapshot.Characters.Single(c => c.Id == lifter).DrawnPose);

        // Crawling with ModClip("crawl use") applies Start/Rate on both local and proxy paths.
        var crawlMed = MedicalState.Create(Bodies.BodyFixtures.Human, 50);
        crawlMed.StayingLow = true;
        var crawlCold = new CharacterCold { Medical = crawlMed, ModClip = new ModClip("crawl use", long.MaxValue) { Start = 0, Rate = 2f } };
        float crawlTime = HeldTime(system, crawlCold, 15, 15, clipName: "crawl use");
        Assert.Equal((15 * TickSeconds * 2f) % 4f, crawlTime, 3);
    }

    [Fact]
    public void DrawnPoseReanchorsAndInterpolatesCleanly()
    {
        var p0 = new ModClipPose(new Vector3(10, 0, 10), Quaternion.Identity);
        var p1 = new ModClipPose(new Vector3(20, 0, 10), Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2));

        var plain = new CharacterSnapshot { Id = new(0, 1), Position = new(0, 0, 0) };
        var posed0 = new CharacterSnapshot { Id = new(0, 1), Position = new(0, 0, 0), DrawnPose = p0 };
        var posed1 = new CharacterSnapshot { Id = new(0, 1), Position = new(0, 0, 0), DrawnPose = p1 };

        Assert.True(CharacterPoseBlending.Reanchored(plain, posed0));
        Assert.True(CharacterPoseBlending.Reanchored(posed0, plain));
        Assert.False(CharacterPoseBlending.Reanchored(posed0, posed1));

        var (enteredPos, enteredRot) = CharacterPoseBlending.MixDrawnPose(null, p0, 0.5f);
        Assert.Equal(p0.Position, enteredPos);
        Assert.Equal(p0.Rotation, enteredRot);

        var (midPos, midRot) = CharacterPoseBlending.MixDrawnPose(p0, p1, 0.5f);
        Assert.Equal(new Vector3(15, 0, 10), midPos);
        var expectedMid = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 4);
        Assert.True(MathF.Abs(Quaternion.Dot(midRot, expectedMid)) > 0.9999f);
    }

    [Fact]
    public void DrawnPoseRoundTripsThroughPublicUnits()
    {
        var pose = new ModClipPose(new Vector3(42.5f, 12.25f, -88.75f), Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(0.5f, 0.2f, -0.3f)));
        var id = new CharacterId(1, 1);
        var c0 = new CharacterSnapshot { Id = id, Name = "Ana", RecordId = "r", Position = new(1, 2, 3), DrawnPose = pose };
        var c1 = c0.Copy();
        c1.DrawnPose = null;

        var tables = new WireTables();
        var enc0 = CharSetEncoder.Encode(PublicUnits.Table, tables, [c0]);
        var enc1 = CharSetEncoder.Encode(PublicUnits.Table, tables, [c1]);

        var held = new Dictionary<CharacterId, CharacterSnapshot>();
        var reader = new WireReader();
        reader.Reset(CharSetCodec.WriteKeyframe(enc0));
        CharSetCodec.Apply(reader, PublicUnits.Table, tables, held);
        Assert.NotNull(held[id].DrawnPose);
        Assert.Equal(pose.Position, held[id].DrawnPose!.Value.Position);
        Assert.True(MathF.Abs(Quaternion.Dot(held[id].DrawnPose!.Value.Rotation, pose.Rotation)) > 0.9999f);

        reader.Reset(CharSetCodec.WriteDelta(enc0, enc1));
        CharSetCodec.Apply(reader, PublicUnits.Table, tables, held);
        Assert.Null(held[id].DrawnPose);
    }

    [Fact]
    public void ModClipTimingAllocatesZeroBytes()
    {
        var system = System();
        var plainHeld = new CharacterCold { Operating = true, OperateClip = "hold" };
        var active = new CharacterCold { ModClip = new ModClip("hold", long.MaxValue) { Start = 10, Rate = 1.25f } };
        var animPlain = new CharacterAnimation();
        var animActive = new CharacterAnimation();
        var lower = new List<(int Index, float Weight)>(8);
        var upper = new List<(int Index, float Weight)>(8);

        // Warm up caches and scratch lists.
        for (long t = 0; t < 20; t++)
        {
            system.Update(animPlain, plainHeld, 0, TickSeconds, 1, 2, t, lower, upper, task: CharacterTask.Operate);
            system.Update(animActive, active, 0, TickSeconds, 1, 2, t, lower, upper);
        }

        long b0 = GC.GetAllocatedBytesForCurrentThread();
        long t0 = Stopwatch.GetTimestamp();
        for (long t = 20; t < 1620; t++) system.Update(animPlain, plainHeld, 0, TickSeconds, 1, 2, t, lower, upper, task: CharacterTask.Operate);
        long plainBytes = GC.GetAllocatedBytesForCurrentThread() - b0;
        double plainUs = Stopwatch.GetElapsedTime(t0).TotalMicroseconds;

        long b1 = GC.GetAllocatedBytesForCurrentThread();
        long t1 = Stopwatch.GetTimestamp();
        for (long t = 20; t < 1620; t++) system.Update(animActive, active, 0, TickSeconds, 1, 2, t, lower, upper);
        long activeBytes = GC.GetAllocatedBytesForCurrentThread() - b1;
        double activeUs = Stopwatch.GetElapsedTime(t1).TotalMicroseconds;

        Assert.Equal(0, plainBytes);
        Assert.Equal(0, activeBytes);
        Assert.True(plainUs >= 0 && activeUs >= 0);
    }
}
