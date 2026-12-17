using System.Numerics;
using Meitou.Data.World;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;

namespace Meitou.Game.Rendering.Foliage;

/// <summary>
/// A part of a <see cref="FoliageRayMesh"/>: its buffers (the drawn ones), its index count, the alpha threshold of a cut-out part (0: opaque), and
/// where its indices start in <paramref name="Indices"/> (a generated level's range of the part's levels buffer).
/// </summary>
internal readonly record struct FoliageRayPart(DeviceBuffer Vertices, DeviceBuffer Indices, int IndexCount, float AlphaThreshold, int FirstIndex = 0);

/// <summary>
/// A resident foliage mesh as the traced scene takes it: the main mesh's parts and then the leaves', keyed by the asset's main
/// <see cref="FoliageGpuMesh"/> (a reload makes a new one). <see cref="Textures"/>: per part, this frame's bindless indices of its diffuse map and
/// of the map whose alpha cuts it out (the normal map, as the draws cut: <c>AlphaSource</c> 2), 0 when absent or not resident
/// (<see cref="FoliageRayScene.RefreshTextures"/>).
/// </summary>
internal sealed class FoliageRayMesh
{
    /// <summary>
    /// The asset's main mesh it was made for.
    /// </summary>
    public required object Key;

    /// <summary>
    /// The main mesh's parts, then the leaves'.
    /// </summary>
    public required FoliageRayPart[] Parts;

    /// <summary>
    /// A TERRAIN-mode rock.
    /// </summary>
    public required bool Rock;

    /// <summary>
    /// Per part this frame's bindless indices of its diffuse map and of its cut-out map (0: absent or not resident).
    /// </summary>
    public required (uint Diffuse, uint Alpha)[] Textures;

    /// <summary>
    /// Per part its diffuse map and its cut-out map.
    /// </summary>
    internal required (WorldTexture? Diffuse, WorldTexture? Alpha)[] Maps;

    /// <summary>
    /// The frame <see cref="Textures"/> were set in (-1: never).
    /// </summary>
    internal long Stamp = -1;
}

/// <summary>
/// The foliage in the ray-traced scene of the global illumination (docs/render-gi.md "Foliage"): the instances big enough to matter, and the
/// meshes as the traced scene takes them.
/// </summary>
sealed class FoliageRayScene(IGpuContext gpu, WorldTextureCache textures, Dictionary<ZoneCoordinate, FoliageZoneState> zones)
{
    #region Traced foliage

    /// <summary>
    /// The traced meshes by asset (made again when the asset's main mesh is a new one).
    /// </summary>
    readonly Dictionary<FoliageMeshAsset, FoliageRayMesh> _rayMeshes = [];

    /// <summary>
    /// The traced meshes of generated levels by asset and level (made again when the asset's levels are new ones).
    /// </summary>
    readonly Dictionary<(FoliageMeshAsset Asset, int Level), FoliageRayMesh> _levelMeshes = [];

    /// <summary>
    /// Counts the foliage meshes deleted: a traced scene built before a change holds structures and records of freed buffers.
    /// </summary>
    public int Generation { get; private set; }

    /// <summary>
    /// The usage a mesh buffer needs to be built into the traced scene (none without ray queries).
    /// </summary>
    public BufferUse Input => gpu.HasRayQuery ? BufferUse.RayInput : 0;

    /// <summary>
    /// A foliage mesh's buffers are being deleted: the traced scene drops what it built from them (<see cref="Generation"/>).
    /// </summary>
    public void MeshDeleted() => Generation++;

