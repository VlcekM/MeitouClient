namespace Meitou.Data.Characters;

/// <summary>
/// A region of a person's body that worn items and code mods can hide (engine extension, docs/characters.md "Hidden body regions"). Each body
/// vertex belongs to at most one, from its heaviest bone and its bind position (+Z forward): the head, the neck, the trunk split at the spine into
/// front and back, the pelvis, and each arm and leg in three. Numbered from 0; <see cref="BodyRegions"/> holds bit 1 &lt;&lt; region.
/// </summary>
public enum BodyRegion
{
    /// <summary>
    /// The head's bones (the race's head LOCATIONAL_DAMAGE): face, skull and jaw.
    /// </summary>
    Head,
    /// <summary>
    /// <c>Bip01 Neck</c>.
    /// </summary>
    Neck,
    /// <summary>
    /// The upper trunk in front of the spine: <c>Bip01 Spine2</c>, the clavicles and any other trunk bone above <c>Bip01 Spine1</c>.
    /// </summary>
    ChestFront,
    /// <summary>
    /// The upper trunk behind the spine.
    /// </summary>
    ChestBack,
    /// <summary>
    /// The lower trunk in front of the spine: <c>Bip01 Spine</c> and <c>Bip01 Spine1</c>.
    /// </summary>
    BellyFront,
    /// <summary>
    /// The lower trunk behind the spine.
    /// </summary>
    LowerBack,
    /// <summary>
    /// <c>Bip01 Pelvis</c> and the skeleton's root.
    /// </summary>
    Pelvis,
    /// <summary>
    /// The left upper arm (<c>Bip01 L UpperArm</c>).
    /// </summary>
    LeftUpperArm,
    /// <summary>
    /// The left forearm (<c>Bip01 L Forearm</c>).
    /// </summary>
    LeftForearm,
    /// <summary>
    /// The left hand and its fingers (<c>Bip01 L Hand</c> and below).
    /// </summary>
    LeftHand,
    /// <summary>
    /// The right upper arm.
    /// </summary>
    RightUpperArm,
    /// <summary>
    /// The right forearm.
    /// </summary>
    RightForearm,
    /// <summary>
    /// The right hand and its fingers.
    /// </summary>
    RightHand,
    /// <summary>
    /// The left thigh (<c>Bip01 L Thigh</c>).
    /// </summary>
    LeftThigh,
    /// <summary>
    /// The left shin (<c>Bip01 L Calf</c>).
    /// </summary>
    LeftShin,
    /// <summary>
    /// The left foot and toes (<c>Bip01 L Foot</c> and below).
    /// </summary>
    LeftFoot,
    /// <summary>
    /// The right thigh.
    /// </summary>
    RightThigh,
    /// <summary>
    /// The right shin.
    /// </summary>
    RightShin,
    /// <summary>
    /// The right foot and toes.
    /// </summary>
    RightFoot,
}

/// <summary>
/// A set of <see cref="BodyRegion"/>s, bit 1 &lt;&lt; region (docs/characters.md "Hidden body regions"), with the groups a worn item's
/// <c>hide body</c> can name.
/// </summary>
[Flags]
public enum BodyRegions : uint
{
    /// <summary>
    /// No region.
    /// </summary>
    None = 0,
    /// <summary>
    /// <see cref="BodyRegion.Head"/>.
    /// </summary>
    Head = 1u << BodyRegion.Head,
    /// <summary>
    /// <see cref="BodyRegion.Neck"/>.
    /// </summary>
    Neck = 1u << BodyRegion.Neck,
    /// <summary>
    /// <see cref="BodyRegion.ChestFront"/>.
    /// </summary>
    ChestFront = 1u << BodyRegion.ChestFront,
    /// <summary>
    /// <see cref="BodyRegion.ChestBack"/>.
    /// </summary>
    ChestBack = 1u << BodyRegion.ChestBack,
    /// <summary>
    /// <see cref="BodyRegion.BellyFront"/>.
    /// </summary>
    BellyFront = 1u << BodyRegion.BellyFront,
    /// <summary>
    /// <see cref="BodyRegion.LowerBack"/>.
    /// </summary>
    LowerBack = 1u << BodyRegion.LowerBack,
    /// <summary>
    /// <see cref="BodyRegion.Pelvis"/>.
    /// </summary>
    Pelvis = 1u << BodyRegion.Pelvis,
    /// <summary>
    /// <see cref="BodyRegion.LeftUpperArm"/>.
    /// </summary>
    LeftUpperArm = 1u << BodyRegion.LeftUpperArm,
    /// <summary>
    /// <see cref="BodyRegion.LeftForearm"/>.
    /// </summary>
    LeftForearm = 1u << BodyRegion.LeftForearm,
    /// <summary>
    /// <see cref="BodyRegion.LeftHand"/>.
    /// </summary>
    LeftHand = 1u << BodyRegion.LeftHand,
    /// <summary>
    /// <see cref="BodyRegion.RightUpperArm"/>.
    /// </summary>
    RightUpperArm = 1u << BodyRegion.RightUpperArm,
    /// <summary>
    /// <see cref="BodyRegion.RightForearm"/>.
    /// </summary>
    RightForearm = 1u << BodyRegion.RightForearm,
    /// <summary>
    /// <see cref="BodyRegion.RightHand"/>.
    /// </summary>
    RightHand = 1u << BodyRegion.RightHand,
    /// <summary>
    /// <see cref="BodyRegion.LeftThigh"/>.
    /// </summary>
    LeftThigh = 1u << BodyRegion.LeftThigh,
    /// <summary>
    /// <see cref="BodyRegion.LeftShin"/>.
    /// </summary>
    LeftShin = 1u << BodyRegion.LeftShin,
    /// <summary>
    /// <see cref="BodyRegion.LeftFoot"/>.
    /// </summary>
    LeftFoot = 1u << BodyRegion.LeftFoot,
    /// <summary>
    /// <see cref="BodyRegion.RightThigh"/>.
    /// </summary>
    RightThigh = 1u << BodyRegion.RightThigh,
    /// <summary>
    /// <see cref="BodyRegion.RightShin"/>.
    /// </summary>
    RightShin = 1u << BodyRegion.RightShin,
    /// <summary>
    /// <see cref="BodyRegion.RightFoot"/>.
    /// </summary>
    RightFoot = 1u << BodyRegion.RightFoot,

