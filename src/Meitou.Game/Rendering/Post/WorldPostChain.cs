using System.Numerics;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Particles;
using Meitou.Game.Rendering.Sky;

namespace Meitou.Game.Rendering.Post;

/// <summary>
/// What <see cref="IWorldPostChain.ObjectMotion"/> gets: the scene's depth sampler (<see cref="DepthConvention"/>), its planes, the jitter in NDC,
/// and the render height over twice the tangent of half the field of view (pixels per unit at distance 1; 0: unknown).
/// </summary>
public readonly record struct MotionTargets(SampledTexture Depth, Vector2 Planes, Vector2 JitterNdc, float FocalPixels = 0);

/// <summary>
/// The frame's post chain as the shared world draw sees it. <see cref="PostProcess"/> is the Vulkan implementation; a backend whose post chain is a
/// smaller seam slice (Metal's <c>PostComposite</c> + <c>PostTaa</c>) implements the same surface, so
/// <see cref="WorldFrame.Draw"/> owns the frame instead of each host keeping a copy of its flow.
/// </summary>
interface IWorldPostChain
{
    /// <summary>
    /// The context the chain records through (the scene host's backend).
    /// </summary>
    IGpuContext Context { get; }

    /// <summary>
    /// The post options this chain reads (tone map, SSAO, shafts, particles, upscaler).
    /// </summary>
    PostOptions Options { get; }

    /// <summary>
    /// The finished picture target (set by the host before <see cref="End"/>).
    /// </summary>
    GpuTexture? Target { get; set; }

    /// <summary>
    /// The scene colour and depth targets the host pass draws into.
    /// </summary>
    PassTargets SceneTargets { get; }

    /// <summary>
    /// The scene targets for the full-size particle pass. GI's albedo target is not needed after its resolve; backends that made the scene pipeline
    /// without that extra attachment return the pair without it.
    /// </summary>
    PassTargets SceneTargetsForParticles { get; }

    /// <summary>
    /// The scene's colour target at the render size.
    /// </summary>
    GpuTexture SceneColour { get; }

    /// <summary>
    /// The scene's depth target at the render size.
    /// </summary>
    GpuTexture SceneDepth { get; }

    /// <summary>
    /// Makes this frame's targets for the terrain's resolved colour (the relief pass's when <paramref name="relief"/>, else frees them) before the
    /// scene's pass opens: a target made anew records its aliasing barrier on the frame's commands, which may not go inside a rendering.
    /// </summary>
    void MakeTerrainResolveTargets(bool relief);

    /// <summary>
    /// This frame's targets for the terrain's resolved colour (docs/render-terrain.md "Resolved colour", "Relief pass"): the prepass's, the colour
    /// pass's, the relief pass's when <paramref name="relief"/> (else null) and the bindless indices the colour pass reads. False: the terrain draws its
    /// colour over its patches.
    /// </summary>
    bool TerrainResolveTargets(bool relief, out PassTargets prepass, out PassTargets colour, out PassTargets? reliefTargets,
        out TerrainResolveIndices inputs);

    /// <summary>
    /// The scene render size after the upscaler's render scale, and the jitter the scene projection uses this frame.
    /// </summary>
    int RenderWidth { get; }
    /// <summary>
    /// See <see cref="RenderWidth"/>.
    /// </summary>
    int RenderHeight { get; }
    /// <summary>
    /// See <see cref="RenderWidth"/>.
    /// </summary>
    Vector2 JitterPixels { get; }

    /// <summary>
    /// Whether frames are jittered and reconstructed over time (a temporal upscaler).
    /// </summary>
    bool Temporal { get; }

    /// <summary>
    /// Still frames snap adaptation and weather timers.
    /// </summary>
    bool InstantAdaptation { get; set; }

    /// <summary>
    /// The GI resolve divisor (0: off); a backend without GI ignores it.
    /// </summary>
    int GiResolve { get; set; }

    /// <summary>
    /// Whether the probes light the world: without them the scene targets serve the traced sun and lamps alone and the resolve does not run.
    /// </summary>
    bool GiShade { get; set; }

    /// <summary>
    /// This frame's sun is traced (set before <see cref="Begin"/>; needs <see cref="GiResolve"/>): the scene targets carry the sun term's target.
    /// </summary>
    bool TracedSun { get; set; }

