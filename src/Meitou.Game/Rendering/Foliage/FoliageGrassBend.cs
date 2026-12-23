using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Water;

namespace Meitou.Game.Rendering.Foliage;

/// <summary>
/// The <c>grassbend</c> switch (docs/render-foliage.md "Interactive grass"): nearby characters and animals part and bend grass blades as they move
/// through them.
/// </summary>
public static class GrassBend
{
    /// <summary>
    /// Whether nearby characters and animals bend grass blades.
    /// </summary>
    public static bool Enabled { get; set; } = true;
}

/// <summary>
/// One body that parts grass: its world X/Z position, velocity wake direction (pre-scaled by wake weight), unit facing fallback for the dead centre,
/// outer bend radius in world units, and bend strength (0 to 1).
/// </summary>
public readonly record struct GrassBender(Vector2 Position, Vector2 Wake, Vector2 Facing, float Radius, float Strength);

/// <summary>
/// Interactive grass bending (docs/render-foliage.md "Interactive grass"): a world-anchored toroidal 2D vector field around the camera target,
/// updated by one compute dispatch in <see cref="GpuFrame.PreFrame"/> and sampled once per top vertex inside its reach by <see cref="FoliageShaders"/>.
/// Stores current bend in <c>.rg</c> and previous frame's bend in <c>.ba</c> so temporal upscalers get exact grass motion vectors with no extra fetch.
/// Both Vulkan and Metal run the same compute kernel and bindless lookup. Render thread only.
/// </summary>
public sealed unsafe class FoliageGrassBend : IDisposable
{
    #region Field constants and state

    /// <summary>
    /// Texels per side of the toroidal bend field.
    /// </summary>
    public const int Side = 256;

    /// <summary>
    /// Invocations per side of each compute workgroup (must divide <see cref="Side"/> and <see cref="Snap"/> so every tile maps to one contiguous
    /// world square with no toroidal wrap split).
    /// </summary>
    const int Group = 16;

    /// <summary>
    /// Window snap in texels (equal to <see cref="Group"/>).
    /// </summary>
    const int Snap = 16;

    /// <summary>
    /// Unsampled safety border in texels inside the window edge.
    /// </summary>
    const int EdgeMargin = 8;

    /// <summary>
    /// World units per texel (25 cm; covers a 640 x 640 unit = 64 m square).
    /// </summary>
    public const float Texel = 2.5f;

    /// <summary>
    /// Half-width in world units from the window centre over which grass samples the field (260 units = 26 m radius).
    /// </summary>
    public const float Reach = (Side / 2 - Snap - EdgeMargin) * Texel;

    /// <summary>
    /// Distance in world units over which bend smoothly fades to zero at the window edge.
    /// </summary>
    const float FadeBand = 20f;

    /// <summary>
    /// Maximum bodies processed per frame (one thread of the 16x16 workgroup tests one body in parallel).
    /// </summary>
    public const int MaxBenders = Group * Group;

    /// <summary>
    /// Exponential recovery rate per game second once a body leaves (1 / 2.2 ~ 0.45 s time constant).
    /// </summary>
    const float RecoveryRate = 2.2f;

    /// <summary>
    /// Exponential engage rate per game second when a body enters grass.
    /// </summary>
    const float EngageRate = 28f;

    /// <summary>
    /// Game seconds without any body after which the field has recovered to upright and stops dispatching.
    /// </summary>
    const float QuietSeconds = 3.0f;

    /// <summary>
    /// Game seconds after the last moving body during which blades are still visibly springing back for motion vectors.
    /// </summary>
    const float SettleSeconds = 2.2f;

    /// <summary>
    /// Maximum plausible body radius accepted (units); larger values are clamped.
    /// </summary>
    const float MaxRadius = 45f;

