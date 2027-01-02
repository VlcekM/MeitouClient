using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Meitou.Game.Multiplayer;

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
    /// File-only secret keys in <c>meitou.server.json</c> (never command-line flags, so they are not logged or exposed in process arguments;
    /// each is overridden by its matching environment variable when set and non-empty).
    /// </summary>
    public const string AdminPasswordKey = "adminPassword", RconPasswordKey = "rconPassword", HostTokenKey = "hostToken",
        ServerPasswordKey = "serverPassword", ChatTranslationKeyKey = "chatTranslationKey";

    /// <summary>
    /// Repeatable option holding per-world difficulty settings (<see cref="Title.NewGameSettings"/>) as a JSON object of <c>key: value</c> pairs.
    /// </summary>
    const string WorldSettingOption = "--world-setting";

    /// <summary>
    /// The launch options the file may set, with whether each takes a value (false: a switch, set by <c>true</c>). Every server option is both a
    /// launch option and a key of the file: a new one is added here (CLAUDE.md "Server options").
    /// </summary>
    static readonly (string Option, bool TakesValue)[] Options =
    [
        (WorldSettingOption, true), ("--listen", true), ("--listen-bind", true), ("--transport", true), ("--player-mode", true), ("--max-players", true),
        ("--join-rate", true), ("--max-queue", true),
        ("--ticket-webhook", true), ("--moderation-webhook", true),
        ("--public", false), ("--server-name", true), ("--public-port", true), ("--public-host", true),
        ("--pause-when-empty", false), ("--admin-pause-key", true),
        ("--release-normal-speed", true), ("--release-normal-seconds", true), ("--slowshift", true), ("--adaptive-send-rate", true),
        ("--send-rate", true), ("--motd", true), ("--discord-url", true), ("--kofi-url", true), ("--freeze-offline", false), ("--no-offline-raids", true),
        ("--adaptive-patrol-spawns", true), ("--local-patrols", true),
        ("--raid-budget", true), ("--no-offline-break-ins", true), ("--local-raid-spawns", true),
        ("--clan-progression", true), ("--hub-restoration", true), ("--admin-hub-tier", true), ("--chat-titles", true), ("--hub-costs", true),
        ("--raid-scaling", true), ("--no-offline-war", false), ("--offline-cages-open", false),
        ("--force-camera-leash", false), ("--no-camera-leash", false), ("--free-building-moves", false),
        ("--local-hidden-slots", false), ("--shared-hidden-slots", false), ("--dye-all-gear", true),
        ("--allow-non-latin-names", false),
        ("--mutual-war", false), ("--pvp-zone", true), ("--learn-in-place", false), ("--interaction-time", true), ("--nav-prebake", true),
        ("--nav-prebake-radius", true), ("--nav-zone-budget", true), ("--nav-background-rebuild", true),
        ("--ragdoll-proxy", true), ("--animation-proxy", true), ("--sim-threads", true),
        ("--pin-cores", true), ("--huge-pages", true), ("--vendor-respawn", true),
        ("--daily-restock", false), ("--per-player-vendor-cats", false), ("--vendor-stock-mult", true),
        ("--daily-npc-wages", false), ("--npc-shopping-allowance", true), ("--npc-consume-purchases", false),
        ("--npc-price-ceiling", true), ("--market-order-expiry", true), ("--hide-unfunded-buy-orders", false),
        ("--suspend-abandoned-shops", false),
        ("--town-property-upkeep", true), ("--outpost-upkeep", true), ("--offline-upkeep", false), ("--town-house-buyback", true),
        ("--no-offline-rent", false), ("--rent-grace-hours", true), ("--real-day-billing", false),
        ("--boss-attack-slots", true), ("--boss-respawn", true), ("--boss-leash", true), ("--vendor-leash", true), ("--boss-guards", true),
        ("--boss-guard-respawn", true), ("--nest-respawn", true), ("--relocate-nests", false), ("--loot-respawn", true), ("--guard-lab-loot", false),
        ("--unique-respawn", true), ("--bar-recruit-respawn", true), ("--bar-recruit-despawn", true), ("--npc-redress", true), ("--boss-regear", true),
        ("--town-guard-respawn", true),
        ("--police-respawn", true),
        ("--civilian-respawn", true),
        ("--npc-prosthetics", true),
        ("--npc-return-home", true),
        ("--prisoner-decay", true),
        ("--free-orphaned-slaves", true),
        ("--npc-gate-repair", true),
        ("--npc-door-repair", true),
        ("--npc-building-repair", true),
        ("--npc-turret-repair", true),
        ("--abandoned-house-reclaim", true),
        ("--abandoned-building-dismantle", true),
        ("--remove-empty-outposts", true),
        ("--spawn-towns", true), ("--start-stats", true),
        ("--reclaim-notice", true), ("--no-landlords", false), ("--no-road-building", false), ("--no-meitou-chat-highlight", false),
        ("--blueprint-recovery", true), ("--no-takeovers", false), ("--npc-relations-change", false), ("--npc-ally-town-fights", false), ("--no-boss-assassination", false),
        ("--no-player-shops", false), ("--hide-speed-voters", false), ("--no-feedback-saves", false), ("--player-quicksaves", false), ("--max-houses-per-town", true),
        ("--player-chat-channels", false), ("--global-chat-opt-out", false),
        ("--chat-local-radius", true),
        ("--chat-translation", true), ("--chat-translation-url", true), ("--chat-translation-region", true),
        ("--chat-translation-daily-chars", true), ("--chat-translation-channels", true),
        ("--no-voice", false), ("--voice-radius", true),
        ("--characters-per-player", true), ("--coop-faction-size", true), ("--coop-squad-size", true), ("--coop-max-squads", true),
        ("--max-coalition-factions", true), ("--boss-loot-claim-seconds", true), ("--logout-near-enemies", true), ("--max-ko-minutes", true), ("--war-open-reinforcements", false), ("--no-sparring", false), ("--sparring-xp", true),
        ("--combat-data", false),
        ("--admin-port", true), ("--admin-bind", true),
        ("--rcon-port", true), ("--rcon-bind", true),
        ("--plugins-dir", true), ("--share-mods", true),
    ];

    /// <summary>
    /// File-only secrets loaded from <c>meitou.server.json</c> (each null when unset or overridden by its environment variable).
    /// </summary>
    public readonly record struct ServerSecrets(string? AdminPassword, string? RconPassword, string? HostToken, string? ChatTranslationKey = null)
    {
        /// <summary>
        /// Server join password from <c>meitou.server.json</c> (<c>serverPassword</c>); null when unset or overridden by
        /// <see cref="ServerHubHost.ServerPasswordVariable"/>.
        /// </summary>
        public string? ServerPassword { get; init; }

        /// <summary>
        /// Copies the loaded file secrets onto <paramref name="options"/>.
        /// </summary>
        public void ApplyTo(GameOptions options)
        {
            options.AdminPassword = AdminPassword;
            options.RconPassword = RconPassword;
            options.HostToken = HostToken;
            options.ChatTranslationKey = ChatTranslationKey;
            options.ServerPassword = ServerPassword;
        }
    }

    /// <summary>
    /// <paramref name="args"/> with the file's options ahead of them, for a dedicated server (<c>--server</c>) when the file exists; a key whose
    /// option <paramref name="args"/> give is skipped. A server the Host game window started (<c>--stop-with-host</c>) takes its options from that
    /// window alone. <paramref name="secrets"/> receives any file-only secret keys (<see cref="AdminPasswordKey"/>, <see cref="RconPasswordKey"/>,
    /// <see cref="HostTokenKey"/>) not overridden by their environment variables. An <see cref="ArgumentException"/> for a file that is not valid JSON
    /// or holds an unknown key or a wrong value.
    /// </summary>
    public static string[] Prepend(string[] args, out ServerSecrets secrets)
    {
        secrets = default;
        if (!IsDedicated(args)) return args;
        if (UserConfig.FindFile(FileName) is not { } file) return args;

        return PrependFromFile(file, args, out secrets);
    }

    /// <summary>
    /// Reads <paramref name="file"/> and prepends its server options ahead of <paramref name="args"/>.
    /// </summary>
    internal static string[] PrependFromFile(string file, string[] args, out ServerSecrets secrets) =>
        [.. Read(file, args, out secrets), .. args];

    /// <summary>
    /// Resolves a server secret: <paramref name="variable"/> from the environment when set and non-empty, else <paramref name="configured"/> from
    /// <c>meitou.server.json</c>; null when neither is set.
    /// </summary>
    public static string? ResolveSecret(string variable, string? configured) =>
        Environment.GetEnvironmentVariable(variable) is { Length: > 0 } env
            ? env
            : configured is { Length: > 0 }
                ? configured
                : null;

    /// <summary>
    /// Whether <paramref name="args"/> start a dedicated server: <c>--server</c>, not a server the Host game window started (<c>--stop-with-host</c>).
    /// </summary>
    public static bool IsDedicated(string[] args) => IsServer(args) && !args.Contains("--stop-with-host");

    /// <summary>
    /// Both direct and menu-hosted servers run with the server switch.
    /// </summary>
    public static bool IsServer(string[] args) => args.Contains("--server");

    /// <summary>
    /// The launch options <paramref name="file"/> sets, in its order, but those <paramref name="given"/> on the command line.
    /// </summary>
    static List<string> Read(string file, string[] given, out ServerSecrets secrets)
    {
        string? adminPassword = null, rconPassword = null, hostToken = null, serverPassword = null, chatTranslationKey = null;
        var json = Parse(file);
        var args = new List<string>();
        int overridden = 0;
        foreach (var (key, value) in json)
        {
            if (TryReadSecret(file, key, value, ref adminPassword, ref rconPassword, ref hostToken, ref serverPassword, ref chatTranslationKey,
                ref overridden))
                continue;
            string option = OptionOf(key);
            // Retired charges in older configs must not block startup or collect money.
            if (option is "--player-shop-tax" or "--player-town-shop-tax" or "--building-upkeep") continue;


            var entry = Array.Find(Options, o => o.Option == option);
            if (entry.Option is null) throw new ArgumentException($"{file}: unknown key {key}");

            if (option == WorldSettingOption)
            {
                ReadWorldSettings(file, key, value, given, args, ref overridden);
                continue;
            }

            string[] arguments = Arguments(file, key, value, entry);
            if (given.Contains(option)) overridden++;
            else args.AddRange(arguments);
        }

        secrets = new ServerSecrets(adminPassword, rconPassword, hostToken, chatTranslationKey) { ServerPassword = serverPassword };
        Console.WriteLine($"config    {file}: {json.Count} server options, {overridden} overridden");
        return args;
    }

    /// <summary>
    /// Handles a file-only secret key (<see cref="AdminPasswordKey"/>, <see cref="RconPasswordKey"/>, <see cref="HostTokenKey"/>,
    /// <see cref="ServerPasswordKey"/>, <see cref="ChatTranslationKeyKey"/>); returns false for ordinary launch options.
    /// </summary>
    static bool TryReadSecret(string file, string key, JsonNode? value, ref string? adminPassword, ref string? rconPassword, ref string? hostToken,
        ref string? serverPassword, ref string? chatTranslationKey, ref int overridden)
    {
        string? variable = key switch
        {
            AdminPasswordKey => ServerHubHost.AdminPasswordVariable,
            RconPasswordKey => RconServer.PasswordVariable,
            HostTokenKey => ServerHubHost.HostTokenVariable,
            ServerPasswordKey => ServerHubHost.ServerPasswordVariable,
            ChatTranslationKeyKey => ServerHubHost.ChatTranslationKeyVariable,
            _ => null,
        };
        if (variable is null) return false;

        string secret = Secret(file, key, value);
        if (Environment.GetEnvironmentVariable(variable) is { Length: > 0 })
        {
            overridden++;
            return true;
        }

        if (secret.Length == 0) return true;

        if (key == AdminPasswordKey) adminPassword = secret;
        else if (key == RconPasswordKey) rconPassword = secret;
        else if (key == HostTokenKey) hostToken = secret;
        else if (key == ServerPasswordKey) serverPassword = secret;
        else chatTranslationKey = secret;
        return true;
    }

    /// <summary>
    /// Reads <paramref name="key"/> (a JSON object of <c>key: number|bool</c> pairs) into repeatable <c>--world-setting</c> arguments when
    /// <paramref name="given"/> starts a new game (<c>--new-game</c>), skipping keys already given on the command line. Always validates the JSON
    /// shape and value types so typos fail early even on <c>--load</c> or <c>--continue</c> restarts.
    /// </summary>
    static void ReadWorldSettings(string file, string key, JsonNode? value, string[] given, List<string> args, ref int overridden)
    {
        if (value is not JsonObject obj) throw new ArgumentException($"{file}: {key} must be a JSON object");

        var cliKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i + 1 < given.Length; i++)
        {
            if (given[i] != WorldSettingOption) continue;

            int eq = given[i + 1].IndexOf('=');
            if (eq > 0) cliKeys.Add(given[i + 1][..eq].Trim());
        }

        bool isNewGame = given.Contains("--new-game");
        bool anyEmitted = false;
        foreach (var (k, v) in obj)
        {
            if (v is not JsonValue jv) throw new ArgumentException($"{file}: {key}.{k} must be a number or boolean");

            string text = jv.GetValueKind() switch
            {
                JsonValueKind.Number => jv.ToJsonString(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => throw new ArgumentException($"{file}: {key}.{k} must be a number or boolean"),
            };
            if (!isNewGame || cliKeys.Contains(k)) continue;

            args.AddRange([WorldSettingOption, $"{k}={text}"]);
            anyEmitted = true;
        }

        if (obj.Count > 0 && isNewGame && !anyEmitted) overridden++;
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
    static string[] Arguments(string file, string key, JsonNode? value, (string Option, bool TakesValue) entry)
    {
        string option = entry.Option;

        if (option == "--hub-costs" && value is JsonObject costs) return [option, costs.ToJsonString()];

        bool onOff = option is "--clan-progression" or "--hub-restoration" or "--admin-hub-tier" or "--chat-titles"
            or "--free-orphaned-slaves" or "--slowshift" or "--adaptive-send-rate" or "--admin-pause-key"
            or "--npc-door-repair" or "--remove-empty-outposts" or "--local-raid-spawns"
            or "--adaptive-patrol-spawns" or "--local-patrols" or "--no-offline-raids" or "--no-offline-break-ins"
            or "--nav-background-rebuild";
        if (onOff && value is JsonValue toggle && toggle.TryGetValue(out bool enabled))
            return [option, enabled ? "on" : "off"];

        if (option == "--vendor-respawn" && value is JsonValue vendorToggle && vendorToggle.TryGetValue(out bool vendorEnabled))
            return [option, vendorEnabled
                ? Simulation.Population.ShopVendorRespawn.GoneHours.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : "0"];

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
        if (key == "worldSettings") return WorldSettingOption;

        var option = new StringBuilder("--");
        foreach (char ch in key)
        {
            if (char.IsUpper(ch)) option.Append('-').Append(char.ToLowerInvariant(ch));
            else option.Append(ch);
        }

        return option.ToString();
    }
}
