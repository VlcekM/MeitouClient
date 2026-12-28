using Meitou.Simulation.Factions;

namespace Meitou.Simulation.Dialogue;

/// <summary>
/// The tags a squad's memory holds about a character (docs/game/dialogue.md "Squad memory"): the long-term ones are the editor's
/// <c>CharacterPerceptionTags_LongTerm</c> (DC 23 HAS_TAG reads them), the short-term ones the exe's <c>CharacterPerceptionTags_ShortTerm</c> (named
/// by its debug dump <c>FUN_140675680</c>). Bit = 1 &lt;&lt; tag.
/// </summary>
public static class MemoryTag
{
    /// <summary>
    /// The long-term tags (<c>CharacterPerceptionTags_LongTerm</c>).
    /// </summary>
    public const int None = 0, Intruder = 1, Lifesaver = 2, FreedMe = 3, StoleFromMe = 4, Captor = 5, Friendly = 6,
        DefeatedMySquad = 7, SquadLostToMe = 8,
        KilledMyFriend = 9, ScrewedThisGuy = 10;
    /// <summary>
    /// The short-term tags the dump names (<c>CharacterPerceptionTags_ShortTerm</c>).
    /// </summary>
    public const int Aggressor = 2, TempAlly = 3, TempEnemy = 4, Criminal = 7;
    /// <summary>
    /// Short-term tag 6 (unnamed in the dump): the squad looted or stripped the character; its NPC looting finder skips it (docs/game/carry-loot.md
    /// "NPC looting").
    /// </summary>
    public const int Looted = 6;
    /// <summary>
    /// DC 52 I_LOVE_THIS_GUY's long-term mask (lifesaver, freed me) and DC 53 I_HATE_THIS_GUY's (stole from me, captor, defeated my squad, killed my
    /// friend).
    /// </summary>
    public const uint LoveMask = 0xc, HateMask = 0x2b0;
    /// <summary>
    /// The grudge test of the put-in-bed desire (<c>FUN_140599390</c>, <b>Verified</b>): long-term tags 1, 4, 5, 7, 8, 9, 10 and short-term tags 1,
    /// 2, 4, 5, 7.
    /// </summary>
    public const uint GrudgeLongMask = 0x7b2, GrudgeShortMask = 0xb6;
}

/// <summary>
/// The squads' memories of characters (the original's <c>platoon+0x98</c>, docs/game/dialogue.md "Squad memory"): per squad and character a time and
/// two tag sets. A player-faction character's long-term tags and time live in one entry the squad keeps for the whole player faction
/// (<c>FUN_140671840</c>); its short-term tags stay per character, and the squad's temporary ally flag for the player is one bool (<c>platoon memory
/// +0x28</c>). Each human faction (<see cref="Player.PlayerFaction.Ordinal"/>) has its own such entry and flag; the first's are the original's, the
/// others' are Meitou's and saved in the clans' sidecar (docs/formats/save.md "Clans"). Times are game hours. Hashed by the dialogue system; saved
/// on the squad's platoon (the original's keys, <c>taglong</c> / <c>tagshort</c> / <c>tagtime</c>; <see cref="Saving.MemorySave"/>) and kept by the
/// platoon while its squad is out of the world (<see cref="Take"/>, <see cref="Restore"/>).
/// </summary>
public sealed class SquadMemory
{
    /// <summary>
    /// One squad's memory of one character: the game hour of the last note and the long-term and short-term tag bits.
    /// </summary>
    public sealed class Entry
    {
        /// <summary>
        /// Game hours of the last note.
        /// </summary>
        public double Time;
        /// <summary>
        /// The long-term and short-term tag bits (bit = 1 &lt;&lt; tag).
        /// </summary>
        public uint Long, Short;
    }

    /// <summary>
    /// Orders character ids by slot, then generation.
    /// </summary>
    static int CompareIds(CharacterId a, CharacterId b) => a.Slot != b.Slot ? a.Slot.CompareTo(b.Slot) : a.Generation.CompareTo(b.Generation);

