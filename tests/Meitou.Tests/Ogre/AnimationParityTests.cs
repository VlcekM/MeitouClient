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

    static byte[] MinimalSkeletonBytes(string clipName, float clipLength)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        void String(string s) => w.Write(Encoding.UTF8.GetBytes(s + "\n"));
        void Begin(OgreSkeletonChunk id, out long start)
        {
            w.Write((ushort)id);
            start = ms.Position;
            w.Write(0u);
        }
        void End(long start, int? declared = null)
        {
            long end = ms.Position;
            ms.Position = start;
            w.Write((uint)(declared ?? (int)(end - start + 2)));
            ms.Position = end;
        }

        w.Write((ushort)OgreSkeletonChunk.Header);
        String(OgreSkeletonReader.Version180);

        Begin(OgreSkeletonChunk.Bone, out long boneStart);
        String("Bip01");
        w.Write((ushort)0);
        w.Write(0f); w.Write(0f); w.Write(0f);
        w.Write(0f); w.Write(0f); w.Write(0f); w.Write(1f);
        End(boneStart, OgreSkeletonReader.BoneLengthWithoutScale);

        Begin(OgreSkeletonChunk.Animation, out long animStart);
        String(clipName);
        w.Write(clipLength);
        End(animStart);

        return ms.ToArray();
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
    public void AnimationMask_prefers_enabled_record_over_disabled_and_honours_record_id()
    {
        var disabledBase = Record("1-base.mod", "run carry", FcsRecordType.Animation);
        disabledBase.Bools["disabled"] = true;
        disabledBase.Strings["anim name"] = "run_carry_old";
        disabledBase.Bools["override L arm"] = true;

        var replacement = Record("2-mod.mod", "run carry", FcsRecordType.Animation);
        replacement.Strings["anim name"] = "run_carry_new";
        replacement.Bools["override R arm"] = true;

        var alternate = Record("3-mod.mod", "run carry", FcsRecordType.Animation);
        alternate.Strings["anim name"] = "run_carry_alt";
        alternate.Bools["override head"] = true;

        var onlyDisabled = Record("4-base.mod", "retired clip", FcsRecordType.Animation);
        onlyDisabled.Bools["disabled"] = true;
        onlyDisabled.Strings["anim name"] = "retired_anim";

        var db = new GameDatabase();
        db.Apply(File(disabledBase, onlyDisabled), "base.mod");
        db.Apply(File(replacement, alternate), "mod.mod");

        var byName = AnimationMask.Find(db, "run carry");
        Assert.Equal("run_carry_new", byName.AnimationName);
        Assert.Contains("Bip01 R Hand", byName.OverrideBones);
        Assert.DoesNotContain("Bip01 L Hand", byName.OverrideBones);

        var byId = AnimationMask.Find(db, "run carry", "3-mod.mod");
        Assert.Equal("run_carry_alt", byId.AnimationName);
        Assert.Contains("Bip01 Head", byId.OverrideBones);

        var fallback = AnimationMask.Find(db, "retired clip");
        Assert.Equal("retired_anim", fallback.AnimationName);
    }

    [Fact]
    public void SkeletonRig_skips_deletions_and_overrides_when_animation_file_preprocess_is_false()
    {
        var race = Record("1-race.mod", "TestRace", FcsRecordType.Race);
        var defaultPre = Record("2-file.mod", "PreprocessedFile", FcsRecordType.AnimationFile);
        defaultPre.Filenames["male animation"] = @"data\pre.skeleton";

        var noPre = Record("3-file.mod", "RawFile", FcsRecordType.AnimationFile);
        noPre.Filenames["male animation"] = @"data\raw.skeleton";
        noPre.Bools["preprocess"] = false;

        race.References["animation files"] =
        [
            new FcsReference { TargetStringId = defaultPre.StringId },
            new FcsReference { TargetStringId = noPre.StringId },
        ];

        var animPre = Record("4-anim.mod", "clip_pre", FcsRecordType.Animation);
        animPre.Bools["delete spine0"] = true;
        animPre.Bools["override head"] = true;
        animPre.Bools["relocates"] = true;

        var animRaw = Record("5-anim.mod", "clip_raw", FcsRecordType.Animation);
        animRaw.Bools["delete spine0"] = true;
        animRaw.Bools["override head"] = true;
        animRaw.Bools["relocates"] = true;

        var db = new GameDatabase();
        db.Apply(File(race, defaultPre, noPre, animPre, animRaw), "test.mod");

        var entries = AnimationFiles.EntriesOf(db, db.Find(race.StringId)!, null, female: false);
        Assert.Equal(2, entries.Count);
        Assert.True(entries[0].Preprocess);
        Assert.False(entries[1].Preprocess);

        var baseSkel = new OgreSkeleton { StoredBlendMode = OgreSkeletonBlendMode.Cumulative };
        baseSkel.Bones.Add(new OgreBone { Name = "Bip01", Handle = 0 });
        baseSkel.Bones.Add(new OgreBone { Name = "Bip01 Spine", Handle = 1, Parent = 0 });
        baseSkel.Bones.Add(new OgreBone { Name = "Bip01 Head", Handle = 2, Parent = 1 });

        var preSkel = new OgreSkeleton();
        preSkel.Animations.Add(SingleTrackClip("clip_pre", 1, 1, Quaternion.Identity, Quaternion.Identity));

        var rawSkel = new OgreSkeleton();
        rawSkel.Animations.Add(SingleTrackClip("clip_raw", 1, 1, Quaternion.Identity, Quaternion.Identity));

        var rig = new SkeletonRig(
            baseSkel,
            [new Lazy<OgreSkeleton?>(() => preSkel), new Lazy<OgreSkeleton?>(() => rawSkel)],
            [true, false]);

        var preLayer = rig.Layer(db, "clip_pre", animPre.StringId)!;
        Assert.NotNull(preLayer.Excluded);
        Assert.True(preLayer.Excluded![1]);
        Assert.Contains(2, preLayer.Override);
        Assert.Equal(0, preLayer.RootMotionBone);

        var rawLayer = rig.Layer(db, "clip_raw", animRaw.StringId)!;
        Assert.Null(rawLayer.Excluded);
        Assert.Empty(rawLayer.Override);
        Assert.Equal(0, rawLayer.RootMotionBone);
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

    [Fact]
    public void PoseScratch_clamps_non_looping_layers_and_wraps_looping_layers()
    {
        var skel = new OgreSkeleton { StoredBlendMode = OgreSkeletonBlendMode.Cumulative };
        skel.Bones.Add(new OgreBone { Name = "Bip01", Handle = 0, Orientation = Quaternion.Identity });
        var endRot = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        skel.Animations.Add(SingleTrackClip("swing", 1f, 0, Quaternion.Identity, endRot));

        var rig = new SkeletonRig(skel);
        var def = new LayerDef(rig.Clip("swing")!, null, [], "swing");
        var scratch = new PoseScratch(rig);

        scratch.PoseDerived(null, [new ActiveLayer(def, 1.25f, 1f) { Loops = false }]);
        Assert.True(AngleDeg(endRot, scratch.DerivedRotation[0]) < 0.01f);

        scratch.PoseDerived(null, [new ActiveLayer(def, 1.25f, 1f) { Loops = true }]);
        var quarterRot = Nlerp(Quaternion.Identity, endRot, 0.25f);
        Assert.True(AngleDeg(quarterRot, scratch.DerivedRotation[0]) < 0.01f);
    }

    [Fact]
    public void AnimationSystem_synchs_zero_move_speed_layers_and_publishes_record_id_and_loops()
    {
        var lowerRun = Record("1-anim.mod", "run lower", FcsRecordType.Animation);
        lowerRun.Strings["anim name"] = "run_lower";
        lowerRun.Strings["layer"] = "lower";
        lowerRun.Floats["move speed"] = 100f;
        lowerRun.Floats["play speed"] = 0.02f;
        lowerRun.Bools["synchs"] = true;
        lowerRun.Bools["loop"] = true;
        lowerRun.Ints["is combat mode"] = 1;
        lowerRun.Bools["unarmed"] = true;

        // Synched upper guard with move speed == 0: must still lock its time to Phase + SynchOffset.
        var upperSynch = Record("2-anim.mod", "guard synch", FcsRecordType.Animation);
        upperSynch.Strings["anim name"] = "guard_synch";
        upperSynch.Strings["layer"] = "upper";
        upperSynch.Floats["move speed"] = 0f;
        upperSynch.Floats["synch offset"] = 0.25f;
        upperSynch.Bools["idle"] = true;
        upperSynch.Ints["is combat mode"] = 1;
        upperSynch.Bools["synchs"] = true;
        upperSynch.Bools["loop"] = false;
        upperSynch.Bools["unarmed"] = true;

        var oneShot = Record("3-anim.mod", "stumble_test", FcsRecordType.Animation);
        oneShot.Strings["anim name"] = "stumble_test";
        oneShot.Strings["layer"] = "all";
        oneShot.Bools["loop"] = false;
        oneShot.Bools["synchs"] = false;
        oneShot.Bools["is action"] = true;

        var db = new GameDatabase();
        db.Apply(File(lowerRun, upperSynch, oneShot), "test.mod");

        var library = AnimationLibrary.FromDatabase(db);
        var lengths = new AnimationLengths()
            .Add("run_lower", 1f)
            .Add("guard_synch", 2f)
            .Add("stumble_test", 1f);
        var system = new AnimationSystem(library, lengths);

        var anim = new CharacterAnimation { Rate = 1f };
        var cold = new CharacterCold { InCombat = true };
        system.Update(anim, cold, speed: 100f, dt: 0.1f, seed: 1, key: 1, tick: 1);

        var published = new List<AnimationLayer>();
        system.Publish(anim, published);

        var upperLayer = Assert.Single(published, l => l.Name == "guard synch");
        float expectedTime = (anim.Phase + 0.25f - MathF.Floor(anim.Phase + 0.25f)) * 2f;
        Assert.Equal(expectedTime, upperLayer.Time, precision: 4);
        Assert.True(upperLayer.Loops);
        Assert.Equal("2-anim.mod", upperLayer.RecordId);

        // Verify a non-looping one-shot publishes Loops = false and its exact RecordId.
        var oneShotAnim = new CharacterAnimation { Count = 1 };
        oneShotAnim.Layers[0] = new CharacterAnimation.Layer
        {
            Definition = library.IndexOf("stumble_test"),
            Time = 0.5f,
            Weight = 1f,
            Target = 1f,
            Length = 1f,
        };
        system.Publish(oneShotAnim, published);
        var oneShotLayer = Assert.Single(published);
        Assert.False(oneShotLayer.Loops);
        Assert.Equal("3-anim.mod", oneShotLayer.RecordId);
    }

    [Fact]
    public void AnimationLengths_prefers_sex_specific_base_skeleton_for_person()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "meitou-anim-lengths-" + Guid.NewGuid().ToString("N"));
        try
        {
            string meshes = Path.Combine(tempRoot, "data", "character", "meshes");
            Directory.CreateDirectory(meshes);
            System.IO.File.WriteAllBytes(Path.Combine(meshes, "male_skeleton.skeleton"), MinimalSkeletonBytes("guard5", 1.2f));
            System.IO.File.WriteAllBytes(Path.Combine(meshes, "female_skeleton.skeleton"), MinimalSkeletonBytes("guard5", 2.4f));

            var race = Record("1-race.mod", "TestRace", FcsRecordType.Race);
            var db = new GameDatabase();
            db.Apply(File(race), "test.mod");

            var lengths = AnimationLengths.Load(tempRoot, db);
            var male = CharacterAppearance.Build(db, tempRoot, "TestRace", new CharacterOptions { Female = false });
            var female = CharacterAppearance.Build(db, tempRoot, "TestRace", new CharacterOptions { Female = true });

            Assert.Equal(1.2f, lengths.ForPerson(male).Of("guard5"), precision: 4);
            Assert.Equal(2.4f, lengths.ForPerson(female).Of("guard5"), precision: 4);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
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
