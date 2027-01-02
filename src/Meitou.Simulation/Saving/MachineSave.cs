using System.Globalization;
using Meitou.Data.Fcs;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Items;
using Meitou.Simulation.Production;

namespace Meitou.Simulation.Saving;

/// <summary>
/// The machines of the player's buildings in a save (docs/simulation.md "Production"): the production and farm keys of each building's
/// GAMESTATE_BUILDING (docs/game/buildings-production.md "Production", "Farming" and "Power": <c>production amount</c>, <c>resource mult</c>,
/// <c>power on</c>, <c>gets battery</c>, <c>batterycharge</c>, <c>consumption amount-&lt;k&gt;</c>, <c>plant growth</c>, <c>plant death</c>, <c>plant
/// start</c>, <c>plants harvested</c>, <c>save time</c>), and its items in an INVENTORY_STATE named first by the building's instance states
/// (docs/formats/save.md "Machine inventory sections"). The items' sections are the original's: <c>in1</c>, <c>in2</c>, ... for the inputs,
/// <c>out</c> for the output and <c>backpack_content</c> for a storage grid (a furnace's grid <c>in1</c>); an inventory older Meitou wrote numbers its
/// inputs from <c>in0</c> and names its grid <c>main</c>, and is read as such. A loaded farm's plants all take the farm's growth (the harvested ones
/// -10): the stagger between plants is not saved. A clan's building keeps the same keys and items in the clans' sidecar (<see cref="ClanBuildingSave"/>).
/// </summary>
public static class MachineSave
{
    /// <summary>
    /// The suffix of a building's GAMESTATE_BUILDING state id.
    /// </summary>
    const string StateSuffix = "-S23";
    /// <summary>
    /// The suffix of a building's INVENTORY_STATE id.
    /// </summary>
    const string InventorySuffix = "-inventory";

    /// <summary>
    /// The item furnace's input section (<b>Verified</b>, <c>FurnaceBuilding::setupFromData</c>), Meitou's storage grid of a furnace.
    /// </summary>
    const string FurnaceSection = "in1";
    /// <summary>
    /// The section of a building's storage grid (<b>Verified</b>, <c>FUN_140554530</c>: every building with <c>has inventory</c>), Meitou's
    /// <c>main</c>.
    /// </summary>
    const string StorageSection = "backpack_content";
    /// <summary>
    /// The Meitou bool on a player building's INVENTORY_STATE (<c>&lt;id&gt;-inventory</c>) that says its sections are the original's: one Meitou
    /// wrote without it numbers the inputs from <c>in0</c> (the original ignores it: keys are read by name).
    /// </summary>
    public const string OriginalSectionsKey = "meitou original sections";

    /// <summary>
    /// A storage's put and take priorities (<see cref="Machine.PutPriority"/>, <see cref="Machine.TakePriority"/>), ints of its GAMESTATE_BUILDING,
    /// written only when not Normal (a missing key reads as Normal, so the original's saves and Meitou's without a setting stay as they were).
    /// Meitou's keys, not the original's.
    /// </summary>
    public const string PutPriorityKey = "meitou put priority", TakePriorityKey = "meitou take priority";

    /// <summary>
    /// Whether a storage's inventory is available to its owner's shop (<see cref="Machine.ShopStock"/>), a bool of its GAMESTATE_BUILDING written
    /// only when true. Meitou's key, not the original's.
    /// </summary>
    public const string ShopStockKey = "meitou shop stock";

    /// <summary>
    /// The key prefix of a remembered ingredient's string id (followed by its number).
    /// </summary>
    const string PartialSid = "craft partial item sid ";
    /// <summary>
    /// The key prefix of a remembered ingredient's level (followed by its number).
    /// </summary>
    const string PartialVal = "craft partial item val ";

