using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Multiplayer;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Overview Tab 5 (DIALOGUE): full-size worn parchment ledger/journal displaying conversation lines and system notices in high-contrast dark,
/// umber, and ochre inks, following the newest line while scrolled to the end (<see cref="LogScrollFollow"/>). While the game plays on a server a
/// switch on top shows the chat's history (<see cref="MeitouChatHistory"/>) instead.
/// </summary>
internal sealed class OverviewDialogueTab
{
    #region Drawing

    /// <summary>
    /// The Dialogue / Chat switch's widget ID.
    /// </summary>
    static readonly ulong IdView = KitMotion.Id(0x7601u);

    /// <summary>
    /// The switch's logical size and the gap under it.
    /// </summary>
    const float ViewWidth = 240f, ViewHeight = 28f, ViewGap = 8f;

    /// <summary>
    /// The chat's history, the switch's second view.
    /// </summary>
    readonly MeitouChatHistory _chatHistory = new();

    /// <summary>
    /// Whether the switch shows the chat's history (kept while the game leaves its server, for the next).
    /// </summary>
    bool _showChat;

    /// <summary>
    /// The Dialogue log's scroll well's widget ID.
    /// </summary>
    static readonly ulong IdScroll = KitMotion.Id(0x7600u);

    /// <summary>
    /// Keeps the Dialogue log on its newest line while it is scrolled to the end, and holds the lines in view while it is scrolled back.
    /// </summary>
    readonly LogScrollFollow _follow = new();

    /// <summary>
    /// Each Dialogue log entry's height with the gap under it as last drawn, oldest first.
    /// </summary>
    readonly List<float> _entryHeights = [];

    /// <summary>
    /// <see cref="DialogueLog.Dropped"/> as of the last drawing.
    /// </summary>
    long _dropped;

    /// <summary>
    /// Draws the tab inside <paramref name="r"/>: on a server the Dialogue / Chat switch and the view it picks, else the Dialogue log.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        if (!player.Chat.OnServer)
        {
            DrawDialogue(canvas, player, r, s);
            return;
        }

        var switchR = new UiRect(r.X, r.Y, MathF.Min(ViewWidth * s, r.Width), ViewHeight * s);
        ReadOnlySpan<string> views = [Loc.Tr("Dialogue"), Loc.Tr("Chat")];
        _showChat = canvas.SegmentedSwitch(IdView, switchR, views, _showChat ? 1 : 0) == 1;

        float viewY = switchR.Y + switchR.Height + ViewGap * s;
        var viewR = new UiRect(r.X, viewY, r.Width, MathF.Max(0f, r.Y + r.Height - viewY));
        if (_showChat) _chatHistory.Draw(canvas, player.Chat.Log, viewR, s, player.Chat.ShowPlace);
        else DrawDialogue(canvas, player, viewR, s);
    }

    /// <summary>
    /// Draws the Dialogue log on a full worn-parchment journal sheet inside <paramref name="r"/>.
    /// </summary>
    void DrawDialogue(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        MeitouPanelHelpers.DrawWarmWell(canvas, r, 4f);

        float padX = 16f * s, padY = 12f * s;
        var innerR = new UiRect(r.X + padX, r.Y + padY, MathF.Max(20f, r.Width - padX * 2f - 10f * s), MathF.Max(20f, r.Height - padY * 2f));
        var entries = player.DialogueLog.Entries;

        if (entries.Count == 0)
        {
            canvas.DrawCenteredText(Loc.Tr("No dialogue recorded yet"), innerR, 13f * s, canvas.Tokens.GreyedBright);
            return;
        }

        float px = 13f * s;
        float lineStep = canvas.Renderer.LineHeight(px) + 2f * s;
        float entryGap = 4f * s;

        float droppedH = DroppedHeight(player.DialogueLog);
        var wrapped = new List<(IReadOnlyList<string> Lines, MessageTone Tone)>(entries.Count);
        float totalH = 0f;
        _entryHeights.Clear();
        for (int i = 0; i < entries.Count; i++)
        {
            var lines = canvas.Renderer.WrapText(entries[i].Text, innerR.Width, px);
            wrapped.Add((lines, entries[i].Tone));
            _entryHeights.Add(Math.Max(1, lines.Count) * lineStep + entryGap);
            totalH += _entryHeights[i];
        }

        _follow.Update(canvas.Input, IdScroll, totalH, innerR.Height, droppedH);
        float scroll = canvas.Input.Scroll(IdScroll, r, totalH, viewHeight: innerR.Height, barPadY: 8f * s, barHitW: 14f * s);

        canvas.Renderer.PushClip(innerR);
        DrawEntries(canvas, wrapped, innerR, innerR.Y - scroll, px, lineStep);
        canvas.Renderer.PopClip();
        canvas.Scrollbar(IdScroll, r, totalH, innerR.Height, insetRight: 4f, padY: 8f);
    }

    /// <summary>
    /// The height of the entries <paramref name="log"/> dropped since the last drawing, as they were last drawn.
    /// </summary>
    float DroppedHeight(DialogueLog log)
    {
        long dropped = log.Dropped - _dropped;
        _dropped = log.Dropped;

        float height = 0f;
        for (int i = 0; i < dropped && i < _entryHeights.Count; i++)
            height += _entryHeights[i];

        return height;
    }

    /// <summary>
    /// Draws the <paramref name="wrapped"/> entries that show in <paramref name="innerR"/>, the first one's top at <paramref name="y"/>, each in
    /// the ink of its tone.
    /// </summary>
    void DrawEntries(KitCanvas canvas, List<(IReadOnlyList<string> Lines, MessageTone Tone)> wrapped, UiRect innerR, float y, float px,
        float lineStep)
    {
        var sysInk = UiTokens.Hex(0xd4a45a, 1f);
        for (int i = 0; i < wrapped.Count; i++)
        {
            var (lines, tone) = wrapped[i];
            float entryH = Math.Max(1, lines.Count) * lineStep;
            if (y + entryH >= innerR.Y && y <= innerR.Y + innerR.Height)
            {
                var ink = tone switch
                {
                    MessageTone.Player => canvas.Tokens.PaperLight,
                    MessageTone.System => sysInk,
                    _ => canvas.Tokens.Main,
                };

                for (int l = 0; l < lines.Count; l++)
                {
                    float ly = y + l * lineStep;
                    if (ly + lineStep >= innerR.Y && ly <= innerR.Y + innerR.Height && lines[l].Length > 0)
                        canvas.Renderer.DrawText(lines[l], innerR.X, ly, px, ink);
                }
            }

            y += _entryHeights[i];
        }
    }

    #endregion
}
