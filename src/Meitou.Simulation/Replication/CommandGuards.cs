using System.Numerics;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Editing;
using Meitou.Simulation.Items;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Player;
using Meitou.Simulation.Production;

namespace Meitou.Simulation.Replication;

/// <summary>
/// What <see cref="CommandGate"/> checks of a seat's command beyond its type, for the commands whose handlers act on whatever they are named: the
/// characters and sites must be the seat's, the engine's own fields are reset, positions must be numbers, and the lists are bounded. A guard returns
/// the command as it may go on (possibly changed) or null to refuse it. Handlers are not changed; the commands the table lets through whose handler
/// scopes by the seat itself have no guard.
/// </summary>
internal static class CommandGuards
{
    #region Guards

    /// <summary>
    /// The most buildings one <see cref="PlaceBuildings"/> places.
    /// </summary>
    public const int MaxPlans = 64;

    /// <summary>
    /// The most sites one <see cref="ShowContainers"/> shows.
    /// </summary>
    public const int MaxContainers = 16;

    /// <summary>
    /// The longest clan name or player id a clan command carries.
    /// </summary>
    const int MaxName = 64;

    /// <summary>
    /// The longest building key a property command names.
    /// </summary>
    const int MaxKey = 256;

    /// <summary>
    /// The most characters a clan command names (a squad's size at most).
    /// </summary>
    const int MaxMovers = 64;

    /// <summary>
    /// The largest coordinate a position or a point may have (the world is 294912 wide).
    /// </summary>
    const float Limit = 1_000_000f;

