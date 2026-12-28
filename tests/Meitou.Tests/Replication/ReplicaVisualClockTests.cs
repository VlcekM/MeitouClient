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
    [InlineData(5.0, 10)]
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
}
