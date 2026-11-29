using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Population;
using Meitou.Simulation.Saving;
using static Meitou.Tests.Save.SaveSamples;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Faction campaigns (docs/game/factions-squads-towns.md "Campaigns", docs/simulation.md "Off-screen tier").
/// </summary>
public class CampaignTests(ITestOutputHelper output)
{
    /// <summary>
    /// The falloff and the roll chance at and between the ranges, with and without the chance multipliers.
    /// </summary>
    [Fact]
    public void A_rolls_chance_is_a_quarter_of_the_daily_chance_falling_off_linearly_from_range_near_to_range_far()
    {
        var c = new CampaignData { Id = "c", Name = "c", DisplayName = "c", ChancePerDay = 0.4f, RangeNear = 25000, RangeFar = 90000 };

        Assert.Equal(1, CampaignData.Falloff(10000, 25000, 90000));
        Assert.Equal(1, CampaignData.Falloff(25000, 25000, 90000));
        Assert.Equal(0.5f, CampaignData.Falloff(57500, 25000, 90000), 5);
        Assert.Equal(0, CampaignData.Falloff(90001, 25000, 90000));
        Assert.Equal(1, CampaignData.Falloff(1e6f, 25000, 0));   // no range far: no falloff
        Assert.Equal(0.1f, c.RollChance(10000, 1), 5);
        Assert.Equal(0.05f * 3, c.RollChance(57500, 3), 5);   // times raidFrequencyMult
        Assert.Equal(0.05f, (c with { IgnoresChanceMults = true }).RollChance(57500, 3), 5);
    }

    /// <summary>
    /// A world and its population system; disposing it disposes the world and its systems.
    /// </summary>
    sealed record Run(SimWorld World, PopulationSystem Population) : IDisposable
    {
        /// <summary>
        /// Disposes the world and then each disposable system.
        /// </summary>
        public void Dispose()
        {
            World.Dispose();
            foreach (var s in World.Systems) (s as IDisposable)?.Dispose();
        }
    }

    /// <summary>
    /// A world of the install's population and the player (and <paramref name="more"/>), two threads.
    /// </summary>
    static Run Start(PopulationData data, PopulationSettings settings, StandardParts more = 0)
    {
        var walk = new OpenGroundWalkability((_, _) => 300);
        var systems = StandardSystems.Build(data, walk,
                new StandardSystemOptions { Parts = StandardParts.Population | StandardParts.Player | more, Population = settings });
        return new Run(new SimWorld(new WorldSettings { Seed = 11, Threads = 2, PublishSnapshots = false }, walk, systems.Systems),
                systems.Population!);
    }

    /// <summary>
    /// With the Fixes option "Raids keep their progress" off (<see cref="PopulationSettings.KeepCampaignClocks"/>, commit <c>86d0af2da</c>), a loaded
    /// campaign ignores Meitou's clock keys, which are still written: its phase starts at the load's hour and its fight clock is not started, as the
    /// original's campaign load <c>FUN_1409c5b80</c> sets them (docs/formats/save.md WAR_SAVESTATE), and its arrival and announcement are not
    /// started either. Catches the option read nowhere (the raid going on where it was) or the keys no longer written while it is off.
    /// </summary>
    [Fact]
    public void With_raids_keep_their_progress_off_a_loaded_raid_restarts_its_clocks()
    {
        var data = SyntheticTown.Data(SyntheticTown.Database(extra: [SyntheticTown.Rec("50-t", Data.Fcs.FcsRecordType.FactionCampaign, "Test raid")]));
        int faction = data.FactionIndex("20-t");
        using var a = Start(data, new PopulationSettings());
        a.World.RunTick();
        double h = a.World.GameHours;
        var raid = new CampaignInstance
        {
            Faction = faction, Id = 1, CampaignId = "50-t", PhaseStart = h - 2, FightStart = h - 1, ArrivedAt = h - 1.5, AnnouncedAt = h - 1.75,
        };
        a.Population.WarOf(faction)!.Actives.Add(raid);
        var game = SaveCapture.Capture(a.World, data, new SaveClock(1, 13, 0));
        var state = game.Factions.Single(f => f.Id == "20-t").War!;

        Assert.Equal((float)(h - 2), state.Floats["meitou phase start c0"]);
        Assert.Equal((float)(h - 1), state.Floats["meitou fight start c0"]);

        using var b = Start(data, new PopulationSettings { KeepCampaignClocks = false });
        SaveLoader.Load(b.World, game, data, new SaveLoadOptions { ApplyRelations = false });
        double loaded = b.World.GameHours;
        b.World.RunTick();
        var again = b.Population.WarOf(faction)!.Actives.Single();

        Assert.Equal(1, again.Id);
        Assert.InRange(again.PhaseStart, loaded, b.World.GameHours);
        Assert.Equal((-1d, -1d, -1d), (again.FightStart, again.ArrivedAt, again.AnnouncedAt));
    }

