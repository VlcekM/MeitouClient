using System.Numerics;

namespace Meitou.Modding;

/// <summary>
/// The drawn water's surface over a point (<see cref="ModContext.WaterAt"/>, docs/modding.md "Water surface"): its <c>Height</c> (world units),
/// its <c>Fold</c> (1 − the Jacobian of the open waves' sideways motion: 0 on a flat or gently sloping sea, 1 where the surface folds over) and
/// its <c>Drift</c>, how far the open waves carry it sideways there (world x and z, units), and its <c>Heading</c>, the way the open waves
/// travel there (world x and z, a unit vector; zero where there are none).
/// </summary>
public readonly record struct WaterSample(float Height, float Fold, Vector2 Drift, Vector2 Heading);
