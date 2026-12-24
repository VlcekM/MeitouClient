using System.Diagnostics;
using MoonSharp.Interpreter;

namespace Meitou.Lua;

/// <summary>
/// Descriptor for a discovered KenshiLua mod containing <c>scripts/init/*.lua</c>.
/// </summary>
public sealed record LuaModDescriptor(string ModId, string ModFolder, IReadOnlyList<string> InitScripts);

/// <summary>
/// Built-in KenshiLua compatibility runtime for Meitou.
/// Loads enabled mods that contain <c>scripts/init/*.lua</c> in load order into instruction-budgeted
/// MoonSharp sandboxes that share only <c>_G</c>, dispatches KenshiLua events each frame, and stays completely idle when
/// no enabled mods contain Lua scripts.
/// </summary>
public sealed class KenshiLuaHost : IDisposable
{
    #region Host state

    /// <summary>
    /// The engine abstraction the Lua API reads from and acts through.
    /// </summary>
    readonly ILuaWorldBridge _bridge;

    /// <summary>
    /// The HUD overlay state Lua widgets are written to; null when there is no overlay.
    /// </summary>
    readonly LuaHudState? _hud;

    /// <summary>
    /// The instruction budgets handed to every sandbox.
    /// </summary>
    readonly LuaLimits _limits;

    /// <summary>
    /// Where log lines go.
    /// </summary>
    readonly Action<string> _log;

    /// <summary>
    /// The discovered mods by id, whether running or not.
    /// </summary>
    readonly Dictionary<string, ModRuntime> _mods = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The script the running mods share; null until the first one starts.
    /// </summary>
    LuaRuntime? _runtime;

    /// <summary>
    /// The mods of <see cref="_mods"/> in load order (the order they were discovered in): the order they start, tick and get events in, as in
    /// KenshiLua, which walks the game's active mods.
    /// </summary>
    readonly List<ModRuntime> _loadOrder = [];

    /// <summary>
    /// Active file-system hot-reloader; null when hot-reload is disabled.
    /// </summary>
    LuaHotReloader? _hotReloader;

    /// <summary>
    /// Whether at least one KenshiLua mod is currently running.
    /// </summary>
    public bool HasRunningMods => _mods.Values.Any(m => m.Running);

    /// <summary>
    /// Creates a new KenshiLua runtime host.
    /// </summary>
    public KenshiLuaHost(
        ILuaWorldBridge bridge, LuaHudState? hud = null, LuaLimits? limits = null, Action<string>? log = null)
    {
        _bridge = bridge;
        _hud = hud;
        _limits = limits ?? new LuaLimits();
        _log = log ?? Console.WriteLine;
    }

    /// <summary>
    /// Returns all discovered Lua mods and their runtime status, in load order.
    /// </summary>
    public IReadOnlyList<(LuaModDescriptor Info, bool Running, string? Error)> List() =>
        _loadOrder.Select(m => (m.Info, m.Running, m.Error)).ToList();

    /// <summary>
    /// The mutable runtime state of one discovered mod.
    /// </summary>
    sealed class ModRuntime(LuaModDescriptor info)
    {
        /// <summary>
        /// The discovered mod this runtime belongs to.
        /// </summary>
        public LuaModDescriptor Info { get; set; } = info;

        /// <summary>
        /// The mod's sandbox while it runs; null otherwise.
        /// </summary>
        public LuaSandbox? Sandbox;

        /// <summary>
        /// Whether the mod is currently running.
        /// </summary>
        public bool Running;

        /// <summary>
        /// The last start or fault error; null when there is none.
        /// </summary>
        public string? Error;

        /// <summary>
        /// World actions the mod has enqueued in the current frame.
        /// </summary>
        public int ActionsThisTick;

        /// <summary>
        /// The name of the character the mod was last told was selected.
        /// </summary>
        public string? LastSelectedName;