    /// <summary>
    /// A placed town of the player's faction (Testville given to the player, as a takeover mod or a live transfer does) is a town of the player in
    /// the target rule (<c>CampaignData::vfunc_0</c> reads the town's faction): no target while no player character is in it (Town slot 70), the
    /// town once one is, with the raiders' own town as home; and the outpost a save gives back for it (<see cref="TownTwins.SiteOf"/>)
    /// is the same town, not a second target, while an outpost the player built is one. Catches the target rule going back to outposts only, and
    /// the twin counted twice.
    /// </summary>
    [Fact]
    public void A_placed_town_of_the_players_faction_is_a_raid_target_while_the_player_is_in_it_and_its_saved_outpost_is_not_a_second_one()
    {
        var data = PlayerTownData(SyntheticTown.Rec("50-t", Data.Fcs.FcsRecordType.FactionCampaign, "Test raid"));
        int raiders = data.FactionIndex("20-t");
        using var run = Start(data, new PopulationSettings());
        var (world, population) = (run.World, run.Population);
        world.Player.Faction = data.PlayerFaction;
        var campaign = population.CampaignOf("50-t")!;
        var town = CampaignTown.OfSite(SiteOf(data, "inst"));
        world.Commands.Enqueue(new FocusCommand(SyntheticTown.Centre) { Tick = world.Tick });
        world.RunTicks(15);

        Assert.False(population.FindTarget(world, raiders, campaign, data.PlayerFaction, out _, out _));

        population.SpawnSandbox(world, "2-t", Flat(SyntheticTown.Centre), player: true);
        world.RunTicks(15);

        Assert.True(population.FindTarget(world, raiders, campaign, data.PlayerFaction, out var target, out var home));
        Assert.Equal(town, target);
        Assert.Equal(CampaignTown.OfSite(SiteOf(data, "inst2")), home);

        var twin = world.Buildings.AddTown(SyntheticTown.Centre, data.PlayerFaction);
        twin.SaveTemplate = "30-t";
        twin.SaveInstance = "inst";
        var outpost = world.Buildings.AddTown(SyntheticTown.Centre + new Vector3(4000, 0, 0), data.PlayerFaction);

        Assert.Equal([town, CampaignTown.OfPlayer(outpost.Number)], population.EnemyTowns(world, data.PlayerFaction));
    }

