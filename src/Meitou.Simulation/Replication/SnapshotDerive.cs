namespace Meitou.Simulation.Replication;

/// <summary>
/// The members a replica works out itself from the public, faction and seat data it receives (<see cref="SnapshotBucket.Derived"/>), and the
/// publish fills with the same rules: a replica that applies them to a rebuilt character holds what the server's own fill gives it.
/// </summary>
public static class SnapshotDerive
{
    /// <summary>
    /// <see cref="CharacterSnapshot.HostileToPlayer"/>: the character fights a human player's character, or its faction is hostile to the viewer's
    /// (<see cref="FactionPart.HostileTo"/>), the same as <see cref="CharacterFacts.HostileToPlayer"/> over the relation table.
    /// </summary>
    public static bool HostileToPlayer(CharacterSnapshot c, FactionPart faction) =>
        c.FightsPlayer || faction.HostileTo(c.Faction);

    /// <summary>
    /// <see cref="CharacterSnapshot.CanStealthKo"/>: the seat's selection has a knock-out member (<see cref="SeatPart.KoAttacker"/>) other than
    /// the character, which is an NPC alive, with a body, not carried and not an animal (<see cref="Carrying.CarrySystem.CanBeKnockedOut"/>).
    /// </summary>
    public static bool CanStealthKo(CharacterSnapshot c, SeatPart seat) =>
        !seat.KoAttacker.IsNone && c.Id.Slot != seat.KoAttacker.Slot && !c.IsPlayer && c.Body is { Dead: false } && c.CarriedBy.IsNone && !c.Animal;

    /// <summary>
    /// Sets the derived members of <paramref name="c"/> (<see cref="HostileToPlayer"/> and <see cref="CanStealthKo"/>), whose other members are
    /// already the public, faction and seat ones.
    /// </summary>
    public static void Apply(CharacterSnapshot c, FactionPart faction, SeatPart seat)
    {
        c.HostileToPlayer = HostileToPlayer(c, faction);
        c.CanStealthKo = CanStealthKo(c, seat);
    }
}
