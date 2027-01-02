using System.Numerics;
using Meitou.Data.World;
using Meitou.Localisation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Saving;

namespace Meitou.Simulation.Progression;

/// <summary>
/// One physical ring. Input, check-in, spawning and settlement run serially on the authoritative world.
/// </summary>
sealed class ArenaDirector(ArenaBook book)
{
    #region Admission

    /// <summary>
    /// Stable character identity on a character's stats record.
    /// </summary>
    const string FighterKey = "arena fighter";

    /// <summary>
    /// Players waiting at the ring for ranked matches.
    /// </summary>
    readonly List<ArenaEntry> _queue = [];

    /// <summary>
    /// Current pair's ready flags. Never saved across restarts.
    /// </summary>
    int _ready;

    /// <summary>
    /// Ring centre for location checks.
    /// </summary>
    Vector3 _centre;

    /// <summary>
    /// Next simulation tick on which to review the draw.
    /// </summary>
    long _next;

    /// <summary>
    /// Players who have already checked in may surrender even if they lose control of their fighter.
    /// </summary>
    internal void Enter(World world, PopulationSystem population, TownSite site, ArenaOrder order)
    {
        if (_pending != null && order.Action != "leave") return;
        if (world.Players.SeatOf(order) is not { Away: false, Faction.Exists: true } seat) return;

        string key = seat.MemberKey;
        if (order.Action == "leave")
        {
            Withdraw(world, key);
            return;
        }

        var id = order.Actor;
        if (!HubWorks.TryActor(world, seat, id, out int slot) || !Standing(world, id)) return;
        if (world.Players.Sparring.Opponent(slot) != null || world.Characters.Cold(slot)!.Faction != seat.Faction.Index) return;

        _centre = HubArena.Centre(site.Position);
        int serial = world.SaveFields.Int(id, CharacterSaveRecord.Stats, FighterKey) ?? 0;
        if (serial <= 0)
        {
            serial = ++book.Serial;
            world.SaveFields.SetInt(id, CharacterSaveRecord.Stats, FighterKey, serial);
        }

        string clan = ProjectLedger.KeyOf(population.Data, seat.Faction);
        string name = world.Characters.Cold(slot)!.Name;
        if (name.Length > 36) name = name[..(char.IsHighSurrogate(name[35]) ? 35 : 36)];
        var entry = new ArenaEntry(key, clan, name, serial, 0) { Id = id };
        if (order.Action == "join") Register(entry);
        else if (Inside(world, id)) CheckIn(world, population, site, entry, order.Action);
        else world.Post(seat.Faction, Loc.Tr("Move your fighter inside the arena."));
    }

    /// <summary>
    /// Remote registration is allowed. A clan can nominate each character only once.
    /// </summary>
    void Register(ArenaEntry entry)
    {
        var series = book.Event;
        if (!series.Accepting(Now()) || series.Roster.Count >= series.Capacity) return;
        if (series.Roster.Any(e => e.Player == entry.Player || e.Serial == entry.Serial)) return;
        if (series.ClanLimit > 0 && series.Roster.Count(e => e.Clan == entry.Clan) >= series.ClanLimit) return;

        series.Roster.Add(entry);
    }

    /// <summary>
    /// A ranked queue entry consents to the next available opponent. Tournament check-in is specific to the called pairing.
    /// </summary>
    void CheckIn(World world, PopulationSystem population, TownSite site, ArenaEntry entry, string action)
    {
        var series = book.Event;
        if (series.Locked)
        {
            if (action != "ready" || series.Phase != "running" || world.Players.Sparring.Ring != null) return;
            for (int i = 0; i < 2; i++)
            {
                if (Called(i) is not { } expected || expected.Player != entry.Player) continue;
                if (expected.Serial != entry.Serial || expected.Clan != entry.Clan) continue;

                expected.Id = entry.Id;
                if (Eligible(world, population.Data, expected, series.Unarmed)) _ready |= 1 << i;
            }

            return;
        }

        if (_queue.Any(e => e.Player == entry.Player || e.Id == entry.Id)) return;
        if (action == "queue" && _queue.Count < 64) _queue.Add(entry);
        if (action is not ("1" or "2" or "3") || Busy(world) || _queue.Count >= 2) return;

        var record = book.Record(entry.Player);
        long now = Now();
        if (record.Retry > now) return;

        if (Start(world, population, site, entry, ArenaDesk.House(book, action[0] - '0'), false)) record.Retry = now + 60;
    }

