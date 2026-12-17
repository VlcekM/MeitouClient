using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Meitou.Ctl;

/// <summary>
/// <c>meitou-ctl</c>: a client of the game's control socket (<c>--control-socket</c>, docs/agent-playtest.md "The client"). It sends console
/// commands as <c>&lt;id&gt; &lt;command&gt;</c> lines and prints the JSON lines that come back: one command from its arguments, a list of
/// them from standard input over one connection, or the events alone.
/// </summary>
static class Program
{
    /// <summary>
    /// The exit codes Main gives itself: all well, no game, wrong arguments. <see cref="Session"/> has the exchange's.
    /// </summary>
    const int Ok = 0, NoGame = 2, Usage = 64;

    /// <summary>
    /// What <c>--help</c> prints.
    /// </summary>
    const string Help = """
        meitou-ctl [options] <console command...>   sends one command, prints its reply
        meitou-ctl [options] -                      sends each line of standard input as a command over one connection,
                                                    prints the replies as they come (ids 1, 2, ...), ends after the last
        meitou-ctl [options] --events               prints the events until the game goes away

          -s, --socket <path|port>   the game's --control-socket (default: $MEITOU_CONTROL_SOCKET)
          -c, --connect <seconds>    keep trying to connect this long, for a game still starting (default 0)
              --steady               send nothing until the game says it is steady (its world loaded and running for
                                     some seconds), waiting what is left of --connect for that
          -t, --timeout <seconds>    the longest wait for a reply (default 60)
              --stall <seconds>      a steady game (its world loaded for some seconds) hangs when it sends nothing
                                     this long; it says "alive" every second (default 30, 0 never). A game that
                                     starts or loads gets twice as long
              --events               with a command or -: print the events too

        exit: 0 every reply ok, 1 an error reply, 2 no game or it went away, 3 no reply in time, 4 the game hangs,
              64 wrong arguments
        """;

    /// <summary>
    /// The arguments as options and the command's words.
    /// </summary>
    sealed class Options
    {
        /// <summary>
        /// The socket's path or port; null when neither the option nor the environment gives one.
        /// </summary>
        public string? Socket = Environment.GetEnvironmentVariable("MEITOU_CONTROL_SOCKET");

        /// <summary>
        /// The seconds to keep trying to connect, the longest wait for a reply, and the silence that means a game that hangs (0: none does).
        /// </summary>
        public double Connect, Timeout = 60, Stall = 30;

        /// <summary>
        /// Events are printed; commands come from standard input; nothing is sent before the game is steady.
        /// </summary>
        public bool Events, FromInput, Steady;

        /// <summary>
        /// The command's words.
        /// </summary>
        public readonly List<string> Command = [];
    }

    /// <summary>
    /// Runs the client; the exit code.
    /// </summary>
    static int Main(string[] args)
    {
        if (args.Contains("--help") || args.Contains("-h"))
        {
            Console.WriteLine(Help);
            return Ok;
        }

        if (Parse(args) is not { } options) return Usage;

        var started = Stopwatch.StartNew();
        if (Connect(options, started) is not { } socket) return NoGame;

        using (socket)
        {
            double steadyWithin = options.Steady ? Math.Max(options.Connect - started.Elapsed.TotalSeconds, 0) : -1;
            return new Session(socket, options.Events, options.Timeout, options.Stall, steadyWithin).Run(Commands(options));
        }
    }

    /// <summary>
    /// The options in <paramref name="args"/>; null, with the reason on the error stream, when they make no call.
    /// </summary>
    static Options? Parse(string[] args)
    {
        var o = new Options();
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            bool option = o.Command.Count == 0;   // after the command's first word everything is the command's
            if (option && a is "-s" or "--socket" && i + 1 < args.Length) o.Socket = args[++i];
            else if (option && a is "-c" or "--connect" && Seconds(args, ref i) is { } connect) o.Connect = connect;
            else if (option && a is "-t" or "--timeout" && Seconds(args, ref i) is { } timeout) o.Timeout = timeout;
            else if (option && a == "--stall" && Seconds(args, ref i) is { } stall) o.Stall = stall;
            else if (option && a == "--events") o.Events = true;
            else if (option && a == "--steady") o.Steady = true;
            else if (option && a == "-") o.FromInput = true;
            else if (option && a.StartsWith('-')) return Wrong($"unknown or incomplete option {a}");
            else o.Command.Add(a);
        }

