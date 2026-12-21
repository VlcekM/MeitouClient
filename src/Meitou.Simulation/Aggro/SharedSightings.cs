using Meitou.Simulation.Factions;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Aggro;

/// <summary>
/// The squads' shared sightings: the original's <c>GroupSense</c> (made by the squad's constructor <c>FUN_140500500</c> only for a faction with the
/// player flag, <c>+0x250</c>; <b>Verified</b> by decompile, docs/game/perception.md "Senses"). A member's look adds everyone it sees to its squad's
/// seen set with a count of 2, and every member counts a character in that set as seen within twice its own range, before the place test and the
/// ray (<see cref="AggroSystem"/>'s look). The looks read the sets as the last serial commit left them; only <see cref="Pass"/> and
/// <see cref="Saw"/> write them, in serial phases.
/// </summary>
sealed class SharedSightings
{
    /// <summary>
    /// The count a sighting sets (slot 2 <c>FUN_1405067a0</c>, <b>Verified</b>).
    /// </summary>
    const int Fresh = 2;

    /// <summary>
    /// One squad's sets: the seen characters with their counts, and the members whose look has aged it (slot 4's set, <c>+0x58</c>).
    /// </summary>
    sealed class Group
    {
        /// <summary>
        /// The seen set (<c>+0x8</c>): each character with the looks it has left.
        /// </summary>
        public readonly Dictionary<CharacterId, int> Seen = [];

        /// <summary>
        /// The members that ran a look since the set was made; never emptied, so once a member leaves the count never matches again and nothing
    /// ages (<b>Verified</b> in the running original 1.0.65, harness: a 10-member player squad's set kept 10 after one was destroyed, and its
    /// seen set grew from 22 to 35 in 12 s).
        /// </summary>
        public readonly HashSet<CharacterId> Passed = [];
    }

    /// <summary>
    /// The groups by squad id.
    /// </summary>
    readonly Dictionary<int, Group> _groups = [];

    /// <summary>
    /// Reusable scratch key list for <see cref="Age"/> so aging seen counts never allocates a key array.
    /// </summary>
    readonly List<CharacterId> _ageScratch = [];

    /// <summary>
    /// Whether <paramref name="squad"/> shares its sightings: a squad of the player's faction.
    /// </summary>
    public static bool Shares(World world, Squad? squad) => squad is not null && world.Players.IsPlayed(squad.Faction);

    /// <summary>
    /// Whether <paramref name="target"/> is in the squad's seen set at a member's look: in it and not dropped by the ageing that look runs first
    /// (<paramref name="ages"/>, <see cref="Ages"/>). A pure read.
    /// </summary>
    public bool Holds(Squad squad, CharacterId target, bool ages) =>
        _groups.TryGetValue(squad.Id, out var g) && g.Seen.TryGetValue(target, out int left) && left - (ages ? 1 : 0) >= 1;

    /// <summary>
    /// Whether a member's look ages the squad's set (<see cref="Pass"/>): it exists and its passed set's size equals the squad's living members. A
    /// pure read.
    /// </summary>
    public bool Ages(World world, Squad squad) => _groups.TryGetValue(squad.Id, out var g) && Ages(world, g, squad);

    /// <summary>
    /// The characters of the squad's seen set at a member's look (<see cref="Holds"/>), in slot order: the original adds them all to the look's
    /// gather (<c>FUN_140860900</c>). A pure read.
    /// </summary>
    public void Gather(Squad squad, bool ages, List<CharacterId> into)
    {
        into.Clear();
        if (!_groups.TryGetValue(squad.Id, out var g)) return;

        foreach (var (id, left) in g.Seen)
            if (left - (ages ? 1 : 0) >= 1) into.Add(id);

        into.Sort((a, b) => a.Slot.CompareTo(b.Slot));
    }

    /// <summary>
    /// A member's look (<c>FUN_14085a070</c> calls slot 4 <c>FUN_140853c90</c> before it senses, <b>Verified</b>): once the passed set's size
    /// equals the squad's member count (<see cref="Ages"/>), every count drops by one and a character left with none leaves the set; the member
    /// joins the passed set. Then each character the look saw is set to <see cref="Fresh"/> (<c>FUN_1408593d0</c>, slot 2). Serial phases only.
    /// </summary>
    public void Pass(World world, Squad squad, CharacterId looker, IReadOnlyList<CharacterId> seen)
    {
        if (!_groups.TryGetValue(squad.Id, out var g)) _groups[squad.Id] = g = new Group();

        if (Ages(world, g, squad)) Age(g);
        g.Passed.Add(looker);
        foreach (var id in seen) g.Seen[id] = Fresh;
    }

    /// <summary>
    /// The forced sense (<c>FUN_140858f40</c>, <b>Verified</b>): the target goes in the looker's squad's seen set as a sighting does. Serial
    /// phases only.
    /// </summary>
    public void Saw(Squad squad, CharacterId target)
    {
        if (!_groups.TryGetValue(squad.Id, out var g)) _groups[squad.Id] = g = new Group();

        g.Seen[target] = Fresh;
    }

    /// <summary>
    /// Drops the groups of squads that are gone or no longer the player's. Serial phases only.
    /// </summary>
    public void Prune(World world)
    {
        // Removing while enumerating is allowed for a Dictionary (no allocation each tick).
        foreach (int id in _groups.Keys)
            if (!Shares(world, world.Squads.Find(id))) _groups.Remove(id);
    }

    /// <summary>
    /// Hashes the groups in squad order, each seen set in slot order.
    /// </summary>
    public void Hash(ref StateHasher hasher)
    {
        if (_groups.Count == 0) return;

        hasher.Add(_groups.Count);
        foreach (var (id, g) in _groups.OrderBy(p => p.Key))
        {
            hasher.Add(id);
            hasher.Add(g.Passed.Count);
            foreach (var (who, left) in g.Seen.OrderBy(p => p.Key.Slot).ThenBy(p => p.Key.Generation))
            {
                hasher.Add(who.Slot);
                hasher.Add(who.Generation);
                hasher.Add(left);
            }
        }
    }

    /// <summary>
    /// Slot 4's test: the passed set's size, before the member joins it, equals the squad's member count (<c>ActivePlatoon +0x58</c>). A death
    /// takes the corpse out of the original's squad (<b>Verified</b> in the running original, harness: a 12-member player squad counted 11 once
    /// one was killed, the corpse in a platoon of its own, and its seen set stopped ageing); Meitou keeps the corpse among the members, so the
    /// dead are not counted.
    /// </summary>
    static bool Ages(World world, Group g, Squad squad)
    {
        int living = 0;
        foreach (var m in squad.Members)
            if (world.Characters.Cold(m.Slot)?.Medical?.Dead != true) living++;

        return g.Passed.Count == living;
    }

    /// <summary>
    /// Every count drops by one; a character left with none leaves the seen set.
    /// </summary>
    void Age(Group g)
    {
        if (g.Seen.Count == 0) return;

        _ageScratch.Clear();
        foreach (var id in g.Seen.Keys) _ageScratch.Add(id);
        for (int i = 0; i < _ageScratch.Count; i++)
        {
            var id = _ageScratch[i];
            int left = g.Seen[id] - 1;
            if (left < 1) g.Seen.Remove(id);
            else g.Seen[id] = left;
        }
    }
}
