using System.Globalization;
using Meitou.Game.DevTools.Benchmark;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Overlays;
using Meitou.Game.Settings;

namespace Meitou.Game.Host;

/// <summary>
/// The settings of a run with a picture, the same whichever renderer draws it: the vsync, frame limit and full screen it starts with, the settings
/// menu over the live world, the saved settings and the command line's applied at start, and the save at the end. What only one renderer has comes
/// through <see cref="IGameRenderer"/>; the menu's links to the rest of the game are <see cref="SettingsLink"/>'s.
/// </summary>
sealed class SettingsHost(GameHost host)
{
    #region Display choices

    /// <summary>
    /// A headless run's frame limit unless <c>--fps-limit</c> gives one.
    /// </summary>
    const int HeadlessFpsLimit = 30;

    /// <summary>
    /// The vsync and full screen the run started with, then as last saved: only a change is saved (<see cref="SettingsLink.SaveDisplayChoices"/>).
    /// </summary>
    bool _savedVSync, _savedFullScreen;

    /// <summary>
    /// The frame limit the run started with, then as last saved, as <see cref="_savedVSync"/>.
    /// </summary>
    int _savedFpsLimit;

    /// <summary>
    /// The frame limit in use without vsync (0: unlimited), which the Frame limit row changes.
    /// </summary>
    internal int FpsLimit { get; private set; }

    /// <summary>
    /// Full screen as the run started, which the loop sets with its window, then as last saved.
    /// </summary>
    internal bool StartedFullScreen { get => _savedFullScreen; set => _savedFullScreen = value; }

    /// <summary>
    /// Takes the frame limit and the vsync the run starts with, the command line's before the saved ones (headless: no vsync), and returns the vsync
    /// for the display about to be made.
    /// </summary>
    internal bool StartPacing()
    {
        bool headless = host.WorldOptions.Headless;
        _savedFpsLimit = host.GameOptions.FpsLimit ?? (headless ? HeadlessFpsLimit : host.Config.FpsLimit);
        FpsLimit = _savedFpsLimit;

        _savedVSync = !headless && (host.GameOptions.VSync ?? host.Config.VSync);
        return _savedVSync;
    }

    #endregion

    #region Menu

    /// <summary>
    /// The renderer that draws the run, from <see cref="Start"/>.
    /// </summary>
    IGameRenderer _renderer = null!;

    /// <summary>
    /// Shift+F1's switch of every look switch between Faithful and Meitou.
    /// </summary>
    MeitouToggle _meitou = null!;

    /// <summary>
    /// The settings menu; null before <see cref="Start"/> and without an overlay to draw it.
    /// </summary>
    internal SettingsMenu? Menu { get; private set; }

    /// <summary>
    /// The Faithful / Meitou switches of the look over the live renderer (<see cref="WorldFrame.LiveSwitches"/>).
    /// </summary>
    internal IReadOnlyList<Enhancement> Switches { get; private set; } = [];

    /// <summary>
    /// Makes the menu over <paramref name="renderer"/>'s live values, drawn with <paramref name="overlay"/> (null: no menu), and applies the saved
    /// settings and the command line's; once the world and the interface exist. False when the run has to end: a benchmark without the menu, which
    /// sets its tier.
    /// </summary>
    internal bool Start(DebugOverlay? overlay, IGameRenderer renderer)
    {
        _renderer = renderer;
        Switches = WorldFrame.LiveSwitches(host.WorldOptions, () => host.Gpu, () => host.Camera, () => host.Render);
        _meitou = new MeitouToggle(Switches);
        _runOnly = RunOnlySettings.Keys(Switches);
        _presetRunOnly = RunOnlySettings.LeavesPresetAlone(Switches, _runOnly);
        if (overlay is not null) CreateMenu(overlay);

        SettingsLink.ApplyUserConfig(host, host.Player);
        return ApplyStartSettings();
    }

    /// <summary>
    /// Every look switch Faithful, or back as they were (Shift+F1); returns the console line saying which.
    /// </summary>
    internal string ToggleMeitou()
    {
        string line = _meitou.Toggle();
        host.Config.FaithfulLook = !_meitou.On;
        return line;
    }

