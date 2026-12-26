using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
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
/// The generated-level selection rules of the main view as the traced foliage scene takes them (<see cref="FoliageRayScene.Instances"/>).
/// </summary>
internal readonly record struct RayLodView(bool Active, float PixelsPerRadian, float Tolerance, float FarDistance, bool ScreenLod, float TriPixels,
    float Multiple);

/// <summary>
/// A resident foliage mesh as the traced scene takes it: the main mesh's parts and then the leaves', keyed by the asset's main
/// <see cref="FoliageGpuMesh"/> or the level instance itself (a reload makes a new one). <see cref="Textures"/>: per part, this frame's bindless
/// indices of its diffuse map and of the map whose alpha cuts it out (the normal map, as the draws cut: <c>AlphaSource</c> 2), 0 when absent or not
/// resident (<see cref="FoliageRayScene.RefreshTextures"/>).
/// </summary>
internal sealed class FoliageRayMesh
{
    /// <summary>
    /// The identity key under which bottom-level structures cache this mesh.
    /// </summary>
    public required object Key;

    /// <summary>
    /// The main GPU mesh whose vertex buffers <see cref="Parts"/> read.
    /// </summary>
    internal required FoliageGpuMesh Main;

    /// <summary>
    /// The leaves GPU mesh whose buffers <see cref="Parts"/> read, if any.
    /// </summary>
    internal FoliageGpuMesh? Leaves;

    /// <summary>
    /// The generated level set whose index buffers <see cref="Parts"/> read, if any.
    /// </summary>
    internal FoliageRockLod? Lod;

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

    /// <summary>
    /// Whether every GPU buffer <see cref="Parts"/> read is still resident (not disposed).
    /// </summary>
    internal bool IsAlive => !Main.Disposed && (Leaves is null || !Leaves.Disposed) && (Lod is null || !Lod.Disposed);
}

/// <summary>
/// The foliage in the ray-traced scene of the global illumination (docs/render-gi.md "Foliage"): the instances big enough to matter, and the
/// meshes as the traced scene takes them.
/// </summary>
sealed class FoliageRayScene(IGpuContext gpu, WorldTextureCache textures, Dictionary<ZoneCoordinate, FoliageZoneState> zones)
{
    #region Traced foliage

    /// <summary>
    /// One candidate instance's sort key and index into <see cref="_hits"/>.
    /// </summary>
    internal readonly struct RayOrder(float key, int index) : IComparable<RayOrder>
    {
        /// <summary>
        /// The sort key (distance, or distance over radius when angled).
        /// </summary>
        public readonly float Key = key;

        /// <summary>
        /// The candidate's index in <see cref="_hits"/>.
        /// </summary>
        public readonly int Index = index;

        /// <summary>
        /// Orders ascending by <see cref="Key"/>, breaking ties by <see cref="Index"/>.
        /// </summary>
        public int CompareTo(RayOrder other)
        {
            int c = Key.CompareTo(other.Key);
            return c != 0 ? c : Index.CompareTo(other.Index);
        }
    }

    /// <summary>
    /// Scratch: the groups scanned in the current <see cref="Instances"/> call, with their base traced mesh and appearance tick.
    /// </summary>
    readonly List<(FoliageGroup Group, FoliageRayMesh Mesh, long Appeared)> _groups = [];

    /// <summary>
    /// Scratch: the matching instances of the current <see cref="Instances"/> call (group index, instance index, surface distance).
    /// </summary>
    readonly List<(int Group, int Instance, float Distance)> _hits = [];

    /// <summary>
    /// Scratch: the sort keys of <see cref="_hits"/>, partitioned and sorted over the top budget.
    /// </summary>
    readonly List<RayOrder> _orders = [];

    /// <summary>
    /// Scratch: the matching small-foliage instances of a combined <see cref="InstancesPair"/> call.
    /// </summary>
    readonly List<(int Group, int Instance, float Distance)> _smallHits = [];

    /// <summary>
    /// Scratch: the sort keys of <see cref="_smallHits"/>, partitioned and sorted over the small-foliage budget.
    /// </summary>
    readonly List<RayOrder> _smallOrders = [];

    /// <summary>
    /// Counts the foliage meshes deleted: kept for diagnostics and external checks.
    /// </summary>
    public int Generation { get; private set; }

    /// <summary>
    /// The usage a mesh buffer needs to be built into the traced scene (none without ray queries).
    /// </summary>
    public BufferUse Input => gpu.HasRayQuery ? BufferUse.RayInput : 0;

    /// <summary>
    /// A foliage mesh's buffers are being deleted.
    /// </summary>
    public void MeshDeleted() => Generation++;

    /// <summary>
    /// Adds up to <paramref name="limit"/> laid-out instances (nearest or largest on screen first) whose bounding radius is at least
    /// <paramref name="minRadius"/> and below <paramref name="belowRadius"/>, within <paramref name="range"/> of <paramref name="eye"/>. With
    /// <paramref name="minAngle"/> above 0 only instances whose radius is at least that share of their distance from some point within
    /// <paramref name="slack"/> of <paramref name="eye"/> qualify, ordered by distance over radius. A group reaches no further than
    /// <paramref name="drawn"/> allows, and rocks take the generated level <paramref name="lod"/> selects. Render thread (it may register bindless
    /// entries).
    /// </summary>
    public void Instances(Vector3 eye, float range, float minRadius,
        List<(FoliageRayMesh Mesh, Matrix4x4 Transform, float Distance, Vector4 Sphere, long Appeared)> into,
        float belowRadius = float.PositiveInfinity, float minAngle = 0, Func<FoliageGroup, float>? drawn = null,
        Func<FoliageZoneState, float>? zoneMargin = null, RayLodView lod = default, float slack = 0, int limit = int.MaxValue,
        bool sortTop = true)
    {
        if (limit <= 0) return;

        _groups.Clear();
        _hits.Clear();
        _orders.Clear();

        ScanZones(eye, range, (minRadius, belowRadius, minAngle, slack), drawn, zoneMargin);
        EmitTop(_hits, _orders, into, lod, limit, sortTop);
    }

