using System.Diagnostics;
using System.Numerics;
using Meitou.Data.World;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Profiling;
using Meitou.Game.Rendering.Terrain;
using Silk.NET.Vulkan;
using InternalFormat = Meitou.Game.Rendering.Gpu.InternalFormat;

namespace Meitou.Game.Rendering.Shadows;

/// <summary>
/// The Meitou shadows (the <c>shadows</c> enhancement, docs/formats/shadows.md "Meitou shadows"): the same cascade array and caster draws as the
/// game's CSM, but three to six cascades (<see cref="MeitouCascades"/>, five by default) fitted over the visible depths
/// (<see cref="MeitouShadowFit"/>), drawn on a staggered schedule (<see cref="Cadence"/>: 1, 2, 4, 16, 32 frames with five cascades, each kept with
/// the matrices it was drawn with), a soft receiver with cascade blending and a fade at the range's end, contact-hardening penumbrae from a
/// half-resolution blocker map, and the terrain's own shadow over the whole world beyond the range (<see cref="TerrainShadowMap"/>), and the
/// landmarks' beyond it however far they are (the landmark map).
/// </summary>
public sealed unsafe partial class ShadowPass
{
    /// <summary>
    /// The landmark shadow map's side (texels). Over the landmarks of the default reach (150000 around the camera) a texel is about 75 units; a
    /// landmark is 2000 or more in radius.
    /// </summary>
    public const int LandmarkMapSize = 4096;

    /// <summary>
    /// The watched point's distance from the anchor before a turning sun moves it: a first-cascade grid then slides at most about (this + its radius)
    /// × the turn per frame.
    /// </summary>
    public const double AnchorReach = 200;

    /// <summary>
    /// How far the shadow range may drift (share of the drawn one) before every cascade is drawn again.
    /// </summary>
    const float RangeTolerance = 0.1f;

    /// <summary>
    /// Foliage meshes smaller than this many texels of a cascade (radius × largest scale) cast nothing into it (Meitou): their shadow would be a blur
    /// of a few texels under the soft filter, at the price of their triangles and cut-out fragments.
    /// </summary>
    public const float MinFoliageCasterTexels = 2;

    /// <summary>
    /// A character part (hair, a weapon, a hat) narrower than this many texels casts nothing into a coarse cascade
    /// (<c>CharacterRenderer.DrawDepth</c>).
    /// </summary>
    public const float MinCharacterCasterTexels = 1;

    /// <summary>
    /// The <c>shadows</c> switch: Meitou (true, the default) or the game's CSM.
    /// </summary>
    public bool Meitou { get; set; } = true;

    /// <summary>
    /// A temporal anti-aliasing or upscaling pass runs: the filter's noise changes every frame (it is static otherwise).
    /// </summary>
    public bool Temporal { get; set; }

    /// <summary>
    /// Contact-hardening penumbrae (the blocker search); off: a fixed small filter.
    /// </summary>
    public bool ContactHardening { get; set; } = true;

    /// <summary>
    /// The sun's angular diameter the penumbrae are made for (radians): a little more than the real sun's 0.53°.
    /// </summary>
    public float SunAngle { get; set; } = 0.7f * MathF.PI / 180;

    /// <summary>
    /// Filter radius without a blocker search, and the least with one, in texels of the cascade.
    /// </summary>
    public float FilterTexels { get; set; } = 1.5f;

    /// <summary>
    /// The widest penumbra radius in world units (a tall caster far above the ground); never less than <see cref="FilterTexels"/>.
    /// </summary>
    public float MaxPenumbra { get; set; } = 3;

    /// <summary>
    /// A sudden turn of the sun larger than this (radians) redraws every cascade at once.
    /// </summary>
    public float SunJump { get; set; } = 2 * MathF.PI / 180;

    /// <summary>
    /// How often each cascade was drawn (Meitou), for the log.
    /// </summary>
    public readonly int[] CascadeDraws = new int[ShadowSettings.MaxCascades];

    /// <summary>
    /// Per cascade why it was drawn (Meitou): the camera moved so it no longer covers the view, the sun turned, its cadence came, the splits or a sun
    /// jump redrew all.
    /// </summary>
    public readonly int[,] RedrawReasons = new int[ShadowSettings.MaxCascades, 4];

    /// <summary>
    /// How often every cascade was redrawn at once because the splits changed (index 0) or the sun jumped (1).
    /// </summary>
    public readonly int[] AllReasons = new int[2];

    /// <summary>
    /// The frames the Meitou shadows were drawn for (the log).
    /// </summary>
    public int MeitouFrames { get; private set; }

    /// <summary>
    /// The fewest and most cascades the settings offer.
    /// </summary>
    public const int MinCascadeSetting = 3, MaxCascadeSetting = 6;

    /// <summary>
    /// The Meitou shadows' number of cascades (1 to <see cref="ShadowSettings.MaxCascades"/>; <see cref="MeitouShadowFit.DefaultCascades"/>; the
    /// settings offer <see cref="MinCascadeSetting"/> to <see cref="MaxCascadeSetting"/>). The Faithful CSM keeps the game's
    /// <see cref="ShadowSettings.Cascades"/>.
    /// </summary>
    public int MeitouCascades
    {
        get => _meitouCascades;
        set => _meitouCascades = Math.Clamp(value, 1, ShadowSettings.MaxCascades);
    }

    /// <summary>
    /// How many cascades, nearest first, filter in full (blocker search, 16 taps) at the <see cref="FilterQuality"/>.
    /// </summary>
    int FullFilterCascades => _filterQuality switch { 0 => 0, 1 => Math.Max(1, MeitouCascades - 2), _ => ShadowSettings.MaxCascades };

    /// <summary>
    /// The receiver's filter tier (<c>--shadow-filter</c>, Tab): 2 every cascade with the blocker search and 16 taps; 1 the two nearest so, the far
    /// ones 8 taps at the least radius; 0 every cascade 8 taps at the least radius, no blocker map (low-end GPUs).
    /// </summary>
    public int FilterQuality
    {
        get => _filterQuality;
        set => _filterQuality = Math.Clamp(value, 0, 2);
    }

    /// <summary>
    /// The tier behind <see cref="FilterQuality"/> (0 to 2).
    /// </summary>
    int _filterQuality = 2;

    /// <summary>
    /// The count behind <see cref="MeitouCascades"/>.
    /// </summary>
    int _meitouCascades = MeitouShadowFit.DefaultCascades;

    #region Cascade schedule

    /// <summary>
    /// Each cascade as it was last drawn (null: never), kept between its redraws; the receivers read these.
    /// </summary>
    readonly ShadowCascade?[] _stored = new ShadowCascade?[ShadowSettings.MaxCascades];

    /// <summary>
    /// The sun's direction each cascade was last drawn with.
    /// </summary>
    readonly Vector3[] _storedSunDir = new Vector3[ShadowSettings.MaxCascades];

    /// <summary>
    /// The cascades that wanted drawing but waited for the far budget (drawn first next time).
    /// </summary>
    readonly bool[] _owed = new bool[ShadowSettings.MaxCascades];

    /// <summary>
    /// The frames each deferred cascade has waited (<see cref="ShadowSchedule.Pick"/>).
    /// </summary>
    readonly int[] _waited = new int[ShadowSettings.MaxCascades];

    /// <summary>
    /// The cascades drawn before the camera's flight (docs/render-shadows.md "Flights"): stale until drawn again; the published cascades stop before
    /// the first stale one.
    /// </summary>
    readonly bool[] _stale = new bool[ShadowSettings.MaxCascades];

    /// <summary>
    /// The splits all the cascades were last drawn with at once (null: never).
    /// </summary>
    float[]? _storedSplits;

    /// <summary>
    /// The sun's direction at the last redraw of every cascade.
    /// </summary>
    Vector3 _storedSun;

    /// <summary>
    /// The map size at the last redraw of every cascade, and the Meitou frame counter the cadences run on.
    /// </summary>
    int _storedMapSize, _meitouFrame;