    /// <summary>
    /// Push constants for <see cref="Kernel"/> (32 bytes, std430).
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Push
    {
        /// <summary>
        /// Current toroidal window origin in world texel coordinates.
        /// </summary>
        public int OriginX, OriginZ;

        /// <summary>
        /// Previous frame's toroidal window origin in world texel coordinates.
        /// </summary>
        public int PrevX, PrevZ;

        /// <summary>
        /// Active benders in the storage buffer, and non-zero to wipe the whole field.
        /// </summary>
        public int Count, ClearAll;

        /// <summary>
        /// Game seconds elapsed since the previous update (0 while paused), and padding.
        /// </summary>
        public float Dt, Pad;
    }

    /// <summary>
    /// The GPU context the field and kernel belong to.
    /// </summary>
    readonly IGpuContext _ctx;

    /// <summary>
    /// The compute program and pipeline, created lazily on first use.
    /// </summary>
    (GpuProgram Program, GpuComputePipeline Pipeline)? _kernel;

    /// <summary>
    /// Persistent per-texel bend state (<see cref="Side"/> x <see cref="Side"/> packed <c>half2</c> = 256 KB), created lazily.
    /// </summary>
    DeviceBuffer? _state;

    /// <summary>
    /// Sampled toroidal <c>RGBA16F</c> bend texture (<c>.rg</c> current, <c>.ba</c> previous frame = 512 KB), created lazily.
    /// </summary>
    GpuTexture? _field;

    /// <summary>
    /// Repeating bilinear sampler for <see cref="_field"/>.
    /// </summary>
    GpuSampler _sampler;

    /// <summary>
    /// Current frame's packed benders (two <see cref="Vector4"/>s per body: position/radius/strength, then wake/facing).
    /// </summary>
    readonly Vector4[] _benders = new Vector4[MaxBenders * 2];

    /// <summary>
    /// Squared distance from focus for each queued bender, used to replace the farthest when overflowing <see cref="MaxBenders"/>.
    /// </summary>
    readonly float[] _benderDist2 = new float[MaxBenders];

    /// <summary>
    /// Number of benders queued for the next <see cref="Record"/>.
    /// </summary>
    int _count;

    /// <summary>
    /// Index of the farthest queued bender when <see cref="_count"/> reaches <see cref="MaxBenders"/>.
    /// </summary>
    int _farthestIndex;

    /// <summary>
    /// Squared distance of the farthest queued bender.
    /// </summary>
    float _farthestDist2;

    /// <summary>
    /// World focus the window centres on, set by <see cref="Begin"/>.
    /// </summary>
    Vector3 _focus;

    /// <summary>
    /// Whether <see cref="Begin"/> ran since the last <see cref="Record"/>.
    /// </summary>
    bool _focused;

    /// <summary>
    /// Whether any queued bender moved this frame.
    /// </summary>
    bool _anyMover;

    /// <summary>
    /// Current toroidal window origin in world texels; null before the first dispatch.
    /// </summary>
    (int X, int Z)? _origin;

    /// <summary>
    /// Last recorded game time in seconds (from <see cref="WorldGpu.GameHours"/>); null before the first frame.
    /// </summary>
    double? _lastGameSeconds;

    /// <summary>
    /// Game seconds since any bender was in the window.
    /// </summary>
    float _quiet = QuietSeconds;

    /// <summary>
    /// Remaining game seconds during which blades may still be moving/recovering for motion vectors.
    /// </summary>
    float _settling;

    /// <summary>
    /// Whether the field needs one zero-dt settle pass on the first paused frame so previous bend equals current bend.
    /// </summary>
    bool _needsPauseSettle;

    /// <summary>
    /// Whether <see cref="_field"/> holds active bend data for the current frame.
    /// </summary>
    bool _active;

    /// <summary>
    /// Published <c>uGrassBendWindow</c>: world centre (xy) and toroidal centre UV (zw).
    /// </summary>
    Vector4 _windowUniform;

    /// <summary>
    /// Published <c>uGrassBendParams</c>: half reach (x, 0 when off/idle), reciprocal span (y), reciprocal fade band (z).
    /// </summary>
    Vector4 _paramsUniform;

