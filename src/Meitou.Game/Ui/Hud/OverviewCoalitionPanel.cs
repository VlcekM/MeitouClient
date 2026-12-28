using System.Globalization;
using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Meitou UI Coalition, N-to-N War Room, and Declare War confirmation modal inside the Overview Faction tab (<see cref="OverviewFactionTab"/>).
/// Styled strictly with Meitou <see cref="UiTokens"/> (warm plate fills, brass rims, bright bone text, never left-edge vertical accent bars).
/// </summary>
internal sealed class OverviewCoalitionPanel
{
    #region Fields & Constants

    /// <summary>
    /// Warm gold colour for coalition accents (<c>#d4a65a</c>).
    /// </summary>
    static readonly Vector4 CoalitionGold = UiTokens.Hex(0xD4A65A, 1f);

    /// <summary>
    /// Draft name typed when forming a new coalition.
    /// </summary>
    string _newCoalitionName = "";

    /// <summary>
    /// Target faction index for the open Declare War confirmation modal; -1 when closed.
    /// </summary>
    int _declareWarTarget = -1;

    /// <summary>
    /// Whether the Declare War confirmation modal is currently open.
    /// </summary>
    public bool DeclareWarOpen => _declareWarTarget >= 0;

    /// <summary>
    /// Opens the Declare War confirmation modal for <paramref name="targetFaction"/>, showing all allies joining on both sides by default.
    /// </summary>
    public void OpenDeclareWar(int targetFaction) => _declareWarTarget = targetFaction;

    /// <summary>
    /// Closes the Declare War confirmation modal.
    /// </summary>
    public void CloseDeclareWar() => _declareWarTarget = -1;

    #endregion

    #region Coalition View

    /// <summary>
    /// Draws the Coalition management pane inside <paramref name="r"/> (form, invites, roster, lead transfer, kick, leave, disband).
    /// </summary>
    public void DrawCoalitionPane(KitCanvas canvas, PlayerInterface player, WorldSnapshot snap, UiRect r, float s)
    {
        int own = snap.Viewer.Faction;
        bool leads = ClanSection.LeadsFaction(snap);
        var coal = DiplomacySection.CoalitionOf(snap, own);

        float headH = 18f * s;
        string title = coal is not null ? Loc.Tr("Coalition: {1}", coal.Name) : Loc.Tr("Coalition");
        MeitouPanelHelpers.DrawSectionHeader(canvas, title, new UiRect(r.X, r.Y, r.Width, headH), s);

        var wellR = new UiRect(r.X, r.Y + headH + 5f * s, r.Width, MathF.Max(60f, r.Height - headH - 5f * s));
        MeitouPanelHelpers.DrawWarmWell(canvas, wellR, 4f);

        float pad = 10f * s;
        float x = wellR.X + pad;
        float w = wellR.Width - pad * 2f;
        float y = wellR.Y + pad;

        float bottom = wellR.Y + wellR.Height - pad;
        if (coal is null)
        {
            y = DrawFormCoalitionBlock(canvas, player, leads, x, y, w, s);
        }
        else
        {
            DrawCoalitionSummary(canvas, snap, coal, x, y, w, s);
            y += 22f * s;
            bottom -= 38f * s;
            DrawCoalitionActions(canvas, player, coal.LeadFaction == own, leads, x, bottom + 8f * s, w, s);
        }

        DrawRosters(canvas, player, snap, coal, leads, new UiRect(x, y, w, bottom - y), s);
    }

