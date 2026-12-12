using Meitou.Simulation.Factions;

namespace Meitou.Simulation;

/// <summary>
/// Captures server presence once before inputs so every simulation phase applies the same ownership rules.
/// </summary>
sealed class OfflineProtection
{
    /// <summary>
    /// Human factions without a connected player, excluding the server's local seat from the count.
    /// </summary>
    readonly HashSet<int> _offline = [];

    /// <summary>
    /// Occupied character slots temporarily excluded from both tick buffers.
    /// </summary>
    readonly List<int> _slots = [];

    /// <summary>
    /// Whether to suspend offline characters and bases.
    /// </summary>
    bool _freeze;

    /// <summary>
    /// Whether to protect offline towns from hostile campaigns.
    /// </summary>
    bool _noRaids;

    /// <summary>
    /// Whether the owner and its property are suspended.
    /// </summary>
    public bool Frozen(int owner) => _freeze && _offline.Contains(owner);

    /// <summary>
    /// Whether a machine belongs to a suspended base.
    /// </summary>
    public bool FrozenSite(World world, string id) =>
        _freeze && world.Buildings.Find(id) is { } site && Frozen(site.Owner);

    /// <summary>
    /// Whether hostile campaigns must leave the owner alone.
    /// </summary>
    public bool RaidBlocked(int owner) => _noRaids && _offline.Contains(owner);

    /// <summary>
    /// Suspends offline characters even in zones kept loaded by another player.
    /// </summary>
    public void Begin(World world)
    {
        _freeze = world.Settings.Server?.FreezeOffline == true;
        _noRaids = world.Settings.Server?.NoOfflineRaids == true;
        if (!_freeze && !_noRaids) return;

        _offline.Clear();
        foreach (var faction in world.Players.Factions)
            if (faction.Exists) _offline.Add(faction.Index);

        foreach (var seat in world.Players.Seats)
            if (ClanMembership.IsPlayed(world, seat)) _offline.Remove(seat.Faction.Index);

        if (!_freeze || _offline.Count == 0) return;

        var table = world.Characters;
        for (int i = 0; i < table.HighWater; i++)
        {
            if (!table.Previous[i].Alive || table.Cold(i) is not { } cold || !Frozen(cold.Faction)) continue;

            _slots.Add(i);
            table.Suspend(i);
        }
    }

    /// <summary>
    /// Restores the suspended slots without advancing them.
    /// </summary>
    public void Restore(CharacterTable table)
    {
        foreach (int slot in _slots) table.Resume(slot);

        _slots.Clear();
    }
}
