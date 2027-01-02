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
/// One tournament, with independently refereed pits. All mutations run serially on the authoritative world.
/// </summary>
sealed class ArenaDirector(ArenaBook book)
{
    #region Admission

    /// <summary>
    /// Stable character identity on a character's stats record.
    /// </summary>
    const string FighterKey = "arena fighter";

    /// <summary>
    /// Physical courts in number order. A blocked satellite can leave a gap.
    /// </summary>
    readonly List<ArenaPit> _pits = [];

    /// <summary>
    /// Next simulation tick on which to review the draw.
    /// </summary>
    long _next;

    /// <summary>
    /// Players who have already checked in may surrender even if they lose control of their fighter.
    /// </summary>
    internal bool Enter(World world, PopulationSystem population, TownSite site, ArenaOrder order)
    {
        if (world.Players.SeatOf(order) is not { Away: false, Faction.Exists: true } seat) return false;

        string key = seat.MemberKey;
        if (order.Action == "unqueue") return _pits.Any(p => p.Queue.RemoveAll(e => e.Player == key) > 0);
        if (order.Action == "unregister")
            return book.Event.Phase == "open" && book.Event.Roster.RemoveAll(e => e.Player == key) > 0;
        if (order.Action == "leave") return Withdraw(world, key);
        if (Fighting(key) != null) return false;

        var id = order.Actor;
        if (!HubWorks.TryActor(world, seat, id, out int slot) || !Standing(world, id)) return false;
        if (world.Players.Sparring.Opponent(slot) != null || world.Characters.Cold(slot)!.Faction != seat.Faction.Index) return false;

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
        if (order.Action == "join") return Register(entry);
        foreach (var pit in _pits)
            if (pit.Inside(world, id)) return CheckIn(world, population, site, pit, entry, order.Action);

        world.Post(seat.Faction, Loc.Tr("Move your fighter inside the arena."));
        return false;
    }

    /// <summary>
    /// Remote registration is allowed. A clan can nominate each character only once.
    /// </summary>
    bool Register(ArenaEntry entry)
    {
        var series = book.Event;
        if (!series.Accepting(Now()) || series.Roster.Count >= series.Capacity) return false;
        if (series.Roster.Any(e => e.Player == entry.Player || e.Serial == entry.Serial)) return false;
        if (series.ClanLimit > 0 && series.Roster.Count(e => e.Clan == entry.Clan) >= series.ClanLimit) return false;

        series.Roster.Add(entry);
        return true;
    }

    /// <summary>
    /// A ranked queue entry consents to the next available opponent. Tournament check-in is specific to the called pairing.
    /// </summary>
    bool CheckIn(World world, PopulationSystem population, TownSite site, ArenaPit pit, ArenaEntry entry, string action)
    {
        if (book.Event.Locked) return action == "ready" && Ready(world, population.Data, pit, entry);
        if (Queued(entry.Player) || _pits.Any(p => p.Queue.Any(e => e.Id == entry.Id))) return false;
        if (action == "queue" && _pits.Sum(p => p.Queue.Count) < 64)
        {
            pit.Queue.Add(entry);
            return true;
        }

        if (action is not ("1" or "2" or "3") || pit.Busy(world) || pit.Queue.Count >= 2) return false;

        var record = book.Record(entry.Player);
        long now = Now();
        if (record.Retry > now) return false;
        if (!Start(world, population, site, pit, entry, ArenaDesk.House(book, action[0] - '0'), false)) return false;

        record.Retry = now + 60;
        return true;
    }

    /// <summary>
    /// Accept only the registered character standing in the assigned pit.
    /// </summary>
    bool Ready(World world, PopulationData data, ArenaPit pit, ArenaEntry entry)
    {
        if (book.Event.Phase != "running" || pit.Busy(world)) return false;

        int number = Number(entry.Player);
        int side = pit.Side(number);
        if (side < 0 || pit.Second == 0) return false;

        var expected = book.Event.Roster[number - 1];
        if (expected.Serial != entry.Serial || expected.Clan != entry.Clan || !Eligible(world, data, entry, book.Event.Unarmed)) return false;

        expected.Id = entry.Id;
        pit.Ready |= 1 << side;
        return true;
    }

    /// <summary>
    /// One account may only occupy one live or spawning bout.
    /// </summary>
    ArenaPit? Fighting(string key) => _pits.FirstOrDefault(p => p.Fight?.Fighters.Any(e => e.Player == key) == true);

