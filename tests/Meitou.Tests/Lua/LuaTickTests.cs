using Meitou.Lua;
using Meitou.Simulation;
using Meitou.Tests.Simulation;

namespace Meitou.Tests.Lua;

/// <summary>
/// The KenshiLua mods run in the world's tick (docs/simulation.md "Lua in the tick"): <see cref="LuaSimulationStep"/> and
/// <see cref="LuaTickSystem"/>.
/// </summary>
public sealed class LuaTickTests
{
    /// <summary>
    /// A mod that logs each step and each key, and sets the blood of the first character it sees to 42 at its third step.
    /// </summary>
    const string Script = """
        local steps = 0
        Events.on('MyGUI::Gui::eventFrameStart', function(_)
          steps = steps + 1
          KenshiLua.log('step:' .. steps)
          if steps ~= 3 then return end
          for c in pairs(getGameWorld():getCharacterUpdateList()) do
            c.medical.blood = 42
            KenshiLua.log('blood:' .. c.slot .. ':' .. c.gen)
            return
          end
        end)
        registerHandler('onKeyDown', function(k) KenshiLua.log('key:' .. k .. ':' .. steps) end)
        """;

    [Fact]
    public void The_scripts_step_once_a_tick_their_changes_apply_the_next_tick_and_keys_reach_them_while_paused()
    {
        string tmp = Path.Combine(Path.GetTempPath(), "meitou_lua_tick_" + Guid.NewGuid().ToString("N")[..8]);
        string modDir = Path.Combine(tmp, "TickMod");
        Directory.CreateDirectory(Path.Combine(modDir, "scripts", "init"));
        File.WriteAllText(Path.Combine(modDir, "scripts", "init", "main.lua"), Script);
        try
        {
            var logs = new List<string>();
            var db = SyntheticTown.Database(anatomy: true);
            var bridge = new SimulationLuaBridge(db);
            using var host = new KenshiLuaHost(bridge, new LuaHudState(), log: logs.Add, stateDir: Path.Combine(tmp, "state"));
            Assert.Equal(1, host.DiscoverEnabledMods([("TickMod", modDir)]));
            Assert.Contains("TickMod", host.StartAll());
            var step = new LuaSimulationStep(host, bridge);
            ITickSystem[] extra = [new Meitou.Simulation.Player.PlayerSystem(), new LuaTickSystem(step)];
            using var world = SyntheticTown.World(3, 1, db: db, bodies: true, extra: extra);

            // One step a tick; the third queues the blood change, which waits for the next tick.
            world.RunTicks(3);
            Assert.Equal(3, logs.Count(l => l.Contains("step:")));
            string target = logs.Single(l => l.Contains("blood:"));
            string[] ids = target[(target.IndexOf("blood:") + 6)..].Split(':');
            var id = new CharacterId(int.Parse(ids[0]), int.Parse(ids[1]));
            Assert.True(world.Characters.TryResolveNext(id, out int slot));
            var medical = world.Characters.Cold(slot)!.Medical!;
            Assert.NotEqual(42, medical.Blood, 0.5f);

            world.RunTicks(1);
            Assert.Equal(42, medical.Blood, 1f);

            // Paused: a key reaches the scripts in the paused step, without a step of their own.
            world.Commands.Enqueue(new LuaKeyDown(65) { Tick = world.Tick });
            world.ApplyPausedInterfaceCommands();
            Assert.Contains(logs, l => l.Contains("key:65:4"));
            Assert.Equal(4, logs.Count(l => l.Contains("step:")));
        }
        finally
        {
            Directory.Delete(tmp, recursive: true);
        }
    }
}
