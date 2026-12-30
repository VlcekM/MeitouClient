using Meitou.Data.Ui;
using Meitou.Game.Host.Replica;
using Meitou.Game.Title;
using Meitou.Game.Ui;
using Meitou.Simulation.Player;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The server's greeting (<c>--motd</c>, docs/replication.md "Server rules") and, on a Clans server, the Clans mode onboarding guide shown beside it
/// in a larger two-column window (<see cref="MeitouMotdWindow"/> in the Meitou UI, <see cref="MultiplayerLayouts.Motd"/> in the Faithful UI).
/// On a Clans server it opens automatically on the first join (even without a server MOTD) and on every subsequent join that carries an MOTD; on a
/// Co-op server an MOTD still opens in a plain message box. Reopenable at any time on a server with <c>/motd</c>.
/// </summary>
sealed class MotdPrompt(PlayerInterface player)
{
    #region State

    /// <summary>
    /// Brand labels for the optional community link buttons in the MOTD.
    /// </summary>
    internal const string DiscordLabel = "Discord", KofiLabel = "Ko-fi";

    /// <summary>
    /// The greeting shown since the game joined from the title: the server's address, its MOTD text, links, and whether it opened in Clans mode.
    /// </summary>
    (string Remote, string Text, string DiscordUrl, string KofiUrl, bool Clans)? _shown;

    /// <summary>
    /// The MOTD text captured when the window opened (empty when the server sent no MOTD).
    /// </summary>
    string _motdText = "";

    /// <summary>
    /// The optional verified Discord invite URL captured when the window opened (empty when unset).
    /// </summary>
    string _discordUrl = "";

    /// <summary>
    /// The optional verified Ko-fi URL captured when the window opened (empty when unset).
    /// </summary>
    string _kofiUrl = "";

    /// <summary>
    /// The active slide index in <see cref="Slides"/>.
    /// </summary>
    int _slideIndex;

    /// <summary>
    /// Whether the Clans MOTD &amp; guide window is currently open.
    /// </summary>
    public bool IsOpen => player.FaithfulScreens.IsOpen(MultiplayerLayouts.MotdScreen);

    /// <summary>
    /// The server's MOTD text shown in the left pane (empty when the server set none).
    /// </summary>
    internal string MotdText => _motdText;

    /// <summary>
    /// Optional verified Discord invite URL shown in the MOTD window (empty when unset).
    /// </summary>
    internal string DiscordUrl => _discordUrl;

    /// <summary>
    /// Optional verified Ko-fi URL shown in the MOTD window (empty when unset).
    /// </summary>
    internal string KofiUrl => _kofiUrl;

    /// <summary>
    /// The zero-based index of the slide currently shown in the right pane.
    /// </summary>
    internal int SlideIndex => _slideIndex;

    /// <summary>
    /// The Clans mode onboarding slides tailored to the current server's rules.
    /// </summary>
    internal IReadOnlyList<ClansGuideSlides.Slide> Slides =>
        ClansGuideSlides.Build(player.HostMenu.Connection?.Latest?.Current.Rules ?? player.Session.CurrentSnapshot.Rules);

    #endregion

    #region Entry points

    /// <summary>
    /// Once a frame: shows the server's greeting (and Clans guide on a Clans server) when it is new and the game can show it.
    /// </summary>
    public void Poll()
    {
        if (player.HostMenu.Connection is not { } connection)
        {
            Forget();
            return;
        }

        if (!CanShow(connection)) return;

        var snapshot = connection.Latest!.Current;
        bool clans = snapshot.Viewer.Mode == PlayerMode.FreeClans;
        string text = connection.Motd ?? "";
        string discordUrl = connection.DiscordUrl ?? "";
        string kofiUrl = connection.KofiUrl ?? "";
        bool hasContent = text.Length > 0 || discordUrl.Length > 0 || kofiUrl.Length > 0;
        bool firstClans = clans && !player.MultiplayerDialog.Settings.ClansGuideSeen;

        if (!firstClans && !hasContent) return;
        if ((connection.Remote, text, discordUrl, kofiUrl, clans) == _shown) return;

        _shown = (connection.Remote, text, discordUrl, kofiUrl, clans);
        if (clans) OpenClansWindow(text, discordUrl, kofiUrl);
        else OpenCoopBox(text, discordUrl, kofiUrl);
    }

    /// <summary>
    /// The game left the server: the greeting shown is forgotten (so joining again, even the same server, shows it again) and its window closed.
    /// Called on leaving too, since the title draws no HUD and so never polls with the connection gone.
    /// </summary>
    public void Forget()
    {
        _shown = null;
        if (IsOpen) player.FaithfulScreens.Close(MultiplayerLayouts.MotdScreen);
    }

    /// <summary>
    /// Reopens the MOTD window on demand (from <c>/motd</c> in chat): opens the split MOTD and Clans guide window on a Clans server, or the MOTD
    /// message box on a Co-op server. Returns false when not on a server or when a Co-op server has no MOTD.
    /// </summary>
    public bool OpenFromChat()
    {
        if (player.HostMenu.Connection is not { State: LinkState.Seated, Latest: { } latest } connection) return false;

        string text = connection.Motd ?? "";
        string discordUrl = connection.DiscordUrl ?? "";
        string kofiUrl = connection.KofiUrl ?? "";
        if (latest.Current.Viewer.Mode == PlayerMode.FreeClans)
        {
            OpenClansWindow(text, discordUrl, kofiUrl);
            return true;
        }

        if (text.Length == 0 && discordUrl.Length == 0 && kofiUrl.Length == 0) return false;

        OpenCoopBox(text, discordUrl, kofiUrl);
        return true;
    }

