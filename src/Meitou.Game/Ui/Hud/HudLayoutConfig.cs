using System.IO.Compression;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Meitou.Data.Ui;
using Meitou.Settings;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Viewport anchor corner/edge for a HUD dock.
/// </summary>
public enum HudAnchor
{
    /// <summary>
    /// Anchored to the top-left corner.
    /// </summary>
    TopLeft,

    /// <summary>
    /// Anchored to the top-center edge.
    /// </summary>
    TopCenter,

    /// <summary>
    /// Anchored to the top-right corner.
    /// </summary>
    TopRight,

    /// <summary>
    /// Anchored to the bottom-left corner.
    /// </summary>
    BottomLeft,

    /// <summary>
    /// Anchored to the bottom-center edge.
    /// </summary>
    BottomCenter,

    /// <summary>
    /// Anchored to the bottom-right corner.
    /// </summary>
    BottomRight,

    /// <summary>
    /// Anchored to the right-middle edge (used by <c>outpost</c>).
    /// </summary>
    RightBottom,
}

/// <summary>
/// Per-dock layout override persisted in <c>meitou.user.json</c> and HUD preset files.
/// </summary>
public sealed class HudDockPlacement
{
    /// <summary>
    /// The range of <see cref="Scale"/>.
    /// </summary>
    public const float MinScale = 0.75f, MaxScale = 1.50f;

    /// <summary>
    /// The range of <see cref="Opacity"/>: never fully transparent, hiding is <see cref="Visible"/>'s.
    /// </summary>
    public const float MinOpacity = 0.20f, MaxOpacity = 1.00f;

    /// <summary>
    /// Logical room (at base HUD scale) a resized dock's height leaves free of the viewport's height.
    /// </summary>
    public const float ViewportMargin = 64f;

    /// <summary>
    /// Viewport anchor edge/corner.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public HudAnchor Anchor { get; set; } = HudAnchor.BottomLeft;

    /// <summary>
    /// Logical offset from the anchor along X (pixels at 1x scale).
    /// </summary>
    public float OffsetX { get; set; }

    /// <summary>
    /// Logical offset from the anchor along Y (pixels at 1x scale).
    /// </summary>
    public float OffsetY { get; set; }

    /// <summary>
    /// Per-dock scale multiplier (<c>0.75..1.50</c>, <see cref="MinScale"/>..<see cref="MaxScale"/>).
    /// </summary>
    public float Scale { get; set; } = 1f;

    /// <summary>
    /// Opacity multiplier (<c>0.20..1.00</c>) of a dock whose HUD Edit Mode handle offers one (<c>chat</c>).
    /// </summary>
    public float Opacity { get; set; } = 1f;

    /// <summary>
    /// Whether this dock is visible in gameplay.
    /// </summary>
    public bool Visible { get; set; } = true;

    /// <summary>
    /// Whether a collapsible dock (e.g. <c>outpost</c>) is currently collapsed.
    /// </summary>
    public bool Collapsed { get; set; }

    /// <summary>
    /// Optional custom logical width (pixels at 1x scale) for resizable docks such as <c>squad</c>; null uses automatic sizing.
    /// </summary>
    public float? Width { get; set; }

    /// <summary>
    /// Optional custom logical height (pixels at 1x scale) for resizable docks such as <c>squad</c> and <c>left-inspector</c>; null uses
    /// automatic sizing.
    /// </summary>
    public float? Height { get; set; }

    /// <summary>
    /// Creates a copy of this placement.
    /// </summary>
    public HudDockPlacement Clone() => (HudDockPlacement)MemberwiseClone();

