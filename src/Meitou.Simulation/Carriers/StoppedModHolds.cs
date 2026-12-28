using System.Numerics;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Carriers;

/// <summary>
/// The characters a mod held when a system of it stopped after an error (docs/modding.md "Carriers"): nobody moves or frees them any more, so
/// without this they hung where they were for good, in the air when it was a saddle, and took no order (#3971).
/// </summary>
static class StoppedModHolds
{
    /// <summary>
    /// Lets go of every character a carrier of <paramref name="mod"/> holds or carries on its floor, with the clip, anchor and gun the mod gave it
    /// and whatever cage or bed it is held in, and stands it on walkable ground near its place, its orders dropped. Runs before a tick, before
    /// offline players' characters are suspended, so theirs are let go too; those of squads out of the world are let go in their records.
    /// </summary>
    public static void LetGo(World world, string mod)
    {
        uint owner = CarrierId.OwnerOf(mod);
        var table = world.Characters;
        for (int s = 0; s < table.HighWater; s++)
        {
            if (!table.Next[s].Alive || table.Cold(s) is not { } cold || !Drop(cold, owner, out bool held)) continue;

            if (held) world.Fixtures.ReleaseHeld(world, table.IdOf(s));
            if (cold.CarriedBy.IsNone && cold.InSomething == Locks.HeldState.None) Land(world, s, cold);
        }

        foreach (var stored in PopulationSystem.EveryStored(world))
        {
            LetGo(world, stored.Members, owner);
            LetGo(world, stored.Dead, owner);
        }
    }

    /// <summary>
    /// Lets go of the characters of a squad out of the world.
    /// </summary>
    static void LetGo(World world, List<StoredMember> members, uint owner)
    {
        for (int k = 0; k < members.Count; k++)
        {
            var m = members[k];
            if (!Drop(m.Cold, owner, out bool held)) continue;

            if (held) Locks.FixtureRegistry.Clear(m.Cold);
            if (m.Cold.InSomething == Locks.HeldState.None && CharacterPlacement.GroundNear(world, m.Position) is { } ground)
                members[k] = m with { Position = ground };
        }
    }

    /// <summary>
    /// Takes the holds of the carriers of <paramref name="owner"/> off a character, with what the mod gave it; false when it has none.
    /// <paramref name="held"/>: it was held, not only aboard.
    /// </summary>
    static bool Drop(CharacterCold cold, uint owner, out bool held)
    {
        held = cold.ModHold?.By.Owner == owner;
        bool aboard = cold.Aboard?.Carrier.Owner == owner;
        if (!held && !aboard) return false;

        if (held) cold.ModHold = null;
        if (aboard) cold.Aboard = null;
        cold.ModClip = null;
        cold.DrawAnchor = null;
        cold.CarriedTurret = null;
        cold.ModGun = null;
        return true;
    }

    /// <summary>
    /// Stands a character on walkable ground near its place (<see cref="CharacterPlacement.Place"/>, which leaves the dead alone: a body is laid
    /// there); with none near it stays where it is.
    /// </summary>
    static void Land(World world, int slot, CharacterCold cold)
    {
        var table = world.Characters;
        var at = table.Next[slot].Position;
        if (cold.Medical is not { Dead: true }) CharacterPlacement.Place(world, [table.IdOf(slot)], at);
        else if (CharacterPlacement.GroundNear(world, at) is { } ground) table.Place(slot, ground, table.Next[slot].Yaw);
    }
}
