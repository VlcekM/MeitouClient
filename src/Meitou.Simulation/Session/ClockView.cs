namespace Meitou.Simulation.Session;

/// <summary>
/// What runs a server's clock instead of the speed its players ask for (<see cref="ClockMode.Hold"/>).
/// </summary>
public enum ClockHold : byte
{
    /// <summary>
    /// Nothing: the players' votes or an admin's forced speed, and any speed of one's own game.
    /// </summary>
    None,

    /// <summary>
    /// The server's operator set the speed, over every vote.
    /// </summary>
    Operator,

    /// <summary>
    /// The server's load keeps the clock under the speed asked for.
    /// </summary>
    Load,
}

/// <summary>
/// What the host's clocks say besides the game hours the world counts itself (<see cref="World.ClockMode"/>): the speed, the pause, the loading hold,
/// the speed buttons and the day's shape. An input of the world like <see cref="World.GameHours"/>: not hashed, not saved. The host sets it before
/// each tick (<see cref="Of"/>) and keeps the same object while nothing in it moves.
/// </summary>
public sealed record ClockMode
{
    /// <summary>
    /// The step <see cref="TickMs"/> is rounded to, so the mode stays the same object while the load hardly moves.
    /// </summary>
    public const float TickMsStep = 0.5f;

    /// <summary>
    /// The game speed now (0: paused by the player).
    /// </summary>
    public double Speed { get; init; } = 1;

    /// <summary>
    /// The last speed above 0 (<see cref="SimulationClock.LastNonZeroSpeed"/>).
    /// </summary>
    public double LastSpeed { get; init; } = 1;

    /// <summary>
    /// A menu or a modal window asks for a pause (<see cref="SimulationClock.RequestedPause"/>).
    /// </summary>
    public bool RequestedPause { get; init; }

    /// <summary>
    /// The game is held while the zones round the camera load (<see cref="SimulationClock.LoadingHold"/>).
    /// </summary>
    public bool LoadingHold { get; init; }

    /// <summary>
    /// What runs the clock instead of the votes (<see cref="SimulationClock.Hold"/>).
    /// </summary>
    public ClockHold Hold { get; init; }

    /// <summary>
    /// The speed buttons' speeds (<see cref="SimulationClock.Speeds"/>).
    /// </summary>
    public IReadOnlyList<double> Speeds { get; init; } = SimulationClock.DefaultSpeeds;

    /// <summary>
    /// The hour the day starts (<see cref="GameClock.Sunrise"/>).
    /// </summary>
    public double Sunrise { get; init; } = GameClock.DefaultSunrise;

    /// <summary>
    /// The hour the day ends (<see cref="GameClock.Sunset"/>).
    /// </summary>
    public double Sunset { get; init; } = GameClock.DefaultSunset;

    /// <summary>
    /// Days in a year (<see cref="GameClock.DaysPerYear"/>).
    /// </summary>
    public int DaysPerYear { get; init; } = GameClock.DefaultDaysPerYear;

    /// <summary>
    /// A world tick's wall time on the host that runs the world, in ms, smoothed and rounded to <see cref="TickMsStep"/> (0: not measured). A
    /// tick has <c>1000 x tick seconds / speed</c> ms, 33.3 at 1x: over it the world runs slower than its speed.
    /// </summary>
    public float TickMs { get; init; }

    /// <summary>
    /// The mode of <paramref name="simulation"/> and <paramref name="clock"/> now, with no tick time; <paramref name="last"/> itself when nothing
    /// in it differs.
    /// </summary>
    public static ClockMode Of(SimulationClock simulation, GameClock clock, ClockMode? last) => Of(simulation, clock, last, 0);

    /// <summary>
    /// The mode of <paramref name="simulation"/> and <paramref name="clock"/> now on a host whose smoothed tick takes <paramref name="tickMs"/>;
    /// <paramref name="last"/> itself when nothing in it differs.
    /// </summary>
    public static ClockMode Of(SimulationClock simulation, GameClock clock, ClockMode? last, double tickMs)
    {
        float rounded = MathF.Round((float)(tickMs / TickMsStep)) * TickMsStep;
        if (last is not null && last.TickMs == rounded && Matches(last, simulation, clock)) return last;

        return new ClockMode
        {
            TickMs = rounded,
            Speed = simulation.Speed,
            LastSpeed = simulation.LastNonZeroSpeed,
            RequestedPause = simulation.RequestedPause,
            LoadingHold = simulation.LoadingHold,
            Hold = simulation.Hold,
            Speeds = [.. simulation.Speeds],
            Sunrise = clock.Sunrise,
            Sunset = clock.Sunset,
            DaysPerYear = clock.DaysPerYear,
        };
    }

    /// <summary>
    /// Whether <paramref name="mode"/> says what the two clocks do.
    /// </summary>
    static bool Matches(ClockMode mode, SimulationClock simulation, GameClock clock) =>
        mode.Speed == simulation.Speed && mode.LastSpeed == simulation.LastNonZeroSpeed && mode.RequestedPause == simulation.RequestedPause
        && mode.LoadingHold == simulation.LoadingHold && mode.Hold == simulation.Hold && mode.Speeds.SequenceEqual(simulation.Speeds)
        && mode.Sunrise == clock.Sunrise && mode.Sunset == clock.Sunset && mode.DaysPerYear == clock.DaysPerYear;
}

