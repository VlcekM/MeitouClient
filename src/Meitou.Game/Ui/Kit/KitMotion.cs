namespace Meitou.Game.Ui.Kit;

/// <summary>
/// Frame-rate-independent UI animation smoother keyed by stable <see cref="ulong"/> widget IDs (zero string allocations per frame).
/// Drives button hover brightening (150 ms), medical/progress bar easing (220 ms) + damage trail flashes, drawer slide/opacity,
/// portrait hover/selection lift, and paused/combat alert pulses. With <see cref="Instant"/> (the No animations setting) every one of them lands at
/// once and pulses hold steady.
/// </summary>
internal sealed class KitMotion
{
    /// <summary>
    /// Hover brightening time constant (seconds).
    /// </summary>
    public const float HoverTau = 0.055f;

    /// <summary>
    /// Bar fill smoothing time constant (seconds).
    /// </summary>
    public const float BarTau = 0.080f;

    /// <summary>
    /// Drawer slide/opacity time constant (seconds).
    /// </summary>
    public const float DrawerTau = 0.065f;

    /// <summary>
    /// Damage trail decay time constant (seconds).
    /// </summary>
    public const float TrailTau = 0.260f;

    /// <summary>
    /// Active smoothed scalar values keyed by stable widget ID.
    /// </summary>
    readonly Dictionary<ulong, float> _values = new(128);

    /// <summary>
    /// Damage trail values (trailing high-water mark when a bar drops) keyed by bar ID.
    /// </summary>
    readonly Dictionary<ulong, float> _trails = new(32);

    /// <summary>
    /// Whether the bars drawn now take their figures at once (<see cref="SnapBars"/>).
    /// </summary>
    bool _snapBars;

    /// <summary>
    /// Whether animations land at once (Interface settings, No animations): eased values, bars and fades take their targets and pulses hold
    /// steady. The clock still runs for text cursors and timed tags. Set before each frame's <see cref="Step"/>.
    /// </summary>
    public bool Instant { get; set; }

    /// <summary>
    /// Accumulated animation clock in seconds (for pulses and glow oscillations).
    /// </summary>
    public float Time { get; private set; }

    /// <summary>
    /// Current frame delta time in seconds (clamped to avoid jumps after pauses or stalls).
    /// </summary>
    public float DeltaTime { get; private set; }

    /// <summary>
    /// Whether any smoothed value changed significantly this frame (signals that affected docks cannot replay static slices).
    /// </summary>
    public bool AnyActive { get; private set; }

    /// <summary>
    /// Advances the motion clock by <paramref name="dt"/> seconds.
    /// </summary>
    public void Step(float dt)
    {
        DeltaTime = Math.Clamp(dt, 0f, 0.1f);
        Time += DeltaTime;
        AnyActive = false;
    }

    /// <summary>
    /// Smoothly approaches <paramref name="target"/> using exponential damping <c>1 - exp(-dt / tau)</c>.
    /// </summary>
    public float Approach(ulong id, float target, float tau = HoverTau)
    {
        if (!_values.TryGetValue(id, out float cur))
        {
            _values[id] = target;
            return target;
        }

        if (MathF.Abs(target - cur) < 0.001f)
        {
            _values[id] = target;
            return target;
        }

        cur += (target - cur) * Smoothing(tau);
        _values[id] = cur;
        AnyActive = true;
        return cur;
    }

    /// <summary>
    /// Smooths a dropping bar fill fraction (<c>0..1</c>) and returns both the smoothed fill and a brief lagging damage trail; a rising one, as
    /// from healing, shows at once (#4227).
    /// </summary>
    public (float Fill, float Trail) BarWithTrail(ulong id, float target)
    {
        target = Math.Clamp(target, 0f, 1f);
        float fill = _values.TryGetValue(id, out float shown) && target > shown ? _values[id] = target : Bar(id, target);

        if (_snapBars || Instant || !_trails.TryGetValue(id, out float trail))
        {
            _trails[id] = target;
            return (fill, target);
        }

        if (target >= trail)
        {
            trail = target;
        }
        else
        {
            trail += (target - trail) * Smoothing(TrailTau);
            if (trail - target < 0.002f) trail = target;
            else AnyActive = true;
        }

        _trails[id] = trail;
        return (fill, MathF.Max(fill, trail));
    }

    /// <summary>
    /// Smooths a bar fill fraction as <see cref="Approach"/> does with <see cref="BarTau"/>, or takes it at once inside <see cref="SnapBars"/>.
    /// </summary>
    public float Bar(ulong id, float target) => _snapBars || Instant ? _values[id] = target : Approach(id, target, BarTau);

    /// <summary>
    /// The bars drawn inside the returned scope take their figures at once when <paramref name="fresh"/> (a character, building or outpost newly
    /// shown, <see cref="ShownSubject{T}"/>), rather than easing with a damage trail from what the same rows showed before (#2346). Hover
    /// glows, drawers and other eased values keep easing. A scope inside another keeps the outer one's choice.
    /// </summary>
    public SnapScope SnapBars(bool fresh)
    {
        bool outer = _snapBars;
        _snapBars = outer || fresh;
        return new SnapScope(this, outer);
    }

