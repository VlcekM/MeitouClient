using Meitou.Data.Ui;
using Meitou.Game.Host.Input;
using Meitou.Game.Title;
using Meitou.Game.Ui.Kit;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The players window in the Meitou UI (docs/meitou-ui.md): the state and actions of <see cref="PlayersWindow"/> drawn on <see cref="KitCanvas"/> as a
/// <see cref="MeitouServerPlate"/>. On the left the players (a ping coloured by how good it is, a muted mark) over what can be done to the one
/// selected: Kick for 10 minutes, Mute or Unmute, the host's Allow, a reason with Warn, a ban's length with Ban, and the host's faction recovery; on
/// the right the bans in force, searched, with Unban, over the warnings (the selected player's, else everyone's). Kick, Warn, Ban, Unban, Allow,
/// Give and Make owner ask first. A click anywhere but on the players and what can be done to them leaves the player selected.
/// </summary>
internal sealed class MeitouPlayersWindow
{
    #region Constants and state

    /// <summary>
    /// Logical window dimensions (the title dialogs' unit density, <see cref="MeitouDialogWidgets.ComputeScale"/>).
    /// </summary>
    const float LogicalWidth = 1100f, LogicalHeight = 800f;

    /// <summary>
    /// Layout proportions in logical pixels.
    /// </summary>
    const float LeftWidth = 560f, ColumnGap = 16f, FieldHeight = 30f, RowHeight = 40f, RowGap = 8f;

    /// <summary>
    /// Pings up to the first are good, up to the second fair; slower ones are bad.
    /// </summary>
    const int GoodPingMs = 100, FairPingMs = 200;

    /// <summary>
    /// Stable widget ids for <see cref="KitInput"/>.
    /// </summary>
    static readonly ulong IdClose = KitMotion.Id(0x8E00u), IdCloseButton = KitMotion.Id(0x8E01u), IdPlayers = KitMotion.Id(0x8E02u),
        IdKick = KitMotion.Id(0x8E03u), IdMute = KitMotion.Id(0x8E04u), IdReason = KitMotion.Id(0x8E06u),
        IdDuration = KitMotion.Id(0x8E07u), IdBan = KitMotion.Id(0x8E08u), IdGiveFaction = KitMotion.Id(0x8E09u), IdGive = KitMotion.Id(0x8E0Au),
        IdSearch = KitMotion.Id(0x8E0Bu), IdBans = KitMotion.Id(0x8E0Cu), IdUnban = KitMotion.Id(0x8E0Du), IdMuteVoice = KitMotion.Id(0x8E0Eu),
        IdWarn = KitMotion.Id(0x8E0Fu), IdWarnings = KitMotion.Id(0x8E30u), IdBackdrop = KitMotion.Id(0x8E31u),
        IdPlayerSearch = KitMotion.Id(0x8E32u), IdPlayerSearchClear = KitMotion.Id(0x8E33u), IdOwner = KitMotion.Id(0x8E34u),
        IdIgnore = KitMotion.Id(0x8E35u), IdAdmin = KitMotion.Id(0x8E36u);

    /// <summary>
    /// The scopes of the player rows, the ban rows, the warning rows and inline voice-mute buttons.
    /// </summary>
    const uint PlayerRowScope = 0x8E10u, BanRowScope = 0x8E20u, WarningRowScope = 0x8E40u, VoiceMuteRowScope = 0x8E50u;

    /// <summary>
    /// The plate, its fades and its footer.
    /// </summary>
    readonly MeitouServerPlate _plate = new(LogicalWidth, LogicalHeight, IdClose, IdCloseButton);

    #endregion

    #region Entry points

    /// <summary>
    /// Draws the window while the players window is open (and its close fade after); true when drawn. Also asks the server for the lists.
    /// </summary>
    public bool Draw(KitCanvas canvas, PlayerInterface player, float viewportW, float viewportH)
    {
        var window = player.Players;
        bool isOpen = player.UiVisible && window.IsOpen;
        if (!isOpen && EditingField(canvas.Input)) canvas.Input.CancelEdit();
        if (isOpen) window.Step();

        return _plate.Draw(canvas, player, viewportW, viewportH, isOpen, Loc.Tr("Players"), window.Status.Shown, window.Close,
            (bodyR, s) => DrawBody(canvas, window, bodyR, s));
    }

