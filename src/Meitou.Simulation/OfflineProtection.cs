using System.Runtime.InteropServices;
using Meitou.Simulation.Factions;

namespace Meitou.Simulation;

/// <summary>
/// Captures server presence once before inputs so every simulation phase applies the same ownership rules, and holds the clans of seats still making
/// their first character (<see cref="Held"/>) and the characters gone with their players (<see cref="CharacterCold.Departed"/>) out of the world the
/// same way.
/// </summary>
sealed class OfflineProtection
{
    /// <summary>
    /// Active human factions without a connected player, excluding the server's local seat from the count.
    /// </summary>
    readonly HashSet<int> _offline = [];

    /// <summary>
    /// Dissolved human factions (<see cref="Player.PlayerFaction.Dissolved"/>): abandoned rather than offline, so <see cref="Frozen"/> and
    /// <see cref="RaidBlocked"/> leave them alone while <see cref="CageLetsOut"/> still opens their locked cages.
    /// </summary>
    readonly HashSet<int> _dissolved = [];

    /// <summary>
    /// The clans held out of the world this tick (<see cref="Held"/>), by faction index.
    /// </summary>
    readonly HashSet<int> _held = [];

    /// <summary>
    /// Individual characters held during cooperative creation or login, without freezing the rest of the shared faction.
    /// </summary>
    readonly HashSet<CharacterId> _heldCharacters = [];

    /// <summary>
    /// Occupied character slots temporarily excluded from both tick buffers.
    /// </summary>
    readonly List<int> _slots = [];

    /// <summary>
    /// The slots suspended in the tick before (<see cref="Changes"/>).
    /// </summary>
    readonly List<int> _before = [];

    /// <summary>
    /// Whether to suspend offline characters and bases.
    /// </summary>
    bool _freeze;

    /// <summary>
    /// Whether to protect offline towns from hostile campaigns.
    /// </summary>
    bool _noRaids;

    /// <summary>
    /// Whether to stop NPCs from breaking into offline factions' buildings, gates or walls (<see cref="ServerScaling.NoOfflineBreakIns"/>).
    /// </summary>
    bool _noBreakIns;

    /// <summary>
    /// Whether to block war declarations against offline human factions (<see cref="ServerScaling.NoOfflineWar"/>).
    /// </summary>
    bool _noWar;

    /// <summary>
    /// Whether an offline clan's locked cages let other clans' player characters out (<see cref="ServerScaling.OfflineCagesOpen"/>).
    /// </summary>
    bool _cagesOpen;

    /// <summary>
    /// How many characters the last <see cref="Begin"/> left out of its tick (a host's figure).
    /// </summary>
    public int Suspended { get; private set; }

    /// <summary>
    /// The last tick's suspended slots for the activity sampler. The frame thread reads them between ticks, after the slots have resumed.
    /// </summary>
    internal ReadOnlySpan<int> SuspendedSlots => CollectionsMarshal.AsSpan(_before);

    /// <summary>
    /// How many times other characters were suspended than in the tick before: a pass waiting for a character to be in the world runs again when this
    /// has changed, as at a spawn (<see cref="CharacterTable.Spawns"/>).
    /// </summary>
    internal long Changes { get; private set; }

    /// <summary>
    /// Whether the owner and its property are suspended.
    /// </summary>
    public bool Frozen(int owner) => _freeze && _offline.Contains(owner);

    /// <summary>
    /// Factions whose sites are suspended, for comparing cached grid membership. Empty when offline simulation continues.
    /// </summary>
    internal IReadOnlyCollection<int> FrozenOwners => _freeze ? _offline : Array.Empty<int>();

    /// <summary>
    /// Whether <paramref name="seat"/> is a remote one that has not confirmed its starter yet (<see cref="Player.PlayerSeat.Starter"/>), or plays
    /// the shared player faction while a new cooperative server still waits for creation: its faction takes no part in the world until creation ends.
    /// </summary>
    public static bool Held(World world, Player.PlayerSeat seat) =>
        Held(seat) || (world.Settings.Server is not null && seat.Faction.InCreation);

