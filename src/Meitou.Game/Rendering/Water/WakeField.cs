using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Game.Rendering.Gpu;

namespace Meitou.Game.Rendering.Water;

/// <summary>
/// Foam laid on the Meitou water by a mod's bodies (docs/render-water.md "Laid foam"): a world-anchored window round the camera's target,
/// addressed toroidally as <see cref="WaterRipples"/> is, into which capsules of foam are stamped and where the foam then fades by itself. A
/// texel holds its foam times e^(t / <see cref="Life"/>), t the waves' clock since <see cref="_epoch"/>, so the water's shader gets the foam
/// of now by one multiplication and nothing runs over the field while it fades: a frame costs one small dispatch per stamp, and a pass over
/// the whole field only when the window moves or the values are brought back into a half float's range. Made at the first stamp; display only.
/// </summary>
sealed unsafe class WakeField : IDisposable
{
    #region Window

    /// <summary>
    /// The window's side in texels and the snap it moves by (texels).
    /// </summary>
    public const int Side = 1024, Snap = 64;

    /// <summary>
    /// A texel in world units (20 cm).
    /// </summary>
    public const float Texel = 2;

    /// <summary>
    /// How far from the window's centre the foam shows (units), and the distance it fades out over there.
    /// </summary>
    public const float Reach = (Side / 2 - Snap) * Texel, Fade = 60;

    /// <summary>
    /// The seconds of the waves' clock in which foam fades to 1/e.
    /// </summary>
    public const float Life = 8;

    /// <summary>
    /// After this long the stored values are brought back to a new epoch, and after this long without a stamp the field is empty.
    /// </summary>
    const float Rebase = 6 * Life, Quiet = 10 * Life;

    /// <summary>
    /// The stamps one frame takes.
    /// </summary>
    public const int MaxStamps = 64;

    /// <summary>
    /// The GPU context everything here is made in and recorded into.
    /// </summary>
    readonly IGpuContext _ctx;

    /// <summary>
    /// The compute program of <see cref="Kernel"/> and its pipeline.
    /// </summary>
    readonly GpuProgram _program;
    readonly GpuComputePipeline _pipeline;

    /// <summary>
    /// The field's values (a float a texel), and the same written out for the water's shaders.
    /// </summary>
    readonly DeviceBuffer _state;
    readonly GpuTexture _surface;

    /// <summary>
    /// The repeating linear sampler of <see cref="Surface"/>.
    /// </summary>
    readonly GpuSampler _sampler;

    /// <summary>
    /// The frame's stamps: xz of both ends, the radius and the strength.
    /// </summary>
    readonly (Vector2 A, Vector2 B, float Radius, float Strength)[] _stamps = new (Vector2, Vector2, float, float)[MaxStamps];
    int _count;

    /// <summary>
    /// The camera's target the window follows, as of the last stamp.
    /// </summary>
    Vector3 _focus;

    /// <summary>
    /// The window's first world texel (null before the first stamp).
    /// </summary>
    (int X, int Z)? _origin;

    /// <summary>
    /// The waves' clock (s) the stored values count from, and that of the last stamp.
    /// </summary>
    double _epoch, _last;

    /// <summary>
    /// Makes the kernel, the state and the field.
    /// </summary>
    public WakeField(IGpuContext ctx)
    {
        _ctx = ctx;
        _program = ctx.Shaders.Compute(Kernel, "water wake foam");
        _pipeline = ctx.Pipelines.Get(new ComputePipelineDesc(_program, "water wake foam"));
        _state = DeviceBuffer.Create(ctx, (ulong)Side * Side * 4, BufferUse.Storage | BufferUse.TransferDst, "water wake foam");

        var desc = new TextureDesc(InternalFormat.Rgba16F, Side, Side, Use: TextureUse.Sampled | TextureUse.Storage, Name: "water wake foam");
        using (var batch = ctx.Uploads.Begin())
        {
            _surface = batch.Create(desc);
        }

        _sampler = ctx.Samplers.Get(new SamplerDesc(TextureMinFilter.Linear, TextureMagFilter.Linear, false, TextureWrapMode.Repeat,
            TextureWrapMode.Repeat, TextureWrapMode.Repeat, false, DepthFunction.Always, false, false, 1, 0));
    }

    /// <summary>
    /// The field (r: the foam times e^(t / <see cref="Life"/>)), once written: before that it must not be read.
    /// </summary>
    public SampledTexture Surface => new(_sampler, _surface.View());

    /// <summary>
    /// Whether the field holds foam that still shows at <paramref name="seconds"/> of the waves' clock.
    /// </summary>
    public bool Ready(double seconds) => _origin is not null && seconds >= _last && seconds - _last < Quiet;