    /// <summary>
    /// Snapshot of one ready foliage group for lock-free background gathering (<see cref="GatherJob"/>).
    /// </summary>
    internal readonly record struct GatherGroup(
        FoliageGroup Group,
        FoliageGroup.SphereSoA Spheres,
        FoliageRayMesh BaseMesh,
        FoliageRayMesh?[]? LevelMeshes,
        float[]? LodErrors,
        int LodLevels,
        long Appeared,
        float GroupRange,
        bool CanBig,
        bool CanSmall);

    /// <summary>
    /// Scratch buffers for a background gather task so it shares no mutable state with the render thread.
    /// </summary>
    internal sealed class GatherScratch
    {
        public readonly List<(int Group, int Instance, float Distance)> Hits = [];
        public readonly List<RayOrder> Orders = [];
        public readonly List<(int Group, int Instance, float Distance)> SmallHits = [];
        public readonly List<RayOrder> SmallOrders = [];
    }

    /// <summary>
    /// Snapshots ready foliage groups within <paramref name="range"/> of <paramref name="eye"/> on the render thread so
    /// <see cref="RunGatherPair"/> can scan spheres and select top candidates on a background worker.
    /// </summary>
    public void PrepareGatherPair(Vector3 eye, float range, float bigMinRadius, float smallMinRadius, float smallMinAngle,
        List<GatherGroup> into, Func<FoliageGroup, float>? drawn = null, Func<FoliageZoneState, float>? zoneMargin = null,
        RayLodView lod = default, float smallSlack = 0)
    {
        into.Clear();
        foreach (var zone in zones.Values)
        {
            if (!zone.Ready) continue;

            float margin = zoneMargin is null ? Math.Max(zone.Margin, 2048f) : zoneMargin(zone);
            float zoneDist = FoliageRenderer.BoxDistance(zone.X0, zone.Z0, WorldLayout.ZoneSize, eye);
            if (zoneDist > range + margin) continue;

            float minZoneDist = MathF.Max(zoneDist - margin, 0f);
            foreach (var g in zone.Groups)
            {
                var a = g.Asset;
                if (!a.Drawable || a.Main is null) continue;

                float maxPossibleRadius = a.Radius * g.MaxScale;
                if (maxPossibleRadius < smallMinRadius) continue;

                float groupRange = drawn is null ? range : MathF.Min(range, drawn(g));
                if (minZoneDist > groupRange) continue;

                bool zoneCanBig = maxPossibleRadius >= bigMinRadius;
                bool zoneCanSmall = smallMinAngle <= 0 || maxPossibleRadius >= smallMinAngle * (minZoneDist - smallSlack);
                if (!zoneCanBig && !zoneCanSmall) continue;
                if (!Bounded(g) || g.MaxRadius < smallMinRadius) continue;

                bool canBig = g.MaxRadius >= bigMinRadius;
                bool canSmall = g.MinRadius < bigMinRadius;
                if (!canBig && !canSmall) continue;

                var nearest = Vector3.Clamp(eye, g.BoundMin, g.BoundMax);
                float groupDistance = Vector3.Distance(nearest, eye);
                if (groupDistance > groupRange) continue;

                if (canSmall && smallMinAngle > 0 && g.MaxRadius < smallMinAngle * (groupDistance - smallSlack)) canSmall = false;
                if (!canBig && !canSmall) continue;
                if (MeshFor(a) is not { } mesh) continue;

                float[]? lodErrors = null;
                FoliageRayMesh?[]? levelMeshes = null;
                int lodLevels = 0;
                if (lod.Active && a.Terrain && a.Lod is { Levels: > 1 } rockLod)
                {
                    lodLevels = rockLod.Levels;
                    lodErrors = rockLod.Effective(lod.Tolerance, lod.TriPixels, lod.Multiple);
                    for (int lv = 1; lv < lodLevels; lv++) LevelMesh(a, mesh, rockLod, lv);
                    levelMeshes = rockLod.RayMeshes;
                }

                into.Add(new GatherGroup(g, g.EnsureSpheres(), mesh, levelMeshes, lodErrors, lodLevels,
                    FoliageRenderer.AppearedAt(g), groupRange, canBig, canSmall));
            }
        }
    }

