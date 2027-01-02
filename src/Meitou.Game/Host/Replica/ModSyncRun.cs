using System.Diagnostics;
using Meitou.Content;
using Meitou.Data.Parity;
using Meitou.Game.Host.Steamworks;
using Meitou.Steam;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// A snapshot of one worker's progress, read each frame by both message box styles.
/// </summary>
sealed record ModProgress(string Text, float Fraction);

/// <summary>
/// One join attempt. The first worker only contacts Steam. The second can run only after the user accepts the separate server warning.
/// </summary>
sealed class ModSyncRun(ModParityRefusal refusal)
{
    /// <summary>
    /// Exact packages remaining after Steam has been tried for each item.
    /// </summary>
    public List<ModParityEntry> Fallback { get; } = [];

    /// <summary>
    /// The connection and mod selection for this attempt.
    /// </summary>
    public ModParityRefusal Refusal => refusal;

    /// <summary>
    /// Cancellation is also checked after external calls so a dismissed prompt can never restart the game.
    /// </summary>
    public CancellationTokenSource Stop { get; } = new();

    /// <summary>
    /// Most recent progress sample, published whole.
    /// </summary>
    public volatile ModProgress Progress = new("", 0);

    /// <summary>
    /// The current stage's worker, yielding an error message or null.
    /// </summary>
    public Task<string?>? Worker { get; private set; }

    /// <summary>
    /// Whether this stage was explicitly authorised to fetch server packages.
    /// </summary>
    public bool Direct { get; private set; }

    /// <summary>
    /// Begin a stage away from the render thread.
    /// </summary>
    public void Start(bool direct)
    {
        Direct = direct;
        Progress = new(Loc.Tr("Syncing mods"), 0);
        Worker = Task.Run(Run);
    }

    /// <summary>
    /// One source at a time. Never automatically switch sources after an error.
    /// </summary>
    async Task<string?> Run()
    {
        try
        {
            if (!Direct) return await Workshop();

            for (int i = 0; i < Fallback.Count; i++)
            {
                var entry = Fallback[i];
                var package = refusal.Server.Packages[entry.Name];
                CheckSpace(package.Size);
                var report = Reporter(entry.Name, refusal.Address, i, Fallback.Count);
                using var file = ModCache.Temporary();
                await ServerModDownload.Fetch(refusal, package, file, report, Stop.Token);
                refusal.Selected[entry.Name] = ModCache.Install(entry, package, file, false, Stop.Token);
            }

            return null;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"mods      {e.Message}");
            return e.Message;
        }
    }

    /// <summary>
    /// Tries each Workshop item independently. Executable mods keep the original subscription and verification path.
    /// </summary>
    async Task<string?> Workshop()
    {
        string? library = SteamLibrary.Locate(refusal.Install) ?? SteamApiLibrary.Find(refusal.Install, out _);
        var downloads = refusal.Plan.Downloads;
        for (int i = 0; i < downloads.Count; i++)
        {
            Stop.Token.ThrowIfCancellationRequested();
            var download = downloads[i];
            var entry = refusal.Server.ModFiles.First(m => m.Name == download.Name);
            if (library is not null && entry.WorkshopId != 0)
            {
                var report = Reporter(entry.Name, Loc.Tr("Steam workshop"), i, downloads.Count);
                if (!ModPackage.Eligible(entry))
                {
                    var result = await WorkshopSubscribeProcess.RunAsync(library, [entry.WorkshopId], Stop.Token);
                    if (Problem(result) is { } problem) return problem;
                    if (!ModSyncVerifier.InstalledAsServer(refusal.Install, refusal.Server)(entry.Name)) return entry.Name;

                    continue;
                }

                if (await Temporary(library, entry, report)) continue;
            }

            if (!refusal.Server.Packages.ContainsKey(entry.Name)) return entry.Name;

            Fallback.Add(entry);
        }

        return null;
    }

    /// <summary>
    /// Use the exact folder Steam returned, even if a different local copy shadows the item in ordinary discovery.
    /// </summary>
    async Task<bool> Temporary(string library, ModParityEntry entry, Action<long, long> report)
    {
        string? folder = await WorkshopFetch.Fetch(library, entry.WorkshopId, report, Stop.Token);
        Stop.Token.ThrowIfCancellationRequested();
        if (folder is null) return false;

        var mod = new ModInfo(entry.Name, Path.Combine(folder, entry.Name + ".mod"), ModSource.Workshop);
        if (!File.Exists(mod.Path) || !entry.SameContent(ModParityBuilder.EntryOf(mod))) return false;

        ModPackage package;
        long used = ModCache.Used();
        using var file = ModCache.Temporary();
        try
        {
            package = ModPackage.Pack(mod, file, Stop.Token);
        }
        catch (InvalidDataException)
        {
            return false;
        }

        if (refusal.Server.Packages.TryGetValue(entry.Name, out var wanted) && wanted != package) return false;

        CheckSpace(package.Size, used);
        refusal.Selected[entry.Name] = ModCache.Install(entry, package, file, true, Stop.Token);
        return true;
    }

    /// <summary>
    /// Refuse oversized downloads before requesting any server bytes.
    /// </summary>
    static void CheckSpace(long size, long? used = null)
    {
        if ((used ?? ModCache.Used()) + size > ModCache.Capacity)
            throw new IOException(Loc.Tr("Mod cache full. Clear it in Settings."));
    }

    /// <summary>
    /// A bar for the current batch, with byte progress and average speed within each item when available.
    /// </summary>
    Action<long, long> Reporter(string name, string source, int index, int count)
    {
        var clock = Stopwatch.StartNew();
        string caption = Loc.Tr("Downloading {1}", name);
        void Report(long done, long total)
        {
            double fraction = total > 0 ? Math.Clamp((double)done / total, 0, 1) : 0;
            double speed = done / Math.Max(0.1, clock.Elapsed.TotalSeconds);
            string bytes = total > 0 ? $"{done / 1048576d:N1} / {total / 1048576d:N1} MiB   {speed / 1048576d:N1} MiB/s" : "";
            Progress = new($"{source}   {index + 1}/{count}\n{caption}\n{bytes}", (float)((index + fraction) / count));
        }

        Report(0, 0);
        return Report;
    }

    /// <summary>
    /// Why Steam did not deliver every item (the first item's reason; "still downloading" for one not installed yet), or null when it did.
    /// </summary>
    static string? Problem(WorkshopSubscribeResult result)
    {
        if (result.Problem is not null) return result.Problem;
        if (result.Items.FirstOrDefault(i => i.Problem is not null) is { } refused) return $"{refused.Id}: {refused.Problem}";

        return result.Items.Any(i => !i.Installed) ? Loc.Tr("Steam is still downloading the items. Try again in a moment.") : null;
    }

}
