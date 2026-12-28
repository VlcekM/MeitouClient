using InternalFormat = Meitou.Game.Rendering.Gpu.InternalFormat;

using Meitou.Game.Rendering.Gpu;

namespace Meitou.Game.Rendering.Post;

/// <summary>
/// The targets of the terrain's resolved colour (docs/render-terrain.md "Resolved colour"; <c>TerrainRenderer.Resolve</c>): the patches' prepass
/// draws into the scene's depth and a target of its own that keeps, per pixel, what the colour needs besides the depth; the colour is then one pass
/// over the picture into the scene's colour targets.
/// </summary>
public sealed partial class PostProcess
{
    /// <summary>
    /// The prepass's own colour target at the render size.
    /// </summary>
    Target2D? _terrainResolve;

    /// <summary>
    /// The bindless registrations of <see cref="_terrainResolve"/> and of the scene's depth, and the textures they were made for.
    /// </summary>
    (GpuTexture? Texture, uint Index) _terrainResolveBound, _terrainDepthBound;

    /// <summary>
    /// The terrain's relief pass's two targets at the render size (TerrainRenderer.Resolve, docs/render-terrain.md "Relief pass"): RGBA16F, the moves
    /// in world units, the shade and the puddles' trough; null while the pass is not wanted.
    /// </summary>
    Target2D? _terrainReliefA, _terrainReliefB;

    /// <summary>
    /// The bindless registrations of <see cref="_terrainReliefA"/> and <see cref="_terrainReliefB"/>.
    /// </summary>
    (GpuTexture? Texture, uint Index) _terrainReliefABound, _terrainReliefBBound;

    /// <summary>
    /// The traced scene the ground side of the terrain-object blend is traced in this frame (<see cref="RunGroundSide"/>), or null for none: set before
    /// <see cref="IWorldPostChain.MakeTerrainResolveTargets"/>.
    /// </summary>
    internal Gi.GiScene? GroundSideScene { get; set; }

    /// <summary>
    /// The ground side's distances at the render size (R16F, world units; <see cref="Gi.GroundSidePass"/>), null while none is traced.
    /// </summary>
    Target2D? _groundSide;

    /// <summary>
    /// The bindless registration of <see cref="_groundSide"/>.
    /// </summary>
    (GpuTexture? Texture, uint Index) _groundSideBound;

    /// <summary>
    /// The ground side's trace, made when first used.
    /// </summary>
    Gi.GroundSidePass? _groundSidePass;

    /// <summary>
    /// The terrain's colour is resolved over the picture (default; <c>MEITOU_TERRAIN_RESOLVE=0</c>: the patches are drawn a second time for it, for
    /// comparing).
    /// </summary>
    public static bool TerrainResolve { get; set; } = Environment.GetEnvironmentVariable("MEITOU_TERRAIN_RESOLVE") != "0";

    /// <summary>
    /// Makes this frame's targets for the resolved colour before the scene's pass opens (and before the opaque scene's aliasing phase begins): a
    /// target made in <see cref="Sized"/> records its aliasing barrier on the frame's commands, which may not go inside a rendering;
    /// <see cref="IWorldPostChain.TerrainResolveTargets"/> then finds them made.
    /// </summary>
    void IWorldPostChain.MakeTerrainResolveTargets(bool relief)
    {
        if (!TerrainResolve || _sceneColour is null || _sceneDepth is null)
        {
            ReleaseGroundSide();
            return;
        }

        var resolveFormat = Terrain.GroundRelief.DisplaceActive ? InternalFormat.Rgba32F : InternalFormat.R32F;
        Sized(ref _terrainResolve, resolveFormat, "post terrain resolve");
        if (GroundSideWanted)
            Sized(ref _groundSide, (_width + 1) / 2, (_height + 1) / 2, InternalFormat.R16F, "post ground side", storage: true);
        else ReleaseGroundSide();

        if (!relief)
        {
            ReleaseReliefTargets();
            return;
        }

        Sized(ref _terrainReliefA, InternalFormat.Rgba16F, "post terrain relief a");
        Sized(ref _terrainReliefB, InternalFormat.Rgba16F, "post terrain relief b");
    }

