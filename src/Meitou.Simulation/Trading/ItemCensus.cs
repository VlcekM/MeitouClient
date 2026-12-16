using Meitou.Data.Save;
using Meitou.Simulation.Items;

namespace Meitou.Simulation.Trading;

/// <summary>
/// Visits every item the world holds (docs/game/loot-recovery.md "Counting copies"): the characters in the table, the living and the dead, the
/// members of squads stored out of the world, the save's NPC platoons not made yet (their records' items), every registered container (they stay
/// registered when their town unloads), the machines' storage, the ground and the squad shops' goods, each with the bags inside. The lost blueprint
/// recovery (<see cref="BlueprintCensus"/>) and the Meitou limit (<see cref="MeitouLimit"/>) count what they look for with it, and the Meitou
/// returns (<see cref="MeitouReturns"/>) find where each copy is.
/// </summary>
static class ItemCensus
{
    /// <summary>
    /// Tells <paramref name="item"/> of each item in the world and <paramref name="saved"/> of each save record item of a character not made yet,
    /// the items inside them included.
    /// </summary>
    public static void Walk(World world, Action<ItemInstance> item, Action<SaveItem> saved) =>
        Walk(world, (i, _) => item(i), (s, _) => saved(s));

    /// <summary>
    /// <see cref="Walk(World, Action{ItemInstance}, Action{SaveItem})"/> with each item's holder: the <see cref="CharacterCold"/> carrying it (in
    /// the table, or a member of a squad stored out of the world), the <see cref="Locks.Fixture"/> or <see cref="Production.Machine"/> holding it,
    /// the <see cref="GroundItem"/> it lies as or in, the <see cref="Factions.Squad"/> whose shop stocks it, or the
    /// <see cref="Saving.SavedMember"/> whose record holds it.
    /// </summary>
    public static void Walk(World world, Action<ItemInstance, object> item, Action<SaveItem, object> saved)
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
    static void InCharacters(World world, Action<ItemInstance, object> item)
    {
        var table = world.Characters;
        for (int slot = 0; slot < table.HighWater; slot++)
        {
            if (table.Cold(slot) is { } c) In(c.Inventory, c, item);
        }
    }

    /// <summary>
    /// What the members, living and dead, of the platoons stored out of the world carry.
    /// </summary>
    static void InStoredSquads(World world, Action<ItemInstance, object> item)
    {
        foreach (var p in world.Platoons.All)
        {
            if (p.Stored is not { } stored) continue;

            foreach (var m in stored.Members) In(m.Cold.Inventory, m.Cold, item);
            foreach (var m in stored.Dead) In(m.Cold.Inventory, m.Cold, item);
        }
    }

    /// <summary>
    /// What the members of the save's NPC platoons that are not in the world carry: what each carried when its platoon last left, else what its
    /// save record holds (a platoon never made since the load).
    /// </summary>
    static void InSavedPlatoons(World world, Action<ItemInstance, object> item, Action<SaveItem, object> saved)
    {
        if (world.Saved is not { } save) return;

        foreach (var p in save.Platoons)
        {
            if (p.Despawned) continue;

            foreach (var m in p.Members)
            {
                if (m.Gone || !m.Live.IsNone) continue;

                if (m.Inventory is { } carried) In(carried, m, item);
                else InRecord(Saving.SavedCharacters.SavedItemsOf(m.Source), m, saved);
            }
        }
    }

    /// <summary>
    /// The registered containers.
    /// </summary>
    static void InFixtures(World world, Action<ItemInstance, object> item)
    {
        foreach (var f in world.Fixtures.All) In(f.Contents, f, item);
    }

    /// <summary>
    /// The machines' storage.
    /// </summary>
    static void InMachines(World world, Action<ItemInstance, object> item)
    {
        foreach (var m in world.Machines.All) In(m.Storage, m, item);
    }

    /// <summary>
    /// The items lying on the ground, bags included.
    /// </summary>
    static void OnGround(World world, Action<ItemInstance, object> item)
    {
        foreach (var g in world.GroundItems.All)
        {
            item(g.Item, g);
            In(g.Item.Contents, g, item);
        }
    }

    /// <summary>
    /// The squad shops' goods.
    /// </summary>
    static void InShops(World world, Action<ItemInstance, object> item)
    {
        foreach (var squad in world.Squads.All) In(squad.Shop?.Stock, squad, item);
    }

    /// <summary>
    /// The items in an inventory and the bags in it (none for none), held by <paramref name="holder"/>.
    /// </summary>
    static void In(Inventory? inventory, object holder, Action<ItemInstance, object> item)
    {
        if (inventory is null) return;

        foreach (var i in inventory.All()) item(i, holder);
    }

    /// <summary>
    /// A save record's items and the bags in them, held by <paramref name="holder"/>.
    /// </summary>
    static void InRecord(IEnumerable<SaveItem> items, object holder, Action<SaveItem, object> saved)
    {
        foreach (var i in items)
        {
            saved(i, holder);
            if (i.Contents is { } inner) InRecord(inner, holder, saved);
        }
    }
}