    /// <summary>
    /// Scrolls invitations or the viewer's roster together with the other coalitions. Only the viewer's roster allows edits.
    /// </summary>
    static void DrawRosters(KitCanvas canvas, PlayerInterface player, WorldSnapshot snap, CoalitionView? mine, bool leads, UiRect list, float s)
    {
        if (list.Height <= 0) return;

        CoalitionInviteView[] invites = mine is null
            ? snap.Viewer.CoalitionInvites.Where(i => i.Expires > snap.Tick).ToArray()
            : [];
        float header = 22f * s;
        float step = 34f * s;
        float height = invites.Length == 0 ? 0 : header + invites.Length * step;
        foreach (var group in snap.Coalitions)
        {
            if (group != mine) height += header;

            height += group.Members.Count * step;
        }

        ulong id = KitMotion.Id(0x7440u, mine?.Id ?? -1);
        float scroll = canvas.Input.Scroll(id, list, height, viewHeight: list.Height, barPadY: 3f * s, barHitW: 12f * s);
        float y = list.Y - scroll;
        float width = list.Width - 12f * s;
        canvas.Renderer.PushClip(list);

        if (mine is not null) DrawRoster(mine);
        if (invites.Length > 0)
        {
            DrawIncomingCoalitionInvites(canvas, player, invites, leads, list.X, y, width, header, step, s);
            y += header + invites.Length * step;
        }

        foreach (var group in snap.Coalitions)
        {
            if (group != mine) DrawRoster(group);
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(id, list, height, list.Height, insetRight: 2f, padY: 3f);

        void DrawRoster(CoalitionView group)
        {
            int own = snap.Viewer.Faction;
            bool manage = leads && group.LeadFaction == own;
            if (group != mine)
            {
                string title = Loc.Tr("Coalition: {1}", group.Name);
                var caption = canvas.Renderer.FitText(title, width, 12f * s);
                canvas.Renderer.DrawText(caption, list.X, y + 2f * s, 12f * s, canvas.Tokens.BrassLight);
                y += header;
            }

            for (int i = 0; i < group.Members.Count; i++)
            {
                var row = new UiRect(list.X, y, width, step - 4f * s);
                if (row.Intersect(list).Height > 0)
                    DrawCoalitionMemberRow(canvas, player, snap, group, group.Members[i], own, manage, i, row, s);

                y += step;
            }
        }
    }

    /// <summary>
    /// Draws the coalition creation input and button when the viewer's faction is not in a coalition.
    /// </summary>
    float DrawFormCoalitionBlock(KitCanvas canvas, PlayerInterface player, bool leads, float x, float y, float w, float s)
    {
        float px = 12f * s;
        string desc = Loc.Tr("Group multiple separate factions temporarily without merging bases, cats, or research, and without permanent alliance treaties. Coalition mates share combat/medic aid, building repairs, Coalition chat (/c), live map pips, Alt+drag pings, Coalition-tier access, boss loot claims, and war call-ins, and can leave freely anytime.");
        var wrapped = WrapLines(canvas, desc, w, px);
        float lh = canvas.Renderer.LineHeight(px) + 2f * s;
        for (int i = 0; i < wrapped.Count; i++)
        {
            canvas.Renderer.DrawText(wrapped[i], x, y, px, canvas.Tokens.GreyedBright);
            y += lh;
        }

        y += 8f * s;
        float fieldH = 26f * s;
        float btnW = 128f * s;
        float gap = 6f * s;
        var boxR = new UiRect(x, y, MathF.Max(60f, w - btnW - gap), fieldH);
        canvas.Well(boxR, 3f);

        var editR = new UiRect(boxR.X + 6f * s, boxR.Y, boxR.Width - 12f * s, boxR.Height);
        if (canvas.EditableLabel(KitMotion.Id(0x7410u), editR, _newCoalitionName, canEdit: leads, fontSize: 12f) is { } typed)
            _newCoalitionName = typed;
        if (_newCoalitionName.Length == 0 && canvas.Input.EditingId != KitMotion.Id(0x7410u))
        {
            float hy = boxR.Y + (boxR.Height - canvas.Renderer.LineHeight(11.5f * s)) * 0.5f;
            canvas.Renderer.DrawText(Loc.Tr("Coalition name..."), boxR.X + 8f * s, hy, 11.5f * s, canvas.Tokens.GreyedBright);
        }

        var btnR = new UiRect(boxR.X + boxR.Width + gap, y, btnW, fieldH);
        if (canvas.ForgedButton(KitMotion.Id(0x7411u), btnR, Loc.Tr("Form coalition"), disabled: !leads, fontSize: 11.5f, uppercase: false))
        {
            player.Say(new CoalitionCreateCommand(_newCoalitionName) { Tick = player.Session.CommandTick });
            _newCoalitionName = "";
        }

        y += fieldH + 10f * s;
        canvas.Rule(x, y, w, soft: true);
        return y + 8f * s;
    }

    /// <summary>
    /// Draws pending incoming coalition invitations with Accept / Decline buttons.
    /// </summary>
    static void DrawIncomingCoalitionInvites(KitCanvas canvas, PlayerInterface player, CoalitionInviteView[] invites, bool leads,
        float x, float y, float w, float header, float step, float s)
    {
        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Coalition invitations"), new UiRect(x, y, w, 18f * s), s);
        y += header;

        float rowH = step - 4f * s;
        float gap = 5f * s;
        float btnW = 64f * s;
        for (int i = 0; i < invites.Length; i++)
        {
            var inv = invites[i];
            var rowR = new UiRect(x, y, w, rowH);
            canvas.Renderer.Rect(rowR, UiTokens.Rgba(26, 22, 19, 0.90f), 3f * s, canvas.Tokens.PlateRim with { W = 0.45f }, 1f);

            OfferCountdown.Draw(canvas, rowR, OfferCountdown.Remaining(player, inv.Expires, CoalitionRegistry.InviteLifeSeconds));

            string from = player.ShownFactionName(inv.FromFaction) ?? "";
            string label = Loc.Tr("{1} (from {2})", inv.CoalitionName, from);
            float textW = MathF.Max(40f, w - btnW * 2f - gap * 3f - 10f * s);
            float ty = rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(12f * s)) * 0.5f;
            canvas.Renderer.DrawText(canvas.Renderer.FitText(label, textW, 12f * s), rowR.X + 8f * s, ty, 12f * s, CoalitionGold);

            var decR = new UiRect(rowR.X + rowR.Width - btnW - 4f * s, rowR.Y + 3f * s, btnW, rowR.Height - 6f * s);
            var accR = new UiRect(decR.X - gap - btnW, rowR.Y + 3f * s, btnW, rowR.Height - 6f * s);
            if (canvas.ForgedButton(KitMotion.Id(0x7420u, i), accR, Loc.Tr("Accept"), disabled: !leads, fontSize: 10.5f, uppercase: false))
                player.Say(new CoalitionRespondCommand(inv.CoalitionId, Accept: true) { Tick = player.Session.CommandTick });
            if (canvas.ForgedButton(KitMotion.Id(0x7430u, i), decR, Loc.Tr("Decline"), danger: true, disabled: !leads, fontSize: 10.5f,
                uppercase: false))
                player.Say(new CoalitionRespondCommand(inv.CoalitionId, Accept: false) { Tick = player.Session.CommandTick });

            y += step;
        }
    }

