using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Economy;
using Meitou.Data.World;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Population;
using Meitou.Simulation.Saving;
using Meitou.Simulation.Towns;
using Meitou.Simulation.Trading;

namespace Meitou.Simulation.Items;

/// <summary>
/// The loose-item slots of the towns' interiors (docs/game/factions-squads-towns.md "Loose items in buildings"; docs/simulation.md "Ground items"):
/// each ITEM_PLACEMENT_GROUP object of a building's interior layout keeps one item of its group lying at its place. Registered with the town's
/// fixtures (<see cref="RegisterSite"/>) and kept when the town unloads.
/// <list type="bullet">
/// <item>A slot starts empty and due, so it fills as soon as its zone is active. An empty slot whose time has come and whose zone is active gets one
/// item; when that item leaves the ground (picked up, used up), the next is due an int in [<c>min respawn time</c>, <c>max respawn time</c>] game
/// hours later (the original's timer, <b>Verified</b>).</item>
/// <item>A placed item of a type the slot does not keep (<see cref="Kept"/>: a blueprint) is a loose item at once, and the slot is due again after
/// the same timer.</item>
/// <item>The item is a weighted pick from the group's lists (as <see cref="ShopFiller"/>'s); armour's quality is
/// <see cref="CharacterGenerator.QualityOfGrade"/> of a grade rolled from the
/// owner faction's armour chances (the map is <b>Verified</b>, the grade's source an <b>engine</b> reading); a weapon gets a manufacturer from the
/// group's and a model.</item>
/// <item>It lies at the slot laid flat, turned as the slot or at random (<c>random yaw</c>), owned by the building's resident squad leader's faction
/// when a resident squad lives in the building, else ownerless (<see cref="GroundItem.OwnedBy"/>: <c>BuildingItemGroup::spawn</c>
/// <c>FUN_140547ed0</c>, <b>Verified</b> by disassembly).</item>
/// <item>A loaded save's slot takes the item and the due hour its place has in the saved interior (<see cref="SavedPlaces"/>), where a save writes
/// them (<see cref="PlacedItemSave"/>).</item>
/// <item>Engine choices: an empty slot's due hour is also saved as Meitou's own key on its building's state (<see cref="WriteDue"/>), for a
/// building whose interior is not saved, and a slot saved empty waits for it; a slot takes the nearest item lying in it and nearer to it than to
/// another slot of the building (within <see cref="ClaimReach"/>, one of the group's records) instead of a new one, as older Meitou saves have
/// them.</item>
/// </list>
/// Serial phases only (the population's slow-world step).
/// </summary>
public sealed class ItemSlots
{
    /// <summary>
    /// How near a loaded item must lie to a slot (XZ; and within 10 in height) to be taken as its item.
    /// </summary>
    public const float ClaimReach = 2;

    /// <summary>
    /// How near in XZ an item placed in a slot stays to it (<see cref="InSpot"/>). A slot whose saved place holds an item takes a listed one only
    /// this near: it is that place's double of an older Meitou save, which listed every slot's item as a loose one and left the saved place's
    /// item as it was; anything farther off was dropped there.
    /// </summary>
    const float SpotReach = 0.1f;

    /// <summary>
    /// How far above or below its slot an item in its spot may lie: a long weapon leaning on a rack has its middle up to 15.3 above the slot
    /// (<b>Observed</b>, a town's weapon racks).
    /// </summary>
    const float SpotHeight = 20;

    /// <summary>
    /// How near in 3D an unclaimed saved item must lie to an inactive layout's slot to count as a leftover of that layout and be dropped.
    /// </summary>
    const float OrphanReach = 0.1f;

    /// <summary>
    /// Horizontal reach round a building's origin for the orphan-slot check (larger than any building's interior).
    /// </summary>
    const float OrphanBuildingReach = 250;

    /// <summary>
    /// Meitou's save key of an empty slot's due hour, then the slot's number in its building (<c>item3</c>): a float of the absolute game hour its
    /// next item is due, in the building's GAMESTATE_BUILDING. The original keeps it in the interior's own group record (<see cref="SavedPlaces"/>)
    /// and drops this key when it saves (<b>Observed</b>), so a building that has one was saved last by Meitou.
    /// </summary>
    internal const string DueKey = "meitou slot due ";

