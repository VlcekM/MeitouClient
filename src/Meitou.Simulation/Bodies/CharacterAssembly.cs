using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Gameplay.Combat;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Items;
using Meitou.Simulation.Population;
using Meitou.Simulation.Trading;

namespace Meitou.Simulation.Bodies;

/// <summary>
/// The spawn-time assembly of a character: from its CHARACTER record and race it gets <c>Race</c>, <c>Stats</c>, <c>Medical</c>, <c>Inventory</c>,
/// <c>Fighter</c>, <c>WaterFactor</c> and the top speed of the speed chain (docs/simulation.md "Bodies", "Combat"). The population
/// system uses the instance; the race lookups are static so the save code reads the same record the same way.
/// </summary>
sealed class CharacterAssembly(PopulationData data)
{
    /// <summary>
    /// The id of the race a CHARACTER record names: its first <c>race</c> reference with a positive count, else (a list whose counts are all 0) its first reference; null when it has none. An
    /// ANIMAL_CHARACTER: <see cref="CharacterAppearance.AnimalRaceId"/>.
    /// </summary>
    public static string? RaceId(GameRecord record)
    {
        if (record.Type == FcsRecordType.AnimalCharacter) return CharacterAppearance.AnimalRaceId(record);

        var candidates = CharacterGenerator.RaceCandidates(record);

        return candidates.Count > 0 ? candidates[0].TargetStringId : null;
    }

    /// <summary>
    /// The RACE record of a character: the one its generated look was made with, else the one its record names.
    /// </summary>
    public static GameRecord? RaceRecord(GameDatabase db, string recordId, CharacterAppearance? look)
    {
        var race = look?.Race;
        if (race is null && db.Find(recordId) is { } rec && RaceId(rec) is { } id) race = db.Find(id);
        return race;
    }

    /// <summary>
    /// The <see cref="RaceData"/> of a RACE record id, read once per id into <paramref name="cache"/> (null for an id that is not a race).
    /// </summary>
    public static RaceData? RaceDataOf(GameDatabase db, string raceId, Dictionary<string, RaceData?> cache)
    {
        if (cache.TryGetValue(raceId, out var cached)) return cached;
        var race = db.Find(raceId) is { Type: FcsRecordType.Race } rec ? RaceData.From(rec, db) : null;
        cache[raceId] = race;
        return race;
    }

    /// <summary>
    /// The race record of a spawned character (see <see cref="RaceRecord"/>).
    /// </summary>
    public GameRecord? RaceOf(string recordId, CharacterAppearance? look) => RaceRecord(data.Db, recordId, look);

    /// <summary>
    /// The top speed a character starts with: the 45 of a creature without a race. A character with a race gets its real top speed from
    /// <see cref="Attach"/> (docs/game/pathfinding.md "Speed"), so the lerp over the race's speed skills that stood in for it before stats existed is
    /// gone.
    /// </summary>
    public const float StandInMaxSpeed = 45;

    /// <summary>
    /// The walk speed of a character: the race's <c>walk speed</c>, 15 without a race.
    /// </summary>
    public static float WalkSpeed(GameRecord? race) => race?.GetFloat("walk speed", 15) ?? 15;

