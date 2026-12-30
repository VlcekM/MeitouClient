using Meitou.Data.Textures;

namespace Meitou.Game.Rendering.Frame;

/// <summary>
/// A <see cref="WorldTextureCache"/>'s replacements: resident images reloaded with more top levels (something came near), fewer (nothing near needs
/// them) or at a new texture quality, a few at a time, the old image drawn until the new one is in; and the counts of what it replaced.
/// </summary>
sealed class MipGovernor(WorldTextureCache cache)
{
    /// <summary>
    /// The <see cref="TextureQuality.Level"/> every resident image has been brought to (-1: not checked yet).
    /// </summary>
    int _requalifiedLevel = -1;

    /// <summary>
    /// Finer images requested this pass, ordered by visibility and missing levels. The queue retains its storage between frames.
    /// </summary>
    readonly PriorityQueue<(WorldTexture Texture, int Target), (bool Offscreen, int Deficit, float Need, uint Number)> _refines = new();

    /// <summary>
    /// Last <see cref="TextureFeedback.Generation"/> and <see cref="TextureFeedback.TrimGeneration"/> processed by <see cref="Rebalance"/>.
    /// </summary>
    int _seenFeedbackGen, _seenTrimGen;

    /// <summary>
    /// True after initial GPU feedback coverage completes until all initial GPU-to-GPU mip drops finish.
    /// </summary>
    bool _initialTrimPending;

    /// <summary>
    /// Safety headroom in mip levels required before GPU feedback drops a top mip (keeps trilinear mip 0 weight at zero).
    /// </summary>
    const double FeedbackCoarsenMargin = 0.65;

    /// <summary>
    /// Proactive headroom in mip levels below which GPU feedback requests a finer mip before approaching surfaces can magnify mip 0.
    /// </summary>
    const double FeedbackRefineMargin = 0.35;

    /// <summary>
    /// Smallest top-mip dimension kept when GPU feedback confirms a distant texture spans fewer texels on screen.
    /// </summary>
    const int FeedbackMinSize = 128;

    /// <summary>
    /// Images replaced by one with more levels (finer, as something came near).
    /// </summary>
    public int Refined { get; private set; }

    /// <summary>
    /// Images replaced by one with fewer levels (what nothing near needed).
    /// </summary>
    public int Coarsened { get; private set; }

    /// <summary>
    /// Resident textures waiting for a finer image (loading, uploading) while their old one is drawn.
    /// </summary>
    public int Refining { get; internal set; }

    /// <summary>
    /// Seconds a texture must have been finer than needed before it is replaced by a coarser image (no sooner: a camera that turns back would have it
    /// reloaded at once); the guard shortens the wait under pressure.
    /// </summary>
    public double CoarsenAfterSeconds { get; set; } = 10;

    /// <summary>
    /// Finer replacements loading at once (high enough that off-camera pre-warm refines land before entering the screen edge).
    /// </summary>
    public int MaxRefines { get; set; } = 12;

    /// <summary>
    /// Milliseconds a texture whose sharper image was refused waits before it asks again, so that others, which may still fit, get their turn
    /// (engine choice).
    /// </summary>
    const long RefusedWaitMs = 2000;

    /// <summary>
    /// Coarser replacements loading at once.
    /// </summary>
    public int MaxCoarsens { get; set; } = 2;

    /// <summary>
    /// What the resident images would hold without streaming's drops (each dropped level counted as four times the one below; an estimate, taken at
    /// <see cref="Rebalance"/>).
    /// </summary>
    public long UnstreamedBytes { get; private set; }

    /// <summary>
    /// Whether <paramref name="fb"/> has new completed readback data or a pending initial post-settle trim for <see cref="Rebalance"/>.
    /// </summary>
    internal bool NeedsFeedbackRebalance(TextureFeedback fb) =>
        _initialTrimPending || fb.Generation != _seenFeedbackGen || fb.TrimGeneration != _seenTrimGen;

