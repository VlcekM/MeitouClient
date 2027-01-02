using System.Numerics;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Save;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Saving;

/// <summary>
/// Settings of <see cref="SaveLoader.Load"/>.
/// </summary>
public sealed class SaveLoadOptions
{
    /// <summary>
    /// Put the save's relation table into <c>PopulationData.Relations</c> (it is one table shared by the data; a loaded game replaces its start
    /// values).
    /// </summary>
    public bool ApplyRelations { get; init; } = true;

    /// <summary>
    /// Set the relation table to the FACTION records' start values first (an import without the save's relations; the table is shared by the data, so
    /// the last game's values would stay otherwise), and the factions the player knows to those of the setup
    /// (<see cref="PopulationData.KnownAtSetup"/>) instead of the save's.
    /// </summary>
    public bool ResetRelations { get; init; }

    /// <summary>
    /// Make the save's other platoons (not the player's) <see cref="Platoon"/> stand-ins in <see cref="World.Platoons"/>, at their saved positions,
    /// when they belong to a placed town: the population makes their saved characters when a zone near them is active (<see cref="SavedPlatoon"/>;
    /// town-bound ones are pinned to their town).
    /// </summary>
    public bool NpcPlatoons { get; init; } = true;

    /// <summary>
    /// The look of a spawned character, rolled by this source from the character's saved serial (the saved CHARACTER_APPEARANCE is not read into a
    /// drawable look yet). Null: no look.
    /// </summary>
    public IAppearanceSource? Appearances { get; init; }

    /// <summary>
    /// The world's town placements: each one the save has no state of (a town its mod list lacked when it was made) is given a fresh state, as an
    /// import gives it, so its pools, discovery and residents' town handles are kept from then on. Null: none given.
    /// </summary>
    public IReadOnlyList<Meitou.Data.World.TownPlacement>? Placements { get; init; }

    /// <summary>
    /// The level data whose town states hold the handles a fresh town state takes (<see cref="Placements"/>); null: new handles.
    /// </summary>
    public Meitou.Data.World.WorldLevelData? Levels { get; init; }
}

/// <summary>
/// Loads a <see cref="SaveGame"/> into a <see cref="World"/> (docs/simulation.md "Saves"): the clock, the factions' state and relations, the player's
/// money and platoons with their characters (positions, stats, medical state), the camera's selection, and the other platoons as stand-ins that make
/// their saved characters when their zone loads. Everything else a save holds (towns, war state, weather (the host restores it), research, zone
/// buildings, items, appearance sliders) stays in <see cref="LoadedSave.Source"/> for <see cref="SaveCapture"/> to carry on. Call it on a world that
/// has not run a tick yet and holds no characters.
/// </summary>
public static class SaveLoader
{
    /// <summary>
    /// Meitou-only CAMERA string: the world seed in decimal (docs/formats/save.md "CAMERA"). The original ignores it.
    /// </summary>
    public const string SeedKey = "meitou seed";

    /// <summary>
    /// Meitou-only CAMERA string: the player faction's custom uniform dye COLOR_DATA id (<see cref="Player.PlayerFaction.FactionColour"/>).
    /// </summary>
    public const string FactionColourKey = "meitou faction color";

    /// <summary>
    /// Meitou-only CAMERA string: the player faction's custom 3-letter multiplayer tag (<see cref="Player.PlayerFaction.FactionTag"/>).
    /// </summary>
    public const string FactionTagKey = "meitou faction tag";

    /// <summary>
    /// Meitou-only CAMERA string, written only when not empty: the MAP_ITEM ids the player faction read under Learn in place, joined by <c>|</c>
    /// (<see cref="Player.PlayerFaction.MapsRead"/>). The original ignores it.
    /// </summary>
    public const string MapsReadKey = "meitou maps read";

    /// <summary>
    /// Meitou-only CAMERA string, written only when non-empty: JSON-encoded admin-dismantled building stash for the first player faction
    /// (<see cref="Construction.DismantleStash"/>). The original ignores it.
    /// </summary>
    public const string DismantleStashKey = "meitou dismantle stash";

    /// <summary>
    /// Loads <paramref name="save"/> into <paramref name="world"/> (see the class summary); returns what the load kept and noted.
    /// </summary>
    public static LoadedSave Load(World world, SaveGame save, PopulationData data, SaveLoadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(save);
        ArgumentNullException.ThrowIfNull(data);
        options ??= new SaveLoadOptions();
        if (world.Tick != 0 || world.Characters.Count != 0)
            throw new InvalidOperationException("A save is loaded into a world that has not started and has no characters.");

        RestoreSeed(world, save);
        AddLackingTowns(save, data, options);
        var camera = save.Camera;
        var loaded = new LoadedSave { Source = save, Clock = new SaveClock(camera.Day, camera.Hour, camera.Minute) };
        RestoreLastingIds(world, save, loaded);
        RestoreLootRecovery(world, save, loaded);
        RestoreTerrain(world, save, loaded);
        RestoreDeadEnds(world, save, loaded);

        // The world's clock is the save's from the start: the first tick (run before the host sets it) makes the zones' saved platoons, whose
        // absolute hours (a shop's next restock) are read against it.
        world.GameHours = camera.Day * 24 + loaded.Clock.HourOfDay;
        NoteMissingMods(camera, data, loaded);

        // The data's towns are shared too: a claim of the last game would name its owners to what is loaded before the towns are.
        data.ClearClaims();

        // The table is shared by the data: its change count (read by the state hash) starts with this game, not the previous one of the session.
        if (options.ResetRelations) data.Relations.Reset();
        else if (options.ApplyRelations) data.Relations.RestartChanges();
        else data.Relations.DropClans();

        // Before anything resolves a faction id: the saved game's clans (docs/formats/save.md "Clans").
        ClanSave.AddClans(world, save, data, options, loaded);
        LoadFactions(save, data, options, loaded);
        TakeBaselines(data, loaded);
        int playerIndex = LoadPlayer(world, save, data, options);
        ClanSave.LoadState(world, save, data, options);
        var instanceOf = LoadFixtures(world, save, data);
        var handles = save.BuildHandles();
        var context = NewContext(world, save, data, options, loaded, handles, instanceOf, playerIndex);
        HookContainerOwners(world, data, context);
        LoadWorks(world, save, data, playerIndex, loaded, context);
        NotePlayerMachineOwners(world, data, context);

        var races = new Dictionary<string, RaceData?>(StringComparer.Ordinal);
        var parts = new Dictionary<string, BodyPartTemplate?>(StringComparer.Ordinal);
        var bySource = new Dictionary<SaveCharacter, CharacterId>();
        var assembly = new CharacterAssembly(data);
        LoadTowns(world, save, data, context);
        world.Projects.ClansRestored(world, data);
        world.Projects.RestoreDistrict(world, data);
        TownTwins.Make(world, data);   // the twins the save does not hold, and the place of those it does
        Construction.TownRefit.SizeTwins(world, data);
        LoadPlatoons(world, save, data, options, loaded, playerIndex, races, parts, bySource, assembly, context);
        ChristmasOutfitSave.Restore(world, bySource);
        LinkSlavePlatoons(world, context);

        // Stolen items name their owners once those are made (the rest as NPC platoons are).
        context.ResolveOwners(world);

        // What the player's squads remembered (an NPC not made yet is named once it is).
        if (context.Memory is { } memory)
        {
            foreach (var lp in loaded.PlayerPlatoons.Concat(loaded.ClanPlatoons))
                memory.Restore(lp.Squad.Id, context.ReadMemory(lp.Platoon.Record));
            context.ResolveMemories();
        }

        RestoreSelection(world, camera, handles, bySource, playerIndex);

        // On a server no remote seat is connected at load: resolve saved carry links among loaded characters first so a carrier drops a carried
        // player before both depart (otherwise their unresolved handles stay pending and warp the carried player back when both later log in), then
        // unload unattended human characters immediately before tick 1 so offline players' squads never wake zones or face attacks after a restart.
        if (world.Settings.Server is not null)
        {
            world.SystemOf<Carrying.CarrySystem>()?.RestoreSavedLinks(world);
            world.Departures.DepartOnLoad(world);
        }

        // The save's platoons are the world's start: the code mods' platoon observers hear only of changes from the first tick.
        world.Platoons.ForgetNotices();
        return loaded;
    }

    /// <summary>
    /// A fresh state for each placed town the save has none of (<see cref="SaveLoadOptions.Placements"/>), as an import gives it: without one nothing
    /// of the town is kept (its pools' <c>started</c>, discovery, artifacts, its residents' <c>hometown</c>), so it makes its residents again at every
    /// load beside the saved ones (#2047).
    /// </summary>
    static void AddLackingTowns(SaveGame save, PopulationData data, SaveLoadOptions options)
    {
        if (options.Placements is not { } placements) return;

        var lacking = SaveImport.TownsLacking(save, placements);
        if (lacking.Count > 0) SaveCapture.AddFreshTowns(new SaveBuilder(save), data, lacking, options.Levels);
    }

    /// <summary>
    /// Takes the world seed a Meitou save was made with.
    /// </summary>
    static void RestoreSeed(World world, SaveGame save)
    {
        // The seed a Meitou save was made with (its seeded layout: the nests it did not write roll again where they were); a base save keeps the
        // world's.
        if (save.Camera.Record.Strings.GetValueOrDefault(SeedKey) is { } seedText
            && ulong.TryParse(seedText, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out ulong seed))
        {
            world.RestoreSeed(seed);
        }
    }