    /// <summary>
    /// The weapons (the first of the hip and of the back section; quality the level x 0.01; which is in hand goes by the arms,
    /// <see cref="Fighter.Weapon"/>) and the worn armour (quality / 100), docs/simulation.md "Combat". The fists' length is the race's <c>fists
    /// lv1</c> WEAPON's, else <c>FISTS</c>' (docs/game/combat.md "Attack technique choice").
    /// </summary>
    Fighter MakeFighter(Inventory inventory, MedicalState? medical, string? raceId)
    {
        var combat = data.Combat;
        WeaponInstance? First(string section)
        {
            foreach (var item in inventory.Items.Where(i => i.Section == section && i.Type == FcsRecordType.Weapon))
                if (combat.Weapon(item.Record) is { } w)
                    return WeaponInstance.Create(item.Level * 0.01f, w, combat.Manufacturer(item.CompanyId),
                        combat.WeaponMaterial(item.MaterialId), combat.Constants);
            return null;
        }
        var worn = inventory.Items
            .Where(i => i.Type == FcsRecordType.Armour && InventoryCommands.IsEquipmentSection(i.Section) && combat.Armour(i.Record) is not null)
            .ToList();

        // Its stats follow the level (the grade's quality), not `quality`, which is 100 on saved armour; level 0 is full strength without the
        // slot rules (docs/game/combat.md "Armour and medical hit"). MedicalSystem::addArmour (0x140645d30, Verified) insertion-sorts worn armour by
        // ascending slot (Body 5 before Shirt 8, Legs 6 before Boots 9) so outer pieces absorb before under-layers.
        var armour = worn
            .Select(i => (Data: combat.Armour(i.Record)!, i.Level))
            .OrderBy(x => x.Data.Slot)
            .Select(x => ArmourPiece.Create(x.Data, ArmourPiece.QualityOf(x.Data, x.Level), ArmourPiece.Graded(x.Data, x.Level)));

        // The crossbow: the first CROSSBOW in the weapon sections (back, then hip), its quality the level x 0.01 like a weapon's.
        CrossbowInstance? crossbow = null;
        foreach (var section in new[] { "back", "hip" })
            foreach (var item in inventory.Items.Where(i => i.Section == section && i.Type == FcsRecordType.Crossbow))
                if (crossbow is null && combat.Crossbow(item.Record) is { } x)
                    crossbow = CrossbowInstance.Create(item.Level * 0.01f, x, combat.Constants, data.BodyOptions.GlobalDamageMultiplier,
                        item.UnitWeight, section == "back");
        var pack = PackOf(inventory);
        string fistsId = (raceId is null ? null : data.Db.Find(raceId))?.GetReferences("fists lv1")
            .Select(r => r.TargetStringId).FirstOrDefault() ?? "FISTS";

        // A fist blow reads only the item's record (multipliers, bleed, penetration, length), so its quality does not matter.
        var fists = (combat.Weapon(fistsId) ?? combat.Weapon("FISTS")) is { } fistsData
            ? WeaponInstance.Create(1, fistsData, null, null, combat.Constants)
            : null;
        var fighter = new Fighter(First("hip"), armour, pack.Stealth, pack.Athletics, pack.Skill, pack.Speed)
        {
            ArmourItems = worn,
            BackWeapon = First("back"),
            Crossbow = crossbow,
            Fists = fists,
        };
        if (medical is not null) fighter.SetArms(medical.ArmWorks(left: false), medical.ArmWorks(left: true));
        return fighter;
    }

    /// <summary>
    /// The <see cref="Rng.Hash"/> counter of the natural weapon's draw (a constant apart from the item draws').
    /// </summary>
    const ulong NaturalWeaponCounter = 0x6e61747572616cUL;

    /// <summary>
    /// The roll of the natural weapon's draw for a new character (<see cref="Attach"/>) or a loaded one (keyed by its save handle).
    /// </summary>
    public static ulong NaturalWeaponRoll(ulong seed, ulong key) => Rng.Hash(seed, key, RngPurpose.Spawn, NaturalWeaponCounter);

    /// <summary>
    /// An animal's fighter (docs/game/animals.md "Natural weapon"): the <paramref name="weapon"/> it fights with, no armour. A worn backpack counts
    /// as on a person (<see cref="PackOf"/>: the Garru Backpack's <c>combat skill bonus</c> -4 shows on a Pack Beast's Attack in the original,
    /// <b>Observed</b>, docs/game/animals.md).
    /// </summary>
    Fighter MakeAnimalFighter((WeaponInstance? Weapon, bool Drawn) natural, Inventory inventory)
    {
        var pack = PackOf(inventory);
        return new Fighter(natural.Weapon, null, pack.Stealth, pack.Athletics, pack.Skill, pack.Speed) { IsAnimal = true, WeaponDrawn = natural.Drawn };
    }

    /// <summary>
    /// An animal's natural weapon (docs/game/animals.md "Natural weapon", <c>CharacterAnimal</c> slot 133 <c>FUN_14062aa60</c> through the item
    /// factory <c>FUN_140580750</c>, <b>Verified</b>): made by its <c>weapon level</c> manufacturer, of its <c>weapon</c> or, naming none (the Swamp
    /// Turtle), of one drawn from the manufacturer's <c>weapon types</c> (v0, 0 counting as 100); the model and level as a shop weapon's
    /// (<see cref="ShopFiller.MakerModel"/>). No manufacturer, or no weapon to make, gives none (a fighter without an attack). Drawn: whether
    /// the weapon came from the <c>weapon types</c>.
    /// </summary>
    (WeaponInstance? Weapon, bool Drawn) NaturalWeapon(AnimalData animal, ulong roll)
    {
        var db = data.Db;
        var combat = data.Combat;
        if (animal.WeaponLevelId is not { } mid || db.Find(mid) is not { Type: FcsRecordType.WeaponManufacturer } maker) return (null, false);

        var rng = new RandomStream(roll, 0, RngPurpose.Spawn);
        bool drawn = animal.WeaponId is null;
        var weapon = animal.WeaponId is { } wid ? combat.Weapon(wid) : WeaponType(maker, ref rng);
        if (weapon is null) return (null, false);

        var (madeBy, model, level) = ShopFiller.MakerModel(maker, db, ref rng);
        var material = model is not null ? combat.WeaponMaterial(model) : null;
        return (WeaponInstance.Create(level * 0.01f, weapon, combat.Manufacturer(madeBy.StringId), material, combat.Constants), drawn);
    }

