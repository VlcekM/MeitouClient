using System.Numerics;
using Meitou.Data;
using Meitou.Data.World;
using Meitou.Simulation.Construction;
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
/// spot, with the sign its owner chose or none. Made again only when the buildings, the roster or the ruins changed.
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
        foreach (var site in world.Buildings.All)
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
        return Spots(data.Db, layouts, frame).Any(s => s.Family == family);
    }

    #endregion

    #region Publishing

    /// <summary>
    /// The building registry version, roster version and ruins revision the list was made at.
    /// </summary>
    (long Buildings, int Roster, long Ruins) _madeAt = (-1, -1, -1);

    /// <summary>
    /// The list as last made.
    /// </summary>
    IReadOnlyList<ShopSignPlacement> _list = [];

    /// <summary>
    /// The shop signs now, the same list while nothing they depend on changed.
    /// </summary>
    internal IReadOnlyList<ShopSignPlacement> Published(World world, PopulationData? data)
    {
        if (data?.Layouts is not { } layouts) return [];

        var stamp = (world.Buildings.Version, world.Players.Version, world.Fixtures.RuinsRevision);
        if (stamp == _madeAt) return _list;

        _madeAt = stamp;
        _list = Make(world, data, layouts);
        return _list;
    }

    /// <summary>
    /// One entry per shop building with a sign spot, in the order of its first counter; its sign is the first a counter of it holds.
    /// </summary>
    static List<ShopSignPlacement> Make(World world, PopulationData data, BuildingLayouts layouts)
    {
        var signs = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var site in world.Buildings.All)
        {
            if (PlayerShops.CounterOf(world, site, site.Owner) is null) continue;

            string building = PlayerShops.BuildingOf(world, site);
            string sign = site.ShopSign is { } id && SignRecord(data.Db, id) is not null ? id : "";
            if (!signs.TryGetValue(building, out string? held) || held.Length == 0) signs[building] = sign;
        }

        var list = new List<ShopSignPlacement>(signs.Count);
        foreach (var (building, sign) in signs)
        {
            if (FrameOf(world, data, building) is not { } frame) continue;

            var spots = Spots(data.Db, layouts, frame);
            if (spots.Count > 0) list.Add(new(building, sign, spots));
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
            if (!site.Complete || site.Destroyed || data.Db.Find(site.Record) is not { } record) return null;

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
    /// A shop building as its sign spot needs it: its record, where it stands and how it is turned, and the exterior layout it shows ("" none).
    /// </summary>
    readonly record struct Frame(GameRecord Record, Vector3 Position, Quaternion Rotation, string Layout);

    /// <summary>
    /// Where the building hangs a sign of each family: per family, the first sign of its exterior layouts (by layout name) whose place no sign of
    /// the layout it shows takes, else the first. Empty when no exterior layout of it has a sign with a mesh.
    /// </summary>
    static List<ShopSignSpot> Spots(GameDatabase db, BuildingLayouts layouts, Frame frame)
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

        var spots = new List<ShopSignSpot>(byFamily.Count);
        foreach (var (family, (first, free)) in byFamily)
        {
            var item = free ?? first;
            var (at, rotation) = BuildingLayouts.Place(frame.Position, frame.Rotation, item);
            spots.Add(new(family, at, rotation) { Floor = item.Floor });
        }

        return spots;
    }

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