    /// <summary>
    /// Writes every machine into its building's state (after <see cref="BuildingSave.Write"/>), indexing each zone once and running distinct zones in
    /// parallel.
    /// </summary>
    public static void Write(SaveGame game, World world)
    {
        if (world.Machines.Count == 0) return;

        var byZone = new Dictionary<ZoneCoordinate, (SaveZone Zone, List<(BuildSite Site, Machine Machine)> Machines)>();
        var groups = new List<(SaveZone Zone, List<(BuildSite Site, Machine Machine)> Machines)>();
        foreach (var m in world.Machines.All)
        {
            if (world.Buildings.Find(m.Site) is not { } site) continue;
            if (!game.Zones.TryGetValue(TownLookup.FileZoneOf(world, site), out var zone) || zone.BuildingList is null) continue;

            if (!byZone.TryGetValue(zone.Coordinate, out var group))
            {
                group = (zone, []);
                byZone[zone.Coordinate] = group;
                groups.Add(group);
            }

            group.Machines.Add((site, m));
        }

        if (groups.Count == 0) return;

        if (groups.Count == 1)
        {
            WriteZone(groups[0].Zone, groups[0].Machines, world.GameHours);
            return;
        }

        var parentOwners = SavedKit.OwnerNotes;
        var parentFactions = SavedKit.Factions;
        var localOwners = parentOwners is null ? null : new List<(SaveItem Item, StolenMark Mark)>[groups.Count];
        world.ParallelFor(groups.Count, i =>
        {
            var prevOwners = SavedKit.OwnerNotes;
            var prevFactions = SavedKit.Factions;
            var owned = localOwners is null ? null : localOwners[i] = [];
            SavedKit.OwnerNotes = owned;
            SavedKit.Factions = parentFactions;
            try
            {
                WriteZone(groups[i].Zone, groups[i].Machines, world.GameHours);
            }
            finally
            {
                SavedKit.OwnerNotes = prevOwners;
                SavedKit.Factions = prevFactions;
            }
        });

        if (parentOwners is not null && localOwners is not null)
        {
            foreach (var list in localOwners)
                if (list is { Count: > 0 }) parentOwners.AddRange(list);
        }
    }

    /// <summary>
    /// Writes one zone's machines using a single per-zone index of building states and instances.
    /// </summary>
    static void WriteZone(SaveZone zone, List<(BuildSite Site, Machine Machine)> machines, double gameHours)
    {
        var file = zone.File;
        var list = zone.BuildingList!;
        var states = new Dictionary<string, FcsRecord>(file.Records.Count, StringComparer.Ordinal);
        foreach (var r in file.Records)
            if (r.RecordType == FcsRecordType.GamestateBuilding) states.TryAdd(r.StringId, r);

        var instances = new Dictionary<string, FcsInstance>(list.Instances.Count, StringComparer.Ordinal);
        foreach (var inst in list.Instances) instances.TryAdd(inst.Id, inst);

        foreach (var (site, m) in machines)
        {
            if (!states.TryGetValue(site.Id + StateSuffix, out var state) || !instances.TryGetValue(site.Id, out var instance))
                continue;

            WriteKeys(state, m, gameHours);
            if (ItemsToWrite(m, file, instance) is { } items) WriteInventory(zone, site, instance, items);
        }
    }

    /// <summary>
    /// The items to write into a machine's zone entry (null: leave it): changed since the load (<see cref="ChangedItems"/>), or loaded from
    /// elsewhere while the entry lists no inventory (the clans' sidecar, for a building a clan gave the player, docs/simulation.md "Property transfer").
    /// </summary>
    static List<SaveItem>? ItemsToWrite(Machine m, SaveFile file, FcsInstance instance) =>
        ChangedItems(m) ?? (m.LoadedItems is { Count: > 0 } && ListedInventory(file, instance) is null ? Items(m) : null);

    /// <summary>
    /// The machine's items as saved (<see cref="Items"/>), or null when they are as its saved inventory loaded them (<see cref="Loaded"/>): that
    /// record stays as it was, the original's own entries with it, also those the load could not place (a grid or stack a missing mod made larger).
    /// </summary>
    internal static List<SaveItem>? ChangedItems(Machine m)
    {
        if (m.LoadedItems is { } loaded && SaveInventory.SameRecords(loaded, SavedKit.ComparisonSnapshot(() => Items(m)))) return null;

        return Items(m);
    }

    /// <summary>
    /// Whether the machine differs from one just made, which a save that names it nowhere would load: it holds items, a started unit or a drawn
    /// input, a bench's queue, repeat switch or remembered levels, or a farm's harvested plants. A farm's growth alone does not count (its first is
    /// random, and it grows with nobody there), nor does a battery bank's charge (its town's frame moves it).
    /// </summary>
    internal static bool Differs(Machine m) =>
        Array.Exists(m.Inputs, i => i.Count > 0 || i.Level > 0 || i.Strays.Count > 0)
        || m.Output is { } o && (o.Count > 0 || o.Progress > 0)
        || m.Craft is { } c && (c.Queue.Count > 0 || c.Done.Count > 0 || c.Repeat || c.Partial.Count > 0)
        || m.Farm is { Harvested: > 0 }
        || m.Storage is { Items.Count: > 0 }
        || m.BurnLevel > 0;