    /// <summary>
    /// True when the field stepped with moving/recovering blades this frame, so the grass motion pass covers the bend window.
    /// </summary>
    public bool Moving { get; private set; }

    /// <summary>
    /// Current world-space centre of the bend window (X, Z).
    /// </summary>
    public Vector2 Centre => new(_windowUniform.X, _windowUniform.Y);

    #endregion

    #region Lifetime and feeding

    /// <summary>
    /// Publishes <c>uGrassBendWindow</c>, <c>uGrassBendParams</c> and <c>uGrassBendMap</c> as frame globals; GPU buffers and shaders are created
    /// lazily on first active frame.
    /// </summary>
    public FoliageGrassBend(IGpuContext gpu)
    {
        _ctx = gpu;
        gpu.Globals.PublishUniform("uGrassBendWindow", () => _windowUniform);
        gpu.Globals.PublishUniform("uGrassBendParams", () => _paramsUniform);
        gpu.Globals.Publish("uGrassBendMap", () => _field is { } f ? new SampledTexture(_sampler, f.View()) : default);
    }

    /// <summary>
    /// Resets the bend field (e.g. on world reload or save load) so old bends never carry over.
    /// </summary>
    public void Clear()
    {
        _origin = null;
        _lastGameSeconds = null;
        _quiet = QuietSeconds;
        _settling = 0;
        _needsPauseSettle = false;
        _active = false;
        Moving = false;
        _windowUniform = default;
        _paramsUniform = default;
    }

    /// <summary>
    /// Starts collecting this frame's grass benders around <paramref name="centre"/> (the camera target).
    /// </summary>
    public void Begin(Vector3 centre)
    {
        _focus = centre;
        _focused = true;
        _count = 0;
        _anyMover = false;
        _farthestIndex = 0;
        _farthestDist2 = 0;
    }

    /// <summary>
    /// Adds one character or animal to this frame's bender list; when more than <see cref="MaxBenders"/> overlap the window, keeps the closest.
    /// </summary>
    public void Add(in GrassBender bender, bool moving)
    {
        if (!float.IsFinite(bender.Position.X) || !float.IsFinite(bender.Position.Y) || !float.IsFinite(bender.Radius)) return;

        float radius = Math.Clamp(bender.Radius, 1f, MaxRadius);
        float strength = Math.Clamp(bender.Strength, 0f, 1f);
        if (strength <= 0f) return;

        float dx = bender.Position.X - _focus.X;
        float dz = bender.Position.Y - _focus.Z;
        float dist2 = dx * dx + dz * dz;
        float limit = Reach + radius;
        if (dist2 > limit * limit) return;

        int slot;
        if (_count < MaxBenders)
        {
            slot = _count++;
            if (dist2 > _farthestDist2)
            {
                _farthestDist2 = dist2;
                _farthestIndex = slot;
            }
        }
        else if (dist2 < _farthestDist2)
        {
            slot = _farthestIndex;
        }
        else
        {
            return;
        }

        _benderDist2[slot] = dist2;
        _benders[slot * 2] = new Vector4(bender.Position.X, bender.Position.Y, radius, strength);
        _benders[slot * 2 + 1] = new Vector4(bender.Wake.X, bender.Wake.Y, bender.Facing.X, bender.Facing.Y);
        if (moving) _anyMover = true;

        if (_count == MaxBenders && slot == _farthestIndex) RecomputeFarthest();
    }