    /// <summary>
    /// Both hands (what a worn unarmed weapon's <c>hide hands</c> hides).
    /// </summary>
    Hands = LeftHand | RightHand,
    /// <summary>
    /// Both feet.
    /// </summary>
    Feet = LeftFoot | RightFoot,
    /// <summary>
    /// The left arm: upper arm, forearm and hand.
    /// </summary>
    LeftArm = LeftUpperArm | LeftForearm | LeftHand,
    /// <summary>
    /// The right arm.
    /// </summary>
    RightArm = RightUpperArm | RightForearm | RightHand,
    /// <summary>
    /// Both arms.
    /// </summary>
    Arms = LeftArm | RightArm,
    /// <summary>
    /// The left leg: thigh, shin and foot.
    /// </summary>
    LeftLeg = LeftThigh | LeftShin | LeftFoot,
    /// <summary>
    /// The right leg.
    /// </summary>
    RightLeg = RightThigh | RightShin | RightFoot,
    /// <summary>
    /// Both legs.
    /// </summary>
    Legs = LeftLeg | RightLeg,
    /// <summary>
    /// The chest, front and back.
    /// </summary>
    Chest = ChestFront | ChestBack,
    /// <summary>
    /// The trunk between neck and pelvis: chest and belly, front and back.
    /// </summary>
    Trunk = Chest | BellyFront | LowerBack,
    /// <summary>
    /// The trunk's front: chest front and belly front.
    /// </summary>
    Front = ChestFront | BellyFront,
    /// <summary>
    /// The trunk's back: chest back and lower back.
    /// </summary>
    Back = ChestBack | LowerBack,
    /// <summary>
    /// Every region.
    /// </summary>
    All = (1u << (BodyRegion.RightFoot + 1)) - 1,
}

/// <summary>
/// The names of <see cref="BodyRegion"/>s and <see cref="BodyRegions"/> groups as a worn item's <c>hide body</c> writes them ("head, hands, chest
/// back, left arm"), and the reading of such a list.
/// </summary>
public static class BodyRegionNames
{
    /// <summary>
    /// Every name a list may use, lower case with single spaces, to its regions: each region and each group.
    /// </summary>
    static readonly Dictionary<string, BodyRegions> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["head"] = BodyRegions.Head,
        ["neck"] = BodyRegions.Neck,
        ["chest front"] = BodyRegions.ChestFront,
        ["chest back"] = BodyRegions.ChestBack,
        ["belly front"] = BodyRegions.BellyFront,
        ["lower back"] = BodyRegions.LowerBack,
        ["pelvis"] = BodyRegions.Pelvis,
        ["left upper arm"] = BodyRegions.LeftUpperArm,
        ["left forearm"] = BodyRegions.LeftForearm,
        ["left hand"] = BodyRegions.LeftHand,
        ["right upper arm"] = BodyRegions.RightUpperArm,
        ["right forearm"] = BodyRegions.RightForearm,
        ["right hand"] = BodyRegions.RightHand,
        ["left thigh"] = BodyRegions.LeftThigh,
        ["left shin"] = BodyRegions.LeftShin,
        ["left foot"] = BodyRegions.LeftFoot,
        ["right thigh"] = BodyRegions.RightThigh,
        ["right shin"] = BodyRegions.RightShin,
        ["right foot"] = BodyRegions.RightFoot,
        ["hands"] = BodyRegions.Hands,
        ["feet"] = BodyRegions.Feet,
        ["left arm"] = BodyRegions.LeftArm,
        ["right arm"] = BodyRegions.RightArm,
        ["arms"] = BodyRegions.Arms,
        ["left leg"] = BodyRegions.LeftLeg,
        ["right leg"] = BodyRegions.RightLeg,
        ["legs"] = BodyRegions.Legs,
        ["chest"] = BodyRegions.Chest,
        ["trunk"] = BodyRegions.Trunk,
        ["front"] = BodyRegions.Front,
        ["back"] = BodyRegions.Back,
        ["all"] = BodyRegions.All,
    };

    /// <summary>
    /// The names a list may use, regions first, then groups.
    /// </summary>
    public static IEnumerable<string> All => Names.Keys;

    /// <summary>
    /// The regions <paramref name="list"/> names: names separated by commas or semicolons, any case, spaces between words collapsed. A name that is
    /// not one goes to <paramref name="unknown"/> (null when every name is known) and hides nothing.
    /// </summary>
    public static BodyRegions Parse(string? list, out List<string>? unknown)
    {
        unknown = null;
        if (string.IsNullOrWhiteSpace(list)) return BodyRegions.None;

        var regions = BodyRegions.None;
        foreach (var raw in list.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string name = string.Join(' ', raw.Split(' ', StringSplitOptions.RemoveEmptyEntries));
            if (Names.TryGetValue(name, out var named)) regions |= named;
            else (unknown ??= []).Add(raw);
        }

        return regions;
    }

    /// <summary>
    /// The name of <paramref name="region"/> as a list writes it.
    /// </summary>
    public static string Of(BodyRegion region) => Names.First(n => n.Value == (BodyRegions)(1u << (int)region)).Key;
}
