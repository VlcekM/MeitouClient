using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Save;
using Meitou.Simulation.Items;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Saving;

/// <summary>
/// A saved character's kit both ways (docs/simulation.md "Saves"): the INVENTORY_ITEM_STATEs of its inventory into an <see cref="Inventory"/> and
/// back, and the worn items with its CHARACTER_APPEARANCE into the <see cref="Loadout"/> its look is drawn from.
/// </summary>
public static class SavedKit
{
    /// <summary>
    /// The sections a worn ARMOUR sits in (the save's names; docs/formats/save.md), with the mods' slots (<see cref="ModSlots"/>). <c>belt</c> takes
    /// the ARMOUR with <c>slot</c> 14 (mods put masks, goggles and robes there).
    /// </summary>
    static readonly HashSet<string> Worn = new(StringComparer.Ordinal) { "head", "shirt", "armour", "legs", "boots", "belt" };

    /// <summary>
    /// The items as an inventory, at their saved sections and cells. Items whose record the game data lacks are left out and named in
    /// <paramref name="notes"/>. The main grid is the <paramref name="owner"/>'s (<see cref="ItemFactory.MainSize"/>: 8 x 10 for a person, the
    /// vanilla screenshot's pocket grid, <b>Observed</b>, docs/game/ui-screens.md), as tall as the saved items need. A worn item the owner's
    /// <paramref name="race"/> may not wear (an animal: one whose <c>races</c> lacks it) is auto-added instead (<see cref="Fits"/>).
    /// </summary>
    public static Inventory ToInventory(IReadOnlyList<SaveItem> items, ItemFactory factory, List<string>? notes = null, GameRecord? owner = null,
        string? race = null) => ToInventory(items, factory, notes, owner, race, null);

    /// <summary>
    /// <see cref="ToInventory(IReadOnlyList{SaveItem}, ItemFactory, List{string}?, GameRecord?, string?)"/> for the loaded character
    /// <paramref name="cold"/> (null: not known), whose faction, lasting id and player mark the mods' wear rules are asked with.
    /// </summary>
    public static Inventory ToInventory(IReadOnlyList<SaveItem> items, ItemFactory factory, List<string>? notes, GameRecord? owner, string? race,
        CharacterCold? cold)
    {
        var (width, height) = ItemFactory.MainSize(owner);

        foreach (var s in items)
        {
            if (s.Section == "main" && factory.Info(s.BaseId) is { } info)
                height = Math.Max(height, s.Y + Math.Max(s.Rotated ? info.Width : info.Height, 1));
        }

        var inventory = new Inventory(width, height);
        var wearer = owner is null ? (Wearer?)null : new Wearer(race, owner.Type == FcsRecordType.AnimalCharacter, AskOf(owner, cold));
        Fill(inventory, items, factory, notes, "main", wearer);
        return inventory;
    }

    /// <summary>
    /// The items as a machine's storage grid at their saved sections and cells (<see cref="Fill"/>): at least <paramref name="width"/> x
    /// <paramref name="height"/> cells, as large as the saved cells need and with room below them for every item, so only an item overlapping
    /// another is moved and none is lost before the machine's own grid takes them.
    /// </summary>
    internal static Inventory ToGrid(IReadOnlyList<SaveItem> items, ItemFactory factory, int width, int height)
    {
        int room = 0;
        foreach (var s in items)
        {
            if (factory.Info(s.BaseId) is not { } info) continue;

            int w = Math.Max(s.Rotated ? info.Height : info.Width, 1);
            int h = Math.Max(s.Rotated ? info.Width : info.Height, 1);
            width = Math.Max(width, s.X + w);
            height = Math.Max(height, s.Y + h);
            room += Math.Max(w, h);
        }

        var inventory = new Inventory(width, height + room);
        Fill(inventory, items, factory, null, "main", null);
        return inventory;
    }

