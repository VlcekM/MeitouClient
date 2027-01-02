using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Host.Input;
using Meitou.Game.Ui.Hud;
using Meitou.Game.Ui.Kit;
using Meitou.Simulation;
using Meitou.Simulation.Progression;
using Meitou.Simulation.Publishing;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// Native Meitou UI Hub restoration board (<see cref="HubWindow"/>): a 5-tier interactive milestone stepper with reward preview, carrier and
/// treasury status strip, and scrollable resource contribution cards with item icons, progress meters and quick donation buttons. Runs on both
/// Vulkan and Metal via <see cref="KitCanvas"/> and <see cref="MeitouServerPlate"/>.
/// </summary>
internal sealed class MeitouHubWindow
{
    #region Constants & state

    /// <summary>
    /// Logical window dimensions in Meitou UI units.
    /// </summary>
    const float LogicalWidth = 780f, LogicalHeight = 670f;

    /// <summary>
    /// Layout metrics in logical pixels.
    /// </summary>
    const float TabBarHeight = 32f, TierCardHeight = 104f, StatusBarHeight = 36f, SectionGap = 12f, RowHeight = 60f, RowGap = 7f, WellPad = 10f;

    /// <summary>
    /// Maximum Hub restoration tier.
    /// </summary>
    const int MaxTier = 5;

    /// <summary>
    /// Stable widget ids for <see cref="KitInput"/> (reserved <c>0x8FD</c> block).
    /// </summary>
    static readonly ulong IdClose = KitMotion.Id(0x8FD0u), IdCloseButton = KitMotion.Id(0x8FD1u), IdCostScroll = KitMotion.Id(0x8FD2u),
        IdTabContribute = KitMotion.Id(0x8FD3u), IdTabLeaderboard = KitMotion.Id(0x8FD4u), IdBoardResScroll = KitMotion.Id(0x8FD5u),
        IdBoardRankScroll = KitMotion.Id(0x8FD6u);

    /// <summary>
    /// Widget id scopes for tier selector nodes, leaderboard resource tabs and per-row donation buttons.
    /// </summary>
    const uint TierScope = 0x8FE0u, BoardResScope = 0x8FE8u, GiveScope = 0x8FF0u;

    /// <summary>
    /// Shared rust plate, backdrop, open/close fade and footer.
    /// </summary>
    readonly MeitouServerPlate _plate = new(LogicalWidth, LogicalHeight, IdClose, IdCloseButton);

    /// <summary>
    /// Active tab index (0: Contributions, 1: Contributor leaderboard).
    /// </summary>
    int _activeTab;

    /// <summary>
    /// Selected resource index inside the contributor leaderboard tab.
    /// </summary>
    int _selectedResource;

    /// <summary>
    /// Tier currently previewed in the reward strip (1..5), reset whenever the board opens or the town's tier advances.
    /// </summary>
    int _previewTier;

    /// <summary>
    /// Last observed server tier, used to snap <see cref="_previewTier"/> forward when a tier completes.
    /// </summary>
    int _lastTier = -1;

    /// <summary>
    /// Whether the board was open on the previous frame.
    /// </summary>
    bool _wasOpen;

    #endregion

    #region Town notice

    /// <summary>
    /// Height in logical pixels for the heading, ink rule and restoration details.
    /// </summary>
    internal const float BannerHeight = 58f;

    /// <summary>
    /// Print the town mark and restoration status on one clickable sheet, using the active UI skin's paper and ink.
    /// </summary>
    internal static bool DrawBanner(KitCanvas canvas, PlayerInterface player, ProgressionView view, UiRect bounds)
    {
        string title = Loc.Tr("Hub contributions");
        string tier = Loc.Tr("Tier {1}", view.Tier + "/" + MaxTier);
        string status = view.Tier >= MaxTier ? Loc.Tr("Completed")
            : view.Due > 0 ? Loc.Tr("Under construction")
            : Loc.Tr("Contributing clans {1}", view.Contributors);

        float s = canvas.Scale;
        var renderer = canvas.Renderer;
        float width = bounds.Width - 26f * s;
        float minTitle = renderer.MeasureBannerText(title, 15f * s, 0.4f * s, uppercase: false);
        float minDetails = renderer.MeasureText(tier, 11f * s) + renderer.MeasureText(status, 11f * s) + 10f * s;
        string? hint = minDetails > width ? status : null;

        canvas.Input.RegisterHitArea(bounds);
        var (clicked, face, ink) = canvas.PaperButtonFrame(KitMotion.Id(0x4B0Bu), bounds, tooltip: hint);
        float left = face.X + 13f * s;
        float right = face.X + face.Width - 13f * s;
        float markWidth = 46f * s;
        if (width - markWidth >= MathF.Max(minTitle, minDetails) && TownMark(canvas, player, face, ink)) left += markWidth;

        // DrawBannerText reserves eight screen pixels at either end of its bounds.
        var heading = new UiRect(left - 8f, face.Y + 6f * s, right - left + 16f, 24f * s);
        renderer.DrawBannerText(title, heading, 20f * s, ink, 0.4f * s, shadow: false, uppercase: false);
        float rule = face.Y + 31f * s;
        renderer.Line(new(left, rule), new(right, rule), MathF.Max(1f, s), ink with { W = 0.42f });
        BannerDetails(canvas, new(left, rule + s, right - left, 19f * s), ink, tier, hint == null ? status : null);
        return clicked;
    }

    /// <summary>
    /// Use the same town silhouette as the Hub map shortcut. Leave the whole sheet to the type if the skin lacks the marker.
    /// </summary>
    static bool TownMark(KitCanvas canvas, PlayerInterface player, UiRect face, Vector4 ink)
    {
        if (player.UiTextures?.TryResolveImageSampled(player.UiResources, "Kenshi_MapMarkers", "Town", "Town") is not { } town)
            return false;

        float s = canvas.Scale;
        var box = new UiRect(face.X + 11f * s, face.Y + 10f * s, 38f * s, 38f * s);
        var mark = MeitouPanelHelpers.FitAspect(box, (int)town.Width, (int)town.Height);
        canvas.Renderer.Texture(town.Sampled, mark, town.Uv, ink with { W = 0.88f });
        return true;
    }

