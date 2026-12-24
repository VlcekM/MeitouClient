using System.Globalization;
using System.Numerics;
using Meitou.Data.Fcs;

namespace Meitou.Data.World;

/// <summary>
/// A mutable road in <see cref="RoadDraft"/>: its points, junctions, width, weight, hidden flag, measured length and session edit state.
/// </summary>
public sealed class RoadDraftRoad
{
    /// <summary>
    /// The ROAD record's string id (empty until assigned on save, or a temporary id while in the session).
    /// </summary>
    public string Id { get; set; } = "";

    /// <summary>
    /// The road's width in world units (10..200; default 80).
    /// </summary>
    public float Width { get; set; } = RoadDraft.DefaultWidth;

    /// <summary>
    /// The road's routing weight (default 1).
    /// </summary>
    public float Weight { get; set; } = 1;

    /// <summary>
    /// Whether the road renders to the overlay with value 2 (foliage clearing only) instead of 255.
    /// </summary>
    public bool Hidden { get; set; }

    /// <summary>
    /// The road's points in world space (Y absolute).
    /// </summary>
    public List<Vector3> Points { get; } = [];

    /// <summary>
    /// The junction at <see cref="Points"/>[0].
    /// </summary>
    public required RoadDraftJunction Start { get; set; }

    /// <summary>
    /// The junction at <see cref="Points"/>[^1].
    /// </summary>
    public required RoadDraftJunction End { get; set; }

    /// <summary>
    /// Total 3D polyline length across <see cref="Points"/>.
    /// </summary>
    public float Length { get; set; }

    /// <summary>
    /// Whether the road was modified or created in this editing session.
    /// </summary>
    public bool Changed { get; set; }

    /// <summary>
    /// Whether the road was created in this session (did not exist in the loaded level data before editing).
    /// </summary>
    public bool Created { get; set; }
}

/// <summary>
/// A junction connecting one or more <see cref="RoadDraftRoad"/> ends.
/// </summary>
public sealed class RoadDraftJunction(int number)
{
    /// <summary>
    /// The junction's number written into ROAD <c>start</c> / <c>end</c>.
    /// </summary>
    public int Number { get; set; } = number;

    /// <summary>
    /// The roads meeting at this junction.
    /// </summary>
    public List<RoadDraftRoad> Roads { get; } = [];

    /// <summary>
    /// The world position of this junction from its first connected road; <see cref="Vector3.Zero"/> when empty.
    /// </summary>
    public Vector3 Position
    {
        get
        {
            if (Roads.Count == 0) return Vector3.Zero;

            var first = Roads[0];
            if (first.Points.Count == 0) return Vector3.Zero;

            return first.Start == this ? first.Points[0] : first.Points[^1];
        }
    }
}

/// <summary>
/// A foliage removal disc of <c>5-roadfoliage</c>: centre position, radius (0 when deleted) and session edit state.
/// </summary>
public sealed class RoadDraftDisc(int slot, Vector3 position, float radius)
{
    /// <summary>
    /// The disc's slot index (saved as lowercase hex in <c>5-roadfoliage</c>).
    /// </summary>
    public int Slot { get; } = slot;

    /// <summary>
    /// The disc's centre in world space.
    /// </summary>
    public Vector3 Position { get; set; } = position;

    /// <summary>
    /// The disc's radius in world units; 0 marks a deleted slot.
    /// </summary>
    public float Radius { get; set; } = radius;

    /// <summary>
    /// Whether this disc was changed or created in this editing session.
    /// </summary>
    public bool Changed { get; set; }
}

/// <summary>
/// Result of <see cref="RoadDraft.Validate"/>: counts of cleaned duplicates and repeated points, connectivity errors, and partial duplicate warning.
/// </summary>
public sealed record RoadValidationResult(
    int ErasedDuplicates,
    int RemovedZeroLengthPoints,
    int BadSections,
    RoadDraftRoad? BadRoad,
    RoadDraftRoad? PartialDuplicate);

