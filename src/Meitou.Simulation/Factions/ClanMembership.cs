using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Factions;

/// <summary>
/// Seats moving between human factions (<see cref="ClanCommand"/>; docs/simulation.md "Players", <b>Engine</b>): founding a clan from the seat's own
/// characters, inviting another seat, accepting or declining an invitation, leaving a shared faction. Inputs phase, in
/// <see cref="PlayerMode.FreeClans"/> only; a refusal is posted to the seat's faction. The host's seat (0) keeps the faction of the vanilla save: it
/// may invite, never move.
/// </summary>
static class ClanMembership
{
    #region Commands

    /// <summary>
    /// Applies <paramref name="command"/> for the seat that gave it.
    /// </summary>
    internal static void Apply(World world, PopulationData data, ClanCommand command)
    {
        if (world.Players.SeatOf(command) is not { } seat) return;
        if (world.Players.Mode != PlayerMode.FreeClans)
        {
            world.Post(command, Loc.Tr("Clans are only available while every player has a faction of their own."));
            return;
        }

        switch (command)
        {
            case ClanFoundCommand found:
                Found(world, data, seat, found, found.Name, found.Characters);
                break;
            case ClanLeaveCommand leave:
                Leave(world, data, seat, leave);
                break;
            case ClanInviteCommand invite:
                Invite(world, data, seat, invite);
                break;
            case ClanAcceptCommand accept:
                Accept(world, data, seat, accept);
                break;
            case ClanDeclineCommand decline:
                world.Players.Invites.Remove(seat.Id, decline.From);
                break;
            case ClanKickCommand kick:
                Kick(world, data, seat, kick);
                break;
            case ClanWithdrawInviteCommand withdraw:
                WithdrawInvite(world, seat, withdraw);
                break;
        }
    }

    /// <summary>
    /// Advances the invitations: the ones that lapsed close.
    /// </summary>
    internal static void Step(World world) => world.Players.Invites.Expire(world.Tick);

    #endregion

    #region Founding and leaving

    /// <summary>
    /// Founds a clan of the characters <paramref name="named"/> (none: the seat's selection) and seats <paramref name="seat"/> on it.
    /// </summary>
    static void Found(World world, PopulationData data, PlayerSeat seat, ClanCommand command, string name, IReadOnlyList<CharacterId> named)
    {
        if (seat.Id == 0)
        {
            world.Post(command, Loc.Tr("The host's seat keeps its faction."));
            return;
        }

        var movers = Movers(world, data, seat, command, named);
        if (movers.Count == 0)
        {
            world.Post(command, command is ClanLeaveCommand
                ? Loc.Tr("Pick at least one character to take with you.")
                : Loc.Tr("Select characters of your faction to found a clan with."));
            return;
        }

        string typed = Typed(name);
        if (typed.Length > 0 && PlayerNames.FactionError(world, typed) is { } error)
        {
            world.Post(command, error);
            return;
        }

        if (typed.Length > 0 && NameTaken(world, data.Relations, typed))
        {
            world.Post(command, Loc.Tr("A faction named {1} exists already.", typed));
            return;
        }

        string shown = typed.Length > 0 ? typed : FreeName(world, data, DefaultName(seat.Name));
        if (Clans.Add(world, data, FreeId(data), shown) is not { } clan) return;

        var from = seat.Faction;
        var squad = Clans.Settle(world, data, from, clan, movers);
        Release(world, seat);
        Move(world, seat, clan, movers, squad);
        world.Post(clan, Loc.Tr("{1} founded the clan {2}.", seat.Name, shown));
        world.Post(from, Loc.Tr("{1} left to found the clan {2}.", seat.Name, shown));
    }

    /// <summary>
    /// A seat of a faction shared with other seats founds a clan of its own (named <see cref="ClanLeaveCommand.Name"/>, or after its player when
    /// empty); alone in its faction it has nothing to leave.
    /// </summary>
    static void Leave(World world, PopulationData data, PlayerSeat seat, ClanLeaveCommand leave)
    {
        if (world.Players.SeatsOf(seat.Faction) < 2)
        {
            world.Post(leave, Loc.Tr("You are the only player of your faction."));
            return;
        }

        Found(world, data, seat, leave, leave.Name ?? "", leave.Characters);
    }

