using Meitou.Data.Gameplay;
using Meitou.Simulation.Items;

namespace Meitou.Simulation.Population;

/// <summary>
/// Meitou: gives a custom start's character the supplies of its <see cref="StartKit"/> (<see cref="StartKit.Supplies"/>) once it has spawned,
/// as an auto-add into its inventory (an animal's into its worn bag only, <see cref="InventoryCommands.MainClosed"/>); what finds no room drops
/// at its feet.
/// </summary>
static class StartKitSupplies
{
    /// <summary>
    /// Puts each of <paramref name="kit"/>'s supplies into the inventory of <paramref name="cold"/> (character <paramref name="id"/>), told to the
    /// item-created observers as spawn equipment before it is placed.
    /// </summary>
    public static void Give(World world, ItemFactory items, CharacterId id, CharacterCold cold, StartKit kit)
    {
        if (kit.Supplies.Count == 0 || cold.Inventory is not { } inventory) return;

        bool shut = InventoryCommands.MainClosed(cold);
        foreach (var supply in kit.Supplies)
        {
            if (supply.Quantity < 1 || items.Create(supply.Item, supply.Quantity) is not { } item) continue;

            ItemCreatedObservers.Report(world, ItemCreatedKind.SpawnEquipment, item, id);
            if (!inventory.Add(item, shut)) world.GroundItems.Drop(item, world.Characters.Next[id.Slot].Position, 0);
        }
    }
}
