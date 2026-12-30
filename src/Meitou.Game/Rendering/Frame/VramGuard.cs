using System.Diagnostics;
using System.Globalization;

namespace Meitou.Game.Rendering.Frame;

/// <summary>
/// Keeps the device-local memory in use under the driver's budget (VK_EXT_memory_budget) when the draw ranges ask for more than the card has.
/// Past that point the driver fails allocations or resets the device (a TDR): the world's streaming has no other limit than the ranges.
/// <list type="bullet">
/// <item>It samples the memory in use of the budget a few times a second (<see cref="Tick"/>). At <see cref="High"/> (90%) it enters
/// <see cref="Pressure"/>: <see cref="Streaming"/> goes false (no new zone layouts, grass pages, textures or mesh uploads are started, but for the
/// zones and meshes within <see cref="NearReach"/> of the camera), the caches evict what has been idle for a couple of seconds instead of a minute,
/// and <see cref="RangeScale"/> falls by about 12% every 0.75 s (down to <see cref="MinScale"/>) while the use stays high: every renderer multiplies
/// the ranges it draws and streams to by it. The farthest things leave first because the ranges they were in end first. A step waits while the
/// held use (<see cref="HeldFraction"/>) fell by <see cref="SheddingFall"/> since the last one (the evictions lag the cut by a couple of seconds)
/// or is under <see cref="Low"/> (evictions leave holes in our blocks, so the driver's figure that ends the pressure falls later), and the
/// steps stop after <see cref="FutileSteps"/> that did not take it <see cref="SheddingFall"/> under where they began (the rest is not held by
/// the ranges), until it grows by <see cref="RegrowRise"/>. Observed (#1429's save, 1080p, a 4000 MB budget): without these the ranges fell
/// to x0.15 within 10 s and stayed, the held use going from 85% to 82% only; with them they held at x0.53 at 85%. What can do without memory
/// gives it back before any range is cut (<see cref="YieldShare"/>: the traced grass shadows, so the grass drawn keeps its distance).</item>
/// <item>Pressure ends under <see cref="Low"/> (80%), or once nothing more comes back (<see cref="NothingMoreComesBack"/>); streaming resumes. The
/// ranges come back, 4% a second, while the use less the room free in our own blocks (<see cref="HeldFraction"/>: holes the evictions left, empty
/// blocks, spares; new allocations fill them before the driver's figure grows) has stayed under <see cref="Recover"/> (80%) for four seconds, up to a
/// step below the scale the pressure began at, and to 1 <see cref="CapSeconds"/> after it ended; meanwhile the caches keep their smaller marks and
/// the optional enlargements wait (<see cref="Active"/>). Measured on the driver's figure against 74%, with full marks and the enlargements going on,
/// a clamp stayed as long as watched (#1390).</item>
/// <item>Allocations that can be large call <see cref="Allows"/> first (a texture's image, a bigger scratch buffer or instance arena): it asks
/// for a fresh sample and refuses what would take the use past <see cref="Ceiling"/> (92%), counting what was reserved since the sample, and a
/// refusal puts the guard into pressure at once (not that of an enlargement the caller can do without, <see cref="AllowsGrowth"/>). Streaming
/// moves a gigabyte in a quarter of a second at its fastest, so the sampling alone would be too slow.</item>
/// <item>At the default settings the use is a third of an 11 GB card's budget: the guard never leaves its idle state there
/// (<see cref="RangeScale"/> 1 multiplies exactly, so pictures are unchanged).</item>
/// </list>
/// Render thread only except <see cref="FinishUpload"/>. Jobs may read the properties.
/// </summary>
public sealed class VramGuard
{
    /// <summary>
    /// The use fractions of the budget: pressure starts at <see cref="High"/> and ends under <see cref="Low"/>, the ranges return only under <see
    /// cref="Recover"/>, and <see cref="Allows"/> refuses past <see cref="Ceiling"/>.
    /// </summary>
    public const double High = 0.90, Low = 0.80, Recover = 0.80, Ceiling = 0.92;

    /// <summary>
    /// The most of the driver's budget the guard holds back for the other programs on the card (bytes), and the largest share of the budget that
    /// may be (<see cref="ReserveShare"/>). Observed on a 4 GB GTX 1650 (#745): allocations of 11 to 90 MB failed at 92% of the reported budget
    /// with 300 to 500 MB free; 384 MB held back ended them. Every fraction (<see cref="High"/>, <see cref="Ceiling"/>, ...) is of what is left.
    /// </summary>
    public const long ReserveBytes = 384L << 20;

