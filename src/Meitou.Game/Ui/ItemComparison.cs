using System.Globalization;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation;
using Meitou.Simulation.Items;

namespace Meitou.Game.Ui;

/// <summary>
/// The worn item an unequipped item is compared with, and the number-row deltas on the hovered tooltip
/// (Interface &gt; Item comparison).
/// </summary>
static class ItemComparison
{
    /// <summary>
    /// Rows where a smaller number is the better item.
    /// </summary>
    static readonly HashSet<string> LowerBetter = new(StringComparer.Ordinal)
    {
        "Weight", "Accuracy deviation:", "Reload time:", "Required skill:",
    };

    /// <summary>
    /// Price rows: the difference is shown without a better/worse colour.
    /// </summary>
    static readonly HashSet<string> Uncoloured = new(StringComparer.Ordinal)
    {
        "Value", "Sell value", "Avg. Price", "Price mark-up",
    };

    /// <summary>
    /// The worn item <paramref name="tip"/> is compared with, and the character who wears it; null when comparison does not apply.
    /// </summary>
    internal static (InventoryItemView Worn, CharacterSnapshot Wearer)? Match(PlayerInterface player, TooltipRuntime tips, TooltipRuntime.ItemTip tip)
    {
        if (!player.ItemComparison || tip.Brief) return null;
        if (WearerOf(player, tip) is not { ItemGrid: { } grid } wearer) return null;
        if (WornOf(tips, tip, wearer, grid) is not { } worn) return null;
        if (IsSameItem(tip, wearer, worn)) return null;

        return (worn, wearer);
    }

    /// <summary>
    /// The character whose worn gear <paramref name="tip"/> is compared against: a viewer's own open inventory, else the inventory owner.
    /// </summary>
    static CharacterSnapshot? WearerOf(PlayerInterface player, TooltipRuntime.ItemTip tip)
    {
        var snapshot = player.Session.CurrentSnapshot;
        if (tip.Owner is { Holder: ItemHolder.Character } owner
            && snapshot.Characters.FirstOrDefault(c => c.Id == owner.Character) is { } holder
            && player.IsViewers(holder)
            && player.TradeWindows.LootBody()?.Id != holder.Id)
            return holder;

        return player.InventoryWindows.InventoryOwner();
    }

    /// <summary>
    /// The worn item of <paramref name="wearer"/> that <paramref name="tip"/> would replace; null when the slot is empty, closed, or the item is
    /// not worn gear.
    /// </summary>
    static InventoryItemView? WornOf(TooltipRuntime tips, TooltipRuntime.ItemTip tip, CharacterSnapshot wearer, InventoryView grid)
    {
        if (tips.ItemRecordOf?.Invoke(tip.Record) is not { } record) return null;

        if (record.Type is FcsRecordType.Weapon or FcsRecordType.Crossbow)
            return WornWeapon(tip, wearer, grid);

        string? section = SectionOf(record);
        if (section is null || wearer.ClosedSlots.Contains(section)) return null;

        return FirstIn(grid, section);
    }

    /// <summary>
    /// The hip weapon when the hovered weapon fits the hip and the hip holds one, else the back weapon.
    /// </summary>
    static InventoryItemView? WornWeapon(TooltipRuntime.ItemTip tip, CharacterSnapshot wearer, InventoryView grid)
    {
        if (FitsHip(tip) && !wearer.ClosedSlots.Contains("hip") && FirstIn(grid, "hip") is { } hip) return hip;
        if (wearer.ClosedSlots.Contains("back")) return null;

        return FirstIn(grid, "back");
    }

    /// <summary>
    /// Whether the weapon's footprint fits the hip slot (7 x 1, either way round).
    /// </summary>
    static bool FitsHip(TooltipRuntime.ItemTip tip) =>
        tip.Width > 0 && tip.Height > 0 && ((tip.Width <= 7 && tip.Height <= 1) || (tip.Width <= 1 && tip.Height <= 7));

