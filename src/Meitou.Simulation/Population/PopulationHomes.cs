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
        foreach (var (b, template, key, _) in ResidentPlans(site, housed, seed))
        {
            var (at, nearY) = SpotIn(b, seed, key);
            if (BuildOne(template, factionIndex, faction, key, seed, at, siteIndex: site.Index, customizers: customizers, tick: tick) is { } one)
                squads.Add(one with { NearY = nearY, Home = b });
        }

        homes.AddRange(housed);
        return [.. housed.Where(x => x.Template.BuildingDesignation == DesignationBar || x.Building.IsBar).Select(x => x.Building)];
    }

    /// <summary>
    /// Houses and spawns the current town version's residents into empty homes of loaded town <paramref name="site"/> only (engine API,
    /// docs/modding.md "Town overrides"): skips every building owned by a human faction (<see cref="PopulationData.PlayerOwnedIn"/>), ruined or
    /// unfinished (<see cref="Locks.FixtureRegistry.RuinOrUnfinished(TownBuilding)"/>), or already occupied by a living, regenerating or unloaded
    /// kept resident squad of the town, and skips ruin-only templates (<see cref="SquadTemplate.BuildingRuined"/>). Existing residents, their homes
    /// and shops, existing building layouts, and player-owned buildings are untouched. Newly populated homes are stamped with their resident template
    /// and transferred to their resident faction. Returns how many non-empty squads were spawned (0, changing nothing, during the parallel phase, for
    /// a town that is not loaded, or when no eligible home is free). Serial phases only.
    /// </summary>
    public int PopulateEmptyHomes(World world, int site)
    {
        if (world.Characters.Phase == TablePhase.Parallel || (uint)site >= (uint)_data.Sites.Count) return 0;

        var state = _states[site];
        if (state.Status != SiteStatus.Loaded) return 0;

        var town = _data.Sites[site];
        if (!town.Buildings.Any(b => b.CanHouse)) return 0;

        int factionIndex = _data.FactionOfSite(site);
        var faction = factionIndex >= 0 ? _data.FactionRecord(factionIndex) : null;
        string? player = _data.PlayerFaction >= 0 ? _data.FactionRecord(_data.PlayerFaction).Id : null;
        var baseAdmit = _data.ResidentAdmit(site, _data.PlayerFactionAt(world, site));
        Predicate<SquadTemplate> admit = t => !t.BuildingRuined && baseAdmit?.Invoke(t) != false;
        var housed = ResidentHomes.Assign(_data.Db, town.Town, faction, town.Buildings, player, UnavailableHomes(world, town), admit);
        if (housed.Count == 0) return 0;

        EnsurePools(world);
        world.Fixtures.RegisterSite(world, _data, site);
        var squads = BuildEmptyHomeSquads(world, town, faction, factionIndex, housed);
        StampEmptyHomes(world, site, factionIndex, housed, squads);
        var sizes = SpawnEmptyHomeSquads(world, state, town, squads);

        if (sizes.Count > 0 || housed.Count > 0)
        {
            MadeTown(world, site, sizes);
            if (sizes.Count > 0 && PoolsOf(site) is { } pools) pools.Ded = false;
        }

        return sizes.Count;
    }

    /// <summary>
    /// Builds the resident squads planned for newly populated empty homes of <paramref name="town"/>.
    /// </summary>
    List<BuiltSquad> BuildEmptyHomeSquads(World world, TownSite town, FactionData? faction, int factionIndex,
        List<(TownBuilding Building, SquadTemplate Template)> housed)
    {
        var customizers = CustomizersOf(world);
        var squads = new List<BuiltSquad>();
        foreach (var (b, template, baseKey, _) in ResidentPlans(town, housed, world.Seed))
        {
            ulong key = Rng.Mix(baseKey ^ Rng.StableHash(b.Key));
            var (at, nearY) = SpotIn(b, world.Seed, key);
            if (BuildOne(template, factionIndex, faction, key, world.Seed, at, siteIndex: town.Index,
                customizers: customizers, tick: world.Tick) is { } one)
            {
                squads.Add(one with { NearY = nearY, Home = b });
            }
        }

        return squads;
    }

    /// <summary>
    /// Stamps newly populated empty homes with their resident template, transfers their ownership and stocks unstaffed shops.
    /// </summary>
    void StampEmptyHomes(World world, int site, int factionIndex, List<(TownBuilding Building, SquadTemplate Template)> housed,
        List<BuiltSquad> squads)
    {
        var trade = world.SystemOf<Trading.TradeSystem>();
        var stocked = squads.Where(s => s.Home is not null).Select(s => s.Home!.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var (home, template) in housed)
        {
            int homeOwner = template.Faction is { } tf && _data.FactionIndex(tf) is >= 0 and var ti ? ti : factionIndex;
            bool wasStamped = world.Fixtures.ResidentsTemplate(home).Length > 0;
            world.Fixtures.StampResidents(home, template.Id);
            world.Fixtures.GiveTownHome(world, home, homeOwner);
            world.Fixtures.NoteSetup(home.Key, template);
            world.Fixtures.NoteMade(home.Key, template);
            if (!stocked.Contains(home.Key) && !wasStamped) trade?.StockEmptyHome(world, home, template, site, factionIndex);
        }
    }

    /// <summary>
    /// Spawns built empty-home resident squads, prisoners and slaves into loaded <paramref name="town"/> and returns non-empty squad sizes.
    /// </summary>
    List<int> SpawnEmptyHomeSquads(World world, SiteState state, TownSite town, List<BuiltSquad> squads)
    {
        float radius = town.Town.SizeRadius * town.Town.TownRadiusMult;
        var centre = new Vector2(town.Position.X, town.Position.Z);
        var sizes = new List<int>(squads.Count);
        foreach (var made in squads)
        {
            var built = PlaceAtGate(world, made, centre);
            using var setup = world.BeginCharacterSetup();
            var squad = SpawnSquad(world, built, town, radius);
            if (squad.Members.Count == 0)
            {
                world.Squads.Remove(squad.Id);
                setup.Complete();
                continue;
            }

            state.Squads.Add(squad.Id);
            MakePrisoners(world, built, squad, town, radius, state);
            MakeSlaves(world, built, squad, town, radius, state);
            setup.Complete();
            sizes.Add(squad.Members.Count);
        }

        return sizes;
    }

    /// <summary>
    /// Building keys of <paramref name="town"/> that cannot take a new resident: human-owned, ruined or unfinished, or already occupied by a loaded,
    /// regenerating or unloaded kept resident squad of the town.
    /// </summary>
    HashSet<string> UnavailableHomes(World world, TownSite town)
    {
        var blocked = _data.PlayerOwnedIn(world, town.Index);
        foreach (var b in town.Buildings)
        {
            if (world.Fixtures.RuinOrUnfinished(b)) blocked.Add(b.Key);
        }

        AddLivedIn(world, town, blocked);
        return blocked;
    }

    /// <summary>
    /// Adds to <paramref name="homes"/> the buildings of <paramref name="town"/> a loaded, regenerating or unloaded kept resident squad of the town
    /// lives in.
    /// </summary>
    void AddLivedIn(World world, TownSite town, HashSet<string> homes)
    {
        foreach (var squad in world.Squads.All)
        {
            if (squad.Town != town.Index || squad.HomeBuilding is not { } home) continue;
            if (!AllDead(world, squad) || world.Platoons.Find(squad.PlatoonId) is { Regenerate: true }
                || (squad.PlatoonId < 0 && KeptWiped(world, squad, town.Index)))
                homes.Add(home.Key);
        }

        foreach (var p in world.Platoons.All)
        {
            if (UnloadedHome(world, town, p) is { } home) homes.Add(home.Key);
        }
    }

    /// <summary>
    /// The home an unloaded resident platoon still holds in the current version of the town.
    /// </summary>
    TownBuilding? UnloadedHome(World world, TownSite town, Platoon p)
    {
        if (p.Origin != town.Index || !p.Pinned || p.Guest || p.Campaign is not null || p.State == PlatoonState.Loaded || p.Dead) return null;
        if (Outdated(p, town) || !HasUnloadedResidents(p)) return null;

        return HomeOf(world, p, town);
    }

    /// <summary>
    /// Buying a house can shift the next housing roll without moving the residents. Before remaking a squad, check the actual occupants against
    /// the whole planned household: a surviving housemate must not prevent the host or another housemate from returning.
    /// </summary>
    internal bool OtherHousehold(World world, TownSite town, TownBuilding home, SquadTemplate host)
    {
        foreach (var squad in world.Squads.Values)
        {
            if (squad.Town != town.Index || squad.HomeBuilding?.Key != home.Key || Belongs(squad.TemplateId)) continue;
            if (_bosses.IsHome(world, squad) && (!AllDead(world, squad) || world.Platoons.Find(squad.PlatoonId) is { Regenerate: true }
                || (squad.PlatoonId < 0 && KeptWiped(world, squad, town.Index)))) return true;
        }

        foreach (var p in world.Platoons.All)
            if (UnloadedHome(world, town, p)?.Key == home.Key && !Belongs(p.TemplateId)) return true;

        return false;

        bool Belongs(string id)
        {
            if (id == host.Id) return true;
            for (int i = 0; i < host.Housemates.Count; i++)
                if (host.Housemates[i].Id == id) return true;

            return false;
        }
    }

    /// <summary>
    /// Whether an unloaded pinned town platoon still holds living or withheld residents (or is unmade or due to regenerate them).
    /// </summary>
    static bool HasUnloadedResidents(Platoon p)
    {
        if (p.Regenerate || p.Unmade) return true;
        if (p.Stored is { } stored) return stored.Members.Count > 0;
        if (p.Saved is { } saved) return saved.Members.Any(m => !m.Gone && !m.IsDead);
        return p.Size > 0;
    }

    /// <summary>
    /// Moves a nodeless gatehouse squad's spawn point to the front of its gate guard post (engine choice).
    /// </summary>
    static BuiltSquad PlaceAtGate(World world, BuiltSquad made, Vector2 centre) =>
        made.Home is { IsGate: true } gate && !HasNode(gate) && Ai.AiSystem.PostOf(world, gate, centre) is { } post
            && Ai.AiSystem.FrontOf(post) is var front
            ? made with { Position = new Vector2(front.X, front.Z), NearY = front.Y + SpotLift }
            : made;

    /// <summary>
    /// The original order, faction, random seed and host template for each resident squad, including housemates.
    /// </summary>
    internal IEnumerable<(TownBuilding Home, SquadTemplate Template, ulong Key, SquadTemplate Host)> ResidentPlans(TownSite site,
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
                for (int k = 0; k < count; k++) yield return (b, mt, ResidentKey(site.Index, h, n++), t);
            }

            yield return (b, t, ResidentKey(site.Index, h, n), t);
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
    /// steps and the porch at its door, which are lower (#4334), and that storey's floor at the origin itself before a lower one beside it (#4860).
    /// Only buildings with an interior (an <c>interior mask</c>, not a gateway), so gate guards stay on the ground under the walkway.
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
            if (room is not null && FloorAround(walk, x, z, h, room) is { } inside) return OwnFloor(walk, x, z, h, room) ?? inside;

            outside ??= FloorAround(walk, x, z, h);
            if (room is null && outside is not null) break;
        }

        return outside;
    }

    /// <summary>
    /// The floor of <paramref name="room"/> at (x, z) itself, at height <paramref name="h"/> or at most <see cref="RaisedFloor"/> above it, so on the
    /// same storey; null: none (furniture). The original makes residents at the origin, and a slightly lower floor beside it can be a gap between
    /// boxes (the Old Empire Supply Outpost's spiders, #4860).
    /// </summary>
    static Vector3? OwnFloor(IWalkability walk, float x, float z, float h, InteriorVolume room)
    {
        for (float up = 0; up <= RaisedFloor; up += FloorScanStep)
        {
            if (FloorAround(walk, x, z, h + up, room, radius: 0) is { } own) return own;
        }

        return null;
    }

    /// <summary>
    /// The nearest point within <paramref name="radius"/> of (x, z) on rings 4 apart (8 directions each) whose floor is within half a scan step of
    /// <paramref name="h"/> and more than <see cref="RaisedFloor"/> above the terrain there (not the ground beside the house); with
    /// <paramref name="room"/> only one inside it.
    /// </summary>
    static Vector3? FloorAround(IWalkability walk, float x, float z, float h, InteriorVolume? room = null, float radius = FloorScanRadius)
    {
        for (float r = 0; r <= radius; r += FloorScanStep)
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