    /// <summary>
    /// A weapon drawn from the manufacturer's <c>weapon types</c> (v0, 0 counting as 100; only those in the data); null when none can be.
    /// </summary>
    WeaponData? WeaponType(GameRecord maker, ref RandomStream rng)
    {
        var types = maker.GetReferences("weapon types").Where(r => data.Combat.Weapon(r.TargetStringId) is not null).ToList();
        var pick = ShopFiller.PickWeighted(types, r => r.Values.Value0 == 0 ? 100 : r.Values.Value0, ref rng);

        return pick.TargetStringId is { } id ? data.Combat.Weapon(id) : null;   // none drawn: the default reference, no target
    }

    /// <summary>
    /// What the worn backpack gives the fighter (<see cref="Fighter"/>'s backpack seeds): its <c>stealth mult</c> (null without a backpack), the raw
    /// <c>athletics mult</c> (CONTAINER +0x238, <c>FUN_140763810</c>: the seed of the gear's smallest run factor), <c>combat skill bonus</c> and
    /// <c>combat speed mult</c>.
    /// </summary>
    (float? Stealth, float Athletics, int Skill, float Speed) PackOf(Inventory inventory)
    {
        var packRecord = inventory.Backpack is { } pack ? data.Db.Find(pack.Record) : null;
        float? stealth = inventory.Backpack is not null ? packRecord?.GetFloat("stealth mult", 1) ?? 1 : null;

        return (stealth, packRecord?.GetFloat("athletics mult", 1) ?? 1, packRecord?.GetInt("combat skill bonus", 0) ?? 0,
            packRecord?.GetFloat("combat speed mult", 1) ?? 1);
    }

    /// <summary>
    /// The fighter of a character: an animal's from its ANIMAL_CHARACTER record, anyone else's from its gear, limbs and race.
    /// </summary>
    Fighter FighterOf(GameRecord? record, Inventory inventory, MedicalState? medical, string? raceId, ulong weaponRoll) =>
        AnimalData.From(record) is { } animal
            ? MakeAnimalFighter(NaturalWeapon(animal, weaponRoll), inventory)
            : MakeFighter(inventory, medical, raceId);

    /// <summary>
    /// The FACTION record of the character's faction (null: none or not in the data).
    /// </summary>
    GameRecord? FactionRecord(CharacterCold cold) =>
        (uint)cold.Faction < (uint)data.Factions.Count ? data.Db.Find(data.FactionRecord(cold.Faction).Id) : null;

    /// <summary>
    /// Gives what the character has on (any item outside the main grid and the bag) without a colour the wearer's scheme, which it keeps
    /// (<c>AppearanceBase::createAttachedObject</c>, docs/characters.md "Clothing colours"): the player faction's custom colour when set, else the
    /// CHARACTER's <c>color</c>, else its current faction's. An item a player set to the faction's colour
    /// (<see cref="Items.ItemInstance.DyeEnabled"/>) takes the custom one whatever it had: it may have been in a bag when the colour changed.
    /// </summary>
    void Dye(CharacterCold cold, Inventory inventory)
    {
        if (cold.Animal is not null) return;

        var custom = data.FactionColourOf?.Invoke(cold.Faction) is { Length: > 0 } id ? ItemColours.Find(data.Db, id) : null;
        var scheme = custom ?? ItemColours.Scheme(data.Db, data.Db.Find(cold.RecordId), FactionRecord(cold));
        if (scheme is null) return;

        foreach (var item in inventory.Items)
            if (item.Section != "main" && (item.ColourId.Length == 0 || custom is not null && item.DyeEnabled == true)) item.ColourId = scheme.StringId;
    }

