using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Factions;

/// <summary>
/// A change to the player's squads (docs/game/ui-screens.md "Squads tab"), applied by <see cref="SquadManagement"/>.
/// </summary>
public abstract record SquadCommand : SimCommand;

/// <summary>
/// NEW SQUAD: an empty squad of the player's faction at <paramref name="At"/> (the camera's focus).
/// </summary>
public sealed record NewSquadCommand(Vector3 At) : SquadCommand;

/// <summary>
/// A squad box's name was edited (at most <see cref="SquadManagement.NameLength"/> characters).
/// </summary>
public sealed record RenameSquadCommand(int Squad, string Name) : SquadCommand;

/// <summary>
/// Sets a player squad's formation (docs/game/formations.md): its <paramref name="Shape"/> and whether its leader walks ahead
/// (<paramref name="LeaderAhead"/>; the Squads tab, Advanced squad formations), and the gap between bodies its last formation drag gave it
/// (<paramref name="Gap"/>, clamped to 0..<see cref="Movement.Formations.SquadSpacing.MaxGap"/>; Formation drag). Null leaves that part. Applied at
/// once while paused. <b>Engine</b>, not in the original.
/// </summary>
public sealed record SquadShapeCommand(int Squad, Movement.Formations.FormationShape? Shape = null, bool? LeaderAhead = null, float? Gap = null)
    : SquadCommand;

/// <summary>
/// DELETE: removes an empty squad that is not the player's last.
/// </summary>
public sealed record RemoveSquadCommand(int Squad) : SquadCommand;

/// <summary>
/// A portrait dropped on a squad box: the character goes into <paramref name="Squad"/> at <paramref name="Index"/> (-1: the end). With
/// <paramref name="Swap"/> (Shift held) and a member at <paramref name="Index"/>, the two change places instead.
/// </summary>
public sealed record MoveToSquadCommand(CharacterId Character, int Squad, int Index = -1, bool Swap = false) : SquadCommand;

/// <summary>
/// A squad box dropped in the squads list: the squad takes place <paramref name="Index"/> in the order (-1: the end).
/// </summary>
public sealed record ReorderSquadCommand(int Squad, int Index) : SquadCommand;

/// <summary>
/// The squad bar shows <paramref name="Squad"/> (a squad tab); -1 is the original's change_squad (Tab): the next squad in order that has members.
/// </summary>
public sealed record ActiveSquadCommand(int Squad) : SquadCommand;

/// <summary>
/// A portrait dropped on DRAG HERE TO DISMISS and confirmed: the character leaves the player's faction.
/// </summary>
public sealed record DismissCommand(CharacterId Character) : SquadCommand;

/// <summary>
/// Founds a clan, a human faction beyond the game data's (<see cref="Clans"/>; <b>Engine</b>), known as <paramref name="Id"/> and named
/// <paramref name="Name"/>; the giving seat's faction's <paramref name="Characters"/> (none: its selection) leave for a squad of the clan. Nothing
/// is founded when none of them can leave.
/// </summary>
public sealed record FoundClanCommand(string Id, string Name, IReadOnlyList<CharacterId> Characters) : SquadCommand;

/// <summary>
/// A code mod keeps a squad of the player's faction out of the faction size count (<paramref name="On"/>) or counts it again
/// (<see cref="Squad.Uncounted"/>). <paramref name="Owner"/>: the mod's manifest id, so a load without the mod counts the squad again (one that
/// names none keeps the noted one). Meitou only.
/// </summary>
public sealed record SetSquadUncounted(int Squad, bool On, string? Owner = null) : SquadCommand;

/// <summary>
/// A code mod gives a squad of the player's faction its own squad AI options (<paramref name="Options"/>: the flags its members follow in place of
/// the player's faction-wide ones, sit, sleep, ditch, heal, help, rescue, feed and shoot first among them), or null to follow the player's again
/// (<see cref="Squad.OwnOptions"/>). <paramref name="Owner"/>: the mod's manifest id, so a load without the mod gives the squad the player's options
/// again (one that names none keeps the noted one). Meitou only.
/// </summary>
public sealed record SetSquadOptions(int Squad, Player.SquadAi? Options, string? Owner = null) : SquadCommand;

/// <summary>
/// A code mod gives a squad of the player's faction its own purse (<paramref name="Own"/>, <see cref="Squad.OwnPurse"/>) or ends it, pouring what
/// is left into the player's money. <paramref name="Owner"/>: the mod's manifest id, so a load without the mod ends it the same way (one that
/// names none keeps the noted one). Meitou only.
/// </summary>
public sealed record SetSquadPurse(int Squad, bool Own, string? Owner = null) : SquadCommand;

/// <summary>
/// A code mod puts a squad of the player's faction to sleep (<paramref name="On"/>, <see cref="Squad.Dormant"/>) or wakes it.
/// <paramref name="Owner"/>: the mod's manifest id, so a load without the mod wakes it (one that names none keeps the noted one). Meitou only.
/// </summary>
public sealed record SetSquadDormant(int Squad, bool On, string? Owner = null) : SquadCommand;

/// <summary>
/// The player's squads (docs/game/ui-screens.md "Squads tab", from the original's <c>SquadManagementScreen</c>): their order, the active squad, and
/// the squad screen's commands with the original's limits and refusals (CONSTANTS <c>max squads</c>, <c>max squad size</c>, <c>max faction size</c>).
/// A player squad's first member leads it.
/// </summary>
public static class SquadManagement
{
    /// <summary>
    /// The squad name box's limit (<c>setMaxTextLength(0x20)</c>, <b>Observed</b>).
    /// </summary>
    public const int NameLength = 32;
    /// <summary>
    /// The faction a dismissed character joins (<c>1233-gamedata.base</c>, Tech Hunters), else <c>nofac</c>; and the squad template of its new squad
    /// ("Wandering Squad").
    /// </summary>
    public const string DismissFaction = "1233-gamedata.base", DismissFallbackFaction = "nofac", DismissTemplate = "5006-squad.mod";

    /// <summary>
    /// The record name of the player faction's squad of the dead (<c>FUN_1407f4960</c>; <see cref="Squad.Dead"/>).
    /// </summary>
    public const string DeadSquadName = "__DEAD_SQUAD__";

    /// <summary>
    /// The player's own squads in order: of the player's faction, not a platoon's active half and not the squad of the dead.
    /// </summary>
    public static List<Squad> PlayerSquads(World world) => PlayerSquads(world, world.Players.Factions[0]);

    /// <summary>
    /// <see cref="PlayerSquads(World)"/> of the human faction <paramref name="faction"/>.
    /// </summary>
    public static List<Squad> PlayerSquads(World world, PlayerFaction faction)
    {
        var list = new List<Squad>();
        if (!faction.Exists) return list;
        foreach (var s in world.Squads.All)
            if (Mine(faction, s)) list.Add(s);
        InOrder(list);
        return list;
    }

