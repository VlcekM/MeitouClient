namespace Meitou.Simulation.Player;

/// <summary>
/// An invitation to a human faction (<see cref="ClanInvites"/>): seat <paramref name="From"/> asked seat <paramref name="To"/> to play
/// <paramref name="Faction"/> (a place in the faction list), until tick <paramref name="Expires"/>.
/// </summary>
/// <param name="From">The inviting seat's <see cref="PlayerSeat.Id"/>.</param>
/// <param name="To">The invited seat's <see cref="PlayerSeat.Id"/>.</param>
/// <param name="Faction">The faction the inviting seat played when it asked (<see cref="PlayerFaction.Index"/>).</param>
/// <param name="Expires">The tick the invitation lapses at.</param>
public readonly record struct ClanInvite(int From, int To, int Faction, long Expires);

/// <summary>
/// The pending invitations of a roster (docs/simulation.md "Players"; <b>Engine</b>): runtime state of the session, not saved and not hashed. A
/// second invitation of one seat to another replaces the first; an invitation lapses after <see cref="LifeSeconds"/>.
/// </summary>
public sealed class ClanInvites
{
    /// <summary>
    /// How long an invitation stays open, in game seconds.
    /// </summary>
    public const float LifeSeconds = 180;

    /// <summary>
    /// The most invitations one invited seat holds at once (the oldest is dropped past it).
    /// </summary>
    public const int MaxPerSeat = 8;

    /// <summary>
    /// The invitations, oldest first.
    /// </summary>
    readonly List<ClanInvite> _pending = [];

    /// <summary>
    /// The open invitations, oldest first.
    /// </summary>
    public IReadOnlyList<ClanInvite> Pending => _pending;

    /// <summary>
    /// The invitations <paramref name="seat"/> gave or holds.
    /// </summary>
    public IReadOnlyList<ClanInvite> Involving(int seat)
    {
        if (_pending.Count == 0) return [];

        return [.. _pending.Where(i => i.From == seat || i.To == seat)];
    }

    /// <summary>
    /// The invitation of seat <paramref name="to"/> from seat <paramref name="from"/> (-1: the oldest it holds), or null.
    /// </summary>
    public ClanInvite? Find(int to, int from)
    {
        foreach (var invite in _pending)
        {
            if (invite.To == to && (from < 0 || invite.From == from)) return invite;
        }

        return null;
    }

    /// <summary>
    /// Opens <paramref name="invite"/>: it replaces the one of the same seats, and the invited seat's oldest goes when it holds
    /// <see cref="MaxPerSeat"/>.
    /// </summary>
    internal void Add(ClanInvite invite)
    {
        Remove(invite.To, invite.From);
        if (_pending.Count(i => i.To == invite.To) >= MaxPerSeat) Remove(invite.To, -1);

        _pending.Add(invite);
    }

    /// <summary>
    /// Closes the invitation of seat <paramref name="to"/> from seat <paramref name="from"/> (-1: the oldest it holds).
    /// </summary>
    internal void Remove(int to, int from)
    {
        int at = _pending.FindIndex(i => i.To == to && (from < 0 || i.From == from));
        if (at < 0) return;

        _pending.RemoveAt(at);
    }

    /// <summary>
    /// Closes every invitation <paramref name="seat"/> was given.
    /// </summary>
    internal void RemoveHeldBy(int seat)
    {
        _pending.RemoveAll(i => i.To == seat);
    }

    /// <summary>
    /// Closes every invitation <paramref name="seat"/> gave.
    /// </summary>
    internal void RemoveGivenBy(int seat)
    {
        _pending.RemoveAll(i => i.From == seat);
    }

    /// <summary>
    /// Closes every invitation to play <paramref name="faction"/> (a faction list place).
    /// </summary>
    internal void RemoveFor(int faction)
    {
        _pending.RemoveAll(i => i.Faction == faction);
    }

    /// <summary>
    /// Closes the invitations that lapsed by <paramref name="tick"/>.
    /// </summary>
    internal void Expire(long tick)
    {
        if (_pending.Count == 0) return;

        _pending.RemoveAll(i => i.Expires <= tick);
    }
}
