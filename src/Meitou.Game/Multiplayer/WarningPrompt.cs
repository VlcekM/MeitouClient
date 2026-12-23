using System.Globalization;
using Meitou.Data.Ui;
using Meitou.Game.Host.Replica;
using Meitou.Game.Title;
using Meitou.Game.Ui;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// A moderator's warning to this player (docs/replication.md "Moderation"): the server sends it when given and on every join until the player confirms
/// it, and it takes the middle of the screen until they type "I understand" (in their language or in English). Drawn by
/// <see cref="MeitouWarningWindow"/> in the Meitou UI and from <see cref="MultiplayerLayouts.Warning"/> in the Faithful UI; one at a time, the oldest
/// first.
/// </summary>
sealed class WarningPrompt(PlayerInterface player)
{
    #region State

    /// <summary>
    /// The phrase in English, which closes the warning in any language.
    /// </summary>
    const string EnglishPhrase = "I understand";

    /// <summary>
    /// The box the phrase is typed in (the Faithful window's widget; the Meitou window keeps its text there too).
    /// </summary>
    internal const string TypedBox = "UnderstoodEdit";

    /// <summary>
    /// The warning shown; null while none is.
    /// </summary>
    HostWarning? _shown;

    /// <summary>
    /// The warnings confirmed on this server: one sent again before the server heard (a re-seat after a load) is not shown twice.
    /// </summary>
    readonly HashSet<long> _confirmed = [];

    /// <summary>
    /// Whether the warning window is open.
    /// </summary>
    public bool IsOpen => player.FaithfulScreens.IsOpen(MultiplayerLayouts.WarningScreen);

    /// <summary>
    /// The warning shown; null while none is.
    /// </summary>
    internal HostWarning? Shown => _shown;

    /// <summary>
    /// The text typed so far.
    /// </summary>
    internal string Typed
    {
        get => player.FaithfulScreens.GetText(MultiplayerLayouts.WarningScreen, TypedBox);
        set => player.FaithfulScreens.SetText(MultiplayerLayouts.WarningScreen, TypedBox, value);
    }

    /// <summary>
    /// The phrase the player types, in their language.
    /// </summary>
    internal static string Phrase => Loc.Tr("I understand");

    /// <summary>
    /// Whether what was typed is the phrase: in the player's language or in English, any case, a full stop allowed.
    /// </summary>
    internal bool Understood => MatchesPhrase(Typed);

    /// <summary>
    /// Whether <paramref name="text"/> matches <see cref="Phrase"/> or <see cref="EnglishPhrase"/> (any case, optional trailing full stop).
    /// </summary>
    internal static bool MatchesPhrase(string text)
    {
        string typed = text.Trim().TrimEnd('.', '。').Trim();
        return string.Equals(typed, Phrase, StringComparison.CurrentCultureIgnoreCase)
            || string.Equals(typed, EnglishPhrase, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The warning's title.
    /// </summary>
    internal static string Title => Loc.Tr("You have been warned");

    /// <summary>
    /// What the box asks for.
    /// </summary>
    internal static string Instruction => Loc.Tr("Type \"{1}\" to close this warning.", Phrase);

    /// <summary>
    /// Who warned the player and when, in local time.
    /// </summary>
    internal static string Byline(HostWarning warning)
    {
        var at = new DateTime(warning.AtUtcTicks, DateTimeKind.Utc).ToLocalTime();
        return Loc.Tr("Warned by {1} on {2}", warning.ByName, at.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
    }

    #endregion

    #region Entry points

    /// <summary>
    /// Once a frame: opens the oldest warning the server sent when none is open and the game can show it; reopens the one shown if its window was
    /// closed before it was confirmed.
    /// </summary>
    public void Poll()
    {
        if (player.HostMenu.Connection is not { } connection)
        {
            Forget();
            return;
        }

        if (IsOpen || !CanShow(connection)) return;

        _shown ??= TakeNew(connection);
        if (_shown is null) return;

        player.FaithfulScreens.Open(MultiplayerLayouts.WarningScreen);
        Typed = "";
    }

    /// <summary>
    /// The oldest warning the server sent that is not confirmed already; null when there is none.
    /// </summary>
    HostWarning? TakeNew(ReplicaConnection connection)
    {
        while (connection.TryTakeWarning(out var warning))
        {
            if (warning is not null && !_confirmed.Contains(warning.Id)) return warning;
        }

        return null;
    }

    /// <summary>
    /// The game left the server: the warning shown is dropped and its window closed (the server shows it again on the next join, as it was not
    /// confirmed).
    /// </summary>
    public void Forget()
    {
        _shown = null;
        _confirmed.Clear();
        if (IsOpen) player.FaithfulScreens.Close(MultiplayerLayouts.WarningScreen);
    }

    /// <summary>
    /// Closes the warning once the phrase is typed, telling the server it was confirmed.
    /// </summary>
    internal void Confirm()
    {
        if (_shown is not { } warning || !Understood) return;

        player.HostMenu.Connection?.ConfirmWarning(warning.Id);
        _confirmed.Add(warning.Id);
        _shown = null;
        player.FaithfulScreens.Close(MultiplayerLayouts.WarningScreen);
    }

    /// <summary>
    /// Whether the window can open now: seated in a world that shows, out of the title, with no other modal window or confirmation open.
    /// </summary>
    bool CanShow(ReplicaConnection connection) =>
        connection is { State: LinkState.Seated, Latest: not null }
        && player.UiVisible
        && !player.TitleOpen
        && !player.ModalOpen
        && player.Frontend.PendingConfirmation is null;

    #endregion

    #region Faithful screen

    /// <summary>
    /// Binds the Faithful window (<see cref="MultiplayerLayouts.Warning"/>): the title in the stamp face where it has the letters, the reason, who
    /// warned and when, the box and Close, live once the phrase is typed.
    /// </summary>
    internal void Bind(UiBindings b)
    {
        if (_shown is not { } warning) return;

        string title = Title.ToUpperInvariant();
        b.Text["lbTitle"] = "";
        b.Text["WarningTitle"] = title;
        if (!StampFaceHas(title))
            b.Properties["WarningTitle"] = new Dictionary<string, string> { ["FontName"] = "Kenshi_PaintedTextFont_Large" };

        b.Text["WarningReason"] = warning.Reason;
        b.Text["WarningBy"] = Byline(warning);
        b.Text["lbUnderstood"] = Instruction;
        b.Text["CloseButton"] = FrontendScreens.UpperCaption("Close");
        if (Understood)
        {
            b.Disabled.Remove("CloseButton");
            b.Actions["CloseButton"] = "CloseButton";
        }
        else
        {
            b.Disabled.Add("CloseButton");
        }
    }

    /// <summary>
    /// Handles the Faithful window's Close.
    /// </summary>
    internal void Action(MyGuiEvent e)
    {
        if (e.Widget == "CloseButton") Confirm();
    }

    /// <summary>
    /// Whether the stamp face (<c>Kenshi_UI_Messages</c>, which has only A to Z and the dot) can draw <paramref name="text"/>.
    /// </summary>
    static bool StampFaceHas(string text) => text.All(c => c is >= 'A' and <= 'Z' or ' ' or '.');

    #endregion
}
