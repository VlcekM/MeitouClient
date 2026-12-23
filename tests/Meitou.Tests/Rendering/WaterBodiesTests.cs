using System.Numerics;
using Meitou.Game.Host.WorldSync;
using Meitou.Game.Rendering.Water;
using Meitou.Simulation;
using Meitou.Simulation.Carriers;
using Xunit;

namespace Meitou.Tests.Rendering;

/// <summary>
/// What the Meitou water's waves ask of what is drawn in and on them: the grid's draw order, and those on a mod's carrier.
/// </summary>
public class WaterBodiesTests
{
    /// <summary>
    /// The water writes no depth, so its grid is one index list that must hold every triangle once and run from the farthest band of rings to
    /// the eye (docs/render-water.md "Surface and waves"): a triangle listed twice blends twice, and a near band before a far one shows the far
    /// water through a crest.
    /// </summary>
    [Fact]
    public void The_waters_grid_lists_every_triangle_once_from_the_farthest_band_in()
    {
        const int segments = 64;
        var (positions, indices) = WaterRenderer.PolarGrid(segments);
        int rings = (positions.Length / 2 - 1) / segments, pairs = rings - 1;

        var seen = new HashSet<(uint, uint, uint)>();
        int lastBand = 0;
        for (int i = 0; i < indices.Length; i += 3)
        {
            Assert.True(seen.Add((indices[i], indices[i + 1], indices[i + 2])));
            if (indices[i] == 0) continue;   // the eye's fan, after every band

            int inner = (int)((Math.Min(indices[i], Math.Min(indices[i + 1], indices[i + 2])) - 1) / segments);
            int band = (pairs - 1 - inner) / WaterRenderer.GridBandPairs;
            Assert.True(band >= lastBand, $"triangle {i / 3} of ring pair {inner} comes after band {lastBand}");
            lastBand = band;
        }

        Assert.Equal(pairs * segments * 2 + segments, seen.Count);
        Assert.Equal(0u, indices[^3]);
    }

    /// <summary>
    /// A mod's carrier drawn off its simulated pose takes along whom it holds and whoever is on its floor, and nobody else: without it a rider
    /// sinks through a hull the mod draws on the waves.
    /// </summary>
    [Fact]
    public void Those_a_carrier_holds_or_has_on_its_floor_are_drawn_with_its_motion()
    {
        var carrier = new CarrierId(7, 1);
        var floor = new CarrierFloor(carrier, new Vector3(100, 50, 0), Quaternion.Identity, 2, [new FloorArea(new Vector2(-10, -10), new Vector2(10, 10))]);
        var now = new WorldSnapshot(0, []) { CarrierFloors = [floor] };
        var held = new CharacterSnapshot(new CharacterId(0, 0), null, Vector3.Zero, 0, []) { HeldBy = carrier };
        var free = new CharacterSnapshot(new CharacterId(1, 0), null, Vector3.Zero, 0, []);

        var motions = new CarrierMotions();
        Assert.Null(motions.Of(now, held, Vector3.Zero));

        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        motions.Set(carrier, new Vector3(100, 50, 0), new Vector3(0, 5, 0), turn);

        Assert.NotNull(motions.Of(now, held, new Vector3(500, 0, 500)));
        Assert.NotNull(motions.Of(now, free, new Vector3(105, 52, 5)));
        Assert.Null(motions.Of(now, free, new Vector3(130, 52, 0)));
        Assert.Null(motions.Of(now, free, new Vector3(105, 90, 5)));

        var moved = motions.Of(now, held, Vector3.Zero)!.Value.Moved(new Vector3(110, 50, 0));
        Assert.Equal(new Vector3(100, 55, -10), moved, (a, b) => Vector3.Distance(a, b) < 1e-3f);

        motions.Clear();
        Assert.Null(motions.Of(now, held, Vector3.Zero));
    }
}
