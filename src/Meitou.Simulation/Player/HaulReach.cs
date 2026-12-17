using Meitou.Data.Gameplay;
using Meitou.Simulation.Construction;

namespace Meitou.Simulation.Player;

/// <summary>
/// Which storages marked for public use a human faction's characters pick on their own (docs/simulation.md "Public use"; <b>Engine</b>): the AI
/// tab's Haul to storage, one per human faction. Only the automatic choice of a storage follows it, never an order or a job naming one.
/// </summary>
public enum HaulReach : byte
{
    /// <summary>
    /// Only the faction's own storages (and the ones it rents): the default.
    /// </summary>
    Private = 0,
    /// <summary>
    /// Also the public ones of human factions allied with it by treaty (<see cref="FactionTreaty.Allied"/>).
    /// </summary>
    Ally = 1,
    /// <summary>
    /// Also every public one, whoever owns it.
    /// </summary>
    Public = 2,
}

/// <summary>
/// Sets the giving seat's faction's <see cref="PlayerFaction.HaulReach"/>; any seat of the faction may.
/// </summary>
public sealed record HaulReachCommand(HaulReach Reach) : SimCommand;

/// <summary>
/// The public-use part of a character's automatic storage picks (<see cref="PlayerRoster.StoreReachOf"/>): its faction's
/// <see cref="HaulReach"/>, the faction (a position in the world's faction list) and, for <see cref="HaulReach.Ally"/>, the relations its treaties
/// are read from. The one place the reach is tested.
/// </summary>
internal readonly record struct StoreReach(HaulReach Reach, int Faction, FactionRelations? Relations)
{
    /// <summary>
    /// The reach of a character of no human faction, of the one human faction in a world that has one, and of every access test that is no
    /// automatic pick: any storage marked for public use.
    /// </summary>
    internal static StoreReach Any => new(HaulReach.Public, -1, null);

    /// <summary>
    /// Whether <paramref name="site"/> is marked for public use and the reach takes it: any for <see cref="HaulReach.Public"/>, one of an allied
    /// faction's for <see cref="HaulReach.Ally"/>, none for <see cref="HaulReach.Private"/>.
    /// </summary>
    internal bool TakesPublic(BuildSite site) =>
        site.PublicUse && Reach switch
        {
            HaulReach.Public => true,
            HaulReach.Ally => Relations is { } relations && relations.Treaty(Faction, site.Owner) == FactionTreaty.Allied,
            _ => false,
        };
}
