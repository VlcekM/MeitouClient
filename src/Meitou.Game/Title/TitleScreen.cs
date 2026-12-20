using System.Numerics;
using Meitou.Data;
using Meitou.Data.Particles;
using Meitou.Data.Save;
using Meitou.Data.Ui;
using Meitou.Data.World;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Particles;
using Meitou.Simulation;
using Meitou.Simulation.Saving;
using EffectType = Meitou.Data.Particles.EffectType;
using WeatherEffectEntry = Meitou.Data.Particles.WeatherEffectEntry;

namespace Meitou.Game.Title;

/// <summary>
/// The title screen's world: its staged characters, camera and light, and the Continue save's leader drawn in its saved look.
/// </summary>
sealed class TitleScreen(GameHost host)
{
    /// <summary>
    /// The moons' fill light, and the shafts' air layer (a multiple of the usual) on the title: thick morning air so the low sun casts strong rays.
    /// </summary>
    const float TitlePlanetFill = 0.8f, TitleShaftAir = 2, TitleClouds = 0.38f;

    /// <summary>
    /// The title's white balance: keeps the orange of the early hour with the sun a little higher than that hour would put it.
    /// </summary>
    static readonly Vector3 TitleBalance = new(1.1f, 0.98f, 0.88f);

    /// <summary>
    /// The wanderer's fill light on the title: warm sky light so his back, turned to the low sun, is not a flat silhouette.
    /// </summary>
    static readonly Vector3 TitleFill = new(0.064f, 0.052f, 0.04f);

    /// <summary>
    /// The staged title scene; null until it is made.
    /// </summary>
    TitleComposition? _titleComposition;

    /// <summary>
    /// The road fight under the title; null when unavailable.
    /// </summary>
    internal TitleBattle? TitleBattle;

    /// <summary>
    /// Extra staged actors and optional interior view for the active title spot (bar NPCs, distant Leviathans); null when none.
    /// </summary>
    TitleActors? _titleActors;

    /// <summary>
    /// Resolved weather definition for the active title spot when it requests a specific weather; null for the clear default title sky.
    /// </summary>
    WeatherDef? _spotWeatherDef;

    /// <summary>
    /// Resolved sky weather for the active title spot; null for the clear default title sky.
    /// </summary>
    SkyWeather? _spotSkyWeather;

    /// <summary>
    /// Resolved camera-centric particle effects for the active title spot's weather; null for the default morning dust.
    /// </summary>
    IReadOnlyList<WeatherEffectEntry>? _spotWeatherEffects;

    /// <summary>
    /// Strength (0..1) of the active title spot's custom weather.
    /// </summary>
    float _spotWeatherStrength = 1;

    /// <summary>
    /// Empty interior-view dictionary used when restoring gameplay or leaving an interior title spot.
    /// </summary>
    static readonly Dictionary<string, int> EmptyInteriorView = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether this title session set <see cref="Rendering.Objects.WorldObjectRenderer.InteriorView"/> for an interior title spot.
    /// </summary>
    bool _appliedInteriorView;

    /// <summary>
    /// The looks of the title's characters.
    /// </summary>
    Data.Characters.CharacterAppearance[] _titleAppearances = [];

    /// <summary>
    /// Whether the Continue save's protagonist look has been read for this title session.
    /// </summary>
    bool _savedCharacterLoaded;

    /// <summary>
    /// The Continue save's protagonist look (null when none was found or read).
    /// </summary>
    Data.Characters.CharacterAppearance? _savedAppearance;

    /// <summary>
    /// The Continue save's protagonist body build (null for robots or without saved stats).
    /// </summary>
    Data.Characters.BodyBuild? _savedBuild;

    /// <summary>
    /// The title's characters' looks are prepared (true without a character renderer).
    /// </summary>
    internal bool TitleCharactersReady => host.ActiveCharacters is not { } characters ||
        _titleAppearances.Length > 0 && _titleAppearances.All(characters.IsPrepared) && !characters.ContentPending;

    /// <summary>
    /// The title's characters, streaming, objects and foliage are ready to show.
    /// </summary>
    internal bool TitleSceneReady => TitleCharactersReady && (host.Gpu is null || host.Gpu.Streamer is not { Idle: false } &&
        !(host.Gpu.Objects?.LoadingPending > 0) && !(host.Gpu.Foliage?.LoadingPending > 0));

    /// <summary>
    /// Makes the title's own particle renderer (the dust).
    /// </summary>
    internal Func<ParticleRenderer>? TitleParticleFactory;

