using System.Numerics;
using System.Text.Json;

namespace Meitou.Game.Ui.Kit;

/// <summary>
/// A selectable Meitou UI theme (built-in, data-mod <c>ui-theme.json</c>, or code-mod registered).
/// </summary>
/// <param name="Id">Stable lowercase theme identifier stored in <c>meitou.user.json</c>.</param>
/// <param name="Name">Player-facing display name.</param>
/// <param name="Tokens">Resolved colour, opacity, and radius tokens.</param>
/// <param name="Source">Origin label (<c>built-in</c> or mod ID).</param>
public sealed record UiThemeEntry(string Id, string Name, UiTokens Tokens, string Source = "built-in");

/// <summary>
/// Registry of built-in and mod-supplied Meitou UI themes.
/// Supports built-in presets (<c>meitou</c>, <c>dark-iron</c>, <c>bleached-parchment</c>, <c>high-contrast</c>),
/// data-mod <c>ui-theme.json</c> files, and code-mod theme registrations.
/// </summary>
public sealed class UiThemeCatalog
{
    /// <summary>
    /// Default theme ID (<c>Meitou Rust</c>).
    /// </summary>
    public const string DefaultId = "meitou";

    /// <summary>
    /// Ordered themes by ID.
    /// </summary>
    readonly List<UiThemeEntry> _themes = [];

    /// <summary>
    /// Fast lookup by theme ID.
    /// </summary>
    readonly Dictionary<string, UiThemeEntry> _byId = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// All registered themes in display order.
    /// </summary>
    public IReadOnlyList<UiThemeEntry> Themes => _themes;

    /// <summary>
    /// Creates the catalog populated with the four built-in themes.
    /// </summary>
    public UiThemeCatalog()
    {
        RegisterBuiltIns();
    }

    /// <summary>
    /// Resolves <paramref name="themeId"/> (falling back to <see cref="DefaultId"/>) and applies user rust/plate opacity overrides.
    /// </summary>
    public UiTokens Resolve(string? themeId, float rustOpacity, float plateOpacity, Vector4? paperInk = null)
    {
        var entry = (!string.IsNullOrWhiteSpace(themeId) && _byId.TryGetValue(themeId, out var found))
            ? found
            : _byId[DefaultId];

        var tokens = entry.Tokens.Clone();
        tokens.RustOpacity = Math.Clamp(rustOpacity, 0.25f, 0.90f);
        tokens.PlateOpacity = Math.Clamp(plateOpacity, 0.50f, 1.00f);
        if (paperInk is { } ink && entry.Id.Equals(DefaultId, StringComparison.OrdinalIgnoreCase))
            tokens.Secondary = ink;
        return tokens;
    }

