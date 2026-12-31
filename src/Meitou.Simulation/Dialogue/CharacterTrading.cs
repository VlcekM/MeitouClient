using System.Globalization;
using System.Numerics;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Dialogue;

/// <summary>
/// The services of the character trading window (the original's <c>CharacterTrading_*</c> handlers).
/// </summary>
public enum CharacterTradeKind : byte
{
    /// <summary>
    /// The player sells slaves (<c>CharacterTrading_SlaveSelling</c>).
    /// </summary>
    SlaveSelling,
    /// <summary>
    /// The player buys slaves (<c>CharacterTrading_SlaveBuying</c>).
    /// </summary>
    SlaveBuying,
    /// <summary>
    /// The player buys animals (DA 48, <c>CharacterTrading_AnimalBuying</c>).
    /// </summary>
    AnimalBuying,
    /// <summary>
    /// The player pays bail (DA 43, <c>CharacterTrading_PrisonerBailout</c>).
    /// </summary>
    PrisonerBail
}

/// <summary>
/// One row of the window (<c>Kenshi_CharacterSelectionBox</c>): the character, its name, its price and the label/value lines of its two stats panels.
/// </summary>
public sealed record CharacterTradeRow(CharacterId Character, string Name, long Price, IReadOnlyList<(string Label, string Value)> Panel1,
    IReadOnlyList<(string Label, string Value)> Panel2);

/// <summary>
/// The open character trading window as the UI shows it (published with the snapshot): its title and confirm caption, the buyer's money (the slaver's
/// squad when selling, the player's when buying) and the rows. <see cref="Id"/> is new for every opening.
/// </summary>
public sealed record CharacterTradeView(long Id, CharacterTradeKind Kind, CharacterId Slaver, CharacterId Player, string Title,
    string ConfirmCaption, long BuyerMoney,
    IReadOnlyList<CharacterTradeRow> Rows);

/// <summary>
/// The window's confirm button with the characters of the ticked rows.
/// </summary>
public sealed record ConfirmCharacterTrade(IReadOnlyList<CharacterId> Selected) : SimCommand;
/// <summary>
/// Closes the character trading window without a trade (its cancel button, or the window closed).
/// </summary>
public sealed record CloseCharacterTrade : SimCommand;

/// <summary>
/// DA 41 / 42 (slaves), 43 (prisoner bail) and 48 (animals) (<c>FUN_140680560</c>,
/// docs/game/economy.md 11.5 and 12): the character trading window (<c>FUN_14072a880</c>), opened as the conversation closes, with the speaker as the
/// slaver, jailer or animal seller and the player character as the customer. Each seat has at most one window. It closes on confirm, cancel,
/// loss of the seat or when either participant is no longer awake (engine choice).
/// </summary>
sealed class CharacterTrading(DialogueSystem system, PopulationData data)
{
    /// <summary>
    /// How near the slaver a member of the customer's squad must be to be offered for sale (DA 41, 300 units, 3D).
    /// </summary>
    const float SlaveSaleRange = 300;
    /// <summary>
    /// DA 48's reach (<c>FUN_140680560</c>, <b>Observed</b>): the seller's faction's animals within 3000 units of it, and its own squad's within
    /// 2304.
    /// </summary>
    const float AnimalTownRange = 3000, AnimalSquadRange = 2304;
    /// <summary>
    /// An animal's base price (<c>FUN_1406a9440</c>, <b>Observed</b>): 14000 unless the line's val0 overrides it, times (age + 0.1).
    /// </summary>
    const int AnimalBasePrice = 14000;
    /// <summary>
    /// The stats a bought animal keeps a quarter of (<c>FUN_1406aa730</c>, <b>Observed</b>: CharStats +0x90, +0x94, +0x124, +0x120, +0x10c, +0xf0,
    /// +0xa4, +0x9c, +0xa8).
    /// </summary>
    static readonly StatsEnumerated[] TamedStats = [StatsEnumerated.Toughness, StatsEnumerated.Athletics, StatsEnumerated.MeleeDefence,
        StatsEnumerated.MeleeAttack,
        StatsEnumerated.MartialArts, StatsEnumerated.Dodge, StatsEnumerated.Stealth, StatsEnumerated.MassCombat, StatsEnumerated.Swimming];

