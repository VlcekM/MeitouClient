using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Population;

/// <summary>
/// The <c>cycle</c> mode of <c>meitou-tools probe</c>: a loaded squad is taken out of the world at once (as its unload timer running out does),
/// game hours pass, optionally with the player's squad sent away and back, and the squad comes back in: its stand-in's place against its anchor
/// (a gap is a stand-in that counts as travelled) and every member's place each tick round its return (#2024: town residents back under the
/// floor they sat on).
/// </summary>
static class CycleProbe
{
    /// <summary>
    /// Ticks the player's squad stays away (when sent) before the hours pass.
    /// </summary>
    const int AwayTicks = 300;

    /// <summary>
    /// The most ticks waited for the squad to come back in.
    /// </summary>
    const int ReturnLimit = 3000;

    /// <summary>
    /// The ticks after the return at which the members are printed (each of the first ones, then further apart).
    /// </summary>
    static readonly int[] Marks = [0, 1, 2, 3, 5, 10, 20, 50, 100, 200, 500, 1000, 2000];

    /// <summary>
    /// Cycles the loaded squad named <paramref name="name"/>: out of the world, <paramref name="hours"/> game hours on (the player's squad
    /// <paramref name="away"/> units along X meanwhile when not 0), back in, watched for <paramref name="watch"/> ticks.
    /// </summary>
    public static void Run(ProbeWorld probe, string name, double hours, float away, int watch)
    {
        var world = probe.World;
        probe.Tick(1);
        if (Find(world, name) is not var (squad, platoon))
        {
            Console.WriteLine($"no loaded squad with a platoon named '{name}'");
            return;
        }

        PrintMembers(probe, squad, "before");
        Unload(probe, platoon);
        var home = probe.LeaderPosition;
        if (away != 0) SendAway(probe, home, away);

        world.GameHours += hours;
        if (away != 0) Send(world, home);
        if (!AwaitReturn(probe, platoon)) return;

        Watch(probe, platoon, watch);
    }

    /// <summary>
    /// The loaded squad named so (its own name or its platoon's save name) and its platoon; null when there is none.
    /// </summary>
    static (Squad Squad, Platoon Platoon)? Find(World world, string name)
    {
        foreach (var p in world.Platoons.All)
        {
            if (p.State != PlatoonState.Loaded || world.Squads.Find(p.SquadId) is not { } squad) continue;
            if (squad.Name == name || p.Saved?.Name == name) return (squad, p);
        }

        return null;
    }

    /// <summary>
    /// Takes the platoon's squad out of the world (<see cref="PopulationSystem.ForceUnload"/>) and prints its stand-in.
    /// </summary>
    static void Unload(ProbeWorld probe, Platoon platoon)
    {
        bool done = probe.World.SystemOf<PopulationSystem>()?.ForceUnload(probe.World, platoon) ?? false;
        Console.WriteLine(done ? "unloaded" : "not unloaded");
        PrintStandIn(probe.World, platoon);
    }

    /// <summary>
    /// The player's squad <paramref name="away"/> units along X from <paramref name="home"/> for <see cref="AwayTicks"/> ticks.
    /// </summary>
    static void SendAway(ProbeWorld probe, Vector3 home, float away)
    {
        var to = home + new Vector3(away, 0, 0);
        to.Y = probe.World.Walkability.TerrainHeight(to.X, to.Z);
        Send(probe.World, to);
        probe.Tick(AwayTicks);
        Console.WriteLine($"away at {to:F0}");
        PrintStandIn(probe.World, null);
    }

    /// <summary>
    /// Puts the player's squad at <paramref name="to"/> with the camera focus.
    /// </summary>
    static void Send(World world, Vector3 to)
    {
        var mine = world.Squads.Find(world.Player.Squad)!;
        world.Commands.Enqueue(new DebugTeleport([.. mine.Members], to) { Tick = world.Tick });
        world.Commands.Enqueue(new FocusCommand(to) { Tick = world.Tick });
    }

    /// <summary>
    /// Ticks one at a time until the platoon's squad is back in the world (printing the stand-in as its state changes); false (said so) when it
    /// is not within <see cref="ReturnLimit"/> ticks.
    /// </summary>
    static bool AwaitReturn(ProbeWorld probe, Platoon platoon)
    {
        var state = platoon.State;
        for (int k = 0; k < ReturnLimit; k++)
        {
            if (platoon.State == PlatoonState.Loaded) return true;

            if (platoon.State != state) PrintStandIn(probe.World, platoon);
            state = platoon.State;
            probe.Tick(1);
        }

        Console.WriteLine($"not back within {ReturnLimit} ticks");
        PrintStandIn(probe.World, platoon);
        return false;
    }

    /// <summary>
    /// The squad's members at each of <see cref="Marks"/> up to <paramref name="watch"/> ticks after its return.
    /// </summary>
    static void Watch(ProbeWorld probe, Platoon platoon, int watch)
    {
        int done = 0;
        foreach (int mark in Marks)
        {
            if (mark > watch) break;

            probe.Tick(mark - done);
            done = mark;
            if (probe.World.Squads.Find(platoon.SquadId) is { } squad) PrintMembers(probe, squad, $"back +{mark}");
        }
    }

    /// <summary>
    /// The platoon's state, stand-in place, the anchor its characters' places belong to and how many it keeps; with no platoon, only the tick.
    /// </summary>
    static void PrintStandIn(World world, Platoon? p)
    {
        if (p is null)
        {
            Console.WriteLine($"tick {world.Tick}");
            return;
        }

        var anchor = p.Stored?.Anchor ?? p.Saved?.Anchor;
        int kept = p.Stored?.Members.Count ?? p.Saved?.Members.Count ?? 0;
        string gap = anchor is { } a ? $"{Vector2.Distance(a, p.Position):F2}" : "-";
        Console.WriteLine($"tick {world.Tick} platoon {p.Id} {p.State} at {p.Position:F2} anchor {anchor:F2} (gap {gap}) kept {kept}");
    }

    /// <summary>
    /// Each member of the squad: slot, name, place, task, and whether it stands on a surface at its height.
    /// </summary>
    static void PrintMembers(ProbeWorld probe, Squad squad, string when)
    {
        var world = probe.World;
        var t = world.Characters;
        Console.WriteLine($"-- {when}: tick {world.Tick} squad {squad.Id} '{squad.Name}'");
        foreach (var id in squad.Members)
        {
            if (!t.TryResolveNext(id, out int slot) || t.Cold(slot) is not { } c) continue;

            var at = t.Next[slot].Position;
            bool stands = world.Walkability.IsWalkable(at.X, at.Z, at.Y);
            Console.WriteLine($"  #{slot} {c.Name} {at:F3} task={(CharacterTask)t.Next[slot].Task} on-surface={stands}");
        }
    }
}
