using Meitou.Data.Gameplay;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Perception;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Crime;

/// <summary>
/// The game's crime codes (docs/game/economy.md 11.2: the codes, names and amounts of <c>FUN_140851e40</c> and the name table <c>FUN_140856530</c>,
/// <b>Verified</b>). The numbers are the game's (they are the bit numbers of a ledger entry's crime mask and of the save key <c>crimes&lt;n&gt;</c>).
/// </summary>
public enum CrimeCode
{
    /// <summary>
    /// No crime: a pending crime with this code is never booked.
    /// </summary>
    None = 0,
    /// <summary>
    /// Code 1, Enslaving: 100 by the table, but the game adds nothing for it (economy.md 11.2).
    /// </summary>
    Enslaving = 1,
    /// <summary>
    /// Code 2, Burglary (the editor's <c>CRIME_LOCKPICKING</c>): 1000.
    /// </summary>
    Burglary = 2,
    /// <summary>
    /// Code 3, Theft: 2500.
    /// </summary>
    Theft = 3,
    /// <summary>
    /// Code 4, Murder: 5000.
    /// </summary>
    Murder = 4,
    /// <summary>
    /// Code 5, Assault: 500.
    /// </summary>
    Assault = 5,
    /// <summary>
    /// Code 6, Treason (the editor's <c>CRIME_ASSAULT_VIP</c>): 50000.
    /// </summary>
    Treason = 6,
    /// <summary>
    /// Code 7, labelled "Terrorism" by the game (the editor's <c>CRIME_SLAVE_FREEING</c>; lifting a prisoner out of a cage): 5000.
    /// </summary>
    Terrorism = 7,
    /// <summary>
    /// Code 8, Smuggling: 5000.
    /// </summary>
    Smuggling = 8,
    /// <summary>
    /// A second code the game's name table also calls "Terrorism" (economy.md Unknowns); an Assault on some victims becomes it.
    /// </summary>
    Terrorism2 = 9,
    /// <summary>
    /// Code 10, Looting: 500.
    /// </summary>
    Looting = 10,
    /// <summary>
    /// Code 11, Trespassing: 100.
    /// </summary>
    Trespassing = 11,
    /// <summary>
    /// Code 12, Escaping Prison: 2500.
    /// </summary>
    EscapingPrison = 12,
    /// <summary>
    /// Code 13, Fencing: 1000.
    /// </summary>
    Fencing = 13,
    /// <summary>
    /// Code 14, Crop Theft (the editor's <c>CRIME_FARM_EATING</c>): 500.
    /// </summary>
    CropTheft = 14,
    /// <summary>
    /// Code 15, Kidnapping: 5000.
    /// </summary>
    Kidnapping = 15,
    /// <summary>
    /// Code 16, Uniform Theft: 2500.
    /// </summary>
    UniformTheft = 16,
}

/// <summary>
/// The crime table and the bounty lifetime (docs/game/economy.md 11.2 and 11.3).
/// </summary>
public static class CrimeTable
{
    /// <summary>
    /// The bounty a booked crime adds (<c>FUN_140851e40</c>, <b>Verified</b>): a switch on the code with no other input; 500 for everything not
    /// listed.
    /// </summary>
    public static int Amount(CrimeCode code) => code switch
    {
        CrimeCode.Enslaving or CrimeCode.Trespassing => 100,
        CrimeCode.Burglary or CrimeCode.Fencing => 1000,
        CrimeCode.Theft or CrimeCode.EscapingPrison or CrimeCode.UniformTheft => 2500,
        CrimeCode.Murder or CrimeCode.Terrorism or CrimeCode.Smuggling or CrimeCode.Terrorism2 or CrimeCode.Kidnapping => 5000,
        CrimeCode.Treason => 50000,
        _ => 500,
    };

