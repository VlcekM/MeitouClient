using System.Numerics;
using Meitou.Data.Fcs;

namespace Meitou.Data.Save;

/// <summary>
/// One item of a saved inventory: an INVENTORY_ITEM_STATE (docs/formats/save.md), with what the engine models. <see cref="Source"/> is the record it
/// was read from, so the keys the engine does not model (the <c>ownedby</c> and <c>insideBuilding</c> handles) survive a round trip.
/// </summary>
public sealed class SaveItem
{
    /// <summary>
    /// The <c>base data sid</c> key: the item's record id.
    /// </summary>
    public required string BaseId { get; init; }

    /// <summary>
    /// The <c>material sid</c> key (a blueprint's: its RESEARCH id; empty: none).
    /// </summary>
    public string MaterialId { get; init; } = "";

    /// <summary>
    /// The <c>company sid</c> key (a blueprint's: its RESEARCH id; empty: none).
    /// </summary>
    public string CompanyId { get; init; } = "";

    /// <summary>
    /// The <c>crafter</c> key: the name of the smith who made the item at a crafting bench (empty: none).
    /// </summary>
    public string Crafter { get; init; } = "";

    /// <summary>
    /// Meitou's string <see cref="CrafterClanKey"/>, written only when not empty: the clan of the smith who crafted the item in a multiplayer game.
    /// </summary>
    public string CrafterClan { get; init; } = "";

    /// <summary>
    /// The Meitou key of <see cref="CrafterClan"/> (the original ignores it: keys are read by name).
    /// </summary>
    public const string CrafterClanKey = "meitou crafter clan";

    /// <summary>
    /// Meitou's string <see cref="CrafterPlayersKey"/>, written only when not empty: the players of <see cref="CrafterClan"/> when the item was
    /// crafted, joined by commas.
    /// </summary>
    public string CrafterPlayers { get; init; } = "";

    /// <summary>
    /// The Meitou key of <see cref="CrafterPlayers"/> (the original ignores it: keys are read by name).
    /// </summary>
    public const string CrafterPlayersKey = "meitou crafter players";

    /// <summary>
    /// The <c>uniform</c> key: the id of the faction whose uniform the item is (empty: none).
    /// </summary>
    public string Uniform { get; init; } = "";

    /// <summary>
    /// The <c>color sid</c> key: the COLOR_DATA the item is dyed with (empty: none; docs/characters.md "Clothing colours").
    /// </summary>
    public string ColourId { get; init; } = "";

    /// <summary>
    /// Explicit faction dye choice for this item. Null follows the equipment dye setting.
    /// </summary>
    public bool? DyeEnabled { get; init; }

    /// <summary>
    /// The <c>section</c> key: the inventory section the item lies in (default <c>main</c>).
    /// </summary>
    public string Section { get; init; } = "main";

    /// <summary>
    /// The <c>inventory x</c> key: the item's column in its section.
    /// </summary>
    public int X { get; init; }

    /// <summary>
    /// The <c>inventory y</c> key: the item's row in its section.
    /// </summary>
    public int Y { get; init; }

    /// <summary>
    /// The <c>quantity</c> key (default 1).
    /// </summary>
    public int Quantity { get; init; } = 1;

    /// <summary>
    /// The <c>level</c> key: the item level.
    /// </summary>
    public int Level { get; init; }

    /// <summary>
    /// The <c>item function</c> key (11 a blueprint, 17 a severed limb).
    /// </summary>
    public int ItemFunction { get; init; }

    /// <summary>
    /// The <c>quality</c> key.
    /// </summary>
    public float Quality { get; init; }

    /// <summary>
    /// The <c>charges</c> key (default 1).
    /// </summary>
    public float Charges { get; init; } = 1;

    /// <summary>
    /// A removed prosthetic's condition: the <c>dam</c> float, with <see cref="Wear"/> and <see cref="Stun"/> (docs/game/character-stats.md "Limb
    /// replacements and robots"); 0 for other items.
    /// </summary>
    public float Damage { get; init; }

    /// <summary>
    /// A removed prosthetic's <c>wear</c> float (see <see cref="Damage"/>); 0 for other items.
    /// </summary>
    public float Wear { get; init; }

    /// <summary>
    /// A removed prosthetic's <c>stun</c> float (see <see cref="Damage"/>); 0 for other items.
    /// </summary>
    public float Stun { get; init; }

