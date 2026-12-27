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
/// The group controls shared by the impostor residency plan and drawing. Automatic distances use the existing size-class rule.
/// </summary>
internal sealed class ImpostorGroupSettings
{
    /// <summary>
    /// The first slider position (automatic), the explicit distance range and the step in ground units.
    /// </summary>
    public const float AutomaticDistance = 450, MinDistance = 500, MaxDistance = 40000, DistanceStep = 50;

    /// <summary>
    /// All groups in settings-row order.
    /// </summary>
    public static readonly ImpostorGroup[] Groups = Enum.GetValues<ImpostorGroup>();

    /// <summary>
    /// Each group's enabled state.
    /// </summary>
    readonly bool[] _enabled = Enumerable.Repeat(true, Groups.Length).ToArray();
    /// <summary>
    /// Each group's distance override (automatic by default).
    /// </summary>
    readonly float[] _distances = Enumerable.Repeat(AutomaticDistance, Groups.Length).ToArray();

    /// <summary>
    /// Changes when a control moves, so the residency planner rescans on the next update.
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

    /// <summary>
    /// The group's slider value, including the automatic position.
    /// </summary>
    public float Distance(ImpostorGroup group) => _distances[(int)group];

    /// <summary>
    /// Sets a group's transition override, rounding it to a slider position.
    /// </summary>
    public void SetDistance(ImpostorGroup group, float value)
    {
        if (!float.IsFinite(value)) return;

        value = Math.Clamp(MathF.Round(value / DistanceStep) * DistanceStep, AutomaticDistance, MaxDistance);
        if (_distances[(int)group] == value) return;

        _distances[(int)group] = value;
        Revision++;
    }

    /// <summary>
    /// Resolves the group's base distance from its override or the existing size-class distance.
    /// </summary>
    public float DistanceFor(ImpostorGroup group, float inherited)
    {
        float distance = Distance(group);
        return distance < MinDistance ? inherited : distance;
    }

    /// <summary>
    /// A conservative lower bound on every base transition, for the residency scan's zone rejection.
    /// </summary>
    public float ShortestDistance(float inherited) => Groups.Aggregate(inherited,
        (distance, group) => Math.Min(distance, DistanceFor(group, inherited)));
}
