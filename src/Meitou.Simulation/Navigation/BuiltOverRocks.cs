using System.Numerics;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.Ogre;
using Meitou.Data.World;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// A building as <see cref="BuiltOverRocks"/> sees it: its BUILDING record and where it stands.
/// </summary>
internal readonly record struct BuiltSite(string Record, Vector3 Position, Quaternion Rotation);

/// <summary>
/// The map's rocks and trees that outposts keep away and a building stands in, found whether or not an outpost covers them now: they stay away when
/// its centre moves off (the "Rocks stay out of buildings" fix, docs/optional-fixes.md). Handed on with the player's towns
/// (<see cref="PlayerFoliageTowns"/>), so the drawn foliage, its sounds, the navmesh and the collision agree. Thread-safe.
/// </summary>
internal sealed class BuiltOverRocks(GameInstall install, GameDatabase db, WorldLevelData levels, BuildingFootprints footprints) : IDisposable
{
    /// <summary>
    /// How far (units) from a rock's place its foliage stays away: the placer keeps a copy at its point floored to whole units.
    /// </summary>
    const float SpotRange = 2;

    /// <summary>
    /// How deep (units) a rock has to reach into a building; one that only touches it stays.
    /// </summary>
    const float Tolerance = 2;

    /// <summary>
    /// Zones whose rocks are kept at most.
    /// </summary>
    const int MaxZones = 512;

    /// <summary>
    /// A copy towns keep away, with its mesh's triangles and the sphere round them (the cheap test before theirs); no shape for a plant, which counts
    /// by its root, and for an unreadable mesh.
    /// </summary>
    readonly record struct Rock(FoliageInstance Instance, RockShape? Shape, Vector3 Centre, float Radius);

    /// <summary>
    /// One search at a time; the caches below are used under it.
    /// </summary>
    readonly Lock _gate = new();

    /// <summary>
    /// The placer without towns, made when the first building asks.
    /// </summary>
    FoliageWorld? _foliage;

    /// <summary>
    /// The resource index the rock meshes are found with, made on first use.
    /// </summary>
    readonly Lazy<AssetLocator> _assets = new(() => new AssetLocator(install));

    /// <summary>
    /// Each rock mesh's triangles by path; null for one that cannot be read.
    /// </summary>
    readonly Dictionary<string, RockShape?> _shapes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The rocks of each zone a building stood near.
    /// </summary>
    readonly Dictionary<ZoneCoordinate, Rock[]> _zones = [];

    /// <summary>
    /// The rocks each building of the last search stands in.
    /// </summary>
    Dictionary<BuiltSite, FoliageTown[]> _bySite = [];

    /// <summary>
    /// The terrain and map patches the kept rocks were placed with.
    /// </summary>
    (TerrainPatches? Terrain, GroundMaps? Maps) _placedOn;

    /// <summary>
    /// The rocks <paramref name="sites"/> stand in, each once. A building of the last search is not looked at again.
    /// </summary>
    public IReadOnlyList<FoliageTown> Of(IEnumerable<BuiltSite> sites)
    {
        lock (_gate)
        {
            UsePatches();
            var found = new Dictionary<BuiltSite, FoliageTown[]>();
            foreach (var site in sites)
                if (!found.ContainsKey(site)) found[site] = _bySite.TryGetValue(site, out var known) ? known : Search(site);

            _bySite = found;
            return [.. found.Values.SelectMany(rocks => rocks).Distinct()];
        }
    }

    /// <summary>
    /// Forgets the kept rocks when a terrain or map patch changed: they stand on the patched ground.
    /// </summary>
    void UsePatches()
    {
        var now = (TerrainEditLayer.Shared.Current, TerrainEditLayer.Shared.Maps);
        if (ReferenceEquals(now.Current, _placedOn.Terrain) && ReferenceEquals(now.Maps, _placedOn.Maps)) return;

        _placedOn = now;
        _zones.Clear();
        _bySite.Clear();
    }

