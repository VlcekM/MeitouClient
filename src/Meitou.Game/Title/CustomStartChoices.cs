using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Combat;
using Meitou.Simulation.Population;

namespace Meitou.Game.Title;

/// <summary>
/// A part of a custom start the player picks from a list (<see cref="MeitouCustomStartPanel"/>): the start town, a character's race, one gear
/// slot, or one limb (<see cref="CustomStartLimbs"/>).
/// </summary>
internal enum CustomStartSlot
{
    /// <summary>
    /// The start town.
    /// </summary>
    Town,

    /// <summary>
    /// The playable RACE, or an ANIMAL_CHARACTER the character is made of instead (<see cref="StartKit.Animal"/>).
    /// </summary>
    Race,

    /// <summary>
    /// The primary hand weapon.
    /// </summary>
    Weapon,

    /// <summary>
    /// A hip-sized secondary hand weapon.
    /// </summary>
    Sidearm,

    /// <summary>
    /// The crossbow.
    /// </summary>
    Crossbow,

    /// <summary>
    /// ARMOUR of slot <see cref="AttachSlot.Hat"/>.
    /// </summary>
    Head,

    /// <summary>
    /// ARMOUR of slot <see cref="AttachSlot.Shirt"/>.
    /// </summary>
    Shirt,

    /// <summary>
    /// ARMOUR of slot <see cref="AttachSlot.Body"/>.
    /// </summary>
    Body,

    /// <summary>
    /// ARMOUR of slot <see cref="AttachSlot.Legs"/>.
    /// </summary>
    Legs,

    /// <summary>
    /// ARMOUR of slot <see cref="AttachSlot.Boots"/>.
    /// </summary>
    Boots,

    /// <summary>
    /// The backpack (a CONTAINER).
    /// </summary>
    Backpack,

    /// <summary>
    /// The left arm: its own, missing, or a LIMB_REPLACEMENT.
    /// </summary>
    LeftArm,

    /// <summary>
    /// The right arm: its own, missing, or a LIMB_REPLACEMENT.
    /// </summary>
    RightArm,

    /// <summary>
    /// The left leg: its own, missing, or a LIMB_REPLACEMENT.
    /// </summary>
    LeftLeg,

    /// <summary>
    /// The right leg: its own, missing, or a LIMB_REPLACEMENT.
    /// </summary>
    RightLeg,
}

/// <summary>
/// One entry of a slot's list: the record id (null for the default, a random town or the rolled item), its shown name and a detail line.
/// </summary>
internal sealed record CustomStartChoice(string? Id, string Name, string Detail);

/// <summary>
/// The lists a custom start picks from, made from the game data once per database: the placed towns and villages, the playable races and the
/// animals, the hand weapons, sidearms, crossbows, clothing of each slot, backpacks and each limb's prosthetics, each by name (a limb's list
/// opens with its Missing entry). Gear only some race may use is listed when one of those races is playable or an animal's (an animal's bag); a
/// character is offered only what it may wear (<see cref="IsWearableBy"/>).
/// </summary>
internal sealed class CustomStartChoices
{
    /// <summary>
    /// The skill categories of the weapons offered (<c>skill category</c> 0 to 8 but unarmed, bows and turrets), with their names in Kenshi's own
    /// catalog.
    /// </summary>
    static readonly Dictionary<int, string> WeaponCategories = new()
    {
        [0] = "Katanas", [1] = "Sabres", [2] = "Blunt", [3] = "Heavy weapons", [4] = "Hackers", [8] = "Polearms",
    };

    /// <summary>
    /// The database the lists were made from.
    /// </summary>
    GameDatabase? _database;

    /// <summary>
    /// The lists by slot, each without its default entry.
    /// </summary>
    readonly Dictionary<CustomStartSlot, List<CustomStartChoice>> _lists = [];

