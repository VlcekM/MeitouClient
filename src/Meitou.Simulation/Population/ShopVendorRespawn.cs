using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.World;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Saving;
using Meitou.Simulation.Trading;

namespace Meitou.Simulation.Population;

/// <summary>
/// One place in a squad template where its vendor stands: the CHARACTER record and the squad role it is made in.
/// </summary>
internal readonly record struct VendorPost(string Record, SquadRole Role);

/// <summary>
/// The server's vendor respawn (<c>--vendor-respawn</c>, <see cref="World.VendorRespawn"/>; Meitou, not in the original, docs/simulation.md "Vendor
/// respawn"): a town shop squad whose vendor is not on duty (dead, held in a cage, carried off by a stranger, or out of its squad) for
/// <see cref="GoneHours"/> gets a new vendor of the same record at its home, and the old one, alive or dead, in the world or not, is a vendor no
/// more (<see cref="CharacterCold.FormerVendor"/>): it trades with nobody and does not go back to the shop. The wait is the shop's
/// (<see cref="Shop.VendorGoneHours"/>), so it goes on while the town is unloaded and is saved with it. A squad that serves players with no stock of
/// its own (a slave shop's, <see cref="WatchedPosts"/>) has no shop to keep a wait: its town's clock for missing shop squads
/// (<see cref="SitePools.MissingShopSince"/>) runs for it. Runs on the population's roam check, serial.
/// </summary>
internal sealed class ShopVendorRespawn(PopulationSystem population, PopulationData data)
{
    #region Watch

    /// <summary>
    /// Default game hours a shop goes without its vendor before a new one comes when enabled without an explicit interval.
    /// </summary>
    public const double GoneHours = 12;

    /// <summary>
    /// Next town site to check for missing shop squads, wrapping at the end of the site list.
    /// </summary>
    int _nextSite;

    /// <summary>
    /// Each watched shop squad in the world (<see cref="Watched"/>), in squad id order: a vendor on duty ends its wait; without one its wait starts,
    /// naming the vendor that went, and once <see cref="GoneHours"/> old a new vendor comes (<see cref="Respawn"/>). Also checks one loaded living
    /// town per sweep for standing shop buildings whose shop squad is gone, and for squads without a stock whose vendor is
    /// (<see cref="StepMissingShops"/>).
    /// </summary>
    internal void Step(World world)
    {
        if (!world.VendorRespawn || world.SystemOf<Dialogue.DialogueSystem>() is not { } talk) return;

        double goneHours = world.VendorRespawnHours;
        foreach (var squad in world.Squads.All.ToArray())
        {
            if (squad.Shop is not { } shop || !Watched(world, squad)) continue;

            var posts = WatchedPosts(talk, squad.TemplateId);
            if (posts.Count == 0) continue;

            if (OnDuty(world, squad, posts)) shop.ClearVendorWait();
            else if (!shop.VendorAway) StartWait(world, squad, shop, posts);
            else if (world.GameHours - shop.VendorGoneHours >= goneHours) Respawn(world, squad, shop, posts);
        }

        StepMissingShops(world, talk);
    }

    /// <summary>
    /// Checks one loaded, living, started town per sweep for standing NPC shop buildings that have no shop squad (<see cref="MissingShop"/>) and for
    /// squads without a stock that lost their vendor (<see cref="Vacant"/>), restoring them once <see cref="GoneHours"/> have elapsed since the
    /// shortage was first seen.
    /// </summary>
    void StepMissingShops(World world, Dialogue.DialogueSystem talk)
    {
        for (int n = 0; n < data.Sites.Count; n++)
        {
            if (_nextSite >= data.Sites.Count) _nextSite = 0;
            var site = data.Sites[_nextSite++];
            if (!population.TownLoaded(site.Index) || population.OverridePending(site.Index)) continue;
            if (population.PoolsOf(site.Index) is not { Started: true, Ded: false } pools) continue;
            if (world.Saved?.UnplacedResidents.Contains(site.Index) == true) continue;

            ReconcileMissingShops(world, talk, site, pools);
            return;
        }
    }

    /// <summary>
    /// Starts or advances <see cref="SitePools.MissingShopSince"/> for <paramref name="site"/> and spawns missing shop squads and vendors once due.
    /// </summary>
    void ReconcileMissingShops(World world, Dialogue.DialogueSystem talk, TownSite site, SitePools pools)
    {
        List<(TownBuilding Home, SquadTemplate Template)>? missing = null;
        foreach (var home in site.Buildings)
        {
            string id = world.Fixtures.HomeTemplate(data, site.Index, home);
            if (MissingShop(world, site, home, id) is not { } template) continue;

            missing ??= [];
            missing.Add((home, template));
        }

        var vacant = Vacant(world, talk, site);
        if (missing is null && vacant.Count == 0)
        {
            pools.MissingShopSince = -1;
            return;
        }

        if (pools.MissingShopSince < 0)
        {
            pools.MissingShopSince = world.GameHours;
            return;
        }

        if (world.GameHours - pools.MissingShopSince < world.VendorRespawnHours) return;

        foreach (var (home, template) in missing ?? []) Restore(world, site, home, template);
        foreach (var (squad, posts) in vacant) Respawn(world, squad, null, posts);

        pools.MissingShopSince = -1;
    }

