using Meitou.Data.Fcs;
using Meitou.Simulation.Items;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Trading;

/// <summary>
/// Learn in place (<see cref="World.LearnInPlace"/>): a right click reads the blueprint or map item <see cref="Item"/> where it lies, in
/// <see cref="From"/>'s window (a character's or the open loot's, the open trade's stock, an open container), for the faction of the seat that
/// sends it; <see cref="Reader"/> is the character whose window it is (the looter, the customer, the opener).
/// </summary>
public sealed record ReadBlueprint(CharacterId Reader, ItemOwner From, InventoryItemToken Item) : SimCommand;

/// <summary>
/// Multiplayer's Learn in place (docs/game/loot-recovery.md "Learn in place"; Meitou, the server's <c>--learn-in-place</c>): any faction reads a
/// shared blueprint or map item where it lies, leaving it for the next. A blueprint already in the reader's own inventory is used up
/// (<see cref="ReadCarried"/>). Neither item nor a bag holding one moves between holders (<see cref="Refuses"/>).
/// The host checks the reader's reach, the window's access and the theft rules; the read's own checks are the
/// blueprint read's (<see cref="Production.ProductionSystem.Learn(World, PlayerFaction, ItemInstance)"/>) or the map read's
/// (<see cref="MapItems.Read"/>), so a failed or repeated read costs nothing. Commands are applied one after another, so two factions reading at
/// once each learn it.
/// </summary>
static class BlueprintReading
{
    /// <summary>
    /// Whether <paramref name="item"/> may not move under Learn in place: a blueprint or a map item, or a bag holding one.
    /// </summary>
    internal static bool Pinned(World world, ItemInstance item) =>
        world.LearnInPlace && (Readable(item) || item.Contents?.All().Any(Readable) == true);

    /// <summary>
    /// Whether a move of <paramref name="item"/> is refused (<see cref="Pinned"/>), telling <paramref name="faction"/> why (null: nobody to tell).
    /// </summary>
    internal static bool Refuses(World world, ItemInstance item, PlayerFaction? faction)
    {
        if (!Pinned(world, item)) return false;

        if (faction is not null) world.Post(faction, RefusalOf(item));
        return true;
    }

    /// <summary>
    /// <see cref="Refuses(World, ItemInstance, PlayerFaction)"/>, telling the seat that gave <paramref name="command"/>.
    /// </summary>
    internal static bool Refuses(World world, ItemInstance item, SimCommand command) =>
        Refuses(world, item, world.Players.SeatOf(command)?.Faction);

    /// <summary>
    /// A read from a character's window, an open container or a machine's storage (the trade's stock is <see cref="TradeSystem"/>'s, which charges
    /// its price).
    /// </summary>
    internal static void Read(World world, PlayerSeat seat, ReadBlueprint read)
    {
        if (!world.LearnInPlace) return;

        if (read.From.Holder == ItemHolder.Character) ReadCharacter(world, seat, read);
        else if (read.From.Holder == ItemHolder.Site && FromSite(world, seat, read) is { } item)
            Learn(world, seat.Faction, item);
    }

    /// <summary>
    /// A right click in the player's own inventory or backpack uses one blueprint even with Shift. Learn in place blocks moving a carried copy,
    /// so the same click clears an already learned one there without reporting another unlock to mods.
    /// </summary>
    internal static void ReadCarried(World world, PlayerFaction faction, CharacterId reader, Inventory root, ItemInstance item)
    {
        bool clearKnown = world.LearnInPlace && faction.Research.IsDone(item.CompanyId);
        bool learned = Learn(world, faction, item);
        if (!learned && !clearKnown) return;
        if (!root.RemoveOne(item)) return;

        world.LootRecovery.NoteUsedUp(item);
        if (learned) ItemUseObservers.Report(world, ItemUseKind.Blueprint, item.Record, reader, null, 1, true);
    }

    /// <summary>
    /// Whether <paramref name="faction"/> learned from <paramref name="item"/> (a blueprint, or a map item that revealed a town), which stays where it
    /// is.
    /// </summary>
    internal static bool Learn(World world, PlayerFaction faction, ItemInstance item)
    {
        if (IsMap(item)) return world.SystemOf<PlayerSystem>()?.Data is { } data && MapItems.Read(world, data, faction, item);

        return IsBlueprint(item) && world.SystemOf<Production.ProductionSystem>()?.Learn(world, faction, item) == true;
    }

