namespace Meitou.Simulation.Items;

/// <summary>
/// The ground items that pass a test, in the registry's order (<see cref="GroundItems.All"/>): what a finder asked for many characters scans
/// instead of every item on the ground. Made again only when the registry changed (<see cref="GroundItems.Revision"/>, which every change of the
/// list and of an item's place, slot, owner or camp bumps), so the test may read only those and what is fixed when an item is made (its record,
/// type and function). Serial phases only.
/// </summary>
internal sealed class GroundItemView(Predicate<GroundItem> test)
{
    /// <summary>
    /// The items that passed, in the registry's order.
    /// </summary>
    readonly List<GroundItem> _items = [];
    /// <summary>
    /// The registry <see cref="_items"/> was made from (null: not made yet).
    /// </summary>
    GroundItems? _of;
    /// <summary>
    /// The registry's revision <see cref="_items"/> was made at.
    /// </summary>
    long _at;

    /// <summary>
    /// The items on <paramref name="world"/>'s ground that pass the test now. The list is the view's own: it is valid until the next call.
    /// </summary>
    public IReadOnlyList<GroundItem> Of(World world)
    {
        var ground = world.GroundItems;
        if (ReferenceEquals(_of, ground) && _at == ground.Revision) return _items;

        _items.Clear();
        var all = ground.All;
        for (int k = 0; k < all.Count; k++)
        {
            if (test(all[k])) _items.Add(all[k]);
        }

        (_of, _at) = (ground, ground.Revision);
        return _items;
    }
}
