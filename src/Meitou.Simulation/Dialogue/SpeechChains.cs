namespace Meitou.Simulation.Dialogue;

/// <summary>
/// One turn of a code mod's speech chain (<see cref="DialogueSystem.StartChain"/>): <paramref name="Speaker"/> says <paramref name="Text"/>
/// shown with <see cref="Options"/>, and the next turn comes when the line's time is up and <see cref="PauseAfter"/> more seconds have passed. An
/// empty text says nothing and only waits <see cref="PauseAfter"/>.
/// </summary>
public sealed record SpeechTurn(CharacterId Speaker, string Text)
{
    /// <summary>
    /// How the line is shown; <see cref="SpeechOptions.OnlyWhenFree"/> is not used (a chain's turn waits or drops out instead, as
    /// <see cref="SpeechChainOptions"/> says).
    /// </summary>
    public SpeechOptions Options { get; init; } = SpeechOptions.Default;

    /// <summary>
    /// Game seconds of silence after the line's time is up before the next turn.
    /// </summary>
    public float PauseAfter { get; init; }
}

/// <summary>
/// What a speech chain does when a turn's speaker cannot say its line.
/// </summary>
public enum SpeechChainDropout : byte
{
    /// <summary>
    /// The chain stops at that turn.
    /// </summary>
    Stop,

    /// <summary>
    /// The turn is skipped and the chain goes on with the next.
    /// </summary>
    Skip,
}

/// <summary>
/// How a speech chain treats speakers that cannot say their turn (<see cref="DialogueSystem.StartChain"/>).
/// </summary>
public sealed record SpeechChainOptions
{
    /// <summary>
    /// Stop at the first turn whose speaker cannot speak.
    /// </summary>
    public static SpeechChainOptions Default { get; } = new();

    /// <summary>
    /// What a speaker that cannot say its turn does to the chain.
    /// </summary>
    public SpeechChainDropout OnDropout { get; init; } = SpeechChainDropout.Stop;

    /// <summary>
    /// Game seconds a turn waits for a speaker that is out cold or in a conversation before <see cref="OnDropout"/> applies; 0 waits for none. A
    /// speaker that is dead or gone from the world is never waited for. A game line still on show over the speaker is always waited out, without
    /// counting against this.
    /// </summary>
    public float WaitSeconds { get; init; }
}

/// <summary>
/// Why a turn's speaker could not say its line, or why a chain stopped.
/// </summary>
public enum SpeechDropout : byte
{
    /// <summary>
    /// Nothing dropped out.
    /// </summary>
    None,

    /// <summary>
    /// The speaker is not in the world: removed, or never there.
    /// </summary>
    Gone,

    /// <summary>
    /// The speaker is dead.
    /// </summary>
    Dead,

    /// <summary>
    /// The speaker is out cold.
    /// </summary>
    Unconscious,

    /// <summary>
    /// The speaker is talking in one of the game's conversations: either side of the conversation window, or the NPC or a speaker of a bubble
    /// conversation (only being spoken to does not count).
    /// </summary>
    InConversation,

    /// <summary>
    /// The mod stopped the chain (<see cref="DialogueSystem.StopChain"/>).
    /// </summary>
    Cancelled,
}

/// <summary>
/// Where a speech chain stands.
/// </summary>
public enum SpeechChainState : byte
{
    /// <summary>
    /// No chain has that id: never started, forgotten, or the world was loaded since (chains are not saved).
    /// </summary>
    Unknown,

    /// <summary>
    /// Turns are still to come, or the last line's time and pause are not yet up.
    /// </summary>
    Running,

    /// <summary>
    /// Every turn was said or skipped.
    /// </summary>
    Finished,

    /// <summary>
    /// The chain stopped before its end (<see cref="SpeechChainStatus.StoppedBy"/>).
    /// </summary>
    Stopped,
}

/// <summary>
/// A skipped turn of a speech chain and why.
/// </summary>
public readonly record struct SkippedTurn(int Turn, SpeechDropout Why);

/// <summary>
/// A speech chain's state (<see cref="DialogueSystem.ChainStatus"/>): <paramref name="Turn"/> is the number of turns done (said or skipped), so
/// the index of the turn to come while one is still to come; <paramref name="Skipped"/> the turns skipped; <paramref name="StoppedBy"/> why a stopped chain
/// stopped, at turn <paramref name="Turn"/>. A new status is made only when one of these changes, so asking every tick costs nothing.
/// </summary>
public sealed record SpeechChainStatus(SpeechChainState State, int Turn, IReadOnlyList<SkippedTurn> Skipped, SpeechDropout StoppedBy)
{
    /// <summary>
    /// The status of an id no chain has. Ids start again from 1 in each new or loaded world, so a mod drops the ids it kept when a world loads.
    /// </summary>
    public static SpeechChainStatus Unknown { get; } = new(SpeechChainState.Unknown, 0, [], SpeechDropout.None);
}