    /// <summary>
    /// An open window: its id, kind, slaver, customer and rows.
    /// </summary>
    sealed record CharacterTrade(long Id, CharacterTradeKind Kind, CharacterId Slaver, CharacterId Player, IReadOnlyList<CharacterTradeRow> Rows);

    /// <summary>
    /// The window to open for each seat when its conversation ends (val0 the price override).
    /// </summary>
    readonly SortedDictionary<int, (CharacterTradeKind Kind, CharacterId Slaver, CharacterId Player, int Price)> _characterTradeAfter = [];

    /// <summary>
    /// The open windows, by seat.
    /// </summary>
    readonly SortedDictionary<int, CharacterTrade> _characterTrades = [];

    /// <summary>
    /// The open windows' published views, by seat.
    /// </summary>
    readonly SortedDictionary<int, CharacterTradeView> _characterTradeViews = [];

    /// <summary>
    /// The last window's <see cref="CharacterTradeView.Id"/>.
    /// </summary>
    long _characterTradeId;

    /// <summary>
    /// Builds the chains a sold character is put in, made on first use.
    /// </summary>
    CharacterAssembly? _chainAssembly;

    /// <summary>
    /// Seat 0's open window as the UI shows it (null: none).
    /// </summary>
    public CharacterTradeView? View => _characterTradeViews.GetValueOrDefault(0);

    /// <summary>
    /// The open window of <paramref name="seat"/> as the UI shows it (null: none).
    /// </summary>
    public CharacterTradeView? ViewOf(int seat) => _characterTradeViews.GetValueOrDefault(seat);

    /// <summary>
    /// Asks for the window a DA 41 / 42 / 43 / 48 line chose for <paramref name="seat"/>, opened by <see cref="OpenCharacterTrade"/> (val0 the price
    /// override).
    /// </summary>
    public void OpenAfter(int seat, CharacterTradeKind kind, CharacterId slaver, CharacterId player, int price) =>
        _characterTradeAfter[seat] = (kind, slaver, player, price);

    /// <summary>
    /// Closes <paramref name="seat"/>'s window without a trade.
    /// </summary>
    public void Close(int seat) => _characterTrades.Remove(seat);

    /// <summary>
    /// A slave's base price (<c>FUN_1406751f0</c>, economy.md section 12): clamp(trunc(strength x k + melee attack + dexterity x k) x RACE <c>buy
    /// value</c>, 1000, 20000), k the stats multiplier (1 for people). The stats are the raw values.
    /// </summary>
    public static int SlaveValue(CharacterCold c)
    {
        var stats = c.Stats;
        float k = stats?.Scale ?? 1;
        float sum = stats is null ? 0 : stats.Strength * k + stats[StatsEnumerated.MeleeAttack] + stats.Dexterity * k;
        return (int)Math.Clamp((int)sum * (c.Race?.BuyValue ?? 100), 1000, 20000);
    }

    /// <summary>
    /// The price the slaver pays for <paramref name="c"/> (<c>CharacterTrading_SlaveSelling</c>, <c>FUN_1406a6f50</c>): the override when above 0,
    /// else half the value within 200..2500.
    /// </summary>
    public static long SalePrice(CharacterCold c, int priceOverride) => priceOverride > 0 ? priceOverride : Math.Clamp(SlaveValue(c) / 2, 200, 2500);

    /// <summary>
    /// The price of buying <paramref name="c"/> free (<c>CharacterTrading_SlaveBuying</c>, <c>FUN_1406a7970</c>): the override when above 0, else its
    /// value; doubled for one of the player's faction.
    /// </summary>
    public static long PurchasePrice(World world, CharacterCold c, int priceOverride)
    {
        long price = priceOverride > 0 ? priceOverride : SlaveValue(c);
        return world.Players.Of(c.Faction) is not null ? price * 2 : price;
    }

