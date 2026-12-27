using Meitou.Data.Gameplay;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Population;

/// <summary>
/// The commands that shape a session of several players (docs/simulation.md "Players", <b>Engine</b>): seats joining, the mode, treaties.
/// Only a restart comes from a remote seat. Inputs phase, and the paused interface step.
/// </summary>
static class SessionCommands
{
    /// <summary>
    /// Whether <paramref name="command"/> is a session command. The paused interface step applies them too
    /// (<see cref="PopulationSystem.ApplySessionCommands"/>), so a paused server still seats a player who joins.
    /// </summary>
    internal static bool Is(SimCommand command) =>
        command is SeatJoinCommand or PlayerModeCommand or MutualWarCommand or TreatyCommand or SeatFactionCommand
            or RecoverOwnershipCommand or RestartClanCommand
            or OperatorFactionCommand;

    /// <summary>
    /// Applies <paramref name="command"/> when it is a session command from an eligible seat.
    /// </summary>
    internal static void Apply(World world, PopulationSystem population, PopulationData data, SimCommand command)
    {
        if (command is RestartClanCommand restart)
        {
            Restart(world, population, data, restart);
            return;
        }

        if (command.Seat != 0) return;

        switch (command)
        {
            case SeatJoinCommand join:
                Join(world, population, data, join);
                break;
            case SeatFactionCommand give:
                Give(world, population, data, give);
                break;
            case RecoverOwnershipCommand recovery:
                Leadership.RecoverOwnership(world, recovery);
                break;
            case PlayerModeCommand mode:
                SetMode(world, mode.Mode);
                break;
            case MutualWarCommand mutual:
                Diplomacy.SetMutualWar(world, mutual.On);
                break;
            case TreatyCommand treaty:
                SetTreaty(world, data, treaty);
                break;
            case OperatorKickCommand kick:
                ClanMembership.Expel(world, data, kick.Member);
                break;
            case OperatorRenameCommand rename:
                Rename(world, data, rename);
                break;
            case OperatorCoalitionCommand coalition:
                world.Players.Coalitions.Operate(world, data, coalition);
                break;
            case OperatorRebindCommand rebind:
                Rebind(world, population, data, rebind);
                break;
            case OperatorAddMemberCommand add:
                AddMember(world, population, data, add);
                break;
        }
    }

    /// <summary>
    /// Puts the roster in <paramref name="mode"/> where the world may change to it (<see cref="PlayerModes.MayBecome"/>: clans stay clans); going
    /// to clans ends a creation the shared faction was still in.
    /// </summary>
    static void SetMode(World world, PlayerMode mode)
    {
        if (!world.Players.Mode.MayBecome(mode)) return;

        world.Players.Mode = mode;
        if (mode == PlayerMode.FreeClans && world.Players.Factions[0].InCreation) EndSharedCreation(world.Players);
    }

    /// <summary>
    /// Ends the creation of the shared faction and of the seats that owned it.
    /// </summary>
    static void EndSharedCreation(PlayerRoster players)
    {
        var shared = players.Factions[0];
        shared.InCreation = false;
        shared.InitialCreationMembers = null;
        foreach (var seat in players.Seats.Where(s => s.Faction == shared && s.OwnsFactionCreation))
        {
            seat.OwnsFactionCreation = false;
            seat.Starter = CharacterId.None;
            seat.CreationMembers = null;
        }
    }

    /// <summary>
    /// Adds the seat <paramref name="join"/> asks for: on the faction its player id is bound to, as that stands; else as the roster's mode has it,
    /// on the player faction, or in <see cref="PlayerMode.FreeClans"/> on the player faction as it stands when the join names it (the host taking up
    /// a loaded save's party) or on a clan.
    /// </summary>
    static void Join(World world, PopulationSystem population, PopulationData data, SeatJoinCommand join)
    {
        var players = world.Players;
        if (join.PlayerId is { } playerId && players.IsSeated(playerId)) return;

        if (players.FactionOfPlayer(join.PlayerId) is { } bound) SeatAsItStands(world, population, bound, join);
        else if (NamesPlayerFaction(data, players, join)) SeatAsItStands(world, population, players.Factions[0], join);
        else if (players.Mode == PlayerMode.SharedCoop) JoinCoop(world, population, data, join);
        else JoinClan(world, population, data, join);
    }

