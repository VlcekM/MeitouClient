using System.Globalization;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Production;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Right-edge collapsible native Meitou Outpost / Owned-Town card (sits above <see cref="CommandDock"/>).
/// Shows inline editable town name (<see cref="RenameTown"/>), town tier tag, collapse toggle, <c>Open to public</c> tickbox (<see cref="SetTownPublic"/>),
/// Research / Power / Battery charge progress meters, and <c>AddTownPanelLines</c> mod lines.
/// </summary>
internal sealed class OutpostDock
{
    #region Constants & Fields

    /// <summary>
    /// Expanded logical width of the outpost card.
    /// </summary>
    const float ExpandedWidth = 266f;

    /// <summary>
    /// Collapsed logical width of the outpost card.
    /// </summary>
    const float CollapsedWidth = 214f;

    /// <summary>
    /// Live screen-space bounding rectangle of the outpost card.
    /// </summary>
    public UiRect LastBounds { get; private set; }

    /// <summary>
    /// The town the meters show (<see cref="KitMotion.ShownSubject{T}"/>): its number and place, as owned-property towns share number 0, and the
    /// world, as a load can give the same number again.
    /// </summary>
    KitMotion.ShownSubject<(int Number, System.Numerics.Vector3 Position, int World)> _shownTown;

    #endregion

    #region Entry Point

