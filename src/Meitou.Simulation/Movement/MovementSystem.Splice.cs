using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Simulation.Movement;

/// <summary>
/// Splicing a long route (docs/game/pathfinding.md "Long routes", engine choice): when zones along a walker's path go live, or it reaches the
/// provisional part, it asks for a path only to a point of its own path ahead and replaces the path up to that point, keeping the rest and following
/// the old path until the answer comes. Asking for the whole way each time turned walkers about and dropped orders whenever one answer failed.
/// </summary>
public sealed partial class MovementSystem
{
    /// <summary>
    /// How far along its path (units) a splice reaches at least: about the zones the long route loads ahead (engine choice, the navmesh's lookahead).
    /// </summary>
    public const float SpliceReach = 4000;

    /// <summary>
    /// The shortest navmesh part (units) of a long route whose rest is asked for on its way (<see cref="AskAheadFrom"/>; engine choice: a shorter one
    /// ends at a zone not loaded yet, whose going live asks anyway).
    /// </summary>
    const float AskAheadLength = 1000;

    /// <summary>
    /// The point of <paramref name="path"/> from which a walker asks for the way past its navmesh part, the first <paramref name="exact"/> points:
    /// the first with less than half that part left. <see cref="int.MaxValue"/> without a provisional part, or after a navmesh part under
    /// <see cref="AskAheadLength"/>.
    /// </summary>
    internal static int AskAheadFrom(Vector3 start, Vector3[] path, int exact)
    {
        if (exact >= path.Length) return int.MaxValue;

        float length = 0;
        for (int i = 0; i < exact; i++) length += LegLength(start, path, i);
        if (length < AskAheadLength) return int.MaxValue;

        float along = 0;
        int ask = 0;
        while (ask < exact && along < length / 2) along += LegLength(start, path, ask++);

        return ask;
    }

    /// <summary>
    /// The X/Z length of the leg to point <paramref name="i"/> of <paramref name="path"/> (the first from <paramref name="start"/>).
    /// </summary>
    static float LegLength(Vector3 start, Vector3[] path, int i)
    {
        var a = i == 0 ? start : path[i - 1];
        return Vector2.Distance(new(a.X, a.Z), new(path[i].X, path[i].Z));
    }

    /// <summary>
    /// Asks for a splice of the walker's path (partition-safe: its own state): to the point <see cref="SpliceReach"/> along it, or past the last of
    /// <paramref name="zones"/> its navmesh part crosses when that is further. On the provisional part that point can lie on a leg
    /// (<see cref="CharacterCold.SpliceTo"/>): the terrain grid's legs are up to thousands of units long, and its corner before such a leg can stand
    /// in a pocket of the navmesh, from which the next splice turned the walker back.
    /// </summary>
    internal static void AskSplice(ref CharacterHot n, CharacterCold cold, IReadOnlySet<ZoneCoordinate>? zones = null)
    {
        if ((n.Flags & (ushort)(MoveFlags.NeedPath | MoveFlags.Pending)) != 0 || n.PathCursor >= cold.Path.Length)
            return;

        if (cold.PathGoal != LegGoal(n, cold))
        {
            cold.SplicePath = null;
            n.Flags |= (ushort)MoveFlags.NeedPath;
            return;
        }

        int reach = ReachEnd(n.Position, cold.Path, n.PathCursor, cold.PathExact, out var onLeg);
        int crossing = zones is null ? -1 : LastCrossing(n.Position, cold.Path, n.PathCursor, cold.PathExact, zones);

        cold.SplicePath = cold.Path;
        cold.SpliceEnd = Math.Max(reach, crossing);
        cold.SpliceTo = crossing > reach ? null : onLeg;
        cold.SpliceGoal = cold.PathGoal;
        n.Flags |= (ushort)MoveFlags.NeedPath;
    }

