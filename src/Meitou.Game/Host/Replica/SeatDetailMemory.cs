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
    /// Keeps the copies of the seat's own characters that <paramref name="snapshot"/> (a server frame) selects or inspects and that carry their panels.
    /// </summary>
    public void Remember(WorldSnapshot snapshot)
    {
        var faction = snapshot.Viewer.Faction;
        foreach (var c in snapshot.Characters)
        {
            if (Detailed(c) && c.IsPlayer && c.Faction == faction) _last[c.Id] = c;
        }
    }

    /// <summary>
    /// Forgets every character (the server's world is another one).
    /// </summary>
    public void Clear() => _last.Clear();

    /// <summary>
    /// Gives <paramref name="shown"/>, a copy the echo selects or inspects while the server's <paramref name="server"/> does not, the panels it last
    /// came with, when it came with any.
    /// </summary>
    public void Fill(CharacterSnapshot server, CharacterSnapshot shown)
    {
        if (server.Selected || server.Inspected) return;
        if (!_last.TryGetValue(server.Id, out var last)) return;

        foreach (var unit in PanelUnits) unit.Copy(last, shown);

        // The seat's own members a selected character's panels and menus read: the inventory window's grid, its closed and hidden sections and the kit lines.
        (shown.ItemGrid, shown.ClosedSlots, shown.HiddenSlots) = (last.ItemGrid, last.ClosedSlots, last.HiddenSlots);
        (shown.CarriesShackles, shown.HasMedkit, shown.HasSplintKit) = (last.CarriesShackles, last.HasMedkit, last.HasSplintKit);
    }

    /// <summary>
    /// Whether <paramref name="c"/> is selected or inspected and came with its panels.
    /// </summary>
    static bool Detailed(CharacterSnapshot c) => (c.Selected || c.Inspected) && (c.Hud is not null || c.HealthParts.Count > 0);
}
