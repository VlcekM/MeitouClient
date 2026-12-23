using System.Numerics;
using Meitou.Data.World;
using Meitou.Game.Rendering.Gpu;

namespace Meitou.Game.Rendering.Shadows;

/// <summary>
/// The movers' side of the kept cascades (<see cref="ShadowPass.MoverPatch"/>, docs/render-shadows.md "Movers"): the base holding each kept cascade's
/// still casters, where each mover was last drawn into each cascade, this frame's movers and the rectangles they changed.
/// </summary>
sealed class ShadowMovers(IGpuContext gpu) : IDisposable
{
    #region State

    /// <summary>
    /// How far a mover goes, in a cascade's texels, before it is drawn into the cascade again: under that its shadow stays within the texel's
    /// filter.
    /// </summary>
    const float MoverStep = 0.5f;

    /// <summary>
    /// Per cascade each mover's sphere as it was last drawn into it.
    /// </summary>
    readonly List<Vector4>[] _drawn = [.. Enumerable.Range(0, ShadowSettings.MaxCascades).Select(_ => new List<Vector4>())];

    /// <summary>
    /// Per cascade each mover's turning point as it was last drawn into it.
    /// </summary>
    readonly List<Vector3>[] _turned = [.. Enumerable.Range(0, ShadowSettings.MaxCascades).Select(_ => new List<Vector3>())];

    /// <summary>
    /// Per cascade whether the base holds its still casters as last drawn (not while it was last drawn whole, movers and all).
    /// </summary>
    readonly bool[] _based = new bool[ShadowSettings.MaxCascades];

    /// <summary>
    /// This frame's movers: their spheres (xyz centre, w radius), collected once a frame when first asked.
    /// </summary>
    readonly List<Vector4> _spheres = [];

    /// <summary>
    /// This frame's movers' turning points, an entry per sphere in <see cref="_spheres"/>.
    /// </summary>
    readonly List<Vector3> _turns = [];

    /// <summary>
    /// Whether <see cref="_spheres"/> are this frame's.
    /// </summary>
    bool _collected;

    /// <summary>
    /// The kept cascades' still casters, a layer each as the cascade array's (null until needed).
    /// </summary>
    public GpuTexture? Base { get; private set; }

    /// <summary>
    /// Per cascade the rectangle of its layer changed this frame by its movers alone (null: none, or the whole layer), for the blocker map.
    /// </summary>
    public PixelRect?[] Touched { get; } = new PixelRect?[ShadowSettings.MaxCascades];

    /// <summary>
    /// How often a kept cascade's movers were drawn again between its redraws (the log's line).
    /// </summary>
    public int Patches { get; private set; }

    /// <summary>
    /// The texels restored for <see cref="Patches"/>.
    /// </summary>
    public long Texels { get; private set; }

    /// <summary>
    /// This frame's movers (once collected).
    /// </summary>
    public int Count => _spheres.Count;

    #endregion

    #region Frame

    /// <summary>
    /// Opens a frame's movers: nothing collected or touched yet; while <paramref name="active"/> the base is made with the cascade array's
    /// <paramref name="size"/> and <paramref name="layers"/>, else freed.
    /// </summary>
    public void Begin(bool active, int size, int layers)
    {
        _collected = false;
        Array.Clear(Touched);
        if (!active)
        {
            Release();
            return;
        }

        if (Base is { } made && made.Desc.Width == size && made.Desc.Layers == layers) return;

        Base?.Dispose();
        Base = gpu.CreateTexture(new TextureDesc(InternalFormat.DepthComponent24, size, size, Layers: layers, Kind: TextureKind.Texture2DArray,
            Use: TextureUse.Sampled | TextureUse.DepthTarget | TextureUse.TransferSrc, Name: "shadow still base"));
        Array.Clear(_based);
    }

    /// <summary>
    /// Frees the base once the movers are no longer told apart: the cascades are whole again from their next redraws.
    /// </summary>
    public void Release()
    {
        if (Base is null) return;

        Base.Dispose();
        Base = null;
        Array.Clear(_based);
    }

    /// <summary>
    /// Forgets every cascade: none holds its still casters apart, and no mover counts as drawn into one.
    /// </summary>
    public void Forget()
    {
        Array.Clear(_based);
        foreach (var spheres in _drawn) spheres.Clear();
        foreach (var turns in _turned) turns.Clear();
    }