    /// <summary>
    /// Only the reader's own blueprint can be used up. A looter always leaves the copy on the body.
    /// </summary>
    static void ReadCharacter(World world, PlayerSeat seat, ReadBlueprint read)
    {
        var owner = read.From.Character;
        if (HeldItems.CharacterWindow(world, seat, owner, read.Reader, out var cold) is not { } root) return;

        bool own = owner == read.Reader && cold is { IsPlayer: true } && seat.MayOrder(world.Characters, owner);
        if (HeldItems.Find(root.All(), read.Item, checkMarks: own) is not { } item) return;
        if (own && IsBlueprint(item))
        {
            if (item.LockedOn || !QuickMoves.Clickable(root, item, read.Item, out _)) return;

            ReadCarried(world, seat.Faction, owner, root, item);
            return;
        }

        Learn(world, seat.Faction, item);
    }

    /// <summary>
    /// The item of a site's window: an open container's (<see cref="FromContainer"/>), else a machine's storage.
    /// </summary>
    static ItemInstance? FromSite(World world, PlayerSeat seat, ReadBlueprint read)
    {
        string site = read.From.Site;
        if (ContainerAccess.ContainerFor(world, site, read.Reader, out var reader) is not { } container) return FromMachine(world, read);
        if (reader is null || seat.OpenContainer != site) return null;

        return FromContainer(world, seat.Faction, container, reader, read);
    }

    /// <summary>
    /// The item of the seat's open container, with the reader in reach of it. Another faction's container is read as a take is made: when that is
    /// stealing, the steal roll is made (<see cref="Production.ProductionSystem.Caught"/>), and caught, nothing is learned. A map
    /// <paramref name="faction"/> read already is refused before the roll.
    /// </summary>
    static ItemInstance? FromContainer(World world, PlayerFaction faction, Locks.Fixture container, CharacterCold reader, ReadBlueprint read)
    {
        if (container.Contents is not { } grid) return null;

        var item = HeldItems.Find(grid.Items, read.Item, section: false);
        if (item is null) return null;
        if (IsMap(item!) && MapItems.ReadAgain(world.LearnInPlace, faction.MapsRead, item!.Record)) return null;

        bool theft = container.Owner >= 0 && container.Owner != reader.Faction && Crime.CrimeSystem.IsStealing(world, container);
        return theft && Production.ProductionSystem.Caught(world, container, read.Reader, room: true) ? null : item;
    }

    /// <summary>
    /// The item of the storage of a machine of the reader's side in its reach; a town's machine (another faction's goods) is not read.
    /// </summary>
    static ItemInstance? FromMachine(World world, ReadBlueprint read)
    {
        string site = read.From.Site;
        if (world.SystemOf<Production.ProductionSystem>() is not { } production || production.TownGoods(site) is not null) return null;

        var machine = production.Reach(world, read.Reader, site, fromSite: true, out _);
        if (machine is not { Storage: { } storage, Closed: false }) return null;

        return HeldItems.Find(storage.Items, read.Item, section: false);
    }

    /// <summary>
    /// Why a move of <paramref name="item"/> is refused: the map items' text for a map or a bag holding only maps, else the blueprints'.
    /// </summary>
    static string RefusalOf(ItemInstance item) =>
        IsMap(item) || item.Contents?.All().Any(IsBlueprint) == false
            ? Loc.Tr("Maps stay where they lie. Right-click one to read it.")
            : Loc.Tr("Blueprints stay where they lie. Right-click one to learn it.");

    /// <summary>
    /// Whether <paramref name="item"/> is read in place: a blueprint or a map item.
    /// </summary>
    static bool Readable(ItemInstance item) => IsBlueprint(item) || IsMap(item);

    /// <summary>
    /// Whether <paramref name="item"/> is a blueprint.
    /// </summary>
    static bool IsBlueprint(ItemInstance item) => item.Type == FcsRecordType.Blueprint;

    /// <summary>
    /// Whether <paramref name="item"/> is a map item.
    /// </summary>
    static bool IsMap(ItemInstance item) => item.Type == FcsRecordType.MapItem;
}