    /// <summary>
    /// The largest share of the driver's budget <see cref="ReserveBytes"/> may take (a small budget keeps most of itself), and the smaller share
    /// below <see cref="SmallBudget"/>: on a 2 GB card an eighth put the guard into pressure all the time (short ranges, coarse buildings).
    /// </summary>
    public const long ReserveShare = 8, SmallReserveShare = 16;

    /// <summary>
    /// The reported budget under which <see cref="SmallReserveShare"/> applies: cards under 4 GB (a 4 GB card reports more, and keeps the
    /// reserve that ended the failures of #745).
    /// </summary>
    public const long SmallBudget = 3L << 30;

    /// <summary>
    /// Seconds between samples, between two steps down, and between two steps up; and the calm needed before the ranges return.
    /// </summary>
    public const double SampleSeconds = 0.25, StepDownSeconds = 0.75, StepUpSeconds = 1.0, CalmSeconds = 4.0;

    /// <summary>
    /// Seconds after a pressure ends before the ranges may climb past the step below the scale that pressure began at.
    /// </summary>
    public const double CapSeconds = 90;

    /// <summary>
    /// The newest a sample must be for <see cref="Allows"/> to use it.
    /// </summary>
    const double FreshSeconds = 0.02;

    /// <summary>
    /// The range factor's step down (about 12%), its step up (4%) and its floor.
    /// </summary>
    public const float StepDown = 0.88f, StepUp = 1.04f, MinScale = 0.15f;

    /// <summary>
    /// The fall of the held use (a fraction of the budget) since the last step down under which the next one waits: the shorter ranges are
    /// already being shed.
    /// </summary>
    public const double SheddingFall = 0.01;

    /// <summary>
    /// The driver's figure under which a pressure also ends when nothing more comes back (<see cref="NothingMoreComesBack"/>), and up to which
    /// drawn textures are made sharp (<see cref="AllowsSharper"/>). Engine choice: a little under <see cref="High"/>, so neither begins the next
    /// pressure. Observed on a 1550 MB budget: with 85% a pressure could last from one far jump to the next; with 88% it usually ended 25 to 33 s
    /// after a jump, once after 129 s (the figure had settled at 89.9%).
    /// </summary>
    public const double SettledHigh = 0.88;

    /// <summary>
    /// Optional cache growth leaves three percent of the usable budget for sharpening textures already on screen before reaching SettledHigh.
    /// </summary>
    internal const double GrowthCeiling = 0.85;

    /// <summary>
    /// Time before a refused grass store or terrain layer array can retry after a transient spike, in milliseconds.
    /// </summary>
    internal const long GrowthRetryMs = 10_000;

    /// <summary>
    /// Steps down in a row that may leave the held use where they began (the evictions lag a cut by a couple of seconds) before the guard stops
    /// stepping.
    /// </summary>
    public const int FutileSteps = 4;

    /// <summary>
    /// The rise of the held use (a fraction of the budget) over where the futile steps began after which the ranges are stepped down again.
    /// </summary>
    public const double RegrowRise = 0.05;

    /// <summary>
    /// How far round the camera zones are still laid out and object meshes still decoded under <see cref="Pressure"/> (world units): a card that
    /// never gets back under <see cref="Low"/> would otherwise never load the town the player stands in (#336). The range clamp's floor
    /// (<see cref="MinScale"/> of the default object distance) is about this.
    /// </summary>
    public const float NearReach = 3000;

    /// <summary>
    /// The most the per-frame scratch may take the use to (<see cref="Allows(ulong)"/> stops at <see cref="Ceiling"/>).
    /// </summary>
    public const double PriorityCeiling = 0.945;

    /// <summary>
    /// The least share a step down leaves the yielders before it takes the rest (<see cref="YieldShare"/>).
    /// </summary>
    public const float MinYieldShare = 0.125f;

    /// <summary>
    /// Seconds between two squeezes (a refused scratch asks for a shorter range every frame it is refused; this paces them).
    /// </summary>
    const double SqueezeSeconds = 0.05;

    /// <summary>
    /// Reads the device-local memory in use and the budget.
    /// </summary>
    readonly Func<(ulong Used, ulong Budget)> _sample;

    /// <summary>
    /// The time in seconds, monotonic.
    /// </summary>
    readonly Func<double> _clock;

    /// <summary>
    /// Where the one log line goes.
    /// </summary>
    readonly Action<string>? _log;

    /// <summary>
    /// When the last sample and the last range step were taken, and since when the use has stayed under <see cref="Recover"/> (seconds).
    /// </summary>
    double _lastSample = double.NegativeInfinity, _lastStep, _calmSince;

