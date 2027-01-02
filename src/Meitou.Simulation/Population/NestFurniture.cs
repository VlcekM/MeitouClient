using System.Numerics;
using Meitou.Data;
using Meitou.Data.Gameplay;
using Meitou.Data.World;
using Meitou.Simulation.Construction;

namespace Meitou.Simulation.Population;

/// <summary>
/// A building a nest stood up round itself (a TOWN's <c>debris building</c>): its id, BUILDING record and where it stands.
/// </summary>
public sealed record NestPiece(string Id, string Record, Vector3 Position, Quaternion Rotation)
{
    /// <summary>
    /// A saved building has a zone key. Its prefix names a whole zone, not a generated camp.
    /// </summary>
    internal bool FromSave { get; init; }

    /// <summary>
    /// The key of the town building whose residents' nest stood it up (null: a wild nest's or a town centre's).
    /// </summary>
    public string? Home { get; init; }

    /// <summary>
    /// Whether it stands on <see cref="Home"/>: the ray the original casts straight down onto its spot meets the home first, which makes it one of the
    /// home's interior objects (<c>FUN_140930120</c>, <c>FUN_14054f3d0</c>); buying the home destroys it.
    /// </summary>
    public bool OnHome { get; init; }

    /// <summary>
    /// Whether a piece on <see cref="Home"/> is outside it: the original's factory gets the outside flag only when the home is destroyed
    /// (<c>FUN_140930120</c>, the home's slot <c>0x330</c>); else the piece is drawn only while the home's interior is open.
    /// </summary>
    public bool Outside { get; init; }
}

/// <summary>
/// A camp's cage as a save keeps it (<see cref="Locks.FixtureRegistry.HeldCampCages"/>): its camp (a wild site, or
/// <see cref="NestBuildings.TownCamp"/>), the piece, the owner faction (-1: none) and its lock.
/// </summary>
internal sealed record CampCage(int Camp, NestPiece Piece, int Owner, Locks.LockState Lock);

/// <summary>
/// The building surface the original's placement ray meets first over a resident nest's piece, and whether it is the nest's home.
/// </summary>
public readonly record struct PlacementHit(GroundHit Hit, bool OnHome)
{
    /// <summary>
    /// Whether the home it meets is destroyed (<see cref="NestPiece.Outside"/>).
    /// </summary>
    public bool HomeDestroyed { get; init; }
}

/// <summary>
/// What the original's placement ray (<c>FUN_140930120</c>: straight down from 10000 over a piece's spot, mask <c>0x204</c>; a debris mesh's from
/// <paramref name="from"/>) meets first over <paramref name="spot"/> (X, Z) round a resident nest's home, given the pieces laid before it: a
/// building's surface (the home's or another's), else null for the terrain.
/// </summary>
public delegate PlacementHit? PlacementRay(Vector2 spot, IReadOnlyList<NestPiece> earlier, float from = float.PositiveInfinity);

/// <summary>
/// What a nest scatters at its place: its buildings, its <c>debris</c> meshes (drawn only) and the items it lays down in a fresh zone (<c>debris</c>
/// with physics, <c>loot spawn</c>).
/// </summary>
public sealed record NestLayout(List<NestPiece> Pieces, List<NestMesh> Meshes, List<NestDrop> Drops)
{
    /// <summary>
    /// Whether the nest scatters nothing.
    /// </summary>
    public bool IsEmpty => Pieces.Count == 0 && Meshes.Count == 0 && Drops.Count == 0;
}

/// <summary>
/// A nest's <c>debris building</c> scatter (docs/game/factions-squads-towns.md "Nest furniture"; the original's <c>TownBase::_nestUpThisSpot</c> and
/// its building placer <c>FUN_140930120</c>): <c>num centrepoints</c> centres within <c>size radius</c> of the nest, each 190 from the earlier ones
/// it came within 140 of, and round each centre every entry's count of its BUILDING at v1 to v2 from it, pushed to 25 from a piece of the same entry
/// within 17, moved to the closest dry navmesh within 60 (dropped when there is none, so none stands on the water), dropped within 12 of a piece of
/// the entry, stood on the ground tilted to it up to the BUILDING's <c>max slope</c>. Pure; the rolls are keyed by the nest's place (the original
/// seeds from its X/Z). The <c>debris</c> and <c>loot spawn</c> lists are in <c>NestDebris.cs</c>.
/// </summary>
public static partial class NestFurniture
{
    /// <summary>
    /// A centre within this of an earlier one is pushed away from it.
    /// </summary>
    const float CentreSpacing = 140;
    /// <summary>
    /// How far a centre is pushed from an earlier one it came near.
    /// </summary>
    const float CentrePush = 190;
    /// <summary>
    /// A piece within this of a piece of the same entry is pushed away from it.
    /// </summary>
    const float PieceSpacing = 17;
    /// <summary>
    /// How far a piece is pushed from one of the same entry it came near.
    /// </summary>
    const float PiecePush = 25;
    /// <summary>
    /// A piece still within this of a piece of the same entry after the push is dropped.
    /// </summary>
    const float PieceGap = 12;
    /// <summary>
    /// The half size of the cube the closest navmesh is looked for in (<c>FUN_140930120</c>, <c>FUN_140927600</c>).
    /// </summary>
    const float NavReach = 60;
    /// <summary>
    /// The half size of the second cube, for a centre or a loot item with no navmesh in the first (<c>FUN_140927600</c>).
    /// </summary>
    const float FarNavReach = 600;
    /// <summary>
    /// How far inside the navmesh's boundary the closest point is kept (the extent of the original's query).
    /// </summary>
    const float NavClearance = 5;
    /// <summary>
    /// The spread of an entry's count: v0 ± v0 x 0.5.
    /// </summary>
    const float CountSpread = 0.5f;
    /// <summary>
    /// The step of the ground-normal samples, in units.
    /// </summary>
    const float NormalStep = 5;