        /// <summary>
        /// The buildings the mod has already been told about.
        /// </summary>
        public HashSet<string> SeenBuildings { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The click callbacks of the mod's HUD buttons by widget id.
        /// </summary>
        public Dictionary<string, DynValue> HudCallbacks { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The results of the mod's <c>require</c> calls by module name.
        /// </summary>
        public Dictionary<string, DynValue> RequireCache { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The GameData the mod last wrote in its serialise handlers or was handed from a save, as JSON; null when it holds nothing.
        /// </summary>
        public string? GameData;
    }

    #endregion

    #region Discovery

    /// <summary>
    /// Scans the given enabled mod folders, given in load order, for <c>scripts/init/*.lua</c> (skipping KenshiLua itself and reparse points).
    /// Returns the number of discovered Lua mods.
    /// </summary>
    public int DiscoverEnabledMods(IEnumerable<(string ModId, string ModFolder)> enabledMods)
    {
        int found = 0;
        foreach ((string modId, string modFolder) in enabledMods)
        {
            if (IsScannable(modId, modFolder) && TryDiscoverMod(modId, modFolder)) found++;
        }

        return found;
    }

    /// <summary>
    /// Whether a mod entry names a folder that exists and is not KenshiLua itself.
    /// </summary>
    static bool IsScannable(string modId, string modFolder)
    {
        if (string.IsNullOrWhiteSpace(modId) || string.IsNullOrWhiteSpace(modFolder)) return false;
        if (modId.Equals("KenshiLua", StringComparison.OrdinalIgnoreCase)) return false;

        return Directory.Exists(modFolder);
    }

    /// <summary>
    /// Registers the mod when its folder has init scripts; false when it has none or cannot be read.
    /// </summary>
    bool TryDiscoverMod(string modId, string modFolder)
    {
        try
        {
            if ((File.GetAttributes(modFolder) & FileAttributes.ReparsePoint) != 0) return false;

            List<string>? scripts = FindInitScripts(modFolder);
            if (scripts is null || scripts.Count == 0) return false;

            if (!_mods.ContainsKey(modId))
            {
                ModRuntime mod = new(new LuaModDescriptor(modId, modFolder, scripts));
                _mods[modId] = mod;
                _loadOrder.Add(mod);
            }

            return true;
        }
        catch (Exception)
        {
            // A mod folder that cannot be read is skipped.
            return false;
        }
    }

    /// <summary>
    /// The mod-relative paths of the non-reparse <c>scripts/init/*.lua</c> files in order; null when the init folder is missing or a reparse point.
    /// </summary>
    static List<string>? FindInitScripts(string modFolder)
    {
        string initDir = Path.Combine(modFolder, "scripts", "init");
        if (!Directory.Exists(initDir) || (File.GetAttributes(initDir) & FileAttributes.ReparsePoint) != 0) return null;

        return Directory.GetFiles(initDir, "*.lua")
            .Where(f => (File.GetAttributes(f) & FileAttributes.ReparsePoint) == 0)
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .Select(f => Path.GetRelativePath(modFolder, f).Replace('\\', '/'))
            .ToList();
    }

    #endregion

    #region Lifecycle

    /// <summary>
    /// Maximum world actions one mod may enqueue in a single frame (64 allows a character's periodic stat, organic-limb, and appearance pass
    /// to complete without truncation).
    /// </summary>
    public const int MaxActionsPerTick = 64;

    /// <summary>
    /// The seed of the next sandbox's deterministic random generator.
    /// </summary>
    ulong _seed = 7001;

    /// <summary>
    /// Starts all discovered enabled Lua mods in load order. One that does not start is left out with a log line; the others run.
    /// </summary>
    public IReadOnlyList<string> StartAll()
    {
        List<string> started = [];
        foreach (ModRuntime m in _loadOrder)
        {
            (bool ok, string message) = Start(m.Info.ModId);
            if (ok) started.Add(m.Info.ModId);
            else _log($"[Meitou.Lua:{m.Info.ModId}] not started: {message}");
        }

        return started;
    }

    /// <summary>
    /// Starts a single discovered Lua mod by id.
    /// </summary>
    public (bool Ok, string Message) Start(string modId)
    {
        if (!_mods.TryGetValue(modId, out ModRuntime? m)) return (false, $"unknown Lua mod '{modId}'");
        if (m.Running) return (true, $"Lua mod '{m.Info.ModId}' is already running");

        LuaSandbox sandbox = ResetForStart(m);
        string? failure = TryInstallApis(m, sandbox) ?? RunInitScripts(m, sandbox, modId);
        if (failure is not null) return (false, failure);

        m.Running = true;
        m.SeenBuildings.Clear();
        m.LastSelectedName = null;
        FirePlayerLoad(m);

        return (true, $"started Lua mod '{m.Info.ModId}' ({m.Info.InitScripts.Count} init script(s))");
    }

    /// <summary>
    /// Stops a running Lua mod, keeping its GameData for a later start, and removes all its HUD widgets.
    /// </summary>
    public (bool Ok, string Message) Stop(string modId)
    {
        if (!_mods.TryGetValue(modId, out ModRuntime? m)) return (false, $"unknown Lua mod '{modId}'");
        if (m.Running) CollectGameData(m);
        Halt(m);

        return (true, $"stopped Lua mod '{m.Info.ModId}'");
    }

    /// <summary>
    /// Drops the mod's sandbox, its HUD widgets and the state of its run; its GameData stays.
    /// </summary>
    void Halt(ModRuntime m)
    {
        _hud?.ClearMod("kl:" + m.Info.ModId);
        m.HudCallbacks.Clear();
        m.RequireCache.Clear();
        m.SeenBuildings.Clear();
        m.LastSelectedName = null;
        m.Sandbox = null;
        m.Running = false;
    }

    /// <summary>
    /// Stops all running Lua mods in load order and forgets what they shared on <c>_G</c>.
    /// </summary>
    public void StopAll()
    {
        foreach (ModRuntime m in _loadOrder) Stop(m.Info.ModId);

        _runtime = null;
    }

    /// <summary>
    /// Hot-reloads a discovered Lua mod from disk: re-scans <c>scripts/init/*.lua</c>,
    /// keeps its GameData, clears old HUD widgets, and restarts it cleanly in its place in the load order. What it shared on
    /// <c>_G</c> stays until its scripts set it again, as in KenshiLua.
    /// </summary>
    public (bool Ok, string Message) Reload(string modId)
    {
        if (!_mods.TryGetValue(modId, out ModRuntime? m)) return (false, $"unknown Lua mod '{modId}'");

        string folder = m.Info.ModFolder;
        if (m.Running) Stop(modId);

        if (FindInitScripts(folder) is { Count: > 0 } scripts)
        {
            m.Info = new LuaModDescriptor(m.Info.ModId, folder, scripts);
        }

        (bool ok, string msg) = Start(m.Info.ModId);
        if (ok) _log($"[Meitou.Lua:{m.Info.ModId}] hot-reloaded");
        return (ok, msg);
    }

    /// <summary>
    /// Enables live <c>*.lua</c> hot-reloading for all discovered mods.
    /// </summary>
    public void EnableHotReload(TimeSpan? debounce = null)
    {
        _hotReloader?.Dispose();
        _hotReloader = new LuaHotReloader(debounce);
        foreach (ModRuntime m in _mods.Values)
        {
            _hotReloader.Watch(m.Info.ModId, m.Info.ModFolder);
        }
    }

    /// <summary>
    /// Disables live hot-reloading and disposes all file-system watchers.
    /// </summary>
    public void DisableHotReload()
    {
        _hotReloader?.Dispose();
        _hotReloader = null;
    }

    /// <summary>
    /// Reloads any watched mod whose <c>*.lua</c> files changed and settled past the debounce window, in load order.
    /// Returns the reloaded mod ids.
    /// </summary>
    public IReadOnlyList<string> PollHotReload()
    {
        if (_hotReloader is null) return [];

        List<string> ready = _hotReloader.DrainReady();
        if (ready.Count == 0) return [];

        List<string> reloaded = new(ready.Count);
        foreach (ModRuntime m in _loadOrder)
        {
            if (ready.Contains(m.Info.ModId) && Reload(m.Info.ModId).Ok) reloaded.Add(m.Info.ModId);
        }

        return reloaded;
    }

    /// <summary>
    /// Ends every mod and the hot reload. The serialise handlers do not run: they are for a save, not for the end of the game.
    /// </summary>
    public void Dispose()
    {
        DisableHotReload();
        foreach (ModRuntime m in _mods.Values) Halt(m);
    }

    /// <summary>
    /// Gives the mod a fresh sandbox and clears the state of its previous run.
    /// </summary>
    LuaSandbox ResetForStart(ModRuntime m)
    {
        LuaSandbox sandbox = new(_runtime ??= new LuaRuntime(), m.Info.ModId, _limits, _seed++, s => _log($"[Meitou.Lua:{m.Info.ModId}] {s}"), _log);
        m.Sandbox = sandbox;
        m.Error = null;
        m.ActionsThisTick = 0;
        m.HudCallbacks.Clear();
        m.RequireCache.Clear();

        return sandbox;
    }

    /// <summary>
    /// <see cref="InstallApis"/>, but a failure stops only this mod and is returned. A code mod that patches into the install
    /// (<c>TownBuilder</c>, written for the globals of an older version, #3603) otherwise ends the game while it starts.
    /// </summary>
    string? TryInstallApis(ModRuntime m, LuaSandbox sandbox)
    {
        try
        {
            InstallApis(m, sandbox);
            return null;
        }
        catch (Exception e)
        {
            m.Error = e.Message;
            Halt(m);
            return $"Lua mod '{m.Info.ModId}': its API was not installed: {e}";
        }
    }

    /// <summary>
    /// Installs the KenshiLua API, the MyGUI shim and the scoped <c>require</c> into the mod's sandbox.
    /// </summary>
    void InstallApis(ModRuntime m, LuaSandbox sandbox)
    {
        KenshiLuaApi.Install(sandbox, m.Info.ModId, m.Info.ModFolder, _bridge, ActiveModNames, SpendAction, _log);
        MyGuiShim.Install(sandbox, "kl:" + m.Info.ModId, _hud, m.HudCallbacks, m.Info.ModFolder, () => _bridge.ViewSize);
        MeitouUiLuaShim.Install(sandbox, "kl:" + m.Info.ModId, _hud, m.HudCallbacks);
        sandbox.Expose("", "require", a => ScopedRequire(m, a));
        sandbox.CaptureApi();
    }

    /// <summary>
    /// The ids of all discovered mods in load order.
    /// </summary>
    IReadOnlyList<string> ActiveModNames() => _loadOrder.ConvertAll(m => m.Info.ModId);

    /// <summary>
    /// Takes one world action of the running mod for this frame, also when it acts through another mod's function; false when it has used them
    /// all.
    /// </summary>
    bool SpendAction()
    {
        if (_runtime?.Running is not { } running || !_mods.TryGetValue(running.Name, out ModRuntime? m)) return false;
        if (m.ActionsThisTick >= MaxActionsPerTick) return false;

        m.ActionsThisTick++;
        return true;
    }

    /// <summary>
    /// Runs the mod's init scripts in order; returns the failure message after stopping the mod, or null when all ran.
    /// </summary>
    string? RunInitScripts(ModRuntime m, LuaSandbox sandbox, string modId)
    {
        foreach (string rel in m.Info.InitScripts)
        {
            string? full = LuaSandbox.SafePath(m.Info.ModFolder, rel);
            if (full is null || !File.Exists(full)) continue;

            string text;
            try
            {
                text = File.ReadAllText(full);
            }
            catch (Exception e)
            {
                m.Error = e.Message;
                Stop(modId);
                return $"Lua mod '{modId}': {e.Message}";
            }

            sandbox.Load(rel, text);
            if (!sandbox.Faulted && sandbox.LastError is null) continue;

            m.Error = sandbox.Faulted ? $"{sandbox.FaultReason}: {sandbox.LastError}" : sandbox.LastError;
            Stop(modId);
            return $"Lua mod '{modId}' failed in {rel}: {m.Error}";
        }

        return null;
    }

    #endregion

    #region Event dispatch

    /// <summary>
    /// Maximum cumulative Lua instructions across all mods in one frame.
    /// </summary>
    public const long GlobalTickBudget = 2_000_000;

    /// <summary>
    /// Measures the time between frames.
    /// </summary>
    readonly Stopwatch _frameClock = Stopwatch.StartNew();

    /// <summary>
    /// The clock reading of the previous frame in seconds; 0 before the first.
    /// </summary>
    double _lastFrameSec;

    /// <summary>
    /// What one frame delivers to every mod.
    /// </summary>
    sealed record FrameInput(double Dt, LuaWorldSnapshot Snap, string? SelectedName, IReadOnlyList<LuaGameEvent>? Events);

    /// <summary>
    /// Advances all running Lua mods by one frame, its length read from the wall clock, and dispatches any narrow game events.
    /// </summary>
    public void Tick(IReadOnlyList<LuaGameEvent>? events = null) => Tick(events, FrameSeconds());

    /// <summary>
    /// Advances all running Lua mods by one step of <paramref name="seconds"/> (the world's tick, <see cref="LuaSimulationStep"/>) and dispatches any
    /// narrow game events.
    /// </summary>
    public void Tick(IReadOnlyList<LuaGameEvent>? events, double seconds)
    {
        PollHotReload();
        if (!HasRunningMods) return;

        FrameInput frame = BeginFrame(events, seconds);
        long used = 0;
        foreach (ModRuntime m in _loadOrder)
        {
            if (!m.Running || m.Sandbox is null) continue;

            m.ActionsThisTick = 0;
            if (used >= GlobalTickBudget) break;

            TickMod(m, frame, ref used);
        }
    }

    /// <summary>
    /// Forwards a key-down virtual key code to running Lua mods (never called while typing in a text box).
    /// <c>onKeyDown</c> receives the virtual key code; <c>InputHandler::keyDownEvent</c> receives the corresponding OIS scancode when mapped.
    /// </summary>
    public void NotifyKeyDown(int keyCode)
    {
        if (!HasRunningMods) return;

        int oisCode = VirtualKeyToOis(keyCode);
        foreach (ModRuntime m in _loadOrder)
        {
            if (!m.Running || m.Sandbox is null) continue;

            m.ActionsThisTick = 0;
            m.Sandbox.CallGlobal("__kl_dispatch", "onKeyDown", keyCode);
            if (!m.Sandbox.Faulted && oisCode > 0) m.Sandbox.CallGlobal("__kl_dispatch", "InputHandler::keyDownEvent", DynValue.Nil, oisCode);
            if (m.Sandbox.Faulted) Stop(m.Info.ModId);
        }
    }

    /// <summary>
    /// Maps a Windows virtual-key code (as <c>LuaMods</c> sends in <see cref="LuaKeyDown"/>) to its <c>OIS::KeyCode</c> scancode for
    /// <c>InputHandler::keyDownEvent</c>; returns 0 when unmapped.
    /// </summary>
    static int VirtualKeyToOis(int vk) => vk switch
    {
        0x1B => 1,   // Escape -> KC_ESCAPE
        0x31 => 2,   // 1 -> KC_1
        0x32 => 3,   // 2 -> KC_2
        0x33 => 4,   // 3 -> KC_3
        0x34 => 5,   // 4 -> KC_4
        0x35 => 6,   // 5 -> KC_5
        0x36 => 7,   // 6 -> KC_6
        0x37 => 8,   // 7 -> KC_7
        0x38 => 9,   // 8 -> KC_8
        0x39 => 10,  // 9 -> KC_9
        0x30 => 11,  // 0 -> KC_0
        0x08 => 14,  // Backspace -> KC_BACK
        0x09 => 15,  // Tab -> KC_TAB
        0x51 => 16,  // Q
        0x57 => 17,  // W
        0x45 => 18,  // E
        0x52 => 19,  // R
        0x54 => 20,  // T
        0x59 => 21,  // Y
        0x55 => 22,  // U
        0x49 => 23,  // I
        0x4F => 24,  // O
        0x50 => 25,  // P
        0x0D => 28,  // Return -> KC_RETURN
        0x41 => 30,  // A
        0x53 => 31,  // S
        0x44 => 32,  // D
        0x46 => 33,  // F
        0x47 => 34,  // G
        0x48 => 35,  // H
        0x4A => 36,  // J
        0x4B => 37,  // K
        0x4C => 38,  // L
        0x5A => 44,  // Z
        0x58 => 45,  // X
        0x43 => 46,  // C
        0x56 => 47,  // V
        0x42 => 48,  // B
        0x4E => 49,  // N
        0x4D => 50,  // M
        0x20 => 57,  // Space -> KC_SPACE
        0x70 => 59,  // F1 -> KC_F1
        0x71 => 60,  // F2 -> KC_F2
        0x72 => 61,  // F3 -> KC_F3
        0x73 => 62,  // F4 -> KC_F4
        0x74 => 63,  // F5 -> KC_F5
        0x75 => 64,  // F6 -> KC_F6
        0x76 => 65,  // F7 -> KC_F7
        0x77 => 66,  // F8 -> KC_F8
        0x78 => 67,  // F9 -> KC_F9
        0x79 => 68,  // F10 -> KC_F10
        0x7A => 87,  // F11 -> KC_F11
        0x7B => 88,  // F12 -> KC_F12
        _ => 0,
    };

    /// <summary>
    /// Dispatches a click on a MyGUI button widget owned by a Lua mod.
    /// </summary>
    public void DispatchHudClick(string ownerKey, string buttonId)
    {
        if (!ownerKey.StartsWith("kl:", StringComparison.OrdinalIgnoreCase)) return;

        string modId = ownerKey[3..];
        if (!_mods.TryGetValue(modId, out ModRuntime? m) || !m.Running || m.Sandbox is null) return;
        if (!m.HudCallbacks.TryGetValue(buttonId, out DynValue? fn)) return;

        m.ActionsThisTick = 0;
        m.Sandbox.Call(fn);
        if (m.Sandbox.Faulted) Stop(m.Info.ModId);
    }

    /// <summary>
    /// The step's length, the world scan and the selection that every mod is given this step.
    /// </summary>
    FrameInput BeginFrame(IReadOnlyList<LuaGameEvent>? events, double seconds)
    {
        LuaWorldSnapshot snap = _bridge.Scan;
        string? selName = _bridge.SelectedName;

        return new FrameInput(seconds, snap, selName, events);
    }

    /// <summary>
    /// The wall-clock seconds since the last call, clamped to 0.001..0.1; 0.016 the first time.
    /// </summary>
    double FrameSeconds()
    {
        double nowSec = _frameClock.Elapsed.TotalSeconds;
        double dt = _lastFrameSec > 0 ? Math.Clamp(nowSec - _lastFrameSec, 0.001, 0.1) : 0.016;
        _lastFrameSec = nowSec;
        return dt;
    }

    /// <summary>
    /// Delivers one frame to one mod: frame start, new buildings, selection, characters update, then game events; stops early when the mod stops or
    /// the frame budget is spent.
    /// </summary>
    void TickMod(ModRuntime m, FrameInput frame, ref long used)
    {
        if (!DispatchFrameStart(m, frame, ref used)) return;
        if (!DispatchCoroutines(m, frame, ref used)) return;
        if (!DispatchBuildings(m, frame.Snap, ref used)) return;
        if (!DispatchSelection(m, frame, ref used)) return;
        if (!DispatchCharsUpdate(m, ref used)) return;

        DispatchGameEvents(m, frame.Events, ref used);
    }

    /// <summary>
    /// Steps active <c>Meitou.spawn</c> coroutines for one frame; false when the rest of the mod's frame is skipped.
    /// </summary>
    bool DispatchCoroutines(ModRuntime m, FrameInput frame, ref long used)
    {
        LuaSandbox sandbox = m.Sandbox!;
        sandbox.CallGlobal("__kl_step_tasks", frame.Dt);
        used += sandbox.LastCallInstructions;
        if (StopIfFaulted(m)) return false;

        return CanContinue(m, used);
    }

    /// <summary>
    /// Whether the mod still runs and the frame budget has room.
    /// </summary>
    static bool CanContinue(ModRuntime m, long used) => m.Running && m.Sandbox is not null && used < GlobalTickBudget;

    /// <summary>
    /// Stops the mod when its sandbox faulted; true when it did.
    /// </summary>
    bool StopIfFaulted(ModRuntime m)
    {
        if (!m.Sandbox!.Faulted) return false;

        Stop(m.Info.ModId);
        return true;
    }

    /// <summary>
    /// Fires the per-frame start event; false when the rest of the mod's frame is skipped.
    /// </summary>
    bool DispatchFrameStart(ModRuntime m, FrameInput frame, ref long used)
    {
        LuaSandbox sandbox = m.Sandbox!;
        sandbox.CallGlobal("__kl_dispatch", "MyGUI::Gui::eventFrameStart", frame.Dt);
        used += sandbox.LastCallInstructions;
        if (StopIfFaulted(m)) return false;

        return CanContinue(m, used);
    }

    /// <summary>
    /// Fires the building-loaded event once per door building the mod has not seen; false when the rest of the mod's frame is skipped.
    /// </summary>
    bool DispatchBuildings(ModRuntime m, LuaWorldSnapshot snap, ref long used)
    {
        foreach (LuaDoorSnap d in snap.Doors)
        {
            if (!CanContinue(m, used)) break;
            if (!m.SeenBuildings.Add(d.Building)) continue;

            LuaSandbox sandbox = m.Sandbox!;
            DynValue wrapped = sandbox.CallGlobal("__kl_wrap_building", BuildingTable(sandbox, d));
            used += sandbox.LastCallInstructions;
            if (StopIfFaulted(m)) break;

            sandbox.CallGlobal("__kl_dispatch", "onBuildingLoaded", wrapped);
            used += sandbox.LastCallInstructions;
            if (StopIfFaulted(m)) break;
        }

        return CanContinue(m, used);
    }

    /// <summary>
    /// The Lua table describing a door building.
    /// </summary>
    static Table BuildingTable(LuaSandbox sandbox, LuaDoorSnap d)
    {
        Table bt = new(sandbox.Script);
        bt["id"] = d.Id;
        bt["building"] = d.Building;
        bt["name"] = d.Building;
        bt["owner"] = d.Owner;
        bt["is_player"] = d.IsPlayer;
        bt["x"] = d.X;
        bt["y"] = d.Y;
        bt["z"] = d.Z;
        bt["open_amount"] = d.OpenAmount;
        bt["motion"] = d.Motion;
        bt["locked"] = d.Locked;
        bt["broken"] = d.Broken;
        bt["is_gate"] = d.IsGate;

        return bt;
    }

    /// <summary>
    /// Fires the character-select and unselect events when the selection changed since the mod last saw it; false when the mod faulted and stopped.
    /// </summary>
    bool DispatchSelection(ModRuntime m, FrameInput frame, ref long used)
    {
        string? selName = frame.SelectedName;
        if (string.Equals(selName, m.LastSelectedName, StringComparison.Ordinal)) return true;

        LuaSandbox sandbox = m.Sandbox!;
        if (!string.IsNullOrEmpty(m.LastSelectedName))
        {
            LuaCharSnap? prevChar = frame.Snap.Characters.FirstOrDefault(c => string.Equals(c.Name, m.LastSelectedName, StringComparison.OrdinalIgnoreCase));
            DynValue prevWrapped = DynValue.Nil;
            if (prevChar is not null)
            {
                prevWrapped = sandbox.CallGlobal("__kl_wrap_char", LuaSnapshotTables.Character(sandbox.Script, prevChar));
                used += sandbox.LastCallInstructions;
                if (StopIfFaulted(m) || !CanContinue(m, used)) return false;
            }

            sandbox.CallGlobal("__kl_dispatch", "Character::_NV_unselect", prevWrapped);
            used += sandbox.LastCallInstructions;
            if (StopIfFaulted(m) || !CanContinue(m, used)) return false;
        }

        m.LastSelectedName = selName;
        if (string.IsNullOrEmpty(selName)) return true;

        LuaCharSnap? selChar = frame.Snap.Characters.FirstOrDefault(c => string.Equals(c.Name, selName, StringComparison.OrdinalIgnoreCase));
        if (selChar is null) return true;

        DynValue wrapped = sandbox.CallGlobal("__kl_wrap_char", LuaSnapshotTables.Character(sandbox.Script, selChar));
        used += sandbox.LastCallInstructions;
        if (StopIfFaulted(m) || !CanContinue(m, used)) return false;

        sandbox.CallGlobal("__kl_dispatch", "onCharacterSelect", wrapped);
        used += sandbox.LastCallInstructions;
        if (StopIfFaulted(m) || !CanContinue(m, used)) return false;

        sandbox.CallGlobal("__kl_dispatch", "Character::_NV_select", wrapped);
        used += sandbox.LastCallInstructions;

        return !StopIfFaulted(m);
    }

    /// <summary>
    /// Fires the characters-update events; false when the mod faulted and stopped.
    /// </summary>
    bool DispatchCharsUpdate(ModRuntime m, ref long used)
    {
        LuaSandbox sandbox = m.Sandbox!;
        DynValue world = sandbox.CallGlobal("getGameWorld");
        used += sandbox.LastCallInstructions;
        if (StopIfFaulted(m)) return false;

        sandbox.CallGlobal("__kl_dispatch", "onCharsUpdate", world);
        used += sandbox.LastCallInstructions;
        if (StopIfFaulted(m)) return false;

        sandbox.CallGlobal("__kl_dispatch", "GameWorld::charsUpdate", world);
        used += sandbox.LastCallInstructions;

        return !StopIfFaulted(m);
    }

    /// <summary>
    /// Fires the narrow game events (hit, hour, day, character down) the KenshiLua API knows.
    /// </summary>
    void DispatchGameEvents(ModRuntime m, IReadOnlyList<LuaGameEvent>? events, ref long used)
    {
        if (events is null || events.Count == 0) return;

        foreach (LuaGameEvent ev in events)
        {
            if (!CanContinue(m, used)) break;

            string klName = KenshiEventName(ev.Name);
            if (klName.Length == 0) continue;

            LuaSandbox sandbox = m.Sandbox!;
            sandbox.CallGlobal("__kl_dispatch", klName, PayloadTable(sandbox, ev));
            used += sandbox.LastCallInstructions;
            if (StopIfFaulted(m)) break;
        }
    }

    /// <summary>
    /// The KenshiLua event name of a game event; empty when KenshiLua has none for it.
    /// </summary>
    static string KenshiEventName(string name) => name switch
    {
        "hit" => "onCombatHit",
        "hour" => "onHour",
        "day" => "onDay",
        "character_down" => "onCharacterDown",
        _ => "",
    };

    /// <summary>
    /// The Lua table holding an event's payload.
    /// </summary>
    static Table PayloadTable(LuaSandbox sandbox, LuaGameEvent ev)
    {
        Table tbl = new(sandbox.Script);
        foreach (KeyValuePair<string, object?> kv in ev.Payload)
        {
            tbl[kv.Key] = PayloadValue(kv.Value);
        }

        return tbl;
    }

    /// <summary>
    /// Converts one payload value to Lua; unknown types become their text.
    /// </summary>
    static DynValue PayloadValue(object? value) => value switch
    {
        null => DynValue.Nil,
        bool b => DynValue.NewBoolean(b),
        int i => DynValue.NewNumber(i),
        long l => DynValue.NewNumber(l),
        double d => DynValue.NewNumber(d),
        float f => DynValue.NewNumber(f),
        string s => DynValue.NewString(s),
        _ => DynValue.NewString(value.ToString() ?? ""),
    };

    #endregion

    #region Persistence

    /// <summary>
    /// Maximum serialized GameData JSON size per mod (256 KB), the most <see cref="LuaJson.Decode"/> reads.
    /// </summary>
    public const int MaxSaveBytes = 256 * 1024;

    /// <summary>
    /// The GameData of every discovered mod, as JSON by mod id, for a save being written: a running mod's serialise handlers fill a new one now;
    /// a stopped mod, one out of its instruction budget or one that writes too much keeps its last. Null for a mod that holds nothing.
    /// </summary>
    public IReadOnlyDictionary<string, string?> CaptureGameData()
    {
        Dictionary<string, string?> captured = new(StringComparer.OrdinalIgnoreCase);
        foreach (ModRuntime m in _mods.Values)
        {
            if (m.Running)
            {
                CollectGameData(m);
                StopIfFaulted(m);
            }

            captured[m.Info.ModId] = m.GameData;
        }

        return captured;
    }

    /// <summary>
    /// Hands every mod its GameData of the save just loaded (JSON by mod id) through its load handlers, an empty one when the save has none for it.
    /// </summary>
    public void RestoreGameData(IReadOnlyDictionary<string, string> saved)
    {
        foreach (ModRuntime m in _mods.Values)
        {
            m.GameData = saved.GetValueOrDefault(m.Info.ModId);
            if (!m.Running) continue;

            FirePlayerLoad(m);
            StopIfFaulted(m);
        }
    }

    /// <summary>
    /// Drops the GameData kept for the mods: it belongs to a world that is gone.
    /// </summary>
    public void ForgetGameData()
    {
        foreach (ModRuntime m in _mods.Values) m.GameData = null;
    }

    /// <summary>
    /// Hands the mod its kept GameData (or an empty one) through the load events.
    /// </summary>
    void FirePlayerLoad(ModRuntime m)
    {
        if (m.Sandbox is null || m.Sandbox.Faulted) return;

        m.ActionsThisTick = 0;
        try
        {
            DynValue raw = m.GameData is { } json ? LuaJson.Decode(m.Sandbox.Script, json) : DynValue.Nil;
            m.Sandbox.CallGlobal("__kl_gamedata_load", raw);
            if (m.Sandbox.LastError is { } error) _log($"[Meitou.Lua:{m.Info.ModId}] save data not handed over: {error}");
        }
        catch (Exception e)
        {
            // A script never stops a load.
            _log($"[Meitou.Lua:{m.Info.ModId}] save data not handed over: {e.Message}");
        }
    }

    /// <summary>
    /// Has the mod's serialise handlers fill a new GameData and keeps it; when they run out of the instruction budget, or it is too big, the last
    /// one stays. A handler that throws is logged where it is called, and what it wrote before the error counts, as in KenshiLua.
    /// </summary>
    void CollectGameData(ModRuntime m)
    {
        if (m.Sandbox is null || m.Sandbox.Faulted) return;

        m.ActionsThisTick = 0;
        try
        {
            DynValue raw = m.Sandbox.CallGlobal("__kl_gamedata_serialise");
            string? json = raw.Type == DataType.Table ? LuaJson.Encode(raw, 0) : null;
            string? error = m.Sandbox.LastError
                ?? (json?.Length > MaxSaveBytes ? $"{json.Length} bytes, at most {MaxSaveBytes} are kept" : null);
            if (error is null) m.GameData = json;
            else _log($"[Meitou.Lua:{m.Info.ModId}] save data not taken, the last stays: {error}");
        }
        catch (Exception e)
        {
            // A script never stops a save.
            _log($"[Meitou.Lua:{m.Info.ModId}] save data not taken, the last stays: {e.Message}");
        }
    }

    #endregion

    #region Require

    /// <summary>
    /// The mod's <c>require(name)</c>: loads a module from inside the mod's own folder once and caches its result.
    /// </summary>
    DynValue ScopedRequire(ModRuntime m, CallbackArguments a)
    {
        if (m.Sandbox is null || a.Count < 1 || a[0].Type != DataType.String)
        {
            throw new ScriptRuntimeException("require(name) expects a module name string");
        }

        string modName = a[0].String.Trim();
        if (m.RequireCache.TryGetValue(modName, out DynValue? cached)) return cached;

        string? full = ResolveModule(m, modName);
        if (full is null)
        {
            if (modName == "mygui.ui") return m.Sandbox.Globals.Get("MyGUI");

            throw new ScriptRuntimeException($"require: module '{modName}' not found inside mod '{m.Info.ModId}'");
        }

        string code = File.ReadAllText(full);
        DynValue res = m.Sandbox.Run(modName, code);
        if (res.IsNil()) res = DynValue.True;
        m.RequireCache[modName] = res;

        return res;
    }

    /// <summary>
    /// The path of a module inside the mod's folder (under <c>scripts</c>, <c>lib</c>, then the root), or null when absent.
    /// </summary>
    static string? ResolveModule(ModRuntime m, string modName)
    {
        string relPath = modName.Replace('.', '/') + ".lua";
        string? full = LuaSandbox.SafePath(m.Info.ModFolder, "scripts/" + relPath)
            ?? LuaSandbox.SafePath(m.Info.ModFolder, "lib/" + relPath)
            ?? LuaSandbox.SafePath(m.Info.ModFolder, relPath);
        return File.Exists(full) ? full : null;
    }

    #endregion
}
