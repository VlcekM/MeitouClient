using System.Collections.Frozen;
using System.Reflection;

namespace Meitou.Simulation.Replication;

/// <summary>
/// The codec of an abstract type (or an interface) with a registered set of derived types (<see cref="WireCodecs.RegisterPolymorphic"/>): the
/// derived type's key as a varint, then the value written by that type's codec. The keys are part of the wire format, so they never change.
/// </summary>
internal static class WirePolymorphism
{
    /// <summary>
    /// One derived type of a registered base.
    /// </summary>
    /// <typeparam name="TBase">The base type.</typeparam>
    sealed class Entry<TBase>(int key, Type type, Action<WireWriter, TBase> write, Func<WireReader, TBase> read)
    {
        /// <summary>
        /// The key on the wire.
        /// </summary>
        public int Key { get; } = key;

        /// <summary>
        /// The derived type.
        /// </summary>
        public Type Type { get; } = type;

        /// <summary>
        /// Writes a value of the derived type.
        /// </summary>
        public Action<WireWriter, TBase> Write { get; } = write;

        /// <summary>
        /// Reads a value of the derived type.
        /// </summary>
        public Func<WireReader, TBase> Read { get; } = read;
    }

    /// <summary>
    /// Gives <paramref name="shell"/> the code of the registered base type: one entry for each of <paramref name="derived"/> and its codec.
    /// </summary>
    public static void Build(WireCodec shell, IReadOnlyList<KeyValuePair<int, Type>> derived, IReadOnlyList<WireCodec> codecs)
    {
        var entries = Array.CreateInstance(typeof(Entry<>).MakeGenericType(shell.Type), derived.Count);
        var makeEntry = Method(nameof(MakeEntry));
        for (int k = 0; k < derived.Count; k++)
            entries.SetValue(makeEntry.MakeGenericMethod(shell.Type, derived[k].Value).Invoke(null, [derived[k].Key, codecs[k]]), k);

        Method(nameof(BuildFor)).MakeGenericMethod(shell.Type).Invoke(null, [shell, entries, codecs]);
    }

    /// <summary>
    /// The private static method called <paramref name="name"/>.
    /// </summary>
    static MethodInfo Method(string name) => typeof(WirePolymorphism).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>
    /// The entry of <typeparamref name="TDerived"/> written by <paramref name="codec"/>.
    /// </summary>
    static Entry<TBase> MakeEntry<TBase, TDerived>(int key, WireCodec codec) where TDerived : TBase
    {
        var typed = (WireCodec<TDerived>)codec;
        return new Entry<TBase>(key, typeof(TDerived), (w, value) => typed.Write(w, (TDerived)value!), r => typed.Read(r));
    }

    /// <summary>
    /// The code of <typeparamref name="TBase"/> over its entries.
    /// </summary>
    static void BuildFor<TBase>(WireCodec<TBase> shell, Entry<TBase>[] entries, IReadOnlyList<WireCodec> codecs)
    {
        var byType = entries.ToFrozenDictionary(e => e.Type);
        var byKey = entries.ToFrozenDictionary(e => e.Key);

        void Write(WireWriter w, TBase value)
        {
            if (value is null) throw new WireException("A " + typeof(TBase).Name + " that is null cannot be written.");
            if (!byType.TryGetValue(value.GetType(), out var entry))
                throw new WireException(value.GetType().FullName + " is not a registered " + typeof(TBase).Name + ".");

            w.WriteVarUInt((ulong)entry.Key);
            entry.Write(w, value);
        }

        TBase Read(WireReader r)
        {
            ulong key = r.ReadVarUInt();
            if (key > int.MaxValue || !byKey.TryGetValue((int)key, out var entry))
                throw new WireException("There is no " + typeof(TBase).Name + " with the key " + key + ".");

            return entry.Read(r);
        }

        shell.Build(Write, Read, 8, typeof(TBase).Name + "<" + string.Join(",", entries.Select(e => e.Key + "=" + e.Type.Name)) + ">", codecs);
    }
}