    /// <summary>
    /// What <paramref name="nest"/> scatters at <paramref name="at"/>, in the original's order: <c>debris</c>, the buildings (ids are
    /// <paramref name="idPrefix"/> and a number), <c>loot spawn</c>. <paramref name="ray"/>: a resident nest's placement ray, whose first hit a
    /// piece stands on (null: a nest of no home, whose buildings stand on the navmesh and debris on the terrain); <paramref name="atY"/>: the
    /// height of its spot, the home's position, over which its debris rays start.
    /// </summary>
    public static NestLayout Scatter(GameDatabase db, TownData nest, Vector2 at, IWalkability walk, ulong seed, string idPrefix,
        PlacementRay? ray = null, float atY = 0)
    {
        ulong key = Rng.Mix(SeedSalts.NestFurniture ^ (ulong)(uint)(int)at.X ^ (ulong)(uint)(int)at.Y << 32);
        var rolls = new RandomStream(seed, key, RngPurpose.Spawn);
        var layout = new NestLayout([], [], []);
        Debris(db, nest, new Vector3(at.X, atY, at.Y), new DebrisGround(walk, ray), ref rolls, layout);
        Buildings(db, nest, at, walk, ref rolls, idPrefix, layout.Pieces, ray);
        Loot(nest, at, walk, ray is not null, ref rolls, layout.Drops);
        return layout;
    }

    /// <summary>
    /// The signature before <c>atY</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public static NestLayout Scatter(GameDatabase db, TownData nest, Vector2 at, IWalkability walk, ulong seed, string idPrefix, PlacementRay? ray) =>
        Scatter(db, nest, at, walk, seed, idPrefix, ray, 0);

    /// <summary>
    /// The zones whose navmesh the layout of <paramref name="nest"/> at <paramref name="at"/> may look at: every zone within the farthest a centre,
    /// a piece or a loot item is rolled, pushed and moved. None for a nest that puts nothing on the navmesh.
    /// </summary>
    internal static IEnumerable<ZoneCoordinate> NavZones(TownData nest, Vector2 at)
    {
        bool buildings = nest.NumCentrepoints > 0 && nest.DebrisBuilding.Count > 0;
        if (!buildings && nest.LootSpawn.Count == 0) yield break;

        float reach = nest.SizeRadius + FarNavReach;
        if (buildings) reach += CentrePush + nest.DebrisBuilding.Max(e => (float)Math.Max(e.V1, e.V2)) + PiecePush + NavReach;

        var lo = WorldLayout.ZoneOf(at.X - reach, at.Y - reach);
        var hi = WorldLayout.ZoneOf(at.X + reach, at.Y + reach);
        for (int x = lo.X; x <= hi.X; x++)
        {
            for (int y = lo.Y; y <= hi.Y; y++)
            {
                var zone = new ZoneCoordinate(x, y);
                if (zone.IsInsideGrid) yield return zone;
            }
        }
    }

    /// <summary>
    /// Lays out the <c>debris building</c> pieces: <c>num centrepoints</c> centres, and each entry's buildings round each centre.
    /// </summary>
    static void Buildings(GameDatabase db, TownData nest, Vector2 at, IWalkability walk, ref RandomStream rolls, string idPrefix,
        List<NestPiece> pieces, PlacementRay? ray)
    {
        if (nest.NumCentrepoints <= 0 || nest.DebrisBuilding.Count == 0) return;

        var centres = new List<Vector3>();
        float nestY = walk.GroundHeight(at.X, at.Y);
        for (int c = 0; c < nest.NumCentrepoints; c++)
        {
            var p = at + Direction(ref rolls) * Between(ref rolls, 0, nest.SizeRadius);
            var centre = Spaced(Centre(walk, new Vector3(p.X, nestY, p.Y), ray is not null), centres, CentreSpacing, CentrePush);
            centres.Add(centre);
            foreach (var entry in nest.DebrisBuilding)
            {
                if (db.Find(entry.Id) is { } record)
                    Place(record, centre, entry, Count(ref rolls, entry.V0), walk, ref rolls, idPrefix, pieces, ray);
            }
        }
    }