    /// <summary>
    /// The character whose inventory is loaded: its RACE id (null: not in the data, no limit), whether it is an animal (an ANIMAL_CHARACTER) and
    /// the wear rules' ask with what else is known of it (<see cref="Ask"/>'s race, animal, item and section are filled in per item).
    /// </summary>
    readonly record struct Wearer(string? Race, bool Animal, WearAsk Ask);

    /// <summary>
    /// The wear rules' ask for the loaded character made from <paramref name="owner"/>: its record, and its faction, lasting id and player mark when
    /// <paramref name="cold"/> is known.
    /// </summary>
    static WearAsk AskOf(GameRecord owner, CharacterCold? cold) =>
        (cold is null ? WearAsk.Of("", "") : WearAsks.Of(cold, "", "")) with { CharacterRecord = owner.StringId };

    /// <summary>
    /// Restores the saved items of one inventory as the original's load does (<c>FUN_14074c0e0</c>, <b>Verified</b> by decompile,
    /// docs/game/ui-screens.md "Loading a saved inventory"): each item goes to its saved section and cell; one whose cell lies outside the section,
    /// overlaps an item already placed (<c>FUN_1407466f0</c>) or whose section is occupied is auto-added instead (<see cref="Inventory.Add"/> /
    /// <see cref="Inventory.AddTo"/>), and one that finds no room is lost. The rejected items are auto-added after the rest are placed (the bag is
    /// then known), an engine choice.
    /// </summary>
    static void Fill(Inventory inventory, IReadOnlyList<SaveItem> items, ItemFactory factory, List<string>? notes, string gridSection, Wearer? wearer)
    {
        List<ItemInstance>? rejected = null;

        foreach (var s in items)
        {
            if (ItemOf(s, factory) is not { } item)
            {
                notes?.Add($"item {s.BaseId} is not in the game data; left out");
                continue;
            }

            if (s.Contents is { } contents && item.Contents is { } bag)
                Fill(bag, contents, factory, notes, "backpack_content", wearer);

            if (Fits(inventory, item, wearer)) inventory.Items.Add(item);
            else (rejected ??= []).Add(item);
        }

        if (rejected is null) return;

        foreach (var item in rejected)
        {
            string from = $"{item.Section} {item.X},{item.Y}";
            bool added = gridSection == "main" ? inventory.Add(item) : inventory.AddTo(gridSection, item);
            notes?.Add(added
                ? $"item {item.Record} did not fit at {from}; auto-added at {item.Section} {item.X},{item.Y}"
                : $"item {item.Record} did not fit at {from} and found no room; left out");
        }
    }

    /// <summary>
    /// Whether a loaded item may take its saved place: inside its grid or slot and over no item placed there. In a character's inventory
    /// (<paramref name="wearer"/> set) a section it has no slot for (a mod's slot whose mod is gone, docs/formats/save.md) takes nothing, and a
    /// worn section takes no item the wearer's race may not wear (the section check <c>FUN_14074bc30</c> asks the <c>RaceLimiter</c>,
    /// <b>Verified</b> by decompile), so its item is auto-added; a machine's storage keeps its saved sections.
    /// </summary>
    static bool Fits(Inventory inventory, ItemInstance item, Wearer? wearer)
    {
        var (w, h) = item.Section is "main" or "backpack_content" ? (inventory.Width, inventory.Height) : InventoryCommands.SectionSize(item.Section);

        if (item.Section is "main" or "backpack_content" or "back" or "hip")
        {
            return item.X >= 0 && item.Y >= 0 && item.X + item.Width <= w && item.Y + item.Height <= h
                && inventory.IsFree(item.Section, item.X, item.Y, item.Width, item.Height);
        }

        if (InventoryCommands.IsEquipmentSection(item.Section) || InventoryCommands.IsLimbSection(item.Section))
        {
            return !inventory.Items.Any(i => i.Section == item.Section)
                && (wearer is not { } who || item.WearableBy(who.Ask with { Race = who.Race ?? "", Animal = who.Animal, Section = item.Section }));
        }

        return wearer is null;
    }