    /// <summary>
    /// <c>Character::setChainedMode</c> (<c>FUN_14032e590</c>, <b>Verified</b> by decompile): a character wearing no shackles, locked or open
    /// (<see cref="Locks.LockSystem.ShackleSlot"/>), gets a new pair,
    /// <c>SHACKLES</c> (Prisoner Shackles, boots) while its boots section is enabled, else <c>SHACKLES-BODY</c> (Hive Prisoner Shackles, body),
    /// worn and locked (the ARMOUR's lock). What it wore in that slot goes into its
    /// inventory (engine choice, as <see cref="Locks.LockSystem"/>'s putting on).
    /// </summary>
    public void Chain(CharacterCold c)
    {
        if (c.Inventory is not { } inv || Locks.LockSystem.ShackleSlot(c) is not null) return;
        string record = InventoryCommands.SectionClosed(c, "boots") ? "SHACKLES-BODY" : Kidnap.CaptiveSystem.ShacklesRecord;
        if (data.Items.Create(record, 1) is { } shackles && FitShackles(c, inv, shackles)) RefreshEquipment(c);
    }

    /// <summary>
    /// Equips one pair without losing the item already in its slot. A locked item or a full inventory leaves the wearer as it was.
    /// </summary>
    static bool FitShackles(CharacterCold wearer, Inventory inv, ItemInstance pair)
    {
        int at = inv.Items.FindIndex(i => i.Section == pair.EquipmentSection);
        if (at < 0) return InventoryCommands.TryEquip(inv, pair, wearer);

        var worn = inv.Items[at];
        if (worn.LockedOn || worn.Quantity != 1 || !inv.HasRoomFor(worn)) return false;

        inv.Items.RemoveAt(at);
        if (InventoryCommands.TryEquip(inv, pair, wearer))
        {
            if (inv.Add(worn)) return true;

            inv.Items.Remove(pair);
        }

        inv.Items.Insert(at, worn);
        return false;
    }

    /// <summary>
    /// An older Meitou save may have locked boot shackles in a slot the wearer cannot use (#2111). Keep its lock and item state on the body pair.
    /// </summary>
    void RepairSavedShackles(CharacterCold c, Inventory inv)
    {
        if (!InventoryCommands.SectionClosed(c, "boots")) return;
        var old = inv.Items.Find(i => i.Section == "boots" && i.Record == Kidnap.CaptiveSystem.ShacklesRecord);
        if (old is not { LockedOn: true, Quantity: 1 } || !InventoryCommands.SectionClosedFor(c, "boots", old)) return;
        if (data.Items.Create("SHACKLES-BODY", 1) is not { EquipmentSection: "armour" } pair || !FitShackles(c, inv, pair)) return;

        pair.Lock = old.Lock;
        pair.Mark = old.Mark;
        pair.Unique = old.Unique;
        pair.Tags = old.Tags;
        pair.Level = old.Level;
        pair.Quality = old.Quality;
        pair.Charges = old.Charges;
        pair.MaterialId = old.MaterialId;
        pair.CompanyId = old.CompanyId;
        pair.Crafter = old.Crafter;
        pair.CrafterClan = old.CrafterClan;
        pair.CrafterPlayers = old.CrafterPlayers;
        pair.Uniform = old.Uniform;
        pair.ColourId = old.ColourId;
        pair.DyeEnabled = old.DyeEnabled;
        inv.Items.Remove(old);
    }

    /// <summary>
    /// Makes the character's fighter again from its inventory (keeping its guard and encumbrance), the drawn weapon following the new kit, and dyes
    /// its gear.
    /// </summary>
    public void RefreshEquipment(CharacterCold cold)
    {
        if (cold.Inventory is not { } inventory) return;
        if (cold.BackLoad is not null && !inventory.Items.Exists(i => i.Section == "back" && cold.BackLoad == (i.Record, i.Y))) cold.BackLoad = null;
        var fighter = cold.Fighter is { IsAnimal: true } animal
            ? MakeAnimalFighter((animal.HipWeapon, animal.WeaponDrawn), inventory)
            : FighterOf(data.Db.Find(cold.RecordId), inventory, cold.Medical, cold.Race?.StringId, 0);
        fighter.Guarding = cold.Fighter?.Guarding ?? false;
        fighter.EncumbranceFactor = cold.Fighter?.EncumbranceFactor ?? 1;
        if (cold.Fighter is { } before) fighter.KeepPlace(before);
        cold.Fighter = fighter;

        // A weapon already drawn follows the new kit (a weapon picked up or put away in a fight, a limb fitted): a swing with the old hold would play
        // with empty hands.
        if (cold.DrawnWeapon != WeaponKinds.None && cold.DrawnWeapon != HandHold.OfCategory((int)WeaponCategory.Bow).Weapon)
            cold.DrawnWeapon = CombatSystem.MeleeDrawn(fighter);
        Dye(cold, inventory);
        RefreshLook(cold);
    }

