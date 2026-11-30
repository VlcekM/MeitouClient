using System.Numerics;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Locks;

/// <summary>
/// The <c>gates</c> mode of <c>meitou-tools probe</c>: every squad guarding a gate near the leader, every interval ticks: the gate, its leaf, the
/// way its guards face (the door's outer marker's) against the way away from the town's centre, its posts, and each member's place, facing,
/// goal, held post and how far it stands from it (#1775: gate guards clumped in fours, missing or facing the wrong way).
/// </summary>
static class GateProbe
{
    /// <summary>
    /// The gate squads within <paramref name="radius"/> of the leader, <paramref name="rounds"/> times, <paramref name="interval"/> ticks apart.
    /// </summary>
    public static void Run(ProbeWorld probe, float radius, int rounds, int interval)
    {
        for (int round = 0; round < rounds; round++)
        {
            probe.Tick(interval);
            Console.WriteLine($"tick {probe.World.Tick}");
            foreach (var squad in probe.World.Squads.All)
            {
                if (squad.Ai?.Gate is not { } gate) continue;
                if (Vector2.Distance(Flat(gate.Door), Flat(probe.LeaderPosition)) > radius) continue;

                PrintGate(probe, squad, gate);
            }
        }
    }

    /// <summary>
    /// One gate squad: the gate's line, then a line per member.
    /// </summary>
    static void PrintGate(ProbeWorld probe, Squad squad, GatePost gate)
    {
        var town = squad.Ai!.HomeTown;
        var centre = town.Site >= 0 ? probe.World.SystemOf<AiSystem>()?.Data.Sites[town.Site].Position : null;
        string away = centre is { } c ? $"{Vector2.Dot(gate.Out, Flat(gate.Door) - new Vector2(c.X, c.Z)) > 0}" : "-";
        Console.WriteLine($"  squad {squad.Id} {squad.Name} gate={gate.Building.Key} door={Fmt(gate.Door)} out={gate.Out:F2} awayFromTown={away} "
            + $"inside={gate.Inside} free={squad.Ai.GatePostsFree}");
        for (int i = 0; i < gate.Posts.Count; i++) Console.WriteLine($"    post {i} {Fmt(gate.Posts[i].Position)} yaw={Deg(gate.Posts[i].Yaw)}");

        var t = probe.Characters;
        foreach (var m in squad.Members)
        {
            if (!t.TryResolveNext(m, out int s) || t.Cold(s)?.Ai is not { } mind) continue;

            var at = t.Next[s].Position;
            string held = mind.GatePost is { } p ? $"{p.Index} gap={Vector2.Distance(Flat(at), Flat(gate.Posts[p.Index].Position)):F0}" : "-";
            Console.WriteLine($"    {probe.Who(s)} yaw={Deg(t.Next[s].Yaw)} goal={mind.Goal?.Task.Type} step={mind.Step} post={held} "
                + $"townPost={(mind.TownPost is { } tp ? Fmt(tp.Spot.Position) : "-")}");
        }
    }

    /// <summary>
    /// A point on the ground plane (X, Z).
    /// </summary>
    static Vector2 Flat(Vector3 p) => new(p.X, p.Z);

    /// <summary>
    /// A point rounded to whole units.
    /// </summary>
    static string Fmt(Vector3 p) => $"<{p.X:F0}, {p.Y:F0}, {p.Z:F0}>";

    /// <summary>
    /// A yaw in whole degrees.
    /// </summary>
    static string Deg(float yaw) => $"{yaw * 180 / MathF.PI:F0}";
}
