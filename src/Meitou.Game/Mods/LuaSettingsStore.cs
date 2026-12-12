using System.Globalization;
using Meitou.Game.Host;
using Meitou.Lua;

namespace Meitou.Modding;

/// <summary>
/// The Lua mods' <c>settings</c> (docs/modding.md "Lua settings"): each mod's values are kept in <see cref="UserConfig.ModSettings"/> under
/// <c>lua:</c> and the mod's name, beside the code mods' and written with them; a mod's declared settings are its group on Settings &gt; Mods.
/// The mods call it from the world's tick and the page from the interface's thread: the values live here under one lock, and
/// <see cref="Flush"/> (the interface's thread, once a frame) copies the changed ones into the config and shows new groups.
/// </summary>
sealed class LuaSettingsStore : ILuaSettingsStore
{
    #region Values

    /// <summary>
    /// What a Lua mod's entry in <see cref="UserConfig.ModSettings"/> starts with: no code mod's id has a colon.
    /// </summary>
    const string Prefix = "lua:";

    /// <summary>
    /// The config the values are written to by <see cref="Flush"/>.
    /// </summary>
    readonly UserConfig _config;

    /// <summary>
    /// Called on the interface's thread for each group a mod declares (its presets are bound there).
    /// </summary>
    readonly Action<ModSettingsGroup> _shown;

    /// <summary>
    /// Called on the interface's thread when values changed, so the config is written soon after.
    /// </summary>
    readonly Action _changed;

    /// <summary>
    /// Held around every read and change of the values and the declared settings; taken again by a declared setting's own read and write.
    /// </summary>
    readonly object _gate = new();

    /// <summary>
    /// Each mod's values (key to typed text), read from the config when the store is made.
    /// </summary>
    readonly Dictionary<string, Dictionary<string, string>> _values = new(StringComparer.Ordinal);

    /// <summary>
    /// The mods whose values changed since the last <see cref="Flush"/>.
    /// </summary>
    readonly HashSet<string> _dirty = new(StringComparer.Ordinal);

    /// <summary>
    /// The groups declared since the last <see cref="Flush"/>, to show.
    /// </summary>
    readonly List<ModSettingsGroup> _declaredSinceFlush = [];

    /// <summary>
    /// The store over <paramref name="config"/>'s Lua entries (read now, on the interface's thread).
    /// </summary>
    public LuaSettingsStore(UserConfig config, Action<ModSettingsGroup> shown, Action changed)
    {
        _config = config;
        _shown = shown;
        _changed = changed;
        foreach (var (entry, saved) in config.ModSettings)
            if (entry.StartsWith(Prefix, StringComparison.Ordinal)) _values[entry[Prefix.Length..]] = new(saved, StringComparer.Ordinal);
    }

    /// <summary>
    /// On the interface's thread: writes the changed mods' values into the config (and notes the change) and shows the groups declared since the
    /// last call.
    /// </summary>
    public void Flush()
    {
        List<ModSettingsGroup> declared;
        bool changed;
        lock (_gate)
        {
            changed = _dirty.Count > 0;
            foreach (string modId in _dirty) CopyToConfig(modId);
            _dirty.Clear();
            declared = [.. _declaredSinceFlush];
            _declaredSinceFlush.Clear();
        }

        foreach (var group in declared) _shown(group);
        if (changed) _changed();
    }

    /// <summary>
    /// The mod's values into the config's entry for it (none: the entry dropped).
    /// </summary>
    void CopyToConfig(string modId)
    {
        if (_values.TryGetValue(modId, out var values) && values.Count > 0) _config.ModSettings[Prefix + modId] = new(values, StringComparer.Ordinal);
        else _config.ModSettings.Remove(Prefix + modId);
    }

    /// <summary>
    /// Each mod's declared settings by key, with the group they are shown in.
    /// </summary>
    readonly Dictionary<string, (ModSettingsGroup Group, Dictionary<string, ModSetting> Settings)> _declared = new(StringComparer.Ordinal);

    /// <summary>
    /// The groups of the mods that declared settings, in the order they first did.
    /// </summary>
    readonly List<string> _order = [];

    /// <summary>
    /// The declared settings' groups, for the Mods page.
    /// </summary>
    public IReadOnlyList<ModSettingsGroup> Groups
    {
        get
        {
            lock (_gate) return [.. _order.Select(id => _declared[id].Group)];
        }
    }

    /// <inheritdoc />
    public object? Get(string modId, string key)
    {
        lock (_gate)
        {
            if (Declared(modId, key) is { } setting) return setting.Get();

            return Saved(modId)?.TryGetValue(key, out string? text) == true ? Decode(text) : null;
        }
    }

    /// <inheritdoc />
    public string? Set(string modId, string key, object value)
    {
        lock (_gate)
        {
            if (Declared(modId, key) is { } setting) return SetDeclared(setting, value);

            Dictionary<string, string>? saved = Saved(modId);
            if (saved is not null && !saved.ContainsKey(key) && saved.Count >= LuaSettingLimits.MaxValues) return LuaSettingLimits.TooManyValues;

            Keep(modId, key, Encode(value));
            return null;
        }
    }

