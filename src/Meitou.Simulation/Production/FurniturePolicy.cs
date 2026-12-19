namespace Meitou.Simulation.Production;

/// <summary>
/// Context passed to <see cref="IFurniturePolicy"/> when evaluating whether a character may use a node on registered furniture, its priority, or its clip.
/// </summary>
public readonly record struct FurnitureNodeAsk(
    long Tick,
    CharacterId Character,
    string Site,
    string Record,
    FurnitureKind Kind,
    int Owner,
    int Node,
    bool Allowed);

/// <summary>
/// Context passed to <see cref="IFurniturePolicy"/> when checking whether the arrived crew on a registered machine or training dummy is ready to work.
/// </summary>
public readonly record struct FurnitureCrewAsk(
    long Tick,
    string Site,
    string Record,
    FurnitureKind Kind,
    int Owner,
    int Arrived,
    int MinUsers,
    bool Ready);

/// <summary>
/// Composable code-mod policy hook for registered shared furniture (<see cref="FurnitureUse"/>, docs/modding.md "Furniture use"). Register a system
/// implementing this interface through <c>ModContext.AddSystem</c>. Every policy runs in system registration order with fault isolation; any refusal
/// wins on <see cref="AllowsNode"/> and <see cref="CrewReady"/>. <see cref="AllowsNode"/> may be called concurrently from parallel AI bed searches,
/// so implementations must be pure reads of tick-settled state. A throwing policy keeps the prior answer, logs once, is disabled from the next tick
/// for that world, and its fault enters the state hash.
/// </summary>
public interface IFurniturePolicy : ITickSystem
{
    /// <summary>
    /// Whether <see cref="FurnitureNodeAsk.Character"/> may use <see cref="FurnitureNodeAsk.Node"/>. Return <see cref="FurnitureNodeAsk.Allowed"/> to
    /// leave the verdict unchanged, or false to forbid this node.
    /// </summary>
    bool AllowsNode(World world, in FurnitureNodeAsk ask) => ask.Allowed;

    /// <summary>
    /// Priority level of <see cref="FurnitureNodeAsk.Node"/> for this character (lower levels fill first). Return <paramref name="current"/> to keep
    /// the static or prior policy's level.
    /// </summary>
    int PriorityOf(World world, in FurnitureNodeAsk ask, int current) => current;

    /// <summary>
    /// Animation clip name played by this character at <see cref="FurnitureNodeAsk.Node"/>. Return <paramref name="current"/> to keep the node's or
    /// prior policy's clip.
    /// </summary>
    string? ClipOf(World world, in FurnitureNodeAsk ask, string? current) => current;

    /// <summary>
    /// Whether the arrived crew at a registered machine or training dummy may work this tick. Return <see cref="FurnitureCrewAsk.Ready"/> to keep the
    /// default <c>Arrived >= MinUsers</c> rule, or false to hold the crew waiting.
    /// </summary>
    bool CrewReady(World world, in FurnitureCrewAsk ask) => ask.Ready;

    /// <summary>
    /// Goal line shown in the HUD while a worker waits for its crew. Return <paramref name="current"/> to keep the default
    /// (<see cref="ProductionSystem.WaitingForCoworkers"/>) or a prior policy's text.
    /// </summary>
    string? WaitGoal(World world, in FurnitureCrewAsk ask, string? current) => current;
}
