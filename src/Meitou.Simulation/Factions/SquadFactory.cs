using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Factions;

/// <summary>
/// Which WORLD_EVENT_STATE records hold (the population's own answers them live, <see cref="WorldStates"/>). A <c>world state</c> list entry passes
/// when its state's answer is V0 = 1 (<see cref="Passes"/>; the original's <c>FUN_1409a9a70</c>), so V0 0 asks for a state that does not hold.
/// </summary>
public interface IWorldStates
{
    /// <summary>
    /// Whether the WORLD_EVENT_STATE <paramref name="worldStateId"/> holds.
    /// </summary>
    bool IsTrue(string worldStateId);

    /// <summary>
    /// The answer for a dialogue or campaign targeting this human faction (-1 for a shared world query). Live states use its relations and,
    /// in Clans, its own captures and kills.
    /// </summary>
    bool IsTrue(string worldStateId, int playerFaction) => IsTrue(worldStateId);

    /// <summary>
    /// No state holds (a plan given it); a population given it answers live instead (<see cref="PopulationSystem.States"/>).
    /// </summary>
    public static IWorldStates None { get; } = new NoStates();

    /// <summary>
    /// One <c>world state</c> list entry: the state holds exactly when <paramref name="v0"/> is 1. A record the data lacks passes, as the original
    /// skips it.
    /// </summary>
    public static bool Passes(IWorldStates states, GameDatabase db, string worldStateId, int v0) =>
        Passes(states, db, worldStateId, v0, -1);

    /// <summary>
    /// A dialogue or campaign check for a human faction.
    /// </summary>
    internal static bool Passes(IWorldStates states, GameDatabase db, string worldStateId, int v0, int playerFaction) =>
        db.Find(worldStateId) is not { Type: FcsRecordType.WorldEventState } || states.IsTrue(worldStateId, playerFaction) == (v0 == 1);

    /// <summary>
    /// The states as one human faction sees them, for a squad made for a campaign against it: a shared query is answered for that faction.
    /// The states themselves with no faction (-1).
    /// </summary>
    internal static IWorldStates SeenBy(IWorldStates states, int playerFaction) =>
        playerFaction < 0 ? states : new FactionStates(states, playerFaction);

    /// <summary>
    /// The answer of <see cref="SeenBy"/>. Holds no state of its own, so any thread may ask.
    /// </summary>
    sealed class FactionStates(IWorldStates states, int faction) : IWorldStates
    {
        /// <summary>
        /// The state's answer for the faction.
        /// </summary>
        public bool IsTrue(string worldStateId) => states.IsTrue(worldStateId, faction);

        /// <summary>
        /// The state's answer for the faction asked for, else for this one.
        /// </summary>
        public bool IsTrue(string worldStateId, int playerFaction) => states.IsTrue(worldStateId, playerFaction < 0 ? faction : playerFaction);
    }

    /// <summary>
    /// The answer of <see cref="None"/>: no state holds.
    /// </summary>
    sealed class NoStates : IWorldStates
    {
        /// <summary>
        /// No state holds.
        /// </summary>
        public bool IsTrue(string worldStateId) => false;
    }
}

/// <summary>
/// One character a squad will have: which record, in which role, where relative to the squad position.
/// </summary>
public sealed record MemberPlan(string RecordId, SquadRole Role, int Index, Vector2 Offset, bool IsAnimal, float Age)
{
    /// <summary>
    /// The source template's <c>malnourished</c> flag, kept per member when several templates make one player squad.
    /// </summary>
    public bool Malnourished { get; init; }
}

/// <summary>
/// What a squad template makes, before any character exists: the members in creation order and the squads made recursively for <c>slaves</c>.
/// </summary>
public sealed record SquadPlan(SquadTemplate Template, IReadOnlyList<MemberPlan> Members, IReadOnlyList<SquadPlan> Slaves,
    IReadOnlyList<string> Problems)
{
    /// <summary>
    /// Members of this squad and, recursively, of its slave squads.
    /// </summary>
    public int TotalMembers => Members.Count + Slaves.Sum(s => s.TotalMembers);

    /// <summary>
    /// The plan cut to at most <paramref name="max"/> members (engine API, not in the original; <c>PopulationSystem.SpawnPlatoon</c>'s cap): the
    /// first members in creation order (the leader first), then whole slave squads while they fit. <paramref name="max"/> 0 or less, or a plan
    /// within it, is the plan unchanged.
    /// </summary>
    public SquadPlan Capped(int max)
    {
        if (max <= 0 || TotalMembers <= max) return this;

        var members = Members.Take(max).ToList();
        var slaves = new List<SquadPlan>();
        int total = members.Count;
        foreach (var slave in Slaves)
        {
            if (total + slave.TotalMembers > max) continue;

            slaves.Add(slave);
            total += slave.TotalMembers;
        }

        return this with { Members = members, Slaves = slaves };
    }
}

