namespace Meitou.Simulation.Publishing;

/// <summary>
/// The panels of the building a seat selects (<see cref="Player.PlayerSeat.InspectedBuilding"/>), made together
/// (<see cref="World.PanelsOf"/>). A server hands a seat's panels out again for a few ticks (<see cref="Holds"/>).
/// </summary>
sealed record InspectedPanels(string Building, int Faction, long Tick)
{
    /// <summary>
    /// The ticks a server keeps a seat's panels for: they walk the owner's buildings, and a full server has a hundred of them open.
    /// </summary>
    const int ServerKeepTicks = 5;

    /// <summary>
    /// <see cref="WorldSnapshot.InspectedBuilding"/>.
    /// </summary>
    public Locks.BuildingDetail? Detail { get; init; }

    /// <summary>
    /// <see cref="WorldSnapshot.InspectedRichness"/>.
    /// </summary>
    public Production.RichnessView? Richness { get; init; }

    /// <summary>
    /// <see cref="WorldSnapshot.InspectedProperty"/>.
    /// </summary>
    public Construction.PropertyListing? Property { get; init; }

    /// <summary>
    /// <see cref="WorldSnapshot.ClaimableProperty"/>.
    /// </summary>
    public Construction.PropertyListing? Claimable { get; init; }

    /// <summary>
    /// <see cref="WorldSnapshot.InspectedReclaim"/>.
    /// </summary>
    public Construction.HouseReclaimView? Reclaim { get; init; }

    /// <summary>
    /// <see cref="WorldSnapshot.InspectedGateOpens"/>.
    /// </summary>
    public bool GateOpens { get; init; }

    /// <summary>
    /// <see cref="WorldSnapshot.InspectedLease"/>.
    /// </summary>
    public Construction.HouseLeaseView? Lease { get; init; }

    /// <summary>
    /// <see cref="WorldSnapshot.InspectedInnRental"/>.
    /// </summary>
    public Construction.InnRentalView? InnRental { get; init; }

    /// <summary>
    /// <see cref="WorldSnapshot.InspectedSale"/>.
    /// </summary>
    public Construction.PropertyListing? Sale { get; init; }

    /// <summary>
    /// <see cref="WorldSnapshot.InspectedLevelPower"/>.
    /// </summary>
    public Production.LevelPowerView? LevelPower { get; init; }

    /// <summary>
    /// <see cref="WorldSnapshot.InspectedTownMachine"/>.
    /// </summary>
    public Production.MachineSnapshot? TownMachine { get; init; }

    /// <summary>
    /// <see cref="WorldSnapshot.InspectedOwnMachine"/>.
    /// </summary>
    public string? OwnMachine { get; init; }

    /// <summary>
    /// <see cref="WorldSnapshot.InspectedTurret"/>.
    /// </summary>
    public Combat.TurretPanelView? Turret { get; init; }

    /// <summary>
    /// Whether a server's publish still shows these panels to <paramref name="viewer"/>: the same building for the same faction, made a few ticks
    /// ago, and neither the tick published again nor a command of the seat since (what it did shows at once).
    /// </summary>
    public bool Holds(World world, Player.PlayerState viewer) =>
        world.Settings.Server is not null && !world.RepeatedPublish
        && Building == viewer.InspectedBuilding && Faction == viewer.Faction
        && world.Tick > viewer.Seat.CommandedTick + 1
        && world.Tick - Tick is >= 0 and < ServerKeepTicks;
}
