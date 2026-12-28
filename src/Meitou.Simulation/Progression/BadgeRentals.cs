using System.Numerics;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Progression;

/// <summary>
/// Faction proofs, single-day leases and the player’s selected icon. No player-supplied names or RGB values enter chat.
/// </summary>
static class BadgeRentals
{
    /// <summary>
    /// CPU Unit in the base game.
    /// </summary>
    const string Cpu = "43394-changes_otto.mod";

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
    /// Current relations and the entire living clan, regardless of controller or online status.
    /// </summary>
    static bool Pure(World world, PopulationData data, PlayerSeat seat)
    {
        int holy = data.FactionIndex("1083-gamedata.base");
        if (holy < 0 || data.Relations.Get(holy, seat.Faction.Index) < 50) return false;

        var table = world.Characters;
        for (int i = 0; i < table.HighWater; i++)
        {
            if (!table.Next[i].Alive || table.Cold(i) is not { IsPlayer: true, Medical.Dead: false } c) continue;
            if (c.Faction == seat.Faction.Index && DialogueSystem.HasRobotLimbs(c)) return false;
        }

        return true;
    }

    /// <summary>
    /// No catch-up payments after absence or downtime. Losing eligibility cancels consent without erasing the proof.
    /// </summary>
    internal static bool Check(World world, PopulationData data, PlayerSeat seat, Charter member, int awards, long now, long previous)
    {
        bool pure = Pure(world, data, seat);
        if (!Leadership.Leads(seat) || member.Badge == 1 && !pure) member.Renew = false;
        long until = member.Until;
        member.Terms = member.Terms.Advance(now);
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
    /// Mutate only this seat’s current lease. A stale menu cannot authorize a second payment.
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
            case ProjectAction.Wear when ChatBadge.HasAward(state.Awards.GetValueOrDefault(seat.MemberKey), order.Value):
                member.Renew = false;
                member.Badge = order.Value;
                if (member.Ink == 0 && !ChatBadge.IsAward(order.Value)) member.Ink = order.Value;
                member.Hidden = false;
                break;
            case ProjectAction.Wear when order.Value is >= 1 and <= 3:
                Wear(world, data, seat, member, order, now);
                break;
            case ProjectAction.Donate when member.Donations < 10 && Leadership.Leads(seat):
                Donate(world, data, state, seat, member, order.Actor);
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
            member.Hidden = false;
            return;
        }

        if (!Leadership.Leads(seat) || order.Quote != 0) return;
        int price = ProgressionView.Rent(order.Value);
        if (order.Value == 2 && !member.Noble) price += ProgressionView.Charter;
        if (seat.Faction.Money < price) return;

        if (order.Value == 1)
        {
            if (!Pure(world, data, seat)) return;
            if (!member.Cpu)
            {
                if (!HubWorks.TryActor(world, seat, order.Actor, out int slot)) return;
                if (HubWorks.Take(world.Characters.Cold(slot)?.Inventory, Cpu, 1) != 1) return;
                member.Cpu = true;
            }
        }
        else if (order.Value == 2)
        {
            if (member.Donations < 10) return;
            member.Noble = true;
        }
        else if (!member.Defended) return;

        seat.Faction.Money -= price;
        member.Renew = false;
        member.Badge = order.Value;
        if (member.Ink == 0) member.Ink = order.Value;
        member.Hidden = false;
        member.Terms = member.Terms.Paid(member.Badge, now + 86400);
    }

    /// <summary>
    /// Separate, explicitly confirmed zero-payment transfer near a Slave Trader. A freed recruit cannot count twice.
    /// </summary>
    static void Donate(World world, PopulationData data, ProjectLedger state, PlayerSeat seat, Charter member, CharacterId id)
    {
        if (!HubWorks.TryActor(world, seat, id, out int slot) || world.SystemOf<DialogueSystem>() is not { } dialogue) return;
        var table = world.Characters;
        if (table.Cold(slot) is not { Animal: null } recruit) return;
        if (!recruit.LastingId.IsNone && state.Donated.Contains(recruit.LastingId.Value)) return;

        int traders = data.FactionIndex("1084-gamedata.base");
        if (traders < 0 || data.Relations.IsHostile(traders, seat.Faction.Index)) return;

        CharacterCold? trader = null;
        CharacterId customer = CharacterId.None;
        for (int i = 0; i < table.HighWater; i++)
        {
            if (i == slot || !table.Next[i].Alive || table.Cold(i) is not { Medical.Dead: false, Animal: null, SlaveState: 0 } c) continue;
            if (Vector3.Distance(table.Next[i].Position, table.Next[slot].Position) > 300) continue;
            if (!DialogueSystem.Awake(table, i)) continue;

            if (c.Faction == traders && c.RecordId == "5288-gamedata.base") trader = c;
            if (c.IsPlayer && c.Faction == seat.Faction.Index && seat.MayControl(c.SquadId)) customer = new(i, table.Next[i].Generation);
        }

        if (customer.IsNone || trader is null) return;
        var lasting = world.LastingIds.GetOrGive(id);
        if (lasting.IsNone || !state.Donated.Add(lasting.Value)) return;

        dialogue.DonateRecruit(world, recruit, trader, customer);
        member.Donations++;
    }
}
