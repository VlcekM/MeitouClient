using System.Linq.Expressions;
using System.Reflection;

namespace Meitou.Simulation.Replication;

/// <summary>
/// Reusable character copies for one publish's seat overlays. A slot worker owns its destination until the fill finishes.
/// </summary>
internal sealed class SeatSnapshotBuffer
{
    /// <summary>
    /// Bound retained copies per publish. Large crowds of distinct selections still get independent snapshots beyond this point.
    /// </summary>
    const int Capacity = 2048;

    /// <summary>
    /// Shallow property copy compiled once. The publisher's private layer scratch stays with its owner; Animations is the published list.
    /// </summary>
    static readonly Action<CharacterSnapshot, CharacterSnapshot> CopyMembers = MakeCopy();

    /// <summary>
    /// Destinations, filled on demand.
    /// </summary>
    readonly CharacterSnapshot?[] _items = new CharacterSnapshot?[Capacity];

    /// <summary>
    /// Multiple batches may ask for seats from the same publish. They must append to the buffer.
    /// </summary>
    long _publish = -1;

    /// <summary>
    /// Number of destinations claimed by the current publish, including overflow.
    /// </summary>
    int _used;

    /// <summary>
    /// High-water mark from the prior cycle, for dropping references when a crowd thins out.
    /// </summary>
    int _previous;

    /// <summary>
    /// Called by the tick thread before dispatch. Retire the unused tail once all batches of the last publish are known.
    /// </summary>
    internal void Begin(long publish)
    {
        if (_publish == publish) return;

        int kept = Math.Min(_used, Capacity);
        if (kept < _previous) Array.Clear(_items, kept, _previous - kept);

        _previous = kept;
        _used = 0;
        _publish = publish;
    }

    /// <summary>
    /// Take one exclusive destination across all workers. The source may already contain the faction's shared values.
    /// </summary>
    internal CharacterSnapshot Copy(CharacterSnapshot source)
    {
        int index = Interlocked.Increment(ref _used) - 1;
        if (index >= Capacity) return source.Copy();

        var target = _items[index] ??= new CharacterSnapshot();
        CopyMembers(source, target);
        return target;
    }

    /// <summary>
    /// Copy every published property, including default values. A newly added snapshot member cannot leak the last seat's value.
    /// </summary>
    static Action<CharacterSnapshot, CharacterSnapshot> MakeCopy()
    {
        var type = typeof(CharacterSnapshot);
        var source = Expression.Parameter(type, "source");
        var target = Expression.Parameter(type, "target");
        var assignments = type.GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .Where(static property => property.CanWrite)
            .Select(property => Expression.Assign(Expression.Property(target, property), Expression.Property(source, property)));

        return Expression.Lambda<Action<CharacterSnapshot, CharacterSnapshot>>(Expression.Block(assignments), source, target).Compile();
    }
}
