using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Movement;

namespace Meitou.Simulation.Population;

/// <summary>
/// First observation in game hours, independent for each limb and for inactivity away from town.
/// </summary>
internal sealed class NpcRecoveryState
{
    /// <summary>
    /// Left arm, right arm, left leg and right leg. Negative means no pending fitting.
    /// </summary>
    internal double[] Missing { get; } = [-1, -1, -1, -1];

    /// <summary>
    /// Beginning of the current stationary period outside town.
    /// </summary>
    internal double Stranded { get; set; } = -1;

    /// <summary>
    /// Location at the beginning of that period.
    /// </summary>
    internal Vector2 Anchor { get; set; }
}

/// <summary>
/// Dedicated server maintenance for living NPCs on the population sweep.
/// </summary>
internal sealed class NpcRecovery(PopulationSystem population, PopulationData data)
{
    /// <summary>
    /// Base name of The Holy Nation faction, which rejects robotic limbs.
    /// </summary>
    const string HolyNationName = "The Holy Nation";

    /// <summary>
    /// Lowest base price replacement for each slot in the active content.
    /// </summary>
    Dictionary<int, string>? _limbs;

    /// <summary>
    /// Keep a clock only for a currently missing limb or a stationary resident far from town.
    /// </summary>
    internal void Step(World world)
    {
        if (world.Settings.Server is not { } rules) return;

        var mode = world.Players.Mode;
        float prosthetics = rules.NpcProstheticsFor(mode);
        float returnHome = rules.NpcReturnHomeFor(mode);
        if (prosthetics <= 0 && returnHome <= 0) return;

        var table = world.Characters;
        for (int i = 0; i < table.Next.Length; i++)
        {
            if (!table.Next[i].Alive || table.Cold(i) is not { Medical.Dead: false, Animal: null } cold) continue;
            if (!NpcRedress.IsNpc(world, cold)) continue;

            bool pending = Prosthetics(world, cold, prosthetics);
            if (Stranded(world, i, cold, returnHome)) continue;
            if (!pending) cold.Recovery = null;
            else cold.Recovery!.Stranded = -1;
        }
    }

    /// <summary>
    /// Delay each fitting independently. A patient unable to walk can still receive legs.
    /// </summary>
    bool Prosthetics(World world, CharacterCold cold, float hours)
    {
        if (hours <= 0) return false;
        if (IsHolyNation(cold.Faction))
        {
            if (cold.Recovery is { } previous) Array.Fill(previous.Missing, -1);
            return false;
        }

        bool pending = false;
        for (int limb = 0; limb < 4; limb++)
        {
            if (cold.Medical!.LimbPart(limb)?.Limb is not (LimbState.Stump or LimbState.Crushed))
            {
                if (cold.Recovery is { } previous) previous.Missing[limb] = -1;
                continue;
            }

            var state = cold.Recovery ??= new();
            if (state.Missing[limb] < 0) state.Missing[limb] = world.GameHours;

            if (world.GameHours - state.Missing[limb] >= hours && Fit(world, cold, limb)) state.Missing[limb] = -1;
            else pending = true;
        }

        return pending;
    }

    /// <summary>
    /// Whether <paramref name="faction"/> is The Holy Nation (matched by untranslated base name).
    /// </summary>
    bool IsHolyNation(int faction) =>
        (uint)faction < (uint)data.Factions.Count && data.Factions[faction].BaseName == HolyNationName;

    /// <summary>
    /// Fit through the normal inventory and limb change path, leaving occupied slots alone. Not on one taken away from its squad.
    /// </summary>
    bool Fit(World world, CharacterCold cold, int limb)
    {
        if (cold.InCombat || !cold.CarriedBy.IsNone || cold.InSomething != Locks.HeldState.None || cold.SlaveState != 0) return false;
        if (population.AwayFromSquad(world, cold)) return false;

        _limbs ??= data.Db.OfType(FcsRecordType.LimbReplacement)
            .Where(LimbReplacement.IsProsthetic)
            .OrderBy(r => r.GetInt("value"))
            .ThenBy(r => r.StringId, StringComparer.Ordinal)
            .GroupBy(LimbReplacement.LimbSlotOf)
            .ToDictionary(g => g.Key, g => g.First().StringId);

        return _limbs.TryGetValue(limb, out var record) && data.Items.Create(record) is { } item
            && LimbSurgery.Fit(world, data, cold.Id, item, allowCrushed: true);
    }

    /// <summary>
    /// Watch only residents outside twice their home radius of both the town's centre and their own building, which can stand far outside the town's
    /// circle (Black Desert City's robotics shop). Orders, work and movement restart the wait.
    /// </summary>
    bool Stranded(World world, int slot, CharacterCold cold, float hours)
    {
        if (hours <= 0 || !NpcRedress.Ready(cold) || cold.Ordered || !cold.Carrying.IsNone || cold.InSomething != Locks.HeldState.None) return false;
        ref var hot = ref world.Characters.Next[slot];
        if ((CharacterTask)hot.Task is not (CharacterTask.Idle or CharacterTask.Wander or CharacterTask.GoTo)) return false;
        if (world.Squads.Find(cold.SquadId) is not { TownOwn: true, HomeRadius: > 0 } squad || (uint)squad.Town >= (uint)data.Sites.Count) return false;

        var at = new Vector2(hot.Position.X, hot.Position.Z);
        float near = 4 * squad.HomeRadius * squad.HomeRadius;
        if (Vector2.DistanceSquared(at, squad.HomeCentre) <= near) return false;
        if (Crime.CrimeSystem.HomeOf(squad) is { } home && Vector2.DistanceSquared(at, new Vector2(home.Position.X, home.Position.Z)) <= near) return false;

        var state = cold.Recovery ??= new();
        if (state.Stranded < 0 || Vector2.DistanceSquared(at, state.Anchor) > 25)
        {
            state.Anchor = at;
            state.Stranded = world.GameHours;
        }

        if (world.GameHours - state.Stranded < hours) return true;

        var site = data.Sites[squad.Town];
        var spot = population.Place(site, world.Seed, Rng.Key(cold.Id), world.Walkability);
        if (!world.Walkability.IsWalkable(spot.X, spot.Y)) return true;

        TaskStart.Stand(world.Characters, slot);
        hot.Position = new Vector3(spot.X, world.Walkability.GroundHeight(spot.X, spot.Y, site.Position.Y), spot.Y);
        hot.Velocity = Vector3.Zero;
        return false;
    }
}