    /// <summary>
    /// One entry's pieces round a centre; the spacing counts only this batch (the original clears its list on each call).
    /// </summary>
    static void Place(
        GameRecord record,
        Vector3 centre,
        RecordLink entry,
        int count,
        IWalkability walk,
        ref RandomStream rolls,
        string idPrefix,
        List<NestPiece> pieces,
        PlacementRay? ray)
    {
        var batch = new List<Vector3>();
        float maxSlope = record.GetFloat("max slope");
        for (int i = 0; i < count; i++)
        {
            var offset = Direction(ref rolls) * Between(ref rolls, entry.V1, entry.V2);
            var p = Spaced(centre + new Vector3(offset.X, 0, offset.Y), batch, PieceSpacing, PiecePush);
            float yaw = rolls.NextFloat() * MathF.Tau;
            if (Footing(walk, p) is not { } spot) continue;

            if (batch.Exists(b => FlatDistanceSquared(b, spot) < PieceGap * PieceGap)) continue;

            var piece = Piece($"{idPrefix}{pieces.Count}", record, spot, yaw, maxSlope, walk, pieces, ray);
            batch.Add(piece.Position);
            pieces.Add(piece);
        }
    }

    /// <summary>
    /// Where a piece rolled at <paramref name="p"/> goes (<c>FUN_140930120</c>, <b>Verified</b>): the closest navmesh within <see cref="NavReach"/>,
    /// the water's and the doors' left out; null when there is none and the piece is dropped. A stand-in that knows no faces keeps the point where
    /// it can be stood on (engine choice).
    /// </summary>
    static Vector3? Footing(IWalkability walk, Vector3 p)
    {
        if (RefitSnap.TrySnap(walk, p, NavReach, NavClearance, out var snapped)) return snapped;

        return walk.TryStand(p.X, p.Z, p.Y, out float y) && MathF.Abs(y - p.Y) <= NavReach ? p with { Y = y } : null;
    }

    /// <summary>
    /// A piece at <paramref name="position"/>. With a placement <paramref name="ray"/> (given the <paramref name="earlier"/> pieces) it stands where
    /// the ray meets first, tilted to that surface: a building (on the home when it is the home) or the terrain. The navmesh only keeps or drops
    /// it (<see cref="Place"/>): its stand height may be a surface beside the spot (#1005: a Hub ruin's plinth 16 over the ground at its foot).
    /// With none it stands on the navmesh, tilted to it; where that reaches out over the water at a shore, on the terrain under it (#3510), which the
    /// original's ray meets everywhere.
    /// </summary>
    static NestPiece Piece(string id, GameRecord record, Vector3 position, float yaw, float maxSlope, IWalkability walk,
        IReadOnlyList<NestPiece> earlier, PlacementRay? ray)
    {
        if (ray is null && !Navigation.NavSurfaceFaces.IsShore(walk, position))
            return new NestPiece(id, record.StringId, position, Tilt(GroundNormal(walk, position), yaw, maxSlope));

        if (ray?.Invoke(new Vector2(position.X, position.Z), earlier) is not { } first)
        {
            var onTerrain = position with { Y = walk.TerrainHeight(position.X, position.Z) };
            return new NestPiece(id, record.StringId, onTerrain, Tilt(TerrainNormal(walk, onTerrain), yaw, maxSlope));
        }

        var onBuilding = position with { Y = first.Hit.Y };
        return new NestPiece(id, record.StringId, onBuilding, Tilt(first.Hit.Normal, yaw, maxSlope))
        {
            OnHome = first.OnHome,
            Outside = first.OnHome && first.HomeDestroyed,
        };
    }

    /// <summary>
    /// A centre rolled at <paramref name="p"/> (at the nest's height), placed as the original does (<see cref="TryNavSpot"/>,
    /// <see cref="SpotHeight"/>). A stand-in that knows no faces gives the closest walkable point within <see cref="NavReach"/> (engine choice).
    /// </summary>
    static Vector3 Centre(IWalkability walk, Vector3 p, bool home)
    {
        if (!TryNavSpot(walk, p, out var spot) && WalkableSpots.Closest(walk, new Vector2(p.X, p.Z), NavReach, out var near))
            spot = new Vector3(near.X, p.Y, near.Y);

        return spot with { Y = SpotHeight(walk, spot, p.Y, home) };
    }

    /// <summary>
    /// The place of a centre or a loot item rolled at <paramref name="p"/> (<c>FUN_140927600</c>, <b>Verified</b>): the point itself when any
    /// navmesh lies over it, the water's too; else the closest dry navmesh within <see cref="NavReach"/>, else within <see cref="FarNavReach"/>,
    /// else the point. False when the walkability knows no faces there.
    /// </summary>
    static bool TryNavSpot(IWalkability walk, Vector3 p, out Vector3 spot)
    {
        spot = p;
        if (Navigation.NavSurfaceFaces.LiesUnder(walk, p)) return true;
        if (!RefitSnap.TrySnap(walk, p, NavReach, NavClearance, out var snapped)) return false;
        if (snapped is null) RefitSnap.TrySnap(walk, p, FarNavReach, NavClearance, out snapped);

        spot = snapped ?? p;
        return true;
    }