    /// <summary>
    /// Keep the tier legible on a narrow dock. Long translations can use the full tooltip for the second entry.
    /// </summary>
    static void BannerDetails(KitCanvas canvas, UiRect row, Vector4 ink, string tier, string? status)
    {
        float s = canvas.Scale;
        float size = 12f * s;
        if (status == null)
        {
            canvas.DrawCenteredText(tier, row, size, ink);
            return;
        }

        var renderer = canvas.Renderer;
        if (renderer.MeasureText(tier, size) + renderer.MeasureText(status, size) > row.Width - 10f * s) size = 11f * s;

        renderer.DrawText(tier, row.X, row.Y + (row.Height - renderer.LineHeight(size)) * 0.5f, size, ink);
        canvas.DrawRightText(status, row, size, ink);
    }

    #endregion

    #region Entry points

    /// <summary>
    /// Draws the Hub restoration board while open (and during its close fade); returns true when drawn.
    /// </summary>
    public bool Draw(KitCanvas canvas, PlayerInterface player, float viewportW, float viewportH)
    {
        var hub = player.HubWindow;
        var view = hub.View;
        bool isOpen = player.UiVisible && hub.IsOpen && view is not null;

        if (isOpen && view is not null)
        {
            if (!_wasOpen || hub.OpenOnLeaderboard)
            {
                _activeTab = hub.OpenOnLeaderboard ? 1 : 0;
                hub.OpenOnLeaderboard = false;
            }

            if (!_wasOpen || _lastTier != view.Tier)
            {
                _previewTier = Math.Min(MaxTier, view.Tier + 1);
                _lastTier = view.Tier;
            }
        }

        _wasOpen = isOpen;
        string footerHint = _activeTab == 0 && view is not null && view.Tier < MaxTier && view.Due == 0
            ? Loc.Tr("Select a carrier in The Hub. Only leaders can spend clan funds.")
            : "";

        return _plate.Draw(canvas, player, viewportW, viewportH, isOpen, Loc.Tr("Hub contributions"), (footerHint, false), hub.Close,
            (bodyR, s) =>
            {
                if (view is not null) DrawBody(canvas, player, hub, view, bodyR, s);
            });
    }

    /// <summary>
    /// Closes the Hub restoration board on Escape.
    /// </summary>
    public bool HandleKey(PlayerInterface player, Key key)
    {
        if (key != Key.Escape) return false;

        player.HubWindow.Close();
        return true;
    }

    #endregion

    #region Body layout

    /// <summary>
    /// Draws the top tab bar and either the restoration contributions view or the per-resource contributor leaderboard.
    /// </summary>
    void DrawBody(KitCanvas canvas, PlayerInterface player, HubWindow hub, ProgressionView view, UiRect bodyR, float s)
    {
        float gap = SectionGap * s;
        float tabH = TabBarHeight * s;
        DrawTabBar(canvas, player, view, new UiRect(bodyR.X, bodyR.Y, bodyR.Width, tabH), s);

        var contentR = new UiRect(bodyR.X, bodyR.Y + tabH + gap, bodyR.Width, MathF.Max(140f * s, bodyR.Height - tabH - gap));
        if (_activeTab == 1)
        {
            DrawLeaderboardBody(canvas, player, view, contentR, s);
            return;
        }

        bool funding = view.Tier < MaxTier && view.Due == 0;
        var tierSectionR = new UiRect(contentR.X, contentR.Y, contentR.Width, (MeitouServerPlate.LabelHeight + TierCardHeight) * s);
        DrawTierSection(canvas, view, tierSectionR, s);

        float statusY = tierSectionR.Y + tierSectionR.Height + gap;
        var statusR = new UiRect(contentR.X, statusY, contentR.Width, StatusBarHeight * s);
        var actor = funding ? hub.SelectedCarrier() : null;
        DrawStatusStrip(canvas, player, view, actor, funding, statusR, s);

        float listY = statusR.Y + statusR.Height + gap;
        var listR = new UiRect(contentR.X, listY, contentR.Width, MathF.Max(120f * s, contentR.Y + contentR.Height - listY));
        if (funding) DrawFundingSection(canvas, player, hub, view, actor, listR, s);
        else DrawMilestonesSection(canvas, view, listR, s);
    }

    /// <summary>
    /// Switches between contributions and the leaderboard, and opens the arena when available.
    /// </summary>
    void DrawTabBar(KitCanvas canvas, PlayerInterface player, ProgressionView view, UiRect r, float s)
    {
        float gap = 8f * s;
        float tabW = view.Arena == null ? (r.Width - gap) * 0.5f : (r.Width - 2 * gap) / 3;
        var arena = new UiRect(r.X + 2 * (tabW + gap), r.Y, tabW, r.Height);
        if (view.Arena != null && canvas.ForgedButton(KitMotion.Id(0x8FE9u), arena, Loc.Tr("Arena"), fontSize: 12f))
            player.ArenaWindow.Open();

        var leftR = new UiRect(r.X, r.Y, tabW, r.Height);
        var rightR = new UiRect(r.X + tabW + gap, r.Y, tabW, r.Height);

        if (canvas.ForgedButton(IdTabContribute, leftR, Loc.Tr("Hub contributions"), selected: _activeTab == 0, fontSize: 12f))
            _activeTab = 0;
        if (canvas.ForgedButton(IdTabLeaderboard, rightR, Loc.Tr("Contributing clans {1}", view.Contributors), selected: _activeTab == 1, fontSize: 12f))
            _activeTab = 1;
    }

    #endregion

    #region Tier stepper & rewards