    /// <summary>
    /// The Meitou cascades and block hold a frame's shadows (false after a frame of the game's CSM, or shadows off).
    /// </summary>
    bool _meitouValid;

    /// <summary>
    /// Each cascade's redraw phase (<see cref="Phases"/>), made again when the count changes.
    /// </summary>
    int[] _phases = [];

    /// <summary>
    /// Frames between the redraws of cascade <paramref name="i"/> of <paramref name="count"/> when nothing makes it stale (Meitou): the nearest every
    /// frame, the last three every 4th, 16th and 32nd frame (a far cascade's casters hardly move and its texels are big; 1,2,4,4 was the schedule for
    /// four before 2026-10-08), any between every 2nd (with five: 1, 2, 4, 16, 32). The second cascade is never kept longer than 4 frames: with three
    /// cascades it is the middle one and would otherwise wait 16, while the characters it shadows move (1, 4, 32). <see cref="Phase"/> puts the
    /// redraws on different frames.
    /// </summary>
    public static int Cadence(int i, int count)
    {
        if (i == 0) return 1;

        int cadence = (count - 1 - i) switch { 0 => 32, 1 => 16, 2 => 4, _ => 2 };
        return i == 1 ? Math.Min(cadence, 4) : cadence;
    }

    /// <summary>
    /// The frame (modulo its <see cref="Cadence"/>) on which each of <paramref name="count"/> cascades is redrawn: nearest first, each takes the
    /// phase that collides least with the nearer far cascades' over 32 frames (they share <see cref="FarBudget"/>), the old <c>i · 5 mod cadence</c>
    /// where that is as good (so four cascades keep the phases 0, 1, 10, 15 they had; five get 0, 1, 2, 0, 20).
    /// </summary>
    public static int[] Phases(int count)
    {
        var phase = new int[count];
        for (int i = 1; i < count; i++)
        {
            int cadence = Cadence(i, count), preferred = i * 5 % cadence, fewest = int.MaxValue;
            for (int k = 0; k < cadence; k++)
            {
                int p = (preferred + k) % cadence, hits = 0;
                for (int f = p; f < 32; f += cadence)
                {
                    for (int j = 1; j < i; j++)
                    {
                        if (f % Cadence(j, count) == phase[j])
                        {
                            hits++;
                            break;
                        }
                    }
                }

                if (hits < fewest) (phase[i], fewest) = (p, hits);
            }
        }

        return phase;
    }

    /// <summary>
    /// How far (radians) the sun may turn before a cascade is redrawn: a caster 150 units tall shifts its shadow by half a texel; at most 2°, at
    /// least 0.25°.
    /// </summary>
    static float SunTolerance(ShadowCascade c) => SunTolerance((float)c.Texel);

    /// <summary>
    /// How far (radians) the sun may turn before a map of <paramref name="texel"/> world units is drawn again in its new direction (see the overload).
    /// </summary>
    static float SunTolerance(float texel) => (float)Math.Clamp(0.5 * texel / 150, 0.25 * Math.PI / 180, 2 * Math.PI / 180);

    /// <summary>
    /// How many far cascades (1 and up, 1.1 to 1.8 ms each on the swamp) one frame may draw; the other redraws wait, the longest first, and are
    /// forced after
    /// <see cref="MaxWait"/> frames. 0: no limit (the schedule before 2026-10-09, where up to three coincided in one frame); the <c>shadow-spread</c>
    /// A/B switch.
    /// </summary>
    public int FarBudget { get; set; } = ShadowSchedule.DefaultBudget;

    /// <summary>
    /// The most frames a deferred redraw waits.
    /// </summary>
    public int MaxWait { get; set; } = ShadowSchedule.DefaultMaxWait;

    /// <summary>
    /// The host flies the camera this frame (a character flight or squad tour hop, set by the frame before <see cref="Render"/>): the far cascades
    /// are not drawn.
    /// </summary>
    public bool CameraFlying { get; set; }

    /// <summary>
    /// Frames the far cascades were skipped for the camera's flight (the log).
    /// </summary>
    public int FlightFrames { get; private set; }

    /// <summary>
    /// The smallest foliage mesh <paramref name="cascade"/> draws (world units; 0 with the faithful shadows: every mesh).
    /// </summary>
    public float MinFoliageCaster(ShadowCascade cascade) => Meitou ? (float)cascade.Texel * MinFoliageCasterTexels : 0;

    /// <summary>
    /// The <c>char-casters</c> A/B switch: on by default; the cull of <see cref="MinCharacterCasterTexels"/>.
    /// </summary>
    public static bool CharacterCasterCull { get; set; } = true;

    /// <summary>
    /// One line on the schedule: how often each cascade was drawn, and the terrain map's rebuilds.
    /// </summary>
    public string DescribeMeitou()
    {
        string draws = string.Join("/", CascadeDraws.Take(MeitouCascades));
        var reasonText = Enumerable.Range(0, MeitouCascades)
            .Select(i => $"c{i} {RedrawReasons[i, 0]}/{RedrawReasons[i, 1]}/{RedrawReasons[i, 2]}/{RedrawReasons[i, 3]}");
        string reasons = string.Join(" ", reasonText);
        string terrain = $"terrain shadow rebuilt {_terrainMap?.Builds ?? 0} times (cpu {_terrainMap?.LastBuildCpuMs ?? 0:0.00} ms)";
        string landmarks = $"landmark shadow map drawn {_landmarks.Draws} times ({_landmarks.Count} landmarks, {_landmarks.Texel()})";
        string frames = $"drawn {draws} times in {MeitouFrames} frames " +
            $"(because the view left the box / the sun turned / the cadence / all at once: {reasons}); ";
        return frames +
            $"all at once: splits changed {AllReasons[0]}, sun jumped {AllReasons[1]}; " +
            $"far cascades skipped for the camera's flight in {FlightFrames} frames; " +
            $"{terrain}; {landmarks}" + (MoverPatch ? $"; movers drawn again {MoverPatches} times over {MoverTexels} texels ({_moverSpheres.Count} movers)" : "");
    }

    #endregion

    #region Anchor

    /// <summary>
    /// Where the texel grids are anchored (null: not yet).
    /// </summary>
    (double X, double Y, double Z)? _anchor;

    /// <summary>
    /// The sun's direction of the last frame (a different one means it is turning).
    /// </summary>
    Vector3 _lastFrameSun;

    /// <summary>
    /// Where the cascades' texel grids are anchored (<see cref="MeitouShadowFit.Fit"/>): at the point the camera looks at (the eye without a focus),
    /// so a turning sun slides the first cascade's grid under what is watched only by the distance from here times the angle (anchored at the eye,
    /// 300 to 1000 units back, every shadow edge round the squad crawled by a fifth of a texel a frame while time ran). It moves only while the sun
    /// turns and the point is more than <see cref="AnchorReach"/> away (a move shifts the grids by a fraction of a texel, once); with the sun still
    /// the grids do not slide at all, so it stays.
    /// </summary>
    (double X, double Y, double Z) Anchor(Vector3 point, Vector3 toSun)
    {
        bool turning = toSun != _lastFrameSun;
        _lastFrameSun = toSun;
        if (_anchor is not { } a)
            return (_anchor = (Math.Round(point.X), Math.Round(point.Y), Math.Round(point.Z))).Value;

        double dx = point.X - a.X, dy = point.Y - a.Y, dz = point.Z - a.Z;
        if (turning && dx * dx + dy * dy + dz * dz > AnchorReach * AnchorReach)
        {
            _anchor = (Math.Round(point.X), Math.Round(point.Y), Math.Round(point.Z));
            AnchorMoves++;
        }

        return _anchor.Value;
    }

    /// <summary>
    /// How often the grid anchor moved (Meitou), for the log.
    /// </summary>
    public int AnchorMoves { get; private set; }

    #endregion

    #region Movers

