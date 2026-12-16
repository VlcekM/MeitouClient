namespace Meitou.Simulation.Factions;

/// <summary>
/// A seat's command about war and peace between its human faction and another (<see cref="Diplomacy"/>, docs/simulation.md "War and peace";
/// <b>Engine</b>). <see cref="Faction"/> is the other faction's place in the faction list; the handler scopes by the seat's faction and posts what it
/// refuses.
/// </summary>
/// <param name="Faction">The other human faction.</param>
public abstract record DiplomacyCommand(int Faction) : SimCommand;

/// <summary>
/// The seat's faction declares war on <see cref="DiplomacyCommand.Faction"/>: at once and alone, whatever their treaty was. With mutual war
/// (<see cref="Player.PlayerRoster.MutualWar"/>) it offers war instead, which starts once that faction declares it too; an offer lapses after
/// <see cref="PeaceOffers.LifeSeconds"/>.
/// </summary>
public sealed record DeclareWarCommand(int Faction) : DiplomacyCommand(Faction);

/// <summary>
/// The seat's faction, at war with <see cref="DiplomacyCommand.Faction"/>, offers it peace; when that faction has offered peace already, this
/// accepts it and the two are at peace. An offer lapses after <see cref="PeaceOffers.LifeSeconds"/>.
/// </summary>
public sealed record OfferPeaceCommand(int Faction) : DiplomacyCommand(Faction);

/// <summary>
/// The seat's faction withdraws its peace offer, or with mutual war its war offer, to <see cref="DiplomacyCommand.Faction"/>.
/// </summary>
public sealed record WithdrawPeaceCommand(int Faction) : DiplomacyCommand(Faction);

/// <summary>
/// The seat's faction turns down the peace, alliance, or mutual-war offer <see cref="DiplomacyCommand.Faction"/> made it.
/// </summary>
public sealed record DeclinePeaceCommand(int Faction) : DiplomacyCommand(Faction);

/// <summary>
/// The seat's faction, neutral with <see cref="DiplomacyCommand.Faction"/>, offers it an alliance (leaders only); when that faction has offered
/// an alliance already, this accepts it and sets their treaty to allied. An offer lapses after <see cref="PeaceOffers.LifeSeconds"/>.
/// </summary>
public sealed record OfferAllianceCommand(int Faction) : DiplomacyCommand(Faction);

/// <summary>
/// The seat's faction ends its alliance with <see cref="DiplomacyCommand.Faction"/>, returning their treaty to neutral.
/// </summary>
public sealed record BreakAllianceCommand(int Faction) : DiplomacyCommand(Faction);

/// <summary>
/// The seat's faction has its character <paramref name="Character"/> dropped by its carrier, a character of a human faction mutual war keeps from
/// it (<see cref="ClanShield"/>; docs/simulation.md "Mutual war", <b>Engine</b>).
/// </summary>
/// <param name="Character">The carried character, of the seat's faction.</param>
public sealed record ReleaseCarriedCommand(CharacterId Character) : SimCommand;
