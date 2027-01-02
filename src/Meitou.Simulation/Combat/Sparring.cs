using Meitou.Data.Gameplay.Ai;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Combat;

/// <summary>
/// A challenge (null), acceptance or refusal for a specific pair and invitation expiry.
/// </summary>
public sealed record SparCommand(CharacterId From, CharacterId Target, bool? Accept = null, long Expires = 0) : SimCommand
{
    /// <summary>
    /// The challenger may withdraw. Only the recipient may accept.
    /// </summary>
    internal bool MaySend(bool challenger, bool recipient) => Accept switch
    {
        null => challenger,
        true => recipient,
        false => challenger || recipient,
    };
}

/// <summary>
/// The challenger's and recipient's levels sent only to their two factions.
/// </summary>
public sealed record SparComparison(SparStats Challenger, SparStats Recipient);

/// <summary>
/// The melee skills and physical attributes compared in a sparring request.
/// </summary>
public readonly record struct SparStats(int Attack, int Defence, int MartialArts, int Dodge, int Strength, int Dexterity, int Toughness)
{
    /// <summary>
    /// Capture a fighter’s skill values as whole levels.
    /// </summary>
    internal static SparStats Of(CharacterStats stats) =>
        new((int)stats[StatsEnumerated.MeleeAttack], (int)stats[StatsEnumerated.MeleeDefence], (int)stats[StatsEnumerated.MartialArts],
            (int)stats[StatsEnumerated.Dodge], (int)stats.Strength, (int)stats.Dexterity, (int)stats.Toughness);
}

/// <summary>
/// Consensual melee between two human fighters. Only the active pair bypasses the clan shield.
/// </summary>
internal sealed class Sparring
{
    /// <summary>
    /// Pending challenges use the same bounds and expiry policy as pick-up offers.
    /// </summary>
    readonly CarryOffers _offers = new();

    /// <summary>
    /// Accepted pairs, with generation and original faction for cleanup.
    /// </summary>
    readonly List<CarryOffer> _active = [];

    /// <summary>
    /// Official matches are disjoint. Only the serial referee changes the list.
    /// </summary>
    readonly List<Progression.ArenaFight> _rings = [];

    /// <summary>
    /// Find a fighter's match without allocating in combat queries.
    /// </summary>
    internal Progression.ArenaFight? RingFor(int slot)
    {
        foreach (var fight in _rings)
            if (fight.Opponent(slot) != null) return fight;

        return null;
    }

    /// <summary>
    /// Whether challenges are available in this world.
    /// </summary>
    internal bool Enabled { get; private set; }

    /// <summary>
    /// Pending offers and active matches for both HUDs.
    /// </summary>
    internal IReadOnlyList<CarryOffer> Banners(IReadOnlyList<CarryOffer> lifts, int faction)
    {
        if (_offers.Pending.Count == 0 && _active.Count == 0) return lifts;

        var result = new List<CarryOffer>(lifts.Count + _offers.Pending.Count + _active.Count);
        result.AddRange(lifts);
        foreach (var offer in _offers.Involving(faction)) result.Add(offer);
        foreach (var pair in _active)
        {
            if (pair.CarrierFaction == faction || pair.TargetFaction == faction) result.Add(pair);
        }

        return result;
    }

    /// <summary>
    /// Whether a casual match already occupies the Hub ring.
    /// </summary>
    internal bool InCircle(World world, System.Numerics.Vector3 centre, float radius)
    {
        foreach (var pair in _active)
        {
            if (Inside(pair.Carrier) || Inside(pair.Target)) return true;
        }

        return false;

        bool Inside(CharacterId id) => world.Characters.TryResolveNext(id, out int slot)
            && Progression.HubWorks.InRange(world.Characters.Next[slot].Position, centre, radius);
    }

    /// <summary>
    /// The only fighter this participant can engage.
    /// </summary>
    internal int? Opponent(int slot)
    {
        foreach (var ring in _rings)
            if (ring.Opponent(slot) is { } opponent) return opponent;

        foreach (var pair in _active)
        {
            if (pair.Carrier.Slot == slot) return pair.Target.Slot;
            if (pair.Target.Slot == slot) return pair.Carrier.Slot;
        }

        return null;
    }

    /// <summary>
    /// Combat XP multiplier for an exchange between <paramref name="a"/> and <paramref name="b"/>: <see cref="ServerScaling.SparringXp"/> when they
    /// are actively sparring each other, else 1.
    /// </summary>
    internal float XpFactor(World world, int a, int b) =>
        Opponent(a) != b ? 1 :
        RingFor(a) != null ? 0 :
        world.Settings.Server?.SparringXp ?? ServerScaling.DefaultSparringXp;

