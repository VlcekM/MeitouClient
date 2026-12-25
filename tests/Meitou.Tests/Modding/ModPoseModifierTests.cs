using System.Numerics;
using Meitou.Data.Characters;
using Meitou.Data.Ogre;
using Meitou.Modding;
using Meitou.Simulation;

namespace Meitou.Tests.Modding;

/// <summary>
/// Unit tests for <see cref="IPoseModifier"/> and <see cref="ModPoseModifiers"/> ordering, chaining, and fault isolation.
/// </summary>
public class ModPoseModifierTests
{
    sealed class StubModifier(
        int priority,
        Func<long, bool>? needsRepose = null,
        Func<PoseModifierContext, BonePose?, BonePose?>? resolve = null,
        Action<PoseModifierContext, Matrix4x4[]>? modify = null) : IPoseModifier
    {
        public int Priority => priority;
        public bool NeedsRepose(long characterKey) => needsRepose?.Invoke(characterKey) ?? false;
        public BonePose? ResolveBonePose(in PoseModifierContext context, BonePose? current) =>
            resolve is not null ? resolve(context, current) : current;
        public void ModifyPalette(in PoseModifierContext context, Span<Matrix4x4> palette)
        {
            if (modify is null) return;
            var arr = palette.ToArray();
            modify(context, arr);
            arr.CopyTo(palette);
        }
    }

    [Fact]
    public void Modifiers_run_in_priority_order_with_registration_order_for_ties()
    {
        var order = new List<string>();
        var mods = new ModPoseModifiers();

        mods.Add("mod.a", [
            new StubModifier(10, modify: (_, _) => order.Add("a:10")),
            new StubModifier(0, modify: (_, _) => order.Add("a:0")),
        ]);
        mods.Add("mod.b", [
            new StubModifier(0, modify: (_, _) => order.Add("b:0")),
            new StubModifier(-5, modify: (_, _) => order.Add("b:-5")),
        ]);

        Assert.True(mods.Any);
        var palette = new[] { Matrix4x4.Identity };
        var ctx = new PoseModifierContext { CharacterKey = 42, Scale = 1f };
        mods.ModifyPalette(in ctx, palette);

        Assert.Equal(["b:-5", "a:0", "b:0", "a:10"], order);
    }

    [Fact]
    public void NeedsRepose_returns_true_when_any_modifier_requests_it()
    {
        var mods = new ModPoseModifiers();
        Assert.False(mods.Any);
        Assert.False(mods.NeedsRepose(7));

        mods.Add("mod.a", [new StubModifier(0, needsRepose: k => k == 7)]);
        Assert.True(mods.NeedsRepose(7));
        Assert.False(mods.NeedsRepose(8));
    }

    [Fact]
    public void ResolveBonePose_chains_and_ModifyPalette_updates_matrices()
    {
        var mods = new ModPoseModifiers();
        var ragdollPose = new BonePose(1);
        ragdollPose.Set[0] = true;
        BonePose? seenBySecond = null;

        mods.Add("mod.ragdoll", [
            new StubModifier(-10, resolve: (_, _) => ragdollPose),
        ]);
        mods.Add("mod.cloth", [
            new StubModifier(10,
                resolve: (_, current) => { seenBySecond = current; return current; },
                modify: (_, p) => p[0] = Matrix4x4.CreateTranslation(0, 5, 0)),
        ]);

        var ctx = new PoseModifierContext { CharacterKey = 99, IsInterior = true, Scale = 1f };
        var resolved = mods.ResolveBonePose(in ctx, null);
        Assert.Same(ragdollPose, resolved);
        Assert.Same(ragdollPose, seenBySecond);

        var palette = new[] { Matrix4x4.Identity };
        mods.ModifyPalette(in ctx, palette);
        Assert.Equal(new Vector3(0, 5, 0), palette[0].Translation);
    }

    [Fact]
    public void Turn_carries_the_bones_below_and_leaves_the_others()
    {
        var pose = Arms();
        int upper = pose.Bone("L Upper")!.Value, hand = pose.Bone("L Hand")!.Value, other = pose.Bone("R Hand")!.Value;
        var before = pose.Position(other);

        pose.Turn(upper, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2));