    /// <summary>
    /// The title's particle renderer; null until it is made.
    /// </summary>
    ParticleRenderer? _titleParticles;

    /// <summary>
    /// The parry spark's extra height, 0 or 1 as the original's random offset (docs/game/combat.md "Block sparks").
    /// </summary>
    readonly Random _sparkRandom = new();

    /// <summary>
    /// The title's dust effect; empty when the library has no <c>kenshi_weather_dust1</c>.
    /// </summary>
    IReadOnlyList<WeatherEffectEntry>? _titleDust;

    /// <summary>
    /// The gameplay camera's field of view while the title shows; null when it is given back.
    /// </summary>
    float? _gameplayLens;

    /// <summary>
    /// The gameplay character source, set aside while the title shows its staged actors.
    /// </summary>
    Action<CharacterDrawList>? _gameplayCharacters;

    /// <summary>
    /// The Meitou title shows the live world.
    /// </summary>
    internal bool TitleVisible => host.Player.TitleOpen && host.Player.MeitouMainMenu;

    /// <summary>
    /// The active <see cref="TitleSpots.Spot"/> matching <see cref="TitleComposition.Spot"/> (null for Okran's Pride or an unlisted code).
    /// </summary>
    internal TitleSpots.Spot? ActiveSpot => TitleSpots.Find(TitleComposition.Spot);

    /// <summary>
    /// The default morning title hour: 0.75 h after sunrise.
    /// </summary>
    float DefaultMorningHour => host.Scene.Clock.Sunrise + 0.75f;

    /// <summary>
    /// The title's hour: the active spot's custom hour when set, else 0.75 h after sunrise.
    /// </summary>
    internal float TitleHour => ActiveSpot?.Hour ?? DefaultMorningHour;

    /// <summary>
    /// Particle density for the active title scene: full for custom weather (rain, ash), 0.3 for the default morning dust.
    /// </summary>
    internal float TitleParticleDensity => _spotWeatherEffects is not null ? 1f : 0.3f;

    /// <summary>
    /// Whether the active title spot uses a custom time of day or weather instead of the default hero sunrise look.
    /// </summary>
    internal bool HasCustomAtmosphere => ActiveSpot is { Hour: not null } or { Weather: not TitleSpots.TitleWeather.None };

    /// <summary>
    /// Makes the title scene once (with the game data): the composition with the saved character's look and build, the road fight, and the
    /// characters' looks prepared.
    /// </summary>
    void EnsureTitleScene()
    {
        if (_titleComposition is not null || host.Scene.Database is not { } db) return;
        if (!_savedCharacterLoaded)
        {
            _savedCharacterLoaded = true;
            _savedAppearance = TitleSaveAppearance(db, out var stats, out float hunger);

            // Its body from its saved stats and hunger, as the world publishes it (CharacterSnapshot.Build; FUN_140531820 skips robots).
            bool bodyFromStats = _savedAppearance is { Race: var race } && stats is not null && race.GetBool("is robot") != true;
            _savedBuild = bodyFromStats
                ? Data.Characters.CharacterShape.BuildFromStats(_savedAppearance!.Female, stats!, static (stats, s) => stats.Stored(s), hunger)
                : null;
        }

        _titleComposition = new(host.Install, db, host.Scene.GroundAt, host.Sandbox.SandboxRecord(db), _savedAppearance)
        {
            SavedBuild = _savedBuild,
            FlightClips = host.AnimationLibrary is { } clips && host.AnimationLengths is { } clipLengths
                ? WandererClips(clips, clipLengths)
                : FlightClips.None,
        };
        if (TitleComposition.IsDefaultSpot && host.PopData is { } data && host.AnimationLengths is { } lengths
            && host.AnimationLibrary is { } library)
        {
            StageBattle(data, lengths, library);
        }

        var spot = ActiveSpot;
        _titleActors = TitleActors.Create(spot, db, host.Scene.Objects, host.PopData, host.AnimationLibrary, host.AnimationLengths, host.Scene.GroundAt);
        ResolveSpotWeather(spot, db);

        if (host.ActiveCharacters is { } characters)
        {
            var list = new CharacterDrawList();
            FillTitleCharacters(list);
            _titleAppearances = [.. list.Items.Select(c => c.Appearance)];
            foreach (var appearance in _titleAppearances) characters.Prefetch(appearance);
        }
    }

