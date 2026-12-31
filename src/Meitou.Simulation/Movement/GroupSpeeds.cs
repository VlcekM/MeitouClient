using System.Numerics;

namespace Meitou.Simulation.Movement;

/// <summary>
/// The speed caps of the characters in <see cref="SpeedMode.Group"/>: the player's speed groups, gathered once per tick (serial, in
/// <see cref="MovementSystem.Schedule"/>) and read by the parallel <see cref="MovementSystem.Move"/>, and the NPCs' slowest squad member.
/// </summary>
internal sealed class GroupSpeeds
{
    /// <summary>
    /// How far a runner can lead the centre before easing down to the shared pace, in world units.
    /// </summary>
    const float FreeLead = 30;

    /// <summary>
    /// Only an existing player group can carry its pace into combat. A lone order still regroups the selection first.
    /// </summary>
    internal static bool KeepsCombatPace(World world, CharacterCold cold) =>
        world.KeepGroupSpeedInCombat && cold is { IsPlayer: true, RunSpeed: SpeedMode.Group, SpeedGroup: >= 0 };

    /// <summary>
    /// One speed group of this tick: its speed, its members' mean position and the sum of their velocities.
    /// </summary>
    readonly record struct SpeedGroupState(float Speed, Vector2 Centre, Vector2 Direction);

    /// <summary>
    /// The player's speed groups of this tick, by key (serial Schedule; read by the parallel Move).
    /// </summary>
    readonly Dictionary<int, SpeedGroupState> _speedGroups = [];

    /// <summary>
    /// Scratch accumulator reused across ticks by <see cref="Gather"/>.
    /// </summary>
    readonly Dictionary<int, (float Speed, Vector2 Sum, int N, Vector2 Dir)> _acc = [];

    /// <summary>
    /// Whether the previous full scan observed any non-player character in a speed group (kept true until none remain so toggling
    /// <c>ControlNpcs</c> off mid-walk still tracks those NPCs).
    /// </summary>
    bool _hadNpcInGroup;

    /// <summary>
    /// <c>SpeedGroup::getSpeed</c> (<c>1407f5740</c>, docs/game/pathfinding.md "Speed groups"), once per tick: a group's speed is the lowest top
    /// speed of its members not down and not carried, whatever their own speed mode, its centre their mean position and its direction the sum of
    /// their velocities (last tick's).
    /// </summary>
    public void Gather(World world)
    {
        _speedGroups.Clear();
        _acc.Clear();
        var table = world.Characters;
        var prev = table.Previous;

        if (AnyControlNpcs(world) || _hadNpcInGroup)
        {
            bool sawNpc = false;
            for (int s = 0; s < table.HighWater; s++)
            {
                if (Accumulate(table, prev, s) && table.Cold(s) is { IsPlayer: false }) sawNpc = true;
            }

            _hadNpcInGroup = sawNpc;
        }
        else
        {
            foreach (int s in table.Slots(ColdColumn.Player)) Accumulate(table, prev, s);
        }

        foreach (var (key, a) in _acc) _speedGroups[key] = new SpeedGroupState(a.Speed, a.Sum / a.N, a.Dir);
    }

    /// <summary>
    /// Whether any seat can currently order non-player NPCs (which may put NPCs into player speed groups).
    /// </summary>
    static bool AnyControlNpcs(World world)
    {
        foreach (var seat in world.Players.Seats)
            if (seat.ControlNpcs) return true;

        return false;
    }

    /// <summary>
    /// Ordinary runners on the same ground click share a pace only for that order.
    /// </summary>
    internal static bool RunsTogether(CharacterCold cold) =>
        cold is { IsPlayer: true, RunSpeed: SpeedMode.Free, OrderMove: true, OrderQueue.Front: { Started: true, RunGroup: >= 0 } };

    /// <summary>
    /// The order's temporary key or the player's explicit speed group.
    /// </summary>
    static int Key(CharacterCold cold) => RunsTogether(cold) ? cold.OrderQueue.Front!.RunGroup : cold.SpeedGroup;

