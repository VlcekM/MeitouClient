using System.Numerics;

namespace Meitou.Data.Characters;

/// <summary>
/// A smooth forward bulge of a character's look (docs/modding.md "Look bulges"): centred <see cref="Offset"/> (model space units, +Z forward,
/// +Y up) from <see cref="Bone"/>'s bind position, reaching <see cref="Radius"/> units, pushing the surface at its front out by up to
/// <see cref="Push"/> units. Applied in bind space to the body and every part worn on the shared skeleton alike, so worn layers keep their order
/// (<see cref="Ogre.OgreMeshBulge"/>). Engine API, not in the original.
/// </summary>
public readonly record struct LookBulge(string Bone, Vector3 Offset, float Radius, float Push);
