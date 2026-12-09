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
/// Clans through a save and a load (docs/formats/save.md "Clans"): the clans, their characters and their faction state live in the
/// <c>meitou-factions</c> sidecar, and the original's files keep only what the original knows.
/// </summary>
public class ClanSaveTests : IDisposable
{
    #region Setup

    /// <summary>
    /// The clan's id.
    /// </summary>
    const string ClanId = "save-clan";

    /// <summary>
    /// The clan's name.
    /// </summary>
    const string ClanName = "Save Clan";

    /// <summary>
    /// The clan's money.
    /// </summary>
    const long ClanMoney = 777;

    /// <summary>
    /// The relation of <see cref="Game.Other"/> towards the clan, set in play.
    /// </summary>
    const float ClanRelation = 42;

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
    /// A started game with a clan: the data it shares with every world loaded from it, the world, the clan's number, the characters it was founded
    /// with, how many characters stay the player's and a game data faction the clan has a relation and a rank with.
    /// </summary>
    sealed record Game(SimWorld World, PopulationData Data, int Clan, IReadOnlyList<CharacterId> Founders, int PlayerCharacters, int Other);

    /// <summary>
    /// A synthetic town with a started game, the free clans mode and a clan founded from the last two of the start's characters, with some money, a
    /// relation change, a raised rank and a treaty with the player faction.
    /// </summary>
    static Game Founded()
    {
        var db = SyntheticTown.Database(anatomy: true, items: true);
        var data = SyntheticTown.Data(db);
        var world = NewWorld(data);
        var squad = world.SystemOf<PopulationSystem>()!.StartPlayer(world, NewGameStart.From(db.Find("40-t")!));
        world.RunTicks(2);

        var founders = squad.Members.Skip(squad.Members.Count - 2).ToList();
        world.Players.Mode = PlayerMode.FreeClans;
        world.Commands.Enqueue(new FoundClanCommand(ClanId, ClanName, founders) { Tick = world.Tick });
        world.RunTicks(1);

        var relations = data.Relations;
        int clan = relations.IndexOf(ClanId);
        int other = Enumerable.Range(0, relations.Count).First(f => f != relations.PlayerFaction);
        world.Players.Of(clan)!.Money = ClanMoney;
        relations.Set(other, clan, ClanRelation);
        relations.RaiseRankOf(clan, other, 0);
        relations.SetTreaty(relations.PlayerFaction, clan, FactionTreaty.Allied);
        world.RunTicks(5);
        return new Game(world, data, clan, founders, PlayerCharacters(world, relations.PlayerFaction), other);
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

    /// <summary>
    /// The living characters of faction <paramref name="faction"/>.
    /// </summary>
    static List<CharacterCold> Characters(SimWorld world, int faction)
    {
        var table = world.Characters;
        var found = new List<CharacterCold>();
        for (int slot = 0; slot < table.HighWater; slot++)
        {
            if (table.Cold(slot) is { DiedTick: < 0 } cold && cold.Faction == faction && table.Previous[slot].Alive) found.Add(cold);
        }

        return found;
    }

    /// <summary>
    /// How many living characters the faction <paramref name="faction"/> has.
    /// </summary>
    static int PlayerCharacters(SimWorld world, int faction) => Characters(world, faction).Count;

    /// <summary>
    /// Saves the world as a game made from nothing (or from <paramref name="loaded"/>) into a new folder and reads it back from the files.
    /// </summary>
    SaveGame SaveAndRead(SimWorld world, PopulationData data, LoadedSave? loaded, out string folder)
    {
        var save = SaveCapture.Capture(world, data, new SaveClock(1, 12, 0), loaded);
        folder = Path.Combine(Path.GetTempPath(), "meitou_clansave_" + Guid.NewGuid().ToString("N")[..8]);
        _folders.Add(folder);
        save.Write(folder);
        return SaveGame.Load(folder);
    }

    /// <summary>
    /// Loads <paramref name="save"/> into a new world over <paramref name="data"/>; the load drops the clans of the data's relation table first, so
    /// the world it was saved from must not run on.
    /// </summary>
    static (SimWorld World, LoadedSave Loaded) Load(SaveGame save, PopulationData data)
    {
        var world = NewWorld(data);
        return (world, SaveLoader.Load(world, save, data));
    }

    /// <summary>
    /// Checks that <paramref name="world"/> (loaded over <paramref name="game"/>'s data) has the clan as <paramref name="game"/> had it: number,
    /// name, money, relation, rank, treaty, mode, its characters in a squad of its own, and the player's characters still the player's.
    /// </summary>
    static void AssertClan(SimWorld world, Game game, IReadOnlyList<string> clanNames)
    {
        var relations = game.Data.Relations;
        int clan = relations.IndexOf(ClanId);

        Assert.Equal(game.Clan, clan);
        Assert.Equal(ClanName, relations.Record(clan).Name);
        Assert.Equal(PlayerMode.FreeClans, world.Players.Mode);
        Assert.Same(world.Players.Factions[1], world.Players.Of(clan));
        Assert.Equal(ClanMoney, world.Players.Of(clan)!.Money);
        Assert.Equal(ClanRelation, relations.Get(game.Other, clan));
        Assert.Equal(1, relations.RankOf(clan, game.Other));
        Assert.Equal(FactionTreaty.Allied, relations.Treaty(relations.PlayerFaction, clan));

        var members = Characters(world, clan);
        Assert.Equal(clanNames.Order(), members.Select(m => m.Name).Order());
        Assert.All(members, m => Assert.Equal(clan, world.Squads.Find(m.SquadId)?.Faction));
        Assert.Single(members.Select(m => m.SquadId).Distinct());
        Assert.Equal(game.PlayerCharacters, PlayerCharacters(world, relations.PlayerFaction));
    }

    /// <summary>
    /// The names of the clan's living characters.
    /// </summary>
    static List<string> ClanNames(Game game) => Characters(game.World, game.Clan).Select(c => c.Name).ToList();

    #endregion

    #region Round trips

    /// <summary>
    /// A game with a clan, saved and loaded over the same data, keeps the clan's number, name, money, relation, rank and treaty, its characters in a
    /// squad of the clan, and the player's characters the player's. Catches a clan lost in the save, a clan's character that comes back as the
    /// player's (it was written into the player's platoons), and state that is not restored.
    /// </summary>
    [Fact]
    public void A_clan_with_its_characters_and_state_survives_a_save_and_a_load()
    {
        var game = Founded();
        using var original = game.World;
        var names = ClanNames(game);
        Assert.Equal(game.Founders.Count, names.Count);
        var save = SaveAndRead(original, game.Data, null, out _);

        var (restored, _) = Load(save, game.Data);
        using var restoredWorld = restored;

        AssertClan(restored, game, names);
    }

    /// <summary>
    /// Save, load, save, load gives the same clan and characters: nothing is duplicated or dropped on the second generation, which starts from the
    /// first one's loaded platoons. Catches the clan's platoons written again beside the loaded ones, or lost when the loaded save carries them on.
    /// </summary>
    [Fact]
    public void Two_generations_keep_the_clan_and_its_characters_once()
    {
        var game = Founded();
        using var original = game.World;
        var names = ClanNames(game);
        var first = SaveAndRead(original, game.Data, null, out _);

        var (second, loaded) = Load(first, game.Data);
        using var secondWorld = second;
        var again = SaveAndRead(second, game.Data, loaded, out _);

        Assert.Single(again.Clans!.Platoons);
        Assert.Equal(names.Count, again.Clans.Platoons[0].Characters.Count);
        Assert.DoesNotContain(again.Platoons, p => p.FactionId == ClanId);

        var (third, _) = Load(again, game.Data);
        using var thirdWorld = third;

        AssertClan(third, game, names);
    }

    #endregion

    #region Without the sidecar and the original's files

    /// <summary>
    /// Without the sidecar the load has no clan and does not throw, and the player faction loads as it did before the clan: its own characters, none
    /// of the clan's. Catches a load that needs the sidecar, or a clan's characters left in the player's files.
    /// </summary>
    [Fact]
    public void A_save_without_the_sidecar_loads_without_the_clan()
    {
        var game = Founded();
        using var original = game.World;
        SaveAndRead(original, game.Data, null, out string folder);
        Directory.Delete(Path.Combine(folder, SaveFolder.ClansDirectory), true);

        var (restored, _) = Load(SaveGame.Load(folder), game.Data);
        using var restoredWorld = restored;

        var relations = game.Data.Relations;
        Assert.Equal(0, relations.ClanCount);
        Assert.Equal(PlayerMode.SharedCoop, restored.Players.Mode);
        Assert.Single(restored.Players.Factions);
        Assert.Equal(game.PlayerCharacters, PlayerCharacters(restored, relations.PlayerFaction));
    }

    /// <summary>
    /// The original's files (<c>quick.save</c>, <c>platoon/</c>, <c>zone/</c>) never name the clan, in a record or as an owner, while the sidecar
    /// holds it and its squad. Catches a clan's thing written under its own id, the player's or none into the original's files.
    /// </summary>
    [Fact]
    public void The_originals_files_never_name_the_clan_and_the_sidecar_does()
    {
        var game = Founded();
        using var original = game.World;
        var save = SaveAndRead(original, game.Data, null, out string folder);

        var named = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(folder, f).StartsWith(SaveFolder.ClansDirectory, StringComparison.Ordinal))
            .Where(f => File.ReadAllText(f, System.Text.Encoding.Latin1).Contains(ClanId));
        Assert.Empty(named);
        Assert.DoesNotContain(save.Platoons, p => p.FactionId == ClanId);
        Assert.DoesNotContain(save.Characters, c => c.OwnerFactionId == ClanId);

        Assert.True(File.Exists(Path.Combine(folder, SaveFolder.ClansName)));
        Assert.Equal(ClanId, Assert.Single(save.Clans!.Clans).Id);
        Assert.All(save.Clans.Platoons[0].Characters, c => Assert.Equal(ClanId, c.OwnerFactionId));
    }

    #endregion
}
