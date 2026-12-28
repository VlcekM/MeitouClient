using System.Numerics;
using System.Text;
using Meitou.Data.World;

namespace Meitou.Simulation.Ground;

/// <summary>
/// Replaces the world's placed fog volumes (<c>fogfeatures.dat</c> overrides) from the level editor's Terrain Fog tool
/// (docs/game/level-editor.md): replicated to every multiplayer client and persisted in <c>meitou-level-edits/fogfeatures.dat</c>.
/// </summary>
public sealed record DebugSetFogVolumes(IReadOnlyList<FogFeature> Volumes) : SimCommand;

/// <summary>
/// The world's placed fog volume overrides (level editor Terrain Fog, docs/game/level-editor.md): set by <see cref="DebugSetFogVolumes"/> in the
/// serial inputs, replicated in <see cref="WorldSnapshot.FogVolumeEdits"/>, hashed, and kept in the save's
/// <c>meitou-level-edits/fogfeatures.dat</c>. Null while unedited (the game reads the install's <c>fogfeatures.dat</c>).
/// </summary>
public sealed class WorldFogVolumes
{
    /// <summary>
    /// Maximum fog volumes accepted in a single world override.
    /// </summary>
    public const int MaxVolumes = 512;

    /// <summary>
    /// Maximum UTF-8 byte length of a fog volume's name.
    /// </summary>
    public const int MaxNameBytes = 255;

    /// <summary>
    /// The edited fog volumes currently in force; null when unedited (install's <c>fogfeatures.dat</c> applies).
    /// </summary>
    public IReadOnlyList<FogFeature>? Edits { get; private set; }

    /// <summary>
    /// How often <see cref="Edits"/> changed (volumes edited or a save loaded): the snapshot's revision.
    /// </summary>
    public long Revision { get; private set; }

    /// <summary>
    /// Whether the fog volumes have been overridden from the install's file.
    /// </summary>
    public bool Any => Edits is not null;

    /// <summary>
    /// Applies every <see cref="DebugSetFogVolumes"/> command among <paramref name="commands"/>, in order. Serial phases only.
    /// </summary>
    internal void Take(IReadOnlyList<SimCommand> commands)
    {
        bool changed = false;
        foreach (var command in commands)
        {
            if (command is not DebugSetFogVolumes set || set.Volumes.Count > MaxVolumes) continue;

            Edits = CleanVolumes(set.Volumes);
            changed = true;
        }

        if (changed) Revision++;
    }

    /// <summary>
    /// Adds the edited fog volumes to the state hash.
    /// </summary>
    internal void Hash(ref StateHasher hasher)
    {
        if (Edits is not { } list) return;

        hasher.Add(list.Count);
        foreach (var v in list)
        {
            hasher.Add(v.Name.Length);
            foreach (char c in v.Name) hasher.Add((int)c);
            hasher.Add((int)v.Type);
            hasher.Add(v.Colour);
            hasher.Add(v.Alpha);
            hasher.Add(v.Distance);
            hasher.Add(v.Edge);
            hasher.Add(v.Position);
            hasher.Add(v.End);
            hasher.Add(v.Radius);
            hasher.Add(v.Planes.Length);
            foreach (var p in v.Planes)
            {
                hasher.Add(p.X);
                hasher.Add(p.Y);
                hasher.Add(p.Z);
                hasher.Add(p.W);
            }
        }
    }

    /// <summary>
    /// Writes the edited volumes as a <c>fogfeatures.dat</c> binary (<see cref="FogFeatures.Write"/>), or null when unedited.
    /// </summary>
    public byte[]? Write() => Edits is { } list ? FogFeatures.Write(list) : null;

    /// <summary>
    /// Replaces the edited volumes with those stored in <paramref name="file"/> (null clears the override); false when the file cannot be read.
    /// </summary>
    public bool Load(byte[]? file)
    {
        if (file is null)
        {
            Edits = null;
            Revision++;
            return true;
        }

        try
        {
            var read = FogFeatures.Read(file);
            if (read.Count > MaxVolumes)
            {
                Edits = null;
                Revision++;
                return false;
            }

            Edits = CleanVolumes(read);
            Revision++;
            return true;
        }
        catch (Exception)
        {
            Edits = null;
            Revision++;
            return false;
        }
    }

    /// <summary>
    /// Validates and clones fog volumes so malformed commands cannot introduce NaNs, unsupported types or wrong plane counts.
    /// </summary>
    static IReadOnlyList<FogFeature> CleanVolumes(IReadOnlyList<FogFeature> raw)
    {
        if (raw.Count == 0) return [];

        var list = new List<FogFeature>(raw.Count);
        foreach (var v in raw)
        {
            if (v.Type is not (FogFeatureType.Sphere or FogFeatureType.Beam or FogFeatureType.Block)) continue;
            if (v.Name is null || Encoding.UTF8.GetByteCount(v.Name) > MaxNameBytes) continue;
            if (!Finite(v.Colour) || !float.IsFinite(v.Alpha) || !float.IsFinite(v.Distance) || !float.IsFinite(v.Edge)
                || !Finite(v.Position) || !Finite(v.End) || !float.IsFinite(v.Radius))
                continue;

            Vector4[] planes;
            if (v.Type == FogFeatureType.Block)
            {
                if (v.Planes is not { Length: 7 } || !AllFinite(v.Planes)) continue;
                planes = [.. v.Planes];
            }
            else
            {
                planes = [];
            }

            list.Add(v with { Planes = planes });
        }

        return list;
    }

    /// <summary>
    /// Whether every component of <paramref name="v"/> is finite.
    /// </summary>
    static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    /// <summary>
    /// Whether every plane of <paramref name="planes"/> has finite components.
    /// </summary>
    static bool AllFinite(Vector4[] planes)
    {
        foreach (var p in planes)
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z) || !float.IsFinite(p.W)) return false;

        return true;
    }
}