    /// <summary>
    /// The game's name of a crime (its name table; code 9 is a second "Terrorism") in the player's language: the original looks each name up in its
    /// message catalogue (<c>sensoryData.cpp</c> 145-177). For display only; the ledger keeps the code, never this text.
    /// </summary>
    public static string Name(CrimeCode code) => Loc.Tr(code switch
    {
        CrimeCode.Terrorism2 => "Terrorism",
        CrimeCode.EscapingPrison => "Escaping Prison",
        CrimeCode.CropTheft => "Crop Theft",
        CrimeCode.UniformTheft => "Uniform Theft",
        _ => code.ToString(),
    });

    /// <summary>
    /// A bounty of this amount or more never expires ("Notorious").
    /// </summary>
    public const int Notorious = 10000;

    /// <summary>
    /// How long a bounty lasts after its last raise, in game hours (<c>FUN_140851f10</c>, <b>Observed</b>): 0.04 x amount below
    /// <see cref="Notorious"/>, never at or above it (<see cref="double.PositiveInfinity"/>; the game uses 9,999,999). So 500 cats last 20 hours and
    /// 5000 last 200.
    /// </summary>
    public static double LifetimeHours(int amount) => amount >= Notorious ? double.PositiveInfinity : 0.04 * amount;

    /// <summary>
    /// The names of the crimes in a ledger entry's mask, in code order ("Murder, Assault").
    /// </summary>
    public static string Names(int mask)
    {
        var names = new List<string>();
        for (int c = 1; c < 32; c++)
            if ((mask & (1 << c)) != 0) names.Add(Name((CrimeCode)c));
        return string.Join(", ", names);
    }
}

/// <summary>
/// One faction's entry in a character's bounty ledger (economy.md 11.1: amount, crime mask, claimed, the time of the last raise).
/// <see cref="RaisedTick"/> is the clock tick of the last raise (the game keeps game hours; the save key <c>bountyexp</c> is those hours truncated,
/// converted at the save boundary). <see cref="FactionName"/> is kept for the HUD.
/// </summary>
public sealed class BountyEntry
{
    /// <summary>
    /// The faction index the entry is kept under (a booking faction, <see cref="CrimeFactions.BookingOf"/>), or <see cref="BountyLedger.NoFaction"/>.
    /// </summary>
    public required int Faction { get; init; }
    /// <summary>
    /// The faction's name, for the HUD.
    /// </summary>
    public required string FactionName { get; init; }
    /// <summary>
    /// The bounty in cats.
    /// </summary>
    public int Amount { get; set; }
    /// <summary>
    /// Bit <c>1 &lt;&lt; code</c> for each crime booked into this entry.
    /// </summary>
    public int Crimes { get; set; }
    /// <summary>
    /// A desk or cage has paid this bounty. Recapture cannot pay it again, even to another player (economy.md 11.4).
    /// The character stays wanted (<see cref="CrimeSystem.IsWantedBy"/>).
    /// </summary>
    public bool Claimed { get; set; }

    /// <summary>
    /// Multiplayer faction paid for this entry, or -1 when the save only records that someone claimed it.
    /// </summary>
    internal int PaidFaction { get; set; } = -1;

    /// <summary>
    /// The <see cref="World.ClockTick"/> of the last raise (the save's <c>bountyexp</c> in game hours, converted at the save
    /// boundary); the lifetime counts from it.
    /// </summary>
    public long RaisedTick { get; set; }
}

/// <summary>
/// A character's bounties, one entry per faction in faction order (so the ledger enumerates and hashes the same way however it was filled). Serial
/// phases change it.
/// </summary>
public sealed class BountyLedger
{
    /// <summary>
    /// The key of a bounty no faction books (the original's null key, docs/game/economy.md 11.1): a spawn bounty or a crime whose faction has no
    /// legal system and books none. A lookup by such a faction reads it (<see cref="BookedFor"/>), as does the local bounty where no booking
    /// faction is local (outside towns, in a town whose faction books none) and the largest bounty; a perceived bounty, the panel's faction rows
    /// and the save skip it. Distinct from -1 (no faction known), so no "none" value reads it by accident.
    /// </summary>
    public const int NoFaction = int.MinValue;

    /// <summary>
    /// The entries in faction order.
    /// </summary>
    readonly List<BountyEntry> _entries = [];

