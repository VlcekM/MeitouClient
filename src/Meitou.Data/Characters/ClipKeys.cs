using System.Numerics;

namespace Meitou.Data.Characters;

/// <summary>
/// The tracks of an <see cref="AnimationClip"/> as posing reads them: every bone at every key time of any track, laid out key by key in
/// <see cref="BoneLanes"/>, so a pose finds the time once, reads two rows of neighbouring memory and blends several bones at once
/// (docs/animation.md "Posing cost").
/// </summary>
/// <remarks>
/// A track without a key at one of the times takes what it interpolates to there. Its rotation is left as the linear interpolation gives it, not
/// normalised, so interpolating on between the rows gives what interpolating between the track's own keys does.
/// </remarks>
sealed class ClipKeys
{
    /// <summary>
    /// The key times of all tracks in seconds, ascending.
    /// </summary>
    public readonly float[] Times;

    /// <summary>
    /// The handles of the bones with a track, ascending.
    /// </summary>
    public readonly int[] Bones;

    /// <summary>
    /// The values of a row: a block per <see cref="BoneLanes.Lanes"/> handles of the skeleton.
    /// </summary>
    public readonly int Row;

    /// <summary>
    /// The rotations and translations relative to the binding pose, a row of <see cref="Row"/> values per key time; bones without a track neutral.
    /// </summary>
    public readonly float[] Values;

    /// <summary>
    /// The scales, a row of <see cref="Bones"/> per key time; null when every key's is 1.
    /// </summary>
    public readonly Vector3[]? Scale;

    /// <summary>
    /// The keys of a clip's <paramref name="tracks"/> (by bone handle, null for none).
    /// </summary>
    public ClipKeys(BoneTrack?[] tracks)
    {
        Bones = [.. Enumerable.Range(0, tracks.Length).Where(h => tracks[h] is { Times.Length: > 0 })];
        Times = [.. Bones.SelectMany(h => tracks[h]!.Times).Distinct().Order()];
        Row = BoneLanes.SizeOf(tracks.Length);
        Values = new float[Times.Length * Row];
        BoneLanes.Clear(Values);
        if (Bones.Any(h => tracks[h]!.Scale.Any(s => s != Vector3.One))) Scale = new Vector3[Times.Length * Bones.Length];

        for (int column = 0; column < Bones.Length; column++) Fill(tracks[Bones[column]]!, column);
    }

    /// <summary>
    /// Writes the bone of <paramref name="column"/> in every row from its <paramref name="track"/>.
    /// </summary>
    void Fill(BoneTrack track, int column)
    {
        // Each key's rotation on the side of the one before (q and -q are one rotation): the shorter arc needs no other sign between two rows.
        var turns = (Quaternion[])track.Rotation.Clone();
        for (int key = 1; key < turns.Length; key++)
            if (Quaternion.Dot(turns[key - 1], turns[key]) < 0) turns[key] = -turns[key];

        for (int row = 0; row < Times.Length; row++)
        {
            var (from, to, share) = KeysAt(track.Times, Times[row]);
            var turn = turns[from] + (turns[to] - turns[from]) * share;
            var pose = Values.AsSpan(row * Row, Row);
            BoneLanes.SetRotation(pose, Bones[column], turn);
            BoneLanes.SetPosition(pose, Bones[column], Vector3.Lerp(track.Translation[from], track.Translation[to], share));
            if (Scale is not null) Scale[row * Bones.Length + column] = Vector3.Lerp(track.Scale[from], track.Scale[to], share);
        }
    }

    /// <summary>
    /// The lanes of a row that a layer moves: all bits set for a bone with a track that <paramref name="excluded"/> (by handle, null: none) does not
    /// name, 0 for the rest.
    /// </summary>
    public int[] LanesWithout(bool[]? excluded)
    {
        var lanes = new int[Row / BoneLanes.Stride * BoneLanes.Lanes];
        foreach (int h in Bones)
            if (excluded is null || !excluded[h]) lanes[h] = -1;

        return lanes;
    }

    /// <summary>
    /// The indices of the <paramref name="times"/> (ascending, not empty) around <paramref name="time"/> and the share of the second: clamped to the
    /// first and last (both the same one then).
    /// </summary>
    public static (int From, int To, float Share) KeysAt(float[] times, float time)
    {
        int last = times.Length - 1;
        if (last == 0 || time <= times[0]) return (0, 0, 0);
        if (time >= times[last]) return (last, last, 0);

        int lo = 0, hi = last;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) / 2;
            if (times[mid] <= time) lo = mid;
            else hi = mid;
        }

        return (lo, hi, (time - times[lo]) / Math.Max(times[hi] - times[lo], 1e-6f));
    }
}
