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
    /// The title's hour: 0.75 h after sunrise.
    /// </summary>
    internal float TitleHour => host.Scene.Clock.Sunrise + 0.75f;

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

        if (host.ActiveCharacters is { } characters)
        {
            var list = new CharacterDrawList();
            FillTitleCharacters(list);
            _titleAppearances = [.. list.Items.Select(c => c.Appearance)];
            foreach (var appearance in _titleAppearances) characters.Prefetch(appearance);
        }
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
        if (host.ActiveObjects is { } objects && objects.Staged != title.Staged) objects.Staged = title.Staged;
        TitleComposition.Place(host.Camera);
    }

    /// <summary>
    /// Gives the gameplay its lens, character source, ruins and staged ridge back when the title closes.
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
        if (host.ActiveObjects is { } things && _titleComposition is { } staged && things.Staged == staged.Staged) things.Staged = null;
    }

    /// <summary>
    /// Draws the title's world at <paramref name="width"/> by <paramref name="height"/> under the title's sky (clear with a few clouds, the sun to
    /// the right, no placed fog, warm fill, its own dust), then sets the sky, clock and passes back.
    /// </summary>
    internal void DrawTitleWorld(int width, int height)
    {
        EnsureTitleScene();
        if (_titleComposition is not { } title) return;

        double seconds = host.RealTime.Elapsed.TotalSeconds;
        var titleParticles = PrepareTitleParticles(seconds);

        // Clear sky with a few clouds whatever the region's weather, no placed fog volumes, the sun turned into the right of the view, the moons lit
        // full face so they read by day, and thicker morning air so the hill the sun peeks over casts rays through it.
        var sky = host.Gpu.Sky;
        var (weather, coverage, regions, clock, wind) = (sky.Weather, sky.CloudCoverage, host.Gpu.Weather, host.Scene.Clock, sky.CloudWind);
        var (skyTint, cloudDensity, fogInput) = (sky.SkyColourMultiplierInput, sky.CloudDensityInput, sky.FogInput);
        float hour = host.Transitions.PresentationHour ?? TitleHour;
        // Fade the staged fill with the sun, reaching zero at the horizon.
        float fill = Math.Clamp(clock.SunDirection(hour).Y / MathF.Max(clock.SunDirection(TitleHour).Y, 1e-3f), 0, 1);
        fill = fill * fill * (3 - 2 * fill);
        sky.Weather = SkyWeather.Default;
        sky.SkyColourMultiplierInput = null;
        sky.CloudDensityInput = null;
        sky.FogInput = null;
        sky.CloudCoverage = TitleClouds;
        sky.CloudWind = TitleComposition.CloudWind(host.Camera);
        sky.PlanetTurn = TitleComposition.MoonTurn(host.Camera);
        sky.PlanetFill = TitlePlanetFill * fill;
        if (host.Gpu.FogVolumes is { } placedFog) placedFog.HidePlaced = true;
        if (host.Gpu.Characters is { } lit) lit.Fill = TitleFill * fill;
        var shafts = host.Gpu.Post?.Options;
        var (air, strength, balance) = shafts is null ? (0f, 0f, Vector3.One) : (shafts.ShaftAir, shafts.ShaftStrength, shafts.Balance);
        if (shafts is not null) (shafts.ShaftAir, shafts.ShaftStrength, shafts.Balance) = (TitleShaftAir, 1, TitleBalance);
        host.Gpu.Weather = null;
        host.Scene.Clock = clock with { SunTurn = TitleComposition.SunTurn(clock, hour, host.Camera) };
        // A separate particle scene keeps the menu's dust out of gameplay and excludes the map's effect placers.
        var worldParticles = host.Gpu.Particles;
        float density = host.Gpu.ParticleDensity;
        bool weatherParticles = host.Gpu.WeatherParticles;
        host.Gpu.Particles = titleParticles;
        host.Gpu.ParticleDensity = 0.3f;
        host.Gpu.WeatherParticles = true;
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

        TitleComposition.Spot = code;
        TitleBattle?.Dispose();
        TitleBattle = null;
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
        _titleAppearances = [];
        _titleComposition = null;
        _savedCharacterLoaded = false;
        _savedAppearance = null;
        _savedBuild = null;
    }
}