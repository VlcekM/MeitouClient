using System.Text.Json;

namespace Meitou.Simulation.Replication.Bots;

/// <summary>
/// Cumulative client observations, grouped only by synthetic role. A successful send does not imply the server accepted the command.
/// </summary>
internal sealed class BotActivity
{
    /// <summary>
    /// Aggregation shares each bot's lock with the worker that makes decisions.
    /// </summary>
    internal readonly Lock Gate = new();

    /// <summary>
    /// Number of bots assigned to the role.
    /// </summary>
    public int Bots { get; private set; }

    /// <summary>
    /// Bots that observed their characters and either sent input or reached AFK.
    /// </summary>
    public int Ready => Resumed + Created;

    /// <summary>
    /// Ready without a creation request, as when returning to an existing clan.
    /// </summary>
    public int Resumed { get; private set; }

    /// <summary>
    /// Ready after confirming a new starter.
    /// </summary>
    public int Created { get; private set; }

    /// <summary>
    /// Decisions that sent an action to the server.
    /// </summary>
    public int Actions { get; private set; }

    /// <summary>
    /// Actions used when the replica had no applicable role-specific target.
    /// </summary>
    public int Fallbacks { get; private set; }

    /// <summary>
    /// Travel orders issued by the movement driver.
    /// </summary>
    public int Moves { get; private set; }

    /// <summary>
    /// Camera updates sent while following the active character.
    /// </summary>
    public int Interests { get; internal set; }

    /// <summary>
    /// Decisions that failed to enqueue an action.
    /// </summary>
    public int Failed { get; internal set; }

    /// <summary>
    /// Decisions that left an ongoing activity undisturbed.
    /// </summary>
    public int Waits { get; internal set; }

    /// <summary>
    /// Travel orders followed by a visible displacement of the same character before the next travel order.
    /// </summary>
    public int ObservedMoved { get; internal set; }

    /// <summary>
    /// Successful decisions by the type of action sent.
    /// </summary>
    public Dictionary<string, int> Sent { get; } = [];

    /// <summary>
    /// Mark a bot ready exactly once, regardless of how many turns it takes.
    /// </summary>
    internal void Started(bool created)
    {
        if (Ready != 0) return;

        if (created) Created++;
        else Resumed++;
    }

    /// <summary>
    /// Count a decision once even when it also selected the characters to order.
    /// </summary>
    internal void Record(string action, bool fallback)
    {
        Actions++;
        if (fallback) Fallbacks++;
        if (action == "move") Moves++;

        Sent[action] = Sent.GetValueOrDefault(action) + 1;
    }

    /// <summary>
    /// Sum per-player counters without exposing identities or positions.
    /// </summary>
    internal static string Summary(List<BotClient> bots)
    {
        var roles = new Dictionary<string, BotActivity>();
        foreach (var bot in bots)
        {
            if (bot.Behaviour is not { } driver) continue;
            if (!roles.TryGetValue(driver.Role, out var sum)) roles[driver.Role] = sum = new BotActivity();

            lock (driver.Activity.Gate) sum.Add(driver.Activity);
        }

        return JsonSerializer.Serialize(roles, JsonSerializerOptions.Web);
    }

    /// <summary>
    /// Fold a single bot into the reporting thread's private aggregate.
    /// </summary>
    void Add(BotActivity one)
    {
        Bots++;
        Resumed += one.Resumed;
        Created += one.Created;
        Actions += one.Actions;
        Fallbacks += one.Fallbacks;
        Moves += one.Moves;
        Interests += one.Interests;
        Failed += one.Failed;
        Waits += one.Waits;
        ObservedMoved += one.ObservedMoved;

        foreach (var (action, count) in one.Sent) Sent[action] = Sent.GetValueOrDefault(action) + count;
    }
}
