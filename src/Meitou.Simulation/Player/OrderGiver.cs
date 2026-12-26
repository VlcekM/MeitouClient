using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;

namespace Meitou.Simulation.Player;

/// <summary>
/// Meitou's stand-in for the original's order giver <c>FUN_1407f9e20</c> (and the nearest-character giver <c>FUN_1407fae70</c>) over the interface's
/// order commands (docs/game/ai-tasks.md "Order givers", <b>Verified</b>): the characters each right-click order goes to, a carried character's
/// carrier in its place (<see cref="ToCarriers"/>), and the giver's skip of a player's character that is getting up (Character <c>+0x278</c>, set by
/// Task_GetUp's start <c>FUN_14033ca10</c> and cleared at its end; Meitou <see cref="CharacterFacts.GettingUp"/>), which gets neither the order nor
/// <c>playerWantsMeToGetUp</c>. The job giver <c>FUN_1407f5a90</c> has no such skip, and its orders are not listed here.
/// </summary>
public static class OrderGiver
{
    #region Recipients

    /// <summary>
    /// The characters a right-click order goes to (an empty list: the selection), null for any other command.
    /// </summary>
    public static IReadOnlyList<CharacterId>? Ordered(SimCommand command) => command switch
    {
        MoveOrder o => o.Characters,
        FollowOrder o => o.Characters,
        AttackOrder o => o.Attackers,
        ShootAtOrder o => o.Gunners,
        Carrying.PickUpOrder o => o.Carriers,
        Carrying.PutDownOrder o => o.Carriers,
        Carrying.LootOrder o => o.Looters,
        Carrying.OpenLootOrder o => o.Looters,
        Carrying.StealthKoOrder o => o.Attackers,
        FirstAid.TreatOrder o => o.Medics,
        FirstAid.SplintOrder o => o.Medics,
        Locks.PickLockOrder o => o.Characters,
        Locks.UseBedOrder o => o.Characters,
        Production.OperateOrder o => o.Characters,
        Construction.BuildOrder o => o.Characters,
        // Every other right-click verb that names characters goes through the same dispatcher (FUN_1407f9e20 :96 sets the flag before any
        // order-specific code); only the job giver's orders (45, 0x111, 0xdf) skip it.
        Dialogue.TalkOrder o => [o.Talker],
        Trading.OpenTrade o => [o.Customer],
        Production.UseTurretOrder o => o.Characters,
        FirstAid.RestOrder o => o.Characters,
        Items.OpenContainerOrder o => o.Characters,
        Items.PickUpItemOrder o => o.Characters,
        Locks.DoorOrder o => o.Characters,
        Locks.DoorLockOrder o => o.Characters,
        Locks.ForceLockOrder o => o.Characters,
        Locks.PutShacklesOrder o => o.Characters,
        Locks.ShackleOrder o => o.Characters,
        Locks.SetFreeOrder o => o.Characters,
        Locks.GetInCageOrder o => o.Characters,
        Locks.GetOutOrder o => o.Characters,
        Locks.CageClickOrder { Alt: true } o => o.Characters,
        Locks.PutInBedOrder o => o.Carriers,
        Crime.PutInCageOrder o => o.Carriers,
        Construction.DismantleOrder o => o.Characters,
        Production.ProspectOrder o => [o.Character],
        Production.DisposeCorpseOrder o => o.Characters,
        ICharacterOrder o => o.Characters,
        _ => null,
    };

