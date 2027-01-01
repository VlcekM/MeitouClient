using System.Numerics;
using Meitou.Data;
using Meitou.Data.World;
using Meitou.Simulation.Perception;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Trading;

/// <summary>
/// Where a shop building hangs a sign of one family (<see cref="SignFamilies"/>).
/// </summary>
/// <param name="Family">The sign family the spot was made for.</param>
/// <param name="Position">Where the sign hangs.</param>
/// <param name="Rotation">How it is turned.</param>
public sealed record ShopSignSpot(string Family, Vector3 Position, Quaternion Rotation)
{
    /// <summary>
    /// The floor of the building the sign hangs on: its layout object's (<see cref="LayoutItem.Floor"/>), so the floor view hides it above the viewed
    /// floor as it hides the towns' signs.
    /// </summary>
    public int Floor { get; init; }
}

/// <summary>
/// A player's shop building's sign spots (docs/simulation.md "Shop signs"), one per sign family its exterior layouts hang, and the sign the owner
/// chose.
/// </summary>
/// <param name="Building">The shop building's key (<see cref="PlayerShops.BuildingOf"/>).</param>
/// <param name="Sign">The sign's BUILDING record id (one with <c>is sign</c>); empty while the owner chose none.</param>
/// <param name="Spots">The building's spot for each sign family it has one for.</param>
public sealed record ShopSignPlacement(string Building, string Sign, IReadOnlyList<ShopSignSpot> Spots)
{
    /// <summary>
    /// The spot for a sign of <paramref name="family"/>; null when the building has none.
    /// </summary>
    public ShopSignSpot? SpotFor(string family) => Spots.FirstOrDefault(s => s.Family == family);
}

/// <summary>
/// The panel's Shop sign on a shop counter of the player's: every counter of its faction in the same building shows <see cref="Sign"/> (a BUILDING
/// with <c>is sign</c>) on the building; null or empty takes the sign down. Engine setting, not in the original.
/// </summary>
public sealed record SetShopSign(string Counter, string? Sign) : SimCommand;

/// <summary>
/// The shop signs of the world (<see cref="WorldSnapshot.ShopSigns"/>): one per standing building holding a complete shop counter that has a sign
/// spot, with the sign its owner chose or none. Made again only when a shop building, its sign or its place changed.
/// </summary>
internal sealed class ShopSigns
{
    #region Choosing

    /// <summary>
    /// Applies <paramref name="command"/> for its seat's faction: the counter must be the faction's complete shop counter, the sign a BUILDING with
    /// <c>is sign</c> whose family the building has a spot for.
    /// </summary>
    internal static void Set(World world, PopulationData data, SetShopSign command)
    {
        if (world.Players.SeatOf(command) is not { } seat) return;

        int faction = seat.Faction.Index;
        if (world.Buildings.Find(command.Counter) is not { } counter || PlayerShops.CounterOf(world, counter, faction) is null) return;

        string building = PlayerShops.BuildingOf(world, counter);
        string? sign = string.IsNullOrEmpty(command.Sign) ? null : command.Sign;
        if (sign is not null && !Fits(world, data, building, sign)) return;

        // Every counter of the faction in the building takes it, so the building shows one sign whichever counter set it last.
        bool changed = false;
        foreach (var site in world.ShopCounters.Of(world))
        {
            if (site.ShopSign == sign || PlayerShops.CounterOf(world, site, faction) is null || PlayerShops.BuildingOf(world, site) != building) continue;

            site.ShopSign = sign;
            changed = true;
        }

        if (changed) world.Buildings.Touch();
    }

    /// <summary>
    /// The sign BUILDING <paramref name="id"/> names (one with <c>is sign</c>); null for any other id.
    /// </summary>
    static GameRecord? SignRecord(GameDatabase db, string id) =>
        db.Find(id) is { Type: Data.Fcs.FcsRecordType.Building } record && record.GetBool("is sign") ? record : null;

    /// <summary>
    /// Whether <paramref name="sign"/> is a sign whose family shop building <paramref name="building"/> has a spot for.
    /// </summary>
    static bool Fits(World world, PopulationData data, string building, string sign)
    {
        if (SignRecord(data.Db, sign) is not { } record || data.Layouts is not { } layouts) return false;
        if (FrameOf(world, data, building) is not { } frame) return false;

        string family = SignFamilies.Of(data.Db, record);
        return Spots(data.Db, layouts, data.Sight, frame).Any(s => s.Family == family);
    }

