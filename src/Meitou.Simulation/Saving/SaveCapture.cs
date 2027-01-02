using System.Numerics;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Trading;
using SquadMemoryData = Meitou.Simulation.Dialogue.SquadMemoryData;
using FreshMember = (Meitou.Simulation.CharacterCold Cold, System.Numerics.Vector3 Position, float Yaw, Meitou.Simulation.CharacterId Id, bool Leader);

namespace Meitou.Simulation.Saving;

/// <summary>
/// Settings of <see cref="SaveCapture.Capture"/>.
/// </summary>
public sealed class SaveCaptureOptions
{
    /// <summary>
    /// The data files in load order, for the CAMERA <c>mods</c> list.
    /// </summary>
    public IReadOnlyList<string> DataFiles { get; init; } = LoadOrder.BaseFiles;

    /// <summary>
    /// The placed towns of the level data, in order. A new save (no loaded one to carry on) writes a default state for each; without them it has no
    /// town states.
    /// </summary>
    public IReadOnlyList<TownPlacement>? Placements { get; init; }

    /// <summary>
    /// Supplies the stats and medical state of a character when it has none from a loaded save (the host's body systems). Null results fall back to
    /// the saved ones, then to defaults.
    /// </summary>
    public Func<CharacterId, (CharacterStats? Stats, MedicalState? Medical)>? Bodies { get; init; }

    /// <summary>
    /// Seeds the random serials of new handles.
    /// </summary>
    public ulong Seed { get; init; }

    /// <summary>
    /// The level data: the zone files of the visited zones a loaded save has none of are made from it (<see cref="ZoneSave"/>), and a new save's town
    /// states take their level state's handle. Null: no zone files are made and new towns get new handles.
    /// </summary>
    public WorldLevelData? Levels { get; init; }

    /// <summary>
    /// The strategy camera's view, written into CAMERA <c>pos</c> / <c>rot</c> / <c>zoom</c> (docs/formats/camera.md "Saved camera"). Null: the
    /// record keeps what it had.
    /// </summary>
    public SavedView? View { get; init; }

    /// <summary>
    /// Told, once the capture has written every character, the handle each character in the world was saved under (the key of Meitou-only state kept
    /// beside the save, such as the weapon blood: docs/game/blood-decals.md "On weapons and gear").
    /// </summary>
    public Action<IReadOnlyDictionary<CharacterId, Hand>>? HandlesWritten { get; init; }

    /// <summary>
    /// Where the host draws a ground item dropped in play (<see cref="Items.GroundItem.Dropped"/>), by its id: the original saves a dropped item's
    /// placed pose (docs/game/carry-loot.md "Dropped item placement"). Null, or a null answer (an item not drawn): its simulation pose is written.
    /// </summary>
    public Func<int, (Vector3 Position, Quaternion Rotation)?>? GroundPoses { get; init; }
}

/// <summary>
/// A strategy-camera view: the pivot on the ground, yaw (0 looks along -Z), pitch (radians below the horizon) and boom length.
/// </summary>
public readonly record struct SavedView(Vector3 Pivot, float Yaw, float Pitch, float Distance);

/// <summary>
/// Turns a <see cref="World"/> into a <see cref="SaveGame"/> (docs/simulation.md "Saves"). With the <see cref="LoadedSave"/> the world was loaded
/// from, the save it came from is copied and the parts the world models are written over it: clock, money, the factions' relations and prosperity,
/// the player's platoons and their characters (position, facing, stats, medical state, new recruits, removals), the selection, the save's NPC
/// platoons (stand-in positions; the characters of those that were in the world) and the population's own town and roaming squads in the world as new
/// platoons; everything else is carried through unchanged. Without one a new save is made from the game data: all factions with their relations, the
/// player's platoons and the population's squads, a default state per placed town, and empty weather, research and decals. Either way every visited
/// zone gets a zone file (<see cref="ZoneSave"/>).
/// </summary>
public static partial class SaveCapture
{
    #region Capture

    /// <summary>
    /// The save a capture starts from: a copy of the loaded save, or a new one made from the data (all factions with the data's relations, a default
    /// state per placed town). It holds nothing of the world, and costs tens of milliseconds, so a host makes it ahead on a worker and hands it to
    /// <see cref="Capture"/> (which changes it: one use). For a new game, <see cref="UpdateFactions"/> refreshes every faction's live trust, rank,
    /// relations and war flags at capture time.
    /// </summary>
    public static SaveBuilder PrepareBase(PopulationData data, LoadedSave? loaded = null, SaveCaptureOptions? options = null) =>
        PrepareBase(data, loaded, options, visitedZones: null, captureOnly: false);

    /// <summary>
    /// <see cref="PrepareBase(PopulationData, LoadedSave?, SaveCaptureOptions?)"/>, optionally pre-populating zone files for
    /// <paramref name="visitedZones"/> on the calling worker so the capture tick does not have to build them from level data. The host's
    /// worker can omit clan state rebuilt from the world, while the public builder keeps a complete copy.
    /// </summary>
    internal static SaveBuilder PrepareBase(PopulationData data, LoadedSave? loaded, SaveCaptureOptions? options,
        IReadOnlyCollection<ZoneCoordinate>? visitedZones, bool captureOnly = true)
    {
        ArgumentNullException.ThrowIfNull(data);
        options ??= new SaveCaptureOptions();
        SaveBuilder builder;
        if (loaded is not null)
        {
            builder = new SaveBuilder(CloneWithClanPlatoons(loaded.Source, captureOnly), options.Seed);

            // The towns the level editor placed since the load.
            if (options.Placements is { } placements)
                AddFreshTowns(builder, data, SaveImport.TownsLacking(builder.Game, placements), options.Levels);
        }
        else
        {
            builder = new SaveBuilder(options.Seed);
            AddFreshFactions(builder, data);
            AddFreshTowns(builder, data, options);
            builder.AddEmptyWorldState();
        }

        if (visitedZones is { Count: > 0 } && options.Levels is not null)
            ZoneSave.WriteVisited(builder.Game, visitedZones, data, options.Levels);

        return builder;
    }

    /// <summary>
    /// A copy of the loaded save with its clans' platoons among the others, where the capture finds them as it finds the player's
    /// (<see cref="ClanSave.Finish"/> files them out again).
    /// </summary>
    static SaveGame CloneWithClanPlatoons(SaveGame source, bool captureOnly)
    {
        var copy = captureOnly ? source.CloneForCapture() : source.Clone();
        copy.AdoptClanPlatoons();
        return copy;
    }

    /// <summary>
    /// Captures a world at a tick boundary and updates the derived file fields, ready for callers that consume the save immediately.
    /// </summary>
    public static SaveGame Capture(World world, PopulationData data, SaveClock clock, LoadedSave? loaded = null, SaveCaptureOptions? options = null,
        SaveBuilder? prepared = null)
    {
        var game = CaptureState(world, data, clock, loaded, options, prepared);
        game.UpdateDerived();
        return game;
    }

    /// <summary>
    /// Captures the world's state at a tick boundary. The writer must call <see cref="SaveGame.UpdateDerived"/> before writing the detached save.
    /// <paramref name="prepared"/> is a <see cref="PrepareBase"/> made with the same <paramref name="loaded"/>, or null to make the base here.
    /// </summary>
    public static SaveGame CaptureState(World world, PopulationData data, SaveClock clock, LoadedSave? loaded, SaveCaptureOptions? options,
        SaveBuilder? prepared) => BeginState(world, data, clock, loaded, options, prepared).Finish();

    /// <summary>
    /// The first part of <see cref="CaptureState"/>: everything that reads the world is done here, on the tick thread at a tick boundary, except
    /// what <see cref="PendingCapture"/> froze for its <see cref="PendingCapture.Finish"/>, which a worker may run while the world ticks on
    /// (docs/simulation.md "Saves"). The arguments are those of <see cref="CaptureState"/>.
    /// </summary>
    public static PendingCapture BeginState(World world, PopulationData data, SaveClock clock, LoadedSave? loaded, SaveCaptureOptions? options,
        SaveBuilder? prepared)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(data);
        options ??= new SaveCaptureOptions();

        // A squad made in the last tick is in the world with everyone, and one removed in it is gone, whichever state a writer below reads.
        world.Characters.Settle();

        // The item on the mouse is not saved: it goes back into its window first (docs/game/ui-screens.md section 6 "Holding an item").
        world.ReturnHeldItem();

        // Any town still mid-spawn across ticks finishes before save capture reads buildings, fixtures, slots or squads.
        world.Systems.OfType<PopulationSystem>().FirstOrDefault()?.FlushPartialSpawns(world);

        // From here to the next tick (the mods' save data included) no lasting id is given: one given now would miss the ids file written below.
        world.LastingIds.HoldForSave();