    /// <summary>
    /// Opens the requested character trading window as the conversation ends, when the customer is a player character.
    /// </summary>
    public void OpenCharacterTrade(World world, int seat)
    {
        if (!_characterTradeAfter.Remove(seat, out var t)) return;

        var table = world.Characters;
        if (!table.TryResolveNext(t.Slaver, out int s) || !table.TryResolveNext(t.Player, out int p) || table.Cold(s) is not { } sc
            || table.Cold(p) is not { IsPlayer: true } pc)
        {
            return;
        }

        var rows = new List<CharacterTradeRow>();
        if (t.Kind == CharacterTradeKind.SlaveSelling)
        {
            AddSaleRows(rows, world, pc, s, t.Price);
        }
        else if (t.Kind == CharacterTradeKind.PrisonerBail)
        {
            if (system.Arrests is not { } arrests) return;

            foreach (var (id, _, price) in arrests.BailOffers(world, t.Slaver, t.Player))
            {
                if (table.TryResolveNext(id, out int slot) && table.Cold(slot) is { } prisoner)
                    rows.Add(PurchaseRow(world, id, prisoner, price, true));
            }

            if (rows.Count == 0) world.PostAbout(pc, Loc.Tr("Nobody here to bail out."));
        }
        else if (t.Kind == CharacterTradeKind.AnimalBuying)
        {
            foreach (var (id, ac) in AnimalsForSale(world, s, sc))
            {
                string name = world.ShownName(ac, ShownPlace.Window);
                rows.Add(new(id, name, AnimalPrice(ac, t.Price), AnimalPanel(ac), [(name, ""), ("Age:", AgeLine(ac))]));
            }
        }
        else
        {
            foreach (var (id, c) in SlavesForSale(world, s, sc))
                rows.Add(PurchaseRow(world, id, c, PurchasePrice(world, c, t.Price), false));
        }

        _characterTrades[seat] = new(++_characterTradeId, t.Kind, t.Slaver, t.Player, rows);
    }

    /// <summary>
    /// DA 41 offers living squad members in range of the slaver, the customer included.
    /// </summary>
    static void AddSaleRows(List<CharacterTradeRow> rows, World world, CharacterCold customer, int slaver, int price)
    {
        if (world.Squads.Find(customer.SquadId) is not { } squad) return;

        var table = world.Characters;
        foreach (var id in squad.Members)
        {
            if (!table.TryResolveNext(id, out int m) || table.Cold(m) is not { Medical.Dead: false } member) continue;
            if (Vector3.Distance(table.Next[m].Position, table.Next[slaver].Position) > SlaveSaleRange) continue;

            string name = world.ShownName(member, ShownPlace.Window);
            rows.Add(new(id, name, SalePrice(member, price),
                [("Name:", name), ("WARNING: Character will become a slave!", "")], []));
        }
    }

    /// <summary>
    /// DA 42 and 43 show the same stats. Bail also puts the prisoner's faction above Strength (FUN_1406ab890).
    /// </summary>
    CharacterTradeRow PurchaseRow(World world, CharacterId id, CharacterCold c, long price, bool bail)
    {
        var combat = StatLines(c, StatsEnumerated.Strength, StatsEnumerated.Dexterity, StatsEnumerated.Toughness, StatsEnumerated.MeleeAttack,
            StatsEnumerated.MeleeDefence);
        var skills = StatLines(c, StatsEnumerated.Labouring, StatsEnumerated.Farming, StatsEnumerated.Cooking, StatsEnumerated.Engineering,
            StatsEnumerated.Medic);

        if (bail && ((uint)c.Faction < (uint)data.Factions.Count || data.Relations.IsClan(c.Faction)))
        {
            string faction = world.ShownFactionName(c.Faction, data.FactionRecord(c.Faction));
            combat = [("Faction:", faction), .. combat];
        }

        return new(id, world.ShownName(c, ShownPlace.Window), price, combat, skills);
    }