    /// <summary>
    /// Resolves <paramref name="spot"/>'s optional custom weather (<see cref="SkyWeather"/>, <see cref="WeatherDef"/> and camera-centric particle
    /// effects).
    /// </summary>
    void ResolveSpotWeather(TitleSpots.Spot? spot, GameDatabase db)
    {
        _spotWeatherDef = null;
        _spotSkyWeather = null;
        _spotWeatherEffects = null;
        _spotWeatherStrength = spot?.WeatherStrength ?? 1;
        if (spot is null || WeatherRecordId(spot.Weather) is not { Length: > 0 } id) return;
        if (db.Find(id) is not { Type: Data.Fcs.FcsRecordType.Weather } weatherRecord) return;

        _spotSkyWeather = SkyWeather.FromRecord(weatherRecord);
        var data = host.Gpu?.Weather?.World.Data ?? WeatherDataReader.Read(db);
        _spotWeatherDef = data.Weathers.FirstOrDefault(w => string.Equals(w.StringId, id, StringComparison.Ordinal));
        if (_spotWeatherDef is not { } def) return;

        var effects = new List<WeatherEffectEntry>();
        foreach (var e in def.Effects)
        {
            if (db.Find(e.Effect.StringId) is not { } record) continue;
            var effect = EffectRecord.From(record, db);
            if (effect.IsCameraCentric) effects.Add(new(effect, e.MaxCount, (int)e.RespawnMin, (int)e.RespawnMax));
        }
        _spotWeatherEffects = effects;
    }

    /// <summary>
    /// Maps <paramref name="weather"/> to its Kenshi WEATHER record string id (null for <see cref="TitleSpots.TitleWeather.None"/>).
    /// </summary>
    static string? WeatherRecordId(TitleSpots.TitleWeather weather) => weather switch
    {
        TitleSpots.TitleWeather.RedRain => "48451-Newwworld.mod",
        TitleSpots.TitleWeather.AshFlakes => "48461-Newwworld.mod",
        TitleSpots.TitleWeather.LightRain => "47931-rebirth.mod",
        _ => null,
    };

    /// <summary>
    /// The save Continue loads, read on a worker from the boot (<see cref="PrefetchTitleSave"/>); taken by the first <see cref="TitleSaveAppearance"/>.
    /// </summary>
    static Task<SaveGame?>? s_titleSave;

    /// <summary>
    /// Starts reading the save Continue loads on a worker, for the title's character (<see cref="TitleSaveAppearance"/>), as the boot begins.
    /// </summary>
    internal static void PrefetchTitleSave(Content.GameInstall install) => s_titleSave = Task.Run(() => ReadTitleSave(install));

    /// <summary>
    /// The save Continue loads (the newest), read whole; null when there is none.
    /// </summary>
    static SaveGame? ReadTitleSave(Content.GameInstall install) =>
        SaveCatalog.Scan(QuickSave.DefaultRoot, [install.SaveDirectory, .. install.UserSaveDirectories]).FirstOrDefault() is { } slot
            ? SaveGame.Load(slot.Folder)
            : null;

