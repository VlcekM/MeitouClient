using Meitou.Data.Save;

namespace Meitou.Simulation.Saving;

/// <summary>
/// A save's platoons by name (<see cref="SavePlatoon.Name"/>), each name's in the save's order (<see cref="SaveGame.Platoons"/>): a capture step that
/// looks platoons up by name for each squad or roaming platoon asks this, where a scan of every platoon for each made it quadratic. It holds the
/// platoons the save had when it was made; the step tells it of every platoon it adds or removes, so a lookup finds what a scan of the save's list
/// would find then.
/// </summary>
sealed class PlatoonNames
{
    /// <summary>
    /// The platoons of each name, in the save's order; a name with none has no entry.
    /// </summary>
    readonly Dictionary<string, List<SavePlatoon>> _byName;

    /// <summary>
    /// The platoons <paramref name="game"/> holds now.
    /// </summary>
    public PlatoonNames(SaveGame game)
    {
        _byName = new Dictionary<string, List<SavePlatoon>>(game.Platoons.Count, StringComparer.Ordinal);
        foreach (var platoon in game.Platoons) Add(platoon);
    }

    /// <summary>
    /// The first platoon named <paramref name="name"/>; null when there is none.
    /// </summary>
    public SavePlatoon? First(string name) => _byName.TryGetValue(name, out var named) ? named[0] : null;

    /// <summary>
    /// The first platoon named <paramref name="name"/> that <paramref name="match"/> accepts; null when there is none.
    /// </summary>
    public SavePlatoon? First(string name, Func<SavePlatoon, bool> match)
    {
        if (!_byName.TryGetValue(name, out var named)) return null;

        foreach (var platoon in named)
            if (match(platoon)) return platoon;

        return null;
    }

    /// <summary>
    /// A platoon added at the end of the save's list.
    /// </summary>
    public void Add(SavePlatoon platoon)
    {
        if (!_byName.TryGetValue(platoon.Name, out var named)) _byName[platoon.Name] = named = [];
        named.Add(platoon);
    }

    /// <summary>
    /// A platoon removed from the save's list; one it does not hold changes nothing.
    /// </summary>
    public void Remove(SavePlatoon platoon)
    {
        if (!_byName.TryGetValue(platoon.Name, out var named) || !named.Remove(platoon)) return;

        if (named.Count == 0) _byName.Remove(platoon.Name);
    }
}
