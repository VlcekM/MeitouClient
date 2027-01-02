using System.Numerics;
using Meitou.Game;
using Meitou.Game.DevTools;
using Meitou.Game.Effects;
using Meitou.Game.Host;
using Meitou.Game.Rendering.Characters;
using Meitou.Game.Rendering.Sky;
using Meitou.Simulation;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Population;
using Meitou.Simulation.Replication;

namespace Meitou.Modding;

/// <summary>
/// Code mods (docs/modding.md): loaded and initialized once in <see cref="GameBoot.BootSimulation"/>, after the data and before the first world's
/// systems; their simulation extensions go into every <see cref="GameSaves.BuildSystems"/>, their interface extensions and notices to the interface,
/// their debug rows to the F10 menu, and their systems' save data into and out of the save's sidecar files.
/// </summary>
sealed class GameMods(GameHost host)
{
    /// <summary>
    /// The session's code mods; null without enabled code mods.
    /// </summary>
    internal ModHost? Mods;
    /// <summary>
    /// Built-in KenshiLua compatibility host; null when no enabled mod contains <c>scripts/init/*.lua</c>.
    /// </summary>
    internal LuaMods? Lua;
    /// <summary>
    /// What the worlds are built with when only the game's own systems add to them (<see cref="AddWorldSystem"/>); null otherwise.
    /// </summary>
    SimulationExtensions? _ownOnly;
    /// <summary>
    /// The notices of the mods whose settings Meitou took into its own features at this start (<see cref="BuiltInMods.Adopt"/>).
    /// </summary>
    List<string> _builtInNotices = [];
    /// <summary>
    /// Whether the JIT warm-up waits for the code mods (<see cref="StartDeferredWarmup"/>). With code mods enabled the JIT warm-up starts only once
    /// they are initialized: a method compiled before a Harmony patch keeps any inlined copy of the target.
    /// </summary>
    bool _warmupAfterMods;
    /// <summary>
    /// The epoch of the world whose combat hits are taken from the session's events; a new world starts its feed afresh.
    /// </summary>
    long _hitsFor;
    /// <summary>
    /// This frame's hits handed to the mods' feeds, kept to avoid allocating.
    /// </summary>
    readonly List<CombatHit> _frameHits = [];
    /// <summary>
    /// The epoch of the world the mods' effects were queued for; a new world drops them.
    /// </summary>
    long _effectsFor;
    /// <summary>
    /// Plays the mods' effects; made with the first one.
    /// </summary>
    ModEffectPlayer? _effectPlayer;
    /// <summary>
    /// The epoch of the world the mods' glows were set for and its game second at the last frame; a new world drops them.
    /// </summary>
    (long Epoch, double Seconds) _glowsFor;
    /// <summary>
    /// This frame's glows, kept to avoid allocating.
    /// </summary>
    readonly List<(GlowTarget Target, GlowNow Glow)> _frameGlows = [];
    /// <summary>
    /// The bolts the projectile feeds saw last, and the world and snapshot they were seen in; a new world starts them again.
    /// </summary>
    readonly ProjectileWatch _bolts = new();
    /// <summary>
    /// The epoch of the world and the snapshot tick <see cref="_bolts"/> last looked at.
    /// </summary>
    (long Epoch, long Tick) _boltsAt = (0, long.MinValue);
    /// <summary>
    /// This frame's bolt changes, kept to avoid allocating.
    /// </summary>
    readonly List<ProjectileEvent> _frameBolts = [];
    /// <summary>
    /// The epoch of the world the mods' trails were kept for; a new world drops them.
    /// </summary>
    long _trailsFor;
    /// <summary>
    /// The epoch of the world the mods' terrain decals were queued for; a new world drops them.
    /// </summary>
    long _decalsFor = -1;
    /// <summary>
    /// The epoch of the world the mods' tracers were queued for; a new world drops them.
    /// </summary>
    long _tracersFor = -1;
    /// <summary>
    /// The epoch of the world and the <see cref="Simulation.WorldSnapshot.VisibleBuildingsRevision"/> the building event feed last diffed; a new world
    /// seeds it again.
    /// </summary>
    (long Epoch, long Built) _buildingEventsAt = (-1, -1);

    /// <summary>
    /// The enabled mods' names and folders, in load order, read once (<see cref="EnabledModFolders"/>).
    /// </summary>
    List<(string Name, string Folder)>? _modFolders;

    /// <summary>
    /// How long after the last change of a mod's setting the config is written: a slider dragged writes once.
    /// </summary>
    const double SettingsWriteSeconds = 2;

    /// <summary>
    /// When a mod's setting or preset last changed with the config not yet written (<see cref="System.Diagnostics.Stopwatch"/> ticks); 0: none.
    /// </summary>
    long _settingsChangedAt;

