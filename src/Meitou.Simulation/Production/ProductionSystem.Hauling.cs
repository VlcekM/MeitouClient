using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Towns;

namespace Meitou.Simulation.Production;

/// <summary>
/// Hauling (docs/simulation.md "Production"; the original's Task_EmptyMachine / Task_FillMachine in docs/game/buildings-production.md "Hauling"):
/// with Settings.AutoHaul an operator at its machine fills empty inputs with what it carries, takes a full output, carries the output to the nearest
/// storage or machine that takes it (StorageFor) and fetches an empty input's item from the nearest storage or producer output holding it
/// (NearestSource); a "Hauling to" job's hauler also tops up an input with room. The trip is CharacterCold.HaulSite / HaulFetch; Schedule walks
/// there, and the operator walks back to its machine once the items have moved.
/// </summary>
public sealed partial class ProductionSystem
{
    /// <summary>
    /// The loads on their way to the storages and machines.
    /// </summary>
    readonly HaulClaims _claims = new();

    /// <summary>
    /// The units the operators' fetch trips under way will take, by the source they go to and the record they fetch (<see cref="TripClaim"/>): a
    /// producer or storage is a source for an operator only while it holds more than the others have claimed (<see cref="Claimed"/>). Counted again
    /// at each tick's operator step (<see cref="CountClaims"/>), added to by each new fetch (<see cref="Fetch"/>) and taken off as a fetch ends
    /// (<see cref="Unclaim"/>), all serial; the job checks read it. Derived from the trips, which are not saved: neither saved nor hashed.
    /// </summary>
    readonly Dictionary<(string Site, string Record), int> _fetchClaims = [];

    /// <summary>
    /// The storage or machine with inputs a hauling operator takes its output to (or, fetching, the storage, producer or bench); one that is gone
    /// ends the trip.
    /// </summary>
    (BuildSite Site, Machine Machine)? Hauling(World world, CharacterCold cold)
    {
        if (cold.HaulSite is not { } id) return null;
        if (Site(world, id) is { Complete: true, Hibernated: false } site && world.Machines.Find(id) is { } m
            && (m.Storage is not null || (cold.HaulFetch is not null ? m.Output is not null || m.Craft is not null : m.Inputs.Length > 0)))
            return (site, m);

        cold.HaulSite = null;
        cold.HaulFetch = null;
        return null;
    }

    /// <summary>
    /// What an operator standing at <paramref name="at"/> by its machine does before working; true when it set off for a storage or a machine that
    /// takes its output. <paramref name="autoHaul"/> (row 152, whose plan is 93 at a storage, docs/game/ai-tasks.md "Finished tests") takes an output
    /// that holds any, not only a full one, takes any carried output there and fetches no input (its 124 companion's work).
    /// <paramref name="fillOnly"/> (a "Hauling to" hauler at a machine it fills, <see cref="FillsInputs"/>) takes none of the machine's output.
    /// </summary>
    bool StartHaul(World world, CharacterCold cold, Vector3 at, BuildSite site, Machine m, bool autoHaul = false, bool fillOnly = false)
    {
        if (cold.Inventory is not { } inv) return false;

        // A bench's leftover ingredients in a drawn section are taken before it is filled (row 87 needs !169, which row 92 gives).
        bool changed = Array.Exists(m.Inputs, i => i.Invalid) && TakeRidOf(world, cold, inv, at, m);
        changed |= PutCarried(inv, m);

        // When the worker already carries output that a storage or machine takes (152, or a full machine/bench), deliver what is already carried
        // before taking more from the machine: otherwise, delivering to a machine with less room than TakeCount takes more on every trip until the
        // worker's inventory fills (#1812). A non-full manual machine still skips stray carried output (#388).
        var reach = RunningJobReach(cold);
        bool full = m.Output is { Full: true } || m.Craft is { } c && CraftFull(c);
        if ((full || autoHaul) && OutputStorage(world, site, m, cold, at, reach) is { } carriedInto)
        {
            if (changed) world.Machines.Touch();
            return Go(cold, carriedInto, null);
        }

        // Read before the take, which can empty a bench's output; the trip is for this item, not for another craft the worker carries (#3291).
        string? made = m.Output?.Recipe.Item ?? (m.Craft is { Done: [var first, ..] } ? first.Record : null);
        bool took = !fillOnly && TakeFullOutput(world, cold, inv, at, site, m, autoHaul, reach);
        took |= !fillOnly && TakeFullBench(world, cold, inv, at, site, m, reach);
        changed |= took;
        if (changed) world.Machines.Touch();

        // The carried output goes to the storage once a full output was taken: if nothing was taken and full/autoHaul held, OutputStorage already
        // returned null above; a non-full manual machine skips stray carried output (#388).
        bool unload = took || full || autoHaul;
        if (took && OutputStorage(world, site, m, cold, at, reach, made) is { } into) return Go(cold, into, null);

        if (autoHaul || m.Craft is { NextCraft: null }) return false;

        return FetchInput(world, cold, inv, at, site, m, unload, reach);
    }

    /// <summary>
    /// An operator's take of its machine's output (row 92): a full one (with <paramref name="autoHaul"/> any) only when some storage or machine
    /// takes it, and only as much as that target wants (<see cref="TakeCount"/>); without one the machine stays full, unless the operator carries
    /// it (<see cref="CarriesUnstored"/>: all of it that fits, and it works on). Whoever owns the machine, the take is no theft and marks
    /// nothing (<b>Verified</b>, <c>FUN_14033cd10</c>: <c>FUN_14074ab30</c> takes a unit out, <c>FUN_1405cb400</c> puts it into the character; only
    /// the inventory window's moves ask <c>isStealing</c>). True when any moved.
    /// </summary>
    bool TakeFullOutput(World world, CharacterCold cold, Inventory inv, Vector3 at, BuildSite site, Machine m, bool autoHaul,
        Player.HaulReach? reach = null)
    {
        if (m.Output is not { Count: > 0 } output || !(output.Full || autoHaul)) return false;
        if (_items.Create(output.Recipe.Item, 1) is not { } unit) return false;

        int before = output.Count;
        var target = StorageFor(world, site, unit, cold, at, reach);
        if (target is not null) TakeOutput(m, unit.Record, TakeCount(world, cold, at, site, m, Units(unit.Record, before), target, reach), inv);
        else if (!autoHaul && CarriesUnstored(world, site, cold, unit, m)) TakeOutput(m, unit.Record, before, inv);

        return output.Count != before;
    }

    /// <summary>
    /// An operator's take at a bench full on its first craft: with a storage that takes the first finished item (#762) that item up to the target's
    /// count (<see cref="TakeCount"/>), and the leftovers of its unused sections with it (<see cref="TakeRidOf"/>); with none it keeps what it takes
    /// (<see cref="TakeToPack"/>), or takes nothing while it waits for one (<see cref="WaitsForStorage"/>). True when anything moved.
    /// </summary>
    bool TakeFullBench(World world, CharacterCold cold, Inventory inv, Vector3 at, BuildSite site, Machine m, Player.HaulReach? reach = null)
    {
        if (m.Craft is not { Done: [var done, ..] } craft || !CraftFull(craft)) return false;
        if (StorageFor(world, site, done, cold, at, reach) is not { } target)
            return !WaitsForStorage(world, site, cold, done) && TakeToPack(world, cold, inv, at, m, craft);

        int count = TakeCount(world, cold, at, site, m, Listed(m, null, done.Record), target, reach);
        if (TakeListed(world, cold, inv, m, null, done.Record, count) == 0) return false;

        TakeRidOf(world, cold, inv, at, m);
        return true;
    }

    /// <summary>
    /// Row 92 at a full bench whose finished item no storage takes (<c>Task_EmptyMachine</c>, <c>FUN_14033cd10</c>, <b>Verified</b>: a bench alone,
    /// class 6, gives a unit nobody wants): the operator takes one after another into its own inventory (<see cref="TakeWanted"/>) until the bench
    /// has room, and works on. True when anything moved, a leftover included.
    /// </summary>
    bool TakeToPack(World world, CharacterCold cold, Inventory inv, Vector3 at, Machine m, CraftState craft)
    {
        bool took = false;
        while (CraftFull(craft) && FitsPack(craft, inv) && TakeWanted(world, cold, inv, at, m, RidOf(m)) > 0) took = true;

        return took;
    }

