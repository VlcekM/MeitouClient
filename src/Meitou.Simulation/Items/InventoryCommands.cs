using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Items;

/// <summary>
/// Snapshot identity prevents a drag started before eating/looting from moving a different item.
/// </summary>
public sealed record InventoryItemToken(int Index, string Record, string Section, int X, int Y, int Quantity, float Quality)
{
    /// <summary>
    /// <see cref="Tags"/> as given; null when the token was made without it.
    /// </summary>
    readonly string? _tags;

    /// <summary>
    /// The item's shared code-mod mark as the window showed it (<see cref="ItemInstance.ModTag"/>; "" none); what a token made without
    /// <see cref="Tags"/> checks.
    /// </summary>
    public string ModTag { get; init; } = "";

    /// <summary>
    /// The item's code-mod marks as the window showed them (<see cref="ItemInstance.Tags"/>; "" none): a right click (a mod's item use or a quick
    /// move) acts only on an item that still carries them, so a stale click never reaches a differently tagged item in the same cell. Two items
    /// with the same marks and token fields are not told apart. A token made without it checks <see cref="ModTag"/> alone.
    /// </summary>
    public string Tags
    {
        get => _tags ?? "";
        init => _tags = value;
    }

    /// <summary>
    /// <see cref="Tags"/> as given, null when the token was made without them (the wire codec writes which).
    /// </summary>
    internal string? TagsOrNull => _tags;

    /// <summary>
    /// The token of an item a window shows.
    /// </summary>
    public static InventoryItemToken Of(InventoryItemView item) =>
        new(item.Index, item.Record, item.Section, item.X, item.Y, item.Quantity, item.Quality) { ModTag = item.ModTag, Tags = item.Tags };

    /// <summary>
    /// Whether <paramref name="item"/> still carries the marks the window showed: all of them, or the shared one for a token made without
    /// <see cref="Tags"/>.
    /// </summary>
    internal bool MarksOf(ItemInstance item) => _tags is null ? item.ModTag == ModTag : item.Tags == _tags;
}
/// <summary>
/// The inventory window's ARRANGE (<c>FUN_14070f740</c>): <see cref="InventoryCommands.Arrange(Inventory, bool)"/> on the grid of the window
/// pressed: the character's main grid, or the worn bag's when <paramref name="Bag"/>.
/// </summary>
public sealed record ArrangeInventory(CharacterId Character, bool Bag = false) : SimCommand;

/// <summary>
/// Toggles whether equipment section <paramref name="Section"/> (vanilla worn gear or a mod-added <see cref="ModSlots"/> section) is hidden
/// visually on <paramref name="Character"/>, a prosthetic limb section included. Persists on the slot even when unequipped; replicated via the character's look and snapshot.
/// </summary>
public sealed record SetSlotHidden(CharacterId Character, string Section, bool Hidden) : SimCommand;

/// <summary>
/// Sets the per-character override controlling whether hair renders while wearing headgear in the <c>head</c> slot.
/// </summary>
public sealed record SetHeadgearHair(CharacterId Character, HeadgearHairMode Mode) : SimCommand;

/// <summary>
/// Sets the dye on the worn item identified by its inventory position, section and record.
/// </summary>
public sealed record SetItemDye(CharacterId Character, int Index, string Section, string Record, bool Enabled) : SimCommand;

/// <summary>
/// Moving items between inventory sections and grids, and the sections' rules.
/// </summary>
public static class InventoryCommands
{
    /// <summary>
    /// Whether <paramref name="section"/> is a worn item's (equipment) section, a mod's (<see cref="ModSlots"/>) included.
    /// </summary>
    public static bool IsEquipmentSection(string section) => section is "back" or "hip" or "shirt" or "head" or "legs" or "boots" or "armour"
            or "belt" or "backpack_attach" || ModSlots.Of(section) is not null;

    /// <summary>
    /// Whether <paramref name="section"/> is a worn equipment section that can be hidden visually per character: vanilla clothing, armour, belt,
    /// backpack, the four prosthetic limb sections (a hidden prosthetic is drawn as the natural limb) and any mod-added <see cref="ModSlots"/>
    /// section (weapons and grids are excluded).
    /// </summary>
    public static bool IsHideableSlot(string section) => section is "head" or "armour" or "shirt" or "legs" or "boots" or "belt" or "backpack_attach"
            || IsLimbSection(section) || ModSlots.Of(section) is not null;

    /// <summary>
    /// An equipment section disabled for <paramref name="wearer"/> (<c>CharacterHuman::validateInventorySections</c> <c>FUN_1406218f0</c>,
    /// <b>Verified</b>; drawn red, it takes nothing): <c>head</c> for a race with <c>no hats</c>, <c>shirt</c> with <c>no shirts</c>, <c>boots</c>
    /// with <c>no shoes</c> or while neither leg is the original (both lost or replaced).
    /// </summary>
    public static bool SectionClosed(CharacterCold? wearer, string section) => wearer?.Race is { } race && section switch
    {
        "head" => race.NoHats,
        "shirt" => race.NoShirts,
        "boots" => race.NoShoes || wearer.Medical is { } m && m.LimbPart(2) is { Limb: not LimbState.Original }
                && m.LimbPart(3) is { Limb: not LimbState.Original },
        _ => false,
    };

    /// <summary>
    /// Whether <paramref name="section"/> is closed on <paramref name="wearer"/> for <paramref name="item"/>: <see cref="SectionClosed"/>, unless only
    /// the race closes it and a mod's wear rule allows the item there (docs/modding.md "Wear rules"). A boots section with no original leg left
    /// stays closed whatever the rules say.
    /// </summary>
    public static bool SectionClosedFor(CharacterCold? wearer, string section, ItemInstance item) =>
        SectionClosed(wearer, section) && !OpenedForItem(wearer, section, item.Record);

