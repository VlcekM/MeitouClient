using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Combat;
using Meitou.Simulation.Population;

namespace Meitou.Game.Title;

/// <summary>
/// A part of a custom start the player picks from a list (<see cref="MeitouCustomStartPanel"/>): the start town, a character's race, or one gear
/// slot.
/// </summary>
internal enum CustomStartSlot
{
    /// <summary>
    /// The start town.
    /// </summary>
    Town,

    /// <summary>
    /// The playable RACE.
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
}

/// <summary>
/// One entry of a slot's list: the record id (null for the default, a random town or the rolled item), its shown name and a detail line.
/// </summary>
internal sealed record CustomStartChoice(string? Id, string Name, string Detail);

/// <summary>
/// The lists a custom start picks from, made from the game data once per database: the placed towns and villages, the playable races, the hand
/// weapons, sidearms, crossbows, clothing of each slot and backpacks, each by name. Gear only some race may use is listed when one of those races is
/// playable (an animal's bag is not).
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
    /// The entries of <paramref name="slot"/> from <paramref name="db"/> (the towns from <paramref name="population"/>'s placements), sorted by name.
    /// </summary>
    public IReadOnlyList<CustomStartChoice> Of(CustomStartSlot slot, GameDatabase db, PopulationData? population)
    {
        if (!ReferenceEquals(_database, db))
        {
            _database = db;
            _lists.Clear();
        }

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
    /// Whether record <paramref name="id"/> in <paramref name="slot"/> can be worn by <paramref name="raceId"/> (always true when
    /// <paramref name="raceId"/> is null or for non-wearable slots).
    /// </summary>
    public static bool IsWearableBy(CustomStartSlot slot, string id, string? raceId, GameDatabase db)
    {
        if (raceId is null || db.Find(raceId) is not { Type: FcsRecordType.Race } race) return true;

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
    /// Makes the list of <paramref name="slot"/>.
    /// </summary>
    static List<CustomStartChoice> Make(CustomStartSlot slot, GameDatabase db, PopulationData? population)
    {
        var entries = slot switch
        {
            CustomStartSlot.Town => Towns(population),
            CustomStartSlot.Race => Races(db),
            CustomStartSlot.Weapon => Weapons(db, hipOnly: false),
            CustomStartSlot.Sidearm => Weapons(db, hipOnly: true),
            CustomStartSlot.Crossbow => Crossbows(db),
            CustomStartSlot.Backpack => Records(db, FcsRecordType.Container, _ => ""),
            _ => Clothing(db, ArmourSlot(slot)!.Value),
        };

        return [.. entries
            .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(c => c.Id, StringComparer.Ordinal)];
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
    /// Every playable RACE with its race group name as detail.
    /// </summary>
    static IEnumerable<CustomStartChoice> Races(GameDatabase db)
    {
        foreach (var group in PlayableRaces.Of(db))
        {
            string groupName = ShownText.Record(group.Group.StringId, group.Group.Name);
            foreach (var race in group.Races)
                yield return new CustomStartChoice(race.StringId, ShownText.Record(race.StringId, race.Name), groupName);
        }
    }

    /// <summary>
    /// The hand weapons (<see cref="WeaponCategories"/>), with their category; when <paramref name="hipOnly"/> is set, only weapons fitting the
    /// 7 x 1 hip slot.
    /// </summary>
    static IEnumerable<CustomStartChoice> Weapons(GameDatabase db, bool hipOnly) =>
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
    static IEnumerable<CustomStartChoice> Crossbows(GameDatabase db) =>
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
    /// The ARMOUR records of <paramref name="slot"/>, with their armour weight class as detail.
    /// </summary>
    static IEnumerable<CustomStartChoice> Clothing(GameDatabase db, AttachSlot slot) =>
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
    /// The named records of <paramref name="type"/> that pass <paramref name="include"/>, with <paramref name="detail"/>'s line.
    /// </summary>
    static IEnumerable<CustomStartChoice> Records(GameDatabase db, FcsRecordType type, Func<GameRecord, string> detail,
        Func<GameRecord, bool>? include = null)
    {
        var playable = PlayableRaces.Of(db).SelectMany(g => g.Races).Select(r => r.StringId).ToHashSet(StringComparer.Ordinal);
        return db.OfType(type)
            .Where(r => r.Name.Length > 0 && (include is null || include(r)) && PlayerWearable(r, playable))
            .Select(r => new CustomStartChoice(r.StringId, ShownText.Record(r.StringId, r.Name), detail(r)));
    }

    /// <summary>
    /// Whether a playable race may use <paramref name="item"/>: it lists no races, or one of them is in <paramref name="playable"/>.
    /// </summary>
    static bool PlayerWearable(GameRecord item, HashSet<string> playable)
    {
        var (only, _) = RaceLimiter.Of(item);
        return only.Length == 0 || only.Any(playable.Contains);
    }
}