    /// <summary>
    /// The shader's window, as <see cref="WaterRipples.Window"/>: xy its centre (world), zw that centre's place in the image.
    /// </summary>
    public Vector4 Window
    {
        get
        {
            var (x, z) = _origin ?? (0, 0);
            double cx = (x + Side / 2.0) * Texel, cz = (z + Side / 2.0) * Texel, span = Side * (double)Texel;

            return new Vector4((float)cx, (float)cz, (float)(cx / span - Math.Floor(cx / span)), (float)(cz / span - Math.Floor(cz / span)));
        }
    }

    /// <summary>
    /// What the stored values are multiplied by for the foam at <paramref name="seconds"/> of the waves' clock.
    /// </summary>
    public float Decay(double seconds) => (float)Math.Exp(-(seconds - _epoch) / Life);

    #endregion

    #region Stamps

    /// <summary>
    /// Foam of <paramref name="strength"/> (0 to 1) laid this frame in the capsule from <paramref name="a"/> to <paramref name="b"/> (world; the
    /// heights are not used) of <paramref name="radius"/>, soft at its edge; the window follows <paramref name="focus"/> (the camera's target).
    /// False when not taken: the frame is full, or a value is not finite or absurd.
    /// </summary>
    public bool Add(Vector3 focus, Vector3 a, Vector3 b, float radius, float strength)
    {
        if (_count == MaxStamps || !(radius > 0) || !(strength > 0) || radius > Reach) return false;
        if (!float.IsFinite(a.X + a.Z + b.X + b.Z + radius + strength) || Vector3.DistanceSquared(a, b) > Reach * Reach) return false;

        _focus = focus;
        _stamps[_count++] = (new Vector2(a.X, a.Z), new Vector2(b.X, b.Z), radius, MathF.Min(strength, 1));
        return true;
    }

    /// <summary>
    /// The frame's stamps recorded into the pre-frame commands at <paramref name="seconds"/> of the waves' clock: the window moved to the focus
    /// (what it gained wiped; all of it after a jump, a long quiet or a clock gone back), the values rebased when due, then each stamp. Nothing
    /// without a stamp: the field stands and fades in the water's shader.
    /// </summary>
    internal void Record(double seconds)
    {
        if (_count == 0) return;

        var origin = (X: Snapped(_focus.X), Z: Snapped(_focus.Z));
        bool empty = _origin is null || !Ready(seconds);
        var previous = empty ? (origin.X + Side, origin.Z + Side) : _origin!.Value;
        float gain = 1;
        if (empty) _epoch = seconds;
        else if (seconds - _epoch > Rebase) (gain, _epoch) = (Decay(seconds), seconds);

        var cmd = _ctx.Frame.PreFrame;
        cmd.BeginLabel("water wake foam");
        cmd.Order();
        var push = new Push { OriginX = origin.X, OriginZ = origin.Z, PreviousX = previous.Item1, PreviousZ = previous.Item2, Gain = gain };
        if (previous != origin || gain != 1) Run(cmd, push with { Mode = 1 }, Side / 8, Side / 8);

        float now = Decay(seconds) is var decay && decay > 0 ? 1 / decay : 1;
        for (int i = 0; i < _count; i++) Stamp(cmd, push, _stamps[i], now);

        cmd.Barrier([new GpuDependency(Access.StorageWrite, Access.Sampled)]);
        cmd.EndLabel();
        (_origin, _last, _count) = (origin, seconds, 0);
    }

    /// <summary>
    /// One stamp's dispatch over the texels of its box that lie in the window; <paramref name="now"/> is e^(t / <see cref="Life"/>).
    /// </summary>
    void Stamp(IGpuCommandList cmd, in Push push, in (Vector2 A, Vector2 B, float Radius, float Strength) s, float now)
    {
        var low = Vector2.Min(s.A, s.B) - new Vector2(s.Radius);
        var high = Vector2.Max(s.A, s.B) + new Vector2(s.Radius);
        int x0 = Math.Max((int)MathF.Floor(low.X / Texel), push.OriginX), x1 = Math.Min((int)MathF.Floor(high.X / Texel), push.OriginX + Side - 1);
        int z0 = Math.Max((int)MathF.Floor(low.Y / Texel), push.OriginZ), z1 = Math.Min((int)MathF.Floor(high.Y / Texel), push.OriginZ + Side - 1);
        if (x1 < x0 || z1 < z0) return;

        var stamp = push with
        {
            Mode = 0,
            FirstX = x0,
            FirstZ = z0,
            A = new Vector4(s.A, s.Radius, s.Strength * now),
            B = new Vector4(s.B, x1 - x0 + 1, z1 - z0 + 1),
        };
        Run(cmd, stamp, (uint)(x1 - x0) / 8 + 1, (uint)(z1 - z0) / 8 + 1);
    }

