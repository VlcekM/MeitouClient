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
using Meitou.Simulation.Production;
using Meitou.Simulation.Weather;
using Meitou.Tests.Combat;
using static Meitou.Tests.Bodies.BodyFixtures;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// The code mods' shelter (<see cref="IShelterSource"/>, docs/modding.md "Shelter"): what each step keeps off a character and a machine in no
/// building, several mods at once and one that fails.
/// </summary>
public class ShelterTests
{
    const string RainCollector = "60-t", Lamp = "61-t";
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
    /// The rain collector and the lamp, each with its functionality.
    /// </summary>
    static GameDatabase Database()
    {
        var file = new FcsFile();
        foreach (var (id, function) in new[] { (RainCollector, MachineData.RainCollectorFunction), (Lamp, WorldLights.LightFunction) })
        {
            var functionality = SyntheticTown.Rec(id + "-f", FcsRecordType.BuildingFunctionality, id);
            functionality.Ints["function"] = function;
            var building = SyntheticTown.Rec(id, FcsRecordType.Building, id);
            building.References["functionality"] = [SyntheticTown.Ref(id + "-f")];
            file.Records.AddRange([functionality, building]);
        }

        var db = new GameDatabase();
        db.Apply(file, "test.mod");
        return db;
    }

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
