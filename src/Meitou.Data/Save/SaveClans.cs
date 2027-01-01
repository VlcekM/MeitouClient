using System.Text.Json;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;

namespace Meitou.Data.Save;

/// <summary>
/// The clans of a save (Meitou-only, docs/formats/save.md "Clans"): the players' mode, the human factions beyond the game data's, with their
/// treaties and the squads and characters they hold, kept in <see cref="SaveFolder.ClansDirectory"/> beside the original's files, which never name
/// one. The squads are platoons whose records and files are written by the same writer as the player's (<see cref="Platoons"/>), kept out of
/// <c>quick.save</c> and <c>platoon/</c>; the rest is <see cref="SaveFolder.ClansName"/>, UTF-8 JSON keyed by faction id strings, never by the
/// indexes of a mod list.
/// </summary>
public sealed class SaveClans
{
    #region Contents

    /// <summary>
    /// The format this code writes and reads; any other reads as unreadable.
    /// </summary>
    const int Format = 1;

    /// <summary>
    /// How the human players share the world (<c>PlayerMode</c>: 0 shared coop, 1 free clans), so a free clans game reloads as one even before it
    /// has a clan.
    /// </summary>
    public int Mode { get; set; }

    /// <summary>
    /// Whether human factions harm each other only at a war both declared (<c>PlayerRoster.MutualWar</c>); written only when on.
    /// </summary>
    public bool MutualWar { get; set; }

    /// <summary>
    /// The record id of the start the game was begun with (<c>PlayerRoster.StartId</c>), which a clan restart takes; null when not kept, and then
    /// not written.
    /// </summary>
    public string? Start { get; set; }

    /// <summary>
    /// The clans in the order they were founded (the order they are numbered in).
    /// </summary>
    public List<SaveClan> Clans { get; } = [];

    /// <summary>
    /// The treaties between human factions that are not neutral.
    /// </summary>
    public List<SaveTreaty> Treaties { get; } = [];

    /// <summary>
    /// The ids of the clans the player faction (the game data's) has met: its own met list in <c>quick.save</c> is the original's, which knows no clan.
    /// </summary>
    public List<string> PlayerKnown { get; } = [];

    /// <summary>
    /// The clans' squads: PLATOON records (outside <c>quick.save</c>, in <see cref="SaveFolder.ClansSquadsName"/>) with their files and characters.
    /// A capture holds them in <see cref="SaveGame.Platoons"/> while it writes and files them back here (<see cref="SaveGame.ShelveClanPlatoons"/>).
    /// </summary>
    public List<SavePlatoon> Platoons { get; } = [];

    /// <summary>
    /// The player ids bound to a faction (the game data's player faction's id, or a clan's): a player who joins again with a known id is seated on
    /// that faction as it stands.
    /// </summary>
    public List<SaveBinding> Bindings { get; } = [];

    /// <summary>
    /// Writes each player id in the bindings, the roles' owners and leaders, the characters' <see cref="JoinedWith"/> and the map pins' owners as
    /// <paramref name="hide"/> names it, for a save that leaves the server (a feedback report): on a server the ids are the players' identities, which
    /// only the host and the admins see. A pin's owner name goes with its id. A new member that keeps a player id belongs here too.
    /// </summary>
    public void HideIdentities(Func<string, string> hide)
    {
        for (int i = 0; i < Bindings.Count; i++) Bindings[i] = Bindings[i] with { PlayerId = hide(Bindings[i].PlayerId), Alias = null };
        for (int i = 0; i < Roles.Count; i++)
        {
            var roles = Roles[i];
            Roles[i] = roles with { Owner = roles.Owner is { } owner ? hide(owner) : null, Leaders = [.. roles.Leaders.Select(hide)] };
        }

        foreach (var (character, member) in JoinedWith.ToArray()) JoinedWith[character] = hide(member);
        for (int i = 0; i < Pins.Count; i++)
        {
            if (Pins[i].OwnerKey is not { Length: > 0 } key) continue;

            string owner = hide(key);
            Pins[i] = Pins[i] with { OwnerKey = owner, OwnerName = owner };
        }
    }

