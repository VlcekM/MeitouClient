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
    /// Monotonic version incremented whenever a theme is registered or removed, invalidating <see cref="_resolvedCache"/>.
    /// </summary>
    int _version;

    /// <summary>
    /// Cached result of the most recent <see cref="Resolve"/> call so steady-state frames allocate zero <see cref="UiTokens"/> instances.
    /// </summary>
    (string Id, float Rust, float Plate, Vector4? PaperInk, float PaperLuminance, int Version) _resolvedKey;
    UiTokens? _resolvedCache;

    /// <summary>
    /// The luminance of the worn paper the ink given to <see cref="Resolve"/> was picked for (<see cref="PaperInk"/>); the game's own by default.
    /// </summary>
    internal float PaperLuminance { get; set; } = 0.44f;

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

        float rust = Math.Clamp(rustOpacity, 0f, 0.90f);
        float plate = Math.Clamp(plateOpacity, 0.50f, 1.00f);
        var key = (entry.Id, rust, plate, paperInk, PaperLuminance, _version);
        if (_resolvedCache is not null && _resolvedKey == key) return _resolvedCache;

        var tokens = entry.Tokens.Clone();
        tokens.RustOpacity = rust;
        tokens.PlateOpacity = plate;
        if (paperInk is { } ink && entry.Id.Equals(DefaultId, StringComparison.OrdinalIgnoreCase))
            tokens.SetPaperInk(ink, PaperLuminance);

        _resolvedKey = key;
        _resolvedCache = tokens;
        return tokens;
    }

    /// <summary>
    /// Registers or replaces a theme entry (used by code mods and <see cref="LoadModFolder"/>).
    /// </summary>
    public void Register(UiThemeEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.Id)) return;
        _version++;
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
        _version++;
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
            t.BarColourLife = ReadHex(cols, "barColourLife", t.BarColourLife);
            t.BarColourRobot = ReadHex(cols, "barColourRobot", t.BarColourRobot);
            t.BarColourHunger = ReadHex(cols, "barColourHunger", t.BarColourHunger);
            t.SelectedFill = ReadHex(cols, "selectedFill", t.SelectedFill);
            t.SelectedRim = ReadHex(cols, "selectedRim", t.SelectedRim);
            t.SelectedInk = ReadHex(cols, "selectedInk", t.SelectedInk);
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
            t.RustOpacity = Math.Clamp(ro.GetSingle(), 0f, 0.90f);
        if (root.TryGetProperty("plateOpacity", out var po) && po.ValueKind == JsonValueKind.Number)
            t.PlateOpacity = Math.Clamp(po.GetSingle(), 0.50f, 1.00f);

        return new UiThemeEntry(id, name, t, source);
    }

    /// <summary>
    /// Populates the built-in <c>Meitou Rust</c> theme (additional themes may be supplied by mods via <c>ui-theme.json</c>).
    /// </summary>
    void RegisterBuiltIns()
    {
        Register(new UiThemeEntry(DefaultId, "Meitou Rust", new UiTokens()));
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
