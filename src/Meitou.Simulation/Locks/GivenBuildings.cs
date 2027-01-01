using Meitou.Data.Fcs;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Locks;

/// <summary>
/// The buildings of a human faction's own towns that it was given apart from the town (bought, taken over), by key: they stay its when a code mod's
/// claim takes the town from it, where every other building goes with the town (docs/simulation.md "Town claims"; Meitou, as the original has no town
/// that leaves the player). Without the mark such a house and one that is only the town's look alike in a save. Saved with the building
/// (<see cref="Key"/>).
/// </summary>
sealed class GivenBuildings
{
    /// <summary>
    /// The building state's key (bool, Meitou's own) of a building its town's owner was given apart from the town.
    /// </summary>
    const string Key = "meitou given apart from town";

    /// <summary>
    /// The buildings' keys.
    /// </summary>
    readonly HashSet<string> _given = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether <paramref name="building"/> was given to its town's owner apart from the town.
    /// </summary>
    public bool Contains(string building) => _given.Count > 0 && _given.Contains(building);

    /// <summary>
    /// Marks <paramref name="building"/> as given apart from its town, or takes the mark off.
    /// </summary>
    public void Set(string building, bool given)
    {
        if (given) _given.Add(building);
        else _given.Remove(building);
    }

    /// <summary>
    /// Takes the marks off a town's buildings.
    /// </summary>
    public void Forget(TownSite site)
    {
        if (_given.Count == 0) return;

        foreach (var b in site.Buildings) _given.Remove(b.Key);
    }

    /// <summary>
    /// Reads the marks of a loaded save's towns that are a human faction's.
    /// </summary>
    public void Read(World world, PopulationData data, IReadOnlyDictionary<string, FcsRecord> states)
    {
        foreach (var site in data.Sites)
        {
            if (world.Players.Of(data.FactionOfSite(site.Index)) is null) continue;

            foreach (var b in site.Buildings)
            {
                if (states.GetValueOrDefault(b.Key)?.Bools.GetValueOrDefault(Key) == true) _given.Add(b.Key);
            }
        }
    }

    /// <summary>
    /// Writes a building's mark into its saved state, or drops it.
    /// </summary>
    public static void Write(FcsRecord state, bool given)
    {
        if (given) state.Bools[Key] = true;
        else state.Bools.Remove(Key);
    }

    /// <summary>
    /// Adds the marks to the world's state hash, in key order (nothing without one, so worlds without them hash as before).
    /// </summary>
    public void Hash(ref StateHasher h)
    {
        if (_given.Count == 0) return;

        h.Add(0x4749564E);
        foreach (string building in _given.Order(StringComparer.Ordinal)) h.Add(Rng.StableHash(building));
    }
}
