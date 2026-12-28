using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Data.World;
using Meitou.Game.DevTools;
using Meitou.Game.Rendering.Overlays;
using Meitou.Game.Ui;

namespace Meitou.Game.Editor;

/// <summary>
/// The level editor's "Fog Volumes" window (the original's <c>FogEditor</c>, docs/game/level-editor.md "Terrain fog"): the volumes by name, a type box
/// with Add and Del, and the chosen volume's name, distance, colour and shape. Choosing one opens the Transform window on its first handle; "Select next
/// face" (a block) and "Select other end" (a cylinder) go on to the next.
/// </summary>
sealed class LevelFogWindow(PlayerInterface player, LevelEditorPanel panel)
{
    #region Names

    /// <summary>
    /// The screen's id.
    /// </summary>
    internal const string Screen = "levelfog";

    /// <summary>
    /// The window's widgets, named as in the original's <c>Fog_Editor.layout</c>; the name line and the handle button are its data panel's.
    /// </summary>
    const string Root = "Root", Types = "types", AddButton = "add", RemoveButton = "remove", List = "listbox", Data = "data",
        NameLabel = "NameLabel", NameBox = "Name", HandleButton = "NextHandle";

    /// <summary>
    /// The value lines' widgets: each name with the line's number.
    /// </summary>
    const string LineLabel = "LineLabel", LineBar = "LineBar", LineBox = "LineBox";

    /// <summary>
    /// The actions the name box and a value box raise on Enter.
    /// </summary>
    const string NameSubmit = "fog-name", ValueSubmit = "fog-value";

    /// <summary>
    /// The window's size in layout pixels (at a 1080 line screen; the original's), and its top-left corner.
    /// </summary>
    internal static readonly Vector2 WindowSize = new(260, 420), WindowCorner = new(0, 84);

    /// <summary>
    /// The steps of a value's slider, and the most value lines a volume has (a cylinder's).
    /// </summary>
    const int SliderSteps = 1000, Lines = 6;

    /// <summary>
    /// The types Add makes, in the type box's order.
    /// </summary>
    static readonly FogFeatureType[] TypeOrder = [FogFeatureType.Block, FogFeatureType.Sphere, FogFeatureType.Beam];

    #endregion

    #region State

    /// <summary>
    /// The type Add makes, as its place in <see cref="TypeOrder"/>.
    /// </summary>
    int _type;

    /// <summary>
    /// The chosen volume's place in the list (null: none) and the number of its handle the Transform window was last opened on.
    /// </summary>
    int? _chosen;

    /// <summary>
    /// The chosen volume's handle the Transform window was last opened on.
    /// </summary>
    int _handle;

    /// <summary>
    /// The volumes' host side; null on a server's client.
    /// </summary>
    LevelEditorFog? Fog => panel.Services?.Fog;

    /// <summary>
    /// The window is open.
    /// </summary>
    internal bool Shown => player.FaithfulScreens.IsRegistered(Screen) && player.FaithfulScreens.IsOpen(Screen);

    /// <summary>
    /// The chosen volume; null for none.
    /// </summary>
    FogFeature? Chosen => _chosen is { } index && Fog is { } fog && index < fog.Volumes.Count ? fog.Volumes[index] : null;

    #endregion

    #region Lifetime

    /// <summary>
    /// The TERRAIN FOG button: opens the window, or closes it.
    /// </summary>
    internal void Toggle()
    {
        bool shown = Shown;
        panel.CloseTools();
        if (shown || Fog is null) return;

        if (!player.FaithfulScreens.IsRegistered(Screen)) player.FaithfulScreens.RegisterPanel(Screen, Layout());
        player.FaithfulScreens.Open(Screen);
    }

    /// <summary>
    /// Closes the window; nothing is chosen any more.
    /// </summary>
    internal void Close()
    {
        Choose(null);
        if (Shown) player.FaithfulScreens.Close(Screen);
    }

    /// <summary>
    /// Once a frame: the window's own X closed it, or the volumes are another world's.
    /// </summary>
    internal void Update()
    {
        if (_chosen is not null && (!Shown || Chosen is null)) Choose(null);
    }