    /// <summary>
    /// The watched squads of <paramref name="site"/> with no shop (a slave shop's, which sells no goods) whose service post is absent, plus stocked
    /// shop squads missing an additional service post (such as a Shinobi Thieves boss or guild plastic surgeon), when someone is alive and the post
    /// can be made. One with nobody alive is a missing squad (<see cref="MissingShop"/>).
    /// </summary>
    List<(Squad Squad, IReadOnlyList<VendorPost> Posts)> Vacant(World world, Dialogue.DialogueSystem talk, TownSite site)
    {
        var vacant = new List<(Squad Squad, IReadOnlyList<VendorPost> Posts)>();
        foreach (var squad in world.Squads.All)
        {
            if (squad.Town != site.Index || !Watched(world, squad) || PopulationSystem.AllDead(world, squad)) continue;

            if (squad.Shop is null)
            {
                var posts = WatchedPosts(talk, squad.TemplateId);
                if (posts.Count == 0 || OnDuty(world, squad, posts) || posts.Any(p => world.Uniques.IsClaimed(p.Record))) continue;

                vacant.Add((squad, posts));
                continue;
            }

            foreach (var post in ExtraServicePosts(talk, squad.TemplateId))
            {
                if (world.Uniques.IsClaimed(post.Record)) continue;

                VendorPost[] single = [post];
                if (!OnDuty(world, squad, single)) vacant.Add((squad, single));
            }
        }

        return vacant;
    }

    /// <summary>
    /// Whether the squad is a town's housed NPC shop squad: of a town, with a home building, not declared dead, of a faction no player plays, and no
    /// shop a code mod gave.
    /// </summary>
    bool Watched(World world, Squad squad) =>
        squad is { Town: >= 0, HomeBuilding: not null, Dead: false, ShopOwner: null, Faction: >= 0 } && !data.IsPlayerFaction(world, squad.Faction);

    /// <summary>
    /// Reuse the resident vendor posts even when replacement is disabled. A service offered incidentally at a non-shop does not bind its squad.
    /// </summary>
    internal void RegisterShops(World world)
    {
        float radius = (world.Settings.Server?.VendorLeashFor(world.Players.Mode) ?? 0) * 10;
        if (radius <= 0 || world.SystemOf<Dialogue.DialogueSystem>() is not { } talk) return;

        foreach (var squad in world.Squads.All)
        {
            if (squad.MovedOut || !Watched(world, squad)) continue;

            bool shop = squad.Shop is not null || squad.HomeBuilding is { IsShop: true } or { IsBar: true };
            var posts = LeashedPosts(talk, squad.TemplateId, stockedOnly: !shop);
            if (posts.Count > 0) world.ResidentLeash.RegisterShop(squad, radius, posts);
        }
    }

    /// <summary>
    /// Whether a member of the squad stands at a vendor post (<see cref="IsVendor"/>) and is there: alive, not held in a cage and not carried off by
    /// a stranger (<see cref="PopulationSystem.CarriedAway"/>). Knocked out at home is on duty.
    /// </summary>
    bool OnDuty(World world, Squad squad, IReadOnlyList<VendorPost> posts) => !VendorOnDuty(world, squad, posts).IsNone;

    /// <summary>
    /// The first available vendor, also the point where a travelling animal seller receives new stock.
    /// </summary>
    internal CharacterId VendorOnDuty(World world, Squad squad, IReadOnlyList<VendorPost> posts)
    {
        var table = world.Characters;
        foreach (var id in squad.Members)
        {
            if (!table.TryResolveNext(id, out int slot) || table.Cold(slot) is not { } cold) continue;
            if (IsVendor(cold, posts) && Present(world, cold)) return id;
        }

        return CharacterId.None;
    }

    /// <summary>
    /// Whether a vendor is at its shop: alive, not in a cage, no slave and not carried off.
    /// </summary>
    bool Present(World world, CharacterCold cold) =>
        cold.DiedTick < 0 && cold.Medical is not { Dead: true } && !cold.IsImprisoned && cold.SlaveState != 1 && !population.CarriedAway(world, cold);

    /// <summary>
    /// Whether a character is one of the squad's vendors: an NPC of a vendor post's record that was not replaced.
    /// </summary>
    internal static bool IsVendor(CharacterCold cold, IReadOnlyList<VendorPost> posts)
    {
        if (cold.IsPlayer || cold.FormerVendor) return false;

        foreach (var post in posts)
            if (post.Record == cold.RecordId) return true;

        return false;
    }

