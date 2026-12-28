using Meitou.Data.Save;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Simulation.Player;

/// <summary>
/// A verified Steam login and a proven direct key can share one saved member. Keep its original id for roles and character limits.
/// </summary>
internal sealed class MemberLogins
{
    /// <summary>
    /// Alternate login to original member, one to one. Neither login confers server privileges on the other.
    /// </summary>
    readonly Dictionary<string, string> _members = [];

    /// <summary>
    /// The alternate login to save alongside a binding.
    /// </summary>
    internal string? AliasOf(string member) => _members.FirstOrDefault(pair => pair.Value == member).Key;

    /// <summary>
    /// Restores only unambiguous pairs after all the original bindings are known.
    /// </summary>
    internal void Restore(PlayerRoster roster, IEnumerable<SaveBinding> bindings)
    {
        _members.Clear();
        var pairs = bindings.Where(b => b.Alias is not null).ToList();
        foreach (var binding in pairs)
        {
            string alias = binding.Alias!;
            string member = binding.PlayerId;
            if (!JoinProof.IsIdentity(alias) || !JoinProof.IsIdentity(member)) continue;
            if (IsSteam(alias) == IsSteam(member) || roster.FactionOfPlayer(alias) is not null) continue;
            if (roster.FactionOfPlayer(member) is null || pairs.Count(b => b.Alias == alias || b.PlayerId == member) != 1) continue;

            _members.Add(alias, member);
        }
    }

    /// <summary>
    /// Looks up the original member without changing the saved associations.
    /// </summary>
    internal string MemberOf(string login) => _members.GetValueOrDefault(login, login);

    /// <summary>
    /// Only Steam proves both credentials. Keep an existing direct member when Steam has never joined this world.
    /// </summary>
    internal string Resolve(PlayerRoster roster, string login, string key)
    {
        if (!CanLink(login, key)) return MemberOf(login);
        if (roster.FactionOfPlayer(login) is not null || roster.FactionOfPlayer(key) is null) return login;

        return key;
    }

    /// <summary>
    /// Records a pair only after admission. Neither an established binding nor another connection's pending join can become an alias.
    /// </summary>
    internal void Remember(PlayerRoster roster, string member, string login, string key, Func<string, bool> pending)
    {
        if (!CanLink(login, key)) return;

        string alias = member == key ? login : key;
        if (roster.FactionOfPlayer(alias) is not null || pending(alias)) return;

        _members.Add(alias, member);
    }

    /// <summary>
    /// Removes any alias mapping involving <paramref name="id"/> (as either alias or original member).
    /// </summary>
    internal void Forget(string id)
    {
        _members.Remove(id);
        foreach (string key in _members.Where(pair => pair.Value == id).Select(pair => pair.Key).ToList())
            _members.Remove(key);
    }

    /// <summary>
    /// A pair of verified credentials neither of which already belongs to a pair.
    /// </summary>
    bool CanLink(string login, string key) =>
        IsSteam(login) && !_members.ContainsKey(login) && !_members.ContainsValue(login) && !_members.ContainsKey(key) && !_members.ContainsValue(key);

    /// <summary>
    /// Whether this verified identity is a Steam account.
    /// </summary>
    static bool IsSteam(string id) => id.StartsWith(JoinProof.SteamPrefix, StringComparison.Ordinal);
}
