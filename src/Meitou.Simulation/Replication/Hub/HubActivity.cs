using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// Anonymous counts of remote inputs on the hub's frame thread. Only totals survive a message, never its actor, target or coordinates.
/// </summary>
internal sealed class HubActivity
{
    /// <summary>
    /// Cumulative totals for differencing between samples. Path requests belong to the loaded world's path service.
    /// </summary>
    internal sealed record Reading(long Commands, long Refused, long Move, long Combat, long Production, long Construction, long Inventory,
        long Trade, long Selection, long Other, long MoveShort, long MoveMedium, long MoveLong, long MoveUnknown, long ViewChanges,
        long InterestChanges, long Joins, long Reconnects, long Disconnects, long? PathRequests);

    /// <summary>
    /// Direct attacks, medical orders and combat settings.
    /// </summary>
    long _combat;

    /// <summary>
    /// Jobs, machine operations and research.
    /// </summary>
    long _production;

    /// <summary>
    /// Construction and property management.
    /// </summary>
    long _construction;

    /// <summary>
    /// Items, inventories, containers and looting.
    /// </summary>
    long _inventory;

    /// <summary>
    /// Trades and shops.
    /// </summary>
    long _trade;

    /// <summary>
    /// Selection, inspection and squad controls.
    /// </summary>
    long _selection;

    /// <summary>
    /// Other commands, including mod commands.
    /// </summary>
    long _other;

    /// <summary>
    /// Movement targets closer than 250 horizontal world units.
    /// </summary>
    long _short;

    /// <summary>
    /// Movement targets from 250 to less than 1,000 horizontal world units.
    /// </summary>
    long _medium;

    /// <summary>
    /// Movement targets at least 1,000 horizontal world units away.
    /// </summary>
    long _long;

    /// <summary>
    /// Movement orders without a resolved actor at admission.
    /// </summary>
    long _unknown;

    /// <summary>
    /// Distinct camera positions reported by a seat, including its initial view.
    /// </summary>
    long _views;

    /// <summary>
    /// Changes to seat interests that trigger publication.
    /// </summary>
    long _interests;

    /// <summary>
    /// Connections welcomed to a seat, including reconnects.
    /// </summary>
    long _joins;

    /// <summary>
    /// Welcomes to an existing seat, without a new seat request.
    /// </summary>
    long _reconnects;

    /// <summary>
    /// Previously welcomed connections removed by the hub.
    /// </summary>
    long _disconnects;

    /// <summary>
    /// Read only from the frame thread between ticks. Responses hold this immutable copy.
    /// </summary>
    internal Reading Capture(HubStats stats, World? world) =>
        new(stats.CommandsAccepted, stats.CommandsRefused, _short + _medium + _long + _unknown, _combat, _production, _construction,
            _inventory, _trade, _selection, _other, _short, _medium, _long, _unknown, _views, _interests, _joins, _reconnects, _disconnects,
            world?.SystemOf<MovementSystem>()?.Paths.Submitted);

    /// <summary>
    /// A connection got its first seat. Loading a new world can seat the same connection again.
    /// </summary>
    internal void Join(bool reconnected)
    {
        _joins++;
        if (reconnected) _reconnects++;
    }

    /// <summary>
    /// A connection that had a seat was removed.
    /// </summary>
    internal void Disconnect() => _disconnects++;

    /// <summary>
    /// A seat reported a changed view through either interest message format.
    /// </summary>
    internal void ViewChanged() => _views++;

    /// <summary>
    /// A seat changed an interest that affects its published state.
    /// </summary>
    internal void InterestChanged() => _interests++;

    /// <summary>
    /// Count each admitted command once before queue coalescing. A count measures input, not completion of the requested action.
    /// </summary>
    internal void Command(World world, PlayerSeat seat, SimCommand command)
    {
        if (command is MoveOrder move)
        {
            CountMove(world.Characters, seat, move);
            return;
        }

        if (command is SelectCommand or InspectCommand or InspectBuildingCommand or Factions.SquadCommand)
            _selection++;
        else if (command is ShowInventoryCommand or Carrying.LootOrder or Carrying.OpenLootOrder or Carrying.TakeLootItem or Carrying.PutLootItem)
            _inventory++;
        else if (command is Carrying.StealthKoOrder or Carrying.RescueJobCommand or ManoeuvreCommand or Production.UseTurretOrder)
            _combat++;
        else if (command is Dialogue.ConfirmCharacterTrade or Dialogue.CloseCharacterTrade)
            _trade++;
        else
            CountFeature(command.GetType());
    }

    /// <summary>
    /// Use the owning feature for the remaining built-ins. Only fixed categories appear on the dashboard.
    /// </summary>
    void CountFeature(Type command)
    {
        string? feature = command.Namespace;
        if (feature == typeof(Combat.AttackOrder).Namespace || feature == typeof(FirstAid.TreatOrder).Namespace) _combat++;
        else if (feature == typeof(Production.OperateOrder).Namespace) _production++;
        else if (feature == typeof(Construction.BuildOrder).Namespace) _construction++;
        else if (feature == typeof(Items.LiftItem).Namespace) _inventory++;
        else if (feature == typeof(Trading.OpenTrade).Namespace) _trade++;
        else _other++;
    }

    /// <summary>
    /// Bin the distance to the requested point from the first living mover at admission. Empty orders refer to the current selection.
    /// A squad move counts once regardless of formation offsets or later pathfinding.
    /// </summary>
    void CountMove(CharacterTable table, PlayerSeat seat, MoveOrder move)
    {
        var actors = move.Characters is { Count: > 0 } ? move.Characters : seat.Selection;
        for (int i = 0; i < actors.Count; i++)
        {
            var id = actors[i];
            if (!table.IsAlive(id)) continue;

            float distance = Construction.ConstructionSystem.DistanceXzSquared(table.Previous[id.Slot].Position, move.Target);
            if (distance < 250 * 250) _short++;
            else if (distance < 1000 * 1000) _medium++;
            else _long++;

            return;
        }

        _unknown++;
    }
}
