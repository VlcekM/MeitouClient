using Meitou.Data.Fcs;
using Meitou.Simulation.Bodies;

namespace Meitou.Simulation.Saving;

/// <summary>
/// A corpse's death time in its GAMESTATE_CHARACTER record: the float <c>decay</c>, the game hour it died at, 0 while it lives or before its first
/// update as a corpse (<b>Verified</b>, decompile: <c>Character::serialise</c> <c>FUN_1406280a0</c> writes the character's <c>+0xd0</c> raw,
/// <c>FUN_140626f50</c> reads it back, the corpse update <c>FUN_1405ccd90</c> stamps it while 0; the unit, day x 24 + hour of the game's clock,
/// <b>Observed</b>; docs/game/character-stats.md "Corpses in saves"). The world keeps ticks (<see cref="CharacterCold.DiedTick"/>,
/// <see cref="CharacterCold.DeadTicks"/>), converted here with the save's clock as <see cref="BountySave"/> does, the save's clock being tick 0.
/// </summary>
public static class CorpseSave
{
    /// <summary>
    /// The death time's key.
    /// </summary>
    const string DecayKey = "decay";

    /// <summary>
    /// A dead character's age from its state record: dead at tick 0, <see cref="CharacterCold.DiedEarlierTicks"/> before it, so its 12 hours and
    /// flies go on from the save. Nothing for the living or a corpse saved before its first update (0, stamped on its first body step as the
    /// original's is).
    /// </summary>
    public static void Read(FcsRecord? state, CharacterCold cold, MedicalState? medical, SaveClock clock, float tickSeconds)
    {
        if (medical is not { Dead: true } || state is null) return;

        float died = state.Floats.GetValueOrDefault(DecayKey);
        if (died <= 0) return;

        double hours = BountySave.HoursOf(clock) - died;
        cold.DiedTick = 0;
        cold.DiedEarlierTicks = Math.Max(0, (long)Math.Floor(hours * World.SecondsPerGameHour / tickSeconds));
    }

    /// <summary>
    /// Writes a corpse's death time at <paramref name="tick"/> and <paramref name="clock"/>; the living keep the record's value (the original writes
    /// its field as it is, 0 for one that never died).
    /// </summary>
    public static void Write(FcsRecord state, CharacterCold cold, SaveClock clock, long tick, float tickSeconds)
    {
        long dead = cold.DeadTicks(tick);
        if (dead < 0) return;

        state.Floats[DecayKey] = (float)(BountySave.HoursOf(clock) - dead * (double)tickSeconds / World.SecondsPerGameHour);
    }
}