    /// <summary>
    /// The lasting ids code mods gave the save's characters (docs/modding.md "Character ids"), before any character is made: each is given as its
    /// character is made. A save without the file (the original's, or one where no mod asked) gives none; an unreadable file gives none, with a note.
    /// </summary>
    static void RestoreLastingIds(World world, SaveGame save, LoadedSave loaded)
    {
        if (save.LastingIds is null) return;

        if (SaveLastingIds.Read(save.LastingIds) is { } contents) world.LastingIds.Load(contents, save);
        else loaded.Notes.Add($"{SaveFolder.LastingIdsName} could not be read; the characters have no lasting ids.");
    }

    /// <summary>
    /// The lost blueprint recovery the save keeps (docs/game/loot-recovery.md), before any item is made. A save without the file (older, or the
    /// original's) leaves the tracking incomplete, so nothing is ever restored in it; an unreadable file does the same, with a note.
    /// </summary>
    static void RestoreLootRecovery(World world, SaveGame save, LoadedSave loaded)
    {
        var contents = SaveLootRecovery.Read(save.LootRecovery);
        if (contents is null && save.LootRecovery is not null)
            loaded.Notes.Add($"{SaveFolder.LootRecoveryName} could not be read; lost blueprints are not recovered in this game.");

        world.LootRecovery.Load(contents);
    }

    /// <summary>
    /// The terrain and map patches the save keeps (docs/game/terrain-patches.md, docs/game/map-patches.md), before anything is stood on the ground. A save without the file has none; an
    /// unreadable file gives none, with a note.
    /// </summary>
    static void RestoreTerrain(World world, SaveGame save, LoadedSave loaded)
    {
        if (!world.Terrain.Load(save.TerrainPatches))
            loaded.Notes.Add($"{SaveFolder.TerrainPatchesName} could not be read; the ground is as the world was made.");
        if (!world.Maps.Load(save.MapPatches))
            loaded.Notes.Add($"{SaveFolder.MapPatchesName} could not be read; the maps are as the world was made.");
        if (!world.MapFeatures.Load(save.LevelEditorFiles.GetValueOrDefault("features.dat")))
            loaded.Notes.Add("meitou-level-edits/features.dat could not be read; map features are as the world was made.");
        if (!world.FogVolumes.Load(save.LevelEditorFiles.GetValueOrDefault("fogfeatures.dat")))
            loaded.Notes.Add("meitou-level-edits/fogfeatures.dat could not be read; fog volumes are as the world was made.");
    }

    /// <summary>
    /// The dead ends the player's groups have found (docs/game/group-travel.md). An unreadable file gives none, with a note.
    /// </summary>
    static void RestoreDeadEnds(World world, SaveGame save, LoadedSave loaded)
    {
        if (!world.DeadEnds.Load(save.DeadEnds))
            loaded.Notes.Add($"{SaveFolder.DeadEndsName} could not be read; groups find their dead ends anew.");
    }

    /// <summary>
    /// Notes the data files the save was made with that this game does not load.
    /// </summary>
    static void NoteMissingMods(SaveCamera camera, PopulationData data, LoadedSave loaded)
    {
        // The CAMERA's mods list names the data files the save was made with (without extension; gamedata.base as "base", docs/formats/save.md).
        var running = new HashSet<string>(data.Db.Files.Select(f => f == "gamedata.base" ? "base" : Path.GetFileNameWithoutExtension(f)),
            StringComparer.OrdinalIgnoreCase);
        foreach (var mod in camera.Record.References.GetValueOrDefault("mods") ?? [])
            if (!running.Contains(mod.TargetStringId)) loaded.MissingMods.Add(mod.TargetStringId);
        if (loaded.MissingMods.Count > 0)
            loaded.Notes.Add($"Made with data files this game does not load: {string.Join(", ", loaded.MissingMods)}.");
    }

    /// <summary>
    /// The relations, ranks, trust and wars as loaded, which a save written later compares against.
    /// </summary>
    static void TakeBaselines(PopulationData data, LoadedSave loaded)
    {
        loaded.RelationBaseline = Snapshot(data.Relations);
        loaded.RankBaseline = [.. Enumerable.Range(0, data.Relations.Count).Select(data.Relations.Rank)];
        loaded.TrustBaseline = [.. Enumerable.Range(0, data.Relations.Count).Select(data.Relations.GlobalTrust)];
        loaded.WarBaseline = [.. Enumerable.Range(0, data.Relations.Count * data.Relations.Count)
            .Select(i => data.Relations.AtWar(i / data.Relations.Count, i % data.Relations.Count))];
    }

    /// <summary>
    /// The player: its faction (renamed or not), money, squad AI switches, bed, dialogue line uses, maps read, town knowledge, known factions and
    /// uniques; returns its faction.
    /// </summary>
    static int LoadPlayer(World world, SaveGame save, PopulationData data, SaveLoadOptions options)
    {
        var camera = save.Camera;
        var playerFaction = save.PlayerFaction;
        int playerIndex = playerFaction is not null && data.FactionIndex(playerFaction.Id) is var pi and >= 0 ? pi : data.PlayerFaction;
        world.Player.Faction = playerIndex;
        world.Player.Money = camera.PlayerMoney;

        // A renamed player faction (the CAMERA's name differs from the data's).
        world.Player.FactionName =
            camera.PlayerFactionName is { Length: > 0 } savedName && playerIndex >= 0 && savedName != data.FactionRecord(playerIndex).Name
                ? savedName
                : null;
        world.Player.FactionTag =
            camera.Record.Strings.TryGetValue(FactionTagKey, out var savedTag) && savedTag.Length > 0
                ? PlayerSystem.NormalizeFactionTag(savedTag)
                : null;
        world.Player.FactionColour =
            camera.Record.Strings.TryGetValue(FactionColourKey, out var savedColour) && savedColour.Length > 0
                ? savedColour
                : null;
        data.FactionColourOf = index => world.Players.Of(index)?.FactionColour;
        world.Player.SquadAi = SquadAiKeys.Read(camera.Record);
        if (camera.Record.Bools.ContainsKey("ditch") && camera.Record.Ints.TryGetValue(SquadAiKeys.FormationKey, out int formation))
            SquadAiKeys.SetFormation(world, playerIndex, formation, data.Factions);

        // The original's loader reads `bl` only from a save holding the advanced options (float `cod`; docs/game/character-stats.md).
        world.Player.BanditsLoot = !camera.Record.Floats.ContainsKey("cod") || camera.Record.Bools.GetValueOrDefault("bl", true);
        BedSave.Read(camera.Record, world);
        LineUseSave.Read(camera.Record, world, data.Dialogue);
        if (camera.Record.Strings.GetValueOrDefault(MapsReadKey) is { Length: > 0 } mapsRead)
            world.Player.Seat.Faction.SetMapsRead(mapsRead.Split('|', StringSplitOptions.RemoveEmptyEntries));
        if (camera.Record.Strings.GetValueOrDefault(DismantleStashKey) is { Length: > 0 } dismantleStash)
            world.Player.Seat.Faction.DismantleStash.DecodeJson(dismantleStash);
        LoadTownKnowledge(save, data, world.Player);
        world.Player.KnownFactions = KnownFactions(playerFaction, data, world.Player, options);
        LoadUniques(camera.Record, data, world.Uniques);

        return playerIndex;
    }

    /// <summary>
    /// The building states the fixtures take when their towns register; returns the instance id of each state record.
    /// </summary>
    static Dictionary<FcsRecord, string> LoadFixtures(World world, SaveGame save, PopulationData data)
    {
        // Building locks and doors are taken from the zones when their town registers; held characters name their bed or cage by building instance.
        var buildingStates = HeldSave.BuildingStates(save);
        world.Fixtures.Saved = save.Clans is { } clans ? ClanBuildingSave.Overlay(world, data, buildingStates, clans) : buildingStates;
        world.Fixtures.SavedPlayer = save.PlayerFaction?.Id;
        world.Fixtures.SavedSpots = HeldSave.BuildingSpots(save);
        world.Fixtures.SavedPieces = new SavedPieces(save);
        world.ItemSlots.SavedPlaces = new SavedPlaces(save.Zones.Values);
        world.Fixtures.Items = data.Items;
        var instanceOf = new Dictionary<FcsRecord, string>(ReferenceEqualityComparer.Instance);
        foreach (var (instance, record) in buildingStates) instanceOf[record] = instance;

        return instanceOf;
    }

    /// <summary>
    /// An imported zone resets NPC building state even when a player building keeps the zone file (FUN_1409ffad0: "imported" key presence).
    /// </summary>
    static bool HasSavedBuildingState(KeyValuePair<Meitou.Data.World.ZoneCoordinate, SaveZone> entry) =>
        entry.Value.BuildingList?.Bools.ContainsKey("imported") != true;

