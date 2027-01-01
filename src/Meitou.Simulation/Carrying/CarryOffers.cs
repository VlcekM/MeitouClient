using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Carrying;

/// <summary>
/// A pending offer by a character of one human faction to pick up a character of another (<see cref="CarryOffers"/>): <paramref name="Carrier"/>
/// offered to carry <paramref name="Target"/> until tick <paramref name="Expires"/>.
/// </summary>
/// <param name="Carrier">The character offering to carry.</param>
/// <param name="Target">The character offered to be picked up.</param>
/// <param name="CarrierFaction">The carrier's human faction index (<see cref="PlayerFaction.Index"/>).</param>
/// <param name="TargetFaction">The target's human faction index (<see cref="PlayerFaction.Index"/>).</param>
/// <param name="CarrierName">The carrier's name when offered (for banners when the carrier is outside the target's zone stream).</param>
/// <param name="TargetName">The target's name when offered.</param>
/// <param name="Expires">The tick the offer lapses at.</param>
public readonly record struct CarryOffer(
    CharacterId Carrier,
    CharacterId Target,
    int CarrierFaction,
    int TargetFaction,
    string CarrierName,
    string TargetName,
    long Expires)
{
    /// <summary>
    /// The banner asks for a sparring match instead of a lift.
    /// </summary>
    public bool Sparring { get; init; }

    /// <summary>
    /// Whether both fighters may deal lethal blows if the challenge is accepted.
    /// </summary>
    public bool ToTheDeath { get; init; }

    /// <summary>
    /// The two fighters' combat levels at challenge time, including a fighter outside the viewer's detailed stream.
    /// </summary>
    public Combat.SparComparison? Comparison { get; init; }

    /// <summary>
    /// Whether this entry represents an ongoing sparring match (no expiry) rather than a pending offer.
    /// </summary>
    public bool IsActiveSpar() => Sparring && Expires == 0;
}

/// <summary>
/// The pending pick-up offers between human factions (docs/simulation.md "Carrying, rescue and looting"; <b>Engine</b>): runtime state of the
/// session, not saved and not hashed. One offer per carrier faction and target character (a new offer replaces the earlier one); an offer lapses
/// after <see cref="LifeSeconds"/>.
/// </summary>
public sealed class CarryOffers
{
    #region State

    /// <summary>
    /// How long a pick-up offer stays open, in game seconds.
    /// </summary>
    public const float LifeSeconds = 120;

    /// <summary>
    /// The most incoming offers one target faction holds at once (the oldest is dropped past it).
    /// </summary>
    public const int MaxPerFaction = 8;

    /// <summary>
    /// The open offers, oldest first.
    /// </summary>
    readonly List<CarryOffer> _pending = [];

    /// <summary>
    /// The open offers, oldest first.
    /// </summary>
    public IReadOnlyList<CarryOffer> Pending => _pending;

    #endregion

    #region Queries & mutations

    /// <summary>
    /// Lifetime of a pick-up or sparring offer on the simulation clock.
    /// </summary>
    public static long LifeTicks(double tickSeconds) => Math.Max(1L, (long)Math.Round(LifeSeconds / tickSeconds));

    /// <summary>
    /// The offers involving <paramref name="faction"/> as either carrier or target faction.
    /// </summary>
    public IReadOnlyList<CarryOffer> Involving(int faction)
    {
        if (_pending.Count == 0) return [];

        return [.. _pending.Where(o => o.CarrierFaction == faction || o.TargetFaction == faction)];
    }

    /// <summary>
    /// The open offer for <paramref name="carrier"/> and <paramref name="target"/>, or null.
    /// </summary>
    public CarryOffer? Find(CharacterId carrier, CharacterId target)
    {
        foreach (var offer in _pending)
        {
            if (offer.Carrier == carrier && offer.Target == target) return offer;
        }

        return null;
    }

    /// <summary>
    /// Opens <paramref name="offer"/>: replaces any earlier offer from the same carrier faction for the same target, and drops the target faction's
    /// oldest incoming offer when it already holds <see cref="MaxPerFaction"/>.
    /// </summary>
    internal void Add(CarryOffer offer)
    {
        RemoveByFaction(offer.CarrierFaction, offer.Target);
        if (_pending.Count(o => o.TargetFaction == offer.TargetFaction) >= MaxPerFaction)
        {
            int oldest = _pending.FindIndex(o => o.TargetFaction == offer.TargetFaction);
            if (oldest >= 0) _pending.RemoveAt(oldest);
        }

        _pending.Add(offer);
    }

