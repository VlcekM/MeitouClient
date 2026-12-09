using System.Collections.Concurrent;
using Meitou.Simulation;

namespace Meitou.Lua;

/// <summary>
/// What the interface hands the Lua mods (a key, a click on one of their buttons), as a command (docs/simulation.md "Lua in the tick"): the
/// world passes it to <see cref="LuaTickSystem"/> in its inputs phase, in a tick or while paused, so the scripts only ever run on the tick.
/// </summary>
public abstract record LuaUiCommand : SimCommand, IPausedCommand;

/// <summary>
/// A key the interface did not give to a text box, as its Windows virtual key code: the mods' <c>onKeyDown</c>.
/// </summary>
public sealed record LuaKeyDown(int KeyCode) : LuaUiCommand;

/// <summary>
/// A click on button <see cref="Button"/> of the Lua mod HUD owner <see cref="Owner"/> (<c>kl:</c> and the mod's id).
/// </summary>
public sealed record LuaHudClick(string Owner, string Button) : LuaUiCommand;

/// <summary>
/// The KenshiLua mods stepped by the world (docs/simulation.md "Lua in the tick"): each tick's schedule phase reads the world into the bridge,
/// runs the scripts one step of the tick's length and turns what they queued into commands for the next tick; the interface's keys and clicks
/// reach them as <see cref="LuaUiCommand"/>s. One per session, shared by the worlds' <see cref="LuaTickSystem"/>s; every call into the scripts
/// holds one lock, so they never run on two threads.
/// </summary>
public sealed class LuaSimulationStep
{
    /// <summary>
    /// The most game events waiting for the next step; later ones are dropped.
    /// </summary>
    const int MaxPendingEvents = 64;

    /// <summary>
    /// The owner the step's system is made under (its faults and log lines).
    /// </summary>
    public const string Owner = "kenshilua";

    /// <summary>
    /// The scripts' host.
    /// </summary>
    readonly KenshiLuaHost _host;

    /// <summary>
    /// The bridge the scripts read the world through and queue their actions on.
    /// </summary>
    readonly SimulationLuaBridge _bridge;

    /// <summary>
    /// Held around every call into the scripts.
    /// </summary>
    readonly Lock _gate = new();

    /// <summary>
    /// The game events (combat hits) recorded since the last step, any thread.
    /// </summary>
    readonly ConcurrentQueue<LuaGameEvent> _events = new();

    /// <summary>
    /// The world of the last step: another one drops the events recorded for the old one.
    /// </summary>
    World? _lastWorld;

    /// <summary>
    /// Whether a mod still ran after the last call into the scripts.
    /// </summary>
    volatile bool _running;

    /// <summary>
    /// Steps <paramref name="host"/>'s mods through <paramref name="bridge"/>.
    /// </summary>
    public LuaSimulationStep(KenshiLuaHost host, SimulationLuaBridge bridge)
    {
        _host = host;
        _bridge = bridge;
        _running = host.HasRunningMods;
        Factory = new SystemFactory(Owner, "lua", SystemAnchor.End, _ => new LuaTickSystem(this));
    }

    /// <summary>
    /// The factory of the worlds' <see cref="LuaTickSystem"/> (an extra system at the end of the tick, isolated as a mod's).
    /// </summary>
    public SystemFactory Factory { get; }

    /// <summary>
    /// Whether a mod still ran after the last call into the scripts; any thread.
    /// </summary>
    public bool HasRunningMods => _running;

    /// <summary>
    /// Records a game event for the next step's <c>onCombatHit</c> and the like; any thread. Dropped beyond <see cref="MaxPendingEvents"/>.
    /// </summary>
    public void Record(LuaGameEvent gameEvent)
    {
        if (_events.Count < MaxPendingEvents) _events.Enqueue(gameEvent);
    }

    /// <summary>
    /// One step of the scripts in <paramref name="world"/>'s schedule phase: the world read into the bridge, the mods run one tick's length with
    /// the events recorded since the last step, their actions turned into commands.
    /// </summary>
    internal void Step(World world)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_lastWorld, world))
            {
                _lastWorld = world;
                _events.Clear();
            }

            _bridge.Observe(world);
            _host.Tick(TakeEvents(), world.TickSeconds);
            Finish(world);
        }
    }

    /// <summary>
    /// Hands <paramref name="command"/> to the mods in <paramref name="world"/>'s inputs phase (a tick's or the paused step's), then turns their
    /// actions into commands.
    /// </summary>
    internal void Dispatch(World world, LuaUiCommand command)
    {
        lock (_gate)
        {
            switch (command)
            {
                case LuaKeyDown key:
                    _host.NotifyKeyDown(key.KeyCode);
                    break;
                case LuaHudClick click:
                    _host.DispatchHudClick(click.Owner, click.Button);
                    break;
            }

            Finish(world);
        }
    }

    /// <summary>
    /// Stops every mod and its hot reload (at shutdown; waits for a step in progress).
    /// </summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _host.Dispose();
            _running = false;
        }
    }

    /// <summary>
    /// The events recorded since the last step, oldest first; null when there are none.
    /// </summary>
    List<LuaGameEvent>? TakeEvents()
    {
        List<LuaGameEvent>? taken = null;
        while (_events.TryDequeue(out var gameEvent)) (taken ??= []).Add(gameEvent);
        return taken;
    }

    /// <summary>
    /// After a call into the scripts: their actions become commands, and whether a mod still runs is noted.
    /// </summary>
    void Finish(World world)
    {
        _bridge.ApplyQueuedActions(world);
        _running = _host.HasRunningMods;
    }
}

/// <summary>
/// The world's side of <see cref="LuaSimulationStep"/>: the schedule phase (serial, ticks only) steps the scripts, the inputs phase (serial, in
/// ticks and while paused, <see cref="IPausedCommandHandler"/>) hands them the interface's <see cref="LuaUiCommand"/>s. Holds no state of its own.
/// </summary>
public sealed class LuaTickSystem(LuaSimulationStep step) : IPausedCommandHandler
{
    /// <inheritdoc />
    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        foreach (var command in commands)
            if (command is LuaUiCommand ui) step.Dispatch(world, ui);
    }

    /// <inheritdoc />
    public void Schedule(World world) => step.Step(world);
}