    #endregion

    #region Publishing

    /// <summary>
    /// The building registry version, roster version and ruins revision the shops were last looked at.
    /// </summary>
    (long Buildings, int Roster, long Ruins) _lookedAt = (-1, -1, -1);

    /// <summary>
    /// The shops the list was made from (<see cref="Shops"/>).
    /// </summary>
    List<Shop> _madeFrom = [];

    /// <summary>
    /// The list as last made.
    /// </summary>
    IReadOnlyList<ShopSignPlacement> _list = [];

    /// <summary>
    /// A shop building as its list entry is made from it: its key, the sign chosen for it ("" none) and its frame.
    /// </summary>
    readonly record struct Shop(string Building, string Sign, Frame Frame);

    /// <summary>
    /// The shop signs now, the same list while no shop building, its sign or its place changed. The registry's version moves with every change
    /// to any site (a wall's building progress too), so a moved version only has the shops looked at again; the list is made again when they
    /// differ.
    /// </summary>
    internal IReadOnlyList<ShopSignPlacement> Published(World world, PopulationData? data)
    {
        if (data?.Layouts is not { } layouts) return [];

        var stamp = (world.Buildings.Version, world.Players.Version, world.Fixtures.RuinsRevision);
        if (stamp == _lookedAt) return _list;

        _lookedAt = stamp;
        var shops = Shops(world, data);
        if (shops.SequenceEqual(_madeFrom)) return _list;

        _madeFrom = shops;
        _list = Make(data.Db, layouts, data.Sight, shops);
        return _list;
    }

    /// <summary>
    /// Every standing building holding a complete shop counter, in the order of its first counter; its sign is the first a counter of it holds.
    /// </summary>
    static List<Shop> Shops(World world, PopulationData data)
    {
        var counters = world.ShopCounters.Of(world);
        if (counters.IsEmpty) return [];

        var signs = new Dictionary<string, string>(counters.Length, StringComparer.Ordinal);
        foreach (var site in counters)
        {
            if (PlayerShops.CounterOf(world, site, site.Owner) is null) continue;

            string building = PlayerShops.BuildingOf(world, site);
            string sign = site.ShopSign is { } id && SignRecord(data.Db, id) is not null ? id : "";
            if (!signs.TryGetValue(building, out string? held) || held.Length == 0) signs[building] = sign;
        }

        var shops = new List<Shop>(signs.Count);
        foreach (var (building, sign) in signs)
        {
            if (FrameOf(world, data, building) is { } frame) shops.Add(new(building, sign, frame));
        }

        return shops;
    }

    /// <summary>
    /// One entry per shop of <paramref name="shops"/> with a sign spot, in their order.
    /// </summary>
    static List<ShopSignPlacement> Make(GameDatabase db, BuildingLayouts layouts, ISightSource? sight, List<Shop> shops)
    {
        var list = new List<ShopSignPlacement>(shops.Count);
        foreach (var shop in shops)
        {
            var spots = Spots(db, layouts, sight, shop.Frame);
            if (spots.Count > 0) list.Add(new(shop.Building, shop.Sign, spots));
        }

        return list;
    }

    /// <summary>
    /// Shop building <paramref name="building"/>'s record, place and current exterior layout name; null while it is unfinished or a ruin.
    /// </summary>
    static Frame? FrameOf(World world, PopulationData data, string building)
    {
        if (world.Buildings.Find(building) is { } site)
        {
            if (!site.Complete || site.Destroyed || site.Hibernated || data.Db.Find(site.Record) is not { } record) return null;

            return new(record, site.Position, site.Rotation, site.LevelPlacement?.ExteriorLayout ?? "");
        }

        if (world.Fixtures.PropertyBuilding(building) is not { Resolved: { } resolved } town || world.Fixtures.IsDestroyed(town)) return null;

        return new(resolved.Record, resolved.Position, resolved.Placement.Rotation, town.LayoutName(exterior: true));
    }

    #endregion

    #region Spots

