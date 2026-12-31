using System.Numerics;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Bodies;

/// <summary>
/// The camera the world is looked at through, passed by the host once a frame (nothing is on screen without it, as in a headless world): where the
/// eye is, which way it looks, the vertical field of view and the aspect ratio, and the NPC view range (<c>npc range</c>) beyond which a character is
/// not shown.
/// </summary>
public sealed record CameraViewCommand(Vector3 Eye, Vector3 Forward, float FovY, float Aspect, float NpcRange) : SimCommand
{
    /// <summary>
    /// The camera's far plane: a gigantic race is in view up to it, not only within <see cref="NpcRange"/> (infinite: none given).
    /// </summary>
    public float FarClip { get; init; } = float.PositiveInfinity;
}

/// <summary>
/// The original's in-view flag (<c>Character +0x1a9</c>, set by the visibility pass <c>FUN_1405c9f60</c>): <see cref="InView"/>, the one way to
/// read it. Read by the update budgets (<see cref="MedicalTimeBudget"/>), the off-screen step time (<c>MovementSystem.OffViewTimeFactor</c>), the
/// top speed's medical turn, the sight pass's gates, the sight ray, the package sensing hooks (<c>AggroSystem.HookRuns</c>) and the kept and
/// thinned platoons' unload (<c>PopulationSystem.MemberInView</c>, <c>ThinOutOfZone</c>).
/// </summary>
public static class MedicalClock
{
    /// <summary>
    /// The factor on a body mesh's largest half extent that gives the radius of its view test (<c>FUN_1405c9f60</c>, <b>Verified</b>).
    /// </summary>
    const float ExtentScale = 1.5f;

    /// <summary>
    /// The view test's radius for a body whose mesh is not known: that of <c>human_male.mesh</c> (half extent 9.7272), the mesh the original falls
    /// back to.
    /// </summary>
    public const float BodyRadius = ExtentScale * 9.7272f;

    /// <summary>
    /// How far above the feet the view test's second point is (<c>FUN_1405c9f60</c>, <b>Verified</b>).
    /// </summary>
    const float RaisedPoint = 18;

    /// <summary>
    /// The camera's near clip distance (docs/formats/camera.md "Lens").
    /// </summary>
    const float NearClip = 5;

    /// <summary>
    /// The in-view flag (<c>+0x1a9</c>, <b>Verified</b> in the decompile of <c>FUN_1405c9f60</c>): the pass sets it, and only the range and camera
    /// tests clear it, which it skips for a character <see cref="Immune"/> to off-screen mode. For the rest: on screen by <see cref="OnScreen"/>
    /// against the host's camera (<see cref="World.View"/>), else within <see cref="MedicalTimeBudget.NpcRange"/> of
    /// <see cref="World.ViewPosition"/>, and on a server within a remote seat's view (<see cref="World.SeatEyes"/>); without any, only the immune.
    /// </summary>
    internal static bool InView(World world, int slot, CharacterCold cold, Vector3 at) =>
        CameraSees(world, cold, at, cold.Race is { Gigantic: true }) == true || Immune(world, slot, cold);

    /// <summary>
    /// <see cref="InView(World, int, CharacterCold, Vector3)"/> using pre-resolved combat system and active campaign-leader slots so parallel
    /// classification avoids per-character squad and platoon lookups.
    /// </summary>
    internal static bool InView(World world, int slot, CharacterCold cold, Vector3 at, CombatSystem? combat, HashSet<int> campaignLeaders) =>
        CameraSees(world, cold, at, cold.Race is { Gigantic: true }) == true || Immune(world, slot, cold, combat, campaignLeaders);

    /// <summary>
    /// The camera part of the view test: on screen by <see cref="OnScreen"/> against the host's camera (<see cref="World.View"/>), else within
    /// <see cref="MedicalTimeBudget.NpcRange"/> of <see cref="World.ViewPosition"/>; null in a world told neither. The one copy of it: the in-view
    /// flag adds the immunity (<see cref="InView"/>); the arrival banter's "on screen" test (#430) takes it alone, as its candidates are all
    /// immune. On a server a place within a remote seat's near radius of its view (<see cref="World.SeatEyes"/>) is seen too: the seats' clients
    /// tell the world no camera, and the server's own camera is no player's. A <paramref name="gigantic"/> race skips the range test (race
    /// <c>+0x78</c>, <c>FUN_1405c9f60</c>): it is seen in the whole frustum, and within each reach as far as it is drawn.
    /// </summary>
    internal static bool? CameraSees(World world, CharacterCold cold, Vector3 at, bool gigantic)
    {
        if (world.SeatEyes.Sees(at, gigantic)) return true;
        if (world.View is { } view) return OnScreen(view, at, gigantic, RadiusOf(world, cold));
        if (world.ViewPosition is not { } eye) return null;

        float range = MedicalTimeBudget.NpcRange * (gigantic ? Meitou.Data.Gameplay.Bodies.RaceData.GiganticDrawScale : 1);
        return Vector3.DistanceSquared(at, eye) <= range * range;
    }