    /// <summary>
    /// This frame's targets for the resolved colour (after <see cref="BeginScene"/>; made by <see cref="IWorldPostChain.MakeTerrainResolveTargets"/>):
    /// the prepass's (its own colour target, the scene's depth), the colour pass's (the scene's colour targets, no depth), the relief pass's when
    /// <paramref name="relief"/> (else null) and the bindless indices of what the colour pass reads (the relief's 0 without it). False: the terrain
    /// draws its colour over its patches.
    /// </summary>
    bool IWorldPostChain.TerrainResolveTargets(bool relief, out PassTargets prepass, out PassTargets colour, out PassTargets? reliefTargets,
        out TerrainResolveIndices inputs)
    {
        (prepass, colour, reliefTargets, inputs) = (null!, null!, null, default);
        if (!TerrainResolve || _sceneColour is not { } sceneColour || _sceneDepth is not { } sceneDepth) return false;

        bool depthOnly = !Terrain.GroundRelief.DisplaceActive;
        var held = Sized(ref _terrainResolve, depthOnly ? InternalFormat.R32F : InternalFormat.Rgba32F, "post terrain resolve");
        inputs = new TerrainResolveIndices(Bound(ref _terrainResolveBound, held), Bound(ref _terrainDepthBound, sceneDepth), 0, 0,
            DepthOnly: depthOnly);
        if (GroundSideWanted && _groundSide is { } groundSide) inputs = inputs with { GroundSide = Bound(ref _groundSideBound, groundSide) };
        prepass = PassTargets.Of(held.Texture, sceneDepth.Texture);
        colour = PassTargets.Of(sceneColour.Texture, null, GiAlbedoTarget, TracedTermTarget).WithLampLight(_linearLight?.Current);
        if (relief) reliefTargets = ReliefTargets(ref inputs);
        else ReleaseReliefTargets();

        return true;
    }

    /// <summary>
    /// The relief pass's targets (made at the render size when missing), their bindless indices put in <paramref name="inputs"/>.
    /// </summary>
    PassTargets ReliefTargets(ref TerrainResolveIndices inputs)
    {
        var a = Sized(ref _terrainReliefA, InternalFormat.Rgba16F, "post terrain relief a");
        var b = Sized(ref _terrainReliefB, InternalFormat.Rgba16F, "post terrain relief b");
        inputs = inputs with { ReliefA = Bound(ref _terrainReliefABound, a), ReliefB = Bound(ref _terrainReliefBBound, b) };

        return PassTargets.Of(a.Texture, null, b.Texture);
    }

    /// <summary>
    /// Frees the relief pass's targets and their registrations while the pass is not wanted (the parallax off, or the pass switched off).
    /// </summary>
    void ReleaseReliefTargets()
    {
        if (_terrainReliefA is null) return;

        foreach (var bound in new[] { _terrainReliefABound, _terrainReliefBBound })
            if (bound.Texture is not null) Gpu.Bindless.Free(BindlessKind.Texture2D, bound.Index);
        (_terrainReliefABound, _terrainReliefBBound) = (default, default);
        _terrainReliefA.Texture.Dispose();   // released after the frames in flight
        _terrainReliefB?.Texture.Dispose();
        (_terrainReliefA, _terrainReliefB) = (null, null);
    }

    /// <summary>
    /// Farthest distance from the eye at which the terrain resolve uses the ground side (parallax relief or ground trails), capped by
    /// <see cref="Gi.GroundSidePass.Far"/>; 0 when neither effect is active.
    /// </summary>
    static float GroundSideFar => MathF.Min(Gi.GroundSidePass.Far,
        MathF.Max(Terrain.GroundRelief.ParallaxActive ? Terrain.GroundRelief.ParallaxDistance : 0f,
            Terrain.TerrainTrails.Enabled ? Terrain.TerrainTrailRenderer.Reach : 0f));