    /// <summary>
    /// The last point of the path from <paramref name="cursor"/> within <see cref="SpliceReach"/> of <paramref name="at"/> along it: the next point
    /// at least, or the one before it when the leg to the next is provisional (from point <paramref name="exact"/> on) and longer.
    /// <paramref name="onLeg"/>: the point <see cref="SpliceReach"/> along when a provisional leg goes past it, else null.
    /// </summary>
    internal static int ReachEnd(Vector3 at, Vector3[] path, int cursor, int exact, out Vector3? onLeg)
    {
        onLeg = null;
        var a = at;
        float along = 0;
        for (int i = cursor; i < path.Length; i++)
        {
            float leg = Vector2.Distance(new(a.X, a.Z), new(path[i].X, path[i].Z));
            if (along + leg > SpliceReach)
            {
                if (i >= exact && along < SpliceReach) onLeg = Vector3.Lerp(a, path[i], (SpliceReach - along) / leg);
                if (i > cursor || onLeg is not null) return i - 1;
            }

            along += leg;
            a = path[i];
        }

        return path.Length - 1;
    }

    /// <summary>
    /// The end of the last leg from <paramref name="cursor"/> on that enters one of <paramref name="zones"/> (-1: none does), on the navmesh part alone
    /// (up to point <paramref name="exact"/>): the provisional part is asked for anew as the walker nears it, and its corners are the terrain
    /// grid's, which can stand in a pocket of the navmesh.
    /// </summary>
    static int LastCrossing(Vector3 at, Vector3[] path, int cursor, int exact, IReadOnlySet<ZoneCoordinate> zones)
    {
        int last = -1;
        var a = at;
        for (int i = cursor; i < Math.Min(exact, path.Length); i++)
        {
            if (Crosses(a, [path[i]], 0, zones)) last = i;

            a = path[i];
        }

        return last;
    }

    /// <summary>
    /// The point a splice asked for goes to (one on a leg at the terrain grid's height, the caller's to set on the ground); null when the request is for the whole way (no splice, or the path or goal changed since).
    /// </summary>
    internal static Vector3? SpliceTarget(in CharacterHot n, CharacterCold cold)
    {
        if (cold.SplicePath is not { } path || !ReferenceEquals(path, cold.Path) || cold.SpliceGoal != LegGoal(n, cold))
            return null;

        // The point on a leg is still ahead while the walker heads for that leg's end.
        int last = cold.SpliceTo is null ? cold.SpliceEnd : cold.SpliceEnd + 1;
        if ((n.Flags & (ushort)MoveFlags.HasPath) == 0 || last < n.PathCursor || last >= path.Length)
            return null;

        return cold.SpliceTo ?? path[last];
    }

    /// <summary>
    /// Takes a splice's answer (true), or asks for the whole way when it found none, only a dead end, or the path changed meanwhile
    /// (false: the caller handles the answer as an ordinary one when it was not a splice at all).
    /// </summary>
    static bool TakeSpliceAnswer(IWalkability walk, ref CharacterHot n, CharacterCold cold, PathAnswer answer)
    {
        if (answer.Id != cold.SpliceRequest) return false;

        var old = cold.SplicePath;
        cold.SpliceRequest = 0;
        cold.SplicePath = null;

        // A point of its path the walker cannot reach is no way on: the whole way is asked for, past it.
        bool leadsOn = answer.Path is { Found: true, IsDeadEnd: false };
        if (leadsOn && old is not null && ReferenceEquals(old, cold.Path) && (n.Flags & (ushort)MoveFlags.HasPath) != 0)
            Splice(walk, ref n, cold, old, answer.Path);
        else
            n.Flags |= (ushort)MoveFlags.NeedPath;

        return true;
    }

    /// <summary>
    /// The found path in place of the old one up to and with its point <see cref="CharacterCold.SpliceEnd"/>; the rest of the old one follows it.
    /// </summary>
    static void Splice(IWalkability walk, ref CharacterHot n, CharacterCold cold, Vector3[] old, PathResult head)
    {
        int end = cold.SpliceEnd;
        int added = head.Points.Count - 1;

        cold.Path = [.. head.Points.Skip(1), .. old.AsSpan(end + 1)];
        cold.PathStart = head.Points[0];
        cold.PathExact = head.IsProvisional ? head.Exact - 1
            : cold.PathExact == int.MaxValue ? int.MaxValue
            : added + Math.Max(cold.PathExact - (end + 1), 0);

        if (LeadsOn(head)) cold.ProvisionalBlocked = 0;

        n.PathCursor = Join(walk, n.Position, head.Points[0], cold.Path, held: cold.BlockedRepaths > 0);
        cold.PathAskAhead = AskAheadFrom(cold.PathStart, cold.Path, cold.PathExact);
    }
}
