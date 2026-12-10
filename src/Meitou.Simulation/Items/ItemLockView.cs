namespace Meitou.Simulation.Items;

/// <summary>
/// What a window shows of an item's own lock (shackles: <see cref="ItemInstance.Lock"/>), for its tooltip's State and Strength rows
/// (docs/game/ui-screens.md "Item tooltip"). <see cref="Locked"/> is the lock in force (<see cref="Locks.LockState.EffectivelyLocked"/>),
/// <see cref="Broken"/> the lock or its owner broken, <see cref="Strength"/> its hardness as a whole number, <see cref="Worn"/> the item in an
/// equipment section.
/// </summary>
public readonly record struct ItemLockView(bool Locked, bool Broken, int Level, int Strength, bool Worn)
{
    /// <summary>
    /// The view of <paramref name="item"/>'s lock; null for an item without one.
    /// </summary>
    public static ItemLockView? Of(ItemInstance item) =>
        item.Lock is { } l
            ? new ItemLockView(l.EffectivelyLocked, l.IsBroken, l.Level, (int)l.Hardness, InventoryCommands.IsEquipmentSection(item.Section))
            : null;
}