    /// <summary>
    /// Adds every laid-out instance whose bounding radius is at least <paramref name="minRadius"/> and whose bounding sphere comes within
    /// <paramref name="range"/> of <paramref name="eye"/>, with its mesh, transform, distance and bounding sphere. Instances of
    /// <paramref name="belowRadius"/> and up are left out (the traced sun's small foliage, past what the probes hold). With
    /// <paramref name="minAngle"/> above 0 only the instances whose radius is at least that share of their distance from some point within
    /// <paramref name="slack"/> of <paramref name="eye"/> (their size on screen), and the list's distance is then the distance from
    /// <paramref name="eye"/> over the radius (the largest on screen sorts first). A group is taken no further than <paramref name="drawn"/> says it
    /// is drawn: past it the rays saw plants the frame does not show, whose shadows lay on far hills with nothing above them. With
    /// <paramref name="level"/> an instance is taken at the generated level the frame draws it at (0: the mesh itself). Render thread (it may
    /// register bindless entries).
    /// </summary>
    public void Instances(Vector3 eye, float range, float minRadius,
        List<(FoliageRayMesh Mesh, Matrix4x4 Transform, float Distance, Vector4 Sphere, long Appeared)> into,
        float belowRadius = float.PositiveInfinity, float minAngle = 0, Func<FoliageGroup, float>? drawn = null,
        Func<FoliageGroup, Vector4, int>? level = null, float slack = 0)
    {
        foreach (var zone in zones.Values)
        {
            if (!zone.Ready) continue;

            foreach (var g in zone.Groups)
            {
                if (!Bounded(g) || g.MaxRadius < minRadius) continue;

                var nearest = Vector3.Clamp(eye, g.BoundMin, g.BoundMax);
                float groupDistance = Vector3.Distance(nearest, eye);
                float groupRange = drawn is null ? range : MathF.Min(range, drawn(g));
                if (groupDistance > groupRange || (minAngle > 0 && g.MaxRadius < minAngle * (groupDistance - slack))) continue;
                if (MeshFor(g.Asset) is not { } mesh) continue;
                AddInstances(g, mesh, eye, (groupRange, minRadius, belowRadius, minAngle, slack), into, level, FoliageRenderer.AppearedAt(g));
            }
        }
    }

    /// <summary>
    /// One group's instances for <see cref="Instances"/> (<paramref name="limits"/>: its range, radius limits, minimum angle and travel slack).
    /// </summary>
    void AddInstances(FoliageGroup g, FoliageRayMesh mesh, Vector3 eye,
        (float Range, float MinRadius, float BelowRadius, float MinAngle, float Slack) limits,
        List<(FoliageRayMesh Mesh, Matrix4x4 Transform, float Distance, Vector4 Sphere, long Appeared)> into, Func<FoliageGroup, Vector4, int>? level,
        long appeared)
    {
        var (range, minRadius, belowRadius, minAngle, slack) = limits;

        foreach (ref readonly var r in g.Instances.AsSpan())
        {
            if (r.Sphere.W < minRadius || r.Sphere.W >= belowRadius) continue;
            float d = Vector3.Distance(new Vector3(r.Sphere.X, r.Sphere.Y, r.Sphere.Z), eye) - r.Sphere.W;
            if (d > range) continue;

            var drawn = level is null ? mesh : LevelMesh(g.Asset, level(g, r.Sphere)) ?? mesh;
            if (minAngle <= 0) into.Add((drawn, r.Transform, d, r.Sphere, appeared));
            else if (r.Sphere.W >= minAngle * (d - slack)) into.Add((drawn, r.Transform, MathF.Max(d, 0) / r.Sphere.W, r.Sphere, appeared));
        }
    }

    /// <summary>
    /// The traced mesh of an asset's generated <paramref name="level"/> (null for level 0, or when the levels are not uploaded): the main mesh's
    /// vertices with that level's range of each part's levels buffer, the leaves as they are. Its key is the levels and the level, so the scene
    /// builds a structure per level and drops it with the levels (a reload makes new ones).
    /// </summary>
    FoliageRayMesh? LevelMesh(FoliageMeshAsset a, int level)
    {
        if (level <= 0 || !a.Resident || a.Main is not { } main || a.Lod is not { } lod || level >= lod.Levels) return null;
        if (_levelMeshes.TryGetValue((a, level), out var m) && Equals(m.Key, (lod, level))) return m;
        if (MeshFor(a) is not { } full) return null;

        var parts = (FoliageRayPart[])full.Parts.Clone();
        for (int p = 0; p < main.Parts.Count && p < lod.Parts.Length; p++)
        {
            var levels = lod.Parts[p];
            parts[p] = parts[p] with { Indices = levels.Indices, IndexCount = levels.Count[level], FirstIndex = levels.First[level] };
        }

        m = new FoliageRayMesh { Key = (lod, level), Parts = parts, Rock = full.Rock, Textures = new (uint, uint)[parts.Length], Maps = full.Maps };
        _levelMeshes[(a, level)] = m;
        return m;
    }