    /// <summary>
    /// The <c>death</c> bool: a death item still on its owner (docs/game/animals.md "Death items").
    /// </summary>
    public bool Death { get; init; }

    /// <summary>
    /// The <c>unique</c> bool, written only when set (<c>FUN_1407609e0</c>): a town's artifact (docs/game/economy.md "Artifacts").
    /// </summary>
    public bool Unique { get; init; }

    /// <summary>
    /// Shackles' lock (LockedArmour, docs/game/locks.md "Save keys"): <c>lock lvl</c>, <c>locked</c>, <c>broken</c>, <c>hardness</c>; null for
    /// other items.
    /// </summary>
    public SaveItemLock? Lock { get; init; }

    /// <summary>
    /// A container's contents (the INVENTORY_STATE its one instance names); null for other items.
    /// </summary>
    public List<SaveItem>? Contents { get; init; }

    /// <summary>
    /// The INVENTORY_ITEM_STATE the item was read from; null for a new item.
    /// </summary>
    public FcsRecord? Source { get; init; }

    /// <summary>
    /// The <c>ownedby</c> handle (the character the item was stolen from) written over the source's; null keeps the source's (the null handle for an
    /// item without one).
    /// </summary>
    public Hand? OwnedBy { get; init; }

    /// <summary>
    /// Meitou's string <see cref="StolenFromKey"/>: the FACTION id the item was stolen from (null: not stolen). It keeps a mark that names no
    /// character (a container's or the ground's), and one whose robbed character is not saved.
    /// </summary>
    public string? StolenFrom { get; init; }

    /// <summary>
    /// The Meitou key of <see cref="StolenFrom"/> (the original ignores it: keys are read by name).
    /// </summary>
    public const string StolenFromKey = "meitou stolen from";

    /// <summary>
    /// Meitou's bool <see cref="RotatedKey"/>, written only when set: the item lies turned a quarter in its grid (docs/game/ui-screens.md "Rotating
    /// an item"), its footprint's sides swapped.
    /// </summary>
    public bool Rotated { get; init; }

    /// <summary>
    /// The Meitou key of <see cref="Rotated"/> (the original ignores it: keys are read by name).
    /// </summary>
    public const string RotatedKey = "meitou rotated";

    /// <summary>
    /// The bool the GetRotatedIdiot code mod wrote for a turned item; read as <see cref="Rotated"/>, so its saves keep their turns.
    /// </summary>
    public const string ModRotatedKey = "GETROTATEDIDIOT_ROTATED_V1";

    /// <summary>
    /// The code mods' marks on the item as stored (<see cref="Meitou.Content.ItemTags"/>; empty: none): the shared mark under Meitou's string
    /// <see cref="ModTagKey"/>, each mod's own under <see cref="ModTagKey"/>, a space and its mod id (<see cref="TagsOf"/>).
    /// </summary>
    public string ModTag { get; init; } = "";

    /// <summary>
    /// The Meitou key of the shared mark, written only when it is not empty (the original ignores it: keys are read by name).
    /// </summary>
    public const string ModTagKey = "meitou mod tag";

    /// <summary>
    /// What a mod's own mark's key starts with: <see cref="ModTagKey"/>, a space and the mod id.
    /// </summary>
    const string ModTagKeyPrefix = ModTagKey + " ";

    /// <summary>
    /// The marks record <paramref name="r"/> holds, as stored (<see cref="Meitou.Content.ItemTags"/>): the shared one and one key per mod.
    /// </summary>
    public static string TagsOf(FcsRecord r)
    {
        string tags = Meitou.Content.ItemTags.WithShared("", r.Strings.GetValueOrDefault(ModTagKey, ""));
        foreach (var (key, mark) in r.Strings)
        {
            if (key.Length > ModTagKey.Length + 1 && key.StartsWith(ModTagKey + " ", StringComparison.Ordinal) && mark.Length > 0)
                tags = Meitou.Content.ItemTags.With(tags, key[(ModTagKey.Length + 1)..], mark);
        }

        return tags;
    }

