using System.Collections.Concurrent;
using System.Globalization;
using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Construction;
using Meitou.Simulation.Construction;

namespace Meitou.Simulation.Production;

/// <summary>
/// Natural sites (docs/simulation.md "Production"; the original's rocks are ProductionBuildings with "is foliage", docs/game/buildings-production.md
/// "Resources"): a rock the foliage system places is worked like a player's mine. It is no BuildSite of the registry: its site is made from its id, a
/// pure function of the rock's BUILDING and position, so orders and perma-jobs name it and a saved job finds it again. Its machine lives in
/// World.Machines like any other and is saved as Meitou-only keys (Saving/RockMachineSave; no rock state was seen in the original's saves).
/// </summary>
public sealed partial class ProductionSystem
{
    /// <summary>
    /// The prefix of a rock's site id.
    /// </summary>
    const string NaturalPrefix = "natural:";

    /// <summary>
    /// How near (X/Z) its rock's footprint an operator works it, twice that once stopped (<see cref="SiteReach.Within"/>). Engine choice (#587): the
    /// original takes the rock's bounds box scaled 1.2 or its <c>use range</c> (50 iron, 100 copper) of its position marker.
    /// </summary>
    const float RockReach = 10;
    /// <summary>
    /// How far from a rock's position toward the walker its walk aims (<c>getPosWithinChoppingRange</c> <c>FUN_14059bf30</c>, the foliage branch:
    /// 65 at <c>DAT_1416f0010</c>, <b>Verified</b>).
    /// </summary>
    const float RockApproach = 65;
    /// <summary>
    /// The navmesh query that puts a rock's walk aim on the mesh (<see cref="RefitSnap"/>, <b>Verified</b> <c>FUN_14059bf30</c>): the
    /// half size of its search cube (150, <c>DAT_1416cf06c</c>) and its clearance extent (10, <c>DAT_14167fad4</c>).
    /// </summary>
    const float RockSnapReach = 150, RockSnapExtent = 10;

    /// <summary>
    /// The rocks' sites by id, made on first use (null: the id names no rock). Read without a lock, also by the workers that make the seats' views;
    /// written only under <see cref="_rocksGate"/>.
    /// </summary>
    readonly ConcurrentDictionary<string, BuildSite?> _naturalSites = new(StringComparer.Ordinal);
    /// <summary>
    /// A rock site's centre and bounds radius from the host's rock source, with its mesh's footprint as the instance places it
    /// (<see cref="RockShape.Footprint"/>) when the source has the mesh: an operator at the footprint has reached the rock (<see cref="RockReach"/>).
    /// </summary>
    readonly record struct RockBounds(Vector3 Centre, float Radius, Vector2[]? Footprint)
    {
        /// <summary>
        /// The rock's centre on the ground plane (X, Z).
        /// </summary>
        public Vector2 Flat => new(Centre.X, Centre.Z);

        /// <summary>
        /// The X/Z gap from <paramref name="from"/> to the rock: to its footprint, else to its bounds circle. The footprint, not the bounds box: a
        /// long or scattered rock's box reached far past the stone, and miners mined from 20 m off (#332).
        /// </summary>
        public float Gap(Vector3 from)
        {
            var at = new Vector2(from.X, from.Z);
            if (Footprint is not { Length: > 0 } hull) return MathF.Max(0, Vector2.Distance(at, Flat) - Radius);
            return Vector2.Distance(at, RockShape.Nearest(hull, at));
        }
    }

    /// <summary>
    /// The rocks' bounds by site id, from the host's rock source.
    /// </summary>
    readonly ConcurrentDictionary<string, RockBounds> _naturalBounds = new(StringComparer.Ordinal);

    /// <summary>
    /// Held while a rock is resolved or restored: workers may ask for the same rock at once and must all get one site, which carries its
    /// owner and town.
    /// </summary>
    readonly Lock _rocksGate = new();

    /// <summary>
    /// Rock lookups for one registry revision. Only the previous dictionary survives a local change, never a chain of old generations.
    /// </summary>
    sealed record CanonicalSites(BuildingRegistry Registry, long Revision, ConcurrentDictionary<string, string>? Previous)
    {
        /// <summary>
        /// The site id by rock id, including those a worker has already verified against the latest edits.
        /// </summary>
        public readonly ConcurrentDictionary<string, string> Ids = new(StringComparer.Ordinal);
    }

    /// <summary>
    /// The cached lookups, shared by all workers at one registry revision.
    /// </summary>
    volatile CanonicalSites? _canonicalSites;

