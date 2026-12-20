using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Economy;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Items;

/// <summary>
/// What a new pack animal's worn bag holds (docs/game/animals.md "Pack animals"; the animal's inventory setup <c>FUN_14062a130</c> and the list
/// filler <c>FUN_14074a3d0</c>, <b>Verified</b>): the goods of its squad template's <c>vendors</c> lists, whether or not the squad is a trader, or
/// with none of those of the ANIMAL_CHARACTER's own <c>inventory</c> lists. This is all a Traders Guild <c>Caravan</c> has to sell (#657).
/// </summary>
public static class PackLoad
{
    /// <summary>
    /// The items a list gives when its <c>items count</c> is below 1.
    /// </summary>
    const int DefaultItemsCount = 40;

    /// <summary>
    /// Separates the load's rolls from the animal's other spawn rolls.
    /// </summary>
    const ulong Salt = 0x5061_636B_4C6F_6164UL;

    /// <summary>
    /// Loads the bag <paramref name="inventory"/> wears from each list in turn, whether or not the squad is a trader (<c>FUN_14062a130</c>,
    /// <c>FUN_14074a3d0</c>, <b>Verified</b>). For a homeless trader squad, the squad shop fill (<c>FUN_14095ab10</c>) later clears and replaces the
    /// bags' non-unique goods. <paramref name="homeless"/> is kept for API compatibility.
    /// </summary>
    public static void Fill(PopulationData data, VendorTables tables, Inventory inventory, GameRecord animal, SquadTemplate template, bool homeless,
        int faction, ulong seed, ulong key)
    {
        _ = homeless;
        if (inventory.Backpack?.Contents is not { } bag) return;

        var rng = new RandomStream(seed, Rng.Mix(key ^ Salt), RngPurpose.Spawn);
        var lists = template.Vendors.Count > 0
            ? template.Vendors.Select(l => l.Id)
            : animal.GetReferences("inventory").Select(r => r.TargetStringId);

        foreach (string id in lists.ToList())
        {
            if (data.Db.Find(id) is { Type: FcsRecordType.VendorList } list)
                FillFrom(data, tables, bag, VendorList.From(data.Db, list), faction, ref rng);
        }
    }

    /// <summary>
    /// Puts the list's <c>items count</c> picks into <paramref name="bag"/>, in at most twice as many tries: a pick that does not fit is lost. The
    /// list's table is fetched once for the whole load (<c>FUN_14074a3d0</c>, <b>Verified</b>), so a blueprint or map it takes stays out of it.
    /// </summary>
    static void FillFrom(PopulationData data, VendorTables tables, Inventory bag, VendorList list, int faction, ref RandomStream rng)
    {
        var table = tables.Fetch(data, list, faction);
        if (table.Entries.Count == 0) return;

        int left = list.ItemsCount < 1 ? DefaultItemsCount : list.ItemsCount;

        for (int tries = left * 2; left > 0 && tries > 0; tries--)
            if (ItemSlots.Roll(data, list, table, faction, ref rng).Item is { } item && bag.AddTo("backpack_content", item)) left--;
    }
}
