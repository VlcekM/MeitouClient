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
    /// A seat does not send this type (<see cref="CommandAccess"/>; a debug command only from an admin's connection), or it is a mod's whose own check
    /// refused it.
    /// </summary>
    NotAllowed,
    /// <summary>
    /// The type is allowed but the command names what the seat does not own or has numbers that are not (<see cref="CommandGuards"/>).
    /// </summary>
    Refused
}

/// <summary>
/// The server's gate for a command a remote seat sent (docs/replication.md "Commands"): <see cref="CommandWire.TryDecode"/> stamped it with the
/// connection's seat; <see cref="Admit(World, SimCommand, bool, out SimCommand)"/> decides whether the world takes it. The checks: the seat is a remote
/// one (1 and up, at the world), the type is one a seat sends (a mod's: its own check; a debug command: from an admin's connection), what the command
/// names is the seat's, and its tick is within <see cref="MaxTicksAhead"/> of the world's. Call it between ticks or in the inputs phase, as <see cref="Network.ModCommands.Allows"/>.
/// </summary>
public sealed class CommandGate(CommandWire wire)
{
    /// <summary>
    /// Restart requests admitted in the last five real minutes, by verified identity across seat and faction changes.
    /// </summary>
    readonly Queue<(string Player, long At)> _restarts = new();

    /// <summary>
    /// The real milliseconds between two restarts of one player.
    /// </summary>
    const long RestartInterval = 300_000;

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
    public CommandVerdict Admit(World world, SimCommand command, out SimCommand admitted) => Admit(world, command, false, out admitted);

    /// <summary>
    /// <see cref="Admit(World, SimCommand, out SimCommand)"/> for a connection that is an admin's when <paramref name="admin"/> is set: its debug
    /// commands (<see cref="CommandAccess.Debug"/>, the cheats) are taken too, unguarded (they act on whatever they name) and with their tick clamped.
    /// </summary>
    public CommandVerdict Admit(World world, SimCommand command, bool admin, out SimCommand admitted)
    {
        admitted = command;
        if (command.Seat < 1 || world.Players.SeatOf(command) is not { } seat) return CommandVerdict.NoSeat;

        var guarded = Allowed(world, seat, command, admin, out var verdict);
        if (guarded is null) return verdict;

        if (guarded is RestartClanCommand && RestartWait(seat.MemberKey) is > 0 and var wait)
        {
            world.Post(command, Loc.Tr("You restarted less than five minutes ago. You can restart again in {1,num} seconds.", wait));
            return CommandVerdict.Refused;
        }

        admitted = Clamped(world, guarded);
        return CommandVerdict.Accepted;
    }

    /// <summary>
    /// Rate-limits remote restarts before enqueueing, independent of pausing, game speed and client timestamps: the real seconds
    /// <paramref name="player"/> has yet to wait, or 0 when it may restart now (which counts as its restart).
    /// </summary>
    int RestartWait(string player)
    {
        long now = Environment.TickCount64;
        while (_restarts.TryPeek(out var oldest) && now - oldest.At >= RestartInterval) _restarts.Dequeue();

        foreach (var request in _restarts)
        {
            if (request.Player == player) return (int)((RestartInterval - (now - request.At) + 999) / 1000);
        }

        _restarts.Enqueue((player, now));
        return 0;
    }

    /// <summary>
    /// The command after its type and its guards, or null with the verdict why not.
    /// </summary>
    SimCommand? Allowed(World world, Player.PlayerSeat seat, SimCommand command, bool admin, out CommandVerdict verdict)
    {
        verdict = CommandVerdict.NotAllowed;
        if (CommandWire.EntryOf(command.GetType()) is { } entry)
        {
            if (admin && entry.Access == CommandAccess.Debug) return command;
            if (admin && command is Editing.EditCharacter { AnyCharacter: true }) return command;   // the Edit characters window's, a cheat
            if (entry.Access != CommandAccess.Seat) return null;

            verdict = CommandVerdict.Refused;
            return CommandGuards.Guard(world, seat, StripNonAdmin(world, command, admin));
        }

        return wire.Mods?.Allows(world, command) == true ? command : null;
    }

    /// <summary>
    /// Strips admin-only flags from a command sent by a connection that is no admin's: on <see cref="SetTimeScale"/>, clears
    /// <see cref="SetTimeScale.Forced"/> and (in <see cref="Player.PlayerMode.FreeClans"/>) pause (only an admin pauses a clans server); on
    /// <see cref="Carrying.PickUpOrder"/>, clears <see cref="Carrying.PickUpOrder.Admin"/>; on the eminent domain commands, clears their
    /// <c>Admin</c> (only an admin reclaims for a town no human faction owns).
    /// </summary>
    static SimCommand StripNonAdmin(World world, SimCommand command, bool admin)
    {
        if (admin) return command;

        return command switch
        {
            SetTimeScale time => time with { Forced = false, Paused = time.Paused && world.Players.Mode != Player.PlayerMode.FreeClans },
            Carrying.PickUpOrder { Admin: true } pick => pick with { Admin = false },
            Construction.HouseReclaimCommand { Admin: true } reclaim => reclaim with { Admin = false },
            Construction.HouseReclaimCancelCommand { Admin: true } cancel => cancel with { Admin = false },
            _ => command,
        };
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
