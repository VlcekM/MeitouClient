using System.Globalization;
using System.Text.Json;

namespace Meitou.Data.Save;

/// <summary>
/// Meitou's lost blueprint recovery (docs/game/loot-recovery.md), kept in <see cref="SaveFolder.LootRecoveryName"/> beside the original's files,
/// which are not touched: UTF-8 JSON <c>{ "format": 1, "enabled", "delayDays", "complete", "nextCopy", "copies": [ { "id", "research", "sold" } ],
/// "research": [ { "id", "spent", "retired", "due", "sites": [ { "building", "fixture", "list", "owner" } ] } ] }</c>. Copy ids are hex. A file that
/// is missing, unreadable or of another format reads as null: the world's tracking is then incomplete and nothing is ever restored in it.
/// </summary>
public static class SaveLootRecovery
{
    /// <summary>
    /// The file format this code writes and reads; any other reads as null.
    /// </summary>
    const int Format = 1;

    /// <summary>
    /// A tracked blueprint copy: its id (the item's mark), the research it teaches, and whether it was ever sold to a shop.
    /// </summary>
    public sealed record Copy(ulong Id, string Research, bool Sold);

    /// <summary>
    /// Where a one-time loot site first placed a blueprint: the home building's key, the container's fixture id, the vendor list it came from and
    /// the container's owner faction then.
    /// </summary>
    public sealed record Site(string Building, string Fixture, string List, int Owner);

    /// <summary>
    /// The recovery state of one research: its replacement spent, recovery retired (learned or every site gone), the game hour a replacement is due
    /// (null: none pending), and the sites that placed it.
    /// </summary>
    public sealed record Research(string Id, bool Spent, bool Retired, double? Due, IReadOnlyList<Site> Sites);

    /// <summary>
    /// The whole file: the per-save option and delay, whether tracking has run since the world was made, the next copy id, the copies and the
    /// research entries.
    /// </summary>
    public sealed record Contents(bool Enabled, float DelayDays, bool Complete, ulong NextCopy, IReadOnlyList<Copy> Copies,
        IReadOnlyList<Research> Entries);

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
            w.WriteBoolean("enabled", contents.Enabled);
            w.WriteNumber("delayDays", contents.DelayDays);
            w.WriteBoolean("complete", contents.Complete);
            w.WriteString("nextCopy", Hex(contents.NextCopy));
            WriteCopies(w, contents.Copies);
            WriteEntries(w, contents.Entries);
            w.WriteEndObject();
        }

        return stream.ToArray();
    }

    /// <summary>
    /// The copies' array.
    /// </summary>
    static void WriteCopies(Utf8JsonWriter w, IReadOnlyList<Copy> copies)
    {
        w.WriteStartArray("copies");
        foreach (var c in copies)
        {
            w.WriteStartObject();
            w.WriteString("id", Hex(c.Id));
            w.WriteString("research", c.Research);
            w.WriteBoolean("sold", c.Sold);
            w.WriteEndObject();
        }

        w.WriteEndArray();
    }

    /// <summary>
    /// The research entries' array, each with its sites.
    /// </summary>
    static void WriteEntries(Utf8JsonWriter w, IReadOnlyList<Research> entries)
    {
        w.WriteStartArray("research");
        foreach (var e in entries)
        {
            w.WriteStartObject();
            w.WriteString("id", e.Id);
            w.WriteBoolean("spent", e.Spent);
            w.WriteBoolean("retired", e.Retired);
            if (e.Due is { } due) w.WriteNumber("due", due);
            w.WriteStartArray("sites");
            foreach (var s in e.Sites) WriteSite(w, s);
            w.WriteEndArray();
            w.WriteEndObject();
        }

        w.WriteEndArray();
    }

    /// <summary>
    /// One site's object.
    /// </summary>
    static void WriteSite(Utf8JsonWriter w, Site s)
    {
        w.WriteStartObject();
        w.WriteString("building", s.Building);
        w.WriteString("fixture", s.Fixture);
        w.WriteString("list", s.List);
        w.WriteNumber("owner", s.Owner);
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
            var entries = root.GetProperty("research").EnumerateArray().Select(ReadEntry).ToList();
            float delay = root.GetProperty("delayDays").GetSingle();
            return new Contents(root.GetProperty("enabled").GetBoolean(), float.IsFinite(delay) ? delay : 7,
                root.GetProperty("complete").GetBoolean(), ParseHex(root.GetProperty("nextCopy").GetString()), copies, entries);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or KeyNotFoundException or OverflowException)
        {
            return null;
        }
    }

    /// <summary>
    /// One copy of the file.
    /// </summary>
    static Copy ReadCopy(JsonElement c) =>
        new(ParseHex(c.GetProperty("id").GetString()), c.GetProperty("research").GetString() ?? "", c.GetProperty("sold").GetBoolean());

    /// <summary>
    /// One research entry of the file.
    /// </summary>
    static Research ReadEntry(JsonElement e)
    {
        double? due = e.TryGetProperty("due", out var d) ? d.GetDouble() : null;
        var sites = e.GetProperty("sites").EnumerateArray().Select(ReadSite).ToList();
        return new Research(e.GetProperty("id").GetString() ?? "", e.GetProperty("spent").GetBoolean(), e.GetProperty("retired").GetBoolean(), due,
            sites);
    }

    /// <summary>
    /// One site of the file.
    /// </summary>
    static Site ReadSite(JsonElement s) => new(s.GetProperty("building").GetString() ?? "", s.GetProperty("fixture").GetString() ?? "",
        s.GetProperty("list").GetString() ?? "", s.GetProperty("owner").GetInt32());

    /// <summary>
    /// <paramref name="value"/> as 16 hex digits.
    /// </summary>
    internal static string Hex(ulong value) => value.ToString("x16", CultureInfo.InvariantCulture);

    /// <summary>
    /// The number of a hex text (<see cref="FormatException"/> for one that is not).
    /// </summary>
    internal static ulong ParseHex(string? text) => ulong.Parse(text ?? "", NumberStyles.HexNumber, CultureInfo.InvariantCulture);
}
