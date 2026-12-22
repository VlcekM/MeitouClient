using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;
using Meitou.Simulation.Weather;
using Meitou.Tests.Combat;
using static Meitou.Tests.Bodies.BodyFixtures;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// The code mods' shelter (<see cref="IShelterSource"/>, docs/modding.md "Shelter"): what each step keeps off a character and a machine in no
/// building, the lamps of a town, several mods at once and one that fails.
/// </summary>
public class ShelterTests
{
    /// <summary>
    /// The BUILDING records.
    /// </summary>
    const string RainCollector = "80-t", Lamp = "81-t", Generator = "82-t", House = "83-t";

    /// <summary>
    /// Where the fighter and the machines stand.
    /// </summary>
    static readonly Vector3 At = new(1000, 150, 1000);

    #region Test setup

    /// <summary>
    /// A barefoot fighter in slot 0 beside a rain collector and a lamp, by day in <see cref="Storm"/>.
    /// </summary>
    static SimWorld Outside(params ITickSystem[] mods)
    {
        var db = Database();
        var walk = new OpenGroundWalkability((_, _) => At.Y);
        var production = new ProductionSystem(db, BaseGame, BodyOptions.Default, new ItemFactory(db, BaseGame), null);
        var world = new SimWorld(new WorldSettings { Seed = 3, Threads = 1, PublishSnapshots = false }, walk,
            [new WeatherSystem(BaseGame), production, .. mods])
        {
            Weather = new Storm(),
            Daytime = true,
        };

        world.Characters.Spawn(new CharacterHot { Position = At, Health = 100, MaxSpeed = 60, WalkSpeed = 15 }, new Combatant().MakeCold(), 0);
        foreach (string record in (string[])[RainCollector, Lamp])
        {
            var site = new BuildSite
            {
                Id = world.Buildings.NewId(WorldLayout.ZoneOf(At.X, At.Z)), Record = record, Position = At, Materials = [], Complete = true,
            };
            world.Buildings.Add(site);
            production.Ensure(world, site);
        }

        return world;
    }

    /// <summary>
    /// The rain collector and the lamp.
    /// </summary>
    static GameDatabase Database()
    {
        var file = new FcsFile();
        file.Records.AddRange([.. Building(RainCollector, MachineData.RainCollectorFunction), .. Building(Lamp, WorldLights.LightFunction)]);
        var db = new GameDatabase();
        db.Apply(file, "test.mod");
        return db;
    }

    /// <summary>
    /// A building of <paramref name="function"/> with <paramref name="power"/> as its power output, and its functionality.
    /// </summary>
    static FcsRecord[] Building(string id, int function, int power = 0)
    {
        var functionality = SyntheticTown.Rec(id + "-f", FcsRecordType.BuildingFunctionality, id);
        functionality.Ints["function"] = function;
        var building = SyntheticTown.Rec(id, FcsRecordType.Building, id);
        building.Ints["power output"] = power;
        building.References["functionality"] = [SyntheticTown.Ref(id + "-f")];
        return [functionality, building];
    }

    /// <summary>
    /// A town by day with a generator of 15 and three lamps of 10 outdoors: a building of its own, one a house's layout places and one no town takes.
    /// </summary>
    static PopulationData LitTown()
    {
        var db = SyntheticTown.Database(extra:
        [
            .. Building(Lamp, WorldLights.LightFunction, power: -10), .. Building(Generator, function: 0, power: 15),
            SyntheticTown.Rec(House, FcsRecordType.Building, "House"),
        ]);
        TownBuilding Placed(string id, string record) => new(id, record, record, SyntheticTown.Centre, 0, false, false, []);
        var house = Placed("house", House) with
        {
            LayoutBuildings = [new("0.0:house/lamp", Lamp, Outdoors: true, SyntheticTown.Centre, Quaternion.Identity)],
        };
        var buildings = new Dictionary<string, List<TownBuilding>>
        {
            ["testville"] = [Placed("lamp", Lamp), Placed("generator", Generator), house],
        };

        var data = PopulationData.Create(db, [new TownPlacement("testville", "30-t", SyntheticTown.Centre, null)], buildings: buildings);
        data.Townless = [new("0.0:townless", Lamp, SyntheticTown.Centre, Destroyed: false, default, null)];
        return data;
    }

    /// <summary>
    /// The machine of the one building of <paramref name="record"/>.
    /// </summary>
    static Machine MachineOf(SimWorld world, string record) =>
        world.Machines.Find(world.Buildings.All.Single(s => s.Record == record).Id)!;