    /// <summary>
    /// The playable races' RACE ids: whose gear a person of a rolled race may be offered.
    /// </summary>
    HashSet<string> _personRaces = [];

    /// <summary>
    /// The playable races' and the animals' RACE ids: whose gear is listed.
    /// </summary>
    HashSet<string> _wearerRaces = [];

    /// <summary>
    /// The entries of <paramref name="slot"/> from <paramref name="db"/> (the towns from <paramref name="population"/>'s placements), sorted by name.
    /// </summary>
    public IReadOnlyList<CustomStartChoice> Of(CustomStartSlot slot, GameDatabase db, PopulationData? population)
    {
        Track(db);
        if (_lists.TryGetValue(slot, out var list)) return list;

        list = Make(slot, db, population);
        if (slot != CustomStartSlot.Town || population is not null) _lists[slot] = list;
        return list;
    }

    /// <summary>
    /// The shown name of record <paramref name="id"/> in <paramref name="slot"/>'s list; null when it is not there.
    /// </summary>
    public string? NameOf(CustomStartSlot slot, string id, GameDatabase db, PopulationData? population) =>
        Of(slot, db, population).FirstOrDefault(c => c.Id == id)?.Name;

    /// <summary>
    /// Whether record <paramref name="id"/> in <paramref name="slot"/> can be worn by the pick of the Race slot, <paramref name="raceId"/>: an
    /// animal (an ANIMAL_CHARACTER) only a bag that lists its race; a person of a rolled race (null) any gear of the playable races;
    /// a person of a picked race what its race lists and closed slots let it wear. Always true for the town and race slots.
    /// </summary>
    public bool IsWearableBy(CustomStartSlot slot, string id, string? raceId, GameDatabase db)
    {
        if (slot is CustomStartSlot.Town or CustomStartSlot.Race) return true;

        Track(db);
        if (raceId is not null && db.Find(raceId) is { Type: FcsRecordType.AnimalCharacter } animal)
            return slot == CustomStartSlot.Backpack && AnimalWears(animal, id, db);
        if (raceId is null || db.Find(raceId) is not { Type: FcsRecordType.Race } race)
            return db.Find(id) is not { } item || MayUse(item, _personRaces);

        if (CustomStartLimbs.LimbOf(slot) is not null) return CustomStartLimbs.IsWearableBy(id, race, db);

        if (ArmourSlot(slot) is { } armourSlot)
        {
            if (CharacterGenerator.RaceCloses(race, armourSlot)) return false;
            return db.Find(id) is { Type: FcsRecordType.Armour } armour && RaceLimiter.Allows(armour, race);
        }

        if (slot == CustomStartSlot.Backpack)
            return db.Find(id) is { Type: FcsRecordType.Container } pack && RaceLimiter.Allows(pack, race);

        return true;
    }

    /// <summary>
    /// The ARMOUR slot of a clothing <paramref name="slot"/>; null for the others.
    /// </summary>
    public static AttachSlot? ArmourSlot(CustomStartSlot slot) => slot switch
    {
        CustomStartSlot.Head => AttachSlot.Hat,
        CustomStartSlot.Shirt => AttachSlot.Shirt,
        CustomStartSlot.Body => AttachSlot.Body,
        CustomStartSlot.Legs => AttachSlot.Legs,
        CustomStartSlot.Boots => AttachSlot.Boots,
        _ => null,
    };

    /// <summary>
    /// Whether the ANIMAL_CHARACTER <paramref name="animal"/> may wear the CONTAINER <paramref name="id"/>: an animal wears only a bag that lists its
    /// race (<see cref="RaceLimiter"/>).
    /// </summary>
    static bool AnimalWears(GameRecord animal, string id, GameDatabase db)
    {
        if (db.Find(id) is not { Type: FcsRecordType.Container } pack) return false;

        var candidates = CharacterGenerator.RaceCandidates(animal);
        if (candidates.Count == 0) return false;

        var (only, never) = RaceLimiter.Of(pack);
        return candidates.Any(r => RaceLimiter.Allows(only, never, r.TargetStringId, animal: true, item: pack.StringId));
    }

