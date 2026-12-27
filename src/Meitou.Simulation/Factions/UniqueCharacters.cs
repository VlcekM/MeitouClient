using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Save;

namespace Meitou.Simulation.Factions;

/// <summary>
/// A unique character's state (docs/game/factions-squads-towns.md "Unique characters", <c>NPC is</c> values): 1 is also the state of one never made.
/// </summary>
public enum UniqueState : byte
{
    /// <summary>
    /// Dead (0).
    /// </summary>
    Dead = 0,
    /// <summary>
    /// Alive, or never made (1).
    /// </summary>
    Alive = 1,
    /// <summary>
    /// Imprisoned (2).
    /// </summary>
    Imprisoned = 2
}

/// <summary>
/// One CHARACTER record with <c>unique</c>: whether a squad made it, the live character, its state and whether the player was involved.
/// </summary>
public sealed class UniqueEntry
{
    /// <summary>
    /// A squad made it: no squad makes it again (it gets the replacement or nobody) until the entry is released.
    /// </summary>
    public bool Claimed { get; set; }
    /// <summary>
    /// The character while it is in the world (none: not in the world, or not made yet).
    /// </summary>
    public CharacterId Handle { get; set; } = CharacterId.None;
    /// <summary>
    /// The unique's state.
    /// </summary>
    public UniqueState State { get; set; } = UniqueState.Alive;
    /// <summary>
    /// The player killed, imprisoned or holds it.
    /// </summary>
    public bool Player { get; set; }
    /// <summary>
    /// Faction responsible for this capture or death, or -1 when unknown.
    /// </summary>
    internal int ResponsibleFaction { get; private set; } = -1;
    /// <summary>
    /// The handle a loaded save gave it, written back while its character has not been made in this world.
    /// </summary>
    public Hand SavedHandle { get; set; } = Hand.Null;
    /// <summary>
    /// The game hour the server's boss respawn started timing it (<see cref="Population.BossRespawn"/>; Meitou, saved as
    /// <see cref="UniqueCharacters.AwayKey"/>); -1 while untimed. Hashed only while set.
    /// </summary>
    public double AwaySince { get; set; } = -1;
    /// <summary>
    /// It was a human player's character while imprisoned: the boss respawn does not bring it back while alive in prison, only once dead (Meitou,
    /// saved as <see cref="UniqueCharacters.OwnKey"/>). Hashed only while set.
    /// </summary>
    public bool PlayersOwn { get; set; }
    /// <summary>
    /// The server's boss guards brought its guards to their boosted size once (<see cref="Population.BossGuards"/>; Meitou, saved as
    /// <see cref="UniqueCharacters.GuardsKey"/>): from then on they come back only by the respawn clock. Hashed only while set.
    /// </summary>
    public bool GuardsBoosted { get; set; }
    /// <summary>
    /// The game hour the server's boss guards first found its guards under their boosted size (<see cref="Population.BossGuards"/>; Meitou,
    /// saved as <see cref="UniqueCharacters.GuardsShortKey"/>); -1: at that size, or not looked at since. Hashed only while set.
    /// </summary>
    public double GuardsShortSince { get; set; } = -1;
    /// <summary>
    /// Not alive: dead or imprisoned. The one test of a unique that is gone, the campaigns' for a <c>special leader</c> (<c>FUN_1409c4ed0</c>: state
    /// 1 passes) and the boss respawn's.
    /// </summary>
    public bool Away => State != UniqueState.Alive;

    /// <summary>
    /// Keeps the original involvement flag and Meitou's faction attribution together.
    /// </summary>
    internal void SetPlayer(bool involved, int faction = -1)
    {
        Player = involved;
        ResponsibleFaction = involved ? faction : -1;
    }
}

