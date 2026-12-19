using Meitou.Simulation.Ai;

namespace Meitou.Simulation.FirstAid;

/// <summary>
/// A server's look of the NPCs' Medic goal (docs/simulation.md "Look rounds"): each NPC on its turn proposes its patient finder's pick
/// (<see cref="FirstAidSystem.FindPatient"/>, in the slow world's sweep: the needs, needy list and cage owners made before the round); the grant keeps
/// it for the think (<see cref="FirstAidSystem.KeepPick"/>). The finder reads no pick another NPC keeps, so the grant drops nothing.
/// </summary>
internal sealed class MedicGoalRound(FirstAidSystem owner) : IRoundLook<(int Slot, float Score)>
{
    #region Round

    /// <summary>
    /// The round.
    /// </summary>
    readonly LookRound<(int Slot, float Score)> _round = new();

    /// <summary>
    /// The squads' goal list of the running round (null outside one).
    /// </summary>
    SquadGoals? _taken;

    /// <summary>
    /// Whether the world's Medic goal look is a round (a server's).
    /// </summary>
    public bool Applies(World world) => _round.Applies(world);

    /// <summary>
    /// Starts gathering the round's turns.
    /// </summary>
    public void Begin() => _round.Begin();

    /// <summary>
    /// The NPC at <paramref name="slot"/> takes a turn; slots ascending.
    /// </summary>
    public void Take(int slot) => _round.Take(slot);

    /// <summary>
    /// Runs the round on the squads' goal list <paramref name="taken"/>, made before it.
    /// </summary>
    public void Run(World world, SquadGoals taken)
    {
        _taken = taken;
        try
        {
            _round.Run(world, this);
        }
        finally
        {
            _taken = null;
        }
    }

    /// <summary>
    /// The NPC's patient finder's pick.
    /// </summary>
    void IRoundLook<(int Slot, float Score)>.Propose(World world, int slot, ref (int Slot, float Score) pick) =>
        pick = owner.FindPatient(world, slot, _taken!, robotics: false);

    /// <summary>
    /// Keeps the pick for the NPC's think.
    /// </summary>
    void IRoundLook<(int Slot, float Score)>.Grant(World world, int slot, ref (int Slot, float Score) pick) =>
        FirstAidSystem.KeepPick(world, slot, world.Characters.Cold(slot)!.Ai!, pick);

    #endregion
}
