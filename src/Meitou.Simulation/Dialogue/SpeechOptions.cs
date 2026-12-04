namespace Meitou.Simulation.Dialogue;

/// <summary>
/// How a code mod's line is shown (<see cref="DialogueSystem.Say(World, CharacterId, string, SpeechOptions)"/>, docs/modding.md "Speech bubbles").
/// The defaults show it as <see cref="DialogueSystem.Say(World, CharacterId, string, float)"/> does.
/// </summary>
public sealed record SpeechOptions
{
    /// <summary>
    /// The options <see cref="DialogueSystem.Say(World, CharacterId, string, float)"/> uses.
    /// </summary>
    public static SpeechOptions Default { get; } = new();

    /// <summary>
    /// How long the line stays on show, in game seconds; 0 or less: 2 + 0.12 x its length, the bubble lines' time.
    /// </summary>
    public float Seconds { get; init; }

    /// <summary>
    /// Whether the bubble uses the large font, as the game's announcements and alarms do.
    /// </summary>
    public bool Large { get; init; }

    /// <summary>
    /// Whether the bubble is shown as the game's interrupting lines are: it fades over a longer range and stays on screen.
    /// </summary>
    public bool Interrupting { get; init; }

    /// <summary>
    /// A character the speaker turns to face as the line is said, as the game's conversations turn their owner; <see cref="CharacterId.None"/>
    /// (the default) turns nobody, nor is a speaker that is down or carried turned. The turn is made once: a character walking turns back to its way.
    /// </summary>
    public CharacterId Facing { get; init; } = CharacterId.None;

    /// <summary>
    /// Whether the line is also written to the Overview's dialogue log under the speaker's shown name, as the game's bubble lines are.
    /// </summary>
    public bool Logged { get; init; }

    /// <summary>
    /// Whether the line is said only when the speaker is free: nothing on show (<see cref="DialogueSystem.IsSpeaking"/>) and in no conversation
    /// (<see cref="DialogueSystem.IsInConversation"/>). Otherwise it replaces the line on show.
    /// </summary>
    public bool OnlyWhenFree { get; init; }

    /// <summary>
    /// Whether the line keeps its speaker from starting one of the game's conversations while it is on show, as the game's own lines do (the
    /// default). False makes it background talk: the game may start a conversation with the speaker, and a game line said over it replaces it.
    /// </summary>
    public bool Holds { get; init; } = true;
}
