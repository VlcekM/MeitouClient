using Meitou.Data.Fcs;
using Meitou.Data.Save;
using Meitou.Simulation.Bodies;

namespace Meitou.Simulation.Saving;

/// <summary>
/// A batch of independent platoons' detached records and the captured values the server writer expands into named fields.
/// </summary>
internal sealed class DeferredCharacterFields
{
    /// <summary>
    /// Each STATS record, the values before any temporary boost and the new character's warrior spirit.
    /// </summary>
    readonly List<(FcsRecord Record, float[] Values, float Spirit)> _stats = [];

    /// <summary>
    /// Each MEDICAL_STATE record and the values of its parts at the capture boundary.
    /// </summary>
    readonly List<(FcsRecord Record, MedicalState.SavedVitals Vitals, MedicalState.SavedPart[] Parts)> _medical = [];

    /// <summary>
    /// The inventory items with their ids and links already assigned by the tick thread.
    /// </summary>
    internal PendingItemFields Items { get; } = new() { ReuseDetachedRecords = true };

    /// <summary>
    /// Writes stats when mod fields can overlay them. Otherwise a server captures just the stored values for the writer.
    /// </summary>
    internal static void CaptureStats(FcsRecord record, CharacterStats stats, float spirit, DeferredCharacterFields? deferred)
    {
        if (deferred is not null && stats.FreezeBaseStats() is { } values)
        {
            deferred._stats.Add((record, values, spirit));
            return;
        }

        ReserveStats(record);
        stats.WriteSave(record.Floats);
        LegacyStats.Fill(record, spirit);
    }

    /// <summary>
    /// Writes a body's fields or just its extra limbs before the limb references, holding the rest for the server writer.
    /// <paramref name="koPoint"/> is the character's KO point (<see cref="MedicalState.KoPoint"/>).
    /// </summary>
    internal static void CaptureMedical(FcsRecord record, MedicalState medical, float koPoint, DeferredCharacterFields? deferred)
    {
        if (deferred is not null)
        {
            deferred._medical.Add((record, medical.Vitals(koPoint), medical.FreezeParts(record.Ints)));
            return;
        }

        ReserveMedical(record);
        medical.WriteSave(record.Floats, record.Bools, record.Strings, record.Ints, koPoint);
    }

    /// <summary>
    /// Reserves the new STATS fields when the writer fills them. A loaded character already has its tables.
    /// </summary>
    static void ReserveStats(FcsRecord record)
    {
        if (record.Floats.Count == 0) record.Reserve(floats: 42);
    }

    /// <summary>
    /// Reserves the average server character's medical fields when the writer fills them.
    /// </summary>
    static void ReserveMedical(FcsRecord record)
    {
        if (record.Floats.Count == 0) record.Reserve(ints: 2, floats: 56, bools: 5, strings: 8);
    }

    /// <summary>
    /// Finishes each record before the cross-character links are resolved.
    /// </summary>
    internal void Finish()
    {
        foreach (var (record, values, spirit) in _stats)
        {
            ReserveStats(record);
            CharacterStats.WriteBaseStats(record.Floats, values);
            LegacyStats.Fill(record, spirit);
        }

        foreach (var (record, vitals, parts) in _medical)
        {
            ReserveMedical(record);
            vitals.Write(record.Floats, record.Bools);
            MedicalState.WriteParts(record.Floats, record.Strings, [], parts);
        }

        Items.Finish();
        _stats.Clear();
        _medical.Clear();
    }
}
