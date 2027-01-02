using Meitou.Data.Save;

namespace Meitou.Simulation.Saving;

/// <summary>
/// The one way to take who plays out of a save that leaves the server (a feedback report, docs/feedback.md "Multiplayer"); never rewrite the
/// bindings, roles or squad lists one by one. On a server a player id is the player's identity (a Steam player's SteamID64), which only the host and
/// the admins see (docs/replication.md "Identity").
/// </summary>
static class SaveIdentities
{
    /// <summary>
    /// Writes each player id in the captured <paramref name="game"/> as <c>player-1</c>, <c>player-2</c> and so on, the same id the same name
    /// everywhere (numbered in the bindings' order first): the clans' bindings, roles, members and map pins (<see cref="SaveClans.HideIdentities"/>) and the squads'
    /// control lists (<see cref="SquadControlSave.HideIdentities"/>). A seat's member key (<c>#</c> and its number) names no one and stays.
    /// Only for a capture's own records, which nothing reads after the write.
    /// </summary>
    internal static void Hide(SaveGame game) => Hide(game.Clans, game.Platoons);

    /// <summary>
    /// <see cref="Hide(SaveGame)"/> over the save's <paramref name="clans"/> (null: none) and the player faction's <paramref name="platoons"/>.
    /// </summary>
    internal static void Hide(SaveClans? clans, IEnumerable<SavePlatoon> platoons) =>
        Remap(clans, platoons, new Dictionary<string, string>(StringComparer.Ordinal));

    /// <summary>
    /// Use the same rewrite for detached benchmark saves. The selected members have synthetic logins in <paramref name="names"/> already.
    /// Everyone else gets an anonymous label, so no original account can be used to connect to a mapped clan.
    /// </summary>
    internal static void Remap(SaveClans? clans, IEnumerable<SavePlatoon> platoons, Dictionary<string, string> names)
    {
        string Hidden(string id)
        {
            if (id.StartsWith('#')) return id;

            if (!names.TryGetValue(id, out string? name)) names[id] = name = $"player-{names.Count + 1}";

            return name;
        }

        clans?.HideIdentities(Hidden);
        foreach (var platoon in platoons.Concat(clans?.Platoons ?? [])) SquadControlSave.HideIdentities(platoon.Record, Hidden);
    }
}