    /// <summary>
    /// The height of a centre or a loot item: the terrain's for a nest of no home (<c>FUN_140927600</c>, <b>Verified</b>; under the water its bed).
    /// A home's nest takes the surface nearest the nest's height (engine choice: the original takes the first hit of a ray from 1000 over the spot).
    /// </summary>
    static float SpotHeight(IWalkability walk, Vector3 spot, float nestY, bool home) =>
        home ? walk.GroundHeight(spot.X, spot.Z, nestY) : walk.TerrainHeight(spot.X, spot.Z);

    /// <summary>
    /// The original's count: v0 0 is one piece on a coin flip, 1 is one, more is v0 plus an int in [-v0/2, v0/2].
    /// </summary>
    static int Count(ref RandomStream rolls, int v0)
    {
        if (v0 <= 0) return rolls.NextFloat() < 0.5f ? 1 : 0;

        if (v0 == 1) return 1;

        int lo = (int)(-v0 * CountSpread);
        int hi = (int)(v0 * CountSpread);
        return v0 + lo + rolls.NextInt(hi - lo + 1);
    }

    /// <summary>
    /// A point within <paramref name="spacing"/> (X/Z) of an earlier one is moved to <paramref name="push"/> from it, along the line between them, at
    /// the earlier one's height, each in turn.
    /// </summary>
    static Vector3 Spaced(Vector3 p, List<Vector3> earlier, float spacing, float push)
    {
        foreach (var e in earlier)
        {
            if (FlatDistanceSquared(p, e) >= spacing * spacing) continue;

            var d = new Vector3(p.X - e.X, 0, p.Z - e.Z);
            p = e + (d.LengthSquared() > 1e-6f ? Vector3.Normalize(d) : Vector3.UnitX) * push;
        }

        return p;
    }

    /// <summary>
    /// Keep a saved cage in place of the nearest generated one of its kind. Never replace a second saved cage or renumber other pieces.
    /// If the scatter made too few, the remaining saved cages still stand so their prisoners have a fixture. One at the generated cage's own spot
    /// stays with that one's home, which the save names only for a cage standing on it.
    /// </summary>
    internal static void RestoreCage(NestLayout layout, NestPiece cage)
    {
        int nearest = -1;
        float best = float.PositiveInfinity;
        for (int i = 0; i < layout.Pieces.Count; i++)
        {
            var piece = layout.Pieces[i];
            if (piece.Id == cage.Id) return;
            if (piece.FromSave || piece.Record != cage.Record) continue;

            float distance = FlatDistanceSquared(piece.Position, cage.Position);
            if (distance < best) (nearest, best) = (i, distance);
        }

        if (nearest < 0) layout.Pieces.Add(cage);
        else layout.Pieces[nearest] = best < 1 && cage.Home is null ? cage with { Home = layout.Pieces[nearest].Home } : cage;
    }

    /// <summary>
    /// The squared distance between two points on X/Z.
    /// </summary>
    static float FlatDistanceSquared(Vector3 a, Vector3 b) => Vector2.DistanceSquared(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z));

    /// <summary>
    /// The original's direction: X and Z each uniform in [-1, 1], normalised.
    /// </summary>
    static Vector2 Direction(ref RandomStream rolls)
    {
        var d = new Vector2(rolls.NextFloat() * 2 - 1, rolls.NextFloat() * 2 - 1);
        return d.LengthSquared() > 1e-6f ? Vector2.Normalize(d) : Vector2.UnitX;
    }

    /// <summary>
    /// A uniform roll in [<paramref name="min"/>, <paramref name="max"/>).
    /// </summary>
    static float Between(ref RandomStream rolls, float min, float max) => min + rolls.NextFloat() * (max - min);

    /// <summary>
    /// A turn of <paramref name="yaw"/> about up, tilted to a surface of <paramref name="normal"/>; a tilt past <paramref name="maxSlope"/> degrees
    /// is brought back to it (the original's slerp).
    /// </summary>
    static Quaternion Tilt(Vector3 normal, float yaw, float maxSlope)
    {
        var turn = SimRotation.AroundAxis(Vector3.UnitY, yaw);
        float tilt = StrictMathF.Acos(Math.Clamp(normal.Y, -1, 1)) * (180 / MathF.PI);
        if (tilt < 1e-3f) return turn;

        var axis = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, normal));
        return SimRotation.AroundAxis(axis, MathF.Min(tilt, maxSlope) * (MathF.PI / 180)) * turn;
    }

    /// <summary>
    /// The ground's normal at <paramref name="p"/>, from samples <see cref="NormalStep"/> either side on X and Z.
    /// </summary>
    static Vector3 GroundNormal(IWalkability walk, Vector3 p) => Normal((x, z) => walk.GroundHeight(x, z, p.Y), p);

    /// <summary>
    /// The terrain's normal at <paramref name="p"/>, sampled as <see cref="GroundNormal"/>.
    /// </summary>
    static Vector3 TerrainNormal(IWalkability walk, Vector3 p) => Normal(walk.TerrainHeight, p);

    /// <summary>
    /// The normal of the surface <paramref name="height"/> gives at <paramref name="p"/>, from samples <see cref="NormalStep"/> either side on X and Z.
    /// </summary>
    static Vector3 Normal(Func<float, float, float> height, Vector3 p)
    {
        float dx = height(p.X + NormalStep, p.Z) - height(p.X - NormalStep, p.Z);
        float dz = height(p.X, p.Z + NormalStep) - height(p.X, p.Z - NormalStep);
        return Vector3.Normalize(new Vector3(-dx, 2 * NormalStep, -dz));
    }
}

