using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.World;
using Meitou.Game.Rendering.Objects;
using Meitou.Simulation.Carriers;

namespace Meitou.Modding;

/// <summary>
/// A mesh a code mod draws this frame (<see cref="ModMeshes.Draw"/>): its file and its world transform.
/// </summary>
/// <param name="Mesh">The mesh file (a <c>.mesh</c> the game's resources or the mod's own folder hold).</param>
/// <param name="Transform">Where it is drawn (scale, then turn, then place).</param>
public readonly record struct ModMesh(string Mesh, Matrix4x4 Transform);

/// <summary>
/// A code mod's meshes that move every frame (docs/modding.md "Moving meshes"; Meitou's): <see cref="ModContext.Meshes"/>. Called from the mod's
/// frame (<see cref="ModContext.AddFrame"/>), on the host's thread: each key drawn is shown this frame where it is drawn, with motion for the
/// temporal upscalers, and a key not drawn in a frame is gone. Display only.
/// </summary>
public sealed class ModMeshes
{
    /// <summary>
    /// The host's meshes of every mod.
    /// </summary>
    readonly ModMeshHost _host;
    /// <summary>
    /// The mod's id, which prefixes its keys.
    /// </summary>
    readonly string _owner;

    /// <summary>
    /// The facade of mod <paramref name="owner"/> over <paramref name="host"/>.
    /// </summary>
    internal ModMeshes(ModMeshHost host, string owner) => (_host, _owner) = (host, owner);

    /// <summary>
    /// Draws <paramref name="meshes"/> under <paramref name="key"/> (the mod's own) this frame, blended toward <paramref name="tint"/> (a colour, 0
    /// to 1 each; null: as made). A list with other meshes than the key's last makes them again.
    /// </summary>
    public void Draw(string key, IReadOnlyList<ModMesh> meshes, Vector3? tint = null)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(meshes);
        _host.Draw(_owner + "/" + key, meshes, tint, null);
    }

    /// <summary>
    /// Draws <paramref name="meshes"/> as <see cref="Draw(string, IReadOnlyList{ModMesh}, Vector3?)"/> does, standing on
    /// <paramref name="carrier"/>: while it is cut away from view (<see cref="ModFrame.HiddenCarriers"/>) they are not drawn nor picked, as a
    /// building's floor above the viewed one, and still cast their shadows.
    /// </summary>
    public void Draw(string key, IReadOnlyList<ModMesh> meshes, Vector3? tint, CarrierId carrier)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(meshes);
        _host.Draw(_owner + "/" + key, meshes, tint, carrier);
    }

    /// <summary>
    /// Draws the BUILDING <paramref name="record"/> as it is built (its parts and their materials) under <paramref name="key"/> this frame at
    /// <paramref name="transform"/>; a turret building's barrel turned as the turret <paramref name="turret"/> aims (its key, as the gunner's
    /// post names it; null: as placed). False when the record is not in the data.
    /// </summary>
    public bool DrawBuilding(string key, string record, Matrix4x4 transform, string? turret = null)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(record);
        return _host.DrawBuilding(_owner + "/" + key, record, transform, turret, null);
    }

    /// <summary>
    /// Draws the BUILDING <paramref name="record"/> as <see cref="DrawBuilding(string, string, Matrix4x4, string?)"/> does, standing on
    /// <paramref name="carrier"/>: cut away with it as <see cref="Draw(string, IReadOnlyList{ModMesh}, Vector3?, CarrierId)"/> is.
    /// </summary>
    public bool DrawBuilding(string key, string record, Matrix4x4 transform, string? turret, CarrierId carrier)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(record);
        return _host.DrawBuilding(_owner + "/" + key, record, transform, turret, carrier);
    }
}

/// <summary>
/// The code mods' moving meshes on the host (<see cref="ModMeshes"/>): through the object renderer's moving meshes, or as loose pieces where the
/// world's objects are not drawn by it. Host thread.
/// </summary>
sealed class ModMeshHost
{
    /// <summary>
    /// The host drawing them (set when the mods' frames first run; null before: nothing is drawn).
    /// </summary>
    internal Game.GameHost? Host { get; set; }

    /// <summary>
    /// A key's meshes as made: what they were made from and the placed meshes, with a building's joints apart.
    /// </summary>
    sealed record Made(string Source, PlacedMesh[] Meshes, IReadOnlyList<TurnJoint>?[] Joints);

    /// <summary>
    /// Each key's meshes as last made.
    /// </summary>
    readonly Dictionary<string, Made> _made = new(StringComparer.Ordinal);
    /// <summary>
    /// The keys drawn this frame.
    /// </summary>
    readonly HashSet<string> _drawn = new(StringComparer.Ordinal);
    /// <summary>
    /// The keys drawn last frame.
    /// </summary>
    readonly HashSet<string> _before = new(StringComparer.Ordinal);
    /// <summary>
    /// The loose pieces' ids by key and part, kept for their motion.
    /// </summary>
    readonly Dictionary<(string Key, int Part), long> _ids = [];
    /// <summary>
    /// This draw's transforms, reused.
    /// </summary>
    readonly List<Matrix4x4> _transforms = [];

    /// <summary>
    /// Plain meshes under a full key.
    /// </summary>
    internal void Draw(string key, IReadOnlyList<ModMesh> meshes, Vector3? tint, CarrierId? carrier = null)
    {
        string source = string.Join('|', meshes.Select(m => m.Mesh));
        if (Host is null) return;
        if (!_made.TryGetValue(key, out var made) || made.Source != source) _made[key] = made = Plain(key, meshes);

        _transforms.Clear();
        foreach (var m in meshes) _transforms.Add(m.Transform);

        Show(key, made, tint is { } colour ? FarmPlants.PackTint(colour) : 0, carrier);
    }

