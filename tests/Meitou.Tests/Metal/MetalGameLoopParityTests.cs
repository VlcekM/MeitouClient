using System.Numerics;
using Meitou.Game;
using Meitou.Game.Host;
using Meitou.Game.Rendering.Characters;
#if MEITOU_METAL
using SilkKey = Silk.NET.Input.Key;
#endif

namespace Meitou.Tests.Metal;

/// <summary>
/// Regression tests for the shared boot, display-override preservation and Metal input rules fixed for <c>MetalGameLoop</c> parity.
/// Cross-platform rules run on every OS; Metal-specific helpers compile under <c>MEITOU_METAL</c>.
/// </summary>
public class MetalGameLoopParityTests
{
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

#if MEITOU_METAL
    /// <summary>
    /// <see cref="MetalGameLoop.TextTakesKeys"/> enables Command editing and key repeat for every text input context (including UI editing /
    /// multiplayer chat, ReplaysDialog search/rename, and Photo Mode text fields) and returns false when none is active.
    /// </summary>
    [Theory]
    [InlineData(false, false, false, false, false, false, false, false)]
    [InlineData(true, false, false, false, false, false, false, true)]
    [InlineData(false, true, false, false, false, false, false, true)]
    [InlineData(false, false, true, false, false, false, false, true)]
    [InlineData(false, false, false, true, false, false, false, true)]
    [InlineData(false, false, false, false, true, false, false, true)]
    [InlineData(false, false, false, false, false, true, false, true)]
    [InlineData(false, false, false, false, false, false, true, true)]
    public void MetalGameLoop_TextTakesKeys_covers_every_text_input_context(bool consoleOpen, bool settingsModal, bool uiEditing,
        bool replaysTyping, bool photoTakesText, bool debugMenuTakesText, bool sandboxPickerOpen, bool expected)
    {
        Assert.Equal(expected, MetalGameLoop.TextTakesKeys(consoleOpen, settingsModal, uiEditing, replaysTyping, photoTakesText,
            debugMenuTakesText, sandboxPickerOpen));
    }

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
#endif
}
