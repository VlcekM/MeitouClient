using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.World;

namespace Meitou.Simulation.Factions;

/// <summary>
/// A server's PvP zone (<see cref="ServerScaling.PvpZone"/>, <c>--pvp-zone</c>; docs/simulation.md "PvP zone", <b>Engine</b>): the BIOME_GROUPs inside
/// which human factions may harm each other without a war and start none by it. <see cref="ClanShield"/> and <see cref="Diplomacy"/> ask it.
/// </summary>
public sealed class PvpZone
{
    #region Zone

    /// <summary>
    /// The biome map the zone's groups are positions in (the population's, with its area patches).
    /// </summary>
    readonly BiomeMap _map;

    /// <summary>
    /// For each of <see cref="BiomeMap.Groups"/>, whether it is in the zone.
    /// </summary>
    readonly bool[] _groups;

    /// <summary>
    /// A zone of the groups <paramref name="groups"/> marks in <paramref name="map"/>, named <paramref name="names"/>.
    /// </summary>
    PvpZone(BiomeMap map, bool[] groups, string names)
    {
        _map = map;
        _groups = groups;
        Names = names;
    }

    /// <summary>
    /// The zone's groups' names, comma-separated, as the players are shown them.
    /// </summary>
    public string Names { get; }

    /// <summary>
    /// Whether the world point <paramref name="at"/> is in the zone (its zone cell's group). Any thread.
    /// </summary>
    public bool Holds(Vector3 at)
    {
        var (cx, cz) = WeatherAreas.CellOf(at.X, at.Z);
        int group = _map.GroupOf(cx, cz);
        return group >= 0 && _groups[group];
    }

    #endregion

    #region Rule

    /// <summary>
    /// Whether the characters in slots <paramref name="a"/> and <paramref name="b"/> both stand in the world's PvP zone (last tick's positions). Any
    /// thread.
    /// </summary>
    internal static bool HoldsBoth(World world, int a, int b) => world.PvpZone is { } zone && Holds(world, zone, a) && Holds(world, zone, b);

    /// <summary>
    /// Whether the character in slot <paramref name="slot"/> stands in the world's PvP zone (last tick's position). Any thread.
    /// </summary>
    internal static bool Holds(World world, int slot) => world.PvpZone is { } zone && Holds(world, zone, slot);

    /// <summary>
    /// Whether the character in slot <paramref name="slot"/> stands in <paramref name="zone"/>; false for a slot last tick did not hold.
    /// </summary>
    static bool Holds(World world, PvpZone zone, int slot)
    {
        var previous = world.Characters.Previous;
        return (uint)slot < (uint)previous.Length && zone.Holds(previous[slot].Position);
    }

    #endregion

    #region Resolving

    /// <summary>
    /// A <c>--pvp-zone</c> that names no biome group of the world (<see cref="Resolve"/>): the server's start ends with its message.
    /// </summary>
    public sealed class SpecException(string message) : ArgumentException(message);

    /// <summary>
    /// The zone of a server not given <c>--pvp-zone</c> (engine choice): the Bast biome group.
    /// </summary>
    public const string Default = "Bast";

    /// <summary>
    /// The <c>--pvp-zone</c> value that runs a server without a zone (not <c>none</c>: a BIOME_GROUP is named NONE).
    /// </summary>
    public const string Off = "off";

    /// <summary>
    /// The zone <paramref name="spec"/> names in <paramref name="map"/>: comma-separated BIOME_GROUP string ids or names (any case), each taking every
    /// group it matches; <see cref="Off"/> or blank: none. Null takes <see cref="Default"/> where the map has it (no zone where it does not, as with a
    /// mod's world); a spec given throws when the world has no biome map, or a name matches no group with zone cells on the map.
    /// </summary>
    public static PvpZone? Resolve(string? spec, BiomeMap? map)
    {
        if (spec is null) return map is null ? null : Build(map, [Default], given: false);
        if (string.IsNullOrWhiteSpace(spec) || spec.Trim().Equals(Off, StringComparison.OrdinalIgnoreCase)) return null;
        if (map is null) throw new SpecException("--pvp-zone needs the game's areas map: this world has no biome groups");

        return Build(map, spec.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), given: true);
    }

    /// <summary>
    /// The zone of the groups <paramref name="entries"/> name in <paramref name="map"/>; an entry naming none throws when <paramref name="given"/>,
    /// else leaves no zone.
    /// </summary>
    static PvpZone? Build(BiomeMap map, IEnumerable<string> entries, bool given)
    {
        var groups = new bool[map.Groups.Count];
        var names = new List<string>();
        foreach (string entry in entries)
        {
            if (Mark(map, entry, groups, names)) continue;
            if (!given) return null;

            throw new SpecException($"--pvp-zone: no biome group named '{entry}' has land on the map");
        }

        return new PvpZone(map, groups, string.Join(", ", names));
    }

    /// <summary>
    /// Marks in <paramref name="groups"/> every group whose id or name is <paramref name="entry"/> and that paints a zone cell, adding its name to
    /// <paramref name="names"/> once; false when none does.
    /// </summary>
    static bool Mark(BiomeMap map, string entry, bool[] groups, List<string> names)
    {
        bool any = false;
        for (int g = 0; g < groups.Length; g++)
        {
            var group = map.Groups[g];
            bool named = group.Id == entry || string.Equals(group.Name, entry, StringComparison.OrdinalIgnoreCase);
            if (!named || !Painted(map, g)) continue;

            groups[g] = true;
            any = true;
            if (!names.Contains(group.Name)) names.Add(group.Name);
        }

        return any;
    }

    /// <summary>
    /// Whether group <paramref name="g"/> paints at least one zone cell of <paramref name="map"/>.
    /// </summary>
    static bool Painted(BiomeMap map, int g)
    {
        for (int cz = 0; cz < WeatherAreas.Cells; cz++)
        {
            for (int cx = 0; cx < WeatherAreas.Cells; cx++)
            {
                if (map.GroupOf(cx, cz) == g) return true;
            }
        }

        return false;
    }

    #endregion
}
