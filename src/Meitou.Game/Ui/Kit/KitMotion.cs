namespace Meitou.Game.Ui.Kit;

/// <summary>
/// Frame-rate-independent UI animation smoother keyed by stable <see cref="ulong"/> widget IDs (zero string allocations per frame).
/// Drives button hover brightening (150 ms), medical/progress bar easing (220 ms) + damage trail flashes, drawer slide/opacity,
/// portrait hover/selection lift, and paused/combat alert pulses.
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

        float alpha = tau <= 0.0001f ? 1f : 1f - MathF.Exp(-DeltaTime / tau);
        cur += (target - cur) * alpha;
        _values[id] = cur;
        AnyActive = true;
        return cur;
    }

    /// <summary>
    /// Smooths a bar fill fraction (<c>0..1</c>) and returns both the smoothed fill and a brief lagging damage trail when the fill drops.
    /// </summary>
    public (float Fill, float Trail) BarWithTrail(ulong id, float target)
    {
        target = Math.Clamp(target, 0f, 1f);
        float fill = Bar(id, target);

        if (_snapBars || !_trails.TryGetValue(id, out float trail))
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
            float alpha = 1f - MathF.Exp(-DeltaTime / TrailTau);
            trail += (target - trail) * alpha;
            if (trail - target < 0.002f) trail = target;
            else AnyActive = true;
        }

        _trails[id] = trail;
        return (fill, MathF.Max(fill, trail));
    }

    /// <summary>
    /// Smooths a bar fill fraction as <see cref="Approach"/> does with <see cref="BarTau"/>, or takes it at once inside <see cref="SnapBars"/>.
    /// </summary>
    public float Bar(ulong id, float target) => _snapBars ? _values[id] = target : Approach(id, target, BarTau);

    /// <summary>
    /// The bars drawn inside the returned scope take their figures at once when <paramref name="fresh"/> (a character, building or outpost newly
    /// shown, <see cref="ShownSubject{T}"/>), rather than easing with a damage trail from what the same rows showed before (#2346). Hover
    /// glows, drawers and other eased values keep easing.
    /// </summary>
    public SnapScope SnapBars(bool fresh)
    {
        _snapBars = fresh;
        return new SnapScope(this);
    }

    /// <summary>
    /// Ends <see cref="SnapBars"/> when disposed, also when drawing throws.
    /// </summary>
    public readonly ref struct SnapScope(KitMotion motion)
    {
        /// <summary>
        /// Lets bars ease again.
        /// </summary>
        public void Dispose() => motion._snapBars = false;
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
    /// Returns a smooth <c>0..1</c> sine pulse at <paramref name="hz"/> cycles per second.
    /// </summary>
    public float Pulse(float hz = 1.4f) => 0.5f + 0.5f * MathF.Sin(Time * MathF.Tau * hz);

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
