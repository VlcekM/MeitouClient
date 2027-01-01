using Meitou.Simulation.Ai;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Trading;

/// <summary>
/// CHARACTER `wages` (Character::giveBirth; GameWorld::dailyUpdates 0x140786900 is an empty ret and Character::dailyUpdate 0x1405d2790 has no
/// callers in 1.0.68): a new squad's money is the wages of its last member made, none when that one has none (docs/game/economy.md "Wages").
/// "When made" is the first pass that sees the squad, except squads already present at this system's first pass and squads restored from a
/// save or from out of the world (Squad.Restored: giveBirth skips wages for saved characters, so a loaded game keeps its saved purses). Running
/// before the shop's first fill lets vendor money overwrite guard wages without clobbering existing shops on day rollovers (#2574).
/// </summary>
sealed class SquadWages(PopulationData data)
{
    /// <summary>
    /// Each CHARACTER record's <c>wages</c>, read once.
    /// </summary>
    readonly Dictionary<string, int> _wages = new(StringComparer.Ordinal);

    /// <summary>
    /// The squads seen by a pass so far (a squad first seen after the first pass is paid at once).
    /// </summary>
    readonly HashSet<int> _paidSquads = [];

    /// <summary>
    /// Whether the first pass has recorded pre-existing squads.
    /// </summary>
    bool _seeded;

    /// <summary>
    /// The pass (every trade check): pays newly created non-restored squads once.
    /// </summary>
    internal void Pay(World world)
    {
        bool first = !_seeded;
        _seeded = true;

        foreach (var squad in world.Squads.All)
        {
            bool appeared = _paidSquads.Add(squad.Id);
            if (first || !appeared || squad.Restored) continue;

            // No wages leave a new squad's purse as it is: empty, or what a code mod spawned it with (SpawnOptions.Money).
            int pay = WageOf(world, squad, lastOnly: true);
            if (pay > 0) squad.Money = pay;
        }
    }

    /// <summary>
    /// The server's optional shopping budget. Check once per game day even when the squad already has enough or the sale fails.
    /// </summary>
    internal void TopUp(World world, Squad squad, ServerScaling server)
    {
        int today = ShoppingList.DayOf(world.GameHours);
        if (squad.Purse.ShoppingDay == today) return;

        int wage = WageOf(world, squad, lastOnly: false);
        if (wage > 0 && !server.DailyNpcWages) return;

        int budget = wage > 0 ? wage : server.NpcShoppingAllowanceFor(world.Players.Mode);
        if (budget <= 0) return;

        // A newly made squad reaching a shop before the next trade check must not get paid again at that check.
        _paidSquads.Add(squad.Id);
        squad.Purse = squad.Purse with { Money = Math.Max(squad.Money, budget), ShoppingDay = today };
    }

    /// <summary>
    /// The wages of the squad's last non-player member, animals included (<paramref name="lastOnly"/>), or of the last one that has any: what the
    /// server's <c>dailyNpcWages</c> restores. 0 without.
    /// </summary>
    int WageOf(World world, Squad squad, bool lastOnly)
    {
        var table = world.Characters;
        for (int i = squad.Members.Count - 1; i >= 0; i--)
        {
            if (!table.TryResolveNext(squad.Members[i], out int slot) || table.Cold(slot) is not { } c || c.IsPlayer) continue;
            if (data.PlayerFaction >= 0 && c.Faction == data.PlayerFaction) continue;

            if (!_wages.TryGetValue(c.RecordId, out int pay))
            {
                var record = data.Db.Find(c.RecordId);
                pay = record is { Type: Data.Fcs.FcsRecordType.Character } ? record.GetInt("wages", 0) : 0;
                _wages[c.RecordId] = pay;
            }

            if (pay > 0 || lastOnly) return pay;
        }

        return 0;
    }
}
