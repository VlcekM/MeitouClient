using Meitou.Simulation;
using Meitou.Simulation.Ai;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// A goal look keeps an isolated snapshot while publishing and claiming work in serial order.
/// </summary>
public sealed class SquadGoalIndexTests
{
    /// <summary>
    /// A worker whose squad or timer can change without first advancing the clock.
    /// </summary>
    static readonly CharacterId Worker = new(7, 1);

    /// <summary>
    /// A sub-target that can also have its own treatment claim.
    /// </summary>
    static readonly GoalTarget Patient = GoalTarget.Of(new CharacterId(3, 1));

    /// <summary>
    /// Refreshing a timer leaves the index valid even past its old deadline. The new deadline itself is inclusive.
    /// </summary>
    [Fact]
    public void TimerRefreshKeepsTheIndexUntilTheNewDeadlinePasses()
    {
        var claims = new GoalClaims();
        claims.Configure(1);
        claims.Refresh(4, Worker, Patient);
        var first = claims.Live(0);

        claims.Now = 2;
        claims.Refresh(4, Worker, Patient);
        Assert.Same(first, claims.Live(5));
        Assert.False(claims.Live(6).Contains(Worker, Patient));
        Assert.True(first.Contains(Worker, Patient));
        Assert.Equal(0, claims.Count);
    }

    /// <summary>
    /// New assignments are immediately visible to their own finder and later snapshots. Earlier snapshots retain their original squad.
    /// </summary>
    [Fact]
    public void LocalAndPublishedClaimsRemainIndependentWithinOneTick()
    {
        using var world = new SimWorld(new WorldSettings { Threads = 1 }, new OpenGroundWalkability((_, _) => 0));
        var first = SquadGoals.Of(world);
        first.Add(4, Worker, Patient);
        first.Add(4, Worker, Patient);
        first.Add(4, Patient.Body, Patient);
        first.Add(4, Worker, GoalTarget.At("bench"));

        var next = SquadGoals.Of(world);
        Assert.Equal(2, first.WorkingAny(CharacterId.None, Patient));
        Assert.Equal(1, next.Working(4, CharacterId.None, Patient));
        Assert.Equal(0, next.WorkingAny(Worker, Patient));
        Assert.True(next.IsMine(Worker, GoalTarget.At("bench")));
        Assert.False(next.IsMine(Worker, GoalTarget.Of(new CharacterId(Patient.Body.Slot, 2))));

        first.Add(8, Worker, Patient);
        var reassigned = SquadGoals.Of(world);
        Assert.Equal(1, next.Working(4, CharacterId.None, Patient));
        Assert.Equal(0, reassigned.Working(4, CharacterId.None, Patient));
        Assert.Equal(1, reassigned.Working(8, CharacterId.None, Patient));
    }

    /// <summary>
    /// A custom system can read the pairs published so far before the entire book is made available.
    /// </summary>
    sealed class Source : ITickSystem, IGoalSource
    {
        /// <summary>
        /// The number of publishing calls and the squad for this look.
        /// </summary>
        internal int Calls;

        /// <summary>
        /// Records the worker and checks visibility before duplicate pairs collapse.
        /// </summary>
        public void Publish(SimWorld world, SquadGoals goals)
        {
            Assert.False(goals.IsMine(Worker, Patient));
            Calls++;
            goals.Add(Calls, Worker, Patient);
            Assert.True(goals.IsMine(Worker, Patient));
        }
    }

    /// <summary>
    /// Successive reads still invoke custom sources, even when the clock did not advance.
    /// </summary>
    [Fact]
    public void PublishingSeesOnlyCurrentContributions()
    {
        var source = new Source();
        using var world = new SimWorld(new WorldSettings { Threads = 1 }, new OpenGroundWalkability((_, _) => 0), [source]);

        var first = SquadGoals.Of(world);
        var next = SquadGoals.Of(world);
        Assert.Equal(2, source.Calls);
        Assert.Equal(1, first.Working(1, CharacterId.None, Patient));
        Assert.Equal(0, next.Working(1, CharacterId.None, Patient));
        Assert.Equal(1, next.Working(2, CharacterId.None, Patient));
    }
}