    /// <summary>
    /// The entries, read-only, in faction order.
    /// </summary>
    public IReadOnlyList<BountyEntry> Entries => _entries;
    /// <summary>
    /// How many factions have an entry.
    /// </summary>
    public int Count => _entries.Count;

    /// <summary>
    /// The entry of <paramref name="faction"/>, or null.
    /// </summary>
    public BountyEntry? Of(int faction)
    {
        foreach (var e in _entries) if (e.Faction == faction) return e;
        return null;
    }

    /// <summary>
    /// The bounty <paramref name="faction"/> has on the character (0: none).
    /// </summary>
    public int AmountFor(int faction) => Of(faction)?.Amount ?? 0;

    /// <summary>
    /// The entry <paramref name="faction"/>'s bounties are kept under (the game's <c>getActualBounty</c> <c>FUN_140854080</c> with a faction,
    /// <b>Verified</b>): its booking key's (<see cref="CrimeFactions.BookingKey"/>), the null key's for a faction that books none; null for a
    /// faction the relations do not know.
    /// </summary>
    public BountyEntry? BookedFor(FactionRelations relations, int faction) => Of(CrimeFactions.BookingKey(relations, faction));

    /// <summary>
    /// The bounty <paramref name="faction"/> sees on the character: its booking key's entry (0: none).
    /// </summary>
    public int BookedAmount(FactionRelations relations, int faction) => BookedFor(relations, faction)?.Amount ?? 0;

    /// <summary>
    /// The bounty a looker of <paramref name="faction"/> perceives, before the caller's recently-wanted or down test (the game's
    /// <c>getPercievedBounty</c> <c>FUN_140853fd0</c>, <b>Verified</b>): <see cref="BookedAmount"/>, but 0 under the null key.
    /// </summary>
    public int PerceivedAmount(FactionRelations relations, int faction) =>
        BookedFor(relations, faction) is { Faction: not NoFaction } e ? e.Amount : 0;

    /// <summary>
    /// Any faction has a bounty on the character (the game's "has any bounty", which gives others permission to loot it).
    /// </summary>
    public bool Any
    {
        get
        {
            foreach (var e in _entries) if (e.Amount > 0) return true;
            return false;
        }
    }

    /// <summary>
    /// The sum over all factions.
    /// </summary>
    public int Total
    {
        get
        {
            int t = 0;
            foreach (var e in _entries) t += e.Amount;
            return t;
        }
    }

    /// <summary>
    /// The entry of <paramref name="faction"/>, made (amount 0) when there is none.
    /// </summary>
    public BountyEntry Get(int faction, string name)
    {
        if (Of(faction) is { } found) return found;
        var entry = new BountyEntry { Faction = faction, FactionName = name };
        int at = 0;
        while (at < _entries.Count && _entries[at].Faction < faction) at++;
        _entries.Insert(at, entry);
        return entry;
    }

    /// <summary>
    /// Drops <paramref name="entry"/>; false when it was not in the ledger.
    /// </summary>
    public bool Remove(BountyEntry entry) => _entries.Remove(entry);

    /// <summary>
    /// Adds the entries (faction, amount, crimes, claimed, raise tick) in faction order to the world hash.
    /// </summary>
    internal void Hash(ref StateHasher h)
    {
        h.Add(0x426F756E);   // "Boun"
        h.Add(_entries.Count);
        foreach (var e in _entries)
        {
            h.Add(e.Faction);
            h.Add(e.Amount);
            h.Add(e.Crimes);
            h.Add(e.Claimed);
            if (e.PaidFaction >= 0) h.Add(e.PaidFaction);
            h.Add(e.RaisedTick);
        }
    }
}