    /// <summary>
    /// A placed town of the player's faction keeps the level the original gives it (Town +0x388, docs/game/factions-squads-towns.md "Campaigns"):
    /// the player's buildings in it change nothing until build mode closes (<see cref="Meitou.Simulation.Construction.BuildModeClosed"/>), which
    /// recalculates the town nearest the camera's focus; the level is saved as the town state's <c>plevel</c>, read back by a load, and saved again
    /// unchanged by the outpost the load gives back for the town. Catches a live count in place of the original's moments, a level lost in the
    /// round trip, and the outpost's writer putting its own count over it (seen in a harness run: 1 saved back as 0).
    /// </summary>
    [Fact]
    public void A_placed_town_of_the_players_faction_takes_its_level_when_build_mode_closes_and_keeps_it_through_a_save_and_a_load()
    {
        var house = SyntheticTown.Rec("80-t", Data.Fcs.FcsRecordType.Building, "House");
        house.References["interior"] = [SyntheticTown.Ref("81-t")];
        var data = PlayerTownData(house, SyntheticTown.Rec("81-t", Data.Fcs.FcsRecordType.Building, "House interior"));
        using var a = Start(data, new PopulationSettings());
        var world = a.World;
        world.Player.Faction = data.PlayerFaction;
        var town = CampaignTown.OfSite(SiteOf(data, "inst"));
        AddHouses(world, data.PlayerFaction, 2);
        world.Commands.Enqueue(new FocusCommand(SyntheticTown.Centre) { Tick = world.Tick });
        world.RunTicks(2);

        Assert.Equal(0, a.Population.LevelOf(world, town));

        world.Commands.Enqueue(new Meitou.Simulation.Construction.BuildModeClosed { Tick = world.Tick });
        world.RunTicks(1);

        Assert.Equal(1, a.Population.LevelOf(world, town));   // two houses with an interior: H > 1

        var game = CaptureTowns(world, data);

        Assert.Equal(1, TownState(game, "inst").Ints["plevel"]);

        using var b = Start(data, new PopulationSettings());
        SaveLoader.Load(b.World, game, data, new SaveLoadOptions { ApplyRelations = false });
        b.World.RunTicks(1);
        var twin = b.World.Buildings.Towns.Single(t => t.SaveInstance == "inst");

        Assert.Equal(1, b.Population.LevelOf(b.World, town));
        Assert.Equal(1, b.Population.TownLevel(b.World, twin.Number));
        Assert.Equal(1, TownState(CaptureTowns(b.World, data), "inst").Ints["plevel"]);
    }

    /// <summary>
    /// A DIALOGUE_LINE's <c>trigger campaign</c> said to the player's side aims at the player-faction town nearest the speaker (<c>FUN_140927bb0</c>,
    /// any kind of town): a speaker standing in its own faction's town far from the player's placed town still sends the campaign at the player's
    /// town. Catches the finder taking towns of other factions (it did once while this was written) or leaving placed towns out.
    /// </summary>
    [Fact]
    public void A_dialogue_campaign_against_the_player_aims_at_the_players_town_and_not_at_a_nearer_town_of_another_faction()
    {
        var data = PlayerTownData(SyntheticTown.Rec("50-t", Data.Fcs.FcsRecordType.FactionCampaign, "Test raid"));
        int folk = data.FactionIndex("20-t");
        using var run = Start(data, new PopulationSettings());
        var (world, population) = (run.World, run.Population);
        world.Player.Faction = data.PlayerFaction;
        var speaker = population.SpawnSandbox(world, "2-t", Flat(SyntheticTown.Far), player: false, faction: folk);
        var hero = population.SpawnSandbox(world, "2-t", Flat(SyntheticTown.Far) + new Vector2(30, 0), player: true);
        world.RunTicks(2);

        Assert.True(population.TriggerFromDialogue(world, speaker, hero, [new CampaignLink("50-t", 0, 0, 100)]));
        Assert.Equal(CampaignTown.OfSite(SiteOf(data, "inst")), population.WarOf(folk)!.Requests.Single().Target);
    }

    /// <summary>
    /// A placed town given to the player's faction has its twin (<see cref="TownTwins"/>) from the first check beat, not from its first save: one
    /// outpost standing for it, named and sized as the town, with the town's <c>is public</c> as its tick (the original's town setup sets +0x380
    /// from it); later beats make no second one, and a save and a load give back one twin with the player's tick. Catches the twin made only by a
    /// load (it was), a second twin per beat or per load, and the twin's 2500 default radius in place of the town's.
    /// </summary>
    [Fact]
    public void A_placed_town_given_to_the_players_faction_has_one_twin_at_once_and_a_save_and_a_load_keep_it_and_its_tick()
    {
        var data = PlayerTownData();
        var site = data.Sites[SiteOf(data, "inst")];
        using var a = Start(data, new PopulationSettings());
        var world = a.World;
        world.Player.Faction = data.PlayerFaction;
        world.Commands.Enqueue(new FocusCommand(SyntheticTown.Centre) { Tick = world.Tick });
        world.RunTicks(15);
        var twin = world.Buildings.Towns.Single();

        Assert.Equal((site.Town.ShownName(), site.Position, site.Town.Radius, site.Town.IsPublic, true),
            (twin.Name, twin.Position, twin.Radius, twin.Public, twin.Twin));
        Assert.Equal(SiteOf(data, "inst"), TownTwins.SiteOf(data, twin));

        world.RunTicks(30);

        Assert.Same(twin, world.Buildings.Towns.Single());

        twin.Public = !site.Town.IsPublic;
        var game = CaptureTowns(world, data);
        using var b = Start(data, new PopulationSettings());
        SaveLoader.Load(b.World, game, data, new SaveLoadOptions { ApplyRelations = false });
        b.World.RunTicks(30);
        var loaded = b.World.Buildings.Towns.Single();

        Assert.Equal(("inst", !site.Town.IsPublic, site.Town.Radius), (loaded.SaveInstance, loaded.Public, loaded.Radius));
    }

