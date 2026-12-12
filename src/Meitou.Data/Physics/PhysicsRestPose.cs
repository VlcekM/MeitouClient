using System.Numerics;

namespace Meitou.Data.Physics;

/// <summary>
/// Where a physics file's loose bodies come to rest under gravity when what holds them stands still in the binding pose (docs/formats/lights.md
/// "Carried lanterns"): the <c>root</c> body stays, a hinge turns its far side the way gravity pulls until the bodies balance or the hinge's limit
/// stops it, and a ball joint lets its far side hang plumb below the anchor. Engine choice: the original simulates these bodies; this is their state
/// once still, worked out once per file instead of each frame.
/// </summary>
public static class PhysicsRestPose
{
    /// <summary>
    /// The step a hinge is turned by while looking for where it rests, in degrees.
    /// </summary>
    const float HingeStepDegrees = 0.5f;

    /// <summary>
    /// The turn each actor of <paramref name="file"/> takes from its file placement to its rest (model space, applied after the placement), by actor
    /// index; all identity when the file has no <c>root</c> body.
    /// </summary>
    public static Matrix4x4[] Of(PhysicsFile file)
    {
        var rest = Enumerable.Repeat(Matrix4x4.Identity, file.Actors.Count).ToArray();
        int root = file.Actors.FindIndex(a => a.Name == "root");
        if (root < 0) return rest;

        // Joints from the root outwards: each moves the far side, which carries what hangs from it.
        var placed = new HashSet<int> { root };
        var pending = file.Joints.Where(j => Valid(file, j.Actor0) && Valid(file, j.Actor1)).ToList();
        while (pending.FirstOrDefault(j => placed.Contains(j.Actor0) != placed.Contains(j.Actor1)) is { } joint)
        {
            pending.Remove(joint);
            int near = placed.Contains(joint.Actor0) ? joint.Actor0 : joint.Actor1;
            int far = near == joint.Actor0 ? joint.Actor1 : joint.Actor0;
            var side = FarSide(pending, far, placed);
            foreach (int a in side) rest[a] = rest[near];

            var turn = Settle(file, joint, far, side, rest[near]);
            foreach (int a in side) rest[a] *= turn;
            placed.Add(far);
        }

        return rest;
    }

    /// <summary>
    /// Whether <paramref name="actor"/> indexes a body of the file (not the world).
    /// </summary>
    static bool Valid(PhysicsFile file, int actor) => actor >= 0 && actor < file.Actors.Count && !file.Actors[actor].Static;

    /// <summary>
    /// <paramref name="far"/> and every actor reached from it through the joints not yet placed, never back through a placed one.
    /// </summary>
    static List<int> FarSide(List<PhysicsJoint> pending, int far, HashSet<int> placed)
    {
        var side = new List<int> { far };
        for (int i = 0; i < side.Count; i++)
            foreach (var j in pending)
                foreach (int next in new[] { j.Actor0 == side[i] ? j.Actor1 : -1, j.Actor1 == side[i] ? j.Actor0 : -1 })
                    if (next >= 0 && !placed.Contains(next) && !side.Contains(next)) side.Add(next);
        return side;
    }

    /// <summary>
    /// The turn about the joint's anchor (moved by <paramref name="carried"/>, the near side's rest) that brings the far side to rest.
    /// </summary>
    static Matrix4x4 Settle(PhysicsFile file, PhysicsJoint joint, int far, List<int> side, Matrix4x4 carried)
    {
        var anchor = Vector3.Transform(joint.Anchor, carried);
        Vector3 At(int a) => Vector3.Transform(file.Actors[a].Position, carried) - anchor;

        // A body on its anchor, or a hinge without an axis, has no way to fall.
        var axis = Vector3.TransformNormal(joint.Axis, carried);
        var turn = joint.Type switch
        {
            PhysicsJointType.Spherical when At(far).LengthSquared() > 1e-8f => SimRotation.RotationTo(At(far), -Vector3.UnitY),
            PhysicsJointType.Revolute when axis.LengthSquared() > 1e-8f => Hinge(file, joint, far, side, Vector3.Normalize(axis), At),
            _ => Quaternion.Identity,
        };
        return Matrix4x4.CreateTranslation(-anchor) * Matrix4x4.CreateFromQuaternion(turn) * Matrix4x4.CreateTranslation(anchor);
    }

    /// <summary>
    /// A body's share of the pull: its file mass, 1 when the file leaves it to the density (0).
    /// </summary>
    static float Weight(PhysicsBodyActor actor) => actor.Mass > 0 ? actor.Mass : 1;

    /// <summary>
    /// A hinge's rest: turned about <paramref name="axis"/> the way gravity pulls the far side's bodies (at their positions, by <see cref="Weight"/>,
    /// the bodies further out as placed so far) until the pull reverses or the limit is reached. The limits bound actor 0's turn relative to actor 1
    /// (<b>Observed</b>: so read, the Garru Backpack's pole rests at its -25 degree limit, where the original shows it; read the other way it would
    /// drop 35).
    /// </summary>
    static Quaternion Hinge(PhysicsFile file, PhysicsJoint joint, int far, List<int> side, Vector3 axis, Func<int, Vector3> at)
    {
        float Pull(float radians)
        {
            var q = Quaternion.CreateFromAxisAngle(axis, radians);
            return side.Sum(a => Weight(file.Actors[a]) * Vector3.Dot(Vector3.Cross(Vector3.Transform(at(a), q), -Vector3.UnitY), axis));
        }

        float sign = MathF.Sign(Pull(0));
        if (sign == 0) return Quaternion.Identity;

        // The limit in the direction of the pull, as the far side's own turn (actor 1 turning is actor 0 turning back).
        float direction = far == joint.Actor0 ? sign : -sign;
        float limit = !joint.LimitsOn ? 180 : direction > 0 ? joint.High : -joint.Low;
        float step = HingeStepDegrees * MathF.PI / 180;
        float angle = 0;
        while (angle + step <= MathF.Max(0, limit) * MathF.PI / 180 && MathF.Sign(Pull(sign * (angle + step))) == sign) angle += step;
        return Quaternion.CreateFromAxisAngle(axis, sign * angle);
    }
}