    /// <summary>
    /// Seats <paramref name="join"/> on the shared player faction, wakes its sleepers and returns departed characters. The first player on a new
    /// cooperative server takes over the initial start's creation; every subsequent new player gets their own squad(s) in the same faction mimicking
    /// the configured start and opens the character editor on them.
    /// </summary>
    static void JoinCoop(World world, PopulationSystem population, PopulationData data, SeatJoinCommand join)
    {
        var players = world.Players;
        var faction = players.Factions[0];
        var seat = players.AddSeat(faction, join.PlayerId, join.PlayerName);
        if (!seat.AwaitingRules)
        {
            population.WakeSleepers(world, faction);
            world.Departures.Return(world);
        }

        bool hasInitialCreator = players.Seats.Any(s => s.Id > 0 && s.Faction == faction && s.OwnsFactionCreation && !s.Away);
        if (faction.InCreation && !hasInitialCreator)
        {
            EnsureCoopCreator(world);
            return;
        }

        if (GameStart(data, players) is not { } start) return;

        var squads = population.StartCoopJoiner(world, start, faction, seat);
        CharacterId[] members = [.. squads.SelectMany(s => s.Members)];
        if (seat.PlayerId is not null && members.Length > 0) BeginCreation(world, seat, members, start);
    }

    /// <summary>
    /// While the shared player faction is in cooperative creation, ensures one present remote seat (not already creating its own joiner squad)
    /// holds <see cref="PlayerSeat.OwnsFactionCreation"/>, <see cref="PlayerSeat.Starter"/> and the initial start's
    /// <see cref="PlayerSeat.CreationMembers"/> so initial creation never stalls on disconnect and never bleeds into joiner squads.
    /// </summary>
    internal static void EnsureCoopCreator(World world)
    {
        var players = world.Players;
        var faction = players.Factions[0];
        if (!faction.InCreation || players.Mode != PlayerMode.SharedCoop) return;

        PlayerSeat? present = null;
        foreach (var s in players.Seats)
        {
            if (s.Id == 0 || s.Faction != faction || s.PlayerId is null || s.Away) continue;
            if (s.OwnsFactionCreation && !s.Starter.IsNone) return;
            if (s.CreationMembers is { Length: > 0 }) continue;
            present ??= s;
        }

        if (present is null) return;

        foreach (var s in players.Seats)
        {
            if (s.Id > 0 && s.Faction == faction && s.OwnsFactionCreation)
            {
                s.OwnsFactionCreation = false;
                s.Starter = CharacterId.None;
                s.CreationMembers = null;
            }
        }

        CharacterId[] members = faction.InitialCreationMembers is { Length: > 0 } initial
            ? initial
            : [.. SquadManagement.PlayerSquads(world, faction).SelectMany(s => s.Members)];
        if (members.Length > 0)
        {
            present.OwnsFactionCreation = true;
            BeginCreation(world, present, members);
        }
    }

    /// <summary>
    /// Seats <paramref name="join"/> on <paramref name="faction"/> as it stands: nothing founded or started, its first squad's leader selected, its
    /// sleepers woken and its departed characters returned.
    /// </summary>
    static void SeatAsItStands(World world, PopulationSystem population, PlayerFaction faction, SeatJoinCommand join)
    {
        var seat = world.Players.AddSeat(faction, join.PlayerId, join.PlayerName);
        SquadManagement.SelectLeader(world, seat);
        if (seat.AwaitingRules) return;

        population.WakeSleepers(world, faction);
        world.Departures.Return(world);
    }

