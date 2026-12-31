using Meitou.Simulation.Items;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Player;

/// <summary>
/// The crime side of moving the held item (<see cref="HeldItems"/>) out of another owner's window: whether it is the player's own window, the
/// stolen mark it gets, the steal roll of the move and the loot it leaves.
/// </summary>
static class HeldItemTheft
{
    /// <summary>
    /// Whether the held item of <paramref name="seat"/> came out of one of its own windows (theirs or a character of its faction's), so leaving it is
    /// not a theft and it may be dropped; or of a character an inventory access filter makes the player's own for the one holding it; or made on the
    /// mouse (<see cref="ItemOwner.Nowhere"/>).
    /// </summary>
    internal static bool FromPlayerWindow(World world, PlayerSeat seat, HeldItem held) => held.From.Holder switch
    {
        ItemHolder.Character => world.Characters.TryResolveNext(held.From.Character, out int s) && world.Characters.Cold(s) is { } c
                && (seat.Faction.Includes(c) || c.Faction == seat.Faction.Index || FilteredOwn(world, held, s)),
        ItemHolder.Site => OwnerOf(world, seat, held.From.Site) == seat.Faction.Index,
        ItemHolder.Nowhere => true,
        _ => false,
    };

    /// <summary>
    /// Whether an inventory access filter makes slot <paramref name="owner"/>'s belongings the player's own for the held item's actor.
    /// </summary>
    static bool FilteredOwn(World world, HeldItem held, int owner) =>
        world.InventoryAccessFilters.Active && world.Characters.TryResolveNext(held.Actor, out int a)
        && Carrying.CarrySystem.OwnInventory(world, a, owner);

    /// <summary>
    /// The goods a site's window shows as their owner's: a container with contents, or a town building's machine
    /// (<see cref="Production.ProductionSystem.TownGoods"/>); null for any other site.
    /// </summary>
    static Crime.StealSource? Goods(World world, string site) =>
        GroundBags.Find(world, site) is { } box ? Crime.StealSource.Of(box)
        : world.SystemOf<Production.ProductionSystem>()?.TownGoods(site);

    /// <summary>
    /// The stolen mark a held item of <paramref name="seat"/> gets when it goes to <paramref name="taker"/>'s faction: from a take that marks
    /// (<see cref="Crime.CrimeSystem.MarksTheft"/>) the body (its faction, itself and its squad), from another faction's container its resident
    /// (<see cref="Crime.CrimeSystem.GoodsMark"/>), else unchanged; a drag marks only an unmarked item, a give (<paramref name="overwrite"/>) any
    /// (<c>Item::notifyTheftFrom</c> call sites). Handed to its owner's faction it loses the mark (the engine clears the owner when the item goes to
    /// its owner or a member of the owner's faction). Into the container or storage machine at <paramref name="site"/>: out of a player's window as
    /// <see cref="PutMark"/> with the site's owner (<see cref="OwnerOf"/>), out of another's (a character's, a container's or a town machine's) the
    /// take's mark of an unmarked item whatever the site's owner, a marked one unchanged (<c>FUN_140715560</c>, <b>Observed</b>: the mark needs
    /// the source window not the player's, the clearing the player's); into a storage that clears marks (<see cref="ClearsMarks"/>) none.
    /// </summary>
    internal static StolenMark MarkFor(World world, PlayerSeat seat, HeldItem held, CharacterCold? taker, bool overwrite, string? site = null)
    {
        var item = held.Item;
        if (taker is not null)
            return item.StolenFrom >= 0 && item.StolenFrom == taker.Faction ? StolenMark.None : TheftMark(world, held, taker.Faction, overwrite);
        if (site is null) return item.Mark;
        if (ClearsMarks(world, seat.Faction, site)) return StolenMark.None;

        return FromPlayerWindow(world, seat, held) ? PutMark(item, OwnerOf(world, seat, site)) : TheftMark(world, held, -1, overwrite);
    }

    /// <summary>
    /// The stolen mark a held item gets when dropped on the ground out of a non-player character's window: the body's when the take marks
    /// (<see cref="Crime.CrimeSystem.MarksTheft"/>) and the item is unmarked, else unchanged.
    /// </summary>
    internal static StolenMark MarkForDrop(World world, HeldItem held) => TheftMark(world, held, -1, overwrite: false);