    /// <summary>
    /// The slaves a clan owns: the original's files cannot name the clan or its characters, so each owner is kept here by the slave's handle.
    /// </summary>
    public List<SaveClanSlave> SlaveOwners { get; } = [];

    /// <summary>
    /// What squads keep for a clan (the squad's entry for it and its TEMP_ALLY flag), by platoon record id; the player faction's is on the platoon's
    /// own record.
    /// </summary>
    public List<SaveClanMemory> Memory { get; } = [];

    /// <summary>
    /// Who runs each human faction that has more than its first player as owner: its owner and leaders (<c>FactionRoles</c>), by faction id.
    /// </summary>
    public List<SaveFactionRoles> Roles { get; } = [];

    /// <summary>
    /// The Haul to storage of each human faction whose setting is not the default Private, by faction id.
    /// </summary>
    public List<SaveHaulReach> HaulReaches { get; } = [];

    /// <summary>
    /// Custom player-placed map pins saved with their sharing scope and owning faction/player.
    /// </summary>
    public List<SaveMapPin> Pins { get; } = [];

    /// <summary>
    /// Each end of a carry across the boundary between the original and clan platoon files.
    /// </summary>
    public Dictionary<Hand, (Hand Partner, bool Carrier)> Carries { get; } = [];

    /// <summary>
    /// Full character handles to the persistent player ids of the members who brought them into a faction.
    /// </summary>
    public Dictionary<Hand, string> JoinedWith { get; } = [];

    /// <summary>
    /// Per-clan dialogue locks set on NPCs in <c>FreeClans</c> mode (character handle, clan id, DIALOGUE string id and locked flag).
    /// </summary>
    public List<SaveClanDialogueLock> DialogueLocks { get; } = [];

    /// <summary>
    /// The contracts whose mission target or employer is a clan's character, which the original's files cannot name, by platoon record id.
    /// </summary>
    public List<SaveClanContract> Contracts { get; } = [];

    /// <summary>
    /// Active temporary coalitions saved in <c>FreeClans</c> mode.
    /// </summary>
    public List<SaveCoalition> Coalitions { get; } = [];

    /// <summary>
    /// Active first-class N-to-N wars saved in <c>FreeClans</c> mode.
    /// </summary>
    public List<SaveActiveWar> Wars { get; } = [];

    #endregion

    #region Files

    /// <summary>
    /// The clans of the save folder (<see cref="SaveFolder.ClansName"/>) with their squads; null when it has none, or when the file cannot be read
    /// (noted in <paramref name="problems"/>: a damaged file never fails a load). A squad whose files cannot be read is left out, with a note.
    /// </summary>
    public static SaveClans? Read(SaveFolder folder, List<string> problems)
    {
        if (!folder.Exists(SaveFolder.ClansName)) return null;

        var clans = ReadJson(folder.ReadAllBytes(SaveFolder.ClansName));
        if (clans is null)
        {
            problems.Add($"{SaveFolder.ClansName} could not be read; the save has no clans.");
            return null;
        }

        clans.ReadSquads(folder, problems);
        return clans;
    }

    /// <summary>
    /// The clan the player of identity <paramref name="playerId"/> is bound to; null for no player, one with no binding and one who plays the player
    /// faction itself.
    /// </summary>
    public SaveClan? ClanOfPlayer(string? playerId)
    {
        if (playerId is null) return null;

        string? faction = Bindings.FirstOrDefault(b => b.PlayerId == playerId || b.Alias == playerId).Faction;
        return Clans.FirstOrDefault(c => c.Id == faction && !c.Dissolved);
    }