    /// <summary>
    /// Collects a frame's movers, an entry each in both lists: its bounding sphere (xyz centre, w radius), and a point that goes with it when it
    /// turns on the spot (its centre where that is not told).
    /// </summary>
    public delegate void MoverCollect(List<Vector4> spheres, List<Vector3> turns);

    /// <summary>
    /// The casters that move (characters, moved meshes) for <see cref="Render"/> (docs/render-shadows.md "Movers"): how to collect them, how to
    /// draw their depth alone, how to draw a cascade's casters without them, and the ground's height at (x, z).
    /// </summary>
    public readonly record struct MoverCasters(MoverCollect Collect, CasterDraw Draw, CasterDraw Still, Func<float, float, float> Ground);

    /// <summary>
    /// Meitou switch (<c>movers</c>, "Moving shadows"; docs/render-shadows.md "Movers"): a cascade kept between its redraws holds what stands
    /// still in a base of its own, and what moves is drawn over a copy of it whenever it moved, so a mover's shadow is never older than the
    /// frame.
    /// </summary>
    public static bool MoverPatch { get; set; } = true;

    /// <summary>
    /// How far a mover goes, in a cascade's texels, before it is drawn into the cascade again: under that its shadow stays within the texel's
    /// filter.
    /// </summary>
    const float MoverStep = 0.5f;

    /// <summary>
    /// This frame's movers (null: none are told apart, and every caster is drawn with its cascade).
    /// </summary>
    public MoverCasters? Movers { get; set; }

    /// <summary>
    /// The kept cascades' still casters, a layer each as the cascade array's (null until needed).
    /// </summary>
    GpuTexture? _moverBase;

    /// <summary>
    /// Per cascade each mover's sphere as it was last drawn into it.
    /// </summary>
    readonly List<Vector4>[] _moverDrawn = [.. Enumerable.Range(0, ShadowSettings.MaxCascades).Select(_ => new List<Vector4>())];

    /// <summary>
    /// Per cascade each mover's turning point as it was last drawn into it.
    /// </summary>
    readonly List<Vector3>[] _moverTurned = [.. Enumerable.Range(0, ShadowSettings.MaxCascades).Select(_ => new List<Vector3>())];

    /// <summary>
    /// Per cascade the rectangle of its layer changed this frame by its movers alone (null: none, or the whole layer), for the blocker map.
    /// </summary>
    readonly PixelRect?[] _moverTouched = new PixelRect?[ShadowSettings.MaxCascades];

    /// <summary>
    /// Per cascade whether the base holds its still casters as last drawn (not while it was last drawn whole, movers and all).
    /// </summary>
    readonly bool[] _moverBased = new bool[ShadowSettings.MaxCascades];

    /// <summary>
    /// This frame's movers: their spheres and turning points, collected once a frame when first asked.
    /// </summary>
    readonly List<Vector4> _moverSpheres = [];

    /// <summary>
    /// See <see cref="_moverSpheres"/>.
    /// </summary>
    readonly List<Vector3> _moverTurns = [];

    /// <summary>
    /// Whether <see cref="_moverSpheres"/> are this frame's.
    /// </summary>
    bool _moversCollected;

    /// <summary>
    /// How often a kept cascade's movers were drawn again between its redraws, and the texels restored for that (the log's line).
    /// </summary>
    public int MoverPatches { get; private set; }

    /// <summary>
    /// See <see cref="MoverPatches"/>.
    /// </summary>
    public long MoverTexels { get; private set; }

    /// <summary>
    /// Whether cascade <paramref name="i"/> keeps its still casters apart: the switch is on, the frame tells its movers apart, and the cascade
    /// is not redrawn every frame anyway.
    /// </summary>
    bool PatchesMovers(int i) => MoverPatch && Movers is not null && i > 0;

    /// <summary>
    /// Opens a frame's movers: nothing collected or touched yet, the base array made with the cascade array's size and layers.
    /// </summary>
    void BeginMovers()
    {
        _moversCollected = false;
        Array.Clear(_moverTouched);
        if (!MoverPatch || Movers is null)
        {
            EndMovers();
            return;
        }

        if (_moverBase is { } made && made.Desc.Width == _atlasSize && made.Desc.Layers == _atlasLayers) return;

        _moverBase?.Dispose();
        _moverBase = Gpu.CreateTexture(new TextureDesc(InternalFormat.DepthComponent24, _atlasSize, _atlasSize, Layers: _atlasLayers,
            Kind: TextureKind.Texture2DArray, Use: TextureUse.Sampled | TextureUse.DepthTarget | TextureUse.TransferSrc, Name: "shadow still base"));
        Array.Clear(_moverBased);
    }

    /// <summary>
    /// Frees the base once the movers are no longer told apart: the cascades are whole again from their next redraws.
    /// </summary>
    void EndMovers()
    {
        if (_moverBase is null) return;

        _moverBase.Dispose();
        _moverBase = null;
        Array.Clear(_moverBased);
    }

    /// <summary>
    /// This frame's movers, collected at the first call.
    /// </summary>
    void CollectMovers()
    {
        if (_moversCollected) return;

        _moverSpheres.Clear();
        _moverTurns.Clear();
        Movers!.Value.Collect(_moverSpheres, _moverTurns);
        _moversCollected = true;
    }

    /// <summary>
    /// The kept cascades not drawn this frame in which a mover moved since it was last drawn into them, added to <see cref="_casterViews"/> after
    /// the <paramref name="drawn"/> ones (so their characters are gathered with the others'), each culled to the rectangle that changes
    /// (<see cref="_moverTouched"/>). Returns how many.
    /// </summary>
    int PlanMoverPatches(ShadowView view, ReadOnlySpan<bool> drawNow, int count, int drawn)
    {
        if (!MoverPatch || Movers is null) return 0;

        int patched = 0;
        for (int i = 1; i < count; i++)
        {
            if (drawNow[i] || _stale[i] || !_moverBased[i] || _stored[i] is not { } c) continue;

            CollectMovers();
            var worldToClip = c.WorldToClip();
            if (MovedArea(i, worldToClip, (float)c.Texel, c, view) is not { } area) continue;

            _moverTouched[i] = area;
            _casterViews[drawn + patched++] = new CasterView(c, worldToClip, AreaPlanes(worldToClip, area), view.Eye);
        }
        return patched;
    }

    /// <summary>
    /// The rectangle of cascade <paramref name="i"/>'s layer round the movers that moved over <see cref="MoverStep"/> of a
    /// <paramref name="texel"/> since they were last drawn into it and whose shadow the cascade shows (<see cref="MoverSeen"/>), where they
    /// were and where they are (all of them once one came or went); null when none did inside the layer. Those movers count as drawn where
    /// they are now.
    /// </summary>
    PixelRect? MovedArea(int i, in Matrix4x4 worldToClip, float texel, ShadowCascade c, ShadowView view)
    {
        float sunUp = Math.Clamp(_storedSunDir[i].Y, 0.15f, 1f);
        float cot = MathF.Sqrt(1 - sunUp * sunUp) / sunUp;
        var forward = Vector3.Normalize(view.Forward);

        var drawn = _moverDrawn[i];
        var turned = _moverTurned[i];
        bool all = drawn.Count != _moverSpheres.Count;
        float step = texel * MoverStep;
        PixelRect? area = null;
        for (int k = 0; k < drawn.Count; k++)
        {
            if (!all && !MoverMoved(drawn[k], turned[k], _moverSpheres[k], _moverTurns[k], step)) continue;
            if (!all && !MoverSeen(c, _moverSpheres[k], view.Eye, forward, cot) && !MoverSeen(c, drawn[k], view.Eye, forward, cot)) continue;

            var was = MoverRect(worldToClip, texel, drawn[k]);
            area = Join(area, was);
            if (all) continue;

            var now = MoverRect(worldToClip, texel, _moverSpheres[k]);
            area = Join(area, now);
            drawn[k] = _moverSpheres[k];
            turned[k] = _moverTurns[k];
        }

        if (!all) return area;

        foreach (var s in _moverSpheres) area = Join(area, MoverRect(worldToClip, texel, s));
        KeepMovers(i);
        return area;
    }

