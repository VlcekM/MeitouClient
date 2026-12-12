using Meitou.Simulation.Navigation;

namespace Meitou.Modding;

/// <summary>
/// A code mod's shapes in the navmesh (docs/modding.md "Navmesh shapes"; Meitou's): <c>ModContext.Navigation</c>. A
/// <see cref="NavRuntimeShape"/> takes part in the navmesh as a building does (a parked carrier's open floor), replacing the mod's shape of its key;
/// the zones it reaches are built again. Host thread (the mod's frame).
/// </summary>
public sealed class ModNavigation
{
    /// <summary>
    /// The host's shapes of every mod.
    /// </summary>
    readonly ModNavigationHost _host;
    /// <summary>
    /// The mod's id, which prefixes its keys.
    /// </summary>
    readonly string _owner;

    /// <summary>
    /// The facade of mod <paramref name="owner"/> over <paramref name="host"/>.
    /// </summary>
    internal ModNavigation(ModNavigationHost host, string owner) => (_host, _owner) = (host, owner);

    /// <summary>
    /// The count of the navmesh's resets (a new world, the main menu): the shapes are gone after one, so a mod adds its shapes again when it
    /// changes.
    /// </summary>
    public int Generation => _host.Generation;

    /// <summary>
    /// Puts <paramref name="shape"/> in the navmesh under its key (prefixed with the mod's id), replacing the mod's shape of that key; false without
    /// a navmesh.
    /// </summary>
    public bool Set(NavRuntimeShape shape)
    {
        ArgumentNullException.ThrowIfNull(shape);
        return _host.Set(shape with { Key = _owner + "/" + shape.Key });
    }

    /// <summary>
    /// Takes the mod's shape of <paramref name="key"/> out of the navmesh.
    /// </summary>
    public void Remove(string key) => _host.Remove(_owner + "/" + key);
}

/// <summary>
/// The code mods' navmesh shapes on the host (<see cref="ModNavigation"/>), dropped with the navmesh's buildings (<see cref="Forget"/>). It is also
/// what the world publishes the shapes from (<see cref="Meitou.Simulation.Publishing.INavShapeSource"/>).
/// </summary>
sealed class ModNavigationHost : Meitou.Simulation.Publishing.INavShapeSource
{
    /// <summary>
    /// The game host's navmesh, which takes the shapes (set when the mods' frames first run); it is made again with each world.
    /// </summary>
    internal Func<NavSystem?>? Nav { get; set; }

    /// <summary>
    /// Guards the shapes below: the mods' frames change them, the world's publish reads them.
    /// </summary>
    readonly Lock _gate = new();

    /// <summary>
    /// The shapes in the navmesh, by full key.
    /// </summary>
    readonly SortedDictionary<string, NavRuntimeShape> _shapes = new(StringComparer.Ordinal);

    /// <summary>
    /// The shapes as a list, made when asked after a change (null: none made since).
    /// </summary>
    IReadOnlyList<NavRuntimeShape>? _list = [];

    /// <summary>
    /// The count of resets.
    /// </summary>
    internal int Generation { get; private set; }

    /// <inheritdoc/>
    public IReadOnlyList<NavRuntimeShape> Shapes
    {
        get
        {
            lock (_gate) return _list ??= [.. _shapes.Values];
        }
    }

    /// <inheritdoc/>
    public long Revision { get; private set; }

    /// <summary>
    /// A shape in, by its full key.
    /// </summary>
    internal bool Set(NavRuntimeShape shape)
    {
        if (Nav?.Invoke() is not { } nav) return false;

        nav.AddRuntimeShape(shape);
        lock (_gate)
        {
            _shapes[shape.Key] = shape;
            (_list, Revision) = (null, Revision + 1);
        }

        return true;
    }

    /// <summary>
    /// A shape out, by its full key.
    /// </summary>
    internal void Remove(string key)
    {
        lock (_gate)
        {
            if (!_shapes.Remove(key)) return;

            (_list, Revision) = (null, Revision + 1);
        }

        Nav?.Invoke()?.RemoveRuntimeShape(key);
    }

    /// <summary>
    /// The navmesh's buildings are dropped (another world): every mod shape goes, and the generation moves on.
    /// </summary>
    internal void Forget()
    {
        string[] keys;
        lock (_gate)
        {
            keys = [.. _shapes.Keys];
            _shapes.Clear();
            (_list, Revision) = (null, Revision + 1);
        }

        foreach (var key in keys) Nav?.Invoke()?.RemoveRuntimeShape(key);
        Generation++;
    }
}
