namespace Meitou.Data.Parity;

/// <summary>
/// Compares a server's manifest with the client's own and names what differs, so the player is told rather than refused.
/// </summary>
public static class ModParityDiff
{
    /// <summary>
    /// The differences of <paramref name="local"/> from <paramref name="server"/>; empty when the manifests are the same. Mods are matched by name.
    /// </summary>
    public static IReadOnlyList<ModParityDifference> Compare(ModParityManifest server, ModParityManifest local)
    {
        var differences = new List<ModParityDifference>();
        if (server.Engine != local.Engine)
            differences.Add(new(ModDifferenceKind.Engine, "", server.Engine, local.Engine, [], 0, false, false));

        differences.AddRange(Settings(server, local));
        differences.AddRange(Entries(server, local));
        if (!server.CodeEdits.SequenceEqual(local.CodeEdits, StringComparer.Ordinal))
            differences.Add(new(ModDifferenceKind.CodeEdits, "", "", "", [], 0, false, false));

        return differences;
    }

    /// <summary>
    /// The settings that are set another way, or that only one side has.
    /// </summary>
    static IEnumerable<ModParityDifference> Settings(ModParityManifest server, ModParityManifest local)
    {
        foreach (string key in server.Config.Keys.Union(local.Config.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            string theirs = server.Config.GetValueOrDefault(key, ""), mine = local.Config.GetValueOrDefault(key, "");
            if (theirs != mine) yield return new(ModDifferenceKind.Config, key, theirs, mine, [], 0, false, false);
        }
    }

    /// <summary>
    /// The files missing, extra or changed, then the order when the files both load are in another one.
    /// </summary>
    static IEnumerable<ModParityDifference> Entries(ModParityManifest server, ModParityManifest local)
    {
        var mine = local.Mods.ToDictionary(m => m.Name, StringComparer.Ordinal);
        var theirs = server.Mods.ToDictionary(m => m.Name, StringComparer.Ordinal);
        foreach (var entry in server.Mods)
        {
            if (!mine.TryGetValue(entry.Name, out var own)) yield return Of(ModDifferenceKind.Missing, entry, entry, []);
            else if (!entry.SameContent(own)) yield return Of(ModDifferenceKind.Changed, entry, own, entry.PartsDifferingFrom(own));
        }

        foreach (var entry in local.Mods.Where(m => !theirs.ContainsKey(m.Name)))
            yield return Of(ModDifferenceKind.Extra, entry, entry, []);

        var common = server.Mods.Where(m => mine.ContainsKey(m.Name)).Select(m => m.Name);
        if (!common.SequenceEqual(local.Mods.Where(m => theirs.ContainsKey(m.Name)).Select(m => m.Name), StringComparer.Ordinal))
            yield return new(ModDifferenceKind.Order, "", "", "", [], 0, false, false);
    }

    /// <summary>
    /// A difference about <paramref name="entry"/>; a code mod on either side (<paramref name="other"/>'s copy too) flags it.
    /// </summary>
    static ModParityDifference Of(ModDifferenceKind kind, ModParityEntry entry, ModParityEntry other, IReadOnlyList<string> parts) =>
        new(kind, entry.Name, "", "", parts, entry.WorkshopId, entry.HasCode || other.HasCode, entry.Kind == ModParityKind.Core);
}
