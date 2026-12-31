using System.Numerics;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;
using Meitou.Simulation.Ragdolls;

namespace Meitou.Simulation.Perception;

/// <summary>
/// The sight ray (<c>FUN_1408533a0</c>, <b>Verified</b> literals): whether nothing solid stands between a looker and a target, and when the
/// original's can-see ends with it (<c>FUN_140857b10</c>, docs/game/perception.md "Sight").
/// </summary>
static class SightRay
{
    /// <summary>
    /// The ray starts this far over the looker's feet.
    /// </summary>
    const float From = 18;

    /// <summary>
    /// The ray ends this far over the target's feet (half of <see cref="From"/>).
    /// </summary>
    const float To = 9;

    /// <summary>
    /// A hit nearer than this to the target does not block the ray.
    /// </summary>
    const float Slack = 2;

    /// <summary>
    /// A gunner sees nobody nearer than this, feet to feet (40, <c>DAT_141685344</c>, <c>FUN_1408533a0</c>, <b>Verified</b> by disassembly).
    /// </summary>
    const float GunnerNear = 40;

    /// <summary>
    /// How far along its heading a gunner's ray starts (40, the same constant; the target's end takes half, <b>Verified</b> by disassembly).
    /// </summary>
    const float GunnerReach = 40;

    /// <summary>
    /// Whether can-see ends with the ray for this pair (<c>FUN_140857b10</c>, <b>Observed</b>): not when both are of the same human faction (two
    /// human factions' characters get the ray as any two sides do); else when the target is of a human faction, the looker is with one
    /// (<see cref="Player.PlayerRoster.WithHuman"/>), the target sneaks, or the
    /// target (in <paramref name="targetSlot"/>, at <paramref name="targetAt"/>) is in view (<c>+0x1a9</c>, <see cref="MedicalClock.InView"/>;
    /// never in a world never told a camera). So an NPC on a roof, which sees into every building, does not see one shut inside a house on screen
    /// through its walls (#1262). Before all that but the first it is skipped for a looker outside every town and a target whose squad is in one
    /// (<see cref="LooksIntoTown"/>). The original also casts it for a target that is a slave or in a few other states; Meitou leaves those out.
    /// </summary>
    public static bool Applies(World world, CharacterCold looker, int targetSlot, CharacterCold target, Vector3 targetAt) =>
        AppliesToPair(world, looker, world.Players.OfCharacter(looker), world.Players.WithWhom(world, looker), targetSlot, target, targetAt);

    /// <summary>
    /// The ray test with the looker's own and contracted sides already resolved for a whole look.
    /// </summary>
    internal static bool AppliesToPair(
        World world, CharacterCold looker, PlayerFaction? own, PlayerFaction? withSide, int targetSlot, CharacterCold target, Vector3 targetAt)
    {
        var side = world.Players.OfCharacter(target);
        if (side is not null && side == own) return false;

        bool casts = side is not null || withSide is not null || (target.Orders & CharacterOrders.Sneak) != 0
            || world.View is not null && MedicalClock.InView(world, targetSlot, target, targetAt);
        return casts && !LooksIntoTown(world, looker, target);
    }

    /// <summary>
    /// Whether the looker's squad is in no town while the target's is in one (their blackboards' current towns <c>+0x138</c>,
    /// <see cref="Ai.Blackboard.InTown"/>, or <see cref="Factions.Squad.StayTown"/> for player squads without a blackboard): can-see then ends
    /// without the ray, whoever the target is (<c>FUN_140857b10</c>, <b>Verified</b> by disassembly), so a patrol or raid outside sees the people of
    /// a town over the ground between them.
    /// </summary>
    static bool LooksIntoTown(World world, CharacterCold looker, CharacterCold target) =>
        TownOf(world, target) && !TownOf(world, looker);

