using System.Numerics;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Combat;

namespace Meitou.Simulation.Bodies;

/// <summary>
/// The camera the world is looked at through, passed by the host once a frame (nothing is on screen without it, as in a headless world): where the
/// eye is, which way it looks, the vertical field of view and the aspect ratio, and the NPC view range (<c>npc range</c>) beyond which a character is
/// not shown.
/// </summary>
public sealed record CameraViewCommand(Vector3 Eye, Vector3 Forward, float FovY, float Aspect, float NpcRange) : SimCommand;

/// <summary>
/// The original's in-view flag (<c>Character +0x1a9</c>, set by the visibility pass <c>FUN_1405c9f60</c>): <see cref="InView"/>, the one way to
/// read it. Read by the update budgets (<see cref="MedicalTimeBudget"/>), the off-screen step time (<c>MovementSystem.OffViewTimeFactor</c>), the
/// top speed's medical turn, the sight pass's gates, the sight ray and the package sensing hooks (<c>AggroSystem.HookRuns</c>).
/// </summary>
public static class MedicalClock
{
    /// <summary>
    /// The size of the sphere tested against the frustum (engine choice: about a standing body).
    /// </summary>
    public const float BodyRadius = 100;

    /// <summary>
    /// The in-view flag (<c>+0x1a9</c>, <b>Verified</b> in the decompile of <c>FUN_1405c9f60</c>): the pass sets it, and only the range and camera
    /// tests clear it, which it skips for a character <see cref="Immune"/> to off-screen mode. For the rest: on screen by <see cref="OnScreen"/>
    /// against the host's camera (<see cref="World.View"/>), else within <see cref="MedicalTimeBudget.NpcRange"/> of
    /// <see cref="World.ViewPosition"/>; without either, only the immune.
    /// </summary>
    public static bool InView(World world, int slot, CharacterCold cold, Vector3 at)
    {
        if (Immune(world, slot, cold)) return true;
        if (world.View is { } view) return OnScreen(view, at);

        float range = MedicalTimeBudget.NpcRange;
        return world.ViewPosition is { } eye && Vector3.DistanceSquared(at, eye) <= range * range;
    }

    /// <summary>
    /// Whether a character is exempt from off-screen mode (<c>isImmuneToOffscreenMode</c>, <c>FUN_1405c79c0</c>, <b>Verified</b> in the decompile):
    /// it is of the player's faction, it is engaged with a player (<see cref="EngagedWithPlayer"/>), or it stands in a loaded zone and leads a war
    /// campaign (<see cref="MissionFormation.LeadsCampaign"/>; a dormant character's zone is not loaded, <see cref="CharacterHot.Dormant"/>). Such a
    /// character always counts as in view, so it never moves on the doubled off-screen time.
    /// </summary>
    public static bool Immune(World world, int slot, CharacterCold cold) =>
        cold.IsPlayer
        || EngagedWithPlayer(world, slot, cold)
        || !world.Characters.Previous[slot].Dormant && MissionFormation.LeadsCampaign(world, slot);

    /// <summary>
    /// <c>Character +0x250</c> (<c>_isEngagedWithAPlayer</c>, <b>Verified</b> in the decompile): cleared by each periodic update
    /// (<c>FUN_1405ccd90</c>) and set again by the combat AI's update (<c>FUN_14060d6a0</c>) while the fight's current target is of the player's
    /// faction; being attacked by one does not set it. Meitou reads the fight's target as of the last tick (<see cref="CombatSystem.TargetOf"/>).
    /// </summary>
    static bool EngagedWithPlayer(World world, int slot, CharacterCold cold)
    {
        if (!cold.InCombat || world.SystemOf<CombatSystem>() is not { } combat) return false;

        var table = world.Characters;
        var (t, generation) = combat.TargetOf(slot, table.Previous[slot].Generation);
        return table.IsAlive(new CharacterId(t, generation)) && table.Cold(t) is { IsPlayer: true };
    }

    /// <summary>
    /// Whether a point's body is inside the view: within the range of the eye and the frustum.
    /// </summary>
    public static bool OnScreen(CameraViewCommand view, Vector3 at)
    {
        var v = at + new Vector3(0, BodyRadius, 0) - view.Eye;
        if (v.LengthSquared() > view.NpcRange * view.NpcRange) return false;
        var forward = Vector3.Normalize(view.Forward);
        var right = Vector3.Cross(forward, Vector3.UnitY);
        if (right.LengthSquared() < 1e-8f) right = Vector3.UnitX;
        right = Vector3.Normalize(right);
        var up = Vector3.Cross(right, forward);
        float z = Vector3.Dot(v, forward);
        float tanY = StrictMathF.Tan(view.FovY / 2), tanX = tanY * view.Aspect;
        float slackY = BodyRadius * MathF.Sqrt(1 + tanY * tanY), slackX = BodyRadius * MathF.Sqrt(1 + tanX * tanX);
        return z > -BodyRadius && MathF.Abs(Vector3.Dot(v, up)) <= z * tanY + slackY && MathF.Abs(Vector3.Dot(v, right)) <= z * tanX + slackX;
    }
}