using Meitou.Data.Ogre;
using Meitou.Data.Textures;

namespace Meitou.Game.Rendering.Frame;

/// <summary>
/// A <see cref="WorldTextureCache"/>'s replacements: resident images reloaded with more top levels (something came near), fewer (nothing near needs
/// them) or at a new texture quality, a few at a time, the old image drawn until the new one is in; and the counts of what it replaced.
/// </summary>
sealed class MipGovernor(WorldTextureCache cache, AssetLocator assets)
{
    /// <summary>
    /// The <see cref="TextureQuality.Level"/> every resident image has been brought to (-1: not checked yet).
    /// </summary>
    int _requalifiedLevel = -1;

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
    /// Whether <paramref name="fb"/> has new completed readback data or a pending initial post-settle trim for <see cref="Rebalance"/>.
    /// </summary>
    internal bool NeedsFeedbackRebalance(TextureFeedback fb) =>
        _initialTrimPending || fb.Generation != _seenFeedbackGen || fb.TrimGeneration != _seenTrimGen;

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
    /// Coarser replacements loading at once.
    /// </summary>
    public int MaxCoarsens { get; set; } = 2;

    /// <summary>
    /// What the resident images would hold without streaming's drops (each dropped level counted as four times the one below; an estimate, taken at
    /// <see cref="Rebalance"/>).
    /// </summary>
    public long UnstreamedBytes { get; private set; }

    /// <summary>
    /// The texture quality moved (the Tab slider): resident images loaded at another level are loaded again at the new one, a few at a time
    /// (<see cref="MaxRefines"/> replacements at once), the old image drawn until the new one is in. Unloaded ones read the level when they load
    /// again.
    /// </summary>
    internal void Requalify()
    {
        int level = TextureQuality.LevelOf(cache.Category);
        if (level == _requalifiedLevel) return;
        int replacing = 0;
        foreach (var t in cache.Textures) if (t.Replacing) replacing++;
        bool done = true;
        foreach (var t in cache.Textures)
        {
            if (t.QualityLevel == level || t.State is WorldTexture.Residency.Missing or WorldTexture.Residency.Unloaded)
                continue;
            if (t.State != WorldTexture.Residency.Resident || t.Native is null || t.Replacing || t.Pending is not null)
            {
                done = false;
                continue;
            }

            if (TextureQuality.LevelsToDrop(Path.GetFileName(t.Path!), assets.Configured.GroupOfFile(t.Path!),
                    level) == t.QualityDrop || t.CannotDrop)
            {
                t.QualityLevel = level;   // this file drops as many levels at the new setting (an _HI or _LO name, an exempt group)
                continue;
            }
            if (replacing >= MaxRefines || !cache.MayStart(t))
            {
                done = false;
                continue;
            }

            cache.Start(t, replacing: true);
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
        var fb = cache.Feedback is { Active: true } activeFb ? activeFb : null;
        if (fb is not null)
        {
            _seenFeedbackGen = fb.Generation;
            if (fb.TrimGeneration != _seenTrimGen)
            {
                _seenTrimGen = fb.TrimGeneration;
                _initialTrimPending = true;
            }
        }
        bool initialTrim = fb is not null && _initialTrimPending;
        cache.Mips.Extra = pressure ? 1 : 0;
        cache.Mips.Compact = cache.CompactMips;
        double waitMs = initialTrim ? 0 : pressure ? 500 : CoarsenAfterSeconds * 1000;
        int coarsens = pressure ? Math.Max(MaxCoarsens, 16) : MaxCoarsens;
        int gpuCoarsenLimit = pressure ? 64 : 16;
        int gpuCoarsened = 0;
        long unstreamed = 0;

        // replacements being loaded: finer ones are limited so they do not crowd out the other streaming work on the few worker threads
        int replacing = 0;
        foreach (var t in cache.Textures) if (t.Replacing) replacing++;
        foreach (var t in cache.Textures)
        {
            if (t.State != WorldTexture.Residency.Resident || t.Native is null) continue;
            unstreamed += t.Bytes << (2 * Math.Max(t.Dropped - t.QualityDrop, 0));
            if (t.Replacing || t.Pending is not null || t.KeepAllMips || t.CannotDrop || t.FileWidth == 0 || !float.IsFinite(t.Need) && !t.Lean)
                continue;
            // A lean image whose need is unknown is refined to the quality's levels.
            int cpuTarget = Math.Max(float.IsFinite(t.Need) ? cache.Mips.Drop(t.FileWidth, t.FileHeight, t.Need) : 0, t.QualityDrop);
            int target = fb is not null ? FeedbackTarget(t, fb, cpuTarget) : cpuTarget;

            // Another cache holds the file at the target levels: taken (a coarser one after the same wait as a load), nothing loaded.
            bool ready = initialTrim || t.TooFineSince != 0 && now - t.TooFineSince >= waitMs;
            if ((target < t.Dropped && !pressure || target > t.Dropped && ready)
                && cache.Shared(t, t.Need, exact: true, targetDrop: target) is { } shared)
            {
                cache.Adopt(t, shared);
                continue;
            }

            if (target < t.Dropped)
            {
                t.TooFineSince = 0;
                if (pressure || replacing >= MaxRefines || !cache.MayStart(t)) continue;

                Refined++;
                t.Refine = true;
                Refining++;
                cache.Start(t, replacing: true, targetDrop: target);
                replacing++;
            }
            else if (target > t.Dropped)
            {
                if (t.TooFineSince == 0) t.TooFineSince = now;
                if (!ready) continue;
                if (gpuCoarsened < gpuCoarsenLimit && cache.TryCoarsenGpu(t, target))
                {
                    Coarsened++;
                    gpuCoarsened++;
                    continue;
                }
                if (replacing >= coarsens) continue;
                Coarsened++;
                cache.Start(t, replacing: true, targetDrop: target);
                replacing++;
            }
            else t.TooFineSince = 0;
        }
        if (initialTrim && gpuCoarsened < gpuCoarsenLimit) _initialTrimPending = false;
        UnstreamedBytes = unstreamed;
    }

    /// <summary>
    /// Computes the target dropped mip count for <paramref name="t"/> from GPU visibility feedback <paramref name="fb"/>: visible textures track
    /// exact screen footprint with proactive refinement (<see cref="FeedbackRefineMargin"/>) and a hysteresis deadband; off-screen textures are
    /// capped at <see cref="MipStreaming.SpinSafeDrop"/> so an instant 180° camera whip never shows a low-res frame.
    /// </summary>
    int FeedbackTarget(WorldTexture t, TextureFeedback fb, int cpuTarget)
    {
        if ((t.HasA && t.IndexA >= TextureFeedback.Slots) || (t.HasB && t.IndexB >= TextureFeedback.Slots)) return cpuTarget;

        uint raw = 0;
        if (t.HasA) raw = Math.Max(raw, fb.PeakOf(t.IndexA));
        if (t.HasB) raw = Math.Max(raw, fb.PeakOf(t.IndexB));

        int maxDrop = MaxDropTo(t.FileWidth, t.FileHeight, FeedbackMinSize);
        if (raw > 0 && t.Native is { } native)
        {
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