    /// <summary>
    /// The faction owning the container or machine at <paramref name="site"/>: a container's or town machine's owner, else a machine's of a human
    /// faction, else (the own machine of <paramref name="seat"/>) the seat's faction.
    /// </summary>
    internal static int OwnerOf(World world, PlayerSeat seat, string site) => OwnerOf(world, seat.Faction, site);

    /// <summary>
    /// A site's owner, falling back to the acting faction for its own machine when no explicit owner is available.
    /// </summary>
    static int OwnerOf(World world, PlayerFaction faction, string site) =>
        Goods(world, site)?.Owner ?? PlayerMachineOwner(world, site) ?? faction.Index;

    /// <summary>
    /// The human faction that owns the machine at <paramref name="site"/>; null for a machine of no human faction and for any other site.
    /// </summary>
    static int? PlayerMachineOwner(World world, string site) =>
        world.SystemOf<Production.ProductionSystem>()?.MachineSite(world, site) is { Owner: var owner } && world.Players.Of(owner) is not null
            ? owner
            : null;

    /// <summary>
    /// <see cref="OwnerOf(World, PlayerSeat, string)"/> for seat 0, the first player's (a caller with no seat to hand).
    /// </summary>
    internal static int OwnerOf(World world, string site) => OwnerOf(world, world.Players.Seats[0], site);

    /// <summary>
    /// The mark a take out of another's window gives the held item (<see cref="MarkFor"/>): the body's from a character that marks
    /// (<see cref="Crime.CrimeSystem.MarksTheft"/>), the resident's (<see cref="Crime.CrimeSystem.GoodsMark"/>, when one lives there) from goods
    /// not of <paramref name="takerFaction"/> (-1: any goods), else the item's own; only an unmarked item but with <paramref name="overwrite"/>.
    /// </summary>
    static StolenMark TheftMark(World world, HeldItem held, int takerFaction, bool overwrite)
    {
        var item = held.Item;
        var table = world.Characters;
        if (!overwrite && item.Mark != StolenMark.None) return item.Mark;

        if (held.From.Holder == ItemHolder.Character && table.TryResolveNext(held.From.Character, out int v)
                && table.Cold(v) is { IsPlayer: false } victim
            && table.TryResolveNext(held.Actor, out int a) && Crime.CrimeSystem.MarksTheft(world, table.Cold(a)!,
                    victim)) return StolenMark.Of(victim, table.IdOf(v));
        if (held.From.Holder == ItemHolder.Site && Goods(world, held.From.Site) is { Owner: >= 0 } box && box.Owner != takerFaction
            && Crime.CrimeSystem.IsStealing(world, box) && Crime.CrimeSystem.GoodsMark(world, box) is var goods && goods != StolenMark.None)
            return goods;
        return item.Mark;
    }

    /// <summary>
    /// The stolen mark <paramref name="item"/> keeps when the player puts it into a container or storage machine of <paramref name="owner"/>'s
    /// (drag <c>FUN_140715560</c>, right click <c>FUN_140713d20</c>, <b>Observed</b>): none when that is the faction it was stolen from, which so
    /// gets it back; else its own (an unmarked item stays unmarked).
    /// </summary>
    internal static StolenMark PutMark(ItemInstance item, int owner) => item.StolenFrom >= 0 && item.StolenFrom == owner ? StolenMark.None : item.Mark;

    /// <summary>
    /// The stolen mark <paramref name="item"/> keeps when <paramref name="seat"/> puts it into the machine at <paramref name="site"/>: none in a
    /// storage that clears marks (<see cref="ClearsMarks"/>), else <see cref="PutMark"/> with the machine's owner.
    /// </summary>
    internal static StolenMark StoreMark(World world, PlayerSeat seat, string site, ItemInstance item) =>
        ClearsMarks(world, seat.Faction, site) ? StolenMark.None : PutMark(item, OwnerOf(world, seat, site));

    /// <summary>
    /// Whether an item a character of the human <paramref name="faction"/> adds to the storage at <paramref name="site"/> loses its stolen mark: a
    /// machine of any human faction, an ally's in clans too, that the original builds as a <c>ProductionBuilding</c>
    /// (<see cref="Data.Gameplay.Construction.MachineData.IsProductionBuilding"/>), so a resource storage such as a weapon or armour rack, not a
    /// general storage. The original clears the owner of an item added to such a building's inventory section (auto-add <c>FUN_14074c8b0</c>, a
    /// drag's drop <c>FUN_140715560</c>; <b>Verified</b> in the decompile: the holder's faction has <c>+0x250</c> set and its vfunc <c>0x2f8</c>
    /// cast is not null), whoever puts it there.
    /// </summary>
    internal static bool ClearsMarks(World world, PlayerFaction? faction, string site) =>
        faction is not null && world.Machines.Find(site) is { Data.IsProductionBuilding: true }
        && world.Players.IsHuman(OwnerOf(world, faction, site));

