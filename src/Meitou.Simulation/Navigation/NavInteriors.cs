using System.Numerics;
using System.Runtime.InteropServices;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// Building interiors: each building with an interior mask is built as its own small mesh (<see cref="ZoneGeometryGatherer.GatherInterior"/>) and put
/// into the zone's mesh as extra polygons, joined to the exterior along the door polygons (docs/game/pathfinding.md, "Interiors"). To the queries an
/// interior is part of the zone: the door is an ordinary link.
/// </summary>
internal static class NavInteriors
{
    /// <summary>
    /// How close (units) two door edges have to be to be joined, and how far apart in height (engine choices).
    /// </summary>
    public const float JoinDistance = 6, JoinHeight = 12;

    /// <summary>
    /// How far (units) round a door's polygons its approach reaches when the earlier joins link none of the door polygons its interior kept
    /// (engine choice: a flight of steps).
    /// </summary>
    public const float ApproachReach = 32;

    /// <summary>
    /// How close (units) a doorless interior's open edges and the exterior's have to be to be joined: both are cut on the hull's line, a cell or so
    /// apart (engine choice).
    /// </summary>
    public const float HullJoinDistance = 2.5f;

    /// <summary>
    /// The same for a ruin (a destroyed interior): the original stitches edges up to 2 apart (FUN_1403c5830, maxSeparation 0.2 Havok), both cut
    /// exactly on the hull; ours come out off that line by up to a cell and the contour error (1.3 cells) each (engine choice;
    /// docs/game/pathfinding.md "Destroyed interiors").
    /// </summary>
    public const float RuinHullJoinDistance = 5f;

    /// <summary>
    /// The zone's exterior mesh with the interior meshes appended and joined; both kept and pruned polygons are carried over. A doorless interior (an
    /// intact building without doors, or a ruin) is joined along its hull instead of at its doors, a ruin within <see cref="RuinHullJoinDistance"/>;
    /// a building with doors also joins any walkable interior component unreachable from its door polygons along the hull.
    /// </summary>
    public static ZoneNavMesh Combine(ZoneNavMesh exterior, IReadOnlyList<InteriorMesh> interiors, Action<string>? log = null)
    {
        if (interiors.Count == 0) return exterior;

        var vertices = new List<Vector3>(exterior.Vertices);
        var polygons = new List<int[]>(exterior.Polygons);
        var neighbours = new List<int[]>(exterior.Neighbours);
        var areas = new List<byte>(exterior.Areas);
        var kept = new List<bool>(exterior.Kept);
        var links = new List<List<int>?>();
        for (int p = 0; p < exterior.PolygonCount; p++)
            links.Add(exterior.LinksOf(p).Length > 0 ? [.. exterior.LinksOf(p).ToArray()] : null);

        var doorIds = new List<string>(exterior.DoorIds ?? []);
        var doorOf = new List<int>(exterior.DoorOf ?? Enumerable.Repeat(-1, exterior.PolygonCount));
        var buildingIds = new List<string>();
        var buildingOf = new List<int>(Enumerable.Repeat(-1, exterior.PolygonCount));

        // The zone keeps its own bounds: cross-zone linking finds the borders by them (an interior's padded box may reach past them).
        var lo = exterior.BoundsMin;
        var hi = exterior.BoundsMax;
        var offsets = new List<int>();

        foreach (var interior in interiors)
        {
            var m = interior.Mesh;
            int building = BuildingIndex(buildingIds, interior.Key);
            int vo = vertices.Count;
            int po = polygons.Count;
            offsets.Add(po);
            vertices.AddRange(m.Vertices);
            var remap = (m.DoorIds ?? []).Select(id => DoorIndex(doorIds, id)).ToArray();
            for (int p = 0; p < m.PolygonCount; p++)
            {
                polygons.Add(m.Polygons[p].Select(i => i + vo).ToArray());
                neighbours.Add(m.Neighbours[p].Select(n => n >= 0 ? n + po : -1).ToArray());
                areas.Add(m.Areas[p]);
                kept.Add(m.Kept[p]);
                links.Add(ShiftedLinks(m.LinksOf(p), po));
                doorOf.Add(m.DoorOf is { } d && d[p] >= 0 ? remap[d[p]] : -1);
                buildingOf.Add(building);
            }
        }

        int exteriorCount = exterior.PolygonCount;
        var uncarried = new HashSet<long>();
        for (int k = 0; k < interiors.Count; k++)
        {
            float hullDistance = interiors[k].Ruin ? RuinHullJoinDistance : HullJoinDistance;
            Join(vertices, polygons, neighbours, areas, kept, links, doorOf, doorIds, exteriorCount, offsets[k], interiors[k].Mesh.PolygonCount,
                interiors[k].Doorless, interiors[k].Key ?? $"interior {k}", log, hullDistance, uncarried, interiors[k].DoorSides);
        }

        InteriorSeamWeld.Weld(vertices, polygons, links, exteriorCount, exterior.Vertices.Length, lo, hi);
        CarryKeep(new KeptSet(vertices, polygons, neighbours, links, areas, kept, exteriorCount, exterior.FloorRows, uncarried));

        var heights = new List<HeightGrid?>();
        foreach (var m in interiors.Select(i => i.Mesh).Prepend(exterior))
        {
            for (int p = 0; p < m.PolygonCount; p++)
                heights.Add(m.Heights?[p]);
        }

        return new ZoneNavMesh
        {
            ZoneX = exterior.ZoneX,
            ZoneZ = exterior.ZoneZ,
            Vertices = [.. vertices],
            Polygons = [.. polygons],
            Neighbours = [.. neighbours],
            Areas = [.. areas],
            Links = links.Select(l => l is { Count: > 0 } ? l.ToArray() : null).ToArray(),
            Kept = [.. kept],
            BoundsMin = lo,
            BoundsMax = hi,
            DoorIds = doorIds.Count > 0 ? [.. doorIds] : null,
            DoorOf = doorIds.Count > 0 ? [.. doorOf] : null,
            GateSides = exterior.GateSides,
            BuildingIds = buildingIds.Count > 0 ? [.. buildingIds] : null,
            BuildingOf = buildingIds.Count > 0 ? [.. buildingOf] : null,
            CodePoints = exterior.CodePoints,
            PortalWidths = exterior.PortalWidths,
            FloorRows = exterior.FloorRows,
            Surfaces = new NavSurfaces([.. (exterior.Surfaces?.Corners ?? []).Concat(interiors.SelectMany(i => i.Mesh.Surfaces?.Corners ?? []))]),
            Terrain = exterior.Terrain,
            Heights = ZoneNavMesh.HeightsOf(heights),
            InteriorStart = exteriorCount,
        };
    }

