namespace Meitou.Data.Gameplay.Bodies;

/// <summary>
/// One entry of a race's <c>combat anatomy</c>: a part, how likely it is to be struck, and its base HP.
/// </summary>
/// <param name="Part">The LOCATIONAL_DAMAGE record.</param>
/// <param name="HitWeight">The reference's value 0: a relative chance to be struck (<b>Observed</b>; the assignment of the two integers is inferred,
/// character-stats.md).</param>
/// <param name="BaseHp">The reference's value 1: the part's base HP (100 for humans); 100 when the data says less than 1.</param>
public readonly record struct AnatomyEntry(BodyPartTemplate Part, int HitWeight, float BaseHp);

/// <summary>
/// A reference with a slot number: RACE <c>severed limbs</c> (the item a lost limb drops) and <c>limb replacement</c> (the default prosthetic) per
/// limb slot.
/// </summary>
public readonly record struct SlotReference(int Slot, string TargetStringId);

/// <summary>
/// A RACE as the body code uses it (docs/game/character-stats.md "Races", <b>Verified</b> field by field). The properties can be set directly, so
/// tests and tools can build a race without a database; <see cref="From"/> reads one from a record.
/// </summary>
public sealed record class RaceData
{
    /// <summary>
    /// The wrapper <see cref="StatMultiplierList"/> hands out (a race made by two publish workers at once keeps either one).
    /// </summary>
    IReadOnlyList<float>? _statMultiplierList;

    /// <summary>
    /// The order the original's race stat map iterates (a boost map of every <see cref="StatsEnumerated"/> 0-38 inserted in order,
    /// <c>FUN_14042efa0</c>, docs/formats/boost-unordered.md): the RACE STATS panel lists the bonuses, then the penalties, in it.
    /// </summary>
    public static readonly IReadOnlyList<StatsEnumerated> StatMapOrder =
        [.. BoostHashOrder.Of(Enumerable.Range(0, StatsInfo.Count).Select(i => (long)i)).Select(k => (StatsEnumerated)k)];

    /// <summary>
    /// The factor a gigantic race multiplies the draw distance by (Ogre rendering distance D x 7, <c>FUN_140539020</c>, Verified).
    /// </summary>
    public const float GiganticDrawScale = 7;

    /// <summary>
    /// The RACE's string id; empty for a race built without a record.
    /// </summary>
    public string StringId { get; init; } = "";

    /// <summary>
    /// The RACE's name in the active language.
    /// </summary>
    public string Name { get; init; } = "";

    /// <summary>
    /// The RACE_GROUP the race belongs to (<see cref="RaceGroups"/>: the editor's race, this RACE its subrace); empty for none.
    /// </summary>
    public string GroupId { get; init; } = "";

    /// <summary>
    /// <c>heal rate</c>: multiplier of part healing and blood recovery.
    /// </summary>
    public float HealRate { get; init; } = 1;

    /// <summary>
    /// <c>bleed rate</c>: multiplier of blood loss (0 = bloodless).
    /// </summary>
    public float BleedRate { get; init; } = 1;

    /// <summary>
    /// <c>blood colour</c> (0xRRGGBB, the editor default #800000): the colour of its blood decals on the ground (docs/game/blood-decals.md).
    /// </summary>
    public uint BloodColour { get; init; } = 0x800000;

    /// <summary>
    /// <c>heal stat</c>: the skill used to treat this race (Medic 9, Hive medic 14, Vet 15, Robotics 6).
    /// </summary>
    public StatsEnumerated HealStat { get; init; } = StatsEnumerated.Medic;

    /// <summary>
    /// <c>hunger rate</c>: multiplier of starvation speed; 0 never starves.
    /// </summary>
    public float HungerRate { get; init; } = 1;

    /// <summary>
    /// <c>min blood</c> (default 75).
    /// </summary>
    public float MinBlood { get; init; } = 75;

    /// <summary>
    /// <c>max blood</c> (default 150).
    /// </summary>
    public float MaxBlood { get; init; } = 150;

    /// <summary>
    /// <c>speed min skill</c>: run speed at athletics 0.
    /// </summary>
    public float SpeedMinSkill { get; init; } = 70;

    /// <summary>
    /// <c>speed max skill</c>: run speed at athletics 100.
    /// </summary>
    public float SpeedMaxSkill { get; init; } = 120;