    /// <summary>
    /// One dispatch of the kernel with <paramref name="push"/>, and the barrier before the next.
    /// </summary>
    void Run(IGpuCommandList cmd, in Push push, uint groupsX, uint groupsZ)
    {
        cmd.BindPipeline(_pipeline);
        Span<GpuBinding> b =
        [
            GpuBinding.Storage(0, new GpuBufferBinding(_state.Handle, 0, _state.Size)),
            GpuBinding.StorageImage(1, new SampledTexture(default, _surface.View())),
        ];
        cmd.BindProgramResources(_program, 0, b);
        cmd.PushConstants(_program, GpuStage.Compute, in push);
        cmd.Dispatch(groupsX, groupsZ, 1);
        cmd.Barrier([new GpuDependency(Access.StorageWrite, Access.StorageRead | Access.StorageWrite)]);
    }

    /// <summary>
    /// The window's first texel on one axis for a focus at <paramref name="world"/>: centred on it, snapped to <see cref="Snap"/>.
    /// </summary>
    static int Snapped(float world) => (int)MathF.Floor((world / Texel - Side / 2f) / Snap) * Snap;

    #endregion

    #region Kernel

    /// <summary>
    /// The kernel's push constants.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Push
    {
        /// <summary>
        /// The window's first world texel, now and before this frame.
        /// </summary>
        public int OriginX, OriginZ, PreviousX, PreviousZ;

        /// <summary>
        /// A stamp's first world texel, the kernel's mode, and what a whole pass multiplies the values by.
        /// </summary>
        public int FirstX, FirstZ, Mode;
        public float Gain;

        /// <summary>
        /// A stamp: xz of one end, the radius and the value to lay; xz of the other end and the texels of its box along x and z.
        /// </summary>
        public Vector4 A, B;
    }

    /// <summary>
    /// Modes: 0 a stamp over its box (the larger of the texel's value and the stamp's), 1 the whole field (the texels the window gained wiped,
    /// the others times the gain). Both write the texel out for the water's shaders.
    /// </summary>
    internal static readonly string Kernel = string.Create(System.Globalization.CultureInfo.InvariantCulture, $$"""
        #version 450
        layout(local_size_x = 8, local_size_y = 8) in;
        layout(std430, set = 0, binding = 0) buffer State { float state[]; };
        layout(set = 0, binding = 1, rgba16f) writeonly uniform image2D field;
        layout(push_constant) uniform Push { ivec2 origin; ivec2 previous; ivec2 first; int mode; float gain; vec4 a; vec4 b; } pc;

        const int S = {{Side}};
        const float Texel = {{Texel}};
        const float Most = 60000.0;   // a half float's range

        int wrap(int v) { return ((v % S) + S) % S; }
        // The world texel image texel i holds in the window starting at o.
        ivec2 worldOf(ivec2 i, ivec2 o) { return o + ivec2(wrap(i.x - o.x), wrap(i.y - o.y)); }
        float sane(float v) { return isnan(v) || isinf(v) ? 0.0 : clamp(v, 0.0, Most); }

        void put(ivec2 i, float v)
        {
            state[i.y * S + i.x] = v;
            imageStore(field, i, vec4(v, 0.0, 0.0, 0.0));
        }

        void main()
        {
            ivec2 g = ivec2(gl_GlobalInvocationID.xy);
            if (pc.mode == 1)
            {
                ivec2 w = worldOf(g, pc.origin);
                put(g, w != worldOf(g, pc.previous) ? 0.0 : sane(state[g.y * S + g.x] * pc.gain));
                return;
            }

            if (g.x >= int(pc.b.z) || g.y >= int(pc.b.w)) return;
            ivec2 w = pc.first + g;
            ivec2 i = ivec2(wrap(w.x), wrap(w.y));
            vec2 p = (vec2(w) + 0.5) * Texel, ab = pc.b.xy - pc.a.xy;
            float t = clamp(dot(p - pc.a.xy, ab) / max(dot(ab, ab), 1e-6), 0.0, 1.0);
            float d = length(p - pc.a.xy - ab * t), r = pc.a.z;
            float cover = 1.0 - smoothstep(r - max(1.5 * Texel, 0.5 * r), r, d);
            if (cover <= 0.0) return;
            put(i, sane(max(state[i.y * S + i.x], pc.a.w * cover)));
        }
        """);

    #endregion

    /// <summary>
    /// Frees the state, the field and the program.
    /// </summary>
    public void Dispose()
    {
        _state.Dispose();
        _surface.Dispose();
        _ctx.Shaders.Dispose(_program);
    }
}
