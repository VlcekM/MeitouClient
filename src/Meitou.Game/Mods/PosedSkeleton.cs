using System.Numerics;
using Meitou.Data.Characters;

namespace Meitou.Modding;

/// <summary>
/// A character's animated pose as <see cref="IPoseModifier.AdjustPose"/> gets it: bones by handle, in model space (+X left, +Y up, +Z forward).
/// Every change carries the bone's whole subtree and adds to what earlier modifiers did. Valid only during the call. A number that is not finite
/// throws, which turns the modifier off: it would break the drawn character and its IK for good.
/// </summary>
public readonly struct PosedSkeleton
{
    /// <summary>
    /// The posed transforms being changed.
    /// </summary>
    readonly PoseScratch _pose;

    internal PosedSkeleton(SkeletonRig rig, PoseScratch pose) => (Rig, _pose) = (rig, pose);

    /// <summary>
    /// The skeleton posed.
    /// </summary>
    public SkeletonRig Rig { get; }

    /// <summary>
    /// The handle of the bone named <paramref name="name"/>; null when this skeleton has none.
    /// </summary>
    public int? Bone(string name) => Rig.Handle(name);

    /// <summary>
    /// Where the bone's joint is.
    /// </summary>
    public Vector3 Position(int bone) => _pose.DerivedPosition[bone];

    /// <summary>
    /// The bone's rotation.
    /// </summary>
    public Quaternion Rotation(int bone) => _pose.DerivedRotation[bone];

    /// <summary>
    /// Turns the bone about its joint. Turns add up: use it for offsets that should stack (a flinch, a lean).
    /// </summary>
    public void Turn(int bone, Quaternion turn)
    {
        float length = turn.LengthSquared();
        Finite(length > 0 ? length : float.NaN, nameof(turn));
        _pose.Turn(bone, Quaternion.Normalize(turn));
    }

    /// <summary>
    /// Moves the bone.
    /// </summary>
    public void Move(int bone, Vector3 offset)
    {
        Finite(offset.LengthSquared(), nameof(offset));
        _pose.Move(bone, offset);
    }

    /// <summary>
    /// Turns <paramref name="bone"/> only as far as needed for the line to <paramref name="tip"/> to lean <paramref name="radians"/> towards
    /// <paramref name="toward"/>. Use it for clearance (arms out from bulky armour): mods asking for the same direction do not stack, the
    /// largest request holds. <paramref name="weight"/> (0 to 1) fades it with the caller's own condition.
    /// </summary>
    public void LeanAtLeast(int bone, int tip, Vector3 toward, float radians, float weight = 1)
    {
        Finite(toward.LengthSquared() + radians + weight, nameof(toward));
        _pose.LeanAtLeast(bone, tip, toward, radians, weight);
    }

    /// <summary>
    /// Refuses a number that would spread through the pose.
    /// </summary>
    static void Finite(float value, string name)
    {
        if (!float.IsFinite(value)) throw new ArgumentOutOfRangeException(name, "A pose takes finite numbers only.");
    }
}
