using Meitou.Data.Save;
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
/// platoon while its squad is out of the world (<see cref="Take"/>, <see cref="Restore"/>). What a loaded save's squad remembers of people not made
/// since waits by their handle (<see cref="Meet"/>).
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

    #region Tags

    /// <summary>
    /// The comparer shared by every squad's character map, preserving the hash and save order.
    /// </summary>
    static readonly IComparer<CharacterId> ById = Comparer<CharacterId>.Create(DialogueSystem.CompareIds);

    /// <summary>
    /// A squad's own entries plus the factions for which it has an entry or a TEMP_ALLY flag.
    /// </summary>
    sealed class Group
    {
        /// <summary>
        /// Entries sorted for hashing, snapshots and save files.
        /// </summary>
        internal readonly SortedDictionary<CharacterId, Entry> Own = new(ById);

        /// <summary>
        /// Faction ordinals in snapshot order.
        /// </summary>
        internal readonly SortedSet<int> Factions = [];

        /// <summary>
        /// What the squad remembers of people of the loaded save not made yet, in the save's order.
        /// </summary>
        internal readonly List<SquadMemoryData.AbsentItem> Absent = [];

        /// <summary>
        /// Whether nothing is left to remember.
        /// </summary>
        internal bool IsEmpty => Own.Count == 0 && Factions.Count == 0 && Absent.Count == 0;
    }

    /// <summary>
    /// Keeping entries together lets an expiry, squad removal or platoon unload visit just that squad.
    /// </summary>
    readonly SortedDictionary<int, Group> _groups = [];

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
    /// Whether the memory holds nothing that is hashed.
    /// </summary>
    public bool IsEmpty => _groups.Count == 0;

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

        var human = world.Players.OfCharacter(c);
        var e = human is null ? Own(squad, who) : FactionEntry(squad, human.Ordinal);
        e.Long |= 1u << tag;
        e.Time = world.GameHours;
        Noted(squad, e, faction: human is not null);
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
        Noted(squad, e);

        if (tag == MemoryTag.TempEnemy) _tempEnemySquads.Add(squad);
        if (world.Players.OfCharacter(c) is not { } human) return;
        if (tag == MemoryTag.TempAlly) SetAlly(squad, human.Ordinal);
        if (!_player.TryGetValue((human.Ordinal, squad), out var p)) return;

        p.Time = world.GameHours;
        Noted(squad, p, faction: true);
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
        if ((held >> MemoryTag.TempEnemy & 1) != 0) RecheckEnemies(squad);
    }

    /// <summary>
    /// Clears TEMP_ALLY on the character (<c>FUN_1406788d0</c> with tag 3, <b>Verified</b>): for a player-faction character the squad's player flag
    /// too, which <see cref="Read"/> takes for its TEMP_ALLY.
    /// </summary>
    public void ClearTempAlly(World world, int squad, CharacterId who)
    {
        if (world.Characters.TryResolveNext(who, out int s) && world.Characters.Cold(s) is { } c && world.Players.OfCharacter(c) is { } human)
            ClearAlly(squad, human.Ordinal);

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
    /// Clears the long-term tag bits in <paramref name="mask"/> that <paramref name="squad"/> holds on <paramref name="faction"/> (its shared
    /// player-faction entry when human, plus any per-character entries of that faction). Drops entries that become empty.
    /// </summary>
    public void ClearLongOfFaction(World world, int squad, int faction, uint mask)
    {
        if (squad < 0 || faction < 0 || mask == 0 || !_groups.TryGetValue(squad, out var group)) return;

        if (world.Players.Of(faction) is { } human && _player.TryGetValue((human.Ordinal, squad), out var shared))
        {
            shared.Long &= ~mask;
            if (shared.Long == 0 && shared.Short == 0)
            {
                _player.Remove((human.Ordinal, squad));
                if (!_tempPlayerAlly.Contains((human.Ordinal, squad))) group.Factions.Remove(human.Ordinal);
            }
        }

        List<CharacterId>? empty = null;
        foreach (var (who, entry) in group.Own)
        {
            if ((entry.Long & mask) == 0) continue;
            if (!world.Characters.TryResolveNext(who, out int s) || world.Characters.Cold(s)?.Faction != faction) continue;

            entry.Long &= ~mask;
            if (entry.Long == 0 && entry.Short == 0) (empty ??= []).Add(who);
        }

        if (empty is not null)
        {
            foreach (var who in empty) Drop((squad, who));
        }

        if (_groups.TryGetValue(squad, out var remaining) && remaining.Own.Count == 0 && remaining.Factions.Count == 0) DropSquad(squad);
    }

    /// <summary>
    /// Clears <paramref name="shortMask"/> and <paramref name="longMask"/> on an unloaded platoon's <see cref="SquadMemoryData"/> for
    /// <paramref name="faction"/>; returns whether any entry changed.
    /// </summary>
    internal static bool ClearDataOfFaction(World world, SquadMemoryData data, int faction, uint shortMask, uint longMask)
    {
        if (faction < 0 || (shortMask == 0 && longMask == 0)) return false;

        bool changed = ClearDataFactionEntry(world, data, faction, shortMask, longMask);
        for (int i = data.Entries.Count - 1; i >= 0; i--)
        {
            var item = data.Entries[i];
            if ((item.Short & shortMask) == 0 && (item.Long & longMask) == 0) continue;
            if (!world.Characters.TryResolveNext(item.Who, out int s) || world.Characters.Cold(s)?.Faction != faction) continue;

            uint nextShort = item.Short & ~shortMask, nextLong = item.Long & ~longMask;
            if (nextShort == 0 && nextLong == 0) data.Entries.RemoveAt(i);
            else data.Entries[i] = item with { Long = nextLong, Short = nextShort };
            changed = true;
        }

        return changed;
    }

    /// <summary>
    /// Clears <paramref name="shortMask"/> and <paramref name="longMask"/> on the human-faction entry of <paramref name="data"/>, if any.
    /// </summary>
    static bool ClearDataFactionEntry(World world, SquadMemoryData data, int faction, uint shortMask, uint longMask)
    {
        if (world.Players.Of(faction) is not { } human) return false;

        if (human.Ordinal == 0)
        {
            if (data.Player is not { } p || ((p.Short & shortMask) == 0 && (p.Long & longMask) == 0)) return false;

            uint nextShort = p.Short & ~shortMask, nextLong = p.Long & ~longMask;
            data.Player = nextShort == 0 && nextLong == 0 ? null : p with { Long = nextLong, Short = nextShort };
            return true;
        }

        for (int i = data.Others.Count - 1; i >= 0; i--)
        {
            var other = data.Others[i];
            if (other.Faction != human.Ordinal || other.Entry is not { } e) continue;
            if ((e.Short & shortMask) == 0 && (e.Long & longMask) == 0) return false;

            uint nextShort = e.Short & ~shortMask, nextLong = e.Long & ~longMask;
            var nextEntry = nextShort == 0 && nextLong == 0 ? (SquadMemoryData.Item?)null : e with { Long = nextLong, Short = nextShort };
            if (nextEntry is null && !other.TempAlly) data.Others.RemoveAt(i);
            else data.Others[i] = other with { Entry = nextEntry };
            return true;
        }

        return false;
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
        if (squad < 0 || (uint)tag > 31 || !_groups.TryGetValue(squad, out var group)) return tagged;

        foreach (var (who, e) in group.Own)
            if ((e.Short >> tag & 1) != 0) tagged.Add(who);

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
        if (from == to || !_groups.TryGetValue(from, out var group)) return;

        foreach (var (who, e) in group.Own) Store((to, who), new Entry { Time = e.Time, Long = e.Long, Short = e.Short });

        foreach (int faction in group.Factions)
        {
            if (_player.TryGetValue((faction, from), out var p))
                StoreFaction(to, faction, new Entry { Time = p.Time, Long = p.Long, Short = p.Short });

            if (_tempPlayerAlly.Contains((faction, from))) SetAlly(to, faction);
        }

        AddAbsent(to, [.. group.Absent]);
        if (_tempEnemySquads.Contains(from)) _tempEnemySquads.Add(to);
    }

    #endregion

    #region Ageing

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
    /// Short-term tags to recheck, including faction entries.
    /// </summary>
    readonly MemoryDeadlines _fade = new(FadeAfterHours);

    /// <summary>
    /// Crowded squads with potentially expiring entries.
    /// </summary>
    readonly MemoryDeadlines _forget = new(ForgetAfterHours);

    /// <summary>
    /// Overdue entries retained because their characters were played. Only these need another look before the next expiry.
    /// </summary>
    readonly HashSet<(int Squad, CharacterId Who)> _protected = [];

    /// <summary>
    /// Removals collected before changing any squad's count. A crowded squad loses all its expired entries in the same pass.
    /// </summary>
    readonly List<(int Squad, CharacterId Who)> _forgotten = [];

    /// <summary>
    /// Short-term tags fade (<c>FUN_1406724e0</c>, the platoon slow step): an entry whose whole hours since its last write exceed
    /// <see cref="FadeAfterHours"/> loses all its short tags; its long tags and time stay. The squad's player TEMP_ALLY flag is not touched. Then
    /// <see cref="Forget"/>. Each tick, as the original. The queues skip squads whose entries cannot be due yet.
    /// </summary>
    public void Age(World world)
    {
        while (_fade.TryTake(world.GameHours, out int squad)) Fade(world, squad);

        Forget(world);
    }

    /// <summary>
    /// Clears overdue short tags on both kinds of entry. Played characters with no long tags lose their own entry too. The player's shared
    /// TEMP_ALLY flag is independent of the entry's short bits.
    /// </summary>
    void Fade(World world, int squad)
    {
        var group = _groups[squad];
        foreach (var (who, entry) in group.Own)
        {
            if (FadeEntry(world, squad, entry) && entry.Long == 0 && Played(world, who)) _forgotten.Add((squad, who));
        }

        foreach (int faction in group.Factions)
            if (_player.TryGetValue((faction, squad), out var entry)) FadeEntry(world, squad, entry);

        DropForgotten();
        RecheckEnemies(squad);
    }

    /// <summary>
    /// Fades an entry or includes its time in the squad's next deadline.
    /// </summary>
    bool FadeEntry(World world, int squad, Entry entry)
    {
        if (entry.Short == 0) return false;

        if (!_fade.Due(world.GameHours, entry.Time))
        {
            _fade.Note(squad, entry.Time);
            return false;
        }

        entry.Short = 0;
        return true;
    }

    /// <summary>
    /// A memory of more than <see cref="ForgetAbove"/> entries erases each entry older than <see cref="ForgetAfterHours"/> hours whose character is
    /// not one of the player's faction (or no longer resolves), all tags with it (<c>FUN_1406724e0</c> with <c>FUN_1409fdfe0</c>, <b>Verified</b>).
    /// A protected character leaving a played faction or disappearing can make an entry eligible on any tick.
    /// </summary>
    void Forget(World world)
    {
        RecheckProtected(world);
        while (_forget.TryTake(world.GameHours, out int squad))
        {
            foreach (var (who, entry) in _groups[squad].Own)
            {
                if (!_forget.Due(world.GameHours, entry.Time))
                {
                    _forget.Note(squad, entry.Time);
                    continue;
                }

                // Previously protected entries have already been checked, including any queued for removal this pass.
                var key = (squad, who);
                if (_protected.Contains(key)) continue;

                if (Played(world, who)) _protected.Add(key);
                else _forgotten.Add(key);
            }
        }

        DropForgotten();
    }

    /// <summary>
    /// Recheck overdue played characters before discovering new expirations. A large batch of expired NPCs never enters this per-tick set.
    /// </summary>
    void RecheckProtected(World world)
    {
        if (_protected.Count == 0) return;

        foreach (var key in _protected)
        {
            if (_groups[key.Squad].Own.Count <= ForgetAbove || !_forget.Due(world.GameHours, _index[key].Time))
            {
                // Refreshed, no longer crowded, or the clock went backwards. Use the actual time when eligible again.
                Noted(key.Squad, _index[key]);
                _protected.Remove(key);
            }
            else if (!Played(world, key.Who)) _forgotten.Add(key);
        }
    }

    /// <summary>
    /// Apply all removals only once the pass has decided them against the original counts.
    /// </summary>
    void DropForgotten()
    {
        foreach (var key in _forgotten) Drop(key);

        _forgotten.Clear();
    }

    /// <summary>
    /// The squad may have lost its last TEMP_ENEMY flag.
    /// </summary>
    void RecheckEnemies(int squad)
    {
        if (!_tempEnemySquads.Contains(squad)) return;

        if (_groups.TryGetValue(squad, out var group))
        {
            foreach (var entry in group.Own.Values)
                if ((entry.Short >> MemoryTag.TempEnemy & 1) != 0) return;
        }

        _tempEnemySquads.Remove(squad);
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

    #endregion

    #region Snapshots and removal

    /// <summary>
    /// Squads with newly added memories also need checking on the next prune, even if a mod added them after the squad disappeared.
    /// </summary>
    readonly HashSet<int> _pruneCandidates = [];

    /// <summary>
    /// Squad registry and removal count at the last prune.
    /// </summary>
    (SquadRegistry? Registry, int Cursor) _pruned;

    /// <summary>
    /// A squad's memory as plain data (null when it has none): what a platoon keeps while its squad is out of the world and what a save writes
    /// (<see cref="Saving.MemorySave"/>).
    /// </summary>
    public SquadMemoryData? Snapshot(int squad) => squad >= 0 && _groups.TryGetValue(squad, out var group)
        ? SnapshotOf(squad, group)
        : null;

    /// <summary>
    /// Every squad's <see cref="Snapshot"/> at once, by squad (a squad with nothing has none).
    /// </summary>
    internal Dictionary<int, SquadMemoryData> Snapshots()
    {
        var all = new Dictionary<int, SquadMemoryData>(_groups.Count);
        foreach (var (squad, group) in _groups)
            if (squad >= 0) all.Add(squad, SnapshotOf(squad, group));

        return all;
    }

    /// <summary>
    /// Freezes the squad's own characters in slot and generation order and the player entries in faction order.
    /// </summary>
    SquadMemoryData SnapshotOf(int squad, Group group)
    {
        var data = new SquadMemoryData();
        data.Entries.EnsureCapacity(group.Own.Count);
        foreach (var (who, entry) in group.Own)
            data.Entries.Add(new SquadMemoryData.Item(who, entry.Time, entry.Long, entry.Short));

        foreach (int faction in group.Factions) AddFaction(data, faction, squad);

        data.Absent.AddRange(group.Absent);
        return data;
    }

    /// <summary>
    /// Adds the faction's entry and TEMP_ALLY flag to <paramref name="data"/>. The first uses <see cref="SquadMemoryData.Player"/> and
    /// <see cref="SquadMemoryData.TempAlly"/>, others an item of <see cref="SquadMemoryData.Others"/>.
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
    /// Drops every memory entry and TEMP_ALLY flag for human faction ordinal <paramref name="ordinal"/> (used when a clan dissolves).
    /// </summary>
    public void DropFaction(int ordinal)
    {
        foreach (var key in _player.Keys.Where(k => k.Faction == ordinal).ToArray())
        {
            _player.Remove(key);
            ClearAlly(key.Squad, ordinal);
        }

        foreach (var key in _tempPlayerAlly.Where(k => k.Faction == ordinal).ToArray()) ClearAlly(key.Squad, ordinal);
    }

    /// <summary>
    /// Drops all memory entries belonging to squads that no longer exist in <paramref name="world"/> (permanently despawned, wiped, discarded or
    /// disbanded squads). Check every group on first use and after a gap in the removal history.
    /// </summary>
    internal void PruneRemovedSquads(World world)
    {
        var registry = world.Squads;
        if (_pruned.Registry != registry || !registry.TryRemovedSince(_pruned.Cursor, _pruneCandidates))
            _pruneCandidates.UnionWith(_groups.Keys);

        foreach (int id in _pruneCandidates)
            if (registry.Find(id) is null) DropSquad(id);

        _pruneCandidates.Clear();
        _pruned = (registry, registry.Removals);
    }

    /// <summary>
    /// <see cref="Snapshot"/> and forget: the squad leaves the world and its platoon keeps the memory.
    /// </summary>
    public SquadMemoryData? Take(int squad)
    {
        var data = Snapshot(squad);
        if (data is not null) DropSquad(squad);

        return data;
    }

    /// <summary>
    /// Clears all derived indexes for a squad along with its tags.
    /// </summary>
    void DropSquad(int squad)
    {
        if (!_groups.Remove(squad, out var group)) return;

        foreach (var who in group.Own.Keys)
        {
            _index.Remove((squad, who));
            _protected.Remove((squad, who));
        }

        foreach (int faction in group.Factions)
        {
            _player.Remove((faction, squad));
            _tempPlayerAlly.Remove((faction, squad));
        }

        _tempEnemySquads.Remove(squad);
        _absentSquads.Remove(squad);
        _fade.Cancel(squad);
        _forget.Cancel(squad);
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

        if (data.Player is { } p) StoreFaction(squad, 0, new Entry { Time = p.Time, Long = p.Long, Short = p.Short });
        if (data.TempAlly) SetAlly(squad, 0);

        foreach (var other in data.Others)
        {
            if (other.Entry is { } e) StoreFaction(squad, other.Faction, new Entry { Time = e.Time, Long = e.Long, Short = e.Short });
            if (other.TempAlly) SetAlly(squad, other.Faction);
        }

        AddAbsent(squad, data.Absent);
    }

    /// <summary>
    /// Registers the squad on first use, including a squad holding only a TEMP_ALLY flag.
    /// </summary>
    Group GroupOf(int squad)
    {
        if (_groups.TryGetValue(squad, out var group)) return group;

        _pruneCandidates.Add(squad);
        return _groups[squad] = new Group();
    }

    /// <summary>
    /// The squad's own entry for <paramref name="who"/>, made when there is none (its time and tags for the caller to write, then
    /// <see cref="Noted"/>).
    /// </summary>
    Entry Own(int squad, CharacterId who)
    {
        if (_index.TryGetValue((squad, who), out var entry)) return entry;

        entry = new Entry();
        Put((squad, who), entry);
        return entry;
    }

    /// <summary>
    /// Puts a whole own entry at <paramref name="key"/>, in place of any there, and notes it (<see cref="Noted"/>).
    /// </summary>
    void Store((int Squad, CharacterId Who) key, Entry entry)
    {
        Put(key, entry);
        Noted(key.Squad, entry);
    }

    /// <summary>
    /// Updates both indexes. Crossing the crowding threshold makes all the squad's existing entries candidates at the next pass.
    /// </summary>
    void Put((int Squad, CharacterId Who) key, Entry entry)
    {
        var own = GroupOf(key.Squad).Own;
        int before = own.Count;
        own[key.Who] = _index[key] = entry;
        if (before == ForgetAbove && own.Count > before) _forget.Note(key.Squad, double.NegativeInfinity);
    }

    /// <summary>
    /// Drops one character's own entry from both indexes and the pending expiry checks.
    /// </summary>
    void Drop((int Squad, CharacterId Who) key)
    {
        var group = _groups[key.Squad];
        group.Own.Remove(key.Who);
        _index.Remove(key);
        _protected.Remove(key);
        if (group.Own.Count <= ForgetAbove) _forget.Cancel(key.Squad);
        if (group.IsEmpty) DropSquad(key.Squad);
    }

    /// <summary>
    /// A short-term write can bring the next fade forward, a character's write in a crowded squad its next expiry check.
    /// </summary>
    void Noted(int squad, Entry entry, bool faction = false)
    {
        if (entry.Short != 0) _fade.Note(squad, entry.Time);
        if (!faction && _groups[squad].Own.Count > ForgetAbove) _forget.Note(squad, entry.Time);
    }

    /// <summary>
    /// The faction entry, made when there is none.
    /// </summary>
    Entry FactionEntry(int squad, int faction)
    {
        if (_player.TryGetValue((faction, squad), out var entry)) return entry;

        entry = new Entry();
        StoreFaction(squad, faction, entry);
        return entry;
    }

    /// <summary>
    /// Puts a faction entry including any short-term tags from a save or a split.
    /// </summary>
    void StoreFaction(int squad, int faction, Entry entry)
    {
        GroupOf(squad).Factions.Add(faction);
        _player[(faction, squad)] = entry;
        Noted(squad, entry, faction: true);
    }

    /// <summary>
    /// The TEMP_ALLY flag can exist independently of a faction entry.
    /// </summary>
    void SetAlly(int squad, int faction)
    {
        GroupOf(squad).Factions.Add(faction);
        _tempPlayerAlly.Add((faction, squad));
    }

    /// <summary>
    /// Removes the flag and any group that loses its final piece of information.
    /// </summary>
    void ClearAlly(int squad, int faction)
    {
        _tempPlayerAlly.Remove((faction, squad));
        if (_player.ContainsKey((faction, squad)) || !_groups.TryGetValue(squad, out var group)) return;

        group.Factions.Remove(faction);
        if (group.IsEmpty) DropSquad(squad);
    }

    #endregion

    #region People not made yet

    /// <summary>
    /// The squads that remember someone not made yet (a derived index, not hashed).
    /// </summary>
    readonly SortedSet<int> _absentSquads = [];

    /// <summary>
    /// Adds to what the squad remembers of people not made yet.
    /// </summary>
    void AddAbsent(int squad, List<SquadMemoryData.AbsentItem> items)
    {
        if (items.Count == 0) return;

        GroupOf(squad).Absent.AddRange(items);
        _absentSquads.Add(squad);
    }

    /// <summary>
    /// The squads remember as themselves the people who are in the world now: <paramref name="inWorld"/> gives the characters a handle names, one or
    /// every member of a squad; none while they are not made.
    /// </summary>
    internal void Meet(Func<Hand, List<CharacterId>> inWorld)
    {
        foreach (int squad in _absentSquads.ToArray())
        {
            var absent = _groups[squad].Absent;
            absent.RemoveAll(item =>
            {
                var met = inWorld(item.Who);
                foreach (var who in met) Merge((squad, who), item);

                return met.Count > 0;
            });
            if (absent.Count == 0) _absentSquads.Remove(squad);
        }
    }

    /// <summary>
    /// Adds what the squad remembered of a person to its own entry: every tag of both, the later time.
    /// </summary>
    void Merge((int Squad, CharacterId Who) key, in SquadMemoryData.AbsentItem item)
    {
        var entry = Own(key.Squad, key.Who);
        entry.Time = Math.Max(entry.Time, item.Time);
        entry.Long |= item.Long;
        entry.Short |= item.Short;
        Noted(key.Squad, entry);
        if ((entry.Short >> MemoryTag.TempEnemy & 1) != 0) _tempEnemySquads.Add(key.Squad);
    }

    #endregion

    #region Hash

    /// <summary>
    /// Adds the entries, the player entries and the TEMP_ALLY squads in their sorted order to the world hash; nothing while empty.
    /// </summary>
    public void Hash(ref StateHasher hasher)
    {
        if (IsEmpty) return;
        hasher.Add(0x4D656D6F);
        foreach (var (squad, group) in _groups)
        {
            foreach (var (who, e) in group.Own)
            {
                hasher.Add(squad);
                hasher.Add(who);
                hasher.Add(e.Time);
                hasher.Add((ulong)e.Long);
                hasher.Add((ulong)e.Short);
            }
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
        HashAbsent(ref hasher);
    }

    /// <summary>
    /// Adds what the squads remember of people not made yet (nothing when everyone is).
    /// </summary>
    void HashAbsent(ref StateHasher hasher)
    {
        foreach (int squad in _absentSquads)
        {
            foreach (var item in _groups[squad].Absent)
            {
                hasher.Add(squad);
                hasher.Add(item.Who.C);
                hasher.Add(item.Who.I);
                hasher.Add(item.Time);
                hasher.Add((ulong)item.Long);
                hasher.Add((ulong)item.Short);
            }
        }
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

    #endregion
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
    /// What a loaded save's squad remembers of someone not made yet: the handle as saved (a character's, or the original's key of a whole squad), the
    /// game hour of the last note and the tag bits.
    /// </summary>
    public readonly record struct AbsentItem(Hand Who, double Time, uint Long, uint Short);

    /// <summary>
    /// An item per remembered character or squad of the save that is not made yet.
    /// </summary>
    public List<AbsentItem> Absent { get; } = [];

    /// <summary>
    /// A copy that shares nothing with this one (the items are values).
    /// </summary>
    public SquadMemoryData Copy()
    {
        var copy = new SquadMemoryData { Player = Player, TempAlly = TempAlly };
        copy.Entries.AddRange(Entries);
        copy.Others.AddRange(Others);
        copy.Absent.AddRange(Absent);
        return copy;
    }
}