    /// <summary>
    /// Whether the shadow of a mover at <paramref name="s"/> can fall where cascade <paramref name="c"/> is read: on a receiver at one of
    /// the view depths it serves. The shadow reaches from the mover to the ground under it, <paramref name="cot"/> (the sun's run over its
    /// rise) times as far along the ground as the mover is high and stands above it. A cascade is not drawn again for a mover whose shadow
    /// only a nearer or a farther one shows.
    /// </summary>
    bool MoverSeen(ShadowCascade c, Vector4 s, Vector3 eye, Vector3 forward, float cot)
    {
        float depth = Vector3.Dot(new Vector3(s.X, s.Y, s.Z) - eye, forward);
        float above = MathF.Max(s.Y - s.W - Movers!.Value.Ground(s.X, s.Z), 0);
        float reach = s.W + (2 * s.W + above) * cot;
        return depth + reach >= c.NearDepth && depth - reach <= c.FarDepth;
    }

    /// <summary>
    /// Whether a mover drawn as <paramref name="was"/> (its turning point at <paramref name="wasTurn"/>) went or turned over
    /// <paramref name="step"/>, or changed size by it.
    /// </summary>
    static bool MoverMoved(Vector4 was, Vector3 wasTurn, Vector4 now, Vector3 nowTurn, float step) =>
        Vector3.DistanceSquared(new Vector3(was.X, was.Y, was.Z), new Vector3(now.X, now.Y, now.Z)) > step * step
        || Vector3.DistanceSquared(wasTurn, nowTurn) > step * step
        || MathF.Abs(was.W - now.W) > step;

    /// <summary>
    /// Cascade <paramref name="i"/>'s movers are all drawn as this frame's.
    /// </summary>
    void KeepMovers(int i)
    {
        _moverDrawn[i].Clear();
        _moverDrawn[i].AddRange(_moverSpheres);
        _moverTurned[i].Clear();
        _moverTurned[i].AddRange(_moverTurns);
    }

    /// <summary>
    /// Draws the movers of the <paramref name="patched"/> cascades planned after the <paramref name="drawn"/> ones: the changed rectangle
    /// restored from the base, the movers in it drawn where they are now. <paramref name="drawNow"/> takes each (the blocker map follows).
    /// </summary>
    void PatchMovers(int drawn, int patched, Span<bool> drawNow)
    {
        for (int k = drawn; k < drawn + patched; k++)
        {
            int i = _casterViews[k].Cascade.Index;
            var area = _moverTouched[i]!.Value;
            DrawMoversOver(_casterViews[k], area);
            drawNow[i] = true;
            MoverPatches++;
            MoverTexels += (long)area.Width * area.Height;
        }
    }

    /// <summary>
    /// A cascade just redrawn into the base: the whole base copied to its layer and every mover drawn over it.
    /// </summary>
    void DrawMoversWhole(in CasterView v)
    {
        CollectMovers();
        KeepMovers(v.Cascade.Index);
        DrawMoversOver(v, new PixelRect(0, 0, (uint)_atlasSize, (uint)_atlasSize));
    }

    /// <summary>
    /// <paramref name="area"/> of cascade <paramref name="v"/>'s layer made of its base and this frame's movers: the base copied over it, then
    /// the movers' depth drawn into it, cut to it.
    /// </summary>
    void DrawMoversOver(in CasterView v, PixelRect area)
    {
        int i = v.Cascade.Index;
        var copy = Gpu.BeginNative("shadow movers restore");
        copy.CopyTextureRegion(_moverBase!, i, _atlas!, i, area);
        Gpu.EndNative(copy);
        if (_moverSpheres.Count == 0) return;

        var host = BeginHost("shadow movers", clear: false, layer: i, biasFree: v.Cascade.FixedBias == 0);
        Gpu.SetPassViewport(new PixelViewport(0, 0, _atlasSize, _atlasSize, 0, 1), area);
        SetCasterBias(new Vector4(v.Cascade.FixedBias, 0, 0, 1f));
        Movers!.Value.Draw(v.Cascade, v.WorldToClip, v.Planes, v.LodEye);
        EndHost(host);
    }

    /// <summary>
    /// The square of a cascade's layer a mover's sphere may be drawn over, a texel or two wider all round and cut to the layer; null outside
    /// it. The layer's rows run with the light's y where a target's row 0 is at the bottom, and against it where it is at the top.
    /// </summary>
    PixelRect? MoverRect(in Matrix4x4 worldToClip, float texel, Vector4 s)
    {
        var clip = Vector4.Transform(new Vector4(s.X, s.Y, s.Z, 1), worldToClip);
        float r = s.W / texel + 3;
        float x = (clip.X * 0.5f + 0.5f) * _atlasSize, y = (clip.Y * 0.5f + 0.5f) * _atlasSize;
        if (!Gpu.RenderTargetsBottomUp) y = _atlasSize - y;

        int x0 = Math.Max((int)MathF.Floor(x - r), 0), y0 = Math.Max((int)MathF.Floor(y - r), 0);
        int x1 = Math.Min((int)MathF.Ceiling(x + r), _atlasSize), y1 = Math.Min((int)MathF.Ceiling(y + r), _atlasSize);
        return x1 > x0 && y1 > y0 ? new PixelRect(x0, y0, (uint)(x1 - x0), (uint)(y1 - y0)) : null;
    }

    /// <summary>
    /// The rectangle round both (either may be none).
    /// </summary>
    static PixelRect? Join(PixelRect? a, PixelRect? b)
    {
        if (a is not { } p) return b;
        if (b is not { } q) return a;

        int x0 = Math.Min(p.X, q.X), y0 = Math.Min(p.Y, q.Y);
        int x1 = Math.Max(p.X + (int)p.Width, q.X + (int)q.Width), y1 = Math.Max(p.Y + (int)p.Height, q.Y + (int)q.Height);
        return new PixelRect(x0, y0, (uint)(x1 - x0), (uint)(y1 - y0));
    }

    /// <summary>
    /// A cascade's cull planes (ShadowCascade.CullPlanes) drawn in to <paramref name="area"/> of its layer: the rectangle's four sides and the
    /// cascade's far end.
    /// </summary>
    Vector4[] AreaPlanes(in Matrix4x4 m, PixelRect area)
    {
        float scale = 2f / _atlasSize;
        float x0 = area.X * scale - 1, x1 = (area.X + area.Width) * scale - 1;
        float y0 = area.Y * scale - 1, y1 = (area.Y + area.Height) * scale - 1;
        if (!Gpu.RenderTargetsBottomUp) (y0, y1) = (-y1, -y0);

        var c1 = new Vector4(m.M11, m.M21, m.M31, m.M41);
        var c2 = new Vector4(m.M12, m.M22, m.M32, m.M42);
        var c3 = new Vector4(m.M13, m.M23, m.M33, m.M43);
        var c4 = new Vector4(m.M14, m.M24, m.M34, m.M44);
        return [c1 - c4 * x0, c4 * x1 - c1, c2 - c4 * y0, c4 * y1 - c2, c4 - c3];
    }

    #endregion

    #region Landmarks

    /// <summary>
    /// Collects the landmarks to cast into the landmark map: their bounding spheres (xyz centre, w radius) into the list, and a key that changes when
    /// that set does (WorldObjectRenderer.LandmarkCasters).
    /// </summary>
    public delegate long LandmarkCollect(List<Vector4> spheres);

    /// <summary>
    /// The landmarks for <see cref="Render"/>: how to collect them and how to draw their depth.
    /// </summary>
    public readonly record struct LandmarkCasters(LandmarkCollect Collect, CasterDraw Draw);

    /// <summary>
    /// The landmark shadow map: every landmark along the sun, fitted round them all.
    /// </summary>
    readonly LandmarkShadowMap _landmarks;

