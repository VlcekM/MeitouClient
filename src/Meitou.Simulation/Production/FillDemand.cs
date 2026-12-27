using System.Numerics;
using Meitou.Simulation.Items;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Production;

/// <summary>
/// What a fetch takes at its source: <c>Task_EmptyMachine</c> with flag 0 (row 92's factory <c>FUN_14032ebd0</c>, its update
/// <c>FUN_14033cd10</c>, <b>Verified</b>; docs/game/buildings-production.md "NPC town machines"), for the NPC worker's fetch and a "Hauling to" (124)
/// hauler's at any machine alike (an operator's Auto haul takes the item it went for, <c>ProductionSystem.FetchAt</c>). The source lists its records
/// (a storage its distinct records in item order, a producer its output); the first that its slot 5 (<c>FUN_140356db0</c>, <see cref="Count"/>)
/// counts above 0 is taken, up to that count, while the character has room. The machine the fetch is for is not asked. Pure reads but for the take;
/// serial phases only.
/// </summary>
internal static class FillDemand
{
    /// <summary>
    /// What <c>FUN_140356db0</c> returns at once for a candidate that takes the item other than by its first input: a storage, or a machine whose
    /// input of the item is not its first.
    /// </summary>
    internal const int ElsewhereCount = 5;

    /// <summary>
    /// The take at a storage (<paramref name="source"/>, its id and its building record): the first record of its main grid, in item order, that
    /// <see cref="Count"/> counts above 0, up to that count (<see cref="ProductionSystem.TakeStored(Inventory, Inventory, string, int)"/>); with
    /// <paramref name="only"/> that record alone is asked. The units moved, 0 when no record is wanted.
    /// </summary>
    public static int TakeStored(World world, PopulationData? data, CharacterCold cold, Vector3 at, Inventory source, string sourceId,
        string sourceRecord, Inventory into, string? only = null)
    {
        foreach (var stack in Listed(source))
        {
            if (only is not null && stack.Record != only) continue;

            int wanted = Count(world, data, cold, at, stack, sourceId, sourceRecord);
            if (wanted > 0) return ProductionSystem.TakeStored(source, into, stack.Record, wanted);
        }

        return 0;
    }

    /// <summary>
    /// Slot 5 of <c>Task_EmptyMachine</c> (<c>FUN_140356db0</c>, <b>Verified</b>): how many units of <paramref name="unit"/>'s record the
    /// character's town wants. The candidates are the buildings of the fill finder's mask in the character's town
    /// (<see cref="FixtureRegistry.TownCandidates"/>; every one with no town data), complete, other than the source and of another record; no
    /// distance bound. A storage that takes a unit, or a machine whose input of it has room but is not its first, makes the count 5 at once;
    /// otherwise each machine whose first input is the item adds that input's room. One more when the item is food (<c>item function</c> 3) and
    /// the character carries none (Character slot <c>0x2f0</c>, <c>FUN_1405972d0</c>: functions 3 and 15).
    /// </summary>
    public static int Count(World world, PopulationData? data, CharacterCold cold, Vector3 at, ItemInstance unit, string sourceId,
        string sourceRecord)
    {
        FixtureRegistry.TownArea inTown = data is null ? default : world.Fixtures.GatherArea(world, data, cold, at);
        if (StorageTakes(world, cold, unit, sourceId, sourceRecord, inTown)) return ElsewhereCount;

        int count = ForSelf(cold, unit);
        foreach (var m in world.Machines.PutTargetsIn(inTown))
        {
            if (m.Data.IsStorage || !Candidate(world, m, sourceId, sourceRecord)) continue;
            if (InputWants(m, unit.Record) is not { } room) return ElsewhereCount;

            count += room;
        }

        return count;
    }

    /// <summary>
    /// Whether the storage pick (<c>FUN_14059acd0</c>, <b>Verified</b>) finds a building for a unit of <paramref name="unit"/>'s record held by the
    /// machine <paramref name="sourceId"/>: a storage that takes it, or a machine with room in its input of it (a farm for a well's water), either
    /// owned as the pick asks (<see cref="ProductionSystem.FinderOwns"/>). Row 92's desire at a machine asks it (<see cref="Ai.RowDesires"/>). Pure
    /// reads, safe in the parallel think. Engine choices: no distance bound, as a town's buildings lie well inside the pick's, and none the storage
    /// rules forbid (<see cref="World.StorageAllows"/>), as the search for where to put the goods passes over it too.
    /// </summary>
    public static bool Finds(World world, PopulationData data, CharacterCold cold, Vector3 at, ItemInstance unit, string sourceId, string sourceRecord)
    {
        var inTown = world.Fixtures.RegisteredArea(world, data, cold, at);
        if (StorageTakes(world, cold, unit, sourceId, sourceRecord, inTown, owned: true)) return true;

        foreach (var m in world.Machines.PutTargetsIn(inTown))
        {
            if (m.Data.IsStorage || !Candidate(world, m, sourceId, sourceRecord) || InputWants(m, unit.Record) == 0) continue;
            if (!ProductionSystem.FinderOwns(world, cold, Player.HeldItemTheft.OwnerOf(world, m.Site))) continue;
            if (world.StorageAllows(cold, m.Site, StorageUse.Put, unit.Record)) return true;
        }

        return false;
    }