/// <summary>
/// The original's <c>UniqueNPCManager</c> (docs/game/factions-squads-towns.md "Unique characters"): one map from unique CHARACTER record to its
/// <see cref="UniqueEntry"/>. Squad creation claims a free unique and makes the first <c>unique replacement spawn</c> (or nobody) for a claimed one;
/// a dead unique stays claimed and never comes back, but under a server's boss respawn (<see cref="Return"/>). Changed in serial phases only.
/// Saved in the CAMERA record (<c>usedUniques*</c>, docs/formats/save.md).
/// </summary>
public sealed class UniqueCharacters
{
    /// <summary>
    /// The entries by CHARACTER record id.
    /// </summary>
    readonly SortedDictionary<string, UniqueEntry> _entries = new(StringComparer.Ordinal);
    /// <summary>
    /// The record ids of the uniques in the world, by character.
    /// </summary>
    readonly Dictionary<CharacterId, string> _byHandle = [];
    /// <summary>
    /// Whether <see cref="SeedPrisoners"/> ran.
    /// </summary>
    bool _seeded;
    /// <summary>
    /// The factions of the dead uniques, queued for their prosperity drop (see <see cref="Died"/>).
    /// </summary>
    readonly List<int> _fallen = [];
    /// <summary>
    /// The uniques <see cref="SeedPrisoners"/> found in the templates' <c>prisoners</c>: imprisoned by the data, never brought back by the boss
    /// respawn.
    /// </summary>
    readonly HashSet<string> _prisoners = new(StringComparer.Ordinal);
    /// <summary>
    /// How many times each unique CHARACTER record has been returned for respawn by <see cref="Return"/> (persisted in saves as
    /// <see cref="RespawnsKey"/>).
    /// </summary>
    readonly SortedDictionary<string, int> _respawnCounts = new(StringComparer.Ordinal);

    /// <summary>
    /// Meitou's CAMERA key of <see cref="UniqueEntry.AwaySince"/>, then the CHARACTER id (a float of game hours; docs/formats/save.md).
    /// </summary>
    internal const string AwayKey = "meitou unique away ";
    /// <summary>
    /// Meitou's CAMERA key of <see cref="UniqueEntry.PlayersOwn"/>, then the CHARACTER id (a bool, written only while set).
    /// </summary>
    internal const string OwnKey = "meitou unique own ";
    /// <summary>
    /// Meitou's CAMERA key of <see cref="UniqueEntry.GuardsBoosted"/>, then the CHARACTER id (a bool, written only while set).
    /// </summary>
    internal const string GuardsKey = "meitou unique guards ";
    /// <summary>
    /// Meitou's CAMERA key of <see cref="UniqueEntry.GuardsShortSince"/>, then the CHARACTER id (a float of game hours, written only while set).
    /// </summary>
    internal const string GuardsShortKey = "meitou unique guards short ";
    /// <summary>
    /// Meitou's CAMERA key of <see cref="RespawnCount"/>, then the CHARACTER id (an int, written only while above 0).
    /// </summary>
    internal const string RespawnsKey = "meitou unique respawns ";

    /// <summary>
    /// CAMERA string alongside usedUniquesPlayer, indexed by the same save slot.
    /// </summary>
    internal const string FactionKey = "meitou unique faction ";