    /// <summary>
    /// The first-created character in the player's first squad in the save Continue will load, drawn with its saved look and worn kit.
    /// </summary>
    /// <param name="stats">Its saved stats (null: unread).</param>
    /// <param name="hunger">Its saved hunger (0 to 3).</param>
    Data.Characters.CharacterAppearance? TitleSaveAppearance(GameDatabase db, out Simulation.Bodies.CharacterStats? stats, out float hunger)
    {
        (stats, hunger) = (null, Simulation.Bodies.MedicalState.MaxHunger);
        try
        {
            SaveGame? save = host.StartSave;
            if (save is null && Interlocked.Exchange(ref s_titleSave, null) is { } read) save = read.GetAwaiter().GetResult();
            else if (save is null) save = ReadTitleSave(host.Install);

            if (save?.PlayerFaction is not { } faction || host.PopData?.Appearances is not { } appearances) return null;
            var platoons = save.Platoons.Where(p => p.FactionId == faction.Id && p.File is not null && p.Characters.Count > 0)
                .OrderBy(p => p.Record.Ints.GetValueOrDefault("squad index", int.MaxValue)).ToArray();
            var candidates = platoons.SelectMany(p => p.Characters
                .Where(c => db.Find(c.RecordId)?.Type == Data.Fcs.FcsRecordType.Character && c.Medical?.Bools.GetValueOrDefault("dead") != true)
                .Select(c => (Platoon: p, Character: c))).ToArray();
            if (candidates.Length == 0) return null;
            var startingRecords = StartingCharacterRecords(db, platoons[0].SquadTemplate);
            var startingCandidates = candidates.Where(c => startingRecords.Contains(c.Character.RecordId)).ToArray();
            // Player-hired characters are written into the player's faction too. Restrict to the start roster when it resolves,
            // including when every starting character has died, so a recruit never replaces the protagonist.
            if (startingRecords.Count > 0) candidates = startingCandidates;
            if (candidates.Length == 0) return null;
            // Squad and character slot order makes a dead first member fall through to the next living one.
            var character = candidates.OrderBy(c => c.Platoon.Record.Ints.GetValueOrDefault("squad index", int.MaxValue))
                .ThenBy(c => c.Character.Handle.I).First().Character;
            var platoon = character.Platoon;
            if (character is null) return null;
            int serial = character.Handle.S & 0x7FFFFFFF;
            if (character.Stats is { } savedStats) stats = Simulation.Bodies.CharacterStats.ReadSave(savedStats.Floats);
            if (character.Medical?.Floats.TryGetValue("hung", out float saved) == true) hunger = saved;
            var items = character.Inventory is { } inventory && platoon?.File is { } file ? SaveInventory.Read(file, inventory) : [];
            var hiddenSlots = SavedKit.ReadHiddenSlots(character.GameState);
            if (items.Count > 0 && SavedKit.LoadoutOf(character.Appearance, items, db, serial, null, hiddenSlots) is { } exactKit &&
                appearances.Create(character.RecordId, WithSavedLimbs(exactKit, character, db)) is { } exact) return exact;
            var rolled = appearances.Create(character.RecordId, character.OwnerFactionId.Length > 0 ? character.OwnerFactionId : null, serial);
            if (rolled?.Loadout is not { } generated) return null;
            var worn = SavedKit.Wear(generated, character.Appearance, db) ?? SavedKit.Copy(generated);
            return appearances.Create(character.RecordId, WithSavedLimbs(worn, character, db)) ?? rolled;
        }
        catch (Exception e) when (SaveCatalog.IsReadError(e))
        {
            return null;
        }
    }

    /// <summary>
    /// <paramref name="kit"/> with the character's saved stumps and prosthetics, as the world loads them (SavedLimbs), its hidden prosthetics
    /// drawn as natural limbs.
    /// </summary>
    static Data.Characters.Loadout WithSavedLimbs(Data.Characters.Loadout kit, SaveCharacter character, GameDatabase db)
    {
        if (character.Medical is not { } medical || character.Platoon.File is not { } file) return kit;

        SavedKit.SetLimbs(kit, file, medical, db, SavedKit.ReadHiddenSlots(character.GameState));
        return kit;
    }

    /// <summary>
    /// The character records a start or squad template <paramref name="startOrTemplateId"/> brings, followed through starts and squad templates.
    /// </summary>
    static HashSet<string> StartingCharacterRecords(GameDatabase db, string startOrTemplateId)
    {
        var characters = new HashSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        void Add(string id)
        {
            if (id.Length == 0 || !visited.Add(id) || db.Find(id) is not { } record) return;
            if (record.Type is Data.Fcs.FcsRecordType.Character or Data.Fcs.FcsRecordType.AnimalCharacter)
            {
                characters.Add(id);
                return;
            }

            if (record.Type == Data.Fcs.FcsRecordType.NewGameStartoff)
            {
                foreach (var member in Data.Gameplay.NewGameStart.From(record).Squad) Add(member.Id);
                return;
            }

            if (record.Type is Data.Fcs.FcsRecordType.SquadTemplate or Data.Fcs.FcsRecordType.UniqueSquadTemplate)
                foreach (var start in Data.Gameplay.NewGameStart.LoadAll(db).Where(s => s.Squad.Any(m => m.Id == id)))
                    foreach (var member in start.Squad) Add(member.Id);
            if (record.Type is not (Data.Fcs.FcsRecordType.SquadTemplate or Data.Fcs.FcsRecordType.UniqueSquadTemplate)) return;
            var template = Data.Gameplay.SquadTemplate.From(record);
            if (template.Leader is { } leader) Add(leader.Id);
            var members = template.Squad.Concat(template.Squad2).Concat(template.ChooseFrom).Concat(template.Animals).Concat(template.Animals2);
            foreach (var member in members) Add(member.Id);
        }

        Add(startOrTemplateId);
        return characters;
    }

