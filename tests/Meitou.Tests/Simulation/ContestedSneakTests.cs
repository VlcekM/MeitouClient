using System.Numerics;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Tests.Combat;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Contested sneaking (docs/game/perception.md "Contested sneaking"): a player's character spots a rival human clan's sneaker, or one a code mod
/// marks, as an NPC spots the player's (view cone, light, stealth less its perception); any other sneaker it still sees all round, as the original.
/// </summary>
public class ContestedSneakTests
{
    /// <summary>
    /// The looker's perception and the sneaker's stealth term (0 to 1) in these scenes.
    /// </summary>
    const float Perception = 30, Stealth = 0.6f;

    /// <summary>
    /// The faction of an NPC sneaker (no human plays it) and of a second human clan.
    /// </summary>
    const int Outsiders = 3, Rivals = 5;

    /// <summary>
    /// An NPC sneaker right behind the player's character is seen all round, whatever its stealth: the original's player sight, kept.
    /// </summary>
    [Fact]
    public void An_unmarked_npc_sneaker_is_seen_all_round()
    {
        using var world = World();
        int looker = Looker(world);
        int sneaker = Character(world, Outsiders, new Vector3(0, 0, -100));
        world.Sight.Update(world);

        Assert.False(world.Sight.Contests(looker, sneaker));
        Assert.Equal(1, Sees(world, looker, sneaker));
        Assert.Equal(Stealth, world.Sight.SneakStealth(looker, sneaker, Stealth));
    }

    /// <summary>
    /// A sneaker a mod marks is in the looker's cone only ahead of it: behind it is not seen, ahead it is, at the NPC view factor.
    /// </summary>
    [Fact]
    public void A_marked_sneaker_is_seen_only_inside_the_cone()
    {
        using var world = World();
        int looker = Looker(world);
        int behind = Character(world, Outsiders, new Vector3(0, 0, -100), contested: true);
        int ahead = Character(world, Outsiders, new Vector3(0, 0, 100), contested: true);
        world.Sight.Update(world);

        Assert.True(world.Sight.Contests(looker, behind));
        Assert.Equal(0, Sees(world, looker, behind));
        Assert.InRange(Sees(world, looker, ahead), 0.01f, 0.75f);
    }

    /// <summary>
    /// The mark changes nothing for a target that does not sneak: the player's character sees it all round.
    /// </summary>
    [Fact]
    public void A_marked_character_that_does_not_sneak_is_seen_all_round()
    {
        using var world = World();
        int looker = Looker(world);
        int walker = Character(world, Outsiders, new Vector3(0, 0, -100), contested: true);
        world.Sight.Update(world);

        Assert.Equal(1, world.Sight.Sees(looker, walker, Eye(world, looker), At(world, walker), 1500));
    }

    /// <summary>
    /// The looker's perception comes off the sneaker's stealth term (its crossbows' perception, a share of 100), never below 0, for the view test
    /// and the spot meter alike.
    /// </summary>
    [Fact]
    public void Perception_comes_off_a_contested_sneakers_stealth()
    {
        using var world = World();
        int looker = Looker(world);
        int sneaker = Character(world, Outsiders, new Vector3(0, 0, 100), contested: true);
        world.Sight.Update(world);
        float share = StatGetter.Get(world.Characters.Cold(looker)!, StatsEnumerated.Perception, unmodified: false) / 100;

        Assert.True(share > 0);
        Assert.Equal(Stealth - share, world.Sight.SneakStealth(looker, sneaker, Stealth), 5);
        Assert.Equal(0, world.Sight.SneakStealth(looker, sneaker, share / 2));
        Assert.Equal(-1, world.Sight.SneakStealth(looker, sneaker, -1));
    }

    /// <summary>
    /// A rival human clan's sneaker is contested without a mark (multiplayer); the looker's own clan's is not.
    /// </summary>
    [Fact]
    public void A_rival_clans_sneaker_is_contested_and_a_clan_mates_is_not()
    {
        using var world = World();
        world.Players.AddFaction(Rivals);
        int looker = Looker(world);
        int rival = Character(world, Rivals, new Vector3(0, 0, -100), player: true);
        int mate = Character(world, world.Player.Faction, new Vector3(0, 0, -100), player: true, contested: true);
        world.Sight.Update(world);

        Assert.True(world.Sight.Contests(looker, rival));
        Assert.Equal(0, Sees(world, looker, rival));
        Assert.False(world.Sight.Contests(looker, mate));
        Assert.Equal(1, Sees(world, looker, mate));
    }

    /// <summary>
    /// An NPC looker never contests: it has the view cone anyway, and its spot meter takes the sneaker's stealth unchanged.
    /// </summary>
    [Fact]
    public void An_npc_looker_takes_the_stealth_unchanged()
    {
        using var world = World();
        int npc = Character(world, Outsiders, Vector3.Zero);
        int sneaker = Character(world, Rivals, new Vector3(0, 0, 100), contested: true);
        world.Sight.Update(world);

        Assert.False(world.Sight.Contests(npc, sneaker));
        Assert.Equal(Stealth, world.Sight.SneakStealth(npc, sneaker, Stealth));
    }

    #region Scene

    /// <summary>
    /// A flat, snapshot-free simulation world for sight tests.
    /// </summary>
    static SimWorld World() => new(new WorldSettings { Seed = 1, PublishSnapshots = false }, new OpenGroundWalkability((_, _) => 0), []);

    /// <summary>
    /// The player's character at the origin, facing +Z, with <see cref="Perception"/>.
    /// </summary>
    static int Looker(SimWorld world) => Character(world, world.Player.Faction, Vector3.Zero, player: true);

    /// <summary>
    /// Spawns a sneaking character of <paramref name="faction"/> at <paramref name="at"/> facing +Z.
    /// </summary>
    static int Character(SimWorld world, int faction, Vector3 at, bool player = false, bool contested = false)
    {
        var cold = new Combatant { Name = $"c{faction}" }.MakeCold();
        cold.Stats![StatsEnumerated.Perception] = Perception;
        cold.Faction = faction;
        cold.IsPlayer = player;
        cold.ContestedSneak = contested;
        cold.Orders |= CharacterOrders.Sneak;
        return world.Characters.Spawn(new CharacterHot { Position = at, Health = 100, Yaw = 0 }, cold, 0).Slot;
    }

    /// <summary>
    /// The looker's eye position in the scene.
    /// </summary>
    static Vector3 Eye(SimWorld world, int slot) => world.Characters.Next[slot].Position;

    /// <summary>
    /// The target's position in the scene.
    /// </summary>
    static Vector3 At(SimWorld world, int slot) => world.Characters.Next[slot].Position;

    /// <summary>
    /// The sight test of a sneaking target with <see cref="Stealth"/>, outdoors in full light.
    /// </summary>
    static float Sees(SimWorld world, int looker, int target) =>
        world.Sight.Sees(looker, target, Eye(world, looker), At(world, target), 1500, Stealth);

    #endregion
}
