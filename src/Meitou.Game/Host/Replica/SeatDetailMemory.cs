using Meitou.Simulation;
using Meitou.Simulation.Replication;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// The panels (HUD, skills, health, inventory grid...) each of the seat's own characters last came with from the server, so a character the
/// <see cref="SeatEcho"/> selects or inspects ahead of the server shows them until the server's snapshot carries its own instead of drawing blank
/// for the round trip (docs/replication.md "Responsiveness").
/// </summary>
sealed class SeatDetailMemory
{
    /// <summary>
    /// The detail units the panels read: all of <see cref="OverlayUnits.Details"/> but the walk path and the ranged line, which are drawn in the world
    /// where an old one would show a route or a shot the character no longer has.
    /// </summary>
    static readonly CharacterUnit[] PanelUnits =
    [
        .. OverlayUnits.Details.Units.Where(static u => u.Name is not ("Path" or "PathExact" or "RangedLine")),
    ];

    /// <summary>
    /// The newest server copy of each own character that the seat selected or inspected, by id. Published snapshots never change, so the copy is kept
    /// as it is.
    /// </summary>
    readonly Dictionary<CharacterId, CharacterSnapshot> _last = [];

    /// <summary>
    /// The newest non-null inventory grid of each own character, including pinned ones that were not selected when last published.
    /// </summary>
    readonly Dictionary<CharacterId, InventoryView> _grids = [];

    /// <summary>
    /// The newest non-null storage grid of each machine or container site; cleared when the server reports <c>StorageEmpty</c>.
    /// </summary>
    readonly Dictionary<string, InventoryView> _storages = new(StringComparer.Ordinal);

    /// <summary>
    /// Keeps the copies of the seat's own characters that <paramref name="snapshot"/> (a server frame) selects or inspects with panels, their latest
    /// inventory grids, and the storage grids of shown machines.
    /// </summary>
    public void Remember(WorldSnapshot snapshot)
    {
        var faction = snapshot.Viewer.Faction;
        foreach (var c in snapshot.Characters)
        {
            if (!c.IsPlayer || c.Faction != faction) continue;

            if (Detailed(c)) _last[c.Id] = c;
            if (c.ItemGrid is { } grid) _grids[c.Id] = grid;
        }

        foreach (var m in snapshot.Machines)
        {
            if (m.Storage is { } storage) _storages[m.Site] = storage;
            else if (m.StorageEmpty) _storages.Remove(m.Site);
        }
    }

    /// <summary>
    /// Forgets every cached character and storage (the server's world is another one).
    /// </summary>
    public void Clear()
    {
        _last.Clear();
        _grids.Clear();
        _storages.Clear();
    }

    /// <summary>
    /// The last known inventory grid for own character <paramref name="id"/>, or null.
    /// </summary>
    public InventoryView? GridOf(CharacterId id) => _grids.GetValueOrDefault(id);

    /// <summary>
    /// The last known non-empty storage grid for site <paramref name="site"/>, or null.
    /// </summary>
    public InventoryView? StorageOf(string site) => _storages.GetValueOrDefault(site);

    /// <summary>
    /// Gives <paramref name="shown"/>, a copy the echo selects or inspects while the server's <paramref name="server"/> does not, the panels it last
    /// came with, when it came with any.
    /// </summary>
    public void Fill(CharacterSnapshot server, CharacterSnapshot shown)
    {
        if (server.Selected || server.Inspected) return;
        if (!_last.TryGetValue(server.Id, out var last))
        {
            if (shown.ItemGrid is null && _grids.TryGetValue(server.Id, out var grid)) shown.ItemGrid = grid;
            return;
        }

        foreach (var unit in PanelUnits) unit.Copy(last, shown);

        // The seat's own members a selected character's panels and menus read: the inventory window's grid, its closed and hidden sections and the kit lines.
        shown.ItemGrid ??= _grids.GetValueOrDefault(server.Id) ?? last.ItemGrid;
        (shown.ClosedSlots, shown.HiddenSlots) = (last.ClosedSlots, last.HiddenSlots);
        (shown.CarriesShackles, shown.HasMedkit, shown.HasSplintKit) = (last.CarriesShackles, last.HasMedkit, last.HasSplintKit);
    }

    /// <summary>
    /// Whether <paramref name="c"/> is selected or inspected and came with its panels.
    /// </summary>
    static bool Detailed(CharacterSnapshot c) => (c.Selected || c.Inspected) && (c.Hud is not null || c.HealthParts.Count > 0);
}
