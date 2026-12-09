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
