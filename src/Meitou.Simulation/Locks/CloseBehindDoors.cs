using System.Numerics;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Movement;

namespace Meitou.Simulation.Locks;

/// <summary>
/// Doors closed behind those who opened them. Engine choices, not in the original.
/// <para>
/// For a squad that closes doors (<see cref="SquadConduct.CloseDoors"/>, docs/modding.md "Job choice"), a door a member opened on its way is closed
/// once that member is through it and nobody stands at it; it is left open when that takes too long.
/// </para>
/// <para>
/// A door opened for an inn tenant, for an ally its owner gives access, or for a visitor leaving a base frozen for its owner's absence, is marked <see cref="Fixture.ShutBehind"/>
/// instead. It always shuts: as soon as nobody is on the way through it, whoever else stands there. The mark stays until the door is shut and is
/// saved with it.
/// </para>
/// </summary>
internal sealed class CloseBehindDoors
{
    #region Noting

    /// <summary>
    /// How far past the leaf the opener must be before its door closes, and how near anyone else keeps it open (units).
    /// </summary>
    const float Clear = 20;

    /// <summary>
    /// How long a door waits for its opener to pass (game seconds).
    /// </summary>
    const float WaitSeconds = 60;

    /// <summary>
    /// The doors to close behind their opener, by fixture id: the opener, the side of the leaf it opened from (the sign of its offset along the
    /// leaf's normal) and the tick it opened (hashed while any).
    /// </summary>
    readonly SortedDictionary<string, (CharacterId Opener, int Side, long Tick)> _noted = new(StringComparer.Ordinal);

    /// <summary>
    /// Notes a door the walker in <paramref name="slot"/> opened when its squad closes doors behind it.
    /// </summary>
    public void Note(World world, Fixture door, DoorSpot spot, int slot)
    {
        var table = world.Characters;
        if (slot < 0 || table.Cold(slot) is not { SquadId: >= 0 } c || world.Squads.Find(c.SquadId) is not { } squad)
            return;
        if ((squad.Conduct & SquadConduct.CloseDoors) == 0) return;

        _noted[door.Id] = (table.IdOf(slot), SideOf(table.Next[slot].Position, spot), world.Tick);
    }

    /// <summary>
    /// Notes who a door marked <see cref="Fixture.ShutBehind"/> was opened for, so that it waits for them.
    /// </summary>
    public void NotePassing(World world, Fixture door, DoorSpot spot, int slot)
    {
        var table = world.Characters;
        if (slot < 0 || slot >= table.HighWater) return;

        _noted[door.Id] = (table.IdOf(slot), SideOf(table.Next[slot].Position, spot), world.Tick);
    }

    /// <summary>
    /// The side of the leaf <paramref name="at"/> is on: the sign of its offset along the leaf's normal (1 or -1).
    /// </summary>
    static int SideOf(Vector3 at, DoorSpot spot)
    {
        var d = new Vector2(at.X - spot.Centre.X, at.Z - spot.Centre.Z);
        return Vector2.Dot(d, new Vector2(spot.Normal.X, spot.Normal.Z)) >= 0 ? 1 : -1;
    }

    #endregion

    #region Closing

    /// <summary>
    /// Closes each noted door whose opener is through it, past <see cref="Clear"/>, with nobody else within that of the leaf; drops one no longer
    /// open, whose opener is gone, or that waited <see cref="WaitSeconds"/>. Then the marked doors nobody passes (<see cref="ShutMarked"/>). Serial
    /// (the doors' step).
    /// </summary>
    public void Step(World world)
    {
        if (_noted.Count > 0) StepNoted(world);
        if (world.Tick % LockSystem.WalkerEveryTicks == 0) ShutMarked(world);
    }

    /// <summary>
    /// The noted doors' step.
    /// </summary>
    void StepNoted(World world)
    {
        List<string>? done = null;
        foreach (var (id, noted) in _noted)
        {
            if (Finished(world, id, noted)) (done ??= []).Add(id);
        }

        if (done is not null) foreach (var id in done) _noted.Remove(id);
    }

    /// <summary>
    /// One noted door's step; true when it is no longer noted.
    /// </summary>
    bool Finished(World world, string id, (CharacterId Opener, int Side, long Tick) noted)
    {
        var table = world.Characters;
        if (world.Fixtures.Find(id) is not { Kind: FixtureKind.Door } door || door.DoorBroken) return true;
        if (door.Motion is not (DoorMotion.Open or DoorMotion.Opening) || world.Fixtures.DoorSpotOf(door) is not { } spot)
            return true;
        if (!table.TryResolveNext(noted.Opener, out int o)) return true;
        if ((world.Tick - noted.Tick) * world.TickSeconds > WaitSeconds) return true;

        if (door.ShutBehind != ShutBehind.None)
            return door.Motion == DoorMotion.Open && !StillPassing(world, door, spot, o, noted.Side) && !AnimalInside(world, door, o);

        var at = table.Next[o].Position;
        if (door.Motion != DoorMotion.Open || SideOf(at, spot) == noted.Side) return false;
        if (LockSystem.FromLeaf(at, spot) < Clear || AnyoneAt(world, spot)) return false;

        return FixtureRegistry.CloseDoor(door);
    }