    /// <summary>
    /// A building's look under a full key, its turret's joints turned by the turret's aim.
    /// </summary>
    internal bool DrawBuilding(string key, string record, Matrix4x4 transform, string? turret, CarrierId? carrier = null)
    {
        if (Host is not { } host) return false;
        if (!_made.TryGetValue(key, out var made) || made.Source != record)
        {
            if (Building(host, key, record) is not { } built) return false;

            _made[key] = made = built;
        }

        var poses = host.Gpu?.Objects?.Joints.Turrets;
        var pose = turret is not null && poses is not null && poses.TryGetValue(turret, out var found) ? found : null;
        _transforms.Clear();
        for (int i = 0; i < made.Meshes.Length; i++) _transforms.Add(Turned(made.Meshes[i].Transform, made.Joints[i], pose) * transform);

        Show(key, made, 0, carrier);
        return true;
    }

    /// <summary>
    /// After the mods' frames: the keys not drawn this frame are dropped.
    /// </summary>
    internal void EndFrame()
    {
        if (_drawn.Count == 0 && _before.Count == 0 || Host is not { } host) return;

        host.Gpu?.Objects?.Moving.Keep(_drawn);
        foreach (var key in _before)
        {
            if (_drawn.Contains(key)) continue;

            _made.Remove(key);
            foreach (var part in _ids.Keys.Where(k => k.Key == key).ToArray()) _ids.Remove(part);
        }

        _before.Clear();
        _before.UnionWith(_drawn);
        _drawn.Clear();
    }

    /// <summary>
    /// Shows a key's meshes at this draw's transforms, standing on <paramref name="carrier"/>: as moving meshes (cut away with the carrier after
    /// the mods' frames), else as loose pieces (left out while the carrier is cut away: loose pieces have no shadow-only draw).
    /// </summary>
    void Show(string key, Made made, float tint, CarrierId? carrier)
    {
        _drawn.Add(key);
        var host = Host!;
        if (host.Gpu?.Objects is { } objects)
        {
            objects.Moving.Set(key, made.Meshes, _transforms, carrier);
            objects.Moving.Tint(key, tint);
        }
        else if (host.Gpu?.Debris is { } debris && !(carrier is { } on && host.Interiors.Carriers.Hides(on))) Loose(host, key, made, debris);
    }

    /// <summary>
    /// The meshes as loose pieces (no object renderer): each at its centre, uniformly scaled by its transform's x and stretched along its z.
    /// </summary>
    void Loose(Game.GameHost host, string key, Made made, DebrisRenderer debris)
    {
        for (int i = 0; i < made.Meshes.Length; i++)
        {
            var mesh = made.Meshes[i].MeshPath;
            if (debris.Centre(mesh) is not { } centre || !Matrix4x4.Decompose(_transforms[i], out var scale, out var turn, out var at)) continue;

            var middle = at + Vector3.Transform(centre * scale, turn);
            float stretch = scale.X > 1e-6f ? scale.Z / scale.X : 1;
            host.Gpu.DebrisPieces.Add(new DebrisPiece(made.Meshes[i].MeshPath, scale.X, turn, middle, stretch, Id: Id(key, i)));
        }
    }

    /// <summary>
    /// A loose piece's lasting id.
    /// </summary>
    long Id(string key, int part)
    {
        if (!_ids.TryGetValue((key, part), out long id)) _ids[(key, part)] = id = DebrisPiece.NewId();

        return id;
    }

    /// <summary>
    /// Plain meshes as placed meshes: each its own item record (no data file holds it), drawn moving.
    /// </summary>
    static Made Plain(string key, IReadOnlyList<ModMesh> meshes)
    {
        var placed = new PlacedMesh[meshes.Count];
        for (int i = 0; i < placed.Length; i++)
        {
            var record = GameRecord.Synthetic("mod-mesh:" + meshes[i].Mesh, FcsRecordType.Item, meshes[i].Mesh);
            placed[i] = new PlacedMesh(meshes[i].Mesh, Matrix4x4.Identity, record, record, key + "." + i, PlacedKind.Item) { Moving = true };
        }

        return new Made(string.Join('|', meshes.Select(m => m.Mesh)), placed, new IReadOnlyList<TurnJoint>?[placed.Length]);
    }

    /// <summary>
    /// A building's parts laid out at its origin, drawn moving; their joints kept apart (this draw turns them), null without the data.
    /// </summary>
    static Made? Building(Game.GameHost host, string key, string id)
    {
        if (host.Scene.Database is not { } db || db.Find(id) is not { } record) return null;

        var laid = WorldObjectLayout.Building(db, record, key, Vector3.Zero, Quaternion.Identity, new BuildingState()).ToArray();
        return new Made(id, [.. laid.Select(m => m with { Moving = true, Joints = null })], [.. laid.Select(m => m.Joints)]);
    }

    /// <summary>
    /// A part's transform turned about its joints by the turret's aim (as laid when it has none, or no pose).
    /// </summary>
    static Matrix4x4 Turned(Matrix4x4 laid, IReadOnlyList<TurnJoint>? joints, TurretPose? pose)
    {
        if (joints is null || pose is null) return laid;

        var m = laid;
        for (int k = joints.Count - 1; k >= 0; k--)
        {
            float angle = pose.AngleOf(joints[k].PartId);
            if (angle == 0) continue;

            var pivot = joints[k].Pivot;
            m *= Matrix4x4.CreateTranslation(-pivot) * Matrix4x4.CreateFromAxisAngle(joints[k].Axis, angle) * Matrix4x4.CreateTranslation(pivot);
        }

        return m;
    }
}
