using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Overview Tab 5 (DIALOGUE): full-size worn parchment ledger/journal displaying conversation lines and system notices in high-contrast dark,
/// umber, and ochre inks with automatic scroll-to-latest behavior.
/// </summary>
internal sealed class OverviewDialogueTab
{
    #region Drawing

    /// <summary>
    /// Draws the Dialogue log tab on a full worn-parchment journal sheet inside <paramref name="r"/>.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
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

        var wrapped = new List<(IReadOnlyList<string> Lines, MessageTone Tone)>(entries.Count);
        float totalH = 0f;
        for (int i = 0; i < entries.Count; i++)
        {
            var lines = canvas.Renderer.WrapText(entries[i].Text, innerR.Width, px);
            wrapped.Add((lines, entries[i].Tone));
            totalH += Math.Max(1, lines.Count) * lineStep + entryGap;
        }

        ulong scrollId = KitMotion.Id(0x7600u);
        if (player.DialogueLog.ConsumeScrollToLatest())
            canvas.Input.SetScroll(scrollId, MathF.Max(0f, totalH - innerR.Height));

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

    #endregion
}