/// <summary>
/// The code mods' speech chains (docs/modding.md "Speech bubbles"): ordered turns of lines across any characters, said through
/// <see cref="DialogueSystem"/>'s mod lines and stepped in its serial slow-world step. A speaker waiting for its turn is not held: the game's own
/// conversations and reactions come first, and the turn waits or drops out. Not saved or hashed, as the lines on show are not.
/// </summary>
sealed class SpeechChains
{
    /// <summary>
    /// A running chain: its turns, the next turn, the tick it is due, the tick its speaker began to be waited for, and the line it said last.
    /// </summary>
    sealed class Chain(int id, SpeechTurn[] turns, SpeechChainOptions options)
    {
        /// <summary>
        /// The chain's id.
        /// </summary>
        public int Id { get; } = id;

        /// <summary>
        /// The turns, copied when the chain started.
        /// </summary>
        public SpeechTurn[] Turns { get; } = turns;

        /// <summary>
        /// The dropout rules.
        /// </summary>
        public SpeechChainOptions Options { get; } = options;

        /// <summary>
        /// The index of the turn to come.
        /// </summary>
        public int Next;

        /// <summary>
        /// The tick the turn to come is due.
        /// </summary>
        public long Due;

        /// <summary>
        /// The tick the turn to come began waiting for its speaker; -1 when it is not waiting.
        /// </summary>
        public long WaitingSince = -1;

        /// <summary>
        /// The speaker of the line said last, while that line is on show.
        /// </summary>
        public CharacterId LastSpeaker = CharacterId.None;

        /// <summary>
        /// The text of the line said last, as handed to the bubble, while it is on show (null: none); when it is taken down early the chain moves on.
        /// </summary>
        public string? LastText;

        /// <summary>
        /// The ticks of the pause after the line said last.
        /// </summary>
        public long PauseTicks;

        /// <summary>
        /// The turns skipped so far.
        /// </summary>
        public List<SkippedTurn> Skipped { get; } = [];
    }

    /// <summary>
    /// How many ended chains' statuses are kept, the oldest forgotten first.
    /// </summary>
    const int EndedKept = 64;

    /// <summary>
    /// The running chains in the order they started.
    /// </summary>
    readonly List<Chain> _running = [];

    /// <summary>
    /// Each known chain's status by id, running and ended.
    /// </summary>
    readonly Dictionary<int, SpeechChainStatus> _status = [];

    /// <summary>
    /// The ended chains' ids, oldest first.
    /// </summary>
    readonly Queue<int> _ended = new();

    /// <summary>
    /// The last chain id given (ids start again from 1 in each world).
    /// </summary>
    int _lastId;

    /// <summary>
    /// Whether any chain runs.
    /// </summary>
    public bool Any => _running.Count > 0;

    /// <summary>
    /// Starts a chain of <paramref name="turns"/> and says what is due at once. Returns its id (from 1), or 0 for no turns. A null turn, text or
    /// options throws before anything is said.
    /// </summary>
    public int Start(World world, DialogueSystem dialogue, IReadOnlyList<SpeechTurn> turns, SpeechChainOptions? options)
    {
        ArgumentNullException.ThrowIfNull(turns);
        if (turns.Count == 0) return 0;

        var copy = new SpeechTurn[turns.Count];
        for (int k = 0; k < copy.Length; k++) copy[k] = Checked(turns[k]);

        var chain = new Chain(++_lastId, copy, options ?? SpeechChainOptions.Default) { Due = world.Tick };
        _running.Add(chain);
        _status[chain.Id] = new(SpeechChainState.Running, 0, [], SpeechDropout.None);
        Advance(world, dialogue, chain);
        return chain.Id;
    }

    /// <summary>
    /// The status of chain <paramref name="id"/>.
    /// </summary>
    public SpeechChainStatus Status(int id) => _status.GetValueOrDefault(id) ?? SpeechChainStatus.Unknown;

    /// <summary>
    /// Stops chain <paramref name="id"/> (<see cref="SpeechDropout.Cancelled"/>); its line on show stays until its time is up. Returns whether it ran.
    /// </summary>
    public bool Stop(int id)
    {
        int k = _running.FindIndex(c => c.Id == id);
        if (k < 0) return false;

        End(_running[k], SpeechChainState.Stopped, SpeechDropout.Cancelled);
        return true;
    }

    /// <summary>
    /// Says the turns that are due (serial, each tick while a chain runs).
    /// </summary>
    public void Step(World world, DialogueSystem dialogue)
    {
        for (int k = 0; k < _running.Count; k++)
        {
            var chain = _running[k];
            MoveOnWhenTakenDown(world, dialogue, chain);
            if (world.Tick < chain.Due) continue;

            Advance(world, dialogue, chain);
            if (k >= _running.Count || !ReferenceEquals(_running[k], chain)) k--;
        }
    }