    /// <summary>
    /// Closes the offer for <paramref name="carrier"/> and <paramref name="target"/>; false when there was none.
    /// </summary>
    internal bool Remove(CharacterId carrier, CharacterId target) =>
        _pending.RemoveAll(o => o.Carrier == carrier && o.Target == target) > 0;

    /// <summary>
    /// Closes any offer from <paramref name="carrierFaction"/> for <paramref name="target"/>; false when there was none.
    /// </summary>
    internal bool RemoveByFaction(int carrierFaction, CharacterId target) =>
        _pending.RemoveAll(o => o.CarrierFaction == carrierFaction && o.Target == target) > 0;

    /// <summary>
    /// Closes every offer naming <paramref name="faction"/> on either side.
    /// </summary>
    internal void RemoveForFaction(int faction) =>
        _pending.RemoveAll(o => o.CarrierFaction == faction || o.TargetFaction == faction);

    /// <summary>
    /// Closes the offers that lapsed by <paramref name="tick"/> or that <paramref name="void"/> says no longer stand.
    /// </summary>
    internal void Expire(long tick, Func<CarryOffer, bool> @void)
    {
        if (_pending.Count == 0) return;

        _pending.RemoveAll(o => o.Expires <= tick || @void(o));
    }

    #endregion

    #region Command handling

    /// <summary>
    /// Drops expired or no-longer-valid offers before this tick's commands run.
    /// </summary>
    internal static void Step(World world) => world.Players.CarryOffers.Expire(world.Tick, o => !StillValid(world, o));

    /// <summary>
    /// Opens a pick-up offer from the nearest carrier in <paramref name="command"/> (else the seat's selection) to <see cref="OfferPickUpCommand.Target"/>.
    /// </summary>
    internal static void Offer(World world, CarrySystem carry, OfferPickUpCommand command)
    {
        var table = world.Characters;
        if (world.Players.SeatOf(command) is not { Faction: { Exists: true, Dissolved: false } carrierFaction } seat) return;
        if (!table.TryResolveNext(command.Target, out int target) || table.Cold(target) is not { } targetCold) return;
        if (world.Players.OfCharacter(targetCold) is not { Exists: true, Dissolved: false } targetFaction) return;
        if (targetFaction == carrierFaction || !OfferableTarget(world, targetCold, carrierFaction.Index)) return;

        var ordered = world.Ordered(command, command.Carriers);
        int? carrier = NearestCarrier(world, ordered, target, carrierFaction.Index);
        if (carrier is not int carrierSlot)
        {
            world.Post(command, Loc.Tr("No selected character can carry."));
            return;
        }

        var carrierCold = table.Cold(carrierSlot)!;
        if (Bodies.CharacterFacts.Down(targetCold)
            && world.Players.Relations?.IsTacticalAlly(carrierFaction.Index, targetFaction.Index) == true
            && CarrySystem.ConsentLiftable(world, targetCold, carrierCold)
            && carry.StartConsentedPickUp(world, carrierSlot, command.Target))
        {
            world.Post(targetFaction, Loc.Tr("{1} is rescuing {2}.", carrierCold.Name, targetCold.Name));
            return;
        }

        long expires = world.Tick + LifeTicks(world.TickSeconds);
        var offer = new CarryOffer(
            table.IdOf(carrierSlot),
            command.Target,
            carrierFaction.Index,
            targetFaction.Index,
            carrierCold.Name,
            targetCold.Name,
            expires);

        world.Players.CarryOffers.Add(offer);
        world.Post(command, Loc.Tr("Offered to pick up {1}.", targetCold.Name));
    }

    /// <summary>
    /// Accepts an open pick-up offer and orders its carrier to pick up its target.
    /// </summary>
    internal static void Accept(World world, CarrySystem carry, AcceptPickUpOfferCommand command)
    {
        var table = world.Characters;
        if (world.Players.SeatOf(command) is not { Faction: { Exists: true, Dissolved: false } seatFaction } seat) return;
        if (world.Players.CarryOffers.Find(command.Carrier, command.Target) is not { } offer) return;
        if (offer.TargetFaction != seatFaction.Index || !seat.MayOrder(table, offer.Target)) return;

        world.Players.CarryOffers.Remove(offer.Carrier, offer.Target);
        if (!table.TryResolveNext(offer.Carrier, out int carrier)
            || !table.TryResolveNext(offer.Target, out int target)
            || table.Cold(carrier) is not { } carrierCold
            || table.Cold(target) is not { } targetCold
            || !CarrySystem.ConsentLiftable(world, targetCold, carrierCold)
            || !carry.StartConsentedPickUp(world, carrier, offer.Target))
        {
            world.Post(command, Loc.Tr("{1} can no longer carry {2}.", offer.CarrierName, offer.TargetName));
            return;
        }

        if (world.Players.Of(offer.CarrierFaction) is { } offering)
            world.Post(offering, Loc.Tr("{1} accepted the pick-up offer.", targetCold.Name));
    }

