using System.Text.Json;

namespace Meitou.Data.Fcs;

/// <summary>
/// Meitou's text form of a language's record translation (<c>locale/&lt;code&gt;/&lt;code&gt;.translation.json</c>, docs/formats/localisation.md
/// "Data translation"): what a <c>.translation</c> file's changes would say, keyed by record id, with no English in it. A JSON object maps each
/// record's string id to an object with an optional <c>name</c> (the translated name) and an optional <c>strings</c> object (string field to
/// translated text), e.g. <c>{"579-gamedata.base": {"name": "…", "strings": {"description": "…"}}}</c>.
/// </summary>
public static class RecordTextFile
{
    /// <summary>
    /// One record's translated texts: its new name, if any, and the string fields it sets.
    /// </summary>
    public sealed record Entry(string StringId, string? Name, IReadOnlyDictionary<string, string> Strings);

    /// <summary>
    /// Reads the file at <paramref name="path"/>. Throws <see cref="JsonException"/> on text that is not such an object.
    /// </summary>
    public static List<Entry> Read(string path)
    {
        using var stream = File.OpenRead(path);
        using var document = JsonDocument.Parse(stream);
        if (document.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException("a record translation is a JSON object");

        var entries = new List<Entry>();
        foreach (var record in document.RootElement.EnumerateObject())
            entries.Add(EntryOf(record));
        return entries;
    }

    /// <summary>
    /// The entry of one record's property.
    /// </summary>
    static Entry EntryOf(JsonProperty record)
    {
        if (record.Value.ValueKind != JsonValueKind.Object) throw new JsonException($"record '{record.Name}' is not an object");

        string? name = record.Value.TryGetProperty("name", out var nameValue) ? nameValue.GetString() : null;
        var strings = new Dictionary<string, string>(StringComparer.Ordinal);
        if (record.Value.TryGetProperty("strings", out var fields))
        {
            foreach (var field in fields.EnumerateObject())
                strings[field.Name] = field.Value.GetString() ?? "";
        }
        return new Entry(record.Name, name, strings);
    }
}