    /// <summary>
    /// The shop's vendor has gone: its wait starts now, and it notes the vendor that went (<see cref="Missing"/>) by its lasting id and record.
    /// </summary>
    void StartWait(World world, Squad squad, Shop shop, IReadOnlyList<VendorPost> posts)
    {
        shop.VendorGoneHours = world.GameHours;
        if (Missing(world, squad, posts) is not { } gone) return;

        shop.MissingVendor = world.LastingIds.GetOrGive(gone);
        shop.MissingVendorRecord = world.Characters.Cold(gone.Slot)?.RecordId;
    }

    /// <summary>
    /// The vendor that went: one of the squad's own (dead, caged or carried off), else one of a squad split off it in the world (a captive moved into
    /// a squad of its own, <see cref="PopulationSystem.SplitOnImprisonment"/>); null when it is in neither (out of the world, or bought by a player).
    /// </summary>
    CharacterId? Missing(World world, Squad squad, IReadOnlyList<VendorPost> posts)
    {
        if (VendorAmong(world, squad.Members, posts) is { } own) return own;

        foreach (var p in world.Platoons.All)
        {
            if (!SplitFrom(world, p, squad) || world.Squads.Find(p.SquadId) is not { } split) continue;
            if (VendorAmong(world, split.Members, posts) is { } away) return away;
        }

        return null;
    }

    /// <summary>
    /// Whether platoon <paramref name="p"/> was split off <paramref name="squad"/> (<see cref="PopulationSystem.SeparatedPlatoon"/> its platoon, this
    /// session or in the save, or <see cref="Platoon.SeparatedFromSquad"/> the squad).
    /// </summary>
    static bool SplitFrom(World world, Platoon p, Squad squad) =>
        p.SeparatedFromSquad == squad.Id || squad.PlatoonId >= 0 && PopulationSystem.SeparatedPlatoon(world, p) == squad.PlatoonId;

    /// <summary>
    /// The first of <paramref name="members"/> that is a vendor (<see cref="IsVendor"/>); null: none.
    /// </summary>
    static CharacterId? VendorAmong(World world, List<CharacterId> members, IReadOnlyList<VendorPost> posts)
    {
        var table = world.Characters;
        foreach (var id in members)
            if (table.TryResolveNext(id, out int slot) && table.Cold(slot) is { } cold && IsVendor(cold, posts)) return id;

        return null;
    }

    #endregion

    #region Vendor posts

    /// <summary>
    /// The vendor posts of each squad template, as <see cref="PostsOf"/> found them (the data does not change in a world).
    /// </summary>
    readonly Dictionary<string, IReadOnlyList<VendorPost>> _posts = new(StringComparer.Ordinal);

    /// <summary>
    /// The posts watched of each squad template, as <see cref="WatchedPosts"/> found them, together with any additional service posts alongside a
    /// stocked shop (<see cref="ExtraServicePosts"/>).
    /// </summary>
    readonly Dictionary<string, (bool Stocked, IReadOnlyList<VendorPost> Posts, IReadOnlyList<VendorPost> Extra, IReadOnlyList<VendorPost> All)> _watched =
        new(StringComparer.Ordinal);

    /// <summary>
    /// The posts the respawn keeps filled for a squad template: its vendors (<see cref="PostsOf"/>) when it keeps a shop
    /// (<see cref="SquadTemplate.HasShop"/>), else whoever sells or buys slaves, sells animals, changes looks or grants faction membership
    /// (<see cref="Dialogue.DialogueSystem.WouldServe"/>), which needs no stock. Empty for a template with neither (a bank).
    /// </summary>
    IReadOnlyList<VendorPost> WatchedPosts(Dialogue.DialogueSystem talk, string templateId, bool stockedOnly = false)
    {
        var known = TemplatePosts(talk, templateId);
        return stockedOnly && !known.Stocked ? [] : known.Posts;
    }

    /// <summary>
    /// Additional non-trading service posts in a stocked shop squad (such as a Shinobi Thieves boss or guild plastic surgeon) that
    /// <see cref="Vacant"/> watches independently of the shop's trader post.
    /// </summary>
    IReadOnlyList<VendorPost> ExtraServicePosts(Dialogue.DialogueSystem talk, string templateId) => TemplatePosts(talk, templateId).Extra;

    /// <summary>
    /// All vendor and service posts of <paramref name="templateId"/> for shop pursuit limits (<see cref="RegisterShops"/>).
    /// </summary>
    IReadOnlyList<VendorPost> LeashedPosts(Dialogue.DialogueSystem talk, string templateId, bool stockedOnly)
    {
        var known = TemplatePosts(talk, templateId);
        return stockedOnly && !known.Stocked ? [] : known.All;
    }