    /// <summary>
    /// A wandering trader in a placed town of the player's faction reads the town's tick through its twin (<c>FUN_1402868c0</c> reads the town's
    /// faction and <c>isPublic</c>): while the tick is off it is ready to leave at once, mid-stay, and the next-town draw (<c>FUN_14092c5e0</c>) no
    /// longer offers the town; with it on, it stays out its hours and the draw offers the town once, as itself, never its twin as a town of its
    /// own. Catches the rule reading outposts only (a trader staying on in a closed town), the town's <c>is public</c> read in place of the
    /// player's tick, and the town and its twin both in the draw.
    /// </summary>
    [Fact]
    public void A_trader_leaves_a_closed_placed_town_of_the_players_faction_at_once_and_draws_an_open_one_once_as_the_town()
    {
        var data = PlayerTownData();
        int folk = data.FactionIndex("20-t");
        var testville = CampaignTown.OfSite(SiteOf(data, "inst"));
        var faraway = CampaignTown.OfSite(SiteOf(data, "inst2"));
        using var run = Start(data, new PopulationSettings(), StandardParts.Ai);
        var world = run.World;
        world.Player.Faction = data.PlayerFaction;
        world.Commands.Enqueue(new FocusCommand(SyntheticTown.Centre) { Tick = world.Tick });
        world.RunTicks(15);
        var twin = world.Buildings.Towns.Single();
        var ai = world.SystemOf<Meitou.Simulation.Ai.AiSystem>()!;
        var board = new Meitou.Simulation.Ai.Blackboard([]) { InTown = testville, InTownSince = world.GameHours, TraderWait = 6 };
        CampaignTown Draw(int r) => data.TraderTown(folk, Flat(SyntheticTown.Far), CampaignTown.None, world.Buildings.Towns, (ulong)r << 11);
        HashSet<CampaignTown> Draws() => [.. Enumerable.Range(0, 64).Select(Draw)];

        Assert.False(data.Relations.IsHostile(folk, data.PlayerFaction));

        twin.Public = false;

        Assert.True(ai.ReadyToLeave(world, board));
        Assert.Equal([faraway], Draws());

        twin.Public = true;

        Assert.False(ai.ReadyToLeave(world, board));
        Assert.Equal([faraway, testville], Draws());
    }

    /// <summary>
    /// A <see cref="Meitou.Simulation.Ai.VisitTown"/> naming a placed town's twin sends the trader to the placed town, the town a character there
    /// stands in, so it arrives and its stay starts: a trader standing in Testville is told to visit the twin and is there at once. Catches the
    /// visit aimed at the twin as a town of its own, which no squad is ever in, so the trader never arrived (it did not).
    /// </summary>
    [Fact]
    public void A_visit_to_the_twin_of_a_placed_town_arrives_in_that_town()
    {
        var data = PlayerTownData();
        var testville = CampaignTown.OfSite(SiteOf(data, "inst"));
        using var run = Start(data, new PopulationSettings(), StandardParts.Ai | StandardParts.Movement);
        var (world, population) = (run.World, run.Population);
        world.Player.Faction = data.PlayerFaction;
        world.Commands.Enqueue(new FocusCommand(SyntheticTown.Centre) { Tick = world.Tick });
        world.RunTicks(15);
        var twin = world.Buildings.Towns.Single();
        twin.Public = true;
        var squad = Trader(world, population, data);
        var board = squad.Ai!;
        world.RunTicks(30);

        Assert.Equal(testville, board.InTown);

        world.Commands.Enqueue(new Meitou.Simulation.Ai.VisitTown(squad.Id, twin.Number, 4) { Tick = world.Tick });
        world.RunTicks(100);

        Assert.Equal(testville, board.Destination);
        Assert.False(board.VisitArrivalPending);
        Assert.NotEqual(0, board.TraderState);
    }