    /// <summary>
    /// The equipment section of an armour piece, bag, lantern or prosthetic; null for an item no slot takes.
    /// </summary>
    static string? SectionOf(GameRecord record) => record.Type switch
    {
        FcsRecordType.LimbReplacement => LimbReplacement.SlotOf(LimbReplacement.LimbSlotOf(record)),
        FcsRecordType.Container => "backpack_attach",
        FcsRecordType.Armour or FcsRecordType.Item => ItemFactory.SectionOf(record) is { Length: > 0 } section ? section : null,
        _ => ModSlots.SectionOf(record.GetInt("slot")),
    };

    /// <summary>
    /// The first item in <paramref name="section"/>, by cell then index.
    /// </summary>
    static InventoryItemView? FirstIn(InventoryView grid, string section) =>
        grid.Items.Where(i => i.Section == section).OrderBy(i => i.Y).ThenBy(i => i.X).ThenBy(i => i.Index).FirstOrDefault();

    /// <summary>
    /// Whether the hovered tip is the worn item itself.
    /// </summary>
    static bool IsSameItem(TooltipRuntime.ItemTip tip, CharacterSnapshot wearer, InventoryItemView worn) =>
        tip.Owner is { Holder: ItemHolder.Character } owner && owner.Character == wearer.Id && tip.Index == worn.Index;

    /// <summary>
    /// <paramref name="hovered"/> with a signed difference on each number row that <paramref name="equipped"/> also has.
    /// </summary>
    internal static IReadOnlyList<TooltipLine> WithDeltas(IReadOnlyList<TooltipLine> hovered, IReadOnlyList<TooltipLine> equipped)
    {
        var worn = new Dictionary<string, TooltipLine>(StringComparer.Ordinal);
        foreach (var line in equipped)
        {
            string key = RowKey(line.Key);
            if (key.Length > 0 && line.Value.Length > 0) worn.TryAdd(key, line);
        }

        var lines = new List<TooltipLine>(hovered.Count);
        foreach (var line in hovered)
        {
            string key = RowKey(line.Key);
            if (key.Length == 0 || line.Value.Length == 0 || !worn.TryGetValue(key, out var other)
                || DeltaOf(key, line.Value, other.Value) is not { } delta)
            {
                lines.Add(line);
                continue;
            }

            string suffix = line.Suffix.Length > 0 ? line.Suffix + " " + delta.Text : delta.Text;
            lines.Add(line with { Suffix = suffix, SuffixTone = delta.Tone });
        }

        return lines;
    }

    /// <summary>
    /// The equipped tooltip: an Equipped heading, then the worn item's own rows.
    /// </summary>
    internal static IReadOnlyList<TooltipLine> EquippedLines(IReadOnlyList<TooltipLine> worn) =>
        [new(Loc.Tr("Equipped"), "", TooltipTone.Title), .. worn];

    /// <summary>
    /// A row's label without the leading hyphen of a price or stat row.
    /// </summary>
    static string RowKey(string key) => key.TrimStart('-');

    /// <summary>
    /// The parenthetical difference of two row values, and its colour; null when either value is not a comparable number or the difference is 0.
    /// </summary>
    static (string Text, TooltipTone Tone)? DeltaOf(string key, string hovered, string equipped)
    {
        if (!TryNumbers(hovered, out var a) || !TryNumbers(equipped, out var b) || a.Suffix != b.Suffix || a.Parts.Length != b.Parts.Length)
            return null;

        var diffs = new float[a.Parts.Length];
        bool any = false;
        for (int i = 0; i < diffs.Length; i++)
        {
            diffs[i] = a.Parts[i] - b.Parts[i];
            if (MathF.Abs(diffs[i]) >= a.Epsilon) any = true;
        }

        if (!any) return null;

        return ("(" + string.Join(" / ", diffs.Select(d => Signed(d, a))) + ")", ToneOf(key, diffs, a.Epsilon));
    }