    /// <summary>
    /// This frame's movers from <paramref name="collect"/>, collected at the first call.
    /// </summary>
    public void Collect(ShadowPass.MoverCollect collect)
    {
        if (_collected) return;

        _spheres.Clear();
        _turns.Clear();
        collect(_spheres, _turns);
        _collected = true;
    }

    /// <summary>
    /// Whether cascade <paramref name="i"/>'s base holds its still casters as last drawn.
    /// </summary>
    public bool IsBased(int i) => _based[i];

    /// <summary>
    /// Cascade <paramref name="i"/> was just drawn: into the base (<paramref name="based"/>) or whole.
    /// </summary>
    public void Drawn(int i, bool based) => _based[i] = based;

    /// <summary>
    /// Cascade <paramref name="i"/>'s movers are all drawn as this frame's.
    /// </summary>
    public void KeepAll(int i)
    {
        _drawn[i].Clear();
        _drawn[i].AddRange(_spheres);
        _turned[i].Clear();
        _turned[i].AddRange(_turns);
    }

    /// <summary>
    /// Counts a patch of <paramref name="area"/> for the log's line.
    /// </summary>
    public void CountPatch(PixelRect area)
    {
        Patches++;
        Texels += (long)area.Width * area.Height;
    }

    /// <summary>
    /// Frees the base.
    /// </summary>
    public void Dispose() => Release();

    #endregion

    #region Moved area

    /// <summary>
    /// The rectangle of cascade <paramref name="c"/>'s layer (<paramref name="i"/>, <paramref name="atlasSize"/> texels a side) round the movers
    /// that moved over <see cref="MoverStep"/> of a texel since they were last drawn into it and whose shadow the cascade shows
    /// (<see cref="Seen"/>, the sun towards <paramref name="toSun"/>), where they were and where they are (all of them once one came or went); null
    /// when none did inside the layer. Those movers count as drawn where they are now.
    /// </summary>
    public PixelRect? MovedArea(int i, in Matrix4x4 worldToClip, ShadowCascade c, Vector3 toSun, ShadowView view, Func<float, float, float> ground,
        int atlasSize)
    {
        float texel = (float)c.Texel;
        float sunUp = Math.Clamp(toSun.Y, 0.15f, 1f);
        var shadow = new ShadowReach(c, view.Eye, Vector3.Normalize(view.Forward), MathF.Sqrt(1 - sunUp * sunUp) / sunUp, ground);

        var drawn = _drawn[i];
        var turned = _turned[i];
        bool all = drawn.Count != _spheres.Count;
        float step = texel * MoverStep;
        PixelRect? area = null;
        for (int k = 0; k < drawn.Count; k++)
        {
            if (!all && !Moved(drawn[k], turned[k], _spheres[k], _turns[k], step)) continue;
            if (!all && !Seen(shadow, _spheres[k]) && !Seen(shadow, drawn[k])) continue;

            area = Join(area, Rect(worldToClip, texel, drawn[k], atlasSize));
            if (all) continue;

            area = Join(area, Rect(worldToClip, texel, _spheres[k], atlasSize));
            drawn[k] = _spheres[k];
            turned[k] = _turns[k];
        }

        if (!all) return area;

        foreach (var s in _spheres) area = Join(area, Rect(worldToClip, texel, s, atlasSize));
        KeepAll(i);
        return area;
    }

    /// <summary>
    /// What <see cref="Seen"/> needs of a cascade: its view depths, the camera, the sun's run over its rise (<c>Cot</c>) and the ground.
    /// </summary>
    readonly record struct ShadowReach(ShadowCascade Cascade, Vector3 Eye, Vector3 Forward, float Cot, Func<float, float, float> Ground);

