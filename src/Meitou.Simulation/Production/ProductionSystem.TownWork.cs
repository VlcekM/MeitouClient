using System.Numerics;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.World;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Production;

/// <summary>
/// The machines of NPC towns (docs/game/buildings-production.md "NPC town machines"): a town building an NPC worker (goals 189 / 190, AiSystem Work)
/// stands at is a machine like a rock or a training dummy is: no registry site, so neither drawn nor built; a complete virtual site of the
/// town's faction, made when its town registers (a farm or producer, <see cref="TownMachines"/>) or when the first worker or the player's order
/// comes, its state saved in the building's GAMESTATE_BUILDING (Saving.TownMachineSave). The workers are the AI's: the decision step keeps
/// AiMind.WorkOperate (Task_OperateMachine, row 87) or AiMind.CollectFrom (Task_EmptyMachine, row 92) while they are at the building, and this
/// system applies them.
/// </summary>
public sealed partial class ProductionSystem
{
    /// <summary>
    /// The prefix of a town building's machine site id (followed by the building's run-time key).
    /// </summary>
    public const string TownWorkPrefix = "townwork:";

    /// <summary>
    /// The town buildings' machine sites by id, made with their machines.
    /// </summary>
    readonly Dictionary<string, BuildSite> _townWorkSites = new(StringComparer.Ordinal);

    /// <summary>
    /// The site id of a town building's machine.
    /// </summary>
    public static string TownWorkId(TownBuilding building) => TownWorkPrefix + building.Key;

    /// <summary>
    /// Whether a site id names a town building's machine (<see cref="TownWorkId"/>).
    /// </summary>
    public static bool IsTownWork(string id) => id.StartsWith(TownWorkPrefix, StringComparison.Ordinal);

    /// <summary>
    /// The towns' buildings, for the town turrets the player's orders name (null: no town turret can be ordered).
    /// </summary>
    readonly PopulationData? _towns;

    /// <summary>
    /// The towns' buildings by run-time key with the faction owning their town, the objects of their layouts by <see cref="TownLayoutBuilding.Id"/>
    /// (with their building, the faction owning their town and the town's site index), and the revision of the towns' building lists they were
    /// made from (<see cref="TownBuildingIndex"/>).
    /// </summary>
    sealed record TownIndex(int Revision, Dictionary<string, (TownBuilding Building, int Owner, int Site)> Buildings,
        Dictionary<string, (TownBuilding House, TownLayoutBuilding Piece, int Owner, int Site)> Pieces);

    /// <summary>
    /// The current <see cref="TownIndex"/>, replaced whole: the think phase's power checks read it from every worker (<see cref="MachinePowered"/>).
    /// </summary>
    volatile TownIndex? _townIndex;

    /// <summary>
    /// Held while <see cref="_townIndex"/> is made again, so two workers that find it out of date do not both make it.
    /// </summary>
    readonly Lock _townIndexGate = new();

    /// <summary>
    /// The registered towns (site indices) whose buildings have been given their machines (<see cref="TownMachines"/>); cleared when the towns'
    /// lists change.
    /// </summary>
    readonly HashSet<int> _townSitesMade = [];

    /// <summary>
    /// The machine buildings and layout objects (<paramref name="Piece"/> set) of registered towns whose machine is not made yet (in a ruin until it
    /// stands), with the faction owning their town.
    /// </summary>
    readonly List<(TownBuilding Building, TownLayoutBuilding? Piece, int Owner)> _townWaiting = [];

    /// <summary>
    /// The ruins, the towns' building lists, the bought houses and the standing camps the layout and camp machines were last checked against
    /// (<see cref="DropGonePieces"/>).
    /// </summary>
    (long Ruins, int Buildings, long Bought, long Camps) _piecesChecked = (-1, -1, -1, -1);

    /// <summary>
    /// The layout objects whose machine went with a ruin or a new layout: one made again is new, not the save's (<see cref="RestorePiece"/>).
    /// </summary>
    readonly HashSet<string> _piecesDestroyed = new(StringComparer.Ordinal);

    /// <summary>
    /// How many of <see cref="FixtureRegistry.RebuiltHouses"/> had their objects' machines dropped (<see cref="DropRebuilt"/>).
    /// </summary>
    int _rebuiltSeen;

    /// <summary>
    /// The research contributions made this tick to each human faction's research (by <see cref="PlayerFaction.Ordinal"/>): the town and outpost
    /// workers' first (<see cref="TownOperate"/>), which the players' operators continue (<c>FUN_140836b70</c>'s falloff counts every bench worked in
    /// the tick; serial). Each faction has its own count, as it has its own research.
    /// </summary>
    int[] _researchWork = [];

    /// <summary>
    /// Active explicit operators (<see cref="ForEachJobOperator{TState}"/>) per machine site for this tick's <see cref="TownOperate"/> capacity checks.
    /// </summary>
    readonly Dictionary<string, int> _operateCounts = new(StringComparer.Ordinal);

    /// <summary>
    /// What a town machine just made takes from the loaded save: its building's production keys and items (set by the save loader,
    /// <c>TownMachineSave.Restorer</c>); null: nothing (a new game).
    /// </summary>
    public Action<TownBuilding, Machine>? RestoreTownMachine { get; set; }

    /// <summary>
    /// What the machine of a town building's layout object takes from the loaded save, as <see cref="RestoreTownMachine"/>: the state of the
    /// object's own building-list entry (<c>TownMachineSave.PieceRestorer</c>); null: nothing.
    /// </summary>
    public Action<TownLayoutBuilding, Machine>? RestorePieceMachine { get; set; }

