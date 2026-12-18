using MoonSharp.Interpreter;

namespace Meitou.Lua;

/// <summary>
/// Cross-mod <c>_G</c> bridge for <see cref="KenshiLuaHost"/>: keeps every mod in its own budgeted <see cref="LuaSandbox"/> while allowing
/// KenshiLua mods (such as <c>ChildrenOfKenshi</c>, <c>ChildrenOfKenshi_Bloodlines</c>, and race/family plugins) to share globals like
/// <c>_G.CKRaceRegistry</c>, <c>_G.CKRaceCore</c>, and <c>_G.GrowthManager</c>.
/// </summary>
internal sealed class LuaSharedGlobals
{
    const int MaxMarshalDepth = 12;

    sealed record Entry(string ModId, LuaSandbox Sandbox, DynValue Value);

    readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    /// <summary>
    /// Installs <c>__index</c> / <c>__newindex</c> hooks on <paramref name="sandbox"/>'s global table so writes publish to the shared registry
    /// and reads of missing keys resolve against other running mods.
    /// </summary>
    internal void Attach(string modId, LuaSandbox sandbox)
    {
        Script s = sandbox.Script;
        Table globals = s.Globals;
        Table mt = new(s);

        mt["__index"] = DynValue.NewCallback((_, a) =>
        {
            if (a.Count < 2 || a[1].Type != DataType.String) return DynValue.Nil;
            string key = a[1].String;
            if (!IsShareableKey(key)) return DynValue.Nil;

            if (!_entries.TryGetValue(key, out Entry? entry)) return DynValue.Nil;
            if (string.Equals(entry.ModId, modId, StringComparison.OrdinalIgnoreCase)) return DynValue.Nil;
            if (entry.Sandbox.Faulted) return DynValue.Nil;

            return MarshalTo(entry.Value, entry.Sandbox, sandbox, 0);
        });

        mt["__newindex"] = DynValue.NewCallback((_, a) =>
        {
            if (a.Count < 3) return DynValue.Nil;
            DynValue keyVal = a[1];
            DynValue val = a[2];
            globals.Set(keyVal, val);

            if (keyVal.Type == DataType.String && IsShareableKey(keyVal.String))
            {
                if (val.IsNil()) _entries.Remove(keyVal.String);
                else _entries[keyVal.String] = new Entry(modId, sandbox, val);
            }

            return DynValue.Nil;
        });

        globals.MetaTable = mt;
    }

    /// <summary>
    /// Removes all shared globals published by <paramref name="modId"/> when that mod stops.
    /// </summary>
    internal void RemoveMod(string modId)
    {
        List<string>? drop = null;
        foreach (var (k, v) in _entries)
        {
            if (string.Equals(v.ModId, modId, StringComparison.OrdinalIgnoreCase)) (drop ??= []).Add(k);
        }

        if (drop is null) return;
        foreach (string k in drop) _entries.Remove(k);
    }

    static bool IsShareableKey(string key) =>
        key.Length > 0 && !key.StartsWith("__kl_", StringComparison.Ordinal);

    /// <summary>
    /// Marshals <paramref name="value"/> owned by <paramref name="source"/> into <paramref name="target"/>: primitives copy directly,
    /// functions become cross-sandbox callbacks, and tables become live proxies.
    /// </summary>
    static DynValue MarshalTo(DynValue value, LuaSandbox source, LuaSandbox target, int depth)
    {
        if (depth > MaxMarshalDepth) return DynValue.Nil;

        return value.Type switch
        {
            DataType.Nil or DataType.Void => DynValue.Nil,
            DataType.Boolean => DynValue.NewBoolean(value.Boolean),
            DataType.Number => DynValue.NewNumber(value.Number),
            DataType.String => DynValue.NewString(value.String),
            DataType.Function or DataType.ClrFunction => WrapFunction(value, source, target),
            DataType.Table => WrapTable(value.Table, source, target, depth),
            _ => DynValue.Nil,
        };
    }

