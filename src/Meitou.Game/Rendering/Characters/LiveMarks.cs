namespace Meitou.Game.Rendering.Characters;

/// <summary>
/// Entries of the live list the pose jobs note for a later step on the render thread, which then does not visit the rest of a crowd.
/// </summary>
sealed class LiveMarks
{
    /// <summary>
    /// The noted indices (the first <see cref="_count"/>), in the order the jobs came to them.
    /// </summary>
    int[] _marked = new int[64];

    /// <summary>
    /// How many entries of <see cref="_marked"/> are this update's.
    /// </summary>
    int _count;

    /// <summary>
    /// Forgets the last update's and makes room for all of <paramref name="live"/> entries. Render thread, before the jobs.
    /// </summary>
    public void Begin(int live)
    {
        _count = 0;
        if (_marked.Length < live) _marked = new int[Math.Max(live, _marked.Length * 2)];
    }

    /// <summary>
    /// Notes entry <paramref name="index"/>, once an update. Any thread.
    /// </summary>
    public void Add(int index) => _marked[Interlocked.Increment(ref _count) - 1] = index;

    /// <summary>
    /// The noted indices, ascending. Render thread, after the jobs.
    /// </summary>
    public ReadOnlySpan<int> InOrder()
    {
        var marked = _marked.AsSpan(0, _count);
        marked.Sort();
        return marked;
    }
}