    /// <summary>
    /// The window's layout: the original's <c>Fog_Editor.layout</c>, with the lines its code puts into the data panel.
    /// </summary>
    static MyGuiLayout Layout() => MyGuiReader.ParseLayout($"""
        <MyGUI type="Layout">
          <Widget type="Window" skin="Kenshi_WindowCX" position_real="0 0 0.135 0.39" layer="Window" name="{Root}">
            <Widget type="ComboBox" skin="Kenshi_ComboBox" position_real="0 0 0.51 0.065" name="{Types}"/>
            <Widget type="Button" skin="Kenshi_Button1" position_real="0.52 0 0.22 0.065" name="{AddButton}"/>
            <Widget type="Button" skin="Kenshi_Button1" position_real="0.75 0 0.25 0.065" name="{RemoveButton}"/>
            <Widget type="ListBox" skin="Kenshi_ListBox" position_real="0 0.07 1 0.33" name="{List}"/>
            <Widget type="Widget" skin="PanelEmpty" position_real="0 0.41 1 0.59" name="{Data}">
              {Label(NameLabel, 0)}
              {Box(NameBox, 0, "0.27", "0.72", 100, NameSubmit)}
              {string.Concat(Enumerable.Range(0, Lines).Select(Line))}
              <Widget type="Button" skin="Kenshi_Button1" position_real="0.01 0.875 0.98 0.115" name="{HandleButton}"/>
            </Widget>
          </Widget>
        </MyGUI>
        """);

    /// <summary>
    /// A value line: its label, slider and box.
    /// </summary>
    static string Line(int n) => $"""
        {Label(LineLabel + Number(n), n + 1)}
        <Widget type="ScrollBar" skin="Kenshi_ScrollBar" position_real="0.27 {Top(n + 1)} 0.48 0.115" name="{LineBar}{Number(n)}">
          <Property key="Range" value="{Number(SliderSteps + 1)}"/><Property key="MoveToClick" value="true"/><Property key="WheelPage" value="0"/>
        </Widget>
        {Box(LineBox + Number(n), n + 1, "0.76", "0.23", 8, ValueSubmit)}
        """;

    /// <summary>
    /// The label of the data panel's line <paramref name="line"/>.
    /// </summary>
    static string Label(string name, int line) => $"""
        <Widget type="TextBox" skin="Kenshi_TextboxStandardText" position_real="0.02 {Top(line)} 0.24 0.115" name="{name}">
          <Property key="TextAlign" value="Left VCenter"/><Property key="TextColour" value="{MyGuiColours.PanelInk}"/>
        </Widget>
        """;

    /// <summary>
    /// A text box on the data panel's line <paramref name="line"/> that raises <paramref name="submit"/> on Enter.
    /// </summary>
    static string Box(string name, int line, string left, string width, int length, string submit) => $"""
        <Widget type="EditBox" skin="Kenshi_EditBox" position_real="{left} {Top(line)} {width} 0.115" name="{name}">
          <Property key="MaxTextLength" value="{Number(length)}"/><Property key="TextAlign" value="Left VCenter"/>
          <Property key="SubmitAction" value="{submit}"/>
        </Widget>
        """;

    /// <summary>
    /// The top of the data panel's line <paramref name="line"/>, a share of the panel's height.
    /// </summary>
    static string Top(int line) => (line * 0.125f).ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>
    /// A number as the layout writes it.
    /// </summary>
    static string Number(int n) => n.ToString(CultureInfo.InvariantCulture);

    #endregion

    #region Values

    /// <summary>
    /// One value of a volume: its label, its range (the original's sliders), and how it is read and changed.
    /// </summary>
    sealed record Value(string Label, float Min, float Max, Func<FogFeature, float> Get, Func<FogFeature, float, FogFeature> With);

    /// <summary>
    /// The values every volume has: the distance the fog closes over, and its colour of 0 to 255.
    /// </summary>
    static readonly Value[] Common =
    [
        new("Distance", 0, 50000, f => f.Distance, (f, v) => f with { Distance = v }),
        new("Red", 0, 255, f => f.Colour.X * 255, (f, v) => f with { Colour = f.Colour with { X = v / 255 } }),
        new("Green", 0, 255, f => f.Colour.Y * 255, (f, v) => f with { Colour = f.Colour with { Y = v / 255 } }),
        new("Blue", 0, 255, f => f.Colour.Z * 255, (f, v) => f with { Colour = f.Colour with { Z = v / 255 } }),
    ];

