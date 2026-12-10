using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Player;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// A dedicated server's far cadence tiers (<see cref="ServerScaling"/>, docs/simulation.md "Server scaling", "Far cadence tiers"): a character steps
/// every tick near a led character or a seat's view, every <see cref="ServerScaling.MidTicks"/> within <see cref="ServerScaling.MidRadius"/>, else
/// every <see cref="ServerScaling.FarTicks"/>, and a step covers the ticks since the last. The worlds have no systems: only the cadence runs.
/// </summary>
public class CadenceTierTests
{
    #region Worlds

    /// <summary>
    /// Where the led character stands in every world.
    /// </summary>
    static readonly Vector3 Led = new(1000, 150, 1000);

    /// <summary>
    /// A server's world with no systems (flat ground, one thread, no camera) whose seat 0 and a second seat have no view.
    /// </summary>
    static SimWorld ServerWorld(ServerScaling? server = null)
    {
        var settings = new WorldSettings { Seed = 3, Threads = 1, PublishSnapshots = false, Server = server ?? new ServerScaling() };
        var world = new SimWorld(settings, new OpenGroundWalkability((_, _) => 150), []);
        world.NearRadius = 1000;
        world.Players.AddSeat(world.Players.Factions[0]);
        return world;
    }

    /// <summary>
    /// Adds a character at <paramref name="at"/>; <paramref name="led"/> makes it a player character the player leads (in no squad).
    /// </summary>
    static CharacterId Spawn(SimWorld world, Vector3 at, bool led = false) =>
        world.Characters.Spawn(new CharacterHot { Position = at, Health = 100 }, new CharacterCold { Name = "c", IsPlayer = led }, world.Tick);

    /// <summary>
    /// The point <paramref name="distance"/> east of the led character.
    /// </summary>
    static Vector3 East(float distance) => Led + new Vector3(distance, 0, 0);

    /// <summary>
    /// The tick's counts of near, middle and far characters.
    /// </summary>
    static int[] Tiers(SimWorld world) => world.TierCounts.ToArray();

    #endregion

    #region Tiers

    /// <summary>
    /// A character's tier follows its distance from the led character: near up to <see cref="SimWorld.PlayerNearRadius"/> (1500), middle up to
    /// <see cref="ServerScaling.MidRadius"/> (4000), far beyond, each limit inclusive. Catches a limit that moved, a radius read from the wrong
    /// setting or an off-by-one at the border.
    /// </summary>
    [Theory]
    [InlineData(0, 0)]
    [InlineData(1500, 0)]
    [InlineData(1501, 1)]
    [InlineData(4000, 1)]
    [InlineData(4001, 2)]
    [InlineData(9000, 2)]
    public void A_characters_tier_follows_its_distance_from_a_led_character(float distance, int tier)
    {
        using var world = ServerWorld();
        Spawn(world, Led, led: true);
        Spawn(world, East(distance));
        int[] expected = [1, 0, 0];
        expected[tier]++;

        world.RunTick();

        Assert.Equal(expected, Tiers(world));
        Assert.Equal((4000f, 3, 8), (ServerScaling.Default.MidRadius, ServerScaling.Default.MidTicks, ServerScaling.Default.FarTicks));
    }

    /// <summary>
    /// A near character steps every tick covering one, a middle one once in <see cref="ServerScaling.MidTicks"/> covering that many, a far one once in
    /// <see cref="ServerScaling.FarTicks"/>; the defaults (3 and 8) and other settings alike. Catches a period read from the wrong tier or a step
    /// that covers fewer ticks than passed.
    /// </summary>
    [Theory]
    [InlineData(3, 8)]
    [InlineData(2, 5)]
    public void Tiers_step_once_in_their_period_covering_the_ticks_since_their_last_step(int midTicks, int farTicks)
    {
        using var world = ServerWorld(new ServerScaling { MidTicks = midTicks, FarTicks = farTicks });
        var led = Spawn(world, Led, led: true);
        var mid = Spawn(world, East(3000));
        var far = Spawn(world, East(9000));
        int ticks = midTicks * farTicks * 4;
        var stepsOf = new Dictionary<int, List<int>> { [led.Slot] = [], [mid.Slot] = [], [far.Slot] = [] };

        for (int tick = 0; tick < ticks; tick++)
        {
            world.RunTick();
            foreach (var (slot, steps) in stepsOf) steps.Add(world.StepTicks(slot));
        }

        Assert.All(stepsOf[led.Slot], covered => Assert.Equal(1, covered));
        Assert.Equal(ticks / midTicks, stepsOf[mid.Slot].Count(covered => covered != 0));
        Assert.Equal(ticks / farTicks, stepsOf[far.Slot].Count(covered => covered != 0));
        Assert.All(stepsOf[mid.Slot].Skip(midTicks).Where(covered => covered != 0), covered => Assert.Equal(midTicks, covered));
        Assert.All(stepsOf[far.Slot].Skip(farTicks).Where(covered => covered != 0), covered => Assert.Equal(farTicks, covered));
    }

    #endregion

    #region Views

