using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.Gameplay;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;
using Meitou.Simulation.Saving;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// What the clans' sidecar keeps beyond the clan itself (docs/formats/save.md "Clans"): the player ids bound to factions, a clan's research,
/// formation, camps, outposts and buildings, the slaves it owns and what squads remember of it. Each survives a save and a load, and the original's
/// files still never name the clan.
/// </summary>
public class ClanSaveExtrasTests : IDisposable
{
    #region Setup

    /// <summary>
    /// The clan's id.
    /// </summary>
    const string ClanId = "extras-clan";

    /// <summary>
    /// The player id of the clan's player.
    /// </summary>
    const string PlayerId = "player-b";

    /// <summary>
    /// A research the clan has finished.
    /// </summary>
    const string Study = "extras-study";

    /// <summary>
    /// A research bench of tech level 1 with an interior, which can be a faction's home.
    /// </summary>
    const string Hut = "extras-hut";

    /// <summary>
    /// A rock a clan can work.
    /// </summary>
    const string Rock = "extras-rock";

    /// <summary>
    /// The clan's money, changed from what its start gave so a clan started again would show.
    /// </summary>
    const long ClanMoney = 777;

    /// <summary>
    /// The wild site number of the camp the clan knows.
    /// </summary>
    const int CampSite = 5;

    /// <summary>
    /// What the clan knows of its camp.
    /// </summary>
    const TownKnowledge CampKnown = TownKnowledge.Discovered | TownKnowledge.Explored;

    /// <summary>
    /// Where the clan's outpost and building stand.
    /// </summary>
    static readonly Vector3 OutpostAt = new(1200, 300, 2100);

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
    /// A started game in the free clans mode with a clan joined by <see cref="PlayerId"/>, and what the tests give the clan: <c>Slave</c> is one
    /// of its characters, <c>Building</c> the id of its building (a research bench) in its outpost and <c>Rock</c> the id of the rock it works.
    /// </summary>
    sealed record Game(SimWorld World, PopulationData Data, PlayerFaction Clan, CharacterId Slave, string Building, string Rock);

    /// <summary>
    /// Starts the game, lets the clan join and gives it research, a formation, a camp, an outpost with a building, a slave and a place in the host
    /// squad's memory.
    /// </summary>
    static Game Started()
    {
        var research = SyntheticTown.Rec(Study, FcsRecordType.Research, "Extras Study");
        var benchFunction = SyntheticTown.Rec("extras-bench-fn", FcsRecordType.BuildingFunctionality, "Bench function");
        benchFunction.Ints["function"] = MachineData.ResearchFunction;
        benchFunction.Ints["tech level"] = 1;
        var hut = SyntheticTown.Rec(Hut, FcsRecordType.Building, "Extras Hut");
        hut.References["interior"] = [SyntheticTown.Ref("extras-interior")];
        hut.References["functionality"] = [SyntheticTown.Ref("extras-bench-fn")];
        hut.Bools["has inventory"] = true;
        hut.Ints["storage size width"] = 4;
        hut.Ints["storage size height"] = 4;
        var rockFunction = SyntheticTown.Rec("extras-rock-fn", FcsRecordType.BuildingFunctionality, "Rock function");
        rockFunction.Ints["function"] = MachineData.MineFunction;
        rockFunction.Floats["production mult"] = 0.05f;
        rockFunction.References["produces"] = [SyntheticTown.Ref("extras-ore", 10)];
        var ore = SyntheticTown.Rec("extras-ore", FcsRecordType.Item, "Extras Ore");
        var rock = SyntheticTown.Rec(Rock, FcsRecordType.Building, "Extras Rock");
        rock.References["functionality"] = [SyntheticTown.Ref("extras-rock-fn")];
        var db = SyntheticTown.Database(anatomy: true, items: true, extra: [research, benchFunction, hut, rockFunction, ore, rock]);
        var data = SyntheticTown.Data(db);
        var world = NewWorld(data, out var hostSquad);

        Give(world, new PlayerModeCommand(PlayerMode.FreeClans) { Tick = world.Tick });
        Give(world, new SeatJoinCommand(ClanId, "Extras", "Test start") { Tick = world.Tick, PlayerId = PlayerId });
        var seat = world.Players.Seat(1)!;
        var clan = seat.Faction;
        clan.Money = ClanMoney;
        clan.Research.Set(db, [Study]);
        SquadAiKeys.SetFormation(world, clan.Index, (int)SquadFormation.Military, data.Factions);
        clan.KnowCamp(SaveLoader.SavedCamp(data, CampSite, data.Sites[0].Town.Id, CampKnown)!, CampKnown);

        var town = world.Buildings.AddTown(OutpostAt, clan.Index, "Extras Outpost");
        string id = world.Buildings.NewId(WorldLayout.ZoneOf(OutpostAt.X, OutpostAt.Z));
        world.Buildings.Add(new BuildSite { Id = id, Record = Hut, Name = "Extras Hut", Position = OutpostAt, Owner = clan.Index, Town = town.Number,
            Complete = true, Materials = [] });
        string rockId = ProductionSystem.NaturalId(Rock, OutpostAt + new Vector3(50, 0, 0));
        Assert.NotNull(world.SystemOf<ProductionSystem>()!.RestoreRock(world, rockId, clan.Index, town.Number));
        world.RunTicks(3);
        Assert.Equal(1, clan.Research.BenchLevel);

        var members = world.Squads.Find(seat.Squad)!.Members;
        world.SystemOf<DialogueSystem>()!.Memory.Remember(world, hostSquad.Id, members[0], MemoryTag.Captor);
        return new Game(world, data, clan, members[^1], id, rockId);
    }

