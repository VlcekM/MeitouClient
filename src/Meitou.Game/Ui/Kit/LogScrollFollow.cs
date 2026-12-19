namespace Meitou.Game.Ui.Kit;

/// <summary>
/// How a log's scrolling view in the Meitou UI meets new lines (docs/game/ui-screens.md "Dialogue log"): scrolled to its end, or on its first
/// showing, it follows the newest line; scrolled back, the lines in view stay put. One per view.
/// </summary>
internal sealed class LogScrollFollow
{
    /// <summary>
    /// The view's furthest scroll as of its last frame (its newest line at the bottom).
    /// </summary>
    float _end;

    /// <summary>
    /// Keeps view <paramref name="id"/> on its newest line when its end moved (a line arrived, a filter changed) while it was scrolled to the old
    /// end; scrolled back, moves it up by <paramref name="droppedHeight"/>, the height of the oldest lines dropped since its last frame.
    /// </summary>
    public void Update(KitInput input, ulong id, float contentHeight, float viewHeight, float droppedHeight = 0f)
    {
        float end = MathF.Max(0f, contentHeight - viewHeight);
        bool atEnd = input.ScrollOffset(id) >= _end - 1f;

        if (atEnd && end != _end) input.SetScroll(id, end);
        else if (!atEnd && droppedHeight > 0f) input.MoveScroll(id, -droppedHeight);

        _end = end;
    }
}
