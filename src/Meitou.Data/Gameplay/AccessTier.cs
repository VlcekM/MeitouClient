namespace Meitou.Data.Gameplay;

/// <summary>
/// Who may enter or use a player-owned building, storage, crafting station, or shop counter (<b>Engine</b>).
/// </summary>
public enum AccessTier : byte
{
    /// <summary>
    /// Only the owning faction.
    /// </summary>
    Private = 0,

    /// <summary>
    /// The owning faction and its permanent treaty allies (<see cref="FactionTreaty.Allied"/>).
    /// </summary>
    Ally = 1,

    /// <summary>
    /// The owning faction, its permanent treaty allies, and its temporary coalition mates (<see cref="FactionRelations.IsTacticalAlly"/>).
    /// </summary>
    Coalition = 2,

    /// <summary>
    /// Every faction.
    /// </summary>
    Public = 3,
}
