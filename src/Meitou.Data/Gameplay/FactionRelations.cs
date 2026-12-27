using System.Collections.Concurrent;

namespace Meitou.Data.Gameplay;

/// <summary>
/// The relations between factions at the start of a world (docs/game/factions-squads-towns.md section 3, <b>Verified</b>): for every ordered pair A
/// to B the relation is the value of B in A's explicit <c>relations</c> list if there is one, else the smaller of the two factions' <c>default
/// relation</c>; A to A is 100. Relations then change at run time (trust, wars, deeds: section 3.4, a later stage); this is the table they start
/// from. Faction numbers are positions in the list given to <see cref="Build"/>. The player's faction has no table in the game (section 3.1,
/// <b>Observed</b>: "player towards X" is answered by X's table about the player, "player towards player" is 100 with the allied flag). With
/// <see cref="PlayerFaction"/> set every query of the player's row is answered that way; the row itself is still built by the same rule (callers that
/// count NPC pairs leave it out) but is then never read. This is the live table of a game: <see cref="Event"/> applies the section 3.4 changes and
/// counts them in <see cref="Changes"/>. Human factions beyond the game data's (clans, <see cref="AddClan"/>) have rows of their own beyond
/// <see cref="Count"/>, and two human factions answer each other by their treaty (<see cref="Treaty"/>); both are <b>Engine</b>.
/// </summary>
public sealed class FactionRelations
{
    /// <summary>
    /// At or below this a faction is hostile to another (section 3.3, <b>Verified</b>).
    /// </summary>
    public const float HostileThreshold = -30;

    /// <summary>
    /// At or above this a faction counts as an ally (section 3.3). The game's "now your allies" message fires only above it.
    /// </summary>
    public const float AllyThreshold = 50;

    /// <summary>
    /// Faction id to its position in <see cref="Factions"/>.
    /// </summary>
    readonly Dictionary<string, int> _index;

    /// <summary>
    /// The relation of A towards B at <c>A * Count + B</c>.
    /// </summary>
    readonly float[] _relation;

    /// <summary>
    /// Whether A lists B in <c>coexistence</c>, at <c>A * Count + B</c>.
    /// </summary>
    readonly bool[] _coexist;

    /// <summary>
    /// The latest invalidation of each faction's answers to <see cref="Get"/>. A human's answers include other factions' views of it.
    /// </summary>
    long[] _standingVersions;

    /// <summary>
    /// Source of standing versions. Unlike <see cref="Changes"/>, this spans loads and does not count towards the state hash.
    /// </summary>
    long _standingVersion;

    /// <summary>
    /// A table over <paramref name="factions"/> with its built relations and coexistence flags; no war, rank or trust yet.
    /// </summary>
    FactionRelations(IReadOnlyList<FactionData> factions, Dictionary<string, int> index, float[] relation, bool[] coexist)
    {
        Factions = factions;
        this._index = index;
        this._relation = relation;
        this._coexist = coexist;
        _war = new bool[relation.Length];
        _rank = new int[factions.Count];
        _trust = new float[factions.Count];
        _standingVersions = new long[factions.Count];
    }

    /// <summary>
    /// The factions of the table, in the order their numbers are.
    /// </summary>
    public IReadOnlyList<FactionData> Factions { get; }

    /// <summary>
    /// How many factions the table has.
    /// </summary>
    public int Count => Factions.Count;

    /// <summary>
    /// The player's faction (a position in <see cref="Factions"/>), whose row is answered by the other side's table; -1: none.
    /// </summary>
    public int PlayerFaction
    {
        get;
        set
        {
            if (field == value) return;

            field = value;
            InvalidateStandings();
        }
    } = -1;

    /// <summary>
    /// How many <see cref="Event"/>s changed a value since the table was built, <see cref="Reset"/> or a save was loaded into it
    /// (<see cref="RestartChanges"/>); the state hash covers the table once this is above 0.
    /// </summary>
    public long Changes { get; private set; }

    /// <summary>
    /// The position of a faction id in <see cref="Factions"/>, or -1.
    /// </summary>
    public int IndexOf(string id)
    {
        if (_index.TryGetValue(id, out int f)) return f;

        for (int k = 0; k < _clans.Length; k++)
        {
            if (_clans[k].Data.Id == id) return Count + k;
        }
        return -1;
    }

    /// <summary>
    /// The position of the faction a typed <paramref name="text"/> names: its record id or its name, in any case (a clan's too); -1 for none.
    /// </summary>
    public int Find(string text)
    {
        for (int i = 0; i < Total; i++)
        {
            var f = Record(i);
            if (f.Id.Equals(text, StringComparison.OrdinalIgnoreCase) || f.Name.Equals(text, StringComparison.OrdinalIgnoreCase)) return i;
        }

        return -1;
    }

    /// <summary>
    /// Whether <paramref name="f"/> is a faction of the game data (<see cref="Factions"/>; a clan is not).
    /// </summary>
    public bool Contains(int f) => (uint)f < (uint)Count;

