using System.Numerics;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Navigation;

namespace Meitou.Simulation.Locks;

/// <summary>
/// Smashing a wall (Task_BashDoor serving 272 Smashing, docs/game/locks.md "Smash a wall"): an NPC attacker whose target lies behind fortifications
/// no gate leads through plans 270 -> 272 on the nearest wall of its own region (<see cref="GatePlan.PlansSmash"/>), walks to it and strikes it until
/// it is destroyed. <see cref="CharacterCold.Bashing"/> names the wall site, <see cref="CharacterCold.BashWall"/> is set.
/// </summary>
public sealed partial class LockSystem
{
    /// <summary>
    /// 270's wall scan (<c>FUN_1405a3f60</c>, <c>BuildingFinder_WallsToSmash</c> <c>FUN_1405b0da0</c>, <b>Verified</b>): the wall buildings
    /// (function BF_WALL, non-gate sites that link together with <c>link type</c> 0 or 3; short pieces, connectors and wedges are rejected by
    /// <c>FUN_140297fd0</c> and <c>FUN_140297fb0</c>) sorted by distance from the looker, the first whose gate code is <paramref name="code"/>
    /// (<c>FUN_1405b0eb0</c>); when <paramref name="town"/> is positive only walls belonging to that player outpost match. A wall line's attached
    /// pieces are the line's own. Engine choice: a wall in <paramref name="ignoreFor"/>'s unreachable-target ignore map or owned by an
    /// offline-protected faction is passed over. Null: none.
    /// </summary>
    internal BuildSite? NearestWall(World world, Vector3 from, int code, int town = 0, CharacterCold? ignoreFor = null)
    {
        if (Regions is null || Combat?.Construction is not { } construction) return null;

        BuildSite? best = null;
        float bestD = float.MaxValue;
        foreach (var site in world.Buildings.All)
        {
            if (site.Destroyed || site.WallParent is not null || site.Progress <= 0 || world.Offline.Frozen(site.Owner)
                    || ignoreFor is { IsPlayer: false } && world.Offline.BreakInBlocked(site.Owner)
                    || construction.Data(site.Record) is not { LinksTogether: true, IsWallGate: false, LinkType: 0 or 3 })
                continue;
            if (town > 0 && TownLookup.PlayerTownOf(world, site)?.Number != town) continue;
            if (ignoreFor is not null && ignoreFor.IsIgnored(new IgnoreKey(site.Id, default), world.Tick)) continue;

            float d = Vector2.DistanceSquared(Flat(from), new Vector2(site.Position.X, site.Position.Z));
            if (d >= bestD || !WallFacesRegion(Regions, site.Position, code)) continue;

            (best, bestD) = (site, d);
        }

        return best;
    }

    /// <summary>
    /// Whether a wall at <paramref name="pos"/> is in or borders gate region <paramref name="code"/> (falls back to nearby ground samples when the
    /// wall's own footprint carves a navmesh cutout).
    /// </summary>
    static bool WallFacesRegion(IGateRegions regions, Vector3 pos, int code)
    {
        int at = regions.CodeAt(pos);
        if (at >= 0) return at == code;

        return AssaultGoals.TouchesCode(regions, pos, code);
    }

    /// <summary>
    /// The fallback of <see cref="FindGateBasher"/>: no gate leads to the target, so the planner's 270 picks a wall of the attacker's region to
    /// smash; true when the plan does.
    /// </summary>
    bool FindWallBasher(World world, int s, int t, CharacterCold c, int code)
    {
        var wall = NearestWall(world, world.Characters.Next[s].Position, code, ignoreFor: c);
        if (wall is null || !ThreadGatePlan().PlansSmash(world, Combat, this, s, t, wall)) return false;

        c.Bashing = wall.Id;
        c.BashWall = true;
        c.BashTime = 0;
        return true;
    }

    /// <summary>
    /// The wall site <paramref name="id"/> as the swing and the end test see it (its line's root, which takes the blows).
    /// </summary>
    internal static BuildSite? LineOf(World world, string id) =>
        world.Buildings.Find(id) is { } site ? (site.WallParent is { } parent && world.Buildings.Find(parent) is { } line ? line : site) : null;

    /// <summary>
    /// One update of a wall basher (<c>FUN_140348c10</c> for 272): it ends when the wall is destroyed, the attacker is down or no longer attacking;
    /// it walks to the wall's reach (<see cref="GatePlan.AtWall"/>), faces it and, at 0.6 of every <see cref="BashClipSeconds"/>, strikes it with its
    /// blow's damage (<see cref="CombatSystem.StrikeWall"/>, the wall line's formula). No crime is booked: only doors book Burglary.
    /// </summary>
    void Smash(World world, int s, CharacterCold c, string wallId)
    {
        var table = world.Characters;
        ref var n = ref table.Next[s];
        if (LineOf(world, wallId) is not { Destroyed: false } line || world.Offline.StructureProtected(line.Owner, c)
                || world.Buildings.Find(wallId) is not { } wall || c.Medical is { Incapacitated: true }
                || (!c.BashOrdered && !c.BashErrand && n.Task != (byte)CharacterTask.Attack))
        {
            StopBashing(table, s, c);
            return;
        }

        if (DrawForBash(c)) return;

        if (!GatePlan.AtWall(world, this, wall, n))
        {
            if ((n.Flags & (ushort)MoveFlags.AnyPath) == 0)
            {
                if (c.BashTime < 0)
                {
                    StopBashing(table, s, c);
                    return;
                }

                n.Goal = new Vector2(wall.Position.X, wall.Position.Z);
                n.Mode = Ai.MoveStart.Start(c, Ai.MoveStart.Running);
                n.Flags |= (ushort)MoveFlags.NeedPath;
                c.BashTime = -1;
            }

            return;
        }

        if ((n.Flags & (ushort)MoveFlags.AnyPath) != 0)
        {
            n.Flags = (ushort)(n.Flags & ~(ushort)MoveFlags.AnyPath);
            n.PathCursor = 0;
            c.PathRequest = 0;
        }

        if (ThreatStops(world, s, c))
        {
            StopBashing(table, s, c);
            return;
        }

        if (c.BashErrand && c.DoorWay is null && n.Task == (byte)CharacterTask.GoTo) TaskStart.Stand(table, s);

        var face = new Vector2(wall.Position.X, wall.Position.Z) - Flat(n.Position);
        if (face.LengthSquared() > 1e-4f) n.Yaw = StrictMathF.Atan2(face.X, face.Y);
        if (c.BashTime < 0) c.BashTime = 0;
        if (!BashBlowLands(c, world.Tick, world.TickSeconds)) return;
        float force = Packet(c) is var (cut, blunt, animal) ? (2 * blunt + 0.5f * cut) * (animal ? 0.25f : 1) : 0;
        if (CombatSystem.StrikeWall(world, wall, force, s)) StopBashing(table, s, c);
    }
}