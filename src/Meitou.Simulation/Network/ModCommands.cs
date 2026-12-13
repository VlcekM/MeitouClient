namespace Meitou.Simulation.Network;

/// <summary>
/// How a mod's command type is written to bytes and read back (docs/modding.md "Networked commands"), for a command that crosses from one
/// machine to another. The tick travels beside the payload: <see cref="Write"/> leaves it out and <see cref="Read"/> is handed it.
/// </summary>
public interface ICommandCodec<T> where T : SimCommand
{
    /// <summary>
    /// Writes <paramref name="command"/>'s fields, its <see cref="SimCommand.Tick"/> left out.
    /// </summary>
    void Write(BinaryWriter writer, T command);

    /// <summary>
    /// Reads what <see cref="Write"/> wrote back into a command for <paramref name="tick"/>.
    /// </summary>
    T Read(BinaryReader reader, long tick);
}

/// <summary>
/// One mod's command type: its key (<c>mod id:name</c>), its type and the codec and check behind it, without the type parameter.
/// </summary>
public sealed record ModCommandType(string Owner, string Name, Type Type, Action<BinaryWriter, SimCommand> Write,
    Func<BinaryReader, long, SimCommand> Read, Func<World, SimCommand, bool>? Allow)
{
    /// <summary>
    /// The key the command is known by on every machine: the mod's id and the name it gave the type.
    /// </summary>
    public string Key => Owner + ":" + Name;

    /// <summary>
    /// The entry for <typeparamref name="T"/> through <paramref name="codec"/>, its check <paramref name="allow"/> (null: every one is taken).
    /// </summary>
    public static ModCommandType Of<T>(string owner, string name, ICommandCodec<T> codec, Func<World, T, bool>? allow) where T : SimCommand
    {
        ArgumentNullException.ThrowIfNull(codec);
        Func<World, SimCommand, bool>? check = allow is null ? null : (world, command) => allow(world, (T)command);
        Action<BinaryWriter, SimCommand> write = (writer, command) => codec.Write(writer, (T)command);
        return new ModCommandType(owner, name, typeof(T), write, codec.Read, check);
    }
}

/// <summary>
/// The mods' networked command types (<see cref="SimulationExtensions.Commands"/>, docs/modding.md "Networked commands"): filled at startup, then
/// read from any thread. A command is bytes as its key, its tick and its codec's payload; a machine that receives one decodes it here and asks
/// <see cref="Allows"/> before it enters a world.
/// </summary>
public sealed class ModCommands
{
    /// <summary>
    /// The registered types by key.
    /// </summary>
    readonly Dictionary<string, ModCommandType> _byKey = new(StringComparer.Ordinal);

    /// <summary>
    /// The registered types by command type.
    /// </summary>
    readonly Dictionary<Type, ModCommandType> _byType = [];

    /// <summary>
    /// The number of registered types.
    /// </summary>
    public int Count => _byKey.Count;

    /// <summary>
    /// The registered entry of <paramref name="type"/>; null when no mod registered it.
    /// </summary>
    public ModCommandType? Of(Type type) => _byType.GetValueOrDefault(type);

    /// <summary>
    /// Why <paramref name="entry"/> cannot be registered (its key or type is taken); null when it can.
    /// </summary>
    public string? Refusal(ModCommandType entry)
    {
        if (_byKey.TryGetValue(entry.Key, out var key)) return $"The command '{entry.Key}' is registered already ({key.Type.FullName}).";
        if (_byType.TryGetValue(entry.Type, out var type)) return $"The command type {entry.Type.FullName} is mod '{type.Owner}''s already.";

        return null;
    }

    /// <summary>
    /// Adds <paramref name="entry"/>; throws when <see cref="Refusal"/> has a reason. Startup only.
    /// </summary>
    public void Add(ModCommandType entry)
    {
        if (Refusal(entry) is { } refusal) throw new InvalidOperationException(refusal);

        _byKey.Add(entry.Key, entry);
        _byType.Add(entry.Type, entry);
    }

    /// <summary>
    /// <paramref name="command"/> as bytes: its key, its tick and its codec's payload. Throws <see cref="ArgumentException"/> for a type no mod
    /// registered, and <see cref="InvalidOperationException"/> when its codec throws (logged under its mod, as <see cref="TryDecode"/> does).
    /// </summary>
    public byte[] Encode(SimCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        var entry = Of(command.GetType()) ?? throw new ArgumentException($"{command.GetType().FullName} is not a registered command.", nameof(command));

        try
        {
            return Bytes(entry, command);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"mod       {entry.Owner}: command '{entry.Name}' could not be written: {e.Message}");
            Content.CodeModFaults.Tell(entry.Owner, e);
            throw new InvalidOperationException($"mod '{entry.Owner}' could not write its command '{entry.Name}'.", e);
        }
    }

    /// <summary>
    /// The bytes of <paramref name="command"/> through <paramref name="entry"/>'s codec.
    /// </summary>
    static byte[] Bytes(ModCommandType entry, SimCommand command)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(entry.Key);
            writer.Write(command.Tick);
            entry.Write(writer, command);
        }
        return stream.ToArray();
    }

    /// <summary>
    /// Reads a command <see cref="Encode"/> wrote, stamped with <paramref name="seat"/> (<see cref="SimCommand.Seat"/>: the seat of the connection
    /// it came over, whatever the payload says); false (and null) for an unknown key, bytes that cannot be read, or a command of another type than
    /// its key's. A codec that throws is logged under its mod. Any thread.
    /// </summary>
    public bool TryDecode(byte[] bytes, int seat, out SimCommand? command)
    {
        command = null;
        using var reader = new BinaryReader(new MemoryStream(bytes, writable: false), System.Text.Encoding.UTF8);
        ModCommandType? entry = null;
        try
        {
            if (!_byKey.TryGetValue(reader.ReadString(), out entry)) return false;

            long tick = reader.ReadInt64();
            var read = entry.Read(reader, tick);
            if (read?.GetType() != entry.Type) return false;

            command = read with { Seat = seat };
            return true;
        }
        catch (Exception e)
        {
            if (entry is null) return false;

            Console.Error.WriteLine($"mod       {entry.Owner}: command '{entry.Name}' could not be read: {e.Message}");
            Content.CodeModFaults.Tell(entry.Owner, e);
            return false;
        }
    }

    /// <summary>
    /// Whether <paramref name="world"/> takes <paramref name="command"/> from another machine: its mod's check, if it gave one (a check that
    /// throws refuses, logged under its mod); a type no mod registered, or a seat not at the world, is refused. Between ticks or in the inputs phase.
    /// </summary>
    public bool Allows(World world, SimCommand command)
    {
        if (Of(command.GetType()) is not { } entry) return false;
        if (world.Players.SeatOf(command) is null) return false;
        if (entry.Allow is not { } allow) return true;

        try
        {
            return allow(world, command);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"mod       {entry.Owner}: command '{entry.Name}' check failed: {e.Message}");
            Content.CodeModFaults.Tell(entry.Owner, e);
            return false;
        }
    }
}