    /// <summary>
    /// The living characters in <paramref name="clan"/>'s squads, read from <paramref name="folder"/> (the squads of a <see cref="ReadJson"/> are not
    /// read).
    /// </summary>
    internal static int CountMembers(SaveFolder folder, SaveClan clan)
    {
        var squads = new SaveClans();
        squads.ReadSquads(folder, [], clan.Id);
        return squads.Platoons.Sum(p => p.Characters.Count(c => c.Medical?.Bools.GetValueOrDefault("dead") != true));
    }

    /// <summary>
    /// The clans' platoons of the save folder: the records of <see cref="SaveFolder.ClansSquadsName"/> and each one's file; with
    /// <paramref name="onlyClan"/>, that faction id's alone.
    /// </summary>
    void ReadSquads(SaveFolder folder, List<string> problems, string? onlyClan = null)
    {
        if (!folder.Exists(SaveFolder.ClansSquadsName)) return;

        try
        {
            foreach (var record in folder.ReadFile(SaveFolder.ClansSquadsName).Records.Where(r => r.RecordType == FcsRecordType.Platoon))
            {
                var platoon = new SavePlatoon(record, null);
                if (onlyClan is not null && platoon.FactionId != onlyClan) continue;

                platoon.File = platoon.FileName is { } name && folder.Exists(PathOf(name)) ? SaveFile.Read(folder.ReadAllBytes(PathOf(name))) : null;
                SaveGame.BuildCharacters(platoon);
                Platoons.Add(platoon);
            }
        }
        catch (FcsFormatException e)
        {
            problems.Add($"The clans' squads could not be read ({e.Message}); the clans have none.");
            Platoons.Clear();
        }
    }

    /// <summary>
    /// The name of a clan platoon's file in the save folder: its <c>content file</c> (<c>platoon/&lt;name&gt;.platoon</c>) under
    /// <see cref="SaveFolder.ClansDirectory"/>.
    /// </summary>
    static string PathOf(string contentFile) => SaveFolder.ClansDirectory + "/" + contentFile;

    /// <summary>
    /// The files of the clans' platoons as (name in the save folder, file).
    /// </summary>
    public IEnumerable<(string Name, SaveFile File)> PlatoonFiles()
    {
        foreach (var platoon in Platoons)
            if (platoon.File is not null && platoon.FileName is { } name)
                yield return (PathOf(name), platoon.File);
    }

    /// <summary>
    /// The file of the clans' PLATOON records (<see cref="SaveFolder.ClansSquadsName"/>), numbered from 1.
    /// </summary>
    public SaveFile SquadsFile() => SquadsFile(detached: false);

    /// <summary>
    /// Assigns the clan file numbers in platoon order. A background copy must only renumber its own records.
    /// </summary>
    SaveFile SquadsFile(bool detached)
    {
        var file = new SaveFile();
        file.Records.EnsureCapacity(Platoons.Count);
        foreach (var platoon in Platoons)
        {
            var record = detached ? platoon.Record.Clone() : platoon.Record;
            record.Id = file.Records.Count + 1;
            file.Records.Add(record);
        }

        file.Data.NextId = file.Records.Count;
        return file;
    }

    /// <summary>
    /// A deep copy: nothing is shared with this one.
    /// </summary>
    public SaveClans Clone()
    {
        var copy = ReadJson(WriteJson())!;
        CopyPlatoons(copy);
        return copy;
    }

    /// <summary>
    /// ClanSave.Freeze rebuilds each clan from live state except for properties of unregistered towns. Its final pass carries forward
    /// links and memories for unloaded characters and squads. Skip the JSON round trip for all the buildings and items it replaces.
    /// </summary>
    internal SaveClans CopyForCapture()
    {
        var copy = new SaveClans();
        foreach (var clan in Clans)
        {
            if (clan.Properties.Count == 0) continue;

            var saved = new SaveClan { Id = clan.Id, Name = clan.Name };
            foreach (var property in clan.Properties)
            {
                var target = new SaveClanProperty { Building = property.Building };
                property.State.CopyTo(target.State);
                saved.Properties.Add(target);
            }

            copy.Clans.Add(saved);
        }

        copy.Memory.AddRange(Memory);
        copy.SlaveOwners.AddRange(SlaveOwners);
        copy.DialogueLocks.AddRange(DialogueLocks);
        foreach (var (key, value) in Carries) copy.Carries.Add(key, value);
        CopyPlatoons(copy);
        return copy;
    }

