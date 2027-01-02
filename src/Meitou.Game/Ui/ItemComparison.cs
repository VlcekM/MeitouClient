using System.Globalization;
using System.Runtime.InteropServices;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation;
using Meitou.Simulation.Items;

namespace Meitou.Game.Ui;

/// <summary>
/// The worn item an unequipped item is compared with, and the number-row deltas on the hovered tooltip
/// (Interface &gt; Item comparison, or Shift held while hovering).
/// </summary>
static class ItemComparison
{
    /// <summary>
    /// Whether hovering compares: with <see cref="PlayerInterface.ItemComparison"/> on, or while Shift is held.
    /// </summary>
    static bool Comparing(PlayerInterface player) =>
        player.ItemComparison || (player.HeldModifiers & Host.Input.KeyModifiers.Shift) != 0;

    /// <summary>
    /// Rows where a smaller number is the better item.
    /// </summary>
    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> LowerBetter = new HashSet<string>(StringComparer.Ordinal)
    {
        "Weight", "Accuracy deviation:", "Reload time:", "Required skill:",
    }.GetAlternateLookup<ReadOnlySpan<char>>();

    /// <summary>
    /// Price rows: the difference is shown without a better/worse colour.
    /// </summary>
    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> Uncoloured = new HashSet<string>(StringComparer.Ordinal)
    {
        "Value", "Sell value", "Avg. Price", "Price mark-up",
    }.GetAlternateLookup<ReadOnlySpan<char>>();

    /// <summary>
    /// The worn item <paramref name="tip"/> is compared with, and the character who wears it; null when comparison does not apply.
    /// </summary>
    internal static (InventoryItemView Worn, CharacterSnapshot Wearer)? Match(PlayerInterface player, TooltipRuntime tips, TooltipRuntime.ItemTip tip)
    {
        if (!Comparing(player) || tip.Brief) return null;
        if (WearerOf(player, tip) is not { ItemGrid: { } grid } wearer) return null;
        if (WornOf(tips, tip, wearer, grid) is not { } worn) return null;
        if (IsWorn(tip, wearer, grid)) return null;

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
            return WornWeapon(tips, tip, wearer, grid, record.Type);

        string? section = SectionOf(record);
        if (section is null || wearer.ClosedSlots.Contains(section)) return null;

        return FirstIn(grid, section);
    }

    /// <summary>
    /// The worn item that <paramref name="tip"/> would replace: a melee weapon with a melee weapon, or a crossbow
    /// with a crossbow, when the character has one equipped in either back or hip slot even if the hovered weapon
    /// does not fit that slot; otherwise the back weapon when the hovered weapon fits it, else the hip weapon.
    /// Equip tries those slots in that order (<see cref="InventoryCommands.TryEquip"/>).
    /// </summary>
    static InventoryItemView? WornWeapon(TooltipRuntime tips, TooltipRuntime.ItemTip tip, CharacterSnapshot wearer, InventoryView grid, FcsRecordType weaponType)
    {
        // Compare melee with melee and crossbow with crossbow when the character has one equipped in
        // either slot, even if the hovered weapon does not fit that slot. When shopping, "is this better
        // than my sword?" is usually the question.
        foreach (var section in new[] { "back", "hip" })
        {
            if (wearer.ClosedSlots.Contains(section)) continue;
            var item = FirstIn(grid, section);
            if (item is not null && tips.ItemRecordOf?.Invoke(item.Record) is { Type: var itemType } && itemType == weaponType) return item;
        }

        // Fall back to the current back-then-hip fit choice.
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
        FcsRecordType.Armour or FcsRecordType.Item => ItemFactory.SectionOf(record) is var section
            && InventoryCommands.IsEquipmentSection(section) ? section : null,
        _ => ModSlots.SectionOf(record.GetInt("slot")),
    };

    /// <summary>
    /// The first item in <paramref name="section"/>, by cell then index.
    /// </summary>
    static InventoryItemView? FirstIn(InventoryView grid, string section)
    {
        InventoryItemView? first = null;
        foreach (var item in grid.Items)
        {
            if (item.Section == section && (first is null || (item.Y, item.X, item.Index).CompareTo((first.Y, first.X, first.Index)) < 0)) first = item;
        }

        return first;
    }