    /// <summary>
    /// Fills <paramref name="lists"/> (by human faction index, each list empty) with <see cref="PlayerSquads(World, PlayerFaction)"/> of the faction
    /// of each index, from one pass over the world's squads where asking each faction alone walks them all for every faction: each squad a faction
    /// may own (<see cref="OwnKind"/>) into its faction's list in the world's order, then each list put <see cref="InOrder"/>.
    /// </summary>
    internal static void SortOut(World world, Dictionary<int, List<Squad>> lists)
    {
        foreach (var squad in world.Squads.All)
        {
            if (OwnKind(squad) && lists.TryGetValue(squad.Faction, out var list)) list.Add(squad);
        }

        foreach (var list in lists.Values) InOrder(list);
    }

    /// <summary>
    /// Puts squads in the player's order: by their place in it, then by id.
    /// </summary>
    internal static void InOrder(List<Squad> squads) =>
        squads.Sort(static (a, b) => a.Index != b.Index ? a.Index.CompareTo(b.Index) : a.Id.CompareTo(b.Id));

    /// <summary>
    /// The player's squads the player leads, in order (<see cref="PlayerSquads"/> without the <see cref="Squad.Independent"/> ones): the squad tabs,
    /// the squads screen, Tab and the squad commands, and what <c>max squads</c> counts.
    /// </summary>
    public static List<Squad> LedSquads(World world) => LedSquads(world, world.Players.Factions[0]);

    /// <summary>
    /// <see cref="LedSquads(World)"/> of the human faction <paramref name="faction"/>.
    /// </summary>
    public static List<Squad> LedSquads(World world, PlayerFaction faction)
    {
        var list = PlayerSquads(world, faction);
        DropIndependent(list);
        return list;
    }

    /// <summary>
    /// How many led squads of <paramref name="faction"/> are <see cref="Squad.InUse"/>: what a player joining it, or characters traded to it, must
    /// find room beside under <c>max squads</c> (Meitou: an empty squad makes way for theirs, <see cref="MakeWay"/>). NEW SQUAD and recruiting
    /// count every led squad, as the original.
    /// </summary>
    internal static int SquadsInUse(World world, PlayerFaction faction) => LedSquads(world, faction).Count(static s => s.InUse);

    /// <summary>
    /// <see cref="LedSquads(World, PlayerFaction)"/> of the factions of <paramref name="seats"/>, by faction index, from one pass over the squads
    /// (<see cref="SortOut"/>).
    /// </summary>
    static Dictionary<int, List<Squad>> LedSquadsOf(World world, List<(PlayerSeat Seat, bool Controlled)> seats)
    {
        var lists = new Dictionary<int, List<Squad>>();
        foreach (var (seat, _) in seats) lists.TryAdd(seat.Faction.Index, []);

        SortOut(world, lists);
        foreach (var list in lists.Values) DropIndependent(list);
        return lists;
    }

    /// <summary>
    /// Takes the squads the player does not lead (<see cref="Squad.Independent"/>) out of <paramref name="squads"/>.
    /// </summary>
    static void DropIndependent(List<Squad> squads) => squads.RemoveAll(static s => s.Independent);

    /// <summary>
    /// The player's characters alive, every one (the dismiss rule's count).
    /// </summary>
    public static int FactionHeads(World world) => FactionHeads(world, world.Players.Factions[0]);

    /// <summary>
    /// <see cref="FactionHeads(World)"/> of the human faction <paramref name="faction"/>.
    /// </summary>
    public static int FactionHeads(World world, PlayerFaction faction)
    {
        int heads = 0;
        foreach (int i in world.Characters.Slots(ColdColumn.Player))
        {
            if (HeadOf(world, i, out _) == faction) heads++;
        }

        return heads;
    }

    /// <summary>
    /// The human faction the living player character in <paramref name="slot"/> is counted for by <see cref="FactionHeads(World, PlayerFaction)"/>
    /// (null: none, not alive, or not a player's); <paramref name="cold"/> is its row.
    /// </summary>
    internal static PlayerFaction? HeadOf(World world, int slot, out CharacterCold? cold)
    {
        var table = world.Characters;
        cold = null;
        if (!table.Next[slot].Alive || table.Cold(slot) is not { IsPlayer: true, DiedTick: < 0 } row) return null;

        cold = row;
        return world.Players.OfCharacter(row);
    }

    /// <summary>
    /// The player's characters alive that CONSTANTS <c>max faction size</c> counts: <see cref="FactionHeads"/> without the members of squads a code
    /// mod keeps out of it (<see cref="Squad.Uncounted"/>; with none, the two are the same).
    /// </summary>
    public static int CappedHeads(World world) => CappedHeads(world, world.Players.Factions[0]);

    /// <summary>
    /// <see cref="CappedHeads(World)"/> of the human faction <paramref name="faction"/>.
    /// </summary>
    public static int CappedHeads(World world, PlayerFaction faction)
    {
        if (world.SeatCensus is { } counted && counted.TryGetValue(faction, out var census)) return census.Capped;

        int heads = 0;
        foreach (int i in world.Characters.Slots(ColdColumn.Player))
        {
            if (HeadOf(world, i, out var cold) != faction) continue;

            if (IsCapped(world, cold!)) heads++;
        }

        return heads;
    }

    /// <summary>
    /// Whether the head <paramref name="cold"/> counts under the faction size cap (its squad is not <see cref="Squad.Uncounted"/>).
    /// </summary>
    internal static bool IsCapped(World world, CharacterCold cold) => world.Squads.Find(cold.SquadId) is not { Uncounted: true };

    /// <summary>
    /// The most characters the human faction <paramref name="faction"/> may hold (what <see cref="CappedHeads(World, PlayerFaction)"/> is held under):
    /// CONSTANTS <c>max faction size</c> (<paramref name="maxFactionSize"/>), or on a server (<see cref="WorldSettings.Server"/>) the server's cap
    /// (<see cref="ServerScaling.CharacterCap(PlayerMode, int)"/>: <see cref="ServerScaling.CoopMaxFactionSize"/> in Co-op, or
    /// <see cref="ServerScaling.CharactersPerPlayer"/> per human member in Clans, offline bound members included).
    /// </summary>
    public static int HeadCap(World world, PlayerFaction faction, int maxFactionSize) =>
        HeadCap(world.Settings.Server, world.Players.Mode, world.Players.HumanMembersOf(faction), maxFactionSize);

    /// <summary>
    /// The head cap of a human faction played by <paramref name="humanSeats"/> human seats under <paramref name="server"/> and
    /// <paramref name="mode"/> (null server: <paramref name="maxFactionSize"/>): the one rule the world holds the faction under and a client's squads
    /// screens show.
    /// </summary>
    public static int HeadCap(ServerScaling? server, PlayerMode mode, int humanSeats, int maxFactionSize) =>
        server is { } rules ? rules.CharacterCap(mode, humanSeats) : maxFactionSize;