    /// <summary>
    /// Drop a reservation or concede one's current fight.
    /// </summary>
    void Withdraw(World world, string key)
    {
        _queue.RemoveAll(e => e.Player == key);
        var series = book.Event;
        if (series.Phase == "open" && world.Players.Sparring.Ring == null) series.Roster.RemoveAll(e => e.Player == key);
        if (_pending != null && _pending.Fighters.Any(e => e.Player == key)) Reset(world);

        var bout = world.Players.Sparring.Ring;
        if (bout != null)
        {
            int side = Array.FindIndex(bout.Fighters, e => e.Player == key);
            if (side >= 0) Finish(world, bout, 1 - side, "FF");
        }
        else if (series.Locked && Called(0) is { } left && Called(1) is { } right && (left.Player == key || right.Player == key))
        {
            Award(world, left.Player == key ? 1 : 0, "FF", true);
        }
    }

    /// <summary>
    /// Resolve a called entry, excluding byes.
    /// </summary>
    ArenaEntry? Called(int side)
    {
        var series = book.Event;
        return series.Pairs.Count > side && series.Pairs[side] > 0 ? series.Roster[series.Pairs[side] - 1] : null;
    }

    /// <summary>
    /// Only the controlling account in the original clan can bring the registered fighter back after a disconnect.
    /// </summary>
    bool Eligible(World world, PopulationData data, ArenaEntry entry, bool unarmed)
    {
        var seat = world.Players.Seats.FirstOrDefault(s => !s.Away && s.Faction.Exists && s.MemberKey == entry.Player);
        if (seat is null || entry.Clan != ProjectLedger.KeyOf(data, seat.Faction)) return false;
        if (!HubWorks.TryActor(world, seat, entry.Id, out int slot) || !Standing(world, entry.Id)) return false;

        var cold = world.Characters.Cold(slot)!;
        return cold.Faction == seat.Faction.Index && (!unarmed || cold.Fighter!.Unarmed)
            && world.SaveFields.Int(entry.Id, CharacterSaveRecord.Stats, FighterKey) == entry.Serial;
    }

    /// <summary>
    /// Standing, free, conscious melee fighters only.
    /// </summary>
    static bool Standing(World world, CharacterId id) =>
        world.Characters.TryResolveNext(id, out int slot)
        && world.Characters.Cold(slot) is { IsImprisoned: false, Fighter: { CanAttack: true, IsAnimal: false },
            Medical: { Incapacitated: false, Dead: false }, CarriedBy.IsNone: true } cold && !CharacterFacts.Down(cold);

    /// <summary>
    /// Active casual spars finish before official matches can take the ring.
    /// </summary>
    bool Busy(World world) =>
        _pending != null || world.Players.Sparring.Ring != null || world.Players.Sparring.InCircle(world, _centre);

    /// <summary>
    /// New casual challenges in the circle must wait for the referee to release it.
    /// </summary>
    internal bool Reserved(World world, CharacterId id) =>
        (_pending != null || world.Players.Sparring.Ring != null || book.Event.Locked) && Board != null && Inside(world, id);

    /// <summary>
    /// Test the fighter against the same circle used by the fence.
    /// </summary>
    bool Inside(World world, CharacterId id) => HubWorks.InRange(world.Characters.Next[id.Slot].Position, _centre, HubArena.Ring);

    /// <summary>
    /// Registration times use wall time, fights use simulation time.
    /// </summary>
    static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    #endregion

    #region Tournament

    /// <summary>
    /// Handle moderator commands. Pausing an underway game puts only that pairing back up for check-in.
    /// </summary>
    internal void Admin(World world, string action)
    {
        if (string.IsNullOrWhiteSpace(action) || action.Length > 128 || action.Any(char.IsControl)) return;

        var series = book.Event;
        var words = action.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        switch (words)
        {
            case ["cancel"] when series.Phase != "closed":
                if (series.Locked) Reset(world);
                series.Phase = "closed";
                series.Pairs.Clear();
                break;
            case ["pause"] when series.Phase == "running":
                Reset(world);
                series.Phase = "paused";
                break;
            case ["resume"] when series.Phase == "paused":
                series.Phase = "running";
                break;
            case ["replay"] when series.Locked:
                Reset(world);
                break;
            case ["win" or "dq", var number, .. var reason] when series.Locked && int.TryParse(number, out int n) && n > 0
                && series.Pairs.Count >= 2 && series.Pairs.Take(2).Contains(n) && reason.Length > 0 && series.Pairs[1] > 0:
                Reset(world);
                int side = series.Pairs[0] == n ? 0 : 1;
                Award(world, words[0] == "win" ? side : 1 - side, words[0] + " " + string.Join(' ', reason), true);
                break;
            default:
                if (words[0] == "start" && Busy(world)) return;
                ArenaDesk.Configure(book, words, Now());
                break;
        }
    }

