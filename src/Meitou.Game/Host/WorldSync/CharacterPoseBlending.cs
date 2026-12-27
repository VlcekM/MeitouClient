using System.Numerics;
using Meitou.Data.Characters;
using Meitou.Data.Gameplay;
using Meitou.Game.Rendering.Frame;
using Meitou.Simulation;
using Meitou.Simulation.Carriers;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Session;

namespace Meitou.Game.Host.WorldSync;

/// <summary>
/// Stateless between-tick interpolation for character animation layers, carried-body attaches, bed leans and ragdoll bone poses
/// (docs/animation.md, docs/game/carry-loot.md, docs/game/ragdolls.md).
/// </summary>
static class CharacterPoseBlending
{
    /// <summary>
    /// A layer's clip time between two snapshots <paramref name="elapsed"/> game seconds apart: for looping clips, by the way round the clip whose
    /// advance is nearest to what it plays in that time (<see cref="Advance"/>), so wrapping forwards or backwards keeps moving through its end;
    /// for non-looping one-shots, linearly without wrapping across <see cref="AnimationLayer.Length"/>. Between two ticks that is the shorter way
    /// round; a replica's frames at a fast game speed are a third of a game second and more apart (docs/replication.md "Transport and fan-out"),
    /// where the shorter way round played a clip shorter than twice that backwards. A clip whose time did not move stands.
    /// </summary>
    internal static float LayerTime(in AnimationLayer old, in AnimationLayer layer, float alpha, float elapsed, AnimationLibrary? library)
    {
        float delta = layer.Time - old.Time, length = layer.Length;
        if (layer.Loops && length > 0 && delta != 0) delta -= length * MathF.Round((delta - Advance(layer, elapsed, library)) / length);
        else if (length <= 0 && delta < 0) return layer.Time;

        return old.Time + delta * alpha;
    }

    /// <summary>
    /// The clip seconds <paramref name="layer"/> plays in <paramref name="elapsed"/> game seconds, about: at its record's <c>play speed</c>, or a
    /// second a second for a movement clip (its rate follows the walk) and one without a record or a speed. A held pose is a clip of two keys played
    /// very slowly (<c>sitting chair</c>, 0.033 s at 0.01): taken as a second a second it was drawn once round between every two ticks.
    /// </summary>
    static float Advance(in AnimationLayer layer, float elapsed, AnimationLibrary? library)
    {
        if (library is null || (uint)layer.Definition >= (uint)library.Definitions.Count) return elapsed;

        var d = library.Definitions[layer.Definition];
        return d.PlaySpeed > 0 && d.MoveSpeed == 0 && !d.IsStrafe && !d.Synchs ? elapsed * d.PlaySpeed : elapsed;
    }

    /// <summary>
    /// <paramref name="layer"/>'s clip time interpolated from its matching layer in <paramref name="before"/> by <paramref name="alpha"/> across
    /// <paramref name="elapsed"/> game seconds, so audio and ground-splash clip cursors advance smoothly at display frame rate instead of stepping on
    /// snapshots.
    /// </summary>
    internal static float InterpolatedLayerTime(CharacterSnapshot? before, in AnimationLayer layer, float alpha, float elapsed,
        AnimationLibrary? library) =>
        before is not null && MatchedBefore(before, layer, 0, out int k)
            ? LayerTime(before.Animations[k], layer, alpha, elapsed, library)
            : layer.Time;

    /// <summary>
    /// How many layers <see cref="BlendLayers"/> draws between two ticks: the current ones and those of the last tick that are gone from this one.
    /// </summary>
    internal static int DrawnLayerCount(CharacterSnapshot? before, CharacterSnapshot c)
    {
        int count = c.Animations.Count;
        if (before is null || before.Animations.Count == 0) return count;

        ulong used = 0;
        for (int i = 0; i < count; i++) used |= MatchedBefore(before, c.Animations[i], used, out int k) ? 1UL << k : 0;
        for (int k = 0; k < Math.Min(before.Animations.Count, 64); k++)
        {
            if ((used >> k & 1) == 0 && before.Animations[k].Weight > 0) count++;
        }

        return count;
    }

