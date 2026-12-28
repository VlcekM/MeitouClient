using System.Text.Json;
using Meitou.Data.Gameplay.Dialogue;

namespace Meitou.Data.Fcs;

/// <summary>
/// Meitou's text form of a language's record translation (<c>locale/&lt;code&gt;/&lt;code&gt;.translation.json</c>, docs/formats/localisation.md
/// "Data translation"): what a <c>.translation</c> file's changes would say, keyed by record id, with no English in it. A JSON object maps each
/// record's string id to an object with an optional <c>name</c> (the translated name) and an optional <c>strings</c> object (string field to
/// translated text), e.g. <c>{"579-gamedata.base": {"name": "…", "strings": {"description": "…"}}}</c>. The member <c>word swaps</c> (no record
/// has that id) defines the language's own gendered word swaps (<see cref="GenderSwap"/>), e.g.
/// <c>{"word swaps": {"в_ла": {"who": "me", "male": "в", "female": "ла"}}}</c>.
/// </summary>
public static class RecordTextFile
{
    /// <summary>
    /// One record's translated texts: its new name, if any, and the string fields it sets.
    /// </summary>
    public sealed record Entry(string StringId, string? Name, IReadOnlyDictionary<string, string> Strings);

    /// <summary>
    /// A word swap of the language's own: the token <c>/Name/</c> says <see cref="Female"/> when <see cref="Who"/> (the speaker,
    /// <see cref="Talker.Me"/>, or its target, <see cref="Talker.Target"/>) is female, else <see cref="Male"/>.
    /// </summary>
    public sealed record GenderSwap(string Name, Talker Who, string Male, string Female);

    /// <summary>
    /// What the file says: the records' texts and the word swaps it defines.
    /// </summary>
    public sealed record Contents(List<Entry> Records, List<GenderSwap> WordSwaps);

    /// <summary>
    /// The member that holds the word swaps.
    /// </summary>
    public const string WordSwapsKey = "word swaps";

    /// <summary>
    /// The string fields a translation sets besides a dialogue line's or word list's numbered texts (docs/formats/localisation.md "Data
    /// translation").
    /// </summary>
    static readonly HashSet<string> TextFields = new(StringComparer.Ordinal)
    {
        "Description", "description", "building category", "building group", "category", "inventory content name", "building name", "string",
        "company description", "unexplored name", "display name",
    };

    /// <summary>
    /// Whether the string field <paramref name="key"/> holds text a translation replaces: a numbered text (<c>text0</c>, <c>text1</c>, ...) or one of
    /// <see cref="TextFields"/>.
    /// </summary>
    public static bool IsTextField(string key) =>
        TextFields.Contains(key) || (key.StartsWith("text", StringComparison.Ordinal) && int.TryParse(key.AsSpan(4), out _));

    /// <summary>
    /// Reads the file at <paramref name="path"/>. Throws <see cref="JsonException"/> on text that is not such an object.
    /// </summary>
    public static Contents Read(string path)
    {
        using var stream = File.OpenRead(path);
        using var document = JsonDocument.Parse(stream);
        if (document.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException("a record translation is a JSON object");

        var contents = new Contents([], []);
        foreach (var member in document.RootElement.EnumerateObject())
        {
            if (member.Name == WordSwapsKey) contents.WordSwaps.AddRange(SwapsOf(member.Value));
            else contents.Records.Add(EntryOf(member));
        }
        return contents;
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

    /// <summary>
    /// The word swaps of the <see cref="WordSwapsKey"/> member: each name maps to its <c>who</c> (<c>me</c> or <c>target</c>), <c>male</c> and
    /// <c>female</c> texts.
    /// </summary>
    static IEnumerable<GenderSwap> SwapsOf(JsonElement swaps)
    {
        if (swaps.ValueKind != JsonValueKind.Object) throw new JsonException($"'{WordSwapsKey}' is not an object");

        foreach (var swap in swaps.EnumerateObject())
        {
            if (swap.Value.ValueKind != JsonValueKind.Object) throw new JsonException($"word swap '{swap.Name}' is not an object");

            string who = swap.Value.TryGetProperty("who", out var whoValue) ? whoValue.GetString() ?? "" : "";
            var talker = who switch
            {
                "me" => Talker.Me,
                "target" => Talker.Target,
                _ => throw new JsonException($"word swap '{swap.Name}': who is 'me' or 'target'"),
            };
            yield return new GenderSwap(swap.Name, talker, Text(swap.Value, "male"), Text(swap.Value, "female"));
        }
    }

    /// <summary>
    /// The string member <paramref name="name"/> of <paramref name="value"/>; empty when it is missing.
    /// </summary>
    static string Text(JsonElement value, string name) => value.TryGetProperty(name, out var text) ? text.GetString() ?? "" : "";
}
