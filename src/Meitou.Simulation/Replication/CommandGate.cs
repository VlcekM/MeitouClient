namespace Meitou.Simulation.Replication;

/// <summary>
/// What <see cref="CommandGate.Admit"/> decided of a command from a remote seat.
/// </summary>
public enum CommandVerdict
{
    /// <summary>
    /// It goes on to the world (possibly with its tick moved or its fields reset).
    /// </summary>
    Accepted,
    /// <summary>
    /// The command's seat is not one a connection may have: seat 0 is the host's, and the seat must be at the world.
    /// </summary>
    NoSeat,
    /// <summary>
    /// A seat does not send this type (<see cref="CommandAccess"/>), or it is a mod's whose own check refused it.
    /// </summary>
    NotAllowed,
    /// <summary>
    /// The type is allowed but the command names what the seat does not own or has numbers that are not (<see cref="CommandGuards"/>).
    /// </summary>
    Refused
}

/// <summary>
/// The server's gate for a command a remote seat sent (docs/replication.md "Commands"): <see cref="CommandWire.TryDecode"/> stamped it with the
/// connection's seat; <see cref="Admit"/> decides whether the world takes it. The checks: the seat is a remote one (1 and up, at the world), the
/// type is one a seat sends (a mod's: its own check), what the command names is the seat's, and its tick is within <see cref="MaxTicksAhead"/> of the
/// world's. Call it between ticks or in the inputs phase, as <see cref="Network.ModCommands.Allows"/>.
/// </summary>
public sealed class CommandGate(CommandWire wire)
{
    /// <summary>
    /// The most ticks ahead of the world's a remote command may be timed (10 ticks, a third of a second at 30 ticks a second): enough for the jitter
    /// a client's send time has, too few to hoard commands.
    /// </summary>
    public const int MaxTicksAhead = 10;

    /// <summary>
    /// Decides whether <paramref name="world"/> takes <paramref name="command"/> (stamped with its connection's seat). When it does,
    /// <paramref name="admitted"/> is the command to enqueue: its tick is at least the world's current tick (a command at or before it is due at the
    /// next tick, and in the paused interface step at once: <see cref="World.ApplyPausedInterfaceCommands"/>) and at most
    /// <see cref="MaxTicksAhead"/> after it, and the fields only the engine sets are reset.
    /// </summary>
    public CommandVerdict Admit(World world, SimCommand command, out SimCommand admitted)
    {
        admitted = command;
        if (command.Seat < 1 || world.Players.SeatOf(command) is not { } seat) return CommandVerdict.NoSeat;

        var guarded = Allowed(world, seat, command, out var verdict);
        if (guarded is null) return verdict;

        admitted = Clamped(world, guarded);
        return CommandVerdict.Accepted;
    }

    /// <summary>
    /// The command after its type and its guards, or null with the verdict why not.
    /// </summary>
    SimCommand? Allowed(World world, Player.PlayerSeat seat, SimCommand command, out CommandVerdict verdict)
    {
        verdict = CommandVerdict.NotAllowed;
        if (CommandWire.EntryOf(command.GetType()) is { } entry)
        {
            if (entry.Access != CommandAccess.Seat) return null;

            verdict = CommandVerdict.Refused;
            return CommandGuards.Guard(world, seat, command);
        }

        return wire.Mods?.Allows(world, command) == true ? command : null;
    }

    /// <summary>
    /// <paramref name="command"/> with its tick within the window.
    /// </summary>
    static SimCommand Clamped(World world, SimCommand command)
    {
        long tick = Math.Clamp(command.Tick, world.Tick, world.Tick + MaxTicksAhead);
        return tick == command.Tick ? command : command with { Tick = tick };
    }
}
