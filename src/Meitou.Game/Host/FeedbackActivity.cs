using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Meitou.Content;
using Meitou.Game.Ui;

namespace Meitou.Game.Host;

/// <summary>
/// Tracks GitHub issues opened by the player's feedback button in <c>%LocalAppData%/Meitou/feedback-issues.json</c>
/// (<see cref="DataFolder.Root"/>) and checks them asynchronously on the main menu for new comments or closed/reopened state changes
/// (docs/feedback.md). Any network, parsing or I/O error is swallowed so the game is never interrupted.
/// </summary>
static class FeedbackActivity
{
    #region Storage

    /// <summary>
    /// One tracked feedback issue kept on disk.
    /// </summary>
    sealed class TrackedIssue
    {
        /// <summary>
        /// The GitHub issue number.
        /// </summary>
        public int Number { get; set; }

        /// <summary>
        /// The issue's GitHub URL.
        /// </summary>
        public string Url { get; set; } = "";

        /// <summary>
        /// The issue's title as sent (or last read from GitHub).
        /// </summary>
        public string Title { get; set; } = "";

        /// <summary>
        /// The last seen GitHub issue state (<c>open</c> or <c>closed</c>).
        /// </summary>
        public string State { get; set; } = "open";

        /// <summary>
        /// The last seen comment count on the issue.
        /// </summary>
        public int Comments { get; set; }

        /// <summary>
        /// The last HTTP ETag returned by GitHub for this issue, sent via <c>If-None-Match</c> so unchanged issues do not spend rate limit.
        /// </summary>
        public string? ETag { get; set; }
    }

    /// <summary>
    /// Guards reads and writes of <see cref="StorePath"/> across the frame thread and the background check.
    /// </summary>
    static readonly object FileLock = new();

    /// <summary>
    /// JSON options for <see cref="StorePath"/>.
    /// </summary>
    static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    /// <summary>
    /// Path of the tracked feedback issues list (<c>%LocalAppData%/Meitou/feedback-issues.json</c>).
    /// </summary>
    internal static string StorePath => DataFolder.Folder("feedback-issues.json");

    /// <summary>
    /// Adds a newly created feedback issue to <see cref="StorePath"/>; never throws.
    /// </summary>
    internal static void Record(int number, string url, string? title)
    {
        if (number <= 0 || string.IsNullOrWhiteSpace(url)) return;

        try
        {
            lock (FileLock)
            {
                var list = LoadUnlocked();
                if (list.Any(i => string.Equals(i.Url, url, StringComparison.OrdinalIgnoreCase))) return;

                list.Add(new TrackedIssue
                {
                    Number = number,
                    Url = url,
                    Title = title ?? "",
                    State = "open",
                    Comments = 0,
                });
                SaveUnlocked(list);
            }
        }
        catch (Exception)
        {
        }
    }

    /// <summary>
    /// Loads the tracked issues list (caller holds <see cref="FileLock"/>); returns an empty list when missing or unreadable.
    /// </summary>
    static List<TrackedIssue> LoadUnlocked()
    {
        try
        {
            if (!File.Exists(StorePath)) return [];

            return JsonSerializer.Deserialize<List<TrackedIssue>>(File.ReadAllText(StorePath), JsonOptions) ?? [];
        }
        catch (Exception)
        {
            return [];
        }
    }

