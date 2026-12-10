using System.Numerics;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Saving;

namespace Meitou.Simulation.Population;

/// <summary>
/// A member a code mod took out of its squad's world (<see cref="WithheldResidents"/>): the mod's manifest id, the character as a stored member (its
/// cold state, place and facing), and the save's member it is when its squad is a loaded save's platoon (null otherwise).
/// </summary>
public sealed record WithheldMember(string Mod, StoredMember Member, SavedMember? Saved);

/// <summary>
/// Town residents a code mod withholds (engine API, not in the original; docs/modding.md "Withheld residents"): a mod that puts its own squads in a
/// town's place takes single members of the town's own squads out of the world, as their squad leaving it would, and gives them back. A withheld
/// member is never killed or despawned: its squad keeps it, a save writes it as a member, and when the squad leaves the world and comes back it is
/// made without it, still withheld. A load starts with none withheld (the save holds them as members), so a mod withholds them again once their
/// town is loaded. Serial phases only.
/// </summary>
public static class WithheldResidents
{
    /// <summary>
    /// Takes <paramref name="character"/> out of the world for mod <paramref name="mod"/> (its manifest id) and keeps it with its squad. True when it
    /// was withheld; false, changing nothing, for an empty mod id, a character not alive or dead, the player's, a unique, a member of no squad, of a
    /// squad of no town (a roaming one), the player's or a campaign's, or during the parallel phase.
    /// </summary>
    public static bool Withhold(World world, CharacterId character, string mod)
    {
        if (string.IsNullOrEmpty(mod) || world.Characters.Phase == TablePhase.Parallel) return false;
        if (!world.Characters.TryResolveNext(character, out int slot) || world.Characters.Cold(slot) is not { } cold) return false;
        if (Resident(world, cold) is not { } squad) return false;

        var hot = world.Characters.Previous[slot];
        if (!hot.Alive || cold.DiedTick >= 0 || cold.Medical is { Dead: true }) return false;

        world.SystemOf<Carrying.CarrySystem>()?.DropForUnload(world, slot);
        var saved = SavedOf(world, squad, character);
        PopulationSystem.Detach(world, slot, cold, clearJobs: saved is null);
        if (saved is not null) Leave(saved, cold, hot);

        squad.Members.Remove(character);
        if (squad.Leader == character) squad.Leader = SquadRegistry.Successor(squad.Members, world.Characters);
        squad.Withheld.Add(new WithheldMember(mod, new StoredMember(cold, hot.Position, hot.Yaw, false), saved));
        world.Characters.Remove(character);
        return true;
    }

    /// <summary>
    /// Gives back every member mod <paramref name="mod"/> withholds at town site <paramref name="site"/> (-1: every town): a loaded squad's into the
    /// world where it stood, following its squad's leader; an unloaded squad's to be made with its squad. Returns how many were given back.
    /// </summary>
    public static int Release(World world, string mod, int site = -1)
    {
        if (string.IsNullOrEmpty(mod) || world.Characters.Phase == TablePhase.Parallel) return 0;

        int released = 0;
        foreach (var squad in world.Squads.All)
        {
            if (site >= 0 && squad.Town != site) continue;

            foreach (var w in squad.Withheld.Where(w => w.Mod == mod).ToList())
            {
                squad.Withheld.Remove(w);
                Return(world, squad, w);
                released++;
            }
        }

        foreach (var p in world.Platoons.All)
            if (p is { Stored: { } stored } && (site < 0 || p.Origin == site)) released += ReleaseStored(stored, mod);

        return released;
    }

    /// <summary>
    /// The characters mod <paramref name="mod"/> withholds from the squads in the world at town site <paramref name="site"/> (-1: every town), with
    /// their squads.
    /// </summary>
    public static IEnumerable<(Squad Squad, WithheldMember Member)> Of(World world, string mod, int site = -1) =>
        world.Squads.All
            .Where(s => site < 0 || s.Town == site)
            .SelectMany(s => s.Withheld.Where(w => w.Mod == mod).Select(w => (s, w)));

