using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Meitou.Data.Textures;
using Meitou.Game.Ui;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Host;

/// <summary>
/// One feedback report as the host hands it over: the form, the game's details (with each load order entry's workshop item, null when none), the
/// screenshot and the navmesh screenshot being encoded, the camera's location and the save being written (a temporary folder), each null when not
/// sent, the paths of the logs sent (log.txt and the action and dialogue logs, those that exist), the session mode (singleplayer, multiplayer-host,
/// multiplayer-client or title), and the sanitized <c>meitou.user.json</c> text (null when not sent). <paramref name="Names"/> hides the user name
/// and the save names in the logs and the form's texts as they are sent (the settings come hidden by it already). In multiplayer the save is the
/// server's: <paramref name="ServerSave"/> asks the server to save and upload it to the report (given its upload token) and answers null once it has,
/// else why not.
/// </summary>
sealed record FeedbackPackage(FeedbackForm Form, string Version, string Commit, string Platform, IReadOnlyList<string> Mods,
    IReadOnlyList<ulong?> Workshop, Task<byte[]>? Screenshot, Task<byte[]>? Navmesh, string? Location, string? SaveFolder, Task? SaveWritten,
    IReadOnlyList<string> Logs, SaveNames Names, string? Mode = null, string? Settings = null, Func<string, Task<string?>>? ServerSave = null);

/// <summary>
/// A sent report's GitHub issue (or Discord forum post when <paramref name="Discord"/> is true, with <paramref name="Number"/> = 0), or why it was
/// not sent.
/// </summary>
readonly record struct FeedbackResult(int Number, string? Url, string? Error, bool Discord = false);

/// <summary>
/// Sends a feedback report to the reports service (services/Meitou.Services, docs/feedback.md): the form first, then each
/// attachment as its own upload (Cloudflare takes at most 100 MB a request), then the send that opens the issue.
/// </summary>
static class FeedbackSender
{
    /// <summary>
    /// The reports service (services/Meitou.Services).
    /// </summary>
    internal const string ServiceUrl = Online.MeitouService.Url;
    /// <summary>
    /// The service's limit for the zipped save.
    /// </summary>
    const long SaveMax = 95_000_000;
    /// <summary>
    /// How long one call to the feedback service may take (uploads are large).
    /// </summary>
    internal static readonly TimeSpan UploadTimeout = TimeSpan.FromMinutes(30);
    /// <summary>
    /// The client for the feedback service.
    /// </summary>
    static readonly HttpClient Http = new() { Timeout = UploadTimeout };

    /// <summary>
    /// The one way to choose where a feedback save is written: a save folder in a new temporary folder of its own, which the send deletes
    /// (<see cref="DeleteSaveFolder"/>); never build the path inline.
    /// </summary>
    internal static string NewSaveFolder() =>
        Path.Combine(Path.GetTempPath(), $"meitou-feedback-{Guid.NewGuid():N}", $"feedback-{DateTime.Now:yyyyMMdd-HHmmss}");

