using System.Numerics;
using Meitou.Data.Ogre;
using Meitou.Data.World;
using Meitou.Game.Effects;
using Meitou.Simulation;
using Meitou.Simulation.Items;

namespace Meitou.Game.Host.WorldSync;

/// <summary>
/// Loose items on the ground (docs/simulation.md "Ground items"): the snapshot's <see cref="WorldSnapshot.GroundItems"/> are diffed by id whenever
/// <see cref="WorldSnapshot.GroundItemsRevision"/> changes, each one a runtime placement of the world objects (its record's mesh,
/// <c>WorldObjectLayout.Item</c>).
/// </summary>
sealed class GroundItemSync(GameHost host)
{
    #region Shown items

    /// <summary>
    /// The snapshot's <see cref="WorldSnapshot.GroundItemsRevision"/> last diffed; -1 diffs the next snapshot.
    /// </summary>
    long _groundRevision = -1;
    /// <summary>
    /// The ids of the ground items shown (as placements, falling or limbs at rest).
    /// </summary>
    readonly HashSet<int> _shownGround = [];
    /// <summary>
    /// Where each shown ground item is drawn (a falling limb: where it comes to rest), for <see cref="GroundShape"/>.
    /// </summary>
    readonly Dictionary<int, (Vector3 At, Quaternion Rotation, string Key)> _groundPoses = [];
    /// <summary>
    /// Where the simulation had each shown ground item when last shown, and its rotation when first shown: one moved since
    /// (<see cref="GroundItems.Move(int, Vector3, Quaternion)"/>) is shown again there, laid as at first and turned as it was turned since.
    /// </summary>
    readonly Dictionary<int, (Vector3 Position, Quaternion Rotation, Quaternion First)> _groundAt = [];
    /// <summary>
    /// The ids in the snapshot being diffed (reused).
    /// </summary>
    readonly HashSet<int> _current = [];
    /// <summary>
    /// The shown ids gone from the snapshot being diffed (reused).
    /// </summary>
    readonly List<int> _gone = [];

    /// <summary>
    /// Headless placement changes in snapshot order. Outside the diff a landing is applied immediately.
    /// </summary>
    readonly List<(string Key, BuildingPlacement? Placement)> _changes = [];

    /// <summary>
    /// Whether the current diff can batch placements.
    /// </summary>
    bool _batch;

    /// <summary>
    /// A ground item's runtime placement key: the renderer's ground prefix and its id.
    /// </summary>
    internal static string GroundId(int id) =>
        Rendering.Objects.WorldObjectRenderer.GroundKeyPrefix + id.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Hides ground item <paramref name="id"/> using its already-cached pose key when present to avoid per-frame string allocations.
    /// </summary>
    internal void HideGroundKey(int id) => HiddenGroundKeys.Add(_groundPoses.TryGetValue(id, out var pose) ? pose.Key : GroundId(id));

    /// <summary>
    /// Once a frame with <see cref="BuildingSync.UpdateBuildings"/>, after a new world's runtime placements were cleared.
    /// </summary>
    internal void UpdateGroundItems(WorldSnapshot snapshot)
    {
        host.Session.GroundItemLimit = host.Config.GroundItemLimit;   // the setting, applied at the next drop
        if (snapshot.GroundItemsRevision == _groundRevision) return;
        _groundRevision = snapshot.GroundItemsRevision;
        var headless = host.ObjectSpace as Rendering.Objects.HeadlessObjects;
        _batch = headless is not null;
        try
        {
            Diff(snapshot.GroundItems);
            headless?.UpdateGround(_changes);
        }
        finally
        {
            _changes.Clear();
            _batch = false;
        }
    }