    /// <summary>
    /// A wet dust storm on acidic ground everywhere.
    /// </summary>
    sealed class Storm : IWeatherSource
    {
        public WeatherHere? At(float x, float z) => new WeatherHere(WeatherAffecting.DustStorm, 1, AcidicGround: 1, AcidicWater: 0, Wetness: 1);

        public IReadOnlyList<WeatherAffectZone> Zones => [];
    }

    /// <summary>
    /// A code mod that answers <paramref name="shelter"/> everywhere and counts how often it is asked.
    /// </summary>
    sealed class TestShelter(Shelter shelter) : IShelterSource
    {
        /// <summary>
        /// How often it was asked.
        /// </summary>
        public int Asked { get; private set; }

        /// <summary>
        /// Whether every ask throws.
        /// </summary>
        public bool Broken { get; init; }

        public Shelter ShelterAt(SimWorld world, in ShelterAsk ask)
        {
            Asked++;
            return Broken ? throw new InvalidOperationException("broken shelter") : shelter;
        }
    }

    #endregion

    /// <summary>
    /// A roof keeps off the region's weather and the rain; closed in, the acid ground too, and the lamp works by day and the fight is indoors.
    /// </summary>
    [Theory]
    [InlineData(Shelter.None, true, true, false)]
    [InlineData(Shelter.Roof, false, true, false)]
    [InlineData(Shelter.Enclosed, false, false, true)]
    public void Each_step_of_a_shelter_keeps_off_what_it_covers(Shelter shelter, bool storm, bool acidGround, bool indoors)
    {
        using var world = Outside(new TestShelter(shelter));
        world.RunTicks(WeatherSystem.EveryTicks);
        var cold = world.Characters.Cold(0)!;

        Assert.Equal(storm, cold.Weather == WeatherAffecting.DustStorm);
        Assert.Equal(storm, MachineOf(world, RainCollector).Rain > 0);
        Assert.Equal(acidGround, cold.Medical!.Parts.Any(p => p.Stun > 0));
        Assert.Equal(indoors, MachineOf(world, Lamp).Active);
        Assert.Equal(indoors, CombatSystem.CloseQuarters(world, 0));
    }

    /// <summary>
    /// By day a town's outdoor lamps draw nothing, under a roof neither; closed in, each draws and they share out what the town generates.
    /// </summary>
    [Theory]
    [InlineData(Shelter.None, 0, 0)]
    [InlineData(Shelter.Roof, 0, 0)]
    [InlineData(Shelter.Enclosed, 10, 5)]
    public void A_towns_lamps_draw_by_day_where_they_are_closed_in(Shelter shelter, float demand, float granted)
    {
        var data = LitTown();
        var production = new ProductionSystem(data);
        using var world = new SimWorld(new WorldSettings { Seed = 3, Threads = 1, PublishSnapshots = false },
            new OpenGroundWalkability((_, _) => At.Y), [new PopulationSystem(data), production, new TestShelter(shelter)]) { Daytime = true };

        foreach (string lamp in (string[])["0.0:lamp", "0.0:house/lamp", "0.0:townless"])
            Assert.Equal(new LevelPowerView(lamp, demand, granted), production.LevelPowerOf(world, lamp));
    }

    /// <summary>
    /// The most sheltered answer counts, whichever mod loads first.
    /// </summary>
    [Fact]
    public void The_most_sheltered_answer_of_several_mods_counts()
    {
        using var world = Outside(new TestShelter(Shelter.None), new TestShelter(Shelter.Roof));
        using var reversed = Outside(new TestShelter(Shelter.Enclosed), new TestShelter(Shelter.Roof));

        Assert.Equal(Shelter.Roof, world.Shelters.At(world, At));
        Assert.Equal(Shelter.Enclosed, reversed.Shelters.At(reversed, At));
    }

    /// <summary>
    /// A mod that throws or answers no known shelter shelters nothing and is not asked from the next tick on; the other mod's answer stands.
    /// </summary>
    [Fact]
    public void A_failing_mod_is_dropped_and_the_others_still_shelter()
    {
        var broken = new TestShelter(Shelter.Enclosed) { Broken = true };
        var unknown = new TestShelter((Shelter)9);
        using var world = Outside(broken, unknown, new TestShelter(Shelter.Roof));
        world.RunTick();
        var asked = (broken.Asked, unknown.Asked);
        world.RunTicks(WeatherSystem.EveryTicks);

        Assert.True(asked is ( > 0, > 0));
        Assert.Equal(asked, (broken.Asked, unknown.Asked));
        Assert.Equal(Shelter.Roof, world.Shelters.At(world, At));
    }
}