    /// <summary>
    /// The index of building <paramref name="key"/> in <paramref name="buildingIds"/>, added at the end when it is new; −1 for an interior without a
    /// building key.
    /// </summary>
    static int BuildingIndex(List<string> buildingIds, string? key)
    {
        if (key is null) return -1;

        int i = buildingIds.IndexOf(key);
        if (i >= 0) return i;

        buildingIds.Add(key);
        return buildingIds.Count - 1;
    }

    /// <summary>
    /// The index of door <paramref name="id"/> in <paramref name="doorIds"/>, added at the end when it is new.
    /// </summary>
    static int DoorIndex(List<string> doorIds, string id)
    {
        int i = doorIds.IndexOf(id);
        if (i < 0)
        {
            i = doorIds.Count;
            doorIds.Add(id);
        }

        return i;
    }

    /// <summary>
    /// An interior's links (pairs of edge and polygon) with its polygon numbers moved by <paramref name="po"/>; null when it has none.
    /// </summary>
    static List<int>? ShiftedLinks(ReadOnlySpan<int> l, int po)
    {
        if (l.Length == 0) return null;

        var list = new List<int>();
        for (int i = 0; i < l.Length; i += 2)
        {
            list.Add(l[i]);
            list.Add(l[i + 1] + po);
        }

        return list;
    }

    /// <summary>
    /// An interior is joined whatever its own pruning kept (it may have no seed: an Ancient Lab or Ash Dome without doors or nodes), to exterior
    /// polygons the exterior's pruning kept (a doorless one also to ground it had not kept, and a door whose exterior polygons are all pruned to
    /// those: links CarryKeep does not cross), and the regions
    /// joined to a kept polygon are kept too (engine choice; the original connects these interiors, docs/game/pathfinding.md "Door joins").
    /// Between exterior polygons it stops at edges the seed flood does not pass (<see cref="SeedPruner.MinPortalWidth"/>).
    /// </summary>
    static void CarryKeep(KeptSet m)
    {
        var queue = new Queue<int>();
        for (int p = 0; p < m.Kept.Count; p++)
        {
            if (m.Kept[p]) queue.Enqueue(p);
        }

        while (queue.Count > 0)
        {
            int p = queue.Dequeue();
            var nb = m.Neighbours[p];
            for (int k = 0; k < nb.Length; k++)
            {
                if (!NarrowExteriorEdge(m, p, k)) Keep(nb[k]);
            }

            if (m.Links[p] is { } l)
            {
                for (int i = 1; i < l.Count; i += 2)
                {
                    if (!m.Uncarried.Contains(LinkKey(p, l[i]))) Keep(l[i]);
                }
            }
        }

        void Keep(int n)
        {
            if (n < 0 || m.Kept[n] || m.Areas[n] == NavArea.Null) return;

            m.Kept[n] = true;
            queue.Enqueue(n);
        }
    }