    /// <summary>
    /// Remove missing items before laying additions and moves.
    /// </summary>
    void Diff(IReadOnlyList<GroundItemSnapshot> items)
    {
        _current.Clear();
        for (int i = 0; i < items.Count; i++) _current.Add(items[i].Id);
        _gone.Clear();
        foreach (int id in _shownGround)
        {
            if (!_current.Contains(id)) _gone.Add(id);
        }

        for (int i = 0; i < _gone.Count; i++)
        {
            int id = _gone[i];
            RemoveGround(id);
            _shownGround.Remove(id);
            host.Debris.Falls.RemoveAll(f => f.Ground.Id == id);
            host.Debris.RestLimbs.Remove(id);
            _groundPoses.Remove(id);
            HiddenGround.Remove(id);
            HiddenGroundKeys.Remove(GroundId(id));
            _groundFloors.Remove(id);
            _groundAt.Remove(id);
        }

        for (int i = 0; i < items.Count; i++)
        {
            var g = items[i];
            if (!_shownGround.Add(g.Id))
            {
                if (_groundAt.TryGetValue(g.Id, out var was) && (was.Position != g.Position || was.Rotation != g.Rotation))
                    ShowMoved(g, was.First);
                continue;
            }

            _groundAt[g.Id] = (g.Position, g.Rotation, g.Rotation);
            Show(g, null);
        }
    }

    /// <summary>
    /// A ground item moved by the simulation, shown again where it lies now (a falling limb landed there at once). A dropped item moved on terrain
    /// with a yaw-only turn is laid afresh at its new yaw so it stays flush with the slope; one with a 3D turn or off terrain is laid from its first
    /// rotation and turned by the delta since (<paramref name="first"/>).
    /// </summary>
    void ShowMoved(GroundItemSnapshot g, Quaternion first)
    {
        _groundAt[g.Id] = (g.Position, g.Rotation, first);
        RemoveGround(g.Id);
        if (host.Debris.Falls.Count > 0) host.Debris.Falls.RemoveAll(f => f.Ground.Id == g.Id);
        host.Debris.RestLimbs.Remove(g.Id);
        if (!g.Dropped)
        {
            Show(g with { Fall = null }, null);
            return;
        }

        var delta = Quaternion.Normalize(g.Rotation * Quaternion.Conjugate(first));
        bool onTerrain = MathF.Abs(host.ActiveGround(g.Position.X, g.Position.Z) - g.Position.Y) < 3;
        bool yawOnly = MathF.Abs(delta.X) < 1e-4f && MathF.Abs(delta.Z) < 1e-4f;
        if (onTerrain && yawOnly)
        {
            Show(g with { Fall = null }, null);
            return;
        }

        Show(g with { Fall = null, Rotation = first }, delta);
    }

    /// <summary>
    /// A ground item shown: laid down (a dropped one) at its place, then turned by <paramref name="turn"/> (null: not), as a placement, a falling
    /// limb or a limb at rest.
    /// </summary>
    void Show(GroundItemSnapshot g, Quaternion? turn)
    {
        var (rotation, y) = !g.Dropped ? (g.Rotation, g.Position.Y)
            : host.Debris.LimbLookOf(g.Record) is not null ? LaidFlat(g)
            : PlacedPose(g);
        if (turn is { } by) rotation = Quaternion.Normalize(by * rotation);
        _groundPoses[g.Id] = (new Vector3(g.Position.X, y, g.Position.Z), rotation, GroundId(g.Id));
        if (host.Debris.LimbLookOf(g.Record) is not null)
        {
            // A severed limb is drawn by the debris renderer (its SeveredLimb look: skin tone and blood), falling and at rest.
            if (g.Fall is { } cut && StartFall(g, cut, rotation, y)) return;

            host.Debris.RestLimb(g, rotation, y);
            return;
        }

        if (g.Fall is { } stump && StartFall(g, stump, rotation, y)) return;   // shown once it has landed (UpdateFalls)

        ShowGround(g, rotation, y);
    }

