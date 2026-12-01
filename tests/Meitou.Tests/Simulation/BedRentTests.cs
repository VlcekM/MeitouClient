using Meitou.Simulation;
using Meitou.Simulation.Locks;

namespace Meitou.Tests.Simulation;

/// <summary>
/// The code-mod bed rent (<see cref="BedSystem.PlayerBedRent"/>, docs/modding.md): an NPC squad pays the player's priced bed once per
/// <see cref="BedSettings.RentHours"/>, as the player's faction pays an inn (docs/game/locks.md "Beds", Payment).
/// </summary>
public sealed class BedRentTests
{
    /// <summary>
    /// A squad pays the rent of a bed once a day however often its members lie in it, another squad pays its own, and the day over it pays again;
    /// a squad that rented the bed lies in it with an empty purse. Catches the charge on every lie-down, which made a hotel's few beds earn their
    /// price several times a night.
    /// </summary>
    [Fact]
    public void An_npc_squad_pays_a_priced_bed_once_a_day_however_often_it_lies_down()
    {
        using var rig = new TaskStartTests.Rig(carrying: false, ai: true);
        var world = rig.World;
        var beds = world.SystemOf<BedSystem>()!;
        var bed = world.Fixtures.Find(rig.BedFixture)!;
        beds.PlayerBedRent = (_, _, _) => 100;
        var first = world.Squads.Find(world.Characters.Cold(rig.Awake.Slot)!.SquadId)!;
        var second = world.Squads.Find(world.Characters.Cold(rig.Enemy.Slot)!.SquadId)!;
        first.Money = second.Money = 1000;
        long money = world.Player.Money;

        beds.SettleNpcRent(world, rig.Awake.Slot, bed, 100);
        beds.SettleNpcRent(world, rig.Awake.Slot, bed, 100);
        beds.SettleNpcRent(world, rig.Enemy.Slot, bed, 100);

        Assert.Equal((900, 900, money + 200), (first.Money, second.Money, world.Player.Money));

        first.Money = 0;

        Assert.True(beds.Pay(world, rig.Awake.Slot, bed, 100));

        world.GameHours += beds.Settings.RentHours;
        first.Money = 1000;
        beds.SettleNpcRent(world, rig.Awake.Slot, bed, 100);

        Assert.Equal((900, money + 300), (first.Money, world.Player.Money));
    }
}
