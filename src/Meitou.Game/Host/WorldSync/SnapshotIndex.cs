using System.Diagnostics.CodeAnalysis;
using Meitou.Simulation;

namespace Meitou.Game.Host.WorldSync;

/// <summary>
/// One snapshot's characters by id: an array by slot, since every frame looks each character up several times. Render thread.
/// </summary>
sealed class SnapshotIndex
{
    /// <summary>
    /// The indexed characters by slot.
    /// </summary>
    CharacterSnapshot?[] _bySlot = [];

    /// <summary>
    /// The snapshot indexed; null for none.
    /// </summary>
    internal WorldSnapshot? Of { get; private set; }

    /// <summary>
    /// Indexes <paramref name="snapshot"/>'s characters, unless they are already.
    /// </summary>
    internal void Index(WorldSnapshot snapshot)
    {
        if (ReferenceEquals(Of, snapshot)) return;

        Clear();
        foreach (var c in snapshot.Characters) Put(c);
        Of = snapshot;
    }

    /// <summary>
    /// Forgets the snapshot.
    /// </summary>
    internal void Clear()
    {
        Array.Clear(_bySlot);
        Of = null;
    }

    /// <summary>
    /// The indexed character of <paramref name="id"/> (its generation too); false when the snapshot has none.
    /// </summary>
    internal bool TryGetValue(CharacterId id, [NotNullWhen(true)] out CharacterSnapshot? character)
    {
        character = (uint)id.Slot < (uint)_bySlot.Length ? _bySlot[id.Slot] : null;
        if (character is not null && character.Id == id) return true;

        character = null;
        return false;
    }

    /// <summary>
    /// Keeps <paramref name="c"/> at its slot.
    /// </summary>
    void Put(CharacterSnapshot c)
    {
        int slot = c.Id.Slot;
        if (slot < 0) return;
        if (slot >= _bySlot.Length) Array.Resize(ref _bySlot, Math.Max(slot + 1, _bySlot.Length * 2));

        _bySlot[slot] = c;
    }
}