    /// <summary>
    /// Scans <paramref name="groups"/> on a background worker using <paramref name="scratch"/> and writes winning big/small candidates.
    /// </summary>
    public static void RunGatherPair(List<GatherGroup> groups, GatherScratch scratch, Vector3 eye,
        float bigMinRadius, float smallMinRadius, float smallMinAngle, float smallSlack, RayLodView lod,
        List<(FoliageRayMesh Mesh, Matrix4x4 Transform, float Distance, Vector4 Sphere, long Appeared)> bigInto, int bigLimit,
        List<(FoliageRayMesh Mesh, Matrix4x4 Transform, float Distance, Vector4 Sphere, long Appeared)> smallInto, int smallLimit,
        bool sortTop = true)
    {
        scratch.Hits.Clear();
        scratch.Orders.Clear();
        scratch.SmallHits.Clear();
        scratch.SmallOrders.Clear();
        if (bigLimit <= 0 && smallLimit <= 0) return;

        float maxAngleDistance = smallMinAngle > 0 ? 1f + 1f / smallMinAngle : 0f;
        for (int gi = 0; gi < groups.Count; gi++)
        {
            var item = groups[gi];
            if (item.CanBig && !item.CanSmall)
                ScanGroupBig(item.Spheres, gi, eye, item.GroupRange, bigMinRadius, scratch.Hits, scratch.Orders);
            else if (!item.CanBig)
                ScanGroupSmall(item.Spheres, gi, eye, item.GroupRange, smallMinRadius, bigMinRadius, smallMinAngle, smallSlack,
                    maxAngleDistance, scratch.SmallHits, scratch.SmallOrders);
            else
                ScanGroupBoth(item.Spheres, gi, eye, item.GroupRange, bigMinRadius, smallMinRadius, smallMinAngle, smallSlack,
                    maxAngleDistance, scratch.Hits, scratch.Orders, scratch.SmallHits, scratch.SmallOrders);
        }

        if (bigLimit > 0) EmitTopSnapshot(groups, scratch.Hits, scratch.Orders, bigInto, lod, bigLimit, sortTop);
        if (smallLimit > 0) EmitTopSnapshot(groups, scratch.SmallHits, scratch.SmallOrders, smallInto, lod, smallLimit, sortTop);
    }

    /// <summary>
    /// Thread-safe <see cref="EmitTop"/> over pre-snapshotted <see cref="GatherGroup"/> entries.
    /// </summary>
    static void EmitTopSnapshot(List<GatherGroup> groups, List<(int Group, int Instance, float Distance)> hitList, List<RayOrder> orderList,
        List<(FoliageRayMesh Mesh, Matrix4x4 Transform, float Distance, Vector4 Sphere, long Appeared)> into, RayLodView lod, int limit,
        bool sortTop)
    {
        if (orderList.Count == 0) return;

        int take = Math.Min(orderList.Count, limit);
        var orders = CollectionsMarshal.AsSpan(orderList);
        if (orders.Length > take) SelectTop(orders, take);

        var top = orders[..take];
        if (sortTop) top.Sort();

        var groupSpan = CollectionsMarshal.AsSpan(groups);
        var hits = CollectionsMarshal.AsSpan(hitList);
        for (int i = 0; i < top.Length; i++)
        {
            var order = top[i];
            var hit = hits[order.Index];
            ref readonly var g = ref groupSpan[hit.Group];
            ref readonly var rec = ref g.Group.Instances[hit.Instance];
            var drawn = SelectSnapshotMesh(in g, rec.Sphere.W, hit.Distance, in lod);
            into.Add((drawn, rec.Transform, order.Key, rec.Sphere, g.Appeared));
        }
    }

    /// <summary>
    /// Resolves the pre-built rock LOD mesh from a <see cref="GatherGroup"/> without mutating <see cref="FoliageRockLod"/>.
    /// </summary>
    static FoliageRayMesh SelectSnapshotMesh(in GatherGroup g, float radius, float surfaceDistance, in RayLodView lodView)
    {
        if (g.LodErrors is null || g.LevelMeshes is null || g.LodLevels <= 1) return g.BaseMesh;

        float distance = MathF.Max(surfaceDistance, 1f);
        float pixels = radius * lodView.PixelsPerRadian / distance;
        float tolerance = lodView.Tolerance * (lodView.FarDistance > 0f ? MathF.Max(1f, distance / lodView.FarDistance) : 1f);
        int level = 0;
        while (level + 1 < g.LodLevels && g.LodErrors[level + 1] * pixels <= tolerance) level++;

        return level > 0 && level < g.LevelMeshes.Length && g.LevelMeshes[level] is { } lv ? lv : g.BaseMesh;
    }

    /// <summary>
    /// Collects both big (<paramref name="bigMinRadius"/> and above, nearest first) and small (<paramref name="smallMinRadius"/> up to
    /// <paramref name="bigMinRadius"/>, at least <paramref name="smallMinAngle"/> angular radius with <paramref name="smallSlack"/> travel slack,
    /// largest on screen first) instances within <paramref name="range"/> of <paramref name="eye"/> in a single pass over ready zones. Render thread.
    /// </summary>
    public void InstancesPair(Vector3 eye, float range, float bigMinRadius, float smallMinRadius, float smallMinAngle,
        List<(FoliageRayMesh Mesh, Matrix4x4 Transform, float Distance, Vector4 Sphere, long Appeared)> bigInto, int bigLimit,
        List<(FoliageRayMesh Mesh, Matrix4x4 Transform, float Distance, Vector4 Sphere, long Appeared)> smallInto, int smallLimit,
        Func<FoliageGroup, float>? drawn = null, Func<FoliageZoneState, float>? zoneMargin = null, RayLodView lod = default, float smallSlack = 0,
        bool sortTop = true)
    {
        if (bigLimit <= 0 && smallLimit <= 0) return;

        _groups.Clear();
        _hits.Clear();
        _orders.Clear();
        _smallHits.Clear();
        _smallOrders.Clear();

        ScanZonesPair(eye, range, (bigMinRadius, smallMinRadius, smallMinAngle, smallSlack), drawn, zoneMargin);
        if (bigLimit > 0) EmitTop(_hits, _orders, bigInto, lod, bigLimit, sortTop);
        if (smallLimit > 0) EmitTop(_smallHits, _smallOrders, smallInto, lod, smallLimit, sortTop);
    }

