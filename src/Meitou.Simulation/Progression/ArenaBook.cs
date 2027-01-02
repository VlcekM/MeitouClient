using System.Text.Json.Serialization;

namespace Meitou.Simulation.Progression;

/// <summary>
/// A fighter nominated by the controlling seat. The server resolves the seat and validates the character again when called.
/// </summary>
public sealed record ArenaOrder(string Action, CharacterId Actor) : SimCommand;

/// <summary>
/// Referee actions use the same admin gate as other server tools.
/// </summary>
public sealed record ArenaAdmin(string Action) : SimCommand;

/// <summary>
/// Public bracket and scores. The roster and draw use one-based numbers, with zero denoting a bye.
/// </summary>
public sealed record ArenaView(string Name, string Phase, int Capacity, int Prize, int Seconds, long Start, long Deadline, int ClanLimit,
    string Draw, bool Unarmed, bool BestOfThree, int Round, int LeftWins, int RightWins, string[] Roster, int[] Pairs, string[] Results,
    string[] Standings, string[] Champions, string[] Queue, string Left, string Right, int LeftHp, int RightHp, int Remaining, int Ready)
{
    /// <summary>
    /// Courts in physical order. The original score fields describe the main ring.
    /// </summary>
    public ArenaPitView[] Pits { get; init; } = [];
}

/// <summary>
/// A numbered court with its called roster numbers, score and ranked queue depth. Zero roster numbers denote a non-tournament pit.
/// </summary>
public sealed record ArenaPitView(int Number, int First, int Second, string Left, string Right, int LeftHp, int RightHp,
    int Remaining, int Ready, int Waiting);

/// <summary>
/// The server's tournament ledger. A live fight and a player's ready signal expire on restart.
/// </summary>
sealed class ArenaBook
{
    /// <summary>
    /// Current championship, kept for review until replaced.
    /// </summary>
    public ArenaSeries Event { get; set; } = new();

    /// <summary>
    /// Personal records by authenticated player.
    /// </summary>
    public Dictionary<string, ArenaRecord> Records { get; set; } = [];

    /// <summary>
    /// Recent champions and public prizes.
    /// </summary>
    public List<string> Champions { get; set; } = [];

    /// <summary>
    /// Last arena fighter serial allocated for this world.
    /// </summary>
    public int Serial { get; set; }

    /// <summary>
    /// A single record regardless of how often the player changes clans or fighters.
    /// </summary>
    internal ArenaRecord Record(string key)
    {
        if (!Records.TryGetValue(key, out var record)) Records.Add(key, record = new());
        return record;
    }
}

/// <summary>
/// Account progress and pending prize, paid when its recipient is present.
/// </summary>
sealed class ArenaRecord
{
    /// <summary>
    /// Name displayed in the standings.
    /// </summary>
    public string Name { get; set; } = "";

    /// <summary>
    /// Competitive victories.
    /// </summary>
    public int Wins { get; set; }

    /// <summary>
    /// First win flags for the three house challenges.
    /// </summary>
    public int House { get; set; }

    /// <summary>
    /// Earliest next challenge, Unix seconds.
    /// </summary>
    public long Retry { get; set; }

    /// <summary>
    /// Cats earned and not collected yet.
    /// </summary>
    public long Owed { get; set; }

    /// <summary>
    /// Most recent championship title.
    /// </summary>
    public string Title { get; set; } = "";
}

/// <summary>
/// A player and character bound at registration, or a house fighter of a given difficulty.
/// </summary>
sealed record ArenaEntry(string Player, string Clan, string Name, int Serial, int House)
{
    /// <summary>
    /// Runtime handle revalidated on check-in. Never trust a saved slot.
    /// </summary>
    [JsonIgnore]
    internal CharacterId Id { get; set; } = CharacterId.None;
}

/// <summary>
/// One single-elimination event. Roster numbers remain stable after the draw.
/// </summary>
sealed class ArenaSeries
{
    /// <summary>
    /// Public event name, empty between events.
    /// </summary>
    public string Name { get; set; } = "";

    /// <summary>
    /// Registration, running, paused or closed.
    /// </summary>
    public string Phase { get; set; } = "closed";

    /// <summary>
    /// Number of available places.
    /// </summary>
    public int Capacity { get; set; } = 64;

    /// <summary>
    /// Server-sponsored winner's purse in Cats.
    /// </summary>
    public int Prize { get; set; }

    /// <summary>
    /// Bout duration in seconds.
    /// </summary>
    public int Seconds { get; set; } = 180;

    /// <summary>
    /// Optional scheduled draw, UTC Unix seconds.
    /// </summary>
    public long Start { get; set; }

    /// <summary>
    /// Optional registration cutoff, UTC Unix seconds.
    /// </summary>
    public long Deadline { get; set; }

    /// <summary>
    /// Maximum entrants per clan, zero for unrestricted.
    /// </summary>
    public int ClanLimit { get; set; }