    /// <summary>
    /// A world of every standard system over <paramref name="data"/> with the game started; <paramref name="hostSquad"/> is the host's squad.
    /// </summary>
    static SimWorld NewWorld(PopulationData data, out Squad hostSquad)
    {
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var systems = SyntheticTown.Standard(data, walk, StandardParts.All, new PopulationSettings { CheckEveryTicks = 1 });
        var world = new SimWorld(new WorldSettings { Seed = 5, Threads = 1, PublishSnapshots = true }, walk, systems.Systems);
        hostSquad = systems.Population!.StartPlayer(world, NewGameStart.From(data.Db.Find("40-t")!));
        world.RunTicks(2);
        return world;
    }

    /// <summary>
    /// A world over <paramref name="data"/> with no game started, for a load.
    /// </summary>
    static SimWorld EmptyWorld(PopulationData data)
    {
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var systems = SyntheticTown.Standard(data, walk, StandardParts.All, new PopulationSettings { CheckEveryTicks = 1 });
        return new SimWorld(new WorldSettings { Seed = 5, Threads = 1, PublishSnapshots = true }, walk, systems.Systems);
    }

    /// <summary>
    /// Gives <paramref name="command"/> now and runs the tick that applies it.
    /// </summary>
    static void Give(SimWorld world, SimCommand command)
    {
        world.Commands.Enqueue(command);
        world.RunTicks(1);
    }

    /// <summary>
    /// Saves the world into a new folder and reads it back from the files.
    /// </summary>
    SaveGame SaveAndRead(SimWorld world, PopulationData data, out string folder)
    {
        var save = SaveCapture.Capture(world, data, new SaveClock(1, 12, 0));
        folder = Path.Combine(Path.GetTempPath(), "meitou_clanextras_" + Guid.NewGuid().ToString("N")[..8]);
        _folders.Add(folder);
        save.Write(folder);
        return SaveGame.Load(folder);
    }

    /// <summary>
    /// Makes two characters slaves of the clan just before a save, as a tick would free them: one of the clan's own and one of the host's, whose
    /// state is in the original's platoon files.
    /// </summary>
    static void Enslave(Game game)
    {
        var world = game.World;
        var hostMember = world.Squads.Find(world.Players.Seat(0)!.Squad)!.Members[0];
        foreach (var id in new[] { game.Slave, hostMember })
        {
            var slave = world.Characters.Cold(id.Slot)!;
            (slave.SlaveState, slave.SlaveOwner) = (1, game.Clan.Index);
        }
    }

    /// <summary>
    /// Saves <paramref name="game"/> as it is and loads the save into a new world over the same data (which drops the clans of its relation table
    /// first, so the saved world must not run on). The clan's slaves are made just before the save (<see cref="Enslave"/>).
    /// </summary>
    (SimWorld World, PlayerFaction Clan) RoundTrip(Game game)
    {
        Enslave(game);
        var save = SaveAndRead(game.World, game.Data, out _);

        var world = EmptyWorld(game.Data);
        SaveLoader.Load(world, save, game.Data);
        return (world, world.Players.Of(game.Data.Relations.IndexOf(ClanId))!);
    }

    #endregion

    #region Player ids