    /// <summary>
    /// The entries per squad and character, sorted for the hash and save order.
    /// </summary>
    readonly SortedDictionary<(int Squad, CharacterId Who), Entry> _entries = new(Comparer<(int, CharacterId)>.Create((a, b) =>
        a.Item1 != b.Item1 ? a.Item1.CompareTo(b.Item1) : CompareIds(a.Item2, b.Item2)));
    /// <summary>
    /// The same entries hashed, for the lookups (the relation tests make several per pair of characters); the sorted map keeps the hash and
    /// save order.
    /// </summary>
    readonly Dictionary<(int Squad, CharacterId Who), Entry> _index = [];
    /// <summary>
    /// Per human faction (by <see cref="Player.PlayerFaction.Ordinal"/>) and squad: the squad's entry for the whole faction (long-term tags and
    /// time). Ordered by faction first, so the first faction's entries come in the squads' order alone, as they always did.
    /// </summary>
    readonly SortedDictionary<(int Faction, int Squad), Entry> _player = [];
    /// <summary>
    /// The (faction, squad) pairs with the TEMP_ALLY flag for that human faction.
    /// </summary>
    readonly SortedSet<(int Faction, int Squad)> _tempPlayerAlly = [];
    /// <summary>
    /// Squads holding a TEMP_ENEMY tag on someone: the aggro scan's gate (a derived index, not hashed).
    /// </summary>
    readonly SortedSet<int> _tempEnemySquads = [];
    /// <summary>
    /// The number of own entries (<see cref="_entries"/>) each squad holds, kept with them: what <see cref="Forget"/> compares with
    /// <see cref="ForgetAbove"/> (a derived index, not hashed).
    /// </summary>
    readonly Dictionary<int, int> _counts = [];
    /// <summary>
    /// How many squads hold more than <see cref="ForgetAbove"/> own entries: <see cref="Forget"/> erases nothing while none does.
    /// </summary>
    int _crowded;
    /// <summary>
    /// At most the earliest time of an entry with short-term tags, own or a faction's (+infinity: none): lowered by every write
    /// (<see cref="Noted"/>), made exact by each fade pass. No entry's tags can fade before this time's (<see cref="Due"/>), so <see cref="Age"/>
    /// skips the pass until then.
    /// </summary>
    double _shortFloor = double.PositiveInfinity;
    /// <summary>
    /// Earliest possible time of a crowded squad's entry outside <see cref="_protected"/>. A squad crossing the threshold forces a fresh pass.
    /// </summary>
    double _entryFloor = double.PositiveInfinity;
    /// <summary>
    /// Overdue entries retained because their characters were played. Only these need another look before the next expiry.
    /// </summary>
    readonly List<(int Squad, CharacterId Who)> _protected = [];
    /// <summary>
    /// Removals collected before changing any squad's count. A crowded squad loses all its expired entries in the same pass.
    /// </summary>
    readonly List<(int Squad, CharacterId Who)> _forgotten = [];

    /// <summary>
    /// Whether the memory holds nothing that is hashed.
    /// </summary>
    public bool IsEmpty => _entries.Count == 0 && _player.Count == 0 && _tempPlayerAlly.Count == 0;

    /// <summary>
    /// The entry a lookup finds (<c>FUN_140673a90</c>): the squad's player entry for a player-faction character, else the character's own; null:
    /// never remembered.
    /// </summary>
    public Entry? Find(World world, int squad, CharacterId who) => Read(world, squad, who).Found;

    /// <summary>
    /// <see cref="HasShort"/>'s tag bits and <see cref="Find"/>'s entry from one lookup, for a test that needs several of them: the short-term tags
    /// of the character's own entry, with TEMP_ALLY of a player-faction character the squad's player flag; (0, null) when the squad or the character
    /// is not there.
    /// </summary>
    public (uint Short, Entry? Found) Read(World world, int squad, CharacterId who)
    {
        if (squad < 0 || !world.Characters.TryResolveNext(who, out int s) || world.Characters.Cold(s) is not { } c) return (0, null);
        _index.TryGetValue((squad, who), out var own);
        uint tags = own?.Short ?? 0;
        if (world.Players.OfCharacter(c) is not { } human) return (tags, own);
        tags = tags & ~(1u << MemoryTag.TempAlly) | (_tempPlayerAlly.Contains((human.Ordinal, squad)) ? 1u << MemoryTag.TempAlly : 0);
        return (tags, _player.GetValueOrDefault((human.Ordinal, squad)));
    }

    /// <summary>
    /// A long-term tag and the time (<c>FUN_140673930</c>; tag 0 only remembers): what DA 19 REMEMBER_CHARACTER and the end of a player conversation
    /// (<c>FUN_140674830</c>) write.
    /// </summary>
    public void Remember(World world, int squad, CharacterId who, int tag)
    {
        if (squad < 0 || (uint)tag > 31 || !world.Characters.TryResolveNext(who, out int s) || world.Characters.Cold(s) is not { } c) return;
        var e = world.Players.OfCharacter(c) is { } human ? Get(_player, (human.Ordinal, squad)) : Own(squad, who);
        e.Long |= 1u << tag;
        e.Time = world.GameHours;
        Noted(e);
    }

