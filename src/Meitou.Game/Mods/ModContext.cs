using HarmonyLib;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Ui;
using Meitou.Game.Audio;
using Meitou.Game.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Items;
using Meitou.Simulation.Network;
using Meitou.Simulation.Population;

namespace Meitou.Modding;

/// <summary>
/// What a mod gets in <see cref="IMod.Initialize"/> (docs/modding.md "Lifecycle"): the merged data, its folder, a log, its random purpose, its
/// Harmony instance, the command queue, and the registration surface. Registering is only allowed during <see cref="IMod.Initialize"/>; the
/// registrations take effect when it returns.
/// </summary>
public sealed class ModContext
{
    /// <summary>
    /// The registry the mod's registrations are committed to when its <see cref="IMod.Initialize"/> returns.
    /// </summary>
    readonly ModRegistry _registry;
    /// <summary>
    /// The current world, if any: the tick and the command queue.
    /// </summary>
    readonly Func<World?> _world;
    /// <summary>
    /// The running session, if the host has one; it takes the tick and the command queue before <see cref="_world"/> does.
    /// </summary>
    readonly Func<Game.Host.ISessionView?>? _session;
    /// <summary>
    /// The mod's saved setting values (key to text), applied by <see cref="AddSettings"/>; null when none were saved.
    /// </summary>
    readonly IReadOnlyDictionary<string, string>? _savedSettings;
    /// <summary>
    /// The mod's Harmony instance, made on first use.
    /// </summary>
    Harmony? _harmony;

    /// <summary>
    /// Made by the host for one mod before its <see cref="IMod.Initialize"/>; its random purpose comes from the manifest id.
    /// </summary>
    internal ModContext(LoadedMod mod, ModRegistry registry, GameDatabase data, PopulationData population, Func<World?> world,
        IReadOnlyDictionary<string, string>? savedSettings = null, Func<Game.Host.ISessionView?>? session = null, string? kenshiDataDir = null)
    {
        Mod = mod;
        this._registry = registry;
        this._world = world;
        this._session = session;
        this._savedSettings = savedSettings;
        Data = data;
        Population = population;
        KenshiDataDir = kenshiDataDir;
        RngPurpose = (RngPurpose)(uint)(Rng.StableHash(mod.Manifest.Id) | 0x8000_0000UL);
    }

    /// <summary>
    /// The mod this context belongs to.
    /// </summary>
    internal LoadedMod Mod { get; }
    /// <summary>
    /// What the mod registers during its <see cref="IMod.Initialize"/>, committed when it returns.
    /// </summary>
    internal ModRegistrations Pending { get; } = new();
    /// <summary>
    /// Whether registering is allowed: true during <see cref="IMod.Initialize"/>, cleared when it returns.
    /// </summary>
    internal bool Open { get; set; } = true;

    /// <summary>
    /// The manifest id: keys the mod's save data, its Harmony instance and its log lines.
    /// </summary>
    public string Id => Mod.Manifest.Id;

    /// <summary>
    /// The mod's name (its <c>.mod</c> file's stem), as <c>mods.cfg</c> lists it.
    /// </summary>
    public string Name => Mod.Info.Name;

    /// <summary>
    /// The mod's folder (where its <c>.mod</c> file and code are).
    /// </summary>
    public string Folder => Mod.Info.Folder;

    /// <summary>
    /// Resolved read-only path to the active Kenshi installation's <c>data\</c> directory (null in headless or data-free tests).
    /// </summary>
    public string? KenshiDataDir { get; }
    /// <summary>
    /// The mod's code manifest.
    /// </summary>
    public CodeModManifest Manifest => Mod.Manifest;

    /// <summary>
    /// Whether this mod is marked <c>"serverOnly": true</c> in <c>meitou.json</c> (loaded on the simulation host only, omitted from multiplayer
    /// client mod parity, and refused client-only or client-synced registrations).
    /// </summary>
    public bool IsServerOnly => Manifest.ServerOnly;

    /// <summary>
    /// The game data with every enabled mod merged in.
    /// </summary>
    public GameDatabase Data { get; }

    /// <summary>
    /// The simulation's view of the data (factions, relations, bodies, items...), shared by every world.
    /// </summary>
    public PopulationData Population { get; }

    /// <summary>
    /// The mod's own purpose for <see cref="Rng.Hash"/>: derived from the manifest id, never one of the vanilla purposes, so its rolls never share a
    /// stream.
    /// </summary>
    public RngPurpose RngPurpose { get; }

    /// <summary>
    /// The id of this mod's carrier <paramref name="number"/> (docs/modding.md "Carriers"): the mod's own numbers never meet another mod's.
    /// </summary>
    public Meitou.Simulation.Carriers.CarrierId Carrier(int number) => Meitou.Simulation.Carriers.CarrierId.Of(Id, number);

    /// <summary>
    /// The mod's Harmony instance (id: the manifest id) on the game's one copy of Harmony.
    /// </summary>
    public Harmony Harmony => _harmony ??= new Harmony(Id);

    /// <summary>
    /// Whether the mod used its Harmony instance.
    /// </summary>
    internal bool HasHarmony => _harmony is not null;

    /// <summary>
    /// The entry instance of a declared dependency (docs/modding-dependencies.md "Using a dependency"), typed as the framework's own type or an
    /// interface it implements; null for an optional dependency that did not load. Dependencies initialize first, so what they registered is in
    /// place. Throws for an id the manifest does not declare, or when the entry is not a <typeparamref name="T"/>. For an optional one, test
    /// <see cref="HasDependency"/> first and keep code naming its types in a separate non-inlined method: the JIT resolves a method's types when it
    /// compiles it.
    /// </summary>
    public T? Dependency<T>(string id) where T : class
    {
        var declared = Manifest.DependsOn.FirstOrDefault(d => d.Id == id)
            ?? throw new InvalidOperationException($"{Id}: '{id}' is not in the manifest's dependencies; declare it to use it.");
        if (Mod.Dependencies.FirstOrDefault(m => m.Manifest.Id == declared.Id) is not { } loaded) return null;
        if (loaded.Instance is T entry) return entry;
        string actual = loaded.Instance?.GetType().FullName ?? "none";
        throw new InvalidCastException($"{Id}: dependency '{id}' has entry {actual}, which is not a {typeof(T).FullName}.");
    }

    /// <summary>
    /// Whether a declared dependency loaded: always true for a required one (the mod would have been refused), false for an absent optional one.
    /// </summary>
    public bool HasDependency(string id) => Mod.Dependencies.Any(m => m.Manifest.Id == id);

    /// <summary>
    /// The running world's tick, for a command's <see cref="SimCommand.Tick"/>; 0 before the first world.
    /// </summary>
    public long Tick => _session?.Invoke()?.CommandTick ?? _world()?.Tick ?? 0;

    /// <summary>
    /// Queues a command for the running world (any thread); its <see cref="SimCommand.Tick"/> says when it applies. Dropped (and logged) before the
    /// first world.
    /// </summary>
    public void Enqueue(SimCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (_session?.Invoke() is { } session) session.Enqueue(command);
        else if (_world() is { } w) w.Commands.Enqueue(command);
        else Log($"no world yet: dropped {command.GetType().Name}");
    }

    /// <summary>
    /// Plays a named sound event on a character, from any thread (docs/modding.md "Sounds"): <see cref="World.PostSound(string, CharacterId,
    /// string?, string?)"/> on the running world; nothing before the first world or without audio. A name ending in <c>.wav</c> is a loose file
    /// under the mod's folder (<see cref="PostSound(string, EffectAnchor, float)"/>), here and in the other two calls.
    /// </summary>
    public void PostSound(string eventName, CharacterId on, string? switchGroup = null, string? switchValue = null) =>
        PostSound(eventName, on, out _, switchGroup, switchValue);

    /// <summary>
    /// <see cref="PostSound(string, CharacterId, string?, string?)"/>, giving the <paramref name="handle"/> that stops it
    /// (<see cref="Simulation.SoundHandle.Stop"/>; <see cref="Simulation.SoundHandle.None"/> when nothing was queued).
    /// </summary>
    public void PostSound(string eventName, CharacterId on, out Simulation.SoundHandle handle, string? switchGroup = null, string? switchValue = null)
    {
        CheckSound(eventName, default);
        handle = Simulation.SoundHandle.None;
        if (PostLoose(eventName, on, default, false, ref handle)) return;

        _world()?.PostSound(eventName, on, out handle, switchGroup, switchValue);
    }

    /// <summary>
    /// Plays a named sound event at a world point, from any thread: <see cref="World.PostSound(string, System.Numerics.Vector3, string?,
    /// string?)"/> on the running world; nothing before the first world or without audio.
    /// </summary>
    public void PostSound(string eventName, System.Numerics.Vector3 at, string? switchGroup = null, string? switchValue = null) =>
        PostSound(eventName, at, out _, switchGroup, switchValue);

    /// <summary>
    /// <see cref="PostSound(string, System.Numerics.Vector3, string?, string?)"/>, giving the <paramref name="handle"/> that stops it.
    /// </summary>
    public void PostSound(string eventName, System.Numerics.Vector3 at, out Simulation.SoundHandle handle, string? switchGroup = null,
        string? switchValue = null)
    {
        CheckSound(eventName, at);
        handle = Simulation.SoundHandle.None;
        if (PostLoose(eventName, CharacterId.None, at, false, ref handle)) return;

        _world()?.PostSound(eventName, at, out handle, switchGroup, switchValue);
    }

    /// <summary>
    /// Plays a named sound event on the interface, from any thread: <see cref="World.PostInterfaceSound(string, string?, string?)"/> on the
    /// running world; nothing before the first world or without audio.
    /// </summary>
    public void PostInterfaceSound(string eventName, string? switchGroup = null, string? switchValue = null) =>
        PostInterfaceSound(eventName, out _, switchGroup, switchValue);

    /// <summary>
    /// <see cref="PostInterfaceSound(string, string?, string?)"/>, giving the <paramref name="handle"/> that stops it.
    /// </summary>
    public void PostInterfaceSound(string eventName, out Simulation.SoundHandle handle, string? switchGroup = null, string? switchValue = null)
    {
        CheckSound(eventName, default);
        handle = Simulation.SoundHandle.None;
        if (PostLoose(eventName, CharacterId.None, default, true, ref handle)) return;

        _world()?.PostInterfaceSound(eventName, out handle, switchGroup, switchValue);
    }

    /// <summary>
    /// Sets this mod's playback modulation for active sounds (docs/modding.md "Audio modulation"): pitch/speed rate, low-pass muffle and volume
    /// gain. Safe to call from any thread; multiple mods compose automatically. Pass <see cref="AudioModulation.Identity"/> or call
    /// <see cref="ClearAudioModulation"/> to remove it.
    /// </summary>
    public void SetAudioModulation(AudioModulation modulation) => _registry.AudioModulations.Set(Id, modulation);

    /// <summary>
    /// Clears this mod's playback audio modulation (<see cref="SetAudioModulation"/>).
    /// </summary>
    public void ClearAudioModulation() => _registry.AudioModulations.Drop(Id);