    /// <summary>
    /// Copies the squads with the numbering of <see cref="SquadsFile"/> without renumbering records on the loaded world.
    /// </summary>
    void CopyPlatoons(SaveClans copy)
    {
        var squads = SquadsFile(detached: true);
        var byId = squads.Records.ToDictionary(r => r.StringId, StringComparer.Ordinal);
        copy.Platoons.EnsureCapacity(Platoons.Count);
        foreach (var platoon in Platoons)
        {
            var clone = new SavePlatoon(byId[platoon.Record.StringId], platoon.File?.Copy());
            SaveGame.BuildCharacters(clone);
            copy.Platoons.Add(clone);
        }
    }

    #endregion

    #region Writing

    /// <summary>
    /// The bytes of <see cref="SaveFolder.ClansName"/>.
    /// </summary>
    public byte[] WriteJson()
    {
        using var stream = new MemoryStream();
        WriteJson(stream);
        return stream.ToArray();
    }

    /// <summary>
    /// Writes each clan directly to the sidecar. Flush large batches so the writer doesn't hold the whole server's buildings in memory.
    /// </summary>
    internal void WriteJson(Stream stream)
    {
        using var w = new Utf8JsonWriter(stream);
        w.WriteStartObject();
        w.WriteNumber("format", Format);
        w.WriteNumber("mode", Mode);
        if (MutualWar) w.WriteBoolean("mutualWar", true);
        if (Start is { } start) w.WriteString("start", start);
        w.WriteStartArray("clans");
        foreach (var clan in Clans)
        {
            WriteClan(w, clan);
            FlushBatch(w);
        }

        w.WriteEndArray();
        w.WriteStartArray("treaties");
        foreach (var treaty in Treaties) WriteTreaty(w, treaty);
        w.WriteEndArray();
        WriteIds(w, "playerKnown", PlayerKnown);
        ClanStateJson.WriteTop(w, this);
        w.WriteEndObject();
    }

    /// <summary>
    /// Drains the writer between records once it holds at least one save file buffer.
    /// </summary>
    internal static void FlushBatch(Utf8JsonWriter writer)
    {
        if (writer.BytesPending >= SaveFile.WriteBufferSize) writer.Flush();
    }

    /// <summary>
    /// One clan's object.
    /// </summary>
    static void WriteClan(Utf8JsonWriter w, SaveClan clan)
    {
        w.WriteStartObject();
        w.WriteString("id", clan.Id);
        w.WriteString("name", clan.Name);
        if (clan.FactionName is { } renamed) w.WriteString("factionName", renamed);
        if (clan.FactionTag is { Length: > 0 } tag) w.WriteString("factionTag", tag);
        if (clan.FactionColour is { Length: > 0 } colour) w.WriteString("factionColour", colour);
        w.WriteNumber("money", clan.Money);
        w.WriteNumber("squadAi", clan.SquadAi);
        w.WriteBoolean("banditsLoot", clan.BanditsLoot);
        if (clan.Dissolved) w.WriteBoolean("dissolved", true);
        if (clan.LastOnlineUtc > 0) w.WriteNumber("lastOnlineUtc", clan.LastOnlineUtc);
        if (clan.DissolvedUtc > 0) w.WriteNumber("dissolvedUtc", clan.DissolvedUtc);
        WriteIds(w, "known", clan.Known);
        if (clan.MapsRead.Count > 0) WriteIds(w, "mapsRead", clan.MapsRead);
        if (clan.DismantleStash is { Length: > 0 } stash) w.WriteString("dismantleStash", stash);
        w.WriteStartArray("towns");
        foreach (var town in clan.Towns) WriteTown(w, town);
        w.WriteEndArray();
        w.WriteStartArray("factions");
        foreach (var row in clan.Rows) WriteRow(w, row);
        w.WriteEndArray();
        ClanStateJson.WriteClan(w, clan);
        w.WriteEndObject();
    }