    /// <summary>
    /// Drop invalid invitations, end knocked-out or invalid matches, and re-engage any active fighter whose queue emptied.
    /// </summary>
    internal void Step(World world, CombatSystem combat)
    {
        Enabled = world.Players.Mode == PlayerMode.FreeClans && world.Settings.Server?.NoSparring != true;
        if (_offers.Pending.Count > 0) _offers.Expire(world.Tick, pair => !Valid(world, pair));

        FinishInterrupted(world, combat);
        foreach (var ring in _rings)
        {
            var a = ring.Fighters[0];
            var b = ring.Fighters[1];
            ResumeIfIdle(world, combat, a.Id, b.Id);
            ResumeIfIdle(world, combat, b.Id, a.Id);
        }

        for (int i = 0; i < _active.Count; i++)
        {
            var pair = _active[i];
            ResumeIfIdle(world, combat, pair.Carrier, pair.Target);
            ResumeIfIdle(world, combat, pair.Target, pair.Carrier);
        }
    }

    /// <summary>
    /// Check again after damage so neither fighter stays engaged on the knockout tick.
    /// </summary>
    internal void FinishInterrupted(World world, CombatSystem combat)
    {
        for (int i = _active.Count - 1; i >= 0; i--)
        {
            var pair = _active[i];
            if (Valid(world, pair)) continue;

            End(world, combat, pair);
        }
    }

    /// <summary>
    /// Only the challenger can propose and only the challenged character's controller can answer; either side may cancel an active match.
    /// </summary>
    internal void Handle(World world, CombatSystem combat, SparCommand command)
    {
        if (!Enabled || world.Players.SeatOf(command) is not { } seat) return;

        var table = world.Characters;
        var from = command.From;
        var target = command.Target;
        bool sender = seat.MayOrder(table, from);
        if (!command.MaySend(sender, seat.MayOrder(table, target))) return;
        if (!table.TryResolveNext(from, out int a) || !table.TryResolveNext(target, out int b)) return;

        if (command.Accept is null)
        {
            Challenge(world, command, seat.Faction.Index, table.Cold(a)!, table.Cold(b)!);
            return;
        }

        if (command.Accept is false && command.Expires == 0)
        {
            if (FindActive(from, target) is { } active && seat.Faction.Index == (sender ? active.CarrierFaction : active.TargetFaction))
                End(world, combat, active);

            return;
        }

        if (_offers.Find(from, target) is not { } pair || pair.Expires != command.Expires) return;
        if (seat.Faction.Index != (sender ? pair.CarrierFaction : pair.TargetFaction)) return;

        _offers.Remove(from, target);
        if (!command.Accept.Value || !Valid(world, pair) || !Free(pair)) return;

        Start(world, combat, pair);
    }

    /// <summary>
    /// Keep a snapshot of the two fighters' levels until the match ends.
    /// </summary>
    void Challenge(World world, SparCommand command, int faction, CharacterCold left, CharacterCold right)
    {
        if (faction != left.Faction || left.Stats is null || right.Stats is null) return;

        long expires = world.Tick + CarryOffers.LifeTicks(world.TickSeconds);
        var offer = new CarryOffer(command.From, command.Target, left.Faction, right.Faction, left.Name, right.Name, expires)
        {
            Sparring = true,
        };
        if (!Valid(world, offer) || !Free(offer)) return;

        var comparison = new SparComparison(SparStats.Of(left.Stats), SparStats.Of(right.Stats));
        _offers.Add(offer with { Comparison = comparison });
    }

    /// <summary>
    /// Start two focused attacks together. Roll back the first if the second cannot start.
    /// </summary>
    void Start(World world, CombatSystem combat, CarryOffer pair)
    {
        var active = pair with { Expires = 0 };
        _active.Add(active);
        if (!StartOrders(world, combat, active.Carrier, active.Target)) End(world, combat, active);
    }

    /// <summary>
    /// Enter both contestants together, rolling back a refused engagement.
    /// </summary>
    internal bool StartRing(World world, CombatSystem combat, Progression.ArenaFight bout)
    {
        var a = bout.Fighters[0].Id;
        var b = bout.Fighters[1].Id;
        if (a == b || Opponent(a.Slot) != null || Opponent(b.Slot) != null) return false;

        _rings.Add(bout);
        if (StartOrders(world, combat, a, b)) return true;

        EndRing(world, combat, bout);
        return false;
    }