    /// <summary>
    /// Drop a reservation or concede one's current fight, preserving unrelated pits.
    /// </summary>
    bool Withdraw(World world, string key)
    {
        if (Fighting(key) is { Fight: { } bout } active)
        {
            int side = bout.Fighters[0].Player == key ? 1 : 0;
            Finish(world, active, bout, side, "FF");
            return true;
        }

        int number = Number(key);
        if (book.Event.Locked && _pits.FirstOrDefault(p => p.Side(number) >= 0 && p.Second > 0) is { } pit)
        {
            Award(world, pit, 1 - pit.Side(number), "FF", true);
            return true;
        }

        bool removed = _pits.Any(p => p.Queue.RemoveAll(e => e.Player == key) > 0);
        return book.Event.Phase == "open" && book.Event.Roster.RemoveAll(e => e.Player == key) > 0 || removed;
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
    /// A tournament locks the venue. Casual challenges otherwise reserve only their own court.
    /// </summary>
    internal bool Reserved(World world, CharacterId id)
    {
        foreach (var pit in _pits)
            if (pit.Inside(world, id)) return book.Event.Locked || pit.Busy(world);

        return false;
    }

    /// <summary>
    /// Registration times use wall time, fights use simulation time.
    /// </summary>
    static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    #endregion

    #region Tournament

    /// <summary>
    /// Handle moderator commands. Pause and cancel affect every tournament court. Replay and decisions target one pairing.
    /// </summary>
    internal bool Admin(World world, string action)
    {
        if (string.IsNullOrWhiteSpace(action) || action.Length > 128 || action.Any(char.IsControl)) return false;

        var series = book.Event;
        var words = action.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words is ["pit", var court, var first, var second, .. var decision])
        {
            if (!series.Locked || !int.TryParse(court, out int id) || !int.TryParse(first, out int a) || !int.TryParse(second, out int b)) return false;

            var target = _pits.FirstOrDefault(p => p.Number == id && p.First == a && p.Second == b);
            if (target == null || b <= 0) return false;
            if (decision is ["replay"]) return Replay(world, target);
            if (decision is not ["win" or "dq", var entrant, ..] || !int.TryParse(entrant, out int slot) || target.Side(slot) < 0) return false;

            words = decision;
        }

        return Apply(world, series, words);
    }

    /// <summary>
    /// Apply a chat command or a desk decision after validating that the selected pit is still hosting the same pair.
    /// </summary>
    bool Apply(World world, ArenaSeries series, string[] words)
    {
        switch (words)
        {
            case ["cancel"] when series.Phase != "closed":
                if (series.Locked) ResetAll(world, true);
                series.Phase = "closed";
                series.Pairs.Clear();
                return true;
            case ["pause"] when series.Phase == "running":
                ResetAll(world, false);
                series.Phase = "paused";
                return true;
            case ["resume"] when series.Phase == "paused":
                series.Phase = "running";
                return true;
            case ["replay"] when series.Locked:
                return Replay(world, _pits.FirstOrDefault(p => p.First != 0));
            case ["replay", var location] when series.Locked && int.TryParse(location, out int pitNumber):
                return Replay(world, _pits.FirstOrDefault(p => p.Number == pitNumber));
            case ["win" or "dq", var number, .. var reason] when series.Locked && int.TryParse(number, out int n) && reason.Length > 0:
                var pit = _pits.FirstOrDefault(p => p.Side(n) >= 0 && p.Second > 0);
                if (pit == null) return false;

                int side = pit.Side(n);
                Reset(world, pit);
                Award(world, pit, words[0] == "win" ? side : 1 - side, words[0] + " " + string.Join(' ', reason), true);
                return true;
            default:
                if (words[0] == "start" && _pits.Any(p => p.Busy(world))) return false;
                return ArenaDesk.Configure(book, words, Now());
        }
    }

    /// <summary>
    /// Reset only the requested pairing, keeping its roster slots assigned.
    /// </summary>
    bool Replay(World world, ArenaPit? pit)
    {
        if (pit == null || pit.First == 0) return false;

        Reset(world, pit);
        return true;
    }

    /// <summary>
    /// Keep surviving courts intact across tier changes. Released pairings are still in the unresolved draw.
    /// </summary>
    internal void Configure(World world, TownSite? site, int tier)
    {
        for (int i = _pits.Count - 1; i >= 0; i--)
        {
            var pit = _pits[i];
            if (site != null && pit.Number <= HubArena.Count(tier) && HubArena.Placed(world, pit.Number)) continue;

            Reset(world, pit);
            _pits.RemoveAt(i);
        }

        if (site == null) return;

        for (int number = 1; number <= HubArena.Count(tier); number++)
        {
            if (!HubArena.Placed(world, number) || _pits.Any(p => p.Number == number)) continue;

            _pits.Add(new(number, site.Position));
        }

        _pits.Sort((a, b) => a.Number.CompareTo(b.Number));
    }