    /// <summary>
    /// <c>walk speed</c> (default 15).
    /// </summary>
    public float WalkSpeed { get; init; } = 15;

    /// <summary>
    /// <c>swim speed mult</c> (default 1).
    /// </summary>
    public float SwimSpeedMult { get; init; } = 1;

    /// <summary>
    /// <c>swim offset</c> (default 1).
    /// </summary>
    public float SwimOffset { get; init; } = 1;

    /// <summary>
    /// The data's <c>water avoidance</c> (-10 to 10).
    /// </summary>
    public float WaterAvoidanceRaw { get; init; }

    /// <summary>
    /// The pathfinder's value: a becomes a + 1 if a >= 0, else 1 / (1 - a) (<b>Observed</b>, character-stats.md).
    /// </summary>
    public float WaterAvoidance => WaterAvoidanceRaw >= 0 ? WaterAvoidanceRaw + 1 : 1 / (1 - WaterAvoidanceRaw);

    /// <summary>
    /// <c>vision range mult</c> (default 1).
    /// </summary>
    public float VisionRangeMult { get; init; } = 1;

    /// <summary>
    /// <c>combat move speed mult</c> (default 1).
    /// </summary>
    public float CombatMoveSpeedMult { get; init; } = 1;

    /// <summary>
    /// <c>pathfind footprint radius</c>: the clearance a path query needs (4 humans, 7 Garru, 40 Leviathan).
    /// </summary>
    public float PathfindFootprintRadius { get; init; } = 4;

    /// <summary>
    /// <c>pathfind acceleration</c> (default 20).
    /// </summary>
    public float PathfindAcceleration { get; init; } = 20;

    /// <summary>
    /// <c>hull size X</c>, <c>Y</c>, <c>Z</c> ("size of the click hull", fcs.def defaults 5, 20, 5; humans 5, 17, 5): the box the physics rays hit,
    /// bolts and the line of fire included (docs/game/combat.md "Line of fire and the hit shape").
    /// </summary>
    public float HullX { get; init; } = 5;

    /// <summary>
    /// <c>hull size Y</c>: the click hull's height (default 20).
    /// </summary>
    public float HullY { get; init; } = 20;

    /// <summary>
    /// <c>hull size Z</c>: the click hull's depth (default 5).
    /// </summary>
    public float HullZ { get; init; } = 5;

    /// <summary>
    /// <c>extra attack slots</c> (default 0; docs/game/combat.md "Attack slots and circling").
    /// </summary>
    public int ExtraAttackSlots { get; init; }

    /// <summary>
    /// <c>buy value</c> (fcs.def default 100, "percentage of normal value when bought or sold as a slave"): the factor of a slave's price
    /// (docs/game/economy.md section 12).
    /// </summary>
    public float BuyValue { get; init; } = 100;

    /// <summary>
    /// <c>is robot</c> (default false).
    /// </summary>
    public bool IsRobot { get; init; }

    /// <summary>
    /// <c>weather immunity0</c>, <c>1</c>...: the <see cref="World.WeatherAffecting"/> kinds that do nothing to the race (docs/formats/weather.md
    /// "Effects on characters").
    /// </summary>
    public IReadOnlyList<World.WeatherAffecting> WeatherImmunity { get; init; } = [];

    /// <summary>
    /// Whether weather of <paramref name="kind"/> does nothing to the race.
    /// </summary>
    public bool ImmuneTo(World.WeatherAffecting kind) => WeatherImmunity.Contains(kind);

    /// <summary>
    /// <c>swims</c> (default false).
    /// </summary>
    public bool Swims { get; init; }

    /// <summary>
    /// <c>carriable</c> (default false).
    /// </summary>
    public bool Carriable { get; init; }

    /// <summary>
    /// <c>single gender</c> (default false).
    /// </summary>
    public bool SingleGender { get; init; }

    /// <summary>
    /// <c>gigantic</c> (default false): drawn <see cref="GiganticDrawScale"/> times further.
    /// </summary>
    public bool Gigantic { get; init; }

    /// <summary>
    /// <c>vampiric</c> (default false).
    /// </summary>
    public bool Vampiric { get; init; }

    /// <summary>
    /// <c>no hats</c> (default false).
    /// </summary>
    public bool NoHats { get; init; }

    /// <summary>
    /// <c>no shirts</c> (default false).
    /// </summary>
    public bool NoShirts { get; init; }

    /// <summary>
    /// <c>no shoes</c> (default false).
    /// </summary>
    public bool NoShoes { get; init; }

