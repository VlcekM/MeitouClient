using System.Text.Json;

namespace Meitou.Simulation.Replication.Bots;

/// <summary>
/// A benchmark driver's plan in bot connection order. The runner allocates and shuffles the roles before connecting any players.
/// </summary>
internal sealed class BotProfile
{
    /// <summary>
    /// Stagger normal bots by 20 ms so a hundred clients do not arrive in one tick.
    /// </summary>
    internal const int DefaultGapMs = 20;

    /// <summary>
    /// Seed for each bot's own random choices.
    /// </summary>
    public required int Seed { get; init; }

    /// <summary>
    /// Role names, one per requested connection.
    /// </summary>
    public required string[] Roles { get; init; }

    /// <summary>
    /// Rate multiplier relative to the global order interval, by role.
    /// </summary>
    public Dictionary<string, double> Pace { get; init; } = [];

    /// <summary>
    /// Optional weights of trips under 250, 250 to 1,000 and over 1,000 units. Without them each role has its own travel patterns.
    /// </summary>
    public double[]? WalkMix { get; init; }

    /// <summary>
    /// Delay between connection attempts, in milliseconds.
    /// </summary>
    public int ConnectGapMs { get; init; } = DefaultGapMs;

    /// <summary>
    /// Optional file of temporary keys for the isolated save copy.
    /// </summary>
    public string? Keys { get; init; }

    /// <summary>
    /// Parse and validate the entire plan before opening any connections.
    /// </summary>
    internal static BotProfile? Load(string? path, int count)
    {
        if (string.IsNullOrEmpty(path)) return null;

        var plan = JsonSerializer.Deserialize<BotProfile>(File.ReadAllText(path), JsonSerializerOptions.Web);
        if (plan?.Roles is null || plan.Roles.Length != count || !plan.Roles.All(KnownRole))
            throw new ArgumentException("Expected one known role per bot.");

        if (plan.Pace is null || plan.Pace.Any(p => !KnownRole(p.Key) || !double.IsFinite(p.Value) || p.Value <= 0))
            throw new ArgumentException("Expected positive pacing factors for known roles.");

        if (plan.ConnectGapMs is < 0 or > 60000) throw new ArgumentException("Invalid bot connection gap.");
        if (plan.WalkMix is { } weights && (weights.Length != 3 || weights.Any(w => w < 0) || !double.IsFinite(weights.Sum()) || weights.Sum() <= 0))
            throw new ArgumentException("Expected three nonnegative movement weights with a positive finite sum.");

        return plan;
    }

    /// <summary>
    /// The roles implemented by <see cref="BotBehaviour"/>.
    /// </summary>
    static bool KnownRole(string role) => role is "manager" or "explorer" or "warrior" or "trader" or "squad" or "casual" or "afk";
}