/// <summary>
/// Squad creation per docs/game/factions-squads-towns.md section 5.1 (<c>createRandomSquad</c>, <b>Observed</b>), as a pure function
/// of the template, the multiplier and a seed: the same inputs give the same plan whatever thread or time it runs at. Randomness comes
/// from the keyed streams (<see cref="Rng"/>), not the C <c>rand()</c> of the original.
/// <list type="bullet">
/// <item>Counts: n = v0 when v1 is 0 or 100 (100 is a sentinel, not a maximum), else a uniform integer in [v0, v1] (v1 below v0 gives v0);
/// then n' = trunc(n x M), at least 1 when n is above 0, M the Squad size multiplier unless the template has <c>dont multiply</c>.</item>
/// <item>Order and roles: the first <c>leader</c> (role 2); <c>num random chars</c> picks from <c>choosefrom list</c> (weighted by v0, 0 counts
/// as 100, entries gated by a world state that does not hold are skipped; role 0, or 2 when there is no leader yet); <c>squad</c> (role 0);
/// <c>squad2</c> (role 1); <c>animals</c> (role 0, the first leads when it is the first member); <c>animals2</c> (role 1); <c>slaves</c> as
/// squads of their own (role 4). The platoon's first member leads, so a shop guard before its animals (the squad's leader is then
/// <see cref="SquadRegistry.Successor"/>'s first non-animal).</item>
/// <item>Layout: member number i (every member so far; the leader is 0) stands at (3 x (i mod 8), 3 x floor(i / 8) + (i mod 2)) from the squad
/// position; animals2 use spacing 5.</item>
/// <item>Not made yet (Unknown or later stages): <c>prisoners</c> (they need cages in the home building), <c>housemates</c> and the squad's AI
/// packages. Unique characters are gated when the squad is made (<c>PopulationSystem.GateUniques</c>), not here, so a plan stays pure.</item>
/// </list>
/// </summary>
public static class SquadFactory
{
    /// <summary>
    /// Whether a record is something a squad is made from: a SQUAD_TEMPLATE or a UNIQUE_SQUAD_TEMPLATE (null: no).
    /// </summary>
    public static bool IsTemplate(GameRecord? record) => record is { Type: FcsRecordType.SquadTemplate or FcsRecordType.UniqueSquadTemplate };

    /// <summary>
    /// The count of one member list entry (section 5.1): the range rule, then the multiplier.
    /// </summary>
    public static int Count(int v0, int v1, float multiplier, bool dontMultiply, ulong roll)
    {
        int n = v0;
        if (v1 != 0 && v1 != 100) n = v1 < v0 ? v0 : Math.Clamp(v0 + (int)(Rng.Float(roll) * (v1 - v0 + 1)), v0, v1);
        return Scaled(n, multiplier, dontMultiply);
    }

    /// <summary>
    /// The most <see cref="Count"/> gives for a member list entry: the top of its range, then the multiplier.
    /// </summary>
    public static int Most(int v0, int v1, float multiplier, bool dontMultiply) =>
        Scaled(v1 != 0 && v1 != 100 && v1 > v0 ? v1 : v0, multiplier, dontMultiply);

    /// <summary>
    /// The fewest and most <see cref="Count"/> gives for a member list entry with no squad size multiplier.
    /// </summary>
    public static (int Least, int Most) MemberRange(RecordLink entry) => (entry.V0, Most(entry.V0, entry.V1, 1, dontMultiply: true));

    /// <summary>
    /// How many squads one <c>housemates</c> entry makes (<c>FUN_14057f820</c>): v0, or an integer in [v0, v1] when v1 is above v0.
    /// </summary>
    public static (int Least, int Most) HousemateRange(RecordLink mate) =>
        mate.V1 > 0 && mate.V1 > mate.V0 ? (mate.V0, mate.V1) : (mate.V0, mate.V0);

