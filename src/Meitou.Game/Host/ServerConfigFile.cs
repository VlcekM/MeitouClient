using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Meitou.Game.Host;

/// <summary>
/// <c>meitou.server.json</c> (docs/dedicated-server.md "Server config"): a dedicated server's launch options as a file. Each key is a server option's
/// name in camelCase (<c>--freeze-offline</c> is <c>freezeOffline</c>); the file's options go on the command line ahead of the given ones, so
/// <see cref="GameOptions.Split"/> reads and checks both and an option given on the command line wins.
/// </summary>
static class ServerConfigFile
{
    /// <summary>
    /// The file's name, looked for as <see cref="UserConfig.FileName"/> is.
    /// </summary>
    public const string FileName = "meitou.server.json";

    /// <summary>
    /// File-only secret key for the server's admin password (never a command-line flag, so it is not logged or exposed in process arguments;
    /// <see cref="ServerHubHost.AdminPasswordVariable"/> overrides it).
    /// </summary>
    public const string AdminPasswordKey = "adminPassword";

    /// <summary>
    /// The launch options the file may set, with whether each takes a value (false: a switch, set by <c>true</c>). Every server option is both a
    /// launch option and a key of the file: a new one is added here (CLAUDE.md "Server options").
    /// </summary>
    static readonly (string Option, bool TakesValue)[] Options =
    [
        ("--listen", true), ("--listen-bind", true), ("--transport", true), ("--player-mode", true), ("--max-players", true),
        ("--public", false), ("--server-name", true), ("--public-port", true),
        ("--pause-when-empty", false),
        ("--release-normal-speed", true),
        ("--send-rate", true), ("--motd", true), ("--freeze-offline", false), ("--no-offline-raids", false), ("--offline-cages-open", false),
        ("--force-camera-leash", false), ("--no-camera-leash", false), ("--free-building-moves", false),
        ("--local-hidden-slots", false), ("--shared-hidden-slots", false), ("--dye-all-gear", true),
        ("--allow-non-latin-names", false),
        ("--mutual-war", false), ("--pvp-zone", true), ("--learn-in-place", false), ("--interaction-time", true), ("--bed-heal-rate", true),
        ("--bedroll-heal-rate", true), ("--nav-prebake", true),
        ("--nav-prebake-radius", true), ("--ragdoll-proxy", true), ("--animation-proxy", true), ("--vendor-respawn", false),
        ("--daily-restock", false), ("--per-player-vendor-cats", false),
        ("--boss-attack-slots", true), ("--boss-respawn", true), ("--boss-leash", true), ("--boss-guards", true),
        ("--boss-guard-respawn", true), ("--nest-respawn", true), ("--loot-respawn", true),
        ("--unique-respawn", true), ("--bar-recruit-respawn", true), ("--reclaim-notice", true), ("--no-landlords", false), ("--no-meitou-chat-highlight", false),
        ("--blueprint-recovery", true), ("--no-takeovers", false), ("--npc-relations-change", false), ("--no-boss-assassination", false),
        ("--no-player-shops", false), ("--no-feedback-saves", false), ("--max-houses-per-town", true), ("--chat-local-radius", true),
        ("--no-voice", false), ("--voice-radius", true),
        ("--characters-per-player", true), ("--coop-faction-size", true), ("--coop-squad-size", true), ("--coop-max-squads", true),
        ("--max-coalition-factions", true), ("--boss-loot-claim-seconds", true), ("--war-open-reinforcements", false), ("--no-sparring", false),
        ("--admin-port", true), ("--admin-bind", true),
        ("--rcon-port", true), ("--rcon-bind", true),
    ];

    /// <summary>
    /// <paramref name="args"/> with the file's options ahead of them, for a dedicated server (<c>--server</c>) when the file exists; a key whose
    /// option <paramref name="args"/> give is skipped. A server the Host game window started (<c>--stop-with-host</c>) takes its options from that
    /// window alone. <paramref name="adminPassword"/> receives the file's <see cref="AdminPasswordKey"/> when set and not overridden by
    /// <see cref="ServerHubHost.AdminPasswordVariable"/>. An <see cref="ArgumentException"/> for a file that is not valid JSON or holds an unknown key
    /// or a wrong value.
    /// </summary>
    public static string[] Prepend(string[] args, out string? adminPassword)
    {
        adminPassword = null;
        if (!IsDedicated(args)) return args;
        if (UserConfig.FindFile(FileName) is not { } file) return args;

        return [.. Read(file, args, out adminPassword), .. args];
    }

