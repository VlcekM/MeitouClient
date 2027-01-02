using System.Numerics;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Crime;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Progression;

/// <summary>
/// Faction proofs, single-day leases and the player's selected icon. No player-supplied names or RGB values enter chat.
/// </summary>
static class BadgeRentals
{
    /// <summary>
    /// CPU Unit in the base game.
    /// </summary>
    const string Cpu = "43394-changes_otto.mod";

    /// <summary>
    /// Base-game faction record IDs used for title eligibility and leader deliveries.
    /// </summary>
    const string HolyNation = "1083-gamedata.base", UnitedCities = "defaultEmpireFactionSID",
        ShekKingdom = "11624-Dialogue (10).mod", SlaveTraders = "1084-gamedata.base";

    /// <summary>
    /// Base-game faction leader character record IDs.
    /// </summary>
    const string Phoenix = "17225-Dialogue.mod", Tengu = "51751-Dialogue.mod", Esata = "43159-Dialogue.mod";

    /// <summary>
    /// Base-game Slave Traders shopkeeper record IDs (<c>Slave Trader</c> in <c>gamedata.base</c>, <c>Slaver Boss</c> in <c>rebirth.mod</c>).
    /// </summary>
    const string SlaveTrader = "5288-gamedata.base", SlaverBoss = "54572-rebirth.mod";

    /// <summary>
    /// Base-game Human race group and member race IDs (Greenlander, Scorchlander).
    /// </summary>
    const string HumanGroup = "42900-rebirth.mod", Greenlander = "17-gamedata.quack", Scorchlander = "18019-gamedata.base";

    /// <summary>
    /// Maximum distance to a faction leader or Slave Trader for a confirmed delivery.
    /// </summary>
    const float DeliveryRange = 300f;

    /// <summary>
    /// Faction and leader record IDs for one unlockable faction badge.
    /// </summary>
    static (string FactionId, string LeaderId) LeaderOf(int badge) => badge switch
    {
        ChatBadge.Inquisitor => (HolyNation, Phoenix),
        ChatBadge.Noble => (UnitedCities, Tengu),
        ChatBadge.Unbroken => (ShekKingdom, Esata),
        _ => ("", ""),
    };

    /// <summary>
    /// Whether <paramref name="race"/> belongs to the Human race group (Greenlander, Scorchlander, or modded Human subraces).
    /// </summary>
    static bool IsHuman(RaceData? race) =>
        race is not null && (race.GroupId == HumanGroup || race.StringId is Greenlander or Scorchlander);

    /// <summary>
    /// Accept only a surviving combatant the seat controls inside its defending town.
    /// </summary>
    internal static bool HasDefender(World world, PlayerSeat seat, PlayerTown town)
    {
        foreach (var squad in world.Squads.All)
        {
            if (squad.Faction != seat.Faction.Index || !seat.MayControl(squad.Id)) continue;
            foreach (var id in squad.Members)
            {
                if (!HubWorks.TryActor(world, seat, id, out int slot) || world.Characters.Cold(slot) is not { } c) continue;
                if (!c.InCombat && c.CombatEndedTick < world.Tick - 120 / world.TickSeconds) continue;
                if (Vector3.Distance(world.Characters.Next[slot].Position, town.Position) <= town.Radius) return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Current relations and the entire living clan, regardless of controller or online status: Humans only and no fitted prosthetics.
    /// </summary>
    static bool Pure(World world, PopulationData data, PlayerSeat seat)
    {
        int holy = data.FactionIndex(HolyNation);
        if (holy < 0 || data.Relations.Get(holy, seat.Faction.Index) < 50) return false;

        var table = world.Characters;
        for (int i = 0; i < table.HighWater; i++)
        {
            if (!table.Next[i].Alive || table.Cold(i) is not { IsPlayer: true, Medical.Dead: false } c) continue;
            if (c.Faction != seat.Faction.Index) continue;

            if (DialogueSystem.HasRobotLimbs(c)) return false;
            if (c.Animal is null && !IsHuman(c.Race)) return false;
        }

        return true;
    }

    /// <summary>
    /// Finds a custom title owned by <paramref name="identity"/> by case-insensitive name.
    /// </summary>
    internal static CustomTitle? FindCustomTitle(ProjectLedger state, string identity, string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || !state.CustomTitles.TryGetValue(identity, out var list)) return null;

        for (int i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i].Name, name, StringComparison.OrdinalIgnoreCase)) return list[i];
        }