    /// <summary>
    /// The held use (<see cref="HeldFraction"/>) at the last step down, or at the last one that waited (negative infinity: none since the pressure began).
    /// </summary>
    double _heldAtStep = double.NegativeInfinity;

    /// <summary>
    /// Under pressure: the driver's figure from which the last fall is measured, and when it was taken (<see cref="NothingMoreComesBack"/>).
    /// </summary>
    double _settledAt = double.PositiveInfinity, _settledSince;

    /// <summary>
    /// The highest the driver's figure was since it last fell or was under the budget, and when that was (<see cref="NoteOver"/>).
    /// </summary>
    double _overAt, _overSince;

    /// <summary>
    /// The held use when the steps down that have not shed anything yet began.
    /// </summary>
    double _heldAtUnpaid;

    /// <summary>
    /// The steps down since <see cref="_heldAtUnpaid"/> that have not shed anything.
    /// </summary>
    int _unpaidSteps;

    /// <summary>
    /// Whether the guard is under pressure (<see cref="Pressure"/>); read from the job threads.
    /// </summary>
    volatile bool _pressure;

    /// <summary>
    /// The range factor (<see cref="RangeScale"/>).
    /// </summary>
    float _scale = 1f;

    /// <summary>
    /// The highest the ranges climb back to: a step below the scale the last pressure began at, until <see cref="CapSeconds"/> after it ended
    /// (then 1). Where the full ranges do not fit, climbing to 1 at once began the pressure again every minute or so (#1390).
    /// </summary>
    float _cap = 1f;

    /// <summary>
    /// When the last pressure ended (seconds).
    /// </summary>
    double _pressureEnded;

    /// <summary>
    /// Last sample's use and budget, and the bytes reserved since it including texture uploads still pending at that sample.
    /// </summary>
    long _used, _budget, _reserved;

    /// <summary>
    /// Granted image bytes across the streaming caches still awaiting allocation. Carried into the next sample exactly once.
    /// </summary>
    long _pendingUploads;

    /// <summary>
    /// The room free in the allocator's device-local blocks at the last sample (<see cref="Gpu.Core.GpuAllocator.Slack"/>; 0 without one).
    /// </summary>
    long _slack;

    /// <summary>
    /// The part of <see cref="_slack"/> lean textures fit into, and the room one fits into whatever slot size it needs
    /// (<see cref="Gpu.Core.GpuAllocator.SlotRoom"/>).
    /// </summary>
    long _leanRoom, _leanFits;

    /// <summary>
    /// Whether the one log line was written.
    /// </summary>
    bool _logged;

    /// <summary>
    /// When the last squeeze was (seconds).
    /// </summary>
    double _lastSqueeze = double.NegativeInfinity;

    /// <summary>
    /// The allocator's refused allocations as the last step saw them.
    /// </summary>
    int _seenFailures;

    /// <summary>
    /// The memory each <see cref="Yielder"/> holds now (bytes).
    /// </summary>
    readonly List<Func<long>> _yielders = [];

    /// <summary>
    /// A guard that samples the video memory with <paramref name="sample"/>, idle until the use runs high.
    /// </summary>
    /// <param name="sample">The device-local memory in use and the budget (<c>VulkanDevice.VideoMemory</c>).</param>
    /// <param name="clock">Seconds, monotonic (a stopwatch by default; tests drive it).</param>
    /// <param name="log">Where the one log line goes (the console by default).</param>
    public VramGuard(Func<(ulong Used, ulong Budget)> sample, Func<double>? clock = null, Action<string>? log = null)
    {
        this._sample = sample;
        var watch = Stopwatch.StartNew();
        this._clock = clock ?? (() => watch.Elapsed.TotalSeconds);
        this._log = log ?? Console.WriteLine;
    }

    /// <summary>
    /// The allocator made lean while under pressure (<see cref="Gpu.Core.GpuAllocator.Lean"/>): its empty blocks and spares, room kept to grow
    /// into, go back to the driver first, before anything drawn is evicted. Null: none (tests).
    /// </summary>
    public Gpu.Core.GpuAllocator? Allocator { get; init; }

    /// <summary>
    /// The factor every draw and streaming range is multiplied by (1: no clamp).
    /// </summary>
    public float RangeScale => _scale;

    /// <summary>
    /// The memory use is high: the caches evict what they can, and nothing new is started.
    /// </summary>
    public bool Pressure => _pressure;

    /// <summary>
    /// New zones, pages, textures and uploads may be started (false under <see cref="Pressure"/>).
    /// </summary>
    public bool Streaming => !_pressure;