    /// <summary>
    /// A member list entry's count under the squad size multiplier (section 5.1): times it, at least 1, unless the template opts out.
    /// </summary>
    static int Scaled(int n, float multiplier, bool dontMultiply) =>
        n > 0 && !dontMultiply && multiplier != 1 ? Math.Max((int)(n * multiplier), 1) : n;

    /// <summary>
    /// One animal's rolled age from a squad template's <c>animals</c> / <c>animals2</c> entry (<paramref name="agePercent"/>, <c>v2</c>) and
    /// <c>animal age random</c>.
    /// </summary>
    public static float AnimalAge(SquadTemplate template, int agePercent, ulong roll) =>
        Math.Max(0, Rng.Float(roll) * template.AnimalAgeRandom - 0.1f + agePercent / 100f);

    /// <summary>
    /// Offset of member number <paramref name="i"/> from the squad position.
    /// </summary>
    public static Vector2 Offset(int i, float spacing = 3) => new(spacing * (i % 8), spacing * (i / 8) + (i % 2));

    /// <summary>
    /// The members a squad template spawns with (their records, roles, offsets and ages) and its slave squads' plans, with the problems met; the
    /// draws come from <paramref name="seed"/> and <paramref name="key"/> in member order.
    /// </summary>
    public static SquadPlan Plan(
        GameDatabase db, SquadTemplate template, float multiplier, ulong seed, ulong key, IWorldStates? states = null, bool checkWorldState = true)
    {
        states ??= IWorldStates.None;
        var members = new List<MemberPlan>();
        var problems = new List<string>();
        ulong counter = 0;
        ulong Next() => Rng.Hash(seed, key, RngPurpose.Spawn, counter++);
        bool haveLeader = false;

        void Add(string recordId, SquadRole role, bool animal, float age, float spacing)
        {
            if (role == SquadRole.Leader) haveLeader = true;
            int i = members.Count;
            members.Add(new MemberPlan(recordId, role, i, Offset(i, spacing), animal, age) { Malnourished = template.Malnourished });
        }

        bool Gated(string recordId) => SquadFactory.Gated(db, states, recordId);

        // The squad itself can be gated by its own world state (section 4: the AND gate for the spawn); not a slave squad made by its owner's
        // recursion (FUN_140583a10 never tests it).
        if (checkWorldState && template.WorldState.Any(w => !IWorldStates.Passes(states, db, w.Id, w.V0)))
        {
            problems.Add($"squad '{template.Name}' is gated by a world state that does not hold");
            return new SquadPlan(template, [], [], problems);
        }

        if (template.Leader is { } leader)
        {
            if (db.Find(leader.Id) is not null) Add(leader.Id, SquadRole.Leader, false, 1, 3);
            else problems.Add($"Missing squad leader data reference for squad '{template.Name}'");
        }

        // choosefrom list: N weighted picks.
        int pickMin = template.NumRandomChars, pickMax = template.NumRandomCharsMax;
        int picks = pickMin >= pickMax ? pickMin : pickMin + (int)(Rng.Float(Next()) * (pickMax - pickMin + 1));
        for (int p = 0; p < picks && template.ChooseFrom.Count > 0; p++)
        {
            var chosen = WeightedPick(template.ChooseFrom, Gated, Next);
            if (chosen is null) break;
            Add(chosen, haveLeader ? SquadRole.Squad1 : SquadRole.Leader, false, 1, 3);
        }

        void Group(IReadOnlyList<RecordLink> list, SquadRole role, bool animals, float spacing, string what)
        {
            foreach (var entry in list)
            {
                var record = db.Find(entry.Id);
                if (record is null)
                {
                    problems.Add($"Missing squad {what} data reference ({entry.Id}) for squad '{template.Name}'");
                    continue;
                }
                int n = Count(entry.V0, entry.V1, multiplier, template.DontMultiply, Next());
                for (int k = 0; k < n; k++)
                {
                    float age = animals ? AnimalAge(template, entry.V2, Next()) : 1;
                    // The platoon's first member leads: an animal only when nothing was made before it.
                    var memberRole = animals && members.Count == 0 && role == SquadRole.Squad1 ? SquadRole.Leader : role;
                    Add(entry.Id, memberRole, animals, age, spacing);
                }
            }
        }

        Group(template.Squad, SquadRole.Squad1, false, 3, "squad");
        Group(template.Squad2, SquadRole.Squad2, false, 3, "squad2");
        Group(template.Animals, SquadRole.Squad1, true, 3, "animals");
        Group(template.Animals2, SquadRole.Squad2, true, 5, "animals2");

        var slaves = SlavePlans(db, template, multiplier, seed, key, states, problems);
        return new SquadPlan(template, members, slaves, problems);
    }