    /// <summary>
    /// A key while the window is open: a box being edited takes Enter (keeps the text) and Esc (ends the editing); else Esc and the players key
    /// (<see cref="InputAction.TogglePlayers"/>) close the window. True when taken.
    /// </summary>
    public bool HandleKey(PlayerInterface player, KitInput input, Key key)
    {
        if (EditingField(input))
        {
            if (key == Key.Escape) input.CancelEdit();
            else if (key == Key.Enter) input.CommitEdit();
            else return false;

            return true;
        }

        if (key != Key.Escape && !player.GameHotkeys.Bound(InputAction.TogglePlayers, key)) return false;

        player.Players.Close();
        return true;
    }

    /// <summary>
    /// Whether a field in this window owns keyboard input.
    /// </summary>
    static bool EditingField(KitInput input) =>
        input.EditingId == IdReason || input.EditingId == IdSearch || input.EditingId == IdPlayerSearch;

    #endregion

    #region Players

    /// <summary>
    /// The two columns: the players and their actions on the left, the bans over the warnings on the right.
    /// </summary>
    static void DrawBody(KitCanvas canvas, PlayersWindow window, UiRect bodyR, float s)
    {
        if (!window.MayModerate)
        {
            float actionH = FieldHeight * s, gap = 10f * s, btnW = 160f * s;
            DrawPlayers(canvas, window, new UiRect(bodyR.X, bodyR.Y, bodyR.Width, bodyR.Height - actionH - gap), s);
            var target = window.SelectedPlayer;
            bool canAct = target is not null && !window.IsOwnSeat(target);
            float btnY = bodyR.Y + bodyR.Height - actionH;
            float nextX = bodyR.X;
            if (window.VoiceServerEnabled)
            {
                string voiceLabel = target is not null && window.IsVoiceMuted(target) ? Loc.Tr("Unmute voice") : Loc.Tr("Mute voice");
                var voiceR = new UiRect(nextX, btnY, btnW, actionH);
                if (canvas.ForgedButton(IdMuteVoice, voiceR, voiceLabel, disabled: !canAct, fontSize: 11f)) window.ToggleVoiceMuteSelected();
                nextX += btnW + gap;
            }

            string ignoreLabel = target is not null && window.IsIgnored(target) ? Loc.Tr("Unignore") : Loc.Tr("Ignore");
            var ignoreR = new UiRect(nextX, btnY, btnW, actionH);
            if (canvas.ForgedButton(IdIgnore, ignoreR, ignoreLabel, disabled: !canAct, fontSize: 11f)) window.ToggleIgnoreSelected();
            return;
        }

        float leftW = LeftWidth * s, colGap = ColumnGap * s;
        var rightR = new UiRect(bodyR.X + leftW + colGap, bodyR.Y, bodyR.Width - leftW - colGap, bodyR.Height);
        DeselectOnClickElsewhere(canvas, window, bodyR, rightR);
        DrawPlayersColumn(canvas, window, new UiRect(bodyR.X, bodyR.Y, leftW, bodyR.Height), s);

        float split = ColumnGap * s, half = (rightR.Height - split) * 0.5f;
        DrawBansColumn(canvas, window, rightR with { Height = half }, s);
        DrawWarnings(canvas, window, rightR with { Y = rightR.Y + half + split, Height = half }, s);
    }

    /// <summary>
    /// Leaves the player selected on a click anywhere in the right column, or on any spot of the left one no player row or action takes: the
    /// backdrop's widget comes first, so any drawn after it on the spot takes the click instead.
    /// </summary>
    static void DeselectOnClickElsewhere(KitCanvas canvas, PlayersWindow window, UiRect bodyR, UiRect rightR)
    {
        var input = canvas.Input;
        bool inRight = input.LeftJustPressed && !input.BlockedByWindow && input.PointerIn(rightR);
        if (inRight || input.Interact(IdBackdrop, bodyR, silent: true).Clicked) window.Deselect();
    }

    /// <summary>
    /// The players' list over the actions on the one selected.
    /// </summary>
    static void DrawPlayersColumn(KitCanvas canvas, PlayersWindow window, UiRect r, float s)
    {
        bool recovery = window.IsHost && window.Recovery.Chosen is not null;
        int rows = 4 + (recovery ? 1 : 0);
        float actionsH = (MeitouServerPlate.LabelHeight * 2f + FieldHeight * rows + RowGap * (rows - 1)) * s;
        DrawPlayers(canvas, window, new UiRect(r.X, r.Y, r.Width, r.Height - actionsH - 12f * s), s);
        DrawActions(canvas, window, new UiRect(r.X, r.Y + r.Height - actionsH, r.Width, actionsH), recovery, s);
    }

