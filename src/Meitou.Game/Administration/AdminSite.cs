using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Channels;
using Meitou.Game.Host;
using Meitou.Game.Multiplayer;
using Meitou.Simulation.Replication.Hub;
using Meitou.Simulation.Replication.Protocol;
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
    ServerLive live) : IDisposable
{
    #region Hosting

    /// <summary>
    /// Starts only on explicit configuration, independently of Source RCON.
    /// </summary>
    internal static AdminSite? Start(GameHost host, ReplicationHub hub)
    {
        var options = host.GameOptions;
        if (!options.Server || options.StopWithHost || options.AdminPort is not { } port) return null;

        string? password = ServerHubHost.ResolveAdminPassword(options);
        if (string.IsNullOrEmpty(password))
        {
            Console.WriteLine("admin     disabled without MEITOU_ADMIN_PASSWORD or adminPassword in meitou.server.json");
            return null;
        }

        var address = IPAddress.Parse(options.AdminBind ?? "127.0.0.1");
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = [],
            ContentRootPath = AppContext.BaseDirectory,
        });
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.WebHost.ConfigureKestrel(server => server.Listen(address, port));
        builder.WebHost.ConfigureKestrel(server => server.Limits.MaxRequestBodySize = 8192);

        var web = builder.Build();
        var map = new AdminMap(host.Assets.Find("GUI_Map.dds"));
        var property = new AdminProperty(() => RconCommands.Scope(host));
        var history = new CharacterHistory(host.ActionLogs.Log);
        var load = new ServerLoad(hub.Stats, (options.ServerSettings() ?? new Meitou.Simulation.ServerScaling()).SendRate);
        var live = new ServerLive(host, hub.Stats);
        var site = new AdminSite(web, hub, map, property, history, load, live);
        var login = new OperatorLogin(password);
        web.Use((context, next) => Authenticate(context, next, login));
        web.MapGet("/", Page);
        web.MapGet("/api/history", history.Search);
        web.MapGet("/api/chat", site.Chat);
        web.MapGet("/api/map.png", map.Image);
        web.MapGet("/api/locations", map.Locations);
        web.MapGet("/api/property", property.Groups);
        web.MapGet("/api/load", load.Samples);
        web.MapGet("/api/live", live.Stats);
        web.MapPost("/api/rcon", site.Command);
        ListenFailure.Guard("admin", port, web.Start);

        hub.Published = site.Record;
        return site;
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
        history.Dispose();
        _pending.Writer.TryComplete();
        while (_pending.Reader.TryRead(out var item)) item.Reply.TrySetCanceled();

        app.StopAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
        app.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    #endregion

    #region Operator requests

    /// <summary>
    /// Bounded work shared by all browser sessions.
    /// </summary>
    readonly Channel<(string Line, TaskCompletionSource<string> Reply)> _pending =
        Channel.CreateBounded<(string, TaskCompletionSource<string>)>(32);

    /// <summary>
    /// Recent accepted lines with the time (UTC) each was accepted at, newest last.
    /// </summary>
    readonly Queue<(ChatLine Line, DateTime At)> _chat = new();

    /// <summary>
    /// Serves only the embedded dashboard, independent of the working directory.
    /// </summary>
    static IResult Page() => Results.Stream(typeof(AdminSite).Assembly.GetManifestResourceStream("AdminPage")!, "text/html; charset=utf-8");

    /// <summary>
    /// Copy accepted lines under the same lock used by the hub callback. The page shows each line's time in the browser's time zone.
    /// </summary>
    IResult Chat()
    {
        (ChatLine Line, DateTime At)[] lines;
        lock (_chat) lines = [.. _chat.Reverse()];

        return Results.Json(lines.Select(static entry => new
        {
            channel = entry.Line.Channel == ChatChannel.Custom && entry.Line.CustomChannelName.Length > 0
                ? entry.Line.CustomChannelName
                : entry.Line.Channel.ToString(),
            entry.Line.Sender,
            entry.Line.Text,
            entry.Line.IsAdmin,
            time = entry.At,
        }));
    }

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
    /// Keeps the load charts' history (<see cref="ServerLoad.Measure"/>); <paramref name="tickMs"/> is the world's average tick time.
    /// </summary>
    internal void Measure(double tickMs) => load.Measure(tickMs);

    /// <summary>
    /// Samples what the page shows of the world, then runs a bounded batch of the same commands as the TCP listener.
    /// </summary>
    internal void Poll(RconCommands commands)
    {
        map.Update(hub);
        property.Update();
        live.Update();

        for (int i = 0; i < 4 && _pending.Reader.TryRead(out var item); i++)
        {
            var reply = item.Reply;
            commands.Execute(item.Line, reply.SetResult, log: item.Line is not ("players --json" or "bans --json" or "warnings --json"));
        }
    }

    /// <summary>
    /// Keep a bounded, memory-only transcript.
    /// </summary>
    void Record(ChatLine line)
    {
        lock (_chat)
        {
            if (_chat.Count == 100) _chat.Dequeue();

            _chat.Enqueue((line, DateTime.UtcNow));
        }
    }

    #endregion
}
