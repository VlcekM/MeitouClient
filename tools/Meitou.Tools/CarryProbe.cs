using System.Numerics;
using Meitou.Content;
using Meitou.Data;
using Meitou.Simulation;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Saving;

/// <summary>
/// <c>meitou-tools probe &lt;save&gt; carry &lt;name&gt; &lt;folder&gt; [x z]</c>: the first character named so is put beside the player's squad leader and
/// knocked out, the leader picks it up (and its squad is moved to X, Z and settled there), the world is saved into the folder as the game saves it
/// and loaded again as the first load was (navmesh, zone streaming); the carrier and the body (carry links, squad, place) are printed before the
/// save and after the load (#1748: a carried wild animal lost on a reload; <c>--stream</c> gates the platoons on the zones as the game does).
/// </summary>
static class CarryProbe
{
    /// <summary>
    /// How long the body stays out cold, in seconds.
    /// </summary>
    const float KoSeconds = 3600;

    /// <summary>
    /// The most ticks the pick-up runs while waiting for the lift.
    /// </summary>
    const int LiftTicks = 600;

    /// <summary>
    /// Runs the case, settling the moved and the loaded world <paramref name="ticks"/> ticks.
    /// </summary>
    public static void Run(ProbeWorld probe, GameInstall install, LoadOrder order, int ticks, string name, string folder, Vector2? moveTo)
    {
        if (probe.Named(name) is not [int body, ..])
        {
            Console.WriteLine($"no character named {name}");
            return;
        }

        string bodyName = probe.Characters.Cold(body)!.Name;
        if (!Lift(probe, body)) return;

        if (moveTo is { } to) Move(probe, to, ticks);

        Console.WriteLine("== before the save");
        Print(probe, bodyName);

        var game = SaveCapture.Capture(probe.World, probe.Data, WarProbe.Clock(probe.World), probe.Loaded, WarProbe.Options(probe, order));
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        game.Write(folder);
        using var again = ProbeWorld.Load(install, order, folder, probe.Nav is not null, stream: probe.Streamer is not null);
        if (again is null)
        {
            Console.WriteLine("the save did not load");
            return;
        }

        again.Tick(ticks);
        Console.WriteLine("== after the load");
        Print(again, bodyName);
    }

    /// <summary>
    /// Puts the body beside the leader, knocks it out and has the leader pick it up; false, with the reason, when the lift never happens.
    /// </summary>
    static bool Lift(ProbeWorld probe, int body)
    {
        var world = probe.World;
        var t = probe.Characters;
        int leader = world.Squads.Find(world.Player.Squad)!.Leader.Slot;
        world.Commands.Enqueue(new DebugTeleport([t.IdOf(body)], t.Next[leader].Position + new Vector3(15, 0, 0)) { Tick = world.Tick });
        probe.Tick(2);

        t.Cold(body)!.Medical!.KnockOut(KoSeconds);
        probe.Tick(2);
        world.Commands.Enqueue(new PickUpOrder([t.IdOf(leader)], t.IdOf(body)) { Tick = world.Tick });
        for (int i = 0; i < LiftTicks / 20 && t.Cold(leader)!.Carrying.IsNone; i++) probe.Tick(20);

        if (!t.Cold(leader)!.Carrying.IsNone) return true;

        Console.WriteLine($"the lift did not happen: {probe.Who(leader)}; body {probe.Who(body)}");
        return false;
    }

    /// <summary>
    /// Moves the player's squad to <paramref name="to"/> (X, Z; the teleport puts it on the ground) and settles the world there.
    /// </summary>
    static void Move(ProbeWorld probe, Vector2 to, int ticks)
    {
        var world = probe.World;
        var squad = world.Squads.Find(world.Player.Squad)!;
        var at = new Vector3(to.X, 10000, to.Y);
        world.Commands.Enqueue(new DebugTeleport([.. squad.Members], at) { Tick = world.Tick });
        probe.Tick(ticks);
    }

    /// <summary>
    /// Every character named <paramref name="bodyName"/> and every player character that carries someone: who, what it carries or who carries it,
    /// its squad and save link.
    /// </summary>
    static void Print(ProbeWorld probe, string bodyName)
    {
        var t = probe.Characters;
        for (int i = 0; i < t.HighWater; i++)
        {
            if (!t.Next[i].Alive || t.Cold(i) is not { } c) continue;
            if (c.Name != bodyName && !(c.IsPlayer && !c.Carrying.IsNone)) continue;

            string link = c.Save is { } save ? $"saved {save.Source.Handle} partner {save.CarryPartner}" : "unsaved";
            Console.WriteLine($"{probe.Who(i)} carrying={c.Carrying} carriedBy={c.CarriedBy} squad={c.SquadId} {link}");
        }
    }
}