    /// <summary>
    /// The players, a click selecting one: the name over the faction, the ping on the right in its colour, a muted player marked.
    /// </summary>
    static void DrawPlayers(KitCanvas canvas, PlayersWindow window, UiRect r, float s)
    {
        var area = MeitouServerPlate.DrawLabel(canvas, window.PlayersCaption, r, s);
        var searchR = area with { Height = FieldHeight * s };
        string before = window.PlayerSearch;
        string query = MeitouDialogWidgets.DrawSearchBox(canvas, IdPlayerSearch, IdPlayerSearchClear, searchR, before, Loc.Tr("Search"), s);
        if (query != before)
        {
            window.PlayerSearch = query;
            canvas.Input.SetScroll(IdPlayers, 0f);
        }

        var players = window.Players;
        float offset = searchR.Height + RowGap * s;
        var listR = area with { Y = area.Y + offset, Height = area.Height - offset };
        canvas.Well(listR, 6f);
        var selected = window.SelectedPlayer;
        var (clicked, _) = MeitouDialogWidgets.DrawRowList(canvas, IdPlayers, PlayerRowScope, listR, players.Count, RowHeight * s,
            i => players[i].PlayerId == selected?.PlayerId,
            (i, rowR, on) => DrawPlayer(canvas, window, players[i], i, rowR, on, s, window.MayModerate), s);

        if (clicked >= 0) window.SelectPlayer(players[clicked].PlayerId);
    }

    /// <summary>
    /// One player's row, with an inline voice mute/unmute icon button for remote players on voice-enabled servers.
    /// </summary>
    static void DrawPlayer(KitCanvas canvas, PlayersWindow window, HostPlayer p, int index, UiRect rowR, bool selected, float s, bool moderate)
    {
        bool ignored = window.IsIgnored(p);
        bool voiceMuted = window.IsVoiceMuted(p);
        bool remoteMuted = window.IsRemoteVoiceMuted(p);
        bool showVoiceButton = window.VoiceServerEnabled && !window.IsOwnSeat(p);
        float pingW = moderate ? 80f * s : 0f;
        float btnW = 28f * s, btnGap = 6f * s;
        float reservedRight = pingW + (showVoiceButton ? btnW + btnGap : 0f);
        var nameR = reservedRight > 0f ? rowR with { Width = MathF.Max(40f * s, rowR.Width - reservedRight) } : rowR;

        if (!moderate)
        {
            string sub = ignored
                ? Loc.Tr("{1} · ignored", p.Faction)
                : voiceMuted ? Loc.Tr("{1} · voice muted", p.Faction)
                : remoteMuted ? Loc.Tr("{1} · mic muted", p.Faction)
                : p.Faction;
            MeitouDialogWidgets.DrawTwoLineRow(canvas, PlayersWindow.PublicName(p), sub, nameR, selected, s, !p.Connected);
        }
        else
        {
            string faction = p.Muted
                ? Loc.Tr("{1} · muted", p.Faction)
                : ignored ? Loc.Tr("{1} · ignored", p.Faction)
                : voiceMuted ? Loc.Tr("{1} · voice muted", p.Faction)
                : remoteMuted ? Loc.Tr("{1} · mic muted", p.Faction)
                : p.Faction;
            MeitouDialogWidgets.DrawTwoLineRow(canvas, PlayersWindow.ShownName(p), faction, nameR, selected, s, !p.Connected);

            var pingR = new UiRect(rowR.X + rowR.Width - pingW, rowR.Y, pingW, rowR.Height);
            canvas.DrawCenteredText(PlayersWindow.PingText(p), pingR, 11.5f * s, PingColour(canvas, p));
        }

        if (!showVoiceButton) return;

        float btnH = 24f * s;
        var btnR = new UiRect(rowR.X + rowR.Width - pingW - btnW - (moderate ? 0f : 6f * s), rowR.Y + (rowR.Height - btnH) * 0.5f, btnW, btnH);
        DrawRowVoiceButton(canvas, window, p, index, btnR, voiceMuted || ignored, remoteMuted, s);
    }