    /// <summary>
    /// Whether a section <see cref="SectionClosed"/> on <paramref name="wearer"/> takes the item record <paramref name="item"/> anyway: the race
    /// alone closes it and a mod's wear rule allows the item.
    /// </summary>
    static bool OpenedForItem(CharacterCold? wearer, string section, string item) =>
        !ClosedByLegs(wearer, section) && RaceLimiter.OpensClosed(WearAsks.Of(wearer, item, section));

    /// <summary>
    /// Whether the boots section is closed because neither leg is the original (both lost or replaced).
    /// </summary>
    static bool ClosedByLegs(CharacterCold? wearer, string section) => section == "boots" && wearer?.Medical is { } m
            && m.LimbPart(2) is { Limb: not LimbState.Original } && m.LimbPart(3) is { Limb: not LimbState.Original };

    /// <summary>
    /// Whether a section closed on <paramref name="wearer"/> could still take some item, a mod's wear rule allowing it: the race alone closes it and
    /// a rule able to allow is registered. Such a section is shown open, and each item is checked as it is put in.
    /// </summary>
    public static bool MayOpen(CharacterCold? wearer, string section) => WearRules.CanAllow && !ClosedByLegs(wearer, section);

    /// <summary>
    /// An animal's main grid is shut (<c>CharacterAnimal</c> vtable slot 48, <c>FUN_1405cc630</c>, <b>Observed</b>: it enables <c>main</c> only when
    /// the flag at +0x5bc, taken to be dead, is set, or the animal is not the player's and is down; the animal window then leaves the grid out,
    /// <c>FUN_14014f570</c>). Shut, it takes nothing put in by hand; what is in it stays and can still be taken out (Meitou: earlier saves may hold
    /// items there). Not a <see cref="SectionClosed"/> section, which would empty it.
    /// </summary>
    public static bool MainClosed(CharacterCold? owner) =>
        owner is not null && SquadRegistry.IsAnimal(owner) && owner.Medical is not { Dead: true } && (owner.IsPlayer || !CharacterFacts.Down(owner));

    /// <summary>
    /// Whether <paramref name="wearer"/> may wear <paramref name="item"/> (null: no check): its race limits, an animal only what lists its race
    /// (<see cref="ItemInstance.WearableBy"/>).
    /// </summary>
    internal static bool WearableBy(ItemInstance item, CharacterCold? wearer, string section)
            => item.WearableBy(WearAsks.Of(wearer, item.Record, section));

    /// <summary>
    /// Wears a bag in a free <c>backpack_attach</c> (a right click's move into a character, <see cref="MoveInto"/>: the slot of the bag's type;
    /// Meitou: a picked-up bag that no grid takes, as worn gear that does not fit is; <see cref="TryEquip"/> leaves bags to the trade): an item of
    /// the Backpack attach slot the wearer may wear, while it wears none. False: nothing changed.
    /// </summary>
    public static bool TryWearBag(Inventory root, ItemInstance item, CharacterCold? wearer)
    {
        if (!CanWearBag(root, item, wearer)) return false;

        item.Section = "backpack_attach";
        item.X = 0;
        item.Y = 0;
        root.Items.Add(item);
        return true;
    }

    /// <summary>
    /// Whether <see cref="TryWearBag"/> would wear <paramref name="item"/> (a dry run, nothing changes).
    /// </summary>
    static bool CanWearBag(Inventory root, ItemInstance item, CharacterCold? wearer)
            => item.AttachSlot == (int)AttachSlot.Backpack && item.Quantity == 1 && root.Backpack is null && WearableBy(item, wearer, "backpack_attach");

    /// <summary>
    /// <c>validateInventorySections</c> (<c>FUN_1406218f0</c>, character vtable slot 130; <b>Verified</b> body): a section
    /// <see cref="SectionClosed"/> for the character empties itself. The first worn boots of a character whose race may wear shoes are dropped in
    /// front of it (slot 53, <c>FUN_1405ca740</c>); every other item of a closed section is destroyed (<c>FUN_140749c20</c> with its delete flag).
    /// The original runs it when it builds a human's inventory, when a leg is severed (<c>FUN_14064edc0</c>, parts 2 and 3) and for every character
    /// when the new game's editor closes (<c>FUN_1405f5d10</c>); Meitou calls it for the last two (<see cref="PopulationSystem"/>'s limb queue,
    /// <see cref="Editing.CharacterEditing.EndCreation"/>: a race switched in the editor keeps the old race's clothes until then), as a built
    /// inventory never has a worn item in a closed section.
    /// </summary>
    public static void ValidateSections(World world, int slot, CharacterCold cold)
    {
        if (cold.Inventory is not { } inventory) return;
        foreach (string section in ClosableSections)
        {
            if (!SectionClosed(cold, section)) continue;
            if (section == "boots" && cold.Race is { NoShoes: false } && inventory.Items.Find(i => i.Section == section) is { } boots)
            {
                inventory.Items.Remove(boots);
                HeldItems.DropAhead(world, slot, boots);
            }
            inventory.Items.RemoveAll(i => i.Section == section && !OpenedForItem(cold, section, i.Record));
        }
    }

    /// <summary>
    /// The sections a race or a missing limb can close (<see cref="ValidateSections"/>).
    /// </summary>
    static readonly string[] ClosableSections = ["shirt", "head", "boots"];

    /// <summary>
    /// Whether items may be moved into <paramref name="section"/>: the main grid, a backpack's contents or an equipment section.
    /// </summary>
    public static bool IsMovableSection(string section) => IsGridSection(section) || IsEquipmentSection(section);
    /// <summary>
    /// Whether <paramref name="section"/> is a plain grid, where an item may lie turned (<see cref="ItemInstance.Rotated"/>): the main grid (a
    /// character's, a stock's, a storage's or a container's) or a backpack's contents.
    /// </summary>
    public static bool IsGridSection(string section) => section is "main" or "backpack_content";
    /// <summary>
    /// A fitted prosthetic's section (<see cref="Meitou.Data.Gameplay.Bodies.LimbReplacement.SlotOf"/>): the limbs window's slots; not traded, not
    /// saved with the inventory.
    /// </summary>
    public static bool IsLimbSection(string section) => LimbSlotOf(section) >= 0;
    /// <summary>
    /// The limb slot (0 left arm, 1 right arm, 2 left leg, 3 right leg) of a prosthetic section; -1 for other sections.
    /// </summary>
    public static int LimbSlotOf(string section)
            => section switch { "left_arm_replace" => 0, "right_arm_replace" => 1, "left_leg_replace" => 2, "right_leg_replace" => 3, _ => -1 };