    /// <summary>
    /// Notes the machine's items once its saved inventory is read (<see cref="ChangedItems"/>), using <paramref name="factions"/> so items whose
    /// stolen marks were restored on load match what a save capture builds while untouched.
    /// </summary>
    internal static void Loaded(Machine m, IReadOnlyList<Data.Gameplay.FactionData>? factions = null) =>
        m.LoadedItems = SavedKit.ComparisonSnapshot(() => Items(m), factions);

    /// <summary>
    /// Replaces the building's inventory record with its items, or removes the record when it holds none: the record its instance lists (the
    /// original's own, whatever its id), else <c>&lt;id&gt;-inventory</c>, marked as holding the original's sections.
    /// </summary>
    static void WriteInventory(SaveZone zone, BuildSite site, FcsInstance instance, List<SaveItem> saveItems)
    {
        string? id = ListedInventory(zone.File, instance) is null ? site.Id + InventorySuffix : null;
        if (WriteInventory(zone.File, zone.Coordinate, instance, id, saveItems) is { } inventory && inventory.StringId == site.Id + InventorySuffix)
            inventory.Bools[OriginalSectionsKey] = true;
    }

    /// <summary>
    /// Replaces a building instance's inventory record with its items, or removes the record when it holds none: the record
    /// <paramref name="inventoryId"/>, or with null the INVENTORY_STATE the instance lists (a level building's,
    /// <c>&lt;n&gt;-zone&lt;X&gt;.&lt;Y&gt;-INGAME</c> when it has none yet, as the original names it). Returns the record written, null when removed.
    /// </summary>
    internal static FcsRecord? WriteInventory(SaveFile file, ZoneCoordinate zone, FcsInstance instance, string? inventoryId, List<SaveItem> saveItems)
    {
        string IdOf(int n) => string.Create(CultureInfo.InvariantCulture, $"{n}-zone{zone.X}.{zone.Y}-INGAME");

        var inventory = inventoryId is null
            ? ListedInventory(file, instance)
            : file.Records.FirstOrDefault(r => r.StringId == inventoryId && r.RecordType == FcsRecordType.InventoryState);
        instance.States.Remove(inventory?.StringId ?? inventoryId ?? "");

        if (saveItems.Count == 0)
        {
            if (inventoryId is null)
            {
                while (inventory is not null)
                {
                    SaveInventory.Replace(file, inventory, [], IdOf);
                    file.Records.Remove(inventory);
                    inventory = ListedInventory(file, instance);
                    if (inventory is not null) instance.States.Remove(inventory.StringId);
                }

                return null;
            }

            if (inventory is null) return null;
            SaveInventory.Replace(file, inventory, [], IdOf);
            file.Records.Remove(inventory);
            return null;
        }

        if (inventory is null)
        {
            int n = SaveBuilder.NextNumber(file);
            inventory = new FcsRecord { Type = (int)FcsRecordType.InventoryState, Id = n, Name = "0", StringId = inventoryId ?? IdOf(n) };
            file.Records.Add(inventory);
        }

        SaveInventory.Replace(file, inventory, saveItems, IdOf);
        instance.States.Insert(0, inventory.StringId);
        return inventory;
    }

    /// <summary>
    /// The INVENTORY_STATE a building instance lists among its states (the first), null for none.
    /// </summary>
    internal static FcsRecord? ListedInventory(SaveFile file, FcsInstance instance) =>
        instance.States
            .Select(id => file.Records.FirstOrDefault(r => r.StringId == id && r.RecordType == FcsRecordType.InventoryState))
            .FirstOrDefault(r => r is not null);