    /// <summary>
    /// The menu over the shared panel's values and the renderer's own, linked to the game.
    /// </summary>
    void CreateMenu(DebugOverlay overlay)
    {
        var values = WorldFrame.CreateSettingsPanel(overlay, host.Gpu, host.Render,
            getHour: () => (float)host.Session.Clock.HourOfDay, setHour: SetHour,
            getVSync: () => _renderer.VSync, setVSync: v => _renderer.VSync = v,
            getFullScreen: () => _renderer.FullScreen, setFullScreen: _renderer.SetFullScreen,
            switches: Switches, displaySliders: _renderer.DisplaySliders(), has: _renderer.Has);
        var frameLimit = new Slider("Frame limit", 0, 360, () => FpsLimit, v => FpsLimit = (int)MathF.Round(v), "0",
            Text: v => v <= 0 ? "Unlimited" : $"{v:0} fps");

        Menu = new SettingsMenu(host.Player, values, host.Session.Bindings, Save, frameLimit, host.Config);
        _renderer.ConnectSettings(Menu);
        SettingsLink.Connect(Menu, host);
    }

    /// <summary>
    /// Sets the world's hour; a duel, which holds its own, holds the new one.
    /// </summary>
    void SetHour(float hour)
    {
        host.Session.Clock.SetHourOfDay(hour);
        if (host.Duel.IsDuel) host.Duel.HeldHour = hour;
    }

    #endregion

    #region Start settings

    /// <summary>
    /// The keys this run leaves as saved (<see cref="RunOnlySettings.Keys"/>).
    /// </summary>
    HashSet<string> _runOnly = [];

    /// <summary>
    /// The command line overrides a switch or quality-preset key for this run (<see cref="RunOnlySettings.LeavesPresetAlone"/>): the saved quality
    /// preset is left as saved.
    /// </summary>
    bool _presetRunOnly;

    /// <summary>
    /// The saved look (<see cref="UserConfig.FaithfulLook"/>), Given when <c>--meitou</c> / <c>--faithful</c> chose this run's
    /// (<see cref="ApplyCommandLineLook"/>): written back in its place.
    /// </summary>
    (bool? Look, bool Given) _savedLook;

    /// <summary>
    /// The saved simulation downshift (<see cref="UserConfig.Downshift"/>, which a quality tier sets too) when <c>--benchmark-baseline</c> set its
    /// tier's for this run: written back in its place. Null: the one in use is saved.
    /// </summary>
    bool? _savedDownshift;

    /// <summary>
    /// <c>--low-end</c>, <c>--benchmark-baseline</c> and <c>--benchmark</c> are presets for this run: the saved sliders and switches would undo them,
    /// so they are left as saved.
    /// </summary>
    bool LeavesGraphicsSaved =>
        host.GameOptions.LowEnd || host.GameOptions.BenchmarkBaseline || host.GameOptions.Benchmark is not null;

    /// <summary>
    /// The saved sliders, the look the command line chose, the saved switches and preset, then a benchmark's settings; false when those could not be
    /// set.
    /// </summary>
    bool ApplyStartSettings()
    {
        var restored = LeavesGraphicsSaved ? null : Menu;
        if (restored is not null) ApplySavedSliders(restored);
        ApplyCommandLineLook();
        if (restored is not null) ApplySavedSwitches(restored);

        if (host.GameOptions.BenchmarkBaseline)
        {
            _savedDownshift = host.Config.Downshift;
            Menu?.Tiers.ApplyBenchmarkBaseline();
        }

        bool ready = host.GameOptions.Benchmark is not { } tier || ApplyBenchmarkTier(tier);

        _renderer.SettingsApplied();
        if (Menu is not null) Console.WriteLine(Menu.Tiers.StartLine());
        return ready;
    }