    /// <summary>
    /// Whether <paramref name="f"/> is a faction the table answers for: one of the game data's or a clan (<see cref="Contains"/> with the clans).
    /// </summary>
    public bool Knows(int f) => (uint)f < (uint)Total;

    /// <summary>
    /// The start table of <paramref name="factions"/> (their positions are the faction numbers).
    /// </summary>
    public static FactionRelations Build(IReadOnlyList<FactionData> factions)
    {
        int n = factions.Count;
        var index = new Dictionary<string, int>(n, StringComparer.Ordinal);
        for (int i = 0; i < n; i++) index[factions[i].Id] = i;
        var relation = new float[n * n];
        var coexist = new bool[n * n];
        Defaults(factions, index, relation, coexist);
        return new FactionRelations(factions, index, relation, coexist);
    }

    /// <summary>
    /// The start table of every FACTION record of <paramref name="db"/>, in the database's order.
    /// </summary>
    public static FactionRelations Build(GameDatabase db) => Build(FactionData.LoadAll(db));

    /// <summary>
    /// Fills the start relations and the coexistence flags by the record rule (the class summary).
    /// </summary>
    static void Defaults(IReadOnlyList<FactionData> factions, Dictionary<string, int> index, float[] relation, bool[] coexist)
    {
        int n = factions.Count;
        for (int a = 0; a < n; a++)
        {
            for (int b = 0; b < n; b++)
            {
                relation[a * n + b] = a == b ? 100 : StartRelation(factions[a], factions[b]);
            }
            foreach (string other in factions[a].Coexistence)
                if (index.TryGetValue(other, out int b)) coexist[a * n + b] = true;
        }
    }

    /// <summary>
    /// The start relation of <paramref name="a"/> towards another faction <paramref name="b"/>: b's value in a's <c>relations</c> list, else the
    /// smaller <c>default relation</c> (the class summary).
    /// </summary>
    static float StartRelation(FactionData a, FactionData b) =>
        a.Relations.TryGetValue(b.Id, out int explicitValue) ? explicitValue : Math.Min(a.DefaultRelation, b.DefaultRelation);

    /// <summary>
    /// Back to the FACTION records' start values: every relation, no war flag, every rank and global trust 0 (a new game, and an imported game that
    /// does not take the save's relations, docs/formats/save.md "Importing a game"); no clan and no treaty.
    /// </summary>
    public void Reset()
    {
        DropClans();
        Array.Clear(_coexist);
        Defaults(Factions, _index, _relation, _coexist);
        Array.Clear(_war);
        Array.Clear(_rank);
        Array.Clear(_trust);
        Changes = 0;
    }

    /// <summary>
    /// Starts <see cref="Changes"/> again from 0 and keeps the values (a save loaded into the table: the count is the loaded game's, not the
    /// previous game's of the session, which shares this table through the data). The previous game's clans and treaties go: the table is shared
    /// by the session's worlds, and the loaded game brings its own.
    /// </summary>
    public void RestartChanges()
    {
        DropClans();
        Changes = 0;
    }

    #region Relations

    /// <summary>
    /// Version of the row <see cref="Get"/> answers for <paramref name="faction"/> in this table. A change may leave the values unchanged.
    /// </summary>
    public long StandingVersion(int faction) => Knows(faction) ? _standingVersions[faction] : -1;

    /// <summary>
    /// The table was reset or the factions changed. Every row must be checked, even if a load recreated the same number of clans.
    /// </summary>
    void InvalidateStandings()
    {
        if (_standingVersions.Length != Total) _standingVersions = new long[Total];

        Array.Fill(_standingVersions, ++_standingVersion);
    }

    /// <summary>
    /// A change from A to B also affects B's answers when B is human (including a two-way treaty).
    /// </summary>
    void InvalidateStanding(int a, int b)
    {
        long version = ++_standingVersion;
        if (Knows(a)) _standingVersions[a] = version;
        if (Knows(b) && IsHuman(b)) _standingVersions[b] = version;
    }

    /// <summary>
    /// The relation of faction <paramref name="a"/> towards <paramref name="b"/>, -100 to 100 (the player's row is asked of the other side); 0
    /// (neutral) when either is not a faction of the table, such as a character with no faction (-1).
    /// </summary>
    public float Get(int a, int b)
    {
        if (!Knows(a) || !Knows(b)) return 0;

        bool humanA = IsHuman(a);
        if (humanA && IsHuman(b)) return a == b ? 100 : HumanRelation(a, b);
        if (humanA) return RelationRef(b, a);

        return RelationRef(a, b);
    }