    /// <summary>
    /// The inverse of the data's <c>cant enter buildings</c>.
    /// </summary>
    public bool CanEnterBuildings { get; init; } = true;

    /// <summary>
    /// <c>self healing</c>: untreated damage turns slowly into treated damage (animals and a few robots).
    /// </summary>
    public bool SelfHealing { get; init; }

    /// <summary>
    /// The stat multipliers by stat number (index 0 to 38, length <see cref="StatsInfo.Count"/>): 1, 1.2 for the <c>stats good</c> numbers, 0.8 for
    /// <c>stats bad</c>, then RACE <c>strength</c> and <c>dexterity</c> for stats 1 and 18. They scale the starting stats and every XP gain.
    /// </summary>
    public float[] StatMultipliers { get; init; } = NewStatMap();

    /// <summary>
    /// <see cref="StatMultipliers"/> as a read-only list, one wrapper for every reader (the snapshots' skill XP multipliers); made on first use.
    /// </summary>
    public IReadOnlyList<float> StatMultiplierList => _statMultiplierList ??= Array.AsReadOnly(StatMultipliers);

    /// <summary>
    /// The parts, in the order of the race's <c>combat anatomy</c> list (which differs from the saves' usual order).
    /// </summary>
    public IReadOnlyList<AnatomyEntry> Anatomy { get; init; } = [];

    /// <summary>
    /// <c>severed limbs</c>: per limb slot (value 0), the item a lost limb drops.
    /// </summary>
    public IReadOnlyList<SlotReference> SeveredLimbs { get; init; } = [];

    /// <summary>
    /// <c>limb replacement</c>: per limb slot (value 0), the race's default prosthetic.
    /// </summary>
    public IReadOnlyList<SlotReference> LimbReplacements { get; init; } = [];

    /// <summary>
    /// <c>special food</c>: the ITEM records (string ids) of <c>item function</c> 15 ("Possibly Edible", raw meat) this race eats
    /// (<c>FUN_14042ee50</c>, docs/game/character-stats.md "Eating"); ordinary food (function 3) every race eats.
    /// </summary>
    public IReadOnlySet<string> SpecialFood { get; init; } = new HashSet<string>();

    /// <summary>
    /// The multiplier of <paramref name="stat"/>; 1 out of range.
    /// </summary>
    public float StatMultiplier(StatsEnumerated stat) => (uint)stat < StatsInfo.Count ? StatMultipliers[(int)stat] : 1;

    /// <summary>
    /// A stat map with every entry 1.
    /// </summary>
    public static float[] NewStatMap()
    {
        var map = new float[StatsInfo.Count];
        Array.Fill(map, 1f);
        return map;
    }

    /// <summary>
    /// The race's stat map (<c>FUN_14042efa0</c>, <b>Verified</b>): goods first (1.2), then bads (0.8), then RACE <c>strength</c> and
    /// <c>dexterity</c> over entries 1 and 18. A stat in both lists ends at 0.8; 0 (STAT_NONE) entries and numbers out of range are skipped.
    /// </summary>
    public static float[] BuildStatMap(IEnumerable<int> goods, IEnumerable<int> bads, float strength = 1, float dexterity = 1)
    {
        var map = NewStatMap();
        foreach (int n in goods) if (n > 0 && n < StatsInfo.Count) map[n] = 1.2f;
        foreach (int n in bads) if (n > 0 && n < StatsInfo.Count) map[n] = 0.8f;
        map[(int)StatsEnumerated.Strength] = strength;
        map[(int)StatsEnumerated.Dexterity] = dexterity;
        return map;
    }