    /// <summary>
    /// Posts <paramref name="sound"/> as a loose file when it names a <c>.wav</c> (true: handled, whether it was found or not, its handle in
    /// <paramref name="handle"/>); false for a bank event.
    /// </summary>
    bool PostLoose(string sound, CharacterId on, System.Numerics.Vector3 at, bool onInterface, ref Simulation.SoundHandle handle)
    {
        if (!ModSoundPosts.IsLooseName(sound)) return false;

        if (ResolveSound(sound) is { } path)
            _world()?.PostSound(new Simulation.PostedSound(path), on, at, out handle, onInterface);
        return true;
    }

    /// <summary>
    /// Plays <paramref name="sound"/> once at <paramref name="at"/> (docs/modding.md "Sounds"): a bank event's name, or a 16-bit PCM <c>.wav</c>
    /// file under this mod's folder (a relative path), played at <paramref name="volume"/> (0 to 4; a bank event keeps its own level). A point
    /// plays there, a bone or weapon on its character; a building or bolt where it is drawn now, which needs the host's thread. False when nothing
    /// was queued: no such file (logged once), a volume out of range, an anchor not there or one that needs the host's thread off it.
    /// </summary>
    public bool PostSound(string sound, EffectAnchor at, float volume = 1) => PostSound(sound, at, out _, volume);

    /// <summary>
    /// <see cref="PostSound(string, EffectAnchor, float)"/>, giving the <paramref name="handle"/> that stops it
    /// (<see cref="Simulation.SoundHandle.None"/> when nothing was queued, also with no world or no audio, where the answer is still true).
    /// </summary>
    public bool PostSound(string sound, EffectAnchor at, out Simulation.SoundHandle handle, float volume = 1)
    {
        ArgumentException.ThrowIfNullOrEmpty(sound);
        handle = Simulation.SoundHandle.None;
        if (!ModSoundPosts.IsVolume(volume) || ResolveSound(sound) is not { } name) return false;
        if (SoundPlace(at) is not var (on, point)) return false;

        _world()?.PostSound(new Simulation.PostedSound(name) { Volume = volume }, on, point, out handle);
        return true;
    }

    /// <summary>
    /// The character or point a sound on <paramref name="at"/> plays on; null when it is not there (or off the host's thread for a building or
    /// bolt).
    /// </summary>
    (CharacterId On, System.Numerics.Vector3 At)? SoundPlace(in EffectAnchor at)
    {
        switch (at.Kind)
        {
            case EffectAnchorKind.Point or EffectAnchorKind.Tracked:
                return float.IsFinite(at.Offset.X + at.Offset.Y + at.Offset.Z) ? (CharacterId.None, at.Offset) : null;
            case EffectAnchorKind.Bone or EffectAnchorKind.Weapon:
                return at.Character.IsNone ? null : (at.Character, default);
            default:
                if (!_registry.Effects.OnHostThread || _registry.Effects.Locate?.Invoke(at) is not { } place) return null;
                return (CharacterId.None, place);
        }
    }