    /// <summary>
    /// The number of entries.
    /// </summary>
    public int Count => _entries.Count;
    /// <summary>
    /// Bumped by every change to a state or player flag (an entry made, released, dead, captured, freed, loaded or seeded): world states read it.
    /// </summary>
    public long Version { get; private set; }
    /// <summary>
    /// The entries in record id order.
    /// </summary>
    public IEnumerable<KeyValuePair<string, UniqueEntry>> All => _entries;
    /// <summary>
    /// The entry of a CHARACTER record; null when it has none.
    /// </summary>
    public UniqueEntry? Find(string recordId) => _entries.GetValueOrDefault(recordId);
    /// <summary>
    /// The state a query sees: an absent entry is alive (the original's default).
    /// </summary>
    public UniqueState StateOf(string recordId) => _entries.TryGetValue(recordId, out var e) ? e.State : UniqueState.Alive;
    /// <summary>
    /// Whether the unique is alive and free (<see cref="UniqueEntry.Away"/> false; an absent entry is).
    /// </summary>
    public bool IsAlive(string recordId) => !_entries.TryGetValue(recordId, out var e) || !e.Away;
    /// <summary>
    /// Whether the data imprisons the unique from the start (a template's <c>prisoners</c> unique, <see cref="SeedPrisoners"/>).
    /// </summary>
    public bool IsSeededPrisoner(string recordId) => _prisoners.Contains(recordId);
    /// <summary>
    /// Whether a squad made the unique (<see cref="UniqueEntry.Claimed"/>).
    /// </summary>
    public bool IsClaimed(string recordId) => _entries.TryGetValue(recordId, out var e) && e.Claimed;
    /// <summary>
    /// The unique record of a character in the world (null: not a tracked unique).
    /// </summary>
    public string? RecordOf(CharacterId id) => _byHandle.GetValueOrDefault(id);

    /// <summary>
    /// How many times the unique record <paramref name="recordId"/> has been returned for respawn by <see cref="Population.BossRespawn"/> (0 before
    /// its first respawn).
    /// </summary>
    public int RespawnCount(string recordId) => _respawnCounts.GetValueOrDefault(recordId);

    /// <summary>
    /// All unique records with a positive <see cref="RespawnCount"/>, in record id order.
    /// </summary>
    internal IEnumerable<KeyValuePair<string, int>> AllRespawnCounts => _respawnCounts;

    /// <summary>
    /// Whether a character in the world is a boss, as the server's boss rules mean it (the loot claim, no boss assassination): a tracked unique
    /// (<see cref="RecordOf"/>), a recruitable one and a unique animal too.
    /// </summary>
    public bool IsBoss(CharacterId id) => _byHandle.ContainsKey(id);

    /// <summary>
    /// Whether a record is a unique CHARACTER or ANIMAL_CHARACTER.
    /// </summary>
    public static bool IsUnique(GameRecord? record) => record is { Type: FcsRecordType.Character or FcsRecordType.AnimalCharacter }
            && record.GetBool("unique");

    /// <summary>
    /// The entry of a record, made when absent.
    /// </summary>
    UniqueEntry Entry(string recordId)
    {
        if (!_entries.TryGetValue(recordId, out var e)) _entries[recordId] = e = new UniqueEntry();
        return e;
    }

    /// <summary>
    /// The create gate (<c>FUN_1405836e0</c>): claims a free unique and returns true; false when a squad already made it.
    /// </summary>
    public bool TryClaim(string recordId)
    {
        var e = Entry(recordId);
        if (e.Claimed) return false;
        e.Claimed = true;
        Unbind(e);
        return true;
    }

    /// <summary>
    /// A unique character came into the world (made, or brought back from a stored or saved squad): its handle. Claimed too (engine choice: the
    /// original records only the handle here; a unique in the world is never made a second time).
    /// </summary>
    public void Bind(string recordId, CharacterId id)
    {
        var e = Entry(recordId);
        e.Claimed = true;
        Unbind(e);
        e.Handle = id;
        _byHandle[id] = recordId;
    }

    /// <summary>
    /// Clears an entry's character.
    /// </summary>
    void Unbind(UniqueEntry e)
    {
        if (!e.Handle.IsNone) _byHandle.Remove(e.Handle);
        e.Handle = CharacterId.None;
    }

    /// <summary>
    /// The character leaves the world (its squad stored or saved): its entry stays claimed with its state.
    /// </summary>
    public void Left(CharacterId id)
    {
        if (_byHandle.Remove(id, out var recordId)) _entries[recordId].Handle = CharacterId.None;
    }

