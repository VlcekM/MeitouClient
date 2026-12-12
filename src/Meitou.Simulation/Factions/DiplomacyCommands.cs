namespace Meitou.Simulation.Factions;

/// <summary>
/// A seat's command about war and peace between its human faction and another (<see cref="Diplomacy"/>, docs/simulation.md "War and peace";
/// <b>Engine</b>). <see cref="Faction"/> is the other faction's place in the faction list; the handler scopes by the seat's faction and posts what it
/// refuses.
/// </summary>
/// <param name="Faction">The other human faction.</param>
public abstract record DiplomacyCommand(int Faction) : SimCommand;

/// <summary>
/// The seat's faction declares war on <see cref="DiplomacyCommand.Faction"/>: at once and alone, whatever their treaty was.
/// </summary>
public sealed record DeclareWarCommand(int Faction) : DiplomacyCommand(Faction);

/// <summary>
/// The seat's faction, at war with <see cref="DiplomacyCommand.Faction"/>, offers it peace; when that faction has offered peace already, this
/// accepts it and the two are at peace. An offer lapses after <see cref="PeaceOffers.LifeSeconds"/>.
/// </summary>
public sealed record OfferPeaceCommand(int Faction) : DiplomacyCommand(Faction);

/// <summary>
/// The seat's faction withdraws its peace offer to <see cref="DiplomacyCommand.Faction"/>.
/// </summary>
public sealed record WithdrawPeaceCommand(int Faction) : DiplomacyCommand(Faction);

/// <summary>
/// The seat's faction turns down the peace <see cref="DiplomacyCommand.Faction"/> offered it.
/// </summary>
public sealed record DeclinePeaceCommand(int Faction) : DiplomacyCommand(Faction);