    /// <summary>
    /// A short-term tag on the character's own entry and the time (<c>FUN_140674300</c>): never TEMP_ENEMY on a character of the squad's own faction;
    /// for a player-faction character TEMP_ALLY also sets the squad's player flag, and the squad's player entry, when there is one, takes the time.
    /// </summary>
    public void Flag(World world, int squad, CharacterId who, int tag)
    {
        if (squad < 0 || (uint)tag > 31 || !world.Characters.TryResolveNext(who, out int s) || world.Characters.Cold(s) is not { } c) return;
        if (tag == MemoryTag.TempEnemy && world.Squads.Find(squad) is { } q && q.Faction == c.Faction) return;
        var e = Own(squad, who);
        e.Short |= 1u << tag;
        e.Time = world.GameHours;
        Noted(e);
        if (tag == MemoryTag.TempEnemy) _tempEnemySquads.Add(squad);
        if (world.Players.OfCharacter(c) is not { } human) return;
        if (tag == MemoryTag.TempAlly) _tempPlayerAlly.Add((human.Ordinal, squad));
        if (!_player.TryGetValue((human.Ordinal, squad), out var p)) return;

        p.Time = world.GameHours;
        Noted(p);
    }

    /// <summary>
    /// Clears a short-term tag on the character's own entry (<c>FUN_1406788d0</c>, <b>Verified</b>), the mirror of <see cref="Flag"/>; the time
    /// stays. <see cref="AnyTempEnemy"/> stays right.
    /// </summary>
    public void ClearShort(int squad, CharacterId who, int tag)
    {
        if ((uint)tag <= 31) ClearShorts(squad, who, 1u << tag);
    }

    /// <summary>
    /// Clears every short-term tag on the character's own entry (<c>FUN_1406787d0</c>, <b>Verified</b>); the time, the long-term tags and the squad's
    /// player flag stay.
    /// </summary>
    public void ClearShort(int squad, CharacterId who) => ClearShorts(squad, who, uint.MaxValue);

    /// <summary>
    /// Clears the short-term tags in <paramref name="tags"/> on the character's own entry, keeping <see cref="AnyTempEnemy"/> right.
    /// </summary>
    void ClearShorts(int squad, CharacterId who, uint tags)
    {
        if (squad < 0 || !_index.TryGetValue((squad, who), out var e) || (e.Short & tags) is not (not 0 and var held)) return;
        e.Short &= ~tags;
        if ((held >> MemoryTag.TempEnemy & 1) != 0 && !_entries.Any(kv => kv.Key.Squad == squad && (kv.Value.Short >> MemoryTag.TempEnemy & 1) != 0))
            _tempEnemySquads.Remove(squad);
    }

    /// <summary>
    /// Clears TEMP_ALLY on the character (<c>FUN_1406788d0</c> with tag 3, <b>Verified</b>): for a player-faction character the squad's player flag
    /// too, which <see cref="Read"/> takes for its TEMP_ALLY.
    /// </summary>
    public void ClearTempAlly(World world, int squad, CharacterId who)
    {
        if (world.Characters.TryResolveNext(who, out int s) && world.Characters.Cold(s) is { } c && world.Players.OfCharacter(c) is { } human)
            _tempPlayerAlly.Remove((human.Ordinal, squad));
        ClearShort(squad, who, MemoryTag.TempAlly);
    }

    /// <summary>
    /// Clears a short-term tag on every character of <paramref name="faction"/> the squad remembers (<see cref="ClearShort"/> on each).
    /// </summary>
    public void ClearShortOfFaction(World world, int squad, int faction, int tag)
    {
        foreach (var who in Tagged(squad, tag))
            if (world.Characters.TryResolveNext(who, out int s) && world.Characters.Cold(s)?.Faction == faction) ClearShort(squad, who, tag);
    }

    /// <summary>
    /// Clears a short-term tag on every character the squad remembers (<c>FUN_140671e70</c>, <b>Verified</b>; <see cref="ClearShort"/> on each).
    /// </summary>
    public void ClearShortOfAll(int squad, int tag)
    {
        foreach (var who in Tagged(squad, tag)) ClearShort(squad, who, tag);
    }

    /// <summary>
    /// The characters the squad holds short-term <paramref name="tag"/> on, in a list of their own.
    /// </summary>
    List<CharacterId> Tagged(int squad, int tag)
    {
        List<CharacterId> tagged = [];
        if (squad < 0 || (uint)tag > 31) return tagged;

        foreach (var ((q, who), e) in _entries)
            if (q == squad && (e.Short >> tag & 1) != 0) tagged.Add(who);
        return tagged;
    }

    /// <summary>
    /// Whether the squad holds short-term <paramref name="tag"/> on the character (<c>FUN_140678830</c>): TEMP_ALLY on a player-faction character is
    /// the squad's player flag.
    /// </summary>
    public bool HasShort(World world, int squad, CharacterId who, int tag) => (Read(world, squad, who).Short >> tag & 1) != 0;

