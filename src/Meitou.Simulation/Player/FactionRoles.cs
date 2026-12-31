using Meitou.Simulation.Factions;

namespace Meitou.Simulation.Player;

/// <summary>
/// A player's standing in their human faction (<see cref="FactionRoles"/>): the owner, a leader, or a member.
/// </summary>
public enum FactionRole : byte
{
    /// <summary>
    /// A member: plays the faction, orders the squads it may control, never declares war.
    /// </summary>
    Member = 0,

    /// <summary>
    /// A leader, promoted by the owner: also declares war, manages alliances, invites players and assigns squad control for the faction.
    /// </summary>
    Leader = 1,

    /// <summary>
    /// The owner: a leader who also promotes and demotes the others, kicks members, transfers ownership and controls every squad they did not step
    /// back from.
    /// </summary>
    Owner = 2,
}

/// <summary>
/// Who runs a human faction (docs/simulation.md "Ownership and leadership", <b>Engine</b>): its owner, its leaders and which players may control
/// each of its squads. A player is named by their member key (<see cref="PlayerSeat.MemberKey"/>), so the roles outlive a seat and a load. A squad
/// with no list is open to every member; the owner controls every squad whatever its list, except those they stepped back from. Changed by
/// <see cref="Factions.Leadership"/>.
/// </summary>
public sealed class FactionRoles
{
    #region Owner and leaders

    /// <summary>
    /// The leaders other than the owner, in the order promoted.
    /// </summary>
    readonly List<string> _leaders = [];

    /// <summary>
    /// The owner's member key; null while the faction has none (<see cref="Factions.Leadership"/> then names one).
    /// </summary>
    public string? Owner { get; internal set; }

    /// <summary>
    /// The leaders other than the owner, in the order promoted.
    /// </summary>
    public IReadOnlyList<string> Leaders => _leaders;

    /// <summary>
    /// The role of the player <paramref name="key"/> names.
    /// </summary>
    public FactionRole RoleOf(string key) =>
        key == Owner
            ? FactionRole.Owner
            : _leaders.Contains(key)
                ? FactionRole.Leader
                : FactionRole.Member;

    /// <summary>
    /// Whether the player <paramref name="key"/> names leads the faction: its owner or a leader.
    /// </summary>
    public bool Leads(string key) => RoleOf(key) != FactionRole.Member;

    /// <summary>
    /// Makes <paramref name="key"/> a leader; false when it led already.
    /// </summary>
    internal bool Promote(string key)
    {
        if (Leads(key)) return false;

        _leaders.Add(key);
        return true;
    }

    /// <summary>
    /// Makes the leader <paramref name="key"/> a member again; false when it was no leader (the owner is never demoted).
    /// </summary>
    internal bool Demote(string key) => _leaders.Remove(key);

    /// <summary>
    /// The player <paramref name="key"/> left the faction: it no longer owns or leads it. Its squad lists keep it, so a player who comes back
    /// controls what they did.
    /// </summary>
    internal void Forget(string key)
    {
        _leaders.Remove(key);
        if (Owner != key) return;

        Owner = null;
        _steppedBack.Clear();
    }

    /// <summary>
    /// Makes <paramref name="next"/> the owner in place of the present one, who becomes a leader. The squads the former owner stepped back from stay
    /// closed to them, by the squad's list (an open squad's starts as every member of <paramref name="members"/> but the two).
    /// </summary>
    internal void HandOver(string next, IReadOnlyList<string> members)
    {
        string? previous = Owner;
        if (previous == next) return;

        foreach (int squad in _steppedBack)
        {
            if (_squads.TryGetValue(squad, out var list)) list.RemoveAll(key => key == previous);
            else _squads[squad] = [.. members.Where(m => m != previous && m != next)];
        }

        _steppedBack.Clear();
        Owner = next;
        Demote(next);
        if (previous is not null) Promote(previous);
    }

    /// <summary>
    /// Moves <paramref name="from"/>'s role (owner or leader) and squad control entries onto <paramref name="to"/>.
    /// </summary>
    internal void TransferMember(string from, string to)
    {
        if (Owner == from)
        {
            Owner = to;
            _leaders.Remove(to);
        }

        int leaderAt = _leaders.IndexOf(from);
        if (leaderAt >= 0)
        {
            if (Owner == to || _leaders.Contains(to)) _leaders.RemoveAt(leaderAt);
            else _leaders[leaderAt] = to;
        }

        foreach (var list in _squads.Values)
        {
            int at = list.IndexOf(from);
            if (at < 0) continue;

            if (list.Contains(to)) list.RemoveAt(at);
            else list[at] = to;
        }
    }

    /// <summary>
    /// Puts back the roles a save held: <paramref name="owner"/> and <paramref name="leaders"/> (the owner and repeats left out).
    /// </summary>
    internal void Restore(string? owner, IEnumerable<string> leaders)
    {
        Owner = owner;
        _leaders.Clear();
        foreach (string key in leaders) Promote(key);
    }

    #endregion

    #region Squad control

    /// <summary>
    /// The members who may control each squad that has a list, by squad id; a squad not listed is open to every member.
    /// </summary>
    readonly Dictionary<int, List<string>> _squads = [];

    /// <summary>
    /// The squads the owner chose not to control, by squad id; the present owner's alone.
    /// </summary>
    readonly HashSet<int> _steppedBack = [];