    /// <summary>
    /// Writes a machine's production, power, battery, input and farm keys into its building state.
    /// </summary>
    internal static void WriteKeys(FcsRecord state, Machine m, double gameHours)
    {
        // The yield first, as the keys were always written (WriteProduction writes it again in place).
        state.Floats["resource mult"] = m.Yield;

        // The power keys (Observed, vfunc_17/18 of the building classes FUN_1402a14b0 / FUN_1402a1750).
        state.Bools["power on"] = m.PowerOn;
        state.Bools["gets battery"] = m.GetsBattery;
        state.Bools["broken"] = m.Broken;
        if (m.Data.IsBattery) state.Floats["batterycharge"] = m.Charge;

        WritePriority(state, PutPriorityKey, m.PutPriority);
        WritePriority(state, TakePriorityKey, m.TakePriority);
        if (m.ShopStock) state.Bools[ShopStockKey] = true;
        else state.Bools.Remove(ShopStockKey);
        WriteProduction(state, m, gameHours);
    }

    /// <summary>
    /// Writes a storage priority key, or removes it for Normal (<see cref="PutPriorityKey"/>).
    /// </summary>
    static void WritePriority(FcsRecord state, string key, StoragePriority level)
    {
        if (level == StoragePriority.Normal) state.Ints.Remove(key);
        else state.Ints[key] = (int)level;
    }

    /// <summary>
    /// Reads a storage priority key: Normal when missing or not a level.
    /// </summary>
    static StoragePriority ReadPriority(FcsRecord state, string key)
    {
        int value = state.Ints.GetValueOrDefault(key);
        return value is >= sbyte.MinValue and <= sbyte.MaxValue && Enum.IsDefined((StoragePriority)value) ? (StoragePriority)value : StoragePriority.Normal;
    }

    /// <summary>
    /// Writes a machine's production keys into its building state: <c>resource mult</c>, <c>production amount</c>,
    /// <c>consumption amount-&lt;k&gt;</c>, a bench's crafting keys and a farm's keys (<c>FUN_1402a1fa0</c>, the farm's and the bench's writers after it).
    /// </summary>
    internal static void WriteProduction(FcsRecord state, Machine m, double gameHours)
    {
        state.Floats["resource mult"] = m.Yield;
        if (m.Output is { } o) state.Floats["production amount"] = o.Progress;
        for (int k = 0; k < m.Inputs.Length; k++)
            state.Floats["consumption amount-" + k.ToString(CultureInfo.InvariantCulture)] = m.Inputs[k].Level;

        if (m.Data.IsFurnace) state.Floats["consumption amount-0"] = m.BurnLevel;   // its one input, the burn level
        if (m.Craft is { } c) WriteCraft(state, m, c);
        if (m.Farm is not { } f) return;

        state.Floats["plant growth"] = f.Growth;
        state.Floats["plant death"] = f.Death;
        state.Floats["plant start"] = f.Start;
        state.Floats["save time"] = (float)(double.IsNaN(f.LiveHours) ? gameHours : f.LiveHours);
        state.Ints["plants harvested"] = f.Harvested;
    }

