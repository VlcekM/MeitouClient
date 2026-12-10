using System.Numerics;
using Meitou.Simulation.Carrying;

namespace Meitou.Simulation.Ragdolls;

/// <summary>
/// What a replica's own ragdoll system knows of a character it does not simulate (docs/replication.md "Ragdolls on a replica"; <b>Engine</b>): the
/// server's answers to the questions <see cref="RagdollSystem"/> asks of a character's own state. Set on the shadow characters of
/// <see cref="Replication.ReplicaRagdolls"/> (<see cref="CharacterCold.Remote"/>); a character of a world that simulates has none, and every
/// answer is then the world's.
/// </summary>
public sealed class RagdollRemote
{
    /// <summary>
    /// The parts the server says the character wants ragdolled (<see cref="RagdollView.Parts"/>, after the replica's own limb cull).
    /// </summary>
    public RagdollPart Parts { get; set; }

    /// <summary>
    /// Where the replica draws the character's model: the server's position (a whole body's root) or its carrier's. The ragdoll's bones are
    /// published in the model space of the placement there, and a whole body is tethered to it (<see cref="RagdollSystem.TetherSlack"/>).
    /// </summary>
    public Vector3 Position { get; set; }

    /// <summary>
    /// The facing the model is drawn at.
    /// </summary>
    public float Yaw { get; set; }

    /// <summary>
    /// The animation layers the server's animation system holds on the character (<see cref="CharacterSnapshot.Animations"/>), the pose its pinned
    /// bodies follow and a new ragdoll starts from.
    /// </summary>
    public IReadOnlyList<AnimationLayer> Layers { get; set; } = [];

    /// <summary>
    /// Where a carried body hangs (<see cref="CharacterSnapshot.Carry"/>).
    /// </summary>
    public CarryAttach? Carry { get; set; }

    /// <summary>
    /// The ragdoll's size: an animal's age-lerped size, 1 for a person (<see cref="RagdollSystem"/>'s rule).
    /// </summary>
    public float Scale { get; set; } = 1;

    /// <summary>
    /// Whether the race swims (<see cref="Data.Gameplay.Bodies.RaceData.Swims"/>): its ragdoll floats at the water level.
    /// </summary>
    public bool Swims { get; set; }

    /// <summary>
    /// Whether the character is dead (its joints take the weak pull of a dead body instead of the unconscious one's).
    /// </summary>
    public bool Dead { get; set; }

    /// <summary>
    /// Whether a new whole body starts with its root at <see cref="Position"/> instead of falling from where the animation stands (a character the
    /// replica first sees already down).
    /// </summary>
    public bool StartAtRoot { get; set; }
}