    static DynValue WrapFunction(DynValue fn, LuaSandbox source, LuaSandbox target)
    {
        return DynValue.NewCallback((_, args) =>
        {
            if (source.Faulted) return DynValue.Nil;

            object[] callArgs = new object[args.Count];
            for (int i = 0; i < args.Count; i++)
                callArgs[i] = CopyPlainTo(args[i], target, source, 0);

            DynValue res = source.Call(fn, callArgs);
            if (source.Faulted) return DynValue.Nil;

            if (res.Type == DataType.Tuple)
            {
                DynValue[] outs = new DynValue[res.Tuple.Length];
                for (int i = 0; i < outs.Length; i++)
                    outs[i] = MarshalTo(res.Tuple[i], source, target, 0);
                return DynValue.NewTuple(outs);
            }

            return MarshalTo(res, source, target, 0);
        });
    }

    static DynValue WrapTable(Table srcTable, LuaSandbox source, LuaSandbox target, int depth)
    {
        Script ts = target.Script;
        Table proxy = new(ts);
        Table mt = new(ts);

        mt["__index"] = DynValue.NewCallback((_, a) =>
        {
            if (a.Count < 2 || source.Faulted) return DynValue.Nil;
            DynValue k = CopyPlainTo(a[1], target, source, 0);
            return MarshalTo(srcTable.Get(k), source, target, depth + 1);
        });

        mt["__newindex"] = DynValue.NewCallback((_, a) =>
        {
            if (a.Count < 3 || source.Faulted) return DynValue.Nil;
            DynValue k = CopyPlainTo(a[1], target, source, 0);
            DynValue v = CopyPlainTo(a[2], target, source, 0);
            srcTable.Set(k, v);
            return DynValue.Nil;
        });

        mt["__len"] = DynValue.NewCallback((_, _) => DynValue.NewNumber(srcTable.Length));

        mt["__pairs"] = DynValue.NewCallback((_, _) =>
        {
            List<(DynValue K, DynValue V)> pairs = [];
            foreach (TablePair p in srcTable.Pairs)
                pairs.Add((MarshalTo(p.Key, source, target, depth + 1), MarshalTo(p.Value, source, target, depth + 1)));

            int idx = 0;
            DynValue iter = DynValue.NewCallback((_, _) =>
            {
                if (idx >= pairs.Count) return DynValue.Nil;
                var cur = pairs[idx++];
                return DynValue.NewTuple(cur.K, cur.V);
            });
            return DynValue.NewTuple(iter, DynValue.Nil, DynValue.Nil);
        });

        proxy.MetaTable = mt;
        return DynValue.NewTable(proxy);
    }

    /// <summary>
    /// Copies a plain Lua value (primitives and nested tables, re-wrapping character handles/snapshots) from <paramref name="from"/> into
    /// <paramref name="to"/>.
    /// </summary>
    static DynValue CopyPlainTo(DynValue value, LuaSandbox from, LuaSandbox to, int depth)
    {
        if (depth > MaxMarshalDepth) return DynValue.Nil;

        switch (value.Type)
        {
            case DataType.Nil or DataType.Void:
                return DynValue.Nil;
            case DataType.Boolean:
                return DynValue.NewBoolean(value.Boolean);
            case DataType.Number:
                return DynValue.NewNumber(value.Number);
            case DataType.String:
                return DynValue.NewString(value.String);
            case DataType.Function or DataType.ClrFunction:
                return WrapFunction(value, from, to);
            case DataType.Table:
            {
                Table src = value.Table;
                // Re-wrap character snapshots inside the target sandbox so methods like :getAppearance() work across mods.
                DynValue slot = src.RawGet("slot");
                DynValue gen = src.RawGet("gen");
                if (slot is { Type: DataType.Number } && gen is { Type: DataType.Number } && src.RawGet("name") is { Type: DataType.String })
                {
                    DynValue looked = to.CallGlobal("__kl_char_by_id", slot.Number, gen.Number);
                    if (looked.Type == DataType.Table) return to.CallGlobal("__kl_wrap_char", looked);
                }

                Table dst = new(to.Script);
                foreach (TablePair pair in src.Pairs)
                {
                    DynValue k = CopyPlainTo(pair.Key, from, to, depth + 1);
                    if (k.IsNil()) continue;
                    dst.Set(k, CopyPlainTo(pair.Value, from, to, depth + 1));
                }

                return DynValue.NewTable(dst);
            }
            default:
                return DynValue.Nil;
        }
    }
}