    /// <summary>
    /// Referee every active bout each tick. Schedule waiting pairs once per second.
    /// </summary>
    internal void Step(World world, PopulationSystem population, TownSite? site)
    {
        var series = book.Event;
        if (site == null)
        {
            if (series.Phase == "running") series.Phase = "paused";
            if (_pits.Count > 0) Configure(world, null, 0);
            return;
        }

        foreach (var pit in _pits)
        {
            if (pit.Fight is not { } bout) continue;
            if (pit.Pending) EngagePending(world, population.Data, pit, bout);
            else Referee(world, population.Data, pit, bout);
        }

        if (world.Tick < _next || _pits.Count == 0) return;
        _next = world.Tick + (long)Math.Ceiling(1 / world.TickSeconds);

        if (series.Phase == "open" && series.Start > 0 && Now() >= series.Start)
        {
            if (_pits.Any(p => p.Busy(world))) return;
            if (series.Roster.Count >= 2) series.Begin(book);
            else series.Phase = "closed";
        }

        if (series.Locked) Tournament(world, population, site);
        else Ranked(world, population, site);
    }

    /// <summary>
    /// Match only fighters who are still standing inside the same pit.
    /// </summary>
    void Ranked(World world, PopulationSystem population, TownSite site)
    {
        foreach (var pit in _pits)
        {
            var queue = pit.Queue;
            if (queue.Count == 0) continue;

            queue.RemoveAll(e => !Available(world, population.Data, pit, e, false));
            if (queue.Count >= 2 && !pit.Busy(world) && Start(world, population, site, pit, queue[0], queue[1], false))
                queue.RemoveRange(0, 2);
        }
    }

    /// <summary>
    /// Assign unclaimed pairs in draw order. Do not start a new round halfway through the dispatch loop.
    /// </summary>
    void Tournament(World world, PopulationSystem population, TownSite site)
    {
        var series = book.Event;
        int round = series.Round;
        foreach (var pit in _pits) pit.Queue.Clear();
        foreach (var pit in _pits)
        {
            if (!series.Locked || series.Round != round) break;
            if (pit.Busy(world)) continue;
            if (pit.First == 0 && !Assign(pit, series)) continue;
            if (series.Phase == "running") Call(world, population, site, pit);
        }
    }

    /// <summary>
    /// Assignments survive removal of completed pairs from the public list.
    /// </summary>
    bool Assign(ArenaPit pit, ArenaSeries series)
    {
        for (int i = 0; i + 1 < series.Pairs.Count; i += 2)
        {
            int first = series.Pairs[i];
            if (_pits.Any(p => p.First == first)) continue;

            pit.First = first;
            pit.Second = series.Pairs[i + 1];
            return true;
        }

        return false;
    }

    /// <summary>
    /// Byes and house exhibitions advance locally. All human fighters must check in.
    /// </summary>
    void Call(World world, PopulationSystem population, TownSite site, ArenaPit pit)
    {
        var series = book.Event;
        if (pit.Second == 0)
        {
            Award(world, pit, 0, "—", true);
            return;
        }

        var left = series.Roster[pit.First - 1];
        var right = series.Roster[pit.Second - 1];
        if (left.House > 0 && right.House > 0)
        {
            Award(world, pit, Random.Shared.Next(left.House + right.House) < left.House ? 0 : 1, "NPC");
            return;
        }

        if (left.House > 0) pit.Ready |= 1;
        else if ((pit.Ready & 1) != 0 && !Available(world, population.Data, pit, left, series.Unarmed)) pit.Ready &= ~1;
        if (right.House > 0) pit.Ready |= 2;
        else if ((pit.Ready & 2) != 0 && !Available(world, population.Data, pit, right, series.Unarmed)) pit.Ready &= ~2;

        if (pit.Ready == 3 && !Start(world, population, site, pit, left, right, true)) pit.Ready = 0;
    }

    /// <summary>
    /// Check location and any conflicting spar before calling a player.
    /// </summary>
    bool Available(World world, PopulationData data, ArenaPit pit, ArenaEntry entry, bool unarmed) =>
        Eligible(world, data, entry, unarmed) && pit.Inside(world, entry.Id) && world.Players.Sparring.Opponent(entry.Id.Slot) is null;

