namespace Meitou.Simulation.Production;

/// <summary>
/// Which category of furniture a registered <see cref="FurnitureUse"/> or <see cref="IFurniturePolicy"/> query applies to.
/// </summary>
public enum FurnitureKind : byte
{
    /// <summary>
    /// A production, crafting, research, or farming machine.
    /// </summary>
    Machine,

    /// <summary>
    /// A training dummy (<c>BF_TRAINING</c>).
    /// </summary>
    Training,

    /// <summary>
    /// A chair or throne (<c>BF_CHAIR</c>, <c>BF_THRONE</c>).
    /// </summary>
    Seat,

    /// <summary>
    /// A bed or skeleton bed (<c>BF_BED</c>, <c>BF_SKELETON_BED</c>).
    /// </summary>
    Bed,
}

/// <summary>
/// One use node of a code mod's furniture (<see cref="FurnitureUse.Nodes"/>, docs/modding.md "Furniture use").
/// </summary>
public sealed record FurnitureNode
{
    /// <summary>
    /// Optional FCS instance id of the <c>NODE_USE</c> instance on the BUILDING record. When set, this entry targets that specific use node
    /// regardless of list position or extra nodes added by other data mods; when null, the entry targets the node at its index in
    /// <see cref="FurnitureUse.Nodes"/> (in instance id order).
    /// </summary>
    public string? InstanceId { get; init; }

    /// <summary>
    /// The node's priority level: a user takes a free allowed node of the lowest level first, then the nearest. A higher level is used only once
    /// every lower level is taken. 0 (the default) for all picks the nearest free allowed node.
    /// </summary>
    public int Priority { get; init; }

    /// <summary>
    /// The ANIMATION record name its user plays in place of the furniture's own animation; null keeps the furniture's own.
    /// </summary>
    public string? Clip { get; init; }

    /// <summary>
    /// Built-in access rule: when true, only the furniture owner's faction may use this node (false, the default: anyone the furniture allows).
    /// For richer rules (allies, roles, squads, patrons), implement <see cref="IFurniturePolicy"/>.
    /// </summary>
    public bool Private { get; init; }

    /// <summary>
    /// When true, the user faces the node's own placement rotation (building placement yaw plus node yaw) instead of turning toward the machine
    /// origin or nearby tables. When false (the default), machine/training operators face the machine and seat sitters face the seat's table-aware
    /// facing turned by the node's yaw.
    /// </summary>
    public bool FaceNode { get; init; }
}

/// <summary>
/// How several characters use a code mod's furniture at once (docs/modding.md "Furniture use"; <c>ModContext.SetFurnitureUse</c>): each user holds
/// a use node of its own, picked by <see cref="FurnitureNode.Priority"/> then distance, plays its node's clip in step with the other users, and
/// machines/training dummies work only while <see cref="MinUsers"/> stand at their nodes.
/// </summary>
/// <param name="Building">The BUILDING record's string id.</param>
/// <param name="Nodes">Per-node entries, by position (in instance id order) or by <see cref="FurnitureNode.InstanceId"/>; omitted nodes take defaults.</param>
public sealed record FurnitureUse(string Building, IReadOnlyList<FurnitureNode> Nodes)
{
    /// <summary>
    /// The longest wait <see cref="WaitSeconds"/> takes, in game seconds.
    /// </summary>
    public const float MaxWaitSeconds = 3600;

    /// <summary>
    /// How many users must stand at their nodes before a machine or training dummy works; earlier arrivals wait idle at their nodes. 1 (the default):
    /// none wait. Machines and training dummies only; refused above 1 on seats, beds, turrets, and automatic machines.
    /// </summary>
    public int MinUsers { get; init; } = 1;

    /// <summary>
    /// How long a worker sent by its job list waits for <see cref="MinUsers"/> before skipping the machine and moving to its next job (game seconds);
    /// one sent by an order waits until the order ends.
    /// </summary>
    public float WaitSeconds { get; init; } = 30;

    /// <summary>
    /// The node at <paramref name="index"/>, or the defaults past the list's end.
    /// </summary>
    public FurnitureNode Node(int index) => (uint)index < (uint)Nodes.Count ? Nodes[index] : Default;

    /// <summary>
    /// Why the registration cannot be used; null when it can.
    /// </summary>
    public string? Refusal()
    {
        if (string.IsNullOrWhiteSpace(Building)) return "A furniture use needs a building record id.";
        if (Nodes is null) return "A furniture use needs its node list (it may be empty).";
        for (int i = 0; i < Nodes.Count; i++)
        {
            if (Nodes[i] is null) return "A furniture use's node list holds a null.";
            if (Nodes[i].InstanceId is not null && string.IsNullOrWhiteSpace(Nodes[i].InstanceId))
                return "A furniture node's InstanceId must not be blank (use null for positional matching).";
        }
        if (MinUsers < 1) return "MinUsers is at least 1.";
        if (!(WaitSeconds >= 0 && WaitSeconds <= MaxWaitSeconds)) return $"WaitSeconds is from 0 to {MaxWaitSeconds}.";
        return null;
    }

    /// <summary>
    /// Default node configuration used for any use node not explicitly listed.
    /// </summary>
    internal static readonly FurnitureNode Default = new();
}

/// <summary>
/// A character using a piece of furniture (<see cref="ProductionSystem.FurnitureUsers"/>): the use node it holds (-1: none of its own) and
/// whether it is currently at its spot.
/// </summary>
public readonly record struct FurnitureUser(CharacterId Character, int Node, bool Arrived);