    /// <summary>
    /// Whether <paramref name="args"/> start a dedicated server: <c>--server</c>, not a server the Host game window started (<c>--stop-with-host</c>).
    /// </summary>
    public static bool IsDedicated(string[] args) => args.Contains("--server") && !args.Contains("--stop-with-host");

    /// <summary>
    /// The launch options <paramref name="file"/> sets, in its order, but those <paramref name="given"/> on the command line.
    /// </summary>
    static List<string> Read(string file, string[] given, out string? adminPassword)
    {
        adminPassword = null;
        var json = Parse(file);
        var args = new List<string>();
        int overridden = 0;
        foreach (var (key, value) in json)
        {
            if (key == AdminPasswordKey)
            {
                string secret = Secret(file, key, value);
                if (Environment.GetEnvironmentVariable(ServerHubHost.AdminPasswordVariable) is { Length: > 0 }) overridden++;
                else if (secret.Length > 0) adminPassword = secret;

                continue;
            }

            string[] option = Arguments(file, key, value);
            if (given.Contains(OptionOf(key))) overridden++;
            else args.AddRange(option);
        }

        Console.WriteLine($"config    {file}: {json.Count} server options, {overridden} overridden");
        return args;
    }

    /// <summary>
    /// <paramref name="file"/>'s JSON object; comments and trailing commas are allowed.
    /// </summary>
    static JsonObject Parse(string file)
    {
        JsonNode? json;
        try
        {
            var options = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
            json = JsonNode.Parse(File.ReadAllText(file), documentOptions: options);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            throw new ArgumentException($"{file} is not valid: {e.Message}");
        }

        return json as JsonObject ?? throw new ArgumentException($"{file} is not a JSON object");
    }

    /// <summary>
    /// The launch option of <paramref name="key"/> with <paramref name="value"/>: the option and its value, the switch for <c>true</c>, nothing for
    /// <c>false</c>.
    /// </summary>
    static string[] Arguments(string file, string key, JsonNode? value)
    {
        string option = OptionOf(key);
        var entry = Array.Find(Options, o => o.Option == option);
        if (entry.Option is null) throw new ArgumentException($"{file}: unknown key {key}");

        if (entry.TakesValue) return [option, Text(file, key, value)];
        if (value is JsonValue v && v.TryGetValue(out bool on)) return on ? [option] : [];

        throw new ArgumentException($"{file}: {key} must be true or false");
    }

    /// <summary>
    /// <paramref name="value"/> as the command line gives it: a string as it is, a number as JSON writes it.
    /// </summary>
    static string Text(string file, string key, JsonNode? value)
    {
        if (value is not JsonValue v) throw new ArgumentException($"{file}: {key} must be a string or a number");
        if (v.TryGetValue(out string? text)) return text;
        if (v.GetValueKind() == JsonValueKind.Number) return v.ToJsonString();

        throw new ArgumentException($"{file}: {key} must be a string or a number");
    }

    /// <summary>
    /// <paramref name="value"/> as a secret string from <paramref name="file"/> (never a number or boolean).
    /// </summary>
    static string Secret(string file, string key, JsonNode? value)
    {
        if (value is JsonValue v && v.TryGetValue(out string? text)) return text;

        throw new ArgumentException($"{file}: {key} must be a string");
    }

    /// <summary>
    /// The launch option of a camelCase <paramref name="key"/>: <c>freezeOffline</c> is <c>--freeze-offline</c>.
    /// </summary>
    static string OptionOf(string key)
    {
        var option = new StringBuilder("--");
        foreach (char ch in key)
        {
            if (char.IsUpper(ch)) option.Append('-').Append(char.ToLowerInvariant(ch));
            else option.Append(ch);
        }

        return option.ToString();
    }
}
