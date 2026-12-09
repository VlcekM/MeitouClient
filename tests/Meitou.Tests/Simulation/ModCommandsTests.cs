using Meitou.Simulation;
using Meitou.Simulation.Network;

namespace Meitou.Tests.Simulation;

/// <summary>
/// The mods' networked command types (docs/modding.md "Networked commands"): <see cref="ModCommands"/>.
/// </summary>
public class ModCommandsTests
{
    /// <summary>
    /// A mod's command with one field.
    /// </summary>
    sealed record Probe(int Value) : SimCommand;

    /// <summary>
    /// A command no mod registered.
    /// </summary>
    sealed record Unregistered : SimCommand;

    /// <summary>
    /// <see cref="Probe"/>'s codec: its value as an <see cref="int"/>.
    /// </summary>
    sealed class ProbeCodec : ICommandCodec<Probe>
    {
        /// <inheritdoc />
        public void Write(BinaryWriter writer, Probe command) => writer.Write(command.Value);

        /// <inheritdoc />
        public Probe Read(BinaryReader reader, long tick) => new(reader.ReadInt32()) { Tick = tick };
    }

    /// <summary>
    /// The registry with <see cref="Probe"/> as <c>mod:probe</c>, its check taking only values from 0 up (a negative one throws instead).
    /// </summary>
    static ModCommands Registry()
    {
        var commands = new ModCommands();
        commands.Add(ModCommandType.Of<Probe>("mod", "probe", new ProbeCodec(), Check));
        return commands;
    }

    /// <summary>
    /// The registry's check: true from 0 up, a throw below.
    /// </summary>
    static bool Check(Meitou.Simulation.World world, Probe command)
    {
        if (command.Value < 0) throw new InvalidOperationException("negative");

        return true;
    }

    [Fact]
    public void A_command_reads_back_as_it_was_written_with_its_tick_and_the_connection_seat()
    {
        var commands = Registry();

        byte[] bytes = commands.Encode(new Probe(41) { Tick = 1234, Seat = 5 });

        Assert.True(commands.TryDecode(bytes, 2, out var back));
        Assert.Equal(new Probe(41) { Tick = 1234, Seat = 2 }, back);
    }

    [Fact]
    public void Unknown_keys_and_cut_or_bad_bytes_read_as_nothing()
    {
        var commands = Registry();
        byte[] bytes = commands.Encode(new Probe(41) { Tick = 1 });
        var other = new ModCommands();
        other.Add(ModCommandType.Of<Probe>("other", "probe", new ProbeCodec(), null));
        byte[] otherKey = other.Encode(new Probe(41) { Tick = 1 });

        Assert.False(commands.TryDecode(bytes[..^2], 0, out var cut));
        Assert.Null(cut);
        Assert.False(commands.TryDecode([200], 0, out _));
        Assert.False(commands.TryDecode(otherKey, 0, out _));
        Assert.Throws<ArgumentException>(() => commands.Encode(new Unregistered { Tick = 1 }));
    }

    [Fact]
    public void A_key_or_type_is_registered_once()
    {
        var commands = Registry();

        Assert.NotNull(commands.Refusal(ModCommandType.Of<Probe>("other", "probe2", new ProbeCodec(), null)));
        Assert.NotNull(commands.Refusal(ModCommandType.Of<Probe>("mod", "probe", new ProbeCodec(), null)));
        Assert.Throws<InvalidOperationException>(() => commands.Add(ModCommandType.Of<Probe>("other", "probe2", new ProbeCodec(), null)));
        Assert.Equal(1, commands.Count);
    }

    [Fact]
    public void The_check_decides_and_a_throwing_check_an_unregistered_type_or_a_missing_seat_refuses()
    {
        var commands = Registry();
        using var world = SyntheticTown.World(1, 1);

        Assert.True(commands.Allows(world, new Probe(0) { Tick = 1 }));
        Assert.False(commands.Allows(world, new Probe(-1) { Tick = 1 }));
        Assert.False(commands.Allows(world, new Unregistered { Tick = 1 }));
        Assert.False(commands.Allows(world, new Probe(0) { Tick = 1, Seat = 1 }));
    }
}
