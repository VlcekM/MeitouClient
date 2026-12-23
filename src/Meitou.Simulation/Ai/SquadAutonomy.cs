using Meitou.Data.Gameplay.Ai;
using Meitou.Data.World;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Ai;

/// <summary>
/// Lets the AI run a player's squad, or takes it back (<see cref="Squad.Autonomous"/>, docs/simulation.md "Autonomous player squads"). Turning it
/// off drops the squad's packages and its members' minds; a squad that is not the player's is left alone. <paramref name="Independent"/> (only with
/// <paramref name="On"/>): the player does not lead it (<see cref="Squad.Independent"/>), refused for the last squad the player leads; on without it
/// leads it again. <paramref name="Owner"/>: the code mod that sets it (its manifest id, <see cref="Squad.AutonomyOwner"/>), kept while it is on; a
/// load without that mod running gives the squad back to the player (<see cref="SquadAutonomy.DropUnowned"/>). Meitou only: the original's AI
/// plans for no player squad.
/// </summary>
public sealed record SetSquadAutonomy(int SquadId, bool On, bool Independent = false, string? Owner = null) : SimCommand;

/// <summary>
/// Gives a player's squad its home (<see cref="Squad.AssignedHome"/>): a town building's <see cref="TownBuilding.Key"/> or a player-built
/// building's id (<see cref="BuildSite.Id"/>); null: none. A town building also makes its town the squad's (<see cref="Blackboard.Town"/>), a
/// player-built one in an outpost of the squad's faction that outpost (<see cref="Blackboard.Outpost"/>).
/// </summary>
public sealed record SetSquadHome(int SquadId, string? Building) : SimCommand;

/// <summary>
/// Gives a player's squad its work building (<see cref="Squad.AssignedWork"/>): a workplace's <see cref="TownBuilding.Key"/> (a town building's
/// key or an outpost machine's site id); null: none, its workers pick in their work town again. While the squad is autonomous its workers on
/// 189 / 190 work there (while it has a free operator slot, and for 189 while it can really work), whatever its home.
/// </summary>
public sealed record SetSquadWork(int SquadId, string? Building) : SimCommand;

/// <summary>
/// How a player's squad goes about the AI's work (<see cref="Squad.Conduct"/>); more may come.
/// </summary>
[Flags]
public enum SquadConduct
{
    /// <summary>
    /// The game's ways.
    /// </summary>
    None = 0,

    /// <summary>
    /// Its gate guard (180 Man the gate) and the guards at the gate's posts stand on the town's side of the gate (the side the game keeps for a gate
    /// the player built).
    /// </summary>
    GateInside = 1,

    /// <summary>
    /// A door or gate one of its members opened on a walk is closed once the member is through it and nobody else stands at it.
    /// </summary>
    CloseDoors = 2,

    /// <summary>
    /// Every flag known.
    /// </summary>
    All = GateInside | CloseDoors,
}

/// <summary>
/// Sets a player's squad's <see cref="Squad.Conduct"/> (unknown bits are dropped).
/// </summary>
public sealed record SetSquadConduct(int SquadId, SquadConduct Conduct) : SimCommand;

/// <summary>
/// The player's squads the AI runs (docs/simulation.md "Autonomous player squads"): the switch and home commands, the home's building, and the
/// player's places the AI keeps to. A member of such a squad keeps its player-faction mind (<see cref="AiMind.PlayerSide"/>) and runs the one
/// chooser on the ordinary route; only its role list is its squad's package's (<see cref="AiSystem.PlayerSideRoles"/>), so orders, jobs and every
/// goal reach it at their rungs as the original's chooser orders them (docs/game/ai-tasks.md "Precedence").
/// </summary>
public sealed class SquadAutonomy(PopulationData data)
{
    #region Commands