    /// <summary>
    /// Draws the Tiers header with contributing-clan summary, the 5-tier interactive stepper, and the reward strip for the previewed tier.
    /// </summary>
    void DrawTierSection(KitCanvas canvas, ProgressionView view, UiRect area, float s)
    {
        float labelH = MeitouServerPlate.LabelHeight * s;
        var cardR = MeitouServerPlate.DrawLabel(canvas, Loc.Tr("Tiers"), area, s);

        string meta = view.Tier + "/" + MaxTier + "   ·   " + Loc.Tr("Contributing clans {1}", view.Contributors);
        canvas.DrawRightText(meta, new UiRect(area.X, area.Y, area.Width - 2f * s, labelH), 11f * s, canvas.Tokens.GreyedBright);

        canvas.Well(cardR, canvas.Tokens.RadiusInner);

        float pad = WellPad * s;
        float innerX = cardR.X + pad;
        float innerW = cardR.Width - pad * 2f;
        float stepperH = 44f * s;
        DrawTierStepper(canvas, view, new UiRect(innerX, cardR.Y + pad, innerW, stepperH), s);

        float rewardY = cardR.Y + pad + stepperH + 8f * s;
        float rewardH = MathF.Max(26f * s, cardR.Y + cardR.Height - pad - rewardY);
        DrawRewardStrip(canvas, view, new UiRect(innerX, rewardY, innerW, rewardH), s);
    }

    /// <summary>
    /// Draws the 5 clickable tier nodes connected by horizontal progress segments.
    /// </summary>
    void DrawTierStepper(KitCanvas canvas, ProgressionView view, UiRect r, float s)
    {
        int activeTier = Math.Min(MaxTier, view.Tier + 1);
        float gap = 14f * s;
        float nodeW = (r.Width - gap * (MaxTier - 1)) / MaxTier;
        float midY = r.Y + r.Height * 0.5f;

        // Connecting track segments between nodes.
        for (int i = 0; i < MaxTier - 1; i++)
        {
            float segX = r.X + (i + 1) * nodeW + i * gap;
            bool done = i + 1 < view.Tier;
            var segCol = done ? canvas.Tokens.Good with { W = 0.70f } : canvas.Tokens.WellBorder;
            canvas.Renderer.Rect(new UiRect(segX, midY - 1.5f * s, gap, 3f * s), segCol, 1f * s);
        }

        for (int tier = 1; tier <= MaxTier; tier++)
        {
            var nodeR = new UiRect(r.X + (tier - 1) * (nodeW + gap), r.Y, nodeW, r.Height);
            bool completed = tier <= view.Tier;
            bool isTarget = view.Tier < MaxTier && tier == activeTier;
            bool selected = tier == _previewTier;

            var (hovered, _, clicked, _, _) = canvas.Input.Interact(KitMotion.Id(TierScope, tier), nodeR, focusable: true);
            if (clicked) _previewTier = tier;

            DrawTierNode(canvas, nodeR, tier, completed, isTarget, selected, hovered, s);
        }
    }

    /// <summary>
    /// Draws a single tier node pill using background fill, rim and text brightness.
    /// </summary>
    static void DrawTierNode(KitCanvas canvas, UiRect r, int tier, bool completed, bool isTarget, bool selected, bool hovered, float s)
    {
        var t = canvas.Tokens;
        Vector4 fill = completed
            ? new Vector4(0.13f, 0.22f, 0.14f, selected || hovered ? 0.92f : 0.78f)
            : isTarget
                ? new Vector4(0.24f, 0.19f, 0.13f, selected || hovered ? 0.94f : 0.82f)
                : selected || hovered
                    ? new Vector4(0.18f, 0.15f, 0.12f, 0.82f)
                    : new Vector4(0.11f, 0.09f, 0.08f, 0.68f);

        Vector4 rim = selected
            ? (completed ? t.Good : t.BrassLight) with { W = 0.92f }
            : completed
                ? t.Good with { W = hovered ? 0.80f : 0.55f }
                : isTarget
                    ? t.BrassLight with { W = hovered ? 0.80f : 0.55f }
                    : hovered ? t.PlateRim with { W = 0.55f } : t.WellBorder;

        canvas.Renderer.Rect(r, fill, t.RadiusButton * s, rim, selected ? 1.6f : 1f);

        string label = completed ? "✓  " + Loc.Tr("Tier {1}", tier) : Loc.Tr("Tier {1}", tier);
        Vector4 textCol = completed ? t.Good : isTarget || selected ? t.PaperLight : t.GreyedBright;
        canvas.DrawCenteredText(label, r, 12f * s, textCol, 0.4f * s, uppercase: true);
    }

    /// <summary>
    /// Draws the reward summary strip for <see cref="_previewTier"/>: guards, homes, merchants and vendor Cats bonus.
    /// </summary>
    void DrawRewardStrip(KitCanvas canvas, ProgressionView view, UiRect r, float s)
    {
        int tier = Math.Clamp(_previewTier, 1, MaxTier);
        bool unlocked = tier <= view.Tier;
        var t = canvas.Tokens;

        var bg = unlocked ? new Vector4(0.11f, 0.17f, 0.12f, 0.55f) : new Vector4(0.10f, 0.08f, 0.07f, 0.65f);
        var rim = unlocked ? t.Good with { W = 0.35f } : t.WellBorder;
        canvas.Renderer.Rect(r, bg, t.RadiusButton * s, rim, 1f);

        float pad = 12f * s;
        string bonus = Loc.Tr("+{1} Cats per vendor", HubWindow.Number(ProgressionView.VendorBonus(tier)));
        float bonusPx = 11.5f * s;
        float bonusW = canvas.Renderer.MeasureText(bonus, bonusPx);
        canvas.DrawRightText(bonus, new UiRect(r.X, r.Y, r.Width - pad, r.Height), bonusPx, t.BrassLight);

        float leftMaxW = MathF.Max(60f, r.Width - bonusW - pad * 3f);
        float infoPx = 12f * s;
        string benefits = canvas.Renderer.FitText(HubWindow.Benefits(tier), leftMaxW, infoPx);
        float textY = r.Y + (r.Height - canvas.Renderer.LineHeight(infoPx)) * 0.5f;
        canvas.Renderer.DrawText(benefits, r.X + pad, textY, infoPx, unlocked ? t.Good : t.PaperLight);
    }

    #endregion

    #region Carrier & status strip

