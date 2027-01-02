using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Factions;

/// <summary>
/// Who runs each human faction (<see cref="FactionRoles"/>; docs/simulation.md "Ownership and leadership", <b>Engine</b>): the owner promotes and
/// demotes leaders and transfers ownership, owners and leaders invite players, assign per-squad control (<see cref="LeadershipCommand"/>) and
/// declare war, and a faction without an owner gets one. Inputs phase; a refusal is posted to the seat's faction, a change to the whole faction.
/// </summary>
static class Leadership
{
    #region Owners

    /// <summary>
    /// Names an owner for each human faction whose owner left it, or that never had one, once the seats or bindings changed since the last check
    /// (<see cref="PlayerRoster.Membership"/>): its first leader still in it, else its first seat a player plays, else its first member.
    /// </summary>
    internal static void Step(World world)
    {
        var players = world.Players;
        if (players.RolesChecked == players.Membership) return;

        players.RolesChecked = players.Membership;
        bool hostPlays = ClanMembership.IsPlayed(world, players.Seats[0]);
        foreach (var faction in players.Factions)
        {
            KeepOwner(world, faction, players.MembersOf(faction, hostPlays));
        }
    }

    /// <summary>
    /// Keeps <paramref name="faction"/>'s owner while it is one of <paramref name="members"/>, else names the next and tells the faction.
    /// </summary>
    static void KeepOwner(World world, PlayerFaction faction, List<string> members)
    {
        string? gone = faction.Roles.Owner;
        if (!EnsureOwner(faction.Roles, members, world, faction)) return;

        if (gone is not null) world.Post(faction, Loc.Tr("{1} now owns the faction.", NameOf(world, faction.Roles.Owner!)));
        world.Departures.Return(world);
    }

    /// <summary>
    /// True when a new owner was chosen. Before a dedicated world has any seats, only saved members and leaders participate.
    /// </summary>
    internal static bool EnsureOwner(FactionRoles roles, List<string> members, World? world = null, PlayerFaction? faction = null)
    {
        if (roles.Owner is { } owner)
        {
            if (members.Contains(owner)) return false;

            roles.Forget(owner);
        }

        string? next = roles.Leaders.FirstOrDefault(members.Contains)
            ?? (world is not null && faction is not null ? FirstPlayed(world, faction) : null)
            ?? members.FirstOrDefault();
        if (next is null) return false;

        roles.Owner = next;
        roles.Demote(next);
        return true;
    }

    /// <summary>
    /// The member key of the first seat of <paramref name="faction"/> a player plays now (<see cref="ClanMembership.IsPlayed"/>), or null.
    /// </summary>
    static string? FirstPlayed(World world, PlayerFaction faction) =>
        world.Players.Seats.FirstOrDefault(s => s.Faction == faction && ClanMembership.IsPlayed(world, s))?.MemberKey;

    #endregion

    #region Commands

    /// <summary>
    /// Applies <paramref name="command"/>: the owner's role or ownership change, or a leader's squad control change.
    /// </summary>
    internal static void Apply(World world, LeadershipCommand command)
    {
        var players = world.Players;
        if (players.SeatOf(command) is not { Faction.Exists: true } seat) return;

        if (command is SquadControlCommand control)
        {
            ApplySquadControl(world, seat, control);
            return;
        }

        if (!Owns(world, seat))
        {
            world.Post(command, Loc.Tr("Only the owner of your faction can do that."));
            return;
        }

        int member = command is FactionRoleCommand role ? role.Member : ((TransferOwnershipCommand)command).Member;
        if (players.Seat(member) is not { } other || other.Faction != seat.Faction || other == seat)
        {
            world.Post(command, Loc.Tr("That player is not another member of your faction."));
            return;
        }

        if (command is FactionRoleCommand change) SetRole(world, seat.Faction, other, change.Leader);
        else TransferOwnership(world, other, seat);
    }

