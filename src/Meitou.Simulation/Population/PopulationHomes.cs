using System.Numerics;
using Meitou.Data;
using Meitou.Data.Gameplay;
using Meitou.Data.World;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Perception;

namespace Meitou.Simulation.Population;

/// <summary>
/// Town residents in their buildings (docs/game/factions-squads-towns.md "Town residents"): which building each resident entry's squads get, and
/// where in it they are made. Pure given the seed (runs on the build thread).
/// </summary>
public sealed partial class PopulationSystem
{
    /// <summary>
    /// NodeType values of the spots a resident squad is made at.
    /// </summary>
    const int NodeShopkeeper = 0, NodeGeneral = 1, NodeGuardPost = 2;

    /// <summary>
    /// BuildingDesignation BD_BAR.
    /// </summary>
    const int DesignationBar = 3;

    /// <summary>
    /// Houses the town's resident entries in its buildings (<see cref="ResidentHomes.Assign"/>) and builds their squads into
    /// <paramref name="squads"/>, each building with its template into <paramref name="homes"/>; returns the town's bars (for the bar squads). Each
    /// housed template's squads: its <c>housemates</c> (v0, or v0..v1 when v1 &gt; 0), then itself. The buildings in <paramref name="playerOwned"/>
    /// (the player's) house nobody; only the templates <paramref name="admit"/> takes are housed (null: all).
    /// </summary>
    List<TownBuilding> HouseResidents(TownSite site, FactionData? faction, int factionIndex, ulong seed, IWalkability walk,
        List<BuiltSquad> squads, List<(TownBuilding Building, SquadTemplate Template)> homes, IReadOnlySet<string>? playerOwned,
        Predicate<SquadTemplate>? admit, SpawnCustomizers? customizers = null, long tick = 0)
    {
        string? player = _data.PlayerFaction >= 0 ? _data.FactionRecord(_data.PlayerFaction).Id : null;
        var housed = ResidentHomes.Assign(_data.Db, site.Town, faction, site.Buildings, player, playerOwned, admit);
        foreach (var (b, template, key) in ResidentPlans(site, housed, seed))
        {
            var (at, nearY) = SpotIn(b, seed, key);
            if (BuildOne(template, factionIndex, faction, key, seed, at, siteIndex: site.Index, customizers: customizers, tick: tick) is { } one)
                squads.Add(one with { NearY = nearY, Home = b });
        }

        homes.AddRange(housed);
        return [.. housed.Where(x => x.Template.BuildingDesignation == DesignationBar || x.Building.IsBar).Select(x => x.Building)];
    }

    /// <summary>
    /// The original order, faction and random seed for each resident squad, including housemates.
    /// </summary>
    internal IEnumerable<(TownBuilding Home, SquadTemplate Template, ulong Key)> ResidentPlans(TownSite site,
        IReadOnlyList<(TownBuilding Building, SquadTemplate Template)> housed, ulong seed)
    {
        for (int h = 0; h < housed.Count; h++)
        {
            var (b, t) = housed[h];
            int n = 0;
            foreach (var mate in t.Housemates)
            {
                if (_data.Db.Find(mate.Id) is not { } mr || !SquadFactory.IsTemplate(mr)) continue;

                // A housemate joins the home template's faction (else the town's), whatever its own names (FUN_14057f820).
                var mt = SquadTemplate.From(mr) with { Faction = t.Faction };
                var (least, most) = SquadFactory.HousemateRange(mate);
                int count = most > least
                    ? least + Rng.Int(
                        Rng.Hash(seed, (ulong)site.Index << 20 ^ (ulong)h, RngPurpose.Spawn, SeedSalts.Housemates + (ulong)n), most - least + 1)
                    : least;
                for (int k = 0; k < count; k++) yield return (b, mt, ResidentKey(site.Index, h, n++));
            }

            yield return (b, t, ResidentKey(site.Index, h, n));
        }
    }

    /// <summary>
    /// Stable roll key within the building assignment.
    /// </summary>
    static ulong ResidentKey(int site, int home, int index) =>
        Rng.Mix(SeedSalts.ResidentHome ^ (ulong)site << 40 ^ (ulong)home << 12 ^ (uint)index);

    /// <summary>
    /// A floor of <paramref name="home"/> for a resident whose spot at height <paramref name="y"/> has none near it (engine choice; null: none, the
    /// spot's height stands): at a node, the nearest storey below it on the mesh (an upper room the mesh does not reach, Observed: Stack's Longhouse
    /// <c>4-Newwworld-INGAME</c>); at the origin of a building without nodes, its lowest floor more than <see cref="RaisedFloor"/> above the terrain
    /// (raised houses, whose floor is 25..55 above their origin, Observed: the Swamp Houses and Cannibal Shacks), one inside the house before the
    /// steps and the porch at its door, which are lower (#4334). Only buildings with an interior (an <c>interior mask</c>, not a gateway), so gate
    /// guards stay on the ground under the walkway.
    /// </summary>
    Vector3? HomeFloor(IWalkability walk, TownBuilding home, float x, float z, float y)
    {
        if (_data.Db.Find(home.BuildingId) is not { } record || record.GetBool("is gateway") || !record.GetReferences("interior mask").Any())
            return null;

        float terrain = walk.TerrainHeight(x, z);
        if (HasNode(home))
        {
            for (float h = y - FloorScanStep; h > terrain + RaisedFloor; h -= FloorScanStep)
            {
                if (FloorAround(walk, x, z, h) is { } below) return below;
            }

            return null;
        }

        var room = _data.Sight?.Room(home);
        Vector3? outside = null;
        for (float h = terrain + RaisedFloor; h <= MathF.Max(y, terrain) + FloorScanReach; h += FloorScanStep)
        {
            if (room is not null && FloorAround(walk, x, z, h, room) is { } inside) return inside;

            outside ??= FloorAround(walk, x, z, h);
            if (room is null && outside is not null) break;
        }

        return outside;
    }

