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
    /// Extra costume options. The headpieces occupy the same slot.
    /// </summary>
    public const int Trousers = 512, Wreath = 1024, Tengu = 2048, Headwear = Hats | Wreath | Tengu, Clothing = Jacket | Trousers;

    /// <summary>
    /// Available seasonal switches.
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
        "trousers" => Trousers,
        "wreath" => Wreath,
        "tengu" => Tengu,
        "all" => Headwear | Beards | Gifts | Tree | Snowman | Lights | Sleigh | Belly | Clothing,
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
    /// Individual wardrobe choices. Unspecified parts follow the current role.
    /// </summary>
    public IReadOnlyList<ChristmasOutfit> Outfits { get; init; } = [];

    /// <summary>
    /// Whether the named character wears this part. The belly and clothing default to the pilot only.
    /// </summary>
    public bool Wears(CharacterId id, int part)
    {
        if (!Has(part)) return false;

        foreach (var choice in Outfits)
            if (choice.Character == id && (choice.Specified & part) != 0) return (choice.Enabled & part) != 0;

        return part switch
        {
            Wreath or Tengu => false,
            Belly or Jacket or Trousers => id == Rider,
            _ => true,
        };
    }

    /// <summary>
    /// Player factions opting out of costumes.
    /// </summary>
    public IReadOnlyList<int> Undressed { get; init; } = [];

    /// <summary>
    /// Whether a decoration is active.
    /// </summary>
    public bool Has(int part) => (Parts & part) != 0;
}

/// <summary>
/// Per-character switches survive changes of equipment and pilot within this session.
/// </summary>
public readonly record struct ChristmasOutfit(CharacterId Character, int Specified, int Enabled);

/// <summary>
/// A player may only dress a humanoid belonging to the issuing faction.
/// </summary>
public sealed record ChristmasCostume(bool On) : SimCommand
{
    /// <summary>
    /// Target including its generation.
    /// </summary>
    public CharacterId? Character { get; init; }

    /// <summary>
    /// One inventory checkbox.
    /// </summary>
    public int Part { get; init; }

    /// <summary>
    /// Recheck ownership and merge only the chosen bit, leaving other defaults intact.
    /// </summary>
    internal void Apply(World world, Player.PlayerSeat seat)
    {
        var state = world.Christmas;
        if (Character is not { } id || !state.Has(Part)) return;
        if (Part is not (ChristmasState.Hats or ChristmasState.Beards or ChristmasState.Belly or ChristmasState.Jacket
            or ChristmasState.Trousers or ChristmasState.Wreath or ChristmasState.Tengu)) return;
        if (!world.Characters.TryResolveNext(id, out int slot)) return;
        if (world.Characters.Cold(slot) is not { IsPlayer: true, Animal: null } || !seat.MayOrder(world.Characters, id)) return;

        var outfits = state.Outfits.Where(o => o.Character != id && world.Characters.TryResolveNext(o.Character, out _)).ToList();
        var previous = state.Outfits.FirstOrDefault(o => o.Character == id);
        int changed = On && (Part & ChristmasState.Headwear) != 0 ? ChristmasState.Headwear : Part;
        int enabled = (previous.Enabled & ~changed) | (On ? Part : 0);
        outfits.Add(new ChristmasOutfit(id, previous.Specified | changed, enabled));
        world.Christmas = state with { Outfits = outfits.ToArray() };
    }
}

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
        if (!world.Christmas.Has(ChristmasState.Sleigh)) return;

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
        }
    }
}
