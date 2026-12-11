using Meitou.Data.Characters;

namespace Meitou.Simulation.Replication;

/// <summary>
/// Keeps each character's look object while the look the server sends for it stays the same (docs/replication.md "Replica"). A record read whole (a
/// keyframe, a paused world's republish, a character entering another zone) decodes a new <see cref="CharacterAppearance"/>, and the renderer finds a
/// look's meshes by the object: without this, every character a keyframe holds goes undrawn until its look is built again.
/// </summary>
internal sealed class ReplicaLooks
{
    /// <summary>
    /// The look of each character held in the last frame.
    /// </summary>
    Dictionary<CharacterId, CharacterAppearance> _kept = [];

    /// <summary>
    /// The looks of the frame being kept (<see cref="Keep"/> swaps it with <see cref="_kept"/>).
    /// </summary>
    Dictionary<CharacterId, CharacterAppearance> _next = [];

    /// <summary>
    /// Gives each character of <paramref name="characters"/>' zones and revealed sneakers whose look was decoded anew but is the same as its kept one
    /// the kept object, and keeps this frame's looks. Called before the frame's characters are composed, so only objects of this frame change.
    /// </summary>
    public void Keep(ReplicaCharacters characters)
    {
        foreach (var zone in characters.Zones.Values) KeepAll(zone);

        KeepAll(characters.Revealed);

        (_kept, _next) = (_next, _kept);
        _next.Clear();
    }

    /// <summary>
    /// Keeps the looks of one holder of public characters.
    /// </summary>
    void KeepAll(Dictionary<CharacterId, CharacterSnapshot> holder)
    {
        foreach (var character in holder.Values) KeepLook(character);
    }

    /// <summary>
    /// Gives <paramref name="character"/> its kept look when its own says the same, and keeps the one it ends with.
    /// </summary>
    void KeepLook(CharacterSnapshot character)
    {
        if (character.Appearance is not { } look) return;

        bool decodedAgain = _kept.TryGetValue(character.Id, out var kept) && !ReferenceEquals(kept, look);
        if (decodedAgain && PublicUnits.SameLook(kept!, look)) character.Appearance = look = kept!;

        _next[character.Id] = look;
    }
}
