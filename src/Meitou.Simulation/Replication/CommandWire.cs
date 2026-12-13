using System.Collections.Frozen;
using System.Reflection;
using Meitou.Simulation.Network;

namespace Meitou.Simulation.Replication;

/// <summary>
/// The one entry point for commands on the wire (docs/replication.md "Commands"): <see cref="Encode"/> writes any command (a built-in one through the
/// generic codec and its key from <see cref="CommandTable"/>, a mod's through <see cref="ModCommands"/>) and <see cref="TryDecode"/> reads one back
/// stamped with the seat of the connection it came over, never with what the payload says. A command is its key (a varint; 0 is a mod's command),
/// then the type's record with its tick.
/// </summary>
public sealed class CommandWire
{
    #region Built-in commands

    /// <summary>
    /// The key of a mod's command, whose payload is a length and <see cref="ModCommands"/>' own bytes.
    /// </summary>
    public const int ModKey = 0;

    /// <summary>
    /// How one built-in command type is written and read.
    /// </summary>
    sealed class Codec(CommandEntry entry, Action<WireWriter, SimCommand> write, Func<WireReader, SimCommand> read, WireCodec wire)
    {
        /// <summary>
        /// The table entry.
        /// </summary>
        public CommandEntry Entry { get; } = entry;

        /// <summary>
        /// Writes the command's record (the key is written before).
        /// </summary>
        public Action<WireWriter, SimCommand> Write { get; } = write;

        /// <summary>
        /// Reads the command's record.
        /// </summary>
        public Func<WireReader, SimCommand> Read { get; } = read;

        /// <summary>
        /// The type's codec.
        /// </summary>
        public WireCodec Wire { get; } = wire;
    }

    /// <summary>
    /// The built-in commands by key.
    /// </summary>
    static readonly FrozenDictionary<int, Codec> ByKey = BuildCodecs().ToFrozenDictionary(c => c.Entry.Key);

    /// <summary>
    /// The built-in commands by type.
    /// </summary>
    static readonly FrozenDictionary<Type, Codec> ByType = ByKey.Values.ToFrozenDictionary(c => c.Entry.Type);

    /// <summary>
    /// Builds the codec of every table entry, so a type the codec cannot handle fails here (naming the member) and no codec is built on an I/O
    /// thread later.
    /// </summary>
    static List<Codec> BuildCodecs()
    {
        var method = typeof(CommandWire).GetMethod(nameof(CodecOf), BindingFlags.NonPublic | BindingFlags.Static)!;
        var codecs = new List<Codec>();
        foreach (var entry in CommandTable.Entries)
        {
            try
            {
                codecs.Add((Codec)method.MakeGenericMethod(entry.Type).Invoke(null, [entry])!);
            }
            catch (TargetInvocationException e) when (e.InnerException is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
            }
        }

        HandWrittenCodecs.Warm();
        return codecs;
    }

    /// <summary>
    /// The codec of <typeparamref name="T"/>, which is a command type of the table.
    /// </summary>
    static Codec CodecOf<T>(CommandEntry entry) where T : SimCommand
    {
        var wire = WireCodecs.For<T>();
        return new Codec(entry, (w, command) => wire.Write(w, (T)command), r => wire.Read(r), wire);
    }

    /// <summary>
    /// The table entry of the built-in command type <paramref name="type"/>; null for a type that is not one.
    /// </summary>
    public static CommandEntry? EntryOf(Type type) => ByType.GetValueOrDefault(type)?.Entry;

    #endregion

    #region Encoding and decoding

    /// <summary>
    /// The mods' command types, asked each time (null: none yet).
    /// </summary>
    readonly Func<ModCommands?> _mods;

    /// <summary>
    /// A command wire over the built-in commands and the commands of <paramref name="mods"/> (the world's: <see cref="World.Commands"/>).
    /// </summary>
    public CommandWire(ModCommands? mods = null)
        : this(() => mods)
    {
    }

    /// <summary>
    /// A command wire over the built-in commands and the commands <paramref name="mods"/> gives when asked: for a wire made before the mods are
    /// loaded (a replica connects before it starts its code mods).
    /// </summary>
    public CommandWire(Func<ModCommands?> mods)
    {
        ArgumentNullException.ThrowIfNull(mods);
        _mods = mods;
    }

    /// <summary>
    /// The mods' command types this wire knows.
    /// </summary>
    public ModCommands? Mods => _mods();