    /// <summary>
    /// The hours since the squad last noted the character (<c>FUN_140673290</c>); 9999.99 when it never did.
    /// </summary>
    public double HoursSince(World world, int squad, CharacterId who) => Find(world, squad, who) is { } e ? world.GameHours - e.Time : 9999.99;

    /// <summary>
    /// Copies a squad's memory to another (<c>FUN_1405e85e0</c>, a character separating into a new squad, DA 28). Engine reading: the entries are
    /// copied as they are.
    /// </summary>
    public void Copy(int from, int to)
    {
        foreach (var ((squad, who), e) in _entries.Where(kv => kv.Key.Squad == from).ToArray())
            Store((to, who), new Entry { Time = e.Time, Long = e.Long, Short = e.Short });
        foreach (var ((faction, squad), p) in _player.Where(kv => kv.Key.Squad == from).ToArray())
            Noted(_player[(faction, to)] = new Entry { Time = p.Time, Long = p.Long, Short = p.Short });
        foreach (var (faction, _) in _tempPlayerAlly.Where(f => f.Squad == from).ToArray()) _tempPlayerAlly.Add((faction, to));
        if (_tempEnemySquads.Contains(from)) _tempEnemySquads.Add(to);
    }

    /// <summary>
    /// Short-term tags fade (<c>FUN_1406724e0</c>, the platoon slow step): an entry whose whole hours since its last write exceed
    /// <see cref="FadeAfterHours"/> loses all its short tags; its long tags and time stay. The squad's player TEMP_ALLY flag is not touched. Then
    /// <see cref="Forget"/>. Each tick, as the original; a pass whose rule can hold for no entry yet is skipped (<see cref="_shortFloor"/>,
    /// <see cref="_crowded"/>, <see cref="_entryFloor"/>), so the outcome is that of a pass every tick.
    /// </summary>
    public void Age(World world)
    {
        List<int>? lost = null;
        if (Due(world.GameHours, _shortFloor, FadeAfterHours)) Fade(world, ref lost);
        if (_crowded > 0) Forget(world, ref lost);

        if (lost is not null) DropTempEnemies(lost);
    }

    /// <summary>
    /// Takes the squads of <paramref name="lost"/> that hold no TEMP_ENEMY tag any more out of <see cref="_tempEnemySquads"/>.
    /// </summary>
    void DropTempEnemies(List<int> lost)
    {
        var holding = new HashSet<int>();
        foreach (var (key, entry) in _entries)
            if ((entry.Short >> MemoryTag.TempEnemy & 1) != 0) holding.Add(key.Squad);

        foreach (int squad in lost)
            if (!holding.Contains(squad)) _tempEnemySquads.Remove(squad);
    }

    /// <summary>
    /// The whole game hours after its last write past which an entry's short-term tags fade (<c>FUN_1406724e0</c>).
    /// </summary>
    const int FadeAfterHours = 6;

    /// <summary>
    /// The size above which a memory forgets its old entries, and the age in game hours from which they go (<c>FUN_1406724e0</c>, <b>Verified</b>:
    /// 0x28 and 0x30).
    /// </summary>
    const int ForgetAbove = 40, ForgetAfterHours = 48;

    /// <summary>
    /// Whether the whole hours from <paramref name="time"/> to <paramref name="now"/> exceed <paramref name="hours"/>, the test of
    /// <see cref="Fade"/> and <see cref="Forget"/>. Asked of a floor at most every entry's time, false means false for every entry: the difference
    /// never grows as the time grows, and the conversion to whole hours saturates (.NET 9 on), so it never grows either.
    /// </summary>
    static bool Due(double now, double time, int hours) => (int)(now - time) > hours;

    /// <summary>
    /// The fade of <see cref="Age"/>: clears the short-term tags of every entry, own or a faction's, that is <see cref="Due"/>, noting each squad
    /// that so lost a TEMP_ENEMY tag in <paramref name="lost"/>, drops faded tagless own entries for played-faction characters (whose long-term tags
    /// live in <see cref="_player"/>), and sets <see cref="_shortFloor"/> to the earliest time of the tags left.
    /// </summary>
    void Fade(World world, ref List<int>? lost)
    {
        double floor = double.PositiveInfinity;
        List<(int Squad, CharacterId Who)>? fadedPlayed = null;
        foreach (var (key, e) in _entries)
        {
            if (e.Short != 0 && Due(world.GameHours, e.Time, FadeAfterHours))
            {
                if ((e.Short >> MemoryTag.TempEnemy & 1) != 0) (lost ??= []).Add(key.Squad);
                e.Short = 0;
                if (e.Long == 0 && Played(world, key.Who)) (fadedPlayed ??= []).Add(key);
            }

            if (e.Short != 0 && e.Time < floor) floor = e.Time;
        }

        if (fadedPlayed is not null)
        {
            foreach (var key in fadedPlayed) Drop(key);
        }

        foreach (var e in _player.Values)
        {
            if (e.Short != 0 && Due(world.GameHours, e.Time, FadeAfterHours)) e.Short = 0;
            if (e.Short != 0 && e.Time < floor) floor = e.Time;
        }

        _shortFloor = floor;
    }