    /// <summary>
    /// The enabled mods (with code or without), each with its folder, in <c>mods.cfg</c> order: where the look bar finds the look presets
    /// mods ship (docs/modding.md "Look presets"). Folders that cannot be read give none.
    /// </summary>
    internal IReadOnlyList<(string Name, string Folder)> EnabledModFolders()
    {
        if (_modFolders is not null) return _modFolders;

        _modFolders = [];
        try
        {
            var onDisk = Content.ModList.Discover(host.Install).ToDictionary(m => m.Name, StringComparer.Ordinal);
            foreach (string name in Content.ModList.ReadEnabled(host.Install))
            {
                if (onDisk.GetValueOrDefault(name) is { IsServerOnly: false } mod) _modFolders.Add((mod.Name, mod.Folder));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        return _modFolders;
    }

    /// <summary>
    /// Installs the enabled code mods' lighting hooks (docs/modding.md "Lighting hooks") from their manifests, before any lit shader is made:
    /// at the game's start, long before the mods' code runs. A hook that is left out is logged with the reason.
    /// </summary>
    internal void InstallLightingHooks()
    {
        var sources = new List<LightingHooks.Source>();
        foreach (var mod in CodeMods().Enabled)
        {
            if (mod.IsServerOnly) continue;
            if (LightingSource(mod) is { } source) sources.Add(source);
        }
        if (sources.Count == 0) return;

        foreach (var (id, reason) in LightingHooks.Install(sources))
            Console.Error.WriteLine($"mod       {id}: lighting hook left out: {reason}");
        Console.WriteLine($"mods      {LightingHooks.Installed.Count} lighting hook(s) in the lighting shaders");
    }

    /// <summary>
    /// Puts the enabled code mods' character surface hooks into the characters' colour program (docs/modding.md "Character surface hooks"),
    /// before any character program is compiled; a hook left out is logged with the reason.
    /// </summary>
    internal void InstallCharacterSurfaceHooks()
    {
        var sources = new List<CharacterSurfaceHooks.Source>();
        foreach (var mod in CodeMods().Enabled)
        {
            if (mod.IsServerOnly) continue;

            try
            {
                var manifest = Content.CodeModManifest.Read(Path.Combine(mod.Folder, Content.ModList.CodeManifestFile));
                if (manifest.CharacterSurface is not { } surface) continue;
                sources.Add(new(manifest.Id, surface, File.ReadAllText(Path.Combine(mod.Folder, surface.File))));
            }
            catch (InvalidDataException)
            {
                // A manifest that cannot be read is reported when the mod loads.
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"mod       {mod.Name}: character surface hook left out: {e.Message}");
            }
        }

        if (sources.Count == 0) return;

        foreach (var (id, reason) in CharacterSurfaceHooks.Install(sources))
            Console.Error.WriteLine($"mod       {id}: character surface hook left out: {reason}");
        Console.WriteLine($"mods      {CharacterSurfaceHooks.Installed.Count} character surface hook(s) in the character shaders");
    }

    /// <summary>
    /// The lighting hook a mod's manifest declares, with its file's text; null without one. A manifest that cannot be read is reported when
    /// the mod loads, a hook file that cannot here.
    /// </summary>
    static LightingHooks.Source? LightingSource(Content.ModInfo mod)
    {
        try
        {
            var manifest = Content.CodeModManifest.Read(Path.Combine(mod.Folder, Content.ModList.CodeManifestFile));
            if (manifest.Lighting is not { } lighting) return null;

            return new LightingHooks.Source(manifest.Id, lighting, File.ReadAllText(Path.Combine(mod.Folder, lighting.File)), mod.Folder);
        }
        catch (InvalidDataException)
        {
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"mod       {mod.Name}: lighting hook left out: {e.Message}");
            return null;
        }
    }

    /// <summary>
    /// Starts the JIT warm-up now, or (with code mods enabled) once they are initialized.
    /// </summary>
    internal void StartWarmup()
    {
        if (CodeMods().Enabled.Count > 0) _warmupAfterMods = true;
        else JitWarmup.Start();
    }

    /// <summary>
    /// The code mods on disk (<see cref="ModHost.CodeMods(Content.GameInstall, bool, string?)"/>): the data phase's reading when the session has
    /// one, so the folders are scanned once.
    /// </summary>
    (List<Content.ModInfo> Enabled, List<Content.ModInfo> Disabled) CodeMods() =>
        host.DataPhase?.CodeMods()
        ?? ModHost.CodeMods(host.Install, host.Replica is null, host.GameOptions.EffectivePluginsDir());

    /// <summary>
    /// Starts the JIT warm-up held back for the code mods, once they are initialized.
    /// </summary>
    internal void StartDeferredWarmup()
    {
        if (!_warmupAfterMods) return;
        _warmupAfterMods = false;
        JitWarmup.Start(late: true);
    }

    /// <summary>
    /// Loads the enabled code mods and runs their initialization; on the boot worker. Mods whose code the data phase loaded already
    /// (<see cref="ModDataPhase"/>) are initialized from there.
    /// </summary>
    internal void StartMods(Data.GameDatabase db, PopulationData data)
    {
        // The world's body options were made from the config before this, so settings taken in from a mod reach them here.
        _builtInNotices = BuiltInMods.Adopt(host.Config, host.Install);
        Meitou.Game.Settings.BodyRates.Apply(host.Config, data.BodyOptions, includeLimits: !host.GameOptions.Server);

        if (host.DataPhase?.Mods is { } prepared) StartPrepared(prepared, host.DataPhase.Enabled, db, data);
        else LoadMods(db, data);
        host.Config.ExternalBodyCap = Mods?.Mods.Any(m => m.Manifest.Id == "dxseba.bodymorphcap") == true;

        // Every skill is added now: a weapon naming one that is not uses its category's, which the log says once (docs/modding.md "Weapon types").
        Simulation.Bodies.ModSkills.WarnUnknown(db);

        // Built-in KenshiLua compat host: stays null (zero cost) when no enabled mod has scripts/init/*.lua.
        // A loaded port that replaces an original's script keeps that script from running (docs/modding.md "Discovery").
        var replaced = (Mods?.Mods ?? [])
            .SelectMany(m => m.Manifest.ReplacesScripts)
            .ToHashSet(StringComparer.Ordinal);
        LuaSettingsStore luaSettings = new(host.Config, KeepLuaSettings, NoteSettingsChanged);
        Lua = LuaMods.TryStart(host.Install, db, data.Relations, replaced, luaSettings);
        AddOwnSystems();
    }

