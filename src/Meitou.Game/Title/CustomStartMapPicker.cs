using System.Numerics;
using Meitou.Content;
using Meitou.Data.Gameplay;
using Meitou.Data.Ui;
using Meitou.Data.World;
using Meitou.Game.Ui;
using Meitou.Game.Ui.Kit;
using Meitou.Simulation.Navigation;

namespace Meitou.Game.Title;

/// <summary>
/// The custom start's map (<see cref="MeitouCustomStartPanel"/>): the world map (<c>GUI_Map.dds</c>) with the towns, panned by dragging and zoomed
/// with the wheel; a click picks a place, which is checked for open ground (<see cref="OpenGround"/>) and taken as the squad's start place
/// (<see cref="CustomStart.Position"/>) only when it passes.
/// </summary>
internal sealed class CustomStartMapPicker
{
    #region Choice

    /// <summary>
    /// The map's pan and zoom.
    /// </summary>
    readonly UiMapView _view = new() { FitWhole = true, MaxZoom = 24 };

    /// <summary>
    /// The place last clicked, checked into <see cref="_problem"/>; null before the first click.
    /// </summary>
    Vector2? _candidate;

    /// <summary>
    /// What makes <see cref="_candidate"/> no place to start.
    /// </summary>
    OpenGroundProblem _problem;

    /// <summary>
    /// The start place taken (world X/Z); null: the start town is used.
    /// </summary>
    public Vector2? Place { get; private set; }

    /// <summary>
    /// Whether the map is shown in place of the panel's controls.
    /// </summary>
    public bool IsOpen { get; private set; }

    /// <summary>
    /// Shows the map, marking the place taken.
    /// </summary>
    public void Open()
    {
        IsOpen = true;
        _candidate = Place;
        _problem = OpenGroundProblem.None;
        if (Place is { } place) _view.CentreOn(WorldMap.MapPoint(new Vector3(place.X, 0, place.Y)));
    }

    /// <summary>
    /// Drops the place taken, so the start town is used again.
    /// </summary>
    public void Clear() => Place = null;

    /// <summary>
    /// The place taken as coordinates; null when there is none.
    /// </summary>
    public string? PlaceName() => Place is { } place ? WorldMap.FormatCoords(place.X, place.Y) : null;

    #endregion

    #region Drawing

    /// <summary>
    /// Stable widget ids for <see cref="KitInput"/>.
    /// </summary>
    static readonly ulong IdCancel = KitMotion.Id(0x84E1u);
    static readonly ulong IdUse = KitMotion.Id(0x84E2u);

    /// <summary>
    /// The town marker's size in pixels at scale 1.
    /// </summary>
    const float TownDot = 6;

    /// <summary>
    /// Draws the map over <paramref name="r"/>, a hint above it and the check's verdict with Cancel and Use this place below.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        float hintH = 22f * s;
        float barH = 30f * s;
        float gap = 6f * s;
        float hintPx = 11.5f * s;
        string hint = Loc.Tr("Click the map to pick where the squad starts. Drag to pan, scroll to zoom.");
        canvas.Renderer.DrawText(canvas.Renderer.FitText(hint, r.Width - 4f * s, hintPx), r.X + 2f * s, r.Y + 3f * s, hintPx,
            canvas.Tokens.GreyedBright);

        var frame = new UiRect(r.X, r.Y + hintH, r.Width, MathF.Max(40f * s, r.Height - hintH - barH - gap));
        canvas.Well(frame, 4f);
        var viewport = new UiRect(frame.X + 3f * s, frame.Y + 3f * s, frame.Width - 6f * s, frame.Height - 6f * s);
        HandleInput(canvas, viewport, s);
        DrawMap(canvas, player, viewport, s);