    /// <summary>
    /// A memory of more than <see cref="ForgetAbove"/> entries erases each entry older than <see cref="ForgetAfterHours"/> hours whose character is
    /// not one of the player's faction (or no longer resolves), all tags with it (<c>FUN_1406724e0</c> with <c>FUN_1409fdfe0</c>, <b>Verified</b>).
    /// A protected character leaving a played faction or disappearing can make an entry eligible on any tick.
    /// </summary>
    void Forget(World world, ref List<int>? lost)
    {
        if (Due(world.GameHours, _entryFloor, ForgetAfterHours)) FindExpired(world);
        else if (_protected.Count != 0) RecheckProtected(world);
        else return;

        foreach (var key in _forgotten)
        {
            if (_entries.TryGetValue(key, out var e) && (e.Short >> MemoryTag.TempEnemy & 1) != 0) (lost ??= []).Add(key.Squad);
            Drop(key);
        }

        _forgotten.Clear();
    }

    /// <summary>
    /// Separates overdue played entries from the next expiry so one protected memory cannot trigger a full scan every tick.
    /// </summary>
    void FindExpired(World world)
    {
        _protected.Clear();
        _entryFloor = double.PositiveInfinity;

        foreach (var (key, entry) in _entries)
        {
            if (_counts[key.Squad] <= ForgetAbove) continue;

            if (!Due(world.GameHours, entry.Time, ForgetAfterHours))
            {
                if (entry.Time < _entryFloor) _entryFloor = entry.Time;

                continue;
            }

            if (Played(world, key.Who)) _protected.Add(key);
            else _forgotten.Add(key);
        }
    }

    /// <summary>
    /// Rechecks the same keys in order. A refresh or replacement already lowered the floor through <see cref="Noted"/>.
    /// </summary>
    void RecheckProtected(World world)
    {
        int kept = 0;
        for (int i = 0; i < _protected.Count; i++)
        {
            var key = _protected[i];
            if (!_index.TryGetValue(key, out var entry) || _counts[key.Squad] <= ForgetAbove) continue;
            if (!Due(world.GameHours, entry.Time, ForgetAfterHours)) continue;

            if (Played(world, key.Who)) _protected[kept++] = key;
            else _forgotten.Add(key);
        }

        _protected.RemoveRange(kept, _protected.Count - kept);
    }

    /// <summary>
    /// Whether <paramref name="who"/> resolves to a character of a played faction: an entry <see cref="Forget"/> keeps.
    /// </summary>
    static bool Played(World world, CharacterId who) =>
        world.Characters.TryResolveNext(who, out int slot) && world.Characters.Cold(slot) is { } c && world.Players.IsPlayed(c.Faction);

    /// <summary>
    /// Whether the squad holds a TEMP_ENEMY tag on any character (the aggro scan skips the per-target lookup for squads that do not).
    /// </summary>
    public bool AnyTempEnemy(int squad) => squad >= 0 && _tempEnemySquads.Contains(squad);

    /// <summary>
    /// Whether <paramref name="squad"/> holds the short-term <see cref="MemoryTag.TempEnemy"/> tag on any living member of
    /// <paramref name="faction"/> (<c>FUN_14079cbe0</c> checks short-term tag 4 via <c>FUN_140678960</c> on the active squad's leader; Meitou checks
    /// any member of <paramref name="faction"/> outside <see cref="Squad.Dead"/>). Fast path: false without scanning squads when the squad holds no
    /// <see cref="MemoryTag.TempEnemy"/> tag.
    /// </summary>
    public bool HasTempEnemyOfFaction(World world, int squad, int faction)
    {
        if (squad < 0 || faction < 0 || !_tempEnemySquads.Contains(squad)) return false;

        foreach (var q in world.Squads.OfFaction(faction))
        {
            if (q.Dead) continue;
            foreach (var member in q.Members)
                if (_index.TryGetValue((squad, member), out var e) && (e.Short >> MemoryTag.TempEnemy & 1) != 0) return true;
        }

        return false;
    }

