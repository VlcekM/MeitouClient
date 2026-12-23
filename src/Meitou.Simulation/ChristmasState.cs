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
    /// Speed limit in km/h.
    /// </summary>
    public const int MaxSpeed = 500;

    /// <summary>
    /// Highest selectable ground clearance in metres.
    /// </summary>
    public const int MaxAltitude = 500;

    /// <summary>
    /// Tow team layout in local model units, also used to sample terrain ahead.
    /// </summary>
    public const int Rows = 3, FirstPair = 40, PairSpacing = 32;

    /// <summary>
    /// Selected cruise speed in km/h.
    /// </summary>
    public int SpeedKmh { get; init; } = 55;

    /// <summary>
    /// Target clearance in metres. Zero parks the mounted sleigh.
    /// </summary>
    public int Altitude { get; init; } = 10;

    /// <summary>
    /// Serial for one-shot Santa calls.
    /// </summary>
    public int Laugh { get; init; }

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
    /// Requested speed or altitude.
    /// </summary>
    public int Value { get; init; }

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

        if (Rider is { } pilot && world.Christmas.Rider == pilot)
        {
            var flight = world.Christmas;
            world.Christmas = Part switch
            {
                "speed" => flight with { SpeedKmh = Math.Clamp(Value, 0, ChristmasState.MaxSpeed) },
                "altitude" => flight with { Altitude = Math.Clamp(Value, 0, ChristmasState.MaxAltitude) },
                "laugh" => flight with { Laugh = flight.Laugh + 1 },
                _ => flight,
            };

            return;
        }

        int mask = ChristmasState.Part(Part);
        if (!On && (mask & ChristmasState.Sleigh) != 0) world.Sleigh.Land(world);

        var state = world.Christmas;
        world.Christmas = state with { Parts = On ? state.Parts | mask : state.Parts & ~mask };
    }
}