    /// <summary>
    /// Ends <see cref="SnapBars"/> when disposed, also when drawing throws; <paramref name="outer"/> is what held before it.
    /// </summary>
    public readonly ref struct SnapScope(KitMotion motion, bool outer)
    {
        /// <summary>
        /// Goes back to what held before: bars ease again outside every scope.
        /// </summary>
        public void Dispose() => motion._snapBars = outer;
    }

    /// <summary>
    /// The one way a dock tracks the subject its bars show (a character, a building, an outpost) for <see cref="SnapBars"/>: <see cref="Show"/>
    /// on every frame the dock shows it, cached replays included, and <see cref="Hide"/> on every frame it shows something else or nothing, so
    /// a subject shown again after a gap starts at its own figures too. Never key a subject's bars by the subject instead: one shown again would
    /// ease from figures gone stale.
    /// </summary>
    public struct ShownSubject<T>
    {
        /// <summary>
        /// The subject shown last, while <see cref="_shown"/>.
        /// </summary>
        T _last;

        /// <summary>
        /// Whether the dock showed <see cref="_last"/> on its last frame.
        /// </summary>
        bool _shown;

        /// <summary>
        /// Notes that the dock shows <paramref name="subject"/> this frame; true when it is newly shown.
        /// </summary>
        public bool Show(T subject)
        {
            bool fresh = !_shown || !EqualityComparer<T>.Default.Equals(_last, subject);
            _last = subject;
            _shown = true;
            return fresh;
        }

        /// <summary>
        /// Notes that the dock shows something else or nothing this frame.
        /// </summary>
        public void Hide() => _shown = false;
    }

    /// <summary>
    /// The share of the way to its target an eased value covers this frame with time constant <paramref name="tau"/> (1 with <see cref="Instant"/>).
    /// </summary>
    public float Smoothing(float tau) => Smoothing(DeltaTime, tau, Instant);

    /// <summary>
    /// The share of the way to its target an eased value covers in <paramref name="dt"/> seconds with time constant <paramref name="tau"/>:
    /// <c>1 - exp(-dt / tau)</c>, or all of it when <paramref name="instant"/>. The one easing rule of the Meitou UI and the settings window.
    /// </summary>
    public static float Smoothing(float dt, float tau, bool instant) => instant || tau <= 0.0001f ? 1f : 1f - MathF.Exp(-dt / tau);

    /// <summary>
    /// A transition's progress (<c>0..1</c>) advanced by this frame over <paramref name="duration"/> seconds, backwards for a negative one
    /// (<see cref="Advance(float, float, float, bool)"/>).
    /// </summary>
    public float Advance(float progress, float duration) => Advance(progress, DeltaTime, duration, Instant);

    /// <summary>
    /// A transition's progress (<c>0..1</c>, an open, slide or fade) advanced by <paramref name="dt"/> seconds over <paramref name="duration"/>
    /// seconds, backwards for a negative one; with <paramref name="instant"/> it lands at its end (1, or 0 backwards) at once.
    /// </summary>
    public static float Advance(float progress, float dt, float duration, bool instant)
    {
        if (instant) return duration > 0 ? 1f : 0f;

        return Math.Clamp(progress + dt / duration, 0f, 1f);
    }

    /// <summary>
    /// Returns a smooth <c>0..1</c> sine pulse at <paramref name="hz"/> cycles per second; a steady 1 with <see cref="Instant"/>.
    /// </summary>
    public float Pulse(float hz = 1.4f) => Instant ? 1f : 0.5f + 0.5f * MathF.Sin(Time * MathF.Tau * hz);

    /// <summary>
    /// Clears all tracked animation state (e.g. on save load or character switch).
    /// </summary>
    public void Reset()
    {
        _values.Clear();
        _trails.Clear();
        AnyActive = false;
    }

    /// <summary>
    /// Computes a deterministic 64-bit FNV-1a widget ID from a constant tag and optional integer index.
    /// </summary>
    public static ulong Id(uint scope, int index = 0, int sub = 0)
    {
        ulong h = 14695981039346656037UL;
        h = (h ^ scope) * 1099511628211UL;
        h = (h ^ (uint)index) * 1099511628211UL;
        h = (h ^ (uint)sub) * 1099511628211UL;
        return h;
    }

    /// <summary>
    /// Computes a deterministic 64-bit FNV-1a widget ID from a scope and string key.
    /// </summary>
    public static ulong Id(uint scope, string key)
    {
        ulong h = 14695981039346656037UL;
        h = (h ^ scope) * 1099511628211UL;
        for (int i = 0; i < key.Length; i++)
            h = (h ^ key[i]) * 1099511628211UL;
        return h;
    }
}
