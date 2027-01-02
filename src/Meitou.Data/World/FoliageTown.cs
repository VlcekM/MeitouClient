using System.Numerics;

namespace Meitou.Data.World;

/// <summary>
/// A town that keeps foliage away: X/Z, its <c>no-foliage range</c> and whether the player's faction owns it (resource meshes then grow inside the
/// range).
/// </summary>
public readonly record struct FoliageTown(Vector2 At, float Range, bool Owned = false)
{
    /// <summary>
    /// Not a town but one rock a building stands in (the "Rocks stay out of buildings" fix, docs/optional-fixes.md): only the foliage rooted within
    /// <see cref="Range"/> stays away, and it never counts as a point's nearest town.
    /// </summary>
    public bool BuiltOver { get; init; }

    /// <summary>
    /// How far from it a point's placement can change: a town can become the nearest one for a point a level town's range covered, so as far as the
    /// level towns' largest range <paramref name="levelRange"/>.
    /// </summary>
    public float Reach(float levelRange) => BuiltOver ? Range : MathF.Max(Range, levelRange);

    /// <summary>
    /// The town's X/Z and range.
    /// </summary>
    public void Deconstruct(out Vector2 at, out float range) => (at, range) = (At, Range);
}