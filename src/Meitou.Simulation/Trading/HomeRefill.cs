using Meitou.Data.Fcs;

namespace Meitou.Simulation.Trading;

/// <summary>
/// The clocks of the server's loot respawn for homes (<c>--loot-respawn</c>, <see cref="World.LootRespawnHours"/>; Meitou, not in the original,
/// where a home's containers are filled once; docs/simulation.md "Loot respawn"): a town building whose container a player opened has its
/// stock filled again that many game hours after the first opening since its last fill. The fill itself is <see cref="TradeSystem"/>'s
/// (<c>RefillHomes</c>), which ends the clock. Saved per building (<see cref="OpenedKey"/>), only while it runs. Serial phases only.
/// </summary>
public sealed class HomeRefill
{
    /// <summary>
    /// The save key of a building's clock in its GAMESTATE_BUILDING (float: the game hour of the first opening; Meitou's own,
    /// docs/formats/save.md).
    /// </summary>
    internal const string OpenedKey = "meitou loot opened";

    /// <summary>
    /// The game hour (<see cref="World.GameHours"/>) a player first opened a container of each building since its last fill, by building key.
    /// </summary>
    readonly SortedDictionary<string, double> _opened = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether the loaded save's clocks were read (<see cref="Load"/>).
    /// </summary>
    bool _loaded;

    /// <summary>
    /// A player's window opened on container <paramref name="fixture"/>: with the option on, its building's clock starts unless one runs. Only a
    /// town building's container counts (not a camp's piece, a ground bag or a building a player placed).
    /// </summary>
    internal void Opened(World world, Locks.Fixture fixture)
    {
        if (world.LootRespawnHours <= 0 || fixture is not { Contents: not null, Site: >= 0, Nest: false }) return;

        Load(world);
        _opened.TryAdd(fixture.Building, world.GameHours);
    }

    /// <summary>
    /// The buildings whose clock runs, in key order (a copy: the caller ends clocks while it walks them).
    /// </summary>
    internal List<string> Running(World world)
    {
        Load(world);
        return [.. _opened.Keys];
    }

    /// <summary>
    /// Whether <paramref name="building"/>'s clock runs: its state is written so the clock is kept (<c>SaveCapture</c>).
    /// </summary>
    internal bool Runs(string building) => _opened.ContainsKey(building);

    /// <summary>
    /// The game hour <paramref name="building"/>'s stock is filled again: the option's hours after its first opening; null: no clock runs.
    /// </summary>
    internal double? DueAt(World world, string building) =>
        _opened.TryGetValue(building, out double opened) ? opened + world.LootRespawnHours : null;

    /// <summary>
    /// The building was filled again, or never will be: its clock ends, and the next opening starts a new one.
    /// </summary>
    internal void End(string building) => _opened.Remove(building);

    /// <summary>
    /// Writes each running clock into its building's saved state (<see cref="OpenedKey"/>) and takes the key out of every other state.
    /// </summary>
    internal void Write(World world, IReadOnlyDictionary<string, FcsRecord> buildings)
    {
        Load(world);

        foreach (var (key, state) in buildings)
        {
            if (_opened.TryGetValue(key, out double opened)) state.Floats[OpenedKey] = (float)opened;
            else state.Floats.Remove(OpenedKey);
        }
    }

    /// <summary>
    /// Reads the loaded save's clocks, once: every building state with <see cref="OpenedKey"/>.
    /// </summary>
    void Load(World world)
    {
        if (_loaded) return;

        _loaded = true;
        foreach (var (key, state) in world.Fixtures.Saved ?? new Dictionary<string, FcsRecord>())
        {
            if (state.Floats.TryGetValue(OpenedKey, out float opened)) _opened.TryAdd(key, opened);
        }
    }
}
