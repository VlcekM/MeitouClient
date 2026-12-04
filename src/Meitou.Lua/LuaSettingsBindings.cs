using MoonSharp.Interpreter;

namespace Meitou.Lua;

/// <summary>
/// The <c>settings</c> callbacks of one Lua mod (docs/modding.md "Lua settings"): every value is checked against <see cref="LuaSettingLimits"/>
/// here, then kept by the bridge's <see cref="ILuaSettingsStore"/> under this mod's id only.
/// </summary>
internal sealed class LuaSettingsBindings(LuaSandbox sandbox, string modId, ILuaWorldBridge bridge)
{
    #region Callbacks

    /// <summary>
    /// Installs <c>__kl_settings_get</c>, <c>__kl_settings_set</c> and <c>__kl_settings_register</c>.
    /// </summary>
    internal void Register()
    {
        sandbox.Expose("", "__kl_settings_get", Get);
        sandbox.Expose("", "__kl_settings_set", Set);
        sandbox.Expose("", "__kl_settings_register", RegisterSchema);
    }

    /// <summary>
    /// The mod's value under the key; nil for a bad key, an unset value or without a store.
    /// </summary>
    DynValue Get(CallbackArguments a)
    {
        if (a.Count < 1 || a[0].Type != DataType.String || !LuaSettingLimits.IsKey(a[0].String)) return DynValue.Nil;
        if (bridge.Settings?.Get(modId, a[0].String) is not { } value) return DynValue.Nil;

        return ToLua(value);
    }

    /// <summary>
    /// Sets the mod's value under the key: true, or false and why not.
    /// </summary>
    DynValue Set(CallbackArguments a)
    {
        if (a.Count < 2 || a[0].Type != DataType.String || !LuaSettingLimits.IsKey(a[0].String)) return Refused("bad key");
        if (FromLua(a[1]) is not { } value) return Refused("the value must be a boolean, a finite number or a short string");
        if (bridge.Settings is not { } store) return Refused("no settings store");

        return Answer(store.Set(modId, a[0].String, value));
    }

    /// <summary>
    /// Shows the declared settings on Settings &gt; Mods: true, or false and why not.
    /// </summary>
    DynValue RegisterSchema(CallbackArguments a)
    {
        if (a.Count < 1 || a[0].Type != DataType.Table) return Refused("register expects a list of settings");
        if (ReadSchema(a[0].Table, out string? why) is not { } specs) return Refused(why ?? "bad schema");
        if (bridge.Settings is not { } store) return Refused("no settings store");

        return Answer(store.Register(modId, specs));
    }

    /// <summary>
    /// True for no error, else false and the error.
    /// </summary>
    static DynValue Answer(string? error) => error is null ? DynValue.True : Refused(error);

    /// <summary>
    /// False and the reason, as Lua functions answer a refusal.
    /// </summary>
    static DynValue Refused(string why) => DynValue.NewTuple(DynValue.False, DynValue.NewString(why));

    #endregion

    #region Values

    /// <summary>
    /// A stored value as Lua sees it: a boolean, a number or a string.
    /// </summary>
    static DynValue ToLua(object value) => value switch
    {
        bool b => DynValue.NewBoolean(b),
        double d => DynValue.NewNumber(d),
        string s => DynValue.NewString(s),
        _ => DynValue.Nil,
    };

    /// <summary>
    /// A Lua value the store keeps: a boolean, a finite number, or a string of at most <see cref="LuaSettingLimits.MaxTextLength"/>; null for
    /// anything else.
    /// </summary>
    static object? FromLua(DynValue v) => v.Type switch
    {
        DataType.Boolean => v.Boolean,
        DataType.Number when double.IsFinite(v.Number) => v.Number,
        DataType.String when v.String.Length <= LuaSettingLimits.MaxTextLength => v.String,
        _ => null,
    };

    #endregion

    #region Schema

    /// <summary>
    /// The settings a schema declares, in its order; null and why when an entry is not a setting, or there are none or too many.
    /// </summary>
    static List<LuaSettingSpec>? ReadSchema(Table schema, out string? why)
    {
        why = null;
        int count = schema.Length;
        if (count is 0 or > LuaSettingLimits.MaxValues)
        {
            why = "register expects 1 to " + LuaSettingLimits.MaxValues + " settings";
            return null;
        }

        List<LuaSettingSpec> specs = [];
        for (int i = 1; i <= count; i++)
        {
            DynValue entry = schema.Get(i);
            LuaSettingSpec? spec = entry.Type == DataType.Table ? ReadSpec(entry.Table, out why) : null;
            if (spec is null)
            {
                why = "setting " + i + ": " + (why ?? "not a table");
                return null;
            }

            if (specs.Any(s => s.Key == spec.Key))
            {
                why = "setting " + i + ": key '" + spec.Key + "' is declared twice";
                return null;
            }

            specs.Add(spec);
        }

        return specs;
    }

