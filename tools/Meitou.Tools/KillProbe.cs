using System.Numerics;
using System.Reflection;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Items;
using Meitou.Simulation.Kidnap;
using Meitou.Simulation.Locks;

/// <summary>
/// The <c>kill</c> mode of <c>meitou-tools probe</c>: the clock is set to midday, the leader caged, every town's kill timer held due; each round the cage owner's
/// people near the cage with goal 135 Kill random prisoner (their plan step, weapon and fists) and the Kill jobs on the leader with their blows
/// (docs/game/ai-tasks.md, 135; an unarmed captor draws its fists through row 6). With <c>unarm</c> those people's weapons are taken first.
/// </summary>
static class KillProbe
{
    /// <summary>
    /// How far from the cage its owner's people are listed and, with <c>unarm</c>, disarmed.
    /// </summary>
    const float Reach = 600;

    /// <summary>
    /// Cages the leader in <paramref name="cage"/>, disarms the cage owner's people near it when <paramref name="unarm"/>, then prints
    /// <paramref name="rounds"/> rounds <paramref name="interval"/> ticks apart.
    /// </summary>
    public static void Run(ProbeWorld probe, string cage, int rounds, int interval, bool unarm)
    {
        var world = probe.World;
        int leader = world.Squads.Find(world.Player.Squad)!.Leader.Slot;
        if (world.Fixtures.Find(cage) is not { } fixture)
        {
            Console.WriteLine($"no fixture {cage}");
            return;
        }

        bool caged = world.Fixtures.Imprison(world, probe.Characters.IdOf(leader), fixture);
        Console.WriteLine($"imprison={caged} {fixture.Id} owner={probe.Faction(fixture.Owner)} at {fixture.Position:F1}");
        // Midday, so the bed goal (23 to 7 h in the cannibal packages) does not outrank 135.
        double was = world.GameHours;
        world.GameHours = Math.Floor(was / 24) * 24 + (was % 24 < 12 ? 12 : 36);
        Console.WriteLine($"clock {was:F2} -> {world.GameHours:F2} h");

        var people = Owners(probe, fixture);
        if (unarm) Unarm(probe, people);

        var captives = world.SystemOf<CaptiveSystem>()!;
        for (int round = 0; round < rounds; round++)
        {
            HoldDue(captives);
            probe.Tick(interval);
            PrintRound(probe, captives, people, leader);
            probe.PrintMessages();
        }
    }

    /// <summary>
    /// The living people of the cage's owner faction within <see cref="Reach"/> of it.
    /// </summary>
    static List<int> Owners(ProbeWorld probe, Fixture fixture) =>
        [.. probe.Near(fixture.Position, Reach).Where(i => probe.Characters.Cold(i) is { IsPlayer: false, Fighter.IsAnimal: false } c
            && c.Faction == fixture.Owner)];

    /// <summary>
    /// Takes every WEAPON item (worn, packed or in the worn backpack) from each of <paramref name="people"/>, rebuilding the fighter.
    /// </summary>
    static void Unarm(ProbeWorld probe, List<int> people)
    {
        var assembly = new CharacterAssembly(probe.Data);
        int taken = 0;
        foreach (int i in people)
        {
            var c = probe.Characters.Cold(i)!;
            if (c.Inventory is not { } inv) continue;

            taken += inv.Items.RemoveAll(IsWeapon) + (inv.Backpack?.Contents?.Items.RemoveAll(IsWeapon) ?? 0);
            assembly.RefreshEquipment(c);
        }

        Console.WriteLine($"unarmed {people.Count} people, {taken} weapons taken");
    }

    /// <summary>
    /// Whether <paramref name="item"/> is a WEAPON item.
    /// </summary>
    static bool IsWeapon(ItemInstance item) => item.Type == FcsRecordType.Weapon;

    /// <summary>
    /// Sets every town's kill timer to hour 0 (the system's private map, by reflection), so the 135 desire finds the kill due.
    /// </summary>
    static void HoldDue(CaptiveSystem captives)
    {
        var field = typeof(CaptiveSystem).GetField("_killAt", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var timers = (SortedDictionary<int, double>)field.GetValue(captives)!;
        foreach (int site in timers.Keys.ToList()) timers[site] = 0;
    }

    /// <summary>
    /// One round: the leader's state, the people whose goal is 135 with their step and hand, and the Kill jobs on the leader.
    /// </summary>
    static void PrintRound(ProbeWorld probe, CaptiveSystem captives, List<int> people, int leader)
    {
        var t = probe.Characters;
        var lc = t.Cold(leader)!;
        Console.WriteLine($"tick {probe.World.Tick} leader imprisoned={lc.IsImprisoned} dead={lc.Medical?.Dead} down={lc.Medical?.Incapacitated} "
            + $"people={people.Count} goals=[{Goals(probe, people)}]");

        foreach (int i in people)
        {
            var c = t.Cold(i)!;
            if (c.Ai?.Goal?.Task.Type != TaskType.KillARandomCageOccupant) continue;
            Console.WriteLine($"  135 {probe.Who(i)} step={c.Ai.Step} {Hand(c)}");
        }

        foreach (var j in captives.Jobs.Where(j => j.Kind == CaptiveJobKind.Kill))
        {
            if (!t.TryResolveNext(j.Worker, out int w)) continue;
            float gap = Vector3.Distance(t.Next[w].Position, t.Next[leader].Position);
            Console.WriteLine($"  job Kill {j.Phase} by {probe.Who(w)} gap={gap:F0} blows={j.Blows} {Hand(t.Cold(w)!)}");
        }
    }

    /// <summary>
    /// How many of <paramref name="people"/> have each goal, most first.
    /// </summary>
    static string Goals(ProbeWorld probe, List<int> people) => string.Join(", ", people
        .GroupBy(i => probe.Characters.Cold(i)!.Ai?.Goal?.Task.Type.ToString() ?? "none")
        .OrderByDescending(g => g.Count())
        .Select(g => $"{g.Key} {g.Count()}"));

    /// <summary>
    /// A character's hand: unarmed or not, the drawn weapon kind and the fists flag.
    /// </summary>
    static string Hand(CharacterCold c) => $"unarmed={c.Fighter?.Unarmed} drawn={c.DrawnWeapon} fists={c.FistsDrawn}";
}