    /// <summary>
    /// A squad's memory as plain data (null when it has none): what a platoon keeps while its squad is out of the world and what a save writes
    /// (<see cref="Saving.MemorySave"/>).
    /// </summary>
    public SquadMemoryData? Snapshot(int squad)
    {
        if (squad < 0) return null;

        SquadMemoryData? data = null;
        int left = _counts.GetValueOrDefault(squad);
        if (left > 0)
        {
            foreach (var ((q, who), e) in _entries)
            {
                if (q != squad) continue;

                (data ??= new()).Entries.Add(new SquadMemoryData.Item(who, e.Time, e.Long, e.Short));
                if (--left == 0) break;
            }
        }

        foreach (int faction in FactionsOf(squad)) AddFaction(data ??= new(), faction, squad);

        return data;
    }

    /// <summary>
    /// Every squad's <see cref="Snapshot"/> at once, by squad (a squad with nothing has none): one pass over the memory, where a
    /// <see cref="Snapshot"/> per squad walks all of it each time. Each squad's data is what its <see cref="Snapshot"/> would be.
    /// </summary>
    internal Dictionary<int, SquadMemoryData> Snapshots()
    {
        var all = new Dictionary<int, SquadMemoryData>();
        foreach (var ((squad, who), e) in _entries)
            if (squad >= 0) DataOf(all, squad).Entries.Add(new SquadMemoryData.Item(who, e.Time, e.Long, e.Short));

        foreach (var (squad, faction) in SquadFactions()) AddFaction(DataOf(all, squad), faction, squad);

        return all;
    }

    /// <summary>
    /// The squad's data in <paramref name="all"/>, made when it has none yet.
    /// </summary>
    static SquadMemoryData DataOf(Dictionary<int, SquadMemoryData> all, int squad)
    {
        if (!all.TryGetValue(squad, out var data)) all[squad] = data = new SquadMemoryData();
        return data;
    }

    /// <summary>
    /// What the squad keeps for one human faction that holds an entry or a TEMP_ALLY flag for it (<see cref="FactionsOf"/>), into
    /// <paramref name="data"/>: the first faction's as <see cref="SquadMemoryData.Player"/> and <see cref="SquadMemoryData.TempAlly"/>, any other's as
    /// an item of <see cref="SquadMemoryData.Others"/>.
    /// </summary>
    void AddFaction(SquadMemoryData data, int faction, int squad)
    {
        var held = _player.GetValueOrDefault((faction, squad)) is { } e
            ? new SquadMemoryData.Item(CharacterId.None, e.Time, e.Long, e.Short)
            : (SquadMemoryData.Item?)null;
        bool tempAlly = _tempPlayerAlly.Contains((faction, squad));
        if (faction != 0)
        {
            data.Others.Add(new SquadMemoryData.FactionItem(faction, held, tempAlly));
            return;
        }

        if (held is not null) data.Player = held;
        if (tempAlly) data.TempAlly = true;
    }

    /// <summary>
    /// Every (squad, human faction) pair of a squad not below 0 with an entry or a TEMP_ALLY flag for that faction, sorted by squad, then faction:
    /// each squad's factions in <see cref="FactionsOf"/>'s order.
    /// </summary>
    SortedSet<(int Squad, int Faction)> SquadFactions()
    {
        var pairs = new SortedSet<(int Squad, int Faction)>();
        foreach (var (faction, squad) in _player.Keys)
            if (squad >= 0) pairs.Add((squad, faction));
        foreach (var (faction, squad) in _tempPlayerAlly)
            if (squad >= 0) pairs.Add((squad, faction));

        return pairs;
    }

    /// <summary>
    /// The human factions (by ordinal, in order) that hold an entry or a TEMP_ALLY flag for <paramref name="squad"/>.
    /// </summary>
    IEnumerable<int> FactionsOf(int squad)
    {
        var withEntry = _player.Keys.Where(k => k.Squad == squad).Select(k => k.Faction);
        var withFlag = _tempPlayerAlly.Where(k => k.Squad == squad).Select(k => k.Faction);
        return withEntry.Union(withFlag).Order();
    }

    /// <summary>
    /// Drops every memory entry and TEMP_ALLY flag for human faction ordinal <paramref name="ordinal"/> (used when a clan dissolves).
    /// </summary>
    public void DropFaction(int ordinal)
    {
        foreach (var key in _player.Keys.Where(k => k.Faction == ordinal).ToArray()) _player.Remove(key);
        _tempPlayerAlly.RemoveWhere(k => k.Faction == ordinal);
    }

