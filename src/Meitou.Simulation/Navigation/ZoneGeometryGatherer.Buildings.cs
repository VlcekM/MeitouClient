using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Physics;
using Meitou.Data.World;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// The buildings of a gather: the placements near the zone, their hash, and their parts' collision as triangles, carvers, door painters and solids.
/// </summary>
internal sealed partial class ZoneGeometryGatherer
{
    /// <summary>
    /// How far (units) a building reaches past the zone box: placements this near are gathered (engine choice).
    /// </summary>
    const float BuildingReach = 600;

    /// <summary>
    /// Placed buildings near the zone box (the box grown by the margin and a building's reach), with their records and states.
    /// </summary>
    internal IEnumerable<ResolvedBuilding> NearBuildings(ZoneCoordinate zone, Vector2 zoneMin, Vector2 zoneMax, float margin)
    {
        var lo = zoneMin - new Vector2(margin + BuildingReach);
        var hi = zoneMax + new Vector2(margin + BuildingReach);
        Func<double, double, float> terrain = _map.HeightAt;
        for (int dz = -1; dz <= 1; dz++)
            for (int dx = -1; dx <= 1; dx++)
            {
                var z = new ZoneCoordinate(zone.X + dx, zone.Y + dz);
                var levelBuildings = _gatherTerrain.Maps.ClearsBuildings(z)
                    ? []
                    : BuildingsByZone.GetValueOrDefault(z) ?? [];
                // Runtime placements replace town houses by global key, or append newly placed buildings.
                foreach (var b in BuildingPlacements.Overlay(levelBuildings, _runtime?.In(z) ?? []))
                {
                    if (b.Position.X < lo.X || b.Position.X > hi.X || b.Position.Z < lo.Y || b.Position.Z > hi.Y)
                        continue;
                    if (BuildingPlacements.Resolve(b, _db, _levels, terrain) is { } resolved) yield return resolved;
                }
            }
    }

    /// <summary>
    /// Hash of the buildings that shape the zone's mesh (id, position with height, full rotation, destroyed) in the style of the original's zone hash
    /// (docs/game/pathfinding.md, "Hash"), and of the terrain patches under it: the cache key of a built mesh. Changes when a mod adds, moves or
    /// removes a building or reshapes the ground there. Takes the navmesh's terrain patches for the gather that follows (<see cref="TakeTerrain"/>).
    /// </summary>
    public uint BuildingHash(ZoneCoordinate zone, float margin = DefaultMargin)
    {
        TakeTerrain();
        return HashOf(zone, margin);
    }

    /// <summary>
    /// <see cref="BuildingHash"/> on the terrain patches already taken.
    /// </summary>
    uint HashOf(ZoneCoordinate zone, float margin)
    {
        var (ox, oz) = WorldLayout.ZoneOrigin(zone);
        var min = new Vector2((float)ox, (float)oz);
        uint hash = 0x9e3779b9;
        foreach (var (b, _, _, destroyed) in NearBuildings(zone, min, min + new Vector2(WorldLayout.ZoneSize), margin))
        {
            hash = Combine(hash, (uint)(long)b.Position.X ^ 0xdeadbeef);
            hash = Combine(hash, (uint)(long)b.Position.Z ^ 0xdeadbeef);
            hash = Combine(hash, (uint)Stable(b.BuildingId));
            hash = Combine(hash, (uint)BitConverter.SingleToInt32Bits(b.Rotation.W));
            hash = Combine(hash, (uint)BitConverter.SingleToInt32Bits(b.Rotation.Y));
            hash = Combine(hash, (uint)BitConverter.SingleToInt32Bits(b.Position.Y));
            hash = Combine(hash, (uint)BitConverter.SingleToInt32Bits(b.Rotation.X));
            hash = Combine(hash, (uint)BitConverter.SingleToInt32Bits(b.Rotation.Z));
            hash = Combine(hash, destroyed ? 1u : 0u);
            if (StateOf(b) is { } state)
            {
                hash = Combine(hash, (uint)Stable(b.LayoutName(state, exterior: true) + "|" + b.LayoutName(state, exterior: false)));
                hash = CombineLayoutEdits(hash, b, state);
            }

            if (b.WithoutInterior) hash = Combine(hash, 0x1e7e1u);   // only then, so the other zones' keys stay as they were
            if (b.PlayerOwned) hash = Combine(hash, 0x9a7e2u);   // its wall top is seeded (AddLinkedWallSeeds)
            if (b.FurnitureOwner is { } owner) hash = Combine(hash, (uint)Stable(owner));   // a replaced town's: other pieces (LayoutObjects)
        }
        hash = CombineShapes(hash, zone);
        hash = CombineTerrain(hash, zone, margin);
        hash = CombineClear(hash, zone);
        return IncludeFoliage ? CombineMaps(CombineTowns(hash, zone), zone) : hash;
    }

