using Meitou.Data.Fcs;

namespace Meitou.Simulation.Saving;

/// <summary>
/// A character's dialogue state in its GAMESTATE_CHARACTER record (docs/formats/save.md "Locks, cages and sentences"; docs/game/dialogue.md "Memory and
/// saves"): the dialogue locks as the original's pairs <c>lok0</c>, <c>lok1</c>, ... (string = DIALOGUE string id, bool of the same key = locked;
/// <b>Observed</b>, <c>FUN_140679900</c>), and the <c>personality</c> int, the dialogue's personality tag (status <c>+0xd8</c>, written and read raw:
/// <b>Verified</b>, decompile of <c>FUN_140626580</c>, <c>FUN_140626830</c>), read when above 0 and written once known (rolled for the save when
/// not yet).
/// </summary>
public static class DialogueSave
{
    /// <summary>
    /// The key prefix of a dialogue lock pair and the personality key.
    /// </summary>
    const string LockPrefix = "lok", PersonalityKey = "personality";

    /// <summary>
    /// Reads the personality and the dialogue locks from a character's state record (nothing when there is none).
    /// </summary>
    public static void Read(FcsRecord? state, CharacterCold cold)
    {
        if (state is null) return;

        if (state.Ints.GetValueOrDefault(PersonalityKey) is > 0 and < Dialogue.Personality.Count and var p) cold.Personality = p;

        for (int i = 0; state.Strings.TryGetValue(LockPrefix + i, out var dialogue); i++)
        {
            if (dialogue.Length > 0)
                (cold.DialogueLocks ??= new(StringComparer.Ordinal))[dialogue] = state.Bools.GetValueOrDefault(LockPrefix + i);
        }
    }

    /// <summary>
    /// Writes the character's personality once known and its dialogue locks (<see cref="Write(FcsRecord, CharacterCold, int?)"/>).
    /// </summary>
    public static void Write(FcsRecord state, CharacterCold cold) => Write(state, cold, null);

    /// <summary>
    /// Writes the personality (<paramref name="personality"/>, else the character's once known; the record's own value stays otherwise) and the
    /// dialogue locks over the record's pairs (the old ones removed first).
    /// </summary>
    public static void Write(FcsRecord state, CharacterCold cold, int? personality)
    {
        int tag = personality ?? cold.Personality;
        if (tag > 0) state.Ints[PersonalityKey] = tag;

        for (int i = 0; state.Strings.Remove(LockPrefix + i) | state.Bools.Remove(LockPrefix + i); i++)
        {
        }

        if (cold.DialogueLocks is not { Count: > 0 } locks) return;

        int k = 0;
        foreach (var (dialogue, locked) in locks)
        {
            state.Strings[LockPrefix + k] = dialogue;
            state.Bools[LockPrefix + k] = locked;
            k++;
        }
    }
}
