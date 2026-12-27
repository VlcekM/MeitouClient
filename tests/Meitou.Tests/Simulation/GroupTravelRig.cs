using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Movement.GroupTravel;
using Meitou.Simulation.Navigation;
using Meitou.Simulation.Player;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// One member of a <see cref="GroupTravelRig"/>'s squad: where it starts, its top speed, its size and how fast it speeds up (a human by default).
/// </summary>
sealed record Traveller(Vector3 Start, float Speed = 200, float Footprint = 4, float Acceleration = 24);

/// <summary>
/// A squad of the player's on a <see cref="GroupTravelMap"/>, in Group speed, whose searches are answered at once. The zones round the walkers and
/// on their routes are loaded as they go, as in the game.
/// </summary>
sealed class GroupTravelRig : IDisposable
{
    /// <summary>
    /// The rules with every feature off.
    /// </summary>
    public static readonly GroupTravelRules Off = new() { SharedRoutes = false, WaitsForSlow = false, SameAcceleration = false };

    readonly NavmeshWalkability _nav = new((_, _) => GroupTravelMap.Ground);
    readonly MovementSystem _movement;
    readonly List<CharacterId> _ids = [];
    readonly List<Vector3>[] _trails;
    GroupTravelMap _map;

    public GroupTravelRig(GroupTravelMap map, GroupTravelRules rules, IReadOnlyList<Traveller> squad, bool server = false)
    {
        _map = map;
        var walk = new NavAdapter(_nav);
        _movement = new MovementSystem(new PathService(walk, true));
        var settings = new WorldSettings { Seed = 5, Threads = 1, PublishSnapshots = false, Server = server ? new ServerScaling() : null };
        World = new SimWorld(settings, walk, [new PlayerSystem(), _movement]) { GroupTravel = rules };
        foreach (var member in squad) _ids.Add(Spawn(member));
        var members = new Squad { Id = 0, TemplateId = "t" };
        members.Members.AddRange(_ids);
        World.Squads.Add(members);
        _trails = [.. squad.Select(m => new List<Vector3> { m.Start })];
        while (LoadNext())
        {
        }
    }

    public SimWorld World { get; }

    /// <summary>
    /// The tests of the way ahead under way now.
    /// </summary>
    public IReadOnlyList<(Vector3 At, float Radius)> Ghosts => _movement.GroupRoutes.Ghosts(World);

    /// <summary>
    /// Where the members are now.
    /// </summary>
    public IReadOnlyList<Vector3> Places => [.. _ids.Select(id => World.Characters.Next[id.Slot].Position)];

    /// <summary>
    /// The distance between the two members farthest apart.
    /// </summary>
    public float Spread => Places.Max(a => Places.Max(b => Vector3.Distance(a, b)));

    /// <summary>
    /// The longest way a member has walked.
    /// </summary>
    public float LongestWalk => _trails.Max(t => t.Zip(t.Skip(1), Vector3.Distance).Sum());

    CharacterId Spawn(Traveller member)
    {
        var race = new RaceData
        {
            StringId = "r", Name = "r", PathfindFootprintRadius = member.Footprint, PathfindAcceleration = member.Acceleration,
        };
        var cold = new CharacterCold
        {
            Name = "m", Race = race, Stats = new CharacterStats(), Medical = MedicalState.Create(race, 50), IsPlayer = true,
            RunSpeed = SpeedMode.Group, SpeedGroup = 1,
        };
        var hot = new CharacterHot { Position = member.Start, MaxSpeed = member.Speed, WalkSpeed = 15, Task = (byte)CharacterTask.Idle };
        return World.Characters.Spawn(hot, cold, 0);
    }

    /// <summary>
    /// Orders everyone to one place.
    /// </summary>
    public void Order(Vector3 goal) => World.Commands.Enqueue(new MoveOrder([.. _ids], goal) { Tick = World.Tick });

    /// <summary>
    /// Sends a member to a locked door at <paramref name="spot"/> first, as the lock system does; null: the door is open, and its walk goes on.
    /// </summary>
    public void SendToDoor(int member, Vector3? spot)
    {
        int slot = _ids[member].Slot;
        ref var hot = ref World.Characters.PreviousMutable[slot];
        var cold = World.Characters.Cold(slot)!;
        cold.DoorSpot = spot;
        cold.DoorWay = spot is null ? null : (hot.Goal, hot.Mode);
        cold.PathRequest = 0;
        hot.PathCursor = 0;
        hot.Flags = (ushort)(hot.Flags & ~(ushort)(MoveFlags.AnyPath | MoveFlags.DoorWay) | (ushort)MoveFlags.NeedPath);
        if (spot is not null) hot.Flags |= (ushort)MoveFlags.DoorWay;
    }

    /// <summary>
    /// Runs until everyone is within 100 units of the goal, at most <paramref name="ticks"/>; whether they are.
    /// </summary>
    public bool RunTo(Vector3 goal, int ticks)
    {
        for (int t = 0; t < ticks; t++)
        {
            Run(1);
            if (Places.All(p => Vector3.Distance(p, goal) < 100)) return true;
        }

        return false;
    }

    public void Run(int ticks)
    {
        for (int t = 0; t < ticks; t++)
        {
            World.RunTicks(1);
            if (World.Tick % 20 == 0) LoadNext();
            for (int i = 0; i < _ids.Count; i++) _trails[i].Add(Places[i]);
        }
    }

    /// <summary>
    /// The map changes under the walkers.
    /// </summary>
    public void Change(GroupTravelMap map)
    {
        _map = map;
        var loaded = map.Meshes.Values.Where(m => _nav.World.Contains(new(m.ZoneX, m.ZoneZ))).ToList();
        foreach (var mesh in loaded) Publish(mesh);
    }

    /// <summary>
    /// For each member, whether it first came past <paramref name="x"/> on the lower side of <paramref name="z"/>; null: it has not.
    /// </summary>
    public IReadOnlyList<bool?> Below(float x, float z)
    {
        var at = GroupTravelMap.At(x, z);
        return [.. _trails.Select(t => t.FindIndex(p => p.X >= at.X) is >= 0 and var k ? t[k].Z < at.Z : (bool?)null)];
    }

    /// <summary>
    /// Loads one more zone round the walkers or on a route asked for; false: all are.
    /// </summary>
    bool LoadNext()
    {
        const float size = WorldLayout.ZoneSize;
        var asked = _nav.RouteZones(TimeSpan.FromMinutes(5)).ToHashSet();
        var next = _map.Meshes.Values.FirstOrDefault(m => !_nav.World.Contains(new(m.ZoneX, m.ZoneZ))
            && (asked.Contains(new(m.ZoneX, m.ZoneZ)) || Places.Any(p => Near(p.X - m.BoundsMin.X) && Near(p.Z - m.BoundsMin.Y))));
        if (next is null) return false;

        Publish(next);
        return true;

        static bool Near(float offset) => MathF.Abs(offset - size / 2) < size;
    }

    /// <summary>
    /// Puts a zone's mesh in the map and has the walkers there search again.
    /// </summary>
    void Publish(ZoneNavMesh mesh)
    {
        _nav.SetWorld(_nav.World.With(mesh));
        World.Commands.Enqueue(new RepathCommand { Zones = new HashSet<ZoneCoordinate> { new(mesh.ZoneX, mesh.ZoneZ) }, Tick = World.Tick });
    }

    public void Dispose() => World.Dispose();
}