    /// <summary>
    /// The Lua mods' setting changes into the config (<see cref="LuaSettingsStore.Flush"/>): each frame, and before the settings are saved.
    /// </summary>
    internal void FlushLuaSettings() => Lua?.Settings.Flush();

    /// <summary>
    /// What every world is built with: the code mods' additions and the game's own systems; null when neither adds anything.
    /// </summary>
    internal SimulationExtensions? WorldExtensions => Mods?.Simulation ?? _ownOnly;

    /// <summary>
    /// The Lua mods' step (docs/simulation.md "Lua in the tick") and the server's combat recorder (<c>--combat-data</c>).
    /// </summary>
    void AddOwnSystems()
    {
        if (Lua is not null) AddWorldSystem(Lua.System);
        if (!host.GameOptions.CombatData || CombatDataFile.OpenDefault() is not { } file) return;

        host.CombatData = new CombatData(file);
        AddWorldSystem(host.CombatData.System);
    }

    /// <summary>
    /// The system joins every world built from now on, beside the code mods' systems.
    /// </summary>
    void AddWorldSystem(SystemFactory system)
    {
        if (Mods is not null) Mods.AddWorldSystem(system);
        else (_ownOnly ??= new()).Systems.Add(system);
    }

    /// <summary>
    /// Loads and initializes the enabled code mods when no data phase loaded their code (<see cref="StartPrepared"/> starts those).
    /// </summary>
    void LoadMods(Data.GameDatabase db, PopulationData data)
    {
        var (enabled, disabled) = CodeMods();
        BuiltInMods.SkipCovered(enabled, disabled);
        if (enabled.Count == 0) return;
        LogEnabled(enabled.Count);
        Mods = ModHost.Load(Options(enabled, db, data, disabled));
        Mods.Terrain.Install = host.Install;
        Mods.AudioModulations.Attach(host.Sound.Audio?.Player);
        host.WorldOptions.Post.ModPasses = Mods.PostPasses;
        if (host.ActiveCharacters is { } characters) characters.PoseModifiers = Mods.PoseModifiers;
        Mods.Graphics.Bind(host.WorldOptions.Post);

        // No mod was found with a data phase, so an entry that is one anyway has it where the scan cannot see it.
        foreach (var mod in Mods.Mods.Where(m => m.Instance is IModDataPhase)) ModHost.NoteUnscannedDataPhase(mod);

        KeepModSettings(Mods);
    }

    /// <summary>
    /// Initializes the mods the data phase loaded (<see cref="ModHost.Start"/>).
    /// </summary>
    void StartPrepared(ModHost prepared, IReadOnlyList<Content.ModInfo> enabled, Data.GameDatabase db, PopulationData data)
    {
        if (enabled.Count == 0) return;
        LogEnabled(enabled.Count);
        prepared.Start(Options(enabled, db, data));
        Mods = prepared;
        Mods.Terrain.Install = host.Install;
        Mods.AudioModulations.Attach(host.Sound.Audio?.Player);
        host.WorldOptions.Post.ModPasses = Mods.PostPasses;
        if (host.ActiveCharacters is { } characters) characters.PoseModifiers = Mods.PoseModifiers;
        Mods.Graphics.Bind(host.WorldOptions.Post);
        KeepModSettings(prepared);
    }

    /// <summary>
    /// Keeps a value a mod sets itself (ModSetting.Set, Reset) as the page's are, on either start path; the page's own change is kept twice, the
    /// same value. Each change is also written to the file soon after (<see cref="WriteModSettings"/>).
    /// </summary>
    void KeepModSettings(ModHost mods)
    {
        foreach (var group in mods.Settings)
        {
            group.Changed += host.Config.KeepModSetting;
            group.Changed += _ => NoteSettingsChanged();
            group.PresetsChanged += _ => NoteSettingsChanged();
            group.UsePresets(host.Config.ModSettingPresets.GetValueOrDefault(group.ModId));
            group.PresetsChanged += host.Config.KeepModPresets;
        }
    }

    /// <summary>
    /// Keeps a Lua mod's setting presets as a code mod's are; its values the store keeps itself (<see cref="LuaSettingsStore"/>).
    /// </summary>
    void KeepLuaSettings(ModSettingsGroup group)
    {
        group.PresetsChanged += _ => NoteSettingsChanged();
        group.UsePresets(host.Config.ModSettingPresets.GetValueOrDefault(group.ModId));
        group.PresetsChanged += host.Config.KeepModPresets;
    }

    /// <summary>
    /// The settings groups the Mods page shows: the code mods', then the Lua mods' declared ones.
    /// </summary>
    internal IReadOnlyList<ModSettingsGroup> SettingsGroups()
    {
        IReadOnlyList<ModSettingsGroup> code = Mods?.Settings ?? [];
        if (Lua?.Settings.Groups is not { Count: > 0 } lua) return code;

        return [.. code, .. lua];
    }

    /// <summary>
    /// Before the world is drawn: lays the mods' overrides of the look settings over the options (docs/modding.md "Graphics overrides").
    /// </summary>
    internal void ApplyGraphicsOverrides() => Mods?.Graphics.Apply();

    /// <summary>
    /// After the world is drawn: the options hold the player's values again.
    /// </summary>
    internal void RestoreGraphicsOverrides() => Mods?.Graphics.Restore();

    /// <summary>
    /// Notes that a mod's setting or preset changed and the config holds a value its file does not.
    /// </summary>
    void NoteSettingsChanged() => Volatile.Write(ref _settingsChangedAt, System.Diagnostics.Stopwatch.GetTimestamp());

