namespace Meitou.Simulation;

/// <summary>
/// Cosmetics for a world session. The rider keeps the ordinary movement controller and collision hull.
/// </summary>
public sealed record ChristmasState
{
    /// <summary>
    /// Each part can be turned off separately.
    /// </summary>
    public const int Hats = 1, Beards = 2, Gifts = 4, Tree = 8, Snowman = 16, Lights = 32, Sleigh = 64, Belly = 128;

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
        "all" => Hats | Beards | Gifts | Tree | Snowman | Lights | Sleigh | Belly,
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
        var state = world.Christmas;
        if (Part == "ride")
        {
            if (On && (Rider is not { } id || !world.Characters.TryResolveNext(id, out int slot)
                || world.Characters.Cold(slot) is not { IsPlayer: true, Animal: null, DiedTick: < 0 })) return;

            world.Christmas = state with { Rider = On ? Rider : null, Parts = On ? state.Parts | ChristmasState.Sleigh : state.Parts };
            return;
        }

        int mask = ChristmasState.Part(Part);
        int parts = On ? state.Parts | mask : state.Parts & ~mask;
        world.Christmas = state with { Parts = parts, Rider = (parts & ChristmasState.Sleigh) != 0 ? state.Rider : null };
    }
}