    /// <summary>
    /// Whether the squad of <paramref name="cold"/> has a current town (<see cref="Ai.Blackboard.InTown"/>, or <see cref="Factions.Squad.StayTown"/>
    /// for player squads without a blackboard).
    /// </summary>
    static bool TownOf(World world, CharacterCold cold) =>
        cold.SquadId >= 0 && world.Squads.Find(cold.SquadId) is { } squad
            && !(squad.Ai is { } board ? board.InTown : squad.StayTown).IsNone;

    /// <summary>
    /// <see cref="SightMap.Sees"/> followed by the ray where <see cref="Applies"/> asks for it: 0 when the ray is blocked.
    /// </summary>
    public static float Sees(World world, int looker, int target, Vector3 eye, Vector3 at, float outdoor, float stealth = -1)
    {
        float v = world.Sight.Sees(looker, target, eye, at, outdoor, stealth);
        if (!(v > 0)) return v;

        var table = world.Characters;
        if (table.Cold(looker) is not { } l || table.Cold(target) is not { } t || !Applies(world, l, target, t, at)) return v;

        return Clear(world, world.SystemOf<CombatSystem>()?.Buildings, looker, eye, at) ? v : 0;
    }

    /// <summary>
    /// Whether the ray from <see cref="From"/> over the looker's feet at <paramref name="eye"/> to <see cref="To"/> over the target's at
    /// <paramref name="target"/> meets nothing solid more than <see cref="Slack"/> short of the target: the terrain and the buildings' collision
    /// (walls, floors, stairs, furniture and roofs; not doors or passable parts, <see cref="SolidHits"/>). Blocked while the collision on the way is
    /// still being read.
    /// </summary>
    public static bool Clear(IWalkability walk, IRagdollEnvironment? buildings, Vector3 eye, Vector3 target) =>
        Clear(walk, buildings, eye, target, Vector3.Zero);

    /// <summary>
    /// <see cref="Clear(IWalkability, IRagdollEnvironment?, Vector3, Vector3)"/> for the character in <paramref name="looker"/>, with its gunner's
    /// start (<see cref="GunnerShift"/>) while it holds a turret hand.
    /// </summary>
    public static bool Clear(World world, IRagdollEnvironment? buildings, int looker, Vector3 eye, Vector3 target)
    {
        if (GunnerShift(world, looker) is not { } shift) return Clear(world.Walkability, buildings, eye, target);
        if (Vector3.Distance(eye, target) < GunnerNear) return false;

        return Clear(world.Walkability, buildings, eye, target, shift);
    }

    /// <summary>
    /// The original's gunner branch of the ray (<c>FUN_1408533a0</c>, <b>Verified</b> by disassembly): a looker whose turret hand names a turret
    /// (<see cref="CharacterCold.TurretHand"/>) offsets both ends by its mover's heading (Character <c>+0x640</c> <c>+0xd0</c>, the yaw here):
    /// <see cref="GunnerReach"/> at its own, half that at the target's. So a gunner on a tower looks from beyond its parapet; null for any other.
    /// </summary>
    static Vector3? GunnerShift(World world, int looker)
    {
        if (world.Characters.Cold(looker) is not { TurretHand: not null }) return null;

        float yaw = world.Characters.Previous[looker].Yaw;
        return new Vector3(StrictMathF.Sin(yaw), 0, StrictMathF.Cos(yaw)) * GunnerReach;
    }

    /// <summary>
    /// The ray with both ends moved: <paramref name="shift"/> at the looker's, half of it at the target's (<c>FUN_1408533a0</c> halves the whole
    /// offset); the slack is still measured from the feet.
    /// </summary>
    static bool Clear(IWalkability walk, IRagdollEnvironment? buildings, Vector3 eye, Vector3 target, Vector3 shift)
    {
        var from = eye + new Vector3(0, From, 0) + shift;
        var seg = target + new Vector3(0, To, 0) + shift / 2 - from;
        float hit = SolidHits.Hit(walk, buildings, from, seg, RangedTuning.TerrainStep, out _, out bool ready);
        if (!ready) return false;

        return hit < 0 || hit * seg.Length() >= Vector3.Distance(eye, target) - Slack;
    }
}