    /// <summary>
    /// The nearest point within <see cref="FloorScanRadius"/> of (x, z) on rings 4 apart (8 directions each) whose floor is within half a scan step of
    /// <paramref name="h"/> and more than <see cref="RaisedFloor"/> above the terrain there (not the ground beside the house); with
    /// <paramref name="room"/> only one inside it.
    /// </summary>
    static Vector3? FloorAround(IWalkability walk, float x, float z, float h, InteriorVolume? room = null)
    {
        for (float r = 0; r <= FloorScanRadius; r += FloorScanStep)
        {
            for (int k = 0; k < (r == 0 ? 1 : 8); k++)
            {
                float px = x + r * StrictMathF.Cos(k * MathF.PI / 4), pz = z + r * StrictMathF.Sin(k * MathF.PI / 4);
                if (walk.TryStand(px, pz, h, out float g) && MathF.Abs(g - h) <= FloorScanStep / 2 && g > walk.TerrainHeight(px, pz) + RaisedFloor
                    && new Vector3(px, g, pz) is var at && (room is null || room.Contains(at) && room.Covered(at)))
                {
                    return at;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Whether <paramref name="b"/> has a node its residents are made at (<see cref="SpotIn"/>; without one, its origin).
    /// </summary>
    static bool HasNode(TownBuilding b) => b.Spots.Any(s => s.NodeType is NodeGeneral or NodeShopkeeper or NodeGuardPost);

    /// <summary>
    /// <see cref="HomeFloor"/>'s numbers (engine choices): a floor more than 12 above the terrain is a raised one (the walkers' step-down
    /// limit), scanned in 4-unit steps up to 60 above the origin (or the terrain, when it is buried), within 40 of the spot (a shack's middle is
    /// often furniture).
    /// </summary>
    const float RaisedFloor = 12, FloorScanStep = 4, FloorScanReach = 60, FloorScanRadius = 40;

    /// <summary>
    /// The platoon point of a resident squad of <paramref name="b"/> (<c>FUN_14057f820</c>:86-103, <c>FUN_140583a10</c>:413-420, Verified): a random
    /// free node of type 0 (shopkeeper), else 2 (guard post), else 1 (general), else its origin; the height to find the floor from (its Y plus
    /// <see cref="SpotLift"/>). The members are placed apart in the original, each at a random general node, else a shopkeeper node
    /// (<see cref="MemberSpot"/>).
    /// </summary>
    static (Vector2 At, float? NearY) SpotIn(TownBuilding b, ulong seed, ulong key)
    {
        foreach (int type in (ReadOnlySpan<int>)[NodeShopkeeper, NodeGuardPost, NodeGeneral])
        {
            int n = 0;
            foreach (var s in b.Spots)
                if (s.NodeType == type) n++;
            if (n == 0) continue;

            int pick = Rng.Int(Rng.Hash(seed, key, RngPurpose.Spawn, SeedSalts.HomeSpot), n);
            foreach (var s in b.Spots)
            {
                if (s.NodeType == type && pick-- == 0) return (new Vector2(s.Position.X, s.Position.Z), s.Position.Y + SpotLift);
            }
        }

        return (new Vector2(b.Position.X, b.Position.Z), b.Position.Y + SpotLift);
    }

    /// <summary>
    /// A town platoon's squad built from its template again, or for the first time from a save, given its <paramref name="home"/>: made at a node of
    /// it (<see cref="MemberSpot"/>), wherever the platoon's own place is, such as the street its last member died in (the squad factory
    /// <c>FUN_140583a10</c>, to which <c>FUN_1404ffad0</c> passes the platoon's place and home, <b>Verified</b>). With no home, or one without such a
    /// node, it stays at the platoon's place.
    /// </summary>
    static BuiltSquad AtHome(BuiltSquad built, TownBuilding? home, ulong seed, ulong key) =>
        home is not null && MemberSpot(home, seed, key) is { } spot
            ? built with { Home = home, Position = new Vector2(spot.X, spot.Z), NearY = spot.Y }
            : built with { Home = home };

    /// <summary>
    /// The spot of one member of a resident squad of <paramref name="b"/> (<c>FUN_14057f820</c>:86-103, Verified): a random general (1) node, else a
    /// shopkeeper (0) node, at the node plus <see cref="SpotLift"/>; null: the building has neither and the member stands at the platoon point. One
    /// draw per member, from <paramref name="salt"/>.
    /// </summary>
    internal static Vector3? MemberSpot(TownBuilding b, ulong seed, ulong salt)
    {
        foreach (int type in (ReadOnlySpan<int>)[NodeGeneral, NodeShopkeeper])
        {
            int n = 0;
            foreach (var s in b.Spots)
                if (s.NodeType == type) n++;
            if (n == 0) continue;

            int pick = Rng.Int(Rng.Hash(seed, salt, RngPurpose.Spawn, SeedSalts.MemberSpot), n);
            foreach (var s in b.Spots)
            {
                if (s.NodeType == type && pick-- == 0) return s.Position + new Vector3(0, SpotLift, 0);
            }
        }

        return null;
    }
}
