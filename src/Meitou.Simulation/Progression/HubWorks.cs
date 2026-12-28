using Meitou.Data.Gameplay;
using Meitou.Localisation;
using Meitou.Simulation.Items;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Progression;

/// <summary>
/// Public works at the original Hub site. The loaded override and existing deeds take precedence.
/// </summary>
sealed class HubWorks
{
    /// <summary>
    /// Original town record.
    /// </summary>
    const string Hub = "18919-Newwworld.mod";

    /// <summary>
    /// Mercenary gate guard template.
    /// </summary>
    const string Watch = "1300-gamedata.base";

    /// <summary>
    /// Active location, absent with a world override.
    /// </summary>
    TownSite? _site;

    /// <summary>
    /// Whether the board is available.
    /// </summary>
    internal bool Available => _site?.Town.Id == Hub;

    /// <summary>
    /// Balances shared by all viewers. Replaced only on a payment or tier change.
    /// </summary>
    internal ProjectCost[] Costs { get; private set; } = [];

    /// <summary>
    /// Earliest time to replace lost guards.
    /// </summary>
    long _nextWatch;

    /// <summary>
    /// Provisioner, medicine and tools in tier order.
    /// </summary>
    static readonly string[] Shops = ["62819-rebirth.mod", "40549-rebirth.mod", "44855-rebirth.mod"];

    /// <summary>
    /// Last staffed tier. A newly unlocked tier can muster immediately.
    /// </summary>
    int _staffed;

    /// <summary>
    /// Advance the funded bill and reconcile active NPCs only when their town is loaded.
    /// </summary>
    internal void Step(World world, PopulationSystem population, ProjectLedger state, ProgressionRules rules, long now)
    {
        _site ??= population.Data.Sites.FirstOrDefault(s => s.Record.Id == Hub);
        if (_site is null || !Available) return;

        if (state.Due > 0 && state.Due <= now && state.Tier < 5)
        {
            state.Tier++;
            world.PostAll(Loc.Tr("The Hub has reached tier {1}.", state.Tier));
            state.Due = 0;
            state.Paid.Clear();
            Costs = [];
        }

        if (Costs.Length == 0 && state.Tier < 5)
        {
            Costs = rules.Costs[state.Tier]
                .Where(x => x.Value > 0)
                .Select(x => new ProjectCost(x.Key, population.Data.Db.Find(x.Key)?.Name ?? x.Key, state.Paid.GetValueOrDefault(x.Key), x.Value))
                .ToArray();
            if (state.Due == 0 && Costs.All(c => c.Paid >= c.Target)) state.Due = now + 86400;
        }

        if (state.Tier == 0 || !population.TownLoaded(_site.Index)) return;

        RestoreHomes(world, population, state, _site);
        if (now < _nextWatch && _staffed == state.Tier) return;

        _staffed = state.Tier;

        _nextWatch = now + 3600;
        Muster(world, population, _site, state.Tier);
        Merchants(world, population, _site, state.Tier);
    }

    /// <summary>
    /// Restore vacant purchasable shells once. Never modify a clan's house or a resident's shop.
    /// </summary>
    static void RestoreHomes(World world, PopulationSystem population, ProjectLedger state, TownSite site)
    {
        int target = ProgressionView.Homes(state.Tier);
        if (state.Homes.Count >= target) return;

        foreach (var b in site.Buildings)
        {
            if (!b.CanHouse || b.IsBar || b.IsShop || b.IsWall || b.IsGate || state.Homes.Contains(b.Key)) continue;
            if (world.Fixtures.OwnedByHuman(world, b.Key) || !world.Fixtures.IsDestroyed(b)) continue;
            if (!world.Players.Factions.Any(f => f.Exists && world.Fixtures.SalePrice(b.Key, f.Index) is not null)) continue;
            if (population.TownSquads(site.Index).Any(id => world.Squads.Find(id)?.HomeBuilding?.Key == b.Key)) continue;
            if (!world.Fixtures.SetRuined(world, b.Key, false)) continue;

            state.Homes.Add(b.Key);
            if (state.Homes.Count >= target) break;
        }
    }

    /// <summary>
    /// Count living guards before spawning a bounded reinforcement at a gate node.
    /// </summary>
    static void Muster(World world, PopulationSystem population, TownSite site, int tier)
    {
        if (population.Data.Db.Find(Watch) is not { } record) return;
        var template = SquadTemplate.From(record);
        if (template.IsUnique || template.Leader is null || template.Squad.Count == 0) return;

        int needed = ProgressionView.Guards(tier);
        needed -= Living(world, population, site, Watch);
        if (needed <= 0) return;

        var watch = template with
        {
            DontMultiply = true,
            Squad = needed == 1 ? [] : [new RecordLink(template.Squad[0].Id, needed - 1, 100, 0)],
            Squad2 = [],
        };
        population.SpawnBarSquad(world, site, watch, (ulong)world.Tick);
    }

