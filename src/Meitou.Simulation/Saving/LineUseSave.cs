using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Dialogue;
using Meitou.Simulation.Dialogue;

namespace Meitou.Simulation.Saving;

/// <summary>
/// The <c>repetition limit</c> clocks of the dialogue on the CAMERA record (docs/formats/save.md "Dialogue line uses"), as the original keeps them:
/// one float per used node with a limit (a DIALOGUE, DIALOGUE_LINE or WORD_SWAPS), keyed by its string id, holding the game hour of its last use
/// (writer <c>FUN_140387b40</c>, reader <c>FUN_140387c50</c>, <b>Verified</b>). So a once-only line stays said across a save and a load; an import
/// starts them afresh (<see cref="Strip"/>).
/// </summary>
public static class LineUseSave
{
    /// <summary>
    /// Writes the world's line uses over the camera record's (the old ones removed first): every node with a cooldown last used at a game hour
    /// above -1 (the writer's test; a node never used holds -99).
    /// </summary>
    public static void Write(FcsRecord camera, World world, DialogueDatabase dialogue)
    {
        Strip(camera, dialogue);
        if (world.Systems.OfType<DialogueSystem>().FirstOrDefault() is not { } talk) return;

        foreach (var (id, hours) in talk.LastUses)
            if (hours > -1 && dialogue.Node(id) is { CooldownHours: > 0 }) camera.Floats[id] = (float)hours;
    }

    /// <summary>
    /// Reads the saved line uses back into the dialogue system: each key naming a node with a cooldown gives that node its last use.
    /// </summary>
    public static void Read(FcsRecord camera, World world, DialogueDatabase dialogue)
    {
        if (world.Systems.OfType<DialogueSystem>().FirstOrDefault() is not { } talk) return;

        foreach (var (key, hours) in camera.Floats)
            if (dialogue.Node(key) is { CooldownHours: > 0 }) talk.SetLastUse(key, hours);
    }

    /// <summary>
    /// Removes the line uses from the camera record: before a write, and in an import, which resets them with the world (<c>FUN_14036cb80</c> →
    /// <c>FUN_1403857d0</c>) and never runs the load's reader.
    /// </summary>
    public static void Strip(FcsRecord camera, DialogueDatabase dialogue)
    {
        foreach (string key in camera.Floats.Keys.Where(k => dialogue.Node(k) is not null).ToList()) camera.Floats.Remove(key);
    }
}
