using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Combat;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// What a clip of the animation library is in a fight (docs/replication.md "Derived effects"): a swing of a combat technique, a block of one, or a
/// hit reaction (a stumble).
/// </summary>
enum ClipKind : byte
{
    /// <summary>
    /// Any other clip.
    /// </summary>
    None,

    /// <summary>
    /// A technique's blow: it arrives at the technique's strike progress.
    /// </summary>
    Attack,

    /// <summary>
    /// A technique's block that is not a dodge (a dodge that counts as a block is silent, <c>CombatSystem.ApplyBlocked</c>).
    /// </summary>
    Block,

    /// <summary>
    /// A hit reaction: an ANIMATION record with <c>stumbles</c> (the weather's own stumbles are not hits).
    /// </summary>
    Stumble,
}

/// <summary>
/// The animation library's clips sorted into <see cref="ClipKind"/> once, by the layer's definition number, so that the client reads a fight off the
/// replicated animation layers: the same COMBAT_TECHNIQUE and ANIMATION records the simulation fights with.
/// </summary>
sealed class CombatClips
{
    #region Table

    /// <summary>
    /// The kind of each library definition.
    /// </summary>
    readonly ClipKind[] _kinds;

    /// <summary>
    /// The technique each attack or block definition plays; null for the rest.
    /// </summary>
    readonly CombatTechnique?[] _techniques;

    /// <summary>
    /// Whether each stumble is the big one (<see cref="AnimationDefinition.BigStumble"/>), which a heavy blow starts.
    /// </summary>
    readonly bool[] _big;

    /// <summary>
    /// Sorts the clips of <paramref name="library"/> by the techniques of <paramref name="db"/>.
    /// </summary>
    public CombatClips(GameDatabase db, AnimationLibrary library)
    {
        var techniques = db.OfType(FcsRecordType.CombatTechnique).ToDictionary(r => r.StringId, CombatTechnique.From, StringComparer.Ordinal);
        int count = library.Definitions.Count;
        (_kinds, _techniques, _big) = (new ClipKind[count], new CombatTechnique?[count], new bool[count]);
        for (int i = 0; i < count; i++) Sort(i, library.Definitions[i], techniques);
    }

    /// <summary>
    /// Sorts one definition.
    /// </summary>
    void Sort(int index, AnimationDefinition d, Dictionary<string, CombatTechnique> techniques)
    {
        if (d.Stumbles.Count != 0 && d.Category != AnimationLibrary.WeatherCategory)
        {
            (_kinds[index], _big[index]) = (ClipKind.Stumble, d.BigStumble);
            return;
        }

        if (!techniques.TryGetValue(d.Id, out var technique) || technique.Disabled || technique.IsDodge) return;

        _techniques[index] = technique;
        _kinds[index] = technique.IsBlock ? ClipKind.Block : ClipKind.Attack;
    }

    #endregion

    #region Lookup

    /// <summary>
    /// What the clip of library definition <paramref name="definition"/> is (<see cref="ClipKind.None"/> for a number outside the library).
    /// </summary>
    public ClipKind KindOf(int definition) => (uint)definition < (uint)_kinds.Length ? _kinds[definition] : ClipKind.None;

    /// <summary>
    /// The technique an attack or block definition plays.
    /// </summary>
    public CombatTechnique? TechniqueOf(int definition) => (uint)definition < (uint)_techniques.Length ? _techniques[definition] : null;

    /// <summary>
    /// Whether the stumble definition is the big one.
    /// </summary>
    public bool IsBig(int definition) => (uint)definition < (uint)_big.Length && _big[definition];

    #endregion
}