    /// <summary>
    /// Stages the road fight on the composition's centres: the twister easter egg on (not for a screenshot), and, when it rolls, the Beak Thing's
    /// ambush (<see cref="TitleAmbush"/>) with the walk it takes at the wanderer as long as his stagger.
    /// </summary>
    void StageBattle(Simulation.Population.PopulationData data, Data.Gameplay.AnimationLengths lengths, Data.Gameplay.AnimationLibrary library)
    {
        var composition = _titleComposition!;
        bool screenshot = host.WorldOptions.Screenshot is not null;
        var ambush = TitleAmbush.Rolls(screenshot) ? composition.Stage(TitleBattle.DisplayScale) : (TitleStage?)null;

        TitleBattle = TitleBattle.Create(data, host.Scene.GroundAt, composition.Fights, lengths, library, ambush, host.CharacterRigs);
        if (TitleBattle is not null) TitleBattle.Tornado.Enabled = !screenshot;
        if (TitleBattle?.Ambush is { } beak) beak.WalkSeconds = composition.StaggerSeconds;
    }

    /// <summary>
    /// The wanderer's clips for his flight from the title's Beak Thing that <paramref name="library"/> has: a dodge back for the start (with its own
    /// step back, the clip's root track), and a person's plain walk and run, legs and arms.
    /// </summary>
    static FlightClips WandererClips(Data.Gameplay.AnimationLibrary library, Data.Gameplay.AnimationLengths lengths)
    {
        FlightClip[] Of(params int[] records) => [.. records
            .Where(i => i >= 0)
            .Select(i => library.Definitions[i])
            .Select(d => new FlightClip(d.Clip, d.PlaySpeed > 0 ? d.PlaySpeed : 1, lengths.Of(d.Clip)))];

        var startle = Of(library.IndexOfAny("Dodge back"));
        var walk = Of(library.IndexOf("walk lower"), library.IndexOf("walk upper"));
        var run = Of(library.IndexOf("run lower"), library.IndexOf("run upper"));
        Func<float, System.Numerics.Vector2>? travel = startle.Length > 0 ? t => lengths.Root(startle[0].Clip, t * startle[0].Rate) : null;

        return new(startle, walk, run, travel);
    }

    /// <summary>
    /// The title's character source: the composition's wanderer (running from the Beak Thing once it turns for the hill), the fighters, and the
    /// custom start's preview character.
    /// </summary>
    void FillTitleCharacters(CharacterDrawList list)
    {
        _titleComposition?.Fill(list, TitleBattle?.Ambush?.ChaseSeconds);
        TitleBattle?.Fill(list);
        _titleActors?.Fill(list, host.RealTime.Elapsed.TotalSeconds);
        host.CustomStartPreview.AddInstances(list, host.Camera.Eye);
    }

    /// <summary>
    /// The title's own view of the real world (<see cref="TitleComposition.Spot"/>), independent of the gameplay camera rig; the world's renderers
    /// stream round it as round any camera. While the title shows, only its staged actors are drawn.
    /// </summary>
    internal void ApplyTitleCamera()
    {
        if (!TitleVisible)
        {
            RestoreGameplayView();
            return;
        }

        EnsureTitleScene();
        if (_titleComposition is not { } title) return;
        _gameplayLens ??= host.Camera.FieldOfView;
        host.Player.TitleMenu.TitleLogoSource ??= TitleLogo.Load;
        if (host.ActiveCharacters is { } characters && _gameplayCharacters is null)
        {
            _gameplayCharacters = characters.Source;
            characters.Source = FillTitleCharacters;

            // The world's characters beyond reach are kept across frames and only the gameplay source empties them: left in, the title's view
            // waited forever for looks it never builds (out of its reach). The gameplay source fills them again when it returns.
            characters.Draws.BeginDistant();
            host.Characters.DistantFor = default;
        }

        if (host.ActiveFoliage is { } foliage && foliage.Shift != title.Ruins) foliage.Shift = title.Ruins;
        if (host.ActiveObjects is { } objects)
        {
            if (objects.Staged != title.Staged) objects.Staged = title.Staged;
            if (_titleActors?.InteriorView is { } interior)
            {
                objects.InteriorView = interior;
                _appliedInteriorView = true;
            }
            else if (_appliedInteriorView)
            {
                objects.InteriorView = EmptyInteriorView;
                _appliedInteriorView = false;
            }
        }
        TitleComposition.Place(host.Camera);
    }