    /// <summary>
    /// The slaves DA 42 offers: every living character in slave state 1 that is the slaver's. The original lists its platoon's ownership set
    /// (<c>FUN_1407956a0</c>, Platoon vfunc 0x98 = <c>+0x148</c>, <b>Verified</b>), which the owner setter fills with the slaves owned by a member of
    /// that platoon: those that obey the slaver's squad here. Engine stand-ins for the building owner hand a caging gives (<c>FUN_140330600</c>;
    /// Meitou's building owner is a faction): caged in a cage of that squad's home building (a slave shop's stock, whatever faction owns it), or owned
    /// by the slaver's faction within <see cref="SlaveSaleRange"/> of the slaver. A slave of the faction held elsewhere (another town, a caravan) or
    /// an uncaged one out in the town is not offered (#425).
    /// </summary>
    static List<(CharacterId Id, CharacterCold Cold)> SlavesForSale(World world, int slaver, CharacterCold sc)
    {
        var table = world.Characters;
        var found = new List<(CharacterId Id, CharacterCold Cold)>();
        string? home = world.Squads.Find(sc.SquadId)?.HomeBuilding?.Key;
        var at = table.Next[slaver].Position;
        foreach (int i in table.Slots(ColdColumn.SlaveState, 1))
        {
            if (!table.Next[i].Alive || table.Cold(i) is not { SlaveState: 1, Medical.Dead: false } c) continue;

            bool obeys = c.SlaveMaster >= 0 && c.SlaveMaster == sc.SquadId;
            bool stocked = home is not null && c.IsImprisoned && c.InWhat is { } cage && world.Fixtures.Find(cage)?.Building == home;
            bool owned = sc.Faction >= 0 && c.SlaveOwner == sc.Faction && Vector3.Distance(table.Next[i].Position, at) <= SlaveSaleRange;
            if (obeys || stocked || owned) found.Add((table.IdOf(i), c));
        }
        return found;
    }

    /// <summary>
    /// The animals DA 48 offers (<c>FUN_140680560</c>, <b>Observed</b>): every living animal of the seller's faction within
    /// <see cref="AnimalTownRange"/> of it that belongs to the seller's town (engine reading of the original's test that the animal's town is the
    /// seller's: the same <see cref="Squad.Town"/>), then the animals of the seller's own squad within <see cref="AnimalSquadRange"/> not listed yet.
    /// </summary>
    static List<(CharacterId Id, CharacterCold Cold)> AnimalsForSale(World world, int seller, CharacterCold sc)
    {
        var table = world.Characters;
        var found = new List<(CharacterId Id, CharacterCold Cold)>();
        var at = table.Next[seller].Position;
        int town = world.Squads.Find(sc.SquadId)?.Town ?? -1;
        bool Near(int slot, float range) => Vector3.Distance(table.Next[slot].Position, at) <= range;
        for (int i = 0; i < table.HighWater; i++)
            if (town >= 0 && table.Next[i].Alive && table.Cold(i) is { Animal: not null, Medical.Dead: false, IsPlayer: false } ac
                && ac.Faction == sc.Faction && Near(i, AnimalTownRange)
                && (world.Squads.Find(ac.SquadId)?.Town ?? -1) == town)
                found.Add((table.IdOf(i), ac));
        if (world.Squads.Find(sc.SquadId) is { } own)
            foreach (var id in own.Members)
                if (table.TryResolveNext(id, out int m) && table.Cold(m) is { Animal: not null, Medical.Dead: false } ac && Near(m, AnimalSquadRange)
                    && !found.Exists(f => f.Id == id))
                    found.Add((id, ac));
        return found;
    }

    /// <summary>
    /// An animal's price (<c>FUN_1406a9440</c>): the override when above 0, else <see cref="AnimalBasePrice"/>, times (age + 0.1), truncated.
    /// </summary>
    public static long AnimalPrice(CharacterCold c, int priceOverride) =>
        (int)(((c.Stats?.Scale ?? 1) + 0.1f) * (priceOverride > 0 ? priceOverride : AnimalBasePrice));