/// <summary>
/// A town's raised alarm (<c>FUN_1409335e0</c>'s record, <b>Observed</b>): the crime, the faction it was against, where it was raised. It stays until
/// an investigator has looked about at it (<see cref="CrimeSystem.Investigate"/>) or <see cref="CrimeSystem.AlarmLife"/> after its creation (the
/// original's field +0x24, <b>Verified</b>). Not saved (engine choice).
/// </summary>
public sealed class TownAlarm
{
    /// <summary>
    /// The town the alarm was raised in: the one its raiser stands in (<see cref="CrimeSystem.StandingTown(World, int)"/>), a player's outpost too.
    /// </summary>
    public required CampaignTown Town { get; init; }
    /// <summary>
    /// The crime it is for.
    /// </summary>
    public required CrimeCode Code { get; init; }
    /// <summary>
    /// The faction the crime was against.
    /// </summary>
    public required int Faction { get; init; }
    /// <summary>
    /// Where it was raised; overwritten by a repeated raise.
    /// </summary>
    public System.Numerics.Vector3 Position { get; set; }
    /// <summary>
    /// The building the culprit was in, or on top of, when the alarm was raised (<see cref="SightMap.LocationOf"/>; the original's location handle
    /// <c>+0x40</c>, the culprit's <c>isIndoors</c>, which standing on a roof keeps; type 0xb = none), -1 outdoors. Overwritten by a repeated raise.
    /// </summary>
    public int Place { get; set; } = -1;
    /// <summary>
    /// The culprit's floor when it was raised (the original's <c>+0x60</c>); only read for an alarm with a <see cref="Place"/>. Overwritten by a
    /// repeated raise.
    /// </summary>
    public int Floor { get; set; }
    /// <summary>
    /// Game seconds it still lives: <see cref="CrimeSystem.AlarmLife"/> at creation (a repeated raise leaves it), counted down by the town update;
    /// gone below 0.
    /// </summary>
    public float Life { get; set; } = CrimeSystem.AlarmLife;
}

/// <summary>
/// A crime the character committed that nobody has booked yet (economy.md 11.6, carry-loot.md 4.3: code, victim faction, victim, a freshness timer;
/// the "booked" flag). One per character, as in the game. <see cref="Timer"/> is in game seconds and counts down (the tail of the per-character crime
/// tick <c>FUN_1405cbb80</c>: cleared once it is at or below 0, else reduced by the tick delta; <b>Verified</b>, not run for a dead character); a
/// witness sets it to 20 again.
/// </summary>
public sealed class PendingCrime
{
    /// <summary>
    /// The crime; a new code clears <see cref="Booked"/>.
    /// </summary>
    public required CrimeCode Code { get; set; }
    /// <summary>
    /// The faction the crime was against.
    /// </summary>
    public required int VictimFaction { get; set; }
    /// <summary>
    /// The victim character, <see cref="CharacterId.None"/> for none.
    /// </summary>
    public CharacterId Victim { get; set; } = CharacterId.None;
    /// <summary>
    /// The victim when it is a building's holder of goods (its <see cref="StealSource.Id"/>): a thief caught taking out of a building's window
    /// (<c>FUN_140794810</c> passes the window's building as the victim, <b>Verified</b> decompile); null for any other. The witness function
    /// (<c>FUN_140854d10</c>) resolves only a CHARACTER victim, so it reads this one as none.
    /// </summary>
    public string? VictimHolder { get; set; }
    /// <summary>
    /// Game seconds the crime stays fresh: counted down by the crime tick, cleared at or below 0; a witness sets it to 20 again.
    /// </summary>
    public float Timer { get; set; }
    /// <summary>
    /// Booked as a bounty already (the game's <c>+0xa4</c>): a crime is booked once; a new code clears it.
    /// </summary>
    public bool Booked { get; set; }
    /// <summary>
    /// Somebody has seen it (the HUD's "caught" message is posted once).
    /// </summary>
    public bool Witnessed { get; set; }
    /// <summary>
    /// The witnesses that have fired their witness event at the culprit for this crime, in the order they did (each fires it once:
    /// <see cref="CrimeSystem"/>'s witness reaction).
    /// </summary>
    internal List<CharacterId> Told { get; } = [];

    /// <summary>
    /// Adds the pending crime (code, victim faction, victim, timer, booked, witnessed, the witnesses told) to the world hash.
    /// </summary>
    internal void Hash(ref StateHasher h)
    {
        h.Add(0x50656E64);   // "Pend"
        h.Add((int)Code);
        h.Add(VictimFaction);
        h.Add(Victim);
        h.Add(Timer);
        h.Add(Booked);
        h.Add(Witnessed);
        h.Add(Told.Count);
        foreach (var told in Told) h.Add(told);
    }
}