    /// <summary>
    /// Reads a RACE record; the anatomy references resolve through <paramref name="db"/> (a missing LOCATIONAL_DAMAGE record is left out).
    /// </summary>
    public static RaceData From(GameRecord r, GameDatabase db)
    {
        // "stats good0", "stats good1"...: the scan stops at the first key that is missing, but a stored 0 only skips.
        List<int> Numbered(string prefix)
        {
            var list = new List<int>();
            for (int i = 0; r.Ints.TryGetValue(prefix + i, out int n); i++) list.Add(n);
            return list;
        }
        var anatomy = new List<AnatomyEntry>();
        foreach (var reference in r.GetReferences("combat anatomy"))
        {
            if (db.Find(reference.TargetStringId) is not { Type: Fcs.FcsRecordType.LocationalDamage } part) continue;
            float hp = reference.Values.Value1;
            anatomy.Add(new AnatomyEntry(BodyPartTemplate.From(part), reference.Values.Value0, hp < 1 ? 100 : hp));
        }
        float waterAvoidance = RecordReading.Float(r, "water avoidance", 0);
        return new RaceData
        {
            StringId = r.StringId,
            Name = r.Name,
            GroupId = RaceGroups.Of(db, r.StringId),
            HealRate = RecordReading.Float(r, "heal rate", 1),
            BleedRate = RecordReading.Float(r, "bleed rate", 1),
            BloodColour = unchecked((uint)RecordReading.Int(r, "blood colour", 0x800000)) & 0xFFFFFF,
            HealStat = (StatsEnumerated)RecordReading.Int(r, "heal stat", (int)StatsEnumerated.Medic),
            HungerRate = RecordReading.Float(r, "hunger rate", 1),
            MinBlood = RecordReading.Float(r, "min blood", 75),
            MaxBlood = RecordReading.Float(r, "max blood", 150),
            SpeedMinSkill = RecordReading.Float(r, "speed min skill", 70),
            SpeedMaxSkill = RecordReading.Float(r, "speed max skill", 120),
            WalkSpeed = RecordReading.Float(r, "walk speed", 15),
            SwimSpeedMult = RecordReading.Float(r, "swim speed mult", 1),
            SwimOffset = RecordReading.Float(r, "swim offset", 1),
            WaterAvoidanceRaw = waterAvoidance,
            VisionRangeMult = RecordReading.Float(r, "vision range mult", 1),
            CombatMoveSpeedMult = RecordReading.Float(r, "combat move speed mult", 1),
            PathfindFootprintRadius = RecordReading.Float(r, "pathfind footprint radius", 4),
            PathfindAcceleration = RecordReading.Float(r, "pathfind acceleration", 20),
            HullX = RecordReading.Float(r, "hull size X", 5),
            HullY = RecordReading.Float(r, "hull size Y", 20),
            HullZ = RecordReading.Float(r, "hull size Z", 5),
            ExtraAttackSlots = RecordReading.Int(r, "extra attack slots", 0),
            BuyValue = RecordReading.Float(r, "buy value", 100),
            IsRobot = RecordReading.Bool(r, "is robot", false),
            WeatherImmunity = Combat.ArmourData.NumberedKinds(r, "weather immunity"),
            Swims = RecordReading.Bool(r, "swims", false),
            Carriable = RecordReading.Bool(r, "carriable", false),
            SingleGender = RecordReading.Bool(r, "single gender", false),
            Gigantic = RecordReading.Bool(r, "gigantic", false),
            Vampiric = RecordReading.Bool(r, "vampiric", false),
            NoHats = RecordReading.Bool(r, "no hats", false),
            NoShirts = RecordReading.Bool(r, "no shirts", false),
            NoShoes = RecordReading.Bool(r, "no shoes", false),
            CanEnterBuildings = !RecordReading.Bool(r, "cant enter buildings", false),
            SelfHealing = RecordReading.Bool(r, "self healing", false),
            StatMultipliers = BuildStatMap(Numbered("stats good"), Numbered("stats bad"),
                RecordReading.Float(r, "strength", 1), RecordReading.Float(r, "dexterity", 1)),
            Anatomy = anatomy,
            SeveredLimbs = [.. r.GetReferences("severed limbs").Select(x => new SlotReference(x.Values.Value0, x.TargetStringId))],
            LimbReplacements = [.. r.GetReferences("limb replacement").Select(x => new SlotReference(x.Values.Value0, x.TargetStringId))],
            SpecialFood = r.GetReferences("special food").Select(x => x.TargetStringId).ToHashSet(StringComparer.Ordinal),
        };
    }

    /// <summary>
    /// Whether <paramref name="other"/> is this same race object: a record only so a changed copy can be made with <c>with</c>, a race keeps
    /// the identity equality it had as a class (a copy with the same numbers is a different race).
    /// </summary>
    public bool Equals(RaceData? other) => ReferenceEquals(this, other);

    /// <summary>
    /// The identity hash, matching <see cref="Equals(RaceData?)"/>.
    /// </summary>
    public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);

    /// <summary>
    /// The type's name, as before it was a record.
    /// </summary>
    public override string ToString() => typeof(RaceData).FullName!;
}