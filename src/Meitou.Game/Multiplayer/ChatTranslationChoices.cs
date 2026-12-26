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
    /// The language the player reads chat in.
    /// </summary>
    internal static string Language => Loc.Language.Code;

    /// <summary>
    /// Takes the choices from <paramref name="config"/>; the chat sends them to the server at its next poll.
    /// </summary>
    internal static void Use(UserConfig config) =>
        Choice = (config.ChatTranslateMine ? ChatTranslationChoice.TranslateMine : 0)
            | (config.ChatShowTranslations ? ChatTranslationChoice.ShowTranslations : 0);
}