    /// <summary>
    /// A living unique leaves the world for good without being kept (its squad is remade from its template later): free to be made again. A dead one
    /// stays claimed.
    /// </summary>
    public void Release(string recordId)
    {
        if (!_entries.TryGetValue(recordId, out var e) || e.State == UniqueState.Dead) return;
        Unbind(e);
        _entries.Remove(recordId);
        Version++;
    }

    /// <summary>
    /// The server's boss respawn (<see cref="Population.BossRespawn"/>; Meitou, not in the original): the unique is free to be made again whatever
    /// its state was, its entry erased, so it counts as alive from now on. Its old body is the caller's to mark
    /// (<see cref="CharacterCold.FormerUnique"/>).
    /// </summary>
    public void Return(string recordId)
    {
        if (!_entries.TryGetValue(recordId, out var e)) return;

        Unbind(e);
        _entries.Remove(recordId);
        _respawnCounts[recordId] = _respawnCounts.GetValueOrDefault(recordId) + 1;
        Version++;
    }

    /// <summary>
    /// Death (<c>FUN_1407a6200</c>): state 0; the player flag is set (never cleared here) when the killer is the player's. The faction of the dead
    /// character (<paramref name="faction"/>, -1: unknown) is queued, once per unique, for its prosperity drop (<see cref="TakeFallen"/>).
    /// </summary>
    public void Died(string recordId, bool byPlayer, int faction = -1) => Died(recordId, byPlayer, faction, -1);

    /// <summary>
    /// Records the killer separately from the victim faction.
    /// </summary>
    internal void Died(string recordId, bool byPlayer, int faction, int responsible)
    {
        Version++;
        var e = Entry(recordId);
        if (e.State != UniqueState.Dead && faction >= 0) _fallen.Add(faction);
        e.State = UniqueState.Dead;
        if (byPlayer) e.SetPlayer(true, responsible);
    }

    /// <summary>
    /// The factions of the uniques that died since the last call, in order (the population lowers their prosperity, <c>FUN_1407a6200</c>).
    /// </summary>
    internal List<int> TakeFallen()
    {
        var list = new List<int>(_fallen);
        _fallen.Clear();
        return list;
    }

    /// <summary>
    /// Imprisoned or captured (<c>FUN_140330600</c>): state 2 unless dead; the player flag set when the captor is the player's.
    /// </summary>
    public void Captured(string recordId, bool byPlayer) => Captured(recordId, byPlayer, -1);

    /// <summary>
    /// Records the faction responsible for the capture.
    /// </summary>
    internal void Captured(string recordId, bool byPlayer, int responsible)
    {
        var e = Entry(recordId);
        if (e.State == UniqueState.Dead) return;
        e.State = UniqueState.Imprisoned;
        Version++;
        if (byPlayer) e.SetPlayer(true, responsible);
    }

    /// <summary>
    /// Freed (the periodic refresh, <c>FUN_1405cf470</c>): state 1, player cleared.
    /// </summary>
    public void Freed(string recordId)
    {
        var e = Entry(recordId);
        e.State = UniqueState.Alive;
        e.SetPlayer(false);
        Version++;
    }

    /// <summary>
    /// Admin resuscitation (Meitou only): restores a dead unique back to <see cref="UniqueState.Alive"/> and clears its player flag and boss-respawn
    /// absence clock so world states see it alive again.
    /// </summary>
    public void Revive(string recordId)
    {
        if (!_entries.TryGetValue(recordId, out var e)) return;

        e.State = UniqueState.Alive;
        e.SetPlayer(false);
        e.AwaySince = -1;
        e.PlayersOwn = false;
        Version++;
    }

    /// <summary>
    /// A loaded save's entry (claimed, as the save writes only made ones and re-derives the prisoners).
    /// </summary>
    public void Load(string recordId, UniqueState state, bool player, Hand handle) => Load(recordId, state, player, handle, -1);