    /// <summary>
    /// The crafting keys (<b>Observed</b>, <c>CraftingBuilding::vfunc_17</c>): <c>num crafts</c> (a float), <c>repeat</c>, and per queued craft k
    /// <c>current&lt;k&gt;</c> (the item), <c>currentExtraData&lt;k&gt;</c> (a weapon's model; else the original writes the item's material and
    /// Meitou nothing, which the original accepts), <c>current prog&lt;k&gt;</c> and <c>crit&lt;k&gt;</c>, then the partly drawn items
    /// (<b>Verified</b>, <c>FUN_1402b8440</c>): every remembered level above 0, with the sections' own levels stored first, as strings
    /// <c>craft partial item sid &lt;k&gt;</c> (the item), floats <c>craft partial item val &lt;k&gt;</c> and the int
    /// <c>craft partial item size</c> (how many).
    /// </summary>
    static void WriteCraft(FcsRecord state, Machine m, CraftState c)
    {
        foreach (var key in state.Strings.Keys.Where(k => k.StartsWith("current", StringComparison.Ordinal) || k.StartsWith("meitou bill ", StringComparison.Ordinal)).ToList())
            state.Strings.Remove(key);

        foreach (var key in state.Floats.Keys.Where(k => k.StartsWith("current prog", StringComparison.Ordinal)).ToList())
            state.Floats.Remove(key);

        foreach (var key in state.Ints.Keys.Where(k => k.StartsWith("crit", StringComparison.Ordinal) || k.StartsWith("meitou bill ", StringComparison.Ordinal)).ToList())
            state.Ints.Remove(key);

        foreach (var key in state.Strings.Keys.Where(k => k.StartsWith(PartialSid, StringComparison.Ordinal)).ToList())
            state.Strings.Remove(key);

        foreach (var key in state.Floats.Keys.Where(k => k.StartsWith(PartialVal, StringComparison.Ordinal)).ToList())
            state.Floats.Remove(key);

        state.Floats["num crafts"] = c.Queue.Count;
        state.Bools["repeat"] = c.Repeat;
        if (c.Bound is { } bound && c.Queue.Exists(job => job.Bill is not null))
            state.Strings["meitou bill bound"] = bound;

        for (int k = 0; k < c.Queue.Count; k++)
        {
            string n = k.ToString(CultureInfo.InvariantCulture);
            state.Strings["current" + n] = c.Queue[k].Option.Item;
            state.Strings["currentExtraData" + n] = c.Queue[k].Option.Model ?? "";
            state.Floats["current prog" + n] = c.Queue[k].Progress;
            state.Ints["crit" + n] = c.Queue[k].Critical;
            if (c.Queue[k].Bill is not { } bill) continue;

            state.Strings["meitou bill id " + n] = bill.Id.ToString("N");
            state.Strings["meitou bill name " + n] = bill.Settings.Name;
            state.Ints["meitou bill remaining " + n] = bill.Settings.Remaining;
            state.Ints["meitou bill amount " + n] = bill.Amount;
            state.Ints["meitou bill target " + n] = bill.Settings.StockTarget ?? -1;
            state.Ints["meitou bill resume " + n] = bill.Settings.ResumeAt ?? -1;
            if (bill.Settings.StockGrade != CraftBillSettings.DefaultStockGrade)
                state.Ints["meitou bill grade " + n] = bill.Settings.StockGrade;
            if (bill.Settings.ExactGrade) state.Ints["meitou bill exact " + n] = 1;
            state.Ints["meitou bill paused " + n] = bill.StockPaused ? 1 : 0;
        }

        WritePartial(state, m, c);
    }

    /// <summary>
    /// The partly drawn items of a craft: the sections' levels above 0 over the remembered ones, then the remembered ones still above 0.
    /// </summary>
    static void WritePartial(FcsRecord state, Machine m, CraftState c)
    {
        var partial = new Dictionary<string, float>(c.Partial, StringComparer.Ordinal);
        foreach (var input in m.Inputs)
        {
            if (input.Level > 0)
                partial[input.Item] = input.Level;
            else
                partial.Remove(input.Item);
        }

        int written = 0;
        foreach (var (item, level) in partial)
        {
            if (level <= 0) continue;

            string n = written++.ToString(CultureInfo.InvariantCulture);
            state.Strings[PartialSid + n] = item;
            state.Floats[PartialVal + n] = level;
        }

        state.Ints["craft partial item size"] = written;
    }

    /// <summary>
    /// The machine's items as saved, in the original's sections (docs/formats/save.md "Machine inventory sections"): each input k under
    /// <c>in&lt;k + 1&gt;</c>, the output under <c>out</c>, then the crafting bench's finished items and the storage grid's items (a furnace's under
    /// <c>in1</c>, any other's <c>main</c> under <c>backpack_content</c>).
    /// </summary>
    internal static List<SaveItem> Items(Machine m)
    {
        var list = new List<SaveItem>();
        for (int k = 0; k < m.Inputs.Length; k++)
        {
            string section = "in" + (k + 1).ToString(CultureInfo.InvariantCulture);
            foreach (var stray in m.Inputs[k].Strays)
                list.Add(new SaveItem { BaseId = stray.Item, Section = section, Quantity = stray.Count });

            if (m.Inputs[k].Count > 0) list.Add(new SaveItem { BaseId = m.Inputs[k].Item, Section = section, Quantity = m.Inputs[k].Count });
        }

        if (m.Output is { Count: > 0 } o) list.Add(new SaveItem { BaseId = o.Recipe.Item, Section = "out", Quantity = o.Count });
        if (m.Craft is { } c) list.AddRange(c.Done.Select(SavedKit.FromItem));
        if (m.Storage is { } s)
            list.AddRange(m.Data.IsFurnace ? s.Items.Select(i => SavedKit.FromItem(i, FurnaceSection)) : StorageItems(s));

        return list;
    }

    /// <summary>
    /// A storage grid's saved items with Meitou's <c>main</c> named as the original's grid section (<see cref="SavedKit.FromInventory"/>).
    /// </summary>
    internal static IEnumerable<SaveItem> StorageItems(Inventory s) =>
        s.Items
            .Where(i => !InventoryCommands.IsLimbSection(i.Section))
            .Select(StorageItem);