    /// <summary>
    /// Whether what lies within <see cref="NearReach"/> may start loading: always, but under pressure only while the held use (<see
    /// cref="HeldFraction"/>) is under <see cref="PriorityCeiling"/> and the driver's figure under the budget (<see cref="BudgetBytes"/>, the reserve
    /// for the other programs already taken off): mesh uploads ask nothing else. Measured by the driver's figure against the ceiling, the holes a
    /// reload leaves in our blocks (300 to 380 MB) kept it at 94.6 to 96.1% with 88% held: nothing near was loaded to fill them, and the vegetation
    /// round the camera stayed away (#1440).
    /// </summary>
    public bool StreamsNear => !_pressure || HeldFraction < PriorityCeiling && Fraction < 1;

    /// <summary>
    /// Whether what lies within <see cref="NearReach"/> may load at all: where it may take memory from the driver (<see cref="StreamsNear"/>) and,
    /// with the driver's figure past the budget, into the room free in the memory held already (<see cref="FitsHeld"/>, asked for every buffer),
    /// once the figure has stopped falling for <see cref="CalmSeconds"/> (<see cref="NoteOver"/>; engine choice). Observed (a 1500 MB budget, a town
    /// reached at 108%): 80 MB free in the blocks of buffers, and only its walls were there for as long as watched. Without an allocator the room is
    /// not known: as <see cref="StreamsNear"/>.
    /// </summary>
    public bool LoadsNear => StreamsNear || Allocator is not null && HeldFraction < PriorityCeiling && _lastSample - _overSince >= CalmSeconds;

    /// <summary>
    /// Whether a buffer of <paramref name="bytes"/> made now takes nothing from the driver: it is carved from a block the allocator holds
    /// (<see cref="Gpu.Core.GpuAllocator.FitsInFreeSpace"/>).
    /// </summary>
    public bool FitsHeld(ulong bytes) => Allocator?.FitsInFreeSpace(bytes) ?? false;

    /// <summary>
    /// The last sample, as a fraction of the budget.
    /// </summary>
    public double Fraction => _budget == 0 ? 0 : (double)_used / _budget;

    /// <summary>
    /// The last sample less the room free in our own blocks, as a fraction of the budget: what the ranges' return (<see cref="Recover"/>) is
    /// measured by.
    /// </summary>
    public double HeldFraction => _budget == 0 ? 0 : (double)Math.Max(_used - _slack, 0) / _budget;

    /// <summary>
    /// The driver's device-local budget at the last sample less <see cref="ReserveBytes"/> (0 until one is taken, or when unknown).
    /// </summary>
    public long BudgetBytes => _budget;

    /// <summary>
    /// Bytes in use above <see cref="Low"/> of the budget while under pressure (what is to be shed), else 0.
    /// </summary>
    public long ExcessBytes => _pressure ? Math.Max(_used - (long)(Low * _budget), 0) : 0;

    /// <summary>
    /// Times the guard entered pressure, the lowest <see cref="RangeScale"/> it reached, and allocations <see cref="Allows"/> refused.
    /// </summary>
    public int Activations { get; private set; }

    /// <summary>
    /// The lowest <see cref="RangeScale"/> reached.
    /// </summary>
    public float LowestScale { get; private set; } = 1f;

    /// <summary>
    /// Allocations <see cref="Allows"/> refused.
    /// </summary>
    public int Refusals { get; private set; }

    /// <summary>
    /// The smallest and largest driver budgets sampled (0 before the first): the driver's budget shrinks while other programs hold video memory.
    /// </summary>
    public long LowestBudget { get; private set; }

    /// <summary>
    /// The largest driver budget sampled (0 before the first).
    /// </summary>
    public long HighestBudget { get; private set; }

    /// <summary>
    /// The share of their allowance the yielders keep (<see cref="Yielder"/>): a step down halves it, while they hold memory, before any range is
    /// cut, to 0 past <see cref="MinYieldShare"/>; it doubles back once the ranges are whole, on their calm and pace.
    /// </summary>
    public float YieldShare { get; private set; } = 1f;

    /// <summary>
    /// Whether the guard is doing anything (pressure, or ranges not back at 1).
    /// </summary>
    public bool Active => _pressure || _scale < 1f;