    /// <summary>
    /// The squad leaving the world keeps its withheld members as stored members marked with the mod that withholds them (a loaded save's members
    /// stay with the save's platoon, which keeps them already).
    /// </summary>
    internal static void Store(Squad squad, StoredSquad stored)
    {
        foreach (var w in squad.Withheld)
            if (w.Saved is null) stored.Members.Add(w.Member with { Leader = false, WithheldBy = w.Mod });

        squad.Withheld.Clear();
    }

    /// <summary>
    /// The town squad a character is a member of; null for none, the player's, a roaming one or a campaign's.
    /// </summary>
    static Squad? Resident(World world, CharacterCold cold)
    {
        if (cold.IsPlayer || cold.SquadId < 0 || world.Squads.Find(cold.SquadId) is not { Town: >= 0 } squad) return null;
        if (squad.PlatoonId >= 0 && world.Platoons.Find(squad.PlatoonId) is { Pinned: false } or { Campaign: not null }) return null;
        if (world.SystemOf<PopulationSystem>() is not { } population) return squad;

        int player = world.Player.Faction >= 0 ? world.Player.Faction : population.Data.PlayerFaction;
        if (squad.Faction >= 0 && squad.Faction == player) return null;
        if (UniqueCharacters.IsUnique(population.Data.Db.Find(cold.RecordId))) return null;

        return squad;
    }

    /// <summary>
    /// The save's member a character is when its squad is a loaded save's platoon kept as the save's (not stored anew); null otherwise.
    /// </summary>
    static SavedMember? SavedOf(World world, Squad squad, CharacterId character)
    {
        if (squad.PlatoonId < 0 || world.Platoons.Find(squad.PlatoonId) is not { Saved: { } saved, Stored: null }) return null;

        return saved.Members.FirstOrDefault(m => m.Live == character);
    }

    /// <summary>
    /// A save's member leaves the world as its platoon leaving would leave it (<see cref="SavedCharacters.Store"/>): its place, body, kit and
    /// bounties kept, so a save writes it as it was and its platoon makes it again.
    /// </summary>
    static void Leave(SavedMember m, CharacterCold cold, CharacterHot hot)
    {
        m.Cold = cold;
        m.Leader = false;
        m.Position = hot.Position;
        m.Yaw = hot.Yaw;
        m.Stats = cold.Stats;
        m.Medical = cold.Medical;
        m.Inventory = cold.Inventory;
        m.Look = cold.Appearance;
        m.Bounties = cold.Bounties;
        m.Live = CharacterId.None;
    }

    /// <summary>
    /// A withheld member back in the world as a member of <paramref name="squad"/> where it stood, following the leader (leading when none is left).
    /// </summary>
    static void Return(World world, Squad squad, WithheldMember w)
    {
        var cold = w.Member.Cold;
        cold.SquadId = squad.Id;
        bool leads = squad.Leader.IsNone;
        var hot = new CharacterHot
        {
            Position = w.Member.Position,
            Yaw = w.Member.Yaw,
            Health = 100,
            Task = (byte)(leads ? CharacterTask.Wander : CharacterTask.Follow),
            Mode = SpeedMode.Walk,
            MaxSpeed = cold.Race is { } race && cold.Stats is { } stats && cold.Medical is { } medical
                ? Speed.Run(race, stats, medical, 1)
                : CharacterAssembly.StandInMaxSpeed,
            WalkSpeed = cold.Race?.WalkSpeed ?? 15,
        };
        var id = world.Characters.Spawn(hot, cold, world.Tick);
        squad.Members.Add(id);
        if (leads) squad.Leader = id;
        if (w.Saved is { } saved) (saved.Live, saved.Cold) = (id, null);
    }

    /// <summary>
    /// Unmarks the stored members mod <paramref name="mod"/> withholds, so their squad is made with them; returns how many.
    /// </summary>
    static int ReleaseStored(StoredSquad stored, string mod)
    {
        int released = 0;
        for (int i = 0; i < stored.Members.Count; i++)
        {
            if (stored.Members[i].WithheldBy != mod) continue;

            stored.Members[i] = stored.Members[i] with { WithheldBy = null };
            released++;
        }

        return released;
    }
}