    /// <summary>
    /// Whether row 92 can run at a full bench with no storage (<b>Verified</b>): its desire (<c>FUN_1405a6860</c>, 0.1 at a bench no storage serves,
    /// where any other machine's is 0) needs room for the first finished item, and its state 82 (<c>FUN_14059bd80</c>) room for the item the bench
    /// makes now (slot <c>0x550</c> <c>FUN_1402b5610</c>).
    /// </summary>
    bool FitsPack(CraftState craft, Inventory inv) =>
        craft is { Done: [var done, ..], NextCraft: { } job } && inv.HasRoomFor(done)
            && (job.Option.Item == done.Record || CanFit(inv, job.Option.Item));

    /// <summary>
    /// Before an operator walks to <paramref name="site"/>, starts a fetch (or an unload to make room for it) right away when <paramref name="m"/>
    /// lacks an input the character does not already carry (#4038: prevents walking from the mine to an empty processor and back for the stone
    /// just mined).
    /// </summary>
    bool FetchBeforeWalk(World world, CharacterCold cold, Vector3 at, BuildSite site, Machine m, bool autoHaul)
    {
        if (!Settings.AutoHaul || autoHaul || cold.Inventory is not { } inv) return false;
        if (m.Inputs.Length == 0 || m.Craft is { NextCraft: null } || Array.Exists(m.Inputs, i => i.Invalid) || IsOutputFull(m)) return false;

        bool unstocked = !HaulsTo(cold) || m.HasUnstockedInput;
        foreach (var input in m.Inputs)
        {
            if (Refills(input, unstocked) && CarriesLoose(inv, input.Item)) return false;
        }

        return FetchInput(world, cold, inv, at, site, m, unloaded: false, RunningJobReach(cold));
    }

    /// <summary>
    /// What an operator does before walking to its machine: sets out for an input's source first (<see cref="FetchBeforeWalk"/>), or ends the
    /// operating instead of walking there empty-handed (<see cref="ArrivesEmptyHanded"/>: another operator started this tick claimed the last unit
    /// at the source). True when it does either.
    /// </summary>
    bool SetsOutFirst(World world, int slot, CharacterCold cold, Vector3 at, BuildSite site, Machine m, bool autoHaul)
    {
        if (FetchBeforeWalk(world, cold, at, site, m, autoHaul)) return true;
        if (!ArrivesEmptyHanded(world, site, m, cold, autoHaul)) return false;

        End(world, slot);
        return true;
    }

    /// <summary>
    /// The fill finder's walk (<see cref="Machine.FillOrder"/>): the first input in list order with a source decides, of the empty ones or, for a
    /// "Hauling to" hauler (<see cref="HaulsTo"/>) at a machine with none empty, of those with room. An operator fetches only for an empty one
    /// (docs/game/buildings-production.md "Hauling"), and none for a farm whose crop is due (<see cref="Machine.CropDue"/>): he harvests or clears
    /// it first. Without room for a unit of it, carried output goes to a storage first (unless <paramref name="unloaded"/>:
    /// <see cref="StartHaul"/> tried that) so the fetch picks something up instead of looping empty-handed. True when the character set off.
    /// </summary>
    bool FetchInput(World world, CharacterCold cold, Inventory inv, Vector3 at, BuildSite site, Machine m, bool unloaded,
        Player.HaulReach? reach = null)
    {
        bool fills = HaulsTo(cold);
        if (!fills && m.CropDue) return false;

        bool unstocked = !fills || m.HasUnstockedInput;
        foreach (var input in m.Inputs)
        {
            if (!Refills(input, unstocked) || NearestSource(world, site, input.Item, cold, reach) is not { } from) continue;
            if (CanFit(inv, input.Item)) return Fetch(world, cold, from, input.Item);
            if (unloaded) continue;

            unloaded = true;
            if (OutputStorage(world, site, m, cold, at, reach) is { } into) return Go(cold, into, null);
        }

        return false;
    }

    /// <summary>
    /// Whether a fetch for <paramref name="input"/> is one of the fill finder's (<see cref="Machine.InFillOrder"/>) that the fill then puts in
    /// (<see cref="PutCarried"/>): an input that draws its item and, when not <paramref name="unstocked"/>, has room beside its leftovers.
    /// </summary>
    static bool Refills(InputSlot input, bool unstocked) =>
        input.Rate > 0 && Machine.InFillOrder(input, unstocked) && (unstocked || input.FillRoom > 0);

    /// <summary>
    /// Whether one unit of <paramref name="record"/> fits in <paramref name="inv"/> (main grid or worn backpack, state 82).
    /// </summary>
    bool CanFit(Inventory inv, string record) => _items.Create(record, 1) is { } unit && inv.HasRoomFor(unit);

    /// <summary>
    /// A storage or machine that takes something <paramref name="cold"/> carries of what <paramref name="m"/> makes: with <paramref name="taken"/>
    /// that item, which it has just taken out of the machine; else the machine's current output (<see cref="IsOutput"/>), else a material
    /// (<see cref="IsDitchable"/>) the machine can make. The original's finder looks for a storage for these with the machine as its target
    /// (<c>FUN_1405a59a0</c>, <b>Verified</b>), and for the bench's leftovers and materials the machine does not make, left out here (engine
    /// choice); a repair kit or a weapon the player gave the operator starts no trip while the bench makes something else (#3291). Null when nothing
    /// of it fits any target.
    /// </summary>
    string? OutputStorage(World world, BuildSite site, Machine m, CharacterCold cold, Vector3? at = null, Player.HaulReach? reach = null,
        string? taken = null)
    {
        if (cold.Inventory is not { } inv) return null;

        // One walk, as an operator at a full bench asks this on every step it stands there; the output wins wherever it lies in the inventory.
        string? material = null;
        ItemInstance? failedOutput = null;
        ItemInstance? failedMaterial = null;
        bool fed = false;
        foreach (var item in inv.Searched(carriedBags: false))
        {
            bool ditched = taken is null && material is null && IsDitchable(item, ref fed);
            if ((IsLoose(item) || IsBackLoad(cold, item)) && (taken is null ? IsOutput(m, item.Record) : item.Record == taken))
            {
                if (failedOutput is not null && Inventory.SameStack(failedOutput, item)) continue;
                if (StorageFor(world, site, item, cold, at, reach) is { } into) return into;

                failedOutput = item;
            }
            else if (ditched && IsCarriedMade(item, m))
            {
                if (failedMaterial is not null && Inventory.SameStack(failedMaterial, item)) continue;

                material = StorageFor(world, site, item, cold, at, reach);
                if (material is null) failedMaterial = item;
            }
        }

        return material;
    }

    /// <summary>
    /// Puts the carried items the machine's inputs take into them, up to each input's room; with <paramref name="madeBy"/> only what that machine
    /// makes (a haul trip's delivery). True when something moved.
    /// </summary>
    static bool PutCarried(Inventory inv, Machine m, Machine? madeBy = null)
    {
        bool changed = false;
        foreach (var input in m.Inputs)
        {
            int room = input.FillRoom;
            if (room <= 0 || madeBy is not null && !Makes(madeBy, input.Item)) continue;
            foreach (var item in Carried(inv, input.Item).ToList())
            {
                int n = Math.Min(room, item.Quantity);
                input.Count += n;
                room -= n;
                item.Quantity -= n;
                if (item.Quantity == 0) inv.Remove(item);
                changed = true;
                if (room == 0) break;
            }
        }

        return changed;
    }

    /// <summary>
    /// Row 152's desire x finder (<c>FUN_14060fd80</c>, <b>Verified</b>): AI slot 21's desire (<see cref="Ai.RowDesires"/>; 1 in a world without the AI
    /// system), when above 0, times <see cref="AutoHaulFinder"/>. The order step pops a 152 order and the job pass skips a 152 job at 0 or less
    /// (docs/game/ai-tasks.md "Finished tests", "Perma-jobs").
    /// </summary>
    internal float AutoHaulScore(World world, int slot, CharacterCold cold, string site, Player.HaulReach? reach = null)
    {
        float desire = world.SystemOf<Ai.AiSystem>() is { } ai ? ai.Rows.ForSite(world, slot, TaskType.OperateAutomaticMachinery, site) : 1;

        return desire > 0 ? desire * AutoHaulFinder(world, cold, site, reach) : desire;
    }

