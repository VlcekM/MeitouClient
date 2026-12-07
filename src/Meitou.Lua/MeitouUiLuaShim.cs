using MoonSharp.Interpreter;

namespace Meitou.Lua;

/// <summary>
/// Sandboxed native Meitou UI bridge (<c>meitou.ui</c>) for KenshiLua scripts alongside <see cref="MyGuiShim"/>.
/// Allows Lua mods to register bounded HUD utility pills (<c>meitou.ui.pill</c>), inspector rows (<c>meitou.ui.inspector</c>),
/// floating docks (<c>meitou.ui.dock</c>), and compact panels (<c>meitou.ui.panel</c>) with click/toggle callbacks.
/// </summary>
public static class MeitouUiLuaShim
{
    /// <summary>
    /// Maximum native UI widgets one Lua mod may register.
    /// </summary>
    public const int MaxWidgetsPerMod = 24;

    /// <summary>
    /// Lua prelude installing <c>meitou.ui.{pill,inspector,dock,panel,remove}</c> over the bounded host functions.
    /// </summary>
    const string PreludeLua = """
        meitou = meitou or {}
        meitou.ui = meitou.ui or {}
        function meitou.ui.pill(id, text, onClick)
            return __kl_meitou_ui_widget("pill", id, text, "", onClick)
        end
        function meitou.ui.inspector(id, label, value)
            return __kl_meitou_ui_widget("inspector", id, label, value or "", nil)
        end
        function meitou.ui.dock(id, title, body, onClick)
            return __kl_meitou_ui_widget("dock", id, title, body or "", onClick)
        end
        function meitou.ui.panel(id, title, body, onClick)
            return __kl_meitou_ui_widget("panel", id, title, body or "", onClick)
        end
        function meitou.ui.remove(id)
            return __kl_meitou_ui_remove(id)
        end
        """;

    /// <summary>
    /// Installs the <c>meitou.ui</c> bridge into <paramref name="sandbox"/>, forwarding entries into <paramref name="hud"/> and <paramref name="callbacks"/>.
    /// </summary>
    public static void Install(LuaSandbox sandbox, string ownerKey, LuaHudState? hud, Dictionary<string, DynValue> callbacks)
    {
        int count = 0;

        sandbox.Expose("", "__kl_meitou_ui_widget", args =>
        {
            if (hud is null || count >= MaxWidgetsPerMod) return DynValue.False;
            string kind = args.Count > 0 ? args[0].CastToString() ?? "" : "";
            string id = args.Count > 1 ? args[1].CastToString() ?? "" : "";
            string primary = args.Count > 2 ? args[2].CastToString() ?? "" : "";
            string secondary = args.Count > 3 ? args[3].CastToString() ?? "" : "";
            DynValue cb = args.Count > 4 ? args[4] : DynValue.Nil;
            if (string.IsNullOrWhiteSpace(id)) return DynValue.False;

            string fullId = $"meitou:{kind}:{id}";
            string caption = string.IsNullOrEmpty(secondary) ? primary : $"{primary}: {secondary}";
            if (cb.Type == DataType.Function)
            {
                callbacks[fullId] = cb;
                hud.SetButton(ownerKey, fullId, 16, 16 + count * 28, 180, 24, caption, "0.85 0.81 0.72");
            }
            else
            {
                hud.SetText(ownerKey, fullId, 16, 16 + count * 22, 220, 20, caption, "0.85 0.81 0.72");
            }

            count++;
            return DynValue.True;
        });

        sandbox.Expose("", "__kl_meitou_ui_remove", args =>
        {
            if (hud is null || args.Count == 0) return DynValue.False;
            string id = args[0].CastToString() ?? "";
            foreach (string kind in new[] { "pill", "inspector", "dock", "panel" })
            {
                string fullId = $"meitou:{kind}:{id}";
                hud.Remove(ownerKey, fullId);
                callbacks.Remove(fullId);
            }

            return DynValue.True;
        });

        sandbox.Script.DoString(PreludeLua);
    }
}
