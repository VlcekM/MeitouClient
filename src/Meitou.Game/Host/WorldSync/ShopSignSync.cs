using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Trading;

namespace Meitou.Game.Host.WorldSync;

/// <summary>
/// The shop signs under the renderer (docs/simulation.md "Shop signs"): each sign the world publishes (<see cref="WorldSnapshot.ShopSigns"/>), or the
/// one the open sign picker previews on its shop, is a runtime placement of its sign BUILDING keyed after its shop, so the Highlight key lights it
/// as it does the towns' signs. It stays out of the navmesh: a sign hangs off its building's wall.
/// </summary>
sealed class ShopSignSync(GameHost host)
{
    /// <summary>
    /// What a sign's placement key adds to its shop building's key.
    /// </summary>
    const string KeySuffix = "/shop sign";

    /// <summary>
    /// The signs shown, by shop building: the sign and the spot it hangs at.
    /// </summary>
    readonly Dictionary<string, Shown> _shown = new(StringComparer.Ordinal);

    /// <summary>
    /// A sign hung: its record and its family's spot.
    /// </summary>
    readonly record struct Shown(string Sign, ShopSignSpot Spot);

    /// <summary>
    /// Once a frame, with the player's buildings: shows the signs wanted now, the picker's preview in place of its shop's.
    /// </summary>
    internal void Update(WorldSnapshot snapshot)
    {
        var wanted = Wanted(snapshot);
        foreach (string building in _shown.Keys.Where(k => !wanted.ContainsKey(k)).ToArray())
        {
            host.ObjectSpace?.RemoveRuntime(KeyOf(building));
            _shown.Remove(building);
        }

        foreach (var (building, sign) in wanted)
        {
            if (_shown.TryGetValue(building, out var shown) && shown == sign) continue;

            host.ObjectSpace?.AddRuntime(Placement(building, sign));
            _shown[building] = sign;
        }
    }

    /// <summary>
    /// A new world: the renderer forgot its runtime placements already.
    /// </summary>
    internal void Forget() => _shown.Clear();

    /// <summary>
    /// The signs to show by shop building: the world's that have a sign, the previewed shop's with the picker's; each at its family's spot.
    /// </summary>
    Dictionary<string, Shown> Wanted(WorldSnapshot snapshot)
    {
        var wanted = new Dictionary<string, Shown>(StringComparer.Ordinal);
        if (host.Scene.Database is not { } db) return wanted;

        var preview = host.Player.ShopSignPicker.Preview;
        foreach (var shop in snapshot.ShopSigns)
        {
            string sign = preview is { } p && p.Building == shop.Building ? p.Sign : shop.Sign;
            if (sign.Length == 0 || db.Find(sign) is not { } record) continue;
            if (shop.SpotFor(SignFamilies.Of(db, record)) is { } spot) wanted[shop.Building] = new(sign, spot);
        }

        return wanted;
    }

    /// <summary>
    /// The placement key of the sign of shop building <paramref name="building"/>.
    /// </summary>
    internal static string KeyOf(string building) => building + KeySuffix;

    /// <summary>
    /// The runtime placement of shop <paramref name="building"/>'s <paramref name="sign"/>: its record at its spot, at its absolute height. It stores
    /// its spot's floor of the shop building, so the floor view hides it above the viewed floor as a town's layout sign (#2524: a floor-2 sign stayed
    /// drawn over the cut-away walls of floor 1); floor 0, the bottom one, is never hidden.
    /// </summary>
    static BuildingPlacement Placement(string building, Shown sign)
    {
        string key = KeyOf(building);
        var spot = sign.Spot;
        var zone = WorldLayout.ZoneOf(spot.Position.X, spot.Position.Z);
        int? floor = spot.Floor > 0 ? spot.Floor : null;

        return new(zone, key, sign.Sign, spot.Position, spot.Rotation, null, spot.Position.Y)
        {
            Key = key,
            ContainerId = floor is null ? null : building,
            OwnFloor = floor,
        };
    }
}