    /// <summary>
    /// Whether a character is exempt from off-screen mode (<c>isImmuneToOffscreenMode</c>, <c>FUN_1405c79c0</c>, <b>Verified</b> in the decompile):
    /// it is of the player's faction, it is engaged with a player (<see cref="EngagedWithPlayer"/>), or it stands in a loaded zone
    /// (<see cref="InLoadedZone"/>) and leads a war campaign (<see cref="MissionFormation.LeadsCampaign"/>). Such a character always counts as in
    /// view, so it never moves on the doubled off-screen time.
    /// </summary>
    internal static bool Immune(World world, int slot, CharacterCold cold) =>
        world.Players.Includes(cold)
        || EngagedWithPlayer(world, world.SystemOf<CombatSystem>(), slot, cold)
        || MissionFormation.LeadsCampaign(world, slot) && InLoadedZone(world, slot);

    /// <summary>
    /// <see cref="Immune(World, int, CharacterCold)"/> using pre-resolved combat system and active campaign-leader slots.
    /// </summary>
    static bool Immune(World world, int slot, CharacterCold cold, CombatSystem? combat, HashSet<int> campaignLeaders) =>
        world.Players.Includes(cold)
        || EngagedWithPlayer(world, combat, slot, cold)
        || campaignLeaders.Count > 0 && campaignLeaders.Contains(slot) && InLoadedZone(world, slot);

    /// <summary>
    /// The immunity's zone test (<c>ZoneMap::isLoadedMT</c> and the zone's bounds less its unloaded edges): its zone is active
    /// (<see cref="CharacterHot.Dormant"/>) and, where a population loads zones (<see cref="World.LoadedZones"/>), the point is inside the trimmed
    /// box (<see cref="PopulationSystem.OutOfZone"/>).
    /// </summary>
    static bool InLoadedZone(World world, int slot)
    {
        ref readonly var at = ref world.Characters.Previous[slot];
        if (at.Dormant) return false;
        if (world.LoadedZones is null || world.SystemOf<PopulationSystem>() is not { } population) return true;

        return !population.OutOfZone(at.Position);
    }

    /// <summary>
    /// <c>Character +0x250</c> (<c>_isEngagedWithAPlayer</c>, <b>Verified</b> in the decompile): cleared by each periodic update
    /// (<c>FUN_1405ccd90</c>) and set again by the combat AI's update (<c>FUN_14060d6a0</c>) while the fight's current target is of the player's
    /// faction; being attacked by one does not set it. Meitou reads the fight's target as of the last tick (<see cref="CombatSystem.TargetOf"/>).
    /// </summary>
    static bool EngagedWithPlayer(World world, CombatSystem? combat, int slot, CharacterCold cold)
    {
        if (!cold.InCombat || combat is null) return false;

        var table = world.Characters;
        var (t, generation) = combat.TargetOf(slot, table.Previous[slot].Generation);
        return table.IsAlive(new CharacterId(t, generation)) && world.Players.Includes(table.Cold(t));
    }

    /// <summary>
    /// The radius of a character's view test (<c>FUN_1405c9f60</c>, <b>Verified</b>): <see cref="ExtentScale"/> x the largest half extent of its body
    /// mesh, so a person's is about 15, a Beak Thing's 56 and a Leviathan's 164.
    /// </summary>
    static float RadiusOf(World world, CharacterCold cold) =>
        cold.Appearance is { } look && world.SystemOf<BodySystem>()?.Rigs?.BodyExtent(look.BodyMesh) is { } extent ? ExtentScale * extent : BodyRadius;

    /// <summary>
    /// <see cref="OnScreen(CameraViewCommand, Vector3, bool, float)"/> for a person.
    /// </summary>
    public static bool OnScreen(CameraViewCommand view, Vector3 at) => OnScreen(view, at, gigantic: false);

    /// <summary>
    /// <see cref="OnScreen(CameraViewCommand, Vector3, bool, float)"/> with a person's radius.
    /// </summary>
    public static bool OnScreen(CameraViewCommand view, Vector3 at, bool gigantic) => OnScreen(view, at, gigantic, BodyRadius);

    /// <summary>
    /// Whether a character with its feet at <paramref name="at"/> is on screen (<c>FUN_1405c9f60</c>, <b>Verified</b>): its feet within the view range
    /// of the eye, which a <paramref name="gigantic"/> race skips, and the sphere of <paramref name="radius"/> round its feet or round the point
    /// <see cref="RaisedPoint"/> above them not wholly outside any of the frustum's planes.
    /// </summary>
    public static bool OnScreen(CameraViewCommand view, Vector3 at, bool gigantic, float radius)
    {
        if (!gigantic && Vector3.DistanceSquared(at, view.Eye) > view.NpcRange * view.NpcRange) return false;

        var forward = Vector3.Normalize(view.Forward);
        var right = Vector3.Cross(forward, Vector3.UnitY);
        if (right.LengthSquared() < 1e-8f) right = Vector3.UnitX;
        right = Vector3.Normalize(right);
        var up = Vector3.Cross(right, forward);

        float tanY = StrictMathF.Tan(view.FovY / 2), tanX = tanY * view.Aspect;
        float slackY = radius * MathF.Sqrt(1 + tanY * tanY), slackX = radius * MathF.Sqrt(1 + tanX * tanX);

        var feet = at - view.Eye;
        return Inside(feet) || Inside(feet + new Vector3(0, RaisedPoint, 0));

        bool Inside(Vector3 v)
        {
            float z = Vector3.Dot(v, forward);
            return z >= NearClip - radius && z <= view.FarClip + radius
                && MathF.Abs(Vector3.Dot(v, up)) <= z * tanY + slackY && MathF.Abs(Vector3.Dot(v, right)) <= z * tanX + slackX;
        }
    }
}