/// <summary>
/// The buildings and debris meshes the loaded nests (and the towns with <c>spawn in town centre</c>) stood up (<see cref="NestFurniture"/>), by camp:
/// a wild site, or a town site (<see cref="TownCamp"/>). Not saved: a nest stands them up again from its place each time it loads, as the original
/// (its nest buildings are never in a save); the items it lays down are ground items, saved as such, laid once per camp in a fresh zone
/// (<see cref="Stock"/>). Serial phases only.
/// </summary>
public sealed class NestBuildings
{
    /// <summary>
    /// A camp standing: its layout, owner faction, centre, the TOWN record it was stood up from, and the furniture its pieces give the homes they
    /// stand round (by home building key).
    /// </summary>
    sealed record Camp(NestLayout Layout, int Owner, Vector2 Centre, string Record, IReadOnlyDictionary<string, List<HomeSpot>> Furniture);

    /// <summary>
    /// The camps standing, by camp key.
    /// </summary>
    readonly SortedDictionary<int, Camp> _camps = [];
    /// <summary>
    /// The camps that laid their items (see <see cref="Stock"/>).
    /// </summary>
    readonly HashSet<int> _stocked = [];
    /// <summary>
    /// The furniture the standing camps' pieces give homes, by home building key (see <see cref="FurnitureOf"/>).
    /// </summary>
    readonly Dictionary<string, List<HomeSpot>> _furniture = new(StringComparer.Ordinal);
    /// <summary>
    /// The cache of <see cref="Published"/> (null: made again on the next call).
    /// </summary>
    IReadOnlyList<BuildingSnapshot>? _published;
    /// <summary>
    /// The cache of <see cref="Meshes"/> (null: made again on the next call).
    /// </summary>
    IReadOnlyList<NestMesh>? _meshes;
    /// <summary>
    /// Standing camp pieces indexed by <see cref="NestPiece.Id"/> (null: built on demand).
    /// </summary>
    Dictionary<string, (NestPiece Piece, int Owner, int Camp)>? _byId;
    /// <summary>
    /// What the standing pieces' ids start with, up to their number (<see cref="Prefix"/>); null: built on demand.
    /// </summary>
    HashSet<string>? _prefixes;

    /// <summary>
    /// Bumped when a camp's buildings or meshes come or go: the host diffs <see cref="Published"/> and <see cref="Meshes"/> when it changes.
    /// </summary>
    public long Revision { get; private set; }

    /// <summary>
    /// The camp key of town site <paramref name="site"/> (a wild site's key is its index).
    /// </summary>
    public static int TownCamp(int site) => -1 - site;

    /// <summary>
    /// The town site whose camp has key <paramref name="camp"/> (<see cref="TownCamp"/>).
    /// </summary>
    public static int TownOf(int camp) => -1 - camp;

    /// <summary>
    /// The buildings camp <paramref name="camp"/> stood up (none when it stands nothing).
    /// </summary>
    public IReadOnlyList<NestPiece> Of(int camp) => _camps.TryGetValue(camp, out var c) ? c.Layout.Pieces : [];

    /// <summary>
    /// The TOWN record a camp was stood up from (null: none standing).
    /// </summary>
    public string? RecordOf(int camp) => _camps.TryGetValue(camp, out var c) ? c.Record : null;

    /// <summary>
    /// The camps standing, nests' and towns', by camp key.
    /// </summary>
    internal IEnumerable<int> Camps => _camps.Keys;

    /// <summary>
    /// The nests standing (not the towns), by wild site, with where each stands.
    /// </summary>
    public IEnumerable<(int Site, Vector2 Centre)> Standing => _camps.Where(kv => kv.Key >= 0).Select(kv => (kv.Key, kv.Value.Centre));

    /// <summary>
    /// The pieces of furniture the standing camps stood round home <paramref name="homeKey"/> (a town's residents' nest, docs/formats/zones.md "Nest
    /// debris and loot"): what staying home takes besides the home's own interior; none when nothing stands there.
    /// </summary>
    public IReadOnlyList<HomeSpot> FurnitureOf(string homeKey) => _furniture.TryGetValue(homeKey, out var spots) ? spots : [];

    /// <summary>
    /// Stands up a camp's layout for its owner at its centre, replacing what it stood before; <paramref name="furniture"/> is what its pieces give
    /// the homes they stand round (by home building key).
    /// </summary>
    public void Set(int camp, NestLayout layout, int owner, Vector2 centre, string record,
        IReadOnlyDictionary<string, List<HomeSpot>>? furniture = null)
    {
        Remove(camp);
        _camps[camp] = new Camp(layout, owner, centre, record, furniture ?? new Dictionary<string, List<HomeSpot>>());
        foreach (var (home, spots) in _camps[camp].Furniture) _furniture[home] = spots;
        Changed();
    }