    /// <summary>
    /// Whether the shadow of a mover at <paramref name="s"/> can fall where the cascade is read: on a receiver at one of the view depths it
    /// serves. The shadow reaches from the mover to the ground under it, the sun's run over its rise times as far along the ground as the mover is
    /// high and stands above it. A cascade is not drawn again for a mover whose shadow only a nearer or a farther one shows.
    /// </summary>
    static bool Seen(in ShadowReach r, Vector4 s)
    {
        float depth = Vector3.Dot(new Vector3(s.X, s.Y, s.Z) - r.Eye, r.Forward);
        float above = MathF.Max(s.Y - s.W - r.Ground(s.X, s.Z), 0);
        float reach = s.W + (2 * s.W + above) * r.Cot;
        return depth + reach >= r.Cascade.NearDepth && depth - reach <= r.Cascade.FarDepth;
    }

    /// <summary>
    /// Whether a mover drawn as <paramref name="was"/> (its turning point at <paramref name="wasTurn"/>) went or turned over
    /// <paramref name="step"/>, or changed size by it.
    /// </summary>
    static bool Moved(Vector4 was, Vector3 wasTurn, Vector4 now, Vector3 nowTurn, float step) =>
        Vector3.DistanceSquared(new Vector3(was.X, was.Y, was.Z), new Vector3(now.X, now.Y, now.Z)) > step * step
        || Vector3.DistanceSquared(wasTurn, nowTurn) > step * step
        || MathF.Abs(was.W - now.W) > step;

    /// <summary>
    /// The square of a cascade's layer a mover's sphere may be drawn over, a texel or two wider all round and cut to the layer; null outside
    /// it. The layer's rows run with the light's y where a target's row 0 is at the bottom, and against it where it is at the top.
    /// </summary>
    PixelRect? Rect(in Matrix4x4 worldToClip, float texel, Vector4 s, int atlasSize)
    {
        var clip = Vector4.Transform(new Vector4(s.X, s.Y, s.Z, 1), worldToClip);
        float r = s.W / texel + 3;
        float x = (clip.X * 0.5f + 0.5f) * atlasSize;
        float y = (clip.Y * 0.5f + 0.5f) * atlasSize;
        if (!gpu.RenderTargetsBottomUp) y = atlasSize - y;

        int x0 = Math.Max((int)MathF.Floor(x - r), 0);
        int y0 = Math.Max((int)MathF.Floor(y - r), 0);
        int x1 = Math.Min((int)MathF.Ceiling(x + r), atlasSize);
        int y1 = Math.Min((int)MathF.Ceiling(y + r), atlasSize);
        return x1 > x0 && y1 > y0 ? new PixelRect(x0, y0, (uint)(x1 - x0), (uint)(y1 - y0)) : null;
    }

    /// <summary>
    /// The rectangle round both (either may be none).
    /// </summary>
    static PixelRect? Join(PixelRect? a, PixelRect? b)
    {
        if (a is not { } p) return b;
        if (b is not { } q) return a;

        int x0 = Math.Min(p.X, q.X);
        int y0 = Math.Min(p.Y, q.Y);
        int x1 = Math.Max(p.X + (int)p.Width, q.X + (int)q.Width);
        int y1 = Math.Max(p.Y + (int)p.Height, q.Y + (int)q.Height);
        return new PixelRect(x0, y0, (uint)(x1 - x0), (uint)(y1 - y0));
    }

    /// <summary>
    /// A cascade's cull planes (ShadowCascade.CullPlanes) drawn in to <paramref name="area"/> of its layer (<paramref name="atlasSize"/> texels a
    /// side): the rectangle's four sides and the cascade's far end.
    /// </summary>
    public Vector4[] AreaPlanes(in Matrix4x4 m, PixelRect area, int atlasSize)
    {
        float scale = 2f / atlasSize;
        float x0 = area.X * scale - 1;
        float x1 = (area.X + area.Width) * scale - 1;
        float y0 = area.Y * scale - 1;
        float y1 = (area.Y + area.Height) * scale - 1;
        if (!gpu.RenderTargetsBottomUp) (y0, y1) = (-y1, -y0);

        var c1 = new Vector4(m.M11, m.M21, m.M31, m.M41);
        var c2 = new Vector4(m.M12, m.M22, m.M32, m.M42);
        var c3 = new Vector4(m.M13, m.M23, m.M33, m.M43);
        var c4 = new Vector4(m.M14, m.M24, m.M34, m.M44);
        return [c1 - c4 * x0, c4 * x1 - c1, c2 - c4 * y0, c4 * y1 - c2, c4 - c3];
    }

    #endregion
}