    /// <summary>
    /// Gives the gameplay its lens, character source, ruins, interior view and staged ridge back when the title closes.
    /// </summary>
    void RestoreGameplayView()
    {
        if (_gameplayLens is { } lens)
        {
            host.Camera.FieldOfView = lens;
            host.Camera.MaxNear = 200;
            _gameplayLens = null;
        }

        if (_gameplayCharacters is { } source && host.ActiveCharacters is { } restore)
        {
            restore.Source = source;
            _gameplayCharacters = null;
        }

        if (host.ActiveFoliage is { } plants && _titleComposition is { } shown && plants.Shift == shown.Ruins) plants.Shift = null;
        if (host.ActiveObjects is { } things)
        {
            if (_titleComposition is { } staged && things.Staged == staged.Staged) things.Staged = null;
            if (_appliedInteriorView)
            {
                things.InteriorView = EmptyInteriorView;
                _appliedInteriorView = false;
            }
        }
    }

    /// <summary>
    /// Applies the active title spot's sky, sun/moon orientation, fog and character fill to <paramref name="sky"/> and
    /// <paramref name="characters"/> (shared by the Vulkan and Metal loops).
    /// </summary>
    internal void ApplyTitleAtmosphere(Rendering.Sky.SkyRenderer sky, Rendering.Characters.CharacterRenderer? characters,
        Rendering.Sky.FogVolumes? fogVolumes, float hour)
    {
        var clock = host.Scene.Clock;
        bool custom = HasCustomAtmosphere;
        float fill = custom
            ? 0
            : Math.Clamp(clock.SunDirection(hour).Y / MathF.Max(clock.SunDirection(DefaultMorningHour).Y, 1e-3f), 0, 1);
        fill = fill * fill * (3 - 2 * fill);

        if (_spotSkyWeather is { } spotSky)
        {
            float s = _spotWeatherStrength;
            sky.Weather = spotSky;
            sky.SkyColourMultiplierInput = Vector3.Lerp(Vector3.One, spotSky.SkyColourMultiplier, s);
            sky.CloudDensityInput = spotSky.CloudDensity * s;
            sky.CloudCoverage = MathF.Max(TitleClouds, spotSky.CloudDensity * s);
            sky.FogInput = spotSky.FogEnabled ? (s, spotSky.FogColour, spotSky.FogMax) : null;
        }
        else
        {
            sky.Weather = SkyWeather.Default;
            sky.SkyColourMultiplierInput = null;
            sky.CloudDensityInput = null;
            sky.FogInput = null;
            sky.CloudCoverage = TitleClouds;
        }

        sky.CloudWind = TitleComposition.CloudWind(host.Camera);
        sky.PlanetTurn = custom ? Quaternion.Identity : TitleComposition.MoonTurn(host.Camera);
        sky.PlanetFill = TitlePlanetFill * fill;
        if (fogVolumes is not null) fogVolumes.HidePlaced = true;
        if (characters is not null) characters.Fill = TitleFill * fill;
        if (!custom) host.Scene.Clock = clock with { SunTurn = TitleComposition.SunTurn(clock, hour, host.Camera) };
    }