    /// <summary>
    /// Resolves and caches <see cref="WatchedPosts"/>, <see cref="ExtraServicePosts"/> and their union for <paramref name="templateId"/>.
    /// </summary>
    (bool Stocked, IReadOnlyList<VendorPost> Posts, IReadOnlyList<VendorPost> Extra, IReadOnlyList<VendorPost> All) TemplatePosts(
        Dialogue.DialogueSystem talk, string templateId)
    {
        if (_watched.TryGetValue(templateId, out var known)) return known;

        var template = TradeSystem.TemplateRecord(data, templateId);
        bool stocked = template is { HasShop: true };
        var posts = stocked ? PostsOf(talk, templateId) : [];
        IReadOnlyList<VendorPost> extra = [];
        IReadOnlyList<VendorPost> all = posts;
        if (template is not null)
        {
            var served = PlannedPosts(template, talk.WouldServe);
            if (posts.Count == 0)
            {
                posts = served;
                all = posts;
            }
            else if (served.Count > 0)
            {
                var additional = new List<VendorPost>();
                foreach (var post in served)
                    if (!posts.Any(p => p.Record == post.Record)) additional.Add(post);

                if (additional.Count > 0)
                {
                    extra = additional;
                    all = [.. posts, .. additional];
                }
            }
        }

        _watched[templateId] = known = (stocked, posts, extra, all);
        return known;
    }

    /// <summary>
    /// Where a squad template's vendors stand: each CHARACTER it plans that trades in its role (<see cref="Dialogue.DialogueSystem.WouldTrade"/>:
    /// <c>is trader</c>, or its dialogue reaches a Trade line; <see cref="PlannedPosts"/>). Empty for a template with no vendor (a bank).
    /// </summary>
    IReadOnlyList<VendorPost> PostsOf(Dialogue.DialogueSystem talk, string templateId)
    {
        if (_posts.TryGetValue(templateId, out var known)) return known;

        IReadOnlyList<VendorPost> posts = TradeSystem.TemplateRecord(data, templateId) is { } template
            ? PlannedPosts(template, talk.WouldTrade)
            : [];
        _posts[templateId] = posts;
        return posts;
    }

    /// <summary>
    /// Each CHARACTER <paramref name="template"/> plans (its <c>leader</c> as the leader, its <c>choosefrom</c> as the leader when it names none,
    /// else as squad members, its <c>squad</c> and <c>squad2</c>) that passes <paramref name="test"/> (record, template, whether it leads), each
    /// record once, in that order.
    /// </summary>
    internal List<VendorPost> PlannedPosts(SquadTemplate template, Func<string, string, bool, bool> test)
    {
        var posts = new List<VendorPost>();
        if (template.Leader is { } leader) AddPost(test, template.Id, posts, leader.Id, SquadRole.Leader);

        var chosen = template.Leader is null ? SquadRole.Leader : SquadRole.Squad1;
        foreach (var entry in template.ChooseFrom) AddPost(test, template.Id, posts, entry.Id, chosen);
        foreach (var entry in template.Squad) AddPost(test, template.Id, posts, entry.Id, SquadRole.Squad1);
        foreach (var entry in template.Squad2) AddPost(test, template.Id, posts, entry.Id, SquadRole.Squad2);
        return posts;
    }

    /// <summary>
    /// Whether a squad template plans a vendor (<see cref="PostsOf"/>); false in a world with no dialogue to ask.
    /// </summary>
    internal bool KeepsTrader(World world, string templateId) =>
        world.SystemOf<Dialogue.DialogueSystem>() is { } talk && PostsOf(talk, templateId).Count > 0;

    /// <summary>
    /// Whether <paramref name="recordId"/> is a vendor post of squad template <paramref name="templateId"/> (<see cref="PostsOf"/>).
    /// </summary>
    internal bool IsVendorPost(World world, string templateId, string recordId)
    {
        if (world.SystemOf<Dialogue.DialogueSystem>() is not { } talk) return false;

        foreach (var post in PostsOf(talk, templateId))
            if (post.Record == recordId) return true;

        return false;
    }

    /// <summary>
    /// Whether <paramref name="recordId"/> is an extra service post watched by vendor respawn alongside a stocked shop
    /// (<see cref="ExtraServicePosts"/>).
    /// </summary>
    internal bool IsServicePost(World world, string templateId, string recordId)
    {
        if (world.SystemOf<Dialogue.DialogueSystem>() is not { } talk) return false;

        foreach (var post in ExtraServicePosts(talk, templateId))
            if (post.Record == recordId) return true;

        return false;
    }

    /// <summary>
    /// Adds the post of CHARACTER <paramref name="recordId"/> in <paramref name="role"/> when it passes <paramref name="test"/> there and is not
    /// listed yet.
    /// </summary>
    void AddPost(Func<string, string, bool, bool> test, string templateId, List<VendorPost> posts, string recordId, SquadRole role)
    {
        if (data.Db.Find(recordId) is not { Type: FcsRecordType.Character }) return;
        if (posts.Exists(p => p.Record == recordId)) return;
        if (!test(recordId, templateId, role == SquadRole.Leader)) return;

        posts.Add(new VendorPost(recordId, role));
    }

