using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Meitou.Launcher.Benchmarks;

/// <summary>
/// A benchmark scenario's save: its name (also its folder's), the save hash the benchmark expects (<see cref="BenchmarkSave.Hash"/> of the
/// unpacked folder; the game checks it too) and where its zip comes from: a published <paramref name="Url"/>, downloaded once into
/// <see cref="BenchmarkFolders.Downloads"/>, or a <paramref name="Resource"/> embedded in the launcher.
/// </summary>
sealed record BenchmarkSaveSource(string Name, string ExpectedHash, string? Url, string? Resource)
{
    /// <summary>
    /// The cached zip of a downloaded save.
    /// </summary>
    public string ZipPath => Path.Combine(BenchmarkFolders.Downloads, Name + ".zip");

    /// <summary>
    /// The unpacked save.
    /// </summary>
    public string Folder => Path.Combine(BenchmarkFolders.Save, Name);

    /// <summary>
    /// The copy a run loads.
    /// </summary>
    public string Copy => Path.Combine(BenchmarkFolders.SaveCopy, Name);
}

/// <summary>
/// The benchmark's saves: each unpacked into <see cref="BenchmarkFolders.Save"/> and checked against its save hash before a session, and a fresh
/// copy for each run.
/// </summary>
sealed class BenchmarkSave(HttpClient http)
{
    /// <summary>
    /// <c>bases</c>' save, published by DemitriX.
    /// </summary>
    static readonly BenchmarkSaveSource Bases = new("bench-bases-2026-10-27",
        "ceb2fb186fcfce7d3841a947914eac89f37547b028fbf05fb760aa8613dac4ff",
        "https://github.com/Demitrix2k/meitou-bench/releases/download/bench-save-2026-10-27/bench-bases-2026-10-27.zip", null);

    /// <summary>
    /// <c>stress-base</c>'s save, embedded (assets/benchmark).
    /// </summary>
    static readonly BenchmarkSaveSource StressBase = new("stress-base-2026-11-26",
        "c672e73c1738d3470ef947831f1562285cae235e26912d2d0ad71dcf1d41cf97", null, "benchmark/stress-base-2026-11-26.zip");

    /// <summary>
    /// The saves this launcher can give a scenario.
    /// </summary>
    static readonly BenchmarkSaveSource[] Known = [Bases, StressBase];

    /// <summary>
    /// The save named <paramref name="name"/>; null for one this launcher cannot give.
    /// </summary>
    public static BenchmarkSaveSource? Find(string? name) => Known.FirstOrDefault(save => save.Name == name);

    /// <summary>
    /// Makes sure <paramref name="save"/> is unpacked and holds exactly the expected files: unpacked again from its zip (downloaded when missing)
    /// when it is not. Throws <see cref="InvalidDataException"/> when even a fresh zip does not match.
    /// </summary>
    public async Task EnsureAsync(BenchmarkSaveSource save, IProgress<(long Done, long Total)> progress, CancellationToken ct)
    {
        if (await MatchesAsync(save, ct)) return;
        if (save.Resource is { } resource)
        {
            await UnpackEmbeddedAsync(save, resource, ct);
            if (!await MatchesAsync(save, ct)) throw new InvalidDataException($"the embedded benchmark save {save.Name} does not match its hash");
            return;
        }

        await EnsureDownloadedAsync(save, progress, ct);
    }

    /// <summary>
    /// Replaces <paramref name="save"/>'s <see cref="BenchmarkSaveSource.Copy"/> with a fresh copy of the checked save.
    /// </summary>
    public static Task CopyForRunAsync(BenchmarkSaveSource save, CancellationToken ct) => Task.Run(() =>
    {
        if (Directory.Exists(save.Copy)) Directory.Delete(save.Copy, recursive: true);
        CopyDirectory(save.Folder, save.Copy);
    }, ct);

    /// <summary>
    /// Whether <paramref name="save"/>'s folder is there with its expected hash.
    /// </summary>
    static async Task<bool> MatchesAsync(BenchmarkSaveSource save, CancellationToken ct) =>
        Directory.Exists(save.Folder) && await Task.Run(() => Hash(save.Folder), ct) == save.ExpectedHash;

    /// <summary>
    /// A published save: unpacked from the cached zip (downloaded when missing); a damaged cached zip is downloaded once more.
    /// </summary>
    async Task EnsureDownloadedAsync(BenchmarkSaveSource save, IProgress<(long Done, long Total)> progress, CancellationToken ct)
    {
        bool cached = File.Exists(save.ZipPath);
        if (!cached) await DownloadAsync(save, progress, ct);
        await UnpackAsync(save, ct);
        if (await MatchesAsync(save, ct)) return;

        // A damaged cached zip: once more from GitHub.
        File.Delete(save.ZipPath);
        if (!cached) throw new InvalidDataException("the downloaded benchmark save does not match its hash");
        await DownloadAsync(save, progress, ct);
        await UnpackAsync(save, ct);
        if (!await MatchesAsync(save, ct)) throw new InvalidDataException("the downloaded benchmark save does not match its hash");
    }

