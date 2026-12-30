using System.Globalization;
using Meitou.Data.Fcs;

namespace Meitou.Simulation.Saving;

/// <summary>
/// The weapon a character carries to a storage on its back, in its GAMESTATE_CHARACTER record (<see cref="CharacterCold.BackLoad"/>): Meitou's own
/// <c>meitou back load</c> (the row of the back it lies in, a space, the weapon's record id), written only while there is one and removed otherwise.
/// The original ignores it.
/// </summary>
static class BackLoadSave
{
    /// <summary>
    /// The GAMESTATE_CHARACTER key of the weapon.
    /// </summary>
    const string Key = "meitou back load";

    /// <summary>
    /// Reads the weapon from a character's state record (nothing when there is none).
    /// </summary>
    public static void Read(FcsRecord? state, CharacterCold cold)
    {
        if (state is null) return;

        cold.BackLoad = state.Strings.GetValueOrDefault(Key)?.Split(' ', 2) is [var row, var record]
            && int.TryParse(row, NumberStyles.None, CultureInfo.InvariantCulture, out int y) ? (record, y) : null;
    }

    /// <summary>
    /// Writes the weapon into a character's state record while it carries one, else removes the key.
    /// </summary>
    public static void Write(FcsRecord state, CharacterCold cold)
    {
        if (cold.BackLoad is { } load) state.Strings[Key] = string.Create(CultureInfo.InvariantCulture, $"{load.Row} {load.Record}");
        else state.Strings.Remove(Key);
    }
}
