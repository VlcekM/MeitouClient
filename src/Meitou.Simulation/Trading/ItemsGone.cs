using Meitou.Data.Save;
using Meitou.Simulation.Items;

namespace Meitou.Simulation.Trading;

/// <summary>
/// Items leaving the world for good, told to every register of tracked copies (<see cref="CopyRegister{T}"/>): the lost blueprint recovery's
/// (<see cref="LootRecovery"/>) and the Meitou limit's (<see cref="MeitouLimit"/>).
/// </summary>
static class ItemsGone
{
    /// <summary>
    /// <paramref name="item"/> and the bags in it left the world.
    /// </summary>
    internal static void Note(World world, ItemInstance item)
    {
        foreach (var register in Registers(world)) register.NoteGone(item);
    }

    /// <summary>
    /// Everything in <paramref name="inventory"/> left the world (nothing for none).
    /// </summary>
    internal static void Note(World world, Inventory? inventory)
    {
        foreach (var register in Registers(world)) register.NoteGone(inventory);
    }

    /// <summary>
    /// A save's character that was never made in the world is dropped with the items its record holds, bags included.
    /// </summary>
    internal static void Note(World world, IEnumerable<SaveItem> items)
    {
        foreach (var register in Registers(world)) register.NoteGone(items);
    }

    /// <summary>
    /// The character <paramref name="id"/> leaves the world for good with what it carries (a corpse that decays or is disposed of, one eaten, a
    /// squad despawned).
    /// </summary>
    internal static void Note(World world, CharacterId id)
    {
        if (world.Characters.TryResolveNext(id, out int slot)) Note(world, world.Characters.Cold(slot)?.Inventory);
    }

    /// <summary>
    /// A shop's fill clears <paramref name="inventory"/> but its unique items: the others go.
    /// </summary>
    internal static void NoteCleared(World world, Inventory inventory)
    {
        foreach (var item in inventory.Items)
            if (!item.Unique) Note(world, item);
    }

    /// <summary>
    /// The world's copy registers.
    /// </summary>
    static ICopyRegister[] Registers(World world) => world.CopyRegisters ??= [world.LootRecovery.Register, world.MeitouLimit.Register];
}
