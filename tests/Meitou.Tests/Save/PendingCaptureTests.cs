using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Save;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Saving;
using Meitou.Tests.Simulation;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Save;

/// <summary>
/// The two-step server capture (<see cref="SaveCapture.BeginState"/> then <see cref="PendingCapture.Finish"/>, docs/simulation.md "Saves"): what
/// <see cref="PendingCapture.Finish"/> writes is frozen when the capture begins, so the world changing in between (as it does while a worker
/// finishes the save) does not reach the file.
/// </summary>
public class PendingCaptureTests : IDisposable
{
    #region Setup

    /// <summary>
    /// The first clan's id, founded before the capture.
    /// </summary>
    const string ClanId = "freeze-clan";

    /// <summary>
    /// The clan founded after the capture began.
    /// </summary>
    const string LateClanId = "freeze-late-clan";

    /// <summary>
    /// A VARIABLE record of the game data, whose value the capture writes into <c>quick.save</c>.
    /// </summary>
    const string VariableId = "900-t";

    /// <summary>
    /// The variable's value in the data, and so in a world that did not set it.
    /// </summary>
    const int VariableStart = 5;

    /// <summary>
    /// The folders a test saved into, removed afterwards.
    /// </summary>
    readonly List<string> _folders = [];

    /// <summary>
    /// Removes the folders the test saved into.
    /// </summary>
    public void Dispose()
    {
        foreach (string folder in _folders)
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
    }

    /// <summary>
    /// A started game with a clan, its money, a relation, a variable and its data, and the characters a second clan can be founded from.
    /// </summary>
    sealed record Game(SimWorld World, PopulationData Data, int Clan, int Other, IReadOnlyList<CharacterId> LateFounders);

    /// <summary>
    /// A synthetic town with a started game, a clan founded from two of the start's characters with some money and a relation, and a variable the
    /// data has.
    /// </summary>
    static Game Started()
    {
        var variable = SyntheticTown.Rec(VariableId, (FcsRecordType)VariableData.RecordType, "Freeze variable");
        variable.Ints["value"] = VariableStart;
        var db = SyntheticTown.Database(anatomy: true, items: true, extra: [variable]);
        var data = SyntheticTown.Data(db);
        var world = NewWorld(data);
        var squad = world.SystemOf<PopulationSystem>()!.StartPlayer(world, NewGameStart.From(db.Find("40-t")!));
        world.RunTicks(2);

        var members = squad.Members;
        world.Players.Mode = PlayerMode.FreeClans;
        world.Commands.Enqueue(new FoundClanCommand(ClanId, "Freeze Clan", members.Skip(members.Count - 2).ToList()) { Tick = world.Tick });
        world.RunTicks(1);

        var relations = data.Relations;
        int clan = relations.IndexOf(ClanId);
        int other = Enumerable.Range(0, relations.Count).First(f => f != relations.PlayerFaction && f != clan);
        world.Players.Of(clan)!.Money = 100;
        relations.Set(other, clan, 10);
        world.RunTicks(3);

        return new Game(world, data, clan, other, [squad.Members[0]]);
    }

    /// <summary>
    /// A world of every standard system over <paramref name="data"/>, with no game started.
    /// </summary>
    static SimWorld NewWorld(PopulationData data)
    {
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var systems = SyntheticTown.Standard(data, walk, StandardParts.All, new PopulationSettings { CheckEveryTicks = 1 });
        return new SimWorld(new WorldSettings { Seed = 5, Threads = 1, PublishSnapshots = true }, walk, systems.Systems);
    }

    #endregion

    #region Capture helpers

    /// <summary>
    /// The clock every capture of a test is made at.
    /// </summary>
    static readonly SaveClock Clock = new(1, 12, 0);

    /// <summary>
    /// Captures the world in one step, as a single player's game does (<see cref="SaveCapture.CaptureState"/>).
    /// </summary>
    static SaveGame Synchronous(Game game) => SaveCapture.CaptureState(game.World, game.Data, Clock, null, null, null);

