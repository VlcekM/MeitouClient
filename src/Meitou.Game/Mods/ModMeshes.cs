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
    /// The full keys (<see cref="_owner"/> and the mod's key) last made, so a key the mod keeps (an ore rock, a cave part) does not build its
    /// string again every frame. Bounded: a mod drawing a new key every frame only pays its own key's string.
    /// </summary>
    readonly Dictionary<string, string> _keys = new(StringComparer.Ordinal);

    /// <summary>
    /// How many full keys one mod's facade keeps.
    /// </summary>
    const int KeyCacheLimit = 4096;

    /// <summary>
    /// The facade of mod <paramref name="owner"/> over <paramref name="host"/>.
    /// </summary>
    internal ModMeshes(ModMeshHost host, string owner) => (_host, _owner) = (host, owner);

    /// <summary>
    /// The full key of a mod's <paramref name="key"/>: its mod id, a slash and the key.
    /// </summary>
    string Key(string key)
    {
        if (_keys.TryGetValue(key, out var full)) return full;
        full = _owner + "/" + key;
        if (_keys.Count < KeyCacheLimit) _keys[key] = full;
        return full;
    }

    /// <summary>
    /// Draws <paramref name="meshes"/> under <paramref name="key"/> (the mod's own) this frame, blended toward <paramref name="tint"/> (a colour, 0
    /// to 1 each; null: as made). A list with other meshes than the key's last makes them again.
    /// </summary>
    public void Draw(string key, IReadOnlyList<ModMesh> meshes, Vector3? tint = null)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(meshes);
        if (!_host.Drawing) return;
        _host.Draw(Key(key), meshes, tint, null);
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
        if (!_host.Drawing) return;
        _host.Draw(Key(key), meshes, tint, carrier);
    }

    /// <summary>
    /// Shows <paramref name="lamps"/> (in the world's space) this frame as moving lamps, with the lanterns characters carry: each lit by its own
    /// <see cref="WorldLight.Rule"/>, within the renderer's lamp limit. Lamps not shown again in a frame are gone.
    /// </summary>
    public void Lamps(IReadOnlyList<WorldLight> lamps)
    {
        ArgumentNullException.ThrowIfNull(lamps);
        if (!_host.Drawing) return;
        _host.Lamps(lamps);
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
        return _host.DrawBuilding(Key(key), record, transform, turret, null);
    }

    /// <summary>
    /// Draws the BUILDING <paramref name="record"/> as <see cref="DrawBuilding(string, string, Matrix4x4, string?)"/> does, standing on
    /// <paramref name="carrier"/>: cut away with it as <see cref="Draw(string, IReadOnlyList{ModMesh}, Vector3?, CarrierId)"/> is.
    /// </summary>
    public bool DrawBuilding(string key, string record, Matrix4x4 transform, string? turret, CarrierId carrier)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(record);
        return _host.DrawBuilding(Key(key), record, transform, turret, carrier);
    }

    /// <summary>
    /// Draws the turret BUILDING <paramref name="record"/> as <see cref="DrawBuilding(string, string, Matrix4x4, string?)"/> does, its parts
    /// turned by <paramref name="angles"/>: radians, in the order of its gun's parts (<c>TurretGun.Parts</c>, as <c>TurretRig.Turn</c> fills
    /// them), for a turret the mod aims itself. A part without an angle, and a record that is no turret, stays as placed.
    /// </summary>
    public bool DrawTurret(string key, string record, Matrix4x4 transform, IReadOnlyList<float> angles)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(angles);
        return _host.DrawBuilding(Key(key), record, transform, null, null, null, angles);
    }

    /// <summary>
    /// Draws the turret as <see cref="DrawTurret(string, string, Matrix4x4, IReadOnlyList{float})"/> does, standing on
    /// <paramref name="carrier"/> as <see cref="DrawBuilding(string, string, Matrix4x4, string?, CarrierId)"/> does.
    /// </summary>
    public bool DrawTurret(string key, string record, Matrix4x4 transform, IReadOnlyList<float> angles, CarrierId carrier)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(angles);
        return _host.DrawBuilding(Key(key), record, transform, null, carrier, null, angles);
    }

    /// <summary>
    /// Draws the BUILDING <paramref name="record"/> as <see cref="DrawBuilding(string, string, Matrix4x4, string?, CarrierId)"/> does, as the
    /// building site <paramref name="site"/> the mod draws in the engine's place (a stowed one): its parts that turn by themselves turn as that
    /// site's do, by its machine's output and the wind where it is drawn.
    /// </summary>
    public bool DrawBuilding(string key, string record, Matrix4x4 transform, string? turret, CarrierId carrier, string site)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(site);
        return _host.DrawBuilding(Key(key), record, transform, turret, carrier, site);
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
    /// Whether the host draws anything (<see cref="Game.GameHost.Gpu"/>): without a GPU (headless, <c>--no-gpu</c>) the mods' meshes and lamps
    /// are not drawn and their calls do nothing.
    /// </summary>
    internal bool Drawing => Host?.Gpu is not null;

    /// <summary>
    /// A key's meshes as made: what they were made from and the placed meshes, with a building's joints apart.
    /// </summary>
    sealed record Made(string Source, PlacedMesh[] Meshes, IReadOnlyList<TurnJoint>?[] Joints)
    {
        /// <summary>
        /// The meshes as the building site whose parts they turn with has them (its id their placement's), null when drawn for no site.
        /// </summary>
        public PlacedMesh[]? Site { get; init; }

        /// <summary>
        /// The building's lights as laid out at its origin (drawn for a site: its lamps burn where it is drawn).
        /// </summary>
        public PlacedLight[] Lights { get; init; } = [];

        /// <summary>
        /// A turret building's pose when the mod gives its parts' angles (<see cref="ModMeshes.DrawTurret(string, string, Matrix4x4,
        /// IReadOnlyList{float})"/>); null for a building that is no turret.
        /// </summary>
        public TurretPose? Aimed { get; init; }

        /// <summary>
        /// Whether these are plain moving meshes (<see cref="ModMeshes.Draw(string, IReadOnlyList{ModMesh}, Vector3?)"/>): their meshes are
        /// compared with the draw's by their files, not by the made building's record.
        /// </summary>
        public bool Plain { get; init; }
    }

    /// <summary>
    /// The lamps of this frame: those the mods showed and those of the sites drawn, where they are drawn.
    /// </summary>
    readonly List<WorldLight> _lamps = [];

    /// <summary>
    /// Whether lamps were published last frame.
    /// </summary>
    bool _lit;

    /// <summary>
    /// Each key's meshes as last made.
    /// </summary>
    readonly Dictionary<string, Made> _made = new(StringComparer.Ordinal);
    /// <summary>
    /// The keys drawn this frame.
    /// </summary>
    HashSet<string> _drawn = new(StringComparer.Ordinal);
    /// <summary>
    /// The keys drawn last frame.
    /// </summary>
    HashSet<string> _before = new(StringComparer.Ordinal);
    /// <summary>
    /// Loose pieces of a dropped key found for removal, reused.
    /// </summary>
    readonly List<(string Key, int Part)> _staleIds = [];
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
        if (Host?.Gpu is null) return;
        if (!_made.TryGetValue(key, out var made) || !SameMeshes(made, meshes)) _made[key] = made = Plain(key, meshes);

        _transforms.Clear();
        for (int i = 0; i < meshes.Count; i++) _transforms.Add(meshes[i].Transform);

        Show(key, made, tint is { } colour ? FarmPlants.PackTint(colour) : 0, carrier);
    }

    /// <summary>
    /// Whether <paramref name="made"/> is these plain meshes: the same files in the same order.
    /// </summary>
    static bool SameMeshes(Made made, IReadOnlyList<ModMesh> meshes)
    {
        if (!made.Plain || made.Meshes.Length != meshes.Count) return false;
        for (int i = 0; i < meshes.Count; i++)
            if (!string.Equals(made.Meshes[i].MeshPath, meshes[i].Mesh, StringComparison.Ordinal)) return false;
        return true;
    }

    /// <summary>
    /// A building's look under a full key, its turret's joints turned by the turret's aim, or by <paramref name="angles"/> when the mod aims it.
    /// </summary>
    internal bool DrawBuilding(string key, string record, Matrix4x4 transform, string? turret, CarrierId? carrier = null, string? site = null,
        IReadOnlyList<float>? angles = null)
    {
        if (Host is not { } host) return false;
        string source = site is null ? record : record + "@" + site;
        if (!_made.TryGetValue(key, out var made) || made.Source != source)
        {
            if (Building(host, key, record) is not { } built) return false;

            _made[key] = made = built with { Source = source, Site = site is null ? null : [.. built.Meshes.Select(m => m with { PlacementId = site })] };
        }

        var poses = host.Gpu?.Objects?.Joints.Turrets;
        var pose = angles is not null ? Aimed(made, angles)
            : turret is not null && poses is not null && poses.TryGetValue(turret, out var found) ? found
            : null;
        _transforms.Clear();
        var rotors = made.Site is null ? null : host.Gpu?.Objects?.Rotors;
        for (int i = 0; i < made.Meshes.Length; i++)
            _transforms.Add(Turned(made.Meshes[i].Transform, made.Joints[i], pose, rotors, made.Site?[i], transform) * transform);

        Show(key, made, 0, carrier);
        if (site is not null && made.Lights.Length > 0) Light(host, made, site, pose, rotors, transform);
        return true;
    }

    /// <summary>
    /// The pose of <paramref name="made"/>'s turret parts at <paramref name="angles"/> (a part past their end at 0); null for no turret.
    /// </summary>
    static TurretPose? Aimed(Made made, IReadOnlyList<float> angles)
    {
        if (made.Aimed is not { } pose) return null;

        for (int k = 0; k < pose.Angles.Length; k++) pose.Angles[k] = k < angles.Count ? angles[k] : 0;

        return pose;
    }

    /// <summary>
    /// The lamps of a building drawn as the site <paramref name="site"/> at <paramref name="transform"/>: each where it is drawn, turned with the
    /// part that holds it as the meshes are (<see cref="Turned"/>, by <paramref name="pose"/> and <paramref name="rotors"/>), at the power
    /// the site's machine gives its lamps (<see cref="Game.Host.WorldSync.BuildingSync.LampPower"/>; dark without), by the night rule a
    /// building's lights outdoors have.
    /// </summary>
    void Light(Game.GameHost host, Made made, string site, TurretPose? pose, RotatingParts? rotors, in Matrix4x4 transform)
    {
        float power = 1;
        foreach (var m in host.Session.CurrentSnapshot.Machines)
        {
            if (m.Site != site) continue;

            power = Game.Host.WorldSync.BuildingSync.LampPower(m);
            break;
        }

        if (power <= 0) return;

        foreach (var placed in made.Lights)
        {
            var lamp = WorldLights.FromPlaced(placed, interior: false);
            var turn = Turned(Matrix4x4.Identity, placed.Joints, pose, rotors, made.Site?.FirstOrDefault(), transform);
            _lamps.Add(lamp.Turned(turn * transform) with
            {
                Intensity = lamp.Intensity * power,
                PlacementId = site,
            });
        }
    }

    /// <summary>
    /// A mod's own lamps of this frame (<see cref="ModMeshes.Lamps"/>); nothing before the host draws.
    /// </summary>
    internal void Lamps(IReadOnlyList<WorldLight> lamps)
    {
        if (Host?.Gpu is not null) _lamps.AddRange(lamps);
    }

    /// <summary>
    /// After the mods' frames: the lamps shown and those of the sites drawn are the frame's, in place of the last frame's.
    /// </summary>
    void PublishLamps()
    {
        if (Host?.Gpu is not { } gpu)
        {
            _lamps.Clear();
            _lit = false;
            return;
        }

        if (_lamps.Count == 0 && !_lit) return;

        gpu.ModLamps = _lamps.Count == 0 ? [] : [.. _lamps];
        _lit = _lamps.Count > 0;
        _lamps.Clear();
    }

    /// <summary>
    /// After the mods' frames: the keys not drawn this frame are dropped.
    /// </summary>
    internal void EndFrame()
    {
        PublishLamps();
        if (_drawn.Count == 0 && _before.Count == 0 || Host is not { } host || host.GameOptions.GraphicsStudio is not null) return;

        host.Gpu?.Objects?.Moving.Keep(_drawn);
        foreach (var key in _before)
        {
            if (_drawn.Contains(key)) continue;

            _made.Remove(key);
            if (_ids.Count == 0) continue;

            _staleIds.Clear();
            foreach (var part in _ids.Keys)
                if (part.Key == key) _staleIds.Add(part);
            foreach (var part in _staleIds) _ids.Remove(part);
        }

        // Swap the two sets (last frame's becomes this frame's, this frame's is cleared for the next) instead of copying _drawn into _before.
        (_before, _drawn) = (_drawn, _before);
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

        return new Made("", placed, new IReadOnlyList<TurnJoint>?[placed.Length]) { Plain = true };
    }

    /// <summary>
    /// A building's parts laid out at its origin, drawn moving; their joints kept apart (this draw turns them), null without the data.
    /// </summary>
    static Made? Building(Game.GameHost host, string key, string id)
    {
        if (host.Scene.Database is not { } db || db.Find(id) is not { } record) return null;

        var lights = new List<PlacedLight>();
        var laid = WorldObjectLayout.Building(db, record, key, Vector3.Zero, Quaternion.Identity, new BuildingState(), lights).ToArray();
        var gun = Meitou.Data.Gameplay.Combat.TurretGun.From(db, record);
        return new Made(id, [.. laid.Select(m => m with { Moving = true, Joints = null })], [.. laid.Select(m => m.Joints)])
        {
            Lights = [.. lights],
            Aimed = gun is null ? null : new TurretPose([.. gun.Parts.Select(p => p.Id)]),
        };
    }

    /// <summary>
    /// A part's transform turned about its joints: a turret's by its aim (as laid without a pose), one that turns by itself by
    /// <paramref name="rotors"/> as the site's part <paramref name="site"/> carried at <paramref name="carried"/> (as laid without them).
    /// </summary>
    static Matrix4x4 Turned(Matrix4x4 laid, IReadOnlyList<TurnJoint>? joints, TurretPose? pose, RotatingParts? rotors, PlacedMesh? site,
        in Matrix4x4 carried)
    {
        if (joints is null || (pose is null && (rotors is null || site is null))) return laid;

        var m = laid;
        for (int k = joints.Count - 1; k >= 0; k--)
        {
            float angle = joints[k].Rotor is null ? pose?.AngleOf(joints[k].PartId) ?? 0
                : rotors is not null && site is not null ? rotors.Turn(site, joints[k], carried)
                : 0;
            if (angle != 0) m *= joints[k].TurnBy(angle);
        }

        return m;
    }
}