    /// <summary>
    /// The statistics line (F11): idle, or the clamp and what is paused.
    /// </summary>
    public string Status =>
        Active ? $"guard: ranges x{_scale:0.00}, optional memory x{YieldShare:0.00}{(_pressure ? ", streaming paused" : ", recovering")}, "
                + $"{Fraction * 100:0}% ({HeldFraction * 100:0}% held) of the {_budget / 1048576} MB budget"
                + $"{(Refusals > 0 ? $", {Refusals} allocations refused" : "")}"
                + $"{(PriorityGrants > 0 ? $", {PriorityGrants} scratch grants over the ceiling" : "")}"
               : $"guard: ok, {Fraction * 100:0}% of the {_budget / 1048576} MB budget"
                + $"{(LowestBudget < HighestBudget ? $" (sampled {LowestBudget / 1048576} to {HighestBudget / 1048576} MB)" : "")}";

    /// <summary>
    /// Once a frame: takes a sample when one is due and moves the state.
    /// </summary>
    public void Tick()
    {
        double now = _clock();
        if (now - _lastSample >= SampleSeconds) Sample(now);
    }

    /// <summary>
    /// Takes a sample now, keeping outstanding upload reservations, widens the budget's range seen, and moves the state.
    /// </summary>
    void Sample(double now)
    {
        _lastSample = now;
        // Read pending first so an allocation finishing during the driver query cannot be absent from both figures.
        _reserved = Interlocked.Read(ref _pendingUploads);
        var (u, b) = _sample();
        (_used, _budget) = ((long)u, Usable((long)b));
        _slack = FreeInBlocks();
        var (room, least) = Allocator?.SlotRoom(WorldTextureCache.LeanBytes) ?? default;
        (_leanRoom, _leanFits) = ((long)room, (long)least);
        if (_budget > 0)
            (LowestBudget, HighestBudget) = (LowestBudget == 0 ? _budget : Math.Min(LowestBudget, _budget), Math.Max(HighestBudget, _budget));
        Step(now);
    }

    /// <summary>
    /// The room free in the allocator's device-local blocks (bytes; 0 without an allocator).
    /// </summary>
    long FreeInBlocks()
    {
        if (Allocator is null) return 0;

        var (empty, spare, scattered, _) = Allocator.Slack();
        return (long)(empty + spare + scattered);
    }

    /// <summary>
    /// The driver's budget less what is held back for the other programs (<see cref="ReserveBytes"/>, at most a <see cref="ReserveShare"/>th,
    /// or a <see cref="SmallReserveShare"/>th under <see cref="SmallBudget"/>).
    /// </summary>
    static long Usable(long budget)
    {
        long share = budget < SmallBudget ? SmallReserveShare : ReserveShare;
        return budget - Math.Min(ReserveBytes, budget / share);
    }

    /// <summary>
    /// Whether <paramref name="bytes"/> more device-local memory may be taken: the use (freshly sampled, plus what earlier calls reserved since)
    /// stays under <see cref="Ceiling"/> of the budget. A refusal puts the guard into pressure now. An unknown budget allows everything.
    /// </summary>
    public bool Allows(ulong bytes) => Allows(bytes, 0);

    /// <summary>
    /// <see cref="Allows(ulong)"/> with <paramref name="pending"/> bytes the caller knows are on their way but are not in the memory in use yet (they
    /// count against the room without being reserved again).
    /// </summary>
    public bool Allows(ulong bytes, ulong pending)
    {
        if (Fits(bytes, pending, Ceiling)) return true;

        Refusals++;
        if (!_pressure) Enter(_clock(), (double)(_used + _reserved + (long)pending + (long)bytes) / _budget);
        return false;
    }

    /// <summary>
    /// Checks the last sample without reserving memory. After a refusal retry only with enough room for both allocations during the copy.
    /// </summary>
    internal bool CanRetryGrowth(long retryAfter, long now, ulong bytes)
    {
        if (retryAfter == 0) return true;
        if (now < retryAfter || Fraction >= Recover) return false;

        return _budget <= 0 || bytes <= (GrowthCeiling - Fraction) * _budget;
    }

    /// <summary>
    /// <see cref="Allows(ulong)"/> for an enlargement the caller does without when refused (a larger grass store, more terrain layer slots, the
    /// material cache). These stop at <see cref="GrowthCeiling"/> and a refusal only declines the enlargement. Observed (#1390,
    /// 4K, Maximum textures, a 6.3 GB budget): the terrain layer slots' growth refused at 87.5% put the guard into pressure, and the ranges,
    /// x0.53 within 4 s, did not come back while watched; without it they stayed at x1 at 87 to 90%.
    /// </summary>
    public bool AllowsGrowth(ulong bytes)
    {
        if (Fits(bytes, 0, GrowthCeiling)) return true;

        Refusals++;
        return false;
    }