    /// <summary>
    /// The landmark shadow map (docs/formats/shadows.md, "Landmark shadows"): every landmark drawn (resolved, within the landmark reach) into one
    /// depth map along the sun, fitted around them all (<see cref="MeitouShadowFit.FitLandmarks"/>), so a landmark casts its shadow however far it
    /// is; the receivers read it beyond the cascades. Drawn again only when the set of landmarks changes or the sun has turned (as the terrain map).
    /// </summary>
    void UpdateLandmarks(ShadowView view, Vector3 toSun, LandmarkCasters? landmarks)
    {
        int size = Settings.MapSize < 4096 ? 2048 : LandmarkMapSize;
        if (_landmarks.Plan(toSun, landmarks, size, out long key) is not { } box) return;

        var map = _landmarks.EnsureMap(size);
        var host = BeginHost("landmark shadows", clear: true, map);
        SetTile(0, 0, size);
        SetCasterBias(new Vector4(box.FixedBias, KenshiShadows.SlopeBias, KenshiShadows.MaxSlopeBias, 1f));
        landmarks!.Value.Draw(box, box.WorldToClip(), box.CullPlanes(), view.Eye);
        EndHost(host);
        _landmarks.Drawn(box, key, toSun);
    }

    #endregion

    #region Cascade drawing

    /// <summary>
    /// The sun is traced this frame (docs/render-shadows.md "Traced sun"): the rays take the sun of every lit surface at every depth, characters
    /// included, and no cascade is drawn.
    /// </summary>
    public bool Traced { get; set; }

    /// <summary>
    /// The last publish's cascade count while the sun is traced (0: it is not; the receivers' <c>uMsFlags.w</c>).
    /// </summary>
    public int TracedCascades { get; private set; }

    /// <summary>
    /// The view depth the last published cascade reaches while the sun is traced (0: it is not).
    /// </summary>
    public float TracedDepth { get; private set; }

    /// <summary>
    /// One frame of the Meitou shadows: the splits, which cascades are drawn now (wanted, the far budget, a flight), the drawing, the blocker,
    /// terrain and landmark maps, then the receivers' blocks.
    /// </summary>
    void RenderMeitou(ShadowView view, Vector3 toSun, CasterDraw draw, LandmarkCasters? landmarks, CasterPrepare? prepare)
    {
        var watch = Stopwatch.StartNew();
        Array.Clear(PhaseMs);
        int count = MeitouCascades;
        if (_atlas is not null && _atlasLayers != count) ForgetCascades();
        Resize(Settings.TileSize, count);
        BeginMovers();
        if (_phases.Length != count) _phases = Phases(count);
        var splits = CascadeSplits(view, count);
        bool all = RedrawAll(splits, toSun);

        var gridAnchor = Anchor(view.Focus > 0 ? view.Eye + Vector3.Normalize(view.Forward) * view.Focus : view.Eye, toSun);
        int frame = _meitouFrame++;
        MeitouFrames++;
        Span<bool> drawNow = stackalloc bool[ShadowSettings.MaxCascades];
        Span<bool> want = stackalloc bool[ShadowSettings.MaxCascades];
        Span<bool> mustDraw = stackalloc bool[ShadowSettings.MaxCascades];
        MarkWanted(view, toSun, splits, count, frame, all, want, mustDraw);

        // At most FarBudget far cascades are drawn per frame; the others wait (longest first) and are owed, forced after MaxWait frames. The far
        // cascades are the last three (the costly ones); the nearer ones are never deferred (ShadowSchedule.NearCascades).
        int nearCount = ShadowSchedule.NearCascades(count);
        ShadowSchedule.Pick(want[..count], mustDraw[..count], _waited, FarBudget, MaxWait, drawNow, nearCount);

        // While the host flies the camera (a character flight, a squad tour hop) the far cascades are not drawn: a map drawn now covers the wrong
        // ground the next frame, and the ones drawn before the flight shadow the ground kilometres back, so they are stale and not published until
        // drawn again, once the camera lands (uncovered, over the budget's frames).
        bool flying = CameraFlying;
        if (flying) HoldFarCascades(drawNow, mustDraw, nearCount, count);

        for (int i = 0; i < count; i++) _owed[i] = want[i] && !drawNow[i] && !flying;

        _timer.Begin();
        int drawn = FitCascades(view, toSun, splits, gridAnchor, drawNow, count);
        int patched = PlanMoverPatches(view, drawNow, count, drawn);
        prepare?.Invoke(_casterViews.AsSpan(0, drawn + patched));
        DrawCascades(drawn, draw, toSun);
        PatchMovers(drawn, patched, drawNow);
        Array.Clear(_casterViews);
        bool blockers = ContactHardening && _filterQuality > 0 && _blockers.Update(drawNow, count, _atlasSize, _atlasPlain, _moverTouched);
        if (!blockers) _blockers.Release();
        if (_coarse is not null)
        {
            _terrainMap ??= new TerrainShadowMap(Gpu, _coarse, _coarseSize);
        }

        // The terrain map (rebuilt when the sun has moved).
        _terrainMap?.Update(toSun);
        UpdateLandmarks(view, toSun, landmarks);
        _timer.End();
        if (all)
        {
            _storedSun = toSun;
            _storedSplits = splits;
            _storedMapSize = Settings.MapSize;
        }

        _meitouValid = true;
        PublishFrame(view, toSun, blockers, count);
        CpuMs = watch.Elapsed.TotalMilliseconds;
        _cpuSamples.Add(CpuMs);
    }

    /// <summary>
    /// Every cascade drawn again, none kept waiting: a new array holds nothing, and a stored cascade of another layout covers other depths.
    /// </summary>
    void ForgetCascades()
    {
        _meitouValid = false;
        Array.Clear(_stored);
        Array.Clear(_moverBased);
        foreach (var spheres in _moverDrawn) spheres.Clear();
        foreach (var turns in _moverTurned) turns.Clear();
    }

    /// <summary>
    /// The splits of <paramref name="count"/> cascades: from the camera's near plane, the first sized by its focus.
    /// </summary>
    float[] CascadeSplits(ShadowView view, int count)
    {
        float near = MeitouShadowFit.QuantizedNear(view.Near);
        return MeitouShadowFit.Splits(near, Math.Max(EffectiveRange, near * 4), count, view.Focus);
    }

    /// <summary>
    /// Whether every cascade is drawn again this frame (the first frame, other splits or map size, a sun that jumped); counts the reason.
    /// </summary>
    bool RedrawAll(float[] splits, Vector3 toSun)
    {
        // (A range that varies from frame to frame, as the memory guard's or a fog clamp makes it, redraws them all only past RangeTolerance.)
        // The splits move with the camera's near plane; a cascade drawn with other splits keeps its own slice (the receiver reads each one's) and is
        // drawn again when the new slice no longer fits it (Covers below), so only a change of the range or of the number of cascades redraws them
        // all.
        bool splitsChanged = _storedSplits is null || _storedSplits.Length != splits.Length ||
            Math.Abs(splits[^1] - _storedSplits[^1]) > RangeTolerance * _storedSplits[^1];
        bool sunJumped = Vector3.Dot(toSun, _storedSun) < MathF.Cos(SunJump);
        bool all = !_meitouValid || splitsChanged || _storedMapSize != Settings.MapSize || sunJumped;
        if (_meitouValid && all)
        {
            if (splitsChanged) AllReasons[0]++;
            if (sunJumped) AllReasons[1]++;
        }
        return all;
    }

