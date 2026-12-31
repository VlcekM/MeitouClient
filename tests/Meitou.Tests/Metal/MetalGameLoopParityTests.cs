using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Meitou.Content;
using Meitou.Game;
using Meitou.Game.Host;
using Meitou.Game.Host.Input;
using Meitou.Game.Rendering.Characters;
using Meitou.Game.Rendering.Frame;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Session;
#if MEITOU_METAL
using SilkKey = Silk.NET.Input.Key;
#endif

namespace Meitou.Tests.Metal;

/// <summary>
/// Regression tests for the shared boot, display-override preservation, camera/preview parity and Metal input/visibility rules fixed for
/// <c>MetalGameLoop</c> parity. Cross-platform rules run on every OS; Metal-specific helpers compile under <c>MEITOU_METAL</c>.
/// </summary>
public class MetalGameLoopParityTests
{
    #region Shared host parity

    /// <summary>
    /// <see cref="GameBoot.ApplyPlayerConfig"/> transfers every gameplay and interface setting from <see cref="UserConfig"/>, including the fields
    /// Metal previously omitted (such as <c>AutoOpenBags</c>, <c>SingleplayerMapPins</c>, <c>ShowNames</c>, <c>BigHeadMode</c>, and
    /// <c>KeptStains</c>).
    /// </summary>
    [Fact]
    public void GameBoot_ApplyPlayerConfig_wires_all_gameplay_and_ui_settings()
    {
        bool prevKeptStains = GearBlood.KeptStains;
        bool prevBigHead = BigHeadMode.Enabled;
        bool prevWobble = BigHeadMode.Wobble;
        try
        {
            using var session = new WorldSession(Vector3.Zero, (-100, -100, 100, 100), (_, _) => 0);
            var player = new PlayerInterface(session, (_, _) => 0, c => c.Position);
            var config = new UserConfig
            {
                ShowNames = true,
                ShowModInformation = false,
                SingleplayerMapPins = true,
                DeselectBuildings = false,
                BoxSelectInspects = true,
                AttackMove = true,
                AutoOpenBags = true,
                FixLoadButton = false,
                KeptStains = true,
                BigHeadMode = true,
                BobbleheadWobble = false,
            };

            GameBoot.ApplyPlayerConfig(player, config, () => true);

            Assert.True(player.ShowNames);
            Assert.False(player.ShowModInformation);
            Assert.True(player.WorldMap.SingleplayerMapPins);
            Assert.False(player.BuildingSelection.DeselectBuildings);
            Assert.True(player.BoxSelectInspects);
            Assert.True(player.AttackMove);
            Assert.True(player.InventoryWindows.AutoOpenBags);
            Assert.False(player.Frontend.FixLoadButton);
            Assert.NotNull(player.MemoryWarning.GuardActive);
            Assert.True(player.MemoryWarning.GuardActive());
            Assert.True(GearBlood.KeptStains);
            Assert.True(BigHeadMode.Enabled);
            Assert.False(BigHeadMode.Wobble);
        }
        finally
        {
            GearBlood.KeptStains = prevKeptStains;
            BigHeadMode.Enabled = prevBigHead;
            BigHeadMode.Wobble = prevWobble;
        }
    }

    /// <summary>
    /// <see cref="SettingsLink.SaveDisplayChoices"/> leaves saved VSync, frame limit and full-screen values untouched when a run starts with
    /// command-line overrides (<c>--headless</c>, <c>--no-vsync</c>, <c>--fps-limit</c>, <c>--windowed</c>), and persists only values changed live.
    /// </summary>
    [Fact]
    public void SaveDisplayChoices_preserves_saved_values_under_run_overrides_until_changed_live()
    {
        var config = new UserConfig { VSync = true, FpsLimit = 144, FullScreen = true };

        // Simulated --headless / --no-vsync / --fps-limit 30 / --windowed startup baseline.
        bool savedVSync = false;
        int initialFpsLimit = 30;
        bool savedFullScreen = false;

        SettingsLink.SaveDisplayChoices(config, vsync: false, ref savedVSync, fpsLimit: 30, ref initialFpsLimit, fullScreen: false,
            ref savedFullScreen);

        Assert.True(config.VSync);
        Assert.Equal(144, config.FpsLimit);
        Assert.True(config.FullScreen);

        // Changing VSync and FpsLimit live persists only those changes and updates the baseline.
        SettingsLink.SaveDisplayChoices(config, vsync: true, ref savedVSync, fpsLimit: 60, ref initialFpsLimit, fullScreen: false,
            ref savedFullScreen);

        Assert.True(config.VSync);
        Assert.Equal(60, config.FpsLimit);
        Assert.True(config.FullScreen);
        Assert.True(savedVSync);
        Assert.Equal(60, initialFpsLimit);

        // Toggling VSync off live now persists the change to config.VSync and updates savedVSync.
        SettingsLink.SaveDisplayChoices(config, vsync: false, ref savedVSync, fpsLimit: 60, ref initialFpsLimit, fullScreen: false,
            ref savedFullScreen);

        Assert.False(config.VSync);
        Assert.False(savedVSync);

        // A later save with no further live changes is a no-op (even if config was edited externally).
        config.FpsLimit = 120;
        SettingsLink.SaveDisplayChoices(config, vsync: false, ref savedVSync, fpsLimit: 60, ref initialFpsLimit, fullScreen: false,
            ref savedFullScreen);
        Assert.Equal(120, config.FpsLimit);
    }