    /// <summary>
    /// Every seat's view counts as a viewer: characters within <see cref="SimWorld.NearRadius"/> of seat 0's view and of a second seat's are near
    /// although no led character is in reach, one just beyond it is far, and a seat without a view (null again) holds nobody near.
    /// </summary>
    [Fact]
    public void Every_seats_view_keeps_the_characters_round_it_near()
    {
        using var world = ServerWorld();
        Spawn(world, Led, led: true);
        var first = new Vector3(20000, 150, 0);
        var second = new Vector3(-20000, 150, 0);
        Spawn(world, first + new Vector3(world.NearRadius, 0, 0));
        Spawn(world, second + new Vector3(0, 0, -world.NearRadius));
        Spawn(world, new Vector3(0, 150, 20000));

        world.RunTick();

        Assert.Equal([1, 0, 3], Tiers(world));

        world.Players.Seat(0)!.ViewPosition = first;
        world.RunTick();

        Assert.Equal([2, 0, 2], Tiers(world));

        world.Players.Seat(1)!.ViewPosition = second;
        world.RunTick();

        Assert.Equal([3, 0, 1], Tiers(world));

        world.Players.Seat(0)!.ViewPosition = first - new Vector3(2, 0, 0);
        world.RunTick();

        Assert.Equal([2, 0, 2], Tiers(world));

        world.Players.Seat(0)!.ViewPosition = first;
        world.Players.Seat(1)!.ViewPosition = null;
        world.RunTick();

        Assert.Equal([2, 0, 2], Tiers(world));
    }

    /// <summary>
    /// A server world with no view anywhere (neither the camera nor a seat's) runs the tiers from its led characters alone, with no fault: those
    /// within reach are near and middle, the rest far and stepping on their period.
    /// </summary>
    [Fact]
    public void A_server_world_with_no_view_runs_the_tiers_from_its_led_characters()
    {
        using var world = ServerWorld();
        Spawn(world, Led, led: true);
        var far = Spawn(world, East(9000));
        Spawn(world, East(1000));
        Spawn(world, East(3000));
        int farSteps = 0;

        for (int tick = 0; tick < 24; tick++)
        {
            world.RunTick();
            if (world.StepTicks(far.Slot) != 0) farSteps++;
        }

        Assert.Null(world.ViewPosition);
        Assert.All(world.Players.Seats, seat => Assert.Null(seat.ViewPosition));
        Assert.Equal([2, 1, 1], Tiers(world));
        Assert.Equal(3, farSteps);
    }

    /// <summary>
    /// A server world with no led character and no view has nobody near: everyone is far and steps once in <see cref="ServerScaling.FarTicks"/>.
    /// </summary>
    [Fact]
    public void A_server_world_with_no_led_character_and_no_view_has_everyone_far()
    {
        using var world = ServerWorld();
        var slots = new[] { Spawn(world, Led).Slot, Spawn(world, East(100)).Slot, Spawn(world, East(5000)).Slot };
        int steps = 0;

        for (int tick = 0; tick < 16; tick++)
        {
            world.RunTick();
            steps += slots.Count(slot => world.StepTicks(slot) != 0);
        }

        Assert.Equal([0, 0, 3], Tiers(world));
        Assert.Equal(slots.Length * 2, steps);
    }

    #endregion

    #region Promotion

    /// <summary>
    /// Follows one character's steps: every step must cover exactly the ticks since its last, so a character moved to a faster tier loses none.
    /// </summary>
    sealed class StepLog(SimWorld world, int slot)
    {
        /// <summary>
        /// The ticks run since the last step.
        /// </summary>
        public int Since { get; private set; }

        /// <summary>
        /// The ticks the steps since the first have covered.
        /// </summary>
        public int Covered { get; private set; }

        /// <summary>
        /// The ticks the latest step covered.
        /// </summary>
        public int LastCovered { get; private set; }

        /// <summary>
        /// The ticks run since the first step, counting that one.
        /// </summary>
        public int Elapsed { get; private set; }

        /// <summary>
        /// Runs ticks until the first step; later ticks are counted from it.
        /// </summary>
        public void StartAtFirstStep()
        {
            do world.RunTick();
            while (world.StepTicks(slot) == 0);

            (Since, Covered, Elapsed, LastCovered) = (0, world.StepTicks(slot), world.StepTicks(slot), world.StepTicks(slot));
        }

        /// <summary>
        /// Runs one tick, asserting that a step covers all the ticks since the last.
        /// </summary>
        public void Tick()
        {
            world.RunTick();
            Since++;
            Elapsed++;
            int covered = world.StepTicks(slot);
            if (covered == 0) return;

            Assert.Equal(Since, covered);
            Covered += covered;
            LastCovered = covered;
            Since = 0;
        }
    }

    /// <summary>
    /// A far character moved to a faster tier loses no ticks: after <paramref name="wait"/> ticks of far steps it is promoted to near by a seat's
    /// view, or to middle by a led character that comes within 4000 of it, and its first faster step covers every tick since its last (an
    /// accumulated time handed over, not dropped), the ticks covered always adding up to the ticks run. The middle rows promote within five ticks of
    /// the last step, so the next middle turn (at most three ticks on) falls within the longest period, 8, which a step's covered ticks are clamped to.
    /// </summary>
    [Theory]
    [InlineData(1, true)]
    [InlineData(4, true)]
    [InlineData(7, true)]
    [InlineData(10, true)]
    [InlineData(1, false)]
    [InlineData(4, false)]
    [InlineData(5, false)]
    [InlineData(9, false)]
    public void A_character_promoted_from_far_to_a_faster_tier_loses_no_ticks(int wait, bool byView)
    {
        using var world = ServerWorld();
        Spawn(world, Led, led: true);
        var farAt = new Vector3(30000, 150, 0);
        var slot = Spawn(world, farAt).Slot;
        var log = new StepLog(world, slot);
        log.StartAtFirstStep();
        for (int tick = 0; tick < wait; tick++) log.Tick();

        if (byView) world.Players.Seat(0)!.ViewPosition = farAt;
        else Spawn(world, farAt + new Vector3(-3500, 0, 0), led: true);

        for (int tick = 0; tick < 12; tick++) log.Tick();

        Assert.Equal(log.Elapsed - log.Since, log.Covered);
        Assert.Equal(byView ? [2, 0, 0] : [2, 1, 0], Tiers(world));
        Assert.Equal(byView ? 1 : 3, log.LastCovered);
    }

    #endregion
}