    /// <summary>
    /// <paramref name="turn"/>, refused when its text or options are null.
    /// </summary>
    static SpeechTurn Checked(SpeechTurn? turn)
    {
        if (turn is null) throw new ArgumentException("A speech chain's turn is null.", nameof(turn));
        if (turn.Text is null || turn.Options is null) throw new ArgumentException("A speech chain's turn has no text or options.", nameof(turn));

        return turn;
    }

    /// <summary>
    /// When the chain's last line was taken down before its time (<see cref="DialogueSystem.StopSaying"/>, or the game's line replacing it), the
    /// next turn comes after the pause alone.
    /// </summary>
    static void MoveOnWhenTakenDown(World world, DialogueSystem dialogue, Chain chain)
    {
        if (chain.LastText is null || ReferenceEquals(dialogue.LineOnShow(chain.LastSpeaker), chain.LastText)) return;

        chain.LastText = null;
        chain.Due = Math.Min(chain.Due, world.Tick + chain.PauseTicks);
    }

    /// <summary>
    /// Says the chain's due turns, skipping or stopping on speakers that cannot speak, until a turn is said, one waits, or the chain ends.
    /// </summary>
    void Advance(World world, DialogueSystem dialogue, Chain chain)
    {
        while (chain.Next < chain.Turns.Length && world.Tick >= chain.Due)
        {
            var turn = chain.Turns[chain.Next];
            if (turn.Text.Length > 0 && dialogue.GameLineOnShow(turn.Speaker)) return;

            var why = turn.Text.Length == 0 ? SpeechDropout.None : dialogue.DropoutOf(world, turn.Speaker);
            if (why == SpeechDropout.None) Say(world, dialogue, chain, turn);
            else if (!Drop(world, chain, why)) return;
        }
        if (chain.Next >= chain.Turns.Length && world.Tick >= chain.Due) End(chain, SpeechChainState.Finished, SpeechDropout.None);
    }

    /// <summary>
    /// Says <paramref name="turn"/> and moves the chain on to the next, due when the line's time and the pause are up.
    /// </summary>
    void Say(World world, DialogueSystem dialogue, Chain chain, SpeechTurn turn)
    {
        float shown = 0;
        chain.LastText = null;
        if (turn.Text.Length > 0)
        {
            shown = dialogue.SayLine(world, turn.Speaker, turn.Text, turn.Options with { OnlyWhenFree = false });
            chain.LastSpeaker = turn.Speaker;
            chain.LastText = turn.Text;
        }

        chain.PauseTicks = Ticks(world, turn.PauseAfter);
        chain.Due = world.Tick + Ticks(world, shown) + chain.PauseTicks;
        chain.WaitingSince = -1;
        chain.Next++;
        Publish(chain, SpeechChainState.Running, SpeechDropout.None);
    }

    /// <summary>
    /// <paramref name="seconds"/> as whole ticks, rounded up; none for less than none.
    /// </summary>
    static long Ticks(World world, float seconds) => seconds > 0 ? (long)MathF.Ceiling(seconds / world.TickSeconds) : 0;

    /// <summary>
    /// A turn whose speaker cannot speak for <paramref name="why"/>: waited for while the chain's wait allows (returns false), else skipped or the
    /// chain stopped. Returns whether the chain goes on at once.
    /// </summary>
    bool Drop(World world, Chain chain, SpeechDropout why)
    {
        if (why is SpeechDropout.Unconscious or SpeechDropout.InConversation && Waits(world, chain)) return false;

        chain.WaitingSince = -1;
        if (chain.Options.OnDropout == SpeechChainDropout.Stop)
        {
            End(chain, SpeechChainState.Stopped, why);
            return false;
        }

        chain.Skipped.Add(new(chain.Next, why));
        chain.Next++;
        Publish(chain, SpeechChainState.Running, SpeechDropout.None);
        return true;
    }

    /// <summary>
    /// Whether the chain's turn still waits for its speaker (<see cref="SpeechChainOptions.WaitSeconds"/>), starting the wait the first time.
    /// </summary>
    static bool Waits(World world, Chain chain)
    {
        if (chain.Options.WaitSeconds <= 0) return false;
        if (chain.WaitingSince < 0) chain.WaitingSince = world.Tick;

        return (world.Tick - chain.WaitingSince) * world.TickSeconds < chain.Options.WaitSeconds;
    }

    /// <summary>
    /// Ends the chain with <paramref name="state"/>, keeping its status among the last <see cref="EndedKept"/> ended.
    /// </summary>
    void End(Chain chain, SpeechChainState state, SpeechDropout why)
    {
        _running.Remove(chain);
        Publish(chain, state, why);
        _ended.Enqueue(chain.Id);
        if (_ended.Count > EndedKept) _status.Remove(_ended.Dequeue());
    }

    /// <summary>
    /// Replaces the chain's status with a new one.
    /// </summary>
    void Publish(Chain chain, SpeechChainState state, SpeechDropout why) =>
        _status[chain.Id] = new(state, chain.Next, chain.Skipped.Count == 0 ? [] : [.. chain.Skipped], why);
}