    /// <summary>
    /// Takes a camp down; false when it stood nothing.
    /// </summary>
    public bool Remove(int camp)
    {
        if (!_camps.Remove(camp, out var gone)) return false;

        foreach (string home in gone.Furniture.Keys) _furniture.Remove(home);
        Changed();
        return true;
    }

    /// <summary>
    /// The player bought <paramref name="home"/> (<c>FUN_1407ad6c0</c>, docs/formats/zones.md "Nest debris and loot"): in each camp that stood a
    /// nest round it, the pieces that nest stood on the home go (<see cref="NestPiece.OnHome"/>; those on the ground beside it stay), and so does
    /// every debris mesh within <paramref name="radius"/> (X/Z) of <paramref name="centre"/>; the furniture the nest gave the home goes too. Returns
    /// the pieces taken, whose fixtures the caller unregisters.
    /// </summary>
    public List<NestPiece> ClearHome(string home, Vector2 centre, float radius)
    {
        var gone = new List<NestPiece>();
        var camps = _camps.Values.Where(c => c.Furniture.ContainsKey(home)).ToList();
        if (camps.Count == 0) return gone;

        foreach (var camp in camps)
        {
            gone.AddRange(camp.Layout.Pieces.Where(p => p.OnHome && p.Home == home));
            camp.Layout.Pieces.RemoveAll(p => p.OnHome && p.Home == home);
            camp.Layout.Meshes.RemoveAll(m => Vector2.DistanceSquared(new Vector2(m.Position.X, m.Position.Z), centre) < radius * radius);
            camp.Layout.Drops.RemoveAll(d => d.Home == home);
        }

        _furniture.Remove(home);
        Changed();
        return gone;
    }

    /// <summary>
    /// Moves every resident-nest piece, debris mesh, loot drop and home furniture spot belonging to <paramref name="fromHome"/> rigidly from
    /// (<paramref name="oldPos"/>, <paramref name="oldRot"/>) to (<paramref name="newPos"/>, <paramref name="newRot"/>), re-keying them to
    /// <paramref name="toHome"/> when the home moved across zones. Returns the moved pieces with their owner faction and camp key so the caller
    /// can re-register their fixtures.
    /// </summary>
    public List<(NestPiece Piece, int Owner, int Camp)> MoveHome(string fromHome, string toHome, Vector3 oldPos, Quaternion oldRot,
        Vector3 newPos, Quaternion newRot)
    {
        var moved = new List<(NestPiece Piece, int Owner, int Camp)>();
        var deltaRot = Quaternion.Normalize(NormalizeOrIdentity(newRot) * Quaternion.Inverse(NormalizeOrIdentity(oldRot)));
        bool changed = false;

        foreach (int campKey in _camps.Keys.ToList())
        {
            var camp = _camps[campKey];
            changed |= MoveHomePieces(camp, campKey, fromHome, toHome, oldPos, newPos, deltaRot, moved);
            changed |= MoveHomeMeshes(camp.Layout.Meshes, fromHome, toHome, oldPos, newPos, deltaRot);
            changed |= MoveHomeDrops(camp.Layout.Drops, fromHome, toHome, oldPos, newPos, deltaRot);
            changed |= MoveHomeFurniture(campKey, camp, fromHome, toHome, oldPos, newPos, deltaRot);
        }

        if (changed) Changed();
        return moved;
    }

    /// <summary>
    /// Moves a camp's pieces owned by <paramref name="fromHome"/> rigidly and appends them to <paramref name="moved"/>.
    /// </summary>
    static bool MoveHomePieces(Camp camp, int campKey, string fromHome, string toHome, Vector3 oldPos, Vector3 newPos, Quaternion deltaRot,
        List<(NestPiece Piece, int Owner, int Camp)> moved)
    {
        bool changed = false;
        var pieces = camp.Layout.Pieces;
        for (int i = 0; i < pieces.Count; i++)
        {
            var p = pieces[i];
            if (!string.Equals(p.Home, fromHome, StringComparison.Ordinal)) continue;

            var updated = p with
            {
                Position = newPos + Vector3.Transform(p.Position - oldPos, deltaRot),
                Rotation = Quaternion.Normalize(deltaRot * NormalizeOrIdentity(p.Rotation)),
                Home = toHome,
            };
            pieces[i] = updated;
            moved.Add((updated, camp.Owner, campKey));
            changed = true;
        }

        return changed;
    }

    /// <summary>
    /// Moves a camp's debris meshes owned by <paramref name="fromHome"/> rigidly.
    /// </summary>
    static bool MoveHomeMeshes(List<NestMesh> meshes, string fromHome, string toHome, Vector3 oldPos, Vector3 newPos, Quaternion deltaRot)
    {
        bool changed = false;
        for (int i = 0; i < meshes.Count; i++)
        {
            var m = meshes[i];
            if (!string.Equals(m.Home, fromHome, StringComparison.Ordinal)) continue;

            meshes[i] = m with
            {
                Position = newPos + Vector3.Transform(m.Position - oldPos, deltaRot),
                Yaw = RotateYaw(m.Yaw, deltaRot),
                Home = toHome,
            };
            changed = true;
        }

        return changed;
    }

