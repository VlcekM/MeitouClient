using Meitou.Game.Rendering.Profiling;
using Meitou.Game.Ui;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Population;

namespace Meitou.Game.Host;

/// <summary>
/// Between-tick world output shared by both loops: player notices, event/dialogue/population logs, knockout popups and ahead-tick spike logging.
/// </summary>
sealed class WorldNews(GameHost host)
{
    /// <summary>
    /// --log-spikes notes the simulation's systems of a frame whose ticks took longer than this.
    /// </summary>
    internal const double SpikeSimMs = 20;

    /// <summary>
    /// --log-spikes: a tick run ahead over <see cref="SpikeSimMs"/>, by system and part, in the frame whose draw waited for it (its profile holds
    /// that tick alone then: <see cref="SimProfileWindow.SimProfile"/> cleared it before the draw).
    /// </summary>
    internal void NoteAheadTick()
    {
        if (!SpikeLog.Enabled || host.Session.AheadMs <= SpikeSimMs) return;
        var world = host.Session.World;
        var profile = world.Profile;
        SpikeLog.Note("sim ahead tick", ms: host.Session.AheadMs);
        for (int k = 0; k < profile.SystemMs.Length && k < world.Systems.Count; k++)
            if (profile.SystemMs[k] >= 2) SpikeLog.Note($"sim ahead {world.Systems[k].GetType().Name}", ms: profile.SystemMs[k]);
        foreach (var (name, ms) in profile.Parts)
            if (ms >= 2) SpikeLog.Note($"sim ahead {name}", ms: ms);
    }

    /// <summary>
    /// Between ticks: the world's messages for the player go to the HUD and the log, its event lines (<see cref="Simulation.EventLog"/>) and the
    /// fights hostility started to the log.
    /// </summary>
    internal void Pump()
    {
        var world = host.Session.World;
        foreach (string message in world.TakeMessages())
        {
            Console.WriteLine($"relations {message}");
            host.Player.Notice(message);
            if (message.StartsWith("animalage: ", StringComparison.Ordinal)) host.DevConsoleHost.DevConsole.Print(message);
            if (host.DevConsoleHost.ExplodeAsker is { } asker && message.StartsWith("Explode at ", StringComparison.Ordinal))
            {
                asker.Print(message);
                host.DevConsoleHost.ExplodeAsker = null;
            }
        }
        foreach (string line in world.Events.Take()) Console.WriteLine(line);
        host.ActionLogs.WriteDialogue(world.DialogueLines.Take());
        foreach (var line in world.TakeSaid())
            host.Player.DialogueLog.LogMessage(line.Owner, line.Text, line.Player ? MessageTone.Player : MessageTone.Normal);
        // Stealth knock-outs: the original's floating "*Thunk*" (a hit) or "Failed!" over the attacker, here as a notice.
        if (world.Systems.OfType<CarrySystem>().FirstOrDefault() is { Knockouts.Count: > 0 } carry)
        {
            foreach (var k in carry.TakeKnockouts())
            {
                if (world.Characters.IsAlive(k.Attacker) && world.Characters.Cold(k.Attacker.Slot) is { IsPlayer: true } attacker)
                {
                    string name = host.Player.ShownName("character", attacker.RecordId, attacker.Name, attacker.LastingId.Value, ShownPlace.Notice);
                    host.Player.Notice($"{name}: {Loc.Tr(k.Success ? "*Thunk*" : "Failed!")}{(k.NoXp ? Loc.Tr(" (No XP)") : "")} "
                        + $"({Math.Clamp(k.Chance, 0, 100):0}%)", !k.Success);
                }
            }
        }
        if (host.Population is not null)
            foreach (var line in host.Population.TakeTownLog()) Console.WriteLine($"town      {line}");
        if (host.Population is not null)
        {
            foreach (var w in host.Population.TakeWildLog())
            {
                string from = w.Kind == WildKind.Nest ? "nest" : "sector of";
                Console.WriteLine($"wild      tick {w.Tick}: {w.Squad} ({w.Members}) from the {from} {w.Place}");
            }
        }
    }
}
