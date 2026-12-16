using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Gameplay.Construction;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Items;

namespace Meitou.Simulation.Population;

/// <summary>
/// Meitou: puts a custom start's <see cref="StartKit"/> into a start character's rolled <see cref="Loadout"/> before its look and inventory are
/// built from it, and applies any starting stat level, missing limbs and an animal's bag after spawning. An item the character's race may not wear in
/// its slot (its race lists, a slot the race closes) is left out and the rolled one kept, as the generator would never roll it.
/// </summary>
static class StartKitDressing
{
    /// <summary>
    /// A start character's rolled look from <paramref name="source"/> (an animal gets its species' shared look), dressed in a custom start's
    /// <paramref name="kit"/> when it has one; the race forced to the kit's when it picks one. Null when no look can be built.
    /// </summary>
    public static CharacterAppearance? Look(IAppearanceSource source, GameDatabase db, string recordId, string? factionId, int seed, StartKit? kit)
    {
        var look = kit?.Race is { } raceId
            ? source.Create(recordId, factionId, seed, null, raceId)
            : source.Create(recordId, factionId, seed);
        if (kit is null || look?.Loadout is not { } rolled) return look;

        Dress(db, rolled, kit);
        return source.Create(recordId, rolled) ?? look;
    }

    /// <summary>
    /// Puts <paramref name="kit"/>'s weapons, crossbow, clothing, backpack and prosthetics into <paramref name="loadout"/>, each replacing what was
    /// rolled for its slot; a loadout rolled from a RACE rather than a CHARACTER is left as it is.
    /// </summary>
    public static void Dress(GameDatabase db, Loadout loadout, StartKit kit)
    {
        if (loadout.Character is not { } character) return;

        int quality = QualityOf(kit);
        foreach (string id in kit.Clothing)
            DressClothing(db, loadout, character, id, quality);

        if (kit.Backpack is { } pack) DressBackpack(db, loadout, character, pack, quality);
        if (kit.Crossbow is { } bow) DressCrossbow(db, loadout, bow, quality);
        if (kit.Weapon is not null || kit.Sidearm is not null) DressWeapons(db, loadout, kit.Weapon, kit.Sidearm, quality);
        if (kit.Limbs is { } limbs) DressLimbs(db, loadout, character, limbs, quality);
    }

    /// <summary>
    /// Makes the limbs <paramref name="kit"/> leaves missing (<see cref="StartKit.Limbs"/>) stumps on a new person, as a CHARACTER <c>starting
    /// health</c> entry below the part's -HP does (<see cref="MedicalState.ApplyStartingHealth"/>); a limb that is not its natural one is left.
    /// Returns whether a limb was cut, so the caller refreshes the character's fighter and look.
    /// </summary>
    public static bool CutLimbs(CharacterCold cold, StartKit kit)
    {
        if (cold.Animal is not null || kit.Limbs is not { } limbs || cold.Medical is not { } medical) return false;

        bool cut = false;
        foreach (var (slot, prosthetic) in limbs)
        {
            if (prosthetic is not null || medical.LimbPart(slot) is not { Limb: LimbState.Original } part) continue;

            medical.ApplyStartingHealth(part.Template.StringId, float.NegativeInfinity);
            cut = true;
        }

        return cut;
    }

    /// <summary>
    /// Puts <paramref name="kit"/>'s backpack on an animal in place of the bag its record gave it (an animal's look has no loadout to dress: its bag
    /// comes with its inventory, docs/game/animals.md "Pack animals"), when the animal may wear it (<see cref="InventoryCommands.TryWearBag"/>: only
    /// a bag that lists its race); otherwise the record's bag stays. Returns the bag put on; null when nothing changed.
    /// </summary>
    public static ItemInstance? DressAnimal(ItemFactory items, CharacterCold cold, StartKit kit)
    {
        if (cold.Animal is null || kit.Backpack is not { } id || cold.Inventory is not { } inventory) return null;

        int quality = QualityOf(kit);
        if (items.Create(id, 1, quality) is not { Type: FcsRecordType.Container } bag) return null;

        var rolled = inventory.Backpack;
        if (rolled is not null) inventory.Items.Remove(rolled);
        if (InventoryCommands.TryWearBag(inventory, bag, cold)) return bag;

        if (rolled is not null) inventory.Items.Add(rolled);
        return null;
    }