    /// <summary>
    /// A saved item as an instance with a container's saved contents in its bag (a loose item's); null when the game data lacks its record.
    /// </summary>
    internal static ItemInstance? WithContents(SaveItem s, ItemFactory factory)
    {
        if (ItemOf(s, factory) is not { } item) return null;

        if (s.Contents is { } contents && item.Contents is { } bag)
            Fill(bag, contents, factory, null, "backpack_content", null);
        return item;
    }

    /// <summary>
    /// A saved item as an instance (without a container's contents); null when the game data lacks its record.
    /// </summary>
    internal static ItemInstance? ItemOf(SaveItem s, ItemFactory factory)
    {
        // A blueprint is saved as its look record with the RESEARCH as company and material (Verified, the owner's saves); the factory makes it from
        // the research.
        var research = factory.Db.Find(s.CompanyId) is { Type: FcsRecordType.Research } c
            ? c
            : factory.Db.Find(s.MaterialId) is { Type: FcsRecordType.Research } m ? m : null;
        if ((research is not null
            ? factory.Blueprint(research, s.Quantity, s.Quality)
            : factory.Create(s.BaseId, s.Quantity, s.Quality)) is not { } item)
            return null;

        item.Section = s.Section;
        item.Rotated = s.Rotated;   // after the section, which sets an item upright outside the grids (a furnace's in1 is a grid)
        item.X = s.X;
        item.Y = s.Y;

        // Meitou saves from before armour took its level from its quality have level 0 and a grade quality below 100: that quality. The original
        // saves some armour at level 0 and quality 100 (Observed, docs/game/ui-screens.md "Item tooltip"), which stays level 0.
        item.Level = s.Level == 0 && item.Type == FcsRecordType.Armour && s.Quality is > 0 and < 100 ? (int)s.Quality : s.Level;
        // "" keeps the record's material the factory gave an ITEM: Meitou saves from before ITEMs took it wrote "". Engine choice: the original
        // keeps a loaded "" (docs/formats/save.md "Item material"), so such items would never stack with the ones it makes.
        if (s.MaterialId.Length > 0) item.MaterialId = s.MaterialId;
        item.CompanyId = s.CompanyId;
        item.Crafter = s.Crafter;
        item.CrafterClan = s.CrafterClan;
        item.CrafterPlayers = s.CrafterPlayers;
        item.Uniform = s.Uniform;
        item.Tags = s.ModTag;

        // "" keeps the record's colour the factory gave: saves from before Meitou kept colours wrote "" for every item.
        item.DyeEnabled = s.DyeEnabled;
        if (s.ColourId.Length > 0) item.ColourId = s.ColourId;

        item.Charges = s.Charges;
        DropSpentUnit(item);
        item.Death = s.Death;
        item.Unique = s.Unique;
        (item.LimbDamage, item.LimbWear, item.LimbStun) = (s.Damage, s.Wear, s.Stun);

        if (s.Lock is { } l && item.Lock is { } lockState)
        {
            lockState.Hardness = l.Hardness;
            lockState.Broken = l.Broken;

            // As the building reader: level and the flag are taken only from a level above 0.
            if (l.Level > 0) (lockState.Level, lockState.Locked) = (Math.Clamp(l.Level, 0, 100), l.Locked);
        }

        item.Saved = s.Source;
        return item;
    }

    /// <summary>
    /// A stack of an item with charges saved at none left loses that used-up unit and the next starts full, as a stack drained now does
    /// (<c>FirstAidSystem.Drain</c>, <c>FeedSystem.Eat</c>): older Meitou saves keep first aid kit stacks below zero, which the kit finder
    /// skips (#1144). The original removes a kit with no charges (<c>FUN_14032dff0</c>), so its saves hold none.
    /// </summary>
    static void DropSpentUnit(ItemInstance item)
    {
        if (item.Type != FcsRecordType.Item || item.MaxCharges <= 0 || item.Charges > 0 || item.Quantity <= 1) return;

        item.Quantity--;
        item.Charges = item.MaxCharges;
    }

