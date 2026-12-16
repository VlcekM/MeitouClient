using System.Text.Json;

namespace Meitou.Data.Save;

/// <summary>
/// The living Meitou-grade weapons a server's Meitou limit tracks (docs/simulation.md "Meitou limit"), kept in <see cref="SaveFolder.MeitouLimitName"/>
/// beside the original's files, which are not touched: UTF-8 JSON <c>{ "format": 1, "nextCopy", "copies": [ { "id", "record", "model", "maker" } ] }</c>.
/// Copy ids are hex, as each copy's item mark holds them. A file that is missing, unreadable or of another format reads as null: the limit then
/// tracks only what it finds in the world.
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
    /// The whole file: the next copy id and the copies.
    /// </summary>
    public sealed record Contents(ulong NextCopy, IReadOnlyList<Copy> Copies);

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
            return new Contents(SaveLootRecovery.ParseHex(root.GetProperty("nextCopy").GetString()), copies);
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
    /// A string property of <paramref name="e"/> ("" for null).
    /// </summary>
    static string Text(JsonElement e, string name) => e.GetProperty(name).GetString() ?? "";
}
