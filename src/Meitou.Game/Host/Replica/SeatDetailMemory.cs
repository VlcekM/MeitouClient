using Meitou.Simulation;
using Meitou.Simulation.Replication;
using Meitou.Simulation.Trading;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// The panels (HUD, skills, health, bounties, status, inventory grid...) each recently selected or inspected character last came with from the server,
/// so a character <see cref="SeatEcho"/> selects or inspects ahead of the server shows them immediately until the fresh server copy arrives instead of
/// drawing blank (docs/replication.md "Responsiveness"). Own-faction characters are kept for the whole world; non-own characters (NPCs and other
/// clans) are bounded to <see cref="MaxForeignDetails"/>.
/// </summary>
sealed class SeatDetailMemory
{
    /// <summary>
    /// Maximum number of non-own characters (NPCs and other clans) whose last panel snapshot is cached.
    /// </summary>
    const int MaxForeignDetails = 256;

    /// <summary>
    /// The detail units the panels read: all of <see cref="OverlayUnits.Details"/> but the walk path and the ranged line, which are drawn in the world
    /// where an old one would show a route or a shot the character no longer has.
    /// </summary>
    internal static readonly CharacterUnit[] PanelUnits =
    [
        .. OverlayUnits.Details.Units.Where(static u => u.Name is not ("Path" or "PathExact" or "RangedLine")),
    ];

    /// <summary>
    /// The newest server copy of each own-faction character that the seat selected or inspected, by id.
    /// </summary>
    readonly Dictionary<CharacterId, CharacterSnapshot> _own = [];

    /// <summary>
    /// The newest server copy of recently inspected non-own characters (NPCs and other clans), bounded by <see cref="MaxForeignDetails"/>.
    /// </summary>
    readonly Dictionary<CharacterId, CharacterSnapshot> _foreign = [];

    /// <summary>
    /// Insertion order of keys in <see cref="_foreign"/> for bounded FIFO eviction.
    /// </summary>
    readonly Queue<CharacterId> _foreignOrder = [];

    /// <summary>
    /// The newest non-null inventory grid of each own character, including pinned ones that were not selected when last published.
    /// </summary>
    readonly Dictionary<CharacterId, InventoryView> _grids = [];

    /// <summary>
    /// The newest non-null storage grid of each machine or container site; cleared when the server reports <c>StorageEmpty</c>.
    /// </summary>
    readonly Dictionary<string, InventoryView> _storages = new(StringComparer.Ordinal);

    /// <summary>
    /// The newest server <see cref="TradeView"/> seen for each trader, used to size predicted trade openings before the server's stock arrives.
    /// </summary>
    readonly Dictionary<CharacterId, TradeView> _trades = [];

    /// <summary>
    /// Keeps the copies of characters that <paramref name="snapshot"/> (a server frame) selects or inspects with panels, own characters' latest
    /// inventory grids, and the storage grids of shown machines.
    /// </summary>
    public void Remember(WorldSnapshot snapshot)
    {
        var faction = snapshot.Viewer.Faction;
        foreach (var c in snapshot.Characters)
        {
            bool isOwn = c.IsPlayer && c.Faction == faction;
            if (isOwn)
            {
                if (Detailed(c)) _own[c.Id] = c;
                if (c.ItemGrid is { } grid) _grids[c.Id] = grid;
            }
            else if (Detailed(c))
            {
                RememberForeign(c);
            }
        }

        foreach (var m in snapshot.Machines)
        {
            if (m.Storage is { } storage) _storages[m.Site] = storage;
            else if (m.StorageEmpty) _storages.Remove(m.Site);
        }

        if (snapshot.Trade is { } trade) _trades[trade.Trader] = trade;
    }

    /// <summary>
    /// Records a detailed non-own character copy, evicting the oldest entry past <see cref="MaxForeignDetails"/>.
    /// </summary>
    void RememberForeign(CharacterSnapshot c)
    {
        if (!_foreign.ContainsKey(c.Id))
        {
            while (_foreign.Count >= MaxForeignDetails && _foreignOrder.Count > 0)
                _foreign.Remove(_foreignOrder.Dequeue());

            _foreignOrder.Enqueue(c.Id);
        }

        _foreign[c.Id] = c;
    }

    /// <summary>
    /// Forgets every cached character and storage (the server's world is another one).
    /// </summary>
    public void Clear()
    {
        _own.Clear();
        _foreign.Clear();
        _foreignOrder.Clear();
        _grids.Clear();
        _storages.Clear();
        _trades.Clear();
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
    /// The last known server <see cref="TradeView"/> for trader <paramref name="trader"/>, or null.
    /// </summary>
    public TradeView? TradeOf(CharacterId trader) => _trades.GetValueOrDefault(trader);

    /// <summary>
    /// Copies every panel detail member (HUD, health parts, skills, bounties, status, effects, disguise, meters, bed recovery) from
    /// <paramref name="source"/> onto <paramref name="target"/>.
    /// </summary>
    public static void CopyPanelDetails(CharacterSnapshot source, CharacterSnapshot target)
    {
        foreach (var unit in PanelUnits) unit.Copy(source, target);
        target.Skills = source.Skills;
    }

    /// <summary>
    /// Gives <paramref name="shown"/>, a copy the echo selects or inspects while the server's <paramref name="server"/> does not, the panels it last
    /// came with, when it came with any.
    /// </summary>
    public void Fill(CharacterSnapshot server, CharacterSnapshot shown)
    {
        if (server.Selected || server.Inspected) return;

        bool isOwn = _own.TryGetValue(server.Id, out var last);
        if (!isOwn && !_foreign.TryGetValue(server.Id, out last))
        {
            if (shown.ItemGrid is null && _grids.TryGetValue(server.Id, out var grid)) shown.ItemGrid = grid;
            return;
        }

        CopyPanelDetails(last!, shown);

        // The seat's own members a selected or inspected character's panels and menus read.
        if (isOwn) shown.ItemGrid ??= _grids.GetValueOrDefault(server.Id) ?? last!.ItemGrid;
        (shown.ClosedSlots, shown.HiddenSlots, shown.HeadgearHair) = (last!.ClosedSlots, last.HiddenSlots, last.HeadgearHair);
        (shown.CarriesShackles, shown.HasMedkit, shown.HasSplintKit) = (last.CarriesShackles, last.HasMedkit, last.HasSplintKit);
        (shown.ShacklesLocked, shown.ShackleLevel, shown.ShacklesOpen, shown.CanBeShackled) =
            (last.ShacklesLocked, last.ShackleLevel, last.ShacklesOpen, last.CanBeShackled);
        (shown.StealthKoChance, shown.KidnapChance, shown.Activity) = (last.StealthKoChance, last.KidnapChance, last.Activity);
    }

    /// <summary>
    /// Whether <paramref name="c"/> is selected or inspected and came with its panels.
    /// </summary>
    static bool Detailed(CharacterSnapshot c) => (c.Selected || c.Inspected) && (c.Hud is not null || c.HealthParts.Count > 0);
}
