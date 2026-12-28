using Meitou.Simulation.Replication.Hub;

namespace Meitou.Tests.Replication;

/// <summary>
/// Dedicated adaptive sending with a simulated clock and measured work. All times are in seconds.
/// </summary>
public class SendCadenceTests
{
    /// <summary>
    /// At a steady 15 TPS a 20 ms publish on top of 42 ms of work calls for fewer sends. The saving alone cannot restore the higher rate.
    /// </summary>
    [Fact]
    public void Restores_only_after_full_publication_would_fit_for_three_samples()
    {
        var cadence = new SendCadence();

        Assert.Equal(15, Window(cadence, 0, 0.042, 0.020));
        Assert.Equal(10, Window(cadence, 1, 0.038, 0.020));
        Assert.Equal(10, Window(cadence, 2, 0.038, 0.020));
        Assert.Equal(10, Window(cadence, 3, 0.038, 0.020));
        Assert.Equal(10, Window(cadence, 4, 0.038, 0.020));

        Assert.Equal(10, Window(cadence, 5, 0.030, 0.010));
        Assert.Equal(10, Window(cadence, 6, 0.030, 0.010));
        Assert.Equal(10, Window(cadence, 7, 0.030, 0.010));
        Assert.Equal(15, Window(cadence, 8, 0.030, 0.010));
    }

    /// <summary>
    /// Cheap publication needs little headroom. Multiple calls within a tick do not charge a skipped capture more than once.
    /// </summary>
    [Fact]
    public void Allows_cheap_sends_and_counts_a_skipped_tick_once()
    {
        var cadence = new SendCadence();

        Assert.Equal(15, Window(cadence, 0, 0.061, 0.001));
        Assert.Equal(15, Window(cadence, 1, 0.042, 0.020));
        Assert.Equal(10, Window(cadence, 2, 0.033, 0.020));
        Assert.Equal(10, Window(cadence, 3, 0.033, 0.020));
        Assert.Equal(10, Window(cadence, 4, 0.033, 0.020));
        Assert.Equal(15, Window(cadence, 5, 0.033, 0.020));
    }

    /// <summary>
    /// Manual hosts retain the tick-rate fallback, a frame spanning two ticks needs no extra skip, and a reset discards pressure.
    /// </summary>
    [Fact]
    public void Keeps_unmeasured_hosts_and_explicit_send_caps()
    {
        var cadence = new SendCadence();

        Assert.True(cadence.Allows(0, null, 0, 15));
        Assert.False(cadence.Allows(12, 11, 1, 15));
        Assert.True(cadence.Allows(15, 13, 1.25, 15));
        Assert.True(cadence.Allows(24, 23, 2, 8));
        Assert.False(cadence.Allows(36, 35, 3, 15));

        cadence.Reset();

        Assert.True(cadence.Allows(39, 38, 4, 15));
    }

    /// <summary>
    /// Advances a second at 15 TPS, revisiting each skipped tick on a control frame. The first call of each second closes the previous one.
    /// </summary>
    static int Window(SendCadence cadence, int second, double simulation, double capture)
    {
        int sent = 0;
        for (int i = 0; i < 15; i++)
        {
            int tick = second * 15 + i;
            double now = second + i / 15.0;
            bool allowed = cadence.Allows(tick, tick - 1, now, 15);
            if (allowed)
            {
                cadence.ObserveCapture(capture);
                sent++;
            }
            else Assert.False(cadence.Allows(tick, tick - 1, now + 0.01, 15));

            cadence.ObserveLoopWork(simulation + (allowed ? capture : 0));
        }

        return sent;
    }
}