/// <summary>
/// Editable road network and foliage removal discs of the level editor's Navmesh Tools (docs/game/level-editor.md): supports loading from
/// <see cref="WorldLevelData"/>, creating, splitting, dragging, merging, erasing, projecting onto terrain and validating roads, plus managing
/// <c>5-roadfoliage</c> discs.
/// </summary>
public sealed class RoadDraft
{
    #region Constants and state

    /// <summary>
    /// Default width of a newly started road when none is selected, and the editor's allowed width range.
    /// </summary>
    public const float DefaultWidth = 80, MinWidth = 10, MaxWidth = 200;

    /// <summary>
    /// Maximum X/Z distance between two ends sharing a junction number to be joined at one junction (matching <c>RoadNetwork.JunctionReach</c>).
    /// </summary>
    public const float JunctionReach = 100;

    /// <summary>
    /// All active roads in the draft.
    /// </summary>
    public List<RoadDraftRoad> Roads { get; } = [];

    /// <summary>
    /// All active junctions in the draft.
    /// </summary>
    public List<RoadDraftJunction> Junctions { get; } = [];

    /// <summary>
    /// All foliage removal discs indexed by slot order (deleted slots keep <see cref="RoadDraftDisc.Radius"/> == 0).
    /// </summary>
    public List<RoadDraftDisc> Discs { get; } = [];

