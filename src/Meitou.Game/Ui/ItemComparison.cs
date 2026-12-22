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
    /// The back weapon when the hovered weapon fits the back upright and the back holds one, else the hip weapon when it fits the hip.
    /// Equip tries those slots in that order (<see cref="InventoryCommands.TryEquip"/>).
    /// </summary>
    static InventoryItemView? WornWeapon(TooltipRuntime.ItemTip tip, CharacterSnapshot wearer, InventoryView grid)
    {
        if (WornIn(tip, wearer, grid, "back") is { } back) return back;

        return WornIn(tip, wearer, grid, "hip");
    }

    /// <summary>
    /// The first worn weapon in <paramref name="section"/> when the hovered weapon fits that slot upright and the slot is open.
    /// </summary>
    static InventoryItemView? WornIn(TooltipRuntime.ItemTip tip, CharacterSnapshot wearer, InventoryView grid, string section)
    {
        if (!Fits(tip, section) || wearer.ClosedSlots.Contains(section)) return null;

        return FirstIn(grid, section);
    }

    /// <summary>
    /// Whether the weapon's upright footprint fits <paramref name="section"/> (<see cref="InventoryCommands.SectionSize"/>). A worn item lies
    /// upright (<see cref="InventoryCommands.TryEquip"/>).
    /// </summary>
    static bool Fits(TooltipRuntime.ItemTip tip, string section)
    {
        int width = tip.Rotated ? tip.Height : tip.Width;
        int height = tip.Rotated ? tip.Width : tip.Height;
        var size = InventoryCommands.SectionSize(section);
        return width > 0 && height > 0 && width <= size.Width && height <= size.Height;
    }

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
        grid.Items
            .Where(i => i.Section == section)
            .OrderBy(i => i.Y)
            .ThenBy(i => i.X)
            .ThenBy(i => i.Index)
            .FirstOrDefault();

    /// <summary>
    /// Whether the hovered tip is the worn item itself.
    /// </summary>
    static bool IsSameItem(TooltipRuntime.ItemTip tip, CharacterSnapshot wearer, InventoryItemView worn) =>
        tip.Owner is { Holder: ItemHolder.Character } owner && owner.Character == wearer.Id && tip.Index == worn.Index;

    /// <summary>
    /// <paramref name="hovered"/> with a signed difference on each number row that <paramref name="equipped"/> also has.
    /// <paramref name="pricesComparable"/>: both tips use the same price basis (plain, or both marked up).
    /// </summary>
    internal static IReadOnlyList<TooltipLine> WithDeltas(IReadOnlyList<TooltipLine> hovered, IReadOnlyList<TooltipLine> equipped,
        bool pricesComparable)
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
                || (!pricesComparable && Uncoloured.Contains(key))
                || DeltaOf(key, line, other) is not { } delta)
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
    /// A row's label without the leading hyphen of a price or stat row. Indoors bonus and penalty share one key, so a bonus compares with a
    /// penalty.
    /// </summary>
    static string RowKey(string key)
    {
        string label = key.TrimStart('-');
        return label is "Indoors bonus" or "Indoors penalty" ? "Indoors" : label;
    }

    /// <summary>
    /// The parenthetical difference of two rows, and its colour; null when either row has no comparable amount or the difference is 0.
    /// </summary>
    static (string Text, TooltipTone Tone)? DeltaOf(string key, TooltipLine hovered, TooltipLine equipped)
    {
        if (hovered.Amount is not { } a || equipped.Amount is not { } b || a.Suffix != b.Suffix || a.Count != b.Count || a.Money != b.Money)
            return null;

        Span<float> diffs = stackalloc float[2];
        bool any = false;

        diffs[0] = a.A - b.A;
        if (MathF.Abs(diffs[0]) >= a.Epsilon) any = true;

        if (a.Count > 1)
        {
            diffs[1] = a.B - b.B;
            if (MathF.Abs(diffs[1]) >= a.Epsilon) any = true;
        }

        if (!any) return null;

        string text = a.Count > 1
            ? "(" + Signed(diffs[0], a) + " / " + Signed(diffs[1], a) + ")"
            : "(" + Signed(diffs[0], a) + ")";

        return (text, ToneOf(key, diffs, a.Count, a.Epsilon));
    }

    /// <summary>
    /// Green when every changed part is better, red when every changed part is worse, otherwise the ink of a mixed or uncoloured row.
    /// </summary>
    static TooltipTone ToneOf(string key, ReadOnlySpan<float> diffs, int count, float epsilon)
    {
        if (Uncoloured.Contains(key)) return TooltipTone.Ink;

        bool lower = LowerBetter.Contains(key);
        bool better = false;
        bool worse = false;

        for (int i = 0; i < count; i++)
        {
            float d = diffs[i];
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
    static string Signed(float delta, TooltipAmount sample)
    {
        string unit = sample.Suffix.Length > 0 && char.IsLetter(sample.Suffix[0]) ? " " + sample.Suffix : sample.Suffix;
        string body = sample.Money ? "c." + TradeWindows.Money((int)MathF.Round(MathF.Abs(delta)))
            : MathF.Abs(delta).ToString(FormatOf(sample.Decimals), CultureInfo.InvariantCulture) + unit;
        return (delta > 0 ? "+" : "-") + body;
    }

    /// <summary>
    /// The invariant format of <paramref name="decimals"/> printed places.
    /// </summary>
    static string FormatOf(int decimals) => decimals <= 0 ? "0" : "0." + new string('0', decimals);
}