    /// <summary>
    /// Declines an open pick-up offer (target faction) or withdraws it (carrier faction).
    /// </summary>
    internal static void Decline(World world, DeclinePickUpOfferCommand command)
    {
        var table = world.Characters;
        if (world.Players.SeatOf(command) is not { Faction: { Exists: true, Dissolved: false } seatFaction } seat) return;
        if (world.Players.CarryOffers.Find(command.Carrier, command.Target) is not { } offer) return;

        bool isTarget = offer.TargetFaction == seatFaction.Index && seat.MayOrder(table, offer.Target);
        bool isCarrier = offer.CarrierFaction == seatFaction.Index && seat.MayOrder(table, offer.Carrier);
        if (!isTarget && !isCarrier) return;

        world.Players.CarryOffers.Remove(offer.Carrier, offer.Target);
        if (isTarget && world.Players.Of(offer.CarrierFaction) is { } offering)
            world.Post(offering, Loc.Tr("{1} declined the pick-up offer.", offer.TargetName));
    }

    /// <summary>
    /// Whether <paramref name="offer"/> still names two living characters in their original non-hostile human factions that can carry and be lifted.
    /// </summary>
    static bool StillValid(World world, CarryOffer offer)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(offer.Carrier, out int c) || !table.TryResolveNext(offer.Target, out int t)) return false;
        if (table.Cold(c) is not { } cc || table.Cold(t) is not { } tc) return false;
        if (cc.Faction != offer.CarrierFaction || tc.Faction != offer.TargetFaction) return false;

        return CarrySystem.CanCarryForOffer(world, cc) && CarrySystem.ConsentLiftable(world, tc, cc);
    }

    /// <summary>
    /// Whether <paramref name="target"/> may be offered a pick-up by <paramref name="carrierFaction"/>: alive, of a carriable race, carrying
    /// no one, not carried, and not hostile or at war. A prisoner needs an unlocked cage.
    /// </summary>
    internal static bool OfferableTarget(World world, CharacterCold target, int carrierFaction)
    {
        if (target is not { IsPlayer: true, Medical.Dead: false, Race.Carriable: true }) return false;
        if (target.IsImprisoned && CarrySystem.InOpenCage(world, target) is null) return false;
        if (!target.CarriedBy.IsNone || !target.Carrying.IsNone) return false;

        return !HostileFactions(world, carrierFaction, target.Faction);
    }

    /// <summary>
    /// Whether <paramref name="a"/> and <paramref name="b"/> are hostile or at war in the live relation table.
    /// </summary>
    internal static bool HostileFactions(World world, int a, int b)
    {
        if (world.SystemOf<PopulationSystem>() is not { Data.Relations: var relations }) return false;

        return relations.Treaty(a, b) == FactionTreaty.War || relations.IsHostile(a, b);
    }

    /// <summary>
    /// The slot of the candidate in <paramref name="candidates"/> nearest to <paramref name="target"/> that belongs to <paramref name="faction"/> and
    /// can carry (<see cref="CarrySystem.CanCarryForOffer"/>); null when none can.
    /// </summary>
    static int? NearestCarrier(World world, IReadOnlyList<CharacterId> candidates, int target, int faction)
    {
        var table = world.Characters;
        var at = table.Next[target].Position;
        int best = -1;
        float bestD2 = float.PositiveInfinity;

        foreach (var id in candidates)
        {
            if (!table.TryResolveNext(id, out int slot) || slot == target || table.Cold(slot) is not { } cold) continue;
            if (cold.Faction != faction || !CarrySystem.CanCarryForOffer(world, cold)) continue;

            float d2 = System.Numerics.Vector3.DistanceSquared(table.Next[slot].Position, at);
            if (d2 >= bestD2) continue;

            best = slot;
            bestD2 = d2;
        }

        return best >= 0 ? best : null;
    }

    #endregion
}
