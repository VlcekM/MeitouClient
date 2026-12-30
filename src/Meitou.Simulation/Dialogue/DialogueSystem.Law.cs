namespace Meitou.Simulation.Dialogue;

/// <summary>
/// The dialogue system's events and queries other systems use.
/// </summary>
public sealed partial class DialogueSystem
{
    /// <summary>
    /// Fires <paramref name="ev"/> at <paramref name="npc"/> now, with <paramref name="target"/> as its partner (<c>FUN_140684990</c>; the police's
    /// spotting, event 44, and the engine's slave catching, 36): a line of its list for the event said as a speech bubble, its effects at once.
    /// Returns whether a line was said; false while the event lines are off (<see cref="DialogueSettings.AmbientEvents"/>).
    /// </summary>
    public bool FireEvent(World world, CharacterId npc, CharacterId target, int ev) => Settings.AmbientEvents && Fire(world, npc, target, ev);

    /// <summary>
    /// Whether <paramref name="npc"/> is saying a line, is in the open conversation or is on its order 102 (walking up to talk, DA 2).
    /// </summary>
    public bool Engages(CharacterId npc) => OpenWithNpc(npc) is not null || BubbleOf(npc) || _npcApproaches.Has(npc);
}