/// <summary>
/// The clocks as a snapshot shows them (<see cref="WorldSnapshot.Clock"/>): the world's game hours and tick length with the host's
/// <see cref="ClockMode"/>. What a replica session's <see cref="SimulationClock"/> and <see cref="GameClock"/> are made from
/// (<see cref="ToGameClock"/>, <see cref="ToSimulationClock"/>).
/// </summary>
public sealed record ClockView
{
    /// <summary>
    /// A world with no clock yet: tick 0 at game hour 0, running at 1x.
    /// </summary>
    public static readonly ClockView Default = new();

    /// <summary>
    /// The game hours at the tick (day x 24 + hour of day, <see cref="GameClock.TotalHours"/>).
    /// </summary>
    public double GameHours { get; init; }

    /// <summary>
    /// The length of a tick in seconds (<see cref="SimulationClock.TickSeconds"/>).
    /// </summary>
    public float TickSeconds { get; init; } = 1f / 30;

    /// <summary>
    /// What the host's clocks do (the default without a host: running at 1x).
    /// </summary>
    public ClockMode Mode { get; init; } = new();

    /// <summary>
    /// What each present seat of a shared game asks of the clock (<see cref="Player.PlayerSeat.TimeRequest"/>), in seat order: what the speed buttons
    /// count and the pause banner names (docs/replication.md "Replica session"). On a server that hides who votes
    /// (<see cref="Player.PlayerRoster.ClockVotersHidden"/>) a vote does not say whose it is (<see cref="ClockVote.HiddenSeat"/>);
    /// <see cref="Player.SeatView.ClockVotes"/> has those the viewer is told. Empty in a game of one's own; the same list while unchanged.
    /// </summary>
    public IReadOnlyList<ClockVote> Votes { get; init; } = [];

    /// <summary>
    /// The seats among <see cref="Votes"/> that hold the pause.
    /// </summary>
    public IEnumerable<ClockVote> Pausers => Votes.Where(static v => v.Paused);

    /// <summary>
    /// The game day (<see cref="GameClock.Day"/>).
    /// </summary>
    public long Day => (long)Math.Floor(GameHours / 24);

    /// <summary>
    /// The hour of the day, 0 up to 24 (<see cref="GameClock.HourOfDay"/>).
    /// </summary>
    public double HourOfDay
    {
        get
        {
            double hour = GameHours - Day * 24.0;
            return hour >= 24 ? 0 : hour;
        }
    }

    /// <summary>
    /// Whether it is day (<see cref="GameClock.IsDay"/>).
    /// </summary>
    public bool IsDaytime => HourOfDay > Mode.Sunrise && HourOfDay < Mode.Sunset;

    /// <summary>
    /// Whether the game does not advance (<see cref="SimulationClock.IsPaused"/>).
    /// </summary>
    public bool IsPaused => Mode.RequestedPause || Mode.LoadingHold || Mode.Speed == 0;

    /// <summary>
    /// A game clock at the hours of the view.
    /// </summary>
    public GameClock ToGameClock() =>
        new(HourOfDay, Day, Mode.Sunrise, Mode.Sunset, Mode.DaysPerYear);

    /// <summary>
    /// A simulation clock in the view's mode (its speeds, speed, pause and hold; no real time has passed on it).
    /// </summary>
    public SimulationClock ToSimulationClock()
    {
        var clock = new SimulationClock();
        if (Mode.Speeds.Count >= 3) clock.SetFastSpeeds(Mode.Speeds[1], Mode.Speeds[2]);

        clock.RestoreSpeeds(new SimulationClock.SpeedState(Mode.Speed, Mode.LastSpeed, Mode.LastSpeed));
        clock.RequestedPause = Mode.RequestedPause;
        clock.LoadingHold = Mode.LoadingHold;
        return clock;
    }
}

/// <summary>
/// A seat's ask of the clock as a snapshot shows it (<see cref="ClockView.Votes"/>).
/// </summary>
/// <param name="Seat">The seat's number (<see cref="Player.PlayerSeat.Id"/>); <see cref="HiddenSeat"/> when the server hides whose vote it is.</param>
/// <param name="Paused">It holds the pause.</param>
/// <param name="Speed">The speed it asks for, kept while it holds the pause.</param>
public readonly record struct ClockVote(int Seat, bool Paused, double Speed)
{
    /// <summary>
    /// The <see cref="Seat"/> of a vote whose voter the server hides.
    /// </summary>
    public const int HiddenSeat = -1;

    /// <summary>
    /// The name its player joined with (<see cref="Player.PlayerSeat.PlayerName"/>; null: none).
    /// </summary>
    public string? PlayerName { get; init; }

    /// <summary>
    /// An admin's vote, which the clock follows over every other (<see cref="Player.PlayerSeat.ClockRequest.Forced"/>).
    /// </summary>
    public bool Forced { get; init; }

    /// <summary>
    /// How the seat is named to players (<see cref="Player.PlayerSeat.NameOf"/>).
    /// </summary>
    public string Name => Player.PlayerSeat.NameOf(PlayerName, Seat);

    /// <summary>
    /// The vote as every player is told it on a server that hides who votes: without its voter, unless it is an admin's word on the clock (a
    /// forced speed or a pause), which names the admin.
    /// </summary>
    internal ClockVote ShownToAll => Forced || Paused ? this : new(HiddenSeat, Paused, Speed);
}