    /// <summary>
    /// <paramref name="command"/> as <paramref name="seat"/> may give it, or null when it may not.
    /// </summary>
    public static SimCommand? Guard(World world, PlayerSeat seat, SimCommand command) => command switch
    {
        MoveOrder c => Sound(c.Target) && c.Points?.Values.All(Sound) != false && c.Facings?.Values.All(float.IsFinite) != false ? c : null,
        AttackOrder c => OwnList(world, seat, c.Attackers) is { } own
            ? c with { Attackers = own, Resumes = false, Source = null, Row = null, Job = -1, Cause = null } : null,
        StopCommand c => OwnList(world, seat, c.Characters) is { } own ? c with { Characters = own } : null,
        UnstuckCommand c => OwnList(world, seat, c.Characters) is { } own ? c with { Characters = own } : null,
        StandUpCommand c => OwnList(world, seat, c.Characters) is { } own ? c with { Characters = own } : null,
        InPlayEditorOpened c => OwnList(world, seat, c.Characters) is { } own ? c with { Characters = own } : null,
        ShowInventoryCommand c => OwnList(world, seat, c.Targets) is { } own ? c with { Targets = own } : null,
        ProspectOrder c => Own(world, seat, c.Character) ? c : null,
        Factions.DismissCommand c => Own(world, seat, c.Character) ? c : null,
        TakeOffShacklesOrder c => Own(world, seat, c.Wearer) ? c : null,
        ReadMapItem c => Own(world, seat, c.Character) ? c : null,
        ArrangeInventory c => Own(world, seat, c.Character) ? c : null,
        SetItemDye c => Own(world, seat, c.Character) && c.Section is { Length: <= MaxKey } && c.Record is { Length: <= MaxKey } ? c : null,
        SetSlotHidden c => Own(world, seat, c.Character) && c.Section is { Length: <= MaxKey } ? c : null,
        SetHeadgearHair c => Own(world, seat, c.Character) && Enum.IsDefined(c.Mode) ? c : null,
        RotateHeld or RotateItem when !world.RotateItems => null,
        RotateItem c => Own(world, seat, c.Character) ? c : null,
        QuickMoveItem c => Own(world, seat, c.Character) && OwnOrNone(world, seat, c.Into) ? c : null,
        PutInMachine c => Own(world, seat, c.Character) ? c : null,
        TakeFromMachine c => Own(world, seat, c.Character) ? c : null,
        LiftItem c => Own(world, seat, c.Actor) ? c : null,
        Trading.ReadBlueprint c => Own(world, seat, c.Reader) ? c : null,
        MoveJob c => Own(world, seat, c.Character) ? c : null,
        RemoveJob c => Own(world, seat, c.Character) ? c : null,
        SetJobHaulReach c => Own(world, seat, c.Character) ? c : null,
        EditCharacter c => Own(world, seat, c.Character) ? c with { AnyCharacter = false } : null,
        FinishCreation c => !seat.Starter.IsNone && (seat.OwnsFactionCreation && seat.Faction.InCreation || seat.CreationMembers is { Length: > 0 }) ? c : null,
        RestartClanCommand c => (c.StartId?.Length ?? 0) <= MaxKey && c.Faction == seat.Faction.Index ? c : null,
        Factions.ClanFoundCommand c => c.Name.Length <= MaxName && OwnBounded(world, seat, c.Characters) is { } own ? c with { Characters = own } : null,
        Factions.ClanLeaveCommand c => (c.Name?.Length ?? 0) <= MaxName && OwnBounded(world, seat, c.Characters) is { } own
            ? c with { Characters = own }
            : null,
        Factions.ClanAcceptCommand c => OwnBounded(world, seat, c.Characters) is { } own ? c with { Characters = own } : null,
        Factions.ClanInviteCommand c => (c.InviteePlayer?.Length ?? 0) <= MaxName ? c : null,
        Progression.ArenaOrder c => c.Action is { Length: > 0 and <= 16 } ? c : null,
        Progression.ArenaAdmin c => c.Action is { Length: > 0 and <= 128 } ? c : null,
        Progression.ProjectOrder c => c.Item is { Length: <= 128 } ? c : null,
        Trading.ExchangeCommand c => c.Site is { Length: <= MaxKey } ? c : null,
        Construction.DismantleStashCommand c => c.Record is { Length: <= MaxKey } && OwnOrNone(world, seat, c.Target) ? c : null,
        PropertyOfferCommand c => c.Property.Building.Length <= MaxKey ? c : null,
        PropertyAcceptCommand c => c.Property.Building.Length <= MaxKey ? c : null,
        PropertyClaimCommand c => c.Property.Building.Length <= MaxKey ? c : null,
        ListHouseForSaleCommand c => c.Building.Length <= MaxKey ? c : null,
        ReturnHouseCommand c => c.Building.Length is > 0 and <= MaxKey && c.Expected is { Price: >= 0, Recipient: >= 0, Town: >= 0 } ? c : null,
        BuyListedHouseCommand c => c.Building.Length <= MaxKey ? c : null,
        HouseReclaimCommand c => c.Building.Length <= MaxKey && c.Cost >= 0 ? c : null,
        HouseReclaimCancelCommand c => c.Building.Length <= MaxKey ? c : null,
        ListHouseForRentCommand c => c.Building.Length <= MaxKey && c.Rent <= HouseMarket.MaxPrice ? c : null,
        RentListedHouseCommand c => c.Building.Length <= MaxKey && c.ExpectedRent is > 0 and <= HouseMarket.MaxPrice ? c : null,
        EndLeaseCommand c => c.Building.Length <= MaxKey ? c : null,
        SetInnRentCommand c => c.Site.Length <= MaxKey && c.Rent <= HouseMarket.MaxPrice ? c : null,
        LinkInnChestCommand c => c.Chest.Length <= MaxKey && (c.Bed?.Length ?? 0) <= MaxKey ? c : null,
        RentInnUnitCommand c => c.Site.Length <= MaxKey && c.ExpectedRent is > 0 and <= HouseMarket.MaxPrice ? c : null,
        EndInnLeaseCommand c => c.Site.Length <= MaxKey ? c : null,
        SparCommand c => c.MaySend(Own(world, seat, c.From), Own(world, seat, c.Target)) ? c : null,
        OfferPickUpCommand c => OwnList(world, seat, c.Carriers) is { } own ? c with { Carriers = own } : null,
        AcceptPickUpOfferCommand c => Own(world, seat, c.Target) ? c : null,
        DeclinePickUpOfferCommand c => Own(world, seat, c.Target) || Own(world, seat, c.Carrier) ? c : null,
        _ => GuardSites(world, seat, command)
    };

    /// <summary>
    /// The guards of the commands that name a site or a machine, and of those that place or point at something in the world.
    /// </summary>
    static SimCommand? GuardSites(World world, PlayerSeat seat, SimCommand command) => command switch
    {
        CancelSite c => OwnSite(world, seat, c.Site) ? c : null,
        PauseSite c => OwnSite(world, seat, c.Site) ? c : null,
        RenameSite c => c.Site.Length <= MaxKey && (c.Name is null || c.Name.Length <= RenameSite.MaxLength * 4) ? c : null,
        Trading.SetShopSign c => OwnSite(world, seat, c.Counter) && (c.Sign is null || c.Sign.Length <= MaxKey) ? c : null,
        QueueCraft c => CraftSite(world, seat, c.Site) ? c : null,
        EditCraftBill c => CraftSite(world, seat, c.Site) ? c : null,
        AdjustCraftBill c => c.HasValidDelta && CraftSite(world, seat, c.Site) ? c : null,
        CancelCraft c => CraftSite(world, seat, c.Site) ? c : null,
        MoveCraft c => CraftSite(world, seat, c.Site) && c.Expected is not null ? c : null,
        RepeatCrafts c => CraftSite(world, seat, c.Site) ? c : null,
        SetMachinePower c => OwnSite(world, seat, c.Site) ? c : null,
        SetStorageShopStock c => OwnSite(world, seat, c.Site) ? c : null,
        ArrangeMachine c => UsableSite(world, seat, c.Site) || c.Site == seat.OpenContainer ? c : null,
        PlaceBuildings c => c.Plans.Count <= MaxPlans && c.Plans.All(SoundPlan) ? c : null,
        MoveBuilding c => Sound(c.Position) && Sound(c.Rotation) ? c : null,
        DebugMoveBuilding c => Sound(c.Position) && Sound(c.Rotation) ? c : null,
        Factions.NewSquadCommand c => Sound(c.At) ? c : null,
        FocusCommand c => Sound(c.Position) ? c : null,
        ShowContainers c => c.Sites.Count <= MaxContainers ? c : null,
        _ => command
    };

