namespace Meitou.Simulation.Player;

/// <summary>
/// How the human players of a session share the world (docs/simulation.md "Players"; <b>Engine</b>).
/// </summary>
public enum PlayerMode : byte
{
    /// <summary>
    /// Every seat plays the first human faction (the player faction): one purse, one set of relations, one squad list. A single player's game.
    /// </summary>
    SharedCoop,

    /// <summary>
    /// A joining seat founds a clan of its own and starts it like a new game; clans may also be founded from a faction's characters.
    /// </summary>
    FreeClans,
}

/// <summary>
/// The rules of <see cref="PlayerMode"/> every caller asks (the simulation's mode command, the hub's host request, the host menu).
/// </summary>
public static class PlayerModes
{
    /// <summary>
    /// Whether a world in <paramref name="from"/> may be put in <paramref name="to"/>: clans never go back to co-op, as the clans' factions,
    /// purses and property have no single faction to fold into.
    /// </summary>
    public static bool MayBecome(this PlayerMode from, PlayerMode to) => !(from == PlayerMode.FreeClans && to == PlayerMode.SharedCoop);

    /// <summary>
    /// The mode as <c>--player-mode</c>, the host's mode request and the server list name it: <c>coop</c> or <c>clans</c>.
    /// </summary>
    public static string OptionName(this PlayerMode mode) => mode == PlayerMode.FreeClans ? "clans" : "coop";
}
