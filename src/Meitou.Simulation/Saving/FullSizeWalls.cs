using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Construction;
using Meitou.Simulation.Construction;

namespace Meitou.Simulation.Saving;

/// <summary>
/// Tier V defensive walls and gates built before v0.54.0 stand 300 apart, as long as they were at scale 1. At the smaller scale tier V has since,
/// each would leave a gap to the next (#4113). They load as the full-size copy of their record (<see cref="StockBuildings.FullSizeOf"/>), and are
/// saved under the game's own record with <see cref="SizeKey"/>, so the save still loads in the original. A save without the key is told by its
/// joints (<see cref="Restore"/>). <b>Engine</b>.
/// </summary>
static class FullSizeWalls
{
    /// <summary>
    /// Meitou's key on the GAMESTATE_BUILDING of a tier V wall, wall piece or gate: whether it has the full size. Not the original's.
    /// </summary>
    const string SizeKey = "meitou full size";

    #region Save key

    /// <summary>
    /// Writes the size of a site of <paramref name="record"/>, and takes the key off a building of one size.
    /// </summary>
    internal static void Write(FcsRecord state, GameDatabase db, string record)
    {
        string own = StockBuildings.WithoutFullSize(record);
        if (StockBuildings.FullSizeOf(db, own) is null) state.Bools.Remove(SizeKey);
        else state.Bools[SizeKey] = own != record;
    }

    /// <summary>
    /// The record a saved site of <paramref name="record"/> is made of: its full-size copy when its state says so.
    /// </summary>
    internal static GameRecord Saved(GameDatabase db, GameRecord record, FcsRecord state) =>
        state.Bools.GetValueOrDefault(SizeKey) && StockBuildings.FullSizeOf(db, record.StringId) is { } full ? full : record;

    /// <summary>
    /// Whether <paramref name="site"/> has two sizes and its state does not say which.
    /// </summary>
    internal static bool Unsized(GameDatabase db, BuildSite site, FcsRecord state) =>
        !state.Bools.ContainsKey(SizeKey) && StockBuildings.FullSizeOf(db, site.Record) is not null;

    #endregion

    #region Old saves

    /// <summary>
    /// How far off a wall's line, or past its end, another wall's link point still belongs to it: the join distance of wall link points.
    /// </summary>
    static readonly float Slack = MathF.Sqrt(ConstructionSystem.JoinDistanceSquared);

    /// <summary>
    /// The part of a wall's length from which a link point on its line is taken for its far end (engine choice). A line that closes on a snapped
    /// point sets its pieces a little closer than their length (<c>WallLine.Run</c>); a short piece on a crest has the joint in its middle.
    /// </summary>
    const float FarPart = 0.75f;

    /// <summary>
    /// A wall as <see cref="Restore"/> looks at it.
    /// </summary>
    sealed class Piece
    {
        /// <summary>
        /// Takes the wall <paramref name="site"/> of record <paramref name="now"/>; <paramref name="full"/>: the full-size record a site without a
        /// saved size may take, null for every other wall.
        /// </summary>
        public Piece(BuildSite site, BuildingBuildData now, BuildingBuildData? full)
        {
            (Site, Full, Start, Length) = (site, full, site.Position, now.LinkLength);
            FullLength = (full ?? now).LinkLength;
            AtJoint = now.LinkType is 1 or 2 or 4;
            IsFull = StockBuildings.WithoutFullSize(site.Record) != site.Record;

            FullEnd = ConstructionSystem.LinkEnds(full ?? now, site).End;
            if (FullLength > 0) _direction = (FullEnd - Start) / FullLength;
            End = Start + _direction * Length;
        }

        /// <summary>
        /// Where it runs from its start; zero for a piece without a length.
        /// </summary>
        readonly Vector3 _direction;

        /// <summary>
        /// The site.
        /// </summary>
        public BuildSite Site { get; }

        /// <summary>
        /// The full-size record it may take.
        /// </summary>
        public BuildingBuildData? Full { get; }

        /// <summary>
        /// The link points: its start, its end at the size its record has now, and its end at full size.
        /// </summary>
        public Vector3 Start { get; }
        /// <inheritdoc cref="Start"/>
        public Vector3 End { get; }
        /// <inheritdoc cref="Start"/>
        public Vector3 FullEnd { get; }

        /// <summary>
        /// The length at the size its record has now.
        /// </summary>
        public float Length { get; }

        /// <summary>
        /// The length at full size (as now for a wall of one size).
        /// </summary>
        public float FullLength { get; }

