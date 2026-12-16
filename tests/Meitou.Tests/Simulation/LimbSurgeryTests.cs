using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Items;
using Meitou.Simulation.Population;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Limbs taken off and prosthetics fitted by code mods (<see cref="LimbSurgery"/>), on the synthetic town's people, whose bodies have a chest and
/// two legs.
/// </summary>
public sealed class LimbSurgeryTests
{
    const int LeftLeg = 2, RightLeg = 3, LeftArm = 0;

    /// <summary>
    /// Keeps the limb notices it is given.
    /// </summary>
    sealed class Watcher : ILimbObserver
    {
        public List<LimbChange> Changes { get; } = [];

        public void LimbChanged(SimWorld world, in LimbChange change) => Changes.Add(change);
    }

    /// <summary>
    /// A started town with a prosthetic left leg (<c>80-t</c>), its player character and a limb observer.
    /// </summary>
    static (SimWorld World, PopulationData Data, CharacterId Patient, CharacterCold Cold, Watcher Watcher) Scene()
    {
        var leg = SyntheticTown.Rec("80-t", FcsRecordType.LimbReplacement, "Test leg");
        leg.Ints["slot"] = 52;
        leg.Ints["HP"] = 100;
        leg.Ints["HP 1"] = 100;

        var db = SyntheticTown.Database(anatomy: true, items: true, extra: [leg]);
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var systems = SyntheticTown.Standard(SyntheticTown.Data(db), walk, StandardParts.All, new PopulationSettings { FastZoneHopping = false });
        var world = new SimWorld(new WorldSettings { Seed = 5 }, walk, systems.Systems);
        var watcher = new Watcher();
        world.AddSystem(watcher);
        var squad = systems.Population!.StartPlayer(world, NewGameStart.From(db.Find("40-t")!));
        var data = systems.Population.Data;
        world.RunTicks(2);

        var patient = world.Characters.IdOf(squad.Members[0].Slot);
        return (world, data, patient, world.Characters.Cold(patient.Slot)!, watcher);
    }

    [Fact]
    public void The_default_cut_is_the_games()
    {
        var (world, data, patient, cold, watcher) = Scene();
        using var running = world;
        var medical = cold.Medical!;
        float blood = medical.Blood;

        Assert.True(LimbSurgery.Amputate(world, data, patient, LeftLeg));

        var stump = medical.LimbPart(LeftLeg)!;
        Assert.Equal(LimbState.Stump, stump.Limb);
        Assert.True(stump.IsDown);
        Assert.InRange(blood - medical.Blood, 5, 30);
        Assert.Single(medical.Wounds);
        Assert.True(medical.Incapacitated);

        world.RunTicks(2);
        var change = Assert.Single(watcher.Changes);
        Assert.True(change.Lost);
        Assert.Equal(LimbCause.Surgery, change.Cause);
        Assert.Equal(CharacterId.None, change.By);
    }

    [Fact]
    public void A_careful_cut_costs_what_the_mod_says()
    {
        var (world, data, patient, cold, watcher) = Scene();
        using var running = world;
        var medical = cold.Medical!;
        float blood = medical.Blood;
        var how = new LimbAmputation { By = patient, BloodLoss = 2, Bleeding = 0, TreatedStump = true, Experience = false };
        float toughness = cold.Stats!.Toughness;

        Assert.True(LimbSurgery.Amputate(world, data, patient, RightLeg, how));

        var stump = medical.LimbPart(RightLeg)!;
        Assert.Equal(blood - 2, medical.Blood, 3);
        Assert.Empty(medical.Wounds);
        Assert.False(stump.IsDown);
        Assert.Equal(5, stump.Bandage);
        Assert.Equal(toughness, cold.Stats.Toughness);

        world.RunTicks(2);
        Assert.Equal(patient, Assert.Single(watcher.Changes).By);
    }

    [Fact]
    public void A_prosthetic_is_fitted_and_taken_off_with_its_damage()
    {
        var (world, data, patient, cold, watcher) = Scene();
        using var running = world;
        var medical = cold.Medical!;
        var leg = data.Items.Create("80-t")!;

        Assert.False(LimbSurgery.Fit(world, data, patient, leg));
        Assert.True(LimbSurgery.Amputate(world, data, patient, LeftLeg));
        Assert.True(LimbSurgery.Fit(world, data, patient, leg));
        Assert.Equal(LimbState.Replaced, medical.LimbPart(LeftLeg)!.Limb);
        Assert.Contains(leg, cold.Inventory!.Items);
        Assert.False(LimbSurgery.Fit(world, data, patient, leg));
        Assert.False(LimbSurgery.Amputate(world, data, patient, LeftLeg));

        world.RunTicks(2);
        watcher.Changes.Clear();
        medical.LimbPart(LeftLeg)!.Flesh -= 30;
        Assert.True(LimbSurgery.Detach(world, patient, LeftLeg, out var off, by: patient));

        Assert.Same(leg, off);
        Assert.InRange(leg.LimbDamage, 29, 31);
        Assert.DoesNotContain(leg, cold.Inventory.Items);
        Assert.Equal(LimbState.Stump, medical.LimbPart(LeftLeg)!.Limb);

        world.RunTicks(2);
        var change = Assert.Single(watcher.Changes);
        Assert.Equal((LimbCause.Surgery, patient), (change.Cause, change.By));
    }

    [Fact]
    public void What_cannot_be_cut_is_refused()
    {
        var (world, data, patient, cold, _) = Scene();
        using var running = world;
        float blood = cold.Medical!.Blood;

        Assert.False(LimbSurgery.Amputate(world, data, patient, LeftArm));
        Assert.False(LimbSurgery.Amputate(world, data, patient, -1));
        Assert.False(LimbSurgery.Amputate(world, data, CharacterId.None, LeftLeg));
        Assert.False(LimbSurgery.Detach(world, patient, LeftLeg, out var none));
        Assert.Null(none);
        Assert.Equal(blood, cold.Medical.Blood);

        Assert.True(LimbSurgery.Amputate(world, data, patient, LeftLeg));
        Assert.False(LimbSurgery.Amputate(world, data, patient, LeftLeg));
    }

    /// <summary>
    /// The debug menu's Remove limb, which runs on the same calls: every limb goes, a fitted prosthetic onto the ground.
    /// </summary>
    [Fact]
    public void The_debug_command_takes_every_limb()
    {
        var (world, data, patient, cold, watcher) = Scene();
        using var running = world;
        var leg = data.Items.Create("80-t")!;
        Assert.True(LimbSurgery.Amputate(world, data, patient, LeftLeg));
        Assert.True(LimbSurgery.Fit(world, data, patient, leg));
        world.RunTicks(2);
        watcher.Changes.Clear();

        ServerTown.Give(world, new DebugRemoveLimb([patient]) { Tick = world.Tick });
        world.RunTicks(2);

        Assert.Equal(LimbState.Stump, cold.Medical!.LimbPart(LeftLeg)!.Limb);
        Assert.Equal(LimbState.Stump, cold.Medical.LimbPart(RightLeg)!.Limb);
        Assert.DoesNotContain(leg, cold.Inventory!.Items);
        Assert.Contains(watcher.Changes, c => c.Cause == LimbCause.Other);
    }
}