    /// <summary>
    /// Sets a declared setting as its row does (a number clamped and snapped); why not when the value is not of its kind or not an option.
    /// </summary>
    static string? SetDeclared(ModSetting setting, object value)
    {
        bool fits = setting.Kind switch
        {
            ModSettingKind.Switch => value is bool,
            ModSettingKind.Slider => value is double,
            ModSettingKind.List => value is string s && setting.Options.Contains(s),
            _ => value is string,
        };
        if (!fits) return LuaSettingLimits.NotAValue(setting.Key);

        setting.Set(value);
        return null;
    }

    /// <summary>
    /// The mod's saved values (key to typed text); null when it has none.
    /// </summary>
    Dictionary<string, string>? Saved(string modId) => _values.GetValueOrDefault(modId);

    /// <summary>
    /// Keeps a value's typed text (null: drops it) for the next <see cref="Flush"/>; under the lock.
    /// </summary>
    void Keep(string modId, string key, string? text)
    {
        lock (_gate)
        {
            if (!_values.TryGetValue(modId, out Dictionary<string, string>? saved)) _values[modId] = saved = new(StringComparer.Ordinal);

            if (text is null) saved.Remove(key);
            else saved[key] = text;

            if (saved.Count == 0) _values.Remove(modId);
            _dirty.Add(modId);
        }
    }

    /// <summary>
    /// A value as kept: <c>b:</c>, <c>n:</c> or <c>s:</c> and its invariant text, so it reads back as the same type.
    /// </summary>
    static string Encode(object value) => value switch
    {
        bool b => b ? "b:true" : "b:false",
        double d => "n:" + d.ToString("R", CultureInfo.InvariantCulture),
        _ => "s:" + value,
    };

    /// <summary>
    /// A kept value's type and value; null for a text that is not one (edited by hand).
    /// </summary>
    static object? Decode(string text)
    {
        if (text.Length < 2 || text[1] != ':') return null;

        string body = text[2..];
        return text[0] switch
        {
            'b' => bool.TryParse(body, out bool b) ? b : null,
            'n' => double.TryParse(body, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && double.IsFinite(d) ? d : null,
            's' => body.Length <= LuaSettingLimits.MaxTextLength ? body : null,
            _ => null,
        };
    }

    #endregion

    #region Declared settings

    /// <inheritdoc />
    public string? Register(string modId, IReadOnlyList<LuaSettingSpec> specs)
    {
        Dictionary<string, ModSetting> settings = new(StringComparer.Ordinal);
        ModSettingsGroup group;
        try
        {
            group = new ModSettingsGroup(Prefix + modId, modId, g => specs.Select(s => settings[s.Key] = Declare(g, modId, s)).ToList());
        }
        catch (ArgumentException e)
        {
            return e.Message;
        }

        lock (_gate)
        {
            if (!_declared.ContainsKey(modId)) _order.Add(modId);
            _declared[modId] = (group, settings);
            _declaredSinceFlush.Add(group);
        }
        return null;
    }

    /// <summary>
    /// The mod's declared setting under <paramref name="key"/>; null when it declared none by that key.
    /// </summary>
    ModSetting? Declared(string modId, string key) =>
        _declared.TryGetValue(modId, out var mod) && mod.Settings.TryGetValue(key, out ModSetting? setting) ? setting : null;

    /// <summary>
    /// One declared setting, held in the mod's saved values: its default while it is made (so <see cref="ModSetting.Default"/> is the spec's),
    /// then the saved value, as the row reads it.
    /// </summary>
    ModSetting Declare(ModSettingsGroup group, string modId, LuaSettingSpec spec)
    {
        Type type = spec.Default switch
        {
            bool => typeof(bool),
            double => typeof(double),
            _ => typeof(string),
        };
        SettingAttribute about = new(spec.Label)
        {
            Hint = spec.Hint,
            Min = spec.Min,
            Max = spec.Max,
            Step = spec.Step,
            Options = [.. spec.Options],
        };

        bool made = false;
        ModSetting setting = new(group, spec.Key, type, () => made ? Current(modId, spec) : spec.Default, v => Write(modId, spec, v), about);
        made = true;
        return setting;
    }

    /// <summary>
    /// A declared setting's value: the saved one when it is still a value of the spec (a number clamped to its range, a choice among its options),
    /// otherwise the default.
    /// </summary>
    object Current(string modId, LuaSettingSpec spec)
    {
        object? saved;
        lock (_gate) saved = Saved(modId)?.TryGetValue(spec.Key, out string? text) == true ? Decode(text) : null;

        return (saved, spec.Default) switch
        {
            (bool b, bool) => b,
            (double d, double) => Math.Clamp(d, spec.Min, spec.Max),
            (string s, string) when spec.Options.Count == 0 || spec.Options.Contains(s) => s,
            _ => spec.Default,
        };
    }

    /// <summary>
    /// Keeps a declared setting's new value; the default is dropped from the saved values, as the code mods' are.
    /// </summary>
    void Write(string modId, LuaSettingSpec spec, object? value)
    {
        if (value is null || Equals(value, spec.Default)) Keep(modId, spec.Key, null);
        else Keep(modId, spec.Key, Encode(value));
    }

    #endregion
}