    /// <summary>
    /// The rocks <paramref name="site"/> stands in.
    /// </summary>
    FoliageTown[] Search(BuiltSite site)
    {
        if ((footprints.Wait(site.Record) ?? footprints.Plot(site.Record)) is not { } footprint) return [];

        var prism = new FootprintPrism(footprint.Place(site.Position, site.Rotation), site.Position.Y + footprint.YMin,
            site.Position.Y + footprint.YMax);
        float reach = footprint.Reach + PlayerFoliageTowns.MeshPad;
        var first = WorldLayout.ZoneOf(site.Position.X - reach, site.Position.Z - reach);
        var last = WorldLayout.ZoneOf(site.Position.X + reach, site.Position.Z + reach);

        var found = new List<FoliageTown>();
        for (int x = first.X; x <= last.X; x++)
        {
            for (int y = first.Y; y <= last.Y; y++)
            {
                foreach (var rock in RocksOf(new ZoneCoordinate(x, y)))
                    if (StandsIn(site, footprint, prism, rock)) found.Add(Spot(rock));
            }
        }

        return [.. found];
    }

    /// <summary>
    /// The place <paramref name="rock"/> is kept away from.
    /// </summary>
    static FoliageTown Spot(Rock rock) =>
        new(new Vector2(rock.Instance.Position.X, rock.Instance.Position.Z), SpotRange, Owned: true) { BuiltOver = true };

    /// <summary>
    /// Whether the building and <paramref name="rock"/> are in each other: the rock's surface reaches into the building, or the building is all inside
    /// the rock.
    /// </summary>
    static bool StandsIn(BuiltSite site, BuildingFootprint footprint, FootprintPrism prism, Rock rock)
    {
        float reach = footprint.Reach + rock.Radius;
        if (Vector3.DistanceSquared(new Vector3(site.Position.X, rock.Centre.Y, site.Position.Z), rock.Centre) > reach * reach) return false;

        var instance = rock.Instance;
        if (rock.Shape is not { } shape)
            return footprint.Gap(site.Position, site.Rotation, new Vector2(instance.Position.X, instance.Position.Z)) == 0;

        var middle = site.Position with { Y = site.Position.Y + (footprint.YMin + footprint.YMax) / 2 };
        return shape.Cuts(instance.Transform, prism, Tolerance) || shape.Encloses(instance.Transform, middle);
    }

    /// <summary>
    /// The solid copies of <paramref name="zone"/> a town keeps away, placed on the first ask. Resource rocks stay in a player's outpost and carry its
    /// drills, so they are none.
    /// </summary>
    Rock[] RocksOf(ZoneCoordinate zone)
    {
        if (_zones.TryGetValue(zone, out var known)) return known;
        if (_zones.Count >= MaxZones) _zones.Clear();

        _foliage ??= new FoliageWorld(install, db, levels) { WithoutTowns = true };
        return _zones[zone] =
        [
            .. _foliage.ZoneMeshes(zone).Instances
                .Where(i => i.Mesh is { AvoidTowns: true, BuildingType: null } && IsSolid(i.Mesh))
                .Select(RockOf),
        ];
    }

    /// <summary>
    /// <paramref name="instance"/> with its mesh's shape and the sphere round it.
    /// </summary>
    Rock RockOf(FoliageInstance instance)
    {
        string path = instance.Mesh.MeshPath;
        if (FoliageSizes.IsVegetation(path) || ShapeOf(path) is not { } shape) return new Rock(instance, null, instance.Position, 0);

        var centre = Vector3.Transform((shape.Min + shape.Max) / 2, instance.Transform);
        return new Rock(instance, shape, centre, (shape.Max - shape.Min).Length() / 2 * instance.Scale);
    }

    /// <summary>
    /// Whether a copy of <paramref name="mesh"/> stands in the way: it has collision or cuts the navmesh.
    /// </summary>
    static bool IsSolid(FoliageMesh mesh) => mesh.Record.GetPath("collision").Length > 0 || mesh.Record.GetFloat("navmesh cutter") > 0;

    /// <summary>
    /// The triangles of a rock mesh, read once.
    /// </summary>
    RockShape? ShapeOf(string meshPath)
    {
        if (_shapes.TryGetValue(meshPath, out var known)) return known;

        return _shapes[meshPath] = RockShape.Read(_assets.Value.Find, meshPath);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        lock (_gate)
        {
            _foliage?.Dispose();
            _foliage = null;
        }
    }
}
