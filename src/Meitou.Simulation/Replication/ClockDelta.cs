using Meitou.Simulation.Session;

namespace Meitou.Simulation.Replication;

/// <summary>
/// The clock values of a global stream needed to write a compact update against any held send.
/// </summary>
/// <param name="Metadata">The ordinary member bytes with the two changing numbers cleared.</param>
/// <param name="GameHours">The world's game hours.</param>
/// <param name="TickMs">The host's smoothed tick time in milliseconds.</param>
internal sealed record ClockDelta(byte[] Metadata, double GameHours, float TickMs)
{
    #region Wire layout

    /// <summary>
    /// The global stream's flag for a clock member containing only the two changing numbers.
    /// </summary>
    public const byte Flag = 2;

    /// <summary>
    /// The clock's position in the global stream's member mask.
    /// </summary>
    public static readonly int Ordinal = SpatialMembers.Global
        .Select(static (member, index) => (member.Name, index))
        .Single(static entry => entry.Name == nameof(WorldSnapshot.Clock)).index;

    /// <summary>
    /// Writes the changing clock numbers with their original floating-point bits.
    /// </summary>
    public void Write(WireWriter writer)
    {
        writer.WriteDouble(GameHours);
        writer.WriteFloat(TickMs);
    }

    /// <summary>
    /// Rebuilds the whole clock from the changing numbers and the held clock's metadata.
    /// </summary>
    public static ClockView Read(WireReader reader, object? held)
    {
        if (held is not ClockView { Mode: not null } before) throw new WireException("Clock delta without a baseline");

        double hours = reader.ReadDouble();
        float tickMs = reader.ReadFloat();

        return before with { GameHours = hours, Mode = before.Mode with { TickMs = tickMs } };
    }

    #endregion

    #region Baseline

    /// <summary>
    /// Captures the clock independently of the snapshot so older sends can still serve as delta baselines.
    /// </summary>
    public static ClockDelta? Capture(ClockView? clock, StreamState? previous)
    {
        if (clock?.Mode is null) return null;

        var metadata = MetadataOf(clock, previous);

        return new ClockDelta(metadata, clock.GameHours, clock.Mode.TickMs);
    }

    /// <summary>
    /// Whether this clock can be written against the held clock using only the two changing numbers.
    /// </summary>
    public bool CanPatch(ClockDelta? before) => before is not null && Metadata.AsSpan().SequenceEqual(before.Metadata);

    /// <summary>
    /// Encodes the clock's stable values with the ordinary member codec, or reuses the preceding send's bytes.
    /// </summary>
    static byte[] MetadataOf(ClockView clock, StreamState? previous)
    {
        var before = previous?.Clock?.Metadata;
        var source = previous?.Values;
        if (before is not null && MemberEncoder.TrustReferences && source is not null && Ordinal < source.Length
            && source[Ordinal] is ClockView held && SameMetadataSources(clock, held))
            return before;

        var writer = MemberEncoder.Scratch;
        writer.Reset();
        SpatialMembers.Global[Ordinal].Write(writer, clock with { GameHours = 0, Mode = clock.Mode with { TickMs = 0 } });

        return before is not null && writer.Written.SequenceEqual(before) ? before : writer.ToArray();
    }

    /// <summary>
    /// Whether the stable values come from the same immutable objects and the tick lengths have identical bits.
    /// </summary>
    static bool SameMetadataSources(ClockView clock, ClockView before) =>
        ReferenceEquals(clock.Mode, before.Mode) && ReferenceEquals(clock.Votes, before.Votes)
        && BitConverter.SingleToUInt32Bits(clock.TickSeconds) == BitConverter.SingleToUInt32Bits(before.TickSeconds);

    #endregion
}
