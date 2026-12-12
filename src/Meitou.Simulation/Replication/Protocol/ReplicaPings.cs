using System.Diagnostics;

namespace Meitou.Simulation.Replication.Protocol;

/// <summary>
/// What a replica knows of its link's latency (docs/replication.md "Responsiveness"): the pings it sent and the server's answers, a smoothed
/// round trip and its spread, and for each ping the server tick it was read at, which is the tick after which a snapshot can show the commands sent
/// before it. Sending is the game's thread, answers come on the receive thread.
/// </summary>
public sealed class ReplicaPings
{
    #region Pings

    /// <summary>
    /// How many pings are remembered (a ping unanswered for longer is forgotten).
    /// </summary>
    const int Window = 64;

    /// <summary>
    /// The weight of a new sample in the smoothed round trip and its spread (TCP's 1/8 and 1/4).
    /// </summary>
    const double SampleWeight = 0.125, SpreadWeight = 0.25;

    /// <summary>
    /// The pings sent, by token modulo <see cref="Window"/>.
    /// </summary>
    readonly Ping[] _sent = new Ping[Window];

    /// <summary>
    /// Guards the pings and the figures.
    /// </summary>
    readonly Lock _gate = new();

    /// <summary>
    /// The last token handed out.
    /// </summary>
    uint _token;

    /// <summary>
    /// One ping: its token, when it was sent, and the server tick of its answer (-1 until it comes).
    /// </summary>
    struct Ping
    {
        /// <summary>
        /// The token the ping carried (0: the slot is empty).
        /// </summary>
        public uint Token;

        /// <summary>
        /// The <see cref="Stopwatch.GetTimestamp"/> it was sent at.
        /// </summary>
        public long SentAt;

        /// <summary>
        /// The server's tick when it read the ping (-1: not answered).
        /// </summary>
        public long Tick;
    }

    /// <summary>
    /// A new ping's token, noted as sent now (never 0).
    /// </summary>
    public uint Sent()
    {
        lock (_gate)
        {
            _token = _token == uint.MaxValue ? 1 : _token + 1;
            _sent[_token % Window] = new Ping { Token = _token, SentAt = Stopwatch.GetTimestamp(), Tick = -1 };
            return _token;
        }
    }

    /// <summary>
    /// Notes the answer to ping <paramref name="token"/> read at the server's <paramref name="tick"/>: the sample joins the figures.
    /// </summary>
    public void Answered(uint token, long tick)
    {
        lock (_gate)
        {
            ref var ping = ref _sent[token % Window];
            if (ping.Token != token || ping.Tick >= 0) return;

            ping.Tick = tick;
            Take(Stopwatch.GetElapsedTime(ping.SentAt).TotalSeconds);
        }
    }

    /// <summary>
    /// The server tick ping <paramref name="token"/> was read at, or null while it is unanswered (or forgotten).
    /// </summary>
    public long? TickOf(uint token)
    {
        lock (_gate)
        {
            var ping = _sent[token % Window];
            return token != 0 && ping.Token == token && ping.Tick >= 0 ? ping.Tick : null;
        }
    }

    #endregion

    #region Figures

    /// <summary>
    /// The smoothed round trip, its deviation and the newest sample (seconds).
    /// </summary>
    double _rtt, _spread, _last;

    /// <summary>
    /// The answers taken.
    /// </summary>
    int _samples;

    /// <summary>
    /// The smoothed round trip in seconds (0 before the first answer).
    /// </summary>
    public double Rtt
    {
        get
        {
            lock (_gate) return _rtt;
        }
    }

    /// <summary>
    /// The smoothed deviation of the round trip in seconds.
    /// </summary>
    public double Spread
    {
        get
        {
            lock (_gate) return _spread;
        }
    }

    /// <summary>
    /// The newest sample in seconds (0 before the first answer).
    /// </summary>
    public double Last
    {
        get
        {
            lock (_gate) return _last;
        }
    }

    /// <summary>
    /// The answers taken.
    /// </summary>
    public int Samples
    {
        get
        {
            lock (_gate) return _samples;
        }
    }

    /// <summary>
    /// Folds a sample of <paramref name="seconds"/> into the figures (the first is taken whole).
    /// </summary>
    void Take(double seconds)
    {
        _last = seconds;
        if (_samples++ == 0) (_rtt, _spread) = (seconds, seconds / 2);
        else (_rtt, _spread) = (_rtt + (seconds - _rtt) * SampleWeight, _spread + (Math.Abs(seconds - _rtt) - _spread) * SpreadWeight);
    }

    #endregion
}
