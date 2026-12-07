using System.Numerics;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Gameplay;
using Meitou.Data.Ogre;
using Meitou.Data.Ui;
using Meitou.Game;
using Meitou.Game.Building;
using Meitou.Game.Host;
using Meitou.Game.Host.Input;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Gpu.Core;
using Meitou.Game.Rendering.Ui;
using Meitou.Game.Ui.Hud;
using Meitou.Game.Ui.Kit;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;
using Meitou.Tests.Simulation;

namespace Meitou.Tests.Ui;

/// <summary>
/// Exercises the GPU Meitou docks, rather than the fallback MyGUI HUD returned when no composer is installed.
/// </summary>
[Collection("StageClock")]
public class NativeBuildingHudTests
{
    /// <summary>
    /// Selecting a for-sale building exposes a native purchase button; cancellation and confirmation retain the shared purchase rules.
    /// </summary>
    [Theory, Slow]
    [InlineData(false)]
    [InlineData(true)]
    public void Native_inspector_can_buy_the_selected_building(bool withCharacter)
    {
        using var rig = new Rig();
        if (withCharacter)
        {
            var world = rig.Session.World;
            var character = world.Characters.Spawn(new() { Position = Vector3.Zero }, new() { Name = "Player", IsPlayer = true }, 0);
            world.Player.Selection.Add(character);
            world.RunTick();
            Assert.NotNull(rig.Ui.Lead());
        }

        var inspector = new InspectorDock();
        var placement = new HudLayoutConfig().GetOrCreate(HudLayoutConfig.LeftInspectorId);
        void Draw() => rig.Draw(() => inspector.Draw(rig.Canvas, rig.Ui, placement, 1600, 900, 1, true, false));
        void Buy()
        {
            Draw();
            Assert.True(inspector.LastBounds.Width > 0);
            rig.Input.FocusedId = 0;
            rig.Input.FocusNext(false);
            Assert.True(rig.Input.OnKey(Key.Enter, false, false));
            Draw();
            Assert.Contains(rig.Ui.UiFrame, c => c.Caption == "Do you want to buy this building for c.4,800?");
        }

        Buy();
        rig.ClickConfirmation("ButtonB");
        rig.Session.World.RunTick();
        Assert.Equal(10000, rig.Session.World.Player.Money);

        Buy();
        rig.ClickConfirmation("ButtonA");
        rig.Session.World.RunTick();
        Draw();
        Assert.Equal(5200, rig.Session.World.Player.Money);
        Assert.True(rig.Session.CurrentSnapshot.InspectedBuilding!.Owned);
        Assert.Null(rig.Session.CurrentSnapshot.InspectedBuilding.SalePrice);
        Assert.Contains(rig.Ui.BuildingSelection.BuildingLines(rig.Focus).Stats, l => l.Action == "meitou:building-public");
        bool? wasPublic = rig.Session.CurrentSnapshot.InspectedBuilding.Public;
        rig.Input.FocusedId = 0;
        rig.Input.FocusNext(false);
        Assert.True(rig.Input.OnKey(Key.Enter, false, false));
        Draw();
        rig.Session.World.RunTick();
        Assert.NotEqual(wasPublic, rig.Session.CurrentSnapshot.InspectedBuilding.Public);
    }

    /// <summary>
    /// An unowned town has no card; buying property enables it, leaving hides it, and a player outpost also enables it.
    /// </summary>
    [Fact, Slow]
    public void Outpost_card_tracks_owned_property_and_camera_location()
    {
        using var rig = new Rig();
        var dock = new OutpostDock();
        var placement = new HudLayoutConfig().GetOrCreate(HudLayoutConfig.OutpostId);
        void Draw()
        {
            _ = rig.Ui.UiFrame;
            rig.Draw(() => dock.Draw(rig.Canvas, rig.Ui, placement, 1600, 900, 1));
        }

        rig.Session.Camera.Place(new Vector2(100, 100), 0, 45, 500);
        Draw();
        Assert.Equal(default, dock.LastBounds);
        rig.Session.World.Commands.Enqueue(new BuyBuilding(rig.Focus.Instance, 4800) { Tick = rig.Session.World.Tick });
        rig.Session.World.RunTick();
        Draw();
        Assert.True(dock.LastBounds.Width > 0);
        Assert.True(rig.Ui.TownPanel.ActiveTown()!.Number < 0);
        Assert.False(rig.Ui.FaithfulScreens.IsOpen("town"));

        rig.Session.Camera.Place(new Vector2(100000, 100000), 0, 45, 500);
        Draw();
        Assert.Equal(default, dock.LastBounds);
        var outpost = rig.Session.World.Buildings.AddTown(new Vector3(100000, 0, 100000), rig.Session.World.Player.Faction);
        rig.Session.World.RunTick();
        Draw();
        Assert.True(dock.LastBounds.Width > 0);
        Assert.Equal(outpost.Number, rig.Ui.TownPanel.ActiveTown()!.Number);
    }

