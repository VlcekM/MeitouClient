using Meitou.Data.Gameplay;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Crime;

/// <summary>
/// The bounties of the crime system (docs/game/economy.md section 11): a witnessed crime booked into the culprit's <see cref="BountyLedger"/>, this
/// tick's bookings by a witness for the arrest system, the entries' expiry and the HUD's bounty lines. The <see cref="CrimeSystem"/> owns it and
/// passes itself for the factions and its event log.
/// </summary>
sealed class BountyBook
{
    /// <summary>
    /// This tick's bookings by a witness.
    /// </summary>
    readonly List<Booking> _bookings = [];

    /// <summary>
    /// The tick <see cref="_bookings"/> holds (-1: none yet).
    /// </summary>
    long _bookingsTick = -1;

    /// <summary>
    /// The bookings of this tick by a witness (the police-like NPC that booked, the culprit, the faction): the arrest system's witnessed-crime
    /// trigger. Not world state.
    /// </summary>
    internal IReadOnlyList<Booking> BookingsOf(long tick) => _bookingsTick == tick ? _bookings : [];

    /// <summary>
    /// Books the culprit's pending crime with <paramref name="faction"/> (the game's <c>FUN_140853ec0</c>, <b>Verified</b>): once per pending crime
    /// (the booked flag), not for a culprit of <c>NPC class</c> BANDIT, DIPLOMAT or LAW_ENFORCEMENT, and Enslaving adds nothing. The amount of the
    /// crime table is added to the ledger entry, the crime's bit set and the time of the last raise reset. The entry is under the culprit's key
    /// for <paramref name="faction"/> (<see cref="CrimeSystem.KeyOf"/>: the cage owner's while imprisoned, else the faction's, else the local
    /// town's, each through its booking faction). Under the null key (<see cref="BountyLedger.NoFaction"/>) the amount is kept, and no faction has
    /// booked it (false: no arrest trigger, event or notice).
    /// </summary>
    internal bool Book(CrimeSystem crimes, World world, int culprit, int faction, CharacterId witness)
    {
        var c = world.Characters.Cold(culprit);
        if (c?.Pending is not { Booked: false } p) return false;
        if (c.NpcClass is FundamentalType.Bandit or FundamentalType.Diplomat or FundamentalType.LawEnforcement) return false;
        p.Booked = true;
        if (p.Code == CrimeCode.Enslaving) return false;
        int key = CrimeSystem.KeyOf(world, culprit, faction, world.Characters.Next[culprit].Position);
        bool booked = key >= 0;
        string name = booked ? crimes.Factions.NameOf(key) : "";
        var entry = CrimeSystem.Raise(world, c, key, name, CrimeTable.Amount(p.Code));
        entry.Crimes |= 1 << (int)p.Code;
        c.RecentlyWanted = CrimeSystem.RecentlyWantedSeconds;
        if (!booked) return false;

        faction = key;
        if (!witness.IsNone)
        {
            if (_bookingsTick != world.Tick)
            {
                _bookings.Clear();
                _bookingsTick = world.Tick;
            }
            _bookings.Add(new Booking(witness, world.Characters.IdOf(culprit), faction));
        }
        crimes.Note(world, CrimeEventKind.Booked, culprit, p.Code, faction, entry.Amount, witness);
        if (c.IsPlayer)
        {
            string wantedName = world.ShownName(c, ShownPlace.Notice);
            world.PostAbout(c, Loc.Tr("{1} is wanted by {2} for {3}: bounty c.{4}", wantedName, world.ShownFaction(entry.Faction, entry.FactionName),
                CrimeTable.Name(p.Code), entry.Amount));
        }

        return true;
    }

    /// <summary>
    /// Removes entries whose lifetime since their last raise is over (<c>FUN_1405cbb80</c>, <b>Verified</b>): the original removes the first expired
    /// entry it meets and stops, once per character tick; this sweep runs every <paramref name="ticks"/> ticks, so it removes at most that many.
    /// The booking faction's squads (and factions sharing its legal system) then forgive the character
    /// (<see cref="Dialogue.DialogueSystem.ForgiveBookingFaction"/>, engine choice); a <see cref="BountyLedger.NoFaction"/> entry just goes.
    /// </summary>
    internal static void Expire(CrimeSystem crimes, World world, int slot, CharacterCold c, BountyLedger ledger, double hoursPerTick, int ticks)
    {
        for (int k = ledger.Count - 1; k >= 0 && ticks > 0; k--)
        {
            var e = ledger.Entries[k];
            if (e.Amount <= 0) continue;
            double elapsed = (world.ClockTick - e.RaisedTick) * hoursPerTick;
            if (elapsed >= 0 && elapsed <= CrimeTable.LifetimeHours(e.Amount)) continue;
            ledger.Remove(e);
            if (ledger.Count == 0) c.Bounties = null;
            ticks--;

            // The null key's entry goes quietly: no faction forgives or is named.
            if (e.Faction == BountyLedger.NoFaction) continue;

            crimes.Note(world, CrimeEventKind.Expired, slot, CrimeCode.None, e.Faction, e.Amount, CharacterId.None);
            world.SystemOf<Dialogue.DialogueSystem>()?.ForgiveBookingFaction(world, e.Faction, world.Characters.IdOf(slot));
            if (c.IsPlayer)
            {
                string clearedName = world.ShownName(c, ShownPlace.Notice);
                world.PostAbout(c, Loc.Tr("{1} is no longer wanted by {2}", clearedName, world.ShownFaction(e.Faction, e.FactionName)));
            }
        }
        if (ledger.Count == 0) c.Bounties = null;
    }

    /// <summary>
    /// The bounty lines of a character for the HUD, with the hours left at the clock tick <paramref name="tick"/>;
    /// <paramref name="local"/> is the local key (<see cref="CrimeSystem.LocalKey(World, int, System.Numerics.Vector3)"/>;
    /// <see cref="BountyLedger.NoFaction"/>: the null key; -1: none).
    /// </summary>
    public static IReadOnlyList<BountyLine> Lines(CharacterCold c, long tick, float tickSeconds, int local = -1, int? viewerFaction = null)
    {
        if (c.Bounties is not { Count: > 0 } ledger) return [];
        double hoursPerTick = tickSeconds * 11.0 / 1200.0;
        var lines = new List<BountyLine>(ledger.Count);
        foreach (var e in ledger.Entries)
        {
            if (e.Amount <= 0) continue;

            double hoursLeft = CrimeTable.LifetimeHours(e.Amount) - (tick - e.RaisedTick) * hoursPerTick;
            lines.Add(new BountyLine(e.FactionName, e.Amount, CrimeTable.Names(e.Crimes), hoursLeft, e.Faction == local)
            {
                FactionIndex = e.Faction,
                Claim = ClaimFor(e, viewerFaction)
            });
        }

        return lines;
    }

    /// <summary>
    /// Only multiplayer NPC inspections supply a viewer. Older saves still carry the original claim flag.
    /// </summary>
    static BountyClaim ClaimFor(BountyEntry entry, int? viewerFaction)
    {
        if (!entry.Claimed || viewerFaction is null) return BountyClaim.None;
        if (entry.PaidFaction < 0) return BountyClaim.UnknownRecipient;

        return entry.PaidFaction == viewerFaction ? BountyClaim.OwnFaction : BountyClaim.OtherFaction;
    }
}