    /// <summary>
    /// Draws the outpost card when the camera is within a player outpost or owned-property town.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, HudDockPlacement placement, float viewportW, float viewportH, float baseScale)
    {
        if (!placement.Visible)
        {
            _shownTown.Hide();
            return;
        }

        var town = player.TownPanel.ActiveTown();
        if (town is null)
        {
            _shownTown.Hide();
            LastBounds = default;
            return;
        }

        float prevScale = canvas.Scale;
        float s = baseScale * placement.Scale;
        canvas.Scale = s;

        bool own = town.Number > 0 && town.Owner == player.Session.World.Player.Faction;
        var modLines = player.HasModTownLines ? player.ModTownLines(town, own, player.Session.CurrentSnapshot) : [];

        float bodyH = placement.Collapsed ? 0f : (140f + modLines.Count * 18f);
        float logicalW = placement.Collapsed ? CollapsedWidth : ExpandedWidth;
        float logicalH = (placement.Collapsed ? 36f : 44f) + bodyH;

        var bounds = placement.ResolveRect(viewportW, viewportH, logicalW, logicalH, baseScale);
        LastBounds = bounds;
        canvas.Input.RegisterHitArea(bounds);

        canvas.Plate(bounds);

        float padX = 13f * s;
        float padY = (placement.Collapsed ? 7f : 10f) * s;
        float x = bounds.X + padX;
        float w = bounds.Width - padX * 2f;
        float y = bounds.Y + padY;

        // Header: inline editable name + tier tag + collapse toggle
        float toggleSz = 22f * s;
        var toggleR = new UiRect(x + w - toggleSz, y, toggleSz, toggleSz);
        if (canvas.ForgedButton(KitMotion.Id(0x401u), toggleR, placement.Collapsed ? "+" : "-", fontSize: 12f, uppercase: false))
            placement.Collapsed = !placement.Collapsed;

        string tier = own ? Loc.Tr("Tier {1}", Math.Max(1, town.Level)) : Loc.Tr("Owned");
        float tierW = canvas.Renderer.MeasureText(tier, 11f * s, 0.5f * s, uppercase: true);
        float nameW = MathF.Max(40f * s, w - toggleSz - tierW - 14f * s);
        var nameR = new UiRect(x, y, nameW, toggleSz);
        if (canvas.EditableLabel(KitMotion.Id(0x402u), nameR, town.Name, own, fontSize: 13.5f) is { Length: > 0 } renamed)
            player.Say(new RenameTown(town.Number, renamed) { Tick = player.Session.World.Tick });

        canvas.Renderer.DrawText(tier, x + nameW + 6f * s, y + (toggleSz - canvas.Renderer.LineHeight(11f * s)) * 0.5f,
            11f * s, canvas.Tokens.BrassLight, 0.5f * s, uppercase: true);

        if (placement.Collapsed)
        {
            _shownTown.Hide();
            canvas.Scale = prevScale;
            return;
        }

        y += toggleSz + 8f * s;

        // Open to public tickbox row
        float checkRowH = 22f * s;
        float tickW = 22f * s, tickH = 21f * s;
        canvas.Renderer.DrawText(Loc.Tr("Open to public"), x, y + (checkRowH - canvas.Renderer.LineHeight(12f * s)) * 0.5f,
            12f * s, own ? canvas.Tokens.Main : canvas.Tokens.GreyedBright);
        var tickR = new UiRect(x + w - tickW, y, tickW, tickH);
        if (own && canvas.TickBox(KitMotion.Id(0x403u), tickR, town.Public))
            player.Say(new SetTownPublic(town.Number, !town.Public) { Tick = player.Session.World.Tick });
        else if (!own)
            canvas.TickBox(KitMotion.Id(0x404u), tickR, town.Public);
        y += checkRowH + 7f * s;

        int world = System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(player.Session.World);
        using (canvas.Motion.SnapBars(_shownTown.Show((town.Number, town.Position, world))))
        {
            // Research meter: a research takes game hours, so the bar alone barely moves; the percentage shows it advancing.
            var research = player.Session.CurrentSnapshot.Research.Queue;
            float resFrac = research.Count > 0 ? Math.Clamp(research[0].Progress, 0f, 1f) : 0f;
            string resVal = research.Count > 0
                ? string.Format(CultureInfo.InvariantCulture, "{0}  {1:0.0}%", research[0].Name, resFrac * 100f)
                : Loc.Tr("None");
            DrawMeter(canvas, KitMotion.Id(0x410u, 0), x, ref y, w, Loc.Tr("Research"), resVal, resFrac, s);

            // Power meter
            var p = town.Power;
            float powFrac = p.Demand > 0 ? Math.Clamp(p.Generated / p.Demand, 0f, 1f) : (p.Generated > 0 ? 1f : 0f);
            string powVal = string.Format(CultureInfo.InvariantCulture, "{0}/{1}", (int)p.Generated, (int)p.Demand);
            DrawMeter(canvas, KitMotion.Id(0x410u, 1), x, ref y, w, Loc.Tr("Power"), powVal, powFrac, s);

            // Battery charge meter
            float batFrac = p.Capacity > 0 ? Math.Clamp(p.Charge / p.Capacity, 0f, 1f) : 0f;
            string batCore = string.Format(CultureInfo.InvariantCulture, "{0}/{1}", (int)p.Charge, (int)p.Capacity);
            string batVal = p.Charging > 0 ? batCore + " >>" : p.Draining > 0 ? "<< " + batCore : batCore;
            DrawMeter(canvas, KitMotion.Id(0x410u, 2), x, ref y, w, Loc.Tr("Battery charge"), batVal, batFrac, s);
        }

        // Mod-added town panel lines (AddTownPanelLines)
        for (int i = 0; i < modLines.Count; i++)
        {
            var ml = modLines[i];
            var lineR = new UiRect(x, y, w, 16f * s);
            if (ml.Press is not null)
            {
                if (canvas.ForgedButton(KitMotion.Id(0x420u, i), lineR, string.IsNullOrEmpty(ml.Value) ? ml.Label : $"{ml.Label}: {ml.Value}",
                    fontSize: 10.5f, uppercase: false, tooltip: ml.Tooltip))
                {
                    ml.Press();
                }
            }
            else
            {
                canvas.KeyValueRow(lineR, ml.Label, ml.Value ?? "", fontSize: 11.5f, tooltip: ml.Tooltip);
            }

            y += 18f * s;
        }

        canvas.Scale = prevScale;
    }

    /// <summary>
    /// Draws one labelled outpost meter (top key/value row + 9px Kenshi progress bar).
    /// </summary>
    static void DrawMeter(KitCanvas canvas, ulong id, float x, ref float y, float w, string label, string value, float frac, float s)
    {
        canvas.KeyValueRow(new UiRect(x, y, w, 15f * s), label, value, fontSize: 11.5f);
        y += 17f * s;
        canvas.ProgressBar(id, new UiRect(x, y, w, 9f * s), frac);
        y += 15f * s;
    }

    #endregion
}
