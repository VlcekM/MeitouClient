using System.Numerics;

namespace Meitou.Data.Ogre;

/// <summary>
/// Heuristic classification of a headgear mesh relative to the wearer's head in bind pose: decides whether hair is hidden as in vanilla or fitted
/// procedurally inside the headgear's signed distance field.
/// </summary>
public enum HeadgearKind
{
    /// <summary>
    /// Covers both the upper cranium and the lower face/jaw (full helmets, masks, tagelmusts): hides hair completely (vanilla behaviour).
    /// </summary>
    FullEnclosure,

    /// <summary>
    /// Overlaps the upper cranium while leaving the face or neck open (hats, crowns, hoods, bandanas): compresses intersecting hair inside the SDF.
    /// </summary>
    CrownOrHood,

    /// <summary>
    /// Sits around the eyes, nose or mouth without enclosing the upper cranium (goggles, eyepatches, dust masks): keeps full hair visible with
    /// gentle localized clearance.
    /// </summary>
    FaceAccessory,
}

/// <summary>
/// Cached <see cref="Resolution"/>³ 3D signed distance field of a headgear mesh in <c>Head</c>-bone local space. Positive values denote safe
/// unobstructed space (inside the cavity beneath the hat or in open air outside openings); negative values denote the headgear shell, its safety
/// inset margin, and space poking out beyond the shell.
/// </summary>
public sealed class HeadgearSdf
{
    #region Data

    /// <summary>
    /// Number of voxel samples along each axis (40³ = 64,000 floats, 256 KB).
    /// </summary>
    public const int Resolution = 40;

    /// <summary>
    /// Flat voxel grid indexed as <c>(z * Resolution + y) * Resolution + x</c>; empty for <see cref="HeadgearKind.FullEnclosure"/>.
    /// </summary>
    readonly float[] _grid;

    /// <summary>
    /// Optional triangle acceleration grid of the headgear mesh in head-local space for exact shell-hit verification without voxel rim blur.
    /// </summary>
    readonly TriangleGrid? _shell;

    /// <summary>
    /// Per-triangle-corner bone skinning weights parallel to <see cref="_shell"/> (3 entries per triangle); null when unskinned or when
    /// <see cref="_singleShellBone"/> carries a single uniform bone.
    /// </summary>
    readonly VertexSkin[]? _shellSkin;

    /// <summary>
    /// Single uniform bone handle when every skinned headgear triangle corner is 100% weighted to one bone (e.g. rigid <c>Bip01 Head</c> helmets).
    /// </summary>
    readonly ushort? _singleShellBone;

    /// <summary>
    /// Heuristic category of the headgear mesh.
    /// </summary>
    public HeadgearKind Kind { get; }

    /// <summary>
    /// Minimum corner of the voxel grid in <c>Head</c>-bone local space.
    /// </summary>
    public Vector3 BoundsMin { get; }

    /// <summary>
    /// Maximum corner of the voxel grid in <c>Head</c>-bone local space.
    /// </summary>
    public Vector3 BoundsMax { get; }

    /// <summary>
    /// Reciprocal of <c>BoundsMax - BoundsMin</c>, for fast grid coordinate mapping.
    /// </summary>
    public Vector3 InvExtent { get; }

    /// <summary>
    /// Spacing between adjacent voxel centres along each axis.
    /// </summary>
    public Vector3 VoxelSize { get; }

    /// <summary>
    /// Head skull centre used when signing the field.
    /// </summary>
    public Vector3 SkullCenter { get; }

    /// <summary>
    /// Inner surface safety margin baked into the SDF, in model units (1 unit = 10 cm).
    /// </summary>
    public float Margin { get; }

    /// <summary>
    /// Whether this SDF holds a populated voxel grid (false for <see cref="HeadgearKind.FullEnclosure"/>).
    /// </summary>
    public bool HasGrid => _grid.Length == Resolution * Resolution * Resolution;

    /// <summary>
    /// Whether this SDF retains the headgear's exact triangle acceleration grid for shell-ray checks.
    /// </summary>
    internal bool HasShell => _shell is not null;

    /// <summary>
    /// Whether this SDF retains headgear skinning weights for bone-weight conformity on covered hair vertices.
    /// </summary>
    internal bool HasShellSkin => _shell is not null && (_singleShellBone.HasValue || _shellSkin is not null);

