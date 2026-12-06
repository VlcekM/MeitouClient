using System.Numerics;
using BepuPhysics;
using BepuPhysics.Collidables;
using BepuPhysics.Constraints;
using BepuUtilities;
using Meitou.Simulation.Ragdolls;

namespace Meitou.Tests.Physics;

/// <summary>
/// Non-finite values kept out of the ragdoll physics: Bepu does not check its inputs, and one NaN body corrupts its memory so that a later step
/// crashes in the island sleeper or the tree refit.
/// </summary>
public class RagdollFiniteTests
{
    sealed class Flat(float height) : IRagdollEnvironment
    {
        public float GroundHeight(float x, float z, float nearY) => height;
        public bool Buildings(Vector3 min, Vector3 max, List<Vector3> triangles) => true;
    }

    /// <summary>
    /// A shape of zero size (a sphere or capsule of radius 0, a box thin along two axes) has no finite inertia, and a body given it turns to NaN in its first step,
    /// which the per-body check reports. Catches a mod's ragdoll file with a zero-size shape going unnoticed.
    /// </summary>
    [Fact]
    public void A_zero_size_shape_has_no_finite_inertia_and_its_body_is_caught_after_one_step()
    {
        Assert.False(RagdollSystem.Finite(new Sphere(0).ComputeInertia(1)));
        Assert.False(RagdollSystem.Finite(new Capsule(0, 0).ComputeInertia(1)));
        Assert.False(RagdollSystem.Finite(new Box(0, 0, 1).ComputeInertia(1)));
        Assert.True(RagdollSystem.Finite(new Capsule(0.5f, 2).ComputeInertia(1)));

        using var physics = new RagdollPhysics();
        var sound = new Capsule(0.5f, 2);
        var a = Body(physics, new Vector3(0, 110, 0), sound.ComputeInertia(1), physics.Simulation.Shapes.Add(sound));
        var b = Body(physics, new Vector3(2, 110, 0), new Sphere(0).ComputeInertia(1), physics.Simulation.Shapes.Add(new Sphere(0.5f)));
        physics.Simulation.Solver.Add(a, b, new BallSocket { LocalOffsetA = new(1, 0, 0), LocalOffsetB = new(-1, 0, 0), SpringSettings = new(30, 1) });
        physics.Step(1f / 30);

        Assert.False(RagdollSystem.Finite(physics.Simulation.Bodies.GetBodyReference(b)));
    }

    /// <summary>
    /// Jointed chains settle and sleep on the ground, threaded and not; one body's velocity turned to NaN is found by the check and its chain removed
    /// before the next step, and the scene steps on, sleeping and waking, with every other body finite. Catches the drop leaving the scene broken.
    /// </summary>
    [Fact]
    public void A_chain_with_a_nan_body_removed_between_steps_leaves_the_scene_stepping()
    {
        using var physics = new RagdollPhysics();
        using var threads = new ThreadDispatcher(2);
        var ground = new Flat(100);
        var shape = new Capsule(0.4f, 1.5f);
        var index = physics.Simulation.Shapes.Add(shape);
        var chains = Enumerable.Range(0, 6).Select(c => Chain(physics, new Vector3(3 * c, 104, 0), shape.ComputeInertia(1), index)).ToList();

        for (int tick = 0; tick < 120; tick++) Step(physics, ground, threads, tick);
        var poisoned = chains[2];
        physics.Simulation.Bodies.GetBodyReference(poisoned.Bodies[3]).Velocity.Linear = new Vector3(float.NaN, 0, 0);

        Assert.False(poisoned.Bodies.All(h => RagdollSystem.Finite(physics.Simulation.Bodies.GetBodyReference(h))));

        foreach (var joint in poisoned.Joints) physics.Simulation.Solver.Remove(joint);
        foreach (var body in poisoned.Bodies) physics.Simulation.Bodies.Remove(body);
        chains.Remove(poisoned);
        physics.Simulation.Bodies.GetBodyReference(chains[0].Bodies[1]).Velocity.Linear = new Vector3(0, 40, 0);   // wakes one chain again
        for (int tick = 120; tick < 300; tick++) Step(physics, ground, threads, tick);

        Assert.All(chains.SelectMany(c => c.Bodies), h => Assert.True(RagdollSystem.Finite(physics.Simulation.Bodies.GetBodyReference(h))));
    }

    /// <summary>
    /// One step over covered ground, every other one on the dispatcher.
    /// </summary>
    static void Step(RagdollPhysics physics, Flat ground, ThreadDispatcher threads, int tick)
    {
        physics.Tiles.Cover(new Vector3(8, 100, 0), 20, ground, tick);
        physics.Step(1f / 30, tick % 2 == 0 ? threads : null);
    }

    /// <summary>
    /// A kinematic anchor and five bodies in a row after it, each joined to the one before by a ball socket.
    /// </summary>
    static (List<BodyHandle> Bodies, List<ConstraintHandle> Joints) Chain(RagdollPhysics physics, Vector3 at, BodyInertia inertia, TypedIndex shape)
    {
        var anchorDescription = BodyDescription.CreateKinematic(new RigidPose(at), default(CollidableDescription), new BodyActivityDescription(0.01f));
        var bodies = new List<BodyHandle> { physics.AddBody(anchorDescription, new BodyTag()) };
        var joints = new List<ConstraintHandle>();
        var spring = new SpringSettings(30, 1);
        for (int b = 0; b < 5; b++)
        {
            bodies.Add(Body(physics, at + new Vector3(0, 0, 2 * b), inertia, shape));
            var joint = b == 0
                ? new BallSocket { SpringSettings = spring }
                : new BallSocket { LocalOffsetA = new(0, 0, 1), LocalOffsetB = new(0, 0, -1), SpringSettings = spring };
            joints.Add(physics.Simulation.Solver.Add(bodies[^2], bodies[^1], joint));
        }

        return (bodies, joints);
    }

    /// <summary>
    /// A dynamic body of <paramref name="inertia"/> at <paramref name="at"/>, able to sleep.
    /// </summary>
    static BodyHandle Body(RagdollPhysics physics, Vector3 at, BodyInertia inertia, TypedIndex shape)
    {
        var description = BodyDescription.CreateDynamic(new RigidPose(at), inertia, RagdollPhysics.Collidable(shape), new BodyActivityDescription(0.01f));
        return physics.AddBody(description, new BodyTag());
    }
}