    /// <summary>
    /// The squads with a list and the members on it, by squad id.
    /// </summary>
    internal IReadOnlyDictionary<int, List<string>> SquadLists => _squads;

    /// <summary>
    /// The members who may control squad <paramref name="squad"/>, or null when every member may.
    /// </summary>
    public IReadOnlyList<string>? ControllersOf(int squad) => _squads.GetValueOrDefault(squad);

    /// <summary>
    /// Whether the owner chose not to control squad <paramref name="squad"/>. Any thread.
    /// </summary>
    public bool OwnerSteppedBack(int squad) => _steppedBack.Contains(squad);

    /// <summary>
    /// Whether the player <paramref name="key"/> names is the owner and chose not to control squad <paramref name="squad"/>. Any thread.
    /// </summary>
    internal bool SteppedBack(int squad, string key) => key == Owner && OwnerSteppedBack(squad);

    /// <summary>
    /// Whether the player <paramref name="key"/> names may control squad <paramref name="squad"/>: the owner unless they stepped back from it, any
    /// member of an open squad, else one on its list. Any thread.
    /// </summary>
    public bool MayControl(int squad, string key) =>
        key == Owner ? !OwnerSteppedBack(squad) : !_squads.TryGetValue(squad, out var list) || list.Contains(key);

    /// <summary>
    /// Lets the player <paramref name="key"/> control squad <paramref name="squad"/> or not. An open squad's list starts as every member of
    /// <paramref name="members"/>; a list holding every member again opens the squad. The owner steps back from the squad or takes it up again, its
    /// list as it was. False when nothing changed.
    /// </summary>
    internal bool SetControl(int squad, string key, bool allowed, IReadOnlyList<string> members)
    {
        if (MayControl(squad, key) == allowed) return false;
        if (key == Owner) return allowed ? _steppedBack.Remove(squad) : _steppedBack.Add(squad);

        if (!_squads.TryGetValue(squad, out var list)) _squads[squad] = list = [.. members.Where(m => m != Owner)];

        if (allowed) list.Add(key);
        else list.Remove(key);

        if (members.All(m => m == Owner || list.Contains(m))) _squads.Remove(squad);
        return true;
    }

    /// <summary>
    /// Removes every unseated member key (where <paramref name="isSeated"/> returns false) from squad <paramref name="squad"/>'s control list,
    /// leaving an open squad untouched. False when nothing changed.
    /// </summary>
    internal bool ClearOfflineControl(int squad, Func<string, bool> isSeated)
    {
        if (!_squads.TryGetValue(squad, out var list)) return false;

        return list.RemoveAll(key => !isSeated(key)) > 0;
    }

    /// <summary>
    /// Puts back a squad's list a save held (none for an empty one: an open squad).
    /// </summary>
    internal void RestoreControl(int squad, IEnumerable<string> keys) => _squads[squad] = [.. keys.Distinct()];

    /// <summary>
    /// Puts back that the owner stepped back from <paramref name="squad"/>, as a save held it.
    /// </summary>
    internal void RestoreSteppedBack(int squad) => _steppedBack.Add(squad);

    /// <summary>
    /// Drops the lists of the squads <paramref name="squads"/> no longer finds, and the owner's stepping back from them.
    /// </summary>
    internal void PruneSquads(SquadRegistry squads)
    {
        if (_steppedBack.Count > 0)
        {
            // Capture a block-local reference so an empty set needs no closure.
            var registry = squads;
            _steppedBack.RemoveWhere(squad => registry.Find(squad) is null);
        }

        if (_squads.Count == 0) return;

        List<int>? gone = null;
        foreach (int squad in _squads.Keys)
            if (squads.Find(squad) is null) (gone ??= []).Add(squad);
        if (gone is null) return;

        foreach (int squad in gone) _squads.Remove(squad);
    }

    #endregion

    #region State hash

    /// <summary>
    /// Whether the owner and leaders say more than a single player's game does: anyone other than <paramref name="usual"/> owns the faction (none
    /// named yet says nothing), or it has a leader.
    /// </summary>
    internal bool LeadersChanged(string? usual) => Owner is not null && Owner != usual || _leaders.Count > 0;

    /// <summary>
    /// Whether the roles say more than a single player's game does: <see cref="LeadersChanged"/>, a squad list, or a squad
    /// the owner stepped back from.
    /// </summary>
    internal bool Changed(string? usual) => LeadersChanged(usual) || _squads.Count > 0 || _steppedBack.Count > 0;

    /// <summary>
    /// Adds the roles when they say more than <paramref name="usual"/> owning the faction (<see cref="Changed"/>), so a single player's game hashes
    /// as before them.
    /// </summary>
    internal void Hash(ref StateHasher h, string? usual)
    {
        if (!Changed(usual)) return;

        h.Add(0x526F6C65);
        h.Add(Owner is null ? 0 : Rng.StableHash(Owner));
        foreach (string leader in _leaders) h.Add(Rng.StableHash(leader));

        foreach (var (squad, list) in _squads.OrderBy(s => s.Key))
        {
            h.Add(squad);
            foreach (string key in list) h.Add(Rng.StableHash(key));
        }

        if (_steppedBack.Count == 0) return;

        h.Add(0x4261636B);
        foreach (int squad in _steppedBack.Order()) h.Add(squad);
    }

    #endregion
}
