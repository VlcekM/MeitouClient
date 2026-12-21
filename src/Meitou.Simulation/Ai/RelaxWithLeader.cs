using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Ai;

/// <summary>
/// The Fixes setting "Squads relax with their leader" (<see cref="World.RelaxWithLeaderFix"/>, Meitou; docs/optional-fixes.md "Squads stand by their
/// relaxing leader"): under a package whose Leader list has Relaxing (214) and whose member list follows the leader (141) without it, a member
/// also weighs the leader's 214 goal while the leader is on it, so it takes a seat of the squad's bar (<see cref="TownPlaceClaims.ClaimSeats"/>)
/// instead of standing at its formation slot beside the seated leader. One per blackboard: the widened lists are made when a package starts and
/// the leader's goal is stamped in the serial schedule step, so the parallel think reads one value per tick and allocates nothing.
/// </summary>
public sealed class RelaxWithLeader
{
    /// <summary>
    /// Each role's list with the leader's 214 goal added (index <see cref="AiRole"/>); null where the rule does not apply.
    /// </summary>
    readonly IReadOnlyList<AiGoal>?[] _widened = new IReadOnlyList<AiGoal>?[5];

    /// <summary>
    /// The running package gives some role a widened list (<see cref="Load"/>).
    /// </summary>
    bool _any;

    /// <summary>
    /// The squad's acting leader had Relaxing (214) for its current goal at the last stamp (<see cref="StampAll"/>).
    /// </summary>
    bool _leaderRelaxes;

    /// <summary>
    /// Makes the widened lists for a package's role lists (at its start): a member role whose list has 141 Follow leader and no 214 gets the
    /// Leader list's 214 goal added, its hour window and weight unchanged. The package's own lists are shared by every squad on it and stay as
    /// they are.
    /// </summary>
    public void Load(IReadOnlyList<AiGoal>[] roles)
    {
        Array.Clear(_widened);
        _any = false;
        _leaderRelaxes = false;
        if (RelaxGoal(roles[(int)AiRole.Leader]) is not { } relax) return;

        foreach (var role in (ReadOnlySpan<AiRole>)[AiRole.Squad, AiRole.Squad2])
        {
            var list = roles[(int)role];
            if (!Holds(list, TaskType.FollowSquadleader) || Holds(list, TaskType.RelaxInTownPackage)) continue;

            _widened[(int)role] = [.. list, relax];
            _any = true;
        }
    }

    /// <summary>
    /// The list a member of <paramref name="role"/> plans with in place of its package list: the widened one while the fix is on and the leader
    /// relaxes; null otherwise.
    /// </summary>
    public IReadOnlyList<AiGoal>? Of(World world, AiRole role) =>
        world.RelaxWithLeaderFix && _leaderRelaxes ? _widened[(int)role] : null;

    /// <summary>
    /// Stamps, for every squad whose package widens a list, whether its acting leader's current goal is 214 (serial, before the think).
    /// </summary>
    public static void StampAll(World world)
    {
        foreach (var squad in world.Squads.All) Stamp(world, squad);
    }

    /// <summary>
    /// Stamps whether <paramref name="squad"/>'s acting leader is on goal 214 when its package widens a list.
    /// </summary>
    public static void Stamp(World world, Squad squad)
    {
        if (squad.Ai?.RelaxWithLeader is not { _any: true } rule) return;

        rule._leaderRelaxes = world.RelaxWithLeaderFix && LeaderRelaxes(world, squad);
    }

    /// <summary>
    /// Whether the squad's acting leader (<see cref="PopulationSystem.ActingLeaderOf"/>, whose list the chooser gives it) is on goal 214.
    /// </summary>
    static bool LeaderRelaxes(World world, Squad squad)
    {
        var leader = PopulationSystem.ActingLeaderOf(world, squad);
        if (!world.Characters.TryResolveNext(leader, out int slot)) return false;

        return world.Characters.Cold(slot)?.Ai?.Goal?.Task.Type == TaskType.RelaxInTownPackage;
    }

    /// <summary>
    /// The first Relaxing (214) goal of a list; null when it has none.
    /// </summary>
    static AiGoal? RelaxGoal(IReadOnlyList<AiGoal> goals)
    {
        for (int k = 0; k < goals.Count; k++)
            if (goals[k].Task.Type == TaskType.RelaxInTownPackage) return goals[k];

        return null;
    }

    /// <summary>
    /// Whether a list has a goal of <paramref name="type"/>, in any hour.
    /// </summary>
    static bool Holds(IReadOnlyList<AiGoal> goals, TaskType type)
    {
        for (int k = 0; k < goals.Count; k++)
            if (goals[k].Task.Type == type) return true;

        return false;
    }
}