    /// <summary>
    /// A sphere's and a cylinder's radius, and the distance a cylinder's and a block's rim fades over.
    /// </summary>
    static readonly Value Radius = new("Radius", 10, 10000, f => f.Radius, (f, v) => f with { Radius = v }),
        Edge = new("Edge", 0, 1000, f => f.Edge, (f, v) => f with { Edge = v });

    /// <summary>
    /// Each type's values in the window's order.
    /// </summary>
    static readonly Dictionary<FogFeatureType, Value[]> Values = new()
    {
        [FogFeatureType.Block] = [.. Common, Edge],
        [FogFeatureType.Sphere] = [.. Common, Radius],
        [FogFeatureType.Beam] = [.. Common, Radius, Edge],
    };

    #endregion

    #region Bindings

    /// <summary>
    /// The window's bindings: its place and size, the type box, the list and the chosen volume's lines.
    /// </summary>
    internal void Bind(UiBindings b)
    {
        if (Fog is not { } fog) return;

        float scale = player.UiScale;
        b.TemplateScale = scale;
        b.WindowPosition = WindowCorner * scale;
        b.Positions[Root] = new(0, 0, WindowSize.X * scale, WindowSize.Y * scale);
        b.Text[Root] = "Fog Volumes";
        b.Text[AddButton] = "Add";
        b.Text[RemoveButton] = "Del";

        b.Text[Types] = LevelEditorFog.TypeName(TypeOrder[_type]);
        b.Lists[Types] = [.. TypeOrder.Select((t, k) => new UiListItem(Number(k), LevelEditorFog.TypeName(t)))];
        b.SelectedItems[Types] = _type;

        b.Lists[List] = [.. fog.Volumes.Select((v, k) => new UiListItem(Number(k), v.Name))];
        b.SelectedItems[List] = _chosen ?? -1;
        foreach (string button in new[] { AddButton, RemoveButton, HandleButton })
        {
            b.Disabled.Remove(button);
            b.Actions[button] = button;
        }

        BindChosen(b);
    }

    /// <summary>
    /// The chosen volume's name, values and handle button; hidden with none chosen.
    /// </summary>
    void BindChosen(UiBindings b)
    {
        if (Chosen is not { } volume)
        {
            b.Hidden.Add(Data);
            return;
        }

        b.Text[NameLabel] = "Name";
        Write(b, NameBox, volume.Name);

        var values = Values[volume.Type];
        for (int n = 0; n < Lines; n++)
        {
            string i = Number(n);
            if (n < values.Length)
            {
                BindValue(b, i, values[n], values[n].Get(volume));
                continue;
            }

            b.Hidden.Add(LineLabel + i);
            b.Hidden.Add(LineBar + i);
            b.Hidden.Add(LineBox + i);
        }

        b.Text[HandleButton] = volume.Type == FogFeatureType.Block ? "Select next face" : "Select other end";
        if (volume.Type == FogFeatureType.Sphere) b.Hidden.Add(HandleButton);
    }