    /// <summary>
    /// Draw strategy.
    /// </summary>
    public string Draw { get; set; } = "random";

    /// <summary>
    /// Both contestants must keep their weapons unequipped.
    /// </summary>
    public bool Unarmed { get; set; }

    /// <summary>
    /// Two victories required in the last round.
    /// </summary>
    public bool BestOfThree { get; set; }

    /// <summary>
    /// Roster in registration order, or manual order after swaps.
    /// </summary>
    public List<ArenaEntry> Roster { get; set; } = [];

    /// <summary>
    /// One-based round number, zero before the draw.
    /// </summary>
    public int Round { get; set; }

    /// <summary>
    /// Roster numbers remaining to play this round, in pairs.
    /// </summary>
    public List<int> Pairs { get; set; } = [];

    /// <summary>
    /// Winners in draw order. A zero reserves the place of a pairing still in progress.
    /// </summary>
    public List<int> Next { get; set; } = [];

    /// <summary>
    /// Left finalist's wins.
    /// </summary>
    public int LeftWins { get; set; }

    /// <summary>
    /// Right finalist's wins.
    /// </summary>
    public int RightWins { get; set; }

    /// <summary>
    /// Completed bouts, including byes and administrative decisions.
    /// </summary>
    public List<string> Results { get; set; } = [];

    /// <summary>
    /// Whether the draw is locked and still in play.
    /// </summary>
    internal bool Locked => Phase is "running" or "paused";

    /// <summary>
    /// Whether new entries are being accepted.
    /// </summary>
    internal bool Accepting(long now) => Phase == "open" && (Deadline == 0 || now < Deadline) && (Start == 0 || now < Start);

    /// <summary>
    /// Seed the bracket with first-round byes spread between pairs. Manual drawings keep adjacent complete pairs.
    /// </summary>
    internal void Begin(ArenaBook book)
    {
        if (Phase != "open" || Roster.Count < 2) return;

        int[] order = Enumerable.Range(1, Roster.Count).ToArray();
        if (Draw == "random") Random.Shared.Shuffle(order);
        if (Draw == "seeded")
            order = [.. order.OrderByDescending(n => book.Records.GetValueOrDefault(Roster[n - 1].Player)?.Wins ?? 0)];

        var seeds = new List<int> { 1, 2 };
        while (seeds.Count < order.Length)
        {
            int sum = seeds.Count * 2 + 1;
            seeds = [.. seeds.SelectMany(i => new[] { i, sum - i })];
        }

        int index = 0;
        int full = order.Length - seeds.Count / 2;
        for (int i = 0; i < seeds.Count; i++)
        {
            if (Draw == "manual") Pairs.Add(i % 2 == 0 || i / 2 < full ? order[index++] : 0);
            else Pairs.Add(seeds[i] <= order.Length ? order[seeds[i] - 1] : 0);
        }

        Phase = "running";
        Round = 1;
    }

    /// <summary>
    /// Record a result and advance to the next bout. Only a completed final can issue the event purse.
    /// </summary>
    internal void Award(ArenaBook book, int winner, string reason, bool deciding = false)
    {
        if (!Locked || winner <= 0) return;

        int index = Pairs.IndexOf(winner);
        if (index < 0) return;

        int first = index & ~1;

        var entry = Roster[winner - 1];
        Results.Add($"R{Round}  #{Pairs[first]} × #{Pairs[first + 1]} → #{winner}  {reason}");
        bool final = Pairs.Count == 2 && Next.Count == 0;
        if (final && BestOfThree)
        {
            if (winner == Pairs[0]) LeftWins++;
            else RightWins++;

            if (!deciding && Math.Max(LeftWins, RightWins) < 2) return;
        }

        // Old saves already hold a prefix of winners. Fill the unresolved slots in bracket order, regardless of which pit finished first.
        if (!Next.Contains(0)) Next.AddRange(Enumerable.Repeat(0, Pairs.Count / 2));
        int destination = Next.IndexOf(0);
        for (int i = 0; i < first; i += 2) destination = Next.IndexOf(0, destination + 1);
        Next[destination] = winner;
        Pairs.RemoveRange(first, 2);
        if (Pairs.Count > 0) return;

        if (final)
        {
            Champion(book, entry);
            return;
        }

        Round++;
        Pairs = Next;
        Next = [];
    }

    /// <summary>
    /// Archive the title and credit the player. A house victory returns no player prize.
    /// </summary>
    void Champion(ArenaBook book, ArenaEntry entry)
    {
        Phase = "closed";
        book.Champions.Insert(0, Name + " / " + entry.Name);
        if (book.Champions.Count > 20) book.Champions.RemoveAt(20);
        if (entry.House > 0) return;

        var record = book.Record(entry.Player);
        record.Name = entry.Name;
        record.Title = Name;
        record.Owed += Prize;
    }
}