    /// <summary>
    /// Marks the cascades that want drawing this frame and the ones that must be (never drawn yet), and counts each redraw's reason.
    /// </summary>
    void MarkWanted(ShadowView view, Vector3 toSun, float[] splits, int count, int frame, bool all, Span<bool> want, Span<bool> mustDraw)
    {
        for (int i = 0; i < count; i++)
        {
            // A cascade is drawn again when its slice no longer fits its box (the camera moved or turned), when the sun has turned further than
            // its texels allow, and at the latest after its cadence (casters stream in and move; docs/formats/shadows.md "Cached far cascades").
            bool due = frame % Cadence(i, count) == _phases[i];
            bool stale = _stored[i] is not null && !all && !due;
            bool uncovered = _stored[i] is not null
                && !MeitouShadowFit.Covers(_stored[i]!, view, splits, SearchRadius(_stored[i]!) + 2 * _stored[i]!.Texel);
            bool sunTurned = _stored[i] is not null && Vector3.Dot(toSun, _storedSunDir[i]) < MathF.Cos(SunTolerance(_stored[i]!));
            // Stale: drawn before a flight, wherever its box is now.
            want[i] = all || _stored[i] is null || due || uncovered || sunTurned || _owed[i] || this._stale[i];
            mustDraw[i] = _stored[i] is null;
            if (stale && uncovered) RedrawReasons[i, 0]++;
            if (stale && !uncovered && sunTurned) RedrawReasons[i, 1]++;
            if (due && !all) RedrawReasons[i, 2]++;
            if (all) RedrawReasons[i, 3]++;
        }
    }

    /// <summary>
    /// During a camera flight: the far cascades marked stale and not drawn (unless never drawn at all), their wait reset.
    /// </summary>
    void HoldFarCascades(Span<bool> drawNow, Span<bool> mustDraw, int nearCount, int count)
    {
        FlightFrames++;
        for (int i = nearCount; i < count; i++)
        {
            _stale[i] = true;
            if (mustDraw[i]) continue;

            drawNow[i] = false;
            _waited[i] = 0;
        }
    }

    /// <summary>
    /// Fits each cascade drawn this frame into <see cref="_casterViews"/>; returns how many.
    /// </summary>
    int FitCascades(ShadowView view, Vector3 toSun, float[] splits, (double X, double Y, double Z) gridAnchor, Span<bool> drawNow, int count)
    {
        int drawn = 0;
        for (int i = 0; i < count; i++)
        {
            if (drawNow[i] && MeitouShadowFit.Fit(view, toSun, Effective, splits, i, gridAnchor) is var fitted)
                _casterViews[drawn++] = new CasterView(fitted, fitted.WorldToClip(), fitted.CullPlanes(), view.Eye);
        }
        return drawn;
    }

    /// <summary>
    /// Draws the <paramref name="drawn"/> cascades collected in <see cref="_casterViews"/>, each into its own layer of the array.
    /// </summary>
    void DrawCascades(int drawn, CasterDraw draw, Vector3 toSun)
    {
        // Each cascade drawn is a rendering of its own layer, cleared by the load op; the other layers keep what they hold.
        for (int k = 0; k < drawn; k++)
        {
            var (c, worldToClip, planes, lodEye) = _casterViews[k];
            int i = c.Index;

            // A kept cascade's still casters go into the base, which is copied to the cascade's layer before the movers are drawn over it.
            bool patched = PatchesMovers(i);
            var host = BeginHost("shadow cascade", clear: true, target: patched ? _moverBase : null, layer: i, biasFree: c.FixedBias == 0);
            SetTile(0, 0, _atlasSize);
            SetCasterBias(new Vector4(c.FixedBias, 0, 0, 1f));   // none: the receiver's own (msCascade)
            (patched ? Movers!.Value.Still : draw)(c, worldToClip, planes, lodEye);
            EndHost(host);
            _moverBased[i] = patched;
            if (patched) DrawMoversWhole(_casterViews[k]);
            _stored[i] = c;
            _storedSunDir[i] = toSun;
            _stale[i] = false;
            CascadeDraws[i]++;
        }
    }

    /// <summary>
    /// Publishes the cascades before the first stale one (the receiver's range ends with the last published; the terrain and landmark maps go on).
    /// </summary>
    void PublishFrame(ShadowView view, Vector3 toSun, bool blockers, int count)
    {
        // The receivers read the cascades before the first stale one (the receiver's range ends with the last published; the terrain and landmark
        // maps go on).
        int published = count;

        for (int i = 0; i < count; i++)
        {
            if (_stale[i])
            {
                published = i;
                break;
            }
        }

        var cascades = new ShadowCascade[published];
        for (int i = 0; i < published; i++) cascades[i] = _stored[i]!;
        Cascades = cascades;
        PublishMeitou(view, cascades, toSun, blockers);
    }

    #endregion

    #region Publish

    /// <summary>
    /// The blocker search's and the filter's widest radius in a cascade (world units).
    /// </summary>
    double SearchRadius(ShadowCascade c) => Math.Max(MaxPenumbra, FilterTexels * 1.5 * c.Texel);

    /// <summary>
    /// The whole-world height grid (WorldScene.Coarse, or the terrain renderer's once a terrain patch replaced it) for the terrain shadow beyond the
    /// range; uploaded when first needed, and again when another grid is set.
    /// </summary>
    public void SetTerrain(ushort[] heights, int size)
    {
        if (ReferenceEquals(heights, _coarse)) return;

        (_coarse, _coarseSize) = (heights, size);
        _terrainMap?.HeightsChanged(heights);
    }

    /// <summary>
    /// The whole-world height grid for the terrain shadow (<see cref="SetTerrain"/>; null: none).
    /// </summary>
    ushort[]? _coarse;

    /// <summary>
    /// The grid's side in samples.
    /// </summary>
    int _coarseSize;

    /// <summary>
    /// The terrain shadow map (made once the grid is set).
    /// </summary>
    TerrainShadowMap? _terrainMap;

    /// <summary>
    /// The terrain shadow map the receivers sample, as the GL code bound it to its unit (kept while no new one is).
    /// </summary>
    SampledTexture? _boundTerrain;   // the terrain shadow map the receivers sample, as the GL code bound it to its unit (kept while no new one is)

    /// <summary>
    /// The Meitou receiver block (<see cref="MeitouShadowShaders.Block"/>).
    /// </summary>
    readonly FrameBlock _meitouBlock;

    /// <summary>
    /// The blocker map of the contact-hardening search.
    /// </summary>
    readonly ShadowBlockerMap _blockers;

    /// <summary>
    /// The half-resolution blocker map (native; null until the first frame with contact hardening).
    /// </summary>
    public GpuTexture? BlockerMap => _blockers.Map;

    /// <summary>
    /// Fills the receiver block and the Meitou block from the published cascades (slices, filter and search radii, penumbra scale), the fade and
    /// noise, the terrain and landmark maps, and publishes the maps.
    /// </summary>
    void PublishMeitou(ShadowView view, ShadowCascade[] cascades, Vector3 toSun, bool blockers)
    {
        var data = new float[ReceiverBytes / 4];
        var origin = view.Eye;
        var ms = new float[MeitouShadowShaders.BlockBytes / 4];
        int tile = Settings.TileSize;
        float range = cascades[^1].FarDepth;
        float sunTan = MathF.Tan(SunAngle * 0.5f);
        for (int i = 0; i < cascades.Length; i++)
        {
            var c = cascades[i];
            float world = c.Size.X;   // world units per unit of tile UV
            Put(data, i * 16, ReceiverTile(c, origin));
            Put(data, RectAt + i * 4, c.Tile);
            Put(data, CascadeAt + i * 4, new Vector4(c.FarDepth, c.FilterRadius, c.Size.X, c.Size.Y));
            Put(data, ExtentAt + i * 4, new Vector4(c.Size.Z, 1f / tile, 0, 0));
            Put(ms, i * 4, new Vector4(c.NearDepth, c.FarDepth, FilterTexels / tile, (float)c.Texel));
            Put(ms, ShadowSettings.MaxCascades * 4 + i * 4, new Vector4(world, c.Size.Z, (float)(SearchRadius(c) / world), sunTan / world));
        }

        Put(data, LightAt, cascades[0].Rotation);
        Put(data, OriginAt, new Vector4(origin, 1));
        Put(data, ForwardAt, new Vector4(Vector3.Normalize(view.Forward), cascades.Length));

        // x, y: one layer (no virtual atlas: cascade i is layer i); w: the Meitou receiver.
        Put(data, AtlasAt, new Vector4(_atlasSize, _atlasSize, 0, 1));
        PutMaps(ms, origin, toSun, range, blockers, false);
        FreeVolume();
        Upload(data);
        _meitouBlock.Set(ms);

        // The maps the receivers sample from now on (the GL code bound them to their units here; a unit kept what it held).
        if (_terrainMap?.Sampled is not null) _boundTerrain = _terrainMap.Sampled;
        if (blockers) _blockers.MarkPublished();
    }

