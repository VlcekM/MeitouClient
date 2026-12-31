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

    [Theory]
    [InlineData(1f)]
    [InlineData(0.5f)]
    public void A_posed_upper_body_keeps_the_feet_on_the_ground(float poseWeight)
    {
        var bend = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.5f);
        var (_, standing) = Solve(20, Flat);
        var (posed, after) = Solve(20, Flat, ragdoll: Posing(poseWeight, ("Bip01 Spine", bend)));

        foreach (string bone in (string[])["L Foot", "R Foot", "L Calf", "R Calf"])
        {
            int h = after.Rig.Handle($"Bip01 {bone}")!.Value;
            Assert.True(Vector3.Distance(standing.DerivedPosition[h], after.DerivedPosition[h]) < 2e-3f,
                $"{bone}: {standing.DerivedPosition[h]} became {after.DerivedPosition[h]}");
        }

        // The bend itself stays the pose's own: the IK adds only the few degrees with which it balances any standing person on a slope.
        int spine = after.Rig.Handle("Bip01 Spine")!.Value;
        float dot = MathF.Abs(Quaternion.Dot(posed.DerivedRotation[spine], after.DerivedRotation[spine]));
        float turned = 2 * MathF.Acos(MathF.Min(dot, 1)) * 180 / MathF.PI;
        Assert.True(turned < 5, $"the spine turned {turned} degrees");
    }

    [Theory]
    [InlineData("Bip01")]
    [InlineData("Bip01 Pelvis")]
    public void A_posed_root_or_pelvis_takes_the_whole_body_from_the_IK(string bone)
    {
        var (before, after) = Solve(20, Flat, ragdoll: Posing(1, (bone, Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.5f))));

        for (int h = 0; h < before.DerivedPosition.Length; h++)
            Assert.Equal(before.DerivedPosition[h], after.DerivedPosition[h]);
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
    /// A replacement pose of <paramref name="bones"/> alone (character-space rotations; the root keeps its place).
    /// </summary>
    static BonePose Posing(float weight, params (string Bone, Quaternion Rotation)[] bones)
    {
        var rig = new SkeletonRig(Person());
        var pose = new BonePose(rig.BoneCount) { Weight = weight };
        foreach (var (bone, rotation) in bones)
        {
            int h = rig.Handle(bone)!.Value;
            (pose.Set[h], pose.Rotation[h], pose.Position[h]) = (true, rotation, new Vector3(0, 10, 0));
        }
        return pose;
    }

    /// <summary>
    /// The person posed at the world's centre on ground rising along X by <paramref name="degrees"/>, without and with the IK;
    /// <paramref name="ragdoll"/> replaces some bones of both.
    /// </summary>
    static (PoseScratch Before, PoseScratch After) Solve(
        float degrees, float characterY, CharacterIkMode mode = CharacterIkMode.Full, BonePose? ragdoll = null)
    {
        var rig = new SkeletonRig(Person());
        var (before, after) = (new PoseScratch(rig), new PoseScratch(rig));
        before.PoseDerived(null, [], ragdoll);
        after.PoseDerived(null, [], ragdoll);

        var ground = new IkGround();
        ground.Capture(Ground(degrees));
        var world = Matrix4x4.CreateTranslation(0, characterY, 0);
        CharacterIk.Solve(after, rig, null, in world, 1, 0, 17, 500, mode, ragdoll, true, 0, ground, new CharacterIk.State());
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
