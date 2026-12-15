using System.Numerics;
using Meitou.Data.Ogre;

namespace Meitou.Data.Characters;

/// <summary>
/// A radial edit of a character's look, centred at <see cref="Offset"/> from <see cref="Bone"/>'s bind position in model units (+Z forward,
/// +Y up; the bone's own axes with <see cref="AlongBone"/>). Positive <see cref="Push"/> moves the surface out, negative draws it in. The body
/// and layers on its skeleton move together (<see cref="OgreMeshBulge"/>, docs/modding.md "Look bulges").
/// </summary>
public readonly record struct LookBulge(string Bone, Vector3 Offset, float Radius, float Push)
{
    /// <summary>
    /// Which side of the centre to affect: only its direction matters, and exactly zero affects every side (weight, a muscle). The default is
    /// forward, as a belly.
    /// </summary>
    public Vector3 Direction { get; init; } = Vector3.UnitZ;

    /// <summary>
    /// The reach along the X, Y and Z axes as shares of <see cref="Radius"/>: (1, 1, 1) a ball, a longer axis an ellipsoid along it. The push
    /// is capped by the shortest reach.
    /// </summary>
    public Vector3 Stretch { get; init; } = Vector3.One;

    /// <summary>
    /// Whether <see cref="Offset"/>, <see cref="Direction"/> and <see cref="Stretch"/> are in <see cref="Bone"/>'s own axes as it lies in the
    /// bind pose (an ellipsoid along an arm bone, whatever way a race's skeleton holds its arms), not the model's.
    /// </summary>
    public bool AlongBone { get; init; }

    /// <summary>
    /// Why this bulge can never move anything (no bone, or <see cref="OgreMeshBulge.Problem"/>); null when it is valid.
    /// </summary>
    public string? Problem() =>
        Bone is null
            ? "it has no bone"
            : !float.IsFinite(Offset.X) || !float.IsFinite(Offset.Y) || !float.IsFinite(Offset.Z)
                ? "its offset is not a number"
                : OgreMeshBulge.Problem(Radius, Push, Direction, Stretch, Quaternion.Identity);
}