    /// <summary>
    /// Row 152's finder (the ditch finder <c>FUN_1405a59a0</c> through the stub <c>FUN_1405a70a0</c>, <b>Verified</b>), which weighs the 152 order's
    /// desire: 1 when a storage or machine of the character's takes the machine's output item (<see cref="StorageFor"/>) and the output holds some or
    /// the character carries some; else 0, so always 0 at a machine with no output (a fuel generator) (docs/game/ai-tasks.md "Finished tests").
    /// Narrower than the original's, which also counts the carried materials (<see cref="IsDitchable"/>).
    /// </summary>
    internal float AutoHaulFinder(World world, CharacterCold cold, string siteId, Player.HaulReach? reach = null)
    {
        if (Site(world, siteId) is not { Complete: true } site || world.Machines.Find(siteId) is not { Output: { } output } m) return 0;
        if (output.Count == 0 && !CarriesOutputOf(cold, m)) return 0;
        if (_items.Create(output.Recipe.Item, 1) is not { } one) return 0;

        return StorageFor(world, site, one, cold, reach: reach) is not null ? 1 : 0;
    }

    /// <summary>
    /// Starts a haul trip to <paramref name="storage"/>, fetching <paramref name="fetch"/> (null: delivering); always true.
    /// </summary>
    static bool Go(CharacterCold cold, string storage, string? fetch)
    {
        cold.HaulSite = storage;
        cold.HaulFetch = fetch;
        return true;
    }

    /// <summary>
    /// Starts a fetch of <paramref name="record"/> at <paramref name="source"/> and claims there the units it will take (<see cref="TripClaim"/>);
    /// always true.
    /// </summary>
    bool Fetch(World world, CharacterCold cold, string source, string record)
    {
        Go(cold, source, record);
        AddClaim(source, record, TripClaim(world, cold));
        return true;
    }

    /// <summary>
    /// Counts the fetch trips under way again (<see cref="_fetchClaims"/>), each operator's claim (<see cref="TripClaim"/>), in slot order.
    /// </summary>
    void CountClaims(World world)
    {
        _fetchClaims.Clear();
        var table = world.Characters;
        foreach (int i in table.TaskSlots(CharacterTask.Operate))
        {
            if (table.Cold(i) is { HaulSite: { } site, HaulFetch: { } record } cold) AddClaim(site, record, TripClaim(world, cold));
        }
    }

    /// <summary>
    /// Takes the claim of <paramref name="cold"/>'s fetch off its source as the fetch ends there.
    /// </summary>
    void Unclaim(World world, CharacterCold cold)
    {
        if (cold is { HaulSite: { } site, HaulFetch: { } record }) AddClaim(site, record, -TripClaim(world, cold));
    }

    /// <summary>
    /// Adds <paramref name="units"/> (negative: takes them off) to the claims on <paramref name="record"/> at <paramref name="site"/>.
    /// </summary>
    void AddClaim(string site, string record, int units)
    {
        if (units == 0) return;

        var key = (site, record);
        int left = _fetchClaims.GetValueOrDefault(key) + units;
        if (left > 0) _fetchClaims[key] = left;
        else _fetchClaims.Remove(key);
    }

    /// <summary>
    /// The units <paramref name="cold"/>'s fetch under way will take: what its machine's inputs have room for (<see cref="FetchAt"/>'s take), for an
    /// operator's own fetch (<see cref="Claims"/>); none for any other trip.
    /// </summary>
    int TripClaim(World world, CharacterCold cold) =>
        cold is { HaulFetch: { } record, OperateSite: { } id } && world.Machines.Find(id) is { } m && Claims(cold, m) ? InputRoom(m, record) : 0;

    /// <summary>
    /// Whether <paramref name="cold"/>'s fetches for <paramref name="m"/> claim their units and go by the others' claims: an operator's fetch with
    /// AutoHaul for a machine worked by hand (engine choice, as that fetch is: with several farms on one well, every farmer went for the same
    /// water, all but the first found the well empty and walked back to a dry farm empty-handed). The original's own fetches (a "Hauling to"
    /// hauler's, <see cref="HaulsTo"/>, and row 152's at an automatic machine) neither claim nor go by claims.
    /// </summary>
    static bool Claims(CharacterCold cold, Machine m) => !HaulsTo(cold) && !m.Data.IsAutomatic;

    /// <summary>
    /// The units of <paramref name="record"/> at <paramref name="site"/> that fetches under way other than <paramref name="fetcher"/>'s own will take.
    /// </summary>
    int Claimed(World world, string site, string record, CharacterCold fetcher)
    {
        int claims = _fetchClaims.GetValueOrDefault((site, record));
        if (fetcher.HaulSite == site && fetcher.HaulFetch == record) claims -= TripClaim(world, fetcher);

        return claims;
    }

    /// <summary>
    /// At the storage, where the character stands at <paramref name="at"/>: puts the carried output in (a machine target: into its inputs,
    /// <see cref="PutCarried"/>), or fetches (a "Hauling to" hauler, <see cref="HaulsTo"/>, and any at an automatic machine as an NPC worker's fetch
    /// does, <see cref="FetchTownWants"/>; an operator what it went for, <see cref="FetchAt"/>); then the trip ends. A delivery the target had too
    /// little room for goes straight on to the next storage or machine that takes the rest (<see cref="OutputStorage"/>), as row 87's <c>!89</c>
    /// keeps an operator from its machine <paramref name="machine"/> at <paramref name="site"/> while it carries the machine's output and a storage
    /// takes it (docs/game/buildings-production.md "State evaluators").
    /// </summary>
    bool HaulAt(World world, CharacterCold cold, Vector3 at, BuildSite site, Machine machine, Machine store)
    {
        var inv = cold.Inventory;
        bool delivered = false;
        bool empty = false;
        Unclaim(world, cold);
        if (inv is not null && cold.HaulFetch is { } want)
        {
            if (machine.Data.IsAutomatic || HaulsTo(cold)) FetchTownWants(world, cold, at, machine, store, want, inv);
            else
            {
                FetchAt(world, cold, machine, store, want, inv);
                empty = !CarriesLoose(inv, want);
            }
        }
        else if (inv is not null && store.Storage is null) delivered = PutCarried(inv, store, machine);
        else if (inv is not null && store.Storage is { } into)
        {
            foreach (var item in CarriedMade(cold, inv, machine).ToList())
            {
                if (!Keeps(store, item)) continue;
                bool onBack = IsBackLoad(cold, item);
                inv.Remove(item);
                int before = item.Quantity;
                bool all = into.Add(item);
                delivered |= all || item.Quantity < before;
                if (all)
                {
                    if (onBack) Assembly?.RefreshEquipment(cold);
                    continue;
                }

                // What the storage has no room for stays with the character.
                if (!KeepLoad(cold, inv, item, onBack)) world.GroundItems.Drop(item, store.Position, 0);
                break;
            }
        }

        cold.HaulSite = null;
        cold.HaulFetch = null;
        world.Machines.Touch();
        if (delivered && OutputStorage(world, site, machine, cold, at, RunningJobReach(cold)) is { } next) Go(cold, next, null);
        return empty;
    }

    /// <summary>
    /// An operator whose fetch came up empty (another took it first, or its machine's input filled meanwhile) sets out from where it stands for the
    /// next source of an empty input; with none, and no other work at its machine (<see cref="ArrivesEmptyHanded"/>), the job ends there. Engine
    /// choice, as the fetch is: walking back to the machine empty-handed only sent it out again.
    /// </summary>
    void FetchElsewhere(World world, int slot, CharacterCold cold, Vector3 at, BuildSite site, Machine m)
    {
        if (cold.Inventory is { } inv && FetchInput(world, cold, inv, at, site, m, unloaded: true, RunningJobReach(cold))) return;
        if (ArrivesEmptyHanded(world, site, m, cold, autoHaul: false)) End(world, slot);
    }

    /// <summary>
    /// Whether an operator on a job walking to <paramref name="m"/> would only find there an empty input it cannot fill: with AutoHaul, an input
    /// is empty, and the machine has no work for it (<see cref="NoWork"/>: it carries none of the item and no source has any unclaimed). Not for
    /// row 152 or a "Hauling to" hauler, whose trips are their jobs' own, nor for a player's order, which walks there as the original's does.
    /// </summary>
    bool ArrivesEmptyHanded(World world, BuildSite site, Machine m, CharacterCold cold, bool autoHaul) =>
        Settings.AutoHaul && !autoHaul && cold.Running is not { Source: TaskSource.Order } && Claims(cold, m) && m.HasEmptyInputs
            && NoWork(world, site, m, cold, RunningJobReach(cold)) is not null;