    /// <summary>
    /// Draws the middle status bar: active carrier &amp; clan treasury when funding, or construction deadline / completion banner otherwise.
    /// </summary>
    static void DrawStatusStrip(KitCanvas canvas, PlayerInterface player, ProgressionView view, CharacterSnapshot? actor, bool funding, UiRect r,
        float s)
    {
        var t = canvas.Tokens;
        if (!funding)
        {
            bool done = view.Due == 0;
            var fill = done ? new Vector4(0.13f, 0.22f, 0.14f, 0.80f) : new Vector4(0.22f, 0.18f, 0.12f, 0.80f);
            var rim = done ? t.Good with { W = 0.55f } : t.BrassLight with { W = 0.55f };
            canvas.Renderer.Rect(r, fill, t.RadiusInner * s, rim, 1.2f);

            string status = view.Due > 0 ? Loc.Tr("Construction ends {1}", TitlesWindow.Deadline(view.Due)) : Loc.Tr("Completed");
            canvas.DrawCenteredText(status, r, 13f * s, done ? t.Good : t.PaperLight, 0.4f * s);
            return;
        }

        canvas.Well(r, t.RadiusInner);

        float pad = 12f * s;
        string moneyText = "c. " + HubWindow.Number(player.Viewer.Money);
        float moneyPx = 12.5f * s;
        float moneyW = canvas.Renderer.MeasureText(moneyText, moneyPx);
        canvas.DrawRightText(moneyText, new UiRect(r.X, r.Y, r.Width - pad, r.Height), moneyPx, t.BrassLight);

        float dotSz = 7f * s;
        var dotCol = actor is not null ? t.Good : t.BrassLight with { W = 0.85f };
        canvas.Renderer.Rect(new UiRect(r.X + pad, r.Y + (r.Height - dotSz) * 0.5f, dotSz, dotSz), dotCol, dotSz * 0.5f);

        float textX = r.X + pad + dotSz + 8f * s;
        float textMaxW = MathF.Max(60f, r.X + r.Width - pad - moneyW - 14f * s - textX);
        float textPx = 12f * s;
        string carrierText = actor is not null
            ? actor.Name
            : Loc.Tr("Select a carrier in The Hub. Only leaders can spend clan funds.");
        string fitted = canvas.Renderer.FitText(carrierText, textMaxW, textPx);
        float textY = r.Y + (r.Height - canvas.Renderer.LineHeight(textPx)) * 0.5f;
        canvas.Renderer.DrawText(fitted, textX, textY, textPx, actor is not null ? t.PaperLight : t.GreyedBright);
    }

    #endregion

    #region Funding list

    /// <summary>
    /// Draws the scrollable list of required resources for the active Hub tier, each with its icon, progress bar and quick donation buttons.
    /// </summary>
    static void DrawFundingSection(KitCanvas canvas, PlayerInterface player, HubWindow hub, ProgressionView view, CharacterSnapshot? actor,
        UiRect area, float s)
    {
        float labelH = MeitouServerPlate.LabelHeight * s;
        var wellR = MeitouServerPlate.DrawLabel(canvas, Loc.Tr("Choose a donation amount"), area, s);

        int fundedCount = 0;
        for (int i = 0; i < view.Costs.Count; i++)
            if (view.Costs[i].Paid >= view.Costs[i].Target) fundedCount++;

        string summary = fundedCount + " / " + view.Costs.Count + " " + Loc.Tr("Completed");
        canvas.DrawRightText(summary, new UiRect(area.X, area.Y, area.Width - 2f * s, labelH), 11f * s,
            fundedCount == view.Costs.Count && view.Costs.Count > 0 ? canvas.Tokens.Good : canvas.Tokens.GreyedBright);

        canvas.Well(wellR, canvas.Tokens.RadiusInner);

        float pad = WellPad * s;
        float rowH = RowHeight * s;
        float gap = RowGap * s;
        float innerH = MathF.Max(0f, wellR.Height - pad * 2f);
        float contentH = view.Costs.Count > 0 ? view.Costs.Count * (rowH + gap) - gap : 0f;
        float scroll = canvas.Input.Scroll(IdCostScroll, wellR, contentH, stepPx: rowH + gap, viewHeight: innerH, barPadY: 4f * s, barHitW: 12f * s);
        float barSpace = contentH > innerH + 1f ? 12f * s : 0f;
        float rowW = wellR.Width - pad * 2f - barSpace;

        bool canSpendCats = hub.CanSpendCats();
        canvas.Renderer.PushClip(new UiRect(wellR.X + 2f, wellR.Y + 2f, wellR.Width - 4f, wellR.Height - 4f));

        for (int i = 0; i < view.Costs.Count; i++)
        {
            float y = wellR.Y + pad + i * (rowH + gap) - scroll;
            if (y + rowH < wellR.Y || y > wellR.Y + wellR.Height) continue;

            DrawCostRow(canvas, player, hub, view, view.Costs[i], i, actor, canSpendCats, new UiRect(wellR.X + pad, y, rowW, rowH), s);
        }

        canvas.Renderer.PopClip();
        if (contentH > innerH + 1f)
            canvas.Scrollbar(IdCostScroll, wellR, contentH, innerH, insetRight: 3f, padY: 4f);
    }

