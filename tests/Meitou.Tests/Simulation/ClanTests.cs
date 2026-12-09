using Meitou.Data.Gameplay;
using Meitou.Data.Save;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Saving;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Clans, human factions beyond the game data's (<see cref="FoundClanCommand"/>, docs/simulation.md "Players"): founded after the start with some of
/// the player's characters, they live through the world's systems and never reach the original's save.
/// </summary>
public class ClanTests
{
    /// <summary>
    /// The clan's id.
    /// </summary>
    const string ClanId = "test-clan";

    /// <summary>
    /// A synthetic town with every standard system and snapshots, a started game, and a clan founded from the last two of the start's characters.
    /// </summary>
    static (SimWorld World, PopulationData Data, IReadOnlyList<CharacterId> Moved) Founded()
    {
        var db = SyntheticTown.Database(anatomy: true, items: true);
        var data = SyntheticTown.Data(db);
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var systems = SyntheticTown.Standard(data, walk, StandardParts.All, new PopulationSettings { CheckEveryTicks = 1 });
        var world = new SimWorld(new WorldSettings { Seed = 5, Threads = 1, PublishSnapshots = true }, walk, systems.Systems);
        var population = systems.Population!;
        var squad = population.StartPlayer(world, NewGameStart.From(db.Find("40-t")!));
        world.RunTicks(2);

        var moved = squad.Members.Skip(squad.Members.Count - 2).ToList();
        world.Players.Mode = PlayerMode.FreeClans;
        world.Commands.Enqueue(new FoundClanCommand(ClanId, "Test Clan", moved) { Tick = world.Tick });
        world.RunTicks(1);
        return (world, population.Data, moved);
    }

    /// <summary>
    /// The clan is numbered after the game data's factions, in the relation table and the roster at once; its characters leave the player's squad
    /// and selection for a squad of the clan and are still there, alive, after a game hour of every system.
    /// </summary>
    [Fact]
    public void A_clan_founded_after_the_start_keeps_its_characters_through_the_systems()
    {
        var (world, data, moved) = Founded();
        using var _ = world;
        int clan = data.Relations.IndexOf(ClanId);

        Assert.Equal(data.Relations.Count, clan);
        Assert.Same(world.Players.Factions[1], world.Players.Of(clan));

        world.RunTicks(2000);

        foreach (var id in moved)
        {
            var cold = world.Characters.Cold(id.Slot)!;
            Assert.True(world.Characters.IsAlive(id));
            Assert.Equal(clan, cold.Faction);
            Assert.Equal(clan, world.Squads.Find(cold.SquadId)?.Faction);
            Assert.DoesNotContain(id, world.Player.Selection);
        }
    }

    /// <summary>
    /// A save of a game with a clan the player has met names it nowhere in the original's files: they know only the game data's factions (the clans are in
    /// the <c>meitou-factions</c> sidecar, <see cref="ClanSaveTests"/>).
    /// </summary>
    [Fact]
    public void A_clan_is_never_written_into_the_save()
    {
        var (world, data, _) = Founded();
        using var __ = world;
        world.RunTicks(200);
        world.Player.Meet(data.Relations.IndexOf(ClanId));   // as meeting its characters does
        string folder = Path.Combine(Path.GetTempPath(), "meitou_clan_" + Guid.NewGuid().ToString("N")[..8]);

        try
        {
            SaveCapture.Capture(world, data, new SaveClock(1, 12, 0)).Write(folder);
            var named = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
                .Where(f => !Path.GetRelativePath(folder, f).StartsWith(SaveFolder.ClansDirectory, StringComparison.Ordinal))
                .Where(f => File.ReadAllText(f, System.Text.Encoding.Latin1).Contains(ClanId));
            Assert.Empty(named);
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }
}
