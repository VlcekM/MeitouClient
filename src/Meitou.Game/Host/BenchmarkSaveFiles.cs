using System.Text.Json;
using Meitou.Data.Fcs;
using Meitou.Data.Save;

namespace Meitou.Game.Host;

/// <summary>
/// Linux saves can have platoon filenames that cannot exist on Windows. The benchmark runner gives just those files portable
/// names while extracting its private copy. Change their typed file references before loading, preserving platoon ids and handles.
/// </summary>
static class BenchmarkSaveFiles
{
    /// <summary>
    /// Only a local remapping stage may prepare its private save. Neither a normal load nor an external source folder is rewritten.
    /// </summary>
    internal static void Prepare(string folder, string stage)
    {
        string manifest = Path.Combine(stage, "bench-files.json");
        if (!File.Exists(manifest)) return;

        Dictionary<string, string>? aliases;
        try
        {
            aliases = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(manifest));
        }
        catch (JsonException)
        {
            throw new FormatException("Invalid benchmark file map.");
        }

        if (aliases is null) throw new FormatException("Missing benchmark file map.");

        PrepareFile(folder, SaveFolder.QuickSaveName, "", aliases);
        PrepareFile(folder, SaveFolder.ClansSquadsName, SaveFolder.ClansDirectory + "/", aliases);
        if (aliases.Count != 0) throw new FormatException("Unmatched platoon files in benchmark save.");
    }

    /// <summary>
    /// Only replace a known content filename with a file in the corresponding platoon directory.
    /// </summary>
    static void PrepareFile(string folder, string name, string prefix, Dictionary<string, string> aliases)
    {
        string path = Path.Combine(folder, name);
        if (!File.Exists(path) || aliases.Count == 0) return;

        var file = SaveFile.ReadFile(path);
        bool changed = false;
        foreach (var record in file.Records)
        {
            if (record.RecordType != FcsRecordType.Platoon) continue;

            var platoon = new SavePlatoon(record, null);
            if (!aliases.Remove(prefix + platoon.ContentFile.Replace('\\', '/'), out var replacement)) continue;

            string leaf = Path.GetFileName(replacement);
            if (replacement != prefix + "platoon/" + leaf || !leaf.StartsWith("bench-portable-", StringComparison.Ordinal)
                || !leaf.EndsWith(".platoon", StringComparison.Ordinal) || !File.Exists(Path.Combine(folder, replacement)))
                throw new FormatException("Invalid benchmark platoon alias.");

            platoon.ContentFile = replacement[prefix.Length..];
            changed = true;
        }

        if (changed) file.WriteFile(path);
    }
}