    /// <summary>
    /// Applies a leader's <paramref name="command"/> to change who controls a squad or clear its unseated offline controllers. Only the owner may
    /// step back from or retake a squad for the owner's own role.
    /// </summary>
    static void ApplySquadControl(World world, PlayerSeat seat, SquadControlCommand command)
    {
        if (!Leads(seat))
        {
            world.Post(command, Loc.Tr("Only your faction's leaders can change squad control."));
            return;
        }

        if (command.Member == SquadControlCommand.OfflineMembers)
        {
            ClearOfflineControl(world, seat, command);
            return;
        }

        if (world.Players.Seat(command.Member) is not { } other || other.Faction != seat.Faction)
        {
            world.Post(command, Loc.Tr("That player is not another member of your faction."));
            return;
        }

        // Only the owner toggles the owner's own step-back, and seat 0 cannot toggle itself in the squad list when another player owns the faction.
        bool targetIsOwner = seat.Faction.Roles.Owner == other.MemberKey;
        if (targetIsOwner && !Owns(world, seat))
        {
            world.Post(command, Loc.Tr("Only the owner of your faction can do that."));
            return;
        }

        if (other == seat && seat.Id == 0 && !targetIsOwner)
        {
            world.Post(command, Loc.Tr("That player is not another member of your faction."));
            return;
        }

        Control(world, seat, other, command);
    }

    /// <summary>
    /// Whether <paramref name="seat"/>'s player owns its faction; the host's seat 0 counts as the owner of every faction it plays, as the world's own
    /// and the code mods' seat.
    /// </summary>
    internal static bool Owns(World world, PlayerSeat seat) => seat.Id == 0 || seat.Faction.Roles.Owner == seat.MemberKey;

    /// <summary>
    /// The host can restore ownership to a connected member even when the previous owner has no seat.
    /// </summary>
    internal static PlayerSeat? RecoveryTarget(World world, RecoverOwnershipCommand recovery) =>
        world.Players.Seats.FirstOrDefault(s => s.Id > 0 && !s.Away && s.PlayerId == recovery.Member
            && s.Faction.Index == recovery.Faction && s.Faction.Exists && !s.Faction.Dissolved && !Owns(world, s));

    /// <summary>
    /// Rechecks membership at application time in case the recipient left or changed factions after confirmation.
    /// </summary>
    internal static void RecoverOwnership(World world, RecoverOwnershipCommand recovery)
    {
        if (RecoveryTarget(world, recovery) is { } recipient) TransferOwnership(world, recipient, null);
    }

    /// <summary>
    /// Transfers ownership to the recipient, making the former owner a leader. A host recovery has no initiating owner.
    /// </summary>
    static void TransferOwnership(World world, PlayerSeat recipient, PlayerSeat? owner)
    {
        var faction = recipient.Faction;
        var roles = faction.Roles;
        roles.HandOver(recipient.MemberKey, world.Players.MembersOf(faction, ClanMembership.IsPlayed(world, world.Players.Seats[0])));

        string message = owner is null
            ? Loc.Tr("{1} now owns the faction.", recipient.Name)
            : Loc.Tr("{1} transferred faction ownership to {2}.", owner.Name, recipient.Name);
        world.Post(faction, message);
        world.Departures.Return(world);
    }

    /// <summary>
    /// Makes <paramref name="member"/> a leader or a member again and tells the faction. Demoting withdraws any pending invitations they sent.
    /// </summary>
    static void SetRole(World world, PlayerFaction faction, PlayerSeat member, bool leader)
    {
        var roles = faction.Roles;
        bool changed = leader ? roles.Promote(member.MemberKey) : roles.Demote(member.MemberKey);
        if (!changed) return;

        if (!leader) world.Players.Invites.RemoveGivenBy(member.Id);
        world.Post(faction, leader
            ? Loc.Tr("{1} is now a leader of the faction.", member.Name)
            : Loc.Tr("{1} is no longer a leader of the faction.", member.Name));
    }

