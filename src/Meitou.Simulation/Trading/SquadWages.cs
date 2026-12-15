using Meitou.Simulation.Population;

namespace Meitou.Simulation.Trading;

/// <summary>
/// CHARACTER `wages` (Character::giveBirth, Verified; GameWorld::dailyUpdates 0x140786900 is an empty ret and Character::dailyUpdate 0x1405d2790
/// has no callers in 1.0.68): a non-player character with wages of 1 or more sets its squad's money to them once when made (the last waged member
/// wins). "When made" is the first pass that sees the squad, except squads already present at this system's first pass and squads restored from a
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

            foreach (var id in squad.Members)
            {
                if (!world.Characters.TryResolveNext(id, out int s) || world.Characters.Cold(s) is not { } c || c.IsPlayer
                    || data.PlayerFaction >= 0 && c.Faction == data.PlayerFaction)
                {
                    continue;
                }

                if (!_wages.TryGetValue(c.RecordId, out int pay))
                    _wages[c.RecordId] = pay = data.Db.Find(c.RecordId) is { Type: Data.Fcs.FcsRecordType.Character } r ? r.GetInt("wages", 0) : 0;
                if (pay >= 1) squad.Money = pay;
            }
        }
    }
}