        if (string.IsNullOrEmpty(o.Socket)) return Wrong("no socket: give --socket or set MEITOU_CONTROL_SOCKET");
        if (o.FromInput && o.Command.Count > 0) return Wrong("give a command or -, not both");
        if (!o.FromInput && !o.Events && o.Command.Count == 0) return Wrong("no command (--help shows the calls)");
        return o;
    }

    /// <summary>
    /// The number after the option at <paramref name="i"/>, which moves onto it; null when there is none.
    /// </summary>
    static double? Seconds(string[] args, ref int i)
    {
        if (i + 1 >= args.Length || !double.TryParse(args[i + 1], System.Globalization.CultureInfo.InvariantCulture, out double seconds)) return null;

        i++;
        return seconds;
    }

    /// <summary>
    /// Says why the arguments are wrong; null.
    /// </summary>
    static Options? Wrong(string why)
    {
        Console.Error.WriteLine($"meitou-ctl: {why}");
        return null;
    }

    /// <summary>
    /// The commands to send: the arguments' one, standard input's lines, or none (the events alone).
    /// </summary>
    static IEnumerable<string>? Commands(Options o)
    {
        if (o.FromInput) return InputLines();
        return o.Command.Count > 0 ? [string.Join(' ', o.Command)] : null;
    }

    /// <summary>
    /// Standard input's lines that are not empty, as they are typed or piped.
    /// </summary>
    static IEnumerable<string> InputLines()
    {
        while (Console.In.ReadLine() is { } line)
            if (line.Trim().Length > 0) yield return line.Trim();
    }

    /// <summary>
    /// A connection to the game's socket, tried until it is made or <see cref="Options.Connect"/> seconds of <paramref name="started"/> are
    /// over; null, with the reason on the error stream, when no game listens.
    /// </summary>
    static Socket? Connect(Options o, Stopwatch started)
    {
        bool tcp = int.TryParse(o.Socket, out int port);
        EndPoint at = tcp ? new IPEndPoint(IPAddress.Loopback, port) : new UnixDomainSocketEndPoint(Path.GetFullPath(o.Socket!));
        while (true)
        {
            var socket = tcp ? new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true }
                : new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                socket.Connect(at);
                return socket;
            }
            catch (SocketException e)
            {
                socket.Dispose();
                if (started.Elapsed.TotalSeconds >= o.Connect)
                {
                    Console.Error.WriteLine($"meitou-ctl: no game on {o.Socket}: {e.Message}");
                    return null;
                }
                Thread.Sleep(200);
            }
        }
    }
}

/// <summary>
/// One connection's exchange: the commands sent with ids from 1, the lines received printed (replies always, events when asked), until every
/// command is answered, or for good without commands. The game says <c>alive</c> every second from its frame: a connection silent for
/// <paramref name="stall"/> seconds is a game that hangs, which a waiting command alone cannot tell from a long one. A start or a load holds
/// a frame far longer than play does, so a game that last said it was not steady is given <see cref="LoadingPatience"/> times as long.
/// With <paramref name="steadyWithin"/> at 0 or more nothing is sent until the game is steady, which it has that many seconds for.
/// </summary>
sealed class Session(Socket socket, bool events, double timeout, double stall, double steadyWithin)
{
    /// <summary>
    /// The exit codes <see cref="Run"/> gives: every reply ok, an error reply, the game went away, no reply in time, the game hangs.
    /// </summary>
    const int Ok = 0, Refused = 1, NoGame = 2, TimedOut = 3, Hung = 4;

    /// <summary>
    /// How many times the stall time a game that is not steady may stay silent.
    /// </summary>
    const int LoadingPatience = 2;

    /// <summary>
    /// The commands sent and the replies received.
    /// </summary>
    int _sent, _answered;

    /// <summary>
    /// A reply said the command failed.
    /// </summary>
    bool _refused;

    /// <summary>
    /// Every command has been sent (standard input ended).
    /// </summary>
    volatile bool _allSent;

    /// <summary>
    /// When a command was last sent or answered: the reply's wait counts from here.
    /// </summary>
    long _progress = Stopwatch.GetTimestamp();

    /// <summary>
    /// When the game was last heard: any line, its <c>alive</c> among them.
    /// </summary>
    long _heard = Stopwatch.GetTimestamp();

    /// <summary>
    /// The game last said it was steady (its <c>hello</c> and <c>alive</c> lines): its world loaded and running for some seconds.
    /// </summary>
    volatile bool _steady;

    /// <summary>
    /// When the exchange began: the wait for a steady game counts from here.
    /// </summary>
    readonly long _began = Stopwatch.GetTimestamp();

    /// <summary>
    /// The bytes of the line being received.
    /// </summary>
    readonly MemoryStream _line = new();