    /// <summary>
    /// Fits a prosthetic <paramref name="unit"/> onto the stump of its limb slot, worn in that slot's section (a right click on it, a debug give with
    /// equip). Server recovery also accepts crushed limbs. True when fitted, false for an occupied section, null for an incompatible item or limb.
    /// </summary>
    internal static bool? TryFitLimb(Inventory root, ItemInstance unit, CharacterCold cold, ItemFactory items, bool allowCrushed = false)
    {
        if (unit.Type != FcsRecordType.LimbReplacement || items.Limb(unit.Record) is not { LimbSlot: >= 0 and <= 3 } limb) return null;
        if (cold.Medical?.LimbPart(limb.LimbSlot) is not { } part) return null;
        if (part.Limb != Bodies.LimbState.Stump && !(allowCrushed && part.Limb == Bodies.LimbState.Crushed)) return null;

        string section = Data.Gameplay.Bodies.LimbReplacement.SlotOf(limb.LimbSlot);
        if (root.Items.Exists(i => i.Section == section)) return false;

        (unit.Section, unit.X, unit.Y) = (section, 0, 0);
        root.Items.Add(unit);
        cold.Medical.FitReplacement(limb, unit, unit.LimbDamage, unit.LimbWear, unit.LimbStun);
        (unit.LimbDamage, unit.LimbWear, unit.LimbStun) = (0, 0, 0);
        return true;
    }

    /// <summary>
    /// Engine slot capacities, in inventory cells, a mod slot's its own (<see cref="ModSlots"/>). Clothing and backpack slots hold one item.
    /// </summary>
    public static (int Width, int Height) SectionSize(string section) => section switch
    {
        "back" => (10, 2),
        "hip" => (7, 1),
        "backpack_attach" => (5, 4),
        "shirt" or "boots" => (4, 2),
        "head" => (4, 3),
        "legs" => (4, 5),
        "armour" => (4, 6),
        "belt" => (2, 2),
        _ => ModSlots.Of(section) is { } mod ? (mod.Width, mod.Height) : (0, 0),
    };

    /// <summary>
    /// Puts one unit into the equipment slot that takes it when that is free (the trade window's right click, <c>FUN_140713d20</c>: sections that
    /// accept the item's slot type are tried before the general grids): weapons the first free cell of <c>back</c>, then <c>hip</c>; armour its
    /// <see cref="ItemInstance.EquipmentSection"/> when nothing is worn there. The order of two matching sections is <b>Unknown</b>. Bags are not
    /// equipped here: the trade moves them whole, into a free <c>backpack_attach</c> first (engine choice, docs/simulation.md). False: no slot, the
    /// caller places it in a grid. Nothing is worn that the wearer (<paramref name="wearer"/>; null: no check) may not wear (its race:
    /// <see cref="ItemInstance.WearableBy"/>), nor in a section closed for it (<see cref="SectionClosed"/>).
    /// </summary>
    public static bool TryEquip(Inventory root, ItemInstance item, CharacterCold? wearer = null)
    {
        // Worn, an item lies as its record has it: a turned one is tried upright, and stays turned when no slot takes it.
        bool turned = item.Rotated;
        item.Rotated = false;
        if (EquipUpright(root, item, wearer)) return true;

        item.Rotated = turned;
        return false;
    }

    /// <summary>
    /// <see cref="TryEquip"/> for an item lying upright.
    /// </summary>
    static bool EquipUpright(Inventory root, ItemInstance item, CharacterCold? wearer)
    {
        if (item.Quantity != 1 || EquipCell(root, item, item.Width, item.Height, wearer) is not var (section, x, y)) return false;

        item.Section = section;
        item.X = x;
        item.Y = y;
        root.Items.Add(item);
        return true;
    }

    /// <summary>
    /// The equipment slot and cell <see cref="TryEquip"/> puts one unit of <paramref name="item"/> in, lying upright as
    /// <paramref name="w"/> x <paramref name="h"/> (a dry run, nothing changes); null: none takes it.
    /// </summary>
    static (string Section, int X, int Y)? EquipCell(Inventory root, ItemInstance item, int w, int h, CharacterCold? wearer)
    {
        if (w <= 0 || h <= 0) return null;

        string[] sections = item.AttachSlot == (int)AttachSlot.Weapon ? ["back", "hip"]
            : SlotSection(item.AttachSlot) is { } worn && worn != "backpack_attach" ? [worn] : [];
        foreach (string section in sections)
        {
            if (SectionClosedFor(wearer, section, item) || SectionFull(root, section) || !WearableBy(item, wearer, section)) continue;
            if (!LiesInCells(section))
            {
                if (root.Items.Any(i => i.Section == section)) continue;
                return (section, 0, 0);
            }

            var size = SectionSize(section);
            var cell = Enumerable.Range(0, Math.Max(0, size.Height - h + 1))
                .SelectMany(cy => Enumerable.Range(0, Math.Max(0, size.Width - w + 1)).Select(cx => (X: cx, Y: cy)))
                .Cast<(int X, int Y)?>()
                .FirstOrDefault(c => root.IsFree(section, c!.Value.X, c.Value.Y, w, h));
            if (cell is { } free) return (section, free.X, free.Y);
        }
        return null;
    }

    /// <summary>
    /// Whether <paramref name="item"/> may go into a bag: anything but a container holding items (a bag goes inside a bag only empty,
    /// docs/simulation.md "Items and eating").
    /// </summary>
    public static bool FitsInBag(ItemInstance item) => item.Contents is not { Items.Count: > 0 };