    /// <summary>
    /// The relation event of slot 5 (<c>FUN_1406b2d20</c>, section 3.4, <b>Observed</b>): faction <paramref name="a"/>'s view of
    /// <paramref name="b"/> moves by the kind's delta times <paramref name="x"/>, only while it is above the kind's floor (a fall) or below its
    /// ceiling (a rise), so one event can overshoot the floor by up to the delta; then it is clamped to [-100, 100]. Nothing happens when
    /// <paramref name="a"/> is <c>not real</c>, the kind has no row, or <paramref name="a"/> is the player's faction (the player's table,
    /// <c>PlayerFactionRelations</c>, has empty slots 2 to 5). <see cref="RelationEventKind.FirstAid"/>'s <paramref name="x"/> carries the update's
    /// seconds. Returns the value before and after.
    /// </summary>
    public (float Before, float After) Event(int a, int b, RelationEventKind kind, float x)
    {
        if (!Knows(a) || !Knows(b)) return (0, 0);
        float before = Get(a, b);
        if (a == b || IsHuman(a) || Factions[a].NotReal) return (before, before);
        (float delta, float floor, float ceiling) = kind switch
        {
            RelationEventKind.Hit => (-0.05f * x, -20f, 100f),
            RelationEventKind.KnockoutMinor => (-2.5f * x, -50f, 100f),
            RelationEventKind.Knockout => (-10f * x, -50f, 100f),
            RelationEventKind.KillingBlow => (-20f * x, -100f, 100f),
            RelationEventKind.Killed => (-20f * x, -75f, 100f),
            RelationEventKind.FirstAid => (0.15f * x, -100f, 5f),
            RelationEventKind.Caged => (-10f * x, -60f, 100f),
            _ => (0f, 0f, 0f),
        };
        float after = before;
        if ((delta < 0 && before > floor) || (delta > 0 && before < ceiling))
            after = Math.Clamp(before + delta, -100, 100);
        if (after != before)
        {
            WriteRelation(a, b, after);
            Changes++;
        }
        return (before, after);
    }

    /// <summary>
    /// Adds <paramref name="delta"/> to <paramref name="a"/>'s relation towards <paramref name="b"/>, clamped to [-100, 100] (dialogue's <c>change
    /// relations</c> and DA_AFFECT_RELATIONS, docs/game/dialogue.md "Effects"); a change asked of the player's row goes to the other side's table, as
    /// in <see cref="Event"/>. Two human factions keep their treaty (<b>Engine</b>). Returns the value before and after.
    /// </summary>
    public (float Before, float After) Add(int a, int b, float delta)
    {
        if (IsHuman(a) && !IsHuman(b)) (a, b) = (b, a);
        float before = Get(a, b);
        if (a == b || !Knows(a) || !Knows(b) || IsHuman(a)) return (before, before);
        float after = Math.Clamp(before + delta, -100, 100);
        if (after != before)
        {
            WriteRelation(a, b, after);
            Changes++;
        }
        return (before, after);
    }

    /// <summary>
    /// Sets the relation of faction <paramref name="a"/> towards <paramref name="b"/> (a loaded save does this; trust and the other state live
    /// outside this table).
    /// </summary>
    public void Set(int a, int b, float value)
    {
        if (!Contains(a) || !Knows(b)) return;

        WriteRelation(a, b, value);
    }

    /// <summary>
    /// Writes a validated pair, including values loaded without incrementing <see cref="Changes"/>.
    /// </summary>
    void WriteRelation(int a, int b, float value)
    {
        RelationRef(a, b) = value;
        InvalidateStanding(a, b);
    }

    /// <summary>
    /// A to B: B is another faction and the relation is at or below <see cref="HostileThreshold"/>.
    /// </summary>
    public bool IsHostile(int a, int b) => a != b && Get(a, b) <= HostileThreshold;

    /// <summary>
    /// A to B: B is A itself, or the relation is at or above <see cref="AllyThreshold"/>.
    /// </summary>
    public bool IsAlly(int a, int b) => a == b || Get(a, b) >= AllyThreshold;

    /// <summary>
    /// A to B: B is A itself, or A lists B in <c>coexistence</c> (for the player's row: B lists the player); false when either is not a faction of
    /// the table.
    /// </summary>
    public bool Coexists(int a, int b)
    {
        if (a == b) return true;
        if (!Knows(a) || !Knows(b)) return false;

        bool humanA = IsHuman(a);
        if (humanA && IsHuman(b)) return false;

        return humanA ? CoexistOf(b, a) : CoexistOf(a, b);
    }

    #endregion

    #region War

    /// <summary>
    /// The relation a declaration of war sets, and the one the end of a war lifts a lower relation to (<c>FUN_1406b3000</c>, <c>FUN_1406b2f90</c>).
    /// </summary>
    public const float WarRelation = -35, PeaceRelation = -25;

    /// <summary>
    /// The war flag of A towards B at <c>A * Count + B</c>.
    /// </summary>
    readonly bool[] _war;