    /// <summary>
    /// The counter of a town farm's random start among its farm draws (above the plantings' and the harvest rolls').
    /// </summary>
    const ulong RandomStart = 1UL << 41;

    /// <summary>
    /// How far a loaded farm's plants grow above its growth at most (<see cref="SpreadPlants"/>).
    /// </summary>
    const float PlantSpread = 0.2f;

    /// <summary>
    /// The virtual site of a town building made by <see cref="TownWork"/>, else null.
    /// </summary>
    internal BuildSite? TownWorkSite(string id) => _townWorkSites.GetValueOrDefault(id);

    /// <summary>
    /// The site of the town building or layout object a player's order names by its <see cref="TownWorkId"/> (a turret's 146 USE_TURRET, a
    /// machine's 87 or its loot, docs/game/ui-input.md "Context menu verbs": whoever owns it), made with its machine on the first order, a loaded one
    /// included (serial phases only); null for an id naming no standing town building and no machine standing in one (<see cref="IsUsedPiece"/>).
    /// </summary>
    BuildSite? TownMachineSite(World world, string id)
    {
        if (!IsTownWork(id)) return null;
        if (TownWorkSite(id) is { } known) return known;

        string key = id[TownWorkPrefix.Length..];
        if (TownBuildingOf(key) is { } found ? world.Fixtures.IsDestroyed(found.Building) : !IsUsedPiece(world, key) && !IsUsedCamp(world, key))
            return null;

        TownWork(world, key);
        return TownWorkSite(id);
    }

    /// <summary>
    /// Whether <paramref name="key"/> names a layout object a player's order works at: a machine characters operate or that runs alone, which its
    /// house still holds (none in a ruin or a bought house, <see cref="IsPieceGone"/>). A layout's storages are container fixtures, no machines.
    /// </summary>
    bool IsUsedPiece(World world, string key) =>
        TownPieceOf(key) is { } found && Data(found.Piece.RecordId) is { OperableInTown: true }
        && !world.Fixtures.IsDestroyed(found.House) && !world.Fixtures.IsEmptied(found.House.Key);

    /// <summary>
    /// Whether <paramref name="key"/> names a standing camp building (a nest's campfire or other operable machine, or a turret,
    /// <see cref="NestBuildings"/>) that a player's order works at.
    /// </summary>
    bool IsUsedCamp(World world, string key) =>
        world.NestBuildings.Find(key) is { } camp
        && Data(camp.Piece.Record) is { OperableInTown: true } or { Function: ObjectRanges.TurretFunction };

    /// <summary>
    /// The complete site of the machine the loot order (26) names (<see cref="MachineSite"/>), a town's made on the first order
    /// (<see cref="TownMachineSite"/>); null when there is no such machine. Serial phases only.
    /// </summary>
    internal BuildSite? OrderedMachineSite(World world, string id)
    {
        TownMachineSite(world, id);
        return MachineSite(world, id);
    }

    /// <summary>
    /// The machines the player characters' jobs name in the registered towns (a loaded job at a bench, which no registration makes,
    /// <see cref="IsTownMachine"/>) and the standing camps, made as the order that gave the job made them. Serial.
    /// </summary>
    void JobMachines(World world)
    {
        var table = world.Characters;
        foreach (int i in table.Slots(ColdColumn.Player))
        {
            foreach (var job in table.Cold(i)?.Jobs ?? [])
            {
                if (job.Site is not { } id || !IsTownWork(id)) continue;
                if (TownSiteOf(id) is { } town ? world.Fixtures.IsRegistered(town) : world.NestBuildings.Find(WorkplaceKey(id)) is not null)
                    TownMachineSite(world, id);
            }
        }
    }

    /// <summary>
    /// The player inspecting a standing town building or layout object of the player's makes its machine, so that its window opens on selection as the
    /// original's does for a complete building of the player's faction (docs/game/ui-input.md "Building picking and selection"); another faction's
    /// is made by its first worker or order. Serial phases only.
    /// </summary>
    void InspectTownWork(World world, string? key, int player)
    {
        if (key is null || !OwnedByPlayer(world, key, player)) return;
        if (TownBuildingOf(key) is { } found && world.Fixtures.IsDestroyed(found.Building)) return;

        TownWork(world, key);
    }

    /// <summary>
    /// The machine site of the standing town building or layout object <paramref name="key"/> when it is made and the player's faction owns it (the
    /// window its selection opens, <see cref="WorldSnapshot.InspectedOwnMachine"/>); null for any other. Read only.
    /// </summary>
    public string? OwnTownMachineOf(World world, string? key) => OwnTownMachineOf(world, key, world.Player.Faction);

    /// <summary>
    /// <see cref="OwnTownMachineOf(World, string?)"/> for the faction <paramref name="faction"/> (a faction list place; negative: none).
    /// </summary>
    public string? OwnTownMachineOf(World world, string? key, int faction)
    {
        if (key is null || TownWorkSite(TownWorkPrefix + key) is not { } site || site.Owner != faction || faction < 0) return null;
        if (TownBuildingOf(key) is { } found && world.Fixtures.IsDestroyed(found.Building)) return null;

        return world.Machines.Find(site.Id) is null ? null : site.Id;
    }

    /// <summary>
    /// Whether faction <paramref name="player"/> owns the machine of town building or layout object <paramref name="key"/>: its site's owner once
    /// made, else the owner <see cref="TownWork"/> or <see cref="PieceWork"/> would give it.
    /// </summary>
    bool OwnedByPlayer(World world, string key, int player)
    {
        if (player < 0) return false;
        if (TownWorkSite(TownWorkPrefix + key) is { } made) return made.Owner == player;
        if (TownBuildingOf(key) is { } found) return (_towns?.LevelOwnerOf(found.Building, found.Owner) ?? found.Owner) == player;

        return TownPieceOf(key) is { } piece && (_towns?.LevelOwnerOf(piece.House, piece.Owner) ?? piece.Owner) == player;
    }