    /// <summary>
    /// The research, the Extra Extensions variables, the player's buildings and machines, the NPC town and rock machines and the zones' loose items.
    /// </summary>
    static void LoadWorks(World world, SaveGame save, PopulationData data, int playerIndex, LoadedSave loaded, SavedPopulation context)
    {
        var camera = save.Camera;
        var playerFaction = save.PlayerFaction;

        // The research the player has finished, and the buildings the player made (docs/simulation.md "Buildings").
        ResearchSave.Load(save.Research, world.Research, data.Db);
        VariableSave.Load(save, world, data.Db);
        if (playerFaction is not null) BuildingSave.Read(save, world, data.Db, playerFaction.Id, playerIndex, data);

        // The machines of the player's complete buildings: recipe slots, storage, farms (docs/simulation.md "Production").
        if (playerFaction is not null && world.Systems.OfType<Production.ProductionSystem>().FirstOrDefault() is { } production)
            MachineSave.Read(save, world, production, data.Items);

        // The machines of NPC town buildings, which take their buildings' saved state when their towns register (older saves: the CAMERA keys, now),
        // and of worked rocks (docs/formats/save.md "Town machines", "Rock machines").
        if (world.Systems.OfType<Production.ProductionSystem>().FirstOrDefault() is { } townProduction)
        {
            HookTownMachines(world, save, data, context, townProduction);
            TownMachineSave.Read(camera.Record, world, townProduction);
            RockMachineSave.Read(camera.Record, world, townProduction);
        }

        // The clans' outposts, buildings and rocks, which the original's files cannot hold (docs/formats/save.md "Clans").
        if (save.Clans is { } clans) ClanBuildingSave.Restore(world, clans, data);

        // Player-listed town houses on the global multiplayer market.
        HouseMarketSave.Load(world, data, save);

        // An outpost without a building, once the houses other factions hold are back in theirs; a save of the original keeps what it lists.
        if (camera.Record.Strings.ContainsKey(SeedKey)) Construction.TownRefit.RemoveEmpty(world);

        // The loose items of the zone files (docs/simulation.md "Ground items"); a non-imported saved zone is not loaded fresh (no nest items).
        world.SavedZones.UnionWith(save.Zones.Where(HasSavedBuildingState).Select(entry => entry.Key));
        if (GroundItemSave.Load(save, world, data.Items, id => GroundItemSave.OwningFaction(data, id), context) is > 0 and var lost)
            loaded.Notes.Add($"{lost} loose items name records this game does not have; they stay in the zone files.");
    }

    /// <summary>
    /// What a town machine just made takes from the loaded save (<see cref="TownMachineSave.Restorer(SaveGame, ItemFactory)"/>, its layout
    /// object's <see cref="TownMachineSave.PieceRestorer(SaveGame, ItemFactory)"/>), its storage's stolen items marked as a character's carried
    /// ones. Set before the older saves' CAMERA keys make machines.
    /// </summary>
    static void HookTownMachines(World world, SaveGame save, PopulationData data, SavedPopulation context, Production.ProductionSystem production)
    {
        production.RestoreTownMachine = TownMachineSave.Restorer(save, data.Items, production, NoteMachine, data.Factions);
        production.RestorePieceMachine = TownMachineSave.PieceRestorer(save, data.Items, production, NoteMachine, data.Factions);

        void NoteMachine(Production.Machine m)
        {
            if (m.Storage is not { } storage) return;

            context.NoteOwners(storage, Player.HeldItemTheft.OwnerOf(world, m.Site), data);
            context.ResolveOwners(world);
        }
    }

    /// <summary>
    /// Marks the stolen items of the player's machines whose inventory the save held (<see cref="MachineSave.Read"/>) for their owner faction, then
    /// notes them as loaded again, so an untouched storage is still not written back. Town machines are marked as they are made
    /// (<see cref="HookTownMachines"/>).
    /// </summary>
    static void NotePlayerMachineOwners(World world, PopulationData data, SavedPopulation context)
    {
        foreach (var m in world.Machines.All)
        {
            if (m.LoadedItems is null || m.Storage is not { } storage || Production.ProductionSystem.IsTownWork(m.Site)) continue;

            context.NoteOwners(storage, Player.HeldItemTheft.OwnerOf(world, m.Site), data);
            MachineSave.Loaded(m, data.Factions);
        }
    }

    /// <summary>
    /// What a container restored when its building registers takes from the load: the factions its saved stolen marks name, and the stolen marks
    /// of the original's furniture inventories.
    /// </summary>
    static void HookContainerOwners(World world, PopulationData data, SavedPopulation context)
    {
        world.Fixtures.FactionIndexOf = data.FactionIndex;
        world.Fixtures.SavedFactions = data.Factions;
        world.Fixtures.NoteContainerOwners = NoteContainer;

        void NoteContainer(Items.Inventory grid, int owner)
        {
            context.NoteOwners(grid, owner, data);
            context.ResolveOwners(world);
        }
    }

    /// <summary>
    /// The saved population the NPC platoons are made from when their zones load, with the nests and the towns' states.
    /// </summary>
    static SavedPopulation NewContext(World world, SaveGame save, PopulationData data, SaveLoadOptions options, LoadedSave loaded,
        SaveHandles handles, Dictionary<FcsRecord, string> instanceOf, int playerIndex)
    {
        // The NPC platoons are made when their zones load; what that needs stays with the world (docs/simulation.md "Saves").
        var context = new SavedPopulation
        {
            MeitouWritten = save.Camera.Record.Strings.ContainsKey(SeedKey),
            Handles = handles,
            InstanceOf = instanceOf,
            Appearances = options.Appearances,
            Clock = loaded.Clock,
            PlayerFaction = playerIndex,
        };
        world.Saved = context;
        context.Memory = world.Systems.OfType<Dialogue.DialogueSystem>().FirstOrDefault()?.Memory;
        ReadNests(save, world, data, context);
        foreach (var town in save.Towns)
            if (!town.IsNest && town.Instance.Length > 0) context.TownStates.TryAdd(town.Instance, town.Record);
        ReadSlaveLists(save, context);
        ClanSave.ReadExtras(world, save, data, context);

        return context;
    }

    /// <summary>
    /// The towns' cleared camps, once each town has its owner (a change of owner forgets them).
    /// </summary>
    static void LoadClearedCamps(PopulationData data, SavedPopulation context)
    {
        foreach (var site in data.Sites)
        {
            if (site.InstanceId.Length == 0 || !context.TownStates.TryGetValue(site.InstanceId, out var state)) continue;

            foreach (string home in TownCamps.Read(state)) site.MarkCamp(home, cleared: true);
        }
    }

    /// <summary>
    /// The towns' replacements and ruins, the town handles the war states name, and the factions' wars and prosperity.
    /// </summary>
    static void LoadTowns(World world, SaveGame save, PopulationData data, SavedPopulation context)
    {
        // The towns' replacements (replacementTown: the TOWN in their place, "" none), the code mods' guest flags and claims, before anything houses
        // them.
        data.ClearReplacements();

        foreach (var site in data.Sites)
        {
            if (site.InstanceId.Length == 0 || !context.TownStates.TryGetValue(site.InstanceId, out var state)) continue;

            data.Guests.Read(site.Index, state);
            if (TownClaims.Read(state) is { } held) data.SetClaim(site.Index, held);
            if (state.Strings.GetValueOrDefault("replacementTown") is not { Length: > 0 } replacement) continue;

            // A replacement the data lacks (a removed mod's TOWN) is kept in the save only: the town stands as its own record meanwhile.
            if (data.Db.Find(replacement) is { Type: FcsRecordType.Town } record)
                data.SetReplacement(site.Index, TownData.From(record));
            else
                site.KeepUnknownReplacement(replacement);
        }

        LoadClearedCamps(data, context);
        world.Fixtures.GivenFromSave(world, data);
        world.Fixtures.SwapsFromSave(world, data, save, context.TownStates);   // the buildings their factions have there
        world.Fixtures.LayoutsFromSave(world, data, save, context.Handles);   // the layouts the original furnished the saved buildings with
        world.Fixtures.RuinsFromSave(world, data);

        foreach (var site in data.Sites)
        {
            if (site.Replacement is not null || site.Held is { Furnished: true })
                world.Fixtures.ApplyTownRuins(world, data, site.Index);   // the ruins its residents made
        }

        // The war states, and the town handles their targets and homes name (docs/formats/save.md WAR_SAVESTATE).
        var siteOf = data.Sites.Where(s => s.InstanceId.Length > 0).GroupBy(s => s.InstanceId).ToDictionary(g => g.Key, g => g.First().Index,
            StringComparer.Ordinal);

        foreach (var town in save.Towns)
        {
            if (!town.IsNest && siteOf.TryGetValue(town.Instance, out int site) && !town.Handle.IsNull)
                context.TownSites.TryAdd((town.Handle.C, town.Handle.Cs), site);
        }

        foreach (var f in save.Factions)
        {
            if (f.War is { } war) context.Wars.TryAdd(f.Id, war);

            context.Prosperity.TryAdd(f.Id, f.Prosperity);
        }
    }

    /// <summary>
    /// The platoons: the player's loaded ones with their characters, the others as stand-ins (with the campaign homes the wars give them).
    /// </summary>
    static void LoadPlatoons(World world, SaveGame save, PopulationData data, SaveLoadOptions options, LoadedSave loaded, int playerIndex,
        Dictionary<string, RaceData?> races, Dictionary<string, BodyPartTemplate?> parts, Dictionary<SaveCharacter, CharacterId> bySource,
        CharacterAssembly assembly, SavedPopulation context)
    {
        var playerFaction = save.PlayerFaction;
        var campaignHomes = WarSave.PlatoonHomes(context.Wars.Values);

        foreach (var platoon in save.Platoons)
        {
            bool mine = playerFaction is not null && platoon.FactionId == playerFaction.Id;

            if (mine && platoon.IsLoaded)
            {
                LoadPlayerPlatoon(world, platoon, data, options, loaded, playerIndex, races, parts, bySource, assembly, context,
                    loaded.PlayerPlatoons, loaded.SpawnedSlots);
            }
            else if (!mine && options.NpcPlatoons)
            {
                LoadNpcPlatoon(world, platoon, data, loaded, context,
                    campaignHomes.TryGetValue((platoon.Handle.C, platoon.Handle.Cs), out var home) ? home : null);
            }
        }

        if (context.MeitouWritten && options.NpcPlatoons) RecoverSeparatedParents(world);

        LoadClanPlatoons(world, save, data, options, loaded, races, parts, bySource, assembly, context);
        if (loaded.PlayerPlatoons.Count > 0) world.Player.Squad = loaded.PlayerPlatoons[0].Squad.Id;

        // A save from before the squad of the dead keeps a dead member in its ordinary squad: it goes there now, unannounced, as its death was
        // posted when it happened.
        SquadManagement.BuryDead(world, data.Db, announce: false);
    }