    /// <summary>
    /// Starts the lists and race sets afresh when <paramref name="db"/> is not the database they were made from.
    /// </summary>
    void Track(GameDatabase db)
    {
        if (ReferenceEquals(_database, db)) return;

        _database = db;
        _lists.Clear();
        _personRaces = PlayableRaces.Of(db).SelectMany(g => g.Races).Select(r => r.StringId).ToHashSet(StringComparer.Ordinal);
        _wearerRaces = [.. _personRaces, .. Animals(db).SelectMany(a => CharacterGenerator.RaceCandidates(a).Select(r => r.TargetStringId))];
    }

    /// <summary>
    /// Makes the list of <paramref name="slot"/>.
    /// </summary>
    List<CustomStartChoice> Make(CustomStartSlot slot, GameDatabase db, PopulationData? population)
    {
        var entries = slot switch
        {
            CustomStartSlot.Town => Towns(population),
            CustomStartSlot.Race => Races(db),
            CustomStartSlot.Weapon => Weapons(db, hipOnly: false),
            CustomStartSlot.Sidearm => Weapons(db, hipOnly: true),
            CustomStartSlot.Crossbow => Crossbows(db),
            CustomStartSlot.Backpack => Records(db, FcsRecordType.Container, _ => ""),
            _ when CustomStartLimbs.LimbOf(slot) is { } limb => Prosthetics(db, limb),
            _ => Clothing(db, ArmourSlot(slot)!.Value),
        };

        List<CustomStartChoice> list = [.. entries
            .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(c => c.Id, StringComparer.Ordinal)];
        if (CustomStartLimbs.LimbOf(slot) is not null) list.Insert(0, CustomStartLimbs.Missing());
        return list;
    }

