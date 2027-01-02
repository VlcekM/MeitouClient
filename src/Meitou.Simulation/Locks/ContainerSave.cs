using System.Text.Json;
using System.Text.Json.Serialization;
using Meitou.Data.Fcs;
using Meitou.Data.Save;
using Meitou.Simulation.Items;
using Meitou.Simulation.Saving;

namespace Meitou.Simulation.Locks;

/// <summary>
/// A container's contents in a save (docs/game/locks.md "Containers"): Meitou's own GAMESTATE_BUILDING string <c>meitou container &lt;layout
/// index&gt;</c> (the index of <see cref="Fixture.Id"/>, whose interior ids the original's keys cannot name), a JSON list of the items with their
/// cell, quality, level, material, maker, charge, colour, unique flag, turn, uniform faction, stolen faction and code-mod marks (the optional fields
/// only when set) and a bag's own contents. Present only while the container holds something. A shackle's lock and a prosthetic's wear are not kept
/// (they are not stored in chests).
/// </summary>
public static class ContainerSave
{
    /// <summary>
    /// The key prefix of a container's contents (followed by its layout index).
    /// </summary>
    public const string KeyPrefix = "meitou container ";

    /// <summary>
    /// One saved item: record, quantity, cell, quality, level, material, maker, charges, section, a bag's contents, unique flag, colour, whether
    /// it lies turned (<see cref="ItemInstance.Rotated"/>), uniform faction id (<see cref="ItemInstance.Uniform"/>), stolen-from faction id
    /// (<see cref="ItemInstance.StolenFrom"/>) and code-mod marks (<see cref="ItemInstance.Tags"/>).
    /// </summary>
    sealed record Entry(string R, int Q, int X, int Y, float Ql, int Lv, string M, string C, float Ch, string S, List<Entry>? I,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool U = false, string? Co = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool T = false,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Uf = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Sf = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Dye = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Tg = null);

    /// <summary>
    /// The key of the container <paramref name="f"/> of <paramref name="building"/>, or null when it is not an interior item of it.
    /// </summary>
    public static string? KeyOf(Fixture f, string building) =>
        f.Id.Length > building.Length + 1 && f.Id[building.Length] == '/' && f.Id.StartsWith(building, StringComparison.Ordinal) ? KeyPrefix
                + f.Id[(building.Length + 1)..] : null;

    /// <summary>
    /// Whether a building's state holds a container's contents.
    /// </summary>
    internal static bool Holds(FcsRecord house) => house.Strings.Keys.Any(k => k.StartsWith(KeyPrefix, StringComparison.Ordinal));

    /// <summary>
    /// The contents as text; null when the grid is empty.
    /// </summary>
    public static string? Write(Inventory grid) => grid.Items.Count == 0 ? null : JsonSerializer.Serialize(Entries(grid));

    /// <summary>
    /// The saved entries of a grid's items, a bag's contents nested.
    /// </summary>
    static List<Entry> Entries(Inventory grid) => [.. grid.Items.Select(EntryOf)];

    /// <summary>
    /// One item's saved entry; its stolen mark's faction by id while a save names factions (<see cref="SavedKit.Factions"/>).
    /// </summary>
    static Entry EntryOf(ItemInstance i)
    {
        var factions = SavedKit.Factions;
        var bag = i.Contents is { Items.Count: > 0 } contents ? Entries(contents) : null;
        string? colour = i.ColourId.Length > 0 ? i.ColourId : null;
        string? uniform = i.Uniform.Length > 0 ? i.Uniform : null;
        string? stolenFrom = (uint)i.StolenFrom < (uint)(factions?.Count ?? 0) ? factions![i.StolenFrom].Id : null;
        string? tags = i.Tags.Length > 0 ? i.Tags : null;

        return new Entry(i.Record, i.Quantity, i.X, i.Y, i.Quality, i.Level, i.MaterialId, i.CompanyId, i.Charges, i.Section, bag, i.Unique, colour,
            i.Rotated, uniform, stolenFrom, i.DyeEnabled, tags);
    }

    /// <summary>
    /// Puts the saved items into <paramref name="grid"/>; one whose cell is no longer free (a changed grid) goes to the first that is, dropped when
    /// none is or when the data lacks its record. <paramref name="factionOf"/> resolves saved stolen-from faction ids (null: leave unmarked).
    /// </summary>
    public static void Read(string text, Inventory grid, ItemFactory factory, Func<string, int>? factionOf = null) =>
        Read(text, grid, factory, factionOf, []);

    /// <summary>
    /// As <see cref="Read(string, Inventory, ItemFactory, Func{string, int})"/> for a mod's container with sections of its own
    /// (<see cref="ContainerSection"/>, docs/modding.md "Container sections"): an item saved in one of <paramref name="sections"/> goes back
    /// into it at its cell, into the main grid when that cell is taken; every other item into the main grid, as without sections.
    /// </summary>
    public static void Read(string text, Inventory grid, ItemFactory factory, Func<string, int>? factionOf,
        IReadOnlyList<ContainerSection> sections)
    {
        List<Entry>? entries;
        try
        {
            entries = JsonSerializer.Deserialize<List<Entry>>(text);
        }
        catch (JsonException)
        {
            return;
        }

        if (entries is not null) Fill(entries, grid, factory, factionOf, topLevel: true, sections);
    }

    /// <summary>
    /// Puts saved entries into a grid (a bag's into the bag), each in its cell else the first free one; dropped when none is free or the data lacks
    /// its record. At the top level an item lies in the main grid, or in the one of <paramref name="sections"/> it was saved in.
    /// </summary>
    static void Fill(List<Entry> entries, Inventory grid, ItemFactory factory, Func<string, int>? factionOf, bool topLevel,
        IReadOnlyList<ContainerSection> sections)
    {
        foreach (var e in entries)
        {
            string section = !topLevel ? e.S ?? "main"
                : e.S is { } kept && sections.Any(s => s.Name == kept) ? kept
                : "main";
            var saved = new SaveItem { BaseId = e.R, Quantity = e.Q, X = e.X, Y = e.Y, Quality = e.Ql, Level = e.Lv, MaterialId = e.M ?? "",
                    DyeEnabled = e.Dye, ModTag = e.Tg ?? "",
                    CompanyId = e.C ?? "", Charges = e.Ch, ColourId = e.Co ?? "", Section = section, Unique = e.U,
                    Rotated = e.T, Uniform = e.Uf ?? "" };
            if (SavedKit.ItemOf(saved, factory) is not { } item) continue;
            if (e.Sf is { Length: > 0 } sf && factionOf is not null && factionOf(sf) is >= 0 and var from)
                item.Mark = StolenMark.OfFaction(from);
            if (e.I is { } inner && item.Contents is { } bag) Fill(inner, bag, factory, factionOf, topLevel: false, []);
            if (topLevel && !grid.IsFree(section, item.X, item.Y, item.Width, item.Height))
            {
                grid.AddTo("main", item);
                continue;
            }

            grid.Items.Add(item);
        }
    }
}