    /// <summary>
    /// Adds slot <paramref name="s"/>, when it is up and not carried, to its speed group and its order's temporary one; returns whether it is in a
    /// speed group.
    /// </summary>
    bool Accumulate(CharacterTable table, ReadOnlySpan<CharacterHot> prev, int s)
    {
        if (!prev[s].Alive || table.Cold(s) is not { } c || c.Medical is { Incapacitated: true } || !c.CarriedBy.IsNone)
            return false;
        if (RunsTogether(c)) Add(c.OrderQueue.Front!.RunGroup, in prev[s]);
        if (c.SpeedGroup < 0) return false;

        Add(c.SpeedGroup, in prev[s]);
        return true;
    }

    /// <summary>
    /// Adds a member to group <paramref name="key"/> in <see cref="_acc"/>.
    /// </summary>
    void Add(int key, in CharacterHot member)
    {
        // One with a broken position or speed would make the whole group's centre no number, and everyone in it would stop for good.
        if (!(Navigation.Places.Valid(member.Position) && float.IsFinite(member.Velocity.LengthSquared()))) return;

        if (!_acc.TryGetValue(key, out var a)) a = (float.MaxValue, Vector2.Zero, 0, Vector2.Zero);

        _acc[key] = (MathF.Min(a.Speed, member.MaxSpeed), a.Sum + new Vector2(member.Position.X, member.Position.Z), a.N + 1,
            a.Dir + new Vector2(member.Velocity.X, member.Velocity.Z));
    }

    /// <summary>
    /// The speed cap of a character in <see cref="SpeedMode.Group"/>: in a player's speed group, the group's speed (a group of one: its own top
    /// speed), × max(0.8, 1 - 0.001 × its distance to the centre) for one ahead of the centre along the group's direction; a player's character
    /// without a group (after a load, after leaving its group on a non-move task, or ordered alone with no prior group) has no group cap and moves
    /// at its own speed (<c>CharMovement::update</c> <c>FUN_14065ffa0</c>:85-88); an NPC takes the slowest of its squad walking
    /// (<see cref="SlowestOfSquad"/>).
    /// </summary>
    public float Of(World world, int slot, CharacterCold cold, Vector3 at)
    {
        if (!_speedGroups.TryGetValue(Key(cold), out var g))
            return cold.IsPlayer ? float.MaxValue : SlowestOfSquad(world, cold);

        var off = new Vector2(at.X, at.Z) - g.Centre;
        float ahead = Vector2.Dot(off, g.Direction);
        if (RunsTogether(cold))
        {
            if (ahead <= 0) return float.MaxValue;

            // Let runners behind catch up. Taper the extra speed over one second as the leader reaches the allowed gap.
            float lead = ahead / g.Direction.Length();
            return g.Speed + MathF.Max(0, FreeLead - lead);
        }

        return ahead > 0 ? g.Speed * MathF.Max(0.8f, 1 - 0.001f * off.Length()) : g.Speed;
    }

    /// <summary>
    /// The NPCs' group speed (<see cref="SpeedMode.Group"/>; the original makes speed groups for the player's selection only): the lowest top speed
    /// among the squad's members walking a path in that mode (last tick's, so the order the partitions run in does not matter).
    /// </summary>
    static float SlowestOfSquad(World world, CharacterCold cold)
    {
        var table = world.Characters;
        float slowest = float.MaxValue;
        if (cold.SquadId < 0 || world.Squads.Find(cold.SquadId) is not { } squad) return slowest;

        foreach (var member in squad.Members)
        {
            if (!table.IsAlive(member)) continue;

            ref readonly var p = ref table.Previous[member.Slot];
            if (p.Mode != SpeedMode.Group || ((MoveFlags)p.Flags & MoveFlags.HasPath) == 0
                || table.Cold(member.Slot)?.Medical is { Incapacitated: true })
            {
                continue;
            }

            slowest = MathF.Min(slowest, p.MaxSpeed);
        }

        return slowest;
    }
}