    /// <summary>
    /// Applies a switch or home command; false for any other command. <paramref name="squad"/> is the player's squad it named (null: none).
    /// </summary>
    public bool Apply(World world, SimCommand command, out Squad? squad)
    {
        squad = null;
        switch (command)
        {
            case SetSquadAutonomy a:
                squad = PlayerSquad(world, command, a.SquadId);
                if (squad is not null) Switch(world, squad, a.On, a.Independent, a.Owner);
                return true;
            case SetSquadHome h:
                squad = PlayerSquad(world, command, h.SquadId);
                if (squad is not null) GiveHome(world, squad, h.Building);
                return true;
            case SetSquadWork w:
                squad = PlayerSquad(world, command, w.SquadId);
                if (squad is not null) squad.AssignedWork = string.IsNullOrEmpty(w.Building) ? null : w.Building;
                return true;
            case SetSquadConduct c:
                squad = PlayerSquad(world, command, c.SquadId);
                if (squad is not null) squad.Conduct = c.Conduct & SquadConduct.All;
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// The squad with id <paramref name="id"/> (not the squad of the dead) of the faction the seat that gave <paramref name="command"/> plays (the
    /// game data's player faction for a seat 0 before a game starts); null when there is none.
    /// </summary>
    Squad? PlayerSquad(World world, SimCommand command, int id)
    {
        if (world.Players.SeatOf(command) is not { } seat) return null;

        int faction = seat.Faction.Exists ? seat.Faction.Index : data.PlayerFaction;
        return world.Squads.Find(id) is { Dead: false } squad && faction >= 0 && squad.Faction == faction ? squad : null;
    }

    /// <summary>
    /// Turns the squad's autonomy on or off, and its independence with it (never for the last squad its faction leads; the selection's upkeep drops
    /// an independent squad's members and shows another squad); on notes the mod that names itself (one that names none, or an empty id, keeps the
    /// noted one), off forgets it and drops the squad's board and its saved AI. Either way the members' minds go (<see cref="Release"/>): the next
    /// schedule step gives them fresh ones, with or without the package's roles. A squad that becomes independent leaves its orders
    /// (<see cref="DropOrders"/>).
    /// </summary>
    static void Switch(World world, Squad squad, bool on, bool independent, string? owner)
    {
        bool led = !squad.Independent;
        squad.Independent = on && independent && world.Players.Of(squad.Faction) is { } faction
            && SquadManagement.LedSquads(world, faction).Any(s => s != squad);
        string? kept = owner is { Length: > 0 } ? owner : squad.AutonomyOwner;
        squad.AutonomyOwner = on ? kept : null;
        if (led && squad.Independent) DropOrders(world, squad);
        if (squad.Autonomous == on) return;

        squad.Autonomous = on;
        DropMinds(world, squad);
        if (on) return;

        // The town it is in and its hour stay with the squad (the original's platoon keeps its one blackboard).
        if (squad.Ai is { } board) (squad.StayTown, squad.StaySince) = (board.InTown, board.InTownSince);
        squad.Ai = null;
        squad.SavedAi = null;
    }

    /// <summary>
    /// Gives back to the player every squad a code mod made autonomous whose mod is not running now (<paramref name="running"/>: whether a mod id
    /// runs): it is switched off (its independence, board, saved AI and members' minds go) and loses its home too. Between ticks after a load,
    /// before the first. Returns how many.
    /// </summary>
    public static int DropUnowned(World world, Func<string, bool> running)
    {
        int dropped = 0;
        foreach (var squad in world.Squads.All)
        {
            if (squad.AutonomyOwner is not { } owner || running(owner)) continue;

            Switch(world, squad, false, false, null);
            squad.AssignedHome = null;
            squad.AssignedWork = null;
            squad.Conduct = SquadConduct.None;
            dropped++;
        }

        return dropped;
    }

    /// <summary>
    /// Notes the squad's home and, when its board is made, moves it there.
    /// </summary>
    void GiveHome(World world, Squad squad, string? building)
    {
        squad.AssignedHome = string.IsNullOrEmpty(building) ? null : building;
        if (squad.Ai is { } board) Settle(world, squad, board);
    }

    #endregion

    #region Minds

    /// <summary>
    /// The members leave the orders given them while the player led the squad, as by the stop key (<see cref="PlayerOrders.Stop"/>): nobody can
    /// select them to end one any more, and a Rest or Bodyguard order never ends by itself. One lying in a bed lies on, for its next mind to get up.
    /// </summary>
    static void DropOrders(World world, Squad squad)
    {
        var table = world.Characters;
        foreach (var id in squad.Members)
        {
            if (!table.TryResolveNext(id, out int slot) || table.Cold(slot) is not { } cold) continue;
            // A loaded order waits in the saved orders, then in the second list, not in the queue.
            bool ordered = cold.OrderQueue.Count > 0 || cold.SecondList.Count > 0 || cold.SavedOrders is not null;
            if (!ordered && cold.FollowOrder == CharacterId.None) continue;

            if (cold.InSomething != Locks.HeldState.Bed)
            {
                PlayerOrders.Stop(world, slot, cold);
                continue;
            }

            PlayerOrders.Wipe(cold);
            cold.FollowOrder = CharacterId.None;
        }
    }

    /// <summary>
    /// The player-faction minds of the squad's members go (<see cref="Release"/>): its autonomy was switched.
    /// </summary>
    static void DropMinds(World world, Squad squad)
    {
        var table = world.Characters;
        foreach (var id in squad.Members)
        {
            if (!table.TryResolveNext(id, out int slot) || table.Cold(slot) is not { Ai.PlayerSide: true } cold) continue;

            Release(world, slot, cold);
        }
    }

    /// <summary>
    /// Takes a character's mind away; a task the AI started for it ends (it stands, and its next mind's chooser decides it again), but one lying in
    /// a bed lies on.
    /// </summary>
    static void Release(World world, int slot, CharacterCold cold)
    {
        var mind = cold.Ai!;
        var task = (CharacterTask)world.Characters.Next[slot].Task;
        bool own = cold.Running is { } run && run.Runs(task) && (mind.Owns(run) || AiSystem.OwnsFight(cold, mind));
        cold.Ai = null;
        if (own && cold.InSomething != Locks.HeldState.Bed) TaskStart.End(world, slot, TaskEnd.Stopped);
    }

    /// <summary>
    /// Whether another start has taken a player character's task since the think started its walk (an order, a job): what ended since is then not
    /// that walk.
    /// </summary>
    internal static bool WalkTaken(CharacterCold cold, AiMind mind) => mind.Player && (cold.Running is not { } run || !mind.Owns(run));

    /// <summary>
    /// Whether a character keeps to the player's locked doors (<see cref="Locks.LockSystem"/>: it has no way through one, and opens or unlocks
    /// none): a member of an autonomous squad whose town is an outpost (<see cref="Blackboard.Outpost"/>) on a task the AI started for it
    /// (<see cref="AiMind.Owns"/>). An order or a job of the player's still goes through as the player's characters do. <b>Engine choice</b>
    /// (Meitou only): the AI never undoes a lock the player set on the outpost it lives in.
    /// </summary>
    internal static bool KeepsPlayerLocks(CharacterCold cold) =>
        cold.Ai is { Player: true, Squad: { Autonomous: true, Ai.Outpost: > 0 } } mind && cold.Running is { } run && mind.Owns(run);

    /// <summary>
    /// Whether a sitter's seat gives way to the player's characters: a member of an autonomous squad whose town is an outpost, sitting by its
    /// package (<see cref="AiMind.SitClip"/>). The player's Use order and Sit job do not count it as using the chair, and it gets up once one of
    /// them sits there (<see cref="TownPlaceClaims.TakenByOrder"/>). <b>Engine choice</b> (Meitou only): the player's own furniture is the
    /// player's first.
    /// </summary>
    internal static bool YieldsSeat(AiMind mind) => mind.Player && mind.Squad is { Autonomous: true, Ai.Outpost: > 0 };

    /// <summary>
    /// The think started a task for a player character: its tick and row are kept, so the task counts as the AI's own (<see cref="AiMind.Owns"/>).
    /// The character's own slot.
    /// </summary>
    internal static void Stamp(World world, int slot)
    {
        if (world.Characters.Cold(slot) is { Ai: { Player: true } mind, Running: { } run }) (mind.OwnTick, mind.OwnRow) = (run.Tick, run.Row);
    }

    #endregion

    #region Homes

    /// <summary>
    /// The buildings made for the player-built homes, by site id: one object per home, as the boards hold their homes by reference. Derived from
    /// the sites, not hashed.
    /// </summary>
    readonly Dictionary<string, TownBuilding> _built = new(StringComparer.Ordinal);

    /// <summary>
    /// Puts the squad's assigned home on its board: its own home, the home in use unless a package moved that, and its town (a town building's
    /// site, or the squad's own outpost a player-built home stands in); the members think again. A home that no longer exists is forgotten; a
    /// player-built one not complete counts as none until it is. Nothing when unchanged.
    /// </summary>
    public void Settle(World world, Squad squad, Blackboard board)
    {
        var (home, town, outpost) = Resolve(world, squad);
        if (ReferenceEquals(board.OwnHome, home) && board.Town == town && board.Outpost == outpost) return;

        var old = board.OwnHome;
        board.OwnHome = home;
        if (ReferenceEquals(board.Home, old)) board.Home = home;

        board.Town = town;
        board.Outpost = outpost;
        board.GateHome = null;
        board.Touch();
        Rethink(world, squad);
    }

    /// <summary>
    /// The package step's look at an autonomous squad's home: a player-built one may have been finished, ruined or removed since.
    /// </summary>
    public void Refresh(World world, Squad squad, Blackboard board)
    {
        if (squad.AssignedHome is null && board.OwnHome is null) return;
        if (board.OwnHome is null or { RuntimeKey: not null }) Settle(world, squad, board);
    }

    /// <summary>
    /// The members' minds try the home's spots again and think at the next tick.
    /// </summary>
    static void Rethink(World world, Squad squad)
    {
        foreach (var id in squad.Members)
        {
            if (!world.Characters.TryResolveNext(id, out int slot) || world.Characters.Cold(slot)?.Ai is not { } mind) continue;

            mind.HomeUnreachable = false;
            mind.Replan = true;
        }
    }

    /// <summary>
    /// The building and town (a site index; -1: none) of the squad's assigned home, and the outpost (a player town's number; 0: none) a
    /// player-built home stands in (<see cref="OutpostOf"/>): a key with a zone is a town building's, any other a player-built building's id. An id
    /// or key nothing answers to is forgotten.
    /// </summary>
    (TownBuilding? Home, int Town, int Outpost) Resolve(World world, Squad squad)
    {
        if (squad.AssignedHome is not { } key) return (null, -1, 0);

        int colon = key.IndexOf(':');
        if (colon >= 0)
        {
            var (placed, town) = TownBuildingOf(key, colon);
            if (placed is null) squad.AssignedHome = null;

            return (placed, town, 0);
        }

        if (world.Buildings.Find(key) is not { } site) squad.AssignedHome = null;
        else if (site.Complete) return (Built(site), -1, OutpostOf(world, squad, site));

        return (null, -1, 0);
    }

    /// <summary>
    /// The number of the outpost <paramref name="site"/> belongs to (<see cref="Construction.TownLookup.PlayerTownOf"/>, as the outpost's radius
    /// refit counts it) when the squad's faction owns it: the squad's town; 0 for a building outside any outpost or in another faction's.
    /// </summary>
    static int OutpostOf(World world, Squad squad, BuildSite site) =>
        Construction.TownLookup.PlayerTownOf(world, site) is { } town && town.Owner == squad.Faction ? town.Number : 0;

    /// <summary>
    /// The town building with run-time name <paramref name="key"/> (its instance id starts after <paramref name="colon"/>) and its town's site.
    /// </summary>
    (TownBuilding? Home, int Town) TownBuildingOf(string key, int colon)
    {
        var instance = key.AsSpan(colon + 1);
        for (int s = 0; s < data.Sites.Count; s++)
        {
            foreach (var b in data.Sites[s].Buildings)
                if (instance.SequenceEqual(b.InstanceId) && b.Key == key) return (b, s);
        }

        return (null, -1);
    }

    /// <summary>
    /// A player-built building as a home: its place and facing, known by its id (<see cref="TownBuilding.RuntimeKey"/>, as its doors and beds
    /// know it), with no spots of its own (its beds are buildings placed in it, <see cref="HomeBed"/>; it has no nodes).
    /// </summary>
    TownBuilding Built(BuildSite site)
    {
        if (_built.TryGetValue(site.Id, out var known)) return known;

        return _built[site.Id] = BuiltHome(site);
    }

    /// <summary>
    /// The common home representation of a player-built site for player and NPC squads.
    /// </summary>
    internal static TownBuilding BuiltHome(BuildSite site)
    {
        float yaw = TownBuildings.YawOf(site.Rotation);
        return new TownBuilding(site.Id, site.Record, site.Name, site.Position, yaw, false, false, [])
        {
            RuntimeKey = site.Id,
            Zone = site.Zone,
            HasInterior = true,
        };
    }

    /// <summary>
    /// The bed a player character takes in a home without bed spots of its own (a player-built building, a town house furnished by the player):
    /// the complete beds placed in it (<see cref="BuildSite.Parent"/>) in creation order, one per member; null for an NPC, or for a member past
    /// its beds or one whose bed a bed filter refuses it (<see cref="Locks.IBedFilter"/>, the sleeper in <paramref name="slot"/>; the bed search
    /// stands in, <see cref="Locks.FixtureRegistry.FindBed"/>).
    /// </summary>
    internal static Locks.Fixture? HomeBed(World world, TownBuilding home, AiMind mind, int slot)
    {
        if (!mind.Player) return null;

        string id = home.Key;
        int left = mind.MemberIndex;
        foreach (var site in world.Buildings.All)
        {
            if (site.Parent != id || !site.Complete || world.Fixtures.Find(site.Id + "@bed0") is not { Kind: Locks.FixtureKind.Bed } bed) continue;
            if (left-- == 0)
                return world.BedFilters.Pass(world, slot, bed, true) && Locks.FixtureRegistry.CanUseBed(world, slot, bed) ? bed : null;
        }

        return null;
    }

    #endregion
}
