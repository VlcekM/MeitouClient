using System.Numerics;
using Meitou.Data.Characters;
using Meitou.Data.Ogre;

namespace Meitou.Game.Rendering.Characters;

/// <summary>
/// What a mesh is changed by when it loads, part of its cache key: an armour fit (<see cref="ArmourClipFix"/>). Look bulges are placed into
/// bind space by <see cref="Place"/> and baked on the GPU by <see cref="CharacterBulgeArena"/>.
/// </summary>
internal sealed record MeshEdits(ArmourClipFix.Spec? Fit)
{
    /// <summary>
    /// The look's bulges in bind space, offset from each bone's bind position along the model axes, or the bone's own with
    /// <see cref="LookBulge.AlongBone"/>. A bulge without a bone, whose bone the rig lacks, or that can move nothing (a zero push, a value out of
    /// range) is skipped. Null when none is left.
    /// </summary>
    internal static MeshBulge[]? Place(IReadOnlyList<LookBulge> bulges, SkeletonRig rig)
    {
        var placed = new List<MeshBulge>(bulges.Count);
        foreach (var b in bulges)
        {
            if (b.Bone is null || rig.Handle(b.Bone) is not { } bone) continue;

            var bulge = InBindSpace(b, rig, bone);
            if (OgreMeshBulge.Moves(bulge)) placed.Add(bulge);
        }

        return placed.Count == 0 ? null : [.. placed];
    }

    /// <summary>
    /// <paramref name="b"/> placed at bone <paramref name="bone"/> of <paramref name="rig"/>: its offset and side in the model's axes, or turned by
    /// the bone's bind rotation with <see cref="LookBulge.AlongBone"/>, whose stretch then scales along the bone's axes.
    /// </summary>
    static MeshBulge InBindSpace(LookBulge b, SkeletonRig rig, int bone)
    {
        var at = rig.BindPosition[bone];
        if (!b.AlongBone) return ModelBulge(b, at);

        var turn = Quaternion.Normalize(Quaternion.Inverse(rig.BindRotationInverse[bone]));
        var side = Vector3.Transform(b.Direction, turn);
        return new MeshBulge(at + Vector3.Transform(b.Offset, turn), side, b.Radius, b.Push) { Stretch = b.Stretch, Axes = turn };
    }

    /// <summary>
    /// Apply a model-axis look edit relative to a skeleton joint or a rigid attachment's local pivot.
    /// </summary>
    internal static MeshBulge ModelBulge(LookBulge b, Vector3 at) =>
        new(at + b.Offset, b.Direction, b.Radius, b.Push) { Stretch = b.Stretch };
}