    /// <summary>
    /// Run once per input tick during combat, once per second while waiting.
    /// </summary>
    internal void Step(World world, PopulationSystem population, TownSite? site)
    {
        var series = book.Event;
        if (site is null)
        {
            if (series.Phase == "running") series.Phase = "paused";
            Reset(world);
            _queue.Clear();
            return;
        }

        _centre = HubArena.Centre(site.Position);
        if (_pending is { } summoned)
        {
            _pending = null;
            if (world.SystemOf<CombatSystem>() is not { } combat || !Engage(world, population.Data, combat, summoned)) _ready = 0;
            return;
        }

        if (world.Players.Sparring.Ring is { } bout)
        {
            Referee(world, population.Data, bout);
            return;
        }

        if (world.Tick < _next) return;
        _next = world.Tick + (long)Math.Ceiling(1 / world.TickSeconds);

        if (Busy(world)) return;
        if (series.Phase == "open" && series.Start > 0 && Now() >= series.Start)
        {
            if (series.Roster.Count >= 2) series.Begin(book);
            else series.Phase = "closed";
        }

        if (series.Locked)
        {
            _queue.Clear();
            if (series.Phase == "running") Call(world, population, site);
            return;
        }

        if (_queue.Count == 0) return;

        _queue.RemoveAll(e => !Available(world, population.Data, e, false));
        if (_queue.Count >= 2 && Start(world, population, site, _queue[0], _queue[1], false)) _queue.RemoveRange(0, 2);
    }

    /// <summary>
    /// A bye advances immediately. Exhibition matches between two house fighters are decided by their relative strength.
    /// </summary>
    void Call(World world, PopulationSystem population, TownSite site)
    {
        var series = book.Event;
        var left = Called(0);
        var right = Called(1);
        if (left is null || right is null)
        {
            Award(world, left is null ? 1 : 0, "—", true);
            return;
        }

        if (left.House > 0 && right.House > 0)
        {
            Award(world, Random.Shared.Next(left.House + right.House) < left.House ? 0 : 1, "NPC");
            return;
        }

        if (left.House > 0) _ready |= 1;
        else if ((_ready & 1) != 0 && !Available(world, population.Data, left, series.Unarmed)) _ready &= ~1;
        if (right.House > 0) _ready |= 2;
        else if ((_ready & 2) != 0 && !Available(world, population.Data, right, series.Unarmed)) _ready &= ~2;

        if (_ready == 3 && !Start(world, population, site, left, right, true)) _ready = 0;
    }

    /// <summary>
    /// Check location and any conflicting spar before calling a player.
    /// </summary>
    bool Available(World world, PopulationData data, ArenaEntry entry, bool unarmed) =>
        Eligible(world, data, entry, unarmed) && Inside(world, entry.Id) && world.Players.Sparring.Opponent(entry.Id.Slot) is null;

    /// <summary>
    /// Advance the draw once, leaving the completed bracket visible.
    /// </summary>
    void Award(World world, int side, string reason, bool deciding = false)
    {
        var series = book.Event;
        _ready = 0;
        if (series.Pairs.Count < 2) return;

        series.Award(book, series.Pairs[side], reason, deciding);
        if (!series.Locked) world.PostAll(Loc.Tr("Arena champion: {1}", book.Champions[0]));
    }

    #endregion

    #region Combat

    /// <summary>
    /// Spawning writes the next character table. Wait for the new generation to reach both buffers before ordering melee.
    /// </summary>
    ArenaFight? _pending;

    /// <summary>
    /// A house fighter is removed at commit, when no workers can be reading its character slot.
    /// </summary>
    CharacterId _retiring = CharacterId.None;