    /// <summary>
    /// Applies individual levels first, falling back to the shared level or keeping the roll.
    /// </summary>
    public static void ApplyStats(CharacterCold cold, StartKit kit)
    {
        if (cold.Stats is not { } stats) return;

        foreach (var stat in StatsInfo.RecordStats)
        {
            int? level = kit.StatLevels?.TryGetValue(stat, out int value) == true ? value : kit.StatLevel;
            if (level is { } raw) stats[stat] = Math.Clamp(raw, 1, 100);
        }
    }

    /// <summary>
    /// The quality of <paramref name="kit"/>'s clothing, crossbow and bag: its grade's (<see cref="CharacterGenerator.QualityOfGrade"/>).
    /// </summary>
    static int QualityOf(StartKit kit) => CharacterGenerator.QualityOfGrade(Math.Clamp(kit.Grade, 0, StartKit.MaxGrade));

    /// <summary>
    /// The ARMOUR <paramref name="id"/> in place of the rolled clothing of its section.
    /// </summary>
    static void DressClothing(GameDatabase db, Loadout loadout, GameRecord character, string id, int quality)
    {
        if (db.Find(id) is not { Type: FcsRecordType.Armour } item) return;

        string section = ItemFactory.SectionOf(item);
        if (!Wears(loadout, character, item, section)) return;

        loadout.Clothing.RemoveAll(c => (c.Section ?? ItemFactory.SectionOf(c.Record)) == section);
        loadout.Clothing.Add(new LoadoutItem(item)
        {
            Quality = quality,
            Material = FirstMaterial(db, item),
            Colour = CharacterGenerator.ColourOf(db, character, loadout, item),
        });
    }

    /// <summary>
    /// Whether the character may wear <paramref name="item"/> in <paramref name="section"/>: in a slot its race closes only what a mod's wear rule
    /// opens it to, elsewhere what <see cref="RaceLimiter"/> allows.
    /// </summary>
    static bool Wears(Loadout loadout, GameRecord character, GameRecord item, string section)
    {
        var slot = (AttachSlot)item.GetInt("slot", (int)AttachSlot.Body);
        if (!CharacterGenerator.RaceCloses(loadout.Race, slot)) return RaceLimiter.Allows(item, loadout.Race, character, section);

        var ask = WearAsk.Of(item.StringId, loadout.Race.StringId, section: section) with { CharacterRecord = character.StringId };
        return RaceLimiter.OpensClosed(ask);
    }

    /// <summary>
    /// The CONTAINER <paramref name="id"/> in place of the rolled backpack.
    /// </summary>
    static void DressBackpack(GameDatabase db, Loadout loadout, GameRecord character, string id, int quality)
    {
        if (db.Find(id) is not { Type: FcsRecordType.Container } pack) return;
        if (!RaceLimiter.Allows(pack, loadout.Race, character, "backpack_attach")) return;

        loadout.Backpack = new LoadoutItem(pack) { Quality = quality, Colour = CharacterGenerator.ColourOf(db, character, loadout, pack) };
    }

    /// <summary>
    /// The CROSSBOW <paramref name="id"/> in place of the rolled crossbow (placed on the back at <paramref name="quality"/>; ammo is added when the
    /// inventory is built).
    /// </summary>
    static void DressCrossbow(GameDatabase db, Loadout loadout, string id, int quality)
    {
        if (db.Find(id) is not { Type: FcsRecordType.Crossbow } bow) return;

        loadout.Crossbow = new LoadoutWeapon(bow) { Section = "back", Level = quality };
    }