    /// <summary>
    /// Drops all memory entries belonging to squads that no longer exist in <paramref name="world"/> (permanently despawned, wiped, discarded or
    /// disbanded squads).
    /// </summary>
    internal void PruneRemovedSquads(World world)
    {
        if (IsEmpty) return;

        List<(int Squad, CharacterId Who)>? goneEntries = null;
        foreach (var key in _entries.Keys)
        {
            if (world.Squads.Find(key.Squad) is null) (goneEntries ??= []).Add(key);
        }

        if (goneEntries is not null)
        {
            foreach (var key in goneEntries) Drop(key);
        }

        List<(int Faction, int Squad)>? gonePlayer = null;
        foreach (var key in _player.Keys)
        {
            if (world.Squads.Find(key.Squad) is null) (gonePlayer ??= []).Add(key);
        }

        if (gonePlayer is not null)
        {
            foreach (var key in gonePlayer) _player.Remove(key);
        }

        if (_tempPlayerAlly.Count > 0)
        {
            List<(int Faction, int Squad)>? goneAllies = null;
            foreach (var key in _tempPlayerAlly)
            {
                if (world.Squads.Find(key.Squad) is null) (goneAllies ??= []).Add(key);
            }

            if (goneAllies is not null)
            {
                foreach (var key in goneAllies) _tempPlayerAlly.Remove(key);
            }
        }

        if (_tempEnemySquads.Count > 0)
        {
            List<int>? goneEnemies = null;
            foreach (int id in _tempEnemySquads)
            {
                if (world.Squads.Find(id) is null) (goneEnemies ??= []).Add(id);
            }

            if (goneEnemies is not null)
            {
                foreach (int id in goneEnemies) _tempEnemySquads.Remove(id);
            }
        }
    }

    /// <summary>
    /// <see cref="Snapshot"/> and forget: the squad leaves the world and its platoon keeps the memory.
    /// </summary>
    public SquadMemoryData? Take(int squad)
    {
        var data = Snapshot(squad);
        if (data is null) return null;
        foreach (var item in data.Entries) Drop((squad, item.Who));
        foreach (var key in _player.Keys.Where(k => k.Squad == squad).ToArray()) _player.Remove(key);
        _tempPlayerAlly.RemoveWhere(k => k.Squad == squad);
        _tempEnemySquads.Remove(squad);
        return data;
    }

    /// <summary>
    /// Puts a snapshot into the memory of <paramref name="squad"/> (replacing what it holds about the same characters).
    /// </summary>
    public void Restore(int squad, SquadMemoryData? data)
    {
        if (squad < 0 || data is null) return;
        foreach (var item in data.Entries)
        {
            Store((squad, item.Who), new Entry { Time = item.Time, Long = item.Long, Short = item.Short });
            if ((item.Short >> MemoryTag.TempEnemy & 1) != 0) _tempEnemySquads.Add(squad);
        }
        if (data.Player is { } p) Noted(_player[(0, squad)] = new Entry { Time = p.Time, Long = p.Long, Short = p.Short });
        if (data.TempAlly) _tempPlayerAlly.Add((0, squad));
        foreach (var other in data.Others)
        {
            if (other.Entry is { } e) Noted(_player[(other.Faction, squad)] = new Entry { Time = e.Time, Long = e.Long, Short = e.Short });
            if (other.TempAlly) _tempPlayerAlly.Add((other.Faction, squad));
        }
    }

    /// <summary>
    /// The squad's own entry for <paramref name="who"/>, made when there is none (its time and tags for the caller to write, then
    /// <see cref="Noted"/>).
    /// </summary>
    Entry Own(int squad, CharacterId who)
    {
        if (_index.TryGetValue((squad, who), out var e)) return e;

        e = new Entry();
        AddOwn((squad, who), e);
        return e;
    }

    /// <summary>
    /// Puts a whole own entry at <paramref name="key"/>, in place of any there, and notes it (<see cref="Noted"/>).
    /// </summary>
    void Store((int Squad, CharacterId Who) key, Entry e)
    {
        if (_index.ContainsKey(key)) _entries[key] = _index[key] = e;
        else AddOwn(key, e);

        Noted(e);
    }

    /// <summary>
    /// Adds a new own entry at <paramref name="key"/> to both maps and counts it for its squad (<see cref="_counts"/>).
    /// </summary>
    void AddOwn((int Squad, CharacterId Who) key, Entry e)
    {
        _entries[key] = _index[key] = e;
        Count(key.Squad, 1);
    }

    /// <summary>
    /// Takes the own entry at <paramref name="key"/> out of both maps and its squad's count; nothing when there is none.
    /// </summary>
    void Drop((int Squad, CharacterId Who) key)
    {
        if (!_index.Remove(key)) return;

        _entries.Remove(key);
        Count(key.Squad, -1);
    }

    /// <summary>
    /// Moves a squad's own entry count by <paramref name="by"/>, keeping <see cref="_crowded"/>; a count of 0 is dropped.
    /// </summary>
    void Count(int squad, int by)
    {
        int before = _counts.GetValueOrDefault(squad);
        int after = before + by;
        if (after == 0) _counts.Remove(squad);
        else _counts[squad] = after;

        if (before <= ForgetAbove && after > ForgetAbove)
        {
            _crowded++;
            _entryFloor = double.NegativeInfinity;
        }
        else if (before > ForgetAbove && after <= ForgetAbove) _crowded--;
    }

