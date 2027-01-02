using System.Numerics;
using Meitou.Data;
using Meitou.Data.Particles;
using Meitou.Data.Save;
using Meitou.Data.Ui;
using Meitou.Data.World;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Particles;
using Meitou.Game.Rendering.Sky;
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
    /// Seasonal setting at the last title frame. A change reselects the view without overriding manual scene picks each frame.
    /// </summary>
    bool? _christmasMenu;

    /// <summary>
    /// Ground anchor for decorations on the title stage.
    /// </summary>
    internal Vector3? ChristmasAnchor => _titleComposition?.Wanderer;

    /// <summary>
    /// The Ashlands clearing when the seasonal scene is enabled.
    /// </summary>
    internal Vector3? ChristmasTreeSite => _titleComposition?.ChristmasClearing;

    /// <summary>
    /// The road fight or the seasonal Ashlands battle, null for a quiet scene.
    /// </summary>
    internal TitleBattle? TitleBattle;

    /// <summary>
    /// Extra staged actors and optional interior view for the active title spot (bar NPCs, distant Leviathans); null when none.
    /// </summary>
    TitleActors? _titleActors;

    /// <summary>
    /// Independent day-zero schedule at the view's target. The original poster keeps its authored dust and the bar is indoors.
    /// </summary>
    WorldWeather? _spotWeather;

    /// <summary>
    /// Empty interior-view dictionary used when restoring gameplay and for a title spot that opens no building.
    /// </summary>
    static readonly Dictionary<string, int> EmptyInteriorView = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether this title session set <see cref="Rendering.Objects.WorldObjectRenderer.InteriorView"/>.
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
    /// Select the new scene before the transition reads its hour. The title staging is rebuilt after the world changes.
    /// </summary>
    internal void PrepareReturn()
    {
        RememberPlace(saveNow: true);

        TitleComposition.Spot = TitleSpots.PreferredCode(host.Config, host.Install, host.GameOptions.TitlePreview);
    }

    /// <summary>
    /// Remember the viewer's region before the session is replaced or its settings are saved on exit.
    /// </summary>
    internal void RememberPlace(bool saveNow = false)
    {
        if (host.GameOptions.Server || host.Player.TitleOpen || host.Player.CharacterEditor.EditorOpen) return;
        if (host.Transitions.ActiveSceneLoad is not null || !host.Player.Viewer.Exists) return;
        if (TitleSpots.LastPlace(host.Player) is not { } at) return;

        var region = host.Player.BiomeBanner.RegionAt?.Invoke(at.X, at.Z);

        // The views are listed by the regions' English names, whatever the game's language shows.
        string name = region is { } here
            ? host.Scene.Database?.Find(here.Id)?.BaseName ?? here.Name
            : TitleSpots.Choose(new(at.X, at.Z), "", TitleSpots.Spots)?.Region ?? "";
        if (host.Config.LastTitleRegion == name) return;

        host.Config.LastTitleRegion = name;
        if (saveNow) host.Config.Save();
    }

    /// <summary>
    /// The default morning title hour: 0.75 h after sunrise.
    /// </summary>
    float DefaultMorningHour => host.Scene.Clock.Sunrise + 0.75f;

    /// <summary>
    /// The title's hour: the active spot's custom hour when set, else 0.75 h after sunrise.
    /// </summary>
    internal float TitleHour => ActiveSpot?.Hour ?? DefaultMorningHour;

    /// <summary>
    /// Makes the title scene once (with the game data): the composition with the saved character's look and build, the road fight, and the
    /// characters' looks prepared.
    /// </summary>
    void EnsureTitleScene()
    {
        bool seasonal = TitleSpots.ChristmasMenu(host.Config.ChristmasMask);
        if (_christmasMenu is { } previous && seasonal != previous)
            ResetSpot(TitleSpots.PreferredCode(host.Config, host.Install, host.GameOptions.TitlePreview));

        _christmasMenu = seasonal;
        if (_titleComposition is not null || host.Scene.Database is not { } db) return;
        if (!_savedCharacterLoaded) LoadWanderer(db);

        var spot = ActiveSpot;
        _titleActors = TitleActors.Create(spot, db, host.Scene.Objects, host.PopData, host.AnimationLibrary, host.AnimationLengths, host.Scene.GroundAt);
        _spotWeather = ResolveSpotWeather(spot, db);
        var character = host.Sandbox.SandboxRecord(db);
        _titleComposition = new(host.Install, db, host.Scene.GroundAt, character, _savedAppearance, host.Scene.Objects, seasonal)
        {
            SavedBuild = _savedBuild,
            FlightClips = host.AnimationLibrary is { } clips && host.AnimationLengths is { } clipLengths
                ? WandererClips(clips, clipLengths)
                : FlightClips.None,
        };
        if ((TitleComposition.IsDefaultSpot || ChristmasTreeSite.HasValue) && host.PopData is { } data && host.AnimationLengths is { } lengths
            && host.AnimationLibrary is { } library)
        {
            StageBattle(data, lengths, library);
        }

        if (host.ActiveCharacters is { } characters)
        {
            var list = new CharacterDrawList();
            FillTitleCharacters(list);
            _titleAppearances = [.. list.Items.Select(c => c.Appearance)];
            foreach (var appearance in _titleAppearances) characters.Prefetch(appearance);
        }
    }

    /// <summary>
    /// Keep the Continue character through scene switches.
    /// </summary>
    void LoadWanderer(GameDatabase db)
    {
        _savedCharacterLoaded = true;
        _savedAppearance = TitleSaveAppearance(db, out var stats, out float hunger);

        // Its body from its saved stats and hunger, as the world publishes it (CharacterSnapshot.Build; FUN_140531820 skips robots).
        bool bodyFromStats = _savedAppearance is { Race: var race } && stats is not null && race.GetBool("is robot") != true;
        float cap = host.Config.VisualLimit(player: true) ?? float.PositiveInfinity;
        _savedBuild = bodyFromStats
            ? Data.Characters.CharacterShape.BuildFromStats(_savedAppearance!.Female, (Stats: stats!, Cap: cap),
                static (input, s) => s is Data.Gameplay.Bodies.StatsEnumerated.Cooking or Data.Gameplay.Bodies.StatsEnumerated.Science
                    ? input.Stats.Stored(s) : Math.Min(input.Stats.Stored(s), input.Cap), hunger)
            : null;
    }

    /// <summary>
    /// Runs the world's scheduler on a fresh timeline so switching scenes never advances the loaded save. A spot override takes precedence.
    /// </summary>
    WorldWeather? ResolveSpotWeather(TitleSpots.Spot? spot, GameDatabase db)
    {
        if (spot is null || spot.InteriorBuilding is not null || host.Gpu?.Weather?.World is not { } source) return null;

        var world = new WeatherWorld(source.Data, source.Areas, source.Seed, WeatherTime.At(0));
        string? id = spot.Weather switch
        {
            TitleSpots.TitleWeather.RedRain => "48451-Newwworld.mod",
            TitleSpots.TitleWeather.LightRain => "47931-rebirth.mod",
            _ => null,
        };

        if (id is not null && source.Data.Weathers.FirstOrDefault(w => w.StringId == id) is { } forced)
            world.ForceWeather(forced, spot.WeatherStrength);

        return new WorldWeather(world, db) { SamplePosition = TitleComposition.Pose.Target, Log = false };
    }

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
            var headgearHair = SavedKit.ReadHeadgearHair(character.GameState);
            if (items.Count > 0 && SavedKit.LoadoutOf(character.Appearance, items, db, serial, null, hiddenSlots) is { } exactKit &&
                appearances.Create(character.RecordId, WithSavedLimbs(exactKit, character, db), null, headgearHair) is { } exact) return exact;
            var rolled = appearances.Create(character.RecordId, character.OwnerFactionId.Length > 0 ? character.OwnerFactionId : null, serial);
            if (rolled?.Loadout is not { } generated) return null;
            var worn = SavedKit.Wear(generated, character.Appearance, db) ?? SavedKit.Copy(generated);
            return appearances.Create(character.RecordId, WithSavedLimbs(worn, character, db), null, headgearHair) ?? rolled;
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
    /// Stage the Ashlands swarm or the road fight. Only the road fight rolls the tornado and Beak Thing ambush.
    /// </summary>
    void StageBattle(Simulation.Population.PopulationData data, Data.Gameplay.AnimationLengths lengths, Data.Gameplay.AnimationLibrary library)
    {
        var composition = _titleComposition!;
        bool screenshot = host.WorldOptions.Screenshot is not null;
        bool seasonal = ChristmasTreeSite.HasValue;
        var ambush = !seasonal && TitleAmbush.Rolls(screenshot) ? composition.Stage(TitleBattle.DisplayScale) : (TitleStage?)null;

        TitleBattle = TitleBattle.Create(data, host.Scene.GroundAt, composition.Fights, lengths, library, ambush, host.CharacterRigs, seasonal);
        if (TitleBattle is not null) TitleBattle.Tornado.Enabled = !screenshot && !seasonal;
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
        TitleBattle?.Fill(list, host.Config.ChristmasMask);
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

            // The scene's own opened building or none: the game left for the title may have left the squad's open.
            objects.InteriorView = _titleActors?.InteriorView ?? EmptyInteriorView;
            _appliedInteriorView = true;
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
        bool heroLook = TitleComposition.IsDefaultSpot;
        float fill = !heroLook
            ? 0
            : Math.Clamp(clock.SunDirection(hour).Y / MathF.Max(clock.SunDirection(DefaultMorningHour).Y, 1e-3f), 0, 1);
        fill = fill * fill * (3 - 2 * fill);

        // WorldFrame applies the scheduled sky, fog and cloud drift after this setup.
        sky.Weather = SkyWeather.Default;
        sky.SkyColourMultiplierInput = null;
        sky.CloudDensityInput = null;
        sky.FogInput = null;
        sky.CloudCoverage = _spotWeather is null ? TitleClouds : null;
        sky.CloudWind = TitleComposition.CloudWind(host.Camera);
        sky.PlanetTurn = heroLook ? TitleComposition.MoonTurn(host.Camera) : Quaternion.Identity;
        sky.PlanetFill = TitlePlanetFill * fill;
        if (fogVolumes is not null) fogVolumes.HidePlaced = heroLook || TitleComposition.IsInteriorSpot;
        if (characters is not null) characters.Fill = TitleFill * fill;
        if (heroLook) host.Scene.Clock = clock with { SunTurn = TitleComposition.SunTurn(clock, hour, host.Camera) };
    }

    /// <summary>
    /// Draws the title's world at <paramref name="width"/> by <paramref name="height"/> under the title's sky (clear morning light by default, or
    /// the active spot's custom hour and weather), then sets the sky, clock, surfaces and passes back.
    /// </summary>
    internal void DrawTitleWorld(int width, int height)
    {
        EnsureTitleScene();
        if (_titleComposition is null) return;

        double seconds = host.RealTime.Elapsed.TotalSeconds;
        using var pass = UseTitleWeather(seconds);

        var sky = host.Gpu.Sky;
        var (weather, coverage, clock, wind) = (sky.Weather, sky.CloudCoverage, host.Scene.Clock, sky.CloudWind);
        var (skyTint, cloudDensity, fogInput) = (sky.SkyColourMultiplierInput, sky.CloudDensityInput, sky.FogInput);
        float hour = host.Transitions.PresentationHour ?? TitleHour;
        ApplyTitleAtmosphere(sky, host.Gpu.Characters, host.Gpu.FogVolumes, hour);

        var shafts = host.Gpu.Post?.Options;
        var (air, strength, balance) = shafts is null ? (0f, 0f, Vector3.One) : (shafts.ShaftAir, shafts.ShaftStrength, shafts.Balance);
        if (shafts is not null && TitleComposition.IsDefaultSpot)
            (shafts.ShaftAir, shafts.ShaftStrength, shafts.Balance) = (TitleShaftAir, 1, TitleBalance);

        if (host.Gpu.Foliage is { } foliage && host.WorldOptions.Screenshot is null) foliage.SwaySeconds = seconds;
        try
        {
            WorldFrame.Draw(host.Gpu, host.Scene, host.Camera, host.Render, width, height, hour, (float)seconds / 600f, host.WorldOptions.FogDistance);
        }
        finally
        {
            (sky.Weather, sky.CloudCoverage, host.Scene.Clock, sky.PlanetFill, sky.CloudWind, sky.PlanetTurn) =
                (weather, coverage, clock, 0, wind, Quaternion.Identity);
            (sky.SkyColourMultiplierInput, sky.CloudDensityInput, sky.FogInput) = (skyTint, cloudDensity, fogInput);
            if (shafts is not null) (shafts.ShaftAir, shafts.ShaftStrength, shafts.Balance) = (air, strength, balance);
            if (host.Gpu.FogVolumes is { } restoreFog) restoreFog.HidePlaced = false;
            if (host.Gpu.Characters is { } unlit) unlit.Fill = default;
        }
    }

    /// <summary>
    /// Saves the gameplay weather and particle area for the duration of a title draw on either backend.
    /// </summary>
    internal readonly record struct WeatherPass(WorldGpu Gpu, WorldWeather? Schedule, ParticleRenderer? Particles, float Density,
        bool Enabled, WeatherAreas? Areas, int Colour) : IDisposable
    {
        /// <summary>
        /// Restore the gameplay renderer and the area its forced effects were last bound to.
        /// </summary>
        public void Dispose()
        {
            (Gpu.Weather, Gpu.Particles, Gpu.ParticleDensity, Gpu.WeatherParticles) = (Schedule, Particles, Density, Enabled);
            (Gpu.WeatherAreas, Gpu.ParticleAreaColour) = (Areas, Colour);
        }
    }

    /// <summary>
    /// Stage the title's weather and separate particle scene without gameplay's map placers.
    /// </summary>
    internal WeatherPass UseTitleWeather(double seconds)
    {
        PrepareTitleDust(seconds);
        StartTwisters();
        ThrowBlockSparks();

        var gpu = host.Gpu;
        var pass = new WeatherPass(gpu, gpu.Weather, gpu.Particles, gpu.ParticleDensity, gpu.WeatherParticles, gpu.WeatherAreas, gpu.ParticleAreaColour);
        gpu.Weather = _spotWeather;
        gpu.Particles = _titleParticles;
        gpu.ParticleDensity = _spotWeather is null ? 0.3f : 1f;
        gpu.WeatherParticles = !TitleComposition.IsInteriorSpot;

        return pass;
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
            _titleParticles.UseWeatherCuts();
            _titleParticles.World.GroundHeight = host.Scene.GroundAt;
            _titleParticles.PrepareBursts("kenshi_sparks");
            _titleDust = _titleParticles.Library.FindSystem("kenshi_weather_dust1") is null ? [] :
                [new(new EffectRecord("Title dust", EffectType.Camera, "kenshi_weather_dust1", true, false, 1,
                    0, 0, Vector3.One, 0, false, 4000, 0, 0, 0, 0), 1, 0, 0)];
        }

        if (_titleParticles is not { } dust || _spotWeather is not null) return;

        dust.SetRegionWeathers([]);
        if (TitleComposition.IsInteriorSpot)
        {
            dust.SetWeather(WeatherEffectInput.None);
            return;
        }

        var left = -Vector3.Normalize(Vector3.Cross(host.Camera.Forward, Vector3.UnitY));
        float gust = 0.5f + 0.5f * MathF.Sin((float)(seconds % 120) * MathF.Tau / 24);
        var wind = new Vector2(left.X, left.Z) * (35 + 20 * gust);
        var windDirection = ParticleEnvironment.UnitDirection(wind);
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

        ResetSpot(code);
        if (TitleVisible) ApplyTitleCamera();
    }

    /// <summary>
    /// Release the previous scene's actors and staging before the new camera is applied.
    /// </summary>
    void ResetSpot(string code)
    {
        TitleComposition.Spot = code;
        DropStaging();
    }

    /// <summary>
    /// Disposes the title's fight and drops the actors, weather, looks and composition staged for the spot.
    /// </summary>
    void DropStaging()
    {
        TitleBattle?.Dispose();
        TitleBattle = null;
        _titleActors = null;
        _spotWeather = null;
        _titleAppearances = [];
        _titleComposition = null;
    }

    /// <summary>
    /// Disposes the title's dust and fight and drops the composition and looks.
    /// </summary>
    internal void DisposeTitleScene()
    {
        _titleParticles?.Dispose();
        _titleParticles = null;
        DropStaging();
        _savedCharacterLoaded = false;
        _savedAppearance = null;
        _savedBuild = null;
    }
}