    /// <summary>
    /// Green when every changed part is better, red when every changed part is worse, otherwise the ink of a mixed or uncoloured row.
    /// </summary>
    static TooltipTone ToneOf(string key, float[] diffs, float epsilon)
    {
        if (Uncoloured.Contains(key)) return TooltipTone.Ink;

        bool lower = LowerBetter.Contains(key);
        bool better = false, worse = false;
        foreach (float d in diffs)
        {
            if (MathF.Abs(d) < epsilon) continue;
            bool gain = lower ? d < 0 : d > 0;
            if (gain) better = true;
            else worse = true;
        }

        if (better && !worse) return TooltipTone.Good;
        if (worse && !better) return TooltipTone.Bad;

        return TooltipTone.Ink;
    }

    /// <summary>
    /// One signed difference, with the value's suffix and decimal places.
    /// </summary>
    static string Signed(float delta, Numbers sample)
    {
        string unit = sample.Suffix.Length > 0 && char.IsLetter(sample.Suffix[0]) ? " " + sample.Suffix : sample.Suffix;
        string body = sample.Money ? "c." + TradeWindows.Money((int)MathF.Round(MathF.Abs(delta)))
            : MathF.Abs(delta).ToString(sample.Format, CultureInfo.InvariantCulture) + unit;
        return (delta > 0 ? "+" : "-") + body;
    }

    /// <summary>
    /// The numbers a tooltip value holds: one amount, or the two ends of a range, with the unit suffix.
    /// </summary>
    static bool TryNumbers(string value, out Numbers numbers)
    {
        numbers = default;
        string text = value.Trim();
        if (text.Length == 0) return false;

        bool money = text.StartsWith("c.", StringComparison.Ordinal);
        if (money) text = text[2..].Replace(",", "", StringComparison.Ordinal);

        int slash = text.IndexOf('/');
        if (slash > 0) text = text[..slash];

        string suffix = "";
        int cut = text.Length;
        while (cut > 0 && !char.IsDigit(text[cut - 1]) && text[cut - 1] != '.')
        {
            cut--;
        }

        if (cut < text.Length)
        {
            suffix = text[cut..].Trim();
            text = text[..cut].Trim();
        }

        if (!TryRange(text, out var amounts, out int decimals)) return false;

        numbers = new(amounts, suffix, money, decimals);
        return true;
    }

    /// <summary>
    /// One signed number, or a range of two unsigned ends (<c>10-20</c>, <c>0.50-1.20</c>).
    /// </summary>
    static bool TryRange(string text, out float[] amounts, out int decimals)
    {
        amounts = [];
        decimals = 0;
        if (text.Length == 0) return false;

        int split = RangeSplit(text);
        string[] parts = split < 0 ? [text] : [text[..split], text[(split + 1)..]];
        amounts = new float[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            string part = parts[i].Trim().TrimStart('+');
            if (!float.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out amounts[i])) return false;
            int dot = part.IndexOf('.');
            if (dot >= 0) decimals = Math.Max(decimals, part.Length - dot - 1);
        }

        return true;
    }

    /// <summary>
    /// The hyphen that separates a range's two ends; -1 when the value is a single signed number.
    /// </summary>
    static int RangeSplit(string text)
    {
        for (int i = 1; i < text.Length; i++)
        {
            if (text[i] == '-' && char.IsDigit(text[i - 1])) return i;
        }

        return -1;
    }

    /// <summary>
    /// The parsed numbers of one tooltip value.
    /// </summary>
    readonly record struct Numbers(float[] Parts, string Suffix, bool Money, int Decimals)
    {
        /// <summary>
        /// The smallest difference that still shows, half a unit of the last printed place.
        /// </summary>
        public float Epsilon => Decimals <= 0 ? 0.5f : 0.5f * MathF.Pow(10, -Decimals);

        /// <summary>
        /// The invariant format of the printed places.
        /// </summary>
        public string Format => Decimals <= 0 ? "0" : "0." + new string('0', Decimals);
    }
}