    /// <summary>
    /// One loose-item slot.
    /// </summary>
    sealed class Slot
    {
        /// <summary>
        /// The slot's id (its building key, then <c>/item</c> and its number).
        /// </summary>
        public required string Id;
        /// <summary>
        /// The ITEM_PLACEMENT_GROUP record it draws from.
        /// </summary>
        public required string GroupId;
        /// <summary>
        /// Where its item lies.
        /// </summary>
        public Vector3 Position;
        /// <summary>
        /// The slot's turn, for an item laid without a random yaw.
        /// </summary>
        public float Yaw;
        /// <summary>
        /// The zone it stands in (it fills while that zone is active).
        /// </summary>
        public ZoneCoordinate Zone;
        /// <summary>
        /// The town site index the slot's building belongs to (-1 when not a placed town site); derived, not hashed.
        /// </summary>
        public int Site = -1;
        /// <summary>
        /// The building's faction, used to fetch the vendor table and roll armour/weapon grade; loose-item theft ownership comes from the building's
        /// live resident squad (<see cref="ItemOwner"/>).
        /// </summary>
        public int Owner;
        /// <summary>
        /// The ground item (<see cref="GroundItems"/> id) filling it; -1: empty.
        /// </summary>
        public int Item = -1;
        /// <summary>
        /// The game hour the next item is due.
        /// </summary>
        public double DueAt;
        /// <summary>
        /// How many items it has made (the rolls' key).
        /// </summary>
        public int Made;
        /// <summary>
        /// The group's table for the owner, fetched on the first fill and kept (<c>FUN_140547e10</c> stores it in the slot, <b>Verified</b>): later
        /// fills draw from it without a fetch, so what they take comes back only when another draw fetches it.
        /// </summary>
        public VendorTable? Table;
        /// <summary>
        /// True when an item was claimed or placed while its building's resident platoon was still unloaded, activating or being repopulated by a town
        /// override, so <see cref="Step"/> re-checks resident ownership until the residents finish loading.
        /// </summary>
        public bool OwnerPending;
    }

    /// <summary>
    /// Every slot, in registration order.
    /// </summary>
    readonly List<Slot> _all = [];
    /// <summary>
    /// The town sites registered.
    /// </summary>
    readonly HashSet<int> _sites = [];
    /// <summary>
    /// The placement groups by record id (null: not one, or empty).
    /// </summary>
    readonly Dictionary<string, ItemPlacementGroup?> _groups = new(StringComparer.Ordinal);
    /// <summary>
    /// The loose-item slots of the layouts asked for so far (<see cref="GroupsOf"/>).
    /// </summary>
    readonly Dictionary<GameRecord, List<LayoutItem>> _layoutGroups = new(ReferenceEqualityComparer.Instance);
    /// <summary>
    /// The ground items lying in a slot, as of <see cref="_seenRevision"/>.
    /// </summary>
    readonly HashSet<int> _lying = [];
    /// <summary>
    /// The ground items' revision <see cref="_lying"/> was taken at (-1: never).
    /// </summary>
    long _seenRevision = -1;

    /// <summary>
    /// The owner of each building with slots waiting for one, as this step found it (<see cref="OwnerNow"/>).
    /// </summary>
    readonly Dictionary<string, int> _ownersNow = new(StringComparer.Ordinal);
    /// <summary>
    /// Whether each such building's residents may still come, as this step found it (<see cref="AwaitsResidents"/>).
    /// </summary>
    readonly Dictionary<string, bool> _awaiting = new(StringComparer.Ordinal);

    /// <summary>
    /// The places of the loaded save's interiors, for the slots registered later (null: no save).
    /// </summary>
    internal SavedPlaces? SavedPlaces { get; set; }

    /// <summary>
    /// How many slots there are.
    /// </summary>
    public int Count => _all.Count;
    /// <summary>
    /// How many slots hold an item.
    /// </summary>
    public int Filled => _all.Count(s => s.Item >= 0);

    /// <summary>
    /// The run-time name of the building whose slot <paramref name="slot"/> is (its id up to <c>/item</c>); null for none.
    /// </summary>
    public static string? BuildingOf(string? slot) => slot?.LastIndexOf("/item", StringComparison.Ordinal) is > 0 and var end ? slot[..end] : null;

    /// <summary>
    /// How many item slots the building with run-time name <paramref name="buildingKey"/> has and how many hold an item.
    /// </summary>
    public (int Total, int Filled) OfBuilding(string buildingKey)
    {
        string prefix = buildingKey + "/item";
        int total = 0, filled = 0;
        foreach (var s in _all)
            if (s.Id.StartsWith(prefix, StringComparison.Ordinal))
            {
                total++;
                if (s.Item >= 0) filled++;
            }
        return (total, filled);
    }

    /// <summary>
    /// Enables simulation sub-span diagnostics when <c>MEITOU_SIM_DIAG=1</c>.
    /// </summary>
    static readonly bool SimDiag = Environment.GetEnvironmentVariable("MEITOU_SIM_DIAG") == "1";

