using System.Text.Json;

namespace Meitou.Data.Save;

/// <summary>
/// The living Meitou-grade weapons a server's Meitou limit tracks (docs/simulation.md "Meitou limit"), kept in <see cref="SaveFolder.MeitouLimitName"/>
/// beside the original's files, which are not touched: UTF-8 JSON <c>{ "format": 1, "nextCopy", "copies": [ { "id", "record", "model", "maker" } ],
/// "returned": [ id ], "notices": [ { "player", "weapon", "model", "offline" } ] }</c>. Copy ids are hex, as each copy's item mark holds them;
/// <c>returned</c> (optional) are the copies an admin returned before their weapons were found, <c>notices</c> (optional) the returns to the pool
/// their players have not been told of. A file that is missing, unreadable or of another format reads as
/// null: the limit then tracks only what it finds in the world.
/// </summary>
public static class SaveMeitouLimit
{
    /// <summary>
    /// The file format this code writes and reads; any other reads as null.
    /// </summary>
    const int Format = 1;

    /// <summary>
    /// A tracked copy: its id (the item's mark) and its kind, the weapon record, model and maker.
    /// </summary>
    public sealed record Copy(ulong Id, string Record, string Model, string Maker);

    /// <summary>
    /// A return to the pool a player is still to be told of: the player's identity, the weapon's name, the name of the model it was given and
    /// whether it was made while the player was offline.
    /// </summary>
    public sealed record Notice(string Player, string Weapon, string Model, bool Offline);

    /// <summary>
    /// The whole file: the next copy id, the copies, the copies returned before their weapons were found and the notices owed.
    /// </summary>
    public sealed record Contents(ulong NextCopy, IReadOnlyList<Copy> Copies, IReadOnlyList<ulong> Returned, IReadOnlyList<Notice> Notices);

    /// <summary>
    /// The file for <paramref name="contents"/>.
    /// </summary>
    public static byte[] Write(Contents contents)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteNumber("format", Format);
            w.WriteString("nextCopy", SaveLootRecovery.Hex(contents.NextCopy));
            w.WriteStartArray("copies");
            foreach (var c in contents.Copies) WriteCopy(w, c);
            w.WriteEndArray();
            w.WriteStartArray("returned");
            foreach (ulong id in contents.Returned) w.WriteStringValue(SaveLootRecovery.Hex(id));
            w.WriteEndArray();
            w.WriteStartArray("notices");
            foreach (var n in contents.Notices) WriteNotice(w, n);
            w.WriteEndArray();
            w.WriteEndObject();
        }

        return stream.ToArray();
    }

    /// <summary>
    /// One copy's object.
    /// </summary>
    static void WriteCopy(Utf8JsonWriter w, Copy c)
    {
        w.WriteStartObject();
        w.WriteString("id", SaveLootRecovery.Hex(c.Id));
        w.WriteString("record", c.Record);
        w.WriteString("model", c.Model);
        w.WriteString("maker", c.Maker);
        w.WriteEndObject();
    }

    /// <summary>
    /// One notice's object.
    /// </summary>
    static void WriteNotice(Utf8JsonWriter w, Notice n)
    {
        w.WriteStartObject();
        w.WriteString("player", n.Player);
        w.WriteString("weapon", n.Weapon);
        w.WriteString("model", n.Model);
        w.WriteBoolean("offline", n.Offline);
        w.WriteEndObject();
    }

    /// <summary>
    /// The contents of <paramref name="json"/>; null for anything that is not a file of this format (a damaged file never fails a load).
    /// </summary>
    public static Contents? Read(byte[]? json)
    {
        if (json is null) return null;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("format", out var format) || format.GetInt32() != Format)
                return null;

            var copies = root.GetProperty("copies").EnumerateArray().Select(ReadCopy).ToList();
            List<ulong> returned = root.TryGetProperty("returned", out var ids) ? [.. ids.EnumerateArray().Select(ReadId)] : [];
            List<Notice> notices = root.TryGetProperty("notices", out var owed) ? [.. owed.EnumerateArray().Select(ReadNotice)] : [];
            return new Contents(SaveLootRecovery.ParseHex(root.GetProperty("nextCopy").GetString()), copies, returned, notices);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or KeyNotFoundException or OverflowException)
        {
            return null;
        }
    }

    /// <summary>
    /// One copy of the file.
    /// </summary>
    static Copy ReadCopy(JsonElement c) => new(SaveLootRecovery.ParseHex(c.GetProperty("id").GetString()), Text(c, "record"), Text(c, "model"),
        Text(c, "maker"));

    /// <summary>
    /// One notice of the file.
    /// </summary>
    static Notice ReadNotice(JsonElement n) => new(Text(n, "player"), Text(n, "weapon"), Text(n, "model"), n.GetProperty("offline").GetBoolean());

    /// <summary>
    /// One hex copy id of the file.
    /// </summary>
    static ulong ReadId(JsonElement id) => SaveLootRecovery.ParseHex(id.GetString());

    /// <summary>
    /// A string property of <paramref name="e"/> ("" for null).
    /// </summary>
    static string Text(JsonElement e, string name) => e.GetProperty(name).GetString() ?? "";
}
