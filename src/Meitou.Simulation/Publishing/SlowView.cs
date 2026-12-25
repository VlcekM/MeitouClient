namespace Meitou.Simulation.Publishing;

/// <summary>
/// A public view a server makes again only every few ticks (engine choice): the ones that count or list over the whole world and
/// show on a map, a sign or a panel, where a fraction of a second goes unseen. A single player's world, and one published again without having
/// ticked (paused, where only a command changes it), makes it at every publish.
/// </summary>
/// <typeparam name="T">The view's type.</typeparam>
/// <param name="phase">Sets it apart from the other views, so they are not all made on the same tick.</param>
/// <param name="every">The ticks between two makings.</param>
internal sealed class SlowView<T>(int phase, int every = 6) where T : class
{
    /// <summary>
    /// The view as last made; null before.
    /// </summary>
    T? _made;

    /// <summary>
    /// The tick of the last publish.
    /// </summary>
    long _publishedAt = -1;

    /// <summary>
    /// The view to publish now: the last one between two turns, else a fresh one from <paramref name="make"/>.
    /// </summary>
    public T Of(World world, Func<T> make)
    {
        bool sameTurn = (world.Tick + phase) / every == (_publishedAt + phase) / every;
        bool keep = world.Settings.Server is not null && sameTurn && world.Tick != _publishedAt;
        _publishedAt = world.Tick;
        if (keep && _made is { } made) return made;

        return _made = make();
    }
}
