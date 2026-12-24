using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Construction;

namespace Meitou.Simulation.Production;

/// <summary>
/// Facing of occupied player chairs. Index eligible targets once per layout, preserving registry order for equal distances.
/// </summary>
sealed class SeatFacings
{
    /// <summary>
    /// Layout shared by the targets and answers.
    /// </summary>
    (long Epoch, long Layout) _stamp;

    /// <summary>
    /// A house has its own furniture, while outdoor seats share the whole outpost.
    /// </summary>
    readonly Dictionary<(string? Parent, int Town), List<Vector3>> _targets = [];

    /// <summary>
    /// The original house tables can disappear on purchase independently of the player buildings.
    /// </summary>
    readonly Dictionary<BuildSite, (IReadOnlyList<Vector3> Tables, int Flags, bool Fix, float Yaw)> _answers = [];

    /// <summary>
    /// Resolves a chair against the original furniture first, then player-built targets.
    /// </summary>
    internal float Yaw(World world, ProductionSystem production, BuildSite site, float yaw, int flags)
    {
        var stamp = (world.Epoch, world.Buildings.LayoutRevision);
        if (_stamp != stamp)
        {
            Index(world.Buildings, production);
            _stamp = stamp;
        }

        IReadOnlyList<Vector3> tables = site.Parent is { } parent ? world.Fixtures.TablesOfBuilding(parent) : [];
        bool fix = world.BenchFacingFix;
        if (_answers.TryGetValue(site, out var answer) && answer.Tables == tables && answer.Flags == flags && answer.Fix == fix)
            return answer.Yaw;

        var targets = _targets.TryGetValue(Group(site), out var built) ? tables.Concat(built) : tables;
        float result = TownBuildings.SeatYaw(site.Position, yaw, flags, targets, faithful: !fix);
        _answers[site] = (tables, flags, fix, result);

        return result;
    }

    /// <summary>
    /// Groups complete furniture by the house or outpost in which it can be faced.
    /// </summary>
    void Index(BuildingRegistry buildings, ProductionSystem production)
    {
        _answers.Clear();
        _targets.Clear();
        foreach (var other in buildings.All)
        {
            if (!other.Complete || other.Destroyed) continue;
            if (production.Data(other.Record)?.Function is not (TownBuildings.TableFunction or TownBuildings.CorpseDisposalFunction
                or TownBuildings.RefineryFunction)) continue;

            var key = Group(other);
            if (!_targets.TryGetValue(key, out var list)) _targets[key] = list = [];
            list.Add(other.Position);
        }
    }

    /// <summary>
    /// Indoor pieces match by parent alone.
    /// </summary>
    static (string? Parent, int Town) Group(BuildSite site) => (site.Parent, site.Parent is null ? site.Town : 0);
}