    /// <summary>
    /// Whether <paramref name="cold"/>, on its way to <paramref name="target"/>, puts <paramref name="item"/> in there if it has room: a hauler what
    /// its job takes there (<see cref="HaulStep"/>), an operator what its machine makes (<see cref="HaulAt"/>). The rest of the bag stays with it.
    /// </summary>
    internal static bool Brings(World world, CharacterCold cold, Machine target, ItemInstance item)
    {
        bool taken = target.Storage is not null ? Keeps(target, item)
            : Array.Exists(target.Inputs, input => input.Takes(item.Record));
        if (!taken) return false;

        if (cold.HaulTo is not null) return Ditching(cold) || HaulWants(world, target, item);

        return cold.OperateSite is { } site && world.Machines.Find(site) is { } machine && Makes(machine, item.Record);
    }

    /// <summary>
    /// An operator's Auto haul fetch: the record it went for (<paramref name="want"/>), out of a storage's main grid, a producer's output (a
    /// well) or a bench's listed items (<see cref="RidOf"/>), up to the room the machine's inputs of it have. Engine choice (docs/game/
    /// buildings-production.md "Hauling"): the original's take (<see cref="FetchTownWants"/>) hands over another record than the one looked for
    /// whenever the storage lists one the town wants first (#1230).
    /// </summary>
    void FetchAt(World world, CharacterCold cold, Machine machine, Machine store, string want, Inventory inv)
    {
        int room = InputRoom(machine, want);
        if (room <= 0) return;

        if (store.Data.IsStorage)
        {
            if (store.Storage is { } storage) TakeStored(storage, inv, want, room);
            return;
        }

        if (store.Craft is not null && RidOf(store).Find(e => e.Item == want) is { Item: not null } entry)
        {
            TakeListed(world, cold, inv, store, entry.Slot, want, room);
            return;
        }

        TakeOutput(store, want, room, inv);
    }

    /// <summary>
    /// A "Hauling to" (124) hauler's fetch for any machine it fills, an automatic one or one worked by hand (row 92 before 94,
    /// <c>Task_EmptyMachine</c> with flag 0, which does not ask the machine the fetch is for, <see cref="FillDemand"/>, <b>Verified</b>): out of a
    /// producer's output (a well) what the town wants of it (<see cref="FillDemand.Count"/>), out of a bench its list's take
    /// (<see cref="TakeWanted"/>), else the storage's first record the town wants, up to that count; not bounded by the machine's room, so what is
    /// left over fills the hauler's next machines. Engine choice: for a <paramref name="machine"/> worked by hand a storage gives the record
    /// the trip is for, where the original's can hand over another one, trip after trip, until the pack has no room for the right one (#1230).
    /// </summary>
    void FetchTownWants(World world, CharacterCold cold, Vector3 at, Machine machine, Machine store, string want, Inventory inv)
    {
        if (store.Data.IsStorage)
        {
            string? only = machine.Data.IsAutomatic ? null : want;
            if (store.Storage is { } storage) FillDemand.TakeStored(world, _towns, cold, at, storage, store.Site, store.Data.Id, inv, only);
            return;
        }

        if (store.Craft is not null)
        {
            TakeWanted(world, cold, inv, at, store, RidOf(store));
            return;
        }

        if (store.Output?.Recipe.Item != want || _items.Create(want, 1) is not { } unit) return;

        TakeOutput(store, want, FillDemand.Count(world, _towns, cold, at, unit, store.Site, store.Data.Id), inv);
    }

    /// <summary>
    /// The units of <paramref name="record"/> the operator's fill would put into the machine's inputs (<see cref="InputSlot.FillRoom"/>).
    /// </summary>
    static int InputRoom(Machine m, string record)
    {
        int room = 0;
        foreach (var input in m.Inputs)
        {
            if (input.Item == record) room += input.FillRoom;
        }

        return room;
    }

    /// <summary>
    /// How many of the <paramref name="available"/> units (stacks of one record) a player's row 92 takes out of <paramref name="source"/> at
    /// <paramref name="from"/> for the storage or machine <paramref name="target"/> it carries them to (<c>Task_EmptyMachine</c>'s slot 5,
    /// <see cref="FillDemand"/>): for a storage <see cref="StorageLoad"/> of them, as the original's count returns 5 at the first storage of its candidates
    /// that takes the item, and the target is one of them; for a machine its inputs' room for the item, or what the town wants
    /// (<see cref="FillDemand.Count"/>) when that is more; with <see cref="World.FullHaulLoads"/> never more than the storages and machines it may
    /// go on to have room for (<see cref="RoomWithin"/>).
    /// </summary>
    int TakeCount(World world, CharacterCold cold, Vector3 at, BuildSite from, Machine source, List<ItemInstance> available, string target,
        Player.HaulReach? reach)
    {
        if (world.Machines.Find(target) is not { } into || available is not [var unit, ..]) return 0;
        if (into.Data.IsStorage) return StorageLoad(world, into, cold, available);

        int town = FillDemand.Count(world, _towns, cold, at, unit, source.Site, source.Data.Id);
        int wanted = Math.Max(town, InputRoom(into, unit.Record));
        return world.FullHaulLoads ? RoomWithin(world, from, at, cold, unit, wanted, reach) : wanted;
    }

    /// <summary>
    /// The units of <paramref name="unit"/>'s record, up to <paramref name="wanted"/>, that the targets of <see cref="StorageFor"/> together have
    /// room for beside the loads on their way.
    /// </summary>
    int RoomWithin(World world, BuildSite from, Vector3 at, CharacterCold by, ItemInstance unit, int wanted, Player.HaulReach? overrideReach)
    {
        string? own = world.Machines.Find(from.Id)?.Data.Id;
        var reach = world.Players.StoreReachOf(world, by, overrideReach);
        int room = 0;
        foreach (var s in PutTargetsNear(world, at, by, reach))
        {
            if (room >= wanted) break;
            if (PutSite(world, from, s, by, reach) is not { } site || !InFinderRange(site.Position, at) || !TakesOutput(s, own, unit)) continue;
            if (world.StorageRank(by, s.Site, StorageUse.Put, unit.Record) == StoragePriority.Forbidden) continue;

            room += s.Data.IsStorage
                ? RoomFor(world, s, by, Units(unit.Record, wanted - room))
                : Math.Max(0, InputRoom(s, unit.Record) - Claimed(world, s, by, unit.Record));
        }

        return Math.Min(room, wanted);
    }

    /// <summary>
    /// How many of the <paramref name="available"/> units <paramref name="by"/>, a player's worker, carries to the storage <paramref name="store"/>:
    /// the original's 5 (<see cref="FillDemand.ElsewhereCount"/>); with <see cref="World.FullHaulLoads"/> (Meitou) as many as the storage has room
    /// for (<see cref="RoomFor"/>), so none is left over. The carrier's own room bounds the take (<see cref="Placed(Inventory, ItemInstance)"/>).
    /// </summary>
    int StorageLoad(World world, Machine store, CharacterCold by, List<ItemInstance> available) =>
        world.FullHaulLoads ? RoomFor(world, store, by, available) : FillDemand.ElsewhereCount;

    /// <summary>
    /// How many of the <paramref name="available"/> units, in their order, the storage <paramref name="store"/> has room for beside the loads
    /// others are bringing it (<see cref="HaulClaims"/>).
    /// </summary>
    int RoomFor(World world, Machine store, CharacterCold by, List<ItemInstance> available)
    {
        if (store.Storage is null) return 0;

        var grid = GridWithLoads(store, _claims.Loads(world, store, by));
        int room = 0;
        foreach (var stack in available)
        {
            int placed = Placed(grid, stack.Copy());
            room += placed;
            if (placed < stack.Quantity) break;
        }

        return room;
    }

    /// <summary>
    /// Whether <paramref name="store"/>, which has room for some of <paramref name="item"/>, still has it once the loads others are bringing it
    /// have arrived (<see cref="HaulClaims"/>). The job checks and the takes both ask this, so a job does not start for a take that moves nothing.
    /// </summary>
    bool RoomLeft(World world, Machine store, ItemInstance item, CharacterCold by)
    {
        if (!store.Data.IsStorage && !store.Data.IsFurnace) return InputRoom(store, item.Record) > Claimed(world, store, by, item.Record);
        var loads = _claims.Loads(world, store, by);
        if (loads.Count == 0) return true;

        return Fits(GridWithLoads(store, loads), item);
    }