    /// <summary>
    /// A list of faction ids as an array.
    /// </summary>
    static void WriteIds(Utf8JsonWriter w, string name, List<string> ids)
    {
        w.WriteStartArray(name);
        foreach (string id in ids) w.WriteStringValue(id);
        w.WriteEndArray();
    }

    /// <summary>
    /// One town's knowledge as an object.
    /// </summary>
    static void WriteTown(Utf8JsonWriter w, SaveClanTown town)
    {
        w.WriteStartObject();
        w.WriteString("instance", town.Instance);
        w.WriteNumber("flags", town.Flags);
        w.WriteEndObject();
    }

    /// <summary>
    /// One game data faction's row of a clan as an object.
    /// </summary>
    static void WriteRow(Utf8JsonWriter w, SaveClanRow row)
    {
        w.WriteStartObject();
        w.WriteString("id", row.Faction);
        w.WriteNumber("relation", row.Relation);
        w.WriteBoolean("war", row.War);
        w.WriteNumber("trust", row.Trust);
        w.WriteNumber("rank", row.Rank);
        w.WriteEndObject();
    }

    /// <summary>
    /// One treaty as an object.
    /// </summary>
    static void WriteTreaty(Utf8JsonWriter w, SaveTreaty treaty)
    {
        w.WriteStartObject();
        w.WriteString("a", treaty.A);
        w.WriteString("b", treaty.B);
        w.WriteNumber("treaty", (int)treaty.Treaty);
        w.WriteEndObject();
    }

    #endregion

    #region Reading

    /// <summary>
    /// The clans of <paramref name="json"/> (without their squads); null for a file that is not JSON of this format (a damaged file never fails a
    /// load). A clan or treaty that is malformed, or whose id an earlier clan has, is dropped alone.
    /// </summary>
    public static SaveClans? ReadJson(byte[] json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Int(root, "format") is not Format) return null;

            bool mutualWar = root.TryGetProperty("mutualWar", out var war) && war.ValueKind == JsonValueKind.True;
            var clans = new SaveClans { Mode = Int(root, "mode") ?? 0, MutualWar = mutualWar, Start = Text(root, "start") };
            foreach (var item in Items(root, "clans"))
                if (ReadClan(item) is { } clan && clans.Clans.TrueForAll(c => c.Id != clan.Id)) clans.Clans.Add(clan);

            foreach (var item in Items(root, "treaties"))
                if (ReadTreaty(item) is { } treaty) clans.Treaties.Add(treaty);

            clans.PlayerKnown.AddRange(Strings(root, "playerKnown"));
            ClanStateJson.ReadTop(root, clans);
            return clans;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// One clan; null for a malformed one (no id or name).
    /// </summary>
    static SaveClan? ReadClan(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object || Text(item, "id") is not { Length: > 0 } id || Text(item, "name") is not { } name) return null;

        var clan = new SaveClan
        {
            Id = id,
            Name = name,
            FactionName = Text(item, "factionName"),
            FactionTag = Text(item, "factionTag"),
            FactionColour = Text(item, "factionColour"),
            Money = Long(item, "money"),
            LastOnlineUtc = Long(item, "lastOnlineUtc"),
            DissolvedUtc = Long(item, "dissolvedUtc"),
            SquadAi = Int(item, "squadAi") ?? 0,
            BanditsLoot = !item.TryGetProperty("banditsLoot", out var loot) || loot.ValueKind != JsonValueKind.False,
            Dissolved = item.TryGetProperty("dissolved", out var dissolved) && dissolved.ValueKind == JsonValueKind.True,
            DismantleStash = Text(item, "dismantleStash"),
        };
        clan.Known.AddRange(Strings(item, "known"));
        clan.MapsRead.AddRange(Strings(item, "mapsRead"));
        foreach (var town in Items(item, "towns"))
            if (Text(town, "instance") is { Length: > 0 } instance) clan.Towns.Add(new SaveClanTown(instance, Int(town, "flags") ?? 0));

