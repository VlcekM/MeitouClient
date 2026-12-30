using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Movement.Formations;
using Meitou.Simulation.Player;
using Meitou.Tests.Simulation;
using static Meitou.Tests.Bodies.BodyFixtures;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Formations;

/// <summary>
/// A squad following a character of another squad (docs/game/formations.md "Following another squad"): with Formation drag on it keeps its own
/// shape and spacing behind that character's squad instead of crowding round it.
/// </summary>
public class FollowOutsideSquadTests
{
    /// <summary>
    /// The player faction's index.
    /// </summary>
    const int PlayerFaction = 2;

    /// <summary>
    /// Where the squads start.
    /// </summary>
    static readonly Vector3 Start = new(1000, 300, 2000);

    /// <summary>
    /// The front of the shape stands a gap behind the followed one's back, and the shape is the one the squad follows its own leader in.
    /// </summary>
    [Fact]
    public void The_shape_stands_a_gap_behind_the_followed_one()
    {
        float[] radii = [4, 4, 4, 4];
        var behind = FollowSlots.Behind(FormationShape.Line, 5, radii, lead: 0, ahead: false, gap: 6);
        var own = FollowSlots.Of(FormationShape.Line, radii, 0, 6);

        Assert.Equal(5 + 6, behind.Select((p, k) => p.X - radii[k]).Min(), 3);
        for (int k = 1; k < radii.Length; k++) Assert.Equal(own[k] - own[0], behind[k] - behind[0]);
    }

    /// <summary>
    /// With the leader ahead, the leader walks alone a gap behind the followed one and the others' shape a gap behind the leader.
    /// </summary>
    [Fact]
    public void A_leader_ahead_walks_between_the_followed_one_and_its_shape()
    {
        float[] radii = [4, 4, 4, 4, 4];
        var behind = FollowSlots.Behind(FormationShape.Wedge, 4, radii, lead: 2, ahead: true, gap: 4);

        Assert.Equal(new Vector2(4 + 4 + 4, 0), behind[2]);
        foreach (int k in new[] { 0, 1, 3, 4 }) Assert.True(behind[k].X - radii[k] >= behind[2].X + radii[2] + 4 - 1e-3f, $"member {k} at {behind[k]}");
    }

    /// <summary>
    /// Bodyguards told to follow another squad's leader march behind that squad, in their own shape: none ahead of the one they follow, none
    /// inside its squad, and no two closer than its gap allows. Without the follow in shape each walked to its own drawn distance round the
    /// leader and the guards stood in a blob among the other squad.
    /// </summary>
    [Fact]
    public void Bodyguards_of_another_squad_march_behind_it_in_their_own_shape()
    {
        var rig = new Rig(drag: true);
        var guarded = rig.NewSquad();
        var leader = rig.Spawn(guarded, new Vector3(0, 0, 0));
        CharacterId[] escort = [rig.Spawn(guarded, new(-10, 0, -10)), rig.Spawn(guarded, new(10, 0, -10))];
        var guards = rig.NewSquad(FormationShape.Line, gap: 8);
        CharacterId[] bodyguards = [.. Enumerable.Range(0, 4).Select(k => rig.Spawn(guards, new(-30 + 20 * k, 0, -40)))];

        rig.World.Commands.Enqueue(new FollowOrder(escort, leader) { Tick = rig.World.Tick });
        rig.World.Commands.Enqueue(new FollowOrder(bodyguards, leader) { Tick = rig.World.Tick });
        rig.World.Commands.Enqueue(new MoveOrder([leader], Start + new Vector3(0, 0, 600)) { Tick = rig.World.Tick });
        rig.World.RunTicks(60 * 30);

        Assert.Equal(leader, guards.OutsideHead);
        var at = rig.At(leader);
        float escortBack = escort.Max(e => at.Z - rig.At(e).Z);
        foreach (var g in bodyguards)
        {
            var p = rig.At(g);
            Assert.True(at.Z - p.Z > escortBack, $"guard {g} at {p} is not behind the escort ({escortBack:0} behind {at})");
        }

        for (int a = 0; a < bodyguards.Length; a++)
            for (int b = a + 1; b < bodyguards.Length; b++)
            {
                float apart = Vector3.Distance(rig.At(bodyguards[a]), rig.At(bodyguards[b]));
                Assert.True(apart >= 2 * FormationLayout.HumanRadius + 4, $"guards {a} and {b} are {apart:0.0} apart");
            }
    }

    /// <summary>
    /// With Formation drag off a squad following another's leader is left as the original has it: no slots laid behind it.
    /// </summary>
    [Fact]
    public void Without_formation_drag_nothing_is_laid_behind_the_followed_one()
    {
        var rig = new Rig(drag: false);
        var leader = rig.Spawn(rig.NewSquad(), Vector3.Zero);
        var guards = rig.NewSquad();
        CharacterId[] bodyguards = [rig.Spawn(guards, new(-10, 0, -30)), rig.Spawn(guards, new(10, 0, -30))];

        rig.World.Commands.Enqueue(new FollowOrder(bodyguards, leader) { Tick = rig.World.Tick });
        rig.World.RunTicks(30);

        Assert.True(guards.OutsideHead.IsNone);
        Assert.Null(guards.OutsideSlots);
    }

    /// <summary>
    /// Flat open ground with the player and movement systems, Formation drag as given.
    /// </summary>
    sealed class Rig
    {
        /// <summary>
        /// The world.
        /// </summary>
        public SimWorld World { get; }

        /// <summary>
        /// A world on open ground, the player faction played.
        /// </summary>
        public Rig(bool drag)
        {
            var walk = new OpenGroundWalkability(SyntheticTown.Ground);
            World = new SimWorld(new WorldSettings { Seed = 11, PublishSnapshots = false }, walk,
                [new PlayerSystem(), new MovementSystem(new PathService(walk, true))]);
            World.Player.Faction = PlayerFaction;
            World.FormationDrag = drag;
            World.SquadFormations = drag;
        }

        /// <summary>
        /// A new squad of the player's in <paramref name="shape"/>, with a drag's <paramref name="gap"/> (below 0: none).
        /// </summary>
        public Squad NewSquad(FormationShape shape = FormationShape.Line, float gap = -1)
        {
            var squad = new Squad { Id = World.Squads.NextId(), TemplateId = "t", Faction = PlayerFaction, Shape = shape, FormationGap = gap };
            World.Squads.Add(squad);
            return squad;
        }

        /// <summary>
        /// A player character in <paramref name="squad"/> at <paramref name="offset"/> from the start; the first is its leader.
        /// </summary>
        public CharacterId Spawn(Squad squad, Vector3 offset)
        {
            var cold = new CharacterCold
            {
                Name = "S", Race = Human, Stats = new CharacterStats(), Medical = MedicalState.Create(Human, 50),
                Inventory = new(), IsPlayer = true, Faction = PlayerFaction, SquadId = squad.Id,
            };
            var id = World.Characters.Spawn(new CharacterHot
            {
                Position = Start + offset, MaxSpeed = 40, WalkSpeed = 15, Task = (byte)CharacterTask.Idle,
            }, cold, 0);
            squad.Members.Add(id);
            if (squad.Leader.IsNone) squad.Leader = id;
            return id;
        }

        /// <summary>
        /// Where a character stands.
        /// </summary>
        public Vector3 At(CharacterId id) => World.Characters.Next[id.Slot].Position;
    }
}
