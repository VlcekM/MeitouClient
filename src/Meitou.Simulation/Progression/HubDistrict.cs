using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Progression;

/// <summary>
/// The eastern terrace beyond the gate. Offsets are relative to the Hub marker, with space between the rows for stairs and traffic.
/// </summary>
sealed class HubDistrict
{
    /// <summary>
    /// Stable prefix for project buildings, including when a shopkeeper has died.
    /// </summary>
    internal const string Prefix = "hub-works-";

    /// <summary>
    /// Stock house models used for the residential plots and the three shops.
    /// </summary>
    const string Shack = "4092-TwoStorey.mod", Storm = "3384-TwoStorey.mod";

    /// <summary>
    /// Plots without an interior use the town house market. Furnished buildings belong to the town permanently.
    /// </summary>
    readonly record struct Plot(int X, int Z, float Yaw, string Model, string Interior = "", string Exterior = "");

    /// <summary>
    /// Number of new sale properties per tier, excluding the public building and any restored ruins.
    /// </summary>
    internal const int HomesPerTier = 5;

    /// <summary>
    /// The public building comes first. The central lane and approaches between the blocks stay open.
    /// </summary>
    static readonly Plot[] Plots =
    [
        new(870, -250, -1.6f, "4104-D-TwoStorey.mod", "Barracks", "Banners"),
        new(882, -455, -1.3f, Shack),
        new(840, -72, -1.75f, Shack),
        new(823, 160, -1.5f, Shack),
        new(870, 365, -1.6f, Storm),
        new(924, 575, -1.4f, Shack),

        new(1160, 555, 0.1f, "4028-TwoStorey.mod", "Barracks", "Barracks"),
        new(1140, -448, -1.45f, Storm),
        new(1160, -257, 1.5f, Shack),
        new(1110, -83, -1.5f, Shack),
        new(1110, 165, -1.35f, Storm),
        new(1260, 320, 1.55f, Shack),

        new(1430, -235, 0, Storm, "General Shop", "Trader Sign"),
        new(1430, -450, 1.45f, Storm),
        new(1280, -42, -1.65f, Shack),
        new(1445, 219, 3.1f, Storm),
        new(1480, 413, 1.45f, Shack),
        new(1455, 588, -1.5f, Shack),

        new(1710, -35, -1.6f, Storm, "Hospital", "Hospital Sign"),
        new(1690, -450, -1.4f, Storm),
        new(1730, -255, 1.45f, Shack),
        new(1810, 160, 1.5f, Shack),
        new(1700, 345, -1.55f, Storm),
        new(1685, 560, -1.6f, Shack),

        new(1950, -80, -1.5f, Storm, "Mechanical Shop", "Mechanical Sign"),
        new(1940, -450, 1.5f, Storm),
        new(1970, -255, -1.45f, Shack),
        new(1990, 100, -1.6f, Shack),
        new(1950, 284, -1.35f, Shack),
        new(1900, 480, -1.75f, Shack),
    ];

    /// <summary>
    /// Last completed layout applied to this world.
    /// </summary>
    int _applied;

    /// <summary>
    /// Public buildings by tier, used as squad homes.
    /// </summary>
    readonly TownBuilding?[] _halls = new TownBuilding?[6];

    /// <summary>
    /// A vendor or watch squad's assigned building.
    /// </summary>
    internal TownBuilding? Hall(int tier) => _halls[tier];

    /// <summary>
    /// Public plots never enter the house market.
    /// </summary>
    internal static bool IsPublic(TownBuilding building) => building.InstanceId.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>
    /// The renderer and dedicated host install the navigation overlay after the simulation publishes the buildings.
    /// Spawning earlier snaps the staff to bare terrain underneath their counters.
    /// </summary>
    internal bool FloorsReady(World world)
    {
        var walk = world.Walkability;
        if (walk is not Navigation.NavAdapter) return true;

        foreach (var hall in _halls)
        {
            if (hall is null || hall.Spots.Count == 0 || world.Fixtures.IsDestroyed(hall)) continue;
            if (!hall.Spots.Any(s => walk.InteriorNear(s.Position, 16) is not null)) return false;
        }

        return true;
    }

    /// <summary>
    /// Expand the build exclusion area and lay out the district once per tier, also on a save's first load.
    /// </summary>
    internal void Expand(World world, PopulationData data, TownSite site, ProjectLedger state)
    {
        if (state.Tier is < 0 or > 5 || site.Replacement is not null || data.Swaps is not { } swaps) return;
        float multiplier = site.Record.TownRadiusMult * (1 + state.Tier * 0.1f);
        if (_applied == state.Tier && site.Town.TownRadiusMult == multiplier) return;

        data.ResizeTown(site, multiplier);
        var construction = world.SystemOf<ConstructionSystem>();
        construction?.RefreshTowns();

        if (state.Tier < _applied) WithdrawPlots(world, site, construction, state);

        var buildings = LayPlots(world, site, swaps, construction, state);
        var streets = new HubStreets(world, site, swaps, buildings, state.Tier);
        if (state.Tier > 0)
        {
            streets.Furnish();
            if (construction is not null) streets.Enclose(construction);
        }
        world.Fixtures.ExtendTown(world, data, site.Index, buildings, streets.Retire);
        _applied = state.Tier;
    }