    /// <summary>
    /// Where a ground item is drawn (a falling limb: where it comes to rest), for the save (<c>SaveCaptureOptions.GroundPoses</c>); null when it is
    /// not shown.
    /// </summary>
    internal (Vector3 Position, Quaternion Rotation)? DrawnPose(int id) =>
        _groundPoses.TryGetValue(id, out var pose) ? (pose.At, pose.Rotation) : null;

    /// <summary>
    /// The placement of a ground item: its record's mesh at its place, turned by <paramref name="rotation"/> and set at height <paramref name="y"/>.
    /// </summary>
    internal void ShowGround(GroundItemSnapshot g, Quaternion rotation, float y)
    {
        string key = GroundId(g.Id);
        var placement = new BuildingPlacement(WorldLayout.ZoneOf(g.Position.X, g.Position.Z), key, g.Record, g.Position, rotation, null, y)
        {
            Key = key,
            ItemMaterial = g.Material,
        };

        if (_batch) _changes.Add((key, placement));
        else host.ObjectSpace?.AddRuntime(placement);
    }

    /// <summary>
    /// Drop an item's old placement, preserving the order of removals and additions.
    /// </summary>
    void RemoveGround(int id)
    {
        string key = GroundId(id);
        if (_batch) _changes.Add((key, null));
        else host.ObjectSpace?.RemoveRuntime(key);
    }

    /// <summary>
    /// Drops every shown ground item, falling limb, limb at rest and pose (a new world) and diffs the next snapshot afresh.
    /// </summary>
    internal void ForgetGroundItems()
    {
        _shownGround.Clear();
        host.Debris.Falls.Clear();
        host.Debris.RestLimbs.Clear();
        _groundPoses.Clear();
        HiddenGround.Clear();
        HiddenGroundKeys.Clear();
        _groundFloors.Clear();
        _groundAt.Clear();
        _groundRevision = -1;
    }

    #endregion

    #region Laying down

    /// <summary>
    /// Each record's item mesh bounds, by record id (<see cref="BoundsOf"/>); null for one without.
    /// </summary>
    readonly Dictionary<string, OgreBounds?> _groundBounds = [];

    /// <summary>
    /// The bounds of a record's item mesh (its ground mesh, else its mesh), read once; null when it has none.
    /// </summary>
    OgreBounds? BoundsOf(string record)
    {
        if (_groundBounds.TryGetValue(record, out var bounds)) return bounds;
        bounds = null;
        if (host.Scene.Database?.Find(record) is { } item && host.Assets.Find(WorldObjectLayout.ItemMesh(item)) is { } file)
        {
            try
            {
                bounds = OgreMeshReader.TryReadBounds(file, out var b) ? b : OgreMeshReader.ReadFile(file).Bounds;
            }
            catch (Exception e) when (e is IOException or OgreFormatException)
            {
            }
        }
        return _groundBounds[record] = bounds;
    }

    /// <summary>
    /// A dropped item as the original places it (docs/game/carry-loot.md "Dropped item placement", <b>Verified</b>,
    /// <c>Item::createItemEntityCallback</c> <c>FUN_1407626e0</c>): the pose is set when the item's entity is made, by its record's type, and the
    /// item is a static body there. A WEAPON is planted: turned about its own Z axis by 0.9 to 1.1 half turns (the mesh's +Y, blade end, points
    /// down, up to 18 degrees off vertical) and then by a random yaw, its origin raised by 0.5 to 0.7 of the mesh's Y extent, so the blade end is
    /// stuck in the ground; the slope does not enter. ARMOUR and CONTAINER lie on the mesh's Z axis (quarter turn about -X), turned to the ground
    /// normal, raised by half the Z extent; any other type (meshes are modelled on their base) is only turned to the ground normal, at the ground.
    /// Engine choice: the random draws come from the item's id, the ground normal from the heights round the drop point, and the yaw of a weapon is
    /// the one the simulation rolled for the drop.
    /// </summary>
    (Quaternion Rotation, float Y) PlacedPose(GroundItemSnapshot g)
    {
        var at = g.Position;
        bool onTerrain = MathF.Abs(host.ActiveGround(at.X, at.Z) - at.Y) < 3;
        float Ground(float x, float z) => onTerrain ? host.ActiveGround(x, z) : at.Y;
        float floor = Ground(at.X, at.Z);
        var type = host.Scene.Database?.Find(g.Record)?.Type;
        var size = BoundsOf(g.Record) is { } box ? box.Max - box.Min : new Vector3(0, 1, 0);
        if (type == Meitou.Data.Fcs.FcsRecordType.Weapon)
        {
            var (a, b) = (Unit(g.Id, 1), Unit(g.Id, 2));
            var tilt = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI * (0.9f + 0.2f * a));
            var yaw = new Quaternion(0, g.Rotation.Y, 0, g.Rotation.W);
            return (Quaternion.Normalize(Quaternion.Concatenate(tilt, yaw)), floor + (0.5f + 0.2f * b) * size.Y);
        }

