using System.Text.Json;
using Meitou.Simulation;
using Meitou.Simulation.Progression;
using Microsoft.AspNetCore.Http;

namespace Meitou.Game.Administration;

/// <summary>
/// Read-only Hub restoration progress for the dedicated server dashboard. Sampled on the frame thread once a second.
/// </summary>
sealed class AdminHub(Func<World?> world, Func<bool> configuredEnabled)
{
    #region Snapshot records

    /// <summary>
    /// One resource balance of the open bill.
    /// </summary>
    sealed record CostItem(string Id, string Name, int Paid, int Target);

    /// <summary>
    /// One clan's cumulative donated total for a resource.
    /// </summary>
    sealed record RankItem(string Clan, long Amount);

    /// <summary>
    /// Per-resource contributor leaderboard with its cumulative total.
    /// </summary>
    sealed record BoardItem(string Id, string Name, long Total, RankItem[] Ranks);

    /// <summary>
    /// One restoration tier row.
    /// </summary>
    sealed record MilestoneItem(int Tier, int Guards, int Walkers, int Homes, int Merchants, int VendorBonus, bool Completed, bool Building);

    /// <summary>
    /// Published JSON payload returned by <c>GET /api/hub</c>.
    /// </summary>
    sealed record Payload(int Version, bool Enabled, bool Active, string Status, bool AdminHubTier, bool Paused, int Tier, int MaxTier,
        long Due, int Contributors, int RestoredHomes, int BuiltPlots, CostItem[] Costs, BoardItem[] Leaderboard, MilestoneItem[] Milestones, ArenaView? Arena = null);

    /// <summary>
    /// Cached payload together with its pre-serialized JSON body and change-detection key.
    /// </summary>
    sealed record Cached(int Version, string Key, string Json);

    #endregion

    #region State and sampling

    /// <summary>
    /// Minimum interval between frame-thread samples (ms), matching <see cref="World.Projects"/> maintenance.
    /// </summary>
    const int EveryMs = 1000;

    /// <summary>
    /// Camel-case serializer matching <c>Results.Json</c> defaults for the browser page.
    /// </summary>
    static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Latest immutable snapshot served to HTTP requests.
    /// </summary>
    volatile Cached _cached = Serialize(0, "", BuildUnloaded(configuredEnabled()));

    /// <summary>
    /// Earliest tick to sample the world again.
    /// </summary>
    long _next;

    /// <summary>
    /// Samples Hub progress on the frame thread at most once per second.
    /// </summary>
    internal void Update()
    {
        long now = Environment.TickCount64;
        if (now < _next) return;

        _next = now + EveryMs;
        var current = world();
        var body = current is null ? BuildUnloaded(configuredEnabled()) : BuildFromWorld(current.Projects.HubSnapshot(current));
        string key = JsonSerializer.Serialize(body, JsonOptions);
        var previous = _cached;
        if (previous.Version > 0 && previous.Key == key) return;

        int nextVersion = previous.Version + 1;
        _cached = Serialize(nextVersion, key, body with { Version = nextVersion });
    }

    /// <summary>
    /// Returns the latest Hub progress JSON, or 204 when the browser already has this version.
    /// </summary>
    internal IResult Progress(int? version)
    {
        var current = _cached;
        if (version == current.Version) return Results.NoContent();

        return Results.Text(current.Json, "application/json; charset=utf-8");
    }

    /// <summary>
    /// Placeholder payload before a world finishes loading.
    /// </summary>
    static Payload BuildUnloaded(bool enabled) =>
        new(0, enabled, false, enabled ? "loading" : "disabled", false, false, 0, 5, 0, 0, 0, 0, [], [], []);

    /// <summary>
    /// Maps a simulation <see cref="HubAdminSnapshot"/> into its dashboard wire record.
    /// </summary>
    static Payload BuildFromWorld(HubAdminSnapshot snap)
    {
        var costs = snap.Costs.Select(c => new CostItem(c.Id, c.Name, c.Paid, c.Target)).ToArray();
        var boards = snap.Leaderboard.Select(b =>
        {
            var ranks = b.Ranks.Select(r => new RankItem(r.Clan, r.Amount)).ToArray();
            long total = ranks.Sum(r => r.Amount);
            return new BoardItem(b.Id, b.Name, total, ranks);
        }).ToArray();
        var milestones = snap.Milestones.Select(m =>
            new MilestoneItem(m.Tier, m.Guards, m.Walkers, m.Homes, m.Merchants, m.VendorBonus, m.Completed, m.Building)).ToArray();

        return new Payload(0, snap.Enabled, snap.Active, snap.Status, snap.AdminHubTier, snap.Paused, snap.Tier, snap.MaxTier,
            snap.Due, snap.Contributors, snap.RestoredHomes, snap.BuiltPlots, costs, boards, milestones, snap.Arena);
    }

    /// <summary>
    /// Stores the serialized response alongside the version-independent comparison key.
    /// </summary>
    static Cached Serialize(int version, string key, Payload payload) =>
        new(version, key, JsonSerializer.Serialize(payload, JsonOptions));

    #endregion
}
