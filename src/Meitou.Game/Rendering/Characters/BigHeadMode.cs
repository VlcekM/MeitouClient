using System.Numerics;
using System.Runtime.CompilerServices;
using Meitou.Data.Characters;

namespace Meitou.Game.Rendering.Characters;

/// <summary>
/// The <c>bighead</c> and <c>bobblehead</c> switches (optional, off): enlarges every character's head (and its descendant bones and
/// head-attached parts) around the neck-head joint, with optional spring-damper wobble stepped in game time. Drawing only: the simulation
/// never sees it.
/// </summary>
static class BigHeadMode
{
    #region Settings

    /// <summary>
    /// Classic arcade head scale factor.
    /// </summary>
    public const float DefaultScale = 2.2f;

    /// <summary>
    /// The big-head switch is on.
    /// </summary>
    public static bool Enabled { get; set; }

    /// <summary>
    /// The optional bobblehead spring-wobble switch is on (active when <see cref="Enabled"/> is on).
    /// </summary>
    public static bool Wobble { get; set; }

    /// <summary>
    /// The uniform head scale applied around the neck-head pivot.
    /// </summary>
    public static float Scale { get; set; } = DefaultScale;

    #endregion

    #region Head rig

    /// <summary>
    /// Name substrings that disqualify a bone from being picked by the fallback <c>"head"</c> name search.
    /// </summary>
    static readonly string[] ExcludedTokens = ["nub", "end", "dummy", "target", "cam", "hair", "hat", "helmet", "cloth", "sway"];

    /// <summary>
    /// Cached head-bone subtrees per skeleton rig.
    /// </summary>
    static readonly ConditionalWeakTable<SkeletonRig, HeadRig> Rigs = new();

    /// <summary>
    /// Cached head-bone subtree and bind-pose up axis for one <see cref="SkeletonRig"/>.
    /// </summary>
    internal sealed class HeadRig(int headBone, int[] bones, bool[] mask, Vector3 bindUp, float lever)
    {
        /// <summary>
        /// Sentinel returned for skeletons that have no head bone.
        /// </summary>
        public static readonly HeadRig None = new(-1, [], [], Vector3.UnitY, 2f);

        /// <summary>
        /// Handle of the root head bone, or -1 if none was found.
        /// </summary>
        public readonly int HeadBone = headBone;

        /// <summary>
        /// Handles of the head bone and all of its descendants in skeleton traversal order.
        /// </summary>
        public readonly int[] Bones = bones;

        /// <summary>
        /// Per-bone membership mask for <see cref="Bones"/>.
        /// </summary>
        public readonly bool[] Mask = mask;

        /// <summary>
        /// Unit neck-to-head direction in bind space.
        /// </summary>
        public readonly Vector3 BindUp = bindUp;

        /// <summary>
        /// Effective lever length used by the bobblehead spring.
        /// </summary>
        public readonly float Lever = lever;
    }

    /// <summary>
    /// Returns (and caches) the head bone and full descendant subtree for <paramref name="rig"/>.
    /// </summary>
    internal static HeadRig RigOf(SkeletonRig rig) => Rigs.GetValue(rig, BuildRig);

    /// <summary>
    /// Collects the head bone, its descendants, bind-pose up direction, and lever length for <paramref name="rig"/>.
    /// </summary>
    static HeadRig BuildRig(SkeletonRig rig)
    {
        int count = rig.BoneCount;
        if (count <= 0) return HeadRig.None;

        int head = FindHeadBone(rig);
        if (head < 0 || head >= count) return HeadRig.None;

        var mask = new bool[count];
        mask[head] = true;
        var list = new List<int>(8);

        foreach (int h in rig.Order)
        {
            if (h < 0 || h >= count) continue;

            if (h == head)
            {
                list.Add(h);
                continue;
            }

            int p = rig.Parent[h];
            if (p >= 0 && p < count && mask[p])
            {
                mask[h] = true;
                list.Add(h);
            }
        }

        var bindUp = Vector3.UnitY;
        float lever = 2f;
        int parent = rig.Parent[head];

        if (parent >= 0 && parent < count && head < rig.BindPosition.Length && parent < rig.BindPosition.Length)
        {
            var d = rig.BindPosition[head] - rig.BindPosition[parent];
            float len = d.Length();

            if (float.IsFinite(len) && len > 1e-3f)
            {
                bindUp = d / len;
                lever = Math.Clamp(len * 1.5f, 1f, 4f);
            }
        }

        return new HeadRig(head, [.. list], mask, bindUp, lever);
    }