    /// <summary>
    /// <see cref="CameraSync.SendView"/> skips <see cref="CameraViewCommand"/> on sessions without a local world (remote replicas and replays) and
    /// enqueues it on a local <see cref="WorldSession"/>.
    /// </summary>
    [Fact]
    public void CameraSync_SendView_skips_sessions_without_world_and_enqueues_on_WorldSession()
    {
        var host = MakeMinimalHost(drawDistance: 2500f);
        var sync = new CameraSync(host);

        using var remote = new RecordingRemoteSession();
        host.Session = remote;
        sync.SendView();
        Assert.Empty(remote.Enqueued);

        using var local = new WorldSession(Vector3.Zero, (-100, -100, 100, 100), (_, _) => 0);
        host.Session = local;
        sync.SendView();
        var sent = local.World.Commands.LastDue<CameraViewCommand>(local.CommandTick);
        Assert.NotNull(sent);
        Assert.Equal(2500f, sent.NpcRange);
    }

    /// <summary>
    /// <see cref="WorldFrameRunner.SyncPreviewLook"/> updates <see cref="CharacterRenderer.Look"/> and returns cleanly when
    /// <see cref="GameHost.Player"/> is null (for example a Metal still run without a HUD).
    /// </summary>
    [Fact]
    public void WorldFrameRunner_SyncPreviewLook_updates_look_without_throwing_when_player_is_null()
    {
        var host = MakeMinimalHost(drawDistance: 2000f);
        host.WorldOptions.Post.Exposure = 1.35f;
        host.Player = null!;

        var runner = new WorldFrameRunner(host);
        runner.SyncPreviewLook();

        Assert.Equal(PreviewLook.Of(host.WorldOptions.Post), host.Gpu.Characters!.Look);
    }

    /// <summary>
    /// Minimal <see cref="GameHost"/> holding only the non-GPU services needed by <see cref="CameraSync"/> and <see cref="WorldFrameRunner"/>.
    /// </summary>
    static GameHost MakeMinimalHost(float drawDistance)
    {
        var install = (GameInstall)RuntimeHelpers.GetUninitializedObject(typeof(GameInstall));
        var host = new GameHost(install, null!, null!, new WorldOptions(), new GameOptions(), new UserConfig(), null)
        {
            Camera = new WorldCamera(),
            Gpu = (WorldGpu)RuntimeHelpers.GetUninitializedObject(typeof(WorldGpu)),
        };
        host.Battle = new(host);
        host.Duel = new(host);
        var characters = (CharacterRenderer)RuntimeHelpers.GetUninitializedObject(typeof(CharacterRenderer));
        var portraitShown = typeof(CharacterRenderer).GetField("_portraitShown", BindingFlags.Instance | BindingFlags.NonPublic)!;
        portraitShown.SetValue(characters, Activator.CreateInstance(portraitShown.FieldType));
        characters.DrawDistance = drawDistance;
        host.Gpu.Characters = characters;
        return host;
    }

    /// <summary>
    /// Read-only <see cref="ClientSession"/> without a local world (<see cref="ClientSession.HasWorld"/> is false) that records any enqueued command.
    /// </summary>
    sealed class RecordingRemoteSession() : ClientSession(Vector3.Zero, (-100, -100, 100, 100), (_, _) => 0, 30, null)
    {
        /// <summary>
        /// Commands handed to <see cref="Enqueue"/>.
        /// </summary>
        public List<SimCommand> Enqueued { get; } = [];

        /// <inheritdoc/>
        public override void Dispose()
        {
        }

        /// <inheritdoc/>
        public override int AdvanceSimulation(double realSeconds) => 0;

        /// <inheritdoc/>
        protected override void TakeClockActions(ActionState actions)
        {
        }

        /// <inheritdoc/>
        public override IWalkability Walkability => throw new NotSupportedException();

        /// <inheritdoc/>
        public override bool InsideCutRoom(Vector3 at) => false;

        /// <inheritdoc/>
        public override (IReadOnlyList<FactionInfoLine> Contracts, IReadOnlyList<FactionInfoLine> Events) FactionInfo(
            Func<int, string?> factionName) => ([], []);

        /// <inheritdoc/>
        public override bool Luckyren { get; set; }

        /// <inheritdoc/>
        public override int GroundItemLimit { set { } }

        /// <inheritdoc/>
        public override bool InteriorLampsAllDay { set { } }

        /// <inheritdoc/>
        public override WorldSnapshot CurrentSnapshot => WorldSnapshot.Empty;

        /// <inheritdoc/>
        public override WorldSnapshot PreviousSnapshot => WorldSnapshot.Empty;

        /// <inheritdoc/>
        public override long ShownTick => 0;