    /// <summary>
    /// Writes <paramref name="command"/>: its key, then its record (its tick included, its seat not). Throws <see cref="WireException"/> for a command
    /// of no built-in type and none a mod registered.
    /// </summary>
    public void Encode(WireWriter writer, SimCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        var type = command.GetType();
        if (ByType.TryGetValue(type, out var codec))
        {
            writer.WriteVarUInt((ulong)codec.Entry.Key);
            codec.Write(writer, command);
        }
        else if (Mods is { } mods && mods.Of(type) is not null)
        {
            var bytes = mods.Encode(command);
            writer.WriteVarUInt(ModKey);
            writer.WriteVarUInt((ulong)bytes.Length);
            writer.WriteBytes(bytes);
        }
        else
        {
            throw new WireException(type.FullName + " is neither a built-in command nor a mod's registered one.");
        }
    }

    /// <summary>
    /// Reads a command <see cref="Encode"/> wrote, stamped with <paramref name="seat"/> (the seat of the connection: whatever the bytes could say is
    /// not read). The reader is made <see cref="WireReader.Strict"/>. False (with the reason in <paramref name="error"/>) for an unknown key or
    /// bytes that are not a command: whatever a constructor or a mod's codec throws is caught, nothing escapes but running out of memory.
    /// </summary>
    public bool TryDecode(WireReader reader, int seat, out SimCommand? command, out string? error)
    {
        command = null;
        error = null;
        reader.Strict = true;
        try
        {
            command = Decode(reader, seat);
            return true;
        }
        catch (Exception e) when (e is not (OutOfMemoryException or StackOverflowException or ThreadAbortException))
        {
            error = e.GetType().Name + ": " + e.Message;
            return false;
        }
    }

    /// <summary>
    /// Reads the command that comes next and stamps it with <paramref name="seat"/>.
    /// </summary>
    SimCommand Decode(WireReader reader, int seat)
    {
        ulong key = reader.ReadVarUInt();
        if (key == ModKey) return DecodeMod(reader, seat);
        if (key > int.MaxValue || !ByKey.TryGetValue((int)key, out var codec)) throw new WireException("There is no command with the key " + key + ".");

        return codec.Read(reader) with { Seat = seat };
    }

    /// <summary>
    /// Reads a mod's command: its own bytes, decoded by <see cref="ModCommands.TryDecode"/>.
    /// </summary>
    SimCommand DecodeMod(WireReader reader, int seat)
    {
        if (Mods is not { } mods) throw new WireException("A mod's command arrived and no mod command is registered.");

        var bytes = reader.ReadBytes(reader.ReadCount(8)).ToArray();
        if (!mods.TryDecode(bytes, seat, out var command) || command is null) throw new WireException("A mod's command could not be read.");

        return command;
    }

    #endregion

    #region Completeness and schema

    /// <summary>
    /// The concrete command types of <paramref name="assemblies"/> (the simulation's by default) that are neither in <see cref="CommandTable"/>, nor
    /// a type a mod registered, nor declared in <see cref="CommandTable.LocalOnly"/> (the type, or one of its base types by full name): what a server
    /// logs at startup. Empty when every command has a key or says why it has none.
    /// </summary>
    public IReadOnlyList<Type> Undeclared(IEnumerable<Assembly>? assemblies = null)
    {
        var scanned = assemblies ?? [typeof(SimCommand).Assembly];
        return [.. scanned.SelectMany(SafeTypes).Where(IsConcreteCommand).Where(t => !IsAccountedFor(t)).OrderBy(t => t.FullName, StringComparer.Ordinal)];
    }

    /// <summary>
    /// The types of <paramref name="assembly"/> that load.
    /// </summary>
    static IEnumerable<Type> SafeTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException e)
        {
            return e.Types.OfType<Type>();
        }
    }

    /// <summary>
    /// Whether <paramref name="type"/> is a command that can be sent.
    /// </summary>
    static bool IsConcreteCommand(Type type) =>
        typeof(SimCommand).IsAssignableFrom(type) && !type.IsAbstract && !type.IsInterface && !type.ContainsGenericParameters;

    /// <summary>
    /// Whether <paramref name="type"/> has a key, a mod's registration or a local-only declaration.
    /// </summary>
    bool IsAccountedFor(Type type)
    {
        if (ByType.ContainsKey(type) || Mods?.Of(type) is not null) return true;

        for (var t = type; t is not null; t = t.BaseType)
        {
            if (CommandTable.LocalOnly.ContainsKey(t.FullName ?? "")) return true;
        }

        return false;
    }

    /// <summary>
    /// A hash of the layout of every built-in command (the members of each record, in wire order, and the table's keys): equal on two machines when
    /// they can read each other's commands. Compared in the handshake.
    /// </summary>
    public static string SchemaHash { get; } = WireSchema.HashOf(ByKey.OrderBy(c => c.Key).Select(c => c.Value.Wire), ByKey.Values.Select(c => c.Entry));

    #endregion
}
