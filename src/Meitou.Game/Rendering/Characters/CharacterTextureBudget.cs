using Meitou.Game.Rendering.Frame;

namespace Meitou.Game.Rendering.Characters;

/// <summary>
/// The character textures' memory governor (an engine choice, not the game's): twice a second, over 90% of the cache's mark the textures used farther
/// than <see cref="Pivot"/> are treated as farther still (a level coarser per doubling past it), the pivot coming in from the farthest user until the
/// cache is under half the mark, but never nearer than the nearest: every part of the character closest to the camera keeps the levels it needs, and
/// resolution is taken from the farthest first (issue #1698: a factor on every need took as many levels from the nearest characters, the only ones
/// above the 512 floor).
/// </summary>
/// <param name="clock">The milliseconds clock <see cref="Due"/> and <see cref="Commit"/> read (<see cref="FrameTick.Now"/> in the game).</param>
internal sealed class CharacterTextureBudget(Func<long>? clock = null)
{
    /// <summary>
    /// The time between rebalances, in milliseconds (twice a second).
    /// </summary>
    public const long IntervalMs = 500;

    /// <summary>
    /// The largest factor on a need past the pivot (nine levels).
    /// </summary>
    const float MaxFactor = 512;

    /// <summary>
    /// The milliseconds clock; one clock for <see cref="Due"/> and <see cref="Commit"/>, so a commit only comes on a frame that offered.
    /// </summary>
    readonly Func<long> _clock = clock ?? (static () => FrameTick.Now);

    /// <summary>
    /// <see cref="_clock"/> at the last commit (0 before the first).
    /// </summary>
    long _lastCommit;

    /// <summary>
    /// The smallest and largest distances of the users noted (<see cref="Note"/>) since the last commit (infinity and 0: none).
    /// </summary>
    float _nearest = float.PositiveInfinity, _farthest;

    /// <summary>
    /// Held while <see cref="_nearest"/> and <see cref="_farthest"/> change: the users are offered on the render jobs.
    /// </summary>
    readonly Lock _noting = new();

    /// <summary>
    /// The distance from the eye (world units) past which textures are coarsened: infinity while the cache is within its mark.
    /// </summary>
    public float Pivot { get; private set; } = float.PositiveInfinity;

    /// <summary>
    /// Whether this frame's users offer their needs (and mark their textures used) and then <see cref="Commit"/> them: once per
    /// <see cref="IntervalMs"/>.
    /// </summary>
    public bool Due => _clock() - _lastCommit >= IntervalMs;

    /// <summary>
    /// The need a part used at <paramref name="distance"/> offers its textures, its world length of a texture-coordinate unit being
    /// <paramref name="uvScale"/>: distance over that, past <see cref="Pivot"/> times the distance's ratio to the pivot (at most
    /// <see cref="MaxFactor"/>). Any thread between commits.
    /// </summary>
    public float Need(float distance, float uvScale)
    {
        float need = distance / uvScale;
        return distance <= Pivot ? need : need * Math.Min(distance / Pivot, MaxFactor);
    }

    /// <summary>
    /// Notes users from <paramref name="nearest"/> to <paramref name="farthest"/> away for the next <see cref="Commit"/> (none: infinity and 0). Any
    /// thread.
    /// </summary>
    public void Note(float nearest, float farthest)
    {
        lock (_noting)
        {
            _nearest = Math.Min(_nearest, nearest);
            _farthest = Math.Max(_farthest, farthest);
        }
    }

    /// <summary>
    /// Called on a <see cref="Due"/> frame after its users offered: moves <see cref="Pivot"/>, tells the cache how eagerly to coarsen, commits the
    /// frame's needs and rebalances. A commit on a frame that did not offer would leave the drawn textures unmarked for another interval: with a
    /// second clock the two disagreed whenever the interval ended inside the frame, and under memory pressure (2 s idle limit) runs of such frames
    /// unloaded what was drawn (issue #1439: 10555 unloads of 381 textures).
    /// </summary>
    public void Commit(WorldTextureCache cache)
    {
        _lastCommit = _clock();

        double mark = cache.MarkMb * 1048576, resident = cache.ResidentBytes;
        Pivot = NextPivot(Pivot, _nearest, _farthest, resident, mark);
        _nearest = float.PositiveInfinity;
        _farthest = 0;

        bool coarsening = float.IsFinite(Pivot);
        cache.CoarsenAfterSeconds = coarsening ? 0.5 : 10;
        cache.MaxCoarsens = coarsening ? 24 : 2;
        cache.CommitNeeds();
        cache.Rebalance();
    }

    /// <summary>
    /// The pivot after <paramref name="pivot"/> with the pass's users from <paramref name="nearest"/> to <paramref name="farthest"/> and
    /// <paramref name="resident"/> bytes held against a <paramref name="mark"/>: over 90% of the mark in by 1.6 (from the farthest user when there
    /// was none), never nearer than the nearest; under half out by 1.2, and none once past the farthest (or with no users); else unchanged.
    /// </summary>
    internal static float NextPivot(float pivot, float nearest, float farthest, double resident, double mark)
    {
        if (farthest <= 0) return resident < mark * 0.5 ? float.PositiveInfinity : pivot;

        if (resident > mark * 0.9)
        {
            float from = float.IsFinite(pivot) ? pivot : farthest;
            return Math.Max(from / 1.6f, nearest);
        }
        if (resident >= mark * 0.5 || !float.IsFinite(pivot)) return pivot;

        float outer = pivot * 1.2f;
        return outer >= farthest ? float.PositiveInfinity : outer;
    }
}
