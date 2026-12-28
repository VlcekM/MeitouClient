using System.Numerics;
using Meitou.Data;
using Meitou.Data.World;
using Meitou.Simulation.Construction;

namespace Meitou.Simulation.Combat;

/// <summary>
/// The turrets among the placed buildings (<see cref="BuildingRegistry"/>) with their posts, for the turret finder of a character in a player
/// town (<c>Ai.AiSystem.GuardTurretPick</c>). Built in a serial step when the registry changed; the thinks read the list of the last step and
/// test each site's state themselves. Derived from the registry: not saved, not hashed.
/// </summary>
internal sealed class PlacedTurrets
{
    /// <summary>
    /// The registry's revision the list was built for (-1: never).
    /// </summary>
    long _revision = -1;
    /// <summary>
    /// The registry's <see cref="Construction.BuildingRegistry.Moves"/> the list was built at (a carried turret moved).
    /// </summary>
    int _moves = -1;

    /// <summary>
    /// The list depends on turret records and the layout of the nearest towns.
    /// </summary>
    (BuildingRegistry Registry, GameDatabase Database, int Version, long Towns) _source;

    /// <summary>
    /// Changes since the last frame that rebuilt or patched this list.
    /// </summary>
    readonly SiteChanges _changes = new();

    /// <summary>
    /// Ids in the published array. An unrelated edit need not copy or inspect any of the current turret posts.
    /// </summary>
    readonly HashSet<string> _ids = new(StringComparer.Ordinal);

    /// <summary>
    /// Scratch space for collecting replacement posts before publishing an immutable array.
    /// </summary>
    readonly List<Entry> _found = [];

    /// <summary>
    /// The turret sites in the registry's order.
    /// </summary>
    Entry[] _all = [];

    /// <summary>
    /// A placed turret: its site, its post and the number of the player town it belongs to (0: none).
    /// </summary>
    public readonly record struct Entry(BuildSite Site, TurretPost Post, int Town);

    /// <summary>
    /// The turret sites of the last <see cref="Refresh"/>, in the registry's order.
    /// </summary>
    public IReadOnlyList<Entry> All => _all;

    /// <summary>
    /// Builds the list again when the registry changed or a carried site moved. Serial.
    /// </summary>
    public void Refresh(World world, GameDatabase db)
    {
        var reg = world.Buildings;
        if (_source.Registry == reg && reg.Revision == _revision && reg.Moves == _moves) return;

        (_revision, _moves) = (reg.Revision, reg.Moves);
        var source = (reg, db, db.Version, reg.TownsRevision);
        bool patch = _changes.Read(reg) && _source == source;
        _source = source;

        foreach (var site in patch ? _changes.Sites : reg.All)
        {
            if (PostOf(db, site) is { } post) _found.Add(new Entry(site, post, TownOf(reg, site)));
        }

        if (patch)
        {
            if (_found.Count == 0 && !_ids.Overlaps(_changes.Ids)) return;

            KeepUnchanged(reg);
        }

        _all = [.. _found];
        _ids.Clear();
        foreach (var entry in _all) _ids.Add(entry.Site.Id);
        _found.Clear();
    }

    /// <summary>
    /// Pure removals preserve order. Interleave replacement posts with the retained ones in registry order.
    /// </summary>
    void KeepUnchanged(BuildingRegistry reg)
    {
        int added = _found.Count;
        foreach (var entry in _all)
        {
            if (!_changes.Ids.Contains(entry.Site.Id)) _found.Add(entry);
        }

        if (added > 0 && _found.Count > added) _found.Sort((a, b) => reg.CompareOrder(a.Site, b.Site));
    }

    /// <summary>
    /// The player town of a placed building: the one it or the building it is mounted on names (<see cref="TownLookup.MemberKey"/>), else (a
    /// loaded building that names none) the nearest one whose radius holds it; 0 with none.
    /// </summary>
    static int TownOf(BuildingRegistry reg, BuildSite site)
    {
        if (site.Town > 0) return site.Town;

        var root = reg.TownRoot(site);
        if (root.Town > 0) return root.Town;
        if (site.InNoTown || root.InNoTown) return 0;

        int closest = 0;
        float best = float.MaxValue;
        var at = new Vector2(site.Position.X, site.Position.Z);
        foreach (var town in reg.Towns)
        {
            float distance = Vector2.Distance(new Vector2(town.Position.X, town.Position.Z), at);
            if (distance > town.Radius || distance >= best) continue;

            (closest, best) = (town.Number, distance);
        }

        return closest;
    }

    /// <summary>
    /// A placed turret's post (its functionality's <c>use range</c> and <c>gun turret</c>), facing the way its building does; null for a building
    /// that is no turret.
    /// </summary>
    public static TurretPost? PostOf(GameDatabase db, BuildSite site)
    {
        if (db.Find(site.Record) is not { } record) return null;

        var fn = record.GetReferences("functionality") is [var link, ..] ? db.Find(link.TargetStringId) : null;
        if (fn is null || fn.GetInt("function") != ObjectRanges.TurretFunction) return null;

        var forward = Vector3.Transform(Vector3.UnitZ, site.Rotation);
        string gun = record.GetReferences("gun turret").Select(r => r.TargetStringId).FirstOrDefault() ?? "";

        var post = new TurretPost(site.Position, StrictMathF.Atan2(forward.X, forward.Z), fn.GetFloat("use range", 10), gun, null)
        {
            Rotation = TownBuildings.UnitOf(site.Rotation),
            Floor = site.Floor,
            Contained = site.Container is not null,
        };

        return post.WithUseNode(db, record, site.Position, site.Rotation);
    }
}