    #endregion

    #region Wiped shops

    /// <summary>
    /// Whether a town shop squad with nobody left alive is kept to be made afresh instead of declared dead
    /// (<see cref="PopulationSystem.KeptWiped(World, Platoon, Squad)"/>): the option on, a watched squad with vendor posts, whose vendor is then off
    /// duty; its shop's wait starts now if no look started it yet (the last death can come between two looks).
    /// </summary>
    internal bool Awaits(World world, Squad squad)
    {
        if (!world.VendorRespawn || squad.Shop is not { } shop || !Watched(world, squad)) return false;
        if (world.SystemOf<Dialogue.DialogueSystem>() is not { } talk) return false;

        var posts = WatchedPosts(talk, squad.TemplateId);
        if (posts.Count == 0) return false;

        if (!shop.VendorAway) StartWait(world, squad, shop, posts);
        return true;
    }

    /// <summary>
    /// Whether a wiped town shop squad marked to be made afresh for its new vendor (<see cref="Awaits"/>) stays a stand-in once its last dead have
    /// left it (their bodies gone), rather than being dropped as an emptied platoon is (<c>PopulationSystem.RemoveWiped</c>), which lost its shop
    /// for good: the option on, the platoon pinned and marked, its shop waiting.
    /// </summary>
    internal static bool KeepsEmptied(World world, Platoon p, Squad squad) =>
        world.VendorRespawn && p is { Regenerate: true, Pinned: true } && squad.Shop is { VendorAway: true };

    /// <summary>
    /// Whether a platoon marked to be made afresh stays out of the world for now: its shop (as it left the world) has waited for a new vendor less
    /// than <see cref="GoneHours"/>. Made afresh from its template once the day is up, its new vendor with it, and the old one retired
    /// (<see cref="Remade"/>).
    /// </summary>
    internal bool Holds(World world, Platoon p) =>
        p.Regenerate && world.VendorRespawn && population.KeptShop(world, p) is { VendorAway: true } shop
        && world.GameHours - shop.VendorGoneHours < world.VendorRespawnHours;

    #endregion

    #region Operator

    /// <summary>
    /// Missing shop squads requested for the next town load, by site and building. A changed resident assignment cancels the request.
    /// </summary>
    readonly Dictionary<int, Dictionary<string, string>> _queued = [];

    /// <summary>
    /// The operator's early respawn (RCON <c>respawnvendor</c>, serial): every shop of town site <paramref name="site"/> without its vendor has its
    /// wait cut short. A watched squad in the world gets its new vendor now (<see cref="Respawn"/>), else at the next roam check that can make it
    /// (its town loaded, its unique record free); a wiped one kept out of the world (<see cref="Holds"/>) is made afresh at its town's next load.
    /// Returns each such shop's squad template and whether its vendor came now. Nothing while the option is off.
    /// </summary>
    internal List<(string TemplateId, bool Now, bool Squad)> Hasten(World world, int site, bool squads)
    {
        var hastened = new List<(string TemplateId, bool Now, bool Squad)>();
        if (!world.VendorRespawn || world.SystemOf<Dialogue.DialogueSystem>() is not { } talk) return hastened;

        HastenInWorld(world, talk, site, hastened);
        HastenKept(world, site, hastened);
        if (squads) RestoreMissing(world, data.Sites[site], hastened);

        return hastened;
    }

    /// <summary>
    /// <see cref="Hasten"/> for the watched shop squads of the town in the world whose vendor is off duty: the wait starts if no look started it,
    /// is made <see cref="GoneHours"/> old, and the new vendor is made when it can be; one made ends the wait. A squad with no shop
    /// (<see cref="Vacant"/>) gets its vendor now if it can be made.
    /// </summary>
    void HastenInWorld(World world, Dialogue.DialogueSystem talk, int site, List<(string TemplateId, bool Now, bool Squad)> hastened)
    {
        foreach (var squad in world.Squads.All.ToArray())
        {
            if (squad.Town != site || squad.Shop is not { } shop || !Watched(world, squad)) continue;

            var posts = WatchedPosts(talk, squad.TemplateId);
            if (posts.Count == 0 || OnDuty(world, squad, posts)) continue;

            if (!shop.VendorAway) StartWait(world, squad, shop, posts);
            shop.VendorGoneHours = world.GameHours - world.VendorRespawnHours;
            Respawn(world, squad, shop, posts);
            hastened.Add((squad.TemplateId, !shop.VendorAway, false));
        }

        foreach (var (squad, posts) in Vacant(world, talk, data.Sites[site]))
            if (Respawn(world, squad, null, posts)) hastened.Add((squad.TemplateId, true, false));
    }

