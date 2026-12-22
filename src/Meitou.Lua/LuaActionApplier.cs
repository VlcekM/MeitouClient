using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Scripting;

namespace Meitou.Lua;

/// <summary>
/// Turns one <see cref="LuaWorldAction"/> into the world's commands (docs/simulation.md "Script commands"): the world applies them in a tick's
/// inputs, so a script never changes the world outside a tick.
/// </summary>
internal static class LuaActionApplier
{
    /// <summary>
    /// Queues <paramref name="act"/>'s commands on <paramref name="world"/> for <paramref name="tick"/>; an action of an unknown kind, or without the
    /// target it needs, queues nothing.
    /// </summary>
    public static void Apply(World world, LuaWorldAction act, long tick)
    {
        switch (act.Kind)
        {
            case "door.set_open" when !string.IsNullOrEmpty(act.TargetId):
                SetDoorsOpen(world, act, tick);
                break;
            case "door.set_locked" when !string.IsNullOrEmpty(act.TargetId):
                SetDoorsLocked(world, act, tick);
                break;
            case "world.floater" when !string.IsNullOrEmpty(act.Text):
                world.Floaters?.Enqueue(Floater.Label(new Vector3((float)act.X, (float)act.Y, (float)act.Z), act.Text));
                break;
            case "item.give" when !string.IsNullOrEmpty(act.TargetId):
                world.Commands.Enqueue(new ScriptGiveItems(Target(act), act.TargetId!, Count(act), act.Level) { Tick = tick });
                break;
            case "item.remove" when !string.IsNullOrEmpty(act.TargetId):
                world.Commands.Enqueue(new ScriptRemoveItems(Target(act), act.TargetId!, Count(act)) { Tick = tick });
                break;
            case "char.rename" when !string.IsNullOrWhiteSpace(act.Text):
                world.Commands.Enqueue(new ScriptRename(Target(act), act.Text) { Tick = tick });
                break;
            case "medical.knockout_timer" when float.IsFinite((float)act.X):
                world.Commands.Enqueue(new ScriptSetKnockoutTimer(Target(act), (float)act.X) { Tick = tick });
                break;
            case "medical.amputate":
                world.Commands.Enqueue(new ScriptAmputate(Target(act), act.Amount) { Tick = tick });
                break;
            case "medical.set_blood" when double.IsFinite(act.X):
                world.Commands.Enqueue(new ScriptSetBlood(Target(act), (float)Math.Clamp(act.X, -200, 200)) { Tick = tick });
                break;
            case "medical.add_fed" when double.IsFinite(act.X):
                world.Commands.Enqueue(new ScriptAddFed(Target(act), (float)Math.Clamp(act.X, -10, 10)) { Tick = tick });
                break;
            case "appearance.apply" when act.Appearance is not null:
                world.Commands.Enqueue(new ScriptSetAppearance(Target(act), act.Appearance) { Tick = tick });
                break;
            case "char.set_race" when !string.IsNullOrEmpty(act.TargetId):
                world.Commands.Enqueue(new ScriptSetRace(Target(act), act.TargetId!) { Tick = tick });
                break;
            case "stat.set" when double.IsFinite(act.X) && act.Amount > 0:
                world.Commands.Enqueue(new ScriptSetStat(Target(act), act.Amount, (float)Math.Clamp(act.X, 0, 1000)) { Tick = tick });
                break;
            case "medical.set_part" when act.Amount >= 0 && (double.IsFinite(act.X) || double.IsFinite(act.Y)):
                world.Commands.Enqueue(new ScriptSetPartHealth(
                    Target(act),
                    act.Amount,
                    double.IsFinite(act.X) ? (float)act.X : null,
                    double.IsFinite(act.Y) ? (float)act.Y : null) { Tick = tick });
                break;
        }
    }

    /// <summary>
    /// The character the action targets.
    /// </summary>
    static CharacterId Target(LuaWorldAction act) => new(act.TargetSlot, act.TargetGen);

    /// <summary>
    /// The item count the action asks for: 1 when it gives none.
    /// </summary>
    static int Count(LuaWorldAction act) => act.Amount <= 0 ? 1 : act.Amount;

    /// <summary>
    /// Toggles the building's doors when any working door is not yet in the wanted open state.
    /// </summary>
    static void SetDoorsOpen(World world, LuaWorldAction act, long tick)
    {
        bool anyNeedsToggle = false;
        foreach (Fixture f in world.Fixtures.OfBuilding(act.TargetId!))
        {
            if (f.Kind != FixtureKind.Door || f.DoorBroken) continue;

            bool isOpen = f.Motion is DoorMotion.Open or DoorMotion.Opening || f.OpenAmount > 0.5f;
            if (isOpen != act.Flag)
            {
                anyNeedsToggle = true;
                break;
            }
        }

        if (anyNeedsToggle) world.Commands.Enqueue(new ToggleDoorsOrder(act.TargetId!) { Tick = tick });
    }

    /// <summary>
    /// Toggles the building's door locks when any working door is not yet in the wanted locked state.
    /// </summary>
    static void SetDoorsLocked(World world, LuaWorldAction act, long tick)
    {
        bool anyNeedsToggle = false;
        foreach (Fixture f in world.Fixtures.OfBuilding(act.TargetId!))
        {
            if (f.Kind != FixtureKind.Door || f.DoorBroken) continue;

            bool isLocked = f.Lock?.EffectivelyLocked ?? false;
            if (isLocked != act.Flag)
            {
                anyNeedsToggle = true;
                break;
            }
        }

        if (anyNeedsToggle) world.Commands.Enqueue(new ToggleDoorLocksOrder(act.TargetId!) { Tick = tick });
    }
}
