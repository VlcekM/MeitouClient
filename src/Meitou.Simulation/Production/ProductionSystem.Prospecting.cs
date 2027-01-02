using Meitou.Data.Gameplay.Ai;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Production;

/// <summary>
/// The production's prospecting.
/// </summary>
public sealed partial class ProductionSystem
{
    /// <summary>
    /// The seconds of game time a prospecting takes (<b>Verified</b>: the progress adds the character's update time up to 1, <c>Task_Prospecting</c>
    /// update, docs/game/ai-tasks.md "Prospecting").
    /// </summary>
    public const float ProspectSeconds = 1;

    /// <summary>
    /// Characters mid-prospecting; <see cref="ProspectStep"/> looks for them only while this is above 0.
    /// </summary>
    int _prospectors;

    /// <summary>
    /// The order: the character stops where it stands and starts the task (serial phase). A character already at it keeps its progress.
    /// </summary>
    void ProspectBegin(World world, ProspectOrder order)
    {
        if (world.Characters.TryResolveNext(order.Character, out int slot))
            PlayerOrders.Give(world, slot, new OrderEntry(TaskType.Prospecting, this) { Seat = order.Seat }, order.Queued);
    }

    /// <summary>
    /// The prospecting's start: the character stops where it stands.
    /// </summary>
    void ProspectStart(World world, int slot)
    {
        var table = world.Characters;
        ref var n = ref table.Next[slot];
        TaskStart.Stand(table, slot);
        table.SetTask(slot, CharacterTask.Prospect);
        n.TaskTime = 0;
        table.Cold(slot)!.Prospecting = 0;
        _prospectors++;
    }

    /// <summary>
    /// Once a tick (serial): each prospector adds the tick's game seconds; at <see cref="ProspectSeconds"/> the task ends and the results are
    /// published (<see cref="World.Prospected"/>). Another order (a changed task) or a downed, carried or caged character ends it without a result.
    /// </summary>
    void ProspectStep(World world)
    {
        if (_prospectors <= 0) return;
        var table = world.Characters;
        int found = 0;
        for (int i = 0; i < table.HighWater; i++)
        {
            ref var n = ref table.Next[i];
            if (!n.Alive || table.Cold(i) is not { Prospecting: { } progress } cold) continue;
            if (n.Task != (byte)CharacterTask.Prospect || !Able(cold))
            {
                if (n.Task == (byte)CharacterTask.Prospect) TaskStart.End(world, i, TaskEnd.Done);
                cold.Prospecting = null;
                continue;
            }

            progress += world.TickSeconds;
            if (progress < ProspectSeconds)
            {
                cold.Prospecting = progress;
                found++;
                continue;
            }

            int seat = ProspectSeat(cold);
            TaskStart.End(world, i, TaskEnd.Done);
            PublishProspect(world, cold, n.Position, seat);
        }

        _prospectors = found;
    }

    /// <summary>
    /// The window's content for a finished prospecting (<b>Verified</b>/<b>Observed</b> per docs/game/ui-screens.md "Prospecting"), read from
    /// the ground at the prospector's feet; the wind is the spot's weather region's at this moment (<c>FUN_140785f50</c>, read once when the
    /// window fills).
    /// </summary>
    void PublishProspect(World world, CharacterCold prospector, System.Numerics.Vector3 at, int seat)
    {
        float skill = prospector.Stats?[StatsEnumerated.Science] ?? 0;
        var environment = new List<ProspectLine>(3);
        var (green, arid, swamp) = _resources.Coverage(at.X, at.Z);
        if (green > 0) environment.Add(new("Green", green));
        if (arid > 0) environment.Add(new("Arid", arid));
        if (swamp > 0) environment.Add(new("Swamp", swamp));

        var found = ProspectSampler.Readings(_resources, at);
        bool remote = world.Settings.Server is not null;
        var map = remote ? null : ProspectSampler.Sample(world.Walkability, _resources, _nodes, at, skill);
        var report = new ProspectReport((world.Prospected?.Serial ?? 0) + 1, at, world.ShownName(prospector, ShownPlace.Window), (int)skill,
            _resources.ZoneName(at.X, at.Z) ?? "", (int)at.Y,
            (int)(ProspectSampler.HalfExtent(skill) * 0.2f), environment, found, map,
            WindSpeedAt(world, at) ?? 0)
        {
            Faction = world.Players.OfOrFirst(prospector).Index,
            Seat = seat,
            MapScience = remote ? skill : null,
        };

        world.RecordProspect(seat, report);
    }

    /// <summary>
    /// The seat that gave the prospecting order still at the front (0: none). Read before the task ends: ending it drops the order.
    /// </summary>
    static int ProspectSeat(CharacterCold cold) =>
        cold.OrderQueue.Front is { Row: TaskType.Prospecting } front ? front.Seat : 0;
}