    /// <summary>
    /// A copy of a storage's grid with <paramref name="loads"/> put in.
    /// </summary>
    static Inventory GridWithLoads(Machine store, IReadOnlyList<ItemInstance> loads)
    {
        var grid = store.Storage!.Copy();
        foreach (var load in loads) grid.Add(load.Copy());

        return grid;
    }

    /// <summary>
    /// The units of <paramref name="record"/> others are bringing to <paramref name="store"/>.
    /// </summary>
    int Claimed(World world, Machine store, CharacterCold by, string record)
    {
        int claimed = 0;
        foreach (var load in _claims.Loads(world, store, by))
        {
            if (load.Record == record) claimed += load.Quantity;
        }

        return claimed;
    }

    /// <summary>
    /// <paramref name="count"/> units of <paramref name="record"/> as a producer hands them out; none for an unknown record.
    /// </summary>
    List<ItemInstance> Units(string record, int count) => _items.Create(record, count) is { } units ? [units] : [];

    /// <summary>
    /// The units of <paramref name="item"/> a bench hands out from <paramref name="slot"/>'s leftovers, or with none its finished stacks of it, in
    /// the order <see cref="TakeListed"/> takes them.
    /// </summary>
    List<ItemInstance> Listed(Machine m, InputSlot? slot, string item) => slot is not null
        ? Units(item, slot.Strays.Where(s => s.Item == item).Sum(s => s.Count))
        : m.Craft?.Done.FindAll(d => d.Record == item) ?? [];

    /// <summary>
    /// The units of <paramref name="record"/> among a bench's finished items.
    /// </summary>
    static int DoneCount(CraftState craft, string record)
    {
        int count = 0;
        foreach (var done in craft.Done)
        {
            if (done.Record == record) count += done.Quantity;
        }

        return count;
    }

    /// <summary>
    /// Takes up to <paramref name="limit"/> units of <paramref name="want"/> out of a producer's output into <paramref name="inv"/>.
    /// </summary>
    void TakeOutput(Machine store, string want, int limit, Inventory inv)
    {
        if (store.Output is not { } from || from.Recipe.Item != want) return;

        int take = Math.Min(limit, from.Count);
        if (take > 0 && _items.Create(want, take) is { } made) from.Count -= Placed(inv, made);
    }

    /// <summary>
    /// Puts an item into an inventory; the units placed (<see cref="Inventory.Add"/> leaves the quantity as it was when all fit).
    /// </summary>
    internal static int Placed(Inventory into, ItemInstance item)
    {
        int before = item.Quantity;
        return into.Add(item) ? before : before - item.Quantity;
    }

    /// <summary>
    /// Whether the storage <paramref name="store"/> takes <paramref name="item"/> from a hauler
    /// (<see cref="Data.Gameplay.Construction.MachineData.Accepts(string, FcsRecordType)"/>) and may keep it and what it holds
    /// (<see cref="InventoryCommands.KeptIn"/>: a bag holding an item a mod keeps out stays out too).
    /// </summary>
    internal static bool Keeps(Machine store, ItemInstance item) =>
        store.Data.Accepts(item.Record, item.Type) && InventoryCommands.KeptIn(store.Data.Id, item);

    /// <summary>
    /// <see cref="Placed(Inventory, ItemInstance)"/> for a right click's take out of a machine: with <paramref name="bagFirst"/> (the bag window
    /// open) the units go into the worn bag first, as the original's move into a character does (<c>FUN_14070dcd0</c>; a container holding items
    /// never, <see cref="InventoryCommands.FitsInBag"/>), what is left as <see cref="Inventory.Add"/> places it (#1481);
    /// <paramref name="mainShut"/> for a live animal, whose own grid takes nothing (<see cref="InventoryCommands.MainClosed"/>, #3633).
    /// </summary>
    internal static int Placed(Inventory into, ItemInstance item, bool bagFirst, bool mainShut)
    {
        int before = item.Quantity;
        var bag = bagFirst && InventoryCommands.FitsInBag(item, into.Backpack) ? into.Backpack?.Contents : null;
        if (bag is not null && bag.AddTo("backpack_content", item)) return before;

        return into.Add(item, mainShut) ? before : before - item.Quantity;
    }

    /// <summary>
    /// A fetch's take at a storage, the player's haul and an NPC worker's (<see cref="Kidnap.TownDutySystem"/>): up to <paramref name="room"/> units
    /// of <paramref name="want"/> out of the storage's main grid into <paramref name="into"/>, what finds no room going back; the units moved.
    /// </summary>
    internal static int TakeStored(Inventory storage, Inventory into, string want, int room)
    {
        int moved = 0;
        foreach (var item in storage.Items.Where(i => i.Record == want && i.Section == "main").ToList())
        {
            if (room <= 0) break;

            int n = Math.Min(room, item.Quantity);
            var moving = n == item.Quantity ? item : item.WithQuantity(n);
            if (ReferenceEquals(moving, item)) storage.Items.Remove(item);
            else item.Quantity -= n;

            // What the character has no room for goes back.
            int placed = Placed(into, moving);
            if (placed < n) storage.Add(moving);

            room -= placed;
            moved += placed;
            if (placed == 0) break;
        }

        return moved;
    }

    /// <summary>
    /// The loose stacks of an ITEM in a character's main grid and backpack.
    /// </summary>
    static IEnumerable<ItemInstance> Carried(Inventory inv, string record) =>
        inv.Searched(carriedBags: false).Where(i => IsCarried(i, record));

