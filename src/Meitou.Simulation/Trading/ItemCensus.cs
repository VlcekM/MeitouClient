using Meitou.Data.Save;
using Meitou.Simulation.Items;

namespace Meitou.Simulation.Trading;

/// <summary>
/// Visits every item the world holds (docs/game/loot-recovery.md "Counting copies"): the characters in the table, the living and the dead, the
/// members of squads stored out of the world, the save's NPC platoons not made yet (their records' items), every registered container (they stay
/// registered when their town unloads), the machines' storage, the ground and the squad shops' goods, each with the bags inside. The lost blueprint
/// recovery (<see cref="BlueprintCensus"/>) and the Meitou limit (<see cref="MeitouLimit"/>) count what they look for with it.
/// </summary>
static class ItemCensus
{
    /// <summary>
    /// Tells <paramref name="item"/> of each item in the world and <paramref name="saved"/> of each save record item of a character not made yet,
    /// the items inside them included.
    /// </summary>
    public static void Walk(World world, Action<ItemInstance> item, Action<SaveItem> saved)
    {
        InCharacters(world, item);
        InStoredSquads(world, item);
        InSavedPlatoons(world, item, saved);
        InFixtures(world, item);
        InMachines(world, item);
        OnGround(world, item);
        InShops(world, item);
    }

    /// <summary>
    /// The inventories of every character in the table, corpses included.
    /// </summary>
    static void InCharacters(World world, Action<ItemInstance> item)
    {
        var table = world.Characters;
        for (int slot = 0; slot < table.HighWater; slot++)
            In(table.Cold(slot)?.Inventory, item);
    }

    /// <summary>
    /// What the members, living and dead, of the platoons stored out of the world carry.
    /// </summary>
    static void InStoredSquads(World world, Action<ItemInstance> item)
    {
        foreach (var p in world.Platoons.All)
        {
            if (p.Stored is not { } stored) continue;

            foreach (var m in stored.Members) In(m.Cold.Inventory, item);
            foreach (var m in stored.Dead) In(m.Cold.Inventory, item);
        }
    }

    /// <summary>
    /// What the members of the save's NPC platoons that are not in the world carry: what each carried when its platoon last left, else what its
    /// save record holds (a platoon never made since the load).
    /// </summary>
    static void InSavedPlatoons(World world, Action<ItemInstance> item, Action<SaveItem> saved)
    {
        if (world.Saved is not { } save) return;

        foreach (var p in save.Platoons)
        {
            if (p.Despawned) continue;

            foreach (var m in p.Members)
            {
                if (m.Gone || !m.Live.IsNone) continue;

                if (m.Inventory is { } carried) In(carried, item);
                else InRecord(Saving.SavedCharacters.SavedItemsOf(m.Source), saved);
            }
        }
    }

    /// <summary>
    /// The registered containers.
    /// </summary>
    static void InFixtures(World world, Action<ItemInstance> item)
    {
        foreach (var f in world.Fixtures.All) In(f.Contents, item);
    }

    /// <summary>
    /// The machines' storage.
    /// </summary>
    static void InMachines(World world, Action<ItemInstance> item)
    {
        foreach (var m in world.Machines.All) In(m.Storage, item);
    }

    /// <summary>
    /// The items lying on the ground, bags included.
    /// </summary>
    static void OnGround(World world, Action<ItemInstance> item)
    {
        foreach (var g in world.GroundItems.All)
        {
            item(g.Item);
            In(g.Item.Contents, item);
        }
    }

    /// <summary>
    /// The squad shops' goods.
    /// </summary>
    static void InShops(World world, Action<ItemInstance> item)
    {
        foreach (var squad in world.Squads.All) In(squad.Shop?.Stock, item);
    }

    /// <summary>
    /// The items in an inventory and the bags in it (none for none).
    /// </summary>
    static void In(Inventory? inventory, Action<ItemInstance> item)
    {
        if (inventory is null) return;

        foreach (var i in inventory.All()) item(i);
    }

    /// <summary>
    /// A save record's items and the bags in them.
    /// </summary>
    static void InRecord(IEnumerable<SaveItem> items, Action<SaveItem> saved)
    {
        foreach (var i in items)
        {
            saved(i);
            if (i.Contents is { } inner) InRecord(inner, saved);
        }
    }
}
