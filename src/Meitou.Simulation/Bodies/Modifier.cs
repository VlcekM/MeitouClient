using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.World;

namespace Meitou.Simulation.Bodies;

/// <summary>
/// How a modifier changes its number (docs/modding.md "Modifiers"). Every operation combines the same whatever the order mods set them: see
/// <see cref="TargetTerms.Apply"/> for the formula. A race trait (<see cref="ModifierTarget.IsTrait"/>) takes <see cref="ModifierOp.Set"/> only. New
/// operations are added at the end.
/// </summary>
public enum ModifierOp : byte
{
    /// <summary>
    /// Added after the scales and multiplies; the adds are summed.
    /// </summary>
    Add,

    /// <summary>
    /// A fraction of the value (0.2: 20% more, -0.5: half); the scales are summed, then applied once.
    /// </summary>
    Scale,

    /// <summary>
    /// A factor the value is multiplied by (0.7: 30% less); the factors are multiplied together, so two 0.7s give 0.49.
    /// </summary>
    Multiply,

    /// <summary>
    /// The most the value may be; the lowest cap wins.
    /// </summary>
    Cap,

    /// <summary>
    /// The least the value may be; the highest floor wins (a cap below it wins over it).
    /// </summary>
    Floor,

    /// <summary>
    /// The value in place of the game's own, before the other operations; of several, the one with the highest priority wins, ties going to the
    /// greater key (ordinal).
    /// </summary>
    Set,
}

/// <summary>
/// A number on a character's body that modifiers change besides its stats (docs/modding.md "Modifiers"). New numbers are added at the end.
/// </summary>
public enum BodyNumber : byte
{
    /// <summary>
    /// Carrying capacity in kilograms, after the strength formula (the number <see cref="CarryModifiers"/> change).
    /// </summary>
    Carry,

    /// <summary>
    /// The race's heal rate (RACE <c>heal rate</c>).
    /// </summary>
    HealRate,

    /// <summary>
    /// The race's bleed rate (RACE <c>bleed rate</c>).
    /// </summary>
    BleedRate,

    /// <summary>
    /// The race's hunger rate (RACE <c>hunger rate</c>).
    /// </summary>
    HungerRate,

    /// <summary>
    /// The blood the race's body holds: its minimum and maximum blood (RACE <c>min blood</c>, <c>max blood</c>) together.
    /// </summary>
    BloodCapacity,

    /// <summary>
    /// The race's running speed range (RACE <c>speed mult min</c> and <c>speed mult max</c> skill points) together.
    /// </summary>
    RunSpeed,

    /// <summary>
    /// The race's walking speed (RACE <c>walk speed</c>).
    /// </summary>
    WalkSpeed,

    /// <summary>
    /// The race's swimming speed multiplier (RACE <c>water speed mult</c>).
    /// </summary>
    SwimSpeed,

    /// <summary>
    /// The race's vision range multiplier (RACE <c>vision range mult</c>).
    /// </summary>
    VisionRange,

    /// <summary>
    /// The race's speed multiplier while fighting (RACE <c>combat move speed mult</c>).
    /// </summary>
    CombatMoveSpeed,

    /// <summary>
    /// The race's extra attack slots (RACE <c>extra attack slots</c>), rounded down after the modifiers.
    /// </summary>
    AttackSlots,

    /// <summary>
    /// What the damage reaching the body is multiplied by, after armour (1 without modifiers): hits and weather.
    /// </summary>
    DamageTaken,

    /// <summary>
    /// The race's price as a slave (RACE <c>buy value</c>).
    /// </summary>
    SlavePrice,
}

/// <summary>
/// A switch on a character's race that modifiers turn on or off (docs/modding.md "Modifiers"), through <see cref="ModifierOp.Set"/> only (an amount
/// other than 0 is on). New switches are added at the end.
/// </summary>
public enum RaceSwitch : byte
{
    /// <summary>
    /// Whether the body is a robot's (RACE <c>is robot</c>): robotic healing and repair beds, no hunger or blood, robot hits and first aid.
    /// </summary>
    IsRobot,

    /// <summary>
    /// Whether it swims in deep water rather than wading (RACE <c>swims</c>).
    /// </summary>
    Swims,

