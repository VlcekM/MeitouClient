namespace Meitou.Simulation.Replication;

/// <summary>
/// A seat's immutable contribution to a publish, stored inline on the part. Each name and type matches the corresponding
/// <see cref="SnapshotBucket.Seat"/> property. Only the public snapshot accessor needs to supply the other buckets' defaults.
/// </summary>
internal readonly record struct SeatFields(long Tick,
    Trading.TradeView? Trade, Dialogue.ConversationView? Conversation, Dialogue.CharacterTradeView? CharacterTrade,
    Construction.OutpostQuote? OutpostQuote,
    Dialogue.DialogueRequest? DialogueRequest, int ActiveSquad, CharacterId OpenLoot, CharacterId LootOpener, CharacterId ContainerOpener,
    string? OpenContainer, int ContainerOpenings, Items.HeldItemView? Held, long HeldSerial, long InventoriesClosed,
    Locks.BuildingDetail? InspectedBuilding, Production.RichnessView? InspectedRichness, Construction.PropertyListing? InspectedProperty,
    Construction.PropertyListing? ClaimableProperty, Construction.HouseReclaimView? InspectedReclaim, bool InspectedGateOpens,
    Construction.HouseLeaseView? InspectedLease, Construction.InnRentalView? InspectedInnRental, Construction.PropertyListing? InspectedSale,
    Production.LevelPowerView? InspectedLevelPower, Production.MachineSnapshot? InspectedTownMachine, string? InspectedOwnMachine,
    Combat.TurretPanelView? InspectedTurret, IReadOnlyList<Production.MachineSnapshot> Machines,
    IReadOnlyList<Items.ContainerView> ContainerSections, Player.SeatView Viewer, Production.ProspectReport? Prospected,
    Dialogue.ArrivalResultView? ArrivalResult, Publishing.PointedVerbFacts? PointedVerbs, IReadOnlyList<Player.MapPin> MapPins);