    /// <summary>
    /// Traveling specialists use squad stock instead of taking a player-purchasable house.
    /// </summary>
    static void Merchants(World world, PopulationSystem population, TownSite site, int tier)
    {
        foreach (string id in Shops.Take(tier - 2))
        {
            if (population.Data.Db.Find(id) is not { } record) continue;
            var shop = SquadTemplate.From(record);
            if (!shop.HasShop || shop.IsUnique || shop.Leader is null) continue;
            if (Living(world, population, site, id) > 0) continue;

            var vendor = shop with
            {
                Squad = [], Squad2 = [], Animals = [], Animals2 = [], Slaves = [], Prisoners = [],
                ChooseFrom = [], NumRandomChars = 0, NumRandomCharsMax = 0, DontMultiply = true,
            };
            population.SpawnBarSquad(world, site, vendor, (ulong)world.Tick ^ Rng.StableHash(id));
        }
    }

    /// <summary>
    /// Count registered living members, including loaded squads from previous visits.
    /// </summary>
    static int Living(World world, PopulationSystem population, TownSite site, string template)
    {
        int count = 0;
        foreach (int id in population.TownSquads(site.Index))
        {
            if (world.Squads.Find(id) is not { } squad || squad.TemplateId != template) continue;
            foreach (var member in squad.Members)
            {
                if (world.Characters.TryResolveNext(member, out int slot) && world.Characters.Cold(slot) is { Medical.Dead: false }) count++;
            }
        }

        return count;
    }

    /// <summary>
    /// Additional wares for the Hub's existing merchants. Lists come from the server's own load order.
    /// </summary>
    internal SquadTemplate Stock(World world, int site, SquadTemplate template, int tier)
    {
        if (!Available || _site?.Index != site || world.SystemOf<PopulationSystem>() is not { } population) return template;
        var vendors = template.Vendors.ToList();
        foreach (string id in Shops.Take(tier - 2))
        {
            if (population.Data.Db.Find(id) is { } shop) vendors.AddRange(SquadTemplate.From(shop).Vendors);
        }

        return template with { Vendors = vendors, VendorsFillTotalAmount = template.VendorsFillTotalAmount + 50 * (tier - 2) };
    }

    /// <summary>
    /// Recheck physical presence, ownership, bill and outstanding amount before consuming anything.
    /// </summary>
    internal void Give(World world, PopulationSystem population, ProjectLedger state, PlayerSeat seat, ProjectOrder order, long now)
    {
        if (_site is null || !Available || state.Due != 0 || order.Selection != state.Tier || order.Value <= 0) return;
        if (!population.TownLoaded(_site.Index) || !TryActor(world, seat, order.Actor, out int slot)) return;

        var delta = world.Characters.Next[slot].Position - _site.Position;
        if (delta.X * delta.X + delta.Z * delta.Z > _site.Town.Radius * _site.Town.Radius) return;

        int index = Array.FindIndex(Costs, c => c.Id == order.Item);
        if (index < 0) return;
        var cost = Costs[index];
        int amount = Math.Min(order.Value, cost.Target - cost.Paid);
        if (amount <= 0) return;

        if (order.Item == "cats")
        {
            if (!Factions.Leadership.Leads(seat) || seat.Faction.Money < amount) return;
            seat.Faction.Money -= amount;
        }
        else
        {
            amount = Take(world.Characters.Cold(slot)?.Inventory, order.Item, amount);
            if (amount == 0) return;
        }

        state.Paid[cost.Id] = cost.Paid + amount;
        string name = cost.Id == "cats" ? Loc.Tr("Cats") : ShownText.Record(cost.Id, cost.Name);
        world.Post(seat.Faction, Loc.Tr("The Hub received {1} × {2}.", amount, name));
        state.Contributors.Add(seat.Faction.Ordinal.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Costs = (ProjectCost[])Costs.Clone();
        Costs[index] = cost with { Paid = cost.Paid + amount };
        if (Costs.All(c => c.Paid >= c.Target)) state.Due = now + 86400;
    }

    /// <summary>
    /// Only a live, controlled player character may carry out a transfer.
    /// </summary>
    internal static bool TryActor(World world, PlayerSeat seat, CharacterId id, out int slot) =>
        world.Characters.TryResolveNext(id, out slot) && seat.MayOrder(world.Characters, id)
        && world.Characters.Cold(slot) is { IsPlayer: true, Medical.Dead: false, SlaveState: 0 };

    /// <summary>
    /// Consume carried stacks, never equipment or containers.
    /// </summary>
    internal static int Take(Inventory? inventory, string id, int limit)
    {
        if (inventory is null) return 0;
        int taken = 0;
        foreach (var item in inventory.All().ToArray())
        {
            if (item.Record != id || item.Contents is not null || item.IsLocked || !InventoryCommands.IsGridSection(item.Section)) continue;
            int count = Math.Min(item.Quantity, limit - taken);
            if (count == item.Quantity) inventory.Remove(item);
            else item.Quantity -= count;

            taken += count;
            if (taken == limit) break;
        }

        return taken;
    }
}