    /// <summary>
    /// Builds the character's look again when it does not show the character's shave (<see cref="CharacterCold.Shaved"/>: a head shaven by
    /// processing, or grown back since the look was made).
    /// </summary>
    public void MatchShave(CharacterCold cold)
    {
        if (cold.Appearance is { Animal: null } look && look.Shaved != cold.Shaved) RefreshLook(cold);
    }

    /// <summary>
    /// Builds the character's look again from its body, worn kit, limbs and shave (an animal's: from the bag it wears); one without an inventory
    /// stays as it is. Also builds <see cref="CharacterCold.OwnAppearance"/> when the character has hidden equipment slots.
    /// </summary>
    internal void RefreshLook(CharacterCold cold)
    {
        if (cold.Inventory is not { } inventory || cold.Appearance is not { } look) return;
        if (look.Animal is not null)
        {
            MatchAnimalBag(cold);
            return;
        }

        var body = look.Loadout?.Appearance.Record ?? look.Body?.Record;
        var items = Saving.SavedKit.FromInventory(inventory);
        int seed = look.Loadout?.Seed ?? 0;
        var faction = FactionRecord(cold);

        if (BuildLook(data, cold, body, items, seed, faction, null) is { } updated) cold.Appearance = updated;

        bool hasOverrides = cold.HiddenSlots is { Count: > 0 } || cold.HeadgearHair != HeadgearHairMode.Default;
        cold.OwnAppearance = hasOverrides
            ? BuildLook(data, cold, body, items, seed, faction, cold.HiddenSlots, cold.HeadgearHair)
            : null;
    }

    /// <summary>
    /// Builds one look for <paramref name="cold"/> from <paramref name="body"/> and <paramref name="items"/>, omitting
    /// <paramref name="hiddenSlots"/> and applying <paramref name="headgearHair"/>.
    /// </summary>
    internal static CharacterAppearance? BuildLook(PopulationData data, CharacterCold cold, FcsRecord? body, IReadOnlyList<Data.Save.SaveItem> items,
        int seed, GameRecord? faction, IReadOnlySet<string>? hiddenSlots, HeadgearHairMode headgearHair = HeadgearHairMode.Default)
    {
        if (Saving.SavedKit.LoadoutOf(body, items, data.Db, seed, faction, hiddenSlots) is not { } kit) return null;

        Saving.SavedKit.SetLimbs(kit, cold.Medical, data.Db, hiddenSlots);
        return data.Appearances?.Create(cold.RecordId, kit, cold.Shaved, headgearHair);
    }

    /// <summary>
    /// Rebuilds <paramref name="cold"/>'s shown look and <see cref="CharacterCold.OwnAppearance"/> from <paramref name="record"/> wearing its
    /// current inventory and limbs; returns false without changing the character if the look cannot be built or the character is an animal.
    /// </summary>
    internal static bool ApplyLook(PopulationData data, CharacterCold cold, FcsRecord record, GameRecord? faction = null)
    {
        if (cold.Appearance is not { Animal: null } look || cold.Animal is not null) return false;

        var worn = cold.Inventory is { } inventory ? Saving.SavedKit.FromInventory(inventory) : [];
        int seed = look.Loadout?.Seed ?? 0;
        GameRecord? resolvedFaction = faction ?? FactionRecordOf(data, cold);
        if (BuildLook(data, cold, record, worn, seed, resolvedFaction, null) is not { } updated) return false;

        cold.Appearance = updated;
        cold.LookEdited = true;
        bool hasOverrides = cold.HiddenSlots is { Count: > 0 } || cold.HeadgearHair != HeadgearHairMode.Default;
        cold.OwnAppearance = hasOverrides
            ? BuildLook(data, cold, record, worn, seed, resolvedFaction, cold.HiddenSlots, cold.HeadgearHair)
            : null;
        return true;
    }

    /// <summary>
    /// The FACTION record of <paramref name="cold"/>'s faction in <paramref name="data"/> (null when none or out of range).
    /// </summary>
    static GameRecord? FactionRecordOf(PopulationData data, CharacterCold cold) =>
        (uint)cold.Faction < (uint)data.Factions.Count ? data.Db.Find(data.FactionRecord(cold.Faction).Id) : null;

