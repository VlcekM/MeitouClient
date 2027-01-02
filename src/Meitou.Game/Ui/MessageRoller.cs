using Meitou.Data.Ui;

namespace Meitou.Game.Ui;

/// <summary>
/// The message panel (the original's MessageRoller, docs/game/ui-screens.md "Messages"): notices in turn, each also logged in the
/// <see cref="DialogueLog"/>.
/// </summary>
sealed class MessageRoller(PlayerInterface player)
{
    /// <summary>
    /// The seconds a message holds at full alpha, then the alpha it loses per second (<b>Verified</b>).
    /// </summary>
    const float NoticeHoldSeconds = 4, NoticeFadeRate = 3;

    /// <summary>
    /// Seconds to read an operator's server announcement before it fades.
    /// </summary>
    const float AnnouncementHoldSeconds = 10;

    /// <summary>
    /// The messages waiting for the panel, with their error styling, hold time and server announcement flag.
    /// </summary>
    readonly Queue<(string Text, bool Error, float Hold, bool Announcement)> _noticeQueue = new();

    /// <summary>
    /// The message shown; null when none is.
    /// </summary>
    (string Text, bool Error, bool Announcement)? _notice;

    /// <summary>
    /// The currently displayed notice for the native Meitou HUD roller.
    /// </summary>
    internal (string Text, bool Error, bool Announcement)? CurrentNotice => _notice;

    /// <summary>
    /// The current notice opacity (<c>0..1</c>).
    /// </summary>
    internal float NoticeAlpha => _noticeAlpha;

    /// <summary>
    /// The shown message's seconds left at full alpha, and its alpha.
    /// </summary>
    float _noticeHold, _noticeAlpha;

    /// <summary>
    /// The timestamp of the last poll; 0 before the first.
    /// </summary>
    long _noticeAt;

    /// <summary>
    /// The game's <c>Kenshi_MessagePanel</c> layout; null when the install has none.
    /// </summary>
    internal MyGuiLayout? MessageLayout;

    /// <summary>
    /// The name of the widget that draws the message text box's text (its template's client).
    /// </summary>
    internal string? MessageClient;

    /// <summary>
    /// Logs the message and queues its line for the panel (<see cref="PlayerInterface.Notice"/>), unless the same text is already queued or showing.
    /// </summary>
    internal void QueueNotice(string text, bool error, string? logText, bool announcement = false)
    {
        string line = LogNotice(text, logText);
        if (IsQueuedOrShown(line)) return;

        _noticeQueue.Enqueue((line, error, announcement ? AnnouncementHoldSeconds : NoticeHoldSeconds, announcement));
    }

    /// <summary>
    /// Logs the message and shows its line immediately at full alpha, replacing any non-announcement notice currently on screen.
    /// </summary>
    internal void ReplaceNotice(string text, bool error = false, string? logText = null)
    {
        string line = LogNotice(text, logText);
        if (_notice is { Announcement: true } active)
            _noticeQueue.Enqueue((active.Text, active.Error, MathF.Max(_noticeHold, 1), true));

        _notice = (line, error, false);
        _noticeHold = NoticeHoldSeconds;
        _noticeAlpha = 1;
        _noticeAt = System.Diagnostics.Stopwatch.GetTimestamp();
    }

    /// <summary>
    /// Translates and logs a notice line in <see cref="DialogueLog"/>, returning the single-line text for the panel.
    /// </summary>
    string LogNotice(string text, string? logText)
    {
        string line = Loc.Tr(text).ReplaceLineEndings(" ");
        player.DialogueLog.LogMessage("", logText?.ReplaceLineEndings(" ") ?? line, MessageTone.System);
        return line;
    }