    /// <summary>
    /// How near (world units) a spot may be to a sign the building already shows and still count as taken.
    /// </summary>
    const float TakenReach = 30f;

    /// <summary>
    /// How far (units) a sign's box may lie off its own X = 0 plane and still count as mirrored across it (<see cref="FacesBothWays"/>).
    /// </summary>
    const float MirrorTolerance = 0.1f;

    /// <summary>
    /// Sign families sharing the wall-bracket outward +X mounting orientation (<see cref="SignFamilies"/>).
    /// </summary>
    const string WallSignsFamily = "data/buildings/signs", BannersFamily = "data/buildings/furniture/new_furniture01",
        SignboardsFamily = "data/buildings/misc";

    /// <summary>
    /// Swamp Store (<c>5237-D-TwoStorey.mod</c>) and Metal Wallhouse (<c>42175-Newwworld.mod</c>): enclosed buildings with no exterior layouts in
    /// <c>interiors.level</c>.
    /// </summary>
    const string SwampStoreId = "5237-D-TwoStorey.mod", MetalWallhouseId = "42175-Newwworld.mod";

    /// <summary>
    /// A shop building as its sign spot needs it: its record, where it stands and how it is turned, and the exterior layout it shows ("" none).
    /// </summary>
    readonly record struct Frame(GameRecord Record, Vector3 Position, Quaternion Rotation, string Layout);

    /// <summary>
    /// Where the building hangs a sign of each family: per family, the first sign of its exterior layouts (by layout name) whose place no sign of
    /// the layout it shows takes, else the first, turned out of the building when it faces both ways (<see cref="Outward"/>). Buildings with a wall
    /// bracket spot and no banner spot also share that spot for banners (both reach outward along +X); Swamp Store and Metal Wallhouse, which have no
    /// exterior layouts, use verified spots beside and above their front doorframes.
    /// </summary>
    static List<ShopSignSpot> Spots(GameDatabase db, BuildingLayouts layouts, ISightSource? sight, Frame frame)
    {
        var shown = frame.Layout.Length > 0 && layouts.Find(frame.Record, frame.Layout) is { } current ? Signs(layouts, current).ToList() : [];
        var byFamily = new Dictionary<string, (LayoutItem First, LayoutItem? Free)>(StringComparer.Ordinal);
        foreach (var item in AllSigns(layouts, frame.Record))
        {
            string family = SignFamilies.Of(db, item.Building);
            if (family.Length == 0) continue;

            bool free = !shown.Any(t => Vector3.DistanceSquared(t.Position, item.Position) < TakenReach * TakenReach);
            if (!byFamily.TryGetValue(family, out var held)) byFamily[family] = (item, free ? item : null);
            else if (held.Free is null && free) byFamily[family] = held with { Free = item };
        }

        var spots = new List<ShopSignSpot>(byFamily.Count + 1);
        ShopSignSpot? wallSpot = null;
        foreach (var (family, (first, free)) in byFamily)
        {
            var item = Outward(sight, free ?? first);
            var (at, rotation) = BuildingLayouts.Place(frame.Position, frame.Rotation, item);
            var spot = new ShopSignSpot(family, at, rotation) { Floor = item.Floor };
            spots.Add(spot);
            if (family == WallSignsFamily) wallSpot = spot;
        }

        if (wallSpot is not null && !byFamily.ContainsKey(BannersFamily))
            spots.Add(wallSpot with { Family = BannersFamily });

        if (spots.Count == 0) AddFallbackSpots(frame, spots);

        return spots;
    }

    /// <summary>
    /// Fallback sign spots for enclosed buildings with no exterior layouts in <c>interiors.level</c>:
    /// Swamp Store (<c>5237-D-TwoStorey.mod</c>, verified against <c>Rebel_H_DOORFRAME.mesh</c> front face at Z = +60.4, X in [-16.6, +26.1] and
    /// <c>RebelStore_LightNode013</c> / <c>014</c> at (31.5, 41.1, 60.7) and (6.2, 54.1, 60.7)) and
    /// Metal Wallhouse (<c>42175-Newwworld.mod</c>, verified against <c>Metal-Wall-House_Porch_UPPER.mesh</c> X in [-12.3, +12.5], Y up to 43.7,
    /// <c>Metal_Wall-House_Exterior_LEVEL01.mesh</c> front face at Z = +34.7..+34.9, and roof overhang starting at Y = 63.1).
    /// </summary>
    static void AddFallbackSpots(Frame frame, List<ShopSignSpot> spots)
    {
        if (frame.Record.StringId == SwampStoreId)
            AddFrontWallSpots(frame, spots, new(31.5f, 40f, 60.7f), new(6.2f, 47f, 60.7f));
        else if (frame.Record.StringId == MetalWallhouseId)
            AddFrontWallSpots(frame, spots, new(18f, 38f, 35.1f), new(0f, 47f, 35.2f));
    }

