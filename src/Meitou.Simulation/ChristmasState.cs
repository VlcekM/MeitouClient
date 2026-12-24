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
    /// The two skinned garments can be chosen independently.
    /// </summary>
    public const int Trousers = 512, Clothing = Jacket | Trousers;

    /// <summary>
    /// Local flight effects, sound and weather preferences.
    /// </summary>
    public const int Trails = 1024, Bells = 2048, Calls = 4096, Snow = 8192, Cloudy = 16384, Garru = 32768,
        Wardrobe = Hats | Beards | Belly | Clothing;

    /// <summary>
    /// Decorative lights on the Meitou menu and HUD.
    /// </summary>
    public const int UiLights = 65536;

    /// <summary>
    /// Seasonal main menu location and decorations.
    /// </summary>
    public const int AshlandsMenu = 131072;

    /// <summary>
    /// Foot height above the runners, shared by terrain sampling and the mounted pilot transform.
    /// </summary>
    public const float DeckHeight = 3.75f;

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
        "ui-lights" => UiLights,
        "ashlands-menu" => AshlandsMenu,
        "sleigh" => Sleigh,
        "belly" => Belly,
        "jacket" => Jacket,
        "trousers" => Trousers,
        "snow" => Snow,
        "cloudy" => Cloudy,
        "trails" => Trails,
        "bells" => Bells,
        "calls" => Calls,
        "garru" => Garru,
        "all" => Wardrobe | Gifts | Tree | Snowman | Lights | UiLights | AshlandsMenu | Sleigh | Trails | Bells | Calls | Snow | Cloudy | Garru,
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
    /// Distance from the centre line to either animal in a pair.
    /// </summary>
    internal const float PairOffset = 9;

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
    /// Seats on the upholstered bench, including the pilot.
    /// </summary>
    public const int Capacity = 2;

    /// <summary>
    /// Lateral displacement of the pilot from the deck centre. A solo pilot uses the middle of the bench.
    /// </summary>
    public float PilotOffset() => Rider.HasValue && Passengers.Count > 0 ? SeatOffset : 0;

    /// <summary>
    /// Distance from the bench centre to either seat when occupied by two riders.
    /// </summary>
    internal const float SeatOffset = 3.1f;

    /// <summary>
    /// A parked sleigh reserves its pilot seat even when a carried passenger is already aboard.
    /// </summary>
    public bool CanEmbark() => Rider is null || HasPassengerSpace();

    /// <summary>
    /// Only the side seat accepts a character transferred from a shoulder.
    /// </summary>
    public bool HasPassengerSpace() => Passengers.Count < Capacity - 1;

    /// <summary>
    /// Other riders in boarding order. The first takes the controls when the pilot leaves.
    /// </summary>
    public IReadOnlyList<CharacterId> Passengers { get; init; } = [];

    /// <summary>
    /// Deck transform while the sleigh is parked without a pilot.
    /// </summary>
    public Carriers.ModClipPose? Parked { get; init; }

    /// <summary>
    /// Whether this character occupies any seat.
    /// </summary>
    public bool Aboard(CharacterId id) => Rider == id || Passengers.Contains(id);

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
/// Saved per-character switches survive changes of equipment and pilot.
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
            or ChristmasState.Trousers)) return;
        if (!world.Characters.TryResolveNext(id, out int slot)) return;
        if (world.Characters.Cold(slot) is not { IsPlayer: true, Animal: null } || !seat.MayOrder(world.Characters, id)) return;

        // Offline players keep their suspended characters while another player changes clothes.
        var outfits = state.Outfits
            .Where(o => o.Character != id && world.Characters.TryResolveKept(o.Character, out _))
            .ToList();
        var previous = state.Outfits.FirstOrDefault(o => o.Character == id);
        int enabled = (previous.Enabled & ~Part) | (On ? Part : 0);
        outfits.Add(new ChristmasOutfit(id, previous.Specified | Part, enabled));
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
    /// Exact carried character seen by the admin when choosing the transfer. Rider identifies the carrier.
    /// </summary>
    public CharacterId? Carried { get; init; }

    /// <summary>
    /// Recheck the target against the simulation when the command arrives.
    /// </summary>
    internal void Apply(World world)
    {
        if (!world.Christmas.Has(ChristmasState.Sleigh)) return;

        if (Part == "ride" && !On)
        {
            world.Sleigh.Land(world);
            return;
        }

        if (Part == "unload")
        {
            if (Rider is { } passenger && world.Christmas.Passengers.Contains(passenger)) world.Sleigh.Disembark(world, passenger);
            return;
        }

        if (Part is "ride" or "embark" or "disembark" or "load")
        {
            if (Rider is not { } id || world.Players.SeatOf(this) is not { } seat || !seat.MayOrder(world.Characters, id)) return;

            if (Part == "load")
            {
                if (Carried is { } body) world.Sleigh.LoadPassenger(world, id, body);
            }
            else if (Part == "disembark") world.Sleigh.Disembark(world, id);
            else world.Sleigh.Mount(world, id, seat.Id, Part == "ride");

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
