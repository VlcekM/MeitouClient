using System.Reflection;

namespace Meitou.Simulation.Replication;

/// <summary>
/// Who a member of a published snapshot is the same for (docs/replication.md "Snapshot members"): how a server splits what it publishes into the
/// shared public part, the per-faction part and the per-seat part. A member's bucket is the widest viewer it depends on; its neutral value is
/// what a viewer with no faction and an empty seat gets.
/// </summary>
public enum SnapshotBucket
{
    /// <summary>
    /// The same for every viewer: goes into the zone chunk.
    /// </summary>
    Public,

    /// <summary>
    /// Depends on the viewer's faction only: the faction overlay (<see cref="FactionPart"/>).
    /// </summary>
    Faction,

    /// <summary>
    /// Depends on the viewer's seat (selection, inspected, open windows, held item, sessions): the seat overlay (<see cref="SeatPart"/>).
    /// </summary>
    Seat,

    /// <summary>
    /// The replica computes it exactly from the public, faction and seat data it receives: not sent.
    /// </summary>
    Derived,

    /// <summary>
    /// Meaningless on a replica: not sent.
    /// </summary>
    Host,
}

/// <summary>
/// The <see cref="SnapshotBucket"/> of a snapshot member. Every public member of <see cref="CharacterSnapshot"/> and <see cref="WorldSnapshot"/>
/// carries one, so a check can tell an unclassified member from a classified one.
/// </summary>
/// <param name="bucket">The member's bucket.</param>
[AttributeUsage(AttributeTargets.Property)]
public sealed class SnapshotBucketAttribute(SnapshotBucket bucket) : Attribute
{
    /// <summary>
    /// The member's bucket.
    /// </summary>
    public SnapshotBucket Bucket { get; } = bucket;

    /// <summary>
    /// The one way to read a snapshot member's bucket. A member without one would silently never reach a client, so it is an error here, where the
    /// lists of what is sent are made.
    /// </summary>
    internal static SnapshotBucket Of(PropertyInfo member) => member.GetCustomAttribute<SnapshotBucketAttribute>()?.Bucket
        ?? throw new InvalidOperationException($"{member.DeclaringType?.Name}.{member.Name} has no SnapshotBucket: say who it is the same for.");
}