    /// <summary>
    /// The first panel of an animal's row (<c>FUN_1406a9440</c>): "Strength:" and "Melee Attack:" as whole stats read through the age, "Gender:"
    /// Female or Male (the look's <c>sex female</c>; Meitou draws every animal male).
    /// </summary>
    static (string, string)[] AnimalPanel(CharacterCold c)
    {
        float k = c.Stats?.Scale ?? 1;
        string Whole(StatsEnumerated stat) => ((int)((c.Stats?[stat] ?? 0) * k)).ToString(CultureInfo.InvariantCulture);
        return [("Strength:", Whole(StatsEnumerated.Strength)), ("Melee Attack:", Whole(StatsEnumerated.MeleeAttack)),
            ("Gender:", c.Appearance?.Female == true ? "Female" : "Male")];
    }

    /// <summary>
    /// The Age row: the English age word (<see cref="AnimalData.AgeWord"/>, translated by the client UI) and the age x 100, as "Adult (85)".
    /// </summary>
    static string AgeLine(CharacterCold c)
    {
        float age = c.Stats?.Scale ?? 1;
        return $"{AnimalData.AgeWord(age)} ({((int)(age * 100)).ToString(CultureInfo.InvariantCulture)})";
    }

    /// <summary>
    /// One label/value line per stat: its English <c>main.pot</c> <c>msgid</c> and its whole raw value.
    /// </summary>
    static (string, string)[] StatLines(CharacterCold c, params StatsEnumerated[] stats) =>
        [.. stats.Select(s => (StatName(s), ((int)(c.Stats?[s] ?? 0)).ToString(CultureInfo.InvariantCulture)))];

    /// <summary>
    /// A stat's <c>CharacterTrading</c> label (<c>FUN_1406a7970</c>, <c>main.pot</c> <c>msgid</c>s with trailing colons).
    /// </summary>
    static string StatName(StatsEnumerated s) => s switch
    {
        StatsEnumerated.MeleeAttack => "Melee Attack:",
        StatsEnumerated.MeleeDefence => "Melee Defence:",
        _ => s + ":",
    };

    /// <summary>
    /// The money shown and checked on confirm: the player's when buying or paying bail, else the slaver's purse (its shop's money
    /// for a trader), with <see cref="World.SlaveSaleFix"/> (Meitou, #2615) at least the price of every row, as the purse is never paid from.
    /// </summary>
    long BuyerMoney(World world, CharacterTrade t)
    {
        if (t.Kind != CharacterTradeKind.SlaveSelling) return CustomerFaction(world, t).Money;

        long purse = SlaverPurse(world, t);
        return world.SlaveSaleFix ? Math.Max(purse, t.Rows.Sum(r => r.Price)) : purse;
    }

    /// <summary>
    /// The money in the slaver's squad purse (0 when the slaver or its squad is gone).
    /// </summary>
    static long SlaverPurse(World world, CharacterTrade t) =>
        world.Characters.TryResolveNext(t.Slaver, out int s) && world.Squads.Find(world.Characters.Cold(s)!.SquadId) is { } squad ? squad.Money : 0;

    /// <summary>
    /// Closes any open window whose seat is gone or whose slaver or customer is no longer awake (engine choice).
    /// </summary>
    public void KeepCharacterTrade(World world)
    {
        if (_characterTrades.Count == 0) return;

        var table = world.Characters;
        List<int>? closed = null;

        foreach (var (seat, t) in _characterTrades)
        {
            if (world.Players.Seat(seat) is null || !table.TryResolveNext(t.Slaver, out int s) || !table.TryResolveNext(t.Player, out int p)
                || !DialogueSystem.Awake(table, s) || !DialogueSystem.Awake(table, p))
            {
                (closed ??= []).Add(seat);
            }
        }

        if (closed is null) return;

        foreach (int seat in closed) _characterTrades.Remove(seat);
    }

    /// <summary>
    /// Rebuilds the published views of all open windows.
    /// </summary>
    public void RefreshCharacterTrade(World world)
    {
        _characterTradeViews.Clear();

        foreach (var (seat, t) in _characterTrades)
        {
            var (title, confirm) = t.Kind switch
            {
                CharacterTradeKind.SlaveBuying => ("Buying Slaves", "Buy"),
                CharacterTradeKind.AnimalBuying => ("Buying Animals", "Buy"),
                CharacterTradeKind.PrisonerBail => ("Pay Bounty", "Pay"),
                _ => ("Selling Slaves", "Sell"),
            };
            _characterTradeViews[seat] = new(t.Id, t.Kind, t.Slaver, t.Player, title, confirm,
                BuyerMoney(world, t), t.Rows);
        }
    }

