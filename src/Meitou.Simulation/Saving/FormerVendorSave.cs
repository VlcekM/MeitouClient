using Meitou.Data.Fcs;

namespace Meitou.Simulation.Saving;

/// <summary>
/// A replaced shop vendor's mark in its GAMESTATE_CHARACTER record (<see cref="CharacterCold.FormerVendor"/>, the server's vendor respawn,
/// <see cref="Population.ShopVendorRespawn"/>): Meitou's own <c>meitou former vendor</c> (bool), written only while set and removed otherwise. The
/// original ignores it.
/// </summary>
public static class FormerVendorSave
{
    /// <summary>
    /// The GAMESTATE_CHARACTER key of the mark.
    /// </summary>
    public const string Key = "meitou former vendor";

    /// <summary>
    /// Reads the mark from a character's state record (nothing when there is none).
    /// </summary>
    public static void Read(FcsRecord? state, CharacterCold cold)
    {
        if (state is null) return;

        cold.FormerVendor = state.Bools.GetValueOrDefault(Key);
    }

    /// <summary>
    /// Writes the mark into a character's state record while it is set, else removes it.
    /// </summary>
    public static void Write(FcsRecord state, CharacterCold cold)
    {
        if (cold.FormerVendor) Mark(state);
        else state.Bools.Remove(Key);
    }

    /// <summary>
    /// Sets the mark in the state record of a character that is not in the world (one of a save's platoons that has not come in), so it comes in
    /// replaced.
    /// </summary>
    public static void Mark(FcsRecord state) => state.Bools[Key] = true;
}