    /// <summary>
    /// Ids of roads that existed before this session and were erased.
    /// </summary>
    public HashSet<string> DeletedRoadIds { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Next unused junction number.
    /// </summary>
    int _nextJunctionNumber;

    /// <summary>
    /// Next numeric prefix for newly created road ids.
    /// </summary>
    int _nextRoadNumber = 1;

    /// <summary>
    /// Every road id already seen (live or deleted) so new ids never collide.
    /// </summary>
    readonly HashSet<string> _takenIds = new(StringComparer.Ordinal);

    #endregion

    #region Loading

    /// <summary>
    /// Loads the current roads and <c>5-roadfoliage</c> discs from <paramref name="levels"/>. Ends sharing a junction number over
    /// <see cref="JunctionReach"/> apart stay in separate junctions so mismatched base junction numbers do not cross-connect.
    /// </summary>
    public static RoadDraft Load(WorldLevelData levels)
    {
        var draft = new RoadDraft();
        draft.LoadRoads(levels);
        draft.LoadDiscs(levels);
        return draft;
    }

    /// <summary>
    /// Populates <see cref="Roads"/> and <see cref="Junctions"/> from <paramref name="levels"/>.
    /// </summary>
    void LoadRoads(WorldLevelData levels)
    {
        var byNumber = new Dictionary<int, List<RoadDraftJunction>>();
        int maxJunction = -1;
        int maxIdNumber = Math.Max(0, levels.LevelInfo.NextId);

        RoadDraftJunction ResolveJunction(int number, Vector3 at)
        {
            if (number > maxJunction) maxJunction = number;
            if (!byNumber.TryGetValue(number, out var list)) byNumber[number] = list = [];

            foreach (var existing in list)
            {
                var pos = existing.Position;
                float dx = pos.X - at.X, dz = pos.Z - at.Z;
                if (dx * dx + dz * dz <= JunctionReach * JunctionReach) return existing;
            }

            var created = new RoadDraftJunction(number);
            list.Add(created);
            Junctions.Add(created);
            return created;
        }

        var roadList = levels.Level.Find(WorldLevelData.RoadListId);
        foreach (var record in levels.Level.OfType(FcsRecordType.Road))
        {
            _takenIds.Add(record.StringId);
            int idNum = LeadingNumber(record.StringId);
            if (idNum >= maxIdNumber) maxIdNumber = idNum + 1;

            if (roadList is not null && roadList.Instances.TryGetValue(record.StringId, out var listEntry) && listEntry.IsCleared)
                continue;

            var points = ReadPoints(record);
            if (points.Count < 2) continue;

            var start = ResolveJunction(record.GetInt("start"), points[0]);
            var end = ResolveJunction(record.GetInt("end"), points[^1]);
            float width = record.Floats.TryGetValue("width", out float w) && w > 0 ? w : DefaultWidth;
            float weight = record.Floats.TryGetValue("weight", out float wt) && wt > 0 ? wt : 1;

            var road = new RoadDraftRoad
            {
                Id = record.StringId,
                Width = width,
                Weight = weight,
                Hidden = record.GetBool("hidden"),
                Start = start,
                End = end,
                Length = record.GetFloat("length"),
            };
            road.Points.AddRange(points);
            if (road.Length <= 0) Measure(road);

            Roads.Add(road);
            start.Roads.Add(road);
            if (end != start) end.Roads.Add(road);
        }

        _nextJunctionNumber = maxJunction + 1;
        _nextRoadNumber = Math.Max(1, maxIdNumber);
    }

    /// <summary>
    /// Populates <see cref="Discs"/> from <c>5-roadfoliage</c> in <paramref name="levels"/>.
    /// </summary>
    void LoadDiscs(WorldLevelData levels)
    {
        if (levels.Level.Find(WorldLevelData.RoadFoliageId) is not { } foliage) return;

        var parsed = new SortedDictionary<int, RoadDraftDisc>();
        foreach (var inst in foliage.Instances.Values)
        {
            if (inst.IsCleared) continue;
            if (!int.TryParse(inst.Id, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int slot) || slot < 0) continue;

            // The original stores the disc's radius in the first quaternion component on disk (Rotation.W in C#).
            parsed[slot] = new RoadDraftDisc(slot, inst.Position, inst.Rotation.W);
        }

        if (parsed.Count == 0) return;

        int highest = parsed.Keys.Max();
        for (int i = 0; i <= highest; i++)
            Discs.Add(parsed.TryGetValue(i, out var disc) ? disc : new RoadDraftDisc(i, Vector3.Zero, 0));
    }

    /// <summary>
    /// Reads a ROAD record's points in hex index order until missing or rotation X &gt;= 1.
    /// </summary>
    static List<Vector3> ReadPoints(GameRecord road)
    {
        var points = new List<Vector3>();
        for (int i = 0; road.Instances.TryGetValue(i.ToString("x", CultureInfo.InvariantCulture), out var point); i++)
        {
            if (point.IsCleared) continue;

            points.Add(point.Position);
            if (point.Rotation.X >= 1) break;
        }

        return points;
    }

    /// <summary>
    /// Leading decimal number before the first hyphen of <paramref name="id"/>, or 0.
    /// </summary>
    static int LeadingNumber(string id)
    {
        int dash = id.IndexOf('-');
        return dash > 0 && int.TryParse(id.AsSpan(0, dash), CultureInfo.InvariantCulture, out int n) ? n : 0;
    }

    #endregion

    #region Road editing

    /// <summary>
    /// Allocates a new unused junction.
    /// </summary>
    RoadDraftJunction NewJunction()
    {
        var j = new RoadDraftJunction(_nextJunctionNumber++);
        Junctions.Add(j);
        return j;
    }

    /// <summary>
    /// Allocates a fresh road id of the form <c>&lt;n&gt;-&lt;modName&gt;</c> (matching the original's road save format, without <c>-INGAME</c>).
    /// </summary>
    public string AllocateRoadId(string modName)
    {
        string id;
        do id = $"{_nextRoadNumber++}-{modName}";
        while (!_takenIds.Add(id));

        return id;
    }

    /// <summary>
    /// Recomputes <see cref="RoadDraftRoad.Length"/> as the sum of 3D segment lengths.
    /// </summary>
    public static float Measure(RoadDraftRoad road)
    {
        float length = 0;
        for (int i = 1; i < road.Points.Count; i++)
            length += Vector3.Distance(road.Points[i - 1], road.Points[i]);

        road.Length = length;
        return length;
    }

    /// <summary>
    /// Returns the world position at <paramref name="fraction"/> (0..1) along <paramref name="road"/>'s length.
    /// </summary>
    public static Vector3 PointAt(RoadDraftRoad road, float fraction)
    {
        if (road.Points.Count == 0) return Vector3.Zero;
        if (road.Points.Count == 1 || fraction <= 0) return road.Points[0];
        if (fraction >= 1) return road.Points[^1];

        float total = road.Length > 0 ? road.Length : Measure(road);
        if (total <= 0) return road.Points[0];

        float target = fraction * total;
        float walked = 0;
        for (int i = 0; i + 1 < road.Points.Count; i++)
        {
            float seg = Vector3.Distance(road.Points[i], road.Points[i + 1]);
            if (walked + seg >= target && seg > 0)
                return Vector3.Lerp(road.Points[i], road.Points[i + 1], (target - walked) / seg);

            walked += seg;
        }

        return road.Points[^1];
    }

    /// <summary>
    /// Starts a new road at <paramref name="start"/> (or at <paramref name="startJunction"/>'s position) with two equal points and a new end
    /// junction.
    /// </summary>
    public RoadDraftRoad CreateRoad(Vector3 start, float width, string modName, RoadDraftJunction? startJunction = null)
    {
        var j0 = startJunction ?? NewJunction();
        var j1 = NewJunction();
        var pos = startJunction is not null ? startJunction.Position : start;

        var road = new RoadDraftRoad
        {
            Id = AllocateRoadId(modName),
            Width = Math.Clamp(width, MinWidth, MaxWidth),
            Weight = 1,
            Hidden = false,
            Start = j0,
            End = j1,
            Changed = true,
            Created = true,
        };
        road.Points.Add(pos);
        road.Points.Add(pos);
        Roads.Add(road);
        j0.Roads.Add(road);
        j1.Roads.Add(road);
        return road;
    }

    /// <summary>
    /// Splits <paramref name="road"/> at <paramref name="at"/> inside segment <paramref name="segment"/>, returning the new junction and the tail
    /// road. Both halves inherit width, weight and hidden state and are marked changed.
    /// </summary>
    public (RoadDraftJunction Junction, RoadDraftRoad Tail) SplitRoad(RoadDraftRoad road, int segment, Vector3 at, string modName)
    {
        segment = Math.Clamp(segment, 0, Math.Max(0, road.Points.Count - 2));
        var mid = NewJunction();
        var oldEnd = road.End;

        var tail = new RoadDraftRoad
        {
            Id = AllocateRoadId(modName),
            Width = road.Width,
            Weight = road.Weight,
            Hidden = road.Hidden,
            Start = mid,
            End = oldEnd,
            Changed = true,
            Created = true,
        };
        tail.Points.Add(at);
        for (int i = segment + 1; i < road.Points.Count; i++) tail.Points.Add(road.Points[i]);

        road.Points.RemoveRange(segment + 1, road.Points.Count - (segment + 1));
        road.Points.Add(at);

        oldEnd.Roads.Remove(road);
        if (!oldEnd.Roads.Contains(tail)) oldEnd.Roads.Add(tail);
        road.End = mid;
        mid.Roads.Add(road);
        mid.Roads.Add(tail);

        road.Changed = true;
        Measure(road);
        Measure(tail);
        Roads.Add(tail);
        return (mid, tail);
    }

    /// <summary>
    /// Connects <paramref name="road"/>'s end to <paramref name="targetJunction"/>, snapping its last point to the junction and trying to merge
    /// both endpoints if a 2-road junction results.
    /// </summary>
    public RoadDraftRoad ConnectEnd(RoadDraftRoad road, RoadDraftJunction targetJunction)
    {
        var oldEnd = road.End;
        if (oldEnd != targetJunction)
        {
            oldEnd.Roads.Remove(road);
            if (oldEnd.Roads.Count == 0) Junctions.Remove(oldEnd);

            road.End = targetJunction;
            if (!targetJunction.Roads.Contains(road)) targetJunction.Roads.Add(road);
        }

        if (road.Points.Count > 0) road.Points[^1] = targetJunction.Position;
        road.Changed = true;
        Measure(road);

        var startJ = road.Start;
        var endJ = road.End;
        var merged = TryMergeJunction(startJ);
        var mergedEnd = TryMergeJunction(endJ);
        return mergedEnd ?? merged ?? road;
    }

    /// <summary>
    /// Moves point <paramref name="pointIndex"/> of <paramref name="road"/> to <paramref name="to"/>; moving an endpoint moves the shared endpoint
    /// of every other road at that junction.
    /// </summary>
    public void MovePoint(RoadDraftRoad road, int pointIndex, Vector3 to)
    {
        if ((uint)pointIndex >= (uint)road.Points.Count) return;

        road.Points[pointIndex] = to;
        road.Changed = true;

        RoadDraftJunction? junction = pointIndex == 0 ? road.Start
            : pointIndex == road.Points.Count - 1 ? road.End
            : null;
        if (junction is null) return;

        foreach (var other in junction.Roads)
        {
            if (other == road || other.Points.Count == 0) continue;

            if (other.Start == junction) other.Points[0] = to;
            if (other.End == junction) other.Points[^1] = to;
            other.Changed = true;
        }
    }

    /// <summary>
    /// Finalises a point move by re-measuring the road (and every road sharing an endpoint junction if <paramref name="pointIndex"/> is an end).
    /// </summary>
    public void FinishMovePoint(RoadDraftRoad road, int pointIndex)
    {
        RoadDraftJunction? junction = pointIndex == 0 ? road.Start
            : pointIndex == road.Points.Count - 1 ? road.End
            : null;
        if (junction is null)
        {
            Measure(road);
            return;
        }

        foreach (var r in junction.Roads) Measure(r);
    }

    /// <summary>
    /// Inserts a point into <paramref name="road"/> at <paramref name="index"/> and marks it changed.
    /// </summary>
    public static void InsertPoint(RoadDraftRoad road, int index, Vector3 at)
    {
        road.Points.Insert(Math.Clamp(index, 1, Math.Max(1, road.Points.Count - 1)), at);
        road.Changed = true;
        Measure(road);
    }

    /// <summary>
    /// Removes an inner point from <paramref name="road"/>; if fewer than 2 points or length &lt;= 1 remain, erases the road. Returns true if the
    /// road was erased.
    /// </summary>
    public bool RemoveInnerPoint(RoadDraftRoad road, int pointIndex)
    {
        if (pointIndex <= 0 || pointIndex >= road.Points.Count - 1) return false;

        road.Points.RemoveAt(pointIndex);
        road.Changed = true;
        if (road.Points.Count < 2 || Measure(road) <= 1)
        {
            EraseRoad(road);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Removes <paramref name="road"/> from the draft and both of its junctions, recording its id in <see cref="DeletedRoadIds"/> when it existed
    /// before this session. Returns its former start and end junctions so the caller can attempt merges.
    /// </summary>
    public (RoadDraftJunction Start, RoadDraftJunction End) EraseRoad(RoadDraftRoad road)
    {
        Roads.Remove(road);
        var start = road.Start;
        var end = road.End;
        start.Roads.Remove(road);
        end.Roads.Remove(road);
        if (start.Roads.Count == 0) Junctions.Remove(start);
        if (end != start && end.Roads.Count == 0) Junctions.Remove(end);

        if (!road.Created && road.Id.Length > 0) DeletedRoadIds.Add(road.Id);
        return (start, end);
    }

    /// <summary>
    /// Merges <paramref name="junction"/> when it connects exactly two distinct roads with equal width and weight, absorbing the second road into
    /// the first and removing the junction. Returns the surviving merged road, or null when no merge applied.
    /// </summary>
    public RoadDraftRoad? TryMergeJunction(RoadDraftJunction junction)
    {
        if (junction.Roads.Count != 2) return null;

        var a = junction.Roads[0];
        var b = junction.Roads[1];
        if (a == b || a.Width != b.Width || a.Weight != b.Weight) return null;

        // Orient a so junction is at a.End, and b so junction is at b.Start.
        if (a.Start == junction)
        {
            a.Points.Reverse();
            (a.Start, a.End) = (a.End, a.Start);
        }

        if (b.End == junction)
        {
            b.Points.Reverse();
            (b.Start, b.End) = (b.End, b.Start);
        }

        // Skip duplicate junction vertex when appending b onto a.
        for (int i = 1; i < b.Points.Count; i++) a.Points.Add(b.Points[i]);

        var newEnd = b.End;
        newEnd.Roads.Remove(b);
        if (!newEnd.Roads.Contains(a)) newEnd.Roads.Add(a);
        a.End = newEnd;
        a.Changed = true;
        Measure(a);

        junction.Roads.Clear();
        Junctions.Remove(junction);
        Roads.Remove(b);
        if (!b.Created && b.Id.Length > 0) DeletedRoadIds.Add(b.Id);
        return a;
    }

    /// <summary>
    /// Attempts to merge every 2-road junction in the draft (used after deleting a selection).
    /// </summary>
    public void MergeAllEligible()
    {
        for (int i = Junctions.Count - 1; i >= 0; i--)
        {
            if (i < Junctions.Count) TryMergeJunction(Junctions[i]);
        }
    }

    /// <summary>
    /// Projects every point of every road touching a loaded zone onto <paramref name="ground"/>; a road whose height changes by more than 1 unit is
    /// marked changed and re-measured. Returns how many roads changed.
    /// </summary>
    public int Project(Func<float, float, float> ground, Func<Vector3, bool> inLoadedZone)
    {
        int changed = 0;
        foreach (var road in Roads)
        {
            bool touches = false;
            foreach (var p in road.Points)
            {
                if (inLoadedZone(p))
                {
                    touches = true;
                    break;
                }
            }

            if (!touches) continue;

            bool moved = false;
            for (int i = 0; i < road.Points.Count; i++)
            {
                var p = road.Points[i];
                if (!inLoadedZone(p)) continue;

                float y = ground(p.X, p.Z);
                if (MathF.Abs(y - p.Y) > 1) moved = true;
                road.Points[i] = new Vector3(p.X, y, p.Z);
            }

            if (!moved) continue;

            road.Changed = true;
            Measure(road);
            changed++;
        }

        return changed;
    }

    /// <summary>
    /// Validates the road network matching the original's <c>FUN_14076fac0</c>: removes consecutive equal points in roads with over 2 points,
    /// erases exact duplicate roads, checks full connectivity from road 0, and checks partial duplicates (4 shared start or end points).
    /// </summary>
    public RoadValidationResult Validate()
    {
        var (badSections, badRoad) = CheckConnectivity();
        int removedPoints = RemoveZeroLengthPoints();
        int erasedDuplicates = EraseExactDuplicates();
        var partial = FindPartialDuplicate();
        return new RoadValidationResult(erasedDuplicates, removedPoints, badSections, badRoad, partial);
    }

    /// <summary>
    /// Flood-fills from road 0 through junctions to detect disconnected sections (matching <c>FUN_14045c830</c>).
    /// </summary>
    (int BadSections, RoadDraftRoad? BadRoad) CheckConnectivity()
    {
        if (Roads.Count <= 1) return (0, null);

        var reached = new HashSet<RoadDraftRoad> { Roads[0] };
        var queue = new Queue<RoadDraftRoad>();
        queue.Enqueue(Roads[0]);
        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            foreach (var next in cur.Start.Roads)
                if (reached.Add(next)) queue.Enqueue(next);
            foreach (var next in cur.End.Roads)
                if (reached.Add(next)) queue.Enqueue(next);
        }

        if (reached.Count == Roads.Count) return (0, null);

        // If fewer than half were reached, road 0 itself is in the smaller bad section; else the first unreached road is.
        if (reached.Count * 2 < Roads.Count) return (reached.Count, Roads[0]);

        var firstUnreached = Roads.First(r => !reached.Contains(r));
        return (Roads.Count - reached.Count, firstUnreached);
    }

    /// <summary>
    /// Removes consecutive equal points in roads of over 2 points; returns how many points were removed.
    /// </summary>
    int RemoveZeroLengthPoints()
    {
        int removed = 0;
        foreach (var road in Roads)
        {
            bool edited = false;
            for (int i = 1; i < road.Points.Count && road.Points.Count > 2; i++)
            {
                if (road.Points[i] != road.Points[i - 1]) continue;

                road.Points.RemoveAt(i);
                i--;
                removed++;
                edited = true;
            }

            if (edited)
            {
                road.Changed = true;
                Measure(road);
            }
        }

        return removed;
    }

    /// <summary>
    /// Erases roads whose full point sequence matches an earlier road (forward or reversed); returns how many were erased.
    /// </summary>
    int EraseExactDuplicates()
    {
        int erased = 0;
        for (int i = 0; i < Roads.Count; i++)
        {
            var a = Roads[i];
            for (int j = Roads.Count - 1; j > i; j--)
            {
                var b = Roads[j];
                if (!SamePoints(a.Points, b.Points)) continue;

                EraseRoad(b);
                erased++;
            }
        }

        return erased;
    }

    /// <summary>
    /// Whether two polylines have identical points in forward or reverse order.
    /// </summary>
    static bool SamePoints(List<Vector3> a, List<Vector3> b)
    {
        if (a.Count != b.Count) return false;

        bool forward = true, reverse = true;
        for (int i = 0; i < a.Count && (forward || reverse); i++)
        {
            if (a[i] != b[i]) forward = false;
            if (a[i] != b[a.Count - 1 - i]) reverse = false;
        }

        return forward || reverse;
    }

    /// <summary>
    /// Finds a road of over 3 points sharing its first 4 or last 4 points with another road of over 3 points.
    /// </summary>
    RoadDraftRoad? FindPartialDuplicate()
    {
        for (int i = 0; i < Roads.Count; i++)
        {
            var a = Roads[i];
            if (a.Points.Count <= 3) continue;

            for (int j = i + 1; j < Roads.Count; j++)
            {
                var b = Roads[j];
                if (b.Points.Count <= 3) continue;

                if (FirstFourMatch(a.Points, b.Points) || LastFourMatch(a.Points, b.Points)) return b;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether the first 4 points of <paramref name="a"/> and <paramref name="b"/> are equal.
    /// </summary>
    static bool FirstFourMatch(List<Vector3> a, List<Vector3> b)
    {
        for (int k = 0; k < 4; k++)
            if (a[k] != b[k]) return false;
        return true;
    }

    /// <summary>
    /// Whether the last 4 points of <paramref name="a"/> and <paramref name="b"/> are equal.
    /// </summary>
    static bool LastFourMatch(List<Vector3> a, List<Vector3> b)
    {
        for (int k = 1; k <= 4; k++)
            if (a[^k] != b[^k]) return false;
        return true;
    }

    /// <summary>
    /// Converts all live roads (2+ points, length &gt; 0) to <see cref="RoadPath"/> for <c>RoadNetwork</c>.
    /// </summary>
    public List<RoadPath> ToRoadPaths()
    {
        var result = new List<RoadPath>(Roads.Count);
        foreach (var r in Roads)
        {
            if (r.Points.Count < 2 || r.Length <= 0) continue;

            result.Add(new RoadPath(r.Id, r.Width, r.Start.Number, r.End.Number, r.Length, [.. r.Points]));
        }

        return result;
    }

    #endregion

    #region Foliage removal discs

    /// <summary>
    /// First active disc containing <paramref name="at"/> in X/Z; null when none contains it.
    /// </summary>
    public RoadDraftDisc? PickDisc(Vector3 at)
    {
        foreach (var d in Discs)
        {
            if (d.Radius <= 0) continue;

            float dx = at.X - d.Position.X, dz = at.Z - d.Position.Z;
            if (dx * dx + dz * dz < d.Radius * d.Radius) return d;
        }

        return null;
    }

    /// <summary>
    /// Creates a foliage removal disc of radius 1 at <paramref name="at"/>, reusing the first deleted slot (radius 0) when available.
    /// </summary>
    public RoadDraftDisc CreateDisc(Vector3 at)
    {
        foreach (var existing in Discs)
        {
            if (existing.Radius > 0) continue;

            existing.Position = at;
            existing.Radius = 1;
            existing.Changed = true;
            return existing;
        }

        var disc = new RoadDraftDisc(Discs.Count, at, 1) { Changed = true };
        Discs.Add(disc);
        return disc;
    }

    /// <summary>
    /// Deletes <paramref name="disc"/> by setting its radius to 0 and marking it changed.
    /// </summary>
    public static void DeleteDisc(RoadDraftDisc disc)
    {
        disc.Radius = 0;
        disc.Changed = true;
    }

    #endregion
}
