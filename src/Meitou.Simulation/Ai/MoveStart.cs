using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;

namespace Meitou.Simulation.Ai;

/// <summary>
/// The speed mode of a walk no task gives one: the approach a plan puts in front of an action, the original's <c>Task_Move</c>
/// (docs/game/pathfinding.md "Running after a moving target"). Only the movement tasks drive the mover; an action is reached by row 1 Moving,
/// which has no mode of its own, or by row 67 Running, whose mode is 2 (the rows needing state 46: first aid, splinting, lifting, capturing,
/// restraining, smashing; <b>Verified</b>, <c>TaskDataTable</c>'s providers and the task factory <c>FUN_14032ebd0</c>).
/// </summary>
internal static class MoveStart
{
    /// <summary>
    /// A row with no mode of its own (the factory's 4): rows 1, 29 and 40.
    /// </summary>
    public const int NoMode = Squad.NoForceSpeed;

    /// <summary>
    /// Row 67 Running's mode (2).
    /// </summary>
    public const int Running = SpeedMode.Free;

    /// <summary>
    /// The mode the start of a <c>Task_Move</c> of <paramref name="row"/>'s mode leaves the mover in (<c>FUN_140332390</c>, <b>Verified</b>). It
    /// does nothing for a character of the player's faction, which moves in its own mode (<see cref="CharacterCold.RunSpeed"/>). An NPC's mover
    /// takes the row's mode, then the mode worked out from it: the running package's speed mode in its place
    /// (<see cref="AiSystem.PackageSpeed"/>, even its 4), the squad's force speed in that one's place (<see cref="Squad.ForceSpeed"/>), 1 for a
    /// carrier with either at 0, and never below the row's; a result of 4 leaves the mover as it is. The mover keeps what was written. The
    /// walk runs while its mover is under threat whatever the mode (<see cref="MoveThreat"/>, asked by the movement each tick).
    /// </summary>
    public static byte Start(CharacterCold cold, int row = NoMode)
    {
        if (DecisionSystem.Decides(cold)) return cold.RunSpeed;

        if (row != NoMode) cold.RunSpeed = (byte)row;

        int mode = Resolve(cold, row);
        if (mode != NoMode) cold.RunSpeed = (byte)mode;

        return cold.RunSpeed;
    }

    /// <summary>
    /// The mode of a goal's walk that Meitou gives an NPC as <paramref name="npc"/>: a character of the player's faction moves in its own instead,
    /// the player's speed setting (<see cref="Start"/>'s rule: the start of a <c>Task_Move</c> leaves its mover alone). So a player's slave walks,
    /// jogs or runs to its work and its cage as it is set to. The people of a squad the AI runs for the player (<see cref="Squad.Autonomous"/>,
    /// which the original has not) keep the NPC's (engine choice).
    /// </summary>
    public static byte OwnOr(CharacterCold cold, byte npc) =>
        DecisionSystem.Decides(cold) && cold.Ai?.Squad is not { Autonomous: true } ? cold.RunSpeed : npc;

    /// <summary>
    /// The mode 274 carries its body out of town in, written into the mover: the update of <c>Task_TakeIntruderOutsideTown</c>
    /// (<c>FUN_140335830</c>, <b>Verified</b>) writes mode 2 before every move, for a character of any faction, the player's too. So the carrier
    /// runs, a speed order given on the way does not last, and the mover keeps the mode afterwards.
    /// </summary>
    public static byte ThrowOut(CharacterCold cold)
    {
        cold.RunSpeed = SpeedMode.Free;

        return SpeedMode.Free;
    }

    /// <summary>
    /// The mode 156 enters a building in, written into the mover: each update of <c>Task_EnterBuilding</c> (<c>FUN_1403359a0</c>,
    /// <b>Verified</b>) writes the running package's speed mode (<see cref="AiSystem.PackageSpeed"/>) unless that is 4, for a character of any
    /// faction, then moves in the mover's own mode.
    /// </summary>
    public static byte EnterBuilding(CharacterCold cold)
    {
        int mode = cold.Ai?.Squad.Ai?.Current is { } running ? AiSystem.PackageSpeed(running) : NoMode;
        if (mode != NoMode) cold.RunSpeed = (byte)mode;

        return cold.RunSpeed;
    }

    /// <summary>
    /// The mode 176 hunts a smell in, written into the mover: each update of <c>Task_HuntingSmell</c> (<c>FUN_140333bd0</c>, <b>Verified</b>)
    /// writes mode 2 after its move, for a character of any faction, so the hunter runs and its mover keeps the mode afterwards.
    /// </summary>
    public static byte HuntSmell(CharacterCold cold)
    {
        cold.RunSpeed = SpeedMode.Free;

        return SpeedMode.Free;
    }

    /// <summary>
    /// The mode the start works out from the row's, 4 for none.
    /// </summary>
    static int Resolve(CharacterCold cold, int row)
    {
        var squad = cold.Ai?.Squad;
        int mode = squad?.Ai?.Current is { } running ? AiSystem.PackageSpeed(running) : row;
        if (squad is { ForceSpeed: not Squad.NoForceSpeed }) mode = squad.ForceSpeed;
        if (!cold.Carrying.IsNone && (mode == SpeedMode.Walk || cold.RunSpeed == SpeedMode.Walk)) mode = SpeedMode.Run;
        if (mode < row && mode != NoMode && row != NoMode) mode = row;

        return mode;
    }
}
