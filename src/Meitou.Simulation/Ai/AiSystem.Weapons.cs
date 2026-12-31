using Meitou.Data.Fcs;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Items;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Ai;

/// <summary>
/// The AI's weapon handling: <c>Task_EquipBestWeapon</c>'s search of a character's inventory.
/// </summary>
public sealed partial class AiSystem
{
    /// <summary>
    /// The character assembly used for the weapon steps.
    /// </summary>
    readonly CharacterAssembly _assembly = new(data);

    /// <summary>
    /// The third section of <c>Task_EquipBestWeapon</c> (<c>FUN_140346c30</c> :91-118, <b>Verified</b>; docs/game/ai-tasks.md): when neither the back
    /// nor the hip gave a weapon of the task's kind and the character is not of a player faction, the first usable item of its inventory (in inventory
    /// order, the worn backpack's contents after the items) of the kind goes into its hand. The task flag is the weapon's ranged flag: 6 EQUIP_WEAPON
    /// takes a melee WEAPON, 264 EQUIP_CROSSBOW a CROSSBOW. <c>AI::canUseWeapon</c> (<c>0x1409991d0</c>, <b>Verified</b>) requires the right arm for
    /// any weapon and both arms for crossbows or two-handed weapons (<see cref="Fighter.NeedsBothArms"/>). Meitou has no held-item pointer (the drawn
    /// weapon follows the back and hip sections), so the item goes into the first weapon section it fits (<see cref="InventoryCommands.TryEquip"/>)
    /// and the fighter is rebuilt; with both sections full nothing is replaced and the hand stays empty. True when a weapon came out.
    /// </summary>
    internal bool DrawFromInventory(World world, CharacterCold cold, bool ranged)
    {
        if (cold.Inventory is not { } inventory || world.Players.OfCharacter(cold) is not null) return false;
        if (cold.Medical is { } medical && (!medical.ArmWorks(left: false) || ranged && !medical.ArmWorks(left: true))) return false;

        var kind = ranged ? FcsRecordType.Crossbow : FcsRecordType.Weapon;
        bool bothArms = cold.Medical is null || cold.Medical.ArmWorks(left: true);
        if (FirstOfKind(inventory, kind, bothArms) is not var (owner, item)) return false;

        owner.Items.Remove(item);
        if (!InventoryCommands.TryEquip(inventory, item, cold))
        {
            owner.Items.Add(item);
            return false;
        }

        _assembly.RefreshEquipment(cold);
        return true;
    }

    /// <summary>
    /// The first usable item of <paramref name="kind"/> that is not on the back or hip and is a single one, in <paramref name="scan"/> or else in a
    /// bag inside it (depth first), with the inventory holding it; null when there is none.
    /// </summary>
    (Inventory Owner, ItemInstance Item)? FirstOfKind(Inventory scan, FcsRecordType kind, bool bothArms)
    {
        foreach (var item in scan.Items)
            if (item.Type == kind && item.Section is not ("back" or "hip") && item.Quantity == 1 && CanUseItem(item, bothArms))
                return (scan, item);

        foreach (var item in scan.Items)
            if (item.Contents is { } bag && FirstOfKind(bag, kind, bothArms) is { } found) return found;

        return null;
    }

    /// <summary>
    /// Whether the character's arms can wield <paramref name="item"/> (<c>AI::canUseWeapon</c> <c>0x1409991d0</c>, <b>Verified</b>): any two-handed
    /// weapon (<see cref="Fighter.NeedsBothArms"/>) requires <paramref name="bothArms"/>.
    /// </summary>
    bool CanUseItem(ItemInstance item, bool bothArms) =>
        bothArms || item.Type != FcsRecordType.Weapon || data.Combat.Weapon(item.Record) is not { } w || !Fighter.NeedsBothArms(w);
}