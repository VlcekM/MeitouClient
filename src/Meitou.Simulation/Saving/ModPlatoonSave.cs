using System.Globalization;
using Meitou.Data.Fcs;
using Meitou.Simulation.Factions;

namespace Meitou.Simulation.Saving;

/// <summary>
/// A code mod's marks on a PLATOON record (engine keys, not in the original, which reads keys by name and ignores them; docs/formats/save.md
/// "NPC platoons"): <c>meitou mod spawn</c> (a bool, only when set) and <c>meitou mod key</c> (its <see cref="Platoon.Key"/> in hex, so a stand-in
/// that never loaded is planned again as the same squad) for a platoon <c>PopulationSystem.SpawnPlatoon</c> made, with <c>meitou mod cap</c> (an
/// int, only when set: its <see cref="Platoon.MemberCap"/>), the first two also for a squad <c>PopulationSystem.DraftSquad</c> drafted, with
/// its <see cref="SavedPlatoon.GuestAnchorKey"/> while its characters are out of the world, <c>meitou mod tag</c> (a
/// string, only when set) for <see cref="Platoon.ModTag"/>, one <c>meitou mod tag &lt;mod id&gt;</c> per mod for <see cref="Platoon.ModTags"/>
/// (<see cref="ModTagSave"/>), and a hold a mod took in its name: <c>meitou mod hold</c> (the mod id), <c>meitou mod goal</c> (a point, Y 0),
/// <c>meitou mod follow</c> (the followed character's lasting id in hex) and <c>meitou mod arrived</c> (a bool), each only when set.
/// </summary>
public static class ModPlatoonSave
{
    /// <summary>
    /// The PLATOON keys: the mod-spawn flag and the mod tag.
    /// </summary>
    public const string SpawnKey = "meitou mod spawn", KeyKey = "meitou mod key", TagKey = "meitou mod tag";

    /// <summary>
    /// The PLATOON key of a mod spawn's member cap.
    /// </summary>
    public const string CapKey = "meitou mod cap";

    /// <summary>
    /// The PLATOON bool of a mod spawn's gender override (<see cref="Platoon.SpawnOverrides"/>).
    /// </summary>
    public const string FemaleKey = "meitou mod female";

    /// <summary>
    /// The PLATOON references of a mod spawn's allowed RACEs (<see cref="Platoon.SpawnOverrides"/>).
    /// </summary>
    public const string RacesKey = "meitou mod races";

    /// <summary>
    /// The PLATOON references of a mod spawn's weighted RACE overrides (<see cref="Platoon.SpawnOverrides"/>; value 0 is the weight).
    /// </summary>
    public const string RaceOverridesKey = "meitou mod race overrides";

    /// <summary>
    /// The PLATOON keys of a hold a mod took in its name (<see cref="Platoon.HoldOwner"/>).
    /// </summary>
    public const string HoldKey = "meitou mod hold", GoalKey = "meitou mod goal", FollowKey = "meitou mod follow", ArrivedKey = "meitou mod arrived";

    /// <summary>
    /// Writes the platoon's marks on its record and removes any it no longer has, so an unmarked platoon's record holds none of the keys.
    /// </summary>
    public static void Write(FcsRecord record, Platoon platoon)
    {
        if (platoon.ModSpawned)
        {
            record.Bools[SpawnKey] = true;
            record.Strings[KeyKey] = platoon.Key.ToString("x16", CultureInfo.InvariantCulture);
        }
        else
        {
            record.Bools.Remove(SpawnKey);
            record.Strings.Remove(KeyKey);
        }

        if (platoon.ModSpawned && platoon.MemberCap > 0) record.Ints[CapKey] = platoon.MemberCap;
        else record.Ints.Remove(CapKey);

        WriteSpawnOverrides(record, platoon);

        if (platoon.ModTag.Length > 0) record.Strings[TagKey] = platoon.ModTag;
        else record.Strings.Remove(TagKey);

        // Any other platoon's characters are left where they stood, as in the original; a guest's come along too.
        if (platoon.ModDrafted)
        {
            if (platoon.State != PlatoonState.Loaded && (platoon.Stored?.Anchor ?? platoon.Saved?.Anchor) is { } anchor)
                SaveCapture.WriteGuestAnchor(record, anchor);
            else record.Vector3S.Remove(SavedPlatoon.GuestAnchorKey);
        }

        ModTagSave.Write(record, platoon.ModTags);
        WriteHold(record, platoon);
    }

    /// <summary>
    /// Whether the record is a code mod's spawn.
    /// </summary>
    public static bool Spawned(FcsRecord record) => record.Bools.GetValueOrDefault(SpawnKey);