    /// <summary>
    /// Locates the primary head bone handle on <paramref name="rig"/>, falling back from the rig's head bone to name matching.
    /// </summary>
    static int FindHeadBone(SkeletonRig rig)
    {
        if (rig.HeadBone >= 0 && rig.HeadBone < rig.BoneCount) return rig.HeadBone;

        foreach (int h in rig.Order)
        {
            var name = rig.ByHandle[h]?.Name;
            if (name is null) continue;

            if (name.Equals("Bip01 Head", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Head", StringComparison.OrdinalIgnoreCase))
            {
                return h;
            }
        }

        foreach (int h in rig.Order)
        {
            var name = rig.ByHandle[h]?.Name;
            if (name is null || !name.Contains("head", StringComparison.OrdinalIgnoreCase)) continue;
            if (!HasExcludedToken(name)) return h;
        }

        return -1;
    }

    /// <summary>
    /// Reports whether <paramref name="name"/> contains any non-head accessory or helper token.
    /// </summary>
    static bool HasExcludedToken(string name)
    {
        foreach (var tok in ExcludedTokens)
            if (name.Contains(tok, StringComparison.OrdinalIgnoreCase)) return true;

        return false;
    }

    #endregion

    #region Pose transform

    /// <summary>
    /// Applies big-head scaling (and optional bobblehead wobble) to the posed bone palette and head-attached slots of <paramref name="asset"/>.
    /// </summary>
    public static void Apply(
        CharacterAsset asset,
        Span<Matrix4x4> bones,
        Span<Matrix4x4> attach,
        in Matrix4x4 world,
        double motionSeconds,
        bool snap,
        bool ragdoll,
        ref State state)
    {
        var rig = asset.Rig;
        var headRig = RigOf(rig);
        if (headRig.HeadBone < 0 || headRig.HeadBone >= bones.Length) return;

        float scale = Math.Clamp(Scale, 0.25f, 6f);
        bool wobbleOn = Wobble;
        if (MathF.Abs(scale - 1f) < 1e-4f && !wobbleOn) return;

        var headSkin = bones[headRig.HeadBone];
        var pivotModel = Vector3.Transform(rig.BindPosition[headRig.HeadBone], headSkin);
        if (!IsFinite(pivotModel)) return;

        var wobble = ComputeWobble(headRig, in headSkin, pivotModel, in world, motionSeconds, snap, ragdoll, wobbleOn, ref state);

        var xf = HeadTransform(pivotModel, scale, wobble);
        if (!IsFinite(in xf)) return;

        ApplyTransform(asset, headRig, bones, attach, in xf);
    }

    /// <summary>
    /// Model-space transform scaling uniformly by <paramref name="scale"/> and rotating by <paramref name="wobbleModel"/>
    /// around <paramref name="pivotModel"/>.
    /// </summary>
    internal static Matrix4x4 HeadTransform(Vector3 pivotModel, float scale, Quaternion wobbleModel)
    {
        var t = Matrix4x4.CreateTranslation(-pivotModel) * Matrix4x4.CreateScale(scale);
        if (wobbleModel != Quaternion.Identity) t *= Matrix4x4.CreateFromQuaternion(wobbleModel);

        return t * Matrix4x4.CreateTranslation(pivotModel);
    }

    /// <summary>
    /// Steps the optional bobblehead spring for the current pose and returns its model-space rotation, or identity when off.
    /// </summary>
    static Quaternion ComputeWobble(
        HeadRig headRig,
        in Matrix4x4 headSkin,
        Vector3 pivotModel,
        in Matrix4x4 world,
        double motionSeconds,
        bool snap,
        bool ragdoll,
        bool wobbleOn,
        ref State state)
    {
        if (!wobbleOn)
        {
            state.Valid = false;
            return Quaternion.Identity;
        }

        if (!IsFinite(in world)) return Quaternion.Identity;

        var posedUpModel = Vector3.TransformNormal(headRig.BindUp, headSkin);
        float ml2 = posedUpModel.LengthSquared();
        if (!float.IsFinite(ml2) || ml2 <= 1e-8f) return Quaternion.Identity;

        posedUpModel /= MathF.Sqrt(ml2);
        var posedUpWorld = Vector3.TransformNormal(posedUpModel, world);
        float wl2 = posedUpWorld.LengthSquared();
        if (!float.IsFinite(wl2) || wl2 <= 1e-8f) return Quaternion.Identity;

        posedUpWorld /= MathF.Sqrt(wl2);
        var pivotWorld = Vector3.Transform(pivotModel, world);
        var spring = ragdoll
            ? new SpringParams(ClassicWobble.Stiffness * 1.4f, ClassicWobble.Damping * 1.6f, ClassicWobble.MaxAngleRad * 0.5f)
            : ClassicWobble;

        return StepSpring(ref state, pivotWorld, posedUpWorld, posedUpModel, in world, headRig.Lever, motionSeconds, snap, in spring);
    }

    /// <summary>
    /// Multiplies the head bone subtree and all rigid parts, lamps, and mouth attached to those bones by <paramref name="xf"/>.
    /// </summary>
    static void ApplyTransform(CharacterAsset asset, HeadRig headRig, Span<Matrix4x4> bones, Span<Matrix4x4> attach, in Matrix4x4 xf)
    {
        foreach (int h in headRig.Bones)
        {
            if (h >= 0 && h < bones.Length) bones[h] *= xf;
        }

        var mask = headRig.Mask;
        foreach (var part in asset.Parts) ScaleAttachment(attach, mask, part.AttachIndex, part.Bone, in xf);
        foreach (var lamp in asset.Lamps) ScaleAttachment(attach, mask, lamp.AttachIndex, lamp.Bone, in xf);
        if (asset.Mouth is { } mouth) ScaleAttachment(attach, mask, mouth.AttachIndex, mouth.Bone, in xf);
    }

    /// <summary>
    /// Applies <paramref name="xf"/> to one rigid attachment slot when its parent bone belongs to the head subtree.
    /// </summary>
    static void ScaleAttachment(Span<Matrix4x4> attach, bool[] mask, int attachIndex, int bone, in Matrix4x4 xf)
    {
        if (attachIndex >= 0 && attachIndex < attach.Length && bone >= 0 && bone < mask.Length && mask[bone])
            attach[attachIndex] *= xf;
    }

    #endregion

    #region Bobblehead spring

    /// <summary>
    /// Default bobblehead spring: ~1.7 Hz, light damping, 30-degree cone limit.
    /// </summary>
    internal static readonly SpringParams ClassicWobble = new(115f, 5.8f, 30f * MathF.PI / 180f);

    /// <summary>
    /// Maximum integration substep (seconds of game time): 120 Hz minimum regardless of frame rate.
    /// </summary>
    const float MaxSubstep = 1f / 120f;

    /// <summary>
    /// A gap longer than this (seconds of game time) resets the spring to rest instead of integrating.
    /// </summary>
    const float LongGap = 0.25f;

    /// <summary>
    /// A pivot move farther than this many lever lengths in one update is treated as a teleport and resets the spring.
    /// </summary>
    const float JumpLevers = 6f;

    /// <summary>
    /// Damped spring parameters for the optional bobblehead wobble: stiffness (s^-2), damping (s^-1) and cone limit (radians).
    /// </summary>
    internal readonly record struct SpringParams(float Stiffness, float Damping, float MaxAngleRad);

    /// <summary>
    /// Per-character bobblehead spring state in world space.
    /// </summary>
    public struct State
    {
        /// <summary>
        /// Current world-space position of the spring tip.
        /// </summary>
        public Vector3 Tip;

        /// <summary>
        /// Current world-space linear velocity of the spring tip.
        /// </summary>
        public Vector3 Velocity;

        /// <summary>
        /// Neck-head pivot position in world space at the previous update.
        /// </summary>
        public Vector3 Pivot;

        /// <summary>
        /// Posed rest position of the spring tip in world space at the previous update.
        /// </summary>
        public Vector3 Rest;

        /// <summary>
        /// Motion clock timestamp (seconds) of the previous update.
        /// </summary>
        public double LastTime;

        /// <summary>
        /// Whether this state holds a valid previous update.
        /// </summary>
        public bool Valid;
    }

    /// <summary>
    /// Advances the bobblehead spring in game time and returns the model-space wobble rotation around the neck-head joint.
    /// </summary>
    internal static Quaternion StepSpring(
        ref State s,
        Vector3 pivotWorld,
        Vector3 posedUpWorld,
        Vector3 posedUpModel,
        in Matrix4x4 world,
        float lever,
        double nowSeconds,
        bool snap,
        in SpringParams p)
    {
        if (!IsFinite(pivotWorld) || !IsFinite(posedUpWorld) || !IsFinite(posedUpModel)
            || !float.IsFinite(lever) || lever < 1e-3f || !Matrix4x4.Invert(world, out var invWorld))
        {
            s.Valid = false;
            return Quaternion.Identity;
        }

        var upW = Vector3.Normalize(posedUpWorld);
        var upM = Vector3.Normalize(posedUpModel);
        var rest = pivotWorld + upW * lever;

        float dt = !s.Valid || snap || double.IsNaN(s.LastTime) ? -1f : (float)(nowSeconds - s.LastTime);
        if (dt is < 0f and > -0.05f) dt = 0f;

        if (!s.Valid || snap || dt < 0f || dt > LongGap || Vector3.Distance(pivotWorld, s.Pivot) > JumpLevers * lever)
        {
            s = ResetState(pivotWorld, rest, nowSeconds);
            return Quaternion.Identity;
        }

        if (dt == 0f) return WobbleFromTip(s.Tip - pivotWorld, upW, upM, in invWorld);

        int steps = Math.Max(1, (int)MathF.Ceiling(dt / MaxSubstep));
        float h = dt / steps;
        float cosMax = MathF.Cos(p.MaxAngleRad);
        float sinMax = MathF.Sin(p.MaxAngleRad);
        var restVel = (rest - s.Rest) / dt;

        for (int k = 1; k <= steps; k++)
        {
            float f = (float)k / steps;
            var piv = Vector3.Lerp(s.Pivot, pivotWorld, f);
            var target = Vector3.Lerp(s.Rest, rest, f);
            StepSubstep(ref s, piv, target, upW, restVel, lever, h, cosMax, sinMax, in p);
        }

        if (!IsFinite(s.Tip) || !IsFinite(s.Velocity))
        {
            s = ResetState(pivotWorld, rest, nowSeconds);
            return Quaternion.Identity;
        }

        s.Pivot = pivotWorld;
        s.Rest = rest;
        s.LastTime = nowSeconds;

        return WobbleFromTip(s.Tip - pivotWorld, upW, upM, in invWorld);
    }

    /// <summary>
    /// Builds a rest <see cref="State"/> centred on <paramref name="pivotWorld"/> and <paramref name="rest"/>.
    /// </summary>
    static State ResetState(Vector3 pivotWorld, Vector3 rest, double nowSeconds) =>
        new() { Tip = rest, Velocity = Vector3.Zero, Pivot = pivotWorld, Rest = rest, LastTime = nowSeconds, Valid = true };

    /// <summary>
    /// Integrates one substep of the damped spring, clamping the tip to the cone limit and projecting onto the lever sphere.
    /// </summary>
    static void StepSubstep(
        ref State s,
        Vector3 piv,
        Vector3 target,
        Vector3 fallbackUp,
        Vector3 restVel,
        float lever,
        float h,
        float cosMax,
        float sinMax,
        in SpringParams p)
    {
        s.Velocity += (p.Stiffness * (target - s.Tip) + p.Damping * (restVel - s.Velocity)) * h;
        s.Tip += s.Velocity * h;

        var restDir = target - piv;
        float rl = restDir.Length();
        restDir = rl > 1e-5f ? restDir / rl : fallbackUp;

        var way = s.Tip - piv;
        float wl = way.Length();
        way = wl > 1e-5f ? way / wl : restDir;

        way = ClampToCone(way, restDir, restVel, cosMax, sinMax, ref s.Velocity);

        s.Tip = piv + way * lever;
        float radial = Vector3.Dot(s.Velocity - restVel, way);
        s.Velocity -= way * radial;
    }

    /// <summary>
    /// Keeps unit direction <paramref name="way"/> within the spring's cone around <paramref name="restDir"/> and strips outward speed.
    /// </summary>
    static Vector3 ClampToCone(Vector3 way, Vector3 restDir, Vector3 restVel, float cosMax, float sinMax, ref Vector3 velocity)
    {
        float dot = Math.Clamp(Vector3.Dot(way, restDir), -1f, 1f);
        if (dot >= cosMax) return way;

        var side = way - restDir * dot;
        float sl = side.Length();
        if (sl <= 1e-6f) return restDir;

        side /= sl;
        float outward = Vector3.Dot(velocity - restVel, side);
        if (outward > 0f) velocity -= side * outward;

        return Vector3.Normalize(restDir * cosMax + side * sinMax);
    }

    /// <summary>
    /// Converts the world-space tip offset into the shortest model-space rotation from <paramref name="upModel"/> to the current tip direction.
    /// </summary>
    static Quaternion WobbleFromTip(Vector3 tipOffsetWorld, Vector3 upWorld, Vector3 upModel, in Matrix4x4 invWorld)
    {
        float len2 = tipOffsetWorld.LengthSquared();
        if (!float.IsFinite(len2) || len2 < 1e-8f) return Quaternion.Identity;

        var tipDirWorld = tipOffsetWorld / MathF.Sqrt(len2);
        if (Vector3.Dot(tipDirWorld, upWorld) > 0.999999f) return Quaternion.Identity;

        var tipDirModel = Vector3.TransformNormal(tipDirWorld, invWorld);
        float ml2 = tipDirModel.LengthSquared();
        if (!float.IsFinite(ml2) || ml2 < 1e-8f) return Quaternion.Identity;

        tipDirModel /= MathF.Sqrt(ml2);

        return FromToRotation(upModel, tipDirModel);
    }

    /// <summary>
    /// Returns the shortest rotation taking unit vector <paramref name="from"/> to unit vector <paramref name="to"/>.
    /// </summary>
    static Quaternion FromToRotation(Vector3 from, Vector3 to)
    {
        float dot = Vector3.Dot(from, to);
        if (dot >= 0.999999f) return Quaternion.Identity;

        if (dot <= -0.999999f)
        {
            var axis = Vector3.Cross(MathF.Abs(from.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY, from);
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.PI);
        }

        var c = Vector3.Cross(from, to);

        return Quaternion.Normalize(new Quaternion(c.X, c.Y, c.Z, 1f + dot));
    }

    /// <summary>
    /// Reports whether every component of <paramref name="v"/> is finite.
    /// </summary>
    static bool IsFinite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    /// <summary>
    /// Reports whether every element of <paramref name="m"/> is finite.
    /// </summary>
    static bool IsFinite(in Matrix4x4 m) =>
        float.IsFinite(m.M11) && float.IsFinite(m.M12) && float.IsFinite(m.M13) && float.IsFinite(m.M14)
        && float.IsFinite(m.M21) && float.IsFinite(m.M22) && float.IsFinite(m.M23) && float.IsFinite(m.M24)
        && float.IsFinite(m.M31) && float.IsFinite(m.M32) && float.IsFinite(m.M33) && float.IsFinite(m.M34)
        && float.IsFinite(m.M41) && float.IsFinite(m.M42) && float.IsFinite(m.M43) && float.IsFinite(m.M44);

    #endregion
}