    /// <summary>
    /// Once a frame: writes <c>meitou.user.json</c> when a mod's setting changed and none has for <see cref="SettingsWriteSeconds"/>, so a
    /// value a mod sets from its own window or key is on disk before the game closes (a crash loses no more than those seconds).
    /// </summary>
    void WriteModSettings()
    {
        long changed = Volatile.Read(ref _settingsChangedAt);
        if (changed == 0 || System.Diagnostics.Stopwatch.GetElapsedTime(changed).TotalSeconds < SettingsWriteSeconds) return;

        // A change since the read keeps its own time: the next frames write again.
        Interlocked.CompareExchange(ref _settingsChangedAt, 0, changed);

        // A hosted game's server shares its host's file, which the host's game writes (docs/replication.md "World settings").
        if (!host.GameOptions.StopWithHost) host.Config.Save();
    }

    /// <summary>
    /// The log line naming how many code mods start.
    /// </summary>
    static void LogEnabled(int count) =>
        Console.WriteLine($"mods      {count} code mod(s) enabled; Harmony {ModHost.HarmonyVersion}, code-mod API {ModApi.Version}");

    /// <summary>
    /// What the mods are loaded or initialized with: the data, the population, the running world and the player's saved settings.
    /// </summary>
    ModHostOptions Options(IReadOnlyList<Content.ModInfo> enabled, Data.GameDatabase db, PopulationData data,
        IReadOnlyList<Content.ModInfo>? disabled = null) =>
        new(enabled, db, data, () => (host.Session as WorldSession)?.World, SavedSettings, RunningVersion(), disabled)
        {
            Session = () => host.Session,
            KenshiDataDir = host.Install.DataDirectory,
        };

    /// <summary>
    /// The player's saved settings of a mod by its id, or null.
    /// </summary>
    IReadOnlyDictionary<string, string>? SavedSettings(string id) => host.Config.ModSettings.TryGetValue(id, out var saved) ? saved : null;

    /// <summary>
    /// The mods' interface extensions and their load notices, for a new interface.
    /// </summary>
    internal void ConnectModUi(PlayerInterface ui)
    {
        foreach (var notice in _builtInNotices) ui.Notice(notice);
        Lua?.AttachUi(ui);
        if (Mods is null) return;
        Mods.RegisterUi((extension, folder, texts) => ui.RegisterUiExtension(extension, folder, texts));
        ui.ConnectModHud(Mods.RegisterMeitouUi);
        Mods.AttachInterface(new Game.Ui.PlayerModInterface(ui));
        if (!Mods.Objects.IsEmpty) ui.ModObjects = Mods.Objects;
        if (Mods.ArrangesFactionList) ui.FactionWindow.ArrangeList = Mods.ArrangeFactionList;
        if (Mods.JobTypeTexts.Count > 0) ui.OrdersPanel.JobTypeTexts = Mods.JobTypeTexts;
        if (Mods.JobTypeLabels.Count > 0) ui.OrdersPanel.JobTypeLabels = Mods.JobTypeLabels;
        if (Mods.StatsContent.Any) ui.ModStats = Mods.StatsContent;
        if (Mods.Tutorials.Count > 0) ui.TutorialWindow.ModTutorials = Mods.Tutorials;
        foreach (var notice in Mods.Notices) ui.Notice(notice, true);
    }

    /// <summary>
    /// Once a frame before the draw, in both loops (after the blood, the trails and the wakes): the mods' hits, frames, projectiles, building events,
    /// effects, trails, terrain decals, tracers and glows, a pending write of their settings, and their faults' notices.
    /// </summary>
    internal void UpdateModsFrame()
    {
        FlushLuaSettings();
        UpdateModHits();
        UpdateModFrames();
        UpdateModProjectiles();
        UpdateModBuildingEvents();
        UpdateModEffects();
        UpdateModTrails();
        UpdateModDecals();
        UpdateModTracers();
        UpdateModGlows();
        WriteModSettings();
        UpdateModFaults();
    }

    /// <summary>
    /// <see cref="UpdateModsFrame"/> under the character editor, where the Vulkan and <c>--no-gpu</c> loops do not prepare the world's frame: the mods'
    /// frames, a pending write of their settings and their faults' notices. The feeds and effects wait for the world's next frame: what empties the
    /// renderer's lists (the tracers) does not run under the editor; loose pieces queued under <c>--no-objects</c> are dropped here so they do not
    /// accumulate.
    /// </summary>
    internal void UpdateModsEditorFrame()
    {
        FlushLuaSettings();
        UpdateModFrames();
        host.Gpu?.DebrisPieces.Clear();
        WriteModSettings();
        UpdateModFaults();
    }

    /// <summary>
    /// Once a frame, after the blood: the combat hits the world published since the last frame to the mods' feeds (docs/modding.md "Hit feed"). A new
    /// world gets a new queue, so the old world's hits never reach it.
    /// </summary>
    void UpdateModHits()
    {
        bool wantsCode = Mods is { WantsCombatHits: true };
        bool wantsLua = Lua is { HasRunningMods: true };
        if (!wantsCode && !wantsLua) return;
        var events = host.Session.Events;
        if (_hitsFor != host.Session.Epoch)
        {
            _hitsFor = host.Session.Epoch;
            events.Clear(EventStreams.Hits);
            events.Want(EventStreams.Hits, true);
            return;
        }
        _frameHits.Clear();
        while (events.TryTakeCombatHit(out var hit)) _frameHits.Add(hit);
        if (wantsCode) Mods!.DeliverCombatHits(_frameHits);
        if (wantsLua && host.Session is WorldSession local) Lua!.RecordCombatHits(local.World, _frameHits);
    }

