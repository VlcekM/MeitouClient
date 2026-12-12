namespace Meitou.Simulation.Publishing;

/// <summary>
/// A view a publish makes again each time and hands out as the same object while nothing in it changed, counting the changes (the revision a
/// snapshot member of the view carries, which a replica's sender compares to skip what it sent already).
/// </summary>
/// <typeparam name="T">The view's type.</typeparam>
internal sealed class Kept<T> where T : class
{
    /// <summary>
    /// The view as last published.
    /// </summary>
    public T Value { get; private set; }

    /// <summary>
    /// How many times the view changed (starts at 0 for the first value).
    /// </summary>
    public long Revision { get; private set; }

    /// <summary>
    /// A kept view that starts at <paramref name="first"/>.
    /// </summary>
    public Kept(T first) => Value = first;

    /// <summary>
    /// Takes <paramref name="fresh"/> in when it differs (<see cref="object.Equals(object?)"/>, or <paramref name="same"/> when given) and returns the
    /// view to publish: the kept object when nothing differs.
    /// </summary>
    public T Update(T fresh, Func<T, T, bool>? same = null)
    {
        if (same?.Invoke(Value, fresh) ?? Equals(Value, fresh)) return Value;

        Value = fresh;
        Revision++;
        return fresh;
    }
}