    /// <summary>
    /// The confirm (<c>FUN_1406add20</c> buying, <c>FUN_1406a7740</c> selling): the ticked rows whose characters are still eligible and not dead are
    /// traded and the window closes. The window's gate (<c>FUN_1407281c0</c>: a row ticked, the total within the buyer's money) is checked again here,
    /// as the money may have moved since the click.
    /// </summary>
    public void ConfirmTrade(World world, PlayerSeat seat, IReadOnlyList<CharacterId> selected)
    {
        if (!_characterTrades.Remove(seat.Id, out var t)) return;

        long buyerMoney = BuyerMoney(world, t);
        var table = world.Characters;
        if (!table.TryResolveNext(t.Slaver, out int s) || table.Cold(s) is not { } sc) return;

        if (t.Kind == CharacterTradeKind.PrisonerBail)
        {
            ConfirmBail(world, t, selected, buyerMoney);
            return;
        }

        var customer = CustomerFaction(world, t);
        var chosen = new List<(int Slot, CharacterCold Cold, long Price)>();

        foreach (var row in t.Rows)
        {
            if (selected.Contains(row.Character) && table.TryResolveNext(row.Character, out int c)
                && table.Cold(c) is { Medical.Dead: false } cc && StillEligible(t.Kind, cc, customer))
            {
                chosen.Add((c, cc, row.Price));
            }
        }

        long total = chosen.Sum(x => x.Price);
        if (chosen.Count == 0 || total > buyerMoney) return;

        if (t.Kind == CharacterTradeKind.AnimalBuying)
        {
            BuyAnimals(world, seat, t, s, chosen, total);
            return;
        }

        foreach (var (slot, c, _) in chosen)
        {
            if (t.Kind == CharacterTradeKind.SlaveBuying) BuyFree(world, slot, c, sc, t.Player);
            else Sell(world, c, sc, t.Player);
        }

        if (t.Kind == CharacterTradeKind.SlaveSelling)
        {
            customer.Money += total;   // the slaver's purse is not touched
            if (total > 0)
                world.Economy?.Record(world, Trading.EconomyEvent.Cash(world.Tick, Trading.EconomyFlowKind.Inflow,
                    Trading.EconomySource.SlaveSale, total, -1, customer.Index, chosen.Count));
        }
        else if (customer.Money >= total)
        {
            customer.Money -= total;
            if (total > 0)
                world.Economy?.Record(world, Trading.EconomyEvent.Cash(world.Tick, Trading.EconomyFlowKind.Outflow,
                    Trading.EconomySource.SlavePurchase, total, customer.Index, -1, chosen.Count));
        }
    }

    /// <summary>
    /// Recheck the desk's offers before paying. Skip released prisoners and never charge more than the displayed price.
    /// </summary>
    void ConfirmBail(World world, CharacterTrade trade, IReadOnlyList<CharacterId> selected, long money)
    {
        if (system.Arrests is not { } arrests) return;

        var prices = arrests.BailOffers(world, trade.Slaver, trade.Player)
            .ToDictionary(o => o.Prisoner, o => o.Price);
        var chosen = trade.Rows
            .Where(row => selected.Contains(row.Character) && prices.TryGetValue(row.Character, out int price) && price == row.Price)
            .ToList();

        if (chosen.Sum(row => row.Price) > money) return;

        foreach (var row in chosen) arrests.PayBail(world, row.Character, trade.Player);
    }

    /// <summary>
    /// Whether a listed row's character is still eligible at confirm time (guards against another seat buying the same animal or slave first).
    /// </summary>
    static bool StillEligible(CharacterTradeKind kind, CharacterCold c, PlayerFaction customer) => kind switch
    {
        CharacterTradeKind.AnimalBuying => !c.IsPlayer && c.Animal is not null,
        CharacterTradeKind.SlaveBuying => c.SlaveState == 1,
        _ => c.IsPlayer && c.Faction == customer.Index,
    };

