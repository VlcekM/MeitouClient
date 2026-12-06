using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Ui;
using Meitou.Simulation;

namespace Meitou.Game.Ui;

/// <summary>
/// The code mods' lines on the HUD's character panel (docs/modding.md "Character panel lines and job panel buttons",
/// <see cref="UiRegistration.AddCharacterPanelLines"/>): rows of <c>StatsText</c> after the game's stats lines, at their pitch (taller for larger
/// text) and in their columns (<see cref="PlayerInterface.TextColumns"/>), in the panel's list as it scrolls (<see cref="StatsTextScroll"/>); a
/// layout without <c>StatsText</c> (a UI mod's) gets none. A press runs the line shown for the character it was shown for.
/// </summary>
sealed class CharacterModLines(PlayerInterface player)
{
    /// <summary>
    /// The interface action a line's button runs (registered by Meitou's own extension); its argument is the line's index in <see cref="_shown"/>.
    /// </summary>
    internal const string Action = "character-mod";

    /// <summary>
    /// The registered key of <see cref="Action"/>, which the buttons name.
    /// </summary>
    const string LineAction = "meitou:" + Action;

    /// <summary>
    /// The stats labels' face (docs/game/ui-screens.md section 4: the painted face).
    /// </summary>
    const string LabelFont = "Kenshi_PaintedTextFont_Medium";

    /// <summary>
    /// The stats values' face, at the HUD's text size.
    /// </summary>
    const string ValueFont = "Kenshi_StandardFont_Medium";

    /// <summary>
    /// The smallest size, in pixels, of a line's text when the line asks for text smaller than the stats lines'
    /// (<see cref="UiCharacterLine.TextScale"/> below 1), which may go below the HUD's minimum text size.
    /// </summary>
    const float SmallestTextPixels = 8;

    /// <summary>
    /// The lines the panel last showed.
    /// </summary>
    IReadOnlyList<UiCharacterLine> _shown = [];

    /// <summary>
    /// The character <see cref="_shown"/> was laid out for, so a press after the panel changed characters does nothing.
    /// </summary>
    CharacterId _shownFor;

    /// <summary>
    /// Forgets the lines shown (the panel shows no character).
    /// </summary>
    internal void Clear() => _shown = [];

    /// <summary>
    /// Asks the mods for <paramref name="lead"/>'s lines (none without a mod that adds any, or without <c>StatsText</c>) and returns the height
    /// their rows take at the stats lines' pitch of <paramref name="row"/> pixels.
    /// </summary>
    internal float Fetch(List<UiControl> controls, CharacterSnapshot lead, float row)
    {
        Clear();
        if (!player.HasModCharacterLines || !controls.Any(c => c.Name == StatsTextScroll.Panel)) return 0;

        _shown = player.ModCharacterLines(lead);
        _shownFor = lead.Id;
        return _shown.Sum(line => RowHeight(line, row));
    }

    /// <summary>
    /// A line's row: the stats lines' pitch <paramref name="row"/>, as much taller as the line's text is larger (a divider's keeps the pitch).
    /// </summary>
    static float RowHeight(UiCharacterLine line, float row) => line.Divider ? row : row * Math.Max(1, line.TextScale);

    /// <summary>
    /// Adds the fetched lines (<see cref="Fetch"/>) in rows (<see cref="RowHeight"/> of <paramref name="row"/> pixels) across <c>StatsText</c>'s
    /// <paramref name="view"/> (<see cref="StatsTextScroll.Arrange"/>), the first <paramref name="top"/> below its top and each cut to it; values
    /// take the standard face at <paramref name="valuePixels"/> (a line with its own text size: <see cref="ScaleOf"/>).
    /// </summary>
    internal void AddContent(List<UiControl> controls, UiRect view, float top, float row, float valuePixels)
    {
        if (_shown.Count == 0 || controls.FirstOrDefault(c => c.Name == StatsTextScroll.Panel) is not { } host) return;

        // The stats lines' columns (DatapanelRows.Text), so the mods' values end where the stats values above them do.
        var clip = host.Clip?.Intersect(view) ?? view;
        var (left, width) = DatapanelRows.Text(view.Width);
        float y = view.Y + top;
        for (int k = 0; k < _shown.Count; k++)
        {
            var line = new UiRect(view.X + left, y, width, RowHeight(_shown[k], row));
            y += line.Height;
            if (line.Y >= clip.Y + clip.Height || line.Y + line.Height <= clip.Y) continue;

            AddLine(controls, k, line, valuePixels, clip);
        }
    }