    /// <summary>
    /// Whether <paramref name="join"/>'s clan id is the player faction's record id.
    /// </summary>
    static bool NamesPlayerFaction(PopulationData data, PlayerRoster players, SeatJoinCommand join) =>
        join.ClanId is { Length: > 0 } id && data.Relations.IndexOf(id) is >= 0 and var index && index == players.Factions[0].Index;

    /// <summary>
    /// Seats <paramref name="join"/> in <see cref="PlayerMode.FreeClans"/>: on the clan it names when it is in the game and no seat plays it (a
    /// loaded game's, as it stands), else on a clan founded for it (under a free id when it names none) and started from the start it names, or the
    /// game's own (<see cref="GameStart"/>).
    /// </summary>
    static void JoinClan(World world, PopulationSystem population, PopulationData data, SeatJoinCommand join)
    {
        var players = world.Players;
        if (Unseated(world, data, join.ClanId) is { } existing)
        {
            // A loaded clan: seats are not saved, so its player takes it up again as it stands.
            SeatAsItStands(world, population, existing, join);
            return;
        }

        var start = join.StartId is null ? GameStart(data, players) : StartOf(data, join.StartId);
        if (start is null) return;
        string? name = join.ClanName is { Length: > 0 } stem ? ClanMembership.FreeName(world, data, stem) : null;
        string id = join.ClanId is { Length: > 0 } named ? named : ClanMembership.FreeId(data);
        if (Clans.Add(world, data, id, name) is not { } clan) return;

        var seat = players.AddSeat(clan, join.PlayerId, join.PlayerName);
        Start(world, population, start, seat);
    }

    /// <summary>
    /// Starts a fresh clan in the same world from the game's own start (<see cref="GameStart"/>). Other owners protect the old clan even while
    /// offline; one its player was alone in (<see cref="Alone"/>) ends with the restart: its members die in place and it is dissolved at once
    /// (<see cref="ClanDissolution.Dissolve"/>), so the new clan takes its name instead of a numbered one.
    /// </summary>
    static void Restart(World world, PopulationSystem population, PopulationData data, RestartClanCommand restart)
    {
        var players = world.Players;
        if (players.Mode != PlayerMode.FreeClans || players.SeatOf(restart) is not { Id: > 0 } seat) return;

        var old = seat.Faction;
        if (old.Index != restart.Faction) return;
        if (GameStart(data, players) is not { } start) return;

        bool alone = Alone(players, seat);
        string name = ClanMembership.FreeName(world, data, ClanMembership.DefaultName(seat.Name), alone ? old : null);
        if (Clans.Add(world, data, ClanMembership.FreeId(data), name) is not { } clan) return;

        ClanMembership.ForgetJoinedWith(world, seat);
        players.MoveSeat(seat, clan);
        Start(world, population, start, seat);
        if (alone) End(world, data, old);
    }

    /// <summary>
    /// Whether <paramref name="seat"/>'s player is the only one of its faction, a clan: no other seat plays it and no other player is bound to it.
    /// </summary>
    static bool Alone(PlayerRoster players, PlayerSeat seat)
    {
        var faction = seat.Faction;
        if (faction == players.Factions[0] || players.SeatsOf(faction) != 1) return false;

        return !players.Bindings.Any(b => b.Faction == faction && b.PlayerId != seat.PlayerId);
    }

    /// <summary>
    /// Ends the clan <paramref name="old"/> its last player restarted from: its members die in place with their gear and it is dissolved.
    /// </summary>
    static void End(World world, PopulationData data, PlayerFaction old)
    {
        var members = SquadManagement.PlayerSquads(world, old)
            .SelectMany(s => s.Members)
            .Where(id => world.Characters.TryResolveNext(id, out int slot) && world.Characters.Cold(slot)?.Faction == old.Index);
        Bodies.Deaths.Kill(world, members);
        ClanDissolution.Dissolve(world, data, old);
    }

