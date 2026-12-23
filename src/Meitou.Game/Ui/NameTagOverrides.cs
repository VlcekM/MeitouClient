using System.Numerics;
using Meitou.Simulation;

namespace Meitou.Game.Ui;

/// <summary>
/// What an overhead name-tag override source is told about one character (<see cref="UiRegistration.AddNameTagOverrides"/>): its snapshot,
/// whether the game shows its tag by default, whether it belongs to the viewer's own faction, whether the player's Show Names toggle is on, and
/// the effective visibility, caption, colour and subtitle after earlier sources (so extensions stack). <paramref name="Caption"/> starts as the name
/// the tag would show, the mods' text sources (<c>AddText</c>) included; the other three start null.
/// </summary>
public readonly record struct UiNameTagContext(
    CharacterSnapshot Character,
    bool DefaultVisible,
    bool Own,
    bool ShowNames,
    bool Visible,
    string? Caption,
    Vector4? TextColour,
    string? Subtitle,
    Vector4? SubtitleColour);

/// <summary>
/// What an extension changes on one character's overhead name tag (<see cref="UiRegistration.AddNameTagOverrides"/>); each member left null keeps
/// the tag's own or an earlier extension's value. <see cref="Visible"/> true forces an overhead tag to show (even for non-player characters such as
/// player-owned slaves, quest targets or bounties); false hides it. <see cref="Caption"/> replaces the displayed name, <see cref="TextColour"/>
/// sets its RGB colour (0 to 1 each; alpha unused), and <see cref="Subtitle"/> / <see cref="SubtitleColour"/> add or tint a line under the tag.
/// </summary>
public readonly record struct UiNameTagOverride
{
    /// <summary>
    /// True forces the overhead tag to show, false hides it, null keeps the default or an earlier extension's decision.
    /// </summary>
    public bool? Visible { get; init; }

    /// <summary>
    /// The display-only name text shown on the tag; null keeps the character's shown name.
    /// </summary>
    public string? Caption { get; init; }

    /// <summary>
    /// The tag caption's colour (red, green, blue, each 0 to 1); null keeps the game's colour.
    /// </summary>
    public Vector4? TextColour { get; init; }

    /// <summary>
    /// An extra line drawn under the tag; null keeps none or an earlier extension's subtitle.
    /// </summary>
    public string? Subtitle { get; init; }

    /// <summary>
    /// The colour of <see cref="Subtitle"/> (red, green, blue, each 0 to 1); null keeps the default subtitle colour.
    /// </summary>
    public Vector4? SubtitleColour { get; init; }
}

/// <summary>
/// The extensions' overhead name-tag overrides (docs/modding.md "Overhead name tags"): each source is asked for each candidate on-screen character
/// per frame, in registration order, with zero per-call heap allocations. A throwing or invalid source is reported once and dropped.
/// </summary>
sealed class NameTagOverrides
{
    /// <summary>
    /// The longest caption or subtitle an override may set.
    /// </summary>
    public const int MaxText = 200;

    /// <summary>
    /// Diagnostic label for overhead name-tag overrides.
    /// </summary>
    static readonly UiHookDiagnostic Diagnostic = new("name tag overrides");

    /// <summary>
    /// The registered sources, with their owners, in registration order.
    /// </summary>
    readonly List<(string Owner, Func<UiNameTagContext, UiNameTagOverride?> Override)> _sources = [];

    /// <summary>
    /// Cached snapshot array of <see cref="_sources"/> so per-frame evaluation allocates nothing.
    /// </summary>
    (string Owner, Func<UiNameTagContext, UiNameTagOverride?> Override)[] _snapshot = [];

    /// <summary>
    /// Whether any extension overrides overhead name tags.
    /// </summary>
    public bool Any => _snapshot.Length > 0;

    /// <summary>
    /// Adds <paramref name="owner"/>'s source.
    /// </summary>
    public void Add(string owner, Func<UiNameTagContext, UiNameTagOverride?> over)
    {
        _sources.Add((owner, over));
        _snapshot = [.. _sources];
    }

    /// <summary>
    /// Removes <paramref name="owner"/>'s sources.
    /// </summary>
    public void Remove(string owner)
    {
        if (_sources.RemoveAll(s => s.Owner == owner) > 0) _snapshot = [.. _sources];
    }

    /// <summary>
    /// Asks each source about <paramref name="initial"/> in registration order (each seeing earlier changes) and returns the merged override; null
    /// when no source returns a change. Zero heap allocations on the hot path.
    /// </summary>
    public UiNameTagOverride? For(in UiNameTagContext initial, Action<UiDiagnostic>? report)
    {
        // Its own walk, apart from UiHookSources.Walk (which copies the list on each call): this runs per character per frame, so it reads the
        // cached snapshot and drops a faulted source the same way.
        var snapshot = _snapshot;
        if (snapshot.Length == 0) return null;

        UiNameTagOverride? result = null;
        var current = initial;
        for (int i = 0; i < snapshot.Length; i++)
        {
            var entry = snapshot[i];
            try
            {
                if (entry.Override(current) is not { } over) continue;

                // Handing the caption back as it was given keeps it, blank or long as a name may be.
                if (ReferenceEquals(over.Caption, current.Caption)) over = over with { Caption = null };
                Validate(in over);
                result = Merge(result, in over);
                current = new UiNameTagContext(
                    initial.Character,
                    initial.DefaultVisible,
                    initial.Own,
                    initial.ShowNames,
                    result.Value.Visible ?? initial.DefaultVisible,
                    result.Value.Caption ?? initial.Caption,
                    result.Value.TextColour,
                    result.Value.Subtitle,
                    result.Value.SubtitleColour);
            }
            catch (Exception e)
            {
                if (_sources.Remove(entry)) _snapshot = [.. _sources];
                report?.Invoke(new UiDiagnostic(entry.Owner, Diagnostic.Operation + " (dropped)", e));
            }
        }

        return result;
    }

    /// <summary>
    /// Throws for an override with a blank or overlong caption/subtitle, or a non-finite colour.
    /// </summary>
    static void Validate(in UiNameTagOverride over)
    {
        if (over.Caption is { } caption && (string.IsNullOrWhiteSpace(caption) || caption.Length > MaxText))
            throw new InvalidOperationException($"A name tag override's caption is not blank and at most {MaxText} characters.");
        if (over.Subtitle is { } subtitle && (string.IsNullOrWhiteSpace(subtitle) || subtitle.Length > MaxText))
            throw new InvalidOperationException($"A name tag override's subtitle is not blank and at most {MaxText} characters.");
        if (over.TextColour is { } tc && !float.IsFinite(tc.X + tc.Y + tc.Z))
            throw new InvalidOperationException("A name tag override's text colour is finite.");
        if (over.SubtitleColour is { } sc && !float.IsFinite(sc.X + sc.Y + sc.Z))
            throw new InvalidOperationException("A name tag override's subtitle colour is finite.");
    }

    /// <summary>
    /// Merges <paramref name="later"/>'s non-null fields over <paramref name="earlier"/>'s.
    /// </summary>
    static UiNameTagOverride Merge(UiNameTagOverride? earlier, in UiNameTagOverride later) => new()
    {
        Visible = later.Visible ?? earlier?.Visible,
        Caption = later.Caption ?? earlier?.Caption,
        TextColour = later.TextColour ?? earlier?.TextColour,
        Subtitle = later.Subtitle ?? earlier?.Subtitle,
        SubtitleColour = later.SubtitleColour ?? earlier?.SubtitleColour,
    };
}