    /// <summary>
    /// Declare war (slot 8, <c>FUN_1406b3000</c>, section 3.4, <b>Observed</b>): only while <paramref name="a"/>'s relation towards
    /// <paramref name="b"/> is -30 or more (not hostile yet); then the war flag is set and a relation of -35 or more drops to -35. <c>Started</c>:
    /// the flag was clear (the game then logs "War breaks out between {1} and {2}"). One direction only, as the dialogue's DECLARE_WAR calls it on
    /// the speaker's table. A change asked of the player's row goes to the other side's table, as in <see cref="Add"/>.
    /// </summary>
    public (float Before, float After, bool Started) DeclareWar(int a, int b)
    {
        if (IsHuman(a) && !IsHuman(b)) (a, b) = (b, a);
        if (a == b || !Knows(a) || !Knows(b)) return (0, 0, false);
        if (IsHuman(a)) return DeclareTreatyWar(a, b);

        float before = Get(a, b);
        if (before < HostileThreshold) return (before, before, false);
        ref bool war = ref WarRef(a, b);
        bool started = !war;
        war = true;
        if (before >= WarRelation) WriteRelation(a, b, WarRelation);
        Changes++;
        return (before, Get(a, b), started);
    }

    /// <summary>
    /// End war (slot 7, <c>FUN_1406b2f90</c>, <b>Observed</b>): clears the war flag and lifts a relation of -25 or less to -25 (just above hostile).
    /// One direction; the player's row as in <see cref="DeclareWar"/>.
    /// </summary>
    public (float Before, float After) EndWar(int a, int b)
    {
        if (IsHuman(a) && !IsHuman(b)) (a, b) = (b, a);
        if (a == b || !Knows(a) || !Knows(b)) return (0, 0);

        float before = Get(a, b);
        if (IsHuman(a))
        {
            if (Treaty(a, b) == FactionTreaty.War) SetTreaty(a, b, FactionTreaty.Neutral);
            return (before, Get(a, b));
        }

        WarRef(a, b) = false;
        if (before <= PeaceRelation) WriteRelation(a, b, PeaceRelation);
        Changes++;
        return (before, Get(a, b));
    }

    /// <summary>
    /// The war flag of <paramref name="a"/> towards <paramref name="b"/> (the entry's byte +2; nothing else found reads it). The original's save has
    /// no key for it (the relation writer <c>FUN_1406b3300</c> keeps <c>relation</c>, <c>trust</c>, <c>trustNeg</c> and <c>relationSID</c> only,
    /// <b>Observed</b>); Meitou saves it as <c>meitou war&lt;k&gt;</c> (<see cref="SetWar"/>).
    /// </summary>
    public bool AtWar(int a, int b)
    {
        if (IsHuman(a) && !IsHuman(b)) (a, b) = (b, a);
        if (a == b || !Knows(a) || !Knows(b)) return false;
        if (IsHuman(a)) return Treaty(a, b) == FactionTreaty.War;

        return WarRef(a, b);
    }

    /// <summary>
    /// Sets the war flag of <paramref name="a"/> towards <paramref name="b"/> (a loaded save does this; no relation changes).
    /// </summary>
    public void SetWar(int a, int b, bool value)
    {
        if (a != b && Contains(a) && Contains(b)) _war[a * Count + b] = value;
        else if (Contains(a) && IsClan(b)) WarRef(a, b) = value;
    }

    #endregion

    #region Global trust

    /// <summary>
    /// Each faction's global trust.
    /// </summary>
    readonly float[] _trust;

    /// <summary>
    /// The faction's global trust (FactionRelations +0x18, a float starting 0): what DC_REPUTATION compares (as an int, <c>FUN_140671530</c>) and
    /// DA_AFFECT_REPUTATION raises (slot 9, <c>FUN_1406b2530</c>, <b>Observed</b>). The original saves no +0x18 (the player table's <c>global
    /// trust</c> key reads and writes +0x14, whose link to +0x18 is <b>Unknown</b>); Meitou saves it as <c>meitou global trust</c>.
    /// </summary>
    public float GlobalTrust(int f) => Contains(f) ? _trust[f] : 0;

    /// <summary>
    /// DA_AFFECT_REPUTATION: faction <paramref name="f"/>'s global trust += <paramref name="delta"/> (no clamp, as the original's slot 9). Returns
    /// the value after.
    /// </summary>
    public float AddGlobalTrust(int f, float delta)
    {
        if (!Contains(f)) return 0;
        _trust[f] += delta;
        if (delta != 0) Changes++;
        return _trust[f];
    }

    /// <summary>
    /// Sets a faction's global trust (a loaded save does this).
    /// </summary>
    public void SetGlobalTrust(int f, float value)
    {
        if (Contains(f)) _trust[f] = value;
    }

    /// <summary>
    /// Faction <paramref name="f"/>'s global trust as human faction <paramref name="human"/> has earned it: the faction's own
    /// (<see cref="GlobalTrust(int)"/>) for the game data's player faction, a clan's row for a clan (<b>Engine</b>).
    /// </summary>
    public float GlobalTrustOf(int human, int f) => ClanOf(human) is { } clan ? Contains(f) ? clan.Trust[f] : 0 : GlobalTrust(f);