    /// <summary>
    /// Gives a joining or restarting player the start's squads and opens creation for all of its starting characters.
    /// </summary>
    static void Start(World world, PopulationSystem population, NewGameStart start, PlayerSeat seat)
    {
        population.StartClan(world, start, seat.Faction, seat);
        CharacterId[] members = [.. SquadManagement.PlayerSquads(world, seat.Faction).SelectMany(s => s.Members)];
        if (seat.PlayerId is not null && members.Length > 0) BeginCreation(world, seat, members, start);
    }

    /// <summary>
    /// Cleans up a remote seat that disconnected before confirming character creation: removes its unconfirmed starter characters and emptied
    /// squads, unbinds its player id so they can rejoin cleanly, retires the seat, and silently dissolves an empty clan founded for them.
    /// </summary>
    internal static void AbandonCreation(World world, PlayerSeat seat)
    {
        if (seat.Id == 0 || seat.Retired || seat.OwnsFactionCreation) return;
        if (seat.Starter.IsNone && seat.CreationMembers is not { Length: > 0 }) return;

        var faction = seat.Faction;
        CharacterId[] members = seat.CreationMembers is { Length: > 0 } list ? list : [seat.Starter];
        Bodies.Deaths.Remove(world, members);

        foreach (var squad in SquadManagement.PlayerSquads(world, faction).ToList())
        {
            if (squad.Members.All(m => !world.Characters.TryResolveNext(m, out _))) world.Squads.Remove(squad.Id);
        }

        seat.Starter = CharacterId.None;
        seat.CreationMembers = null;
        if (seat.PlayerId is { } playerId)
        {
            seat.PlayerId = null;
            world.Players.Unbind(playerId);
            seat.PlayerName = null;
        }

        seat.Retired = true;
        if (faction == world.Players.Factions[0] || faction.Dissolved) return;
        if (world.Players.SeatsOf(faction) > 0 || world.Players.Bindings.Any(b => b.Faction == faction)) return;
        if (HasAnyFactionCharacter(world.Characters, faction.Index) || HasAnyFactionBuilding(world, faction.Index)) return;

        if (world.SystemOf<PopulationSystem>() is { } population) ClanDissolution.DissolveSilently(world, population.Data, faction);
        else faction.Dissolved = true;
    }