/// <summary>
/// Pay the bail of a caged character (<see cref="ArrestSystem.BailFor"/>): a free player character near the cage pays, the jail's entry is erased and
/// the prisoner freed.
/// </summary>
public sealed record PayBailOrder(CharacterId Prisoner) : SimCommand;

/// <summary>
/// The carriers (the selection when empty) take the bodies they carry to the nearest free cage and put them in; a wanted captive pays its bounty
/// (<see cref="ArrestSystem.Claim"/>).
/// </summary>
public sealed record PutInCageOrder(IReadOnlyList<CharacterId> Carriers) : OrderCommand
{
    /// <summary>
    /// The cage to take them to (a clicked cage, Put in 108); null: the nearest free one.
    /// </summary>
    public string? Cage { get; init; }
}

/// <summary>
/// What the inspecting faction knows about a multiplayer NPC bounty payment.
/// </summary>
public enum BountyClaim : byte
{
    /// <summary>
    /// No claim to display.
    /// </summary>
    None,

    /// <summary>
    /// Paid before the server recorded the recipient.
    /// </summary>
    UnknownRecipient,

    /// <summary>
    /// Paid to the inspecting player's faction.
    /// </summary>
    OwnFaction,

    /// <summary>
    /// Paid to a different player's faction.
    /// </summary>
    OtherFaction
}

/// <summary>
/// A bounty line for the HUD (selected characters only): who wants the character, how much, for what, and the hours left (infinity: never
/// expires). <see cref="Local"/>: the entry under the local key (<see cref="CrimeSystem.LocalKey(World, int, System.Numerics.Vector3)"/>,
/// docs/game/ui-screens.md section 4), the null key's too where that is local.
/// </summary>
public readonly record struct BountyLine(string Faction, int Amount, string Crimes, double HoursLeft, bool Local = false)
{
    /// <summary>
    /// Payment status for this booking faction alone, without the recipient's identity.
    /// </summary>
    public BountyClaim Claim { get; init; }

    /// <summary>
    /// The faction's place in the world's faction list (-1: not known), so a replica can show the name its own data has for it.
    /// </summary>
    public int FactionIndex { get; init; } = -1;
}

/// <summary>
/// A crime booked by a police-like witness this tick (<see cref="CrimeSystem.BookingsOf"/>).
/// </summary>
public readonly record struct Booking(CharacterId Witness, CharacterId Culprit, int Faction);

/// <summary>
/// Settings of the <see cref="CrimeSystem"/>.
/// </summary>
public sealed record CrimeSettings
{
    /// <summary>
    /// The witness sweep and the bounty expiry run every this many ticks (engine choice: the game checks crimes in its per-character sense update,
    /// docs/game/perception.md).
    /// </summary>
    public int SweepEveryTicks { get; init; } = 15;
    /// <summary>
    /// A witness's daylight sight before its race's <c>vision range mult</c> (the original's 1500, <see cref="AggroSystem.OutdoorSight"/>).
    /// </summary>
    public float Sight { get; init; } = AggroSystem.OutdoorSight;
    /// <summary>
    /// Keep a <see cref="CrimeSystem.Log"/> of what happened (tests).
    /// </summary>
    public bool RecordLog { get; init; }
}

/// <summary>
/// What the crime system did: a crime set pending, seen, booked, or ended without a bounty; a bounty that expired or was cleared.
/// </summary>
public enum CrimeEventKind
{
    /// <summary>
    /// A crime was set pending on the culprit.
    /// </summary>
    Pending,
    /// <summary>
    /// A witness saw it.
    /// </summary>
    Witnessed,
    /// <summary>
    /// It was booked as a bounty.
    /// </summary>
    Booked,
    /// <summary>
    /// A bounty expired.
    /// </summary>
    Expired,
    /// <summary>
    /// A bounty was removed other than by expiry: paid as a fine or a bail, served or released from prison, cleared by dialogue or the debug menu.
    /// </summary>
    Cleared,
    /// <summary>
    /// A pending crime ended, booked or not: its timer ran out, a crime of another code replaced it, or the character's change of side dropped it
    /// (recruited, bought free, dismissed, its squad stored off screen).
    /// </summary>
    Lapsed,
}