    /// <summary>
    /// Writes the marks <paramref name="tags"/> (as stored) on record <paramref name="r"/>, replacing the ones it held; an empty mark is not written.
    /// </summary>
    public static void WriteTags(FcsRecord r, string tags)
    {
        var strings = r.Strings;
        for (int i = strings.Count - 1; i >= 0; i--)
        {
            if (strings.GetAt(i).Key.StartsWith(ModTagKeyPrefix, StringComparison.Ordinal)) strings.RemoveAt(i);
        }

        string shared = Meitou.Content.ItemTags.Shared(tags);
        if (shared.Length > 0) strings[ModTagKey] = shared;
        else strings.Remove(ModTagKey);

        if (tags.Length == 0) return;
        foreach (var (mod, mark) in Meitou.Content.ItemTags.Entries(tags)) strings[ModTagKeyPrefix + mod] = mark;
    }

    /// <summary>
    /// The record the item was last written as, so a handle known only once every character has one can be put on it.
    /// </summary>
    public FcsRecord? Written { get; private set; }

    /// <summary>
    /// Records <paramref name="r"/> as the record the item was last written as.
    /// </summary>
    internal void WrittenAs(FcsRecord r) => Written = r;
}

/// <summary>
/// An item's lock as saved; <see cref="Locked"/> is written true only while the lock is effectively locked (as the original's writer,
/// <c>FUN_14029ffd0</c>).
/// </summary>
public readonly record struct SaveItemLock(int Level, bool Locked, bool Broken, float Hardness);

/// <summary>
/// Reads and writes the items of an INVENTORY_STATE inside one save file (a platoon's).
/// </summary>
public static class SaveInventory
{
    /// <summary>
    /// The items an INVENTORY_STATE holds: each instance names an INVENTORY_ITEM_STATE of the same file; a container item's single instance names the
    /// INVENTORY_STATE of its contents (<b>Verified</b> in the samples, save.md). Instances whose target is missing are skipped.
    /// </summary>
    public static List<SaveItem> Read(SaveFile file, FcsRecord inventory)
    {
        var byId = new Dictionary<string, FcsRecord>(StringComparer.Ordinal);
        foreach (var r in file.Records) byId.TryAdd(r.StringId, r);
        return Read(byId, inventory, 0);
    }

    /// <summary>
    /// The items of <paramref name="inventory"/>, a container's contents read up to four levels deep.
    /// </summary>
    static List<SaveItem> Read(Dictionary<string, FcsRecord> byId, FcsRecord inventory, int depth)
    {
        var items = new List<SaveItem>();
        if (depth > 4) return items;
        foreach (var instance in inventory.Instances)
        {
            if (!byId.TryGetValue(instance.Target, out var r) || r.RecordType != FcsRecordType.InventoryItemState) continue;
            List<SaveItem>? contents = null;
            if (r.Instances.Count > 0 && byId.TryGetValue(r.Instances[0].Target, out var inner) && inner.RecordType == FcsRecordType.InventoryState)
                contents = Read(byId, inner, depth + 1);
            items.Add(ItemOf(r, contents));
        }
        return items;
    }

    /// <summary>
    /// The modelled keys of an INVENTORY_ITEM_STATE, with <paramref name="contents"/> for a container.
    /// </summary>
    internal static SaveItem ItemOf(FcsRecord r, List<SaveItem>? contents = null) => new()
    {
        BaseId = r.Strings.GetValueOrDefault("base data sid", ""),
        MaterialId = r.Strings.GetValueOrDefault("material sid", ""),
        CompanyId = r.Strings.GetValueOrDefault("company sid", ""),
        Crafter = r.Strings.GetValueOrDefault("crafter", ""),
        CrafterClan = r.Strings.GetValueOrDefault(SaveItem.CrafterClanKey, ""),
        CrafterPlayers = r.Strings.GetValueOrDefault(SaveItem.CrafterPlayersKey, ""),
        Uniform = r.Strings.GetValueOrDefault("uniform", ""),
        DyeEnabled = r.Bools.TryGetValue("meitou dye", out bool dye) ? dye : null,
        ColourId = r.Strings.GetValueOrDefault("color sid", ""),
        Section = r.Strings.GetValueOrDefault("section", "main"),
        X = r.Ints.GetValueOrDefault("inventory x"),
        Y = r.Ints.GetValueOrDefault("inventory y"),
        Quantity = r.Ints.GetValueOrDefault("quantity", 1),
        Level = r.Ints.GetValueOrDefault("level"),
        ItemFunction = r.Ints.GetValueOrDefault("item function"),
        Quality = r.Floats.GetValueOrDefault("quality"),
        Charges = r.Floats.GetValueOrDefault("charges", 1),
        Damage = r.Floats.GetValueOrDefault("dam"),
        Wear = r.Floats.GetValueOrDefault("wear"),
        Stun = r.Floats.GetValueOrDefault("stun"),
        Death = r.Bools.GetValueOrDefault("death"),
        Unique = r.Bools.GetValueOrDefault("unique"),
        Lock = r.Ints.TryGetValue("lock lvl", out int lockLevel)
            ? new SaveItemLock(lockLevel, r.Bools.GetValueOrDefault("locked"), r.Bools.GetValueOrDefault("broken"),
                r.Floats.GetValueOrDefault("hardness"))
            : null,
        Contents = contents,
        Source = r,
        StolenFrom = r.Strings.GetValueOrDefault(SaveItem.StolenFromKey),
        Rotated = r.Bools.GetValueOrDefault(SaveItem.RotatedKey) || r.Bools.GetValueOrDefault(SaveItem.ModRotatedKey),
        ModTag = SaveItem.TagsOf(r),
    };