    /// <summary>
    /// Draws the title's world at <paramref name="width"/> by <paramref name="height"/> under the title's sky (clear morning light by default, or
    /// the active spot's custom hour and weather), then sets the sky, clock, surfaces and passes back.
    /// </summary>
    internal void DrawTitleWorld(int width, int height)
    {
        EnsureTitleScene();
        if (_titleComposition is not { } title) return;

        double seconds = host.RealTime.Elapsed.TotalSeconds;
        var titleParticles = PrepareTitleParticles(seconds);

        var sky = host.Gpu.Sky;
        var (weather, coverage, regions, clock, wind) = (sky.Weather, sky.CloudCoverage, host.Gpu.Weather, host.Scene.Clock, sky.CloudWind);
        var (skyTint, cloudDensity, fogInput) = (sky.SkyColourMultiplierInput, sky.CloudDensityInput, sky.FogInput);
        float hour = host.Transitions.PresentationHour ?? TitleHour;
        ApplyTitleAtmosphere(sky, host.Gpu.Characters, host.Gpu.FogVolumes, hour);

        var surfaces = host.Gpu.Surfaces;
        var (savedWet, savedRain) = surfaces is null ? ((float?)null, (float?)null) : (surfaces.WetnessOverride, surfaces.RainOverride);
        if (surfaces is not null && _spotWeatherDef is { } def)
        {
            if (def.Wetness > 0) surfaces.WetnessOverride = def.Wetness * _spotWeatherStrength;
            if (def.RainIntensity > 0) surfaces.RainOverride = def.RainIntensity * _spotWeatherStrength;
        }

        var shafts = host.Gpu.Post?.Options;
        var (air, strength, balance) = shafts is null ? (0f, 0f, Vector3.One) : (shafts.ShaftAir, shafts.ShaftStrength, shafts.Balance);
        if (shafts is not null && !HasCustomAtmosphere) (shafts.ShaftAir, shafts.ShaftStrength, shafts.Balance) = (TitleShaftAir, 1, TitleBalance);
        host.Gpu.Weather = null;
        // A separate particle scene keeps the menu's weather/dust out of gameplay and excludes the map's effect placers.
        var worldParticles = host.Gpu.Particles;
        float density = host.Gpu.ParticleDensity;
        bool weatherParticles = host.Gpu.WeatherParticles;
        host.Gpu.Particles = titleParticles;
        host.Gpu.ParticleDensity = TitleParticleDensity;
        host.Gpu.WeatherParticles = !TitleComposition.IsInteriorSpot;
        if (host.Gpu.Foliage is { } foliage && host.WorldOptions.Screenshot is null) foliage.SwaySeconds = seconds;
        try
        {
            WorldFrame.Draw(host.Gpu, host.Scene, host.Camera, host.Render, width, height, hour, (float)seconds / 600f, host.WorldOptions.FogDistance);
        }
        finally
        {
            (host.Gpu.Particles, host.Gpu.ParticleDensity, host.Gpu.WeatherParticles) = (worldParticles, density, weatherParticles);
            (sky.Weather, sky.CloudCoverage, host.Gpu.Weather, host.Scene.Clock, sky.PlanetFill, sky.CloudWind, sky.PlanetTurn) =
                (weather, coverage, regions, clock, 0, wind, Quaternion.Identity);
            (sky.SkyColourMultiplierInput, sky.CloudDensityInput, sky.FogInput) = (skyTint, cloudDensity, fogInput);
            if (surfaces is not null) (surfaces.WetnessOverride, surfaces.RainOverride) = (savedWet, savedRain);
            if (shafts is not null) (shafts.ShaftAir, shafts.ShaftStrength, shafts.Balance) = (air, strength, balance);
            if (host.Gpu.FogVolumes is { } restoreFog) restoreFog.HidePlaced = false;
            if (host.Gpu.Characters is { } unlit) unlit.Fill = default;
        }
    }

    /// <summary>
    /// The title's own particle scene for this frame (the menu's dust, apart from gameplay's and without the map's effect placers): its dust
    /// prepared, the easter egg's twisters started and the fight's parry sparks thrown; null without particles.
    /// </summary>
    internal ParticleRenderer? PrepareTitleParticles(double seconds)
    {
        PrepareTitleDust(seconds);
        StartTwisters();
        ThrowBlockSparks();
        return _titleParticles;
    }

