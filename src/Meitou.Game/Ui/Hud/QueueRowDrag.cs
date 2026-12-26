using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Drag-to-reorder of a Meitou queue list (the command dock's jobs, the overview's crafting and research queues): a row held and moved a few
/// pixels lifts and follows the pointer, the other rows slide aside to open the slot it will land in, and on release the move goes out once.
/// Rows glide to their places, keyed by <typeparamref name="TRow"/>, and the dropped order is held until the snapshot shows the move, so nothing
/// jumps back while the command is on its way. The queue belongs to a <typeparamref name="TOwner"/>; another owner starts the drag over.
/// </summary>
internal sealed class QueueRowDrag<TOwner, TRow>(IEqualityComparer<TRow>? rowComparer = null)
    where TRow : notnull
{
    /// <summary>
    /// Logical pixels the pointer must move with a row held before the row lifts (a plain click does not).
    /// </summary>
    const float LiftDistance = 4f;

    /// <summary>
    /// Time constant (seconds) of a row's glide to its slot.
    /// </summary>
    const float SlideTau = 0.05f;

    /// <summary>
    /// Seconds the dropped order is shown at most while the snapshot does not show the move yet.
    /// </summary>
    const float PendingSeconds = 1.5f;

    /// <summary>
    /// The owner of the queue the drag is in.
    /// </summary>
    TOwner? _owner;

    /// <summary>
    /// The row held down (-1: none), lifted or not yet.
    /// </summary>
    int _held = -1;

    /// <summary>
    /// The pointer's height when the row was held down.
    /// </summary>
    float _heldY;

    /// <summary>
    /// The pointer's height over the held row's top, kept while it follows the pointer.
    /// </summary>
    float _grabDy;

    /// <summary>
    /// The lifted row (-1: none).
    /// </summary>
    int _from = -1;

    /// <summary>
    /// The slot the lifted row lands in when dropped now.
    /// </summary>
    int _target = -1;

    /// <summary>
    /// The queue as it was at the last drop, until the snapshot shows the move (null: no move pending).
    /// </summary>
    TRow[]? _pending;

    /// <summary>
    /// The pending move's source row.
    /// </summary>
    int _pendingFrom;

    /// <summary>
    /// The pending move's destination row.
    /// </summary>
    int _pendingTo;

    /// <summary>
    /// When (<see cref="KitMotion.Time"/>) the pending move was dropped.
    /// </summary>
    float _pendingSince;

    /// <summary>
    /// Each shown row's height under the queue's top, easing to its slot.
    /// </summary>
    readonly Dictionary<TRow, float> _ys = new(rowComparer);

    /// <summary>
    /// Whether a row was still gliding last frame.
    /// </summary>
    bool _gliding;

    /// <summary>
    /// Whether the queue is being dragged or still settling: a cached panel is not replayed meanwhile.
    /// </summary>
    public bool Busy => _held >= 0 || _pending is not null || _gliding;

    /// <summary>
    /// The lifted row (-1: none).
    /// </summary>
    public int Lifted => _from;

    /// <summary>
    /// The slot the lifted row lands in when dropped now (-1: none lifted).
    /// </summary>
    public int Target => _from >= 0 ? _target : -1;

    /// <summary>
    /// Starts a frame of <paramref name="owner"/>'s queue <paramref name="rows"/>, whose first row's top is <paramref name="top"/> and rows lie
    /// <paramref name="pitch"/> apart: drops a pending move the snapshot now shows, lifts a held row moved far enough and picks its slot. Returns
    /// the move to send when a lifted row was let go somewhere new.
    /// </summary>
    public (int From, int To)? Begin(KitCanvas canvas, TOwner owner, IReadOnlyList<TRow> rows, float top, float pitch)
    {
        if (!EqualityComparer<TOwner>.Default.Equals(owner, _owner)) Reset(owner);
        _gliding = false;
        ExpirePending(rows, canvas.Motion.Time);
        if (_held < 0) return null;
        if (_held >= rows.Count)
        {
            Release();
            return null;
        }

        if (!canvas.Input.LeftDown) return Drop(rows, canvas.Motion.Time);

        float y = canvas.Input.Pointer.Y;
        if (_from < 0 && MathF.Abs(y - _heldY) >= LiftDistance * canvas.Scale) _from = _held;
        if (_from >= 0) _target = Math.Clamp((int)MathF.Round((y - _grabDy - top) / pitch), 0, rows.Count - 1);
        return null;
    }

    /// <summary>
    /// Lets go of the held or lifted row without a move, as when its window or bench goes away or a button on its row is pressed.
    /// </summary>
    public void Cancel() => Release();

    /// <summary>
    /// Reports row <paramref name="i"/>'s handle, at <paramref name="rowY"/>, held down this frame: the row becomes the held one when none is.
    /// </summary>
    public void Hold(int i, bool held, float pointerY, float rowY)
    {
        if (!held || _held >= 0 || _pending is not null) return;

        _held = i;
        _heldY = pointerY;
        _grabDy = pointerY - rowY;
    }

    /// <summary>
    /// Row <paramref name="i"/>'s top (<paramref name="row"/>) this frame, gliding to its slot under <paramref name="top"/>.
    /// </summary>
    public float RowY(KitMotion motion, int i, TRow row, float top, float pitch)
    {
        float goal = Slot(i) * pitch;
        if (!_ys.TryGetValue(row, out float y)) y = goal;

        y += (goal - y) * motion.Smoothing(SlideTau);
        if (MathF.Abs(goal - y) < 0.5f) y = goal;
        else _gliding = true;

        _ys[row] = y;
        return top + y;
    }

    /// <summary>
    /// The lifted row's box in the list box <paramref name="innerR"/>: under the pointer (<see cref="LiftedY"/>), a little wider than the others and
    /// raised on a shadow drawn here, at the panel's scale <paramref name="s"/>. Draw it after the list's clip is popped.
    /// </summary>
    public UiRect LiftedBox(KitCanvas canvas, TRow row, UiRect innerR, float top, float rowH, float s)
    {
        float y = LiftedY(canvas.Input, row, top, innerR.Y, innerR.Y + innerR.Height - rowH);
        float grow = 3f * s;
        var rowR = new UiRect(innerR.X - grow, y, innerR.Width + grow * 2f, rowH);
        canvas.Renderer.Shadow(rowR, 3f * s, 10f * s, 4f * s, canvas.Tokens.Shadow);
        return rowR;
    }

    /// <summary>
    /// Marks the slot the lifted row lands in, rows of <paramref name="rowH"/> from <paramref name="top"/> in the list box
    /// <paramref name="innerR"/>: an empty recessed row with a faint brass rim, at the panel's scale <paramref name="s"/>.
    /// </summary>
    public void DrawTargetSlot(KitCanvas canvas, UiRect innerR, float top, float pitch, float rowH, float s)
    {
        if (Target < 0) return;

        var slotR = new UiRect(innerR.X, top + Target * pitch, innerR.Width, rowH);
        canvas.Renderer.Rect(slotR, UiTokens.Rgba(10, 8, 7, 0.5f), 3f * s, canvas.Tokens.BrassLight with { W = 0.35f }, 1f * s);
    }

    /// <summary>
    /// Forgets the glide of rows no longer in <paramref name="rows"/>.
    /// </summary>
    public void End(IReadOnlyList<TRow> rows)
    {
        foreach (var row in _ys.Keys)
        {
            if (!Holds(rows, row)) _ys.Remove(row);
        }
    }

    /// <summary>
    /// The slot row <paramref name="i"/> is shown in: its own, or the one the lifted or pending move gives it (the move takes the row out and
    /// puts it back in at its target, as the job, craft and research queue moves do).
    /// </summary>
    public int Slot(int i)
    {
        int from;
        int to;
        if (_from >= 0) (from, to) = (_from, _target);
        else if (_pending is not null) (from, to) = (_pendingFrom, _pendingTo);
        else return i;

        if (i == from) return to;
        if (from < i && i <= to) return i - 1;
        if (to <= i && i < from) return i + 1;
        return i;
    }

    /// <summary>
    /// The lifted row's top: under the pointer where it was grabbed, kept between <paramref name="minY"/> and <paramref name="maxY"/>. Its glide
    /// to its slot after the drop starts here.
    /// </summary>
    float LiftedY(KitInput input, TRow row, float top, float minY, float maxY)
    {
        float y = Math.Clamp(input.Pointer.Y - _grabDy, minY, MathF.Max(minY, maxY));
        _ys[row] = y - top;
        return y;
    }

    /// <summary>
    /// Ends the drag as the button is let go at <paramref name="time"/>: the move to send, held as pending, when the lifted row lands elsewhere.
    /// </summary>
    (int From, int To)? Drop(IReadOnlyList<TRow> rows, float time)
    {
        int from = _from;
        int to = _target;
        Release();
        if (from < 0 || to == from) return null;

        _pending = [.. rows];
        _pendingFrom = from;
        _pendingTo = to;
        _pendingSince = time;
        return (from, to);
    }

    /// <summary>
    /// Clears the pending move once <paramref name="rows"/> is no longer the queue it was dropped on (the move landed, or anything else changed
    /// it) or it has waited <see cref="PendingSeconds"/>.
    /// </summary>
    void ExpirePending(IReadOnlyList<TRow> rows, float time)
    {
        if (_pending is null) return;
        if (time - _pendingSince < PendingSeconds && rows.SequenceEqual(_pending)) return;

        _pending = null;
    }

    /// <summary>
    /// Lets go of the held row.
    /// </summary>
    void Release()
    {
        _held = -1;
        _from = -1;
        _target = -1;
    }

    /// <summary>
    /// Starts over on <paramref name="owner"/>'s queue.
    /// </summary>
    void Reset(TOwner owner)
    {
        Release();
        _owner = owner;
        _pending = null;
        _ys.Clear();
    }

    /// <summary>
    /// Whether <paramref name="rows"/> holds <paramref name="row"/>, as the glides key it.
    /// </summary>
    bool Holds(IReadOnlyList<TRow> rows, TRow row)
    {
        for (int k = 0; k < rows.Count; k++)
        {
            if (_ys.Comparer.Equals(rows[k], row)) return true;
        }

        return false;
    }
}