    /// <summary>
    /// The human faction of the window's customer, whose money the window shows and trades with (the first's when the customer is gone).
    /// </summary>
    static PlayerFaction CustomerFaction(World world, CharacterTrade t) =>
        world.Players.OfOrFirst(world.Characters.TryResolveNext(t.Player, out int p) ? world.Characters.Cold(p) : null);

    /// <summary>
    /// One slave bought free (<c>FUN_1406add20</c>): no longer owned (a member of type slave becomes a plain member,
    /// <see cref="Locks.FixtureRegistry.ClearSlave"/>); out of a squad of others into a new squad of the old one's template
    /// (<c>FUN_1405ce4e0</c>, <see cref="DialogueSystem.Separate"/>; it does not join the player); its cage unlocked and left; slave state 0; its AI
    /// reset; its worn shackles unlocked (still worn); event 51 at it with the player character as the target; relations toward the player's faction:
    /// the slaver's +1, its own +4. Engine choice: event 51 fires after it is out of its cage (the original fires it first; Meitou's events need a
    /// free speaker). The order 133 the confirm gives (queue cleared, <see cref="Locks.FreedPrisoner"/>) finds the hold already cleared and does
    /// nothing (<see cref="Locks.FixtureRegistry.GetOutLegit"/>), so the bought one stands at the cage's exit spot and its own AI goes on.
    /// </summary>
    void BuyFree(World world, int slot, CharacterCold c, CharacterCold slaver, CharacterId player)
    {
        var table = world.Characters;
        var id = table.IdOf(slot);
        system.Separate(world, id);
        if (c.IsImprisoned && world.Fixtures.Release(world, id)) world.Fixtures.NoteHeld(world, id, Locks.HeldCause.Bought, player);
        Locks.FixtureRegistry.ClearSlave(world, c);
        c.Freed = true;   // status +0xea = 1 (FUN_1406add20, Verified)
        c.Ai = null;
        c.Fleeing = false;
        Crime.CrimeSystem.DropPending(world, slot, c);
        if (Locks.LockSystem.WornShackles(c)?.Lock is { } l) l.Locked = false;
        Locks.FreedPrisoner.Give(world, slot);   // 133, its queue cleared: the hold is cleared already, so the leave does nothing

        // its (new) squad remembers the buyer as the one who freed it (FUN_1406add20, Observed)
        system.Memory.Remember(world, c.SquadId, player, MemoryTag.FreedMe);
        system.FireEvent(world, id, player, DialogueSystem.BoughtMeFromSlavery);
        ChangeTowardPlayer(world, slaver.Faction, 1, player);
        ChangeTowardPlayer(world, c.Faction, 4, player);
    }