    /// <summary>
    /// Adds wall-bracket, banner and signboard spots on a +Z-facing front wall at <paramref name="bracketPos"/> and <paramref name="boardPos"/>.
    /// </summary>
    static void AddFrontWallSpots(Frame frame, List<ShopSignSpot> spots, Vector3 bracketPos, Vector3 boardPos)
    {
        var bracketRot = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -MathF.PI * 0.5f);
        var (wallAt, wallRot) = PlaceLocal(frame, bracketPos, bracketRot);
        spots.Add(new(WallSignsFamily, wallAt, wallRot));
        spots.Add(new(BannersFamily, wallAt, wallRot));

        var (boardAt, boardRot) = PlaceLocal(frame, boardPos, Quaternion.Identity);
        spots.Add(new(SignboardsFamily, boardAt, boardRot));
    }

    /// <summary>
    /// Transforms a building-local spot (<paramref name="localPos"/>, <paramref name="localRot"/>) into world space using <paramref name="frame"/>.
    /// </summary>
    static (Vector3 Position, Quaternion Rotation) PlaceLocal(Frame frame, Vector3 localPos, Quaternion localRot)
    {
        var q = frame.Rotation.LengthSquared() > 1e-6f ? Quaternion.Normalize(frame.Rotation) : Quaternion.Identity;
        var pos = frame.Position + Vector3.Transform(localPos, q);
        var rot = Quaternion.Normalize(q * localRot);
        return (pos, rot);
    }

    /// <summary>
    /// <paramref name="item"/> turned half round about its own up axis when its sign faces both ways along its X axis (<see cref="FacesBothWays"/>)
    /// and its +X points into the building (from the building's origin to the sign, seen from above). The layouts set such a sign either way round,
    /// while the wall signs' arms and the banners reach out of the wall along their +X, so another sign hung at its spot would face the building
    /// (#2687). Kept as it is when the sign's bounds cannot be read.
    /// </summary>
    static LayoutItem Outward(ISightSource? sight, LayoutItem item)
    {
        if (sight?.OwnBox(item.Building) is not { } box || !FacesBothWays(box)) return item;

        var arm = Vector3.Transform(Vector3.UnitX, item.Rotation);
        if (arm.X * item.Position.X + arm.Z * item.Position.Z >= 0) return item;

        return item with { Rotation = item.Rotation * Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI) };
    }

    /// <summary>
    /// Whether a sign of box <paramref name="box"/> (its own space) faces both ways along its X axis: a board across X (narrower in X than in Z)
    /// mirrored across its X = 0 plane, as the police sign (<c>sign3_police</c>) is.
    /// </summary>
    static bool FacesBothWays((Vector3 Min, Vector3 Max) box) =>
        MathF.Abs(box.Min.X + box.Max.X) <= MirrorTolerance && box.Max.X - box.Min.X < box.Max.Z - box.Min.Z;

    /// <summary>
    /// The signs of <paramref name="record"/>'s exterior layouts, the layouts by name.
    /// </summary>
    static IEnumerable<LayoutItem> AllSigns(BuildingLayouts layouts, GameRecord record) =>
        layouts.Names(record, exterior: true)
            .Order(StringComparer.Ordinal)
            .Select(name => layouts.Find(record, name))
            .OfType<GameRecord>()
            .SelectMany(layout => Signs(layouts, layout));

    /// <summary>
    /// The objects of <paramref name="layout"/> that are signs.
    /// </summary>
    static IEnumerable<LayoutItem> Signs(BuildingLayouts layouts, GameRecord layout) =>
        layouts.Items(layout).Where(item => item.Building.GetBool("is sign"));

    #endregion
}