    /// <summary>
    /// Writes <paramref name="list"/> atomically to <see cref="StorePath"/> (caller holds <see cref="FileLock"/>).
    /// </summary>
    static void SaveUnlocked(List<TrackedIssue> list)
    {
        Directory.CreateDirectory(DataFolder.Root);
        string temp = StorePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(list, JsonOptions));
        File.Move(temp, StorePath, overwrite: true);
    }

    #endregion

    #region Activity Check

    /// <summary>
    /// One issue with new activity to show to the player.
    /// </summary>
    sealed record IssueUpdate(int Number, string Url, string Title, bool StateChanged, string State, int NewComments);

    /// <summary>
    /// Least time between background checks in one run.
    /// </summary>
    static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(15);

    /// <summary>
    /// Most recent issues checked per pass, so a long list cannot exhaust GitHub's unauthenticated rate limit.
    /// </summary>
    const int MaxCheckedPerRun = 20;

    /// <summary>
    /// HTTP client for GitHub's public REST API, with a short timeout and required headers.
    /// </summary>
    static readonly HttpClient Http = CreateHttp();

    /// <summary>
    /// Updates found by the check, shown together in one scrollable dialog on the main menu.
    /// </summary>
    static readonly List<IssueUpdate> Pending = [];

    /// <summary>
    /// Running background check task; null when idle.
    /// </summary>
    static Task<List<IssueUpdate>>? s_check;

    /// <summary>
    /// UTC timestamp when the last check started (<see cref="DateTime.MinValue"/> before the first).
    /// </summary>
    static DateTime s_checkedAt = DateTime.MinValue;

    /// <summary>
    /// Called each frame from <see cref="PlayerInterface.PollFrame"/>: starts an asynchronous check on the main menu when enabled, and displays
    /// any pending activity dialog once no other confirmation or feedback form is open.
    /// </summary>
    internal static void Poll(PlayerInterface player)
    {
        if (!player.TitleOpen) return;

        if (Pending.Count > 0 && player.Frontend.PendingConfirmation is null
            && !player.FaithfulScreens.IsOpen(FeedbackPanel.FeedbackScreen))
        {
            List<IssueUpdate> batch = [.. Pending];
            Pending.Clear();
            ShowDialog(player, batch);
            return;
        }

        if (s_check is { IsCompleted: true } done)
        {
            s_check = null;
            if (done.IsCompletedSuccessfully)
            {
                foreach (var update in done.Result)
                {
                    if (!Pending.Any(p => string.Equals(p.Url, update.Url, StringComparison.OrdinalIgnoreCase))) Pending.Add(update);
                }
            }

            return;
        }

        if (!player.FeedbackCheckActivity || s_check is not null) return;
        if (s_checkedAt != DateTime.MinValue && DateTime.UtcNow - s_checkedAt < CheckInterval) return;

        s_checkedAt = DateTime.UtcNow;
        if (!File.Exists(StorePath)) return;

        s_check = Task.Run(CheckAsync);
    }

    /// <summary>
    /// Checks up to <see cref="MaxCheckedPerRun"/> most recent tracked issues against GitHub; swallows all exceptions.
    /// </summary>
    static async Task<List<IssueUpdate>> CheckAsync()
    {
        try
        {
            List<TrackedIssue> snapshot;
            lock (FileLock) snapshot = LoadUnlocked();
            if (snapshot.Count == 0) return [];

            List<IssueUpdate> updates = [];
            Dictionary<string, TrackedIssue> changed = new(StringComparer.OrdinalIgnoreCase);
            int start = Math.Max(0, snapshot.Count - MaxCheckedPerRun);
            for (int i = snapshot.Count - 1; i >= start; i--)
            {
                var issue = snapshot[i];
                var (status, update, modified) = await CheckIssueAsync(issue);
                if (status is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests) break;

                if (modified) changed[issue.Url] = issue;
                if (update is not null) updates.Add(update);
            }

            if (changed.Count > 0) PersistChanges(changed);
            return updates;
        }
        catch (Exception)
        {
            return [];
        }
    }

    /// <summary>
    /// Queries GitHub for one tracked issue; returns the HTTP status, any detected activity update, and whether the stored record changed.
    /// </summary>
    static async Task<(HttpStatusCode Status, IssueUpdate? Update, bool Modified)> CheckIssueAsync(TrackedIssue issue)
    {
        if (!TryParseGithubIssue(issue.Url, out string owner, out string repo, out int number))
            return (HttpStatusCode.BadRequest, null, false);

        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{owner}/{repo}/issues/{number}");
        if (!string.IsNullOrWhiteSpace(issue.ETag)) request.Headers.TryAddWithoutValidation("If-None-Match", issue.ETag);

        using var response = await Http.SendAsync(request);
        if (response.StatusCode == HttpStatusCode.NotModified) return (response.StatusCode, null, false);
        if (!response.IsSuccessStatusCode) return (response.StatusCode, null, false);

        string json = await response.Content.ReadAsStringAsync();
        if (JsonNode.Parse(json) is not JsonObject root) return (response.StatusCode, null, false);

        string state = root["state"]?.GetValue<string>() ?? issue.State;
        int comments = root["comments"]?.GetValue<int>() ?? issue.Comments;
        string? title = root["title"]?.GetValue<string>();
        string? etag = response.Headers.ETag?.Tag;

        bool stateChanged = !string.Equals(state, issue.State, StringComparison.OrdinalIgnoreCase);
        int newComments = Math.Max(0, comments - issue.Comments);
        bool modified = stateChanged || comments != issue.Comments || etag != issue.ETag
            || (!string.IsNullOrWhiteSpace(title) && title != issue.Title);

        issue.State = state;
        issue.Comments = comments;
        issue.ETag = etag;
        if (!string.IsNullOrWhiteSpace(title)) issue.Title = title;

        IssueUpdate? update = stateChanged || newComments > 0
            ? new IssueUpdate(issue.Number, issue.Url, issue.Title, stateChanged, state, newComments)
            : null;
        return (response.StatusCode, update, modified);
    }

    /// <summary>
    /// Merges updated issue state back into <see cref="StorePath"/> without losing issues recorded while the check ran.
    /// </summary>
    static void PersistChanges(Dictionary<string, TrackedIssue> changed)
    {
        lock (FileLock)
        {
            var current = LoadUnlocked();
            foreach (var item in current)
            {
                if (!changed.TryGetValue(item.Url, out var updated)) continue;

                item.State = updated.State;
                item.Comments = updated.Comments;
                item.ETag = updated.ETag;
                if (!string.IsNullOrWhiteSpace(updated.Title)) item.Title = updated.Title;
            }

            SaveUnlocked(current);
        }
    }

    /// <summary>
    /// Parses <c>https://github.com/{owner}/{repo}/issues/{number}</c> into its parts.
    /// </summary>
    static bool TryParseGithubIssue(string url, out string owner, out string repo, out int number)
    {
        owner = "";
        repo = "";
        number = 0;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttps || !string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase)) return false;

        string[] parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 4 || !string.Equals(parts[2], "issues", StringComparison.OrdinalIgnoreCase)) return false;
        if (!int.TryParse(parts[3], out number) || number <= 0) return false;

        owner = parts[0];
        repo = parts[1];
        return true;
    }

    /// <summary>
    /// Shows a single scrollable dialog listing every updated issue with clickable links.
    /// </summary>
    static void ShowDialog(PlayerInterface player, List<IssueUpdate> updates)
    {
        List<Title.MessageLink> links = new(updates.Count);
        foreach (var update in updates)
        {
            string reason = ActivityReason(update);
            string summary = string.IsNullOrWhiteSpace(update.Title)
                ? $"#{update.Number} ({reason})"
                : $"#{update.Number} - {update.Title} ({reason})";
            links.Add(new Title.MessageLink(summary, update.Url));
        }

        player.ShowLinks("NEW ACTIVITY ON YOUR FEEDBACK",
            "There is new activity on your feedback on GitHub. Click a link to open it:",
            links);
    }

    /// <summary>
    /// Short localized summary of what changed on <paramref name="u"/>.
    /// </summary>
    static string ActivityReason(IssueUpdate u)
    {
        bool closed = u.StateChanged && string.Equals(u.State, "closed", StringComparison.OrdinalIgnoreCase);
        bool reopened = u.StateChanged && !closed;
        if (u.NewComments > 0 && closed) return Loc.Tr("new comments, closed");
        if (u.NewComments > 0 && reopened) return Loc.Tr("new comments, reopened");
        if (u.NewComments > 0) return Loc.Tr("new comments");
        return closed ? Loc.Tr("closed") : Loc.Tr("reopened");
    }

    /// <summary>
    /// Creates the shared GitHub API <see cref="HttpClient"/>.
    /// </summary>
    static HttpClient CreateHttp()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "MeitouClient");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/vnd.github+json");
        return client;
    }

    #endregion
}