    /// <summary>
    /// Start focused melee. A summoned opponent exists only for this match.
    /// </summary>
    bool Start(World world, PopulationSystem population, TownSite site, ArenaEntry a, ArenaEntry b, bool tournament)
    {
        if (world.SystemOf<CombatSystem>() is not { } combat || _pending != null) return false;
        if (!_retiring.IsNone || world.Players.Sparring.Ring != null) return false;

        int seconds = tournament ? book.Event.Seconds : 180;
        var bout = new ArenaFight(a, b, tournament, world.Tick + (long)Math.Ceiling(seconds / world.TickSeconds));
        var npc = a.House > 0 ? a : b;
        if (npc.House == 0) return Engage(world, population.Data, combat, bout);
        if (!Summon(world, population, site, npc, npc == a ? b : a, tournament && book.Event.Unarmed)) return false;

        _pending = bout;
        return true;
    }

    /// <summary>
    /// Recheck both characters after any spawn and arm both orders at once.
    /// </summary>
    bool Engage(World world, PopulationData data, CombatSystem combat, ArenaFight bout)
    {
        bool valid = true;
        foreach (var e in bout.Fighters)
        {
            if (e.House > 0) valid &= Standing(world, e.Id);
            else valid &= Available(world, data, e, bout.Tournament && book.Event.Unarmed);
        }

        if (valid && world.Players.Sparring.StartRing(world, combat, bout)) return true;

        Retire(bout);
        return false;
    }

    /// <summary>
    /// House opponents use ordinary fighter templates from the loaded game. Spawn on the far side of the circle.
    /// </summary>
    bool Summon(World world, PopulationSystem population, TownSite site, ArenaEntry npc, ArenaEntry player, bool unarmed)
    {
        string template = npc.House switch { 1 => "510-gamedata.base", 2 => "1227-gamedata.base", _ => "54290-rebirth.mod" };
        int faction = population.Data.FactionOfSite(site.Index);
        if (faction < 0 || population.Data.Db.Find(template) is null) return false;

        var position = world.Characters.Next[player.Id.Slot].Position;
        var at = new Vector2(_centre.X, _centre.Z + (position.Z > _centre.Z ? -65 : 65));
        npc.Id = population.SpawnSandbox(world, template, at, player: false, faction: faction);
        if (!Standing(world, npc.Id))
        {
            _retiring = npc.Id;
            return false;
        }

        var cold = world.Characters.Cold(npc.Id.Slot)!;
        cold.Name = npc.Name;
        if (unarmed && cold.Inventory is { } inventory)
        {
            inventory.Items.RemoveAll(i => i.Section is "back" or "hip");
            CharacterRefresh.Refresh(population.Data, cold, CharacterRefreshKind.Equipment);
        }

        return true;
    }

    /// <summary>
    /// Stop on interference or loss of control. A timeout uses the remaining points, with an exact tie requiring a rematch.
    /// </summary>
    void Referee(World world, PopulationData data, ArenaFight bout)
    {
        if (bout.Interrupted)
        {
            Reset(world);
            return;
        }

        for (int i = 0; i < 2; i++)
        {
            var entry = bout.Fighters[i];
            if (bout.Health[i] <= 0)
            {
                Finish(world, bout, 1 - i, "KO");
                return;
            }

            if (!Standing(world, entry.Id) || entry.House == 0 && !Eligible(world, data, entry, bout.Tournament && book.Event.Unarmed))
            {
                Reset(world);
                return;
            }

            if (Inside(world, entry.Id)) bout.Outside[i] = 0;
            else if (bout.Outside[i] == 0)
            {
                bout.Outside[i] = world.Tick;
                if (entry.House == 0 && world.Players.OfCharacter(world.Characters.Cold(entry.Id.Slot)!) is { } clan)
                    world.Post(clan, Loc.Tr("Return to the ring within five seconds."));
            }
            else if ((world.Tick - bout.Outside[i]) * world.TickSeconds >= 5)
            {
                Finish(world, bout, 1 - i, "OUT");
                return;
            }
        }

        if (world.Tick < bout.End) return;
        if (bout.Health[0] == bout.Health[1]) Reset(world);
        else Finish(world, bout, bout.Health[0] > bout.Health[1] ? 0 : 1, "HP");
    }

