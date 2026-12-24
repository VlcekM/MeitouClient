using System.Numerics;
using System.Text;
using Meitou.Content;
using Meitou.Data;
using Meitou.Game;
using Meitou.Game.Host;
using Meitou.Game.Host.Input;
using Meitou.Game.Rendering.Frame;
using Meitou.Lua;
using Meitou.Simulation;
using Meitou.Simulation.Combat;

namespace Meitou.Modding;

/// <summary>
/// Hosts built-in KenshiLua-compatible mods (<c>scripts/init/*.lua</c>) discovered from the enabled mod list. The scripts run in the world's tick
/// (<see cref="LuaSimulationStep"/>, docs/simulation.md "Lua in the tick"); each frame this hands them what the host shows (the view, the camera,
/// the selection, the held keys) and sends the interface's keys and clicks as commands. Remains completely idle (null) when no enabled mod
/// contains Lua scripts, leaving vanilla determinism untouched.
/// </summary>
sealed class LuaMods
{
    /// <summary>
    /// Every key, for the held keys' snapshot.
    /// </summary>
    static readonly Key[] AllKeys = Enum.GetValues<Key>();

    /// <summary>
    /// The name of the Lua mods' file among a save's mod data (<c>meitou-mods/_kenshilua.dat</c>, docs/formats/save.md "Mod data"). Never a
    /// code mod's: a manifest id starts with a letter or digit.
    /// </summary>
    const string SaveName = "_kenshilua";

    /// <summary>
    /// The bridge the Lua mods read the simulation through and queue their actions on.
    /// </summary>
    readonly SimulationLuaBridge _bridge;

    /// <summary>
    /// The HUD state the Lua mods' widgets live in.
    /// </summary>
    readonly LuaHudState _hud;

    /// <summary>
    /// The MyGUI overlay that shows <see cref="_hud"/>.
    /// </summary>
    readonly LuaHudOverlay _overlay;

    /// <summary>
    /// The mods' step in the world's tick.
    /// </summary>
    readonly LuaSimulationStep _step;

    /// <summary>
    /// Where the mods' <c>settings</c> values live, and the groups their declared settings are shown in.
    /// </summary>
    internal LuaSettingsStore Settings { get; }

    /// <summary>
    /// The game host of the frame being run; null before the first frame. The interface's keys and clicks go to its world.
    /// </summary>
    GameHost? _frameHost;

    /// <summary>
    /// The keys held at the last frame, empty while the player types; <c>input.isKeyDown</c> reads it from the tick.
    /// </summary>
    volatile IReadOnlySet<Key> _held = new HashSet<Key>();

    /// <summary>
    /// Wraps the started <paramref name="host"/> with its bridge, HUD state, overlay and step.
    /// </summary>
    LuaMods(SimulationLuaBridge bridge, LuaHudState hud, KenshiLuaHost host, LuaSettingsStore settings)
    {
        Settings = settings;
        _bridge = bridge;
        _hud = hud;
        _step = new LuaSimulationStep(host, bridge);
        _overlay = new LuaHudOverlay(hud, (owner, button) => Send(new LuaHudClick(owner, button) { Tick = 0 }));
        bridge.SetKeyQuery(IsKeyHeld);
    }

    /// <summary>
    /// Exposes the bounded HUD overlay state for <c>MyGUI.*</c> widgets.
    /// </summary>
    public LuaHudState Hud => _hud;

    /// <summary>
    /// The extra system the worlds step the mods with.
    /// </summary>
    public SystemFactory System => _step.Factory;

    /// <summary>
    /// Whether at least one KenshiLua mod is currently running.
    /// </summary>
    public bool HasRunningMods => _step.HasRunningMods;