    /// <summary>
    /// Whether the command line overrides the slider <paramref name="label"/> for this run, so neither the saved value nor the saved quality preset
    /// moves it.
    /// </summary>
    bool SliderOverridden(string label) =>
        _runOnly.Contains(label)
        || (host.WorldOptions.Post.Upscale.Explicit && WorldFrame.UpscalerSliders.Contains(label));

    /// <summary>
    /// The sliders as saved but for the technique choices: those set switches, so they come after them (<see cref="ApplySavedChoices"/>), and not at
    /// all when the command line chose the look (a saved GTAO choice would turn <c>--faithful</c>'s occlusion back on).
    /// </summary>
    void ApplySavedSliders(SettingsMenu menu)
    {
        foreach (var slider in menu.Sliders)
        {
            if (!WorldFrame.ChoiceSliders.Contains(slider.Label) && !SliderOverridden(slider.Label)
                && host.Config.Graphics.TryGetValue(slider.Label, out float saved))
            {
                slider.Set(Math.Clamp(saved, slider.Min, slider.Max));
            }
        }
    }

    /// <summary>
    /// The look as the command line chose it: Faithful or Meitou for "all", else read from the switches; the saved look stays saved
    /// (<see cref="Save"/>).
    /// </summary>
    void ApplyCommandLineLook()
    {
        if (CommandLineLook() is not (true, var faithfulLook)) return;

        _savedLook = (host.Config.FaithfulLook, true);
        host.Config.FaithfulLook = faithfulLook;
    }

    /// <summary>
    /// The look the command line chose: Given when <c>--meitou</c> or <c>--faithful</c> is on it; Faithful by the last <c>all</c> (<c>--faithful
    /// all</c> true, <c>--meitou all</c> false), null when only some switches are named (the menu then reads the look from the switches without
    /// saving it).
    /// </summary>
    static (bool Given, bool? Faithful) CommandLineLook()
    {
        var args = Environment.GetCommandLineArgs();
        bool given = false;
        bool? faithful = null;
        for (int i = 0; i + 1 < args.Length; i++)
        {
            if (args[i] is not ("--meitou" or "--faithful")) continue;

            given = true;
            if (args[i + 1].Split(',', StringSplitOptions.TrimEntries).Contains("all")) faithful = args[i] == "--faithful";
        }

        return (given, faithful);
    }

    /// <summary>
    /// The switches as saved but those the command line sets (<see cref="RunOnlySettings.Keys"/>), then the saved preset (one the launcher chose,
    /// or High on a fresh/reset config) unless <c>--meitou</c> / <c>--faithful</c> chose switches: it would move them. With a saved Faithful look the
    /// switches the file does not have are Faithful too (<see cref="LookPresets.StartFaithful"/>).
    /// </summary>
    void ApplySavedSwitches(SettingsMenu menu)
    {
        foreach (var toggle in menu.Toggles)
        {
            if (SavedSwitch(toggle.Label) is { } saved && saved != toggle.Get()) toggle.Set(saved);
        }

        bool? savedLook = _savedLook.Given ? _savedLook.Look : host.Config.FaithfulLook;
        if (savedLook == true) menu.LookPresets.StartFaithful(label => !SwitchOverridden(label) && SavedSwitch(label) is null);

        ApplySavedChoices(menu);
        if (!RunOnlySettings.SwitchesOnCommandLine(Environment.GetCommandLineArgs())) menu.Tiers.ApplySavedPreset(SliderOverridden);
    }

    /// <summary>
    /// Whether the command line sets the switch <paramref name="label"/> for this run.
    /// </summary>
    bool SwitchOverridden(string label) => _runOnly.Contains(SettingsMenu.SwitchKey(label));

    /// <summary>
    /// The saved state of the switch <paramref name="label"/>; null when the file has none, or this run does not take it.
    /// </summary>
    bool? SavedSwitch(string label) =>
        !LookPresets.HiddenSwitch(label) && !SwitchOverridden(label)
        && host.Config.Graphics.TryGetValue(SettingsMenu.SwitchKey(label), out float saved)
            ? saved >= 0.5f
            : null;

