using System.Numerics;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Navigation;

namespace Meitou.Simulation.Production;

/// <summary>
/// A stopped operator standing at a use node stays in reach until the operator, machine or navigable surfaces change.
/// </summary>
sealed class OperatorArrivals
{
    /// <summary>
    /// Inputs to node selection, height, reach and room tests. Only successful stopped arrivals are stored.
    /// </summary>
    internal readonly record struct Key(string Id, string Record, Vector3 Origin, Quaternion Rotation, Vector3 Worker, float Range, bool Door, bool Inside);

    /// <summary>
    /// A lookup in the current mesh. A default value bypasses the cache.
    /// </summary>
    internal readonly record struct Lookup(int Slot, NavmeshWalkability? Navigation, Key Key, bool Known);

    /// <summary>
    /// One answer per character slot. A new occupant at the same place has the same geometric reach.
    /// </summary>
    readonly Dictionary<int, Key> _at = [];

    /// <summary>
    /// The immutable mesh set and door filter used for these answers.
    /// </summary>
    (NavWorld? Mesh, int Doors) _surface;

    /// <summary>
    /// Moving operators and walkability providers without a revision always take the regular path.
    /// </summary>
    internal Lookup Check(World world, int slot, in CharacterHot n, BuildSite site, Machine m, bool door, bool inside)
    {
        if (slot < 0 || (n.Flags & (ushort)MoveFlags.AnyPath) != 0) return default;
        if (NavmeshWalkability.Of(world.Walkability) is not { } nav) return default;

        var surface = (nav.World, nav.Doors.Version);
        if (_surface != surface)
        {
            _surface = surface;
            _at.Clear();
        }

        var key = new Key(site.Id, site.Record, site.Position, site.Rotation, n.Position, m.Data.UseRange, door, inside);

        return new Lookup(slot, nav, key, _at.TryGetValue(slot, out var previous) && previous == key);
    }

    /// <summary>
    /// Avoid keeping a temporary open-ground answer or a result spanning a mesh replacement.
    /// </summary>
    internal void Remember(in Lookup lookup, Vector3 marker)
    {
        if (lookup.Navigation is not { } nav || nav.AwaitsMesh(marker.X, marker.Z)) return;
        if (_surface != (nav.World, nav.Doors.Version)) return;

        _at[lookup.Slot] = lookup.Key;
    }
}