    /// <summary>
    /// A mod spawn's saved member key; null when the record has none.
    /// </summary>
    public static ulong? Key(FcsRecord record) =>
        record.Strings.GetValueOrDefault(KeyKey) is { } hex && ulong.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong key)
            ? key
            : null;

    /// <summary>
    /// A mod spawn's member cap; 0 when the record has none.
    /// </summary>
    public static int Cap(FcsRecord record) => Math.Max(0, record.Ints.GetValueOrDefault(CapKey));

    /// <summary>
    /// The record's mod tag ("" when it has none).
    /// </summary>
    public static string Tag(FcsRecord record) => record.Strings.GetValueOrDefault(TagKey) ?? "";

    /// <summary>
    /// Puts the record's per-mod tags and named hold on <paramref name="platoon"/>: held in that mod's name with its goal, its followed character's
    /// lasting id (found again once the character is in the world) and its told arrival. A record without a hold leaves the platoon unheld.
    /// </summary>
    public static void Read(FcsRecord record, Platoon platoon)
    {
        ModTagSave.Read(record, platoon.ModTags);
        platoon.SpawnOverrides = platoon.ModSpawned ? ReadSpawnOverrides(record) : null;
        if (record.Strings.GetValueOrDefault(HoldKey) is not { Length: > 0 } owner) return;

        platoon.Held = true;
        platoon.HoldOwner = owner;
        if (record.Vector3S.TryGetValue(GoalKey, out var goal)) platoon.ModGoal = new(goal.X, goal.Z);
        if (record.Strings.GetValueOrDefault(FollowKey) is { } hex
            && ulong.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong lasting))
            platoon.ModFollowLasting = new LastingId(lasting);
        platoon.ModArrived = record.Bools.GetValueOrDefault(ArrivedKey);
    }

    /// <summary>
    /// Writes a named hold's keys, or removes them when the platoon has none.
    /// </summary>
    static void WriteHold(FcsRecord record, Platoon platoon)
    {
        record.Strings.Remove(HoldKey);
        record.Vector3S.Remove(GoalKey);
        record.Strings.Remove(FollowKey);
        record.Bools.Remove(ArrivedKey);
        if (platoon.HoldOwner is not { } owner) return;

        record.Strings[HoldKey] = owner;
        if (platoon.ModGoal is { } goal) record.Vector3S[GoalKey] = new(goal.X, 0, goal.Y);
        if (!platoon.ModFollowLasting.IsNone) record.Strings[FollowKey] = platoon.ModFollowLasting.ToString();
        if (platoon.ModArrived) record.Bools[ArrivedKey] = true;
    }

    /// <summary>
    /// Writes a mod spawn's look overrides, or removes their keys when none are set.
    /// </summary>
    static void WriteSpawnOverrides(FcsRecord record, Platoon platoon)
    {
        record.Bools.Remove(FemaleKey);
        record.References.Remove(RacesKey);
        record.References.Remove(RaceOverridesKey);
        if (!platoon.ModSpawned || platoon.SpawnOverrides is not { HasLookOverrides: true } overrides) return;

        var normalized = overrides.CanonicalAllowedRaces is not null || overrides.AllowedRaces is null
            ? overrides
            : overrides.NormalizeLookOverrides();
        if (normalized is null) return;

        if (normalized.Female is { } female) record.Bools[FemaleKey] = female;
        if (normalized.CanonicalAllowedRaces is { Length: > 0 } allowed)
        {
            var list = new List<FcsReference>(allowed.Length);
            foreach (var id in allowed) list.Add(new FcsReference(id, 0, 0, 0));
            record.References[RacesKey] = list;
        }
        if (normalized.RaceOverrides is { Count: > 0 } raceOverrides)
        {
            var list = new List<FcsReference>(raceOverrides.Count);
            foreach (var rw in raceOverrides)
            {
                if (rw.Weight > 0 && !string.IsNullOrEmpty(rw.RaceId)) list.Add(new FcsReference(rw.RaceId, rw.Weight, 0, 0));
            }
            if (list.Count > 0) record.References[RaceOverridesKey] = list;
        }
    }

    /// <summary>
    /// Reads a mod spawn's saved look overrides; null when none are present.
    /// </summary>
    static Population.SpawnOptions? ReadSpawnOverrides(FcsRecord record)
    {
        bool? female = record.Bools.TryGetValue(FemaleKey, out bool f) ? f : null;
        HashSet<string>? allowed = null;
        if (record.References.TryGetValue(RacesKey, out var raceRefs) && raceRefs.Count > 0)
        {
            allowed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var r in raceRefs)
            {
                if (!string.IsNullOrEmpty(r.TargetStringId)) allowed.Add(r.TargetStringId);
            }
        }
        List<Population.RaceWeight>? raceOverrides = null;
        if (record.References.TryGetValue(RaceOverridesKey, out var overrideRefs) && overrideRefs.Count > 0)
        {
            raceOverrides = new List<Population.RaceWeight>(overrideRefs.Count);
            foreach (var r in overrideRefs)
            {
                if (r.Value0 > 0 && !string.IsNullOrEmpty(r.TargetStringId))
                    raceOverrides.Add(new Population.RaceWeight(r.TargetStringId, r.Value0));
            }
        }

        if (female is null && (allowed is null || allowed.Count == 0) && (raceOverrides is null || raceOverrides.Count == 0))
            return null;

        return new Population.SpawnOptions
        {
            Female = female,
            AllowedRaces = allowed,
            RaceOverrides = raceOverrides,
        }.NormalizeLookOverrides();
    }
}