    /// <summary>
    /// Earlier Meitou saves lost the parent of a captive split from a newly made town squad. Only recover a missing hand when one resident
    /// squad of that exact faction and template belongs to the same placed town. The usual release and distance checks still apply.
    /// </summary>
    static void RecoverSeparatedParents(World world)
    {
        var residents = world.Platoons.All
            .Where(p => p is { Origin: >= 0, Saved: { Pinned: true, SplitOff: false } })
            .ToLookup(p => (p.Origin, p.Faction, p.TemplateId));

        foreach (var child in world.Platoons.All)
        {
            if (child is not { Origin: >= 0, Dead: false, Saved: { Pinned: false, Separated.IsNull: true } saved }) continue;
            if (saved.Members.Count != 1 || !saved.Source.Record.Bools.GetValueOrDefault(SaveCapture.RoamsKey)) continue;
            if (saved.Source.Record.Strings.GetValueOrDefault("currentPackage") != PopulationSystem.CapturedPackage) continue;

            var matches = residents[(child.Origin, child.Faction, child.TemplateId)];
            if (matches.Count() != 1) continue;

            var parent = matches.First();
            if (parent.Dead || parent.Saved is not { } home || !IsResident(home.Source)) continue;
            if (home.Source.FactionId != saved.Source.FactionId || home.Source.Handle.IsNull) continue;

            child.SeparatedFrom = parent.Id;
        }
    }

    /// <summary>
    /// The clans' platoons (<see cref="SaveClans.Platoons"/>) as squads of their clans, with their characters. One whose clan was not restored
    /// (<see cref="ClanSave.AddClans"/>) is left out, with a note.
    /// </summary>
    static void LoadClanPlatoons(World world, SaveGame save, PopulationData data, SaveLoadOptions options, LoadedSave loaded,
        Dictionary<string, RaceData?> races, Dictionary<string, BodyPartTemplate?> parts, Dictionary<SaveCharacter, CharacterId> bySource,
        CharacterAssembly assembly, SavedPopulation context)
    {
        foreach (var platoon in save.Clans?.Platoons ?? [])
        {
            int clan = data.Relations.IndexOf(platoon.FactionId);
            if (!data.Relations.IsClan(clan) || !platoon.IsLoaded)
            {
                loaded.Notes.Add($"{platoon.Name}: its clan {platoon.FactionId} is not in this game; the squad is left out.");
                continue;
            }

            LoadPlayerPlatoon(world, platoon, data, options, loaded, clan, races, parts, bySource, assembly, context, loaded.ClanPlatoons,
                loaded.ClanSpawnedSlots);
        }
    }

    /// <summary>
    /// The camera's selection, and the squad the squad bar shows: the selected character's, else the first in order with members.
    /// </summary>
    static void RestoreSelection(World world, SaveCamera camera, SaveHandles handles, Dictionary<SaveCharacter, CharacterId> bySource,
        int playerIndex)
    {
        // The selection.
        var selected = new List<Hand> { camera.SelectedCharacter };
        for (int k = 0; camera.Record.Ints.ContainsKey($"selected_characters{k}I"); k++)
            selected.Add(Hand.Read(camera.Record, $"selected_characters{k}"));

        foreach (var h in selected)
        {
            if (h.IsNull || handles.Character(h) is not { } c || !bySource.TryGetValue(c, out var id)) continue;
            if (!PlayerState.SelectGateAdmits(world.Characters, id)) continue;

            if (!world.Player.Selection.Contains(id)) world.Player.Selection.Add(id);
        }

        // The squad bar shows the selected character's squad, else the first in order with members.
        if (world.Player.Selection.Count > 0 && world.Characters.Cold(world.Player.Selection[0].Slot) is { } first
            && world.Squads.Find(first.SquadId) is { PlatoonId: < 0, Dead: false } shown
            && shown.Faction == playerIndex)
        {
            world.Player.Squad = shown.Id;
        }
        else if (SquadManagement.LedSquads(world) is { Count: > 0 } squads)
            world.Player.Squad = (squads.FirstOrDefault(s => s.Members.Count > 0) ?? squads[0]).Id;
    }

    /// <summary>
    /// The relation table as a flat array, faction by faction, row by row.
    /// </summary>
    internal static float[] Snapshot(FactionRelations relations)
    {
        int n = relations.Count;
        var all = new float[n * n];
        for (int a = 0; a < n; a++)
            for (int b = 0; b < n; b++) all[a * n + b] = relations.Get(a, b);

        return all;
    }

    /// <summary>
    /// The unique-character table of the CAMERA record (docs/formats/save.md, <c>FUN_1409aa270</c>): each entry claimed with its state, player flag
    /// and handle; one whose CHARACTER id does not resolve is dropped. Live handles are bound when the characters are made.
    /// </summary>
    static void LoadUniques(FcsRecord camera, PopulationData data, UniqueCharacters uniques)
    {
        foreach (var entry in SavedUnique.Read(camera))
        {
            string id = entry.Id;
            if (data.Db.Find(id) is null) continue;

            int responsible = entry.Faction is { } faction ? data.Relations.IndexOf(faction) : -1;
            var state = entry.State is >= 0 and <= 2 ? (UniqueState)entry.State : UniqueState.Alive;
            uniques.Load(id, state, entry.Player, entry.Handle, responsible);

            // Meitou's boss respawn clock, by CHARACTER id; without one an away unique's starts at the first look after the load.
            uniques.LoadAway(id, camera.Floats.GetValueOrDefault(UniqueCharacters.AwayKey + id, -1f),
                camera.Bools.GetValueOrDefault(UniqueCharacters.OwnKey + id));

            // Meitou's boss guards state, by CHARACTER id; without it the guards are boosted at the first look that finds the boss at home.
            uniques.LoadGuards(id, camera.Bools.GetValueOrDefault(UniqueCharacters.GuardsKey + id),
                camera.Floats.GetValueOrDefault(UniqueCharacters.GuardsShortKey + id, -1f));
        }

        // Persisted boss respawn counts (also survives when a returned unique is awaiting its next squad spawn).
        foreach (var (key, count) in camera.Ints)
        {
            if (!key.StartsWith(UniqueCharacters.RespawnsKey, StringComparison.Ordinal)) continue;

            string recordId = key[UniqueCharacters.RespawnsKey.Length..];
            if (data.Db.Find(recordId) is not null) uniques.LoadRespawnCount(recordId, count);
        }
    }

    /// <summary>
    /// The factions met (docs/game/factions-squads-towns.md "Factions met"): the save's <c>known</c> list; those of the setup when the save has no
    /// player faction or an import leaves the relations out. An empty list (older Meitou saves wrote one; the original's always holds the setup's)
    /// takes the setup's and the owners of the towns and camps explored (engine choice). After the town knowledge is loaded.
    /// </summary>
    static HashSet<int> KnownFactions(SaveFaction? playerFaction, PopulationData data, PlayerState player, SaveLoadOptions options)
    {
        if (playerFaction is null || options.ResetRelations) return data.KnownAtSetup();
        if (playerFaction.Known.Count > 0) return [.. playerFaction.Known.Select(data.FactionIndex).Where(f => f >= 0)];

        var known = data.KnownAtSetup();

        for (int s = 0; s < player.Towns.Length && s < data.SiteFactions.Count; s++)
        {
            if ((player.Towns[s] & TownKnowledge.Explored) != 0 && data.FactionOfSite(s) is >= 0 and var f)
                known.Add(f);
        }

        foreach (var camp in player.Camps)
        {
            if ((camp.Known & TownKnowledge.Explored) != 0 && data.FactionIndex(camp.FactionId) is var f and >= 0)
                known.Add(f);
        }

        return known;
    }

    /// <summary>
    /// The towns' <c>discovered</c>, <c>explored</c> and <c>recently discovered</c> bools, matched to the placed towns by instance id.
    /// </summary>
    static void LoadTownKnowledge(SaveGame save, PopulationData data, PlayerState player)
    {
        var sites = data.Sites.Where(s => s.InstanceId.Length > 0).ToDictionary(s => s.InstanceId, s => s.Index, StringComparer.Ordinal);

        foreach (var town in save.Towns)
        {
            var flags = (town.Discovered ? TownKnowledge.Discovered : 0)
                | (town.Record.Bools.GetValueOrDefault("explored") ? TownKnowledge.Explored : 0)
                | (town.Record.Bools.GetValueOrDefault("recently discovered") ? TownKnowledge.Recent : 0);
            if (flags == 0) continue;

            if (sites.TryGetValue(town.Instance, out int site)) player.Know(site, flags);
            // A camp Meitou saved: its wild site and TOWN record; the position comes when the nest loads.
            else if (town.IsNest && town.Instance.StartsWith(SaveCapture.CampInstancePrefix, StringComparison.Ordinal)
                && town.Instance[SaveCapture.CampInstancePrefix.Length..].Split(':', 2) is [var index, var townId]
                && int.TryParse(index, System.Globalization.CultureInfo.InvariantCulture, out int wild)
                && SavedCamp(data, wild, townId, flags) is { } camp)
            {
                player.KnowCamp(camp, flags);
            }
        }
    }