    /// <summary>
    /// The layers to draw between the last tick (<paramref name="before"/>) and this one (<paramref name="c"/>) at <paramref name="alpha"/>, into
    /// <paramref name="into"/> (<see cref="DrawnLayerCount"/> long). The simulation keeps each body half's weights at a total of 1, which the renderer
    /// relies on (it adds the layers up with no normalising, the rest of the weight being the binding pose), so the whole weight vector is interpolated:
    /// a layer that is new this tick fades in from 0 and one that is gone from this tick fades out to 0 (at its last tick's clip time), instead of the
    /// layer appearing for the whole span or vanishing at its start, which dropped the total for a frame and pulled the pose towards the binding one (a
    /// pop at each change of gait or action, plain in slow motion). A layer's clip time moves the way round its clip that the
    /// <paramref name="elapsed"/> game seconds between the two snapshots say (<see cref="LayerTime"/>).
    /// </summary>
    internal static void BlendLayers(CharacterSnapshot? before, CharacterSnapshot c, float alpha, CharacterPose[] into, float elapsed,
        AnimationLibrary? library)
    {
        int count = c.Animations.Count;
        if (before is null || before.Animations.Count == 0)
        {
            for (int i = 0; i < count; i++) into[i] = Pose(c.Animations[i], c.Animations[i].Time, c.Animations[i].Weight);

            return;
        }

        int paired = Math.Min(before.Animations.Count, 64);
        Span<int> anchors = stackalloc int[paired];
        Span<int> current = stackalloc int[count];
        ulong used = PairLayers(before, c, current, anchors);

        int put = 0;
        PutGone(before, used, anchors, -1, alpha, into, ref put);
        for (int i = 0; i < count; i++)
        {
            var layer = c.Animations[i];
            if (current[i] >= 0)
            {
                var old = before.Animations[current[i]];
                float time = LayerTime(old, layer, alpha, elapsed, library);
                into[put++] = Pose(layer, time, old.Weight + (layer.Weight - old.Weight) * alpha);
            }
            else
            {
                into[put++] = Pose(layer, layer.Time, layer.Weight * alpha);
            }

            PutGone(before, used, anchors, i, alpha, into, ref put);
        }
    }

    /// <summary>
    /// The facing a character is drawn at: its drawn body's, which follows the facing at a limited rate (<see cref="CharacterSnapshot.DrawYaw"/>).
    /// </summary>
    internal static float DrawnYaw(CharacterSnapshot c) => float.IsNaN(c.DrawYaw) ? c.Yaw : c.DrawYaw;

    /// <summary>
    /// A carried body's attach between two ticks (the carrier's pose moves on between them): offset and turn interpolated, so the body does not step
    /// at the tick rate.
    /// </summary>
    internal static CarryAttach MixCarry(CarryAttach? before, CarryAttach now, float alpha) =>
        before is { } b
            ? new(Vector3.Lerp(b.Offset, now.Offset, alpha), Quaternion.Slerp(b.Rotation, now.Rotation, alpha)) { OnBone = MixOnBone(b, now, alpha) }
            : now;

    /// <summary>
    /// A carried body has its carrier's position; it is drawn at <see cref="CharacterSnapshot.Carry"/> from it, where its ragdoll is posed too.
    /// </summary>
    internal static Vector3 CarriedOffset(CharacterSnapshot c, float yaw) => c.Carry is { } carry
        ? carry.World(Vector3.Zero, yaw).Position : Vector3.Zero;

