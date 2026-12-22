using Meitou.Simulation.Factions;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Ai;

/// <summary>
/// The town a squad is in and the game hour it came in (<see cref="Blackboard.InTown"/>, <see cref="Blackboard.InTownSince"/>), held while the squad
/// is out of the world. The original's platoon owns the blackboard (<c>FUN_1407ee2d0</c> makes it, +0xf8) and its unload and activation replace only
/// the active half (<c>FUN_1407ef4b0</c>, <c>FUN_1407ebdf0</c>, <b>Verified</b>), so a stay goes on while its squad is away.
/// </summary>
internal readonly record struct TownStay(CampaignTown Town, double Since)
{
    /// <summary>
    /// The stay of a squad in the world: its board's, else the one it hands to the board the AI gives it (<see cref="Squad.StayTown"/>); null for a
    /// squad with neither.
    /// </summary>
    internal static TownStay? Of(Squad squad) =>
        squad.Ai is { } board ? new TownStay(board.InTown, board.InTownSince) : Of(squad.StayTown, squad.StaySince);

    /// <summary>
    /// The stay a squad without a board holds: in <paramref name="town"/> since hour <paramref name="since"/>; null when neither is set.
    /// </summary>
    internal static TownStay? Of(CampaignTown town, double since) => town.IsNone && since == 0 ? null : new TownStay(town, since);

    /// <summary>
    /// Hashes the town and hour.
    /// </summary>
    internal void Hash(ref StateHasher h)
    {
        h.Add(0x4B537479);   // "KSty"
        h.Add(Town.Site);
        h.Add(Town.PlayerTown);
        h.Add(Town.Nest);
        h.Add(Since);
    }
}
