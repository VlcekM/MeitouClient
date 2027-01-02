using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Channels;
using Meitou.Game.Host;
using Meitou.Game.Multiplayer;
using Meitou.Simulation.Replication.Hub;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Meitou.Game.Administration;

/// <summary>
/// Dedicated server dashboard. Only the frame thread reads the hub or runs operator commands.
/// </summary>
sealed class AdminSite(WebApplication app, ReplicationHub hub, AdminMap map, AdminProperty property, CharacterHistory history, ServerLoad load,
    ServerLive live, EconomyMonitor? economy, AdminSaves saves, AdminTickets tickets, AdminHub hubProgress) : IDisposable
{
    #region Hosting

    /// <summary>
    /// Starts only on explicit configuration, independently of Source RCON.
    /// </summary>
    internal static AdminSite? Start(GameHost host, ReplicationHub hub, ServerWorkload? workload)
    {
        var options = host.GameOptions;
        if (!options.Server || workload is null || options.AdminPort is not { } port) return null;

        string? password = ServerHubHost.ResolveAdminPassword(options);
        if (string.IsNullOrEmpty(password))
        {
            Console.WriteLine("admin     disabled without MEITOU_ADMIN_PASSWORD or adminPassword in meitou.server.json");
            return null;
        }

        var web = BuildServer(IPAddress.Parse(options.AdminBind ?? "127.0.0.1"), port);
        var map = new AdminMap(host.Assets.Find("GUI_Map.dds"));
        var property = new AdminProperty(() => RconCommands.Scope(host));
        var history = new CharacterHistory(host.ActionLogs.Log);
        var sendRate = (options.ServerSettings() ?? new Meitou.Simulation.ServerScaling()).SendRate;
        var load = new ServerLoad(host, hub.Stats, sendRate, workload);
        var live = new ServerLive(host, hub.Stats, workload);
        var chat = new AdminChat(hub);
        var saves = new AdminSaves(() => host.Saves.Busy() || host.Saves.RequestPending);
        var tickets = new AdminTickets(hub);
        var hubProgress = new AdminHub(() => RconCommands.Scope(host)?.World,
            () => options.ServerSettings()?.Progression is { Enabled: true, Hub: true });
        var site = new AdminSite(web, hub, map, property, history, load, live, host.ServerHub?.Economy, saves, tickets, hubProgress);

        site.MapRoutes(new OperatorLogin(password), chat, tickets, hubProgress);
        ListenFailure.Guard("admin", port, web.Start);
        hub.Published = chat.Record;
        hub.AdminAction = site.Audit;

        return site;
    }

    /// <summary>
    /// Binds the admin listener and limits the request body to a console command.
    /// </summary>
    static WebApplication BuildServer(IPAddress address, int port)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = [],
            ContentRootPath = AppContext.BaseDirectory,
        });
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.WebHost.ConfigureKestrel(server => server.Listen(address, port));
        builder.WebHost.ConfigureKestrel(server => server.Limits.MaxRequestBodySize = 8192);

        return builder.Build();
    }

    /// <summary>
    /// Requires operator authentication for every route, including the page and its assets.
    /// </summary>
    void MapRoutes(OperatorLogin login, AdminChat chat, AdminTickets tickets, AdminHub hubProgress)
    {
        app.Use((context, next) => Authenticate(context, next, login));
        app.MapGet("/", Page);
        app.MapGet("/meitou.png", Icon);
        app.MapGet("/api/languages", AdminLanguages.ForBrowser);
        app.MapGet("/api/history", history.Search);
        app.MapGet("/api/chat", chat.Lines);
        app.MapGet("/api/tickets", tickets.List);
        app.MapPost("/api/tickets/{id:int}/reply", tickets.Reply);
        app.MapGet("/api/hub", hubProgress.Progress);
        app.MapGet("/api/map.png", map.Image);
        app.MapGet("/api/locations", map.Locations);
        app.MapGet("/api/property", property.Groups);
        app.MapGet("/api/load", load.Samples);
        app.MapGet("/api/live", live.Stats);
        app.MapGet("/api/economy", Economy);
        app.MapGet("/api/saves/download", saves.Download);
        app.MapPost("/api/saves/upload", saves.Upload);
        app.MapPost("/api/rcon", Command);
    }

    /// <summary>
    /// Protects the page and API, including against cross-origin form submissions.
    /// </summary>
    static Task Authenticate(HttpContext context, RequestDelegate next, OperatorLogin login)
    {
        var request = context.Request;
        var response = context.Response;
        response.Headers.CacheControl = "no-store";
        response.Headers.XFrameOptions = "DENY";
        response.Headers.XContentTypeOptions = "nosniff";
        string origin = request.Headers.Origin.ToString();
        if (origin.Length > 0 && origin != $"{request.Scheme}://{request.Host}")
        {
            response.StatusCode = 403;
            return Task.CompletedTask;
        }

        if (AuthenticationHeaderValue.TryParse(request.Headers.Authorization, out var header)
            && header.Scheme.Equals("Basic", StringComparison.OrdinalIgnoreCase) && header.Parameter is { } encoded)
        {
            byte[] buffer = new byte[encoded.Length];
            if (Convert.TryFromBase64String(encoded, buffer, out int length))
            {
                string credentials = Encoding.UTF8.GetString(buffer, 0, length);
                string address = context.Connection.RemoteIpAddress?.ToString() ?? "";
                if (credentials.StartsWith("admin:", StringComparison.Ordinal)
                    && login.CheckPassword(address, credentials[6..]) == OperatorLogin.AuthResult.Granted)
                    return next(context);
            }
        }

        response.Headers.WWWAuthenticate = "Basic realm=Meitou, charset=\"UTF-8\"";
        response.StatusCode = 401;
        return Task.CompletedTask;
    }

    /// <summary>
    /// Stop accepting commands before releasing the listener.
    /// </summary>
    public void Dispose()
    {
        hub.Published = null;
        hub.AdminAction = null;
        history.Dispose();
        tickets.Dispose();
        _pending.Writer.TryComplete();
        while (_pending.Reader.TryRead(out var item)) item.Reply.TrySetCanceled();

        app.StopAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
        app.DisposeAsync().AsTask().GetAwaiter().GetResult();
        saves.Dispose();
    }

    #endregion

    #region Operator requests

    /// <summary>
    /// Bounded work shared by all browser sessions.
    /// </summary>
    readonly Channel<(string Line, TaskCompletionSource<string> Reply)> _pending =
        Channel.CreateBounded<(string, TaskCompletionSource<string>)>(32);

    /// <summary>
    /// Serves only the embedded dashboard, independent of the working directory.
    /// </summary>
    static IResult Page() => Results.Stream(typeof(AdminSite).Assembly.GetManifestResourceStream("AdminPage")!, "text/html; charset=utf-8");

    /// <summary>
    /// The same planet and moon as the game window.
    /// </summary>
    static IResult Icon() => Results.Stream(typeof(AdminSite).Assembly.GetManifestResourceStream("meitou-128.png")!, "image/png");

    /// <summary>
    /// Serves the dedicated server economy report, or 204 when economy monitoring is unavailable.
    /// </summary>
    IResult Economy(HttpRequest request) => economy is { } monitor ? monitor.HttpReport(request) : Results.NoContent();

    /// <summary>
    /// A JSON string is one RCON command. Require a custom header to exclude simple cross-origin requests.
    /// </summary>
    async Task<IResult> Command(HttpRequest request)
    {
        if (!request.HasJsonContentType() || request.Headers["X-Meitou"] != "admin") return Results.BadRequest();

        string? line = await request.ReadFromJsonAsync<string>(request.HttpContext.RequestAborted);
        if (string.IsNullOrWhiteSpace(line) || line.Contains('\n') || line.Contains('\r')) return Results.BadRequest();

        var reply = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_pending.Writer.TryWrite((line, reply))) return Results.StatusCode(503);

        return Results.Text(await reply.Task.WaitAsync(request.HttpContext.RequestAborted), "text/plain");
    }

    /// <summary>
    /// Records an operator's cheat or world edit in the history (<see cref="RconCommands.Audit"/>).
    /// </summary>
    internal void Audit(Meitou.Simulation.World world, string line) => history.Admin(world, line);

    /// <summary>
    /// Records an admin action sent by a connected client in the history (<see cref="ReplicationHub.AdminAction"/>).
    /// </summary>
    internal void Audit(AdminAuditEvent entry) => history.Admin(entry.World, entry.Actor, entry.Faction, entry.X, entry.Z, entry.Detail);

    /// <summary>
    /// Samples what the page shows of the world, then runs a bounded batch of the same commands as the TCP listener.
    /// </summary>
    internal void Poll(RconCommands commands)
    {
        map.Update(hub);
        property.Update();
        load.Measure();
        live.Update();
        tickets.Poll();
        hubProgress.Update();

        for (int i = 0; i < 4 && _pending.Reader.TryRead(out var item); i++)
        {
            var reply = item.Reply;
            bool poll = item.Line is "players --json" or "players --json --total" or "bans --json" or "warnings --json";
            commands.Execute(item.Line, reply.SetResult, log: !poll);
        }
    }

    #endregion
}
