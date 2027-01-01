using Meitou.Data.Fcs;

namespace Meitou.Simulation.Population;

/// <summary>
/// The one way to save, read and hash the camps cleared for good in a town (<see cref="TownSite.ClearedCamps"/>): a GAMESTATE_TOWN key the game
/// ignores (docs/formats/save.md "Cleared camps").
/// </summary>
static class TownCamps
{
    /// <summary>
    /// What stands for the camp at the town's own centre (<c>spawn in town centre</c>) among the homes: no building's key.
    /// </summary>
    public const string Centre = "centre";

    /// <summary>
    /// The key holding the homes whose camps are cleared, with <c>|</c> between them.
    /// </summary>
    const string Key = "meitou cleared camps";

    /// <summary>
    /// The homes a town's saved state names, or <see cref="Centre"/>; none without the key.
    /// </summary>
    public static string[] Read(FcsRecord state) =>
        state.Strings.GetValueOrDefault(Key)?.Split('|', StringSplitOptions.RemoveEmptyEntries) ?? [];

    /// <summary>
    /// Writes a town's cleared camps into its saved state, or drops the key without any.
    /// </summary>
    public static void Write(FcsRecord state, IReadOnlyCollection<string> cleared)
    {
        if (cleared.Count == 0) state.Strings.Remove(Key);
        else state.Strings[Key] = string.Join('|', cleared);
    }

    /// <summary>
    /// Adds the cleared camps to the world's state hash, in site order (nothing without one, so worlds without them hash as before).
    /// </summary>
    public static void Hash(ref StateHasher h, IReadOnlyList<TownSite> sites)
    {
        for (int i = 0; i < sites.Count; i++)
        {
            var cleared = sites[i].ClearedCamps;
            if (cleared.Count == 0) continue;

            h.Add(0x43414D50);
            h.Add(i);
            h.Add(Rng.StableHash(string.Join('|', cleared)));
        }
    }
}
