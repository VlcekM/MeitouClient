using System.Numerics;

namespace Meitou.Simulation.Ragdolls;

/// <summary>
/// What a replica needs to run a character's ragdoll itself (docs/replication.md "Ragdolls on a replica"; <b>Engine</b>, not in the original): the parts
/// the character wants as a ragdoll now and the last knockdown, once per knockdown. A dedicated server simulates only a whole body's root
/// (<see cref="RootProxies"/>), so the articulated ragdolls of its replicas start from this.
/// </summary>
/// <param name="Parts">The parts the character wants ragdolled now (<see cref="RagdollSystem"/>'s rule, before the camera's limb cull and the look's
/// ragdoll file); none when it stands.</param>
/// <param name="KnockSerial">The number of knockdowns the character has had since the world was made (0: none); a replica starts the fall of a
/// whole body it already knew once this goes up.</param>
/// <param name="Velocity">The speed (world units/s) the last knockdown gave the ragdoll: the character's own motion plus the push
/// (<see cref="RagdollBlow.Velocity"/>).</param>
/// <param name="Push">The push of the blow alone (<see cref="RagdollBlow.Push"/>).</param>
/// <param name="Bone">The struck part's bone, which takes more of the push (<see cref="RagdollBlow.Bone"/>); null: none.</param>
public sealed record RagdollView(RagdollPart Parts, int KnockSerial, Vector3 Velocity, Vector3 Push, string? Bone)
{
    /// <summary>
    /// The view of a character that wants no ragdoll and was never knocked down.
    /// </summary>
    public static RagdollView None { get; } = new(RagdollPart.None, 0, Vector3.Zero, Vector3.Zero, null);

    /// <summary>
    /// <paramref name="view"/> (null: none) wanting <paramref name="parts"/> now: the same object when it already does, null for a character that
    /// wants none and was never knocked down.
    /// </summary>
    public static RagdollView? Wanting(RagdollView? view, RagdollPart parts)
    {
        if (view is null) return parts == RagdollPart.None ? null : None with { Parts = parts };

        return view.Parts == parts ? view : view with { Parts = parts };
    }

    /// <summary>
    /// <paramref name="view"/> (null: none) after a knockdown by <paramref name="blow"/>.
    /// </summary>
    public static RagdollView Knocked(RagdollView? view, RagdollBlow blow)
    {
        view ??= None;
        return view with { KnockSerial = view.KnockSerial + 1, Velocity = blow.Velocity, Push = blow.Push, Bone = blow.Bone };
    }
}