    /// <summary>
    /// Registers the slots of a town's buildings once, binding the loaded items lying in them and dropping unclaimed saved items left at an inactive
    /// layout's exact slot positions (e.g. a save whose building layouts changed).
    /// </summary>
    public void RegisterSite(World world, PopulationData data, int site)
    {
        if (site < 0 || site >= data.Sites.Count || !_sites.Add(site)) return;

        long t0 = SimDiag ? Stopwatch.GetTimestamp() : 0;
        int before = _all.Count;

        // What each building would look for in the whole world's lists, found once for the town.
        var town = data.Sites[site];
        var slotted = _all.Where(s => s.Site == site).Select(s => BuildingOf(s.Id)!).ToHashSet(StringComparer.Ordinal);
        var near = LooseNear(world, world.GroundItems.All, town.Buildings.SelectMany(b => b.ItemSlots).Select(s => s.Position));
        var residents = Crime.CrimeSystem.ResidentSquadsOf(world, town);
        bool laidAny = false;
        foreach (var b in town.Buildings)
        {
            if (slotted.Contains(b.Key)) continue;

            if (AddSlots(world, data, site, b, Crime.CrimeSystem.ResidentMark(world, residents.GetValueOrDefault(b.Key)).Faction, near))
                laidAny = true;
        }

        if (laidAny) world.Saved?.ResolveOwners(world);

        DropOrphanedSlotItems(world, data, town);
        if (SimDiag)
        {
            double totalMs = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"simdiag   itemslots.reg tick={world.Tick} site={site}({town.Town.Name}) added={_all.Count - before} total={_all.Count} ms={totalMs:F2}"));
        }
    }

    /// <summary>
    /// Removes unclaimed saved ground items lying at an exact slot position of another interior layout of a town building (or of a ruined building's
    /// layouts): items left floating in mid-air after a building's layout changed or it was ruined before the town registered. Skips emptied
    /// (player-bought) houses and items already claimed by an active slot.
    /// </summary>
    void DropOrphanedSlotItems(World world, PopulationData data, TownSite town)
    {
        if (world.Fixtures.Saved is null || data.Layouts is null) return;

        var zones = town.Buildings.Select(b => b.Zone).ToHashSet();
        var unclaimed = world.GroundItems.All
            .Where(g => zones.Contains(WorldLayout.ZoneOf(g.Position.X, g.Position.Z)) && IsLoose(g))
            .ToList();
        if (unclaimed.Count == 0) return;

        var taken = new HashSet<int>();
        foreach (var b in town.Buildings) DropOrphansOfBuilding(world, data, b, unclaimed, taken);
    }

    /// <summary>
    /// Drops items from <paramref name="unclaimed"/> lying at an exact slot of an inactive interior layout of <paramref name="b"/>.
    /// </summary>
    void DropOrphansOfBuilding(World world, PopulationData data, TownBuilding b, List<GroundItem> unclaimed, HashSet<int> taken)
    {
        if (world.Fixtures.IsEmptied(b.Key) || b.Resolved is not { } resolved || b.InteriorLayouts.Count == 0
            || data.Db.Find(b.BuildingId) is not { } record) return;

        var origin = resolved.Position;
        var near = unclaimed
            .Where(g => !taken.Contains(g.Id)
                && Vector2.DistanceSquared(new(g.Position.X, g.Position.Z), new(origin.X, origin.Z)) <= OrphanBuildingReach * OrphanBuildingReach)
            .ToList();
        if (near.Count == 0) return;

        string active = world.Fixtures.IsDestroyed(b) ? "" : b.LayoutName(exterior: false);
        foreach (string name in b.InteriorLayouts)
        {
            if (name == active || data.Layouts!.Find(record, name, exterior: false) is not { } layout) continue;

            DropOrphansOfLayout(world, data, resolved, layout, near, taken);
        }
    }

    /// <summary>
    /// The loose-item slots of <paramref name="layout"/> (<see cref="BuildingLayouts.ItemGroups"/>), listed once: many buildings share a layout.
    /// </summary>
    List<LayoutItem> GroupsOf(BuildingLayouts layouts, GameRecord layout)
    {
        if (!_layoutGroups.TryGetValue(layout, out var groups)) _layoutGroups[layout] = groups = [.. layouts.ItemGroups(layout)];

        return groups;
    }

    /// <summary>
    /// Drops items from <paramref name="near"/> matching an item-placement slot of <paramref name="layout"/> on <paramref name="resolved"/>.
    /// </summary>
    void DropOrphansOfLayout(World world, PopulationData data, ResolvedBuilding resolved, GameRecord layout, List<GroundItem> near,
        HashSet<int> taken)
    {
        foreach (var groupItem in GroupsOf(data.Layouts!, layout))
        {
            if (Group(data.Db, groupItem.Building.StringId) is not { } group) continue;

            var at = BuildingLayouts.Place(resolved.Position, resolved.Placement.Rotation, groupItem).Position;
            foreach (var g in near)
            {
                if (taken.Contains(g.Id) || Vector3.DistanceSquared(g.Position, at) > OrphanReach * OrphanReach) continue;
                if (!group.Items.Entries.Any(e => e.Id == g.Item.Record && Kept(e.Type))) continue;

                world.GroundItems.Take(g.Id);
                taken.Add(g.Id);
            }
        }
    }

    /// <summary>
    /// A building of a registered town laid out afresh (a town override's residents, <see cref="PopulationData.Relay"/>): its old slots go with the
    /// items lying in them, and its new layout's come.
    /// </summary>
    public void RelayBuilding(World world, PopulationData data, int site, TownBuilding old, TownBuilding relaid)
    {
        if (!_sites.Contains(site)) return;
        EmptyBuilding(world, old);
        AddBuilding(world, data, site, relaid);
    }

    /// <summary>
    /// A building added to a registered town while the world runs (<see cref="TownEdits.Place"/>): its slots, as <see cref="RegisterSite"/> makes a
    /// loaded one's. A town not registered yet takes them when it is.
    /// </summary>
    internal void PlaceBuilding(World world, PopulationData data, int site, TownBuilding b)
    {
        if (_sites.Contains(site)) AddBuilding(world, data, site, b);
    }

    /// <summary>
    /// A building taken out of a town (<see cref="TownEdits.Clear"/>): its slots go; the items lying in them stay on the ground.
    /// </summary>
    internal void RemoveBuilding(TownBuilding b)
    {
        if (b.ItemSlots.Count == 0) return;
        var ids = b.ItemSlots.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        _all.RemoveAll(s => ids.Contains(s.Id));
    }

    /// <summary>
    /// Adds the slots of building <paramref name="b"/> of <paramref name="site"/> once (none for an emptied house or a ruin), recording the
    /// building's faction for vendor-table rolls while loose-item ownership follows the building's live resident squad (<see cref="ItemOwner"/>).
    /// </summary>
    void AddBuilding(World world, PopulationData data, int site, TownBuilding b)
    {
        if (b.ItemSlots.Count == 0 || _all.Any(s => s.Id.StartsWith(b.Key + "/item", StringComparison.Ordinal))) return;

        if (AddSlots(world, data, site, b, ItemOwner(world, b.Key), world.GroundItems.All)) world.Saved?.ResolveOwners(world);
    }

    /// <summary>
    /// <see cref="AddBuilding"/> for a building without slots yet; <paramref name="itemOwner"/>: the owner of its loose items
    /// (<see cref="ItemOwner"/>); <paramref name="items"/>: the ground items its slots may take, at least every loose one near it.
    /// </summary>
    bool AddSlots(World world, PopulationData data, int site, TownBuilding b, int itemOwner, IReadOnlyList<GroundItem> items)
    {
        if (b.ItemSlots.Count == 0 || world.Fixtures.IsEmptied(b.Key)   // a bought house has none (EmptyBuilding)
            || world.Fixtures.IsDestroyed(b)) return false;   // nor a ruin, whose interior's item groups went with it

        int townFaction = data.FactionOfSite(site);
        int owner = data.LevelOwnerOf(b, townFaction);
        owner = world.Fixtures.PropertyOwner(b.Key) ?? owner;
        List<GroundItem>? loose = null;
        bool laidAny = false;

        // A house furnished anew has new item groups.
        var saved = world.Fixtures.IsRebuilt(b.Key) ? null : world.Fixtures.Saved?.GetValueOrDefault(b.Key);
        bool keepSavedPlaces = saved is not null && FurnitureInventorySave.Keeps(saved.Ints);
        foreach (var s in b.ItemSlots)
        {
            if (Group(data.Db, s.GroupId) is not { } group) continue;
            var slot = new Slot
            {
                Id = s.Id,
                GroupId = s.GroupId,
                Position = s.Position,
                Yaw = TownBuildings.YawOf(s.Rotation),
                Site = site,
                Owner = owner,
                Zone = WorldLayout.ZoneOf(s.Position.X, s.Position.Z),
            };

            var place = keepSavedPlaces ? SavedPlaces?.Take(world, saved!, s) : null;

            // A slot saved empty waits until its saved hour and takes no item lying near it (that item is a neighbouring slot's).
            if (saved is not null && saved.Floats.TryGetValue(DueKey + s.Id[(b.Key.Length + 1)..], out float due))
            {
                slot.DueAt = WaitUntil(world, group, due);
            }
            else if (Lying(loose ??= LooseNear(world, items, b.ItemSlots.Select(p => p.Position)), slot, group, b,
                place?.Item is null ? ClaimReach : SpotReach) is { } found)
            {
                FillSaved(world, slot, found, itemOwner, b);
                loose.RemoveAll(g => g.Id == found);   // the list's record still shows it in no slot
            }
            else if (place?.Item is { } held && GroundItemSave.Lay(world, data, held) is { } laid)
            {
                FillSaved(world, slot, laid, itemOwner, b);
                laidAny = true;
            }
            else if (place is not null)
            {
                slot.DueAt = WaitUntil(world, group, place.RespawnTime);
            }

            _all.Add(slot);
        }

        return laidAny;
    }

    /// <summary>
    /// The hour a slot saved empty is due: its saved one, at most the longest respawn time from now.
    /// </summary>
    static double WaitUntil(World world, ItemPlacementGroup group, float due) =>
        Math.Min(due, world.GameHours + Math.Max(group.MaxRespawnHours, group.MinRespawnHours));

    /// <summary>
    /// Puts the loaded ground item <paramref name="item"/> in <paramref name="slot"/>, owned by <paramref name="itemOwner"/>
    /// (<see cref="ItemOwner"/>), else by the owner the save gave it.
    /// </summary>
    static void FillSaved(World world, Slot slot, int item, int itemOwner, TownBuilding b)
    {
        int owner = itemOwner >= 0 ? itemOwner : world.GroundItems.Find(item)?.OwnedBy ?? -1;
        world.GroundItems.Claim(item, slot.Id, owner);
        slot.Item = item;
        slot.OwnerPending = owner < 0 && !string.IsNullOrEmpty(world.Fixtures.ResidentsTemplate(b));
    }

    /// <summary>
    /// A town house the player bought loses its slots and the items lying in them (the original's purchase destroys the interior's item groups,
    /// <c>FUN_14054f4d0</c>, and a group going destroys the item it still holds, <c>FUN_14054a600</c>); an item taken out of its slot already stays
    /// where it is.
    /// </summary>
    public void EmptyBuilding(World world, TownBuilding building)
    {
        var ids = building.ItemSlots.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var slot in _all)
            if (ids.Contains(slot.Id) && slot.Item >= 0) world.GroundItems.Take(slot.Item);
        _all.RemoveAll(s => ids.Contains(s.Id));
    }

    /// <summary>
    /// Transfers a building's slots to <paramref name="owner"/> for later vendor-table rolls, and updates items lying in them: a played human faction
    /// (building takeover or clan property transfer) claims the items directly, while an NPC town override assigns live resident ownership (or marks
    /// <see cref="Slot.OwnerPending"/> when replacement residents have not spawned yet).
    /// </summary>
    public void TransferBuilding(World world, TownBuilding building, int owner)
    {
        var ids = building.ItemSlots.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        bool human = world.Players.IsPlayed(owner);
        int itemOwner = human ? owner : ItemOwner(world, building.Key);
        bool pendingResidents = !human && itemOwner < 0 && !string.IsNullOrEmpty(world.Fixtures.ResidentsTemplate(building));
        foreach (var slot in _all)
        {
            if (!ids.Contains(slot.Id)) continue;
            slot.Owner = owner;
            slot.OwnerPending = pendingResidents && slot.Item >= 0;
            if (slot.Item >= 0) world.GroundItems.Claim(slot.Item, slot.Id, itemOwner);
        }
    }

    /// <summary>
    /// Whether <paramref name="building"/> in <paramref name="s"/>'s town still has an unloaded/activating resident platoon or a town load/override in
    /// flight whose residents may claim the slot's loose item once spawned.
    /// </summary>
    static bool HasPendingResidents(World world, PopulationData data, Slot s, string? building)
    {
        if (building is null || s.Site < 0 || s.Site >= data.Sites.Count) return false;
        if (world.SystemOf<PopulationSystem>() is { } pop
            && (pop.StatusOf(s.Site) != SiteStatus.Loaded || pop.OverridePending(s.Site)))
            return true;

        var site = data.Sites[s.Site];
        foreach (var p in world.Platoons.All)
        {
            if (p.Origin != s.Site || p.State is not (PlatoonState.Unloaded or PlatoonState.Activating) || (p.Dead && !p.Regenerate))
                continue;
            if (PopulationSystem.HomeOf(world, p, site)?.Key == building) return true;
        }

        return false;
    }

    /// <summary>
    /// <see cref="ItemOwner"/> of a building with slots waiting for an owner, looked up once a step for all of them: each asks every squad.
    /// </summary>
    int OwnerNow(World world, string building)
    {
        if (!_ownersNow.TryGetValue(building, out int owner)) _ownersNow[building] = owner = ItemOwner(world, building);

        return owner;
    }

    /// <summary>
    /// <see cref="HasPendingResidents"/> of such a building (<see cref="OwnerNow"/>), once a step too.
    /// </summary>
    bool AwaitsResidents(World world, PopulationData data, Slot s, string building)
    {
        if (!_awaiting.TryGetValue(building, out bool awaits)) _awaiting[building] = awaits = HasPendingResidents(world, data, s, building);

        return awaits;
    }

    /// <summary>
    /// The faction owning loose items in <paramref name="building"/> (<c>BuildingItemGroup::spawn</c> <c>FUN_140547ed0</c>, <b>Verified</b> by
    /// disassembly: reads the building's residents handle <c>+0xd0</c>, resolves its squad leader and sets <c>ownedby</c>, leaving items ownerless
    /// when nobody lives there): the building's resident squad leader's faction (<see cref="Crime.CrimeSystem.ResidentMark"/>), or -1 when nobody
    /// lives there.
    /// </summary>
    static int ItemOwner(World world, string? building) =>
        building is null ? -1 : Crime.CrimeSystem.ResidentMark(world, building).Faction;

    /// <summary>
    /// Whether <paramref name="g"/> is a loaded ground item in no slot.
    /// </summary>
    static bool IsLoose(GroundItem g) => g.Slot is null && g.Item.Saved is not null;

    /// <summary>
    /// The loose ones (<see cref="IsLoose"/>) of the ground items <paramref name="items"/> that lie within <see cref="ClaimReach"/> in XZ of the box
    /// round <paramref name="slots"/> (the places of a building's slots, or a town's), in the order of the list: every one <see cref="Lying"/> can
    /// pick for them, without a look at the whole world's items for each slot.
    /// </summary>
    static List<GroundItem> LooseNear(World world, IReadOnlyList<GroundItem> items, IEnumerable<Vector3> slots)
    {
        var min = new Vector2(float.MaxValue);
        var max = new Vector2(float.MinValue);
        foreach (var slot in slots)
        {
            var at = new Vector2(slot.X, slot.Z);
            min = Vector2.Min(min, at);
            max = Vector2.Max(max, at);
        }

        // A little past the reach, for the rounding of the box's edges.
        const float reach = ClaimReach + 1;
        var near = new List<GroundItem>();
        for (int i = 0; i < items.Count; i++)
        {
            var g = items[i];
            if (g.Position.X < min.X - reach || g.Position.X > max.X + reach) continue;
            if (g.Position.Z < min.Y - reach || g.Position.Z > max.Y + reach) continue;
            if (!IsLoose(g)) continue;

            // Asked again: a building before this one may have claimed it since the list was made.
            if (world.GroundItems.Find(g.Id) is { Slot: null }) near.Add(g);
        }

        return near;
    }

    /// <summary>
    /// The nearest of the <paramref name="loose"/> ground items (<see cref="LooseNear"/>), of a record the group keeps, lying in
    /// <paramref name="slot"/>: one in its spot (<see cref="InSpot"/>), else one within <paramref name="reach"/> in XZ and 10 in height; the first
    /// found on a tie; null: none. An item another slot of the building <paramref name="b"/> has more right to
    /// (<see cref="BelongsToAnother"/>) is not taken.
    /// </summary>
    static int? Lying(List<GroundItem> loose, Slot slot, ItemPlacementGroup group, TownBuilding b, float reach)
    {
        int? nearest = null;
        var best = (Aside: true, Distance: float.MaxValue);

        foreach (var g in loose)
        {
            if (g.Slot is not null || g.Item.Saved is null) continue;

            bool inSpot = InSpot(g.Position, slot.Position);
            if (!inSpot && (MathF.Abs(g.Position.Y - slot.Position.Y) > 10 || DistanceSquaredXZ(g.Position, slot.Position) > reach * reach)) continue;

            var rank = (Aside: !inSpot, Distance: Vector3.DistanceSquared(g.Position, slot.Position));
            if (rank.CompareTo(best) >= 0 || !group.Items.Entries.Any(e => e.Id == g.Item.Record && Kept(e.Type))) continue;
            if (b.ItemSlots.Any(o => o.Id != slot.Id && BelongsToAnother(g.Position, rank, o.Position))) continue;

            nearest = g.Id;
            best = rank;
        }

        return nearest;
    }

    /// <summary>
    /// Whether an item at <paramref name="item"/> is rather the one of the slot at <paramref name="other"/> than of the slot it has
    /// <paramref name="rank"/> for: it lies in that one's spot alone, or nearer to it in 3D. Slots lie closer together than the reach (two shelf
    /// spots of the Hub's bar 1.6 apart, <b>Observed</b>) and shelves stand above one another, so an emptied slot must not take its neighbour's.
    /// </summary>
    static bool BelongsToAnother(Vector3 item, (bool Aside, float Distance) rank, Vector3 other) =>
        (!InSpot(item, other), Vector3.DistanceSquared(item, other)).CompareTo(rank) < 0;

    /// <summary>
    /// Whether an item at <paramref name="item"/> lies where one placed in the slot at <paramref name="slot"/> does: in the slot's X and Z, at the
    /// height its shape gives it.
    /// </summary>
    static bool InSpot(Vector3 item, Vector3 slot) =>
        DistanceSquaredXZ(item, slot) <= SpotReach * SpotReach && MathF.Abs(item.Y - slot.Y) <= SpotHeight;

    /// <summary>
    /// The squared distance of two places in XZ.
    /// </summary>
    static float DistanceSquaredXZ(Vector3 a, Vector3 b) => Vector2.DistanceSquared(new(a.X, a.Z), new(b.X, b.Z));

    /// <summary>
    /// A registered slot as a save writes it: its id and place, the item lying in it (null: none) and the hour the next one is due.
    /// </summary>
    internal readonly record struct Held(string Id, string GroupId, Vector3 Position, GroundItem? Item, double DueAt);

    /// <summary>
    /// The registered slots of each building, in the order they were registered: a slot whose item has left the ground but which
    /// <see cref="Step"/> has not seen yet counts as empty, due as the step would make it.
    /// </summary>
    internal IEnumerable<IGrouping<string, Held>> ByBuilding(World world)
    {
        var lying = world.GroundItems.All
            .Where(g => g.Slot is not null)
            .ToDictionary(g => g.Id);
        Held State(Slot s)
        {
            var item = s.Item >= 0 ? lying.GetValueOrDefault(s.Item) : null;
            return new Held(s.Id, s.GroupId, s.Position, item, item is null && s.Item >= 0 ? NextDue(world, _groups[s.GroupId]!, s) : s.DueAt);
        }

        return _all.Select(State).GroupBy(s => BuildingOf(s.Id)!, StringComparer.Ordinal);
    }

    /// <summary>
    /// Writes each registered building's empty slots' due hours into its saved state (<see cref="DueKey"/>), in place of the keys it had. A building
    /// with no slot registered this session keeps the keys of the save it was loaded from.
    /// </summary>
    public void WriteDue(World world, IReadOnlyDictionary<string, FcsRecord> buildings)
    {
        foreach (var slots in ByBuilding(world))
        {
            if (!buildings.TryGetValue(slots.Key, out var state)) continue;

            var stale = state.Floats.Keys
                .Where(k => k.StartsWith(DueKey, StringComparison.Ordinal))
                .ToList();
            foreach (var key in stale) state.Floats.Remove(key);

            foreach (var s in slots)
            {
                if (s.Item is null) state.Floats[DueKey + s.Id[(slots.Key.Length + 1)..]] = (float)Math.Max(s.DueAt, 0);
            }
        }
    }

    /// <summary>
    /// The placement group of record <paramref name="id"/>, cached; null when it is not one or has no items.
    /// </summary>
    ItemPlacementGroup? Group(GameDatabase db, string id)
    {
        if (!_groups.TryGetValue(id, out var group))
            _groups[id] = group = db.Find(id) is { Type: FcsRecordType.ItemPlacementGroup } r
                    && ItemPlacementGroup.From(db, r) is { Items.Entries.Count: > 0 } g ? g : null;
        return group;
    }

    /// <summary>
    /// The slots of a building start again: any item lying in one is removed from the ground, its cached vendor table is dropped, and it is
    /// filled immediately when its zone is active (else left due for the next step). Used when a boss respawns in its home building.
    /// </summary>
    public void ResetBuilding(World world, PopulationData data, TownBuilding building)
    {
        if (building.ItemSlots.Count == 0) return;

        string prefix = building.Key + "/item";
        var active = world.ActiveZones;
        foreach (var slot in _all)
        {
            if (!slot.Id.StartsWith(prefix, StringComparison.Ordinal)) continue;

            if (slot.Item >= 0)
            {
                world.GroundItems.Take(slot.Item);
                slot.Item = -1;
            }

            slot.Table = null;
            slot.DueAt = double.MinValue;
            if (active is not null && active.Contains(slot.Zone)) Fill(world, data, slot);
        }
    }

    /// <summary>
    /// The slots of a zone start again: empty and due (a replaced town's zone, whose ITEM_PLACEMENT_GROUP states the original drops). Their items are
    /// the caller's to remove.
    /// </summary>
    public void ResetZone(ZoneCoordinate zone)
    {
        SavedPlaces?.Forget(zone);
        foreach (var s in _all)
            if (s.Zone == zone) (s.Item, s.DueAt) = (-1, double.MinValue);
    }

    /// <summary>
    /// Empties the slots whose item left the ground and fills the due ones in active zones.
    /// </summary>
    public void Step(World world, PopulationData data)
    {
        if (_all.Count == 0 || world.ActiveZones is not { } active) return;
        if (_seenRevision != world.GroundItems.Revision)
        {
            _lying.Clear();
            foreach (var g in world.GroundItems.All)
                if (g.Slot is not null) _lying.Add(g.Id);
            foreach (var s in _all)
            {
                if (s.Item < 0 || _lying.Contains(s.Item)) continue;
                s.Item = -1;
                s.DueAt = NextDue(world, Group(data.Db, s.GroupId)!, s);
            }
        }
        _ownersNow.Clear();
        _awaiting.Clear();
        foreach (var s in _all)
        {
            if (s.OwnerPending)
            {
                if (s.Item < 0 || BuildingOf(s.Id) is not { } building)
                {
                    s.OwnerPending = false;
                }
                else if (OwnerNow(world, building) is >= 0 and var liveOwner)
                {
                    world.GroundItems.Claim(s.Item, s.Id, liveOwner);
                    s.OwnerPending = false;
                }
                else if (active.Contains(s.Zone) && !AwaitsResidents(world, data, s, building))
                {
                    s.OwnerPending = false;
                }
            }

            if (s.Item < 0 && world.GameHours >= s.DueAt && active.Contains(s.Zone)) Fill(world, data, s);
        }
        _seenRevision = world.GroundItems.Revision;
    }

    /// <summary>
    /// When an emptied slot is due again: now plus a whole number of hours in the group's [min, max] respawn hours (<c>FUN_140549e60</c>).
    /// </summary>
    static double NextDue(World world, ItemPlacementGroup group, Slot s)
    {
        int lo = Math.Max(group.MinRespawnHours, 0), hi = Math.Max(group.MaxRespawnHours, lo);
        return world.GameHours + lo + Rng.Int(Rng.Hash(world.Seed, Rng.StableHash(s.Id), RngPurpose.Loot, (ulong)s.Made << 1 | 1), hi - lo + 1);
    }

    /// <summary>
    /// The item types a slot keeps while they lie in it (<c>FUN_140549e60</c>, <b>Verified</b>): ITEM, WEAPON, ARMOUR, CONTAINER, NEST_ITEM,
    /// MAP_ITEM, CROSSBOW, LIMB_REPLACEMENT. Any other (a BLUEPRINT) is let go at once: the slot is due again after the respawn time whether or not
    /// the item still lies there.
    /// </summary>
    static bool Kept(FcsRecordType type) => type is FcsRecordType.Item or FcsRecordType.Weapon or FcsRecordType.Armour or FcsRecordType.Container
            or FcsRecordType.NestItem
        or FcsRecordType.MapItem or FcsRecordType.Crossbow or FcsRecordType.LimbReplacement;

    /// <summary>
    /// Puts a new item from the group's pick in slot <paramref name="s"/>, or makes it due again when the pick gives none or a loose item.
    /// </summary>
    void Fill(World world, PopulationData data, Slot s)
    {
        var group = Group(data.Db, s.GroupId)!;
        var rng = new RandomStream(world.Seed, Rng.StableHash(s.Id) ^ ((ulong)s.Made << 40), RngPurpose.Loot);
        s.Made++;
        s.Table ??= world.VendorTables.Fetch(data, group.Items, s.Owner);
        var (item, type, noMaker) = Roll(data, group.Items, s.Table, s.Owner, ref rng);
        if (item is null)
        {
            // The data cannot make it: try again later; a weapon with no usable manufacturer is tried again on the next update (FUN_1409540d0,
            // Verified).
            if (!noMaker) s.DueAt = world.GameHours + Math.Max(group.MinRespawnHours, 1);
            return;
        }

        float yaw = group.RandomYaw ? rng.NextFloat() * MathF.Tau : s.Yaw;
        bool kept = Kept(type);
        string? building = BuildingOf(s.Id);
        int itemOwner = ItemOwner(world, building);
        int placed = world.GroundItems.Place(item, s.Position, yaw, kept ? s.Id : null, itemOwner);
        if (kept)
        {
            s.Item = placed;
            s.OwnerPending = itemOwner < 0 && HasPendingResidents(world, data, s, building);
        }
        else s.DueAt = NextDue(world, group, s);
    }

    /// <summary>
    /// One item of an item list as the original's pick makes it (<c>FUN_1409540d0</c>): a weighted entry of the list's <paramref name="table"/>,
    /// the grade's quality for armour (from <paramref name="owner"/>'s faction), a weapon's manufacturer and model; a blueprint or map made leaves
    /// the table (<see cref="VendorTable.Take"/>, <b>Verified</b>). Null (with the entry's type, ITEM for an empty table) when the table is empty,
    /// the data cannot make it, or a weapon has no usable manufacturer (<c>NoMaker</c>).
    /// </summary>
    public static (ItemInstance? Item, FcsRecordType Type, bool NoMaker) Roll(PopulationData data, VendorList list, VendorTable table, int owner,
        ref RandomStream rng)
    {
        if (table.Entries.Count == 0) return (null, FcsRecordType.Item, false);

        var entry = ShopFiller.Pick(table.Entries, ref rng);   // one entry is taken with no draw
        var faction = (uint)owner < (uint)data.Factions.Count ? data.Db.Find(data.FactionRecord(owner).Id) : null;

        // The original hands every pick the grade's quality (FUN_140580750, Verified): it becomes the level of armour, crossbows and limbs; what it
        // does to a plain ITEM is Unknown (none here).
        float quality = CharacterGenerator.QualityOfGrade(ShopFiller.Grade(faction, ref rng));
        if (entry.Type is not (FcsRecordType.Armour or FcsRecordType.Crossbow or FcsRecordType.LimbReplacement))
            quality = 0;
        if (data.Items.Create(entry.Id, 1, quality) is not { } item) return (null, entry.Type, false);
        if (item.Type is FcsRecordType.Blueprint or FcsRecordType.MapItem) table.Take(entry);
        if (entry.Type != FcsRecordType.Weapon) return (item, entry.Type, false);
        if (ShopFiller.Maker(list, data.Db, ref rng) is not { } made) return (null, entry.Type, true);
        item.CompanyId = made.Maker.StringId;
        item.MaterialId = made.Model ?? "";
        item.Level = made.Level;
        return (item, entry.Type, false);
    }

    /// <summary>
    /// Adds each slot's item, due hour and count made to the world hash.
    /// </summary>
    public void Hash(ref StateHasher h)
    {
        h.Add(_all.Count);
        foreach (var s in _all)
        {
            h.Add(s.Item);
            h.Add(s.DueAt);
            h.Add(s.Made);
            if (s.OwnerPending) h.Add(0x4F776E50);
        }
    }
}