    /// <summary>
    /// Uniform single bone handle of the headgear shell when all skinned vertices share one bone, else null.
    /// </summary>
    internal ushort? SingleShellBone => _singleShellBone;

    /// <summary>
    /// Creates an enclosure-only entry with no voxel grid (hair is hidden as in vanilla).
    /// </summary>
    internal HeadgearSdf(HeadgearKind kind, Vector3 skullCenter)
    {
        Kind = kind;
        SkullCenter = skullCenter;
        _grid = [];
    }

    /// <summary>
    /// Creates a populated 3D SDF grid over [<paramref name="boundsMin"/>, <paramref name="boundsMax"/>] paired with <paramref name="shell"/> and
    /// optional shell bone skinning (<paramref name="shellSkin"/> or <paramref name="singleShellBone"/>).
    /// </summary>
    internal HeadgearSdf(HeadgearKind kind, Vector3 boundsMin, Vector3 boundsMax, Vector3 skullCenter, float margin, float[] grid,
        TriangleGrid? shell = null, VertexSkin[]? shellSkin = null, ushort? singleShellBone = null)
    {
        Kind = kind;
        BoundsMin = boundsMin;
        BoundsMax = boundsMax;
        var extent = Vector3.Max(boundsMax - boundsMin, new Vector3(1e-4f));
        InvExtent = Vector3.One / extent;
        VoxelSize = extent / (Resolution - 1);
        SkullCenter = skullCenter;
        Margin = margin;
        _grid = grid;
        _shell = shell;
        _shellSkin = shellSkin;
        _singleShellBone = singleShellBone;
    }

    #endregion

    #region Queries

    /// <summary>
    /// Trilinearly interpolated signed distance at head-local point <paramref name="p"/>; outside the voxel box, extends radially from
    /// <see cref="SkullCenter"/> so tall spikes/mohawks stay negative while open exterior regions (hanging ponytails) stay positive.
    /// </summary>
    public float Sample(Vector3 p)
    {
        if (!HasGrid) return 1f;
        if (p.X < BoundsMin.X || p.Y < BoundsMin.Y || p.Z < BoundsMin.Z
            || p.X > BoundsMax.X || p.Y > BoundsMax.Y || p.Z > BoundsMax.Z)
        {
            return SampleExterior(p);
        }

        return SampleInsideBox(p);
    }

    /// <summary>
    /// Central finite-difference gradient of the SDF at <paramref name="p"/>, pointing toward increasing SDF (from penetrating space back into the
    /// safe interior cavity).
    /// </summary>
    public Vector3 Gradient(Vector3 p)
    {
        if (!HasGrid) return Vector3.Zero;

        float dx = VoxelSize.X;
        float dy = VoxelSize.Y;
        float dz = VoxelSize.Z;
        float gx = (Sample(p + new Vector3(dx, 0f, 0f)) - Sample(p - new Vector3(dx, 0f, 0f))) / (2f * dx);
        float gy = (Sample(p + new Vector3(0f, dy, 0f)) - Sample(p - new Vector3(0f, dy, 0f))) / (2f * dy);
        float gz = (Sample(p + new Vector3(0f, 0f, dz)) - Sample(p - new Vector3(0f, 0f, dz))) / (2f * dz);
        return new Vector3(gx, gy, gz);
    }

    /// <summary>
    /// Allocates a per-call scratch stamp array for exact shell queries.
    /// </summary>
    internal int[]? CreateShellScratch() => _shell is not null ? new int[_shell.TriangleCount] : null;

    /// <summary>
    /// Casts an exact ray from <see cref="SkullCenter"/> toward <paramref name="p"/> against the headgear mesh up to
    /// <c>distFromSkull + extraReach</c>.
    /// </summary>
    internal bool TryRayShellHit(Vector3 p, float extraReach, int[]? stamps, ref int stamp, out float hitDist, out float distFromSkull)
    {
        var fromSkull = p - SkullCenter;
        distFromSkull = fromSkull.Length();
        if (_shell is null || stamps is null || distFromSkull < 1e-4f)
        {
            hitDist = float.MaxValue;
            return false;
        }

        var dir = fromSkull / distFromSkull;
        float maxDist = distFromSkull + MathF.Max(extraReach, 0.05f);
        hitDist = _shell.NearestRayHit(SkullCenter, dir, maxDist, stamps, ref stamp);
        return hitDist < maxDist;
    }