    /// <summary>
    /// Advance just this pairing. A best-of-three final may call the same two players again.
    /// </summary>
    void Award(World world, ArenaPit pit, int side, string reason, bool deciding = false)
    {
        var series = book.Event;
        int winner = side == 0 ? pit.First : pit.Second;
        int round = series.Round;
        series.Award(book, winner, reason, deciding);

        if (series.Round == round && series.Pairs.Contains(winner)) pit.Ready = 0;
        else pit.Release();

        if (!series.Locked) world.PostAll(Loc.Tr("Arena champion: {1}", book.Champions[0]));
    }

    #endregion

    #region Combat

    /// <summary>
    /// Each court may retire an NPC in the same commit.
    /// </summary>
    readonly List<CharacterId> _retiring = [];

    /// <summary>
    /// Start focused melee. A summoned opponent exists only for this match.
    /// </summary>
    bool Start(World world, PopulationSystem population, TownSite site, ArenaPit pit, ArenaEntry a, ArenaEntry b, bool tournament)
    {
        if (world.SystemOf<CombatSystem>() is not { } combat || pit.Fight != null) return false;

        int seconds = tournament ? book.Event.Seconds : 180;
        var bout = new ArenaFight(a, b, tournament, world.Tick + (long)Math.Ceiling(seconds / world.TickSeconds));
        var npc = a.House > 0 ? a : b;
        if (npc.House > 0)
        {
            if (!Summon(world, population, site, pit, npc, npc == a ? b : a, tournament && book.Event.Unarmed)) return false;

            pit.Pending = true;
        }
        else if (!Engage(world, population.Data, combat, pit, bout)) return false;

        pit.Fight = bout;
        return true;
    }

    /// <summary>
    /// Spawned characters must reach both character buffers before ordering melee.
    /// </summary>
    void EngagePending(World world, PopulationData data, ArenaPit pit, ArenaFight bout)
    {
        if (world.SystemOf<CombatSystem>() is not { } combat || !Engage(world, data, combat, pit, bout))
        {
            Reset(world, pit);
            return;
        }

        pit.Pending = false;
    }

    /// <summary>
    /// Recheck both characters after any spawn and arm both orders at once.
    /// </summary>
    bool Engage(World world, PopulationData data, CombatSystem combat, ArenaPit pit, ArenaFight bout)
    {
        foreach (var e in bout.Fighters)
        {
            if (e.House > 0 ? !Standing(world, e.Id) : !Available(world, data, pit, e, bout.Tournament && book.Event.Unarmed))
                return false;
        }

        return world.Players.Sparring.StartRing(world, combat, bout);
    }