    /// <summary>
    /// The records an INVENTORY_STATE reaches: its items and, through containers, their contents' states and items (not the state itself).
    /// </summary>
    internal static HashSet<string> Reachable(SaveFile file, FcsRecord inventory)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        FindLinks(file, inventory, found, new Dictionary<string, FcsRecord>(StringComparer.Ordinal));
        return found;
    }

    /// <summary>
    /// Walks the inventory through the first record of each id. The writer also uses this index to match old items.
    /// </summary>
    static void FindLinks(SaveFile file, FcsRecord inventory, HashSet<string> found, Dictionary<string, FcsRecord> byId)
    {
        if (inventory.InstancesOrNull is not { Count: > 0 }) return;

        byId.EnsureCapacity(file.Records.Count);
        foreach (var r in file.Records) byId.TryAdd(r.StringId, r);

        void Walk(FcsRecord r)
        {
            if (r.InstancesOrNull is not { Count: > 0 } links) return;

            foreach (var i in links)
                if (found.Add(i.Target) && byId.TryGetValue(i.Target, out var next)) Walk(next);
        }

        Walk(inventory);
    }

    /// <summary>
    /// The INVENTORY_ITEM_STATE of an item: a copy of its <see cref="SaveItem.Source"/> when it has one (the keys the engine does not model kept),
    /// else the key set every real item record has (null handles, empty colour and uniform), with the modelled keys written over.
    /// </summary>
    internal static FcsRecord ItemRecord(SaveItem item, PendingItemFields? pending = null, FcsRecord? previous = null)
    {
        FcsRecord r;
        if (previous is not null && pending?.CanReuse(previous) == true && !ReferenceEquals(previous, item.Source))
        {
            r = previous;
            r.ByteSize = 0;
            r.InstancesOrNull?.Clear();
            r.Vector4SOrNull?.Clear();
            r.FilenamesOrNull?.Clear();
            r.ReferencesOrNull?.Clear();
        }
        else r = new FcsRecord { Type = (int)FcsRecordType.InventoryItemState, Name = "0" };

        FillRecord(r, item, pending);
        item.WrittenAs(r);
        return r;
    }

    /// <summary>
    /// Whether two item lists are written as the same records (<see cref="FillRecord"/>, the contents of containers too), in the same order.
    /// </summary>
    public static bool SameRecords(IReadOnlyList<SaveItem> a, IReadOnlyList<SaveItem> b)
    {
        if (a.Count != b.Count) return false;
        if (a.Count == 0) return true;

        return SameContents(a, b, new FcsRecord(), new FcsRecord());
    }

    /// <summary>
    /// Reuses two scratch records for every item and nested bag. Neither side is needed once its keys have been compared.
    /// </summary>
    static bool SameContents(IReadOnlyList<SaveItem> a, IReadOnlyList<SaveItem> b, FcsRecord left, FcsRecord right)
    {
        if (a.Count != b.Count) return false;

        for (int i = 0; i < a.Count; i++)
        {
            FillRecord(left, a[i], null);
            FillRecord(right, b[i], null);
            if (!SameKeys(left, right)) return false;
            if (a[i].Contents is null != b[i].Contents is null) return false;
            if (a[i].Contents is { } x && !SameContents(x, b[i].Contents!, left, right)) return false;
        }

        return true;
    }

    /// <summary>
    /// Whether two records hold the same keys with the same values.
    /// </summary>
    static bool SameKeys(FcsRecord a, FcsRecord b) =>
        Same(a.Strings, b.Strings) && Same(a.Ints, b.Ints) && Same(a.Floats, b.Floats) && Same(a.Bools, b.Bools)
        && Same(a.Vector3SOrNull, b.Vector3SOrNull);

    /// <summary>
    /// Whether two key maps hold the same keys with equal values, in any order.
    /// </summary>
    static bool Same<T>(OrderedDictionary<string, T>? a, OrderedDictionary<string, T>? b)
    {
        if (a is null) return b is null || b.Count == 0;
        if (b is null) return a.Count == 0;
        if (a.Count != b.Count) return false;

        foreach (var (k, v) in a)
            if (!b.TryGetValue(k, out var w) || !EqualityComparer<T>.Default.Equals(v, w)) return false;
        return true;
    }

    /// <summary>
    /// The INVENTORY_ITEM_STATE keys of an item (<see cref="ItemRecord"/>), not linked to it.
    /// </summary>
    static void FillRecord(FcsRecord r, SaveItem item, PendingItemFields? pending)
    {
        r.StringsOrNull?.Clear();
        r.IntsOrNull?.Clear();
        r.FloatsOrNull?.Clear();
        r.BoolsOrNull?.Clear();
        r.Vector3SOrNull?.Clear();

        // Source records belong to the loaded game. Copy every unmodelled key before the simulation can resume.
        if (item.Source is { } s)
        {
            ReserveItem(r, s);
            foreach (var (k, v) in s.Strings) r.Strings[k] = v;
            foreach (var (k, v) in s.Ints) r.Ints[k] = v;
            foreach (var (k, v) in s.Floats) r.Floats[k] = v;
            foreach (var (k, v) in s.Bools) r.Bools[k] = v;
            if (s.Vector3SOrNull is { } vectors)
            {
                foreach (var (k, v) in vectors) r.Vector3S[k] = v;
            }
        }

        if (pending is null) WriteItemFields(r, item);
        else pending.Add(r, item);
    }

    /// <summary>
    /// Writes only the item's immutable values. The source keys, container links and record ids have already been captured.
    /// </summary>
    internal static void WriteItemFields(FcsRecord r, SaveItem item)
    {
        if (item.Source is null)
        {
            ReserveItem(r, null);
            r.Strings["uniform"] = "";
            r.Strings["color sid"] = "";
            Hand.Null.Write(r, "insideBuilding");
            Hand.Null.Write(r, "ownedby");
        }

        WriteIdentity(r, item);
        WriteState(r, item);

        item.OwnedBy?.Write(r, "ownedby");
        if (item.StolenFrom is { } stolenFrom) r.Strings[SaveItem.StolenFromKey] = stolenFrom;
        else r.Strings.Remove(SaveItem.StolenFromKey);

        r.Bools.Remove(SaveItem.ModRotatedKey);
        if (item.Rotated) r.Bools[SaveItem.RotatedKey] = true;
        else r.Bools.Remove(SaveItem.RotatedKey);

        SaveItem.WriteTags(r, item.ModTag);
        r.Bools["in inventory"] = true;
    }

    /// <summary>
    /// Item definition, dye, special flags, maker and inventory section in file order.
    /// </summary>
    static void WriteIdentity(FcsRecord r, SaveItem item)
    {
        r.Bools["death"] = item.Death;
        if (item.Unique) r.Bools["unique"] = true;
        else r.Bools.Remove("unique");

        r.Strings["material sid"] = item.MaterialId;
        r.Strings["company sid"] = item.CompanyId;
        r.Strings["uniform"] = item.Uniform;
        r.Strings["color sid"] = item.ColourId;
        if (item.DyeEnabled is bool dye) r.Bools["meitou dye"] = dye;
        else r.Bools.Remove("meitou dye");

        if (item.Crafter.Length > 0) r.Strings["crafter"] = item.Crafter;   // written only when not empty, as the original
        WriteMeitouString(r, SaveItem.CrafterClanKey, item.CrafterClan);
        WriteMeitouString(r, SaveItem.CrafterPlayersKey, item.CrafterPlayers);
        r.Strings["section"] = item.Section;
        r.Strings["base data sid"] = item.BaseId;
    }

    /// <summary>
    /// Item function, placement, stack, condition and lock values.
    /// </summary>
    static void WriteState(FcsRecord r, SaveItem item)
    {
        r.Ints["item function"] = item.ItemFunction;
        r.Ints["inventory x"] = item.X;
        r.Ints["inventory y"] = item.Y;
        r.Ints["level"] = item.Level;
        r.Ints["quantity"] = item.Quantity;
        r.Floats["charges"] = item.Charges;
        r.Floats["quality"] = item.Quality;

        // A prosthetic's condition: written where the record had it or it is not zero.
        WriteCondition(r, "dam", item.Damage);
        WriteCondition(r, "wear", item.Wear);
        WriteCondition(r, "stun", item.Stun);

        if (item.Lock is { } l)
        {
            r.Ints["lock lvl"] = l.Level;
            r.Bools["locked"] = l.Locked;
            r.Bools["broken"] = l.Broken;
            r.Floats["hardness"] = l.Hardness;
        }
    }

    /// <summary>
    /// Reserve the common keys or the source's full count. Padding every table would force identical cloned records to resize.
    /// </summary>
    static void ReserveItem(FcsRecord r, FcsRecord? source)
    {
        r.Reserve(
            ints: Math.Max(15, source?.Ints.Count ?? 0),
            floats: Math.Max(2, source?.Floats.Count ?? 0),
            bools: Math.Max(2, source?.Bools.Count ?? 0),
            strings: Math.Max(6, source?.Strings.Count ?? 0));
    }

    /// <summary>
    /// Writes Meitou's string <paramref name="key"/> when <paramref name="value"/> is not empty, else removes it.
    /// </summary>
    static void WriteMeitouString(FcsRecord r, string key, string value)
    {
        if (value.Length > 0) r.Strings[key] = value;
        else r.Strings.Remove(key);
    }

    /// <summary>
    /// Writes a prosthetic's condition float <paramref name="key"/> where the record had it or <paramref name="value"/> is not zero.
    /// </summary>
    static void WriteCondition(FcsRecord r, string key, float value)
    {
        if (value != 0 || r.Floats.ContainsKey(key)) r.Floats[key] = value;
    }

    /// <summary>
    /// An instance linking to <paramref name="target"/>, numbered <paramref name="index"/>, at the origin.
    /// </summary>
    internal static FcsInstance Link(int index, string target) => new()
    {
        Id = index.ToString(System.Globalization.CultureInfo.InvariantCulture), Target = target, Position = Vector3.Zero, Rotation = Quaternion.Identity
    };

    /// <summary>
    /// Replaces what an INVENTORY_STATE of <paramref name="file"/> holds with <paramref name="items"/>: the old item records (and the contents of
    /// containers among them) leave the file, and each item gets an INVENTORY_ITEM_STATE linked by an instance numbered from 1; a container's
    /// contents get an INVENTORY_STATE of their own, linked by the item's one instance, as the game writes them. An item read from this inventory
    /// keeps its record's id and place in the file, so an inventory that did not change is written back the same. New records take the next numbers
    /// of the file, named by <paramref name="idOf"/>.
    /// </summary>
    public static void Replace(SaveFile file, FcsRecord inventory, IReadOnlyList<SaveItem> items, Func<int, string> idOf) =>
        Replace(file, inventory, items, idOf, null);

    /// <summary>
    /// Rebuilds the inventory links and assigns record ids now, optionally saving the item field writes for the writer.
    /// </summary>
    internal static void Replace(SaveFile file, FcsRecord inventory, IReadOnlyList<SaveItem> items, Func<int, string> idOf, PendingItemFields? pending)
    {
        if (inventory.InstancesOrNull is not { Count: > 0 } && items.Count == 0) return;

        var records = pending?.Records ?? new InventoryRecords();
        records.Replace(file, inventory, items, idOf, pending);
    }

    /// <summary>
    /// Inventory link scratch, reused within one worker's batch. No index survives an inventory edit.
    /// </summary>
    internal sealed class InventoryRecords
    {
        /// <summary>
        /// Item and nested inventory ids the old inventory reached.
        /// </summary>
        readonly HashSet<string> _old = new(StringComparer.Ordinal);

        /// <summary>
        /// The first record of each id in the current file.
        /// </summary>
        readonly Dictionary<string, FcsRecord> _byId = new(StringComparer.Ordinal);

        /// <summary>
        /// New records retaining their old id and position.
        /// </summary>
        readonly Dictionary<string, FcsRecord> _reused = new(StringComparer.Ordinal);

        /// <summary>
        /// Records appended in depth-first order once all old links are resolved.
        /// </summary>
        readonly List<FcsRecord> _added = [];

        /// <summary>
        /// Next free number after the first new record needs one.
        /// </summary>
        int? _next;

        /// <summary>
        /// Rewrites one inventory, discarding the temporary index before moving on to another character.
        /// </summary>
        internal void Replace(SaveFile file, FcsRecord inventory, IReadOnlyList<SaveItem> items, Func<int, string> idOf, PendingItemFields? pending)
        {
            try
            {
                FindLinks(file, inventory, _old, _byId);
                Fill(file, inventory, items, idOf, pending, 0);
                if (_old.Count > 0) ReplaceOldRecords(file, _old, _reused);
                file.Records.AddRange(_added);
            }
            finally
            {
                _old.Clear();
                _byId.Clear();
                _reused.Clear();
                _added.Clear();
                _next = null;
            }
        }

        /// <summary>
        /// Each reachable id can be claimed only once, including when a stack was split after loading.
        /// </summary>
        FcsRecord? Previous(string? id) =>
            id is not null && _old.Contains(id) && !_reused.ContainsKey(id) ? _byId.GetValueOrDefault(id) : null;

        /// <summary>
        /// Reuses the original record number and flags or assigns a new number at the end of the file.
        /// </summary>
        void Assign(SaveFile file, Func<int, string> idOf, FcsRecord fresh, FcsRecord? was)
        {
            if (was is not null)
            {
                (fresh.Id, fresh.StringId, fresh.Name, fresh.Flags) = (was.Id, was.StringId, was.Name, was.Flags);
                _reused[was.StringId] = fresh;
                return;
            }

            int id = _next ?? SaveBuilder.NextNumber(file);
            fresh.Id = id;
            fresh.StringId = idOf(id);
            file.Data.NextId = Math.Max(file.Data.NextId, id);
            _next = id + 1;
            _added.Add(fresh);
        }

        /// <summary>
        /// Links an inventory's items in order, writing each container's contents before the next sibling.
        /// </summary>
        void Fill(SaveFile file, FcsRecord state, IReadOnlyList<SaveItem> list, Func<int, string> idOf, PendingItemFields? pending, int depth)
        {
            state.Instances.Clear();
            state.Instances.EnsureCapacity(list.Count);

            for (int i = 0; i < list.Count; i++)
            {
                var item = list[i];
                var previous = Previous(item.Source?.StringId);
                var record = ItemRecord(item, pending, previous);
                Assign(file, idOf, record, previous);
                state.Instances.Add(Link(i + 1, record.StringId));

                if (item.Contents is not { } contents || depth >= 4) continue;

                string? oldInner = item.Source?.InstancesOrNull is { Count: > 0 } links ? links[0].Target : null;
                var inner = new FcsRecord { Type = (int)FcsRecordType.InventoryState, Name = "0" };
                Assign(file, idOf, inner, Previous(oldInner));
                record.Instances.Add(Link(1, inner.StringId));
                Fill(file, inner, contents, idOf, pending, depth + 1);
            }
        }
    }

    /// <summary>
    /// Gives reused records their original positions and removes the rest of the old inventory.
    /// </summary>
    static void ReplaceOldRecords(SaveFile file, HashSet<string> old, Dictionary<string, FcsRecord> reused)
    {
        for (int i = file.Records.Count - 1; i >= 0; i--)
        {
            string id = file.Records[i].StringId;
            if (!old.Contains(id)) continue;
            if (reused.TryGetValue(id, out var replacement)) file.Records[i] = replacement;
            else file.Records.RemoveAt(i);
        }

        file.InvalidateRecordNumberCache();
    }
}
