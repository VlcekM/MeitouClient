using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Game.Rendering.Objects;

/// <summary>
/// The world's buildings as the game asks about them, drawn or not: their indoor volumes and floors, the pick rays that meet them, and the runtime
/// placements that change them. The object renderer answers in a drawn run, <see cref="HeadlessObjects"/> in a <c>--no-gpu</c> one
/// (docs/launch-options.md "Without a GPU").
/// </summary>
interface IObjectSpace
{
    /// <summary>
    /// The buildings in the interior view: placement id to the viewed floor (<see cref="WorldObjectRenderer.InteriorView"/>). Set by the game each
    /// frame.
    /// </summary>
    IReadOnlyDictionary<string, int> InteriorView { get; set; }

    /// <summary>
    /// The player buildings on a carrier cut away from view, by placement id: picks do not meet them. Set by the game each frame.
    /// </summary>
    IReadOnlySet<string> HiddenCarrierSites { get; set; }

    /// <summary>
    /// Placement id of the building whose surroundings are hidden this frame, or null: while set, floor and face picks meet only it.
    /// </summary>
    string? HiddenSurfaceBuilding { get; set; }

    /// <summary>
    /// The sites under construction: placement id to the look's <c>f</c> (docs/game/buildings-production.md "Construction look").
    /// </summary>
    IReadOnlyDictionary<string, float>? Construction { get; set; }

    /// <summary>
    /// The indoor volume of a loaded building that contains <paramref name="p"/> (widened by <paramref name="margin"/>), or null.
    /// </summary>
    InteriorVolume? InteriorAt(Vector3 p, float margin = 0);

    /// <summary>
    /// Every loaded building's indoor volume.
    /// </summary>
    IEnumerable<InteriorVolume> LoadedInteriors();

    /// <summary>
    /// The loaded volume of <paramref name="volume"/>'s building (the same, or its zone's re-laid one), or null once it is gone.
    /// </summary>
    InteriorVolume? LoadedInterior(InteriorVolume volume);

    /// <summary>
    /// The indoor volume or gateway hull of a loaded building straight above or below a ground point, the highest when several overlap; or null.
    /// </summary>
    InteriorVolume? InteriorUnder(float x, float z);

    /// <summary>
    /// The loaded volume of a building or one of its layout objects (building id / item id), or null; includes ruins when <paramref name="ruins"/> is set.
    /// </summary>
    InteriorVolume? InteriorFor(string placementId, bool ruins = false);

    /// <summary>
    /// The loaded volume of the building named by <paramref name="parent"/> (a site id or a level building's bare instance id), nearest to
    /// <paramref name="near"/>; or null.
    /// </summary>
    InteriorVolume? ContainerFor(string parent, Vector3 near);

    /// <summary>
    /// The GroundType of the building floor under <paramref name="feet"/> (its interior material when <paramref name="inside"/>), or -1.
    /// </summary>
    int FloorMaterialUnder(Vector3 feet, bool inside);

    /// <summary>
    /// The highest ordinary floor part of any building at a point, on floors up to <paramref name="floorOf"/> of its placement key; or null.
    /// </summary>
    float? FloorHeightAt(float x, float z, Func<string, int> floorOf);

    /// <summary>
    /// The highest map feature surface at a point at or under <paramref name="top"/>, or null.
    /// </summary>
    float? FeatureHeightBelow(float x, float z, float top);

    /// <summary>
    /// The nearest loaded building's floor a ray meets on floors up to <paramref name="floor"/>, with the building, ruins included (the build
    /// ghost's: the building it stands in), and the floor of the part met (the ghost's floor); or null.
    /// </summary>
    (Vector3 Position, InteriorVolume Room, int Floor)? FloorHit(Vector3 origin, Vector3 direction, int floor, float maxDistance);

    /// <summary>
    /// <see cref="FloorHit"/>'s position without the ruins: the movement destination on a building, before the terrain.
    /// </summary>
    Vector3? MoveHit(Vector3 origin, Vector3 direction, int floor, float maxDistance);

    /// <summary>
    /// The nearest distance at which the ray meets a loaded building's collision on a face nobody stands on, or null.
    /// </summary>
    float? FaceHit(Vector3 origin, Vector3 direction, int floor, float maxDistance);

    /// <summary>
    /// The nearest distance at which the ray meets a building of <see cref="InteriorView"/> on a floor it shows, or null.
    /// </summary>
    float? ShownInteriorHit(Vector3 origin, Vector3 direction, float maxDistance);

    /// <summary>
    /// A building the player placed (or replaced in place) joins its zone.
    /// </summary>
    void AddRuntime(BuildingPlacement placement);

    /// <summary>
    /// A placed building (or a town house's override) is gone.
    /// </summary>
    void RemoveRuntime(string instanceId);

    /// <summary>
    /// The level editor cleared a level-data building (<paramref name="on"/> false: put it back).
    /// </summary>
    void SetCleared(BuildingPlacement placement, bool on);

    /// <summary>
    /// The map features of a zone changed (the level editor): the zone is laid out again.
    /// </summary>
    void FeaturesChanged(ZoneCoordinate zone);

    /// <summary>
    /// Forgets every runtime building (a loaded save replaces the world).
    /// </summary>
    void ClearRuntime();
}
