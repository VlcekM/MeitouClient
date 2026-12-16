namespace Meitou.Simulation.Production;

/// <summary>
/// One use node of a code mod's furniture (<see cref="FurnitureUse.Nodes"/>, docs/modding.md "Furniture use"), in the order the building record
/// holds its use nodes (instance id order).
/// </summary>
public sealed record FurnitureNode
{
    /// <summary>
    /// The node's priority level: a user takes a free node of the lowest level, the nearest of those, so a node of a higher level is used only once
    /// every node of the lower levels is taken. 0 (the default) for all keeps the nearest free node.
    /// </summary>
    public int Priority { get; init; }

    /// <summary>
    /// The ANIMATION record name its user plays (the machine's or seat's animation, a bed's sleeping clip); null: the furniture's own.
    /// </summary>
    public string? Clip { get; init; }

    /// <summary>
    /// Only the furniture's owner faction uses the node; others leave it out (false, the default: anyone the furniture lets in).
    /// </summary>
    public bool Private { get; init; }

    /// <summary>
    /// The user faces the node's own way (the instance's rotation, as a bed's sleeper does) instead of the machine (false, the default). A seat's
    /// sitter always turns by its node.
    /// </summary>
    public bool FaceNode { get; init; }
}

/// <summary>
/// How several characters use a code mod's furniture at once (docs/modding.md "Furniture use"; <c>ModContext.SetFurnitureUse</c>): each user at a
/// use node of its own, picked by <see cref="FurnitureNode.Priority"/> then distance, playing its node's clip; a machine works only once
/// <see cref="MinUsers"/> stand at their nodes.
/// </summary>
/// <param name="Building">The BUILDING record's string id.</param>
/// <param name="Nodes">One entry per use node of the record, in instance id order; a node past the list's end takes the defaults.</param>
public sealed record FurnitureUse(string Building, IReadOnlyList<FurnitureNode> Nodes)
{
    /// <summary>
    /// The longest wait <see cref="WaitSeconds"/> takes, in seconds.
    /// </summary>
    public const float MaxWaitSeconds = 3600;

    /// <summary>
    /// How many users must stand at their nodes before a machine works; the first ones wait idle at theirs. 1 (the default): none wait. Machines
    /// only: a seat or bed is used at once.
    /// </summary>
    public int MinUsers { get; init; } = 1;

    /// <summary>
    /// How long a worker sent by its job list waits for <see cref="MinUsers"/> before it goes on to its next job (game seconds); one sent by an
    /// order waits until the order ends.
    /// </summary>
    public float WaitSeconds { get; init; } = 30;

    /// <summary>
    /// The node at <paramref name="index"/>, or the defaults past the list's end.
    /// </summary>
    public FurnitureNode Node(int index) => (uint)index < (uint)Nodes.Count ? Nodes[index] : Default;

    /// <summary>
    /// Why the registration cannot be used; null when it can.
    /// </summary>
    public string? Refusal() =>
        string.IsNullOrWhiteSpace(Building) ? "A furniture use needs a building record id."
        : Nodes is null ? "A furniture use needs its node list (it may be empty)."
        : Nodes.Any(n => n is null) ? "A furniture use's node list holds a null."
        : MinUsers < 1 ? "MinUsers is at least 1."
        : !(WaitSeconds >= 0 && WaitSeconds <= MaxWaitSeconds) ? $"WaitSeconds is from 0 to {MaxWaitSeconds}."
        : null;

    /// <summary>
    /// The node a list too short to name gets.
    /// </summary>
    static readonly FurnitureNode Default = new();
}

/// <summary>
/// A character using a piece of furniture (<see cref="ProductionSystem.FurnitureUsers"/>): the use node it holds (-1: none of its own) and
/// whether it stands there now (a machine's worker or waiter at its node, a sitter seated).
/// </summary>
public readonly record struct FurnitureUser(CharacterId Character, int Node, bool Arrived);
