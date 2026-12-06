using System.Numerics;

namespace Meitou.Modding;

/// <summary>
/// The code mods' object outlines (docs/modding.md "Object outlines"): the buildings, furniture and containers each mod's frame callback asked to
/// outline this frame (<see cref="ModFrame.Outline"/>), handed to the building outline with no floor cut, so the renderer draws one mask for each
/// colour (<see cref="Game.Rendering.Objects.WorldObjectRenderer.DrawSelectionMasks"/>). Kept for one frame: cleared before the frame callbacks
/// run, read by the host's outline step. Host thread only; a rejected request is logged once per mod and problem, and dropped.
/// </summary>
internal sealed class ModOutlines
{
    /// <summary>
    /// Why a request was dropped; each is logged once per mod.
    /// </summary>
    internal enum Problem { BadObject, BadColour, Full, OutsideFrame }

    /// <summary>
    /// The most objects all mods may outline in one frame (engine choice: past it a mask draws too many objects to stay cheap).
    /// </summary>
    public const int MaxOutlined = 512;

    /// <summary>
    /// The floor a mod's outline is cut at: none, so every object of one colour shares one mask (the renderer groups by floor and colour).
    /// </summary>
    public const float NoFloor = float.MinValue;

    /// <summary>
    /// This frame's outlines, in the order asked, with the mod that asked for each.
    /// </summary>
    readonly List<(string Owner, string Key, float Floor, Vector4 Colour)> _outlines = [];

    /// <summary>
    /// The objects outlined this frame (a second request for one replaces its colour).
    /// </summary>
    readonly Dictionary<string, int> _byKey = [];

    /// <summary>
    /// The mod and problem pairs logged already.
    /// </summary>
    readonly HashSet<(string Owner, Problem Problem)> _told = [];

    /// <summary>
    /// Where a rejection's line goes (the game's log).
    /// </summary>
    public Action<string> Log { get; set; } = Console.Error.WriteLine;

    /// <summary>
    /// The objects outlined this frame.
    /// </summary>
    public int Count => _outlines.Count;

    /// <summary>
    /// Outlines the object <paramref name="key"/> (its placement id: a building's key, an interior piece's <c>&lt;house key&gt;/&lt;index&gt;</c>,
    /// a player site's id, as <see cref="Simulation.Locks.ContainerSpot.Id"/> names a container) in <paramref name="colour"/> (rgb 0 to 1, alpha
    /// the outline's strength 0 to 1) for this frame; false when rejected (logged once per mod and problem). A later request for the same object
    /// replaces its colour.
    /// </summary>
    public bool Add(string? owner, string? key, Vector4 colour)
    {
        var problem = Check(owner, key, colour);
        if (problem is null)
        {
            Set(owner!, key!, colour);
            return true;
        }

        Tell(owner ?? "?", problem.Value);
        return false;
    }

    /// <summary>
    /// The outlines for the building outline (<see cref="Game.Rendering.Frame.WorldGpu.OutlinedBuildings"/>), appended to
    /// <paramref name="into"/>.
    /// </summary>
    public void AppendTo(List<(string Key, float Floor, Vector4 Colour)> into)
    {
        foreach (var (_, key, floor, colour) in _outlines) into.Add((key, floor, colour));
    }

    /// <summary>
    /// Forgets the last frame's outlines (before the frame callbacks run).
    /// </summary>
    public void BeginFrame()
    {
        _outlines.Clear();
        _byKey.Clear();
    }

    /// <summary>
    /// Drops the outlines <paramref name="owner"/> asked for this frame (its callback faulted).
    /// </summary>
    public void Drop(string owner)
    {
        _outlines.RemoveAll(o => o.Owner == owner);
        _byKey.Clear();
        for (int i = 0; i < _outlines.Count; i++) _byKey[_outlines[i].Key] = i;
    }

    /// <summary>
    /// Why a request cannot be taken (null: it can).
    /// </summary>
    Problem? Check(string? owner, string? key, Vector4 colour)
    {
        if (owner is null) return Problem.OutsideFrame;
        if (string.IsNullOrWhiteSpace(key)) return Problem.BadObject;
        if (!InUnit(colour.X) || !InUnit(colour.Y) || !InUnit(colour.Z) || !InUnit(colour.W)) return Problem.BadColour;
        if (_outlines.Count >= MaxOutlined && !_byKey.ContainsKey(key)) return Problem.Full;

        return null;
    }

    /// <summary>
    /// Whether <paramref name="value"/> is a number in 0..1.
    /// </summary>
    static bool InUnit(float value) => value is >= 0 and <= 1;

    /// <summary>
    /// Takes the request: a new object at the end, a repeated one in its place with the new colour.
    /// </summary>
    void Set(string owner, string key, Vector4 colour)
    {
        if (_byKey.TryGetValue(key, out int at))
        {
            _outlines[at] = (owner, key, NoFloor, colour);
            return;
        }

        _byKey[key] = _outlines.Count;
        _outlines.Add((owner, key, NoFloor, colour));
    }

    /// <summary>
    /// Logs a dropped request, once per mod and problem.
    /// </summary>
    void Tell(string owner, Problem problem)
    {
        if (!_told.Add((owner, problem))) return;

        Log($"mod       {owner}: outline dropped: {Reason(problem)} (later drops for this reason are not logged)");
    }

    /// <summary>
    /// A problem in words, for the log (one <c>case</c> per line, so the translations check reads them as not shown).
    /// </summary>
    static string Reason(Problem problem)
    {
        switch (problem)
        {
            case Problem.BadObject: return "no object id";
            case Problem.BadColour: return "a colour channel or the strength is not in [0, 1]";
            case Problem.Full: return $"{MaxOutlined} objects are outlined this frame already";
            case Problem.OutsideFrame: return "asked outside a frame or key callback";
            default: throw new ArgumentOutOfRangeException(nameof(problem));
        }
    }
}