    /// <summary>
    /// The camp of wild site <paramref name="wild"/> made from the TOWN record <paramref name="townId"/> as a save knows it, with no place until its
    /// nest loads; null when the data has no such record.
    /// </summary>
    internal static CampView? SavedCamp(PopulationData data, int wild, string townId, TownKnowledge flags)
    {
        if (data.Db.Find(townId) is not { } record) return null;

        var nest = TownData.From(record);
        int faction = nest.Faction is { } id ? data.FactionIndex(id) : -1;
        return new CampView(wild, townId, nest.Name, nest.Faction ?? "", faction >= 0 && data.FactionRecord(faction).NotReal, null, flags);
    }

    /// <summary>
    /// Keeps each faction's saved state (prosperity, counter, relation table) and, when the options apply relations, puts the save's rank, trust,
    /// relations and war flags into the data; a faction the data lacks is noted.
    /// </summary>
    static void LoadFactions(SaveGame save, PopulationData data, SaveLoadOptions options, LoadedSave loaded)
    {
        foreach (var f in save.Factions)
        {
            var state = new FactionState { Id = f.Id, Name = f.Name, Prosperity = f.Prosperity, PlatoonCounter = f.PlatoonCounter,
                IsPlayer = f.IsPlayer };
            foreach (var r in f.Relations) state.Relations[r.FactionId] = r;

            loaded.Factions.Add(state);
            int a = data.FactionIndex(f.Id);
            if (!options.ApplyRelations || a < 0) continue;

            data.Relations.SetRank(a, f.Rank);
            data.Relations.SetGlobalTrust(a, f.GlobalTrust);

            foreach (var r in f.Relations)
            {
                if (data.FactionIndex(r.FactionId) is var b and >= 0)
                {
                    data.Relations.Set(a, b, r.Relation);
                    data.Relations.SetWar(a, b, r.War);
                }
            }
        }

        foreach (var f in save.Factions)
        {
            if (data.FactionIndex(f.Id) < 0)
                loaded.Notes.Add($"Faction {f.Id} ({f.Name}) is not in the game data; its state is kept in the save only.");
        }
    }

    /// <summary>
    /// The slaves each platoon's slave list names (<see cref="SavedPopulation.ListedSlaves"/>); a slave two lists name stays with the first.
    /// </summary>
    static void ReadSlaveLists(SaveGame save, SavedPopulation context)
    {
        foreach (var platoon in save.Platoons.Concat(save.Clans?.Platoons ?? []))
        {
            if (platoon.Handle.IsNull) continue;

            foreach (var slave in SlaveListSave.Read(platoon.Record))
                context.ListedSlaves.TryAdd((slave.C, slave.I), (platoon.Handle.C, platoon.Handle.Cs));
        }
    }

    /// <summary>
    /// Makes a player platoon of the save (or a clan's, for its clan <paramref name="playerIndex"/>) a squad in the world with its characters, listed in
    /// <paramref name="platoons"/> with its characters' slots in <paramref name="spawned"/>.
    /// </summary>
    static void LoadPlayerPlatoon(World world, SavePlatoon platoon, PopulationData data, SaveLoadOptions options, LoadedSave loaded,
        int playerIndex, Dictionary<string, RaceData?> races, Dictionary<string, BodyPartTemplate?> parts,
        Dictionary<SaveCharacter, CharacterId> bySource, CharacterAssembly assembly,
        SavedPopulation context, List<LoadedPlatoon> platoons, HashSet<(string Platoon, int Slot)> spawned)
    {
        var squad = new Squad
        {
            Id = world.Squads.NextId(),
            TemplateId = platoon.SquadTemplate,
            // The record's name is what the squad tabs show (a renamed squad's, the original's `platoon->+0x78->+0x18`, Observed); its string id
            // names the file.
            Name = platoon.Record.Name is { Length: > 0 } shown ? shown : platoon.Name,
            Index = platoon.Record.Ints.GetValueOrDefault("squad index"),
            SaveName = platoon.Name,
            // The faction's squad of the dead, found again by its name (FUN_1407f3fb0): hidden, its dead made as corpses with no leader.
            Dead = platoon.Name == SquadManagement.DeadSquadName || platoon.Record.Name == SquadManagement.DeadSquadName,
            Faction = playerIndex,
            Position = platoon.Position,
            HomeCentre = new Vector2(platoon.Position.X, platoon.Position.Z),
            HomeRadius = 100,
        };
        AutonomySave.Read(platoon.Record, squad);
        squad.SavedAi = AiSave.WithClanContract(squad.SavedAi, context.ClanContractOf(platoon.Record));
        FormationSave.Read(platoon.Record, squad);
        ModSquadSave.Read(platoon.Record, squad);
        SquadControlSave.Read(platoon.Record, world, squad);
        if (squad.OwnOptions is not null) world.Squads.OwnOptionsSeen = true;
        squad.Shop = ShopSave.ReadPlayer(world, squad, platoon.Record, data);
        ModTagSave.Read(platoon.Record, squad.ModTags);
        squad.SavedTown = CurrentTownSave.Read(platoon.Record);

        var firstAlive = CharacterId.None;
        foreach (var sc in platoon.Characters)
        {
            if (SavedCharacters.Read(sc, platoon.Name, data, options.Appearances, races, parts, loaded.Notes.Add) is not { } p)
                continue;

            // A member dead in the save lies where it fell with what it carried, its corpse clock going on (CorpseSave): the original makes every
            // character of a player platoon, its squad of the dead's too (ActivePlatoon::loadInstance has no dead test).
            bool corpse = p.Medical is { Dead: true };
            var id = SavedCharacters.Make(world, p, platoon.Name, squad, playerIndex, playerIndex, true, sc.Position, SaveRotation.YawOf(sc.Rotation),
                CharacterTask.Idle, SpeedMode.Free,
                data, assembly, context, null, loaded.Notes);
            bool formerUnique = world.Characters.Cold(id.Slot) is { FormerUnique: true };
            if (!formerUnique && UniqueCharacters.IsUnique(data.Db.Find(p.Source.RecordId))) world.Uniques.Bind(p.Source.RecordId, id);
            squad.Members.Add(id);
            bySource[sc] = id;
            context.Spawned[(sc.Handle.C, sc.Handle.I)] = id;
            loaded.Characters.Add(id);
            spawned.Add((platoon.Name, sc.Handle.I));

            // One saved before its first corpse update (decay 0) starts its clock now, as the original's does on its first update, so no alive test
            // takes it for a living player character meanwhile.
            if (corpse && world.Characters.Cold(id.Slot) is { DiedTick: < 0 } fresh) fresh.DiedTick = world.ClockTick;
            if (corpse) continue;

            if (firstAlive.IsNone) firstAlive = id;
            if (sc.IsLeader && squad.Leader.IsNone) squad.Leader = id;
        }

        if (squad.Leader.IsNone) squad.Leader = firstAlive;

        world.Squads.Add(squad);
        platoons.Add(new LoadedPlatoon(platoon, squad));
        if (!platoon.Handle.IsNull) context.PlayerSquads.TryAdd((platoon.Handle.C, platoon.Handle.Cs), squad.Id);
    }

    /// <summary>
    /// An NPC platoon of a placed town: a <see cref="Platoon"/> stand-in at its saved place carrying its saved characters
    /// (<see cref="SavedPlatoon"/>), made when a zone near it is active. Town-bound platoons (<see cref="Travels"/> false) are pinned to their town
    /// and are its whole population (it makes none of its own); the others travel. A platoon a war state names (<paramref name="campaignHome"/>: its
    /// campaign's home town) always travels: its campaign takes it on when the war managers read their states. One with no placed base town is homed
    /// at its campaign's home town, never made a wild platoon, which would leave its campaign without it.
    /// </summary>
    static void LoadNpcPlatoon(World world, SavePlatoon platoon, PopulationData data, LoadedSave loaded, SavedPopulation context,
        Hand? campaignHome = null)
    {
        bool campaign = campaignHome is not null;
        string baseTown = platoon.Record.Strings.GetValueOrDefault("basetown", "");
        int origin = OriginOf(platoon, data, context, baseTown, campaignHome);
        var templateRecord = TemplateRecordOf(platoon, data);

        if (origin < 0 && templateRecord is not null && LoadWildPlatoon(world, platoon, templateRecord, data, loaded, context))
            return;

        if (origin < 0 || templateRecord is null)
        {
            loaded.Notes.Add($"{platoon.Name}: no placed town for its base town '{baseTown}' or no squad template; "
                + "its platoon stays in the save only.");
            if (IsResident(platoon) && HometownSite(platoon, context) is >= 0 and var home)
                context.UnplacedResidents.Add(home);

            return;
        }

        // Its AI package: the saved currentPackage when the template lists it, else the slot rule's; the package's unloaded func is its off-screen
        // job.
        // a string: the AI_PACKAGE id (docs/formats/save.md)
        string? saved = platoon.Record.Strings.TryGetValue("currentPackage", out var current) && current.Length > 0 ? current : null;
        var (package, job) = Ai.PlatoonJobs.For(data.Ai, SquadTemplate.From(templateRecord), platoon.FactionId, true, saved);

        // Town-bound platoons are the town's own: its residents, bar squads, slaves and farm animals. They stay home, and the town makes none of its
        // own.
        int siteFaction = data.FactionOfSite(origin);
        // A code mod's spawn roams whatever its template is (ModPlatoonSave).
        bool modSpawn = ModPlatoonSave.Spawned(platoon.Record);
        bool travels = campaign || modSpawn
            || Travels(platoon, job, data.Sites[origin].Town, siteFaction >= 0 ? data.FactionRecord(siteFaction) : null);
        int faction = data.FactionIndex(platoon.FactionId);

        // A platoon without characters (no file, or none in it) has nothing to make: a town's stays in the save as it is, a travelling one is a
        // stand-in whose members the template makes, as for the population's own. A town's kept for its new vendor or its boss is made afresh.
        bool hasCharacters = platoon.IsLoaded && platoon.Characters.Count > 0;
        bool unmade = !hasCharacters && !travels && Unmade(platoon);
        bool remade = !hasCharacters && !travels && !unmade && (AwaitsVendor(world, platoon) || AwaitsBoss(world, platoon, data));
        if (!hasCharacters && !travels && !unmade && !remade) return;

        var sp = SavedOf(platoon, context, unmade || remade, hasCharacters, travels);

        var (key, size) = SquadOf(world, platoon, data, campaign || modSpawn);

        var p = new Platoon
        {
            Id = unmade ? world.Platoons.NextReservedId() : world.Platoons.NextId(),
            Origin = origin,
            TemplateId = templateRecord.StringId,
            Faction = faction >= 0 ? faction : siteFaction,
            Key = key,
            Size = size,
            Position = new Vector2(platoon.Position.X, platoon.Position.Z),
            State = PlatoonState.Unloaded,
            Package = package?.Id,
            Job = job,
            Saved = sp,
            Unmade = unmade,
            Target = MissionTownOf(platoon.Record, data),
            Guest = platoon.Record.Bools.GetValueOrDefault(SavedPlatoon.GuestKey),
            Superseded = platoon.Record.Bools.GetValueOrDefault(SavedPlatoon.SupersededKey),
            Regenerate = remade,
            MovedOut = !travels && MovedOut(platoon.Record),
        };
        ReadSavedState(p, platoon);
        Register(world, platoon, loaded, context, p, sp, unmade, travels);
    }