    /// <summary>
    /// <see cref="Hasten"/> for the town's wiped shop squads kept out of the world for their new vendor (<see cref="Holds"/>): the wait is made
    /// <see cref="GoneHours"/> old, so the town's next load makes them afresh.
    /// </summary>
    void HastenKept(World world, int site, List<(string TemplateId, bool Now, bool Squad)> hastened)
    {
        foreach (var p in world.Platoons.All)
        {
            if (p.Origin != site || p.State != PlatoonState.Unloaded || !Holds(world, p)) continue;

            population.KeptShop(world, p)!.VendorGoneHours = world.GameHours - world.VendorRespawnHours;
            hastened.Add((p.TemplateId, false, false));
        }
    }

    /// <summary>
    /// Rechecks requested buildings after the town has placed its own residents and dealt with regeneration.
    /// </summary>
    internal void RestoreQueued(World world, TownSite site)
    {
        if (!_queued.Remove(site.Index, out var requested)) return;

        foreach (var home in site.Buildings)
        {
            if (!requested.TryGetValue(home.Key, out string? id) || world.Fixtures.HomeTemplate(data, site.Index, home) != id) continue;
            if (MissingShop(world, site, home, id) is { } template) Restore(world, site, home, template);
        }
    }

    /// <summary>
    /// Restores only resident shops still assigned to their buildings. An unloaded town must finish its normal load first.
    /// </summary>
    void RestoreMissing(World world, TownSite site, List<(string TemplateId, bool Now, bool Squad)> hastened)
    {
        bool loaded = population.TownLoaded(site.Index);
        if (!loaded && population.PoolsOf(site.Index) is not { Started: true }) return;

        foreach (var home in site.Buildings)
        {
            string id = world.Fixtures.HomeTemplate(data, site.Index, home);
            if (MissingShop(world, site, home, id) is not { } template) continue;

            if (loaded)
            {
                if (Restore(world, site, home, template) is not { Members.Count: > 0 }) continue;
            }
            else
            {
                if (!_queued.TryGetValue(site.Index, out var requests)) _queued[site.Index] = requests = [];
                requests[home.Key] = id;
            }

            hastened.Add((id, loaded, true));
        }
    }

    /// <summary>
    /// Makes the missing shop squad of <paramref name="home"/> anew (<see cref="PopulationSystem.SpawnTownSquad"/>). The captives split off the lost
    /// one (<see cref="LostFrom"/>) are the new squad's from now on: a guard goes back to it when he is free, and a vendor, in the world or not, is
    /// retired (<see cref="RetireSplit"/>). The lost squad itself is left empty; it goes when its town unloads. Null when the template plans no one.
    /// </summary>
    Squad? Restore(World world, TownSite site, TownBuilding home, SquadTemplate template)
    {
        if (world.SystemOf<Dialogue.DialogueSystem>() is not { } talk) return null;
        if (population.SpawnTownSquad(world, site, template, home, CharacterSpawnKind.VendorRespawn, isRespawn: true) is not { } squad) return null;

        var posts = WatchedPosts(talk, template.Id);
        foreach (var p in world.Platoons.All)
        {
            if (!LostFrom(world, p, site, home, template.Id)) continue;

            RetireSplit(world, p, posts);
            (p.SeparatedFrom, p.SeparatedFromSquad) = (-1, squad.Id);
        }

        return squad;
    }

    /// <summary>
    /// Whether platoon <paramref name="p"/> was split off a shop squad of template <paramref name="id"/> at <paramref name="home"/> that is lost:
    /// wiped (<see cref="GoneForGood"/>), or gone from the town altogether. Where a squad that is gone lived is not known, so any missing shop of the
    /// template takes its captives.
    /// </summary>
    bool LostFrom(World world, Platoon p, TownSite site, TownBuilding home, string id)
    {
        if (p.Origin != site.Index || p.TemplateId != id || !PopulationSystem.SplitOff(p)) return false;

        var old = p.SeparatedFromSquad >= 0 ? null : world.Platoons.Find(PopulationSystem.SeparatedPlatoon(world, p));
        if (world.Squads.Find(old?.SquadId ?? p.SeparatedFromSquad) is { } squad)
            return squad.HomeBuilding?.Key == home.Key && GoneForGood(world, squad);

        return old is null or { Dead: true, Regenerate: false };
    }

    /// <summary>
    /// A standing NPC shop with a usable template that has posts to fill (<see cref="WatchedPosts"/>), an available vendor and no squad to take the
    /// building; one that sells goods needs the containers for them.
    /// </summary>
    SquadTemplate? MissingShop(World world, TownSite site, TownBuilding home, string id)
    {
        if (id.Length == 0 || !home.CanHouse || world.SystemOf<Dialogue.DialogueSystem>() is not { } talk) return null;
        if (WatchedPosts(talk, id) is not { Count: > 0 } posts) return null;
        if (population.PoolsOf(site.Index) is { Ded: true } || world.Fixtures.IsDestroyed(home)) return null;
        if (TradeSystem.TemplateRecord(data, id) is not { } template || !population.TemplateUsable(id)) return null;
        if (template.HasShop && !home.Fixtures.Any(f => f.HoldsShopStock)) return null;
        if (data.KeepsResidentsOut(world, site.Index, home.Key)) return null;
        if (data.ResidentAdmit(site.Index, data.PlayerFactionAt(world, site.Index))?.Invoke(template) == false) return null;
        if (data.IsPlayerFaction(world, data.SpawnFactionOf(template, data.FactionOfSite(site.Index)))) return null;
        if (posts.Any(p => world.Uniques.IsClaimed(p.Record))) return null;

        return Occupied(world, site, home, id) ? null : template;
    }