/// <summary>
/// Why a crime stopped being pending or a bounty was cleared. The reason describes the operation that actually changed the ledger.
/// </summary>
public enum CrimeEndReason
{
    /// <summary>
    /// No ending reason was reported.
    /// </summary>
    None,
    /// <summary>
    /// A code mod pardoned the bounty.
    /// </summary>
    Pardoned,
    /// <summary>
    /// A dialogue effect cleared the bounty.
    /// </summary>
    Dialogue,
    /// <summary>
    /// A dialogue effect cleared the bounty after deducting money on the same line.
    /// </summary>
    PaidFine,
    /// <summary>
    /// Bail removed the jail's bounty.
    /// </summary>
    Bailed,
    /// <summary>
    /// A warden released the prisoner at the end of the sentence.
    /// </summary>
    SentenceServed,
    /// <summary>
    /// Another release from a cage cleared the bounty.
    /// </summary>
    Released,
    /// <summary>
    /// A debug command cleared the bounty.
    /// </summary>
    Debug,
    /// <summary>
    /// The pending crime's timer ran out.
    /// </summary>
    TimerElapsed,
    /// <summary>
    /// A different pending crime replaced it.
    /// </summary>
    Replaced,
    /// <summary>
    /// The character's pending crime was dropped on a change of side or when stored off screen.
    /// </summary>
    Dropped,
}

/// <summary>
/// One crime log line (and a crime observer's report, <see cref="ICrimeObserver"/>): the tick, what happened, the culprit, the crime code (none
/// for an expiry or a clearing, whose entry holds several), the faction (the victim's for <see cref="CrimeEventKind.Pending"/> and
/// <see cref="CrimeEventKind.Lapsed"/>, the witness's for <see cref="CrimeEventKind.Witnessed"/>, the booking faction's for
/// <see cref="CrimeEventKind.Booked"/>, the entry's for <see cref="CrimeEventKind.Expired"/> and <see cref="CrimeEventKind.Cleared"/>), the amount
/// (the bounty in all, for a booking, an expiry or a clearing) and the witness (<see cref="CharacterId.None"/> for none; the speaker who assigned
/// a bounty by dialogue).
/// </summary>
public readonly record struct CrimeEvent(long Tick, CrimeEventKind Kind, CharacterId Culprit, CrimeCode Code, int Faction,
    int Amount, CharacterId Witness)
{
    /// <summary>
    /// The pending crime's victim (<see cref="CharacterId.None"/> for none, and for an expiry).
    /// </summary>
    public CharacterId Victim { get; init; } = CharacterId.None;
    /// <summary>
    /// The faction the pending crime was against (-1 for an expiry or a clearing).
    /// </summary>
    public int VictimFaction { get; init; } = -1;
    /// <summary>
    /// The pending crime's victim when it is a building's holder of goods (<see cref="PendingCrime.VictimHolder"/>: the shop or store robbed); null
    /// otherwise.
    /// </summary>
    public string? VictimHolder { get; init; }
    /// <summary>
    /// The reason for a clearing or lapse, when the engine knows it.
    /// </summary>
    public CrimeEndReason EndReason { get; init; }
    /// <summary>
    /// Where the clearing or lapse happened, when known. This is the place of the ending, rather than the original crime.
    /// </summary>
    public CampaignTown EndTown { get; init; } = CampaignTown.None;
}

/// <summary>
/// What the crime rules need to know of the factions: who books bounties and whose goods are free.
/// </summary>
public sealed class CrimeFactions
{
    /// <summary>
    /// Per faction: books bounties, lawless, a bandit faction, hunts bounties (built once from the relations).
    /// </summary>
    readonly bool[] _books, _lawless, _bandit, _hunters;
    /// <summary>
    /// Per faction: its booking faction (<see cref="BookingKey"/>), -1 for none.
    /// </summary>
    readonly int[] _booking;