    /// <summary>
    /// The order with only <paramref name="keep"/> as its characters; null for an order that names one character, which the skip drops.
    /// </summary>
    public static SimCommand? With(SimCommand command, IReadOnlyList<CharacterId> keep) => command switch
    {
        MoveOrder o => o with { Characters = keep },
        FollowOrder o => o with { Characters = keep },
        AttackOrder o => o with { Attackers = keep },
        ShootAtOrder o => o with { Gunners = keep },
        Carrying.PickUpOrder o => o with { Carriers = keep },
        Carrying.PutDownOrder o => o with { Carriers = keep },
        Carrying.LootOrder o => o with { Looters = keep },
        Carrying.OpenLootOrder o => o with { Looters = keep },
        Carrying.StealthKoOrder o => o with { Attackers = keep },
        FirstAid.TreatOrder o => o with { Medics = keep },
        FirstAid.SplintOrder o => o with { Medics = keep },
        Locks.PickLockOrder o => o with { Characters = keep },
        Locks.UseBedOrder o => o with { Characters = keep },
        Production.OperateOrder o => o with { Characters = keep },
        Construction.BuildOrder o => o with { Characters = keep },
        FirstAid.RestOrder o => o with { Characters = keep },
        Items.OpenContainerOrder o => o with { Characters = keep },
        Items.PickUpItemOrder o => o with { Characters = keep },
        Locks.DoorOrder o => o with { Characters = keep },
        Locks.DoorLockOrder o => o with { Characters = keep },
        Locks.ForceLockOrder o => o with { Characters = keep },
        Locks.PutShacklesOrder o => o with { Characters = keep },
        Locks.ShackleOrder o => o with { Characters = keep },
        Locks.SetFreeOrder o => o with { Characters = keep },
        Locks.GetInCageOrder o => o with { Characters = keep },
        Locks.GetOutOrder o => o with { Characters = keep },
        Locks.CageClickOrder o => o with { Characters = keep },
        Locks.PutInBedOrder o => o with { Carriers = keep },
        Crime.PutInCageOrder o => o with { Carriers = keep },
        Construction.DismantleOrder o => o with { Characters = keep },
        Production.UseTurretOrder o => o with { Characters = keep },
        Production.DisposeCorpseOrder o => o with { Characters = keep },
        ICharacterOrder o => o.WithCharacters(keep),
        _ => null,
    };

    #endregion

    #region Carriers

    /// <summary>
    /// <paramref name="who"/> with each of the player's carried characters replaced by its carrier when <paramref name="mayOrder"/> lets the order's
    /// seat order that one, each once and in place of the first it stands for; <paramref name="who"/> itself when none is. Both of the original's
    /// givers (<c>FUN_1407f9e20</c>, <c>FUN_1407fae70</c>) swap a selected character whose carried byte <c>+0x3d4</c> is set for the carrier its
    /// handle <c>+0x380</c> names when that one passes the giver's faction test (<c>+0x250</c>), so an order given to a carried body is its
    /// carrier's: a move walks the carrier there with it. The original gives a carrier selected beside its body the order twice; Meitou once (engine
    /// choice). <see cref="PlayerRoster.Ordered"/> applies it to the giver's orders (<see cref="Ordered(SimCommand)"/>); the interface's picks mirror
    /// it on the snapshot (<c>PlayerInterface.OrderTakers</c>).
    /// </summary>
    internal static IReadOnlyList<CharacterId> ToCarriers(CharacterTable table, IReadOnlyList<CharacterId> who, Func<CharacterId, bool> mayOrder)
    {
        List<CharacterId>? swapped = null;
        for (int k = 0; k < who.Count; k++)
        {
            var taker = CarrierOf(table, who[k], mayOrder);
            if (taker != who[k] && swapped is null) swapped = [.. who.Take(k)];
            if (swapped is not null && !swapped.Contains(taker)) swapped.Add(taker);
        }

        return swapped ?? who;
    }

    /// <summary>
    /// The carrier of the player's character in <paramref name="id"/> when it is carried by one <paramref name="mayOrder"/> allows, else
    /// <paramref name="id"/>.
    /// </summary>
    internal static CharacterId CarrierOf(CharacterTable table, CharacterId id, Func<CharacterId, bool> mayOrder)
    {
        if (!table.TryResolveNext(id, out int slot) || table.Cold(slot) is not { IsPlayer: true, CarriedBy: { IsNone: false } carrier }) return id;

        return table.TryResolveNext(carrier, out int c) && table.Cold(c) is { IsPlayer: true } && mayOrder(carrier) ? carrier : id;
    }

    #endregion

    #region Getting-up skip

    /// <summary>
    /// The host's commands of this tick with the giver's skip applied: each right-click order leaves out the player's characters getting up (and, given
    /// with Shift, those whose queue is full, <see cref="TakesNone"/>), and one
    /// left with nobody is dropped. An order naming nobody (the selection) is resolved against the selection only while no selection or squad command
    /// came before it in the batch, which would change the selection its handler reads; after one it is passed on as it is.
    /// </summary>
    public static IReadOnlyList<SimCommand> SkipGettingUp(World world, IReadOnlyList<SimCommand> commands)
    {
        List<SimCommand>? kept = null;
        bool selectionChanged = false;
        for (int k = 0; k < commands.Count; k++)
        {
            var command = commands[k];
            if (command is SelectCommand or SquadCommand) selectionChanged = true;
            var given = Skipped(world, command, selectionChanged, out bool changed);
            if (changed && kept is null) kept = [.. commands.Take(k)];
            if (given is not null) kept?.Add(given);
        }

        return kept ?? commands;
    }

