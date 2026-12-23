using Meitou.Data.Fcs;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Saving;

/// <summary>
/// The worn gear players took from an NPC in its GAMESTATE_CHARACTER record (<see cref="CharacterCold.Stripped"/>, the server's NPC redress,
/// <see cref="NpcRedress"/>): Meitou's own keys, written only while set and removed otherwise. The original ignores them.
/// </summary>
public static class StrippedGearSave
{
    /// <summary>
    /// The GAMESTATE_CHARACTER string key of the emptied sections, comma-separated.
    /// </summary>
    public const string SectionsKey = "meitou stripped";

    /// <summary>
    /// The GAMESTATE_CHARACTER float key of the game hour a player last took or gave.
    /// </summary>
    public const string SinceKey = "meitou stripped since";

    /// <summary>
    /// Reads the taken gear from a character's state record (nothing when there is none).
    /// </summary>
    public static void Read(FcsRecord? state, CharacterCold cold)
    {
        if (state is null) return;

        cold.Stripped = null;
        if (state.Strings.GetValueOrDefault(SectionsKey) is not { Length: > 0 } sections) return;

        var stripped = new StrippedGear { Since = state.Floats.GetValueOrDefault(SinceKey) };
        stripped.Sections.UnionWith(sections.Split(',', StringSplitOptions.RemoveEmptyEntries));
        cold.Stripped = stripped;
    }

    /// <summary>
    /// Writes the taken gear into a character's state record while there is any, else removes it.
    /// </summary>
    public static void Write(FcsRecord state, CharacterCold cold)
    {
        if (cold.Stripped is not { } stripped)
        {
            state.Strings.Remove(SectionsKey);
            state.Floats.Remove(SinceKey);
            return;
        }

        state.Strings[SectionsKey] = string.Join(',', stripped.Sections);
        state.Floats[SinceKey] = (float)stripped.Since;
    }
}