    /// <summary>
    /// Whether others can pick it up and carry it (RACE <c>carriable</c>).
    /// </summary>
    Carriable,

    /// <summary>
    /// Whether it may go into buildings (RACE <c>can enter buildings</c>).
    /// </summary>
    CanEnterBuildings,

    /// <summary>
    /// Whether its wounds treat themselves (RACE <c>self healing</c>), every body part's.
    /// </summary>
    SelfHealing,

    /// <summary>
    /// Whether it cannot wear hats (RACE <c>no hats</c>).
    /// </summary>
    NoHats,

    /// <summary>
    /// Whether it cannot wear shirts (RACE <c>no shirts</c>).
    /// </summary>
    NoShirts,

    /// <summary>
    /// Whether it cannot wear shoes (RACE <c>no shoes</c>): also bare feet on acid ground and the body shackles.
    /// </summary>
    NoShoes,
}

/// <summary>
/// What a modifier changes: a stat (any <see cref="StatsEnumerated"/>, a code mod's skill by its <see cref="ModSkill.Stat"/> number too), a
/// <see cref="BodyNumber"/>, or one of the race's traits: a <see cref="RaceSwitch"/>, an immunity to a kind of weather, or a special food it eats.
/// Traits take <see cref="ModifierOp.Set"/> only.
/// </summary>
public readonly record struct ModifierTarget
{
    /// <summary>
    /// What kind of target it is (0 for none: the default value, which no modifier accepts).
    /// </summary>
    readonly TargetKind _kind;

    /// <summary>
    /// The target's number within its kind: the stat, body number, switch or weather kind.
    /// </summary>
    readonly int _value;

    /// <summary>
    /// The special food's ITEM string id, for a food target.
    /// </summary>
    readonly string? _food;

    /// <summary>
    /// A target of <paramref name="kind"/>.
    /// </summary>
    ModifierTarget(TargetKind kind, int value, string? food = null) => (_kind, _value, _food) = (kind, value, food);

    /// <summary>
    /// The stat, or <see cref="StatsEnumerated.None"/> for any other target.
    /// </summary>
    public StatsEnumerated Stat => _kind == TargetKind.Stat ? (StatsEnumerated)_value : StatsEnumerated.None;

    /// <summary>
    /// The body number, when <see cref="IsBody"/>.
    /// </summary>
    public BodyNumber Number => _kind == TargetKind.Body ? (BodyNumber)_value : default;

    /// <summary>
    /// The switch, when <see cref="IsSwitch"/>.
    /// </summary>
    public RaceSwitch Switch => _kind == TargetKind.Switch ? (RaceSwitch)_value : default;

    /// <summary>
    /// The weather kind, for an immunity target; <see cref="WeatherAffecting.None"/> otherwise.
    /// </summary>
    public WeatherAffecting Immunity => _kind == TargetKind.Immunity ? (WeatherAffecting)_value : WeatherAffecting.None;

    /// <summary>
    /// The special food's ITEM string id, for a food target; null otherwise.
    /// </summary>
    public string? Food => _food;

    /// <summary>
    /// Whether it is a body number.
    /// </summary>
    public bool IsBody => _kind == TargetKind.Body;

    /// <summary>
    /// Whether it is a race switch.
    /// </summary>
    public bool IsSwitch => _kind == TargetKind.Switch;

    /// <summary>
    /// Whether it is one of the race's traits (a switch, an immunity or a special food), which take <see cref="ModifierOp.Set"/> only.
    /// </summary>
    public bool IsTrait => _kind >= TargetKind.Switch;

    /// <summary>
    /// Whether it is a target at all (not the default value).
    /// </summary>
    internal bool IsValid => _kind != TargetKind.None;

    /// <summary>
    /// The target as its kind number, value and food, which the wire codec writes (<see cref="FromParts"/> makes it again).
    /// </summary>
    internal (int Kind, int Value, string? Food) Parts => ((int)_kind, _value, _food);

    /// <summary>
    /// The target <see cref="Parts"/> described; null when the kind number is not one.
    /// </summary>
    internal static ModifierTarget? FromParts(int kind, int value, string? food) =>
        Enum.IsDefined((TargetKind)kind) ? new ModifierTarget((TargetKind)kind, value, food) : null;

    /// <summary>
    /// A stat, or a code mod's skill by its number. A stat sharing another's storage is that stat (<see cref="StatsEnumerated.Vet"/> and
    /// <see cref="StatsEnumerated.HiveMedic"/> are <see cref="StatsEnumerated.Medic"/>); throws for one with no storage (0, Weapons, Survival).
    /// </summary>
    public static ModifierTarget Of(StatsEnumerated stat)
    {
        if ((uint)stat >= StatsInfo.Count) return new(TargetKind.Stat, (int)stat);

        var storage = StatsInfo.StorageOf(stat);
        if (storage == StatsEnumerated.None) throw new ArgumentOutOfRangeException(nameof(stat), stat, "Not a stat with a value of its own.");
        return new(TargetKind.Stat, (int)storage);
    }

    /// <summary>
    /// A code mod's skill.
    /// </summary>
    public static ModifierTarget Of(ModSkill skill) => Of(skill?.Stat ?? throw new ArgumentNullException(nameof(skill)));

    /// <summary>
    /// A body number.
    /// </summary>
    public static ModifierTarget Of(BodyNumber number) =>
        Enum.IsDefined(number) ? new(TargetKind.Body, (int)number)
            : throw new ArgumentOutOfRangeException(nameof(number), number, "Not a body number.");

    /// <summary>
    /// A race switch.
    /// </summary>
    public static ModifierTarget Of(RaceSwitch raceSwitch) =>
        Enum.IsDefined(raceSwitch) ? new(TargetKind.Switch, (int)raceSwitch)
            : throw new ArgumentOutOfRangeException(nameof(raceSwitch), raceSwitch, "Not a race switch.");

    /// <summary>
    /// Immunity to weather of <paramref name="kind"/> (set on: immune; set off: not immune, even when the race is).
    /// </summary>
    public static ModifierTarget ImmuneTo(WeatherAffecting kind) =>
        kind != WeatherAffecting.None && Enum.IsDefined(kind) ? new(TargetKind.Immunity, (int)kind)
            : throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a kind of weather.");

    /// <summary>
    /// Eating the special food <paramref name="itemId"/>, an ITEM string id (set on: eats it; set off: does not, even when the race does).
    /// </summary>
    public static ModifierTarget Eats(string itemId)
    {
        ArgumentException.ThrowIfNullOrEmpty(itemId);
        return new(TargetKind.Food, 0, itemId);
    }

    /// <summary>
    /// The order targets are kept and hashed in, by kind then number (foods then by item id, ordinal: <see cref="Compare"/>).
    /// </summary>
    internal int Order => (int)_kind << 16 | _value;

    /// <summary>
    /// The order of two targets: <see cref="Order"/>, then the food's item id (ordinal).
    /// </summary>
    internal static int Compare(in ModifierTarget a, in ModifierTarget b)
    {
        int c = a.Order.CompareTo(b.Order);
        return c != 0 ? c : string.CompareOrdinal(a._food, b._food);
    }

    /// <summary>
    /// The kinds of target, in the order they are kept.
    /// </summary>
    enum TargetKind : byte
    {
        /// <summary>
        /// None (the default value).
        /// </summary>
        None,

        /// <summary>
        /// A stat.
        /// </summary>
        Stat,

        /// <summary>
        /// A body number.
        /// </summary>
        Body,

        /// <summary>
        /// A race switch.
        /// </summary>
        Switch,

        /// <summary>
        /// An immunity to a kind of weather.
        /// </summary>
        Immunity,

        /// <summary>
        /// A special food.
        /// </summary>
        Food,
    }
}

/// <summary>
/// One modifier: under <paramref name="Key"/> (unique per key, target and operation; prefix it with the mod's id), <paramref name="Op"/> changes
/// <paramref name="Target"/> by <paramref name="Amount"/>; <paramref name="Priority"/> matters only for <see cref="ModifierOp.Set"/>.
/// </summary>
public readonly record struct Modifier(string Key, ModifierTarget Target, ModifierOp Op, float Amount, int Priority = 0);
