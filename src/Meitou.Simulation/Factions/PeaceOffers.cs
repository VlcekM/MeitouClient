namespace Meitou.Simulation.Factions;

/// <summary>
/// A peace offer from one human faction to another it is at war with, or with mutual war a war offer to one it is not at war with
/// (<see cref="PeaceOffers"/>).
/// </summary>
/// <param name="From">The offering faction (<see cref="Player.PlayerFaction.Index"/>).</param>
/// <param name="To">The faction offered peace or war.</param>
/// <param name="Expires">The tick it lapses at.</param>
public readonly record struct PeaceOffer(int From, int To, long Expires)
{
    /// <summary>
    /// Whether it offers war (<see cref="Player.PlayerRoster.MutualWar"/>), not peace.
    /// </summary>
    public bool War { get; init; }

    /// <summary>
    /// Whether it offers an alliance between two neutral human factions.
    /// </summary>
    public bool Alliance { get; init; }
}

/// <summary>
/// The pending peace and war offers of a roster (docs/simulation.md "War and peace"; <b>Engine</b>): runtime state of the world, not saved and not
/// hashed (a load makes a new world, so a load drops them). One offer per direction of a pair: a new one replaces the old.
/// </summary>
public sealed class PeaceOffers
{
    /// <summary>
    /// How long an offer stays open, in game seconds.
    /// </summary>
    public const float LifeSeconds = 300;

    /// <summary>
    /// The offers, oldest first.
    /// </summary>
    readonly List<PeaceOffer> _pending = [];

    /// <summary>
    /// The open offers, oldest first.
    /// </summary>
    public IReadOnlyList<PeaceOffer> Pending => _pending;

    /// <summary>
    /// The offers <paramref name="faction"/> made or was made.
    /// </summary>
    public IReadOnlyList<PeaceOffer> Involving(int faction)
    {
        if (_pending.Count == 0) return [];

        return [.. _pending.Where(o => o.From == faction || o.To == faction)];
    }

    /// <summary>
    /// Whether <paramref name="from"/> has an open offer to <paramref name="to"/>.
    /// </summary>
    public bool Has(int from, int to) => _pending.Exists(o => o.From == from && o.To == to);

    /// <summary>
    /// The open offer of <paramref name="from"/> to <paramref name="to"/>; null for none.
    /// </summary>
    internal PeaceOffer? Find(int from, int to)
    {
        foreach (var offer in _pending)
        {
            if (offer.From == from && offer.To == to) return offer;
        }

        return null;
    }

    /// <summary>
    /// Opens <paramref name="offer"/>, replacing the same faction's earlier offer to the same faction.
    /// </summary>
    internal void Add(PeaceOffer offer)
    {
        Remove(offer.From, offer.To);
        _pending.Add(offer);
    }

    /// <summary>
    /// Closes the offer of <paramref name="from"/> to <paramref name="to"/>; false when there was none.
    /// </summary>
    internal bool Remove(int from, int to) => _pending.RemoveAll(o => o.From == from && o.To == to) > 0;

    /// <summary>
    /// Closes the offers between <paramref name="a"/> and <paramref name="b"/>, either way.
    /// </summary>
    internal void RemoveBetween(int a, int b) => _pending.RemoveAll(o => o.From == a && o.To == b || o.From == b && o.To == a);

    /// <summary>
    /// Closes the offers that lapsed by <paramref name="tick"/>, and the ones <paramref name="void"/> says no longer stand.
    /// </summary>
    internal void Expire(long tick, Func<PeaceOffer, bool> @void)
    {
        if (_pending.Count == 0) return;

        _pending.RemoveAll(o => o.Expires <= tick || @void(o));
    }
}