    /// <summary>
    /// Clamps numeric fields to valid ranges.
    /// </summary>
    public void Normalize()
    {
        Scale = Math.Clamp(float.IsFinite(Scale) ? Scale : 1f, MinScale, MaxScale);
        Opacity = Math.Clamp(float.IsFinite(Opacity) ? Opacity : 1f, MinOpacity, MaxOpacity);
        OffsetX = Math.Clamp(float.IsFinite(OffsetX) ? OffsetX : 0f, -2400f, 2400f);
        OffsetY = Math.Clamp(float.IsFinite(OffsetY) ? OffsetY : 0f, -1600f, 1600f);
        if (Width is { } w) Width = float.IsFinite(w) ? Math.Clamp(w, 120f, 1600f) : null;
        if (Height is { } h) Height = float.IsFinite(h) ? Math.Clamp(h, 72f, 1200f) : null;
    }

    /// <summary>
    /// Resolves this dock's screen-space top-left rectangle for a dock of logical size <paramref name="logicalW"/> × <paramref name="logicalH"/>
    /// inside a <paramref name="viewportW"/> × <paramref name="viewportH"/> viewport at base HUD scale <paramref name="baseScale"/>.
    /// </summary>
    public UiRect ResolveRect(float viewportW, float viewportH, float logicalW, float logicalH, float baseScale)
    {
        float s = baseScale * Scale;
        float w = logicalW * s;
        float h = logicalH * s;
        float ox = OffsetX * baseScale;
        float oy = OffsetY * baseScale;

        float x = Anchor switch
        {
            HudAnchor.TopCenter or HudAnchor.BottomCenter => (viewportW - w) * 0.5f + ox,
            HudAnchor.TopRight or HudAnchor.BottomRight or HudAnchor.RightBottom => viewportW - w + ox,
            _ => ox,
        };

        float y = Anchor switch
        {
            HudAnchor.BottomLeft or HudAnchor.BottomCenter or HudAnchor.BottomRight or HudAnchor.RightBottom => viewportH - h + oy,
            _ => oy,
        };

        return new UiRect(MathF.Round(x), MathF.Round(y), MathF.Round(w), MathF.Round(h));
    }
}

/// <summary>
/// Serializable HUD layout configuration (active preset name + per-dock placements) with <c>presets/hud/&lt;name&gt;.json</c> storage
/// and <c>MH1:</c> clipboard share codes matching <see cref="LookPresetFile"/>.
/// </summary>
public sealed class HudLayoutConfig
{
    /// <summary>
    /// Built-in dock IDs.
    /// </summary>
    public const string LeftInspectorId = "left-inspector";

    /// <summary>
    /// Squad portrait dock ID.
    /// </summary>
    public const string SquadId = "squad";

    /// <summary>
    /// Right command dock ID.
    /// </summary>
    public const string RightCommandId = "right-command";

    /// <summary>
    /// Right outpost card dock ID.
    /// </summary>
    public const string OutpostId = "outpost";

    /// <summary>
    /// Top banners dock ID.
    /// </summary>
    public const string BannersId = "banners";

    /// <summary>
    /// Gameplay <c>PAUSED</c> banner dock ID.
    /// </summary>
    public const string PausedBannerId = "paused-banner";

    /// <summary>
    /// Build Mode bottom-left selector plate dock ID.
    /// </summary>
    public const string BuildSelectorId = "build-selector";

    /// <summary>
    /// Build Mode building details plate dock ID.
    /// </summary>
    public const string BuildDetailsId = "build-details";

    /// <summary>
    /// Build Mode bottom-right actions plate dock ID.
    /// </summary>
    public const string BuildActionsId = "build-actions";

    /// <summary>
    /// Multiplayer chat panel dock ID.
    /// </summary>
    public const string ChatId = "chat";

    /// <summary>
    /// In-play Feedback button dock ID.
    /// </summary>
    public const string FeedbackButtonId = "feedback-button";

    /// <summary>
    /// Share code prefix (<c>MH1:</c> + deflated JSON base64).
    /// </summary>
    public const string SharePrefix = "MH1:";

    /// <summary>
    /// Maximum decoded share JSON payload size (64 KiB).
    /// </summary>
    const int MaxShareJson = 64 * 1024;

