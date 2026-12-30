using System.Numerics;

namespace Meitou.Simulation.Movement.Formations;

/// <summary>
/// Where a squad's followers keep station around its leader in the squad's shape (docs/game/formations.md "Following"), in the engine's formation slot
/// frame: X behind the leader, Y across, the leader at the origin. The shape is laid compactly (bodies <see cref="Gap"/> apart) with the leader
/// at the front's middle, so the squad marches in the shape it forms on a drag.
/// </summary>
public static class FollowSlots
{
    /// <summary>
    /// The gap kept between two bodies on the march.
    /// </summary>
    public const float Gap = 4;

    /// <summary>
    /// The slot of each member of <paramref name="radii"/> (squad order), <paramref name="head"/> being the leader's index, for
    /// <paramref name="shape"/>.
    /// </summary>
    public static Vector2[] Of(FormationShape shape, IReadOnlyList<float> radii, int head) => Of(shape, radii, head, Gap);

    /// <summary>
    /// As <see cref="Of(FormationShape, IReadOnlyList{float}, int)"/>, bodies <paramref name="gap"/> apart.
    /// </summary>
    public static Vector2[] Of(FormationShape shape, IReadOnlyList<float> radii, int head, float gap)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(head);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(head, radii.Count);
        if (radii.Count == 1) return [Vector2.Zero];

        // The frame is (behind, across): the drag runs across, the ranks fall behind (+X).
        float half = Length(shape, radii, gap) / 2;
        var layout = FormationShapes.Arrange(shape, new(0, -half), new(0, half), Standing(radii.Count, head), radii, new(100, 0));
        var origin = layout.Places[head];
        return [.. layout.Places.Select(p => p - origin)];
    }

    /// <summary>
    /// As <see cref="Of(FormationShape, IReadOnlyList{float}, int)"/>, or with <paramref name="ahead"/> the leader walking alone in front: the
    /// shape is laid of the others only, its front's middle one body and <see cref="Gap"/> behind the leader (a circle behind one person).
    /// </summary>
    public static Vector2[] Of(FormationShape shape, IReadOnlyList<float> radii, int head, bool ahead) => Of(shape, radii, head, ahead, Gap);

    /// <summary>
    /// As <see cref="Of(FormationShape, IReadOnlyList{float}, int, bool)"/>, bodies <paramref name="gap"/> apart (the leader ahead too).
    /// </summary>
    public static Vector2[] Of(FormationShape shape, IReadOnlyList<float> radii, int head, bool ahead, float gap)
    {
        if (!ahead || radii.Count < 2) return Of(shape, radii, head, gap);

        int[] rest = [.. Enumerable.Range(0, radii.Count).Where(i => i != head)];
        float[] restRadii = [.. rest.Select(i => radii[i])];
        var laid = Of(shape, restRadii, 0, gap);

        // The shape's front, its foremost body's edge, goes a gap behind the leader's back.
        float front = laid.Select((p, k) => p.X - restRadii[k]).Min();
        var back = new Vector2(radii[head] + gap - front, 0);

        var slots = new Vector2[radii.Count];
        for (int k = 0; k < rest.Length; k++) slots[rest[k]] = laid[k] + back;
        return slots;
    }

    /// <summary>
    /// The slots of members with body <paramref name="radii"/> (squad order) following a character of another squad, of body
    /// <paramref name="headRadius"/>, at the origin: their own <paramref name="shape"/> laid as when they follow their leader (the member at
    /// <paramref name="lead"/> at its front's middle, the first when it is -1), its front <paramref name="gap"/> behind the followed one's back;
    /// with <paramref name="ahead"/> that member alone in front of it, a gap behind the followed one.
    /// </summary>
    public static Vector2[] Behind(FormationShape shape, float headRadius, IReadOnlyList<float> radii, int lead, bool ahead, float gap)
    {
        if (radii.Count == 0) return [];

        var laid = Of(shape, radii, Math.Max(lead, 0), ahead && lead >= 0, gap);
        float front = laid.Select((p, k) => p.X - radii[k]).Min();
        var back = new Vector2(headRadius + gap - front, 0);
        return [.. laid.Select(p => p + back)];
    }

    /// <summary>
    /// The drag's length that lays <paramref name="shape"/> compactly: the bodies of its front side by side, <see cref="Gap"/> apart.
    /// </summary>
    public static float Length(FormationShape shape, IReadOnlyList<float> radii) => Length(shape, radii, Gap);

    /// <summary>
    /// The drag's length that lays <paramref name="shape"/> with its front's bodies <paramref name="gap"/> apart.
    /// </summary>
    public static float Length(FormationShape shape, IReadOnlyList<float> radii, float gap)
    {
        int n = radii.Count;
        float pitch = 2 * radii.Average() + gap;
        return shape switch
        {
            FormationShape.Box => (MathF.Ceiling(MathF.Sqrt(n)) - 1) * pitch,
            FormationShape.Circle => 2 * FormationShapes.RingFor([.. Enumerable.Repeat(2 * radii.Average(), n)], gap),   // chords close the ring
            FormationShape.Wedge => MathF.Sqrt(2) * MathF.Ceiling((n - 1) / 2f) * pitch,
            FormationShape.Column => (Math.Min(n, n <= FormationShapes.TwoFiles ? 2 : 3) - 1) * pitch,
            _ => (n - 1) * pitch,
        };
    }

    /// <summary>
    /// Where the members are taken to stand for the places' assignment: the leader in front at the middle, the rest in a row behind it in squad
    /// order, so the leader takes the front's middle and the others keep their order across.
    /// </summary>
    static Vector2[] Standing(int count, int head)
    {
        var standing = new Vector2[count];
        int k = 0;
        for (int i = 0; i < count; i++)
        {
            if (i == head) continue;
            standing[i] = new Vector2(0, k++ - (count - 2) / 2f);
        }

        standing[head] = new Vector2(-1, 0);
        return standing;
    }
}