    /// <summary>
    /// <paramref name="hash"/> with what the level editor made of a building's layouts (<see cref="BuildingLayouts.EditStamp"/>); unchanged for the
    /// files' own, so the other zones' keys stay as they were.
    /// </summary>
    uint CombineLayoutEdits(uint hash, BuildingPlacement b, GameRecord state)
    {
        if (_db.Find(b.BuildingId) is not { } record) return hash;

        foreach (bool exterior in (ReadOnlySpan<bool>)[true, false])
        {
            uint stamp = _layouts.EditStamp(record, b.LayoutName(state, exterior), exterior);
            if (stamp != 0) hash = Combine(hash, stamp);
        }

        return hash;
    }

    /// <summary>
    /// <paramref name="hash"/> with any <see cref="MapKind.Clear"/> patches reaching <paramref name="zone"/> or its eight neighbours; unchanged when
    /// none does, so unmodded cache keys stay identical.
    /// </summary>
    uint CombineClear(uint hash, ZoneCoordinate zone)
    {
        if (_gatherTerrain.Maps.Clear.IsEmpty) return hash;
        ulong stamp = _gatherTerrain.Maps.Clear.Stamp(zone.X - 1, zone.Y - 1, zone.X + 2, zone.Y + 2);
        return stamp == 0 ? hash : Combine(Combine(hash, (uint)stamp ^ 0x636c7231u), (uint)(stamp >> 32));
    }

    /// <summary>
    /// <paramref name="hash"/> with the map patches that reach the zone's foliage (<see cref="FoliageMapReach.Stamp"/>); unchanged when there is none,
    /// so the keys of every other zone stay as they were.
    /// </summary>
    uint CombineMaps(uint hash, ZoneCoordinate zone)
    {
        ulong stamp = FoliageMapReach.Stamp(_gatherTerrain.Maps, zone);
        if (stamp == 0) return hash;

        return Combine(Combine(hash, (uint)stamp), (uint)(stamp >> 32));
    }

    /// <summary>
    /// <paramref name="hash"/> with the terrain patches the zone's gather reads (<see cref="TerrainPatches.Stamp"/> over the zone, its margin and the
    /// samples past it); unchanged when there is none, so the keys of every other zone stay as they were.
    /// </summary>
    uint CombineTerrain(uint hash, ZoneCoordinate zone, float margin)
    {
        int reach = (int)Math.Ceiling(margin / WorldLayout.SampleSpacing) + 2;
        int column0 = zone.X * WorldLayout.SamplesPerZone - reach;
        int row0 = zone.Y * WorldLayout.SamplesPerZone - reach;
        int side = WorldLayout.SamplesPerZone + 1 + 2 * reach;
        ulong stamp = _gatherTerrain.Current.Stamp(column0, row0, column0 + side, row0 + side);
        if (stamp == 0) return hash;

        return Combine(Combine(hash, (uint)stamp), (uint)(stamp >> 32));
    }

    /// <summary>
    /// <paramref name="hash"/> with the player's towns that keep foliage away from the zone's mesh (it depends on them through the foliage
    /// it is built with); unchanged when there is none, so the keys of every other zone stay as they were.
    /// </summary>
    uint CombineTowns(uint hash, ZoneCoordinate zone)
    {
        if (_runtime?.FoliageTowns is not { Towns.Count: > 0 } towns) return hash;

        foreach (var t in towns.NearZone(zone))
        {
            hash = Combine(hash, (uint)(int)MathF.Round(t.At.X) ^ 0x70747774u);
            hash = Combine(hash, (uint)(int)MathF.Round(t.At.Y));
            hash = Combine(hash, (uint)BitConverter.SingleToInt32Bits(t.Range));
            hash = Combine(hash, t.Owned ? 1u : 0u);
        }
        return hash;
    }

    /// <summary>
    /// Adds the buildings placed near the zone and the objects of their layouts, marks the range of building triangles, and sets the zone's building
    /// hash (<paramref name="knownHash"/> when the caller has it).
    /// </summary>
    void AddBuildings(ZoneGeometry g, uint? knownHash)
    {
        g.BuildingFirstTriangle = g.TriangleCount;
        foreach (var (b, record, position, destroyed) in NearBuildings(g.Zone, g.ZoneMin, g.ZoneMax, g.Margin))
        {
            g.Stats.Buildings++;
            var kind = InteriorOf(record);
            bool open = kind != InteriorKind.Real;
            bool upper = kind == InteriorKind.Blank && !record.GetBool("is wall gate") && !record.GetBool("links together");
            AddBuilding(g, record, b.Key, position, b.Rotation, destroyed, open: open, upper: upper);
            if (InZone(g, b.Position)) QueueDoor(g, record, kind, b.Key, position, b.Rotation, destroyed);
            foreach (var (item, at, rotation) in LayoutObjects(b, record, position, destroyed))
                AddBuilding(g, item.Building, $"{b.Key}/{item.InstanceId}", at, rotation, destroyed: false, floor: item.Floor, open: open,
                        upper: upper);
        }
        foreach (var shape in NearShapes(g.Zone))
            AddRuntimeShape(g, shape);
        g.BuildingLastTriangle = g.TriangleCount;
        g.BuildingHash = knownHash ?? HashOf(g.Zone, g.Margin);
    }