    /// <summary>
    /// The ground side is traced this frame: a traced scene, an active relief/trail range, and a storage target for it.
    /// </summary>
    bool GroundSideWanted => GroundSideScene?.Top is not null && GroundSideFar > 0f && SupportsStorage(InternalFormat.R16F);

    /// <summary>
    /// Traces the ground side's distances (<see cref="Gi.GroundSidePass"/>) once the scene's depth holds everything nearer than the terrain, before the
    /// terrain's resolve reads them; outside the scene's pass.
    /// </summary>
    internal void RunGroundSide()
    {
        if (!GroundSideWanted || _groundSide is not { } output || _terrainResolve is not { } terrain || _sceneDepth is not { } depth) return;

        CloseSegment();
        var pass = _groundSidePass ??= new Gi.GroundSidePass(Gpu);
        pass.Run(GroundSideScene!, depth.Texture, terrain.Texture, output.Texture, _width, _height, output.Width, output.Height,
            GroundSideFar, SceneToEye, _eyeNow, depthOnly: terrain.Format == InternalFormat.R32F);
        CloseSegment();
    }

    /// <summary>
    /// Frees the ground side's target and its registration while none is traced.
    /// </summary>
    void ReleaseGroundSide()
    {
        if (_groundSide is null) return;

        if (_groundSideBound.Texture is not null) Gpu.Bindless.Free(BindlessKind.Texture2D, _groundSideBound.Index);
        _groundSideBound = default;
        _groundSide.Texture.Dispose();   // released after the frames in flight
        _groundSide = null;
    }

    /// <summary>
    /// <paramref name="target"/>, made anew in <paramref name="format"/> at the render size when missing or of another size; one of the opaque scene's
    /// transients. <paramref name="storage"/>: a compute pass writes it.
    /// </summary>
    Target2D Sized(ref Target2D? target, InternalFormat format, string name, bool storage = false) =>
        Sized(ref target, _width, _height, format, name, storage);

    /// <summary>
    /// <paramref name="target"/>, made anew in <paramref name="format"/> at <paramref name="width"/> x <paramref name="height"/> when missing or of
    /// another size; one of the opaque scene's transients. <paramref name="storage"/>: a compute pass writes it.
    /// </summary>
    Target2D Sized(ref Target2D? target, int width, int height, InternalFormat format, string name, bool storage = false)
    {
        if (target is not null && target.Width == width && target.Height == height && target.Format == format) return target;

        target?.Texture.Dispose();   // released after the frames in flight
        using var batch = Gpu.Uploads.Begin();
        target = Make(batch, width, height, format, TextureMinFilter.Nearest, name, storage: storage,
            transient: TransientLifetime.Single(TransientPhase.OpaqueScene));

        return target;
    }

    /// <summary>
    /// The bindless index of a target, registered again when the target was made anew.
    /// </summary>
    uint Bound(ref (GpuTexture? Texture, uint Index) bound, Target2D target)
    {
        if (bound.Texture == target.Texture) return bound.Index;
        if (bound.Texture is not null) Gpu.Bindless.Free(BindlessKind.Texture2D, bound.Index);

        var sampled = Sampled(target.Texture, TextureMinFilter.Nearest, TextureMagFilter.Nearest, TextureWrapMode.ClampToEdge, 1);
        bound = (target.Texture, Gpu.Bindless.Register(BindlessKind.Texture2D, sampled));

        return bound.Index;
    }
}

/// <summary>
/// The bindless indices the terrain's resolve reads (<see cref="IWorldPostChain.TerrainResolveTargets"/>): the prepass's target, the scene's depth, the
/// relief pass's two targets (0 without the pass) and the ground side's distances (0 without them; <see cref="PostProcess.RunGroundSide"/>).
/// </summary>
internal readonly record struct TerrainResolveIndices(uint G, uint Depth, uint ReliefA, uint ReliefB, uint GroundSide = 0,
    bool DepthOnly = false);