    /// <summary>
    /// Whether a town's platoon had its house bought (<see cref="Platoon.MovedOut"/>), as the original's purchase and
    /// <see cref="SaveCapture"/> leave its record: a resident (<c>is resident</c>, <c>sqt</c> 1), not persistent, no <c>homebuilding</c>, not declared
    /// dead (which clears <c>persistent</c> too). A <c>slaves</c> squad counts in the same pool and takes over its owner's <c>persistent</c>, but it
    /// is no resident.
    /// </summary>
    static bool MovedOut(FcsRecord record) =>
        record.Bools.GetValueOrDefault("is resident") && record.Ints.GetValueOrDefault("sqt", 2) == 1
        && !record.Bools.GetValueOrDefault("persistent", true) && !record.Bools.GetValueOrDefault("dead") && Hand.Read(record, "homebuilding").IsNull;

    /// <summary>
    /// The squad template a saved NPC platoon is made from: the one it names, or "blank squad" when the data holds no such template
    /// (<c>FUN_1407f85f0</c>, <b>Verified</b>): a debug spawn's made-up one, a removed mod's. A platoon with no characters gets no substitute (null
    /// without a template of its own): the blank squad would make nobody.
    /// </summary>
    static GameRecord? TemplateRecordOf(SavePlatoon platoon, PopulationData data)
    {
        if (data.Db.Find(platoon.SquadTemplate) is { } named && SquadFactory.IsTemplate(named)) return named;

        return platoon.IsLoaded && platoon.Characters.Count > 0 ? SquadManagement.BlankSquad(data.Db) : null;
    }

    /// <summary>
    /// A platoon's member key (a mod spawn's saved one, else one of its name) and size: its <c>char count</c> or characters, which for a
    /// never-activated platoon is the size the save gave it. A campaign's or a code mod's stand-in (<paramref name="standIn"/>) an older Meitou
    /// save wrote with no count is planned from its template with the live world states, as the population plans it when it loads.
    /// </summary>
    static (ulong Key, int Size) SquadOf(World world, SavePlatoon platoon, PopulationData data, bool standIn)
    {
        ulong key = KeyOf(platoon);
        int size = Math.Max(platoon.CharCount, platoon.Characters.Count);
        if (size > 0 || !standIn) return (key, size);
        if (data.Db.Find(platoon.SquadTemplate) is not { } template || !SquadFactory.IsTemplate(template)) return (key, 0);

        var states = world.SystemOf<PopulationSystem>()?.States ?? data.States;
        var plan = SquadFactory.Plan(data.Db, SquadTemplate.From(template), 1, world.Seed, key, states);
        return (key, plan.Capped(ModPlatoonSave.Spawned(platoon.Record) ? ModPlatoonSave.Cap(platoon.Record) : 0).TotalMembers);
    }

    /// <summary>
    /// The site of a platoon's base town (or the override that took its place), else of its campaign's home town; -1 when neither is placed. An
    /// unset base town is its <c>hometown</c> town's own, as the activation reads it (<c>FUN_1404ffad0</c>).
    /// </summary>
    static int OriginOf(SavePlatoon platoon, PopulationData data, SavedPopulation context, string baseTown, Hand? campaignHome)
    {
        int origin = -1;

        // Several placed towns can be one TOWN (the four Waystations of 44854-rebirth.mod): the platoon's `hometown` handle names its own. A captive
        // the original split off a town's squad has that town's `hometown` and no `basetown` (#1271).
        int namedSite = HometownSite(platoon, context);
        if (namedSite >= 0 && (baseTown.Length == 0 || IsBaseTown(data.Sites[namedSite], baseTown))) return namedSite;

        if (baseTown.Length > 0) origin = NearestBaseTown(data, baseTown, platoon.Position);

        // A platoon of an older version of its town (its `basetown` a TOWN no placed town is now) stays its handle's, so its activation refuses it.
        if (origin < 0 && namedSite >= 0 && data.Db.Find(baseTown) is { Type: FcsRecordType.Town }) origin = namedSite;
        if (origin < 0 && campaignHome is { IsNull: false } home && context.TownSites.TryGetValue((home.C, home.Cs), out int homeSite))
            origin = homeSite;

        return origin;
    }

    /// <summary>
    /// The placed town nearest to <paramref name="at"/> whose TOWN is <paramref name="baseTown"/>; -1 when none is. Engine choice for a platoon whose
    /// <c>hometown</c> names no placed town: of several towns of one TOWN (the Waystations) the one it stands at, not the first listed, whose
    /// residents it would be taken for while its own town made its residents again (#2047).
    /// </summary>
    static int NearestBaseTown(PopulationData data, string baseTown, Vector3 at)
    {
        int nearest = -1;
        float best = float.MaxValue;
        foreach (var site in data.Sites)
        {
            if (!IsBaseTown(site, baseTown)) continue;

            float distance = Vector2.DistanceSquared(new Vector2(site.Position.X, site.Position.Z), new Vector2(at.X, at.Z));
            if (distance >= best) continue;

            (nearest, best) = (site.Index, distance);
        }

        return nearest;
    }

    /// <summary>
    /// Whether a saved platoon is a town's resident: it names a BUILDING as its <c>homebuilding</c> or a project home.
    /// </summary>
    static bool IsResident(SavePlatoon platoon) =>
        platoon.Record.Strings.ContainsKey(SavedPlatoon.ProjectHomeKey)
        || Hand.Read(platoon.Record, "homebuilding") is { IsNull: false, Type: (int)FcsRecordType.Building };

    /// <summary>
    /// The placed town site the platoon's <c>hometown</c> handle names; -1 when it names none.
    /// </summary>
    static int HometownSite(SavePlatoon platoon, SavedPopulation context)
    {
        var named = Hand.Read(platoon.Record, "hometown");
        return named.Type == (int)FcsRecordType.Town && context.TownSites.TryGetValue((named.C, named.Cs), out int s) ? s : -1;
    }

    /// <summary>
    /// Whether <paramref name="baseTown"/> is the site's own TOWN, or the override that took its place (platoons made since).
    /// </summary>
    static bool IsBaseTown(TownSite site, string baseTown) => site.Record.Id == baseTown || site.Replacement?.Id == baseTown;

    /// <summary>
    /// The platoon place a saved platoon's members' places belong to: its own, or for a guest moved, or a squad a code mod drafted that travelled,
    /// while unloaded the place it left (<see cref="SavedPlatoon.GuestAnchorKey"/>), so its members follow it.
    /// </summary>
    static Vector2 AnchorOf(SavePlatoon platoon)
    {
        var at = platoon.Record.Vector3S.TryGetValue(SavedPlatoon.GuestAnchorKey, out var anchor) ? anchor : platoon.Position;
        return new Vector2(at.X, at.Z);
    }

    /// <summary>
    /// The saved characters a platoon carries: none for a town's platoon made from its template (never made, or kept for its new vendor), else its
    /// saved ones.
    /// </summary>
    static SavedPlatoon? SavedOf(SavePlatoon platoon, SavedPopulation context, bool fromTemplate, bool hasCharacters, bool travels)
    {
        SavedPlatoon? sp = null;

        if (fromTemplate)
        {
            sp = new SavedPlatoon { Source = platoon, Pinned = true, LegacyBaseTown = context.MeitouWritten
                && !platoon.Record.Bools.ContainsKey(SavedPlatoon.BaseTownKey), Anchor = AnchorOf(platoon) };
        }

        if (hasCharacters)
        {
            sp = new SavedPlatoon { Source = platoon, Pinned = !travels, LegacyBaseTown = context.MeitouWritten
                && !platoon.Record.Bools.ContainsKey(SavedPlatoon.BaseTownKey), Anchor = AnchorOf(platoon) };
            foreach (var sc in platoon.Characters) sp.Members.Add(new SavedMember { Source = sc });
        }

        return sp;
    }