    /// <summary>
    /// Deletes the temporary folder of a feedback save folder made by <see cref="NewSaveFolder"/>, and the zip beside it; never throws.
    /// </summary>
    static void DeleteSaveFolder(string folder)
    {
        try
        {
            if (Path.GetDirectoryName(folder) is { } temp && Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// The report sent; <paramref name="status"/> hears each step. Never throws: a failure is the result's error, for the form.
    /// </summary>
    public static async Task<FeedbackResult> Send(FeedbackPackage p, Action<string> status)
    {
        string? temp = p.SaveFolder is null ? null : Path.GetDirectoryName(p.SaveFolder);
        try
        {
            return await SendReport(p, status, temp);
        }
        catch (Refused e)
        {
            return new(0, null, e.Message);
        }
        catch (HttpRequestException e)
        {
            return new(0, null, $"Could not reach the feedback service: {e.Message}");
        }
        catch (TaskCanceledException)
        {
            return new(0, null, "The feedback service took too long to answer. Try again.");
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"feedback  not sent: {e}");
            return new(0, null, $"Could not send: {e.Message}");
        }
        finally
        {
            if (p.SaveFolder is not null) DeleteSaveFolder(p.SaveFolder);
        }
    }

    /// <summary>
    /// The report's steps: the screenshots, the zipped save and the log made ready, the form sent, each attachment uploaded, the issue opened.
    /// </summary>
    static async Task<FeedbackResult> SendReport(FeedbackPackage p, Action<string> status, string? temp)
    {
        byte[]? png = p.Screenshot is null ? null : await p.Screenshot;
        byte[]? navPng = p.Navmesh is null ? null : await p.Navmesh;
        string? zip = null;
        if (p.SaveFolder is not null)
        {
            await p.SaveWritten!;
            status("Zipping the save...");
            zip = Path.Combine(temp!, "save.zip");
            long size = await ZipSave(p.SaveFolder, zip);
            if (size > SaveMax) return new(0, null, $"The save is {Mb(size)} zipped, over the 95 MB limit. Untick it to send without it.");
        }
        byte[]? log = p.Logs.Count == 0 ? null : await Task.Run(() => GzipLogs(p.Logs, p.Names));
        byte[]? settings = p.Settings is null ? null : Encoding.UTF8.GetBytes(p.Settings);

        status("Sending...");
        string token = await CreateReport(p, png, navPng, zip, log, settings);
        await UploadAttachments(token, png, navPng, zip, log, settings, status);
        if (p.ServerSave is not null)
        {
            status("The server is saving the game and sending the save...");
            if (await p.ServerSave(token) is { } why) return new(0, null, why);
        }
        status(p.Form.Kind == FeedbackPanel.KindFeature ? "Posting to Discord..." : "Opening the issue...");
        var issue = await Answer(await Http.PostAsync($"{ServiceUrl}/feedback/{token}/send", null));
        int number = (int)issue["number"]!;
        bool discord = string.Equals((string?)issue["destination"], "discord", StringComparison.Ordinal) || number == 0;
        return new(number, (string)issue["url"]!, null, discord);
    }

    /// <summary>
    /// Sends the form (with which attachments follow) and returns the report's upload token.
    /// </summary>
    static async Task<string> CreateReport(FeedbackPackage p, byte[]? png, byte[]? navPng, string? zip, byte[]? log, byte[]? settings)
    {
        var form = new JsonObject
        {
            ["title"] = p.Names.Hide(p.Form.Title),
            ["body"] = p.Names.Hide(p.Form.Body),
            ["version"] = p.Version,
            ["commit"] = p.Commit,
            ["platform"] = p.Platform,
            ["mode"] = p.Mode,
            ["kind"] = p.Form.Kind,
            ["discord"] = p.Form.Discord,
            ["github"] = p.Form.Github,
            ["mods"] = new JsonArray([.. p.Mods.Select(m => (JsonNode)m)]),
            ["workshop"] = new JsonArray([.. p.Workshop.Select(id => (JsonNode?)id?.ToString(CultureInfo.InvariantCulture))]),
            ["screenshot"] = png is not null,
            ["navmesh"] = navPng is not null,
            ["location"] = p.Location,
            ["save"] = zip is not null || p.ServerSave is not null,
            ["log"] = log is not null,
            ["settings"] = settings is not null,
        };
        var content = new StringContent(form.ToJsonString(), Encoding.UTF8, "application/json");
        var created = await Answer(await Http.PostAsync($"{ServiceUrl}/feedback", content));
        return (string)created["token"]!;
    }

    /// <summary>
    /// Uploads each attachment of the report, one request each, the save with its progress.
    /// </summary>
    static async Task UploadAttachments(string token, byte[]? png, byte[]? navPng, string? zip, byte[]? log, byte[]? settings,
        Action<string> status)
    {
        if (png is not null)
        {
            status("Uploading the screenshot...");
            await Put(token, "screenshot", new ByteArrayContent(png), "image/png");
        }
        if (navPng is not null)
        {
            status("Uploading the navmesh screenshot...");
            await Put(token, "navmesh", new ByteArrayContent(navPng), "image/png");
        }
        if (zip is not null)
        {
            long size = new FileInfo(zip).Length;
            int shown = -1;
            await Put(token, "save", new FileUpload(zip, sent =>
            {
                int percent = (int)(sent * 100 / Math.Max(1, size));
                if (percent != shown) status($"Uploading the save ({Mb(size)}): {shown = percent}%");
            }), "application/zip");
        }
        if (log is not null)
        {
            status("Uploading the logs...");
            await Put(token, "log", new ByteArrayContent(log), "application/gzip");
        }
        if (settings is not null)
        {
            status("Uploading the settings...");
            try
            {
                await Put(token, "settings", new ByteArrayContent(settings), "application/json");
            }
            catch (Refused)
            {
                // The settings are optional: a service from before them answers "no such form" to the upload; the report goes without them.
            }
        }
    }

    /// <summary>
    /// GitHub shows an image in an issue only up to 5 MB (its proxy refuses more): the PNG stays under this.
    /// </summary>
    const int PngMax = 4_500_000;

    /// <summary>
    /// The screenshot as a PNG of at most 2560 × 1440 and <see cref="PngMax"/> bytes: scaled down to fit that size, then by three quarters again
    /// while the file is larger (a 1440p frame of the world is about 5.6 MB, at 1920 × 1080 under the limit).
    /// </summary>
    public static byte[] Png(byte[] rgba, int width, int height)
    {
        double scale = Math.Min(1, Math.Min(2560.0 / width, 1440.0 / height));
        while (true)
        {
            int w = Math.Max(1, (int)(width * scale)), h = Math.Max(1, (int)(height * scale));
            var pixels = w == width && h == height ? rgba : Shrink(rgba, width, height, w, h);
            using var png = new MemoryStream();
            PngWriter.Write(png, w, h, pixels);
            if (png.Length <= PngMax || w < 640) return png.ToArray();
            scale *= 0.75;
        }
    }

    /// <summary>
    /// The picture at <paramref name="w"/> × <paramref name="h"/>, each pixel the average of the source pixels it covers.
    /// </summary>
    static byte[] Shrink(byte[] rgba, int width, int height, int w, int h)
    {
        var small = new byte[w * h * 4];
        Span<int> sum = stackalloc int[4];
        for (int y = 0; y < h; y++)
        {
            int y0 = y * height / h, y1 = Math.Max(y0 + 1, (y + 1) * height / h);
            for (int x = 0; x < w; x++)
            {
                int x0 = x * width / w, x1 = Math.Max(x0 + 1, (x + 1) * width / w);
                sum.Clear();
                for (int sy = y0; sy < y1; sy++)
                    for (int sx = x0; sx < x1; sx++)
                        for (int c = 0; c < 4; c++) sum[c] += rgba[(sy * width + sx) * 4 + c];
                int n = (y1 - y0) * (x1 - x0);
                for (int c = 0; c < 4; c++) small[(y * w + x) * 4 + c] = (byte)(sum[c] / n);
            }
        }
        return small;
    }

    /// <summary>
    /// win, linux or mac; a Windows build under Wine or Proton (its registry has a Software\Wine key) is proton (as the launcher's reports).
    /// </summary>
    public static string Platform()
    {
        if (OperatingSystem.IsLinux()) return "linux";
        if (OperatingSystem.IsMacOS()) return "mac";
        if (OperatingSystem.IsWindows())
        {
            using var wine = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Wine");
            if (wine is not null) return "proton";
        }
        return "win";
    }

    /// <summary>
    /// The logs as one gzipped text, the service's single log attachment (GameLog keeps each under 10 MiB), read while the game goes on writing
    /// them, with the user name and the save names hidden (<see cref="SaveNames.Hide"/>; the files on disk keep the save names, and lines written by
    /// an older game still hold the user name). With more than one, each starts with a line naming its file.
    /// </summary>
    static byte[] GzipLogs(IReadOnlyList<string> paths, SaveNames names)
    {
        using var packed = new MemoryStream();
        using (var gz = new GZipStream(packed, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            foreach (string path in paths)
            {
                if (paths.Count > 1) gz.Write(Encoding.UTF8.GetBytes($"======== {Path.GetFileName(path)} ========\n"));
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(file, Encoding.UTF8);
                gz.Write(Encoding.UTF8.GetBytes(names.Hide(reader.ReadToEnd())));
            }
        }
        return packed.ToArray();
    }

    /// <summary>
    /// Uploads one part of a report (<paramref name="kind"/>) under its token; a refusal throws <see cref="Refused"/>.
    /// </summary>
    static async Task Put(string token, string kind, HttpContent content, string type)
    {
        content.Headers.ContentType = new MediaTypeHeaderValue(type);
        using var response = await Http.PutAsync($"{ServiceUrl}/feedback/{token}/{kind}", content);
        if (!response.IsSuccessStatusCode) await Answer(response);
    }

    /// <summary>
    /// The service's JSON answer; a refusal throws <see cref="Refused"/> with its reason.
    /// </summary>
    static async Task<JsonNode> Answer(HttpResponseMessage response)
    {
        using (response)
        {
            string text = await response.Content.ReadAsStringAsync();
            JsonNode? json = null;
            try
            {
                json = text.Length > 0 ? JsonNode.Parse(text) : null;
            }
            catch (System.Text.Json.JsonException)
            {
            }
            if (response.IsSuccessStatusCode && json is not null) return json;
            string reason = (json as JsonObject)?["error"]?.ToString()
                ?? (response.StatusCode == HttpStatusCode.TooManyRequests
                    ? "too many requests, try again later"
                    : $"HTTP {(int)response.StatusCode}");
            throw new Refused($"The feedback service refused it: {reason}.");
        }
    }

    /// <summary>
    /// Bytes as megabytes to one decimal ("12.3 MB").
    /// </summary>
    static string Mb(long bytes) => (bytes / 1_000_000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " MB";

    /// <summary>
    /// Zips the save <paramref name="folder"/> (with its folder) into <paramref name="zip"/>; the zip's size.
    /// </summary>
    static async Task<long> ZipSave(string folder, string zip)
    {
        await Task.Run(() => ZipFile.CreateFromDirectory(folder, zip, CompressionLevel.Optimal, includeBaseDirectory: true));
        return new FileInfo(zip).Length;
    }

    /// <summary>
    /// On a server: zips the feedback save written into <paramref name="folder"/> and uploads it as the save of the report whose upload token is
    /// <paramref name="token"/> (a player's <see cref="HostRequestKind.FeedbackSave"/>); how it ended. Never throws; the folder is deleted
    /// (<see cref="NewSaveFolder"/>).
    /// </summary>
    public static async Task<HostResult> SendServerSave(string token, string folder, Task written)
    {
        try
        {
            await written;
            string zip = Path.Combine(Path.GetDirectoryName(folder)!, "save.zip");
            long size = await ZipSave(folder, zip);
            if (size > SaveMax)
            {
                Console.WriteLine($"feedback  a player's save not sent: {Mb(size)} zipped, over the limit");
                return HostResult.TooLarge;
            }
            await Put(token, "save", new FileUpload(zip, _ => { }), "application/zip");
            Console.WriteLine($"feedback  a player's save sent ({Mb(size)})");
            return HostResult.Ok;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"feedback  a player's save not sent: {e.Message}");
            return HostResult.Failed;
        }
        finally
        {
            DeleteSaveFolder(folder);
        }
    }

    /// <summary>
    /// A refusal of the feedback service, with its reason for the player.
    /// </summary>
    sealed class Refused(string message) : Exception(message);

    /// <summary>
    /// A file sent from the disk, telling how much has gone.
    /// </summary>
    sealed class FileUpload(string path, Action<long> sent) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            await using var file = File.OpenRead(path);
            var buffer = new byte[1 << 16];
            long total = 0;
            int read;
            while ((read = await file.ReadAsync(buffer)) > 0)
            {
                await stream.WriteAsync(buffer.AsMemory(0, read));
                sent(total += read);
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = new FileInfo(path).Length;
            return true;
        }
    }
}