    /// <summary>
    /// Updates the toroidal bend field in <see cref="GpuFrame.PreFrame"/> before the scene draws. Does nothing (0 GPU cost) when disabled or quiet.
    /// </summary>
    public void Record(Vector3 focus, double gameHours)
    {
        double gameSeconds = gameHours * WaveSet.SecondsPerGameHour;
        float dt = _lastGameSeconds is { } last ? (float)Math.Clamp(gameSeconds - last, 0.0, 0.25) : 0f;
        _lastGameSeconds = gameSeconds;

        if (!GrassBend.Enabled)
        {
            DisablePublished();
            _focused = false;
            return;
        }

        if (!_focused)
        {
            _focus = focus;
            _count = 0;
            _anyMover = false;
        }
        _focused = false;

        var (ox, oz) = (Snapped(_focus.X), Snapped(_focus.Z));
        var previous = _origin;
        bool jump = previous is not { } was || Math.Abs(ox - was.X) >= Side || Math.Abs(oz - was.Z) >= Side;
        bool movedWindow = previous is null || previous.Value != (ox, oz);
        _origin = (ox, oz);

        if (_count > 0) _quiet = 0f;
        else if (dt > 0f) _quiet += dt;

        if (_anyMover || jump) _settling = SettleSeconds;
        else if (dt > 0f && _settling > 0f) _settling = MathF.Max(0f, _settling - dt);

        if (_quiet >= QuietSeconds && _count == 0)
        {
            DisablePublished();
            return;
        }

        if (dt <= 0f && _active && !movedWindow && !_needsPauseSettle)
        {
            Moving = false;
            return;
        }

        Dispatch(ox, oz, previous ?? (ox, oz), jump, dt);
        PublishWindow(ox, oz);
        _active = true;
        Moving = dt > 0f && (_anyMover || _settling > 0f);
        _needsPauseSettle = dt > 0f && Moving;
    }

    /// <summary>
    /// Frees the GPU texture, state buffer and compute shader.
    /// </summary>
    public void Dispose()
    {
        _field?.Dispose();
        _state?.Dispose();
        if (_kernel is { } k)
        {
            _ctx.Pipelines.Forget(k.Program);
            _ctx.Shaders.Dispose(k.Program);
        }
    }

    #endregion

    #region Dispatch and helpers

    /// <summary>
    /// Records one compute dispatch over the <see cref="Side"/> x <see cref="Side"/> toroidal field into <see cref="GpuFrame.PreFrame"/>.
    /// </summary>
    void Dispatch(int ox, int oz, (int X, int Z) prev, bool clearAll, float dt)
    {
        EnsureResources();
        int uploadCount = Math.Max(_count, 1);
        var benderBytes = MemoryMarshal.AsBytes(_benders.AsSpan(0, uploadCount * 2));
        var slice = _ctx.Frame.WriteConstants(benderBytes, 256);

        var push = new Push
        {
            OriginX = ox,
            OriginZ = oz,
            PrevX = prev.X,
            PrevZ = prev.Z,
            Count = _count,
            ClearAll = clearAll ? 1 : 0,
            Dt = dt,
            Pad = 0,
        };

        var (program, pipeline) = _kernel!.Value;
        Span<GpuBinding> bindings =
        [
            GpuBinding.Storage(0, new GpuBufferBinding(_state!.Handle, 0, _state.Size)),
            GpuBinding.Storage(1, new GpuBufferBinding(slice.Handle, slice.Offset, (ulong)benderBytes.Length)),
            GpuBinding.StorageImage(2, new SampledTexture(default, _field!.View())),
        ];

        var cmd = _ctx.Frame.PreFrame;
        cmd.BeginLabel("foliage grass bend");
        cmd.Order();
        cmd.BindPipeline(pipeline);
        cmd.BindProgramResources(program, 0, bindings);
        cmd.PushConstants(program, GpuStage.Compute, in push);
        cmd.Dispatch(Side / Group, Side / Group);
        cmd.Order();
        cmd.EndLabel();
    }