    /// <summary>
    /// The Meitou block's shared part: the filter's noise and range, the terrain map, the landmark map, whether the sun map is on
    /// (<paramref name="sunMap"/>) and the traced flag.
    /// </summary>
    void PutMaps(float[] ms, Vector3 origin, Vector3 toSun, float range, bool blockers, bool sunMap)
    {
        float sunTan = MathF.Tan(SunAngle * 0.5f);
        const int p = MeitouShadowShaders.ParamsOffset;
        float noise = Temporal ? _meitouFrame % 64 * 5.588238f : 0;
        Put(ms, p, new Vector4(noise, range, range * 0.85f, range * 0.55f));
        bool terrain = _terrainMap?.Sampled is not null;
        float half = WorldLayout.HalfWorldSize;
        if (_terrainMap is { } map)
        {
            float horizontal = MathF.Sqrt(toSun.X * toSun.X + toSun.Z * toSun.Z);
            float cosElevation = Math.Max(horizontal, 0.05f);
            Put(ms, p + 4, new Vector4(-half, -half, 1 / map.Spacing, terrain ? 1 : 0));

            // The penumbra's height across: occluder distance × the sun's angular radius over the cosine of its height.
            Put(ms, p + 8, new Vector4(map.Size, 20, 6, sunTan / cosElevation));
        }

        Put(ms, p + 12, new Vector4(blockers ? 1 : 0, range * 0.9f, FullFilterCascades, 0));
        if (_landmarks.Box is { } box)
        {
            // The landmark map: (p - origin) -> (u, v, depth); its filter radius (UV) and normal offset (world: one and a half texels).
            Put(ms, p + 16, ReceiverTile(box, origin));
            Put(ms, p + 32, new Vector4(box.FilterRadius, (float)(box.Texel * 1.5), 0, 1));
            _landmarks.MarkPublished();
        }

        ms[p + 34] = sunMap ? 1 : 0;   // uMsLandmark.z: the traced sun's map is on (its tiles and slices from SunMapSlot)
        ms[p + 15] = TracedCascades;   // uMsFlags.w
    }

    /// <summary>
    /// Frees the terrain, blocker and landmark maps.
    /// </summary>
    void DisposeMeitou()
    {
        FreeVolume();
        _terrainMap?.Dispose();
        _boundTerrain = null;
        _blockers.Dispose();
        _landmarks.Dispose();
    }

    #endregion

    #region Traced sun map

    /// <summary>
    /// The traced sun's depth map: texels across a layer.
    /// </summary>
    public const int SunMapTexels = 1024;

    /// <summary>
    /// The traced sun's depth map: its nested squares (one layer each).
    /// </summary>
    public const int SunMapLayers = 3;

    /// <summary>
    /// The traced sun's depth map: its first tile and slice in the receiver blocks, the top ones (no cascade is drawn with it).
    /// </summary>
    public const int SunMapSlot = ShadowSettings.MaxCascades - SunMapLayers;

    /// <summary>
    /// The traced sun's depth map: how far towards the sun from the eye the rays start, world units.
    /// </summary>
    public const float SunMapHeight = 8000;

    /// <summary>
    /// The traced sun's depth map: how far the rays go, world units.
    /// </summary>
    public const float SunMapRayLength = 14000;

    /// <summary>
    /// The traced sun's depth map, made on the first traced frame.
    /// </summary>
    GpuTexture? _volume;

    /// <summary>
    /// <see cref="_volume"/> with its sampler (nearest, clamped), for <c>uShadowSunMap</c>.
    /// </summary>
    SampledTexture _volumeSampled;

    /// <summary>
    /// Whether the last publish was traced: <c>uShadowSunMap</c> then carries <see cref="_volumeSampled"/>.
    /// </summary>
    bool _volumePublished;

    /// <summary>
    /// A layer as it was last traced: its basis, its square's centre along right and up in world space, its half side and texel, and its plane's
    /// place along the sun's direction. A layer not traced this frame is read through these, so the picture it holds stays where it was taken.
    /// </summary>
    readonly (Vector3 Right, Vector3 Up, Vector3 Toward, float X, float Y, float Half, float Texel, float Plane, bool Valid)[] _sunMapTraced =
        new (Vector3, Vector3, Vector3, float, float, float, float, float, bool)[SunMapLayers];

    /// <summary>
    /// The traced frames published so far: the spread's frame counter.
    /// </summary>
    long _sunMapFrame;

    /// <summary>
    /// The traced sun's depth map while the sun is traced (a layer per square, R32F: the distance from the plane to the first caster); null
    /// otherwise.
    /// </summary>
    public GpuTexture? TracedVolume => TracedCascades > 0 ? _volume : null;

    /// <summary>
    /// The ground in the traced sun's map, kept from frame to frame (made and freed with the map).
    /// </summary>
    internal Gi.TracedSunCache? SunMapCache { get; private set; }

    /// <summary>
    /// Where layer <paramref name="layer"/> was last traced: the cell at its square's centre (its texels along right and up), its plane's place
    /// along the sun's direction, its basis and its half side.
    /// </summary>
    internal (int X, int Y, float Plane, Vector3 Right, Vector3 Up, Vector3 Toward, float Half) SunMapPlacement(int layer)
    {
        var kept = _sunMapTraced[layer];
        int x = (int)MathF.Round(kept.X / kept.Texel), y = (int)MathF.Round(kept.Y / kept.Texel);
        return (x, y, kept.Plane, kept.Right, kept.Up, kept.Toward, kept.Half);
    }

    /// <summary>
    /// The eye of the last traced frame, which <see cref="SunMap"/>'s squares are placed relative to.
    /// </summary>
    public Vector3 VolumeEye { get; private set; }

    /// <summary>
    /// The map's basis and, per layer, the square's centre from the eye along right and up and its half side.
    /// </summary>
    public (Vector3 Right, Vector3 Up, Vector3 ToSun, Vector4[] Layers) SunMap { get; private set; }

    /// <summary>
    /// Per layer of <see cref="SunMap"/> the basis it is traced in: a layer keeps the one it was last traced in until the sun has turned past its
    /// texel's tolerance (<see cref="SunTolerance(float)"/>), as a cascade does.
    /// </summary>
    internal (Vector3 Right, Vector3 Up, Vector3 ToSun)[] SunMapBases { get; } = new (Vector3, Vector3, Vector3)[SunMapLayers];

    /// <summary>
    /// The layers <see cref="Gi.TracedSunVolume"/> fills this frame (a bit each): the nearest every frame, the second every other frame, the widest
    /// every fourth (<see cref="SunMapSpread"/>; all of them on the first frame and when the widest's side changes).
    /// </summary>
    public uint SunMapMask { get; private set; }

    /// <summary>
    /// Debug (<c>MEITOU_SUN_MAP_SPREAD=0</c>: every layer every frame, for comparing).
    /// </summary>
    public static bool SunMapSpread { get; set; } = Environment.GetEnvironmentVariable("MEITOU_SUN_MAP_SPREAD") != "0";