    /// <summary>
    /// Whether CHARACTER record <paramref name="recordId"/> has a world state that does not hold, which keeps it out of the weighted picks.
    /// </summary>
    internal static bool Gated(GameDatabase db, IWorldStates states, string recordId) =>
        db.Find(recordId) is { } r
            && r.GetReferences("world state").Any(w => !IWorldStates.Passes(states, db, w.TargetStringId, w.Values.Value0));

    /// <summary>
    /// The plans of a squad's slave squads, each keyed by its number; a missing or non-squad record is a problem.
    /// </summary>
    static List<SquadPlan> SlavePlans(
        GameDatabase db, SquadTemplate template, float multiplier, ulong seed, ulong key, IWorldStates states, List<string> problems)
    {
        var slaves = new List<SquadPlan>();
        foreach (var slave in template.Slaves)
        {
            if (db.Find(slave.Id) is not { } record || !IsTemplate(record))
            {
                problems.Add($"Missing squad slaves data reference ({slave.Id}) for squad '{template.Name}'");
                continue;
            }
            slaves.Add(Plan(db, SquadTemplate.From(record), multiplier, seed, Rng.Mix(key ^ (ulong)slaves.Count + SeedSalts.SlaveSquad), states,
                checkWorldState: false));
        }
        return slaves;
    }

    /// <summary>
    /// The expected size of a squad (section 6.1, <c>FUN_1408fe0f0</c>, Observed), what the pool budgets count: 1 for a leader, plus for every
    /// <c>squad</c>, <c>squad2</c>, <c>animals</c>, <c>animals2</c> entry v0 when v1 is 0 or the sentinel 100 (not scaled), else (v0 + v1) / 2
    /// (integer) times the squad size multiplier when that is below 1, at least 1; entries with v0 and v1 both &lt;= 0 are skipped.
    /// </summary>
    public static int ExpectedSize(SquadTemplate template, float multiplier)
    {
        int n = template.Leader is not null ? 1 : 0;
        foreach (var list in (IReadOnlyList<RecordLink>[])[template.Squad, template.Squad2, template.Animals, template.Animals2])
            foreach (var e in list)
            {
                if (e.V0 <= 0 && e.V1 <= 0) continue;
                if (e.V1 is 0 or 100) n += e.V0;
                else n += Math.Max(1, (int)((e.V0 + e.V1) / 2 * (multiplier < 1 ? multiplier : 1)));
            }
        return n;
    }

    /// <summary>
    /// A platoon's size (<c>+0xa4</c>), the one place to read it: its template's expected size, at least 1, which <c>FUN_1407ed0f0</c> sets for a
    /// new platoon and a save's alike (nothing else writes it, <b>Verified</b>); never the members it has left. 1 without a template.
    /// </summary>
    internal static int PlatoonSize(SquadTemplate? template, float multiplier) =>
        template is null ? 1 : Math.Max(1, ExpectedSize(template, multiplier));

    /// <summary>
    /// An entry's weight in <see cref="WeightedPick"/>: v0, 0 counting as 100.
    /// </summary>
    public static int PickWeight(RecordLink entry) => entry.V0 == 0 ? 100 : entry.V0;

    /// <summary>
    /// The generic weighted pick (section 6.1): weight v0 with 0 meaning 100, gated entries and non-positive weights skipped; a single candidate
    /// needs no roll.
    /// </summary>
    public static string? WeightedPick(IReadOnlyList<RecordLink> list, Func<string, bool> gated, Func<ulong> nextRoll)
    {
        var candidates = new List<(string Id, int Weight)>();
        foreach (var e in list)
        {
            int w = PickWeight(e);
            if (w > 0 && !gated(e.Id)) candidates.Add((e.Id, w));
        }
        if (candidates.Count == 0) return null;
        if (candidates.Count == 1) return candidates[0].Id;
        long total = candidates.Sum(c => (long)c.Weight);
        long pick = (long)(Rng.Float(nextRoll()) * total);
        foreach (var c in candidates)
        {
            if (pick < c.Weight) return c.Id;
            pick -= c.Weight;
        }
        return candidates[^1].Id;
    }
}
