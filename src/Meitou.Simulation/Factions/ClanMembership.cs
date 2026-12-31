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
            world.Post(command, Loc.Tr("Separate player factions are only available in Clans mode."));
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
                : Loc.Tr("Select characters of your faction to found a new faction with."));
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
        var squad = SettleSplit(world, data, from, clan, movers);
        Release(world, seat);
        Move(world, seat, clan, movers, squad);
        world.Post(clan, Loc.Tr("{1} founded the faction {2}.", seat.Name, shown));
        world.Post(from, Loc.Tr("{1} left to found the faction {2}.", seat.Name, shown));
    }

    /// <summary>
    /// A bound member who has yet to reconnect after a restart counts just like an away seat.
    /// </summary>
    static bool Shared(World world, PlayerFaction faction) =>
        world.Players.SeatsOf(faction) > 1 || world.Players.HumanMembersOf(faction) > 1;

    /// <summary>
    /// A seat of a faction shared with other seats founds a clan of its own (named <see cref="ClanLeaveCommand.Name"/>, or after its player when
    /// empty); alone in its faction it has nothing to leave.
    /// </summary>
    static void Leave(World world, PopulationData data, PlayerSeat seat, ClanLeaveCommand leave)
    {
        if (!Shared(world, seat.Faction))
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
    /// Invites the seat <paramref name="invite"/> names to play the giving seat's faction (owner or leader).
    /// </summary>
    static void Invite(World world, PopulationData data, PlayerSeat seat, ClanInviteCommand invite)
    {
        if (!Leadership.Leads(seat))
        {
            world.Post(invite, Loc.Tr("Only your faction's leaders can invite players."));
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
    /// and bringing the characters they joined with and unclaimed members of their exclusive squads.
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

        Split(world, data, other);
    }

    /// <summary>
    /// The operator's kick of the member <paramref name="member"/>, the owner included, but not the last one: one with a seat (present or away) is
    /// split off as the owner's kick does it; one not seated since the load only loses their binding, the characters staying with the faction.
    /// </summary>
    internal static void Expel(World world, PopulationData data, string member)
    {
        var players = world.Players;
        var seat = players.Seats.FirstOrDefault(s => s.Id > 0 && s.MemberKey == member);
        if ((seat?.Faction ?? players.FactionOfPlayer(member)) is not { Dissolved: false } from) return;
        if (players.MembersOf(from, IsPlayed(world, players.Seats[0])).Count < 2) return;

        if (seat is not null)
        {
            Split(world, data, seat);
            return;
        }

        players.Unbind(member);
        world.Post(from, Loc.Tr("{1} was kicked from {2}.", Loc.Tr("A player"), FactionLabel(data, from)));
    }

    /// <summary>
    /// Moves <paramref name="other"/> into a new clan of their own with the characters that are theirs, telling both.
    /// </summary>
    static void Split(World world, PopulationData data, PlayerSeat other)
    {
        var from = other.Faction;
        string shown = FreeName(world, data, DefaultName(other.Name));
        if (Clans.Add(world, data, FreeId(data), shown) is not { } clan) return;

        var movers = KickMovers(world, data, other);
        var squad = SettleSplit(world, data, from, clan, movers);
        Release(world, other);
        Move(world, other, clan, movers, squad);
        SquadManagement.KeepActive(world);
        world.Post(from, Loc.Tr("{1} was kicked from {2}.", other.Name, FactionLabel(data, from)));
        world.Post(clan, Loc.Tr("You were kicked from {1}.", FactionLabel(data, from)));
    }

    /// <summary>
    /// Return already admitted characters to a new faction even if a server cap has since shrunk. Split them into legal squad sizes.
    /// </summary>
    static Squad? SettleSplit(World world, PopulationData data, PlayerFaction from, PlayerFaction clan, List<CharacterId> movers)
    {
        clan.InheritKnowledge(data, from);

        int size = Math.Max(1, SquadManagement.SquadSizeCap(world, data.Bodies.MaxSquadSize));
        Squad? first = null;
        for (int i = 0; i < movers.Count; i += size)
        {
            var chunk = movers.GetRange(i, Math.Min(size, movers.Count - i));
            var squad = Clans.Join(world, data, clan, chunk);
            first ??= squad;
        }

        return first;
    }

    /// <summary>
    /// Returns characters the member brought on joining first, then unclaimed characters delegated exclusively to them.
    /// </summary>
    static List<CharacterId> KickMovers(World world, PopulationData data, PlayerSeat member)
    {
        var held = HeldByOthers(world, member);
        var own = JoinedCharacters(world, member);
        var delegated = DelegatedMembers(world, member, exclusiveOnly: true)
            .Where(id => !held.Contains(id));

        return SplitMovers(world, data, member, own.Concat(delegated).Distinct());
    }

    /// <summary>
    /// The living characters actually brought on joining, in their current squad order.
    /// </summary>
    static List<CharacterId> JoinedCharacters(World world, PlayerSeat seat) =>
        AllMovable(world, seat, seat.Faction)
            .Where(id => world.Characters.Cold(id.Slot)!.JoinedWith == seat.MemberKey)
            .ToList();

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

        if (players.Seat(invite.From) is not { } inviter || players.Of(invite.Faction) is not { } target || inviter.Faction != target
            || !Leadership.Leads(inviter))
        {
            players.Invites.Remove(invite.To, invite.From);
            world.Post(accept, Loc.Tr("The invitation is no longer open."));
            return;
        }

        bool solo = seat.Faction != target && !Shared(world, seat.Faction);
        var movers = solo ? AllMovable(world, seat, seat.Faction) : Movers(world, data, seat, accept, accept.Characters);

        // Nobody plays a solo player's faction afterwards, so a character left there is lost to them. The invitation stays open to try again.
        if (solo && !HasRoomFor(world, data, target, movers.Count))
        {
            world.Post(accept, Loc.Tr("{1} has no room for all your characters. It must have fewer characters or squads before you can join.",
                FactionLabel(data, target)));
            return;
        }

        players.Invites.Remove(invite.To, invite.From);
        if (!Shared(world, target)) TagUnclaimed(world, inviter);
        Join(world, data, seat, target, movers, solo);
        world.Post(target, Loc.Tr("{1} joined {2}.", seat.Name, FactionLabel(data, target)));
    }

    /// <summary>
    /// Seats <paramref name="seat"/> on <paramref name="target"/> and moves <paramref name="movers"/> into new squad(s) there, as many as the
    /// faction's size and squad limits take. When <paramref name="seat"/> was the sole member of its old faction (<paramref name="wasSolo"/>), its
    /// money, houses/outposts, completed research and known factions are merged automatically.
    /// </summary>
    static void Join(World world, PopulationData data, PlayerSeat seat, PlayerFaction target, List<CharacterId> movers, bool wasSolo)
    {
        var from = seat.Faction;
        var selected = seat.Selection.ToArray();

        Release(world, seat);
        ForgetJoinedWith(world, seat);
        world.Players.MoveSeat(seat, target);
        world.Players.Invites.RemoveHeldBy(seat.Id);
        if (wasSolo)
        {
            BringMoney(world, seat, from, target);
            MergeSoloAssets(world, data, seat, from, target);
        }

        var (brought, firstSquad) = JoinIntoTarget(world, data, target, movers);
        foreach (var id in brought) world.Characters.Cold(id.Slot)!.JoinedWith = seat.MemberKey;

        if (brought.Count < movers.Count) world.Post(target, Loc.Tr("Not every character could join {1}.", FactionLabel(data, target)));

        // A solo merge brings even distant workers. Only the player's selection should receive the next order.
        seat.Selection.AddRange(selected.Intersect(brought));
        seat.Squad = seat.Selection.Count > 0
            ? SquadManagement.SquadOf(world, seat.Selection[0])
            : firstSquad?.Id ?? -1;

        SquadManagement.KeepActive(world);
    }

    /// <summary>
    /// All living characters of <paramref name="faction"/>, in squad order (used when a solo player joins another clan). One held out of the world
    /// (<see cref="OfflineProtection"/>) counts too: nobody would be left to play it.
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
                if (!seen.Add(id) || !IsLivingMember(table, faction, id)) continue;
                if (table.Cold(id.Slot)!.JoinedWith is not { } member || member == seat.MemberKey) list.Add(id);
            }
        }

        return list;
    }

    /// <summary>
    /// Whether <paramref name="id"/> is a living player character of <paramref name="faction"/>, in the world or held out of it.
    /// </summary>
    static bool IsLivingMember(CharacterTable table, PlayerFaction faction, CharacterId id) =>
        table.TryResolveKept(id, out int slot) && table.Cold(slot) is { IsPlayer: true, DiedTick: < 0 } cold && faction.Includes(cold);

    /// <summary>
    /// The living characters of <paramref name="faction"/>, those of offline members included (<see cref="SquadManagement.FactionHeads(World, PlayerFaction)"/>
    /// counts only the ones in the world).
    /// </summary>
    static int LivingMembers(World world, PlayerFaction faction) =>
        SquadManagement.PlayerSquads(world, faction).Sum(squad => squad.Members.Count(id => IsLivingMember(world.Characters, faction, id)));

    /// <summary>
    /// Whether <paramref name="target"/> can take <paramref name="count"/> characters of a player who joins it: within its character cap with that
    /// player as a member, and within its squad limit once they are split into squads (<see cref="SquadManagement.SquadsInUse"/>).
    /// </summary>
    static bool HasRoomFor(World world, PopulationData data, PlayerFaction target, int count)
    {
        if (count == 0) return true;

        int members = world.Players.HumanMembersOf(target) + 1;
        int cap = SquadManagement.HeadCap(world.Settings.Server, world.Players.Mode, members, data.Bodies.MaxFactionSize);
        if (SquadManagement.CappedHeads(world, target) + count > cap) return false;

        int size = Math.Max(1, SquadManagement.SquadSizeCap(world, data.Bodies.MaxSquadSize));
        int squads = (count + size - 1) / size;
        return SquadManagement.SquadsInUse(world, target) + squads <= SquadManagement.MaxSquadsCap(world, data.Bodies.MaxSquads);
    }

    /// <summary>
    /// The characters of <paramref name="seat"/>'s faction, which it plays alone until now, count as brought by it: a member who joins cannot take,
    /// trade or dismiss them, as it cannot take a third member's.
    /// </summary>
    static void TagUnclaimed(World world, PlayerSeat seat)
    {
        foreach (var id in SquadManagement.PlayerSquads(world, seat.Faction).SelectMany(static squad => squad.Members))
        {
            if (IsLivingMember(world.Characters, seat.Faction, id)) world.Characters.Cold(id.Slot)!.JoinedWith ??= seat.MemberKey;
        }
    }

    /// <summary>
    /// The faction of the member a save names by <paramref name="key"/> (<see cref="PlayerSeat.MemberKey"/>): a bound player id's, or the host's,
    /// whose key is the same in every game, while a host plays (<see cref="IsPlayed"/>); null for any other seat's key, whose number may be
    /// somebody else's in the next game.
    /// </summary>
    internal static PlayerFaction? FactionOfSavedMember(World world, string key)
    {
        var host = world.Players.Seats[0];
        return key == host.MemberKey && IsPlayed(world, host) ? host.Faction : world.Players.FactionOfPlayer(key);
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
        while (offset < movers.Count && room > 0 && SquadManagement.SquadsInUse(world, target) < squadCap)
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
        if (from == target || from.Money <= 0 || world.Players.SeatsOf(from) > 0 || world.Players.HumanMembersOf(from) > 0) return;

        long money = from.Money;
        from.Money = 0;
        target.Money += money;
        world.Economy?.Record(world, Trading.EconomyEvent.Cash(world.Tick, Trading.EconomyFlowKind.Transfer,
            Trading.EconomySource.ClanMerge, money, from.Index, target.Index));
        world.Post(target, Loc.Tr("{1} brought {2,num} cats.", seat.Name, money));
    }

    /// <summary>
    /// The first of <paramref name="movers"/> that <paramref name="target"/> can take: within its character cap, and none while it is at its squad limit.
    /// </summary>
    internal static List<CharacterId> Admitted(World world, PopulationData data, PlayerFaction target, List<CharacterId> movers)
    {
        if (movers.Count == 0 || SquadManagement.SquadsInUse(world, target) >= SquadManagement.MaxSquadsCap(world, data.Bodies.MaxSquads)) return [];

        int room = SquadManagement.HeadCap(world, target, data.Bodies.MaxFactionSize) - SquadManagement.CappedHeads(world, target);
        return [.. movers.Take(Math.Clamp(room, 0, SquadManagement.SquadSizeCap(world, data.Bodies.MaxSquadSize)))];
    }

    #endregion

    #region Shared steps

    /// <summary>
    /// A clan move checks return rights separately from permission to give orders to the current squad.
    /// </summary>
    static List<CharacterId> Movers(World world, PopulationData data, PlayerSeat seat, ClanCommand command, IReadOnlyList<CharacterId> named)
    {
        if (named.Count == 0 && command is ClanAcceptCommand) return [];

        var own = named.Count == 0
            ? DefaultMovers(world, seat, command)
            : named.Where(id => Clans.CanTake(world.Characters, seat, id))
                .Distinct()
                .ToList();

        // Departed members are absent from the picker. They still belong to the member who brought them.
        if (command is ClanLeaveCommand && named.Count > 0)
        {
            foreach (var id in JoinedCharacters(world, seat))
            {
                if (world.Characters.Cold(id.Slot)!.Departed && !own.Contains(id)) own.Add(id);
            }
        }

        var free = WithoutHeld(world, seat, command, own);
        return SplitMovers(world, data, seat, free);
    }

    /// <summary>
    /// A split normally takes one squad and leaves a living member behind. Characters brought on joining always fit.
    /// </summary>
    static List<CharacterId> SplitMovers(World world, PopulationData data, PlayerSeat seat, IEnumerable<CharacterId> candidates)
    {
        var movers = candidates.ToList();
        int squad = SquadManagement.SquadSizeCap(world, data.Bodies.MaxSquadSize);
        int joined = movers.Count(id => world.Characters.Cold(id.Slot)!.JoinedWith == seat.MemberKey);
        int limit = Math.Max(squad, joined);
        if (Shared(world, seat.Faction))
        {
            int available = Math.Max(joined, LivingMembers(world, seat.Faction) - 1);
            limit = Math.Min(limit, available);
        }

        return movers
            .OrderByDescending(id => world.Characters.Cold(id.Slot)!.JoinedWith == seat.MemberKey)
            .Take(limit)
            .ToList();
    }

    /// <summary>
    /// Prefer characters brought on joining, then explicitly delegated squads, then the current selection.
    /// </summary>
    static List<CharacterId> DefaultMovers(World world, PlayerSeat seat, ClanCommand command)
    {
        var joined = JoinedCharacters(world, seat);
        if (joined.Count > 0) return joined;

        var delegated = DelegatedMembers(world, seat);
        if (delegated.Count > 0) return delegated;

        var table = world.Characters;
        return world.Players.Ordered(table, command, [])
            .Where(id => Clans.CanTake(table, seat, id))
            .Distinct()
            .ToList();
    }

    /// <summary>
    /// Living characters of <paramref name="seat"/>'s faction in squads explicitly delegated to <paramref name="seat"/>
    /// (<see cref="FactionRoles.ControllersOf"/> contains <see cref="PlayerSeat.MemberKey"/>), exclusive squads first. An exclusive squad's
    /// characters that left the world with their offline player count too.
    /// </summary>
    static List<CharacterId> DelegatedMembers(World world, PlayerSeat seat, bool exclusiveOnly = false)
    {
        var roles = seat.Faction.Roles;
        var table = world.Characters;
        var exclusive = new List<CharacterId>();
        var shared = new List<CharacterId>();
        foreach (var squad in SquadManagement.PlayerSquads(world, seat.Faction))
        {
            if (roles.ControllersOf(squad.Id) is not { } controllers || !controllers.Contains(seat.MemberKey)) continue;

            if (exclusiveOnly && controllers.Count != 1) continue;

            var bucket = controllers.Count == 1 ? exclusive : shared;
            foreach (var id in squad.Members)
            {
                bool away = controllers.Count == 1 && IsLivingMember(table, seat.Faction, id)
                    && table.Cold(id.Slot)! is { Departed: true } cold && Clans.ClaimOf(seat.Faction, cold) is null;
                if (away || Clans.CanTake(table, seat, id)) bucket.Add(id);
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
        var free = own
            .Where(id => !held.Contains(id) || world.Characters.Cold(id.Slot)!.JoinedWith == seat.MemberKey)
            .ToList();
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
    /// players its squad is delegated to (<see cref="FactionRoles.ControllersOf"/>) while any of them is still a member of the faction; else any seat
    /// of the faction that may control it, which is every seat for an open squad and the owner alone for a squad denied to all. The owner does not
    /// count for a squad delegated to current members, which goes with them (<see cref="OfflineDepartures"/>), unless it is the owner's own
    /// (<see cref="IsOwnersOwn"/>). True for a character of no human faction,
    /// which nobody leaves alone. A departure pass supplies <paramref name="playedByFaction"/> to check just the faction's present seats.
    /// </summary>
    internal static bool Attended(World world, CharacterCold cold, bool readyOnly = false, Dictionary<int, List<PlayerSeat>>? playedByFaction = null)
    {
        if (world.Players.OfCharacter(cold) is not { } faction) return true;

        var seats = world.Players.Seats;
        if (playedByFaction is not null)
        {
            if (!playedByFaction.TryGetValue(faction.Index, out var present)) return false;
            seats = present;
        }

        for (int i = 0; i < seats.Count; i++)
        {
            var seat = seats[i];
            if (playedByFaction is null && (seat.Faction != faction || !IsPlayed(world, seat))) continue;
            if (readyOnly && seat.LoadingView is not null) continue;
            if (Commands(world, seat, cold.SquadId)) return true;
        }

        return false;
    }

    /// <summary>
    /// A delegated squad follows its delegates who are still in the faction even when its owner can also give it orders, and the owner too when it is
    /// their own (<see cref="IsOwnersOwn"/>); a list naming only former members falls back to <see cref="PlayerSeat.MayControl"/>. An owner who
    /// stepped back from a squad without other members on its list gives it no orders but still counts here, so stepping back alone never takes its
    /// characters out of the world.
    /// </summary>
    internal static bool Commands(World world, PlayerSeat seat, int squad)
    {
        if (seat.Faction.Roles.ControllersOf(squad) is not { Count: > 0 } controllers) return Answers(seat, squad);
        if (controllers.Contains(seat.MemberKey)) return true;
        if (seat.MemberKey == seat.Faction.Roles.Owner && IsOwnersOwn(world, seat.Faction, squad)) return true;

        return !HasActiveDelegate(world, seat.Faction, controllers) && Answers(seat, squad);
    }

    /// <summary>
    /// Whether <paramref name="squad"/> holds a living character of the owner's own (<see cref="CharacterCold.JoinedWith"/>) and the owner has not
    /// stepped back from it: letting others control it too does not send it away while the owner plays. A squad of recruits alone is nobody's own and
    /// goes with its delegates. The mark alone counts here, unlike in <see cref="Clans.ClaimOf"/>: this asks who keeps the squad in the world, not
    /// who may take from it.
    /// </summary>
    internal static bool IsOwnersOwn(World world, PlayerFaction faction, int squad)
    {
        if (faction.Roles.Owner is not { } owner || faction.Roles.OwnerSteppedBack(squad)) return false;
        if (world.Squads.Find(squad) is not { } held) return false;

        foreach (var id in held.Members)
        {
            if (world.Characters.TryResolveKept(id, out int slot) && world.Characters.Cold(slot) is { DiedTick: < 0 } cold && cold.JoinedWith == owner) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether <paramref name="seat"/>'s player may control <paramref name="squad"/>, or could as the owner had they not stepped back from it.
    /// </summary>
    static bool Answers(PlayerSeat seat, int squad) =>
        seat.MayControl(squad) || seat.Faction.Roles.SteppedBack(squad, seat.MemberKey);

    /// <summary>
    /// Whether any member key on <paramref name="controllers"/> still belongs to <paramref name="faction"/>.
    /// </summary>
    static bool HasActiveDelegate(World world, PlayerFaction faction, IReadOnlyList<string> controllers)
    {
        bool hostPlays = IsPlayed(world, world.Players.Seats[0]);
        for (int i = 0; i < controllers.Count; i++)
        {
            if (world.Players.IsMember(faction, controllers[i], hostPlays)) return true;
        }

        return false;
    }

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
    /// Any characters deliberately left in the old faction become ordinary shared members again.
    /// </summary>
    internal static void ForgetJoinedWith(World world, PlayerSeat seat)
    {
        foreach (var squad in SquadManagement.PlayerSquads(world, seat.Faction))
        {
            foreach (var id in squad.Members)
            {
                if (!world.Characters.TryResolveKept(id, out int slot)) continue;

                var cold = world.Characters.Cold(slot)!;
                if (cold.JoinedWith == seat.MemberKey) cold.JoinedWith = null;
            }
        }
    }

    /// <summary>
    /// Seats <paramref name="seat"/> on <paramref name="clan"/>, which it selects <paramref name="movers"/> of, its active squad being
    /// <paramref name="squad"/> (null when empty).
    /// </summary>
    static void Move(World world, PlayerSeat seat, PlayerFaction clan, List<CharacterId> movers, Squad? squad)
    {
        ForgetJoinedWith(world, seat);
        world.Players.MoveSeat(seat, clan);
        seat.Selection.AddRange(movers);
        seat.Squad = squad?.Id ?? -1;
        world.Departures.Return(world);
    }

    /// <summary>
    /// The name of <paramref name="faction"/>: its players' rename, else its record's.
    /// </summary>
    internal static string FactionLabel(PopulationData data, PlayerFaction faction) =>
        faction.FactionName ?? (faction.Index >= 0 && data.Relations.Knows(faction.Index) ? data.FactionRecord(faction.Index).Name : "");

    #endregion
}