    /// <summary>
    /// Line <paramref name="k"/>'s controls in <paramref name="row"/>: a divider's rule, or its icon, then one button across it, or its label and
    /// then its value as a button, over a bar or as text in the value column; the line style's colours over the panel's.
    /// </summary>
    void AddLine(List<UiControl> controls, int k, UiRect row, float valuePixels, UiRect clip)
    {
        var line = _shown[k];
        string name = "StatsText-mod-" + k.ToString(CultureInfo.InvariantCulture);
        if (line.Divider)
        {
            controls.Add(Rule(name + "-divider", row, UiLineStyle.Ink(line.Style?.Label) ?? player.StatLabelColour, clip));
            return;
        }

        float? scale = ScaleOf(line);
        float? minimum = MinimumOf(line);
        var valueFace = Face(ValueFont, scale is null ? valuePixels : null, minimum);
        var label = UiLineStyle.PlaceIcon(controls, name, line.Style, row, clip);
        string? labelInk = UiLineStyle.Ink(line.Style?.Label);
        if (line.Press is not null && line.Value is null)
        {
            controls.Add(Button(name + "-button", line.Label, line.Tooltip, k, label, valueFace, clip, labelInk) with { TextScale = scale });
            return;
        }

        // The stats lines' columns: the value from 35 % of the row, or after a longer label; when both do not fit, the label is cut.
        var (labelBox, column) = player.TextColumns(row, label.X, line.Label, line.Value ?? "", LabelFont, ValueFont, scale, minimum);
        string labelColour = labelInk ?? player.StatLabelColour;
        var labelText = Text(name + "-label", line.Label, line.Tooltip, labelBox, Face(LabelFont, null, minimum), "Left Top", labelColour, clip);
        controls.Add(labelText with { TextScale = scale });
        if (line.Value is { } value) AddValue(controls, name, k, line, value, column, valueFace, clip);
    }

    /// <summary>
    /// The <c>TextScale</c> a line's texts are drawn and measured at: none for the stats lines' size (the label the font resource's at the HUD's
    /// scale, the value the HUD's text size), else the interface scale times the line's, in both font resources.
    /// </summary>
    float? ScaleOf(UiCharacterLine line) => line.TextScale == 1 ? null : player.UiScale * line.TextScale;

    /// <summary>
    /// The smallest size a line's texts may take: <see cref="SmallestTextPixels"/> for one smaller than the stats lines', else none (the HUD's
    /// minimum text size).
    /// </summary>
    static float? MinimumOf(UiCharacterLine line) => line.TextScale < 1 ? SmallestTextPixels : null;

    /// <summary>
    /// Line <paramref name="k"/>'s value in <paramref name="column"/>: a button for a line with a press, else text over its bar or alone.
    /// </summary>
    void AddValue(List<UiControl> controls, string name, int k, UiCharacterLine line, string value, UiRect column,
        Dictionary<string, string> valueFace, UiRect? clip)
    {
        string? valueInk = UiLineStyle.Ink(line.Style?.Value);
        if (line.Press is not null)
        {
            controls.Add(Button(name + "-button", value, line.Tooltip, k, column, valueFace, clip, valueInk) with { TextScale = ScaleOf(line) });
            return;
        }

        if (line.Bar is { } fill) ProgressLine.Add(controls, player.UiResources, player.Width, player.Height, column, fill, name + "-bar-", clip);
        string align = line.Bar is null ? "Right Top" : "HCenter Top";
        var text = Text(name + "-value", value, line.Tooltip, column, valueFace, align, valueInk ?? Ink(), clip);
        controls.Add(text with { TextScale = ScaleOf(line) });
    }