    /// <summary>
    /// A storage grid's saved item, <c>main</c> as <c>backpack_content</c>.
    /// </summary>
    static SaveItem StorageItem(ItemInstance item) => SavedKit.FromItem(item, item.Section == "main" ? StorageSection : item.Section);

    /// <summary>
    /// Reads the machines of the player buildings the world holds (after <see cref="BuildingSave.Read"/>), and those of the town's own the level
    /// editor placed (<see cref="ProductionSystem.GetsMachine"/>); an unfinished one keeps its stock too (an upgrade being built).
    /// </summary>
    public static void Read(SaveGame save, World world, ProductionSystem production, ItemFactory factory)
    {
        var states = HeldSave.BuildingStates(save);
        foreach (var site in world.Buildings.All)
        {
            if (site.Owner != world.Player.Faction && !TownPowerSite(world, production, site)) continue;

            var state = states.GetValueOrDefault(site.LoadedKey);
            if (Restore(world, production, site, state) is { } m) ReadInventory(save, site, m, factory);
        }

        world.Machines.RecountPriorities();
        world.Machines.Touch();
    }

    /// <summary>
    /// Whether <paramref name="site"/> is a town's own power building the level editor placed, whose machine this save's zones hold (a clan's
    /// buildings come from its sidecar, <see cref="ClanBuildingSave"/>).
    /// </summary>
    static bool TownPowerSite(World world, ProductionSystem production, BuildSite site) =>
        !world.Players.IsPlayed(site.Owner) && production.Data(site.Record) is { } data && ProductionSystem.GetsMachine(world, site, data);

    /// <summary>
    /// Makes the machine of a site (null: its record is none) with the keys of its saved building state (none: a machine as new). The caller puts
    /// its items in and recounts the storage priorities.
    /// </summary>
    internal static Machine? Restore(World world, ProductionSystem production, BuildSite site, FcsRecord? state)
    {
        if (production.Data(site.Record) is null || production.Ensure(world, site) is not { } m) return null;
        if (state is null) return m;

        ReadKeys(state, m, site.Complete);
        ReadCraft(state, m, production);
        return m;
    }

    /// <summary>
    /// Puts the building's stored items back into its machine (<see cref="PutItems"/>).
    /// </summary>
    static void ReadInventory(SaveGame save, BuildSite site, Machine m, ItemFactory factory)
    {
        if (!save.Zones.TryGetValue(site.LoadedZone, out var zone)) return;
        if (zone.BuildingList?.Instances.FirstOrDefault(i => i.Id == site.Id) is not { } instance) return;
        if (ListedInventory(zone.File, instance) is not { } inventory) return;

        bool fromZero = inventory.StringId == site.Id + InventorySuffix && !inventory.Bools.GetValueOrDefault(OriginalSectionsKey);
        PutItems(m, SaveInventory.Read(zone.File, inventory), factory, fromZero);
        Loaded(m);
    }

    /// <summary>
    /// Puts a building's saved items into its machine: the outputs, the inputs and the storage grid (<see cref="Items"/>). The inputs are numbered
    /// from <c>in1</c>, or from <c>in0</c> as older Meitou wrote them when <paramref name="fromZero"/> is set or an item lies in <c>in0</c> (the
    /// original never names one, docs/formats/save.md "Machine inventory sections").
    /// </summary>
    internal static void PutItems(Machine m, List<SaveItem> items, ItemFactory factory, bool fromZero = false)
    {
        int firstInput = fromZero || items.Any(i => i.Section == "in0") ? 0 : 1;
        var storage = new List<SaveItem>();
        foreach (var item in items)
        {
            int k = InputOf(item.Section) - firstInput;
            if (item.Section == "out" && m.Craft is { } craft)
            {
                if (SavedKit.ItemOf(item, factory) is { } done) craft.Done.Add(done);
            }
            else if (item.Section == "out" && m.Output is { } o && o.Recipe.Item == item.BaseId)
            {
                o.Count = Math.Min(o.Recipe.Capacity, o.Count + item.Quantity);
            }
            else if (k >= 0 && k < m.Inputs.Length && m.Craft is { } bench && m.Inputs[k] is var slot && !TakesSaved(bench, slot, item.BaseId))
            {
                slot.AddStray(item.BaseId, item.Quantity);
            }
            else if (k >= 0 && k < m.Inputs.Length && (m.Inputs[k].Item == item.BaseId || m.Craft is not null))
            {
                // A crafting bench's sections hold its last craft's ingredients, also with nothing queued.
                m.Inputs[k].Item = item.BaseId;
                m.Inputs[k].Count = Math.Min(m.Inputs[k].Recipe.Capacity, m.Inputs[k].Count + item.Quantity);
            }
            else
            {
                storage.Add(item);
            }
        }

        if (m.Storage is { } grid) PutInGrid(grid, storage, factory, m.Data.IsFurnace);
    }