    /// <summary>
    /// The runtime shapes (<see cref="NavRuntimeShapes"/>) placed in the zone and its neighbours, which may reach it.
    /// </summary>
    IEnumerable<NavRuntimeShape> NearShapes(ZoneCoordinate zone)
    {
        if (_runtime is null) yield break;

        for (int dz = -1; dz <= 1; dz++)
            for (int dx = -1; dx <= 1; dx++)
                foreach (var shape in _runtime.Shapes.In(new ZoneCoordinate(zone.X + dx, zone.Y + dz)))
                    yield return shape;
    }

    /// <summary>
    /// Adds a runtime shape's boxes: a walkable one's faces up to <see cref="BuildingSlopeDegrees"/> are ground, an obstacle's cut; each is a solid
    /// that removes the floor inside it.
    /// </summary>
    void AddRuntimeShape(ZoneGeometry g, NavRuntimeShape shape)
    {
        g.Stats.Buildings++;
        foreach (var box in shape.Boxes)
        {
            g.Stats.Shapes++;
            AddPlaced(g, box.Corners(), NavBox.Indices, convex: true, box.Walkable ? BuildingSlopeDegrees : 0, carve: true, meshSolid: false);
        }
    }

    /// <summary>
    /// <paramref name="hash"/> with the runtime shapes near the zone (key, and each box's place, turn and size); unchanged when there is none, so the
    /// keys of every other zone stay as they were.
    /// </summary>
    uint CombineShapes(uint hash, ZoneCoordinate zone)
    {
        foreach (var shape in NearShapes(zone))
        {
            hash = Combine(hash, (uint)Stable(shape.Key) ^ 0x5a4e5e5u);
            foreach (var box in shape.Boxes)
            {
                foreach (float f in (ReadOnlySpan<float>)[box.Centre.X, box.Centre.Y, box.Centre.Z, box.Rotation.X, box.Rotation.Y, box.Rotation.Z,
                             box.Rotation.W, box.Half.X, box.Half.Y, box.Half.Z])
                    hash = Combine(hash, (uint)BitConverter.SingleToInt32Bits(f));
                hash = Combine(hash, box.Walkable ? 1u : 0u);
            }
        }
        return hash;
    }

    /// <summary>
    /// Whether <paramref name="at"/> lies in the zone's own box (each building is in one zone's gate list).
    /// </summary>
    static bool InZone(ZoneGeometry g, Vector3 at) => at.X >= g.ZoneMin.X && at.X < g.ZoneMax.X && at.Z >= g.ZoneMin.Y && at.Z < g.ZoneMax.Y;

    /// <summary>
    /// Queues a building's first door: a gate's for <see cref="ZoneGeometry.GateSides"/> (a GatewayBuilding, made for <c>is wall gate</c>,
    /// <c>FUN_14057cc70</c>), another building with a real interior's for <see cref="ZoneGeometry.CodePoints"/>. A destroyed building has no doors;
    /// an interior building without a door reads its code at its position (<c>FUN_140555fd0</c>).
    /// </summary>
    void QueueDoor(ZoneGeometry g, GameRecord building, InteriorKind kind, string key, Vector3 position, Quaternion rotation, bool destroyed)
    {
        bool gate = building.GetBool("is wall gate");
        if (!gate && kind != InteriorKind.Real) return;

        if (!destroyed && FirstDoor(building, key, position, rotation) is var (door, frame, node))
        {
            (gate ? g.GateDoors : g.CodeDoors).Add((key, door, frame, node));
            return;
        }

        if (!gate) g.CodePoints.Add(new BuildingCodePoint(key, position));
    }

    /// <summary>
    /// The building's door 0 with a collision box (its record, box and the building's node), null when it has none.
    /// </summary>
    (GameRecord Door, DoorFrame Frame, Matrix4x4 Node)? FirstDoor(GameRecord building, string key, Vector3 position, Quaternion rotation)
    {
        var node = NodeMatrix(building, position, rotation);
        foreach (var mesh in WorldObjectLayout.Building(_db, building, key, position, rotation, new BuildingState(false)))
        {
            if (mesh.DoorIndex != 0 || mesh.CollisionPath(false) is not { Length: > 0 } path || _collision.Get(path) is not { } prepared) continue;
            if (prepared.Door.HalfExtents == Vector3.Zero) continue;

            return (mesh.Owner, prepared.Door, node);
        }

        return null;
    }

    /// <summary>
    /// Mixes <paramref name="v"/> into <paramref name="h"/> (the boost hash_combine step).
    /// </summary>
    static uint Combine(uint h, uint v) => h ^ (v + 0x9e3779b9 + (h << 6) + (h >> 2));

    /// <summary>
    /// A hash of <paramref name="s"/> that is the same in every run (17, then x 31 plus each character), unlike <see cref="string.GetHashCode()"/>.
    /// </summary>
    static int Stable(string s)
    {
        unchecked
        {
            int h = 17;
            foreach (char c in s) h = h * 31 + c;
            return h;
        }
    }

    /// <summary>
    /// The state record of a placement in its zone file (null when it has none).
    /// </summary>
    GameRecord? StateOf(BuildingPlacement b) => b.StateId is not null && _levels.Zones.TryGetValue(b.StateZone ?? b.Zone,
            out var zoneDb) ? zoneDb.Find(b.StateId) : null;