    /// <summary>
    /// Once a frame, after the hits: the bolts' changes between the shown snapshots to the mods' projectile feeds (docs/modding.md "Projectile
    /// feed"). Nothing without a feed; a new world is taken as it is, telling nothing of its bolts already there.
    /// </summary>
    void UpdateModProjectiles()
    {
        if (Mods is not { WantsProjectiles: true } || host.Session?.CurrentSnapshot is not { } snapshot) return;

        if (_boltsAt.Epoch != host.Session.Epoch)
        {
            _bolts.Reset(snapshot.Projectiles);
            _boltsAt = (host.Session.Epoch, snapshot.Tick);
            return;
        }
        if (snapshot.Tick == _boltsAt.Tick) return;

        _boltsAt.Tick = snapshot.Tick;
        _frameBolts.Clear();
        _bolts.Look(snapshot.Projectiles, _frameBolts);
        Mods.DeliverProjectiles(_frameBolts);
    }

    /// <summary>
    /// Once a frame, after the hits: the mods' queued effects start and the playing ones follow their characters (docs/modding.md "Visual
    /// effects"). Nothing without code mods; a new world drops the old world's effects.
    /// </summary>
    void UpdateModEffects()
    {
        if (Mods is null) return;

        var effects = Mods.Effects;
        _effectPlayer ??= new ModEffectPlayer(host);
        effects.Resolve ??= _effectPlayer.Resolve;
        effects.Exists ??= _effectPlayer.Exists;
        effects.Locate ??= _effectPlayer.Place;
        long epoch = host.Session?.Epoch ?? 0;
        if (_effectsFor != epoch)
        {
            _effectsFor = epoch;
            effects.Clear();
        }
        if (!effects.Idle) _effectPlayer.Advance(effects);
    }

    /// <summary>
    /// Once a frame, after the effects: the mods' trails sample their anchors by the particles' frame clock and hand their quads to the particles
    /// (docs/modding.md "Trails"). Nothing without code mods; a new world drops the old world's trails.
    /// </summary>
    void UpdateModTrails()
    {
        if (Mods is null) return;

        var trails = Mods.Trails;
        long epoch = host.Session?.Epoch ?? 0;
        if (_trailsFor != epoch)
        {
            _trailsFor = epoch;
            trails.Clear();
        }
        if (host.Gpu?.Particles is not { } particles) return;

        _effectPlayer ??= new ModEffectPlayer(host);
        if (trails.Count > 0 || particles.Ribbons.Count > 0) trails.Advance(particles.LastStep, _effectPlayer, particles.Ribbons);
    }

    /// <summary>
    /// Once a frame: drains code mods' display-only terrain decals into <see cref="Effects.BloodDecals.DecalStore"/> (docs/modding.md "Terrain
    /// decals"); without the store (the Blood setting off) they are dropped, so the queue does not stay full. A new world drops the old one's.
    /// </summary>
    void UpdateModDecals()
    {
        if (Mods is null) return;

        var decals = Mods.Decals;
        long epoch = host.Session?.Epoch ?? 0;
        if (_decalsFor != epoch)
        {
            _decalsFor = epoch;
            decals.Clear();
        }
        if (decals.Count == 0) return;

        if (host.BloodDecals?.DecalStore is { } store) decals.Drain(store);
        else decals.Clear();
    }

    /// <summary>
    /// Once a frame, after the bolts' tracers: drains code mods' display-only tracer streaks into
    /// <see cref="Rendering.Particles.ParticleRenderer.Tracers"/> (docs/modding.md "Tracers"); without the particles they are dropped, so the queue
    /// does not stay full. A new world drops the old one's.
    /// </summary>
    void UpdateModTracers()
    {
        if (Mods is null) return;

        var tracers = Mods.Tracers;
        long epoch = host.Session?.Epoch ?? 0;
        if (_tracersFor != epoch)
        {
            _tracersFor = epoch;
            tracers.Clear();
        }
        if (tracers.Count == 0) return;

        if (host.Gpu?.Particles is { } particles) tracers.Drain(particles.Tracers);
        else tracers.Clear();
    }

    /// <summary>
    /// Once a frame: diffs <see cref="Simulation.WorldSnapshot.Buildings"/> when the visible revision changes and notifies
    /// <see cref="ModContext.AddBuildingEventFeed"/> subscribers (docs/modding.md "Building event feed").
    /// </summary>
    void UpdateModBuildingEvents()
    {
        if (Mods is not { BuildingEvents.Any: true } mods || host.Session is not { } session) return;

        var snapshot = session.CurrentSnapshot;
        var at = (Epoch: session.Epoch, Built: snapshot.VisibleBuildingsRevision);
        if (at.Epoch != _buildingEventsAt.Epoch)
        {
            mods.BuildingEvents.Reset();
            _buildingEventsAt = (at.Epoch, -1);
        }
        if (at.Built == _buildingEventsAt.Built) return;

        _buildingEventsAt = at;
        mods.BuildingEvents.Advance(snapshot.Buildings, snapshot.BuildingView);
    }

    /// <summary>
    /// Once a frame: ages the mods' glows by the game clock (pause and game speed hold and hasten them) and hands them to the character
    /// renderer by draw key (docs/modding.md "Glow"). Nothing without code mods; a new world drops the old world's glows.
    /// </summary>
    void UpdateModGlows()
    {
        if (Mods is null) return;

        var glows = Mods.Glows;
        long epoch = host.Session?.Epoch ?? 0;
        double now = host.Session?.ShownGameSeconds ?? 0;
        if (_glowsFor.Epoch != epoch)
        {
            _glowsFor = (epoch, now);
            glows.Clear();
            Game.Rendering.Characters.CharacterSurfaceHooks.ClearValues();
        }
        glows.Advance((float)Math.Clamp(now - _glowsFor.Seconds, 0, 1));
        _glowsFor.Seconds = now;
        ShowGlows(glows);
        ShowSurfaceValues();
    }