    /// <summary>
    /// DA_AFFECT_REPUTATION for <paramref name="human"/> (<see cref="GlobalTrustOf"/>). Returns the value after.
    /// </summary>
    public float AddGlobalTrustOf(int human, int f, float delta)
    {
        if (ClanOf(human) is not { } clan) return AddGlobalTrust(f, delta);
        if (!Contains(f)) return 0;

        clan.Trust[f] += delta;
        if (delta != 0) Changes++;
        return clan.Trust[f];
    }

    /// <summary>
    /// Sets faction <paramref name="f"/>'s global trust for <paramref name="human"/> (a loaded game does this).
    /// </summary>
    public void SetGlobalTrustOf(int human, int f, float value)
    {
        if (ClanOf(human) is not { } clan) SetGlobalTrust(f, value);
        else if (Contains(f)) clan.Trust[f] = value;
    }

    #endregion

    #region Rank

    /// <summary>
    /// The player's rank in each faction.
    /// </summary>
    readonly int[] _rank;

    /// <summary>
    /// The player's rank in faction <paramref name="f"/> (the int at FactionRelations +0x10, saved as GAMESTATE_FACTION <c>rank</c>;
    /// docs/game/factions-squads-towns.md "Faction rank"): 0 until a dialogue's DA_INCREASE_FACTION_RANK raises it, read by DC_FACTION_RANK.
    /// </summary>
    public int Rank(int f) => Contains(f) ? _rank[f] : 0;

    /// <summary>
    /// DA_INCREASE_FACTION_RANK: the rank +1 while it is below <paramref name="cap"/> (0: no cap). Returns whether it rose.
    /// </summary>
    public bool RaiseRank(int f, int cap)
    {
        if (!Contains(f) || (cap != 0 && _rank[f] >= cap)) return false;
        _rank[f]++;
        Changes++;
        return true;
    }

    /// <summary>
    /// Sets a faction's rank (a loaded save does this).
    /// </summary>
    public void SetRank(int f, int value)
    {
        if (Contains(f)) _rank[f] = value;
    }

    /// <summary>
    /// Human faction <paramref name="human"/>'s rank in faction <paramref name="f"/>: <see cref="Rank(int)"/> for the game data's player faction, a
    /// clan's row for a clan (<b>Engine</b>).
    /// </summary>
    public int RankOf(int human, int f) => ClanOf(human) is { } clan ? Contains(f) ? clan.Rank[f] : 0 : Rank(f);

    /// <summary>
    /// DA_INCREASE_FACTION_RANK for <paramref name="human"/> (<see cref="RankOf"/>). Returns whether it rose.
    /// </summary>
    public bool RaiseRankOf(int human, int f, int cap)
    {
        if (ClanOf(human) is not { } clan) return RaiseRank(f, cap);
        if (!Contains(f) || (cap != 0 && clan.Rank[f] >= cap)) return false;

        clan.Rank[f]++;
        Changes++;
        return true;
    }

    /// <summary>
    /// Sets <paramref name="human"/>'s rank in faction <paramref name="f"/> (a loaded game does this).
    /// </summary>
    public void SetRankOf(int human, int f, int value)
    {
        if (ClanOf(human) is not { } clan) SetRank(f, value);
        else if (Contains(f)) clan.Rank[f] = value;
    }

    #endregion

    #region Clans

    /// <summary>
    /// A clan's rows: the game data's factions' view of it, their war flags and coexistence with it, and its global trust and rank with each of
    /// them (all by the faction's number).
    /// </summary>
    sealed record Clan(FactionData Data, float[] Relation, bool[] War, bool[] Coexist, float[] Trust, int[] Rank);

    /// <summary>
    /// The clans, numbered from <see cref="Count"/> in the order they were added; replaced, never changed in place.
    /// </summary>
    Clan[] _clans = [];

    /// <summary>
    /// How many clans the table has.
    /// </summary>
    public int ClanCount => _clans.Length;

    /// <summary>
    /// How many factions the table answers for: the game data's and the clans.
    /// </summary>
    public int Total => Count + _clans.Length;

    /// <summary>
    /// Whether <paramref name="f"/> is a clan of the table.
    /// </summary>
    public bool IsClan(int f) => f >= Count && f < Total;

    /// <summary>
    /// Whether <paramref name="f"/> is a human faction: the game data's player faction (<see cref="PlayerFaction"/>) or a clan. Human factions have
    /// no table: the other side's view answers for them, and two of them answer each other by their <see cref="Treaty"/>.
    /// </summary>
    public bool IsHuman(int f) => f >= 0 && (f == PlayerFaction || IsClan(f));

    /// <summary>
    /// The record of faction <paramref name="f"/>: the game data's (<see cref="Factions"/>) or a clan's; null for neither.
    /// </summary>
    public FactionData? FactionOf(int f) => Contains(f) ? Factions[f] : IsClan(f) ? _clans[f - Count].Data : null;

