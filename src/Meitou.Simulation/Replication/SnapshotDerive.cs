using Meitou.Data.Gameplay.Bodies;

namespace Meitou.Simulation.Replication;

/// <summary>
/// The members a replica works out itself from the public, faction and seat data it receives (<see cref="SnapshotBucket.Derived"/>), and the
/// publish fills with the same rules: a replica that applies them to a rebuilt character holds what the server's own fill gives it.
/// </summary>
public static class SnapshotDerive
{
    /// <summary>
    /// <see cref="CharacterSnapshot.HostileToPlayer"/>: the character fights one of the viewer's faction's characters (the faction member
    /// <see cref="CharacterSnapshot.FightsPlayer"/>), or its faction is hostile to the viewer's (<see cref="FactionPart.HostileTo"/>), the same as
    /// <see cref="CharacterFacts.HostileToPlayer"/> over the relation table.
    /// </summary>
    public static bool HostileToPlayer(CharacterSnapshot c, FactionPart faction) =>
        c.FightsPlayer || faction.HostileTo(c.Faction);

    /// <summary>
    /// <see cref="HostileToPlayer(CharacterSnapshot, FactionPart)"/> from the relation row itself (what a replica holds of the faction part).
    /// </summary>
    public static bool HostileToPlayer(CharacterSnapshot c, bool hostileToAll, IReadOnlyList<bool> hostileRow) =>
        c.FightsPlayer || IsHostile(hostileToAll, hostileRow, c.Faction);

    /// <summary>
    /// Whether a character of faction place <paramref name="faction"/> is hostile by the relation row: every faction is when the world has no table,
    /// a place beyond the row is a faction the table does not know, hostile.
    /// </summary>
    public static bool IsHostile(bool hostileToAll, IReadOnlyList<bool> hostileRow, int faction) =>
        hostileToAll || (uint)faction >= (uint)hostileRow.Count || hostileRow[faction];

    /// <summary>
    /// <see cref="CharacterSnapshot.CanStealthKo"/>: the seat's selection has a knock-out member (<see cref="SeatPart.KoAttacker"/>) other than
    /// the character, which is an NPC alive, with a body, not carried and not an animal (<see cref="Carrying.CarrySystem.CanBeKnockedOut"/>).
    /// </summary>
    public static bool CanStealthKo(CharacterSnapshot c, SeatPart seat) => CanStealthKo(c, seat.KoAttacker);

    /// <summary>
    /// <see cref="CanStealthKo(CharacterSnapshot, SeatPart)"/> from the knock-out member itself (what a replica holds of the seat part).
    /// </summary>
    public static bool CanStealthKo(CharacterSnapshot c, CharacterId koAttacker) =>
        !koAttacker.IsNone && c.Id.Slot != koAttacker.Slot && !c.IsPlayer && c.Body is { Dead: false } && c.CarriedBy.IsNone && !c.Animal;

    /// <summary>
    /// <see cref="CharacterSnapshot.Skills"/>: the six summary stats taken from <see cref="CharacterSnapshot.AllSkills"/> when present, else null.
    /// </summary>
    public static SkillSummary? Skills(CharacterSnapshot c) => c.AllSkills is { Count: >= StatsInfo.Count } all
        ? new SkillSummary(all[(int)StatsEnumerated.MeleeAttack], all[(int)StatsEnumerated.MeleeDefence], all[(int)StatsEnumerated.Dodge],
            all[(int)StatsEnumerated.Toughness], all[(int)StatsEnumerated.Strength], all[(int)StatsEnumerated.Athletics])
        : null;

    /// <summary>
    /// Sets the derived members of <paramref name="c"/> (<see cref="HostileToPlayer"/>, <see cref="CanStealthKo"/> and <see cref="Skills"/>), whose
    /// other members are already the public, faction and seat ones.
    /// </summary>
    public static void Apply(CharacterSnapshot c, FactionPart faction, SeatPart seat)
    {
        c.HostileToPlayer = HostileToPlayer(c, faction);
        c.CanStealthKo = CanStealthKo(c, seat);
        c.Skills = Skills(c);
    }
}