    /// <summary>
    /// The inventory as saved items, a container with its contents; each keeps the record it was read from (<see cref="ItemInstance.Saved"/>). Made
    /// straight into a list of the inventory's size, which a save asks of every character it writes.
    /// </summary>
    public static List<SaveItem> FromInventory(Inventory inventory)
    {
        var all = inventory.Items;
        var items = new List<SaveItem>(all.Count);
        foreach (var i in all)
            if (!InventoryCommands.IsLimbSection(i.Section)) items.Add(FromItem(i));

        return items;
    }

    /// <summary>
    /// The saved item of <paramref name="i"/>, under its own section.
    /// </summary>
    internal static SaveItem FromItem(ItemInstance i) => FromItem(i, i.Section);

    /// <summary>
    /// The saved items whose <c>ownedby</c> names a character (<see cref="ItemInstance.Owner"/>) while a save is captured: the capture writes the
    /// owner's handle on each once every character has one (null: not capturing).
    /// </summary>
    [ThreadStatic] internal static List<(SaveItem Item, StolenMark Mark)>? OwnerNotes;

    /// <summary>
    /// The factions by index while a save is captured, to name a stolen mark's faction (<see cref="SaveItem.StolenFrom"/>; null: not capturing).
    /// </summary>
    [ThreadStatic] internal static IReadOnlyList<Data.Gameplay.FactionData>? Factions;

    /// <summary>
    /// True while building comparison snapshots for unchanged-inventory checks (<see cref="MachineSave.ChangedItems"/>,
    /// <see cref="FurnitureInventorySave"/>): leaves <c>ownedby</c> untouched on items whose saved owner is still intact and skips
    /// <see cref="OwnerNotes"/>.
    /// </summary>
    [ThreadStatic] internal static bool ComparingUnchanged;

    /// <summary>
    /// The items <paramref name="build"/> makes as a comparison snapshot (<see cref="ComparingUnchanged"/>), stolen marks named by
    /// <paramref name="factions"/> when given (a load's, which sets no <see cref="Factions"/>), else by the capture's.
    /// </summary>
    internal static List<SaveItem> ComparisonSnapshot(Func<List<SaveItem>> build, IReadOnlyList<Data.Gameplay.FactionData>? factions = null)
    {
        var (comparing, capturing) = (ComparingUnchanged, Factions);
        ComparingUnchanged = true;
        if (factions is not null) Factions = factions;
        try
        {
            return build();
        }
        finally
        {
            (ComparingUnchanged, Factions) = (comparing, capturing);
        }
    }

    /// <summary>
    /// A saved item written under <paramref name="section"/> (a machine grid whose original section name is not Meitou's <c>main</c>). Its
    /// <c>ownedby</c> is the robbed character's handle, the null handle when the owner read from the save was cleared since, else the record's own;
    /// a stolen one also names the robbed faction.
    /// </summary>
    internal static SaveItem FromItem(ItemInstance i, string section)
    {
        var saved = new SaveItem
        {
            BaseId = i.Record,
            MaterialId = i.MaterialId,
            CompanyId = i.CompanyId,
            Crafter = i.Crafter,
            CrafterClan = i.CrafterClan,
            CrafterPlayers = i.CrafterPlayers,
            Uniform = i.Uniform,
            ModTag = i.Tags,
            ColourId = i.ColourId,
            DyeEnabled = i.DyeEnabled,
            Section = section,
            X = i.X,
            Y = i.Y,
            Quantity = i.Quantity,
            Level = i.Level,
            ItemFunction = i.ItemFunction,
            Quality = i.Quality,
            Charges = i.Charges,
            Source = i.Saved,
            Damage = i.LimbDamage,
            Wear = i.LimbWear,
            Stun = i.LimbStun,
            Death = i.Death,
            Unique = i.Unique,
            Rotated = i.Rotated,
            Lock = i.Lock is { } l ? new SaveItemLock(l.Level, l.EffectivelyLocked, l.Broken, l.Hardness) : null,
            Contents = i.Contents is { } bag ? FromInventory(bag) : null,
            OwnedBy = i.OwnerReplaced || (ComparingUnchanged ? i.Mark.KnowsOwner != i.OwnerFromSave : i.Mark.KnowsOwner || i.OwnerFromSave)
                ? Hand.Null
                : null,
            StolenFrom = StolenFromId(i),
        };
        if (!ComparingUnchanged && i.Mark.KnowsOwner) OwnerNotes?.Add((saved, i.Mark));

        return saved;
    }

