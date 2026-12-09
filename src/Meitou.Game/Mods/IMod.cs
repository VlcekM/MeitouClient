namespace Meitou.Modding;

/// <summary>
/// A code mod's entry type, named by its manifest's <c>entry</c> and made with its public parameterless constructor (docs/modding.md "Lifecycle").
/// The game calls <see cref="Initialize"/> once at startup, after the data load and mod merge and before the first world is built, in <c>mods.cfg</c>
/// order.
/// </summary>
public interface IMod
{
    /// <summary>
    /// Registers what the mod adds and applies its Harmony patches. A throw disables the mod for the session: its registrations are dropped and its
    /// patches removed.
    /// </summary>
    void Initialize(ModContext context);
}
