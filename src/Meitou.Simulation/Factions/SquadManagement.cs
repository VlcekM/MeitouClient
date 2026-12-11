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
    public static List<Squad> PlayerSquads(World world)
    {
        var list = new List<Squad>();
        if (!world.Player.Exists) return list;
        foreach (var s in world.Squads.All)
            if (Mine(world, s)) list.Add(s);
        list.Sort((a, b) => a.Index != b.Index ? a.Index.CompareTo(b.Index) : a.Id.CompareTo(b.Id));
        return list;
    }

    /// <summary>
    /// The player's squads the player leads, in order (<see cref="PlayerSquads"/> without the <see cref="Squad.Independent"/> ones): the squad tabs,
    /// the squads screen, Tab and the squad commands, and what <c>max squads</c> counts.
    /// </summary>
    public static List<Squad> LedSquads(World world)
    {
        var list = PlayerSquads(world);
        list.RemoveAll(s => s.Independent);
        return list;
    }

    /// <summary>
    /// The player's characters alive, every one (the dismiss rule's count).
    /// </summary>
    public static int FactionHeads(World world)
    {
        var table = world.Characters;
        int heads = 0;
        for (int i = 0; i < table.Next.Length; i++)
            if (table.Next[i].Alive && table.Cold(i) is { IsPlayer: true, DiedTick: < 0 }) heads++;
        return heads;
    }

    /// <summary>
    /// The player's characters alive that CONSTANTS <c>max faction size</c> counts: <see cref="FactionHeads"/> without the members of squads a code
    /// mod keeps out of it (<see cref="Squad.Uncounted"/>; with none, the two are the same).
    /// </summary>
    public static int CappedHeads(World world)
    {
        var table = world.Characters;
        int heads = 0;
        for (int i = 0; i < table.Next.Length; i++)
        {
            if (!table.Next[i].Alive || table.Cold(i) is not { IsPlayer: true, DiedTick: < 0 } cold) continue;
            if (world.Squads.Find(cold.SquadId) is not { Uncounted: true }) heads++;
        }

        return heads;
    }

    /// <summary>
    /// A new, empty squad of the player's faction at <paramref name="at"/>, of the SQUAD_TEMPLATE "blank squad" (the original's <c>FUN_1407f4420</c>
    /// with no template; <paramref name="templateId"/>: that template), last in the order and named like the original's platoons, the faction's name
    /// and a number (<c>Nameless_1</c>).
    /// </summary>
    public static Squad NewSquad(World world, GameDatabase db, Vector3 at, string factionName, string? templateId = null)
    {
        var template = templateId is not null ? db.Find(templateId)
                : db.OfType(FcsRecordType.SquadTemplate).FirstOrDefault(r => r.BaseName == "blank squad");
        var squads = PlayerSquads(world);
        int n = squads.Count;
        while (squads.Any(s => s.Name == $"{factionName}_{n}")) n++;
        var squad = new Squad
        {
            Id = world.Squads.NextId(),
            TemplateId = template?.StringId ?? "blank squad",
            Name = $"{factionName}_{n}",
            Index = squads.Count == 0 ? 0 : squads[^1].Index + 1,
            Faction = world.Player.Faction,
            Position = at,
            HomeCentre = new Vector2(at.X, at.Z),
            HomeRadius = 100,
        };
        world.Squads.Add(squad);
        return squad;
    }

    /// <summary>
    /// Keeps the active squad one of the player's with members: when it is gone, or has none, the first in order with members (the squad tab refresh,
    /// <c>FUN_140416140</c>, <b>Verified</b>); when no squad has members the active one stays, or the first when it is gone.
    /// </summary>
    internal static void KeepActive(World world)
    {
        if (!world.Player.Exists) return;
        var active = Own(world, world.Player.Squad);
        if (active is { Members.Count: > 0 }) return;
        var squads = LedSquads(world);
        var next = squads.FirstOrDefault(q => q.Members.Count > 0);
        if (next is not null || active is null) world.Player.Squad = (next ?? squads.FirstOrDefault())?.Id ?? -1;
    }

    /// <summary>
    /// Applies a player's squad command: new, rename, remove, move to, reorder, make active, or dismiss.
    /// </summary>
    internal static void Apply(World world, PopulationData? data, SquadCommand command)
    {
        if (!world.Player.Exists) return;
        var bodies = data?.Bodies;
        switch (command)
        {
            case NewSquadCommand create:
                if (data is null) return;

                // The original counts the squad boxes against `max squads` (FUN_140491b50).
                if (LedSquads(world).Count >= bodies!.MaxSquads)
                {
                    world.Post("Maximum number of squads reached.");
                    return;
                }
                NewSquad(world, data.Db, create.At, FactionName(world, data));
                break;
            case RenameSquadCommand rename:
                if (Own(world, rename.Squad) is { } named)
                    named.Name = rename.Name.Length > NameLength ? rename.Name[..NameLength] : rename.Name;
                break;
            case SquadShapeCommand shape:
                if (Own(world, shape.Squad) is not { } shaped) return;

                if (shape.Shape is { } chosen && Enum.IsDefined(chosen)) shaped.Shape = chosen;
                if (shape.LeaderAhead is { } ahead) shaped.LeaderAhead = ahead;
                if (shape.Gap is { } gap && float.IsFinite(gap)) shaped.FormationGap = Math.Clamp(gap, 0, Movement.Formations.SquadSpacing.MaxGap);
                break;
            case RemoveSquadCommand remove:
                if (Own(world, remove.Squad) is not { } doomed) return;

                // FUN_140491d20: an empty squad only, and never the last.
                if (doomed.Members.Count > 0)
                {
                    world.Post("The squad needs to be empty before it can be removed.");
                    return;
                }
                if (LedSquads(world).Count == 1)
                {
                    world.Post("You must have at least one squad.");
                    return;
                }
                // A shop a code mod gave it leaves its goods on the ground where it was made (it has no members); a purse goes to the player's money.
                if (Trading.TradeSystem.GiveBack(world, doomed) is > 0 and var dropped)
                    world.Post(Loc.Tr("{1} item stack(s) of a closed shop were left on the ground.", dropped));
                EndPurse(world, doomed);
                world.Squads.Remove(doomed.Id);
                world.SystemOf<PopulationSystem>()?.ForgetSquad(doomed.Id);
                Renumber(PlayerSquads(world));
                KeepActive(world);
                break;
            case MoveToSquadCommand move:
                Move(world, bodies?.MaxSquadSize ?? int.MaxValue, move);
                break;
            case ReorderSquadCommand reorder:
                if (Own(world, reorder.Squad) is not { } moved) return;
                var order = LedSquads(world);
                order.Remove(moved);
                order.Insert(reorder.Index < 0 || reorder.Index > order.Count ? order.Count : reorder.Index, moved);
                Renumber(order);
                break;
            case ActiveSquadCommand active:
                if (active.Squad >= 0) { if (Own(world, active.Squad) is { } shown) world.Player.Squad = shown.Id; }
                else NextSquad(world);
                break;
            case DismissCommand dismiss:
                if (data is not null) Dismiss(world, data, dismiss.Character);
                break;
            case SetSquadUncounted uncounted:
                SetUncounted(world, uncounted);
                break;
            case SetSquadOptions options:
                SetOptions(world, options);
                break;
            case SetSquadPurse purse:
                SetPurse(world, purse);
                break;
            case SetSquadDormant dormant:
                SetDormant(world, dormant);
                break;
        }
    }

    /// <summary>
    /// Whether a command naming the mod <paramref name="named"/> may change a squad setting <paramref name="owner"/> holds: one no mod holds, a
    /// command naming no mod, or the holder itself. Another mod's setting is left alone, so mods marking the same squad never undo each other's.
    /// </summary>
    internal static bool MayChange(string? owner, string? named) => owner is null || named is not { Length: > 0 } || named == owner;

    /// <summary>
    /// Sets or clears <see cref="Squad.Uncounted"/> on a squad of the player's faction, noting the mod that set it.
    /// </summary>
    static void SetUncounted(World world, SetSquadUncounted command)
    {
        if (world.Squads.Find(command.Squad) is not { } squad || squad.Faction != world.Player.Faction) return;
        if (!MayChange(squad.UncountedOwner, command.Owner)) return;

        squad.Uncounted = command.On;
        if (!command.On) squad.UncountedOwner = null;
        else if (command.Owner is { Length: > 0 } owner) squad.UncountedOwner = owner;
    }

    /// <summary>
    /// Gives a squad of the player's faction its own squad AI options or gives it the player's again, noting the mod that set them.
    /// </summary>
    static void SetOptions(World world, SetSquadOptions command)
    {
        if (world.Squads.Find(command.Squad) is not { } squad || squad.Faction != world.Player.Faction) return;
        if (!MayChange(squad.OptionsOwner, command.Owner)) return;

        squad.OwnOptions = command.Options;
        if (command.Options is not null) world.Squads.OwnOptionsSeen = true;
        if (command.Options is null) squad.OptionsOwner = null;
        else if (command.Owner is { Length: > 0 } owner) squad.OptionsOwner = owner;
    }

    /// <summary>
    /// Gives a squad of the player's faction its own purse or ends it (its money into the player's), noting the mod that set it.
    /// </summary>
    static void SetPurse(World world, SetSquadPurse command)
    {
        if (world.Squads.Find(command.Squad) is not { } squad || squad.Faction != world.Player.Faction) return;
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
    /// Ends a squad's own purse: what is left goes into the player's money.
    /// </summary>
    static void EndPurse(World world, Squad squad)
    {
        if (squad.OwnPurse)
        {
            world.Player.Money += squad.Money;
            squad.Money = 0;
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
    static void SetDormant(World world, SetSquadDormant command)
    {
        if (world.Squads.Find(command.Squad) is not { } squad || squad.Faction != world.Player.Faction) return;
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
    /// The player's squad of id <paramref name="id"/> that the player leads; null when there is none.
    /// </summary>
    static Squad? Own(World world, int id) => world.Squads.Find(id) is { Independent: false } s && Mine(world, s) ? s : null;

    /// <summary>
    /// Whether a squad is the player's: of the player's faction, no platoon's and not the squad of the dead.
    /// </summary>
    static bool Mine(World world, Squad s) => s.Faction == world.Player.Faction && s.PlatoonId < 0 && !s.Dead;

    /// <summary>
    /// The death handler's player rule (<c>FUN_1407a6200</c>): a character of the player's faction that has died leaves its squad (the next member
    /// leads) for the faction's squad of the dead, made the first time (<c>FUN_1407f4960</c>: the factory with no template, record name
    /// <see cref="DeadSquadName"/>), and its death is posted (<see cref="DeathMessage"/>) when <paramref name="announce"/>. NPC squads keep their dead.
    /// Serial.
    /// </summary>
    internal static void BuryDead(World world, GameDatabase? db, bool announce)
    {
        if (!world.Player.Exists) return;
        var table = world.Characters;
        Squad? dead = null;
        foreach (var squad in PlayerSquads(world))
        {
            bool moved = false;
            for (int i = squad.Members.Count - 1; i >= 0; i--)
            {
                var id = squad.Members[i];
                if (!table.TryResolveNext(id, out int slot) || table.Cold(slot) is not { DiedTick: >= 0 } cold
                    || !cold.IsPlayer && cold.Faction != world.Player.Faction) continue;
                dead ??= DeadSquad(world, db, table.Next[slot].Position);
                squad.Members.RemoveAt(i);
                dead.Members.Add(id);
                cold.SquadId = dead.Id;
                moved = true;
                if (announce) world.Post(DeathMessage(cold, world.ShownName(cold, ShownPlace.Notice)));
            }
            if (moved) Relead(table, squad);
        }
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
    /// The player faction's squad of the dead, made at <paramref name="at"/> the first time.
    /// </summary>
    static Squad DeadSquad(World world, GameDatabase? db, Vector3 at)
    {
        foreach (var s in world.Squads.All)
            if (s.Dead && s.Faction == world.Player.Faction) return s;
        var template = db?.OfType(FcsRecordType.SquadTemplate).FirstOrDefault(r => r.BaseName == "blank squad");
        var squad = new Squad
        {
            Id = world.Squads.NextId(),
            TemplateId = template?.StringId ?? "blank squad",
            Name = DeadSquadName,
            Dead = true,
            Faction = world.Player.Faction,
            Position = at,
            HomeCentre = new Vector2(at.X, at.Z),
            HomeRadius = 100,
        };
        world.Squads.Add(squad);
        return squad;
    }

    /// <summary>
    /// The player faction's name; <c>Nameless</c> when it has none.
    /// </summary>
    static string FactionName(World world, PopulationData data) =>
        world.Player.Faction < data.Factions.Count && data.Factions[world.Player.Faction].Name is { Length: > 0 } name ? name : "Nameless";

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
    static void NextSquad(World world)
    {
        var squads = LedSquads(world);
        if (squads.Count < 2) return;
        int at = squads.FindIndex(s => s.Id == world.Player.Squad);
        for (int k = 1; k < squads.Count; k++)
        {
            var next = squads[(at + k + squads.Count) % squads.Count];
            if (next.Members.Count > 0)
            {
                world.Player.Squad = next.Id;
                return;
            }
        }
    }

    /// <summary>
    /// A portrait drop (<c>FUN_14049b050</c>): into another squad that already has <c>max squad size</c> members only with Shift; with Shift onto a
    /// member the two swap places (<c>FUN_140792e60</c> within a squad); else the character is put in at the place (<c>FUN_140796620</c>, the end
    /// when none).
    /// </summary>
    static void Move(World world, int maxSize, MoveToSquadCommand move)
    {
        var table = world.Characters;
        if (Own(world, move.Squad) is not { } target || !table.TryResolveNext(move.Character, out int slot)
                || table.Cold(slot) is not { IsPlayer: true } cold
            || Own(world, cold.SquadId) is not { } source) return;
        int from = source.Members.IndexOf(move.Character);
        if (from < 0) return;
        bool atMember = move.Index >= 0 && move.Index < target.Members.Count;
        if (!move.Swap && source != target && target.Members.Count >= maxSize) return;
        if (move.Swap && atMember)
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
    static void Join(CharacterTable table, CharacterId id, Squad squad)
    {
        if (!table.TryResolveNext(id, out int slot)) return;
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
    static void ResetRoles(CharacterTable table, Squad squad, int first, int last)
    {
        for (int i = Math.Max(first, 1); i <= last && i < squad.Members.Count; i++)
            if (table.TryResolveNext(squad.Members[i], out int slot)) table.Cold(slot)!.Role = (int)SquadRole.Squad1;
    }

    /// <summary>
    /// The first member leads (role 2), the one that led before goes back to role 0 (<c>FUN_140796620</c> / <c>FUN_140792e60</c>: index 0 is made the
    /// leader).
    /// </summary>
    static void Relead(CharacterTable table, Squad squad)
    {
        squad.Leader = squad.Members.Count > 0 ? squad.Members[0] : CharacterId.None;
        for (int i = 0; i < squad.Members.Count; i++)
        {
            if (!table.TryResolveNext(squad.Members[i], out int slot)) continue;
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
    static void Dismiss(World world, PopulationData data, CharacterId id)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(id, out int slot) || table.Cold(slot) is not { IsPlayer: true } cold) return;
        if (FactionHeads(world) <= 1)
        {
            world.Post("Cannot dismiss the only remaining character in the faction.");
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
            if (Own(world, old.Id) is not null) Relead(table, old);
            else if (old.Leader == id) old.Leader = SquadRegistry.Successor(old.Members, table);
        }
        world.Player.Selection.Remove(id);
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