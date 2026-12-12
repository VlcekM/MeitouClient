using System.Diagnostics;
using Meitou.Simulation;

namespace Meitou.Game.DevTools.Agents;

/// <summary>
/// One kind of the control channel's <c>latency</c> measurement (docs/replication.md "Responsiveness"): a command the interface gives, repeated, and for
/// each repetition the milliseconds from the command until the picture shows its effect (<see cref="Sample.Shown"/>) and until the server's own
/// snapshot does (<see cref="Sample.Confirmed"/>). Stepped once per frame, so the figures are as fine as the frames are.
/// </summary>
abstract class LatencyTrial(GameHost host, int wanted)
{
    #region Run

    /// <summary>
    /// How long a repetition waits for the server's snapshot before it is given up (milliseconds).
    /// </summary>
    const double GiveUpMs = 6000;

    /// <summary>
    /// How long the game rests between repetitions (milliseconds).
    /// </summary>
    const double RestMs = 400;

    /// <summary>
    /// How long getting ready may take before the trial is given up (seconds).
    /// </summary>
    const double PrepareSeconds = 25;

    /// <summary>
    /// The milliseconds until the effect was shown and until the server's snapshot showed it (NaN: not seen).
    /// </summary>
    public readonly record struct Sample(double Shown, double Confirmed);

    /// <summary>
    /// The game.
    /// </summary>
    protected GameHost Host { get; } = host;

    /// <summary>
    /// The repetitions measured so far.
    /// </summary>
    public List<Sample> Samples { get; } = [];

    /// <summary>
    /// Why the trial stopped early, or null.
    /// </summary>
    public string? Failure { get; protected set; }

    /// <summary>
    /// Where a repetition is: getting ready, waiting for the effect, resting.
    /// </summary>
    enum Phase
    {
        /// <summary>
        /// Getting ready for the next command.
        /// </summary>
        Prepare,

        /// <summary>
        /// The command was given; waiting for the effect to show.
        /// </summary>
        Waiting,

        /// <summary>
        /// Resting before the next repetition.
        /// </summary>
        Rest,
    }

    /// <summary>
    /// Where the repetition is.
    /// </summary>
    Phase _phase;

    /// <summary>
    /// The <see cref="Stopwatch.GetTimestamp"/> of the command, and the times the effect showed and the server showed it (0: not yet).
    /// </summary>
    long _commandAt, _shownAt, _confirmedAt;

    /// <summary>
    /// When the rest ends.
    /// </summary>
    long _restUntil;

    /// <summary>
    /// The stopwatch time the game began getting ready for the repetition.
    /// </summary>
    long _preparingSince;

    /// <summary>
    /// Steps the measurement once a frame; true when it is over (all repetitions made, or <see cref="Failure"/>).
    /// </summary>
    public bool Frame()
    {
        if (Failure is not null || Samples.Count >= wanted) return true;

        switch (_phase)
        {
            case Phase.Prepare:
                Prepared();
                break;
            case Phase.Waiting:
                Watch();
                break;
            default:
                if (Stopwatch.GetTimestamp() >= _restUntil && Settled()) (_phase, _preparingSince) = (Phase.Prepare, Stopwatch.GetTimestamp());
                break;
        }

        return Failure is not null || Samples.Count >= wanted;
    }

    /// <summary>
    /// Gets ready, and gives the command once the game is; the trial fails when that takes too long.
    /// </summary>
    void Prepared()
    {
        if (_preparingSince == 0) _preparingSince = Stopwatch.GetTimestamp();
        if (Prepare()) Begin();
        else if (Failure is null && Stopwatch.GetElapsedTime(_preparingSince).TotalSeconds > PrepareSeconds) Failure = "the game did not get ready for the next repetition";
    }

    /// <summary>
    /// Gives the command of repetition <see cref="Samples"/>.Count and starts the clock at <see cref="StartClock"/>.
    /// </summary>
    void Begin()
    {
        (_shownAt, _confirmedAt) = (0, 0);
        _phase = Phase.Waiting;
        Give(Samples.Count);
    }

    /// <summary>
    /// Takes the time of the effect and of the server's showing it; ends the repetition when both have shown, or when it is given up.
    /// </summary>
    void Watch()
    {
        long now = Stopwatch.GetTimestamp();
        if (_shownAt == 0 && Shown()) _shownAt = now;
        if (_confirmedAt == 0 && Confirmed()) _confirmedAt = now;

        bool late = Stopwatch.GetElapsedTime(_commandAt, now).TotalMilliseconds > GiveUpMs;
        if ((_confirmedAt == 0 || _shownAt == 0) && !late) return;

        Samples.Add(new Sample(Millis(_shownAt), Millis(_confirmedAt)));
        _phase = Phase.Rest;
        _restUntil = now + (long)(RestMs * Stopwatch.Frequency / 1000);
    }

    /// <summary>
    /// The milliseconds from the command to <paramref name="at"/> (NaN for 0).
    /// </summary>
    double Millis(long at) => at == 0 ? double.NaN : Stopwatch.GetElapsedTime(_commandAt, at).TotalMilliseconds;

    /// <summary>
    /// Starts the clock: the command is given at <paramref name="at"/> (<see cref="Stopwatch.GetTimestamp"/>).
    /// </summary>
    protected void StartClock(long at) => _commandAt = at;

    #endregion

    #region Kinds

    /// <summary>
    /// Gets ready for the next repetition (opens a window, picks the characters); true when the game is ready for <see cref="Give"/>.
    /// </summary>
    protected abstract bool Prepare();

    /// <summary>
    /// Gives the command of repetition <paramref name="index"/> through the interface and calls <see cref="StartClock"/>.
    /// </summary>
    protected abstract void Give(int index);

    /// <summary>
    /// Whether the picture shows the command's effect.
    /// </summary>
    protected abstract bool Shown();

    /// <summary>
    /// Whether the server's own snapshot shows the command's effect.
    /// </summary>
    protected abstract bool Confirmed();

    /// <summary>
    /// Whether the game is quiet again after a repetition (a character that walked has stopped).
    /// </summary>
    protected virtual bool Settled() => true;

    #endregion
}