    /// <summary>
    /// Puts this frame's glows into the character renderer's table (left empty when none glow).
    /// </summary>
    void ShowGlows(ModGlows glows)
    {
        if (host.Gpu?.Characters is not { } crowd) return;

        crowd.Glows.Clear();
        host.Gpu.ThroughKeys.Clear();
        if (glows.Count == 0) return;

        glows.Current(_frameGlows);
        foreach (var (target, glow) in _frameGlows)
        {
            long key = host.Characters.DrawKey(target.On);
            crowd.SetGlow(key, target, glow.Colour, glow.Strength, glow.Mode);
            if (glow.ThroughWalls) host.Gpu.ThroughKeys.Add((key, new Vector4(glow.Colour, Math.Clamp(glow.Strength, 0, 1))));
        }
    }

    /// <summary>
    /// Puts this frame's surface hook values (<c>CharacterSurface.SetValue</c>) into the character renderer's table, by draw key.
    /// </summary>
    void ShowSurfaceValues()
    {
        if (host.Gpu?.Characters is not { } crowd) return;

        crowd.SurfaceValues.Clear();
        foreach (var (key, value) in Game.Rendering.Characters.CharacterSurfaceHooks.Values)
        {
            long draw = host.Characters.DrawKey(key.Character);
            if (!crowd.SurfaceValues.TryGetValue(draw, out var values)) crowd.SurfaceValues[draw] = values = [];
            values[(key.Hook, key.Slot)] = value;
        }
    }

    /// <summary>
    /// Once a frame: a notice for each mod system the world stopped after a fault (docs/modding.md "Tick systems") and one for each mod that
    /// failed anywhere as built for another version of the game (<see cref="Content.CodeModFaults.Tell"/>).
    /// </summary>
    void UpdateModFaults()
    {
        if (Mods is null) return;

        while (Content.CodeModFaults.TryTakeNotice(out var outdated)) Notice(outdated);
        if (host.Session is not { } session) return;

        while (session.Events.TryTakeModFaultNotice(out var notice)) Notice(notice);
    }

    /// <summary>
    /// This build's nearest game tag (<c>v*</c>, Meitou.Game.csproj) as a version for <c>gameVersion</c> ranges; null for a build without one (no git
    /// history), which passes every range.
    /// </summary>
    internal static Content.CodeModVersion? RunningVersion() => Content.CodeModVersion.OfTag(BuildVersion.Tag);

    /// <summary>
    /// The code mods running (none without code mods), tagged with this build's version.
    /// </summary>
    Content.CodeModEnvironment CurrentModEnvironment() => Mods?.Environment(BuildVersion.Tag) ?? new(BuildVersion.Tag, []);

    /// <summary>
    /// The save data of the world's mod systems and of the Lua mods, and the code mods running (<c>meitou-mods/environment.json</c>), into the save
    /// being captured; between ticks. A game without code mods writes the environment only over a save that had one, so it then records that none
    /// run.
    /// </summary>
    internal void CaptureModData(World world, Data.Save.SaveGame game)
    {
        Mods?.CaptureSaveData(world, game.ModData);
        Lua?.CaptureSaveData(world, game.ModData);
        if (Mods is not null || game.ModEnvironment is not null || host.Saves.LoadedSave?.Source.ModEnvironment is not null)
            game.ModEnvironment = CurrentModEnvironment().ToJson();
    }