        DrawBar(canvas, new UiRect(r.X, frame.Y + frame.Height + gap, r.Width, barH), s);
    }

    /// <summary>
    /// The map image, the towns and the place last clicked, clipped to <paramref name="viewport"/>.
    /// </summary>
    void DrawMap(KitCanvas canvas, PlayerInterface player, UiRect viewport, float s)
    {
        var image = _view.ImageBounds(viewport);
        canvas.Renderer.PushClip(viewport);
        if (player.UiTextures?.TryGetTextureSampled("GUI_Map.dds") is { } map)
            canvas.Renderer.Texture(map.Sampled, image, new Vector4(0f, 0f, 1f, 1f), Vector4.One);
        else
            canvas.Renderer.Rect(image, UiTokens.Hex(0x28211b, 1f));

        DrawTowns(canvas, player, image, s);
        if (_candidate is { } place) DrawMarker(canvas, ScreenOf(image, place), _problem == OpenGroundProblem.None, s);
        canvas.Renderer.PopClip();
    }

    /// <summary>
    /// A dot for each town and village, its name as the tooltip.
    /// </summary>
    static void DrawTowns(KitCanvas canvas, PlayerInterface player, UiRect image, float s)
    {
        if (player.PopulationOf?.Invoke() is not { } population) return;

        float size = TownDot * s;
        var pointer = canvas.Input.Pointer;
        foreach (var site in population.Sites)
        {
            if (site.Town.Type is not (TownType.Town or TownType.Village)) continue;

            var at = ScreenOf(image, new Vector2(site.Position.X, site.Position.Z));
            var dot = new UiRect(at.X - size * 0.5f, at.Y - size * 0.5f, size, size);
            canvas.Renderer.Rect(dot, canvas.Tokens.BrassLight, size * 0.5f, new Vector4(0f, 0f, 0f, 0.8f), 1f);
            if (!dot.Contains(pointer.X, pointer.Y)) continue;

            canvas.Input.HoveredTooltip = site.Town.Name;
            canvas.Input.HoveredRect = dot;
        }
    }

    /// <summary>
    /// A ring with a cross at <paramref name="at"/>, in good ink for open ground and bad ink for a refused place.
    /// </summary>
    static void DrawMarker(KitCanvas canvas, Vector2 at, bool good, float s)
    {
        var ink = good ? canvas.Tokens.Good : canvas.Tokens.BadBright;
        float size = 14f * s;
        float line = 2f * s;
        canvas.Renderer.Rect(new UiRect(at.X - size * 0.5f, at.Y - size * 0.5f, size, size), Vector4.Zero, size * 0.5f, ink, line);
        canvas.Renderer.Rect(new UiRect(at.X - size, at.Y - line * 0.5f, size * 2f, line), ink);
        canvas.Renderer.Rect(new UiRect(at.X - line * 0.5f, at.Y - size, line, size * 2f), ink);
    }

    /// <summary>
    /// The verdict on the place last clicked, then Cancel and Use this place (only for open ground).
    /// </summary>
    void DrawBar(KitCanvas canvas, UiRect r, float s)
    {
        float btnW = 130f * s;
        float gap = 6f * s;
        var useR = new UiRect(r.X + r.Width - btnW, r.Y, btnW, r.Height);
        var cancelR = new UiRect(useR.X - gap - btnW, r.Y, btnW, r.Height);
        bool good = _candidate is not null && _problem == OpenGroundProblem.None;

        var textR = new UiRect(r.X + 2f * s, r.Y, cancelR.X - gap - r.X - 2f * s, r.Height);
        float px = 11.5f * s;
        string verdict = canvas.Renderer.FitText(Verdict(), textR.Width, px);
        var ink = _candidate is null
            ? canvas.Tokens.GreyedBright
            : good
                ? canvas.Tokens.Good
                : canvas.Tokens.BadBright;
        canvas.Renderer.DrawText(verdict, textR.X, textR.Y + (textR.Height - canvas.Renderer.LineHeight(px)) * 0.5f, px, ink);

        if (canvas.ForgedButton(IdCancel, cancelR, Loc.Tr("Cancel"), fontSize: 11.5f)) IsOpen = false;
        if (!canvas.ForgedButton(IdUse, useR, Loc.Tr("Use this place"), disabled: !good, fontSize: 11.5f)) return;

        Place = _candidate;
        IsOpen = false;
    }

    /// <summary>
    /// The place last clicked and what the check found there.
    /// </summary>
    string Verdict()
    {
        if (_candidate is not { } place) return Loc.Tr("No place picked yet.");

        string coords = WorldMap.FormatCoords(place.X, place.Y);
        return _problem switch
        {
            OpenGroundProblem.OffMap => Loc.Tr("{1}: too near the edge of the world.", coords),
            OpenGroundProblem.DeepWater => Loc.Tr("{1}: deep water.", coords),
            OpenGroundProblem.Enclosed => Loc.Tr("{1}: shut in by cliffs; the squad could not walk out.", coords),
            _ => Loc.Tr("{1}: open ground.", coords),
        };
    }

    /// <summary>
    /// The screen point of world X/Z <paramref name="world"/> on the map image drawn in <paramref name="image"/>.
    /// </summary>
    static Vector2 ScreenOf(UiRect image, Vector2 world)
    {
        var normalized = WorldMap.MapPoint(new Vector3(world.X, 0, world.Y));
        return new Vector2(image.X + normalized.X * image.Width, image.Y + normalized.Y * image.Height);
    }

    #endregion

    #region Input

    /// <summary>
    /// The map's widget id for <see cref="KitInput"/>.
    /// </summary>
    static readonly ulong IdMap = KitMotion.Id(0x84E0u);

    /// <summary>
    /// How far the pointer may move between press and release for a click rather than a drag, in pixels at scale 1.
    /// </summary>
    const float ClickSlop = 4;

    /// <summary>
    /// The pointer at the last frame of a drag on the map; null when the map is not held.
    /// </summary>
    Vector2? _dragLast;

    /// <summary>
    /// How far the pointer has moved since the map was pressed.
    /// </summary>
    float _dragged;

    /// <summary>
    /// The game install whose heightmap the check reads, found on the first check.
    /// </summary>
    GameInstall? _install;

    /// <summary>
    /// Zooms on the wheel, pans while the map is dragged, and checks the place under a click (a press and release that barely moved).
    /// </summary>
    void HandleInput(KitCanvas canvas, UiRect viewport, float s)
    {
        var input = canvas.Input;
        var pointer = input.Pointer;
        float wheel = input.ConsumeWheel(viewport);
        if (MathF.Abs(wheel) > 0.001f) _view.ZoomAt(viewport, pointer, MathF.Pow(1.25f, wheel));

        var (_, pressed, clicked, _, _) = input.Interact(IdMap, viewport, silent: true);
        if (pressed) Drag(viewport, pointer);
        else _dragLast = null;

        if (clicked && _dragged <= ClickSlop * MathF.Max(1f, s)) Pick(_view.At(viewport, pointer));
        if (!pressed) _dragged = 0;
    }

    /// <summary>
    /// Pans the map by the pointer's move since the last frame of the drag.
    /// </summary>
    void Drag(UiRect viewport, Vector2 pointer)
    {
        if (_dragLast is { } last)
        {
            var delta = pointer - last;
            _view.Pan(viewport, delta);
            _dragged += delta.Length();
        }

        _dragLast = pointer;
    }

    /// <summary>
    /// Takes the world place at map point <paramref name="normalized"/> (0..1 each way) as the candidate and checks it.
    /// </summary>
    void Pick(Vector2 normalized)
    {
        var place = normalized * (2f * WorldLayout.HalfWorldSize) - new Vector2(WorldLayout.HalfWorldSize);
        _candidate = place;
        _problem = Check(place);
    }

    /// <summary>
    /// <see cref="OpenGround.Check"/> on the heightmap's samples round <paramref name="place"/>; a place on the map passes when the game install is
    /// not found (the game could not start then either).
    /// </summary>
    OpenGroundProblem Check(Vector2 place)
    {
        if (!OpenGround.OnMap(place)) return OpenGroundProblem.OffMap;
        if ((_install ??= GameInstall.Locate()) is not { } install) return OpenGroundProblem.None;

        using var heightmap = TerrainHeightmap.Open(install);
        var (column, row, side) = OpenGround.Window(place);
        var ground = new GroundHeights(heightmap.ReadWindow(column, row, side, side));
        return OpenGround.Check(ground.HeightAt, place);
    }

    #endregion
}