        /// <summary>
        /// Whether it is a short piece, connector or wedge, which stands at the joint of a wall.
        /// </summary>
        public bool AtJoint { get; }

        /// <summary>
        /// Whether it stands at full size.
        /// </summary>
        public bool IsFull { get; set; }

        /// <summary>
        /// How far along its line <paramref name="at"/> lies; -1 when it is off the line, before the start or past the full length.
        /// </summary>
        public float Along(Vector3 at)
        {
            var offset = at - Start;
            float along = Vector3.Dot(offset, _direction);
            bool off = Vector3.DistanceSquared(offset, _direction * along) > ConstructionSystem.JoinDistanceSquared;

            return off || along < 0 || along > FullLength + Slack ? -1 : along;
        }

        /// <summary>
        /// Whether <paramref name="at"/> is a joint at its far end, at either size.
        /// </summary>
        public bool EndsAt(Vector3 at) => Along(at) is >= 0 and var along && along >= Length * FarPart;
    }

    /// <summary>
    /// Gives each of <paramref name="unsized"/> the size it was built at. A wall whose far end leaves a gap to the next at the size tier V has now, and
    /// none at full size, was built at full size. A far end that meets nothing says nothing: such a wall goes with the full-size wall it continues.
    /// A short piece, connector or wedge also goes with the full-size wall it touches. Every other wall keeps the size of now. Run once per load.
    /// </summary>
    internal static void Restore(BuildingRegistry reg, GameDatabase db, List<BuildSite> unsized)
    {
        if (unsized.Count == 0) return;

        var pieces = PiecesOf(reg, db, unsized);
        var open = new List<Piece>();
        foreach (var piece in pieces)
        {
            if (piece.Full is null) continue;

            float next = NextJoint(pieces, piece);
            piece.IsFull = !piece.AtJoint && next > piece.Length + Slack;
            if (!piece.IsFull && (next < 0 || piece.AtJoint)) open.Add(piece);
        }

        // Each pass takes along what stands at the walls the last one found.
        int before;
        do
        {
            before = open.Count;
            foreach (var piece in open)
                piece.IsFull = pieces.Exists(other => other.IsFull && Follows(piece, other));

            open.RemoveAll(piece => piece.IsFull);
        }
        while (open.Count < before);

        foreach (var piece in pieces)
            if (piece.IsFull && piece.Full is { } full) piece.Site.Record = full.Id;
    }

    /// <summary>
    /// Every wall of <paramref name="reg"/>, those of <paramref name="unsized"/> with their full-size record.
    /// </summary>
    static List<Piece> PiecesOf(BuildingRegistry reg, GameDatabase db, List<BuildSite> unsized)
    {
        var data = new Dictionary<string, BuildingBuildData?>(StringComparer.Ordinal);
        BuildingBuildData? DataOf(string id) => data.TryGetValue(id, out var known)
            ? known
            : data[id] = db.Find(id) is { Type: FcsRecordType.Building } record ? BuildingBuildData.From(record) : null;

        var open = new HashSet<BuildSite>(unsized, ReferenceEqualityComparer.Instance);
        var pieces = new List<Piece>();
        foreach (var site in reg.All)
        {
            if (DataOf(site.Record) is not { LinksTogether: true } now) continue;

            var full = open.Contains(site) ? StockBuildings.FullSizeOf(db, site.Record) : null;
            pieces.Add(new Piece(site, now, full is null ? null : DataOf(full.StringId)));
        }

        return pieces;
    }

    /// <summary>
    /// How far along <paramref name="piece"/> the first link point of another wall at its far end lies; -1 with none, and for a piece without a
    /// length.
    /// </summary>
    static float NextJoint(List<Piece> pieces, Piece piece)
    {
        float next = -1;
        if (piece.Length <= 0) return next;

        foreach (var other in pieces)
        {
            if (other == piece) continue;

            foreach (var at in (ReadOnlySpan<Vector3>)[other.Start, other.End, other.FullEnd])
                if (piece.EndsAt(at) && piece.Along(at) is var along && (next < 0 || along < next)) next = along;
        }

        return next;
    }

    /// <summary>
    /// Whether <paramref name="piece"/> starts at the far end of the wall <paramref name="full"/>, or, a short piece, connector or wedge, stands at
    /// either end of it (with its start, its middle or its line).
    /// </summary>
    static bool Follows(Piece piece, Piece full)
    {
        if (full.EndsAt(piece.Start)) return true;
        if (!piece.AtJoint) return false;

        var middle = (piece.Start + piece.FullEnd) / 2;
        return piece.Along(full.Start) >= 0 || full.EndsAt(middle);
    }

    #endregion
}
