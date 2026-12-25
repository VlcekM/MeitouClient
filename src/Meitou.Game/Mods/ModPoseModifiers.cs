using System.Numerics;
using Meitou.Data.Characters;
using Meitou.Game.Rendering.Frame;
using Meitou.Simulation;

namespace Meitou.Modding;

/// <summary>
/// Read-only context passed to an <see cref="IPoseModifier"/> during <see cref="Game.Rendering.Characters.CharacterRenderer"/> reposing.
/// Strictly display-side: never mutate simulation state from a pose modifier.
/// </summary>
public readonly struct PoseModifierContext
{
    /// <summary>
    /// The character's render key (<see cref="Game.Rendering.Characters.CharacterInstance.Key"/>).
    /// </summary>
    public long CharacterKey { get; init; }

    /// <summary>
    /// The world character drawn; null for a preview or another drawing that is no character of the world. A mod looks up what its own
    /// systems know of the character (what it wears, its state) by this.
    /// </summary>
    public CharacterId? Character { get; init; }

    /// <summary>
    /// The animations posed this frame with their blend weights (null or empty: the binding pose). Scale an adjustment by the weight of the
    /// animations it is for, so that it fades with them. Read during the call only.
    /// </summary>
    public IReadOnlyList<CharacterPose>? Animations { get; init; }

    /// <summary>
    /// Whether the weapon is drawn in hand.
    /// </summary>
    public bool WeaponDrawn { get; init; }

    /// <summary>
    /// Whether a ragdoll's bones are laid over the animation.
    /// </summary>
    public bool IsRagdoll { get; init; }

    /// <summary>
    /// The character's active skeleton rig (including any extended bones).
    /// </summary>
    public SkeletonRig Rig { get; init; }

    /// <summary>
    /// The character's world transform matrix for this frame.
    /// </summary>
    public Matrix4x4 World { get; init; }

    /// <summary>
    /// The character's uniform world scale.
    /// </summary>
    public float Scale { get; init; }

    /// <summary>
    /// Whether the character is currently inside a loaded building interior.
    /// </summary>
    public bool IsInterior { get; init; }

    /// <summary>
    /// Whether this repose is for a portrait-only character (not drawn in the world).
    /// </summary>
    public bool IsPortrait { get; init; }

    /// <summary>
    /// True on the first pose or after a snap back on screen (no smooth motion from the previous pose).
    /// </summary>
    public bool Snap { get; init; }

    /// <summary>
    /// The renderer's continuous motion clock in seconds.
    /// </summary>
    public double MotionSeconds { get; init; }
}

/// <summary>
/// A display-side hook into character reposing (<see cref="ModContext.AddPoseModifier"/>). Modifiers run in ascending <see cref="Priority"/>
/// order (ties preserve mod load order). <see cref="NeedsRepose"/> runs on the host thread; <see cref="ResolveBonePose"/>,
/// <see cref="AdjustPose"/> and <see cref="ModifyPalette"/> may run on worker threads in parallel across characters and must be thread-safe.
/// </summary>
public interface IPoseModifier
{
    /// <summary>
    /// Ordering key: lower priorities run first (default 0; ties preserve registration order).
    /// </summary>
    int Priority => 0;

    /// <summary>
    /// Called on the host thread while selecting which characters repose this frame. Return true to keep <paramref name="characterKey"/> reposing
    /// every frame while this modifier is active (e.g. an active hit reaction or cloth settle).
    /// </summary>
    bool NeedsRepose(long characterKey) => false;

    /// <summary>
    /// <see cref="NeedsRepose(long)"/> with the world character drawn (null: none), for a modifier that knows characters and not draw keys. The
    /// renderer asks this one; by default it asks the other.
    /// </summary>
    bool NeedsRepose(long characterKey, CharacterId? character) => NeedsRepose(characterKey);

    /// <summary>
    /// Called during repose before skinning matrices and attachment transforms are computed. Return <paramref name="current"/> unchanged, or a
    /// replacement <see cref="BonePose"/> (e.g. an active ragdoll pose) so downstream attachments, gear sway, and palette modifiers follow it.
    /// Must be thread-safe.
    /// </summary>
    BonePose? ResolveBonePose(in PoseModifierContext context, BonePose? current) => current;