    /// <summary>
    /// Whether exterior polygon <paramref name="p"/>'s edge <paramref name="k"/> is narrower than a portal (an exterior polygon's neighbours
    /// are exterior) and no part of an opening on a building's floor.
    /// </summary>
    static bool NarrowExteriorEdge(KeptSet m, int p, int k) =>
        p < m.ExteriorCount && SeedPruner.Narrow(m.Vertices, m.Polygons, m.Neighbours, p, k) && m.FloorRows?.Contains((p, k)) != true;

    /// <summary>
    /// The polygons of <paramref name="polys"/> that the pruning cut off beside kept ground: not kept, with a kept neighbour (behind a narrow edge).
    /// </summary>
    static List<int> CutOff(IEnumerable<int> polys, List<bool> kept, List<int[]> neighbours) =>
        [.. polys.Where(p => !kept[p] && neighbours[p].Any(n => n >= 0 && kept[n]))];

    /// <summary>
    /// Links the door polygons of one interior (polygons [first, first + count)) to the exterior's door polygons of the same door, or a doorless one
    /// (and any separate doorless component of a doored interior) along its hull.
    /// </summary>
    static void Join(
        List<Vector3> v,
        List<int[]> polygons,
        List<int[]> neighbours,
        List<byte> areas,
        List<bool> kept,
        List<List<int>?> links,
        List<int> doorOf,
        List<string> doorIds,
        int exteriorCount,
        int first,
        int count,
        bool doorless,
        string name,
        Action<string>? log,
        float hullDistance,
        HashSet<long> uncarried,
        IReadOnlyDictionary<string, DoorSide>? doorSides)
    {
        var passages = new DoorPassages(v, polygons, neighbours, links, areas, doorOf, doorIds, first, count, doorSides);
        var join = new InteriorJoin(v, polygons, neighbours, areas, kept, links, exteriorCount, first, log, uncarried, passages);
        for (int door = 0; door < doorIds.Count; door++)
        {
            var inside = Enumerable.Range(first, count).Where(p => areas[p] == NavArea.Door && doorOf[p] == door).ToList();
            if (inside.Count == 0) continue;

            var ofDoor = Enumerable.Range(0, exteriorCount).Where(p => areas[p] == NavArea.Door && doorOf[p] == door).ToList();
            var outside = ofDoor.Where(p => kept[p]).ToList();
            var pruned = ofDoor.Where(p => !kept[p]).ToList();
            var cutOff = CutOff(pruned, kept, neighbours);
            join.JoinDoor(inside, outside, cutOff, pruned, doorIds[door]);
        }

        // A doorless interior (an open doorway): the hull cuts the exterior and the interior along the same line, so their edges meet there.
        // A building with doors can also hold a separate doorless room or open porch lobe inside its trigger hull: any walkable interior polygons
        // unreachable from its door polygons are joined along the hull over edges at least a portal wide (SeedPruner.MinPortalWidth), without
        // touching the doored rooms or narrow pockets behind furniture.
        if (doorless)
        {
            var inside = Enumerable.Range(first, count).Where(p => areas[p] != NavArea.Null).ToList();
            join.JoinHull(inside, $"{name} (doorless hull edge)", hullDistance);
        }
        else if (DoorlessParts(neighbours, links, areas, first, count) is { Count: > 0 } isolated)
            join.JoinHull(isolated, $"{name} (doorless hull edge)", hullDistance, minOverlap: SeedPruner.MinPortalWidth);
    }