    /// <summary>
    /// Every placed TOWN of type town or village, once per record, with the faction of its first placement.
    /// </summary>
    static IEnumerable<CustomStartChoice> Towns(PopulationData? population)
    {
        if (population is null) yield break;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var site in population.Sites)
        {
            if (site.Town.Type is not (TownType.Town or TownType.Village) || !seen.Add(site.Town.Id)) continue;

            int faction = population.FactionOfSite(site.Index);
            string factionName = faction >= 0 ? ShownText.Record(population.Factions[faction].Id, population.Factions[faction].Name) : "";
            yield return new CustomStartChoice(site.Town.Id, ShownText.Record(site.Town.Id, site.Town.Name), factionName);
        }
    }

    /// <summary>
    /// Every playable RACE with its race group name as detail, and every named ANIMAL_CHARACTER with its race's name.
    /// </summary>
    static IEnumerable<CustomStartChoice> Races(GameDatabase db)
    {
        foreach (var group in PlayableRaces.Of(db))
        {
            string groupName = ShownText.Record(group.Group.StringId, group.Group.Name);
            foreach (var race in group.Races)
                yield return new CustomStartChoice(race.StringId, ShownText.Record(race.StringId, race.Name), groupName);
        }

        foreach (var animal in Animals(db))
        {
            var race = db.Find(CharacterAppearance.AnimalRaceId(animal) ?? "");
            string raceName = race is null ? "" : ShownText.Record(race.StringId, race.Name);
            yield return new CustomStartChoice(animal.StringId, ShownText.Record(animal.StringId, animal.Name), raceName);
        }
    }

    /// <summary>
    /// The named ANIMAL_CHARACTER records, which a member can be made of in place of a person.
    /// </summary>
    static IEnumerable<GameRecord> Animals(GameDatabase db) => db.OfType(FcsRecordType.AnimalCharacter).Where(r => r.Name.Length > 0);

    /// <summary>
    /// The hand weapons (<see cref="WeaponCategories"/>), with their category; when <paramref name="hipOnly"/> is set, only weapons fitting the
    /// 7 x 1 hip slot.
    /// </summary>
    IEnumerable<CustomStartChoice> Weapons(GameDatabase db, bool hipOnly) =>
        Records(db, FcsRecordType.Weapon, r => WeaponCategories.GetValueOrDefault(r.GetInt("skill category"), ""),
                hipOnly ? FitsHip : null)
            .Where(c => c.Detail.Length > 0)
            .Select(c => c with { Detail = Loc.Tr(c.Detail) });

    /// <summary>
    /// Whether a weapon fits in the 7 x 1 hip slot.
    /// </summary>
    static bool FitsHip(GameRecord r) =>
        Math.Max(r.GetInt("inventory footprint width", 1), 1) <= 7
        && Math.Max(r.GetInt("inventory footprint height", 1), 1) <= 1;

    /// <summary>
    /// The CROSSBOW records, with their primary ammo name as detail.
    /// </summary>
    IEnumerable<CustomStartChoice> Crossbows(GameDatabase db) =>
        Records(db, FcsRecordType.Crossbow, r => AmmoName(db, r));

    /// <summary>
    /// The shown name of a crossbow's first ammo record; empty when it lists none.
    /// </summary>
    static string AmmoName(GameDatabase db, GameRecord crossbow)
    {
        var refs = crossbow.GetReferences("ammo");
        if (refs.Count == 0 || db.Find(refs[0].TargetStringId) is not { } ammo) return "";

        return ShownText.Record(ammo.StringId, ammo.Name);
    }

    /// <summary>
    /// The prosthetic LIMB_REPLACEMENT records made for limb slot <paramref name="limb"/> (0 to 3).
    /// </summary>
    IEnumerable<CustomStartChoice> Prosthetics(GameDatabase db, int limb) =>
        Records(db, FcsRecordType.LimbReplacement, _ => "", r => CustomStartLimbs.IsProstheticFor(r, limb));

    /// <summary>
    /// The ARMOUR records of <paramref name="slot"/>, with their armour weight class as detail.
    /// </summary>
    IEnumerable<CustomStartChoice> Clothing(GameDatabase db, AttachSlot slot) =>
        Records(db, FcsRecordType.Armour, ArmourClassName, r => r.GetInt("slot", (int)AttachSlot.Body) == (int)slot);

    /// <summary>
    /// The localised weight class name of an ARMOUR record.
    /// </summary>
    static string ArmourClassName(GameRecord r) => (ArmourClass)r.GetInt("armour class") switch
    {
        ArmourClass.Light => Loc.Tr("Light"),
        ArmourClass.Medium => Loc.Tr("Medium"),
        ArmourClass.Heavy => Loc.Tr("Heavy"),
        _ => Loc.Tr("Cloth"),
    };

    /// <summary>
    /// The named records of <paramref name="type"/> that pass <paramref name="include"/> and that a playable race or an animal may use, with
    /// <paramref name="detail"/>'s line.
    /// </summary>
    IEnumerable<CustomStartChoice> Records(GameDatabase db, FcsRecordType type, Func<GameRecord, string> detail,
        Func<GameRecord, bool>? include = null)
    {
        var wearers = _wearerRaces;
        return db.OfType(type)
            .Where(r => r.Name.Length > 0 && (include is null || include(r)) && MayUse(r, wearers))
            .Select(r => new CustomStartChoice(r.StringId, ShownText.Record(r.StringId, r.Name), detail(r)));
    }

    /// <summary>
    /// Whether one of <paramref name="races"/> may use <paramref name="item"/>: it lists no races, or one of them is in <paramref name="races"/>.
    /// </summary>
    static bool MayUse(GameRecord item, HashSet<string> races)
    {
        var (only, _) = RaceLimiter.Of(item);
        return only.Length == 0 || only.Any(races.Contains);
    }
}