    /// <summary>
    /// The record of faction <paramref name="f"/> (<see cref="FactionOf"/>); throws for a number that is neither the game data's nor a clan's.
    /// </summary>
    public FactionData Record(int f) => FactionOf(f) ?? throw new ArgumentOutOfRangeException(nameof(f), f, "Not a faction of the table.");

    /// <summary>
    /// Adds a clan, a human faction beyond the game data's (FreeClans, docs/simulation.md "Players"; <b>Engine</b>), with the player faction's
    /// record renamed (<paramref name="id"/>, <paramref name="name"/>) and its start values: every faction's view of it and coexistence with it as
    /// of the player faction by the record rule, no war, trust or rank. Its number is <see cref="Count"/> plus the clans before it; never reused
    /// while the game lasts. Throws while the table has no player faction. In the inputs phase.
    /// </summary>
    public int AddClan(string id, string name)
    {
        if (!Contains(PlayerFaction)) throw new InvalidOperationException("A clan is made of the player faction's record, and the table has none.");

        var template = Factions[PlayerFaction];
        int n = Count;
        var relation = new float[n];
        var coexist = new bool[n];
        for (int x = 0; x < n; x++)
        {
            relation[x] = StartRelation(Factions[x], template);
            coexist[x] = Factions[x].Coexistence.Contains(template.Id);
        }

        var clan = new Clan(template with { Id = id, Name = name }, relation, new bool[n], coexist, new float[n], new int[n]);
        _clans = [.. _clans, clan];
        InvalidateStandings();
        Changes++;
        return Total - 1;
    }

    /// <summary>
    /// Removes every clan and treaty (a new game or a load: the previous game's; <see cref="Reset"/> and <see cref="RestartChanges"/> do it too).
    /// </summary>
    public void DropClans()
    {
        _clans = [];
        _treaties = new Dictionary<(int, int), FactionTreaty>();
        _coalitions = [];
        SidesRevision++;
        InvalidateStandings();
    }

    /// <summary>
    /// The clan numbered <paramref name="f"/>, or null.
    /// </summary>
    Clan? ClanOf(int f) => IsClan(f) ? _clans[f - Count] : null;

    /// <summary>
    /// The slot of game data faction <paramref name="a"/>'s view of <paramref name="b"/> (one of the game data's or a clan).
    /// </summary>
    ref float RelationRef(int a, int b)
    {
        if (ClanOf(b) is { } clan) return ref clan.Relation[a];
        return ref _relation[a * Count + b];
    }

    /// <summary>
    /// The slot of game data faction <paramref name="a"/>'s war flag towards <paramref name="b"/>.
    /// </summary>
    ref bool WarRef(int a, int b)
    {
        if (ClanOf(b) is { } clan) return ref clan.War[a];
        return ref _war[a * Count + b];
    }

    /// <summary>
    /// Whether game data faction <paramref name="a"/> lists <paramref name="b"/> in <c>coexistence</c> (a clan as the player faction).
    /// </summary>
    bool CoexistOf(int a, int b) => ClanOf(b) is { } clan ? clan.Coexist[a] : _coexist[a * Count + b];

    #endregion

    #region Treaties

    /// <summary>
    /// The treaties between two human factions that are not neutral, by the pair (smaller number first); replaced, never changed in place.
    /// </summary>
    Dictionary<(int, int), FactionTreaty> _treaties = [];

    /// <summary>
    /// Active coalition id per human faction index (temporary tactical overlay; never overwrites permanent <see cref="_treaties"/>).
    /// </summary>
    Dictionary<int, int> _coalitions = [];

    /// <summary>
    /// How many times a treaty or a coalition changed: a cache of who is on whose side (<see cref="IsTacticalAlly"/>) checks it. Unlike
    /// <see cref="Changes"/>, NPC relations leave it alone and nothing starts it again.
    /// </summary>
    public int SidesRevision { get; private set; }

    /// <summary>
    /// The effective relation between two distinct human factions: war takes precedence (-100), then permanent alliance or shared coalition (+100),
    /// else neutral (0).
    /// </summary>
    float HumanRelation(int a, int b)
    {
        var treaty = Treaty(a, b);
        if (treaty == FactionTreaty.War) return -100;
        if (treaty == FactionTreaty.Allied || IsCoalitionMate(a, b)) return 100;

        return 0;
    }

    /// <summary>
    /// Replaces the temporary coalition overlay map (faction index to coalition id) and bumps <see cref="Changes"/> when anything changed.
    /// </summary>
    public void SetCoalitions(IReadOnlyDictionary<int, int> memberships)
    {
        if (_coalitions.Count == memberships.Count)
        {
            bool same = true;
            foreach (var (faction, id) in memberships)
            {
                if (!_coalitions.TryGetValue(faction, out int existing) || existing != id)
                {
                    same = false;
                    break;
                }
            }

            if (same) return;
        }

        ReplaceCoalitions(new Dictionary<int, int>(memberships));
    }