    /// <summary>
    /// A squad of the folk in Testville running a wandering trader package (signal 16).
    /// </summary>
    static Squad Trader(SimWorld world, PopulationSystem population, PopulationData data)
    {
        var trader = new Meitou.Data.Gameplay.Ai.AiPackage { Id = "trader", Name = "trader", Signal = 16, Roles = [[], [], [], [], []] };
        var leader = population.SpawnSandbox(world, "2-t", Flat(SyntheticTown.Centre), player: false, faction: data.FactionIndex("20-t"));
        var squad = world.Squads.Find(world.Characters.Cold(leader.Slot)!.SquadId)!;
        squad.Ai = new Meitou.Simulation.Ai.Blackboard([new Meitou.Data.Gameplay.Ai.SlottedPackage(0, trader)]);
        Assert.True(squad.Ai.Resume(trader));
        return squad;
    }

    /// <summary>
    /// The synthetic world with its second town (<c>inst2</c>, Faraway, the folk's) and Testville (<c>inst</c>) given to the player's faction.
    /// </summary>
    static PopulationData PlayerTownData(params Data.Fcs.FcsRecord[] extra) =>
        SyntheticTown.Data(SyntheticTown.Database(roaming: true, extra: extra,
                changeTown: t => t.References["faction"] = [SyntheticTown.Ref("204-gamedata.base")]));

    /// <summary>
    /// The index of the placed town with instance id <paramref name="instance"/>.
    /// </summary>
    static int SiteOf(PopulationData data, string instance) => data.Sites.Single(s => s.InstanceId == instance).Index;

    /// <summary>
    /// The X/Z of a position.
    /// </summary>
    static Vector2 Flat(Vector3 p) => new(p.X, p.Z);

    /// <summary>
    /// <paramref name="count"/> finished houses (<c>80-t</c>) of <paramref name="faction"/> in Testville.
    /// </summary>
    static void AddHouses(SimWorld world, int faction, int count)
    {
        for (int i = 0; i < count; i++)
        {
            var at = SyntheticTown.Centre + new Vector3(40 * i, 0, 0);
            world.Buildings.Add(new Meitou.Simulation.Construction.BuildSite
            {
                Id = $"house{i}", Record = "80-t", Position = at, Owner = faction, Materials = [], Complete = true,
            });
        }
    }

    /// <summary>
    /// A save of the world with both synthetic towns placed.
    /// </summary>
    static Meitou.Data.Save.SaveGame CaptureTowns(SimWorld world, PopulationData data) =>
        SaveCapture.Capture(world, data, new SaveClock(1, 13, 0), options: new SaveCaptureOptions
        {
            Placements =
            [
                new Meitou.Data.World.TownPlacement("inst", "30-t", SyntheticTown.Centre, null),
                new Meitou.Data.World.TownPlacement("inst2", "31-t", SyntheticTown.Far, null),
            ],
        });

    /// <summary>
    /// The town state of placed town <paramref name="instance"/> in <paramref name="game"/>.
    /// </summary>
    static Data.Fcs.FcsRecord TownState(Meitou.Data.Save.SaveGame game, string instance) =>
        game.Towns.First(t => !t.IsNest && t.Instance == instance).Record;

