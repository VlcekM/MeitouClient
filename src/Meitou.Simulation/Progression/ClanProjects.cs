using System.Numerics;
using System.Text.Json;
using Meitou.Data.World;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Progression;

/// <summary>
/// One tier row of the Hub restoration schedule for the dedicated server dashboard.
/// </summary>
internal sealed record HubMilestone(int Tier, int Guards, int Walkers, int Homes, int Merchants, int VendorBonus, bool Completed,
    bool Building);

/// <summary>
/// Read-only Hub restoration snapshot for the dedicated server dashboard.
/// </summary>
internal sealed record HubAdminSnapshot(bool Enabled, bool Active, string Status, bool AdminHubTier, bool Paused, int Tier, int MaxTier,
    long Due, int Contributors, int RestoredHomes, int BuiltPlots, IReadOnlyList<ProjectCost> Costs,
    IReadOnlyList<ResourceLeaderboard> Leaderboard, HubMilestone[] Milestones, ArenaView? Arena);

/// <summary>
/// Server-side Clans state, shared across the town, player commands and chat.
/// </summary>
sealed class ClanProjects
{
    /// <summary>
    /// Dormant servers do not allocate or save a ledger.
    /// </summary>
    ProjectLedger? _state;

    /// <summary>
    /// The market's open counters. Shops without their outdoor booth still have their furnished indoor one.
    /// </summary>
    internal IReadOnlyDictionary<string, HomeSpot>? Counters { private get; set; }

    /// <summary>
    /// A merchant uses the outdoor post only while its own municipal shop has a stall on the square.
    /// </summary>
    internal HomeSpot? CounterOf(TownBuilding? shop) =>
        Counters is not null && shop is { IsShop: true } && HubDistrict.IsPublic(shop)
        && Counters.TryGetValue(shop.ResidentsTemplate, out var booth) ? booth : null;

    /// <summary>
    /// The canvas stall is part of the staffed shop for the speaker's own dialogue while working at the counter.
    /// The post can be a step or two off the walkable surface behind the display.
    /// </summary>
    internal bool AtCounter(TownBuilding? shop, Vector3 position) =>
        CounterOf(shop) is { } booth && Vector3.DistanceSquared(booth.Position, position) <= 24 * 24;

    /// <summary>
    /// Active pits for this world's ledger.
    /// </summary>
    internal ArenaDirector? Arena { get; private set; }

    /// <summary>
    /// The physical venue must be restored and unobstructed. Respect the server's consent switch.
    /// </summary>
    bool Open(World world) => _state is { Tier: >= HubArena.First } && _works.Available && Rules(world)?.Hub == true
        && world.Settings.Server?.NoSparring != true && HubArena.Open(world);

    /// <summary>
    /// Admit official fights only on active Clans servers.
    /// </summary>
    internal void ArenaCommand(World world, PopulationSystem population, SimCommand command)
    {
        if (Arena == null) return;
        bool accepted = command switch
        {
            ArenaAdmin { Action: "cancel" } when Rules(world)?.Hub == true => Arena.Admin(world, "cancel"),
            ArenaAdmin admin when Open(world) => Arena.Admin(world, admin.Action),
            ArenaOrder order when Open(world) => Arena.Enter(world, population, _works.ArenaSite!, order),
            _ => false,
        };

        if (world.Players.SeatOf(command) is not { } seat) return;

        int receipt = Math.Abs(seat.ArenaReply) % int.MaxValue + 1;
        seat.ArenaReply = accepted ? receipt : -receipt;
    }

    /// <summary>
    /// Referee on the serial input thread.
    /// </summary>
    internal void StepArena(World world, PopulationSystem population) => Arena?.Step(world, population, Open(world) ? _works.ArenaSite : null);

    /// <summary>
    /// Town operations resolved against the live population.
    /// </summary>
    readonly HubWorks _works = new();

    /// <summary>
    /// Time of the previous live maintenance pass. Never bill elapsed downtime or missed days.
    /// </summary>
    long _previous;

    /// <summary>
    /// Active server policy. Saved mode always wins.
    /// </summary>
    static ProgressionRules? Rules(World world) =>
        world.Players.Mode == PlayerMode.FreeClans && world.Settings.Server?.Progression is { Enabled: true } rules ? rules : null;