    /// <summary>
    /// A divider's rule: a line across the middle of <paramref name="row"/>, one UI pixel thick, in <paramref name="colour"/> at half opacity.
    /// </summary>
    UiControl Rule(string name, UiRect row, string colour, UiRect? clip)
    {
        float thick = MathF.Max(1, MathF.Round(player.UiScale));
        var ink = MyGuiColours.Parse(colour, new Vector4(0.8f, 0.75f, 0.6f, 1)) with { W = 0.5f };
        var bounds = new UiRect(row.X, row.Y + MathF.Floor((row.Height - thick) / 2), row.Width, thick);
        return new(name, "Widget", bounds, "", "", "", true, new Dictionary<string, string>(), ink, Pickable: false, Clip: clip);
    }

    /// <summary>
    /// The text ink of the panel's lines (<c>Kenshi_TextboxStandardText</c>'s, as the game's stats values).
    /// </summary>
    string Ink() => MyGuiColours.TemplateInk(player.UiResources, "Kenshi_TextboxStandardText");

    /// <summary>
    /// A font face: its name, its size in pixels (8 at least; null: the font resource's) and the smallest size it may take instead of the HUD's
    /// minimum text size (null: that minimum).
    /// </summary>
    static Dictionary<string, string> Face(string font, float? pixels, float? minimum)
    {
        var face = new Dictionary<string, string> { ["FontName"] = font };
        if (pixels is { } size) face["FontPixels"] = Math.Max(8, (int)MathF.Round(size)).ToString(CultureInfo.InvariantCulture);
        if (minimum is { } least) face[UiPainter.MinimumTextProperty] = least.ToString(CultureInfo.InvariantCulture);
        return face;
    }

    /// <summary>
    /// A text box as the stats lines draw theirs, a mouse target only with a tooltip.
    /// </summary>
    static UiControl Text(string name, string text, string? tooltip, UiRect bounds, Dictionary<string, string> face, string align, string colour,
        UiRect? clip)
    {
        var properties = new Dictionary<string, string>(face) { ["TextAlign"] = align, ["TextColour"] = colour };
        AddTooltip(properties, tooltip);
        return new(name, "TextBox", bounds, Loc.Tr(text), "", "Kenshi_TextboxStandardText", true, properties, Vector4.Zero,
            Pickable: tooltip is { Length: > 0 }, Clip: clip);
    }

    /// <summary>
    /// A button in <paramref name="bounds"/> (inset a pixel above and below, as the HUD's button lines) running line <paramref name="k"/>: the
    /// game's neutral button with its caption in the panel's main colour (or <paramref name="ink"/>).
    /// </summary>
    static UiControl Button(string name, string caption, string? tooltip, int k, UiRect bounds, Dictionary<string, string> face, UiRect? clip,
        string? ink)
    {
        var properties = new Dictionary<string, string>(face) { ["TextAlign"] = "Center", ["TextColour"] = ink ?? PlayerInterface.MainColour };
        AddTooltip(properties, tooltip);
        var inset = bounds with { Y = bounds.Y + 1, Height = bounds.Height - 2 };
        return new(name, "Button", inset, Loc.Tr(caption), LineAction, "Kenshi_Button1Skin", true, properties, Vector4.Zero, Pickable: true,
            Argument: k.ToString(CultureInfo.InvariantCulture), Clip: clip);
    }

    /// <summary>
    /// The line's tooltip (the HUD's Fixed tooltip) on <paramref name="properties"/>; nothing for none.
    /// </summary>
    static void AddTooltip(Dictionary<string, string> properties, string? tooltip)
    {
        if (tooltip is not { Length: > 0 }) return;

        foreach (var pair in UiTooltips.TextProperties(Loc.Tr(tooltip), "fixed")) properties[pair.Key] = pair.Value;
    }

    /// <summary>
    /// A press of line <paramref name="argument"/> (its index): runs it with the click sound while the panel still shows the character it was laid
    /// out for.
    /// </summary>
    internal void Press(string argument)
    {
        if (!int.TryParse(argument, NumberStyles.Integer, CultureInfo.InvariantCulture, out int k) || (uint)k >= (uint)_shown.Count) return;
        if (player.Lead()?.Id != _shownFor || _shown[k].Press is not { } press) return;

        player.InterfaceSounds.Sound("General_Click");
        press();
    }
}