    /// <summary>
    /// Whether <paramref name="item"/> may go into the bag <paramref name="bag"/> (none: any bag): <see cref="FitsInBag(ItemInstance)"/>, and the
    /// bag is one a mod lets keep it (<see cref="Meitou.Data.Gameplay.ItemKeeping"/>).
    /// </summary>
    public static bool FitsInBag(ItemInstance item, ItemInstance? bag) => FitsInBag(item) && (bag is null || KeptIn(bag.Record, item));

    /// <summary>
    /// Whether the bag, container or building <paramref name="holder"/> (its record id) may keep <paramref name="item"/> and whatever the item
    /// holds (<see cref="Data.Gameplay.ItemKeeping"/>): a bag holding an item kept out of it stays out too.
    /// </summary>
    public static bool KeptIn(string holder, ItemInstance item) =>
        Meitou.Data.Gameplay.ItemKeeping.Holds(holder, item.Record) && (item.Contents is not { } contents || contents.Items.All(i => KeptIn(holder, i)));

    /// <summary>
    /// Always null: a building's or a container's grid takes a bag holding items, as the original's does (it refuses one only into a CONTAINER's
    /// inventory, <see cref="SlotRefusal(string, ItemInstance, bool)"/> with <c>backpack_content</c>). Kept for built mods.
    /// </summary>
    [Obsolete("A building's grid takes a bag holding items: ask SlotRefusal with the receiving section.")]
    public static string? SiteGridRefusal(ItemInstance item) => null;

    /// <summary>
    /// Whether <see cref="MoveInto"/> would place one unit of <paramref name="item"/> in <paramref name="into"/> (a dry run, nothing changes): the
    /// worn bag first when <paramref name="bagFirst"/> (never a container holding items), then a free equipment or bag slot, then the main grid,
    /// the unit no death item (as it arrives, so it joins the stacks it tops up). The trade window's right click asks the taker's inventory, else its
    /// backpack, before the steal roll and refuses the take without room (<c>FUN_140713d20</c>: <c>Inventory</c> slot 4 <c>FUN_14074afa0</c>
    /// before <c>Character</c> slot 83 <c>FUN_140794810</c>, <b>Verified</b> decompile), so a full thief gets no roll.
    /// </summary>
    public static bool HasRoomFor(Inventory into, ItemInstance item, bool bagFirst, CharacterCold? wearer = null)
    {
        int w = item.Rotated ? item.Height : item.Width;
        int h = item.Rotated ? item.Width : item.Height;
        return bagFirst && FitsInBag(item, into.Backpack) && into.Backpack?.Contents is { } bag && bag.HasRoomIn("backpack_content", item, ignoreDeath: true)
            || EquipCell(into, item, w, h, wearer) is not null
            || CanWearBag(into, item, wearer)
            || !MainClosed(wearer) && into.HasRoomIn("main", item, ignoreDeath: true);
    }

    /// <summary>
    /// Moves the item of <paramref name="token"/> within <paramref name="root"/> to <paramref name="section"/> at (<paramref name="x"/>,
    /// <paramref name="y"/>); prosthetic sections allowed; false when it cannot go there.
    /// </summary>
    public static bool Move(Inventory root, InventoryItemToken token, string section, int x, int y, CharacterCold? wearer = null)
            => Transfer(root, token, root, section, x, y, limbs: true, wearer);

    /// <summary>
    /// A right click's unit count for <paramref name="item"/>: money is never split (<c>FUN_140713d20</c> skips the one-unit split for item function
    /// 14), so 0, the whole stack, whatever Shift says.
    /// </summary>
    public static int ClickCount(ItemInstance item, int count) => item.ItemFunction == PlayerSystem.MoneyFunction ? 0 : count;

    /// <summary>
    /// Moves at most <paramref name="count"/> units (0: all) of <paramref name="item"/>, held directly by <paramref name="owner"/>, into
    /// <paramref name="into"/> where they first fit (<see cref="Inventory.Add"/>: stacks of it, then free cells); what does not fit stays where it
    /// was. Returns the units moved. A right click into a storage or container moves one unit this way, with Shift the stack (docs/game/ui-input.md,
    /// the input tables); into a character it is <see cref="MoveInto"/>.
    /// </summary>
    public static int MoveUnits(Inventory owner, ItemInstance item, int count, Inventory into)
            => MoveUnits(owner, item, count, into, "main");

    /// <summary>
    /// As <see cref="MoveUnits(Inventory, ItemInstance, int, Inventory)"/>, placing into <paramref name="section"/> (<see cref="Inventory.Add"/> when
    /// <c>main</c>, else <see cref="Inventory.AddTo"/>).
    /// </summary>
    public static int MoveUnits(Inventory owner, ItemInstance item, int count, Inventory into, string section)
    {
        bool Add(ItemInstance i) => section == "main" ? into.Add(i) : into.AddTo(section, i);
        if (count <= 0 || count >= item.Quantity)
        {
            int before = item.Quantity, at = owner.Items.IndexOf(item);
            if (at < 0) return 0;
            owner.Items.RemoveAt(at);
            bool death = item.Death;
            item.Death = false;   // leaving its owner, it is no longer a death item
            if (Add(item)) return before;
            item.Death = death;
            if (item.Quantity > 0) owner.Items.Insert(at, item);
            return before - item.Quantity;
        }
        var unit = item.WithQuantity(count);
        unit.Death = false;
        int moved = Add(unit) ? count : count - unit.Quantity;
        item.Quantity -= moved;
        return moved;
    }

