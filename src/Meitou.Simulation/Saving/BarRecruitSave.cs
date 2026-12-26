using Meitou.Data.Fcs;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Saving;

/// <summary>
/// The unhired bar recruit despawn clock on a character's GAMESTATE_CHARACTER record (<see cref="CharacterCold.BarRecruitSince"/>,
/// <see cref="BarRecruitRespawn"/>): Meitou's own key, written only while set on an NPC and removed otherwise. The original ignores it.
/// </summary>
internal static class BarRecruitSave
{
    /// <summary>
    /// The GAMESTATE_CHARACTER float key of the game hour when the bar recruit despawn clock started.
    /// </summary>
    internal const string SinceKey = "meitou bar recruit since";

    /// <summary>
    /// Reads the bar recruit despawn clock from <paramref name="state"/> into <paramref name="cold"/>.
    /// </summary>
    internal static void Read(FcsRecord? state, CharacterCold cold)
    {
        cold.BarRecruitSince = state is not null && state.Floats.TryGetValue(SinceKey, out float since) ? since : -1;
    }

    /// <summary>
    /// Writes or clears the bar recruit despawn clock on <paramref name="state"/> from <paramref name="cold"/>.
    /// </summary>
    internal static void Write(FcsRecord state, CharacterCold cold)
    {
        SitePools.WriteClock(state, SinceKey, cold.IsPlayer ? -1 : cold.BarRecruitSince);
    }
}