    /// <summary>
    /// Whether <paramref name="seat"/> is a remote one that has not confirmed its starter yet (<see cref="Player.PlayerSeat.Starter"/>): its clan,
    /// new or restarted, takes no part in the world until it has, whatever the server's rules.
    /// </summary>
    public static bool Held(Player.PlayerSeat seat) => seat.Id > 0 && !seat.Starter.IsNone;

    /// <summary>
    /// Whether a machine stands in a hibernated building or belongs to a suspended base (an inn-rented bed or chest follows its tenant's
    /// online presence instead of its landlord's).
    /// </summary>
    public bool FrozenSite(World world, string id) =>
        (_freeze || world.Buildings.HasHibernated) && FrozenSite(world, id, world.Buildings.Find(id));

    /// <summary>
    /// <see cref="FrozenSite(World, string)"/> with the registry's site of <paramref name="id"/> already looked up (null: the registry has none).
    /// </summary>
    internal bool FrozenSite(World world, string id, Construction.BuildSite? registered)
    {
        if (registered is { Hibernated: true }) return true;
        if (!_freeze) return false;
        if (world.Players.InnRentals.TenantOfSite(id) is >= 0 and var tenant) return Frozen(tenant);

        return registered is not null && Frozen(registered.Owner);
    }

    /// <summary>
    /// Whether hostile campaigns must leave the owner alone.
    /// </summary>
    public bool RaidBlocked(int owner) => _noRaids && _offline.Contains(owner);

    /// <summary>
    /// Whether NPCs must not break into an offline faction's buildings, gates or walls (<see cref="ServerScaling.NoOfflineBreakIns"/>).
    /// </summary>
    public bool BreakInBlocked(int owner) => _noBreakIns && _offline.Contains(owner);

    /// <summary>
    /// Whether <paramref name="owner"/>'s buildings, gates or walls are protected from <paramref name="actor"/>: frozen
    /// (<see cref="Frozen"/>), or an NPC facing an offline faction under <see cref="BreakInBlocked"/>.
    /// </summary>
    public bool StructureProtected(int owner, CharacterCold actor) =>
        Frozen(owner) || !actor.IsPlayer && BreakInBlocked(owner);

    /// <summary>
    /// Whether war declarations and unprovoked attacks must leave the offline faction at <paramref name="owner"/> alone
    /// (<see cref="ServerScaling.NoOfflineWar"/>).
    /// </summary>
    public bool WarBlocked(int owner) => _noWar && _offline.Contains(owner);

    /// <summary>
    /// Whether the locked cage, pole or peeler of <paramref name="owner"/> lets <paramref name="prisoner"/> out
    /// (<see cref="ServerScaling.OfflineCagesOpen"/>): the owner is an offline or dissolved human faction and the prisoner another faction's
    /// player character.
    /// </summary>
    public bool CageLetsOut(int owner, CharacterCold prisoner) =>
        _cagesOpen && prisoner.IsPlayer && prisoner.Faction != owner && (_offline.Contains(owner) || _dissolved.Contains(owner));

    /// <summary>
    /// Suspends offline characters even in zones kept loaded by another player, the characters of held clans and those gone with their players.
    /// </summary>
    public void Begin(World world)
    {
        _freeze = world.Settings.Server?.FreezeOffline == true;
        _noRaids = world.Settings.Server?.NoOfflineRaids == true;
        _noBreakIns = world.Settings.Server?.NoOfflineBreakIns == true;
        _noWar = world.Settings.Server?.NoOfflineWar == true;
        _cagesOpen = world.Settings.Server?.OfflineCagesOpen == true;
        FindHeld(world);
        if (_freeze || _noRaids || _noBreakIns || _noWar || _cagesOpen) FindOffline(world);

        if (_held.Count > 0 || _heldCharacters.Count > 0 || _freeze && _offline.Count > 0 || world.Departures.Any)
            Suspend(world.Characters, world.TickSeconds, world.MaxKoSeconds);

        Suspended = _slots.Count;
        CountChange();
    }