    /// <summary>
    /// Moves the item <paramref name="token"/> names in <paramref name="from"/> to <paramref name="section"/> at (<paramref name="x"/>,
    /// <paramref name="y"/>) of <paramref name="into"/>: the same inventory (<see cref="Move"/>) or another character's (the loot window), by the
    /// same rules. Prosthetic sections only with <paramref name="limbs"/>. False, nothing moved: the token is stale or the place does not take the
    /// item (an equipment or prosthetic section also one whose race <paramref name="wearer"/> may not wear, or a section closed for it; null: no
    /// check).
    /// </summary>
    public static bool Transfer(Inventory from, InventoryItemToken token, Inventory into, string section, int x, int y, bool limbs = false,
            CharacterCold? wearer = null)
    {
        // Outside the grids an item lies as its record has it: a turned one is tried upright, and stays turned when the place refuses it.
        var moved = HeldItems.Find(from.All(), token);
        bool turned = moved?.Rotated == true;
        if (moved is not null && !IsGridSection(section)) moved.Rotated = false;
        if (TransferAsLying(from, token, into, section, x, y, limbs, wearer)) return true;

        if (moved is not null) moved.Rotated = turned;
        return false;
    }

    /// <summary>
    /// <see cref="Transfer"/> with the item's footprint as it lies now.
    /// </summary>
    static bool TransferAsLying(Inventory from, InventoryItemToken token, Inventory into, string section, int x, int y, bool limbs,
            CharacterCold? wearer)
    {
        var item = HeldItems.Find(from.All(), token);
        bool Movable(string s) => IsMovableSection(s) || limbs && IsLimbSection(s);
        if (item is null || !Movable(item.Section) || !Movable(section)) return false;
        if (item.LockedOn && (section != item.Section || into != from)) return false;   // worn locked shackles stay on
        var owner = from.Items.Contains(item) ? from : from.Backpack?.Contents;
        var target = section == "backpack_content" ? into.Backpack?.Contents : into;

        // A bag cannot contain itself or another container; moving it preserves all its contents.
        if (section == "backpack_content" && item.Contents is not null) return false;
        var size = LiesInCells(section) ? SectionSize(section) : IsEquipmentSection(section) || IsLimbSection(section)
                ? (item.Width, item.Height) : (target?.Width ?? 0, target?.Height ?? 0);
        if (owner is null || target is null || !owner.Items.Contains(item) || x < 0 || y < 0 || item.Width <= 0 || item.Height <= 0 ||
            x > size.Item1 - item.Width || y > size.Item2 - item.Height || item.Quantity > target.LimitOf(item)) return false;
        if ((IsEquipmentSection(section) || IsLimbSection(section)) && !WearableBy(item, wearer, section)) return false;
        if (SectionClosedFor(wearer, section, item) || section == "main" && MainClosed(wearer)) return false;
        if (IsEquipmentSection(section))
        {
            if (SectionSlot(section) != item.AttachSlot || item.Quantity != 1 || SectionFull(target, section, item))
                return false;
            if (!LiesInCells(section) && (x != 0 || y != 0 || target.Items.Any(i => i != item && i.Section == section)))
                return false;
        }

        // A prosthetic slot holds one LIMB_REPLACEMENT; whether it fits the limb is the caller's check (PlayerState).
        if (IsLimbSection(section)
                && (item.Type != FcsRecordType.LimbReplacement || item.Quantity != 1 || x != 0 || y != 0
                        || target.Items.Any(i => i != item && i.Section == section)))
            return false;
        foreach (var other in target.Items)
            if (other != item && other.Section == section && x < other.X + other.Width && other.X < x + item.Width && y < other.Y + other.Height
                    && other.Y < y + item.Height)
                return false;
        if (owner != target)
        {
            owner.Items.Remove(item);
            target.Items.Add(item);
        }
        if (into != from) item.Death = false;
        item.Section = section;
        item.X = x;
        item.Y = y;
        return true;
    }
    /// <summary>
    /// Meitou's item rotation (docs/game/ui-screens.md "Rotating an item"; the original has none): turns the grid item <paramref name="token"/>
    /// names in <paramref name="root"/> a quarter, its footprint's sides swapped, at its own cell when the turned footprint is free there, else at
    /// the nearest cell of its grid where it is. False, nothing changed: the token is stale, the item is square or not in a grid section, or no
    /// cell has room.
    /// </summary>
    public static bool Rotate(Inventory root, InventoryItemToken token)
    {
        var item = HeldItems.Find(root.All(), token);
        if (item is null || !IsGridSection(item.Section) || item.Width == item.Height) return false;
        if (HeldItems.HolderOf(root, item) is not { } grid) return false;

        // Out of the grid while its new place is looked for, so its own cells count as free; back at its index, which the windows' tokens name.
        int at = grid.Items.IndexOf(item);
        grid.Items.RemoveAt(at);
        item.Rotated = !item.Rotated;
        var free = NearestFree(grid, item);
        if (free is var (x, y)) (item.X, item.Y) = (x, y);
        else
            item.Rotated = !item.Rotated;

        grid.Items.Insert(at, item);
        return free is not null;
    }

    /// <summary>
    /// The free cell of <paramref name="grid"/> nearest <paramref name="item"/>'s own where its footprint as it lies fits (its own first, then by
    /// rows); null when none has room.
    /// </summary>
    static (int X, int Y)? NearestFree(Inventory grid, ItemInstance item)
    {
        (int X, int Y)? best = null;
        long bestDistance = long.MaxValue;
        for (int y = 0; y + item.Height <= grid.Height; y++)
        {
            for (int x = 0; x + item.Width <= grid.Width; x++)
            {
                long distance = (long)(x - item.X) * (x - item.X) + (long)(y - item.Y) * (y - item.Y);
                if (distance >= bestDistance || !grid.IsFree(item.Section, x, y, item.Width, item.Height)) continue;

                (best, bestDistance) = ((x, y), distance);
            }
        }

        return best;
    }

    /// <summary>
    /// ARRANGE (<c>FUN_14070f740</c>, <b>Observed</b>): every grid section (the main grid and the worn bag's) is emptied and its items added again
    /// through the auto-add (<see cref="Inventory.AddTo"/>: partial stacks merge) in a sorted order: first by the longer side of the footprint, then
    /// by its area, then by its width, largest first (a stable sort); the first order in which everything fits is kept, otherwise every item goes
    /// back where it was (false).
    /// </summary>
    public static bool Arrange(Inventory root) => Arrange([(root, "main"), (root.Backpack?.Contents, "backpack_content")]);

