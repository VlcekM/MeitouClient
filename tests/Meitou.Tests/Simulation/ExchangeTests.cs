using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;
using Meitou.Simulation.Trading;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Equipping into free weapon slots during multiplayer barter trades and <see cref="InventoryCommands.AddOrEquip"/> (#4045).
/// </summary>
public class ExchangeTests
{
    /// <summary>
    /// Creates a large primary weapon (width 5, height 1, attach slot 0).
    /// </summary>
    static ItemInstance Nodachi() => new()
    {
        Record = "nodachi",
        Type = FcsRecordType.Weapon,
        AttachSlot = 0,
        Width = 5,
        Height = 1,
        Quantity = 1,
    };

    /// <summary>
    /// When the main grid is full, <see cref="InventoryCommands.AddOrEquip"/> places a weapon into a free back slot and refuses once both back and
    /// hip slots are occupied.
    /// </summary>
    [Fact]
    public void AddOrEquip_uses_free_weapon_slot_when_main_grid_is_full()
    {
        var inventory = new Inventory(1, 1);
        inventory.Items.Add(new ItemInstance { Record = "filler", Width = 1, Height = 1 });

        var nodachi = Nodachi();
        Assert.True(InventoryCommands.AddOrEquip(inventory, nodachi, null, out bool worn));
        Assert.True(worn);
        Assert.Equal("back", nodachi.Section);

        inventory.Items.Add(new ItemInstance { Record = "back_block", Type = FcsRecordType.Weapon, Section = "back", Width = 10, Height = 2 });
        inventory.Items.Add(new ItemInstance { Record = "hip_block", Type = FcsRecordType.Weapon, Section = "hip", Width = 7, Height = 1 });

        var extra = Nodachi();
        Assert.False(InventoryCommands.AddOrEquip(inventory, extra, null, out bool wornExtra));
        Assert.False(wornExtra);
        Assert.DoesNotContain(extra, inventory.Items);
    }

    /// <summary>
    /// Direct barter (<see cref="Offer.Receive"/>) equips a weapon into a free back slot when the recipient's main grid is full, and restores the
    /// inventory cleanly if a second offered item does not fit.
    /// </summary>
    [Fact]
    public void Barter_receive_equips_weapon_into_free_slot_and_rolls_back_on_later_failure()
    {
        var db = AiTests.Database();
        var data = AiTests.WithHomes(db, out _, out _);
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        using var world = new SimWorld(new WorldSettings { Seed = 45, PublishSnapshots = false }, walk, [new PlayerSystem()]);
        var sellerFaction = world.Players.Factions[0];
        var buyerFaction = world.Players.AddFaction(1);
        var sellerSeat = world.Players.AddSeat(sellerFaction);
        var buyerSeat = world.Players.AddSeat(buyerFaction);
        var pos = new Vector3(1000, 150, 1000);

        var buyerBag = new Inventory(1, 1);
        buyerBag.Items.Add(new ItemInstance { Record = "filler", Width = 1, Height = 1 });
        var sellerCold = new CharacterCold { Name = "seller", IsPlayer = true, Faction = sellerFaction.Index, Inventory = new Inventory(6, 4) };
        var buyerCold = new CharacterCold { Name = "buyer", IsPlayer = true, Faction = buyerFaction.Index, Inventory = buyerBag };
        var seller = world.Characters.Spawn(new CharacterHot { Position = pos, Health = 100 }, sellerCold, 0);
        var buyer = world.Characters.Spawn(new CharacterHot { Position = pos, Health = 100 }, buyerCold, 0);
        buyerSeat.Selection.Add(buyer);
        sellerSeat.Selection.Add(seller);

        var offer = new Offer(buyerFaction) { Signer = buyerSeat };
        var undo = new Stack<ArrangeSnapshot>();
        var changed = new HashSet<CharacterId>();
        Assert.True(offer.Receive(world, [(seller, Nodachi())], undo, changed));
        Assert.Contains(buyer, changed);
        Assert.Contains(buyerBag.Items, i => i.Record == "nodachi" && i.Section == "back");

        while (undo.TryPop(out var snap)) snap.Restore();
        Assert.DoesNotContain(buyerBag.Items, i => i.Record == "nodachi");

        changed.Clear();
        var oversized = new ItemInstance { Record = "huge", Width = 4, Height = 4, Quantity = 1 };
        Assert.False(offer.Receive(world, [(seller, Nodachi()), (seller, oversized)], undo, changed));
        while (undo.TryPop(out var snap)) snap.Restore();
        Assert.DoesNotContain(buyerBag.Items, i => i.Record == "nodachi");
    }

    /// <summary>
    /// Opening a player shop counter and toggling <see cref="ExchangeRowKind.ShopTownsfolkToggle"/> work while the game is paused
    /// (<see cref="SimWorld.ApplyPausedInterfaceCommands"/>, #4578).
    /// </summary>
    [Fact]
    public void Shop_counter_townsfolk_toggle_applies_while_paused()
    {
        var db = SyntheticTown.Database();
        var data = SyntheticTown.Data(db);
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        using var population = new PopulationSystem(data);
        using var world = new SimWorld(new WorldSettings { Seed = 46, Threads = 1, PublishSnapshots = true }, walk,
            [new PlayerSystem(), population]);
        world.Player.Faction = data.PlayerFaction;
        world.RunTick();
        long pausedAt = world.Tick;

        var site = new BuildSite
        {
            Id = "counter-1",
            Record = "counter",
            Owner = data.PlayerFaction,
            Parent = "house-1",
            Complete = true,
            Materials = [],
        };
        world.Buildings.Add(site);
        world.Machines.Add(new Machine
        {
            Site = site.Id,
            Data = new MachineData { Id = "counter", Name = "Shop Counter", Function = TownBuildings.ShopFunction, HasInventory = true },
            Storage = new Inventory(),
        });

        world.Commands.Enqueue(new ExchangeCommand(-1, site.Id, 0, 0, 0, 0) { Tick = pausedAt });
        world.ApplyPausedInterfaceCommands();

        var view = world.Snapshot.Viewer.Exchange;
        Assert.Equal(pausedAt, world.Tick);
        Assert.NotNull(view);
        Assert.True(view.Shop);
        Assert.False(view.SellToTownsfolk);

        int toggleRow = -1;
        for (int i = 0; i < view.Rows.Count; i++)
        {
            if (view.Rows[i].Kind == ExchangeRowKind.ShopTownsfolkToggle)
            {
                toggleRow = i;
                break;
            }
        }
        Assert.True(toggleRow >= 0);

        world.Commands.Enqueue(new ExchangeCommand(-1, "", view.Revision, toggleRow, 0, 0) { Tick = pausedAt });
        world.ApplyPausedInterfaceCommands();

        var updated = world.Snapshot.Viewer.Exchange;
        Assert.Equal(pausedAt, world.Tick);
        Assert.NotNull(updated);
        Assert.True(updated.SellToTownsfolk);
        Assert.True(world.Players.Exchange.SellsToTownsfolk(world, site));
    }
}
