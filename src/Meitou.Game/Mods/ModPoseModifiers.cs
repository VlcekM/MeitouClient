using System.Numerics;
using Meitou.Data.Characters;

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
/// order (ties preserve mod load order). <see cref="NeedsRepose"/> runs on the host thread; <see cref="ResolveBonePose"/> and
/// <see cref="ModifyPalette"/> may run on worker threads in parallel across characters and must be thread-safe.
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
    /// Called during repose before skinning matrices and attachment transforms are computed. Return <paramref name="current"/> unchanged, or a
    /// replacement <see cref="BonePose"/> (e.g. an active ragdoll pose) so downstream attachments, gear sway, and palette modifiers follow it.
    /// Must be thread-safe.
    /// </summary>
    BonePose? ResolveBonePose(in PoseModifierContext context, BonePose? current) => current;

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
    sealed class Entry(string owner, IPoseModifier modifier)
    {
        public string Owner { get; } = owner;
        public IPoseModifier Modifier { get; } = modifier;
        public volatile bool Faulted;
    }

    volatile Entry[] _entries = [];

    /// <summary>
    /// Whether any pose modifiers are registered (fast-path skip when false).
    /// </summary>
    public bool Any => _entries.Length > 0;

    /// <summary>
    /// Commits one mod's pose modifiers into the ordered array.
    /// </summary>
    public void Add(string owner, IReadOnlyList<IPoseModifier> modifiers)
    {
        if (modifiers.Count == 0) return;

        var added = modifiers.Select(m => new Entry(owner, m));
        _entries = [.. _entries.Concat(added).OrderBy(e => e.Modifier.Priority)];
    }

    /// <summary>
    /// True if any non-faulted modifier requests a repose for <paramref name="characterKey"/> this frame.
    /// </summary>
    public bool NeedsRepose(long characterKey)
    {
        var entries = _entries;
        for (int i = 0; i < entries.Length; i++)
        {
            var e = entries[i];
            if (e.Faulted) continue;
            try
            {
                if (e.Modifier.NeedsRepose(characterKey)) return true;
            }
            catch (Exception ex)
            {
                Fault(e, "NeedsRepose", ex);
            }
        }
        return false;
    }

    /// <summary>
    /// Chains <see cref="IPoseModifier.ResolveBonePose"/> across all non-faulted modifiers in priority order.
    /// </summary>
    public BonePose? ResolveBonePose(in PoseModifierContext context, BonePose? current)
    {
        var entries = _entries;
        var bones = current;
        for (int i = 0; i < entries.Length; i++)
        {
            var e = entries[i];
            if (e.Faulted) continue;
            try
            {
                bones = e.Modifier.ResolveBonePose(in context, bones);
            }
            catch (Exception ex)
            {
                Fault(e, "ResolveBonePose", ex);
            }
        }
        return bones;
    }

    /// <summary>
    /// Invokes <see cref="IPoseModifier.ModifyPalette"/> across all non-faulted modifiers in priority order.
    /// </summary>
    public void ModifyPalette(in PoseModifierContext context, Span<Matrix4x4> palette)
    {
        var entries = _entries;
        for (int i = 0; i < entries.Length; i++)
        {
            var e = entries[i];
            if (e.Faulted) continue;
            try
            {
                e.Modifier.ModifyPalette(in context, palette);
            }
            catch (Exception ex)
            {
                Fault(e, "ModifyPalette", ex);
            }
        }
    }

    static void Fault(Entry entry, string stage, Exception ex)
    {
        entry.Faulted = true;
        Console.Error.WriteLine($"mods      {entry.Owner}: pose modifier {stage} faulted and was disabled: {ex.Message}");
    }
}