    /// <summary>
    /// The texture quality moved (the Tab slider): resident images loaded at another level are loaded again at the new one, a few at a time
    /// (<see cref="MaxRefines"/> replacements at once), the old image drawn until the new one is in. Unloaded ones read the level when they load
    /// again. A sharper image is asked for as in <see cref="Refine"/>: a refusal only puts it off. Observed (a 1546 MB budget, the quality raised):
    /// with a refusal that begins a pressure, a file that never fitted began the next one every few seconds.
    /// </summary>
    internal void Requalify()
    {
        int level = TextureQuality.LevelOf(cache.Category);
        if (level == _requalifiedLevel) return;
        long now = Environment.TickCount64;
        int replacing = 0, refused = 0;
        foreach (var t in cache.Textures) if (t.Replacing) replacing++;
        bool done = true;
        foreach (var t in cache.Textures)
        {
            if (t.QualityLevel == level || t.State is WorldTexture.Residency.Missing or WorldTexture.Residency.Unloaded)
                continue;
            if (t.State != WorldTexture.Residency.Resident || t.Native is null || t.Replacing || t.Pending is not null || now < t.RefineAgainAt)
            {
                done = false;
                continue;
            }

            int drop = cache.QualityDrop(t, level);
            if (drop == t.QualityDrop || t.CannotDrop)
            {
                t.QualityLevel = level;   // this file drops as many levels at the new setting (an _HI or _LO name, an exempt group)
                continue;
            }
            bool sharper = drop < t.Dropped;   // than the image in memory: after a pressure that one is often smaller than its setting allows
            if (replacing + refused >= MaxRefines)
            {
                done = false;
                continue;
            }
            if (!cache.TryReplace(t, sharper))
            {
                done = false;
                if (sharper)
                {
                    refused++;
                    t.RefineAgainAt = now + RefusedWaitMs;
                }
                continue;
            }

            replacing++;
        }
        if (done) _requalifiedLevel = level;
    }

    /// <summary>
    /// Mip streaming: after <see cref="WorldTextureCache.CommitNeeds"/>, a resident texture whose image has more top levels dropped than it may now
    /// (something came near) is loaded again with fewer, and the old image drawn until the new one is in (<see cref="WorldTextureCache.BeginSwap"/>);
    /// one that is finer than it needs to be for <see cref="CoarsenAfterSeconds"/> (at once under the guard's pressure) is replaced by a coarser.
    /// Only the textures this has been told the need of are touched (<see cref="WorldTexture.KeepAllMips"/> never).
    /// </summary>
    public void Rebalance()
    {
        long now = Environment.TickCount64;
        bool pressure = cache.Guard?.Pressure ?? false;
        var fb = TakeFeedback();
        cache.Mips.Extra = pressure ? 1 : 0;
        cache.Mips.Compact = cache.CompactMips;
        var pass = new Pass(now, pressure, fb, fb is not null && _initialTrimPending, MaxCoarsens, CoarsenAfterSeconds);

        // replacements being loaded: finer ones are limited so they do not crowd out the other streaming work on the few worker threads
        foreach (var t in cache.Textures) if (t.Replacing) pass.Replacing++;

        long unstreamed = 0;
        foreach (var t in cache.Textures)
        {
            if (t.State != WorldTexture.Residency.Resident || t.Native is null) continue;

            unstreamed += t.Bytes << (2 * Math.Max(t.Dropped - t.QualityDrop, 0));
            RebalanceTexture(t, pass);
            t.FullQualityRequested = false;
        }

        while (pass.Replacing + pass.Refused < MaxRefines && _refines.TryDequeue(out var next, out _))
            Refine(next.Texture, next.Target, pass);

        _refines.Clear();

        if (pass.InitialTrim && pass.GpuCoarsened < pass.GpuCoarsenLimit) _initialTrimPending = false;
        UnstreamedBytes = unstreamed;
    }

    /// <summary>
    /// One <see cref="Rebalance"/> pass: its moment, the guard's pressure, the feedback in use, the coarsening wait and limits, and its counts.
    /// </summary>
    sealed class Pass(long now, bool pressure, TextureFeedback? feedback, bool initialTrim, int maxCoarsens, double coarsenAfterSeconds)
    {
        /// <summary>
        /// The pass's timestamp (<see cref="Environment.TickCount64"/>).
        /// </summary>
        public readonly long Now = now;

