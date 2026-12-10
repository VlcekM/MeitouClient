using System.Numerics;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Population;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// The factions the player meets (<see cref="FactionsMet"/>, docs/simulation.md "Server scaling"): a parallel look over a grid and a serial apply give
/// the set of known factions, in the order the scan it replaced met them, with one worker and with several.
/// </summary>
public class FactionsMetTests
{
    #region Layout

    /// <summary>
    /// The characters in the table: enough for the gather pass and the look to be handed to the workers.
    /// </summary>
    const int Size = 4200;

    /// <summary>
    /// The factions the player knows before the pass.
    /// </summary>
    static readonly int[] KnownBefore = [10, 61];

    /// <summary>
    /// The slots of the player's characters that look (every one a multiple of 4, so each is on its turn at a period of 4), spread over the jobs.
    /// </summary>
    static readonly int[] LookerSlots = [0, 100, 260, 500, 1000, 1500, 2000, 2600, 3200, 4100];

    /// <summary>
    /// What a character is put through after it is made.
    /// </summary>
    enum Fate
    {
        /// <summary>
        /// Nothing: it stands there.
        /// </summary>
        Normal,

        /// <summary>
        /// It is knocked out.
        /// </summary>
        KnockedOut,

        /// <summary>
        /// Someone carries it.
        /// </summary>
        Carried,

        /// <summary>
        /// It is removed again: a free slot, not alive, with nothing in it.
        /// </summary>
        Removed,
    }

    /// <summary>
    /// A character to make.
    /// </summary>
    sealed record Seed(float X, float Z, int Faction, bool Player = false, Fate Fate = Fate.Normal);

    /// <summary>
    /// The race of a player's character that looks: a short sight (150 by day), shorter than the reach of a crowded look (250).
    /// </summary>
    static readonly RaceData ShortSighted = ScalingCrowd.Person with { VisionRangeMult = 0.1f };

    /// <summary>
    /// The sight range a <see cref="ShortSighted"/> character looks with in these worlds (the daylight is full).
    /// </summary>
    static float Range => AggroSystem.RangeOf(new CharacterCold { Race = ShortSighted }, AggroSystem.OutdoorSight);

    /// <summary>
    /// A point <paramref name="from"/> to <paramref name="to"/> away from (<paramref name="x"/>, <paramref name="z"/>), in a random direction.
    /// </summary>
    static (float X, float Z) Round(Random random, float x, float z, float from, float to)
    {
        double angle = random.NextDouble() * Math.Tau, distance = from + random.NextDouble() * (to - from);
        return (x + (float)(Math.Cos(angle) * distance), z + (float)(Math.Sin(angle) * distance));
    }

    /// <summary>
    /// <paramref name="count"/> characters round a point, each of a faction picked from <paramref name="factions"/>.
    /// </summary>
    static IEnumerable<Seed> Cluster(Random random, (float X, float Z) at, int count, float from, float to, int[] factions, Fate fate = Fate.Normal)
    {
        for (int k = 0; k < count; k++)
        {
            var (x, z) = Round(random, at.X, at.Z, from, to);
            yield return new Seed(x, z, factions[random.Next(factions.Length)], Fate: fate);
        }
    }

    /// <summary>
    /// The factions from <paramref name="first"/> up, <paramref name="count"/> of them.
    /// </summary>
    static int[] Factions(int first, int count) => [.. Enumerable.Range(first, count)];