    /// <summary>
    /// A raid on a player outpost from the roll to its removal, saved and loaded while it is at the target.
    /// </summary>
    [Fact, Slow]
    public void A_raid_on_a_player_outpost_gathers_travels_wins_and_is_removed_and_a_save_in_the_middle_keeps_it()
    {
        const float distance = 12000;

        Assert.SkipWhen(InstallData.Install is null, "Kenshi install not found");

        var levels = InstallData.Levels!;
        var data = PopulationData.Create(InstallData.FullLoadOrder!, levels.Towns());
        var settings = new PopulationSettings { RaidFrequencyMult = 1000 };   // every roll passes
        using var run = Start(data, settings);
        var (world, population) = (run.World, run.Population);
        world.Player.Faction = data.PlayerFaction;

        // The outpost Distance from the picked town, far enough that the player's watcher there does not load the raiders' town.
        var pick = PickAssault(data, population);

        Assert.NotNull(pick);

        var (faction, campaign, home) = pick.Value;
        var outpost = world.Buildings.AddTown(home.Position + new Vector3(distance, 0, 0), data.PlayerFaction);

        // A roll aims only at a player town one of the player's characters is in (Town slot 70); one stands there until the raid sets out.
        string human = Greenlander(data);
        var watcher = population.SpawnSandbox(world, human, new Vector2(outpost.Position.X, outpost.Position.Z), player: true);
        output.WriteLine($"{data.Factions[faction].Name}: {campaign.Name} ({campaign.NumForces} men) against an outpost by {home.Town.Name}");

        world.RunTicks(15);
        var war = population.Wars[faction];
        foreach (var m in population.Wars) m.UpdateTime = m == war ? 0 : 1e9;   // only this faction rolls, at once

        // The roll starts it: squads gathered beyond the men needed, the warning posted.
        // one war manager runs per tick at a wrapping cursor (FUN_1402e74f0), so the roll waits up to one lap
        Assert.True(RunUntil(world, () => war.Actives.Count > 0, 300 + population.Wars.Count));

        // The watcher leaves and the camera looks far off, so the raid travels and fights unloaded as before.
        int watchers = world.Characters.Cold(watcher.Slot)!.SquadId;
        world.Characters.Remove(watcher);
        world.Squads.Remove(watchers);
        world.Commands.Enqueue(new FocusCommand(outpost.Position + new Vector3(0, 0, 60000)) { Tick = world.Tick + 1 });
        var inst = war.Actives[0];

        Assert.Equal(CampaignTown.OfPlayer(outpost.Number), inst.Target);
        Assert.True(inst.Men > inst.Required && inst.Platoons.Count > 0);
        Assert.All(inst.Platoons, id => Assert.Same(inst, world.Platoons.Find(id)!.Campaign));

        var messages = world.TakeMessages();

        Assert.Contains(messages, m => m.StartsWith("Warning: ") && m.EndsWith(" moving towards " + outpost.Name));
        Assert.NotEqual(0, war.Known.Single(k => k.Id == inst.CampaignId).LastStart);

        // Travel: the leader reaches the outpost, the others follow it.
        Assert.True(RunUntil(world, () => inst.Phase == 1, 60_000));

        output.WriteLine($"arrived after {world.GameHours - 37:0.00} h with {inst.Platoons.Count} squad(s)");
        var leaderAt = world.Platoons.Find(inst.Leader)!.Position;

        Assert.True(Vector2.Distance(leaderAt, new Vector2(outpost.Position.X, outpost.Position.Z)) <= 0.8f * outpost.Radius);

        SaveAndLoadKeepTheCampaign(world, data, levels, settings, faction, inst);

        // Unloaded, nobody fights: the assault wins after 4 h, then is removed 3 h later and its squads go home.
        Assert.True(RunUntil(world, () => inst.Phase == 2, 4 * 3300 + 2 * population.Wars.Count));
        Assert.Contains(world.TakeMessages(), m => m.EndsWith(" against " + outpost.Name + " has ended"));

        var squads = inst.Platoons.ToList();

        Assert.True(RunUntil(world, () => war.Actives.Count == 0, 3 * 3300 + 2 * population.Wars.Count));
        Assert.All(squads, id => Assert.Null(world.Platoons.Find(id)?.Campaign));

        output.WriteLine($"ended after {world.GameHours - 37:0.00} h; "
                + $"follow-ups queued: {string.Join(", ", population.Wars.SelectMany(m => m.Requests).Select(r => r.CampaignId))}");
        if (campaign.VictoryTriggers.Sum(t => t.V2) >= 100)
        {
            Assert.NotEmpty(population.Wars.SelectMany(m => m.Requests));
        }
    }