    /// <summary>
    /// The animal buying confirm (<c>FUN_1406aac20</c>, docs/game/animals.md "Buying animals", <b>Observed</b>): refused with a "Character Limit
    /// Reached" message when the player faction has fewer free places (CONSTANTS <c>max faction size</c> less its characters) than ticked rows, the
    /// window staying open. Otherwise each bought animal has its AI orders dropped, keeps a quarter of its combat, athletic and stealth stats
    /// (<see cref="TamedStats"/>) and joins the player as a recruit does; what its backpack held goes back to the seller's squad, each item into the
    /// first backpack of the seller's squad members (from the last member back) that takes it, the rest destroyed. Then the total is taken from the
    /// player's money. The original then opens the in-play character editor (mode 1) on the animals bought, none when none was
    /// (<see cref="DialogueSystem.OpenAnimalEditor"/>).
    /// </summary>
    void BuyAnimals(World world, PlayerSeat seat, CharacterTrade t, int seller, List<(int Slot, CharacterCold Cold, long Price)> chosen, long total)
    {
        var table = world.Characters;
        var customerFaction = CustomerFaction(world, t);
        int free = SquadManagement.HeadCap(world, customerFaction, data.Bodies.MaxFactionSize) - SquadManagement.CappedHeads(world, customerFaction);

        if (chosen.Count > free)
        {
            _characterTrades[seat.Id] = t;   // the original returns before closing
            world.Post(customerFaction, free <= 0 ? Loc.Tr("You cannot hire any more characters")
                : free == 1 ? Loc.Tr("You can only hire {1} more character", free) : Loc.Tr("You can only hire {1} more characters", free));
            return;
        }

        if (!table.TryResolveNext(t.Player, out int p) || table.Cold(p) is not { IsPlayer: true } buyer) return;

        var sellerSquad = world.Squads.Find(table.Cold(seller)!.SquadId);
        var buyerSeat = seat.Faction == customerFaction ? seat : world.Players.SeatOrFirst(customerFaction);
        var bought = new List<CharacterId>();

        foreach (var (slot, c, _) in chosen)
        {
            c.Ai = null;
            if (c.Stats is { } stats) foreach (var stat in TamedStats) stats[stat] = stats.Stored(stat) * 0.25f;

            var packed = c.Inventory?.Backpack?.Contents is { } bag ? bag.All().ToList() : [];
            foreach (var item in packed) c.Inventory!.Remove(item);

            if (!DialogueSystem.JoinPlayer(world, data, slot, buyerSeat, buyer)) continue;

            foreach (var item in packed) GiveBack(world, sellerSquad, item);
            bought.Add(table.IdOf(slot));
        }

        if (customerFaction.Money >= total)
        {
            customerFaction.Money -= total;
            if (total > 0)
                world.Economy?.Record(world, Trading.EconomyEvent.Cash(world.Tick, Trading.EconomyFlowKind.Outflow,
                    Trading.EconomySource.AnimalPurchase, total, customerFaction.Index, -1, chosen.Count));
        }

        system.OpenAnimalEditor(buyerSeat.Id, t.Slaver, bought);
    }

    /// <summary>
    /// Puts an item from a bought animal's bag into the first backpack of <paramref name="squad"/>'s members, from the last member back, that takes
    /// it; none: it is gone.
    /// </summary>
    static void GiveBack(World world, Squad? squad, Items.ItemInstance item)
    {
        if (squad is null) return;
        var table = world.Characters;
        for (int k = squad.Members.Count - 1; k >= 0; k--)
            if (table.TryResolveNext(squad.Members[k], out int m) && table.Cold(m)?.Inventory?.Backpack?.Contents is { } bag && bag.Add(item)) return;
    }

    /// <summary>
    /// One character sold (<c>FUN_1406a7740</c>): it becomes the slaver faction's slave (state 1, "{1} has been enslaved" for a free player-faction
    /// character) and stays in its squad and faction; its squad remembers the customer as its captor (long-term tag 5 MY_CAPTOR, <b>Observed</b>);
    /// relations toward the player's faction: the slaver's +4, the sold one's own -4; it obeys the slaver's squad (job 187) and is chained
    /// (<see cref="Chain"/>).
    /// </summary>
    internal void Sell(World world, CharacterCold c, CharacterCold slaver, CharacterId customer)
    {
        Locks.FixtureRegistry.Enslave(world, c, slaver.Faction, slaver.SquadId);
        Chain(c);
        system.Memory.Remember(world, c.SquadId, customer, MemoryTag.Captor);
        ChangeTowardPlayer(world, slaver.Faction, 4, customer);
        ChangeTowardPlayer(world, c.Faction, -4, customer);
    }

    /// <summary>
    /// Chains a character (<see cref="CharacterAssembly.Chain"/>).
    /// </summary>
    void Chain(CharacterCold c) => (_chainAssembly ??= new CharacterAssembly(data)).Chain(c);

    /// <summary>
    /// Changes <paramref name="faction"/>'s relation toward the faction of the player's character <paramref name="actor"/> who traded by the amount
    /// (not for that faction itself or an unknown one).
    /// </summary>
    void ChangeTowardPlayer(World world, int faction, int amount, CharacterId actor)
    {
        var player = world.Players.OfOrFirst(DialogueSystem.Cold(world, actor));
        if (!player.Exists || faction == player.Index || !data.Relations.Knows(faction)) return;
        system.ChangeRelation(world, faction, player.Index, amount, new(RelationCauseType.Trade, actor));
    }
}