using Meitou.Game.Rendering.Frame;


namespace Meitou.Tests.Rendering;

/// <summary>
/// The memory-pressure guard's state machine (<see cref="VramGuard"/>), driven by injected memory fractions and a fake clock.
/// </summary>
public class VramGuardTests
{
    /// <summary>
    /// The budget the guard works on: the rig's driver reports it plus what the guard holds back (<see cref="VramGuard.ReserveBytes"/>).
    /// </summary>
    const ulong Budget = 10_000UL << 20;

    sealed class Rig
    {
        public double Fraction, Now;
        public readonly List<string> Log = [];
        public readonly VramGuard Guard;

        public Rig() => Guard = new VramGuard(() => ((ulong)(Fraction * Budget), Budget + VramGuard.ReserveBytes), () => Now, Log.Add);

        /// <summary>
        /// Runs <paramref name="seconds"/> of frames (60 a second) at the given use.
        /// </summary>
        public void Run(double seconds, double fraction)
        {
            Fraction = fraction;
            for (double end = Now + seconds; Now < end; Now += 1.0 / 60) Guard.Tick();
        }
    }

    [Fact]
    public void Enters_pressure_at_90_percent_pauses_streaming_and_clamps_ranges_step_by_step()
    {
        var r = new Rig();
        r.Run(2, 0.5);
        r.Run(0.3, 0.92);

        Assert.True(r.Guard.Pressure);
        Assert.False(r.Guard.Streaming);
        Assert.Equal(1, r.Guard.Activations);
        Assert.Equal(VramGuard.StepDown, r.Guard.RangeScale, 4);   // the first step at once
        Assert.InRange(r.Guard.ExcessBytes, 1190L << 20, 1210L << 20);   // 92% less the low mark's 80% of the budget

        r.Run(3, 0.92);

        Assert.True(r.Guard.RangeScale < 0.6f && r.Guard.RangeScale > 0.4f, $"scale {r.Guard.RangeScale}");
        Assert.Contains("streaming paused", r.Guard.Status);

        // Steps that leave the use where it was stop after FutileSteps: the memory is not the ranges' (#1429).
        r.Run(60, 0.92);

        float futile = MathF.Pow(VramGuard.StepDown, VramGuard.FutileSteps);

        Assert.Equal(futile, r.Guard.RangeScale, 4);
        Assert.Equal(futile, r.Guard.LowestScale, 4);
    }

    [Fact]
    public void Pressure_ends_under_80_percent_and_the_ranges_climb_back_to_a_step_below_the_entry_then_to_1()
    {
        var r = new Rig();
        r.Run(2, 0.95);
        float clamped = r.Guard.RangeScale;

        Assert.True(clamped < 1f);

        // Between the low mark and the high mark pressure stays (hysteresis).
        r.Run(5, 0.85);

        Assert.True(r.Guard.Pressure);

        // Under the low mark streaming resumes; the ranges stay while the use is at the recovery mark or over.
        r.Run(10, 0.79);
        r.Run(10, 0.82);

        Assert.False(r.Guard.Pressure);
        Assert.True(r.Guard.Streaming);
        Assert.Equal(0, r.Guard.ExcessBytes);

        float held = r.Guard.RangeScale;

        Assert.True(r.Guard.RangeScale < VramGuard.StepDown);
        Assert.Contains("recovering", r.Guard.Status);

        // Calm under 80%: four seconds of rest, then 4% a second, up to a step below the scale the pressure began at (1).
        r.Run(3, 0.60);

        Assert.Equal(held, r.Guard.RangeScale);

        r.Run(3, 0.60);

        Assert.True(r.Guard.RangeScale > held);

        r.Run(40, 0.60);

        Assert.Equal(VramGuard.StepDown, r.Guard.RangeScale, 4);
        Assert.True(r.Guard.Active);

        // The cap lifts CapSeconds after the pressure ended.
        r.Run(VramGuard.CapSeconds, 0.60);

        Assert.Equal(1f, r.Guard.RangeScale);
        Assert.False(r.Guard.Active);
    }

    /// <summary>
    /// A sharper image refused because it would pass the mark for sharper images is no pressure: the use itself is under it, and a first image still
    /// loads (#3785).
    /// </summary>
    [Fact]
    public void A_refused_sharper_image_begins_no_pressure()
    {
        var r = new Rig();
        r.Run(2, 0.87);

        Assert.False(r.Guard.AllowsSharper(200UL << 20, 0));   // 87% and 2% more
        Assert.False(r.Guard.Pressure);
        Assert.Equal(0, r.Guard.Refusals);
        Assert.True(r.Guard.Allows(200UL << 20));
    }
}