    /// <summary>
    /// JSON serializer options (camelCase, indented for files).
    /// </summary>
    static readonly JsonSerializerOptions FileJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// Compact JSON serializer options for share codes.
    /// </summary>
    static readonly JsonSerializerOptions CompactJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// Active preset name (<c>Default</c>, <c>Compact</c>, <c>Ultrawide Centered</c>, or a user preset name).
    /// </summary>
    public string Preset { get; set; } = "Default";

    /// <summary>
    /// Per-dock placement entries keyed by dock ID (built-in or <c>&lt;modId&gt;:&lt;dockId&gt;</c>).
    /// </summary>
    public Dictionary<string, HudDockPlacement> Docks { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Returns the placement for <paramref name="dockId"/>, creating the default placement if absent.
    /// </summary>
    public HudDockPlacement GetOrCreate(string dockId, HudDockPlacement? fallback = null)
    {
        if (Docks.TryGetValue(dockId, out var existing))
        {
            existing.Normalize();
            return existing;
        }

        var created = (fallback ?? DefaultPlacementFor(dockId)).Clone();
        created.Normalize();
        Docks[dockId] = created;
        return created;
    }

    /// <summary>
    /// Ensures the preset name is non-empty, the dock map is non-null and case-insensitive, and every placement is clamped to valid ranges.
    /// </summary>
    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Preset)) Preset = "Default";

        if (Docks is null)
        {
            Docks = new(StringComparer.OrdinalIgnoreCase);
            return;
        }

        if (!ReferenceEquals(Docks.Comparer, StringComparer.OrdinalIgnoreCase))
        {
            var normalized = new Dictionary<string, HudDockPlacement>(Docks.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var (id, placement) in Docks)
            {
                if (string.IsNullOrWhiteSpace(id) || placement is null) continue;
                placement.Normalize();
                normalized[id] = placement;
            }

            Docks = normalized;
            return;
        }

        foreach (var (id, placement) in Docks.ToList())
        {
            if (string.IsNullOrWhiteSpace(id) || placement is null) Docks.Remove(id);
            else placement.Normalize();
        }
    }

    /// <summary>
    /// Creates a deep copy of this layout configuration.
    /// </summary>
    public HudLayoutConfig Clone()
    {
        var copy = new HudLayoutConfig { Preset = Preset };
        foreach (var (k, v) in Docks) copy.Docks[k] = v.Clone();
        return copy;
    }

    /// <summary>
    /// Resets all built-in docks to the named built-in preset (<c>Default</c>, <c>Compact</c>, or <c>Ultrawide Centered</c>).
    /// </summary>
    public void ApplyBuiltInPreset(string name)
    {
        Preset = name;
        Docks.Clear();

        if (name.Equals("Compact", StringComparison.OrdinalIgnoreCase))
        {
            Docks[LeftInspectorId] = new() { Anchor = HudAnchor.BottomLeft, OffsetX = 12f, OffsetY = -12f, Scale = 0.88f };
            Docks[SquadId] = new() { Anchor = HudAnchor.BottomCenter, OffsetX = 0f, OffsetY = -12f, Scale = 0.88f };
            Docks[RightCommandId] = new() { Anchor = HudAnchor.BottomRight, OffsetX = -12f, OffsetY = -12f, Scale = 0.88f };
            Docks[OutpostId] = new() { Anchor = HudAnchor.RightBottom, OffsetX = -12f, OffsetY = -246f, Scale = 0.90f };
            Docks[BannersId] = new() { Anchor = HudAnchor.TopCenter, OffsetX = 0f, OffsetY = 14f, Scale = 0.92f };
            Docks[PausedBannerId] = new() { Anchor = HudAnchor.TopCenter, OffsetX = 0f, OffsetY = 8f, Scale = 0.92f };
            Docks[BuildSelectorId] = new() { Anchor = HudAnchor.BottomLeft, OffsetX = 12f, OffsetY = -12f, Scale = 0.90f };
            Docks[BuildDetailsId] = new() { Anchor = HudAnchor.BottomLeft, OffsetX = 498f, OffsetY = -12f, Scale = 0.90f };
            Docks[BuildActionsId] = new() { Anchor = HudAnchor.BottomRight, OffsetX = -12f, OffsetY = -12f, Scale = 0.90f };
            Docks[ChatId] = new() { Anchor = HudAnchor.TopLeft, OffsetX = 12f, OffsetY = 12f, Scale = 0.88f };
            Docks[FeedbackButtonId] = new() { Anchor = HudAnchor.TopRight, OffsetX = -8f, OffsetY = 8f, Scale = 0.90f };
            return;
        }

        if (name.Equals("Ultrawide Centered", StringComparison.OrdinalIgnoreCase))
        {
            Docks[LeftInspectorId] = new() { Anchor = HudAnchor.BottomLeft, OffsetX = 240f, OffsetY = -16f, Scale = 1f };
            Docks[SquadId] = new() { Anchor = HudAnchor.BottomCenter, OffsetX = 0f, OffsetY = -16f, Scale = 1f };
            Docks[RightCommandId] = new() { Anchor = HudAnchor.BottomRight, OffsetX = -240f, OffsetY = -16f, Scale = 1f };
            Docks[OutpostId] = new() { Anchor = HudAnchor.RightBottom, OffsetX = -240f, OffsetY = -274f, Scale = 1f };
            Docks[BannersId] = new() { Anchor = HudAnchor.TopCenter, OffsetX = 0f, OffsetY = 20f, Scale = 1f };
            Docks[PausedBannerId] = new() { Anchor = HudAnchor.TopCenter, OffsetX = 0f, OffsetY = 8f, Scale = 1f };
            Docks[BuildSelectorId] = new() { Anchor = HudAnchor.BottomLeft, OffsetX = 240f, OffsetY = -14f, Scale = 1f };
            Docks[BuildDetailsId] = new() { Anchor = HudAnchor.BottomLeft, OffsetX = 780f, OffsetY = -14f, Scale = 1f };
            Docks[BuildActionsId] = new() { Anchor = HudAnchor.BottomRight, OffsetX = -240f, OffsetY = -14f, Scale = 1f };
            Docks[ChatId] = new() { Anchor = HudAnchor.TopLeft, OffsetX = 240f, OffsetY = 16f, Scale = 1f };
            Docks[FeedbackButtonId] = new() { Anchor = HudAnchor.TopRight, OffsetX = -240f, OffsetY = 8f, Scale = 1f };
            return;
        }

        Preset = "Default";
        Docks[LeftInspectorId] = DefaultPlacementFor(LeftInspectorId);
        Docks[SquadId] = DefaultPlacementFor(SquadId);
        Docks[RightCommandId] = DefaultPlacementFor(RightCommandId);
        Docks[OutpostId] = DefaultPlacementFor(OutpostId);
        Docks[BannersId] = DefaultPlacementFor(BannersId);
        Docks[PausedBannerId] = DefaultPlacementFor(PausedBannerId);
        Docks[BuildSelectorId] = DefaultPlacementFor(BuildSelectorId);
        Docks[BuildDetailsId] = DefaultPlacementFor(BuildDetailsId);
        Docks[BuildActionsId] = DefaultPlacementFor(BuildActionsId);
        Docks[ChatId] = DefaultPlacementFor(ChatId);
        Docks[FeedbackButtonId] = DefaultPlacementFor(FeedbackButtonId);
    }

    /// <summary>
    /// Returns the default v12 placement for a built-in dock ID.
    /// </summary>
    public static HudDockPlacement DefaultPlacementFor(string dockId) => dockId switch
    {
        LeftInspectorId => new() { Anchor = HudAnchor.BottomLeft, OffsetX = 16f, OffsetY = -16f, Scale = 1f },
        SquadId => new() { Anchor = HudAnchor.BottomCenter, OffsetX = 0f, OffsetY = -16f, Scale = 1f },
        RightCommandId => new() { Anchor = HudAnchor.BottomRight, OffsetX = -16f, OffsetY = -16f, Scale = 1f },
        OutpostId => new() { Anchor = HudAnchor.RightBottom, OffsetX = -16f, OffsetY = -274f, Scale = 1f },
        BannersId => new() { Anchor = HudAnchor.TopCenter, OffsetX = 0f, OffsetY = 20f, Scale = 1f },
        PausedBannerId => new() { Anchor = HudAnchor.TopCenter, OffsetX = 0f, OffsetY = 8f, Scale = 1f },
        BuildSelectorId => new() { Anchor = HudAnchor.BottomLeft, OffsetX = 14f, OffsetY = -14f, Scale = 1f },
        BuildDetailsId => new() { Anchor = HudAnchor.BottomLeft, OffsetX = 554f, OffsetY = -14f, Scale = 1f },
        BuildActionsId => new() { Anchor = HudAnchor.BottomRight, OffsetX = -14f, OffsetY = -14f, Scale = 1f },
        ChatId => new() { Anchor = HudAnchor.TopLeft, OffsetX = 16f, OffsetY = 16f, Scale = 1f },
        FeedbackButtonId => new() { Anchor = HudAnchor.TopRight, OffsetX = -8f, OffsetY = 8f, Scale = 1f },
        _ => new() { Anchor = HudAnchor.TopRight, OffsetX = -16f, OffsetY = 64f, Scale = 1f },
    };

    /// <summary>
    /// Encodes this layout into a compact <c>MH1:</c> share string.
    /// </summary>
    public string ToShareCode()
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(this, CompactJson));
        using var ms = new MemoryStream();
        using (var ds = new DeflateStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            ds.Write(utf8, 0, utf8.Length);
        return SharePrefix + Convert.ToBase64String(ms.ToArray());
    }

    /// <summary>
    /// Decodes a <c>MH1:</c> share string back into a <see cref="HudLayoutConfig"/>, or null if malformed.
    /// </summary>
    public static HudLayoutConfig? FromShareCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        string trimmed = code.Trim();
        if (!trimmed.StartsWith(SharePrefix, StringComparison.Ordinal)) return null;

        try
        {
            byte[] compressed = Convert.FromBase64String(trimmed[SharePrefix.Length..]);
            using var src = new MemoryStream(compressed);
            using var ds = new DeflateStream(src, CompressionMode.Decompress);
            using var dst = new MemoryStream();
            byte[] buf = new byte[4096];
            int total = 0;
            int n;
            while ((n = ds.Read(buf, 0, buf.Length)) > 0)
            {
                total += n;
                if (total > MaxShareJson) return null;
                dst.Write(buf, 0, n);
            }

            var parsed = JsonSerializer.Deserialize<HudLayoutConfig>(dst.ToArray(), CompactJson);
            if (parsed is null) return null;
            parsed.Normalize();
            return parsed;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Saves this layout preset into <c>presets/hud/&lt;name&gt;.json</c> inside <paramref name="folder"/>.
    /// </summary>
    public string SaveToFolder(string folder, string name)
    {
        Directory.CreateDirectory(folder);
        string file = LookPresetFile.FileName(name);
        string path = Path.Combine(folder, file + ".json");
        Preset = name;
        File.WriteAllText(path, JsonSerializer.Serialize(this, FileJson));
        return path;
    }

    /// <summary>
    /// Loads all user HUD layout presets from <paramref name="folder"/>.
    /// </summary>
    public static List<(string Name, HudLayoutConfig Layout)> ReadFolder(string folder)
    {
        var list = new List<(string, HudLayoutConfig)>();
        if (!Directory.Exists(folder)) return list;

        foreach (string path in Directory.EnumerateFiles(folder, "*.json"))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<HudLayoutConfig>(File.ReadAllText(path), FileJson);
                if (parsed is null) continue;
                parsed.Normalize();
                string name = string.IsNullOrWhiteSpace(parsed.Preset) ? Path.GetFileNameWithoutExtension(path) : parsed.Preset;
                list.Add((name, parsed));
            }
            catch (Exception)
            {
            }
        }

        return list;
    }
}
