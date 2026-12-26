using System.Text.Json.Nodes;
using Meitou.Modding;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The mods' server-wide settings (<see cref="ModSetting.ServerWide"/>, docs/replication.md "World settings") in the world settings' JSON: one
/// object under <see cref="Key"/>, by mod id and then the setting's key, each value its invariant text as <c>meitou.user.json</c> keeps it.
/// </summary>
static class ServerModSettings
{
    /// <summary>
    /// The world settings' key the mods' server-wide settings are sent under.
    /// </summary>
    internal const string Key = "serverModSettings";

    /// <summary>
    /// The server-wide settings of <paramref name="groups"/> with their values now, by mod id and key; null when none is server-wide.
    /// </summary>
    internal static JsonObject? Values(IEnumerable<ModSettingsGroup> groups)
    {
        JsonObject? values = null;
        foreach (var setting in groups.SelectMany(group => group.Settings).Where(setting => setting.ServerWide))
            Put(values ??= [], setting, setting.Text);

        return values;
    }

    /// <summary>
    /// Puts <paramref name="text"/> as <paramref name="setting"/>'s value into <paramref name="values"/> (by mod id and key).
    /// </summary>
    internal static void Put(JsonObject values, ModSetting setting, string text)
    {
        string mod = setting.Group.ModId;
        if (values[mod] is not JsonObject settings) values[mod] = settings = [];
        settings[setting.Key] = text;
    }

    /// <summary>
    /// The server-wide settings <paramref name="values"/> names among <paramref name="groups"/>, each with its value; a mod or a setting this game
    /// does not have (a server-only plugin's), one that is not server-wide or a value that is no text is left out.
    /// </summary>
    internal static List<(ModSetting Setting, string Text)> Named(IEnumerable<ModSettingsGroup> groups, JsonObject values)
    {
        var named = new List<(ModSetting, string)>();
        foreach (var group in groups)
        {
            if (values[group.ModId] is not JsonObject settings) continue;

            foreach (var setting in group.Settings)
                if (setting.ServerWide && Text(settings[setting.Key]) is { } text) named.Add((setting, text));
        }

        return named;
    }

    /// <summary>
    /// The changes <paramref name="values"/> holds, each a server-wide setting of <paramref name="groups"/> with a value it can take; null when one
    /// is not (then none is taken).
    /// </summary>
    internal static List<(ModSetting Setting, string Text)>? Checked(IEnumerable<ModSettingsGroup> groups, JsonObject values)
    {
        var named = Named(groups, values);
        int asked = values.Sum(mod => mod.Value is JsonObject { Count: > 0 } settings ? settings.Count : 1);
        return named.Count == asked && named.All(change => change.Setting.Accepts(change.Text)) ? named : null;
    }

    /// <summary>
    /// Sets each checked change (<see cref="Checked"/>), raising the mod's <see cref="ModSettingsGroup.Changed"/> (<see cref="ModSetting.Take"/>).
    /// </summary>
    internal static void Take(IEnumerable<(ModSetting Setting, string Text)> changes)
    {
        foreach (var (setting, text) in changes) setting.Take(text);
    }

    /// <summary>
    /// A JSON value's text; null when it is no string.
    /// </summary>
    static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;
}