    /// <summary>
    /// Counts this tick into <see cref="Changes"/> when it suspends other slots than the last one.
    /// </summary>
    void CountChange()
    {
        if (CollectionsMarshal.AsSpan(_slots).SequenceEqual(CollectionsMarshal.AsSpan(_before))) return;

        Changes++;
        _before.Clear();
        _before.AddRange(_slots);
    }

    /// <summary>
    /// The clans of the seats <see cref="Held"/> now, plus the shared player faction while a new cooperative server waits for initial creation, and
    /// unconfirmed cooperative characters and characters waiting for a returning player's view.
    /// </summary>
    void FindHeld(World world)
    {
        _held.Clear();
        _heldCharacters.Clear();
        if (world.Settings.Server is not null && world.Players.Factions[0].InCreation)
            _held.Add(world.Players.Factions[0].Index);
        foreach (var seat in world.Players.Seats)
        {
            seat.LoadingView?.Hold(world, seat, _heldCharacters);

            if (seat.CreationMembers is { Length: > 0 } members && !seat.OwnsFactionCreation)
            {
                foreach (var id in members) _heldCharacters.Add(id);
            }
            else if (Held(seat))
            {
                _held.Add(seat.Faction.Index);
            }
        }
    }

    /// <summary>
    /// The active human factions no connected player plays, and the dissolved ones.
    /// </summary>
    void FindOffline(World world)
    {
        _offline.Clear();
        _dissolved.Clear();
        foreach (var faction in world.Players.Factions)
        {
            if (!faction.Exists) continue;
            if (faction.Dissolved) _dissolved.Add(faction.Index);
            else _offline.Add(faction.Index);
        }

        foreach (var seat in world.Players.Seats)
            if (ClanMembership.IsPlayed(world, seat)) _offline.Remove(seat.Faction.Index);
    }

    /// <summary>
    /// Suspends frozen, held and departed characters. Only the knockout clock runs offline. Creation holds stop it too. Scans only player
    /// characters, carried bodies, and explicitly held character ids rather than the whole character table.
    /// </summary>
    void Suspend(CharacterTable table, float seconds, float maxKoSeconds)
    {
        foreach (int i in table.Slots(ColdColumn.Player)) TrySuspendSlot(table, i, seconds, maxKoSeconds);
        foreach (int i in table.Slots(ColdColumn.Carried)) TrySuspendSlot(table, i, seconds, maxKoSeconds);
        if (_heldCharacters.Count > 0)
        {
            foreach (var id in _heldCharacters)
                if (table.TryResolveNext(id, out int i)) TrySuspendSlot(table, i, seconds, maxKoSeconds);
        }
    }

    /// <summary>
    /// Suspends slot <paramref name="i"/> when alive and matching an offline, held, departed, or carried-by-suspended rule.
    /// </summary>
    void TrySuspendSlot(CharacterTable table, int i, float seconds, float maxKoSeconds)
    {
        if (!table.Previous[i].Alive || table.Cold(i) is not { } cold) return;

        bool held = _held.Contains(cold.Faction) || _heldCharacters.Contains(table.IdOf(i));
        if (!held && !cold.Departed && !Frozen(cold.Faction) && !SuspendedCarrier(table, cold)) return;

        if (!held && cold.Medical is { Dead: false, KnockedOut: true, KoTimer: > 0 } medical)
            medical.AdvanceKnockoutTimer(seconds, maxKoSeconds);

        _slots.Add(i);
        table.Suspend(i);
    }

    /// <summary>
    /// Keep a carried NPC or same-squad player character with its player even before offline departure. The carrier may already have been
    /// suspended this tick.
    /// </summary>
    bool SuspendedCarrier(CharacterTable table, CharacterCold body) =>
        Population.OfflineDepartures.CarrierOf(table, body) is { } carrier
        && (Frozen(carrier.Faction) || _held.Contains(carrier.Faction) || _heldCharacters.Contains(body.CarriedBy));

    /// <summary>
    /// Restores the suspended slots without advancing them.
    /// </summary>
    public void Restore(CharacterTable table)
    {
        foreach (int slot in _slots) table.Resume(slot);

        _slots.Clear();
    }
}
