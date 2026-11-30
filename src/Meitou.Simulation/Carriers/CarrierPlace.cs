using System.Numerics;

namespace Meitou.Simulation.Carriers;

/// <summary>
/// Where a character stands on a carrier's closed floor (docs/modding.md "Carriers"; Meitou's): <see cref="CharacterCold.Aboard"/>. The owning mod
/// carries and walks it there each tick; meanwhile it asks for no path, is not separated from others, and its movement only shows the walk the mod
/// gave it (<see cref="Walk"/>). A fighter does not reach across into or out of a carrier's closed floor. A mod may derive its own place from it.
/// </summary>
/// <param name="carrier">The carrier's id.</param>
public class CarrierPlace(CarrierId carrier)
{
    /// <summary>
    /// The carrier's id.
    /// </summary>
    public CarrierId Carrier { get; } = carrier;

    /// <summary>
    /// Its walk over the floor in the world's directions (units/s, the carrier's own motion left out): what its movement shows next tick.
    /// </summary>
    public Vector3 Walk { get; set; }
}

/// <summary>
/// A building carried by a carrier (docs/modding.md "Carriers"; Meitou's): <see cref="Construction.BuildSite.Carried"/>. The owning mod moves it
/// (<see cref="Construction.BuildingRegistry.Move"/>); the snapshot names the carrier and the place, so the host can draw it with the carrier.
/// </summary>
/// <param name="Carrier">The carrier's id.</param>
/// <param name="Local">Where it stands in the carrier's space.</param>
/// <param name="Turn">Its turn in the carrier's space.</param>
public sealed record CarriedSite(CarrierId Carrier, Vector3 Local, Quaternion Turn);