    /// <summary>
    /// The town building of a run-time key and the faction owning its town; null for none.
    /// </summary>
    (TownBuilding Building, int Owner, int Site)? TownBuildingOf(string key) =>
        TownBuildingIndex() is { } index && index.Buildings.TryGetValue(key, out var found) ? found : null;

    /// <summary>
    /// The layout object of a town building of <see cref="TownLayoutBuilding.Id"/> <paramref name="key"/>, with its building, the faction owning its
    /// town and the town's site index; null for none.
    /// </summary>
    (TownBuilding House, TownLayoutBuilding Piece, int Owner, int Site)? TownPieceOf(string key) =>
        TownBuildingIndex() is { } index && index.Pieces.TryGetValue(key, out var found) ? found : null;

    /// <summary>
    /// The site index of the town a town machine's site id names: its building's, or for a layout object's machine its building's
    /// (<c>FUN_140296940</c> climbs from the object to the building it stands in); null for none.
    /// </summary>
    int? TownSiteOf(string siteId)
    {
        // The key is looked up as a span of the id: the power step asks for every town machine each tick.
        var key = siteId.AsSpan(TownWorkPrefix.Length);
        if (TownBuildingIndex() is not { } index) return null;
        if (index.Buildings.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(key, out var building))
            return building.Site;

        return index.Pieces.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(key, out var piece) ? piece.Site : null;
    }

    /// <summary>
    /// The towns' buildings by run-time key with the faction owning their town, and their layout objects (<see cref="TownIndex"/>), made again
    /// when the lists change (<see cref="PopulationData.BuildingsRevision"/>, which also has <see cref="TownMachines"/> look at every registered
    /// town again); null without towns.
    /// </summary>
    TownIndex? TownBuildingIndex()
    {
        if (_towns is not { } data) return null;
        if (_townIndex is { } current && current.Revision == data.BuildingsRevision) return current;

        lock (_townIndexGate)
        {
            if (_townIndex is { } made && made.Revision == data.BuildingsRevision) return made;

            var buildings = new Dictionary<string, (TownBuilding Building, int Owner, int Site)>(StringComparer.Ordinal);
            var pieces = new Dictionary<string, (TownBuilding House, TownLayoutBuilding Piece, int Owner, int Site)>(StringComparer.Ordinal);
            foreach (var site in data.Sites)
            {
                int owner = data.FactionOfSite(site.Index);
                foreach (var b in site.Buildings)
                {
                    buildings[b.Key] = (b, owner, site.Index);
                    foreach (var piece in b.LayoutBuildings) pieces[piece.Id] = (b, piece, owner, site.Index);
                }
            }

            _townSitesMade.Clear();
            _townWaiting.Clear();
            return _townIndex = new TownIndex(data.BuildingsRevision, buildings, pieces);
        }
    }

    /// <summary>
    /// A code mod's claim gave town <paramref name="town"/> another owner (<see cref="PopulationSystem.ClaimTown"/>): the machines already made in
    /// its buildings are their buildings' owners' and those of its camp the town's, and the ones still to be made will be. Serial phases only.
    /// </summary>
    internal void TownChangedHands(World world, TownSite town)
    {
        if (_towns is not { } data) return;

        _townIndex = null;
        int townFaction = data.FactionOfSite(town.Index);
        foreach (var b in town.Buildings)
        {
            int owner = world.Fixtures.OwnerNow(data, b, townFaction);
            if (TownWorkSite(TownWorkId(b)) is { } made) made.Owner = owner;
            foreach (var piece in b.LayoutBuildings)
                if (TownWorkSite(TownWorkPrefix + piece.Id) is { } inside) inside.Owner = owner;
        }

        foreach (var piece in world.NestBuildings.Of(NestBuildings.TownCamp(town.Index)))
            if (TownWorkSite(TownWorkPrefix + piece.Id) is { } camp) camp.Owner = townFaction;

        SiteSourcesChanged();
    }

    /// <summary>
    /// The machine of a town building, of a layout object of one (<see cref="TownLayoutBuilding.Id"/>), or of a standing camp building
    /// (<see cref="NestPiece.Id"/>), made on the first call (<see cref="TownWork"/>, <see cref="PieceWork"/>, <see cref="CampWork"/>); null for a
    /// key naming none, one that is no machine, or an object of a ruin (which holds none, <see cref="DropGonePieces"/>). Serial phases only.
    /// </summary>
    public Machine? TownWork(World world, string key)
    {
        if (TownBuildingOf(key) is { } found) return TownWork(world, found.Building, found.Owner);
        if (TownPieceOf(key) is { } piece) return world.Fixtures.IsDestroyed(piece.House) ? null : PieceWork(world, piece.House, piece.Piece, piece.Owner);

        return world.NestBuildings.Find(key) is { } camp ? CampWork(world, camp.Piece, camp.Owner) : null;
    }

    /// <summary>
    /// The machine of a town building (made on the first call: empty, owned by the town's faction <paramref name="owner"/>, or by the player's when
    /// the level data gives the building to it, <see cref="PopulationData.LevelOwnerOf"/>: a take out of that one is no theft), null for a building
    /// that neither works nor stores. Serial phases only.
    /// </summary>
    public Machine? TownWork(World world, TownBuilding building, int owner)
    {
        string id = TownWorkId(building);
        if (world.Machines.Find(id) is { } known) return known;
        if (!_townWorkSites.TryGetValue(id, out var site))
        {
            _townWorkSites[id] = site = new BuildSite
            {
                Id = id,
                Record = building.BuildingId,
                Name = building.Name,
                Position = building.Position,
                Owner = _towns?.LevelOwnerOf(building, owner) ?? owner,
                Materials = [],
                Complete = true,
                Rotation = SimRotation.AroundAxis(Vector3.UnitY, building.Yaw),
            };
            SiteSourcesChanged();
        }

        return Made(world, site, m => RestoreTownMachine?.Invoke(building, m));
    }