        const float reach = 1;
        var slope = Vector3.Normalize(new Vector3(Ground(at.X - reach, at.Z) - Ground(at.X + reach, at.Z), 2 * reach,
            Ground(at.X, at.Z - reach) - Ground(at.X, at.Z + reach)));
        float tiltAngle = MathF.Acos(Math.Clamp(slope.Y, -1, 1));
        var toNormal = tiltAngle > 1e-3f
            ? Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(Vector3.UnitY, slope)), tiltAngle)
            : Quaternion.Identity;
        if (type is Meitou.Data.Fcs.FcsRecordType.Armour or Meitou.Data.Fcs.FcsRecordType.Container)
        {
            var lying = Quaternion.Concatenate(Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 2), toNormal);
            return (Quaternion.Normalize(lying), floor + size.Z * 0.5f);
        }

        return (toNormal, floor);
    }

    /// <summary>
    /// A repeatable number in [0, 1) from an item's id and a stream number.
    /// </summary>
    static float Unit(int id, int stream)
    {
        uint h = (uint)id * 0x9E3779B1u + (uint)stream * 0x85EBCA6Bu;
        h ^= h >> 16;
        h *= 0x7FEB352Du;
        h ^= h >> 15;
        h *= 0x846CA68Bu;
        h ^= h >> 16;
        return (h >> 8) / (float)(1 << 24);
    }

    /// <summary>
    /// A severed limb as it would come to rest (engine choice; the original lets a physics body settle it): its mesh's thinnest bounds axis turned
    /// upright, then its yaw, then tilted to the slope of the terrain under it, and set down so that no point of its bounds is below the ground at
    /// that point. A weapon (modelled along +Y) lies on the flat of its blade; a limb on a slope lies along it instead of hanging by its downhill
    /// end. Where the simulation's ground is not the terrain (a floor of a building) the ground is flat at the drop point.
    /// </summary>
    (Quaternion Rotation, float Y) LaidFlat(GroundItemSnapshot g)
    {
        var yaw = new Quaternion(0, g.Rotation.Y, 0, g.Rotation.W);
        if (BoundsOf(g.Record) is not { } box) return (yaw, g.Position.Y + 0.5f);
        var size = box.Max - box.Min;
        var flat = size.X <= size.Y && size.X <= size.Z ? Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2)   // X up
            : size.Z < size.Y ? Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 2)                           // Z up
            : Quaternion.Identity;
        var rotation = Quaternion.Normalize(Quaternion.Concatenate(flat, yaw));
        var at = g.Position;
        // The terrain only where the drop point lies on it (a building's floor is flat for this).
        bool onTerrain = MathF.Abs(host.ActiveGround(at.X, at.Z) - at.Y) < 3;
        float Ground(float x, float z) => onTerrain ? host.ActiveGround(x, z) : at.Y;
        float reach = MathF.Max(MathF.Max(size.X, size.Z) * 0.5f, 1);
        var slope = Vector3.Normalize(new Vector3(Ground(at.X - reach, at.Z) - Ground(at.X + reach, at.Z), 2 * reach,
            Ground(at.X, at.Z - reach) - Ground(at.X, at.Z + reach)));
        float tilt = MathF.Acos(Math.Clamp(slope.Y, -1, 1));
        if (tilt > 1e-3f)
            rotation = Quaternion.Normalize(Quaternion.Concatenate(rotation,
                Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(Vector3.UnitY, slope)), tilt)));
        // Every point of a lattice over its bounds must be at or above the ground below it (a limb on a crest touches the crest, not only the dips
        // round it).
        float y = float.MinValue;
        for (int i = 0; i < 5; i++)
            for (int j = 0; j < 5; j++)
                for (int k = 0; k < 5; k++)
                {
                    var local = box.Min + size * new Vector3(i, j, k) / 4;
                    var w = Vector3.Transform(local, rotation);
                    y = MathF.Max(y, Ground(at.X + w.X, at.Z + w.Z) - w.Y);
                }
        return (rotation, y);
    }

    /// <summary>
    /// A severed limb drops from its stump (docs/simulation.md "Ground items", docs/formats/collision.md "Item physics"): <see
    /// cref="Debris.UpdateFalls"/> lets it fall from the stump's bone, sampled once its character is drawn, with gravity from rest, drifts it across
    /// to where the simulation put it and tips it flat on landing. Engine choice: the drift and the hanging pose are not the original's physics.
    /// False when the item has no mesh to fall with (it is then shown at rest).
    /// </summary>
    internal bool StartFall(GroundItemSnapshot g, FallSource stump, Quaternion lying, float y)
    {
        if (host.Scene.Database?.Find(g.Record) is not { } record || WorldObjectLayout.ItemMesh(record) is not { Length: > 0 } mesh) return false;
        if (host.Gpu?.Debris?.Extent(mesh, null, host.Debris.LimbLookOf(g.Record)) is null)
            return false;   // the debris renderer draws only meshes it has loaded
        // Hanging: the mesh's long axis down, turned by the item's yaw (the same yaw the rest pose keeps).
        var yaw = new Quaternion(0, g.Rotation.Y, 0, g.Rotation.W);
        var hang = BoundsOf(g.Record) is { } box ? Debris.Turn(LongAxis(box.Max - box.Min), -Vector3.UnitY) : Quaternion.Identity;
        host.Debris.Falls.Add(new Debris.FallingLimb
        {
            Ground = g,
            Mesh = mesh,
            Look = Debris.ToneOf(host.Debris.LimbLookOf(g.Record), g),
            Stump = stump,
            Rest = new Vector3(g.Position.X, y, g.Position.Z),
            RestY = y,
            Hanging = Quaternion.Normalize(Quaternion.Concatenate(hang, yaw)),
            Lying = lying,
        });
        return true;
    }

    /// <summary>
    /// The axis of a box's longest extent (a unit vector).
    /// </summary>
    static Vector3 LongAxis(Vector3 size) => size.X >= size.Y && size.X >= size.Z ? Vector3.UnitX : size.Y >= size.Z ? Vector3.UnitY : Vector3.UnitZ;

    #endregion

    #region Interior floors

    /// <summary>
    /// The ground items above the shown floor of a building in the interior view (game: <c>FUN_1409fb540</c>, as a character there): not picked and
    /// without a label; the renderer leaves their placements out by <see cref="HiddenGroundKeys"/>, a limb's debris is left out here.
    /// </summary>
    internal readonly HashSet<int> HiddenGround = [];

    /// <summary>
    /// The placement keys of <see cref="HiddenGround"/>, the renderer's <c>WorldObjectRenderer.HiddenItems</c>: drawing and picking share one answer.
    /// </summary>
    internal readonly HashSet<string> HiddenGroundKeys = [];

    /// <summary>
    /// By ground item, the building in the view it was last found in, where it was drawn then and the floor it lies on there (<see
    /// cref="UpdateGroundVisibility"/>).
    /// </summary>
    readonly Dictionary<int, (InteriorVolume Building, Vector3 At, int Floor)> _groundFloors = [];

    /// <summary>
    /// By ground item, its last closed-building answer
    /// (<see cref="InteriorView.InClosedBuilding(Rendering.Objects.IObjectSpace, Vector3, ref ClosedCover)"/>).
    /// </summary>
    readonly Dictionary<int, ClosedCover> _groundCover = [];

    /// <summary>
    /// After the interior view each frame: which ground items are above their building's shown floor (as <see
    /// cref="InteriorView.AboveViewedFloor"/>, the building the one <see cref="InteriorView.ViewedUnder"/> finds: on furniture on an open deck an item
    /// lies above the hull), and which lie on the floor of a carrier cut away from view (<see cref="InteriorView.Carriers"/>). An item's floor is worked
    /// out again only when it is drawn somewhere else or found in another building: a still item stays on its floor, only the shown floor changes.
    /// With the <c>closedinteriors</c> switch, those covered inside a closed building too.
    /// </summary>
    internal void UpdateGroundVisibility()
    {
        ClearHiddenGround();
        bool closedHide = Rendering.Objects.ClosedBuildings.HideInside;
        if (host.Interiors.InteriorFloors.Count == 0 && host.Interiors.Carriers.Hidden.Count == 0 && !closedHide) return;

        if (_groundCover.Count > _groundPoses.Count * 2 + 128) _groundCover.Clear();
        foreach (var (id, pose) in _groundPoses)
        {
            if (host.Interiors.Carriers.Hides(pose.At) || ClosedIn(id, pose.At))
            {
                if (HiddenGround.Add(id)) HiddenGroundKeys.Add(pose.Key);
                continue;
            }

            if (host.Interiors.ViewedUnder(pose.At) is not { } inView) continue;
            int shown = host.Interiors.InteriorFloors[inView.PlacementId];
            if (shown >= inView.TopFloor) continue;
            if (!_groundFloors.TryGetValue(id, out var known) || !ReferenceEquals(known.Building, inView) || known.At != pose.At)
                _groundFloors[id] = known = (inView, pose.At, inView.FloorAt(pose.At));
            if (known.Floor > shown && HiddenGround.Add(id)) HiddenGroundKeys.Add(pose.Key);
        }
    }

    /// <summary>
    /// In place of <see cref="UpdateGroundVisibility"/> while nothing looks (<see cref="InteriorView.UpdateInteriorView"/>): no ground item is
    /// hidden, and the closed-building answers kept are dropped so the next frame that looks asks afresh. The drawn poses (<see cref="DrawnPose"/>,
    /// what a save writes) are <see cref="UpdateGroundItems"/>'s and stay.
    /// </summary>
    internal void ForgetGroundVisibility()
    {
        ClearHiddenGround();
        _groundCover.Clear();
    }

    /// <summary>
    /// Empties <see cref="HiddenGround"/> and <see cref="HiddenGroundKeys"/>.
    /// </summary>
    void ClearHiddenGround()
    {
        if (HiddenGround.Count > 0) HiddenGround.Clear();
        if (HiddenGroundKeys.Count > 0) HiddenGroundKeys.Clear();
    }

    #endregion

    #region Picking

    /// <summary>
    /// The wrapped box including its lid and bow.
    /// </summary>
    static readonly IReadOnlyList<(Vector3[] Vertices, int[] Indices)> GiftBox = Box(new(-1.7f, 0, -1.7f), new(1.7f, 3.4f, 1.7f));

    /// <summary>
    /// Each record's collision mesh for <see cref="GroundShape"/>, by record and whether its physics file is used; read once.
    /// </summary>
    readonly Dictionary<(string Record, bool File), IReadOnlyList<(Vector3[] Vertices, int[] Indices)>> _groundShapes = [];
    /// <summary>
    /// Whether the <c>closedinteriors</c> switch leaves out ground item <paramref name="id"/> at <paramref name="at"/>: covered inside a closed
    /// building.
    /// </summary>
    bool ClosedIn(int id, Vector3 at)
    {
        if (!Rendering.Objects.ClosedBuildings.HideInside || host.ObjectSpace is not { } objects) return false;

        ref var cover = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(_groundCover, id, out _);
        return host.Interiors.InClosedBuilding(objects, at, ref cover);
    }

    /// <summary>
    /// What <see cref="GroundCollisionOf"/> read of each record, by record id.
    /// </summary>
    readonly Dictionary<string, (bool Weapon, string? Xml)?> _groundCollision = [];

    /// <summary>
    /// What the pointer's ray meets of a ground item, where it is drawn (docs/game/ui-input.md "Building picking and selection"): its record's
    /// collision as the original makes it (<c>FUN_1407626e0</c>, <b>Verified</b>): a weapon's or a severed limb's <c>physics file</c> when that names
    /// an <c>.xml</c>, otherwise its mesh's bounds box. Null without <c>has collision</c> (it is then picked only by its label).
    /// </summary>
    internal (IReadOnlyList<(Vector3[] Vertices, int[] Indices)> Mesh, Vector3 At, Quaternion Rotation)? GroundShape(GroundItemSnapshot g)
    {
        if (Rendering.Overlays.ChristmasScene.Wrapped(g, host.Session))
            return (GiftBox, g.Position, Rendering.Overlays.ChristmasScene.GiftRotation(g.Id));

        if (!_groundPoses.TryGetValue(g.Id, out var pose) || GroundCollisionOf(g.Record) is not { } collision) return null;
        bool file = collision.Xml is not null && (collision.Weapon || g.Fall is not null);
        if (!_groundShapes.TryGetValue((g.Record, file), out var mesh))
        {
            mesh = file ? host.Player.Build.BuildHost?.Placement.CollisionFile(collision.Xml!) ?? [] : [];
            if (mesh.Count == 0 && BoundsOf(g.Record) is { } box)
                mesh = Box(box.Min, box.Max);   // engine choice: a collision file missing from the install falls back to the box
            _groundShapes[(g.Record, file)] = mesh;
        }
        return mesh.Count == 0 ? null : (mesh, pose.At, pose.Rotation);
    }

    /// <summary>
    /// What <see cref="GroundShape"/> reads of a record, once: whether it is a WEAPON and its <c>physics file</c> when that names an <c>.xml</c>;
    /// null without <c>has collision</c>.
    /// </summary>
    (bool Weapon, string? Xml)? GroundCollisionOf(string record)
    {
        if (_groundCollision.TryGetValue(record, out var known)) return known;
        if (host.Scene.Database?.Find(record) is not { } item) return null;   // not kept: the database may not be loaded yet
        string physics = item.GetPath("physics file");
        return _groundCollision[record] = item.GetBool("has collision")
            ? (item.Type == Data.Fcs.FcsRecordType.Weapon, physics.Contains(".xml") ? physics : null) : null;
    }

    /// <summary>
    /// The twelve triangles of a box.
    /// </summary>
    static IReadOnlyList<(Vector3[] Vertices, int[] Indices)> Box(Vector3 min, Vector3 max)
    {
        var v = new Vector3[8];
        for (int i = 0; i < 8; i++) v[i] = new((i & 1) == 0 ? min.X : max.X, (i & 2) == 0 ? min.Y : max.Y, (i & 4) == 0 ? min.Z : max.Z);
        return [(v, [0, 1, 3, 0, 3, 2, 4, 6, 7, 4, 7, 5, 0, 4, 5, 0, 5, 1, 2, 3, 7, 2, 7, 6, 0, 2, 6, 0, 6, 4, 1, 5, 7, 1, 7, 3])];
    }

    #endregion
}