        /// <inheritdoc/>
        public override float SimulationAlpha => 0;

        /// <inheritdoc/>
        public override long Epoch => 1;

        /// <inheritdoc/>
        public override long CommandTick => 1;

        /// <inheritdoc/>
        public override ISessionEvents Events => throw new NotSupportedException();

        /// <inheritdoc/>
        public override void Enqueue(SimCommand command) => Enqueued.Add(command);

        /// <inheritdoc/>
        public override SimulationClock Simulation => throw new NotSupportedException();

        /// <inheritdoc/>
        public override GameClock Clock => throw new NotSupportedException();

        /// <inheritdoc/>
        public override void RequestSpeed(double speed)
        {
        }

        /// <inheritdoc/>
        public override void RequestPause()
        {
        }

        /// <inheritdoc/>
        public override void RequestTogglePause()
        {
        }

        /// <inheritdoc/>
        public override bool MenuPauseRequested { get; set; }

        /// <inheritdoc/>
        public override bool PausesForWindows => false;

        /// <inheritdoc/>
        public override CharacterId Pointed { get; set; }

        /// <inheritdoc/>
        public override Vector3? HighlightCentre { get; set; }

        /// <inheritdoc/>
        public override IReadOnlyList<string> ShownMachines { get; set; } = [];

        /// <inheritdoc/>
        public override bool AllSelectedGrids { get; set; }

        /// <inheritdoc/>
        public override Vector3? ViewEye { get; set; }

        /// <inheritdoc/>
        public override IReadOnlySet<string>? ShownInteriors { get; set; }

        /// <inheritdoc/>
        public override bool StorageLevelsApply { get; set; }

        /// <inheritdoc/>
        public override Func<(float Near, float Gigantic)?>? NearReach { get; set; }

        /// <inheritdoc/>
        public override bool FormationDrag { get; set; }

        /// <inheritdoc/>
        public override bool SquadFormations { get; set; }
    }

    #endregion

#if MEITOU_METAL
    #region Metal loop predicates

    /// <summary>
    /// <see cref="MetalGameLoop.KeyRepeats"/> repeats erase and navigation keys while a text field or the debug menu is active, and never repeats
    /// movement or non-editing keys or during plain gameplay.
    /// </summary>
    [Theory]
    [InlineData(SilkKey.Backspace, true, false, true)]
    [InlineData(SilkKey.Delete, true, false, true)]
    [InlineData(SilkKey.Left, true, false, true)]
    [InlineData(SilkKey.Right, true, false, true)]
    [InlineData(SilkKey.Up, true, false, true)]
    [InlineData(SilkKey.Down, true, false, true)]
    [InlineData(SilkKey.Up, false, true, true)]
    [InlineData(SilkKey.Down, false, true, true)]
    [InlineData(SilkKey.Backspace, false, false, false)]
    [InlineData(SilkKey.W, true, true, false)]
    [InlineData(SilkKey.Enter, true, true, false)]
    [InlineData(SilkKey.Escape, true, true, false)]
    public void MetalGameLoop_KeyRepeats_matches_text_and_debug_menu_matrix(SilkKey key, bool textHasKeys, bool debugMenuOpen, bool expected)
    {
        Assert.Equal(expected, MetalGameLoop.KeyRepeats(key, textHasKeys, debugMenuOpen));
    }

    /// <summary>
    /// <see cref="MetalGameLoop.IsRevealing"/> is true only while the loading screen is exiting over a finished scene with no active load, warm-up
    /// or sky arrival.
    /// </summary>
    [Theory]
    [InlineData(true, false, false, false, true)]
    [InlineData(false, false, false, false, false)]
    [InlineData(true, true, false, false, false)]
    [InlineData(true, false, true, false, false)]
    [InlineData(true, false, false, true, false)]
    public void MetalGameLoop_IsRevealing_matches_transition_state_matrix(bool screenExiting, bool sceneLoading, bool warming, bool skyArrival,
        bool expected)
    {
        Assert.Equal(expected, MetalGameLoop.IsRevealing(screenExiting, sceneLoading, warming, skyArrival));
    }

    /// <summary>
    /// <see cref="MetalGameLoop.IsUiShown"/> hides the HUD during covered transitions (such as a sky arrival or active scene load), allows it back
    /// during the final reveal, and keeps it hidden when F7 (<c>interfaceHidden</c>) or <c>--no-population</c> is set.
    /// </summary>
    [Theory]
    [InlineData(false, false, false, false, true)]
    [InlineData(false, false, true, false, false)]
    [InlineData(false, false, true, true, true)]
    [InlineData(true, false, false, false, false)]
    [InlineData(true, false, true, true, false)]
    [InlineData(false, true, false, false, false)]
    [InlineData(false, true, true, true, false)]
    public void MetalGameLoop_IsUiShown_matches_cover_and_reveal_matrix(bool interfaceHidden, bool noPopulation, bool covered, bool revealing,
        bool expected)
    {
        Assert.Equal(expected, MetalGameLoop.IsUiShown(interfaceHidden, noPopulation, covered, revealing));
    }

    #endregion
#endif
}
