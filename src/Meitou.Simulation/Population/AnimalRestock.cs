using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Trading;

namespace Meitou.Simulation.Population;

/// <summary>
/// Daily restock for NPCs whose conversation sells animals. Animals are squad members, including on traders without an item shop.
/// </summary>
internal sealed class AnimalRestock(PopulationSystem population, PopulationData data, ShopVendorRespawn vendors)
{
    /// <summary>
    /// Only templates with both a seller and animal slots qualify. Cache misses as well as hits.
    /// </summary>
    readonly Dictionary<string, Stock?> _templates = new(StringComparer.Ordinal);

    /// <summary>
    /// A seller's squad template and the posts whose player dialogue reaches DA 48.
    /// </summary>
    sealed record Stock(SquadTemplate Template, List<VendorPost> Sellers);

    /// <summary>
    /// Check loaded squads on the population sweep. A missed midnight stays due until a seller is back on duty.
    /// </summary>
    internal void Step(World world)
    {
        if (!world.DailyRestock) return;

        int day = ShoppingList.DayOf(world.GameHours);
        foreach (var squad in world.Squads.All)
        {
            if (squad.Purse.AnimalDay == day || squad.Dead || squad.MovedOut || squad.ShopOwner is not null) continue;

            if (!_templates.TryGetValue(squad.TemplateId, out var stock))
                _templates[squad.TemplateId] = stock = StockOf(squad.TemplateId);

            if (stock is null || squad.Faction < 0 || data.IsPlayerFaction(world, squad.Faction)) continue;

            var platoon = world.Platoons.Find(squad.PlatoonId);
            if (platoon is not null && PopulationSystem.SplitOff(platoon)) continue;

            var seller = vendors.VendorOnDuty(world, squad, stock.Sellers);
            if (seller.IsNone) continue;

            // Newly made squads already rolled their animals. Old saves without a date can have empty herds.
            if (squad.Restored || squad.Purse.AnimalDay.HasValue)
                Refill(world, squad, stock.Template, seller, day, platoon?.MemberCap ?? 0);

            squad.Purse = squad.Purse with { AnimalDay = day };
        }
    }

    /// <summary>
    /// Ordinary caravans can carry pack animals without offering any for sale.
    /// </summary>
    Stock? StockOf(string templateId)
    {
        if (TradeSystem.TemplateRecord(data, templateId) is not { } template) return null;
        if (template.Animals.Count == 0 && template.Animals2.Count == 0) return null;

        var sellers = vendors.PlannedPosts(template, SellsAnimals);
        return sellers.Count > 0 ? new Stock(template, sellers) : null;
    }

    /// <summary>
    /// Check the speaker's own dialogue in its planned squad role.
    /// </summary>
    bool SellsAnimals(string record, string template, bool leader) => data.Dialogue.SetFor(record, template, leader, false, false).SellsAnimals;

    /// <summary>
    /// Roll the ordinary template once. Each living animal offsets one slot of its own record, even when outside the sale radius.
    /// </summary>
    void Refill(World world, Squad squad, SquadTemplate template, CharacterId seller, int day, int cap)
    {
        ulong key = Rng.Mix(SeedSalts.AnimalRestock ^ (ulong)day << 32 ^ (uint)squad.Id);
        var plan = SquadFactory.Plan(data.Db, template, population.Settings.SquadSizeMultiplier, world.Seed, key, population.States);
        var (living, room) = PopulationSystem.CountLiving(world, squad, cap);
        var position = world.Characters.Next[seller.Slot].Position;

        foreach (var member in plan.Members)
        {
            if (cap > 0 && room <= 0) break;
            if (!member.IsAnimal || PopulationSystem.MatchLiving(living, member.RecordId)) continue;

            var record = data.Db.Find(member.RecordId);
            if (record is not { Type: FcsRecordType.AnimalCharacter } || UniqueCharacters.IsUnique(record)) continue;
            if (SquadFactory.Gated(data.Db, population.States, member.RecordId)) continue;

            population.AdoptSaved(world, squad);
            population.SpawnResident(world, squad, member.RecordId, member.Role,
                spawnKind: CharacterSpawnKind.PlatoonRegenerate, isRespawn: true, near: position);
            room--;
        }
    }
}