        var builder = prepared ?? PrepareBase(data, loaded, options);
        var game = builder.Game;
        VariableSave.Strip(game);
        world.BeginWorkerBurst();
        try
        {
            var pass = s_memoryPass = new MemoryPass
            {
                SavedCharacter = world.Saved is { } saved ? saved.CharacterOf : null,
                Deferred = world.Settings.Server is not null && options.Bodies is null ? new DeferredCharacterFields() : null,
            };
            SavedKit.OwnerNotes = pass.Owners;
            SavedKit.Factions = data.Factions;

            WriteCamera(game, world, data, clock, options);
            var factionsPopulation = world.Systems.OfType<PopulationSystem>().FirstOrDefault();
            WriteFactionsAndTowns(builder, world, data, loaded, factionsPopulation);
            var (outposts, buildings, campItems, campCages) = WriteBuildings(builder, world, data, options);
            TownNestSave.Write(builder, world, data, buildings);
            pass.TownHands = TownHands(game, data, outposts);
            pass.TownOutposts = t => ClanOutpostKeys.InstanceOf(world, data, t);
            var races = new Dictionary<string, RaceData?>(StringComparer.Ordinal);
            var written = WritePlayerSquads(builder, world, data, loaded, options, clock, buildings, races);
            WriteSelection(game, world, written);
            WriteUniques(game, world, data, written);

            // The NPC platoons: the save's as they are now, and the population's own squads in the world as new platoons
            // (docs/simulation.md "Saves").
            var fresh = WriteNpcPlatoons(builder, world, data, loaded, options, clock, buildings, races);

            // The war states name the campaign platoons by the handles they were just written with.
            WriteWars(game, world, data, loaded, fresh, outposts);

            // The wild: the nests made so far in the town list the original's way, and the wild squads in the world as new platoons of their nest
            // or sector.
            WriteWild(builder, world, data, options, clock, buildings, races, campItems, campCages);
            WriteNestTowns(factionsPopulation);

            options.HandlesWritten?.Invoke(pass.Handles);
            game.LastingIds = world.LastingIds.Write(game, pass.ColdHandles);
            game.TerrainPatches = world.Terrain.Write();
            game.DeadEnds = world.DeadEnds.Write();
            game.MapPatches = world.Maps.Write();
            if (world.MapFeatures.Write() is { } features) game.LevelEditorFiles["features.dat"] = features;
            if (world.FogVolumes.Write() is { } fog) game.LevelEditorFiles["fogfeatures.dat"] = fog;
            game.LootRecovery = SaveLootRecovery.Write(world.LootRecovery.Write());
            HouseMarketSave.Capture(world, data, game);

            // Last: what the rest of the capture reads of the world is frozen here, so a worker may finish it while the world ticks on.
            return new PendingCapture(game, world, data, pass);
        }
        finally
        {
            // A step that throws must not leave this thread's capture context to a later save or item write.
            ClearCaptureContext();
            world.EndWorkerBurst();
        }
    }

    /// <summary>
    /// Drops the capture's thread-static context: the memory pass and the item writes' owner notes and factions.
    /// </summary>
    static void ClearCaptureContext()
    {
        s_memoryPass = null;
        SavedKit.OwnerNotes = null;
        SavedKit.Factions = null;
    }

    /// <summary>
    /// The camera's view, the clock, money, mods, the squad AI settings, the maps read, the dialogue line uses and the saved camera position.
    /// </summary>
    static void WriteCamera(SaveGame game, World world, PopulationData data, SaveClock clock, SaveCaptureOptions options)
    {
        var camera = game.Camera;
        camera.Day = clock.Day;
        camera.Hour = clock.Hour;
        camera.Minute = clock.Minute;
        camera.PlayerMoney = (int)Math.Clamp(world.Player.Money, int.MinValue, int.MaxValue);
        camera.Version = SaveGame.GameVersion;
        camera.SetMods(options.DataFiles);
        if (data.PlayerFaction >= 0) camera.PlayerFactionName = world.Player.FactionName ?? data.FactionRecord(data.PlayerFaction).Name;
        if (world.Player.FactionTag is { Length: > 0 } factionTag)
            camera.Record.Strings[SaveLoader.FactionTagKey] = factionTag;
        else
            camera.Record.Strings.Remove(SaveLoader.FactionTagKey);
        if (world.Player.FactionColour is { Length: > 0 } factionColour)
            camera.Record.Strings[SaveLoader.FactionColourKey] = factionColour;
        else
            camera.Record.Strings.Remove(SaveLoader.FactionColourKey);
        SquadAiKeys.Write(camera.Record, world.Player.SquadAi);
        camera.Record.Ints[SquadAiKeys.FormationKey] = SquadAiKeys.FormationOf(world, world.Player.Faction, data.Factions);
        camera.Record.Bools["bl"] = world.Player.BanditsLoot;
        if (world.Player.Seat.Faction.MapsRead is { Count: > 0 } mapsRead)
            camera.Record.Strings[SaveLoader.MapsReadKey] = string.Join('|', mapsRead);
        else
            camera.Record.Strings.Remove(SaveLoader.MapsReadKey);
        if (world.Player.Seat.Faction.DismantleStash.HasNotice)
            camera.Record.Strings[SaveLoader.DismantleStashKey] = world.Player.Seat.Faction.DismantleStash.EncodeJson();
        else
            camera.Record.Strings.Remove(SaveLoader.DismantleStashKey);
        BedSave.Write(camera.Record, world);
        LineUseSave.Write(camera.Record, world, data.Dialogue);
        camera.Record.Strings[SaveLoader.SeedKey] = world.Seed.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (options.View is { } view)
        {
            // FUN_1406b0740: the pivot's position and orientation, the camera's local z, alt and the tracked object; Meitou's camera follows nobody.
            (camera.Rotation, camera.Zoom) = KenshiCamera.ToSaved(view.Yaw, view.Pitch, view.Distance);
            camera.Position = view.Pivot;
            camera.Record.Floats["alt"] = 0;
            camera.Tracking = Hand.Null;
        }
    }

    /// <summary>
    /// The factions' state and the towns' knowledge, pools, artifacts, replacements, levels and market factors.
    /// </summary>
    static void WriteFactionsAndTowns(SaveBuilder builder, World world, PopulationData data, LoadedSave? loaded, PopulationSystem? population)
    {
        var game = builder.Game;
        if (loaded is not null) AddMissingFactions(builder, data, world, population);
        UpdateFactions(game, data, loaded, world, population);
        WriteKnownFactions(game, data, world.Player);
        WriteTownKnowledge(builder, data, world.Player);
        if (population is { } pools)
        {
            WriteTownPools(game, data, pools);
            WriteTownArtifacts(game, data, world, pools);
        }

        WriteTownReplacements(game, data, population);
        population?.WriteTownLevels(game);
        world.SystemOf<TradeSystem>()?.Market(world).WriteFactors(game);
    }

    /// <summary>
    /// The buildings and their zones: the zone files, the locks, the research, the player's outposts, the machines and the ground items. Returns the
    /// outposts' handles, the building states and the items a camp laid.
    /// </summary>
    static (IReadOnlyDictionary<int, Hand> Outposts, Dictionary<string, FcsRecord> Buildings,
        List<(SaveItem Item, int Camp)> CampItems, List<(FcsRecord State, int Camp)> CampCages) WriteBuildings(SaveBuilder builder, World world,
        PopulationData data, SaveCaptureOptions options)
    {
        var game = builder.Game;

        var buildings = WriteFixtures(game, world, data, options.Levels);
        ResearchSave.Write(game.Research, world.Research, data.Db);

        // Refresh the index with the states of the buildings first written now (job targets name them by handle).
        IReadOnlyDictionary<int, Hand> outposts;
        if (data.PlayerFaction >= 0)
            outposts = BuildingSave.Write(game, world, data.FactionRecord(data.PlayerFaction).Id, options.Seed, data.Db, buildings);
        else
        {
            HeldSave.BuildingStates(game, buildings);
            outposts = new Dictionary<int, Hand>();
        }

        MachineSave.Write(game, world);

        // Before the machines and furniture inventories, which write into the entries it makes.
        world.Interiors.Write(game, world, data, buildings, options.Seed);
        var campCages = world.Interiors.WriteCampCages(game, world, data, buildings, options.Seed);
        TownMachineSave.Write(game, world);
        FurnitureInventorySave.Write(game, world, data.Db, buildings);
        FurnitureInventorySave.WriteLeft(game, world, data, buildings);
        RuinSave.Write(game, world, data, buildings);
        if (world.Systems.OfType<Production.ProductionSystem>().FirstOrDefault() is { } production)
            RockMachineSave.Write(game.Camera.Record, world, production, outposts);
        world.Systems.OfType<Combat.CombatSystem>().FirstOrDefault()?.WriteTurretShots(world, buildings);
        var placed = PlacedItemSave.Write(game, world, buildings, options.GroundPoses);
        var campItems = GroundItemSave.Write(game, world, data.Items, options.GroundPoses, placed);

        return (outposts, buildings, campItems, campCages);
    }

    /// <summary>
    /// Creates the zone files of the zones visited since load before the locks, the player's buildings and the home handles write into them.
    /// </summary>
    static Dictionary<string, FcsRecord> WriteFixtures(SaveGame game, World world, PopulationData data, WorldLevelData? levels)
    {
        ZoneSave.WriteVisited(game, world, data, levels);
        var buildings = HeldSave.BuildingStates(game);

        WriteLocks(game, world, buildings, levels);
        world.Fixtures.WriteLeftCages(buildings);
        world.Fixtures.WriteResets(buildings);
        world.Fixtures.WriteEndedRebuilds(data, buildings);
        world.Fixtures.WriteResidents(data, buildings);
        world.Fixtures.WriteOwners(data, buildings);
        world.Fixtures.WriteCustomNames(buildings);

        return buildings;
    }

    /// <summary>
    /// The NPC platoons: the loaded roaming platoons, the save's own, and the population's fresh ones. Returns the fresh ones by world platoon id.
    /// </summary>
    static Dictionary<int, SavePlatoon> WriteNpcPlatoons(SaveBuilder builder, World world, PopulationData data, LoadedSave? loaded,
        SaveCaptureOptions options, SaveClock clock, IReadOnlyDictionary<string, FcsRecord> buildings, Dictionary<string, RaceData?> races)
    {
        if (loaded is not null) WriteRoaming(builder, world, loaded);
        WriteSavedNpcs(builder, world, data, options, clock, buildings, races);
        var fresh = WriteFreshNpcs(builder, world, data, options, clock, buildings, races, loaded);
        WriteMarks(builder.Game, world, loaded, fresh);
        WriteOwnedHomes(builder.Game);
        return fresh;
    }

    /// <summary>
    /// Every platoon with a home building has it in its owned list, as every one the original writes has (docs/formats/save.md "NPC platoons"): the
    /// original's load does not add it, and without it the residents do not use their home's furniture. Platoons made by Meitou have none yet, here
    /// or from an older Meitou save.
    /// </summary>
    static void WriteOwnedHomes(SaveGame game)
    {
        foreach (var platoon in game.Platoons)
        {
            var home = Hand.Read(platoon.Record, "homebuilding");
            if (home.Type == (int)FcsRecordType.Building && !Owns(platoon.Record, home)) WriteOwned(platoon.Record, home, home);
        }
    }

    /// <summary>
    /// On every platoon the save holds: a code mod's marks (<see cref="ModPlatoonSave"/>) and the PLATOON bool <c>campaign</c>, set while a
    /// campaign holds it, as the original's saver sets it for a platoon its faction's war manager has (<c>FUN_140372ef0</c>); the original's load
    /// (<c>FUN_1407f85f0</c>) files such a platoon as a kept one without its keep test (<c>FUN_1407ec570</c>: persistent, or held by a campaign
    /// not ended), which its war manager could not answer yet.
    /// </summary>
    static void WriteMarks(SaveGame game, World world, LoadedSave? loaded, Dictionary<int, SavePlatoon> fresh)
    {
        foreach (var (id, platoon) in WrittenPlatoons(game, world, loaded, fresh))
        {
            if (world.Platoons.Find(id) is not { } p) continue;

            ModPlatoonSave.Write(platoon.Record, p);
            platoon.Record.Bools["campaign"] = p.Campaign is not null;
            if (p.RaidReinforcement) platoon.Record.Floats[RaidRetirement.ReleaseKey] = (float)p.RaidReleaseHour;
            else platoon.Record.Floats.Remove(RaidRetirement.ReleaseKey);
        }
    }

    /// <summary>
    /// The war states, which name the campaign platoons by the handles they were just written with.
    /// </summary>
    static void WriteWars(SaveGame game, World world, PopulationData data, LoadedSave? loaded, Dictionary<int, SavePlatoon> fresh,
        IReadOnlyDictionary<int, Hand> outposts)
    {
        if (world.Systems.OfType<PopulationSystem>().FirstOrDefault() is { } wars)
            WarSave.Write(game, world, data, wars, PlatoonHands(game, world, loaded, fresh), outposts);
    }

    /// <summary>
    /// The wild squads and the nests of the population, as new platoons and town states.
    /// </summary>
    static void WriteWild(SaveBuilder builder, World world, PopulationData data, SaveCaptureOptions options, SaveClock clock,
        IReadOnlyDictionary<string, FcsRecord> buildings, Dictionary<string, RaceData?> races, List<(SaveItem Item, int Camp)> campItems,
        List<(FcsRecord State, int Camp)> campCages)
    {
        if (world.Systems.OfType<PopulationSystem>().FirstOrDefault() is not { } population) return;

        var nests = WriteNests(builder, world, data, population, options.Seed);
        GroundItemSave.WritePersist(builder.Game, data, campItems, nests);
        foreach (var (state, camp) in campCages)
        {
            var town = camp >= 0
                ? nests.GetValueOrDefault(camp, Hand.Null)
                : s_memoryPass?.TownHands?.Invoke(CampaignTown.OfSite(NestBuildings.TownCamp(camp))) ?? Hand.Null;
            town.Write(state, "town");
        }

        WriteWildNpcs(builder, world, data, population, nests, options, clock, buildings, races);
    }

    #endregion

    #region Squad memory

    /// <summary>
    /// The platoon's mission town (Meitou key: the TOWN id of the site its package took it to), read back as <see cref="Platoon.Target"/>.
    /// </summary>
    public const string MissionTownKey = "meitou mission town";

    /// <summary>
    /// Marks a platoon that roamed when it was saved (Meitou key, a bool, absent on a town's own platoon): the load makes it a roaming one
    /// again whatever package it ran (<see cref="SaveLoader.Travels"/>), since the package a loaded platoon runs, a bar's while it is stopped
    /// in a town, says nothing of where it belongs.
    /// </summary>
    public const string RoamsKey = "meitou roams";

    /// <summary>
    /// What a capture collects for the squads' memories: the handle every character written got, and the platoon records to put each squad's memory
    /// on once all are written.
    /// </summary>
    internal sealed class MemoryPass
    {
        /// <summary>
        /// The server writer's character fields, or null when writing the fields in place.
        /// </summary>
        public DeferredCharacterFields? Deferred { get; init; }

        /// <summary>
        /// The independent batches from the platoon workers. Keep each batch intact to avoid copying its arrays during the tick.
        /// </summary>
        List<DeferredCharacterFields>? _batches;

        /// <summary>
        /// The handle each character written got.
        /// </summary>
        public readonly Dictionary<CharacterId, Hand> Handles = [];
        /// <summary>
        /// <see cref="WarriorSpiritOf"/> of the character records met so far: a squad's characters repeat a few records.
        /// </summary>
        public readonly Dictionary<string, float> WarriorSpirits = new(StringComparer.Ordinal);
        /// <summary>
        /// The platoon records to put a squad's memory on, with the memory (null: none).
        /// </summary>
        public readonly List<(FcsRecord Record, SquadMemoryData? Data)> Targets = [];
        /// <summary>
        /// The carry links to write once every character has a handle: a state record and the carried or carrying partner.
        /// </summary>
        public readonly List<(FcsRecord State, Hand Character, CharacterId Partner)> Carries = [];
        /// <summary>
        /// The slaves' owner handles to write once every character has a handle: a state record and the owner character.
        /// </summary>
        public readonly List<(FcsRecord State, CharacterId Owner)> Slavers = [];
        /// <summary>
        /// The platoon records whose slave list is written once every character has a handle, with the squad id their slaves obey
        /// (<see cref="CharacterCold.SlaveMaster"/>).
        /// </summary>
        public readonly List<(FcsRecord Record, int Squad)> SlaveLists = [];
        /// <summary>
        /// The slaves (state 1) written, with the squad each obeys.
        /// </summary>
        public readonly List<(int Master, CharacterCold Slave)> Slaves = [];
        /// <summary>
        /// The slaves written whose owner faction is a clan, with the owner character (none: unknown): the original's files cannot name either,
        /// so the clans' sidecar keeps them (<see cref="ClanCaptureExtras.SlaveOwners"/>).
        /// </summary>
        public readonly List<(CharacterCold Slave, CharacterId Owner)> ClanSlaves = [];
        /// <summary>
        /// The characters written that hold per-clan dialogue locks (<see cref="CharacterCold.ClanDialogueLocks"/>), which the clans' sidecar keeps
        /// (<see cref="ClanCaptureExtras.DialogueLocks"/>).
        /// </summary>
        public readonly List<CharacterCold> ClanDialogueLocks = [];
        /// <summary>
        /// The handle each character written got, by its cold state (a stored member has no id).
        /// </summary>
        public readonly Dictionary<CharacterCold, Hand> ColdHandles = new(ReferenceEqualityComparer.Instance);
        /// <summary>
        /// The kept carry links of characters whose squad left the world carrying (<see cref="CharacterCold.CarryRelink"/>): a state record and the
        /// partner's cold state.
        /// </summary>
        public readonly List<(FcsRecord State, Hand Character, CharacterCold Partner)> KeptCarries = [];
        /// <summary>
        /// The saved carry links not yet relinked (<see cref="SavedCharacterLink.CarryPartner"/>): written back only while the partner still exists
        /// in the save.
        /// </summary>
        public readonly List<(FcsRecord State, Hand Character, Hand Partner)> PendingCarries = [];
        /// <summary>
        /// The orders whose target character's handle is written once every character has one: the AI record, the key prefix and the target.
        /// </summary>
        public readonly List<(FcsRecord Record, string Prefix, CharacterId Target)> OrderTargets = [];
        /// <summary>
        /// The jobs on a character (Staying close, Bodyguard) and the contracts' mission targets whose target's handle is written once every
        /// character has one, so a character new to this save is named too (#447); one not saved keeps the handle the record was written with.
        /// </summary>
        public readonly List<(FcsRecord Record, string Prefix, CharacterId Target)> JobTargets = [];
        /// <summary>
        /// The saved items whose <c>ownedby</c> names a character, with their stolen marks.
        /// </summary>
        public readonly List<(SaveItem Item, StolenMark Mark)> Owners = [];
        /// <summary>
        /// The handle a town of the world is written with (a placed town's as the save has it, a player town's as just written); null until the
        /// buildings are written.
        /// </summary>
        public Func<CampaignTown, Hand>? TownHands { get; set; }
        /// <summary>
        /// The instance id a clan's outpost is written with beside its null handle (<see cref="ClanOutpostKeys"/>); null for any other town, and until
        /// the buildings are written.
        /// </summary>
        public Func<CampaignTown, string?>? TownOutposts { get; set; }
        /// <summary>
        /// The character of the world a handle of the loaded save names (<see cref="SavedPopulation.CharacterOf"/>); null when none does.
        /// </summary>
        public Func<Hand, CharacterId?>? SavedCharacter { get; init; }
        /// <summary>
        /// The platoon records whose squad is in a nest, with the nest's wild site: their <c>currenttown</c> is written once the nests are.
        /// </summary>
        public readonly List<(FcsRecord Record, int Site)> NestTowns = [];
        /// <summary>
        /// Every squad's memory as <see cref="Dialogue.SquadMemory.Snapshots"/> gave it when the first squad's was asked (null until then): a capture
        /// changes no memory, so one pass over it serves every squad (<see cref="SnapshotOf"/>).
        /// </summary>
        public Dictionary<int, SquadMemoryData>? Memories { get; set; }

        /// <summary>
        /// Creates a worker-local pass sharing read-only lookups (<see cref="TownHands"/>, <see cref="TownOutposts"/>, <see cref="SavedCharacter"/>,
        /// <see cref="Memories"/>) with <paramref name="parent"/> so independent platoons can write concurrently and merge in deterministic order.
        /// </summary>
        public static MemoryPass CreateWorker(MemoryPass parent) => new()
        {
            TownHands = parent.TownHands,
            TownOutposts = parent.TownOutposts,
            SavedCharacter = parent.SavedCharacter,
            Memories = parent.Memories,
            Deferred = parent.Deferred is null ? null : new DeferredCharacterFields(),
        };

        /// <summary>
        /// Appends everything collected in <paramref name="local"/> into this pass, preserving job order.
        /// </summary>
        public void MergeFrom(MemoryPass local)
        {
            foreach (var (id, hand) in local.Handles) Handles[id] = hand;
            foreach (var (cold, hand) in local.ColdHandles) ColdHandles[cold] = hand;
            if (local.Targets.Count > 0) Targets.AddRange(local.Targets);
            if (local.Carries.Count > 0) Carries.AddRange(local.Carries);
            if (local.Slavers.Count > 0) Slavers.AddRange(local.Slavers);
            if (local.SlaveLists.Count > 0) SlaveLists.AddRange(local.SlaveLists);
            if (local.Slaves.Count > 0) Slaves.AddRange(local.Slaves);
            if (local.ClanSlaves.Count > 0) ClanSlaves.AddRange(local.ClanSlaves);
            if (local.ClanDialogueLocks.Count > 0) ClanDialogueLocks.AddRange(local.ClanDialogueLocks);
            if (local.KeptCarries.Count > 0) KeptCarries.AddRange(local.KeptCarries);
            if (local.PendingCarries.Count > 0) PendingCarries.AddRange(local.PendingCarries);
            if (local.OrderTargets.Count > 0) OrderTargets.AddRange(local.OrderTargets);
            if (local.JobTargets.Count > 0) JobTargets.AddRange(local.JobTargets);
            if (local.Owners.Count > 0) Owners.AddRange(local.Owners);
            if (local.NestTowns.Count > 0) NestTowns.AddRange(local.NestTowns);
            if (local.Deferred is { } fields) (_batches ??= []).Add(fields);
        }

        /// <summary>
        /// Expands the server's frozen fields before the writer links item owners and finishes the clan saves.
        /// </summary>
        public void FinishCharacterFields()
        {
            Deferred?.Finish();
            if (_batches is null) return;

            foreach (var batch in _batches) batch.Finish();
            _batches.Clear();
        }
    }

    /// <summary>
    /// Runs independent per-platoon save jobs in parallel on <paramref name="world"/>'s workers (or serially when there is at most one job or a
    /// custom <see cref="SaveCaptureOptions.Bodies"/> callback is set), isolating thread-static capture state per batch and merging results back in
    /// exact job order.
    /// </summary>
    static void RunPlatoonJobs<TJob>(World world, PopulationData data, SaveCaptureOptions options, Dictionary<string, RaceData?> races,
        IReadOnlyList<TJob> jobs, Action<TJob, Dictionary<string, RaceData?>> run)
    {
        if (jobs.Count == 0) return;

        if (jobs.Count == 1 || options.Bodies is not null || s_memoryPass is not { } parentPass)
        {
            for (int i = 0; i < jobs.Count; i++) run(jobs[i], races);
            return;
        }

        // Pre-populate read-only squad memory snapshots once before workers read them.
        if (parentPass.Memories is null && MemoryOf(world) is { } memory) parentPass.Memories = memory.Snapshots();

        // Amortize the pass and race cache across consecutive platoons, leaving multiple batches per worker for uneven squad sizes.
        int batches = Math.Max(1, world.Settings.Threads) * 8;
        int size = Math.Clamp(jobs.Count / batches, 1, 8);
        var locals = new MemoryPass[(jobs.Count + size - 1) / size];
        world.ParallelFor(locals.Length, RunBatch);

        foreach (var local in locals) parentPass.MergeFrom(local);

        void RunBatch(int i)
        {
            var prevPass = s_memoryPass;
            var prevOwners = SavedKit.OwnerNotes;
            var prevFactions = SavedKit.Factions;
            var local = MemoryPass.CreateWorker(parentPass);
            locals[i] = local;
            s_memoryPass = local;
            SavedKit.OwnerNotes = local.Owners;
            SavedKit.Factions = data.Factions;
            try
            {
                var cache = new Dictionary<string, RaceData?>(StringComparer.Ordinal);
                int end = Math.Min(jobs.Count, (i + 1) * size);
                for (int j = i * size; j < end; j++) run(jobs[j], cache);
            }
            finally
            {
                s_memoryPass = prevPass;
                SavedKit.OwnerNotes = prevOwners;
                SavedKit.Factions = prevFactions;
            }
        }
    }

    /// <summary>
    /// Writes a squad's town and arrival hour on its platoon record (<see cref="CurrentTownSave"/>); a nest's handle waits for the nests
    /// (<see cref="WriteNestTowns"/>). A record written without a blackboard keeps what it holds.
    /// </summary>
    static void WriteCurrentTown(FcsRecord record, Ai.Blackboard? board)
    {
        if (board is not null) WriteCurrentTown(record, Ai.TownStay.Of(board));
    }

    /// <summary>
    /// Writes a stay's town and arrival hour, and the town its squad's bar package goes to under <see cref="AiSave.MissionTownKey"/> (a record of a
    /// squad without one keeps what it holds).
    /// </summary>
    static void WriteCurrentTown(FcsRecord record, Ai.TownStay stay)
    {
        WriteCurrentTown(record, stay.Town, stay.Since);
        if (stay.Mission is { } site && s_memoryPass?.TownHands is { } hands) hands(CampaignTown.OfSite(site)).Write(record, AiSave.MissionTownKey);
    }

    /// <summary>
    /// Writes the town a squad is in and its arrival hour on its platoon record (see the overload above).
    /// </summary>
    static void WriteCurrentTown(FcsRecord record, CampaignTown town, double since)
    {
        if (s_memoryPass is not { TownHands: { } hands } pass) return;

        CurrentTownSave.Write(record, town, since, hands, pass.TownOutposts);
        if (town.Nest > 0) pass.NestTowns.Add((record, town.Nest - 1));
    }

    /// <summary>
    /// Writes the nest handle of each platoon whose squad is in a nest, now that the nests have theirs (<c>FUN_1402688d0</c> finds a nest as the
    /// squad's town, <c>FUN_14026c2d0</c> writes its handle): the null handle for one the save does not hold.
    /// </summary>
    static void WriteNestTowns(PopulationSystem? population)
    {
        if (s_memoryPass is not { } pass) return;

        foreach (var (record, site) in pass.NestTowns)
        {
            var hand = population is not null && population.NestSaveId(site, out var id) ? id.Handle : Hand.Null;
            CurrentTownSave.WriteNest(record, hand);
        }
    }

    /// <summary>
    /// The handle each town of the world is saved with: a placed town's from the save's town list, a player town's from
    /// <paramref name="outposts"/>; the null handle for one with none.
    /// </summary>
    static Func<CampaignTown, Hand> TownHands(SaveGame game, PopulationData data, IReadOnlyDictionary<int, Hand> outposts)
    {
        var placed = new Dictionary<string, Hand>(StringComparer.Ordinal);
        foreach (var t in game.Towns)
            if (!t.IsNest && t.Instance.Length > 0 && !t.Handle.IsNull) placed.TryAdd(t.Instance, t.Handle);

        return t => t.Site >= 0
            ? t.Site < data.Sites.Count ? placed.GetValueOrDefault(data.Sites[t.Site].InstanceId, Hand.Null) : Hand.Null
            : outposts.GetValueOrDefault(t.PlayerTown, Hand.Null);
    }

    /// <summary>
    /// The capture running on this thread (null: none).
    /// </summary>
    [ThreadStatic] static MemoryPass? s_memoryPass;

    /// <summary>
    /// The squads' memories of the world's dialogue system; null without one.
    /// </summary>
    static Dialogue.SquadMemory? MemoryOf(World world) => world.SystemOf<Dialogue.DialogueSystem>()?.Memory;

    /// <summary>
    /// A squad's memory as the capture writes it (<see cref="Dialogue.SquadMemory.Snapshot"/>; null: none, or no memory): taken from the capture's
    /// one pass over the memory (<see cref="MemoryPass.Memories"/>), else asked of the memory.
    /// </summary>
    static SquadMemoryData? SnapshotOf(World world, int squad)
    {
        if (squad < 0 || MemoryOf(world) is not { } memory) return null;
        if (s_memoryPass is not { } pass) return memory.Snapshot(squad);

        pass.Memories ??= memory.Snapshots();
        return pass.Memories.GetValueOrDefault(squad);
    }

    /// <summary>
    /// Puts a squad's memory (null: none, which clears the record's) on a platoon record once the capture has written every
    /// character (<see cref="MemorySave"/>).
    /// </summary>
    static void NoteMemory(FcsRecord record, SquadMemoryData? data) => s_memoryPass?.Targets.Add((record, data?.Copy()));

    /// <summary>
    /// Marks a platoon record for its slave list (<see cref="SlaveListSave"/>): the slaves that obey <paramref name="squad"/> (-1: none known, the
    /// record keeps the list it has).
    /// </summary>
    static void NoteSlaves(FcsRecord record, int squad)
    {
        if (squad >= 0) s_memoryPass?.SlaveLists.Add((record, squad));
    }

    #endregion

    #region Factions and towns

    /// <summary>
    /// The instance of a camp's town state in Meitou saves written before nests were saved the original's way (wild site and TOWN record): still
    /// read, and still updated in a save that has one, never written new (camps are now their nest's state, <see cref="WriteNests"/>).
    /// </summary>
    internal const string CampInstancePrefix = "meitou-nest:";

    /// <summary>
    /// Adds every faction of the data to a new save, each with its relation table (none for the player's), rank and global trust.
    /// </summary>
    static void AddFreshFactions(SaveBuilder builder, PopulationData data)
    {
        for (int a = 0; a < data.Factions.Count; a++) AddFaction(builder, data, a, 1000);
    }

    /// <summary>
    /// Adds to a loaded save each faction of the data it lacks, as a new save has it (<see cref="AddFaction"/>): one a mod enabled since the save
    /// was made adds. Without its GAMESTATE_FACTION the faction's own relations were never written and went back to its FACTION values at every
    /// load, while the other factions' tables kept their side (docs/formats/save.md "Faction trust, war flags, bed rent and turrets").
    /// </summary>
    static void AddMissingFactions(SaveBuilder builder, PopulationData data, World world, PopulationSystem? population)
    {
        var saved = builder.Game.Factions.Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
        for (int a = 0; a < data.Factions.Count; a++)
        {
            if (saved.Contains(data.FactionRecord(a).Id)) continue;

            float prosperity = population is null ? 1000 : (float)population.ProsperityOf(world, a);
            AddFaction(builder, data, a, prosperity);
        }
    }

    /// <summary>
    /// Adds faction <paramref name="a"/> with its live relation table and war flags (none for the player's), rank and global trust.
    /// </summary>
    static void AddFaction(SaveBuilder builder, PopulationData data, int a, float prosperity)
    {
        var f = data.FactionRecord(a);
        bool player = a == data.PlayerFaction;
        var table = new List<SaveRelation>();
        if (!player)
        {
            for (int b = 0; b < data.Factions.Count; b++)
            {
                table.Add(new SaveRelation(data.FactionRecord(b).Id, data.Relations.Get(a, b), 0, 0, data.Relations.AtWar(a, b)));
            }
        }

        var added = builder.AddFaction(f.Id, f.Name, player, prosperity, table, rank: data.Relations.Rank(a));
        added.GlobalTrust = data.Relations.GlobalTrust(a);
    }

    /// <summary>
    /// Adds the towns of the capture's placements to a new save, with the handles of their level states.
    /// </summary>
    static void AddFreshTowns(SaveBuilder builder, PopulationData data, SaveCaptureOptions options)
    {
        if (options.Placements is null) return;

        AddFreshTowns(builder, data, options.Placements, options.Levels);
    }

    /// <summary>
    /// Adds a fresh state of each town of <paramref name="placements"/> to the builder's save, with the handle of its level state in
    /// <paramref name="levels"/> (a new save's towns, and those an imported save lacks).
    /// </summary>
    internal static void AddFreshTowns(SaveBuilder builder, PopulationData data, IEnumerable<TownPlacement> placements, WorldLevelData? levels)
    {
        foreach (var p in placements)
        {
            if (data.Db.Find(p.TownId) is not { Type: FcsRecordType.Town } record) continue;

            var town = TownData.From(record);

            // The level state's handle, as the original keeps it (docs/formats/save.md "Object handles"): the buildings' and platoons' town handles
            // name it.
            builder.AddTown("Town state " + record.Name, p.InstanceId, town.Faction ?? "", isNest: false,
                WorldLayout.ZoneOf(p.Position.X, p.Position.Z), hand: levels?.TownHandle(p.StateId));
        }
    }

    /// <summary>
    /// Writes what the player knows of each placed town into its state, by instance id. Flags are only added: the world never forgets a town.
    /// </summary>
    static void WriteTownKnowledge(SaveBuilder builder, PopulationData data, PlayerState player)
    {
        var game = builder.Game;
        var known = player.Towns;
        var byInstance = new Dictionary<string, TownKnowledge>(StringComparer.Ordinal);
        for (int i = 0; i < known.Length && i < data.Sites.Count; i++)
        {
            if (known[i] != 0 && data.Sites[i].InstanceId.Length > 0) byInstance[data.Sites[i].InstanceId] = known[i];
        }

        foreach (var camp in player.Camps)
        {
            string key = CampInstancePrefix + camp.Site.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + camp.TownId;
            byInstance[key] = camp.Known;
        }

        foreach (var town in game.Towns)
        {
            if (!byInstance.TryGetValue(town.Instance, out var flags)) continue;

            if ((flags & TownKnowledge.Discovered) != 0) town.Record.Bools["discovered"] = true;
            if ((flags & TownKnowledge.Explored) != 0) town.Record.Bools["explored"] = true;
            town.Record.Bools["recently discovered"] = (flags & TownKnowledge.Recent) != 0;
        }
    }

    /// <summary>
    /// The towns' pools (<c>pop</c>, <c>popd</c>, <c>pop2</c>, <c>popd2</c>, <c>started</c>, <c>ded</c>, <c>tod</c>) into their states, for each town
    /// made or loaded with pools.
    /// </summary>
    static void WriteTownPools(SaveGame game, PopulationData data, PopulationSystem population)
    {
        var sites = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var s in data.Sites)
        {
            if (s.InstanceId.Length > 0) sites.TryAdd(s.InstanceId, s.Index);
        }

        foreach (var town in game.Towns)
        {
            if (!town.IsNest && sites.TryGetValue(town.Instance, out int site) && population.PoolsOf(site) is { } pools)
            {
                pools.Write(town.Record);
                town.Record.Bools["started"] = pools.Started;
            }
        }
    }

    /// <summary>
    /// Each placed town's artifacts still to be given out into its state (docs/game/economy.md "Artifacts").
    /// </summary>
    static void WriteTownArtifacts(SaveGame game, PopulationData data, World world, PopulationSystem population)
    {
        var sites = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var s in data.Sites)
        {
            if (s.InstanceId.Length > 0) sites.TryAdd(s.InstanceId, s.Index);
        }

        foreach (var town in game.Towns)
        {
            if (!town.IsNest && sites.TryGetValue(town.Instance, out int site))
                PopulationSystem.WriteArtifacts(town.Record, population.ArtifactsOf(world, site));
        }
    }

    /// <summary>
    /// Each placed town's <c>replacementTown</c> (the TOWN in its place, "" none) and, while replaced, its <c>faction</c>, into its state; a town
    /// whose new residents are still to be made gets <see cref="PopulationSystem.OverridePendingKey"/> when
    /// <see cref="PopulationSystem.OverrideSaved"/> (dropped once they are), a town a code mod lets guests into its flag
    /// (<see cref="GuestResidents.Write"/>), one a code mod claims its claim and owner (<see cref="TownClaims"/>), one with cleared camps those
    /// (<see cref="TownCamps"/>), and one whose buildings the zone files name as its faction has them <see cref="Locks.FixtureRegistry.SwapsKey"/>.
    /// </summary>
    static void WriteTownReplacements(SaveGame game, PopulationData data, PopulationSystem? population)
    {
        var sites = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var s in data.Sites)
        {
            if (s.InstanceId.Length > 0) sites.TryAdd(s.InstanceId, s.Index);
        }

        foreach (var town in game.Towns)
        {
            if (town.IsNest || !sites.TryGetValue(town.Instance, out int site)) continue;

            if (population?.OverrideSaved(site) == true) town.Record.Bools[PopulationSystem.OverridePendingKey] = true;
            else town.Record.Bools.Remove(PopulationSystem.OverridePendingKey);
            data.Guests.Write(site, town.Record);
            var place = data.Sites[site];
            var replacement = place.Replacement;
            bool claimed = TownClaims.Write(town.Record, place.Held);
            if (claimed || replacement is not null && place.Town.Faction is not null) town.FactionId = TownClaims.SavedFaction(data, place);
            TownCamps.Write(town.Record, place.ClearedCamps);
            if (place.HasOwnSwaps) town.Record.Bools[Locks.FixtureRegistry.SwapsKey] = true;
            if (replacement is null && !town.Record.Strings.ContainsKey("replacementTown")) continue;

            town.Record.Strings["replacementTown"] = replacement?.Id ?? place.UnknownReplacement ?? "";
        }
    }

    /// <summary>
    /// Writes the factions' prosperity and platoon counters back into the save, and their global trust, rank, relations and war flags: for a loaded
    /// save only the values the world changed since loading, and for a new game (<paramref name="loaded"/> is null) the live values (a base built
    /// ahead by <see cref="PrepareBase"/> may hold stale ones).
    /// </summary>
    static void UpdateFactions(SaveGame game, PopulationData data, LoadedSave? loaded, World world, PopulationSystem? population)
    {
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < data.Factions.Count; i++) index[data.FactionRecord(i).Id] = i;

        foreach (var f in game.Factions)
        {
            if (loaded?.FactionOf(f.Id) is { } state)
            {
                f.Prosperity = state.Prosperity;
                f.PlatoonCounter = Math.Max(f.PlatoonCounter, state.PlatoonCounter);
            }

            if (!index.TryGetValue(f.Id, out int a)) continue;

            // The population's running prosperity (it started at the loaded value or the cap).
            if (population is not null) f.Prosperity = (float)population.ProsperityOf(world, a);
            if (loaded is not null && loaded.RelationBaseline.Length != index.Count * index.Count) continue;

            if (loaded is null || a < loaded.TrustBaseline.Length && data.Relations.GlobalTrust(a) != loaded.TrustBaseline[a])
                f.GlobalTrust = data.Relations.GlobalTrust(a);

            if (f.IsPlayer) continue;

            if (loaded is null || a < loaded.RankBaseline.Length && data.Relations.Rank(a) != loaded.RankBaseline[a])
                f.Rank = data.Relations.Rank(a);
            UpdateRelations(f, data, loaded, index, a);
        }
    }

    /// <summary>
    /// Writes a faction's live relations and war flags into <paramref name="f"/>: for a loaded save only values the world changed since loading
    /// (untouched values stay as the save had them, and missing factions are added only once changed); for a new game (<paramref name="loaded"/> is
    /// null) every live relation and war flag.
    /// </summary>
    static void UpdateRelations(SaveFaction f, PopulationData data, LoadedSave? loaded, Dictionary<string, int> index, int a)
    {
        var table = f.Relations;
        var updated = new List<SaveRelation>(table.Count);
        bool changed = false;
        foreach (var r in table)
        {
            float value = r.Relation;
            bool war = r.War;
            if (index.TryGetValue(r.FactionId, out int b))
            {
                if (RelationChanged(data, loaded, index.Count, a, b)) value = data.Relations.Get(a, b);
                if (WarChanged(data, loaded, index.Count, a, b)) war = data.Relations.AtWar(a, b);
            }

            changed |= value != r.Relation || war != r.War;
            updated.Add(r with { Relation = value, War = war });
        }

        changed |= AddChangedMissing(updated, data, loaded, index.Count, a);
        if (changed) f.SetRelations(updated);
    }

    /// <summary>
    /// Appends to <paramref name="table"/> an entry for every faction it lacks whose relation or war state with faction <paramref name="a"/> should
    /// be written (any changed since loading, or every faction in a new game). Returns whether it added one.
    /// </summary>
    static bool AddChangedMissing(List<SaveRelation> table, PopulationData data, LoadedSave? loaded, int count, int a)
    {
        var present = table.Select(r => r.FactionId).ToHashSet(StringComparer.Ordinal);
        bool added = false;
        for (int b = 0; b < count; b++)
        {
            string id = data.FactionRecord(b).Id;
            if (present.Contains(id) || !RelationChanged(data, loaded, count, a, b) && !WarChanged(data, loaded, count, a, b)) continue;

            table.Add(new SaveRelation(id, data.Relations.Get(a, b), 0, 0, data.Relations.AtWar(a, b)));
            present.Add(id);
            added = true;
        }

        return added;
    }

    /// <summary>
    /// Whether faction <paramref name="a"/>'s live relation to <paramref name="b"/> should be written (always for a new game, else when changed
    /// since loading).
    /// </summary>
    static bool RelationChanged(PopulationData data, LoadedSave? loaded, int count, int a, int b) =>
        loaded is null || data.Relations.Get(a, b) != loaded.RelationBaseline[a * count + b];

    /// <summary>
    /// Whether faction <paramref name="a"/>'s live war state with <paramref name="b"/> should be written (always for a new game, else when changed
    /// since loading and the loaded save has war baselines).
    /// </summary>
    static bool WarChanged(PopulationData data, LoadedSave? loaded, int count, int a, int b) =>
        loaded is null
        || loaded.WarBaseline.Length == loaded.RelationBaseline.Length && data.Relations.AtWar(a, b) != loaded.WarBaseline[a * count + b];

    /// <summary>
    /// The player faction's <c>known</c> list (on the record a load reads it from, <see cref="SaveGame.PlayerFaction"/>): the factions met, in
    /// faction order, after the ids the game data does not have (kept, as their faction states are). Clans met are not written: the original's save
    /// knows only the game data's factions.
    /// </summary>
    static void WriteKnownFactions(SaveGame game, PopulationData data, PlayerState player)
    {
        if (game.PlayerFaction is not { } mine) return;

        var met = player.KnownFactions.Where(data.Relations.Contains).Order().Select(f => data.Factions[f].Id);
        mine.Known = [.. mine.Known.Where(id => data.FactionIndex(id) < 0), .. met];
    }

    #endregion

    #region Player platoons and characters

    /// <summary>
    /// One human faction's platoons in a capture: the player faction's (its platoons are the original's, in <c>quick.save</c> and <c>platoon/</c>) or
    /// a clan's (docs/formats/save.md "Clans": written the same way, then filed out of the original's files into the save's clans).
    /// </summary>
    /// <param name="Faction">The faction's number.</param>
    /// <param name="FactionId">Its faction id, the owner of the characters it writes new.</param>
    /// <param name="FactionName">The name its platoons are named after.</param>
    /// <param name="State">Its GAMESTATE_FACTION (the platoon name counter); a clan has none.</param>
    /// <param name="IsClan">Whether it is a clan.</param>
    /// <param name="Spawned">The platoon name and slot of every character made from its loaded platoons.</param>
    /// <param name="Loaded">Its loaded platoons and the squads made of them.</param>
    /// <param name="Order">Its squads in order (their <c>squad index</c>).</param>
    /// <param name="ClanIds">The faction ids of every clan, whose platoons the player's side leaves alone.</param>
    sealed record SidePlatoons(int Faction, string FactionId, string FactionName, SaveFaction? State, bool IsClan,
        HashSet<(string Platoon, int Slot)> Spawned, IReadOnlyList<LoadedPlatoon> Loaded, List<Squad> Order, HashSet<string> ClanIds)
    {
        /// <summary>
        /// Whether <paramref name="platoon"/> is one of the faction's: a clan's by its faction id, the player's when no clan's.
        /// </summary>
        public bool Owns(SavePlatoon platoon) => IsClan ? platoon.FactionId == FactionId : !ClanIds.Contains(platoon.FactionId);
    }

    /// <summary>
    /// One character to write inside a parallel player/clan platoon job, with pre-assigned serials when the character is new.
    /// </summary>
    readonly record struct PlayerMemberJob(CharacterId Id, SaveCharacter? Existing, int PortraitSerial, int HandleSerial, bool IsLeader);

    /// <summary>
    /// One player or clan platoon queued for parallel member capture.
    /// </summary>
    sealed class PlayerPlatoonJob(SavePlatoon platoon, string factionId, int squadId, bool trackWritten, List<PlayerMemberJob> members)
    {
        /// <summary>
        /// The target platoon record and file.
        /// </summary>
        public SavePlatoon Platoon { get; } = platoon;
        /// <summary>
        /// The owning faction id for new characters.
        /// </summary>
        public string FactionId { get; } = factionId;
        /// <summary>
        /// The squad id for slave-list recording.
        /// </summary>
        public int SquadId { get; } = squadId;
        /// <summary>
        /// Whether written characters are recorded in <see cref="Written"/> for player selection and uniques.
        /// </summary>
        public bool TrackWritten { get; } = trackWritten;
        /// <summary>
        /// Members to write in squad order.
        /// </summary>
        public List<PlayerMemberJob> Members { get; } = members;
        /// <summary>
        /// Written character handles in squad order (populated when <see cref="TrackWritten"/> is true).
        /// </summary>
        public SaveCharacter[]? Written { get; set; }
    }

    /// <summary>
    /// The player's squads in order, then any other squad holding characters of a loaded platoon, each as its platoon (the loaded one, else a new
    /// one) with its characters; the loaded characters and squads gone since are removed. Each clan's squads follow the same way
    /// (<see cref="PrepareSide"/>), then all player and clan platoons capture their members in parallel. Returns the player's characters written by
    /// id; a clan's are written into platoons that <see cref="ClanSave.Finish"/> files out of the original's files.
    /// </summary>
    static Dictionary<CharacterId, SaveCharacter> WritePlayerSquads(
        SaveBuilder builder, World world, PopulationData data, LoadedSave? loaded, SaveCaptureOptions options, SaveClock clock,
        IReadOnlyDictionary<string, FcsRecord> buildings, Dictionary<string, RaceData?> races)
    {
        var game = builder.Game;
        var written = new Dictionary<CharacterId, SaveCharacter>();
        string playerFactionId = data.PlayerFaction >= 0 ? data.FactionRecord(data.PlayerFaction).Id : FactionData.PlayerId;
        string playerFactionName = world.Player.FactionName ?? (data.PlayerFaction >= 0 ? data.FactionRecord(data.PlayerFaction).Name : "Nameless");
        var playerState = game.Factions.FirstOrDefault(f => f.Id == playerFactionId);
        var clanIds = ClanSave.ClanIds(data);
        var player = new SidePlatoons(world.Player.Faction, playerFactionId, playerFactionName, playerState,
            false, loaded?.SpawnedSlots ?? [], loaded?.PlayerPlatoons ?? [], SquadManagement.PlayerSquads(world), clanIds);

        // Every platoon added or removed from here on goes through the sides' writers, which keep the name index in step.
        var names = new PlatoonNames(game);
        var jobs = new List<PlayerPlatoonJob>();
        var squads = new SideSquads(world);
        PrepareSide(builder, world, data, player, names, squads, trackWritten: true, jobs);
        game.Camera.Squads = SquadManagement.LedSquads(world).Count;
        game.Camera.Members = SquadManagement.FactionHeads(world);

        var clans = world.Players.Factions.Where(f => data.Relations.IsClan(f.Index)).ToList();
        var parts = new ClanParts(world, loaded, clans);
        foreach (var clan in clans)
        {
            var side = ClanSide(data, parts, clan, clanIds);
            PrepareSide(builder, world, data, side, names, squads, trackWritten: false, jobs);
        }

        RunPlatoonJobs(world, data, options, races, jobs, (job, workerRaces) =>
        {
            var inOrder = new SaveCharacter[job.Members.Count];
            for (int i = 0; i < job.Members.Count; i++)
            {
                var m = job.Members[i];
                inOrder[i] = WriteCharacter(builder, world, data, options, clock, buildings, workerRaces, job.Platoon, m.Existing, m.Id,
                    job.FactionId, m.IsLeader, orders: true, m.PortraitSerial, m.HandleSerial);
            }

            // The loader makes the squad's members in the file's order, so the file follows the squad's (a reorder on the squads screen).
            SaveBuilder.OrderCharacters(job.Platoon, inOrder);

            // The platoon's `imprisoned` is set only when it unloads (FUN_1407ef4b0), which these squads do not: the record keeps the save's value.
            SetCharCount(job.Platoon);
            NoteSlaves(job.Platoon.Record, job.SquadId);
            if (job.TrackWritten) job.Written = inOrder;
        });

        foreach (var job in jobs)
        {
            if (job.Written is not { } tracked) continue;

            for (int i = 0; i < job.Members.Count; i++) written[job.Members[i].Id] = tracked[i];
        }

        return written;
    }

    /// <summary>
    /// The platoons of a clan in a capture: named after the clan (as renamed), with none of the player faction's state, and only its own
    /// loaded platoons and spawned slots (passing every clan's would copy other clans' squads into this one and drop their original slots).
    /// <paramref name="clanIds"/> is <see cref="ClanSave.ClanIds"/>.
    /// </summary>
    static SidePlatoons ClanSide(PopulationData data, ClanParts parts, PlayerFaction clan, HashSet<string> clanIds)
    {
        var record = data.Relations.Record(clan.Index);
        var platoons = parts.Platoons[record.Id].ToArray();
        var spawned = new HashSet<(string Platoon, int Slot)>();
        foreach (var loaded in platoons) spawned.UnionWith(parts.Spawned[loaded.Platoon.Name]);

        return new SidePlatoons(clan.Index, record.Id, clan.FactionName ?? record.Name, null, true, spawned, platoons,
            parts.Squads.GetValueOrDefault(clan.Index) ?? [], clanIds);
    }

    /// <summary>
    /// What the clans' sides are made of (<see cref="ClanSide"/>), each list sorted out by clan once for all of them.
    /// </summary>
    sealed class ClanParts
    {
        /// <summary>
        /// The loaded clan platoons by faction id.
        /// </summary>
        internal ILookup<string, LoadedPlatoon> Platoons { get; }
        /// <summary>
        /// The platoon name and slot of every character made from a loaded clan platoon, by platoon name.
        /// </summary>
        internal ILookup<string, (string Platoon, int Slot)> Spawned { get; }
        /// <summary>
        /// The squads of each clan still there, in order (<see cref="SquadManagement.PlayerSquads(World, PlayerFaction)"/>), by faction number.
        /// </summary>
        internal Dictionary<int, List<Squad>> Squads { get; }

        /// <summary>
        /// Sorts out the parts of <paramref name="clans"/>.
        /// </summary>
        internal ClanParts(World world, LoadedSave? loaded, List<PlayerFaction> clans)
        {
            Platoons = (loaded?.ClanPlatoons ?? []).ToLookup(lp => lp.Platoon.FactionId, StringComparer.Ordinal);
            Spawned = (loaded?.ClanSpawnedSlots ?? []).ToLookup(s => s.Platoon, StringComparer.Ordinal);
            Squads = clans.Where(c => c.Exists).ToDictionary(c => c.Index, _ => new List<Squad>());
            SquadManagement.SortOut(world, Squads);
        }
    }

    /// <summary>
    /// Prepares the platoons of one human faction (<paramref name="side"/>) serially on the tick thread: creates/removes platoons in
    /// <c>quick.save</c>, removes gone characters, pre-assigns serials for new characters, and appends one <see cref="PlayerPlatoonJob"/> per platoon.
    /// </summary>
    static void PrepareSide(SaveBuilder builder, World world, PopulationData data, SidePlatoons side, PlatoonNames names, SideSquads squads,
        bool trackWritten, List<PlayerPlatoonJob> jobs)
    {
        var table = world.Characters;
        var seen = new HashSet<(string Platoon, int Slot)>();

        // The faction's squads in order (their `squad index`), then any other squad holding characters of a loaded platoon (a prisoner or slave kept
        // in it).
        var order = side.Order;
        var kept = new HashSet<string>(StringComparer.Ordinal);
        var others = side.IsClan ? squads.Of(side.Faction, side.Loaded.Select(lp => lp.Platoon.Name)) : squads.All;
        foreach (var squad in order.Concat(others.Where(s => !order.Contains(s))))
        {
            // A member of a loaded player platoon is written whoever owns it (a prisoner or slave kept in the squad is not the player's but is in the
            // file). An NPC of a saved NPC platoon now in a squad of its own (a slave handed over or bought free) stays in that platoon's file
            // (WriteSavedMembers): written here it came back as the player's (#619).
            int index = order.IndexOf(squad);

            // A player's squad is written even when empty: the original keeps empty squads (the squads screen removes them).
            if (index < 0 && !HoldsSideMember(squad, table, side, data.Relations)) continue;

            var alive = SideMembers(squad, table, side, data.Relations);

            var platoon = PlayerPlatoon(builder, world, squad, alive, index, kept, side, names);
            var members = new List<PlayerMemberJob>(alive.Count);
            foreach (var id in alive)
            {
                var cold = table.Cold(id.Slot)!;
                SaveCharacter? sc = null;
                if (cold.Save is { } link && link.PlatoonName == platoon.Name)
                {
                    sc = platoon.Characters.FirstOrDefault(c => c.Handle.I == link.Slot);
                    seen.Add((link.PlatoonName, link.Slot));
                }

                int portraitSerial = sc is null ? builder.Serial() : 0;
                int handleSerial = sc is null ? builder.Serial() : 0;
                members.Add(new PlayerMemberJob(id, sc, portraitSerial, handleSerial, squad.Leader == id));
            }

            jobs.Add(new PlayerPlatoonJob(platoon, side.FactionId, squad.Id, trackWritten, members));
        }

        DropGone(builder, names, side, seen);
        DropDeleted(builder, world, names, side, kept);
    }

    /// <summary>
    /// Whether any member of <paramref name="squad"/> is alive and belongs in the faction's files (<see cref="InSideFile"/>): the test that
    /// keeps a squad of other factions from costing a list.
    /// </summary>
    static bool HoldsSideMember(Squad squad, CharacterTable table, SidePlatoons side, FactionRelations relations)
    {
        foreach (var member in squad.Members)
            if (table.IsAlive(member) && InSideFile(table.Cold(member.Slot)!, side, relations)) return true;

        return false;
    }

    /// <summary>
    /// The members of <paramref name="squad"/> that are alive and belong in the faction's files (<see cref="InSideFile"/>), in the squad's order.
    /// </summary>
    static List<CharacterId> SideMembers(Squad squad, CharacterTable table, SidePlatoons side, FactionRelations relations)
    {
        var alive = new List<CharacterId>(squad.Members.Count);
        foreach (var member in squad.Members)
            if (table.IsAlive(member) && InSideFile(table.Cold(member.Slot)!, side, relations)) alive.Add(member);

        return alive;
    }

    /// <summary>
    /// Whether a character belongs in a faction's platoon files: a character of the faction (a player character, for the player's), or one made from a
    /// slot of a loaded platoon of it (<see cref="SidePlatoons.Spawned"/>). A clan's characters are never the player's: they are player characters
    /// too (<see cref="CharacterCold.IsPlayer"/> means "of a human faction"), and written as the player's they would come back as its.
    /// </summary>
    static bool InSideFile(CharacterCold cold, SidePlatoons side, FactionRelations relations)
    {
        bool made = cold.Save is { } link && side.Spawned.Contains((link.PlatoonName, link.Slot));
        if (side.IsClan) return cold.IsPlayer && cold.Faction == side.Faction || !cold.IsPlayer && made;

        // A founder of a clan is made from a player platoon's slot too, and belongs to the clan's file now.
        return !relations.IsClan(cold.Faction) && (cold.IsPlayer || made);
    }

    /// <summary>
    /// The platoon of a player-side squad: its own, by the file it was loaded from (never by its members: a character moved between squads would
    /// carry the platoon with it), else a new one; placed at its first member, its memory noted, and named as the tabs show it.
    /// </summary>
    static SavePlatoon PlayerPlatoon(SaveBuilder builder, World world, Squad squad, List<CharacterId> alive, int index, HashSet<string> kept,
        SidePlatoons side, PlatoonNames names)
    {
        var table = world.Characters;
        string? name = squad.SaveName
            ?? (index < 0 && !squad.Dead ? alive.Select(m => table.Cold(m.Slot)!.Save?.PlatoonName).FirstOrDefault(n => n is not null) : null);
        var platoon = name is null || kept.Contains(name) ? null : names.First(name, side.Owns);
        var at = alive.Count > 0 ? table.Previous[alive[0].Slot].Position : squad.Position;
        if (platoon is null)
        {
            platoon = builder.AddPlatoon(FreshName(builder, side.State, side.FactionName), side.FactionName, side.FactionId, squad.TemplateId, at);
            names.Add(platoon);
        }
        else
        {
            platoon.Position = at;
        }

        kept.Add(platoon.Name);
        NoteMemory(platoon.Record, SnapshotOf(world, squad.Id));
        AutonomySave.Write(platoon.Record, squad);
        if (squad.Autonomous) DeferContract(platoon.Record, AiSave.OfSquad(squad));
        FormationSave.Write(platoon.Record, squad);
        ModSquadSave.Write(platoon.Record, squad);
        SquadControlSave.Write(platoon.Record, world, squad);
        ShopSave.WritePlayer(platoon.Record, squad, world);
        ModTagSave.Write(platoon.Record, squad.ModTags);

        // Its town and arrival hour, as every platoon's blackboard writes them (FUN_14026c2d0): its board's while the AI runs it; a save's pair the
        // AI has not taken yet stays as read.
        if (squad.Ai is { } board) WriteCurrentTown(platoon.Record, board);
        else if (squad.SavedTown is null) WriteCurrentTown(platoon.Record, squad.StayTown, squad.StaySince);

        if (index >= 0)
        {
            // The name the tabs show is the record's name; the string id stays the file's (Observed: rename writes the record's name,
            // docs/formats/save.md).
            if (squad.Name.Length > 0) platoon.Record.Name = squad.Name;
            platoon.Record.Ints["squad index"] = index;
        }
        else if (squad.Dead)
        {
            platoon.Record.Name = SquadManagement.DeadSquadName;
        }

        return platoon;
    }

    /// <summary>
    /// Characters of a loaded platoon that the world had and now has no more (killed, left the squad): gone from the file.
    /// </summary>
    static void DropGone(SaveBuilder builder, PlatoonNames names, SidePlatoons side, HashSet<(string Platoon, int Slot)> seen)
    {
        foreach (var (platoonName, slot) in side.Spawned)
        {
            if (seen.Contains((platoonName, slot))) continue;

            var platoon = names.First(platoonName, side.Owns);
            var sc = platoon?.Characters.FirstOrDefault(c => c.Handle.I == slot);
            if (platoon is not null && sc is not null) builder.RemoveCharacter(platoon, sc);
        }
    }

    /// <summary>
    /// A loaded player squad removed since (DELETE on the squads screen): its platoon goes, as the original destroys it (FUN_1406ba9d0).
    /// </summary>
    static void DropDeleted(SaveBuilder builder, World world, PlatoonNames names, SidePlatoons side, HashSet<string> kept)
    {
        foreach (var lp in side.Loaded)
        {
            if (kept.Contains(lp.Platoon.Name)) continue;
            if (world.Squads.Find(lp.Squad.Id) is not null && !(lp.Squad.Dead && lp.Squad.Members.Count == 0)) continue;
            if (names.First(lp.Platoon.Name, side.Owns) is { } gone) RemovePlatoon(builder, names, gone);
        }
    }

    /// <summary>
    /// Removes a platoon from the save (<see cref="SaveBuilder.RemovePlatoon"/>) and from <paramref name="names"/>.
    /// </summary>
    static void RemovePlatoon(SaveBuilder builder, PlatoonNames names, SavePlatoon platoon)
    {
        builder.RemovePlatoon(platoon);
        names.Remove(platoon);
    }

    /// <summary>
    /// The next free <c>&lt;faction name&gt;_&lt;n&gt;</c> platoon name of a faction, counting its platoon counter on.
    /// </summary>
    static string FreshName(SaveBuilder builder, SaveFaction? faction, string factionName)
    {
        int n = faction?.PlatoonCounter ?? 0;
        string candidate = $"{factionName}_{n}";
        while (builder.IsPlatoonNameTaken(candidate))
        {
            n++;
            candidate = $"{factionName}_{n}";
        }

        if (faction is not null) faction.PlatoonCounter = n + 1;

        return candidate;
    }

    /// <summary>
    /// Sets the platoon's character count on the platoon and its collection records.
    /// </summary>
    static void SetCharCount(SavePlatoon platoon)
    {
        platoon.CharCount = platoon.Characters.Count;
        if (platoon.Collection is { } c) c.Ints["char count"] = platoon.Characters.Count;
        platoon.Record.Ints["char count"] = platoon.Characters.Count;
    }

    /// <summary>
    /// One character as it is in the world into its platoon file: its records (<paramref name="sc"/>), or new ones when null. Place and facing, name,
    /// leader flag, bounties, crime marks, the player's orders (<paramref name="orders"/>, the player's squads), bed or cage; stats and medical state
    /// (from the host, else the loaded ones, else defaults for a new one); a new one's look; what it carries.
    /// </summary>
    static SaveCharacter WriteCharacter(
        SaveBuilder builder, World world, PopulationData data, SaveCaptureOptions options, SaveClock clock,
        IReadOnlyDictionary<string, FcsRecord> buildings,
        Dictionary<string, RaceData?> races, SavePlatoon platoon, SaveCharacter? sc, CharacterId id, string ownerFactionId, bool isLeader, bool orders,
        int? portraitSerial = null, int? handleSerial = null)
    {
        ref readonly var hot = ref world.Characters.Previous[id.Slot];
        return WriteCharacter(
            builder, world, data, options, clock, buildings, races, platoon, sc, world.Characters.Cold(id.Slot)!, hot.Position, hot.Yaw, id,
            ownerFactionId, isLeader, orders, portraitSerial, handleSerial);
    }

    /// <summary>
    /// The same for a character as <paramref name="cold"/> standing at <paramref name="position"/> facing <paramref name="yaw"/>: one in the world
    /// (<paramref name="id"/>) or a stored one (none). When <paramref name="portraitSerial"/> and <paramref name="handleSerial"/> are supplied,
    /// new character records are created without touching <paramref name="builder"/>'s shared serial counter.
    /// </summary>
    static SaveCharacter WriteCharacter(
        SaveBuilder builder, World world, PopulationData data, SaveCaptureOptions options, SaveClock clock,
        IReadOnlyDictionary<string, FcsRecord> buildings,
        Dictionary<string, RaceData?> races, SavePlatoon platoon, SaveCharacter? sc, CharacterCold cold, Vector3 position, float yaw, CharacterId id,
        string ownerFactionId, bool isLeader, bool orders, int? portraitSerial = null, int? handleSerial = null)
    {
        // The seasonal mount belongs to the session. A save must resume on walkable ground.
        if (world.Christmas.Aboard(id)) position = world.Sleigh.LandingPoint(world, position);

        var hot = (Position: position, Yaw: yaw);
        bool isNew = sc is null;
        if (sc is null)
        {
            sc = portraitSerial is { } ps && handleSerial is { } hs
                ? builder.AddCharacter(platoon, cold.RecordId, cold.Name, ownerFactionId, hot.Position, SaveRotation.OfYaw(hot.Yaw),
                    ps, hs, isLeader: isLeader, squadMemberType: cold.Role)
                : builder.AddCharacter(platoon, cold.RecordId, cold.Name, ownerFactionId, hot.Position, SaveRotation.OfYaw(hot.Yaw),
                    isLeader: isLeader, squadMemberType: cold.Role);
        }

        // The handle's own serial is "random" in the original, and the loader rolls a character's look from it: a character with a rolled look gets
        // the look's seed as its serial, so loading a save without its items (one written before inventories were) rolls the same face, hair and
        // clothes again.
        if (isNew && cold.Appearance?.Loadout is { } loadout) sc.Handle = sc.Handle with { S = loadout.Seed };

        // Where and which way.
        sc.Position = hot.Position;
        var link = cold.Save;
        sc.Rotation = link is not null && MathF.Abs(SaveRotation.Difference(hot.Yaw, link.Yaw)) < 1e-4f ? link.Rotation : SaveRotation.OfYaw(hot.Yaw);
        if (sc.GameState is { } g) WriteGameState(g, builder, world, data, options, clock, buildings, sc, cold, id, isLeader, orders, link, isNew);

        // Body: stats and medical state, from the host, else the loaded ones, else (for a new character) defaults.
        var (stats, medical) = (id.IsNone ? null : options.Bodies?.Invoke(id)) ?? (null, null);
        stats ??= cold.Stats ?? link?.Stats;
        medical ??= cold.Medical ?? link?.Medical;
        WriteBody(sc, cold.RecordId, stats, medical, isNew, data, races, cold.SaveFields is null ? s_memoryPass?.Deferred : null);

        // The code mods' fields of the STATS record, over the game's own keys (CharacterSaveFields).
        if (sc.Stats is { } fieldsStats) CharacterSaveFields.Write(fieldsStats, cold, CharacterSaveRecord.Stats);

        if (isNew || cold.LookEdited) WriteAppearance(sc, cold, data.Db, races, replace: !isNew);

        // What it carries and wears, as it is now; items read from a save keep their records' other keys.
        if (cold.Inventory is { } inventory)
            builder.SetInventory(platoon, sc, SavedKit.FromInventory(inventory), s_memoryPass?.Deferred?.Items);
        if (!id.IsNone) s_memoryPass?.Handles[id] = sc.Handle;
        s_memoryPass?.ColdHandles[cold] = sc.Handle;
        return sc;
    }

    /// <summary>
    /// The character's GAMESTATE_CHARACTER keys: name, leader, bounties, crime marks, slave, dialogue, orders, jobs, queued orders, held state,
    /// carrying, ragdoll, portrait and age.
    /// </summary>
    static void WriteGameState(FcsRecord g, SaveBuilder builder, World world, PopulationData data, SaveCaptureOptions options, SaveClock clock,
        IReadOnlyDictionary<string, FcsRecord> buildings, SaveCharacter sc, CharacterCold cold, CharacterId id, bool isLeader, bool orders,
        SavedCharacterLink? link, bool isNew)
    {
        g.Strings["name"] = cold.Name;
        g.Bools["is leader"] = isLeader;
        BountySave.Write(g, cold.Bounties, data.Relations, clock, world.ClockTick, world.Settings.TickSeconds);
        CrimeSave.Write(g, cold);
        FormerVendorSave.Write(g, cold);
        BackLoadSave.Write(g, cold);
        FormerUniqueSave.Write(g, cold);
        StrippedGearSave.Write(g, cold);
        NpcRecoverySave.Write(g, cold);
        BarRecruitSave.Write(g, cold);
        SlaveSave.Write(g, cold, data);
        SavedKit.WriteHiddenSlots(g, cold);
        SavedKit.WriteHeadgearHair(g, cold);
        ChristmasOutfitSave.Write(g, world.Christmas, id);
        if (cold.SlaveState != 0 && Kidnap.ObedientSlave.OwnerOf(world, cold) is { } owner) s_memoryPass?.Slavers.Add((g, owner));
        if (cold.SlaveState != 0 && world.Players.IsOtherHuman(cold.SlaveOwner))
            s_memoryPass?.ClanSlaves.Add((cold, Kidnap.ObedientSlave.OwnerOf(world, cold) ?? CharacterId.None));
        if (cold is { SlaveState: 1, SlaveMaster: >= 0 }) s_memoryPass?.Slaves.Add((cold.SlaveMaster, cold));

        // The personality tag, rolled for the record when nothing has asked for it yet (the original rolls it at birth, FUN_14062b210) but not kept,
        // so the save changes no later roll. A stored character's (no id) keeps the record's.
        int? personality = id.IsNone ? null : Dialogue.Personality.Peek(world, data.Db, id, cold, data.FactionId(cold.Faction));
        DialogueSave.Write(g, cold, personality);
        if (cold.ClanDialogueLocks is { Count: > 0 }) s_memoryPass?.ClanDialogueLocks.Add(cold);
        CorpseSave.Write(g, cold, clock, world.ClockTick, world.Settings.TickSeconds);
        if (orders) Orders.Write(g, cold);
        // An NPC's job list too, while it has one (the original's records hold NPCs' 57 and 187, docs/game/ai-tasks.md "Perma-jobs").
        if ((orders || cold.Jobs.Count > 0) && sc.Ai is { } ai)
        {
            var modJobs = world.SystemOf<PlayerSystem>()?.Extensions?.JobTypes;
            PermaJobSave.Write(ai, cold, world.Buildings, buildings, site => TownLookup.FileKeyOf(world, site), who => HandOf(world, who), modJobs);
            DeferJobTargets(ai, cold, modJobs);
        }

        if (orders && sc.Ai is { } queueAi)
        {
            OrderSave.Write(queueAi, cold, world, buildings, (record, prefix, who) =>
            {
                if (s_memoryPass is { } pass) pass.OrderTargets.Add((record, prefix, who));   // the handle is written once every character has one
                else if (world.Characters.TryResolveNext(who, out int slot) && world.Characters.Cold(slot)?.Save is { } held)
                    held.Source.Handle.Write(record, prefix);
            });
        }

        // The code mods' fields, over the game's own keys of the record (CharacterSaveFields).
        if (sc.Ai is { } fieldsAi) CharacterSaveFields.Write(fieldsAi, cold, CharacterSaveRecord.Orders);

        // A new record has no held keys of the save to leave as read: a captive of a save's platoon split into one of its own (#677).
        HeldSave.Write(g, cold, isNew ? null : link, world.Fixtures, buildings);

        // Carrying or carried: the bool says which, the partner's handle is written once every character has one. A squad that left the world in a
        // carry keeps its link (FUN_1404ff410 wrote the record before the destroy unlinked it); a saved carry not yet relinked keeps its handle too.
        var partner = cold.Carrying.IsNone ? cold.CarriedBy : cold.Carrying;
        bool keptCarrier = partner.IsNone && cold.CarryRelink is not null && cold.CarryRelinkIsCarrier;
        var pending = partner.IsNone && cold.CarryRelink is null && !isNew && link is { CarryPartner.IsNull: false } ? link : null;
        g.Bools["carrying"] = !cold.Carrying.IsNone || keptCarrier || pending is { CarryIsCarrier: true };
        if (!partner.IsNone) s_memoryPass?.Carries.Add((g, sc.Handle, partner));
        else if (cold.CarryRelink is { } kept && s_memoryPass is { } keptPass) keptPass.KeptCarries.Add((g, sc.Handle, kept));
        else if (pending is not null && s_memoryPass is { } pendingPass) pendingPass.PendingCarries.Add((g, sc.Handle, pending.CarryPartner));
        else Hand.Null.Write(g, "carrying");

        // A world without ragdolls (headless) keeps what was read; a stale pose is not used where the character no longer lies.
        if (id.IsNone) RagdollSave.Write(g, null);
        else if (world.SystemOf<Ragdolls.RagdollSystem>() is { } ragdolls) RagdollSave.Write(g, ragdolls.SaveState(id));

        if (cold.PortraitSerial is { } portraitSerial) g.Ints["portrait_serial"] = (int)portraitSerial;

        // Its floor (getFloor) and the building it is in, on top of it too (isIndoors), which the original reads back on load (FUN_140626f50).
        g.Ints["floor"] = SavedFloor(world, id);
        SavedBuilding(world, id, buildings).Write(g, "isindoors");

        // The character's slot 0x398 (FUN_1406280a0): an animal's age, 1 for people (docs/game/animals.md "Ageing"; Verified in vanilla saves).
        if ((cold.Stats ?? link?.Stats) is { } aged) g.Floats["age"] = aged.Scale;
    }

    /// <summary>
    /// The floor the character stands on (<see cref="Perception.SightMap.FloorOf"/> at its last-tick position); 0 for one not in the world.
    /// </summary>
    static int SavedFloor(World world, CharacterId id) =>
        world.Characters.TryResolveNext(id, out int slot) ? world.Sight.FloorOf(slot, world.Characters.Previous[slot].Position) : 0;

    /// <summary>
    /// The handle of the building the character is in or on top of (<see cref="Perception.SightMap.LocationOf"/>); the null handle outdoors, out of
    /// the world, or for a building the save has no complete handle of.
    /// </summary>
    static Hand SavedBuilding(World world, CharacterId id, IReadOnlyDictionary<string, FcsRecord> buildings)
    {
        if (!world.Characters.TryResolveNext(id, out int slot) || world.Sight.LocationOf(slot) is not (>= 0 and var place)) return Hand.Null;

        return buildings.TryGetValue(world.Sight.PlaceKey(place), out var b) && Hand.IsComplete(b, "handle") ? Hand.Read(b, "handle") : Hand.Null;
    }

    /// <summary>
    /// Writes a squad's dialogue-given AI on its platoon record (<see cref="AiSave"/>): its towns as they were written
    /// (<see cref="MemoryPass.TownHands"/>, a clan's outpost by <see cref="MemoryPass.TownOutposts"/>); the handles of its contract's mission target and employer once every character has one
    /// (<see cref="MemoryPass.JobTargets"/>; an unloaded squad's, known only by the loaded save's handle, as the character it names), one not saved
    /// keeps the handle the save named.
    /// </summary>
    static void WriteAi(FcsRecord platoon, AiSave? ai)
    {
        AiSave.Write(platoon, ai, s_memoryPass?.TownHands, s_memoryPass?.TownOutposts);
        DeferContract(platoon, ai);
    }

    /// <summary>
    /// Holds back the handles of a contract's mission target and employer until every character has one (<see cref="MemoryPass.JobTargets"/>),
    /// where a character of the other side gets the null handle and a row of the clans' sidecar.
    /// </summary>
    static void DeferContract(FcsRecord platoon, AiSave? ai)
    {
        if (ai is not { Contract: not null } contract || s_memoryPass is not { } pass) return;

        var target = contract.TargetIsTown ? CharacterId.None : ContractCharacter(pass, contract.Target, contract.TargetHand);
        var employer = ContractCharacter(pass, contract.Employer, contract.EmployerHand);
        if (!target.IsNone) pass.JobTargets.Add((platoon, AiSave.TargetKey, target));
        if (!employer.IsNone) pass.JobTargets.Add((platoon, AiSave.EmployerKey, employer));
    }

    /// <summary>
    /// A contract's mission character: <paramref name="known"/> when set, else the character of the world the loaded save's character
    /// <paramref name="hand"/> names (an unloaded squad's contract, read from the save); none for neither (a base defence's town handle included).
    /// </summary>
    static CharacterId ContractCharacter(MemoryPass pass, CharacterId known, Hand hand) =>
        known.IsNone && hand is { IsNull: false, Type: (int)FcsRecordType.Character }
            ? pass.SavedCharacter?.Invoke(hand) ?? CharacterId.None
            : known;

    /// <summary>
    /// Whether an NPC is written with a record of its own in a new platoon: one the population made, or one made from a save's platoon it has left
    /// since (a captive split off its squad, <c>PopulationSystem.SplitCaptives</c>; a slave bought free or a character split off by dialogue,
    /// <c>DialogueSystem.Separate</c>). Any other character of a save is written into its own platoon.
    /// </summary>
    static bool OwnRecord(World world, CharacterCold cold) => cold.Save is not { } link || world.Saved?.MemberOf(link) is { Gone: true };

    /// <summary>
    /// Holds back the target handles of the character's jobs on a character until every character has one (<see cref="MemoryPass.JobTargets"/>).
    /// </summary>
    static void DeferJobTargets(FcsRecord ai, CharacterCold cold, IReadOnlyDictionary<Data.Gameplay.Ai.TaskType, string>? modJobs)
    {
        if (s_memoryPass is not { } pass) return;

        foreach (var (i, job) in PermaJobSave.GameJobs(cold, modJobs))
            if (job.Site is null && !job.Character.IsNone) pass.JobTargets.Add((ai, PermaJobSave.TargetKey(i), job.Character));
    }

    /// <summary>
    /// The handle of a queued job's target character: the one it was written with, or the null handle when it is not in the world or has no save
    /// link yet (one recruited since the load; <see cref="DeferJobTargets"/> covers that).
    /// </summary>
    static Hand HandOf(World world, CharacterId who) =>
        world.Characters.TryResolveNext(who, out int target) && world.Characters.Cold(target)?.Save is { } link ? link.Source.Handle : Hand.Null;

    /// <summary>
    /// The <c>warrior spirit</c> of the character record's STATS template (0 without one or without the field).
    /// </summary>
    static float WarriorSpiritOf(GameDatabase db, string recordId)
    {
        if (s_memoryPass is not { } pass) return WarriorSpiritOfRecord(db, recordId);
        if (pass.WarriorSpirits.TryGetValue(recordId, out float known)) return known;

        return pass.WarriorSpirits[recordId] = WarriorSpiritOfRecord(db, recordId);
    }

    /// <summary>
    /// <see cref="WarriorSpiritOf"/> worked out from the data.
    /// </summary>
    static float WarriorSpiritOfRecord(GameDatabase db, string recordId) =>
        db.Find(recordId)?.GetReferences("stats").Where(r => r.Values.Value0 > 0).Select(r => db.Find(r.TargetStringId))
            .FirstOrDefault(s => s?.Type == FcsRecordType.Stats)?.GetFloat("warrior spirit") ?? 0;

    /// <summary>
    /// Writes a character's stats and medical state into its records (a new character gets fresh ones).
    /// </summary>
    static void WriteBody(SaveCharacter sc, string recordId, CharacterStats? stats, MedicalState? medical, bool isNew, PopulationData data,
        Dictionary<string, RaceData?> races, DeferredCharacterFields? deferred)
    {
        if (stats is null && isNew) stats = new CharacterStats();
        if (stats is not null && sc.Stats is { } sr)
        {
            float spirit = isNew ? WarriorSpiritOf(data.Db, recordId) : 0;
            DeferredCharacterFields.CaptureStats(sr, stats, spirit, deferred);
        }

        if (medical is null && isNew && RaceOf(recordId, data.Db, races) is { } race)
            medical = MedicalState.Create(race, stats?.Stored(StatsEnumerated.Strength) ?? 50);

        if (medical is not null && sc.Medical is { } mr)
        {
            float koPoint = MedicalState.KoPoint(data.Bodies.Constants, stats?.ScaledToughness ?? 0);
            DeferredCharacterFields.CaptureMedical(mr, medical, koPoint, deferred);
            if (sc.Platoon.File is { } file) SavedLimbs.Write(medical, file, mr);
        }
    }

    /// <summary>
    /// The race of a character record (cached by id); null when it has none.
    /// </summary>
    static RaceData? RaceOf(string recordId, GameDatabase db, Dictionary<string, RaceData?> cache)
    {
        if (db.Find(recordId) is not { } record || CharacterAssembly.RaceId(record) is not { } id) return null;
        return CharacterAssembly.RaceDataOf(db, id, cache);
    }

    /// <summary>
    /// The CHARACTER_APPEARANCE of a new character: the generated one when the character has a look (its sliders, head, hair, skin tone), else only
    /// the race and the editor flags. With <paramref name="replace"/> (a loaded character edited in the character editor) the record's keys become
    /// the look's exactly: the editor starts from a copy of the saved record, so the original's key set and order are kept. The loader reads the
    /// record back into the look (<see cref="SavedKit"/>).
    /// </summary>
    static void WriteAppearance(SaveCharacter sc, CharacterCold cold, GameDatabase db, Dictionary<string, RaceData?> races, bool replace = false)
    {
        var target = sc.Appearance;
        if (target is null) return;

        if (cold.Appearance?.Loadout?.Appearance.Record is { } source)
        {
            if (ReferenceEquals(source, target)) return;

            if (replace)
            {
                target.Bools.Clear();
                target.Floats.Clear();
                target.Ints.Clear();
                target.Vector3S.Clear();
                target.Strings.Clear();
                target.References.Clear();
            }

            CopyKeys(source, target);
            return;
        }

        target.Bools["sex female"] = false;
        target.Bools["in editor"] = false;
        target.Ints["body version"] = 2;
        target.Ints["Age"] = 20;
        target.Vector3S["Skin Tone"] = new Vector3(0.5f, 0.5f, 0.5f);
        target.Strings["head"] = "";
        target.Strings["idle stance"] = "";
        target.Strings["beard"] = "";
        target.Strings["hair style"] = "";

        string? raceId = cold.BaseRace?.StringId
            ?? cold.Race?.StringId
            ?? cold.Appearance?.Race.StringId
            ?? (db.Find(cold.RecordId) is { } record ? CharacterAssembly.RaceId(record) : null);
        if (raceId is not null) target.References["race"] = [new FcsReference(raceId, 0, 0, 0)];
    }

    /// <summary>
    /// Sets every key of <paramref name="source"/> on <paramref name="target"/> (the target's own other keys stay), its tables made big enough first
    /// so the copy does not grow them again and again.
    /// </summary>
    static void CopyKeys(FcsRecord source, FcsRecord target)
    {
        target.Reserve(target.Ints.Count + source.Ints.Count, target.Floats.Count + source.Floats.Count, target.Bools.Count + source.Bools.Count,
            target.Strings.Count + source.Strings.Count);
        target.Vector3S.EnsureCapacity(target.Vector3S.Count + source.Vector3S.Count);
        target.References.EnsureCapacity(target.References.Count + source.References.Count);

        foreach (var (k, v) in source.Bools) target.Bools[k] = v;
        foreach (var (k, v) in source.Floats) target.Floats[k] = v;
        foreach (var (k, v) in source.Ints) target.Ints[k] = v;
        foreach (var (k, v) in source.Vector3S) target.Vector3S[k] = v;
        foreach (var (k, v) in source.Strings) target.Strings[k] = v;
        foreach (var (k, v) in source.References) target.References[k] = [.. v];
    }

    #endregion

    #region NPC platoons

    /// <summary>
    /// The container serial of every zone container (docs/formats/save.md "Object handles").
    /// </summary>
    const int ZoneContainerSerial = 11111;

    /// <summary>
    /// One touched or made-dead saved NPC platoon queued for parallel member capture.
    /// </summary>
    readonly record struct SavedNpcJob(SavePlatoon Platoon, SavedPlatoon Saved, Platoon? WorldPlatoon, Squad? Squad, bool IsMadeDead,
        bool DeclaredDead, Vector3? UnloadedPos);

    /// <summary>
    /// The save's NPC platoons (docs/simulation.md "Saves"): a stand-in that travelled gets its position and package; one whose characters were in
    /// the world gets them as they are (in the world now) or were (when it left): place, facing, body, kit, bounties; a character whose body is gone
    /// leaves the file. Independent platoons capture their members in parallel.
    /// </summary>
    static void WriteSavedNpcs(
        SaveBuilder builder, World world, PopulationData data, SaveCaptureOptions options, SaveClock clock,
        IReadOnlyDictionary<string, FcsRecord> buildings,
        Dictionary<string, RaceData?> races)
    {
        if (world.Saved is not { } saved) return;

        var game = builder.Game;
        var table = world.Characters;
        var byName = new Dictionary<string, SavePlatoon>(StringComparer.Ordinal);
        foreach (var x in game.Platoons) byName.TryAdd(x.Name, x);

        var scheduled = new HashSet<SavePlatoon>(ReferenceEqualityComparer.Instance);
        var jobs = new List<SavedNpcJob>();
        foreach (var sp in saved.Platoons)
        {
            if (!byName.TryGetValue(sp.Name, out var platoon)) continue;

            // Despawned off screen (the Faithful switch, or wiped out in an off-screen fight), or declared dead away from the player: the original
            // deletes such a platoon's record.
            if (sp.Despawned || DropsDead(world, sp, platoon))
            {
                builder.RemovePlatoon(platoon);
                continue;
            }

            if (MadeDead(sp))
            {
                bool held = sp.PlatoonId >= 0 && world.Platoons.Find(sp.PlatoonId) is { AwaitsLeave: true };
                if (scheduled.Add(platoon)) jobs.Add(new SavedNpcJob(platoon, sp, null, null, IsMadeDead: true, DeclaredDead: !held, null));
                else WriteMadeDead(builder, world, data, options, clock, buildings, races, platoon, sp, declared: !held);
                continue;
            }

            var p = sp.PlatoonId >= 0 ? world.Platoons.Find(sp.PlatoonId) : null;
            if (p is { Guest: true }) WriteGuest(builder.Game, world, data, platoon, sp, p);
            else WriteRetaggedBaseTown(platoon.Record, sp);
            WritePatrolOrigin(platoon.Record, sp.PatrolOrigin);
            if (p is { Superseded: true }) platoon.Record.Bools[SavedPlatoon.SupersededKey] = true;
            else platoon.Record.Bools.Remove(SavedPlatoon.SupersededKey);
            if (p is not null && sp.UnloadedDefection is not null) WriteUnloadedDefection(platoon, sp, p, data);

            if (!sp.Touched)
            {
                if (sp.Pruned) PruneSavedMembers(builder, platoon, sp);
                // A wild or load-repaired stand-in whose anchor moved without activating still updates its record position (#3790).
                // A code mod's drafted one is not among the travellers either, whose places are written while their characters are made too.
                if (p is { State: PlatoonState.Unloaded } or { State: PlatoonState.Activating, ModDrafted: true }
                    && Vector2.DistanceSquared(p.Position, new Vector2(platoon.Position.X, platoon.Position.Z)) > 1)
                    platoon.Position = Ground(world, p.Position);

                // Its record stays as loaded, so a clan's character its contract names keeps its row of the clans' sidecar.
                if (sp.Ai is { ClanTarget: true } or { ClanEmployer: true }) DeferContract(platoon.Record, sp.Ai);
                continue;   // a stand-in that travelled is written by WriteRoaming, a never-made one once made by WriteFreshNpcs
            }

            var squad = p is { State: PlatoonState.Loaded } ? world.Squads.Find(p.SquadId) : null;
            Vector3? unloadedPos = squad is null && p is not null ? UnloadedSavedPosition(world, p, sp) : null;
            var job = new SavedNpcJob(platoon, sp, p, squad, IsMadeDead: false, DeclaredDead: false, unloadedPos);
            if (scheduled.Add(platoon)) jobs.Add(job);
            else WriteSavedNpcJob(builder, world, data, options, clock, buildings, races, table, job);
        }

        RunPlatoonJobs(world, data, options, races, jobs, (job, workerRaces) =>
            WriteSavedNpcJob(builder, world, data, options, clock, buildings, workerRaces, table, job));
    }

    /// <summary>
    /// The position to record in <c>quick.save</c> for a touched saved platoon that is currently unloaded or mid-activation: <paramref name="p"/>'s
    /// grounded mover position when it travelled away from <see cref="SavedPlatoon.Anchor"/>, else the unloaded living member's 3D position when it
    /// matches <paramref name="p"/> (preserving indoor floor height) so a wild or non-travelling platoon never keeps a stale pre-move anchor (#3790).
    /// </summary>
    static Vector3 UnloadedSavedPosition(World world, Platoon p, SavedPlatoon sp)
    {
        if (Vector2.DistanceSquared(p.Position, sp.Anchor) > 1) return Ground(world, p.Position);

        foreach (var m in sp.Members)
        {
            if (m.Gone || m.IsDead || m.Position is not { } pos) continue;
            if (Vector2.DistanceSquared(new Vector2(pos.X, pos.Z), p.Position) <= 1) return pos;
        }

        return Ground(world, p.Position);
    }

        /// <summary>
        /// Writes one saved NPC platoon's metadata and members into its own platoon record and file.
        /// </summary>
    static void WriteSavedNpcJob(SaveBuilder builder, World world, PopulationData data, SaveCaptureOptions options, SaveClock clock,
        IReadOnlyDictionary<string, FcsRecord> buildings, Dictionary<string, RaceData?> races, CharacterTable table, SavedNpcJob job)
    {
        var platoon = job.Platoon;
        var sp = job.Saved;
        if (job.IsMadeDead)
        {
            WriteMadeDead(builder, world, data, options, clock, buildings, races, platoon, sp, declared: job.DeclaredDead);
            return;
        }

        var p = job.WorldPlatoon;
        var squad = job.Squad;
        if (squad is not null)
            platoon.Position = table.TryResolveNext(squad.Leader, out int leaderSlot)
                ? table.Previous[leaderSlot].Position
                : p is not null ? Ground(world, p.Position) : platoon.Position;

        // A stand-in that travelled or unloaded after moving: write its current place into the PLATOON record so reload activates where the
        // characters actually are (#3790; FUN_140372ef0 writes the unloaded platoon's mover place, FUN_14036bad0 its records as they are).
        if (job.UnloadedPos is { } moved) platoon.Position = moved;
        if (p is not null) (squad?.Purse ?? p.Purse).Write(platoon);
        if (p is not null) WritePlatoonFaction(platoon, data, p.Faction);

        // `imprisoned` as it was at the platoon's last unload, else the save's value (FUN_1407ef4b0).
        if (p is not null && (p.Imprisoned || platoon.Record.Bools.ContainsKey("imprisoned"))) platoon.Record.Bools["imprisoned"] = p.Imprisoned;
        if (p is not null && (p.Dead || platoon.Record.Bools.ContainsKey("dead"))) platoon.Record.Bools["dead"] = p.Dead;   // +0x1f0
        if (p is not null) platoon.Record.Bools["intact"] = p.IntactFlag;   // +0x100
        ShopSave.Write(platoon.Record, squad is not null ? squad.Shop : sp.Shop, world, data);
        WriteAi(platoon.Record, squad is not null ? AiSave.OfSquad(squad) : sp.Ai);
        bool made = sp.Wild is not null && !(p is not null && PackageSave.OwnPersistent(p));
        if (squad is not null) PackageSave.Write(platoon.Record, squad.Ai, data, made);
        if (squad?.Ai is { } board) WriteCurrentTown(platoon.Record, board);
        else if (p?.Stay is { } stay) WriteCurrentTown(platoon.Record, stay);
        if (squad is not null) HomeLockSave.Write(platoon.Record, world, squad);
        else if (p is not null) HomeLockSave.Write(platoon.Record, world, data, sp, p);

        // A wild one the AI ran: its package, persistent while it occupies a town (as the original's occupation) and when it is so on its own
        // (a dismissed character's), unless declared dead, which clears it.
        if (sp.Wild is not null && p is not null && (squad?.Ai?.Current?.Id ?? p.Package) is { } package)
        {
            platoon.Record.Strings["currentPackage"] = package;
            platoon.Record.Bools["persistent"] = Ai.AiSystem.Occupies(data.Ai, package) || !p.Dead && PackageSave.OwnPersistent(p);
        }

        if (p is not null) WriteMovedOut(builder.Game, world, data, platoon.Record, sp, p, squad);
        if (squad is not null) NoteMemory(platoon.Record, SnapshotOf(world, squad.Id));
        else if (sp.MemorySet) NoteMemory(platoon.Record, sp.Memory);
        WriteSavedMembers(builder, world, data, options, clock, buildings, races, platoon, sp, squad);
        SetCharCount(platoon);
        NoteSlaves(platoon.Record, squad?.Id ?? p?.Stored?.SquadId ?? sp.SquadId);
    }

    /// <summary>
    /// Removes members split out of an untouched saved platoon (<see cref="PopulationSystem.SplitUnloadedPlatoon"/>) and updates its character count
    /// without disturbing untouched house locks or layout-caged members.
    /// </summary>
    static void PruneSavedMembers(SaveBuilder builder, SavePlatoon platoon, SavedPlatoon sp)
    {
        foreach (var m in sp.Members)
        {
            if (!m.Gone) continue;
            var sc = platoon.Characters.FirstOrDefault(c => c.Handle.I == m.Slot);
            if (sc is not null) builder.RemoveCharacter(platoon, sc);
        }

        SetCharCount(platoon);
    }

    /// <summary>
    /// Writes a save platoon's unloaded defection (<see cref="Factions.Defection.DefectPlatoon"/>) onto a cloned save record so unvisited members
    /// save under the new faction, slave owner and uniform marks.
    /// </summary>
    static void WriteUnloadedDefection(SavePlatoon platoon, SavedPlatoon sp, Platoon p, PopulationData data)
    {
        if (sp.UnloadedDefection is not { } def) return;

        WritePlatoonFaction(platoon, data, p.Faction);
        Dictionary<string, FcsRecord>? byId = null;
        if (def.FromId.Length > 0 && platoon.File is { } file)
        {
            byId = new Dictionary<string, FcsRecord>(file.Records.Count, StringComparer.Ordinal);
            foreach (var r in file.Records) byId.TryAdd(r.StringId, r);
        }
        foreach (var m in sp.Members)
        {
            if (m.Gone || m.IsDead || !m.Live.IsNone || m.Cold is not null || m.Position is not null) continue;
            var sc = platoon.Characters.FirstOrDefault(c => c.Handle.I == m.Slot);
            if (sc?.GameState is not { } dst) continue;

            string curOwner = sc.OwnerFactionId;
            bool defectedMember = curOwner.Length == 0 || curOwner == def.FromId;
            if (defectedMember) dst.Strings["owner faction ID"] = def.ToId;
            if (def.FromId.Length > 0 && dst.Strings.GetValueOrDefault(SlaveSave.OwnerKey) == def.FromId)
                dst.Strings[SlaveSave.OwnerKey] = def.ToId;
            if (defectedMember && byId is not null && sc.Inventory is { } inv)
                RetagSavedUniforms(byId, inv, def.FromId, def.ToId, depth: 0);
        }
    }

    /// <summary>
    /// Updates <c>uniform</c> strings matching <paramref name="fromId"/> inside one saved character's inventory (and its nested containers) only.
    /// </summary>
    static void RetagSavedUniforms(Dictionary<string, FcsRecord> byId, FcsRecord inventory, string fromId, string toId, int depth)
    {
        if (depth > 4) return;
        foreach (var inst in inventory.Instances)
        {
            if (!byId.TryGetValue(inst.Target, out var item) || item.RecordType != FcsRecordType.InventoryItemState) continue;
            if (item.Strings.GetValueOrDefault("uniform") == fromId) item.Strings["uniform"] = toId;
            if (item.Instances.Count > 0 && byId.TryGetValue(item.Instances[0].Target, out var inner)
                && inner.RecordType == FcsRecordType.InventoryState)
            {
                RetagSavedUniforms(byId, inner, fromId, toId, depth + 1);
            }
        }
    }

    /// <summary>
    /// A save's platoon whose faction changed since the load (a code mod's defection, <see cref="Factions.Defection.DefectSquad"/>): its
    /// <c>faction stringID</c> and <c>faction name</c> the live faction's, so the next load reads it back. A record naming a faction the data does
    /// not have, or the same one, is left as it was.
    /// </summary>
    static void WritePlatoonFaction(SavePlatoon platoon, PopulationData data, int faction)
    {
        if (faction < 0 || faction >= data.Factions.Count) return;
        int saved = data.FactionIndex(platoon.FactionId);
        if (saved < 0 || saved == faction) return;

        platoon.FactionId = data.FactionRecord(faction).Id;
        platoon.Record.Strings["faction name"] = data.FactionRecord(faction).Name;
    }

    /// <summary>
    /// A save's character whose faction changed since the load (a code mod's defection, <see cref="Factions.Defection"/>): its
    /// <c>owner faction ID</c> the live faction's, which the loader reads back. One naming a faction the data does not have, or the same one, is
    /// left as it was.
    /// </summary>
    static void WriteOwnerFaction(SaveCharacter sc, PopulationData data, int faction)
    {
        if (faction < 0 || faction >= data.Factions.Count || sc.GameState is not { } state) return;
        int saved = data.FactionIndex(sc.OwnerFactionId);
        if (saved < 0 || saved == faction) return;

        state.Strings["owner faction ID"] = data.FactionRecord(faction).Id;
    }

    /// <summary>
    /// A save's platoon that moved out of its saved home since, or whose saved home is a house the player has bought or a code mod took over or
    /// ruined (<see cref="Ai.AiSystem.Evict"/>, again at each load): written as the original's purchase leaves it (<b>Observed</b>,
    /// ShopCounterSold, docs/formats/save.md "NPC platoons"): <c>homebuilding</c> its new home, else the null handle; that entry of its owned list
    /// (<c>owned stuff count</c>, <c>owned&lt;k&gt;</c>) replaced by the new home, else dropped; <c>persistent</c> false when it has no home, but for
    /// a squad of a house a mod took over or ruined that is still to be given another when it comes back (<see cref="Platoon.MovedOut"/> not set).
    /// One that moved keeps to that also when the house stands again or went back to its city since. <c>is resident</c>, <c>sqt</c> and
    /// <c>hometown</c> stay.
    /// </summary>
    static void WriteMovedOut(SaveGame game, World world, PopulationData data, FcsRecord record, SavedPlatoon sp, Platoon p, Squad? squad)
    {
        if ((uint)p.Origin >= (uint)data.Sites.Count || SavedCharacters.SavedHome(world, sp, data.Sites[p.Origin]) is not { } old) return;

        bool lostToMod = world.Fixtures.IsLostToMod(old.Key);
        var home = squad is not null ? squad.HomeBuilding : p.Stored?.HomeBuilding;
        var hand = home is not null && home.Key != old.Key ? HomeHandle(game, home) : null;
        if (hand is null && !p.MovedOut && !lostToMod && !world.Fixtures.IsEmptied(old.Key)) return;

        var oldHand = Hand.Read(record, "homebuilding");
        record.Strings.Remove(SavedPlatoon.ProjectHomeKey);
        (hand ?? Hand.Null).Write(record, "homebuilding");
        WriteOwned(record, oldHand, hand);
        if (hand is null && (p.MovedOut || !lostToMod)) record.Bools["persistent"] = false;
    }

    /// <summary>
    /// Copies a kept-switch <c>basetown</c> retag recorded on <paramref name="sp"/> (<see cref="SavedPlatoon.RetaggedBaseTown"/>) onto
    /// <paramref name="record"/> so a save built over a pre-cloned base (<see cref="PrepareBase"/>) writes the new town version without mutating
    /// loaded save records in place.
    /// </summary>
    static void WriteRetaggedBaseTown(FcsRecord record, SavedPlatoon sp)
    {
        if (sp.RetaggedBaseTown is not { } town) return;

        record.Strings["basetown"] = town;
        record.Bools[SavedPlatoon.BaseTownKey] = true;
    }

    /// <summary>
    /// A save's platoon a code mod moved to another town as a guest (<see cref="Platoon.Guest"/>), made since or not: written as one of the host
    /// town's, its <c>basetown</c> the host's TOWN now and its <c>hometown</c> the host's handle, with no home building, and marked
    /// <see cref="SavedPlatoon.GuestKey"/>; while unloaded, at the host and with its members' anchor (<see cref="WriteGuestAnchor"/>). One rehomed
    /// in this session also drops its old-town shop and bed/cage links on the cloned record.
    /// </summary>
    static void WriteGuest(SaveGame game, World world, PopulationData data, SavePlatoon platoon, SavedPlatoon sp, Platoon p)
    {
        if ((uint)p.Origin >= (uint)data.Sites.Count) return;

        var host = data.Sites[p.Origin];
        var record = platoon.Record;
        record.Bools[SavedPlatoon.GuestKey] = true;
        record.Strings["basetown"] = PopulationSystem.TownIdOf(host);
        record.Bools[SavedPlatoon.BaseTownKey] = true;
        if (game.Towns.FirstOrDefault(t => !t.IsNest && t.Instance == host.InstanceId) is { Handle.IsNull: false } town)
            town.Handle.Write(record, "hometown");
        record.Strings.Remove(SavedPlatoon.ProjectHomeKey);
        Hand.Null.Write(record, "homebuilding");

        if (sp.Rehomed)
        {
            ShopSave.Forget(record);
            if (record.Bools.ContainsKey("imprisoned")) record.Bools["imprisoned"] = false;
            foreach (var sc in platoon.Characters) HeldSave.Clear(sc.GameState);
        }

        // In the world, its members are written where they stand.
        if (p.State != PlatoonState.Unloaded)
        {
            record.Vector3S.Remove(SavedPlatoon.GuestAnchorKey);
            return;
        }

        platoon.Position = Ground(world, p.Position);
        WriteGuestAnchor(record, sp.Anchor);
    }

    /// <summary>
    /// An unloaded guest's <see cref="SavedPlatoon.GuestAnchorKey"/>: the platoon place its members' saved places belong to (at its old town), so
    /// the load moves them to the host with it. Also a drafted squad's (<see cref="ModPlatoonSave.Write"/>).
    /// </summary>
    internal static void WriteGuestAnchor(FcsRecord record, Vector2 anchor) =>
        record.Vector3S[SavedPlatoon.GuestAnchorKey] = new Vector3(anchor.X, 0, anchor.Y);

    /// <summary>
    /// A platoon's owned list (<c>owned stuff count</c>, <c>owned&lt;k&gt;</c>) with the entry naming <paramref name="old"/> replaced by
    /// <paramref name="now"/>, or dropped when it is null; the others kept in order.
    /// </summary>
    static void WriteOwned(FcsRecord record, Hand old, Hand? now)
    {
        int count = record.Ints.GetValueOrDefault("owned stuff count");
        var kept = new List<Hand>();
        for (int k = 0; k < count; k++)
        {
            var h = Hand.Read(record, Owned(k));
            if (h.C != old.C || h.I != old.I) kept.Add(h);
        }

        if (now is { } added) kept.Add(added);
        for (int k = 0; k < count; k++)
            foreach (string part in (string[])["C", "CS", "I", "S", "TYPE"]) record.Ints.Remove(Owned(k) + part);
        for (int k = 0; k < kept.Count; k++) kept[k].Write(record, Owned(k));
        record.Ints["owned stuff count"] = kept.Count;
    }

    /// <summary>
    /// Whether a platoon's owned list names <paramref name="building"/>.
    /// </summary>
    static bool Owns(FcsRecord record, Hand building)
    {
        int count = record.Ints.GetValueOrDefault("owned stuff count");
        for (int k = 0; k < count; k++)
            if (Hand.Read(record, Owned(k)) == building) return true;

        return false;
    }

    /// <summary>
    /// The key of a platoon's <paramref name="k"/>-th owned handle.
    /// </summary>
    static string Owned(int k) => "owned" + k.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Whether a save's platoon is dropped as the original's saver (<c>FUN_140372ef0</c>) drops a declared-dead one: declared dead
    /// (<see cref="Platoon.Dead"/>) and in the world but not kept by <see cref="KeepsDeclared"/>, or out of it since it left; one not made yet
    /// counts as in the world (the original makes the platoons of the loaded zones active at load) at its saved place, with no one carried and its
    /// living those of the save; or made with only its dead (<see cref="MadeDead"/>, which the original declares dead as it loads) with none of them
    /// left or none kept by <see cref="KeepsDead"/> at its place.
    /// </summary>
    static bool DropsDead(World world, SavedPlatoon sp, SavePlatoon platoon)
    {
        var p = sp.PlatoonId >= 0 ? world.Platoons.Find(sp.PlatoonId) : null;
        if (p is { Dead: true, State: PlatoonState.Loaded })
            return world.Squads.Find(p.SquadId) is not { } squad || !KeepsDeclared(world, squad.Members, p.Position);
        if (p is { Dead: true }) return sp.Touched || !AnyoneLeft(sp) && !PlayerNear(world, p.Position);
        if (!MadeDead(sp) || p is { AwaitsLeave: true }) return false;   // one that regenerates is not declared dead: always written

        var lying = LyingDead(world, sp);
        return lying.Count == 0 || !KeepsDead(world, lying, Flat(platoon.Position));
    }

    /// <summary>
    /// Whether a save's platoon not made since the load has a member alive.
    /// </summary>
    static bool AnyoneLeft(SavedPlatoon sp) => sp.Members.Any(m => m is { Gone: false, IsDead: false });

    /// <summary>
    /// A save's platoon whose members were all dead when it came into the world: made as corpses with no squad (<c>SavedCharacters.Spawn</c>), so
    /// never touched.
    /// </summary>
    static bool MadeDead(SavedPlatoon sp) => !sp.Touched && sp.Members.Any(m => !m.Live.IsNone);

    /// <summary>
    /// The corpses of a <see cref="MadeDead"/> platoon still in the world.
    /// </summary>
    static List<CharacterId> LyingDead(World world, SavedPlatoon sp) =>
        [.. sp.Members.Where(m => !m.Live.IsNone && world.Characters.IsAlive(m.Live)).Select(m => m.Live)];

    /// <summary>
    /// A <see cref="MadeDead"/> platoon kept by the player (or held to regenerate, Platoon.AwaitsLeave): written with the corpses still
    /// lying, declared dead (<c>dead</c>, +0x1f0) as <paramref name="declared"/> says; the decayed leave its list.
    /// </summary>
    static void WriteMadeDead(
        SaveBuilder builder, World world, PopulationData data, SaveCaptureOptions options, SaveClock clock,
        IReadOnlyDictionary<string, FcsRecord> buildings,
        Dictionary<string, RaceData?> races, SavePlatoon platoon, SavedPlatoon sp, bool declared)
    {
        platoon.Record.Bools["dead"] = declared;
        WriteSavedMembers(builder, world, data, options, clock, buildings, races, platoon, sp, null);
        SetCharCount(platoon);
    }

    /// <summary>
    /// Whether a declared-dead platoon in the world (<paramref name="members"/>, at <paramref name="at"/>) is written: the original's saver keeps one
    /// with a member alive (<c>+0x5bc</c> clear), else by <see cref="KeepsDead"/>.
    /// </summary>
    static bool KeepsDeclared(World world, List<CharacterId> members, Vector2 at)
    {
        var table = world.Characters;
        var present = members.Where(table.IsAlive).ToList();
        if (present.Any(m => table.Cold(m.Slot) is { DiedTick: < 0, Medical: not { Dead: true } })) return true;

        return KeepsDead(world, present, at);
    }

    /// <summary>
    /// The characters of a save's NPC platoon: a corpse gone since leaves the file, one in the world is written as it is, one that left as it was.
    /// </summary>
    static void WriteSavedMembers(
        SaveBuilder builder, World world, PopulationData data, SaveCaptureOptions options, SaveClock clock,
        IReadOnlyDictionary<string, FcsRecord> buildings,
        Dictionary<string, RaceData?> races, SavePlatoon platoon, SavedPlatoon sp, Squad? squad)
    {
        var table = world.Characters;
        foreach (var m in sp.Members)
        {
            var sc = platoon.Characters.FirstOrDefault(c => c.Handle.I == m.Slot);
            if (sc is null) continue;

            // A corpse that decayed or was unloaded since it was made leaves its platoon's list, as the original's destroyed character does, whatever
            // the loaded record said: one knocked out in it and killed since came back as it was (#1783). Tested as SavedPopulation.Store does.
            if (m.Gone || !m.Live.IsNone && !table.TryResolveNext(m.Live, out _))
            {
                builder.RemoveCharacter(platoon, sc);
                continue;
            }

            if (!m.Live.IsNone && table.IsAlive(m.Live))
            {
                WriteCharacter(builder, world, data, options, clock, buildings, races, platoon, sc, m.Live, sc.OwnerFactionId,
                    squad?.Leader == m.Live, orders: false);
                if (table.TryResolveNext(m.Live, out int liveSlot)) WriteOwnerFaction(sc, data, table.Cold(liveSlot)?.Faction ?? -1);
            }
            else if (m.Cold is { } left && m.Position is { } leftAt)
            {
                WriteCharacter(builder, world, data, options, clock, buildings, races, platoon, sc, left, leftAt, m.Yaw, CharacterId.None,
                    sc.OwnerFactionId, m.Leader, orders: false);
                WriteOwnerFaction(sc, data, left.Faction);
            }
            else if (m.Position is { } at)
            {
                WriteLeftCharacter(builder, world, data, clock, races, platoon, sc, m, at);
            }
        }
    }

    /// <summary>
    /// A character of a saved platoon that left the world without a kept cold state: written with its place, facing, body, bounties, kit and cleared
    /// ragdoll and carry keys.
    /// </summary>
    static void WriteLeftCharacter(SaveBuilder builder, World world, PopulationData data, SaveClock clock, Dictionary<string, RaceData?> races,
        SavePlatoon platoon, SaveCharacter sc, SavedMember m, Vector3 at)
    {
        // As it was when its platoon left the world.
        sc.Position = at;
        if (MathF.Abs(SaveRotation.Difference(m.Yaw, SaveRotation.YawOf(sc.Rotation))) >= 1e-4f) sc.Rotation = SaveRotation.OfYaw(m.Yaw);
        WriteBody(sc, sc.RecordId, m.Stats, m.Medical, false, data, races, s_memoryPass?.Deferred);
        if (sc.GameState is { } g)
        {
            BountySave.Write(g, m.Bounties, data.Relations, clock, world.ClockTick, world.Settings.TickSeconds);
            RagdollSave.Write(g, null);   // its ragdoll went with it
            g.Bools["carrying"] = false;
            Hand.Null.Write(g, "carrying");
        }

        if (m.Inventory is { } inventory)
            builder.SetInventory(platoon, sc, SavedKit.FromInventory(inventory), s_memoryPass?.Deferred?.Items);
    }

    /// <summary>
    /// The PLATOON handle of every world platoon the save holds: the loaded save's (stand-ins and saved platoons, by name; not those despawned) and
    /// the ones just written (<paramref name="fresh"/>).
    /// </summary>
    static Dictionary<int, Hand> PlatoonHands(SaveGame game, World world, LoadedSave? loaded, Dictionary<int, SavePlatoon> fresh) =>
        WrittenPlatoons(game, world, loaded, fresh).ToDictionary(kv => kv.Key, kv => kv.Value.Handle);

    /// <summary>
    /// The save's PLATOON of every world platoon it holds, by world platoon id (see <see cref="PlatoonHands"/>).
    /// </summary>
    static Dictionary<int, SavePlatoon> WrittenPlatoons(SaveGame game, World world, LoadedSave? loaded, Dictionary<int, SavePlatoon> fresh)
    {
        var byName = new Dictionary<string, SavePlatoon>(StringComparer.Ordinal);
        foreach (var x in game.Platoons) byName.TryAdd(x.Name, x);

        var platoons = new Dictionary<int, SavePlatoon>();
        if (loaded is not null)
        {
            foreach (var (id, name) in loaded.RoamingPlatoons)
            {
                if (byName.TryGetValue(name, out var sp)) platoons[id] = sp;
            }
        }

        if (world.Saved is { } saved)
        {
            foreach (var sp in saved.Platoons)
            {
                if (sp.PlatoonId >= 0 && !sp.Despawned && byName.TryGetValue(sp.Name, out var written)) platoons[sp.PlatoonId] = written;
            }
        }

        foreach (var (id, sp) in fresh) platoons[id] = sp;
        return platoons;
    }

    /// <summary>
    /// The NPC squads the population made (a town's residents and bar squads, in the world or stored since their town unloaded, and roaming squads
    /// while they are in the world) as new platoons, so a save keeps them where they are: a new PLATOON with its <c>basetown</c>, <c>is resident</c>
    /// for a town's residents and the AI package running; its characters as new ones (look, kit, body). A saved never-made platoon, wild or of a
    /// town, is written into its original record once made. Other wild squads use WriteWildNpcs; roaming stand-ins without characters are skipped,
    /// except a campaign's (its war state names it). Returns the platoons written by world platoon id.
    /// </summary>
    static Dictionary<int, SavePlatoon> WriteFreshNpcs(
        SaveBuilder builder, World world, PopulationData data, SaveCaptureOptions options, SaveClock clock,
        IReadOnlyDictionary<string, FcsRecord> buildings,
        Dictionary<string, RaceData?> races, LoadedSave? loaded) =>
        new FreshNpcWriter(builder, world, data, options, clock, buildings, races).Write(loaded);

    /// <summary>
    /// Writes the population's NPC squads as new platoons (<see cref="WriteFreshNpcs"/>): the squads in the world, those stored since they left it,
    /// then a campaign's stand-ins.
    /// </summary>
    sealed class FreshNpcWriter
    {
        /// <summary>
        /// The save being built.
        /// </summary>
        readonly SaveBuilder _builder;

        /// <summary>
        /// The world saved.
        /// </summary>
        readonly World _world;

        /// <summary>
        /// The population's data.
        /// </summary>
        readonly PopulationData _data;

        /// <summary>
        /// The capture's options.
        /// </summary>
        readonly SaveCaptureOptions _options;

        /// <summary>
        /// The save's clock.
        /// </summary>
        readonly SaveClock _clock;

        /// <summary>
        /// The buildings' saved states, by instance.
        /// </summary>
        readonly IReadOnlyDictionary<string, FcsRecord> _buildings;

        /// <summary>
        /// The races' data, by record id.
        /// </summary>
        readonly Dictionary<string, RaceData?> _races;

        /// <summary>
        /// The save's game.
        /// </summary>
        readonly SaveGame _game;

        /// <summary>
        /// The save's factions, by id (the first of each).
        /// </summary>
        readonly Dictionary<string, SaveFaction> _factions = new(StringComparer.Ordinal);

        /// <summary>
        /// The save's towns' handles, by town instance.
        /// </summary>
        readonly Dictionary<string, Hand> _townHands = new(StringComparer.Ordinal);

        /// <summary>
        /// The save's platoons, by name (the first of each).
        /// </summary>
        readonly Dictionary<string, SavePlatoon> _byName = new(StringComparer.Ordinal);

        /// <summary>
        /// The platoons written, by world platoon id.
        /// </summary>
        readonly Dictionary<int, SavePlatoon> _written = [];

        /// <summary>
        /// The handles of town squads written before their first unload, while they still have only a squad id.
        /// </summary>
        readonly Dictionary<int, Hand> _townSquads = [];

        /// <summary>
        /// One fresh NPC platoon's member write job queued for parallel execution, with serials already assigned on the tick thread.
        /// </summary>
        readonly record struct FreshMembersJob(SavePlatoon Platoon, FactionData Faction, List<FreshMember> Members, CharacterCold? Lead,
            (int Portrait, int Handle)[] Serials);

        /// <summary>
        /// Queued member-writing jobs for all fresh platoons created in this pass.
        /// </summary>
        readonly List<FreshMembersJob> _memberJobs = [];

        /// <summary>
        /// The save the world was loaded from (null: a new game), whose characterless roaming platoons keep their records once made.
        /// </summary>
        LoadedSave? _loaded;

        /// <summary>
        /// A writer for the save being built: the save's factions, town handles and platoons indexed.
        /// </summary>
        public FreshNpcWriter(SaveBuilder builder, World world, PopulationData data, SaveCaptureOptions options, SaveClock clock,
            IReadOnlyDictionary<string, FcsRecord> buildings, Dictionary<string, RaceData?> races)
        {
            (_builder, _world, _data, _options, _clock, _buildings, _races) = (builder, world, data, options, clock, buildings, races);
            _game = builder.Game;
            foreach (var f in _game.Factions) _factions.TryAdd(f.Id, f);
            foreach (var t in _game.Towns)
            {
                if (t.Instance.Length > 0 && !t.Handle.IsNull) _townHands.TryAdd(t.Instance, t.Handle);
            }

            foreach (var x in _game.Platoons) _byName.TryAdd(x.Name, x);
        }

        /// <summary>
        /// Writes the squads in the world, the stored ones and the campaign's and code mods' stand-ins, executing character writes in parallel
        /// across platoons with pre-assigned serials; returns the platoons written by world platoon id.
        /// </summary>
        public Dictionary<int, SavePlatoon> Write(LoadedSave? loaded)
        {
            _loaded = loaded;
            WriteWorldSquads();
            WriteStoredSquads();
            WriteStandIns(loaded);
            RunPlatoonJobs(_world, _data, _options, _races, _memberJobs, (job, workerRaces) =>
            {
                WriteMembers(job.Platoon, job.Faction, job.Members, job.Lead, job.Serials, workerRaces);
                SetCharCount(job.Platoon);
            });
            WriteSeparated();

            return _written;
        }

        /// <summary>
        /// A split's <c>separated</c> hand names the parent's saved platoon even before its first unload. Leave a loaded hand alone unless the
        /// world has a new link, and write a null hand if the parent is gone. Our own mark says that it was split off all the same
        /// (<see cref="SavedPlatoon.SplitOffKey"/>), so a freed slave with no squad to go back to still leaves with the area after a load (#3911).
        /// </summary>
        void WriteSeparated()
        {
            var written = WrittenPlatoons(_game, _world, _loaded, _written);
            foreach (var (id, sp) in written)
            {
                if (_world.Platoons.Find(id) is not { } p) continue;

                Hand parent;
                if (p.SeparatedFrom >= 0)
                    parent = written.TryGetValue(p.SeparatedFrom, out var from) ? from.Handle : Hand.Null;
                else if (p.SeparatedFromSquad >= 0)
                    parent = _townSquads.GetValueOrDefault(p.SeparatedFromSquad, Hand.Null);
                else continue;

                parent.Write(sp.Record, "separated");
                sp.Record.Bools[SavedPlatoon.SplitOffKey] = true;
            }
        }

        /// <summary>
        /// The save's record a made platoon is written into: a save's never-made platoon once made, or one made afresh by regeneration, holds its
        /// squad in Stored beside its record (Platoon.Unmade); a save's characterless stand-in (a never-activated campaign or mod-spawn platoon) once made has no saved platoon but its
        /// roaming record, which it keeps as the original's saver keeps the platoon's (<c>FUN_140372ef0</c>).
        /// </summary>
        SavePlatoon? Into(Platoon? p)
        {
            if (p is { Saved: { } saved, Stored: not null }) return _byName.GetValueOrDefault(saved.Name);
            if (p is { Saved: null } && _loaded?.RoamingPlatoons.TryGetValue(p.Id, out var name) == true) return _byName.GetValueOrDefault(name);

            return null;
        }

        /// <summary>
        /// Whether a squad of the town and faction is written: a known town, a known faction not the player's.
        /// </summary>
        bool Writable(int town, int faction) =>
            town >= 0 && town < _data.Sites.Count && faction >= 0 && faction < _data.Factions.Count && faction != _data.PlayerFaction;

        /// <summary>
        /// A saved wild platoon made from its template has no placed town, but its generated characters belong in its original record.
        /// </summary>
        bool MadeWild(Platoon? platoon, int faction) =>
            platoon is { Wild: true, Stored: not null } && Into(platoon) is not null
            && faction >= 0 && faction < _data.Factions.Count && faction != _data.PlayerFaction;

        /// <summary>
        /// A captive split off a wild or homeless squad (<c>PopulationSystem.SplitCaptives</c>) has a platoon of its own and no town, and no other
        /// writer holds it: it is written here, townless, and loads as a homeless wild platoon (#677).
        /// </summary>
        bool TownlessCaptive(Platoon? platoon, int faction) =>
            platoon is { Saved: null, Wild: false } and ({ SeparatedFrom: >= 0 } or { SeparatedFromSquad: >= 0 })
            && faction >= 0 && faction < _data.Factions.Count && faction != _data.PlayerFaction;

        /// <summary>
        /// A wild-spawned slave platoon that received its own platoon without a loaded wild site.
        /// </summary>
        bool TownlessWild(Platoon? platoon, int faction) =>
            platoon is { Saved: null, Origin: < 0, SlaveCreated: true }
            && faction >= 0 && faction < _data.Factions.Count && faction != _data.PlayerFaction;

        /// <summary>
        /// A homeless squad a code mod drafted this session (<c>PopulationSystem.DraftSquad</c>): written townless, and loads as a homeless platoon.
        /// </summary>
        bool TownlessDraft(Platoon? platoon, int faction) =>
            platoon is { Saved: null, ModDrafted: true }
            && faction >= 0 && faction < _data.Factions.Count && faction != _data.PlayerFaction;

        /// <summary>
        /// Whether a squad of the town, platoon and faction is written here (<see cref="Writable"/>, <see cref="MadeWild"/>,
        /// <see cref="TownlessCaptive"/>, <see cref="TownlessWild"/>, <see cref="TownlessDraft"/>).
        /// </summary>
        bool Written(int town, Platoon? platoon, int faction) =>
            Writable(town, faction) || MadeWild(platoon, faction) || TownlessCaptive(platoon, faction) || TownlessWild(platoon, faction)
            || TownlessDraft(platoon, faction);

        /// <summary>
        /// The squads in the world (not a save's platoon), with their dead; one wiped out is written only as the original would
        /// (<see cref="WritesWiped"/>).
        /// </summary>
        void WriteWorldSquads()
        {
            var table = _world.Characters;
            foreach (var squad in _world.Squads.All)
            {
                if (_world.Projects.Arena?.Temporary(squad.Leader) == true) continue;

                Platoon? roamer = null;
                if (squad.PlatoonId >= 0)
                {
                    roamer = _world.Platoons.Find(squad.PlatoonId);
                    if (roamer is null || roamer.Saved is not null && roamer.Stored is null) continue;   // a save's platoon (WriteSavedNpcs)
                }

                int town = HomeOf(squad, roamer);
                if (!Written(town, roamer, squad.Faction)) continue;

                // The dead stay in the platoon's list as the original writes it (FUN_1404ff410, docs/game/character-stats.md "Corpses").
                var every = squad.Members.Where(m => table.IsAlive(m) && table.Cold(m.Slot) is { IsPlayer: false } c && OwnRecord(c)).ToList();
                var alive = every.Where(m => table.Cold(m.Slot)!.DiedTick < 0).ToList();
                var into = Into(roamer);
                var leader = WrittenLeader(squad, alive, every);
                bool declared = alive.Count == 0 && squad.Withheld.Count == 0 && DeclaredDead(squad, roamer);
                if (alive.Count == 0 && squad.Withheld.Count == 0 && !WritesWiped(roamer, into, every, declared))
                {
                    if (into is not null) _builder.RemovePlatoon(into);
                    continue;
                }

                var members = every
                    .Select(id => (table.Cold(id.Slot)!, table.Previous[id.Slot].Position, table.Previous[id.Slot].Yaw, id, id == leader))
                    .Concat(Withheld(squad))
                    .ToList();
                var sp = WriteWorldSquad(squad, roamer, members, into, declared);
                NoteSlaves(sp.Record, squad.Id);
                if (roamer is not null) _written[roamer.Id] = sp;
                else _townSquads[squad.Id] = sp.Handle;

                if (roamer is { Persistent: true }) sp.Record.Bools["persistent"] = true;   // a split-off prisoner's platoon
                if (roamer is { ModSplit: true }) sp.Record.Bools[SavedPlatoon.ModSplitKey] = true;
            }
        }

        /// <summary>
        /// The town a squad in the world is written under: its own, else (a homeless squad a campaign drafted, <c>PopulationSystem.DraftedPlatoon</c>)
        /// the home its platoon was given; -1 for a squad of no town otherwise (a captive split off one included, written townless, #677).
        /// </summary>
        static int HomeOf(Squad squad, Platoon? roamer)
        {
            if (squad.Town >= 0 || roamer is not { Saved: null, Wild: false, SlaveCreated: false, Origin: >= 0 }) return squad.Town;

            return PopulationSystem.SplitOff(roamer) ? squad.Town : roamer.Origin;
        }

        /// <summary>
        /// The members a code mod withholds from a squad in the world (<see cref="WithheldResidents"/>), written as members where they stood.
        /// </summary>
        static IEnumerable<FreshMember> Withheld(Squad squad) =>
            squad.Withheld.Select(w => (w.Member.Cold, w.Member.Position, w.Member.Yaw, CharacterId.None, false));

        /// <summary>
        /// Whether a squad in the world with no one left alive is declared dead: its platoon's flag, else (a town's squad of no platoon) unless its
        /// template <c>regenerates</c> and its town lives, as <c>Platoon::declareDead</c> (<c>FUN_140797090</c>) decides.
        /// </summary>
        bool DeclaredDead(Squad squad, Platoon? roamer)
        {
            if (roamer is not null) return roamer.Dead;

            var population = _world.SystemOf<PopulationSystem>();
            return !(squad.Town >= 0 && population?.Regenerates(squad.TemplateId, squad.Town) == true);
        }

        /// <summary>
        /// Whether a squad in the world with no one left alive is written with its dead (<paramref name="every"/>), as the original's saver does
        /// (<c>FUN_140372ef0</c>): one not <paramref name="declared"/> dead (a regenerating one) as usual, a save's never-made platoon once made
        /// (<paramref name="into"/>) with `never been activated` 0; a declared-dead one only by <see cref="KeepsDead"/> at its platoon's place, else
        /// at <see cref="LastPlace"/>.
        /// </summary>
        bool WritesWiped(Platoon? roamer, SavePlatoon? into, List<CharacterId> every, bool declared)
        {
            if (!declared) return into is not null || every.Count > 0;
            if (into is null && every.Count == 0) return false;

            return KeepsDead(_world, every, roamer?.Position ?? LastPlace(_world, every));
        }

        /// <summary>
        /// Whether a character gets a record of its own here (<see cref="SaveCapture.OwnRecord"/>).
        /// </summary>
        bool OwnRecord(CharacterCold cold) => SaveCapture.OwnRecord(_world, cold);

        /// <summary>
        /// Writes one squad in the world, with its platoon's state when it has one (else <c>dead</c> as <paramref name="declared"/>).
        /// </summary>
        SavePlatoon WriteWorldSquad(Squad squad, Platoon? roamer, List<FreshMember> members, SavePlatoon? into, bool declared)
        {
            var written = WritePlatoon(
                HomeOf(squad, roamer), squad.Faction, squad.TemplateId, squad.Purse, roamer is { Pinned: false, MovedOut: false }, squad.HomeBuilding,
                squad.Ai?.Current?.Id ?? roamer?.Package,
                members, squad.Shop, ai: AiSave.OfSquad(squad), memory: SnapshotOf(_world, squad.Id),
                imprisoned: roamer?.Imprisoned ?? false, dead: roamer?.Dead ?? declared, intact: roamer?.IntactFlag ?? squad.Ai?.Intact ?? true,
                at: roamer is null ? default : Ground(_world, roamer.Position), into: into,
                missionTown: squad.Ai is { } board && Ai.AiSystem.BoardMoves(board) && PopulationSystem.MissionSite(board) is >= 0 and var mission
                    ? mission
                    : roamer?.Target ?? -1,
                slaveCreated: roamer?.SlaveCreated ?? squad.SlaveCreated,
                canRegenerate: roamer?.CanRegenerate ?? !squad.SlaveCreated);

            // Moved out of a house the player bought with no other home: a resident no longer persistent, as the original's purchase leaves it.
            if (squad.MovedOut && squad.HomeBuilding is null) MarkMovedOut(written.Record);
            PackageSave.Write(written.Record, squad.Ai, _data, roamer is { Pinned: false, MovedOut: false } && !PackageSave.OwnPersistent(roamer));
            WriteCurrentTown(written.Record, squad.Ai);
            HomeLockSave.Write(written.Record, _world, squad);
            if (roamer is not null && into is null) WriteBaseTown(written.Record, roamer);
            if (roamer is { Superseded: true }) written.Record.Bools[SavedPlatoon.SupersededKey] = true;
            return written;
        }

        /// <summary>
        /// A squad whose house was bought, as the original's purchase leaves it (<see cref="WriteMovedOut"/>): <c>is resident</c> stays,
        /// <c>persistent</c> goes. The loader knows it by the two.
        /// </summary>
        static void MarkMovedOut(FcsRecord record) => (record.Bools["is resident"], record.Bools["persistent"]) = (true, false);

        /// <summary>
        /// Squads stored since they left the world: a town's since its town unloaded, a roaming one (Meitou) since it first left.
        /// </summary>
        void WriteStoredSquads()
        {
            foreach (var p in _world.Platoons.All)
            {
                if (p is not { State: PlatoonState.Unloaded, Stored: { } stored }) continue;
                if (!Written(p.Origin, p, p.Faction)) continue;

                // No one alive left: a declared-dead one is dropped, as the original's saver drops an unloaded dead platoon; another (a
                // regenerating one) is written as usual with its dead, and a made never-made one keeps its record.
                var into = Into(p);
                bool keepsEmpty = !p.Dead && p.Regenerate && _world.VendorRespawn && stored.Shop is { VendorAway: true };
                if (stored.Members.Count == 0 && (p.Dead || into is null && stored.Dead.Count == 0 && !keepsEmpty))
                {
                    if (into is not null) _builder.RemovePlatoon(into);
                    continue;
                }

                var members = stored.Members.Concat(stored.Dead).Select(m => (m.Cold, m.Position, m.Yaw, CharacterId.None, m.Leader)).ToList();
                _written[p.Id] = WritePlatoon(
                    p.Origin, p.Faction, p.TemplateId, p.Purse, !stored.Pinned, stored.HomeBuilding, p.Package ?? stored.Package,
                    members, stored.Shop, Ground(_world, p.Position), ai: stored.Ai, memory: stored.Memory,
                    imprisoned: p.Imprisoned, dead: p.Dead, intact: p.IntactFlag,
                    into: into, missionTown: p.Target, slaveCreated: p.SlaveCreated, canRegenerate: p.CanRegenerate);
                if (p.Persistent) _written[p.Id].Record.Bools["persistent"] = true;   // a split-off prisoner's platoon
                if (p.ModSplit) _written[p.Id].Record.Bools[SavedPlatoon.ModSplitKey] = true;
                if (p.MovedOut) MarkMovedOut(_written[p.Id].Record);   // its house was bought
                NoteSlaves(_written[p.Id].Record, stored.SquadId);
                if (p.Stay is { } stay) WriteCurrentTown(_written[p.Id].Record, stay);
                WriteBaseTown(_written[p.Id].Record, p);
                if (p.Superseded) _written[p.Id].Record.Bools[SavedPlatoon.SupersededKey] = true;
                if (p.Guest) WriteGuestAnchor(_written[p.Id].Record, stored.Anchor);
                if (p.Guest || Vector2.DistanceSquared(p.Position, stored.Anchor) > 1) _written[p.Id].Position = Ground(_world, p.Position);
            }
        }

        /// <summary>
        /// A town platoon's <c>basetown</c>: the TOWN its town was when it was stored (<see cref="Platoon.BaseTown"/>), so one of an older version
        /// stays refused after a load, as the original's activation refuses it; a mod's guest is written as one of its host's
        /// (<see cref="SavedPlatoon.GuestKey"/>).
        /// </summary>
        static void WriteBaseTown(FcsRecord record, Platoon p)
        {
            if (p.Guest) record.Bools[SavedPlatoon.GuestKey] = true;
            else if (p.BaseTown is { } home) record.Strings["basetown"] = home;
        }

        /// <summary>
        /// A campaign's or a code mod's stand-ins that never had their characters (not a save's: those are in it already).
        /// </summary>
        void WriteStandIns(LoadedSave? loaded)
        {
            foreach (var p in _world.Platoons.All)
            {
                bool standIn = p is { State: PlatoonState.Unloaded, Saved: null } && (p.Campaign is not null || p.ModSpawned || p.RaidReinforcement);
                if (!standIn || p.Stored is { Members.Count: > 0 } || !Writable(p.Origin, p.Faction)) continue;

                // The original's saver drops an unloaded declared-dead platoon (FUN_140372ef0).
                if (p.Dead || _written.ContainsKey(p.Id) || loaded?.RoamingPlatoons.ContainsKey(p.Id) == true) continue;

                // A platoon the game has not made yet, as the original writes one (FUN_140372ef0, Verified on a 1.0.68 save's campaign platoons): no
                // file, `never been activated`, its size as `char count` (which the load reads back as the men its campaign counts), filed in no
                // squad list (`squad index` -1) and with no package run yet.
                var written = _written[p.Id] = WritePlatoon(
                    p.Origin, p.Faction, p.TemplateId, p.Purse, true, null, null, [], null, Ground(_world, p.Position), imprisoned: p.Imprisoned,
                    dead: p.Dead, intact: p.IntactFlag, missionTown: p.Target, slaveCreated: p.SlaveCreated, canRegenerate: p.CanRegenerate);
                written.Record.Bools["never been activated"] = true;
                written.Record.Ints["squad index"] = -1;
                written.CharCount = p.Size;
            }
        }

        /// <summary>
        /// A new record, or (<paramref name="into"/>) a save's never-made platoon Meitou made from its template (Platoon.Unmade): its own record
        /// written back, as the original's saver does (FUN_140372ef0: <c>never been activated</c> 0, its file and char count); its pool, residency,
        /// town and home stay as the record has them.
        /// </summary>
        SavePlatoon WritePlatoon(int town, int factionIndex, string templateId, SquadPurse purse, bool roaming, TownBuilding? homeBuilding,
            string? package, List<FreshMember> members, Trading.Shop? shop, Vector3 at = default,
            AiSave? ai = null, SquadMemoryData? memory = null, bool imprisoned = false, bool dead = false, bool intact = true, SavePlatoon? into = null,
            int missionTown = -1, bool slaveCreated = false, bool canRegenerate = true)
        {
            var faction = _data.FactionRecord(factionIndex);
            var lead = members.FirstOrDefault(m => m.Leader);
            if (lead.Cold is null && members.Count > 0) lead = members[0];
            if (members.Count == 0) lead.Position = at;

            var platoon = PlatoonRecord(faction, templateId, members.Count, lead.Position, into);
            purse.Write(platoon);
            var record = platoon.Record;

            if (into is null) SetTown(record, town, templateId, roaming, homeBuilding, package, slaveCreated, canRegenerate);
            else if (homeBuilding is not null) NameResidents(record, homeBuilding, templateId);

            record.Bools["imprisoned"] = imprisoned;
            record.Bools["dead"] = dead;
            record.Bools["intact"] = intact;

            if (package is not null) record.Strings["currentPackage"] = package;
            if (roaming) record.Bools[RoamsKey] = true;
            else record.Bools.Remove(RoamsKey);
            if (missionTown >= 0 && missionTown != town && missionTown < _data.Sites.Count)
                record.Strings[MissionTownKey] = _data.Sites[missionTown].Town.Id;
            else record.Strings.Remove(MissionTownKey);
            ShopSave.Write(record, shop, _world, _data);
            WriteAi(record, ai);
            NoteMemory(record, memory);

            WriteMapArea(record, _data, lead.Position);
            if (members.Count > 0)
            {
                var serials = new (int Portrait, int Handle)[members.Count];
                for (int i = 0; i < members.Count; i++) serials[i] = (_builder.Serial(), _builder.Serial());
                _memberJobs.Add(new FreshMembersJob(platoon, faction, members, lead.Cold, serials));
            }
            else
            {
                SetCharCount(platoon);
            }

            return platoon;
        }

        /// <summary>
        /// A new town platoon's pool and home handles. Existing records keep their town metadata, including a wild one's nest or lack of a town.
        /// </summary>
        void SetTown(FcsRecord record, int town, string templateId, bool roaming, TownBuilding? homeBuilding, string? package, bool slaveCreated,
            bool canRegenerate)
        {
            // A townless platoon (TownlessCaptive, TownlessDraft, or an ungrouped slave platoon): the roaming pool, kept only as its platoon says.
            if (town < 0)
            {
                record.Ints["sqt"] = 2;
                record.Bools["persistent"] = false;
                if (!canRegenerate) record.Bools["canref"] = false;
                return;
            }

            var site = _data.Sites[town];

            // The TOWN the town is now (FUN_1404ffad0 compares it with the town's replacement).
            record.Strings["basetown"] = site.Replacement?.Id ?? site.Record.Id;
            record.Bools[SavedPlatoon.BaseTownKey] = true;
            MarkPools(record, town, site, templateId, roaming, homeBuilding, package, slaveCreated, canRegenerate);

            // Its town and home building by handle, as the original names them (docs/formats/save.md "NPC platoons").
            if (_townHands.TryGetValue(site.InstanceId, out var townHand)) townHand.Write(record, "hometown");
            if (homeBuilding is { } home && HomeHandle(_game, home) is { } homeHand) homeHand.Write(record, "homebuilding");
            if (homeBuilding is null) return;

            if (Progression.HubDistrict.IsPublic(homeBuilding)) record.Strings[SavedPlatoon.ProjectHomeKey] = homeBuilding.Key;
            NameResidents(record, homeBuilding, templateId);
        }

        /// <summary>
        /// The home's saved record names this platoon as its <c>residents</c> when the building carries the platoon's template (the original's
        /// building keeps the handle and the template of the same squad, Observed: a template is saved exactly on the states with a handle).
        /// </summary>
        void NameResidents(FcsRecord platoon, TownBuilding home, string templateId)
        {
            if (!_buildings.TryGetValue(home.Key, out var state) || _world.Fixtures.ResidentsTemplate(home) != templateId) return;

            Hand.Read(platoon, "handle").Write(state, "residents");
        }

        /// <summary>
        /// The platoon's record: the made never-made or remade one given its file back, else a new one (a stand-in with no characters gets no file).
        /// </summary>
        SavePlatoon PlatoonRecord(FactionData faction, string templateId, int count, Vector3 at, SavePlatoon? into)
        {
            if (into is not null)
            {
                // Made from its template into this platoon, its old characters deleted (FUN_1404ffad0): the squad is written anew.
                _builder.GiveFile(into);
                foreach (var old in into.Characters.ToList()) _builder.RemoveCharacter(into, old);
                into.Position = at;
                into.Record.Bools["never been activated"] = false;
                return into;
            }

            _factions.TryGetValue(faction.Id, out var state);
            var platoon = _builder.AddPlatoon(FreshName(_builder, state, faction.Name), faction.Name, faction.Id, templateId, at);
            if (count == 0)
            {
                // A stand-in with no characters: no platoon file, as the original writes a platoon that is not loaded (`content file` "platoon/").
                platoon.File = null;
                platoon.ContentFile = "platoon/";
            }

            return platoon;
        }

        /// <summary>
        /// A new platoon's pool, persistence and residency.
        /// </summary>
        void MarkPools(FcsRecord record, int town, TownSite site, string templateId, bool roaming, TownBuilding? homeBuilding, string? package,
            bool slaveCreated, bool canRegenerate)
        {
            int siteFaction = _data.FactionOfSite(town);

            // `sqt` is the town pool it counts against: 1 residents, bar squads and child slave platoons (FUN_140583a10), 2 roaming
            // (docs/formats/save.md "NPC platoons"). A template with `roaming military` is made in mode 2 even from a town's resident or slave list
            // (FUN_140583a10, Verified).
            record.Ints["sqt"] = !slaveCreated && roaming || _data.Db.Find(templateId)?.GetBool("roaming military") == true ? 2 : 1;

            // Residents and bar squads are persistent (the original keeps them off screen, docs/game/factions-squads-towns.md "Persistent
            // platoons"), roaming ones not but while they occupy a town.
            record.Bools["persistent"] = !roaming || Ai.AiSystem.Occupies(_data.Ai, package);

            // A squad with a home is a resident (every platoon of the samples with a file and a `homebuilding` has `is resident`, and only
            // those): a default resident too.
            record.Bools["is resident"] = !roaming && (homeBuilding is not null
                || ResidentHomes.Entries(site.Town, siteFaction >= 0 ? _data.FactionRecord(siteFaction) : null).Any(e => e.Id == templateId));
            if (!canRegenerate) record.Bools["canref"] = false;
        }

        /// <summary>
        /// Writes the platoon's characters as new ones using pre-assigned serials, each owned by its own faction (else the platoon's).
        /// </summary>
        void WriteMembers(SavePlatoon platoon, FactionData faction, List<FreshMember> members, CharacterCold? lead,
            (int Portrait, int Handle)[] serials, Dictionary<string, RaceData?> races)
        {
            for (int i = 0; i < members.Count; i++)
            {
                var m = members[i];
                int f = m.Cold.Faction;
                string owner = f >= 0 && f < _data.Factions.Count ? _data.FactionRecord(f).Id : faction.Id;
                WriteCharacter(
                    _builder, _world, _data, _options, _clock, _buildings, races, platoon, null, m.Cold, m.Position, m.Yaw, m.Id, owner,
                    ReferenceEquals(m.Cold, lead), orders: false, serials[i].Portrait, serials[i].Handle);
            }
        }
    }

    /// <summary>
    /// A stand-in's place (X, Z) on the ground.
    /// </summary>
    static Vector3 Ground(World world, Vector2 at) => new(at.X, world.Walkability.GroundHeight(at.X, at.Y), at.Y);

    /// <summary>
    /// Whether a squad of the player's is within 500 of a place (X, Z): the original's saver keeps a dead platoon then (<c>FUN_140372ef0</c>,
    /// 250000 squared).
    /// </summary>
    static bool PlayerNear(World world, Vector2 at)
    {
        var table = world.Characters;
        foreach (var s in world.Squads.All)
        {
            if (s.Faction == world.Player.Faction && !s.Dead && table.TryResolveNext(s.Leader, out int slot)
                && Vector2.DistanceSquared(new Vector2(table.Previous[slot].Position.X, table.Previous[slot].Position.Z), at) < 500f * 500f)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Whether a squad with no one left alive (<paramref name="dead"/>, its members) standing at <paramref name="at"/> (X, Z) is written with its
    /// dead: the original's saver (<c>FUN_140372ef0</c>) writes a declared-dead platoon only while a member is carried or a player's squad is
    /// within 500 of it (<see cref="PlayerNear"/>), and drops it otherwise.
    /// </summary>
    static bool KeepsDead(World world, List<CharacterId> dead, Vector2 at) =>
        dead.Any(m => world.Characters.Cold(m.Slot) is { CarriedBy.IsNone: false }) || PlayerNear(world, at);

    /// <summary>
    /// Where a squad of no platoon stood when its last member died (X, Z): that member's body, as the original's platoon place is the last one left
    /// alive's while one is (<c>FUN_1404fed50</c>) and stays put once none is.
    /// </summary>
    static Vector2 LastPlace(World world, List<CharacterId> dead)
    {
        var table = world.Characters;
        var last = dead.MinBy(m => table.Cold(m.Slot)?.DeadTicks(world.ClockTick) is >= 0 and var age ? age : long.MaxValue);
        return Flat(table.Previous[last.Slot].Position);
    }

    /// <summary>
    /// The member a squad is written as led by: its leader while alive, else its first living member; with no one alive its leader's body, else
    /// its first member's (its leader when it has no members).
    /// </summary>
    static CharacterId WrittenLeader(Squad squad, List<CharacterId> alive, List<CharacterId> every)
    {
        if (alive.Count > 0) return alive.Contains(squad.Leader) ? squad.Leader : alive[0];

        return every.Count == 0 || every.Contains(squad.Leader) ? squad.Leader : every[0];
    }

    /// <summary>
    /// A world point's X and Z.
    /// </summary>
    static Vector2 Flat(Vector3 at) => new(at.X, at.Z);

    /// <summary>
    /// The handle a platoon's <c>homebuilding</c> names a town building by: its state's <c>handle</c> when the save's zone file holds the building,
    /// else the handle of its level-data state, which the original gives the building when it loads a zone that has no saved state of it
    /// (docs/formats/save.md "Object handles"). Null when it has neither.
    /// </summary>
    static Hand? HomeHandle(SaveGame game, TownBuilding b)
    {
        if (game.Zones.TryGetValue(b.Zone, out var zone) && zone.BuildingList is { } list)
        {
            var entry = list.Instances.FirstOrDefault(i => i.Id == b.InstanceId);
            if (entry is not null
                && zone.File.Records.FirstOrDefault(r => r.RecordType == FcsRecordType.GamestateBuilding
                    && entry.States.Contains(r.StringId)) is { } state
                && Hand.Read(state, "handle") is { IsNull: false } saved)
                return saved;
        }

        return b.HandleSlot >= 0
            ? new Hand((int)FcsRecordType.Building, SaveZone.ContainerIdOf(b.Zone), ZoneContainerSerial, b.HandleSlot, b.HandleSerial)
            : null;
    }

    /// <summary>
    /// The package the blackboard of a loaded platoon's squad runs now; null for a platoon that is not loaded or has no package yet. The platoon's
    /// own <see cref="Platoon.Package"/> is the one it unloaded with last, so while its squad is in the world the blackboard's is the current one
    /// (the original writes the active platoon's, <c>FUN_140372ef0</c>).
    /// </summary>
    static string? LoadedPackage(World world, Platoon p) =>
        p.State == PlatoonState.Loaded ? world.Squads.Find(p.SquadId)?.Ai?.Current?.Id : null;

    /// <summary>
    /// The roaming platoons' positions and AI packages (<c>currentPackage</c>, docs/formats/save.md PLATOON) into their PLATOON records: the
    /// package its squad's blackboard runs while it is loaded (<see cref="LoadedPackage"/>), else the one it unloaded with, and the mark that it
    /// roams (<see cref="RoamsKey"/>). A characterless one (a
    /// stand-in the game had not made) that has left the world loses its record, as a despawned save platoon does.
    /// </summary>
    static void WriteRoaming(SaveBuilder builder, World world, LoadedSave loaded)
    {
        var names = new PlatoonNames(builder.Game);
        foreach (var (id, name) in loaded.RoamingPlatoons)
        {
            var platoon = names.First(name);
            if (platoon is null) continue;

            if (world.Platoons.Find(id) is not { } p)
            {
                if (!platoon.IsLoaded && platoon.Characters.Count == 0) RemovePlatoon(builder, names, platoon);
                continue;
            }

            var at = platoon.Position;
            platoon.Position = new Vector3(p.Position.X, at.Y, p.Position.Y);
            platoon.Record.Bools[RoamsKey] = true;
            // One the game has not made yet has run no package (FUN_140372ef0 writes the active platoon's).
            bool unmade = platoon.Record.Bools.GetValueOrDefault("never been activated");
            if (!unmade && (LoadedPackage(world, p) ?? p.Package) is { } package) platoon.Record.Strings["currentPackage"] = package;
        }
    }

    #endregion

    #region Locks and buildings

    /// <summary>
    /// The registered buildings' locks, doors, container contents and empty loose-item slots' waits, and the homes a lock-up round locked, into
    /// their zones' state records. A building the save has no record of is left out, except a level placement (one placed during the session) whose
    /// containers hold items: it gets a state record in its zone's file (<see cref="AddPlacedState"/>), since its level-edit state is rebuilt
    /// without them.
    /// </summary>
    static void WriteLocks(SaveGame game, World world, Dictionary<string, FcsRecord> buildings, WorldLevelData? levels)
    {
        var locks = world.Systems.OfType<Locks.LockSystem>().FirstOrDefault();
        Dictionary<string, BuildingPlacement>? placements = null;
        foreach (var b in world.Fixtures.Buildings)
        {
            if (!buildings.TryGetValue(b, out var state))
            {
                if (!world.Fixtures.HasContents(b) && !world.HomeRefill.Runs(b)) continue;

                // Civic shops have no level entry. Their live placement owns the same container state as a level shop.
                var building = world.Fixtures.PropertyBuilding(b);
                if (building is null || !Progression.HubDistrict.IsPublic(building) || building.Resolved?.Placement is not { } placement)
                {
                    if (levels is null) continue;
                    placements ??= levels.Buildings().GroupBy(p => p.Key, StringComparer.Ordinal)
                        .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
                    if (!placements.TryGetValue(b, out placement)) continue;
                }

                if (AddPlacedState(game, placement, levels) is not { } added) continue;

                buildings[b] = state = added;
            }

            world.Fixtures.WriteBuilding(b, state);
            if (locks is null) continue;

            if (locks.IsHouseLocked(world, b)) state.Bools[Locks.LockSystem.HouseLockedKey] = true;
            else state.Bools.Remove(Locks.LockSystem.HouseLockedKey);
        }

        world.ItemSlots.WriteDue(world, buildings);
        world.HomeRefill.Write(world, buildings);
    }

    /// <summary>
    /// Puts a level placement into its zone's file of the save: its instance in the building list and a GAMESTATE_BUILDING of its own, with the keys
    /// the building's fixtures read back (completeness, damage and height). Null when the zone has no file. The state has no handle, as a level
    /// building's state in the level data has none.
    /// </summary>
    static FcsRecord? AddPlacedState(SaveGame game, BuildingPlacement placement, WorldLevelData? levels)
    {
        if (!game.Zones.TryGetValue(placement.Zone, out var zone)) return null;

        var file = zone.File;
        var list = zone.BuildingList;
        if (list is null)
        {
            list = new FcsRecord { Type = (int)FcsRecordType.InstanceCollection, Id = NextRecordId(file), Name = "0",
                StringId = WorldLevelData.BuildingListId };
            file.Records.Add(list);
        }

        string stateId = placement.StateId ?? placement.InstanceId + "-S23";   // the hex of GAMESTATE_BUILDING (35)
        var state = new FcsRecord { Type = (int)FcsRecordType.GamestateBuilding, Id = NextRecordId(file), Name = "0", StringId = stateId };
        state.Bools["is complete"] = true;
        state.Bools["destroyed"] = placement.DestroyedOverride ?? false;
        state.Floats["world Y pos"] = placement.WorldY ?? placement.Position.Y;
        state.Ints["flags"] = 1;   // bit 0: outside

        // as the level edits write the same placement
        var stateZone = placement.StateZone ?? placement.Zone;
        var levelState = placement.StateId is not null ? levels?.Zones.GetValueOrDefault(stateZone)?.Find(placement.StateId) : null;
        string interior = EditedLayouts.BaseName(placement.LayoutName(levelState, exterior: false));
        string exterior = EditedLayouts.BaseName(placement.LayoutName(levelState, exterior: true));
        if (interior.Length > 0) state.Strings["interior layout name"] = interior;
        if (exterior.Length > 0) state.Strings["exterior layout name"] = exterior;
        file.Records.Add(state);
        list.Instances.RemoveAll(i => i.Id == placement.InstanceId);
        var instance = new FcsInstance
        {
            Id = placement.InstanceId,
            Target = placement.BuildingId,
            Position = placement.Position,
            Rotation = placement.Rotation,
        };
        instance.States.Add(stateId);
        list.Instances.Add(instance);
        return state;
    }

    /// <summary>
    /// Takes the next record id of the save file.
    /// </summary>
    static int NextRecordId(SaveFile file)
    {
        int id = file.Records.Count == 0 ? Math.Max(file.Data.NextId, 0) + 1 : Math.Max(file.Data.NextId, file.Records.Max(r => r.Id)) + 1;
        file.Data.NextId = id;   // later writers allocate from it (BuildingSave, Wild)
        return id;
    }

    #endregion

    #region Uniques and selection

    /// <summary>
    /// The unique-character table into the CAMERA record (docs/formats/save.md, <c>FUN_1409a8660</c>): <c>num usedUniques</c>, then per entry the
    /// CHARACTER id, state, player flag and handle; unclaimed imprisoned entries (the <c>prisoners</c> uniques) are left out, the load derives them
    /// again. The handle is the written character's when it is one of the player's squads, else the one the loaded save gave it, else null (engine:
    /// NPC handles are not tracked back from the writer).
    /// </summary>
    static void WriteUniques(SaveGame game, World world, PopulationData data, Dictionary<CharacterId, SaveCharacter> written)
    {
        var record = game.Camera.Record;
        SavedUnique.Clear(record);
        ClearUniqueClocks(record);
        foreach (var (id, e) in world.Uniques.All)
        {
            if (!e.Claimed && e.State == UniqueState.Imprisoned) continue;

            var hand = !e.Handle.IsNone && written.TryGetValue(e.Handle, out var sc) && !sc.Handle.IsNull ? sc.Handle : e.SavedHandle;
            if (InClan(world, e.Handle)) hand = Hand.Null;   // a clan's character is in the clans' files, not the original's

            string? faction = data.Relations.FactionOf(e.ResponsibleFaction)?.Id;
            new SavedUnique(id, (int)e.State, e.Player, hand, faction).Append(record);
            WriteUniqueClock(record, id, e);
        }

        foreach (var (id, count) in world.Uniques.AllRespawnCounts)
            if (count > 0) record.Ints[UniqueCharacters.RespawnsKey + id] = count;
    }

    /// <summary>
    /// Removes the boss respawn's clocks and respawn counts from the CAMERA record (Meitou's keys by CHARACTER id, docs/formats/save.md), before
    /// they are written again.
    /// </summary>
    static void ClearUniqueClocks(FcsRecord record)
    {
        static bool Away(string key) => key.StartsWith(UniqueCharacters.AwayKey, StringComparison.Ordinal);
        static bool Own(string key) => key.StartsWith(UniqueCharacters.OwnKey, StringComparison.Ordinal);
        static bool Respawns(string key) => key.StartsWith(UniqueCharacters.RespawnsKey, StringComparison.Ordinal);

        // The boss guards' keys too: both start with GuardsKey.
        static bool Guards(string key) => key.StartsWith(UniqueCharacters.GuardsKey, StringComparison.Ordinal);

        foreach (string key in record.Floats.Keys.Where(Away).ToList()) record.Floats.Remove(key);
        foreach (string key in record.Bools.Keys.Where(Own).ToList()) record.Bools.Remove(key);
        foreach (string key in record.Floats.Keys.Where(Guards).ToList()) record.Floats.Remove(key);
        foreach (string key in record.Bools.Keys.Where(Guards).ToList()) record.Bools.Remove(key);
        foreach (string key in record.Ints.Keys.Where(Respawns).ToList()) record.Ints.Remove(key);
    }

    /// <summary>
    /// One written unique's boss respawn clock: the game hour it was found away (while it is) and that it was a human player's (while set).
    /// </summary>
    static void WriteUniqueClock(FcsRecord record, string id, UniqueEntry e)
    {
        if (e.AwaySince >= 0) record.Floats[UniqueCharacters.AwayKey + id] = (float)e.AwaySince;
        if (e.PlayersOwn) record.Bools[UniqueCharacters.OwnKey + id] = true;

        // The boss guards' state: that they were boosted once, and the game hour they were found short (while they are).
        if (e.GuardsBoosted) record.Bools[UniqueCharacters.GuardsKey + id] = true;
        if (e.GuardsShortSince >= 0) record.Floats[UniqueCharacters.GuardsShortKey + id] = (float)e.GuardsShortSince;
    }

    /// <summary>
    /// Whether <paramref name="id"/> is a living character of a clan.
    /// </summary>
    static bool InClan(World world, CharacterId id) =>
        !id.IsNone && world.Characters.TryResolveNext(id, out int slot) && world.Players.IsOtherHuman(world.Characters.Cold(slot)?.Faction ?? -1);

    /// <summary>
    /// The selected characters, as the camera's selection handles.
    /// </summary>
    static void WriteSelection(SaveGame game, World world, Dictionary<CharacterId, SaveCharacter> written)
    {
        var camera = game.Camera;
        var record = camera.Record;
        for (int k = 0; record.Ints.ContainsKey($"selected_characters{k}I"); k++)
        {
            foreach (var part in new[] { "TYPE", "C", "CS", "I", "S" })
                record.Ints.Remove($"selected_characters{k}{part}");
        }

        int n = 0;
        foreach (var id in world.Player.Selection)
        {
            if (!written.TryGetValue(id, out var sc) || sc.Handle.IsNull) continue;

            if (n == 0) camera.SelectedCharacter = sc.Handle;
            sc.Handle.Write(record, $"selected_characters{n}");
            n++;
        }

        if (n == 0) camera.SelectedCharacter = Hand.Null;
    }

    #endregion
}