    /// <summary>
    /// Whether <paramref name="p"/> sits outside or within <paramref name="clearance"/> of the exact headgear shell along the ray from
    /// <see cref="SkullCenter"/>.
    /// </summary>
    internal bool ExceedsShell(Vector3 p, float clearance, int[]? stamps, ref int stamp, out float hitDist, out float distFromSkull) =>
        TryRayShellHit(p, clearance + 0.05f, stamps, ref stamp, out hitDist, out distFromSkull) && distFromSkull > hitDist - clearance;

    /// <summary>
    /// Whether the headgear shell forms a broad flush opaque surface around <paramref name="p"/> (at least 3 of 4 tangent-offset rays at
    /// <paramref name="probeRadius"/> hit within <paramref name="maxShellGap"/> beyond <paramref name="p"/>), distinguishing solid flush helmet
    /// plates/bands from thin goggle straps, narrow lens rims, or overhanging cap visors.
    /// </summary>
    internal bool IsLocallyOccluded(Vector3 p, float probeRadius, int[]? stamps, ref int stamp, float maxShellGap = 0.08f)
    {
        var fromSkull = p - SkullCenter;
        float dist = fromSkull.Length();
        if (_shell is null || stamps is null || dist < 1e-4f) return false;

        var dir = fromSkull / dist;
        var refAxis = MathF.Abs(dir.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX;
        var t1 = Vector3.Normalize(Vector3.Cross(refAxis, dir)) * probeRadius;
        var t2 = Vector3.Cross(dir, t1);
        float reach = dist + maxShellGap;

        int hits = 0;
        if (ProbeShell(p + t1, reach, stamps, ref stamp)) hits++;
        if (ProbeShell(p - t1, reach, stamps, ref stamp)) hits++;
        if (ProbeShell(p + t2, reach, stamps, ref stamp)) hits++;
        if (ProbeShell(p - t2, reach, stamps, ref stamp)) hits++;
        return hits >= 3;
    }

    /// <summary>
    /// Whether <paramref name="p"/> lies beneath the headgear shell along the ray from <see cref="SkullCenter"/>: checks the farthest shell hit
    /// so double-walled helmets with an inner liner inside the skull still count as covering the scalp while far-hanging tips in open air do not.
    /// </summary>
    internal bool IsCoveredByShell(Vector3 p, int[]? stamps, ref int stamp, float tolerance = 0.15f)
    {
        var fromSkull = p - SkullCenter;
        float dist = fromSkull.Length();
        if (_shell is null || stamps is null || dist < 1e-4f) return false;

        var dir = fromSkull / dist;
        float farthest = _shell.FarthestRayHit(SkullCenter, dir, HeadgearSdfBuilder.RayReach, stamps, ref stamp);
        return farthest > 0f && farthest >= dist - tolerance;
    }

    /// <summary>
    /// Samples the headgear shell's interpolated bone skinning at the triangle closest to <paramref name="p"/> within <paramref name="maxDist"/>,
    /// returning false when no shell skinning exists or the closest triangle is farther than <paramref name="maxDist"/>.
    /// </summary>
    internal bool TrySampleClosestShellSkin(Vector3 p, float maxDist, int[]? stamps, ref int stamp, out float dist, out VertexSkin skin)
    {
        dist = float.MaxValue;
        skin = default;
        if (!HasShellSkin || _shell is null || stamps is null) return false;

        if (maxDist < float.MaxValue)
        {
            var clamped = Vector3.Clamp(p, _shell.BoundsMin, _shell.BoundsMax);
            if (Vector3.DistanceSquared(p, clamped) > maxDist * maxDist) return false;
        }

        int tri = _shell.ClosestPoint(p, stamps, ref stamp, out var closest, out var bary);
        if (tri < 0) return false;

        dist = Vector3.Distance(p, closest);
        if (dist > maxDist) return false;

        if (_singleShellBone is { } single)
        {
            skin = VertexSkin.Single(single);
            return true;
        }

        skin = VertexSkin.Interpolate(_shellSkin![tri * 3], _shellSkin[tri * 3 + 1], _shellSkin[tri * 3 + 2], bary);
        return !skin.IsEmpty;
    }

    /// <summary>
    /// Whether the ray from <see cref="SkullCenter"/> through <paramref name="q"/> hits <see cref="_shell"/> within <paramref name="reach"/>.
    /// </summary>
    bool ProbeShell(Vector3 q, float reach, int[] stamps, ref int stamp)
    {
        var delta = q - SkullCenter;
        float lenSq = delta.LengthSquared();
        if (lenSq < 1e-8f) return false;

        var dir = delta / MathF.Sqrt(lenSq);
        return _shell!.NearestRayHit(SkullCenter, dir, reach, stamps, ref stamp) < reach;
    }

    /// <summary>
    /// Trilinearly interpolates <see cref="_grid"/> at a point known to lie inside [<see cref="BoundsMin"/>, <see cref="BoundsMax"/>].
    /// </summary>
    float SampleInsideBox(Vector3 p)
    {
        var u = (p - BoundsMin) * InvExtent * (Resolution - 1);
        int x0 = Math.Clamp((int)u.X, 0, Resolution - 2);
        int y0 = Math.Clamp((int)u.Y, 0, Resolution - 2);
        int z0 = Math.Clamp((int)u.Z, 0, Resolution - 2);
        float fx = Math.Clamp(u.X - x0, 0f, 1f);
        float fy = Math.Clamp(u.Y - y0, 0f, 1f);
        float fz = Math.Clamp(u.Z - z0, 0f, 1f);

        const int n = Resolution;
        const int n2 = n * n;
        int i000 = z0 * n2 + y0 * n + x0;
        float c00 = _grid[i000] + (_grid[i000 + 1] - _grid[i000]) * fx;
        float c10 = _grid[i000 + n] + (_grid[i000 + n + 1] - _grid[i000 + n]) * fx;
        float c01 = _grid[i000 + n2] + (_grid[i000 + n2 + 1] - _grid[i000 + n2]) * fx;
        float c11 = _grid[i000 + n2 + n] + (_grid[i000 + n2 + n + 1] - _grid[i000 + n2 + n]) * fx;

        float c0 = c00 + (c10 - c00) * fy;
        float c1 = c01 + (c11 - c01) * fy;
        return c0 + (c1 - c0) * fz;
    }

    /// <summary>
    /// Analytic radial extension of the SDF outside [<see cref="BoundsMin"/>, <see cref="BoundsMax"/>] along the ray from
    /// <see cref="SkullCenter"/> to <paramref name="p"/>.
    /// </summary>
    float SampleExterior(Vector3 p)
    {
        var delta = p - SkullCenter;
        float tExit = RayBoxExit(SkullCenter, delta, BoundsMin, BoundsMax);
        if (tExit <= 0f || tExit >= 1f) return 1f;

        var pBound = Vector3.Clamp(SkullCenter + delta * (tExit * 0.999f), BoundsMin, BoundsMax);
        float dBound = SampleInsideBox(pBound);
        float extra = Vector3.Distance(p, pBound);
        return dBound < 0f ? dBound - extra : dBound + extra;
    }

    /// <summary>
    /// Returns the exit parameter in (0, 1) where the segment <paramref name="origin"/> to <paramref name="origin"/> + <paramref name="delta"/>
    /// leaves [<paramref name="boxMin"/>, <paramref name="boxMax"/>], or -1 when the segment does not intersect the box.
    /// </summary>
    static float RayBoxExit(Vector3 origin, Vector3 delta, Vector3 boxMin, Vector3 boxMax)
    {
        float tMin = 0f, tMax = 1f;
        if (!TriangleGrid.ClipAxis(origin.X, delta.X, boxMin.X, boxMax.X, ref tMin, ref tMax)) return -1f;
        if (!TriangleGrid.ClipAxis(origin.Y, delta.Y, boxMin.Y, boxMax.Y, ref tMin, ref tMax)) return -1f;
        if (!TriangleGrid.ClipAxis(origin.Z, delta.Z, boxMin.Z, boxMax.Z, ref tMin, ref tMax)) return -1f;
        return tMax;
    }

    #endregion
}