    /// <summary>
    /// Debug (the interior survey): an interior layout name per placement key in place of its level state's, "" for none.
    /// </summary>
    internal Dictionary<string, string> InteriorLayoutOverrides { get; } = [];

    /// <summary>
    /// Debug (the interior survey): each interior layout the building offers, with the middle of each collision shape of its objects that are no
    /// IGNORE (x and z of its box's middle, y of its base).
    /// </summary>
    internal IEnumerable<(string Name, List<Vector3> Shapes)> InteriorLayouts(InteriorSite site)
    {
        foreach (var name in _layouts.Names(site.Record, exterior: false))
            if (_layouts.Find(site.Record, name, exterior: false) is { } layout)
                yield return (name, _layouts.Items(layout).SelectMany(i => ShapeMiddles(site, i)).ToList());
    }

    /// <summary>
    /// The middle of each collision shape of a layout object placed in the site (x and z of its box's middle, y of its base); none for an object
    /// paths ignore, nor for passable parts.
    /// </summary>
    IEnumerable<Vector3> ShapeMiddles(InteriorSite site, LayoutItem item)
    {
        if ((PathMode)item.Building.GetInt("path mode", (int)PathMode.Obstacle) == PathMode.Ignore) yield break;
        var (at, rotation) = BuildingLayouts.Place(site.Position, site.Placement.Rotation, item);
        var node = NodeMatrix(item.Building, at, rotation);
        foreach (var mesh in WorldObjectLayout.Building(_db, item.Building, item.InstanceId, at, rotation, new BuildingState(false)))
        {
            if (mesh.CollisionPath(false) is not { Length: > 0 } path || _collision.Get(path) is not { } prepared || mesh.Source.GetBool("passable"))
                continue;
            foreach (var shape in prepared.Shapes)
            {
                var pts = shape.Vertices.Select(v => Vector3.Transform(v, node)).ToArray();
                yield return new Vector3((pts.Min(p => p.X) + pts.Max(p => p.X)) / 2, pts.Min(p => p.Y), (pts.Min(p => p.Z) + pts.Max(p => p.Z)) / 2);
            }
        }
    }

    /// <summary>
    /// The objects of a building's layouts placed in the world (docs/formats/zones.md, "Building layouts"): the signs and stalls of its exterior
    /// layout and the furniture of its interior layout, as the renderer lays them out. None for a destroyed building, whose layouts are not drawn
    /// either; no furniture for a bought town house (<see cref="BuildingPlacement.WithoutInterior"/>).
    /// </summary>
    IEnumerable<(LayoutItem Item, Vector3 Position, Quaternion Rotation)> LayoutObjects(BuildingPlacement b, GameRecord record, Vector3 position,
            bool destroyed)
    {
        if (destroyed || StateOf(b) is not { } state) yield break;
        foreach (bool exterior in (bool[])[true, false])
        {
            if (!exterior && b.WithoutInterior) continue;
            string? name = !exterior && InteriorLayoutOverrides.TryGetValue(b.Key, out var chosen) ? chosen : b.LayoutName(state, exterior);
            if (name is not { Length: > 0 } || _layouts.Find(record, name, exterior) is not { } layout) continue;
            foreach (var item in _layouts.Items(layout, b))
            {
                var (at, rotation) = BuildingLayouts.Place(position, b.Rotation, item);
                yield return (item, at, rotation);
            }
        }
    }

    /// <summary>
    /// Shape groups of a building's upper-floor contents: stairs on floor 2 (17), floor-3 stairs (18) and furniture on floors 1..3 (20..22).
    /// </summary>
    public const uint UpperContentsMask = 0x760000;

    /// <param name="floor">For a layout object: the floor it stands on (its state's <c>floornum</c>), the object floor of
    /// <see cref="CollisionGroup"/>.</param>
    /// <param name="open">
    /// Exterior gather: the placed building (for a layout object, its building) has no real interior (<see cref="InteriorOf"/>), so every shape of a
    /// WALKABLE building is walkable, not only its floor-0 parts and furniture (docs/game/pathfinding.md, "Generator", building shapes; Observed:
    /// Heft's Shield Bridge, an `is stairs` part, was an obstacle, issue #141).
    /// </param>
    /// <param name="upper">Exterior gather: its interior is blank and it is no wall or gate, so its upper-floor contents
    /// (<see cref="UpperContentsMask"/>) are gathered too.</param>
    void AddBuilding(ZoneGeometry g, GameRecord building, string placementId, Vector3 position, Quaternion rotation, bool destroyed,
            InteriorContext? interior = null, int? floor = null, bool open = false, bool upper = false)
    {
        var node = NodeMatrix(building, position, rotation);

        // The `interior` list is part of the physical building as drawn (interior stairs: Storm House, docs/game/pathfinding.md "Interiors").
        var placed = WorldObjectLayout.Building(_db, building, placementId, position, rotation,
                new BuildingState(destroyed) { WithInterior = !destroyed });
        var doors = building.GetReferences("doors").Select(r => r.TargetStringId).ToHashSet();
        foreach (var mesh in placed)
        {
            var part = mesh.Source;
            string path = mesh.CollisionPath(destroyed);
            if (path.Length == 0) continue;
            // Every part of a building placed from a `doors` list is a door, flagged or not (Observed: the level 4 and 5 gates' door parts lack `is
            // door`).
            bool isDoor = part.GetBool("is door") || mesh.Owner.GetBool("is door") || doors.Contains(mesh.Owner.StringId);
            AddPart(g, mesh.Owner, part, path, node, isDoor, interiorMask: false, instanceId: placementId, interior, floor, open, upper);
        }
        // The interior mask part is created apart from the parts list; its collision is the indoor hull. Only a shell carves with its hull (wall
        // gates such as the Hub's gates and Heft's Ancient Lab Ramp have a mask over a passage, issue #140).
        if (interior is null && IsShellWithInterior(building))
            foreach (var r in building.GetReferences("interior mask"))
                if (_db.Find(r.TargetStringId) is { Type: FcsRecordType.BuildingPart } mask
                        && mask.GetPath("xml collision") is { Length: > 0 } maskPath)
                    AddPart(g, building, mask, maskPath, node, isDoor: false, interiorMask: true, instanceId: placementId);
    }

