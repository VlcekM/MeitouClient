using System.Text;
using System.Text.Json;
using Meitou.Simulation;
using Meitou.Simulation.Dialogue;

namespace Meitou.Game.DevTools.Agents;

/// <summary>
/// Agent-playtest control channel, conversations (docs/agent-playtest.md "Dialogue"): <c>dialogue</c> reads the open conversation from the shown
/// snapshot and picks a choice or ends it through the commands the conversation panel gives, so it works
/// on a replica as on a world's session.
/// </summary>
sealed class AgentDialogue(GameHost host)
{
    #region Commands

    /// <summary>
    /// Registers the dialogue command with the control channel's command table.
    /// </summary>
    internal void RegisterControlDialogueCommands(Action<string, string, string, Action<IReadOnlyList<string>, DevConsole>> add)
    {
        add("dialogue", "dialogue [choose <n>|end]", "the open conversation as JSON from the shown snapshot (open, npc, speaker, text, choices "
            + "numbered from 0, log, money); choose: pick choice n as the panel's number keys do; end: leave (start one with look talk <c:slot.gen>)",
            ControlDialogue);
    }

    /// <summary>
    /// The <c>dialogue</c> command (usage and help at its registration in <see cref="RegisterControlDialogueCommands"/>).
    /// </summary>
    void ControlDialogue(IReadOnlyList<string> args, DevConsole con)
    {
        if (!host.AgentWorld.Loaded(con)) return;

        switch (args)
        {
            case []:
                host.AgentChannel.PrintData(con, ConversationJson(host.Session.CurrentSnapshot.Conversation));
                break;
            case ["choose", var n] when int.TryParse(n, out int index) && index >= 0:
                Choose(con, index);
                break;
            case ["end"]:
                host.Session.Enqueue(new EndConversation { Tick = host.Session.CommandTick });
                con.Print("conversation end queued");
                break;
            default:
                con.Error("usage: dialogue [choose <n>|end]");
                break;
        }
    }

    /// <summary>
    /// Queues choice <paramref name="index"/> of the open conversation; an error when none is open or it has no such choice.
    /// </summary>
    void Choose(DevConsole con, int index)
    {
        if (host.Session.CurrentSnapshot.Conversation is not { } talk)
        {
            con.Error("no conversation is open");
            return;
        }

        if (index >= talk.Choices.Count)
        {
            con.Error($"the conversation has {talk.Choices.Count} choices (0 to {talk.Choices.Count - 1})");
            return;
        }

        host.Session.Enqueue(new DialogueChoice(index) { Tick = host.Session.CommandTick });
        con.Print($"choice {index} queued: {talk.Choices[index]}");
    }

    #endregion

    #region Reports

    /// <summary>
    /// The JSON of the conversation <paramref name="talk"/>; <c>open: false</c> for none.
    /// </summary>
    static string ConversationJson(ConversationView? talk)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteBoolean("open", talk is not null);
            if (talk is not null) WriteConversation(w, talk);
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>
    /// The members of an open conversation.
    /// </summary>
    static void WriteConversation(Utf8JsonWriter w, ConversationView talk)
    {
        w.WriteString("npc", Key(talk.Npc));
        w.WriteString("player", Key(talk.Player));
        w.WriteString("speaker", talk.SpeakerName);
        w.WriteString("text", talk.Text);
        w.WriteNumber("money", talk.PlayerMoney);
        w.WriteBoolean("playerStarted", talk.PlayerStarted);
        w.WriteStartArray("choices");
        foreach (string choice in talk.Choices) w.WriteStringValue(choice);
        w.WriteEndArray();
        w.WriteNumber("logLines", talk.Log.Count);
    }

    /// <summary>
    /// A character's entity id, <c>c:slot.generation</c>.
    /// </summary>
    static string Key(CharacterId id) => $"c:{id.Slot}.{id.Generation}";

    #endregion
}
