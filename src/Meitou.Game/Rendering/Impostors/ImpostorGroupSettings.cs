using Meitou.Data.World;

namespace Meitou.Game.Rendering.Impostors;

/// <summary>
/// Mutually exclusive groups of foliage meshes for the impostor controls, in settings-row order.
/// </summary>
internal enum ImpostorGroup
{
    /// <summary>
    /// Plants and trees, including foliage meshes from the grass folder.
    /// </summary>
    Vegetation,
    /// <summary>
    /// Rocks and natural formations.
    /// </summary>
    Rocks,
    /// <summary>
    /// Ruined building meshes.
    /// </summary>
    Ruins,
    /// <summary>
    /// Debris, scenery and other mesh paths.
    /// </summary>
    Debris,
    /// <summary>
    /// Meshes associated with a resource building, regardless of their asset folder.
    /// </summary>
    Resources,
}

/// <summary>
/// The per-group impostor toggles shared by the residency plan and drawing.
/// </summary>
internal sealed class ImpostorGroupSettings
{
    /// <summary>
    /// Each group's enabled state.
    /// </summary>
    readonly bool[] _enabled = Enumerable.Repeat(true, Enum.GetValues<ImpostorGroup>().Length).ToArray();

    /// <summary>
    /// Changes when a toggle moves, so the residency planner rescans on the next update.
    /// </summary>
    public int Revision { get; private set; }

    /// <summary>
    /// The group of a foliage record. Resource buildings take precedence over the asset folder.
    /// </summary>
    public static ImpostorGroup Classify(FoliageMesh mesh)
    {
        if (mesh.BuildingType is not null) return ImpostorGroup.Resources;

        string path = "/" + mesh.MeshPath.Replace('\\', '/');
        if (FoliageSizes.IsVegetation(path) || InFolder(path, "foliage/grass")) return ImpostorGroup.Vegetation;
        if (InFolder(path, "Assets/Rocks") || InFolder(path, "foliage/rocks")) return ImpostorGroup.Rocks;
        if (InFolder(path, "Assets/Buildings")) return ImpostorGroup.Ruins;

        return ImpostorGroup.Debris;
    }

    /// <summary>
    /// Whether a normalised path is under a game asset folder (case-insensitive, including relative paths).
    /// </summary>
    static bool InFolder(string path, string folder) => path.Contains("/" + folder + "/", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether impostors are enabled for the group.
    /// </summary>
    public bool Enabled(ImpostorGroup group) => _enabled[(int)group];

    /// <summary>
    /// Changes whether the group can use impostors.
    /// </summary>
    public void SetEnabled(ImpostorGroup group, bool enabled)
    {
        if (_enabled[(int)group] == enabled) return;

        _enabled[(int)group] = enabled;
        Revision++;
    }
}
