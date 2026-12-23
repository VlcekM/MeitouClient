using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.World;

namespace Meitou.Data.Save;

/// <summary>
/// The blood on walls, floors and objects (Meitou-only, docs/formats/save.md "Terrain decals") as keys of the TERRAIN_DECALS record, which the
/// original reads by name and so ignores: per mark i from 0, the vec3 <c>meitou sd&lt;i&gt;</c> (centre), the vec4 <c>meitou sdS&lt;i&gt;</c> (angle,
/// size, life left, 0) and the ints <c>meitou sdK&lt;i&gt;</c> (type | variant &lt;&lt; 8 | floor &lt;&lt; 16) and <c>meitou sdC&lt;i&gt;</c> (colour
/// ABGR, raw bits). Read until a centre is missing.
/// </summary>
public static class SaveSurfaceDecals
{
    /// <summary>
    /// The key prefixes of a mark's centre, shape, kind and colour.
    /// </summary>
    const string Centre = "meitou sd", Shape = "meitou sdS", Kind = "meitou sdK", Colour = "meitou sdC";

    /// <summary>
    /// The marks of <paramref name="record"/>; one whose type is not a decal type is skipped.
    /// </summary>
    public static List<SurfaceBloodDecal> Read(FcsRecord record)
    {
        var decals = new List<SurfaceBloodDecal>();
        for (int i = 0; record.Vector3S.TryGetValue(Centre + i, out var centre); i++)
        {
            var shape = record.Vector4S.GetValueOrDefault(Shape + i);
            int kind = record.Ints.GetValueOrDefault(Kind + i);
            if ((kind & 0xFF) > (int)TerrainDecalType.Smear) continue;
            decals.Add(new SurfaceBloodDecal((TerrainDecalType)(kind & 0xFF), (byte)(kind >> 8), centre, shape.X, shape.Y, shape.Z,
                unchecked((uint)record.Ints.GetValueOrDefault(Colour + i)), (kind >> 16 & 1) != 0));
        }
        return decals;
    }

    /// <summary>
    /// Replaces the marks in <paramref name="record"/> with <paramref name="decals"/>.
    /// </summary>
    public static void Write(FcsRecord record, IEnumerable<SurfaceBloodDecal> decals)
    {
        Drop(record.Vector3S);
        Drop(record.Vector4S);
        Drop(record.Ints);

        int i = 0;
        foreach (var d in decals)
        {
            record.Vector3S[Centre + i] = d.Centre;
            record.Vector4S[Shape + i] = new Vector4(d.Angle, d.Size, d.Life, 0);
            record.Ints[Kind + i] = (int)d.Type | d.Variant << 8 | (d.Floor ? 1 << 16 : 0);
            record.Ints[Colour + i] = unchecked((int)d.Colour);
            i++;
        }
    }

    /// <summary>
    /// Whether <paramref name="key"/> is one of the marks' (every one starts with <see cref="Centre"/>).
    /// </summary>
    static bool IsMark(string key) => key.StartsWith(Centre, StringComparison.Ordinal);

    /// <summary>
    /// Takes the marks' keys out of <paramref name="table"/>, the rest kept in their order: the table is made again in one pass, as removing
    /// them one by one shifts every key after each (seconds per save with tens of thousands of marks, #2530).
    /// </summary>
    static void Drop<T>(OrderedDictionary<string, T> table)
    {
        if (!table.Keys.Any(IsMark)) return;

        var kept = new List<KeyValuePair<string, T>>(table.Count);
        foreach (var entry in table)
        {
            if (!IsMark(entry.Key)) kept.Add(entry);
        }

        table.Clear();
        foreach (var (key, value) in kept) table.Add(key, value);
    }
}