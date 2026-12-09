using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Two human factions against each other (docs/simulation.md "Players", <b>Engine</b>): a rival's sneakers are spotted, an ally's are not; at war
/// they attack on sight, neutral they leave each other be; and no crime or bounty comes between them.
/// </summary>
public class PvpTests
{
    /// <summary>
    /// A started game with every standard system (no town in reach) whose squad's last two members found a clan, the clan's faction and the
    /// treaty between the two set to <paramref name="treaty"/>.
    /// </summary>
    sealed record Game(SimWorld World, PopulationData Data, IReadOnlyList<CharacterId> Members, int Clan) : IDisposable
    {
        /// <summary>
        /// Ends the world.
        /// </summary>
        public void Dispose() => World.Dispose();

        /// <summary>
        /// The character's cold state.
        /// </summary>
        public CharacterCold Cold(CharacterId id) => World.Characters.Cold(id.Slot)!;
    }

    /// <summary>
    /// A turret building (<c>64-t</c>) with a gun of range 500.
    /// </summary>
    static FcsRecord[] TurretRecords()
    {
        var function = SyntheticTown.Rec("92-t", FcsRecordType.BuildingFunctionality, "Turret function");
        function.Ints["function"] = ObjectRanges.TurretFunction;
        function.Floats["use range"] = 10;
        var gun = SyntheticTown.Rec("93-t", FcsRecordType.GunData, "Test gun");
        gun.Ints["range"] = 500;
        var turret = SyntheticTown.Rec("64-t", FcsRecordType.Building, "Test Turret");
        turret.References["functionality"] = [new FcsReference("92-t", 0, 0, 0)];
        turret.References["gun turret"] = [new FcsReference("93-t", 0, 0, 0)];
        return [function, gun, turret];
    }

    /// <summary>
    /// The game of <see cref="Game"/>, two ticks run.
    /// </summary>
    static Game Start(FactionTreaty treaty)
    {
        var db = SyntheticTown.Database(anatomy: true, items: true, extra: TurretRecords());
        var data = SyntheticTown.Data(db);
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var systems = SyntheticTown.Standard(data, walk, StandardParts.All, new PopulationSettings { CheckEveryTicks = 1 });
        var world = new SimWorld(new WorldSettings { Seed = 6, Threads = 1, PublishSnapshots = false }, walk, systems.Systems);
        var squad = systems.Population!.StartPlayer(world, NewGameStart.From(db.Find("40-t")!));
        world.Commands.Enqueue(new FocusCommand(new Vector3(-90000, 0, -90000)) { Tick = 0 });
        world.RunTicks(1);

        var members = squad.Members.ToList();
        Assert.True(members.Count >= 4);
        world.Players.Mode = PlayerMode.FreeClans;
        world.Commands.Enqueue(new FoundClanCommand("pvp-clan", "Pvp Clan", [.. members.Skip(2)]) { Tick = world.Tick });
        world.RunTicks(1);
        int clan = data.Relations.IndexOf("pvp-clan");
        data.Relations.SetTreaty(world.Player.Faction, clan, treaty);
        return new Game(world, data, members, clan);
    }

    /// <summary>
    /// One of the player's characters that comes back sneaking from out of sight (so the clan's squad has let it go from its shared sightings) is
    /// spotted by the clan's characters while the two factions are not allies; allies keep no spot meter on each other. (The player's own squad,
    /// which lost the clan's founders, never lets a sighting go: the original's shared sightings stop ageing once a member leaves.)
    /// </summary>
    [Theory]
    [InlineData(FactionTreaty.Neutral, true)]
    [InlineData(FactionTreaty.Allied, false)]
    public void A_rivals_sneaker_is_spotted_and_an_allys_is_not(FactionTreaty treaty, bool spotted)
    {
        using var g = Start(treaty);
        var sneaker = g.Members[0];
        var clan = g.World.Characters.Previous[g.Members[2].Slot].Position;
        g.Cold(sneaker).Orders |= Meitou.Simulation.Player.CharacterOrders.Sneak;
        g.World.Commands.Enqueue(new DebugTeleport([sneaker], clan + new Vector3(2000, 0, 0)) { Tick = g.World.Tick });
        g.World.RunTicks(200);

        g.World.Commands.Enqueue(new DebugTeleport([sneaker], clan + new Vector3(8, 0, 0)) { Tick = g.World.Tick });
        g.World.RunTicks(300);

        var aggro = g.World.SystemOf<AggroSystem>()!;
        Assert.Equal(spotted, g.Members.Skip(2).Any(m => aggro.Spotted(m.Slot, sneaker)));
    }

    /// <summary>
    /// A clan character holding its ground attacks the player's characters on sight while the two are at war, and leaves them be while neutral; a
    /// fight between human factions gives no bounty.
    /// </summary>
    [Theory]
    [InlineData(FactionTreaty.War, true)]
    [InlineData(FactionTreaty.Neutral, false)]
    public void Human_factions_at_war_attack_on_sight_and_no_bounty_comes_of_it(FactionTreaty treaty, bool fight)
    {
        using var g = Start(treaty);
        var holder = g.Members[2];
        g.Cold(holder).Orders |= Meitou.Simulation.Player.CharacterOrders.Hold;

        g.World.RunTicks(400);

        Assert.Equal(fight, g.Members.Any(m => g.Cold(m).InCombat));
        Assert.All(g.Members, m => Assert.True(g.Cold(m).Bounties?.Entries.All(e => e.Amount == 0) ?? true));
    }

    /// <summary>
    /// A player character manning the player's turret aims it at a clan's characters standing in range while the two factions are at war, and at
    /// nobody while they are neutral or allied: turrets follow the treaty through the enemy tags.
    /// </summary>
    [Theory]
    [InlineData(FactionTreaty.War, true)]
    [InlineData(FactionTreaty.Neutral, false)]
    [InlineData(FactionTreaty.Allied, false)]
    public void A_turret_fires_on_a_clan_only_at_war(FactionTreaty treaty, bool aims)
    {
        using var g = Start(treaty);
        var gunner = g.Members[0];
        var at = g.World.Characters.Previous[gunner.Slot].Position;
        string site = g.World.Buildings.NewId(WorldLayout.ZoneOf(at.X, at.Z));
        g.World.Buildings.Add(new BuildSite { Id = site, Record = "64-t", Position = at + new Vector3(3, 0, 0), Owner = g.World.Player.Faction,
            Materials = [], Complete = true });
        foreach (var rival in g.Members.Skip(2))
            g.Cold(rival).Orders |= Meitou.Simulation.Player.CharacterOrders.Hold | Meitou.Simulation.Player.CharacterOrders.Passive;
        g.World.Commands.Enqueue(new DebugTeleport([.. g.Members.Skip(2)], at + new Vector3(150, 0, 0)) { Tick = g.World.Tick });
        g.World.Commands.Enqueue(new UseTurretOrder([gunner], site) { Tick = g.World.Tick });

        bool aimed = false;
        var combat = g.World.SystemOf<CombatSystem>()!;
        for (int t = 0; t < 600 && !aimed; t++)
        {
            g.World.RunTick();
            aimed = combat.TurretOf(g.Cold(gunner).Gunning)?.Aim is not null;
        }

        Assert.Equal(aims, aimed);
    }
}