    /// <summary>
    /// A synthetic for-sale ruin with real UI assets, input and Vulkan rendering to an off-screen target.
    /// </summary>
    sealed class Rig : IDisposable
    {
        /// <summary>
        /// Vulkan device and context used by the native kit.
        /// </summary>
        internal readonly VulkanDevice Device;
        /// <summary>
        /// Owns the GPU resources used by the kit renderer and target.
        /// </summary>
        readonly GpuContext _gpu;
        /// <summary>
        /// Native kit batch renderer.
        /// </summary>
        readonly MeitouUiRenderer _renderer;
        /// <summary>
        /// Off-screen colour attachment for each draw.
        /// </summary>
        readonly GpuTexture _target;
        /// <summary>
        /// Test world's session.
        /// </summary>
        internal readonly WorldSession Session;
        /// <summary>
        /// Shared UI selection, confirmation and town state.
        /// </summary>
        internal readonly PlayerInterface Ui;
        /// <summary>
        /// Native widget input exercised by the tests.
        /// </summary>
        internal readonly KitInput Input = new();
        /// <summary>
        /// Native drawing canvas.
        /// </summary>
        internal readonly KitCanvas Canvas;
        /// <summary>
        /// Selected ruin being offered for sale.
        /// </summary>
        internal readonly BuildingSelection.SelectedBuilding Focus;

        /// <summary>
        /// Creates a world with no player characters, so building inspection cannot depend on a lead character.
        /// </summary>
        internal Rig()
        {
            var install = GameInstall.Locate();
            Assert.SkipWhen(install is null, "No Kenshi install configured");
            try
            {
                Device = VulkanDevice.Create(new VulkanDeviceOptions { Validation = false });
            }
            catch (Exception e) when (e is VulkanException or DllNotFoundException or EntryPointNotFoundException
                or Silk.NET.Core.Loader.SymbolLoadingException)
            {
                Assert.Skip("No Vulkan 1.3 device: " + e.Message);
                throw;
            }

            _gpu = new GpuContext(Device);
            var (data, house) = HousePurchaseTests.Setup(destroyed: true);
            Session = new WorldSession(Vector3.Zero, (-100, -100, 100, 100), (_, _) => 0,
                systems: [new PlayerSystem(), new PopulationSystem(data),
                    new LockSystem(GameConstants.FromDatabase(data.Db), BodyOptions.Default), new ProductionSystem(data)]);
            Session.World.Player.Faction = data.PlayerFaction;
            Session.World.Player.Money = 10000;
            Session.World.Fixtures.RegisterSite(Session.World, data, 0);
            var resources = OgreScriptResources.ForInstall(install, LoadOrder.FromInstall(install));
            Ui = new PlayerInterface(Session, (_, _) => 0, c => c.Position) { Width = 1600, Height = 900, FactionName = _ => "Nameless" };
            Ui.LoadUi(UiMode.Meitou, name => resources.Find(name));
            Ui.Frontend.ConfigureFrontend(data.Db, () => [], "");
            Ui.BuildingSelection.BuildingData = id =>
                Data.Gameplay.Construction.BuildingBuildData.From(data.Db.Find(id)!) with { HasInterior = true };
            Ui.BuildingSelection.BuildTarget = id => Ui.BuildingSelection.BuildingData(id)?.Target;
            Focus = new("House", null, "Owner", "Town", null, house.Key, house.Position, null, Record: house.BuildingId, Destroyed: true);
            Ui.BuildingSelection.SetBuilding(Focus);
            Session.World.RunTick();
            _renderer = new MeitouUiRenderer(_gpu, Ui.UiResources, name => resources.Find(name));
            Canvas = new KitCanvas(_renderer, new UiTokens(), new KitMotion(), Input);
            _target = _gpu.CreateTexture(new TextureDesc(InternalFormat.Rgba8, 1600, 900, Use: TextureUse.ColourTarget));
        }

        /// <summary>
        /// Draws and submits a native dock, then clears one-shot input for the next frame.
        /// </summary>
        internal void Draw(Action draw)
        {
            Input.BeginFrame(Vector2.Zero, 1, false);
            _renderer.BeginFrame(1600, 900);
            draw();
            _renderer.Flush(_target);
            _gpu.Finish();
            Input.EndFrame();
        }

        /// <summary>
        /// Clicks the shared confirmation dialog as a player would.
        /// </summary>
        internal void ClickConfirmation(string name)
        {
            var button = Ui.UiFrame.Single(c => c.Name == name);
            var point = new Vector2(button.Bounds.X + button.Bounds.Width / 2, button.Bounds.Y + button.Bounds.Height / 2);
            Ui.MouseDown(MouseButton.Left, point, false);
            Ui.MouseUp(MouseButton.Left, point, false);
        }

        /// <summary>
        /// Releases UI, renderer, world and GPU resources in ownership order.
        /// </summary>
        public void Dispose()
        {
            Ui.DisposeUi();
            _renderer.Dispose();
            _target.Dispose();
            Session.Dispose();
            _gpu.Dispose();
            Device.Dispose();
        }
    }
}