        /// <summary>
        /// The guard's pressure: no refining, faster and more coarsening.
        /// </summary>
        public readonly bool Pressure = pressure;

        /// <summary>
        /// The settled GPU feedback, or null to go by the CPU need alone.
        /// </summary>
        public readonly TextureFeedback? Feedback = feedback;

        /// <summary>
        /// The one-shot trim after the feedback first covers the screen: coarsening without the wait.
        /// </summary>
        public readonly bool InitialTrim = initialTrim;

        /// <summary>
        /// Milliseconds a texture must have been too fine before it is coarsened.
        /// </summary>
        public readonly double WaitMs = initialTrim ? 0 : pressure ? 500 : coarsenAfterSeconds * 1000;

        /// <summary>
        /// Replacements in flight up to which a coarser reload may start.
        /// </summary>
        public readonly int Coarsens = pressure ? Math.Max(maxCoarsens, 16) : maxCoarsens;

        /// <summary>
        /// GPU-to-GPU coarsenings this pass may make.
        /// </summary>
        public readonly int GpuCoarsenLimit = pressure ? 64 : 16;

        /// <summary>
        /// GPU-to-GPU coarsenings made so far.
        /// </summary>
        public int GpuCoarsened;

        /// <summary>
        /// Replacements in flight, counting the ones this pass started.
        /// </summary>
        public int Replacing;

        /// <summary>
        /// Sharper images the guard refused in this pass. Bound the number of reservation attempts per pass.
        /// </summary>
        public int Refused;
    }

    /// <summary>
    /// The settled feedback (null while there is none), noting a new generation and arming the initial trim when one has just settled.
    /// </summary>
    TextureFeedback? TakeFeedback()
    {
        if (cache.Feedback is not { Active: true } fb) return null;

        _seenFeedbackGen = fb.Generation;
        if (fb.TrimGeneration != _seenTrimGen)
        {
            _seenTrimGen = fb.TrimGeneration;
            _initialTrimPending = true;
        }

        return fb;
    }

    /// <summary>
    /// Brings resident <paramref name="t"/> towards its target levels: takes a shared image that has them, or starts a finer or coarser one.
    /// </summary>
    void RebalanceTexture(WorldTexture t, Pass pass)
    {
        if (t.Replacing || t.Pending is not null || t.KeepAllMips || t.CannotDrop || t.FileWidth == 0)
            return;

        // Lean loads and intermediate images still need refinement after sharing or swapping, even without a CPU footprint.
        if (!float.IsFinite(t.Need) && t.Dropped <= t.QualityDrop) return;

        int cpuTarget = Math.Max(float.IsFinite(t.Need) ? cache.Mips.Drop(t.FileWidth, t.FileHeight, t.Need) : 0, t.QualityDrop);
        bool useFeedback = !t.FullQualityRequested || pass.Pressure;
        bool visible = t.FullQualityRequested;
        int target = useFeedback && pass.Feedback is { } fb ? FeedbackTarget(t, fb, cpuTarget, out visible) : cpuTarget;
        if (t.Source?.Layout is { } dds) target = TextureQuality.StreamedDrop(dds, target);

        // Another cache holds the file at the target levels: taken (a coarser one after the same wait as a load), nothing loaded.
        bool ready = pass.InitialTrim || t.TooFineSince != 0 && pass.Now - t.TooFineSince >= pass.WaitMs;
        if ((target < t.Dropped || target > t.Dropped && ready)
            && cache.Shared(t, t.Need, exact: true, targetDrop: target) is { } shared)
        {
            cache.Adopt(t, shared);
            return;
        }

        if (target > t.Dropped)
        {
            Coarsen(t, target, ready, pass);
            return;
        }

        t.TooFineSince = 0;
        if (target == t.Dropped || pass.Pressure || pass.Now < t.RefineAgainAt) return;

        _refines.Enqueue((t, target), (!visible, target - t.Dropped, t.Need, t.Number));
    }