    /// <summary>
    /// Whether the stolen mark of <paramref name="i"/> is still the one its record <paramref name="saved"/> holds (true while no
    /// <see cref="Factions"/> name it).
    /// </summary>
    internal static bool MarkAsSaved(ItemInstance i, FcsRecord saved)
    {
        if (i.OwnerReplaced || i.Mark.KnowsOwner != i.OwnerFromSave) return false;
        return Factions is null || (saved.Strings.GetValueOrDefault(SaveItem.StolenFromKey) ?? "") == (StolenFromId(i) ?? "");
    }

    /// <summary>
    /// The id of the faction <paramref name="i"/> was stolen from (<see cref="SaveItem.StolenFrom"/>); null for none, or while no
    /// <see cref="Factions"/> name it.
    /// </summary>
    static string? StolenFromId(ItemInstance i) => (uint)i.StolenFrom < (uint)(Factions?.Count ?? 0) ? Factions![i.StolenFrom].Id : null;

    /// <summary>
    /// The faction a saved item's <see cref="SaveItem.StolenFromKey"/> names (-1: none, or not in the data).
    /// </summary>
    internal static int StolenFrom(FcsRecord item, PopulationData data) =>
        item.Strings.GetValueOrDefault(SaveItem.StolenFromKey) is { Length: > 0 } id ? data.FactionIndex(id) : -1;

    /// <summary>
    /// Puts the non-natural limbs of <paramref name="medical"/> (stumps, prosthetics, crushed) and a cut-off head into <paramref name="loadout"/>.
    /// </summary>
    public static void SetLimbs(Loadout loadout, Bodies.MedicalState? medical, GameDatabase db) => SetLimbs(loadout, medical, db, null);

    /// <summary>
    /// As <see cref="SetLimbs(Loadout, Bodies.MedicalState, GameDatabase)"/>, a prosthetic whose section is in <paramref name="hiddenSlots"/>
    /// drawn as the natural limb (<see cref="ShownLimb"/>).
    /// </summary>
    public static void SetLimbs(Loadout loadout, Bodies.MedicalState? medical, GameDatabase db, IReadOnlySet<string>? hiddenSlots)
    {
        for (int k = 0; k < loadout.Limbs.Length; k++)
        {
            var limb = medical?.LimbPart(k) is { Limb: not Bodies.LimbState.Original } p
                ? new LoadoutLimb((int)p.Limb, p.Limb == Bodies.LimbState.Replaced && p.Replacement is { } r ? db.Find(r.StringId) : null,
                    Colour: ColourOf(db, p.ReplacementItem?.ColourId))
                : null;
            loadout.Limbs[k] = ShownLimb(limb, k, hiddenSlots);
        }

        loadout.Decapitated = medical?.Decapitated == true;
    }

    /// <summary>
    /// Gives <paramref name="loadout"/> the limbs saved in <paramref name="medical"/> (a MEDICAL_STATE of <paramref name="file"/>) without a
    /// <see cref="Bodies.MedicalState"/>, as <see cref="SavedLimbs.Apply"/> reads them: a replaced slot whose prosthetic record is missing is a
    /// stump.
    /// </summary>
    public static void SetLimbs(Loadout loadout, SaveFile file, FcsRecord medical, GameDatabase db) => SetLimbs(loadout, file, medical, db, null);