    /// <summary>
    /// Called during repose with the animated pose, before the IK, the skinning and the attachments, which all follow what is changed here.
    /// Each modifier sees what the ones before it left. Must be thread-safe.
    /// </summary>
    void AdjustPose(in PoseModifierContext context, PosedSkeleton pose) { }

    /// <summary>
    /// Called during repose after animation skinning and gear sway, before the bone palette is uploaded to the GPU. Modifiers may read or update
    /// matrices in <paramref name="palette"/> (e.g. cloth, capes, hair, or bead bones). Must be thread-safe.
    /// </summary>
    void ModifyPalette(in PoseModifierContext context, Span<Matrix4x4> palette) { }
}

/// <summary>
/// Committed display-side pose modifiers (<see cref="ModContext.AddPoseModifier"/>), ordered by <see cref="IPoseModifier.Priority"/> then
/// registration order. Thread-safe for lock-free parallel reads from character repose workers.
/// </summary>
internal sealed class ModPoseModifiers
{
    /// <summary>
    /// The modifiers in the order they run; replaced whole when a mod commits, so the repose workers read it without a lock.
    /// </summary>
    volatile ModHookEntry<IPoseModifier>[] _entries = [];

    /// <summary>
    /// Whether any pose modifiers are registered (fast-path skip when false).
    /// </summary>
    public bool Any => _entries.Length > 0;

    /// <summary>
    /// Commits one mod's pose modifiers into the ordered array.
    /// </summary>
    public void Add(string owner, IReadOnlyList<IPoseModifier> modifiers) =>
        _entries = ModHookEntry<IPoseModifier>.Ordered(_entries, owner, modifiers, m => m.Priority);

    /// <summary>
    /// True if any non-faulted modifier requests a repose for <paramref name="characterKey"/> this frame.
    /// </summary>
    public bool NeedsRepose(long characterKey, CharacterId? character = null)
    {
        foreach (var e in _entries)
        {
            if (e.Faulted) continue;

            try
            {
                if (e.Hook.NeedsRepose(characterKey, character)) return true;
            }
            catch (Exception ex)
            {
                e.Fault(nameof(IPoseModifier.NeedsRepose), ex);
            }
        }

        return false;
    }

    /// <summary>
    /// Chains <see cref="IPoseModifier.ResolveBonePose"/> across all non-faulted modifiers in priority order.
    /// </summary>
    public BonePose? ResolveBonePose(in PoseModifierContext context, BonePose? current)
    {
        var bones = current;
        foreach (var e in _entries)
        {
            if (e.Faulted) continue;

            try
            {
                bones = e.Hook.ResolveBonePose(in context, bones);
            }
            catch (Exception ex)
            {
                e.Fault(nameof(IPoseModifier.ResolveBonePose), ex);
            }
        }

        return bones;
    }

    /// <summary>
    /// Invokes <see cref="IPoseModifier.AdjustPose"/> across all non-faulted modifiers in priority order.
    /// </summary>
    public void AdjustPose(in PoseModifierContext context, PosedSkeleton pose)
    {
        foreach (var e in _entries)
        {
            if (e.Faulted) continue;

            try
            {
                e.Hook.AdjustPose(in context, pose);
            }
            catch (Exception ex)
            {
                e.Fault(nameof(IPoseModifier.AdjustPose), ex);
            }
        }
    }

    /// <summary>
    /// Invokes <see cref="IPoseModifier.ModifyPalette"/> across all non-faulted modifiers in priority order.
    /// </summary>
    public void ModifyPalette(in PoseModifierContext context, Span<Matrix4x4> palette)
    {
        foreach (var e in _entries)
        {
            if (e.Faulted) continue;

            try
            {
                e.Hook.ModifyPalette(in context, palette);
            }
            catch (Exception ex)
            {
                e.Fault(nameof(IPoseModifier.ModifyPalette), ex);
            }
        }
    }
}

