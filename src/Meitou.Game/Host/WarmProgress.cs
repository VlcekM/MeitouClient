using Meitou.Game.Rendering.Gpu.Shaders;

namespace Meitou.Game.Host;

/// <summary>
/// The loading bar while the view warms up (docs/engine.md "Loading"): its share of the bar follows what the warm-up still waits for, each part's
/// queue against the most it held since the warm-up began, then the run of smooth frames once all is in; its label names the part furthest
/// behind, or the shaders while the frames make them (<see cref="ShaderWork"/>). Before, the bar eased by time to 95 % of the view's share in a
/// second and stood there while the content streamed in for up to a minute.
/// </summary>
sealed class WarmProgress
{
    /// <summary>
    /// The parts the warm-up waits for, in the order their queues are given (<see cref="Frame"/>), with their labels and their weights in the bar.
    /// </summary>
    static readonly (string Label, double Weight)[] Parts = [("terrain", 1), ("buildings", 2), ("foliage", 2), ("characters", 1), ("people", 1)];

    /// <summary>
    /// The share of the view's step the content takes; the smooth run the rest.
    /// </summary>
    const double ContentShare = 0.9;

    /// <summary>
    /// Seconds the shaders' label stays after the last frame that made one: a new place's shaders come in bursts a few frames apart.
    /// </summary>
    const double ShaderHold = 0.75;

    /// <summary>
    /// The most each part held pending since the warm-up began.
    /// </summary>
    readonly int[] _peak = new int[Parts.Length];

    /// <summary>
    /// <see cref="ShaderWork.Total"/> at the last frame.
    /// </summary>
    long _shaderWork;

    /// <summary>
    /// Seconds since a frame last made shaders.
    /// </summary>
    double _sinceShaders = double.PositiveInfinity;

    /// <summary>
    /// Starts again for a new warm-up; returns the label to show before its first frame: the shaders when this build has not warmed up to its end
    /// before (<see cref="ShaderWork.Primed"/>: the first frames compile them, a still picture for tens of seconds), else none.
    /// </summary>
    public string? Begin()
    {
        Array.Clear(_peak);
        _shaderWork = ShaderWork.Total;
        bool cold = !ShaderWork.Primed;
        _sinceShaders = cold ? 0 : double.PositiveInfinity;

        return cold ? "shaders" : null;
    }

    /// <summary>
    /// After a covered frame of <paramref name="seconds"/>: the share of the view's step done and its label, from each part's queue
    /// (<paramref name="pending"/>, in <see cref="Parts"/>' order; 0 ready), whether all content is ready (<paramref name="ready"/>), and the
    /// smooth run's share (<paramref name="smooth"/>, 0..1; 0 before the content is in).
    /// </summary>
    public (double Done, string Label) Frame(double seconds, ReadOnlySpan<int> pending, bool ready, double smooth)
    {
        NoteShaders(seconds);
        int behind = -1;
        double content = ready ? 1 : Content(pending, out behind);
        double done = ContentShare * content + (1 - ContentShare) * Math.Clamp(smooth, 0, 1);
        string label = _sinceShaders < ShaderHold ? "shaders" : behind >= 0 ? Parts[behind].Label : "the view";

        return (done, label);
    }

    /// <summary>
    /// Notes whether the frame made shaders.
    /// </summary>
    void NoteShaders(double seconds)
    {
        long total = ShaderWork.Total;
        _sinceShaders = total != _shaderWork ? 0 : _sinceShaders + seconds;
        _shaderWork = total;
    }

    /// <summary>
    /// The content's share in, by the weights of the parts that have queued work so far (a part at most 99 % until its queue is empty; parts that
    /// have not queued anything yet do not pull the bar forward before their streams start); <paramref name="behind"/> the part with the most weight
    /// left (-1: none queued).
    /// </summary>
    double Content(ReadOnlySpan<int> pending, out int behind)
    {
        double sum = 0, weights = 0, most = 0;
        behind = -1;
        for (int i = 0; i < Parts.Length; i++)
        {
            int left = i < pending.Length ? Math.Max(pending[i], 0) : 0;
            _peak[i] = Math.Max(_peak[i], left);
            if (_peak[i] == 0) continue;
            double share = left == 0 ? 1 : Math.Clamp(1 - left / (double)_peak[i], 0, 0.99);
            double weight = Parts[i].Weight;
            sum += share * weight;
            weights += weight;
            if (left > 0 && (1 - share) * weight > most) (most, behind) = ((1 - share) * weight, i);
        }

        return weights > 0 ? sum / weights : 0;
    }
}