    /// <summary>
    /// As <see cref="SetLimbs(Loadout, SaveFile, FcsRecord, GameDatabase)"/>, a prosthetic whose section is in <paramref name="hiddenSlots"/>
    /// drawn as the natural limb (<see cref="ShownLimb"/>).
    /// </summary>
    public static void SetLimbs(Loadout loadout, SaveFile file, FcsRecord medical, GameDatabase db, IReadOnlySet<string>? hiddenSlots)
    {
        int bits = medical.Ints.GetValueOrDefault(SaveLimbs.Key);
        var fitted = SaveLimbs.Read(file, medical);

        for (int k = 0; k < loadout.Limbs.Length; k++)
        {
            int state = SaveLimbs.StateOf(bits, k);
            var prosthetic = state == 2 && fitted[k] is { } item && db.Find(item.BaseId) is { Type: FcsRecordType.LimbReplacement } record
                ? record
                : null;
            var limb = state switch
            {
                0 => null,
                2 when prosthetic is not null => new LoadoutLimb(2, prosthetic, fitted[k]!.Level, ColourOf(db, fitted[k]!.ColourId)),
                2 => new LoadoutLimb(1),
                _ => new LoadoutLimb(state),
            };
            loadout.Limbs[k] = ShownLimb(limb, k, hiddenSlots);
        }
    }

    /// <summary>
    /// How limb <paramref name="k"/> is drawn: a prosthetic whose section is hidden (<see cref="CharacterCold.HiddenSlots"/>) as the natural limb
    /// (null); a stump or crushed limb, which is no gear, as it is.
    /// </summary>
    static LoadoutLimb? ShownLimb(LoadoutLimb? limb, int k, IReadOnlySet<string>? hiddenSlots)
    {
        if (limb is not { State: (int)Bodies.LimbState.Replaced } || hiddenSlots is null) return limb;
        return hiddenSlots.Contains(Meitou.Data.Gameplay.Bodies.LimbReplacement.SlotOf(k)) ? null : limb;
    }

    /// <summary>
    /// The COLOR_DATA a saved or live item's <c>color sid</c> names (null: none or not in the data).
    /// </summary>
    static GameRecord? ColourOf(GameDatabase db, string? colourId) => ItemColours.Find(db, colourId);

    /// <summary>
    /// A copy of <paramref name="loadout"/> (to give it limbs without touching a look another character may share).
    /// </summary>
    public static Loadout Copy(Loadout loadout)
    {
        var copy = new Loadout
        {
            Seed = loadout.Seed,
            Character = loadout.Character,
            Faction = loadout.Faction,
            Race = loadout.Race,
            Female = loadout.Female,
            Appearance = loadout.Appearance,
            Generated = loadout.Generated,
            MorphIndex = loadout.MorphIndex,
            Backpack = loadout.Backpack,
            Crossbow = loadout.Crossbow,
        };
        copy.Clothing.AddRange(loadout.Clothing);
        copy.SpareCrossbows.AddRange(loadout.SpareCrossbows);
        copy.Weapons.AddRange(loadout.Weapons);
        copy.Carried.AddRange(loadout.Carried);
        loadout.Limbs.CopyTo(copy.Limbs, 0);
        copy.Decapitated = loadout.Decapitated;
        return copy;
    }

    /// <summary>
    /// Whether a CHARACTER_APPEARANCE holds a look (a head or any slider), not just the race and flags that a character without a rolled look is
    /// saved with.
    /// </summary>
    public static bool HasLook(FcsRecord? appearance) =>
        appearance is not null && (appearance.Floats.Count > 0 || appearance.Strings.TryGetValue("head", out var head) && head.Length > 0);