    /// <summary>
    /// Puts the primary <paramref name="weaponId"/> and/or hip <paramref name="sidearmId"/> into <paramref name="loadout"/>, made by
    /// <c>PLAYER_WEAPONS</c> at the model of <paramref name="quality"/> (<see cref="DebugGiveItem.Grade"/>). When both are set, the primary hangs
    /// on the back and the sidearm takes the hip.
    /// </summary>
    static void DressWeapons(GameDatabase db, Loadout loadout, string? weaponId, string? sidearmId, int quality)
    {
        var primary = weaponId is not null && db.Find(weaponId) is { Type: FcsRecordType.Weapon } w ? w : null;
        var sidearm = sidearmId is not null && db.Find(sidearmId) is { Type: FcsRecordType.Weapon } sw ? sw : null;
        if (primary is null && sidearm is null) return;

        var grade = DebugGiveItem.Grade(db, quality);
        var maker = grade is null ? null : db.Find(CraftBench.PlayerWeapons);
        var model = grade is { } g ? db.Find(g.Model) : null;
        int level = grade?.Level ?? 0;

        if (primary is not null)
        {
            loadout.Weapons.Clear();
            int width = Math.Max(primary.GetInt("inventory footprint width", 1), 1);
            int height = Math.Max(primary.GetInt("inventory footprint height", 1), 1);
            bool hip = sidearm is null && width <= 7 && height <= 1;
            int backRow = loadout.Crossbow is { } bow ? Math.Clamp(bow.Weapon.GetInt("inventory footprint height", 1), 1, 2) : 0;

            loadout.Weapons.Add(new LoadoutWeapon(primary)
            {
                Section = hip ? "hip" : "back",
                Row = hip ? 0 : backRow,
                Manufacturer = maker,
                Model = model,
                Level = level,
            });
        }

        if (sidearm is not null)
        {
            loadout.Weapons.RemoveAll(existing => existing.Section == "hip");
            loadout.Weapons.Add(new LoadoutWeapon(sidearm)
            {
                Section = "hip",
                Row = 0,
                Manufacturer = maker,
                Model = model,
                Level = level,
            });
        }
    }

    /// <summary>
    /// Puts <paramref name="limbs"/> into <paramref name="loadout"/>: a missing limb drops what was rolled for it (its stump is cut after spawning,
    /// <see cref="CutLimbs"/>); a prosthetic the race may wear on that limb is fitted at <paramref name="quality"/> in place of the rolled limb.
    /// </summary>
    static void DressLimbs(GameDatabase db, Loadout loadout, GameRecord character, IReadOnlyDictionary<int, string?> limbs, int quality)
    {
        foreach (var (slot, id) in limbs)
        {
            if ((uint)slot >= (uint)loadout.Limbs.Length) continue;
            if (id is null)
            {
                loadout.Limbs[slot] = null;
                continue;
            }

            if (db.Find(id) is not { Type: FcsRecordType.LimbReplacement } limb || !FitsLimb(loadout, character, limb, slot)) continue;

            loadout.Limbs[slot] = new LoadoutLimb((int)LimbState.Replaced, limb, quality);
        }
    }

    /// <summary>
    /// Whether the character may be fitted with the LIMB_REPLACEMENT <paramref name="limb"/> on limb <paramref name="slot"/>: a prosthetic made for
    /// that limb that its race may wear there.
    /// </summary>
    static bool FitsLimb(Loadout loadout, GameRecord character, GameRecord limb, int slot) =>
        LimbReplacement.LimbSlotOf(limb) == slot
        && LimbReplacement.IsProsthetic(limb)
        && RaceLimiter.Allows(limb, loadout.Race, character, LimbReplacement.SlotOf(slot));

    /// <summary>
    /// The first MATERIAL_SPECS_CLOTHING of the item's <c>material</c> list; null when it lists none.
    /// </summary>
    static GameRecord? FirstMaterial(GameDatabase db, GameRecord item) =>
        item.GetReferences("material").Select(r => db.Find(r.TargetStringId)).FirstOrDefault(r => r is not null);
}