    /// <summary>
    /// Stop official attacks without removing unrelated orders.
    /// </summary>
    internal void EndRing(World world, CombatSystem combat, Progression.ArenaFight bout)
    {
        if (!_rings.Remove(bout)) return;

        var a = bout.Fighters[0];
        var b = bout.Fighters[1];

        StopSide(world, combat, a.Id, b.Id);
        StopSide(world, combat, b.Id, a.Id);
    }

    /// <summary>
    /// Both forms of consensual melee start from a clean queue.
    /// </summary>
    bool StartOrders(World world, CombatSystem combat, CharacterId a, CharacterId b)
    {
        _offers.Expire(world.Tick, other => !Free(other));
        PlayerOrders.Stop(world, a.Slot, world.Characters.Cold(a.Slot)!);
        PlayerOrders.Stop(world, b.Slot, world.Characters.Cold(b.Slot)!);

        return combat.OrderSpar(world, a.Slot, b) && combat.OrderSpar(world, b.Slot, a);
    }

    /// <summary>
    /// The active match matching <paramref name="from"/> and <paramref name="target"/>, or null.
    /// </summary>
    CarryOffer? FindActive(CharacterId from, CharacterId target)
    {
        foreach (var pair in _active)
        {
            if (pair.Carrier == from && pair.Target == target) return pair;
        }

        return null;
    }

    /// <summary>
    /// A participant can have only one opponent.
    /// </summary>
    bool Free(CarryOffer pair) => Opponent(pair.Carrier.Slot) is null && Opponent(pair.Target.Slot) is null;

    /// <summary>
    /// Both fighters still belong to separate peaceful clans.
    /// </summary>
    bool Valid(World world, CarryOffer pair) =>
        Enabled && pair.CarrierFaction != pair.TargetFaction
        && Ready(world, pair.Carrier, pair.CarrierFaction) && Ready(world, pair.Target, pair.TargetFaction)
        && !CarryOffers.HostileFactions(world, pair.CarrierFaction, pair.TargetFaction)
        && (pair.Expires == 0 || world.Projects.Arena is not { } arena || !arena.Reserved(world, pair.Carrier) && !arena.Reserved(world, pair.Target));

    /// <summary>
    /// A standing, free human fighter.
    /// </summary>
    static bool Ready(World world, CharacterId id, int faction) =>
        world.Characters.TryResolveNext(id, out int slot)
        && world.Characters.Cold(slot) is { IsPlayer: true, IsImprisoned: false, Fighter: { CanAttack: true, IsAnimal: false },
            Medical: { Incapacitated: false, Dead: false }, CarriedBy.IsNone: true } cold
        && cold.Faction == faction && !Bodies.CharacterFacts.Down(cold);

    /// <summary>
    /// Re-engages <paramref name="id"/> on <paramref name="opponent"/> once its order queue empties after a movement or stop.
    /// </summary>
    static void ResumeIfIdle(World world, CombatSystem combat, CharacterId id, CharacterId opponent)
    {
        if (!world.Characters.TryResolveNext(id, out int slot)) return;
        if (world.Characters.Cold(slot) is not { OrderQueue.Count: 0 } || InSparFight(world, id, opponent)) return;

        combat.OrderSpar(world, slot, opponent);
    }

    /// <summary>
    /// Whether <paramref name="id"/> is currently in its sparring fight task against <paramref name="other"/>.
    /// </summary>
    static bool InSparFight(World world, CharacterId id, CharacterId other) =>
        world.Characters.TryResolveNext(id, out int slot) && world.Characters.Cold(slot) is { InCombat: true } cold
        && cold.Running?.Target == other;

    /// <summary>
    /// Remove mutual hostility and stop both remaining attacks.
    /// </summary>
    void End(World world, CombatSystem combat, CarryOffer pair)
    {
        _active.Remove(pair);
        StopSide(world, combat, pair.Carrier, pair.Target);
        StopSide(world, combat, pair.Target, pair.Carrier);
    }

    /// <summary>
    /// Ends one fighter's sparring attack and removes its sparring order without touching a replacement order.
    /// </summary>
    static void StopSide(World world, CombatSystem combat, CharacterId id, CharacterId opponent)
    {
        if (!world.Characters.TryResolveNext(id, out int slot)) return;

        if (InSparFight(world, id, opponent)) combat.Disengage(world, id);
        CombatSystem.DropSparOrder(world, slot, opponent);
    }
}