    /// <summary>
    /// Discovers and starts enabled mods that contain <c>scripts/init/*.lua</c>.
    /// Returns null when no enabled mod has Lua scripts so vanilla runs pay zero cost. The mods named in <paramref name="replaced"/> (a loaded
    /// code mod's <c>replacesScripts</c>) are left out. The mods' <c>settings</c> live in <paramref name="settings"/>.
    /// </summary>
    public static LuaMods? TryStart(GameInstall install, GameDatabase db, Data.Gameplay.FactionRelations? relations,
        IReadOnlySet<string> replaced, LuaSettingsStore settings)
    {
        Dictionary<string, ModInfo>? onDisk = TryDiscover(install);
        if (onDisk is null) return null;

        List<(string ModId, string ModFolder)> enabled = EnabledMods(install, onDisk, replaced);
        if (enabled.Count == 0) return null;

        SimulationLuaBridge bridge = new(db, relations) { Settings = settings };
        LuaHudState hud = new();
        KenshiLuaHost luaHost = new(bridge, hud, log: Console.WriteLine);
        if (luaHost.DiscoverEnabledMods(enabled) == 0) return null;

        IReadOnlyList<string> started = luaHost.StartAll();
        if (started.Count == 0) return null;

        luaHost.EnableHotReload();
        Console.WriteLine($"lua       started {started.Count} KenshiLua mod(s): {string.Join(", ", started)}");
        return new LuaMods(bridge, hud, luaHost, settings);
    }

    /// <summary>
    /// Connects the Lua HUD overlay and non-typing key forwarding to <paramref name="ui"/>.
    /// </summary>
    public void AttachUi(PlayerInterface ui)
    {
        _overlay.EnsureRegistered(ui.FaithfulScreens);
        ui.LuaHudBind = b => _overlay.Bind(b, ui.Width, ui.Height);
        ui.LuaHudEvent = _overlay.HandleEvent;
        ui.LuaKeyDown = ForwardKeyDown;
    }

    /// <summary>
    /// Records the frame's resolved combat hits for the mods' next step, as <c>onCombatHit</c>. A tick may be in flight: the payload names only
    /// characters the world's tables hold.
    /// </summary>
    public void RecordCombatHits(World world, IReadOnlyList<CombatHit> hits)
    {
        if (!_step.HasRunningMods) return;

        foreach (var hit in hits) _step.Record(BuildCombatHitEvent(world, hit));
    }

    /// <summary>
    /// Once a frame: hands the mods' next step what the host shows (the view size, the camera, the selection, the held keys) and shows the HUD
    /// screen they opened.
    /// </summary>
    public void UpdateFrame(GameHost host)
    {
        if (!_step.HasRunningMods) return;

        _frameHost = host;
        _held = HeldKeys(host);
        if (host.Player is not { } ui) return;

        _bridge.SetViewSize(ui.Width, ui.Height);
        _bridge.SetMousePosition((int)ui.Mouse.X, (int)ui.Mouse.Y);
        if (host.Camera is { } cam) _bridge.SetCamera(CaptureCamera(cam, ui.Width, ui.Height));
        _bridge.SetSelectedName(SelectedName(ui, host));
        _overlay.SyncOpen(ui.FaithfulScreens);
    }

    /// <summary>
    /// Captures a <see cref="LuaCameraSnap"/> from the active <see cref="WorldCamera"/> and viewport dimensions.
    /// </summary>
    internal static LuaCameraSnap CaptureCamera(WorldCamera cam, int width, int height)
    {
        Vector3 eye = cam.Eye;
        Vector3 fwd = cam.Target - eye;
        float len = fwd.Length();
        fwd = len > 1e-5f ? fwd / len : new Vector3(0, 0, -1);

        double yaw = ((Math.Atan2(fwd.X, fwd.Z) * 180.0 / Math.PI) + 360.0) % 360.0;
        double pitch = Math.Asin(Math.Clamp((double)fwd.Y, -1.0, 1.0)) * 180.0 / Math.PI;
        double fovDeg = float.IsFinite(cam.FieldOfView) && cam.FieldOfView > 0.05f
            ? cam.FieldOfView * 180.0 / Math.PI
            : Data.World.KenshiCamera.FieldOfView * 180.0 / Math.PI;
        double aspect = width > 0 && height > 0 ? (double)width / height : (16.0 / 9.0);

        return new LuaCameraSnap(eye.X, eye.Y, eye.Z, fwd.X, fwd.Y, fwd.Z, yaw, pitch, fovDeg, aspect) { Roll = cam.Roll };
    }