    /// <summary>
    /// Registers or replaces a theme entry (used by code mods and <see cref="LoadModFolder"/>).
    /// </summary>
    public void Register(UiThemeEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.Id)) return;
        if (_byId.TryGetValue(entry.Id, out var existing))
        {
            int idx = _themes.IndexOf(existing);
            if (idx >= 0) _themes[idx] = entry;
            _byId[entry.Id] = entry;
            return;
        }

        _themes.Add(entry);
        _byId[entry.Id] = entry;
    }

    /// <summary>
    /// Removes a mod-registered theme by ID (built-in themes cannot be removed).
    /// </summary>
    public void Remove(string id)
    {
        if (!_byId.TryGetValue(id, out var existing) || existing.Source == "built-in") return;
        _byId.Remove(id);
        _themes.Remove(existing);
    }

    /// <summary>
    /// Scans <paramref name="modFolder"/> for an optional <c>ui-theme.json</c> and registers it if valid.
    /// </summary>
    public bool LoadModFolder(string modId, string modFolder)
    {
        string path = Path.Combine(modFolder, "ui-theme.json");
        if (!File.Exists(path)) return false;

        try
        {
            var entry = ParseJson(File.ReadAllText(path), modId);
            if (entry is null) return false;
            Register(entry);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Parses a <c>ui-theme.json</c> document into a <see cref="UiThemeEntry"/>, inheriting unspecified fields from <see cref="DefaultId"/>.
    /// </summary>
    public static UiThemeEntry? ParseJson(string json, string source)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;

        string id = root.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String
            ? idEl.GetString()!.Trim()
            : source;
        if (string.IsNullOrWhiteSpace(id)) return null;

        string name = root.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String
            ? nameEl.GetString()!.Trim()
            : id;

        var t = new UiTokens();
        if (root.TryGetProperty("colors", out var cols) && cols.ValueKind == JsonValueKind.Object)
        {
            t.Plate = ReadHex(cols, "plate", t.Plate);
            t.PlateTintTop = ReadHex(cols, "plateTintTop", t.PlateTintTop);
            t.PlateTintBottom = ReadHex(cols, "plateTintBottom", t.PlateTintBottom);
            t.PlateRim = ReadHex(cols, "plateRim", t.PlateRim);
            t.PlateRimSoft = ReadHex(cols, "plateRimSoft", t.PlateRimSoft);
            t.WellFill = ReadHex(cols, "wellFill", t.WellFill);
            t.WellBorder = ReadHex(cols, "wellBorder", t.WellBorder);
            t.Paper = ReadHex(cols, "paper", t.Paper);
            t.PaperLight = ReadHex(cols, "paperLight", t.PaperLight);
            t.Main = ReadHex(cols, "main", t.Main);
            t.Secondary = ReadHex(cols, "secondary", t.Secondary);
            t.Title = ReadHex(cols, "title", t.Title);
            t.Bad = ReadHex(cols, "bad", t.Bad);
            t.BadBright = ReadHex(cols, "badBright", t.BadBright);
            t.Good = ReadHex(cols, "good", t.Good);
            t.Brass = ReadHex(cols, "brass", t.Brass);
            t.BrassLight = ReadHex(cols, "brassLight", t.BrassLight);
        }

        if (root.TryGetProperty("radii", out var radii) && radii.ValueKind == JsonValueKind.Object)
        {
            t.RadiusBar = ReadFloat(radii, "bar", t.RadiusBar, 0f, 12f);
            t.RadiusPortrait = ReadFloat(radii, "portrait", t.RadiusPortrait, 0f, 16f);
            t.RadiusButton = ReadFloat(radii, "button", t.RadiusButton, 0f, 16f);
            t.RadiusCard = ReadFloat(radii, "card", t.RadiusCard, 0f, 20f);
            t.RadiusWindow = ReadFloat(radii, "window", t.RadiusWindow, 0f, 24f);
        }

        if (root.TryGetProperty("rustOpacity", out var ro) && ro.ValueKind == JsonValueKind.Number)
            t.RustOpacity = Math.Clamp(ro.GetSingle(), 0.25f, 0.90f);
        if (root.TryGetProperty("plateOpacity", out var po) && po.ValueKind == JsonValueKind.Number)
            t.PlateOpacity = Math.Clamp(po.GetSingle(), 0.50f, 1.00f);

        return new UiThemeEntry(id, name, t, source);
    }

    /// <summary>
    /// Populates the four built-in themes.
    /// </summary>
    void RegisterBuiltIns()
    {
        Register(new UiThemeEntry(DefaultId, "Meitou Rust", new UiTokens()));

        var darkIron = new UiTokens
        {
            Plate = UiTokens.Hex(0x111214),
            PlateTintTop = UiTokens.Rgba(12, 13, 16, 0.58f),
            PlateTintBottom = UiTokens.Rgba(7, 8, 10, 0.72f),
            PlateRim = UiTokens.Rgba(158, 168, 180, 0.20f),
            WellFill = UiTokens.Rgba(8, 9, 11, 0.86f),
            Paper = UiTokens.Hex(0x635d56),
            PaperLight = UiTokens.Hex(0xd4d0c8),
            Main = UiTokens.Hex(0xb4b8bc),
            BrassLight = UiTokens.Hex(0xc8cdd4),
            RustOpacity = 0.35f,
        };
        Register(new UiThemeEntry("dark-iron", "Dark Iron", darkIron));

        var parchment = new UiTokens
        {
            Plate = UiTokens.Hex(0x221b15),
            PlateTintTop = UiTokens.Rgba(28, 22, 16, 0.34f),
            PlateTintBottom = UiTokens.Rgba(18, 14, 10, 0.48f),
            PlateRim = UiTokens.Rgba(220, 204, 172, 0.26f),
            Paper = UiTokens.Hex(0x9a8c79),
            PaperLight = UiTokens.Hex(0xede3cf),
            Main = UiTokens.Hex(0xc8bea4),
            BrassLight = UiTokens.Hex(0xdfd3ba),
        };
        Register(new UiThemeEntry("bleached-parchment", "Bleached Parchment", parchment));

        var highContrast = new UiTokens
        {
            Plate = UiTokens.Hex(0x0b0a09),
            PlateTintTop = UiTokens.Rgba(8, 7, 6, 0.76f),
            PlateTintBottom = UiTokens.Rgba(4, 4, 4, 0.88f),
            PlateRim = UiTokens.Rgba(240, 228, 198, 0.46f),
            WellFill = UiTokens.Rgba(4, 4, 4, 0.94f),
            WellBorder = UiTokens.Rgba(240, 228, 198, 0.32f),
            Paper = UiTokens.Hex(0xc8bda8),
            PaperLight = UiTokens.Hex(0xffffff),
            Main = UiTokens.Hex(0xeae2ce),
            Secondary = UiTokens.Hex(0x0a0504),
            BadBright = UiTokens.Hex(0xff5c42),
            Good = UiTokens.Hex(0xb8e66e),
            BrassLight = UiTokens.Hex(0xf2e6cc),
            RustOpacity = 0.25f,
        };
        Register(new UiThemeEntry("high-contrast", "High Contrast", highContrast));
    }

    /// <summary>
    /// Reads an optional hex colour property from a JSON object.
    /// </summary>
    static Vector4 ReadHex(JsonElement obj, string name, Vector4 fallback) =>
        obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String
            ? UiTokens.ParseHex(el.GetString(), fallback)
            : fallback;

    /// <summary>
    /// Reads an optional clamped float property from a JSON object.
    /// </summary>
    static float ReadFloat(JsonElement obj, string name, float fallback, float min, float max) =>
        obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Number
            ? Math.Clamp(el.GetSingle(), min, max)
            : fallback;
}