    /// <summary>
    /// The walkable polygons in [<paramref name="first"/>, <paramref name="first"/> + <paramref name="count"/>) that cannot be reached within the
    /// interior from any of its door polygons: separate doorless rooms or open porch lobes of a building that also has doors. Returns empty when the
    /// interior has no door polygons, leaving a building whose doors failed to paint untouched.
    /// </summary>
    static List<int> DoorlessParts(List<int[]> neighbours, List<List<int>?> links, List<byte> areas, int first, int count)
    {
        int end = first + count;
        var reached = new bool[count];
        var queue = new Queue<int>();
        for (int p = first; p < end; p++)
        {
            if (areas[p] != NavArea.Door) continue;

            reached[p - first] = true;
            queue.Enqueue(p);
        }

        if (queue.Count == 0) return [];

        while (queue.Count > 0)
        {
            int p = queue.Dequeue();
            foreach (int n in neighbours[p]) Visit(n);

            if (links[p] is { } l)
            {
                for (int i = 1; i < l.Count; i += 2) Visit(l[i]);
            }
        }

        var isolated = new List<int>();
        for (int p = first; p < end; p++)
        {
            if (areas[p] != NavArea.Null && !reached[p - first]) isolated.Add(p);
        }

        return isolated;

        void Visit(int n)
        {
            if (n < first || n >= end || areas[n] == NavArea.Null || reached[n - first]) return;
            reached[n - first] = true;
            queue.Enqueue(n);
        }
    }

    /// <summary>
    /// Two edges that run along each other: their midpoints and both ends within <paramref name="distance"/> in plan and <see cref="JoinHeight"/> in
    /// height, overlapping by more than 0.5 and by at least <paramref name="minOverlap"/>; <paramref name="overlap"/> is how far they overlap.
    /// </summary>
    static bool Facing(Vector3 a0, Vector3 a1, Vector3 b0, Vector3 b1, float distance, float minOverlap, out float overlap)
    {
        overlap = 0;
        var ma = (a0 + a1) * 0.5f;
        var mb = (b0 + b1) * 0.5f;
        if (MathF.Abs(ma.Y - mb.Y) > JoinHeight) return false;

        var d = new Vector2(a1.X - a0.X, a1.Z - a0.Z);
        float len = d.Length();
        if (len < 1e-4f) return false;

        d /= len;
        float Along(Vector3 p) => (p.X - a0.X) * d.X + (p.Z - a0.Z) * d.Y;
        float Off(Vector3 p) => MathF.Abs((p.X - a0.X) * d.Y - (p.Z - a0.Z) * d.X);
        if (Off(b0) > distance || Off(b1) > distance) return false;

        float lo = Math.Min(Along(b0), Along(b1));
        float hi = Math.Max(Along(b0), Along(b1));
        overlap = Math.Min(hi, len) - Math.Max(lo, 0);
        return overlap > 0.5f && overlap >= minOverlap;
    }

    /// <summary>
    /// The key of the link from polygon <paramref name="from"/> to polygon <paramref name="to"/> in <see cref="KeptSet.Uncarried"/>.
    /// </summary>
    static long LinkKey(int from, int to) => ((long)from << 32) | (uint)to;

    /// <summary>
    /// The combined mesh's lists <see cref="CarryKeep"/> reads; polygons from <paramref name="ExteriorCount"/> on are the interiors'.
    /// <paramref name="Uncarried"/>: the links (<see cref="LinkKey"/>) to exterior polygons the pruning had not kept that a doorless interior or
    /// lobe or the passage before a door made along the hull, or a door made to its own pruned exterior polygons; CarryKeep does not cross them.
    /// </summary>
    readonly record struct KeptSet(
        List<Vector3> Vertices,
        List<int[]> Polygons,
        List<int[]> Neighbours,
        List<List<int>?> Links,
        List<byte> Areas,
        List<bool> Kept,
        int ExteriorCount,
        HashSet<(int Polygon, int Edge)>? FloorRows,
        HashSet<long> Uncarried);

