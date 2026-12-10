using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.FirstAid;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Factions;
using SimWorld = Meitou.Simulation.World;
using static Meitou.Tests.Bodies.BodyFixtures;

namespace Meitou.Tests.Simulation;

/// <summary>
/// The first-aid sweep (<see cref="FirstAidSystem.BeginSweep"/>, docs/simulation.md "Server scaling"): the patients the medics' finders choose from when a
/// sweep has listed the characters in need on the workers are the ones they choose from without a sweep, so each medic's pick scores the same.
/// </summary>
public class FirstAidSweepTests
{
    /// <summary>
    /// The characters in the world: enough for the needs pass to be handed to the workers.
    /// </summary>
    const int Size = 2200;

    /// <summary>
    /// The medics, each with a patient of its own by it; the others in the world are unhurt.
    /// </summary>
    const int Pairs = 40;

    /// <summary>
    /// The first aid kit of <see cref="FirstAidTests.KitDatabase"/>.
    /// </summary>
    const string Kit = "72-t";

    /// <summary>
    /// A world of unhurt characters: <see cref="Pairs"/> pairs standing by each other (a medic with a kit and a patient it is to treat), each
    /// with bystanders round it. The movement, first aid and body systems run, as in the game.
    /// </summary>
    sealed class Ward : IDisposable
    {
        /// <summary>
        /// The world.
        /// </summary>
        public SimWorld World { get; }

        /// <summary>
        /// The medics, in order.
        /// </summary>
        public List<CharacterId> Medics { get; } = [];

        /// <summary>
        /// The patients, each the one by the medic of its number.
        /// </summary>
        public List<CharacterId> Patients { get; } = [];

        /// <summary>
        /// The first aid system.
        /// </summary>
        public FirstAidSystem Aid { get; }

        /// <summary>
        /// The items the kits are made of.
        /// </summary>
        readonly ItemFactory _items = new(FirstAidTests.KitDatabase(), BaseGame);

        /// <summary>
        /// Places the bystanders.
        /// </summary>
        readonly Random _random = new(3);

        /// <summary>
        /// Makes the ward and runs two ticks so that the grid and the previous state exist.
        /// </summary>
        public Ward(int threads)
        {
            var walk = new OpenGroundWalkability(SyntheticTown.Ground);
            Aid = new FirstAidSystem(BaseGame, BodyOptions.Default, _items, new FirstAidSettings { AutoNpcs = false });
            var systems = new List<ITickSystem> { new PlayerSystem(), new MovementSystem(new PathService(walk, true)), Aid,
                    new BodySystem(BaseGame, BodyOptions.Default) };
            World = new SimWorld(new WorldSettings { Seed = 5, Threads = threads, PublishSnapshots = false }, walk, systems);
            for (int k = 0; k < Size; k++) Fill(k);

            World.RunTicks(2);
        }

        /// <summary>
        /// Makes the character of slot <paramref name="k"/>: a medic or its patient for the first pairs (their places 4,000 apart, out of each other's
        /// sight), else an unhurt bystander within 300 of a pair, in sight of its medic.
        /// </summary>
        void Fill(int k)
        {
            bool medic = k < Pairs * 2 && k % 2 == 0, patient = k < Pairs * 2 && k % 2 == 1;
            int pair = k < Pairs * 2 ? k / 2 : (k - Pairs * 2) % Pairs;
            float x = 1000 + pair % 10 * 4000, z = 2000 + pair / 10 * 4000;
            if (patient) x += 20;
            if (k >= Pairs * 2) (x, z) = (x + _random.Next(-300, 300), z + _random.Next(-300, 300));

            var id = Add(x, z, squad: pair, medic ? Kit : null);
            if (medic) Medics.Add(id);
            if (patient) Patients.Add(id);
        }

        /// <summary>
        /// Adds a character of the player's side to a squad, with a kit when <paramref name="kit"/> names one.
        /// </summary>
        CharacterId Add(float x, float z, int squad, string? kit)
        {
            var inventory = new Inventory();
            if (kit is not null) inventory.Add(_items.Create(kit)!);

            var stats = new CharacterStats();
            stats[StatsEnumerated.Medic] = 50;
            stats[StatsEnumerated.Strength] = 50;
            var cold = new CharacterCold { Name = "C" + World.Characters.HighWater, Race = Human, Stats = stats, Medical = MedicalState.Create(Human, 50),
                    Inventory = inventory, IsPlayer = true, SquadId = squad };
            var id = World.Characters.Spawn(new CharacterHot { Position = new Vector3(x, 300, z), MaxSpeed = 40, WalkSpeed = 15 }, cold, 0);
            var found = World.Squads.Find(squad);
            if (found is null) World.Squads.Add(found = new Squad { Id = squad, TemplateId = "t" });
            found.Members.Add(id);
            return id;
        }

        /// <summary>
        /// Wounds the patient of number <paramref name="k"/>: a leg left at <paramref name="fraction"/> of its flesh.
        /// </summary>
        public void Hurt(int k, float fraction)
        {
            var leg = World.Characters.Cold(Patients[k].Slot)!.Medical!.Parts[RLeg];
            leg.Flesh = leg.MaxHp * fraction;
        }

        /// <summary>
        /// Heals the patient of number <paramref name="k"/> completely.
        /// </summary>
        public void Heal(int k) => Hurt(k, 1);

        /// <summary>
        /// The score of each medic's finder (the Medic job entry): its best patient's need times its nearness.
        /// </summary>
        public float[] Scores() => [.. Medics.Select(medic => Aid.JobEntryScore(World, medic.Slot, TaskType.JobMedic))];

        /// <summary>
        /// <see cref="Scores"/> with a sweep begun first and ended after.
        /// </summary>
        public float[] SweptScores()
        {
            Aid.BeginSweep(World);
            try
            {
                return Scores();
            }
            finally
            {
                Aid.EndSweep();
            }
        }

        /// <inheritdoc/>
        public void Dispose() => World.Dispose();
    }

    /// <summary>
    /// Every patient is hurt a different amount, so each medic's best score names its own patient: the scores with a sweep are those without, with one
    /// worker and with several; then, with half of the patients healed, one more hurt and the sweep begun again, they are those of the new state (a
    /// sweep keeps nothing of the last one).
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void The_scores_with_a_sweep_are_those_without_one(int threads)
    {
        using var ward = new Ward(threads);
        for (int k = 0; k < Pairs; k++) ward.Hurt(k, 0.15f + 0.02f * k);

        var plain = ward.Scores();
        var swept = ward.SweptScores();

        Assert.All(plain, score => Assert.True(score > 0, "every medic has a patient to score"));
        Assert.Equal(Pairs, plain.Distinct().Count());
        Assert.Equal(plain, swept);

        for (int k = 0; k < Pairs; k += 2) ward.Heal(k);

        ward.Hurt(1, 0.05f);
        var healed = ward.Scores();

        Assert.Equal(Pairs / 2, healed.Count(score => score > 0));
        Assert.NotEqual(plain, healed);
        Assert.Equal(healed, ward.SweptScores());
    }

    /// <summary>
    /// With nobody hurt every score is 0 with the sweep as without it (the sweep's list is empty), and a medic's patient out of its sight is no
    /// candidate in either.
    /// </summary>
    [Fact]
    public void With_nobody_hurt_no_medic_scores()
    {
        using var ward = new Ward(4);

        Assert.All(ward.Scores(), score => Assert.Equal(0, score));
        Assert.All(ward.SweptScores(), score => Assert.Equal(0, score));
    }
}