    /// <summary>
    /// This frame's traced sun map lookup (<see cref="Shadows.ShadowPass.TracedSunMap"/>) once <c>TracedSunVolume</c> has run, else null.
    /// </summary>
    Shadows.ShadowPass.SunMapLookup? TracedSunMap { get; set; }

    /// <summary>
    /// <c>--debug-shadows 4</c>: the traced share and the rays' mask drawn over the scene.
    /// </summary>
    bool TracedDebug { get; set; }

    /// <summary>
    /// Whether the characters' gathered light runs this frame (docs/render-gi.md "Characters"): the characters mark themselves as its receivers and
    /// the traced scene holds them.
    /// </summary>
    bool CharacterOcclusionWanted { get; }

    /// <summary>
    /// The lit surfaces store their gloss for the reflections (docs/render-gi.md "Reflections"): the scene keeps the surface target even without
    /// <see cref="GiResolve"/>. Set before <see cref="Begin"/>.
    /// </summary>
    bool SsrSurfaces { get; set; }

    /// <summary>
    /// Whether a code mod's post pass reads the surfaces' normals this frame (docs/modding.md "Post passes"): the lit fragments then store
    /// theirs whatever else is on. A chain without the passes' normals never asks.
    /// </summary>
    bool SurfaceNormalsWanted => false;

    /// <summary>
    /// The sky's exposure band, read by the composite's exposure adaptation.
    /// </summary>
    (float Min, float Max)? AutoExposure { get; set; }

    /// <summary>
    /// Adaptive exposure (Meitou; docs/render-post.md "Adaptive exposure"): a mean under the band's minimum adapts to itself times Scale, no
    /// lower than Floor; Scale 0 keeps the game's band.
    /// </summary>
    (float Scale, float Floor) ShadeExposure { get; set; }

    /// <summary>
    /// The water plane the fog volumes and SSAO reconstruct against (null: no water).
    /// </summary>
    float? WaterHeight { get; set; }

    /// <summary>
    /// Whether the scene drew characters (the SSAO character mask).
    /// </summary>
    bool CharactersDrawn { get; set; }

    /// <summary>
    /// The game's heat haze this frame: its amount, animation hour and far clip.
    /// </summary>
    float HeatHazeAmount { get; set; }
    /// <summary>
    /// See <see cref="HeatHazeAmount"/>.
    /// </summary>
    double HeatHazeHours { get; set; }
    /// <summary>
    /// See <see cref="HeatHazeAmount"/>.
    /// </summary>
    float HeatHazeFarClip { get; set; }

    /// <summary>
    /// Moving geometry's own motion over the camera's (the grass and characters), called after the velocity pass with the motion target bound; null
    /// when nothing is hooked.
    /// </summary>
    Action<MotionTargets>? ObjectMotion { get; set; }

    /// <summary>
    /// Whether the chain draws big weather particles into low-resolution targets (Vulkan's Meitou path).
    /// </summary>
    bool LowResParticles { get; }

    /// <summary>
    /// The frame's particles, whose coverage feeds the temporal upscaler's reactive mask. Set before <see cref="End"/>.
    /// </summary>
    ParticleRenderer? Particles { get; set; }

    /// <summary>
    /// Begins a frame at the display size; the scene size comes from the chain's render scale.
    /// </summary>
    void Begin(int width, int height);

    /// <summary>
    /// The main camera, before <see cref="BeginScene"/>, for the exposure, fog volumes, shafts and reprojection.
    /// </summary>
    void SetCamera(Vector3 eye, Matrix4x4 view, float fieldOfView, float aspect, Vector3 eyeResidual = default);

    /// <summary>
    /// The scene's projection (<see cref="DepthConvention.Perspective"/>), called after <see cref="SetCamera"/>: sets
    /// <see cref="SceneTargets"/>, the planes and the reprojection.
    /// </summary>
    void BeginScene(float near, float far, float fieldOfView, float aspect);

    /// <summary>
    /// The scene targets with the previous frame's fog shading rate, where the backend has one.
    /// </summary>
    PassTargets WithShadingRate(PassTargets targets);

    /// <summary>
    /// The previous frame's depth pyramid for the foliage cull (default: none).
    /// </summary>
    OcclusionView OcclusionFor(Vector3 eye);