    /// <summary>
    /// The save hash of <paramref name="folder"/>: SHA-256 of a manifest with one line <c>&lt;sha256 hex&gt;  ./&lt;path&gt;\n</c> per file
    /// of the folder (relative, <c>/</c> separators), sorted by path (ordinal). Verified: the published zip's folder gives
    /// <c>bench-bases-2026-10-27</c>'s expected hash, as the old kit's <c>save-checksums.sha256</c> did.
    /// </summary>
    public static string Hash(string folder)
    {
        var lines = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(folder, file).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .Select(path => $"{FileHash(Path.Combine(folder, path))}  ./{path}\n");
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(lines))));
    }

    /// <summary>
    /// The SHA-256 of one file, lower-case hex.
    /// </summary>
    static string FileHash(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    /// <summary>
    /// Downloads the zip into the cache through a partial file, reporting the bytes done and the total.
    /// </summary>
    async Task DownloadAsync(BenchmarkSaveSource save, IProgress<(long Done, long Total)> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(BenchmarkFolders.Downloads);
        string partial = save.ZipPath + ".partial";
        try
        {
            using var response = await http.GetAsync(save.Url, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            long total = response.Content.Headers.ContentLength ?? 0;
            await using (var source = await response.Content.ReadAsStreamAsync(ct))
            await using (var file = File.Create(partial))
                await CopyWithProgressAsync(source, file, total, progress, ct);
            File.Move(partial, save.ZipPath, overwrite: true);
        }
        finally
        {
            File.Delete(partial);
        }
    }

    /// <summary>
    /// Copies <paramref name="source"/> to <paramref name="target"/>, reporting at most every 100 ms and once at the end.
    /// </summary>
    static async Task CopyWithProgressAsync(Stream source, Stream target, long total, IProgress<(long Done, long Total)> progress,
        CancellationToken ct)
    {
        var buffer = new byte[1 << 16];
        long done = 0, reported = 0;
        int n;
        while ((n = await source.ReadAsync(buffer, ct)) > 0)
        {
            await target.WriteAsync(buffer.AsMemory(0, n), ct);
            done += n;
            if (Environment.TickCount64 - reported < 100) continue;
            progress.Report((done, total));
            reported = Environment.TickCount64;
        }
        progress.Report((done, total));
    }

    /// <summary>
    /// Unpacks <paramref name="save"/>'s cached zip into its folder.
    /// </summary>
    static Task UnpackAsync(BenchmarkSaveSource save, CancellationToken ct) =>
        UnpackAsync(save, staging => ZipFile.ExtractToDirectoryAsync(save.ZipPath, staging, ct));

    /// <summary>
    /// Unpacks <paramref name="save"/>'s zip embedded as <paramref name="resource"/> into its folder.
    /// </summary>
    static Task UnpackEmbeddedAsync(BenchmarkSaveSource save, string resource, CancellationToken ct) => UnpackAsync(save, async staging =>
    {
        await using var zip = typeof(BenchmarkSave).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidDataException($"the launcher has no embedded {resource}");
        await ZipFile.ExtractToDirectoryAsync(zip, staging, ct);
    });

    /// <summary>
    /// Unpacks a zip with <paramref name="extract"/> into a staging folder, then moves it to <paramref name="save"/>'s folder, its single top
    /// folder (the save's) becoming the folder.
    /// </summary>
    static async Task UnpackAsync(BenchmarkSaveSource save, Func<string, Task> extract)
    {
        string staging = save.Folder + ".partial";
        try
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
            await extract(staging);
            MakeWritable(staging);
            string root = Directory.GetFiles(staging).Length == 0 && Directory.GetDirectories(staging) is [var only] ? only : staging;
            if (Directory.Exists(save.Folder)) Directory.Delete(save.Folder, recursive: true);
            Directory.CreateDirectory(BenchmarkFolders.Save);
            Directory.Move(root, save.Folder);
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }

    /// <summary>
    /// Gives the owner write access to <paramref name="folder"/> and its folders (Unix): the published zip stores its folders without it,
    /// which would keep the unpacked save from being deleted or replaced.
    /// </summary>
    static void MakeWritable(string folder)
    {
        if (OperatingSystem.IsWindows()) return;

        const UnixFileMode owner = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        File.SetUnixFileMode(folder, File.GetUnixFileMode(folder) | owner);
        foreach (string directory in Directory.EnumerateDirectories(folder)) MakeWritable(directory);
    }

    /// <summary>
    /// Copies <paramref name="from"/> and everything below it to <paramref name="to"/>.
    /// </summary>
    internal static void CopyDirectory(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.EnumerateFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        foreach (var directory in Directory.EnumerateDirectories(from)) CopyDirectory(directory, Path.Combine(to, Path.GetFileName(directory)));
    }
}
