using System.Numerics;
using Meitou.Data.Characters;
using Meitou.Data.Ogre;
using Meitou.Game.Rendering.Characters;
using Xunit;

namespace Meitou.Tests.Rendering;

/// <summary>
/// Unit tests for <see cref="BigHeadMode"/> head-rig discovery, scaling transform, and bobblehead spring.
/// </summary>
public sealed class BigHeadModeTests
{
    /// <summary>
    /// Builds a minimal <see cref="OgreSkeleton"/> from a list of bone definitions.
    /// </summary>
    static OgreSkeleton MakeSkeleton(params (ushort Handle, string Name, ushort? Parent, Vector3 Pos)[] bones)
    {
        var skel = new OgreSkeleton();

        foreach (var (h, name, p, pos) in bones)
        {
            skel.Bones.Add(new OgreBone
            {
                Handle = h,
                Name = name,
                Parent = p,
                Position = pos,
                Orientation = Quaternion.Identity,
                Scale = Vector3.One,
            });
        }

        return skel;
    }

    /// <summary>
    /// Verifies that <see cref="BigHeadMode.RigOf"/> finds a human head bone and its descendant subtree.
    /// </summary>
    [Fact]
    public void RigOf_FindsHumanHeadAndDescendantSubtree()
    {
        var rig = new SkeletonRig(MakeSkeleton(
            (0, "Bip01 Pelvis", null, new Vector3(0, 10, 0)),
            (1, "Bip01 Neck", 0, new Vector3(0, 5, 0)),
            (2, "Bip01 Head", 1, new Vector3(0, 1.5f, 0)),
            (3, "Bip01 Jaw", 2, new Vector3(0, 0.3f, 0.5f)),
            (4, "Bip01 L UpperArm", 1, new Vector3(1.5f, 0, 0))));

        var hr = BigHeadMode.RigOf(rig);

        Assert.Equal(2, hr.HeadBone);
        Assert.Equal([2, 3], hr.Bones);
        Assert.True(hr.Mask[2] && hr.Mask[3] && !hr.Mask[1] && !hr.Mask[4]);
        Assert.True(Vector3.Dot(hr.BindUp, Vector3.UnitY) > 0.999f);
    }

    /// <summary>
    /// Verifies that <see cref="BigHeadMode.RigOf"/> finds an animal head subtree and returns none when a skeleton has no head bone.
    /// </summary>
    [Fact]
    public void RigOf_FindsAnimalHeadAndReturnsNoneWhenMissing()
    {
        var animal = new SkeletonRig(MakeSkeleton(
            (0, "Root", null, Vector3.Zero),
            (1, "Neck_01", 0, new Vector3(0, 5, 2)),
            (2, "Bip01_Head", 1, new Vector3(0, 1, 2)),
            (3, "Ear_L", 2, new Vector3(0.5f, 0.8f, 0))));

        var ar = BigHeadMode.RigOf(animal);

        Assert.Equal(2, ar.HeadBone);
        Assert.Contains(2, ar.Bones);
        Assert.Contains(3, ar.Bones);
        Assert.DoesNotContain(1, ar.Bones);

        var headless = new SkeletonRig(MakeSkeleton(
            (0, "Root", null, Vector3.Zero),
            (1, "Leg_L", 0, new Vector3(1, 0, 0))));

        Assert.Equal(-1, BigHeadMode.RigOf(headless).HeadBone);
    }

    /// <summary>
    /// Verifies that <see cref="BigHeadMode.HeadTransform"/> keeps the neck-head pivot fixed while scaling points above it.
    /// </summary>
    [Fact]
    public void HeadTransform_KeepsPivotFixedAndScalesCrown()
    {
        var pivot = new Vector3(0, 16.5f, 0);

        var xf = BigHeadMode.HeadTransform(pivot, 2.5f, Quaternion.Identity);

        Assert.True(Vector3.Distance(pivot, Vector3.Transform(pivot, xf)) < 1e-5f);

        var crown = Vector3.Transform(pivot + new Vector3(0, 2f, 0), xf);
        Assert.True(Vector3.Distance(crown, pivot + new Vector3(0, 5f, 0)) < 1e-4f);
    }

    /// <summary>
    /// Verifies that <see cref="BigHeadMode.StepSpring"/> responds to motion within its cone, holds on pause, and resets on teleport.
    /// </summary>
    [Fact]
    public void StepSpring_RespondsToMotionHoldsOnPauseAndResetsOnTeleport()
    {
        var pivot = new Vector3(0, 16.5f, 0);
        var p = BigHeadMode.ClassicWobble;
        var st = default(BigHeadMode.State);
        var world = Matrix4x4.Identity;

        var q0 = BigHeadMode.StepSpring(ref st, pivot, Vector3.UnitY, Vector3.UnitY, in world, 2f, 1.0, false, in p);
        Assert.Equal(Quaternion.Identity, q0);

        var shifted = Matrix4x4.CreateTranslation(new Vector3(3f, 0, 0));
        var q1 = BigHeadMode.StepSpring(ref st, pivot + new Vector3(3f, 0, 0), Vector3.UnitY, Vector3.UnitY, in shifted, 2f, 1.05, false, in p);
        float angle = 2f * MathF.Acos(Math.Clamp(MathF.Abs(q1.W), 0f, 1f));
        Assert.InRange(angle, 0.02f, p.MaxAngleRad + 1e-3f);

        // Paused frame (dt = 0) holds wobble cleanly.
        var qPause = BigHeadMode.StepSpring(ref st, pivot + new Vector3(3f, 0, 0), Vector3.UnitY, Vector3.UnitY, in shifted, 2f, 1.05, false, in p);
        Assert.True(Quaternion.Dot(q1, qPause) > 0.9999f);

        // Teleport snaps cleanly back to rest.
        var tele = Matrix4x4.CreateTranslation(new Vector3(100f, 0, 0));
        var qTele = BigHeadMode.StepSpring(ref st, pivot + new Vector3(100f, 0, 0), Vector3.UnitY, Vector3.UnitY, in tele, 2f, 1.08, false, in p);
        Assert.Equal(Quaternion.Identity, qTele);
    }
}