    /// <summary>
    /// Drops the message shown and those waiting: they told of a world that is gone (the original's <c>GameWorld::resetGame</c> empties its panel on
    /// every load, import and new game, docs/game/ui-screens.md "Messages"). A server's announcements stay: they come with the chat, not the world.
    /// </summary>
    internal void Clear()
    {
        if (_notice is { Announcement: false }) _notice = null;
        for (int left = _noticeQueue.Count; left > 0; left--)
            if (_noticeQueue.Dequeue() is { Announcement: true } kept) _noticeQueue.Enqueue(kept);
    }

    /// <summary>
    /// Whether <paramref name="line"/> is the shown message's text or a queued one's: the original adds no copy of either (<b>Verified</b>,
    /// <c>FUN_140724530</c>).
    /// </summary>
    bool IsQueuedOrShown(string line)
    {
        if (_notice is { } shown && shown.Text == line) return true;

        foreach (var (queued, _, _, _) in _noticeQueue)
            if (queued == line) return true;

        return false;
    }

    /// <summary>
    /// Once a frame: the next queued message comes up at full alpha when none shows; the shown one holds, then fades out.
    /// </summary>
    internal void PollNotice()
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        float dt = _noticeAt == 0 ? 0 : MathF.Min((float)System.Diagnostics.Stopwatch.GetElapsedTime(_noticeAt, now).TotalSeconds, 0.25f);
        _noticeAt = now;
        if (_notice is null)
        {
            if (_noticeQueue.TryDequeue(out var next))
                (_notice, _noticeHold, _noticeAlpha) = ((next.Text, next.Error, next.Announcement), next.Hold, 1);
            return;
        }

        if ((_noticeHold -= dt) < 0 && (_noticeAlpha -= dt * NoticeFadeRate) <= 0) _notice = null;
    }

    /// <summary>
    /// The shown message in the game's <c>Kenshi_MessagePanel</c> layout, placed where the HUD's <c>MessagePanel</c> is (shifted below
    /// <paramref name="minY"/> so it never overlaps active top banners); it never takes the mouse.
    /// </summary>
    internal void AddNotice(List<UiControl> controls, float minY = 0f)
    {
        if (_notice is not { } shown || MessageLayout is null || MessageLayout.Roots.Count == 0) return;

        var root = MessageLayout.Roots[0];
        var b = new UiBindings();
        if (player.FaithfulHud.Find("MessagePanel") is { RealPosition: true } slot)
        {
            // Its own size at the slot, shrinking with the HUD.
            var at = player.HudPanelRect(root with { Position = root.Position with { X = slot.Position.X, Y = slot.Position.Y } });
            b.Positions[root.Name] = at with { Y = MathF.Max(at.Y, MathF.Truncate(minY * player.Height)) };
        }
        else if (minY > 0f)
            b.RelativePositions[root] = root.Position with { Y = MathF.Max(root.Position.Y, minY) };
        b.Text["MessageTextBox"] = shown.Text;
        string alpha = Math.Clamp(_noticeAlpha, 0, 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        b.Properties[root.Name] = new Dictionary<string, string> { ["Alpha"] = alpha };
        foreach (var w in MessageLayout.Widgets.Where(w => w != root))
            b.Properties[w.Name] = new Dictionary<string, string> { ["NeedMouse"] = "false" };

        // The EditBox's alignment is its text's, which the template's client draws.
        if (MessageClient is not null)
        {
            string textStyle = "Kenshi_WordWrapEmpty_StandardText_Large";
            string ink = shown.Error ? PlayerInterface.BadColour : MyGuiColours.TemplateInk(player.UiResources, textStyle);
            b.Properties[MessageClient] = new Dictionary<string, string>
            {
                ["NeedMouse"] = "false",
                ["TextAlign"] = "Center",
                ["TextColour"] = ink,
            };
        }

        float? scale = player.HudScale != player.InterfaceScale ? player.HudScale : null;
        var arranged = MyGuiPresentation.Arrange(MessageLayout, player.Width, player.Height, b, player.UiResources.Layers);
        controls.AddRange(arranged.Select(c => c with { Pickable = false, InterfaceScale = scale }));
    }
}