    /// <summary>
    /// The machine of a town building's layout object, as <see cref="TownWork"/> makes a building's: every object of a layout is a building of its
    /// own, made by the factory as its functionality's class (<c>FUN_14057cc70</c>, the interior's furniture callback), so a hydroponic farm,
    /// refinery or battery bank inside a house has its sections, progress and charge. Its site is complete, the house's owner's, inside the house
    /// for an interior object; its id <c>townwork:&lt;object id&gt;</c>. Serial phases only.
    /// </summary>
    public Machine? PieceWork(World world, TownBuilding house, TownLayoutBuilding piece, int owner)
    {
        string id = TownWorkPrefix + piece.Id;
        if (world.Machines.Find(id) is { } known) return known;
        if (!_townWorkSites.TryGetValue(id, out var site))
        {
            _townWorkSites[id] = site = new BuildSite
            {
                Id = id,
                Record = piece.RecordId,
                Name = _db.Find(piece.RecordId)?.Name ?? "",
                Position = piece.Position,
                Owner = _towns?.LevelOwnerOf(house, owner) ?? owner,
                Materials = [],
                Complete = true,
                Rotation = piece.Rotation,
                Parent = piece.Outdoors ? null : house.Key,
            };
            SiteSourcesChanged();
        }

        return Made(world, site, m => RestorePiece(piece, m));
    }

    /// <summary>
    /// The machine of a standing camp building (a nest's campfire or other machine, <see cref="NestBuildings"/>), as <see cref="PieceWork"/> makes a
    /// layout object's: complete, owned by the camp's faction, id <c>townwork:&lt;piece id&gt;</c>. Serial phases only.
    /// </summary>
    Machine? CampWork(World world, NestPiece piece, int owner)
    {
        string id = TownWorkPrefix + piece.Id;
        if (world.Machines.Find(id) is { } known) return known;
        if (!_townWorkSites.TryGetValue(id, out var site))
        {
            _townWorkSites[id] = site = new BuildSite
            {
                Id = id,
                Record = piece.Record,
                Name = _db.Find(piece.Record)?.Name ?? "",
                Position = piece.Position,
                Owner = owner,
                Materials = [],
                Complete = true,
                Rotation = piece.Rotation,
                Parent = piece.OnHome ? piece.Home : null,
                Outside = piece.Outside,
            };
            SiteSourcesChanged();
        }

        return Made(world, site, static _ => { });
    }

    /// <summary>
    /// A layout object's new machine takes its saved entry (<see cref="RestorePieceMachine"/>), unless the object was destroyed since the load: the
    /// one a house stood up again or laid out anew makes is new.
    /// </summary>
    void RestorePiece(TownLayoutBuilding piece, Machine m)
    {
        if (!_piecesDestroyed.Contains(piece.Id)) RestorePieceMachine?.Invoke(piece, m);
    }

    /// <summary>
    /// A town site's new machine: a farm at its random start, then what the save holds for it (<paramref name="restore"/>), then the plants spread.
    /// </summary>
    Machine? Made(World world, BuildSite site, Action<Machine> restore)
    {
        if (Ensure(world, site) is not { } m) return null;

        // A farm with no saved keys starts at a random growth (Verified, FarmBuilding::loadFromSerialise FUN_1400e3de0: rand() / 32768); a save's
        // keys (TownMachineSave) replace it.
        if (m.Farm is { } farm) farm.Growth = Rng.Float(Rng.Hash(world.Seed, Rng.StableHash(site.Id), RngPurpose.Farm, RandomStart));

        restore(m);
        if (m.Farm is not null) SpreadPlants(world, site.Id, m.Farm);
        return m;
    }

    /// <summary>
    /// A town farm's plants after its load (<b>Verified</b>, decompile: the building factory <c>FUN_140581770</c> runs the farm's load before its
    /// setup, which gives each plant the farm's growth + 0.2 x U[0, 1), the constant at <c>14168a4a8</c>, then marks the first harvested ones -10).
    /// </summary>
    static void SpreadPlants(World world, string id, FarmState farm)
    {
        ulong key = Rng.StableHash(id);
        for (int i = 0; i < farm.Plants.Length; i++)
        {
            float spread = PlantSpread * Rng.Float(Rng.Hash(world.Seed, key, RngPurpose.Farm, RandomStart + 1 + (ulong)i));
            farm.Plants[i] = i < farm.Harvested ? -10 : farm.Growth + spread;
        }
    }

    /// <summary>
    /// Most town machines created per tick outside the loading screen (<see cref="TownMachines"/>), so registering a large town spreads its
    /// machine initialization across a few ticks instead of spiking one frame.
    /// </summary>
    const int TownMachinesBudget = 8;