    /// <summary>
    /// Collects big and small candidates across ready zones in one pass, skipping groups whose radius or distance range excludes both buckets.
    /// </summary>
    void ScanZonesPair(Vector3 eye, float range, (float BigMin, float SmallMin, float SmallAngle, float SmallSlack) limits,
        Func<FoliageGroup, float>? drawn, Func<FoliageZoneState, float>? zoneMargin)
    {
        var (bigMin, smallMin, smallAngle, smallSlack) = limits;
        float maxAngleDistance = smallAngle > 0 ? 1f + 1f / smallAngle : 0f;

        foreach (var zone in zones.Values)
        {
            if (!zone.Ready) continue;

            float margin = zoneMargin is null ? Math.Max(zone.Margin, 2048f) : zoneMargin(zone);
            float zoneDist = FoliageRenderer.BoxDistance(zone.X0, zone.Z0, WorldLayout.ZoneSize, eye);
            if (zoneDist > range + margin) continue;

            float minZoneDist = MathF.Max(zoneDist - margin, 0f);
            foreach (var g in zone.Groups)
            {
                var a = g.Asset;
                if (!a.Drawable || a.Main is null) continue;

                float maxPossibleRadius = a.Radius * g.MaxScale;
                if (maxPossibleRadius < smallMin) continue;

                float groupRange = drawn is null ? range : MathF.Min(range, drawn(g));
                if (minZoneDist > groupRange) continue;

                bool zoneCanBig = maxPossibleRadius >= bigMin;
                bool zoneCanSmall = smallAngle <= 0 || maxPossibleRadius >= smallAngle * (minZoneDist - smallSlack);
                if (!zoneCanBig && !zoneCanSmall) continue;
                if (!Bounded(g) || g.MaxRadius < smallMin) continue;

                bool canBig = g.MaxRadius >= bigMin;
                bool canSmall = g.MinRadius < bigMin;
                if (!canBig && !canSmall) continue;

                var nearest = Vector3.Clamp(eye, g.BoundMin, g.BoundMax);
                float groupDistance = Vector3.Distance(nearest, eye);
                if (groupDistance > groupRange) continue;

                if (canSmall && smallAngle > 0 && g.MaxRadius < smallAngle * (groupDistance - smallSlack)) canSmall = false;
                if (!canBig && !canSmall) continue;
                if (MeshFor(a) is not { } mesh) continue;

                int groupIndex = _groups.Count;
                _groups.Add((g, mesh, FoliageRenderer.AppearedAt(g)));
                var spheres = g.EnsureSpheres();
                if (canBig && !canSmall) ScanGroupBig(spheres, groupIndex, eye, groupRange, bigMin);
                else if (!canBig) ScanGroupSmall(spheres, groupIndex, eye, groupRange, smallMin, bigMin, smallAngle, smallSlack, maxAngleDistance);
                else ScanGroupBoth(spheres, groupIndex, eye, groupRange, bigMin, smallMin, smallAngle, smallSlack, maxAngleDistance);
            }
        }
    }

    /// <summary>
    /// Scans a pure big-foliage group's SoA spheres into <see cref="_hits"/> and <see cref="_orders"/> using 8-wide SIMD culling.
    /// </summary>
    void ScanGroupBig(FoliageGroup.SphereSoA spheres, int groupIndex, Vector3 eye, float range, float bigMin) =>
        ScanGroupBig(spheres, groupIndex, eye, range, bigMin, _hits, _orders);

    /// <summary>
    /// Scans a pure big-foliage group's SoA spheres into <paramref name="hits"/> and <paramref name="orders"/> using 8-wide SIMD culling.
    /// </summary>
    static void ScanGroupBig(FoliageGroup.SphereSoA spheres, int groupIndex, Vector3 eye, float range, float bigMin,
        List<(int Group, int Instance, float Distance)> hits, List<RayOrder> orders)
    {
        float[] xs = spheres.X, ys = spheres.Y, zs = spheres.Z, rs = spheres.R;
        int n = xs.Length, i = 0;
        if (Vector256.IsHardwareAccelerated && n >= 8)
        {
            var ex = Vector256.Create(eye.X);
            var ey = Vector256.Create(eye.Y);
            var ez = Vector256.Create(eye.Z);
            var vRange = Vector256.Create(range);
            var vBigMin = Vector256.Create(bigMin);
            int limit = n - 8;
            for (; i <= limit; i += 8)
            {
                var r = Vector256.Create(rs, i);
                var dx = Vector256.Create(xs, i) - ex;
                var dy = Vector256.Create(ys, i) - ey;
                var dz = Vector256.Create(zs, i) - ez;
                var distSq = dx * dx + dy * dy + dz * dz;
                var maxC = vRange + r;
                uint mask = Vector256.ExtractMostSignificantBits(
                    Vector256.BitwiseAnd(Vector256.GreaterThanOrEqual(r, vBigMin), Vector256.LessThanOrEqual(distSq, maxC * maxC)));
                while (mask != 0u)
                {
                    int lane = BitOperations.TrailingZeroCount(mask);
                    mask &= mask - 1u;
                    int idx = i + lane;
                    float d = MathF.Sqrt(distSq.GetElement(lane)) - rs[idx];
                    orders.Add(new RayOrder(d, hits.Count));
                    hits.Add((groupIndex, idx, d));
                }
            }
        }
        for (; i < n; i++)
        {
            float w = rs[i];
            if (w < bigMin) continue;

            float maxCenter = range + w;
            float dx = xs[i] - eye.X, dy = ys[i] - eye.Y, dz = zs[i] - eye.Z;
            float distSq = dx * dx + dy * dy + dz * dz;
            if (distSq > maxCenter * maxCenter) continue;

            float d = MathF.Sqrt(distSq) - w;
            orders.Add(new RayOrder(d, hits.Count));
            hits.Add((groupIndex, i, d));
        }
    }