    /// <summary>
    /// The first stack of each record of a storage's main grid, in item order (<c>StorageBuilding</c> slot <c>0x548</c>, <c>FUN_140299990</c>).
    /// </summary>
    static IEnumerable<ItemInstance> Listed(Inventory source) =>
        source.Items
            .Where(i => i.Section == "main" && i.Quantity > 0)
            .DistinctBy(i => i.Record);

    /// <summary>
    /// A candidate storage takes a unit (<c>StorageBuilding</c> slot <c>0x4a0</c>, <c>FUN_1402988c0</c>; its entry 0 is empty, so the count's
    /// loop returns 5 on its inventory's room, <c>FUN_14074afa0</c>): a container fixture or a player storage machine the character may use. Only
    /// function 2 stores: the count's vfunc <c>0x2f8</c> cast drops a function 13 one (<see cref="Kidnap.TownDutySystem.Takes"/>).
    /// <paramref name="owned"/>: only one owned as the storage pick asks (<see cref="ProductionSystem.FinderOwns"/>), which the count does not
    /// test. Engine choice: none the storage rules forbid the character to put the item in, so nothing is taken for it.
    /// </summary>
    static bool StorageTakes(World world, CharacterCold cold, ItemInstance unit, string sourceId, string sourceRecord,
        in FixtureRegistry.TownArea inTown, bool owned = false)
    {
        if (world.SystemOf<Kidnap.TownDutySystem>() is { } duties)
        {
            foreach (var f in world.Fixtures.ContainersIn(inTown))
            {
                if (!FillSources.InMask(f.Function) || f.Id == sourceId || f.RecordId == sourceRecord) continue;
                if (!duties.Takes(f, unit) || !world.StorageAllows(cold, f.Id, StorageUse.Put, unit.Record)) continue;
                if (owned ? ProductionSystem.FinderOwns(world, cold, f.Owner) : world.Fixtures.CanUse(world, cold, f)) return true;
            }
        }

        foreach (var m in world.Machines.StoresIn(inTown))
        {
            if (!m.Data.IsStorageBuilding || m.Storage is null || !Candidate(world, m, sourceId, sourceRecord)) continue;
            if (!ProductionSystem.Stores(m, unit) || world.Buildings.Find(m.Site) is not { } site) continue;
            if (!world.StorageAllows(cold, m.Site, StorageUse.Put, unit.Record)) continue;
            if (owned ? ProductionSystem.FinderOwns(world, cold, site.Owner) : world.Fixtures.CanUse(world, cold, site)) return true;
        }

        return false;
    }

    /// <summary>
    /// A machine of the mask, complete (slot <c>0x228</c>, the complete byte <c>+0x160</c>; a town machine has no site and stands complete), other
    /// than the source and of another record.
    /// </summary>
    static bool Candidate(World world, Machine m, string sourceId, string sourceRecord)
    {
        if (!FillSources.InMask(m.Data.Function) || m.Site == sourceId || m.Data.Id == sourceRecord) return false;

        return world.Buildings.Find(m.Site) is not { Complete: false };
    }

    /// <summary>
    /// A machine's part of the count (<c>ProductionBuilding</c> slots <c>0x4a0</c> / <c>0x588</c> / <c>0x590</c>, <c>FUN_1402989b0</c>): 0 when
    /// its first input of <paramref name="record"/> is missing or full; that input's room when it is the machine's first input; null (the count is
    /// 5) when it is a later one, whose room the inventory test of the inputs before it finds.
    /// </summary>
    static int? InputWants(Machine m, string record)
    {
        int at = Array.FindIndex(m.Inputs, i => i.Takes(record));
        if (at < 0) return 0;

        int room = m.Inputs[at].Recipe.Capacity - m.Inputs[at].Count;
        if (room <= 0) return 0;

        return at == 0 ? room : null;
    }

    /// <summary>
    /// One unit for the character itself: the item is food and it carries none it would bite (<see cref="FeedSystem.CarriesFood"/>, the
    /// functions 3 and 15 of slot <c>0x2f0</c>).
    /// </summary>
    static int ForSelf(CharacterCold cold, ItemInstance unit)
    {
        if (unit.ItemFunction != FeedSystem.FoodFunction || cold is not { Race: { } race, Medical: { } med }) return 0;

        return FeedSystem.CarriesFood(cold, race, !med.HasStatsObject) ? 0 : 1;
    }
}