    /// <summary>
    /// Moves a camp's loot drops owned by <paramref name="fromHome"/> rigidly.
    /// </summary>
    static bool MoveHomeDrops(List<NestDrop> drops, string fromHome, string toHome, Vector3 oldPos, Vector3 newPos, Quaternion deltaRot)
    {
        bool changed = false;
        for (int i = 0; i < drops.Count; i++)
        {
            var d = drops[i];
            if (!string.Equals(d.Home, fromHome, StringComparison.Ordinal)) continue;

            drops[i] = d with
            {
                Position = newPos + Vector3.Transform(d.Position - oldPos, deltaRot),
                Yaw = RotateYaw(d.Yaw, deltaRot),
                Home = toHome,
            };
            changed = true;
        }

        return changed;
    }

    /// <summary>
    /// Moves a camp's home furniture spots for <paramref name="fromHome"/> rigidly and re-keys them to <paramref name="toHome"/>.
    /// </summary>
    bool MoveHomeFurniture(int campKey, Camp camp, string fromHome, string toHome, Vector3 oldPos, Vector3 newPos, Quaternion deltaRot)
    {
        if (!camp.Furniture.TryGetValue(fromHome, out var spots)) return false;

        var updated = new List<HomeSpot>(spots.Count);
        foreach (var s in spots) updated.Add(TransformSpot(s, oldPos, newPos, deltaRot));

        var nextFurniture = new Dictionary<string, List<HomeSpot>>(camp.Furniture, StringComparer.Ordinal);
        nextFurniture.Remove(fromHome);
        nextFurniture[toHome] = updated;
        _camps[campKey] = camp with { Furniture = nextFurniture };
        _furniture.Remove(fromHome);
        _furniture[toHome] = updated;
        return true;
    }

    /// <summary>
    /// Rigid-transforms one <see cref="HomeSpot"/> around (<paramref name="oldPos"/> -&gt; <paramref name="newPos"/>, <paramref name="deltaRot"/>).
    /// </summary>
    static HomeSpot TransformSpot(HomeSpot spot, Vector3 oldPos, Vector3 newPos, Quaternion deltaRot) => spot with
    {
        Position = newPos + Vector3.Transform(spot.Position - oldPos, deltaRot),
        Yaw = RotateYaw(spot.Yaw, deltaRot),
        PlacementYaw = RotateYaw(spot.PlacementYaw, deltaRot),
        FaithfulYaw = RotateYaw(spot.FaithfulYaw, deltaRot),
        Marker = spot.Marker is { } m ? newPos + Vector3.Transform(m - oldPos, deltaRot) : null,
        Rotation = spot.Rotation is { } r ? Quaternion.Normalize(deltaRot * NormalizeOrIdentity(r)) : null,
    };

    /// <summary>
    /// Rotates a simulation yaw (0 along +Z, turning towards +X) by <paramref name="deltaRot"/>.
    /// </summary>
    static float RotateYaw(float yaw, Quaternion deltaRot) =>
        TownBuildings.YawOf(deltaRot * SimRotation.AroundAxis(Vector3.UnitY, yaw));

    /// <summary>
    /// Normalises <paramref name="q"/> or returns <see cref="Quaternion.Identity"/> when degenerate.
    /// </summary>
    static Quaternion NormalizeOrIdentity(Quaternion q) => q.LengthSquared() > 1e-6f ? Quaternion.Normalize(q) : Quaternion.Identity;

    /// <summary>
    /// The pieces standing in every camp but <paramref name="camp"/> (what a new layout of that camp's placement ray may meet besides its own).
    /// </summary>
    public IEnumerable<NestPiece> PiecesBesides(int camp) => _camps
        .Where(c => c.Key != camp)
        .SelectMany(c => c.Value.Layout.Pieces);

    /// <summary>
    /// A code mod's claim gave the town of camp <paramref name="camp"/> another owner: the camp is <paramref name="owner"/>'s now, and is laid afresh
    /// as after <see cref="LayAgain"/>. False, changing nothing, when it stands nothing.
    /// </summary>
    public bool Give(int camp, int owner)
    {
        if (!_camps.TryGetValue(camp, out var c)) return false;

        _camps[camp] = c with { Owner = owner, Record = "" };
        Changed();
        return true;
    }

    /// <summary>
    /// Camp <paramref name="camp"/> stands as it is, but is laid afresh when its town next loads: <see cref="RecordOf"/> names no TOWN.
    /// </summary>
    public void LayAgain(int camp)
    {
        if (_camps.TryGetValue(camp, out var c)) _camps[camp] = c with { Record = "" };
    }

    /// <summary>
    /// What the nests of camp <paramref name="camp"/> laid round <paramref name="homes"/> goes (<see cref="TownCamps.Centre"/>: round the town's
    /// centre): pieces, meshes, items to lay and the furniture they gave the homes. Returns the pieces taken, whose fixtures the caller unregisters.
    /// </summary>
    public List<NestPiece> DropHomes(int camp, IReadOnlySet<string> homes)
    {
        if (!_camps.TryGetValue(camp, out var c)) return [];

        var gone = c.Layout.Pieces.Where(p => LaidAt(p.Home, homes)).ToList();
        int meshes = c.Layout.Meshes.RemoveAll(m => LaidAt(m.Home, homes));
        c.Layout.Pieces.RemoveAll(p => LaidAt(p.Home, homes));
        c.Layout.Drops.RemoveAll(d => LaidAt(d.Home, homes));
        Unfurnish(camp, homes);
        if (gone.Count > 0 || meshes > 0) Changed();
        return gone;
    }