    /// <summary>
    /// Draws a compact inline speaker toggle button on a player row to locally mute or unmute that player in one click.
    /// </summary>
    static void DrawRowVoiceButton(KitCanvas canvas, PlayersWindow window, HostPlayer p, int index, UiRect btnR, bool voiceMuted,
        bool remoteMuted, float s)
    {
        var tokens = canvas.Tokens;
        string tooltip = voiceMuted ? Loc.Tr("Unmute voice") : Loc.Tr("Mute voice");
        var (hovered, _, clicked, _, _) = canvas.Input.Interact(KitMotion.Id(VoiceMuteRowScope, index), btnR, tooltip);
        if (clicked) window.ToggleVoiceMute(p);

        var fill = voiceMuted
            ? System.Numerics.Vector4.Lerp(tokens.Plate, tokens.BadBright, hovered ? 0.30f : 0.18f) with { W = 0.88f }
            : hovered
                ? tokens.WellFill with { W = 0.85f }
                : tokens.WellFill with { W = 0.45f };
        var rim = voiceMuted
            ? tokens.BadBright with { W = hovered ? 0.90f : 0.65f }
            : hovered ? tokens.BrassLight with { W = 0.70f } : tokens.PlateRimSoft;
        canvas.Renderer.Rect(btnR, fill, 4f * s, rim, 1f * s);

        float iconSize = 14f * s;
        var iconR = new UiRect(btnR.X + (btnR.Width - iconSize) * 0.5f, btnR.Y + (btnR.Height - iconSize) * 0.5f, iconSize, iconSize);
        var iconColour = voiceMuted
            ? tokens.BadBright
            : remoteMuted
                ? (hovered ? tokens.PaperLight : tokens.GreyedBright)
                : (hovered ? tokens.PaperLight : tokens.GreyedBright with { W = 0.72f });
        bool showMuted = voiceMuted || remoteMuted;
        MeitouVoiceHud.DrawSpeakerIcon(canvas.Renderer, iconR, iconColour, showMuted ? 0f : 0.55f, showMuted);
    }

    /// <summary>
    /// The ping's colour: good, fair or bad, greyed for a player who left.
    /// </summary>
    static System.Numerics.Vector4 PingColour(KitCanvas canvas, HostPlayer p) =>
        !p.Connected || p.PingMs < 0 ? canvas.Tokens.GreyedBright
        : p.PingMs <= GoodPingMs ? canvas.Tokens.Good
        : p.PingMs <= FairPingMs ? canvas.Tokens.Main
        : canvas.Tokens.BadBright;

    #endregion

    #region Actions

    /// <summary>
    /// What can be done to the player selected: Kick, Mute and (the host's) Allow; the ban's reason, length and Ban; (the host's) faction recovery.
    /// </summary>
    static void DrawActions(KitCanvas canvas, PlayersWindow window, UiRect r, bool recovery, float s)
    {
        var target = window.SelectedPlayer;
        string caption = target is null ? Loc.Tr("Select a player") : PlayersWindow.ShownName(target);
        var rowR = MeitouServerPlate.DrawLabel(canvas, caption, r, s) with { Height = FieldHeight * s };
        float step = (FieldHeight + RowGap) * s;
        DrawButtons(canvas, window, target, rowR, s);

        var reasonR = MeitouServerPlate.DrawLabel(canvas, Loc.Tr("Warn or ban"), rowR with { Y = rowR.Y + step, Height = r.Height }, s) with
        {
            Height = FieldHeight * s,
        };
        DrawBan(canvas, window, target, reasonR, step, s);

        var roleR = reasonR with { Y = reasonR.Y + step * 2f };
        if (recovery)
        {
            DrawRecovery(canvas, window, target, roleR, s);
            roleR = roleR with { Y = roleR.Y + step };
        }

        DrawRoleRow(canvas, window, target, roleR, s);
    }

    /// <summary>
    /// Make admin / Remove admin for every moderator, sharing the row with the host's Make owner button.
    /// </summary>
    static void DrawRoleRow(KitCanvas canvas, PlayersWindow window, HostPlayer? target, UiRect rowR, float s)
    {
        string adminLabel = target is { IsAdmin: true } ? Loc.Tr("Remove admin") : Loc.Tr("Make admin");
        bool canAdmin = window.CanToggleAdmin(target);
        if (!window.IsHost)
        {
            if (canvas.ForgedButton(IdAdmin, rowR, adminLabel, disabled: !canAdmin, fontSize: 11f)) window.ToggleAdminSelected();
            return;
        }

        float gap = 8f * s, half = (rowR.Width - gap) * 0.5f;
        var adminR = rowR with { Width = half };
        var ownerR = new UiRect(adminR.X + half + gap, rowR.Y, half, rowR.Height);
        if (canvas.ForgedButton(IdAdmin, adminR, adminLabel, disabled: !canAdmin, fontSize: 11f)) window.ToggleAdminSelected();
        if (canvas.ForgedButton(IdOwner, ownerR, Loc.Tr("Make owner"), disabled: window.OwnershipTarget is null, fontSize: 11f))
            window.MakeOwner();
    }

