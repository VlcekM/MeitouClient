using System.Globalization;
using System.Text.Json;
using Meitou.Game.Host;

namespace Meitou.Game.DevTools.Agents;

/// <summary>
/// The control channel's <c>latency</c> command (docs/replication.md "Responsiveness"): gives the interface's own commands over and over and answers with
/// the milliseconds each took to show on this client and to show in the server's own snapshot, and with the link's round trip. For a client of a server
/// under <c>--net-delay</c>; a game with a world of its own shows everything in the same frame.
/// </summary>
sealed class AgentLatency(GameHost host)
{
    #region Command

    /// <summary>
    /// The repetitions when the command gives no count.
    /// </summary>
    const int DefaultRepetitions = 10;

    /// <summary>
    /// The measurement under way, and the control id its reply goes to.
    /// </summary>
    LatencyTrial? _trial;

    /// <summary>
    /// The motion measurement under way.
    /// </summary>
    MotionProbe? _motion;

    /// <summary>
    /// The control id the reply goes to, and the kind measured.
    /// </summary>
    (string Id, string Kind) _reply;

    /// <summary>
    /// Registers the command with the control channel's command table.
    /// </summary>
    internal void Register(Action<string, string, string, Action<IReadOnlyList<string>, DevConsole>> add) =>
        add("latency", "latency select|walk|place [<n>] | latency motion [<seconds>] | latency net", "gives the interface's own command n times (default 10) and replies with the milliseconds from "
            + "each until this client shows its effect and until the server's snapshot does: select (two characters by turns), walk (a move order, shown "
            + "as the character's first step), motion (a character walks 5 s: how evenly its drawn place moves), place (a held item dropped on a free cell of the lead's main grid; open the inventory first); net replies "
            + "with the round trip the pings measured", Control);

    /// <summary>
    /// The <c>latency</c> command.
    /// </summary>
    void Control(IReadOnlyList<string> args, DevConsole con)
    {
        if (!host.AgentWorld.Loaded(con)) return;
        if (args.Count > 0 && args[0] == "net")
        {
            host.AgentChannel.PrintData(con, NetJson());
            return;
        }

        if (args.Count > 0 && args[0] == "motion")
        {
            _motion = new MotionProbe(host, args.Count > 1 && double.TryParse(args[1], CultureInfo.InvariantCulture, out double secs) ? secs : 5);
            _reply = (host.AgentChannel.CurrentControlId ?? "0", "motion");
            host.AgentChannel.ControlReplyDeferred = true;
            con.Print("pending");
            return;
        }

        int count = args.Count > 1 && int.TryParse(args[1], CultureInfo.InvariantCulture, out int n) ? Math.Clamp(n, 1, 200) : DefaultRepetitions;
        _trial = args.Count > 0 ? Make(args[0], count) : null;
        if (_trial is null)
        {
            con.Error("usage: latency select|walk|place [<n>] | latency motion [<seconds>] | latency net");
            return;
        }

        _reply = (host.AgentChannel.CurrentControlId ?? "0", args[0]);
        host.AgentChannel.ControlReplyDeferred = true;
        con.Print("pending");
    }

    /// <summary>
    /// The trial of kind <paramref name="kind"/> for <paramref name="count"/> repetitions, or null for an unknown kind.
    /// </summary>
    LatencyTrial? Make(string kind, int count) => kind switch
    {
        "select" => new SelectLatency(host, count),
        "walk" => new WalkLatency(host, count),
        "place" => new PlaceLatency(host, count),
        _ => null,
    };

    #endregion

    #region Frame

    /// <summary>
    /// Once a frame: steps the measurement and replies when it is over.
    /// </summary>
    internal void Frame()
    {
        if (_motion is { } motion && motion.Frame())
        {
            _motion = null;
            host.AgentChannel.ControlWrite(_reply.Id, motion.Failure is null, motion.Failure ?? "motion done", JsonSerializer.Serialize(motion.Report()));
            return;
        }

        if (_trial is not { } trial || !trial.Frame()) return;

        _trial = null;
        host.AgentChannel.ControlWrite(_reply.Id, trial.Failure is null, trial.Failure ?? $"{_reply.Kind} done", ReportJson(trial));
    }

    #endregion

    #region Reports

    /// <summary>
    /// The link as the pings measured it: the smoothed round trip and its deviation (milliseconds), the newest sample and the answers taken.
    /// </summary>
    string NetJson()
    {
        double? rtt = host.Session.RoundTripSeconds;
        var (jitter, delay) = (host.Session as Host.Replica.ReplicaSession)?.Buffering ?? (0, 0);
        return JsonSerializer.Serialize(new
        {
            replica = rtt is not null,
            rttMs = Math.Round((rtt ?? 0) * 1000, 1),
            jitterMs = Math.Round(jitter * 1000, 1),
            bufferMs = Math.Round(delay * 1000, 1),
        });
    }

    /// <summary>
    /// The trial's figures as JSON: the median, mean and largest of the milliseconds until shown and until confirmed, the round trip, and every sample.
    /// </summary>
    string ReportJson(LatencyTrial trial)
    {
        double[] shown = [.. trial.Samples.Select(s => s.Shown).Where(double.IsFinite)];
        double[] confirmed = [.. trial.Samples.Select(s => s.Confirmed).Where(double.IsFinite)];
        return JsonSerializer.Serialize(new
        {
            kind = _reply.Kind,
            n = trial.Samples.Count,
            rttMs = Math.Round((host.Session.RoundTripSeconds ?? 0) * 1000, 1),
            shownMs = Summary(shown),
            confirmedMs = Summary(confirmed),
            samples = trial.Samples.Select(s => new[] { Rounded(s.Shown), Rounded(s.Confirmed) }),
        });
    }

    /// <summary>
    /// <paramref name="ms"/> to a tenth, null for a time that was not seen.
    /// </summary>
    static double? Rounded(double ms) => double.IsFinite(ms) ? Math.Round(ms, 1) : null;

    /// <summary>
    /// The median, mean, smallest and largest of <paramref name="values"/> (milliseconds).
    /// </summary>
    static object Summary(double[] values)
    {
        if (values.Length == 0) return new { n = 0 };

        var sorted = values.Order().ToArray();
        return new
        {
            n = values.Length,
            median = Math.Round(sorted[sorted.Length / 2], 1),
            mean = Math.Round(values.Average(), 1),
            min = Math.Round(sorted[0], 1),
            max = Math.Round(sorted[^1], 1),
        };
    }

    #endregion
}
