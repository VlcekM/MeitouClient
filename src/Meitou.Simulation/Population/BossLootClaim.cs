using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Population;

/// <summary>
/// Tracks combat damage dealt to unique bosses (<see cref="Factions.UniqueCharacters"/>) and enforces a temporary anti-ninja loot/carry shield
/// (<c>--boss-loot-claim-seconds</c>, default 120s) for whichever human faction or coalition dealt strictly more than 50% of the total damage the
/// boss received. Runtime-only (not saved or hashed).
/// </summary>
public sealed class BossLootClaims
{
    #region Constants & Fields

    /// <summary>
    /// Default duration of a boss loot claim in simulation seconds (0 disables).
    /// </summary>
    public const float DefaultClaimSeconds = 120f;

    /// <summary>
    /// How long without taking a hit before a standing boss's damage ledger resets, in simulation seconds.
    /// </summary>
    const float LedgerResetSeconds = 180f;

    /// <summary>
    /// Damage ledger accumulated on a living unique NPC prior to knock-out or death.
    /// </summary>
    sealed class DamageLedger
    {
        /// <summary>
        /// Total damage received from all sources (human factions and NPCs).
        /// </summary>
        public float TotalDamage { get; set; }

        /// <summary>
        /// Damage dealt per human faction index.
        /// </summary>
        public Dictionary<int, float> ByHumanFaction { get; } = [];

        /// <summary>
        /// Last tick when the boss took a hit.
        /// </summary>
        public long LastHitTick { get; set; }
    }

    /// <summary>
    /// Active temporary loot and carry lock on a downed or killed unique NPC.
    /// </summary>
    readonly record struct Claim(HashSet<int> AllowedFactions, long ExpiresTick);

    /// <summary>
    /// Open damage ledgers keyed by boss <see cref="CharacterId"/>.
    /// </summary>
    readonly Dictionary<CharacterId, DamageLedger> _ledgers = [];

    /// <summary>
    /// Active loot claims keyed by boss <see cref="CharacterId"/>.
    /// </summary>
    readonly Dictionary<CharacterId, Claim> _claims = [];

    #endregion

    #region Tracking & Enforcement

    /// <summary>
    /// Records <paramref name="damage"/> dealt by <paramref name="attackerFaction"/> to <paramref name="victim"/>, and creates a claim if
    /// <paramref name="newlyDownedOrDead"/> is true and one faction or coalition dealt more than 50% of total damage received.
    /// </summary>
    internal void RecordHit(World world, int attackerFaction, CharacterId victim, float damage, bool newlyDownedOrDead)
    {
        if (world.Players.Factions.Count < 2) return;

        float claimSeconds = ClaimDuration(world);
        if (claimSeconds <= 0f) return;
        if (world.Uniques.RecordOf(victim) is null) return;

        long resetTicks = (long)(LedgerResetSeconds / world.Settings.TickSeconds);
        if (!_ledgers.TryGetValue(victim, out var ledger) || world.Tick - ledger.LastHitTick > resetTicks)
        {
            ledger = new DamageLedger();
            _ledgers[victim] = ledger;
        }

        if (damage > 0f)
        {
            ledger.TotalDamage += damage;
            if (world.Players.IsHuman(attackerFaction))
                ledger.ByHumanFaction[attackerFaction] = ledger.ByHumanFaction.GetValueOrDefault(attackerFaction) + damage;
        }

        ledger.LastHitTick = world.Tick;
        if (!newlyDownedOrDead) return;

        TryGrantClaim(world, victim, ledger, claimSeconds);
        _ledgers.Remove(victim);
    }