    /// <summary>
    /// Lets <paramref name="member"/> control the faction's squad the command names, or not.
    /// </summary>
    static void Control(World world, PlayerSeat leader, PlayerSeat member, SquadControlCommand command)
    {
        var faction = leader.Faction;
        if (world.Squads.Find(command.Squad) is not { } squad || squad.Faction != faction.Index)
        {
            world.Post(command, Loc.Tr("That squad is not your faction's."));
            return;
        }

        var members = world.Players.MembersOf(faction, ClanMembership.IsPlayed(world, world.Players.Seats[0]));
        if (!faction.Roles.SetControl(squad.Id, member.MemberKey, command.Allowed, members)) return;

        if (!command.Allowed) member.Selection.RemoveAll(id => SquadManagement.SquadOf(world, id) == squad.Id);
        if (!command.Allowed && member.Squad == squad.Id) SquadManagement.KeepActive(world);
        world.Departures.Return(world);
    }

    /// <summary>
    /// Removes every unseated offline member from the control list of the squad named by <paramref name="command"/>.
    /// </summary>
    static void ClearOfflineControl(World world, PlayerSeat leader, SquadControlCommand command)
    {
        if (command.Allowed) return;

        var faction = leader.Faction;
        if (world.Squads.Find(command.Squad) is not { } squad || squad.Faction != faction.Index)
        {
            world.Post(command, Loc.Tr("That squad is not your faction's."));
            return;
        }

        bool hostPlays = ClanMembership.IsPlayed(world, world.Players.Seats[0]);
        if (!faction.Roles.ClearOfflineControl(squad.Id, key => world.Players.HasSeatOn(faction, key, hostPlays))) return;

        world.Departures.Return(world);
    }

    #endregion

    #region War and alliances

    /// <summary>
    /// Whether <paramref name="seat"/> leads its faction for invitations, squad control, war, alliances, shop counters and outgoing property
    /// transfers. This includes the owner, promoted leaders and the host's seat 0.
    /// </summary>
    internal static bool Leads(PlayerSeat seat) => seat.Id == 0 || seat.Faction.Roles.Leads(seat.MemberKey);

    /// <summary>
    /// The refusal of the order of the character in <paramref name="slot"/> when it is an Attack Unprovoked that would declare war
    /// (<see cref="Diplomacy.WouldProvoke"/>) given by a seat that may not (<see cref="Leads"/>): it waits blocked; null otherwise. A pure read.
    /// </summary>
    internal static OrderCheck? Refusal(World world, int slot, OrderEntry order)
    {
        if (order.Row != Meitou.Data.Gameplay.Ai.TaskType.UnprovokedFocusedMeleeAttack || order.Seat == 0) return null;
        if (world.Players.Seat(order.Seat) is not { Faction.Exists: true } seat || Leads(seat)) return null;

        return Diplomacy.WouldProvoke(world, seat.Faction, slot, order.Target) ? OrderCheck.Blocked(WarRefusal(), posted: true) : null;
    }

    /// <summary>
    /// What a player who may not declare war is told.
    /// </summary>
    internal static string WarRefusal() => Loc.Tr("Only your faction's leaders can declare war.");

    /// <summary>
    /// What a player who may not make, answer or end an alliance is told.
    /// </summary>
    internal static string AllianceRefusal() => Loc.Tr("Only your faction's leaders can make or end an alliance.");

    /// <summary>
    /// What a player who may not run the faction's shop counters is told.
    /// </summary>
    internal static string CounterRefusal() => Loc.Tr("Only your faction's leaders can run its shop counters.");

    #endregion

    #region Names

    /// <summary>
    /// How the player <paramref name="key"/> names is shown: the name of a seat they hold, else "A player".
    /// </summary>
    static string NameOf(World world, string key) =>
        world.Players.Seats.FirstOrDefault(s => s.MemberKey == key)?.Name ?? Loc.Tr("A player");

    #endregion
}
