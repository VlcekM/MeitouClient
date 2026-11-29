using System.Globalization;
using Meitou.Data.Fcs;
using Meitou.Data.Save;

namespace Meitou.Simulation.Saving;

/// <summary>
/// A platoon record's slave list (docs/formats/save.md "NPC platoons", <c>slave count</c>): <c>slave count</c> and a CHARACTER handle
/// <c>slave&lt;k&gt;</c> per slave, the original's ownership set, which its loader takes as written and does not rebuild from the slaves'
/// <c>slaver</c> handles. The original writes the handles in ascending container then slot (<b>Observed</b>: every entry of a long game's save).
/// </summary>
public static class SlaveListSave
{
    /// <summary>
    /// The platoon key holding the number of entries.
    /// </summary>
    public const string CountKey = "slave count";

    /// <summary>
    /// The handles of the list, in the record's order.
    /// </summary>
    public static List<Hand> Read(FcsRecord platoon)
    {
        int count = platoon.Ints.GetValueOrDefault(CountKey);
        var slaves = new List<Hand>(Math.Max(count, 0));
        for (int k = 0; k < count; k++)
        {
            var hand = Hand.Read(platoon, Key(k));
            if (!hand.IsNull) slaves.Add(hand);
        }

        return slaves;
    }

    /// <summary>
    /// Replaces the list with <paramref name="slaves"/>, each once, in the original's order; the old entries' keys are removed.
    /// </summary>
    public static void Write(FcsRecord platoon, IEnumerable<Hand> slaves)
    {
        int old = platoon.Ints.GetValueOrDefault(CountKey);
        for (int k = 0; k < old; k++)
            foreach (string part in (string[])["TYPE", "C", "CS", "I", "S"]) platoon.Ints.Remove(Key(k) + part);

        var sorted = slaves
            .DistinctBy(h => (h.C, h.I))
            .OrderBy(h => h.C)
            .ThenBy(h => h.I)
            .ToList();
        for (int k = 0; k < sorted.Count; k++) sorted[k].Write(platoon, Key(k));
        platoon.Ints[CountKey] = sorted.Count;
    }

    /// <summary>
    /// The key prefix of the <paramref name="k"/>-th entry.
    /// </summary>
    static string Key(int k) => "slave" + k.ToString(CultureInfo.InvariantCulture);
}
