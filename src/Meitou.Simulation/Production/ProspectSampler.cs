using System.Numerics;
using Meitou.Data.Gameplay.Construction;

namespace Meitou.Simulation.Production;

/// <summary>
/// The results window's resource order and map, shared by local worlds and replicas.
/// </summary>
internal static class ProspectSampler
{
    /// <summary>
    /// The results window's resources in its order, with the names of <c>FUN_140a0c300</c> (<b>Verified</b>; carbon is not listed).
    /// </summary>
    static readonly (int Resource, string Name)[] ProspectResources =
    [
        (MachineData.WaterResource, "Water"), (MachineData.GroundResource, "Fertility"), (ResourceField.StoneResource, "Stone"),
        (ResourceField.IronResource, "Iron"), (ResourceField.CopperResource, "Copper"),
    ];

    /// <summary>
    /// The authoritative resource values at the prospector's feet.
    /// </summary>
    internal static ProspectLine[] Readings(ResourceField resources, Vector3 at)
    {
        var found = new ProspectLine[ProspectResources.Length];
        for (int k = 0; k < found.Length; k++)
        {
            var (resource, name) = ProspectResources[k];
            found[k] = new ProspectLine(name, resources.Yield(resource, at));
        }

        return found;
    }

    /// <summary>
    /// The map's side in cells, using the unrounded science stat.
    /// </summary>
    internal static float Side(float skill) => skill * 0.01f * 246 + 6;

    /// <summary>
    /// The distance from the prospector to the edge of the sampled square in world units.
    /// </summary>
    internal static float HalfExtent(float skill) => skill * 0.01f * 6000 + 2000;

    /// <summary>
    /// The map's samples (<b>Verified</b>, <c>FUN_14049d850</c>): <c>int(s x 246 + 6)</c> cells a side over the square of half-side <c>s x 6000 +
    /// 2000</c> round the spot, s = science / 100. The field resources are read at every cell's centre by the spot's resources record
    /// (<c>uses_resources</c>), the rock ones list the rocks in range (<c>FUN_14049cd60</c>).
    /// </summary>
    internal static ProspectMap Sample(IWalkability walk, ResourceField resources, IResourceNodes? nodes, Vector3 at, float skill,
        CancellationToken cancellation = default)
    {
        int size = Math.Max(1, (int)Side(skill));
        float half = HalfExtent(skill), extent = 2 * half, x0 = at.X - half, z0 = at.Z - half, cell = extent / size;
        var heights = new float[size * size];
        var fields = new float[]?[ProspectResources.Length];
        var rocks = new IReadOnlyList<ProspectRock>[ProspectResources.Length];

        for (int k = 0; k < fields.Length; k++)
        {
            cancellation.ThrowIfCancellationRequested();
            int resource = ProspectResources[k].Resource;
            if (resource is MachineData.WaterResource or MachineData.GroundResource or ResourceField.StoneResource)
            {
                fields[k] = new float[size * size];
                rocks[k] = [];
                continue;
            }

            var near = nodes?.Near(resource, at.X, at.Z, extent * ProspectMap.RockRange) ?? [];
            rocks[k] = near
                .Select(n => new ProspectRock(n.Position.X, n.Position.Z, resources.NodeYield(resource, n.Position)))
                .ToArray();
        }

        for (int row = 0; row < size; row++)
        {
            cancellation.ThrowIfCancellationRequested();
            for (int col = 0; col < size; col++)
            {
                float x = x0 + (col + 0.5f) * cell, z = z0 + (row + 0.5f) * cell, y = walk.TerrainHeight(x, z);
                int i = row * size + col;
                heights[i] = y;

                for (int k = 0; k < fields.Length; k++)
                {
                    if (fields[k] is { } field) field[i] = resources.FieldYield(ProspectResources[k].Resource, new(x, y, z), at);
                }
            }
        }

        return new ProspectMap(size, x0, z0, extent, heights, fields, rocks);
    }
}