    /// <summary>
    /// Whether a sharper image of a texture that is already drawn may be loaded: with <paramref name="pending"/> (as in
    /// <see cref="Allows(ulong, ulong)"/>) the use stays under <see cref="SettledHigh"/>. A refusal only puts the sharper image off. After a pressure
    /// every softened texture asks for its sharper image at once; let up to <see cref="Ceiling"/>, they began the next pressure, which softened them
    /// all again.
    /// </summary>
    public bool AllowsSharper(ulong bytes, ulong pending) => Fits(bytes, pending, SettledHigh);

    /// <summary>
    /// Keeps an already granted upload in the reservation across samples until its allocation or cancellation.
    /// </summary>
    internal void TrackUpload(long bytes) => Interlocked.Add(ref _pendingUploads, bytes);

    /// <summary>
    /// The image will be in the next driver's sample or the request has been cancelled. Its grant expires at that sample.
    /// </summary>
    internal void FinishUpload(long bytes) => Interlocked.Add(ref _pendingUploads, -bytes);

    /// <summary>
    /// Whether <paramref name="bytes"/> more (and <paramref name="pending"/> on their way) stay under the fraction <paramref name="ceiling"/> of the
    /// budget by a fresh sample, reserving them if so. An unknown budget fits everything.
    /// </summary>
    bool Fits(ulong bytes, ulong pending, double ceiling)
    {
        double now = _clock();
        if (now - _lastSample >= FreshSeconds) Sample(now);
        if (_budget <= 0) return true;
        if (_used + _reserved + (long)pending + (long)bytes > ceiling * _budget) return false;

        _reserved += (long)bytes;
        return true;
    }

    /// <summary>
    /// Whether a lean texture (a small image of something drawn now, <see cref="WorldTextureCache.LeanSize"/>) may be loaded, under pressure too:
    /// with <paramref name="pending"/> it fits into the free slots of any size it may need, which takes nothing from the driver, or the driver's
    /// figure less the room in those slots stays under <see cref="PriorityCeiling"/>. Not less all the free room (<see cref="HeldFraction"/>): most
    /// of that is in blocks of buffers and render targets, where a texture never goes. By the driver's figure alone the slots the evictions free
    /// kept out small images that fit into them: gear stayed white and houses unseen. Never enters pressure; reserves what it grants.
    /// </summary>
    public bool AllowsLean(ulong bytes, ulong pending)
    {
        double now = _clock();
        if (now - _lastSample >= FreshSeconds) Sample(now);
        if (_budget <= 0) return true;

        long wanted = _reserved + (long)pending + (long)bytes;

        // A source with no usable mip tail can exceed the largest slot surveyed by Sample.
        long room = bytes <= WorldTextureCache.LeanBytes ? _leanRoom : 0;
        if ((room == 0 || wanted > _leanFits) && _used - room + wanted > PriorityCeiling * _budget) return false;

        _reserved += (long)bytes;
        LeanGrants++;
        return true;
    }

    /// <summary>
    /// Lean texture loads granted (<see cref="AllowsLean"/>).
    /// </summary>
    public int LeanGrants { get; private set; }

    /// <summary>
    /// Scratch allocations granted above <see cref="Ceiling"/> (the use then is the scratch's, not the caches').
    /// </summary>
    public int PriorityGrants { get; private set; }

    /// <summary>
    /// <see cref="Allows(ulong)"/> for what a frame cannot be drawn without (the foliage cull's and the grass kernels' per-frame scratch: tens of
    /// MB, against caches of gigabytes): refused only past <see cref="PriorityCeiling"/>, so the streaming and the caches give way first. A grant
    /// above <see cref="Ceiling"/> enters pressure (the caches evict and the ranges fall, which lowers the next frames' need).
    /// </summary>
    public bool AllowsPriority(ulong bytes)
    {
        double now = _clock();
        if (now - _lastSample >= FreshSeconds) Sample(now);
        if (_budget <= 0) return true;
        long wanted = _used + _reserved + (long)bytes;
        if (wanted > PriorityCeiling * _budget)
        {
            Refusals++;
            if (!_pressure) Enter(now, (double)wanted / _budget);
            Squeeze(now);
            return false;
        }
        _reserved += (long)bytes;
        if (wanted > Ceiling * _budget)
        {
            PriorityGrants++;
            if (!_pressure) Enter(now, (double)wanted / _budget);
        }
        return true;
    }

