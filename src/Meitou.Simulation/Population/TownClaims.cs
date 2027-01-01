using System.Globalization;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;

namespace Meitou.Simulation.Population;

/// <summary>
/// The one way to check, save, read and hash the towns' claims (<see cref="TownClaim"/>): the GAMESTATE_TOWN keys below, which the game ignores
/// (docs/formats/save.md "Town claims").
/// </summary>
static class TownClaims
{
    /// <summary>
    /// The key naming the code mod (its manifest id) that claims the town; the others are read only beside it.
    /// </summary>
    public const string OwnerKey = "meitou claim";

    /// <summary>
    /// The key holding the claimed owner (a FACTION or clan id).
    /// </summary>
    const string FactionKey = "meitou claim faction";

    /// <summary>
    /// The key holding <see cref="TownClaim.Residents"/>; the squad lists are <c>v0,v1,v2,id</c> with <c>|</c> between them, "" an empty list.
    /// </summary>
    const string ResidentsKey = "meitou claim residents";

    /// <summary>
    /// The key holding <see cref="TownClaim.DefaultResident"/>.
    /// </summary>
    const string DefaultResidentKey = "meitou claim default resident";

    /// <summary>
    /// The key holding <see cref="TownClaim.BarSquads"/>.
    /// </summary>
    const string BarSquadsKey = "meitou claim bar squads";

    /// <summary>
    /// The key holding <see cref="TownClaim.RoamingSquads"/>.
    /// </summary>
    const string RoamingSquadsKey = "meitou claim roaming squads";

    /// <summary>
    /// The key (bool) holding <see cref="TownClaim.ResidentsOverride"/>.
    /// </summary>
    const string ResidentsOverrideKey = "meitou claim residents override";

    /// <summary>
    /// The key (bool) holding <see cref="HeldTownClaim.Furnished"/>.
    /// </summary>
    const string FurnishedKey = "meitou claim furnished";

    /// <summary>
    /// Whether a claim changes something, its faction is one the world has and its squads are SQUAD_TEMPLATE records.
    /// </summary>
    public static bool Valid(PopulationData data, TownClaim claim) =>
        !claim.IsEmpty
        && (claim.Faction is null || data.FactionIndex(claim.Faction) >= 0)
        && claim.Squads.All(s => data.Db.Find(s.Id) is { Type: FcsRecordType.SquadTemplate });

    /// <summary>
    /// The claim a town's saved state holds; null for none.
    /// </summary>
    public static HeldTownClaim? Read(FcsRecord state)
    {
        if (state.Strings.GetValueOrDefault(OwnerKey) is not { Length: > 0 } owner) return null;

        var claim = new TownClaim
        {
            Faction = state.Strings.GetValueOrDefault(FactionKey) is { Length: > 0 } faction ? faction : null,
            Residents = ReadLinks(state, ResidentsKey),
            DefaultResident = ReadLinks(state, DefaultResidentKey),
            BarSquads = ReadLinks(state, BarSquadsKey),
            RoamingSquads = ReadLinks(state, RoamingSquadsKey),
            ResidentsOverride = state.Bools.TryGetValue(ResidentsOverrideKey, out bool alone) ? alone : null,
        };
        return new HeldTownClaim(owner, claim, state.Bools.GetValueOrDefault(FurnishedKey));
    }

    /// <summary>
    /// Writes a town's claim into its saved state, or drops the keys when it has none (<paramref name="held"/> null). Whether the state held a claim
    /// before or does now, and so its <c>faction</c> is to be written too.
    /// </summary>
    public static bool Write(FcsRecord state, HeldTownClaim? held)
    {
        bool had = state.Strings.Remove(OwnerKey);
        if (held is null && !had) return false;

        var claim = held?.Claim;
        WriteString(state, OwnerKey, held?.Owner);
        WriteString(state, FactionKey, claim?.Faction);
        WriteString(state, ResidentsKey, Text(claim?.Residents));
        WriteString(state, DefaultResidentKey, Text(claim?.DefaultResident));
        WriteString(state, BarSquadsKey, Text(claim?.BarSquads));
        WriteString(state, RoamingSquadsKey, Text(claim?.RoamingSquads));
        WriteBool(state, ResidentsOverrideKey, claim?.ResidentsOverride);
        WriteBool(state, FurnishedKey, held?.Furnished == true ? true : null);
        return true;
    }