    /// <summary>
    /// Clears all temporary coalition overlays.
    /// </summary>
    public void ClearCoalitions()
    {
        if (_coalitions.Count == 0) return;

        ReplaceCoalitions([]);
    }

    /// <summary>
    /// Publishes new memberships and invalidates the rows of the affected factions.
    /// </summary>
    void ReplaceCoalitions(Dictionary<int, int> next)
    {
        InvalidateMembers(_coalitions, next);
        InvalidateMembers(next, _coalitions);
        _coalitions = next;
        SidesRevision++;
        Changes++;
    }

    /// <summary>
    /// Invalidate every member of a coalition that gained or lost a member (called for the old and new maps in turn).
    /// </summary>
    void InvalidateMembers(Dictionary<int, int> members, Dictionary<int, int> other)
    {
        if (members.Count == 0) return;

        HashSet<int> affected = [];
        foreach (var (member, id) in members)
        {
            if (id > 0 && other.GetValueOrDefault(member) != id) affected.Add(id);
        }

        foreach (var (member, id) in members)
        {
            if (Knows(member) && affected.Contains(id)) _standingVersions[member] = ++_standingVersion;
        }
    }

    /// <summary>
    /// Whether two distinct human factions currently belong to the same coalition.
    /// </summary>
    public bool IsCoalitionMate(int a, int b) =>
        a != b
        && _coalitions.TryGetValue(a, out int ca) && ca > 0
        && _coalitions.TryGetValue(b, out int cb) && ca == cb;

    /// <summary>
    /// Single source of truth for same-side tactical cooperation: own faction, permanent treaty ally, or temporary coalition mate.
    /// </summary>
    public bool IsTacticalAlly(int a, int b) =>
        a == b || Treaty(a, b) == FactionTreaty.Allied || IsCoalitionMate(a, b);

    /// <summary>
    /// Who is on whose side, with the treaties and the coalitions it was made from (both are replaced, never changed).
    /// </summary>
    sealed record SideIndex(Dictionary<(int, int), FactionTreaty> Treaties, Dictionary<int, int> Coalitions, Dictionary<int, List<int>> Allies);

    /// <summary>
    /// The last index made (<see cref="TacticalAlliesOf"/>).
    /// </summary>
    SideIndex? _sides;

    /// <summary>
    /// Cached ally lists per faction index, keyed by <see cref="StandingVersion"/>.
    /// </summary>
    readonly ConcurrentDictionary<int, (long Version, int[] Allies)> _alliesCache = [];

    /// <summary>
    /// Every faction <paramref name="faction"/> is allied with (<see cref="IsAlly"/>), including itself, cached by <see cref="StandingVersion"/>.
    /// For human factions this scans only base non-human factions and human tactical allies instead of every clan in the world.
    /// </summary>
    public IReadOnlyList<int> AlliesOf(int faction)
    {
        if (!Knows(faction)) return [];

        long version = StandingVersion(faction);
        if (_alliesCache.TryGetValue(faction, out var cached) && cached.Version == version) return cached.Allies;

        var list = new List<int> { faction };
        if (IsHuman(faction))
        {
            for (int b = 0; b < Count; b++)
            {
                if (b != faction && !IsHuman(b) && IsAlly(faction, b)) list.Add(b);
            }

            foreach (int mate in TacticalAlliesOf(faction))
            {
                if (mate != faction && IsAlly(faction, mate)) list.Add(mate);
            }
        }
        else
        {
            for (int b = 0; b < Total; b++)
            {
                if (b != faction && IsAlly(faction, b)) list.Add(b);
            }
        }

        int[] result = [.. list];
        _alliesCache[faction] = (version, result);
        return result;
    }

    /// <summary>
    /// The other human factions that are <paramref name="faction"/>'s tactical allies (<see cref="IsTacticalAlly"/>), in no set order. Any thread
    /// while nothing sets a treaty or a coalition: two that find the index out of date each make the same one.
    /// </summary>
    public IReadOnlyList<int> TacticalAlliesOf(int faction)
    {
        var sides = _sides;
        if (sides is null || sides.Treaties != _treaties || sides.Coalitions != _coalitions) _sides = sides = IndexSides();

        return sides.Allies.TryGetValue(faction, out var allies) ? allies : [];
    }

    /// <summary>
    /// The allies of every faction that has any, each once.
    /// </summary>
    SideIndex IndexSides()
    {
        var allies = new Dictionary<int, List<int>>();
        foreach (var ((a, b), treaty) in _treaties)
            if (treaty == FactionTreaty.Allied) Join(a, b);

        foreach (var mates in _coalitions.Where(static m => m.Value > 0).GroupBy(static m => m.Value, static m => m.Key))
        {
            int[] members = [.. mates];
            for (int i = 0; i < members.Length; i++)
                for (int j = i + 1; j < members.Length; j++)
                    if (Treaty(members[i], members[j]) != FactionTreaty.Allied) Join(members[i], members[j]);
        }

        return new SideIndex(_treaties, _coalitions, allies);

        void Join(int a, int b)
        {
            if (!allies.TryGetValue(a, out var ofA)) allies[a] = ofA = [];
            if (!allies.TryGetValue(b, out var ofB)) allies[b] = ofB = [];

            ofA.Add(b);
            ofB.Add(a);
        }
    }