    /// <summary>
    /// Writes <paramref name="save"/> into a new folder and returns every file in it, by relative path.
    /// </summary>
    Dictionary<string, byte[]> Files(SaveGame save)
    {
        save.UpdateDerived();
        string folder = Path.Combine(Path.GetTempPath(), "meitou_pending_" + Guid.NewGuid().ToString("N")[..8]);
        _folders.Add(folder);
        save.Write(folder);

        return Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(folder, f), File.ReadAllBytes, StringComparer.Ordinal);
    }

    /// <summary>
    /// Changes what the capture's last part reads: a relation, a clan's money, a variable and a new clan.
    /// </summary>
    static void ChangeTail(Game game)
    {
        var world = game.World;
        game.Data.Relations.Set(game.Other, game.Clan, -80);
        game.Data.Relations.Set(game.Other, game.Data.Relations.PlayerFaction, 33);
        world.Players.Of(game.Clan)!.Money = 987654;
        world.Variables.Set(VariableId, 77);

        world.Commands.Enqueue(new FoundClanCommand(LateClanId, "Late Clan", game.LateFounders) { Tick = world.Tick });
        world.RunTicks(1);
    }

    #endregion

    #region Freeze

    /// <summary>
    /// A capture begun, then the relations, money, a variable and the clans changed, then finished, writes the very bytes a synchronous capture made
    /// before the changes wrote. Catches a part of the tail that reads the live world when it is finished (a relation, a clan's money, a variable, the
    /// clans' list) instead of what it was when the capture began. The control: a synchronous capture after the changes differs, so the changes reach
    /// the file where they are not frozen.
    /// </summary>
    [Fact]
    public void A_finish_after_the_world_changed_writes_what_a_capture_before_the_changes_wrote()
    {
        var game = Started();
        using var world = game.World;
        var reference = Files(Synchronous(game));

        var pending = SaveCapture.BeginState(world, game.Data, Clock, null, null, null);
        ChangeTail(game);
        var frozen = Files(pending.Finish());

        AssertSameFiles(reference, frozen);
        Assert.Equal(77, world.Variables.Value(game.Data.Db, VariableId));
        AssertFilesDiffer(reference, Files(Synchronous(game)));
    }

    /// <summary>
    /// The same with the tail finished on another thread while the world ticks on, which is how a server runs it.
    /// </summary>
    [Fact]
    public async Task A_finish_on_a_worker_while_the_world_ticks_writes_what_a_capture_before_the_changes_wrote()
    {
        var game = Started();
        using var world = game.World;
        var reference = Files(Synchronous(game));

        var pending = SaveCapture.BeginState(world, game.Data, Clock, null, null, null);
        var finishing = Task.Run(pending.Finish);
        ChangeTail(game);
        world.RunTicks(20);

        AssertSameFiles(reference, Files(await finishing));
    }

    /// <summary>
    /// <see cref="PendingCapture.Finish"/> writes the held-back part of the save once: a second call would write the memories, variables and clans'
    /// rows again onto a finished save, so it throws and the save is left as the first call made it.
    /// </summary>
    [Fact]
    public void Finish_called_twice_throws()
    {
        var game = Started();
        using var world = game.World;
        var pending = SaveCapture.BeginState(world, game.Data, Clock, null, null, null);
        Assert.False(pending.IsFinished);

        pending.Finish();

        Assert.True(pending.IsFinished);
        Assert.Throws<InvalidOperationException>(() => pending.Finish());
    }

    #endregion

    #region Comparison

    /// <summary>
    /// Fails unless both folders hold the same files with the same bytes.
    /// </summary>
    static void AssertSameFiles(Dictionary<string, byte[]> expected, Dictionary<string, byte[]> actual)
    {
        Assert.Equal(expected.Keys.Order(), actual.Keys.Order());
        foreach (var (path, bytes) in expected) Assert.True(bytes.AsSpan().SequenceEqual(actual[path]), $"{path} differs");
    }

    /// <summary>
    /// Fails when both folders hold the same files with the same bytes.
    /// </summary>
    static void AssertFilesDiffer(Dictionary<string, byte[]> first, Dictionary<string, byte[]> second)
    {
        bool same = first.Keys.Order().SequenceEqual(second.Keys.Order()) && first.All(f => f.Value.AsSpan().SequenceEqual(second[f.Key]));
        Assert.False(same, "the changes did not reach a capture made after them");
    }

    #endregion
}