    /// <summary>
    /// Only the original Hub on a server running restoration needs the district kept clear.
    /// </summary>
    internal bool ReservesHub(World world, PopulationData data) => Rules(world)?.Hub == true && _works.Locate(data);

    /// <summary>
    /// Whether a raid can grant a badge.
    /// </summary>
    internal bool TitlesEnabled(World world) => Rules(world)?.Titles == true;

    /// <summary>
    /// Called only by the authorized moderation route. Removing a badge blocks its use even before the next menu update.
    /// </summary>
    internal void SetAward(string identity, int badge, bool grant)
    {
        var state = _state ??= new();
        int flags = state.Awards.GetValueOrDefault(identity);
        int bit = ChatBadge.AwardBit(badge);
        int next = grant ? flags | bit : flags & ~bit;
        if (next == 0) state.Awards.Remove(identity);
        else state.Awards[identity] = next;

        if (!grant) ClearMemberBadge(state, identity, badge);
    }

    /// <summary>
    /// Grants, updates or revokes a custom title for <paramref name="identity"/>. Returns false on invalid input or full list.
    /// </summary>
    internal bool SetCustomTitle(string identity, string name, string color, bool grant)
    {
        string cleanName = ChatBadge.SanitizeCustomName(name);
        if (cleanName.Length == 0) return false;

        if (!grant)
        {
            if (_state is not { } state || !state.CustomTitles.TryGetValue(identity, out var owned)) return true;

            owned.RemoveAll(t => string.Equals(t.Name, cleanName, StringComparison.OrdinalIgnoreCase));
            if (owned.Count == 0) state.CustomTitles.Remove(identity);
            ClearMemberCustomTitle(state, identity, cleanName);
            return true;
        }

        string cleanColor = "";
        if (color.Length > 0 && !ChatBadge.TryNormalizeHexColor(color, out cleanColor)) return false;

        var ledger = _state ??= new();
        if (!ledger.CustomTitles.TryGetValue(identity, out var list))
            ledger.CustomTitles[identity] = list = [];

        int existing = list.FindIndex(t => string.Equals(t.Name, cleanName, StringComparison.OrdinalIgnoreCase));
        if (existing >= 0)
        {
            list[existing] = new CustomTitle(cleanName, cleanColor);
            UpdateMemberCustomTitle(ledger, identity, cleanName);
            return true;
        }

        if (list.Count >= ChatBadge.MaxCustomTitlesPerPlayer) return false;

        list.Add(new CustomTitle(cleanName, cleanColor));
        return true;
    }

    /// <summary>
    /// Updates stored casing on any active charter wearing <paramref name="name"/> for <paramref name="identity"/>.
    /// </summary>
    static void UpdateMemberCustomTitle(ProjectLedger state, string identity, string name)
    {
        string suffix = "/" + identity;
        foreach (var (key, member) in state.Members)
        {
            if (!key.EndsWith(suffix, StringComparison.Ordinal)) continue;
            if (member.Badge == ChatBadge.Custom && string.Equals(member.CustomTitle, name, StringComparison.OrdinalIgnoreCase))
                member.CustomTitle = name;
        }
    }

    /// <summary>
    /// Clears selection of a revoked custom title for <paramref name="identity"/> across all clan charters.
    /// </summary>
    static void ClearMemberCustomTitle(ProjectLedger state, string identity, string name)
    {
        string suffix = "/" + identity;
        foreach (var (key, member) in state.Members)
        {
            if (!key.EndsWith(suffix, StringComparison.Ordinal)) continue;
            if (member.Badge != ChatBadge.Custom || !string.Equals(member.CustomTitle, name, StringComparison.OrdinalIgnoreCase)) continue;

            member.Badge = 0;
            member.CustomTitle = "";
            member.Renew = false;
        }
    }

    /// <summary>
    /// Clears any active lease or selection of <paramref name="badge"/> for <paramref name="identity"/> when revoked.
    /// </summary>
    static void ClearMemberBadge(ProjectLedger state, string identity, int badge)
    {
        string suffix = "/" + identity;
        foreach (var (key, member) in state.Members)
        {
            if (!key.EndsWith(suffix, StringComparison.Ordinal)) continue;

            member.Terms = member.Terms.Paid(badge, 0);
            if (member.Badge != badge) continue;

            member.Badge = 0;
            member.Renew = false;
        }
    }