    /// <summary>
    /// An existing shop squad or an offscreen platoon of the same template reserves its home. Surviving housemate squads in the same building do not
    /// block a missing shop squad from returning, nor does a wiped one that will not be made again (<see cref="GoneForGood"/>), nor somebody split
    /// off the shop squad (<see cref="PopulationSystem.SplitOff(Platoon)"/>: a captive, a body, a replaced vendor), who has no home and no shop.
    /// </summary>
    bool Occupied(World world, TownSite site, TownBuilding home, string id)
    {
        foreach (var squad in world.Squads.All)
        {
            if (squad.Dead) continue;
            if (squad.Shop?.Building == home.Key) return true;
            if (squad.TemplateId != id || GoneForGood(world, squad)) continue;
            if (world.Platoons.Find(squad.PlatoonId) is { } own && PopulationSystem.SplitOff(own)) continue;
            if (squad.HomeBuilding?.Key == home.Key || squad.Town == site.Index && squad.HomeBuilding is null) return true;
        }

        foreach (var p in world.Platoons.All)
        {
            if (p.Origin != site.Index || p.State == PlatoonState.Loaded || p.Dead && !p.Regenerate) continue;
            if (p.TemplateId != id || PopulationSystem.SplitOff(p)) continue;

            var building = PopulationSystem.HomeOf(world, p, site);
            if (building?.Key == home.Key || building is null) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether a town squad has nobody alive and nothing brings it back: its shop dropped and neither it nor its platoon marked or due to be made
    /// afresh. In a town that never unloads such a squad stays in the world, empty once its dead have decayed.
    /// </summary>
    bool GoneForGood(World world, Squad squad) =>
        squad.Shop is null && PopulationSystem.AllDead(world, squad) && world.Platoons.Find(squad.PlatoonId) is not { Regenerate: true }
        && !population.KeptWiped(squad.TemplateId, squad.Town);

    #endregion

    #region Respawn

    /// <summary>
    /// A new vendor for the shop: the post of the vendor that went, else the template's first (<see cref="NewPost"/>), made at the squad's home
    /// (<see cref="PopulationSystem.SpawnResident"/>), leading it when its post is the leader's; a save's platoon first takes its squad as its own so
    /// the new member is kept (<see cref="PopulationSystem.AdoptSaved"/>), and the old vendors are retired (<see cref="Retire"/>); a mark to be made
    /// afresh that only the wait set is dropped (<see cref="PopulationSystem.VendorBack"/>). It waits while the squad's town is not loaded, and
    /// while a unique record is claimed (its character still alive somewhere). <paramref name="shop"/> is null for a squad that keeps no goods
    /// (<see cref="Vacant"/>). Returns whether the new vendor was made.
    /// </summary>
    bool Respawn(World world, Squad squad, Shop? shop, IReadOnlyList<VendorPost> posts)
    {
        // Only into its loaded town: a squad kept in the world away from home (one carried off with its lone vendor) waits.
        if (population.StatusOf(squad.Town) != SiteStatus.Loaded) return false;

        var post = NewPost(shop, posts);
        if (UniqueCharacters.IsUnique(data.Db.Find(post.Record)) && !world.Uniques.TryClaim(post.Record)) return false;

        population.AdoptSaved(world, squad);
        Retire(world, squad, shop, posts);
        var id = population.SpawnResident(world, squad, post.Record, post.Role,
            spawnKind: CharacterSpawnKind.VendorRespawn, isRespawn: true);
        if (post.Role == SquadRole.Leader) squad.Leader = id;
        population.VendorBack(world, squad);
        shop?.ClearVendorWait();
        return true;
    }

    /// <summary>
    /// A shop squad the town's regeneration made afresh from its template (<c>PopulationSystem.Regenerate</c>): its new vendor replaces the one its
    /// old shop <paramref name="old"/> waited for, which is retired (<see cref="RetireElsewhere"/>). Nothing while the option is off.
    /// </summary>
    internal void Remade(World world, Shop? old)
    {
        if (!world.VendorRespawn || old is not { VendorAway: true } || old.MissingVendor.IsNone) return;

        RetireElsewhere(world, old.MissingVendor);
    }

    /// <summary>
    /// The post of the vendor that went (<see cref="Shop.MissingVendorRecord"/>), else the template's first.
    /// </summary>
    static VendorPost NewPost(Shop? shop, IReadOnlyList<VendorPost> posts)
    {
        foreach (var post in posts)
            if (post.Record == shop?.MissingVendorRecord) return post;

        return posts[0];
    }

    /// <summary>
    /// Retires the replaced vendors: each vendor still in the squad (none is on duty: dead, caged or carried off), a living one split off into a
    /// squad of its own where it is (<see cref="PopulationSystem.SplitOffMember"/>); and the vendor that went (<see cref="Shop.MissingVendor"/>) wherever
    /// it is (<see cref="RetireElsewhere"/>). A squad with no shop noted nobody: every vendor split off it is retired (<see cref="RetireAway"/>).
    /// </summary>
    void Retire(World world, Squad squad, Shop? shop, IReadOnlyList<VendorPost> posts)
    {
        var table = world.Characters;
        foreach (var id in squad.Members.ToArray())
        {
            if (!table.TryResolveNext(id, out int slot) || table.Cold(slot) is not { } cold || !IsVendor(cold, posts)) continue;

            cold.FormerVendor = true;
            if (cold.DiedTick < 0 && cold.Medical is not { Dead: true }) population.SplitOffMember(world, squad, id);
        }

        if (shop is null) RetireAway(world, squad, posts);
        else if (!shop.MissingVendor.IsNone) RetireElsewhere(world, shop.MissingVendor);
    }

    /// <summary>
    /// Retires every vendor of <paramref name="posts"/> in the squads split off <paramref name="squad"/> (<see cref="RetireSplit"/>), a police chief
    /// the town recovery replaces too (<see cref="TownReplenishment"/>).
    /// </summary>
    internal static void RetireAway(World world, Squad squad, IReadOnlyList<VendorPost> posts)
    {
        foreach (var p in world.Platoons.All)
            if (SplitFrom(world, p, squad)) RetireSplit(world, p, posts);
    }

    /// <summary>
    /// Retires every vendor (<see cref="IsVendor"/>) of a platoon split off a shop squad: in the world, stored, or of a save's platoon that has not
    /// come in (<see cref="FormerVendorSave.Mark"/>).
    /// </summary>
    static void RetireSplit(World world, Platoon p, IReadOnlyList<VendorPost> posts)
    {
        var table = world.Characters;
        foreach (var id in world.Squads.Find(p.SquadId)?.Members ?? [])
            if (table.TryResolveNext(id, out int slot) && table.Cold(slot) is { } cold && IsVendor(cold, posts)) cold.FormerVendor = true;

        if (p.Stored is { } stored)
            foreach (var m in stored.Members.Concat(stored.Dead))
                if (IsVendor(m.Cold, posts)) m.Cold.FormerVendor = true;

        foreach (var m in p.Saved?.Members ?? [])
        {
            if (m.Gone || !m.Live.IsNone) continue;

            if (m.Cold is { } left) left.FormerVendor |= IsVendor(left, posts);
            else if (m.Source.GameState is { } state && posts.Any(post => post.Record == m.Source.RecordId)) FormerVendorSave.Mark(state);
        }
    }

    /// <summary>
    /// Retires the vendor of lasting id <paramref name="vendor"/>: in the world, in a squad of its own (split off as a captive) or a player's; else
    /// kept out of it (<see cref="RetireStored"/>).
    /// </summary>
    void RetireElsewhere(World world, LastingId vendor)
    {
        var table = world.Characters;
        if (table.TryResolveNext(world.LastingIds.Find(vendor), out int slot) && table.Cold(slot) is { } cold)
        {
            cold.FormerVendor = true;
            return;
        }

        RetireStored(world, vendor);
    }

    /// <summary>
    /// Retires a vendor out of the world: a member of a stored squad (<see cref="StoredSquad"/>, a platoon's or an unloaded wild site's, living or
    /// dead), or of a save's platoon, as it left the world or, never in it this session, in its save record (<see cref="FormerVendorSave.Mark"/>),
    /// which it is made from.
    /// </summary>
    internal static void RetireStored(World world, LastingId vendor)
    {
        foreach (var stored in PopulationSystem.EveryStored(world))
            foreach (var m in stored.Members.Concat(stored.Dead))
                if (m.Cold.LastingId == vendor) m.Cold.FormerVendor = true;

        foreach (var sp in world.Saved?.Platoons ?? [])
            foreach (var m in sp.Members)
                RetireSaved(world, m, vendor);
    }

    /// <summary>
    /// Retires a save's platoon member out of the world when it is the vendor: its state as it left, else its save record.
    /// </summary>
    static void RetireSaved(World world, SavedMember m, LastingId vendor)
    {
        if (m.Gone || !m.Live.IsNone) return;

        if (m.Cold is { } left)
        {
            if (left.LastingId == vendor) left.FormerVendor = true;
            return;
        }

        if (world.LastingIds.ForSaved(m.Source) == vendor && m.Source.GameState is { } state) FormerVendorSave.Mark(state);
    }

    #endregion
}
