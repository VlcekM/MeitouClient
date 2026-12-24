namespace Meitou.Simulation.Ai;

/// <summary>
/// What a character's finder found at its last look: who looked and the target.
/// </summary>
readonly record struct TargetPick(CharacterId Id, PlanTarget Target);

/// <summary>
/// The one way to keep and drop what the goals' finders found, a pick by the slot of the character that looked; never walk a goal's picks for stale
/// slots in the goal itself.
/// </summary>
static class GoalPicks
{
    /// <summary>
    /// Keeps <paramref name="target"/> as the pick of <paramref name="slot"/>, or drops its pick for none.
    /// </summary>
    public static void Keep(SortedDictionary<int, TargetPick> picks, int slot, CharacterId id, PlanTarget target)
    {
        if (target.IsNone) picks.Remove(slot);
        else picks[slot] = new TargetPick(id, target);
    }

    /// <summary>
    /// Drops the picks in <paramref name="picks"/> whose looker (<paramref name="looker"/>) no longer stands in their slot.
    /// </summary>
    public static void Prune<T>(CharacterTable table, SortedDictionary<int, T> picks, Func<T, CharacterId> looker)
    {
        if (picks.Count == 0) return;

        List<int>? stale = null;
        foreach (var (slot, pick) in picks)
        {
            if (!table.TryResolveNext(looker(pick), out int at) || at != slot) (stale ??= []).Add(slot);
        }

        if (stale is not null) foreach (int slot in stale) picks.Remove(slot);
    }
}
