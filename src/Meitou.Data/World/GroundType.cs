namespace Meitou.Data.World;

/// <summary>
/// What a point of the ground is made of, as the original names it (docs/audio.md "Surface", <b>Verified</b>: the footsteps' name table): the BIOMES
/// records' five ground fields and the BUILDING <c>interior material</c> and <c>exterior material</c> hold these values.
/// </summary>
public enum GroundType : byte
{
    /// <summary>
    /// Sand (0).
    /// </summary>
    Sand = 0,
    /// <summary>
    /// Grass (1).
    /// </summary>
    Grass = 1,
    /// <summary>
    /// Concrete (2).
    /// </summary>
    Concrete = 2,
    /// <summary>
    /// Wood (3).
    /// </summary>
    Wood = 3,
    /// <summary>
    /// Metal (4).
    /// </summary>
    Metal = 4,
    /// <summary>
    /// Water (5).
    /// </summary>
    Water = 5,
    /// <summary>
    /// Mud (6).
    /// </summary>
    Mud = 6,
    /// <summary>
    /// Snow (7).
    /// </summary>
    Snow = 7,
    /// <summary>
    /// Dirt (8).
    /// </summary>
    Dirt = 8,
    /// <summary>
    /// Ash (9), Meitou's name: the original names no type past 8, yet some BIOMES layers hold this one, mostly ash (docs/audio.md "Surface").
    /// </summary>
    Ash = 9,
}