    /// <summary>
    /// Every registered town's buildings that are machines get them (serial): the original makes every building of a loaded zone as its class,
    /// ProductionBuilding and FarmBuilding among them, with its production state from the saved GAMESTATE_BUILDING, so a mine's output and a farm's
    /// crop are there from the start for its workers, the player's loot and the AI's input finder; a farm grows and an unattended producer (an
    /// automatic well, max operators 0) works whether anyone is there (ProductionBuilding::vfunc_28 runs it each frame, #763). A ruin waits until it
    /// stands. The objects of its buildings' layouts are buildings of their own and get theirs alike (<see cref="IsPieceMachine"/>).
    /// </summary>
    void TownMachines(World world)
    {
        if (_towns is not { } data || TownBuildingIndex() is null) return;

        bool registered = _piecesChecked.Camps != world.NestBuildings.Revision;
        DropGonePieces(world, data);
        DropRebuilt(world);
        foreach (var site in data.Sites)
        {
            if (!world.Fixtures.IsRegistered(site.Index) || !_townSitesMade.Add(site.Index)) continue;

            registered = true;
            int owner = data.FactionOfSite(site.Index);
            foreach (var b in site.Buildings) WaitForMachines(b, owner);
        }

        if (registered) JobMachines(world);
        if (_townWaiting.Count == 0) return;

        int budget = world.LoadingScreen ? int.MaxValue : TownMachinesBudget;
        int made = 0, write = 0;
        for (int i = 0; i < _townWaiting.Count; i++)
        {
            var w = _townWaiting[i];
            if (made < budget && MadeTownMachine(world, w.Building, w.Piece, w.Owner))
            {
                made++;
                continue;
            }
            _townWaiting[write++] = w;
        }
        if (write < _townWaiting.Count) _townWaiting.RemoveRange(write, _townWaiting.Count - write);
    }

    /// <summary>
    /// The machines of layout objects that are gone, checked when the ruins, the towns' lists or the bought houses change: setting a house
    /// destroyed destroys its interior's objects (<c>Building::setDestroyed</c> <c>FUN_140557280</c> -> <c>FUN_14054f4d0</c>,
    /// docs/game/buildings-production.md "A ruin holds no furniture"), buying it does too (<see cref="Locks.FixtureRegistry.IsEmptied"/>,
    /// docs/simulation.md "Town house purchases"), and a house laid out again has other objects. Each such machine goes with its items; an object of
    /// a house that is a ruin waits for it to stand again (<see cref="MadeTownMachine"/>) and is made new then; a bought house's never comes back.
    /// </summary>
    void DropGonePieces(World world, PopulationData data)
    {
        var seen = (world.Fixtures.RuinsRevision, data.BuildingsRevision, world.Fixtures.EmptiedRevision, world.NestBuildings.Revision);
        if (seen == _piecesChecked) return;
        _piecesChecked = seen;

        bool dropped = DropGoneDummies(world);
        List<string>? gone = null;
        foreach (var (id, site) in _townWorkSites)
            if (IsPieceGone(world, id, site)) (gone ??= []).Add(id);
        foreach (string id in gone ?? []) DropPiece(world, id);
        if (dropped || gone is not null) world.Machines.Touch();
    }

    /// <summary>
    /// The machines of the objects of each house a town override furnished anew since the last look (<see cref="FixtureRegistry.RebuiltHouses"/>)
    /// go with their items, its layout's names the same or not: the override's housing clears the interior and lays it out again
    /// (<c>FUN_14092e4b0</c>), so each object made again is new.
    /// </summary>
    void DropRebuilt(World world)
    {
        var rebuilt = world.Fixtures.RebuiltHouses;
        if (_rebuiltSeen == rebuilt.Count) return;

        for (; _rebuiltSeen < rebuilt.Count; _rebuiltSeen++) DropHouse(world, rebuilt[_rebuiltSeen]);
        world.Machines.Touch();
    }

    /// <summary>
    /// Drops the machines of a house's layout objects and marks its objects destroyed, so none made again takes the save's entry.
    /// </summary>
    void DropHouse(World world, string house)
    {
        string prefix = TownWorkPrefix + house + "/";
        var made = _townWorkSites.Keys
            .Where(id => id.StartsWith(prefix, StringComparison.Ordinal))
            .ToList();
        foreach (string id in made) DropPiece(world, id);

        if (TownBuildingOf(house) is not { } found) return;
        foreach (var piece in found.Building.LayoutBuildings) _piecesDestroyed.Add(piece.Id);
    }

    /// <summary>
    /// Whether a town machine site is a layout object's or camp building's that is gone: no longer in its house's layouts or standing camps
    /// (another record or place under its id), or its house is a ruin or bought; or a building's that a replaced town's swap made another one
    /// (<see cref="Data.World.TownSwaps"/>).
    /// </summary>
    bool IsPieceGone(World world, string id, BuildSite site)
    {
        string key = id[TownWorkPrefix.Length..];
        if (TownBuildingOf(key) is { } stands) return stands.Building.BuildingId != site.Record;
        if (TownPieceOf(key) is { } found)
            return found.Piece.RecordId != site.Record || found.Piece.Position != site.Position || world.Fixtures.IsDestroyed(found.House)
                || world.Fixtures.IsEmptied(found.House.Key);
        if (world.NestBuildings.Find(key) is { } camp)
            return camp.Piece.Record != site.Record || camp.Piece.Position != site.Position;

        return true;
    }

    /// <summary>
    /// Drops a gone layout object's machine and site; the object still in a ruin's layout waits for the house to stand.
    /// </summary>
    void DropPiece(World world, string id)
    {
        string key = id[TownWorkPrefix.Length..];
        _townWorkSites.Remove(id);
        SiteSourcesChanged();
        world.Machines.Remove(id);
        world.Furniture.Forget(id);
        _piecesDestroyed.Add(key);

        if (TownPieceOf(key) is { } found && IsPieceMachine(Data(found.Piece.RecordId))) _townWaiting.Add((found.House, found.Piece, found.Owner));
    }