    /// <summary>
    /// A bank event's name as it is, or a <c>.wav</c> under the mod's folder as its full path; null (logged once) for a file that is not there or
    /// lies outside the folder.
    /// </summary>
    string? ResolveSound(string sound)
    {
        if (!ModSoundPosts.IsLooseName(sound)) return sound;

        string folder = Path.GetFullPath(Folder);
        string full = Path.GetFullPath(Path.Combine(folder, sound));
        bool inside = full.StartsWith(folder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        if (inside && File.Exists(full)) return full;

        lock (_missingSounds)
        {
            if (_missingSounds.Add(sound))
                Console.Error.WriteLine($"mod       {Id}: sound '{sound}' is not a file under the mod's folder; it plays nothing");
        }
        return null;
    }

    /// <summary>
    /// The loose sound files already logged as missing.
    /// </summary>
    readonly HashSet<string> _missingSounds = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Throws, as the world's calls do, for an empty event name or a point that is not finite, also before the first world.
    /// </summary>
    static void CheckSound(string eventName, System.Numerics.Vector3 at)
    {
        ArgumentException.ThrowIfNullOrEmpty(eventName);
        if (!float.IsFinite(at.X + at.Y + at.Z)) throw new ArgumentOutOfRangeException(nameof(at), at, "A sound's point must be finite.");
    }

    /// <summary>
    /// A line in the game's log (log.txt), prefixed with the mod id.
    /// </summary>
    public void Log(string message) => Console.WriteLine($"mod       {Id}: {message}");

    /// <summary>
    /// A line in the game's error output, prefixed with the mod id.
    /// </summary>
    public void LogError(string message) => Console.Error.WriteLine($"mod       {Id}: {message}");

    /// <summary>
    /// A system made for every world (each new game and load builds its systems afresh) and placed at <paramref name="anchor"/> in the tick order. It
    /// follows the threading rules of docs/simulation.md "Threading"; with <see cref="IStateHashed"/> its state goes into the world's state hash,
    /// with <see cref="IModSaveData"/> into saves. <paramref name="name"/> is unique within the mod and keys the system's save data.
    /// </summary>
    public void AddSystem(string name, Func<SystemBuildContext, ITickSystem> factory, SystemAnchor anchor)
    {
        CheckOpen();
        ArgumentNullException.ThrowIfNull(factory);
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("A system needs a name.", nameof(name));
        if (Pending.Systems.Any(s => s.Name == name)) throw new ArgumentException($"The mod already has a system named '{name}'.", nameof(name));
        if (name == ModWorldStateSave.EntryName) throw new ArgumentException($"'{name}' is the game's name in the mod's save data.", nameof(name));
        Pending.Systems.Add(new SystemFactory(Id, name, anchor, factory));
    }

    /// <summary>
    /// A dialogue condition code (<see cref="SimulationExtensions.FirstModCode"/> and up) that FCS data names in a DIALOG_ACTION's <c>condition
    /// name</c>.
    /// </summary>
    public void AddDialogueCondition(int code, DialogueConditionHandler handler)
    {
        CheckOpen();
        ArgumentNullException.ThrowIfNull(handler);
        _registry.CheckFree(ModCodeKind.DialogueCondition, code, Pending, Id);
        Pending.Conditions[code] = handler;
    }

    /// <summary>
    /// A dialogue effect code (<see cref="SimulationExtensions.FirstModCode"/> and up) that FCS data names in a DIALOG_ACTION's <c>action name</c>.
    /// </summary>
    public void AddDialogueEffect(int code, DialogueEffectHandler handler)
    {
        CheckOpen();
        ArgumentNullException.ThrowIfNull(handler);
        _registry.CheckFree(ModCodeKind.DialogueEffect, code, Pending, Id);
        Pending.Effects[code] = handler;
    }

    /// <summary>
    /// Claims a record type number (<see cref="SimulationExtensions.FirstModCode"/> and up, not a vanilla <c>itemType</c>) for the mod's own FCS
    /// records, so two mods never read each other's. The records load and merge like any other; read them with <see cref="Records"/>.
    /// </summary>
    public void AddRecordType(int type, string name)
    {
        CheckOpen();
        CheckNotServerOnly(nameof(AddRecordType));
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("A record type needs a name.", nameof(name));
        if (Enum.IsDefined((Data.Fcs.FcsRecordType)type)) throw new ArgumentException($"Record type {type} is a vanilla type.", nameof(type));
        _registry.CheckFree(ModCodeKind.RecordType, type, Pending, Id);
        Pending.RecordTypes[type] = name;
    }

    /// <summary>
    /// An equipment slot (docs/modding.md "Equipment slots"): the inventory section <see cref="ModSlot.Section"/> takes the ARMOUR
    /// and ITEM records whose FCS <c>slot</c> is <see cref="ModSlot.FcsSlot"/>, and the inventory window shows it at its place.
    /// A section or <c>slot</c> of the game or of another slot refuses it.
    /// </summary>
    public void AddEquipmentSlot(ModSlot slot)
    {
        CheckOpen();
        CheckNotServerOnly(nameof(AddEquipmentSlot));
        ArgumentNullException.ThrowIfNull(slot);
        if (ModSlots.Refusal(slot) is { } refusal) throw new ArgumentException(refusal, nameof(slot));
        if (Pending.Slots.Any(s => s.Section == slot.Section || s.FcsSlot == slot.FcsSlot))
            throw new ArgumentException($"The mod already has a slot with section '{slot.Section}' or FCS slot {slot.FcsSlot}.", nameof(slot));
        Pending.Slots.Add(slot);
    }

    /// <summary>
    /// Replaces the game's interface layout <paramref name="layout"/> (a MyGUI layout file name such as
    /// <c>Kenshi_InventoryCharacterWindow.layout</c>; <c>.layout</c> may be left out) with <paramref name="file"/> (a <c>.layout</c> file,
    /// relative to the mod's folder or a full path) wherever the interface loads it (docs/modding.md "Layout replacements"). The first mod in load
    /// order to replace a layout keeps it; a later one's is left out and logged.
    /// </summary>
    public void AddLayoutReplacement(string layout, string file)
    {
        CheckOpen();
        CheckNotServerOnly(nameof(AddLayoutReplacement));
        ArgumentException.ThrowIfNullOrWhiteSpace(file);
        string name = Game.Ui.ModLayouts.FileName(layout) ?? throw new ArgumentException("A layout is named by its file name.", nameof(layout));
        string path = Path.GetFullPath(Path.IsPathRooted(file) ? file : Path.Combine(Folder, file));
        if (!path.EndsWith(".layout", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            throw new ArgumentException($"A layout replacement is an existing .layout file: {path}", nameof(file));
        if (Pending.Layouts.Any(l => string.Equals(l.Layout, name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException($"The mod already replaces {name}.", nameof(layout));

        Pending.Layouts.Add((name, path));
    }

    /// <summary>
    /// A rule asked whether a wearer may wear an item (docs/modding.md "Wear rules"): <paramref name="rule"/> gets the item's record id, the
    /// wearer's RACE id and whether it is an animal, after the item's own race lists pass, and false refuses the item everywhere a race limit
    /// applies. It may run on any thread, so it must be quick, read no world state and answer the same for the same arguments. A throw counts as
    /// yes and is logged once.
    /// </summary>
    public void AddWearRule(Data.Gameplay.WearRule rule)
    {
        CheckOpen();
        CheckNotServerOnly(nameof(AddWearRule));
        ArgumentNullException.ThrowIfNull(rule);
        Pending.WearRules.Add(rule);
    }

    /// <summary>
    /// A check asked whether a wearer may wear an item (docs/modding.md "Wear rules"): <paramref name="check"/> gets a
    /// <see cref="Data.Gameplay.WearAsk"/> (the item, the wearer's race, character, faction and whether it is the player's, and the section) and
    /// answers allow, refuse or no opinion. A refusal from any rule wins; an allow lets the item on past its race lists and the race's closed
    /// hat, shirt and boots sections. It may run on any thread, so it must be quick, read no world state and answer the same for the same ask.
    /// A throw counts as no opinion and is logged once.
    /// </summary>
    public void AddWearRule(Data.Gameplay.WearCheck check)
    {
        CheckOpen();
        CheckNotServerOnly(nameof(AddWearRule));
        ArgumentNullException.ThrowIfNull(check);
        Pending.WearChecks.Add(check);
    }

    /// <summary>
    /// Rows in the character editor (docs/modding.md "Character editor rows"): <paramref name="source"/> is asked, on the interface's thread, for the
    /// rows of each character the editor shows (its race, sex, look and whether it is a new game's creation) and answers sliders, lists and colours
    /// for any tab, shown after the game's own. Their values are kept on the look record under this mod's id, so the editor's CONFIRM, the save and
    /// EXPORT carry them; read them with <see cref="Data.Characters.ModLooks"/>. Return none for a character the mod has nothing for.
    /// </summary>
    public void AddEditorRows(Data.Characters.LookRowSource source)
    {
        CheckOpen();
        CheckNotServerOnly(nameof(AddEditorRows));
        ArgumentNullException.ThrowIfNull(source);
        Pending.LookRows.Add(source);
    }

    /// <summary>
    /// This mod's values for a look (docs/modding.md "Character editor rows"): <paramref name="roll"/> writes them on every generated character's
    /// look, after the game's own rolls, and on the editor's RANDOMISE (<see cref="Data.Characters.LookRollContext.Tab"/>, the tab rolled, null for
    /// RANDOMISE ALL), with a random sequence of its own. It may run on any thread, so it must be quick, read no world state and write the same
    /// values for the same arguments. A throw keeps what it wrote and is logged once.
    /// </summary>
    public void AddLookRoll(Data.Characters.LookRoll roll)
    {
        CheckOpen();
        CheckNotServerOnly(nameof(AddLookRoll));
        ArgumentNullException.ThrowIfNull(roll);
        Pending.LookRolls.Add(roll);
    }

    /// <summary>
    /// Additions to how people are drawn (docs/modding.md "Look extras"): <paramref name="source"/> is asked each time a person's look is built
    /// (its look record, race, sex and head) and answers pose weights set over the look's own and colour tints on disks of the skin, or null. It may
    /// run on any thread, so it must be quick, read no world state and answer the same for the same arguments. A throw, or a tint that is not
    /// valid, adds nothing to that look and is logged once.
    /// </summary>
    public void AddLookExtras(Data.Characters.LookExtrasSource source)
    {
        CheckOpen();
        CheckNotServerOnly(nameof(AddLookExtras));
        ArgumentNullException.ThrowIfNull(source);
        Pending.LookExtras.Add(source);
    }

    /// <summary>
    /// A bar on the medical panel after Hunger (docs/modding.md "Medical meters") labelled <paramref name="label"/>: the mod's systems set each
    /// character's reading in the tick with <see cref="Simulation.Bodies.ModMeter.Set"/>, and the panel shows it for the selected or inspected
    /// character. A label another meter has, or a fifth meter of all mods together, refuses it.
    /// </summary>
    public Simulation.Bodies.ModMeter AddMedicalMeter(string label)
    {
        CheckOpen();
        CheckNotServerOnly(nameof(AddMedicalMeter));
        ArgumentNullException.ThrowIfNull(label);
        if (Simulation.Bodies.ModMeters.Refusal(label, Pending.Meters.Select(m => m.Label)) is { } refusal)
            throw new ArgumentException(refusal, nameof(label));

        var meter = new Simulation.Bodies.ModMeter(label);
        Pending.Meters.Add(meter);
        return meter;
    }

    /// <summary>
    /// A layer of look bulges for this mod (docs/modding.md "Look bulges"): its systems set each character's list on it with
    /// <see cref="Simulation.ModLookBulges.Set"/>, and the drawn look combines every mod's layer in load order. A mod may add several.
    /// </summary>
    public Simulation.ModLookBulges AddLookBulges()
    {
        CheckOpen();
        CheckNotServerOnly(nameof(AddLookBulges));
        var layer = new Simulation.ModLookBulges(Id);
        Pending.LookBulges.Add(layer);
        return layer;
    }

    /// <summary>
    /// A layer of hidden body regions for this mod (docs/modding.md "Hidden body regions"): its systems hide regions of each character with
    /// <see cref="Simulation.ModBodyHide.Set"/>, drawn from the next frame without rebuilding the look, together with every other mod's layer. A
    /// mod may add several.
    /// </summary>
    public Simulation.ModBodyHide AddBodyHide()
    {
        CheckOpen();
        CheckNotServerOnly(nameof(AddBodyHide));
        var layer = new Simulation.ModBodyHide(Id);
        Pending.BodyHides.Add(layer);
        return layer;
    }

    /// <summary>
    /// A skill (docs/modding.md "Skills") listed at the foot of its <see cref="Simulation.Bodies.ModSkill.Column"/> on the stats window (under its
    /// <see cref="Simulation.Bodies.ModSkill.Group"/>'s heading when it names one), with its own description pane; the mod's systems read, set and
    /// train each character's level through it, and saves keep the levels. An id another skill has refuses it; a column of more lines than it
    /// shows scrolls.
    /// </summary>
    public Simulation.Bodies.ModSkill AddSkill(Simulation.Bodies.ModSkill skill)
    {
        CheckOpen();
        CheckNotServerOnly(nameof(AddSkill));
        ArgumentNullException.ThrowIfNull(skill);
        if (Simulation.Bodies.ModSkills.Refusal(skill, Pending.Skills) is { } refusal) throw new ArgumentException(refusal, nameof(skill));

        Pending.Skills.Add(skill);
        return skill;
    }

    /// <summary>
    /// A named, timed status effect (docs/modding.md "Status effects"): the mod's systems put it on and take it off characters with
    /// <see cref="Simulation.Bodies.StatusEffect.Apply"/> and <see cref="Simulation.Bodies.StatusEffect.Remove"/>; the game shows it on the HUD's
    /// State line, adds its stat amounts and terms while it lasts, ends it when its time runs out and saves it with the character. Its stat amounts
    /// and terms are copied here. An id another effect has refuses it.
    /// </summary>
    public Simulation.Bodies.StatusEffect AddStatusEffect(Simulation.Bodies.StatusEffect effect)
    {
        CheckOpen();
        CheckNotServerOnly(nameof(AddStatusEffect));
        ArgumentNullException.ThrowIfNull(effect);
        // The stat amounts and terms are copied now: a later change of the mod's lists, even inside Initialize, does nothing.
        Simulation.Bodies.StatusEffectModifier[]? modifiers = effect.Modifiers is null ? null : [.. effect.Modifiers];
        Simulation.Bodies.StatusEffectTerm[]? terms = effect.Terms is null ? null : [.. effect.Terms];
        var asked = effect with { Modifiers = modifiers!, Terms = terms! };
        if (Simulation.Bodies.StatusEffects.Refusal(asked, Pending.StatusEffects.Select(p => p.Effect)) is { } refusal)
            throw new ArgumentException(refusal, nameof(effect));

        Pending.StatusEffects.Add((effect, modifiers!, terms!));
        return effect;
    }

    /// <summary>
    /// A combat move for a character the game plays nothing for (docs/modding.md "Combat moves"): <paramref name="source"/> answers a
    /// <see cref="CombatMove"/> (technique and progress) or null; the first mod's answer wins. It runs in the animation's parallel step for every
    /// stepping character, and what it answers is part of the hashed world (the move's layers and root motion), so it must be cheap,
    /// deterministic, thread-safe and read-only. A fault (a throw, no technique, a progress that is not finite) drops the source from the next tick.
    /// </summary>
    public void AddCombatMove(CombatMoveSource source)
    {
        CheckOpen();
        CheckNotServerOnly(nameof(AddCombatMove));
        ArgumentNullException.ThrowIfNull(source);
        Pending.CombatMoves.Add(source);
    }

    /// <summary>
    /// A right click on an item of <paramref name="record"/> (an item record's string id) in a player character's own inventory window, with no
    /// other character's window open (docs/modding.md "Item use"): <paramref name="handler"/> runs in a serial step of the tick and may change the
    /// world. It returns true when it used the click (removing a used-up item itself), false to let the click equip or move the item as usual.
    /// Several mods may handle one record, asked in load order until one uses the click; one mod registers a record once. A throw is logged and
    /// leaves the item where it is.
    /// </summary>
    public void AddItemUse(string record, ItemUseHandler handler)
    {
        CheckOpen();
        ArgumentNullException.ThrowIfNull(handler);
        if (string.IsNullOrWhiteSpace(record)) throw new ArgumentException("An item use needs a record id.", nameof(record));
        ModRegistry.CheckItemUseFree(record, Pending, Id);
        Pending.ItemUses[record] = handler;
    }

    /// <summary>
    /// Keeps items of <paramref name="record"/> (an item record's string id) out of every bag, container and building storage but
    /// <paramref name="holders"/> (their record ids; none: a character's own grid only) (docs/modding.md "Where an item may be kept"): a
    /// character's own grid and worn slots and the ground still take it, and any holder another mod names for it takes it too. Every path in
    /// follows it: a drag, a right click, a give, a pick-up, a loot, a buy, a hauler's or stasher's choice. Items already in another holder stay
    /// until taken out. Claimed once <see cref="IMod.Initialize"/> returns, as the other registrations: a mod that throws claims nothing.
    /// </summary>
    public void KeepItemIn(string record, params IReadOnlyList<string> holders)
    {
        CheckOpen();
        ArgumentNullException.ThrowIfNull(holders);
        if (string.IsNullOrWhiteSpace(record)) throw new ArgumentException("Keeping an item needs its record id.", nameof(record));
        if (holders.Any(string.IsNullOrWhiteSpace)) throw new ArgumentException("A holder needs a record id.", nameof(holders));
        Pending.Keeping.Add((record, [.. holders]));
    }

    /// <summary>
    /// A job type of the mod's own (docs/modding.md "Mod jobs"): a task type number (<see cref="SimulationExtensions.FirstModCode"/> and up, so
    /// never a game task), which the mod puts in characters' job lists and runs itself. The jobs panel names it <paramref name="name"/>; a save keeps
    /// it in its place in the list under Meitou keys (the original's list never holds it), and a load puts it back while the type is registered.
    /// One mod per number, whether claimed as a job or a goal type (a mod may claim one number as both).
    /// </summary>
    public void AddJobType(Data.Gameplay.Ai.TaskType type, string name) => AddJobType(type, name, null);

    /// <summary>
    /// A job type of the mod's own (docs/modding.md "Mod jobs") with an optional host-thread <paramref name="label"/> callback (called while a tick
    /// may be in flight) for the part of the jobs panel row after <paramref name="name"/> (<c>"{name}: {label}"</c>), translated through the mod's
    /// catalogues and kept on one line. A null or blank return falls through to the engine's target lookup (building, rock, machine, dummy or
    /// character) and then plain <paramref name="name"/>; a callback that throws is logged once and disabled for the session.
    /// </summary>
    public void AddJobType(Data.Gameplay.Ai.TaskType type, string name, Func<Simulation.Production.PermaJob, string?>? label)
    {
        CheckOpen();
        CheckNotServerOnly(nameof(AddJobType));
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("A job type needs a name.", nameof(name));

        _registry.CheckJobTypeFree(type, Pending, Id);
        Pending.JobTypes[type] = name;
        Pending.JobTypeTexts[type] = Texts;
        if (label is not null) Pending.JobTypeLabels[type] = label;
    }

    /// <summary>
    /// An offer of one of the mod's job types on the player's buildings (docs/modding.md "Mod jobs"): the right-click menu of a finished building
    /// of the player's faction whose record the offer names shows its caption to a selection holding a character it is for, and choosing it gives
    /// each such character the job on that building, in the place of the one of that type it held. After the type's
    /// <see cref="AddJobType(Data.Gameplay.Ai.TaskType, string)"/>; one offer per type. Refused: what
    /// <see cref="Simulation.Production.ModJobOffer.Refusal"/> names, a caption that is the label of one of the
    /// game's own verbs, and a building that is no BUILDING of the loaded data.
    /// </summary>
    public void AddJobOffer(Simulation.Production.ModJobOffer offer)
    {
        CheckOpen();
        CheckNotServerOnly(nameof(AddJobOffer));
        ArgumentNullException.ThrowIfNull(offer);
        if (!Pending.JobTypes.ContainsKey(offer.Type))
            throw new InvalidOperationException($"Job type {offer.Type} is not one mod '{Id}' has claimed (AddJobType comes first).");
        if (Pending.JobOffers.Any(o => o.Type == offer.Type))
            throw new InvalidOperationException($"Job type {offer.Type} is offered twice by mod '{Id}'.");
        ThrowIfRefused(offer);

        Pending.JobOffers.Add(offer with { Buildings = [.. offer.Buildings.Distinct(StringComparer.Ordinal)] });
    }

    /// <summary>
    /// Throws when the mod's job offer cannot be registered: its own refusal, a caption the game's verbs have, or a building the data lacks.
    /// </summary>
    void ThrowIfRefused(Simulation.Production.ModJobOffer offer)
    {
        if (offer.Refusal() is { } refusal) throw new ArgumentException(refusal, nameof(offer));
        if (ContextMenuWindow.IsGameVerb(offer.Caption))
            throw new ArgumentException($"'{offer.Caption}' is the label of one of the game's own verbs.", nameof(offer));

        string? missing = offer.Buildings.FirstOrDefault(b => Data.Find(b) is not { Type: global::Meitou.Data.Fcs.FcsRecordType.Building });
        if (missing is not null) throw new ArgumentException($"'{missing}' is not a BUILDING of the loaded data.", nameof(offer));
    }

    /// <summary>
    /// Configures how several characters share a BUILDING record's furniture at once (docs/modding.md "Furniture use"): machines, training dummies,
    /// seats, and beds of that record put each user at a use node of its own (by priority then distance), play each node's clip in step, and enforce
    /// private nodes and composable <see cref="Simulation.Production.IFurniturePolicy"/> rules; machines and training dummies work only once
    /// <see cref="Simulation.Production.FurnitureUse.MinUsers"/> stand at their nodes. Nodes may be listed positionally or matched by FCS
    /// <see cref="Simulation.Production.FurnitureNode.InstanceId"/>. One static registration per building record (a later call or later mod replaces
    /// the static entry; register an <see cref="Simulation.Production.IFurniturePolicy"/> system to compose rules across mods).
    /// </summary>
    public void SetFurnitureUse(Simulation.Production.FurnitureUse use)
    {
        CheckOpen();
        CheckNotServerOnly(nameof(SetFurnitureUse));
        ArgumentNullException.ThrowIfNull(use);
        if (use.Refusal() is { } refusal) throw new ArgumentException(refusal, nameof(use));
        if (Data.Find(use.Building) is not { Type: global::Meitou.Data.Fcs.FcsRecordType.Building } building)
            throw new ArgumentException($"'{use.Building}' is not a BUILDING of the loaded data.", nameof(use));

        var nodeIds = Simulation.Locks.FixtureRegistry.UseNodeIds(Data, building) ?? [];
        CheckCrew(use, building, nodeIds.Length);
        var resolvedNodes = ResolveFurnitureNodes(use, nodeIds);

        Pending.Furniture[use.Building] = use with { Nodes = resolvedNodes };
    }

    /// <summary>
    /// Validates <see cref="Simulation.Production.FurnitureUse.MinUsers"/> when above 1: only operable machines and training dummies wait for a crew
    /// (not seats, beds, turrets, or automatic machines), and the minimum must not exceed <c>max operators</c> or the building's use-node count.
    /// </summary>
    void CheckCrew(Simulation.Production.FurnitureUse use, GameRecord building, int nodeCount)
    {
        if (use.MinUsers <= 1) return;

        var machine = global::Meitou.Data.Gameplay.Construction.MachineData.From(Data, building);
        if (machine is null || machine.IsSeat || machine.IsAutomatic
            || machine.Function == global::Meitou.Data.World.ObjectRanges.TurretFunction
            || !(machine.Operable || machine.IsTraining))
        {
            throw new ArgumentException($"MinUsers {use.MinUsers} on '{use.Building}' is only supported on operable machines and training dummies (not seats, beds, turrets, or automatic machines).",
                nameof(use));
        }

        if (use.MinUsers > machine.MaxOperators)
            throw new ArgumentException($"MinUsers {use.MinUsers} is above the max operators {machine.MaxOperators} of '{use.Building}', so nobody would work it.",
                nameof(use));

        if (use.MinUsers > nodeCount)
            throw new ArgumentException($"MinUsers {use.MinUsers} is above the {nodeCount} use nodes of '{use.Building}', so nobody would work it.",
                nameof(use));
    }

    /// <summary>
    /// Maps any <see cref="Simulation.Production.FurnitureNode.InstanceId"/> entries onto their canonical use-node index in instance-id order,
    /// preserving positional entries for nodes without an <c>InstanceId</c>.
    /// </summary>
    static Simulation.Production.FurnitureNode[] ResolveFurnitureNodes(Simulation.Production.FurnitureUse use, string[] nodeIds)
    {
        bool anyNamed = false;
        for (int i = 0; i < use.Nodes.Count; i++)
        {
            if (use.Nodes[i].InstanceId is not null) { anyNamed = true; break; }
        }

        if (!anyNamed) return [.. use.Nodes];

        int count = Math.Max(nodeIds.Length, use.Nodes.Count);
        var resolved = new Simulation.Production.FurnitureNode[count];
        for (int i = 0; i < resolved.Length; i++) resolved[i] = Simulation.Production.FurnitureUse.Default;
        var assigned = new bool[count];

        for (int i = 0; i < use.Nodes.Count; i++)
        {
            var entry = use.Nodes[i];
            if (entry.InstanceId is null)
            {
                if (assigned[i])
                    throw new ArgumentException($"Use node index {i} on BUILDING '{use.Building}' was specified more than once.", nameof(use));
                assigned[i] = true;
                resolved[i] = entry;
                continue;
            }

            int target = Array.IndexOf(nodeIds, entry.InstanceId);
            if (target < 0)
                throw new ArgumentException($"Use node instance id '{entry.InstanceId}' was not found on BUILDING '{use.Building}'.", nameof(use));
            if (assigned[target])
                throw new ArgumentException($"Use node instance id '{entry.InstanceId}' on BUILDING '{use.Building}' was specified more than once.", nameof(use));

            assigned[target] = true;
            resolved[target] = entry with { InstanceId = null };
        }

        return resolved;
    }

    /// <summary>
    /// A goal type of the mod's own (docs/modding.md "Chooser goals and jobs"): a task type number (<see cref="SimulationExtensions.FirstModCode"/>
    /// and up, so never a game task) that AI_TASK records of a data mod name in AI packages and goal lists; characters whose lists hold it weigh it in
    /// the AI's chooser by the desire of the goal one of the mod's systems registers (<see cref="Meitou.Simulation.Ai.IChooserOwner"/>), and the
    /// mod acts it out. Log lines and notices name it <paramref name="name"/>. One mod per number, whether claimed as a goal or a job type (a mod may
    /// claim one number as both); without the mod the goal stays inert.
    /// </summary>
    public void AddGoalType(Data.Gameplay.Ai.TaskType type, string name)
    {
        CheckOpen();
        CheckNotServerOnly(nameof(AddGoalType));
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("A goal type needs a name.", nameof(name));

        _registry.CheckGoalTypeFree(type, Pending, Id);
        Pending.GoalTypes[type] = name;
    }

    /// <summary>
    /// The merged records of a type, in string id order.
    /// </summary>
    public IEnumerable<GameRecord> Records(int type) =>
        Data.Records.Values.Where(r => (int)r.Type == type).OrderBy(r => r.StringId, StringComparer.Ordinal);

    /// <summary>
    /// Interface contributions (styles, controls, actions, slot contributions; docs/modding.md "Registration surface"), registered when the interface
    /// is made.
    /// </summary>
    public void AddUi(IUiExtension extension)
    {
        CheckOpen();
        CheckNotServerOnly(nameof(AddUi));
        ArgumentNullException.ThrowIfNull(extension);
        Pending.Ui.Add(extension);
        Pending.UiFolders[extension] = Folder;
        Pending.UiTexts[extension] = Texts;
    }

    /// <summary>
    /// Registers a display-side contributor called when the character stats panel builds its controls (docs/modding.md "Stats panel content"), in
    /// mod load order, with the shown character's id and the panel's <see cref="UiControl"/> list: the MyGUI stats screen of the Faithful
    /// interface; the Meitou HUD's stats window does not call it. Zero simulation or <c>World.StateHash</c> impact; a throw disables the
    /// contributor and logs once.
    /// </summary>
    public void AddStatsContent(Action<CharacterId, List<UiControl>> contributor)
    {
        CheckOpen();
        CheckNotServerOnly(nameof(AddStatsContent));
        ArgumentNullException.ThrowIfNull(contributor);
        Pending.StatsContent.Add(contributor);
    }

    /// <summary>
    /// The resolved combat hits for display (docs/modding.md "Hit feed"): once a frame on the host's thread, the hits of the ticks since the last
    /// frame, oldest first; not called for a frame without any. A tick may be in flight, so <paramref name="view"/> must not touch the world, and the
    /// list is reused: copy what you keep. A throw is logged and the feed gets no more hits.
    /// </summary>
    public void AddCombatHitFeed(Action<IReadOnlyList<Simulation.Combat.CombatHit>> view)
    {
        CheckOpen();
        CheckNotServerOnly(nameof(AddCombatHitFeed));
        ArgumentNullException.ThrowIfNull(view);
        Pending.HitFeeds.Add(new ModHitFeed(Id, view));
    }

    /// <summary>
    /// The game's screens for this mod (docs/modding.md "Interface actions"): open the character editor, the overview or the build window, see
    /// what shows, read and choose the build window's buildings. Host thread only.
    /// </summary>
    public ModInterface Interface
    {
        get
        {
            CheckNotServerOnly(nameof(Interface));
            return field ??= new ModInterface(_registry.Interface, Id);
        }
    }

    /// <summary>
    /// First-class MyGUI-free Meitou UI API for registering native HUD docks, inspector drawers/sections, utility pills, command extensions,
    /// portrait overlays, standalone floating Meitou panels, and UI themes.
    /// </summary>
    public MeitouUiApi MeitouUi
    {
        get
        {
            CheckNotServerOnly(nameof(MeitouUi));
            return field ??= CreateMeitouUiApi();
        }
    }

    /// <summary>
    /// Creates the mod's <see cref="MeitouUiApi"/> and binds its pending list into <see cref="Pending"/>.
    /// </summary>
    MeitouUiApi CreateMeitouUiApi()
    {
        var api = new MeitouUiApi(Id, Folder, _registry.Interface);
        Pending.MeitouUi.Add(host =>
        {
            foreach (var apply in api.Pending) apply(host);
        });
        return api;
    }

    /// <summary>
    /// Tells <paramref name="written"/> the full path of each save folder the game finishes writing (docs/modding.md "Persistence"), on the host's
    /// thread once the files are on disk, so a mod writes a file of its own beside the save. A tick may be in flight: it must not touch the world.
    /// A throw is logged and the listener is not called again.
    /// </summary>
    public void AddSaveWritten(Action<string> written)
    {
        CheckOpen();
        ArgumentNullException.ThrowIfNull(written);
        Pending.SavesWritten.Add(new ModSaveWritten(Id, written));
    }

    /// <summary>
    /// Calls <paramref name="frame"/> once a frame on the host's thread, after the frame's snapshot and before the frame is drawn (docs/modding.md
    /// "Frame"), with what the host shows: the snapshot, selection, pointer, modifiers, speed, screen, camera, projection, open screens and
    /// bindings, and the notice line. A tick may be in flight: it must not touch the world (queue commands with <see cref="Enqueue"/>), must be
    /// cheap, and must not keep the frame. A throw is logged and the callback is not called again.
    /// </summary>
    public void AddFrame(Action<ModFrame> frame)
    {
        CheckOpen();
        CheckNotServerOnly(nameof(AddFrame));
        ArgumentNullException.ThrowIfNull(frame);
        Pending.Frames.Add(new ModFrameView(Id, frame));
    }

    /// <summary>
    /// Registers a display-side character pose modifier (docs/modding.md "Pose modifiers"): called during character reposing in ascending
    /// <see cref="IPoseModifier.Priority"/> order, with zero simulation or <c>World.StateHash</c> impact. <see cref="IPoseModifier.NeedsRepose"/>
    /// runs on the host thread; <see cref="IPoseModifier.ResolveBonePose"/> and <see cref="IPoseModifier.ModifyPalette"/> may run on worker threads
    /// in parallel across characters and must be thread-safe. A throw disables the modifier and logs once.
    /// </summary>
    public void AddPoseModifier(IPoseModifier modifier)
    {
        CheckOpen();
        CheckNotServerOnly(nameof(AddPoseModifier));
        ArgumentNullException.ThrowIfNull(modifier);
        Pending.PoseModifiers.Add(modifier);
    }

    /// <summary>
    /// Registers a shot sound filter (docs/modding.md "Shot sounds"): asked on the host thread whenever a crossbow, a turret or a mod's bolt with
    /// one of the game's turret sounds is heard firing, with the shot and the answer of the mods before it (<see cref="ShotSoundChoice.Keep"/>
    /// for the first), and giving its own: keep the game's sound, silence it, or play a bank event or a <c>.wav</c> under this mod's folder
    /// instead. Every mod's filter has its say in load order; return the answer handed in to leave a shot as the mods before chose. Zero
    /// simulation or <c>World.StateHash</c> impact; a throw, or a sound that cannot play, turns the filter off and logs once.
    /// <paramref name="sounds"/> names the <c>.wav</c> files it may play (relative paths under this mod's folder), read at load so no shot reads
    /// a file; one not named is read the first time it plays.
    /// </summary>
    public void AddShotSound(Func<ShotSound, ShotSoundChoice, ShotSoundChoice> choose, params string[] sounds)
    {
        CheckOpen();
        CheckNotServerOnly(nameof(AddShotSound));
        ArgumentNullException.ThrowIfNull(choose);
        ArgumentNullException.ThrowIfNull(sounds);

        var preload = new List<string>();
        foreach (string sound in sounds)
        {
            if (!string.IsNullOrEmpty(sound) && ModSoundPosts.IsLooseName(sound) && ResolveSound(sound) is { } path) preload.Add(path);
        }

        Pending.ShotSounds.Add(new ModShotSoundFilter(choose, ResolveSound, preload));
    }

    /// <summary>
    /// Registers a display-side camera modifier (docs/modding.md "Camera modifiers"): called once per frame on the host thread in ascending
    /// <see cref="ICameraModifier.Priority"/> order, with scoped <see cref="CameraModifierContext.FieldOfViewOverride"/>, depth-of-field,
    /// <c>CinematicView</c>, and Photo Mode lifecycle notifications. Zero simulation or <c>World.StateHash</c> impact; a throw disables the
    /// modifier and logs once.
    /// </summary>
    public void AddCameraModifier(ICameraModifier modifier)
    {
        CheckOpen();
        CheckNotServerOnly(nameof(AddCameraModifier));
        ArgumentNullException.ThrowIfNull(modifier);
        Pending.CameraModifiers.Add(modifier);
    }

    /// <summary>
    /// Registers a read-only JSON telemetry provider for dedicated-server status / web dashboard feeds (strictly read-only; never mutates simulation).
    /// </summary>
    public void AddTelemetryProvider(string key, Func<object?> snapshot)
    {
        CheckOpen();
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(snapshot);

        string clean = key.Trim();
        if (clean.Length > ModTelemetryRegistry.MaxKeyLength)
            throw new ArgumentException($"Telemetry key exceeds {ModTelemetryRegistry.MaxKeyLength} characters.", nameof(key));

        Pending.TelemetryProviders.Add((clean, snapshot));
    }

    /// <summary>
    /// The mod's hook in the game's lighting shaders (docs/modding.md "Lighting hooks"): its switch and the parameters its GLSL reads, set while
    /// the game runs. Null when the manifest declares no <c>lighting</c>, or the game left the hook out (its file is missing or does not pass
    /// the checks: the log says why).
    /// </summary>
    public LightingHook? Lighting
    {
        get
        {
            CheckNotServerOnly(nameof(Lighting));
            return field ??= Game.Rendering.Sky.LightingHooks.Of(Id) is { } hook ? new LightingHook(hook) : null;
        }
    }

    /// <summary>
    /// The mod's hook in the characters' colour program (docs/modding.md "Character surface hooks"): which parts its <c>hookSurface</c> runs on,
    /// and which of them are overlays. Null when the manifest declares no <c>characterSurface</c>, or the game left the hook out (its file is
    /// missing or does not pass the checks: the log says why).
    /// </summary>
    public CharacterSurface? CharacterSurface
    {
        get
        {
            CheckNotServerOnly(nameof(CharacterSurface));
            return field ??= Game.Rendering.Characters.CharacterSurfaceHooks.Of(Id) is { } hook ? new CharacterSurface(hook) : null;
        }
    }

    /// <summary>
    /// The picture's look settings as this mod sees and overrides them (docs/modding.md "Graphics overrides"): the player's values, and values
    /// of the mod's own laid over them while it holds them, never saved.
    /// </summary>
    public ModGraphics Graphics
    {
        get
        {
            CheckNotServerOnly(nameof(Graphics));
            return field ??= new ModGraphics(_registry.Graphics, Id);
        }
    }

    /// <summary>
    /// Adds a full-screen pass to the frame's post chain (docs/modding.md "Post passes"): <paramref name="pass"/>'s fragment shader reads the
    /// picture so far at its <see cref="PostPass.Stage"/> and writes the picture the next pass gets. The game compiles it when it first runs and
    /// makes its targets; the mod turns it on and off with <see cref="PostPass.Enabled"/> and sets its uniforms in
    /// <see cref="PostPass.Prepare"/>. Returns <paramref name="pass"/>. At most <see cref="PostPass.MaxPerMod"/> a mod, each registered once.
    /// </summary>
    public PostPass AddPostPass(PostPass pass)
    {
        CheckOpen();
        CheckNotServerOnly(nameof(AddPostPass));
        ArgumentNullException.ThrowIfNull(pass);
        if (pass.Owner.Length > 0) throw new InvalidOperationException($"{Id}: post pass '{pass.Name}' is registered already.");
        if (Pending.PostPasses.Count >= PostPass.MaxPerMod)
            throw new InvalidOperationException($"{Id}: a mod registers at most {PostPass.MaxPerMod} post passes.");

        pass.Owner = Id;
        Pending.PostPasses.Add(pass);
        return pass;
    }

    /// <summary>
    /// Stamps a display-only terrain decal (scorch mark, blood stain, impact mark) at <paramref name="position"/> (docs/modding.md "Terrain
    /// decals"), <paramref name="size"/> world units across (<see cref="ModDecals.MinSize"/> to <see cref="ModDecals.MaxSize"/>), fading over
    /// <paramref name="lifeSeconds"/> of game time (<see cref="ModDecals.MinLifeSeconds"/> to <see cref="ModDecals.MaxLifeSeconds"/>).
    /// <paramref name="abgrColour"/> is packed ABGR (alpha in the top byte, red in the bottom). Capped at <see cref="ModDecals.MaxPerFrame"/> per
    /// frame; zero simulation or <c>World.StateHash</c> impact. Returns false if a value is not finite or out of range, or the frame cap is reached.
    /// </summary>
    public bool AddTerrainDecal(Data.World.TerrainDecalType type, System.Numerics.Vector3 position, System.Numerics.Vector2 direction, float size,
        uint abgrColour, float lifeSeconds = 99f) =>
        _registry.Decals.Add(type, position, direction, size, abgrColour, lifeSeconds);

    /// <summary>
    /// Queues a display-only tracer streak from <paramref name="tail"/> to <paramref name="head"/> for this frame (docs/modding.md "Tracers"; drawn
    /// at full resolution by <see cref="Game.Rendering.Particles.ParticleRenderer"/>). Capped at <see cref="ModTracers.MaxPerFrame"/> per frame;
    /// zero simulation or <c>World.StateHash</c> impact. Returns false if parameters are invalid or the frame cap is reached.
    /// </summary>
    public bool AddTracer(System.Numerics.Vector3 head, System.Numerics.Vector3 tail, float width, System.Numerics.Vector4 colour) =>
        _registry.Tracers.Add(head, tail, width, colour);

    /// <summary>
    /// Plays a display-only effect on <paramref name="anchor"/> (docs/modding.md "Visual effects"): a world point, a character's bone or held
    /// weapon, or a building, the system's origin at the anchor, its axes turned to the anchor's frame and its emitters scaled by its stretch,
    /// following it while it emits; while the anchor cannot be located (not drawn, weapon sheathed, building gone) it pauses, until its lifetime
    /// ends. <paramref name="effect"/> is an EFFECT record's string id or a particle system name, <paramref name="seconds"/> how long it emits (0
    /// to <see cref="ModEffects.MaxSeconds"/>), <paramref name="tint"/> the particles' colour (rgb, 1 the full channel, up to
    /// <see cref="ModEffects.MaxTint"/>; null: their texture's). Each call plays a new one (<see cref="KeepEffect"/> renews one). On the host's
    /// thread, from a host-side callback such as a combat hit feed, never a tick system; started at the next frame. False when rejected (logged
    /// once per mod and problem).
    /// </summary>
    public bool PlayEffect(string effect, EffectAnchor anchor, float seconds = 1, System.Numerics.Vector3? tint = null) =>
        _registry.Effects.Play(Id, effect, anchor, tint, seconds);

    /// <summary>
    /// Plays a display-only effect at a world point: <see cref="PlayEffect(string, EffectAnchor, float, System.Numerics.Vector3?)"/> on
    /// <see cref="EffectAnchor.At"/>.
    /// </summary>
    public bool PlayEffect(string effect, System.Numerics.Vector3 at, float seconds = 1, System.Numerics.Vector3? tint = null) =>
        PlayEffect(effect, EffectAnchor.At(at), seconds, tint);

    /// <summary>
    /// Plays a display-only effect on a character's <paramref name="bone"/> (null: the chest, <c>Bip01 Spine2</c>):
    /// <see cref="PlayEffect(string, EffectAnchor, float, System.Numerics.Vector3?)"/> on <see cref="EffectAnchor.Bone"/>.
    /// </summary>
    public bool PlayEffect(string effect, CharacterId on, string? bone = null, float seconds = 1, System.Numerics.Vector3? tint = null) =>
        PlayEffect(effect, EffectAnchor.Bone(on, bone ?? EffectAnchor.ChestBone), seconds, tint);

    /// <summary>
    /// Plays <paramref name="effect"/> on <paramref name="anchor"/> as <see cref="PlayEffect(string, EffectAnchor, float,
    /// System.Numerics.Vector3?)"/>, but as this mod's one for that effect and anchor: called again before it ends it is renewed to
    /// <paramref name="seconds"/> from then rather than restarted (another tint restarts it), so a mod keeps an aura up by calling it within
    /// <see cref="ModEffects.MaxSeconds"/>.
    /// </summary>
    public bool KeepEffect(string effect, EffectAnchor anchor, float seconds, System.Numerics.Vector3? tint = null) =>
        _registry.Effects.Keep(Id, effect, anchor, tint, seconds);

    /// <summary>
    /// Ends this mod's kept <paramref name="effect"/> on <paramref name="anchor"/> (<see cref="KeepEffect"/>); its particles live out. False when
    /// it keeps none there.
    /// </summary>
    public bool StopEffect(string effect, EffectAnchor anchor) => _registry.Effects.Stop(Id, effect, anchor);

    /// <summary>
    /// Makes <paramref name="target"/> give off light of its own (docs/modding.md "Glow"), display only: a whole character, the blade it holds
    /// drawn, or its parts in one slot. <paramref name="colour"/> is rgb (1 the full channel, up to <see cref="ModGlows.MaxColour"/>),
    /// <paramref name="seconds"/> its lifetime (0 to <see cref="ModGlows.MaxSeconds"/>, on the game clock), <paramref name="strength"/> 0 to
    /// <see cref="ModGlows.MaxStrength"/>. One glow a target: it replaces the one before, fading from where that stood, so calling it again
    /// before it ends keeps it up with no restart. Particles are separate (<see cref="KeepEffect"/>). On the host's thread, as
    /// <see cref="PlayEffect(string, EffectAnchor, float, System.Numerics.Vector3?)"/>. False when rejected (logged once per mod and problem).
    /// </summary>
    public bool Glow(GlowTarget target, System.Numerics.Vector3 colour, float seconds, float strength = 1) =>
        _registry.Glows.Start(Id, target, colour, seconds, strength);

    /// <summary>
    /// Fades out early the glow this mod set on <paramref name="target"/>; false when it set none there.
    /// </summary>
    public bool StopGlow(GlowTarget target) => _registry.Glows.Stop(Id, target);

    /// <summary>
    /// Tints <paramref name="target"/> (docs/modding.md "Glow"), display only: its surface's own colour blended towards <paramref name="colour"/>
    /// (each channel 0 to 1) by <paramref name="amount"/> (0 to 1) before it is lit, for <paramref name="seconds"/> on the game clock, fading in and
    /// out as a glow does. With <paramref name="throughWalls"/> (a whole-character target only, at most <see cref="ModGlows.MaxThroughWalls"/>)
    /// the character is also drawn, tinted, where walls and the ground hide it. One glow or tint a target: each replaces the other;
    /// <see cref="StopGlow"/> ends either. On the host's thread; false when rejected (logged once per mod and problem).
    /// </summary>
    public bool Tint(GlowTarget target, System.Numerics.Vector3 colour, float seconds, float amount = 1, bool throughWalls = false) =>
        _registry.Glows.Tint(Id, target, colour, seconds, amount, throughWalls);

    /// <summary>
    /// Keeps a display-only ribbon trail on <paramref name="anchor"/> (docs/modding.md "Trails"): every frame the anchor is drawn the trail takes its
    /// place (a point ribbon) or its +Y span (a swept band, as a blade's), each place fading over <see cref="TrailStyle.Seconds"/>, for
    /// <paramref name="seconds"/> from now (up to <see cref="ModTrails.MaxSeconds"/>). Called again before it ends with the same anchor (its scale
    /// aside) it is renewed in place, taking the new style and scale, so a mod keeps a trail up while a character attacks. On the host's thread;
    /// false when rejected (logged once per mod and problem).
    /// </summary>
    public bool KeepTrail(EffectAnchor anchor, TrailStyle style, float seconds) => _registry.Trails.Keep(Id, anchor, style, seconds);

    /// <summary>
    /// Stops this mod's trail on <paramref name="anchor"/> taking new places (<see cref="KeepTrail"/>); what it drew fades out. False when it
    /// keeps none there.
    /// </summary>
    public bool StopTrail(EffectAnchor anchor) => _registry.Trails.Stop(Id, anchor);

    /// <summary>
    /// The bolts' changes for display (docs/modding.md "Projectile feed"): once a frame on the host's thread, the bolts shot, landed and gone since
    /// the last shown snapshot, read from it (display only, never the simulation); not called for a frame without any. The ids anchor effects,
    /// trails and sounds (<see cref="EffectAnchor.Projectile"/>). The list is reused: copy what you keep. A throw is logged and the feed gets no
    /// more changes.
    /// </summary>
    public void AddProjectileFeed(Action<IReadOnlyList<ProjectileEvent>> view)
    {
        CheckOpen();
        CheckNotServerOnly(nameof(AddProjectileFeed));
        ArgumentNullException.ThrowIfNull(view);
        Pending.ProjectileFeeds.Add(new ModProjectileFeed(Id, view));
    }

    /// <summary>
    /// Subscribes to read-only building lifecycle transitions (placed, completed, destroyed/ruined, repaired, removed) observed on the host
    /// thread across snapshots (docs/modding.md "Building event feed"; <c>WorldSnapshot.Buildings</c> only, not nests or town buildings).
    /// Strictly display/host-side: zero simulation or <c>World.StateHash</c> impact. A throw disables the subscriber and logs once.
    /// </summary>
    public void AddBuildingEventFeed(Action<IReadOnlyList<BuildingLifecycleEvent>> view)
    {
        CheckOpen();
        CheckNotServerOnly(nameof(AddBuildingEventFeed));
        ArgumentNullException.ThrowIfNull(view);
        Pending.BuildingEventFeeds.Add(view);
    }

    /// <summary>
    /// Whether <paramref name="effect"/> (an EFFECT record's string id or a particle system name) names a particle system the game has now, so a
    /// mod can choose another before asking for it. False before the particles load, while they are off, or off the host's thread.
    /// </summary>
    public bool HasEffect(string effect) => _registry.Effects.Has(effect);

    /// <summary>
    /// Where <paramref name="anchor"/> is drawn now (its frame's origin, scale aside), so a mod can keep an effect only where it shows, e.g. on a
    /// second blade (<see cref="EffectAnchor.OnBlade"/>). Null when it is not there, the anchor is not valid, or off the host's thread (a frame
    /// callback, <see cref="AddFrame"/>, is on it).
    /// </summary>
    public System.Numerics.Vector3? DrawnAt(EffectAnchor anchor)
    {
        if (!_registry.Effects.OnHostThread || ModEffects.AnchorProblem(anchor) is not null) return null;

        return _registry.Effects.Locate?.Invoke(anchor);
    }

    /// <summary>
    /// Arranges the faction tab's relations list (docs/modding.md "Faction list"): <paramref name="arrange"/> gets the rows the tab would show,
    /// sorted by name, and returns the rows to show in order: reordered, renamed, left out, or with headings (<see cref="FactionListRow.Faction"/>
    /// -1). Called on the host's thread whenever the tab is drawn, so it must not touch the world; mods chain in load order. A throw or a null is
    /// logged and the arranger is not called again.
    /// </summary>
    public void ArrangeFactionList(Func<IReadOnlyList<FactionListRow>, IReadOnlyList<FactionListRow>> arrange)
    {
        CheckOpen();
        CheckNotServerOnly(nameof(ArrangeFactionList));
        ArgumentNullException.ThrowIfNull(arrange);
        Pending.FactionLists.Add(new ModFactionList(Id, arrange));
    }

    /// <summary>
    /// A placement rule for build mode (docs/modding.md "Placement rules"): <see cref="PlacementRule.Waive"/> may lift the game's own reasons for
    /// refusing a ghost (inside only, too close to a building, uneven ground and the rest; never the town block, which the simulation applies again),
    /// and <see cref="PlacementRule.Refuse"/> may refuse one the game allows, with the mod's text. Asked on the host's thread for every ghost build
    /// mode shows (each frame it moves, and each piece of a wall line), so it must be cheap and must not touch the world; a refusal by any mod
    /// stands, a reason any mod lifts is lifted. A rule that throws is logged and not asked again.
    /// </summary>
    public void AddPlacementRule(PlacementRule rule)
    {
        CheckOpen();
        CheckNotServerOnly(nameof(AddPlacementRule));
        ArgumentNullException.ThrowIfNull(rule);
        Pending.PlacementRules.Add(new ModPlacementRule(Id, rule));
    }

    /// <summary>
    /// A row of the debug menu (F10), after the vanilla rows. <paramref name="run"/> runs on the host's thread while a tick may be in flight: it must
    /// not touch the world, only read the context and queue commands; its return is the status line.
    /// </summary>
    public void AddDebugCommand(string label, Func<DebugCommandContext, string> run, bool hasField = false)
    {
        CheckOpen();
        ArgumentNullException.ThrowIfNull(run);
        if (string.IsNullOrWhiteSpace(label))
            throw new ArgumentException("A debug command needs a label.", nameof(label));
        Pending.DebugCommands.Add(new ModDebugCommand(Id, label, hasField, run));
    }

    /// <summary>
    /// A tutorial of the mod's in the Tutorials window (F1; docs/modding.md "Tutorials"): a row titled <paramref name="title"/> after the game's own
    /// tutorials, paged through <paramref name="pages"/> in order. Both are written in English and shown through <see cref="Tr(string)"/> each time
    /// they are drawn. Read-only: ACTIVATE stays off on its row, it never enters the tutorial panel or <c>__tutorials.data</c>. Open the window on
    /// it with <see cref="ModInterface.OpenScreen"/> (<see cref="ModScreen.Tutorials"/>, its <see cref="ModTutorial.Row"/>). During
    /// <see cref="IMod.Initialize"/>.
    /// </summary>
    public ModTutorial AddTutorial(string title, params string[] pages)
    {
        CheckOpen();
        CheckNotServerOnly(nameof(AddTutorial));
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentNullException.ThrowIfNull(pages);
        if (pages.Length == 0 || pages.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("A tutorial needs at least one page, and no page may be blank.", nameof(pages));

        var tutorial = new ModTutorial(Id, title, [.. pages], Tr);
        Pending.Tutorials.Add(tutorial);
        return tutorial;
    }

    /// <summary>
    /// A dev console command (docs/modding.md "Console commands"): typed as <paramref name="name"/> (letters, digits and dashes) with its words after
    /// it; <paramref name="usage"/> and <paramref name="help"/> are what <c>help</c> shows. <paramref name="run"/> runs on the host's thread while a
    /// tick may be in flight: it must not touch the world, only read the context and queue commands; its return is printed. A name another mod
    /// already has refuses the mod; one the game has is left out with a log line.
    /// </summary>
    public void AddConsoleCommand(string name, string usage, string help, Func<ConsoleCommandContext, string> run)
    {
        CheckOpen();
        ArgumentNullException.ThrowIfNull(usage);
        ArgumentNullException.ThrowIfNull(help);
        ArgumentNullException.ThrowIfNull(run);
        if (string.IsNullOrEmpty(name) || !name.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
            throw new ArgumentException("A console command's name is letters, digits and dashes.", nameof(name));
        _registry.CheckConsoleCommandFree(name, Pending, Id);
        Pending.ConsoleCommands.Add(new ModConsoleCommand(Id, name, usage, help, run));
    }

    /// <summary>
    /// A command type of the mod's that crosses between machines (docs/modding.md "Networked commands"): <paramref name="codec"/> writes and reads
    /// it, and <paramref name="allow"/> (null: every one) decides whether a world takes one received from another machine. Known everywhere as
    /// <c>id:name</c>; <paramref name="name"/> is letters, digits, dots, dashes and underscores, unique within the mod, and a type belongs to one
    /// mod. Queuing the command locally (<see cref="Enqueue"/>) works as for any command.
    /// </summary>
    public void RegisterCommand<T>(string name, ICommandCodec<T> codec, Func<World, T, bool>? allow = null) where T : SimCommand
    {
        CheckOpen();
        CheckNotServerOnly(nameof(RegisterCommand));
        ArgumentNullException.ThrowIfNull(codec);
        if (string.IsNullOrEmpty(name) || name.Length > 64 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_'))
            throw new ArgumentException("A command's name is 1 to 64 letters, digits, dots, dashes and underscores.", nameof(name));

        var entry = ModCommandType.Of(Id, name, codec, allow);
        _registry.CheckCommandFree(entry, Pending);
        Pending.Commands.Add(entry);
    }

    /// <summary>
    /// A snapshot extra type of the mod's that crosses from a server to a replica (docs/modding.md "Networked snapshot extras"): what its
    /// <see cref="ISnapshotSource"/> publishes into <see cref="WorldSnapshot.Extras"/>, which <paramref name="codec"/> writes and reads. Known
    /// everywhere as <c>id:name</c>; <paramref name="name"/> is letters, digits, dots, dashes and underscores, unique within the mod, and a type
    /// belongs to one mod. An extra of a type with no codec stays on the machine that published it.
    /// </summary>
    public void RegisterSnapshotExtra<T>(string name, ISnapshotExtraCodec<T> codec) where T : class
    {
        CheckOpen();
        CheckNotServerOnly(nameof(RegisterSnapshotExtra));
        ArgumentNullException.ThrowIfNull(codec);
        if (string.IsNullOrEmpty(name) || name.Length > 64 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_'))
            throw new ArgumentException("A snapshot extra's name is 1 to 64 letters, digits, dots, dashes and underscores.", nameof(name));

        var entry = ModExtraType.Of(Id, name, codec);
        _registry.CheckSnapshotExtraFree(entry, Pending);
        Pending.SnapshotExtras.Add(entry);
    }

    /// <summary>
    /// The mod's meshes that move every frame (docs/modding.md "Moving meshes"), drawn from its frame.
    /// </summary>
    public ModMeshes Meshes
    {
        get
        {
            CheckNotServerOnly(nameof(Meshes));
            return field ??= new ModMeshes(_registry.Meshes, Id);
        }
    }

    /// <summary>
    /// The mod's generated sounds (docs/modding.md "Generated sounds"), played from its frame.
    /// </summary>
    public ModStreams Streams
    {
        get
        {
            CheckNotServerOnly(nameof(Streams));
            return field ??= new ModStreams(_registry.Streams);
        }
    }

    /// <summary>
    /// The mod's shapes in the navmesh (docs/modding.md "Navmesh shapes"), set from its frame.
    /// </summary>
    public ModNavigation Navigation
    {
        get
        {
            CheckNotServerOnly(nameof(Navigation));
            return field ??= new ModNavigation(_registry.Navigation, Id);
        }
    }

    /// <summary>
    /// The mod's terrain patches (docs/modding.md "Terrain patches"): reshaping the ground, set from its frame or hooks.
    /// </summary>
    public ModTerrain Terrain
    {
        get
        {
            CheckNotServerOnly(nameof(Terrain));
            return field ??= new ModTerrain(_registry.Terrain, _world, Id);
        }
    }

    /// <summary>
    /// The mod's map patches (docs/modding.md "Map patches"): painting the ground, the biomes and the areas, set from its frame or hooks.
    /// </summary>
    public ModMaps Maps
    {
        get
        {
            CheckNotServerOnly(nameof(Maps));
            return field ??= new ModMaps(_world, Id);
        }
    }

    /// <summary>
    /// The mod's objects in the world under the pointer (docs/modding.md "World objects"): <paramref name="pick"/> answers the nearest of them along
    /// the context's ray (null: none) for a right click's target and the pointer, and for a left click's selection; the nearest of every mod's and
    /// the game's own targets takes the click. Host thread.
    /// </summary>
    public void AddWorldObjects(Func<UiPickContext, UiWorldObject?> pick)
    {
        CheckOpen();
        CheckNotServerOnly(nameof(AddWorldObjects));
        ArgumentNullException.ThrowIfNull(pick);
        Pending.Objects.AddPick(Id, pick);
    }

    /// <summary>
    /// A right press on the ground with characters selected that nothing else took (docs/modding.md "World objects"): <paramref name="press"/>
    /// returns true when it took it (a walk onto a carrier's closed floor), before the game's move order. Host thread.
    /// </summary>
    public void AddWorldPress(Func<UiPickContext, bool> press)
    {
        CheckOpen();
        CheckNotServerOnly(nameof(AddWorldPress));
        ArgumentNullException.ThrowIfNull(press);
        Pending.Objects.AddPress(Id, press);
    }

    /// <summary>
    /// The panels of the mod's selected objects (docs/modding.md "World objects"): <paramref name="panel"/> gets an object's id and returns what the
    /// building panels show for it, null once it is gone (the selection is dropped). Host thread, every frame it is selected.
    /// </summary>
    public void AddObjectPanels(Func<string, UiObjectPanel?> panel)
    {
        CheckOpen();
        CheckNotServerOnly(nameof(AddObjectPanels));
        ArgumentNullException.ThrowIfNull(panel);
        Pending.Objects.AddPanel(Id, panel);
    }

    /// <summary>
    /// A window of the mod's from a MyGUI <paramref name="layout"/> (docs/modding.md "Mod windows"), opened with
    /// <see cref="ModInterface.OpenWindow"/>: <paramref name="bind"/> fills its bindings each time it is drawn, <paramref name="action"/> gets its
    /// widgets' events (a combo box's choice). An id the mod has already refuses the mod. Host thread.
    /// </summary>
    public void AddWindow(string id, Data.Ui.MyGuiLayout layout, Action<UiWindowBind> bind, Action<Game.Ui.MyGuiEvent>? action = null)
    {
        CheckOpen();
        CheckNotServerOnly(nameof(AddWindow));
        ArgumentException.ThrowIfNullOrEmpty(id);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(bind);
        if (!Pending.Objects.AddWindow(Id, id, new ModObjects.Window(Id, layout, bind, action)))
            throw new InvalidOperationException($"The window '{id}' is registered twice by mod '{Id}'.");
    }

    /// <summary>
    /// Puts the item record <paramref name="record"/> (a weapon, crossbow, armour, item, container, limb replacement or map item record's string
    /// id) under <paramref name="category"/> and <paramref name="subCategory"/> ("" none) in the debug menu's item picker (docs/modding.md
    /// "Item picker categories"), in place of the game's grouping by record type and <c>item function</c>; nothing else reads it. The names are
    /// shown as given: the mod translates them. A category no game category has is listed after the game's, in the order the mods first name
    /// them; several mods may share one by its name. A record named again (by this or a later mod) takes the later answer. A record the picker
    /// does not offer is left out as before.
    /// </summary>
    public void AddItemPickerCategory(string record, string category, string subCategory = "")
    {
        CheckOpen();
        CheckNotServerOnly(nameof(AddItemPickerCategory));
        ArgumentException.ThrowIfNullOrWhiteSpace(record);
        ArgumentException.ThrowIfNullOrWhiteSpace(category);
        ArgumentNullException.ThrowIfNull(subCategory);
        // The picker joins a category and its sub-category with a bar in its row ids.
        Pending.Objects.AddItemCategory(record, category.Trim().Replace('|', '/'), subCategory.Trim().Replace('|', '/'));
    }

    /// <summary>
    /// The particle system of the ground's own dust at <paramref name="at"/> (docs/modding.md "Ground effects"), what a footstep there kicks up,
    /// to play as any effect (<see cref="PlayEffect(string, EffectAnchor, float, System.Numerics.Vector3?)"/>, its anchor
    /// <see cref="EffectAnchor.Lit"/>). Null under water, on a building's floor, where the ground has none, or with the Dry ground effect off.
    /// Host thread.
    /// </summary>
    public string? GroundEffect(System.Numerics.Vector3 at) => _registry.Meshes.Host?.Splashes.GroundEffectAt(at);

    /// <summary>
    /// The height of the drawn water's surface over <paramref name="at"/> (world units; docs/modding.md "Water surface"): the water's level
    /// plus what the open waves lift it by there now, so a body drawn at that height rides the waves the player sees. The level alone where
    /// the water is flat (the Faithful water, inland, before the first frame). Drawing only: the simulation's water is flat, so nothing saved
    /// or hashed may depend on the answer. Host thread.
    /// </summary>
    public float WaterSurface(System.Numerics.Vector3 at)
    {
        const float level = global::Meitou.Data.World.WorldWater.Height;
        if (_registry.Meshes.Host is not { Gpu.Water: { } water, SimWalkability: { } ground }) return level;

        return level + water.WaveLift(at.X, at.Z, ground.TerrainHeight(at.X, at.Z));
    }

    /// <summary>
    /// The drawn water's surface over <paramref name="at"/> (docs/modding.md "Water surface"): its height (<see cref="WaterSurface"/>), how far
    /// the open waves carry it sideways there (world x and z, units: its change from frame to frame is the water's sideways motion), how far
    /// it folds (1 − the Jacobian of that sideways motion, the measure the whitecaps come from: 0 on a flat or gently sloping sea, rising as a
    /// crest sharpens, 1 where the surface folds over) and the way the open waves travel (a unit vector, world x and z). The level and no
    /// drift, fold or heading where the water is flat (the Faithful water, inland, before the first frame). Drawing only: nothing saved or
    /// hashed may depend on the answer. Host thread.
    /// </summary>
    public WaterSample WaterAt(System.Numerics.Vector3 at)
    {
        const float level = global::Meitou.Data.World.WorldWater.Height;
        if (_registry.Meshes.Host is not { Gpu.Water: { } water, SimWalkability: { } ground }) return new WaterSample(level, 0, default, default);

        var (lift, fold, drift, heading) = water.WaveSample(at.X, at.Z, ground.TerrainHeight(at.X, at.Z));
        return new WaterSample(level + lift, fold, drift, heading);
    }

    /// <summary>
    /// Says that <paramref name="carrier"/> is drawn this frame off its simulated pose (docs/modding.md "Carriers"): turned by
    /// <paramref name="turn"/> (world) about <paramref name="pivot"/>, then moved by <paramref name="offset"/>. Whoever the carrier holds and
    /// whoever stands or lies on its floors is drawn moved and turned with it, so they stay on a body the mod draws in a motion the simulation
    /// does not have (a hull on the water's waves). For this frame only: set it in every frame callback while it lasts. Drawing only. Host thread.
    /// </summary>
    public void SetCarrierMotion(Simulation.Carriers.CarrierId carrier, System.Numerics.Vector3 pivot, System.Numerics.Vector3 offset,
        System.Numerics.Quaternion turn) => _registry.Meshes.Host?.Characters.Motions.Set(carrier, pivot, offset, turn);

    /// <summary>
    /// Lays foam on the water in the capsule from <paramref name="from"/> to <paramref name="to"/> of <paramref name="radius"/> (world units;
    /// the heights are not used), <paramref name="strength"/> 0 to 1 at its middle, soft at its edge (docs/modding.md "Water surface"). The
    /// foam stays where it was laid, takes the look of the water's own foam and fades in about half a minute; laid every frame behind a moving
    /// body it makes a trail. Shown within about 90 m of the camera's target; at most 64 capsules a frame. False when not laid (the Faithful
    /// water, no water drawn, a full frame, a value not finite). Drawing only. Host thread.
    /// </summary>
    public bool LayWaterFoam(System.Numerics.Vector3 from, System.Numerics.Vector3 to, float radius, float strength = 1) =>
        _registry.Meshes.Host is { Gpu.Water: { } water } host && water.LayFoam(host.Camera.Target, from, to, radius, strength);

    /// <summary>
    /// Presses a mark into the ground under <paramref name="at"/> (docs/modding.md "Ground marks"), as the characters' feet and bodies do with the
    /// Ground trails on: <paramref name="length"/> units along <paramref name="along"/> (world x and z) and <paramref name="width"/> across it, each
    /// up to 64, <paramref name="depth"/> (0 to 1) of a full mark's 12 cm where the ground is softest. <paramref name="kind"/> is its shape, any but
    /// <see cref="Game.Rendering.Terrain.TrailKind.Imprint"/>. False when not made: the trails off or not drawn, hard ground, water, over 2.5 units
    /// above the terrain (a floor, a roof), over 240 from the camera's target, a value not finite or out of range, or the 256 marks the mods have a
    /// frame used up. Drawing only. Host thread, from the mod's frame.
    /// </summary>
    public bool PressGround(System.Numerics.Vector3 at, System.Numerics.Vector2 along, float length, float width, float depth = 1,
        Game.Rendering.Terrain.TrailKind kind = Game.Rendering.Terrain.TrailKind.Press) =>
        _registry.Meshes.Host?.Trails.PressGround(at, along, length, width, depth, kind) == true;

    /// <summary>
    /// Claims the WORLD_EVENT_STATE <paramref name="record"/> (docs/modding.md "World states"): while the mod has set a value on it in a world
    /// (<see cref="Simulation.Factions.ModWorldState.Set"/>, in a serial phase), every data record that tests the state reads that value; until then,
    /// and without the mod, its own conditions answer. The values are saved in the mod's save data. Several mods may claim one state: the latest in
    /// load order that has a value set answers. A record that is no WORLD_EVENT_STATE, or one this mod claimed already, refuses the mod.
    /// </summary>
    public Simulation.Factions.ModWorldState AddWorldState(string record)
    {
        CheckOpen();
        ArgumentNullException.ThrowIfNull(record);
        if (Data.Find(record) is not { Type: global::Meitou.Data.Fcs.FcsRecordType.WorldEventState })
            throw new ArgumentException($"'{record}' is not a WORLD_EVENT_STATE of the loaded data.", nameof(record));
        ModRegistry.CheckWorldStateFree(record, Pending, Id);

        var state = new Simulation.Factions.ModWorldState(Id, record);
        Pending.WorldStates.Add(state);
        return state;
    }

    /// <summary>
    /// A key action (docs/modding.md "Key actions"): a row named <paramref name="label"/> on the settings' Controls page after the game's, bound to
    /// those of <paramref name="defaults"/> that no other action holds, rebindable and saved as the game's are (under <paramref name="name"/>, unique
    /// within the mod). Each press in the game view runs <paramref name="pressed"/> on the host's thread while a tick may be in flight: it must not
    /// touch the world, only read the context and queue commands. A throw is logged and the action gets no more presses.
    /// </summary>
    public Game.Host.Input.ModKeyAction AddKeyAction(string name, string label, Action<Game.Host.Input.ModKeyContext> pressed,
        params Game.Host.Input.Binding[] defaults)
    {
        CheckOpen();
        CheckNotServerOnly(nameof(AddKeyAction));
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(label);
        ArgumentNullException.ThrowIfNull(pressed);
        ArgumentNullException.ThrowIfNull(defaults);
        if (Game.Host.Input.ModKeyAction.Refusal(name, label, defaults, Pending.KeyActions) is { } refusal)
            throw new ArgumentException(refusal, nameof(name));

        var action = new Game.Host.Input.ModKeyAction(Id, Name, name, label, pressed, [.. defaults]) { Texts = Texts };
        Pending.KeyActions.Add(action);
        return action;
    }

    /// <summary>
    /// The mod's settings (docs/modding.md "Settings"): the public properties of <paramref name="settings"/> marked <see cref="SettingAttribute"/>,
    /// one group under the mod on the Settings screen's Mods page. The player's saved values are set on the object before this returns; the values it
    /// has now are the defaults. Once per mod.
    /// </summary>
    public ModSettingsGroup AddSettings(object settings)
    {
        CheckOpen();
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.GetType().IsValueType)
            throw new ArgumentException($"{settings.GetType().Name} is a struct: the page would change a copy. Use a class.", nameof(settings));
        if (Pending.Settings is not null) throw new InvalidOperationException($"{Id}: AddSettings is allowed once per mod.");
        var group = new ModSettingsGroup(Id, Name, settings) { Texts = Texts };
        if (_savedSettings is not null)
            foreach (string key in group.Load(_savedSettings)) Log($"saved setting '{key}' is not a value of a setting; ignored");
        Pending.Settings = group;
        return group;
    }

    /// <summary>
    /// The mod's gettext catalogues (docs/modding.md "Translations"), added by <see cref="AddTranslations(string, string?)"/> (or given directly);
    /// its interface texts, menu rows, settings and key action labels are shown through them.
    /// </summary>
    internal Localisation.ModTranslations Texts { get; } = new();

    /// <summary>
    /// The game's language: the locale code of the texts shown (<c>en_GB</c> for English, <c>ru_RU</c>, <c>zh_CN</c>, a translation mod's own),
    /// fixed for the process.
    /// </summary>
    public string Language => Localisation.Loc.Language.Code;

    /// <summary>
    /// Reads the gettext catalogue <paramref name="domain"/> (<c>locale/&lt;language&gt;/LC_MESSAGES/&lt;domain&gt;.mo</c>, else <c>.po</c>) of the
    /// game's <see cref="Language"/> under <paramref name="folder"/> (the mod's folder when null; a relative path is under it, a full path may name
    /// another folder, such as an installed original's). Catalogues are looked up in the order added. False when the folder has none for the
    /// language or it cannot be read (logged). During <see cref="IMod.Initialize"/>.
    /// </summary>
    public bool AddTranslations(string domain, string? folder = null)
    {
        CheckOpen();
        ArgumentException.ThrowIfNullOrWhiteSpace(domain);
        if (domain.IndexOfAny(['/', '\\']) >= 0 || domain.Contains("..", StringComparison.Ordinal))
            throw new ArgumentException($"Translation domain '{domain}' must be a file name without a folder.", nameof(domain));

        string root = folder is null ? Folder : Path.GetFullPath(folder, Folder);
        return Texts.Add(root, domain, Language);
    }

    /// <summary>
    /// Adds translations given directly, as a catalogue <see cref="AddTranslations(string, string?)"/> reads would: <paramref name="messages"/>, each
    /// English source text to its translation in <paramref name="language"/> (a locale code, <c>ru_RU</c> or <c>ru</c>), under the message context
    /// <paramref name="context"/> when given (as <see cref="TrIn"/> looks them up). Kept only when <paramref name="language"/> is the game's
    /// <see cref="Language"/> (the same code ignoring case, else the same part before <c>_</c>); false otherwise. Looked up with the file catalogues
    /// in the order added. During <see cref="IMod.Initialize"/>.
    /// </summary>
    public bool AddTranslations(string language, IEnumerable<KeyValuePair<string, string>> messages, string? context = null)
    {
        CheckOpen();
        ArgumentException.ThrowIfNullOrWhiteSpace(language);
        ArgumentNullException.ThrowIfNull(messages);

        return Texts.Add(language, Language, messages, context);
    }

    /// <summary>
    /// <paramref name="english"/> in the game's language: the mod's catalogues, then the game's and Meitou's, else unchanged. Any thread.
    /// </summary>
    public string Tr(string english) => Texts.Tr(english);

    /// <summary>
    /// <see cref="Tr(string)"/> with the placeholders <c>{1}</c>, <c>{1,num}</c>... filled with <paramref name="args"/> (1-based, so a translation
    /// may reorder them).
    /// </summary>
    public string Tr(string english, params object?[] args) => Localisation.Loc.Format(Texts.Tr(english), args);

    /// <summary>
    /// <paramref name="english"/> under the message context <paramref name="context"/> (<c>msgctxt</c>), as <see cref="Tr(string)"/>.
    /// </summary>
    public string TrIn(string context, string english) => Texts.TrIn(context, english);

    /// <summary>
    /// The plural message <paramref name="singular"/> / <paramref name="plural"/> for <paramref name="n"/> by the catalogue's plural rule, its
    /// placeholders filled with <paramref name="args"/>.
    /// </summary>
    public string Plural(string singular, string plural, long n, params object?[] args) => Texts.Plural(singular, plural, n, args);

    /// <summary>
    /// Throws once <see cref="IMod.Initialize"/> has returned: registering is only allowed during it.
    /// </summary>
    void CheckOpen()
    {
        if (!Open) throw new InvalidOperationException($"{Id}: registering is only allowed during IMod.Initialize.");
    }

    /// <summary>
    /// Throws when this mod is marked <c>"serverOnly": true</c>, refusing registrations that require client-side code, assets, or UI.
    /// </summary>
    void CheckNotServerOnly(string feature)
    {
        if (Manifest.ServerOnly)
            throw new InvalidOperationException($"{Id}: {feature} is not allowed in a server-only plugin (it requires clients to have the mod).");
    }
}

/// <summary>
/// What a mod's debug command gets: the row's typed text, the selected characters, the camera target, the tick, and the command queue.
/// </summary>
public sealed record DebugCommandContext(
    string Field, IReadOnlyList<CharacterId> Selected, System.Numerics.Vector3 Target, long Tick, Action<SimCommand> Enqueue);

/// <summary>
/// What a mod's console command gets: the words typed after its name, the selected characters, the camera target, the last published snapshot, the
/// tick and the command queue.
/// </summary>
public sealed record ConsoleCommandContext(
    IReadOnlyList<string> Arguments, IReadOnlyList<CharacterId> Selected, System.Numerics.Vector3 Target, WorldSnapshot Snapshot, long Tick,
    Action<SimCommand> Enqueue);

/// <summary>
/// A dev console command a mod added.
/// </summary>
public sealed record ModConsoleCommand(string Owner, string Name, string Usage, string Help, Func<ConsoleCommandContext, string> Run);

/// <summary>
/// A debug menu row a mod added.
/// </summary>
public sealed record ModDebugCommand(string Owner, string Label, bool HasField, Func<DebugCommandContext, string> Run);