        Assert.True(Vector3.Distance(new Vector3(4, 5, 0), pose.Position(hand)) < 1e-4f, pose.Position(hand).ToString());
        Assert.Equal(before, pose.Position(other));
    }

    [Theory]
    [InlineData(10, 25)]
    [InlineData(25, 10)]
    public void LeanAtLeast_gives_the_largest_request_in_either_order(float first, float second)
    {
        var pose = Arms();
        int upper = pose.Bone("L Upper")!.Value, hand = pose.Bone("L Hand")!.Value;

        pose.LeanAtLeast(upper, hand, Vector3.UnitX, float.DegreesToRadians(first));
        pose.LeanAtLeast(upper, hand, Vector3.UnitX, float.DegreesToRadians(second));

        var along = Vector3.Normalize(pose.Position(hand) - pose.Position(upper));
        Assert.Equal(25, float.RadiansToDegrees(MathF.Asin(along.X)), 2);
    }

    [Fact]
    public void A_number_that_is_not_finite_is_refused_and_leaves_the_pose()
    {
        var pose = Arms();
        int upper = pose.Bone("L Upper")!.Value, hand = pose.Bone("L Hand")!.Value;
        var before = pose.Position(hand);

        Assert.Throws<ArgumentOutOfRangeException>(() => pose.Turn(upper, default));
        Assert.Throws<ArgumentOutOfRangeException>(() => pose.Move(upper, new Vector3(float.NaN, 0, 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => pose.LeanAtLeast(upper, hand, Vector3.UnitX, float.NaN));
        Assert.Equal(before, pose.Position(hand));
    }

    [Fact]
    public void LeanAtLeast_ignores_a_tip_that_is_not_under_the_bone()
    {
        var pose = Arms();
        var rotation = pose.Rotation(pose.Bone("L Upper")!.Value);

        pose.LeanAtLeast(pose.Bone("L Upper")!.Value, pose.Bone("R Hand")!.Value, Vector3.UnitX, 1);

        Assert.Equal(rotation, pose.Rotation(pose.Bone("L Upper")!.Value));
    }

    [Fact]
    public void NeedsRepose_tells_a_modifier_the_character()
    {
        var mods = new ModPoseModifiers();
        mods.Add("mod.a", [new ByCharacter(new CharacterId(3, 1))]);

        Assert.True(mods.NeedsRepose(9, new CharacterId(3, 1)));
        Assert.False(mods.NeedsRepose(9, new CharacterId(4, 1)));
        Assert.False(mods.NeedsRepose(9));
    }

    sealed class ByCharacter(CharacterId wanted) : IPoseModifier
    {
        public bool NeedsRepose(long characterKey, CharacterId? character) => character == wanted;
    }

    [Fact]
    public void AdjustPose_hands_each_modifier_what_the_one_before_left()
    {
        var mods = new ModPoseModifiers();
        var seen = new List<Vector3>();
        var pose = Arms();
        int hand = pose.Bone("L Hand")!.Value;
        mods.Add("mod.a", [new Mover(0, seen)]);
        mods.Add("mod.b", [new Mover(1, seen)]);

        var context = new PoseModifierContext { CharacterKey = 1 };
        mods.AdjustPose(in context, pose);

        Assert.Equal(seen[0] + Vector3.UnitY, seen[1]);
        Assert.Equal(seen[0] + 2 * Vector3.UnitY, pose.Position(hand));
    }

    sealed class Mover(int priority, List<Vector3> seen) : IPoseModifier
    {
        public int Priority => priority;

        public void AdjustPose(in PoseModifierContext context, PosedSkeleton pose)
        {
            int hand = pose.Bone("L Hand")!.Value;
            seen.Add(pose.Position(hand));
            pose.Move(hand, Vector3.UnitY);
        }
    }

    /// <summary>
    /// Two arms hanging three units from shoulders one unit either side of a root five units up.
    /// </summary>
    static PosedSkeleton Arms()
    {
        var skeleton = new OgreSkeleton();
        ushort Add(string name, ushort? parent, float x, float y)
        {
            ushort handle = (ushort)skeleton.Bones.Count;
            skeleton.Bones.Add(new OgreBone { Name = name, Handle = handle, Parent = parent, Position = new Vector3(x, y, 0) });
            return handle;
        }

        var root = Add("Root", null, 0, 5);
        foreach (var (side, x) in new[] { ("L", 1f), ("R", -1f) }) Add($"{side} Hand", Add($"{side} Upper", root, x, 0), 0, -3);
        var rig = new SkeletonRig(skeleton);
        var scratch = new PoseScratch(rig);
        scratch.PoseDerived(null, []);
        return new PosedSkeleton(rig, scratch);
    }

    [Fact]
    public void Faulting_modifier_is_disabled_and_does_not_block_other_modifiers()
    {
        int callsToBad = 0;
        int callsToGood = 0;
        var mods = new ModPoseModifiers();

        mods.Add("mod.bad", [
            new StubModifier(0, modify: (_, _) =>
            {
                callsToBad++;
                throw new InvalidOperationException("boom");
            }),
        ]);
        mods.Add("mod.good", [
            new StubModifier(1, modify: (_, p) =>
            {
                callsToGood++;
                p[0] = Matrix4x4.CreateScale(2f);
            }),
        ]);

        var ctx = new PoseModifierContext { CharacterKey = 1 };
        var palette = new[] { Matrix4x4.Identity };
        mods.ModifyPalette(in ctx, palette);
        mods.ModifyPalette(in ctx, palette);

        Assert.Equal(1, callsToBad);
        Assert.Equal(2, callsToGood);
        Assert.Equal(2f, palette[0].M11);
    }
}
