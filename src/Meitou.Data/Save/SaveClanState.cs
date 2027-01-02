using System.Buffers;
using System.Numerics;
using System.Text.Json;
using Meitou.Data.Fcs;

namespace Meitou.Data.Save;

/// <summary>
/// The keys of one GAMESTATE record kept as plain data (<see cref="Ints"/>, <see cref="Floats"/>, <see cref="Bools"/>, <see cref="Strings"/>):
/// how the clans' sidecar holds a state the original's files hold as a record, so the writer and reader of the original's record serve both
/// (docs/formats/save.md "Clans").
/// </summary>
public sealed class SaveKeys
{
    /// <summary>
    /// The int keys.
    /// </summary>
    public SortedDictionary<string, int> Ints { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// The float keys.
    /// </summary>
    public SortedDictionary<string, float> Floats { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// The bool keys.
    /// </summary>
    public SortedDictionary<string, bool> Bools { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// The string keys.
    /// </summary>
    public SortedDictionary<string, string> Strings { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether no key is held.
    /// </summary>
    public bool IsEmpty => Ints.Count == 0 && Floats.Count == 0 && Bools.Count == 0 && Strings.Count == 0;

    /// <summary>
    /// Copies the loaded keys into a detached state for the next save.
    /// </summary>
    internal void CopyTo(SaveKeys target)
    {
        foreach (var (key, value) in Ints) target.Ints.Add(key, value);
        foreach (var (key, value) in Floats) target.Floats.Add(key, value);
        foreach (var (key, value) in Bools) target.Bools.Add(key, value);
        foreach (var (key, value) in Strings) target.Strings.Add(key, value);
    }

    /// <summary>
    /// The keys of <paramref name="record"/>.
    /// </summary>
    public static SaveKeys Of(FcsRecord record)
    {
        var keys = new SaveKeys();
        foreach (var (k, v) in record.Ints) keys.Ints[k] = v;
        foreach (var (k, v) in record.Floats) keys.Floats[k] = v;
        foreach (var (k, v) in record.Bools) keys.Bools[k] = v;
        foreach (var (k, v) in record.Strings) keys.Strings[k] = v;
        return keys;
    }

    /// <summary>
    /// A record of <paramref name="type"/> holding these keys.
    /// </summary>
    public FcsRecord ToRecord(FcsRecordType type, string stringId)
    {
        var record = new FcsRecord { Type = (int)type, Name = "0", StringId = stringId };
        record.Reserve(Ints.Count, Floats.Count, Bools.Count, Strings.Count);
        foreach (var (k, v) in Ints) record.Ints[k] = v;
        foreach (var (k, v) in Floats) record.Floats[k] = v;
        foreach (var (k, v) in Bools) record.Bools[k] = v;
        foreach (var (k, v) in Strings) record.Strings[k] = v;
        return record;
    }
}

/// <summary>
/// A player id bound to the faction it plays (<c>PlayerRoster.Bindings</c>): the player is seated on that faction again when they join again.
/// </summary>
public readonly record struct SaveBinding(string PlayerId, string Faction)
{
    /// <summary>
    /// The other verified login for this same member, when a Steam connection proved its local key.
    /// </summary>
    public string? Alias { get; init; }
}

/// <summary>
/// Who runs a human faction (<c>FactionRoles</c>): the faction's id, its owner's member key (null: none) and its leaders' other than the owner.
/// </summary>
public sealed record SaveFactionRoles(string Faction, string? Owner, IReadOnlyList<string> Leaders);

/// <summary>
/// A human faction's Haul to storage (<c>HaulReach</c>: 1 ally, 2 public) by the faction's id; Private, the default, has no row.
/// </summary>
public readonly record struct SaveHaulReach(string Faction, int Reach);

/// <summary>
/// A saved custom map pin: its label, world XZ coordinates, sharing scope (0 = Private, 1 = Faction, 2 = Allies), owning faction id, owner member
/// key, displayed owner name, and colour index.
/// </summary>
public sealed record SaveMapPin(string Name, float X, float Z, int Scope, string Faction, string OwnerKey, string OwnerName, int ColourIndex);

/// <summary>
/// A clan-owned slave: the slave's handle, the clan that owns it and the handle of the owner character (null: none). The original's files cannot name
/// the clan or its character, so a slave's owner is kept here.
/// </summary>
public readonly record struct SaveClanSlave(Hand Slave, string Clan, Hand Slaver);

/// <summary>
/// What a squad keeps for one clan (<c>SquadMemory</c>): the platoon's record id in the original's or the clans' files, the clan, the squad's
/// entry for the whole clan (null: none) and its TEMP_ALLY flag for it. Times are game hours.
/// </summary>
public readonly record struct SaveClanMemory(string Platoon, string Clan, bool HasEntry, double Time, uint Long, uint Short, bool TempAlly);

/// <summary>
/// One dialogue lock a character holds for a clan in <c>FreeClans</c> mode: the character's handle, the clan's faction id, the DIALOGUE string id
/// and whether it is locked.
/// </summary>
public readonly record struct SaveClanDialogueLock(Hand Character, string Clan, string Dialogue, bool Locked);

/// <summary>
/// A saved temporary coalition: its id, name, lead faction id, and member faction ids.
/// </summary>
public sealed record SaveCoalition(int Id, string Name, string LeadFaction, IReadOnlyList<string> Members);

/// <summary>
/// One faction's casualty count in a saved <see cref="SaveActiveWar"/>.
/// </summary>
public readonly record struct SaveWarCasualty(string Faction, int Count);

/// <summary>
/// A saved first-class N-to-N war: its id, name, war leaders, side rosters, start clock hour, and casualty counters.
/// </summary>
public sealed record SaveActiveWar(int Id, string Name, string LeaderA, string LeaderB, IReadOnlyList<string> SideA, IReadOnlyList<string> SideB,
    double StartedHours, IReadOnlyList<SaveWarCasualty> Casualties);

/// <summary>
/// A contract's mission character that is a clan's (a squad hired by a clan character): the platoon's record id in the original's files, the key the
/// original writes the handle under (<c>mission target</c> or <c>mission employer</c>) and the clan character's handle. The original's files cannot
/// name the clan's character, so the contract's character is kept here.
/// </summary>
public readonly record struct SaveClanContract(string Platoon, string Key, Hand Character);

/// <summary>
/// A camp or nest a clan knows: its wild site, TOWN record and the knowledge flags (<c>TownKnowledge</c>).
/// </summary>
public readonly record struct SaveClanCamp(int Site, string Town, int Flags)
{
    /// <summary>
    /// Where its nest stands (X, Z), which finds it after a load, when the wild sites are numbered anew; null in a save made before it was written
    /// and for a camp such a save named whose nest has not loaded since.
    /// </summary>
    public Vector2? Place { get; init; }
}

/// <summary>
/// A clan's research as the original's research record lists it: the finished ids, the queue with its seconds and the paid ids (a repeated
/// research's repetition j under <c>&lt;id&gt;.&lt;j+1&gt;</c>).
/// </summary>
public sealed class SaveClanResearch
{
    /// <summary>
    /// The finished ids in order.
    /// </summary>
    public List<string> Finished { get; } = [];

    /// <summary>
    /// The queued ids with the seconds put into each.
    /// </summary>
    public List<(string Id, float Seconds)> Queue { get; } = [];

    /// <summary>
    /// The ids already paid for.
    /// </summary>
    public List<string> Paid { get; } = [];

    /// <summary>
    /// Whether it holds nothing.
    /// </summary>
    public bool IsEmpty => Finished.Count == 0 && Queue.Count == 0 && Paid.Count == 0;
}

/// <summary>
/// An outpost of a clan: the instance id and TOWN record it is saved as, its place and the keys of its GAMESTATE_TOWN (the original's writer's).
/// </summary>
public sealed class SaveClanOutpost
{
    /// <summary>
    /// The town instance id.
    /// </summary>
    public required string Instance { get; init; }

    /// <summary>
    /// The TOWN record the outpost is made from.
    /// </summary>
    public required string Target { get; init; }

    /// <summary>
    /// The outpost's place.
    /// </summary>
    public Vector3 Position { get; init; }

    /// <summary>
    /// The keys of its GAMESTATE_TOWN.
    /// </summary>
    public SaveKeys State { get; init; } = new();
}

/// <summary>
/// A building a clan built: the instance id and BUILDING record, its place and the keys of its GAMESTATE_BUILDING (the original's writer's).
/// </summary>
public sealed class SaveClanSite
{
    /// <summary>
    /// A captured building record, owned by this site until someone asks for its editable keys.
    /// </summary>
    FcsRecord? _captured;

    /// <summary>
    /// The editable keys, materialized on demand for sites made by a capture.
    /// </summary>
    SaveKeys? _state;

    /// <summary>
    /// A site with editable keys, as read from the sidecar.
    /// </summary>
    public SaveClanSite()
    {
    }

    /// <summary>
    /// Takes ownership of a detached building record. The sidecar writer can read it directly without making another set of maps.
    /// </summary>
    public SaveClanSite(FcsRecord captured) => _captured = captured;

    /// <summary>
    /// Still available for direct serialization while the editable keys have not been requested.
    /// </summary>
    internal FcsRecord? Captured => _captured;

    /// <summary>
    /// The instance id.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>
    /// The BUILDING record.
    /// </summary>
    public required string Target { get; init; }

    /// <summary>
    /// The building's place.
    /// </summary>
    public Vector3 Position { get; init; }

    /// <summary>
    /// The building's rotation.
    /// </summary>
    public Quaternion Rotation { get; init; } = Quaternion.Identity;

    /// <summary>
    /// The keys of its GAMESTATE_BUILDING.
    /// </summary>
    public SaveKeys State
    {
        get
        {
            if (_state is not null) return _state;

            var keys = _captured is { } record ? SaveKeys.Of(record) : new SaveKeys();
            var saved = Interlocked.CompareExchange(ref _state, keys, null) ?? keys;
            _captured = null;
            return saved;
        }
        init
        {
            _state = value;
            _captured = null;
        }
    }

    /// <summary>
    /// What its machine holds (inputs, output, finished crafts, storage), in the sections the original's writer gives the player's
    /// (docs/formats/save.md "Machine inventory sections"); empty: nothing, or no machine.
    /// </summary>
    public List<SaveClanItem> Items { get; } = [];
}

/// <summary>
/// An item a clan's building holds: the int, float, bool and string keys of the INVENTORY_ITEM_STATE the original's writer makes of the player's
/// (<see cref="SaveInventory"/>), so its quantity, quality, condition, lock, maker, stolen mark and the keys the engine does not model are kept, and a
/// container item's contents.
/// </summary>
public sealed class SaveClanItem
{
    /// <summary>
    /// Its INVENTORY_ITEM_STATE keys; a record, so a capture can still put the robbed character's handle on it once every character has one.
    /// </summary>
    public required FcsRecord Record { get; init; }

    /// <summary>
    /// What a container item holds (null: it is none).
    /// </summary>
    public List<SaveClanItem>? Contents { get; init; }

    /// <summary>
    /// The item as the original's writer keeps it, a container's contents too.
    /// </summary>
    public static SaveClanItem Of(SaveItem item) => new()
    {
        Record = SaveInventory.ItemRecord(item),
        Contents = item.Contents is { } contents ? [.. contents.Select(Of)] : null,
    };

    /// <summary>
    /// The saved item, read as the original's reader reads one.
    /// </summary>
    public SaveItem ToItem() => SaveInventory.ItemOf(Record, Contents is { } contents ? [.. contents.Select(c => c.ToItem())] : null);
}

/// <summary>
/// A level building a clan owns (bought or taken over): its key and the keys of the building state the original writes for the player's.
/// </summary>
public sealed class SaveClanProperty
{
    /// <summary>
    /// The building's key (<c>BuildingKey</c>).
    /// </summary>
    public required string Building { get; init; }

    /// <summary>
    /// The keys of its building state.
    /// </summary>
    public SaveKeys State { get; init; } = new();
}

/// <summary>
/// The JSON of the parts of the clans' sidecar that hold the clans' further state (docs/formats/save.md "Clans"): every key is optional and omitted
/// when empty, so a sidecar that holds none reads as before.
/// </summary>
static class ClanStateJson
{
    #region Writing

    /// <summary>
    /// A hand as an array of its five ints.
    /// </summary>
    static void WriteHand(Utf8JsonWriter w, string name, Hand hand)
    {
        w.WriteStartArray(name);
        w.WriteNumberValue(hand.Type);
        w.WriteNumberValue(hand.C);
        w.WriteNumberValue(hand.Cs);
        w.WriteNumberValue(hand.I);
        w.WriteNumberValue(hand.S);
        w.WriteEndArray();
    }

    /// <summary>
    /// A record's keys as an object of four objects (only the ones that hold a key).
    /// </summary>
    public static void WriteKeys(Utf8JsonWriter w, string name, SaveKeys keys) => WriteKeys(w, name, keys, null);

    /// <summary>
    /// Writes either already sorted keys or the captured FCS fields with the same names and types.
    /// </summary>
    static void WriteKeys(Utf8JsonWriter w, string name, SaveKeys? keys, FcsRecord? item)
    {
        w.WriteStartObject(name);
        WriteMap(w, "ints", keys?.Ints, (wr, k, v) => wr.WriteNumber(k, v), item?.IntsOrNull);
        WriteMap(w, "floats", keys?.Floats, (wr, k, v) => wr.WriteNumber(k, v), item?.FloatsOrNull);
        WriteMap(w, "bools", keys?.Bools, (wr, k, v) => wr.WriteBoolean(k, v), item?.BoolsOrNull);
        WriteMap(w, "strings", keys?.Strings, (wr, k, v) => wr.WriteString(k, v), item?.StringsOrNull);
        w.WriteEndObject();
    }

    /// <summary>
    /// One kind of key as an object; nothing for none.
    /// </summary>
    static void WriteMap<T>(Utf8JsonWriter w, string name, SortedDictionary<string, T>? map, Action<Utf8JsonWriter, string, T> write,
        OrderedDictionary<string, T>? item = null)
    {
        if (map is not { Count: > 0 } && item is not { Count: > 0 }) return;

        w.WriteStartObject(name);
        if (item is not null) WriteItemFields(w, item, write);
        else
        {
            foreach (var (key, value) in map!) write(w, key, value);
        }

        w.WriteEndObject();
    }

    /// <summary>
    /// Captured records retain file order. Emit them in the same ordinal order as SaveKeys without building a sorted tree for every field type.
    /// </summary>
    static void WriteItemFields<T>(Utf8JsonWriter w, OrderedDictionary<string, T> item, Action<Utf8JsonWriter, string, T> write)
    {
        var buffer = ArrayPool<KeyValuePair<string, T>>.Shared.Rent(item.Count);
        var fields = buffer.AsSpan(0, item.Count);
        try
        {
            int index = 0;
            foreach (var field in item) fields[index++] = field;
            fields.Sort(static (a, b) => string.CompareOrdinal(a.Key, b.Key));

            foreach (var (key, value) in fields) write(w, key, value);
        }
        finally
        {
            fields.Clear();
            ArrayPool<KeyValuePair<string, T>>.Shared.Return(buffer);
        }
    }

    /// <summary>
    /// The player bindings, clan-owned slaves and squad memories of the whole sidecar (each only when it has some).
    /// </summary>
    public static void WriteTop(Utf8JsonWriter w, SaveClans clans)
    {
        if (clans.Bindings.Count > 0)
        {
            w.WriteStartArray("bindings");
            foreach (var b in clans.Bindings)
            {
                w.WriteStartObject();
                w.WriteString("player", b.PlayerId);
                if (b.Alias is { } alias) w.WriteString("alias", alias);
                w.WriteString("faction", b.Faction);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }

        if (clans.SlaveOwners.Count > 0)
        {
            w.WriteStartArray("slaveOwners");
            foreach (var s in clans.SlaveOwners)
            {
                w.WriteStartObject();
                WriteHand(w, "slave", s.Slave);
                w.WriteString("clan", s.Clan);
                if (!s.Slaver.IsNull) WriteHand(w, "slaver", s.Slaver);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }

        if (clans.Memory.Count > 0) WriteMemory(w, clans.Memory);
        if (clans.Roles.Count > 0) WriteRoles(w, clans.Roles);
        if (clans.HaulReaches.Count > 0) WriteHaulReaches(w, clans.HaulReaches);
        if (clans.Pins.Count > 0) WritePins(w, clans.Pins);
        if (clans.Carries.Count > 0) WriteCarries(w, clans);

        if (clans.JoinedWith.Count > 0) WriteJoinedWith(w, clans);

        if (clans.DialogueLocks.Count > 0) WriteDialogueLocks(w, clans.DialogueLocks);
        if (clans.Contracts.Count > 0) WriteContracts(w, clans.Contracts);
        if (clans.Coalitions.Count > 0) WriteCoalitions(w, clans.Coalitions);
        if (clans.Wars.Count > 0) WriteWars(w, clans.Wars);
    }

    /// <summary>
    /// Writes active temporary coalitions as a JSON array.
    /// </summary>
    static void WriteCoalitions(Utf8JsonWriter w, List<SaveCoalition> coalitions)
    {
        w.WriteStartArray("coalitions");
        foreach (var c in coalitions)
        {
            w.WriteStartObject();
            w.WriteNumber("id", c.Id);
            w.WriteString("name", c.Name);
            w.WriteString("lead", c.LeadFaction);
            w.WriteStartArray("members");
            foreach (string m in c.Members) w.WriteStringValue(m);
            w.WriteEndArray();
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    /// <summary>
    /// Writes active N-to-N wars as a JSON array.
    /// </summary>
    static void WriteWars(Utf8JsonWriter w, List<SaveActiveWar> wars)
    {
        w.WriteStartArray("wars");
        foreach (var war in wars)
        {
            w.WriteStartObject();
            w.WriteNumber("id", war.Id);
            w.WriteString("name", war.Name);
            w.WriteString("leaderA", war.LeaderA);
            w.WriteString("leaderB", war.LeaderB);
            w.WriteNumber("startedHours", war.StartedHours);
            w.WriteStartArray("sideA");
            foreach (string f in war.SideA) w.WriteStringValue(f);
            w.WriteEndArray();
            w.WriteStartArray("sideB");
            foreach (string f in war.SideB) w.WriteStringValue(f);
            w.WriteEndArray();
            if (war.Casualties.Count > 0)
            {
                w.WriteStartArray("casualties");
                foreach (var cas in war.Casualties)
                {
                    w.WriteStartObject();
                    w.WriteString("faction", cas.Faction);
                    w.WriteNumber("count", cas.Count);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            }
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    /// <summary>
    /// The contracts' clan characters, by platoon record id and key.
    /// </summary>
    static void WriteContracts(Utf8JsonWriter w, List<SaveClanContract> contracts)
    {
        w.WriteStartArray("contracts");
        foreach (var c in contracts)
        {
            w.WriteStartObject();
            w.WriteString("platoon", c.Platoon);
            w.WriteString("key", c.Key);
            WriteHand(w, "character", c.Character);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    /// <summary>
    /// Writes each end separately so a stale one-sided link stays one-sided.
    /// </summary>
    static void WriteCarries(Utf8JsonWriter w, SaveClans clans)
    {
        w.WriteStartArray("carries");
        foreach (var (character, link) in clans.Carries)
        {
            w.WriteStartObject();
            WriteHand(w, "character", character);
            WriteHand(w, "partner", link.Partner);
            w.WriteBoolean("carrier", link.Carrier);
            w.WriteEndObject();
        }

        w.WriteEndArray();
    }

    /// <summary>
    /// Writes the player ids of the members who brought characters with them.
    /// </summary>
    static void WriteJoinedWith(Utf8JsonWriter w, SaveClans clans)
    {
        w.WriteStartArray("joinedWith");
        foreach (var (character, player) in clans.JoinedWith)
        {
            w.WriteStartObject();
            WriteHand(w, "character", character);
            w.WriteString("player", player);
            w.WriteEndObject();
            SaveClans.FlushBatch(w);
        }

        w.WriteEndArray();
    }

    /// <summary>
    /// The per-clan dialogue locks held on NPCs.
    /// </summary>
    static void WriteDialogueLocks(Utf8JsonWriter w, List<SaveClanDialogueLock> locks)
    {
        w.WriteStartArray("dialogueLocks");
        foreach (var l in locks)
        {
            w.WriteStartObject();
            WriteHand(w, "character", l.Character);
            w.WriteString("clan", l.Clan);
            w.WriteString("dialogue", l.Dialogue);
            w.WriteBoolean("locked", l.Locked);
            w.WriteEndObject();
            SaveClans.FlushBatch(w);
        }
        w.WriteEndArray();
    }

    /// <summary>
    /// Writes custom player map pins as a JSON array.
    /// </summary>
    static void WritePins(Utf8JsonWriter w, List<SaveMapPin> pins)
    {
        w.WriteStartArray("pins");
        foreach (var p in pins)
        {
            w.WriteStartObject();
            w.WriteString("name", p.Name);
            w.WriteNumber("x", p.X);
            w.WriteNumber("z", p.Z);
            w.WriteNumber("scope", p.Scope);
            w.WriteString("faction", p.Faction);
            w.WriteString("ownerKey", p.OwnerKey);
            w.WriteString("ownerName", p.OwnerName);
            w.WriteNumber("colour", p.ColourIndex);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    /// <summary>
    /// The human factions' owners and leaders.
    /// </summary>
    static void WriteRoles(Utf8JsonWriter w, List<SaveFactionRoles> roles)
    {
        w.WriteStartArray("roles");
        foreach (var r in roles)
        {
            w.WriteStartObject();
            w.WriteString("faction", r.Faction);
            if (r.Owner is { } owner) w.WriteString("owner", owner);
            w.WriteStartArray("leaders");
            foreach (string leader in r.Leaders) w.WriteStringValue(leader);
            w.WriteEndArray();
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    /// <summary>
    /// The human factions' Haul to storage that is not Private.
    /// </summary>
    static void WriteHaulReaches(Utf8JsonWriter w, List<SaveHaulReach> reaches)
    {
        w.WriteStartArray("haulReach");
        foreach (var r in reaches)
        {
            w.WriteStartObject();
            w.WriteString("faction", r.Faction);
            w.WriteNumber("reach", r.Reach);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    /// <summary>
    /// The squads' memories of the clans.
    /// </summary>
    static void WriteMemory(Utf8JsonWriter w, List<SaveClanMemory> memory)
    {
        w.WriteStartArray("memory");
        foreach (var m in memory)
        {
            w.WriteStartObject();
            w.WriteString("platoon", m.Platoon);
            w.WriteString("clan", m.Clan);
            if (m.HasEntry)
            {
                w.WriteNumber("time", m.Time);
                w.WriteNumber("long", m.Long);
                w.WriteNumber("short", m.Short);
            }

            if (m.TempAlly) w.WriteBoolean("tempAlly", true);
            w.WriteEndObject();
            SaveClans.FlushBatch(w);
        }
        w.WriteEndArray();
    }

    /// <summary>
    /// A clan's research, formation, camps and buildings (each only when it has some).
    /// </summary>
    public static void WriteClan(Utf8JsonWriter w, SaveClan clan)
    {
        if (clan.Research is { IsEmpty: false } research) WriteResearch(w, research);
        if (clan.Formation is { } formation) w.WriteNumber("formation", formation);
        if (clan.Camps.Count > 0) WriteCamps(w, clan.Camps);
        if (clan.Outposts.Count > 0) WriteOutposts(w, clan.Outposts);
        if (clan.Sites.Count > 0) WriteSites(w, clan.Sites);
        if (clan.Properties.Count > 0) WriteProperties(w, clan.Properties);
        if (clan.Rocks is { IsEmpty: false } rocks) WriteKeys(w, "rocks", rocks);
        if (clan.LineUses.Count > 0) WriteMap(w, "lineUses", clan.LineUses, (wr, k, v) => wr.WriteNumber(k, v));
    }

    /// <summary>
    /// A clan's research.
    /// </summary>
    static void WriteResearch(Utf8JsonWriter w, SaveClanResearch research)
    {
        w.WriteStartObject("research");
        w.WriteStartArray("finished");
        foreach (string id in research.Finished) w.WriteStringValue(id);
        w.WriteEndArray();
        w.WriteStartArray("queue");
        foreach (var (id, seconds) in research.Queue)
        {
            w.WriteStartObject();
            w.WriteString("id", id);
            w.WriteNumber("seconds", seconds);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteStartArray("paid");
        foreach (string id in research.Paid) w.WriteStringValue(id);
        w.WriteEndArray();
        w.WriteEndObject();
    }

    /// <summary>
    /// A clan's camps.
    /// </summary>
    static void WriteCamps(Utf8JsonWriter w, List<SaveClanCamp> camps)
    {
        w.WriteStartArray("camps");
        foreach (var camp in camps)
        {
            w.WriteStartObject();
            w.WriteNumber("site", camp.Site);
            w.WriteString("town", camp.Town);
            w.WriteNumber("flags", camp.Flags);
            if (camp.Place is { } place)
            {
                w.WriteNumber("x", place.X);
                w.WriteNumber("z", place.Y);
            }

            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    /// <summary>
    /// A clan's outposts.
    /// </summary>
    static void WriteOutposts(Utf8JsonWriter w, List<SaveClanOutpost> outposts)
    {
        w.WriteStartArray("outposts");
        foreach (var outpost in outposts)
        {
            w.WriteStartObject();
            w.WriteString("instance", outpost.Instance);
            w.WriteString("target", outpost.Target);
            WriteVector(w, "position", outpost.Position);
            WriteKeys(w, "state", outpost.State);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    /// <summary>
    /// A clan's buildings.
    /// </summary>
    static void WriteSites(Utf8JsonWriter w, List<SaveClanSite> sites)
    {
        w.WriteStartArray("sites");
        foreach (var site in sites)
        {
            w.WriteStartObject();
            w.WriteString("id", site.Id);
            w.WriteString("target", site.Target);
            WriteVector(w, "position", site.Position);
            w.WriteStartArray("rotation");
            w.WriteNumberValue(site.Rotation.X);
            w.WriteNumberValue(site.Rotation.Y);
            w.WriteNumberValue(site.Rotation.Z);
            w.WriteNumberValue(site.Rotation.W);
            w.WriteEndArray();
            if (site.Captured is { } record) WriteKeys(w, "state", null, record);
            else WriteKeys(w, "state", site.State);
            if (site.Items.Count > 0) WriteItems(w, "items", site.Items);
            w.WriteEndObject();
            SaveClans.FlushBatch(w);
        }
        w.WriteEndArray();
    }

    /// <summary>
    /// Items as an array of objects: each one's record keys and a container's contents.
    /// </summary>
    static void WriteItems(Utf8JsonWriter w, string name, List<SaveClanItem> items)
    {
        w.WriteStartArray(name);
        foreach (var item in items)
        {
            w.WriteStartObject();
            WriteKeys(w, "keys", null, item.Record);
            if (item.Contents is { } contents) WriteItems(w, "contents", contents);
            w.WriteEndObject();
            SaveClans.FlushBatch(w);
        }
        w.WriteEndArray();
    }

    /// <summary>
    /// A clan's level buildings.
    /// </summary>
    static void WriteProperties(Utf8JsonWriter w, List<SaveClanProperty> properties)
    {
        w.WriteStartArray("properties");
        foreach (var property in properties)
        {
            w.WriteStartObject();
            w.WriteString("building", property.Building);
            WriteKeys(w, "state", property.State);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    /// <summary>
    /// A vector as an array of its three floats.
    /// </summary>
    static void WriteVector(Utf8JsonWriter w, string name, Vector3 v)
    {
        w.WriteStartArray(name);
        w.WriteNumberValue(v.X);
        w.WriteNumberValue(v.Y);
        w.WriteNumberValue(v.Z);
        w.WriteEndArray();
    }

    #endregion

    #region Reading

    /// <summary>
    /// Reads each character's carry partner and role, skipping incomplete rows.
    /// </summary>
    static void ReadCarries(JsonElement root, SaveClans clans)
    {
        foreach (var item in SaveClans.Items(root, "carries"))
        {
            if (ReadHand(item, "character") is not { IsNull: false } character
                || ReadHand(item, "partner") is not { IsNull: false } partner
                || !item.TryGetProperty("carrier", out var carrier)
                || carrier.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) continue;

            clans.Carries[character] = (partner, carrier.GetBoolean());
        }
    }

    /// <summary>
    /// Reads the bindings, clan-owned slaves and memories of the sidecar's root into <paramref name="clans"/>; a malformed one is dropped alone.
    /// </summary>
    public static void ReadTop(JsonElement root, SaveClans clans)
    {
        foreach (var item in SaveClans.Items(root, "bindings"))
        {
            if (SaveClans.Text(item, "player") is { Length: > 0 } player && SaveClans.Text(item, "faction") is { Length: > 0 } faction)
                clans.Bindings.Add(new SaveBinding(player, faction) { Alias = SaveClans.Text(item, "alias") });
        }

        foreach (var item in SaveClans.Items(root, "slaveOwners"))
        {
            if (ReadHand(item, "slave") is { } slave && SaveClans.Text(item, "clan") is { Length: > 0 } clan)
                clans.SlaveOwners.Add(new SaveClanSlave(slave, clan, ReadHand(item, "slaver") ?? Hand.Null));
        }

        foreach (var item in SaveClans.Items(root, "memory"))
        {
            if (SaveClans.Text(item, "platoon") is not { Length: > 0 } platoon || SaveClans.Text(item, "clan") is not { Length: > 0 } clan) continue;

            bool entry = item.TryGetProperty("time", out _);
            bool tempAlly = item.TryGetProperty("tempAlly", out var ally) && ally.ValueKind == JsonValueKind.True;
            clans.Memory.Add(new SaveClanMemory(platoon, clan, entry, Double(item, "time"), unchecked((uint)SaveClans.Long(item, "long")),
                unchecked((uint)SaveClans.Long(item, "short")), tempAlly));
        }

        foreach (var item in SaveClans.Items(root, "roles"))
        {
            if (SaveClans.Text(item, "faction") is not { Length: > 0 } faction) continue;

            string? owner = SaveClans.Text(item, "owner") is { Length: > 0 } named ? named : null;
            clans.Roles.Add(new SaveFactionRoles(faction, owner, [.. SaveClans.Strings(item, "leaders")]));
        }

        foreach (var item in SaveClans.Items(root, "haulReach"))
        {
            if (SaveClans.Text(item, "faction") is { Length: > 0 } faction && SaveClans.Int(item, "reach") is { } reach)
                clans.HaulReaches.Add(new SaveHaulReach(faction, reach));
        }

        foreach (var item in SaveClans.Items(root, "pins"))
        {
            if (SaveClans.Text(item, "name") is not { Length: > 0 } name
                || SaveClans.Text(item, "faction") is not { Length: > 0 } faction
                || SaveClans.Text(item, "ownerKey") is not { Length: > 0 } ownerKey) continue;

            clans.Pins.Add(new SaveMapPin(name, SaveClans.Float(item, "x"), SaveClans.Float(item, "z"), SaveClans.Int(item, "scope") ?? 0,
                faction, ownerKey, SaveClans.Text(item, "ownerName") ?? "", SaveClans.Int(item, "colour") ?? 0));
        }

        ReadCarries(root, clans);

        foreach (var item in SaveClans.Items(root, "joinedWith"))
        {
            if (ReadHand(item, "character") is { IsNull: false } character && SaveClans.Text(item, "player") is { Length: > 0 } player)
                clans.JoinedWith[character] = player;
        }

        foreach (var item in SaveClans.Items(root, "dialogueLocks"))
        {
            if (ReadHand(item, "character") is not { } character
                || SaveClans.Text(item, "clan") is not { Length: > 0 } clan
                || SaveClans.Text(item, "dialogue") is not { Length: > 0 } dialogue) continue;

            bool locked = item.TryGetProperty("locked", out var flag) && flag.ValueKind == JsonValueKind.True;
            clans.DialogueLocks.Add(new SaveClanDialogueLock(character, clan, dialogue, locked));
        }

        foreach (var item in SaveClans.Items(root, "coalitions"))
        {
            if (SaveClans.Text(item, "lead") is not { Length: > 0 } lead) continue;

            var members = SaveClans.Strings(item, "members").ToArray();
            if (members.Length == 0) continue;

            clans.Coalitions.Add(new SaveCoalition(SaveClans.Int(item, "id") ?? 0, SaveClans.Text(item, "name") ?? "", lead, members));
        }

        foreach (var item in SaveClans.Items(root, "wars"))
        {
            if (SaveClans.Text(item, "leaderA") is not { Length: > 0 } leaderA
                || SaveClans.Text(item, "leaderB") is not { Length: > 0 } leaderB) continue;

            var sideA = SaveClans.Strings(item, "sideA").ToArray();
            var sideB = SaveClans.Strings(item, "sideB").ToArray();
            if (sideA.Length == 0 || sideB.Length == 0) continue;

            var casualties = new List<SaveWarCasualty>();
            foreach (var c in SaveClans.Items(item, "casualties"))
            {
                if (SaveClans.Text(c, "faction") is { Length: > 0 } fac && SaveClans.Int(c, "count") is { } cnt)
                    casualties.Add(new(fac, cnt));
            }

            clans.Wars.Add(new SaveActiveWar(SaveClans.Int(item, "id") ?? 0, SaveClans.Text(item, "name") ?? "", leaderA, leaderB,
                sideA, sideB, Double(item, "startedHours"), casualties));
        }

        foreach (var item in SaveClans.Items(root, "contracts"))
        {
            if (SaveClans.Text(item, "platoon") is not { Length: > 0 } platoon
                || SaveClans.Text(item, "key") is not { Length: > 0 } key
                || ReadHand(item, "character") is not { IsNull: false } character) continue;

            clans.Contracts.Add(new SaveClanContract(platoon, key, character));
        }
    }

    /// <summary>
    /// A clan's research, formation, camps and buildings from its object; what is missing stays empty.
    /// </summary>
    public static void ReadClan(JsonElement item, SaveClan clan)
    {
        clan.Research = ReadResearch(item);
        clan.Formation = SaveClans.Int(item, "formation");
        foreach (var camp in SaveClans.Items(item, "camps"))
        {
            if (SaveClans.Text(camp, "town") is not { } town || SaveClans.Int(camp, "site") is not { } site) continue;

            bool placed = camp.TryGetProperty("x", out _) && camp.TryGetProperty("z", out _);
            clan.Camps.Add(new SaveClanCamp(site, town, SaveClans.Int(camp, "flags") ?? 0)
            {
                Place = placed ? new Vector2(SaveClans.Float(camp, "x"), SaveClans.Float(camp, "z")) : null,
            });
        }

        foreach (var outpost in SaveClans.Items(item, "outposts")) ReadOutpost(outpost, clan);
        foreach (var site in SaveClans.Items(item, "sites")) ReadSite(site, clan);
        foreach (var property in SaveClans.Items(item, "properties"))
        {
            if (SaveClans.Text(property, "building") is not { Length: > 0 } building) continue;

            var read = new SaveClanProperty { Building = building };
            ReadKeys(property, "state", read.State);
            clan.Properties.Add(read);
        }

        if (item.TryGetProperty("rocks", out var rocks) && rocks.ValueKind == JsonValueKind.Object)
        {
            clan.Rocks = new SaveKeys();
            ReadKeys(item, "rocks", clan.Rocks);
        }

        if (item.TryGetProperty("lineUses", out var lineUses) && lineUses.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in lineUses.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetSingle(out float hours)) clan.LineUses[p.Name] = hours;
        }
    }

    /// <summary>
    /// A clan's research; null when the object has none.
    /// </summary>
    static SaveClanResearch? ReadResearch(JsonElement item)
    {
        if (!item.TryGetProperty("research", out var element) || element.ValueKind != JsonValueKind.Object) return null;

        var research = new SaveClanResearch();
        research.Finished.AddRange(SaveClans.Strings(element, "finished"));
        research.Paid.AddRange(SaveClans.Strings(element, "paid"));
        foreach (var queued in SaveClans.Items(element, "queue"))
        {
            if (SaveClans.Text(queued, "id") is { Length: > 0 } id) research.Queue.Add((id, SaveClans.Float(queued, "seconds")));
        }

        return research;
    }

    /// <summary>
    /// One outpost into <paramref name="clan"/>; a malformed one is dropped.
    /// </summary>
    static void ReadOutpost(JsonElement item, SaveClan clan)
    {
        if (SaveClans.Text(item, "instance") is not { Length: > 0 } instance || SaveClans.Text(item, "target") is not { Length: > 0 } target) return;

        var outpost = new SaveClanOutpost { Instance = instance, Target = target, Position = ReadVector(item, "position") };
        ReadKeys(item, "state", outpost.State);
        clan.Outposts.Add(outpost);
    }

    /// <summary>
    /// One building into <paramref name="clan"/>; a malformed one is dropped.
    /// </summary>
    static void ReadSite(JsonElement item, SaveClan clan)
    {
        if (SaveClans.Text(item, "id") is not { Length: > 0 } id || SaveClans.Text(item, "target") is not { Length: > 0 } target) return;

        var site = new SaveClanSite { Id = id, Target = target, Position = ReadVector(item, "position"), Rotation = ReadRotation(item) };
        ReadKeys(item, "state", site.State);
        site.Items.AddRange(ReadItems(item, "items"));
        clan.Sites.Add(site);
    }

    /// <summary>
    /// The items of the array property <paramref name="name"/>; one that is not an object is dropped.
    /// </summary>
    static IEnumerable<SaveClanItem> ReadItems(JsonElement parent, string name)
    {
        foreach (var element in SaveClans.Items(parent, name).Where(e => e.ValueKind == JsonValueKind.Object))
        {
            var keys = new SaveKeys();
            ReadKeys(element, "keys", keys);
            var contents = element.TryGetProperty("contents", out _) ? ReadItems(element, "contents").ToList() : null;
            yield return new SaveClanItem { Record = keys.ToRecord(FcsRecordType.InventoryItemState, ""), Contents = contents };
        }
    }

    /// <summary>
    /// The keys of the object <paramref name="name"/> into <paramref name="keys"/>.
    /// </summary>
    static void ReadKeys(JsonElement parent, string name, SaveKeys keys)
    {
        if (!parent.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.Object) return;

        foreach (var (key, value) in Properties(element, "ints", JsonValueKind.Number))
            if (value.TryGetInt32(out int v)) keys.Ints[key] = v;
        foreach (var (key, value) in Properties(element, "floats", JsonValueKind.Number))
            if (value.TryGetSingle(out float v)) keys.Floats[key] = v;
        foreach (var (key, value) in Properties(element, "bools", JsonValueKind.True)) keys.Bools[key] = true;
        foreach (var (key, value) in Properties(element, "bools", JsonValueKind.False)) keys.Bools[key] = false;
        foreach (var (key, value) in Properties(element, "strings", JsonValueKind.String)) keys.Strings[key] = value.GetString() ?? "";
    }

    /// <summary>
    /// The properties of the object <paramref name="name"/> whose value is of <paramref name="kind"/>.
    /// </summary>
    static IEnumerable<(string Key, JsonElement Value)> Properties(JsonElement parent, string name, JsonValueKind kind)
    {
        if (!parent.TryGetProperty(name, out var map) || map.ValueKind != JsonValueKind.Object) yield break;

        foreach (var property in map.EnumerateObject())
        {
            if (property.Value.ValueKind == kind) yield return (property.Name, property.Value);
        }
    }

    /// <summary>
    /// The hand of an array property; null when it is not five ints.
    /// </summary>
    static Hand? ReadHand(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var e) || e.ValueKind != JsonValueKind.Array) return null;

        var ints = e.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number && x.TryGetInt32(out _)).Select(x => x.GetInt32()).ToArray();
        return ints.Length == 5 ? new Hand(ints[0], ints[1], ints[2], ints[3], ints[4]) : null;
    }

    /// <summary>
    /// A vector property; zero when it is not three numbers.
    /// </summary>
    static Vector3 ReadVector(JsonElement parent, string name)
    {
        var floats = Floats(parent, name);
        return floats.Length == 3 ? new Vector3(floats[0], floats[1], floats[2]) : Vector3.Zero;
    }

    /// <summary>
    /// A quaternion property; the identity when it is not four numbers.
    /// </summary>
    static Quaternion ReadRotation(JsonElement parent)
    {
        var floats = Floats(parent, "rotation");
        return floats.Length == 4 ? new Quaternion(floats[0], floats[1], floats[2], floats[3]) : Quaternion.Identity;
    }

    /// <summary>
    /// The numbers of an array property as floats.
    /// </summary>
    static float[] Floats(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.Array
            ? [.. e.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number && x.TryGetSingle(out _)).Select(x => x.GetSingle())]
            : [];

    /// <summary>
    /// The number property <paramref name="name"/> as a double (0 when it is not there).
    /// </summary>
    static double Double(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.Number && e.TryGetDouble(out double v) ? v : 0;

    #endregion
}
