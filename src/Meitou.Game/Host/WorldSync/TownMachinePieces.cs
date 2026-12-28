using Meitou.Data.Gameplay.Construction;
using Meitou.Data.World;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Population;

namespace Meitou.Game.Host.WorldSync;

/// <summary>
/// The towns' machines a right click works at that are no plain level buildings (docs/game/ui-input.md "Building picking and selection"): the
/// machines and corpse disposals among the furniture of each house, and the benches with a storage grid, which are picked as containers. Each
/// house is read as it is drawn (<see cref="TownChanges.Drawn"/>). A house's are found the first time the pointer meets it and kept while it is
/// drawn from the same building, as the pointer asks for each house under it every frame.
/// </summary>
sealed class TownMachinePieces(GameHost host, Data.GameDatabase db)
{
    /// <summary>
    /// The population data and its <see cref="PopulationData.BuildingsRevision"/> the houses were read from.
    /// </summary>
    (PopulationData? Data, int Revision) _made = (null, -1);

    /// <summary>
    /// The towns' buildings by run-time key.
    /// </summary>
    readonly Dictionary<string, TownBuilding> _houses = new(StringComparer.Ordinal);

    /// <summary>
    /// The machine pieces of each house asked for, by its run-time key, with the building they were read from.
    /// </summary>
    readonly Dictionary<string, (TownBuilding Building, IReadOnlyList<TownPiece> Machines)> _byHouse = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether each BUILDING record seen is a machine a right click works at (<see cref="BuildingSync.TownMachine"/>), a corpse disposal
    /// (<see cref="BuildingSync.TownCorpseDisposal"/>) and a bench with a storage grid.
    /// </summary>
    readonly Dictionary<string, bool> _machines = new(StringComparer.Ordinal), _disposals = new(StringComparer.Ordinal),
        _storing = new(StringComparer.Ordinal);

    /// <summary>
    /// The functionality record of each BUILDING record seen.
    /// </summary>
    readonly Dictionary<string, Data.GameRecord?> _functions = new(StringComparer.Ordinal);

    /// <summary>
    /// The machines and corpse disposals among the furniture of the level building <paramref name="house"/>; none in a ruin or a bought house.
    /// </summary>
    public IReadOnlyList<TownPiece> PiecesOf(BuildingPlacement house)
    {
        ReadHouses();
        string key = house.Key;
        if (host.TownChanges.Drawn(key, _houses.GetValueOrDefault(key)) is not { } building) return [];
        if (!_byHouse.TryGetValue(key, out var made) || !ReferenceEquals(made.Building, building))
            _byHouse[key] = made = (building, MachinesIn(building));
        if (made.Machines.Count == 0) return [];

        bool bought = host.TownChanges.IsEmptied(key)
            || host.BuildingSync.ShownBuildings.TryGetValue(key, out var site) && site.LevelPlacement is { WithoutInterior: true };
        return bought || host.BuildingSync.LevelDestroyed(house) ? [] : made.Machines;
    }

    /// <summary>
    /// Whether <paramref name="container"/> is a town's bench characters operate (a research bench): a building of its town or a layout object
    /// of one.
    /// </summary>
    public bool IsBench(ContainerSpot container)
    {
        if (!StoringBench(container.Record) || host.PopData is not { } data) return false;
        if ((uint)container.Town.Site >= (uint)data.Sites.Count) return false;

        foreach (var b in data.Sites[container.Town.Site].Buildings)
        {
            if (b.Key == container.Id) return true;

            foreach (var piece in host.TownChanges.Drawn(b.Key, b)!.LayoutBuildings)
                if (piece.Id == container.Id) return true;
        }

        return false;
    }

    /// <summary>
    /// Reads the towns' buildings again when their lists changed.
    /// </summary>
    void ReadHouses()
    {
        var now = (host.PopData, host.PopData?.BuildingsRevision ?? -1);
        if (_made == now) return;

        _made = now;
        _houses.Clear();
        _byHouse.Clear();
        if (now.PopData is not { } data) return;

        foreach (var site in data.Sites)
            foreach (var b in site.Buildings)
                _houses[b.Key] = b;
    }

    /// <summary>
    /// The machines and corpse disposals among the furniture of <paramref name="house"/>.
    /// </summary>
    IReadOnlyList<TownPiece> MachinesIn(TownBuilding house)
    {
        List<TownPiece>? machines = null;
        foreach (var piece in house.Pieces)
        {
            if (BuildingSync.TownMachine(db, _machines, piece.RecordId)
                || BuildingSync.TownCorpseDisposal(db, _functions, _disposals, piece.RecordId))
                (machines ??= []).Add(piece);
        }

        return machines ?? [];
    }

    /// <summary>
    /// Whether <paramref name="record"/> is a machine characters operate with a storage grid of its own.
    /// </summary>
    bool StoringBench(string record)
    {
        if (_storing.TryGetValue(record, out bool stores)) return stores;

        return _storing[record] = db.Find(record) is { } r && MachineData.From(db, r) is { OperableInTown: true, IsAutomatic: false, HasInventory: true };
    }
}