    /// <summary>
    /// Kick (10 minutes) for a connected player, and Mute or Unmute; none for the host.
    /// </summary>
    static void DrawButtons(KitCanvas canvas, PlayersWindow window, HostPlayer? target, UiRect rowR, float s)
    {
        bool showVoice = window.VoiceServerEnabled;
        int columns = 3 + (showVoice ? 1 : 0);
        float gap = 8f * s, w = (rowR.Width - gap * (columns - 1)) / columns;
        bool other = target is { IsHost: false };
        bool canLocal = target is not null && !window.IsOwnSeat(target);
        int col = 0;

        UiRect Slot() => rowR with { X = rowR.X + (w + gap) * col++, Width = w };

        if (canvas.ForgedButton(IdKick, Slot(), Loc.Tr("Kick (10 min)"), disabled: target is not { IsHost: false, Connected: true }, danger: true,
            fontSize: 11f)) window.KickSelected();

        string mute = target is { Muted: true } ? Loc.Tr("Unmute") : Loc.Tr("Mute");
        if (canvas.ForgedButton(IdMute, Slot(), mute, disabled: !other, fontSize: 11f)) window.ToggleMuteSelected();

        string ignoreLabel = target is not null && window.IsIgnored(target) ? Loc.Tr("Unignore") : Loc.Tr("Ignore");
        if (canvas.ForgedButton(IdIgnore, Slot(), ignoreLabel, disabled: !canLocal, fontSize: 11f)) window.ToggleIgnoreSelected();

        if (showVoice)
        {
            string voiceLabel = target is not null && window.IsVoiceMuted(target) ? Loc.Tr("Unmute voice") : Loc.Tr("Mute voice");
            if (canvas.ForgedButton(IdMuteVoice, Slot(), voiceLabel, disabled: !canLocal, fontSize: 11f)) window.ToggleVoiceMuteSelected();
        }
    }

    /// <summary>
    /// The reason box with Warn, and under it the ban's length stepper with Ban.
    /// </summary>
    static void DrawBan(KitCanvas canvas, PlayersWindow window, HostPlayer? target, UiRect reasonR, float step, float s)
    {
        float gap = 8f * s, banW = 96f * s;
        var boxR = reasonR with { Width = reasonR.Width - banW - gap };
        string typed = MeitouDialogWidgets.DrawTextInput(canvas, IdReason, boxR, window.Reason, Loc.Tr("Reason"), s);
        if (typed != window.Reason) window.Reason = typed;

        var warnR = new UiRect(boxR.X + boxR.Width + gap, reasonR.Y, banW, reasonR.Height);
        if (canvas.ForgedButton(IdWarn, warnR, Loc.Tr("Warn"), disabled: !window.MayWarn, fontSize: 11f)) window.WarnSelected();

        var lengthR = new UiRect(reasonR.X, reasonR.Y + step, reasonR.Width - banW - gap, reasonR.Height);
        int delta = canvas.StepperPill(IdDuration, lengthR, window.DurationName, true, true, null, uppercase: false);
        if (delta != 0) window.StepDuration(delta);

        var banR = new UiRect(lengthR.X + lengthR.Width + gap, lengthR.Y, banW, lengthR.Height);
        if (canvas.ForgedButton(IdBan, banR, Loc.Tr("Ban"), disabled: target is not { IsHost: false }, danger: true, fontSize: 11f)) window.BanSelected();
    }

    /// <summary>
    /// The host's faction recovery: an unclaimed faction, a stepper, and Give for the player selected.
    /// </summary>
    static void DrawRecovery(KitCanvas canvas, PlayersWindow window, HostPlayer? target, UiRect rowR, float s)
    {
        float gap = 8f * s, giveW = 96f * s;
        var factionR = rowR with { Width = rowR.Width - giveW - gap };
        string label = Loc.Tr("Give a faction: {1}", window.Recovery.ChosenName);
        int delta = canvas.StepperPill(IdGiveFaction, factionR, label, true, true, null, uppercase: false);
        if (delta != 0) window.Recovery.Step(delta);

        var giveR = new UiRect(factionR.X + factionR.Width + gap, rowR.Y, giveW, rowR.Height);
        if (canvas.ForgedButton(IdGive, giveR, Loc.Tr("Give"), disabled: target is null, fontSize: 11f)) window.GiveSelected();
    }

