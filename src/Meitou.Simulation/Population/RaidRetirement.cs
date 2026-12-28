using System.Numerics;
using Meitou.Data.Save;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Saving;

namespace Meitou.Simulation.Population;

/// <summary>
/// Server retirement of extra squads raised for a raid. Existing patrols and unique leaders never get this mark.
/// </summary>
internal static class RaidRetirement
{
    /// <summary>
    /// Presence identifies a reinforcement even while marching. The value is the game hour of release, initially -1.
    /// </summary>
    internal const string ReleaseKey = "meitou raid release";

    /// <summary>
    /// The release follows the campaign's three-hour retreat. Give a released squad a further hour before automatic cleanup.
    /// </summary>
    internal static bool Due(World world, Platoon p) =>
        world.Settings.Server is not null && Released(p) && world.GameHours >= p.RaidReleaseHour + 1;

    /// <summary>
    /// Require a recorded release, including while campaign links are being restored.
    /// </summary>
    internal static bool Released(Platoon p) => p.RaidReinforcement && p.RaidReleaseHour >= 0 && p.Campaign is null;

    /// <summary>
    /// Check real members, including saved ones outside active zones. Never remove an active force or a squad another system owns.
    /// </summary>
    internal static bool Safe(World world, PopulationData data, Platoon p, SpatialGrid grid)
    {
        if (!Released(p) || p.State == PlatoonState.Activating) return false;
        if (p.Held || p.Pinned || p.Captive || p.ModSpawned || p.SlaveCreated || p.Persistent) return false;
        if (data.IsPlayerFaction(world, p.Faction)) return false;

        if (p.Stored is { } stored)
            foreach (var member in stored.Members)
                if (member.WithheldBy is not null || Protected(data, member.Cold)) return false;

        if (p.Saved is { } save)
            foreach (var member in save.Members)
                if (!member.Gone && Protected(data, member)) return false;

        if (p.State == PlatoonState.Unloaded) return true;
        if (world.Squads.Find(p.SquadId) is not { } squad || squad.Ai?.Contract is not null) return false;

        // Test a small neighbourhood of each actual member. Busy zones, distant spectators and other parts of the route do not matter.
        float radius = world.GameHours - p.RaidReleaseHour < 3 ? 150 : 50;
        foreach (var id in squad.Members)
        {
            if (!world.Characters.TryResolveNext(id, out int slot) || world.Characters.Cold(slot) is not { } cold) continue;
            if (Protected(data, cold) || Nearby(world, grid, world.Characters.Next[slot].Position, radius)) return false;
        }

        return true;
    }

    /// <summary>
    /// Protect unique characters, combatants and both ends of a carry or captivity.
    /// </summary>
    static bool Protected(PopulationData data, CharacterCold cold) =>
        cold.IsPlayer || cold.InCombat || cold.IsImprisoned || !cold.CarriedBy.IsNone || !cold.Carrying.IsNone
        || cold.Medical is { Unconscious: true, Dead: false } || UniqueCharacters.IsUnique(data.Db.Find(cold.RecordId));

    /// <summary>
    /// A member loaded from disk may still have only its saved links and medical record.
    /// </summary>
    static bool Protected(PopulationData data, SavedMember member)
    {
        if (member.WithheldBy is not null) return true;
        if (!member.Live.IsNone) return false;
        if (member.Cold is { } cold) return Protected(data, cold);
        if (!member.IsDead && member.Unconscious || UniqueCharacters.IsUnique(data.Db.Find(member.Source.RecordId))) return true;

        return member.Source.GameState is { } state
            && (HeldSave.StateOf(state) == Locks.HeldState.Imprisoned || !Hand.Read(state, "carrying").IsNull);
    }

    /// <summary>
    /// Query nearby cells only. A 334-seat world can have thousands of player characters.
    /// </summary>
    static bool Nearby(World world, SpatialGrid grid, Vector3 at, float radius)
    {
        var scan = (Table: world.Characters, At: at, Range: radius * radius, Found: false);
        grid.QueryWithin(at.X, at.Z, radius, ref scan, Visit);
        return scan.Found;
    }

    /// <summary>
    /// Reject cells' candidates outside the actual radius.
    /// </summary>
    static void Visit(int slot, ref (CharacterTable Table, Vector3 At, float Range, bool Found) scan)
    {
        if (scan.Found || scan.Table.Cold(slot) is not { IsPlayer: true }) return;

        scan.Found = Vector3.DistanceSquared(scan.At, scan.Table.Next[slot].Position) <= scan.Range;
    }
}
