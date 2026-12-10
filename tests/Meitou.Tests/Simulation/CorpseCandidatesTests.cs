using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Production;

namespace Meitou.Tests.Simulation;

/// <summary>
/// <see cref="CorpseCandidates"/> (docs/simulation.md "Server scaling"): the bodies and the cages holding one that a pass of corpse finders chooses
/// among are what a plain scan of the table and of the fixtures finds, in the same order.
/// </summary>
public class CorpseCandidatesTests
{
    /// <summary>
    /// The kinds of character the table holds, in the order they repeat.
    /// </summary>
    enum Kind
    {
        /// <summary>
        /// Dead, of a carriable race, free: a body to carry.
        /// </summary>
        Body,

        /// <summary>
        /// Dead and a robot.
        /// </summary>
        DeadRobot,

        /// <summary>
        /// Dead and carried by someone.
        /// </summary>
        DeadCarried,

        /// <summary>
        /// Knocked out, alive.
        /// </summary>
        KnockedOut,

        /// <summary>
        /// Unhurt.
        /// </summary>
        Healthy,

        /// <summary>
        /// Dead, of a race that cannot be carried.
        /// </summary>
        DeadUncarriable,

        /// <summary>
        /// Dead and removed from the table again.
        /// </summary>
        Removed,
    }

    /// <summary>
    /// The race that cannot be carried.
    /// </summary>
    static readonly RaceData Heavy = ScalingCrowd.Person with { StringId = "19-c", Name = "Leviathan", Carriable = false };

    /// <summary>
    /// The characters made, by kind, in order of making.
    /// </summary>
    static Kind[] Kinds { get; } = Enum.GetValues<Kind>();

    /// <summary>
    /// Makes a character of a kind at its slot.
    /// </summary>
    static CharacterId Make(ScalingCages town, Kind kind, int k)
    {
        var world = town.World;
        var race = kind switch { Kind.DeadRobot => ScalingCrowd.Robot, Kind.DeadUncarriable => Heavy, _ => ScalingCrowd.Person };
        var id = ScalingCrowd.Spawn(world, k, 0, faction: 1, race: race);
        var body = ScalingCrowd.Body(world, id);
        if (kind is Kind.Body or Kind.DeadRobot or Kind.DeadCarried or Kind.DeadUncarriable or Kind.Removed) body.Kill();
        if (kind == Kind.KnockedOut) body.KnockOut(1000);
        if (kind == Kind.DeadCarried) world.Characters.Cold(id.Slot)!.CarriedBy = new CharacterId(0, 0);

        return id;
    }

    /// <summary>
    /// A town of 4 houses with 4 cages each and 70 characters, every kind in turn, those that are removed gone again; the cages hold the characters
    /// of every kind, one cage a stale occupant (a character removed), a few of them stay empty.
    /// </summary>
    static (ScalingCages Town, List<CharacterId> Ids) Setup()
    {
        var town = new ScalingCages();
        for (int h = 0; h < 4; h++) town.Add(ScalingCages.House("house-" + h, 4, h * 500));

        var ids = Enumerable.Range(0, 70).Select(k => Make(town, Kinds[k % Kinds.Length], k)).ToList();
        var cages = town.World.Fixtures.Cages;
        for (int c = 0; c < cages.Count - 3; c++) town.Imprison(cages[c], ids[c * 3 + 1]);

        for (int k = 0; k < ids.Count; k++)
        {
            if (Kinds[k % Kinds.Length] == Kind.Removed) town.World.Characters.Remove(ids[k]);
        }

        return (town, ids);
    }

    /// <summary>
    /// The slots of the dead that can be lifted, by a loop over the table: alive, dead, of a carriable race, not imprisoned, not carried.
    /// </summary>
    static List<int> PlainBodies(CharacterTable table)
    {
        var bodies = new List<int>();
        for (int s = 0; s < table.HighWater; s++)
        {
            if (table.Next[s].Alive && table.Cold(s) is { Medical.Dead: true, Race.Carriable: true, IsImprisoned: false } c && c.CarriedBy.IsNone) bodies.Add(s);
        }

        return bodies;
    }

    /// <summary>
    /// The cages whose occupant is alive in the table, dead and no robot, by a loop over every fixture, in registration order. The occupant need not
    /// be held there still.
    /// </summary>
    static List<Fixture> PlainCages(ScalingCages town)
    {
        var table = town.World.Characters;
        var cages = new List<Fixture>();
        foreach (var f in town.World.Fixtures.All)
        {
            if (f.Kind != FixtureKind.Cage || f.Occupant.IsNone || f.Occupant.Slot >= table.HighWater) continue;

            int slot = f.Occupant.Slot;
            bool alive = table.Next[slot].Alive && table.Next[slot].Generation == f.Occupant.Generation;
            if (alive && table.Cold(slot) is { Medical.Dead: true, Race.IsRobot: false }) cages.Add(f);
        }

        return cages;
    }

    /// <summary>
    /// The candidates are the plain scans' bodies and cages, in order: dead bodies that can be lifted and free (not a robot's, not a carried one, not
    /// one of a race that cannot be carried, not an imprisoned one), and the cages whose occupant is a dead non-robot, held or no longer held, and
    /// none of an empty cage, a cage of a removed occupant, a robot or a living one.
    /// </summary>
    [Fact]
    public void The_candidates_are_the_bodies_and_cages_a_plain_scan_finds()
    {
        var (town, _) = Setup();
        using var _ = town;

        var view = CorpseCandidates.Gather(town.World);

        Assert.Equal(PlainBodies(town.World.Characters), view.Bodies);
        Assert.Equal(PlainCages(town), view.Cages);
        Assert.InRange(view.Bodies.Count, 5, 40);
        Assert.InRange(view.Cages.Count, 2, 13);
        Assert.NotEqual(town.World.Fixtures.Cages.Count, view.Cages.Count);
    }

    /// <summary>
    /// A view gathered again after the world changed (a body picked up, a prisoner let out and a cage emptied, a new death) is the plain scans' of the
    /// new state, not the old one.
    /// </summary>
    [Fact]
    public void A_view_gathered_again_is_the_scan_of_the_new_state()
    {
        var (town, ids) = Setup();
        using var _ = town;
        var before = CorpseCandidates.Gather(town.World);

        town.World.Characters.Cold(before.Bodies[0])!.CarriedBy = new CharacterId(0, 0);
        town.World.Fixtures.Cages[town.World.Fixtures.Cages.Count - 1].Occupant = ids[Kinds.Length * 2];
        town.World.Fixtures.Cages[2].Occupant = CharacterId.None;
        ScalingCrowd.Body(town.World, ids[4]).Kill();
        var view = CorpseCandidates.Gather(town.World);

        Assert.Equal(PlainBodies(town.World.Characters), view.Bodies);
        Assert.Equal(PlainCages(town), view.Cages);
        Assert.NotEqual(before.Bodies, view.Bodies);
        Assert.NotEqual(before.Cages, view.Cages);
    }
}