    /// <summary>
    /// Lowers <see cref="_entryFloor"/> and, for an entry with short-term tags, <see cref="_shortFloor"/> to the time just written to
    /// <paramref name="e"/> (own or a faction's): every write of a time or tag calls it, so each floor stays at most the time it stands for.
    /// </summary>
    void Noted(Entry e)
    {
        if (e.Time < _entryFloor) _entryFloor = e.Time;
        if (e.Short != 0 && e.Time < _shortFloor) _shortFloor = e.Time;
    }

    /// <summary>
    /// The entry of <paramref name="key"/> in <paramref name="map"/>, made when there is none.
    /// </summary>
    static Entry Get<TKey>(SortedDictionary<TKey, Entry> map, TKey key) where TKey : notnull
    {
        if (!map.TryGetValue(key, out var e)) map[key] = e = new Entry();
        return e;
    }

    /// <summary>
    /// Adds the entries, the player entries and the TEMP_ALLY squads in their sorted order to the world hash; nothing while empty.
    /// </summary>
    public void Hash(ref StateHasher hasher)
    {
        if (IsEmpty) return;
        hasher.Add(0x4D656D6F);
        foreach (var ((squad, who), e) in _entries)
        {
            hasher.Add(squad);
            hasher.Add(who);
            hasher.Add(e.Time);
            hasher.Add((ulong)e.Long);
            hasher.Add((ulong)e.Short);
        }
        foreach (var ((faction, squad), e) in _player)
        {
            if (faction != 0) continue;

            hasher.Add(squad);
            hasher.Add(e.Time);
            hasher.Add((ulong)e.Long);
            hasher.Add((ulong)e.Short);
        }
        foreach (var (faction, squad) in _tempPlayerAlly)
        {
            if (faction == 0) hasher.Add(squad);
        }

        HashOtherFactions(ref hasher);
    }

    /// <summary>
    /// Adds the entries and TEMP_ALLY flags of the human factions after the first, each after its ordinal (nothing for a single player's game).
    /// </summary>
    void HashOtherFactions(ref StateHasher hasher)
    {
        foreach (var ((faction, squad), e) in _player)
        {
            if (faction == 0) continue;

            hasher.Add(faction);
            hasher.Add(squad);
            hasher.Add(e.Time);
            hasher.Add((ulong)e.Long);
            hasher.Add((ulong)e.Short);
        }
        foreach (var (faction, squad) in _tempPlayerAlly)
        {
            if (faction == 0) continue;

            hasher.Add(faction);
            hasher.Add(squad);
        }
    }
}

/// <summary>
/// One squad's memory as plain data (<see cref="SquadMemory.Snapshot"/>): an item per remembered character (game hours of the last note, long-term
/// and short-term tag bits), the item the squad keeps for the whole player faction (<c>Who</c> none) and its TEMP_ALLY flag for the player
/// (docs/game/dialogue.md "Squad memory").
/// </summary>
public sealed class SquadMemoryData
{
    /// <summary>
    /// One remembered character: its id (none for the player entry), the game hour of the last note and its tag bits.
    /// </summary>
    public readonly record struct Item(CharacterId Who, double Time, uint Long, uint Short);

    /// <summary>
    /// An item per remembered character.
    /// </summary>
    public List<Item> Entries { get; } = [];
    /// <summary>
    /// The squad's entry for the whole player faction; null: none.
    /// </summary>
    public Item? Player { get; set; }
    /// <summary>
    /// The squad's TEMP_ALLY flag for the player.
    /// </summary>
    public bool TempAlly { get; set; }

    /// <summary>
    /// What the squad keeps for one human faction after the first (<see cref="SquadMemory"/>): the faction's ordinal, its entry (null: none) and its
    /// TEMP_ALLY flag. <see cref="Player"/> and <see cref="TempAlly"/> are the first faction's.
    /// </summary>
    public readonly record struct FactionItem(int Faction, Item? Entry, bool TempAlly);

    /// <summary>
    /// The entry and flag the squad keeps for each human faction after the first.
    /// </summary>
    public List<FactionItem> Others { get; } = [];

    /// <summary>
    /// A copy that shares nothing with this one (the items are values).
    /// </summary>
    public SquadMemoryData Copy()
    {
        var copy = new SquadMemoryData { Player = Player, TempAlly = TempAlly };
        copy.Entries.AddRange(Entries);
        copy.Others.AddRange(Others);
        return copy;
    }
}
