using Meitou.Game.Host.Replica;
using Meitou.Simulation;
using Meitou.Simulation.Session;

namespace Meitou.Tests.Replication;

public class ReplicaVisualClockTests
{
    const double StartHours = 24 + 10;
    const double TickSeconds = 1.0 / 30.0;

    static WorldSnapshot SnapshotAt(long tick, double baseHours = StartHours) =>
        new(tick, [])
        {
            Clock = new ClockView
            {
                GameHours = baseHours + tick * TickSeconds / GameClock.SecondsPerGameHour,
                TickSeconds = (float)TickSeconds,
            },
        };

    [Theory]
    [InlineData(1.0, 2)]
    [InlineData(5.0, 10)]
    [InlineData(1.0, 12)]
    public void Advances_smoothly_across_multi_tick_spans_at_display_rate(double speed, long sendTicks)
    {
        var clock = new ReplicaVisualClock();
        var prev = SnapshotAt(0);
        var cur = SnapshotAt(sendTicks);
        clock.Reset(1, prev, cur, 0f, 0);

        const double frameDt = 1.0 / 120.0;
        double expectedStep = frameDt * speed;
        long spanStart = 0;
        double simTicks = 0;

        for (int frame = 0; frame < 360; frame++)
        {
            simTicks += expectedStep / TickSeconds;
            while (simTicks >= spanStart + sendTicks)
            {
                spanStart += sendTicks;
                prev = SnapshotAt(spanStart);
                cur = SnapshotAt(spanStart + sendTicks);
            }

            float alpha = (float)((simTicks - spanStart) / sendTicks);
            double prevSeconds = clock.GameSeconds;
            double prevHours = clock.TotalHours;
            double prevTick = clock.Tick;

            clock.Advance(frameDt, 1, paused: false, speed, prev, cur, alpha, cur.Tick * TickSeconds);

            double dSeconds = clock.GameSeconds - prevSeconds;
            double dHoursSeconds = (clock.TotalHours - prevHours) * GameClock.SecondsPerGameHour;
            double dTickSeconds = (clock.Tick - prevTick) * TickSeconds;

            Assert.InRange(dSeconds, expectedStep * 0.9, expectedStep * 1.1);
            Assert.InRange(dHoursSeconds, expectedStep * 0.9, expectedStep * 1.1);
            Assert.InRange(dTickSeconds, expectedStep * 0.9, expectedStep * 1.1);
        }

        Assert.InRange(Math.Abs(clock.Tick - simTicks), 0, 0.05);
    }

    [Fact]
    public void Keeps_advancing_during_jitter_underrun_and_slews_back_smoothly()
    {
        var clock = new ReplicaVisualClock();
        var prev = SnapshotAt(0);
        var cur = SnapshotAt(2);
        clock.Reset(1, prev, cur, 1f, 2 * TickSeconds);

        const double frameDt = 1.0 / 60.0;

        // 150 ms stall: snapshot pair stays frozen at tick 2 with alpha clamped to 1.
        for (int i = 0; i < 9; i++)
        {
            double before = clock.GameSeconds;
            clock.Advance(frameDt, 1, paused: false, 1.0, prev, cur, 1f, 2 * TickSeconds);
            double step = clock.GameSeconds - before;
            Assert.InRange(step, frameDt * 0.74, frameDt * 1.01);
        }

        // Packets resume at tick 2 -> 6 and then advance normally.
        double simTicks = 2 + 9 * frameDt / TickSeconds;
        long spanStart = 2;
        prev = SnapshotAt(2);
        cur = SnapshotAt(6);

        for (int i = 0; i < 120; i++)
        {
            simTicks += frameDt / TickSeconds;
            while (simTicks >= spanStart + 2 && spanStart >= 6)
            {
                spanStart += 2;
                prev = SnapshotAt(spanStart);
                cur = SnapshotAt(spanStart + 2);
            }

            if (spanStart == 2 && simTicks >= 6)
            {
                spanStart = 6;
                prev = SnapshotAt(6);
                cur = SnapshotAt(8);
            }

            float alpha = (float)Math.Clamp((simTicks - spanStart) / (cur.Tick - prev.Tick), 0, 1);
            double before = clock.GameSeconds;
            clock.Advance(frameDt, 1, paused: false, 1.0, prev, cur, alpha, cur.Tick * TickSeconds);
            Assert.True(clock.GameSeconds > before);
        }

        Assert.InRange(Math.Abs(clock.Tick - simTicks), 0, 0.2);
    }

    [Fact]
    public void Holds_still_while_paused_and_applies_explicit_time_jumps()
    {
        var clock = new ReplicaVisualClock();
        var snap = SnapshotAt(30);
        clock.Reset(1, snap, snap, 1f, 1.0);

        for (int i = 0; i < 10; i++)
        {
            clock.Advance(1.0 / 60.0, 1, paused: true, 0.0, snap, snap, 1f, 1.0);
        }

        Assert.Equal(1.0, clock.GameSeconds);
        Assert.Equal(snap.Clock.GameHours, clock.TotalHours, 9);
        Assert.Equal(30.0, clock.Tick, 9);

        // Admin jumps time of day by +6 hours while paused: TotalHours updates without moving GameSeconds.
        var jumped = SnapshotAt(30, StartHours + 6);
        clock.Advance(1.0 / 60.0, 1, paused: true, 0.0, snap, jumped, 1f, 1.0);

        Assert.Equal(1.0, clock.GameSeconds);
        Assert.Equal(jumped.Clock.GameHours, clock.TotalHours, 9);
    }

    [Fact]
    public void Snaps_total_hours_on_admin_jump_without_spiking_motion_seconds()
    {
        var clock = new ReplicaVisualClock();
        var prev = SnapshotAt(30);
        var cur = SnapshotAt(32);
        clock.Reset(1, prev, cur, 0f, 1.0);

        var jumped = SnapshotAt(32, StartHours + 6);
        const double frameDt = 1.0 / 60.0;
        clock.Advance(frameDt, 1, paused: false, 1.0, prev, jumped, 0.5f, 1.0);

        Assert.Equal(jumped.Clock.GameHours, clock.TotalHours, 9);
        Assert.InRange(clock.GameSeconds - 1.0, frameDt * 0.74, frameDt * 1.26);
    }

    [Fact]
    public void Resets_all_tracks_on_world_epoch_change()
    {
        var clock = new ReplicaVisualClock();
        var first = SnapshotAt(100);
        clock.Reset(1, first, first, 1f, 10.0);

        var reloaded = SnapshotAt(4, baseHours: 24 + 14);
        clock.Advance(1.0 / 60.0, 2, paused: false, 1.0, reloaded, reloaded, 1f, 0.5);

        Assert.Equal(0.5, clock.GameSeconds, 9);
        Assert.Equal(reloaded.Clock.GameHours, clock.TotalHours, 9);
        Assert.Equal(4.0, clock.Tick, 9);
    }
}