    /// <summary>
    /// <paramref name="name"/> trimmed and cut to the faction name length.
    /// </summary>
    static string Typed(string name)
    {
        string trimmed = name.Trim();
        return trimmed.Length > PlayerSystem.FactionNameLength ? trimmed[..PlayerSystem.FactionNameLength] : trimmed;
    }

    /// <summary>
    /// The name of a clan founded for the player <paramref name="player"/> without one typed (<b>Engine</b>): "{player}'s Faction", in the
    /// host's language; <see cref="FreeName"/> numbers it when taken.
    /// </summary>
    internal static string DefaultName(string player) => Loc.Tr("{1}'s Faction", player);

    /// <summary>
    /// <paramref name="stem"/>, or the first of "stem 2", "stem 3"... that no faction goes by: the name of a clan whose founder typed none.
    /// </summary>
    internal static string FreeName(World world, PopulationData data, string stem, PlayerFaction? except = null)
    {
        // A nickname or the host's translation can contain another script. Never block a join over the generated name.
        if (PlayerNames.FactionError(world, stem) is not null) stem = "Faction";

        string name = stem;
        for (int n = 2; NameTaken(world, data.Relations, name, except); n++) name = $"{stem} {n}";

        return name;
    }

    /// <summary>
    /// An id no faction has yet for a clan a player founds: <c>clan_</c> and a number. Never the player's identity, which the clan's id would show every
    /// player (docs/replication.md "Moderation").
    /// </summary>
    internal static string FreeId(PopulationData data)
    {
        for (int n = 1; ; n++)
        {
            string id = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"clan_{n}");
            if (data.Relations.IndexOf(id) < 0) return id;
        }
    }

    /// <summary>
    /// Whether a faction other than <paramref name="except"/> already goes by <paramref name="name"/>: a faction of <paramref name="relations"/> (the
    /// game data's or a clan's) by its record's name, or a human faction by its rename. A dissolved clan's names are free again (<see cref="ClanDissolution"/>).
    /// Founding a clan and the faction tab's rename (<c>FUN_1402e7950</c>: any other faction already named so) both ask it.
    /// </summary>
    internal static bool NameTaken(World world, Meitou.Data.Gameplay.FactionRelations? relations, string name, PlayerFaction? except = null)
    {
        var players = world.Players;
        for (int i = 0; relations is not null && i < relations.Total; i++)
        {
            if (i == except?.Index || players.Of(i) is { Dissolved: true }) continue;
            if (relations.FactionOf(i)?.Name == name) return true;
        }

        return players.Factions.Any(faction => faction != except && !faction.Dissolved && faction.FactionName == name);
    }

    #endregion

    #region Invitations

    /// <summary>
    /// Invites the seat <paramref name="invite"/> names to play the giving seat's faction (owner only).
    /// </summary>
    static void Invite(World world, PopulationData data, PlayerSeat seat, ClanInviteCommand invite)
    {
        if (!Leadership.Owns(world, seat))
        {
            world.Post(invite, Loc.Tr("Only the owner of your faction can invite players."));
            return;
        }

        var players = world.Players;
        var target = invite.Invitee >= 0 ? players.Seat(invite.Invitee)
            : players.Seats.FirstOrDefault(s => invite.InviteePlayer is not null && s.PlayerId == invite.InviteePlayer);
        if (target is null || target == seat)
        {
            world.Post(invite, Loc.Tr("There is no such player to invite."));
            return;
        }
        if (target.Faction == seat.Faction || target.Id == 0)
        {
            world.Post(invite, Loc.Tr("{1} cannot join your faction.", target.Name));
            return;
        }

        long expires = world.Tick + (long)(ClanInvites.LifeSeconds / world.TickSeconds);
        players.Invites.Add(new ClanInvite(seat.Id, target.Id, seat.Faction.Index, expires));
        world.Post(seat.Faction, Loc.Tr("Invited {1} to play {2}.", target.Name, FactionLabel(data, seat.Faction)));
        world.Post(target.Faction, Loc.Tr("{1} invited you to play {2}.", seat.Name, FactionLabel(data, seat.Faction)));
    }

    /// <summary>
    /// Withdraws a pending invitation sent by <paramref name="seat"/>.
    /// </summary>
    static void WithdrawInvite(World world, PlayerSeat seat, ClanWithdrawInviteCommand withdraw)
    {
        if (world.Players.Invites.Find(withdraw.Invitee, seat.Id) is null) return;

        world.Players.Invites.Remove(withdraw.Invitee, seat.Id);
    }

    /// <summary>
    /// Kicks another member of <paramref name="seat"/>'s faction into a clan of their own (owner only), keeping the faction's knowledge
    /// and bringing exclusively delegated living characters that are not selected by another player.
    /// </summary>
    static void Kick(World world, PopulationData data, PlayerSeat seat, ClanKickCommand kick)
    {
        if (!Leadership.Owns(world, seat))
        {
            world.Post(kick, Loc.Tr("Only the owner of your faction can kick players."));
            return;
        }

        var players = world.Players;
        if (players.Seat(kick.Member) is not { } other || other.Faction != seat.Faction || other == seat || other.Id == 0)
        {
            world.Post(kick, Loc.Tr("That player cannot be kicked from your faction."));
            return;
        }

        var from = seat.Faction;
        string shown = FreeName(world, data, DefaultName(other.Name));
        if (Clans.Add(world, data, FreeId(data), shown) is not { } clan) return;

        var movers = KickMovers(world, data, other);
        clan.InheritKnowledge(data, from);

        var squad = movers.Count > 0 ? Clans.Join(world, data, clan, movers) : null;
        Release(world, other);
        Move(world, other, clan, movers, squad);
        SquadManagement.KeepActive(world);
        world.Post(from, Loc.Tr("{1} was kicked from {2}.", other.Name, FactionLabel(data, from)));
        world.Post(clan, Loc.Tr("You were kicked from {1}.", FactionLabel(data, from)));
    }

    /// <summary>
    /// Living characters in squads exclusively delegated to <paramref name="member"/>, excluding any held by another present player, leaving at least
    /// one character behind in the faction.
    /// </summary>
    static List<CharacterId> KickMovers(World world, PopulationData data, PlayerSeat member)
    {
        var roles = member.Faction.Roles;
        var table = world.Characters;
        var held = HeldByOthers(world, member);
        var movers = new List<CharacterId>();
        int limit = SquadManagement.SquadSizeCap(world, data.Bodies.MaxSquadSize);
        foreach (var squad in SquadManagement.PlayerSquads(world, member.Faction))
        {
            if (roles.ControllersOf(squad.Id) is not { Count: 1 } controllers || controllers[0] != member.MemberKey) continue;

            foreach (var id in squad.Members)
            {
                if (movers.Count >= limit) break;
                if (!held.Contains(id) && Clans.Movable(table, member, id)) movers.Add(id);
            }
        }

        int heads = SquadManagement.FactionHeads(world, member.Faction);
        return movers.Count >= heads ? movers.Take(Math.Max(0, heads - 1)).ToList() : movers;
    }

    /// <summary>
    /// Moves the seat to the faction of the invitation it takes, with the characters it brings.
    /// </summary>
    static void Accept(World world, PopulationData data, PlayerSeat seat, ClanAcceptCommand accept)
    {
        var players = world.Players;
        if (seat.Id == 0)
        {
            world.Post(accept, Loc.Tr("The host's seat keeps its faction."));
            return;
        }

        if (players.Invites.Find(seat.Id, accept.From) is not { } invite)
        {
            world.Post(accept, Loc.Tr("There is no invitation to accept."));
            return;
        }

        players.Invites.Remove(invite.To, invite.From);
        if (players.Seat(invite.From) is not { } inviter || players.Of(invite.Faction) is not { } target || inviter.Faction != target)
        {
            world.Post(accept, Loc.Tr("The invitation is no longer open."));
            return;
        }

        Join(world, data, seat, target, accept);
        world.Post(target, Loc.Tr("{1} joined {2}.", seat.Name, FactionLabel(data, target)));
    }

    /// <summary>
    /// Seats <paramref name="seat"/> on <paramref name="target"/> and moves its characters into new squad(s) there, as many as the faction's size
    /// and squad limits take. When <paramref name="seat"/> was the sole member of its old faction, all living characters, money, houses/outposts,
    /// completed research and known factions are merged automatically.
    /// </summary>
    static void Join(World world, PopulationData data, PlayerSeat seat, PlayerFaction target, ClanAcceptCommand accept)
    {
        var from = seat.Faction;
        bool wasSolo = from != target && world.Players.SeatsOf(from) <= 1 && world.Players.HumanMembersOf(from) <= 1;
        var movers = wasSolo ? AllMovable(world, seat, from) : Movers(world, data, seat, accept, accept.Characters);
        var selected = seat.Selection.ToArray();

        Release(world, seat);
        world.Players.MoveSeat(seat, target);
        world.Players.Invites.RemoveHeldBy(seat.Id);
        BringMoney(world, seat, from, target);
        if (wasSolo) MergeSoloAssets(world, data, seat, from, target);

        var (brought, firstSquad) = JoinIntoTarget(world, data, target, movers);
        if (brought.Count < movers.Count) world.Post(target, Loc.Tr("Not every character could join {1}.", FactionLabel(data, target)));

        // A solo merge brings even distant workers. Only the player's selection should receive the next order.
        seat.Selection.AddRange(selected.Intersect(brought));
        seat.Squad = seat.Selection.Count > 0
            ? SquadManagement.SquadOf(world, seat.Selection[0])
            : firstSquad?.Id ?? -1;

        SquadManagement.KeepActive(world);
    }

    /// <summary>
    /// All living movable characters of <paramref name="faction"/>, in squad order (used when a solo player joins another clan).
    /// </summary>
    static List<CharacterId> AllMovable(World world, PlayerSeat seat, PlayerFaction faction)
    {
        var table = world.Characters;
        var list = new List<CharacterId>();
        var seen = new HashSet<CharacterId>();
        foreach (var squad in SquadManagement.PlayerSquads(world, faction))
        {
            foreach (var id in squad.Members)
            {
                if (seen.Add(id) && Clans.Movable(table, seat, id)) list.Add(id);
            }
        }

        return list;
    }

    /// <summary>
    /// Transfers all properties, completed research and known factions of a solo player's vacated faction <paramref name="from"/> into
    /// <paramref name="target"/>.
    /// </summary>
    static void MergeSoloAssets(World world, PopulationData data, PlayerSeat seat, PlayerFaction from, PlayerFaction target)
    {
        int properties = Construction.PropertyTransfers.TransferAll(world, from.Index, target.Index);
        if (properties > 0)
            world.Post(target, Loc.Tr("{1} brought {2,num} properties.", seat.Name, properties));

        target.Research.Merge(data.Db, from.Research.Completed);
        if (from.KnownFactions.Count > 0) target.KnownFactions = new HashSet<int>(target.KnownFactions.Concat(from.KnownFactions));
    }

    /// <summary>
    /// Moves as many of <paramref name="movers"/> as fit under <paramref name="target"/>'s character and squad limits, splitting across multiple new
    /// squads when needed. Returns the moved characters and the first squad created (null when none moved).
    /// </summary>
    static (List<CharacterId> Brought, Squad? FirstSquad) JoinIntoTarget(World world, PopulationData data, PlayerFaction target,
        List<CharacterId> movers)
    {
        var brought = new List<CharacterId>();
        Squad? first = null;
        int squadCap = SquadManagement.MaxSquadsCap(world, data.Bodies.MaxSquads);
        int squadSize = SquadManagement.SquadSizeCap(world, data.Bodies.MaxSquadSize);
        int room = Math.Max(0, SquadManagement.HeadCap(world, target, data.Bodies.MaxFactionSize) - SquadManagement.CappedHeads(world, target));
        int offset = 0;
        while (offset < movers.Count && room > 0 && SquadManagement.LedSquads(world, target).Count < squadCap)
        {
            int take = Math.Min(movers.Count - offset, Math.Min(room, squadSize));
            if (take <= 0) break;

            var chunk = movers.GetRange(offset, take);
            var squad = Clans.Join(world, data, target, chunk);
            first ??= squad;
            brought.AddRange(chunk);
            offset += take;
            room -= take;
        }

        return (brought, first);
    }

    /// <summary>
    /// Moves the money of <paramref name="from"/> into <paramref name="target"/> when <paramref name="seat"/>, which just joined it, was the last player
    /// of <paramref name="from"/>: nobody is left there to spend it. With players left behind it stays theirs.
    /// </summary>
    static void BringMoney(World world, PlayerSeat seat, PlayerFaction from, PlayerFaction target)
    {
        if (from == target || from.Money <= 0 || world.Players.SeatsOf(from) > 0) return;

        long money = from.Money;
        from.Money = 0;
        target.Money += money;
        world.Post(target, Loc.Tr("{1} brought {2,num} cats.", seat.Name, money));
    }

    /// <summary>
    /// The first of <paramref name="movers"/> that <paramref name="target"/> can take: within its character cap, and none while it is at its squad limit.
    /// </summary>
    internal static List<CharacterId> Admitted(World world, PopulationData data, PlayerFaction target, List<CharacterId> movers)
    {
        if (movers.Count == 0 || SquadManagement.LedSquads(world, target).Count >= SquadManagement.MaxSquadsCap(world, data.Bodies.MaxSquads)) return [];

        int room = SquadManagement.HeadCap(world, target, data.Bodies.MaxFactionSize) - SquadManagement.CappedHeads(world, target);
        return [.. movers.Take(Math.Clamp(room, 0, SquadManagement.SquadSizeCap(world, data.Bodies.MaxSquadSize)))];
    }

    #endregion

    #region Shared steps

    /// <summary>
    /// The living player characters of the seat's faction that <paramref name="named"/> names (none named: squads delegated to the seat, falling
    /// back to its selection, for founding/leaving), without the ones another player of the faction has selected, at most a squad's size; one stays
    /// when other seats play the faction.
    /// </summary>
    static List<CharacterId> Movers(World world, PopulationData data, PlayerSeat seat, ClanCommand command, IReadOnlyList<CharacterId> named)
    {
        if (named.Count == 0 && command is ClanAcceptCommand) return [];

        var table = world.Characters;
        var own = named.Count == 0 && command is ClanLeaveCommand or ClanFoundCommand
            ? DefaultMovers(world, seat, command)
            : world.Players.Ordered(table, command, named).Where(id => Clans.Movable(table, seat, id)).Distinct().ToList();
        var movers = WithoutHeld(world, seat, command, own).Take(SquadManagement.SquadSizeCap(world, data.Bodies.MaxSquadSize)).ToList();
        if (world.Players.SeatsOf(seat.Faction) < 2) return movers;

        int heads = SquadManagement.FactionHeads(world, seat.Faction);
        return movers.Count >= heads ? movers.Take(Math.Max(0, heads - 1)).ToList() : movers;
    }

    /// <summary>
    /// Default characters taken when founding or leaving without naming characters: living members of squads explicitly delegated to
    /// <paramref name="seat"/> (exclusive squads first), falling back to <paramref name="seat"/>'s selection when none are delegated.
    /// </summary>
    static List<CharacterId> DefaultMovers(World world, PlayerSeat seat, ClanCommand command)
    {
        var delegated = DelegatedMembers(world, seat);
        if (delegated.Count > 0) return delegated;

        var table = world.Characters;
        return world.Players.Ordered(table, command, []).Where(id => Clans.Movable(table, seat, id)).Distinct().ToList();
    }

    /// <summary>
    /// Living characters of <paramref name="seat"/>'s faction in squads explicitly delegated to <paramref name="seat"/>
    /// (<see cref="FactionRoles.ControllersOf"/> contains <see cref="PlayerSeat.MemberKey"/>), exclusive squads first.
    /// </summary>
    static List<CharacterId> DelegatedMembers(World world, PlayerSeat seat)
    {
        var roles = seat.Faction.Roles;
        var table = world.Characters;
        var exclusive = new List<CharacterId>();
        var shared = new List<CharacterId>();
        foreach (var squad in SquadManagement.PlayerSquads(world, seat.Faction))
        {
            if (roles.ControllersOf(squad.Id) is not { } controllers || !controllers.Contains(seat.MemberKey)) continue;

            var bucket = controllers.Count == 1 ? exclusive : shared;
            foreach (var id in squad.Members)
            {
                if (Clans.Movable(table, seat, id)) bucket.Add(id);
            }
        }

        exclusive.AddRange(shared);
        return [.. exclusive.Distinct()];
    }

    /// <summary>
    /// <paramref name="own"/> without the characters another played seat of the faction has selected: they stay with the player controlling them
    /// (in coop every seat selects from the one squad, so a seat's selection often holds the others' characters). Says so when some stay.
    /// </summary>
    static List<CharacterId> WithoutHeld(World world, PlayerSeat seat, ClanCommand command, List<CharacterId> own)
    {
        var held = HeldByOthers(world, seat);
        var free = own.Where(id => !held.Contains(id)).ToList();
        if (free.Count < own.Count) world.Post(command, Loc.Tr("Characters another player of your faction has selected stay behind."));

        return free;
    }

    /// <summary>
    /// The characters selected by the seats other than <paramref name="seat"/> that play its faction and are played (<see cref="IsPlayed"/>).
    /// </summary>
    static HashSet<CharacterId> HeldByOthers(World world, PlayerSeat seat)
    {
        var held = new HashSet<CharacterId>();
        foreach (var other in world.Players.Seats)
        {
            if (other != seat && other.Faction == seat.Faction && IsPlayed(world, other)) held.UnionWith(other.Selection);
        }

        return held;
    }

    /// <summary>
    /// Whether a player plays <paramref name="seat"/>: a remote seat while its client is there (not <see cref="PlayerSeat.Away"/>); the host's seat 0
    /// unless the world is a dedicated server's, where nobody plays it and its selection is the loaded save's.
    /// </summary>
    internal static bool IsPlayed(World world, PlayerSeat seat) => seat.Id > 0 ? !seat.Away : world.Settings.Server is null;

    /// <summary>
    /// Whether a player who is there (<see cref="IsPlayed"/>) commands the squad of <paramref name="cold"/>, a human faction's character: one of the
    /// players its squad is delegated to (<see cref="FactionRoles.ControllersOf"/>) while it has any; else any seat of the faction that may control
    /// it, which is every seat for an open squad and the owner alone for a squad denied to all. The owner does not count for a squad delegated to
    /// others: it goes with them (<see cref="OfflineDepartures"/>). True for a character of no human faction, which nobody leaves alone.
    /// </summary>
    internal static bool Attended(World world, CharacterCold cold, bool readyOnly = false)
    {
        if (world.Players.OfCharacter(cold) is not { } faction) return true;

        foreach (var seat in world.Players.Seats)
        {
            if (seat.Faction != faction || !IsPlayed(world, seat)) continue;
            if (readyOnly && seat.LoadingView is not null) continue;
            if (Commands(seat, cold.SquadId)) return true;
        }

        return false;
    }

    /// <summary>
    /// A delegated squad follows its delegates even when its owner can also give it orders.
    /// </summary>
    internal static bool Commands(PlayerSeat seat, int squad) =>
        seat.Faction.Roles.ControllersOf(squad) is { Count: > 0 } controllers
            ? controllers.Contains(seat.MemberKey)
            : seat.MayControl(squad);

    /// <summary>
    /// Lets go of what the seat has in hand from its old faction: the item on its mouse goes back where it came from, its inventory, loot and trade
    /// windows close.
    /// </summary>
    static void Release(World world, PlayerSeat seat)
    {
        world.SystemOf<PlayerSystem>()?.ReturnHeldItem(world, seat);
        world.CloseInventories(seat);
    }

    /// <summary>
    /// Seats <paramref name="seat"/> on <paramref name="clan"/>, which it selects <paramref name="movers"/> of, its active squad being
    /// <paramref name="squad"/> (null when empty).
    /// </summary>
    static void Move(World world, PlayerSeat seat, PlayerFaction clan, List<CharacterId> movers, Squad? squad)
    {
        world.Players.MoveSeat(seat, clan);
        seat.Selection.AddRange(movers);
        seat.Squad = squad?.Id ?? -1;
    }

    /// <summary>
    /// The name of <paramref name="faction"/>: its players' rename, else its record's.
    /// </summary>
    internal static string FactionLabel(PopulationData data, PlayerFaction faction) =>
        faction.FactionName ?? (faction.Index >= 0 && data.Relations.Knows(faction.Index) ? data.FactionRecord(faction.Index).Name : "");

    #endregion
}