    /// <summary>
    /// Whether a character carries a loose stack of an ITEM (<see cref="Carried"/>) in its main grid or backpack.
    /// </summary>
    static bool CarriesLoose(Inventory inv, string record)
    {
        foreach (var i in inv.Searched(carriedBags: false))
        {
            if (IsCarried(i, record)) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether <paramref name="i"/> is a loose stack of <paramref name="record"/> of a character's main grid or backpack (<see cref="IsLoose"/>).
    /// </summary>
    static bool IsCarried(ItemInstance i, string record) => i.Record == record && IsLoose(i);

    /// <summary>
    /// Whether <paramref name="i"/> is a loose stack of a character's main grid or backpack: not locked on and no container.
    /// </summary>
    internal static bool IsLoose(ItemInstance i) => InGrid(i) && i.Contents is null;

    /// <summary>
    /// Whether <paramref name="i"/> lies in a character's main grid or backpack and is not locked on, a backpack in it whatever that holds.
    /// </summary>
    internal static bool InGrid(ItemInstance i) => InventoryCommands.IsGridSection(i.Section) && !i.LockedOn;

    /// <summary>
    /// Whether <paramref name="i"/> is the weapon <paramref name="cold"/> took on its back to carry it to a storage
    /// (<see cref="CharacterCold.BackLoad"/>). The original's weapon storage takes any weapon on the back with the unworn ones
    /// (<c>FUN_140343780</c>, <b>Verified</b>), the character's own too; here that one stays on it (engine choice).
    /// </summary>
    static bool IsBackLoad(CharacterCold cold, ItemInstance i) => i.Section == "back" && !i.LockedOn && cold.BackLoad == (i.Record, i.Y);

    /// <summary>
    /// Whether <paramref name="i"/> is a weapon wider than the main grid of <paramref name="inv"/>, such as a Polearm.
    /// </summary>
    static bool IsWide(Inventory inv, ItemInstance i) => i.Type == FcsRecordType.Weapon && i.Width > inv.Width;

    /// <summary>
    /// Whether <paramref name="cold"/> has room to carry <paramref name="unit"/> to a storage: in a grid
    /// (<see cref="Inventory.HasRoomFor(ItemInstance)"/>), or a weapon too wide for the main one on its free back, one at a time (engine choice). The
    /// original's room test and its give (<c>FUN_14074afa0</c>, <c>FUN_14074bd20</c>, <b>Verified</b>) go over the weapon slots too, so its smith
    /// carries a Polearm away without a backpack (#4450).
    /// </summary>
    static bool CanCarry(CharacterCold cold, Inventory inv, ItemInstance unit) =>
        inv.HasRoomFor(unit)
            || cold.BackLoad is null && IsWide(inv, unit) && InventoryCommands.HasRoomFor(inv, unit, bagFirst: false, cold);

    /// <summary>
    /// Gives <paramref name="cold"/> a <paramref name="unit"/> to carry where <see cref="CanCarry"/> finds room for it. False: there is none.
    /// </summary>
    bool TakeUp(CharacterCold cold, Inventory inv, ItemInstance unit) =>
        inv.HasRoomFor(unit) ? inv.Add(unit) : cold.BackLoad is null && LoadBack(cold, inv, unit);

    /// <summary>
    /// Has <paramref name="cold"/> carry a weapon too wide for the main grid (<see cref="IsWide"/>) on its free back
    /// (<see cref="CharacterCold.BackLoad"/>). False: another item, or no room.
    /// </summary>
    bool LoadBack(CharacterCold cold, Inventory inv, ItemInstance unit)
    {
        if (!PutOnBack(cold, inv, unit)) return false;

        cold.BackLoad = (unit.Record, unit.Y);
        return true;
    }

    /// <summary>
    /// Puts a weapon too wide for the main grid (<see cref="IsWide"/>) on the free back of <paramref name="cold"/>. False: another item, or no room.
    /// </summary>
    bool PutOnBack(CharacterCold cold, Inventory inv, ItemInstance unit)
    {
        if (!IsWide(inv, unit) || !InventoryCommands.TryEquip(inv, unit, cold)) return false;

        Assembly?.RefreshEquipment(cold);
        return true;
    }

    /// <summary>
    /// Gives a character back an <paramref name="item"/> the storage had no room for: on its back with <paramref name="onBack"/>, else into its
    /// grids. False: it found no room there.
    /// </summary>
    bool KeepLoad(CharacterCold cold, Inventory inv, ItemInstance item, bool onBack) => onBack ? LoadBack(cold, inv, item) : inv.Add(item);

    /// <summary>
    /// The loose stacks in a character's main grid and backpack, and the load on its back (<see cref="IsBackLoad"/>), of what machine
    /// <paramref name="m"/> makes (<see cref="Makes"/>).
    /// </summary>
    static IEnumerable<ItemInstance> CarriedMade(CharacterCold cold, Inventory inv, Machine m) =>
        inv.Searched(carriedBags: false).Where(i => IsCarriedMade(i, m) || IsBackLoad(cold, i) && Makes(m, i.Record));

    /// <summary>
    /// Whether <paramref name="i"/> is a loose stack (<see cref="IsLoose"/>) of what machine <paramref name="m"/> makes (<see cref="Makes"/>).
    /// </summary>
    static bool IsCarriedMade(ItemInstance i, Machine m) => IsLoose(i) && Makes(m, i.Record);

    /// <summary>
    /// Whether machine <paramref name="m"/> makes <paramref name="record"/>: its output's item, or one of its bench's crafts.
    /// </summary>
    static bool Makes(Machine m, string record)
    {
        if (m.Output?.Recipe.Item == record) return true;
        if (m.Data.Craft is not { } craft) return false;

        foreach (var o in craft.Options)
        {
            if (o.Item == record) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether <paramref name="record"/> is what machine <paramref name="m"/> puts out now: its output's item, or at a bench the item of its first
    /// craft (<c>CraftingBuilding</c> slot <c>0x550</c> <c>FUN_1402b5610</c>, <b>Verified</b>) or its first finished item (<see cref="RidOf"/>).
    /// </summary>
    static bool IsOutput(Machine m, string record)
    {
        if (m.Output?.Recipe.Item == record) return true;
        if (m.Craft is not { } craft) return false;

        return craft.NextCraft?.Option.Item == record || craft.Done is [var done, ..] && done.Record == record;
    }

    /// <summary>
    /// Whether a bench's output takes no more of its first craft (<see cref="OutputFull"/>).
    /// </summary>
    static bool CraftFull(CraftState state) => state.NextCraft is { } next && OutputFull(state, next.Option);

    /// <summary>
    /// A bench's <c>CraftingBuilding::getItemsWeWantRidOf</c> (<c>FUN_1402b5450</c>, <b>Verified</b>): its output's first finished item, then each
    /// section's first item of another record than its ingredient (a leftover, <see cref="InputSlot.Strays"/>; any item of an unused section),
    /// each with the section it lies in (null: the output).
    /// </summary>
    static List<(InputSlot? Slot, string Item)> RidOf(Machine m)
    {
        var listed = new List<(InputSlot? Slot, string Item)>();
        if (m.Craft is { Done: [var first, ..] }) listed.Add((null, first.Record));
        foreach (var input in m.Inputs)
        {
            if (input.Strays is [var stray, ..]) listed.Add((input, stray.Item));
        }

        return listed;
    }

    /// <summary>
    /// Whether a bench is a source of <paramref name="record"/> for the fill finder (<c>FUN_14059d000</c>, <b>Verified</b>): its list
    /// (<see cref="RidOf"/>) names it while its output holds an item (<c>CraftingBuilding</c> slot <c>0x558</c> <c>FUN_1402b5140</c>, the
    /// <c>out</c> section's units), so leftovers alone make no source.
    /// </summary>
    static bool BenchOffers(Machine m, string record)
    {
        if (m.Craft is not { Done: [var first, ..] }) return false;
        if (first.Record == record) return true;

        var inputs = m.Inputs;
        for (int i = 0; i < inputs.Length; i++)
        {
            if (inputs[i].Strays is [var stray, ..] && stray.Item == record) return true;
        }

        return false;
    }

    /// <summary>
    /// An operator's row 92 at its bench while the bench lists a leftover: <see cref="TakeWanted"/> over its whole list. True when any moved.
    /// </summary>
    bool TakeRidOf(World world, CharacterCold cold, Inventory inv, Vector3 at, Machine m)
    {
        var listed = RidOf(m);
        if (!listed.Exists(e => e.Slot is not null)) return false;

        return TakeWanted(world, cold, inv, at, m, listed) > 0;
    }

    /// <summary>
    /// <c>Task_EmptyMachine</c> with flag 0 (row 92, <c>FUN_14033cd10</c>, <b>Verified</b>) at a bench: of its listed records (<see cref="RidOf"/>) the
    /// first the town wants (<see cref="FillDemand.Count"/>) is taken up to that count, else, as at any bench (class 6), 1 of the last the character
    /// has room for; a unit at a time while there is room. With <see cref="World.LeftoverSkipFix"/> (Meitou) a wanted one it has no room for
    /// is passed over, and with none it can take the finished item goes before the leftovers, so the bench gets room; without, the take fails on it
    /// and is planned again the same way, as in the original, so the operator stands at the full bench. Returns the units moved.
    /// </summary>
    int TakeWanted(World world, CharacterCold cold, Inventory inv, Vector3 at, Machine m, List<(InputSlot? Slot, string Item)> listed)
    {
        bool skipped = false;
        foreach (var (slot, item) in listed)
        {
            if (_items.Create(item, 1) is not { } one) continue;

            int wanted = FillDemand.Count(world, _towns, cold, at, one, m.Site, m.Data.Id);
            if (wanted <= 0) continue;
            if (!world.LeftoverSkipFix || inv.HasRoomFor(one)) return TakeListed(world, cold, inv, m, slot, item, wanted);

            skipped = true;
        }

        if (skipped && listed.Find(e => e.Slot is null).Item is { } done && CanFit(inv, done)) return TakeListed(world, cold, inv, m, null, done, 1);

        var last = listed.LastOrDefault(e => CanFit(inv, e.Item));
        return last.Item is null ? 0 : TakeListed(world, cold, inv, m, last.Slot, last.Item, 1);
    }

    /// <summary>
    /// Moves up to <paramref name="count"/> units of <paramref name="item"/> out of a bench a unit at a time while the character has room
    /// (<see cref="TakeUp"/>): from <paramref name="slot"/>'s leftovers, or with none from its finished items (each unit keeps its quality and
    /// model). Returns the units moved.
    /// </summary>
    int TakeListed(World world, CharacterCold cold, Inventory inv, Machine m, InputSlot? slot, string item, int count)
    {
        int moved = 0;
        while (moved < count && NextUnit(m, slot, item) is { } unit && TakeUp(cold, inv, unit))
        {
            if (slot is not null) slot.TakeStray(item, 1);
            else TakeDoneUnit(m.Craft!, item);
            moved++;
        }

        if (moved > 0) world.Machines.Touch();

        return moved;
    }

    /// <summary>
    /// One unit of <paramref name="item"/> as the bench would hand it out from <paramref name="slot"/> (null: its finished items); null with none.
    /// </summary>
    ItemInstance? NextUnit(Machine m, InputSlot? slot, string item)
    {
        if (slot is not null) return slot.Strays.Exists(s => s.Item == item) ? _items.Create(item, 1) : null;

        return m.Craft?.Done.Find(d => d.Record == item) is { } done ? done.WithQuantity(1) : null;
    }

    /// <summary>
    /// Takes one unit off the first finished stack of <paramref name="item"/>, dropping the stack once empty.
    /// </summary>
    static void TakeDoneUnit(CraftState craft, string item)
    {
        if (craft.Done.Find(d => d.Record == item) is not { } done) return;

        done.Quantity--;
        if (done.Quantity <= 0) craft.Done.Remove(done);
    }

    /// <summary>
    /// Whether <paramref name="from"/>'s output holds something <paramref name="store"/> takes and has room for and <paramref name="by"/> has room
    /// to carry: its output slot's item, or while a bench's output holds an item an entry of its list (<see cref="BenchOffers"/>), the take
    /// <see cref="HaulOffer"/> picks.
    /// </summary>
    bool Offers(World world, Machine from, Machine store, CharacterCold by, Inventory inv)
    {
        if (from.Output is { Count: > 0 } output && HaulCarries(world, store, by, inv, _items.Create(output.Recipe.Item, 1))) return true;

        return from.Craft is { Done.Count: > 0 } && HaulOffer(world, from, store, by, inv).Item is not null;
    }

    /// <summary>
    /// The entry of a bench's list (<see cref="RidOf"/>) a "Hauling to" job takes for <paramref name="store"/>: the first it can carry there
    /// (<see cref="HaulCarries"/>); none (a null item) without one.
    /// </summary>
    (InputSlot? Slot, string Item) HaulOffer(World world, Machine from, Machine store, CharacterCold by, Inventory inv) =>
        RidOf(from).Find(e => HaulCarries(world, store, by, inv, NextUnit(from, e.Slot, e.Item)));

    /// <summary>
    /// Whether <paramref name="unit"/> is one <paramref name="store"/> accepts and has room for (<see cref="RoomLeft"/>) and <paramref name="by"/> has
    /// room to carry (<see cref="CanCarry"/>).
    /// </summary>
    bool HaulCarries(World world, Machine store, CharacterCold by, Inventory inv, ItemInstance? unit) =>
        unit is not null && Keeps(store, unit) && store.Storage is { } grid && Fits(grid, unit)
            && CanCarry(by, inv, unit) && RoomLeft(world, store, unit, by);

    /// <summary>
    /// Where <paramref name="site"/>'s output <paramref name="item"/> goes (the per-item storage finder <c>FUN_14059acd0</c>, <b>Verified</b>): the
    /// nearest building <paramref name="by"/> uses within <see cref="InFinderRange"/> whose slot <c>0x4a0</c> takes it (<see cref="TakesOutput"/>),
    /// a storage or a machine, so a miner's stone goes into a stone processor nearer than any storage (#1406). Measured from the operator's spot
    /// <paramref name="at"/>, as the finder measures from the character; without one (a job's look from afar) from the machine.
    /// </summary>
    string? StorageFor(World world, BuildSite site, ItemInstance item, CharacterCold by, Vector3? at = null, Player.HaulReach? reach = null)
    {
        string? own = world.Machines.Find(site.Id)?.Data.Id;
        return NearestStorage(world, site, at ?? site.Position, by, item.Record, s => TakesOutput(s, own, item) && RoomLeft(world, s, item, by), reach);
    }

    /// <summary>
    /// A candidate of the per-item storage finder that takes <paramref name="item"/> (slot <c>0x4a0</c>, <b>Verified</b>): a function 2 storage that
    /// accepts it and has room (<c>StorageBuilding</c>, <c>FUN_1402988c0</c>; a function 13 one fails the finder's vfunc <c>0x2f8</c> cast,
    /// <see cref="MachineData.IsStorageBuilding"/>), or a machine of the finder's mask (<see cref="FillSources.InMask"/>) not of the
    /// served machine's record <paramref name="own"/> (the finder skips that record, vfunc <c>0x18</c>) whose input of it has room
    /// (<see cref="InputTakes"/>).
    /// </summary>
    static bool TakesOutput(Machine m, string? own, ItemInstance item)
    {
        if (!AcceptsOutput(m, own, item)) return false;

        return m.Data.IsStorage ? m.Storage is { } grid && Fits(grid, item) : InputTakes(m, item.Record);
    }

    /// <summary>
    /// <see cref="TakesOutput"/> without the room: whether the storage or machine takes <paramref name="item"/> when it is not full.
    /// </summary>
    static bool AcceptsOutput(Machine m, string? own, ItemInstance item)
    {
        if (!m.IsPutTarget) return false;
        if (m.Data.IsStorage) return m.Storage is not null && Keeps(m, item);

        return m.Data.Id != own && m.Craft is not { NextCraft: null } && Array.Exists(m.Inputs, i => i.Rate > 0 && i.Takes(item.Record));
    }

    /// <summary>
    /// A machine's slot <c>0x4a0</c> (<c>ProductionBuilding::canHaveSomeOfThese</c>, <c>FUN_1402989b0</c>, <b>Verified</b>): its first input of
    /// <paramref name="record"/> holds less than its capacity; a crafting bench's (<c>FUN_140298a80</c>) only while a craft is queued. Meitou's fill
    /// puts nothing into an input that draws nothing (<see cref="InputSlot.FillRoom"/>), so such an input takes nothing here either.
    /// </summary>
    static bool InputTakes(Machine m, string record)
    {
        if (m.Craft is { NextCraft: null }) return false;

        int at = Array.FindIndex(m.Inputs, i => i.Takes(record));
        return at >= 0 && m.Inputs[at].FillRoom > 0;
    }

    /// <summary>
    /// Whether some of an item fits the storage's grid: a stack it may join with room, or a free cell (<see cref="Inventory.HasRoomIn"/>, the
    /// stacking rule the put itself follows, <see cref="Inventory.SameStack"/>), so a storage chosen for an item always takes some of it.
    /// </summary>
    static bool Fits(Inventory storage, ItemInstance item) => storage.HasRoomIn("main", item);

    /// <summary>
    /// Where an input's item is fetched from (the fill finder <c>FUN_14059d9b0</c> -> <c>FUN_14059d000</c>, <b>Verified</b>): the player's nearest
    /// complete function 2 storage holding it in its main grid (the finder's vfunc <c>0x2f8</c> cast drops a function 13 one), else its nearest
    /// machine whose output holds it (a well's water; a bench whose list names it,
    /// <see cref="BenchOffers"/>; the split is the building's
    /// vfunc <c>0x3b0</c>, null for a <c>StorageBuilding</c>), each within <see cref="ConstructionSystem.SourceRangeSquared"/> (3D, inclusive) of
    /// the machine (ties: the lower site id); no building of the machine's own record (vfunc <c>0x18</c>, the record, against the excluded target's).
    /// The finder measures from the character, who stands at the machine when it fetches (#963: a well 3000 or more away was missed). A producer
    /// counts with any of the item in its output, the one the fetcher operates too (the finder has no operator test: a miner with a processor job
    /// above the mine's takes its first stone over, #1652). A storage is taken only when the storage filters let <paramref name="fetcher"/> take the item from it (<see cref="IStorageFilter"/>); of those, the one
    /// of the highest take priority (<see cref="IStoragePriority"/>, engine API), the nearest among equals. Another faction's public storage or
    /// producer only as the fetcher's faction's Haul to storage takes it (<see cref="Player.PlayerRoster.StoreReachOf"/>). For an operator's own
    /// fetch (<see cref="Claims"/>) a storage or producer counts only while it holds more than the other fetches under way there will take
    /// (<see cref="Claimed"/>), unless <paramref name="claimed"/> is false.
    /// </summary>
    string? NearestSource(World world, BuildSite from, string record, CharacterCold fetcher, Player.HaulReach? overrideReach = null,
        bool claimed = true)
    {
        var forMachine = world.Machines.Find(from.Id);
        string? own = forMachine?.Data.Id;
        bool byClaims = claimed && forMachine is not null && Claims(fetcher, forMachine);
        bool Left(Machine m, int units) => !byClaims || units > Claimed(world, m.Site, record, fetcher);
        var reach = world.Players.StoreReachOf(world, fetcher, overrideReach);
        bool Fetchable(BuildSite s, Machine m) => s.Id != from.Id && m.Data.Id != own && InSourceRange(s.Position, from.Position);

        // Reject empty stores and producers before resolving their sites and looking up the tenant and faction permissions.
        bool Holds(Machine m) => m.Data.IsStorageBuilding && m.Storage is { } st && StorageHolds(st, record) && Left(m, StoredUnits(st, record));
        StoragePriority Stored(BuildSite s, Machine m) => Fetchable(s, m)
            ? world.StorageRank(fetcher, s.Id, StorageUse.Take, record)
            : StoragePriority.Forbidden;
        bool OffersItem(Machine m) => !m.Data.IsStorage && (OutputHolds(m, record) && Left(m, m.Output!.Count) || BenchOffers(m, record));
        bool Made(BuildSite s, Machine m) => Fetchable(s, m) && world.Players.MayPick(fetcher, s, reach);

        int owner = world.Players.OfCharacter(fetcher)?.Index ?? -1;
        bool includeOpen = reach.Reach != Player.HaulReach.Private;
        var stores = _storesInReach.WithinFor(world, SiteStamp(world), world.Machines.Stores, from.Position, owner, includeOpen,
            world.Machines.StoresRevision);
        if (BestTarget(world, fetcher, from.Position, stores, Stored, overrideReach, Holds) is { } store) return store;

        var suppliers = _sourcesInReach.WithinFor(world, SiteStamp(world), world.Machines.Suppliers, from.Position, owner, includeOpen,
            world.Machines.SuppliersRevision);
        return NearestSite(world, fetcher, from.Position, float.MaxValue, suppliers, OffersItem, Made);
    }

    /// <summary>
    /// A storage's inventory holding <paramref name="record"/> in its main grid.
    /// </summary>
    internal static bool StorageHolds(Inventory storage, string record)
    {
        foreach (var i in storage.Items)
            if (i.Record == record && i.Quantity > 0 && i.Section == "main") return true;

        return false;
    }

    /// <summary>
    /// The units of <paramref name="record"/> in a storage's main grid.
    /// </summary>
    static int StoredUnits(Inventory storage, string record)
    {
        int units = 0;
        foreach (var i in storage.Items)
            if (i.Record == record && i.Section == "main") units += i.Quantity;

        return units;
    }

    /// <summary>
    /// A producer whose output holds <paramref name="record"/>.
    /// </summary>
    static bool OutputHolds(Machine m, string record) => m.Output is { Count: > 0 } o && o.Recipe.Item == record;

    /// <summary>
    /// The nearest complete building <paramref name="by"/> uses (<see cref="StoresFor"/>) within <see cref="InFinderRange"/> of <paramref name="at"/>,
    /// other than the machine <paramref name="from"/>, that passes <paramref name="ok"/> and the storage filters for putting <paramref name="record"/>
    /// in (<see cref="IStorageFilter"/>; ties: the lower site id); of those, the one of the highest put priority (<see cref="IStoragePriority"/>,
    /// engine API), the nearest among equals. The original's per-item storage finder (<c>FUN_14059acd0</c>) measures from the character (#965: a
    /// storage 3000 or more away was missed). It walks the registry's put targets (<see cref="MachineRegistry.PutTargets"/>), which hold every
    /// machine <paramref name="ok"/> passes (<see cref="TakesOutput"/>).
    /// </summary>
    string? NearestStorage(World world, BuildSite from, Vector3 at, CharacterCold by, string record, Func<Machine, bool> ok,
        Player.HaulReach? overrideReach = null)
    {
        string? best = null;
        float bestGap = float.MaxValue;
        var bestRank = StoragePriority.Forbidden;
        var reach = world.Players.StoreReachOf(world, by, overrideReach);
        var targets = PutTargetsNear(world, at, by, reach);
        for (int k = 0; k < targets.Count; k++)
        {
            var s = targets[k];
            if (PutSite(world, from, s, by, reach) is not { } site) continue;

            float gap = Gap(site.Position, at);
            bool nearer = gap < bestGap || gap == bestGap && string.CompareOrdinal(s.Site, best) < 0;
            if (!nearer && !world.StorageMayOutrank(bestRank)) continue;
            if (!InFinderRange(site.Position, at) || !ok(s)) continue;

            var rank = world.StorageRank(by, s.Site, StorageUse.Put, record);
            if (rank == StoragePriority.Forbidden || rank < bestRank || rank == bestRank && !nearer) continue;

            (best, bestGap, bestRank) = (s.Site, gap, rank);
        }

        return best;
    }

    /// <summary>
    /// The put targets around <paramref name="at"/> that <paramref name="by"/>'s storage picks walk; each one's exact range is still to be tested.
    /// </summary>
    IReadOnlyList<Machine> PutTargetsNear(World world, Vector3 at, CharacterCold by, Player.StoreReach reach) =>
        _putTargetsInReach.WithinFor(world, SiteStamp(world), world.Machines.PutTargets, at, world.Players.OfCharacter(by)?.Index ?? -1,
            reach.Reach != Player.HaulReach.Private, world.Machines.PutTargetsRevision);

    /// <summary>
    /// The site of the put target <paramref name="s"/> when it is complete, one <paramref name="by"/> uses (<see cref="StoresFor"/>) and not the
    /// machine <paramref name="from"/> itself; else null.
    /// </summary>
    BuildSite? PutSite(World world, BuildSite from, Machine s, CharacterCold by, Player.StoreReach reach) =>
        s.Site != from.Id && Site(world, s) is { Complete: true } site && StoresFor(world, by, site, reach) ? site : null;

    /// <summary>
    /// The storage finder's owner test (<see cref="FinderOwns"/>). <b>Engine</b>: also a storage marked for public use that
    /// <paramref name="reach"/> (the faction's Haul to storage, <see cref="Player.PlayerRoster.StoreReachOf"/>) takes.
    /// </summary>
    static bool StoresFor(World world, CharacterCold by, BuildSite storage, Player.StoreReach reach) =>
        reach.TakesPublic(storage) || FinderOwns(world, by, storage.Owner);

    /// <summary>
    /// The storage finder's owner test of a storage or machine alike (<c>FUN_14059acd0</c>, <b>Verified</b>): <paramref name="owner"/> is the
    /// character's own faction, or, for one with a human faction (<c>FUN_140856bc0</c>, <see cref="Player.PlayerRoster.WithWhom"/>), that faction.
    /// Safe in parallel phases.
    /// </summary>
    internal static bool FinderOwns(World world, CharacterCold by, int owner) =>
        owner == by.Faction || world.Players.IsHuman(owner) && world.Players.WithWhom(world, by)?.Index == owner;

    /// <summary>
    /// Whether two points are within the squared 3D distance the original's storage and fill finders take in the default ROAM_FAR range mode
    /// (<see cref="ConstructionSystem.SourceRangeSquared"/>, about 6517; docs/game/buildings-production.md "Material delivery").
    /// </summary>
    static bool InFinderRange(Vector3 a, Vector3 b) => Vector3.DistanceSquared(a, b) < ConstructionSystem.SourceRangeSquared;

    /// <summary>
    /// Whether two points are within the source finder's range (<c>FUN_14059d000</c> keeps a building at the bound: <c>&lt;=</c>).
    /// </summary>
    static bool InSourceRange(Vector3 a, Vector3 b) => Vector3.DistanceSquared(a, b) <= ConstructionSystem.SourceRangeSquared;

    /// <summary>
    /// Applies a storage panel's priority (<see cref="SetStoragePriority"/>) to a complete storage of the player's faction; an unknown level is
    /// ignored.
    /// </summary>
    void SetStoragePriority(World world, SetStoragePriority set)
    {
        if (!Enum.IsDefined(set.Level) || !Enum.IsDefined(set.Use)) return;
        if (world.Machines.Find(set.Site) is not { Data.IsStorage: true, Storage: not null } storage) return;
        if (Site(world, set.Site) is not { Complete: true } site || site.Owner != world.Players.FactionIndexOf(set)) return;

        world.Machines.SetPriority(storage, set.Use, set.Level);
    }

    /// <summary>
    /// Applies a storage panel's shop stock toggle (<see cref="SetStorageShopStock"/>) to a complete storage of the player's faction.
    /// </summary>
    void SetStorageShopStock(World world, SetStorageShopStock set)
    {
        if (world.Machines.Find(set.Site) is not { Data.IsStorage: true, Storage: not null } storage) return;
        if (Site(world, set.Site) is not { Complete: true } site || site.Owner != world.Players.FactionIndexOf(set)) return;

        world.Machines.SetShopStock(storage, set.ShopStock);
    }
}