    /// <summary>
    /// One command after the skip (<paramref name="changed"/> when it differs): itself, the order without its characters getting up, or null when the
    /// order is left with nobody.
    /// </summary>
    static SimCommand? Skipped(World world, SimCommand command, bool selectionChanged, out bool changed)
    {
        changed = false;
        if (Ordered(command) is not { } named || named.Count == 0 && selectionChanged) return command;

        var who = world.Ordered(command, named);
        bool queued = command is OrderCommand { Queued: true };
        if (!who.Any(id => TakesNone(world, id, queued))) return command;

        changed = true;
        var keep = who.Where(id => !TakesNone(world, id, queued)).ToArray();
        return keep.Length == 0 ? null : With(command, keep);
    }

    /// <summary>
    /// Whether the giver passes the character over: getting up, or its queue is full for a <paramref name="queued"/> order
    /// (<see cref="PlayerOrders.Full"/>; engine choice), so a refused order leaves its bed, its follow order and its speed group alone.
    /// </summary>
    static bool TakesNone(World world, CharacterId id, bool queued) =>
        GettingUp(world, id)
        || queued && world.Characters.TryResolveNext(id, out int slot) && world.Characters.Cold(slot) is { IsPlayer: true } cold && PlayerOrders.Full(world, cold);

    /// <summary>
    /// Whether the character is one of the player's and getting up (the giver's <c>+0x278</c> test, after its faction test <c>+0x250</c>).
    /// </summary>
    static bool GettingUp(World world, CharacterId id)
    {
        var table = world.Characters;
        return table.TryResolveNext(id, out int slot) && table.Cold(slot) is { IsPlayer: true } cold && CharacterFacts.GettingUp(cold, world.Tick);
    }

    #endregion

    #region Speed groups

    /// <summary>
    /// <c>PlayerInterface::assignSpeedGroup</c> (<c>FUN_1407f97c0</c>), run at the start of every right-click order (<c>FUN_1407f9e20</c>;
    /// docs/game/pathfinding.md "Speed groups"): resolves <paramref name="ordered"/> (or the selection of <paramref name="command"/>'s seat when
    /// empty) to the player's characters and regroups them.
    /// </summary>
    internal static void AssignSpeedGroup(World world, SimCommand command, IReadOnlyList<CharacterId> ordered)
    {
        // A per-character combat reaction or Attack Move continuation is not a new selection.
        if (world.KeepGroupSpeedInCombat && command is AttackOrder attack
            && (attack.FromAttackMove || attack.Defensive || attack.Source is Ai.TaskSource.Goal or Ai.TaskSource.Reaction)) return;

        if (world.Players.SeatOf(command) is not { } seat) return;

        var table = world.Characters;
        var slots = new List<int>();
        foreach (var id in world.Ordered(command, ordered))
            if (table.TryResolveNext(id, out int s) && table.Cold(s) is { IsPlayer: true }) slots.Add(s);

        AssignSpeedGroup(world, seat, slots);
    }

    /// <summary>
    /// <c>PlayerInterface::assignSpeedGroup</c> of <paramref name="seat"/> for the player's characters in <paramref name="slots"/>: when one is in
    /// Group speed or already in a group, they keep their group if they already share one and hold all its members, else they leave their groups
    /// for one new group (or none when fewer than two are ordered and none had a group), so a character ordered alone goes at its own pace, not its
    /// old group's slowest.
    /// </summary>
    internal static void AssignSpeedGroup(World world, PlayerSeat seat, List<int> slots)
    {
        var table = world.Characters;
        int players = 0;
        int shared = int.MinValue;
        bool grouping = false;
        bool anyGroup = false;

        foreach (int s in slots)
        {
            if (table.Cold(s) is not { IsPlayer: true } c) continue;

            players++;
            grouping |= c.RunSpeed == SpeedMode.Group || c.SpeedGroup >= 0;
            anyGroup |= c.SpeedGroup >= 0;
            shared = shared == int.MinValue || shared == c.SpeedGroup ? c.SpeedGroup : -1;
        }

        if (!grouping) return;

        // They keep a group they all share only when nobody else is in it.
        if (shared >= 0 && SpeedGroupMembers(table, shared) == players) return;
        if (players < 2 && !anyGroup) return;

        int key = seat.TakeSpeedGroup();
        foreach (int s in slots)
            if (table.Cold(s) is { IsPlayer: true } c) c.SpeedGroup = key;
    }

    /// <summary>
    /// How many live characters are in speed group <paramref name="group"/>.
    /// </summary>
    static int SpeedGroupMembers(CharacterTable table, int group) => table.CountPreviousSpeedGroup(group);

    #endregion
}