    /// <summary>
    /// A frame's scratch was refused: the ranges that make it fall one step now instead of waiting for the next regular step (0.75 s), so a view
    /// is shortened within a few frames rather than left out for seconds. Only under pressure; the regular steps and the recovery go on as before.
    /// </summary>
    void Squeeze(double now)
    {
        if (!_pressure || now - _lastSqueeze < SqueezeSeconds) return;
        _lastSqueeze = _lastStep = now;
        _heldAtStep = HeldFraction;
        _scale = Math.Max(MinScale, _scale * StepDown);
        LowestScale = Math.Min(LowestScale, _scale);
        Squeezes++;
    }

    /// <summary>
    /// Range steps taken early because a scratch was refused.
    /// </summary>
    public int Squeezes { get; private set; }

    /// <summary>
    /// Enters pressure: lean allocator, the first range step due at once, and the log line the first time.
    /// </summary>
    void Enter(double now, double fraction)
    {
        _pressure = true;
        _cap = Math.Max(MinScale, _scale * StepDown);
        Activations++;
        if (Allocator is { } a) a.Lean = true;
        _lastStep = now - StepDownSeconds;   // the first step at once
        _heldAtStep = double.NegativeInfinity;
        (_heldAtUnpaid, _unpaidSteps) = (HeldFraction, 0);
        (_settledAt, _settledSince) = (fraction, now);
        if (_logged) return;
        _logged = true;
        _log?.Invoke(string.Create(CultureInfo.InvariantCulture,
            $"vram      guard: device-local memory at {fraction * 100:0}% of the {_budget / 1048576} MB budget: new streaming paused " +
            $"(what is drawn loads small), idle textures and meshes evicted, draw and streaming ranges clamped (x{_scale * StepDown:0.00} " +
            $"and falling while over {Low * 100:0}%); the statistics show it, this line is not repeated"));
    }

    /// <summary>
    /// Moves the state after a sample: enters pressure at <see cref="High"/> or on a refused allocation, leaves it under <see cref="Low"/> or once
    /// nothing more comes back (<see cref="NothingMoreComesBack"/>), steps the ranges down under pressure and back up after the calm.
    /// </summary>
    void Step(double now)
    {
        if (_budget <= 0) return;
        double f = Fraction;
        NoteOver(now, f);

        // An allocation the driver refused since the last sample: pressure, whatever the use reads.
        int failures = Allocator?.Failures ?? 0;
        bool failed = failures != _seenFailures;
        _seenFailures = failures;
        if (!_pressure && (f >= High || failed)) Enter(now, f);
        else if (_pressure && (f < Low || NothingMoreComesBack(now, f)))
        {
            _pressure = false;
            if (Allocator is { } a) a.Lean = false;
            _calmSince = now;
            _lastStep = now;
            _pressureEnded = now;
        }

        if (_pressure) StepDownRanges(now);
        else if (_scale < 1f) StepUpRanges(now);
        else if (YieldShare < 1f) StepUpYield(now);
    }

    /// <summary>
    /// Whether the pressure has given what it can: what is held (<see cref="HeldFraction"/>) is under <see cref="Low"/> and the driver's figure,
    /// under <see cref="SettledHigh"/>, has not fallen by <see cref="SheddingFall"/> for <see cref="CalmSeconds"/>. The rest is room in our own
    /// blocks, which nothing evicted gives back. Observed (a 1541 MB budget, standing still): without this the driver's figure stood at 82.5% with
    /// 66% held for over two minutes and the object textures at 16 MB; with it the pressure ended after about 20 s, they grew to 57 and
    /// 66 MB, and none began in the 160 s watched. A driver's figure that settles between the two marks still keeps the pressure.
    /// </summary>
    bool NothingMoreComesBack(double now, double driver)
    {
        if (HeldFraction >= Low || driver >= SettledHigh || driver <= _settledAt - SheddingFall)
        {
            (_settledAt, _settledSince) = (driver, now);
            return false;
        }

        return now - _settledSince >= CalmSeconds;
    }

    /// <summary>
    /// Since when the driver's figure has been past the budget without falling by <see cref="SheddingFall"/>. While it falls, the place left behind
    /// is still going, whose blocks return whole only if nothing new is put into them. Observed (a 1700 MB budget, a far jump to a town): loading
    /// into them at once left the figure at 1627 MB, waiting at 1595.
    /// </summary>
    void NoteOver(double now, double driver)
    {
        if (driver < 1 || driver <= _overAt - SheddingFall) (_overAt, _overSince) = (driver, now);
        else _overAt = Math.Max(_overAt, driver);
    }