    /// <summary>
    /// A registered town's building waits for its machine when it is one, and so does each machine object of its layouts.
    /// </summary>
    void WaitForMachines(TownBuilding b, int owner)
    {
        if (IsTownMachine(Data(b.BuildingId))) _townWaiting.Add((b, null, owner));

        foreach (var piece in b.LayoutBuildings)
            if (IsPieceMachine(Data(piece.RecordId))) _townWaiting.Add((b, piece, owner));
    }

    /// <summary>
    /// Whether a waiting town building or layout object has its machine now: it had one, or its building stands and it gets it (a ruin keeps
    /// waiting); an object of a bought house gets none and waits no more (the purchase destroyed it).
    /// </summary>
    bool MadeTownMachine(World world, TownBuilding building, TownLayoutBuilding? piece, int owner)
    {
        string id = piece is null ? TownWorkId(building) : TownWorkPrefix + piece.Id;
        if (world.Machines.Find(id) is not null) return true;
        if (piece is not null && world.Fixtures.IsEmptied(building.Key)) return true;
        if (world.Fixtures.IsDestroyed(building)) return false;

        if (piece is null) TownWork(world, building, owner);
        else PieceWork(world, building, piece, owner);
        return true;
    }

    /// <summary>
    /// Whether a layout object of <paramref name="data"/> gets its machine when its town registers: one that makes something
    /// (<see cref="MakesGoods"/>: an interior hydroponic farm, a refinery), and a battery bank, whose charge the town's frame moves
    /// (docs/game/buildings-production.md "Power"). A layout's generators are the frame's as a town's are (<see cref="NpcOutput"/>). One that makes
    /// nothing gets none here: the player gives a layout object no order, so no job waits for it.
    /// </summary>
    static bool IsPieceMachine(MachineData? data) => MakesGoods(data) || data is { IsBattery: true };

    /// <summary>
    /// Whether a town building of <paramref name="data"/> gets its machine when its town registers: a farm or a producer (<see cref="MakesGoods"/>),
    /// whose state its workers and the hours change, or a machine that makes nothing but takes the player's order
    /// (<see cref="MachineData.IsProductlessInTown"/>), so that an Operating machine job on it finds its site again after a load. The other
    /// functionalities hold nothing an NPC changes: a research bench counts for the player's research alone, a crafting bench has no queue, a
    /// town's generators are the power frame's (<see cref="NpcGeneration"/>), and its storages are container fixtures; those get a machine only
    /// when a worker or the player's order comes (<see cref="TownWork"/>).
    /// </summary>
    static bool IsTownMachine(MachineData? data) => MakesGoods(data) || data is { IsProductlessInTown: true };

    /// <summary>
    /// Whether <paramref name="data"/> is a farm or a producer (a mine, well, refinery or rain collector).
    /// </summary>
    static bool MakesGoods(MachineData? data) => data is { Farm: not null } or { IsProducer: true };

    /// <summary>
    /// A town building's machine as the holder of its faction's goods (<see cref="Crime.StealSource"/>: the building is its own container, and it
    /// stands in the building its <c>isInsideBuilding</c> handle names, a layout object in its house, whose residents watch and own it); null for
    /// any other site.
    /// </summary>
    public Crime.StealSource? TownGoods(string site)
    {
        if (!IsTownWork(site) || TownWorkSite(site) is not { } s) return null;

        string key = site[TownWorkPrefix.Length..];
        return new(site, s.Owner, key, s.Position, s.Record, TownBuildingOf(key)?.Building.InsideOf ?? s.Parent);
    }

    /// <summary>
    /// A take out of another faction's town machine (<see cref="Take"/>): the stolen mark the taken items get
    /// (<see cref="Crime.CrimeSystem.GoodsMark"/>; none for any other take or with nobody living there), then, when the taker has
    /// <paramref name="room"/> for them with it, the Theft and the steal roll (<see cref="Crime.CrimeSystem.Steal"/>), else the Theft alone (no roll,
    /// no thievery XP, #796). True: caught or no room, nothing moves.
    /// </summary>
    static bool CaughtTaking(World world, Crime.StealSource? goods, CharacterId taker, CharacterCold cold, Func<StolenMark, bool> room,
        out StolenMark mark)
    {
        mark = StolenMark.None;
        if (goods is not { } g || TheftMark(world, g, cold) is not { } stolen) return false;

        mark = stolen;
        bool fits = room(mark);
        if (world.SystemOf<Crime.CrimeSystem>() is not { } crimes || !world.Characters.TryResolveNext(taker, out int thief)) return !fits;

        if (!fits) crimes.PendSteal(world, thief, g, Crime.CrimeSystem.TakeKind.RightClick);
        return !fits || crimes.Steal(world, thief, g, Crime.CrimeSystem.TakeKind.RightClick);
    }

    /// <summary>
    /// The mark goods get when <paramref name="cold"/> takes them out of <paramref name="goods"/> by hand
    /// (<see cref="Crime.CrimeSystem.GoodsMark"/>; <see cref="StolenMark.None"/> with nobody living there); null when they are not another
    /// faction's or the take is no stealing (<see cref="Crime.CrimeSystem.IsStealing(World, Crime.StealSource)"/>).
    /// </summary>
    static StolenMark? TheftMark(World world, Crime.StealSource? goods, CharacterCold cold)
    {
        if (goods is not { Owner: >= 0 } g || g.Owner == cold.Faction || !Crime.CrimeSystem.IsStealing(world, g)) return null;

        return Crime.CrimeSystem.GoodsMark(world, g);
    }

    /// <summary>
    /// State 66 <c>haveSomeResourcesFrom</c> (<c>FUN_140597530</c>, <b>Observed</b>): the character carries the machine's output item.
    /// </summary>
    public static bool CarriesOutputOf(CharacterCold cold, Machine m) => m.Output is { } o && Carries(cold, o.Recipe.Item);

