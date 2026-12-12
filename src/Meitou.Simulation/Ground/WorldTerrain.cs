using Meitou.Data.Save;
using Meitou.Data.World;

namespace Meitou.Simulation.Ground;

/// <summary>
/// Puts <see cref="Patch"/> in force (docs/game/terrain-patches.md): in place of the world's patch of its id, else over every other. Applied at its
/// tick, or between ticks while the game is paused, as the interface's commands are.
/// </summary>
public sealed record SetTerrainPatch(TerrainPatch Patch) : SimCommand;

/// <summary>
/// Takes the world's patch <see cref="Id"/> out of force (docs/game/terrain-patches.md): the ground under it shows again. Applied as
/// <see cref="SetTerrainPatch"/> is.
/// </summary>
public sealed record RemoveTerrainPatch(string Id) : SimCommand;

/// <summary>
/// The world's terrain patches (docs/game/terrain-patches.md; Meitou's): raw heightmap samples that stand in for the ground's, set by
/// <see cref="SetTerrainPatch"/> and <see cref="RemoveTerrainPatch"/> in the serial inputs, hashed, and kept with the save
/// (<see cref="SaveTerrainPatches"/>). The world in play publishes them to the layer every heightmap reader follows (<see cref="PublishTo"/>), so the
/// ground, the navmesh and the drawn terrain take them up, and moves the characters standing on the ground a change moves (<see cref="MoveStanding"/>).
/// </summary>
public sealed class WorldTerrain
{
    /// <summary>
    /// The most patches a world holds; a patch past it is not set.
    /// </summary>
    public const int MaxPatches = SaveTerrainPatches.MaxPatches;

    /// <summary>
    /// The patches in force, oldest first.
    /// </summary>
    public TerrainPatches Patches
    {
        get;
        private set
        {
            field = value;
            Revision++;
        }
    } = TerrainPatches.Empty;

    /// <summary>
    /// How often <see cref="Patches"/> was replaced (a patch set or removed, a save loaded): the snapshot's revision of the patches.
    /// </summary>
    public long Revision { get; private set; }

    /// <summary>
    /// The layer the patches are published to, or null while the world is not the one in play.
    /// </summary>
    public TerrainEditLayer? Layer { get; private set; }

    /// <summary>
    /// Whether any patch is in force.
    /// </summary>
    public bool Any => !Patches.IsEmpty;

    /// <summary>
    /// How near the ground under it a character must stand to be moved with it when a patch changes that ground: the navmesh's
    /// <see cref="Navigation.NavmeshWalkability.StandRise"/>, as near as a surface counts as the one a character stands on. One further off stands on
    /// a floor or is in the air, and stays.
    /// </summary>
    public const float StandSlack = Navigation.NavmeshWalkability.StandRise;

    /// <summary>
    /// The ground's height at world X/Z under the given patches, over the heightmap as the world was made (the host's, from the install's file): what
    /// the world reads to move the characters standing on ground a patch changes (<see cref="MoveStanding"/>). Null moves none. Set by the host for
    /// the world in play.
    /// </summary>
    public Func<float, float, TerrainPatches, float>? Ground { get; set; }

    /// <summary>
    /// Publishes the patches to <paramref name="layer"/> now and on every change (the world in play's, <see cref="TerrainEditLayer.Shared"/>); null
    /// stops publishing.
    /// </summary>
    public void PublishTo(TerrainEditLayer? layer)
    {
        Layer = layer;
        layer?.Publish(Patches);
    }

    /// <summary>
    /// Applies the terrain commands among <paramref name="commands"/>, in order, and publishes the patches when they changed. Serial phases only.
    /// </summary>
    internal void Take(IReadOnlyList<SimCommand> commands)
    {
        var patches = Patches;
        foreach (var command in commands)
        {
            if (command is SetTerrainPatch set && (patches.Count < MaxPatches || patches.Find(set.Patch.Id) is not null))
                patches = patches.With(set.Patch);
            else if (command is RemoveTerrainPatch remove)
                patches = patches.Without(remove.Id);
        }

        if (ReferenceEquals(patches, Patches)) return;

        Patches = patches;
        Layer?.Publish(patches);
    }

    /// <summary>
    /// Moves every character standing on ground the change from <paramref name="before"/> to the patches in force moved (within
    /// <see cref="StandSlack"/> of it) by as much as that ground moved under it, so one standing still stays on it; a character on the move follows
    /// the navmesh once its zone is built again. Serial phases only, after <see cref="Take"/>; nothing without <see cref="Ground"/>.
    /// </summary>
    internal void MoveStanding(CharacterTable table, TerrainPatches before)
    {
        if (Ground is not { } ground || ReferenceEquals(before, Patches)) return;

        var changed = Patches.ChangedSince(before);
        for (int s = 0; s < table.HighWater; s++)
        {
            ref var n = ref table.Next[s];
            if (!n.Alive || !Under(changed, n.Position)) continue;

            var at = n.Position;
            float was = ground(at.X, at.Z, before);
            if (MathF.Abs(at.Y - was) > StandSlack) continue;

            n.Position = at with { Y = at.Y + ground(at.X, at.Z, Patches) - was };
        }
    }

    /// <summary>
    /// Whether the ground at <paramref name="at"/> reads a sample of <paramref name="rectangles"/> (heightmap samples, ends excluded): one of the
    /// four it is interpolated between lies in one.
    /// </summary>
    static bool Under(IReadOnlyList<(int Column0, int Row0, int Column1, int Row1)> rectangles, System.Numerics.Vector3 at)
    {
        var (column, row) = WorldLayout.ToSample(at.X, at.Z);
        foreach (var (column0, row0, column1, row1) in rectangles)
        {
            if (column > column0 - 1 && column < column1 && row > row0 - 1 && row < row1) return true;
        }

        return false;
    }

    /// <summary>
    /// Adds the patches to the state hash: their count and contents in order.
    /// </summary>
    internal void Hash(ref StateHasher hasher)
    {
        hasher.Add(Patches.Count);
        hasher.Add(Patches.Hash);
    }

    /// <summary>
    /// The save's terrain patch file (<see cref="SaveTerrainPatches"/>); null when no patch is in force.
    /// </summary>
    public byte[]? Write() => SaveTerrainPatches.Write(Patches);

    /// <summary>
    /// Puts in force the patches of a save's <paramref name="file"/> (none when null) and publishes them; false, leaving none, when it cannot be read.
    /// </summary>
    public bool Load(byte[]? file)
    {
        var read = SaveTerrainPatches.Read(file);
        Patches = read ?? TerrainPatches.Empty;
        Layer?.Publish(Patches);
        return read is not null;
    }
}
