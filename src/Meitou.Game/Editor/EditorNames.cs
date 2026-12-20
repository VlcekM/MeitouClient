using Meitou.Data.Characters;
using Meitou.Simulation;

namespace Meitou.Game.Editor;

/// <summary>
/// The name box's draw button (Meitou): a new name for the shown character from the pool a <c>named</c> CHARACTER's is rolled from at spawn
/// (<see cref="NamePool"/>, docs/characters.md "Names").
/// </summary>
sealed class EditorNames
{
    /// <summary>
    /// The install root <see cref="_pool"/> was read from.
    /// </summary>
    string? _installRoot;

    /// <summary>
    /// The name lists, read on first use.
    /// </summary>
    NamePool? _pool;

    /// <summary>
    /// Gives <paramref name="draft"/> a name drawn from its sex's list by <paramref name="seed"/>, another than the one it has when the list holds
    /// another; nothing when the list is empty.
    /// </summary>
    internal void Draw(CharacterDraft draft, string installRoot, int seed)
    {
        var pool = Pool(installRoot);
        ulong roll = Rng.Hash((ulong)(uint)seed, 0, RngPurpose.Name);
        string? name = pool.Pick(draft.Female, roll);
        if (name == draft.Name && (draft.Female ? pool.Female : pool.Male).Count > 1) name = pool.Pick(draft.Female, roll + 1);
        if (name is not null) draft.Name = name;
    }

    /// <summary>
    /// The pool of <paramref name="installRoot"/>, read afresh when the root changes.
    /// </summary>
    NamePool Pool(string installRoot)
    {
        if (_pool is not null && _installRoot == installRoot) return _pool;

        _installRoot = installRoot;
        _pool = NamePool.Load(installRoot);
        return _pool;
    }
}