    /// <summary>
    /// A group's instance spheres and bounds, filled here when its mesh is resident and no cull has filled them yet (as the culls do: the mesh's
    /// bounds never change). The culls fill them only for groups they draw, so right after a load or a jump the traced scene found no group ready
    /// and held no foliage until its next rebuild.
    /// </summary>
    static bool Bounded(FoliageGroup g)
    {
        if (g.BoundsReady && g.SpheresReady) return true;
        if (!g.Asset.Resident || g.Asset.Main is null) return false;
        if (!g.SpheresReady)
        {
            FoliageCull.FillSpheres(g.Instances, g.Asset.Centre, g.Asset.Radius);
            g.SpheresReady = true;
        }

        if (!g.BoundsReady) g.ComputeBounds();
        return true;
    }

    /// <summary>
    /// Sets <paramref name="mesh"/>'s <see cref="FoliageRayMesh.Textures"/> for this frame (once a frame). Render thread (it may register bindless
    /// entries).
    /// </summary>
    public void RefreshTextures(FoliageRayMesh mesh)
    {
        long stamp = gpu.Frame.Number;
        if (mesh.Stamp == stamp) return;
        mesh.Stamp = stamp;
        for (int i = 0; i < mesh.Parts.Length; i++)
            mesh.Textures[i] = (Texture(mesh.Maps[i].Diffuse), Texture(mesh.Maps[i].Alpha));
    }

    /// <summary>
    /// The traced mesh of a resident asset (made on first use and when its main mesh was replaced), null when not resident.
    /// </summary>
    FoliageRayMesh? MeshFor(FoliageMeshAsset a)
    {
        if (!a.Resident || a.Main is not { } main) return null;
        if (_rayMeshes.TryGetValue(a, out var m) && ReferenceEquals(m.Key, main)) return m;
        var parts = new List<FoliageRayPart>();
        var maps = new List<(WorldTexture?, WorldTexture?)>();
        float mainCut = a.MainMaterial?.AlphaThreshold ?? 0;
        foreach (var p in main.Parts)
        {
            parts.Add(new FoliageRayPart(p.Vertices, p.Indices, p.Count, mainCut));
            maps.Add((a.MainMaterial?.Diffuse, mainCut > 0 ? a.MainMaterial?.Normal : null));
        }
        if (a.Leaves is { } leaves)
            foreach (var p in leaves.Parts)
            {
                // Leaves without a threshold still cut out at a half: an opaque card would shade like a wall.
                parts.Add(new FoliageRayPart(p.Vertices, p.Indices, p.Count,
                    a.LeavesMaterial is { AlphaThreshold: > 0 } lm ? lm.AlphaThreshold : 0.5f));
                maps.Add((a.LeavesMaterial?.Diffuse, a.LeavesMaterial?.Normal));
            }
        m = new FoliageRayMesh { Key = main, Parts = [.. parts], Rock = a.Terrain, Textures = new (uint, uint)[parts.Count], Maps = [.. maps] };
        _rayMeshes[a] = m;
        return m;
    }

    /// <summary>
    /// A texture's bindless index at the context's LOD bias (0: none, or not resident).
    /// </summary>
    public uint Texture(WorldTexture? t) => t is { Key: > 0 } ? textures.Index(t.Key, gpu.LodBias, 0) : 0;

    #endregion
}