    #endregion

    #region Tests

    /// <summary>
    /// Whether the character <paramref name="id"/> is one of the seat's faction's.
    /// </summary>
    static bool Own(World world, PlayerSeat seat, CharacterId id) => seat.MayOrder(world.Characters, id);

    /// <summary>
    /// Whether <paramref name="id"/> is none or one of the seat's faction's.
    /// </summary>
    static bool OwnOrNone(World world, PlayerSeat seat, CharacterId id) => id.IsNone || Own(world, seat, id);

    /// <summary>
    /// The characters of <paramref name="ids"/> that are the seat's; null when it names some and none is (an empty list means the seat's selection,
    /// which is the seat's own already).
    /// </summary>
    static IReadOnlyList<CharacterId>? OwnList(World world, PlayerSeat seat, IReadOnlyList<CharacterId> ids)
    {
        if (ids.Count == 0) return ids;

        var own = ids.Where(id => Own(world, seat, id)).ToArray();
        return own.Length == 0 ? null : own.Length == ids.Count ? ids : own;
    }

    /// <summary>
    /// Clan moves respect the character's original member even when the squad has been delegated since joining.
    /// </summary>
    static IReadOnlyList<CharacterId>? OwnBounded(World world, PlayerSeat seat, IReadOnlyList<CharacterId> ids)
    {
        if (ids.Count > MaxMovers) return null;
        if (ids.Count == 0) return ids;

        var own = ids.Where(id => Factions.Clans.CanTake(world.Characters, seat, id)).ToArray();
        return own.Length == 0 ? null : own;
    }

    /// <summary>
    /// Whether <paramref name="site"/> is a building site of the seat's faction.
    /// </summary>
    static bool OwnSite(World world, PlayerSeat seat, string site) => world.Buildings.Find(site) is { } found && found.Owner == seat.Faction.Index;

    /// <summary>
    /// Whether <paramref name="site"/> is a building site usable by <paramref name="seat"/>'s faction under ownership, inn rental, or
    /// <see cref="BuildSite.UseAccess"/>. An active inn rental restricts access to its tenant alone.
    /// </summary>
    static bool UsableSite(World world, PlayerSeat seat, string site) =>
        world.Players.InnRentals.TenantOfSite(site) is >= 0 and var tenant
            ? seat.Faction.Index == tenant
            : OwnSite(world, seat, site) || world.Buildings.Find(site) is { } found && world.Players.MayUseSite(seat.Faction.Index, found);

    /// <summary>
    /// Whether <paramref name="site"/> is a bench <paramref name="seat"/>'s faction may order crafts at, the ones its Craft tab lists
    /// (<see cref="Production.ProductionSystem.MayCraftAt(World, PlayerFaction, string)"/>).
    /// </summary>
    static bool CraftSite(World world, PlayerSeat seat, string site) =>
        world.SystemOf<Production.ProductionSystem>()?.MayCraftAt(world, seat.Faction, site) ?? UsableSite(world, seat, site);

    /// <summary>
    /// Whether a planned building has a numeric position, rotation and size.
    /// </summary>
    static bool SoundPlan(PlannedBuilding plan) => Sound(plan.Position) && Sound(plan.Rotation) && Sound(plan.BoundsSize);

    /// <summary>
    /// Whether the point is made of numbers within <see cref="Limit"/>.
    /// </summary>
    static bool Sound(Vector3 point) => float.IsFinite(point.X + point.Y + point.Z) && Within(point.X) && Within(point.Y) && Within(point.Z);

    /// <summary>
    /// Whether the coordinate is no further out than <see cref="Limit"/>.
    /// </summary>
    static bool Within(float coordinate) => MathF.Abs(coordinate) <= Limit;

    /// <summary>
    /// Whether the rotation is made of numbers.
    /// </summary>
    static bool Sound(Quaternion rotation) => float.IsFinite(rotation.X + rotation.Y + rotation.Z + rotation.W);

    #endregion
}
