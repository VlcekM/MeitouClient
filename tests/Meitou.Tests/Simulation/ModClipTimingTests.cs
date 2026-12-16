using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Carriers;
using Meitou.Simulation.Movement;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// A mod clip's own timing (<see cref="ModClip.Start"/>, <see cref="ModClip.Rate"/>) and drawn pose (<see cref="ModClip.Drawn"/>): two characters
/// given one start play in step, a rate replaces the task's, and the snapshot draws the character at the pose without moving it.
/// </summary>
public class ModClipTimingTests
{
    /// <summary>
    /// The world's tick length the animation system assumes outside a world.
    /// </summary>
    const float TickSeconds = 1f / 30;

    /// <summary>
    /// An idle and a 4 s held clip, both looped.
    /// </summary>
    static readonly AnimationLibrary Library = new([Clip("stand 1", idle: true), Clip("hold")]);

    static AnimationDefinition Clip(string name, bool idle = false) => new()
    {
        Id = name, Name = name, Clip = name, Area = AnimationArea.All, PlaySpeed = 1, Loop = true, Idle = idle,
    };

    static AnimationSystem System() => new(Library, new AnimationLengths().Add("stand 1", 2).Add("hold", 4));

    /// <summary>
    /// The held clip's time after updating <paramref name="a"/> for <paramref name="cold"/> from tick <paramref name="from"/> to <paramref name="to"/>.
    /// </summary>
    static float HeldTime(AnimationSystem system, CharacterCold cold, long from, long to, CharacterAnimation? a = null)
    {
        a ??= new CharacterAnimation();
        for (long tick = from; tick <= to; tick++) system.Update(a, cold, 0, TickSeconds, 1, 2, tick);

        int held = Library.IndexOf("hold");
        for (int k = 0; k < a.Count; k++)
            if (a.Layers[k].Definition == held) return a.Layers[k].Time;

        throw new InvalidOperationException("the held clip is not playing");
    }

    /// <summary>
    /// How far the held clip moves over ten ticks once playing (a new layer may start anywhere in a loop).
    /// </summary>
    static float Advance(AnimationSystem system, CharacterCold cold)
    {
        var a = new CharacterAnimation();
        float before = HeldTime(system, cold, 0, 20, a);
        float after = HeldTime(system, cold, 21, 30, a);
        return ((after - before) % 4 + 4) % 4;
    }

    /// <summary>
    /// Two characters given the same start are at the same point of the clip at the same tick, though one began playing it later.
    /// </summary>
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

    /// <summary>
    /// A rate replaces the clip's own; from a start the time is the seconds since it times the rate, wrapping on the clip's length.
    /// </summary>
    [Fact]
    public void RateSetsTheClipsSpeed()
    {
        var system = System();
        Assert.Equal(10 * TickSeconds * 0.5f, Advance(system, new CharacterCold { ModClip = new ModClip("hold", long.MaxValue) { Rate = 0.5f } }), 3);

        var timed = new ModClip("hold", long.MaxValue) { Start = 0, Rate = 2 };
        Assert.Equal(150 * TickSeconds * 2 % 4, HeldTime(system, new CharacterCold { ModClip = timed }, 140, 150), 3);
    }

    /// <summary>
    /// Without a start or a rate the clip keeps its own time at its own speed, as before.
    /// </summary>
    [Fact]
    public void PlainClipKeepsItsOwnTime()
    {
        Assert.Equal(10 * TickSeconds, Advance(System(), new CharacterCold { ModClip = new ModClip("hold", long.MaxValue) }), 3);
    }

    /// <summary>
    /// An operator at a code mod's machine with <paramref name="skill"/> in its stat, its crew's clip clock started at <paramref name="start"/>
    /// (null: none).
    /// </summary>
    static CharacterCold Operator(float skill, long? start)
    {
        var stats = new CharacterStats();
        stats[StatsEnumerated.Labouring] = skill;
        return new CharacterCold
        {
            Stats = stats, Operating = true, OperateClip = "hold", OperateFunctionality = "61-f", OperateStat = (int)StatsEnumerated.Labouring,
            OperateClipStart = start,
        };
    }

    /// <summary>
    /// A held clip's time after updating an operate task from tick <paramref name="from"/> to <paramref name="to"/>.
    /// </summary>
    static float OperateTime(AnimationSystem system, CharacterCold cold, long from, long to)
    {
        var a = new CharacterAnimation();
        for (long tick = from; tick <= to; tick++) system.Update(a, cold, 0, TickSeconds, 1, 2, tick, task: CharacterTask.Operate);

        int held = Library.IndexOf("hold");
        for (int k = 0; k < a.Count; k++)
            if (a.Layers[k].Definition == held) return a.Layers[k].Time;

        throw new InvalidOperationException("the held clip is not playing");
    }

    /// <summary>
    /// A crew at a code mod's furniture plays its clips in step from the shared clock at the clip's own speed, whatever each one's skill and
    /// whenever it began; without the clock a skilled operator's clip runs faster than an unskilled one's.
    /// </summary>
    [Fact]
    public void A_crew_clock_plays_operators_in_step()
    {
        var system = System();
        float novice = OperateTime(system, Operator(0, 100), 100, 160);
        float expert = OperateTime(system, Operator(90, 100), 130, 160);

        Assert.Equal(60 * TickSeconds, novice, 3);
        Assert.Equal(novice, expert, 3);

        float alone = OperateTime(system, Operator(0, null), 100, 160);
        float skilled = OperateTime(system, Operator(90, null), 100, 160);
        Assert.NotEqual(alone, skilled, 2);
    }

    /// <summary>
    /// The snapshot draws a character with a drawn pose at the pose's place and whole rotation; the simulation's place is unchanged, and
    /// once the clip lapses it is drawn where it is again.
    /// </summary>
    [Fact]
    public void DrawnPoseMovesOnlyTheDrawing()
    {
        using var world = new SimWorld(new WorldSettings { Seed = 1, Threads = 1 }, new OpenGroundWalkability((_, _) => 150), []);
        var at = new Vector3(100, 150, 200);
        var id = world.Characters.Spawn(new CharacterHot { Position = at, Yaw = 0.7f, Health = 100 }, new CharacterCold { Name = "Ana" }, 0);
        var pose = new ModClipPose(new Vector3(103, 151, 198), Quaternion.CreateFromYawPitchRoll(1.2f, 0, 1.4f));
        world.Characters.Cold(id.Slot)!.ModClip = new ModClip("hold", world.Tick + 3) { Drawn = pose };
        world.RunTicks(1);

        var drawn = world.Snapshot.Characters.Single(c => c.Id == id);
        Assert.Equal(pose.Position, drawn.Position);
        var whole = drawn.Lean!.Value * Quaternion.CreateFromAxisAngle(Vector3.UnitY, float.IsNaN(drawn.DrawYaw) ? drawn.Yaw : drawn.DrawYaw);
        Assert.True(MathF.Abs(Quaternion.Dot(whole, pose.Rotation)) > 0.9999f, $"{whole} vs {pose.Rotation}");
        Assert.Equal(at, world.Characters.Previous[id.Slot].Position);

        world.RunTicks(6);
        Assert.Equal(at, world.Snapshot.Characters.Single(c => c.Id == id).Position);
    }
}
