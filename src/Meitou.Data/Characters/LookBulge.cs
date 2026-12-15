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
    /// Which side of the centre to affect in model bind space. Only the direction matters. The default preserves forward bulges.
    /// </summary>
    public Vector3 Direction { get; init; } = Vector3.UnitZ;
}
