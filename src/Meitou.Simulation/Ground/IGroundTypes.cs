using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Simulation.Ground;

/// <summary>
/// What the ground is made of at a point (docs/modding.md "Ground types"; Meitou's): the host answers from the biome and overlay maps and the
/// buildings' floor materials, as the footsteps read them (<see cref="StandardSystemOptions.GroundTypes"/>). Called on the simulation's serial
/// phases, so the host's answer must be safe on its thread.
/// </summary>
public interface IGroundTypes
{
    /// <summary>
    /// The terrain's type at (<paramref name="x"/>, <paramref name="z"/>), or null while the maps it needs are still loading.
    /// </summary>
    GroundType? Terrain(float x, float z);

    /// <summary>
    /// The terrain's type at (<paramref name="x"/>, <paramref name="z"/>) where its surface is <paramref name="steepness"/> steep (1 − the normal's
    /// up), what a wheel stands on: the biome's slope layer where it is drawn at least half; by default as <see cref="Terrain(float,
    /// float)"/>.
    /// </summary>
    GroundType? Terrain(float x, float z, float steepness) => Terrain(x, z);

    /// <summary>
    /// The type of the building floor at <paramref name="point"/>: its building's <c>interior material</c> when <paramref name="inside"/> (the point
    /// is in a building's interior navmesh), else its <c>exterior material</c>; null for none known.
    /// </summary>
    GroundType? Building(Vector3 point, bool inside);
}

/// <summary>
/// The stand-in without a host: dirt everywhere, concrete on buildings (the data's default exterior material).
/// </summary>
public sealed class PlainGround : IGroundTypes
{
    /// <summary>
    /// Dirt.
    /// </summary>
    public GroundType? Terrain(float x, float z) => GroundType.Dirt;

    /// <summary>
    /// Concrete.
    /// </summary>
    public GroundType? Building(Vector3 point, bool inside) => GroundType.Concrete;
}