    /// <summary>
    /// Credit account progress separately from the one-time tournament purse.
    /// </summary>
    void Finish(World world, ArenaFight bout, int side, string reason)
    {
        var winner = bout.Fighters[side];
        var loser = bout.Fighters[1 - side];
        Reset(world);
        if (winner.House == 0)
        {
            var record = book.Record(winner.Player);
            record.Name = winner.Name;
            if (loser.House == 0)
            {
                if (++record.Wins == 1) record.Owed += 1000;
            }
            else if (!bout.Tournament && (record.House & 1 << loser.House) == 0)
            {
                record.House |= 1 << loser.House;
                record.Owed += HousePrize(loser.House);
            }
        }

        if (bout.Tournament) Award(world, side, reason);
        else world.PostAll(Loc.Tr("Arena winner: {1}", winner.Name));
    }

    /// <summary>
    /// First win per opponent level.
    /// </summary>
    internal static int HousePrize(int difficulty) => difficulty switch { 1 => 500, 2 => 1500, _ => 3000 };

    /// <summary>
    /// Clear both combat orders and demand fresh consent before a replay.
    /// </summary>
    void Reset(World world)
    {
        _ready = 0;
        if (_pending is { } pending)
        {
            Retire(pending);
            _pending = null;
        }

        if (world.Players.Sparring.Ring is not { } bout || world.SystemOf<CombatSystem>() is not { } combat) return;

        world.Players.Sparring.EndRing(world, combat);
        Retire(bout);
    }

    /// <summary>
    /// The house contestant's inventory leaves with it.
    /// </summary>
    void Retire(ArenaFight bout)
    {
        foreach (var fighter in bout.Fighters)
            if (fighter.House > 0) _retiring = fighter.Id;
    }

    /// <summary>
    /// Omit a house fighter from a save, even during its spawn tick.
    /// </summary>
    internal bool Temporary(World world, CharacterId id) =>
        (_pending ?? world.Players.Sparring.Ring) is { } fight && fight.Fighters.Any(e => e.House > 0 && e.Id == id);

    /// <summary>
    /// Release the temporary character before squad membership is refreshed.
    /// </summary>
    internal void Commit(World world)
    {
        if (_retiring.IsNone) return;

        if (world.Characters.TryResolveNext(_retiring, out _)) Deaths.RemoveBody(world, _retiring);
        _retiring = CharacterId.None;
    }

    #endregion

    #region Publication

    /// <summary>
    /// One immutable snapshot shared between seats.
    /// </summary>
    internal ArenaView? Board { get; private set; }

    /// <summary>
    /// Pay a present player's clan once, including a prize that fell due while they were offline.
    /// </summary>
    internal ArenaRecord? Pay(PlayerSeat seat)
    {
        if (!book.Records.TryGetValue(seat.MemberKey, out var record)) return null;
        if (record.Owed <= 0) return record;

        seat.Faction.Money += record.Owed;
        record.Owed = 0;
        return record;
    }

    /// <summary>
    /// Publish names and roster numbers only. Never expose player or clan keys.
    /// </summary>
    internal void Publish(World world, bool open)
    {
        if (!open)
        {
            Board = null;
            return;
        }

        var series = book.Event;
        var bout = world.Players.Sparring.Ring;
        var standings = book.Records.Values
            .Where(r => r.Wins > 0 || r.House > 0 || r.Title != "")
            .OrderByDescending(r => r.Wins)
            .Take(64)
            .Select(r => r.Name + " · " + r.Wins + "   " + r.Title);
        int remaining = bout == null ? 0 : (int)Math.Ceiling((bout.End - world.Tick) * world.TickSeconds);
        Board = new(series.Name, series.Phase, series.Capacity, series.Prize, series.Seconds, series.Start, series.Deadline, series.ClanLimit,
            series.Draw, series.Unarmed, series.BestOfThree, series.Round, series.LeftWins, series.RightWins,
            [.. series.Roster.Select(e => e.Name)], [.. series.Pairs], [.. series.Results], [.. standings], [.. book.Champions],
            [.. _queue.Select(e => e.Name)], bout?.Fighters[0].Name ?? "", bout?.Fighters[1].Name ?? "",
            (int)Math.Ceiling(bout?.Health[0] ?? 0), (int)Math.Ceiling(bout?.Health[1] ?? 0), Math.Max(0, remaining), _ready);
    }

    #endregion
}