    /// <summary>
    /// A player id bound to a clan seats that clan again after a load, as it stands, under the name it joins with now: no clan is founded or started
    /// again (its money is the saved one), and the id seated twice gets no second seat. Catches a binding that is not saved, a join that founds a
    /// second clan, and a binding kept by name.
    /// </summary>
    [Fact]
    public void A_bound_player_id_is_seated_on_its_clan_after_a_load()
    {
        var game = Started();
        using var original = game.World;
        var (world, clan) = RoundTrip(game);
        using var loaded = world;
        Assert.Single(world.Players.Seats);

        Give(world, new SeatJoinCommand("another-clan", "Another", "Test start") { Tick = world.Tick, PlayerId = PlayerId, PlayerName = "renamed" });

        Assert.Equal(2, world.Players.Seats.Count);
        Assert.Same(clan, world.Players.Seat(1)!.Faction);
        Assert.Equal(PlayerId, world.Players.Seat(1)!.PlayerId);
        Assert.Equal("renamed", world.Players.Seat(1)!.Name);
        Assert.Equal(ClanMoney, clan.Money);
        Assert.Equal(1, game.Data.Relations.ClanCount);

        Give(world, new SeatJoinCommand { Tick = world.Tick, PlayerId = PlayerId });

        Assert.Equal(2, world.Players.Seats.Count);
    }

    /// <summary>
    /// A game with no clan and no player id writes no sidecar at all, so the single player's saves are as before.
    /// </summary>
    [Fact]
    public void A_game_without_clans_or_player_ids_writes_no_sidecar()
    {
        var db = SyntheticTown.Database(anatomy: true, items: true);
        var data = SyntheticTown.Data(db);
        using var world = NewWorld(data, out _);

        var save = SaveAndRead(world, data, out string folder);

        Assert.Null(save.Clans);
        Assert.False(Directory.Exists(Path.Combine(folder, SaveFolder.ClansDirectory)));
    }

    #endregion

    #region A clan's state

    /// <summary>
    /// A clan's finished research, formation and camps come back, and its first faction's research and camps are not touched. Catches a clan's
    /// research kept only in the first faction's list, and camps or a formation lost with the sidecar.
    /// </summary>
    [Fact]
    public void A_clans_research_formation_and_camps_survive_a_load()
    {
        var game = Started();
        using var original = game.World;
        var (world, clan) = RoundTrip(game);
        using var loaded = world;

        Assert.True(clan.Research.IsDone(Study));
        Assert.False(world.Research.IsDone(Study));
        Assert.Equal((int)SquadFormation.Military, SquadAiKeys.FormationOf(world, clan.Index, game.Data.Factions));
        var camp = Assert.Single(clan.Camps);
        Assert.Equal((CampSite, CampKnown), (camp.Site, camp.Known));
        Assert.Empty(world.Player.Camps);
    }

    /// <summary>
    /// The slaves a clan owns, one of its own characters and one of the host's, are still the clan's after a load, though the original's file cannot
    /// name the clan. Catches an owner lost, which would free the slave at its first update.
    /// </summary>
    [Fact]
    public void A_clan_owned_slave_keeps_its_owner()
    {
        var game = Started();
        using var original = game.World;
        var (world, clan) = RoundTrip(game);
        using var loaded = world;

        var slaves = Characters(world).Where(c => c.SlaveState != 0).ToList();
        Assert.Equal(2, slaves.Count);
        Assert.All(slaves, slave => Assert.Equal((byte)1, slave.SlaveState));
        Assert.All(slaves, slave => Assert.Equal(clan.Index, slave.SlaveOwner));
    }

    /// <summary>
    /// What the host's squad remembers of the clan's character is still its memory of that clan after a load. Catches memory rows that are not
    /// saved or are read back as the host's own.
    /// </summary>
    [Fact]
    public void What_a_squad_remembers_of_a_clan_survives_a_load()
    {
        var game = Started();
        using var original = game.World;
        var (world, clan) = RoundTrip(game);
        using var loaded = world;
        var hostSquad = world.Squads.Find(world.Player.Squad)!;
        var memory = world.SystemOf<DialogueSystem>()!.Memory;
        var remembered = world.Squads.All.First(s => s.Faction == clan.Index).Members[0];

        Assert.Equal(1u << MemoryTag.Captor, memory.Find(world, hostSquad.Id, remembered)!.Long);
        Assert.Null(memory.Snapshot(hostSquad.Id)!.Player);
    }

    #endregion

    #region A clan's buildings

    /// <summary>
    /// A clan's outpost, the research bench in it and the rock it works come back with the clan: the bench works for the clan alone, the rock is
    /// the clan's claim in the new outpost, and the clan finds its home again (nothing saves the home: it is the first building of the faction that
    /// can be one, found at the first ticks). Catches buildings dropped from the sidecar, an outpost whose number changed under its building or
    /// rock, a bench that works for the first faction, and a home the clan does not find again.
    /// </summary>
    [Fact]
    public void A_clans_outpost_bench_and_rock_survive_a_load_and_its_home_is_found_again()
    {
        var game = Started();
        using var original = game.World;
        Assert.Equal(game.Building, game.Clan.Home);
        var (world, clan) = RoundTrip(game);
        using var loaded = world;

        var town = Assert.Single(world.Buildings.Towns, t => t.Owner == clan.Index);
        var site = world.Buildings.Find(game.Building)!;
        Assert.Equal(("Extras Outpost", Hut, clan.Index, town.Number), (town.Name, site.Record, site.Owner, site.Town));
        Assert.True(site.Complete);
        Assert.Equal((clan.Index, town.Number), world.SystemOf<ProductionSystem>()!.RockClaim(game.Rock));

        world.RunTicks(3);

        Assert.Equal(game.Building, clan.Home);
        Assert.Null(world.Players.Factions[0].Home);
        Assert.Equal(1, clan.Research.BenchLevel);
        Assert.Equal(0, world.Research.BenchLevel);
    }

