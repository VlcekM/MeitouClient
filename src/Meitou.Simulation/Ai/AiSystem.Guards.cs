using System.Numerics;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.World;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Perception;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Ai;

/// <summary>
/// The AI's guard and stranger rules: the buildings strangers visit and the town guards' posts.
/// </summary>
public sealed partial class AiSystem
{
    /// <summary>
    /// The BuildingDesignation values of the shop (1), the bar (3) and the headquarters (8): the buildings strangers visit (<c>FUN_14099edd0</c>,
    /// <b>Verified</b>: designation <c>+0xc4</c> in {1, 3, 8}).
    /// </summary>
    const int DesignationShop = 1, DesignationHq = 8;

    /// <summary>
    /// The static guard's finder factor (goals 38 and 268, <c>FUN_14099edd0</c>, <b>Verified</b>): in a public home of designation shop, bar or
    /// headquarters of a real faction, a sensed neutral stranger (the sense iterator takes NEUTRAL and leaves out allies, KO and imprisoned, and the
    /// tags 0x20 and 0x80) that does not sneak and stands inside the home (its building hand equals the home's: hand vfunc 0x10 is <c>!=</c>,
    /// <c>FUN_1400cd0b0</c>, and the stranger is taken when it is false) is drawn uniformly; the guard then stands at the unheld or self-held guard
    /// post nearest it (<c>FUN_14038ab50</c>, <see cref="AiMind.GuardVisitorAt"/>, read by <see cref="SpotFor"/>) with factor 1.0, or 0 when every
    /// guard post of the home is held by someone else (or none exists). Outside this visitor branch, returns 0.5. The home's public flag and
    /// designation are read from the building's record (<see cref="Locks.FixtureRegistry.IsPublic"/>, <see cref="Locks.FixtureRegistry.RecordOf"/>).
    /// </summary>
    float GuardFactor(World world, CharacterId self, Blackboard board, AiMind mind)
    {
        mind.GuardVisitorAt = null;
        var table = world.Characters;
        if (Crime.CrimeSystem.HomeOf(mind.Squad) is not { } home || !world.Fixtures.IsPublic(home.Key) || _aggro?.SensesOf(self.Slot) is not { } senses
            || table.Cold(self.Slot) is not { } me) return 0.5f;

        int designation = world.Fixtures.RecordOf(home.Key)?.Designation is > 0 and var d
            ? d : TemplateOf(mind.Squad.TemplateId).Template?.BuildingDesignation ?? 0;
        if (designation is not (DesignationShop or DesignationHq or DesignationBar) || me.Faction < 0
            || Relations.Record(me.Faction).NotReal) return 0.5f;

        const SenseTag excluded = SenseTag.Ally | SenseTag.Ko | SenseTag.Imprisoned;
        var strangers = new List<Vector3>();
        foreach (var e in senses.Entries)
        {
            if ((e.Tags & SenseTag.Neutral) == 0 || (e.Tags & excluded) != 0
                || (uint)e.Target >= (uint)table.Previous.Length || !table.Previous[e.Target].Alive
                || table.Previous[e.Target].Generation != e.Generation)
                continue;

            if (table.Cold(e.Target) is not { } other || (other.Orders & CharacterOrders.Sneak) != 0 || !other.CarriedBy.IsNone)
                continue;

            if (world.Sight.BuildingOf(e.Target) is { } inside && inside == home.Key)
                strangers.Add(table.Previous[e.Target].Position);
        }

        if (strangers.Count == 0) return 0.5f;

        // FUN_14038ab50 scans only NODE_GUARD_POST held by no one or self; FUN_14099edd0 returns 0 when none is available. A post is held only by
        // the guard standing on it, not by one walking there.
        bool hasGuardPost = GuardsGatePost(board, TaskType.StandAtGuardNodeHomebuilding)
            ? mind.GatePost is not null || board.GatePostsFree > 0
            : mind is { HomeGuardHeld: true, HomeGuardPost: { Building: var held, Post: null, Spot.Kind: HomeSpotKind.Guard } }
                && held == home
                || _claims.HasFreeSpot(home, HomeSpotKind.Guard);
        if (!hasGuardPost) return 0;

        int pick = strangers.Count == 1 ? 0 : (int)(TargetRoll(world, self, AiBehaviour.Post) % (ulong)strangers.Count);
        mind.GuardVisitorAt = strangers[pick];
        return 1;
    }
}