    /// <summary>
    /// If the requested image cannot fit, try each intermediate level while keeping the old image until its replacement lands.
    /// </summary>
    void Refine(WorldTexture t, int target, Pass pass)
    {
        for (int drop = target; drop < t.Dropped; drop++)
        {
            if (drop != target && cache.Shared(t, t.Need, exact: true, targetDrop: drop) is { } shared)
            {
                cache.Adopt(t, shared);
                return;
            }

            if (!cache.TryReplace(t, sharper: true, targetDrop: drop)) continue;

            Refined++;
            t.Refine = true;
            Refining++;

            pass.Replacing++;
            return;
        }

        pass.Refused++;
        t.RefineAgainAt = pass.Now + RefusedWaitMs;
    }

    /// <summary>
    /// Once <paramref name="t"/> has been too fine long enough (<paramref name="ready"/>), drops its top levels on the GPU, or else starts a
    /// coarser image within the replacement limit.
    /// </summary>
    void Coarsen(WorldTexture t, int target, bool ready, Pass pass)
    {
        if (t.TooFineSince == 0) t.TooFineSince = pass.Now;
        if (!ready) return;

        if (pass.GpuCoarsened < pass.GpuCoarsenLimit && cache.TryCoarsenGpu(t, target))
        {
            Coarsened++;
            pass.GpuCoarsened++;
            return;
        }

        if (pass.Replacing >= pass.Coarsens) return;
        if (!cache.TryReplace(t, sharper: false, targetDrop: target)) return;

        Coarsened++;
        pass.Replacing++;
    }

    /// <summary>
    /// Computes the target dropped mip count for <paramref name="t"/> from GPU visibility feedback <paramref name="fb"/>: visible textures track
    /// exact screen footprint with proactive refinement (<see cref="FeedbackRefineMargin"/>) and a hysteresis deadband; off-screen textures are
    /// capped at <see cref="MipStreaming.SpinSafeDrop"/> so an instant 180° camera whip never shows a low-res frame.
    /// </summary>
    int FeedbackTarget(WorldTexture t, TextureFeedback fb, int cpuTarget, out bool visible)
    {
        visible = false;
        if ((t.HasA && t.IndexA >= TextureFeedback.Slots) || (t.HasB && t.IndexB >= TextureFeedback.Slots)) return cpuTarget;

        uint raw = 0;
        if (t.HasA) raw = Math.Max(raw, fb.PeakOf(t.IndexA));
        if (t.HasB) raw = Math.Max(raw, fb.PeakOf(t.IndexB));

        int maxDrop = MaxDropTo(t.FileWidth, t.FileHeight, FeedbackMinSize);
        if (raw > 0 && t.Native is { } native)
        {
            visible = true;
            double minUvLod = 1.0 - raw / 15.0;
            int curSize = Math.Max(native.Desc.Width, native.Desc.Height);
            double effLod = minUvLod + Math.Log2(Math.Max(curSize, 1)) + cache.Mips.Bias;
            int delta = 0;
            if (effLod < FeedbackRefineMargin) delta = (int)Math.Floor(effLod - FeedbackRefineMargin);
            else if (effLod >= 1.0 + FeedbackCoarsenMargin) delta = (int)Math.Floor(effLod - FeedbackCoarsenMargin);
            return Math.Clamp(t.Dropped + delta + cache.Mips.Extra, t.QualityDrop, Math.Max(maxDrop, t.QualityDrop));
        }

        if (fb.Frames - t.FeedbackFrame < TextureFeedback.InitialTrimFrames) return t.Dropped;
        if (cache.Guard is { Pressure: true }) return Math.Max(Math.Max(cpuTarget, maxDrop), t.QualityDrop);
        int spinSafe = float.IsFinite(t.Need) ? cache.Mips.SpinSafeDrop(t.FileWidth, t.FileHeight, t.Need) : 0;
        return Math.Max(Math.Max(cpuTarget, spinSafe), t.QualityDrop);
    }

    /// <summary>
    /// Maximum top mip levels that can be dropped while keeping the smaller side of <paramref name="width"/>×<paramref name="height"/> at least
    /// <paramref name="minSize"/>.
    /// </summary>
    static int MaxDropTo(int width, int height, int minSize)
    {
        int n = Math.Min(width, height);
        int drop = 0;
        while ((n >> (drop + 1)) >= minSize) drop++;
        return drop;
    }
}