    /// <summary>
    /// Camp <paramref name="camp"/> gives <paramref name="homes"/> no furniture any more.
    /// </summary>
    void Unfurnish(int camp, IReadOnlySet<string> homes)
    {
        var c = _camps[camp];
        if (!c.Furniture.Keys.Any(homes.Contains)) return;

        foreach (string home in homes) _furniture.Remove(home);
        _camps[camp] = c with { Furniture = c.Furniture.Where(f => !homes.Contains(f.Key)).ToDictionary(StringComparer.Ordinal) };
    }

    /// <summary>
    /// Whether something laid round <paramref name="home"/> (null: the town's centre) was laid at one of <paramref name="homes"/>.
    /// </summary>
    static bool LaidAt(string? home, IReadOnlySet<string> homes) => homes.Contains(home ?? TownCamps.Centre);

    /// <summary>
    /// The camps standing whose layout lays items, in key order.
    /// </summary>
    public List<int> Laying() => [.. _camps.Where(static kv => kv.Value.Layout.Drops.Count > 0).Select(static kv => kv.Key)];

    /// <summary>
    /// The items camp <paramref name="camp"/> lays, its owner faction and its centre; null when it stands nothing.
    /// </summary>
    public (IReadOnlyList<NestDrop> Drops, int Owner, Vector2 Centre)? LootOf(int camp) =>
        _camps.TryGetValue(camp, out var c) ? (c.Layout.Drops, c.Owner, c.Centre) : null;

    /// <summary>
    /// True the first time a camp asks in this world (it lays its items now; the caller asks only for a zone the loaded save has no file of).
    /// </summary>
    public bool Stock(int camp) => _stocked.Add(camp);

    /// <summary>
    /// The standing camp piece with id <paramref name="id"/>, its owner faction and camp key; null when no standing camp holds it.
    /// </summary>
    public (NestPiece Piece, int Owner, int Camp)? Find(string id)
    {
        if (_byId is null)
        {
            _byId = new Dictionary<string, (NestPiece Piece, int Owner, int Camp)>(StringComparer.Ordinal);
            foreach (var (camp, c) in _camps)
            {
                foreach (var piece in c.Layout.Pieces) _byId[piece.Id] = (piece, c.Owner, camp);
            }
        }

        return _byId.TryGetValue(id, out var found) ? found : null;
    }

    /// <summary>
    /// What a piece's <paramref name="id"/> starts with: the place it was scattered from, without the piece's number (empty: it names no place).
    /// </summary>
    public static string Prefix(string id) => id[..(id.LastIndexOf(':') + 1)];

    /// <summary>
    /// Whether the nest a piece's <paramref name="id"/> names is standing, with that piece or without it: its pieces are numbered in the order they
    /// were kept, so a layout that kept more or fewer than an earlier one gives a number to another piece, or to none.
    /// </summary>
    public bool Stands(string id)
    {
        _prefixes ??= [.. _camps.Values.SelectMany(static c => c.Layout.Pieces)
            .Where(static p => !p.FromSave).Select(static p => Prefix(p.Id))];
        return Prefix(id) is { Length: > 0 } prefix && _prefixes.Contains(prefix);
    }

    /// <summary>
    /// Drops the caches and bumps <see cref="Revision"/>.
    /// </summary>
    void Changed()
    {
        _published = null;
        _meshes = null;
        _byId = null;
        _prefixes = null;
        Revision++;
    }

    /// <summary>
    /// Every camp building as a complete building of its camp's faction, for the host's render and navmesh overlays.
    /// </summary>
    public IReadOnlyList<BuildingSnapshot> Published()
    {
        _published ??= [.. _camps.SelectMany(kv => kv.Value.Layout.Pieces.Select(p => Snapshot(p, kv.Value.Owner, kv.Key)))];
        return _published;
    }

    /// <summary>
    /// Every camp's debris meshes, for the host's render overlay.
    /// </summary>
    public IReadOnlyList<NestMesh> Meshes() => _meshes ??= [.. _camps.Values.SelectMany(c => c.Layout.Meshes)];

    /// <summary>
    /// A camp piece as a complete building snapshot of its owner, in the town of its camp (<paramref name="camp"/>: a wild site, else
    /// <see cref="TownCamp"/>). One standing on its home has the home as its parent: the original makes it one of the home's interior objects.
    /// </summary>
    static BuildingSnapshot Snapshot(NestPiece p, int owner, int camp)
    {
        string? parent = p.OnHome ? p.Home : null;
        return new(p.Id, p.Record, p.Position, p.Rotation, 0, parent, owner, 0, 0, [], true, false)
        {
            Outside = p.Outside,
            CampTown = camp >= 0 ? new Locks.FixtureTown(-1, camp) : new Locks.FixtureTown(-1 - camp, -1),
        };
    }
}