    /// <summary>
    /// One declared setting: <c>key</c>, <c>label</c>, <c>hint</c>, <c>type</c> ("boolean", "number", "string" or "choice"), <c>default</c>, a
    /// number's <c>min</c>, <c>max</c> and <c>step</c>, a choice's <c>options</c>; null and why when it is not one.
    /// </summary>
    static LuaSettingSpec? ReadSpec(Table t, out string? why)
    {
        why = null;
        string? key = Text(t, "key");
        if (key is null || !LuaSettingLimits.IsKey(key))
        {
            why = "bad key";
            return null;
        }

        string label = Text(t, "label") ?? key;
        string hint = Text(t, "hint") ?? "";
        LuaSettingSpec? spec = Text(t, "type") switch
        {
            "boolean" => Flag(t, key, label, hint),
            "number" => Number(t, key, label, hint),
            "string" => FreeText(t, key, label, hint),
            "choice" => Choice(t, key, label, hint),
            _ => null,
        };
        if (spec is null) why = "'" + key + "': type must be boolean, number, string or choice, with a default of that type";

        return spec;
    }

    /// <summary>
    /// A switch; null without a boolean default.
    /// </summary>
    static LuaSettingSpec? Flag(Table t, string key, string label, string hint) =>
        t.Get("default").Type == DataType.Boolean ? new(key, label, hint, t.Get("default").Boolean, double.NaN, double.NaN, 0, []) : null;

    /// <summary>
    /// A slider; null unless min is below max and the default is a number (all finite); a step at or below 0 means a hundredth of the range.
    /// </summary>
    static LuaSettingSpec? Number(Table t, string key, string label, string hint)
    {
        double min = Finite(t, "min");
        double max = Finite(t, "max");
        double value = Finite(t, "default");
        double step = Finite(t, "step");
        if (double.IsNaN(min) || double.IsNaN(max) || double.IsNaN(value) || max <= min) return null;

        return new(key, label, hint, value, min, max, double.IsNaN(step) || step <= 0 ? 0 : step, []);
    }

    /// <summary>
    /// One line of free text; null without a string default.
    /// </summary>
    static LuaSettingSpec? FreeText(Table t, string key, string label, string hint) =>
        Text(t, "default") is { } value ? new(key, label, hint, value, double.NaN, double.NaN, 0, []) : null;

    /// <summary>
    /// A list of choices; null unless it has 1 to <see cref="LuaSettingLimits.MaxOptions"/> distinct short string options and the default is
    /// one of them.
    /// </summary>
    static LuaSettingSpec? Choice(Table t, string key, string label, string hint)
    {
        if (t.Get("options").Type != DataType.Table || Text(t, "default") is not { } value) return null;

        Table list = t.Get("options").Table;
        List<string> options = [];
        for (int i = 1; i <= list.Length; i++)
        {
            DynValue o = list.Get(i);
            if (o.Type != DataType.String || o.String.Length is 0 or > LuaSettingLimits.MaxTextLength) return null;

            options.Add(o.String);
        }

        bool usable = options.Count is > 0 and <= LuaSettingLimits.MaxOptions && options.Distinct().Count() == options.Count;
        return usable && options.Contains(value) ? new(key, label, hint, value, double.NaN, double.NaN, 0, options) : null;
    }

    /// <summary>
    /// The field's string of at most <see cref="LuaSettingLimits.MaxTextLength"/> characters; null when it is missing, not a string or longer.
    /// </summary>
    static string? Text(Table t, string field)
    {
        DynValue v = t.Get(field);
        return v.Type == DataType.String && v.String.Length <= LuaSettingLimits.MaxTextLength ? v.String : null;
    }

    /// <summary>
    /// The field's finite number; NaN when it is missing, not a number or not finite.
    /// </summary>
    static double Finite(Table t, string field)
    {
        DynValue v = t.Get(field);
        return v.Type == DataType.Number && double.IsFinite(v.Number) ? v.Number : double.NaN;
    }

    #endregion
}