    /// <summary>
    /// Shows the size of the viewer's coalition and where to invite more factions.
    /// </summary>
    static void DrawCoalitionSummary(KitCanvas canvas, WorldSnapshot snap, CoalitionView coal, float x, float y, float w, float s)
    {
        int totalPlayers = 0;
        for (int i = 0; i < coal.Members.Count; i++) totalPlayers += CountPlayers(snap, coal.Members[i]);

        string summary = Loc.Tr("{1} factions · {2} players · Invite factions from the Relations list", coal.Members.Count, totalPlayers);
        canvas.Renderer.DrawText(canvas.Renderer.FitText(summary, w, 11.5f * s), x, y, 11.5f * s, canvas.Tokens.BrassLight);
    }

    /// <summary>
    /// Keeps leave and disband actions below the scrolling rosters.
    /// </summary>
    static void DrawCoalitionActions(KitCanvas canvas, PlayerInterface player, bool isLead, bool leads, float x, float footY, float w, float s)
    {
        float btnW = 112f * s;
        if (canvas.ForgedButton(KitMotion.Id(0x7448u), new UiRect(x, footY, btnW, 26f * s), Loc.Tr("Leave coalition"), disabled: !leads,
            fontSize: 11f, uppercase: false))
            player.Say(new CoalitionLeaveCommand() { Tick = player.Session.CommandTick });

        if (isLead && canvas.ForgedButton(KitMotion.Id(0x7449u), new UiRect(x + w - btnW, footY, btnW, 26f * s), Loc.Tr("Disband"), danger: true,
            disabled: !leads, fontSize: 11f, uppercase: false))
            player.Say(new CoalitionDisbandCommand() { Tick = player.Session.CommandTick });
    }

    /// <summary>
    /// Draws a single member faction row inside the active coalition roster.
    /// </summary>
    static void DrawCoalitionMemberRow(KitCanvas canvas, PlayerInterface player, WorldSnapshot snap, CoalitionView coal, int fac, int own,
        bool canManage, int index, UiRect rowR, float s)
    {
        bool isOwn = fac == own;
        var fill = isOwn ? UiTokens.Rgba(52, 42, 32, 0.94f) : UiTokens.Rgba(26, 22, 19, 0.88f);
        var rim = isOwn ? canvas.Tokens.BrassLight with { W = 0.70f } : canvas.Tokens.PlateRim with { W = 0.35f };
        canvas.Renderer.Rect(rowR, fill, 3f * s, rim, 1f);

        bool online = HasOnlinePlayer(snap, fac);
        float dot = 7f * s;
        canvas.Renderer.Rect(new UiRect(rowR.X + 8f * s, rowR.Y + (rowR.Height - dot) * 0.5f, dot, dot),
            online ? canvas.Tokens.Good : canvas.Tokens.GreyedBright, dot * 0.5f);

        string name = player.ShownFactionName(fac) ?? "";
        if (fac == coal.LeadFaction) name += " · " + Loc.Tr("Lead");
        int players = CountPlayers(snap, fac);
        string meta = Loc.Tr("{1}p", players);

        float rightEdge = rowR.X + rowR.Width - 6f * s;
        if (canManage && !isOwn)
        {
            float kickW = 46f * s;
            float leadW = 68f * s;
            float bGap = 4f * s;
            var kickR = new UiRect(rightEdge - kickW, rowR.Y + 4f * s, kickW, rowR.Height - 8f * s);
            var leadR = new UiRect(kickR.X - bGap - leadW, rowR.Y + 4f * s, leadW, rowR.Height - 8f * s);
            if (canvas.ForgedButton(KitMotion.Id(0x7450u, index), leadR, Loc.Tr("Make lead"), fontSize: 10f, uppercase: false))
                player.Say(new CoalitionTransferLeadCommand(fac) { Tick = player.Session.CommandTick });
            if (canvas.ForgedButton(KitMotion.Id(0x7460u, index), kickR, Loc.Tr("Kick"), danger: true, fontSize: 10f, uppercase: false))
                player.Say(new CoalitionKickCommand(fac) { Tick = player.Session.CommandTick });
            rightEdge = leadR.X - 6f * s;
        }

        float px = 12f * s;
        float ty = rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        float metaW = canvas.Renderer.MeasureText(meta, 11f * s);
        canvas.Renderer.DrawText(meta, rightEdge - metaW, rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(11f * s)) * 0.5f, 11f * s,
            canvas.Tokens.GreyedBright);

