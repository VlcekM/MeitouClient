using System.Collections.Concurrent;
using System.Globalization;
using Meitou.Data.Fcs;

namespace Meitou.Data.Gameplay;

/// <summary>
/// How player faction armour and backpacks marked <c>dont colorise</c> handle faction and character dyes
/// (Advanced page "Dye all colourable player gear", server option <c>--dye-all-gear</c>).
/// </summary>
public enum GearDyeMode : byte
{
    /// <summary>
    /// Honours the original <c>dont colorise</c> flag.
    /// </summary>
    Off = 0,

    /// <summary>
    /// Lets players enable dye on extra colourable gear individually, starting undyed.
    /// </summary>
    PerItem = 1,

    /// <summary>
    /// Dyes all colourable player gear by default.
    /// </summary>
    On = 2,
}

/// <summary>
/// The colour scheme (COLOR_DATA) an item instance is dyed with (docs/characters.md "Clothing colours"): a new item takes its record's <c>color</c>,
/// an item put on without one takes the wearer's scheme (its CHARACTER's <c>color</c>, else its faction's) and keeps it from then on.
/// Also resolves synthetic custom schemes (<see cref="CustomPrefix"/>) used by Meitou's player faction colour picker.
/// </summary>
public static class ItemColours
{
    /// <summary>
    /// Prefix of a filename-safe synthetic COLOR_DATA id encoding custom primary and secondary RGB colours (<c>meitou-color-RRGGBB-RRGGBB</c>).
    /// </summary>
    public const string CustomPrefix = "meitou-color-";

    /// <summary>
    /// Cached synthetic COLOR_DATA records keyed by packed <c>((ulong)color1 &lt;&lt; 24) | (uint)color2</c>.
    /// </summary>
    static readonly ConcurrentDictionary<ulong, GameRecord> Custom = new();

    /// <summary>
    /// Whether player faction ARMOUR and CONTAINER records whose <c>dont colorise</c> flag is true still show their dye when their material has a
    /// colour map (Advanced page "Dye all colourable player gear", <c>UserConfig.DyeAllPlayerGear</c>; off by default: honours <c>dont colorise</c>
    /// as the original game does).
    /// </summary>
    public static bool ColouriseAll { get; set; }

    /// <summary>
    /// Expose the extra equipment dye buttons while leaving their default off.
    /// </summary>
    public static bool PerItem { get; set; }

    /// <summary>
    /// Applies <paramref name="mode"/> to <see cref="PerItem"/> and <see cref="ColouriseAll"/>.
    /// </summary>
    public static void ApplyMode(GearDyeMode mode)
    {
        PerItem = mode == GearDyeMode.PerItem;
        ColouriseAll = mode == GearDyeMode.On;
    }

    /// <summary>
    /// Equipment with a dye mask, including shirts whose colour map is on the vest layer.
    /// </summary>
    public static bool CanDye(GameDatabase db, GameRecord item, string material) =>
        item.Type is FcsRecordType.Armour or FcsRecordType.Container &&
        (ItemIcons.MaterialOf(db, item, material)?.GetPath("color map") is { Length: > 0 }
            || item.GetPath("vest colormap").Length > 0 || item.GetPath("vest colormap female").Length > 0);

    /// <summary>
    /// Builds a synthetic COLOR_DATA string id for the primary (<paramref name="color1"/>) and secondary (<paramref name="color2"/>) 24-bit RGB
    /// colours (<c>0xRRGGBB</c>).
    /// </summary>
    public static string CustomId(int color1, int color2) =>
        $"{CustomPrefix}{color1 & 0xFFFFFF:x6}-{color2 & 0xFFFFFF:x6}";

    /// <summary>
    /// Parses a synthetic colour id made by <see cref="CustomId"/> into its 24-bit RGB primary and secondary colours.
    /// </summary>
    public static bool TryParseCustom(string? colourId, out int color1, out int color2)
    {
        color1 = 0;
        color2 = 0;
        if (colourId is null || colourId.Length != CustomPrefix.Length + 13
            || !colourId.StartsWith(CustomPrefix, StringComparison.Ordinal)
            || colourId[CustomPrefix.Length + 6] != '-')
        {
            return false;
        }

        ReadOnlySpan<char> span = colourId.AsSpan(CustomPrefix.Length);
        return int.TryParse(span[..6], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out color1)
            && int.TryParse(span[7..13], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out color2);
    }