    /// <summary>
    /// Scans a pure small-foliage group's SoA spheres into <see cref="_smallHits"/> and <see cref="_smallOrders"/> using 8-wide SIMD culling.
    /// </summary>
    void ScanGroupSmall(FoliageGroup.SphereSoA spheres, int groupIndex, Vector3 eye, float range, float smallMin, float bigMin,
        float smallAngle, float smallSlack, float maxAngleDistance) =>
        ScanGroupSmall(spheres, groupIndex, eye, range, smallMin, bigMin, smallAngle, smallSlack, maxAngleDistance, _smallHits, _smallOrders);

    /// <summary>
    /// Scans a pure small-foliage group's SoA spheres into <paramref name="smallHits"/> and <paramref name="smallOrders"/> using 8-wide SIMD culling.
    /// </summary>
    static void ScanGroupSmall(FoliageGroup.SphereSoA spheres, int groupIndex, Vector3 eye, float range, float smallMin, float bigMin,
        float smallAngle, float smallSlack, float maxAngleDistance,
        List<(int Group, int Instance, float Distance)> smallHits, List<RayOrder> smallOrders)
    {
        float[] xs = spheres.X, ys = spheres.Y, zs = spheres.Z, rs = spheres.R;
        int n = xs.Length, i = 0;
        bool angled = smallAngle > 0;
        if (Vector256.IsHardwareAccelerated && n >= 8)
        {
            var ex = Vector256.Create(eye.X);
            var ey = Vector256.Create(eye.Y);
            var ez = Vector256.Create(eye.Z);
            var vRange = Vector256.Create(range);
            var vSmallMin = Vector256.Create(smallMin);
            var vBigMin = Vector256.Create(bigMin);
            var vMaxAng = Vector256.Create(maxAngleDistance);
            var vSlack = Vector256.Create(smallSlack);
            int limit = n - 8;
            for (; i <= limit; i += 8)
            {
                var r = Vector256.Create(rs, i);
                var radOk = Vector256.BitwiseAnd(Vector256.GreaterThanOrEqual(r, vSmallMin), Vector256.LessThan(r, vBigMin));
                var maxC = vRange + r;
                if (angled) maxC = Vector256.Min(maxC, r * vMaxAng + vSlack);
                var dx = Vector256.Create(xs, i) - ex;
                var dy = Vector256.Create(ys, i) - ey;
                var dz = Vector256.Create(zs, i) - ez;
                var distSq = dx * dx + dy * dy + dz * dz;
                uint mask = Vector256.ExtractMostSignificantBits(Vector256.BitwiseAnd(radOk, Vector256.LessThanOrEqual(distSq, maxC * maxC)));
                while (mask != 0u)
                {
                    int lane = BitOperations.TrailingZeroCount(mask);
                    mask &= mask - 1u;
                    int idx = i + lane;
                    float w = rs[idx];
                    float d = MathF.Sqrt(distSq.GetElement(lane)) - w;
                    float key = angled ? MathF.Max(d, 0f) / w : d;
                    smallOrders.Add(new RayOrder(key, smallHits.Count));
                    smallHits.Add((groupIndex, idx, d));
                }
            }
        }
        for (; i < n; i++)
        {
            float w = rs[i];
            if (w < smallMin || w >= bigMin) continue;

            float maxCenter = range + w;
            if (angled) maxCenter = MathF.Min(maxCenter, w * maxAngleDistance + smallSlack);

            float dx = xs[i] - eye.X, dy = ys[i] - eye.Y, dz = zs[i] - eye.Z;
            float distSq = dx * dx + dy * dy + dz * dz;
            if (distSq > maxCenter * maxCenter) continue;

            float d = MathF.Sqrt(distSq) - w;
            float key = angled ? MathF.Max(d, 0f) / w : d;
            smallOrders.Add(new RayOrder(key, smallHits.Count));
            smallHits.Add((groupIndex, i, d));
        }
    }

    /// <summary>
    /// Scans a mixed group whose instances span both big and small foliage radii using 8-wide SIMD culling.
    /// </summary>
    void ScanGroupBoth(FoliageGroup.SphereSoA spheres, int groupIndex, Vector3 eye, float range, float bigMin, float smallMin,
        float smallAngle, float smallSlack, float maxAngleDistance) =>
        ScanGroupBoth(spheres, groupIndex, eye, range, bigMin, smallMin, smallAngle, smallSlack, maxAngleDistance,
            _hits, _orders, _smallHits, _smallOrders);