    /// <summary>
    /// Whether a bench's section reads a saved item of <paramref name="record"/> as its own: its bound craft's ingredient, or with no craft bound
    /// the first item of an empty section (its last craft's); any other is a leftover (<see cref="InputSlot.Strays"/>).
    /// </summary>
    static bool TakesSaved(CraftState bench, InputSlot slot, string record)
    {
        if (bench.Bound is not null) return !slot.Idle && slot.Item == record;

        return slot.Item == record || slot.Count == 0 && slot.Strays.Count == 0;
    }

    /// <summary>
    /// Puts a storage grid's saved items into it at their saved cells: a furnace's <c>in1</c> and any other grid's <c>backpack_content</c> are
    /// Meitou's <c>main</c>.
    /// </summary>
    internal static void PutInGrid(Inventory grid, List<SaveItem> storage, ItemFactory factory, bool furnace)
    {
        if (storage.Count == 0) return;

        foreach (var item in SavedKit.ToGrid(storage, factory, grid.Width, grid.Height).Items)
        {
            if (furnace || item.Section == StorageSection) item.Section = "main";

            // A grid that is now smaller (a storage sized from its one item) gets an item that no longer fits at the next free cells, and
            // loses what finds no room, as the original's loader (FUN_14074c0e0, docs/game/ui-screens.md "Loading a saved inventory"). Kept
            // overlapping, it moved and split again at every load.
            bool fits = item.X >= 0 && item.Y >= 0 && item.X + item.Width <= grid.Width && item.Y + item.Height <= grid.Height
                && grid.IsFree(item.Section, item.X, item.Y, item.Width, item.Height);
            if (fits) grid.Items.Add(item);
            else grid.Add(item);
        }
    }

    /// <summary>
    /// The number of an input section <c>in&lt;n&gt;</c>, -1 for any other section.
    /// </summary>
    static int InputOf(string section) =>
        section.StartsWith("in", StringComparison.Ordinal) && int.TryParse(section.AsSpan(2), CultureInfo.InvariantCulture, out int n) ? n : -1;

    /// <summary>
    /// Reads a crafting bench's repeat flag, remembered ingredient levels and queued crafts; nothing for a machine that is no bench.
    /// </summary>
    internal static void ReadCraft(FcsRecord state, Machine m, ProductionSystem production)
    {
        if (m.Craft is not { } craft) return;

        craft.Repeat = state.Bools.GetValueOrDefault("repeat");

        // The remembered ingredient levels, read before any bind so the sections keep their saved levels (consumption amount-k).
        for (int k = 0, size = state.Ints.GetValueOrDefault("craft partial item size"); k < size; k++)
        {
            string p = k.ToString(CultureInfo.InvariantCulture);
            if (state.Strings.TryGetValue(PartialSid + p, out var sid))
                production.RestorePartial(m, sid, state.Floats.GetValueOrDefault(PartialVal + p));
        }

        int count = (int)state.Floats.GetValueOrDefault("num crafts");
        for (int k = 0; k < count; k++)
        {
            string n = k.ToString(CultureInfo.InvariantCulture);
            if (!state.Strings.TryGetValue("current" + n, out var item)) continue;

            string? extra = state.Strings.GetValueOrDefault("currentExtraData" + n) is { Length: > 0 } x ? x : null;
            byte critical = (byte)Math.Clamp(state.Ints.GetValueOrDefault("crit" + n, 2), 0, 2);
            var bill = ReadBill(state, m.Site, n);
            production.RestoreCraft(m, item, extra, state.Floats.GetValueOrDefault("current prog" + n), critical, bill);
        }

        if (state.Strings.TryGetValue("meitou bill bound", out var bound)) production.RestoreCraftBinding(m, bound);
    }