    /// <summary>
    /// House opponents use ordinary fighter templates from the loaded game. Spawn on the far side of the circle.
    /// </summary>
    bool Summon(World world, PopulationSystem population, TownSite site, ArenaPit pit, ArenaEntry npc, ArenaEntry player, bool unarmed)
    {
        string template = npc.House switch { 1 => "510-gamedata.base", 2 => "1227-gamedata.base", _ => "54290-rebirth.mod" };
        int faction = population.Data.FactionOfSite(site.Index);
        if (faction < 0 || population.Data.Db.Find(template) is null) return false;

        var position = world.Characters.Next[player.Id.Slot].Position;
        var at = new Vector2(pit.Centre.X, pit.Centre.Z + (position.Z > pit.Centre.Z ? -65 : 65));
        npc.Id = population.SpawnSandbox(world, template, at, player: false, faction: faction);
        if (!Standing(world, npc.Id))
        {
            _retiring.Add(npc.Id);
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
    void Referee(World world, PopulationData data, ArenaPit pit, ArenaFight bout)
    {
        if (bout.Interrupted)
        {
            Reset(world, pit);
            return;
        }

        for (int i = 0; i < 2; i++)
        {
            var entry = bout.Fighters[i];
            if (bout.Health[i] <= 0)
            {
                Finish(world, pit, bout, 1 - i, "KO");
                return;
            }

            if (!Standing(world, entry.Id) || entry.House == 0 && !Eligible(world, data, entry, bout.Tournament && book.Event.Unarmed))
            {
                Reset(world, pit);
                return;
            }

            if (pit.Inside(world, entry.Id)) bout.Outside[i] = 0;
            else if (bout.Outside[i] == 0)
            {
                bout.Outside[i] = world.Tick;
                if (entry.House == 0 && world.Players.OfCharacter(world.Characters.Cold(entry.Id.Slot)!) is { } clan)
                    world.Post(clan, Loc.Tr("Return to the ring within five seconds."));
            }
            else if ((world.Tick - bout.Outside[i]) * world.TickSeconds >= 5)
            {
                Finish(world, pit, bout, 1 - i, "OUT");
                return;
            }
        }

        if (world.Tick < bout.End) return;
        if (bout.Health[0] == bout.Health[1]) Reset(world, pit);
        else Finish(world, pit, bout, bout.Health[0] > bout.Health[1] ? 0 : 1, "HP");
    }

    /// <summary>
    /// Credit account progress separately from the one-time tournament purse.
    /// </summary>
    void Finish(World world, ArenaPit pit, ArenaFight bout, int side, string reason)
    {
        var winner = bout.Fighters[side];
        var loser = bout.Fighters[1 - side];
        Reset(world, pit);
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

        if (bout.Tournament) Award(world, pit, side, reason);
        else world.PostAll(Loc.Tr("Arena winner: {1}", winner.Name));
    }

    /// <summary>
    /// First win per opponent level.
    /// </summary>
    internal static int HousePrize(int difficulty) => difficulty switch { 1 => 500, 2 => 1500, _ => 3000 };

    /// <summary>
    /// Stop the tournament globally on pause or cancellation.
    /// </summary>
    void ResetAll(World world, bool release)
    {
        foreach (var pit in _pits)
        {
            Reset(world, pit);
            if (release) pit.Release();
        }
    }

    /// <summary>
    /// Stop this court alone, including a summoned opponent awaiting its first tick.
    /// </summary>
    void Reset(World world, ArenaPit pit)
    {
        pit.Ready = 0;
        if (pit.Fight is not { } bout) return;

        if (!pit.Pending && world.SystemOf<CombatSystem>() is { } combat)
            world.Players.Sparring.EndRing(world, combat, bout);
        foreach (var fighter in bout.Fighters)
            if (fighter.House > 0) _retiring.Add(fighter.Id);

        pit.Pending = false;
        pit.Fight = null;
    }

    /// <summary>
    /// Omit every temporary opponent, including those still spawning or awaiting removal.
    /// </summary>
    internal bool Temporary(CharacterId id)
    {
        foreach (var pit in _pits)
        {
            if (pit.Fight is not { } bout) continue;
            foreach (var fighter in bout.Fighters)
                if (fighter.House > 0 && fighter.Id == id) return true;
        }

        return _retiring.Contains(id);
    }

    /// <summary>
    /// Release temporary characters before squad membership is refreshed.
    /// </summary>
    internal void Commit(World world)
    {
        foreach (var id in _retiring)
            if (world.Characters.TryResolveNext(id, out _)) Deaths.RemoveBody(world, id);

        _retiring.Clear();
    }

    #endregion

    #region Publication

    /// <summary>
    /// One immutable snapshot shared between seats.
    /// </summary>
    internal ArenaView? Board { get; private set; }

    /// <summary>
    /// Only the requesting seat receives its own roster position and queue membership.
    /// </summary>
    internal int Number(string key) => book.Event.Phase == "closed" ? 0 : book.Event.Roster.FindIndex(e => e.Player == key) + 1;

    /// <summary>
    /// The ranked queue is keyed by account even when two fighters share a name.
    /// </summary>
    internal bool Queued(string key) => _pits.Any(p => p.Queue.Any(e => e.Player == key));

    /// <summary>
    /// The viewer's own bout, check-in or queue. Do not send account keys with the public draw.
    /// </summary>
    internal int Location(string key)
    {
        int number = Number(key);
        return Fighting(key)?.Number ?? _pits.FirstOrDefault(p => p.Side(number) >= 0 || p.Queue.Any(e => e.Player == key))?.Number ?? 0;
    }

    /// <summary>
    /// Includes the spawn tick before official melee starts.
    /// </summary>
    internal bool InFight(string key) => Fighting(key) != null;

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
        if (!open || _pits.Count == 0)
        {
            Board = null;
            return;
        }

        var series = book.Event;
        var pits = _pits.Select(p => p.View(world)).ToArray();
        var main = pits[0];
        var standings = book.Records.Values
            .Where(r => r.Wins > 0 || r.House > 0 || r.Title != "")
            .OrderByDescending(r => r.Wins)
            .Take(64)
            .Select(r => r.Name + " / " + r.Wins + "   " + r.Title);
        Board = new(series.Name, series.Phase, series.Capacity, series.Prize, series.Seconds, series.Start, series.Deadline, series.ClanLimit,
            series.Draw, series.Unarmed, series.BestOfThree, series.Round, series.LeftWins, series.RightWins,
            [.. series.Roster.Select(e => e.Name)], [.. series.Pairs], [.. series.Results], [.. standings], [.. book.Champions],
            [.. _pits.SelectMany(p => p.Queue).Select(e => e.Name)], main.Left, main.Right,
            main.LeftHp, main.RightHp, main.Remaining, main.Ready) { Pits = pits };
    }

    #endregion
}