    /// <summary>
    /// Adds the platoon to the world and the load's context: its handle, its saved characters and the count of town-bound or roaming ones.
    /// </summary>
    static void Register(World world, SavePlatoon platoon, LoadedSave loaded, SavedPopulation context, Platoon p, SavedPlatoon? sp, bool unmade,
        bool travels)
    {
        AddPlatoon(world, platoon, context, p, sp);

        if (unmade)
            loaded.Notes.Add($"{platoon.Name}: never made by the game; made from its template when it activates.");

        if (travels) loaded.RoamingPlatoons[p.Id] = platoon.Name;
        else loaded.TownBoundPlatoons++;
    }

    /// <summary>
    /// Adds a saved platoon to the world, its handle to the load's (<see cref="SavedPopulation.PlatoonIds"/>) and its saved characters to the context:
    /// the one way a loaded platoon becomes known, so a handle the save holds to it (a slave's owner, a slave list, a war's) finds it while it is not
    /// in the world. Never add a loaded platoon to <see cref="World.Platoons"/> directly.
    /// </summary>
    static void AddPlatoon(World world, SavePlatoon platoon, SavedPopulation context, Platoon p, SavedPlatoon? sp)
    {
        world.Platoons.Add(p);
        if (!platoon.Handle.IsNull) context.PlatoonIds.TryAdd((platoon.Handle.C, platoon.Handle.Cs), p.Id);
        if (sp is null) return;

        sp.PlatoonId = p.Id;
        context.Register(sp);
    }

    /// <summary>
    /// The site of the platoon's saved mission town (<see cref="SaveCapture.MissionTownKey"/>: the town its package took it to when it left the
    /// world); -1 when it has none or the town is not placed.
    /// </summary>
    static int MissionTownOf(FcsRecord record, PopulationData data)
    {
        if (record.Strings.GetValueOrDefault(SaveCapture.MissionTownKey) is not { Length: > 0 } id) return -1;
        for (int i = 0; i < data.Sites.Count; i++)
            if (data.Sites[i].Town.Id == id) return i;

        return -1;
    }

    /// <summary>
    /// Whether a saved town platoon with no characters is a shop squad kept to be made afresh for its new vendor (Meitou, the server's vendor respawn:
    /// a wiped one whose dead were gone, <c>ShopVendorRespawn.KeepsEmptied</c>): the option on and its shop waiting
    /// (<see cref="ShopSave.WaitsForVendor"/>). It loads as a stand-in marked to be made afresh (<see cref="Platoon.Regenerate"/>), not left in the save.
    /// </summary>
    static bool AwaitsVendor(World world, SavePlatoon platoon) => world.VendorRespawn && ShopSave.WaitsForVendor(platoon.Record);

    /// <summary>
    /// Whether a saved town platoon with no characters is a boss's home kept to be made afresh (Meitou, the server's boss respawn: a wiped one whose
    /// dead were gone, <c>BossRespawn.AwaitsHome</c>; the original drops a wiped platoon from the save): the option on and its template naming a
    /// returning unique that is away or free to be made (<see cref="BossRespawn.NamesMissingBoss"/>; the unique table is read before the platoons).
    /// It loads as a stand-in marked to be made afresh, as <see cref="AwaitsVendor"/>; left in the save, the boss would find no home when due and come
    /// back nowhere (#2887).
    /// </summary>
    static bool AwaitsBoss(World world, SavePlatoon platoon, PopulationData data) =>
        world.BossRespawnHours > 0 && BossRespawn.NamesMissingBoss(data.Db, world.Uniques, platoon.SquadTemplate);

    /// <summary>
    /// Whether a saved town platoon with no file is one the game never made: the original builds a <c>never been activated</c> platoon from its
    /// template on activation (<c>FUN_1404ffad0</c>, <b>Verified</b>); the <c>char count</c> &gt; 0 and BUILDING <c>homebuilding</c> filter is
    /// Meitou's own (docs/formats/save.md "NPC platoons"). It becomes a stand-in (<see cref="Platoon.Unmade"/>) instead of staying in the save.
    /// </summary>
    internal static bool Unmade(SavePlatoon platoon) =>
        !platoon.IsLoaded && platoon.Record.Bools.GetValueOrDefault("never been activated") && platoon.CharCount > 0
        && IsResident(platoon);

    /// <summary>
    /// Whether a saved NPC platoon travels and so gets a roaming stand-in (<b>engine rule</b>, from the five saves of docs/formats/save.md: residents
    /// are marked <c>is resident</c> and counted in the town's <c>sqt</c> 1 pool, and the bar squads, slaves and farm animals of a town have a
    /// package whose unloaded func keeps them home, 4, or 0): not a resident, and an off-screen job that moves it (unloaded func 2, 5 or 6) and not a
    /// bar squad of the town or its faction (which the population makes with the town), or a template of its base town's <c>roaming squads</c>.
    /// A platoon Meitou saved as a roaming one carries its own mark and roams whatever its package (<see cref="SaveCapture.RoamsKey"/>), and a
    /// split-off captive is never its town's own.
    /// </summary>
    internal static bool Travels(SavePlatoon platoon, Ai.PlatoonJob job, TownData baseTown, FactionData? townFaction)
    {
        string template = platoon.SquadTemplate;

        // A captive split off its squad (the "captured NPC" package, FUN_14079c1c0) is made at its own place, its cage's, not with its town (#1271).
        if (platoon.Record.Strings.GetValueOrDefault("currentPackage") == PopulationSystem.CapturedPackage) return true;

        // A resident with a home building is never a roaming squad; a stale RoamsKey from an older save must not strip its HomeBuilding.
        if (platoon.Record.Bools.GetValueOrDefault("is resident") && IsResident(platoon)) return false;

        // One Meitou saved as roaming roams (SaveCapture.RoamsKey): the package it ran when saved may be the bar's of a town it had stopped in.
        if (platoon.Record.Bools.GetValueOrDefault(SaveCapture.RoamsKey)) return true;

        if (platoon.Record.Bools.GetValueOrDefault("is resident")) return false;

        // `sqt` 1 is the town's resident pool (residents and bar squads, docs/formats/save.md "PLATOON keys"): the platoon belongs to its town,
        // wherever its package walks it.
        if (platoon.Record.Ints.GetValueOrDefault("sqt", 2) == 1) return false;
        if (baseTown.RoamingSquads.Any(r => r.Id == template)) return true;
        if (baseTown.BarSquads.Any(r => r.Id == template) || townFaction?.BarSquads.Any(r => r.Id == template) == true)
            return false;

        return job is Ai.PlatoonJob.PatrolShortRange or Ai.PlatoonJob.TravelTarget or Ai.PlatoonJob.TravelTargetFast;
    }

    /// <summary>
    /// The save's nests (docs/formats/save.md "Nests"): the entries of <c>quick.save</c>'s town list whose GAMESTATE_TOWN is a nest (<c>is nest</c>,
    /// a type-85 <c>hand</c>) and whose target is a TOWN of the game data, in list order. A wiped-out one (<c>ded</c>) is gone after a load: the
    /// original writes no entry for it (<c>FUN_14036e8f0</c>, <b>Verified</b>). Only a server's nest respawn
    /// (<see cref="World.NestRespawnHours"/>) keeps it, to stand it up again at its place.
    /// </summary>
    static void ReadNests(SaveGame save, World world, PopulationData data, SavedPopulation context)
    {
        if (save.TownInstanceList is not { } list) return;

        bool keepsWiped = world.NestRespawnHours > 0;

        var byId = new Dictionary<string, FcsRecord>(StringComparer.Ordinal);
        foreach (var r in save.Quick.Records) byId.TryAdd(r.StringId, r);

        foreach (var entry in list.Instances)
        {
            if (entry.IsRemoved || entry.States.Count == 0 || !byId.TryGetValue(entry.States[0], out var state))
                continue;

            if (state.RecordType != FcsRecordType.GamestateTown || !state.Bools.GetValueOrDefault("is nest")) continue;

            var hand = Hand.Read(state, "hand");
            if (hand.Type != (int)FcsRecordType.Nest || data.Db.Find(entry.Target) is not { Type: FcsRecordType.Town })
                continue;

            var nest = new SavedNest(entry.Id, entry.Target, entry.Position, hand, state);
            bool gone = !keepsWiped && state.Bools.GetValueOrDefault("ded");
            context.NestEntries.Add(nest);
            (gone ? context.WipedNests : context.Nests).Add(nest);
        }
    }

