using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Combat;

namespace Meitou.Game.Title;

/// <summary>
/// Keeps each pair of the title's road fight apart: its world has no fight footwork (the pursuit's band and repulsion), so blows and lunges carry the
/// two into each other, and facing a target a hair away turned them round every tick. At the end of each tick it pushes an overlapping pair back
/// apart, each half the way, along its last good axis. Each group occupies consecutive slots.
/// </summary>
sealed class TitleSpacing(int groups, int size) : ITickSystem
{
    /// <summary>
    /// The gap kept between the two bodies' radii: the fight steering's band never closes below it (<see cref="CombatSteering.Band"/>).
    /// </summary>
    const float MinGap = 1;

    /// <summary>
    /// The squared length below which a pair's offset gives no direction.
    /// </summary>
    const float Degenerate = 1e-4f;

    /// <summary>
    /// Last direction between each pair within a group, in slot order.
    /// </summary>
    readonly Vector2[] _axes = Enumerable.Repeat(Vector2.UnitY, groups * size * (size - 1) / 2).ToArray();

    /// <summary>
    /// Pushes every pair that came closer than its radii and <see cref="MinGap"/> back to that distance.
    /// </summary>
    public void SlowWorld(World world)
    {
        int pair = 0;
        int limit = Math.Min(groups * size, world.Characters.HighWater);
        for (int first = 0; first < limit; first += size)
        {
            int end = Math.Min(first + size, limit);
            for (int a = first; a < end; a++)
                for (int b = a + 1; b < end; b++)
                    Separate(world, a, b, size > 2 && a == first, ref _axes[pair++]);
        }
    }

    /// <summary>
    /// Separates the fighters in slots <paramref name="a"/> and <paramref name="b"/>, remembering their axis while it is well defined.
    /// </summary>
    static void Separate(World world, int a, int b, bool pursuing, ref Vector2 axis)
    {
        // A pair the title's Beak Thing struck down lies where it fell (TitleAmbush).
        if (Incapacitated(world, a) || Incapacitated(world, b)) return;

        var next = world.Characters.Next;
        var offset = new Vector2(next[b].Position.X - next[a].Position.X, next[b].Position.Z - next[a].Position.Z);
        float distance = offset.Length();
        if (distance * distance > Degenerate) axis = offset / distance;

        // The title has no pursuit system. Close the gap to the hunter at a walk after either fighter lunges out of range.
        if (pursuing && distance > AshlandsSwarm.Reach)
        {
            float step = Math.Min(distance - AshlandsSwarm.Reach, 18 * (float)world.TickSeconds);
            Shift(world, b, -axis * step);
            return;
        }

        float min = CombatSteering.Radius(world.Characters.Cold(a)) + CombatSteering.Radius(world.Characters.Cold(b)) + MinGap;
        if (distance >= min) return;

        var push = axis * ((min - distance) / 2);
        Shift(world, a, -push);
        Shift(world, b, push);
    }

    /// <summary>
    /// Whether the fighter in <paramref name="slot"/> is incapacitated.
    /// </summary>
    static bool Incapacitated(World world, int slot) => world.Characters.Cold(slot)?.Medical is { Incapacitated: true };

    /// <summary>
    /// Moves the fighter in <paramref name="slot"/> by <paramref name="by"/> on the ground.
    /// </summary>
    static void Shift(World world, int slot, Vector2 by)
    {
        ref var n = ref world.Characters.Next[slot];
        float x = n.Position.X + by.X;
        float z = n.Position.Z + by.Y;
        n.Position = new Vector3(x, world.Walkability.GroundHeight(x, z, n.Position.Y), z);
    }
}
