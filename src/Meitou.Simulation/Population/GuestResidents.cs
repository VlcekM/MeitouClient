using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;

namespace Meitou.Simulation.Population;

/// <summary>
/// The towns of the player's faction a code mod lets other factions' residents into (docs/modding.md "Town overrides"; engine API, not in the
/// original, which runs no resident pick for a player town): each such town's owner mod and the factions it keeps out, saved with the town
/// (<see cref="OwnerKey"/>, <see cref="ExcludedKey"/>). Kept on <see cref="PopulationData"/> beside the towns' replacements, so housing, fixtures
/// and saves read one answer (<see cref="PopulationData.ResidentAdmit"/>).
/// </summary>
public sealed class GuestResidents
{
    /// <summary>
    /// The GAMESTATE_TOWN key naming the code mod (its manifest id) that lets guests into the town; the game ignores it.
    /// </summary>
    public const string OwnerKey = "meitou guest residents";

    /// <summary>
    /// The GAMESTATE_TOWN key listing the factions kept out (string ids, <c>|</c> between them); the game ignores it.
    /// </summary>
    public const string ExcludedKey = "meitou guest excluded";

    /// <summary>
    /// A town that lets guests in: its owner mod and the factions it keeps out (string ids).
    /// </summary>
    sealed record Flag(string Owner, HashSet<string> Excluded);

    /// <summary>
    /// The flagged towns, by site index.
    /// </summary>
    readonly Dictionary<int, Flag> _flags = [];

    /// <summary>
    /// Whether any town is flagged.
    /// </summary>
    public bool Any => _flags.Count > 0;

    /// <summary>
    /// The factions town <paramref name="site"/> keeps out while it lets guests in; null when it does not.
    /// </summary>
    public IReadOnlySet<string>? ExcludedAt(int site) => _flags.TryGetValue(site, out var flag) ? flag.Excluded : null;

    /// <summary>
    /// The mod that lets guests into town <paramref name="site"/>; null when none does.
    /// </summary>
    public string? OwnerOf(int site) => _flags.TryGetValue(site, out var flag) ? flag.Owner : null;

    /// <summary>
    /// Mod <paramref name="mod"/> lets guests into a town, keeping <paramref name="excluded"/> out, or stops (<paramref name="allowed"/> false).
    /// False, changing nothing, for an empty mod id or a town another mod flagged. <paramref name="changed"/>: whether the answer differs now.
    /// </summary>
    public bool Set(int site, string mod, bool allowed, IReadOnlyCollection<string>? excluded, out bool changed)
    {
        changed = false;
        if (string.IsNullOrEmpty(mod)) return false;
        if (_flags.TryGetValue(site, out var old) && old.Owner != mod) return false;

        if (!allowed)
        {
            changed = _flags.Remove(site);
            return true;
        }

        var keep = new HashSet<string>(excluded ?? [], StringComparer.Ordinal);
        changed = old is null || !old.Excluded.SetEquals(keep);
        _flags[site] = new Flag(mod, keep);
        return true;
    }

    /// <summary>
    /// Whether a template may live in a flagged player town as a guest: it names a faction that is loaded, not the player's and not kept out
    /// (one naming none would take the town's, the player's).
    /// </summary>
    internal static bool Admits(SquadTemplate t, IReadOnlySet<string> excluded, int player, Func<string, int> factionIndex) =>
        t.Faction is { } f && factionIndex(f) is >= 0 and var index && index != player && !excluded.Contains(f);

    /// <summary>
    /// Every town unflagged (a new game or a save starting).
    /// </summary>
    public void Clear() => _flags.Clear();

    /// <summary>
    /// The flags of the towns whose mod is not running (<paramref name="running"/> says no) are released, so those towns go back to the game's
    /// rule; how many were.
    /// </summary>
    public int DropUnowned(Func<string, bool> running)
    {
        var gone = _flags.Where(f => !running(f.Value.Owner)).Select(f => f.Key).ToList();
        foreach (int site in gone) _flags.Remove(site);
        return gone.Count;
    }

    /// <summary>
    /// Reads town <paramref name="site"/>'s flag from its saved state (none: unflagged).
    /// </summary>
    public void Read(int site, FcsRecord state)
    {
        if (state.Strings.GetValueOrDefault(OwnerKey) is not { Length: > 0 } owner) return;

        var excluded = state.Strings.GetValueOrDefault(ExcludedKey, "").Split('|', StringSplitOptions.RemoveEmptyEntries);
        _flags[site] = new Flag(owner, new HashSet<string>(excluded, StringComparer.Ordinal));
    }

    /// <summary>
    /// Writes town <paramref name="site"/>'s flag into its saved state, or drops the keys when it has none.
    /// </summary>
    public void Write(int site, FcsRecord state)
    {
        if (!_flags.TryGetValue(site, out var flag))
        {
            state.Strings.Remove(OwnerKey);
            state.Strings.Remove(ExcludedKey);
            return;
        }

        state.Strings[OwnerKey] = flag.Owner;
        state.Strings[ExcludedKey] = string.Join('|', flag.Excluded.Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// Adds the flags to the world's state hash, in site order (nothing when none is set, so worlds without them hash as before).
    /// </summary>
    internal void Hash(ref StateHasher h)
    {
        foreach (var (site, flag) in _flags.OrderBy(f => f.Key))
        {
            h.Add(0x47554553);
            h.Add(site);
            h.Add(Rng.StableHash(flag.Owner));
            foreach (string id in flag.Excluded.Order(StringComparer.Ordinal)) h.Add(Rng.StableHash(id));
        }
    }
}
