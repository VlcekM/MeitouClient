namespace Meitou.Simulation;

/// <summary>
/// Cosmetics for a world session. The mounted character's world position drives the sleigh and its team.
/// </summary>
public sealed record ChristmasState
{
    /// <summary>
    /// Each part can be turned off separately.
    /// </summary>
    public const int Hats = 1, Beards = 2, Gifts = 4, Tree = 8, Snowman = 16, Lights = 32, Sleigh = 64, Belly = 128, Jacket = 256;

    /// <summary>
    /// Names accepted by the developer console.
    /// </summary>
    public static int Part(string name) => name switch
    {
        "hats" => Hats,
        "beards" => Beards,
        "gifts" => Gifts,
        "tree" => Tree,
        "snowman" => Snowman,
        "lights" => Lights,
        "sleigh" => Sleigh,
        "belly" => Belly,
        "jacket" => Jacket,
        "all" => Hats | Beards | Gifts | Tree | Snowman | Lights | Sleigh | Belly | Jacket,
        _ => 0,
    };

    /// <summary>
    /// Active decorations.
    /// </summary>
    public int Parts { get; init; }

    /// <summary>
    /// Character carrying the sleigh, including generation to avoid reuse after removal.
    /// </summary>
    public CharacterId? Rider { get; init; }

    /// <summary>
    /// Player factions opting out of costumes.
    /// </summary>
    public IReadOnlyList<int> Undressed { get; init; } = [];

    /// <summary>
    /// Whether a decoration is active.
    /// </summary>
    public bool Has(int part) => (Parts & part) != 0;

    /// <summary>
    /// Changes only the issuing seat's faction.
    /// </summary>
    internal ChristmasState Dress(int faction, bool on)
    {
        if (faction < 0 || Undressed.Contains(faction) != on) return this;

        return this with { Undressed = on ? [.. Undressed.Where(f => f != faction)] : [.. Undressed, faction] };
    }
}

/// <summary>
/// Opt the issuing faction into or out of costumes.
/// </summary>
public sealed record ChristmasCostume(bool On) : SimCommand;

/// <summary>
/// Server-gated session controls. A spawn assigns the single sleigh to the specified player character.
/// </summary>
public sealed record DebugChristmas(string Part, bool On, CharacterId? Rider) : DebugCommand
{
    /// <summary>
    /// Recheck the target against the simulation when the command arrives.
    /// </summary>
    internal void Apply(World world)
    {
        if (Part == "ride")
        {
            if (On && Rider is { } id) world.Sleigh.Mount(world, id);
            else if (!On) world.Sleigh.Land(world);

            return;
        }

        int mask = ChristmasState.Part(Part);
        if (!On && (mask & ChristmasState.Sleigh) != 0) world.Sleigh.Land(world);

        var state = world.Christmas;
        world.Christmas = state with { Parts = On ? state.Parts | mask : state.Parts & ~mask };
    }
}