    /// <summary>
    /// A hostile town assault from a faction with a town, needing no leader or population and passing its world states as a new game answers
    /// them, whose squads plan someone then: the faction, the campaign and the town; null when there is none.
    /// </summary>
    static (int Faction, CampaignData C, TownSite Town)? PickAssault(PopulationData data, PopulationSystem population)
    {
        bool Makes(CampaignData c) => c.SquadsToUse.All(e => data.Db.Find(e.Id) is { } r && SquadFactory.IsTemplate(r) && SquadFactory.Plan(data.Db,
                SquadTemplate.From(r), 1, 1, 1, population.States).TotalMembers > 0);
        (int Faction, CampaignData C, TownSite Town)? pick = null;
        for (int f = 0; f < data.Factions.Count && pick is null; f++)
        {
            var town = data.Sites.FirstOrDefault(s => data.SiteFactions[s.Index] == f && s.Town.Type is not (TownType.NestMarker or TownType.Null));
            if (town is null) continue;
            foreach (var link in data.Factions[f].Campaigns)
            {
                if (population.CampaignOf(link.Id) is { TerritorialTriggers: true, IsHostile: true, Key: CampaignKey.AssaultTown, HasPt2: true,
                        TargetPopulationMin: 0, TargetTechLevel: 0, IgnoresChanceMults: false, SpecialLeaders.Count: 0, SquadsToUse.Count: > 0 } c
                    && c.WorldStates.All(s => IWorldStates.Passes(population.States, data.Db, s.Key, s.Value ? 1 : 0)) && Makes(c))
                {
                    pick = (f, c, town);
                    break;
                }
            }
        }
        return pick;
    }

    /// <summary>
    /// A Greenlander character record with stats.
    /// </summary>
    static string Greenlander(PopulationData data) =>
        data.Db.OfType(Data.Fcs.FcsRecordType.Character)
            .First(r => r.GetReferences("race").Any(x => x.Values.Value0 > 0 && data.Db.Find(x.TargetStringId)?.BaseName == "Greenlander")
                    && r.GetReferences("stats").Count > 0).StringId;

    /// <summary>
    /// Runs the world 150 ticks at a time until <paramref name="done"/> or past <paramref name="ticks"/>; returns <paramref name="done"/>.
    /// </summary>
    static bool RunUntil(SimWorld world, Func<bool> done, int ticks)
    {
        for (int t = 0; t < ticks && !done(); t += 150) world.RunTicks(150);
        return done();
    }

    /// <summary>
    /// A save at the target and a load: the same campaign, phase and squads (the phase timer starts again).
    /// </summary>
    static void SaveAndLoadKeepTheCampaign(SimWorld world, PopulationData data, Meitou.Data.World.WorldLevelData levels, PopulationSettings settings,
            int faction, CampaignInstance inst)
    {
        var game = SaveCapture.Capture(world, data, new SaveClock(1, 13, 0),
                options: new SaveCaptureOptions { Placements = [.. levels.Towns()], Seed = 3 });
        var state = game.Factions.Single(f => f.Id == data.Factions[faction].Id).War!;

        Assert.Equal(1, state.Ints["num actives"]);
        Assert.Equal(inst.CampaignId, state.Strings["dat c0"]);
        Assert.Equal(inst.Platoons.Count, state.Ints["num plats"]);

        using (var back = Start(data, settings))
        {
            SaveLoader.Load(back.World, game, data, new SaveLoadOptions { ApplyRelations = false });
            back.World.RunTicks(15);
            var again = back.Population.Wars[faction].Actives.Single();

            Assert.Equal((inst.CampaignId, inst.Id, 1, inst.Reached), (again.CampaignId, again.Id, again.Phase, again.Reached));
            Assert.Equal(inst.Platoons.Select(id => world.Platoons.Find(id)!.TemplateId).Order(),
                    again.Platoons.Select(id => back.World.Platoons.Find(id)!.TemplateId).Order());
            Assert.Equal(CampaignTown.OfPlayer(1), again.Target);
            Assert.Equal(inst.Home, again.Home);
        }
    }
}
