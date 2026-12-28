using System.Numerics;
using System.Text;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Ogre;
using Meitou.Simulation;
using Meitou.Simulation.Movement;

namespace Meitou.Tests.Ogre;

/// <summary>
/// Fast unit tests for the animation blending, masking, preprocessing, looping and clip-length parity rules verified against Original Kenshi
/// (docs/animation.md, docs/formats/ogre-skeleton.md).
/// </summary>
public sealed class AnimationParityTests
{
    const uint New = 0x10;

    static FcsRecord Record(string id, string name, FcsRecordType type) =>
        new() { StringId = id, Flags = New, Name = name, RecordType = type };

    static FcsFile File(params FcsRecord[] records)
    {
        var file = new FcsFile();
        file.Records.AddRange(records);
        return file;
    }

    static OgreSkeleton TwoBoneSkeleton(Quaternion spineBind, Quaternion spine1Bind)
    {
        var skel = new OgreSkeleton { StoredBlendMode = OgreSkeletonBlendMode.Cumulative };
        skel.Bones.Add(new OgreBone { Name = "Bip01 Spine", Handle = 0, Orientation = spineBind });
        skel.Bones.Add(new OgreBone { Name = "Bip01 Spine1", Handle = 1, Parent = 0, Orientation = spine1Bind });
        return skel;
    }

    static OgreAnimation SingleTrackClip(string name, float length, ushort bone, Quaternion rot0, Quaternion rot1)
    {
        var track = new OgreAnimationTrack { Bone = bone };
        track.KeyFrames.Add(new OgreKeyFrame(0, rot0, Vector3.Zero, Vector3.One, false));
        track.KeyFrames.Add(new OgreKeyFrame(length, rot1, Vector3.Zero, Vector3.One, false));
        var anim = new OgreAnimation { Name = name, Length = length };
        anim.Tracks.Add(track);
        return anim;
    }

    static Quaternion Nlerp(Quaternion a, Quaternion b, float t)
    {
        if (Quaternion.Dot(a, b) < 0) b = -b;
        return Quaternion.Normalize(new Quaternion(
            a.X + (b.X - a.X) * t,
            a.Y + (b.Y - a.Y) * t,
            a.Z + (b.Z - a.Z) * t,
            a.W + (b.W - a.W) * t));
    }

    static float AngleDeg(Quaternion a, Quaternion b)
    {
        float dot = Math.Clamp(MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b))), 0, 1);
        return 2 * MathF.Acos(dot) * (180f / MathF.PI);
    }

    [Fact]
    public void PoseScratch_override_pulls_only_tracked_bones_with_slerp_and_preserves_untracked_bones()
    {
        var spineBind = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.3f);
        var spine1Bind = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -0.4f);
        var skel = TwoBoneSkeleton(spineBind, spine1Bind);

        var baseDelta0 = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        var baseDelta1 = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 3);
        var baseAnim = new OgreAnimation { Name = "base", Length = 1 };
        var t0 = new OgreAnimationTrack { Bone = 0 };
        t0.KeyFrames.Add(new OgreKeyFrame(0, baseDelta0, Vector3.Zero, Vector3.One, false));
        var t1 = new OgreAnimationTrack { Bone = 1 };
        t1.KeyFrames.Add(new OgreKeyFrame(0, baseDelta1, Vector3.Zero, Vector3.One, false));
        baseAnim.Tracks.Add(t0);
        baseAnim.Tracks.Add(t1);
        skel.Animations.Add(baseAnim);

        // Override clip only authors bone 0; bone 1 has no track despite being listed in Override.
        var overDelta0 = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.8f);
        skel.Animations.Add(SingleTrackClip("over", 1, 0, overDelta0, overDelta0));

        var rig = new SkeletonRig(skel);
        var baseDef = new LayerDef(rig.Clip("base")!, null, [], "base");
        var overDef = new LayerDef(rig.Clip("over")!, null, [0, 1], "over");
        var scratch = new PoseScratch(rig);

        scratch.PoseDerived(null, [new ActiveLayer(baseDef, 0, 1f), new ActiveLayer(overDef, 0, 0.5f)]);

        var afterBase0 = Quaternion.Normalize(spineBind * baseDelta0);
        var afterBase1 = Quaternion.Normalize(spine1Bind * baseDelta1);
        var expected0 = Quaternion.Normalize(Quaternion.Slerp(afterBase0, spineBind, 0.5f) * Nlerp(Quaternion.Identity, overDelta0, 0.5f));
        var expectedDerived1 = Quaternion.Normalize(expected0 * afterBase1);

        Assert.True(AngleDeg(expected0, scratch.DerivedRotation[0]) < 0.01f);
        Assert.True(AngleDeg(expectedDerived1, scratch.DerivedRotation[1]) < 0.01f);

        // At w >= 0.99, bone 0 snaps to bind before rotating while untracked bone 1 still keeps baseDelta1.
        scratch.PoseDerived(null, [new ActiveLayer(baseDef, 0, 1f), new ActiveLayer(overDef, 0, 0.99f)]);

        var expectedSnap0 = Quaternion.Normalize(spineBind * Nlerp(Quaternion.Identity, overDelta0, 0.99f));
        var expectedSnapDerived1 = Quaternion.Normalize(expectedSnap0 * afterBase1);

        Assert.True(AngleDeg(expectedSnap0, scratch.DerivedRotation[0]) < 0.01f);
        Assert.True(AngleDeg(expectedSnapDerived1, scratch.DerivedRotation[1]) < 0.01f);
    }

    /// <summary>
    /// Carrying another character does not suppress hit-reaction stumbles, while being carried still does (#4078).
    /// </summary>
    [Fact]
    public void Stumbles_match_when_carrying_left_or_right_but_not_when_being_carried()
    {
        var stumble = Record("10-anim.mod", "mid blow light", FcsRecordType.Animation);
        stumble.Strings["anim name"] = "mid blow light";
        stumble.Strings["layer"] = "all";
        stumble.Bools["is action"] = true;
        stumble.Bools["big stumble"] = false;
        stumble.Bools["unarmed"] = true;
        stumble.Ints["is combat mode"] = 2;
        stumble.Ints["stealth mode"] = 2;
        stumble.Ints["has weapon L"] = 2;
        stumble.Ints["has weapon R"] = 2;
        stumble.Ints["stumble from"] = 0;
        stumble.References["stumbles"] = [new FcsReference("chest-1", 0, 0, 0)];

        var db = new GameDatabase();
        db.Apply(File(stumble), "test.mod");
        var library = AnimationLibrary.FromDatabase(db);
        var into = new List<(int Index, float Weight)>();

        library.Stumbles("chest-1", big: false, side: 0, new AnimationStance { Combat = true, CarryingLeft = true }, playing: -1, into);
        Assert.Single(into);

        into.Clear();
        library.Stumbles("chest-1", big: false, side: 0, new AnimationStance { Combat = true, CarryingRight = true }, playing: -1, into);
        Assert.Single(into);

        into.Clear();
        library.Stumbles("chest-1", big: false, side: 0, new AnimationStance { Combat = true, BeingCarried = true }, playing: -1, into);
        Assert.Empty(into);
    }
}