    /// <summary>
    /// The changes since the previous cache. One reader advances the cursor under <see cref="_rocksGate"/> before publishing a new cache.
    /// </summary>
    readonly SiteChanges _rockChanges = new();

    /// <summary>
    /// Whether <paramref name="siteRecord"/> at <paramref name="sitePosition"/> is a zone-saved building duplicating the natural rock of
    /// <paramref name="record"/> at <paramref name="position"/> (an original Kenshi save stores worked foliage rocks in <c>zone.*.zone</c>).
    /// </summary>
    public static bool MatchesRock(string record, Vector3 position, string siteRecord, Vector3 sitePosition) =>
        MatchesRock(record.AsSpan(), position, siteRecord, sitePosition);

    /// <summary>
    /// Span overload of <see cref="MatchesRock(string, Vector3, string, Vector3)"/> (zero-allocation).
    /// </summary>
    public static bool MatchesRock(ReadOnlySpan<char> record, Vector3 position, string siteRecord, Vector3 sitePosition) =>
        siteRecord.AsSpan().SequenceEqual(record)
        && MathF.Abs(sitePosition.X - position.X) <= 2f
        && MathF.Abs(sitePosition.Z - position.Z) <= 2f;

    /// <summary>
    /// The complete, non-destroyed <see cref="BuildSite"/> in <paramref name="world"/> that already stands at the same spot as the natural rock
    /// of <paramref name="record"/> at <paramref name="position"/>; null when none does.
    /// </summary>
    public static BuildSite? BuildingAtRock(World world, ReadOnlySpan<char> record, Vector3 position) =>
        FirstAtRock(world.Buildings.All, record, position);

    /// <summary>
    /// The first match in registry order, over all sites or just the ones that changed.
    /// </summary>
    static BuildSite? FirstAtRock(IReadOnlyList<BuildSite> sites, ReadOnlySpan<char> record, Vector3 position)
    {
        for (int i = 0; i < sites.Count; i++)
        {
            var site = sites[i];
            if (site.Complete && !site.Destroyed && MatchesRock(record, position, site.Record, site.Position))
                return site;
        }
        return null;
    }

    /// <summary>
    /// The world position encoded in a natural rock site id (<see cref="NaturalId"/>); false for any other id.
    /// </summary>
    public static bool TryParseNaturalPosition(string id, out Vector3 position) =>
        TryParseNaturalCoords(id, out _, out position);

