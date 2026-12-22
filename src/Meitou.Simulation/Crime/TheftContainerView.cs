using Meitou.Simulation.Construction;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Locks;

namespace Meitou.Simulation.Crime;

/// <summary>
/// The containers a take by the player's faction would steal from (<see cref="CrimeSystem.TheftContainers"/>), kept between publishes
/// (<see cref="WorldSnapshot.TheftContainers"/>): the containers that may steal and the buildings they stand in
/// (<see cref="CrimeSystem.TheftBuilding"/>) are picked again only when what they read moved (<see cref="Stamp"/>, or a container's owner); the
/// residents of those buildings are asked every time (their leaders stand, fall and change faction with no count to watch), and the last set is
/// handed out again while every building answers as before. A set once handed out is never changed. Serial phases (the publish).
/// </summary>
internal sealed class TheftContainerView
{
    /// <summary>
    /// What the picked containers read besides each container's owner: the fixtures' revision (<see cref="FixtureRegistry.IdsRevision"/>), the
    /// roster's (<c>PlayerRoster.Version</c>: who plays), the crime system with its faction table's size (the factions' <c>not real</c>) and the
    /// construction system (the BUILDING data).
    /// </summary>
    readonly record struct Stamp(long FixtureLists, int Roster, CrimeSystem? Crime, int FactionCount, ConstructionSystem? Construction);

    /// <summary>
    /// The stamp the containers were picked at (null: never).
    /// </summary>
    Stamp? _pickedAt;

    /// <summary>
    /// Every container with an inventory when they were picked, in registration order.
    /// </summary>
    Fixture[] _containers = [];

    /// <summary>
    /// The owner each of <see cref="_containers"/> had when they were picked.
    /// </summary>
    int[] _owners = [];

    /// <summary>
    /// The buildings the picked containers stand in, each once, in the order first met.
    /// </summary>
    string[] _buildings = [];

    /// <summary>
    /// The ids of the picked containers standing in each of <see cref="_buildings"/>.
    /// </summary>
    List<string>[] _ids = [];

    /// <summary>
    /// The place of each of <see cref="_buildings"/> by its key.
    /// </summary>
    readonly Dictionary<string, int> _buildingAt = new(StringComparer.Ordinal);

    /// <summary>
    /// The resident squad of each of <see cref="_buildings"/> as last asked (null: none).
    /// </summary>
    Squad?[] _residents = [];

    /// <summary>
    /// Whether a take out of each of <see cref="_buildings"/> stole at the last answer.
    /// </summary>
    bool[] _stolen = [];

    /// <summary>
    /// The last answer (null: none since the containers were picked).
    /// </summary>
    IReadOnlySet<string>? _answer;

    /// <summary>
    /// Tick when <see cref="_answer"/> was last refreshed on a dedicated server.
    /// </summary>
    long _serverTick = long.MinValue;

    /// <summary>
    /// Minimum ticks between resident/owner rechecks on a dedicated server when the structural stamp has not moved (1 s at 30 TPS).
    /// </summary>
    const long ServerRefreshTicks = 30;

    /// <summary>
    /// The containers a take by the player's faction would steal from now, by fixture id: the last answer while nothing it read changed.
    /// </summary>
    public IReadOnlySet<string> Of(World world)
    {
        var stamp = StampOf(world);
        if (_answer is not null && _pickedAt == stamp && world.Settings.Server is not null
            && world.Tick >= _serverTick && world.Tick - _serverTick < ServerRefreshTicks)
        {
            return _answer;
        }

        if (_pickedAt != stamp || OwnersMoved()) Pick(world, stamp);

        _serverTick = world.Tick;
        return Answer(world);
    }

    /// <summary>
    /// The stamp of <paramref name="world"/> now.
    /// </summary>
    static Stamp StampOf(World world)
    {
        var crime = world.SystemOf<CrimeSystem>();
        int factions = crime?.Factions.Relations.Total ?? 0;

        return new Stamp(world.Fixtures.IdsRevision, world.Players.Version, crime, factions, world.SystemOf<ConstructionSystem>());
    }

    /// <summary>
    /// Whether a picked container's owner moved since: an owner written past the registry's own steps (a code mod's) moves no count.
    /// </summary>
    bool OwnersMoved()
    {
        for (int i = 0; i < _containers.Length; i++)
        {
            if (_containers[i].Owner != _owners[i]) return true;
        }

        return false;
    }

    /// <summary>
    /// Picks the containers again: every container with an inventory and its owner, and those that may steal grouped by the building they stand in.
    /// </summary>
    void Pick(World world, Stamp stamp)
    {
        var containers = new List<Fixture>();
        var buildings = new List<string>();
        var ids = new List<List<string>>();
        _buildingAt.Clear();
        foreach (var f in world.Fixtures.All)
        {
            if (f.Contents is null) continue;

            containers.Add(f);
            if (CrimeSystem.TheftBuilding(world, f) is { } building) IdsOf(building, buildings, ids).Add(f.Id);
        }

        _containers = [.. containers];
        _owners = [.. containers.Select(static f => f.Owner)];
        _buildings = [.. buildings];
        _ids = [.. ids];
        _residents = new Squad?[_buildings.Length];
        _stolen = new bool[_buildings.Length];
        _answer = null;
        _pickedAt = stamp;
    }

    /// <summary>
    /// The id list of <paramref name="building"/>'s picked containers, added to <paramref name="buildings"/> and <paramref name="ids"/> on its first
    /// container.
    /// </summary>
    List<string> IdsOf(string building, List<string> buildings, List<List<string>> ids)
    {
        if (_buildingAt.TryGetValue(building, out int at)) return ids[at];

        _buildingAt[building] = buildings.Count;
        buildings.Add(building);
        ids.Add([]);

        return ids[^1];
    }

    /// <summary>
    /// Asks each picked building's residents whether a take steals from them; the last answer while each building answers as before, else a new set
    /// of the ids of the containers in the buildings that do.
    /// </summary>
    IReadOnlySet<string> Answer(World world)
    {
        if (_buildings.Length > 0) FindResidents(world);

        bool changed = _answer is null;
        for (int i = 0; i < _buildings.Length; i++)
        {
            bool stolen = _residents[i] is { } squad && CrimeSystem.StealsFromResidents(world, squad);
            if (stolen == _stolen[i]) continue;

            _stolen[i] = stolen;
            changed = true;
        }

        if (!changed) return _answer!;

        var theft = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < _buildings.Length; i++)
        {
            if (_stolen[i]) theft.UnionWith(_ids[i]);
        }

        return _answer = theft;
    }

    /// <summary>
    /// The resident squad of each picked building (<see cref="CrimeSystem.ResidentHome"/>): the last made of the squads of the building's template
    /// living there, as <c>CrimeSystem.ResidentSquad</c> finds it for one building; null for none.
    /// </summary>
    void FindResidents(World world)
    {
        Array.Clear(_residents);
        foreach (var squad in world.Squads.All)
        {
            if (CrimeSystem.ResidentHome(world, squad) is { } home && _buildingAt.TryGetValue(home.Key, out int at)) _residents[at] = squad;
        }
    }
}