    /// <summary>
    /// Resolves the GI probes into the scene (no-op without GI).
    /// </summary>
    void RunGiResolve(bool early = false);

    /// <summary>
    /// Linear lighting's lamps added to the scene as light (<see cref="LinearLightPass.Merge"/>), once the GI resolve, the lamps' traced shadows and
    /// the characters' gathered light are on it; nothing while the lamps were not written apart (<see cref="Sky.LightModel.Apart"/>).
    /// </summary>
    void RunLinearLight();

    /// <summary>
    /// Composites the volumetric cloud layer in front of opaque geometry that reaches into or above the cloud slab (e.g. the Ashlands space
    /// elevator), before the light shafts and fog volumes.
    /// </summary>
    void RunCloudComposite(CloudVolume? clouds) { }

    /// <summary>
    /// Darkens the haze where the sun is shadowed along the view, before the fog volumes.
    /// </summary>
    void RunLightShafts(float darkening, float far, float groundY, float airByTime = 1);

    /// <summary>
    /// The placed fog volumes over the finished scene; <see cref="ApplySsao"/> draws them and the occlusion.
    /// </summary>
    void RunFogVolumes(bool volumes);

    /// <summary>
    /// Builds the next frame's fog shading rate from this frame's depth (no-op without the backend feature).
    /// </summary>
    void BuildShadingRate(Vector3 eye);

    /// <summary>
    /// Applies the pending fog volumes and the scene's SSAO before the particles.
    /// </summary>
    void ApplySsao();

    /// <summary>
    /// The render size in pixels of one world unit at distance 1; 0 disables the low-resolution particle split.
    /// </summary>
    float ParticlePixelsPerUnit(float projectionM22);

    /// <summary>
    /// The low-resolution particle pass's targets, prepared by <see cref="BeginParticlesLow"/>.
    /// </summary>
    PassTargets ParticleTargets(int divisor);

    /// <summary>
    /// The second draw of the same particles, tested against each block's farthest depth (null: a chain with one draw).
    /// </summary>
    PassTargets? ParticleTargetsFar(int divisor) => null;
    /// <summary>
    /// The second draw's depth for its soft fade, or null.
    /// </summary>
    ParticleRenderer.SoftDepth? SoftParticleDepthFar(int divisor) => null;

    /// <summary>
    /// Binds one low-resolution particle size's targets before its draws.
    /// </summary>
    void BeginParticlesLow(int divisor);

    /// <summary>
    /// Blends one low-resolution particle size over the scene (or keeps it for after the upscaler).
    /// </summary>
    void CompositeParticlesLow(int divisor);
    /// <summary>
    /// Whether the low-resolution particles are blended after the upscaler (their draws then unjittered); a chain without it blends them into the
    /// scene.
    /// </summary>
    bool ParticlesAfterUpscale => false;
    /// <summary>
    /// Whether the chain draws the particles' streaks (sparks, rain, bolt tracers) over its upscaler's output
    /// (<see cref="ParticleRenderer.StreaksAfterUpscale"/>); a chain without it draws them in the scene.
    /// </summary>
    bool StreaksAfterUpscale => false;
    /// <summary>
    /// This frame's volumetric clouds for the motion vectors (null: none; a chain without the pass keeps the sky's motion).
    /// </summary>
    void SetCloudMotion(CloudMotion? clouds) { }
    /// <summary>
    /// The Meitou fog's soft fade: the scene's depth copied for the full-size particles (nothing where the chain has no copy).
    /// </summary>
    void PrepareSoftParticleDepth() { }
    /// <summary>
    /// The scene's depth for one particle size's soft fade, or null (Faithful, or a chain without it: the sprites stay hard-edged).
    /// </summary>
    ParticleRenderer.SoftDepth? SoftParticleDepth(int divisor) => null;
    /// <summary>
    /// Stamps the end of the low-resolution particles' own draws.
    /// </summary>
    void MarkParticleDraws();

    /// <summary>
    /// Stamps the end of the particles drawn after the fog volumes.
    /// </summary>
    void MarkParticles();

    /// <summary>
    /// Forgets the temporal passes' history (upscaler, shafts, previous camera): the next frame starts afresh.
    /// </summary>
    void ResetHistory() { }

    /// <summary>
    /// Runs the chain's remaining passes into <see cref="Target"/>.
    /// </summary>
    void End();
}