    /// <summary>
    /// The ARRANGE button of one window (<c>FUN_14070f740</c>, <b>Observed</b>: it arranges only the inventory its window shows, its vtable
    /// <c>+0x70</c>): the main grid, or the worn bag's when <paramref name="bag"/>; as <see cref="Arrange(Inventory)"/> otherwise.
    /// </summary>
    public static bool Arrange(Inventory root, bool bag) =>
        Arrange(bag ? [(root.Backpack?.Contents, "backpack_content")] : [(root, "main")]);

    /// <summary>
    /// An arrange the game runs, as a code mod sees it (docs/modding.md "Inventory arrange"): <paramref name="root"/>'s main grid and worn bag
    /// (<paramref name="bag"/> null), only the bag (true) or only the main grid (false), for the window of <paramref name="owner"/> because of
    /// <paramref name="reason"/>. The world's <see cref="IInventoryArrangeFilter"/>s are asked first; without one that arranges it is the game's
    /// (<see cref="Arrange(Inventory)"/>, <see cref="Arrange(Inventory, bool)"/>, which never ask the filters). True when arranged.
    /// </summary>
    public static bool Arrange(World world, Inventory root, ItemOwner owner, InventoryArrangeReason reason, bool? bag = null)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(root);

        (Inventory? Grid, string Section)[] sections = bag switch
        {
            null => [(root, "main"), (root.Backpack?.Contents, "backpack_content")],
            true => [(root.Backpack?.Contents, "backpack_content")],
            false => [(root, "main")],
        };