    /// <summary>
    /// The traced sun at every depth (<see cref="Traced"/> without the handoff): no cascade is drawn. The terrain and landmark maps go on; the
    /// receivers that do not trace (shafts, lit dust, foam, the skin's light entry, the reflection, impostors) read the sun map a ray pass fills
    /// (<see cref="Gi.TracedSunVolume"/>) through <c>uShadowSunMap</c>, its tiles and slices from <see cref="SunMapSlot"/>.
    /// </summary>
    void RenderTraced(ShadowView view, Vector3 toSun, LandmarkCasters? landmarks)
    {
        var watch = Stopwatch.StartNew();
        Array.Clear(PhaseMs);
        ForgetCascades();   // back to the cascades: every one drawn again, as the maps hold what was there before the rays
        FreeAtlas();
        _blockers.Release();

        _timer.Begin();
        if (_coarse is not null) _terrainMap ??= new TerrainShadowMap(Gpu, _coarse, _coarseSize);
        _terrainMap?.Update(toSun);
        UpdateLandmarks(view, toSun, landmarks);
        _timer.End();

        float far = Math.Max(EffectiveRange, 1000);
        Cascades = [];
        TracedCascades = 1;
        TracedDepth = far;
        PublishTraced(view, toSun, far);
        CpuMs = watch.Elapsed.TotalMilliseconds;
        _cpuSamples.Add(CpuMs);
    }

    /// <summary>
    /// Makes the traced sun's depth map and its sampled view, the first time.
    /// </summary>
    void EnsureVolume()
    {
        if (_volume is not null) return;

        var desc = new TextureDesc(InternalFormat.R32F, SunMapTexels, SunMapTexels, Layers: SunMapLayers, Kind: TextureKind.Texture2DArray,
            Use: TextureUse.Sampled | TextureUse.Storage, Name: "traced sun map");
        _volume = Gpu.CreateTexture(desc);
        SunMapCache = new Gi.TracedSunCache(Gpu, desc);
        Array.Clear(_sunMapTraced);   // a new map holds nothing: every layer traced
        _volumeSampled = Sampled(_volume, TextureMinFilter.Nearest, TextureMagFilter.Nearest, TextureWrapMode.ClampToEdge);
    }

    /// <summary>
    /// Frees the traced sun's depth map; the receivers get the stand-in until it is made and published again.
    /// </summary>
    void FreeVolume()
    {
        if (_volume is null) return;

        _volume.Dispose();
        _volume = null;
        SunMapCache?.Dispose();
        SunMapCache = null;
        _volumeSampled = default;
        _volumePublished = false;
        Array.Clear(_sunMapTraced);
    }

    /// <summary>
    /// The receiver blocks with no cascade (count 0) and the sun map (<see cref="PutSunMap"/>); the terrain and landmark maps as ever.
    /// </summary>
    void PublishTraced(ShadowView view, Vector3 toSun, float far)
    {
        var data = new float[ReceiverBytes / 4];
        var ms = new float[MeitouShadowShaders.BlockBytes / 4];
        PutSunMap(view, toSun, far, data, ms);
        PutTracedBlocks(view, toSun, far, data, ms);
    }

    /// <summary>
    /// Places the sun map's squares for this frame (the map made the first time) and writes them from <see cref="SunMapSlot"/>: its tiles take a
    /// position relative to the eye to a layer's (u, v, distance from the plane); slice 0 is (layers, 0, 0, 1), slice 1 (towards the sun, the view
    /// depth the rays end at: <paramref name="far"/>), slice 2 each layer's texel in world units. Each square is snapped to its texels in world
    /// space, so what a texel holds does not change as the camera moves.
    /// </summary>
    void PutSunMap(ShadowView view, Vector3 toSun, float far, float[] data, float[] ms)
    {
        EnsureVolume();
        VolumeEye = view.Eye;
        var toward = Vector3.Normalize(toSun);
        var mapRight = Vector3.Normalize(Vector3.Cross(MathF.Abs(toward.Y) > 0.99f ? Vector3.UnitX : Vector3.UnitY, toward));
        var mapUp = Vector3.Cross(toward, mapRight);
        var layers = new Vector4[SunMapLayers];
        var texels = new Vector4(0);
        SunMapMask = PlaceSunMapLayers(view, far, mapRight, mapUp, toward, data, layers, ref texels);
        SunMap = (mapRight, mapUp, toward, layers);

        int slice = SunMapSlot * 4;
        Put(ms, slice, new Vector4(SunMapLayers, 0, 0, 1));
        Put(ms, slice + 4, new Vector4(toward, far));
        Put(ms, slice + 8, texels);
        _volumePublished = true;
    }

    /// <summary>
    /// Places each layer's square (traced now, or as it was last traced) and writes its tile into <paramref name="data"/>, its centre and size into
    /// <paramref name="layers"/> and its texel into <paramref name="texels"/>; returns the layers traced this frame, a bit each.
    /// </summary>
    uint PlaceSunMapLayers(ShadowView view, float far, Vector3 mapRight, Vector3 mapUp, Vector3 toward, float[] data, Vector4[] layers,
        ref Vector4 texels)
    {
        var forward = Vector3.Normalize(view.Forward);
        uint mask = 0;
        long frame = _sunMapFrame++;
        for (int l = 0; l < SunMapLayers; l++)
        {
            float half = l == 0 ? 256 : l == 1 ? 1536 : Math.Max(far * 0.6f, 4096);
            float texel = 2 * half / SunMapTexels;
            ref var kept = ref _sunMapTraced[l];

            // The nearest layer every frame, the second on the odd frames, the widest on every fourth.
            bool trace = !SunMapSpread || !kept.Valid || kept.Half != half || l == 0 || (l == 1 ? (frame & 1) == 1 : (frame & 3) == 0);
            if (trace)
            {
                // Traced again in the basis it was last traced in while the sun has turned less than its texel allows: its texels are snapped along
                // world axes that turn with the sun, so far from the world's origin a basis turned every frame slid the whole grid (about 2 units a
                // frame at 50000 units at the game's sun speed) and its rays caught a distant tree's crown at other points every frame.
                bool turned = !kept.Valid || kept.Half != half || Vector3.Dot(kept.Toward, toward) < MathF.Cos(SunTolerance(texel));
                var (right, up, along) = turned ? (mapRight, mapUp, toward) : (kept.Right, kept.Up, kept.Toward);
                var centre = view.Eye + forward * half * 0.5f;
                float alongRight = MathF.Round(Vector3.Dot(centre, right) / texel) * texel;
                float alongUp = MathF.Round(Vector3.Dot(centre, up) / texel) * texel;
                kept = (right, up, along, alongRight, alongUp, half, texel, Vector3.Dot(view.Eye, along) + SunMapHeight, true);
                mask |= 1u << l;
            }

            SunMapBases[l] = (kept.Right, kept.Up, kept.Toward);

            // Relative to this frame's eye, in the basis the layer was traced with (this frame's when it is traced now).
            float x = kept.X - Vector3.Dot(view.Eye, kept.Right), y = kept.Y - Vector3.Dot(view.Eye, kept.Up);
            layers[l] = new Vector4(x, y, half, texel);
            texels[l] = texel;
            var tile = new Matrix4x4(
                kept.Right.X / (2 * half), kept.Up.X / (2 * half), -kept.Toward.X, 0,
                kept.Right.Y / (2 * half), kept.Up.Y / (2 * half), -kept.Toward.Y, 0,
                kept.Right.Z / (2 * half), kept.Up.Z / (2 * half), -kept.Toward.Z, 0,
                0.5f - x / (2 * half), 0.5f - y / (2 * half), kept.Plane - Vector3.Dot(view.Eye, kept.Toward), 1);
            Put(data, 16 * (SunMapSlot + l), tile);
        }

        return mask;
    }

    /// <summary>
    /// Fills the rest of the traced frame's receiver and Meitou blocks and uploads them.
    /// </summary>
    void PutTracedBlocks(ShadowView view, Vector3 toSun, float far, float[] data, float[] ms)
    {
        Put(data, LightAt, Matrix4x4.Identity);
        Put(data, OriginAt, new Vector4(view.Eye, 1));
        Put(data, ForwardAt, new Vector4(Vector3.Normalize(view.Forward), 0));
        Put(data, AtlasAt, new Vector4(_atlasSize, _atlasSize, 0, 1));
        PutMaps(ms, view.Eye, toSun, far, false, true);
        Upload(data);
        _meitouBlock.Set(ms);
        if (_terrainMap?.Sampled is not null) _boundTerrain = _terrainMap.Sampled;
    }

    #endregion
}
