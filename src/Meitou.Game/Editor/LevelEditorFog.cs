using System.Globalization;
using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Ground;

namespace Meitou.Game.Editor;

/// <summary>
/// The level editor's Terrain Fog (docs/game/level-editor.md "Terrain fog"), host side: the placed fog volumes of this session, changed at once in the
/// picture. A volume is moved by its handles (<see cref="Handle"/>): a sphere's centre, a cylinder's two ends or a block's seven faces.
/// </summary>
sealed class LevelEditorFog(GameHost host, LevelEditorHost editor)
{
    #region The volumes

    /// <summary>
    /// The file's name, in a game save's editor folder and in a saved mod.
    /// </summary>
    internal const string FileName = "fogfeatures.dat";

    /// <summary>
    /// The volumes in the file's order; null until the editor first needs them.
    /// </summary>
    List<FogFeature>? _volumes;

    /// <summary>
    /// The volumes in the file's order.
    /// </summary>
    internal IReadOnlyList<FogFeature> Volumes => Loaded;

    /// <summary>
    /// Whether a volume was changed in this session.
    /// </summary>
    internal bool Edited { get; private set; }

    /// <summary>
    /// The volumes, read on first use from the file the game reads.
    /// </summary>
    List<FogFeature> Loaded => _volumes ??= [.. FogFeatures.Load(host.Install)];

    /// <summary>
    /// Adds a volume of <paramref name="type"/> at the camera's target, as large and as dense as the original's, named by its type and place; its
    /// index.
    /// </summary>
    internal int Add(FogFeatureType type)
    {
        var at = host.Camera.Target;
        string name = string.Create(CultureInfo.InvariantCulture, $"{TypeName(type)}  ({MathF.Floor(at.X):0}, {MathF.Floor(at.Z):0})");

        editor.LevelEditsFollowWorld();
        Loaded.Add(FogFeatures.Make(type, name, at));
        Changed();
        return Loaded.Count - 1;
    }

    /// <summary>
    /// Changes the volume at <paramref name="index"/> to <paramref name="volume"/>.
    /// </summary>
    internal void Set(int index, FogFeature volume)
    {
        editor.LevelEditsFollowWorld();
        Loaded[index] = volume;
        Changed();
    }

    /// <summary>
    /// Deletes the volume at <paramref name="index"/>.
    /// </summary>
    internal void Remove(int index)
    {
        editor.LevelEditsFollowWorld();
        Loaded.RemoveAt(index);
        Changed();
    }

    /// <summary>
    /// Replaces the whole list of volumes (used by undo/redo) and commits it to the simulation.
    /// </summary>
    internal void ReplaceAll(IReadOnlyList<FogFeature> volumes)
    {
        editor.LevelEditsFollowWorld();
        _volumes = [.. volumes];
        Changed();
    }

    /// <summary>
    /// The type's name in the original's type box (it calls the beam a cylinder).
    /// </summary>
    internal static string TypeName(FogFeatureType type) => type switch
    {
        FogFeatureType.Block => "Block",
        FogFeatureType.Sphere => "Sphere",
        _ => "Cylinder",
    };

    /// <summary>
    /// Updates the picture locally and enqueues <see cref="DebugSetFogVolumes"/> so saves and multiplayer clients stay authoritative.
    /// </summary>
    void Changed()
    {
        Edited = true;
        Show();
        host.Session.Enqueue(new DebugSetFogVolumes([.. Loaded]) { Tick = host.Session.CommandTick });
    }

    /// <summary>
    /// Hands the volumes to the renderer (none without a GPU).
    /// </summary>
    void Show() => host.Gpu?.FogVolumes?.SetFeatures([.. Loaded]);

    #endregion

    #region Handles

    /// <summary>
    /// What a fog handle's key starts with: the Transform window tells it from buildings by it.
    /// </summary>
    const string KeyPrefix = "fog:";

    /// <summary>
    /// The handle the Transform window moves: its volume, its number there, and where it stands (kept as it was dragged: a face has no point of its
    /// own).
    /// </summary>
    (int Volume, int Number, Vector3 Position, Quaternion Rotation)? _handle;

    /// <summary>
    /// Whether <paramref name="key"/> names a fog handle.
    /// </summary>
    internal static bool IsFog(string? key) => key?.StartsWith(KeyPrefix, StringComparison.Ordinal) == true;

    /// <summary>
    /// How many handles a volume of <paramref name="type"/> has.
    /// </summary>
    internal static int Handles(FogFeatureType type) => type switch
    {
        FogFeatureType.Block => 7,
        FogFeatureType.Beam => 2,
        _ => 1,
    };

    /// <summary>
    /// Takes handle <paramref name="number"/> of the volume at <paramref name="volume"/> and returns its key for the Transform window.
    /// </summary>
    internal string Handle(int volume, int number)
    {
        var v = Loaded[volume];
        var (at, rotation) = v.Type switch
        {
            FogFeatureType.Block => (v.FaceCentre(number) ?? OnFace(v.Planes[number], host.Camera.Target), FaceRotation(v.Planes[number])),
            FogFeatureType.Beam when number == 1 => (v.End, Quaternion.Identity),
            _ => (v.Position, Quaternion.Identity),
        };

        _handle = (volume, number, at, rotation);
        return string.Create(CultureInfo.InvariantCulture, $"{KeyPrefix}{volume}:{number}");
    }