    /// <summary>
    /// Parses the record id span and position out of a <see cref="NaturalId"/> without allocating; false for any other id.
    /// </summary>
    static bool TryParseNaturalCoords(string id, out ReadOnlySpan<char> record, out Vector3 position)
    {
        record = default;
        position = default;
        if (!IsNatural(id)) return false;

        int at = id.LastIndexOf('@');
        if (at <= NaturalPrefix.Length) return false;

        var span = id.AsSpan(at + 1);
        int c1 = span.IndexOf(',');
        if (c1 <= 0) return false;
        var rest = span[(c1 + 1)..];
        int c2 = rest.IndexOf(',');
        if (c2 <= 0) return false;
        if (!float.TryParse(span[..c1], NumberStyles.Float, CultureInfo.InvariantCulture, out float x)
            || !float.TryParse(rest[..c2], NumberStyles.Float, CultureInfo.InvariantCulture, out float y)
            || !float.TryParse(rest[(c2 + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out float z))
            return false;

        record = id.AsSpan(NaturalPrefix.Length, at - NaturalPrefix.Length);
        position = new Vector3(x, y, z);
        return true;
    }

    /// <summary>
    /// Canonicalizes a natural rock site id to the matching zone-saved <see cref="BuildSite.Id"/> when <paramref name="world"/> already holds one
    /// at that rock, so clicks, orders, and jobs never split workers across two machines for the same physical rock.
    /// </summary>
    internal string CanonicalSiteId(World world, string id)
    {
        if (!IsNatural(id)) return id;

        var registry = world.Buildings;
        var known = _canonicalSites;
        if (known is null || known.Registry != registry || known.Revision != registry.Revision)
            known = RefreshCanonicalSites(registry);

        if (known.Ids.TryGetValue(id, out var cached)) return cached;

        string resolved = ResolveCanonicalSite(world, known, id);
        known.Ids[id] = resolved;
        return resolved;
    }

    /// <summary>
    /// One worker advances the cache and journal when a lookup first observes a new revision. Sites stand still during parallel reads.
    /// </summary>
    CanonicalSites RefreshCanonicalSites(BuildingRegistry registry)
    {
        lock (_rocksGate)
        {
            var known = _canonicalSites;
            if (known is not null && known.Registry == registry && known.Revision == registry.Revision) return known;

            var previous = _rockChanges.Read(registry) ? known?.Ids : null;
            _canonicalSites = new CanonicalSites(registry, registry.Revision, previous);
            return _canonicalSites;
        }
    }

    /// <summary>
    /// An unchanged match (or no match) survives unless a changed building now stands at the rock. If a candidate changed, check the full
    /// order, including sites that were hidden behind the former first match.
    /// </summary>
    string ResolveCanonicalSite(World world, CanonicalSites known, string id)
    {
        if (!TryParseNaturalCoords(id, out var record, out var position)) return id;

        if (known.Previous is { } previous && previous.TryGetValue(id, out string? cached)
            && !_rockChanges.Ids.Contains(cached) && FirstAtRock(_rockChanges.Sites, record, position) is null)
            return cached;

        return BuildingAtRock(world, record, position)?.Id ?? id;
    }

    /// <summary>
    /// The site id of the rock of BUILDING <paramref name="record"/> at <paramref name="at"/>.
    /// </summary>
    public static string NaturalId(string record, Vector3 at) =>
        string.Create(CultureInfo.InvariantCulture, $"{NaturalPrefix}{record}@{at.X:R},{at.Y:R},{at.Z:R}");

    /// <summary>
    /// Whether a site id names a rock (<see cref="NaturalId"/>).
    /// </summary>
    public static bool IsNatural(string id) => id.StartsWith(NaturalPrefix, StringComparison.Ordinal);

    /// <summary>
    /// The BUILDING of the rock a natural id names (<see cref="NaturalId"/>); null for any other id.
    /// </summary>
    public static string? NaturalRecord(string id)
    {
        int at = id.LastIndexOf('@');
        return IsNatural(id) && at > NaturalPrefix.Length ? id[NaturalPrefix.Length..at] : null;
    }

    /// <summary>
    /// A player site of the registry, else the rock a natural id names, else a town seat or training dummy; null for none.
    /// </summary>
    internal BuildSite? Site(World world, string id) => world.Buildings.Find(id) ?? OwnSite(world, id);

    /// <summary>
    /// The site of an id the registry does not hold: the rock a natural id names, else a town seat or training dummy, else a town building's
    /// machine site; null for none.
    /// </summary>
    BuildSite? OwnSite(World world, string id) => Seat(world, id) ?? Natural(id) ?? TownDummy(world, id) ?? TownWorkSite(id);

    /// <summary>
    /// A machine's resolved site and the revision of the sources that can replace it.
    /// </summary>
    internal sealed record ResolvedSite(long Stamp, BuildSite Site, BuildingRegistry? Registry)
    {
        /// <summary>
        /// A registered building takes precedence over fixtures and natural sites.
        /// </summary>
        internal bool Registered => Registry is not null;

        /// <summary>
        /// A registered site survives unrelated revisions while it is still the exact object the registry holds.
        /// </summary>
        internal bool Current(long buildings, long sites) =>
            Registry is null ? Stamp == sites : Stamp == buildings || Registry.IsCurrent(Site);
    }

    /// <summary>
    /// Counts the changes of this system's own site sources (the rocks' sites and the restored rocks, the training dummies', the town seats' and
    /// the town buildings' machine sites), each counted after it is made; part of <see cref="SiteStamp"/>. Bumped atomically: a lookup from a
    /// think-phase worker can resolve a rock.
    /// </summary>
    long _siteSources;

    /// <summary>
    /// <see cref="Site(World, string)"/> of a machine's site, kept on the machine (<see cref="Machine.Resolved"/>): registered building sites stay
    /// valid until removed or replaced (unaffected by fixture streaming or natural site additions), while own sites stay
    /// valid while <see cref="SiteStamp"/> stands. A site not found is not kept, nor one found while its id's rock may still appear
    /// (<see cref="RockPending"/>): either may resolve otherwise with no source changed.
    /// </summary>
    BuildSite? Site(World world, Machine m)
    {
        long bRev = world.Buildings.Revision;
        if (CurrentSite(world, m) is { } known) return known.Site;

        var registered = world.Buildings.Find(m.Site);
        if (registered is not null)
        {
            m.Resolved = new ResolvedSite(bRev, registered, world.Buildings);
            return registered;
        }

        long stamp = SiteStamp(world);
        var site = OwnSite(world, m.Site);
        if (site is not null && !RockPending(m.Site)) m.Resolved = new ResolvedSite(stamp, site, null);
        return site;
    }

    /// <summary>
    /// Resolves a machine for a cached group, remembering the sites that can appear without a revision change.
    /// </summary>
    internal BuildSite? TrackedSite(World world, Machine machine, List<(Machine, BuildSite?)> pending)
    {
        var site = Site(world, machine);
        if (site is null || RockPending(machine.Site)) pending.Add((machine, site));

        return site;
    }

    /// <summary>
    /// Rechecks only those sites for which the normal site cache cannot guarantee a stable answer.
    /// </summary>
    internal bool PendingSitesUnchanged(World world, List<(Machine, BuildSite?)> pending)
    {
        foreach (var (machine, previous) in pending)
        {
            if (Site(world, machine) != previous) return false;
        }

        return true;
    }

    /// <summary>
    /// The registry's site of a machine, reusing a live registration or a non-registered answer at the current <see cref="SiteStamp"/>.
    /// </summary>
    internal BuildSite? RegisteredSite(World world, Machine m) =>
        CurrentSite(world, m) is { } known ? (known.Registered ? known.Site : null) : world.Buildings.Find(m.Site);

    /// <summary>
    /// Reads the other source counters only for sites outside the building registry.
    /// </summary>
    ResolvedSite? CurrentSite(World world, Machine m)
    {
        if (m.Resolved is not { } known) return null;

        return known.Current(world.Buildings.Revision, known.Registered ? 0 : SiteStamp(world)) ? known : null;
    }

    /// <summary>
    /// The stamp of every source <see cref="Site(World, string)"/> reads: the registry's sites (<see cref="BuildingRegistry.Revision"/>: added,
    /// removed), the fixtures and town seats (<see cref="Locks.FixtureRegistry.IdsRevision"/>) and this system's own (<see cref="_siteSources"/>).
    /// Each counter only grows and is bumped after its change, so the sum differs from any stamp taken before a change.
    /// </summary>
    internal long SiteStamp(World world) => world.Buildings.Revision + world.Fixtures.IdsRevision + Volatile.Read(ref _siteSources);

    /// <summary>
    /// Notes a change of this system's own site sources (<see cref="SiteStamp"/>), after it is made.
    /// </summary>
    void SiteSourcesChanged() => Interlocked.Increment(ref _siteSources);

    /// <summary>
    /// Whether a natural id's rock is not resolved for good: <see cref="Natural"/> does not remember a rock the host's rock source has not placed
    /// yet, so a lookup of the id may answer otherwise later with no site source changed.
    /// </summary>
    bool RockPending(string id) => IsNatural(id) && !_naturalSites.ContainsKey(id);

    /// <summary>
    /// The training dummies' sites by id, made on first use.
    /// </summary>
    readonly ConcurrentDictionary<string, BuildSite> _dummySites = new(StringComparer.Ordinal);

    /// <summary>
    /// A town training dummy (<see cref="Locks.FixtureKind.Training"/>, docs/simulation.md "Production"): like a rock, no BuildSite of the registry,
    /// so it is neither drawn, saved nor built again; a complete site of the town building's owner, made from the fixture once its town has
    /// registered or its camp stands, dropped with it (<see cref="DropGoneDummies"/>). Its machine lives in World.Machines and is not saved.
    /// </summary>
    BuildSite? TownDummy(World world, string id)
    {
        if (_dummySites.TryGetValue(id, out var known)) return known;
        if (world.Fixtures.Find(id) is not { Kind: Locks.FixtureKind.Training } f
            || _db.Find(f.RecordId) is not { Type: FcsRecordType.Building } building)
            return null;

        var site = _dummySites.GetOrAdd(id, new BuildSite
        {
            Id = id,
            Record = f.RecordId,
            Name = building.Name,
            Position = f.Position,
            Rotation = SimRotation.AroundAxis(Vector3.UnitY, f.Yaw),
            Owner = f.Owner,
            Materials = [],
            Complete = true,
        });
        SiteSourcesChanged();
        return site;
    }

    /// <summary>
    /// Drops the sites and machines of the training dummies that stand no more, or that another record or place has the id of (a camp's piece sold
    /// with its home, a camp or a town laid out anew); true when there was one. Serial.
    /// </summary>
    bool DropGoneDummies(World world)
    {
        bool dropped = false;
        foreach (var (id, site) in _dummySites)
        {
            if (world.Fixtures.Find(id) is { Kind: Locks.FixtureKind.Training } f && f.RecordId == site.Record && f.Position == site.Position)
                continue;

            _dummySites.TryRemove(id, out _);
            SiteSourcesChanged();
            world.Machines.Remove(id);
            world.Furniture.Forget(id);
            dropped = true;
        }

        return dropped;
    }

    /// <summary>
    /// The rock a natural id names (<see cref="ParseNatural"/>); with a rock source, one of that BUILDING must stand within a unit of the position.
    /// A rock restored from a save (<see cref="RestoreRock"/>) keeps its owner and town.
    /// </summary>
    BuildSite? Natural(string id)
    {
        if (!IsNatural(id)) return null;
        if (_naturalSites.TryGetValue(id, out var known)) return known;

        lock (_rocksGate)
        {
            return _naturalSites.TryGetValue(id, out known) ? known : ResolveRock(id);
        }
    }

    /// <summary>
    /// The rock of a natural id not remembered yet (<see cref="Natural"/>); the caller holds <see cref="_rocksGate"/>.
    /// </summary>
    BuildSite? ResolveRock(string id)
    {
        if (ParseNatural(id) is not { } site) return RockRemembered(id, null);

        // No rock there is not remembered: the host's rock source may not have placed that zone yet.
        if (_nodes is not null)
        {
            if (RockNear(_nodes, site.Record, site.Position) is not { Record.Length: > 0 } rock) return null;
            _naturalBounds[id] = new RockBounds(rock.Centre ?? rock.Position, rock.Radius, rock.Shape?.Footprint(rock.Transform));
        }

        if (_restoredRocks.TryRemove(id, out var restored)) site = restored;
        return RockRemembered(id, site);
    }

    /// <summary>
    /// Remembers what natural id <paramref name="id"/> resolves to for good (null: no rock) and notes the change (<see cref="SiteSourcesChanged"/>).
    /// </summary>
    BuildSite? RockRemembered(string id, BuildSite? site)
    {
        _naturalSites[id] = site;
        SiteSourcesChanged();
        return site;
    }

    /// <summary>
    /// The first rock of BUILDING <paramref name="record"/> within a unit of <paramref name="at"/>, in the source's order; default (no record) for
    /// none. A loop, not a lambda: <see cref="Natural"/> runs for every site lookup, and a captured local made it allocate on each.
    /// </summary>
    static ResourceNode RockNear(IResourceNodes nodes, string record, Vector3 at)
    {
        var near = nodes.Near(0, at.X, at.Z, 1);
        for (int i = 0; i < near.Count; i++)
        {
            if (near[i].Record == record) return near[i];
        }

        return default;
    }

    /// <summary>
    /// The site a natural id describes, whether or not a rock stands there yet: a BUILDING whose machine is operable, whatever its <c>world
    /// resource mining</c> (0: yield 1). The placer makes the rock building natural (+0xc0) whether or not it has <c>is foliage</c> (<b>Verified</b>,
    /// <c>FUN_1406d2410</c> passes the factory <c>FUN_14057cc70</c> the flag that sets it). Owned by no faction (-1: the original's <c>nofac</c> of
    /// its town NO_TOWN) until a player character works it; complete. Null for an id naming no such BUILDING.
    /// </summary>
    BuildSite? ParseNatural(string id)
    {
        if (!TryParseNaturalCoords(id, out var recordSpan, out var position)) return null;

        string record = recordSpan.ToString();
        if (_db.Find(record) is not { Type: FcsRecordType.Building } building) return null;
        if (Data(record) is not { Operable: true }) return null;

        return new BuildSite { Id = id, Record = record, Name = building.Name, Position = position, Owner = -1, Materials = [],
            Complete = true };
    }

    /// <summary>
    /// The sites of rocks a save restored before the host's rock source placed them, by id: <see cref="Natural"/> takes one when its rock appears.
    /// </summary>
    readonly ConcurrentDictionary<string, BuildSite> _restoredRocks = new(StringComparer.Ordinal);

    /// <summary>
    /// The machine of a worked rock read from a save (docs/formats/save.md "Rock machines"): made empty with the given owner and player town, for
    /// the caller to fill. Null for an id naming no rock, or one that already has a machine.
    /// </summary>
    public Machine? RestoreRock(World world, string id, int owner, int town)
    {
        if (!IsNatural(id) || world.Machines.Find(id) is not null || ParseNatural(id) is not { } site) return null;
        if (BuildingAtRock(world, site.Record, site.Position) is not null) return null;
        if (Create(world, site) is not { } m) return null;

        site.Owner = owner;
        site.Town = town;
        _workedRocks[id] = site;
        lock (_rocksGate)
        {
            _restoredRocks[id] = site;
            _naturalSites.TryRemove(id, out _);
        }

        SiteSourcesChanged();

        world.Machines.Add(m);
        return m;
    }

    /// <summary>
    /// The owner and player town of a worked rock's site, for the save; (-1, 0) for one not resolved yet (a restored rock not placed again).
    /// </summary>
    public (int Owner, int Town) RockClaim(string id) =>
        (_naturalSites.GetValueOrDefault(id) ?? _restoredRocks.GetValueOrDefault(id)) is { } site ? (site.Owner, site.Town) : (-1, 0);

    /// <summary>
    /// The sites of the rocks a player faction has worked since the world began or a save restored, by id. Few among the thousands of rocks
    /// <see cref="_naturalSites"/> remembers. A claim is written by the tick alone; the seats' views read it on workers between ticks.
    /// </summary>
    readonly ConcurrentDictionary<string, BuildSite> _workedRocks = new(StringComparer.Ordinal);

    /// <summary>
    /// The sites of the worked rocks that joined player town <paramref name="town"/> and <paramref name="owner"/> works, placed or restored, in id
    /// order: what a gift of the outpost takes along (docs/simulation.md "Property transfer").
    /// </summary>
    internal IReadOnlyList<BuildSite> RocksOf(int town, int owner)
    {
        List<BuildSite>? rocks = null;
        foreach (var (_, site) in _workedRocks)
        {
            if (site.Town == town && site.Owner == owner) (rocks ??= []).Add(site);
        }

        rocks?.Sort(static (a, b) => string.CompareOrdinal(a.Id, b.Id));
        return rocks ?? (IReadOnlyList<BuildSite>)[];
    }

    /// <summary>
    /// Whether a rock restored from a save still waits for the rock source to place it: its machine is kept, not dropped as a gone site's.
    /// </summary>
    bool RockAwaited(string id) => _restoredRocks.ContainsKey(id);

    /// <summary>
    /// The rocks' resource yields by building instance, read from the resource map on first use.
    /// </summary>
    readonly ConcurrentDictionary<string, float> _naturalYields = new(StringComparer.Ordinal);

    /// <summary>
    /// The richness line of the building <paramref name="instance"/> names (<c>ProductionBuilding::getGUIFertility</c>, function 1 or 27 with a
    /// resource): a machine's yield (a site's, or a town building's <see cref="TownWorkId"/> machine: the slot tests no owner), or a rock's before
    /// it has been mined (no machine yet); null for anything else.
    /// </summary>
    public RichnessView? RichnessOf(World world, string? instance)
    {
        if (instance is null) return null;
        if ((world.Machines.Find(instance) ?? world.Machines.Find(TownWorkPrefix + instance)) is { } m)
        {
            return m.Data is { Function: MachineData.MineFunction or MachineData.NaturalMineFunction, Resource: not 0 and var r }
                ? new(instance, r, m.Yield) { Owner = Natural(instance)?.Owner ?? -1, TownName = TownNameOf(world, Natural(instance)) }
                : null;
        }

        if (Natural(instance) is not { } site || Data(site.Record) is not { Resource: not 0 and var resource } data) return null;
        if (!_naturalYields.TryGetValue(instance, out float y)) _naturalYields[instance] = y = _resources.NodeYield(resource, site.Position);

        // A rock nobody has mined yet: no machine, so nobody works it; whole, no power draw; research counts only for the player's
        // buildings (FUN_14082ec70).
        return new(instance, resource, y)
        {
            Owner = site.Owner,
            TownName = TownNameOf(world, site),
            Efficiency = new(0, data.PowerOperators, 1, 1, data.IsConsumer,
            data.OutputRate * world.Players.UpgradeOf(data.Id, site.Owner).ProductionMult, y)
        };
    }

    /// <summary>
    /// The name of the player town a worked rock joined as the mods' text sources show it (null: none, the original's NO_TOWN, which the panel's
    /// <c>Town:</c> line leaves out).
    /// </summary>
    static string? TownNameOf(World world, BuildSite? site) =>
        site is { Town: not 0 and var number } && world.Buildings.Towns.FirstOrDefault(t => t.Number == number) is { } town
            ? world.ShownName(town)
            : null;
}