    /// <summary>
    /// Legacy overload kept for binary compatibility; uses Clans per-player scaling when <paramref name="server"/> is set.
    /// </summary>
    public static int HeadCap(ServerScaling? server, int seats, int maxFactionSize) =>
        server is { } rules ? rules.CharacterCap(seats) : maxFactionSize;

    /// <summary>
    /// The most members one player squad may hold in <paramref name="world"/>: <see cref="ServerScaling.CoopMaxSquadSize"/> on a server in both Clans
    /// and Co-op modes, else <paramref name="maxSquadSize"/>.
    /// </summary>
    public static int SquadSizeCap(World world, int maxSquadSize) =>
        SquadSizeCap(world.Settings.Server, world.Players.Mode, maxSquadSize);

    /// <summary>
    /// The most members one player squad may hold under <paramref name="server"/>: <see cref="ServerScaling.CoopMaxSquadSize"/> in both Clans and
    /// Co-op modes, else <paramref name="maxSquadSize"/>; <paramref name="mode"/> is kept for API compatibility and does not narrow the server's
    /// limit.
    /// </summary>
    public static int SquadSizeCap(ServerScaling? server, PlayerMode mode, int maxSquadSize)
    {
        _ = mode;
        return server is { } rules ? rules.CoopMaxSquadSize : maxSquadSize;
    }

    /// <summary>
    /// The most squads a player faction may create in <paramref name="world"/>: <see cref="ServerScaling.CoopMaxSquads"/> on a server in both Clans
    /// and Co-op modes, else <paramref name="maxSquads"/>.
    /// </summary>
    public static int MaxSquadsCap(World world, int maxSquads) =>
        MaxSquadsCap(world.Settings.Server, world.Players.Mode, maxSquads);

    /// <summary>
    /// The most squads a player faction may create under <paramref name="server"/>: <see cref="ServerScaling.CoopMaxSquads"/> in both Clans and Co-op
    /// modes, else <paramref name="maxSquads"/>; <paramref name="mode"/> is kept for API compatibility and does not narrow the server's limit.
    /// </summary>
    public static int MaxSquadsCap(ServerScaling? server, PlayerMode mode, int maxSquads)
    {
        _ = mode;
        return server is { } rules ? rules.CoopMaxSquads : maxSquads;
    }

    /// <summary>
    /// A new, empty squad of the player's faction at <paramref name="at"/>, of the SQUAD_TEMPLATE "blank squad" (the original's <c>FUN_1407f4420</c>
    /// with no template; <paramref name="templateId"/>: that template), last in the order and named like the original's platoons, the faction's name
    /// and a number (<c>Nameless_1</c>).
    /// </summary>
    public static Squad NewSquad(World world, GameDatabase db, Vector3 at, string factionName, string? templateId = null) =>
        NewSquad(world, world.Players.Factions[0], db, at, factionName, templateId);

    /// <summary>
    /// <see cref="NewSquad(World, GameDatabase, Vector3, string, string?)"/> for the human faction <paramref name="faction"/>.
    /// </summary>
    public static Squad NewSquad(World world, PlayerFaction faction, GameDatabase db, Vector3 at, string factionName, string? templateId = null)
    {
        return NewSquad(world, faction.Index, db, at, factionName, PlayerSquads(world, faction), templateId);
    }

    /// <summary>
    /// A faction's next group, named and numbered after its existing squads. With no template this makes a blank squad.
    /// </summary>
    internal static Squad NewSquad(World world, int faction, GameDatabase db, Vector3 at, string factionName,
        List<Squad> squads, string? templateId = null)
    {
        var template = templateId is not null ? db.Find(templateId) : BlankSquad(db);
        int n = squads.Count;
        while (squads.Any(s => s.Name == $"{factionName}_{n}")) n++;
        var squad = new Squad
        {
            Id = world.Squads.NextId(),
            TemplateId = template?.StringId ?? "blank squad",
            Name = $"{factionName}_{n}",
            Index = squads.Count == 0 ? 0 : squads[^1].Index + 1,
            Faction = faction,
            Position = at,
            HomeCentre = new Vector2(at.X, at.Z),
            HomeRadius = 100,
        };
        world.Squads.Add(squad);
        return squad;
    }

    /// <summary>
    /// The original fallback for a platoon made without a template.
    /// </summary>
    internal static GameRecord? BlankSquad(GameDatabase? db) => db?.OfType(FcsRecordType.SquadTemplate).FirstOrDefault(r => r.BaseName == "blank squad");

    /// <summary>
    /// Keeps every seat's active squad one of its faction's (<see cref="KeepActive(World, PlayerSeat)"/>).
    /// </summary>
    internal static void KeepActive(World world)
    {
        List<(PlayerSeat Seat, bool Controlled)>? needy = null;
        foreach (var seat in world.Players.Seats)
        {
            if (NeedsActive(world, seat, out bool controlled)) (needy ??= []).Add((seat, controlled));
        }

        if (needy is null) return;

        // The led squads of those seats' factions are sorted out once: picking a seat's active squad changes no squad.
        var led = LedSquadsOf(world, needy);
        foreach (var (seat, controlled) in needy) PickActive(world, seat, led[seat.Faction.Index], controlled);
    }

    /// <summary>
    /// Puts a seat that came to a faction as it stands (a loaded game's clan, a seat joining again) on the faction's active squad, its first member
    /// the one selected; a seat that already selects somebody keeps its selection.
    /// </summary>
    internal static void SelectLeader(World world, PlayerSeat seat)
    {
        KeepActive(world, seat);
        if (seat.Selection.Count > 0 || Own(world, seat.Faction, seat.Squad) is not { Members.Count: > 0 } squad) return;

        seat.Selection.Add(squad.Members[0]);
    }

    /// <summary>
    /// Keeps the seat's active squad one of its faction's with members: when it is gone, or has none, the first in order with members (the squad
    /// tab refresh, <c>FUN_140416140</c>, <b>Verified</b>); when no squad has members the active one stays, or the first when it is gone. Only a
    /// squad the seat's player may control counts (<see cref="PlayerSeat.MayControl"/>, Meitou: docs/simulation.md "Ownership and leadership").
    /// </summary>
    static void KeepActive(World world, PlayerSeat seat)
    {
        if (NeedsActive(world, seat, out bool controlled)) PickActive(world, seat, LedSquads(world, seat.Faction), controlled);
    }

    /// <summary>
    /// Whether <see cref="KeepActive(World, PlayerSeat)"/> must pick the seat's active squad: its faction exists and the active squad is gone, not
    /// the seat's to control or has no members. <paramref name="controlled"/>: whether the seat controls the active squad.
    /// </summary>
    static bool NeedsActive(World world, PlayerSeat seat, out bool controlled)
    {
        controlled = false;
        var faction = seat.Faction;
        if (!faction.Exists) return false;

        var active = Own(world, faction, seat.Squad);
        controlled = active is not null && seat.MayControl(active.Id);
        return !controlled || active!.Members.Count == 0;
    }

