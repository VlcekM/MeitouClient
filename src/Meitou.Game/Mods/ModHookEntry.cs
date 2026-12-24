using Meitou.Content;

namespace Meitou.Modding;

/// <summary>
/// The one way to report a mod's display-side piece that threw and is called no more; never call <see cref="CodeModFaults.Tell"/> alone for it, which
/// says nothing about an ordinary error.
/// </summary>
static class ModHookLog
{
    /// <summary>
    /// <paramref name="stage"/> of mod <paramref name="owner"/> threw <paramref name="e"/> and is turned off: one log line with the mod's id, and the
    /// player's notice when the mod was built for another version of the game (<see cref="CodeModFaults.Tell"/>).
    /// </summary>
    public static void TurnedOff(string owner, string stage, Exception e)
    {
        Console.Error.WriteLine($"mod       {owner}: {stage} failed and was turned off: {e}");
        CodeModFaults.Tell(owner, e);
    }
}

/// <summary>
/// One mod's registration of a display-side hook (a pose or camera modifier, a building event feed, a stats panel contributor): the mod's id, the
/// hook, and whether it threw; a faulted hook is not called again.
/// </summary>
sealed class ModHookEntry<T>(string owner, T hook)
{
    /// <summary>
    /// Set once the hook threw; read by the character repose workers, so kept volatile.
    /// </summary>
    volatile bool _faulted;

    /// <summary>
    /// The id of the mod that registered the hook.
    /// </summary>
    public string Owner => owner;

    /// <summary>
    /// The mod's hook.
    /// </summary>
    public T Hook => hook;

    /// <summary>
    /// Whether the hook threw; a faulted hook is not called again.
    /// </summary>
    public bool Faulted => _faulted;

    /// <summary>
    /// Turns the hook off after it threw <paramref name="e"/> in <paramref name="stage"/> (the hook's method or registration, by its name): one log
    /// line with the mod's id, and the player's notice when the mod was built for another version of the game (<see cref="CodeModFaults.Tell"/>).
    /// </summary>
    public void Fault(string stage, Exception e)
    {
        _faulted = true;
        ModHookLog.TurnedOff(owner, stage, e);
    }

    /// <summary>
    /// <paramref name="entries"/> with <paramref name="owner"/>'s <paramref name="hooks"/> added, ordered by <paramref name="priority"/>, lowest
    /// first; the sort is stable, so equal priorities keep the mods' load order and each mod's registration order.
    /// </summary>
    public static ModHookEntry<T>[] Ordered(ModHookEntry<T>[] entries, string owner, IReadOnlyList<T> hooks, Func<T, int> priority)
    {
        if (hooks.Count == 0) return entries;

        var added = hooks.Select(h => new ModHookEntry<T>(owner, h));
        return [.. entries.Concat(added).OrderBy(e => priority(e.Hook))];
    }
}