    /// <summary>
    /// The owner a town's saved <c>faction</c> names: the town's now, but never a clan, which the original's files do not know (docs/formats/save.md
    /// "Clans"): then the version's own; "" for none.
    /// </summary>
    public static string SavedFaction(PopulationData data, TownSite site) =>
        (data.Relations.IsClan(data.FactionOfSite(site.Index)) ? site.Version.Faction : site.Town.Faction) ?? "";

    /// <summary>
    /// Adds the claims to the world's state hash, in site order (nothing without one, so worlds without them hash as before).
    /// </summary>
    public static void Hash(ref StateHasher h, IReadOnlyList<TownSite> sites)
    {
        for (int i = 0; i < sites.Count; i++)
        {
            if (sites[i].Held is { } held) Hash(ref h, i, held);
        }
    }

    /// <summary>
    /// Adds the claim on the town at <paramref name="site"/>.
    /// </summary>
    static void Hash(ref StateHasher h, int site, HeldTownClaim held)
    {
        var claim = held.Claim;
        h.Add(0x434C4149);
        h.Add(site);
        h.Add(Rng.StableHash(held.Owner));
        h.Add(Rng.StableHash(claim.Faction ?? ""));
        HashLinks(ref h, claim.Residents);
        HashLinks(ref h, claim.DefaultResident);
        HashLinks(ref h, claim.BarSquads);
        HashLinks(ref h, claim.RoamingSquads);
        h.Add(claim.ResidentsOverride is not { } alone ? 0 : alone ? 2 : 1);
        h.Add(held.Furnished);
    }

    /// <summary>
    /// Adds a squad list; one that is not claimed differs from an empty one.
    /// </summary>
    static void HashLinks(ref StateHasher h, IReadOnlyList<RecordLink>? list)
    {
        h.Add(list?.Count ?? -1);
        if (list is { Count: > 0 }) h.Add(Rng.StableHash(Text(list)!));
    }

    /// <summary>
    /// The squad list a state holds under <paramref name="key"/>; null without the key.
    /// </summary>
    static IReadOnlyList<RecordLink>? ReadLinks(FcsRecord state, string key) =>
        state.Strings.TryGetValue(key, out string? text) ? [.. text.Split('|', StringSplitOptions.RemoveEmptyEntries).Select(ReadLink)] : null;

    /// <summary>
    /// One <c>v0,v1,v2,id</c> entry; the id is last, as it may hold commas itself.
    /// </summary>
    static RecordLink ReadLink(string text)
    {
        string[] parts = text.Split(',', 4);
        if (parts.Length < 4) return new RecordLink(text, 0, 0, 0);

        int Value(int i) => int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : 0;
        return new RecordLink(parts[3], Value(0), Value(1), Value(2));
    }

    /// <summary>
    /// A squad list as a save holds it; null for none.
    /// </summary>
    static string? Text(IReadOnlyList<RecordLink>? list) =>
        list is null ? null : string.Join('|', list.Select(s => string.Create(CultureInfo.InvariantCulture, $"{s.V0},{s.V1},{s.V2},{s.Id}")));

    /// <summary>
    /// Sets a string key, or drops it for null.
    /// </summary>
    static void WriteString(FcsRecord state, string key, string? value)
    {
        if (value is null) state.Strings.Remove(key);
        else state.Strings[key] = value;
    }

    /// <summary>
    /// Sets a bool key, or drops it for null.
    /// </summary>
    static void WriteBool(FcsRecord state, string key, bool? value)
    {
        if (value is { } set) state.Bools[key] = set;
        else state.Bools.Remove(key);
    }
}