    /// <summary>
    /// A wild platoon (docs/formats/save.md "Wild and nest platoons"): one whose <c>hometown</c> names a nest of the save is that nest's, one with no
    /// home town and no placed <c>basetown</c> is homeless, and so is one whose nest is gone (<b>Observed</b>, docs/formats/save.md "Wiped-out
    /// nests"). Either becomes a stand-in at its saved place that travels only for a code mod; the population binds it to its nest or its sector,
    /// which make that much less of their own. One a code mod drafted brings its characters along from where they left
    /// (<see cref="SavedPlatoon.GuestAnchorKey"/>). False when it is neither (the caller notes it).
    /// </summary>
    static bool LoadWildPlatoon(World world, SavePlatoon platoon, GameRecord templateRecord, PopulationData data, LoadedSave loaded,
        SavedPopulation context)
    {
        var home = Hand.Read(platoon.Record, "hometown");
        var nest = home.Type == (int)FcsRecordType.Nest
            ? context.Nests.FirstOrDefault(n => n.Handle.C == home.C && n.Handle.Cs == home.Cs)
            : null;

        if (nest is null && !home.IsNull && home.Type != (int)FcsRecordType.Nest) return false;

        bool hasCharacters = platoon.IsLoaded && platoon.Characters.Count > 0;
        bool unmade = !hasCharacters && UnmadeWild(platoon);
        if (!hasCharacters && !unmade)
            return true;   // nothing to make: it stays in the save as it is

        var template = SquadTemplate.From(templateRecord);
        var (sp, place) = WildPlacement(platoon, nest, context.MeitouWritten && hasCharacters, LocalPatrol.Enabled(world, template));

        string? saved = platoon.Record.Strings.TryGetValue("currentPackage", out var current) && current.Length > 0 ? current : null;
        var (package, job) = Ai.PlatoonJobs.For(data.Ai, template, platoon.FactionId, true, saved);
        int faction = data.FactionIndex(platoon.FactionId);
        var p = new Platoon
        {
            Id = unmade ? world.Platoons.NextReservedId() : world.Platoons.NextId(),
            Origin = -1,
            TemplateId = templateRecord.StringId,
            Faction = faction,
            Key = KeyOf(platoon),
            Size = Math.Max(platoon.CharCount, platoon.Characters.Count),
            Position = place,
            State = PlatoonState.Unloaded,
            Package = package?.Id,
            Job = job,
            Saved = sp,
            Unmade = unmade,
        };
        ReadSavedState(p, platoon);
        AddPlatoon(world, platoon, context, p, sp);
        loaded.WildPlatoons++;
        if (unmade)
            loaded.Notes.Add($"{platoon.Name}: a wild platoon never made by the game; made from its template where it was saved when it activates.");

        return true;
    }

    /// <summary>
    /// Resolve the squad's position and the anchor for its members. An older save starts its local patrol at the repaired position.
    /// </summary>
    static (SavedPlatoon Saved, Vector2 Place) WildPlacement(SavePlatoon platoon, SavedNest? nest, bool repair, bool localPatrols)
    {
        var kind = nest is null ? WildKind.Sector : WildKind.Nest;
        var place = new Vector2(platoon.Position.X, platoon.Position.Z);
        var anchor = AnchorOf(platoon);
        if (platoon.Record.Vector3S.ContainsKey(SavedPlatoon.GuestAnchorKey))
        {
            // A version that does not know it leaves the key on a squad that has come back since, whose characters then stand at the platoon's place.
            if (platoon.Characters.Count(c => Nearer(c.Position, place, anchor)) * 2 > platoon.Characters.Count)
                anchor = place;
        }
        else if (repair && DivergedWildAnchor(platoon, place) is { } repaired)
        {
            place = anchor = repaired;
        }

        var sp = new SavedPlatoon { Source = platoon, Pinned = false, Wild = kind, Nest = nest, Anchor = anchor };
        if (localPatrols && kind == WildKind.Sector && !sp.SplitOff && !sp.OwnPersistent)
        {
            sp.PatrolOrigin = platoon.Record.Vector3S.TryGetValue(SavedPlatoon.PatrolOriginKey, out var origin)
                && float.IsFinite(origin.X) && float.IsFinite(origin.Z)
                ? new Vector2(origin.X, origin.Z)
                : place;
        }

        foreach (var sc in platoon.Characters) sp.Members.Add(new SavedMember { Source = sc });

        return (sp, place);
    }

    /// <summary>
    /// State common to NPC and wild platoons: purse, imprisoned flag (and <see cref="Platoon.CagedAtLoad"/> when every saved member is caged),
    /// dead and intact flags, a code mod's marks (its spawn flag, tags and named hold, <see cref="ModPlatoonSave"/>) and its
    /// blackboard's town and arrival hour (<see cref="Platoon.SavedTown"/>).
    /// </summary>
    internal static void ReadSavedState(Platoon p, SavePlatoon platoon)
    {
        var record = platoon.Record;
        p.Purse = SquadPurse.Read(platoon);
        p.Imprisoned = record.Bools.GetValueOrDefault("imprisoned");
        p.CagedAtLoad = AllCaged(platoon);
        p.Dead = record.Bools.GetValueOrDefault("dead");
        p.IntactFlag = record.Bools.GetValueOrDefault("intact", true);
        p.CanRegenerate = record.Bools.GetValueOrDefault("canref", true);
        p.ModSplit = record.Bools.GetValueOrDefault(SavedPlatoon.ModSplitKey);
        p.SlaveCreated = !p.CanRegenerate && !p.ModSplit && record.Strings.GetValueOrDefault("currentPackage") != PopulationSystem.CapturedPackage
            && Hand.Read(record, "separated").IsNull;
        p.RaidReinforcement = record.Floats.TryGetValue(RaidRetirement.ReleaseKey, out float release);
        p.RaidReleaseHour = p.RaidReinforcement ? release : -1;
        p.ModSpawned = ModPlatoonSave.Spawned(record);
        p.MemberCap = p.ModSpawned ? ModPlatoonSave.Cap(record) : 0;
        p.ModTag = ModPlatoonSave.Tag(record);
        ModPlatoonSave.Read(record, p);
        p.SavedTown = CurrentTownSave.Read(record);
    }

    /// <summary>
    /// Whether every saved member of <paramref name="platoon"/> is caged (<see cref="HeldSave.StateOf"/>). A platoon with a free member is left
    /// free: the original splits its captives off only when it unloads, and its free members travel and fight on.
    /// </summary>
    static bool AllCaged(SavePlatoon platoon) =>
        platoon.Characters.Count > 0 && platoon.Characters.All(c => HeldSave.StateOf(c.GameState) == Locks.HeldState.Imprisoned);

    /// <summary>
    /// A loaded platoon's member key: a code mod's spawn keeps the one it was saved with, any other is keyed by its name.
    /// </summary>
    static ulong KeyOf(SavePlatoon platoon) =>
        (ModPlatoonSave.Spawned(platoon.Record) ? ModPlatoonSave.Key(platoon.Record) : null) ?? Rng.Mix(Rng.StableHash(platoon.Name));

    /// <summary>
    /// Links each roaming slave platoon to the roaming master platoon whose saved slave list names a living slave member of it, so stand-ins
    /// continue following their master platoon off screen after loading.
    /// </summary>
    static void LinkSlavePlatoons(World world, SavedPopulation context)
    {
        foreach (var sp in world.Platoons.All)
        {
            if (sp.Pinned || sp.Wild || sp.Saved is not { Members.Count: > 0 } saved) continue;

            int master = MasterPlatoonOf(world, saved, sp.Id, context);
            if (master >= 0) sp.MasterPlatoon = master;
        }
    }

    /// <summary>
    /// The roaming master platoon named by any living slave in <paramref name="saved"/> (-1: none).
    /// </summary>
    static int MasterPlatoonOf(World world, SavedPlatoon saved, int selfId, SavedPopulation context)
    {
        foreach (var m in saved.Members)
        {
            if (m.Dead || m.Gone || m.Source.GameState?.Ints.GetValueOrDefault(SlaveSave.StateKey) != 1) continue;
            if (!context.ListedSlaves.TryGetValue((m.Source.Handle.C, m.Source.Handle.I), out var ownerHand)) continue;
            if (context.PlatoonOf(world, ownerHand, wild: false) is { Pinned: false } owner && owner.Id != selfId) return owner.Id;
        }

        return -1;
    }

    /// <summary>
    /// Whether <paramref name="at"/> is nearer <paramref name="a"/> than <paramref name="b"/> on the ground plane.
    /// </summary>
    static bool Nearer(Vector3 at, Vector2 a, Vector2 b) =>
        Vector2.DistanceSquared(new Vector2(at.X, at.Z), a) < Vector2.DistanceSquared(new Vector2(at.X, at.Z), b);

    /// <summary>
    /// Repairs a Meitou-written wild platoon whose saved PLATOON anchor diverged far from all of its living members (e.g. an escaped slave saved
    /// while unloaded before #3790): returns the first living member's XZ when every living member stands more than 100 units from
    /// <paramref name="anchor"/>, else null.
    /// </summary>
    static Vector2? DivergedWildAnchor(SavePlatoon platoon, Vector2 anchor)
    {
        Vector2? firstLiving = null;
        foreach (var sc in platoon.Characters)
        {
            if (sc.Medical?.Bools.GetValueOrDefault("dead") == true) continue;
            var xz = new Vector2(sc.Position.X, sc.Position.Z);
            if (Vector2.DistanceSquared(xz, anchor) <= 100f * 100f) return null;
            firstLiving ??= xz;
        }

        return firstLiving;
    }

    /// <summary>
    /// Whether a saved wild platoon with no file is one the game never made (<c>never been activated</c> and a <c>char count</c>): the original
    /// builds it from its template into the same platoon on activation (<c>FUN_1404ffad0</c>, <b>Verified</b>, docs/formats/save.md "PLATOON keys"),
    /// at its saved place.
    /// </summary>
    internal static bool UnmadeWild(SavePlatoon platoon) =>
        !platoon.IsLoaded && platoon.Record.Bools.GetValueOrDefault("never been activated") && platoon.CharCount > 0;
}
