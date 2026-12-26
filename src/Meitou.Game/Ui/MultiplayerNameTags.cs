using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Simulation;

namespace Meitou.Game.Ui;

/// <summary>
/// When overlapping multiplayer overhead player name tags collapse to small faction dots (Interface settings).
/// </summary>
enum PlayerTagDotsMode
{
    /// <summary>
    /// 0: never collapse overlapping player name tags to dots.
    /// </summary>
    Off,

    /// <summary>
    /// 1: collapse overlapping player name tags to dots only when more than 30 player characters are on screen (default).
    /// </summary>
    Crowds,

    /// <summary>
    /// 2: collapse overlapping player name tags to dots whenever they do not fit.
    /// </summary>
    On,
}

/// <summary>
/// Reserves multiplayer nameplates in screen space, starting with the character under the pointer. Ties use stable character slots.
/// </summary>
sealed class MultiplayerNameTags
{
    /// <summary>
    /// On-screen player character count above which <see cref="PlayerTagDotsMode.Crowds"/> collapses overlapping tags to dots.
    /// </summary>
    internal const int CrowdDotThreshold = 30;

    /// <summary>
    /// A visible tag before placement. The head includes the normal gap above the character.
    /// </summary>
    internal readonly record struct Tag(CharacterSnapshot Character, Vector2 Head, int Number, int Priority, bool Own,
        string Caption, UiNameTagOverride? Override, float CarrierHeight, List<(string Text, string Colour, float? SpeakingLevel)> Lines,
        float Alpha = 1f);

    /// <summary>
    /// Measured rectangles accepted so far this frame.
    /// </summary>
    readonly List<UiRect> _occupied = [];

    /// <summary>
    /// Space to leave below each speech bubble, including any upward shift.
    /// </summary>
    readonly Dictionary<CharacterId, float> _clearance = [];

    /// <summary>
    /// Previous and current choices for a small dead band when a label regains space.
    /// </summary>
    Dictionary<CharacterId, int> _previous = [];

    /// <summary>
    /// Placement ranks retained for the next frame.
    /// </summary>
    Dictionary<CharacterId, int> _current = [];

    /// <summary>
    /// Tags awaiting placement in this frame.
    /// </summary>
    readonly List<Tag> _tags = [];

    /// <summary>
    /// Light colours for shadowed lettering and markers. Consecutive clan IDs get different colours.
    /// </summary>
    static readonly Vector4[] Palette =
    [
        new(0.55f, 0.81f, 1, 1), new(1, 0.76f, 0.47f, 1), new(0.64f, 0.91f, 0.66f, 1), new(0.84f, 0.69f, 1, 1),
        new(1, 0.66f, 0.68f, 1), new(0.51f, 0.9f, 0.87f, 1), new(1, 0.9f, 0.54f, 1), new(0.96f, 0.71f, 0.89f, 1)
    ];

    /// <summary>
    /// The same colour for a faction on every client, independent of which characters are in view.
    /// </summary>
    internal static Vector4 Colour(int faction) => Palette[(uint)faction % Palette.Length];

    /// <summary>
    /// Only tags in consecutive frames retain their placement preference.
    /// </summary>
    internal void Begin()
    {
        _tags.Clear();
        _occupied.Clear();
        _clearance.Clear();
        (_previous, _current) = (_current, _previous);
        _current.Clear();
    }

    /// <summary>
    /// Queues a tag after visibility and mod overrides have been resolved.
    /// </summary>
    internal void Add(Tag tag) => _tags.Add(tag);

    /// <summary>
    /// The pointer wins, followed by selection, active speakers, the viewer's clan and other clans.
    /// </summary>
    internal List<Tag> Ordered()
    {
        _tags.Sort(static (a, b) =>
        {
            int order = a.Priority.CompareTo(b.Priority);
            return order != 0 ? order : a.Character.Id.Slot.CompareTo(b.Character.Id.Slot);
        });

        return _tags;
    }

    /// <summary>
    /// Reserves a label immediately above its head or up to one row higher. A promotion needs a few extra pixels to avoid edge flicker.
    /// </summary>
    internal bool TryPlace(Tag tag, UiRect box, float row, int rank, out float lift)
    {
        int previous = _previous.GetValueOrDefault(tag.Character.Id);
        for (int step = 0; step <= 2; step++)
        {
            float shift = step * (row + 2) * 0.5f;
            var candidate = box with { Y = box.Y - shift };
            if (candidate.Y < 0 || !Fits(candidate, previous > rank + step ? 5 : 1)) continue;

            Reserve(tag, candidate, rank + step);
            lift = shift;
            return true;
        }

        _current[tag.Character.Id] = int.MaxValue;
        lift = 0;
        return false;
    }

    /// <summary>
    /// Keeps the hovered tag and fixed stacks readable even where there is no free slot.
    /// </summary>
    internal void Reserve(Tag tag, UiRect box, int rank = 0)
    {
        _occupied.Add(box);
        _current[tag.Character.Id] = rank;
        _clearance[tag.Character.Id] = tag.Head.Y - tag.CarrierHeight - box.Y;
    }

    /// <summary>
    /// Space occupied by this character's tag alone, excluding the carrier's own clearance.
    /// </summary>
    internal float Clearance(CharacterId id) => _clearance.GetValueOrDefault(id);

    /// <summary>
    /// Checks the padded bounds against higher-priority labels.
    /// </summary>
    bool Fits(UiRect box, float gap)
    {
        var padded = new UiRect(box.X - gap, box.Y - gap, box.Width + 2 * gap, box.Height + 2 * gap);
        foreach (var other in _occupied)
        {
            if (padded.Intersect(other) is { Width: > 0, Height: > 0 }) return false;
        }

        return true;
    }
}