    /// <summary>
    /// The joining of one interior (polygons from <paramref name="first"/> on) to the exterior's first <paramref name="exteriorCount"/> polygons of
    /// the combined mesh: the open edges of both sides that face each other get links.
    /// </summary>
    sealed class InteriorJoin(
        List<Vector3> v,
        List<int[]> polygons,
        List<int[]> neighbours,
        List<byte> areas,
        List<bool> kept,
        List<List<int>?> links,
        int exteriorCount,
        int first,
        Action<string>? log,
        HashSet<long> uncarried,
        DoorPassages passages)
    {
        /// <summary>
        /// Links the interior's polygons of one door to the exterior: to the exterior's polygons of the same door, else to those the pruning cut
        /// off (<paramref name="cutOff"/>: not kept, beside a kept polygon), else along the hull's edge round the doorway (and to the ground cut off
        /// beside the kept ground there when the kept ground meets it under a portal's width), else from the door's approach, else, when the zone
        /// keeps none of them, to the door's pruned exterior polygons (<paramref name="pruned"/>, <see cref="JoinFromNextZone"/>), else from the
        /// passage before the door (<see cref="JoinPassage"/>). A step but the last ends the search only when it links one of the door's polygons
        /// the interior's own pruning kept (<see cref="KeptOrAll"/>).
        /// </summary>
        public void JoinDoor(List<int> inside, List<int> outside, List<int> cutOff, List<int> pruned, string doorId)
        {
            // An edge that faces several polygons links to all of them, so which edges are open is decided before any link is added.
            var openInside = inside.SelectMany(p => Enumerable.Range(0, polygons[p].Length).Where(e => Free(p, e)).Select(e => (p, e))).ToList();

            // An obstacle across the doorway can cut a piece of the door's polygons off the rest of the interior: that piece is pruned and can face
            // the ground while the kept door polygons face only the obstacle's cut, so a link from it alone leaves the rooms sealed and the later
            // steps must still run (Observed: Heft's Outpost s-IV 47.16:243-Newwworld-INGAME with Universal Wasteland Expansion, which gives the
            // banners' supports a collision box: the banners hang flat on the wall beside the door, and one support's box reaches into the outer
            // half of the doorway). Its links are still made, as before.
            var counted = KeptOrAll(inside);
            int linksBefore = LinkCount(inside);

            // The kept exterior door polygons end the search only where they meet the doorway over a portal's width in all: when the rest of the
            // door's exterior polygons are pruned behind narrow edges, the kept one can be a sliver beside the doorway (Observed: a player's flat
            // Storm House whose doorway strip a tile seam split into pieces 8 and 6 wide, each meeting the street under a portal, while the
            // kept door triangle beside them met the doorway over 0.7). Those links are still made.
            if (Link(openInside, OpenEdges(outside), doorId, out float width, counted) > 0 && width >= SeedPruner.MinPortalWidth) return;

            // A landing whose edge along the doorway is split into pieces shorter than a portal: the seed flood stops there, so the door's own
            // exterior polygons are pruned and the kept landing's edges toward them are not open (Observed: the Waystation's L-House
            // 38.29:3-rebirth-INGAME, a 14.4 doorway met by edges of 8.9 and 5.7). Joined, the carry keeps them.
            int behind = Link(openInside, OpenEdges(cutOff), $"{doorId} (door behind a narrow edge)", out float behindWidth, counted);

            // A door leaf set back inside the interior hull paints nothing outside it (the exterior is carved to the hull): the doorway's interior
            // polygons meet the exterior's ground along the hull's edge (Observed: the L-House 13-rebirth-INGAME, zone 18.35). Also after a join
            // behind a narrow edge: the door's cut-off exterior polygons can be a sliver past which the doorway's edge meets the ground itself
            // (Observed, issue #998: a player's Storm House tilted on a slope, whose 14-long doorway edge met a door triangle under 3 wide).
            var (lo, hi) = Bounds(inside);
            lo -= new Vector2(JoinDistance);
            hi += new Vector2(JoinDistance);
            var near = Near(lo, hi);
            var doorway = Doorway(inside, openInside, lo, hi);
            int edge = Link(doorway, OpenEdges(near), $"{doorId} (doorway edge)", out float edgeWidth, counted);
            float cutWidth = 0;

            // The kept ground can meet that edge under a portal's width while the rest of the ground outside it is cut off from it by narrow
            // edges, the same split as a landing behind a narrow edge: so the ground in the box cut off beside the kept ground is joined too, and
            // the carry keeps it (Observed, issue #2884: the L-House 13-rebirth-INGAME, zone 18.35, whose outside ground at its 16.6-long doorway
            // edge was cut into a kept piece meeting it over 7.2 and two pieces behind edges of 8.2 and 4.5).
            if (edge > 0 && edgeWidth < SeedPruner.MinPortalWidth)
            {
                var cutBeside = CutOff(Near(lo, hi, keptOnly: false).Where(q => areas[q] != NavArea.Door), kept, neighbours);
                edge += Link(doorway, OpenEdges(cutBeside), $"{doorId} (doorway edge behind a narrow edge)", out cutWidth, counted);
            }

            if (edge + behind > 0)
            {
                // Met under a portal's width by all its links together, the doorway lets nobody through: the open end of a passage before it is
                // joined too (Observed, #4004: the Small House 16.29:27244-UnknownRegionsAdventures-INGAME, whose door meets only the strip outside
                // its side wall).
                if (width + behindWidth + edgeWidth + cutWidth < SeedPruner.MinPortalWidth) JoinPassage(inside, doorId);
                return;
            }

            // A raised sill reached by steps that cross the hull: the steps' upper part is the interior's (joined to the door polygons), the lower
            // part the exterior's, and the two meet on the hull's edge below the door (Observed: 29- and 27-rebirth-INGAME, zone 18.35). So the
            // interior polygons connected to the door within the approach box are joined too.
            lo -= new Vector2(ApproachReach);
            hi += new Vector2(ApproachReach);
            var approach = Approach(inside, lo, hi);
            var openApproach = approach.SelectMany(p => Enumerable.Range(0, polygons[p].Length).Where(e => Free(p, e)).Select(e => (p, e))).ToList();
            near = Near(lo, hi);

            // A door whose earlier steps linked only door polygons its interior's pruning cut off reaches this step for that reason alone: its
            // approach joins only over an overlap of at least a portal (SeedPruner.MinPortalWidth), as wide as the seed flood passes, so the side of
            // a stair no walker fits past does not make the rooms look reachable (Observed: the Storm House 39.7:518-Minor Factions Expansion-INGAME
            // with Universal Wasteland Expansion, whose stair top met the street over 1.4). A door no earlier step linked joins as before.
            int prunedLinks = LinkCount(inside) - linksBefore;
            float minOverlap = prunedLinks > 0 ? SeedPruner.MinPortalWidth : 0;
            if (Link(openApproach, OpenEdges(near), $"{doorId} (approach)", minOverlap: minOverlap) > 0) return;
            if (outside.Count == 0 && JoinFromNextZone(openInside, pruned, doorId, counted, minOverlap) > 0) return;
            if (JoinPassage(inside, doorId) > 0) return;

            string joined = prunedLinks > 0 ? $"joins only door polygons its interior's pruning cut off ({prunedLinks / 2} links)" : "joins nothing";
            log?.Invoke($"    door {doorId} {joined}: {inside.Count} interior door polygons ({openInside.Count} open edges), " +
                $"{outside.Count} exterior door polygons, {near.Count} kept exterior polygons in the approach box");
        }

        /// <summary>
        /// Links the door's interior edges to its exterior door polygons that the zone's own seeds prune (<paramref name="pruned"/>), for a door whose
        /// outside the zone keeps none of: its approach can be kept only from the next zone (<see cref="ZoneKeptClosure"/>), as a porch whose foot
        /// crosses the zone border. The closure spreads from its seeds over links, so once it keeps the porch it reaches the rooms; the build's carry
        /// does not cross the link (uncarried), so the outside is kept only by the closure's own seeds. Over at least <paramref name="minOverlap"/>,
        /// as the approach step. Returns the links counted as <see cref="Link(List{ValueTuple{int, int}}, List{ValueTuple{int, int}}, string,
        /// HashSet{int}?, float, float, HashSet{long}?)"/> does.
        /// </summary>
        int JoinFromNextZone(List<(int, int)> openInside, List<int> pruned, string doorId, HashSet<int> counted, float minOverlap) =>
            Link(openInside, OpenEdges(pruned), $"{doorId} (door kept from the next zone)", counted, minOverlap: minOverlap, uncarried: uncarried);

        /// <summary>
        /// Links the passage before the door (<see cref="DoorPassages.Before"/>) to the exterior along the hull, however far from the door: a door
        /// deep inside its hull, behind a passage whose open end lies on the hull's edge (Observed, issue #4004: Project Kathun's Small House Style
        /// I, its door 70 in from the hull). The original's stitch joins an interior wherever its edges meet the exterior's, doors or not
        /// (docs/game/pathfinding.md "Stitch"); here only on the door's outer side, so that no join leads round a shut door (engine choice). Within
        /// <see cref="HullJoinDistance"/> and over a portal's width, as a doorless part. Returns the links made.
        /// </summary>
        int JoinPassage(List<int> inside, string doorId) =>
            JoinHull(passages.Before(inside), $"{doorId} (hull edge before the door)", HullJoinDistance, SeedPruner.MinPortalWidth);

        /// <summary>
        /// Links the walkable <paramref name="inside"/> polygons of a doorless interior, a doorless lobe or the passage before a door to the exterior
        /// along the hull, within <paramref name="hullDistance"/> and overlapping by at least <paramref name="minOverlap"/>; <paramref name="kind"/>
        /// names the join in the log. Returns the links made.
        /// </summary>
        public int JoinHull(List<int> inside, string kind, float hullDistance, float minOverlap = 0)
        {
            if (inside.Count == 0) return 0;

            var (lo, hi) = Bounds(inside);
            lo -= new Vector2(JoinDistance);
            hi += new Vector2(JoinDistance);

            // Every walkable exterior polygon but another building's door, kept or not: a doorless interior has no exterior seed of its own, so
            // where the zone's own seeds keep none of the ground round it (the street kept only by the closure from the next zone, a ruin in Venge,
            // #1474) a kept-only search finds nothing and the interior stays sealed. The original stitches a ruin to the tile's exterior whatever
            // its pruning (docs/game/pathfinding.md "Ruin joins"). A link to ground not kept does not keep it (CarryKeep): the street's own seeds
            // or the closure decide, so ground only the interior touches stays pruned.
            var near = Near(lo, hi, keptOnly: false).Where(q => kept[q] || areas[q] != NavArea.Door).ToList();
            var openInside = inside.SelectMany(p => Enumerable.Range(0, polygons[p].Length).Where(e => Free(p, e)).Select(e => (p, e))).ToList();
            return Link(openInside, OpenEdges(near), kind, distance: hullDistance, minOverlap: minOverlap, uncarried: uncarried);
        }

        /// <summary>
        /// The doorway's open edges: the door polygons' (<paramref name="openInside"/>) and those of the strip outside them, the interior polygons
        /// that lie wholly in the doorway's box [<paramref name="lo"/>, <paramref name="hi"/>] and border only door polygons and each other (so no
        /// floor past the door joins the exterior around it). A door painter that stops short of the hull leaves such a strip of ground between the
        /// door polygons and the exterior, which only it faces (Observed, issue #1685: the Shinobi Thieves' Watchtower 13.23:973-zone13.23-INGAME
        /// in Mongrel, whose door polygons met the step over 2.2 and 5.1 beside a 13-long strip).
        /// </summary>
        List<(int, int)> Doorway(List<int> inside, List<(int, int)> openInside, Vector2 lo, Vector2 hi)
        {
            var door = inside.ToHashSet();
            var strip = Approach(inside, lo, hi).Except(door).ToHashSet();
            while (strip.RemoveWhere(p => neighbours[p].Any(n => n >= 0 && !door.Contains(n) && !strip.Contains(n))) > 0) { }

            return [.. openInside, .. OpenEdges(strip)];
        }

        /// <summary>
        /// The door polygons <paramref name="door"/> that the interior's own seed pruning kept, or all of them when it kept none of them (for example
        /// an interior no seed reaches, such as an Ancient Lab, which is joined through any of its door polygons).
        /// </summary>
        HashSet<int> KeptOrAll(List<int> door)
        {
            var keptOnes = door.Where(p => kept[p]).ToHashSet();
            return keptOnes.Count > 0 ? keptOnes : [.. door];
        }

        /// <summary>
        /// The link entries (two per link: edge and polygon) that <paramref name="polys"/> carry.
        /// </summary>
        int LinkCount(List<int> polys) => polys.Sum(p => links[p]?.Count ?? 0);

        /// <summary>
        /// Whether polygon <paramref name="p"/>'s edge <paramref name="e"/> has neither a neighbour nor a link.
        /// </summary>
        bool Free(int p, int e) => neighbours[p][e] < 0 && !NavGeometry.HasLink(CollectionsMarshal.AsSpan(links[p]), e);

        /// <summary>
        /// The plan bounds of the vertices of <paramref name="polys"/>.
        /// </summary>
        (Vector2 Lo, Vector2 Hi) Bounds(List<int> polys)
        {
            var lo = new Vector2(float.MaxValue);
            var hi = new Vector2(float.MinValue);
            foreach (int p in polys) IncludePolygon(p, ref lo, ref hi);

            return (lo, hi);
        }

        /// <summary>
        /// Extends a plan box to include the vertices of polygon <paramref name="p"/>.
        /// </summary>
        void IncludePolygon(int p, ref Vector2 lo, ref Vector2 hi)
        {
            foreach (int i in polygons[p])
            {
                var vertex = v[i];
                var point = new Vector2(vertex.X, vertex.Z);
                lo = Vector2.Min(lo, point);
                hi = Vector2.Max(hi, point);
            }
        }

        /// <summary>
        /// Walkable exterior polygons whose plan bounds overlap the search box. A long landing edge can span a doorway with both ends outside
        /// the box. <see cref="Facing"/> checks the edges themselves before a link is made.
        /// </summary>
        List<int> Near(Vector2 lo, Vector2 hi, bool keptOnly = true)
        {
            var near = new List<int>();
            for (int q = 0; q < exteriorCount; q++)
            {
                if (areas[q] == NavArea.Null || keptOnly && !kept[q]) continue;

                var min = new Vector2(float.MaxValue);
                var max = new Vector2(float.MinValue);
                IncludePolygon(q, ref min, ref max);
                if (min.X <= hi.X && max.X >= lo.X && min.Y <= hi.Y && max.Y >= lo.Y) near.Add(q);
            }

            return near;
        }

        /// <summary>
        /// The door's polygons and the polygons connected to them that lie wholly within the plan box [<paramref name="lo"/>, <paramref name="hi"/>].
        /// </summary>
        HashSet<int> Approach(List<int> inside, Vector2 lo, Vector2 hi)
        {
            bool InBox(int p) => polygons[p].All(i => InPlan(v[i], lo, hi));
            var approach = new HashSet<int>(inside);
            var queue = new Queue<int>(inside);
            while (queue.Count > 0)
            {
                foreach (int n in neighbours[queue.Dequeue()])
                {
                    if (n >= 0 && areas[n] != NavArea.Null && InBox(n) && approach.Add(n)) queue.Enqueue(n);
                }
            }

            return approach;
        }

        /// <summary>
        /// Whether <paramref name="p"/> lies in the plan box [<paramref name="lo"/>, <paramref name="hi"/>].
        /// </summary>
        static bool InPlan(Vector3 p, Vector2 lo, Vector2 hi) => p.X >= lo.X && p.X <= hi.X && p.Z >= lo.Y && p.Z <= hi.Y;

        /// <summary>
        /// The free edges of <paramref name="outside"/>'s polygons.
        /// </summary>
        List<(int, int)> OpenEdges(IEnumerable<int> outside) =>
            [.. outside.SelectMany(q => Enumerable.Range(0, polygons[q].Length).Where(f => Free(q, f)).Select(f => (q, f)))];

        /// <summary>
        /// Links every pair of an inside and an outside edge that face each other within <paramref name="distance"/>, overlapping by at least
        /// <paramref name="minOverlap"/>; returns the links made from the inside polygons in <paramref name="counted"/> (all of them when it is
        /// null).
        /// </summary>
        int Link(List<(int, int)> openInside, List<(int, int)> openOutside, string kind, HashSet<int>? counted = null, float distance = JoinDistance,
            float minOverlap = 0, HashSet<long>? uncarried = null) =>
            Link(openInside, openOutside, kind, out _, counted, distance, minOverlap, uncarried);

        /// <summary>
        /// <see cref="Link(List{ValueTuple{int, int}}, List{ValueTuple{int, int}}, string, HashSet{int}?, float, float, HashSet{long}?)"/>, with
        /// <paramref name="width"/> the summed overlap of the links it counts.
        /// </summary>
        int Link(List<(int, int)> openInside, List<(int, int)> openOutside, string kind, out float width, HashSet<int>? counted = null,
            float distance = JoinDistance, float minOverlap = 0, HashSet<long>? uncarried = null)
        {
            int joined = 0;
            width = 0;
            foreach (var (p, e) in openInside)
            {
                foreach (var (q, f) in openOutside)
                {
                    var a0 = v[polygons[p][e]];
                    var a1 = v[polygons[p][(e + 1) % polygons[p].Length]];
                    var b0 = v[polygons[q][f]];
                    var b1 = v[polygons[q][(f + 1) % polygons[q].Length]];
                    if (!Facing(a0, a1, b0, b1, distance, minOverlap, out float overlap)) continue;

                    log?.Invoke($"    door join {kind}: interior polygon {p - first} edge {e} to exterior {q} edge {f}");
                    (links[p] ??= []).AddRange([e, q]);
                    (links[q] ??= []).AddRange([f, p]);
                    if (uncarried is not null && !kept[q]) uncarried.Add(LinkKey(p, q));
                    if (counted is not null && !counted.Contains(p)) continue;

                    joined++;
                    width += overlap;
                }
            }

            return joined;
        }
    }
}

/// <summary>
/// One built interior for <see cref="NavInteriors.Combine"/>: its mesh, its building's placement key (labels the join log and names it in the tool),
/// whether the whole interior is joined along its hull (an intact building without doors, or a ruin; a doored building still hull-joins any separate
/// doorless component), whether it is a ruin (joined within <see cref="NavInteriors.RuinHullJoinDistance"/>) and which way each of its doors leads
/// (<see cref="ZoneGeometry.DoorSides"/>).
/// </summary>
internal sealed record InteriorMesh(
    ZoneNavMesh Mesh,
    string? Key = null,
    bool Doorless = false,
    bool Ruin = false,
    IReadOnlyDictionary<string, DoorSide>? DoorSides = null);
