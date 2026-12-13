using Meitou.Data.Fcs;

namespace Meitou.Simulation.Saving;

/// <summary>
/// A returned unique's old body's mark in its GAMESTATE_CHARACTER record (<see cref="CharacterCold.FormerUnique"/>, the server's boss respawn,
/// <see cref="Population.BossRespawn"/>): Meitou's own <c>meitou former unique</c> (bool), written only while set and removed otherwise. The
/// original ignores it. Kept apart from <see cref="FormerVendorSave"/>: another key of another rule.
/// </summary>
public static class FormerUniqueSave
{
    /// <summary>
    /// The GAMESTATE_CHARACTER key of the mark.
    /// </summary>
    public const string Key = "meitou former unique";

    /// <summary>
    /// Reads the mark from a character's state record (nothing when there is none).
    /// </summary>
    public static void Read(FcsRecord? state, CharacterCold cold)
    {
        if (state is null) return;

        cold.FormerUnique = state.Bools.GetValueOrDefault(Key);
    }

    /// <summary>
    /// Writes the mark into a character's state record while it is set, else removes it.
    /// </summary>
    public static void Write(FcsRecord state, CharacterCold cold)
    {
        if (cold.FormerUnique) Mark(state);
        else state.Bools.Remove(Key);
    }

    /// <summary>
    /// Sets the mark in the state record of a character that is not in the world (one of a save's platoons that has not come in), so it comes in
    /// as an old body.
    /// </summary>
    public static void Mark(FcsRecord state) => state.Bools[Key] = true;

    /// <summary>
    /// Whether a save's platoon member out of the world is an old body: by its state as it left the world, else by its save record.
    /// </summary>
    public static bool Marked(SavedMember member) =>
        member.Cold?.FormerUnique ?? member.Source.GameState?.Bools.GetValueOrDefault(Key) == true;
}