    /// <summary>
    /// Scans a mixed group whose instances span both big and small foliage radii using 8-wide SIMD culling.
    /// </summary>
    static void ScanGroupBoth(FoliageGroup.SphereSoA spheres, int groupIndex, Vector3 eye, float range, float bigMin, float smallMin,
        float smallAngle, float smallSlack, float maxAngleDistance,
        List<(int Group, int Instance, float Distance)> hits, List<RayOrder> orders,
        List<(int Group, int Instance, float Distance)> smallHits, List<RayOrder> smallOrders)
    {
        float[] xs = spheres.X, ys = spheres.Y, zs = spheres.Z, rs = spheres.R;
        int n = xs.Length, i = 0;
        bool angled = smallAngle > 0;
        if (Vector256.IsHardwareAccelerated && n >= 8)
        {
            var ex = Vector256.Create(eye.X);
            var ey = Vector256.Create(eye.Y);
            var ez = Vector256.Create(eye.Z);
            var vRange = Vector256.Create(range);
            var vSmallMin = Vector256.Create(smallMin);
            var vBigMin = Vector256.Create(bigMin);
            var vMaxAng = Vector256.Create(maxAngleDistance);
            var vSlack = Vector256.Create(smallSlack);
            int limit = n - 8;
            for (; i <= limit; i += 8)
            {
                var r = Vector256.Create(rs, i);
                var isBig = Vector256.GreaterThanOrEqual(r, vBigMin);
                var maxC = vRange + r;
                if (angled)
                    maxC = Vector256.ConditionalSelect(isBig, maxC, Vector256.Min(maxC, r * vMaxAng + vSlack));
                var dx = Vector256.Create(xs, i) - ex;
                var dy = Vector256.Create(ys, i) - ey;
                var dz = Vector256.Create(zs, i) - ez;
                var distSq = dx * dx + dy * dy + dz * dz;
                uint mask = Vector256.ExtractMostSignificantBits(
                    Vector256.BitwiseAnd(Vector256.GreaterThanOrEqual(r, vSmallMin), Vector256.LessThanOrEqual(distSq, maxC * maxC)));
                while (mask != 0u)
                {
                    int lane = BitOperations.TrailingZeroCount(mask);
                    mask &= mask - 1u;
                    int idx = i + lane;
                    float w = rs[idx];
                    float d = MathF.Sqrt(distSq.GetElement(lane)) - w;
                    if (w >= bigMin)
                    {
                        orders.Add(new RayOrder(d, hits.Count));
                        hits.Add((groupIndex, idx, d));
                    }
                    else
                    {
                        float key = angled ? MathF.Max(d, 0f) / w : d;
                        smallOrders.Add(new RayOrder(key, smallHits.Count));
                        smallHits.Add((groupIndex, idx, d));
                    }
                }
            }
        }
        for (; i < n; i++)
        {
            float w = rs[i];
            if (w < smallMin) continue;

            bool big = w >= bigMin;
            float maxCenter = range + w;
            if (!big && angled) maxCenter = MathF.Min(maxCenter, w * maxAngleDistance + smallSlack);

            float dx = xs[i] - eye.X, dy = ys[i] - eye.Y, dz = zs[i] - eye.Z;
            float distSq = dx * dx + dy * dy + dz * dz;
            if (distSq > maxCenter * maxCenter) continue;

            float d = MathF.Sqrt(distSq) - w;
            if (big)
            {
                orders.Add(new RayOrder(d, hits.Count));
                hits.Add((groupIndex, i, d));
            }
            else
            {
                float key = angled ? MathF.Max(d, 0f) / w : d;
                smallOrders.Add(new RayOrder(key, smallHits.Count));
                smallHits.Add((groupIndex, i, d));
            }
        }
    }

    /// <summary>
    /// Collects candidate instances across ready zones whose expanded bounds come within <paramref name="range"/> of <paramref name="eye"/>.
    /// </summary>
    void ScanZones(Vector3 eye, float range, (float MinRadius, float BelowRadius, float MinAngle, float Slack) limits,
        Func<FoliageGroup, float>? drawn, Func<FoliageZoneState, float>? zoneMargin)
    {
        var (minRadius, belowRadius, minAngle, slack) = limits;
        float maxAngleDistance = minAngle > 0 ? 1f + 1f / minAngle : 0f;

        foreach (var zone in zones.Values)
        {
            if (!zone.Ready) continue;

            float margin = zoneMargin is null ? Math.Max(zone.Margin, 2048f) : zoneMargin(zone);
            float zoneDist = FoliageRenderer.BoxDistance(zone.X0, zone.Z0, WorldLayout.ZoneSize, eye);
            if (zoneDist > range + margin) continue;

            float minZoneDist = MathF.Max(zoneDist - margin, 0f);
            foreach (var g in zone.Groups)
            {
                var a = g.Asset;
                if (!a.Drawable || a.Main is null) continue;

                float maxPossibleRadius = a.Radius * g.MaxScale;
                if (maxPossibleRadius < minRadius) continue;

                float groupRange = drawn is null ? range : MathF.Min(range, drawn(g));
                if (minZoneDist > groupRange || (minAngle > 0 && maxPossibleRadius < minAngle * (minZoneDist - slack))) continue;
                if (!Bounded(g) || g.MaxRadius < minRadius || g.MinRadius >= belowRadius) continue;

                var nearest = Vector3.Clamp(eye, g.BoundMin, g.BoundMax);
                float groupDistance = Vector3.Distance(nearest, eye);
                if (groupDistance > groupRange || (minAngle > 0 && g.MaxRadius < minAngle * (groupDistance - slack))) continue;
                if (MeshFor(a) is not { } mesh) continue;

                int groupIndex = _groups.Count;
                _groups.Add((g, mesh, FoliageRenderer.AppearedAt(g)));
                ScanGroup(g.EnsureSpheres(), groupIndex, eye, (groupRange, minRadius, belowRadius, minAngle, slack, maxAngleDistance));
            }
        }
    }

