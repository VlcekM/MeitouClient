using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Ground;

namespace Meitou.Simulation.Progression;

/// <summary>
/// A municipal terrain cut and its matching ground paint, kept together across tier changes and saves.
/// </summary>
sealed class HubGround(World world, TownSwaps swaps, string id)
{
    /// <summary>
    /// A road or arena must not bake the temporary grading of nearby lots into its own layer.
    /// </summary>
    readonly TerrainPatches _under = id == HubFoundations.PatchId
        ? world.Terrain.Patches.Without(HubFoundations.PatchId)
        : world.Terrain.Patches.Without(HubFoundations.PatchId).Without(HubPaving.PatchId).Without(id);

    /// <summary>
    /// Read the world's current patches even during load, before the shared ground reader has them.
    /// </summary>
    internal float Height(Vector2 at) => Height(world, swaps, at.X, at.Y, _under);

    /// <summary>
    /// Read a specific terrain state before or after grading the district.
    /// </summary>
    internal static float Height(World world, TownSwaps swaps, float x, float z, TerrainPatches patches) =>
        world.Terrain.Ground?.Invoke(x, z, patches) ?? swaps.GroundAt(x, z);

    /// <summary>
    /// A smooth falloff at both ends.
    /// </summary>
    internal static float Ease(float t)
    {
        t = Math.Clamp(t, 0, 1);
        return t * t * (3 - 2 * t);
    }

    /// <summary>
    /// Remove only the project's patches, exposing any underlying terrain and overlay again.
    /// </summary>
    internal static void Close(World world, string id)
    {
        if (world.Terrain.Patches.Find(id) is null && world.Maps.Patches.Paint.Find(id) is null) return;

        world.TakeTerrain([
            new RemoveTerrainPatch(id) { Tick = world.Tick },
            new RemoveMapPatch(MapKind.Paint, id) { Tick = world.Tick },
        ]);
    }

    /// <summary>
    /// Keep a saved cut in its existing layer order. Older saves acquire the same surface as a live promotion.
    /// </summary>
    internal void Open(Vector2 min, Vector2 max, Func<Vector2, float?> grade, Action<int, int, int, int, byte[]> paint)
    {
        var terrain = world.Terrain.Patches;
        var under = world.Maps.Patches.Paint.Without(HubPaving.PatchId);
        if (terrain.Find(id) is not null && under.Find(id) is not null) return;

        var changes = new List<SimCommand>();
        if (terrain.Find(id) is null)
            changes.Add(new SetTerrainPatch(Grade(min, max, grade)) { Tick = world.Tick });

        if (under.Find(id) is null)
            changes.Add(new SetMapPatch(Surface(min, max, under, paint)) { Tick = world.Tick });

        world.TakeTerrain(changes);
    }

    /// <summary>
    /// Rebuild the street network over the active cuts. Both layers must sit above roads added since the last promotion.
    /// </summary>
    internal void Repave(Vector2 min, Vector2 max, Func<Vector2, float?> grade, Action<int, int, int, int, byte[]> paint)
    {
        var terrain = Grade(min, max, grade);
        var surface = Surface(min, max, world.Maps.Patches.Paint.Without(HubPaving.PatchId).Without(id), paint);
        if (world.Terrain.Patches.Find(id)?.Hash == terrain.Hash && world.Maps.Patches.Paint.Find(id)?.Hash == surface.Hash)
            return;

        world.TakeTerrain([
            new RemoveTerrainPatch(id) { Tick = world.Tick },
            new RemoveMapPatch(MapKind.Paint, id) { Tick = world.Tick },
            new SetTerrainPatch(terrain) { Tick = world.Tick },
            new SetMapPatch(surface) { Tick = world.Tick },
        ]);
    }

    /// <summary>
    /// Leave the original heightmap visible wherever the grade returns no height.
    /// </summary>
    internal TerrainPatch Grade(Vector2 min, Vector2 max, Func<Vector2, float?> grade)
    {
        var (left, first) = WorldLayout.ToSample(min.X, min.Y);
        var (right, last) = WorldLayout.ToSample(max.X, max.Y);
        int x0 = (int)left, z0 = (int)first;
        int width = (int)right - x0 + 1, rows = (int)last - z0 + 1;
        var raw = new ushort[width * rows];
        var owned = new bool[raw.Length];

        for (int j = 0; j < rows; j++)
        {
            for (int i = 0; i < width; i++)
            {
                var sample = WorldLayout.FromSample(x0 + i, z0 + j);
                if (grade(new((float)sample.X, (float)sample.Z)) is not { } height) continue;

                int index = j * width + i;
                raw[index] = WorldLayout.HeightToRaw(height);
                owned[index] = true;
            }
        }

        return new(id, x0, z0, width, rows, raw, owned);
    }

    /// <summary>
    /// Own only the painted strip or clearing, keeping stronger existing road marks.
    /// </summary>
    MapPatch Surface(Vector2 min, Vector2 max, MapPatches under, Action<int, int, int, int, byte[]> paint)
    {
        var (x0, z0) = MapPatch.ToSample(MapKind.Paint, min.X, min.Y);
        var (x1, z1) = MapPatch.ToSample(MapKind.Paint, max.X, max.Y);
        int width = x1 - x0 + 1, rows = z1 - z0 + 1;
        var alpha = new byte[width * rows];
        paint(x0, z0, width, rows, alpha);

        var samples = new uint[alpha.Length];
        var owned = new bool[alpha.Length];
        for (int i = 0; i < alpha.Length; i++)
        {
            if (alpha[i] == 0) continue;
            under.TryGet(x0 + i % width, z0 + i / width, out uint previous);
            samples[i] = Math.Max(previous, (uint)alpha[i] << 24);
            owned[i] = true;
        }

        return new(MapKind.Paint, id, x0, z0, width, rows, samples, owned);
    }
}