    /// <summary>
    /// State 67 <c>haveSomeResourcesFor</c> (<c>FUN_1405a45f0</c>, <b>Observed</b>): the character carries an item one of the machine's inputs takes.
    /// </summary>
    public static bool CarriesInputOf(CharacterCold cold, Machine m) => m.Inputs.Any(input => input.Rate > 0 && Carries(cold, input.Item));

    /// <summary>
    /// Whether the character carries <paramref name="item"/> (in its inventory or its backpack's).
    /// </summary>
    internal static bool Carries(CharacterCold cold, string item) =>
        cold.Inventory is { } inv && inv.Searched(carriedBags: false).Any(i => i.Record == item);

    /// <summary>
    /// <c>Task_FillMachine</c> (row 93, <c>FUN_140344510</c>, <b>Verified</b>) at a machine with a production component: the carried items (inventory
    /// and worn backpack) its inputs accept go into them up to each input's capacity, a unit at a time.
    /// </summary>
    void FillInputs(World world, CharacterCold cold, Machine m)
    {
        if (cold.Inventory is not { } inv) return;
        bool moved = false;
        foreach (var input in m.Inputs)
        {
            if (input.Rate <= 0) continue;
            foreach (var item in inv.Searched(carriedBags: false).Where(i => i.Record == input.Item).ToList())
            {
                int n = Math.Min(input.Recipe.Capacity - input.Count, item.Quantity);
                if (n <= 0) break;
                input.Count += n;
                item.Quantity -= n;
                if (item.Quantity == 0) (inv.Items.Contains(item) ? inv : inv.Backpack!.Contents!).Remove(item);
                moved = true;
            }
        }

        if (moved) world.Machines.Touch();
    }

    /// <summary>
    /// The machine a town building has made, null before its town registered or a worker came; for an outpost's workplace (a stand-in known by its
    /// site id, <see cref="TownBuilding.RuntimeKey"/>) the player's own machine.
    /// </summary>
    public static Machine? TownWorkOf(World world, TownBuilding building) => world.Machines.Find(WorkSiteId(building));

    /// <summary>
    /// The machine a worker works at a town building: <see cref="TownWorkOf"/>, else a town building's machine made now (<see cref="TownWork"/>);
    /// an outpost's workplace has no machine made for it.
    /// </summary>
    Machine? MachineFor(World world, TownBuilding building, int owner) =>
        TownWorkOf(world, building) ?? (building.RuntimeKey is null ? TownWork(world, building, owner) : null);

    /// <summary>
    /// Tallies active explicit operators (<see cref="ForEachJobOperator{TState}"/>) per machine site for this tick's <see cref="TownOperate"/>
    /// capacity checks.
    /// </summary>
    void StampOperateCounts(World world)
    {
        _operateCounts.Clear();
        ForEachJobOperator(world, _operateCounts, static (counts, site) => counts[site] = counts.GetValueOrDefault(site) + 1);
    }

    /// <summary>
    /// The workers of town machines at their building this tick (serial, before the players' operators): the AI's workers that stand at their
    /// building doing row 87 or 221 operate it (<see cref="TownOperate"/>), those doing row 92 empty its output into their inventory and those doing
    /// row 93 fill its inputs.
    /// </summary>
    void TownWorkers(World world, float dt)
    {
        var table = world.Characters;
        ClearResearchWork(world);
        StampOperateCounts(world);
        foreach (int i in table.Slots(ColdColumn.Operator))
        {
            if (!table.Next[i].Alive
                || table.Cold(i) is not { Ai: { WorkOperate: not null } or { CollectFrom: not null } or { FillTo: not null } } cold)
                continue;

            ref var n = ref table.Next[i];
            var mind = cold.Ai!;
            var building = mind.WorkOperate ?? mind.CollectFrom ?? mind.FillTo!;
            if (!Able(cold) || mind.Behaviour != Ai.AiBehaviour.Work || !AtTownWork(world, i, building, mind.WorkRange)) continue;
            if (MachineFor(world, building, mind.WorkOwner) is not { } m || !Live(world, m)) continue;
            if (mind.FillTo is not null) FillInputs(world, cold, m);
            else if (mind.CollectFrom is not null) TakeOutput(world, cold, n.Position, m);
            else if (mind.WorkOperate is not null && MachinePowered(world, m) && !TownOperate(world, i, cold, m, dt))
                Ai.AiSystem.AbandonWork(cold, mind);
        }
    }

    /// <summary>
    /// Whether a worker stands at the town building (<see cref="Ai.AiSystem.AtWorkplace"/>), idle or resting; in a world without the AI system
    /// (nothing reads the building's use nodes there), within <paramref name="reach"/> of the building's position.
    /// </summary>
    static bool AtTownWork(World world, int slot, TownBuilding building, float reach)
    {
        ref readonly var n = ref world.Characters.Next[slot];
        if ((CharacterTask)n.Task is not (CharacterTask.Idle or CharacterTask.Rest)) return false;
        if (world.SystemOf<Ai.AiSystem>() is { } ai) return ai.AtWorkplace(world, in n, building);

        return Ai.AiSystem.AtWork(in n, building.Position, reach);
    }