    /// <summary>
    /// Drops expired claims and stale ledgers.
    /// </summary>
    internal void Step(World world)
    {
        if (_claims.Count > 0)
        {
            List<CharacterId>? expired = null;
            foreach (var (boss, claim) in _claims)
            {
                if (claim.ExpiresTick <= world.Tick) (expired ??= []).Add(boss);
            }

            if (expired is not null)
            {
                for (int i = 0; i < expired.Count; i++) _claims.Remove(expired[i]);
            }
        }

        if (_ledgers.Count > 0)
        {
            long resetTicks = (long)(LedgerResetSeconds / world.Settings.TickSeconds);
            List<CharacterId>? stale = null;
            foreach (var (boss, ledger) in _ledgers)
            {
                if (world.Tick - ledger.LastHitTick > resetTicks) (stale ??= []).Add(boss);
            }

            if (stale is not null)
            {
                for (int i = 0; i < stale.Count; i++) _ledgers.Remove(stale[i]);
            }
        }
    }

    /// <summary>
    /// Returns a refusal if <paramref name="order"/> attempts to loot or carry a claimed boss from a faction outside the winning >50% group;
    /// null otherwise.
    /// </summary>
    internal OrderCheck? Refusal(World world, int actorSlot, OrderEntry order)
    {
        if (_claims.Count == 0 || order.Target.IsNone) return null;
        if (!BlocksOrder(order.Row)) return null;
        if (!_claims.TryGetValue(order.Target, out var claim)) return null;

        if (claim.ExpiresTick <= world.Tick)
        {
            _claims.Remove(order.Target);
            return null;
        }

        var actor = world.Characters.Cold(actorSlot);
        if (actor is null || world.Players.OfCharacter(actor) is not { } faction) return null;
        if (claim.AllowedFactions.Contains(faction.Index)) return null;

        return OrderCheck.Blocked(Loc.Tr("This boss's loot is claimed by the group that dealt over half its damage."), posted: true);
    }

    /// <summary>
    /// Clears all runtime ledgers and claims (called on world reload).
    /// </summary>
    internal void Clear()
    {
        _ledgers.Clear();
        _claims.Clear();
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Computes damage share per coalition (or solo faction) and grants an exclusive claim when one group dealt strictly more than 50% of
    /// <see cref="DamageLedger.TotalDamage"/>.
    /// </summary>
    void TryGrantClaim(World world, CharacterId boss, DamageLedger ledger, float claimSeconds)
    {
        if (ledger.TotalDamage <= 0f || ledger.ByHumanFaction.Count == 0) return;

        var groupDamage = new Dictionary<int, float>();
        foreach (var (faction, dmg) in ledger.ByHumanFaction)
        {
            var coalition = world.Players.Coalitions.OfFaction(faction);
            int key = coalition is not null ? coalition.Id : -(faction + 1);
            groupDamage[key] = groupDamage.GetValueOrDefault(key) + dmg;
        }

        int bestKey = 0;
        float bestDmg = 0f;
        foreach (var (key, dmg) in groupDamage)
        {
            if (dmg > bestDmg)
            {
                bestDmg = dmg;
                bestKey = key;
            }
        }

        if (bestDmg <= ledger.TotalDamage * 0.5f) return;

        var allowed = new HashSet<int>();
        if (bestKey > 0 && world.Players.Coalitions.Find(bestKey) is { } winningCoalition)
        {
            for (int i = 0; i < winningCoalition.Members.Count; i++) allowed.Add(winningCoalition.Members[i]);
        }
        else if (bestKey < 0)
        {
            allowed.Add(-bestKey - 1);
        }

        if (allowed.Count == 0) return;

        long expires = world.Tick + Math.Max(1L, (long)(claimSeconds / world.Settings.TickSeconds));
        _claims[boss] = new(allowed, expires);
    }

    /// <summary>
    /// Configured claim duration in seconds.
    /// </summary>
    static float ClaimDuration(World world) => world.Settings.Server?.BossLootClaimSeconds ?? DefaultClaimSeconds;

    /// <summary>
    /// Order types blocked for non-claiming factions while a boss claim is active.
    /// </summary>
    static bool BlocksOrder(TaskType row) =>
        row is TaskType.LootTarget or TaskType.LiftPersonPlayerOrder or TaskType.KidnapOrder
            or TaskType.LiftPersonSnatchingAllowed or TaskType.LiftPersonSnatchingAllowedInTownOnly;

    #endregion
}