    /// <summary>
    /// After a load: what changed in the code mods since the save was made, as notices (docs/modding-dependencies.md "Saves"). Never refuses and
    /// never throws: it runs after the world is replaced, so a fault here would cut the rest of the load short.
    /// </summary>
    internal void NoticeModChanges(Data.Save.SaveGame save)
    {
        try
        {
            if (Mods is { } mods && host.Session is WorldSession session)
            {
                foreach (string mod in mods.RejectedSaveMods(session.World))
                {
                    Notice(Loc.Tr("Mod save data could not be read ({1}); the original file is kept unchanged.",
                        Data.Save.SaveFolder.ModDataName(mod)));
                }
            }

            NoticeModChangesSince(save);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"mods      the save's code-mod record was not compared: {e}");
        }
    }

    /// <summary>
    /// Compares the save's code-mod record with the mods running now and notices each change.
    /// </summary>
    void NoticeModChangesSince(Data.Save.SaveGame save)
    {
        if (save.ModEnvironment is not { } bytes) return;
        if (Content.CodeModEnvironment.TryRead(bytes) is not { } saved)
        {
            Console.Error.WriteLine("mods      the save's code-mod record could not be read; not compared");
            return;
        }
        foreach (var line in BuiltInMods.WithoutCovered(saved).ChangesTo(CurrentModEnvironment()))
        {
            Console.WriteLine($"mods      save: {line}");
            host.Player.Notice(line, true);
        }
    }

    /// <summary>
    /// Once a frame, after the hits: the mods' per-frame callbacks get what the host shows (docs/modding.md "Frame") and the frame's meshes are
    /// drawn (the formation drag's figures, the mods'). Nothing over the title (no world shown). The built-in KenshiLua mods (<see cref="Lua"/>)
    /// get the frame's view first, whether or not code mods want frames; they run in the world's tick.
    /// </summary>
    void UpdateModFrames()
    {
        if (host.Player is null || host.Player.TitleOpen) return;

        Lua?.UpdateFrame(host);

        var meshes = Mods?.Meshes ?? (_meshes ??= new());
        meshes.Host ??= host;
        host.Player.Formations.Draw(meshes);
        Mods?.Outlines.BeginFrame();
        if (Mods is { WantsFrames: true } mods)
        {
            mods.Navigation.Nav ??= () => host.Nav;
            if (host.Session is WorldSession local) local.World.NavShapes = mods.Navigation;
            host.Characters.Motions.Clear();
            (_frame ??= new ModFrame(host)).Advance();
            mods.DeliverFrame(_frame);
        }

        meshes.EndFrame();
    }

    /// <summary>
    /// The engine's own frame meshes (the formation drag's figures) without code mods; with them, the mods' host draws them too, so one host keeps
    /// the frame's moving meshes.
    /// </summary>
    ModMeshHost? _meshes;

    /// <summary>
    /// The frame the mods read, made with the first callback (its reads are live).
    /// </summary>
    ModFrame? _frame;

    /// <summary>
    /// The objects the mods' frame callbacks outlined (docs/modding.md "Object outlines"), appended to <paramref name="into"/>: what the host's
    /// outline step adds to the building outline.
    /// </summary>
    internal void AppendModOutlines(List<(string Key, float Floor, System.Numerics.Vector4 Colour)> into) => Mods?.Outlines.AppendTo(into);

    /// <summary>
    /// A save folder was written: its full path to the mods' save-written listeners (docs/modding.md "Persistence"); on the host's thread.
    /// </summary>
    internal void TellSaveWritten(string folder) => Mods?.TellSaveWritten(Path.GetFullPath(folder));

    /// <summary>
    /// The save's mod data into the systems of the world just loaded from it; between ticks, before the first.
    /// </summary>
    internal void RestoreModData(World world, Data.Save.SaveGame save) => Mods?.RestoreSaveData(world, save.ModData);

    /// <summary>
    /// The save's Lua mod data to the Lua mods, once the world loaded from it is the session's: their scripts outlive a world, so a load that
    /// fails must not reach them. Between ticks, before the first.
    /// </summary>
    internal void RestoreLuaData(World world, Data.Save.SaveGame save) => Lua?.RestoreSaveData(world, save.ModData);

    /// <summary>
    /// The squads of the world just loaded that a code mod made autonomous or kept out of the faction size count, when that mod is not running now
    /// (not installed, refused or failed to start), go back to the player (<see cref="Simulation.Ai.SquadAutonomy.DropUnowned"/>) and count again
    /// (<see cref="Simulation.Factions.SquadManagement.DropUnownedUncounted"/>), and lose the shops, purses, sleep and squad AI options it
    /// gave them, each with a notice; the NPC platoons it held in its name move on their own again
    /// (<see cref="Simulation.Population.PopulationSystem.DropUnownedHolds"/>) and the player towns it let guest residents into house none again
    /// (<see cref="Simulation.Population.PopulationSystem.DropUnownedGuestResidents"/>), a log line each; between ticks, before the first.
    /// </summary>
    internal void DropUnownedAutonomy(World world)
    {
        var running = (Mods?.Mods ?? [])
            .Select(m => m.Manifest.Id)
            .ToHashSet(StringComparer.Ordinal);
        int dropped = Simulation.Ai.SquadAutonomy.DropUnowned(world, running.Contains);
        if (dropped > 0) Notice($"{dropped} squad(s) run by a mod that is not loaded are yours again.");

        int counted = Simulation.Factions.SquadManagement.DropUnownedUncounted(world, running.Contains);
        if (counted > 0) Notice($"{counted} squad(s) a mod that is not loaded kept out of your faction size count are counted again.");

        int shops = Simulation.Trading.TradeSystem.DropUnownedShops(world, running.Contains, out int grounded);
        if (shops > 0) Notice(ShopsClosed(shops, grounded));

        int purses = Simulation.Factions.SquadManagement.DropUnownedPurses(world, running.Contains);
        if (purses > 0) Notice($"{purses} squad purse(s) of a mod that is not loaded went into your money.");

        int woken = Simulation.Factions.SquadManagement.DropUnownedDormant(world, running.Contains);
        if (woken > 0) Notice($"{woken} squad(s) a mod that is not loaded put to sleep are awake again.");

        int options = Simulation.Factions.SquadManagement.DropUnownedOptions(world, running.Contains);
        if (options > 0)
        {
            Notice(Meitou.Localisation.Loc.Tr(
                "{1} squad(s) given their own squad AI options by a mod that is not loaded follow yours again.", options));
        }

        // NPC platoons a missing mod held go back to the population; the player sees no change, so the log only.
        int released = Simulation.Population.PopulationSystem.DropUnownedHolds(world, running.Contains);
        if (released > 0)
            Console.WriteLine($"mods      {released} platoon(s) a mod that is not loaded held move on their own again.");

        // Player towns a missing mod let other factions' residents into house none again, as the game's own.
        int towns = Simulation.Population.PopulationSystem.DropUnownedGuestResidents(world, running.Contains);
        if (towns > 0)
            Console.WriteLine($"mods      {towns} town(s) a mod that is not loaded let guest residents into make none again.");

        // Towns a missing mod gave another owner or other squads are their version's again.
        int claims = Simulation.Population.PopulationSystem.DropUnownedTownClaims(world, running.Contains);
        if (claims > 0)
            Console.WriteLine($"mods      {claims} town(s) a mod that is not loaded claimed are as the game has them again.");
    }

    /// <summary>
    /// The notice for the shops closed at a load: their goods went to the squads' members, and what did not fit onto the ground.
    /// </summary>
    static string ShopsClosed(int shops, int dropped) => dropped == 0
        ? $"{shops} shop(s) a mod that is not loaded gave your squads are closed; their goods went to the squads' members."
        : $"{shops} shop(s) a mod that is not loaded gave your squads are closed; their goods went to the squads' members where they fit, "
            + $"and {dropped} stack(s) lie on the ground by the squads.";

    /// <summary>
    /// Shows a line about the mods to the player and in the console.
    /// </summary>
    void Notice(string line)
    {
        Console.WriteLine($"mods      {line}");
        host.Player.Notice(line, true);
    }

    /// <summary>
    /// The mods' key actions, in load order (none without code mods), for the bindings (<see cref="GameBoot.UseSavedBindings"/>).
    /// </summary>
    internal IReadOnlyList<Game.Host.Input.ModKeyAction> KeyActions => Mods?.KeyActions ?? [];

    /// <summary>
    /// Once a control tick on the host's thread: each mod key action's held state, and its press for each one pressed this tick (docs/modding.md
    /// "Key actions"), with the snapshot on screen, the selection and the command queue; none over the title or a loading cover.
    /// </summary>
    internal void PressKeyActions(Game.Host.Input.ActionState actions)
    {
        var keyActions = KeyActions;
        if (keyActions.Count == 0) return;

        bool playing = host.Player is { TitleOpen: false } && !host.Transitions.Covered;
        Game.Host.Input.ModKeyContext? context = null;
        foreach (var action in keyActions)
        {
            action.Held = playing && actions.Held(action.Action);
            if (!playing || !actions.Pressed(action.Action)) continue;

            context ??= KeyContext();
            bool wasFaulted = action.Faulted;
            if (context.Frame is { } frame) frame.CurrentMod = action.Owner;
            try
            {
                action.Press(context);
            }
            finally
            {
                if (context.Frame is { } done) done.CurrentMod = null;
            }
            if (!wasFaulted && action.Faulted)
            {
                context.Frame?.ReleaseAll(action.Owner);
                Mods?.DropGraphics(action.Owner);
            }
        }
    }

    /// <summary>
    /// A key action press's context: the snapshot on screen, the selection, the tick, the command queue and the modifiers held now.
    /// </summary>
    Game.Host.Input.ModKeyContext KeyContext()
    {
        var input = host.Session.Input;
        bool Held(Game.Host.Input.Key left, Game.Host.Input.Key right) => input.IsHeld(left) || input.IsHeld(right);

        return new Game.Host.Input.ModKeyContext(host.Session.CurrentSnapshot, host.Player.SelectedIds(), host.Session.CommandTick,
            host.Session.Enqueue)
        {
            Frame = _frame ??= new ModFrame(host),
            Ctrl = Held(Game.Host.Input.Key.LeftControl, Game.Host.Input.Key.RightControl),
            Shift = Held(Game.Host.Input.Key.LeftShift, Game.Host.Input.Key.RightShift),
            Alt = Held(Game.Host.Input.Key.LeftAlt, Game.Host.Input.Key.RightAlt),
        };
    }

    /// <summary>
    /// The debug menu rows the mods registered, after the game's own.
    /// </summary>
    internal IReadOnlyList<ModDebugCommand> ModDebugRows => Mods?.DebugCommands ?? [];

    /// <summary>
    /// The dev console commands the mods registered.
    /// </summary>
    internal IReadOnlyList<ModConsoleCommand> ModConsoleCommands => Mods?.ConsoleCommands ?? [];

    /// <summary>
    /// A mod's console command: its handler with the words, the selection, the camera target and the snapshot; its return is printed, a throw shows
    /// as an error line.
    /// </summary>
    internal void ModConsoleRun(ModConsoleCommand command, IReadOnlyList<string> words, Game.DevTools.DevConsole console)
    {
        var snapshot = host.Session.CurrentSnapshot;
        var selected = snapshot.Characters.Where(c => c.Selected).Select(c => c.Id).ToArray();
        var context = new ConsoleCommandContext(words, selected, host.Session.Camera.Current.Target, snapshot, host.Session.CommandTick,
            host.Session.Enqueue);
        try
        {
            if (command.Run(context) is { Length: > 0 } text) console.Print(text);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"mod       {command.Owner}: console command '{command.Name}' failed: {e}");
            Content.CodeModFaults.Tell(command.Owner, e);
            console.Error($"{command.Owner}: {e.GetBaseException().Message}");
        }
    }

    /// <summary>
    /// The debug menu's rows: the game's labels, then the mods'.
    /// </summary>
    internal int DebugRowCount => DebugMenu.DebugLabels.Length + ModDebugRows.Count;

    /// <summary>
    /// A debug menu row's label: the game's, or the mod's command with its owner in brackets.
    /// </summary>
    internal string DebugLabel(int row)
    {
        if (row < DebugMenu.DebugLabels.Length) return DebugMenu.DebugLabels[row];
        var command = ModDebugRows[row - DebugMenu.DebugLabels.Length];
        return $"{command.Label} [{command.Owner}]";
    }

    /// <summary>
    /// Grows the debug menu's typed fields to one per row.
    /// </summary>
    internal void EnsureDebugFields()
    {
        while (host.DebugMenu.DebugFields.Count < DebugRowCount) host.DebugMenu.DebugFields.Add("");
    }

    /// <summary>
    /// A mod's debug row: its handler with the field, the selection and the camera target; a throw shows as the status line.
    /// </summary>
    internal string ModDebugApply(int row, string field, CharacterId[] selected, Vector3 here, long tick)
    {
        var command = ModDebugRows[row];
        var context = new DebugCommandContext(field, selected, here, tick, host.Session.Enqueue);
        try
        {
            return command.Run(context) ?? "";
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"mod       {command.Owner}: debug command '{command.Label}' failed: {e}");
            Content.CodeModFaults.Tell(command.Owner, e);
            return $"{command.Owner}: {e.GetBaseException().Message}";
        }
    }
}