    /// <summary>
    /// Draws one resource contribution card: icon, name, paid/target progress meter, and up to four quick donation buttons.
    /// </summary>
    static void DrawCostRow(KitCanvas canvas, PlayerInterface player, HubWindow hub, ProgressionView view, ProjectCost cost, int index,
        CharacterSnapshot? actor, bool canSpendCats, UiRect r, float s)
    {
        var t = canvas.Tokens;
        bool done = cost.Paid >= cost.Target;
        bool hovered = r.Contains(canvas.Input.Pointer.X, canvas.Input.Pointer.Y);

        Vector4 fill = done
            ? new Vector4(0.11f, 0.17f, 0.12f, hovered ? 0.80f : 0.68f)
            : hovered
                ? new Vector4(0.17f, 0.14f, 0.12f, 0.82f)
                : new Vector4(0.12f, 0.10f, 0.09f, 0.70f);
        Vector4 rim = done
            ? t.Good with { W = 0.45f }
            : hovered ? t.BrassLight with { W = 0.42f } : t.WellBorder;

        canvas.Renderer.Rect(r, fill, t.RadiusButton * s, rim, 1f);

        float padX = 10f * s;
        float iconSz = 38f * s;
        var iconR = new UiRect(r.X + padX, r.Y + (r.Height - iconSz) * 0.5f, iconSz, iconSz);
        DrawResourceIcon(canvas, player, cost.Id, cost.Name, iconR, s);

        // Right-aligned donation buttons (or Completed pill).
        float buttonsWidth = 258f * s;
        var actionR = new UiRect(r.X + r.Width - padX - buttonsWidth, r.Y, buttonsWidth, r.Height);
        DrawCostActions(canvas, player, hub, view, cost, index, actor, canSpendCats, done, actionR, s);

        // Middle column: resource name, balance readout, and progress bar.
        float midX = iconR.X + iconR.Width + 10f * s;
        float midW = MathF.Max(80f, actionR.X - midX - 12f * s);
        DrawCostProgress(canvas, cost, done, new UiRect(midX, r.Y, midW, r.Height), s);
    }

    /// <summary>
    /// Draws a framed item icon for FCS materials or a warm brass Cats emblem for <c>"cats"</c>.
    /// </summary>
    static void DrawResourceIcon(KitCanvas canvas, PlayerInterface player, string resourceId, string fallbackName, UiRect iconR, float s)
    {
        var t = canvas.Tokens;
        canvas.Renderer.Rect(iconR, new Vector4(0.08f, 0.07f, 0.06f, 0.85f), 4f * s, t.PlateRim with { W = 0.30f }, 1f);

        if (resourceId == "cats")
        {
            float coinPad = 4f * s;
            var coinR = new UiRect(iconR.X + coinPad, iconR.Y + coinPad, iconR.Width - coinPad * 2f, iconR.Height - coinPad * 2f);
            canvas.Renderer.Rect(coinR, t.Brass with { W = 0.30f }, coinR.Width * 0.5f, t.BrassLight with { W = 0.80f }, 1.2f * s);
            canvas.DrawCenteredText("c.", coinR, MathF.Min(12f * s, iconR.Height * 0.42f), t.BrassLight);
            return;
        }

        var inner = new UiRect(iconR.X + 3f * s, iconR.Y + 3f * s, iconR.Width - 6f * s, iconR.Height - 6f * s);
        if (MeitouPanelHelpers.TryDrawItemIcon(canvas, player, resourceId, inner, radius: 2f)) return;

        string name = HubWindow.ResourceName(resourceId, fallbackName);
        string fallback = name.Length > 0 ? name[..1].ToUpperInvariant() : "?";
        canvas.DrawCenteredText(fallback, iconR, MathF.Min(14f * s, iconR.Height * 0.45f), t.BrassLight);
    }

    /// <summary>
    /// Draws the resource's title, paid/target numbers and rounded progress meter.
    /// </summary>
    static void DrawCostProgress(KitCanvas canvas, ProjectCost cost, bool done, UiRect r, float s)
    {
        var t = canvas.Tokens;
        float topY = r.Y + 11f * s;
        float frac = cost.Target > 0 ? Math.Clamp((float)cost.Paid / cost.Target, 0f, 1f) : 1f;
        int pct = (int)MathF.Floor(frac * 100f);

        string balance = HubWindow.Number(cost.Paid) + " / " + HubWindow.Number(cost.Target) + (done ? "  ✓" : $"  ({pct}%)");
        float balPx = 11.5f * s;
        float balW = canvas.Renderer.MeasureText(balance, balPx);
        float balY = topY + (canvas.Renderer.LineHeight(13f * s) - canvas.Renderer.LineHeight(balPx)) * 0.5f;
        canvas.Renderer.DrawText(balance, r.X + r.Width - balW, balY, balPx, done ? t.Good : t.GreyedBright);

        float namePx = 13f * s;
        float nameMaxW = MathF.Max(40f, r.Width - balW - 10f * s);
        string name = canvas.Renderer.FitText(HubWindow.Resource(cost), nameMaxW, namePx);
        canvas.Renderer.DrawText(name, r.X, topY, namePx, done ? t.Good : t.PaperLight);

        float barH = 8f * s;
        var barR = new UiRect(r.X, r.Y + r.Height - 13f * s - barH, r.Width, barH);
        canvas.Renderer.Rect(barR, new Vector4(0.07f, 0.06f, 0.05f, 0.90f), barH * 0.5f, t.WellBorder, 1f);
        if (frac > 0.001f)
        {
            float fillW = MathF.Max(barH, barR.Width * frac);
            var barCol = done ? t.Good : t.BrassLight;
            canvas.Renderer.Rect(new UiRect(barR.X, barR.Y, MathF.Min(barR.Width, fillW), barH), barCol, barH * 0.5f);
        }
    }

    /// <summary>
    /// Draws the quick donation buttons for a resource row, or a Completed badge once its target is met.
    /// </summary>
    static void DrawCostActions(KitCanvas canvas, PlayerInterface player, HubWindow hub, ProgressionView view, ProjectCost cost, int rowIndex,
        CharacterSnapshot? actor, bool canSpendCats, bool done, UiRect r, float s)
    {
        if (done)
        {
            canvas.DrawRightText("✓  " + Loc.Tr("Completed"), r, 12f * s, canvas.Tokens.Good);
            return;
        }

        bool cats = cost.Id == "cats";
        bool enabled = actor is not null && (!cats || canSpendCats);
        Span<int> choices = stackalloc int[HubWindow.Choices];
        int count = HubWindow.FillChoices(cost, player.Viewer.Money, enabled, choices);
        if (count == 0) return;

        float gap = 5f * s;
        float btnH = 28f * s;
        float btnW = (r.Width - gap * (HubWindow.Choices - 1)) / HubWindow.Choices;
        float btnY = r.Y + (r.Height - btnH) * 0.5f;
        float startX = r.X + r.Width - count * btnW - (count - 1) * gap;
        string? tip = enabled ? null : Loc.Tr("Select a carrier in The Hub. Only leaders can spend clan funds.");

        for (int i = 0; i < count; i++)
        {
            int amount = choices[i];
            bool isMax = i == count - 1;
            var btnR = new UiRect(startX + i * (btnW + gap), btnY, btnW, btnH);
            ulong id = KitMotion.Id(GiveScope, rowIndex, i);
            string label = CompactAmount(amount);

            bool clicked = isMax && enabled
                ? canvas.PaperButton(id, btnR, label, fontSize: 11f, uppercase: false, tooltip: tip)
                : canvas.ForgedButton(id, btnR, label, fontSize: 11f, uppercase: false, disabled: !enabled, tooltip: tip);

            if (clicked && actor is not null)
                hub.ConfirmGive(cost, amount, actor, view.Tier);
        }
    }

