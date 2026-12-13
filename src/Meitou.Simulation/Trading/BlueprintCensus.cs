using Meitou.Data.Fcs;
using Meitou.Data.Save;
using Meitou.Simulation.Items;

namespace Meitou.Simulation.Trading;

/// <summary>
/// Counts the blueprints of one research everywhere the world holds items (docs/game/loot-recovery.md "Counting copies"): the characters in the
/// table, the living and the dead, the members of squads stored out of the world, the save's NPC platoons not made yet (read from their records),
/// every registered container (they stay registered when their town unloads), the machines' storage, the ground and the squad shops' goods, each
/// with the bags inside. A blueprint is an item of type <see cref="FcsRecordType.Blueprint"/> whose manufacturer is the research.
/// </summary>
static class BlueprintCensus
{
    /// <summary>
    /// The units of blueprints of <paramref name="research"/> anywhere in <paramref name="world"/>.
    /// </summary>
    public static int Count(World world, string research) =>
        InCharacters(world, research)
        + InStoredSquads(world, research)
        + InSavedPlatoons(world, research)
        + InFixtures(world, research)
        + InMachines(world, research)
        + OnGround(world, research)
        + InShops(world, research);

    /// <summary>
    /// The units in the inventories of every character in the table, corpses included.
    /// </summary>
    static int InCharacters(World world, string research)
    {
        var table = world.Characters;
        int units = 0;
        for (int slot = 0; slot < table.HighWater; slot++)
            units += In(table.Cold(slot)?.Inventory, research);

        return units;
    }

    /// <summary>
    /// The units carried by the members, living and dead, of the platoons stored out of the world.
    /// </summary>
    static int InStoredSquads(World world, string research)
    {
        int units = 0;
        foreach (var p in world.Platoons.All)
        {
            if (p.Stored is not { } stored) continue;

            foreach (var m in stored.Members) units += In(m.Cold.Inventory, research);
            foreach (var m in stored.Dead) units += In(m.Cold.Inventory, research);
        }

        return units;
    }

    /// <summary>
    /// The units carried by the members of the save's NPC platoons that are not in the world: what each carried when its platoon last left, else
    /// what its save record holds (a platoon never made since the load).
    /// </summary>
    static int InSavedPlatoons(World world, string research)
    {
        if (world.Saved is not { } saved) return 0;

        int units = 0;
        foreach (var p in saved.Platoons)
        {
            if (p.Despawned) continue;

            foreach (var m in p.Members)
            {
                if (m.Gone || !m.Live.IsNone) continue;

                units += m.Inventory is { } carried ? In(carried, research) : InRecord(Saving.SavedCharacters.SavedItemsOf(m.Source), research);
            }
        }

        return units;
    }

    /// <summary>
    /// The units in the registered containers.
    /// </summary>
    static int InFixtures(World world, string research)
    {
        int units = 0;
        foreach (var f in world.Fixtures.All) units += In(f.Contents, research);

        return units;
    }

    /// <summary>
    /// The units in the machines' storage.
    /// </summary>
    static int InMachines(World world, string research)
    {
        int units = 0;
        foreach (var m in world.Machines.All) units += In(m.Storage, research);

        return units;
    }

    /// <summary>
    /// The units lying on the ground, bags included.
    /// </summary>
    static int OnGround(World world, string research)
    {
        int units = 0;
        foreach (var g in world.GroundItems.All) units += Of(g.Item, research) + In(g.Item.Contents, research);

        return units;
    }

    /// <summary>
    /// The units in the squad shops' goods.
    /// </summary>
    static int InShops(World world, string research)
    {
        int units = 0;
        foreach (var squad in world.Squads.All) units += In(squad.Shop?.Stock, research);

        return units;
    }

    /// <summary>
    /// The units in an inventory and the bags in it (0 for none).
    /// </summary>
    static int In(Inventory? inventory, string research)
    {
        if (inventory is null) return 0;

        int units = 0;
        foreach (var item in inventory.All()) units += Of(item, research);

        return units;
    }

    /// <summary>
    /// The units of one item when it is a blueprint of <paramref name="research"/>.
    /// </summary>
    static int Of(ItemInstance item, string research) => Teaches(item, research) ? item.Quantity : 0;

    /// <summary>
    /// Whether <paramref name="item"/> is a blueprint of <paramref name="research"/>.
    /// </summary>
    public static bool Teaches(ItemInstance item, string research) =>
        item.Type == FcsRecordType.Blueprint && string.Equals(item.CompanyId, research, StringComparison.Ordinal);

    /// <summary>
    /// The units among a save record's items and the bags in them: a blueprint is saved with the research as its company and material.
    /// </summary>
    static int InRecord(IEnumerable<SaveItem> items, string research)
    {
        int units = 0;
        foreach (var i in items)
        {
            if (i.CompanyId == research && i.MaterialId == research) units += i.Quantity;
            if (i.Contents is { } inner) units += InRecord(inner, research);
        }

        return units;
    }
}
