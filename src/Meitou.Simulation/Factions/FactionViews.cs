namespace Meitou.Simulation.Factions;

/// <summary>
/// A faction humans play, as the interface names it (<see cref="WorldSnapshot.HumanFactions"/>): the first player's and every clan, with the names
/// their players gave them.
/// </summary>
/// <param name="Index">The faction's place in the world's faction list (<see cref="Player.PlayerFaction.Index"/>).</param>
/// <param name="Id">The faction's string id (a clan's own).</param>
/// <param name="Name">The name its players gave it (null: the record's).</param>
/// <param name="Clan">A clan: a human faction other than the first (<see cref="Player.PlayerRoster.IsOtherHuman"/>).</param>
public readonly record struct HumanFactionView(int Index, string Id, string? Name, bool Clan)
{
    /// <summary>
    /// Distinct human members of this faction, including offline bound players (<see cref="Player.PlayerRoster.HumanMembersOf"/>).
    /// </summary>
    public int HumanMembers { get; init; }

    /// <summary>
    /// Living player characters of this faction counted under its character cap (<see cref="SquadManagement.CappedHeads(World, Player.PlayerFaction)"/>).
    /// </summary>
    public int CappedHeads { get; init; }

    /// <summary>
    /// Led player squads of this faction in use, what a joining player must find room beside (<see cref="SquadManagement.SquadsInUse"/>).
    /// </summary>
    public int SquadCount { get; init; }

    /// <summary>
    /// The custom 3-letter tag its players gave the faction (<see cref="Player.PlayerFaction.FactionTag"/>); null uses the default derived from its name.
    /// </summary>
    public string? Tag { get; init; }
}

/// <summary>
/// A seat of the session as the interface lists it (<see cref="WorldSnapshot.Players"/>): who plays which faction. The player's identity is left out:
/// every client sees the listing (docs/replication.md "Moderation").
/// </summary>
/// <param name="Seat">The seat's number (<see cref="Player.PlayerSeat.Id"/>).</param>
/// <param name="Faction">The faction it plays (<see cref="HumanFactionView.Index"/>).</param>
/// <param name="Away">Nobody holds the seat now (<see cref="Player.PlayerSeat.Away"/>).</param>
public readonly record struct SeatListing(int Seat, int Faction, bool Away)
{
    /// <summary>
    /// The name its player joined with (<see cref="Player.PlayerSeat.PlayerName"/>; null: none).
    /// </summary>
    public string? PlayerName { get; init; }

    /// <summary>
    /// The seat's player's standing in its faction (<see cref="Player.FactionRoles"/>; docs/simulation.md "Ownership and leadership").
    /// </summary>
    public Player.FactionRole Role { get; init; }

    /// <summary>
    /// Admin cheat: hides this seat's player name from overhead nametags (<see cref="Player.PlayerSeat.HideName"/>).
    /// </summary>
    public bool HideName { get; init; }

    /// <summary>
    /// Whether this seat's player has muted their microphone or disabled proximity voice chat (<see cref="Player.PlayerSeat.VoiceMuted"/>).
    /// </summary>
    public bool VoiceMuted { get; init; }

    /// <summary>
    /// How the seat is named to players (<see cref="Player.PlayerSeat.NameOf"/>).
    /// </summary>
    public string Name => Player.PlayerSeat.NameOf(PlayerName, Seat);
}

/// <summary>
/// A present seat of the viewer's faction and the characters it selects (<see cref="WorldSnapshot.SeatSelections"/>).
/// </summary>
/// <param name="Seat">The seat's number (<see cref="Player.PlayerSeat.Id"/>).</param>
/// <param name="Selected">The characters it selects, in the order selected (<see cref="Player.PlayerSeat.Selection"/>).</param>
public readonly record struct SeatSelection(int Seat, IReadOnlyList<CharacterId> Selected)
{
    /// <summary>
    /// The name its player joined with (<see cref="Player.PlayerSeat.PlayerName"/>; null: none).
    /// </summary>
    public string? PlayerName { get; init; }

    /// <summary>
    /// How the seat is named to players (<see cref="Player.PlayerSeat.NameOf"/>).
    /// </summary>
    public string Name => Player.PlayerSeat.NameOf(PlayerName, Seat);
}

/// <summary>
/// A treaty between two factions (<see cref="WorldSnapshot.Treaties"/>, <see cref="Meitou.Data.Gameplay.FactionRelations.Treaties"/>).
/// </summary>
/// <param name="First">The lower faction index of the pair.</param>
/// <param name="Second">The higher faction index.</param>
/// <param name="Treaty">What they agreed.</param>
public readonly record struct TreatyView(int First, int Second, Meitou.Data.Gameplay.FactionTreaty Treaty);

/// <summary>
/// How a faction stands to another (<see cref="WorldSnapshot.Standings"/>): the relation value and what it makes of the two
/// (<see cref="Meitou.Data.Gameplay.FactionRelations.IsAlly"/>, <see cref="Meitou.Data.Gameplay.FactionRelations.IsHostile"/>).
/// </summary>
/// <param name="Value">The relation (<see cref="Meitou.Data.Gameplay.FactionRelations.Get"/>).</param>
/// <param name="Ally">At or above the ally threshold.</param>
/// <param name="Hostile">At or below the hostile threshold.</param>
public readonly record struct FactionStanding(float Value, bool Ally, bool Hostile);

/// <summary>
/// A faction of the world's faction list as the interface names it (<see cref="WorldSnapshot.FactionDirectory"/>): the record's id and name, and
/// whether it is one the player never sees (<c>not real</c>).
/// </summary>
/// <param name="Id">The faction's string id (a clan's own).</param>
/// <param name="Name">The record's name (a human faction's players may have renamed it: <see cref="HumanFactionView.Name"/>).</param>
/// <param name="NotReal">The record's <c>not real</c> flag: a pseudo faction the faction list leaves out.</param>
public readonly record struct FactionEntry(string Id, string Name, bool NotReal);