    /// <summary>
    /// Formats a donation button caption compactly so large Cats sums fit cleanly inside quick buttons.
    /// </summary>
    static string CompactAmount(int amount) => amount switch
    {
        >= 1_000_000 when amount % 1_000_000 == 0 => string.Format(CultureInfo.InvariantCulture, "{0}M", amount / 1_000_000),
        >= 1_000_000 when amount % 100_000 == 0 => string.Format(CultureInfo.InvariantCulture, "{0:0.0}M", amount / 1_000_000d),
        >= 10_000 when amount % 1_000 == 0 => string.Format(CultureInfo.InvariantCulture, "{0}k", amount / 1_000),
        _ => HubWindow.Number(amount),
    };

    #endregion

    #region Milestones list

    /// <summary>
    /// Draws all five Hub restoration milestones while construction is underway or after full restoration.
    /// </summary>
    static void DrawMilestonesSection(KitCanvas canvas, ProgressionView view, UiRect area, float s)
    {
        var wellR = MeitouServerPlate.DrawLabel(canvas, Loc.Tr("Hub contributions"), area, s);
        canvas.Well(wellR, canvas.Tokens.RadiusInner);

        float pad = WellPad * s;
        float gap = RowGap * s;
        float rowW = wellR.Width - pad * 2f;
        float rowH = MathF.Min(56f * s, (wellR.Height - pad * 2f - gap * (MaxTier - 1)) / MaxTier);

        for (int tier = 1; tier <= MaxTier; tier++)
        {
            var rowR = new UiRect(wellR.X + pad, wellR.Y + pad + (tier - 1) * (rowH + gap), rowW, rowH);
            DrawMilestoneRow(canvas, view, tier, rowR, s);
        }
    }

    /// <summary>
    /// Draws one tier's milestone card with its cumulative benefits, vendor bonus, and completion state.
    /// </summary>
    static void DrawMilestoneRow(KitCanvas canvas, ProgressionView view, int tier, UiRect r, float s)
    {
        var t = canvas.Tokens;
        bool done = tier <= view.Tier;
        bool building = !done && view.Due > 0 && tier == view.Tier + 1;

        Vector4 fill = done
            ? new Vector4(0.11f, 0.18f, 0.12f, 0.72f)
            : building
                ? new Vector4(0.22f, 0.18f, 0.12f, 0.76f)
                : new Vector4(0.11f, 0.09f, 0.08f, 0.55f);
        Vector4 rim = done
            ? t.Good with { W = 0.50f }
            : building ? t.BrassLight with { W = 0.65f } : t.WellBorder;

        canvas.Renderer.Rect(r, fill, t.RadiusButton * s, rim, 1f);

        float padX = 12f * s;
        string badge = done
            ? "✓  " + Loc.Tr("Completed")
            : building
                ? Loc.Tr("Construction ends {1}", TitlesWindow.Deadline(view.Due))
                : Loc.Tr("Tier {1}", tier);
        float badgePx = 11.5f * s;
        float badgeW = canvas.Renderer.MeasureText(badge, badgePx);
        canvas.DrawRightText(badge, new UiRect(r.X, r.Y, r.Width - padX, r.Height), badgePx,
            done ? t.Good : building ? t.BrassLight : t.GreyedBright);

        float textMaxW = MathF.Max(80f, r.Width - padX * 3f - badgeW);
        float topPx = 12.5f * s;
        float subPx = 11f * s;
        float topY = r.Y + 9f * s;
        float subY = topY + canvas.Renderer.LineHeight(topPx) + 3f * s;

        string mainText = canvas.Renderer.FitText(HubWindow.Benefits(tier), textMaxW, topPx);
        string subText = canvas.Renderer.FitText(Loc.Tr("+{1} Cats per vendor", HubWindow.Number(ProgressionView.VendorBonus(tier))), textMaxW, subPx);
        canvas.Renderer.DrawText(mainText, r.X + padX, topY, topPx, done ? t.PaperLight : building ? t.PaperLight : t.GreyedBright);
        canvas.Renderer.DrawText(subText, r.X + padX, subY, subPx, done || building ? t.BrassLight : t.GreyedBright with { W = 0.75f });
    }

    #endregion

    #region Contributor leaderboard

    /// <summary>
    /// Draws the per-resource contributor leaderboard: selectable resource list on the left and ranked clan table on the right.
    /// </summary>
    void DrawLeaderboardBody(KitCanvas canvas, PlayerInterface player, ProgressionView view, UiRect area, float s)
    {
        var boards = view.Leaderboard;
        if (boards.Count == 0)
        {
            canvas.Well(area, canvas.Tokens.RadiusInner);
            canvas.DrawCenteredText(Loc.Tr("None"), area, 13f * s, canvas.Tokens.GreyedBright);
            return;
        }

        if ((uint)_selectedResource >= (uint)boards.Count) _selectedResource = 0;

        float colGap = 12f * s;
        float leftW = 242f * s;
        var leftR = new UiRect(area.X, area.Y, leftW, area.Height);
        var rightR = new UiRect(area.X + leftW + colGap, area.Y, MathF.Max(160f * s, area.Width - leftW - colGap), area.Height);

        DrawLeaderboardResourceList(canvas, player, boards, leftR, s);
        DrawLeaderboardTable(canvas, player, boards[_selectedResource], rightR, s);
    }

