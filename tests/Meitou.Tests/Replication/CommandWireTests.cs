using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation;
using Meitou.Simulation.Production;
using Meitou.Simulation.Replication;

namespace Meitou.Tests.Replication;

/// <summary>
/// A joined player's commands as the server reads them (<see cref="CommandWire.TryDecode"/>, strict): a task type in the code mods' range passes,
/// one that is neither the game's nor a mod's is refused.
/// </summary>
public class CommandWireTests
{
    /// <summary>
    /// A building's offered mod job (docs/modding.md "Mod jobs") reaches the server from a joined seat, stamped with that seat.
    /// </summary>
    [Fact]
    public void A_joined_players_offered_mod_job_is_read()
    {
        var type = (TaskType)(SimulationExtensions.FirstModCode + 4221);

        Assert.True(Decode(new AddJob([new CharacterId(3, 1)], type, "desk") { Tick = 7 }, seat: 2, out var command, out string? error), error);

        var add = Assert.IsType<AddJob>(command);
        Assert.Equal(type, add.Type);
        Assert.Equal("desk", add.Site);
        Assert.Equal(2, add.Seat);
    }

    /// <summary>
    /// A task type below the mods' range that the game has no task for is still refused.
    /// </summary>
    [Fact]
    public void A_task_type_that_is_neither_the_games_nor_a_mods_is_refused()
    {
        var type = (TaskType)(SimulationExtensions.FirstModCode - 1);
        Assert.False(Enum.IsDefined(type));

        Assert.False(Decode(new AddJob([new CharacterId(3, 1)], type, "desk") { Tick = 7 }, seat: 2, out _, out string? error));
        Assert.Contains("is not a TaskType", error, StringComparison.Ordinal);
    }

    /// <summary>
    /// Writes a command as a client does and reads it as the server does.
    /// </summary>
    static bool Decode(SimCommand sent, int seat, out SimCommand? command, out string? error)
    {
        var wire = new CommandWire();
        using var writer = new WireWriter();
        wire.Encode(writer, sent);

        var reader = new WireReader();
        reader.Reset(writer.ToArray());
        return wire.TryDecode(reader, seat, out command, out error);
    }
}
