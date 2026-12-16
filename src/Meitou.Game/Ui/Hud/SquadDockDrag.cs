using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Ui.Kit;
using Meitou.Simulation;
using Meitou.Simulation.Factions;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// A squad dock portrait dragged onto another to reorder the squad (#2672), as in the squads window: let go over a member it goes in at that
/// member's place, with Shift the two swap (<see cref="MoveToSquadCommand"/>, so it works for every seat in a session of several players). The press
/// becomes a drag past <see cref="PlayerInterface.DragThreshold"/>; the tiles' clicks are untouched (a drag let go on another tile is no click).
/// </summary>
internal sealed class SquadDockDrag
{
    /// <summary>
    /// The member whose portrait is held; null when none is.
    /// </summary>
    CharacterId? _held;

    /// <summary>
    /// Where the press began.
    /// </summary>
    Vector2 _from;

    /// <summary>
    /// Whether the pointer has gone past the drag threshold since the press: the press is a drag, not a click.
    /// </summary>
    bool _moved;

    /// <summary>
    /// The held member's portrait picture (atlas and its rectangle), kept from its tile for the copy following the pointer.
    /// </summary>
    (SampledTexture Texture, Vector4 Uv)? _picture;

    /// <summary>
    /// Whether a portrait is pressed or dragged: the dock is drawn live, not replayed from its cache, until the button is let go.
    /// </summary>
    public bool Active => _held is not null;

    /// <summary>
    /// Whether <paramref name="id"/>'s portrait is the one being dragged (drawn faded in its place).
    /// </summary>
    public bool Drags(CharacterId id) => _moved && _held == id;

    /// <summary>
    /// The start of a frame's tiles: marks the press a drag once the pointer is past the threshold. A press whose release the dock did not see
    /// (let go while it was not drawn) ends unmade.
    /// </summary>
    public void Track(KitInput input)
    {
        if (_held is null) return;

        if (!input.LeftDown && !input.LeftJustReleased)
        {
            Cancel();
            return;
        }

        if (Vector2.Distance(_from, input.Pointer) >= PlayerInterface.DragThreshold) _moved = true;
    }

    /// <summary>
    /// The left button pressed on <paramref name="id"/>'s tile at <paramref name="at"/>.
    /// </summary>
    public void Press(CharacterId id, Vector2 at)
    {
        _held = id;
        _from = at;
        _moved = false;
        _picture = null;
    }

    /// <summary>
    /// Keeps the held member's portrait picture from its tile.
    /// </summary>
    public void Picture(CharacterId id, SampledTexture? texture, Vector4 uv)
    {
        if (_held != id || texture is not { } tex) return;

        _picture = (tex, uv);
    }

    /// <summary>
    /// Ends the press without a move (the dock hidden or emptied).
    /// </summary>
    public void Cancel()
    {
        _held = null;
        _moved = false;
        _picture = null;
    }

    /// <summary>
    /// Marks <paramref name="frame"/>, the picture of <paramref name="id"/>'s portrait, as where the dragged member goes when the pointer is over
    /// its tile's <paramref name="hit"/> rectangle (the one a drop finds it by): a light rim all round and a soft wash over the picture.
    /// </summary>
    public void DrawDropMark(KitCanvas canvas, CharacterId id, UiRect hit, UiRect frame)
    {
        if (!_moved || _held == id || !hit.Contains(canvas.Input.Pointer.X, canvas.Input.Pointer.Y)) return;

        var light = canvas.Tokens.BrassLight;
        float radius = canvas.Tokens.RadiusPortrait * canvas.Scale;
        canvas.Renderer.Rect(frame, light with { W = 0.16f }, radius, light with { W = 0.95f }, 2f * canvas.Scale);
    }

    /// <summary>
    /// Draws the dragged portrait following the pointer, <paramref name="frame"/> sized.
    /// </summary>
    public void DrawGhost(KitCanvas canvas, Vector2 frame)
    {
        if (!_moved || _picture is not { } picture) return;

        var pointer = canvas.Input.Pointer;
        var r = new UiRect(pointer.X - frame.X * 0.5f, pointer.Y - frame.Y * 0.5f, frame.X, frame.Y);
        var rim = canvas.Tokens.BrassLight;
        canvas.Renderer.Texture(picture.Texture, r, picture.Uv, new Vector4(1f, 1f, 1f, 0.85f), canvas.Tokens.RadiusPortrait * canvas.Scale,
            flipV: true, border: rim, borderWidth: 1.5f * canvas.Scale);
    }

    /// <summary>
    /// The button let go: a drag over another member's portrait (<paramref name="target"/>) moves the held member to its place in
    /// <paramref name="player"/>'s squad that holds both, or swaps the two with Shift. Ends the press either way.
    /// </summary>
    public void Release(PlayerInterface player, CharacterId? target, bool shift)
    {
        var held = _held;
        bool moved = _moved;
        Cancel();
        if (!moved || held is not { } id || target is not { } onto || onto == id) return;

        var squad = player.Session.CurrentSnapshot.PlayerSquads.FirstOrDefault(s => s.Members.Contains(id) && s.Members.Contains(onto));
        if (squad is null) return;

        // The place in the squad's member list as the snapshot shows it, nearer the command's count than the dock's, which leaves out members
        // not in the world
        int index = squad.Members.ToList().IndexOf(onto);
        player.Say(new MoveToSquadCommand(id, squad.Id, index, shift) { Tick = player.Session.CommandTick });
    }
}