    /// <summary>
    /// Draws the left-side selectable resource list with icons and cumulative donated totals.
    /// </summary>
    void DrawLeaderboardResourceList(KitCanvas canvas, PlayerInterface player, IReadOnlyList<ResourceLeaderboard> boards, UiRect area, float s)
    {
        canvas.Well(area, canvas.Tokens.RadiusInner);

        float pad = 8f * s;
        float rowH = 44f * s;
        float gap = 5f * s;
        float innerH = MathF.Max(0f, area.Height - pad * 2f);
        float contentH = boards.Count * (rowH + gap) - gap;
        float scroll = canvas.Input.Scroll(IdBoardResScroll, area, contentH, stepPx: rowH + gap, viewHeight: innerH, barPadY: 4f * s, barHitW: 10f * s);
        float barSpace = contentH > innerH + 1f ? 10f * s : 0f;
        float rowW = area.Width - pad * 2f - barSpace;

        canvas.Renderer.PushClip(new UiRect(area.X + 2f, area.Y + 2f, area.Width - 4f, area.Height - 4f));
        for (int i = 0; i < boards.Count; i++)
        {
            float y = area.Y + pad + i * (rowH + gap) - scroll;
            if (y + rowH < area.Y || y > area.Y + area.Height) continue;

            var board = boards[i];
            var rowR = new UiRect(area.X + pad, y, rowW, rowH);
            bool selected = i == _selectedResource;
            var (hovered, _, clicked, _, _) = canvas.Input.Interact(KitMotion.Id(BoardResScope, i), rowR, focusable: true);
            if (clicked) _selectedResource = i;

            DrawLeaderboardResourceRow(canvas, player, board, rowR, selected, hovered, s);
        }

        canvas.Renderer.PopClip();
        if (contentH > innerH + 1f)
            canvas.Scrollbar(IdBoardResScroll, area, contentH, innerH, insetRight: 2f, padY: 4f);
    }

    /// <summary>
    /// Draws one selectable resource row using background fill, rim and text brightness (no left accent bar).
    /// </summary>
    static void DrawLeaderboardResourceRow(KitCanvas canvas, PlayerInterface player, ResourceLeaderboard board, UiRect r, bool selected,
        bool hovered, float s)
    {
        var t = canvas.Tokens;
        Vector4 fill = selected
            ? new Vector4(0.24f, 0.20f, 0.14f, hovered ? 0.94f : 0.84f)
            : hovered
                ? new Vector4(0.18f, 0.15f, 0.12f, 0.80f)
                : new Vector4(0.12f, 0.10f, 0.09f, 0.65f);
        Vector4 rim = selected ? t.BrassLight with { W = 0.82f } : hovered ? t.PlateRim with { W = 0.55f } : t.WellBorder;
        canvas.Renderer.Rect(r, fill, t.RadiusButton * s, rim, selected ? 1.5f : 1f);

        float padX = 8f * s;
        float iconSz = 28f * s;
        var iconR = new UiRect(r.X + padX, r.Y + (r.Height - iconSz) * 0.5f, iconSz, iconSz);
        DrawResourceIcon(canvas, player, board.Id, board.Name, iconR, s);

        long total = SumAmounts(board.Ranks);
        float textX = iconR.X + iconR.Width + 8f * s;
        float textW = MathF.Max(40f, r.X + r.Width - padX - textX);
        float namePx = 12f * s;
        float subPx = 10.5f * s;
        string name = canvas.Renderer.FitText(HubWindow.ResourceName(board.Id, board.Name), textW, namePx);
        string sub = total > 0 ? HubWindow.Number(total) : Loc.Tr("None");

        float topY = r.Y + 6f * s;
        canvas.Renderer.DrawText(name, textX, topY, namePx, selected ? t.PaperLight : t.Main);
        canvas.Renderer.DrawText(sub, textX, topY + canvas.Renderer.LineHeight(namePx) + 2f * s, subPx,
            total > 0 ? t.BrassLight : t.GreyedBright);
    }

    /// <summary>
    /// Draws the right-side ranked clan contribution table for the selected <paramref name="board"/>.
    /// </summary>
    static void DrawLeaderboardTable(KitCanvas canvas, PlayerInterface player, ResourceLeaderboard board, UiRect area, float s)
    {
        var t = canvas.Tokens;
        canvas.Well(area, t.RadiusInner);

        float pad = WellPad * s;
        float headerH = 42f * s;
        var headR = new UiRect(area.X + pad, area.Y + pad, area.Width - pad * 2f, headerH);
        long total = SumAmounts(board.Ranks);

        float iconSz = 30f * s;
        var iconR = new UiRect(headR.X, headR.Y + (headR.Height - iconSz) * 0.5f, iconSz, iconSz);
        DrawResourceIcon(canvas, player, board.Id, board.Name, iconR, s);

        string totalText = Loc.Tr("Total") + ": " + HubWindow.Number(total);
        float totPx = 12f * s;
        float totW = canvas.Renderer.MeasureText(totalText, totPx);
        canvas.DrawRightText(totalText, headR, totPx, t.BrassLight);

        float titleX = iconR.X + iconR.Width + 10f * s;
        float titlePx = 14f * s;
        string title = canvas.Renderer.FitText(HubWindow.ResourceName(board.Id, board.Name), MathF.Max(60f, headR.Width - iconSz - totW - 24f * s),
            titlePx);
        canvas.Renderer.DrawText(title, titleX, headR.Y + (headR.Height - canvas.Renderer.LineHeight(titlePx)) * 0.5f, titlePx, t.PaperLight);

        float ruleY = headR.Y + headR.Height + 6f * s;
        canvas.Rule(area.X + pad, ruleY, area.Width - pad * 2f, soft: true);

        // Column header strip.
        float colY = ruleY + 6f * s;
        float colH = 22f * s;
        float tableW = area.Width - pad * 2f;
        DrawLeaderboardColumnHeaders(canvas, new UiRect(area.X + pad, colY, tableW, colH), s);

        var rowsR = new UiRect(area.X + pad, colY + colH + 4f * s, tableW, MathF.Max(40f, area.Y + area.Height - pad - (colY + colH + 4f * s)));
        if (board.Ranks.Count == 0)
        {
            canvas.DrawCenteredText(Loc.Tr("None"), rowsR, 12.5f * s, t.GreyedBright);
            return;
        }

        float rowH = 34f * s;
        float gap = 4f * s;
        float contentH = board.Ranks.Count * (rowH + gap) - gap;
        float scroll = canvas.Input.Scroll(IdBoardRankScroll, rowsR, contentH, stepPx: rowH + gap, viewHeight: rowsR.Height, barPadY: 2f * s, barHitW: 10f * s);
        float barSpace = contentH > rowsR.Height + 1f ? 10f * s : 0f;
        float rowW = rowsR.Width - barSpace;
        string? ownClan = player.Viewer.FactionName;

        canvas.Renderer.PushClip(rowsR);
        for (int i = 0; i < board.Ranks.Count; i++)
        {
            float y = rowsR.Y + i * (rowH + gap) - scroll;
            if (y + rowH < rowsR.Y || y > rowsR.Y + rowsR.Height) continue;

            DrawLeaderboardRankRow(canvas, board.Ranks[i], i + 1, total, ownClan, new UiRect(rowsR.X, y, rowW, rowH), s);
        }

        canvas.Renderer.PopClip();
        if (contentH > rowsR.Height + 1f)
            canvas.Scrollbar(IdBoardRankScroll, rowsR, contentH, rowsR.Height, insetRight: 1f, padY: 2f);
    }

