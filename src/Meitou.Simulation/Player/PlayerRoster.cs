using Meitou.Simulation.Factions;

namespace Meitou.Simulation.Player;

/// <summary>
/// The world's human players (docs/simulation.md "Players"): their seats and the factions they play, each in the order they joined. Seat 0 and its
/// faction are <see cref="World.Player"/>; a single-player game has only them.
/// </summary>
public sealed class PlayerRoster
{
    /// <summary>
    /// The seats, by <see cref="PlayerSeat.Id"/>.
    /// </summary>
    readonly List<PlayerSeat> _seats;

    /// <summary>
    /// The human factions, in the order they were added.
    /// </summary>
    readonly List<PlayerFaction> _factions;

    /// <summary>
    /// The roster of <paramref name="first"/>'s seat and faction.
    /// </summary>
    internal PlayerRoster(PlayerState first)
    {
        _seats = [first.Seat];
        _factions = [first.Seat.Faction];
    }

    /// <summary>
    /// The seats, by <see cref="PlayerSeat.Id"/>.
    /// </summary>
    public IReadOnlyList<PlayerSeat> Seats => _seats;

    /// <summary>
    /// The human factions, in the order they were added.
    /// </summary>
    public IReadOnlyList<PlayerFaction> Factions => _factions;

    /// <summary>
    /// The seat numbered <paramref name="id"/>, or null when there is none.
    /// </summary>
    public PlayerSeat? Seat(int id) => id >= 0 && id < _seats.Count ? _seats[id] : null;

    /// <summary>
    /// The seat that gave <paramref name="command"/>, or null for a seat not at the world.
    /// </summary>
    public PlayerSeat? SeatOf(SimCommand command) => Seat(command.Seat);

    /// <summary>
    /// The characters <paramref name="command"/> orders: the ones it names (<paramref name="named"/>), else its seat's selection (a copy, so the
    /// order may change the selection). Seat 0 (the host's and the world's own commands) orders anybody, as a single player's game always has;
    /// another seat only its faction's characters (<see cref="PlayerSeat.MayOrder"/>). None for a seat not at the world.
    /// </summary>
    internal IReadOnlyList<CharacterId> Ordered(CharacterTable table, SimCommand command, IReadOnlyList<CharacterId> named)
    {
        if (SeatOf(command) is not { } seat) return [];

        var who = named.Count > 0 ? named : seat.Selection.ToArray();
        if (seat.Id == 0) return who;

        return [.. who.Where(id => seat.MayOrder(table, id))];
    }

    /// <summary>
    /// The human faction at <paramref name="faction"/> in the world's faction list, or null when that faction is not played (none for a negative one).
    /// </summary>
    public PlayerFaction? Of(int faction)
    {
        if (faction < 0) return null;

        foreach (var played in _factions)
        {
            if (played.Index == faction) return played;
        }
        return null;
    }

    /// <summary>
    /// Adds a human faction playing <paramref name="faction"/> of the world's faction list.
    /// </summary>
    internal PlayerFaction AddFaction(int faction)
    {
        var added = new PlayerFaction { Index = faction };
        _factions.Add(added);
        return added;
    }

    /// <summary>
    /// Adds a seat playing <paramref name="faction"/>, numbered after the last.
    /// </summary>
    internal PlayerSeat AddSeat(PlayerFaction faction)
    {
        var added = new PlayerSeat(_seats.Count, faction);
        _seats.Add(added);
        return added;
    }

    /// <summary>
    /// Prunes every seat (<see cref="PlayerSeat.Prune"/>; serial phases, after the commit).
    /// </summary>
    internal void Prune(CharacterTable table, SquadRegistry squads)
    {
        foreach (var seat in _seats)
        {
            seat.Prune(table, squads);
        }
    }

    /// <summary>
    /// Adds the hashed state: seat 0 and its faction as a single player's game hashes them (<see cref="PlayerState.Hash(ref StateHasher, PlayerSeat)"/>),
    /// then every other faction and seat, so a single-player game hashes as it always has.
    /// </summary>
    internal void Hash(ref StateHasher h)
    {
        var first = _seats[0];
        PlayerState.Hash(ref h, first);

        foreach (var faction in _factions)
        {
            if (faction == first.Faction) continue;
            faction.HashIdentity(ref h);
            faction.HashOptions(ref h);
        }
        for (int i = 1; i < _seats.Count; i++)
        {
            var seat = _seats[i];
            h.Add(_factions.IndexOf(seat.Faction));
            seat.HashSquad(ref h);
            seat.HashHands(ref h);
        }
    }
}