    /// <summary>
    /// The player's characters that look, in the order of <see cref="LookerSlots"/>, and the characters round them. Each scenario sits by itself:
    /// <list type="bullet">
    /// <item>39 in range, the looker among them (no crowd): a faction beyond the range is not met;</item>
    /// <item>40 in range (a crowd): the factions out to 250 are met, those past it are not;</item>
    /// <item>40 in range but one of them removed: no crowd;</item>
    /// <item>characters on cell borders, on the looker's own cell and on the range's edge;</item>
    /// <item>a crowd on the corner of four cells at the origin, in every quadrant, with a band for the crowd's reach;</item>
    /// <item>a knocked-out, a carried and an NPC "looker": none of them meets anyone;</item>
    /// <item>two lookers by each other: one's far side is the other's near one.</item>
    /// </list>
    /// </summary>
    static (List<Seed> Lookers, List<Seed> Others) Scenarios(Random random)
    {
        var lookers = new List<Seed>();
        var others = new List<Seed>();

        // 39 in range: 38 round the looker, so no crowd; the band's faction 200 is out of its range.
        (float X, float Z) quiet = (6000, 4000);
        lookers.Add(new Seed(quiet.X, quiet.Z, 0, true));
        others.AddRange(Cluster(random, quiet, 38, 0, 100, Factions(10, 10)));
        others.AddRange(Cluster(random, quiet, 5, 170, 240, [200]));

        // 40 in range: a crowd, so the band (201) and a character 249 away (203) are met, one 260 away (202) not.
        (float X, float Z) crowd = (-6000, 4000);
        lookers.Add(new Seed(crowd.X, crowd.Z, 0, true));
        others.AddRange(Cluster(random, crowd, 39, 0, 100, Factions(20, 10)));
        others.AddRange(Cluster(random, crowd, 5, 170, 240, [201]));
        others.Add(new Seed(crowd.X + 249, crowd.Z, 203));
        others.Add(new Seed(crowd.X, crowd.Z - 260, 202));

        // On cell borders (multiples of 25), the edge of the range and the next cell over; 25 in range, so no crowd.
        (float X, float Z) border = (500, -500);
        lookers.Add(new Seed(border.X, border.Z, 0, true));
        for (int a = -150; a <= 150; a += 50)
        {
            for (int b = -150; b <= 150; b += 50) others.Add(new Seed(border.X + a, border.Z + b, 40 + Math.Abs(a / 50 * 3 + b / 50) % 13));
        }

        others.AddRange(Enumerable.Range(0, 6).Select(k => new Seed(border.X + 200, border.Z - 150 + k * 50, 220)));

        // A crowd at the origin: characters on the borders of the four cells round it, and a band at the crowd's reach.
        lookers.Add(new Seed(0, 0, 0, true));
        for (int a = -100; a <= 100; a += 25)
        {
            for (int b = -100; b <= 100; b += 25) others.Add(new Seed(a, b, 60 + Math.Abs(a / 25 * 7 + b / 25 * 3) % 23));
        }

        others.AddRange([new Seed(175, 125, 230), new Seed(-175, -125, 231), new Seed(-175, 125, 232), new Seed(175, -125, 233)]);

        // Unable to look: knocked out, carried, and an NPC; each has characters of a faction of its own beside it.
        lookers.Add(new Seed(20000, 0, 0, true, Fate.KnockedOut));
        lookers.Add(new Seed(20000, 5000, 0, true, Fate.Carried));
        lookers.Add(new Seed(-20000, -5000, 5));
        others.AddRange(Cluster(random, (20000, 0), 3, 20, 100, [301]));
        others.AddRange(Cluster(random, (20000, 5000), 3, 20, 100, [302]));
        others.AddRange(Cluster(random, (-20000, -5000), 3, 20, 100, [303]));

        // Two lookers 50 apart: a character 140 from the first is 190 from the second and meets only through the first.
        lookers.Add(new Seed(-30000, -30000, 0, true));
        lookers.Add(new Seed(-29950, -30000, 0, true));
        others.Add(new Seed(-30140, -30000, 310));

        // 40 in range with one of them removed: no crowd, so the band (204) is out of range.
        (float X, float Z) thinned = (30000, 30000);
        lookers.Add(new Seed(thinned.X, thinned.Z, 0, true));
        others.AddRange(Cluster(random, thinned, 38, 0, 100, Factions(80, 5)));
        others.AddRange(Cluster(random, thinned, 1, 0, 100, [90], Fate.Removed));
        others.AddRange(Cluster(random, thinned, 3, 170, 240, [204]));
        return (lookers, others);
    }

    /// <summary>
    /// The table's characters in slot order: the lookers at <see cref="LookerSlots"/> (the scenarios' last looker takes the last of them), the rest of
    /// the slots the scenarios' other characters and random ones, shuffled, so slot order is nothing like place order.
    /// </summary>
    static Seed[] Placed()
    {
        var random = new Random(5);
        var (lookers, others) = Scenarios(random);
        var background = Enumerable.Range(0, Size - lookers.Count - others.Count)
            .Select(_ => new Seed(random.Next(-60000, 60000), random.Next(-60000, 60000), 1 + random.Next(60)));
        var rest = new Queue<Seed>(others.Concat(background).OrderBy(_ => random.Next()));
        var seeds = new Seed[Size];
        for (int k = 0; k < lookers.Count; k++) seeds[LookerSlots[k]] = lookers[k];

        for (int slot = 0; slot < Size; slot++) seeds[slot] ??= rest.Dequeue();

        return seeds;
    }

    #endregion

    #region World

    /// <summary>
    /// A world of <see cref="Placed"/> characters with the player's game started and its grid built, as a tick leaves them: the player's characters
    /// that look have the short sight.
    /// </summary>
    static SimWorld Crowd(int threads)
    {
        var world = ScalingCrowd.World(threads);
        world.Player.Faction = 0;
        var table = world.Characters;
        var seeds = Placed();
        var ids = seeds.Select(seed => ScalingCrowd.Spawn(world, seed.X, seed.Z, seed.Faction, seed.Player, seed.Player ? ShortSighted : null)).ToArray();
        for (int slot = 0; slot < Size; slot++) Apply(world, seeds[slot].Fate, ids[slot], ids[1]);

        world.Grid.Build(table.Previous);
        world.Player.KnownFactions = new HashSet<int>(KnownBefore);
        return world;
    }