    /// <summary>
    /// Scans one group's SoA spheres into <see cref="_hits"/> and <see cref="_orders"/> using 8-wide SIMD culling.
    /// </summary>
    void ScanGroup(FoliageGroup.SphereSoA spheres, int groupIndex, Vector3 eye,
        (float Range, float MinRadius, float BelowRadius, float MinAngle, float Slack, float MaxAngleDistance) limits)
    {
        var (range, minRadius, belowRadius, minAngle, slack, maxAngleDistance) = limits;
        float[] xs = spheres.X, ys = spheres.Y, zs = spheres.Z, rs = spheres.R;
        int n = xs.Length, i = 0;
        bool angled = minAngle > 0;
        if (Vector256.IsHardwareAccelerated && n >= 8)
        {
            var ex = Vector256.Create(eye.X);
            var ey = Vector256.Create(eye.Y);
            var ez = Vector256.Create(eye.Z);
            var vRange = Vector256.Create(range);
            var vMinR = Vector256.Create(minRadius);
            var vBelowR = Vector256.Create(belowRadius);
            var vMaxAng = Vector256.Create(maxAngleDistance);
            var vSlack = Vector256.Create(slack);
            int limit = n - 8;
            for (; i <= limit; i += 8)
            {
                var r = Vector256.Create(rs, i);
                var radOk = Vector256.BitwiseAnd(Vector256.GreaterThanOrEqual(r, vMinR), Vector256.LessThan(r, vBelowR));
                var maxC = vRange + r;
                if (angled) maxC = Vector256.Min(maxC, r * vMaxAng + vSlack);
                var dx = Vector256.Create(xs, i) - ex;
                var dy = Vector256.Create(ys, i) - ey;
                var dz = Vector256.Create(zs, i) - ez;
                var distSq = dx * dx + dy * dy + dz * dz;
                uint mask = Vector256.ExtractMostSignificantBits(Vector256.BitwiseAnd(radOk, Vector256.LessThanOrEqual(distSq, maxC * maxC)));
                while (mask != 0u)
                {
                    int lane = BitOperations.TrailingZeroCount(mask);
                    mask &= mask - 1u;
                    int idx = i + lane;
                    float w = rs[idx];
                    float d = MathF.Sqrt(distSq.GetElement(lane)) - w;
                    _orders.Add(new RayOrder(angled ? MathF.Max(d, 0f) / w : d, _hits.Count));
                    _hits.Add((groupIndex, idx, d));
                }
            }
        }
        for (; i < n; i++)
        {
            float w = rs[i];
            if (w < minRadius || w >= belowRadius) continue;

            float maxCenter = range + w;
            if (angled) maxCenter = MathF.Min(maxCenter, w * maxAngleDistance + slack);

            float dx = xs[i] - eye.X, dy = ys[i] - eye.Y, dz = zs[i] - eye.Z;
            float distSq = dx * dx + dy * dy + dz * dz;
            if (distSq > maxCenter * maxCenter) continue;

            float d = MathF.Sqrt(distSq) - w;
            _orders.Add(new RayOrder(angled ? MathF.Max(d, 0f) / w : d, _hits.Count));
            _hits.Add((groupIndex, i, d));
        }
    }

    /// <summary>
    /// Partitions (and when <paramref name="sortTop"/> is set, sorts) the top <paramref name="limit"/> candidates from
    /// <paramref name="hitList"/> / <paramref name="orderList"/>, resolves their generated rock levels, and appends them to <paramref name="into"/>.
    /// </summary>
    void EmitTop(List<(int Group, int Instance, float Distance)> hitList, List<RayOrder> orderList,
        List<(FoliageRayMesh Mesh, Matrix4x4 Transform, float Distance, Vector4 Sphere, long Appeared)> into, RayLodView lod, int limit,
        bool sortTop = true)
    {
        if (orderList.Count == 0) return;

        int take = Math.Min(orderList.Count, limit);
        var orders = CollectionsMarshal.AsSpan(orderList);
        if (orders.Length > take) SelectTop(orders, take);

        var top = orders[..take];
        if (sortTop) top.Sort();

        var groups = CollectionsMarshal.AsSpan(_groups);
        var hits = CollectionsMarshal.AsSpan(hitList);
        for (int i = 0; i < top.Length; i++)
        {
            var order = top[i];
            var hit = hits[order.Index];
            ref readonly var group = ref groups[hit.Group];
            ref readonly var rec = ref group.Group.Instances[hit.Instance];
            var drawn = SelectMesh(group.Group.Asset, group.Mesh, rec.Sphere.W, hit.Distance, in lod);
            into.Add((drawn, rec.Transform, order.Key, rec.Sphere, group.Appeared));
        }
    }