    /// <summary>
    /// Draws the column captions (<c>#</c>, <c>Clan</c>, <c>Total</c>, <c>Share</c>) above the ranked clan rows.
    /// </summary>
    static void DrawLeaderboardColumnHeaders(KitCanvas canvas, UiRect r, float s)
    {
        float px = 10.5f * s;
        float ty = r.Y + (r.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        var col = canvas.Tokens.BrassLight;
        float rankW = 36f * s;
        float shareW = 64f * s;
        float totalW = 112f * s;

        canvas.Renderer.DrawText("#", r.X + 8f * s, ty, px, col, 0.5f * s, uppercase: true);
        canvas.Renderer.DrawText(Loc.Tr("Clan"), r.X + rankW + 8f * s, ty, px, col, 0.5f * s, uppercase: true);
        canvas.DrawRightText(Loc.Tr("Total"), new UiRect(r.X + r.Width - shareW - totalW - 8f * s, r.Y, totalW, r.Height), px, col, 0.5f * s,
            uppercase: true);
        canvas.DrawRightText(Loc.Tr("Share"), new UiRect(r.X + r.Width - shareW - 8f * s, r.Y, shareW, r.Height), px, col, 0.5f * s,
            uppercase: true);
    }

    /// <summary>
    /// Draws one ranked clan row in the contributor leaderboard table.
    /// </summary>
    static void DrawLeaderboardRankRow(KitCanvas canvas, ContributorRank entry, int rank, long total, string? ownClan, UiRect r, float s)
    {
        var t = canvas.Tokens;
        bool isOwn = !string.IsNullOrEmpty(ownClan) && string.Equals(entry.Clan, ownClan, StringComparison.OrdinalIgnoreCase);
        bool hovered = r.Contains(canvas.Input.Pointer.X, canvas.Input.Pointer.Y);

        Vector4 fill = isOwn
            ? new Vector4(0.22f, 0.19f, 0.13f, hovered ? 0.88f : 0.78f)
            : hovered
                ? new Vector4(0.17f, 0.14f, 0.12f, 0.78f)
                : rank % 2 == 1
                    ? new Vector4(0.12f, 0.10f, 0.09f, 0.64f)
                    : new Vector4(0.10f, 0.08f, 0.07f, 0.52f);
        Vector4 rim = isOwn ? t.BrassLight with { W = 0.55f } : t.WellBorder;
        canvas.Renderer.Rect(r, fill, t.RadiusButton * s, rim, 1f);

        float rankW = 36f * s;
        float shareW = 64f * s;
        float totalW = 112f * s;
        float px = 12f * s;
        float ty = r.Y + (r.Height - canvas.Renderer.LineHeight(px)) * 0.5f;

        Vector4 rankCol = rank switch
        {
            1 => t.BrassLight,
            2 => t.PaperLight,
            3 => new Vector4(0.82f, 0.58f, 0.36f, 1f),
            _ => t.GreyedBright,
        };
        canvas.Renderer.DrawText("#" + rank, r.X + 8f * s, ty, px, rankCol);

        float clanX = r.X + rankW + 8f * s;
        float clanMaxW = MathF.Max(40f, r.X + r.Width - shareW - totalW - 20f * s - clanX);
        string clan = canvas.Renderer.FitText(entry.Clan, clanMaxW, px);
        canvas.Renderer.DrawText(clan, clanX, ty, px, isOwn || rank == 1 ? t.PaperLight : t.Main);

        string amountText = HubWindow.Number(entry.Amount);
        canvas.DrawRightText(amountText, new UiRect(r.X + r.Width - shareW - totalW - 8f * s, r.Y, totalW, r.Height), px,
            rank == 1 ? t.BrassLight : t.Main);

        float pct = total > 0 ? entry.Amount * 100f / total : 0f;
        string shareText = string.Format(CultureInfo.InvariantCulture, "{0:0.0}%", pct);
        canvas.DrawRightText(shareText, new UiRect(r.X + r.Width - shareW - 8f * s, r.Y, shareW, r.Height), 11f * s,
            rank == 1 ? t.BrassLight : t.GreyedBright);
    }

    /// <summary>
    /// Sums all ranked donations for one resource.
    /// </summary>
    static long SumAmounts(IReadOnlyList<ContributorRank> ranks)
    {
        long sum = 0;
        for (int i = 0; i < ranks.Count; i++) sum += ranks[i].Amount;
        return sum;
    }

    #endregion
}
