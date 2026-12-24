using System.Collections.Concurrent;
using Meitou.Content;
using Meitou.Data.Fcs;

namespace Meitou.Launcher;

/// <summary>
/// Off-UI-thread conflict analyzer for enabled mods (<see cref="ModConflicts"/>). Each mod's scan is cached by path until <see cref="Reset"/>.
/// </summary>
sealed class ModConflictCheck
{
    /// <summary>
    /// Cached conflict scans by <c>.mod</c> file path; null when unreadable.
    /// </summary>
    ConcurrentDictionary<string, ModConflictScan?> _scans = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Generation counter so a superseded run is discarded.
    /// </summary>
    int _run;

    /// <summary>
    /// Clears cached scans (called when the mod list refreshes from disk) and cancels any in-flight run.
    /// </summary>
    public void Reset()
    {
        _run++;
        _scans = new ConcurrentDictionary<string, ModConflictScan?>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Scans all <paramref name="enabled"/> mods in parallel off the UI thread and builds the full conflict report. Returns null if superseded.
    /// </summary>
    public async Task<ModConflictReport?> RunAsync(IReadOnlyList<ModRow> enabled)
    {
        int run = ++_run;
        var scans = _scans;
        var items = enabled
            .Select(r => (
                r.Name,
                r.Mod.Path,
                r.Mod.Folder,
                Deps: r.Mod.Header?.Dependencies ?? [],
                Refs: r.Mod.Header?.References ?? []))
            .ToList();

        var report = await Task.Run(() =>
        {
            Parallel.ForEach(items, item => scans.GetOrAdd(item.Path, _ => ModConflictScan.TryRead(item.Path, item.Folder)));
            var inputs = items
                .Select(item => new ModConflictInput(item.Name, scans[item.Path], item.Deps, item.Refs))
                .ToList();

            return ModConflicts.Analyze(inputs);
        });

        return run == _run ? report : null;
    }

    /// <summary>
    /// Readable name of a numeric <see cref="FcsRecordType"/>.
    /// </summary>
    public static string RecordTypeName(int type)
    {
        var value = (FcsRecordType)type;
        return Enum.IsDefined(value) ? value.ToString() : "#" + type;
    }
}