    /// <summary>
    /// Puts the seat on the first of its faction's led squads <paramref name="led"/> (in order) it may control that has members, one holding a
    /// character of its player's before the others (<see cref="HoldsOwn"/>); when none has, a controlled active squad stays, else the first it may
    /// control (none: -1). <paramref name="led"/> is only read.
    /// </summary>
    static void PickActive(World world, PlayerSeat seat, List<Squad> led, bool controlled)
    {
        var squads = led.Where(q => seat.MayControl(q.Id)).ToList();
        var next = squads.FirstOrDefault(q => HoldsOwn(world, seat, q)) ?? squads.FirstOrDefault(q => q.Members.Count > 0);
        if (next is not null || !controlled) seat.Squad = (next ?? squads.FirstOrDefault())?.Id ?? -1;
    }

    /// <summary>
    /// Whether <paramref name="squad"/> holds a character that is the seat's player's (<see cref="Clans.ClaimOf"/>), one out of the world until its
    /// player is back too. In a faction several players share, every member may control the first squad, which is mostly another's.
    /// </summary>
    static bool HoldsOwn(World world, PlayerSeat seat, Squad squad)
    {
        var table = world.Characters;
        foreach (var id in squad.Members)
        {
            if (table.TryResolveKept(id, out int slot) && table.Cold(slot) is { DiedTick: < 0 } cold
                && Clans.ClaimOf(seat.Faction, cold) is { } member && member == seat.MemberKey)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Applies a squad command of the seat that gave it, on its faction's squads: new, rename, remove, move to, reorder, make active, dismiss, or a
    /// code mod's squad setting.
    /// </summary>
    internal static void Apply(World world, PopulationData? data, SquadCommand command)
    {
        if (world.Players.SeatOf(command) is not { Faction.Exists: true } seat) return;
        if (!Controls(world, seat, command))
        {
            world.Post(command, Loc.Tr("You do not control that squad."));
            return;
        }

        switch (command)
        {
            case NewSquadCommand create:
                if (data is not null) Create(world, data, seat.Faction, create);
                break;
            case RenameSquadCommand rename:
                if (Own(world, seat.Faction, rename.Squad) is { } named)
                    named.Name = rename.Name.Length > NameLength ? rename.Name[..NameLength] : rename.Name;
                break;
            case SquadShapeCommand shape:
                Reshape(world, seat.Faction, shape);
                break;
            case RemoveSquadCommand remove:
                Remove(world, seat.Faction, remove);
                break;
            case MoveToSquadCommand move:
                Move(world, seat.Faction, data is null ? int.MaxValue : SquadSizeCap(world, data.Bodies.MaxSquadSize), move);
                break;
            case ReorderSquadCommand reorder:
                Reorder(world, seat.Faction, reorder);
                break;
            case ActiveSquadCommand active:
                if (active.Squad < 0) NextSquad(world, seat);
                else if (Own(world, seat.Faction, active.Squad) is { } shown) ShowSquad(world, seat, shown);
                break;
            case DismissCommand dismiss:
                if (data is not null && Clans.CanTake(world.Characters, seat, dismiss.Character))
                    Dismiss(world, seat.Faction, data, dismiss.Character);
                break;
            case FoundClanCommand found:
                if (data is not null) Clans.Found(world, data, seat, found);
                break;
            default:
                ApplyModSetting(world, seat, command);
                break;
        }
    }

    /// <summary>
    /// Whether the seat's player may control every squad <paramref name="command"/> changes (<see cref="PlayerSeat.MayControl"/>): the one it names
    /// and, for a move or a dismissal, the character's own.
    /// </summary>
    static bool Controls(World world, PlayerSeat seat, SquadCommand command) => command switch
    {
        RenameSquadCommand c => seat.MayControl(c.Squad),
        SquadShapeCommand c => seat.MayControl(c.Squad),
        RemoveSquadCommand c => seat.MayControl(c.Squad),
        MoveToSquadCommand c => seat.MayControl(c.Squad) && seat.MayControl(SquadOf(world, c.Character)),
        ReorderSquadCommand c => seat.MayControl(c.Squad),
        ActiveSquadCommand c => c.Squad < 0 || seat.MayControl(c.Squad),
        DismissCommand c => seat.MayControl(SquadOf(world, c.Character)),
        _ => true,
    };

    /// <summary>
    /// The squad of the character <paramref name="id"/>; -1 for none.
    /// </summary>
    internal static int SquadOf(World world, CharacterId id) =>
        world.Characters.TryResolveNext(id, out int slot) && world.Characters.Cold(slot) is { } c ? c.SquadId : -1;

    /// <summary>
    /// A code mod's squad setting (uncounted, own options, own purse, dormant).
    /// </summary>
    static void ApplyModSetting(World world, PlayerSeat seat, SquadCommand command)
    {
        switch (command)
        {
            case SetSquadUncounted uncounted:
                SetUncounted(world, seat, uncounted);
                break;
            case SetSquadOptions options:
                SetOptions(world, seat, options);
                break;
            case SetSquadPurse purse:
                SetPurse(world, seat, purse);
                break;
            case SetSquadDormant dormant:
                SetDormant(world, seat, dormant);
                break;
        }
    }

    /// <summary>
    /// NEW SQUAD: refused at the faction's <c>max squads</c> (the original counts the squad boxes against it, <c>FUN_140491b50</c>).
    /// </summary>
    static void Create(World world, PopulationData data, PlayerFaction faction, NewSquadCommand create)
    {
        if (LedSquads(world, faction).Count >= MaxSquadsCap(world, data.Bodies.MaxSquads))
        {
            world.Post(faction, "Maximum number of squads reached.");
            return;
        }

        NewSquad(world, faction, data.Db, create.At, FactionName(faction, data));
    }

    /// <summary>
    /// Sets a squad's formation: its shape, whether its leader walks ahead and the gap between bodies (null leaves that part).
    /// </summary>
    static void Reshape(World world, PlayerFaction faction, SquadShapeCommand shape)
    {
        if (Own(world, faction, shape.Squad) is not { } shaped) return;

        if (shape.Shape is { } chosen && Enum.IsDefined(chosen)) shaped.Shape = chosen;
        if (shape.LeaderAhead is { } ahead) shaped.LeaderAhead = ahead;
        if (shape.Gap is { } gap && float.IsFinite(gap)) shaped.FormationGap = Math.Clamp(gap, 0, Movement.Formations.SquadSpacing.MaxGap);
    }

    /// <summary>
    /// DELETE (<c>FUN_140491d20</c>): an empty squad only, and never the faction's last.
    /// </summary>
    static void Remove(World world, PlayerFaction faction, RemoveSquadCommand remove)
    {
        if (Own(world, faction, remove.Squad) is not { } doomed) return;

        if (doomed.Members.Count > 0)
        {
            world.Post(faction, "The squad needs to be empty before it can be removed.");
            return;
        }
        if (LedSquads(world, faction).Count == 1)
        {
            world.Post(faction, "You must have at least one squad.");
            return;
        }

        Discard(world, faction, doomed);
    }

    /// <summary>
    /// Removes <paramref name="squad"/> of <paramref name="faction"/> when its last member just went to another faction (Meitou: a clan's squads are
    /// made for the characters that join it and go with them). It stays when it has members, is the faction's last led squad, is one the players do
    /// not lead, or is a code mod's (<see cref="Squad.ModHeld"/>).
    /// </summary>
    internal static void DiscardVacated(World world, PlayerFaction faction, Squad squad)
    {
        if (squad.InUse || Own(world, faction, squad.Id) is null || LedSquads(world, faction).Count == 1) return;

        Discard(world, faction, squad);
    }

    /// <summary>
    /// Removes the first empty squad of <paramref name="faction"/> when the one just made for characters who joined it takes it over its
    /// <c>max squads</c> (Meitou: <see cref="SquadsInUse"/> let them in); nothing when every squad is in use.
    /// </summary>
    internal static void MakeWay(World world, PopulationData data, PlayerFaction faction)
    {
        var squads = LedSquads(world, faction);
        if (squads.Count > MaxSquadsCap(world, data.Bodies.MaxSquads) && squads.Find(static s => !s.InUse) is { } empty) Discard(world, faction, empty);
    }

    /// <summary>
    /// The one way to take an empty squad of a human faction out of the game while the faction lives on; never call <c>world.Squads.Remove</c>
    /// for one directly. The caller has checked that it may go.
    /// </summary>
    static void Discard(World world, PlayerFaction faction, Squad doomed)
    {
        // A shop a code mod gave it leaves its goods on the ground where it was made (it has no members); a purse goes to the faction's money.
        if (Trading.TradeSystem.GiveBack(world, doomed) is > 0 and var dropped)
            world.Post(faction, Loc.Tr("{1} item stack(s) of a closed shop were left on the ground.", dropped));
        EndPurse(world, doomed);
        world.Squads.Remove(doomed.Id);
        world.SystemOf<PopulationSystem>()?.ForgetSquad(doomed.Id);
        Renumber(PlayerSquads(world, faction));
        KeepActive(world);
    }

    /// <summary>
    /// A squad box dropped in the squads list: the squad takes the place in the faction's order.
    /// </summary>
    static void Reorder(World world, PlayerFaction faction, ReorderSquadCommand reorder)
    {
        if (Own(world, faction, reorder.Squad) is not { } moved) return;

        var order = LedSquads(world, faction);
        order.Remove(moved);
        order.Insert(reorder.Index < 0 || reorder.Index > order.Count ? order.Count : reorder.Index, moved);
        Renumber(order);
    }

    /// <summary>
    /// Whether a command naming the mod <paramref name="named"/> may change a squad setting <paramref name="owner"/> holds: one no mod holds, a
    /// command naming no mod, or the holder itself. Another mod's setting is left alone, so mods marking the same squad never undo each other's.
    /// </summary>
    internal static bool MayChange(string? owner, string? named) => owner is null || named is not { Length: > 0 } || named == owner;

    /// <summary>
    /// Whether the seat's squad command may change <paramref name="squad"/>: one of its faction's squads, or any human faction's for seat 0, which
    /// is the world's own and the code mods' seat.
    /// </summary>
    static bool Governs(World world, PlayerSeat seat, Squad squad) =>
        squad.Faction == seat.Faction.Index || seat.Id == 0 && world.Players.IsPlayed(squad.Faction);

    /// <summary>
    /// Sets or clears <see cref="Squad.Uncounted"/> on a squad of the player's faction, noting the mod that set it.
    /// </summary>
    static void SetUncounted(World world, PlayerSeat seat, SetSquadUncounted command)
    {
        if (world.Squads.Find(command.Squad) is not { } squad || !Governs(world, seat, squad)) return;
        if (!MayChange(squad.UncountedOwner, command.Owner)) return;

        squad.Uncounted = command.On;
        if (!command.On) squad.UncountedOwner = null;
        else if (command.Owner is { Length: > 0 } owner) squad.UncountedOwner = owner;
    }

    /// <summary>
    /// Gives a squad of the player's faction its own squad AI options or gives it the player's again, noting the mod that set them.
    /// </summary>
    static void SetOptions(World world, PlayerSeat seat, SetSquadOptions command)
    {
        if (world.Squads.Find(command.Squad) is not { } squad || !Governs(world, seat, squad)) return;
        if (!MayChange(squad.OptionsOwner, command.Owner)) return;

        squad.OwnOptions = command.Options;
        if (command.Options is not null) world.Squads.OwnOptionsSeen = true;
        if (command.Options is null) squad.OptionsOwner = null;
        else if (command.Owner is { Length: > 0 } owner) squad.OptionsOwner = owner;
    }

    /// <summary>
    /// Gives a squad of the player's faction its own purse or ends it (its money into the player's), noting the mod that set it.
    /// </summary>
    static void SetPurse(World world, PlayerSeat seat, SetSquadPurse command)
    {
        if (world.Squads.Find(command.Squad) is not { } squad || !Governs(world, seat, squad)) return;
        if (!MayChange(squad.PurseOwner, command.Owner)) return;

        if (!command.Own)
        {
            EndPurse(world, squad);
            return;
        }

        squad.OwnPurse = true;
        if (command.Owner is { Length: > 0 } owner) squad.PurseOwner = owner;
    }

    /// <summary>
    /// Ends a squad's own purse: what is left goes into its faction's money.
    /// </summary>
    static void EndPurse(World world, Squad squad)
    {
        if (squad.OwnPurse)
        {
            long amount = squad.Money;
            var faction = world.Players.OfOrFirst(squad.Faction);
            faction.Money += amount;
            squad.Money = 0;
            if (amount != 0)
                world.Economy?.Record(world, Trading.EconomyEvent.Cash(world.Tick, Trading.EconomyFlowKind.Transfer,
                    Trading.EconomySource.PurseMerge, Math.Abs(amount), faction.Index, faction.Index));
        }

        squad.OwnPurse = false;
        squad.PurseOwner = null;
    }

    /// <summary>
    /// Ends every squad purse a code mod gave whose mod is not running now (<paramref name="running"/>: whether a mod id runs), pouring each into
    /// the player's money. Between ticks after a load, before the first. Returns how many.
    /// </summary>
    public static int DropUnownedPurses(World world, Func<string, bool> running)
    {
        int dropped = 0;
        foreach (var squad in world.Squads.All)
        {
            if (squad.PurseOwner is not { } owner || running(owner)) continue;

            EndPurse(world, squad);
            dropped++;
        }

        return dropped;
    }

    /// <summary>
    /// Puts a squad of the player's faction to sleep or wakes it, noting the mod that set it.
    /// </summary>
    static void SetDormant(World world, PlayerSeat seat, SetSquadDormant command)
    {
        if (world.Squads.Find(command.Squad) is not { } squad || !Governs(world, seat, squad)) return;
        if (!MayChange(squad.DormantOwner, command.Owner)) return;

        squad.Dormant = command.On;
        if (!command.On) squad.DormantOwner = null;
        else if (command.Owner is { Length: > 0 } owner) squad.DormantOwner = owner;
    }

    /// <summary>
    /// Wakes every squad a code mod put to sleep whose mod is not running now (<paramref name="running"/>: whether a mod id runs). Between ticks
    /// after a load, before the first. Returns how many.
    /// </summary>
    public static int DropUnownedDormant(World world, Func<string, bool> running)
    {
        int dropped = 0;
        foreach (var squad in world.Squads.All)
        {
            if (squad.DormantOwner is not { } owner || running(owner)) continue;

            squad.Dormant = false;
            squad.DormantOwner = null;
            dropped++;
        }

        return dropped;
    }

    /// <summary>
    /// Counts again every squad a code mod kept out of the faction size count whose mod is not running now (<paramref name="running"/>: whether a
    /// mod id runs). Between ticks after a load, before the first. Returns how many.
    /// </summary>
    public static int DropUnownedUncounted(World world, Func<string, bool> running)
    {
        int dropped = 0;
        foreach (var squad in world.Squads.All)
        {
            if (squad.UncountedOwner is not { } owner || running(owner)) continue;

            squad.Uncounted = false;
            squad.UncountedOwner = null;
            dropped++;
        }

        return dropped;
    }

    /// <summary>
    /// Gives the player's squad AI options back to every squad whose own a code mod set when that mod is not running now (<paramref name="running"/>:
    /// whether a mod id runs). Between ticks after a load, before the first. Returns how many.
    /// </summary>
    public static int DropUnownedOptions(World world, Func<string, bool> running)
    {
        int dropped = 0;
        foreach (var squad in world.Squads.All)
        {
            if (squad.OptionsOwner is not { } owner || running(owner)) continue;

            squad.OwnOptions = null;
            squad.OptionsOwner = null;
            dropped++;
        }

        return dropped;
    }

    /// <summary>
    /// The squad of id <paramref name="id"/> that the faction's players lead; null when there is none.
    /// </summary>
    static Squad? Own(World world, PlayerFaction faction, int id) => world.Squads.Find(id) is { Independent: false } s && Mine(faction, s) ? s : null;

    /// <summary>
    /// Whether a squad is the faction's: of its faction, no platoon's and not the squad of the dead.
    /// </summary>
    internal static bool Mine(PlayerFaction faction, Squad s) => s.Faction == faction.Index && OwnKind(s);

    /// <summary>
    /// The one way to test whether <paramref name="squad"/> is a living squad of any active (non-dissolved) human player faction (the host's or a
    /// multiplayer clan); never call <c>PlayerSquads(world).Contains(squad)</c>, which only checks <c>Factions[0]</c> and allocates a list.
    /// </summary>
    internal static bool IsPlayerSquad(World world, Squad squad) =>
        world.Players.Of(squad.Faction) is { Exists: true, Dissolved: false } faction && Mine(faction, squad);

    /// <summary>
    /// Whether a squad is one its faction can own as <see cref="Mine"/> asks, the faction aside: no platoon's and not the squad of the dead.
    /// </summary>
    static bool OwnKind(Squad s) => s.PlatoonId < 0 && !s.Dead;

    /// <summary>
    /// The death handler's player rule (<c>FUN_1407a6200</c>): a character of the player's faction that has died leaves its squad (the next member
    /// leads) for the faction's squad of the dead, made the first time (<c>FUN_1407f4960</c>: the factory with no template, record name
    /// <see cref="DeadSquadName"/>), and its death is posted (<see cref="DeathMessage"/>) when <paramref name="announce"/>. NPC squads keep their dead.
    /// Serial.
    /// </summary>
    internal static void BuryDead(World world, GameDatabase? db, bool announce)
    {
        if (FactionsWithDead(world) is not { } marked) return;

        foreach (var faction in world.Players.Factions)
        {
            if (marked.Contains(faction.Index)) BuryDead(world, db, faction, announce);
        }
    }

    /// <summary>
    /// The indexes of the human factions whose own squads (<see cref="Mine"/>) hold a member to bury (<see cref="ToBury"/>), from one pass over the
    /// dead; null for none, as on most ticks. <see cref="BuryDead(World, GameDatabase?, PlayerFaction, bool)"/> does nothing for any other faction,
    /// and one faction's burial makes nobody in another's squads one to bury (it only moves its own dead into its squad of the dead).
    /// </summary>
    static HashSet<int>? FactionsWithDead(World world)
    {
        HashSet<int>? marked = null;
        var table = world.Characters;
        foreach (int slot in table.AnyBitSlots(ColdColumn.Died, 1))
        {
            if (table.Cold(slot) is not { } cold || world.Squads.Find(cold.SquadId) is not { } squad || !OwnKind(squad)) continue;
            if (marked?.Contains(squad.Faction) == true || world.Players.Of(squad.Faction) is null) continue;

            if (ToBury(table, table.IdOf(slot), squad.Faction, out _) is not null) (marked ??= []).Add(squad.Faction);
        }

        return marked;
    }

    /// <summary>
    /// The row of member <paramref name="id"/> of a squad of human faction <paramref name="faction"/> when it leaves for the squad of the dead: it
    /// resolves (<paramref name="slot"/>), has died, and is a player character or of that faction; else null.
    /// </summary>
    static CharacterCold? ToBury(CharacterTable table, CharacterId id, int faction, out int slot)
    {
        if (!table.TryResolveNext(id, out slot) || table.Cold(slot) is not { DiedTick: >= 0 } cold || !cold.IsPlayer && cold.Faction != faction)
            return null;

        return cold;
    }

    /// <summary>
    /// <see cref="BuryDead(World, GameDatabase?, bool)"/> for one human faction: its characters that died leave for its squad of the dead.
    /// </summary>
    static void BuryDead(World world, GameDatabase? db, PlayerFaction faction, bool announce)
    {
        if (!faction.Exists) return;

        var table = world.Characters;
        Squad? dead = null;
        foreach (var squad in PlayerSquads(world, faction))
        {
            bool moved = false;
            for (int i = squad.Members.Count - 1; i >= 0; i--)
            {
                var id = squad.Members[i];
                if (ToBury(table, id, faction.Index, out int slot) is not { } cold) continue;
                dead ??= DeadSquad(world, faction, db, table.Next[slot].Position);
                squad.Members.RemoveAt(i);
                dead.Members.Add(id);
                cold.SquadId = dead.Id;
                moved = true;
                if (announce) world.Post(faction, DeathMessage(cold, world.ShownName(cold, ShownPlace.Notice)));
            }
            if (moved) Relead(table, squad);
        }
    }

    /// <summary>
    /// Admin resuscitation (Meitou only): moves a revived player character out of its faction's squad of the dead back into a living squad of that
    /// faction (preferring a seat's active squad with room, else the first led or player squad with room, else a new blank squad).
    /// </summary>
    internal static void RestoreFromDeadSquad(World world, PopulationData data, CharacterId id, int slot, CharacterCold cold)
    {
        if (world.Squads.Find(cold.SquadId) is not { Dead: true } deadSquad) return;
        if (world.Players.OfCharacter(cold) is not { Exists: true, Dissolved: false } faction) return;

        var table = world.Characters;
        var target = FindLivingSquad(world, faction, SquadSizeCap(world, data.Bodies.MaxSquadSize))
            ?? NewSquad(world, faction, data.Db, table.Next[slot].Position, FactionName(faction, data));

        deadSquad.Members.Remove(id);
        if (!target.Members.Contains(id)) target.Members.Add(id);
        Join(table, id, target);
        Relead(table, target);
        faction.NobodyLeft = false;

        foreach (var seat in world.Players.Seats)
        {
            if (seat.Faction != faction) continue;
            if (world.Squads.Find(seat.Squad) is not { Dead: false } active || active.Faction != faction.Index)
                seat.Squad = target.Id;
        }
    }

    /// <summary>
    /// Finds a living player squad of <paramref name="faction"/> with fewer than <paramref name="maxSize"/> members: first a seat's active led squad,
    /// then the first led squad, then any player squad of that faction.
    /// </summary>
    static Squad? FindLivingSquad(World world, PlayerFaction faction, int maxSize)
    {
        foreach (var seat in world.Players.Seats)
        {
            if (seat.Faction != faction) continue;
            if (world.Squads.Find(seat.Squad) is { Dead: false, Independent: false } active && Mine(faction, active)
                && active.Members.Count < maxSize)
            {
                return active;
            }
        }

        var squads = PlayerSquads(world, faction);
        return squads.FirstOrDefault(s => !s.Independent && s.Members.Count < maxSize)
            ?? squads.FirstOrDefault(s => s.Members.Count < maxSize);
    }

    /// <summary>
    /// The death handler's message for a character of the player's faction (<c>FUN_1407a6200</c>, docs/game/factions-squads-towns.md "The
    /// player's dead"), chosen by the body as it died: blood loss, else starvation, else plain death; <paramref name="name"/> is its name as shown.
    /// </summary>
    static string DeathMessage(CharacterCold cold, string name)
    {
        if (cold is { Medical: { } medical, Race: { } race })
        {
            float capacity = MedicalState.BloodCapacity(race, cold.Stats?.Strength ?? 50, medical.HasStatsObject, medical.ScaleK, medical.ScaleZ);
            if (medical.Blood <= -capacity) return Loc.Tr("{1} has died from blood loss.", name);
            if (medical.Hunger <= 0) return Loc.Tr("{1} has died from starvation.", name);
        }
        return Loc.Tr("{1} is dead.", name);
    }

    /// <summary>
    /// The faction's squad of the dead, made at <paramref name="at"/> the first time.
    /// </summary>
    static Squad DeadSquad(World world, PlayerFaction faction, GameDatabase? db, Vector3 at)
    {
        foreach (var s in world.Squads.All)
            if (s.Dead && s.Faction == faction.Index) return s;
        var template = BlankSquad(db);
        var squad = new Squad
        {
            Id = world.Squads.NextId(),
            TemplateId = template?.StringId ?? "blank squad",
            Name = DeadSquadName,
            Dead = true,
            Faction = faction.Index,
            Position = at,
            HomeCentre = new Vector2(at.X, at.Z),
            HomeRadius = 100,
        };
        world.Squads.Add(squad);
        return squad;
    }

    /// <summary>
    /// The human faction's name in the game data; <c>Nameless</c> when it has none.
    /// </summary>
    internal static string FactionName(PlayerFaction faction, PopulationData data) =>
        faction.Index < data.Factions.Count && data.FactionRecord(faction.Index).Name is { Length: > 0 } name ? name : "Nameless";

    /// <summary>
    /// Numbers the squads' <see cref="Squad.Index"/> in the list's order.
    /// </summary>
    static void Renumber(List<Squad> order)
    {
        for (int i = 0; i < order.Count; i++) order[i].Index = i;
    }

    /// <summary>
    /// change_squad (<c>FUN_1407f6380</c>): with more than one squad, the next one after the active in order (wrapping) that has members; none:
    /// unchanged.
    /// </summary>
    static void NextSquad(World world, PlayerSeat seat)
    {
        var squads = LedSquads(world, seat.Faction);
        if (squads.Count < 2) return;
        int at = squads.FindIndex(s => s.Id == seat.Squad);
        for (int k = 1; k < squads.Count; k++)
        {
            var next = squads[(at + k + squads.Count) % squads.Count];
            if (next.Members.Count > 0 && seat.MayControl(next.Id))
            {
                ShowSquad(world, seat, next);
                return;
            }
        }
    }

    /// <summary>
    /// Shows a squad chosen by the player through Tab or the squad bar.
    /// </summary>
    static void ShowSquad(World world, PlayerSeat seat, Squad squad)
    {
        if (seat.Squad == squad.Id) return;

        seat.Squad = squad.Id;
        SelectOnSwitch(world.Players.Mode, seat.Selection, squad.Members);
    }

    /// <summary>
    /// In Clans, target the newly shown squad's first member so the next order cannot reach a hidden selection. Shared with the replica.
    /// </summary>
    internal static void SelectOnSwitch(PlayerMode mode, List<CharacterId> selection, IReadOnlyList<CharacterId> members)
    {
        if (mode != PlayerMode.FreeClans || members.Count == 0) return;

        selection.Clear();
        selection.Add(members[0]);
    }

    /// <summary>
    /// A portrait drop (<c>FUN_14049b050</c>): into another squad that already has <c>max squad size</c> members only with Shift; with Shift onto a
    /// member the two swap places (<c>FUN_140792e60</c> within a squad); else the character is put in at the place (<c>FUN_140796620</c>, the end
    /// when none).
    /// </summary>
    static void Move(World world, PlayerFaction faction, int maxSize, MoveToSquadCommand move)
    {
        var table = world.Characters;
        if (Own(world, faction, move.Squad) is not { } target || !table.TryResolveNext(move.Character, out int slot)
                || table.Cold(slot) is not { IsPlayer: true } cold
            || Own(world, faction, cold.SquadId) is not { } source) return;
        int from = source.Members.IndexOf(move.Character);
        if (from < 0) return;
        bool atMember = move.Index >= 0 && move.Index < target.Members.Count;
        bool swapping = move.Swap && atMember;
        if (!swapping && source != target && target.Members.Count >= maxSize) return;
        if (swapping)
        {
            var other = target.Members[move.Index];
            if (source == target)
            {
                (source.Members[from], source.Members[move.Index]) = (other, move.Character);
                ResetRoles(table, source, Math.Min(from, move.Index), Math.Max(from, move.Index));
            }
            else
            {
                source.Members[from] = other;
                target.Members[move.Index] = move.Character;
                Join(table, other, source);
                Join(table, move.Character, target);

                // Engine choice: the original's cross-squad swap is two puts (FUN_140796620), which reset the roles from the put place on; here the
                // two swapped places.
                ResetRoles(table, source, from, from);
                ResetRoles(table, target, move.Index, move.Index);
            }
        }
        else
        {
            source.Members.RemoveAt(from);
            int at = move.Index < 0 || move.Index > target.Members.Count ? target.Members.Count : move.Index;
            target.Members.Insert(at, move.Character);
            if (source != target) Join(table, move.Character, target);
            ResetRoles(table, target, at, target.Members.Count - 1);
        }
        Relead(table, source);
        if (source != target) Relead(table, target);
    }

    /// <summary>
    /// Makes a character a member of <paramref name="squad"/>: its squad and no stop order left from the old one.
    /// </summary>
    internal static void Join(CharacterTable table, CharacterId id, Squad squad)
    {
        if (!table.TryResolveKept(id, out int slot)) return;
        var cold = table.Cold(slot)!;
        cold.SquadId = squad.Id;
    }

    /// <summary>
    /// Folds <paramref name="from"/> into <paramref name="into"/> and removes it (the refugee package's merge, docs/game/ai.md "Package classes": the
    /// original hands each member to the target squad, then removes the platoon from its faction): the members join <paramref name="into"/> in the
    /// squad role (a leader is a plain member again; slaves stay slaves), their AI minds are made again for it, and the emptied squad leaves the
    /// registry. Serial phases only, and not while the registry is being walked.
    /// </summary>
    internal static void Merge(World world, Squad from, Squad into)
    {
        var table = world.Characters;
        foreach (var id in from.Members.ToArray())
        {
            if (!table.TryResolveNext(id, out int slot)) continue;
            var cold = table.Cold(slot)!;
            cold.SquadId = into.Id;
            if (cold.Role == (int)SquadRole.Leader) cold.Role = (int)SquadRole.Squad1;
            cold.Ai = null;
            into.Members.Add(id);
        }
        from.Members.Clear();
        from.Leader = CharacterId.None;
        if (into.Leader.IsNone && into.Members.Count > 0) into.Leader = into.Members[0];
        world.Squads.Remove(from.Id);
        world.SystemOf<PopulationSystem>()?.ForgetSquad(from.Id);
    }

    /// <summary>
    /// A put or swap resets the member type of the places <paramref name="first"/> to <paramref name="last"/> to 0 (<c>FUN_140796620</c>,
    /// <c>FUN_140792e60</c>), so a Squad2 or Slave member dropped there, and whoever shifted behind it, becomes a plain member. Place 0 is left to
    /// <see cref="Relead"/>.
    /// </summary>
    internal static void ResetRoles(CharacterTable table, Squad squad, int first, int last)
    {
        for (int i = Math.Max(first, 1); i <= last && i < squad.Members.Count; i++)
            if (table.TryResolveKept(squad.Members[i], out int slot)) table.Cold(slot)!.Role = (int)SquadRole.Squad1;
    }

    /// <summary>
    /// The first member leads (role 2), the one that led before goes back to role 0 (<c>FUN_140796620</c> / <c>FUN_140792e60</c>: index 0 is made the
    /// leader).
    /// </summary>
    internal static void Relead(CharacterTable table, Squad squad)
    {
        squad.Leader = squad.Members.Count > 0 ? squad.Members[0] : CharacterId.None;
        for (int i = 0; i < squad.Members.Count; i++)
        {
            if (!table.TryResolveKept(squad.Members[i], out int slot)) continue;
            var cold = table.Cold(slot)!;
            if (i == 0) cold.Role = (int)SquadRole.Leader;
            else if (cold.Role == (int)SquadRole.Leader) cold.Role = (int)SquadRole.Squad1;
        }
    }

    /// <summary>
    /// Dismiss (<c>FUN_14049b050</c>, the confirmation's <c>FUN_14048fa30</c>): refused for the faction's only character ("Cannot dismiss the only
    /// remaining character in the faction."). The character is deselected, joins Tech Hunters (else No Faction) and leaves in a new squad of its own
    /// of the "Wandering Squad" template, whose AI packages then run it. Its jobs go (<c>FUN_140507280</c>), its order queue stays, the front to be
    /// planned again (<b>Verified</b>, <c>FUN_14048fa30</c>).
    /// </summary>
    static void Dismiss(World world, PlayerFaction player, PopulationData data, CharacterId id)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(id, out int slot) || table.Cold(slot) is not { IsPlayer: true } cold) return;
        if (FactionHeads(world, player) <= 1)
        {
            world.Post(player, "Cannot dismiss the only remaining character in the faction.");
            return;
        }
        int faction = data.FactionIndex(DismissFaction);
        if (faction < 0) faction = data.FactionIndex(DismissFallbackFaction);
        if (faction < 0) return;
        world.Events.Line(world, "recruit", $"{EventLog.Who(world, slot)} dismissed: leaves for {EventLog.FactionName(world, faction)}");
        world.ReleaseDuties(slot);   // the faction change empties its goal lists (FUN_1405cbac0 -> FUN_14050a9d0): a food run it was on ends
        if (world.Squads.Find(cold.SquadId) is { } old)
        {
            old.Members.Remove(id);
            if (Own(world, player, old.Id) is not null) Relead(table, old);
            else if (old.Leader == id) old.Leader = SquadRegistry.Successor(old.Members, table);
        }
        foreach (var seat in world.Players.Seats) seat.Selection.Remove(id);

        var at = table.Next[slot].Position;
        var template = data.Db.Find(DismissTemplate);
        var squad = new Squad
        {
            Id = world.Squads.NextId(),
            TemplateId = template?.StringId ?? DismissTemplate,
            Name = template?.Name ?? "",
            Faction = faction,
            Position = at,
            HomeCentre = new Vector2(at.X, at.Z),
            HomeRadius = 100,
            SpawnSize = 1,
        };
        cold.Faction = faction;
        cold.RoadPreference = data.RoadPreferenceOf(faction);
        cold.SquadId = squad.Id;
        cold.Role = (int)SquadRole.Leader;
        byte mode = cold.RunSpeed;
        cold.JoinedWith = null;
        cold.IsPlayer = false;
        cold.RunSpeed = mode;   // the mover keeps its mode: none of the mode's writers is a faction change (Observed, decompile)
        cold.Orders = CharacterOrders.None;
        cold.Ai = null;
        cold.Fleeing = false;
        Crime.CrimeSystem.DropPending(world, slot, cold);
        cold.Jobs.Clear();
        cold.Save = null;   // no longer in the player's platoon file
        table.Next[slot].Mode = SpeedMode.Walk;

        // The order queue stays (neither the confirmation nor the faction change, Character slot 20 FUN_1405cbac0, empties it); the plan is
        // emptied (FUN_14050d1b0 on +0x300), so the front is planned again from its start, now as an NPC's order.
        Player.PlayerOrders.Interrupt(cold);
        TaskStart.Stand(table, slot);
        squad.Members.Add(id);
        squad.Leader = id;
        world.Squads.Add(squad);
        KeepActive(world);
    }
}