        foreach (var row in Items(item, "factions"))
            if (ReadRow(row) is { } read) clan.Rows.Add(read);

        ClanStateJson.ReadClan(item, clan);
        return clan;
    }

    /// <summary>
    /// One faction row; null for a malformed one (no id).
    /// </summary>
    static SaveClanRow? ReadRow(JsonElement row)
    {
        if (Text(row, "id") is not { Length: > 0 } id) return null;

        return new SaveClanRow(id, Float(row, "relation"), row.TryGetProperty("war", out var war) && war.ValueKind == JsonValueKind.True,
            Float(row, "trust"), Int(row, "rank") ?? 0);
    }

    /// <summary>
    /// One treaty; null for a malformed one (a missing id, or a treaty number that is neither allied nor at war).
    /// </summary>
    static SaveTreaty? ReadTreaty(JsonElement item)
    {
        if (Text(item, "a") is not { Length: > 0 } a || Text(item, "b") is not { Length: > 0 } b || Int(item, "treaty") is not { } kind) return null;

        var treaty = (FactionTreaty)kind;
        return treaty is FactionTreaty.Allied or FactionTreaty.War ? new SaveTreaty(a, b, treaty) : null;
    }

    /// <summary>
    /// The elements of the array property <paramref name="name"/> of an object (none when it has none).
    /// </summary>
    internal static IEnumerable<JsonElement> Items(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var array) && array.ValueKind == JsonValueKind.Array
            ? array.EnumerateArray()
            : [];

    /// <summary>
    /// The non-empty strings of the array property <paramref name="name"/>.
    /// </summary>
    internal static IEnumerable<string> Strings(JsonElement parent, string name) =>
        Items(parent, name).Where(e => e.ValueKind == JsonValueKind.String && e.GetString() is { Length: > 0 }).Select(e => e.GetString()!);

    /// <summary>
    /// The string property <paramref name="name"/> of an object; null when it is not there or not a string.
    /// </summary>
    internal static string? Text(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.String
            ? e.GetString()
            : null;

    /// <summary>
    /// The whole number property <paramref name="name"/> of an object that fits an int; null for anything else.
    /// </summary>
    internal static int? Int(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out int v)
            ? v
            : null;

    /// <summary>
    /// The whole number property <paramref name="name"/> of an object that fits a long (0 when it is not there).
    /// </summary>
    internal static long Long(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.Number && e.TryGetInt64(out long v) ? v : 0;

    /// <summary>
    /// The number property <paramref name="name"/> of an object as a float (0 when it is not there).
    /// </summary>
    internal static float Float(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.Number && e.TryGetSingle(out float v) ? v : 0;

    #endregion
}

/// <summary>
/// One clan of a save (<see cref="SaveClans"/>): its id and name, what its players share (<c>PlayerFaction</c>'s money, rename, squad AI options,
/// factions met and town knowledge, as the player faction's are kept in the original's files) and its row per game data faction.
/// </summary>
public sealed class SaveClan
{
    /// <summary>
    /// The clan's faction id, never one the game data has.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>
    /// The name the clan was founded with.
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// The name the faction tab shows once renamed; null: <see cref="Name"/>.
    /// </summary>
    public string? FactionName { get; init; }

    /// <summary>
    /// The custom 3-letter tag shown before player names in multiplayer; null: derived from the faction name.
    /// </summary>
    public string? FactionTag { get; init; }

    /// <summary>
    /// The custom COLOR_DATA id chosen for the clan's faction dye (Meitou UI); null: the faction record's own scheme.
    /// </summary>
    public string? FactionColour { get; init; }

    /// <summary>
    /// The clan's money in cats.
    /// </summary>
    public long Money { get; init; }

    /// <summary>
    /// The squad AI options (the flags of <c>SquadAi</c>).
    /// </summary>
    public int SquadAi { get; init; }

    /// <summary>
    /// The "Bandits loot the player" option.
    /// </summary>
    public bool BanditsLoot { get; init; } = true;

    /// <summary>
    /// Whether the clan was dissolved: nobody is left in it and what it owns is abandoned (written only when true).
    /// </summary>
    public bool Dissolved { get; init; }

    /// <summary>
    /// Last multiplayer presence in Unix seconds, zero if unknown.
    /// </summary>
    public long LastOnlineUtc { get; init; }

    /// <summary>
    /// Multiplayer clan dissolution in Unix seconds, zero before dissolution or for older saves.
    /// </summary>
    public long DissolvedUtc { get; init; }

    /// <summary>
    /// The ids of the factions the clan has met (game data factions and clans).
    /// </summary>
    public List<string> Known { get; } = [];

    /// <summary>
    /// The MAP_ITEM ids the clan read under Learn in place (written only when not empty).
    /// </summary>
    public List<string> MapsRead { get; } = [];

    /// <summary>
    /// JSON-encoded <c>DismantleStash</c> holding admin-dismantled building refunds and removed count (written only when non-empty).
    /// </summary>
    public string? DismantleStash { get; init; }

    /// <summary>
    /// What the clan knows of the placed towns, by instance id.
    /// </summary>
    public List<SaveClanTown> Towns { get; } = [];

    /// <summary>
    /// The clan's row for each game data faction: their view of it, its war flag, and its global trust and rank with them.
    /// </summary>
    public List<SaveClanRow> Rows { get; } = [];

    /// <summary>
    /// The clan's research; null: none.
    /// </summary>
    public SaveClanResearch? Research { get; set; }

    /// <summary>
    /// The formation of the clan's squads (<c>SquadFormation</c>); null: the default.
    /// </summary>
    public int? Formation { get; set; }

    /// <summary>
    /// The camps and nests the clan knows.
    /// </summary>
    public List<SaveClanCamp> Camps { get; } = [];

    /// <summary>
    /// The outposts of the clan.
    /// </summary>
    public List<SaveClanOutpost> Outposts { get; } = [];

    /// <summary>
    /// The buildings the clan built.
    /// </summary>
    public List<SaveClanSite> Sites { get; } = [];

    /// <summary>
    /// The level buildings the clan owns.
    /// </summary>
    public List<SaveClanProperty> Properties { get; } = [];

    /// <summary>
    /// The clan's claimed rocks and their machines, as the rock machine keys (<c>RockMachineSave</c>); null: none.
    /// </summary>
    public SaveKeys? Rocks { get; set; }

    /// <summary>
    /// The game hour each dialogue node with a repetition limit was last used for this clan in <c>FreeClans</c> mode (written only when not empty).
    /// </summary>
    public SortedDictionary<string, float> LineUses { get; } = new(StringComparer.Ordinal);
}

/// <summary>
/// What a clan knows of a placed town: the town's instance id and the knowledge flags (<c>TownKnowledge</c>).
/// </summary>
public readonly record struct SaveClanTown(string Instance, int Flags);

/// <summary>
/// A clan's row for the game data faction <paramref name="Faction"/> (its id): that faction's relation towards the clan, the war flag, and the clan's
/// global trust and rank with it.
/// </summary>
public readonly record struct SaveClanRow(string Faction, float Relation, bool War, float Trust, int Rank);

/// <summary>
/// A treaty between two human factions (<paramref name="A"/> and <paramref name="B"/> are faction ids, the game data's player faction's or a clan's).
/// </summary>
public readonly record struct SaveTreaty(string A, string B, FactionTreaty Treaty);
