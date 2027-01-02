using Meitou.Data.Gameplay;
using Meitou.Data.World;
using Meitou.Localisation;
using Meitou.Simulation.Factions;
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
    internal const string Hub = "18919-Newwworld.mod";

    /// <summary>
    /// Mercenary gate guard template.
    /// </summary>
    internal const string Watch = "1300-gamedata.base";

    /// <summary>
    /// Active location, absent with a world override.
    /// </summary>
    TownSite? _site;

    /// <summary>
    /// Site hosting the arena when the town can be restored.
    /// </summary>
    internal TownSite? ArenaSite => Available ? _site : null;

    /// <summary>
    /// Whether the board is available.
    /// </summary>
    internal bool Available => _site is { Replacement: null, UnknownReplacement: null } && _site.Record.Id == Hub;

    /// <summary>
    /// The new civic buildings and residential plots.
    /// </summary>
    readonly HubDistrict _district = new();

    /// <summary>
    /// Balances shared by all viewers. Replaced only on a payment or tier change.
    /// </summary>
    internal ProjectCost[] Costs { get; private set; } = [];

    /// <summary>
    /// Per-resource contributor leaderboards shared by all viewers. Replaced only on a payment or initial load.
    /// </summary>
    internal ResourceLeaderboard[] Leaderboard { get; private set; } = [];

    /// <summary>
    /// Whether <see cref="Leaderboard"/> needs to be rebuilt from <see cref="ProjectLedger.Contributions"/>.
    /// </summary>
    bool _leaderboardDirty = true;

    /// <summary>
    /// Earliest time to replace lost residents.
    /// </summary>
    long _nextStaffing;

    /// <summary>
    /// Two resident traders whose supplies also enter the other shops' restocks.
    /// </summary>
    internal const string Hospital = "40549-rebirth.mod", Mechanical = "44855-rebirth.mod";

    /// <summary>
    /// Extra supply lists for tiers III to V. Specialist stock stays with the individual merchants.
    /// </summary>
    static readonly string[] ExtraStock = ["62819-rebirth.mod", Hospital, Mechanical];

    /// <summary>
    /// Last staffed tier. A newly unlocked tier can muster immediately.
    /// </summary>
    int _staffed;

    /// <summary>
    /// Resolve the original site even for build commands before the first maintenance pass.
    /// </summary>
    internal bool Locate(PopulationData data)
    {
        _site ??= data.Sites.FirstOrDefault(s => s.Record.Id == Hub);
        return Available;
    }

    /// <summary>
    /// Recreate the permanent buildings before saved platoons resolve their homes.
    /// </summary>
    internal void Restore(World world, PopulationData data, ProjectLedger state)
    {
        if (Locate(data)) _district.Expand(world, data, _site!, state);
    }

    /// <summary>
    /// Visit another tier without spending the town's donations. Rebuild only the affected part of the district.
    /// </summary>
    internal bool SetTier(World world, PopulationSystem population, ProjectLedger state, int tier, long now)
    {
        if (_site is null || !Available || population.Data.Swaps is null) return false;

        if (state.Paid.Count > 0 || state.Due > 0)
            state.Parked[state.Tier] = new(new(state.Paid), state.Due > 0 ? Math.Max(1, state.Due - now) : 0);

        if (tier < state.Tier)
        {
            population.WithdrawResidents(world, _site, Watch, tier);
            WithdrawRepairs(world, state, _site, tier);
        }

        ChangeBill(world, state, tier, now);
        _staffed = 0;
        _district.Expand(world, population.Data, _site, state);
        return true;
    }

    /// <summary>
    /// Return to the destination tier's own bill, whether reached through F10 or normal funding.
    /// </summary>
    void ChangeBill(World world, ProjectLedger state, int tier, long now)
    {
        state.Tier = tier;
        state.Paid.Clear();
        state.Due = 0;
        Costs = [];
        if (state.Parked.Remove(tier, out var bill))
        {
            foreach (var (id, amount) in bill.Paid) state.Paid[id] = amount;
            if (bill.Remaining > 0) state.Due = now + bill.Remaining;
        }

        world.PostAll(Loc.Tr("The Hub has reached tier {1}.", tier));
    }

    /// <summary>
    /// Vanilla ruins repaired alongside the new plots.
    /// </summary>
    static int Repairs(int tier) => tier switch { 2 or 3 => 2, 4 => 5, 5 => 7, _ => 0 };

    /// <summary>
    /// Undo only surplus repairs on empty, unclaimed ruins.
    /// </summary>
    static void WithdrawRepairs(World world, ProjectLedger state, TownSite site, int tier)
    {
        foreach (var key in state.Homes.Reverse().ToArray())
        {
            if (state.Homes.Count <= Repairs(tier)) break;
            if (world.Fixtures.OwnedByHuman(world, key) || world.Fixtures.HasContents(key)) continue;
            if (!site.Buildings.Any(b => b.Key == key && b.CanHouse && !b.IsShop && !b.IsBar)) continue;
            if (world.Fixtures.SetRuined(world, key, true)) state.Homes.Remove(key);
        }
    }

    /// <summary>
    /// Advance the funded bill and reconcile active NPCs only when their town is loaded.
    /// </summary>
    internal void Step(World world, PopulationSystem population, ProjectLedger state, ProgressionRules rules, long now)
    {
        if (!Locate(population.Data) || _site is null) return;

        if (state.Due > 0 && state.Due <= now && state.Tier < 5)
        {
            ChangeBill(world, state, state.Tier + 1, now);
        }

        if (Costs.Length == 0 && state.Tier < 5)
        {
            Costs = rules.Costs[state.Tier]
                .Where(x => x.Value > 0)
                .Select(x => new ProjectCost(x.Key, population.Data.Db.Find(x.Key)?.Name ?? x.Key, state.Paid.GetValueOrDefault(x.Key), x.Value))
                .ToArray();
            if (state.Due == 0 && Costs.All(c => c.Paid >= c.Target)) state.Due = now + 86400;
            _leaderboardDirty = true;
        }

        if (_leaderboardDirty) RebuildLeaderboard(world, population, state);

        if (state.Tier == 0) return;

        _district.Expand(world, population.Data, _site, state);
        if (!population.TownLoaded(_site.Index))
        {
            _staffed = 0;
            return;
        }

        RestoreHomes(world, population, state, _site);
        if (now < _nextStaffing && _staffed == state.Tier) return;

        if (!_district.FloorsReady(world)) return;
        _staffed = state.Tier;

        _nextStaffing = now + 3600;
        Muster(world, population, _site, state.Tier);
        Merchants(world, population, _site);
        HubPedestrians.Populate(world, population, _site);
    }

    /// <summary>
    /// Restore vacant purchasable shells once. Never modify a clan's house or a resident's shop.
    /// </summary>
    static void RestoreHomes(World world, PopulationSystem population, ProjectLedger state, TownSite site)
    {
        int target = Repairs(state.Tier);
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
    /// Distribute the watch between the tower, barracks and existing town posts.
    /// </summary>
    void Muster(World world, PopulationSystem population, TownSite site, int tier)
    {
        if (population.Data.Db.Find(Watch) is not { } record) return;
        var template = SquadTemplate.From(record);
        if (template.IsUnique || template.Leader is null || template.Squad.Count == 0) return;

        int target = ProgressionView.Guards(tier);
        int needed = target - population.LivingResidents(world, site, Watch);
        foreach (var home in _district.Halls)
        {
            if (needed <= 0) break;
            if (home.IsShop || world.Fixtures.IsDestroyed(home)) continue;
            int missing = 6 - population.LivingResidents(world, site, Watch, home.Key);
            if (missing <= 0) continue;

            var squad = population.SpawnTownSquad(world, site, WatchSquad(template, Math.Min(missing, needed)), home);
            needed -= squad?.Members.Count ?? 0;
        }

        if (needed > 0) PostWatch(world, population, site, template, needed, (target - needed) / 6);
    }

    /// <summary>
    /// Separate squads can take independent posts instead of following one captain through the same gate.
    /// </summary>
    static void PostWatch(World world, PopulationSystem population, TownSite site, SquadTemplate template, int needed, int patrol)
    {
        var centre = new System.Numerics.Vector2(site.Position.X, site.Position.Z);
        var posts = site.Buildings
            .Where(b => b.IsGate && HubDistrict.IsPublic(b))
            .Select(b => Ai.AiSystem.PostOf(world, b, centre)?.Posts)
            .OfType<IReadOnlyList<HomeSpot>>()
            .Where(p => p.Count > 0)
            .ToArray();

        while (needed > 0)
        {
            var gatePosts = posts.Length == 0 ? null : posts[patrol % posts.Length];
            var gate = gatePosts?[patrol / posts.Length % gatePosts.Count].Position;
            var watch = WatchSquad(template, Math.Min(needed, 6));
            var squad = population.SpawnBarSquad(world, site, watch, (ulong)world.Tick + (ulong)patrol, gate);
            if (squad is null || squad.Members.Count == 0) break;

            needed -= squad.Members.Count;
            patrol++;
        }
    }

    /// <summary>
    /// Reinforce only the vacant posts, counting the captain.
    /// </summary>
    static SquadTemplate WatchSquad(SquadTemplate template, int needed) =>
        template with
        {
            DontMultiply = true,
            Squad = needed == 1 ? [] : [new RecordLink(template.Squad[0].Id, needed - 1, 100, 0)],
            Squad2 = [],
        };

    /// <summary>
    /// Staff each specialist's own furnished shop. Its counters and containers hold the trade stock.
    /// </summary>
    void Merchants(World world, PopulationSystem population, TownSite site)
    {
        foreach (var home in _district.Halls)
        {
            if (!home.IsShop || world.Fixtures.IsDestroyed(home)) continue;

            string id = home.ResidentsTemplate;
            if (population.Data.Db.Find(id) is not { } record) continue;
            var shop = SquadTemplate.From(record);
            if (!shop.HasShop || shop.IsUnique || shop.Leader is null) continue;
            if (population.LivingResidents(world, site, id, home.Key) > 0) continue;

            var vendor = shop with
            {
                Squad = [], Squad2 = [], Animals = [], Animals2 = [], Slaves = [], Prisoners = [],
                ChooseFrom = [], NumRandomChars = 0, NumRandomCharsMax = 0, DontMultiply = true,
            };
            population.SpawnTownSquad(world, site, vendor, home);
        }
    }

    /// <summary>
    /// Only resident shops of the active town receive project benefits.
    /// </summary>
    internal bool Serves(int site) => Available && _site?.Index == site;

    /// <summary>
    /// Additional wares for the Hub's existing merchants. Lists come from the server's own load order.
    /// </summary>
    internal SquadTemplate Stock(World world, int site, SquadTemplate template, int tier)
    {
        if (!Serves(site) || world.SystemOf<PopulationSystem>() is not { } population) return template;

        // The new bars spend the larger restock on their own menus. The original Hub traders keep the shared supply lists.
        int amount = template.VendorsFillTotalAmount + 50 * (tier - 2);
        if (template.BuildingDesignation == Ai.AiSystem.DesignationBar && _district.Halls.Any(h => h.ResidentsTemplate == template.Id))
            return template with { VendorsFillTotalAmount = amount };

        var vendors = template.Vendors.ToList();
        foreach (string id in ExtraStock.Take(tier - 2))
        {
            if (id != template.Id && population.Data.Db.Find(id) is { } shop) vendors.AddRange(SquadTemplate.From(shop).Vendors);
        }

        return template with { Vendors = vendors, VendorsFillTotalAmount = amount };
    }

    /// <summary>
    /// The banner and the server use the same horizontal town boundary, including the project's radius increase.
    /// </summary>
    internal static bool InRange(System.Numerics.Vector3 point, System.Numerics.Vector3 centre, float radius) =>
        Construction.ConstructionSystem.DistanceXzSquared(point, centre) <= radius * radius;

    /// <summary>
    /// The north pass extends beyond the town radius. Include the venue without enlarging the rest of the town.
    /// </summary>
    internal static bool InContributionRange(System.Numerics.Vector3 point, System.Numerics.Vector3 centre, float radius, ArenaView? arena)
    {
        if (InRange(point, centre, radius)) return true;
        if (arena == null) return false;

        foreach (var pit in arena.Pits)
            if (InRange(point, HubArena.Centre(centre, pit.Number), HubArena.Shoulder(pit.Number))) return true;

        return false;
    }

    /// <summary>
    /// Recheck physical presence, ownership, bill and outstanding amount before consuming anything.
    /// </summary>
    internal void Give(World world, PopulationSystem population, ProjectLedger state, PlayerSeat seat, ProjectOrder order, long now, ArenaView? arena)
    {
        if (_site is null || !Available || state.Due != 0 || order.Selection != state.Tier || order.Value <= 0) return;
        if (!population.TownLoaded(_site.Index) || !TryActor(world, seat, order.Actor, out int slot)) return;

        if (!InContributionRange(world.Characters.Next[slot].Position, _site.Position, _site.Town.Radius, arena)) return;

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
        string clanKey = ProjectLedger.KeyOf(population.Data, seat.Faction);
        state.Contributors.Add(clanKey);
        state.ContributorNames[clanKey] = ClanMembership.FactionLabel(population.Data, seat.Faction);
        if (!state.Contributions.TryGetValue(cost.Id, out var byClan))
            state.Contributions[cost.Id] = byClan = [];
        byClan[clanKey] = byClan.GetValueOrDefault(clanKey) + amount;
        _leaderboardDirty = true;
        Costs = (ProjectCost[])Costs.Clone();
        Costs[index] = cost with { Paid = cost.Paid + amount };
        RebuildLeaderboard(world, population, state);
        if (Costs.All(c => c.Paid >= c.Target)) state.Due = now + 86400;
    }

    /// <summary>
    /// Ranks the donors again on the next pass (a clan dissolved).
    /// </summary>
    internal void RankAgain() => _leaderboardDirty = true;

    /// <summary>
    /// Rebuilds the cached per-resource contributor leaderboard from <paramref name="state"/>, using live faction names when available. A name is
    /// listed once: a clan founded again under the name of a dissolved one shares its row (two living clans never share a name).
    /// </summary>
    void RebuildLeaderboard(World world, PopulationSystem population, ProjectLedger state)
    {
        _leaderboardDirty = false;
        if (state.Contributions.Count == 0 && Costs.Length == 0)
        {
            Leaderboard = [];
            return;
        }

        // Map live faction ids to their current names so renames show up immediately.
        var liveNames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var faction in world.Players.Factions)
        {
            if (faction.Dissolved || !faction.Exists) continue;
            liveNames[ProjectLedger.KeyOf(population.Data, faction)] = ClanMembership.FactionLabel(population.Data, faction);
        }

        // Preserve active bill order first, then append any historical resources from earlier bills.
        var orderedIds = new List<string>(Costs.Length + state.Contributions.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var cost in Costs)
            if (seen.Add(cost.Id)) orderedIds.Add(cost.Id);
        foreach (var id in state.Contributions.Keys)
            if (seen.Add(id)) orderedIds.Add(id);

        var boards = new List<ResourceLeaderboard>(orderedIds.Count);
        foreach (string id in orderedIds)
        {
            string resName = id == "cats" ? "cats" : population.Data.Db.Find(id)?.Name ?? id;
            if (!state.Contributions.TryGetValue(id, out var byClan) || byClan.Count == 0)
            {
                boards.Add(new(id, resName, []));
                continue;
            }

            var ranks = byClan
                .Where(kv => kv.Value > 0)
                .GroupBy(kv => liveNames.TryGetValue(kv.Key, out var live) ? live
                        : state.ContributorNames.TryGetValue(kv.Key, out var saved) ? saved
                        : "#" + kv.Key,
                    kv => kv.Value, StringComparer.OrdinalIgnoreCase)
                .Select(row => new ContributorRank(row.Key, row.Sum()))
                .OrderByDescending(r => r.Amount)
                .ThenBy(r => r.Clan, StringComparer.OrdinalIgnoreCase)
                .Take(50)
                .ToArray();

            boards.Add(new(id, resName, ranks));
        }

        Leaderboard = [.. boards];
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