    #endregion

    #region Bans

    /// <summary>
    /// The bans: the search box, the bans it finds (a click selecting one) and Unban.
    /// </summary>
    static void DrawBansColumn(KitCanvas canvas, PlayersWindow window, UiRect r, float s)
    {
        var searchR = MeitouServerPlate.DrawLabel(canvas, Loc.Tr("Bans"), r, s) with { Height = FieldHeight * s };
        string typed = MeitouDialogWidgets.DrawTextInput(canvas, IdSearch, searchR, window.Search, Loc.Tr("Search"), s);
        if (typed != window.Search) window.Search = typed;

        float fieldH = FieldHeight * s, gap = RowGap * s;
        var listR = new UiRect(r.X, searchR.Y + fieldH + gap, r.Width, r.Y + r.Height - (searchR.Y + fieldH + gap) - fieldH - gap);
        DrawBans(canvas, window, listR, s);

        var unbanR = new UiRect(r.X, r.Y + r.Height - fieldH, 120f * s, fieldH);
        if (canvas.ForgedButton(IdUnban, unbanR, Loc.Tr("Unban"), disabled: window.SelectedBan is null, fontSize: 11.5f)) window.UnbanSelected();
    }

    /// <summary>
    /// The bans the search finds: who over until when, why and by whom.
    /// </summary>
    static void DrawBans(KitCanvas canvas, PlayersWindow window, UiRect listR, float s)
    {
        var bans = window.Bans;
        canvas.Well(listR, 6f);
        if (bans.Count == 0)
        {
            canvas.DrawCenteredText(Loc.Tr("No bans."), listR, 12f * s, canvas.Tokens.GreyedBright);
            return;
        }

        var selected = window.SelectedBan;
        var (clicked, _) = MeitouDialogWidgets.DrawRowList(canvas, IdBans, BanRowScope, listR, bans.Count, RowHeight * s,
            i => bans[i].PlayerId == selected?.PlayerId, (i, rowR, on) => DrawBan(canvas, bans[i], rowR, on, s), s);

        if (clicked >= 0) window.SelectBan(bans[clicked].PlayerId);
    }

    /// <summary>
    /// One ban's row.
    /// </summary>
    static void DrawBan(KitCanvas canvas, HostBan ban, UiRect rowR, bool selected, float s)
    {
        string reason = ban.Reason.Length > 0 ? ban.Reason : Loc.Tr("no reason given");
        string meta = Loc.Tr("{1} · {2} · by {3}", PlayersWindow.Until(ban), reason, ban.ByName);
        MeitouDialogWidgets.DrawTwoLineRow(canvas, PlayersWindow.BanName(ban), meta, rowR, selected, s);
    }

    #endregion

    #region Warnings

    /// <summary>
    /// The warnings shown (<see cref="PlayersWindow.Warnings"/>) under their caption, the newest first.
    /// </summary>
    static void DrawWarnings(KitCanvas canvas, PlayersWindow window, UiRect r, float s)
    {
        var warnings = window.Warnings;
        var listR = MeitouServerPlate.DrawLabel(canvas, window.WarningsCaption, r, s);
        canvas.Well(listR, 6f);
        if (warnings.Count == 0)
        {
            canvas.DrawCenteredText(Loc.Tr("No warnings."), listR, 12f * s, canvas.Tokens.GreyedBright);
            return;
        }

        MeitouDialogWidgets.DrawRowList(canvas, IdWarnings, WarningRowScope, listR, warnings.Count, RowHeight * s, _ => false,
            (i, rowR, on) => DrawWarning(canvas, warnings[i], rowR, s), s);
    }

    /// <summary>
    /// One warning's row: who (marked while not confirmed) over when, why and by whom.
    /// </summary>
    static void DrawWarning(KitCanvas canvas, HostWarning w, UiRect rowR, float s)
    {
        string name = w.SeenUtcTicks == 0 ? Loc.Tr("{1} · not confirmed yet", PlayersWindow.WarnedName(w)) : PlayersWindow.WarnedName(w);
        string meta = Loc.Tr("{1} · {2} · by {3}", PlayersWindow.LocalTime(w.AtUtcTicks), w.Reason, w.ByName);
        MeitouDialogWidgets.DrawTwoLineRow(canvas, name, meta, rowR, false, s);
    }

    #endregion
}