    /// <summary>
    /// Gives an animal the look of its species wearing the bag in its <c>backpack_attach</c> slot, when its look shows another (or none), and builds
    /// <see cref="CharacterCold.OwnAppearance"/> without the bag when <c>backpack_attach</c> is hidden.
    /// </summary>
    void MatchAnimalBag(CharacterCold cold)
    {
        if (cold.Inventory is not { } inventory || cold.Appearance is not { Animal: { } animal } look) return;

        var bag = inventory.Backpack?.Record;
        string raceId = look.Race.StringId;
        if (bag != look.AnimalBackpack?.StringId && data.Appearances?.CreateAnimal(animal.StringId, bag, raceId) is { } updated)
            cold.Appearance = updated;

        if (bag is null || cold.HiddenSlots?.Contains("backpack_attach") != true)
        {
            cold.OwnAppearance = null;
            return;
        }

        if (cold.OwnAppearance is not { AnimalBackpack: null } && data.Appearances?.CreateAnimal(animal.StringId, null, raceId) is { } bare)
            cold.OwnAppearance = bare;
    }

    /// <summary>
    /// <see cref="Attach"/> for a character loaded from a save: the race, stats and medical state are the saved ones (not rolled), the inventory and
    /// the fighter are the saved <paramref name="inventory"/> when there is one, else built from the character's record and look like a new
    /// character's; the fighter from the inventory. The top speed is the loader's. An animal takes its saved GAMESTATE_CHARACTER <c>age</c>
    /// (<paramref name="age"/>; 1 when the save has none) as its stats multiplier and size (docs/game/animals.md "Ageing"), and its natural weapon
    /// drawn with <paramref name="weaponRoll"/> (<see cref="NaturalWeaponRoll"/>).
    /// </summary>
    public void AttachSaved(CharacterCold cold, RaceData race, CharacterStats stats, MedicalState medical, GameRecord? record,
        Inventory? inventory = null, float age = 1, ulong weaponRoll = 0)
    {
        cold.NpcClass = NpcClassFor(cold, record);
        cold.FactionImportance = FactionImportanceOf(record);
        cold.Race = race;
        cold.Stats = stats;
        cold.Medical = medical;
        if (AnimalData.From(record) is { } animal)
        {
            (cold.Animal, cold.ShownAge, stats.Scale) = (animal, age, age);
            medical.SetAnimalBody(animal.Scale(age), animal.HpMult);

            // Engine: an animal's parts never wear, and nothing takes wear off them again (a bed repairs people), so the wear an older Meitou save
            // holds for a robot animal is dropped (#4935).
            foreach (var part in medical.Parts) part.Wear = 0;
        }
        cold.Inventory = inventory ?? data.Items.Build(record, cold.Appearance?.Loadout);
        if (inventory is not null) RepairSavedShackles(cold, inventory);
        Dye(cold, cold.Inventory);
        MatchAnimalBag(cold);

        // Fitted prosthetics show in the limbs window: their items sit in the inventory's limb sections (saved apart, SavedLimbs).
        for (int k = 0; k < 4 && cold.Inventory is { } carried; k++)
            if (medical.LimbPart(k)?.ReplacementItem is { } fitted && !carried.Items.Contains(fitted))
            {
                (fitted.Section, fitted.X, fitted.Y) = (LimbReplacement.SlotOf(k), 0, 0);
                carried.Items.Add(fitted);
            }
        cold.Fighter = FighterOf(record, cold.Inventory, cold.Medical, cold.Race?.StringId, weaponRoll);
        cold.WaterFactor = race.WaterAvoidance * (cold.Faction == data.PlayerFaction && data.PlayerFaction >= 0 ? 0.5f : 1);
        cold.RoadPreference = data.RoadPreferenceOf(cold.Faction);
        GiveRoboticsJob(cold, record);
    }

    /// <summary>
    /// <c>CharacterHuman</c>'s setup after the base one (<c>FUN_14062ef70</c>, its slot 111 alone, <b>Verified</b>): a person (a CHARACTER record, no
    /// animal) of a robot race (<c>is robot</c>, race <c>+0x7c</c>) and not of the player's faction gets job 57 Robotics in its list (the permanent
    /// add, keeping what is there; <see cref="Meitou.Simulation.Production.PermaJobs.Add"/> refuses a second one, so a load's saved list does not double it). A player
    /// robot gets none: its 57 comes from the Medic button.
    /// </summary>
    void GiveRoboticsJob(CharacterCold cold, GameRecord? record)
    {
        if (record is not { Type: FcsRecordType.Character } || cold.Race is not { IsRobot: true }) return;
        if (cold.IsPlayer || data.PlayerFaction >= 0 && cold.Faction == data.PlayerFaction) return;

        const Meitou.Data.Gameplay.Ai.TaskType robotics = Meitou.Data.Gameplay.Ai.TaskType.JobRepairRobot;
        Meitou.Simulation.Production.PermaJobs.Add(cold, robotics, Meitou.Simulation.Production.PermaJob.Untargeted(robotics));
    }

