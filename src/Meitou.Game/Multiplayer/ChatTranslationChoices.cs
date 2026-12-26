using Meitou.Game.Host;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The player's chat translation choices as the server is told them (docs/replication.md "Chat translation"): the language they read chat in
/// (the game's) and whether their lines may be translated and translations shown (<see cref="UserConfig.ChatTranslateMine"/>,
/// <see cref="UserConfig.ChatShowTranslations"/>). Game's thread.
/// </summary>
static class ChatTranslationChoices
{
    /// <summary>
    /// What the player allows; both until the settings are read.
    /// </summary>
    internal static ChatTranslationChoice Choice { get; private set; } = ChatTranslationChoice.Both;

    /// <summary>
    /// Whether the player's own service (<see cref="MachineTranslationSetup.Chat"/>) translates chat now, in place of the server's: not when it
    /// could not start (a key missing), gave up after failures or used up the day's limit, so the server's translations stand in for it.
    /// </summary>
    internal static bool OwnService => MachineTranslationSetup.Chat is { Working: true };

    /// <summary>
    /// What the server is told: <see cref="Choice"/>, without showing translations while the player's own service makes them, so the server
    /// spends nothing on this player's reading.
    /// </summary>
    internal static ChatTranslationChoice Sent => OwnService ? Choice & ~ChatTranslationChoice.ShowTranslations : Choice;

    /// <summary>
    /// The language the player reads chat in.
    /// </summary>
    internal static string Language => Loc.Language.Code;

    /// <summary>
    /// Takes the choices from <paramref name="config"/>; the chat sends them to the server at its next poll, and again whenever
    /// <see cref="Sent"/> changes (the player's own service stopping or starting).
    /// </summary>
    internal static void Use(UserConfig config) =>
        Choice = (config.ChatTranslateMine ? ChatTranslationChoice.TranslateMine : 0)
            | (config.ChatShowTranslations ? ChatTranslationChoice.ShowTranslations : 0);
}