    /// <summary>
    /// A value line: the label, the slider's place and the number.
    /// </summary>
    void BindValue(UiBindings b, string line, Value value, float now)
    {
        b.Text[LineLabel + line] = value.Label;
        float step = MathF.Round((now - value.Min) / (value.Max - value.Min) * SliderSteps);
        player.FaithfulScreens.SetScroll(Screen, LineBar + line, Math.Clamp(step, 0, SliderSteps));
        Write(b, LineBox + line, now.ToString("0.#", CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Shows <paramref name="text"/> in a box, unless it is being typed in.
    /// </summary>
    void Write(UiBindings b, string box, string text)
    {
        b.Disabled.Remove(box);
        if (player.FaithfulScreens.Focus is { } f && f.Screen == Screen && f.Widget == box) return;

        player.FaithfulScreens.SetText(Screen, box, text);
    }

    #endregion

    #region Events

    /// <summary>
    /// A widget's event.
    /// </summary>
    internal void Action(MyGuiEvent e)
    {
        if (Fog is not { } fog) return;

        switch (e.Widget, e.Action)
        {
            case (Types, "select"):
                _type = int.Parse(e.Text, CultureInfo.InvariantCulture);
                break;
            case (List, "select"):
                Choose(int.Parse(e.Text, CultureInfo.InvariantCulture));
                break;
            case (AddButton, _):
                RecordFogEdit(fog, () =>
                {
                    Choose(fog.Add(TypeOrder[_type]));
                    player.FaithfulScreens.SetScroll(Screen, List, float.MaxValue);   // the new one is the last: the list keeps the offset in its range
                });
                break;
            case (RemoveButton, _) when _chosen is { } index && Chosen is not null:
                RecordFogEdit(fog, () =>
                {
                    Choose(null);
                    fog.Remove(index);
                });
                break;
            case (HandleButton, _) when Chosen is { } volume:
                Take((_handle + 1) % LevelEditorFog.Handles(volume.Type));
                break;
            case (NameBox, NameSubmit) when Chosen is { } named:
                RecordFogEdit(fog, () => fog.Set(_chosen!.Value, named with { Name = e.Text }));
                break;
            case (_, "scroll") or (_, ValueSubmit):
                ValueAction(fog, e);
                break;
        }
    }

    /// <summary>
    /// Runs a fog volume edit and records the before/after volume list in <see cref="LevelEditorPanel.History"/>.
    /// </summary>
    void RecordFogEdit(LevelEditorFog fog, Action edit, bool merge = false)
    {
        IReadOnlyList<FogFeature> before = [.. fog.Volumes];
        edit();
        panel.History.RecordFogChanged(before, [.. fog.Volumes], merge);
    }

    /// <summary>
    /// A slider moved or a number entered (kept within the slider's range, as in the original).
    /// </summary>
    void ValueAction(LevelEditorFog fog, MyGuiEvent e)
    {
        bool slider = e.Action == "scroll";
        string prefix = slider ? LineBar : LineBox;
        if (Chosen is not { } volume || !e.Widget.StartsWith(prefix, StringComparison.Ordinal)) return;
        if (!int.TryParse(e.Widget.AsSpan(prefix.Length), CultureInfo.InvariantCulture, out int n) || n >= Values[volume.Type].Length) return;

        var value = Values[volume.Type][n];
        float to = value.Min + (value.Max - value.Min) * e.Value / SliderSteps;
        if (!slider && !float.TryParse(e.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out to)) return;
        if (!float.IsFinite(to)) return;

        RecordFogEdit(fog, () => fog.Set(_chosen!.Value, value.With(volume, Math.Clamp(to, value.Min, value.Max))), merge: slider);
    }

    /// <summary>
    /// Chooses the volume at <paramref name="index"/> and takes its first handle, or lets go of the one chosen.
    /// </summary>
    internal void Choose(int? index)
    {
        if (index is null && _chosen is null) return;

        _chosen = index;
        if (index is not null)
        {
            Take(0);
            return;
        }

        if (panel.Transform.ShowsFog) panel.Transform.Close();
        if (player.FaithfulScreens.IsRegistered(Screen)) player.FaithfulScreens.ClearSelection(Screen, List);
    }

    /// <summary>
    /// Opens the Transform window on handle <paramref name="number"/> of the chosen volume.
    /// </summary>
    void Take(int number)
    {
        _handle = number;
        if (Fog is { } fog && _chosen is { } index) panel.Transform.Show(fog.Handle(index, number));
    }

    #endregion

    #region Outline

    /// <summary>
    /// The chosen block's edges over the picture, white and through everything, as the original's <c>debuglines</c>.
    /// </summary>
    internal void Draw(DebugOverlay o)
    {
        if (!Shown || Chosen is not { Type: FogFeatureType.Block } block) return;

        foreach (var (from, to) in block.Edges())
            if (DebugOverlays.Clip(from, to, player.ViewProjection, player.Width, player.Height) is var (a, b))
                o.Line(a.X, a.Y, b.X, b.Y, 1, Vector4.One);
    }

    #endregion
}