        return world.ArrangeFilters.Active && world.ArrangeFilters.Arrange(world, Ask(world, root, owner, reason, sections)) || Arrange(sections);
    }

    /// <summary>
    /// As <see cref="Arrange(World, Inventory, ItemOwner, InventoryArrangeReason, bool?)"/>, arranging only <paramref name="section"/> of
    /// <paramref name="grid"/> (e.g. a ground bag's <c>backpack_content</c>).
    /// </summary>
    internal static bool ArrangeSection(World world, Inventory grid, string section, ItemOwner owner, InventoryArrangeReason reason)
    {
        (Inventory? Grid, string Section)[] sections = [(grid, section)];
        return world.ArrangeFilters.Active && world.ArrangeFilters.Arrange(world, Ask(world, grid, owner, reason, sections)) || Arrange(sections);
    }

    /// <summary>
    /// The filters' ask for an arrange of <paramref name="sections"/> (the missing grids left out).
    /// </summary>
    static InventoryArrangeAsk Ask(World world, Inventory root, ItemOwner owner, InventoryArrangeReason reason,
        (Inventory? Grid, string Section)[] sections)
    {
        var grids = sections.Where(s => s.Grid is not null).Select(s => new ArrangeGrid(s.Grid!, s.Section)).ToArray();
        return new InventoryArrangeAsk(world.Tick, root, owner, reason, grids, Merged: false);
    }

    /// <summary>
    /// Arranges <paramref name="sections"/> (a grid and the section of it arranged; a missing grid is skipped) as <see cref="Arrange(Inventory)"/>.
    /// </summary>
    static bool Arrange((Inventory? Grid, string Section)[] sections)
    {
        var grids = new List<(Inventory Grid, string Section, ItemInstance[] Items)>();
        foreach (var (grid, section) in sections)
            if (grid is not null) grids.Add((grid, section, [.. grid.Items]));
        var saved = grids.SelectMany(g => g.Items).Select(i => (Item: i, i.X, i.Y, i.Quantity, i.Charges, i.Buyback)).ToArray();
        void Restore()
        {
            foreach (var g in grids)
            {
                g.Grid.Items.Clear();
                g.Grid.Items.AddRange(g.Items);
            }
            // The buy-back receipt after the quantity, whose setter trims it.
            foreach (var old in saved)
            {
                (old.Item.X, old.Item.Y, old.Item.Quantity, old.Item.Charges) = (old.X, old.Y, old.Quantity, old.Charges);
                old.Item.Buyback = old.Buyback;
            }
        }
        Func<ItemInstance, long>[] orders = [i => Math.Max(i.Width, i.Height), i => i.Width * (long)i.Height, i => i.Width];
        foreach (var order in orders)
        {
            bool fits = true;
            foreach (var (grid, section, all) in grids)
            {
                var items = all.Where(i => i.Section == section).OrderByDescending(order).ToArray();
                grid.Items.RemoveAll(i => i.Section == section);
                foreach (var item in items)
                    if (item.Width <= 0 || item.Height <= 0 || !grid.AddTo(section, item))
                    {
                        fits = false;
                        break;
                    }
                if (!fits) break;
            }
            if (fits) return true;
            Restore();
        }
        return false;
    }

    /// <summary>
    /// The types that never stack (<c>FUN_14075e090</c>): WEAPON, ARMOUR, CONTAINER, MAP_ITEM, CROSSBOW, LIMB_REPLACEMENT; the others stack up to
    /// their record's <c>stackable</c>.
    /// </summary>
    public static bool NeverStacks(FcsRecordType type) =>
        type is FcsRecordType.Weapon or FcsRecordType.Armour or FcsRecordType.Container or FcsRecordType.MapItem or FcsRecordType.Crossbow
                or FcsRecordType.LimbReplacement;

    /// <summary>
    /// Whether a held item joins the item it is dropped on (<c>FUN_140715560</c>): same record (so type), company and material (Item vfunc 0x2a0,
    /// <c>FUN_14075d510</c>, <b>Verified</b> by decompile; quality is not compared) and the same stolen mark (<c>FUN_14075d470</c>: the owner hands
    /// equal, <b>Verified</b> with the Kenshi harness), of a type that stacks; Meitou also keeps death and differently mod-tagged items apart, as
    /// <see cref="Inventory.Add"/> does. Unique items join ordinary ones, as in the original (<see cref="Inventory.SameStack"/>).
    /// </summary>
    public static bool Stackable(ItemInstance a, ItemInstance b) => !NeverStacks(a.Type) && a.Record == b.Record && a.MaterialId == b.MaterialId
            && a.CompanyId == b.CompanyId
        && a.Tags == b.Tags && a.Mark == b.Mark && a.Death == b.Death && a.Contents is null && b.Contents is null;

    /// <summary>
    /// The original's stack join (<c>FUN_14075e220</c>, <b>Verified</b> by decompile): <paramref name="from"/>'s units and charges go into
    /// <paramref name="into"/>. The two partly used units pool their charges: one unit when they fit in one, else a full one and the rest.
    /// <paramref name="into"/> keeps the units up to <paramref name="limit"/>, all full when it is cut there; <paramref name="from"/> keeps what is
    /// left, the partly used unit with it (0 units: nothing is left). So two half-used first aid kits, which do not stack, make one full kit. The
    /// units <paramref name="into"/> gains bring their buy-back receipt (<see cref="TradeReceipt.Join"/>).
    /// </summary>
    public static void Join(ItemInstance into, ItemInstance from, int limit)
    {
        int had = into.Quantity;
        var receipt = from.Buyback;
        int units = into.Quantity + from.Quantity;
        float part = into.Charges;

        // An item of a single charge has no partly used unit (as JoinPart).
        if (into.MaxCharges > 1)
        {
            float pooled = into.Charges + from.Charges;
            bool oneUnit = pooled <= into.MaxCharges;
            if (oneUnit) units--;
            part = oneUnit ? pooled : pooled - into.MaxCharges;
        }

        int kept = Math.Min(units, limit);
        bool cut = units > kept;
        into.Quantity = kept;
        into.Buyback = TradeReceipt.Join(into.Buyback, receipt?.Take(kept - had));
        from.Quantity = units - kept;
        if (into.MaxCharges <= 1) return;

        into.Charges = cut ? into.MaxCharges : part;
        if (cut) from.Charges = part;
    }

    /// <summary>
    /// Moves <paramref name="units"/> of <paramref name="from"/> onto the stack <paramref name="into"/>, their buy-back receipt with them. Partial
    /// charges combine: a stack is full units and one partly used one (its <see cref="ItemInstance.Charges"/>), so when the last of
    /// <paramref name="from"/> moves, its part joins <paramref name="into"/>'s; two parts that fit in one unit make one.
    /// </summary>
    public static void Merge(ItemInstance into, ItemInstance from, int units) => Merge(into, from, units, from.Buyback?.Take(units));

    /// <summary>
    /// The one way units move onto another stack of their kind (<see cref="Merge(ItemInstance, ItemInstance, int)"/>), with the moved units'
    /// <paramref name="receipt"/> given: their own, or a trade's new one when the move is a deal. It joins the stack's
    /// (<see cref="TradeReceipt.Join"/>); never add units to a stack by hand.
    /// </summary>
    internal static void Merge(ItemInstance into, ItemInstance from, int units, TradeReceipt? receipt)
    {
        if (units <= 0) return;

        bool last = units >= from.Quantity;
        into.Quantity += units;
        into.Buyback = TradeReceipt.Join(into.Buyback, receipt);
        from.Quantity -= units;
        if (last) JoinPart(into, from.Charges);
    }

    /// <summary>
    /// Joins the partly used unit of a stack whose last units just moved onto <paramref name="into"/> (its <paramref name="charges"/>) with
    /// <paramref name="into"/>'s own: two parts that fit in one unit make one, else one unit is full and the rest is the part. An item of a
    /// single charge has no part.
    /// </summary>
    public static void JoinPart(ItemInstance into, float charges)
    {
        if (into.MaxCharges <= 1) return;

        float combined = into.Charges + charges;
        if (combined <= into.MaxCharges) into.Quantity--;
        into.Charges = combined <= into.MaxCharges ? combined : combined - into.MaxCharges;
    }

    /// <summary>
    /// Whether a section takes an item, the section half of <c>FUN_14074bc30</c>: the grids (<c>main</c>, <c>backpack_content</c>) anything, but a
    /// bag only empty into a bag; a prosthetic slot a LIMB_REPLACEMENT; an equipment section an item whose attach slot is the section's type
    /// (<see cref="SectionSlot"/>, <see cref="ItemInstance.AttachSlot"/>), whatever its record type (a bag's inner inventory is never looked at).
    /// Before the slot type, a section other than the grids checks the wearer's race (<paramref name="wearable"/> false: "Can't wear that item.";
    /// <c>RaceLimiter</c>). Null: taken; otherwise the refusal ("" silent).
    /// </summary>
    public static string? SlotRefusal(string section, ItemInstance item, bool wearable = true) =>
        SlotRefusal(section, item.Type, item.AttachSlot, item.Contents?.Items.Count ?? -1, wearable);

    /// <summary>
    /// As <see cref="SlotRefusal(string, ItemInstance, bool)"/> for an item of <paramref name="type"/> and <paramref name="attachSlot"/> holding
    /// <paramref name="bagItems"/> items (-1: the item is not a bag).
    /// </summary>
    public static string? SlotRefusal(string section, FcsRecordType type, int attachSlot, int bagItems, bool wearable = true)
    {
        if (section == "backpack_content")
            return bagItems > 0 ? "Container cannot be placed here unless it is empty." : null;
        if (section == "main") return null;
        if (!wearable) return "Can't wear that item.";
        bool takes = IsLimbSection(section) ? type == FcsRecordType.LimbReplacement : SectionSlot(section) == attachSlot;
        return takes ? null : "Invalid container type.";
    }

    /// <summary>
    /// An equipment section's type, the attach slot its items must have (<c>CharacterHuman::setupInventorySections</c> <c>FUN_14062c4e0</c>,
    /// <b>Verified</b> by disassembly): <c>hip</c> and <c>back</c> 0 (Weapon), <c>head</c> 3, <c>armour</c> 5, <c>legs</c> 6, <c>shirt</c> 8,
    /// <c>boots</c> 9, <c>backpack_attach</c> 12, <c>belt</c> 14, a mod's its <see cref="ModSlot.FcsSlot"/>; null for any other section.
    /// </summary>
    public static int? SectionSlot(string section) => section switch
    {
        "back" or "hip" => (int)AttachSlot.Weapon,
        "head" => (int)AttachSlot.Hat,
        "armour" => (int)AttachSlot.Body,
        "legs" => (int)AttachSlot.Legs,
        "shirt" => (int)AttachSlot.Shirt,
        "boots" => (int)AttachSlot.Boots,
        "backpack_attach" => (int)AttachSlot.Backpack,
        "belt" => (int)AttachSlot.Belt,
        _ => ModSlots.Of(section)?.FcsSlot,
    };

    /// <summary>
    /// The one way from an equipment slot to its section, for the replica's grids too: the single section whose type is <paramref name="slot"/>
    /// (<see cref="SectionSlot"/>), a mod's slots with it; null for the Weapon slot (two sections) and a slot no section has.
    /// </summary>
    internal static string? SlotSection(int slot) => (AttachSlot)slot switch
    {
        AttachSlot.Hat => "head",
        AttachSlot.Body => "armour",
        AttachSlot.Legs => "legs",
        AttachSlot.Shirt => "shirt",
        AttachSlot.Boots => "boots",
        AttachSlot.Backpack => "backpack_attach",
        AttachSlot.Belt => "belt",
        _ => ModSlots.SectionOf(slot),
    };

    /// <summary>
    /// A section holding one item whatever its footprint (clothing, the bag slot, the prosthetic slots, a mod slot of one item); the others are
    /// grids.
    /// </summary>
    public static bool IsSingleSlot(string section) => IsLimbSection(section) || IsEquipmentSection(section) && !LiesInCells(section);

    /// <summary>
    /// An equipment section whose items lie in its cells at their footprints: <c>back</c>, <c>hip</c> and a mod slot of several items
    /// (<see cref="ModSlot.MaxItems"/>).
    /// </summary>
    public static bool LiesInCells(string section) => section is "back" or "hip" || ModSlots.IsMultiItem(section);

    /// <summary>
    /// Whether a mod slot of several items (<see cref="ModSlot.MaxItems"/>) in <paramref name="root"/> holds as many as it may, not counting
    /// <paramref name="except"/> (an item moving within it); false for every other section.
    /// </summary>
    public static bool SectionFull(Inventory root, string section, ItemInstance? except = null) =>
        ModSlots.IsMultiItem(section) && SectionFull(section, root.Items.Count(i => i != except && i.Section == section));

    /// <summary>
    /// The one count of a mod slot of several items (<see cref="ModSlot.MaxItems"/>), for the replica's grids too: whether one holding <paramref
    /// name="held"/> items is full; false for every other section.
    /// </summary>
    internal static bool SectionFull(string section, int held) => ModSlots.Of(section) is { MaxItems: > 1 } slot && held >= slot.MaxItems;

    /// <summary>
    /// Places <paramref name="item"/> into <paramref name="into"/>'s grids (<see cref="Inventory.Add"/>), honouring
    /// <see cref="MainClosed"/>; if nothing fit, equips a single unit into a free matching equipment or bag slot
    /// (<see cref="TryEquip"/>, <see cref="TryWearBag"/>). Sets <paramref name="worn"/> when the item was equipped.
    /// </summary>
    internal static bool AddOrEquip(Inventory into, ItemInstance item, CharacterCold? wearer, out bool worn)
    {
        worn = false;
        int before = item.Quantity;
        if (into.Add(item, MainClosed(wearer))) return true;
        if (item.Quantity != before) return false;

        worn = TryEquip(into, item, wearer) || TryWearBag(into, item, wearer);
        return worn;
    }

    /// <summary>
    /// The right click's move into another character (<c>FUN_140713d20</c>, its target <c>FUN_14070dcd0</c>): one unit at a time, at most <paramref
    /// name="count"/> (0: until one fails), each into the target's open bag window first (<paramref name="bagFirst"/>; a container holding items
    /// never, <see cref="FitsInBag"/>), then its character window: the slots of the item's type (<see cref="TryEquip"/>; a bag its free bag slot,
    /// <see cref="TryWearBag"/>, so a pack animal, whose grid is shut, is given its pack, #1022), then the main grid, stacks
    /// of it first (<see cref="Inventory.AddTo"/>). Leaving its owner a unit is no longer a death item. Returns the units moved; <paramref
    /// name="equipped"/>: one was worn. <paramref name="bagOnly"/>: only into the target's worn bag, nowhere else.
    /// </summary>
    public static int MoveInto(Inventory owner, ItemInstance item, int count, Inventory into, bool bagFirst, out bool equipped,
            CharacterCold? wearer = null, bool bagOnly = false)
    {
        equipped = false;
        int want = count <= 0 ? item.Quantity : Math.Min(count, item.Quantity), moved = 0;
        while (moved < want)
        {
            bool last = item.Quantity <= 1;
            int at = owner.Items.IndexOf(item);
            if (at < 0) break;
            var unit = last ? item : item.WithQuantity(1);
            bool death = unit.Death;
            if (last) owner.Items.RemoveAt(at);
            unit.Death = false;
            bool worn = false;
            bool intoBag = FitsInBag(unit, into.Backpack);
            bool placed = bagOnly ? intoBag && into.Backpack?.Contents is { } only && only.AddTo("backpack_content", unit)
                : bagFirst && intoBag && into.Backpack?.Contents is { } bag && bag.AddTo("backpack_content", unit)
                        || (worn = TryEquip(into, unit, wearer) || TryWearBag(into, unit, wearer))
                        || !MainClosed(wearer) && into.AddTo("main", unit);
            if (!placed)
            {
                unit.Death = death;
                if (last) owner.Items.Insert(at, item);
                break;
            }
            equipped |= worn;
            if (!last) item.Quantity--;
            moved++;
        }
        return moved;
    }
}