namespace Meitou.Modding;

/// <summary>
/// The mods' holds on the hidden interface (<see cref="ModInterface.HoldHidden"/>): it is hidden while there is one, beside the player's own switch
/// (F7). Host thread only.
/// </summary>
sealed class ModHiddenHolds
{
    /// <summary>
    /// The holds, in the order taken.
    /// </summary>
    readonly List<ModHiddenHold> _holds = [];

    /// <summary>
    /// Whether a mod holds the interface hidden.
    /// </summary>
    internal bool Any => _holds.Count > 0;

    /// <summary>
    /// Whether <paramref name="hold"/> is still one of them.
    /// </summary>
    internal bool Has(ModHiddenHold hold) => _holds.Contains(hold);

    /// <summary>
    /// Adds a hold just taken.
    /// </summary>
    internal void Add(ModHiddenHold hold) => _holds.Add(hold);

    /// <summary>
    /// Releases a hold; false when it was none of them any more.
    /// </summary>
    internal bool Release(ModHiddenHold hold) => _holds.Remove(hold);

    /// <summary>
    /// Releases the holds of <paramref name="mod"/>, whose callback faulted.
    /// </summary>
    internal void ReleaseMod(string mod) => _holds.RemoveAll(h => h.Mod == mod);

    /// <summary>
    /// Drops every hold: the player brought the interface back, or their world is gone.
    /// </summary>
    internal void Drop() => _holds.Clear();
}

/// <summary>
/// One mod's hold on the hidden interface (<see cref="ModInterface.HoldHidden"/>): released by <see cref="Release"/> or <see cref="Dispose"/>. On the
/// host's thread, as every call of <see cref="ModInterface"/>.
/// </summary>
public sealed class ModHiddenHold : IDisposable
{
    /// <summary>
    /// The interface it was taken from.
    /// </summary>
    readonly ModInterface _owner;

    /// <summary>
    /// A hold of <paramref name="mod"/>, taken from <paramref name="owner"/>.
    /// </summary>
    internal ModHiddenHold(ModInterface owner, string mod)
    {
        _owner = owner;
        Mod = mod;
    }

    /// <summary>
    /// The id of the mod it belongs to.
    /// </summary>
    internal string Mod { get; }

    /// <summary>
    /// Whether it still hides the interface: not released, not dropped by the player bringing the interface back, its world still the one shown.
    /// </summary>
    public bool Held => _owner.Holds(this);

    /// <summary>
    /// Releases the hold; false when it was not held any more or the call is refused.
    /// </summary>
    public bool Release() => _owner.Release(this);

    /// <inheritdoc/>
    public void Dispose() => Release();
}
