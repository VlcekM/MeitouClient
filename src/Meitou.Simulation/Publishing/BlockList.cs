using System.Collections;

namespace Meitou.Simulation.Publishing;

/// <summary>
/// A published list kept in blocks. The world hands out its building and machine lists again at nearly every publish with a few entries changed:
/// the next list shares every block but theirs, and no block is large enough for the large object heap. Never changed once made.
/// </summary>
/// <typeparam name="T">The entries: objects, told apart by reference.</typeparam>
internal sealed class BlockList<T> : IReadOnlyList<T> where T : class
{
    /// <summary>
    /// The entries of a block as a power of two, and the mask of an index within one.
    /// </summary>
    const int Shift = 8, Mask = BlockSize - 1;

    /// <summary>
    /// The entries of a block; the last one has what is left.
    /// </summary>
    const int BlockSize = 1 << Shift;

    /// <summary>
    /// A list of nothing.
    /// </summary>
    public static readonly BlockList<T> Empty = new([], 0);

    /// <summary>
    /// The entries in order.
    /// </summary>
    readonly T[][] _blocks;

    /// <summary>
    /// The list of <paramref name="count"/> entries in <paramref name="blocks"/>.
    /// </summary>
    BlockList(T[][] blocks, int count) => (_blocks, Count) = (blocks, count);

    /// <inheritdoc/>
    public int Count { get; }

    /// <inheritdoc/>
    public T this[int index] => _blocks[index >> Shift][index & Mask];

    /// <summary>
    /// Collect changed and appended positions in order against any earlier immutable publish. The caller handles a shortened tail.
    /// </summary>
    internal static void CollectChanges(IReadOnlyList<T> before, IReadOnlyList<T> current, List<int> changed)
    {
        changed.Clear();
        if (ReferenceEquals(before, current)) return;

        if (before is BlockList<T> old && current is BlockList<T> next)
        {
            for (int b = 0; b < next._blocks.Length; b++)
            {
                var block = next._blocks[b];
                var previous = b < old._blocks.Length ? old._blocks[b] : [];
                if (ReferenceEquals(previous, block)) continue;

                for (int i = 0; i < block.Length; i++)
                {
                    if (i >= previous.Length || !ReferenceEquals(previous[i], block[i])) changed.Add((b << Shift) + i);
                }
            }

            return;
        }

        for (int i = 0; i < current.Count; i++)
        {
            if (i >= before.Count || !ReferenceEquals(before[i], current[i])) changed.Add(i);
        }
    }

    /// <summary>
    /// The list of <paramref name="items"/>, sharing the blocks of <paramref name="last"/> that hold the same: <paramref name="last"/> itself when
    /// all do.
    /// </summary>
    public static BlockList<T> Of(ReadOnlySpan<T> items, BlockList<T> last)
    {
        var blocks = new T[(items.Length + Mask) >> Shift][];
        bool same = items.Length == last.Count;
        for (int b = 0; b < blocks.Length; b++)
        {
            var block = items[(b << Shift)..Math.Min((b + 1) << Shift, items.Length)];
            bool kept = b < last._blocks.Length && Same(block, last._blocks[b]);
            blocks[b] = kept ? last._blocks[b] : block.ToArray();
            same &= kept;
        }

        return same ? last : new BlockList<T>(blocks, items.Length);
    }

    /// <summary>
    /// This list with each of <paramref name="changes"/> put in its place: the list itself for none.
    /// </summary>
    public BlockList<T> With(IReadOnlyList<(int Index, T Item)> changes)
    {
        if (changes.Count == 0) return this;

        var blocks = (T[][])_blocks.Clone();
        for (int i = 0; i < changes.Count; i++)
        {
            var (index, item) = changes[i];
            ref var block = ref blocks[index >> Shift];
            if (ReferenceEquals(block, _blocks[index >> Shift])) block = (T[])block.Clone();

            block[index & Mask] = item;
        }

        return new BlockList<T>(blocks, Count);
    }

    /// <summary>
    /// Whether <paramref name="a"/> and <paramref name="b"/> hold the same objects in the same order.
    /// </summary>
    static bool Same(ReadOnlySpan<T> a, T[] b)
    {
        if (a.Length != b.Length) return false;

        for (int i = 0; i < b.Length; i++)
        {
            if (!ReferenceEquals(a[i], b[i])) return false;
        }

        return true;
    }

    /// <inheritdoc/>
    public IEnumerator<T> GetEnumerator()
    {
        foreach (var block in _blocks)
        {
            foreach (var item in block) yield return item;
        }
    }

    /// <inheritdoc/>
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