    /// <summary>
    /// Puts a character through its fate; a carried one is carried by <paramref name="carrier"/>.
    /// </summary>
    static void Apply(SimWorld world, Fate fate, CharacterId id, CharacterId carrier)
    {
        switch (fate)
        {
            case Fate.KnockedOut:
                ScalingCrowd.Body(world, id).KnockOut(1000);
                break;
            case Fate.Carried:
                world.Characters.Cold(id.Slot)!.CarriedBy = carrier;
                break;
            case Fate.Removed:
                world.Characters.Remove(id);
                break;
        }
    }

    #endregion

    #region Reference

    /// <summary>
    /// The scan the look replaced, as it ran before the grid: for each character on its turn (one slot in <paramref name="every"/>, from the tick's
    /// phase) that meets factions, count the living characters within its sight (itself included), widen to 250 when there are 40, and meet the
    /// faction of every other living character within that. Returns the factions in the order they were first met, those known left out.
    /// </summary>
    static List<int> PlainScan(SimWorld world, int every)
    {
        var table = world.Characters;
        var prev = table.Previous;
        var seen = new HashSet<int>(KnownBefore);
        var met = new List<int>();
        for (int i = (int)(world.Tick % every); i < prev.Length; i += every)
        {
            if (!prev[i].Alive || table.Cold(i) is not { } cold || !PopulationSystem.MeetsFactions(cold)) continue;

            var at = new Vector2(prev[i].Position.X, prev[i].Position.Z);
            float range = AggroSystem.RangeOf(cold, AggroSystem.OutdoorSight) * (0.5f + 0.5f * world.Sight.Daylight);
            if (CountWithin(prev, at, range) >= 40) range = MathF.Max(range, 250);

            for (int j = 0; j < prev.Length; j++)
            {
                if (j == i || !prev[j].Alive || table.Cold(j) is not { } other) continue;
                if (Vector2.DistanceSquared(at, new Vector2(prev[j].Position.X, prev[j].Position.Z)) < range * range && other.Faction >= 0
                        && seen.Add(other.Faction))
                    met.Add(other.Faction);
            }
        }

        return met;
    }

    /// <summary>
    /// How many living characters stand within <paramref name="range"/> of a point (a character there is counted, as the grid lookup counts it).
    /// </summary>
    static int CountWithin(ReadOnlySpan<CharacterHot> prev, Vector2 at, float range)
    {
        int count = 0;
        for (int j = 0; j < prev.Length; j++)
        {
            if (prev[j].Alive && Vector2.DistanceSquared(at, new Vector2(prev[j].Position.X, prev[j].Position.Z)) < range * range) count++;
        }

        return count;
    }

    #endregion

    #region Tests

    /// <summary>
    /// With one worker and with several, the factions the player knows after the pass are those of the plain scan, in the same order: the crowd of
    /// 40 (and the one of 39 that is no crowd), characters on cell borders and on the edge of the range, in every quadrant, two lookers by each
    /// other, and lookers that are down, carried or no player's meet what a scan meets, however the characters lie in the table.
    /// </summary>
    [Theory]
    [InlineData(1, 1)]
    [InlineData(4, 1)]
    [InlineData(8, 1)]
    [InlineData(1, 4)]
    [InlineData(4, 4)]
    public void The_factions_met_are_those_of_a_plain_scan_in_its_order(int threads, int every)
    {
        using var world = Crowd(threads);
        var expected = KnownBefore.Concat(PlainScan(world, every)).ToList();

        new FactionsMet().Run(world, null, null, every);

        Assert.Equal(expected, world.Player.KnownFactions.ToList());
    }

    /// <summary>
    /// The scenarios of the test above reach what they are made for: the reference result holds the crowd's band and the characters a crowd's reach
    /// takes (201, 203, 230), not those out of a quiet look's range or of any look (200, 202, 204, 220, 301, 302, 303), and a character met through
    /// one of two lookers (310); the faction known before is not met again.
    /// </summary>
    [Fact]
    public void The_layout_exercises_the_crowd_the_borders_and_the_lookers_that_cannot_look()
    {
        using var world = Crowd(1);
        Assert.InRange(Range, 100, 249);

        var met = PlainScan(world, 1);

        Assert.All(new[] { 201, 203, 230, 231, 232, 233, 310 }, faction => Assert.Contains(faction, met));
        Assert.All(new[] { 200, 202, 204, 220, 301, 302, 303, 10, 61 }, faction => Assert.DoesNotContain(faction, met));
        Assert.True(met.Count > 30);
    }

    #endregion
}
