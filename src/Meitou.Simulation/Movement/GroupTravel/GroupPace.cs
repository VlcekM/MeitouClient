using System.Numerics;
using Meitou.Simulation.Combat;

namespace Meitou.Simulation.Movement.GroupTravel;

/// <summary>
/// The pace of a <see cref="RouteGroup"/> in <see cref="SpeedMode.Group"/>, each member by the gap to the one behind it along the route. The last
/// goes at full speed. One that catches up (from the start, and once the gap is over <see cref="GroupTravelRules.SlowFromMetres"/>) goes slower than
/// the one behind aims for, more the bigger the gap. One that stays together (once the gap is under <see cref="GroupTravelRules.SlowUntilMetres"/>)
/// goes at the slowest member's top speed. Worked out once a tick before the characters move, and only read while they do.
/// </summary>
sealed class GroupPace
{
    /// <summary>
    /// World units in a metre.
    /// </summary>
    const float Metre = 10;

    /// <summary>
    /// How much slower a whole group goes than the slowest member of the other groups of its order that are behind it.
    /// </summary>
    const float GroupSlower = 0.95f;

    /// <summary>
    /// Searches for a way on that failed in a row before a member counts as stuck and the others stop waiting for it.
    /// </summary>
    const int StuckRepaths = 3;

    /// <summary>
    /// This tick's speed caps, by character slot.
    /// </summary>
    readonly Dictionary<int, float> _caps = [];

    /// <summary>
    /// Scratch set of squads already paced this tick.
    /// </summary>
    readonly HashSet<List<RouteGroup>> _seenSquads = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Scratch list of one squad's groups ordered by remaining distance.
    /// </summary>
    readonly List<(float Left, RouteGroup Group)> _squadGroups = [];

    /// <summary>
    /// Works out this tick's caps.
    /// </summary>
    public void Gather(World world, IReadOnlyList<RouteGroup> groups)
    {
        _caps.Clear();
        if (!world.GroupTravel.WaitsForSlow || !GroupRoutes.Shares(world) || groups.Count == 0) return;

        _seenSquads.Clear();
        foreach (var group in groups)
            if (_seenSquads.Add(group.Squad)) PaceSquad(world, group.Squad);
    }

    /// <summary>
    /// The most a character in <see cref="SpeedMode.Group"/> may run at; null: its pace is not set here.
    /// </summary>
    public float? Of(int slot, CharacterCold cold) => cold.RunSpeed == SpeedMode.Group && _caps.TryGetValue(slot, out float cap) ? cap : null;

    /// <summary>
    /// The groups of one move order, from the one with the most way left: none goes faster than the one behind it can catch up with, so a slow
    /// member that started too far back to share the others' route is still waited for.
    /// </summary>
    void PaceSquad(World world, List<RouteGroup> squad)
    {
        _squadGroups.Clear();
        int members = 0;
        foreach (var group in squad)
        {
            LineUp(world, group);
            if (group.Line.Count == 0) continue;

            members += group.Line.Count;
            int last = group.Line[0].Slot;
            float left = group.Way is { } shared
                ? SharedWay.Length(shared.Points) - group.Line[0].Along + Vector3.Distance(shared.Points[^1] with { Y = 0 }, group.Goal)
                : Vector3.Distance(world.Characters.Next[last].Position with { Y = 0 }, group.Goal);
            _squadGroups.Add((left, group));
        }

        // Alone there is nobody to keep to.
        if (members < 2) return;

        _squadGroups.Sort((a, b) => b.Left.CompareTo(a.Left));
        float most = float.MaxValue;
        foreach (var (_, group) in _squadGroups)
        {
            Pace(world.GroupTravel, group, most);
            most = MathF.Min(most, SlowestTop(group.Line) * GroupSlower);
        }
    }

    /// <summary>
    /// The lowest top speed among a group's paced members.
    /// </summary>
    static float SlowestTop(List<(float Along, int Slot, float Top, RouteMember Member)> line)
    {
        float slowest = line[0].Top;
        for (int i = 1; i < line.Count; i++)
            if (line[i].Top < slowest) slowest = line[i].Top;

        return slowest;
    }

    /// <summary>
    /// The members that keep the pace, from the last to the first.
    /// </summary>
    static void LineUp(World world, RouteGroup group)
    {
        var line = group.Line;
        line.Clear();
        foreach (var m in group.Members)
        {
            if (!GroupRoutes.Active(world, m, out int slot)) continue;

            var cold = world.Characters.Cold(slot)!;
            ref readonly var hot = ref world.Characters.Next[slot];
            if (!KeepsPace(cold, hot)) continue;

            if (group.Way is { } shared)
            {
                m.Along = shared.Along(hot.Position, m.AlongVersion == shared.Version ? m.Along : null);
                m.AlongVersion = shared.Version;
            }
            line.Add((m.Along, slot, hot.MaxSpeed, m));
        }

        line.Sort((a, b) => a.Along != b.Along ? a.Along.CompareTo(b.Along) : a.Slot.CompareTo(b.Slot));
    }

    /// <summary>
    /// Whether the others wait for a member: not for one in another speed mode, fighting, down, carried or stuck.
    /// </summary>
    static bool KeepsPace(CharacterCold cold, in CharacterHot hot) =>
        cold.RunSpeed == SpeedMode.Group && !cold.InCombat && cold.Medical is not { Incapacitated: true } && cold.CarriedBy.IsNone && hot.MaxSpeed > 0
        && cold.BlockedRepaths < StuckRepaths;

    /// <summary>
    /// Sets the pace of one group, nobody faster than <paramref name="most"/>.
    /// </summary>
    void Pace(GroupTravelRules rules, RouteGroup group, float most)
    {
        var line = group.Line;
        float slowest = SlowestTop(line), behind = 0;
        for (int i = 0; i < line.Count; i++)
        {
            var (along, slot, top, m) = line[i];
            float aim = top;
            if (i > 0)
            {
                float gap = along - line[i - 1].Along;
                if (gap > rules.SlowFromMetres * Metre) m.Together = false;
                else if (gap < rules.SlowUntilMetres * Metre) m.Together = true;

                aim = m.Together ? slowest : MathF.Min(top, Slowed(rules, behind, slowest, gap / Metre));
            }

            _caps[slot] = behind = MathF.Min(aim, most);
        }
    }

    /// <summary>
    /// The speed at a gap of <paramref name="metres"/>: from 1% under <paramref name="behind"/>, the speed of the one behind, evenly down to the
    /// lowest one at the gap of the most slowdown.
    /// </summary>
    static float Slowed(GroupTravelRules rules, float behind, float slowest, float metres)
    {
        float most = rules.MostSlowdownPercent / 100f, lowest = slowest * (1 - most);
        if (behind <= lowest) return lowest;

        float first = most > 0.01f ? 0.01f / most : 1;
        float part = Math.Clamp(first + (1 - first) * metres / rules.MostSlowdownMetres, 0, 1);
        return float.Lerp(behind, lowest, part);
    }
}