    /// <summary>
    /// Creates the compute pipeline, state buffer and toroidal bend texture on first active frame.
    /// </summary>
    void EnsureResources()
    {
        if (_kernel is not null) return;

        var program = _ctx.Shaders.Compute(Kernel, "foliage grass bend");
        var pipeline = _ctx.Pipelines.Get(new ComputePipelineDesc(program, "foliage grass bend"));
        _kernel = (program, pipeline);

        _state = DeviceBuffer.Create(_ctx, (ulong)Side * Side * 4, BufferUse.Storage | BufferUse.TransferDst, "foliage grass bend state");
        var desc = new TextureDesc(InternalFormat.Rgba16F, Side, Side, Use: TextureUse.Sampled | TextureUse.Storage, Name: "foliage grass bend");
        using (var batch = _ctx.Uploads.Begin())
        {
            _field = batch.Create(desc);
        }

        _sampler = _ctx.Samplers.Get(new SamplerDesc(TextureMinFilter.Linear, TextureMagFilter.Linear, false, TextureWrapMode.Repeat,
            TextureWrapMode.Repeat, TextureWrapMode.Repeat, false, DepthFunction.Always, false, false, 1, 0));
    }

    /// <summary>
    /// Computes the published world centre and toroidal centre UV in double precision so far-out coordinates never lose wrap precision.
    /// </summary>
    void PublishWindow(int ox, int oz)
    {
        double span = Side * (double)Texel;
        double cx = (ox + Side / 2.0) * Texel;
        double cz = (oz + Side / 2.0) * Texel;
        float u = (float)(cx / span - Math.Floor(cx / span));
        float v = (float)(cz / span - Math.Floor(cz / span));

        _windowUniform = new Vector4((float)cx, (float)cz, u, v);
        _paramsUniform = new Vector4(Reach, (float)(1.0 / span), 1f / FadeBand, 0f);
    }

    /// <summary>
    /// Marks the field inactive so grass vertex shaders skip sampling completely.
    /// </summary>
    void DisablePublished()
    {
        _active = false;
        Moving = false;
        _needsPauseSettle = false;
        _paramsUniform = default;
    }

    /// <summary>
    /// Scans the full bender array to refresh <see cref="_farthestIndex"/> and <see cref="_farthestDist2"/>.
    /// </summary>
    void RecomputeFarthest()
    {
        int best = 0;
        float maxD2 = _benderDist2[0];
        for (int i = 1; i < MaxBenders; i++)
        {
            if (_benderDist2[i] > maxD2)
            {
                maxD2 = _benderDist2[i];
                best = i;
            }
        }
        _farthestIndex = best;
        _farthestDist2 = maxD2;
    }

    /// <summary>
    /// Window origin along one axis in world texels, centred on <paramref name="world"/> and snapped to <see cref="Snap"/>.
    /// </summary>
    static int Snapped(float world) => (int)MathF.Floor((world / Texel - Side / 2f) / Snap) * Snap;

    #endregion

    #region Kernel

