using Meitou.Data.Fcs;
using Meitou.Data.Save;
using Meitou.Simulation.Factions;

namespace Meitou.Simulation.Saving;

/// <summary>
/// One CAMERA unique entry. The player flag and responsible faction travel with the character when an import renumbers the table.
/// </summary>
internal readonly record struct SavedUnique(string Id, int State, bool Player, Hand Handle, string? Faction = null)
{
    /// <summary>
    /// Read populated slots in their saved order. Older saves have no faction id.
    /// </summary>
    internal static IEnumerable<SavedUnique> Read(FcsRecord record)
    {
        int count = record.Ints.GetValueOrDefault("num usedUniques");
        for (int k = 0; k < count; k++)
        {
            if (record.Strings.GetValueOrDefault($"usedUniques{k}") is not { } id) continue;

            yield return new SavedUnique(id, record.Ints.GetValueOrDefault($"usedUniquesState{k}", 1),
                record.Bools.GetValueOrDefault($"usedUniquesPlayer{k}"), Hand.Read(record, $"usedUniques{k}handle"),
                record.Strings.GetValueOrDefault(UniqueCharacters.FactionKey + k));
        }
    }

    /// <summary>
    /// Clear the previous slots before capture or import writes the new list.
    /// </summary>
    internal static void Clear(FcsRecord record)
    {
        int old = record.Ints.GetValueOrDefault("num usedUniques");
        for (int k = 0; k < old || record.Strings.ContainsKey($"usedUniques{k}"); k++)
        {
            record.Strings.Remove($"usedUniques{k}");
            record.Strings.Remove(UniqueCharacters.FactionKey + k);
            record.Ints.Remove($"usedUniquesState{k}");
            record.Bools.Remove($"usedUniquesPlayer{k}");
            foreach (var part in new[] { "TYPE", "C", "CS", "I", "S" }) record.Ints.Remove($"usedUniques{k}handle{part}");
        }

        record.Ints["num usedUniques"] = 0;
    }

    /// <summary>
    /// Append the entire entry in one slot.
    /// </summary>
    internal void Append(FcsRecord record)
    {
        int k = record.Ints["num usedUniques"];
        record.Strings[$"usedUniques{k}"] = Id;
        record.Ints[$"usedUniquesState{k}"] = State;
        record.Bools[$"usedUniquesPlayer{k}"] = Player;
        if (Player && Faction is not null) record.Strings[UniqueCharacters.FactionKey + k] = Faction;

        Handle.Write(record, $"usedUniques{k}handle");
        record.Ints["num usedUniques"] = k + 1;
    }
}