    /// <summary>
    /// One worker's frame at a town machine, rows 87 and 221 alike (<c>Task_OperateMachine</c>'s update reads no row, <c>FUN_14035bc90</c>,
    /// <b>Verified</b>): the building's work step at the worker's skill (<see cref="WorkStep"/>, as the player's operator) and the operating XP. A
    /// research bench's work counts only for a player-owned one (<c>FUN_14029b8d0</c>), so only at an outpost, where it adds to the tick's
    /// contributions (<see cref="_researchWork"/>); a crafting bench's only for a queued craft (<c>FUN_1402b5a40</c>). A crafting bench does not
    /// refuse its operator: its <c>dontNeedWorkRightNow</c> (slot <c>0x4e8</c>) is a constant 0 (<c>FUN_1402ab3c0</c>). At a training dummy
    /// (function 7) the operating XP is skipped and the work step is the dummy's training (<see cref="TrainingXp"/>). Returns false when the machine
    /// is automatic or has no free operator place left (explicit operators included).
    /// </summary>
    bool TownOperate(World world, int slot, CharacterCold cold, Machine m, float dt)
    {
        if (m.Data.IsAutomatic || m.Operators + _operateCounts.GetValueOrDefault(m.Site) >= m.Data.MaxOperators)
        {
            cold.Operating = false;
            return false;
        }

        // tryOperate (slot 0x4f8, FUN_1400f8030) refuses while the building needs no work (dontNeedWorkRightNow, slot 0x4e8): the player's research
        // bench with no current research, or a growing watered farm.
        if (NeedsNoWork(world, m)) return true;

        if (m.Data.IsTraining)
        {
            CountOperators(m, m.Operators + 1);
            cold.Operating = true;
            TrainingXp(world, cold, m.Data, dt);
            return true;
        }

        CountOperators(m, m.Operators + 1);
        cold.Operating = WorkStep(world, slot, cold, m, dt, _researchWork);
        if (m.Farm is null || cold.Operating) OperatingXp(world, cold, m.Data.Stat, dt);
        return true;
    }

    /// <summary>
    /// The residents pretend-operating a workstation or training dummy of their home (row 221, <see cref="Ai.AiMind.PretendAt"/>, set once the seat
    /// act has them there), or relaxing at an outdoor table they operate (a Campfire; row 87 under 214): at a dummy its training; at a workstation
    /// <see cref="TownOperate"/> on the piece's own machine (<see cref="PieceWork"/>), as <c>Task_OperateMachine</c>'s update does for any machine
    /// (<c>FUN_14035bc90</c>: the operating XP, then the building's work step, slot <c>0x4b0</c>), so a refinery or hydroponic farm at home fills its
    /// output; a research or crafting piece's step makes nothing for them (the player's faction only, a queued craft only). A piece with no machine
    /// data, or none of the house's layout (an outdoor table), gives the operating XP alone.
    /// </summary>
    void HomePretenders(World world, float dt)
    {
        var table = world.Characters;
        foreach (int i in table.Slots(ColdColumn.Operator))
        {
            if (!table.Next[i].Alive || table.Cold(i) is not { Ai: { PretendAt: { Record: { } record } spot } mind } cold) continue;

            bool there = mind.Behaviour is Ai.AiBehaviour.Sit or Ai.AiBehaviour.Relax && (CharacterTask)table.Next[i].Task == CharacterTask.Idle;
            if (!Able(cold) || !there || Data(record) is not { } data) continue;

            if (data.IsTraining) TrainingXp(world, cold, data, dt);
            else if (spot.Piece is { } piece && TownWork(world, piece) is { } m) PretendOperate(world, i, cold, m, dt);
            else OperatingXp(world, cold, data.Stat, dt);
        }
    }

    /// <summary>
    /// One pretending resident's frame at its piece's machine: <see cref="TownOperate"/> while the piece has power (state 93, a start condition of
    /// 221 as of 87, which <see cref="TownWorkers"/> holds the AI's workers to alike).
    /// </summary>
    void PretendOperate(World world, int slot, CharacterCold cold, Machine m, float dt)
    {
        if (Live(world, m) && MachinePowered(world, m) && !TownOperate(world, slot, cold, m, dt))
            Ai.AiSystem.AbandonSeat(world, slot, sitting: false);
    }

    /// <summary>
    /// State 93 BUILDING_HAS_POWER of a house's layout object (<c>FUN_140596ab0</c> -> <c>FUN_140299370</c>): its machine's power, true for an
    /// object that is no machine (a building class below 2) or draws nothing. Makes the machine on the first ask (<see cref="TownWork(World,
    /// string)"/>); serial phases only.
    /// </summary>
    public bool PiecePowered(World world, string piece) => TownWork(world, piece) is not { } m || MachinePowered(world, m);

    /// <summary>
    /// <c>Task_EmptyMachine</c> with flag 0 (row 92, <c>FUN_14033cd10</c>, <b>Verified</b>) at a machine with an output, the character standing at
    /// <paramref name="at"/>: the output's item goes into its inventory (the worn backpack when the main grid is full) a unit at a time while there
    /// is room, up to what the town wants of it (<see cref="FillDemand.Count"/>, the task's slot 5); a producer whose status was 1 (output full) then
    /// goes back to 2. The task then ends, failed when nothing moved (<see cref="Ai.AiSystem.CollectDone"/>).
    /// </summary>
    void TakeOutput(World world, CharacterCold cold, Vector3 at, Machine m)
    {
        if (cold.Inventory is not { } inv) return;

        int moved = 0;
        if (m.Output is { Count: > 0 } output && _items.Create(output.Recipe.Item, 1) is { } one)
        {
            int wanted = FillDemand.Count(world, _towns, cold, at, one, m.Site, m.Data.Id);
            while (moved < wanted && output.Count > 0 && _items.Create(output.Recipe.Item, 1) is { } unit && inv.HasRoomFor(unit) && inv.Add(unit))
            {
                output.Count--;
                moved++;
            }
        }

        Ai.AiSystem.CollectDone(cold, moved > 0);
        if (moved == 0) return;

        if (m.Status == 1) m.Status = 2;
        world.Machines.Touch();
    }
}