    /// <summary>
    /// Loads the bill extension, supplying a stable ID for an early fixed-quantity bill saved before IDs were added.
    /// </summary>
    static CraftBill? ReadBill(FcsRecord state, string site, string index)
    {
        if (!state.Ints.TryGetValue("meitou bill remaining " + index, out int remaining)) return null;

        if (!Guid.TryParse(state.Strings.GetValueOrDefault("meitou bill id " + index), out var id) || id == Guid.Empty)
        {
            var data = System.Text.Encoding.UTF8.GetBytes(site + "\\n" + index);
            id = new Guid(System.Security.Cryptography.SHA256.HashData(data).AsSpan(0, 16));
        }

        int target = state.Ints.GetValueOrDefault("meitou bill target " + index, -1);
        int resume = state.Ints.GetValueOrDefault("meitou bill resume " + index, -1);
        sbyte grade = (sbyte)state.Ints.GetValueOrDefault("meitou bill grade " + index, CraftBillSettings.DefaultStockGrade);
        bool exact = state.Ints.GetValueOrDefault("meitou bill exact " + index) != 0;
        var settings = new CraftBillSettings(state.Strings.GetValueOrDefault("meitou bill name " + index, ""), remaining,
            target >= 0 ? target : null, resume >= 0 ? resume : null)
        {
            StockGrade = grade,
            ExactGrade = exact,
        };
        return new(id, settings.Normalize(), state.Ints.GetValueOrDefault("meitou bill paused " + index) != 0)
        {
            // A bill saved before its amount was takes what it had left, one when finished.
            Amount = Math.Max(0, state.Ints.GetValueOrDefault("meitou bill amount " + index, Math.Max(1, remaining))),
        };
    }

    /// <summary>
    /// Reads a machine's production, power, battery, input and farm keys from its building state (a missing key leaves the default; a missing
    /// <c>power on</c> is <paramref name="complete"/>: an unfinished site's machine stays switched off until completion).
    /// </summary>
    static void ReadKeys(FcsRecord state, Machine m, bool complete)
    {
        m.PowerOn = state.Bools.GetValueOrDefault("power on", complete);
        m.GetsBattery = state.Bools.GetValueOrDefault("gets battery", true);
        m.Broken = state.Bools.GetValueOrDefault("broken");
        if (m.Data.IsBattery) m.Charge = Math.Max(0, state.Floats.GetValueOrDefault("batterycharge"));

        if (m.Data.IsStorage)
        {
            m.PutPriority = ReadPriority(state, PutPriorityKey);
            m.TakePriority = ReadPriority(state, TakePriorityKey);
            m.ShopStock = state.Bools.GetValueOrDefault(ShopStockKey);
        }

        ReadProduction(state, m);
    }

    /// <summary>
    /// Reads a machine's production keys from its building state (<see cref="WriteProduction"/>; a missing key leaves the default, a farm without
    /// <c>plant growth</c> keeps its plants).
    /// </summary>
    internal static void ReadProduction(FcsRecord state, Machine m)
    {
        // FarmBuilding::setupResources (FUN_1400e82a0) computes a farm's fertility factor from the ground resource after load, so saved
        // resource mult must not overwrite m.Yield for a farm.
        if (m.Farm is null && state.Floats.TryGetValue("resource mult", out float y)) m.Yield = y;
        if (m.Output is { } o) o.Progress = state.Floats.GetValueOrDefault("production amount");
        for (int k = 0; k < m.Inputs.Length; k++)
            m.Inputs[k].Level = state.Floats.GetValueOrDefault("consumption amount-" + k.ToString(CultureInfo.InvariantCulture));

        if (m.Data.IsFurnace) m.BurnLevel = state.Floats.GetValueOrDefault("consumption amount-0");
        if (m.Farm is not { } f || !state.Floats.ContainsKey("plant growth")) return;

        f.Growth = state.Floats.GetValueOrDefault("plant growth");
        f.Death = state.Floats.GetValueOrDefault("plant death");
        f.Start = state.Floats.GetValueOrDefault("plant start");
        f.Harvested = Math.Clamp(state.Ints.GetValueOrDefault("plants harvested"), 0, f.Plants.Length);
        if (state.Floats.TryGetValue("save time", out float saved)) f.LiveHours = saved;
        for (int i = 0; i < f.Plants.Length; i++) f.Plants[i] = i < f.Harvested ? -10 : f.Growth;
    }
}