    /// <summary>
    /// Whether <paramref name="wearer"/> wears the hovered item already, in the compared slot or another (a hip weapon beside a back one). A row
    /// that names no holder (<see cref="Simulation.Trading.ExchangeRow.Item"/>) counts as worn when the wearer has the like of it in the same
    /// place; another character's identical piece cannot be told from it and gets no comparison either.
    /// </summary>
    static bool IsWorn(TooltipRuntime.ItemTip tip, CharacterSnapshot wearer, InventoryView grid)
    {
        if (!InventoryCommands.IsEquipmentSection(tip.Section) && !InventoryCommands.IsLimbSection(tip.Section)) return false;
        if (tip.Owner is { } owner) return owner.Holder == ItemHolder.Character && owner.Character == wearer.Id;

        foreach (var item in grid.Items)
        {
            if (item.Section == tip.Section && item.Record == tip.Record && item.Material == tip.Material && item.Company == tip.Company
                && item.Level == tip.Level && item.Quality == tip.Quality && item.Charges == tip.Charges)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Adds the signed difference to each number row of <paramref name="hovered"/> that <paramref name="equipped"/> also has. Runs each frame the
    /// tooltip shows, so it changes the rows in place. <paramref name="pricesComparable"/>: both tips use the same price basis (plain, or both
    /// marked up).
    /// </summary>
    internal static void AddDeltas(List<TooltipLine> hovered, List<TooltipLine> equipped, bool pricesComparable)
    {
        foreach (ref var line in CollectionsMarshal.AsSpan(hovered))
        {
            if (line.Amount is null) continue;

            var key = RowKey(line.Key);
            if (!pricesComparable && Uncoloured.Contains(key)) continue;
            if (AmountOf(equipped, key) is not { } worn || DeltaOf(key, line.Amount.Value, worn) is not { } delta) continue;

            line = line with { Suffix = line.Suffix.Length > 0 ? line.Suffix + " " + delta.Text : delta.Text, SuffixTone = delta.Tone };
        }
    }

    /// <summary>
    /// The amount of the first number row of <paramref name="lines"/> labelled <paramref name="key"/> (<see cref="RowKey"/>); null when none is.
    /// </summary>
    static TooltipAmount? AmountOf(List<TooltipLine> lines, ReadOnlySpan<char> key)
    {
        foreach (ref readonly var line in CollectionsMarshal.AsSpan(lines))
        {
            if (line.Amount is { } amount && RowKey(line.Key).SequenceEqual(key)) return amount;
        }

        return null;
    }

    /// <summary>
    /// The heading of the worn item's tooltip.
    /// </summary>
    internal static TooltipLine EquippedHeading() => new(Loc.Tr("Equipped"), "", TooltipTone.Title);

    /// <summary>
    /// A row's label without the leading hyphen of a price or stat row. Indoors bonus and penalty share one key, so a bonus compares with a
    /// penalty.
    /// </summary>
    static ReadOnlySpan<char> RowKey(string key)
    {
        var label = key.AsSpan().TrimStart('-');
        return label is "Indoors bonus" or "Indoors penalty" ? "Indoors" : label;
    }

    /// <summary>
    /// The parenthetical difference of two rows' amounts, and its colour; null when they are not comparable or the difference is 0.
    /// </summary>
    static (string Text, TooltipTone Tone)? DeltaOf(ReadOnlySpan<char> key, TooltipAmount a, TooltipAmount b)
    {
        if (a.Suffix != b.Suffix || a.Count != b.Count || a.Money != b.Money) return null;

        // The finer of the two rows' places: 10 kg against 9.6 kg is +0.4 kg.
        if (b.Decimals > a.Decimals) a = a with { Decimals = b.Decimals };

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
    static TooltipTone ToneOf(ReadOnlySpan<char> key, ReadOnlySpan<float> diffs, int count, float epsilon)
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