    /// <summary>
    /// Returns a cached synthetic COLOR_DATA record carrying <paramref name="color1"/> (<c>color 1</c>) and <paramref name="color2"/> (<c>color 2</c>).
    /// </summary>
    public static GameRecord CustomRecord(int color1, int color2)
    {
        int c1 = color1 & 0xFFFFFF;
        int c2 = color2 & 0xFFFFFF;
        ulong key = ((ulong)(uint)c1 << 24) | (uint)c2;
        return Custom.GetOrAdd(key, static (_, pair) =>
        {
            string id = CustomId(pair.c1, pair.c2);
            var fcs = new FcsRecord
            {
                StringId = id,
                RecordType = FcsRecordType.ColorData,
                Name = id,
            };
            fcs.Ints["color 1"] = pair.c1;
            fcs.Ints["color 2"] = pair.c2;
            return GameRecord.Local(fcs, "");
        }, (c1, c2));
    }

    /// <summary>
    /// Resolves a COLOR_DATA record by string id: first from <paramref name="db"/>, then as a synthetic custom colour id (<see cref="CustomPrefix"/>).
    /// </summary>
    public static GameRecord? Find(GameDatabase db, string? colourId)
    {
        if (string.IsNullOrEmpty(colourId)) return null;
        if (db.Find(colourId) is { Type: FcsRecordType.ColorData } record) return record;
        return TryParseCustom(colourId, out int c1, out int c2) ? CustomRecord(c1, c2) : null;
    }

    /// <summary>
    /// The COLOR_DATA of a record's first <c>color</c> reference (null: none).
    /// </summary>
    public static GameRecord? Of(GameDatabase db, GameRecord? record) =>
        record?.GetReferences("color") is [var first, ..] && db.Find(first.TargetStringId) is { Type: FcsRecordType.ColorData } colour
            ? colour : null;

    /// <summary>
    /// The scheme a wearer gives an uncoloured item: the CHARACTER's <c>color</c>, else the faction's.
    /// </summary>
    public static GameRecord? Scheme(GameDatabase db, GameRecord? character, GameRecord? faction) => Of(db, character) ?? Of(db, faction);

    /// <summary>
    /// Whether <paramref name="item"/> carries the <c>dont colorise</c> flag (ARMOUR and CONTAINER only; fcs.def default true, every base record
    /// stores it). A LIMB_REPLACEMENT is never marked exempt.
    /// </summary>
    public static bool HasDontColorise(GameRecord item) =>
        item.Type is FcsRecordType.Armour or FcsRecordType.Container && item.GetBool("dont colorise", true);

    /// <summary>
    /// Whether <paramref name="item"/> is currently blocked from showing dye by its <c>dont colorise</c> flag for the given
    /// <paramref name="playerFaction"/> context (false when <see cref="ColouriseAll"/> and <paramref name="playerFaction"/> are both true).
    /// </summary>
    public static bool IsExempt(GameRecord item, bool playerFaction) => !(ColouriseAll && playerFaction) && HasDontColorise(item);

    /// <summary>
    /// Whether <paramref name="item"/> is blocked from showing dye outside the player faction: the signature up to 0.28.0, kept for built mods
    /// (docs/modding.md "API compatibility").
    /// </summary>
    public static bool IsExempt(GameRecord item) => IsExempt(item, playerFaction: false);

    /// <summary>
    /// The dye colour carried by an item (its own when set, else the wearer's scheme), ignoring <c>dont colorise</c>.
    /// </summary>
    public static GameRecord? Assigned(GameDatabase db, GameRecord? own, GameRecord? character, GameRecord? faction) =>
        own ?? Scheme(db, character, faction);

    /// <summary>
    /// The colour a worn item or fitted limb shows: its own when set, else the wearer's scheme; none for an ARMOUR or CONTAINER blocked by
    /// <see cref="IsExempt(GameRecord)"/>. A LIMB_REPLACEMENT is never exempt.
    /// </summary>
    public static GameRecord? Shown(GameDatabase db, GameRecord item, GameRecord? own, GameRecord? character, GameRecord? faction) =>
        IsExempt(item) ? null : Assigned(db, own, character, faction);
}
