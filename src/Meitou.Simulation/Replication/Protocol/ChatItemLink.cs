namespace Meitou.Simulation.Replication.Protocol;

/// <summary>
/// An item link embedded in a chat message (<see cref="ChatLine.Items"/>): where its text sits in the line and the item fields needed to show its
/// full tooltip on any client.
/// </summary>
/// <param name="Start">UTF-16 start index of the link text in <see cref="ChatLine.Text"/>.</param>
/// <param name="Length">UTF-16 length of the link text in <see cref="ChatLine.Text"/>.</param>
/// <param name="Record">The item's FCS record string id.</param>
/// <param name="Name">The item's base display name.</param>
/// <param name="Material">The item's material / weapon model record string id (empty when none).</param>
/// <param name="Company">The item's manufacturer or blueprint research record string id (empty when none).</param>
/// <param name="Quantity">Stack count.</param>
/// <param name="Weight">Unit weight.</param>
/// <param name="Quality">Item quality value (0..100 for food, medkits, ammo and trade goods).</param>
/// <param name="Level">Gear level (weapons, armour, crossbows and robotic limbs).</param>
/// <param name="Charges">Remaining charges.</param>
/// <param name="MaxCharges">Maximum charges.</param>
public sealed record ChatItemLink(int Start, int Length, string Record, string Name, string Material, string Company, int Quantity, float Weight,
    float Quality, int Level, float Charges, float MaxCharges)
{
    /// <summary>
    /// The smith who crafted the item (empty when none).
    /// </summary>
    public string Crafter { get; init; } = "";

    /// <summary>
    /// The clan of the smith as stamped when crafted (empty when none).
    /// </summary>
    public string CrafterClan { get; init; } = "";

    /// <summary>
    /// The players of the crafter's clan as stamped when crafted (empty when none).
    /// </summary>
    public string CrafterPlayers { get; init; } = "";

    /// <summary>
    /// Whether the item carries the <c>unique</c> flag.
    /// </summary>
    public bool Unique { get; init; }

    /// <summary>
    /// How many items a bag holds (-1 when not a bag).
    /// </summary>
    public int BagItems { get; init; } = -1;

    /// <summary>
    /// The faction record id whose uniform this piece is (empty when none).
    /// </summary>
    public string Uniform { get; init; } = "";

    /// <summary>
    /// The item's code-mod marks as stored (empty when none).
    /// </summary>
    public string Tags { get; init; } = "";

    /// <summary>
    /// Upright inventory footprint width in cells (for weapon slot comparison).
    /// </summary>
    public int Width { get; init; }

    /// <summary>
    /// Upright inventory footprint height in cells (for weapon slot comparison).
    /// </summary>
    public int Height { get; init; }

    /// <summary>
    /// Builds a <see cref="ChatItemLink"/> from <paramref name="item"/> covering [<paramref name="start"/>, <paramref name="start"/> +
    /// <paramref name="length"/>).
    /// </summary>
    public static ChatItemLink FromItem(InventoryItemView item, int start, int length) =>
        new(start, length, item.Record, item.Name, item.Material, item.Company, item.Quantity, item.Weight, item.Quality, item.Level, item.Charges,
            item.MaxCharges)
        {
            Crafter = item.Crafter,
            CrafterClan = item.CrafterClan,
            CrafterPlayers = item.CrafterPlayers,
            Unique = item.Unique,
            BagItems = item.BagItems,
            Uniform = item.Uniform,
            Tags = item.Tags,
            Width = item.Rotated ? item.Height : item.Width,
            Height = item.Rotated ? item.Width : item.Height,
        };

    /// <summary>
    /// Converts this link to an <see cref="InventoryItemView"/> for full tooltip rendering.
    /// </summary>
    public InventoryItemView ToInventoryItemView() =>
        new(-1, Record, Name, "", 0, 0, Width, Height, Quantity, Weight, Quality)
        {
            Material = Material,
            Company = Company,
            Level = Level,
            Charges = Charges,
            MaxCharges = MaxCharges,
            Crafter = Crafter,
            CrafterClan = CrafterClan,
            CrafterPlayers = CrafterPlayers,
            Unique = Unique,
            BagItems = BagItems,
            Uniform = Uniform,
            Tags = Tags,
        };
}
