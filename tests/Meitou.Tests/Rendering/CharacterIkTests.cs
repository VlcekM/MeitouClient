using System.Numerics;
using Meitou.Data.Characters;
using Meitou.Data.Ogre;
using Meitou.Data.World;
using Meitou.Game.Rendering.Characters;
using Meitou.Game.Rendering.Terrain;

namespace Meitou.Tests.Rendering;

/// <summary>
/// The full-body IK (<see cref="CharacterIk"/>) leaves the animation's pose alone where the ground asks for nothing and sets each foot on a slope, on a
/// made-up person whose legs are held straight as in the game's standing idles.
/// </summary>
public class CharacterIkTests
{
    /// <summary>
    /// The raw height of the flat ground.
    /// </summary>
    const ushort FlatRaw = 10000;

    /// <summary>
    /// The flat ground's height.
    /// </summary>
    static readonly float Flat = WorldLayout.RawToHeight(FlatRaw);

    [Fact]
    public void On_a_twenty_degree_slope_each_foot_follows_the_ground_under_it()
    {
        var (before, after) = Solve(20, Flat);
        float rise = MathF.Tan(20 * MathF.PI / 180);

        float Lift(string side)
        {
            int foot = after.Rig.Handle($"Bip01 {side} Foot")!.Value;
            return after.DerivedPosition[foot].Y - before.DerivedPosition[foot].Y;
        }

        // The feet stand 2 units apart along X (the slope's direction): the uphill one rises over the downhill one by the ground's own rise (each
        // foot's own difference, 4 % of the leg here, is past the 3 % from which the IK follows it in full).
        float spread = Lift("L") - Lift("R");
        Assert.True(MathF.Abs(spread - 2 * rise) < 0.05f, $"left over right {spread}, ground {2 * rise}");
    }

    [Fact]
    public void Hips_trail_a_steady_turn_and_come_round_after_it_without_swinging_past()
    {
        const float dt = 1f / 60;
        var turn = new CharacterIkTurn();
        for (int i = 0; i < 60; i++) turn.Step(2 * dt, 50, dt);

        Assert.InRange(turn.HipLag, -0.30f, -0.24f); // 2 radians a second, trailed by 0.14 s
        Assert.InRange(turn.Lean, -0.175f, -0.15f); // into the turn

        float last = turn.HipLag;
        for (int i = 0; i < 90; i++)
        {
            turn.Step(0, 50, dt);
            Assert.InRange(turn.HipLag, last - 1e-6f, 1e-4f);
            last = turn.HipLag;
        }
        Assert.False(turn.Visible);

        for (int i = 0; i < 60; i++) turn.Step(1, 50, dt);
        Assert.Equal(-CharacterIkTurn.MaxHipLag, turn.HipLag, 3);
    }

    [Fact]
    public void In_a_turn_the_hips_trail_while_the_feet_and_the_chest_keep_the_animations_pose()
    {
        var rig = new SkeletonRig(Person());
        var ground = new IkGround();
        ground.Capture(Ground(0));
        var state = new CharacterIk.State();
        var (before, after) = (new PoseScratch(rig), new PoseScratch(rig));
        for (int i = 0; i <= 30; i++)
        {
            before.PoseDerived(null, []);
            after.PoseDerived(null, []);
            var world = Matrix4x4.CreateRotationY(i * 0.05f) * Matrix4x4.CreateTranslation(0, Flat, 0);
            CharacterIk.Solve(after, rig, null, in world, 1, 0, 17, 500, CharacterIkMode.Full, null, i == 0, i / 60.0, ground, state);
        }

        int At(string bone) => rig.Handle($"Bip01 {bone}")!.Value;
        float Yaw(string bone) => CharacterIkTurn.YawBetween(Vector3.UnitZ,
            Vector3.Transform(Vector3.UnitZ, after.DerivedRotation[At(bone)] * Quaternion.Inverse(before.DerivedRotation[At(bone)])));

        Assert.InRange(Yaw("Pelvis"), -0.49f, -0.3f);
        foreach (string bone in (string[])["Spine", "Head", "L Foot", "R Foot"])
            Assert.True(MathF.Abs(Yaw(bone)) < 0.02f, $"{bone} turned {Yaw(bone)}");
        foreach (string foot in (string[])["L Foot", "R Foot"])
        {
            float slid = Vector3.Distance(before.DerivedPosition[At(foot)], after.DerivedPosition[At(foot)]);
            Assert.True(slid < 0.1f, $"{foot} slid {slid}");
        }
    }

    /// <summary>
    /// The person posed at the world's centre on ground rising along X by <paramref name="degrees"/>, without and with the IK.
    /// </summary>
    static (PoseScratch Before, PoseScratch After) Solve(float degrees, float characterY, CharacterIkMode mode = CharacterIkMode.Full)
    {
        var rig = new SkeletonRig(Person());
        var (before, after) = (new PoseScratch(rig), new PoseScratch(rig));
        before.PoseDerived(null, []);
        after.PoseDerived(null, []);

        var ground = new IkGround();
        ground.Capture(Ground(degrees));
        var world = Matrix4x4.CreateTranslation(0, characterY, 0);
        CharacterIk.Solve(after, rig, null, in world, 1, 0, 17, 500, mode, null, true, 0, ground, new CharacterIk.State());
        return (before, after);
    }

    /// <summary>
    /// A fine window round the world's centre, <see cref="Flat"/> high there and rising along X by <paramref name="degrees"/>.
    /// </summary>
    static HeightSnapshot Ground(float degrees)
    {
        const int size = 65;
        var (column, row) = WorldLayout.ToSample(0, 0);
        int column0 = (int)column - size / 2, row0 = (int)row - size / 2;
        double atCentre = column - column0;
        int rise = (int)Math.Round(Math.Tan(degrees * Math.PI / 180) * WorldLayout.SampleSpacing / WorldLayout.RawToHeight(1));

        var raw = new ushort[size * size];
        for (int i = 0; i < raw.Length; i++) raw[i] = (ushort)Math.Round(FlatRaw + rise * (i % size - atCentre));
        return new HeightSnapshot([FlatRaw, FlatRaw, FlatRaw, FlatRaw], 2, new HeightWindow(column0, row0, 1, size, size, raw), WorldLayout.SampleSpacing);
    }

    /// <summary>
    /// A standing person's bones, the legs straight.
    /// </summary>
    static OgreSkeleton Person()
    {
        var skeleton = new OgreSkeleton();
        ushort? Add(string name, ushort? parent, float x, float y, float z)
        {
            ushort handle = (ushort)skeleton.Bones.Count;
            skeleton.Bones.Add(new OgreBone { Name = name, Handle = handle, Parent = parent, Position = new Vector3(x, y, z) });
            return handle;
        }

        var root = Add("Bip01", null, 0, 10, 0);
        var pelvis = Add("Bip01 Pelvis", root, 0, 0, 0);
        var spine = Add("Bip01 Spine", pelvis, 0, 1, 0);
        var neck = Add("Bip01 Neck", spine, 0, 4, 0);
        Add("Bip01 Head", neck, 0, 1, 0);
        foreach (var (side, x) in new[] { ("L", 1f), ("R", -1f) })
        {
            var thigh = Add($"Bip01 {side} Thigh", pelvis, x, 0, 0);
            var calf = Add($"Bip01 {side} Calf", thigh, 0, -4.5f, 0.01f);
            var foot = Add($"Bip01 {side} Foot", calf, 0, -4.3f, -0.01f);
            Add($"Bip01 {side} Toe0", foot, 0, -0.9f, 1.4f);
        }
        return skeleton;
    }
}
