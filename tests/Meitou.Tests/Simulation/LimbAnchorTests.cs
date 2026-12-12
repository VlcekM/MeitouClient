using System.Numerics;
using System.Reflection;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Simulation;
using Meitou.Simulation.Ragdolls;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// What a dedicated server's ragdoll limb cull measures from (<see cref="LimbAnchors"/>, <see cref="RagdollSystem.LimbReach"/>, docs/simulation.md
/// "Server scaling", "Ragdoll limbs"): the nearest living character of a human faction instead of the camera; a single player's world still
/// measures from the camera.
/// </summary>
public class LimbAnchorTests
{
    /// <summary>
    /// The player's faction in these worlds; a clan is <see cref="ClanFaction"/>, and <see cref="NpcFaction"/> is played by nobody.
    /// </summary>
    const int PlayerFaction = 2, ClanFaction = 5, NpcFaction = 9;

    /// <summary>
    /// A world of no systems on open ground, a server's when <paramref name="server"/>, with a clan added to the player's faction.
    /// </summary>
    static SimWorld WorldOf(bool server)
    {
        var settings = new WorldSettings { Seed = 1, Threads = 1, PublishSnapshots = false, Server = server ? ServerScaling.Default : null };
        var world = new SimWorld(settings, new OpenGroundWalkability(SyntheticTown.Ground), []);
        world.Player.Faction = PlayerFaction;
        world.Players.AddFaction(ClanFaction);

        return world;
    }

    /// <summary>
    /// A character of <paramref name="faction"/> standing at <paramref name="at"/>.
    /// </summary>
    static CharacterId Spawn(SimWorld world, int faction, Vector3 at)
    {
        var hot = new CharacterHot { Position = at, Health = 100 };
        return world.Characters.Spawn(hot, new CharacterCold { Faction = faction }, 0);
    }

    /// <summary>
    /// Puts the character to <paramref name="at"/> in the buffer the limb cull reads (<see cref="CharacterTable.Next"/>), as a step of the tick would.
    /// </summary>
    static void Move(SimWorld world, CharacterId id, Vector3 at)
    {
        world.Characters.Next[id.Slot].Position = at;
    }

    /// <summary>
    /// A position <paramref name="x"/> along the ground.
    /// </summary>
    static Vector3 At(float x) => new(x, 300, 0);

    /// <summary>
    /// Whether the limb cull, asked at <paramref name="at"/>, holds a limb there too far to dangle (<c>RagdollSystem.BeyondLimbReach</c>, the
    /// cull's one decision; private, so asked by reflection).
    /// </summary>
    static bool Beyond(SimWorld world, Vector3 at)
    {
        var rigs = new CharacterRigs(new GameDatabase(), _ => null, _ => null);
        var method = typeof(RagdollSystem).GetMethod("BeyondLimbReach", BindingFlags.Instance | BindingFlags.NonPublic)!;

        return (bool)method.Invoke(new RagdollSystem(rigs), [world, at, null])!;
    }

    /// <summary>
    /// A limb is within reach of a living character of the player's faction or of a clan, at the reach given and not past it, also across the edge
    /// of a grid cell; the NPCs, a dead human character and a world with no human character anchor nothing.
    /// </summary>
    [Fact]
    public void A_limb_is_anchored_by_living_human_faction_characters_only_within_the_reach()
    {
        using var world = WorldOf(server: true);
        var anchors = new LimbAnchors();
        float reach = RagdollSystem.LimbReach;
        Spawn(world, PlayerFaction, At(1000));
        Spawn(world, ClanFaction, At(5000));
        Spawn(world, NpcFaction, At(3000));
        var dead = Spawn(world, PlayerFaction, At(8000));
        world.Characters.Next[dead.Slot].Alive = false;

        Assert.True(anchors.Within(world, At(1000 + reach - 1), reach));
        Assert.False(anchors.Within(world, At(1000 + reach + 1), reach));
        Assert.True(anchors.Within(world, At(5000 - reach + 1), reach));
        Assert.False(anchors.Within(world, At(3000), reach));
        Assert.False(anchors.Within(world, At(8000), reach));
        Assert.False(anchors.Within(world, At(20000), reach));
        Assert.True(anchors.Within(world, At(1000 + 0.1f), 0.5f), "an anchor in the cell of the probe, at a tiny reach");
        AssertAcrossCellEdge(world);
        Assert.False(new LimbAnchors().Within(WorldOf(server: true), At(0), reach), "no human character in the world");
    }

    /// <summary>
    /// A human character just inside one grid cell anchors a probe just inside the next, 100 units off, and none just past the
    /// widest reach the grid answers (the limb's own reach with its hysteresis). The grid is made once a tick, so this asks a new one.
    /// </summary>
    static void AssertAcrossCellEdge(SimWorld world)
    {
        float widest = RagdollSystem.LimbReach * 1.1f;
        float edge = 40 * widest;
        Spawn(world, PlayerFaction, At(edge - 0.5f));
        var anchors = new LimbAnchors();

        Assert.True(anchors.Within(world, At(edge + 99.5f), widest));
        Assert.False(anchors.Within(world, At(edge + widest), widest));
    }

    /// <summary>
    /// The anchors are read from the characters as they stand at the tick: a human character that has moved is the anchor where it now is, from
    /// the next tick on.
    /// </summary>
    [Fact]
    public void The_anchors_follow_the_characters_from_one_tick_to_the_next()
    {
        using var world = WorldOf(server: true);
        var anchors = new LimbAnchors();
        var human = Spawn(world, PlayerFaction, At(1000));
        float reach = RagdollSystem.LimbReach;

        Assert.True(anchors.Within(world, At(1100), reach));
        Assert.False(anchors.Within(world, At(9100), reach));

        world.RunTicks(1);
        Move(world, human, At(9000));

        Assert.False(anchors.Within(world, At(1100), reach));
        Assert.True(anchors.Within(world, At(9100), reach));
    }

    /// <summary>
    /// A server's cull ignores the camera and measures from the human characters: near one a limb dangles even with the camera far away, and far
    /// from every one it does not even with the camera on it. (A limb is too far past <see cref="RagdollSystem.LimbReach"/>.)
    /// </summary>
    [Fact]
    public void A_servers_limb_cull_measures_from_human_characters_not_the_camera()
    {
        using var world = WorldOf(server: true);
        Spawn(world, PlayerFaction, At(1000));
        float reach = RagdollSystem.LimbReach;

        world.ViewPosition = At(90000);

        Assert.False(Beyond(world, At(1000 + reach - 1)));
        Assert.True(Beyond(world, At(1000 + reach + 1)));

        world.ViewPosition = At(7000);

        Assert.True(Beyond(world, At(7000)));
        Assert.False(Beyond(world, At(1000)));
    }

    /// <summary>
    /// A single player's world is unchanged: the cull measures from the camera alone (never beyond with no camera), whatever characters stand
    /// where, a human character included.
    /// </summary>
    [Fact]
    public void A_single_players_limb_cull_still_measures_from_the_camera()
    {
        using var world = WorldOf(server: false);
        Spawn(world, PlayerFaction, At(1000));
        float reach = RagdollSystem.LimbReach;

        Assert.False(Beyond(world, At(50000)));

        world.ViewPosition = At(7000);

        Assert.False(Beyond(world, At(7000 + reach - 1)));
        Assert.True(Beyond(world, At(7000 + reach + 1)));
        Assert.True(Beyond(world, At(1000)));
    }
}