    /// <summary>
    /// Under pressure: the ranges a step shorter every <see cref="StepDownSeconds"/>, down to <see cref="MinScale"/>, after the yielders gave theirs
    /// (<see cref="Yield"/>), but not while the held use
    /// is falling (<see cref="SheddingFall"/>), already under <see cref="Low"/> (the rest of the driver's figure is room in our own blocks), or
    /// the last steps did not lower it (<see cref="CutsAreFutile"/>).
    /// </summary>
    void StepDownRanges(double now)
    {
        if (now - _lastStep < StepDownSeconds) return;

        double held = HeldFraction;
        bool shedding = held <= _heldAtStep - SheddingFall;
        _heldAtStep = held;
        _lastStep = now;
        if (shedding || held < Low || Yield() || CutsAreFutile(held)) return;

        _scale = Math.Max(MinScale, _scale * StepDown);
        LowestScale = Math.Min(LowestScale, _scale);
        _unpaidSteps++;
    }

    /// <summary>
    /// Whether <see cref="FutileSteps"/> steps in a row left the held use (<paramref name="held"/>) where they began: the memory is not the
    /// ranges'. A use <see cref="SheddingFall"/> under that start (the steps paid) or <see cref="RegrowRise"/> over it begins a new count.
    /// </summary>
    bool CutsAreFutile(double held)
    {
        bool paid = held <= _heldAtUnpaid - SheddingFall, regrown = held >= _heldAtUnpaid + RegrowRise;
        if (paid || regrown) (_heldAtUnpaid, _unpaidSteps) = (held, 0);

        return _unpaidSteps >= FutileSteps;
    }

    /// <summary>
    /// Out of pressure: the ranges a step longer every <see cref="StepUpSeconds"/> while the held use (<see cref="HeldFraction"/>) has stayed under
    /// <see cref="Recover"/> for <see cref="CalmSeconds"/>, up to the cap (<see cref="_cap"/>, lifted <see cref="CapSeconds"/> after the pressure).
    /// </summary>
    void StepUpRanges(double now)
    {
        if (now - _pressureEnded >= CapSeconds) _cap = 1f;
        if (!StepUpDue(now) || _scale >= _cap) return;

        _scale = Math.Min(_cap, _scale * StepUp);
        _lastStep = now;
    }

    /// <summary>
    /// Whether a step up is due: the held use has stayed under <see cref="Recover"/> for <see cref="CalmSeconds"/> and the last step was
    /// <see cref="StepUpSeconds"/> ago.
    /// </summary>
    bool StepUpDue(double now)
    {
        if (HeldFraction >= Recover)
        {
            _calmSince = now;
            return false;
        }

        return now - _calmSince >= CalmSeconds && now - _lastStep >= StepUpSeconds;
    }

    /// <summary>
    /// Under pressure, at a step down: the yielders' share halved instead of the ranges while they hold memory; false when they have none left
    /// to give.
    /// </summary>
    bool Yield()
    {
        if (YieldShare <= 0f || HeldByYielders() <= 0) return false;

        YieldShare = YieldShare > MinYieldShare ? YieldShare * 0.5f : 0f;
        return true;
    }

    /// <summary>
    /// What the yielders hold now (bytes).
    /// </summary>
    long HeldByYielders()
    {
        long held = 0;
        foreach (var bytes in _yielders) held += bytes();

        return held;
    }

    /// <summary>
    /// The ranges whole again: the yielders' share doubled back on the ranges' calm and pace, from <see cref="MinYieldShare"/> when it was 0.
    /// </summary>
    void StepUpYield(double now)
    {
        if (!StepUpDue(now)) return;

        YieldShare = YieldShare < MinYieldShare ? MinYieldShare : Math.Min(1f, YieldShare * 2f);
        _lastStep = now;
    }

    /// <summary>
    /// An optional consumer of memory that gives it back before the guard cuts any range: it reports what it holds and keeps its allowance times
    /// <see cref="YieldShare"/>. Follows the guard its owner is handed (none: no yielding); disposed with its owner.
    /// </summary>
    public sealed class Yielder(Func<long> held) : IDisposable
    {
        /// <summary>
        /// The guard it is listed with.
        /// </summary>
        VramGuard? _guard;

        /// <summary>
        /// The share of its allowance it keeps: the guard's, or all without one.
        /// </summary>
        public float Share => _guard?.YieldShare ?? 1f;

        /// <summary>
        /// Lists it with <paramref name="guard"/> (and off the last one) when that changed.
        /// </summary>
        public void Follow(VramGuard? guard)
        {
            if (ReferenceEquals(guard, _guard)) return;

            _guard?._yielders.Remove(held);
            guard?._yielders.Add(held);
            _guard = guard;
        }

        /// <summary>
        /// Off its guard's list.
        /// </summary>
        public void Dispose() => Follow(null);
    }
}