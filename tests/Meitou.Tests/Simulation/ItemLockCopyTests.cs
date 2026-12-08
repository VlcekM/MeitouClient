using Meitou.Simulation.Items;
using Meitou.Simulation.Locks;

namespace Meitou.Tests.Simulation;

/// <summary>
/// A copied item keeps its lock: shackles bought from a trader (<see cref="ItemInstance.WithQuantity"/>), taken from a bench or copied with a bag
/// (<see cref="ItemInstance.Copy"/>) are still lockable shackles, so they lock when put on a prisoner.
/// </summary>
public class ItemLockCopyTests
{
    /// <summary>
    /// Shackles of lock level 30 and hardness 12, locked, as <see cref="ItemFactory"/> makes them.
    /// </summary>
    static ItemInstance Shackles(string section = "") => new()
    {
        Record = "shackles",
        Section = section,
        IsLocked = true,
        Lock = new LockState { Level = 30, Hardness = 12, Locked = true },
    };

    /// <summary>
    /// A split-off copy has a lock with the same level, hardness and flags.
    /// </summary>
    [Fact]
    public void WithQuantity_keeps_the_lock()
    {
        var copy = Shackles().WithQuantity(1);

        Assert.NotNull(copy.Lock);
        Assert.Equal(30, copy.Lock.Level);
        Assert.Equal(12, copy.Lock.Hardness);
        Assert.True(copy.Lock.Locked);
        Assert.False(copy.Lock.Broken);
        Assert.True(LockSystem.IsShackles(copy));
    }

    /// <summary>
    /// A whole-stack copy keeps the broken flags too.
    /// </summary>
    [Fact]
    public void Copy_keeps_the_lock_and_its_broken_flags()
    {
        var item = Shackles();
        item.Lock!.Broken = true;
        item.Lock.OwnerBroken = true;

        var copy = item.Copy();

        Assert.NotNull(copy.Lock);
        Assert.True(copy.Lock.Broken);
        Assert.True(copy.Lock.OwnerBroken);
    }

    /// <summary>
    /// The copy's lock is its own: picking or opening one pair leaves the other alone, and picking starts over on the copy.
    /// </summary>
    [Fact]
    public void The_copied_lock_is_separate()
    {
        var item = Shackles();
        item.Lock!.PickTime = 4;
        item.Lock.Rolls = 3;

        var copy = item.WithQuantity(1);
        item.Lock.Locked = false;

        Assert.NotSame(item.Lock, copy.Lock);
        Assert.True(copy.Lock!.Locked);
        Assert.Equal(0, copy.Lock.PickTime);
        Assert.Equal(0, copy.Lock.Rolls);
        Assert.Equal(LockState.FirstRoll, copy.Lock.NextRoll);
    }

    /// <summary>
    /// Copied shackles worn in the boots are locked on, as the original pair is.
    /// </summary>
    [Fact]
    public void Copied_shackles_worn_are_locked_on()
    {
        var copy = Shackles("boots").WithQuantity(1);

        Assert.True(copy.LockedOn);
    }

    /// <summary>
    /// An item without a lock stays without one.
    /// </summary>
    [Fact]
    public void An_item_without_a_lock_copies_without_one()
    {
        var item = new ItemInstance { Record = "cloth" };

        Assert.Null(item.WithQuantity(1).Lock);
        Assert.Null(item.Copy().Lock);
    }
}
