using Velopack;
using Velopack.Sources;

namespace Meitou.Launcher;

/// <summary>
/// Self-update through Velopack (docs/launcher.md, "Self-update"): the feed of the newest <c>launcher-v*</c> release, one Velopack channel
/// per build family (<see cref="Releases.Channel"/>; an Intel launcher on Apple silicon thereby becomes the ARM build). Only a launcher installed by
/// its Setup or AppImage can update itself; a build run from anywhere else reports <see cref="IsInstalled"/> false.
/// </summary>
public sealed class LauncherUpdater(Releases releases, bool prereleases)
{
    /// <summary>
    /// Velopack's update manager over the launcher releases of this repository, on the channel of the builds this launcher installs.
    /// </summary>
    readonly UpdateManager _manager = new(new LauncherReleaseSource(releases, prereleases), new UpdateOptions
    {
        ExplicitChannel = Releases.Channel,

        // Changing channels, the newest release is taken even when it is the installed version: no waiting for the one after it.
        AllowVersionDowngrade = Releases.Channel != Releases.OwnChannel,
    });

    /// <summary>
    /// The update found by the last check, downloaded and waiting to be applied; null when none.
    /// </summary>
    UpdateInfo? _pending;

    /// <summary>
    /// Whether the launcher was installed by its Setup or AppImage, so it can update itself.
    /// </summary>
    public bool IsInstalled => _manager.IsInstalled;

    /// <summary>
    /// The newer launcher version on GitHub, or null (none, or not installed).
    /// </summary>
    public async Task<string?> CheckAsync()
    {
        if (!_manager.IsInstalled) return null;
        _pending = await _manager.CheckForUpdatesAsync();
        return _pending?.TargetFullRelease.Version.ToString();
    }

    /// <summary>
    /// Downloads the update <see cref="CheckAsync"/> found, then restarts into it.
    /// </summary>
    public async Task UpdateAndRestartAsync(Action<int> progress, CancellationToken ct)
    {
        if (_pending is null) return;
        await _manager.DownloadUpdatesAsync(_pending, progress, ct);
        _manager.ApplyUpdatesAndRestart(_pending.TargetFullRelease);
    }

    /// <summary>
    /// Velopack's GitHub source, given only the newest <c>launcher-v*</c> release with a feed for this channel, from <see cref="Releases"/>' cached
    /// list. Velopack downloads the feed of every release it is given, one after another, and takes the highest version; its own listing reads only
    /// the newest 10 releases, which game releases would soon crowd the launcher's out of.
    /// </summary>
    sealed class LauncherReleaseSource(Releases releases, bool prereleases)
        : GithubSource($"https://github.com/{Releases.Repository}", null, prereleases)
    {
        protected override async Task<GithubRelease[]> GetReleases(bool includePrereleases)
        {
            var (list, _) = await releases.FetchAsync();
            string feed = $"releases.{Releases.Channel}.json"; // Velopack's name for a channel's feed
            var newest = list
                .Where(r => r.Kind == ReleaseKind.Launcher && (includePrereleases || !r.Prerelease) && r.Assets.Any(a => a.Name == feed))
                .MaxBy(r => r.Version, Comparer<string>.Create(Releases.CompareVersions));
            return newest is null ? [] : [ToGithubRelease(newest)];
        }

        /// <summary>
        /// <paramref name="r"/> as Velopack's GitHub source lists a release.
        /// </summary>
        static GithubRelease ToGithubRelease(Release r) =>
            new GithubRelease
            {
                Name = r.Title,
                Prerelease = r.Prerelease,
                PublishedAt = r.Published.UtcDateTime,
                Assets = [.. r.Assets.Select(ToGithubAsset)],
            };

        /// <summary>
        /// <paramref name="a"/> as Velopack's GitHub source lists a release's file.
        /// </summary>
        static GithubReleaseAsset ToGithubAsset(ReleaseAsset a) =>
            new GithubReleaseAsset { Name = a.Name, BrowserDownloadUrl = a.Url, Url = a.Url, ContentType = "application/octet-stream" };
    }
}