    /// <summary>
    /// Withdraw only vacant project homes still owned by the town. Keep occupied plots in the ledger to avoid rebuilding over them.
    /// </summary>
    void WithdrawPlots(World world, TownSite site, ConstructionSystem? construction, ProjectLedger state)
    {
        Array.Clear(_halls, state.Tier + 1, _halls.Length - state.Tier - 1);
        if (construction is null) return;

        int first = state.Tier * (HomesPerTier + 1);
        foreach (int i in state.Plots.Where(i => i >= first && i < Plots.Length).ToArray())
        {
            var plot = Plots[i];
            var at = site.Position + new Vector3(plot.X, 0, plot.Z);
            var house = world.Buildings.All.FirstOrDefault(b => b.TownBuilt && b.TownSiteIndex == site.Index && b.Record == plot.Model
                && ConstructionSystem.DistanceXz(b.Position, at) < 1);
            if (house is not null && !construction.WithdrawHome(world, site, house)) continue;

            state.Plots.Remove(i);
        }
    }

    /// <summary>
    /// Plot indices persist in the project ledger. Only the public buildings need recreating on load.
    /// </summary>
    List<TownBuilding> LayPlots(World world, TownSite site, TownSwaps swaps, ConstructionSystem? construction, ProjectLedger state)
    {
        var buildings = new List<TownBuilding>();
        for (int i = 0; i < state.Tier * (HomesPerTier + 1); i++)
        {
            var plot = Plots[i];
            int tier = i / (HomesPerTier + 1) + 1;
            bool house = plot.Interior.Length == 0;
            if (house ? state.Plots.Contains(i) : _halls[tier] is not null) continue;

            var at = SiteOf(swaps, site.Position, plot);
            if (!Clear(world, site, at)) continue;

            var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, plot.Yaw);
            if (house)
            {
                if (construction?.AddTownHome(world, site, new(plot.Model, at, rotation)) == true) state.Plots.Add(i);
                continue;
            }

            if (PublicBuilding(swaps, site, tier, plot, at, rotation) is not { } hall) continue;
            _halls[tier] = hall;
            buildings.Add(hall);
        }

        return buildings;
    }

    /// <summary>
    /// Keep floors above the high side of the terrace while leaving the foundations in the ground.
    /// </summary>
    static Vector3 SiteOf(TownSwaps swaps, Vector3 centre, Plot plot)
    {
        float x = centre.X + plot.X, z = centre.Z + plot.Z;
        float height = swaps.GroundAt(x, z);
        int radius = plot.Model == Shack ? 45 : 70;
        for (int dx = -radius; dx <= radius; dx += radius)
        {
            for (int dz = -radius; dz <= radius; dz += radius)
                height = MathF.Max(height, swaps.GroundAt(x + dx, z + dz));
        }

        return new(x, height + 4, z);
    }

    /// <summary>
    /// Preserve existing buildings on modified maps and older servers, including plots purchased by a clan.
    /// </summary>
    static bool Clear(World world, TownSite site, Vector3 at) =>
        !site.Buildings.Any(b => !IsPublic(b) && ConstructionSystem.DistanceXz(b.Position, at) < 225)
        && !world.Buildings.All.Any(b => b.Parent is null && ConstructionSystem.DistanceXz(b.Position, at) < 160);

    /// <summary>
    /// Stable zone keys let a saved squad find its home again. Exclude these plots from the default resident assignment.
    /// </summary>
    static TownBuilding? PublicBuilding(TownSwaps swaps, TownSite site, int tier, Plot plot, Vector3 at, Quaternion rotation)
    {
        var zone = WorldLayout.ZoneOf(at.X, at.Z);
        var placement = new BuildingPlacement(zone, Prefix + tier, plot.Model, new(at.X, 0, at.Z), rotation, null, at.Y)
        {
            InteriorLayout = plot.Interior,
            ExteriorLayout = plot.Exterior,
            DestroyedOverride = false,
        };
        if (swaps.Addition(site.InstanceId, placement) is not { } building) return null;

        string template = HubWorks.Tenant(tier);
        return building with
        {
            CanHouse = false,
            IsShop = tier >= 3,
            InteriorLayout = plot.Interior,
            ResidentsTemplate = template,
            Naming = new("", template),
        };
    }
}