    /// <summary>
    /// The held item leaves another faction's container or character for another owner: the pending crime of the move (a container: against its
    /// owner character, Looting for a drag, <c>FUN_140715560</c>, Theft for a give, <c>FUN_140712490</c>; a character:
    /// <see cref="Crime.CrimeSystem.TakeCode"/>) and the steal roll
    /// (<see cref="Crime.CrimeSystem.Steal"/>, <see cref="Crime.CrimeSystem.Pickpocket"/>). True when the thief was caught and the item goes back.
    /// </summary>
    internal static bool Caught(World world, PlayerSeat seat, HeldItem held, Crime.CrimeSystem.TakeKind kind)
    {
        bool caught = Rolled(world, seat, held, kind);
        if (caught) ReportTake(world, seat, held, held.Item.Quantity, caught: true);
        return caught;
    }

    /// <summary>
    /// The crime and steal roll of <see cref="Caught"/>: true when the thief was caught.
    /// </summary>
    static bool Rolled(World world, PlayerSeat seat, HeldItem held, Crime.CrimeSystem.TakeKind kind)
    {
        var table = world.Characters;
        if (world.SystemOf<Crime.CrimeSystem>() is not { } crimes || !table.TryResolveNext(held.Actor, out int thief))
            return false;
        if (held.From.Holder == ItemHolder.Site)
            return Goods(world, held.From.Site) is { } box && box.Owner >= 0
                && box.Owner != seat.Faction.Index
                && crimes.Steal(world, thief, box, kind);
        return held.From.Holder == ItemHolder.Character && table.TryResolveNext(held.From.Character,
                out int owner) && !Carrying.CarrySystem.OwnInventory(world, thief, owner)
            && crimes.Pickpocket(world, thief, owner, held.Item, kind);
    }

    /// <summary>
    /// Tells the goods-taken observers of <paramref name="units"/> of the held item leaving an owned container, a machine (the player's own
    /// storage too, owned by the player's faction) or another character, once placed (or caught) (<see cref="Crime.GoodsTakenObservers"/>).
    /// </summary>
    internal static void ReportTake(World world, PlayerSeat seat, HeldItem held, int units, bool caught)
    {
        if (!world.GoodsTakenObservers.Active) return;

        var item = held.Item;
        if (held.From.Holder == ItemHolder.Site)
        {
            int keeper = Goods(world, held.From.Site) is { } box ? box.Owner
                : world.Machines.Find(held.From.Site) is not null ? OwnerOf(world, seat, held.From.Site) : -1;
            Crime.GoodsTakenObservers.Report(world, held.Actor, keeper, CharacterId.None, held.From.Site, item.Record, units, caught);
            return;
        }

        var table = world.Characters;
        if (held.From.Holder != ItemHolder.Character || !table.TryResolveNext(held.From.Character, out int v) || table.Cold(v) is not { } owner)
            return;

        Crime.GoodsTakenObservers.Report(world, held.Actor, owner.Faction, held.From.Character, "", item.Record, units, caught);
    }

    /// <summary>
    /// The held item of <paramref name="seat"/> went to another owner out of its open loot: the body may be butchered (a death item) and the looting
    /// seen, also for one that <paramref name="fell"/> to the ground when that loot is closed already. Gear an NPC wore is noted for the server's NPC
    /// redress (<see cref="Population.NpcRedress"/>).
    /// </summary>
    internal static void LeftLoot(World world, PlayerSeat seat, HeldItem held, bool death, bool fell = false)
    {
        var table = world.Characters;
        if (held.From.Holder == ItemHolder.Character && table.TryResolveNext(held.From.Character, out int v) && table.Cold(v) is { } victim
            && table.TryResolveNext(held.Actor, out int a) && table.Cold(a) is { } taker)
            Population.NpcRedress.Taken(world, taker, victim, held.Section);

        if (held.From.Holder != ItemHolder.Character || world.SystemOf<Carrying.CarrySystem>() is not { } carry) return;

        if (carry.OpenLoot(world, seat) is { } open && open.Body == held.From.Character) carry.TookHeld(world, seat, open.Looter, open.Body, death);
        else if (fell) carry.TookHeld(world, seat, held.Actor, held.From.Character, death);
    }
}