    /// <summary>
    /// Toroidal bend update kernel: each 16x16 workgroup cooperatively culls <c>benders</c> against its contiguous 40x40 world-unit tile into shared
    /// memory, wipes newly scrolled strips, damps the previous bend back toward upright, applies smooth radial + velocity-wake bending from nearby
    /// bodies, and writes <c>(currBend.xy, prevBend.xy)</c> to <c>field</c> for the grass vertex and motion shaders.
    /// </summary>
    internal static readonly string Kernel = string.Create(CultureInfo.InvariantCulture, $$"""
        #version 450
        layout(local_size_x = {{Group}}, local_size_y = {{Group}}) in;
        layout(std430, set = 0, binding = 0) buffer State { uint state[]; };
        layout(std430, set = 0, binding = 1) readonly buffer Benders { vec4 benders[]; };
        layout(set = 0, binding = 2, rgba16f) writeonly uniform image2D field;
        layout(push_constant) uniform Push { ivec2 origin; ivec2 previous; int count; int clearAll; float dt; float pad; } pc;

        const int S = {{Side}};
        const float Texel = {{Texel}};
        const float RecoveryRate = {{RecoveryRate}};
        const float EngageRate = {{EngageRate}};
        const uint MaxTileBenders = 64u;

        shared uint tileCount;
        shared uint tileList[64];

        int wrap(int v) { return ((v % S) + S) % S; }
        ivec2 worldOf(ivec2 i, ivec2 o) { return o + ivec2(wrap(i.x - o.x), wrap(i.y - o.y)); }

        void main()
        {
            ivec2 i = ivec2(gl_GlobalInvocationID.xy);
            ivec2 w = worldOf(i, pc.origin);
            ivec2 groupBase = ivec2(gl_WorkGroupID.xy) * {{Group}};
            ivec2 tileOrigin = worldOf(groupBase, pc.origin);
            vec2 tileMin = vec2(tileOrigin) * Texel;
            vec2 tileMax = vec2(tileOrigin + ivec2({{Group}})) * Texel;

            uint tid = gl_LocalInvocationIndex;
            if (tid == 0u) tileCount = 0u;
            barrier();

            if ((pc.dt > 0.0 || pc.clearAll != 0) && int(tid) < pc.count)
            {
                vec4 b0 = benders[tid * 2u];
                vec2 closest = clamp(b0.xy, tileMin, tileMax);
                vec2 diff = b0.xy - closest;
                if (dot(diff, diff) < b0.z * b0.z)
                {
                    uint slot = atomicAdd(tileCount, 1u);
                    if (slot < MaxTileBenders) tileList[slot] = tid;
                }
            }
            barrier();

            int idx = i.y * S + i.x;
            bool wiped = pc.clearAll != 0 || w != worldOf(i, pc.previous);
            vec2 oldBend = wiped ? vec2(0.0) : unpackHalf2x16(state[idx]);
            if (isnan(oldBend.x) || isnan(oldBend.y) || isinf(oldBend.x) || isinf(oldBend.y)) oldBend = vec2(0.0);

            vec2 bend = oldBend;
            vec2 prevBend = oldBend;
            if (pc.dt > 0.0 || pc.clearAll != 0)
            {
                vec2 push = vec2(0.0);
                uint n = min(tileCount, MaxTileBenders);
                vec2 p = (vec2(w) + 0.5) * Texel;
                for (uint k = 0u; k < n; k++)
                {
                    uint bi = tileList[k];
                    vec4 b0 = benders[bi * 2u];
                    vec4 b1 = benders[bi * 2u + 1u];
                    vec2 d = p - b0.xy;
                    float dist2 = dot(d, d);
                    float r = b0.z;
                    if (dist2 >= r * r) continue;
                    float dist = sqrt(dist2);
                    float t = 1.0 - dist / r;
                    float falloff = t * t * (3.0 - 2.0 * t);
                    vec2 dir = dist > 0.25 ? d / dist : b1.zw;
                    vec2 biased = dir + b1.xy;
                    float bLen = length(biased);
                    if (bLen > 1e-4) dir = biased / bLen;
                    push += dir * (falloff * b0.w);
                }

                float pushMag = length(push);
                if (pushMag > 1.0)
                {
                    push /= pushMag;
                    pushMag = 1.0;
                }

                if (pc.dt > 0.0)
                {
                    vec2 decayed = oldBend * exp(-pc.dt * RecoveryRate);
                    if (pushMag > 0.001)
                    {
                        float engage = 1.0 - exp(-pc.dt * EngageRate);
                        float dMag = length(decayed);
                        vec2 mixed = mix(decayed, push, engage);
                        float targetMag = max(dMag, mix(dMag, pushMag, engage));
                        float mMag = length(mixed);
                        bend = mMag > 1e-4 ? mixed * (targetMag / mMag) : push * engage;
                    }
                    else
                    {
                        bend = decayed;
                    }
                }
                else
                {
                    bend = push;
                    prevBend = push;
                }
            }

            state[idx] = packHalf2x16(bend);
            imageStore(field, i, vec4(bend, prevBend));
        }
        """);

    #endregion
}