    /// <summary>
    /// Sends <paramref name="commands"/> (null: none, the events are printed until the game goes away) and prints what comes back; the exit code.
    /// </summary>
    public int Run(IEnumerable<string>? commands)
    {
        var output = Console.Out;
        try
        {
            if (commands is not null) new Thread(() => SendAll(commands)) { IsBackground = true }.Start();
            var buffer = new byte[65536];
            while (commands is null || !_allSent || Volatile.Read(ref _answered) < Volatile.Read(ref _sent))
            {
                if (!socket.Poll(100_000, SelectMode.SelectRead))
                {
                    if (Silent()) return Hung;
                    if (NeverSteady()) return TimedOut;
                    if (Overdue()) return TimedOut;

                    continue;
                }

                _heard = Stopwatch.GetTimestamp();

                int read = socket.Receive(buffer);
                if (read == 0) return Gone();

                Take(buffer.AsSpan(0, read), output);
            }
            return _refused ? Refused : Ok;
        }
        catch (Exception e) when (e is SocketException or IOException or ObjectDisposedException)
        {
            return Gone();
        }
    }

    /// <summary>
    /// Sends each command as <c>&lt;n&gt; &lt;command&gt;</c>, n from 1. On its own thread, so replies are printed while standard input is open.
    /// </summary>
    void SendAll(IEnumerable<string> commands)
    {
        try
        {
            while (steadyWithin >= 0 && !_steady) Thread.Sleep(20);

            foreach (string command in commands)
            {
                int id = Interlocked.Increment(ref _sent);
                Interlocked.Exchange(ref _progress, Stopwatch.GetTimestamp());
                socket.Send(Encoding.UTF8.GetBytes($"{id} {command}\n"));
            }
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            // the receiving side reports the game gone
        }
        finally
        {
            _allSent = true;
        }
    }

    /// <summary>
    /// A command has waited for its reply longer than the timeout; said on the error stream.
    /// </summary>
    bool Overdue()
    {
        if (Volatile.Read(ref _answered) >= Volatile.Read(ref _sent)) return false;
        if (Stopwatch.GetElapsedTime(Interlocked.Read(ref _progress)).TotalSeconds < timeout) return false;

        Console.Error.WriteLine("meitou-ctl: no reply in time");
        return true;
    }

    /// <summary>
    /// The game was to be steady before anything is sent and is not, its time over; said on the error stream.
    /// </summary>
    bool NeverSteady()
    {
        if (steadyWithin < 0 || _steady || Stopwatch.GetElapsedTime(_began).TotalSeconds < steadyWithin) return false;

        Console.Error.WriteLine("meitou-ctl: the game is not steady in time");
        return true;
    }

    /// <summary>
    /// The game has sent nothing, not even its <c>alive</c>, for the stall time; said on the error stream.
    /// </summary>
    bool Silent()
    {
        double limit = _steady ? stall : stall * LoadingPatience;
        if (stall <= 0 || Stopwatch.GetElapsedTime(_heard).TotalSeconds < limit) return false;

        Console.Error.WriteLine($"meitou-ctl: the game hangs: nothing from it for {limit:0.#} s");
        return true;
    }

    /// <summary>
    /// The connection ended before every reply came: said on the error stream; the exit code.
    /// </summary>
    static int Gone()
    {
        Console.Error.WriteLine("meitou-ctl: the game went away");
        return NoGame;
    }

    /// <summary>
    /// Adds received <paramref name="bytes"/> to the line and handles every line they complete.
    /// </summary>
    void Take(ReadOnlySpan<byte> bytes, TextWriter output)
    {
        foreach (byte b in bytes)
        {
            if (b != (byte)'\n')
            {
                _line.WriteByte(b);
                continue;
            }

            Received(Encoding.UTF8.GetString(_line.GetBuffer(), 0, (int)_line.Length), output);
            _line.SetLength(0);
        }
        output.Flush();
    }

    /// <summary>
    /// One line from the game: a reply (it has an id) is printed and counted, an event printed when asked for.
    /// </summary>
    void Received(string line, TextWriter output)
    {
        bool reply = false, ok = false;
        try
        {
            using var json = JsonDocument.Parse(line);
            bool alive = json.RootElement.TryGetProperty("event", out var kind) && kind.ValueEquals("alive");
            if ((alive || kind.ValueKind == JsonValueKind.String && kind.ValueEquals("hello"))
                && json.RootElement.TryGetProperty("data", out var data) && data.TryGetProperty("steady", out var steady))
            {
                _steady = steady.ValueKind == JsonValueKind.True;
            }
            if (alive) return;

            reply = json.RootElement.TryGetProperty("id", out _);
            ok = json.RootElement.TryGetProperty("ok", out var value) && value.ValueKind == JsonValueKind.True;
        }
        catch (JsonException)
        {
            // not the channel's: printed with the events
        }

        if (reply || events) output.WriteLine(line);
        if (!reply) return;

        _refused |= !ok;
        Interlocked.Exchange(ref _progress, Stopwatch.GetTimestamp());
        Interlocked.Increment(ref _answered);
    }
}