    /// <summary>
    /// The navmesh collision group of a building part (<see cref="BuildingShape.CollisionGroup"/>; <paramref name="mode"/> is the owner's
    /// <c>path mode</c>).
    /// </summary>
    static int CollisionGroup(GameRecord owner, GameRecord part, PathMode mode, int objectFloor) =>
        BuildingShape.CollisionGroup(part, mode == PathMode.Ignore, owner.GetBool("is exterior furniture") || owner.GetBool("is interior furniture"),
            objectFloor);

    /// <summary>
    /// Adds one part's collision: an interior's shapes through the interior rules, an interior mask's as carvers, a door's as door painters with door
    /// seeds, other groups when the included mask (and, for <paramref name="upper"/>, the upper contents mask) has them, walkable by the owner's path
    /// mode, group and <paramref name="open"/>; floor-0/1 shapes are recorded in <see cref="ZoneGeometry.FloorRanges"/>.
    /// </summary>
    void AddPart(ZoneGeometry g, GameRecord owner, GameRecord part, string path, Matrix4x4 node, bool isDoor, bool interiorMask, string instanceId,
            InteriorContext? interior = null, int? floorOverride = null, bool open = false, bool upper = false)
    {
        var prepared = _collision.Get(path);
        if (prepared is null) return;
        g.Stats.PartsWithCollision++;
        var mode = (PathMode)owner.GetInt("path mode", (int)PathMode.Obstacle);
        int group = isDoor ? 5 : interiorMask ? 13 : CollisionGroup(owner, part, mode, floorOverride ?? 0);

        if (isDoor && interior is { Own: true }) AddDoorSide(g, owner, prepared.Door, node, instanceId);

        int firstTriangle = g.TriangleCount, firstSolid = g.Solids.Count, firstMeshSolid = g.MeshSolids.Count;
        foreach (var shape in prepared.Shapes)
        {
            if (interior is not null)
            {
                AddInteriorShape(g, owner, group, mode, shape, node, instanceId, interior);
                continue;
            }
            if (group == 13)
            {
                // Hull of an interior mask on a building that has one (the original: SHELL_WITH_INTERIOR buildings): cut the exterior mesh.
                AddVolume(g.Carvers, shape, node, g.Stats, carver: true);
                continue;
            }
            if (group == 5)
            {
                int before = g.Painters.Count;
                AddVolume(g.Painters, shape, node, g.Stats, carver: false);
                if (g.Painters.Count > before) g.Painters[^1].Owner = instanceId;
                AddDoorSeeds(g, owner, shape, node);
                continue;
            }
            if (((IncludedGroupMask | (upper ? UpperContentsMask : 0)) & (1u << group)) == 0) continue;
            g.Stats.Shapes++;
            bool walkable = mode == PathMode.Walkable && group != 27 && (open || group == 9 || group == 19);
            int shapeFirst = g.TriangleCount;
            AddShape(g, shape, node, walkable ? BuildingSlopeDegrees : 0, carve: CarveConvexObstacles && !walkable, meshSolid: open && walkable);
            if (group is 9 or 10 && g.TriangleCount > shapeFirst) g.FloorRanges.Add((shapeFirst, g.TriangleCount));
            if (group == 9 && interior is null && g.TriangleCount > shapeFirst) g.Floor0Ranges.Add((shapeFirst, g.TriangleCount));
            if (group is 9 or 19 && g.TriangleCount > shapeFirst) g.GroundCoverRanges.Add((shapeFirst, g.TriangleCount));
        }
        if (g.TrackParts && g.TriangleCount > firstTriangle)
            g.PartRanges.Add((owner.Name, part.Name, path, firstTriangle, g.TriangleCount));
        for (int i = firstSolid; i < g.Solids.Count; i++)
            g.Solids[i].Owner = $"{instanceId} {owner.Name} / {part.Name} (group {group}, mode {(int)mode})";
        for (int i = firstMeshSolid; i < g.MeshSolids.Count; i++)
            g.MeshSolids[i].Owner = $"{instanceId} {owner.Name} / {part.Name} (group {group}, mode {(int)mode})";
    }
    // ---- shape placement ----