    /// <summary>
    /// The handle taken, for the Transform window (the original's captions); null for none.
    /// </summary>
    internal LevelTransform? Inspect()
    {
        if (_handle is not { } h || h.Volume >= Loaded.Count) return null;

        string name = Loaded[h.Volume].Type switch
        {
            FogFeatureType.Block => "Fog - Plane" + h.Number.ToString(CultureInfo.InvariantCulture),
            FogFeatureType.Beam => h.Number == 0 ? "Fog Cylinder B" : "Fog Cylinder A",
            _ => "Fog Sphere",
        };
        return new(name, "", h.Position, h.Rotation, LevelObjectState.None, CanRevert: false);
    }

    /// <summary>
    /// Moves the active handle live during a gizmo drag without sending a network command on every pointer step.
    /// </summary>
    internal bool PreviewMove(Vector3 position, Quaternion rotation)
    {
        if (!ApplyHandle(position, rotation)) return false;

        Edited = true;
        Show();
        return true;
    }

    /// <summary>
    /// Stands the handle taken elsewhere and commits the change to the simulation: the sphere's centre, the cylinder's end, or the block's face,
    /// which turns with it (its outside is the handle's up); false when there is none.
    /// </summary>
    internal bool Move(Vector3 position, Quaternion rotation)
    {
        if (!ApplyHandle(position, rotation)) return false;

        Changed();
        return true;
    }

    /// <summary>
    /// Applies <paramref name="position"/> and <paramref name="rotation"/> to the active handle's volume in <see cref="Loaded"/>.
    /// </summary>
    bool ApplyHandle(Vector3 position, Quaternion rotation)
    {
        if (_handle is not { } h || h.Volume >= Loaded.Count) return false;

        var v = Loaded[h.Volume];
        _handle = h with { Position = position, Rotation = rotation };
        editor.LevelEditsFollowWorld();
        Loaded[h.Volume] = v.Type switch
        {
            FogFeatureType.Block => v with { Planes = [.. v.Planes.Select((p, k) => k == h.Number ? FaceAt(position, rotation) : p)] },
            FogFeatureType.Beam when h.Number == 1 => v with { End = position },
            FogFeatureType.Beam => v with { Position = position },
            _ => v with { Position = position, End = position },
        };
        return true;
    }

    /// <summary>
    /// The face through <paramref name="position"/> whose outside is <paramref name="rotation"/>'s up.
    /// </summary>
    static Vector4 FaceAt(Vector3 position, Quaternion rotation)
    {
        var normal = Vector3.Normalize(Vector3.Transform(Vector3.UnitY, rotation));
        return new Vector4(normal, Vector3.Dot(normal, position));
    }

    /// <summary>
    /// <paramref name="point"/> moved onto a face: where a face that bounds nothing gets its handle.
    /// </summary>
    static Vector3 OnFace(Vector4 face, Vector3 point)
    {
        var normal = face.AsVector3();
        return point - normal * (Vector3.Dot(normal, point) - face.W);
    }

    /// <summary>
    /// The rotation whose up is a face's outside.
    /// </summary>
    static Quaternion FaceRotation(Vector4 face)
    {
        var up = Vector3.Normalize(face.AsVector3());
        var side = Vector3.Cross(up, Vector3.UnitX);
        if (side.LengthSquared() < 1e-6f) side = Vector3.Cross(up, Vector3.UnitY);
        side = Vector3.Normalize(side);

        var third = Vector3.Cross(side, up);
        return Quaternion.CreateFromRotationMatrix(new Matrix4x4(
            side.X, side.Y, side.Z, 0,
            up.X, up.Y, up.Z, 0,
            third.X, third.Y, third.Z, 0,
            0, 0, 0, 1));
    }

    #endregion

    #region Saving and world change

    /// <summary>
    /// The whole fog file with the edits, for the game save and the saved mod.
    /// </summary>
    internal byte[] Snapshot() => FogFeatures.Write(Loaded);

    /// <summary>
    /// Drops the active handle when the world changes (the volume list itself is synchronized from the snapshot by <c>BuildingSync</c>).
    /// </summary>
    internal void ClearHandle() => _handle = null;

    /// <summary>
    /// Synchronizes the active fog volumes with <see cref="Simulation.WorldSnapshot.FogVolumeEdits"/> (null restores the install's file).
    /// </summary>
    internal void SyncFromSnapshot(IReadOnlyList<FogFeature>? volumes)
    {
        if (volumes is null)
        {
            _handle = null;
            if (!Edited && _volumes is null) return;

            _volumes = null;
            Edited = false;
            Show();
            return;
        }

        if (_volumes is not null && VolumesEqual(_volumes, volumes)) return;

        _volumes = [.. volumes];
        Edited = true;
        if (_handle is { } h && h.Volume >= _volumes.Count) _handle = null;
        Show();
    }

    /// <summary>
    /// Whether two volume lists hold the same fog volumes in the same order (comparing block planes by value).
    /// </summary>
    static bool VolumesEqual(IReadOnlyList<FogFeature> a, IReadOnlyList<FogFeature> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
        {
            var x = a[i];
            var y = b[i];
            if (x.Name != y.Name || x.Type != y.Type || x.Colour != y.Colour || x.Alpha != y.Alpha || x.Distance != y.Distance || x.Edge != y.Edge
                || x.Position != y.Position || x.End != y.End || x.Radius != y.Radius || !x.Planes.AsSpan().SequenceEqual(y.Planes))
                return false;
        }

        return true;
    }

    /// <summary>
    /// A world replaced: the volumes are the file's again.
    /// </summary>
    internal void Forget()
    {
        _handle = null;
        if (!Edited) return;

        _volumes = null;
        Edited = false;
        Show();
    }

    /// <summary>
    /// The fog file a game save holds, for the world just loaded.
    /// </summary>
    internal void Replay(byte[] file)
    {
        _volumes = [.. FogFeatures.Read(file)];
        Changed();
    }

    #endregion
}
