namespace Meitou.Simulation.Replication;

/// <summary>
/// The codecs of a value that may be absent: a bit (1: there is one) and the value when there is. A record's own members do not use these: it
/// groups the bits of its members (<see cref="RecordCodecs"/>); these are for elements of a collection and the like.
/// </summary>
internal static class WireNullables
{
    /// <summary>
    /// Gives <paramref name="shell"/> (the codec of <c>T?</c>) the code of a nullable value: <paramref name="inner"/> after a presence bit.
    /// </summary>
    public static void BuildValue<T>(WireCodec<T?> shell, WireCodec<T> inner) where T : struct
    {
        void Write(WireWriter w, T? value)
        {
            w.WriteBit(value.HasValue);
            if (value.HasValue) inner.Write(w, value.Value);
        }

        T? Read(WireReader r) => r.ReadBit() ? inner.Read(r) : null;

        shell.Build(Write, Read, 1, "?" + inner.Label, [inner]);
    }

    /// <summary>
    /// Gives <paramref name="shell"/> (a second codec of the class <typeparamref name="T"/>) the code of one that may be null: <paramref name="inner"/>
    /// after a presence bit.
    /// </summary>
    public static void BuildReference<T>(WireCodec<T?> shell, WireCodec<T> inner) where T : class
    {
        void Write(WireWriter w, T? value)
        {
            w.WriteBit(value is not null);
            if (value is not null) inner.Write(w, value);
        }

        T? Read(WireReader r) => r.ReadBit() ? inner.Read(r) : null;

        shell.Build(Write, Read, 1, "?" + inner.Label, [inner]);
    }
}