    /// <summary>
    /// Whether the character a marked door was opened for still needs it open: one who may pass it (a tenant, an ally) until it is through, a visitor only while it walks out
    /// through it, both until they are clear of the leaf.
    /// </summary>
    static bool StillPassing(World world, Fixture door, DoorSpot spot, int slot, int side)
    {
        var table = world.Characters;
        ref var n = ref table.Next[slot];
        if (table.Cold(slot) is not { } c || c.Medical is { Incapacitated: true } || !c.CarriedBy.IsNone) return false;

        bool walking = (n.Flags & (ushort)MoveFlags.AnyPath) != 0;
        if (SideOf(n.Position, spot) != side) return walking && LockSystem.FromLeaf(n.Position, spot) < Clear;
        if (world.Players.MayPassDoor(world, door, c.Faction)) return true;

        // One whose path is still being looked for is waited for too.
        return walking && (((MoveFlags)n.Flags & MoveFlags.HasPath) == 0
            || LockSystem.Crosses(n.Position, c.Path, n.PathCursor, spot, legs: c.Path.Length));
    }

    /// <summary>
    /// Whether an animal of the faction of the character in <paramref name="opener"/>, up and free, is still in the building of a frozen base whose
    /// door was opened for that character. It opens no door itself, so this one waits for it too, up to <see cref="WaitSeconds"/>.
    /// </summary>
    static bool AnimalInside(World world, Fixture door, int opener)
    {
        if (!world.Offline.Frozen(door.Owner)) return false;

        var table = world.Characters;
        int faction = table.Cold(opener)?.Faction ?? -1;
        for (int s = 0; s < table.HighWater; s++)
        {
            if (!table.Next[s].Alive || table.Cold(s) is not { } c || c.Faction != faction || c.Fighter is not { IsAnimal: true }) continue;
            if (c.Medical is { Incapacitated: true } || !c.CarriedBy.IsNone || c.IsImprisoned) continue;
            if (world.Sight.BuildingOf(s) == door.Building) return true;
        }

        return false;
    }

    /// <summary>
    /// Closes each open door marked <see cref="Fixture.ShutBehind"/> that waits for no opener and that nobody is on the way through, and takes the
    /// mark off one that is broken or was shut by other means.
    /// </summary>
    void ShutMarked(World world)
    {
        foreach (var door in world.Fixtures.DoorFixtures)
        {
            if (door.ShutBehind == ShutBehind.None) continue;

            if (door.DoorBroken || door.Motion == DoorMotion.Closed) door.ShutBehind = ShutBehind.None;
            else if (door.Motion == DoorMotion.Open && !_noted.ContainsKey(door.Id) && !AnyoneLeaving(world, door)) FixtureRegistry.CloseDoor(door);
        }
    }

    /// <summary>
    /// Whether somebody who may pass a marked door (<see cref="LockSystem.PassesFrozen"/>, <see cref="Player.PlayerRoster.MayPassDoor"/>) is about to walk through it.
    /// </summary>
    static bool AnyoneLeaving(World world, Fixture door)
    {
        if (world.Fixtures.DoorSpotOf(door) is not { } spot) return false;

        var table = world.Characters;
        for (int s = 0; s < table.HighWater; s++)
        {
            ref var n = ref table.Next[s];
            if (!n.Alive || ((MoveFlags)n.Flags & MoveFlags.HasPath) == 0 || MathF.Abs(n.Position.Y - spot.Foot) > LockSystem.DoorHeight) continue;
            if (LockSystem.FromLeaf(n.Position, spot) > LockSystem.OpenReach || table.Cold(s) is not { } c || c.IsImprisoned) continue;
            if (LockSystem.Crosses(n.Position, c.Path, n.PathCursor, spot, legs: 2)
                && (LockSystem.PassesFrozen(world, door, s, c) || world.Players.MayPassDoor(world, door, c.Faction)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a living character stands within <see cref="Clear"/> of the leaf, at its floor.
    /// </summary>
    static bool AnyoneAt(World world, DoorSpot spot)
    {
        var table = world.Characters;
        for (int s = 0; s < table.HighWater; s++)
        {
            ref var n = ref table.Next[s];
            if (!n.Alive || MathF.Abs(n.Position.Y - spot.Foot) > LockSystem.DoorHeight) continue;
            if (LockSystem.FromLeaf(n.Position, spot) < Clear) return true;
        }

        return false;
    }

    #endregion

    #region Hash

    /// <summary>
    /// Adds the noted doors to the state hash, only while there are any.
    /// </summary>
    public void Hash(ref StateHasher hasher)
    {
        if (_noted.Count == 0) return;

        hasher.Add(0x436C4268);
        foreach (var (id, noted) in _noted)
        {
            hasher.Add(Rng.StableHash(id));
            hasher.Add(noted.Opener);
            hasher.Add(noted.Side);
            hasher.Add(noted.Tick);
        }
    }

    #endregion
}