    /// <summary>
    /// What the mods write in their serialise handlers (<c>onPlayerSerialise</c>) into the save being captured, an entry a mod in the file
    /// <see cref="SaveName"/>; between ticks. The entries of mods not found now stay as the loaded save had them; without an entry, no file.
    /// </summary>
    public void CaptureSaveData(World world, IDictionary<string, byte[]> files)
    {
        SortedDictionary<string, byte[]> entries = ReadEntries(files.TryGetValue(SaveName, out byte[]? file) ? file : null);
        foreach ((string mod, string? data) in _step.CaptureGameData(world))
        {
            entries.Remove(mod);
            if (data is not null) entries[mod] = Encoding.UTF8.GetBytes(data);
        }

        if (entries.Count == 0) files.Remove(SaveName);
        else files[SaveName] = ModSaveFile.Write([.. entries.Select(e => (e.Key, e.Value))]);
    }

    /// <summary>
    /// Hands the mods what they wrote into the save <paramref name="world"/> was just loaded from, through their load handlers
    /// (<c>onPlayerLoadFromSerialise</c>), an empty GameData when it has nothing of theirs; between ticks, before the first.
    /// </summary>
    public void RestoreSaveData(World world, IReadOnlyDictionary<string, byte[]> files) =>
        _step.RestoreGameData(world, ReadEntries(files.GetValueOrDefault(SaveName))
            .ToDictionary(e => e.Key, e => Encoding.UTF8.GetString(e.Value), StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// The entries of the Lua mods' file by mod name; empty for no file or an unreadable one (logged).
    /// </summary>
    static SortedDictionary<string, byte[]> ReadEntries(byte[]? file)
    {
        SortedDictionary<string, byte[]> entries = new(StringComparer.OrdinalIgnoreCase);
        if (file is null) return entries;

        try
        {
            foreach ((string mod, byte[] data) in ModSaveFile.Read(file)) entries[mod] = data;
        }
        catch (InvalidDataException e)
        {
            Console.Error.WriteLine($"lua       the mods' save data was not read: {e.Message}");
        }

        return entries;
    }

    /// <summary>
    /// Builds the read-only <see cref="LuaGameEvent"/> payload for one resolved <see cref="CombatHit"/>.
    /// </summary>
    internal static LuaGameEvent BuildCombatHitEvent(World? world, in CombatHit hit)
    {
        double cut = hit.Damage.Cut;
        double blunt = hit.Damage.Blunt;
        double pierce = hit.Damage.Pierce;

        Dictionary<string, object?> payload = new(20)
        {
            ["tick"] = hit.Tick,
            ["source"] = hit.Source.ToString().ToLowerInvariant(),
            ["attackerSlot"] = hit.Attacker.Slot,
            ["attackerGen"] = hit.Attacker.Generation,
            ["attackerName"] = ResolveCharacterName(world, hit.Attacker),
            ["victimSlot"] = hit.Victim.Slot,
            ["victimGen"] = hit.Victim.Generation,
            ["victimName"] = ResolveCharacterName(world, hit.Victim),
            ["part"] = hit.Part,
            ["partName"] = ResolvePartName(world, hit.Victim, hit.Part),
            ["cut"] = cut,
            ["blunt"] = blunt,
            ["pierce"] = pierce,
            ["stun"] = (double)hit.Damage.ExtraStun,
            ["damage"] = cut + blunt + pierce,
            ["x"] = (double)hit.VictimPosition.X,
            ["y"] = (double)hit.VictimPosition.Y,
            ["z"] = (double)hit.VictimPosition.Z,
            ["intended"] = hit.Intended,
            ["lowStrike"] = hit.LowStrike,
        };
        return new LuaGameEvent("hit", payload);
    }

    /// <summary>
    /// The character's name when it resolves in <paramref name="world"/>; empty otherwise.
    /// </summary>
    static string ResolveCharacterName(World? world, CharacterId id)
    {
        if (world is null || id.IsNone) return "";
        if (!world.Characters.TryResolveNext(id, out int slot)) return "";

        return world.Characters.Cold(slot)?.Name ?? "";
    }

    /// <summary>
    /// The body part string id of <paramref name="partIndex"/> on <paramref name="victim"/>; empty when unavailable.
    /// </summary>
    static string ResolvePartName(World? world, CharacterId victim, int partIndex)
    {
        if (world is null || victim.IsNone || partIndex < 0) return "";
        if (!world.Characters.TryResolveNext(victim, out int slot)) return "";

        var parts = world.Characters.Cold(slot)?.Medical?.Parts;
        if (parts is null || partIndex >= parts.Count) return "";

        return parts[partIndex].Template?.StringId ?? "";
    }

    /// <summary>
    /// Stops all running Lua mods, disposes hot-reload watchers, and clears all HUD overlay widgets.
    /// </summary>
    public void StopAll() => _step.Dispose();

    /// <summary>
    /// Sends <paramref name="command"/> to the frame's world for its next inputs phase (a tick's, or the paused step's); dropped before a frame or
    /// a session.
    /// </summary>
    void Send(LuaUiCommand command)
    {
        if (_frameHost?.Session is not { } session) return;

        session.Enqueue(command with { Tick = session.CommandTick });
    }

    /// <summary>
    /// The mods on disk by name; null when the mod folder cannot be listed.
    /// </summary>
    static Dictionary<string, ModInfo>? TryDiscover(GameInstall install)
    {
        try
        {
            return ModList.Discover(install).ToDictionary(m => m.Name, StringComparer.Ordinal);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// The id and folder of each enabled mod that is on disk and not <paramref name="replaced"/>, in the enabled order.
    /// </summary>
    static List<(string ModId, string ModFolder)> EnabledMods(GameInstall install, Dictionary<string, ModInfo> onDisk, IReadOnlySet<string> replaced)
    {
        List<(string ModId, string ModFolder)> enabled = [];
        foreach (string name in ModList.ReadEnabled(install))
        {
            if (!onDisk.TryGetValue(name, out ModInfo? info) || info.IsServerOnly) continue;

            if (replaced.Contains(info.Name))
            {
                Console.WriteLine($"lua       {info.Name}: its scripts are not run: a loaded code mod replaces them (replacesScripts)");
                continue;
            }

            enabled.Add((info.Name, info.Folder));
        }

        return enabled;
    }

    /// <summary>
    /// The name of the first selected character, or null when none is selected or it is gone.
    /// </summary>
    static string? SelectedName(PlayerInterface ui, GameHost host)
    {
        IReadOnlyList<CharacterId> selected = ui.SelectedIds();
        if (selected.Count == 0) return null;
        return host.Session?.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == selected[0])?.Name;
    }

    /// <summary>
    /// Whether the key named <paramref name="keyName"/> (a <see cref="Key"/> name, any case) was held at the last frame; false for another name,
    /// while the player types in a text box or the console, and before a frame or a session. Any thread.
    /// </summary>
    bool IsKeyHeld(string keyName)
    {
        if (keyName.Length == 0 || !char.IsLetter(keyName[0])) return false;
        if (!Enum.TryParse(keyName, ignoreCase: true, out Key key) || !Enum.IsDefined(key)) return false;

        return _held.Contains(key);
    }

    /// <summary>
    /// The keys <paramref name="host"/>'s input holds now; none while the player types in a text box or the console, or without a session.
    /// Reads only the input state: never changes it.
    /// </summary>
    static HashSet<Key> HeldKeys(GameHost host)
    {
        HashSet<Key> held = [];
        if (host.Player is not { } ui || ui.UiEditing || host.DevConsoleHost.ConsoleOpen || host.Session is not { } session) return held;

        foreach (Key key in AllKeys)
            if (session.Input.IsHeld(Binding.Of(key))) held.Add(key);
        return held;
    }

    /// <summary>
    /// Sends a key the interface did not give to a text field to the Lua mods, when it maps to a virtual key code.
    /// </summary>
    void ForwardKeyDown(Key k)
    {
        int vk = MapVirtualKey(k);
        if (vk != 0) Send(new LuaKeyDown(vk) { Tick = 0 });
    }

    /// <summary>
    /// The Windows virtual key code of letters, digits, Space, Tab and Escape; 0 for any other key.
    /// </summary>
    static int MapVirtualKey(Key k) => k switch
    {
        >= Key.A and <= Key.Z => 0x41 + (k - Key.A),
        >= Key.D0 and <= Key.D9 => 0x30 + (k - Key.D0),
        Key.Space => 0x20,
        Key.Tab => 0x09,
        Key.Escape => 0x1B,
        _ => 0,
    };
}