    /// <summary>
    /// <paramref name="rolled"/>'s clothes and weapons on the body of <paramref name="appearance"/> (its race, sex, head, hair, colours, sliders).
    /// Null when the record holds no look (<see cref="HasLook"/>) or its race is not in the data.
    /// </summary>
    public static Loadout? Wear(Loadout rolled, FcsRecord? appearance, GameDatabase db)
    {
        if (!HasLook(appearance)) return null;

        var file = new AppearanceFile { Record = appearance! };
        if (file.RaceId is not { } raceId || db.Find(raceId) is not { } race) return null;

        var loadout = new Loadout
        {
            Seed = rolled.Seed,
            Character = rolled.Character,
            Faction = rolled.Faction,
            Race = race,
            Female = file.Female,
            Appearance = file,
            Generated = true,
            MorphIndex = appearance!.Ints.GetValueOrDefault("morph index", -1),
            Backpack = rolled.Backpack,
            Crossbow = rolled.Crossbow,
        };
        loadout.Clothing.AddRange(rolled.Clothing);
        loadout.SpareCrossbows.AddRange(rolled.SpareCrossbows);
        loadout.Weapons.AddRange(rolled.Weapons);
        rolled.Limbs.CopyTo(loadout.Limbs, 0);
        return loadout;
    }

    /// <summary>
    /// GAMESTATE_CHARACTER string key holding a character's hidden equipment sections (comma-separated, sorted).
    /// </summary>
    public const string HiddenSlotsKey = "meitou hidden slots";

    /// <summary>
    /// Reads a character's hidden equipment sections from its GAMESTATE_CHARACTER record; null when absent or empty.
    /// </summary>
    public static HashSet<string>? ReadHiddenSlots(FcsRecord? state)
    {
        if (state is null || !state.Strings.TryGetValue(HiddenSlotsKey, out var raw) || raw.Length == 0) return null;

        HashSet<string>? set = null;
        foreach (string part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part.Length == 0) continue;
            set ??= new HashSet<string>(StringComparer.Ordinal);
            set.Add(part);
        }

