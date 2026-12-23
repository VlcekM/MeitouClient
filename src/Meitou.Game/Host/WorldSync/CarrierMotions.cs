using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Carriers;

namespace Meitou.Game.Host.WorldSync;

/// <summary>
/// The drawn motion the mods gave their carriers for this frame (<see cref="Modding.ModContext.SetCarrierMotion"/>, docs/modding.md "Carriers"):
/// a carrier drawn off its simulated pose (a hull on waves the simulation does not have) takes those on it along. Whoever the carrier holds
/// (<see cref="CharacterSnapshot.HeldBy"/>) and whoever stands or lies on one of its floors is drawn moved as the carrier is. Drawing only; empty
/// unless a mod sets a motion, and emptied before the mods' frame callbacks run.
/// </summary>
sealed class CarrierMotions
{
    /// <summary>
    /// How far over or under a carrier's floor a character still stands on it (units).
    /// </summary>
    const float FloorReach = 20;

    /// <summary>
    /// A carrier's motion: a turn about a pivot (world), then an offset.
    /// </summary>
    internal readonly record struct Motion(Vector3 Pivot, Vector3 Offset, Quaternion Turn)
    {
        /// <summary>
        /// Where a point of the carrier is drawn.
        /// </summary>
        internal Vector3 Moved(Vector3 at) => Pivot + Vector3.Transform(at - Pivot, Turn) + Offset;
    }

    /// <summary>
    /// The frame's motions by carrier.
    /// </summary>
    readonly Dictionary<CarrierId, Motion> _motions = [];

    /// <summary>
    /// Forgets the last frame's motions.
    /// </summary>
    internal void Clear() => _motions.Clear();

    /// <summary>
    /// Gives <paramref name="carrier"/> its motion for this frame.
    /// </summary>
    internal void Set(CarrierId carrier, Vector3 pivot, Vector3 offset, Quaternion turn) => _motions[carrier] = new Motion(pivot, offset, turn);

    /// <summary>
    /// The motion <paramref name="c"/> at <paramref name="at"/> is drawn with: its holder's, else that of the carrier whose floor it is on; null
    /// for anyone else, and always without a motion set.
    /// </summary>
    internal Motion? Of(WorldSnapshot now, CharacterSnapshot c, Vector3 at)
    {
        if (_motions.Count == 0) return null;
        if (_motions.TryGetValue(c.HeldBy, out var held)) return held;

        foreach (var floor in now.CarrierFloors)
        {
            if (_motions.TryGetValue(floor.Carrier, out var motion) && floor.Holds(at, FloorReach)) return motion;
        }

        return null;
    }
}