        return null;
    }

    /// <summary>
    /// No catch-up payments after absence or downtime. Losing eligibility cancels consent without erasing the proof.
    /// </summary>
    internal static bool Check(World world, PopulationData data, PlayerSeat seat, Charter member, int awards, CustomTitle? activeCustom,
        long now, long previous)
    {
        bool pure = Pure(world, data, seat);
        if (!Leadership.Leads(seat) || member.Badge == ChatBadge.Inquisitor && !pure) member.Renew = false;
        long until = member.Until;
        member.Terms = member.Terms.Advance(now);
        if (member.Badge == ChatBadge.Custom)
        {
            member.Renew = false;
            if (activeCustom is null)
            {
                member.Badge = 0;
                member.CustomTitle = "";
            }
            else
            {
                member.CustomTitle = activeCustom.Name;
            }

            return pure;
        }

        bool granted = ChatBadge.HasAward(awards, member.Badge);
        if (ChatBadge.IsAward(member.Badge) || granted)
        {
            member.Renew = false;
            if (!granted) member.Badge = 0;
            return pure;
        }

        if (until > now) return pure;

        int price = ProgressionView.Rent(member.Badge);
        if (member.Renew && previous > 0 && previous < until && now - previous <= 60 && seat.Faction.Money >= price)
        {
            seat.Faction.Money -= price;
            member.Terms = member.Terms.Paid(member.Badge, now + 86400);
        }
        else
        {
            member.Renew = false;
            member.Badge = 0;
        }

        return pure;
    }

    /// <summary>
    /// Mutate only this seat's current lease. A stale menu cannot authorize a second payment.
    /// </summary>
    internal static void Apply(World world, PopulationData data, ProjectLedger state, PlayerSeat seat, Charter member, ProjectOrder order, long now)
    {
        if (order.Selection != member.Badge) return;
        long quote = order.Action == ProjectAction.Wear && order.Value > 0 ? member.Terms.End(order.Value) : member.Until;
        if (order.Quote != quote) return;

        switch (order.Action)
        {
            case ProjectAction.Ink when order.Value is >= 0 and <= 5:
                member.Ink = order.Value;
                break;
            case ProjectAction.Renew when member.Until > now && !member.Hidden && Leadership.Leads(seat):
                member.Renew = order.Value == 1;
                break;
            case ProjectAction.Wear when order.Value == 0:
                member.Hidden = true;
                member.Renew = false;
                break;
            case ProjectAction.Wear when order.Value == ChatBadge.Custom
                && FindCustomTitle(state, seat.MemberKey, order.Item) is { } custom:
                member.Renew = false;
                member.Badge = ChatBadge.Custom;
                member.CustomTitle = custom.Name;
                member.Hidden = false;
                break;
            case ProjectAction.Wear when ChatBadge.HasAward(state.Awards.GetValueOrDefault(seat.MemberKey), order.Value):
                member.Renew = false;
                member.Badge = order.Value;
                member.CustomTitle = "";
                if (member.Ink == 0 && !ChatBadge.IsAward(order.Value)) member.Ink = order.Value;
                member.Hidden = false;
                break;
            case ProjectAction.Wear when order.Value is >= 1 and <= 3:
                Wear(world, data, seat, member, order, now);
                break;
            case ProjectAction.Donate when member.Donations < 10 && Leadership.Leads(seat):
                Donate(world, data, state, seat, member, order.Actor);
                break;
            case ProjectAction.Deliver when order.Value is >= 1 and <= 3:
                Deliver(world, data, seat, member, order.Value, order.Actor);
                break;
        }
    }

    /// <summary>
    /// Check all requirements before consuming a CPU or the one-time charter payment.
    /// </summary>
    static void Wear(World world, PopulationData data, PlayerSeat seat, Charter member, ProjectOrder order, long now)
    {
        if (order.Quote > now)
        {
            if (member.Badge != order.Value) member.Renew = false;
            member.Badge = order.Value;
            member.CustomTitle = "";
            member.Hidden = false;
            return;
        }

        if (!Leadership.Leads(seat) || order.Quote != 0) return;
        int price = ProgressionView.Rent(order.Value);
        if (order.Value == ChatBadge.Noble && !member.Noble) price += ProgressionView.Charter;
        if (seat.Faction.Money < price) return;

        if (order.Value == ChatBadge.Inquisitor)
        {
            if (!Pure(world, data, seat) || !TitleProofs.Has(member.Proofs, TitleProofs.InquisitorBounty)) return;
            if (!member.Cpu)
            {
                if (!HubWorks.TryActor(world, seat, order.Actor, out int slot)) return;
                if (HubWorks.Take(world.Characters.Cold(slot)?.Inventory, Cpu, 1) != 1) return;
                member.Cpu = true;
            }
        }
        else if (order.Value == ChatBadge.Noble)
        {
            if (member.Donations < 10 || !TitleProofs.Has(member.Proofs, TitleProofs.NobleBounty)) return;
            member.Noble = true;
        }
        else
        {
            bool leaders = TitleProofs.Has(member.Proofs, TitleProofs.UnbrokenPhoenix)
                && TitleProofs.Has(member.Proofs, TitleProofs.UnbrokenTengu);
            if (!member.Defended || !TitleProofs.Has(member.Proofs, TitleProofs.UnbrokenBounty) || !leaders) return;
        }

        seat.Faction.Money -= price;
        member.Renew = false;
        member.Badge = order.Value;
        member.CustomTitle = "";
        if (member.Ink == 0) member.Ink = order.Value;
        member.Hidden = false;
        member.Terms = member.Terms.Paid(member.Badge, now + 86400);
    }

    /// <summary>
    /// Hands a carried bounty (&gt; 50,000 Cats payout) or alive faction leader (Phoenix / Tengu for Unbroken) to the target title's faction leader.
    /// </summary>
    static void Deliver(World world, PopulationData data, PlayerSeat seat, Charter member, int badge, CharacterId actorId)
    {
        if (!HubWorks.TryActor(world, seat, actorId, out int slot)) return;

        var table = world.Characters;
        if (table.Cold(slot) is not { } carrier || !table.TryResolveNext(carrier.Carrying, out int capSlot)) return;
        if (table.Cold(capSlot) is not { } captive) return;

        var (factionId, leaderRecordId) = LeaderOf(badge);
        int leaderFaction = data.FactionIndex(factionId);
        if (leaderFaction < 0 || data.Relations.IsHostile(leaderFaction, seat.Faction.Index)) return;

        var leaderId = FindNearbyLeader(table, slot, leaderRecordId, leaderFaction, data, seat.Faction.Index);
        if (leaderId.IsNone) return;

        bool alive = captive.Medical is not { Dead: true };
        bool isPhoenix = badge == ChatBadge.Unbroken && captive.RecordId == Phoenix && alive
            && !TitleProofs.Has(member.Proofs, TitleProofs.UnbrokenPhoenix);
        bool isTengu = badge == ChatBadge.Unbroken && captive.RecordId == Tengu && alive
            && !TitleProofs.Has(member.Proofs, TitleProofs.UnbrokenTengu);

        int bountyBit = TitleProofs.BountyBit(badge);
        var entry = captive.Bounties?.BookedFor(data.Relations, leaderFaction);
        int expectedPayout = entry is { Amount: > 0, Claimed: false } ? (alive ? entry.Amount : entry.Amount / 2) : 0;
        bool qualifiesBounty = expectedPayout > ProgressionView.BountyThreshold && !TitleProofs.Has(member.Proofs, bountyBit);
        if (!isPhoenix && !isTengu && !qualifiesBounty) return;

        var arrests = world.SystemOf<ArrestSystem>();
        int paid = 0;
        if (arrests is not null && entry is { Amount: > 0, Claimed: false })
            paid = arrests.PayBounty(world, leaderId, actorId);

        if (isPhoenix) member.Proofs |= TitleProofs.UnbrokenPhoenix;
        if (isTengu) member.Proofs |= TitleProofs.UnbrokenTengu;
        if (paid > ProgressionView.BountyThreshold || (arrests is null && qualifiesBounty)) member.Proofs |= bountyBit;

        arrests?.TakeOver(world, leaderId, actorId);
        string captiveName = captive.Name;
        string leaderName = table.TryResolveNext(leaderId, out int lSlot) ? table.Cold(lSlot)?.Name ?? "" : "";
        world.Post(seat.Faction, Loc.Tr("Delivered {1} to {2}.", captiveName, leaderName));
    }

    /// <summary>
    /// Finds the nearest living, awake, non-hostile matching faction leader within <see cref="DeliveryRange"/>.
    /// </summary>
    static CharacterId FindNearbyLeader(CharacterTable table, int carrierSlot, string leaderRecordId, int leaderFaction,
        PopulationData data, int playerFaction)
    {
        var origin = table.Next[carrierSlot].Position;
        CharacterId best = CharacterId.None;
        float bestDist = DeliveryRange;
        for (int i = 0; i < table.HighWater; i++)
        {
            if (i == carrierSlot || !table.Next[i].Alive) continue;
            if (table.Cold(i) is not { Medical.Dead: false, SlaveState: 0 } c || c.RecordId != leaderRecordId) continue;
            if (data.Relations.IsHostile(c.Faction, playerFaction) || data.Relations.IsHostile(leaderFaction, playerFaction)) continue;
            if (!DialogueSystem.Awake(table, i)) continue;

            float dist = Vector3.Distance(table.Next[i].Position, origin);
            if (dist > bestDist) continue;

            bestDist = dist;
            best = table.IdOf(i);
        }

        return best;
    }

    /// <summary>
    /// Whether <paramref name="recordId"/> is a Slave Traders shopkeeper eligible for Noble recruit donations.
    /// </summary>
    static bool IsSlaveTrader(string recordId) => recordId is SlaveTrader or SlaverBoss;

    /// <summary>
    /// Separate, explicitly confirmed zero-payment transfer near a Slave Trader or Slaver Boss. A freed recruit cannot count twice.
    /// </summary>
    static void Donate(World world, PopulationData data, ProjectLedger state, PlayerSeat seat, Charter member, CharacterId id)
    {
        if (!HubWorks.TryActor(world, seat, id, out int slot) || world.SystemOf<DialogueSystem>() is not { } dialogue) return;
        var table = world.Characters;
        if (table.Cold(slot) is not { Animal: null } recruit) return;
        if (!recruit.LastingId.IsNone && state.Donated.Contains(recruit.LastingId.Value)) return;

        int traders = data.FactionIndex(SlaveTraders);
        if (traders < 0 || data.Relations.IsHostile(traders, seat.Faction.Index)) return;

        CharacterCold? trader = null;
        CharacterId customer = CharacterId.None;
        for (int i = 0; i < table.HighWater; i++)
        {
            if (i == slot || !table.Next[i].Alive || table.Cold(i) is not { Medical.Dead: false, Animal: null, SlaveState: 0 } c) continue;
            if (Vector3.Distance(table.Next[i].Position, table.Next[slot].Position) > DeliveryRange) continue;
            if (!DialogueSystem.Awake(table, i)) continue;

            if (c.Faction == traders && IsSlaveTrader(c.RecordId)) trader = c;
            if (c.IsPlayer && c.Faction == seat.Faction.Index && seat.MayControl(c.SquadId)) customer = new(i, table.Next[i].Generation);
        }

        if (customer.IsNone || trader is null) return;
        var lasting = world.LastingIds.GetOrGive(id);
        if (lasting.IsNone || !state.Donated.Add(lasting.Value)) return;

        dialogue.DonateRecruit(world, recruit, trader, customer);
        member.Donations++;
    }
}