    /// <summary>
    /// Restores the responsible faction when the save identifies it.
    /// </summary>
    internal void Load(string recordId, UniqueState state, bool player, Hand handle, int responsible)
    {
        var e = Entry(recordId);
        e.Claimed = true;
        e.State = state;
        e.SetPlayer(player, responsible);
        e.SavedHandle = handle;
        Version++;
    }

    /// <summary>
    /// A loaded save's boss respawn clock of an entry already loaded (<see cref="AwayKey"/>, <see cref="OwnKey"/>); nothing without the entry.
    /// </summary>
    public void LoadAway(string recordId, double since, bool playersOwn)
    {
        if (!_entries.TryGetValue(recordId, out var e)) return;

        e.AwaySince = since;
        e.PlayersOwn = playersOwn;
    }

    /// <summary>
    /// A loaded save's boss guards state of an entry already loaded (<see cref="GuardsKey"/>, <see cref="GuardsShortKey"/>); nothing without
    /// the entry.
    /// </summary>
    public void LoadGuards(string recordId, bool boosted, double shortSince)
    {
        if (!_entries.TryGetValue(recordId, out var e)) return;

        e.GuardsBoosted = boosted;
        e.GuardsShortSince = shortSince;
    }

    /// <summary>
    /// Restores a loaded save's respawn count (<see cref="RespawnsKey"/>) for <paramref name="recordId"/>; values at or below 0 are ignored.
    /// </summary>
    public void LoadRespawnCount(string recordId, int count)
    {
        if (count > 0) _respawnCounts[recordId] = count;
    }

    /// <summary>
    /// New game and load (<c>FUN_1409a8970</c>), once per world: the unique leader, squad and squad2 of every SQUAD_TEMPLATE's first <c>prisoners</c>
    /// template are imprisoned and unclaimed. An entry already there (a loaded save's) is kept.
    /// </summary>
    public void SeedPrisoners(GameDatabase db)
    {
        if (_seeded) return;
        _seeded = true;
        Version++;
        foreach (var template in db.OfType(FcsRecordType.SquadTemplate))
        {
            var refs = template.GetReferences("prisoners");
            if (refs.Count == 0 || db.Find(refs[0].TargetStringId) is not { } prisoners) continue;
            foreach (var list in (string[])["leader", "squad", "squad2"])
                foreach (var r in prisoners.GetReferences(list))
                    SeedPrisoner(db, r.TargetStringId);
        }
    }

    /// <summary>
    /// One <c>prisoners</c> character: a unique is noted as the data's prisoner and, without an entry, gets one imprisoned and unclaimed.
    /// </summary>
    void SeedPrisoner(GameDatabase db, string recordId)
    {
        if (!IsUnique(db.Find(recordId))) return;

        _prisoners.Add(recordId);
        if (!_entries.ContainsKey(recordId)) _entries[recordId] = new UniqueEntry { State = UniqueState.Imprisoned };
    }

    /// <summary>
    /// Adds the entries to the world's state hash.
    /// </summary>
    internal void Hash(ref StateHasher h)
    {
        h.Add(_entries.Count);
        foreach (var (id, e) in _entries)
        {
            h.Add(Rng.StableHash(id));
            h.Add(e.Claimed);
            h.Add((int)e.State);
            h.Add(e.Player);
            if (e.ResponsibleFaction >= 0) h.Add(e.ResponsibleFaction);
            h.Add(e.Handle.IsNone);
            if (e.AwaySince >= 0) h.Add((int)(e.AwaySince * 64));
            if (e.PlayersOwn) h.Add(0x556E4F77);
            if (e.GuardsBoosted) h.Add(0x47756172);
            if (e.GuardsShortSince >= 0) h.Add((int)(e.GuardsShortSince * 64));
        }

        if (_respawnCounts.Count > 0)
        {
            h.Add(0x556E5273);
            h.Add(_respawnCounts.Count);
            foreach (var (id, count) in _respawnCounts)
            {
                h.Add(Rng.StableHash(id));
                h.Add(count);
            }
        }
    }
}