    /// <summary>
    /// Builds the per-faction flags from <paramref name="relations"/>: the booking key and the hunters after the first pass.
    /// </summary>
    public CrimeFactions(FactionRelations relations)
    {
        Relations = relations;
        int n = relations.Count;
        _books = new bool[n];
        _lawless = new bool[n];
        _bandit = new bool[n];
        _hunters = new bool[n];
        _booking = new int[n];
        for (int f = 0; f < n; f++)
        {
            var data = relations.Record(f);
            _books[f] = data.BooksBounties;
            _bandit[f] = data.FundamentalType == FundamentalType.Bandit;
            _lawless[f] = data.NotReal || _bandit[f];
        }
        for (int f = 0; f < n; f++)
        {
            var data = relations.Record(f);
            int legal = data.LegalSystem is { } id ? relations.IndexOf(id) : -1;
            _booking[f] = BookingKey(relations, f);
            _hunters[f] = data.FundamentalType == FundamentalType.Adventurer && legal >= 0 && !data.NotReal;
        }
    }

    /// <summary>
    /// The faction whose ledger entry <paramref name="f"/>'s bounties use (the game's <c>FUN_140851fb0</c> / <c>FUN_140852010</c>, economy.md 11.2,
    /// <b>Verified</b>): its <c>legal system</c> when it has one, else itself when it books bounties, else the null key
    /// (<see cref="BountyLedger.NoFaction"/>); -1 for a faction the relations do not know. The booking, the claims and every bounty lookup by a
    /// faction go through it.
    /// </summary>
    public int BookingOf(int f) => Relations.Contains(f) ? _booking[f] : -1;

    /// <summary>
    /// <see cref="BookingOf"/> computed from the relations (for code without the crime system's cache).
    /// </summary>
    public static int BookingKey(FactionRelations relations, int f)
    {
        if (!relations.Knows(f)) return -1;
        var data = relations.Record(f);
        int legal = data.LegalSystem is { } id ? relations.IndexOf(id) : -1;
        return legal >= 0 ? legal : data.BooksBounties ? f : BountyLedger.NoFaction;
    }

    /// <summary>
    /// The faction's NPCs hunt bounties (economy.md 11.8). <b>Engine choice</b>: nothing in the data flags bounty hunters; read here as
    /// <c>fundamental type</c> ADVENTURER with a <c>legal system</c>, which in the base data is exactly the faction Bounty Hunters (-> United Cities;
    /// <b>Verified</b> by probe of the FACTION records).
    /// </summary>
    public bool Hunts(int f) => Relations.Contains(f) && _hunters[f];

    /// <summary>
    /// The faction table the flags were built from.
    /// </summary>
    public FactionRelations Relations { get; }

    /// <summary>
    /// The faction books bounties (the game's faction flag <c>+0x40</c>: <c>fundamental type</c> LAW_ENFORCEMENT or <c>offers bounties</c>).
    /// </summary>
    public bool Books(int f) => Relations.Contains(f) && _books[f];
    /// <summary>
    /// A "lawless" faction (<c>not real</c>, or of <c>fundamental type</c> BANDIT): crimes against it are no crimes.
    /// </summary>
    public bool Lawless(int f) => !Relations.Contains(f) || _lawless[f];
    /// <summary>
    /// The faction is <c>not real</c> (the game's faction byte <c>+0x1d0</c>): the cage leave routine writes no escaped flag for its cages
    /// (<c>FUN_1403554b0</c>).
    /// </summary>
    public bool NotReal(int f) => Relations.Knows(f) && Relations.Record(f).NotReal;
    /// <summary>
    /// The faction is of <c>fundamental type</c> BANDIT.
    /// </summary>
    public bool Bandit(int f) => Relations.Contains(f) && _bandit[f];
    /// <summary>
    /// The faction's name, "?" for an unknown index.
    /// </summary>
    public string NameOf(int f) => Relations.Knows(f) ? Relations.Record(f).Name : "?";
}