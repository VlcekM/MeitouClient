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
/// The code mods' navmesh shapes on the host (<see cref="ModNavigation"/>), dropped with the navmesh's buildings (<see cref="Forget"/>).
/// </summary>
sealed class ModNavigationHost
{
    /// <summary>
    /// The game host's navmesh, which takes the shapes (set when the mods' frames first run); it is made again with each world.
    /// </summary>
    internal Func<NavSystem?>? Nav { get; set; }

    /// <summary>
    /// The keys of the shapes in the navmesh.
    /// </summary>
    readonly HashSet<string> _keys = new(StringComparer.Ordinal);

    /// <summary>
    /// The count of resets.
    /// </summary>
    internal int Generation { get; private set; }

    /// <summary>
    /// A shape in, by its full key.
    /// </summary>
    internal bool Set(NavRuntimeShape shape)
    {
        if (Nav?.Invoke() is not { } nav) return false;

        nav.AddRuntimeShape(shape);
        _keys.Add(shape.Key);
        return true;
    }

    /// <summary>
    /// A shape out, by its full key.
    /// </summary>
    internal void Remove(string key)
    {
        if (_keys.Remove(key)) Nav?.Invoke()?.RemoveRuntimeShape(key);
    }

    /// <summary>
    /// The navmesh's buildings are dropped (another world): every mod shape goes, and the generation moves on.
    /// </summary>
    internal void Forget()
    {
        foreach (var key in _keys) Nav?.Invoke()?.RemoveRuntimeShape(key);
        _keys.Clear();
        Generation++;
    }
}