    /// <summary>
    /// Whether <paramref name="actor"/> satisfies <paramref name="tier"/> on something owned by <paramref name="owner"/>.
    /// </summary>
    public bool AllowsAccess(AccessTier tier, int actor, int owner) => tier switch
    {
        AccessTier.Public => true,
        AccessTier.Coalition => IsTacticalAlly(actor, owner),
        AccessTier.Ally => actor == owner || Treaty(actor, owner) == FactionTreaty.Allied,
        _ => actor == owner,
    };

    /// <summary>
    /// The relation two human factions answer each other with under each treaty (<b>Engine</b>): allies at 100, neutral at 0, at war at -100.
    /// </summary>
    public static float TreatyRelation(FactionTreaty treaty) => treaty switch
    {
        FactionTreaty.Allied => 100,
        FactionTreaty.War => -100,
        _ => 0,
    };

    /// <summary>
    /// The treaties that are not neutral, by the pair of human factions (smaller number first).
    /// </summary>
    public IReadOnlyDictionary<(int, int), FactionTreaty> Treaties => _treaties;

    /// <summary>
    /// The treaty between human factions <paramref name="a"/> and <paramref name="b"/>, the same both ways: <see cref="FactionTreaty.Neutral"/>
    /// unless set.
    /// </summary>
    public FactionTreaty Treaty(int a, int b) => _treaties.GetValueOrDefault(Pair(a, b));

    /// <summary>
    /// Sets the treaty between two different human factions, both ways (<b>Engine</b>); nothing for a faction that is not human. In the inputs
    /// phase.
    /// </summary>
    public void SetTreaty(int a, int b, FactionTreaty treaty)
    {
        if (a == b || !IsHuman(a) || !IsHuman(b) || Treaty(a, b) == treaty) return;

        var next = new Dictionary<(int, int), FactionTreaty>(_treaties);
        if (treaty == FactionTreaty.Neutral) next.Remove(Pair(a, b));
        else next[Pair(a, b)] = treaty;
        _treaties = next;
        SidesRevision++;
        InvalidateStanding(a, b);
        Changes++;
    }

    /// <summary>
    /// <see cref="DeclareWar"/> between two human factions: their treaty becomes war (<b>Engine</b>).
    /// </summary>
    (float Before, float After, bool Started) DeclareTreatyWar(int a, int b)
    {
        float before = Get(a, b);
        bool started = Treaty(a, b) != FactionTreaty.War;
        SetTreaty(a, b, FactionTreaty.War);
        return (before, Get(a, b), started);
    }

    /// <summary>
    /// The treaty key of a pair: the smaller number first.
    /// </summary>
    static (int, int) Pair(int a, int b) => a < b ? (a, b) : (b, a);

    #endregion
}

/// <summary>
/// The standing between two human factions (<see cref="FactionRelations.Treaty"/>; <b>Engine</b>, the original has one human faction).
/// </summary>
public enum FactionTreaty : byte
{
    /// <summary>
    /// Neither allied nor at war (relation 0).
    /// </summary>
    Neutral,
    /// <summary>
    /// Allies (relation 100).
    /// </summary>
    Allied,
    /// <summary>
    /// At war (relation -100).
    /// </summary>
    War,
}

/// <summary>
/// The event kinds of the relation table's slot 5 (docs/game/factions-squads-towns.md sections 3.4 and 3.5, <b>Observed</b>). The numbers are the
/// game's, the names say what fires each; every other number has no row and changes nothing (the bed put-in passes 9).
/// </summary>
public enum RelationEventKind
{
    /// <summary>
    /// A landed blow on one of the faction's people (-0.05 x, while above -20).
    /// </summary>
    Hit = 1,
    /// <summary>
    /// A blow that leaves the victim down, struck by a character of low threat rating (-2.5 x, while above -50).
    /// </summary>
    KnockoutMinor = 2,
    /// <summary>
    /// A blow that leaves the victim down (-10 x, while above -50).
    /// </summary>
    Knockout = 3,
    /// <summary>
    /// A blow that leaves the victim dead, on top of the knock-out kind (-20 x, while above -100).
    /// </summary>
    KillingBlow = 4,
    /// <summary>
    /// The death of one of the faction's people with a known killer (-20 x, while above -75).
    /// </summary>
    Killed = 5,
    /// <summary>
    /// First aid to an unconscious member (+0.15 x per second, while below +5).
    /// </summary>
    FirstAid = 8,
    /// <summary>
    /// One of the faction's people put in a cage (-10 x, while above -60).
    /// </summary>
    Caged = 12,
}