    /// <summary>
    /// Makes the title's dust once and sets its weather: a wind across the view that gusts, its tint fading as the camera looks down.
    /// </summary>
    void PrepareTitleDust(double seconds)
    {
        if (_titleParticles is null && TitleParticleFactory is { } create)
        {
            _titleParticles = create();
            _titleParticles.PrewarmSeconds = 5;
            _titleParticles.Seed = 173;
            _titleParticles.World.Density = 0.3f;
            _titleParticles.PrepareBursts("kenshi_sparks");
            _titleDust = _titleParticles.Library.FindSystem("kenshi_weather_dust1") is null ? [] :
                [new(new EffectRecord("Title dust", EffectType.Camera, "kenshi_weather_dust1", true, false, 1,
                    0, 0, Vector3.One, 0, false, 4000, 0, 0, 0, 0), 1, 0, 0)];
        }

        if (_titleParticles is not { } dust) return;
        if (TitleComposition.IsInteriorSpot)
        {
            dust.SetWeather(WeatherEffectInput.None);
            return;
        }

        var left = -Vector3.Normalize(Vector3.Cross(host.Camera.Forward, Vector3.UnitY));
        float gust = 0.5f + 0.5f * MathF.Sin((float)(seconds % 120) * MathF.Tau / 24);
        var wind = new Vector2(left.X, left.Z) * (35 + 20 * gust);
        var windDirection = ParticleEnvironment.UnitDirection(wind);
        if (_spotWeatherEffects is { } customEffects)
        {
            float windSpeed = _spotWeatherDef is { } def ? MathF.Max(15f, (def.WindSpeedMin + def.WindSpeedMax) * 0.5f) : 25f;
            var weatherWind = new Vector2(left.X, left.Z) * windSpeed;
            dust.SetWeather(new WeatherEffectInput
            {
                Effects = customEffects,
                Strength = _spotWeatherStrength,
                Wind = weatherWind,
                WindDirection = ParticleEnvironment.UnitDirection(weatherWind),
                WindPush = true,
            });
            if (dust.Groups.Count == 0) dust.Update(seconds, host.Camera);
            foreach (var group in dust.Groups)
                foreach (var unit in group.Units)
                    unit.Tint = Vector3.One;
            return;
        }

        dust.SetWeather(new WeatherEffectInput { Effects = _titleDust!, Wind = wind, WindDirection = windDirection, WindPush = true });
        // Warm once before setting the tint; Draw advances subsequent frames on the menu's real-time clock.
        if (dust.Groups.Count == 0) dust.Update(seconds, host.Camera);
        float fade = Math.Clamp((host.Camera.Pitch + 0.65f) / 0.45f, 0, 1);
        foreach (var group in dust.Groups)
            foreach (var unit in group.Units)
                unit.Tint = new Vector3(1, 0.86f, 0.68f) * ((0.4f + 0.25f * gust) * fade);
    }

    /// <summary>
    /// Throws <c>kenshi_sparks</c> at the posed weapon of each fighter that parried since the last frame, when that fighter was drawn (the same
    /// burst as gameplay's <c>BloodDecals</c>, scaled by <see cref="TitleBattle.SparkSize"/>; docs/game/combat.md "Block sparks").
    /// </summary>
    void ThrowBlockSparks()
    {
        if (TitleBattle is not { } battle || _titleParticles is not { } particles || host.ActiveCharacters is not { } characters) return;

        while (battle.TryTakeBlockSpark(out var who))
        {
            if (!battle.TryDrawKey(who, out long key)) continue;
            if (characters.BonePosition(key, "Bip01 Prop2") is not { } at) continue;
            particles.Burst("kenshi_sparks", at + new Vector3(0, _sparkRandom.Next(2), 0), Quaternion.Identity, 0.1f, TitleBattle.SparkSize);
        }
    }

    /// <summary>
    /// Starts a twister in the title's particles under each fighter the easter egg just threw (<see cref="TitleTornado"/>); the flight goes on
    /// without one when the system or the particles are missing.
    /// </summary>
    void StartTwisters()
    {
        if (TitleBattle is not { } battle) return;

        foreach (var at in battle.Tornado.TakeTwisters())
            foreach (var (height, stretch, life, colour) in TitleTornado.Funnel)
                _titleParticles?.Burst(TitleTornado.System, at + new Vector3(0, height, 0), Quaternion.Identity, TitleTornado.FlightSeconds,
                    lifeScale: life, recolour: colour, stretch: stretch);
    }

    /// <summary>
    /// Switches the live title scene to the camera code <paramref name="code"/>: drops the current staging and road fight and rebuilds them at the
    /// new spot so terrain, objects and foliage stream round it immediately.
    /// </summary>
    internal void SwitchSpot(string code)
    {
        if (string.Equals(TitleComposition.Spot, code, StringComparison.Ordinal) && _titleComposition is not null) return;
        if (WorldCameraCode.Decode(code) is null) return;

        TitleComposition.Spot = code;
        TitleBattle?.Dispose();
        TitleBattle = null;
        _titleActors = null;
        _spotWeatherDef = null;
        _spotSkyWeather = null;
        _spotWeatherEffects = null;
        _titleAppearances = [];
        _titleComposition = null;
        if (TitleVisible) ApplyTitleCamera();
    }

    /// <summary>
    /// Disposes the title's dust and fight and drops the composition and looks.
    /// </summary>
    internal void DisposeTitleScene()
    {
        _titleParticles?.Dispose();
        _titleParticles = null;
        TitleBattle?.Dispose();
        TitleBattle = null;
        _titleActors = null;
        _spotWeatherDef = null;
        _spotSkyWeather = null;
        _spotWeatherEffects = null;
        _titleAppearances = [];
        _titleComposition = null;
        _savedCharacterLoaded = false;
        _savedAppearance = null;
        _savedBuild = null;
    }
}