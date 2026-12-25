using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Saving;

/// <summary>
/// Sparse recovery clocks on the character game state.
/// </summary>
internal static class NpcRecoverySave
{
    /// <summary>
    /// Matching the medical limb slot order.
    /// </summary>
    static readonly string[] LimbKeys = ["meitou missing la", "meitou missing ra", "meitou missing ll", "meitou missing rl"];

    /// <summary>
    /// Recover only active clocks, including the stationary position across a restart.
    /// </summary>
    internal static void Read(FcsRecord? state, CharacterCold cold)
    {
        cold.Recovery = null;
        if (state is null) return;

        for (int i = 0; i < LimbKeys.Length; i++)
        {
            if (state.Floats.TryGetValue(LimbKeys[i], out float since)) (cold.Recovery ??= new()).Missing[i] = since;
        }

        if (!state.Floats.TryGetValue("meitou stranded", out float start)) return;

        var recovery = cold.Recovery ??= new();
        recovery.Stranded = start;
        recovery.Anchor = new Vector2(state.Floats.GetValueOrDefault("meitou stranded x"), state.Floats.GetValueOrDefault("meitou stranded z"));
    }

    /// <summary>
    /// Remove completed clocks from reused save records.
    /// </summary>
    internal static void Write(FcsRecord state, CharacterCold cold)
    {
        for (int i = 0; i < LimbKeys.Length; i++)
            SitePools.WriteClock(state, LimbKeys[i], cold.Recovery?.Missing[i] ?? -1);

        SitePools.WriteClock(state, "meitou stranded", cold.Recovery?.Stranded ?? -1);
        if (cold.Recovery is { Stranded: >= 0 } recovery)
        {
            state.Floats["meitou stranded x"] = recovery.Anchor.X;
            state.Floats["meitou stranded z"] = recovery.Anchor.Y;
        }
        else
        {
            state.Floats.Remove("meitou stranded x");
            state.Floats.Remove("meitou stranded z");
        }
    }
}
