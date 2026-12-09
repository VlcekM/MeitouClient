using System.Numerics;
using Meitou.Data.Characters;
using Meitou.Data.Ogre;

namespace Meitou.Game.Rendering.Characters;

/// <summary>
/// What a mesh is changed by when it loads, part of its cache key: an armour fit (<see cref="ArmourClipFix"/>) and a look's bulges in the
/// mesh's bind space (<see cref="OgreMeshBulge"/>, docs/modding.md "Look bulges"), applied in that order.
/// </summary>
internal sealed record MeshEdits(ArmourClipFix.Spec? Fit, MeshBulge[]? Bulges)
{
    /// <summary>
    /// The edits of a mesh: <paramref name="fit"/>, and the bulges of <paramref name="bulged"/> (the body, or a part worn on the shared skeleton;
    /// null for any other part) placed at their bones on <paramref name="rig"/>; null when there are none.
    /// </summary>
    public static MeshEdits? Of(ArmourClipFix.Spec? fit, CharacterAppearance? bulged, SkeletonRig rig)
    {
        var bulges = bulged is { Bulges.Count: > 0 } ? Place(bulged.Bulges, rig) : null;
        return fit is null && bulges is null ? null : new MeshEdits(fit, bulges);
    }

    /// <summary>
    /// The look's bulges in bind space, each forward (+Z) from its bone's bind position by its offset; a bulge whose bone the rig lacks is left out.
    /// Null when none is left.
    /// </summary>
    static MeshBulge[]? Place(IReadOnlyList<LookBulge> bulges, SkeletonRig rig)
    {
        var placed = bulges
            .Where(b => rig.Handle(b.Bone) is not null)
            .Select(b => new MeshBulge(rig.BindPosition[rig.Handle(b.Bone)!.Value] + b.Offset, Vector3.UnitZ, b.Radius, b.Push))
            .ToArray();
        return placed.Length == 0 ? null : placed;
    }

    /// <summary>
    /// Equal edits: the same fit and the same bulges in order.
    /// </summary>
    public bool Equals(MeshEdits? other) =>
        other is not null && Equals(Fit, other.Fit) && (Bulges ?? []).AsSpan().SequenceEqual(other.Bulges ?? []);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Fit);
        foreach (var bulge in Bulges ?? []) hash.Add(bulge);
        return hash.ToHashCode();
    }
}