    /// <summary>
    /// A level building a clan bought is the clan's after a load (bought, its owner the clan, not the level's or the first faction's), and nothing
    /// outside the sidecar names the clan. Catches a clan's purchase that is lost, or loads as the first faction's.
    /// </summary>
    [Fact]
    public void A_level_building_a_clan_bought_is_the_clans_after_a_load()
    {
        var (data, house) = HousePurchaseTests.Setup();
        using var world = new SimWorld(new WorldSettings { Seed = 1 }, new OpenGroundWalkability((_, _) => 0),
            [new PlayerSystem(), new LockSystem(GameConstants.FromDatabase(data.Db), Meitou.Simulation.Bodies.BodyOptions.Default)]);
        world.Player.Faction = data.PlayerFaction;
        var clan = Clans.Add(world, data, ClanId, "Extras")!;
        var seat = world.Players.AddSeat(clan, PlayerId);
        clan.Money = 20000;
        world.Fixtures.RegisterSite(world, data, 0);
        Give(world, new BuyBuilding(house.Key, 12800) { Tick = world.Tick, Seat = seat.Id });
        Assert.Equal(clan.Index, world.Fixtures.PropertyOwner(house.Key));

        var save = SaveAndRead(world, data, out string folder);

        var property = Assert.Single(Assert.Single(save.Clans!.Clans).Properties);
        Assert.Equal(house.Key, property.Building);
        Assert.Empty(NamingClan(folder));

        using var loaded = new SimWorld(new WorldSettings { Seed = 1 }, new OpenGroundWalkability((_, _) => 0),
            [new PlayerSystem(), new LockSystem(GameConstants.FromDatabase(data.Db), Meitou.Simulation.Bodies.BodyOptions.Default)]);
        loaded.Player.Faction = data.PlayerFaction;
        SaveLoader.Load(loaded, save, data);
        loaded.Fixtures.RegisterSite(loaded, data, 0);

        Assert.Equal(data.Relations.IndexOf(ClanId), loaded.Fixtures.PropertyOwner(house.Key));
        Assert.Contains(house.Key, loaded.Fixtures.OwnedProperties(data.Relations.IndexOf(ClanId)));
        Assert.DoesNotContain(house.Key, loaded.Fixtures.OwnedProperties(data.PlayerFaction));
        Assert.Null(loaded.Fixtures.SalePrice(house.Key, data.PlayerFaction));   // bought: not for sale again
    }

    #endregion

    #region The original's files

    /// <summary>
    /// With all of that in the game, the original's files (<c>quick.save</c>, <c>platoon/</c>, <c>zone/</c>) name neither the clan nor the player id
    /// bound to it, and the sidecar names both. Catches a clan's building, slave, research or memory written under its id into the original's files.
    /// </summary>
    [Fact]
    public void The_originals_files_never_name_the_clan_with_its_extra_state()
    {
        var game = Started();
        using var original = game.World;
        Enslave(game);

        SaveAndRead(game.World, game.Data, out string folder);

        Assert.Empty(NamingClan(folder));
        string sidecar = File.ReadAllText(Path.Combine(folder, SaveFolder.ClansName));
        Assert.Contains(ClanId, sidecar);
        Assert.Contains(PlayerId, sidecar);
    }

    /// <summary>
    /// The files outside the sidecar that name the clan or its player id.
    /// </summary>
    static List<string> NamingClan(string folder) => Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
        .Where(f => !Path.GetRelativePath(folder, f).StartsWith(SaveFolder.ClansDirectory, StringComparison.Ordinal))
        .Where(f => File.ReadAllText(f, System.Text.Encoding.Latin1) is var text && (text.Contains(ClanId) || text.Contains(PlayerId)))
        .ToList();

    /// <summary>
    /// The living characters of a loaded world.
    /// </summary>
    static List<CharacterCold> Characters(SimWorld world)
    {
        var table = world.Characters;
        var found = new List<CharacterCold>();
        for (int slot = 0; slot < table.HighWater; slot++)
        {
            if (table.Cold(slot) is { DiedTick: < 0 } cold && table.Previous[slot].Alive) found.Add(cold);
        }

        return found;
    }

    #endregion
}
