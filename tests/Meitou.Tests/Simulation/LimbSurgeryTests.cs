using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Items;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;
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
    /// A started town with a prosthetic left leg (<c>80-t</c>), a bed (<c>82-t</c>), its player character, a limb observer and an optional extra
    /// tick system registered before the first tick.
    /// </summary>
    static (SimWorld World, PopulationData Data, CharacterId Patient, CharacterCold Cold, Watcher Watcher) Scene(ITickSystem? extra = null)
    {
        var leg = SyntheticTown.Rec("80-t", FcsRecordType.LimbReplacement, "Test leg");
        leg.Ints["slot"] = 52;
        leg.Ints["HP"] = 100;
        leg.Ints["HP 1"] = 100;
        var bedFn = SyntheticTown.Rec("81-t", FcsRecordType.BuildingFunctionality, "Test bed fn");
        bedFn.Ints["function"] = TownBuildings.BedFunction;
        var bed = SyntheticTown.Rec("82-t", FcsRecordType.Building, "Test bed");
        bed.References["functionality"] = [new FcsReference("81-t", 0, 0, 0)];

        var db = SyntheticTown.Database(anatomy: true, items: true, extra: [leg, bedFn, bed]);
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var systems = SyntheticTown.Standard(SyntheticTown.Data(db), walk, StandardParts.All, new PopulationSettings { FastZoneHopping = false });
        var world = new SimWorld(new WorldSettings { Seed = 5 }, walk, systems.Systems);
        var watcher = new Watcher();
        world.AddSystem(watcher);
        if (extra is not null) world.AddSystem(extra);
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

    /// <summary>
    /// A right click takes a fitted prosthetic off into the main grid, or into the open bag when the grid is full: never into both, which a save
    /// would write as two (#4883).
    /// </summary>
    [Theory]
    [InlineData(false, "main")]
    [InlineData(true, "backpack_content")]
    public void A_prosthetic_taken_off_with_the_bag_open_lies_in_one_place(bool gridFull, string section)
    {
        var (world, data, patient, cold, _) = Scene();
        using var running = world;
        var root = cold.Inventory!;
        var bag = new Inventory(10, 14);
        root.Items.RemoveAll(i => i.Section == "backpack_attach");
        root.Items.Add(new ItemInstance { Record = "bag", Section = "backpack_attach", Contents = bag });

        var leg = data.Items.Create("80-t")!;
        Assert.True(LimbSurgery.Amputate(world, data, patient, LeftLeg));
        Assert.True(LimbSurgery.Fit(world, data, patient, leg));
        if (gridFull) root.Items.Add(new ItemInstance { Record = "filler", Section = "main", Width = root.Width, Height = root.Height });

        var token = new InventoryItemToken(root.All().ToList().IndexOf(leg), leg.Record, leg.Section, leg.X, leg.Y, leg.Quantity, leg.Quality);
        world.Commands.Enqueue(new QuickMoveItem(patient, token, All: false, BagOpen: true) { Tick = world.Tick });
        world.RunTick();

        Assert.Equal(LimbState.Stump, cold.Medical!.LimbPart(LeftLeg)!.Limb);
        Assert.Same(leg, Assert.Single(root.All(), i => i.Record == "80-t"));
        Assert.Equal(section, leg.Section);
        Assert.Equal(gridFull, bag.Items.Contains(leg));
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
    /// Runs a single scheduled surgery call inside the tick's serial <see cref="ITickSystem.Inputs"/> phase, as a code mod does.
    /// </summary>
    sealed class SurgeryRunner : ITickSystem
    {
        public Action<SimWorld>? Pending { get; set; }

        public void Inputs(SimWorld world, IReadOnlyList<SimCommand> commands)
        {
            if (Pending is not { } run) return;
            Pending = null;
            run(world);
        }
    }

    /// <summary>
    /// Amputating a leg of an awake character lying in a bed knocks them out without clearing their Sleep task or ejecting them from the bed
    /// (matching <see cref="BodySystem.PutDown"/>), so they remain in bed during and after the knock-out.
    /// </summary>
    [Fact]
    public void Amputating_a_leg_in_bed_keeps_the_patient_in_bed()
    {
        var surgeon = new SurgeryRunner();
        var (world, data, patient, cold, _) = Scene(surgeon);
        using var running = world;

        var pos = world.Characters.Previous[patient.Slot].Position;
        string siteId = world.Buildings.NewId(WorldLayout.ZoneOf(pos.X, pos.Z));
        var site = new BuildSite { Id = siteId, Record = "82-t", Position = pos, Owner = 1, Materials = [], Complete = true };
        world.Buildings.Add(site);
        world.Fixtures.RegisterPlayerBuilding(world, data, site);
        var bed = Assert.Single(world.Fixtures.OfBuilding(site.Id));

        ServerTown.Give(world, new UseBedOrder([patient], bed.Id) { Tick = world.Tick });
        for (int i = 0; i < 600 && cold.InSomething != HeldState.Bed; i++) world.RunTick();
        Assert.Equal(HeldState.Bed, cold.InSomething);
        Assert.Equal((byte)CharacterTask.Sleep, world.Characters.Previous[patient.Slot].Task);

        bool cut = false;
        var how = new LimbAmputation { BloodLoss = 0, Bleeding = 0, Experience = false };
        surgeon.Pending = w => cut = LimbSurgery.Amputate(w, data, patient, LeftLeg, how);
        world.RunTick();

        Assert.True(cut);
        Assert.True(cold.Medical!.Incapacitated);
        Assert.Equal(HeldState.Bed, cold.InSomething);
        Assert.Equal((byte)CharacterTask.Sleep, world.Characters.Previous[patient.Slot].Task);

        // Run past the 3-second leg-loss knock-out and verify BedSystem does not eject the patient.
        world.RunTicks(150);
        Assert.False(cold.Medical.Incapacitated);
        Assert.Equal(HeldState.Bed, cold.InSomething);
        Assert.Equal(bed.Id, cold.InWhat);
        Assert.Equal((byte)CharacterTask.Sleep, world.Characters.Previous[patient.Slot].Task);
    }
}