        return set;
    }

    /// <summary>
    /// Writes <see cref="CharacterCold.HiddenSlots"/> to <paramref name="state"/>, or removes the key when no slot is hidden.
    /// </summary>
    public static void WriteHiddenSlots(FcsRecord state, CharacterCold cold)
    {
        if (cold.HiddenSlots is { Count: > 0 } hidden)
            state.Strings[HiddenSlotsKey] = string.Join(',', hidden.Order(StringComparer.Ordinal));
        else
            state.Strings.Remove(HiddenSlotsKey);
    }

    /// <summary>
    /// GAMESTATE_CHARACTER string key holding a character's headgear hair override (<c>show</c> or <c>hide</c>).
    /// </summary>
    public const string HeadgearHairKey = "meitou headgear hair";

    /// <summary>
    /// Reads a character's headgear hair override from its GAMESTATE_CHARACTER record; <see cref="HeadgearHairMode.Default"/> when absent.
    /// </summary>
    public static HeadgearHairMode ReadHeadgearHair(FcsRecord? state)
    {
        if (state is null || !state.Strings.TryGetValue(HeadgearHairKey, out var raw)) return HeadgearHairMode.Default;

        return raw switch
        {
            "show" => HeadgearHairMode.Show,
            "hide" => HeadgearHairMode.Hide,
            _ => HeadgearHairMode.Default,
        };
    }

    /// <summary>
    /// Writes <see cref="CharacterCold.HeadgearHair"/> to <paramref name="state"/>, or removes the key when default.
    /// </summary>
    public static void WriteHeadgearHair(FcsRecord state, CharacterCold cold)
    {
        switch (cold.HeadgearHair)
        {
            case HeadgearHairMode.Show:
                state.Strings[HeadgearHairKey] = "show";
                break;
            case HeadgearHairMode.Hide:
                state.Strings[HeadgearHairKey] = "hide";
                break;
            default:
                state.Strings.Remove(HeadgearHairKey);
                break;
        }
    }

    /// <summary>
    /// The loadout a saved character is drawn from: its CHARACTER_APPEARANCE (race, sex, head, hair, beard, skin, sliders: the body-file keys) and
    /// what it wears: ARMOUR in the clothing sections, the backpack, the weapons and crossbow at <c>hip</c> and <c>back</c> (company = manufacturer,
    /// material = model). Null without an appearance record or a race. <paramref name="seed"/> only names it (nothing is rolled);
    /// <paramref name="faction"/> is the wearer's (its uniform scheme).
    /// </summary>
    public static Loadout? LoadoutOf(FcsRecord? appearance, IReadOnlyList<SaveItem> items, GameDatabase db, int seed, GameRecord? faction = null) =>
        LoadoutOf(appearance, items, db, seed, faction, hiddenSlots: null);

    /// <summary>
    /// As <see cref="LoadoutOf(FcsRecord?, IReadOnlyList{SaveItem}, GameDatabase, int, GameRecord?)"/>, omitting items in
    /// <paramref name="hiddenSlots"/> from the visual look.
    /// </summary>
    public static Loadout? LoadoutOf(FcsRecord? appearance, IReadOnlyList<SaveItem> items, GameDatabase db, int seed, GameRecord? faction,
        IReadOnlySet<string>? hiddenSlots)
    {
        if (appearance is null) return null;

        var file = new AppearanceFile { Record = appearance };
        if (file.RaceId is not { } raceId || db.Find(raceId) is not { } race) return null;

        var loadout = new Loadout
        {
            Seed = seed,
            Faction = faction,
            Race = race,
            Female = file.Female,
            Appearance = file,
            Generated = true,
            MorphIndex = appearance.Ints.GetValueOrDefault("morph index", -1),
        };

        foreach (var s in items)
        {
            if (hiddenSlots is not null && hiddenSlots.Contains(s.Section)) continue;
            if (db.Find(s.BaseId) is not { } record) continue;

            GameRecord? Find(string id) => id.Length > 0 ? db.Find(id) : null;

            if (record.Type == FcsRecordType.Armour && (Worn.Contains(s.Section) || ModSlots.Of(s.Section) is not null))
            {
                loadout.Clothing.Add(new LoadoutItem(record)
                {
                    Quality = (int)s.Quality, Material = Find(s.MaterialId), Colour = ColourOf(db, s.ColourId),
                    DyeEnabled = s.DyeEnabled,
                    Section = ModSlots.Of(s.Section) is not null ? s.Section : null,
                });
            }
            else if (s.Section == "backpack_attach")
                loadout.Backpack = new LoadoutItem(record) { Quality = (int)s.Quality, Colour = ColourOf(db, s.ColourId), DyeEnabled = s.DyeEnabled };
            else if ((s.Section == "belt" || ModSlots.Of(s.Section) is not null) && record.Type == FcsRecordType.Item)
                loadout.Carried.Add(new LoadoutItem(record) { Colour = ColourOf(db, s.ColourId) });
            else if (s.Section is "hip" or "back" && record.Type is FcsRecordType.Weapon or FcsRecordType.Crossbow)
            {
                var weapon = new LoadoutWeapon(record) { Section = s.Section, Row = s.Y, Level = s.Level, Manufacturer = Find(s.CompanyId),
                    Model = Find(s.MaterialId) };
                if (record.Type != FcsRecordType.Crossbow) loadout.Weapons.Add(weapon);
                // the one a fight fires: the one on the back first (CharacterAssembly)
                else if (loadout.Crossbow is null || loadout.Crossbow.Section != "back" && weapon.Section == "back")
                {
                    if (loadout.Crossbow is { } spare) loadout.SpareCrossbows.Add(spare);
                    loadout.Crossbow = weapon;
                }
                else loadout.SpareCrossbows.Add(weapon);
            }
        }

        // Equip order: hip first, then back (the first weapon is the one a fight draws).
        loadout.Weapons.Sort((a, b) => string.CompareOrdinal(a.Section == "hip" ? "0" : "1", b.Section == "hip" ? "0" : "1"));
        return loadout;
    }
}