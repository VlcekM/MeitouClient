using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Multiplayer;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Overview Tab 5 (DIALOGUE): full-size worn parchment ledger/journal displaying conversation lines and system notices in high-contrast dark,
/// umber, and ochre inks with automatic scroll-to-latest behavior. While the game plays on a server a switch on top shows the chat's history
/// (<see cref="MeitouChatHistory"/>) instead.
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
    /// The dialogue log's furthest scroll as of the last frame (the newest line at the bottom).
    /// </summary>
    float _dialogueEnd;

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
            _dialogueEnd = 0f;
            canvas.DrawCenteredText(Loc.Tr("No dialogue recorded yet"), innerR, 13f * s, canvas.Tokens.GreyedBright);
            return;
        }

        float px = 13f * s;
        float lineStep = canvas.Renderer.LineHeight(px) + 2f * s;
        float entryGap = 4f * s;

        var wrapped = new List<(IReadOnlyList<string> Lines, MessageTone Tone)>(entries.Count);
        float totalH = 0f;
        for (int i = 0; i < entries.Count; i++)
        {
            var lines = canvas.Renderer.WrapText(entries[i].Text, innerR.Width, px);
            wrapped.Add((lines, entries[i].Tone));
            totalH += Math.Max(1, lines.Count) * lineStep + entryGap;
        }

        ulong scrollId = KitMotion.Id(0x7600u);
        FollowNewest(canvas.Input, scrollId, totalH, innerR.Height);
        float scroll = canvas.Input.Scroll(scrollId, r, totalH, viewHeight: innerR.Height, barPadY: 8f * s, barHitW: 14f * s);

        canvas.Renderer.PushClip(innerR);
        float y = innerR.Y - scroll;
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

            y += entryH + entryGap;
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, r, totalH, innerR.Height, insetRight: 4f, padY: 8f);
    }

    /// <summary>
    /// Keeps the log on its newest line when its end moves (a line arrived, the layout changed) while it was scrolled to the end, and on its
    /// first showing; scrolled back, it stays where it is.
    /// </summary>
    void FollowNewest(KitInput input, ulong scrollId, float contentH, float viewH)
    {
        float end = MathF.Max(0f, contentH - viewH);
        if (end != _dialogueEnd && input.ScrollOffset(scrollId) >= _dialogueEnd - 1f) input.SetScroll(scrollId, end);

        _dialogueEnd = end;
    }

    #endregion
}