    /// <summary>
    /// Partitions <paramref name="span"/> in linear time so its first <paramref name="count"/> elements hold the smallest keys (3-way median-of-three
    /// quickselect, immune to duplicate-key degradation).
    /// </summary>
    static void SelectTop(Span<RayOrder> span, int count)
    {
        int lo = 0, hi = span.Length - 1;
        while (hi > lo)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (span[mid].Key < span[lo].Key) (span[lo], span[mid]) = (span[mid], span[lo]);
            if (span[hi].Key < span[lo].Key) (span[lo], span[hi]) = (span[hi], span[lo]);
            if (span[hi].Key < span[mid].Key) (span[mid], span[hi]) = (span[hi], span[mid]);
            float pivot = span[mid].Key;

            int lt = lo, i = lo, gt = hi;
            while (i <= gt)
            {
                float k = span[i].Key;
                if (k < pivot)
                {
                    (span[lt], span[i]) = (span[i], span[lt]);
                    lt++;
                    i++;
                }
                else if (k > pivot)
                {
                    (span[i], span[gt]) = (span[gt], span[i]);
                    gt--;
                }
                else i++;
            }

            if (count <= lt) hi = lt - 1;
            else if (count > gt + 1) lo = gt + 1;
            else break;
        }
    }

    /// <summary>
    /// Resolves the traced mesh for one winning instance: its generated rock level when <paramref name="lodView"/> picks one above 0, else
    /// <paramref name="baseMesh"/>.
    /// </summary>
    static FoliageRayMesh SelectMesh(FoliageMeshAsset asset, FoliageRayMesh baseMesh, float radius, float surfaceDistance, in RayLodView lodView)
    {
        if (!lodView.Active || !asset.Terrain || asset.Lod is not { Levels: > 1 } lod) return baseMesh;

        var errors = lodView.ScreenLod ? lod.Effective(lodView.Tolerance, lodView.TriPixels, lodView.Multiple) : lod.Relative;
        float distance = MathF.Max(surfaceDistance, 1f);
        float pixels = radius * lodView.PixelsPerRadian / distance;
        float tolerance = lodView.Tolerance * (lodView.FarDistance > 0f ? MathF.Max(1f, distance / lodView.FarDistance) : 1f);
        int level = 0;
        while (level + 1 < lod.Levels && errors[level + 1] * pixels <= tolerance) level++;

        return level > 0 ? LevelMesh(asset, baseMesh, lod, level) : baseMesh;
    }

    /// <summary>
    /// The traced mesh of <paramref name="asset"/>'s generated <paramref name="level"/>, cached directly on <paramref name="lod"/> without tuple
    /// boxing or dictionary lookups.
    /// </summary>
    static FoliageRayMesh LevelMesh(FoliageMeshAsset asset, FoliageRayMesh full, FoliageRockLod lod, int level)
    {
        if (!asset.Resident || asset.Main is not { } main || level <= 0 || level >= lod.Levels) return full;

        var cache = lod.RayMeshes;
        if (cache is null || cache.Length < lod.AllLevels) cache = lod.RayMeshes = new FoliageRayMesh?[lod.AllLevels];
        if (cache[level] is { } existing && ReferenceEquals(existing.Main, main) && ReferenceEquals(existing.Leaves, asset.Leaves))
            return existing;

        var parts = (FoliageRayPart[])full.Parts.Clone();
        for (int p = 0; p < main.Parts.Count && p < lod.Parts.Length; p++)
        {
            var levels = lod.Parts[p];
            parts[p] = parts[p] with { Indices = levels.Indices, IndexCount = levels.Count[level], FirstIndex = levels.First[level] };
        }

        var created = new FoliageRayMesh
        {
            Key = new object(),
            Main = main,
            Leaves = asset.Leaves,
            Lod = lod,
            Parts = parts,
            Rock = full.Rock,
            Textures = new (uint, uint)[parts.Length],
            Maps = full.Maps,
        };
        created.Key = created;
        cache[level] = created;
        return created;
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
    /// The traced mesh of a resident asset (cached on <paramref name="a"/> and remade when its main or leaves mesh changes), null when not resident.
    /// </summary>
    static FoliageRayMesh? MeshFor(FoliageMeshAsset a)
    {
        if (!a.Resident || a.Main is not { } main) return null;
        if (a.RayMesh is { } m && ReferenceEquals(m.Main, main) && ReferenceEquals(m.Leaves, a.Leaves)) return m;

        var parts = new List<FoliageRayPart>();
        var maps = new List<(WorldTexture?, WorldTexture?)>();
        float mainCut = a.MainMaterial?.AlphaThreshold ?? 0;
        foreach (var p in main.Parts)
        {
            parts.Add(new FoliageRayPart(p.Vertices, p.Indices, p.Count, mainCut));
            maps.Add((a.MainMaterial?.Diffuse, mainCut > 0 ? a.MainMaterial?.Normal : null));
        }

        if (a.Leaves is { } leaves)
        {
            foreach (var p in leaves.Parts)
            {
                // Leaves without a threshold still cut out at a half: an opaque card would shade like a wall.
                parts.Add(new FoliageRayPart(p.Vertices, p.Indices, p.Count,
                    a.LeavesMaterial is { AlphaThreshold: > 0 } lm ? lm.AlphaThreshold : 0.5f));
                maps.Add((a.LeavesMaterial?.Diffuse, a.LeavesMaterial?.Normal));
            }
        }

        m = new FoliageRayMesh
        {
            Key = main,
            Main = main,
            Leaves = a.Leaves,
            Parts = [.. parts],
            Rock = a.Terrain,
            Textures = new (uint, uint)[parts.Count],
            Maps = [.. maps],
        };
        a.RayMesh = m;
        return m;
    }

    /// <summary>
    /// A texture's bindless index at the context's LOD bias (0: none, or not resident).
    /// </summary>
    public uint Texture(WorldTexture? t) => t is { Key: > 0 } ? textures.Index(t.Key, gpu.LodBias, 0) : 0;

    #endregion
}
