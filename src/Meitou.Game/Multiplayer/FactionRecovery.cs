using Meitou.Simulation.Factions;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The host menu's faction recovery (docs/replication.md "Identity"): the human factions no present seat plays, which the host can give to a player
/// who lost their key or joins another way now, and the one chosen. Read from the snapshot the host's game shows.
/// </summary>
sealed class FactionRecovery(PlayerInterface player)
{
    /// <summary>
    /// The id of the faction chosen; empty for the first.
    /// </summary>
    string _chosen = "";

    /// <summary>
    /// The human factions no present seat plays, in the roster's order.
    /// </summary>
    internal IReadOnlyList<HumanFactionView> Unclaimed
    {
        get
        {
            var snapshot = player.Session.CurrentSnapshot;
            return [.. snapshot.HumanFactions.Where(f => !snapshot.Players.Any(p => p.Faction == f.Index && !p.Away))];
        }
    }

    /// <summary>
    /// The faction chosen (the first when the choice is gone); null when no faction is unclaimed.
    /// </summary>
    internal HumanFactionView? Chosen
    {
        get
        {
            var unclaimed = Unclaimed;
            if (unclaimed.Count == 0) return null;

            return unclaimed.FirstOrDefault(f => f.Id == _chosen) is { Id: not null } chosen ? chosen : unclaimed[0];
        }
    }

    /// <summary>
    /// The name the chosen faction is shown by; empty with none.
    /// </summary>
    internal string ChosenName => Chosen is { } faction ? player.ShownFactionName(faction.Index) ?? faction.Id : "";

    /// <summary>
    /// Chooses the faction <paramref name="delta"/> places on, round the list.
    /// </summary>
    internal void Step(int delta)
    {
        var unclaimed = Unclaimed;
        if (unclaimed.Count == 0) return;

        int at = Math.Max(0, unclaimed.ToList().FindIndex(f => f.Id == Chosen?.Id));
        _chosen = unclaimed[(at + delta + unclaimed.Count) % unclaimed.Count].Id;
    }
}