    /// <summary>
    /// The whole rotation of a sleeper whose bed leans (<see cref="CharacterSnapshot.Lean"/>): its drawn yaw, then the bed's lean. Null: it is
    /// turned by the yaw only.
    /// </summary>
    internal static Quaternion? Leaning(CharacterSnapshot c, float yaw) =>
        c.Lean is { } lean ? lean * Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw) : null;

    /// <summary>
    /// Interpolates a character's display-only <see cref="CharacterSnapshot.DrawnPose"/> between ticks when present on both snapshots; snaps to
    /// <paramref name="now"/> when entering the pose.
    /// </summary>
    internal static (Vector3 Position, Quaternion Rotation) MixDrawnPose(ModClipPose? before, in ModClipPose now, float alpha) =>
        before is { } b
            ? (Interp.Lerp(b.Position, now.Position, alpha), Quaternion.Slerp(b.Rotation, now.Rotation, alpha))
            : (now.Position, now.Rotation);

    /// <summary>
    /// Whether the character's place changed meaning between the two ticks: a whole ragdoll moves it to its root body the tick it starts and back
    /// onto the ground the tick it gets up (docs/game/ragdolls.md "Per frame"), and a <see cref="CharacterSnapshot.DrawnPose"/> moves its drawn root
    /// when starting or ending. Such a tick is drawn where it ends, not interpolated between the two spaces.
    /// </summary>
    internal static bool Reanchored(CharacterSnapshot before, CharacterSnapshot now) =>
        (before.Ragdoll is null) != (now.Ragdoll is null) || before.Ragdoll is { Weight: >= 1 } && now.Ragdoll is { Weight: < 1 }
        || (before.DrawnPose is null) != (now.DrawnPose is null);

    /// <summary>
    /// A ragdoll's bones between the last two ticks: rotations by nlerp, root positions and the get-up weight linearly; a bone only in the newer one
    /// as it is. Written into <paramref name="kept"/> or <paramref name="spare"/>, the other than last time (made when missing or of another size). A
    /// frozen ragdoll's (the same bones in both) as it is.
    /// </summary>
    internal static BonePose? BlendRagdoll(BonePose? from, BonePose? to, float alpha, ref BonePose? kept, ref BonePose? spare)
    {
        if (to is null || from is null || ReferenceEquals(from, to) || from.Set.Length != to.Set.Length) return to;
        (kept, spare) = (spare, kept);
        if (kept is null || kept.Set.Length != to.Set.Length) kept = new BonePose(to.Set.Length);
        var pose = kept;
        pose.Weight = from.Weight + (to.Weight - from.Weight) * alpha;
        for (int h = 0; h < to.Set.Length; h++)
        {
            pose.Set[h] = to.Set[h];
            if (!to.Set[h])
            {
                (pose.Rotation[h], pose.Position[h]) = (default, default);
                continue;
            }
            if (!from.Set[h])
            {
                (pose.Rotation[h], pose.Position[h]) = (to.Rotation[h], to.Position[h]);
                continue;
            }
            var b = to.Rotation[h];
            if (Quaternion.Dot(from.Rotation[h], b) < 0) b = -b;
            pose.Rotation[h] = Quaternion.Normalize(Quaternion.Lerp(from.Rotation[h], b, alpha));
            pose.Position[h] = Interp.Lerp(from.Position[h], to.Position[h], alpha);
        }
        return pose;
    }

    /// <summary>
    /// <paramref name="slots"/>[<paramref name="slot"/>], the array grown to hold it.
    /// </summary>
    internal static ref T? Slot<T>(ref T?[] slots, int slot) where T : class
    {
        Grow(ref slots, slot + 1);
        return ref slots[slot];
    }

    /// <summary>
    /// Grows <paramref name="slots"/> to hold <paramref name="count"/> entries, to twice its length at least.
    /// </summary>
    internal static void Grow<T>(ref T[] slots, int count)
    {
        if (count > slots.Length) Array.Resize(ref slots, Math.Max(count, slots.Length * 2));
    }

    /// <summary>
    /// <paramref name="layer"/> drawn at <paramref name="time"/> and <paramref name="weight"/>: its clip by name and record, looping as it does.
    /// </summary>
    static CharacterPose Pose(in AnimationLayer layer, float time, float weight) =>
        new(layer.Name, time, weight) { RecordId = layer.RecordId, Loops = layer.Loops };

    /// <summary>
    /// Finds the first of the last tick's layers (of its first 64) matching <paramref name="layer"/> and not yet in <paramref name="used"/>; a
    /// non-looping one-shot that restarted near 0 (time went back while its weight did not fall) is left unpaired so the old pose cross-fades into
    /// the fresh start instead of rewinding.
    /// </summary>
    static bool MatchedBefore(CharacterSnapshot before, in AnimationLayer layer, ulong used, out int index)
    {
        for (index = 0; index < before.Animations.Count && index < 64; index++)
        {
            if ((used >> index & 1) != 0) continue;
            var old = before.Animations[index];
            if (old.Name != layer.Name || old.RecordId != layer.RecordId) continue;
            if (!layer.Loops && layer.Time < old.Time && layer.Weight >= old.Weight) continue;

            return true;
        }

        return false;
    }

    /// <summary>
    /// Pairs each current layer with the last tick's layer of its name (<paramref name="current"/>: its index there, or -1) and gives each of the last
    /// tick's layers its anchor (<paramref name="anchors"/>: the current layer it follows, -1 before the first); returns the paired last-tick layers as
    /// bits.
    /// </summary>
    static ulong PairLayers(CharacterSnapshot before, CharacterSnapshot c, Span<int> current, Span<int> anchors)
    {
        ulong used = 0;
        int last = -1;
        anchors.Fill(-1);
        for (int i = 0; i < current.Length; i++)
        {
            current[i] = MatchedBefore(before, c.Animations[i], used, out int k) ? k : -1;
            if (current[i] >= 0) used |= 1UL << k;
        }

        // The gone layers keep their place in the order (the renderer adds rotations in order): after the current layer paired with the last tick's
        // layer before them.
        for (int k = 0; k < anchors.Length; k++)
        {
            anchors[k] = last;
            if ((used >> k & 1) != 0) last = current.IndexOf(k);
        }

        return used;
    }

    /// <summary>
    /// The last tick's layers that are gone from this tick and whose place is after the current layer <paramref name="anchor"/> (-1: before the
    /// first), fading out.
    /// </summary>
    static void PutGone(CharacterSnapshot before, ulong used, ReadOnlySpan<int> anchors, int anchor, float alpha, CharacterPose[] into, ref int put)
    {
        for (int k = 0; k < anchors.Length && put < into.Length; k++)
        {
            var old = before.Animations[k];
            if ((used >> k & 1) != 0 || anchors[k] != anchor || old.Weight <= 0) continue;

            into[put++] = Pose(old, old.Time, old.Weight * (1 - alpha));
        }
    }

    /// <summary>
    /// The same for the attach in the bone's frame; the newer one where the older has none.
    /// </summary>
    static CarryOnBone? MixOnBone(CarryAttach before, CarryAttach now, float alpha) =>
        before.OnBone is { } b && now.OnBone is { } n
            ? new(Vector3.Lerp(b.Offset, n.Offset, alpha), Quaternion.Slerp(b.Rotation, n.Rotation, alpha))
            : now.OnBone;
}
