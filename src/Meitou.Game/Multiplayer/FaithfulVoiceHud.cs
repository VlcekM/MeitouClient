using Meitou.Data.Ui;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// Proximity voice chat HUD indicator in the Faithful UI: a compact floating Kenshi panel below the chat showing when the player is transmitting
/// (or muted in Voice activation mode) and listing currently speaking nearby players. Clicks pass through.
/// </summary>
sealed class FaithfulVoiceHud(PlayerInterface player)
{
    /// <summary>
    /// Root panel and text box widget names.
    /// </summary>
    internal const string RootName = "VoicePanel", TextBoxName = "VoiceLines";

    /// <summary>
    /// Panel screen-fraction placement and line metrics (sits below the Faithful chat panel's current bounds).
    /// </summary>
    const float PanelX = 0.006f, PanelFallbackY = 0.010f, PanelGapPx = 4f, PanelW = 0.18f, FrameH = 0.018f, LineH = 0.018f, InsetX = 0.05f;

    /// <summary>
    /// Cached expanded MyGUI layout.
    /// </summary>
    MyGuiLayout? _layout;

    /// <summary>
    /// Adds the voice status panel controls when transmitting, muted in VAD mode, or hearing remote speakers.
    /// </summary>
    public void Add(List<UiControl> controls)
    {
        var voice = player.Voice;
        if (!voice.Active || !player.Chat.Shown) return;

        bool showTalking = voice.Transmitting;
        bool showMuted = !showTalking && voice.SelfMuted && voice.VoiceActivation;
        var speakers = voice.ActiveSpeakers;
        if (!showTalking && !showMuted && speakers.Count == 0) return;

        var lines = new List<string>(speakers.Count + 1);
        string green = PlayerInterface.Tag("0.45 0.95 0.55");
        string red = PlayerInterface.Tag(PlayerInterface.BadColour);
        if (showTalking) lines.Add(green + MyGuiColours.Literal(Loc.Tr("Talking")));
        else if (showMuted) lines.Add(red + MyGuiColours.Literal(Loc.Tr("Mic muted")));

        foreach (var speaker in speakers) lines.Add(green + MyGuiColours.Literal(speaker.Name));

        _layout ??= MyGuiTemplates.Expand(MultiplayerLayouts.VoiceHud(), player.UiResources);
        var b = new UiBindings();
        b.Text[TextBoxName] = string.Join('\n', lines);
        b.Properties[TextBoxName] = new Dictionary<string, string> { ["NeedMouse"] = "false" };

        var chatBounds = player.ChatPanel.LastBounds;
        float topY = chatBounds.Height > 0f ? chatBounds.Y + chatBounds.Height + PanelGapPx : PanelFallbackY * player.Height;
        float panelH = (FrameH + LineH * lines.Count) * player.Height;
        topY = MathF.Min(topY, MathF.Max(0f, player.Height - panelH - 4f));
        var panel = new UiRect(PanelX * player.Width, topY, PanelW * player.Width, panelH);
        float inset = InsetX * panel.Width, frame = FrameH * player.Height * 0.5f;
        b.Positions[RootName] = panel;
        b.Positions[TextBoxName] = new UiRect(panel.X + inset, panel.Y + frame, panel.Width - inset * 2f, panel.Height - frame * 2f);

        var arranged = MyGuiPresentation.Arrange(_layout, player.Width, player.Height, b, player.UiResources.Layers);
        controls.AddRange(arranged.Select(c => c with { Pickable = false }));
    }
}