    /// <summary>
    /// A door painter reaches this far below its hull and is grown by <see cref="DoorPainterGrow"/> on each side (engine choice).
    /// </summary>
    const float DoorPainterDrop = 10, DoorPainterGrow = 3;

    /// <summary>
    /// How far below its hull an interior mask carver reaches (engine choice): the hull starts at the floor, and the ground 14..26 under a raised
    /// floor would otherwise stay as a crawlspace joined to the street (Observed: Blister Hill, residents walked under Old Storm Houses and
    /// Stephouses). The original's tiles have no polygon under these houses.
    /// </summary>
    const float CarverDrop = 60;

    /// <summary>
    /// The least downward Y of a convex mask shape's plane's unit normal for it to count as part of the underside: a vertical wall's plane gives no
    /// height over the plan.
    /// </summary>
    const float UndersideMinY = 1e-4f;

    /// <summary>
    /// Places a prepared shape. <paramref name="walkableSlope"/> 0: a cutting obstacle (all its triangles are <see cref="NavArea.Null"/>); otherwise
    /// a triangle is walkable up to that slope. <paramref name="carve"/>: a convex obstacle also removes the floor inside its volume
    /// (<see cref="NavSolid"/>). A capsule gives its open tube only, never a solid.
    /// </summary>
    /// <param name="meshSolid">A triangle mesh that encloses a volume (a map feature's rock, walkable foliage, an open walkable building such as a
    /// raised ramp or gate) also removes the floor inside it (<see cref="NavMeshSolid"/>).</param>
    void AddShape(ZoneGeometry g, PreparedShape shape, Matrix4x4 node, float walkableSlope, bool carve, bool meshSolid = false)
    {
        var pts = new Vector3[shape.Vertices.Length];
        for (int i = 0; i < pts.Length; i++) pts[i] = Vector3.Transform(shape.Vertices[i], node);

        // The original's generator takes a capsule as an open tube, no end fans and no solid: the ground inside it stays where the tube lies 18 or
        // more over it and joins the outside under an open end (docs/game/pathfinding.md, "Map features", #2769).
        if (shape.Kind == CollisionShapeKind.Capsule)
        {
            int[] tube = shape.Indices[..CollisionTriangulator.CapsuleTubeIndices];
            AddPlaced(g, pts, tube, convex: false, walkableSlope, carve: false, meshSolid: false);
            return;
        }

        AddPlaced(g, pts, shape.Indices, shape.IsConvex, walkableSlope, carve, meshSolid);
    }

    /// <summary>
    /// Adds a shape placed in the world (<paramref name="pts"/>, <paramref name="idx"/>) as <see cref="AddShape"/> does, when it reaches the zone
    /// box grown by the margin.
    /// </summary>
    void AddPlaced(ZoneGeometry g, Vector3[] pts, int[] idx, bool convex, float walkableSlope, bool carve, bool meshSolid)
    {
        var lo = new Vector3(float.MaxValue);
        var hi = new Vector3(float.MinValue);
        foreach (var p in pts)
        {
            lo = Vector3.Min(lo, p);
            hi = Vector3.Max(hi, p);
        }
        if (hi.X < g.ZoneMin.X - g.Margin || lo.X > g.ZoneMax.X + g.Margin || hi.Z < g.ZoneMin.Y - g.Margin || lo.Z > g.ZoneMax.Y + g.Margin)
            return;
        EmitTriangles(g, pts, idx, walkableSlope);
        // A convex obstacle is a solid too, not a prism over its footprint: a prism cut the ground under a leaning shape whose volume is in the air
        // (docs/game/pathfinding.md, "Solids"; Observed: Shark's Giant_BigWood, a tilted 2,000-unit box over a hemp farm, issue #155).
        if ((walkableSlope > 0 || carve) && convex && Solid(pts, idx, lo, hi) is { } solid)
        {
            g.Solids.Add(solid);
            g.Stats.Solids++;
        }
        if (meshSolid && !convex && MeshSolid(pts, idx, lo, hi, walkableSlope) is { } mesh)
        {
            g.MeshSolids.Add(mesh);
            g.Stats.Solids++;
        }
    }

    /// <summary>
    /// The planes of a closed convex shape (its triangles' planes, turned away from its centre, duplicates merged); null for a flat one.
    /// </summary>
    static NavSolid? Solid(Vector3[] pts, int[] idx, Vector3 lo, Vector3 hi)
    {
        var centre = Vector3.Zero;
        foreach (var p in pts) centre += p;
        centre /= pts.Length;
        var planes = new List<Vector4>();
        for (int t = 0; t < idx.Length; t += 3)
        {
            var a = pts[idx[t]];
            var n = Vector3.Cross(pts[idx[t + 1]] - a, pts[idx[t + 2]] - a);
            float len = n.Length();
            if (len < 1e-6f) continue;
            n /= len;
            float d = -Vector3.Dot(n, a);
            if (Vector3.Dot(n, centre) + d > 0)
            {
                n = -n;
                d = -d;
            }

            if (Vector3.Dot(n, centre) + d > -0.5f) return null; // the centre on a face: no volume to speak of
            bool known = false;
            foreach (var q in planes)
                if (Vector3.Dot(n, new Vector3(q.X, q.Y, q.Z)) > 0.9999f && MathF.Abs(d - q.W) < 0.1f)
                {
                    known = true;
                    break;
                }
            if (!known) planes.Add(new Vector4(n, d));
        }
        return planes.Count < 4 ? null : new NavSolid([.. planes], new Vector2(lo.X, lo.Z), new Vector2(hi.X, hi.Z));
    }

