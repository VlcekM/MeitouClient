namespace Meitou.Simulation.Construction;

/// <summary>
/// What a property transfer includes, as its preview shows it (<see cref="PropertyScope.Preview"/>).
/// </summary>
/// <param name="Buildings">The finished buildings that stand on their own (walls and gates among them; a house counts itself).</param>
/// <param name="Unfinished">The construction sites not finished yet.</param>
/// <param name="Furniture">The finished pieces standing in or on another building.</param>
/// <param name="Storages">The storages among them.</param>
/// <param name="Items">The items the storages hold (stacks counted by their quantity).</param>
/// <param name="Rocks">The worked rocks that joined the outpost.</param>
public readonly record struct PropertyPreview(int Buildings, int Unfinished, int Furniture, int Storages, int Items, int Rocks);

/// <summary>
/// An offer of a property from one human faction to another (<see cref="PropertyOffers"/>).
/// </summary>
/// <param name="Id">The offer's number in this world, never given twice.</param>
/// <param name="Property">The property offered.</param>
/// <param name="Name">Its name as offered (the outpost's or the house's).</param>
/// <param name="From">The offering faction (<see cref="Player.PlayerFaction.Index"/>).</param>
/// <param name="FromId">The offering faction's string id, rechecked on acceptance.</param>
/// <param name="To">The recipient faction.</param>
/// <param name="ToId">The recipient faction's string id, rechecked on acceptance.</param>
/// <param name="Seat">The seat that made the offer.</param>
/// <param name="Expires">The tick it lapses at.</param>
/// <param name="Preview">What it includes.</param>
/// <param name="Scope">The fingerprint of the included assets (<see cref="PropertyScope.Fingerprint"/>): an offer whose property's fingerprint
/// differs is void.</param>
public readonly record struct PropertyOffer(int Id, PropertyRef Property, string Name, int From, string FromId, int To, string ToId, int Seat,
    long Expires, PropertyPreview Preview, ulong Scope);

/// <summary>
/// The pending property offers of a roster (docs/simulation.md "Property transfer"; <b>Engine</b>): runtime state of the world, not saved and not
/// hashed (a load makes a new world, so a load drops them). One offer per property: a new offer of it replaces the old.
/// </summary>
public sealed class PropertyOffers
{
    /// <summary>
    /// How long an offer stays open, in game seconds.
    /// </summary>
    public const float LifeSeconds = 300;

    /// <summary>
    /// The most offers one faction has open at once (its oldest is dropped past it).
    /// </summary>
    public const int MaxPerFaction = 8;

    /// <summary>
    /// The offers, oldest first.
    /// </summary>
    readonly List<PropertyOffer> _pending = [];

    /// <summary>
    /// The last offer number given.
    /// </summary>
    int _lastId;

    /// <summary>
    /// The building registry's <see cref="BuildingRegistry.Revision"/> the offers were last checked at (<see cref="PropertyTransfers.Step"/>).
    /// </summary>
    internal long CheckedRevision { get; set; } = -1;

    /// <summary>
    /// The open offers, oldest first.
    /// </summary>
    public IReadOnlyList<PropertyOffer> Pending => _pending;

    /// <summary>
    /// The offers <paramref name="faction"/> made or was made.
    /// </summary>
    public IReadOnlyList<PropertyOffer> Involving(int faction)
    {
        if (_pending.Count == 0) return [];

        return [.. _pending.Where(o => o.From == faction || o.To == faction)];
    }

    /// <summary>
    /// The offer numbered <paramref name="id"/>, or null.
    /// </summary>
    public PropertyOffer? Find(int id)
    {
        foreach (var offer in _pending)
        {
            if (offer.Id == id) return offer;
        }

        return null;
    }

    /// <summary>
    /// The next offer number.
    /// </summary>
    internal int NextId() => ++_lastId;

    /// <summary>
    /// Opens <paramref name="offer"/>: it replaces any offer of the same property, and the offering faction's oldest goes when it has
    /// <see cref="MaxPerFaction"/>.
    /// </summary>
    internal void Add(PropertyOffer offer)
    {
        _pending.RemoveAll(o => o.Property == offer.Property);
        if (_pending.Count(o => o.From == offer.From) >= MaxPerFaction)
            _pending.RemoveAt(_pending.FindIndex(o => o.From == offer.From));

        _pending.Add(offer);
    }

    /// <summary>
    /// Closes the offer numbered <paramref name="id"/>.
    /// </summary>
    internal void Remove(int id) => _pending.RemoveAll(o => o.Id == id);

    /// <summary>
    /// Closes the offers that lapsed by <paramref name="tick"/>.
    /// </summary>
    internal void Expire(long tick)
    {
        if (_pending.Count == 0) return;

        _pending.RemoveAll(o => o.Expires <= tick);
    }
}