    /// <summary>
    /// The record's <c>NPC class</c>, except that a player-faction character is an Adventurer (9), as the original sets it when the character is made
    /// (<c>FUN_14062b210</c>).
    /// </summary>
    FundamentalType NpcClassFor(CharacterCold cold, GameRecord? record) =>
        cold.IsPlayer || (data.PlayerFaction >= 0 && cold.Faction == data.PlayerFaction) ? FundamentalType.Adventurer : NpcClassOf(record);

    /// <summary>
    /// CHARACTER <c>faction importance</c> (<b>Verified</b>: every one of the 639 merged base CHARACTER records has it, 0 to 100, most 1); 0 for any
    /// other record (the game's float map lookup of a missing key), so an animal's faction does not mind.
    /// </summary>
    public static float FactionImportanceOf(GameRecord? record) =>
        record is { Type: FcsRecordType.Character } ? record.GetFloat("faction importance", 0) : 0;

    /// <summary>
    /// CHARACTER <c>NPC class</c> (<b>Verified</b>, carry-loot.md 4.3: read by <c>FUN_14062b210</c>, the editor's CharacterTypeEnum, <c>fcs.def</c>
    /// default MILITARY); None without a CHARACTER record (an animal's ANIMAL_CHARACTER, or nothing).
    /// </summary>
    public static FundamentalType NpcClassOf(GameRecord? record) =>
        record is { Type: FcsRecordType.Character }
            ? (FundamentalType)record.GetInt("NPC class", (int)FundamentalType.Military)
            : FundamentalType.None;

    /// <summary>
    /// Gives a character with a race its stats and medical state, its inventory and fighter, and the top speed of the speed chain (stage 7). An
    /// animal (ANIMAL_CHARACTER, whose record names its race) gets its body at <paramref name="age"/> and its natural weapon (docs/game/animals.md).
    /// Anything without a race is left as it is.
    /// </summary>
    public void Attach(CharacterId id, CharacterCold cold, ref CharacterHot hot, GameRecord? record, GameRecord? race, ulong seed, float age = 1)
    {
        cold.NpcClass = NpcClassFor(cold, record);
        cold.FactionImportance = FactionImportanceOf(record);
        if (race is null) return;
        var (raceData, stats, medical) = data.Bodies.Create(race, record, seed, Rng.Key(id), age);
        cold.Race = raceData;
        cold.Stats = stats;
        cold.Medical = medical;
        if (AnimalData.From(record) is { } animal) (cold.Animal, cold.ShownAge) = (animal, age);

        // One made for the player has its death items too (docs/game/animals.md "Death items"), but no spawn money.
        bool npc = !cold.IsPlayer && (data.PlayerFaction < 0 || cold.Faction != data.PlayerFaction);
        cold.Inventory = data.Items.Build(record, cold.Appearance?.Loadout, seed, Rng.Key(id));
        if (npc) data.Items.AddSpawnMoney(cold.Inventory, record, seed, Rng.Key(id));

        MarkUniform(cold, record, cold.Inventory);

        // CHARACTER `shaved`: a character made shaven-headed (Character vslot 124 isHeadShaven); a loaded one takes its saved state instead
        // (Saving.SlaveSave).
        if (record is { Type: FcsRecordType.Character }) cold.Shaved = record.GetBool("shaved");
        FitRolledLimbs(cold.Appearance?.Loadout, cold.Inventory, medical);
        Dye(cold, cold.Inventory);
        MatchAnimalBag(cold);
        cold.Fighter = FighterOf(record, cold.Inventory, cold.Medical, cold.Race?.StringId, NaturalWeaponRoll(seed, Rng.Key(id)));
        cold.WaterFactor = raceData.WaterAvoidance * (cold.Faction == data.PlayerFaction && data.PlayerFaction >= 0 ? 0.5f : 1);
        cold.RoadPreference = data.RoadPreferenceOf(cold.Faction);
        hot.MaxSpeed = Speed.Run(raceData, stats, medical, 1, statsFactor: cold.Fighter?.AthleticsFactor ?? 1);
        GiveRoboticsJob(cold, record);

        // A start without a limb (CHARACTER `starting health`) shows its stump, one made with a prosthetic (`robot limbs`) its prosthetic.
        if (Enumerable.Range(0, 4).Any(k => medical.LimbPart(k) is { Limb: not LimbState.Original })) RefreshEquipment(cold);
    }