    /// <summary>
    /// Adds a shape's points and triangles: a triangle is walkable ground up to <paramref name="walkableSlope"/> degrees (0: all cutting), counted in
    /// the stats by kind.
    /// </summary>
    void EmitTriangles(ZoneGeometry g, Vector3[] pts, int[] idx, float walkableSlope)
    {
        int baseIndex = g.Vertices.Count / 3;
        foreach (var p in pts) g.AddVertex(p);
        float cos = StrictMathF.Cos(walkableSlope * MathF.PI / 180);
        for (int t = 0; t < idx.Length; t += 3)
        {
            var a = pts[idx[t]];
            var n = Vector3.Cross(pts[idx[t + 1]] - a, pts[idx[t + 2]] - a);
            float len = n.Length();
            byte area = NavArea.Null;
            if (walkableSlope > 0 && len > 1e-9f && n.Y / len >= cos) area = NavArea.Ground;
            if (area == NavArea.Null) g.Stats.CuttingTriangles++;
            else g.Stats.WalkableTriangles++;
            g.AddTriangle(baseIndex + idx[t], baseIndex + idx[t + 1], baseIndex + idx[t + 2], area);
        }
    }

    /// <summary>
    /// Adds a shape's footprint prism to <paramref name="target"/>: a carver reaches <see cref="CarverDrop"/> below it, a door painter
    /// <see cref="DoorPainterDrop"/> below and grown by <see cref="DoorPainterGrow"/>.
    /// </summary>
    void AddVolume(List<NavVolume> target, PreparedShape shape, Matrix4x4 node, GatherStats stats, bool carver)
    {
        var pts = new Vector3[shape.Vertices.Length];
        float yMin = float.MaxValue, yMax = float.MinValue;
        for (int i = 0; i < pts.Length; i++)
        {
            pts[i] = Vector3.Transform(shape.Vertices[i], node);
            yMin = Math.Min(yMin, pts[i].Y);
            yMax = Math.Max(yMax, pts[i].Y);
        }
        // A door painter needs some thickness to catch cells; a door's hull is only a few units deep (engine choice).
        var volume = NavGeometry.Footprint(pts, yMin - (carver ? CarverDrop : DoorPainterDrop), yMax, carver ? 0 : DoorPainterGrow);
        if (carver) volume.Cut = HullCut(pts, shape);
        target.Add(volume);

        if (carver) stats.Carvers++;
        else stats.Painters++;
    }

    /// <summary>
    /// The cut between the exterior and the interior under a convex interior mask shape placed at <paramref name="pts"/>: its underside lowered by
    /// <see cref="CarverDrop"/> (<see cref="NavHullCut"/>); null for a shape that is not convex, which is cut straight down.
    /// </summary>
    static NavHullCut? HullCut(Vector3[] pts, PreparedShape shape)
    {
        if (!shape.IsConvex || pts.Length < 4) return null;

        var lo = new Vector3(float.MaxValue);
        var hi = new Vector3(float.MinValue);
        foreach (var p in pts)
        {
            lo = Vector3.Min(lo, p);
            hi = Vector3.Max(hi, p);
        }
        if (Solid(pts, shape.Indices, lo, hi) is not { } solid) return null;

        // A wall leaning a hair outward gives heights far off the shape near its foot; Bottom and Top bound them.
        var undersides = solid.Planes.Where(p => p.Y < -UndersideMinY).ToArray();
        return undersides.Length == 0 ? null : new NavHullCut(undersides, lo.Y, hi.Y, CarverDrop);
    }
}

/// <summary>
/// The buildings' collision for ragdolls and the weather's shelter ray (<see cref="RagdollTriangles"/>, <see cref="RoofTriangles"/>), gathered per
/// zone apart from the navmesh build.
/// </summary>
internal sealed partial class ZoneGeometryGatherer
{
    /// <summary>
    /// The collision triangles of the buildings placed in <paramref name="zone"/> (each placement once, in its own zone; its triangles may reach
    /// past the zone) that ragdolls land on and hit (docs/game/ragdolls.md "Collision groups"): walls and floors, stairs, furniture and roofs; not
    /// doors, interior masks, passable parts or exterior map features (<see cref="FeatureTriangles"/>). Three points per triangle, world space.
    /// </summary>
    public void RagdollTriangles(ZoneCoordinate zone, List<Vector3> output) => BuildingTriangles(zone, output, roofs: false);

