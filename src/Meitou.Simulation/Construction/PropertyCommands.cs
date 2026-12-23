namespace Meitou.Simulation.Construction;

/// <summary>
/// A property one human faction can give another (docs/simulation.md "Property transfer"): an outpost by its <see cref="PlayerTown.Number"/>, a
/// bought town house by its building key, or one building of an outpost (a plot: its root site's id, with the outpost's number).
/// </summary>
/// <param name="Town">The outpost's number; 0 for a house.</param>
/// <param name="Building">The house's building key, or the plot's root site id; "" for an outpost.</param>
public readonly record struct PropertyRef(int Town, string Building)
{
    /// <summary>
    /// Whether it names a whole outpost.
    /// </summary>
    public bool IsOutpost => Town > 0 && string.IsNullOrEmpty(Building);

    /// <summary>
    /// Whether it names one building of an outpost with what stands in it (docs/simulation.md "Eminent domain").
    /// </summary>
    public bool IsPlot => Town > 0 && !string.IsNullOrEmpty(Building);

    /// <summary>
    /// Whether it names a town house (a level town's, or an admin-placed one).
    /// </summary>
    public bool IsHouse => Town <= 0;

    /// <summary>
    /// The outpost numbered <paramref name="town"/>.
    /// </summary>
    public static PropertyRef Outpost(int town) => new(town, "");

    /// <summary>
    /// The town house <paramref name="building"/>.
    /// </summary>
    public static PropertyRef House(string building) => new(0, building);

    /// <summary>
    /// The building whose root site is <paramref name="building"/> in outpost <paramref name="town"/>.
    /// </summary>
    public static PropertyRef Plot(int town, string building) => new(town, building);

    /// <summary>
    /// The faction that owns it now: an outpost's owner, a plot's root site's, a house's (its property's, else its doors'); -1 for none.
    /// </summary>
    public int OwnerIn(World world)
    {
        if (IsOutpost) return world.Buildings.FindTown(Town)?.Owner ?? -1;
        if (IsPlot) return world.Buildings.Find(Building)?.Owner ?? -1;

        return world.Fixtures.PropertyOwner(Building) ?? world.Buildings.Find(Building)?.Owner ?? world.Fixtures.OwnerOf(Building);
    }
}

/// <summary>
/// A seat's command about giving a property to another human faction (<see cref="PropertyTransfers"/>, docs/simulation.md "Property transfer";
/// <b>Engine</b>). The handler scopes by the giving seat's faction and posts what it refuses.
/// </summary>
public abstract record PropertyCommand : SimCommand;

/// <summary>
/// The seat offers <paramref name="Property"/>, which its faction owns, to the human faction at <paramref name="Recipient"/> (a place in the faction
/// list). An offer of the same property replaces the faction's earlier one; it lapses after <see cref="PropertyOffers.LifeSeconds"/>.
/// </summary>
public sealed record PropertyOfferCommand(PropertyRef Property, int Recipient) : PropertyCommand;

/// <summary>
/// The seat takes offer <paramref name="Offer"/>, made to its faction, of <paramref name="Property"/> (what the seat saw offered; another property
/// under that number is refused).
/// </summary>
public sealed record PropertyAcceptCommand(int Offer, PropertyRef Property) : PropertyCommand;

/// <summary>
/// The seat turns down offer <paramref name="Offer"/>, made to its faction.
/// </summary>
public sealed record PropertyDeclineCommand(int Offer) : PropertyCommand;

/// <summary>
/// The seat withdraws offer <paramref name="Offer"/>, made by its faction.
/// </summary>
public sealed record PropertyCancelCommand(int Offer) : PropertyCommand;

/// <summary>
/// The seat claims <paramref name="Property"/>, abandoned by a dissolved clan (<see cref="Factions.ClanDissolution"/>), for its faction: refused unless
/// a character of the faction stands near it (<see cref="PropertyTransfers.ClaimReach"/>).
/// </summary>
public sealed record PropertyClaimCommand(PropertyRef Property) : PropertyCommand;