    /// <summary>
    /// Whether any character (living or dead) of <paramref name="faction"/> remains in <paramref name="table"/>.
    /// </summary>
    static bool HasAnyFactionCharacter(CharacterTable table, int faction)
    {
        foreach (int i in table.Slots(ColdColumn.Player))
        {
            if (table.IsKept(i) && table.Cold(i) is { IsPlayer: true } cold && cold.Faction == faction) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether any building site or owned town house belongs to <paramref name="faction"/>.
    /// </summary>
    static bool HasAnyFactionBuilding(World world, int faction) =>
        world.Buildings.All.Any(site => site.Owner == faction)
        || world.Fixtures.OwnedProperties(faction).Count > 0;

    /// <summary>
    /// Opens one editor for the seat's entire start, with the same town offer through confirmation.
    /// </summary>
    static void BeginCreation(World world, PlayerSeat seat, CharacterId[] members, NewGameStart? start = null)
    {
        seat.Starter = members[0];
        seat.CreationMembers = members;

        if (world.Settings.Server?.SpawnTowns is not { Length: > 0 } list) return;
        if (world.SystemOf<PopulationSystem>() is not { } population) return;

        start ??= GameStart(population.Data, world.Players);
        if (start is not null) seat.SpawnTowns = SpawnTowns.Offer(population.Data, world.Seed, start, list);
    }

    /// <summary>
    /// The clan <paramref name="id"/> when it is in the game, not dissolved, and no seat plays it (a loaded game's), else null.
    /// </summary>
    static PlayerFaction? Unseated(World world, PopulationData data, string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;

        int index = data.Relations.IndexOf(id);
        if (!data.Relations.IsClan(index) || world.Players.Of(index) is not { Dissolved: false } clan) return null;

        return world.Players.Seats.Any(seat => seat.Faction == clan) ? null : clan;
    }

    /// <summary>
    /// The operator's rename, under the same rules as the faction tab's.
    /// </summary>
    static void Rename(World world, PopulationData data, OperatorRenameCommand rename)
    {
        if (world.Players.Of(data.Relations.IndexOf(rename.FactionId)) is { Dissolved: false } faction)
            world.SystemOf<PlayerSystem>()?.RenameFaction(world, faction, rename.Name);
    }

    /// <summary>
    /// Gives the faction <paramref name="give"/> names to its player when it is a human faction, not dissolved, that no present seat plays: the binding
    /// moves, and a seat of the player's moves onto it (<see cref="PlayerRoster.MoveSeat"/>) with its sleepers woken and the faction told.
    /// </summary>
    static void Give(World world, PopulationSystem population, PopulationData data, SeatFactionCommand give)
    {
        var players = world.Players;
        if (players.Of(data.Relations.IndexOf(give.FactionId)) is not { Dissolved: false } faction) return;
        if (players.Seats.Any(seat => seat.Faction == faction && !seat.Away)) return;

        if (players.Seats.FirstOrDefault(s => s.PlayerId == give.PlayerId) is not { } seat)
        {
            players.Rebind(give.PlayerId, faction);
            return;
        }

        ClanMembership.ForgetJoinedWith(world, seat);
        players.MoveSeat(seat, faction);
        SquadManagement.SelectLeader(world, seat);
        population.WakeSleepers(world, faction);
        world.Departures.Return(world);
        world.Post(faction, Loc.Tr("The host gave this faction to {1}.", seat.Name));
    }

    /// <summary>
    /// Transfers <see cref="OperatorRebindCommand.OldMember"/>'s faction membership, owner/leader role, squad control lists and character
    /// return-rights onto <see cref="OperatorRebindCommand.NewMember"/>, retiring any away seat of the old identity and moving any seat of the new
    /// identity live. Works even when teammates in the faction are online.
    /// </summary>
    static void Rebind(World world, PopulationSystem population, PopulationData data, OperatorRebindCommand rebind)
    {
        if (rebind.OldMember == rebind.NewMember) return;

        var players = world.Players;
        var oldSeat = players.Seats.FirstOrDefault(s => !s.Retired && s.Id > 0 && s.PlayerId == rebind.OldMember);
        if (oldSeat is { Away: false }) return;
        if ((oldSeat?.Faction ?? players.FactionOfPlayer(rebind.OldMember)) is not { Exists: true, Dissolved: false } target) return;

        var newSeat = players.Seats.FirstOrDefault(s => !s.Retired && s.Id > 0 && s.PlayerId == rebind.NewMember);
        if (newSeat?.Faction == target || players.FactionOfPlayer(rebind.NewMember) == target) return;

        target.Roles.TransferMember(rebind.OldMember, rebind.NewMember);
        TransferJoinedWith(world, target, rebind.OldMember, rebind.NewMember);
        players.Logins.Forget(rebind.OldMember);

        if (newSeat is not null)
        {
            if (oldSeat is not null) RetireSeat(oldSeat);

            var previous = newSeat.Faction;
            bool unconfirmed = PrepareSeatMove(world, newSeat);
            players.ReplaceBinding(rebind.OldMember, rebind.NewMember, target);
            MoveSeatToFaction(world, population, data, newSeat, target, previous, unconfirmed, rebind.DropNew);
            return;
        }

        var oldNewFaction = players.FactionOfPlayer(rebind.NewMember);
        players.ReplaceBinding(rebind.OldMember, rebind.NewMember, target);
        if (oldSeat is not null) oldSeat.PlayerId = rebind.NewMember;
        if (rebind.DropNew && oldNewFaction is not null) DropAbandonedSoloClan(world, data, oldNewFaction);
    }

    /// <summary>
    /// Adds or moves <see cref="OperatorAddMemberCommand.Member"/> into the faction <see cref="OperatorAddMemberCommand.FactionId"/>, even when
    /// other members of that faction are currently online.
    /// </summary>
    static void AddMember(World world, PopulationSystem population, PopulationData data, OperatorAddMemberCommand add)
    {
        var players = world.Players;
        if (players.Of(data.Relations.IndexOf(add.FactionId)) is not { Exists: true, Dissolved: false } target) return;

        var seat = players.Seats.FirstOrDefault(s => !s.Retired && s.Id > 0 && s.PlayerId == add.Member);
        if (seat?.Faction == target || players.FactionOfPlayer(add.Member) == target) return;

        if (seat is null)
        {
            players.Rebind(add.Member, target);
            return;
        }

        var previous = seat.Faction;
        bool unconfirmed = PrepareSeatMove(world, seat);
        MoveSeatToFaction(world, population, data, seat, target, previous, unconfirmed, dropPrevious: false);
    }

    /// <summary>
    /// Prepares <paramref name="seat"/> to leave its current faction: removes any unconfirmed character-creation starters, otherwise returns held
    /// items, closes open windows and clears <see cref="CharacterCold.JoinedWith"/> on the old faction. Returns true when unconfirmed creation was
    /// cleared.
    /// </summary>
    static bool PrepareSeatMove(World world, PlayerSeat seat)
    {
        if (!seat.Starter.IsNone || seat.CreationMembers is { Length: > 0 })
        {
            CharacterId[] members = seat.CreationMembers is { Length: > 0 } list ? list : [seat.Starter];
            Bodies.Deaths.Remove(world, members);
            foreach (var squad in SquadManagement.PlayerSquads(world, seat.Faction).ToList())
            {
                if (squad.Members.All(m => !world.Characters.TryResolveNext(m, out _))) world.Squads.Remove(squad.Id);
            }

            seat.Starter = CharacterId.None;
            seat.CreationMembers = null;
            return true;
        }

        world.SystemOf<PlayerSystem>()?.ReturnHeldItem(world, seat);
        world.CloseInventories(seat);
        ClanMembership.ForgetJoinedWith(world, seat);
        return false;
    }

    /// <summary>
    /// Completes moving <paramref name="seat"/> onto <paramref name="target"/>, cleaning up <paramref name="previous"/> when requested or empty,
    /// waking sleepers, returning departed characters and posting a join notice.
    /// </summary>
    static void MoveSeatToFaction(World world, PopulationSystem population, PopulationData data, PlayerSeat seat, PlayerFaction target,
        PlayerFaction previous, bool unconfirmed, bool dropPrevious)
    {
        world.Players.MoveSeat(seat, target);
        if (dropPrevious) DropAbandonedSoloClan(world, data, previous);
        else if (unconfirmed) DissolveIfEmpty(world, data, previous);

        SquadManagement.SelectLeader(world, seat);
        population.WakeSleepers(world, target);
        world.Departures.Return(world);
        world.Post(target, Loc.Tr("{1} joined {2}.", seat.Name, ClanMembership.FactionLabel(data, target)));
    }

    /// <summary>
    /// Retires an away seat whose identity was transferred to another seat so it no longer appears in player or faction rosters.
    /// </summary>
    static void RetireSeat(PlayerSeat seat)
    {
        seat.PlayerId = null;
        seat.PlayerName = null;
        seat.Selection.Clear();
        seat.Away = true;
        seat.Retired = true;
    }

    /// <summary>
    /// Moves <see cref="CharacterCold.JoinedWith"/> tags in <paramref name="faction"/> from <paramref name="oldMember"/> to
    /// <paramref name="newMember"/>, including departed characters held out of the world.
    /// </summary>
    static void TransferJoinedWith(World world, PlayerFaction faction, string oldMember, string newMember)
    {
        var table = world.Characters;
        foreach (int slot in table.Slots(ColdColumn.Player))
        {
            if (table.IsKept(slot) && table.Cold(slot) is { IsPlayer: true } cold && cold.JoinedWith == oldMember && faction.Includes(cold))
                cold.JoinedWith = newMember;
        }
    }

    /// <summary>
    /// Removes all characters and empty squads of an unplayed, non-host clan and dissolves it silently.
    /// </summary>
    static void DropAbandonedSoloClan(World world, PopulationData data, PlayerFaction faction)
    {
        if (faction == world.Players.Factions[0] || faction.Dissolved) return;
        if (world.Players.SeatsOf(faction) > 0 || world.Players.Bindings.Any(b => b.Faction == faction)) return;

        var table = world.Characters;
        var members = new List<CharacterId>();
        foreach (int slot in table.Slots(ColdColumn.Player))
        {
            if (table.IsKept(slot) && table.Cold(slot) is { IsPlayer: true } cold && cold.Faction == faction.Index)
                members.Add(table.IdOf(slot));
        }

        if (members.Count > 0) Bodies.Deaths.Remove(world, members);
        foreach (var squad in SquadManagement.PlayerSquads(world, faction).ToList())
        {
            if (squad.Members.All(m => !table.TryResolveNext(m, out _))) world.Squads.Remove(squad.Id);
        }

        ClanDissolution.DissolveSilently(world, data, faction);
    }

    /// <summary>
    /// Silently dissolves <paramref name="faction"/> when it is a non-host clan with no remaining seats, bindings, characters or buildings.
    /// </summary>
    static void DissolveIfEmpty(World world, PopulationData data, PlayerFaction faction)
    {
        if (faction == world.Players.Factions[0] || faction.Dissolved) return;
        if (world.Players.SeatsOf(faction) > 0 || world.Players.Bindings.Any(b => b.Faction == faction)) return;
        if (HasAnyFactionCharacter(world.Characters, faction.Index) || HasAnyFactionBuilding(world, faction.Index)) return;

        ClanDissolution.DissolveSilently(world, data, faction);
    }

    /// <summary>
    /// The start the game was begun with (<see cref="PlayerRoster.StartId"/>), which new and restarted clans take; the Wanderer start when it is not
    /// known or the game data lacks it.
    /// </summary>
    static NewGameStart? GameStart(PopulationData data, PlayerRoster players) => StartOf(data, players.StartId) ?? StartOf(data, null);

    /// <summary>
    /// The game start named by record id or name <paramref name="id"/> (null: the Wanderer start), or null when the game data has none.
    /// </summary>
    static NewGameStart? StartOf(PopulationData data, string? id) =>
        NewGameStart.Find(NewGameStart.LoadAll(data.Db), id ?? NewGameStart.DefaultName);

    /// <summary>
    /// Sets the treaty between the two human factions <paramref name="treaty"/> names by record id (nothing for one that is not human), announcing
    /// server-wide when a war starts.
    /// </summary>
    static void SetTreaty(World world, PopulationData data, TreatyCommand treaty)
    {
        var relations = data.Relations;
        int a = relations.IndexOf(treaty.A);
        int b = relations.IndexOf(treaty.B);
        bool wasWar = a >= 0 && b >= 0 && relations.Treaty(a, b) == Data.Gameplay.FactionTreaty.War;
        relations.SetTreaty(a, b, treaty.Treaty);

        if (!wasWar && treaty.Treaty == Data.Gameplay.FactionTreaty.War && a >= 0 && b >= 0 && a != b
            && world.Players.Of(a) is { Exists: true } fa && world.Players.Of(b) is { Exists: true } fb)
        {
            world.Announce(Loc.Tr("{1} and {2} are now at war.", ClanMembership.FactionLabel(data, fa), ClanMembership.FactionLabel(data, fb)));
        }
    }
}
