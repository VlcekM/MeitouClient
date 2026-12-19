using Meitou.Data.Gameplay.Bodies;

namespace Meitou.Lua;

/// <summary>
/// Maps KenshiLua <c>CharStats</c> field names (such as <c>_strength</c>, <c>_toughness</c>, <c>meleeAttack</c>, <c>bows</c>)
/// to Meitou's <see cref="StatsEnumerated"/> values.
/// </summary>
internal static class LuaStatMap
{
    /// <summary>
    /// Every KenshiLua stat field name paired with its <see cref="StatsEnumerated"/> storage slot.
    /// </summary>
    internal static readonly (string Name, StatsEnumerated Stat)[] All =
    [
        ("_strength", StatsEnumerated.Strength),
        ("_toughness", StatsEnumerated.Toughness),
        ("_athletics", StatsEnumerated.Athletics),
        ("_dexterity", StatsEnumerated.Dexterity),
        ("swimming", StatsEnumerated.Swimming),
        ("perception", StatsEnumerated.Perception),
        ("meleeAttack", StatsEnumerated.MeleeAttack),
        ("meleeDefence", StatsEnumerated.MeleeDefence),
        ("katanas", StatsEnumerated.Katanas),
        ("sabres", StatsEnumerated.Sabres),
        ("hackers", StatsEnumerated.Hackers),
        ("blunt", StatsEnumerated.Blunt),
        ("heavyWeapons", StatsEnumerated.HeavyWeapons),
        ("unarmed", StatsEnumerated.MartialArts),
        ("bows", StatsEnumerated.Crossbows),
        ("turrets", StatsEnumerated.Turrets),
        ("polearms", StatsEnumerated.Polearms),
        ("dodge", StatsEnumerated.Dodge),
        ("stealth", StatsEnumerated.Stealth),
        ("assassination", StatsEnumerated.Assassination),
        ("thieving", StatsEnumerated.Thieving),
        ("lockpicking", StatsEnumerated.Lockpicking),
        ("medic", StatsEnumerated.Medic),
        ("robotics", StatsEnumerated.Robotics),
        ("science", StatsEnumerated.Science),
        ("engineering", StatsEnumerated.Engineering),
        ("labouring", StatsEnumerated.Labouring),
        ("farming", StatsEnumerated.Farming),
        ("cooking", StatsEnumerated.Cooking),
        ("weaponSmith", StatsEnumerated.SmithingWeapon),
        ("armourSmith", StatsEnumerated.SmithingArmour),
        ("bowSmith", StatsEnumerated.SmithingBow),
        ("friendlyFire", StatsEnumerated.FriendlyFire),
    ];

    /// <summary>
    /// Lookup table from KenshiLua <c>CharStats</c> field name to <see cref="StatsEnumerated"/>.
    /// </summary>
    static readonly Dictionary<string, StatsEnumerated> ByName = BuildMap();

    /// <summary>
    /// Builds <see cref="ByName"/> from <see cref="All"/>.
    /// </summary>
    static Dictionary<string, StatsEnumerated> BuildMap()
    {
        Dictionary<string, StatsEnumerated> map = new(All.Length, StringComparer.Ordinal);
        foreach (var (name, stat) in All) map[name] = stat;
        return map;
    }

    /// <summary>
    /// Resolves a KenshiLua <c>CharStats</c> field name to its <see cref="StatsEnumerated"/>; returns <see cref="StatsEnumerated.None"/> if unknown.
    /// </summary>
    internal static StatsEnumerated Resolve(string name) =>
        ByName.TryGetValue(name, out StatsEnumerated stat) ? stat : StatsEnumerated.None;
}
