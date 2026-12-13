using Meitou.Game.Ui.Kit;
using Meitou.Simulation;
using Meitou.Simulation.Production;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Drag-to-reorder of the command dock's job queue: a row held and moved a few pixels lifts and follows the pointer, the other rows slide aside
/// to open the slot it will land in, and on release the move goes out as one <see cref="MoveJob"/>. Rows glide to their places, keyed by job,
/// and the dropped order is held until the snapshot shows the move, so nothing jumps back while the command is on its way.
/// </summary>
internal sealed class JobRowDrag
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
    /// The character whose queue the drag is in.
    /// </summary>
    CharacterId _owner = CharacterId.None;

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
    PermaJob[]? _pending;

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
    /// Each shown job's height under the queue's top, easing to its slot.
    /// </summary>
    readonly Dictionary<PermaJob, float> _ys = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Whether a row was still gliding last frame.
    /// </summary>
    bool _gliding;

    /// <summary>
    /// Whether the queue is being dragged or still settling: the dock is not replayed from its cache meanwhile.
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
    /// Starts a frame of <paramref name="owner"/>'s queue <paramref name="jobs"/>, whose first row's top is <paramref name="top"/> and rows lie
    /// <paramref name="pitch"/> apart: drops a pending move the snapshot now shows, lifts a held row moved far enough and picks its slot. Returns
    /// the move to send when a lifted row was let go somewhere new.
    /// </summary>
    public (int From, int To)? Begin(KitCanvas canvas, CharacterId owner, IReadOnlyList<PermaJob> jobs, float top, float pitch)
    {
        if (owner != _owner) Reset(owner);
        _gliding = false;
        ExpirePending(jobs, canvas.Motion.Time);
        if (_held < 0) return null;
        if (_held >= jobs.Count)
        {
            Release();
            return null;
        }

        if (!canvas.Input.LeftDown) return Drop(jobs, canvas.Motion.Time);

        float y = canvas.Input.Pointer.Y;
        if (_from < 0 && MathF.Abs(y - _heldY) >= LiftDistance * canvas.Scale) _from = _held;
        if (_from >= 0) _target = Math.Clamp((int)MathF.Round((y - _grabDy - top) / pitch), 0, jobs.Count - 1);
        return null;
    }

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
    /// Row <paramref name="i"/>'s top (job <paramref name="job"/>) this frame, gliding to its slot under <paramref name="top"/>.
    /// </summary>
    public float RowY(KitMotion motion, int i, PermaJob job, float top, float pitch)
    {
        float goal = Slot(i) * pitch;
        if (!_ys.TryGetValue(job, out float y)) y = goal;

        y += (goal - y) * (1f - MathF.Exp(-motion.DeltaTime / SlideTau));
        if (MathF.Abs(goal - y) < 0.5f) y = goal;
        else _gliding = true;

        _ys[job] = y;
        return top + y;
    }

    /// <summary>
    /// The lifted row's top: under the pointer where it was grabbed, kept between <paramref name="minY"/> and <paramref name="maxY"/>. Its glide
    /// to its slot after the drop starts here.
    /// </summary>
    public float LiftedY(KitInput input, PermaJob job, float top, float minY, float maxY)
    {
        float y = Math.Clamp(input.Pointer.Y - _grabDy, minY, MathF.Max(minY, maxY));
        _ys[job] = y - top;
        return y;
    }

    /// <summary>
    /// Forgets the glide of jobs no longer in <paramref name="jobs"/>.
    /// </summary>
    public void End(IReadOnlyList<PermaJob> jobs)
    {
        foreach (var job in _ys.Keys)
        {
            if (!Holds(jobs, job)) _ys.Remove(job);
        }
    }

    /// <summary>
    /// The slot row <paramref name="i"/> is shown in: its own, or the one the lifted or pending move gives it (the move takes the row out and
    /// puts it back in at its target, as <see cref="MoveJob"/> does).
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
    /// Ends the drag as the button is let go at <paramref name="time"/>: the move to send, held as pending, when the lifted row lands elsewhere.
    /// </summary>
    (int From, int To)? Drop(IReadOnlyList<PermaJob> jobs, float time)
    {
        int from = _from;
        int to = _target;
        Release();
        if (from < 0 || to == from) return null;

        _pending = [.. jobs];
        _pendingFrom = from;
        _pendingTo = to;
        _pendingSince = time;
        return (from, to);
    }

    /// <summary>
    /// Clears the pending move once <paramref name="jobs"/> is no longer the queue it was dropped on (the move landed, or anything else changed
    /// it) or it has waited <see cref="PendingSeconds"/>.
    /// </summary>
    void ExpirePending(IReadOnlyList<PermaJob> jobs, float time)
    {
        if (_pending is null) return;
        if (time - _pendingSince < PendingSeconds && jobs.SequenceEqual(_pending)) return;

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
    void Reset(CharacterId owner)
    {
        Release();
        _owner = owner;
        _pending = null;
        _ys.Clear();
    }

    /// <summary>
    /// Whether <paramref name="jobs"/> holds this very <paramref name="job"/>.
    /// </summary>
    static bool Holds(IReadOnlyList<PermaJob> jobs, PermaJob job)
    {
        for (int k = 0; k < jobs.Count; k++)
        {
            if (ReferenceEquals(jobs[k], job)) return true;
        }

        return false;
    }
}
