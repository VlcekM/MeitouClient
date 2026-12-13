namespace Meitou.Simulation.Population;

/// <summary>
/// What a player town's level is worked out from (<c>FUN_14048c200</c>, <see cref="TownLevels.Count"/>): its buildings with an interior that are
/// neither a wall nor a gate, its turrets, its gates and the highest research bench <c>tech level</c> among them; and the level they give
/// (<see cref="Level"/>). The thresholds are the least that meets each test, so the town panel's tier tooltip shows them as they are.
/// </summary>
public readonly record struct TownLevelCounts(int Houses, int Turrets, int Gates, int Research)
{
    /// <summary>
    /// Level 1's least research bench tech level, buildings with an interior and turrets (any one of them, or a gate).
    /// </summary>
    public const int Level1Research = 2, Level1Houses = 2, Level1Turrets = 4;

    /// <summary>
    /// Level 2's and level 3's least research bench tech level and buildings with an interior (level 2 a gate and any one of research, houses and
    /// <see cref="Level2Turrets"/>; level 3 a gate and all of research, houses and <see cref="Level3Turrets"/>).
    /// </summary>
    public const int UpperResearch = 4, UpperHouses = 5;

    /// <summary>
    /// Level 2's least turrets.
    /// </summary>
    public const int Level2Turrets = 5;

    /// <summary>
    /// Level 3's least turrets.
    /// </summary>
    public const int Level3Turrets = 7;

    /// <summary>
    /// The town's level (Verified by code): 1 with a gate or any of the level 1 tests met; with a gate, 2 when any of the upper tests is met, 3 when
    /// research, houses and the level 3 turrets all are.
    /// </summary>
    public int Level
    {
        get
        {
            bool gate = Gates > 0;
            bool research = Research >= UpperResearch;
            bool houses = Houses >= UpperHouses;
            if (gate && research && houses && Turrets >= Level3Turrets) return 3;
            if (gate && (research || houses || Turrets >= Level2Turrets)) return 2;

            return gate || Research >= Level1Research || Houses >= Level1Houses || Turrets >= Level1Turrets ? 1 : 0;
        }
    }
}