    /// <summary>
    /// Current rights, checked on the server for every chat line including whispers.
    /// </summary>
    internal (byte Style, string CustomTitle, string CustomColor) ChatStyle(World world, PlayerSeat seat)
    {
        if (!TitlesEnabled(world) || seat.Projects is not { Titles: true, Badge: > 0 } view || _state is null)
            return (0, "", "");

        if (view.Badge == ChatBadge.Custom)
        {
            return BadgeRentals.FindCustomTitle(_state, seat.MemberKey, view.CustomTitle) is { } custom
                ? ((byte)ChatBadge.Custom, custom.Name, custom.Color)
                : ((byte)0, "", "");
        }

        bool active = ChatBadge.HasAward(_state.Awards.GetValueOrDefault(seat.MemberKey), view.Badge)
            || (!ChatBadge.IsAward(view.Badge) && view.Until > DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        return active ? (view.Style, "", "") : ((byte)0, "", "");
    }

    /// <summary>
    /// Capture an immutable copy on the game thread.
    /// </summary>
    internal string? Capture() => _state is null ? null : JsonSerializer.Serialize(_state);

    /// <summary>
    /// Preserve disabled projects across subsequent saves.
    /// </summary>
    internal void Load(string? json)
    {
        Arena = null;
        _state = json is null ? null : JsonSerializer.Deserialize<ProjectLedger>(json);
    }

    /// <summary>
    /// Once a save's clans and their players are restored: what an older save filed under clan ordinals goes under the clans' ids
    /// (<see cref="ProjectLedger.FileByClanId"/>).
    /// </summary>
    internal void ClansRestored(World world, PopulationData data) => _state?.FileByClanId(world, data);

    /// <summary>
    /// A clan is gone: its donations stay under its name, its members' proofs go (<see cref="ProjectLedger.Dissolved"/>).
    /// </summary>
    internal void ClanDissolved(PopulationData data, PlayerFaction clan)
    {
        _state?.Dissolved(data, clan);
        _works.RankAgain();
    }

    /// <summary>
    /// Recreate the district after town overrides have loaded and before restoring its people.
    /// </summary>
    internal void RestoreDistrict(World world, PopulationData data)
    {
        if (_state is { } state && (state.Tier > 0 || state.Plots.Count > 0) && Rules(world)?.Hub == true)
        {
            _works.Restore(world, data, state);
            if (_works.Available) return;
        }

        Counters = null;
        HubArena.Close(world);
        HubGround.Close(world, HubPaving.PatchId);
        HubGround.Close(world, HubFoundations.PatchId);
        foreach (var path in HubRoad.Descents) path.Close(world);
        foreach (var (_, road) in HubRoad.Streets) road.Close(world);
    }

    /// <summary>
    /// Only a player present for an actual defense of their own outpost qualifies.
    /// </summary>
    internal void RaidEnded(World world, RaidEnd raid)
    {
        if (!TitlesEnabled(world) || !raid.Reached || !raid.FoughtPlayer || raid.Outcome != RaidOutcome.Defeated) return;
        if (world.Buildings.FindTown(raid.Town.PlayerTown) is not { } town) return;
        if (world.SystemOf<PopulationSystem>() is not { } population) return;

        foreach (var seat in world.Players.Seats)
        {
            if (seat.Away || seat.Faction.Index != town.Owner) continue;
            if (BadgeRentals.HasDefender(world, seat, town)) Member(population.Data, seat).Defended = true;
        }
    }

    /// <summary>
    /// Clan ids and account keys survive reconnects, restarts and faction renames.
    /// </summary>
    Charter Member(PopulationData data, PlayerSeat seat)
    {
        var state = _state ??= new();
        string key = ProjectLedger.MemberKeyOf(data, seat.Faction, seat.MemberKey);
        if (!state.Members.TryGetValue(key, out var member)) state.Members.Add(key, member = new());

        return member;
    }

    /// <summary>
    /// The debug command gate checks the admin connection. Recheck server policy and the current tier here.
    /// </summary>
    internal void SetTier(World world, PopulationSystem population, DebugHubTier order)
    {
        if (Rules(world) is not { Hub: true, AdminHubTier: true } || _state is not { } state) return;
        if (order.To is < 0 or > 5 || order.From != state.Tier || order.To == state.Tier) return;

        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (_works.SetTier(world, population, state, order.To, now)) Maintain(world, now);
    }

    /// <summary>
    /// Commands are executed serially in the population input phase. Seat views stay on the once-per-second <see cref="Maintain"/> pass for server
    /// performance; clients predict free title toggles locally.
    /// </summary>
    internal void Apply(World world, PopulationSystem population, ProjectOrder order)
    {
        if (Rules(world) is not { } rules || world.Players.SeatOf(order) is not { Away: false, Faction.Exists: true } seat) return;
        if (seat.Projects is null || _state is null) return;

        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (order.Action == ProjectAction.Give)
        {
            if (rules.Hub) _works.Give(world, population, _state, seat, order, now, Open(world) ? Arena?.Board : null);
            return;
        }

        if (rules.Titles) BadgeRentals.Apply(world, population.Data, _state, seat, Member(population.Data, seat), order, now);
    }

    /// <summary>
    /// Refresh private menus and advance real-time construction once a second.
    /// </summary>
    internal void Maintain(World world, long now)
    {
        var rules = Rules(world);
        if (rules is null && _state is null) return;
        if (world.SystemOf<PopulationSystem>() is not { } population) return;

        var state = _state ??= new();
        bool hub = rules?.Hub == true;
        bool titles = rules?.Titles == true;
        Pause(state, hub, titles, now);

        if (hub) _works.Step(world, population, state, rules!, now);
        if (hub && state.Tier >= HubArena.First) Arena ??= new(state.Arena);
        bool venue = Open(world);
        Arena?.Configure(world, venue ? _works.ArenaSite : null, state.Tier);
        Arena?.Publish(world, venue);

        foreach (var seat in world.Players.Seats)
            RefreshSeat(world, population.Data, state, seat, hub, titles, now);

        _previous = now;
    }

    /// <summary>
    /// Recomputes one seat's private <see cref="ProgressionView"/> snapshot.
    /// </summary>
    void RefreshSeat(World world, PopulationData data, ProjectLedger state, PlayerSeat seat, bool hub, bool titles, long now)
    {
        if ((!hub && !titles) || seat.Away || !seat.Faction.Exists)
        {
            seat.Projects = null;
            return;
        }

        var record = hub ? Arena?.Pay(seat) : null;
        var member = titles ? Member(data, seat) : null;
        int awards = titles ? state.Awards.GetValueOrDefault(seat.MemberKey) : 0;
        IReadOnlyList<CustomTitle> customTitles = titles && state.CustomTitles.TryGetValue(seat.MemberKey, out var owned)
            ? [.. owned]
            : [];
        CustomTitle? activeCustom = member is { Badge: ChatBadge.Custom }
            ? BadgeRentals.FindCustomTitle(state, seat.MemberKey, member.CustomTitle)
            : null;
        bool pure = member is not null && BadgeRentals.Check(world, data, seat, member, awards, activeCustom, now, _previous);
        bool granted = member is { Badge: > 0 } && ChatBadge.HasAward(awards, member.Badge);
        bool shown = member is { Hidden: false, Badge: > 0 } && (activeCustom is not null || granted || member.Badge != ChatBadge.Inquisitor || pure);
        bool adminHub = hub && Rules(world)?.AdminHubTier == true && _works.Available;
        seat.Projects = new(hub && _works.Available, titles, state.Tier, state.Due, hub ? _works.Costs : [],
            shown ? member!.Badge : 0, member?.Badge ?? 0, member?.Ink ?? 0, member?.Terms ?? default, member?.Renew ?? false, pure, member?.Cpu ?? false,
            member?.Donations ?? 0, member?.Noble ?? false, member?.Defended ?? false, state.Contributors.Count)
        {
            Arena = Arena?.Board,
            ArenaNumber = hub ? Arena?.Number(seat.MemberKey) ?? 0 : 0,
            ArenaQueued = hub && Arena?.Queued(seat.MemberKey) == true,
            ArenaFighting = hub && Arena?.InFight(seat.MemberKey) == true,
            ArenaPit = hub ? Arena?.Location(seat.MemberKey) ?? 0 : 0,
            ArenaReply = seat.ArenaReply,
            HouseWins = record?.House ?? 0,
            HouseWait = record == null ? 0 : (int)Math.Clamp(record.Retry - now, 0, 60),
            Awards = awards,
            CustomTitle = activeCustom?.Name ?? "",
            CustomColor = activeCustom?.Color ?? "",
            CustomTitles = customTitles,
            Proofs = member?.Proofs ?? 0,
            AdminHubTier = adminHub,
            Leaderboard = hub ? _works.Leaderboard : [],
        };
    }

    /// <summary>
    /// Operator suspension freezes unfinished work and paid time. Offline downtime with the module enabled still counts.
    /// </summary>
    static void Pause(ProjectLedger state, bool hub, bool titles, long now)
    {
        if (!hub && state.HubPause == 0) state.HubPause = now;
        if (hub && state.HubPause > 0)
        {
            if (state.Due > 0) state.Due += Math.Max(0, now - state.HubPause);
            state.HubPause = 0;
        }

        if (!titles && state.TitlePause == 0)
        {
            state.TitlePause = now;
            foreach (var member in state.Members.Values) member.Renew = false;
        }

        if (titles && state.TitlePause > 0)
        {
            foreach (var member in state.Members.Values)
                member.Terms = member.Terms.Advance(state.TitlePause, Math.Max(0, now - state.TitlePause));

            state.TitlePause = 0;
        }
    }

    /// <summary>
    /// A fixed addition to the vendor's trading balance. Never compounded by saves, tier changes or stock refreshes.
    /// </summary>
    internal int VendorBonus(World world, int site) =>
        _state is { Tier: > 0 } state && Rules(world)?.Hub == true && _works.Serves(site) ? ProgressionView.VendorBonus(state.Tier) : 0;

    /// <summary>
    /// Extra Hub inventory enters the ordinary restock, never a second fill of the same shop.
    /// </summary>
    internal Data.Gameplay.SquadTemplate Stock(World world, int site, Data.Gameplay.SquadTemplate template) =>
        Rules(world)?.Hub == true && _state is { Tier: >= 3 } state ? _works.Stock(world, site, template, state.Tier) : template;

    /// <summary>
    /// Builds a read-only Hub restoration snapshot for web administration. Safe to call on the frame thread between ticks.
    /// </summary>
    internal HubAdminSnapshot HubSnapshot(World world)
    {
        var configured = world.Settings.Server?.Progression;
        bool enabled = configured is { Enabled: true, Hub: true };
        bool clans = world.Players.Mode == PlayerMode.FreeClans;
        var population = world.SystemOf<PopulationSystem>();
        if (enabled && clans && population is not null) _works.Locate(population.Data);

        bool active = enabled && clans && _works.Available;
        string status = !enabled ? "disabled"
            : !clans ? "not_clans"
            : !_works.Available ? "unavailable"
            : "active";

        var state = _state;
        int tier = state?.Tier ?? 0;
        long due = state?.Due ?? 0;
        var milestones = new HubMilestone[5];
        for (int i = 0; i < milestones.Length; i++)
        {
            int n = i + 1;
            milestones[i] = new HubMilestone(n, ProgressionView.Guards(n), HubStreets.Walkers(n), ProgressionView.Homes(n),
                HubDistrict.Merchants(n), ProgressionView.VendorBonus(n), n <= tier, due > 0 && n == tier + 1);
        }

        return new HubAdminSnapshot(
            enabled,
            active,
            status,
            configured?.AdminHubTier == true,
            state?.HubPause > 0,
            tier,
            milestones.Length,
            due,
            state?.Contributors.Count ?? 0,
            state?.Homes.Count ?? 0,
            state?.Plots.Count ?? 0,
            active ? _works.Costs : [],
            active ? _works.Leaderboard : [],
            milestones, Arena?.Board);
    }
}