    /// <summary>
    /// Moves the active guide slide by <paramref name="delta"/> (clamped to the slide range).
    /// </summary>
    internal void StepSlide(int delta) => SelectSlide(_slideIndex + delta);

    /// <summary>
    /// Selects slide <paramref name="index"/> (clamped to the slide range).
    /// </summary>
    internal void SelectSlide(int index)
    {
        int count = Slides.Count;
        if (count <= 0) return;

        _slideIndex = Math.Clamp(index, 0, count - 1);
    }

    /// <summary>
    /// Closes the Clans MOTD &amp; guide window and marks the Clans guide as seen so a server without an MOTD does not reopen it automatically.
    /// </summary>
    internal void Close()
    {
        if (!IsOpen) return;

        player.FaithfulScreens.Close(MultiplayerLayouts.MotdScreen);
        var settings = player.MultiplayerDialog.Settings;
        if (!settings.ClansGuideSeen)
        {
            settings.ClansGuideSeen = true;
            player.MultiplayerDialog.SaveSettings?.Invoke();
        }
    }

    /// <summary>
    /// Opens the unified Clans MOTD &amp; guide window showing <paramref name="motdText"/> and optional links on the left and slide 0 on the right.
    /// </summary>
    void OpenClansWindow(string motdText, string discordUrl, string kofiUrl)
    {
        _motdText = motdText;
        _discordUrl = discordUrl;
        _kofiUrl = kofiUrl;
        _slideIndex = 0;
        ClansGuideSlides.EnsureImages(player.UiTextures);
        player.FaithfulScreens.Open(MultiplayerLayouts.MotdScreen);
    }

    /// <summary>
    /// Opens the Co-op MOTD message box, showing clickable Discord/Ko-fi link cards when configured.
    /// </summary>
    void OpenCoopBox(string text, string discordUrl, string kofiUrl)
    {
        string title = Loc.Tr("Message of the day").ToUpperInvariant();
        if (discordUrl.Length == 0 && kofiUrl.Length == 0)
        {
            player.PlainMessageBox(title, text);
            return;
        }

        var links = new List<MessageLink>(2);
        if (discordUrl.Length > 0) links.Add(new(DiscordLabel, discordUrl));
        if (kofiUrl.Length > 0) links.Add(new(KofiLabel, kofiUrl));
        player.PlainMessageLinks(title, text, links);
    }

    /// <summary>
    /// Whether the prompt can open now: seated in a world that shows, with the interface up and no other modal open.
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
    /// Binds the Faithful UI layout (<see cref="MultiplayerLayouts.Motd"/>).
    /// </summary>
    internal void Bind(UiBindings b)
    {
        ClansGuideSlides.EnsureImages(player.UiTextures);
        var slides = Slides;
        int index = Math.Clamp(_slideIndex, 0, Math.Max(0, slides.Count - 1));
        var slide = slides[index];

        b.Text["lbTitle"] = FrontendScreens.UpperCaption("Message of the day");
        b.Text["lbMotdHeading"] = Loc.Tr("Message of the day");
        b.Text["MotdText"] = _motdText.Length > 0 ? _motdText : DefaultClansWelcome();
        b.Text["lbGuideHeading"] = Loc.Tr("Clans guide");
        b.Text["SlideCounter"] = Loc.Tr("{1} / {2}", index + 1, slides.Count);
        b.Text["SlideTitle"] = slide.Title;
        b.Text["SlideDesc"] = slide.Description;

        b.Properties["SlideImage"] = new Dictionary<string, string> { ["ImageTexture"] = slide.TextureKey };

        BindButton(b, "PrevButton", Loc.Tr("Previous"), enabled: index > 0);
        BindButton(b, "NextButton", Loc.Tr("Next"), enabled: index + 1 < slides.Count);
        BindButton(b, "CloseButton", Loc.Tr("Continue"), enabled: true);
        BindOptionalLink(b, "DiscordButton", DiscordLabel, _discordUrl);
        BindOptionalLink(b, "KofiButton", KofiLabel, _kofiUrl);
    }

    /// <summary>
    /// Handles clicks on the Faithful MOTD &amp; guide window.
    /// </summary>
    internal void Action(MyGuiEvent e)
    {
        switch (e.Widget)
        {
            case "PrevButton": StepSlide(-1); break;
            case "NextButton": StepSlide(1); break;
            case "CloseButton": Close(); break;
            case "DiscordButton": BrowserLink.Open(_discordUrl); break;
            case "KofiButton": BrowserLink.Open(_kofiUrl); break;
        }
    }

    /// <summary>
    /// Shows and binds an optional Faithful community link button when <paramref name="url"/> is non-empty; hides it otherwise.
    /// </summary>
    static void BindOptionalLink(UiBindings b, string widget, string caption, string url)
    {
        if (url.Length == 0)
        {
            b.Hidden.Add(widget);
            return;
        }

        b.Hidden.Remove(widget);
        BindButton(b, widget, caption, enabled: true);
    }

    /// <summary>
    /// Fallback text shown on the left side when a Clans server has no custom <c>--motd</c>.
    /// </summary>
    internal static string DefaultClansWelcome() =>
        Loc.Tr("Welcome to Clans mode. Each player leads their own faction in a shared world, with shared factions, permanent allies, temporary coalitions, player shops, a global market, and property renting.");

    /// <summary>
    /// Enables or disables a Faithful button and writes its caption.
    /// </summary>
    static void BindButton(UiBindings b, string widget, string caption, bool enabled)
    {
        b.Text[widget] = caption;
        if (enabled)
        {
            b.Disabled.Remove(widget);
            b.Actions[widget] = widget;
        }
        else
        {
            b.Disabled.Add(widget);
        }
    }

    #endregion
}
