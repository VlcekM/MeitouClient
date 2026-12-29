using Meitou.Data.Gameplay;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;

namespace Meitou.Simulation.Population;

/// <summary>
/// The server's NPC redress (<c>--npc-redress</c>, <see cref="World.NpcRedressHours"/>) and boss re-gear (<c>--boss-regear</c>,
/// <see cref="World.BossRegearHours"/>; Meitou, not in the original, where a stripped character stays so; docs/simulation.md "NPC redress"):
/// an NPC or unique boss whose worn gear a player took (all or part of it) gets new gear of its record in the emptied sections that many game
/// hours after a player last took from it or gave to it (<see cref="CharacterCold.Stripped"/>, saved), unless kidnapped, imprisoned, enslaved,
/// dead, down or fighting. One taken away from its squad waits until it is back (<see cref="PopulationSystem.AwayFromSquad"/>).
/// Runs on the population's roam check, serial.
/// </summary>
internal sealed class NpcRedress(PopulationSystem population, PopulationData data, CharacterAssembly assembly)
{
    /// <summary>
    /// How near a player's character keeps an NPC waiting, so gear does not appear before its eyes, nor an expired bar recruit vanish
    /// (<see cref="BarRecruitRespawn"/>).
    /// </summary>
    internal const float NearRange = 300;

    /// <summary>
    /// The most gear rolls one redress makes: a roll can leave a section empty (a "no item" entry of the record's list).
    /// </summary>
    const int MaxRolls = 4;

    /// <summary>
    /// <paramref name="taker"/> took an item out of <paramref name="victim"/>'s inventory <paramref name="section"/>: a player taking an NPC's worn
    /// gear starts its hours, any later take starts them again. Serial phases only.
    /// </summary>
    internal static void Taken(World world, CharacterCold taker, CharacterCold victim, string section)
    {
        if (world.NpcRedressHours <= 0 && world.BossRegearHours <= 0) return;
        if (!taker.IsPlayer || !IsNpc(world, victim)) return;

        if (InventoryCommands.IsEquipmentSection(section) && section != "backpack_attach")
            (victim.Stripped ??= new StrippedGear()).Sections.Add(section);

        if (victim.Stripped is { } stripped) stripped.Since = world.GameHours;
    }

    /// <summary>
    /// A player put an item into <paramref name="npc"/>'s inventory: the hours of a stripped one start again. Serial phases only.
    /// </summary>
    internal static void Given(World world, CharacterCold npc)
    {
        if (npc.Stripped is { } stripped) stripped.Since = world.GameHours;
    }

    /// <summary>
    /// Dresses every stripped NPC or unique boss in the world whose hours are up and that can be dressed now.
    /// </summary>
    internal void Step(World world)
    {
        if (world.NpcRedressHours <= 0 && world.BossRegearHours <= 0) return;

        var table = world.Characters;
        for (int i = 0; i < table.Next.Length; i++)
        {
            if (!table.Next[i].Alive || table.Cold(i) is not { Stripped: { } stripped } cold) continue;

            bool boss = !cold.FormerUnique && UniqueCharacters.IsUnique(data.Db.Find(cold.RecordId));
            double hours = boss ? world.BossRegearHours : world.NpcRedressHours;
            if (hours <= 0)
            {
                cold.Stripped = null;
                continue;
            }

            if (world.GameHours - stripped.Since < hours || !Ready(cold) || population.AwayFromSquad(world, cold)) continue;
            if (PopulationSystem.PlayerNear(world, table.Next[i].Position, NearRange)) continue;

            // One recruited since: not this rule's.
            if (IsNpc(world, cold)) Dress(world, table.IdOf(i), cold, stripped);

            cold.Stripped = null;
        }
    }

    /// <summary>
    /// Whether <paramref name="cold"/> is a character of no human faction.
    /// </summary>
    internal static bool IsNpc(World world, CharacterCold cold) => !cold.IsPlayer && world.Players.Of(cold.Faction) is null;

    /// <summary>
    /// Whether an NPC is free to dress itself: up, not carried, held or enslaved, and not fighting.
    /// </summary>
    internal static bool Ready(CharacterCold cold) =>
        cold is { Medical: { Dead: false, Incapacitated: false }, IsImprisoned: false, SlaveState: 0, InCombat: false } && cold.CarriedBy.IsNone;

    /// <summary>
    /// Rolls gear until every emptied section is filled again, at most <see cref="MaxRolls"/> times.
    /// </summary>
    void Dress(World world, CharacterId id, CharacterCold cold, StrippedGear stripped)
    {
        string? template = cold.SquadId >= 0 ? world.Squads.Find(cold.SquadId)?.TemplateId : null;
        int crossbowLevels = SquadTemplate.CrossbowLevelsOf(data.Db.Find(template ?? ""));
        ulong key = Rng.Mix(SeedSalts.NpcRedress ^ Rng.Key(id) ^ (ulong)world.Tick << 20);

        int pieces = 0;
        for (int roll = 0; roll < MaxRolls && pieces < stripped.Sections.Count; roll++)
        {
            int seed = (int)(Rng.Hash(world.Seed, key, RngPurpose.Spawn, (ulong)roll) & 0x7FFFFFFF);
            pieces += assembly.WearNewGear(cold, stripped.Sections, seed, crossbowLevels);
        }

        if (pieces == 0) return;

        assembly.RefreshEquipment(cold);
        population.Log($"{cold.Name} dressed again: {pieces} piece(s)");
    }
}
