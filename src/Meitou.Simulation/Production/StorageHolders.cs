using Meitou.Simulation.Items;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Production;

/// <summary>
/// The holder-dependent part of a storage item's view, which <see cref="InventoryItemView.Of"/> leaves out: the stolen mark, shown while the item
/// counts as stolen for the faction owning the storage (<see cref="World.WithStolenMark"/>), as a character's inventory shows it for its own.
/// </summary>
internal sealed class StorageHolders(World world)
{
    /// <summary>
    /// The faction owning the storage at <paramref name="site"/> (<see cref="Player.HeldItemTheft.OwnerOf"/>, the owner a put into it marks by).
    /// </summary>
    public int HolderOf(string site) => Player.HeldItemTheft.OwnerOf(world, site);

    /// <summary>
    /// Whether <paramref name="item"/> counts as stolen for <paramref name="holder"/>.
    /// </summary>
    public bool Stolen(ItemInstance item, int holder) => item.IsStolenFor(holder, Data);

    /// <summary>
    /// The name of the character <paramref name="item"/> was stolen from, as its tooltip shows it.
    /// </summary>
    public string? OwnerName(ItemInstance item) => world.ShownOwnerNameOf(item.Owner, ShownPlace.Tooltip);

    /// <summary>
    /// <paramref name="view"/> of <paramref name="item"/> with its stolen mark for <paramref name="holder"/>.
    /// </summary>
    public InventoryItemView Marked(InventoryItemView view, ItemInstance item, int holder) => world.WithStolenMark(view, item, holder, Data);

    /// <summary>
    /// The population data the lawless test reads (null in a world without one).
    /// </summary>
    PopulationData? Data => world.SystemOf<PopulationSystem>()?.Data;
}
