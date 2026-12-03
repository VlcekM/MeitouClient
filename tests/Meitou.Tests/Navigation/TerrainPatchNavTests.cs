using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Navigation;

namespace Meitou.Tests.Navigation;

/// <summary>
/// A zone's navmesh on a terrain patch (docs/game/terrain-patches.md "Followers"), on the Fog Islands (zone 14.26) of the install.
/// </summary>
[Slow]
[Collection(InstallNavmeshCollection.Name)]
public class TerrainPatchNavTests
{
    /// <summary>
    /// The Fog Islands zone used by the test.
    /// </summary>
    static readonly ZoneCoordinate FogIslands = new(14, 26);

    /// <summary>
    /// Open ground inland on the zone, 2,300 from its borders (<see cref="ZoneBorderTests"/>).
    /// </summary>
    static readonly Vector3 Inland = new(-80620, 709, -24171);

    /// <summary>
    /// How far the patch raises the ground at its middle.
    /// </summary>
    const float Raise = 100;

    /// <summary>
    /// A patched zone's cache key changes and its rebuilt triangles stand on the raised ground; a zone away from the patch keeps its key.
    /// </summary>
    [Fact]
    public void A_patched_zone_builds_on_the_new_ground_and_only_its_key_changes()
    {
        var install = InstallData.Install;
        Assert.SkipWhen(install is null, "Kenshi install not found");

        var runtime = new NavRuntimeBuildings();
        using var gatherer = new ZoneGeometryGatherer(install!, InstallData.FullLoadOrder!, InstallData.Levels!, InstallNavmesh.Collisions, runtime);
        var away = new ZoneCoordinate(17, 26);
        uint keyBefore = gatherer.BuildingHash(FogIslands), awayBefore = gatherer.BuildingHash(away);
        float before = NavHeightAtInland(gatherer);

        runtime.Terrain.Publish(TerrainPatches.Empty.With(Hill(install!)));

        Assert.NotEqual(keyBefore, gatherer.BuildingHash(FogIslands));
        Assert.Equal(awayBefore, gatherer.BuildingHash(away));
        Assert.InRange(NavHeightAtInland(gatherer), before + Raise - 10, before + Raise + 10);
    }

    /// <summary>
    /// The ground of the zone's navmesh, built alone, at <see cref="Inland"/>.
    /// </summary>
    static float NavHeightAtInland(ZoneGeometryGatherer gatherer)
    {
        var built = NavMeshPipeline.BuildZone(gatherer, gatherer.Gather(FogIslands), InstallNavmesh.Settings, out _, interiors: false);
        var mesh = ZoneKeptClosure.ResolveAlone(built, InstallNavmesh.Settings);
        var heights = new List<float>();
        mesh.HeightsAt(Inland.X, Inland.Z, heights);
        Assert.NotEmpty(heights);

        return heights.MinBy(h => MathF.Abs(h - Inland.Y));
    }

    /// <summary>
    /// A patch over the install's ground round <see cref="Inland"/>: raised by <see cref="Raise"/> within 20 samples of it, easing back to the
    /// ground over the next 20 (a slope of about 15°).
    /// </summary>
    static TerrainPatch Hill(Meitou.Content.GameInstall install)
    {
        const int half = 40;
        const int side = 2 * half + 1;
        var (column, row) = WorldLayout.ToSample(Inland.X, Inland.Z);
        int column0 = (int)Math.Round(column) - half, row0 = (int)Math.Round(row) - half;
        using var map = TerrainHeightmap.OpenBase(TerrainHeightmap.PathOf(install));
        var raw = map.ReadWindow(column0, row0, side, side).Raw;

        for (int j = 0; j < side; j++)
        {
            for (int i = 0; i < side; i++)
            {
                float weight = Math.Clamp((half - Math.Max(Math.Abs(i - half), Math.Abs(j - half))) / 20f, 0, 1);
                raw[j * side + i] = WorldLayout.HeightToRaw(WorldLayout.RawToHeight(raw[j * side + i]) + weight * Raise);
            }
        }

        return new TerrainPatch("test/hill", column0, row0, side, side, raw);
    }
}