    /// <summary>
    /// The technique choices after the switches they stand for: the launcher writes the choice alone, and it wins (a file of switches only keeps
    /// them).
    /// </summary>
    void ApplySavedChoices(SettingsMenu menu)
    {
        foreach (var choice in menu.Sliders.Where(s => WorldFrame.ChoiceSliders.Contains(s.Label) && !_runOnly.Contains(s.Label)))
        {
            if (host.Config.Graphics.TryGetValue(choice.Label, out float saved) && MathF.Round(saved) != MathF.Round(choice.Get()))
                choice.Set(Math.Clamp(saved, choice.Min, choice.Max));
        }
    }

    /// <summary>
    /// <c>--benchmark</c>'s tier over the default settings, and the hash of what it set for result.json; false without the settings menu, which sets
    /// it.
    /// </summary>
    bool ApplyBenchmarkTier(int tier)
    {
        if (Menu is null)
        {
            Console.Error.WriteLine("--benchmark: no settings panel to set the tier with; the run stops");
            return false;
        }

        Menu.Tiers.ApplyBenchmarkTier(tier);
        var settings = Menu.Sliders.Select(s => (s.Label, s.Get().ToString("R", CultureInfo.InvariantCulture)))
            .Concat(Menu.Toggles.Select(t => (SettingsMenu.SwitchKey(t.Label), t.Get() ? "on" : "off")));
        host.PlayBench.Applied = BenchmarkSpec.AppliedHash(settings);
        return true;
    }

    #endregion

    #region Saving

    /// <summary>
    /// The settings into meitou.user.json; the command line's window and vsync overrides, and what it sets for one run (<see cref="_runOnly"/>,
    /// <see cref="_savedLook"/>, <see cref="_savedDownshift"/>), stay this run's.
    /// </summary>
    internal void Save()
    {
        host.Modding.FlushLuaSettings();
        SettingsLink.SaveDisplayChoices(host.Config, _renderer.VSync, ref _savedVSync, FpsLimit, ref _savedFpsLimit, _renderer.FullScreenChosen,
            ref _savedFullScreen);
        if (Menu is not null && !LeavesGraphicsSaved) SaveGraphics(Menu);

        host.Config.Bindings = host.Session.Bindings.ToDictionary();
        host.Config.ModBindings = host.Session.Bindings.ModChanges(host.Config.ModBindings);
        if (host.Player is { } player && (!host.GameOptions.LowEnd || player.UiMode != Data.Ui.UiMode.Faithful))
            host.Config.UiMode = player.UiMode;   // --low-end's Faithful UI is for the run

        SaveConfig();
    }

    /// <summary>
    /// The sliders, switches and quality preset into the config, but for what the command line or the control channel's <c>gfx</c> set for this run.
    /// </summary>
    void SaveGraphics(SettingsMenu menu)
    {
        var channelSet = host.AgentGraphics.GfxRunOnly;
        foreach (var slider in menu.Sliders)
        {
            if (!_runOnly.Contains(slider.Label) && !channelSet.Contains(slider.Label)) host.Config.Graphics[slider.Label] = slider.Get();
        }

        foreach (var toggle in menu.Toggles)
        {
            if (!SwitchOverridden(toggle.Label) && !channelSet.Contains(toggle.Label))
                host.Config.Graphics[SettingsMenu.SwitchKey(toggle.Label)] = toggle.Get() ? 1 : 0;
        }

        if (!_presetRunOnly) menu.Tiers.SavePreset();
    }

    /// <summary>
    /// Writes meitou.user.json with the saved look and downshift in place of those the command line chose for this run (<see cref="_savedLook"/>,
    /// <see cref="_savedDownshift"/>).
    /// </summary>
    void SaveConfig()
    {
        var config = host.Config;
        var (runLook, runDownshift) = (config.FaithfulLook, config.Downshift);
        if (_savedLook.Given) config.FaithfulLook = _savedLook.Look;
        config.Downshift = _savedDownshift ?? runDownshift;

        config.Save();
        (config.FaithfulLook, config.Downshift) = (runLook, runDownshift);
    }

    #endregion
}
