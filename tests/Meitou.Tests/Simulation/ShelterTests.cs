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
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;
using Meitou.Simulation.Weather;
using Meitou.Tests.Combat;
using static Meitou.Tests.Bodies.BodyFixtures;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// The code mods' shelter (<see cref="IShelterSource"/>, docs/modding.md "Shelter"): what each step keeps off a character and a machine in no
/// building, the power of a town, the HUD and the prospecting window, several mods at once and one that fails.
/// </summary>
public class ShelterTests
{
    /// <summary>
    /// The BUILDING records.
    /// </summary>
    const string RainCollector = "80-t", Lamp = "81-t", Generator = "82-t", House = "83-t", WindGenerator = "84-t", Farm = "85-t";

    /// <summary>
    /// Where the fighter and the machines stand.
    /// </summary>
    static readonly Vector3 At = new(1000, 150, 1000);

    #region Test setup

    /// <summary>
    /// A barefoot, unarmed player character in slot 0 beside a rain collector, a lamp, a wind generator and a farm, by day in
    /// <paramref name="weather"/>.
    /// </summary>
    static SimWorld Outside(IWeatherSource weather, params ITickSystem[] mods)
    {
        var db = Database();
        var walk = new OpenGroundWalkability((_, _) => At.Y);
        var production = new ProductionSystem(db, BaseGame, BodyOptions.Default, new ItemFactory(db, BaseGame), null);
        var world = new SimWorld(new WorldSettings { Seed = 3, Threads = 1 }, walk,
            [new PlayerSystem(), new WeatherSystem(BaseGame), production, .. mods])
        {
            Weather = weather,
            Daytime = true,
        };

        var cold = new Combatant { Weapon = null }.MakeCold();
        cold.IsPlayer = true;
        world.Characters.Spawn(new CharacterHot { Position = At, Health = 100, MaxSpeed = 60, WalkSpeed = 15 }, cold, 0);
        foreach (string record in (string[])[RainCollector, Lamp, WindGenerator, Farm, Generator])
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
    /// The machines of <see cref="Outside"/>.
    /// </summary>
    static GameDatabase Database()
    {
        var file = new FcsFile();
        file.Records.AddRange(
        [
            .. Building(RainCollector, MachineData.RainCollectorFunction), .. Building(Lamp, WorldLights.LightFunction), .. WindGeneratorRecords(),
            .. FarmRecords(), .. Building(Generator, function: 0, power: 15),
        ]);
        var db = new GameDatabase();
        db.Apply(file, "test.mod");
        return db;
    }

    /// <summary>
    /// A generator without fuel of 100, with a rotor that turns fully in <see cref="Sky.Storm"/>'s wind.
    /// </summary>
    static FcsRecord[] WindGeneratorRecords()
    {
        var rotor = SyntheticTown.Rec("86-t", FcsRecordType.BuildingPart, "Rotor");
        rotor.Filenames["phs or mesh"] = "rotor.mesh";
        rotor.Ints["rotation function"] = RotorSpec.WindSpeed;
        rotor.Floats["wind speed rotation min"] = 5;
        rotor.Floats["wind speed rotation max"] = Sky.StormWind;
        var records = Building(WindGenerator, MachineData.GeneratorFunction, power: 100);
        records[1].References["parts"] = [SyntheticTown.Ref("86-t")];
        return [rotor, .. records];
    }

    /// <summary>
    /// A farm that takes water.
    /// </summary>
    static FcsRecord[] FarmRecords()
    {
        var crop = SyntheticTown.Rec("87-t", FcsRecordType.FarmData, "Crop");
        crop.Floats["growth time"] = 1;
        crop.Floats["consumption rate"] = 24;
        var records = Building(Farm, MachineData.MineFunction);
        records[0].Ints["world resource mining"] = MachineData.GroundResource;
        records[0].References["consumes"] = [SyntheticTown.Ref("88-t", 10)];
        records[1].References["farm data"] = [SyntheticTown.Ref("87-t")];
        return [crop, SyntheticTown.Rec("88-t", FcsRecordType.Item, "Water"), .. records];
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
    /// A town with a generator of 15, three lamps of 10 outdoors (a building of its own, one a house's layout places and one no town takes) and two
    /// wind generators (a building of its own and one of the layout).
    /// </summary>
    static PopulationData LitTown()
    {
        var db = SyntheticTown.Database(extra:
        [
            .. Building(Lamp, WorldLights.LightFunction, power: -10), .. Building(Generator, function: 0, power: 15),
            .. WindGeneratorRecords(), SyntheticTown.Rec(House, FcsRecordType.Building, "House"),
        ]);
        TownBuilding Placed(string id, string record) => new(id, record, record, SyntheticTown.Centre, 0, false, false, []);
        var house = Placed("house", House) with
        {
            LayoutBuildings =
            [
                new("0.0:house/lamp", Lamp, Outdoors: true, SyntheticTown.Centre, Quaternion.Identity),
                new("0.0:house/wind", WindGenerator, Outdoors: true, SyntheticTown.Centre, Quaternion.Identity),
            ],
        };
        var buildings = new Dictionary<string, List<TownBuilding>>
        {
            ["testville"] = [Placed("lamp", Lamp), Placed("generator", Generator), Placed("wind", WindGenerator), house],
        };

        var data = PopulationData.Create(db, [new TownPlacement("testville", "30-t", SyntheticTown.Centre, null)], buildings: buildings);
        data.Townless = [new("0.0:townless", Lamp, SyntheticTown.Centre, Destroyed: false, default, null)];
        return data;
    }

    /// <summary>
    /// The world of <see cref="LitTown"/> in <see cref="Sky.Storm"/>, with <paramref name="mod"/>.
    /// </summary>
    static SimWorld Town(TestShelter mod, bool daytime)
    {
        var data = LitTown();
        return new SimWorld(new WorldSettings { Seed = 3, Threads = 1, PublishSnapshots = false }, new OpenGroundWalkability((_, _) => At.Y),
            [new PopulationSystem(data), new ProductionSystem(data), mod])
        {
            Weather = Sky.Storm,
            Daytime = daytime,
        };
    }

    /// <summary>
    /// The machine of the one building of <paramref name="record"/>.
    /// </summary>
    static Machine MachineOf(SimWorld world, string record) =>
        world.Machines.Find(world.Buildings.All.Single(s => s.Record == record).Id)!;

    /// <summary>
    /// The same weather everywhere, with <paramref name="zones"/> as its local effects.
    /// </summary>
    sealed class Sky(WeatherHere here, params WeatherAffectZone[] zones) : IWeatherSource
    {
        /// <summary>
        /// The wind of <see cref="Storm"/>.
        /// </summary>
        public const float StormWind = 20;

        /// <summary>
        /// A wet dust storm on acidic ground.
        /// </summary>
        public static Sky Storm => new(new WeatherHere(WeatherAffecting.DustStorm, 1, AcidicGround: 1, AcidicWater: 0, StormWind, Wetness: 1));

        public WeatherHere? At(float x, float z) => here;

        public IReadOnlyList<WeatherAffectZone> Zones => zones;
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
    /// A roof keeps off the region's weather and the rain; closed in, the acid ground and the wind too, the lamp works by day and the fight is
    /// indoors.
    /// </summary>
    [Theory]
    [InlineData(Shelter.None, true, true)]
    [InlineData(Shelter.Roof, false, true)]
    [InlineData(Shelter.Enclosed, false, false)]
    public void Each_step_of_a_shelter_keeps_off_what_it_covers(Shelter shelter, bool openAbove, bool openAround)
    {
        using var world = Outside(Sky.Storm, new TestShelter(shelter));
        world.RunTicks(WeatherSystem.EveryTicks);
        var cold = world.Characters.Cold(0)!;

        Assert.Equal(openAbove, cold.Weather == WeatherAffecting.DustStorm);
        Assert.Equal(openAbove, MachineOf(world, RainCollector).Rain > 0);
        Assert.Equal(openAbove, MachineOf(world, Farm).Inputs[0].Level > 0);
        Assert.Equal(openAround, cold.Medical!.Parts.Any(p => p.Stun > 0));
        Assert.Equal(openAround ? 1 : 0, MachineOf(world, WindGenerator).Wind);
        Assert.Equal(openAround, !MachineOf(world, Lamp).Active);
        Assert.Equal(openAround, !CombatSystem.CloseQuarters(world, 0));
    }

    /// <summary>
    /// Fire and gas near a character reach it under a roof, not where it is closed in.
    /// </summary>
    [Theory]
    [InlineData(WeatherAffecting.Burning, WeatherNotice.Burning)]
    [InlineData(WeatherAffecting.Gas, WeatherNotice.Gas)]
    public void Fire_and_gas_stay_out_of_a_closed_place_only(WeatherAffecting effect, WeatherNotice hurt)
    {
        WeatherNotice Under(Shelter shelter)
        {
            var sky = new Sky(default, new WeatherAffectZone(At, 50, effect, 1));
            using var world = Outside(sky, new TestShelter(shelter));
            world.RunTicks(WeatherSystem.EveryTicks);
            return world.Characters.Cold(0)!.WeatherNotice;
        }

        Assert.Equal((hurt, hurt, WeatherNotice.None), (Under(Shelter.None), Under(Shelter.Roof), Under(Shelter.Enclosed)));
    }

    /// <summary>
    /// Acid water burns a swimmer whatever shelters it.
    /// </summary>
    [Fact]
    public void Acid_water_burns_in_a_closed_place()
    {
        var sky = new Sky(new WeatherHere(WeatherAffecting.None, 0, AcidicGround: 0, AcidicWater: 1));
        using var world = Outside(sky, new TestShelter(Shelter.Enclosed));
        world.Characters.Cold(0)!.WaterState = 3;
        world.RunTicks(WeatherSystem.EveryTicks);

        Assert.Equal(WeatherNotice.AcidWater, world.Characters.Cold(0)!.WeatherNotice);
    }

    /// <summary>
    /// The HUD shows the fight's indoors modifier (8 with no item at all) and the prospecting window no wind where the character is closed in.
    /// </summary>
    [Fact]
    public void The_hud_and_the_prospecting_window_read_the_shelter()
    {
        (float Fists, float Wind) Shown(Shelter shelter)
        {
            using var world = Outside(new Sky(new WeatherHere(WeatherAffecting.None, 0, 0, 0, Sky.StormWind)), new TestShelter(shelter));
            var id = world.Characters.IdOf(0);
            world.Commands.Enqueue(new SelectCommand([id]) { Tick = 0 });
            world.Commands.Enqueue(new ProspectOrder(id) { Tick = 0 });
            world.RunTicks((int)(ProductionSystem.ProspectSeconds / world.TickSeconds) + 2);

            var hud = world.Snapshot.Characters.Single(c => c.Id == id).Hud!;
            return (hud.EffectiveSkills[(int)StatsEnumerated.MartialArts], world.Prospected!.WindSpeed);
        }

        var outside = Shown(Shelter.None);

        Assert.Equal(Sky.StormWind, outside.Wind);
        Assert.Equal(outside, Shown(Shelter.Roof));
        Assert.Equal((outside.Fists + 8, 0), Shown(Shelter.Enclosed));
    }

    /// <summary>
    /// By day a town's outdoor lamps draw nothing, under a roof neither; closed in, each draws and they share out what the town generates, its wind
    /// generators standing still.
    /// </summary>
    [Theory]
    [InlineData(Shelter.None, 0, 0, 1)]
    [InlineData(Shelter.Roof, 0, 0, 1)]
    [InlineData(Shelter.Enclosed, 10, 5, 0)]
    public void A_towns_lamps_and_wind_generators_read_the_shelter(Shelter shelter, float demand, float granted, float wind)
    {
        using var world = Town(new TestShelter(shelter), daytime: true);
        var production = world.SystemOf<ProductionSystem>()!;

        foreach (string lamp in (string[])["0.0:lamp", "0.0:house/lamp", "0.0:townless"])
            Assert.Equal(new LevelPowerView(lamp, demand, granted), production.LevelPowerOf(world, lamp));
        foreach (string generator in (string[])["0.0:wind", "0.0:house/wind"])
        {
            var shown = production.TownMachineOf(world, generator)!.Wind!.Value;
            Assert.Equal((wind, wind * Sky.StormWind), (shown.Share, shown.Speed));
        }
    }

    /// <summary>
    /// A storm takes the flies of a corpse in the open; under a roof or closed in it has them, as in calm weather.
    /// </summary>
    [Theory]
    [InlineData(Shelter.None, false)]
    [InlineData(Shelter.Roof, true)]
    [InlineData(Shelter.Enclosed, true)]
    public void A_sheltered_corpse_keeps_its_flies_in_a_storm(Shelter shelter, bool flies)
    {
        using var world = new SimWorld(new WorldSettings { Seed = 3, Threads = 1 }, new OpenGroundWalkability((_, _) => At.Y),
            [new BodySystem(BaseGame), new TestShelter(shelter)]) { Weather = Sky.Storm };
        var cold = new Combatant().MakeCold();
        world.Characters.Spawn(new CharacterHot { Position = At, Health = 100 }, cold, 0);
        cold.Medical!.Blood = -1000;
        cold.DiedTick = 0;
        cold.DiedEarlierTicks = BodySystem.CorpseTicksOf(world) / 2;
        world.RunTicks(60);

        Assert.Equal(flies, cold.HasFlies);
    }

    /// <summary>
    /// A mod is asked once a tick about a machine whose cover counts, and never about any other (a generator without a rotor).
    /// </summary>
    [Theory]
    [InlineData(RainCollector, 1)]
    [InlineData(Lamp, 1)]
    [InlineData(Farm, 1)]
    [InlineData(WindGenerator, 1)]
    [InlineData(Generator, 0)]
    public void A_mod_is_asked_only_where_its_answer_counts(string record, int asks)
    {
        var mod = new TestShelter(Shelter.Roof);
        using var world = Outside(Sky.Storm, mod);
        foreach (var other in world.Buildings.All.Where(s => s.Record != record).ToArray()) world.Buildings.Remove(other);
        world.Characters.Remove(world.Characters.IdOf(0));
        world.RunTick();
        int before = mod.Asked;
        world.RunTick();

        Assert.Equal(asks, mod.Asked - before);
    }

    /// <summary>
    /// A town's draws ask about its three lamps by day, when their cover counts, and about nothing by night.
    /// </summary>
    [Theory]
    [InlineData(true, 3)]
    [InlineData(false, 0)]
    public void A_towns_draws_ask_about_its_lamps_by_day_only(bool daytime, int asks)
    {
        var mod = new TestShelter(Shelter.None);
        using var world = Town(mod, daytime);
        world.Weather = null;   // no wind to ask about
        foreach (string key in (string[])["0.0:lamp", "0.0:house/lamp", "0.0:townless", "0.0:generator"])
            world.SystemOf<ProductionSystem>()!.LevelPowerOf(world, key);

        Assert.Equal(asks, mod.Asked);
    }

    /// <summary>
    /// The most sheltered answer counts, whichever mod loads first.
    /// </summary>
    [Fact]
    public void The_most_sheltered_answer_of_several_mods_counts()
    {
        using var world = Outside(Sky.Storm, new TestShelter(Shelter.Roof), new TestShelter(Shelter.None));
        using var closed = Outside(Sky.Storm, new TestShelter(Shelter.Roof), new TestShelter(Shelter.Enclosed));

        Assert.Equal(Shelter.Roof, world.Shelters.At(world, At));
        Assert.Equal(Shelter.Enclosed, closed.Shelters.At(closed, At));
    }

    /// <summary>
    /// A mod that throws or answers no known shelter shelters nothing and is not asked from the next tick on; the other mod's answer stands.
    /// </summary>
    [Fact]
    public void A_failing_mod_is_dropped_and_the_others_still_shelter()
    {
        var broken = new TestShelter(Shelter.Enclosed) { Broken = true };
        var unknown = new TestShelter((Shelter)9);
        using var world = Outside(Sky.Storm, broken, unknown, new TestShelter(Shelter.Roof));
        world.RunTick();
        var asked = (broken.Asked, unknown.Asked);
        world.RunTicks(WeatherSystem.EveryTicks);

        Assert.True(asked is ( > 0, > 0));
        Assert.Equal(asked, (broken.Asked, unknown.Asked));
        Assert.Equal(Shelter.Roof, world.Shelters.At(world, At));
    }
}