        float textX = rowR.X + 8f * s + dot + 7f * s;
        float textW = MathF.Max(30f, rightEdge - metaW - 8f * s - textX);
        canvas.Renderer.DrawText(canvas.Renderer.FitText(name, textW, px), textX, ty, px,
            fac == coal.LeadFaction ? CoalitionGold : canvas.Tokens.PaperLight);
    }

    #endregion

    #region Wars View

    /// <summary>
    /// Proposal card height before UI scaling.
    /// </summary>
    const float ProposalHeight = 108f;

    /// <summary>
    /// War name or participating faction to find.
    /// </summary>
    string _warSearch = "";

    /// <summary>
    /// Both sides share the height of the longer roster and its heading.
    /// </summary>
    static float RosterHeight(ActiveWarView war, float s) => (Math.Max(war.SideA.Count, war.SideB.Count) * 20f + 31f) * s;

    /// <summary>
    /// Includes the title, parity bar and actions around the roster.
    /// </summary>
    static float WarHeight(ActiveWarView war, float s) => 89f * s + RosterHeight(war, s);

    /// <summary>
    /// Draws the N-to-N War Room pane inside <paramref name="r"/>: pending proposals, active wars with Side A vs Side B cards, parity bars,
    /// casualty counters, bloc/separate peace, and reinforcement requests.
    /// </summary>
    public void DrawWarsPane(KitCanvas canvas, PlayerInterface player, WorldSnapshot snap, UiRect r, float s)
    {
        float headH = 18f * s;
        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Active wars"), new UiRect(r.X, r.Y, r.Width, headH), s);

        ulong scrollId = KitMotion.Id(0x7470u);
        var searchR = new UiRect(r.X, r.Y + headH + 5f * s, r.Width, 28f * s);
        string query = MeitouPanelHelpers.DrawSearchBox(canvas, KitMotion.Id(0x7471u), KitMotion.Id(0x7472u),
            searchR, _warSearch, Loc.Tr("Search..."), s);
        if (query != _warSearch) canvas.Input.SetScroll(scrollId, 0f);

        _warSearch = query;
        string needle = query.Trim();
        headH += searchR.Height + 5f * s;
        var wellR = new UiRect(r.X, r.Y + headH + 5f * s, r.Width, MathF.Max(60f, r.Height - headH - 5f * s));
        MeitouPanelHelpers.DrawWarmWell(canvas, wellR, 4f);

        bool MatchesFaction(int faction) => player.ShownFactionName(faction)?.Contains(needle, StringComparison.OrdinalIgnoreCase) == true;

        var proposals = snap.Viewer.WarProposals
            .Where(p => p.Expires > snap.Tick)
            .Where(p => needle.Length == 0 || p.SideA.Any(MatchesFaction) || p.SideB.Any(MatchesFaction))
            .ToList();
        var wars = snap.ActiveWars
            .Where(w => needle.Length == 0 || w.Name.Contains(needle, StringComparison.OrdinalIgnoreCase)
                || w.SideA.Any(MatchesFaction) || w.SideB.Any(MatchesFaction))
            .ToList();

        if (proposals.Count + wars.Count == 0)
        {
            string message = needle.Length == 0
                ? Loc.Tr("No active wars. Select a faction in Relations to declare war.")
                : Loc.Tr("No matches");
            canvas.DrawCenteredText(message, wellR, 12f * s, canvas.Tokens.GreyedBright);
            return;
        }

        DrawWarList(canvas, player, snap, wellR, s, scrollId, proposals, wars);
    }

    /// <summary>
    /// Measures and draws the filtered cards with a gap only between neighbours.
    /// </summary>
    static void DrawWarList(KitCanvas canvas, PlayerInterface player, WorldSnapshot snap, UiRect wellR, float s, ulong scrollId,
        List<WarProposalView> proposals, List<ActiveWarView> wars)
    {
        float pad = 10f * s;
        var innerR = new UiRect(wellR.X + pad, wellR.Y + pad, wellR.Width - pad * 2f - 10f * s, MathF.Max(20f, wellR.Height - pad * 2f));
        float gap = 8f * s;
        float contentH = proposals.Count * ProposalHeight * s + gap * (proposals.Count + wars.Count - 1);
        foreach (var war in wars) contentH += WarHeight(war, s);

        float scroll = canvas.Input.Scroll(scrollId, wellR, contentH, viewHeight: innerR.Height, barPadY: 4f * s, barHitW: 12f * s);

        canvas.Renderer.PushClip(innerR);
        float y = innerR.Y - scroll;
        int own = snap.Viewer.Faction;
        bool leads = ClanSection.LeadsFaction(snap);

        for (int i = 0; i < proposals.Count; i++)
            y = DrawProposalCard(canvas, player, snap, proposals[i], own, leads, i, innerR.X, y, innerR.Width, s) + gap;

        for (int i = 0; i < wars.Count; i++)
            y = DrawActiveWarCard(canvas, player, snap, wars[i], own, leads, i, innerR.X, y, innerR.Width, s) + gap;

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, wellR, contentH, innerR.Height, insetRight: 3f, padY: 4f);
    }

    /// <summary>
    /// Draws one pending N-to-N war proposal card.
    /// </summary>
    static float DrawProposalCard(KitCanvas canvas, PlayerInterface player, WorldSnapshot snap, WarProposalView prop, int own, bool leads,
        int index, float x, float y, float w, float s)
    {
        float cardH = ProposalHeight * s;
        var cardR = new UiRect(x, y, w, cardH);
        canvas.Renderer.Rect(cardR, UiTokens.Rgba(24, 19, 16, 0.94f), 4f * s, CoalitionGold with { W = 0.55f }, 1f);
        OfferCountdown.Draw(canvas, cardR, OfferCountdown.Remaining(player, prop.Expires, WarRegistry.OfferLifeSeconds));

        float pad = 8f * s;
        float cy = y + pad;
        string title = Loc.Tr("Proposed War: {1} ({2}) vs {3} ({4})",
            player.ShownFactionName(prop.ProposerFaction) ?? "", prop.SideA.Count,
            player.ShownFactionName(prop.TargetFaction) ?? "", prop.SideB.Count);
        canvas.Renderer.DrawText(canvas.Renderer.FitText(title, w - pad * 2f, 12f * s), x + pad, cy, 12f * s, CoalitionGold);
        cy += 20f * s;

        string sideAText = Loc.Tr("Attackers:") + " " + string.Join(", ", prop.SideA.Select(f => player.ShownFactionName(f) ?? ""));
        string sideBText = Loc.Tr("Defenders:") + " " + string.Join(", ", prop.SideB.Select(f => player.ShownFactionName(f) ?? ""));
        canvas.Renderer.DrawText(canvas.Renderer.FitText(sideAText, w - pad * 2f, 11f * s), x + pad, cy, 11f * s, canvas.Tokens.Main);
        cy += 16f * s;
        canvas.Renderer.DrawText(canvas.Renderer.FitText(sideBText, w - pad * 2f, 11f * s), x + pad, cy, 11f * s, canvas.Tokens.Main);
        cy += 18f * s;

        DrawForceParityBar(canvas, snap, prop.SideA, prop.SideB, new UiRect(x + pad, cy, w - pad * 2f, 8f * s));
        cy += 14f * s;

        float btnW = 92f * s;
        float btnH = 22f * s;
        if (leads && prop.TargetFaction == own)
        {
            if (canvas.ForgedButton(KitMotion.Id(0x7480u, index), new UiRect(x + pad, cy, btnW, btnH), Loc.Tr("Accept war"), danger: true,
                fontSize: 10.5f, uppercase: false))
                player.Say(new WarRespondProposalCommand(prop.Id, Accept: true) { Tick = player.Session.CommandTick });
            if (canvas.ForgedButton(KitMotion.Id(0x7490u, index), new UiRect(x + pad + btnW + 6f * s, cy, 74f * s, btnH), Loc.Tr("Decline"),
                fontSize: 10.5f, uppercase: false))
                player.Say(new WarRespondProposalCommand(prop.Id, Accept: false) { Tick = player.Session.CommandTick });
        }
        else if (leads && prop.ProposerFaction == own)
        {
            if (canvas.ForgedButton(KitMotion.Id(0x74A0u, index), new UiRect(x + pad, cy, btnW, btnH), Loc.Tr("Withdraw"), fontSize: 10.5f,
                uppercase: false))
                player.Say(new WarWithdrawProposalCommand(prop.Id) { Tick = player.Session.CommandTick });
        }

        return y + cardH;
    }

    /// <summary>
    /// Draws one active N-to-N war card with Side A vs Side B rosters, casualties, parity bar, peace buttons, and reinforcement controls.
    /// </summary>
    static float DrawActiveWarCard(KitCanvas canvas, PlayerInterface player, WorldSnapshot snap, ActiveWarView war, int own, bool leads,
        int index, float x, float y, float w, float s)
    {
        float cardH = WarHeight(war, s);
        var cardR = new UiRect(x, y, w, cardH);
        canvas.Renderer.Rect(cardR, UiTokens.Rgba(24, 19, 16, 0.96f), 4f * s, canvas.Tokens.PlateRim, 1f);

        float pad = 10f * s;
        x += pad;
        w -= pad * 2f;
        float cy = y + pad;
        float titleSize = 14f * s;
        canvas.Renderer.DrawText(canvas.Renderer.FitText(war.Name, w, titleSize), x, cy, titleSize, canvas.Tokens.PaperLight);
        cy += 24f * s;

        DrawForceParityBar(canvas, snap, war.SideA, war.SideB, new UiRect(x, cy, w, 5f * s));
        cy += 13f * s;

        float gap = 8f * s;
        float colW = (w - gap) * 0.5f;
        var left = new UiRect(x, cy, colW, RosterHeight(war, s));
        var right = new UiRect(x + colW + gap, cy, colW, left.Height);
        DrawWarSideColumn(canvas, player, snap, war, war.SideA, war.LeaderA, Loc.Tr("Attackers"), CoalitionGold, left, s);
        DrawWarSideColumn(canvas, player, snap, war, war.SideB, war.LeaderB, Loc.Tr("Defenders"),
            canvas.Tokens.BadBright, right, s);

        DrawWarActions(canvas, player, war, own, leads, index, x, cy + left.Height + gap, MathF.Min(150f * s, colW), s);

        return y + cardH;
    }

    /// <summary>
    /// Offers peace to participants and reinforcement requests to other faction leaders.
    /// </summary>
    static void DrawWarActions(KitCanvas canvas, PlayerInterface player, ActiveWarView war, int own, bool leads, int index,
        float bx, float cy, float btnW, float s)
    {
        float btnH = 24f * s;
        bool inWar = war.SideA.Contains(own) || war.SideB.Contains(own);
        if (inWar)
        {
            bool isLeader = war.LeaderA == own || war.LeaderB == own;
            if (isLeader)
            {
                if (canvas.ForgedButton(KitMotion.Id(0x74B0u, index), new UiRect(bx, cy, btnW, btnH), Loc.Tr("Offer bloc peace"),
                    fontSize: 11.5f, uppercase: false))
                    player.Say(new WarOfferPeaceCommand(war.Id, Separate: false) { Tick = player.Session.CommandTick });
                bx += btnW + 8f * s;
            }

            if (war.SideA.Count > 1 || war.SideB.Count > 1)
            {
                if (canvas.ForgedButton(KitMotion.Id(0x74C0u, index), new UiRect(bx, cy, btnW, btnH), Loc.Tr("Separate peace"),
                    fontSize: 11.5f, uppercase: false))
                    player.Say(new WarOfferPeaceCommand(war.Id, Separate: true) { Tick = player.Session.CommandTick });
            }
        }
        else if (leads)
        {
            if (canvas.ForgedButton(KitMotion.Id(0x74D0u, index), new UiRect(bx, cy, btnW, btnH), Loc.Tr("Join Side A"), fontSize: 11.5f,
                uppercase: false))
                player.Say(new WarRequestJoinCommand(war.Id, JoinSideB: false) { Tick = player.Session.CommandTick });
            if (canvas.ForgedButton(KitMotion.Id(0x74E0u, index), new UiRect(bx + btnW + 8f * s, cy, btnW, btnH), Loc.Tr("Join Side B"),
                fontSize: 11.5f, uppercase: false))
                player.Say(new WarRequestJoinCommand(war.Id, JoinSideB: true) { Tick = player.Session.CommandTick });
        }
    }

    /// <summary>
    /// Shows the war leader and player counts even after a faction takes casualties.
    /// </summary>
    static void DrawWarSideColumn(KitCanvas canvas, PlayerInterface player, WorldSnapshot snap, ActiveWarView war, IReadOnlyList<int> side,
        int leader, string heading, Vector4 accent, UiRect r, float s)
    {
        float pad = 8f * s;
        float x = r.X + pad;
        float w = r.Width - pad * 2f;
        float y = r.Y + 5f * s;
        canvas.Renderer.Rect(r, UiTokens.Rgba(12, 10, 9, 0.9f), 3f * s, accent with { W = 0.35f }, 1f);
        canvas.Renderer.Rect(new UiRect(r.X, r.Y, r.Width, 24f * s), accent with { W = 0.11f }, 3f * s);
        string count = side.Count.ToString(System.Globalization.CultureInfo.CurrentCulture);
        MeitouPanelHelpers.DrawLabelValue(canvas, heading, count, accent, accent, x, w, y, 12f * s, s);
        y += 23f * s;

        foreach (int fac in side)
        {
            int kos = 0;
            foreach (var loss in war.Casualties)
            {
                if (loss.Faction == fac) kos = loss.Count;
            }

            string name = player.ShownFactionName(fac) ?? "";
            string stat = Loc.Tr("{1}p", CountPlayers(snap, fac));
            if (kos > 0) stat += "  ·  " + Loc.Tr("{1} KO", kos);
            if (fac == leader) stat = Loc.Tr("War lead") + "  ·  " + stat;

            MeitouPanelHelpers.DrawLabelValue(canvas, name, stat, canvas.Tokens.PaperLight,
                fac == leader ? accent : canvas.Tokens.Main, x, w, y, 11.5f * s, s);
            y += 20f * s;
        }
    }

    #endregion

    #region Declare War Modal

    /// <summary>
    /// Draws the Declare War confirmation modal over <paramref name="tabBounds"/>, bringing all allies and coalition mates of both attacker and
    /// defender by default and displaying every faction that will join.
    /// </summary>
    public void DrawDeclareWarModal(KitCanvas canvas, PlayerInterface player, WorldSnapshot snap, UiRect tabBounds, float s)
    {
        if (_declareWarTarget < 0) return;

        int own = snap.Viewer.Faction;
        if (!DiplomacySection.Shown(snap, _declareWarTarget))
        {
            _declareWarTarget = -1;
            return;
        }

        var (sideA, sideB) = DiplomacySection.ComputeBelligerents(snap, own, _declareWarTarget);
        int playersA = sideA.Sum(f => Math.Max(1, CountPlayers(snap, f)));
        int playersB = sideB.Sum(f => Math.Max(1, CountPlayers(snap, f)));

        // Dim backdrop across the Faction tab
        canvas.Renderer.Rect(tabBounds, new Vector4(0.03f, 0.02f, 0.02f, 0.72f), 4f * s);

        int maxRows = Math.Max(sideA.Count, sideB.Count);
        float modalW = MathF.Min(560f * s, tabBounds.Width - 28f * s);
        float listH = Math.Clamp(maxRows * 24f * s + 28f * s, 90f * s, tabBounds.Height * 0.48f);
        float modalH = MathF.Min(tabBounds.Height - 24f * s, 146f * s + listH);
        var modalR = new UiRect(MathF.Round(tabBounds.X + (tabBounds.Width - modalW) * 0.5f),
            MathF.Round(tabBounds.Y + (tabBounds.Height - modalH) * 0.5f), MathF.Round(modalW), MathF.Round(modalH));

        canvas.Input.RegisterOverlayHitArea(modalR);
        canvas.Plate(modalR, 6f, dropShadow: true);
        canvas.Renderer.Rect(modalR, Vector4.Zero, 6f * s, canvas.Tokens.BadBright with { W = 0.65f }, 1.25f);

        float pad = 14f * s;
        float x = modalR.X + pad;
        float w = modalR.Width - pad * 2f;
        float y = modalR.Y + pad;

        string targetName = player.ShownFactionName(_declareWarTarget) ?? "";
        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Declare war on {1}", targetName), new UiRect(x, y, w, 20f * s), s);
        y += 24f * s;

        string sub = snap.Rules.MutualWar
            ? Loc.Tr("All permanent allies and coalition mates of both sides join by default. War starts when they accept.")
            : Loc.Tr("All permanent allies and coalition mates of both sides join by default immediately.");
        canvas.Renderer.DrawText(canvas.Renderer.FitText(sub, w, 11.5f * s), x, y, 11.5f * s, canvas.Tokens.GreyedBright);
        y += 20f * s;

        // Side A & Side B joining rosters
        float colGap = 12f * s;
        float colW = (w - colGap) * 0.5f;
        DrawModalRoster(canvas, player, snap, sideA, own, Loc.Tr("Attackers ({1} factions)", sideA.Count), CoalitionGold,
            new UiRect(x, y, colW, listH), s);
        DrawModalRoster(canvas, player, snap, sideB, _declareWarTarget, Loc.Tr("Defenders ({1} factions)", sideB.Count), canvas.Tokens.BadBright,
            new UiRect(x + colW + colGap, y, colW, listH), s);
        y += listH + 10f * s;

        // Force parity bar
        string parityLeft = Loc.Tr("Attackers: {1} players", playersA);
        string parityRight = Loc.Tr("Defenders: {1} players", playersB);
        MeitouPanelHelpers.DrawLabelValue(canvas, parityLeft, parityRight, CoalitionGold, canvas.Tokens.BadBright, x, w, y, 11f * s, s);
        y += 16f * s;
        DrawForceParityBar(canvas, snap, sideA, sideB, new UiRect(x, y, w, 9f * s));
        y += 18f * s;

        // Confirm & Cancel buttons
        float btnH = 28f * s;
        float btnW = 148f * s;
        string confirmLabel = snap.Rules.MutualWar ? Loc.Tr("Send war challenge") : Loc.Tr("Declare war");
        if (canvas.ForgedButton(KitMotion.Id(0x74F0u), new UiRect(x + w - btnW, y, btnW, btnH), confirmLabel, danger: true, fontSize: 11.5f,
            uppercase: false))
        {
            player.Say(new WarDeclareBlocCommand(_declareWarTarget, IncludeAllies: true) { Tick = player.Session.CommandTick });
            _declareWarTarget = -1;
            return;
        }

        if (canvas.ForgedButton(KitMotion.Id(0x74F1u), new UiRect(x, y, 96f * s, btnH), Loc.Tr("Cancel"), fontSize: 11.5f, uppercase: false))
            _declareWarTarget = -1;
    }

    /// <summary>
    /// Draws one side's joining faction list inside the Declare War confirmation modal.
    /// </summary>
    static void DrawModalRoster(KitCanvas canvas, PlayerInterface player, WorldSnapshot snap, List<int> factions, int leader, string title,
        Vector4 accent, UiRect r, float s)
    {
        canvas.Renderer.Rect(r, UiTokens.Rgba(12, 10, 9, 0.90f), 4f * s, accent with { W = 0.45f }, 1f);
        float pad = 8f * s;
        float y = r.Y + pad;
        canvas.Renderer.DrawText(title, r.X + pad, y, 11.5f * s, accent);
        y += 18f * s;

        canvas.Renderer.PushClip(new UiRect(r.X + pad, y, r.Width - pad * 2f, MathF.Max(10f, r.Y + r.Height - y - pad)));
        for (int i = 0; i < factions.Count; i++)
        {
            int fac = factions[i];
            string name = player.ShownFactionName(fac) ?? "";
            string role = fac == leader
                ? Loc.Tr("War lead")
                : DiplomacySection.IsCoalitionMate(snap, leader, fac)
                    ? Loc.Tr("Coalition")
                    : Loc.Tr("Ally");
            MeitouPanelHelpers.DrawLabelValue(canvas, name, role, canvas.Tokens.PaperLight,
                fac == leader ? accent : canvas.Tokens.GreyedBright, r.X + pad, r.Width - pad * 2f, y, 11.5f * s, s);
            y += 20f * s;
        }

        canvas.Renderer.PopClip();
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Draws a horizontal Side A vs Side B force balance bar weighted by seated player counts.
    /// </summary>
    static void DrawForceParityBar(KitCanvas canvas, WorldSnapshot snap, IReadOnlyList<int> sideA, IReadOnlyList<int> sideB, UiRect r)
    {
        int pA = 0;
        for (int i = 0; i < sideA.Count; i++) pA += Math.Max(1, CountPlayers(snap, sideA[i]));
        int pB = 0;
        for (int i = 0; i < sideB.Count; i++) pB += Math.Max(1, CountPlayers(snap, sideB[i]));
        float fracA = (float)pA / Math.Max(1, pA + pB);

        canvas.Renderer.Rect(r, UiTokens.Rgba(12, 9, 8, 0.95f), 2f, canvas.Tokens.PlateRim with { W = 0.35f }, 1f);
        float wA = r.Width * fracA;
        if (wA > 1f) canvas.Renderer.Rect(new UiRect(r.X, r.Y, wA, r.Height), CoalitionGold, 2f);
        if (r.Width - wA > 1f) canvas.Renderer.Rect(new UiRect(r.X + wA, r.Y, r.Width - wA, r.Height), canvas.Tokens.BadBright, 2f);
    }

    /// <summary>
    /// Counts seated players belonging to <paramref name="faction"/>.
    /// </summary>
    static int CountPlayers(WorldSnapshot snap, int faction)
    {
        int n = 0;
        for (int i = 0; i < snap.Players.Count; i++)
        {
            if (snap.Players[i].Faction == faction) n++;
        }

        return n;
    }

    /// <summary>
    /// Whether any seated player of <paramref name="faction"/> is currently online (not away).
    /// </summary>
    static bool HasOnlinePlayer(WorldSnapshot snap, int faction)
    {
        for (int i = 0; i < snap.Players.Count; i++)
        {
            if (snap.Players[i].Faction == faction && !snap.Players[i].Away) return true;
        }

        return false;
    }

    /// <summary>
    /// Simple word wrapper for short description text inside <paramref name="maxW"/>.
    /// </summary>
    static List<string> WrapLines(KitCanvas canvas, string text, float maxW, float px)
    {
        var lines = new List<string>();
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string current = "";
        for (int i = 0; i < words.Length; i++)
        {
            string next = current.Length == 0 ? words[i] : current + " " + words[i];
            if (canvas.Renderer.MeasureText(next, px) <= maxW || current.Length == 0)
            {
                current = next;
            }
            else
            {
                lines.Add(current);
                current = words[i];
            }
        }

        if (current.Length > 0) lines.Add(current);
        return lines;
    }

    #endregion
}