    /// <summary>
    /// The collision triangles of collision groups 23..26 of the buildings with <c>is shelter</c>, what stops the weather's shelter ray
    /// (<c>FUN_1405cf790</c>, include mask 0x7800000, <b>Verified</b>): their passable parts, and every part of one that paths ignore (no doors).
    /// Three points per triangle, world space.
    /// </summary>
    public void RoofTriangles(ZoneCoordinate zone, List<Vector3> output) => BuildingTriangles(zone, output, roofs: true);

    /// <summary>
    /// The triangles of the zone's map features (<c>features.dat</c>, collision group 14: rocks, cliffs, statues, bridges) in world space, three
    /// points per triangle. Kept apart from <see cref="RagdollTriangles"/> so indoor ragdolls (group 4, docs/game/ragdolls.md "Collision groups")
    /// can skip them as the original's PhysX scene does.
    /// </summary>
    public void FeatureTriangles(ZoneCoordinate zone, List<Vector3> output) => AddRagdollFeatures(zone, output);

    /// <summary>
    /// The triangles of the buildings placed in <paramref name="zone"/> and their layout objects (the shelters' roof groups with
    /// <paramref name="roofs"/>, else every building's other parts, without map features).
    /// </summary>
    void BuildingTriangles(ZoneCoordinate zone, List<Vector3> output, bool roofs)
    {
        TakeTerrain();
        var (ox, oz) = WorldLayout.ZoneOrigin(zone);
        var min = new Vector2((float)ox, (float)oz);
        foreach (var (b, record, position, destroyed) in NearBuildings(zone, min, min + new Vector2(WorldLayout.ZoneSize), 0))
        {
            if (b.Zone != zone) continue;
            if (!roofs || IsShelter(record)) AddRagdollBuilding(record, b.Key, position, b.Rotation, destroyed, output, roofs);
            foreach (var (item, at, rotation) in LayoutObjects(b, record, position, destroyed))
            {
                if (!roofs || IsShelter(item.Building))
                    AddRagdollBuilding(item.Building, $"{b.Key}/{item.InstanceId}", at, rotation, false, output, roofs);
            }
        }
    }

    /// <summary>
    /// Whether the building keeps acid rain off whoever stands under it (<c>is shelter</c>).
    /// </summary>
    static bool IsShelter(GameRecord building) => building.GetBool("is shelter");

    /// <summary>
    /// The <see cref="RagdollTriangles"/> of one building (its layout objects, buildings of their own, left out): of the placements within reach of
    /// <paramref name="near"/> whose key or instance id is <paramref name="id"/>, the nearest. False for none.
    /// </summary>
    public bool OwnRagdollTriangles(string id, Vector3 near, List<Vector3> output)
    {
        TakeTerrain();
        var zone = WorldLayout.ZoneOf(near.X, near.Z);
        var (ox, oz) = WorldLayout.ZoneOrigin(zone);
        var min = new Vector2((float)ox, (float)oz);
        ResolvedBuilding? best = null;
        foreach (var found in NearBuildings(zone, min, min + new Vector2(WorldLayout.ZoneSize), 0))
        {
            if (found.Placement.Key != id && found.Placement.InstanceId != id) continue;
            if (best is null || Vector3.DistanceSquared(found.Position, near) < Vector3.DistanceSquared(best.Value.Position, near)) best = found;
        }

        if (best is not { } own) return false;

        AddRagdollBuilding(own.Record, own.Placement.Key, own.Position, own.Placement.Rotation, own.Destroyed, output, roofs: false);
        return true;
    }

    /// <summary>
    /// Adds one building's collision triangles: its passable parts and all of a building paths ignore with <paramref name="roofs"/>, the other parts
    /// without; never doors.
    /// </summary>
    void AddRagdollBuilding(GameRecord building, string placementId, Vector3 position, Quaternion rotation, bool destroyed, List<Vector3> output,
            bool roofs)
    {
        var node = NodeMatrix(building, position, rotation);
        var doors = building.GetReferences("doors").Select(r => r.TargetStringId).ToHashSet();

        // With the `interior` list, as the navmesh takes it (AddBuilding): inner stairs, and the upper floors of the Watchtower, the Snailhouse and
        // the outposts. Without it a body upstairs fell to the ground floor and a bolt or a line of sight passed the floors between (#608).
        var state = new BuildingState(destroyed) { WithInterior = !destroyed };
        foreach (var mesh in WorldObjectLayout.Building(_db, building, placementId, position, rotation, state))
        {
            var part = mesh.Source;
            string path = mesh.CollisionPath(destroyed);
            if (path.Length == 0 || part.GetBool("is door") || mesh.Owner.GetBool("is door") || doors.Contains(mesh.Owner.StringId))
                continue;
            // Groups 23..26: a building that is ignored by paths, or a passable part (ragdolls do not collide with them).
            bool passable = (PathMode)mesh.Owner.GetInt("path mode", (int)PathMode.Obstacle) == PathMode.Ignore || part.GetBool("passable");
            if (passable != roofs) continue;
            if (_collision.Get(path) is not { } prepared) continue;
            foreach (var shape in prepared.Shapes)
                foreach (int i in shape.Indices) output.Add(Vector3.Transform(shape.Vertices[i], node));
        }
    }
}