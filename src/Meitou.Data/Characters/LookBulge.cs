using System.Numerics;

namespace Meitou.Data.Characters;

/// <summary>
/// A radial edit of a character's look, centred at <see cref="Offset"/> from <see cref="Bone"/>'s bind position in model units (+Z forward,
/// +Y up). Positive <see cref="Push"/> moves the surface out, negative draws it in. The body and layers on its skeleton move together
/// (<see cref="Ogre.OgreMeshBulge"/>, docs/modding.md "Look bulges").
/// </summary>
public readonly record struct LookBulge(string Bone, Vector3 Offset, float Radius, float Push)
{
    /// <summary>
    /// Which side of the centre to affect in model bind space: only its direction matters, and zero affects every side (weight, a muscle). The
    /// default is forward, as a belly.
    /// </summary>
    public Vector3 Direction { get; init; } = Vector3.UnitZ;

    /// <summary>
    /// The reach along the model's X, Y and Z axes as shares of <see cref="Radius"/>: (1, 1, 1) a ball, a longer axis an ellipsoid along it (an
    /// upper arm lies along X in the bind pose). The push is capped by the shortest reach.
    /// </summary>
    public Vector3 Stretch { get; init; } = Vector3.One;
}