    /// <summary>
    /// CHARACTER <c>wears uniform</c> (<c>CharacterHuman::setupInventorySections</c>, <b>Verified</b> read; <b>Observed</b> use): the armour a
    /// character is made wearing (<paramref name="gear"/>) is its faction's uniform.
    /// </summary>
    void MarkUniform(CharacterCold cold, GameRecord? record, Inventory gear)
    {
        if (record is not { Type: FcsRecordType.Character } || !record.GetBool("wears uniform")) return;
        if ((uint)cold.Faction >= (uint)data.Factions.Count) return;

        foreach (var piece in gear.Items)
            if (piece.Type == FcsRecordType.Armour && piece.Section != "main") piece.Uniform = data.FactionRecord(cold.Faction).Id;
    }

    /// <summary>
    /// Gives a person new gear rolled from its CHARACTER record (<see cref="CharacterGenerator.RollGear"/>) in those of <paramref name="sections"/>
    /// that are empty, and ammunition with a new crossbow when it has none. What it wears or carries stays. Returns the pieces put on; the caller
    /// calls <see cref="RefreshEquipment"/>.
    /// </summary>
    internal int WearNewGear(CharacterCold cold, IReadOnlySet<string> sections, int seed, int crossbowLevels)
    {
        if (cold.Inventory is not { } inventory || cold.Appearance?.Loadout is not { } body) return 0;
        if (data.Db.Find(cold.RecordId) is not { Type: FcsRecordType.Character } record) return 0;

        var gear = data.Items.Build(null, CharacterGenerator.RollGear(data.Db, record, body, FactionRecord(cold), seed, crossbowLevels));
        MarkUniform(cold, record, gear);

        // Free sections are found before anything goes on, so a hip and a back weapon of one roll both fit.
        var free = sections.Where(s => !inventory.Items.Any(i => i.Section == s)).ToHashSet(StringComparer.Ordinal);
        var pieces = gear.Items.Where(i => free.Contains(i.Section) && !InventoryCommands.SectionClosedFor(cold, i.Section, i)).ToList();
        inventory.Items.AddRange(pieces);

        if (pieces.Any(i => i.Type == FcsRecordType.Crossbow)) AddMissingAmmo(inventory, gear);
        return pieces.Count;
    }

    /// <summary>
    /// The ammunition <see cref="Items.ItemFactory.Build"/> put in <paramref name="gear"/> with its crossbow, into <paramref name="inventory"/>
    /// when that holds none of its kind and has room.
    /// </summary>
    static void AddMissingAmmo(Inventory inventory, Inventory gear)
    {
        var bolts = gear.Items.Find(i => i.Section == "main" && i.Type == FcsRecordType.Item);
        if (bolts is null || inventory.All().Any(i => i.Record == bolts.Record)) return;

        inventory.Add(bolts);
    }

    /// <summary>
    /// Fits the prosthetics a new character's loadout rolled from its CHARACTER <c>robot limbs</c> (<c>CharacterHuman::setupInventorySections</c>,
    /// <b>Verified</b>): each is made at its rolled level and put on its limb whatever the limb was, so it also covers a <c>starting health</c>
    /// stump. The item sits in the limb's inventory section, as a fitted one does.
    /// </summary>
    void FitRolledLimbs(Loadout? loadout, Inventory inventory, MedicalState medical)
    {
        if (loadout is null) return;
        for (int k = 0; k < loadout.Limbs.Length; k++)
        {
            if (loadout.Limbs[k] is not { State: (int)LimbState.Replaced, Prosthetic: { } record } rolled) continue;
            if (data.Items.Limb(record.StringId) is not { } limb || limb.LimbSlot != k
                || data.Items.Create(record.StringId) is not { } item)
                continue;
            item.Level = rolled.Level;
            if (!medical.FitReplacement(limb, item)) continue;
            (item.Section, item.X, item.Y) = (LimbReplacement.SlotOf(k), 0, 0);
            inventory.Items.Add(item);
        }
    }
}
